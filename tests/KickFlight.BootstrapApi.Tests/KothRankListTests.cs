using KickFlight.BootstrapApi.PlayerStore;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace KickFlight.BootstrapApi.Tests;

/// <summary>The fourth userBattleRankList entry (battleRuleType 10) reaches only clients that can handle it.</summary>
public sealed partial class KothTests
{
    [Theory]
    // Gate unset (default), KotH off, old client, iOS, no version header: the three entries as before.
    [InlineData(true, null, "2.11.900", null, false)]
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
        var store = factory.Services.GetRequiredService<IPlayerStore>();
        store.SaveRank(player.PlayerId, ProgressionKey.Flag, new RankState(3700, 8));
        store.SaveRank(player.PlayerId, ProgressionKey.KingOfTheHill, new RankState(4200, 9));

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
