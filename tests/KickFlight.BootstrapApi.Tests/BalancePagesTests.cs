using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using KickFlight.BootstrapApi.BalanceUpdates;
using KickFlight.BootstrapApi.ChatTranslation;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace KickFlight.BootstrapApi.Tests;

public sealed class BalancePagesTests : IDisposable
{
    private const string Admin = "/admin/balance-updates";
    private readonly string _directory = Directory.CreateTempSubdirectory("balance-pages-").FullName;
    private WebApplicationFactory<Program> _factory = null!;

    public void Dispose()
    {
        _factory?.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    private async Task<HttpClient> Start(ITextGenerationClient? translator = null)
    {
        _factory = TestHosts.New().WithWebHostBuilder(builder => builder
            .UseContentRoot(AppContext.BaseDirectory)
            .UseSetting(BalanceUpdatesAdmin.StoreDirKey, Path.Combine(_directory, "store"))
            .UseSetting("LatestInformation:FilePath", Path.Combine(_directory, "latest.json"))
            .UseSetting(MasterOverrides.ConfigurationKey, Path.Combine(_directory, "no-overrides"))
            .ConfigureTestServices(services =>
            {
                if (translator is not null) services.AddSingleton(translator);
            }));
        var client = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        await _factory.Services.GetRequiredService<BalanceUpdatesService>().Startup;
        return client;
    }

    private async Task<(int Status, JsonElement Body)> Send(
        string method, string path, object? body = null, IPAddress? remote = null)
    {
        var context = await _factory.Server.SendAsync(http =>
        {
            http.Request.Method = method;
            http.Request.Path = path;
            http.Request.Host = new("127.0.0.1", 8080);
            http.Connection.RemoteIpAddress = remote ?? IPAddress.Loopback;
            if (body is not null) http.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(body)));
        });
        var text = await new StreamReader(context.Response.Body).ReadToEndAsync();
        return (context.Response.StatusCode, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement);
    }

    private async Task<(string Id, int Revision)> Ok(string method, string path, object body)
    {
        var (status, response) = await Send(method, path, body);
        Assert.True(status == 200, $"{method} {path}: {status} {response}");
        return (response.GetProperty("id").GetString()!, response.GetProperty("revision").GetInt32());
    }

    private Task<(string Id, int Revision)> Create(string title, string body) =>
        Ok("POST", Admin + "/posts", new { actor = "ana", title, body });

    private Task<(string Id, int Revision)> Publish((string Id, int Revision) post) =>
        Ok("POST", $"{Admin}/posts/{post.Id}/publish", new { actor = "ana", revision = post.Revision });

    private Task<(string Id, int Revision)> Translate((string Id, int Revision) post, string language, string title, string body) =>
        Ok("PUT", $"{Admin}/posts/{post.Id}/translations/{language}", new { actor = "ana", revision = post.Revision, title, body });

    private static readonly Regex ImageSource = new("(<img [^>]*src=\")[^\"]*\"");

    private static string Decoded(string html) => WebUtility.HtmlDecode(html);

    [Fact]
    public async Task Nothing_unpublished_or_unpublished_again_is_public()
    {
        var client = await Start();
        var empty = await client.GetStringAsync("/updates/balance?lang=es");
        Assert.Contains("Todavía no se han publicado", Decoded(empty));

        var post = await Create("Secret draft", "hidden words");
        var list = await client.GetStringAsync("/updates/balance");
        Assert.DoesNotContain("Secret draft", list);
        using (var response = await client.GetAsync($"/updates/balance/{post.Id}"))
        {
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.DoesNotContain("hidden words", await response.Content.ReadAsStringAsync());
        }

        post = await Publish(post);
        post = await Ok("PUT", $"{Admin}/posts/{post.Id}",
            new { actor = "ana", revision = post.Revision, title = "Working title", body = "working words" });
        foreach (var path in new[] { "/updates/balance", $"/updates/balance/{post.Id}" })
        {
            var page = await client.GetStringAsync(path);
            Assert.Contains("hidden words", page);
            Assert.DoesNotContain("working words", page);
            Assert.DoesNotContain("Working title", page);
            Assert.DoesNotContain("Updated on", page);
        }

        post = await Publish(post);
        var republished = await client.GetStringAsync($"/updates/balance/{post.Id}");
        Assert.Contains("working words", republished);
        Assert.Contains("Updated on <time datetime=", republished);

        await Ok("POST", $"{Admin}/posts/{post.Id}/unpublish", new { actor = "ana", revision = post.Revision });
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/updates/balance/{post.Id}")).StatusCode);
        Assert.DoesNotContain("working words", await client.GetStringAsync("/updates/balance"));

        foreach (var id in new[] { "state", "..%2Fstate", new string('a', 32) })
        {
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/updates/balance/" + id)).StatusCode);
        }
    }

    /// <summary>Holds every request until released, then answers with the document it was given.</summary>
    private sealed class HeldTranslator : ITextGenerationClient
    {
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<GenerationResult> GenerateAsync(GenerationRequest request, CancellationToken cancellationToken)
        {
            await Release.Task.WaitAsync(cancellationToken);
            return new(GenerationOutcome.Success, request.UserText);
        }
    }

    [Fact]
    public async Task A_translation_finishing_after_publishing_reaches_the_public_page()
    {
        var translator = new HeldTranslator();
        var client = await Start(translator);
        var post = await Publish(await Create("Late title", "Late body"));
        var path = $"/updates/balance/{post.Id}?lang=es";
        const string notice = "aún no está traducida";
        Assert.Contains(notice, Decoded(await client.GetStringAsync(path)));

        translator.Release.SetResult();
        var page = "";
        for (var i = 0; i < 500; i++)
        {
            page = Decoded(await client.GetStringAsync(path));
            if (!page.Contains(notice)) break;
            await Task.Delay(10);
        }

        Assert.DoesNotContain(notice, page);
        Assert.Contains("Late body", page);
        Assert.DoesNotContain("class=\"body\" lang=", page);
        var published = _factory.Services.GetRequiredService<BalanceUpdatesService>().Get(post.Id).Published!;
        Assert.Equal((TranslationStates.Ready, published.SourceHash),
            (published.Translations["es"].State, published.Translations["es"].SourceHash));
    }

    [Fact]
    public async Task Every_language_shows_its_translation_or_the_original_with_a_notice()
    {
        var client = await Start();
        var post = await Create("Original title", "Original body");
        foreach (var language in new[] { "es", "ja", "zh" })
        {
            post = await Translate(post, language, $"Title {language}", $"Body {language}");
        }

        post = await Publish(post);
        var notices = new Dictionary<string, string>
        {
            ["es"] = "aún no está traducida", ["ja"] = "まだ翻訳されていない", ["zh"] = "尚未翻译", ["pt"] = "ainda não foi traduzida",
            ["en"] = "has not been translated",
        };
        foreach (var (language, notice) in notices)
        {
            var page = Decoded(await client.GetStringAsync($"/updates/balance/{post.Id}?lang={language}"));
            Assert.Contains($"<html lang=\"{language}\">", page);
            var translated = language is "es" or "ja" or "zh";
            Assert.Contains(translated ? $"Body {language}" : "Original body", page);
            Assert.Equal(language == "pt", page.Contains(notice));
            if (language == "pt") Assert.Contains("<div class=\"body\" lang=\"en\">", page);
        }

        // Editing the source makes the translations outdated; publishing must show the new original.
        post = await Ok("PUT", $"{Admin}/posts/{post.Id}",
            new { actor = "ana", revision = post.Revision, title = "Original title", body = "Changed body" });
        await Publish(post);
        var outdated = Decoded(await client.GetStringAsync($"/updates/balance/{post.Id}?lang=es"));
        Assert.Contains("Changed body", outdated);
        Assert.DoesNotContain("Body es", outdated);
        Assert.Contains(notices["es"], outdated);

        var store = new BalancePostStore(Path.Combine(_directory, "store"));
        foreach (var state in new[] { TranslationStates.Pending, TranslationStates.Failed })
        {
            var stored = store.LoadPost(post.Id)!;
            var translation = stored.Published!.Translations["es"];
            translation.State = state;
            translation.SourceHash = stored.Published.SourceHash;
            store.SavePost(stored);
            var page = Decoded(await client.GetStringAsync($"/updates/balance/{post.Id}?lang=es"));
            Assert.Contains("Changed body", page);
            Assert.Contains(notices["es"], page);
        }
    }

    [Theory]
    [InlineData(null, null, "en")]
    [InlineData(null, "pt-BR,pt;q=0.9,en;q=0.8", "pt")]
    [InlineData(null, "fr-FR, es;q=0.5, ja;q=0.7", "ja")]
    [InlineData(null, "ko", "en")]
    [InlineData("zh", "es", "zh")]
    [InlineData("xx\"><script>", "es", "es")]
    public async Task The_language_comes_from_the_query_then_the_browser(string? query, string? header, string expected)
    {
        var client = await Start();
        using var request = new HttpRequestMessage(
            HttpMethod.Get, "/updates/balance" + (query is null ? "" : "?lang=" + Uri.EscapeDataString(query)));
        if (header is not null) request.Headers.TryAddWithoutValidation("Accept-Language", header);
        using var response = await client.SendAsync(request);
        var page = await response.Content.ReadAsStringAsync();
        Assert.Contains($"<html lang=\"{expected}\">", page);
        Assert.DoesNotContain("<script", page);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        Assert.Equal(BalancePages.ContentSecurityPolicy, response.Headers.GetValues("Content-Security-Policy").Single());
        Assert.DoesNotContain("script-src", BalancePages.ContentSecurityPolicy);
    }

    [Fact]
    public async Task Titles_and_translations_are_encoded()
    {
        var client = await Start();
        var post = await Create("<script>alert(1)</script> \"x\"", "<img src=x onerror=alert(2)> [y](javascript:alert(3))");
        post = await Translate(post, "es", "</title><script>es</script>", "<a href=\"data:text/html,x\">z</a>");
        post = await Publish(post);
        foreach (var path in new[] { "/updates/balance?lang=en", $"/updates/balance/{post.Id}?lang=es", $"/updates/balance/{post.Id}?lang=en" })
        {
            var page = await client.GetStringAsync(path);
            Assert.DoesNotContain("<script", page);
            Assert.DoesNotContain("<img src=x", page);
            Assert.DoesNotContain("href=\"javascript", page);
            Assert.DoesNotContain("href=\"data", page);
        }
    }

    [Fact]
    public async Task The_preview_is_the_public_page_with_inlined_icons()
    {
        var client = await Start();
        var post = await Create("Changes to {{ Jay }}", "- {{ Jay }}: HP 1 → 2");
        post = await Translate(post, "es", "Cambios", "- {{ Jay }}");
        post = await Publish(post);

        foreach (var language in new[] { "es", "en", "ja" })
        {
            var (status, preview) = await Send("POST", $"{Admin}/posts/{post.Id}/preview", new { lang = language });
            Assert.Equal(200, status);
            var html = preview.GetProperty("html").GetString()!;
            var published = await client.GetStringAsync($"/updates/balance/{post.Id}?lang={language}");
            Assert.Contains("src=\"data:image/png;base64,", html);
            Assert.DoesNotContain("src=\"/", html);
            Assert.Contains("src=\"/updates/assets/kicker_", published);
            Assert.Equal(ImageSource.Replace(published, "$1\""), ImageSource.Replace(html, "$1\""));
            Assert.Equal(// Publishing without an API key leaves the other languages failed, never "outdated".
                language == "en" ? "source" : language == "es" ? "ready" : "failed",
                preview.GetProperty("translationState").GetString());
            Assert.Empty(preview.GetProperty("unknownNames").EnumerateArray());
        }

        var (_, unsaved) = await Send("POST", $"{Admin}/posts/{post.Id}/preview", new { lang = "es", body = "Unsaved {{ Jey }}" });
        Assert.Equal("Jey", unsaved.GetProperty("unknownNames")[0].GetProperty("name").GetString());
        Assert.Equal("outdated", unsaved.GetProperty("translationState").GetString());
        Assert.Contains("Unsaved Jey", unsaved.GetProperty("html").GetString());
        Assert.NotEmpty(unsaved.GetProperty("unknownNames")[0].GetProperty("suggestions").EnumerateArray());
        Assert.DoesNotContain("Unsaved", await client.GetStringAsync($"/updates/balance/{post.Id}"));
        var (_, stored) = await Send("GET", $"{Admin}/posts/{post.Id}");
        Assert.Equal(post.Revision, stored.GetProperty("revision").GetInt32());

        var (newStatus, fresh) = await Send("POST", Admin + "/preview", new { lang = "en", title = "New", body = "**new**" });
        Assert.Equal(200, newStatus);
        Assert.Contains("<strong>new</strong>", fresh.GetProperty("html").GetString());
        Assert.Equal("source", fresh.GetProperty("translationState").GetString());
        Assert.Equal(422, (await Send("POST", Admin + "/preview", new { lang = "fr" })).Status);
        Assert.Equal(422, (await Send("POST", Admin + "/preview", new { body = new string('x', 30001) })).Status);

        var remote = IPAddress.Parse("203.0.113.9");
        Assert.Equal(404, (await Send("POST", Admin + "/preview", new { lang = "en" }, remote)).Status);
        Assert.Equal(404, (await Send("POST", $"{Admin}/posts/{post.Id}/preview", new { lang = "en" }, remote)).Status);
    }

    [Fact]
    public async Task Icons_are_served_by_exact_name_only()
    {
        var client = await Start();
        using (var response = await client.GetAsync("/updates/assets/disc_3010001.png"))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("image/png", response.Content.Headers.ContentType?.MediaType);
            Assert.Equal("public, max-age=86400", response.Headers.CacheControl?.ToString());
            Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        }

        foreach (var name in new[]
                 {
                     "disc_1.png", "disc_3010001.PNG", "disc_3010001", "badge_1.png", "disc_..png", "..%2Fdisc_3010001.png",
                     "..%2F..%2Fappsettings.json", "disc_3010001.png%0A", "sub/disc_3010001.png",
                 })
        {
            // Paths outside the route end in the API's fallback, which answers 421 rather than 404.
            using var response = await client.GetAsync("/updates/assets/" + name);
            Assert.True(response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MisdirectedRequest, name);
        }
    }

    [Fact]
    public void Every_panel_icon_has_a_web_copy()
    {
        var root = RepositoryPaths.FindRoot(AppContext.BaseDirectory);
        var icons = Directory.GetFiles(Path.Combine(root, "tools", "balance", "icons"), "*.png")
            .Select(Path.GetFileName).Where(name => name!.StartsWith("disc_") || name.StartsWith("kicker_")).ToList();
        Assert.NotEmpty(icons);
        // A failure here means: run scripts/generate_balance_web_icons.py.
        Assert.All(icons, name => Assert.NotNull(BalanceIcons.Find(name!)));
    }

    [Fact]
    public async Task Announcements_keep_their_content_and_gain_tabs_in_every_mode()
    {
        var client = await Start();
        const string page = "<!doctype html><html><body><h1>News</h1></body></html>";
        const string external = "https://news.example.test/a?b=1&c=2";

        var text = await client.GetStringAsync("/updates?lang=es");
        Assert.Contains("<a href=\"/updates?lang=es\" aria-current=\"page\"", text);
        Assert.Contains("<a href=\"/updates/balance?lang=es\" style=", text);
        Assert.Contains(">Cambios de equilibrio</a>", text);
        Assert.Contains("<strong>Welcome to Fenix</strong>", text);
        Assert.Contains("aria-current=\"page\"", await client.GetStringAsync("/updates/balance"));

        // Nothing published: an operator's page or link is exactly as before.
        await Ok200(new { mode = "html", htmlContent = page });
        Assert.Equal(page, await client.GetStringAsync("/webview/information/index"));
        await Ok200(new { mode = "url", externalUrl = external });
        Assert.Equal(HttpStatusCode.Redirect, (await client.GetAsync("/webview/information/index")).StatusCode);

        await Publish(await Create("t", "b"));
        using (var response = await client.GetAsync("/webview/information/index?lang=pt"))
        {
            var tabbed = await response.Content.ReadAsStringAsync();
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Contains($"href=\"{WebUtility.HtmlEncode(external)}\"", tabbed);
            Assert.Contains("href=\"/updates/balance?lang=pt\"", tabbed);
        }

        await Ok200(new { mode = "html", htmlContent = page });
        using (var response = await client.GetAsync("/webview/information/index"))
        {
            var tabbed = await response.Content.ReadAsStringAsync();
            Assert.StartsWith(page, tabbed);
            Assert.Contains("href=\"/updates/balance?lang=en\"", tabbed);
            Assert.DoesNotContain("<script", tabbed[page.Length..]);
            Assert.Equal(LatestInformationState.HtmlContentSecurityPolicy,
                response.Headers.GetValues("Content-Security-Policy").Single());
        }

        // A page with a header has the tabs right under it, and is otherwise untouched.
        const string headed = "<!doctype html><html><body><header>F</header><h1>News</h1></body></html>";
        await Ok200(new { mode = "html", htmlContent = headed });
        var served = await client.GetStringAsync("/updates?lang=en");
        Assert.Equal(headed.Replace("</header>", "</header>" + BalancePages.Tabs("en", balance: false)), served);
        Assert.Contains("</header>" + BalancePages.Tabs("en", balance: true),
            await client.GetStringAsync("/updates/balance?lang=en"));

        async Task Ok200(object body) => Assert.Equal(200, (await Send("POST", "/admin/latest-information", body)).Status);
    }
}
