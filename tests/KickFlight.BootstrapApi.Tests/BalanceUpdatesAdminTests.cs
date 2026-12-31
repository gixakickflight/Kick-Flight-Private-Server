using Xunit;
using System.Net;
using System.Text;
using System.Text.Json;
using KickFlight.BootstrapApi.BalanceUpdates;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace KickFlight.BootstrapApi.Tests;

public sealed class BalanceUpdatesAdminTests : IDisposable
{
    private const string Root = "/admin/balance-updates";
    private readonly string _directory = Directory.CreateTempSubdirectory("balance-admin-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private async Task<WebApplicationFactory<Program>> Server(string? storeDir = null)
    {
        var factory = TestHosts.New().WithWebHostBuilder(builder => builder
            .UseContentRoot(AppContext.BaseDirectory)
            .UseSetting(BalanceUpdatesAdmin.StoreDirKey, storeDir ?? _directory)
            // Overrides left on the machine must not change what these tests draft.
            .UseSetting(MasterOverrides.ConfigurationKey, Path.Combine(_directory, "no-overrides")));
        _ = factory.Server;
        await factory.Services.GetRequiredService<BalanceUpdatesService>().Startup;
        return factory;
    }

    private static async Task<(int Status, JsonElement Body)> Send(
        WebApplicationFactory<Program> factory, string method, string path, object? body = null,
        IPAddress? remote = null, string? proxyHeader = null)
    {
        var context = await factory.Server.SendAsync(http =>
        {
            http.Request.Method = method;
            http.Request.Path = path;
            http.Request.Host = new("127.0.0.1", 8080);
            http.Connection.RemoteIpAddress = remote ?? IPAddress.Loopback;
            if (proxyHeader is not null) http.Request.Headers[proxyHeader] = "198.51.100.1";
            if (body is not null)
            {
                http.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(body as string ?? JsonSerializer.Serialize(body)));
            }
        });
        var text = await new StreamReader(context.Response.Body).ReadToEndAsync();
        return (context.Response.StatusCode, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement);
    }

    [Fact]
    public async Task Every_route_rejects_remote_and_forwarded_callers()
    {
        await using var factory = await Server();
        var post = $"{Root}/posts/{new string('a', 32)}";
        var routes = new List<(string, string)>
        {
            ("GET", Root + "/status"), ("GET", Root + "/entities"), ("GET", Root + "/posts"), ("GET", post),
            ("POST", Root + "/posts"), ("PUT", post), ("PUT", post + "/translations/es"),
            ("POST", post + "/translations/es/accept"), ("POST", post + "/preview"), ("POST", Root + "/preview"),
        };
        routes.AddRange(new[] { "publish", "unpublish", "dismiss", "delete", "merge-auto" }
            .Select(action => ("POST", $"{post}/{action}")));

        var body = new { actor = "ana", revision = 1, title = "t", body = "b" };
        foreach (var (method, path) in routes)
        {
            foreach (var (remote, header) in new (IPAddress?, string?)[]
                     {
                         (IPAddress.Parse("203.0.113.9"), null), (null, "X-Forwarded-For"), (null, "X-Real-IP"),
                     })
            {
                var (status, response) = await Send(factory, method, path, body, remote, header);
                Assert.True(status == 404 && response.ValueKind == JsonValueKind.Undefined, $"{method} {path} {header}");
            }
        }

        Assert.DoesNotContain((await Send(factory, "GET", Root + "/posts")).Body.EnumerateArray(),
            p => p.GetProperty("createdBy").GetString() == "ana");
    }

    [Fact]
    public async Task Real_masters_give_a_publishable_corrections_draft()
    {
        await using var factory = await Server();
        var status = (await Send(factory, "GET", Root + "/status")).Body;
        Assert.Equal("ready", status.GetProperty("diffState").GetString());
        Assert.Equal(JsonValueKind.Null, status.GetProperty("storeError").ValueKind);
        // Without overrides every reference difference is a correction: there is no auto-draft.
        Assert.Equal(JsonValueKind.Null, status.GetProperty("autoDraftId").ValueKind);
        var id = BalanceUpdatesService.CorrectionsPostId;

        var draft = (await Send(factory, "GET", $"{Root}/posts/{id}")).Body;
        Assert.Equal("manual", draft.GetProperty("kind").GetString());
        var published = await Send(factory, "POST", $"{Root}/posts/{id}/publish",
            new { actor = "ana", revision = draft.GetProperty("revision").GetInt32() });
        Assert.Equal(200, published.Status);
        Assert.Equal("published", published.Body.GetProperty("status").GetString());
        Assert.NotEmpty((await Send(factory, "GET", Root + "/entities")).Body.EnumerateArray());
    }

    [Fact]
    public async Task Writes_report_machine_codes()
    {
        await using var factory = await Server();
        var created = await Send(factory, "POST", Root + "/posts", new { actor = "ana", title = "t", body = "b" });
        Assert.Equal(200, created.Status);
        var path = $"{Root}/posts/{created.Body.GetProperty("id").GetString()}";

        var stale = await Send(factory, "PUT", path, new { actor = "bo", revision = 9, title = "x" });
        Assert.Equal(409, stale.Status);
        Assert.Equal(1, stale.Body.GetProperty("currentRevision").GetInt32());
        Assert.Equal("ana", stale.Body.GetProperty("savedBy").GetString());

        var longTitle = await Send(factory, "PUT", path, new { actor = "bo", revision = 1, title = new string('x', 121) });
        Assert.Equal(422, longTitle.Status);
        Assert.Equal("title_too_long", longTitle.Body.GetProperty("errors")[0].GetProperty("code").GetString());

        Assert.Equal(413, (await Send(factory, "PUT", path, new string('x', BalanceUpdatesAdmin.MaxRequestBytes + 1))).Status);
        Assert.Equal(422, (await Send(factory, "PUT", path, "not json")).Status);
    }

    [Theory]
    [InlineData("..%2Fstate")]
    [InlineData("..")]
    [InlineData("../state")]
    [InlineData("..\\state")]
    [InlineData("state")]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    public async Task Path_traversal_ids_are_rejected(string id)
    {
        await using var factory = await Server();
        Assert.Equal(404, (await Send(factory, "GET", $"{Root}/posts/{id}")).Status);
        Assert.Equal(404, (await Send(factory, "POST", $"{Root}/posts/{id}/delete", new { actor = "a", revision = 1 })).Status);
        Assert.True(File.Exists(Path.Combine(_directory, "state.json")));
    }

    [Theory]
    [InlineData(true, "store_unwritable")]
    [InlineData(false, "store_unreadable")]
    public async Task A_broken_store_does_not_stop_the_server(bool unwritable, string code)
    {
        var storeDir = _directory;
        if (unwritable)
        {
            storeDir = Path.Combine(_directory, "a-file");
            File.WriteAllText(storeDir, "");
        }
        else
        {
            File.WriteAllText(Path.Combine(_directory, "state.json"), "{ broken");
        }

        await using var factory = await Server(storeDir);

        Assert.Equal(200, (await Send(factory, "GET", "/health/live")).Status);
        var status = (await Send(factory, "GET", Root + "/status")).Body;
        Assert.Equal("failed", status.GetProperty("diffState").GetString());
        Assert.Equal(code, status.GetProperty("storeError").GetString());
        if (unwritable)
        {
            var write = await Send(factory, "POST", Root + "/posts", new { actor = "a", title = "t", body = "b" });
            Assert.Equal(503, write.Status);
        }
        else
        {
            Assert.Equal("{ broken", File.ReadAllText(Path.Combine(_directory, "state.json")));
        }
    }
}
