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

        Assert.Equal(4, new[] { english.Hash, japanese.Hash, spanish.Hash, portuguese.Hash }.Distinct().Count());
        Assert.Equal("/demo-master/Translation", english.Urls["Translation"]);
        Assert.Equal("/demo-master/es/Translation", spanish.Urls["Translation"]);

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
    [InlineData("zh")]
    [InlineData("fr")]
    [InlineData("xx/../es")]
    [InlineData("")]
    [InlineData("en-US")]
    [InlineData("zh-TW")]
    public async Task OtherLanguagesFallBackToEnglish(string? language)
    {
        var other = await MasterListAsync(language);
        var english = await MasterListAsync("en");

        Assert.Equal(english.Hash, other.Hash);
        Assert.Equal(english.Urls, other.Urls);
    }

    [Theory]
    [InlineData("es-419", "es")]
    [InlineData("pt-BR", "pt")]
    [InlineData("pt_BR", "pt")]
    [InlineData("ja-JP", "ja")]
    [InlineData(" ES ", "es")]
    public async Task RegionalCodesUseTheirLanguage(string header, string language)
    {
        var regional = await MasterListAsync(header);
        var plain = await MasterListAsync(language);

        Assert.Equal(plain.Hash, regional.Hash);
        Assert.Equal(plain.Urls, regional.Urls);
    }

    [Fact]
    public async Task ClientsInDifferentLanguagesAtTheSameTimeDoNotMix()
    {
        string[] languages = ["es", "ja", "en", "pt"];
        var lists = await Task.WhenAll(Enumerable.Range(0, 24).Select(async i =>
            (Language: languages[i % 4], List: await MasterListAsync(languages[i % 4]))));

        var expected = new Dictionary<string, string>
        {
            ["es"] = "Ajustes", ["pt"] = "Ajustes", ["ja"] = "設定", ["en"] = "Settings",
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
        var english = await MasterListAsync("en");
        var spanish = await MasterListAsync("es");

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
                .UseSetting(MasterOverrides.ConfigurationKey, root));
            using var client = factory.CreateClient();

            var spanish = await TableAsync("/demo-master/es/Translation", client);

            Assert.Equal(["Ajustes", "New", ""], spanish.Select(r => (string)r!["text"]!));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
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
}
