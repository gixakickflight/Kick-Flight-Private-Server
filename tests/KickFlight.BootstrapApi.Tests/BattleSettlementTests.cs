using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace KickFlight.BootstrapApi.Tests;

// A battle pays a player once, whatever a later copy of its result says. Both player stores.
public sealed partial class KothTests
{
    private static readonly string[] Wallet = ["player_exp", "disc_force", "jetcoin", "kicker_ticket"];

    private (string Balances, int Points) Holdings(Session player) =>
        (string.Join(",", Wallet.Select(c => OtomoTestEnvironment.Economy.BalanceOf(player.Account, c))),
            Points(player, Hill));

    private static async Task<string> AnswerAsync(Arena arena, Match match, bool won)
    {
        using var result = await ResultAsync(arena, match, 0, won ? 70 : 30, won ? 30 : 70);
        return result.RootElement.GetRawText();
    }

    private static long Exp(string answer)
    {
        using var document = JsonDocument.Parse(answer);
        return ResultExp(document);
    }

    private static Arena StartOn(Server_ server)
    {
        var factory = server.Factory();
        var matchmaking = factory.Services.GetRequiredService<BattleMatchmakingService>();
        matchmaking.MatchWindow = TimeSpan.FromSeconds(2);
        matchmaking.JoinIncrementBaseSeconds = 0;
        return new Arena(server.Clock, factory.CreateClient(), matchmaking, []);
    }

    private sealed record Server_(Clock Clock, Func<Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program>> Factory);

    private async Task SettlesOnceAsync(bool firstWon, string? playerStore)
    {
        var clock = new Clock(NextHour(KothRules.RankedRuleId));
        var content = "settle-" + Guid.NewGuid().ToString("N");
        var server = new Server_(clock, () => Server(true, clock, content, playerStore));
        var arena = StartOn(server);
        arena = arena with { Players = [await AuthAsync(arena.Client), await AuthAsync(arena.Client)] };
        var player = arena.Players[0];
        var match = await PlayedMatchAsync(arena);

        var first = await AnswerAsync(arena, match, firstWon);
        var paid = Holdings(player);
        Assert.Equal(firstWon ? 800 : 400, Exp(first));
        var requests = OtomoTestEnvironment.Economy.Requests.Count(call => call.Body?.Contains(player.Account) == true);

        Assert.Equal(first, await AnswerAsync(arena, match, !firstWon));
        Assert.Equal(first, await AnswerAsync(arena, match, firstWon));
        Assert.Equal(paid, Holdings(player));
        Assert.Equal(requests,
            OtomoTestEnvironment.Economy.Requests.Count(call => call.Body?.Contains(player.Account) == true));

        // The matchmaking entry is gone after a restart; the stored answer is not.
        var restarted = StartOn(server) with { Players = arena.Players };
        Assert.Equal(first, await AnswerAsync(restarted, match, !firstWon));
        Assert.Equal(paid, Holdings(player));

        // Copies that arrive together, some claiming each outcome.
        var second = await PlayedMatchAsync(restarted);
        var copies = await Task.WhenAll(Enumerable.Range(0, 8)
            .Select(n => Task.Run(() => AnswerAsync(restarted, second, n % 2 == 0))));
        Assert.Single(copies.Distinct());
        Assert.Contains(Exp(copies[0]) - Exp(first), new long[] { 800, 400 });
        Assert.Equal(Exp(copies[0]), OtomoTestEnvironment.Economy.BalanceOf(player.Account, "player_exp"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task A_battle_is_settled_once_with_the_json_store(bool firstWon) => SettlesOnceAsync(firstWon, null);

    // A reward economy could not take is paid later with the outcome first reported, not the one in the resent copy.
    [Fact]
    public async Task An_unpaid_reward_keeps_the_first_outcome()
    {
        var arena = await ArenaAsync();
        var player = arena.Players[0];
        var match = await PlayedMatchAsync(arena);
        OtomoTestEnvironment.Economy.InternalDownFor = player.Account;
        try
        {
            await AnswerAsync(arena, match, true);
        }
        finally
        {
            OtomoTestEnvironment.Economy.InternalDownFor = null;
        }

        Assert.Equal(800, Exp(await AnswerAsync(arena, match, false)));
        Assert.Equal(800, OtomoTestEnvironment.Economy.BalanceOf(player.Account, "player_exp"));
    }

    [PostgresAdminTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_battle_is_settled_once_with_the_postgres_store(bool firstWon)
    {
        var admin = Environment.GetEnvironmentVariable("KF_TEST_POSTGRES_ADMIN_CONNECTION_STRING")!;
        var name = $"kf_settle_test_{Guid.NewGuid():N}";
        await ExecuteAsync(admin, $"create database {name}");
        try
        {
            await SettlesOnceAsync(firstWon,
                new NpgsqlConnectionStringBuilder(admin) { Database = name, Pooling = false }.ConnectionString);
        }
        finally
        {
            await ExecuteAsync(admin, $"drop database {name} with (force)");
        }
    }

    private static async Task ExecuteAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }
}

public sealed class PostgresAdminTheoryAttribute : TheoryAttribute
{
    public PostgresAdminTheoryAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("KF_TEST_POSTGRES_ADMIN_CONNECTION_STRING")))
            Skip = "Set KF_TEST_POSTGRES_ADMIN_CONNECTION_STRING to a disposable server that may create databases.";
    }
}
