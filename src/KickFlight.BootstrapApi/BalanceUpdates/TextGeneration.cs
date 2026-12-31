using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace KickFlight.BootstrapApi.ChatTranslation;

public enum GenerationOutcome { Success, Incomplete, Retryable, Permanent }

public sealed record GenerationRequest(string SystemInstruction, string UserText, int MaxOutputTokens, JsonObject ResponseSchema);

/// <summary>Outcome of one model call. HttpStatus is only for logging; Text is the model's JSON text on Success.</summary>
public sealed record GenerationResult(GenerationOutcome Outcome, string? Text = null, int? HttpStatus = null, TimeSpan? RetryAfter = null);

/// <summary>Isolates the concrete model API (currently the Gemini Interactions API) so it can be swapped or mocked.</summary>
public interface ITextGenerationClient
{
    Task<GenerationResult> GenerateAsync(GenerationRequest request, CancellationToken cancellationToken);
}

/// <summary>
/// Model access for the balance-post translation. The adapter no longer translates chat (otomo chat does), so this is
/// its only model call. The environment variable names are the ones chat translation used, so a server's existing key
/// keeps working; they take precedence over the Chat:Translation appsettings section. The key is never logged.
/// </summary>
public sealed class TextGenerationOptions
{
    public const string DefaultModel = "gemini-3.5-flash-lite";

    public string ApiKey { get; init; } = "";
    public string Model { get; init; } = DefaultModel;
    public string BaseUrl { get; init; } = "https://generativelanguage.googleapis.com";
    public string ApiRevision { get; init; } = "2026-05-20";
    public string ThinkingLevel { get; init; } = "low";

    public bool Enabled => !string.IsNullOrWhiteSpace(ApiKey);

    public static TextGenerationOptions FromConfiguration(IConfiguration c)
    {
        string Pick(string env, string section, string fallback)
        {
            var v = env.Length > 0 ? c[env] : null;
            if (string.IsNullOrWhiteSpace(v)) v = c[section];
            return string.IsNullOrWhiteSpace(v) ? fallback : v.Trim();
        }

        return new TextGenerationOptions
        {
            ApiKey = Pick("GEMINI_API_KEY", "Chat:Translation:ApiKey", ""),
            Model = Pick("KF_CHAT_TRANSLATE_MODEL", "Chat:Translation:Model", DefaultModel),
            BaseUrl = Pick("KF_CHAT_TRANSLATE_BASE_URL", "Chat:Translation:BaseUrl",
                "https://generativelanguage.googleapis.com").TrimEnd('/'),
            ApiRevision = Pick("KF_CHAT_TRANSLATE_API_REVISION", "Chat:Translation:ApiRevision", "2026-05-20"),
            ThinkingLevel = Pick("", "Chat:Translation:ThinkingLevel", "low")
        };
    }
}

/// <summary>
/// Gemini Interactions API client (POST {BaseUrl}/v1beta/interactions, header x-goog-api-key). Request/response shape
/// was taken from the AI Studio docs on 2026-11-06; error-code semantics beyond 429/5xx/4xx are not verified.
/// The key is sent only as a header and never logged.
/// </summary>
public sealed class GeminiInteractionsClient(HttpClient http, TextGenerationOptions options, ILogger<GeminiInteractionsClient> logger)
    : ITextGenerationClient
{
    /// <summary>Long-lived client (handler connections recycled every 5 min for DNS changes).</summary>
    public static GeminiInteractionsClient Create(TextGenerationOptions options, ILogger<GeminiInteractionsClient> logger) =>
        new(new HttpClient(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) })
        { Timeout = TimeSpan.FromSeconds(60) }, options, logger);

    public async Task<GenerationResult> GenerateAsync(GenerationRequest request, CancellationToken cancellationToken)
    {
        var body = new JsonObject
        {
            ["model"] = options.Model,
            ["system_instruction"] = request.SystemInstruction,
            ["input"] = new JsonArray(new JsonObject
            {
                ["type"] = "user_input",
                ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = request.UserText })
            }),
            ["store"] = false,
            ["generation_config"] = new JsonObject
            {
                ["max_output_tokens"] = request.MaxOutputTokens,
                ["thinking_level"] = options.ThinkingLevel
            },
            ["response_format"] = new JsonObject
            {
                ["type"] = "text",
                ["mime_type"] = "application/json",
                ["schema"] = request.ResponseSchema.DeepClone()
            }
        };

        using var message = new HttpRequestMessage(HttpMethod.Post, options.BaseUrl + "/v1beta/interactions")
        {
            Content = JsonContent.Create(body)
        };
        message.Headers.Add("x-goog-api-key", options.ApiKey);
        if (!string.IsNullOrWhiteSpace(options.ApiRevision)) message.Headers.Add("Api-Revision", options.ApiRevision);

        using var response = await http.SendAsync(message, cancellationToken);
        var status = (int)response.StatusCode;
        if (!response.IsSuccessStatusCode)
        {
            logger.LogWarning("Gemini request returned HTTP {Status}", status);
            return new GenerationResult(
                IsRetryableStatus(response.StatusCode) ? GenerationOutcome.Retryable : GenerationOutcome.Permanent,
                HttpStatus: status, RetryAfter: response.Headers.RetryAfter?.Delta);
        }

        JsonNode? root;
        try { root = JsonNode.Parse(await response.Content.ReadAsStringAsync(cancellationToken)); }
        catch (JsonException) { return new GenerationResult(GenerationOutcome.Permanent, HttpStatus: status); }
        return ParseResponse(root, status);
    }

    /// <summary>429 and 5xx are transient, other errors permanent.</summary>
    public static bool IsRetryableStatus(HttpStatusCode status) => (int)status == 429 || (int)status >= 500;

    /// <summary>Extracts the text of the "model_output" step; status "incomplete" means the token limit was hit.</summary>
    public static GenerationResult ParseResponse(JsonNode? root, int httpStatus = 200)
    {
        try { return ParseResponseCore(root, httpStatus); }
        catch (Exception ex) when (ex is InvalidOperationException or FormatException)
        {
            return new GenerationResult(GenerationOutcome.Permanent, HttpStatus: httpStatus); // unexpected node types
        }
    }

    private static GenerationResult ParseResponseCore(JsonNode? root, int httpStatus)
    {
        if (root is not JsonObject obj) return new GenerationResult(GenerationOutcome.Permanent, HttpStatus: httpStatus);
        if (string.Equals(obj["status"]?.GetValue<string>(), "incomplete", StringComparison.OrdinalIgnoreCase))
            return new GenerationResult(GenerationOutcome.Incomplete, HttpStatus: httpStatus);

        if (obj["steps"] is JsonArray steps)
        {
            foreach (var step in steps)
            {
                if (step?["type"]?.GetValue<string>() != "model_output" || step["content"] is not JsonArray content) continue;
                foreach (var part in content)
                    if (part?["type"]?.GetValue<string>() == "text" && part["text"]?.GetValue<string>() is { Length: > 0 } text)
                        return new GenerationResult(GenerationOutcome.Success, text, httpStatus);
            }
        }
        return new GenerationResult(GenerationOutcome.Permanent, HttpStatus: httpStatus);
    }
}
