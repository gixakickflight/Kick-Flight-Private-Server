using System.Text.Json;
using KickFlight.BootstrapApi.Otomo;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace KickFlight.BootstrapApi.Tests;

// The payload builders, from an economy state written by hand. These are the shapes the patched client
// deserializes, so what is asserted here is the field names and the mapping, not the HTTP path - that is
// OtomoEconomyTests' and EconomyEndToEndTests' job.
public sealed class EconomyPayloadsTests
{
    private static readonly Dictionary<int, int> CostumeKicker = new()
    {
        [2010101] = 1,
        [2010201] = 1,
        [2020101] = 2
    };

    private static readonly int[] KnownDiscs = [3010001, 3010002];

    private static EconomyPayloads Build() =>
        new(CostumeKicker, _ => new[] { 0, 0, 0 }, KnownDiscs, NullLogger.Instance);

    private static JsonElement Payload(object value)
    {
        using var document = JsonDocument.Parse(JsonSerializer.Serialize(value));
        return document.RootElement.Clone();
    }

    private static EconomySnapshot Snapshot((string Item, long Qty)[]? items = null,
        IReadOnlyList<EconomyOffer>? offers = null, IReadOnlyList<EconomyPool>? pools = null) =>
        new([], (items ?? []).Select(item => new EconomyItem(item.Item, item.Qty, true, null, null)).ToList(),
            offers ?? [], pools ?? []);

    [Fact]
    public void Item_list_carries_every_master_row_and_maps_currencies_and_items_by_name()
    {
        var snapshot = new EconomySnapshot(
            [
                new EconomyBalance("jetcoin", 250),
                new EconomyBalance("kicker_ticket", 3),
                new EconomyBalance("shard", 1100)
            ],
            [
                new EconomyItem("fragment", 12, true, null, null),
                // Neither of these is a counter on this screen, and one is not a name the adapter knows at all.
                new EconomyItem("skin:2010101", 1, false, null, null),
                new EconomyItem("mystery.item", 5, true, null, null)
            ],
            [], []);

        var rows = Payload(Build().BuildUserItemList(snapshot)).EnumerateArray().ToList();

        Assert.Equal(8, rows.Count);
        Assert.Equal(EconomyCatalog.ItemMasterIds, rows.Select(row => row.GetProperty("itemId").GetInt32()).ToArray());
        Assert.Equal(250, Amount(rows, 1010001));
        Assert.Equal(12, Amount(rows, 3030001));
        Assert.Equal(3, Amount(rows, 4010001));
        // Rows 2, 3, 4, 5 and 8 have no faucet left on this server, and shards are not a counter on this screen.
        foreach (var unmapped in new[] { EconomyCatalog.PaidJetCoinItemId, EconomyCatalog.DiscForceItemId, EconomyCatalog.KickPointItemId, EconomyCatalog.GearMaterialItemId, EconomyCatalog.DiscTicketItemId })
        {
            Assert.Equal(0, Amount(rows, unmapped));
        }
        Assert.All(rows, row => Assert.Equal(new[] { "itemId", "amount" }, row.EnumerateObject().Select(p => p.Name).ToArray()));
    }

    [Fact]
    public void A_currency_the_adapter_has_no_row_for_is_left_out_rather_than_guessed()
    {
        var snapshot = new EconomySnapshot(
            [new EconomyBalance("event_coin", 4000), new EconomyBalance("jetcoin", 1)], [], [], []);

        var rows = Payload(Build().BuildUserItemList(snapshot)).EnumerateArray().ToList();

        // Seven, not eight: the zero Disc Fragment counter is left out (BuildUserItemList).
        Assert.Equal(7, rows.Count);
        Assert.Equal(EconomyCatalog.ItemMasterIds.Where(id => id != EconomyCatalog.DiscFragmentItemId).ToArray(), rows.Select(row => row.GetProperty("itemId").GetInt32()));
        Assert.Equal(1, Amount(rows, 1010001));
        Assert.Equal(0, rows.Skip(1).Sum(row => row.GetProperty("amount").GetInt32()));
    }

    [Fact]
    public void Disc_list_serves_owned_discs_at_their_standing_and_drops_ids_the_client_has_no_master_row_for()
    {
        var snapshot = Snapshot(items:
        [
            ("disc:3010001", 2),
            ("disc:3010002", 1),
            ("disc:9999999", 1)
        ]);

        // 3010001 has been raised twice and those levels spent 4 copies: the client counts them back in.
        var rows = Payload(Build().BuildUserDiscList(snapshot,
                discId => discId == 3010001 ? new DiscStanding(6, 4) : new DiscStanding(3, 0)))
            .EnumerateArray().ToList();

        Assert.Equal(2, rows.Count);
        Assert.Equal(3010001, rows[0].GetProperty("discId").GetInt32());
        Assert.Equal(6, rows[0].GetProperty("amount").GetInt32());
        Assert.Equal(6, rows[0].GetProperty("level").GetInt32());
        Assert.Equal(1, rows[1].GetProperty("amount").GetInt32());
        Assert.Equal(3, rows[1].GetProperty("level").GetInt32());
        Assert.Equal(0, rows[0].GetProperty("exp").GetInt32());
        Assert.Equal(new[] { "discId", "amount", "level", "exp", "registerDatetime" },
            rows[0].EnumerateObject().Select(property => property.Name).ToArray());
        Assert.Equal(3010002, rows[1].GetProperty("discId").GetInt32());
    }

    [Fact]
    public void Disc_amount_counts_the_disc_its_copies_and_what_its_levels_spent()
    {
        // disc_copy:<id> is a duplicate copy of the disc, not a disc of its own: no row of its own, no warning.
        var snapshot = Snapshot(items:
        [
            ("disc:3010001", 1),
            ("disc_copy:3010001", 7),
            ("disc_copy:3010002", 3) // copies of a disc not held: no row, there is no disc to show them on
        ]);

        var rows = Payload(Build().BuildUserDiscList(snapshot, _ => new DiscStanding(3, 2)))
            .EnumerateArray().ToList();

        var row = Assert.Single(rows);
        Assert.Equal(3010001, row.GetProperty("discId").GetInt32());
        Assert.Equal(1 + 7 + 2, row.GetProperty("amount").GetInt32());
        Assert.Equal(1 + 7, EconomyCatalog.HeldDiscCopies(snapshot.Items, 3010001));
    }

    [Fact]
    public void Disc_copy_ids_are_recognised_and_are_not_discs()
    {
        Assert.Equal("disc_copy:3010001", EconomyCatalog.DiscCopyItem(3010001));
        Assert.True(EconomyCatalog.TryDiscCopyId("disc_copy:3010001", out var copyOf));
        Assert.Equal(3010001, copyOf);
        Assert.False(EconomyCatalog.TryDiscId("disc_copy:3010001", out _));
        Assert.False(EconomyCatalog.TryDiscCopyId("disc:3010001", out _));
        Assert.False(EconomyCatalog.TryDiscCopyId("disc_copy:", out _));
    }

    [Fact]
    public void Receipt_shows_a_disc_whose_draw_granted_only_a_copy()
    {
        // A duplicate draw moves disc_copy:3010001 alone; the disc itself is not in the call's moves.
        var moves = new[] { new EconomyItemMove("disc_copy:3010001", 1, 4) };
        var after = Snapshot(items: [("disc:3010001", 1), ("disc_copy:3010001", 4)]);

        var row = Assert.Single(Payload(Build().BuildReceivedUserDiscList(moves, _ => new DiscStanding(3, 2), after))
            .EnumerateArray().ToList());
        Assert.Equal(3010001, row.GetProperty("discId").GetInt32());
        Assert.Equal(1 + 4 + 2, row.GetProperty("amount").GetInt32());

        // Without the read after the call, a copy alone still means the disc is held: one disc plus the move's total.
        var unread = Assert.Single(Payload(Build().BuildReceivedUserDiscList(moves, _ => new DiscStanding(3, 0)))
            .EnumerateArray().ToList());
        Assert.Equal(1 + 4, unread.GetProperty("amount").GetInt32());
    }

    [Fact]
    public void Receipt_for_a_new_disc_and_its_copy_in_one_roll_is_one_row()
    {
        // A two-pull that lands on the same new disc twice: the disc, then a copy.
        var moves = new[]
        {
            new EconomyItemMove("disc:3010002", 1, 1),
            new EconomyItemMove("disc_copy:3010002", 1, 1),
            new EconomyItemMove("disc_copy:9999999", 1, 1) // no Disc master row: not served
        };

        var row = Assert.Single(Payload(Build().BuildReceivedUserDiscList(moves, _ => new DiscStanding(3, 0)))
            .EnumerateArray().ToList());
        Assert.Equal(3010002, row.GetProperty("discId").GetInt32());
        Assert.Equal(2, row.GetProperty("amount").GetInt32());
    }

    [Fact]
    public void A_copy_is_a_disc_in_the_reward_popup_and_no_counter_row()
    {
        var moves = new[] { new EconomyItemMove("disc_copy:3010001", 1, 2) };

        var rewards = Payload(Build().BuildReceivedRewards([], moves)).EnumerateArray().ToList();
        var reward = Assert.Single(rewards);
        Assert.Equal(301, reward.GetProperty("goodsType").GetInt32());
        Assert.Equal(3010001, reward.GetProperty("goodsId").GetInt32());
        Assert.Equal(1, reward.GetProperty("amount").GetInt32());

        Assert.Empty(Payload(Build().BuildReceivedUserItemList(moves)).EnumerateArray());
    }

    [Fact]
    public void Draw_summary_counts_each_Disc_Force_once()
    {
        // Disc 3010001 was already held; disc 3010002 arrives new and is drawn again in the same roll.
        var draws = new[]
        {
            new EconomyDraw("disc:3010001", "common", true, "disc_force", 50, false),
            new EconomyDraw("disc:3010002", "common", false, null, 0, false),
            new EconomyDraw("disc:3010002", "common", true, "disc_force", 50, false)
        };
        var entries = new[]
        {
            new EconomyEntry("player", "disc_force", 100),
            new EconomyEntry("system", "disc_force", -100)
        };

        var rows = Payload(Build().BuildDropDiscList(draws, out var onCards)).EnumerateArray().ToList();
        // The second copy of the new disc is on a card the client marks NEW, so it shows no payout there.
        Assert.Equal(new[] { 50, 0, 0 }, rows.Select(row => row.GetProperty("discForceAmount").GetInt32()));
        Assert.Equal(50, onCards);

        // The client adds cards and the 302 reward: together they are what the balance moved by.
        var reward = Assert.Single(Payload(Build().BuildReceivedRewards(entries, [], onCards)).EnumerateArray().ToList());
        Assert.Equal(302, reward.GetProperty("goodsType").GetInt32());
        Assert.Equal(50, reward.GetProperty("amount").GetInt32());

        Assert.Empty(Payload(Build().BuildReceivedRewards(entries, [], 100)).EnumerateArray());
    }

    [Fact]
    public void Kicker_list_comes_from_owned_costumes_and_always_keeps_the_active_one()
    {
        // The player owns costume 2010102 of kicker 1 only; the save says they are playing kicker 2's costume.
        var snapshot = Snapshot(items: [("skin:2010201", 1)]);

        var rows = Payload(Build().BuildUserKickerList(snapshot, activeKickerId: 2, activeCostumeId: 2020101))
            .EnumerateArray().ToList();

        Assert.Equal(2, rows.Count);
        var kicker1 = rows.Single(row => row.GetProperty("kickerId").GetInt32() == 1);
        var kicker2 = rows.Single(row => row.GetProperty("kickerId").GetInt32() == 2);
        // Kicker 1 is not the active one, so it shows its first owned costume; both it owns are listed.
        Assert.Equal(2010101, kicker1.GetProperty("kickerCostumeId").GetInt32());
        Assert.Equal(new[] { 2010101, 2010201 }, kicker1.GetProperty("userKickerCostumeList").EnumerateArray()
            .Select(costume => costume.GetProperty("kickerCostumeId").GetInt32()).ToArray());
        // The selection is what the client draws the player with, so it is served even with nothing owned.
        Assert.Equal(2020101, kicker2.GetProperty("kickerCostumeId").GetInt32());
        var costume = kicker2.GetProperty("userKickerCostumeList")[0];
        Assert.Equal(new[] { "kickerCostumeId", "gearId1", "gearId2", "gearId3" },
            costume.EnumerateObject().Select(property => property.Name).ToArray());
    }

    [Fact]
    public void A_draw_maps_to_a_costume_row_and_its_kicker_and_the_receipt_lists_the_owned_kickers()
    {
        var draws = new[]
        {
            new EconomyDraw("skin:2010101", "common", false, null, 0, false),
            new EconomyDraw("skin:2010101", "common", true, "chip", 5, false)
        };
        var after = Snapshot(items: [("skin:2010101", 2)]);

        var drops = Payload(Build().BuildDropKickerCostumes(draws)).EnumerateArray().ToList();
        var receipts = Payload(Build().BuildReceivedUserKickerList(draws, after, 1, 2010101)).EnumerateArray().ToList();

        Assert.Equal(2, drops.Count);
        Assert.Equal(1, drops[0].GetProperty("kickerId").GetInt32());
        Assert.Equal(2010101, drops[0].GetProperty("kickerCostumeId").GetInt32());
        Assert.Single(receipts);
        Assert.Equal(1, receipts[0].GetProperty("kickerId").GetInt32());
    }

    [Fact]
    public void Received_items_report_the_total_economy_returned_not_a_number_this_process_computed()
    {
        var moves = new[]
        {
            new EconomyItemMove("fragment", 10, 25),
            new EconomyItemMove("skin:2010101", 1, 1),
            new EconomyItemMove("mystery.item", 1, 1)
        };

        var rows = Payload(Build().BuildReceivedUserItemList(moves)).EnumerateArray().ToList();

        var only = Assert.Single(rows);
        Assert.Equal(EconomyCatalog.DiscFragmentItemId, only.GetProperty("itemId").GetInt32());
        Assert.Equal(25, only.GetProperty("amount").GetInt32());
    }

    // The client parses dates with DateTimeOffset.TryParse; a string without an offset would be read in the
    // device's zone. Instants it compares with its clock (capsule unlocks, mission expiries) carry "Z".
    [Fact]
    public void Instants_the_client_compares_with_its_clock_carry_their_offset()
    {
        var unlock = new DateTimeOffset(2026, 10, 30, 1, 55, 25, TimeSpan.FromHours(8));
        var stamp = EconomyPayloads.Instant(unlock);

        Assert.Equal("2026-10-29T17:55:25Z", stamp);
        Assert.True(DateTimeOffset.TryParse(stamp, out var parsed));
        Assert.Equal(unlock, parsed);
        Assert.Equal("2026-10-29T04:00:00Z", EconomyMissions.PeriodEnd("d04:2026-10-28"));
        Assert.Equal("2026-11-02T04:00:00Z", EconomyMissions.PeriodEnd("w04:2026-10-26"));
        Assert.Equal("", EconomyMissions.PeriodEnd("all"));
    }

    private static int Amount(List<JsonElement> rows, int itemId) =>
        rows.Single(row => row.GetProperty("itemId").GetInt32() == itemId).GetProperty("amount").GetInt32();
}
