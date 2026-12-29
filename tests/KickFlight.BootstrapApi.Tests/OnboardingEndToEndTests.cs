using System.Net;
using System.Text;
using System.Text.Json;
using KickFlight.BootstrapApi;
using KickFlight.BootstrapApi.Otomo;
using KickFlight.BootstrapApi.PlayerStore;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace KickFlight.BootstrapApi.Tests;

// A fresh account from /auth/index to /home/index, and the disc level-up, against the fake economy with the internal
// plane on (grants and consumes keyed and idempotent, as the real service is). Each test builds its own host because
// Tutorial:Ladder is read once at boot.
public sealed class OnboardingEndToEndTests : IDisposable
{
    private const string Host = "kickflight-api.grenge.jp";
    private const string CommonCode = "1a837b9ee2ae11a07a0f529a4cd4b61c";

    private readonly FakeOtomoEconomy _economy = OtomoTestEnvironment.Economy;
    private readonly string _keyFile = Path.Combine(Path.GetTempPath(), $"kf-gameserver-{Guid.NewGuid():N}.key");
    private readonly List<WebApplicationFactory<Program>> _factories = [];

    public OnboardingEndToEndTests() => File.WriteAllText(_keyFile, "test-gameserver-key");

    [Fact]
    public async Task A_fresh_account_is_paid_the_starter_disc_force_once()
    {
        var host = Host_(ladder: false);
        var session = await CreateSessionAsync(host);

        var first = await PostAsync(session, "/startup/index", null);
        var second = await PostAsync(session, "/startup/index", null);

        Assert.Equal(FakeOtomoEconomy.StarterDiscForce, ItemAmount(first, EconomyCatalog.DiscForceItemId));
        Assert.Equal(FakeOtomoEconomy.StarterDiscForce, ItemAmount(second, EconomyCatalog.DiscForceItemId));
        Assert.Equal(FakeOtomoEconomy.StarterDiscForce, _economy.BalanceOf(session.Account, "disc_force"));
        var grants = StarterGrantsFor(session.Account);
        // Paid once, and the save remembers it, so the second startup does not even ask.
        var grant = Assert.Single(grants);
        Assert.Contains($"\"key\":\"starter.disc_force:{session.Account}\"", grant.Body);
    }

    // A player from before the move to otomo has a name and an empty economy, so the name does not withhold it.
    [Fact]
    public async Task An_account_that_already_has_a_name_is_paid_the_starter_once()
    {
        var host = Host_(ladder: false);
        var session = await CreateSessionAsync(host);
        await PostAsync(session, "/tutorial/end", new { name = "Veteran" });

        var startup = await PostAsync(session, "/startup/index", null);
        await PostAsync(session, "/startup/index", null);

        Assert.Equal(FakeOtomoEconomy.StarterDiscForce, ItemAmount(startup, EconomyCatalog.DiscForceItemId));
        Assert.Single(StarterGrantsFor(session.Account));
    }

    // A row main's server wrote: a name, a kicker and no otomo account.
    private static string LegacyPlayer(WebApplicationFactory<Program> host, string name)
    {
        var uuid = Guid.NewGuid().ToString("N");
        var store = host.Services.GetRequiredService<IPlayerStore>();
        var id = store.ResolvePlayerId(uuid);
        store.Save(new SessionState { UserId = id.ToString(), UserName = name, KickerId = 5, KickerCostumeId = 2050101 }, uuid);
        return uuid;
    }

    [Fact]
    public async Task A_player_from_before_otomo_keeps_their_name_and_is_given_what_a_new_player_starts_with()
    {
        var host = Host_(ladder: true);
        var name = "V" + Guid.NewGuid().ToString("N")[..9];
        var session = await CreateSessionAsync(host, LegacyPlayer(host, name));

        JsonElement startup = default;
        for (var visit = 0; visit < 2; visit++) startup = await PostAsync(session, "/startup/index", null);

        Assert.Equal(DemoSessionApi.TutorialStatusComplete, startup.GetProperty("tutorialProgressStatus").GetInt32());
        Assert.Equal(FakeOtomoEconomy.StarterDiscForce, ItemAmount(startup, EconomyCatalog.DiscForceItemId));
        Assert.Single(StarterGrantsFor(session.Account));
        Assert.Equal(1, _economy.ItemsOf(session.Account, "disc:3010013"));
        Assert.Equal(1, _economy.ItemsOf(session.Account, "skin:2010201"));
        Assert.Equal(name, OtomoTestEnvironment.Social.Ensure(session.Account).DisplayName);
        // The kicker they had selected on the old server is not theirs, so they are back on the first one.
        var store = host.Services.GetRequiredService<IPlayerStore>();
        Assert.Equal(1, store.TryLoad(store.ResolveGamePlayer(session.Account, ""))!.KickerId);
        var home = await PostAsync(session, "/home/index", null);
        Assert.Equal(name, home.GetProperty("userPlayer").GetProperty("name").GetString());
    }

    [Fact]
    public async Task A_returning_player_whose_name_is_taken_chooses_another_and_still_gets_everything()
    {
        var host = Host_(ladder: true);
        var name = "T" + Guid.NewGuid().ToString("N")[..9];
        await PostAsync(await CreateSessionAsync(host), "/tutorial/end", new { name });
        var session = await CreateSessionAsync(host, LegacyPlayer(host, name));

        var startup = await PostAsync(session, "/startup/index", null);
        Assert.Equal(DemoSessionApi.TutorialStatusInputName, startup.GetProperty("tutorialProgressStatus").GetInt32());
        Assert.Equal(1, _economy.ItemsOf(session.Account, "disc:3010013"));

        await PostAsync(session, "/tutorial/end", new { name = name + "2" });
        var named = await PostAsync(session, "/startup/index", null);
        Assert.Equal(DemoSessionApi.TutorialStatusComplete, named.GetProperty("tutorialProgressStatus").GetInt32());
        Assert.Single(StarterGrantsFor(session.Account));
    }

    [Fact]
    public async Task By_default_a_fresh_account_takes_the_short_onboarding_to_home()
    {
        var host = Host_(ladder: null);
        var session = await CreateSessionAsync(host);

        var startup = await PostAsync(session, "/startup/index", null);
        Assert.Equal(DemoSessionApi.TutorialStatusInputName, startup.GetProperty("tutorialProgressStatus").GetInt32());
        // The name window preselects the first owned kicker other than kicker 1.
        Assert.Contains(startup.GetProperty("userKickerList").EnumerateArray(),
            kicker => kicker.GetProperty("kickerId").GetInt32() != 1);

        await PostAsync(session, "/tutorial/end", new { name = "Shorty" });
        var named = await PostAsync(session, "/startup/index", null);
        Assert.Equal(DemoSessionApi.TutorialStatusComplete, named.GetProperty("tutorialProgressStatus").GetInt32());
        var home = await PostAsync(session, "/home/index", null);
        Assert.Equal("Shorty", home.GetProperty("userPlayer").GetProperty("name").GetString());
    }

    [Fact]
    public async Task The_ladder_is_not_offered_to_an_account_that_cannot_pay_the_build_up_lesson()
    {
        // The starter pays 200 and the lesson disc (3010003, rarity 1, level 2 -> 3) costs 260: the client would
        // grey the button out and the tutorial could not continue, so the account gets the name window.
        var host = Host_(ladder: true);
        var session = await CreateSessionAsync(host);

        var startup = await PostAsync(session, "/startup/index", null);

        Assert.Equal(FakeOtomoEconomy.StarterDiscForce, ItemAmount(startup, EconomyCatalog.DiscForceItemId));
        Assert.Equal(DemoSessionApi.TutorialStatusInputName, startup.GetProperty("tutorialProgressStatus").GetInt32());
    }

    [Fact]
    public async Task With_the_ladder_on_a_fresh_account_walks_every_tutorial_step_to_home()
    {
        var host = Host_(ladder: true);
        var session = await CreateSessionAsync(host);
        // Enough for the lesson (260) on top of the starter (200).
        _economy.Seed(session.Account, balances: [("disc_force", 200)]);

        var startup = await PostAsync(session, "/startup/index", null);
        Assert.Equal(400, ItemAmount(startup, EconomyCatalog.DiscForceItemId));
        Assert.Equal(DemoSessionApi.TutorialStatusStart, startup.GetProperty("tutorialProgressStatus").GetInt32());

        // TutorialStartResponseData: every kicker the kicker-change step can show, each with a costume.
        var start = await PostAsync(session, "/tutorial/start", null);
        var kickers = start.GetProperty("userKickerList").EnumerateArray().ToList();
        Assert.Contains(kickers, kicker => kicker.GetProperty("kickerId").GetInt32() != 1);
        Assert.All(kickers, kicker => Assert.NotEmpty(kicker.GetProperty("userKickerCostumeList").EnumerateArray()));

        for (var status = 101; status <= 112; status++)
        {
            await PostAsync(session, "/tutorial/battleProgress", new { tutorialProgressStatus = status });
        }
        await PostAsync(session, "/tutorial/battleEnd", null);
        Assert.Equal(113, (await PostAsync(session, "/startup/index", null)).GetProperty("tutorialProgressStatus").GetInt32());

        // TutorialCapsuleOpenResponseData: the disc the capsule drops is in the received list, with every column.
        var capsule = await PostAsync(session, "/tutorial/capsuleOpen", null);
        AssertMembers(capsule, "dropDiscList", "receivedUserDiscList", "receivedUserItemList", "userPresentList",
            "receivedRewardList");
        var dropped = Assert.Single(capsule.GetProperty("dropDiscList").EnumerateArray().ToList());
        var received = Assert.Single(capsule.GetProperty("receivedUserDiscList").EnumerateArray().ToList());
        Assert.Equal(dropped.GetProperty("discId").GetInt32(), received.GetProperty("discId").GetInt32());
        AssertUserDisc(received);

        // TutorialDiscBuildupResponseData: the client's own placeholder disc, one level up, nothing spent.
        var lesson = await PostAsync(session, "/tutorial/discBuildup", new { discId = DemoSessionApi.TutorialDeckDiscIds[0] });
        var lessonDisc = lesson.GetProperty("userDisc");
        AssertUserDisc(lessonDisc);
        Assert.Equal(3010003, lessonDisc.GetProperty("discId").GetInt32());
        Assert.Equal(3, lessonDisc.GetProperty("level").GetInt32());
        Assert.Equal(1, lessonDisc.GetProperty("amount").GetInt32());
        Assert.Equal(EconomyCatalog.DiscForceItemId, lesson.GetProperty("userItem").GetProperty("itemId").GetInt32());
        Assert.Equal(400, lesson.GetProperty("userItem").GetProperty("amount").GetInt32());
        Assert.Equal(400, _economy.BalanceOf(session.Account, "disc_force"));
        Assert.Equal(0, _economy.ItemsOf(session.Account, "disc:3010003"));

        var draw = await PostAsync(session, "/tutorial/gachaDiscDraw", null);
        AssertMembers(draw, "dropDiscList", "receivedUserDiscList", "receivedUserItemList", "userItemList", "modelId",
            "capsuleEffectType", "userPresentList", "receivedRewardList");
        // Eight counters, less the Disc Fragment row, which is left out while it is zero.
        Assert.Equal(7, draw.GetProperty("userItemList").GetArrayLength());
        // capsule/cp_0000 does not exist; the client dereferences the instantiated capsule unchecked.
        Assert.True(draw.GetProperty("modelId").GetInt32() > 0);
        // The client moves on to the kicker lesson only when the rewards name a kicker ticket; none is granted.
        var ticket = Assert.Single(draw.GetProperty("receivedRewardList").EnumerateArray().ToList(),
            reward => reward.GetProperty("goodsType").GetInt32() == 401);
        Assert.Equal(4010001, ticket.GetProperty("goodsId").GetInt32());
        Assert.Equal(1, ticket.GetProperty("amount").GetInt32());
        Assert.Equal(0, _economy.ItemsOf(session.Account, "kicker_ticket"));

        var kickerDraw = await PostAsync(session, "/tutorial/gachaKickerDraw", null);
        AssertMembers(kickerDraw, "receivedUserKickerList", "userItemList", "userPresentList", "receivedRewardList");
        // The client shows receivedUserKickerList[i].kickerCostumeId as the drop: it must be the granted skin
        // (tutorial.kicker = skin:2010201), not kicker 1's standard colour that every account already has.
        var shown = Assert.Single(kickerDraw.GetProperty("receivedUserKickerList").EnumerateArray().ToList());
        Assert.Equal(1, shown.GetProperty("kickerId").GetInt32());
        Assert.Equal(2010201, shown.GetProperty("kickerCostumeId").GetInt32());
        Assert.Contains(kickerDraw.GetProperty("receivedRewardList").EnumerateArray(), reward =>
            reward.GetProperty("goodsType").GetInt32() == 201 && reward.GetProperty("goodsId").GetInt32() == 2010201);

        await PostAsync(session, "/tutorial/kickerChange", new { kickerId = 2, kickerCostumeId = 2020101 });
        var beforeName = await PostAsync(session, "/startup/index", null);
        Assert.Equal(DemoSessionApi.TutorialStatusInputName, beforeName.GetProperty("tutorialProgressStatus").GetInt32());
        // A client in the tutorial downloads no Mission masters, so it gets no mission rows and no badge, even with
        // a step economy says is claimable.
        Assert.Empty(beforeName.GetProperty("userMissionProgressList").EnumerateArray());
        var tutorialHome = await PostAsync(session, "/home/index", null);
        Assert.Empty(tutorialHome.GetProperty("userMissionProgressList").EnumerateArray());
        Assert.Equal(0, tutorialHome.GetProperty("userMissionTaskStatusNotification").GetProperty("completionCount").GetInt32());

        await PostAsync(session, "/tutorial/end", new { name = "Laddered" });
        var named = await PostAsync(session, "/startup/index", null);
        Assert.Equal(DemoSessionApi.TutorialStatusComplete, named.GetProperty("tutorialProgressStatus").GetInt32());
        // The tutorial's rewards are the player's: the disc and the skin, each paid once.
        Assert.Equal(1, _economy.ItemsOf(session.Account, "disc:3010013"));
        Assert.Equal(1, _economy.ItemsOf(session.Account, "skin:2010201"));
        Assert.Equal(400, ItemAmount(named, EconomyCatalog.DiscForceItemId));
        var home = await PostAsync(session, "/home/index", null);
        Assert.Equal("Laddered", home.GetProperty("userPlayer").GetProperty("name").GetString());

        // Started past the tutorial, the client has every master: the rows are served and the badge counts them.
        // (102 is the mission track the fake holds; the badge missions, 601xxxx, follow their own track.)
        var mission = Assert.Single(named.GetProperty("userMissionProgressList").EnumerateArray().ToList(),
            row => row.GetProperty("missionId").GetInt32() < BadgeCatalog.DefaultHonorId);
        Assert.Equal(102, mission.GetProperty("missionId").GetInt32());
        Assert.Equal(1, home.GetProperty("userMissionTaskStatusNotification").GetProperty("completionCount").GetInt32());
        var missions = await PostAsync(session, "/mission/index", null);
        var task = Assert.Single(Assert.Single(missions.GetProperty("userMissionProgressList").EnumerateArray().ToList(),
                row => row.GetProperty("missionId").GetInt32() == 102)
            .GetProperty("userMissionTaskStatusList").EnumerateArray().ToList());
        Assert.Equal(10201, task.GetProperty("missionTaskId").GetInt32());
        Assert.Equal(2, task.GetProperty("missionTaskStatus").GetInt32());
        Assert.EndsWith("Z", task.GetProperty("expirationDatetime").GetString());
    }

    [Fact]
    public async Task Disc_buildup_raises_a_level_spends_once_and_shows_the_new_counters()
    {
        var host = Host_(ladder: false);
        var session = await CreateSessionAsync(host);
        // Bombster (rarity 1), held at level 4: 4 -> 5 costs 1290 Disc Force and no duplicate (R totals 1, 1, 1, 1,
        // 2, ...), and 5 -> 6 is the first R step that spends one.
        _economy.Seed(session.Account, balances: [("disc_force", 3800)], items: [("disc:3010003", 1), ("disc_copy:3010003", 1)]);
        _economy.SeedLevel(session.Account, "disc:3010003", 4);
        var startup = await PostAsync(session, "/startup/index", null);
        Assert.Equal(4000, ItemAmount(startup, EconomyCatalog.DiscForceItemId));
        Assert.Equal(4, DiscRow(startup, 3010003).GetProperty("level").GetInt32());

        var raised = await PostAsync(session, "/disc/buildup", new { discId = 3010003 }, cacheId: "first-tap");
        Assert.Equal(5, raised.GetProperty("userDisc").GetProperty("level").GetInt32());
        Assert.Equal(2, raised.GetProperty("userDisc").GetProperty("amount").GetInt32());
        Assert.Equal(2710, raised.GetProperty("userItem").GetProperty("amount").GetInt32());
        AssertMembers(raised, "userDisc", "userItem", "userMissionProgressList");

        // The client's retry of that same request carries the same cache id: answered, not spent again.
        var retried = await PostAsync(session, "/disc/buildup", new { discId = 3010003 }, cacheId: "first-tap");
        Assert.Equal(5, retried.GetProperty("userDisc").GetProperty("level").GetInt32());
        Assert.Equal(2710, retried.GetProperty("userItem").GetProperty("amount").GetInt32());
        Assert.Equal(2710, _economy.BalanceOf(session.Account, "disc_force"));
        Assert.Single(ConsumesFor(session.Account));

        // A new tap is the next level: 5 -> 6 costs 1940 and one duplicate, and the disc itself stays.
        var next = await PostAsync(session, "/disc/buildup", new { discId = 3010003 }, cacheId: "second-tap");
        Assert.Equal(6, next.GetProperty("userDisc").GetProperty("level").GetInt32());
        Assert.Equal(770, next.GetProperty("userItem").GetProperty("amount").GetInt32());
        Assert.Equal(1, _economy.ItemsOf(session.Account, "disc:3010003"));
        Assert.Equal(0, _economy.ItemsOf(session.Account, "disc_copy:3010003"));
        // The duplicate left as a disc_copy item; the disc itself was not part of the price.
        var spentCopies = ConsumesFor(session.Account).Last().Body!;
        Assert.Contains("\"item\":\"disc_copy:3010003\"", spentCopies);
        Assert.DoesNotContain("\"item\":\"disc:3010003\"", spentCopies);
        // The client's amount is cumulative: the disc held plus the one copy the levels spent.
        Assert.Equal(2, next.GetProperty("userDisc").GetProperty("amount").GetInt32());

        var after = await PostAsync(session, "/startup/index", null);
        Assert.Equal(770, ItemAmount(after, EconomyCatalog.DiscForceItemId));
        Assert.Equal(6, DiscRow(after, 3010003).GetProperty("level").GetInt32());
        Assert.Equal(2, DiscRow(after, 3010003).GetProperty("amount").GetInt32());
    }

    // The owner's requirement, end to end: a draw that lands on a disc the player owns pays Disc Force AND grants a
    // copy of the disc (disc_copy:<id>, economy's copy_currency policy), and those copies are what the next level-up
    // spends. Moonball (3010014, rarity N), held at level 3: 3 -> 4 is the first N step that spends a copy (N totals
    // 1, 1, 1, 2, ...), one copy and 530 Disc Force.
    [Fact]
    public async Task Duplicate_disc_draws_grant_copies_and_disc_force_that_pay_for_a_level_up()
    {
        var host = Host_(ladder: false);
        var session = await CreateSessionAsync(host);
        _economy.Seed(session.Account, balances: [("jetcoin", 600), ("disc_force", 500)], items: [("disc:3010014", 1)]);
        _economy.SeedLevel(session.Account, "disc:3010014", 3);
        var startup = await PostAsync(session, "/startup/index", null);
        var forceBefore = ItemAmount(startup, EconomyCatalog.DiscForceItemId);
        Assert.Equal(3, DiscRow(startup, 3010014).GetProperty("level").GetInt32());
        Assert.Equal(1, DiscRow(startup, 3010014).GetProperty("amount").GetInt32());

        for (var draw = 1; draw <= 2; draw++)
        {
            var drawn = await PostAsync(session, "/gacha/discDraw", new { gachaId = 1 });
            var drop = Assert.Single(drawn.GetProperty("dropDiscList").EnumerateArray().ToList());
            Assert.Equal(3010014, drop.GetProperty("discId").GetInt32());
            Assert.Equal((int)FakeOtomoEconomy.DiscPoolDuplicateForce, drop.GetProperty("discForceAmount").GetInt32());
            // The receipt shows the disc with the copy counted in: the disc plus every copy held.
            var received = Assert.Single(drawn.GetProperty("receivedUserDiscList").EnumerateArray().ToList());
            Assert.Equal(3010014, received.GetProperty("discId").GetInt32());
            Assert.Equal(1 + draw, received.GetProperty("amount").GetInt32());
        }
        Assert.Equal(1, _economy.ItemsOf(session.Account, "disc:3010014"));
        Assert.Equal(2, _economy.ItemsOf(session.Account, "disc_copy:3010014"));
        Assert.Equal(forceBefore + 2 * FakeOtomoEconomy.DiscPoolDuplicateForce, _economy.BalanceOf(session.Account, "disc_force"));

        var listed = await PostAsync(session, "/startup/index", null);
        Assert.Equal(3, DiscRow(listed, 3010014).GetProperty("amount").GetInt32());

        var raised = await PostAsync(session, "/disc/buildup", new { discId = 3010014 }, cacheId: "dupes-tap");
        Assert.Equal(4, raised.GetProperty("userDisc").GetProperty("level").GetInt32());
        // Cumulative, as the client counts it: the disc held, the copy left, and the one the level spent.
        Assert.Equal(3, raised.GetProperty("userDisc").GetProperty("amount").GetInt32());
        Assert.Equal(forceBefore + 100 - 530, raised.GetProperty("userItem").GetProperty("amount").GetInt32());
        Assert.Equal(1, _economy.ItemsOf(session.Account, "disc:3010014"));
        Assert.Equal(1, _economy.ItemsOf(session.Account, "disc_copy:3010014"));
        Assert.Contains("\"item\":\"disc_copy:3010014\"", ConsumesFor(session.Account).Single().Body);
    }

    // A disc held with no copies cannot pay a step that needs copies, however the disc row itself reads: the price is
    // disc_copy items, never the disc.
    [Fact]
    public async Task Disc_buildup_without_copies_is_refused_for_a_step_that_needs_them()
    {
        var host = Host_(ladder: false);
        var session = await CreateSessionAsync(host);
        // Moonball (N) at level 3: 3 -> 4 needs one copy.
        _economy.Seed(session.Account, balances: [("disc_force", 5000)], items: [("disc:3010014", 1)]);
        _economy.SeedLevel(session.Account, "disc:3010014", 3);
        await PostAsync(session, "/startup/index", null);

        var (_, code, error) = await PostRefusedAsync(session, "/disc/buildup", new { discId = 3010014 });
        Assert.Equal("2502", code);
        Assert.Contains("copies", error.GetProperty("error").GetProperty("message").GetString());
        Assert.Empty(ConsumesFor(session.Account));
        Assert.Equal(1, _economy.ItemsOf(session.Account, "disc:3010014"));
    }

    // The disc-upgrade badge fact is the economy advance's answer, and nothing else.
    //
    // The disc-upgrade badge counts a verified level-up. It used to count the adapter's own write to the save's discLevels
    // key, then a counter in the adapter's badge tables; both are gone. The level is attrs.level on the disc's possession
    // in economy's inventory, the fact the adapter reports (item.upgraded) is POST /internal/economy/items/advance's
    // answer, and what it is worth is a tenant track. Both halves are asserted here, on the same request and the same
    // spend: with the advance answering, the fact is reported; with the advance unavailable, it is not - so the badge can
    // only be riding on economy's answer, not on anything this adapter decided locally.
    [Fact]
    public async Task A_disc_upgrade_counts_for_the_badges_only_when_the_economy_advance_answers_it()
    {
        var host = Host_(ladder: false);

        var session = await CreateSessionAsync(host);
        _economy.Seed(session.Account, balances: [("disc_force", 2000)], items: [("disc:3010003", 1), ("disc_copy:3010003", 4)]);
        await PostAsync(session, "/startup/index", null);

        var raised = await PostAsync(session, "/disc/buildup", new { discId = 3010003 }, cacheId: "badge-tap");
        Assert.Equal(3, raised.GetProperty("userDisc").GetProperty("level").GetInt32());

        // The advance names the possession, moves the levels the consume bought, and carries its own key: economy keys idempotency
        // per player across every operation, so a key shared with the consume would replay the consume instead.
        var advance = _economy.Requests.Last(call => call.Path == "/internal/economy/items/advance");
        Assert.Contains($"\"player_id\":\"{session.Account}\"", advance.Body);
        Assert.Contains("\"item_id\":\"disc:3010003\"", advance.Body);
        Assert.Contains("\"field\":\"level\"", advance.Body);
        Assert.Contains("\"by\":3", advance.Body); // the seeded disc has no attrs.level, so 0 -> the tapped level 3
        Assert.Contains("level-up-advance:", advance.Body);
        Assert.DoesNotContain("\"key\":\"level-up:", advance.Body);

        var counted = Assert.Single(_economy.FactReports, fact => fact.PlayerId == session.Account && fact.Fact == "item.upgraded");
        Assert.StartsWith("badge-upgrade:level-up-advance:", counted.Key);
        Assert.Equal("disc:3010003", counted.Fields.GetProperty("item").GetString());
        Assert.Equal(3, counted.Fields.GetProperty("level").GetInt64());
        Assert.False(counted.Replayed);

        // The same level-up with the advance refused: the charge still happens, and no badge is counted, because the
        // only thing that can tell the adapter the level moved is the answer that never arrived.
        var refused = await CreateSessionAsync(host);
        _economy.Seed(refused.Account, balances: [("disc_force", 2000)], items: [("disc:3010003", 1), ("disc_copy:3010003", 4)]);
        await PostAsync(refused, "/startup/index", null);
        _economy.AdvanceUnavailable = true;
        try
        {
            using var request = Request(refused, "/disc/buildup", new { discId = 3010003 }, "refused-tap");
            using var response = await refused.Client.SendAsync(request);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        }
        finally
        {
            _economy.AdvanceUnavailable = false;
        }

        Assert.DoesNotContain(_economy.FactReports, fact => fact.PlayerId == refused.Account && fact.Fact == "item.upgraded");
        // And the disc is where it was: a level the adapter could not be told about is not a level it writes itself.
        Assert.Equal(0, _economy.LevelOf(refused.Account, "disc:3010003"));
    }

    private static OtomoPlayer LinkOf(IPlayerStore store, string account) =>
        Assert.Single(store.FindOtomoPlayers([account]));

    [Fact]
    public async Task Disc_buildup_that_cannot_be_paid_is_refused_in_the_error_contract_and_changes_nothing()
    {
        var host = Host_(ladder: false);
        var session = await CreateSessionAsync(host);
        _economy.Seed(session.Account, items: [("disc:3010003", 1)]);
        await PostAsync(session, "/startup/index", null); // 200 starter Disc Force, below the 260 the level costs

        var (status, code, error) = await PostRefusedAsync(session, "/disc/buildup", new { discId = 3010003 });
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("2502", code);
        Assert.Equal("2502", error.GetProperty("error").GetProperty("code").GetString());

        // Not owned at all.
        var (_, unownedCode, _) = await PostRefusedAsync(session, "/disc/buildup", new { discId = 3010001 });
        Assert.Equal("2502", unownedCode);

        var after = await PostAsync(session, "/startup/index", null);
        Assert.Equal(2, DiscRow(after, 3010003).GetProperty("level").GetInt32());
        Assert.Equal(200, ItemAmount(after, EconomyCatalog.DiscForceItemId));
        Assert.Equal(1, _economy.ItemsOf(session.Account, "disc:3010003"));
    }

    // ResponseUserDisc as the client deserializes it: discId, amount, level and registerDatetime.
    private static void AssertUserDisc(JsonElement disc) =>
        AssertMembers(disc, "discId", "amount", "level", "registerDatetime");

    private static void AssertMembers(JsonElement body, params string[] members)
    {
        foreach (var member in members)
        {
            Assert.True(body.TryGetProperty(member, out var value), $"missing {member}");
            Assert.NotEqual(JsonValueKind.Null, value.ValueKind);
        }
    }

    private static JsonElement DiscRow(JsonElement startup, int discId) =>
        startup.GetProperty("userDiscList").EnumerateArray().Single(disc => disc.GetProperty("discId").GetInt32() == discId);

    private static int ItemAmount(JsonElement payload, int itemId) =>
        payload.GetProperty("userItemList").EnumerateArray()
            .Single(row => row.GetProperty("itemId").GetInt32() == itemId).GetProperty("amount").GetInt32();

    private List<FakeOtomoEconomy.RecordedRequest> StarterGrantsFor(string account) =>
        _economy.Requests.Where(call => call.Path == "/internal/economy/grants" && call.Body is not null &&
                                        call.Body.Contains("\"class\":\"starter.disc_force\"") &&
                                        call.Body.Contains($"\"player_id\":\"{account}\"")).ToList();

    private List<FakeOtomoEconomy.RecordedRequest> ConsumesFor(string account) =>
        _economy.Requests.Where(call => call.Path == "/internal/economy/consume" && call.Body is not null &&
                                        call.Body.Contains($"\"player_id\":\"{account}\"")).ToList();

    // ladder: null leaves Tutorial:Ladder unset, which is the shipped default.
    private WebApplicationFactory<Program> Host_(bool? ladder)
    {
        var settings = new Dictionary<string, string?>
        {
            ["Otomo:Economy:ProgressEnabled"] = "true",
            ["Otomo:Economy:InternalBaseUrl"] = _economy.BaseUrl,
            ["Otomo:Economy:ServiceKeyFile"] = _keyFile
        };
        if (ladder is not null) settings["Tutorial:Ladder"] = ladder.Value ? "true" : "false";
        var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseContentRoot(AppContext.BaseDirectory);
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(settings));
        });
        _factories.Add(factory);
        return factory;
    }

    private static async Task<DemoSession> CreateSessionAsync(WebApplicationFactory<Program> factory, string? device = null)
    {
        var client = factory.CreateClient();
        var uuid = device ?? Guid.NewGuid().ToString("N");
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

        client.DefaultRequestHeaders.Add("x-app-access-token", response.Headers.GetValues("x-app-access-token").Single());
        var account = OtomoTestEnvironment.Server.AccountFor(OtomoDeviceId.FromDeviceUuid(uuid));
        Assert.False(string.IsNullOrEmpty(account));
        return new DemoSession(client, key, account!);
    }

    private static HttpRequestMessage Request(DemoSession session, string path, object? body, string? cacheId)
    {
        var json = body is null ? "{}" : JsonSerializer.Serialize(body);
        var request = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = new ByteArrayContent(D2CCodec.Encode(Encoding.UTF8.GetBytes(json), session.Key, new byte[16]))
        };
        request.Headers.Host = Host;
        if (cacheId is not null) request.Headers.Add("x-app-response-cache-id", cacheId);
        return request;
    }

    private static async Task<JsonElement> PostAsync(DemoSession session, string path, object? body,
        string? cacheId = null)
    {
        using var request = Request(session, path, body, cacheId);
        using var response = await session.Client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("0", response.Headers.GetValues("x-app-status-code").Single());
        var decrypted = D2CCodec.Decode(await response.Content.ReadAsByteArrayAsync(), session.Key);
        using var document = JsonDocument.Parse(decrypted);
        return document.RootElement.Clone();
    }

    // A refusal in the game's error contract: a plaintext {"error":{code,title,message}} body.
    private static async Task<(HttpStatusCode Status, string Code, JsonElement Body)> PostRefusedAsync(
        DemoSession session, string path, object? body)
    {
        using var request = Request(session, path, body, Guid.NewGuid().ToString());
        using var response = await session.Client.SendAsync(request);
        var code = response.Headers.GetValues("x-app-status-code").Single();
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return (response.StatusCode, code, document.RootElement.Clone());
    }

    public void Dispose()
    {
        foreach (var factory in _factories) factory.Dispose();
        try { File.Delete(_keyFile); } catch (IOException) { /* best effort */ }
    }

    private sealed record DemoSession(HttpClient Client, byte[] Key, string Account);
}
