namespace KickFlight.BootstrapApi.Tests;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using KickFlight.BootstrapApi;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Logging;
using Xunit;

[Collection("Matchmaking static state")]
public class MasterLocalizationTests : IClassFixture<ServerTestHostFixture>
{
    private const string CommonCode = "1a837b9ee2ae11a07a0f529a4cd4b61c";
    private const string SessionKey = "0123456789abcdef0123456789abcdef";
    private const string Host = "kickflight-api.grenge.jp";
    private readonly HttpClient _client;

    public MasterLocalizationTests(ServerTestHostFixture host) => _client = host.Factory.CreateClient();

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string? language, byte[]? body = null, string? token = null, HttpClient? client = null)
    {
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Host = Host;
        if (language is not null) request.Headers.Add(MasterLocalization.HeaderName, language);
        if (token is not null) request.Headers.Add("x-app-access-token", token);
        if (body is not null) request.Content = new ByteArrayContent(body);
        var response = await (client ?? _client).SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return response;
    }

    private async Task<(string Hash, Dictionary<string, string> Urls, Dictionary<string, string> Hashes)> MasterListAsync(string? language)
    {
        var auth = JsonSerializer.Serialize(new { hash = SessionKey, uuid = Guid.NewGuid().ToString("N") });
        using var authResponse = await SendAsync(HttpMethod.Post, "/auth/index", language,
            D2CCodec.Encode(Encoding.UTF8.GetBytes(auth), Encoding.ASCII.GetBytes(CommonCode), new byte[16]));
        var token = authResponse.Headers.GetValues("x-app-access-token").Single();

        using var response = await SendAsync(HttpMethod.Post, "/download/master", language, [], token);
        var list = JsonNode.Parse(Encoding.UTF8.GetString(D2CCodec.Decode(await response.Content.ReadAsByteArrayAsync(),
            Encoding.ASCII.GetBytes(SessionKey))))!["masterDownloadList"]!.AsArray();
        return (response.Headers.GetValues("x-app-master-hash").Single(),
            list.ToDictionary(e => (string)e!["name"]!, e => new Uri((string)e!["url"]!).AbsolutePath),
            list.ToDictionary(e => (string)e!["name"]!, e => (string)e!["hash"]!));
    }

    private async Task<JsonArray> TableAsync(string path, HttpClient? client = null)
    {
        // A plain GET without x-app-language, as the client's downloader sends it.
        using var response = await SendAsync(HttpMethod.Get, path, null, client: client);
        var bytes = D2CCodec.Decode(await response.Content.ReadAsByteArrayAsync(), Encoding.ASCII.GetBytes(CommonCode));
        return JsonNode.Parse(Encoding.UTF8.GetString(bytes))!.AsArray();
    }

    private async Task<string> TextAsync(string path, string key) =>
        (string)(await TableAsync(path)).Single(r => (string)r!["key"]! == key)!["text"]!;

    [Fact]
    public async Task EachLanguageGetsItsOwnTextsAndHash()
    {
        var english = await MasterListAsync("en");
        var japanese = await MasterListAsync("ja");
        var spanish = await MasterListAsync("es");
        var portuguese = await MasterListAsync("pt");
        var chinese = await MasterListAsync("zh");

        Assert.Equal(5, new[] { english.Hash, japanese.Hash, spanish.Hash, portuguese.Hash, chinese.Hash }.Distinct().Count());
        Assert.Equal("設定", await TextAsync(chinese.Urls["Translation"], "setting.title"));
        // en, es and zh have help pictures (blanked table).
        Assert.Equal("/demo-master/Translation.banners", english.Urls["Translation"]);
        Assert.Equal("/demo-master/es/Translation.banners", spanish.Urls["Translation"]);
        Assert.Equal("/demo-master/zh/Translation.banners", chinese.Urls["Translation"]);

        const string key = "battleRuleType.flagBattle";
        Assert.Equal("Flag Flight", await TextAsync(english.Urls["Translation"], key));
        Assert.Equal("フラッグフライト", await TextAsync(japanese.Urls["Translation"], key));
        Assert.Equal("Ajustes", await TextAsync(spanish.Urls["Translation"], "setting.title"));
        Assert.Equal("Ajustes", await TextAsync(portuguese.Urls["Translation"], "setting.title"));

        var costumes = await TableAsync(spanish.Urls["KickerCostume"]);
        Assert.Contains(costumes, r => (string?)r!["costumeName"] == "Tsubame - Color estándar");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("fr")]
    [InlineData("xx/../es")]
    [InlineData("")]
    [InlineData("en-US")]
    [InlineData("ko")]
    public async Task OtherLanguagesFallBackToEnglish(string? language)
    {
        var other = await MasterListAsync(language);
        var english = await MasterListAsync("de");

        Assert.Equal(english.Hash, other.Hash);
        Assert.Equal(english.Urls, other.Urls);
    }

    [Theory]
    [InlineData("es-419", "es")]
    [InlineData("pt-BR", "pt")]
    [InlineData("pt_BR", "pt")]
    [InlineData("ja-JP", "ja")]
    [InlineData(" ES ", "es")]
    [InlineData("zh-CN", "zh")]
    [InlineData("zh-Hans", "zh")]
    [InlineData("zh-TW", "zh")]
    [InlineData("zh_Hant", "zh")]
    public async Task RegionalCodesUseTheirLanguage(string header, string language)
    {
        var regional = await MasterListAsync(header);
        var plain = await MasterListAsync(language);

        // Translation itself may differ: only the exact codes the client sends get the help-picture blanks.
        Assert.Equal(plain.Hashes.Where(h => h.Key != "Translation").OrderBy(h => h.Key),
            regional.Hashes.Where(h => h.Key != "Translation").OrderBy(h => h.Key));
    }

    [Fact]
    public async Task ClientsInDifferentLanguagesAtTheSameTimeDoNotMix()
    {
        string[] languages = ["es", "ja", "en", "pt", "zh"];
        var lists = await Task.WhenAll(Enumerable.Range(0, 25).Select(async i =>
            (Language: languages[i % 5], List: await MasterListAsync(languages[i % 5]))));

        var expected = new Dictionary<string, string>
        {
            ["es"] = "Ajustes", ["pt"] = "Ajustes", ["ja"] = "設定", ["en"] = "Settings", ["zh"] = "設定",
        };
        foreach (var group in lists.GroupBy(l => l.Language))
        {
            Assert.Single(group.Select(l => l.List.Hash).Distinct());
            Assert.Equal(expected[group.Key], await TextAsync(group.First().List.Urls["Translation"], "setting.title"));
        }
    }

    // A client holding the masters served before this change downloads a table again only when its hash changes:
    // English URLs are unchanged, and another language changes the hash of the tables it translates and no others.
    [Fact]
    public async Task OnlyTranslatedTablesDifferFromTheEnglishOnes()
    {
        // No help pictures for either header, so no blanked table is involved.
        var english = await MasterListAsync("fr");
        var spanish = await MasterListAsync("es-419");

        Assert.All(english.Urls, entry => Assert.Equal($"/demo-master/{entry.Key}", entry.Value));
        Assert.Equal(english.Urls.Keys.Order(), spanish.Urls.Keys.Order());
        Assert.All(spanish.Urls, entry => Assert.Equal($"/demo-master/es/{entry.Key}", entry.Value));
        Assert.NotEqual(english.Hashes["Translation"], spanish.Hashes["Translation"]);
        Assert.Equal(english.Hashes["Field"], spanish.Hashes["Field"]);
    }

    // The balance panel's Apply restarts the API with override files. Master columns are matched by their English
    // text, so a renamed one shows the new English; UI texts are matched by key, so they keep their translation.
    [Fact]
    public async Task OverriddenMastersAreLocalizedAfterARestart()
    {
        var root = Path.Combine(Path.GetTempPath(), "kf-master-i18n-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, "masters_translation.json"),
            """[{"id":1,"key":"setting.title","text":"Options"},{"id":2,"key":"brand.new","text":"New"},{"id":3,"key":"battleRuleDescription.scramble1","text":""}]""");
        try
        {
            using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder => builder
                .UseContentRoot(AppContext.BaseDirectory)
                .UseSetting(MasterOverrides.ConfigurationKey, root)
                // The test assembly turns otomo on for every host (OtomoTestEnvironment), and an otomo-owned table never
                // reads its override file.
                .UseSetting("Otomo:Masters:Enabled", "false"));
            using var client = factory.CreateClient();

            var spanish = await TableAsync("/demo-master/es/Translation", client);

            Assert.Equal(["Ajustes", "New", ""], spanish.Select(r => (string)r!["text"]!));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    // The rule help pictures exist for en/es/ja/pt/zh: those clients get their own language's table with the page texts
    // blanked; the other languages have no picture and keep the texts.
    [Theory]
    [InlineData("en", true)]
    [InlineData("es", true)]
    [InlineData("ja", true)]
    [InlineData("pt", true)]
    [InlineData("zh", true)]
    [InlineData("fr", false)]
    [InlineData("ko", false)]
    [InlineData("de", false)]
    public async Task HelpBannerClientsGetBlankPageTextsInTheirLanguage(string language, bool banners)
    {
        var list = await MasterListAsync(language);

        var table = await TableAsync(list.Urls["Translation"]);
        string Value(string key) => (string)table.Single(r => (string)r!["key"]! == key)!["text"]!;

        Assert.Equal(banners, list.Urls["Translation"].EndsWith("/Translation.banners", StringComparison.Ordinal));
        Assert.Equal(banners, Value("battleRuleDescription.scramble1") == "");
        var expected = language switch { "es" or "pt" => "Ajustes", "ja" or "zh" => "設定", _ => "Settings" };
        Assert.Equal(expected, Value("setting.title"));
    }

    // Game mode and match type names are translated, never kept as English brand names.
    [Theory]
    [InlineData("en", "Scramble", "Flag Flight", "Rapid Ball", "King of the Hill", "Regular Match", "Ranked Match", "Custom Match")]
    [InlineData("ja", "スクランブル", "フラッグフライト", "ラピッドボール", "キング・オブ・ザ・ヒル", "レギュラーマッチ", "ランカーマッチ", "カスタムマッチ")]
    [InlineData("es", "Barullo", "Vuelo de Banderas", "Bola Rápida", "Rey de la colina", "Partida normal", "Partida clasificatoria", "Partida personalizada")]
    [InlineData("pt", "Barulho", "Voo das Bandeiras", "Bola Veloz", "Rei da colina", "Partida normal", "Partida ranqueada", "Partida personalizada")]
    [InlineData("zh", "爭奪戰", "奪旗飛行", "極速球", "山丘之王", "常規比賽", "排位賽", "自訂比賽")]
    public async Task ModeAndMatchTypeNamesAreServedInTheClientLanguage(string language, string scramble, string flag,
        string ball, string hill, string regular, string ranked, string custom)
    {
        var list = await MasterListAsync(language);

        var table = await TableAsync(list.Urls["Translation"]);
        string Value(string key) => (string)table.Single(r => (string)r!["key"]! == key)!["text"]!;
        Assert.Equal(
            [scramble, flag, ball, regular, ranked, custom],
            new[] { "battleRuleType.scramble50", "battleRuleType.flagBattle", "battleRuleType.ballShoot",
                "common.battleRuleRegularMatch", "common.battleRuleRankerMatch", "common.battleRuleCustomMatch" }.Select(Value).ToArray());

        // King of the Hill rows are only served with KotH switched on; they go through the same per-key overlay.
        var koth = $$"""[{"id":1,"key":"koth.name","text":"King of the Hill"}]""";
        var localized = MasterLocalization.Load(AppContext.BaseDirectory).Localize(language, "Translation", koth) ?? koth;
        Assert.Equal(hill, (string)JsonNode.Parse(localized)![0]!["text"]!);

        var rules = (await TableAsync(list.Urls["BattleRule"])).Select(r => (string)r!["name"]!).ToHashSet();
        Assert.Superset(new HashSet<string> { scramble, flag, ball }, rules);

        // The mode's old names are gone from every served text.
        foreach (var name in new[] { "Translation", "BattleRule", "GuardianParameter" })
        {
            if (!list.Urls.ContainsKey(name)) continue;
            var served = (await TableAsync(list.Urls[name])).ToJsonString(new JsonSerializerOptions
                { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
            Assert.All(new[] { "Crystal Scramble", "クリスタルスクランブル", "Disputa de Cristales", "Disputa de Cristais", "水晶爭奪戰" },
                old => Assert.DoesNotContain(old, served, StringComparison.OrdinalIgnoreCase));
        }

        // The shop's gacha headers.
        var gachas = (await TableAsync(list.Urls["GachaGroup"])).Select(r => (string)r!["name"]!).ToArray();
        Assert.Equal(language == "en", gachas.Contains("Disc Gacha"));
    }

    [Fact]
    public void UntranslatedTextStaysEnglish()
    {
        var localization = MasterLocalization.Load(AppContext.BaseDirectory);

        var table = localization.Localize("es", "Translation",
            """[{"id":1,"key":"setting.title","text":"Settings"},{"id":2,"key":"not.translated","text":"Kept"}]""")!;

        Assert.Equal(["Ajustes", "Kept"], JsonNode.Parse(table)!.AsArray().Select(r => (string)r!["text"]!));
        Assert.Equal("Untranslated sentence", localization.Text("ja", "Untranslated sentence"));
        Assert.Null(localization.Localize("en", "Translation", "[]"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MissingTranslationFilesServeEnglishAndSaySo(bool emptyDirectory)
    {
        var root = Directory.CreateTempSubdirectory("kf-i18n-");
        try
        {
            File.WriteAllText(Path.Combine(root.FullName, "KickFlight.PrivateServer.sln"), "");
            if (emptyDirectory) Directory.CreateDirectory(Path.Combine(root.FullName, "config", "i18n"));
            var logger = new WarningLog();

            var localization = MasterLocalization.Load(root.FullName, logger);

            Assert.Null(localization.Localize("es", "Translation", """[{"id":1,"key":"setting.title","text":"Settings"}]"""));
            Assert.Equal("Latest Information", localization.Text("es", "Latest Information"));
            Assert.Contains("English masters", Assert.Single(logger.Warnings));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public void UnreadableTranslationFileIsSkippedWithAWarning()
    {
        var root = Directory.CreateTempSubdirectory("kf-i18n-");
        try
        {
            File.WriteAllText(Path.Combine(root.FullName, "KickFlight.PrivateServer.sln"), "");
            var i18n = Directory.CreateDirectory(Path.Combine(root.FullName, "config", "i18n")).FullName;
            File.CreateSymbolicLink(Path.Combine(i18n, "a.psv"), Path.Combine(i18n, "gone"));
            File.WriteAllText(Path.Combine(i18n, "b.psv"), "setting.title||設定|Ajustes|Ajustes|設定\n");
            var logger = new WarningLog();

            var localization = MasterLocalization.Load(root.FullName, logger);

            Assert.Contains("Ajustes", localization.Localize("es", "Translation", """[{"id":1,"key":"setting.title","text":"Settings"}]"""));
            Assert.Contains("a.psv", Assert.Single(logger.Warnings));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    private sealed class WarningLog : ILogger
    {
        public List<string> Warnings { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Warning) Warnings.Add(formatter(state, exception));
        }
    }
}
