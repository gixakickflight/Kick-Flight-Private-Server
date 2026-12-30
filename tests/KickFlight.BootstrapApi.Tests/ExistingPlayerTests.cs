using System.Net;
using System.Text;
using System.Text.Json;
using KickFlight.BootstrapApi.Otomo;
using KickFlight.BootstrapApi.PlayerStore;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace KickFlight.BootstrapApi.Tests;

// Players who existed before the move to otomo, and the guards that protect them.
public sealed class ExistingPlayerTests : IDisposable
{
    private const string Host = "kickflight-api.grenge.jp";
    private const string CommonCode = "1a837b9ee2ae11a07a0f529a4cd4b61c";

    private readonly FakeOtomoEconomy _economy = FakeOtomoEconomy.Start();
    private readonly List<WebApplicationFactory<Program>> _factories = [];

    [Fact]
    public async Task An_old_named_save_keeps_its_identity_and_is_granted_the_starter_once()
    {
        var host = Host_();
        var old = await SeedOldPlayerAsync(host, "Oldtimer");

        var startups = await Task.WhenAll(PostAsync(old, "/startup/index"), PostAsync(old, "/startup/index"));
        await PostAsync(old, "/startup/index");

        Assert.Equal(FakeOtomoEconomy.StarterDiscForce, _economy.BalanceOf(old.Account, "disc_force"));
        var store = host.Services.GetRequiredService<IPlayerStore>();
        var state = store.TryLoad(old.PlayerId)!;
        // The name stays; the kicker goes back to the one everybody owns, as otomo starts the economy empty.
        Assert.Equal(("Oldtimer", 1, 207), (state.UserName, state.KickerId, state.TutorialProgress));
        Assert.True(state.StarterDiscForcePaid);
        // Level 1: experience is not carried over, and the starter pays none.
        Assert.Equal((0L, 0), (_economy.BalanceOf(old.Account, "player_exp"), state.LevelRewarded));
        Assert.Equal(old.PlayerId, Assert.Single(store.FindOtomoPlayers([old.Account])).PlayerId);
        // The fields the new code no longer writes survive beside the save.
        Assert.Contains("\"Decks\"", File.ReadAllText(SavePath(old.PlayerId) + ".pre-otomo"));
    }

    [Fact]
    public async Task A_starter_grant_that_fails_is_paid_on_a_later_login()
    {
        var host = Host_();
        var old = await SeedOldPlayerAsync(host, "Unlucky");

        _economy.FailNextRequests = 1000;
        using (var response = await SendAsync(old, "/startup/index", null, null)) { }
        Assert.False(host.Services.GetRequiredService<IPlayerStore>().TryLoad(old.PlayerId)!.StarterDiscForcePaid);

        _economy.FailNextRequests = 0;
        await PostAsync(old, "/startup/index");

        Assert.Equal(FakeOtomoEconomy.StarterDiscForce, _economy.BalanceOf(old.Account, "disc_force"));
    }

    [Theory]
    [InlineData("off")]
    [InlineData("dryrun")]
    [InlineData("apply")]
    public async Task Legacy_loadout_is_written_only_when_the_import_is_applied(string mode)
    {
        var host = Host_(("Harness:LegacyImport", mode));
        var old = await SeedOldPlayerAsync(host, "Keeper" + mode);
        _economy.Seed(old.Account, items: [("disc:3010005", 1), ("disc:3010006", 1), ("disc:3010007", 1),
            ("disc:3010008", 1)]);
        // The session fake checks display ownership against the suite's shared economy.
        OtomoTestEnvironment.Economy.Seed(old.Account, items: [("honor:6010002", 1)]);

        await PostAsync(old, "/startup/index");
        await PostAsync(old, "/startup/index");

        var profile = host.Services.GetRequiredService<IOtomoProfile>();
        var identity = host.Services.GetRequiredService<IOtomoIdentity>();
        var token = (await identity.GetSessionForDeviceIdAsync(OtomoDeviceId.FromDeviceUuid(old.Uuid), default)).AccessToken;
        var loadout = Loadout.FromSession((await profile.GetOwnLoadoutAsync(token, default))!, GearRoll.None);
        var me = await profile.GetOwnProfileAsync(token, default);
        if (mode != "apply")
        {
            Assert.Equal(0, _economy.ItemsOf(old.Account, "honor:6010002"));
            Assert.Equal(0, Loadout.RollFromExt(me.Ext).GearId);
            Assert.Empty(loadout.GearsByCostume);
            Assert.Equal(1, loadout.ActiveDeck);
            return;
        }
        Assert.Equal(4010002, Loadout.RollFromExt(me.Ext).GearId);
        Assert.Equal(1, _economy.ItemsOf(old.Account, "honor:6010002"));
        Assert.Equal("honor:6010002", (await profile.GetDisplayAsync(token, default))["honor"]);
        Assert.Equal(2, loadout.ActiveDeck);
        Assert.Equal(new[] { 3010008, 3010007, 3010006, 3010005 }, loadout.DeckSets[2]);
        Assert.Equal(new[] { 4010001, 0, 0 }, loadout.GearsByCostume[2030101]);
        Assert.Contains("loadout", host.Services.GetRequiredService<IPlayerStore>().TryLoad(old.PlayerId)!.LegacyImported);
    }

    [Fact]
    public async Task A_resent_goods_shop_purchase_is_charged_once()
    {
        var host = Host_();
        var old = await SeedOldPlayerAsync(host, "Shopper");
        await PostAsync(old, "/startup/index");
        _economy.Seed(old.Account, balances: [("jetcoin", 500)]);

        await PostAsync(old, "/goodsShop/buy", new { goodsShopProductId = 2 }, "tap-1");
        await PostAsync(old, "/goodsShop/buy", new { goodsShopProductId = 2 }, "tap-1");

        Assert.Equal(400, _economy.BalanceOf(old.Account, "jetcoin"));
        Assert.Equal(1, _economy.BalanceOf(old.Account, "kicker_ticket"));
    }

    [Fact]
    public void A_claimed_row_is_not_adopted_and_a_corrupt_save_is_quarantined()
    {
        var root = Directory.CreateTempSubdirectory("kf-store-").FullName;
        try
        {
            var store = new JsonPlayerStore(NullLogger<JsonPlayerStore>.Instance, new Environment_(root));
            var first = store.ResolveGamePlayer("account-a", "device-1");
            var second = store.ResolveGamePlayer("account-b", "device-1");
            Assert.NotEqual(first, second);
            Assert.Equal(first, store.ResolveGamePlayer("account-a", "device-1"));

            var save = Path.Combine(root, "data", "users", $"{second}.json");
            File.WriteAllText(save, "{ broken");
            Assert.Null(store.TryLoad(second));
            var kept = Assert.Single(Directory.GetFiles(Path.GetDirectoryName(save)!, $"{second}.json.corrupt-*"));
            Assert.Equal("{ broken", File.ReadAllText(kept));
            store.Save(new SessionState { UserId = second.ToString() });
            Assert.Equal("{ broken", File.ReadAllText(kept));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Identity_without_a_token_secret_does_not_start_outside_development()
    {
        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseContentRoot(AppContext.BaseDirectory);
            builder.UseEnvironment(Environments.Production);
            builder.UseSetting("Otomo:Enabled", "true");
            builder.UseSetting("Otomo:TokenSecret", "");
        });

        var error = Assert.ThrowsAny<Exception>(() => factory.CreateClient());
        Assert.Contains("Otomo:TokenSecret", error.ToString());
    }

    private static string SavePath(long playerId) =>
        Path.Combine(AppContext.BaseDirectory, "data", "users", $"{playerId}.json");

    private WebApplicationFactory<Program> Host_(params (string Key, string Value)[] extra)
    {
        var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseContentRoot(AppContext.BaseDirectory);
            builder.UseSetting("Otomo:Economy:BaseUrl", _economy.BaseUrl);
            builder.UseSetting("Otomo:Economy:ProgressEnabled", "true");
            builder.UseSetting("Otomo:Economy:InternalBaseUrl", _economy.BaseUrl);
            builder.UseSetting("Otomo:Economy:ServiceKey", "kf-test-gameserver-key");
            foreach (var (key, value) in extra) builder.UseSetting(key, value);
        });
        _factories.Add(factory);
        return factory;
    }

    // A save as main wrote it, for a device that already owns a row, and then that device signing in.
    private async Task<Old> SeedOldPlayerAsync(WebApplicationFactory<Program> factory, string name)
    {
        var client = factory.CreateClient();
        var uuid = Guid.NewGuid().ToString("N");
        var playerId = factory.Services.GetRequiredService<IPlayerStore>().ResolvePlayerId(uuid);
        File.WriteAllText(SavePath(playerId), JsonSerializer.Serialize(new
        {
            UserId = playerId.ToString(),
            UserName = name,
            KickerId = 3,
            KickerCostumeId = 2030101,
            ActiveDeckNumber = 2,
            Decks = new Dictionary<int, int[]> { [2] = [3010008, 3010007, 3010006, 3010005] },
            CostumeGears = new Dictionary<int, int[]> { [2030101] = [4010001, 0, 0] },
            UserHonorIds = new[] { 6010000, 6010002 },
            HonorId = 6010002,
            PendingGear = new { KickerId = 3, GearId = 4010002 },
            ItemJetCoins = 208754
        }));

        var key = Encoding.ASCII.GetBytes("0123456789abcdef0123456789abcdef");
        var payload = JsonSerializer.Serialize(new { hash = Encoding.ASCII.GetString(key), uuid });
        using var request = new HttpRequestMessage(HttpMethod.Post, "/auth/index")
        {
            Content = new ByteArrayContent(D2CCodec.Encode(Encoding.UTF8.GetBytes(payload),
                Encoding.ASCII.GetBytes(CommonCode), new byte[16]))
        };
        request.Headers.Host = Host;
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(playerId.ToString(), response.Headers.GetValues("x-app-user-id").Single());
        client.DefaultRequestHeaders.Add("x-app-access-token", response.Headers.GetValues("x-app-access-token").Single());
        var account = OtomoTestEnvironment.Server.AccountFor(OtomoDeviceId.FromDeviceUuid(uuid))!;
        return new Old(client, key, uuid, account, playerId);
    }

    private static async Task<HttpResponseMessage> SendAsync(Old old, string path, object? body, string? cacheId)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = new ByteArrayContent(D2CCodec.Encode(
                Encoding.UTF8.GetBytes(body is null ? "{}" : JsonSerializer.Serialize(body)), old.Key, new byte[16]))
        };
        request.Headers.Host = Host;
        if (cacheId is not null) request.Headers.Add("x-app-response-cache-id", cacheId);
        return await old.Client.SendAsync(request);
    }

    private static async Task<JsonElement> PostAsync(Old old, string path, object? body = null, string? cacheId = null)
    {
        using var response = await SendAsync(old, path, body, cacheId);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("0", response.Headers.GetValues("x-app-status-code").Single());
        using var document = JsonDocument.Parse(D2CCodec.Decode(await response.Content.ReadAsByteArrayAsync(), old.Key));
        return document.RootElement.Clone();
    }

    public void Dispose()
    {
        foreach (var factory in _factories) factory.Dispose();
    }

    private sealed record Old(HttpClient Client, byte[] Key, string Uuid, string Account, long PlayerId);

    private sealed class Environment_(string root) : IWebHostEnvironment
    {
        public string ContentRootPath { get; set; } = root;
        public string WebRootPath { get; set; } = root;
        public string ApplicationName { get; set; } = "test";
        public string EnvironmentName { get; set; } = "Development";
        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } =
            new Microsoft.Extensions.FileProviders.NullFileProvider();
        public Microsoft.Extensions.FileProviders.IFileProvider WebRootFileProvider { get; set; } =
            new Microsoft.Extensions.FileProviders.NullFileProvider();
    }
}
