using System.Text.Json;
using KickFlight.BootstrapApi.ChatTranslation;

namespace KickFlight.BootstrapApi.BalanceUpdates;

/// <summary>/admin/balance-updates: the same loopback-only rule as the other admin switches.</summary>
public static class BalanceUpdatesAdmin
{
    public const string StoreDirKey = "BalanceUpdates:StoreDir";
    public const string DefaultStoreDir = "data/balance-updates";
    public const int MaxRequestBytes = 128 * 1024;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private sealed record Write(int? Revision, string? Actor, string? Title, string? Body, string? SourceLang, string? Lang);

    public static IServiceCollection AddBalanceUpdates(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton(provider =>
        {
            var chat = provider.GetService<ChatTranslationOptions>() ?? ChatTranslationOptions.FromConfiguration(configuration);
            // A registered client is only for tests; the chat builds its own and is not affected.
            var client = provider.GetService<ITextGenerationClient>() ?? (chat.Enabled
                ? GeminiInteractionsClient.Create(chat, provider.GetRequiredService<ILogger<GeminiInteractionsClient>>())
                : null);
            return new BalanceTranslationQueue(
                () => provider.GetRequiredService<BalanceUpdatesService>(), client,
                BalanceTranslationOptions.FromConfiguration(configuration),
                provider.GetRequiredService<ILogger<BalanceTranslationQueue>>());
        });
        services.AddSingleton<IBalanceTranslationQueue>(provider => provider.GetRequiredService<BalanceTranslationQueue>());
        services.AddHostedService(provider => provider.GetRequiredService<BalanceTranslationQueue>());
        services.AddSingleton(provider =>
        {
            var root = provider.GetRequiredService<IWebHostEnvironment>().ContentRootPath;
            var configured = configuration[StoreDirKey];
            var store = new BalancePostStore(Path.Combine(
                root, string.IsNullOrWhiteSpace(configured) ? DefaultStoreDir : configured));
            // Resolved now: the startup diff may still run while the host is being disposed.
            var time = provider.GetRequiredService<TimeProvider>();
            return new BalanceUpdatesService(
                store,
                () => SnapshotExtractor.Extract(
                    BalanceMasters.Load(new MasterOverrides(configuration[MasterOverrides.ConfigurationKey], root), root),
                    time.GetUtcNow()),
                live => DiscReference.Load().ComposeBaseline(live),
                NameCatalog.Load(),
                provider.GetRequiredService<IBalanceTranslationQueue>(),
                time,
                provider.GetRequiredService<ILogger<BalanceUpdatesService>>(),
                () => SnapshotExtractor.Extract(
                    BalanceMasters.LoadShipped(root), time.GetUtcNow()));
        });
        return services;
    }

    public static void MapBalanceUpdatesAdmin(this WebApplication app)
    {
        const string root = "/admin/balance-updates";
        const string post = root + "/posts/{id}";

        Get(root + "/status", (service, _) => service.Status);
        Get(root + "/entities", (service, _) => service.Catalog.Entities);
        Get(root + "/posts", (service, _) => service.List());
        Get(post, (service, context) => service.Get(Route(context, "id")));

        app.MapPost(root + "/posts", Writing((service, _, w) => service.Create(w.Actor, w.Title, w.Body, w.SourceLang)));
        app.MapPut(post, Writing((service, context, w) =>
            service.Update(Route(context, "id"), w.Revision, w.Actor, w.Title, w.Body, w.SourceLang)));
        Action("publish", (service, id, w) => service.Publish(id, w.Revision, w.Actor));
        Action("unpublish", (service, id, w) => service.Unpublish(id, w.Revision, w.Actor));
        Action("dismiss", (service, id, w) => service.Dismiss(id, w.Revision, w.Actor));
        Action("delete", (service, id, w) => service.Delete(id, w.Revision, w.Actor));
        Action("merge-auto", (service, id, w) => service.MergeAuto(id, w.Revision, w.Actor));
        app.MapPut(post + "/translations/{lang}", Writing((service, context, w) => service.SetTranslation(
            Route(context, "id"), w.Revision, w.Actor, Route(context, "lang"), w.Title, w.Body)));
        app.MapPost(post + "/translations/{lang}/accept", Writing((service, context, w) => service.AcceptTranslation(
            Route(context, "id"), w.Revision, w.Actor, Route(context, "lang"))));
        app.MapPost(post + "/translations/{lang}/retry", Writing((service, context, w) => service.RetryTranslation(
            Route(context, "id"), w.Actor, Route(context, "lang"))));

        app.MapPost(post + "/preview", Writing((service, context, w) => BalancePages.PreviewPost(
            service, app.Services.GetRequiredService<TimeProvider>(), Route(context, "id"), w.Lang, w.Title, w.Body,
            w.SourceLang)));
        app.MapPost(root + "/preview", Writing((service, _, w) => BalancePages.PreviewPost(
            service, app.Services.GetRequiredService<TimeProvider>(), null, w.Lang, w.Title, w.Body, w.SourceLang)));

        void Get(string pattern, Func<BalanceUpdatesService, HttpContext, object> handler) =>
            app.MapGet(pattern, (HttpContext context, BalanceUpdatesService service) =>
                !MaintenanceAdmin.IsLocalAdmin(context) ? Results.NotFound() : Run(() => handler(service, context)));

        void Action(string name, Func<BalanceUpdatesService, string, Write, object> handler) =>
            app.MapPost(post + "/" + name, Writing((service, context, w) => handler(service, Route(context, "id"), w)));
    }

    private static string Route(HttpContext context, string name) => context.Request.RouteValues[name] as string ?? "";

    private static Func<HttpContext, BalanceUpdatesService, Task<IResult>> Writing(
        Func<BalanceUpdatesService, HttpContext, Write, object> handler) => async (context, service) =>
    {
        if (!MaintenanceAdmin.IsLocalAdmin(context)) return Results.NotFound();

        // Read by hand: Kestrel's limit is the large one the diagnostic uploads need.
        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        int read;
        while ((read = await context.Request.Body.ReadAsync(chunk, context.RequestAborted)) > 0)
        {
            if (buffer.Length + read > MaxRequestBytes) return Failure(BalanceRequestException.Error(413, "request_too_large"));
            buffer.Write(chunk, 0, read);
        }

        Write? write;
        try
        {
            write = JsonSerializer.Deserialize<Write>(buffer.ToArray(), Json);
        }
        catch (JsonException)
        {
            write = null;
        }

        return write is null
            ? Failure(BalanceRequestException.Invalid("invalid_json"))
            : Run(() => handler(service, context, write));
    };

    private static IResult Run(Func<object> action)
    {
        try
        {
            return Results.Json(action());
        }
        catch (BalanceRequestException ex)
        {
            return Failure(ex);
        }
    }

    private static IResult Failure(BalanceRequestException ex) => Results.Json(ex.Body, statusCode: ex.StatusCode);
}
