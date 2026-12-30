using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace KickFlight.BootstrapApi.Tests;

// Only a client that has the rule-help pictures (Android in en/es/ja/pt/zh) gets the strings drawn over them empty.
public sealed class HelpBannersTests : IDisposable
{
    private const string CommonCode = "1a837b9ee2ae11a07a0f529a4cd4b61c";

    private readonly WebApplicationFactory<Program> _factory = new WebApplicationFactory<Program>()
        .WithWebHostBuilder(builder => builder.UseContentRoot(AppContext.BaseDirectory));

    public void Dispose() => _factory.Dispose();

    [Theory]
    [InlineData("en", null, true)]
    [InlineData("es", "1", true)]
    [InlineData("ja", null, true)]
    [InlineData("pt", null, true)]
    [InlineData("ko", null, false)]
    [InlineData("zh", null, true)]
    [InlineData("zh", "2", false)]
    [InlineData("fr", null, false)]
    [InlineData("de", null, false)]
    [InlineData(null, null, false)]
    [InlineData("en", "2", false)]
    public async Task Page_texts_are_empty_only_for_clients_with_the_pictures(string? language, string? assetPlatform, bool blank)
    {
        using var client = _factory.CreateClient();

        // Sign in first; the session's answers are encoded with the hash it sent.
        const string sessionKey = "0123456789abcdef0123456789abcdef";
        using var auth = new HttpRequestMessage(HttpMethod.Post, "/auth/index")
        {
            Content = new ByteArrayContent(D2CCodec.Encode(
                Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { hash = sessionKey, uuid = Guid.NewGuid().ToString("N") })),
                Encoding.ASCII.GetBytes(CommonCode), new byte[16]))
        };
        auth.Headers.Host = "kickflight-api.grenge.jp";
        using var authResponse = await client.SendAsync(auth);
        var token = authResponse.Headers.GetValues("x-app-access-token").Single();

        async Task<HttpResponseMessage> Get(string path)
        {
            var list = path == "/download/master";
            using var request = new HttpRequestMessage(list ? HttpMethod.Post : HttpMethod.Get, path);
            if (list)
            {
                request.Content = new ByteArrayContent([]);
                request.Headers.Add("x-app-access-token", token);
            }
            request.Headers.Host = "kickflight-api.grenge.jp";
            if (language is not null) request.Headers.Add("x-app-language", language);
            if (assetPlatform is not null) request.Headers.Add("x-app-asset-platform", assetPlatform);
            var response = await client.SendAsync(request);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return response;
        }

        static async Task<JsonDocument> Decode(HttpResponseMessage response, string key) => JsonDocument.Parse(D2CCodec.Decode(
            await response.Content.ReadAsByteArrayAsync(), Encoding.ASCII.GetBytes(key)));

        using var listResponse = await Get("/download/master");
        var version = listResponse.Headers.GetValues("x-app-master-hash").Single();
        using var list = await Decode(listResponse, sessionKey);
        var url = list.RootElement.GetProperty("masterDownloadList").EnumerateArray()
            .Single(item => item.GetProperty("name").GetString() == "Translation").GetProperty("url").GetString()!;
        // ja/es/pt/zh have their own catalog under /demo-master/<language>/.
        var localized = MasterLocalization.Normalize(language) != MasterLocalization.English;
        var prefix = localized ? MasterLocalization.Normalize(language) + "/" : "";
        Assert.Equal($"/demo-master/{prefix}{(blank ? "Translation.banners" : "Translation")}", new Uri(url).AbsolutePath);

        using var translation = await Decode(await Get(new Uri(url).AbsolutePath), CommonCode);
        string? Text(string key) => translation.RootElement.EnumerateArray()
            .First(row => row.GetProperty("key").GetString() == key).GetProperty("text").GetString();
        Assert.Equal(blank, Text("battleRuleDescription.scramble1") == "");
        Assert.Equal("Flag Battle", Text("battleRuleDescription.flagBattle"));

        // Blanked and localized tables have their own version, so a client that changes language downloads them.
        var shared = _factory.Services.GetService(typeof(DemoSessionApi)) is DemoSessionApi api ? api.MasterVersion : null;
        Assert.Equal(blank || localized, version != shared);
    }
}
