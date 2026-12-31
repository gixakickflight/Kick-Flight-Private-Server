using Microsoft.AspNetCore.Hosting;
using Xunit;

namespace KickFlight.BootstrapApi.Tests;

/// <summary>The fourth userBattleRankList entry (battleRuleType 10) reaches only clients that can handle it.</summary>
public sealed partial class KothTests
{
    [Theory]
    // Gate emptied, KotH off, old client, iOS, no version header: the three entries as before.
    [InlineData(true, "", "2.11.900", null, false)]
    [InlineData(false, "2.11.900", "2.11.900", null, false)]
    [InlineData(null, "2.11.900", "2.11.900", null, false)]
    [InlineData(true, "2.11.900", "2.11.807", null, false)]
    [InlineData(true, "2.11.900", null, null, false)]
    [InlineData(true, "2.11.900", "2.11.900", "iOS", false)]
    [InlineData(true, "garbage", "2.11.900", null, false)]
    [InlineData(true, "2.11.900", "2.11.900", null, true)]
    [InlineData(true, "2.11.900", "2.12.0-local", null, true)]
    public async Task Koth_rank_entry_is_gated(bool? koth, string? minimum, string? version, string? platform, bool sent)
    {
        var factory = Server(koth).WithWebHostBuilder(builder =>
        {
            if (minimum is not null) builder.UseSetting("Harness:KothRankMinClientVersion", minimum);
        });
        _disposables.Add(factory);
        var client = factory.CreateClient();
        if (version is not null) client.DefaultRequestHeaders.Add("x-app-application-version", version);
        if (platform is not null) client.DefaultRequestHeaders.Add("x-app-platform", platform);
        var player = await AuthAsync(client);
        _otomo.SeedRank(player.Account, Flag, 3700);
        _otomo.SeedRank(player.Account, Hill, 4200);

        using var home = await PostAsync(client, player, "/home/index", new { });
        using var detail = await PostAsync(client, player, "/user/detail",
            new { searchUserId = player.PlayerId.ToString() });

        var list = Find(home.RootElement, "userBattleRankList")!.Value.EnumerateArray().ToArray();
        Assert.Equal(sent ? new[] { 1, 2, 3, 10 } : new[] { 1, 2, 3 },
            list.Select(r => r.GetProperty("battleRuleType").GetInt32()));
        Assert.Equal(3700, list[1].GetProperty("battlePoint").GetInt32());
        if (sent)
        {
            Assert.Equal(4200, list[3].GetProperty("battlePoint").GetInt32());
            Assert.Equal(9, list[3].GetProperty("rank").GetInt32());
        }
        // Profiles never carry it.
        Assert.Equal(new[] { 1, 2, 3 }, Find(detail.RootElement, "userBattleRankList")!.Value.EnumerateArray()
            .Select(r => r.GetProperty("battleRuleType").GetInt32()));
    }

    // With no gate configured, a release client gets all four modes: a new player at the ladder's start in each, a
    // player with progress at their own standing in each.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Default_gate_sends_all_four_modes(bool progress)
    {
        var factory = Server(true);
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("x-app-application-version", "2.11.900");
        var player = await AuthAsync(client);
        if (progress)
        {
            _otomo.SeedRank(player.Account, "crystal_scramble", 900);
            _otomo.SeedRank(player.Account, Flag, 1400);
            _otomo.SeedRank(player.Account, "rapid_ball", 1900);
            _otomo.SeedRank(player.Account, Hill, 2400);
        }

        using var home = await PostAsync(client, player, "/home/index", new { });

        var list = Find(home.RootElement, "userBattleRankList")!.Value.EnumerateArray()
            .Select(r => (r.GetProperty("battleRuleType").GetInt32(), r.GetProperty("battlePoint").GetInt32(),
                r.GetProperty("rank").GetInt32()));
        (int, int, int)[] expected = progress
            ? [(1, 900, 3), (2, 1400, 4), (3, 1900, 5), (10, 2400, 6)]
            : [(1, 200, 1), (2, 200, 1), (3, 200, 1), (10, 200, 1)];
        Assert.Equal(expected, list);
    }

    [Fact]
    public async Task Koth_rows_carry_no_flag_text()
    {
        var on = await ServedAsync(true);
        var rules = on.Table("BattleRule").Where(r => Int(r, "id") is 9 or 10).ToArray();
        var parameters = on.Table("BattleRuleParameter").Where(r => Int(r, "battleRuleId") is 9 or 10).ToArray();
        Assert.Equal(2, rules.Length);
        Assert.NotEmpty(parameters);
        var texts = rules.Concat(parameters).SelectMany(r => r!.AsObject())
            .Where(p => p.Key is "name" or "seasonName" or "festivalName" or "subRuleName" or "description")
            .Select(p => p.Value!.GetValue<string>())
            .Concat(on.Table("Translation").Where(r => r!["key"]!.GetValue<string>().StartsWith("koth.", StringComparison.Ordinal))
                .Select(r => r!["text"]!.GetValue<string>()));
        Assert.DoesNotContain(texts, text => text.Contains("flag", StringComparison.OrdinalIgnoreCase));
    }
}
