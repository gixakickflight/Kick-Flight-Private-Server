namespace KickFlight.BootstrapApi.Tests;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using KickFlight.BootstrapApi;
using KickFlight.BootstrapApi.Otomo;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

// A master changed in /balance and published to otomo, as each client language downloads it.
[Collection("Matchmaking static state")]
public class PublishedMasterLanguagesTests
{
    private const string CommonCode = "1a837b9ee2ae11a07a0f529a4cd4b61c";
    private const string SessionKey = "0123456789abcdef0123456789abcdef";

    private const string SkillId = "10001";
    private const double NewCoefficient = 4.75;
    private const string ChangedKey = "common.agree";
    private const string ChangedKeyEnglish = "I fully agree";
    private const string NewCostumeName = "Freshly Renamed Costume";
    private const string HelpKey = "battleRuleDescription.scramble1";

    private static readonly string[] Translated = ["ja", "es", "pt", "zh"];
    private static readonly string?[] EnglishHeaders = ["fr", null];
    private static readonly string?[] AllHeaders = ["en", "ja", "es", "pt", "zh", "fr", null];
    private static readonly Dictionary<string, (string Settings, string Agree)> Texts = new()
    {
        ["ja"] = ("設定", "同意する"),
        ["es"] = ("Ajustes", "Aceptar"),
        ["pt"] = ("Ajustes", "Concordar"),
        ["zh"] = ("設定", "同意"),
    };

    private sealed record Download(string Version, Dictionary<string, string> Paths, Dictionary<string, string> Hashes);

    [Fact]
    public async Task PublishedReleaseReachesEveryLanguage_AndAReloadServesWhatARestartServes()
    {
        // A fake of its own: the suite's shared one must not see this release.
        await using var otomo = FakeOtomoSocial.Start();
        var cache = Directory.CreateTempSubdirectory("kf-published-masters-");
        try
        {
            using var running = Host(otomo, Path.Combine(cache.FullName, "running"));
            using var client = running.CreateClient();

            var before = new Dictionary<string, Download>();
            foreach (var header in AllHeaders) before[header ?? ""] = await DownloadAsync(client, header);
            Assert.NotEqual(NewCoefficient, await CoefficientAsync(client, before["en"]));

            var localization = MasterLocalization.Load(AppContext.BaseDirectory);
            var skills = RepositoryRows("kf.masters.skill");
            Row(skills, SkillId)["coefficient"] = NewCoefficient;
            var translations = RepositoryRows("kf.masters.translation");
            translations.OfType<JsonObject>().Single(r => (string)r["key"]! == ChangedKey)["text"] = ChangedKeyEnglish;
            var costumes = RepositoryRows("kf.masters.kicker_costume");
            // Two costumes every language translates: one gets renamed, the other is left alone.
            var translatedCostumes = costumes.OfType<JsonObject>()
                .Where(r => Translated.All(l => localization.Text(l, (string)r["costumeName"]!) != (string)r["costumeName"]!))
                .ToArray();
            var renamedId = translatedCostumes[0]["id"]!.ToString();
            var keptId = translatedCostumes[1]["id"]!.ToString();
            var keptName = (string)translatedCostumes[1]["costumeName"]!;
            translatedCostumes[0]["costumeName"] = NewCostumeName;

            otomo.ReplaceMasterRows("kf.masters.skill", skills.ToJsonString());
            otomo.ReplaceMasterRows("kf.masters.translation", translations.ToJsonString());
            otomo.ReplaceMasterRows("kf.masters.kicker_costume", costumes.ToJsonString());
            otomo.Release = "published-from-balance";
            Assert.True(await running.Services.GetRequiredService<OtomoMasters>().RefreshAsync(CancellationToken.None));

            var after = new Dictionary<string, Download>();
            foreach (var header in AllHeaders)
            {
                var language = header ?? "";
                var list = after[language] = await DownloadAsync(client, header);

                // A client downloads a table again only when its hash changes.
                Assert.NotEqual(before[language].Version, list.Version);
                Assert.NotEqual(before[language].Hashes["Skill"], list.Hashes["Skill"]);
                Assert.NotEqual(before[language].Hashes["KickerCostume"], list.Hashes["KickerCostume"]);
                // The reworded sentence is not shown to a language that translates its key, so its table is unchanged.
                Assert.Equal(header is not null && Texts.ContainsKey(header),
                    before[language].Hashes["Translation"] == list.Hashes["Translation"]);

                Assert.Equal(NewCoefficient, await CoefficientAsync(client, list));
                var names = await TableAsync(client, list.Paths["KickerCostume"]);
                Assert.Equal(NewCostumeName, (string)Row(names, renamedId)["costumeName"]!);
                Assert.Equal(header is null ? keptName : localization.Text(header, keptName),
                    (string)Row(names, keptId)["costumeName"]!);
            }

            foreach (var language in Translated)
            {
                var table = await TableAsync(client, after[language].Paths["Translation"]);
                Assert.Equal(Texts[language].Settings, Text(table, "setting.title"));
                // UI texts are matched by key, so a reworded English sentence keeps the existing translation.
                Assert.Equal(Texts[language].Agree, Text(table, ChangedKey));
            }

            var english = await TableAsync(client, after["en"].Paths["Translation"]);
            Assert.Equal("Settings", Text(english, "setting.title"));
            Assert.Equal(ChangedKeyEnglish, Text(english, ChangedKey));

            foreach (var header in EnglishHeaders)
            {
                var list = after[header ?? ""];
                Assert.All(list.Paths, entry => Assert.Equal($"/demo-master/{entry.Key}", entry.Value));
                var table = await TableAsync(client, list.Paths["Translation"]);
                Assert.Equal("Settings", Text(table, "setting.title"));
                Assert.Equal(ChangedKeyEnglish, Text(table, ChangedKey));
                Assert.NotEqual("", Text(table, HelpKey));
            }

            foreach (var language in new[] { "en", "ja", "es", "pt", "zh" })
            {
                var list = after[language];
                Assert.EndsWith("/Translation.banners", list.Paths["Translation"]);
                Assert.Equal("", Text(await TableAsync(client, list.Paths["Translation"]), HelpKey));
            }

            // iOS has no help pictures: it keeps the texts, in its language, and still gets the release.
            (string Name, string Value)[] ios = [("x-app-platform", "iOS"), ("x-app-asset-platform", "2")];
            foreach (var platform in ios)
            foreach (var header in AllHeaders)
            {
                var list = await DownloadAsync(client, header, platform);
                Assert.DoesNotContain(".banners", list.Paths["Translation"]);
                var table = await TableAsync(client, list.Paths["Translation"]);
                Assert.NotEqual("", Text(table, HelpKey));
                Assert.Equal(header is not null && Texts.TryGetValue(header, out var t) ? t.Agree : ChangedKeyEnglish,
                    Text(table, ChangedKey));
                Assert.Equal(NewCoefficient, await CoefficientAsync(client, list));
            }

            using var restarted = Host(otomo, Path.Combine(cache.FullName, "restarted"));
            using var restartedClient = restarted.CreateClient();
            foreach (var header in AllHeaders)
            {
                var fresh = await DownloadAsync(restartedClient, header);
                var reloaded = after[header ?? ""];
                Assert.Equal(reloaded.Version, fresh.Version);
                Assert.Equal(reloaded.Paths.OrderBy(e => e.Key), fresh.Paths.OrderBy(e => e.Key));
                Assert.Equal(reloaded.Hashes.OrderBy(e => e.Key), fresh.Hashes.OrderBy(e => e.Key));
            }
        }
        finally
        {
            cache.Delete(recursive: true);
        }
    }

    private static WebApplicationFactory<Program> Host(FakeOtomoSocial otomo, string cacheDirectory) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder => builder
            .UseContentRoot(AppContext.BaseDirectory)
            .UseSetting("Otomo:Masters:BaseUrl", otomo.BaseUrl)
            .UseSetting("Otomo:Masters:CacheDir", cacheDirectory));

    // The repository file behind a master namespace, which is what the fake publishes until a test replaces it.
    private static JsonArray RepositoryRows(string ns)
    {
        var root = RepositoryPaths.FindRoot(AppContext.BaseDirectory);
        var catalogue = JsonNode.Parse(File.ReadAllText(Path.Combine(root, "masters", "otomo", "namespaces.json")))!;
        var source = (string)catalogue["namespaces"]!.AsArray().Single(e => (string)e!["namespace"]! == ns)!["source"]!;
        return JsonNode.Parse(File.ReadAllText(Path.Combine(root, source)))!.AsArray();
    }

    private static JsonObject Row(JsonArray rows, string id) =>
        rows.OfType<JsonObject>().Single(r => r["id"]!.ToString() == id);

    private static string Text(JsonArray table, string key) =>
        (string)table.Single(r => (string)r!["key"]! == key)!["text"]!;

    private static async Task<double> CoefficientAsync(HttpClient client, Download list) =>
        (double)Row(await TableAsync(client, list.Paths["Skill"]), SkillId)["coefficient"]!;

    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, HttpMethod method, string path,
        byte[]? body = null, params (string Name, string? Value)[] headers)
    {
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Host = "kickflight-api.grenge.jp";
        foreach (var (name, value) in headers)
            if (value is not null) request.Headers.Add(name, value);
        if (body is not null) request.Content = new ByteArrayContent(body);
        var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return response;
    }

    private static async Task<Download> DownloadAsync(HttpClient client, string? language,
        (string Name, string Value) platform = default)
    {
        (string, string?)[] headers = platform.Name is null
            ? [(MasterLocalization.HeaderName, language)]
            : [(MasterLocalization.HeaderName, language), (platform.Name, platform.Value)];
        var auth = JsonSerializer.Serialize(new { hash = SessionKey, uuid = Guid.NewGuid().ToString("N") });
        using var authResponse = await SendAsync(client, HttpMethod.Post, "/auth/index",
            D2CCodec.Encode(Encoding.UTF8.GetBytes(auth), Encoding.ASCII.GetBytes(CommonCode), new byte[16]), headers);
        var token = authResponse.Headers.GetValues("x-app-access-token").Single();

        using var response = await SendAsync(client, HttpMethod.Post, "/download/master", [],
            [.. headers, ("x-app-access-token", token)]);
        var list = JsonNode.Parse(Encoding.UTF8.GetString(D2CCodec.Decode(await response.Content.ReadAsByteArrayAsync(),
            Encoding.ASCII.GetBytes(SessionKey))))!["masterDownloadList"]!.AsArray();
        return new Download(response.Headers.GetValues("x-app-master-hash").Single(),
            list.ToDictionary(e => (string)e!["name"]!, e => new Uri((string)e!["url"]!).AbsolutePath),
            list.ToDictionary(e => (string)e!["name"]!, e => (string)e!["hash"]!));
    }

    private static async Task<JsonArray> TableAsync(HttpClient client, string path)
    {
        // A plain GET without x-app-language, as the client's downloader sends it.
        using var response = await SendAsync(client, HttpMethod.Get, path);
        var bytes = D2CCodec.Decode(await response.Content.ReadAsByteArrayAsync(), Encoding.ASCII.GetBytes(CommonCode));
        return JsonNode.Parse(Encoding.UTF8.GetString(bytes))!.AsArray();
    }
}
