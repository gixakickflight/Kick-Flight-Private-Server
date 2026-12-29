using KickFlight.BootstrapApi.PlayerStore;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Xunit;

namespace KickFlight.BootstrapApi.Tests;

// A database at version 3 (main's schema, holding data) migrates to 9 with everything it drops archived, can be started
// again, and deploy/sql/rollback-otomo-schema.sql puts version 3 back. It builds its own database, so it needs a
// connection string that may create one: KF_TEST_POSTGRES_ADMIN_CONNECTION_STRING.
public sealed class PostgresLegacyArchiveTests
{
    [PostgresAdminFact]
    public void Pre_v4_data_is_archived_read_back_and_restored_by_the_rollback_script()
    {
        var admin = Environment.GetEnvironmentVariable("KF_TEST_POSTGRES_ADMIN_CONNECTION_STRING")!;
        var name = $"kf_archive_test_{Guid.NewGuid():N}";
        Execute(admin, $"create database {name}");
        var target = new NpgsqlConnectionStringBuilder(admin) { Database = name, Pooling = false }.ConnectionString;
        try
        {
            // main's schema is what versions 1-3 make: run those statements and record them.
            Execute(target, "create table schema_meta (version integer primary key, applied_at timestamptz not null default now())");
            foreach (var (version, sql) in PostgresPlayerStore.MigrationsUpTo(3))
                Execute(target, sql + $"; insert into schema_meta (version) values ({version})");
            const string document = """{"UserName":"Vet","Decks":{"1":[3010001]},"ItemJetCoins":5,"HonorId":6010002}""";
            Execute(target, $$"""
                insert into players values (1000001, 'device-1', 'Vet', 3, 2030101, 2, 11, 12, 13, 14, '{{document}}'::jsonb);
                insert into players values (1000002, 'device-2', 'Pal', 1, 2010101, 1, 0, 0, 0, 0, '{}'::jsonb);
                insert into sessions values ('token-1', 1000001, '\x01');
                insert into player_ranks values (1000001, 1, 900, 3);
                insert into player_follows values (1000001, 1000002);
                insert into real_friend_tokens values (1000001, 'code');
                insert into player_real_friends values (1000001, 1000002);
                insert into player_badge_ledger values (1000001, 'battle', 'e1');
                insert into player_badge_counters values (1000001, 'wins', 4);
                insert into player_badge_streaks values (1000001, 'flag', 1, 2, 3);
                insert into player_honors values (1000001, 6010002);
                """);
            var before = Snapshot(target);

            var store = new PostgresPlayerStore(NullLogger<PostgresPlayerStore>.Instance, target);
            var adopted = store.ResolveGamePlayer("account-1", "device-1");
            Assert.Equal(1000001, adopted);
            var state = store.TryLoad(adopted)!;
            Assert.Equal(("Vet", 3, 2030101), (state.UserName, state.KickerId, state.KickerCostumeId));
            store.Save(state);
            _ = new PostgresPlayerStore(NullLogger<PostgresPlayerStore>.Instance, target); // reruns safely

            var legacy = store.LoadLegacy(adopted)!;
            Assert.True(legacy.Document.ContainsKey("Decks"));
            Assert.Equal(new[] { 6010002 }, legacy.HonorIds);
            Assert.Equal(new long[] { 1000002 }, legacy.FollowedPlayerIds);

            var root = RepositoryPaths.FindRoot(AppContext.BaseDirectory);
            Execute(target, File.ReadAllText(Path.Combine(root, "deploy/sql/rollback-otomo-schema.sql")));

            Assert.Equal(3, Scalar(target, "select max(version) from schema_meta"));
            Assert.Equal(before, Snapshot(target, keepNewDocumentKeys: false));
            Assert.Equal(1, Scalar(target,
                "select count(*) from players where id = 1000001 and state ? 'Decks' and state ? 'HonorId'"));
            // And it can go forward again, archiving afresh.
            _ = new PostgresPlayerStore(NullLogger<PostgresPlayerStore>.Instance, target);
            Assert.Equal(9, Scalar(target, "select max(version) from schema_meta"));
            Assert.Equal(2, Scalar(target, "select count(*) from legacy_archive_players"));
        }
        finally
        {
            Execute(admin, $"drop database {name} with (force)");
        }
    }

    // Every row of every table main's schema holds, documents apart (the newer server adds keys to them).
    private static string Snapshot(string connectionString, bool keepNewDocumentKeys = true)
    {
        var tables = new (string Table, string Columns, string Order)[]
        {
            ("players", "id, uuid, display_name, kicker_id, kicker_costume_id, active_deck_number, item_jet_coins, " +
                        "item_paid_jet_coins, item_disc_force, item_kick_points", "id"),
            ("sessions", "access_token, player_id, session_key", "access_token"),
            ("player_ranks", "player_id, battle_rule_type, battle_point, rank", "player_id"),
            ("player_follows", "follower_id, followed_id", "follower_id"),
            ("real_friend_tokens", "player_id, token", "player_id"),
            ("player_real_friends", "player_low_id, player_high_id", "player_low_id"),
            ("player_badge_ledger", "player_id, ledger_kind, entry_key", "player_id"),
            ("player_badge_counters", "player_id, counter_key, value", "player_id"),
            ("player_badge_streaks", "player_id, streak_key, current_streak, best_streak, battles", "player_id"),
            ("player_honors", "player_id, honor_id, source", "player_id")
        };
        return string.Join("\n", tables.Select(table => table.Table + ": " + Text(connectionString,
            $"select coalesce(string_agg(row(t.*)::text, ';'), '') from (select {table.Columns} from {table.Table} order by {table.Order}) t")));
    }

    private static void Execute(string connectionString, string sql)
    {
        using var connection = new NpgsqlConnection(connectionString);
        connection.Open();
        using var command = new NpgsqlCommand(sql, connection);
        command.ExecuteNonQuery();
    }

    private static string Text(string connectionString, string sql)
    {
        using var connection = new NpgsqlConnection(connectionString);
        connection.Open();
        using var command = new NpgsqlCommand(sql, connection);
        return Convert.ToString(command.ExecuteScalar()) ?? "";
    }

    private static int Scalar(string connectionString, string sql) => int.Parse(Text(connectionString, sql));
}

public sealed class PostgresAdminFactAttribute : FactAttribute
{
    public PostgresAdminFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("KF_TEST_POSTGRES_ADMIN_CONNECTION_STRING")))
            Skip = "Set KF_TEST_POSTGRES_ADMIN_CONNECTION_STRING to a disposable server that may create databases.";
    }
}
