using System.Net;
using System.Text;
using System.Text.Json;
using KickFlight.BootstrapApi;
using KickFlight.BootstrapApi.Otomo;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace KickFlight.BootstrapApi.Tests;

// The shop screen's DTO shapes and the gacha masters - the parts of the storefront that are the client's contract
// rather than a value. What a purchase or a draw *does* is economy's, and EconomyEndToEndTests covers that; these
// tests are here so a field the client deserializes cannot go missing while the value side is rewritten.
public sealed class ShopGachaTests : IClassFixture<ServerTestHostFixture>
{
    private const string Host = "kickflight-api.grenge.jp";
    private const string CommonCode = "1a837b9ee2ae11a07a0f529a4cd4b61c";

    // The Item master rows the round adds on top of the four legacy counters.
    private const int GearMaterialItemId = 5;      // GoodsType 202, the gear stamps the gear screen counts

    private readonly WebApplicationFactory<Program> _factory;
    private readonly FakeOtomoEconomy _economy = OtomoTestEnvironment.Economy;

    public ShopGachaTests(ServerTestHostFixture fixture)
    {
        _factory = fixture.Factory;
    }

    [Fact]
    public async Task Startup_grants_every_master_stamp_once_to_new_and_returning_players()
    {
        var expected = LoadMasterIds("masters_stamp.json");
        var session = await CreateSessionAsync();

        // First call is the brand-new player, the second the same player once stored.
        for (var call = 0; call < 2; call++)
        {
            var stamps = (await PostAsync(session, "/startup/index", null)).GetProperty("userStampList").EnumerateArray().ToList();
            var ids = stamps.Select(stamp => stamp.GetProperty("stampId").GetInt32()).ToList();

            Assert.Equal(expected.Count, ids.Count);
            Assert.Equal(expected.Order(), ids.Order());
            Assert.All(stamps, stamp => Assert.False(string.IsNullOrEmpty(stamp.GetProperty("registerDatetime").GetString())));
        }
    }

    [Fact]
    public async Task Every_sticker_has_one_kicker_and_situation_rows_so_the_picker_can_list_it()
    {
        var stickers = (await ReadMasterAsync("Stamp"))
            .Where(row => !row.GetProperty("defaultFlag").GetBoolean())
            .Select(row => row.GetProperty("id").GetInt32()).Order().ToList();
        var kickerRows = await ReadMasterAsync("KickerStamp");
        var situated = (await ReadMasterAsync("StampSituation"))
            .Select(row => row.GetProperty("stampId").GetInt32()).ToHashSet();
        var kickers = LoadMasterIds("masters_kicker.json").ToHashSet();

        Assert.Equal(stickers, kickerRows.Select(row => row.GetProperty("stampId").GetInt32()).Order());
        Assert.All(kickerRows, row => Assert.Contains(row.GetProperty("kickerId").GetInt32(), kickers));
        Assert.All(stickers, id => Assert.Contains(id, situated));
    }

    [Fact]
    public async Task Startup_carries_the_item_rows_with_no_stock_of_its_own()
    {
        // A player who owns nothing: the adapter has no demo stock to fall back on, so every counter is economy's
        // answer, and economy says zero. Row 6, the Disc Fragment counter, is left out while it is zero: the Discs
        // tab draws its fragment-exchange cell from it and nothing here converts fragments.
        var session = await CreateSessionAsync();
        var items = (await PostAsync(session, "/startup/index", null)).GetProperty("userItemList").EnumerateArray().ToList();

        Assert.Equal(7, items.Count);
        Assert.Equal(EconomyCatalog.ItemMasterIds.Where(id => id != EconomyCatalog.DiscFragmentItemId).ToArray(), items.Select(item => item.GetProperty("itemId").GetInt32()).ToArray());
        Assert.All(items, item => Assert.Equal(0, item.GetProperty("amount").GetInt32()));
    }

    [Theory]
    [InlineData("/goodsShop/read")]
    [InlineData("/gacha/read")]
    [InlineData("/gacha/discInformation")]
    [InlineData("/gacha/kickerInformation")]
    [InlineData("/goodsShop/reset")]
    [InlineData("/shop/prepare")]
    [InlineData("/shop/verify")]
    [InlineData("/shop/option")]
    [InlineData("/shop/birthday")]
    public async Task Endpoints_answer_status_zero_with_an_object(string path)
    {
        var session = await CreateSessionAsync();
        var body = await PostAsync(session, path, null);
        Assert.Equal(JsonValueKind.Object, body.ValueKind);
    }

    [Fact]
    public async Task Goods_shop_reset_repeats_the_item_list_and_lists_only_gear_chips()
    {
        var session = await CreateSessionAsync();
        var reset = await PostAsync(session, "/goodsShop/reset", null);

        Assert.Equal(7, reset.GetProperty("userItemList").GetArrayLength());
        var product = Assert.Single(reset.GetProperty("goodsShopProductList").EnumerateArray().ToList());
        Assert.Equal(3, product.GetProperty("id").GetInt32());
    }

    // The gacha DTOs, field for field: a missing field is a NullReferenceException while the client deserializes.
    [Fact]
    public async Task Draw_and_information_responses_carry_every_field_of_their_dto()
    {
        var session = await CreateSessionAsync();
        // Both draws are real rolls on economy, so this player needs both pools' price to draw once each.
        _economy.Seed(session.Account, balances: [("jetcoin", 700)]);

        var discDraw = await PostAsync(session, "/gacha/discDraw", new { gachaId = 1 });
        AssertFields(discDraw,
            "dropDiscList", "receivedUserDiscList", "receivedUserItemList", "userItemList", "gachaDropCountRewardList",
            "modelId", "effectTopImageFilename", "effectBottomImageFilename", "capsuleEffectType", "drawableCount",
            "drawableDatetime", "completedDisplayFlag", "userPresentList", "userMissionProgressList",
            "userDailyRandomMissionTaskList", "receivedRewardList", "premiumFlag");
        AssertFields(discDraw.GetProperty("dropDiscList")[0], "discId", "amount", "discForceAmount");
        // The client loads capsule/cp_<modelId> to open the draw; there is no cp_0, and it freezes without one.
        Assert.True(discDraw.GetProperty("modelId").GetInt32() > 0);
        Assert.False(discDraw.GetProperty("completedDisplayFlag").GetBoolean());

        var kickerDraw = await PostAsync(session, "/gacha/kickerDraw", new { gachaId = 1, count = 1 });
        AssertFields(kickerDraw,
            "dropKickerCostumeList", "receivedUserKickerList", "userItemList", "effectTopImageFilename",
            "effectBottomImageFilename", "userPresentList", "userMissionProgressList",
            "userDailyRandomMissionTaskList", "receivedRewardList", "gachaBoxStatus");
        AssertFields(kickerDraw.GetProperty("dropKickerCostumeList")[0], "kickerId", "kickerCostumeId");
        AssertFields(kickerDraw.GetProperty("receivedUserKickerList")[0], "kickerId", "kickerCostumeId", "userKickerCostumeList");
        AssertFields(kickerDraw.GetProperty("gachaBoxStatus"), "acquiredAmount", "totalAmount");

        var discInformation = await PostAsync(session, "/gacha/discInformation", new { gachaGroupId = 1 });
        AssertFields(discInformation,
            "informationText", "noticeText", "discGachaGroupInformationList", "dropDiscForceList", "lotteryDropDiscForceList");
        var group = discInformation.GetProperty("discGachaGroupInformationList")[0];
        AssertFields(group, "lotteryId", "name", "lotteryDiscRarityList", "lotteryDropDiscList");
        Assert.NotEmpty(group.GetProperty("lotteryDropDiscList").EnumerateArray().ToList());
        Assert.NotEmpty(group.GetProperty("lotteryDiscRarityList").EnumerateArray().ToList());
        AssertFields(group.GetProperty("lotteryDropDiscList")[0], "discId", "pickupFlag", "newFlag", "dropRate");

        var kickerInformation = await PostAsync(session, "/gacha/kickerInformation", new { gachaGroupId = 2 });
        AssertFields(kickerInformation, "informationText", "noticeText", "boxFlag", "sideBySideFlag", "pickupFlag", "lotteryDropKickerList");
        Assert.NotEmpty(kickerInformation.GetProperty("lotteryDropKickerList").EnumerateArray().ToList());
        AssertFields(kickerInformation.GetProperty("lotteryDropKickerList")[0], "kickerCostumeId", "pickupFlag", "newFlag", "dropRate");
    }

    // The home payload the shop screen is built from: HomeResponseData.discGachaGroupList / kickerGachaGroupList feed
    // ShopDiscScroller._data, so both must carry a group and a gacha row (an empty list is what made GetCellHeight
    // throw).
    [Fact]
    public async Task Home_lists_both_gacha_groups_and_the_gear_chip_product()
    {
        var session = await CreateSessionAsync();
        var home = await PostAsync(session, "/home/index", null);

        var discGroups = home.GetProperty("discGachaGroupList").EnumerateArray().ToList();
        var kickerGroups = home.GetProperty("kickerGachaGroupList").EnumerateArray().ToList();
        Assert.Single(discGroups);
        Assert.Single(kickerGroups);
        Assert.Equal(1, discGroups[0].GetProperty("gachaGroupId").GetInt32());
        Assert.Equal(2, kickerGroups[0].GetProperty("gachaGroupId").GetInt32());
        AssertFields(discGroups[0],
            "gachaGroupId", "name", "gachaType", "bannerImageFilename", "startDatetime", "endDatetime",
            "boxFlag", "stepFlag", "newFlag", "completedDisplayFlag", "remainingTimeDisplayFlag", "gachaList",
            "gachaDropCountRewardList");
        var discRows = discGroups[0].GetProperty("gachaList").EnumerateArray().ToList();
        Assert.Equal(2, discRows.Count);
        AssertFields(discRows[0],
            "id", "dropAmount", "drawableCount", "drawableDatetime", "costGoodsType", "costGoodsId", "costAmount",
            "gachaBoxStatus", "stepNumber", "effectTopImageFilename", "effectBottomImageFilename");
        // The disc tab's two buttons are economy's two disc pools, priced in Jet Coin (its client item id, GoodsType 101):
        // one draw, and the eleven-draw bundle at its single price.
        Assert.Equal(new[] { 1, 2 }, discRows.Select(row => row.GetProperty("id").GetInt32()).ToArray());
        Assert.Equal(new[] { 1, 11 }, discRows.Select(row => row.GetProperty("dropAmount").GetInt32()).ToArray());
        Assert.Equal(new[] { 300, 3000 }, discRows.Select(row => row.GetProperty("costAmount").GetInt32()).ToArray());
        Assert.All(discRows, row =>
        {
            Assert.Equal(101, row.GetProperty("costGoodsType").GetInt32());
            Assert.Equal(EconomyCatalog.JetCoinItemId, row.GetProperty("costGoodsId").GetInt32());
            Assert.True(row.GetProperty("drawableCount").GetInt32() > 0);
        });
        // The kicker gacha is economy's pool, and its banner carries the pool's own price.
        Assert.Equal(101, kickerGroups[0].GetProperty("gachaList")[0].GetProperty("costGoodsType").GetInt32());
        Assert.Equal(300, kickerGroups[0].GetProperty("gachaList")[0].GetProperty("costAmount").GetInt32());

        // The Exchange tab lists the allow-listed product only (DemoSessionApi.Shop.cs, ListedGoodsShopProductIds).
        var product = Assert.Single(home.GetProperty("goodsShopProductList").EnumerateArray().ToList());
        Assert.Equal(3, product.GetProperty("id").GetInt32());
        // The exchange popups are worded for a Jet Coin price (config/i18n).
        Assert.Equal(101, product.GetProperty("costGoodsType").GetInt32());
        Assert.Empty(home.GetProperty("shopProductList").EnumerateArray().ToList());
    }

    [Theory]
    [InlineData("GachaGroup")]
    [InlineData("DiscGacha")]
    [InlineData("KickerGacha")]
    [InlineData("LotteryCost")]
    [InlineData("LotteryDiscRarity")]
    [InlineData("LotteryDropDisc")]
    [InlineData("LotteryDropKicker")]
    [InlineData("LotteryDiscDropAmount")]
    [InlineData("LotteryDropCountReward")]
    [InlineData("LotteryGearRarity")]
    public async Task Gacha_masters_are_served_and_decrypt_to_a_non_empty_array(string masterName)
    {
        using var client = _factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/demo-master/{masterName}");
        request.Headers.Host = Host;
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var decrypted = D2CCodec.Decode(await response.Content.ReadAsByteArrayAsync(), Encoding.ASCII.GetBytes(CommonCode));
        using var document = JsonDocument.Parse(decrypted);
        var rows = document.RootElement.EnumerateArray().ToList();
        Assert.NotEmpty(rows);
        Assert.All(rows, row => Assert.True(row.TryGetProperty("id", out _), $"{masterName} row without id"));
    }

    // LotteryDropDisc has to cover the whole disc master: the disc tab's information page lists it.
    [Fact]
    public async Task Lottery_drop_disc_covers_every_disc_and_lottery_drop_kicker_every_costume()
    {
        var dropDisc = await ReadMasterAsync("LotteryDropDisc");
        var discIds = LoadMasterIds("masters_disc.json");
        Assert.Equal(discIds.Count, dropDisc.Count);
        Assert.Equal(discIds.OrderBy(id => id).ToArray(), dropDisc.Select(r => r.GetProperty("discId").GetInt32()).OrderBy(id => id).ToArray());
        // Uniform: every disc the same 1/N chance.
        Assert.All(dropDisc, row => Assert.Equal(1.0 / discIds.Count, row.GetProperty("dropRate").GetDouble(), 6));

        var dropKicker = await ReadMasterAsync("LotteryDropKicker");
        var costumeRowIds = LoadMasterIds("masters_kicker_costume.json");
        Assert.Equal(costumeRowIds.Count, dropKicker.Count);
        Assert.Equal(costumeRowIds.OrderBy(id => id).ToArray(),
            dropKicker.Select(r => r.GetProperty("kickerCostumeId").GetInt32()).OrderBy(id => id).ToArray());
    }

    // The Item master is served. The client resolves which userItemList row is Disc Force or Jet Coin by finding the
    // goods type in this master (GoodsUtil.get_DiscForceItemId: ItemMaster.Find(goodsType == 302).Id); a fresh install
    // with no Item master shows 0 for every counter and cannot pass the tutorial's build-up lesson.
    [Fact]
    public async Task Item_master_is_served_so_the_counters_resolve()
    {
        var rows = await ReadMasterAsync("Item");
        Assert.Contains(rows, r => r.GetProperty("goodsType").GetInt32() == JetCoinGoodsType && r.GetProperty("id").GetInt32() == 1010001);
        Assert.Contains(rows, r => r.GetProperty("goodsType").GetInt32() == 302 && r.GetProperty("id").GetInt32() == 3020001);
    }

    // GoodsType.JetCoinFree: the currency every goods shop product is priced in.
    private const int JetCoinGoodsType = 101;

    private static void AssertFields(JsonElement element, params string[] expected)
    {
        var actual = element.EnumerateObject().Select(p => p.Name).ToList();
        Assert.Equal(expected.Length, actual.Count);
        foreach (var name in expected)
        {
            Assert.Contains(name, actual);
        }
    }

    private async Task<List<JsonElement>> ReadMasterAsync(string masterName)
    {
        using var client = _factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/demo-master/{masterName}");
        request.Headers.Host = Host;
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var decrypted = D2CCodec.Decode(await response.Content.ReadAsByteArrayAsync(), Encoding.ASCII.GetBytes(CommonCode));
        using var document = JsonDocument.Parse(decrypted);
        return document.RootElement.EnumerateArray().Select(row => row.Clone()).ToList();
    }

    private static List<int> LoadMasterIds(string fileName)
    {
        var path = Path.Combine(RepositoryPaths.FindRoot(AppContext.BaseDirectory), "config", fileName);
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        return document.RootElement.EnumerateArray().Select(row => row.GetProperty("id").GetInt32()).ToList();
    }

    private async Task<DemoSession> CreateSessionAsync()
    {
        var client = _factory.CreateClient();
        var uuid = Guid.NewGuid().ToString("N");
        var key = Encoding.ASCII.GetBytes("0123456789abcdef0123456789abcdef");
        var payload = JsonSerializer.Serialize(new { hash = Encoding.ASCII.GetString(key), uuid });

        using var request = new HttpRequestMessage(HttpMethod.Post, "/auth/index")
        {
            Content = new ByteArrayContent(D2CCodec.Encode(Encoding.UTF8.GetBytes(payload), Encoding.ASCII.GetBytes(CommonCode), new byte[16]))
        };
        request.Headers.Host = Host;
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        client.DefaultRequestHeaders.Add("x-app-access-token", response.Headers.GetValues("x-app-access-token").Single());
        var account = OtomoTestEnvironment.Server.AccountFor(OtomoDeviceId.FromDeviceUuid(uuid)) ?? "";
        return new DemoSession(client, key, response.Headers.GetValues("x-app-user-id").Single(), account);
    }

    private static async Task<JsonElement> PostAsync(DemoSession session, string path, object? body, bool expectStatusZero = true)
    {
        var json = body is null ? "{}" : JsonSerializer.Serialize(body);
        using var request = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = new ByteArrayContent(D2CCodec.Encode(Encoding.UTF8.GetBytes(json), session.Key, new byte[16]))
        };
        request.Headers.Host = Host;
        using var response = await session.Client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(expectStatusZero ? "0" : "1", response.Headers.GetValues("x-app-status-code").Single());

        var decrypted = D2CCodec.Decode(await response.Content.ReadAsByteArrayAsync(), session.Key);
        using var document = JsonDocument.Parse(decrypted);
        return document.RootElement.Clone();
    }

    private sealed record DemoSession(HttpClient Client, byte[] Key, string UserId, string Account);
}
