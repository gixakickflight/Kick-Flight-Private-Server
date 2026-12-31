using System.Globalization;
using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Grpc.Core;
using KickFlight.BootstrapApi;
using KickFlight.BootstrapApi.Ops;
using KickFlight.BootstrapApi.Otomo;
using KickFlight.BootstrapApi.PlayerStore;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using OpenMatch;
using Xunit;

namespace KickFlight.BootstrapApi.Tests;

[Collection("Matchmaking static state")]
public sealed partial class KothTests : IDisposable
{
    private const string Host = "kickflight-api.grenge.jp";
    private const string SessionKey = "0123456789abcdef0123456789abcdef";
    private const string CommonCode = "1a837b9ee2ae11a07a0f529a4cd4b61c";

    // 2026-12-24 18:30 UTC = JST 03:30; hour 3 is the KotH slot (3 % 4).
    private static readonly DateTimeOffset KothHour = new(2026, 12, 24, 18, 30, 0, TimeSpan.Zero);

    // Below the test output directory, so FindRoot still reaches the repository's config/ while data/users and
    // data/ops stay per test.
    private readonly string _root = Path.Combine(AppContext.BaseDirectory, "koth-tests", Guid.NewGuid().ToString("N"));
    private readonly string _overrides;
    private readonly List<IDisposable> _disposables = [];
    // Its own release and ladders, so a test can publish without changing what the rest of the suite follows.
    private readonly FakeOtomoSocial _otomo = FakeOtomoSocial.Start();

    public KothTests()
    {
        _overrides = Path.Combine(_root, "overrides");
        Directory.CreateDirectory(_overrides);
    }

    public void Dispose()
    {
        foreach (var disposable in Enumerable.Reverse(_disposables)) disposable.Dispose();
        _otomo.DisposeAsync().AsTask().GetAwaiter().GetResult();
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed record Session(string Token, byte[] Key, long PlayerId, string Account);

    private sealed record Served(string Version, SortedDictionary<string, byte[]> Bodies)
    {
        public JsonArray Table(string name) => JsonNode.Parse(Plain(name))!.AsArray();
        public string Plain(string name) =>
            Encoding.UTF8.GetString(D2CCodec.Decode(Bodies[name], Encoding.ASCII.GetBytes(CommonCode)));
    }

    private WebApplicationFactory<Program> Server(bool? koth, Clock? clock = null, string? contentName = null,
        string? playerStore = null)
    {
        var contentRoot = Path.Combine(_root, contentName ?? Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(contentRoot);
        var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseContentRoot(contentRoot);
            builder.UseSetting(MasterOverrides.ConfigurationKey, _overrides);
            foreach (var setting in new[] { "Masters:BaseUrl", "Social:BaseUrl", "Rank:BaseUrl", "Rank:InternalBaseUrl" })
                builder.UseSetting("Otomo:" + setting, _otomo.BaseUrl);
            builder.UseSetting("Otomo:Masters:CacheDir", Path.Combine(contentRoot, "masters-cache"));
            // The content root is empty, so appsettings.json is not read: bind the tables the overlay copies from here.
            var tables = new[]
            {
                "BattleRule=kf.masters.battle_rule", "BattleRuleParameter=kf.masters.battle_rule_parameter",
                "BattleRuleRoleParameter=kf.masters.battle_rule_role_parameter",
                "BattleRuleFlagFlightScore=kf.masters.battle_rule_flag_flight_score",
                "RegularMatchBattleSchedule=kf.masters.regular_match_battle_schedule",
                "KickerAiParameter=kf.masters.kicker_ai_parameter", "Translation=kf.masters.translation"
            };
            for (var i = 0; i < tables.Length; i++) builder.UseSetting($"Otomo:Masters:Tables:{i}", tables[i]);
            builder.UseSetting("Otomo:Economy:ProgressEnabled", "true");
            builder.UseSetting("Otomo:Economy:InternalBaseUrl", OtomoTestEnvironment.Economy.BaseUrl);
            builder.UseSetting("Otomo:Economy:ServiceKey", "kf-test-gameserver-key");
            if (koth is not null) builder.UseSetting("Harness:EnableKoth", koth.Value ? "true" : "false");
            if (playerStore is not null) builder.UseSetting(PlayerStoreFactory.ConnectionStringKey, playerStore);
            if (clock is not null)
                builder.ConfigureTestServices(services =>
                {
                    services.RemoveAll<TimeProvider>();
                    services.AddSingleton<TimeProvider>(clock);
                });
        });
        _disposables.Add(factory);
        return factory;
    }

    private Task<Served> ServedAsync(bool? koth)
    {
        var factory = Server(koth);
        return ServedAsync(factory, factory.CreateClient());
    }

    private static async Task<Served> ServedAsync(WebApplicationFactory<Program> factory, HttpClient client)
    {
        var api = factory.Services.GetRequiredService<DemoSessionApi>();
        var state = typeof(DemoSessionApi).GetField("_masterState", BindingFlags.NonPublic | BindingFlags.Instance)!
            .GetValue(api)!;
        var names = (IReadOnlyDictionary<string, byte[]>)state.GetType().GetProperty("Masters")!.GetValue(state)!;
        var bodies = new SortedDictionary<string, byte[]>(StringComparer.Ordinal);
        var versions = new HashSet<string>();
        foreach (var name in names.Keys)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "/demo-master/" + name);
            request.Headers.Host = Host;
            using var response = await client.SendAsync(request);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            versions.Add(response.Headers.GetValues("x-app-master-hash").Single());
            bodies[name] = await response.Content.ReadAsByteArrayAsync();
        }
        return new Served(Assert.Single(versions), bodies);
    }

    private static int? Int(JsonNode? row, string column) =>
        row?[column] is JsonValue value && value.TryGetValue<int>(out var number) ? number : null;

    private static void AssertNoKoth(Served served)
    {
        foreach (var name in served.Bodies.Keys)
        {
            var text = served.Plain(name);
            Assert.DoesNotContain("\"koth.", text);
            if (JsonNode.Parse(text) is not JsonArray rows) continue;
            Assert.DoesNotContain(rows, r => r is JsonObject && Int(r, "battleRuleId") is 9 or 10);
            if (name == "BattleRule") Assert.DoesNotContain(rows, r => Int(r, "id") is 9 or 10);
        }
    }

    [Fact]
    public async Task Switch_off_serves_the_same_bytes_whether_unset_or_false()
    {
        var unset = await ServedAsync(null);
        var off = await ServedAsync(false);
        Assert.Equal(unset.Version, off.Version);
        Assert.Equal(unset.Bodies.Keys, off.Bodies.Keys);
        foreach (var name in unset.Bodies.Keys) Assert.Equal(unset.Bodies[name], off.Bodies[name]);
        AssertNoKoth(off);
        Assert.Equal(RankedModeRotation.BuildScheduleJson(), off.Plain("RankerMatchBattleSchedule"));
    }

    [Fact]
    public void Switch_off_rotation_equals_the_previous_utc_hour_formula()
    {
        for (var hour = 0; hour < 24 * 7; hour++)
        {
            var instant = KothHour.AddHours(hour);
            var legacy = new[] { 7, 8, 4 }[(int)(instant.ToUnixTimeSeconds() / 3600 % 3)];
            Assert.Equal(legacy, RankedModeRotation.RuleIdAt(instant));
        }
        Assert.False(RankedModeRotation.IsRankedRule(KothRules.RankedRuleId));
    }

    [Fact]
    public async Task Switch_on_appends_rules_nine_and_ten_without_moving_existing_rows()
    {
        var off = await ServedAsync(false);
        var on = await ServedAsync(true);
        Assert.NotEqual(off.Version, on.Version);

        var changed = on.Bodies.Keys.Where(name => !on.Bodies[name].SequenceEqual(off.Bodies[name])).ToArray();
        Assert.Equal(new[]
        {
            "BattleRankingClass", "BattleRule", "BattleRuleField", "BattleRuleFlagFlightScore", "BattleRuleParameter",
            "BattleRuleRoleParameter", "GuardianParameter", "RankerMatchBattleSchedule", "RegularMatchBattleSchedule",
            "Translation"
        }, changed);

        foreach (var name in changed.Where(n => n != "RankerMatchBattleSchedule"))
        {
            var before = off.Table(name);
            var after = on.Table(name);
            Assert.True(after.Count > before.Count, name);
            for (var i = 0; i < before.Count; i++) Assert.True(JsonNode.DeepEquals(before[i], after[i]), $"{name} row {i}");
            var ids = after.Select(r => Int(r, "id")!.Value).ToArray();
            Assert.Equal(ids.Length, ids.Distinct().Count());
        }

        var rules = on.Table("BattleRule").ToDictionary(r => Int(r, "id")!.Value, r => r!);
        foreach (var (ruleId, matchType) in new[] { (9, 1), (10, 2) })
        {
            Assert.Equal(matchType, Int(rules[ruleId], "matchType"));
            Assert.Equal(2, Int(rules[ruleId], "battleRuleType"));
            Assert.Equal(180, Int(rules[ruleId], "battleTimeSecond"));
            Assert.Equal("King of the Hill", rules[ruleId]["name"]!.GetValue<string>());
        }

        foreach (var name in on.Bodies.Keys)
        {
            if (JsonNode.Parse(on.Plain(name)) is not JsonArray rows) continue;
            // 0 is "no rule" (the Frame table).
            Assert.All(rows.Where(r => r is JsonObject && Int(r, "battleRuleId") is not null and not 0),
                r => Assert.True(rules.ContainsKey(Int(r, "battleRuleId")!.Value), name + " " + r!.ToJsonString()));
        }

        foreach (var (source, target) in new[] { (2, 9), (8, 10) })
        {
            foreach (var name in changed.Where(n => n is not ("BattleRule" or "Translation" or "RankerMatchBattleSchedule")))
            {
                var table = on.Table(name);
                Assert.Equal(table.Count(r => Int(r, "battleRuleId") == source),
                    table.Count(r => Int(r, "battleRuleId") == target));
            }
            Assert.Equal(BattleMatchmakingService.FieldPool.Order(),
                on.Table("BattleRuleField").Where(r => Int(r, "battleRuleId") == target).Select(r => Int(r, "fieldId")!.Value).Order());
            var score = Assert.Single(on.Table("BattleRuleFlagFlightScore"), r => Int(r, "battleRuleId") == target);
            Assert.Equal(target, Int(score, "id"));
        }

        var regular = on.Table("RegularMatchBattleSchedule").Where(r => Int(r, "battleRuleId") == 9).ToArray();
        Assert.Equal(new int?[] { -1, 3 }, regular.Select(r => Int(r, "seasonMatchBattleRuleType")).Order());
        Assert.All(regular, r => Assert.Equal(4, Int(r, "sortOrder")));

        // Only the koth rows: the existing table repeats some of its own keys.
        var translation = on.Table("Translation")
            .Where(r => r!["key"]!.GetValue<string>().StartsWith("koth.", StringComparison.Ordinal))
            .ToDictionary(r => r!["key"]!.GetValue<string>(), r => r!["text"]!.GetValue<string>());
        Assert.Equal("90000", translation["koth.capture_ms"]);
        Assert.Equal("600", translation["koth.radius_cm"]);
        Assert.Equal("700", translation["koth.speed_permille"]);
        Assert.Equal("1", translation["koth.lead_percent"]);
        Assert.Equal("60000", translation["koth.overtime_max_ms"]);
        using var names = JsonDocument.Parse(File.ReadAllText(
            Path.Combine(RepositoryPaths.FindRoot(AppContext.BaseDirectory), "config/koth_translation.json")));
        foreach (var row in names.RootElement.EnumerateArray())
            Assert.Equal(row.GetProperty("text").GetString(), translation[row.GetProperty("key").GetString()!]);
    }

    [Fact]
    public async Task Switch_on_served_ranked_schedule_agrees_with_the_resolver()
    {
        var on = await ServedAsync(true);
        var rows = on.Table("RankerMatchBattleSchedule");
        Assert.Equal(48, rows.Count);
        var fallback = rows.Where(r => Int(r, "seasonMatchBattleRuleType") == -1).ToArray();
        var seen = new HashSet<int>();
        for (var hour = 0; hour < 24 * 4; hour++)
        {
            var instant = KothHour.AddHours(hour);
            var start = instant.ToOffset(TimeSpan.FromHours(9)).ToString("HH':00:00'", CultureInfo.InvariantCulture);
            var row = Assert.Single(fallback, r => r!["startTime"]!.GetValue<string>() == start);
            var ruleId = RankedModeRotation.RuleIdAt(instant, koth: true);
            Assert.Equal(ruleId, Int(row, "battleRuleId"));
            seen.Add(ruleId);
        }
        Assert.Equal(new[] { 4, 7, 8, 10 }, seen.Order());
        // The season-typed rows only use the client's BattleRuleType values.
        Assert.All(rows.Where(r => Int(r, "seasonMatchBattleRuleType") != -1),
            r => Assert.InRange(Int(r, "seasonMatchBattleRuleType")!.Value, 1, 3));
        Assert.All(rows.Where(r => Int(r, "battleRuleId") == 10 && Int(r, "seasonMatchBattleRuleType") != -1),
            r => Assert.Equal(2, Int(r, "seasonMatchBattleRuleType")));
    }

    [Fact]
    public async Task Ranked_koth_entry_is_accepted_only_in_its_hour()
    {
        var clock = new Clock(KothHour);
        var client = Server(true, clock).CreateClient();
        var session = await AuthAsync(client);

        async Task<string> Status(int ruleId)
        {
            using var response = await SendAsync(client, session, "/battle/entry", new { battleRuleId = ruleId });
            return response.Headers.GetValues("x-app-status-code").Single();
        }

        Assert.Equal("0", await Status(10));
        Assert.Equal("1", await Status(8));
        clock.Now = KothHour.AddHours(1);
        Assert.Equal("1", await Status(10));
        Assert.Equal("0", await Status(9));
    }

    [Fact]
    public async Task A_taken_rule_id_leaves_koth_fully_off()
    {
        var repo = RepositoryPaths.FindRoot(AppContext.BaseDirectory);
        var rules = JsonNode.Parse(File.ReadAllText(Path.Combine(repo, "config/masters_battle_rule.json")))!.AsArray();
        var taken = rules.First(r => Int(r, "id") == 2)!.DeepClone();
        taken["id"] = 9;
        rules.Add(taken);
        _otomo.ReplaceMasterRows("kf.masters.battle_rule", rules.ToJsonString());

        var off = await ServedAsync(false);
        var on = await ServedAsync(true);
        Assert.Equal(off.Version, on.Version);
        foreach (var name in off.Bodies.Keys) Assert.Equal(off.Bodies[name], on.Bodies[name]);

        // Rotation and entry stay on the three-mode cycle too.
        var client = Server(true, new Clock(KothHour)).CreateClient();
        var session = await AuthAsync(client);
        using var entry = await SendAsync(client, session, "/battle/entry",
            new { battleRuleId = RankedModeRotation.RuleIdAt(KothHour) });
        Assert.Equal("0", entry.Headers.GetValues("x-app-status-code").Single());
    }

    [Fact]
    public async Task Published_translation_without_koth_rows_is_extended_and_existing_koth_keys_are_replaced()
    {
        _otomo.ReplaceMasterRows("kf.masters.translation",
            """[{"id":41,"key":"common.ok","text":"OK"},{"id":7,"key":"koth.radius_cm","text":"1"}]""");
        File.WriteAllText(Path.Combine(_overrides, "koth_settings.json"), """{"capture_ms":20000,"radius_cm":800}""");

        var rows = (await ServedAsync(true)).Table("Translation");
        var radius = Assert.Single(rows, r => r!["key"]!.GetValue<string>() == "koth.radius_cm");
        Assert.Equal(7, Int(radius, "id"));
        Assert.Equal("800", radius!["text"]!.GetValue<string>());
        var capture = Assert.Single(rows, r => r!["key"]!.GetValue<string>() == "koth.capture_ms");
        Assert.Equal(42, Int(capture, "id"));
        Assert.Equal("20000", capture!["text"]!.GetValue<string>());
        Assert.Equal(rows.Count, rows.Select(r => Int(r, "id")).Distinct().Count());
    }

    [Theory]
    // no file
    [InlineData(null, null, "90000,600,700,1,60000")]
    // config file only
    [InlineData("""{"capture_ms":30000,"radius_cm":700,"speed_permille":500,"lead_percent":2,"overtime_max_ms":0}""", null,
        "30000,700,500,2,0")]
    // the override replaces the whole file
    [InlineData("""{"capture_ms":30000,"radius_cm":700}""", """{"capture_ms":40000}""", "40000,600,700,1,60000")]
    // clamped, non-integer and missing values
    [InlineData("""{"capture_ms":1,"radius_cm":99999,"speed_permille":"500","lead_percent":2.5}""", null,
        "10000,1000,700,1,60000")]
    [InlineData("""{"capture_ms":999999999999,"radius_cm":300,"speed_permille":1001,"lead_percent":0,"overtime_max_ms":-5}""",
        null, "150000,500,1000,1,0")]
    // radius limits, a stored value from the old 3-15 m range, and a missing or unparsable one
    [InlineData("""{"radius_cm":499}""", null, "90000,500,700,1,60000")]
    [InlineData("""{"radius_cm":500}""", null, "90000,500,700,1,60000")]
    [InlineData("""{"radius_cm":600}""", null, "90000,600,700,1,60000")]
    [InlineData("""{"radius_cm":1000}""", null, "90000,1000,700,1,60000")]
    [InlineData("""{"radius_cm":1001}""", null, "90000,1000,700,1,60000")]
    [InlineData("""{"radius_cm":1500}""", null, "90000,1000,700,1,60000")]
    [InlineData("""{"capture_ms":30000}""", null, "30000,600,700,1,60000")]
    [InlineData("""{"radius_cm":"800"}""", null, "90000,600,700,1,60000")]
    // overtime ceiling: 180 s of battle plus at most 120 s
    [InlineData("""{"overtime_max_ms":120000}""", null, "90000,600,700,1,120000")]
    [InlineData("""{"overtime_max_ms":120001}""", null, "90000,600,700,1,120000")]
    [InlineData("""{"overtime_max_ms":180000}""", null, "90000,600,700,1,120000")]
    // broken files
    [InlineData("{not json", null, "90000,600,700,1,60000")]
    [InlineData("""{"capture_ms":30000}""", "[1,2]", "90000,600,700,1,60000")]
    [InlineData("""{"capture_ms":30000,"capture_ms":40000}""", null, "90000,600,700,1,60000")]
    public void Settings_fall_back_override_and_clamp(string? config, string? overridden, string expected)
    {
        // A marker .sln makes this temporary directory its own repository root.
        var root = Path.Combine(_root, "settings");
        Directory.CreateDirectory(Path.Combine(root, "config"));
        File.WriteAllText(Path.Combine(root, "KickFlight.PrivateServer.sln"), "");
        if (config is not null) File.WriteAllText(Path.Combine(root, "config/koth_settings.json"), config);
        if (overridden is not null) File.WriteAllText(Path.Combine(_overrides, "koth_settings.json"), overridden);

        var settings = KothMasterOverlay.ReadSettings(root, _overrides, NullLogger.Instance);

        Assert.Equal(expected, string.Join(",", settings.Select(s => s.Value.ToString(CultureInfo.InvariantCulture))));
    }

    [Fact]
    public async Task Ranked_koth_results_move_the_koth_ladder_for_both_teams_and_survive_240_seconds()
    {
        // Rooms use the real clock. Entries are made in the next KotH hour, results 5 minutes past real time so the
        // room is old enough to be counted.
        var kothEntry = KothHour;
        while (kothEntry < DateTimeOffset.UtcNow) kothEntry = kothEntry.AddHours(4);
        var clock = new Clock(kothEntry);
        var factory = Server(true, clock);
        var client = factory.CreateClient();
        var matchmaking = factory.Services.GetRequiredService<BattleMatchmakingService>();
        matchmaking.MatchWindow = TimeSpan.FromSeconds(2);
        matchmaking.JoinIncrementBaseSeconds = 0;
        var ops = factory.Services.GetRequiredService<OpsTelemetryService>();
        var first = await AuthAsync(client);
        var second = await AuthAsync(client);

        // scores are (first player's team, second player's team)
        async Task Battle(int firstScore, int secondScore)
        {
            clock.Now = kothEntry;
            var cancel = new CancellationTokenSource();
            var entries = new List<(Session Player, string EntryId, Task Stream, Writer Writer)>();
            foreach (var player in new[] { first, second })
            {
                using var entry = await PostAsync(client, player, "/battle/entry", new { battleRuleId = KothRules.RankedRuleId });
                var writer = new Writer();
                var stream = matchmaking.StreamAssignmentsAsync(
                    entry.RootElement.GetProperty("battleEntryTicketId").GetString()!, writer, cancel.Token);
                entries.Add((player, entry.RootElement.GetProperty("battleEntryId").GetString()!, stream, writer));
            }
            foreach (var e in entries) await e.Writer.Final.WaitAsync(TimeSpan.FromSeconds(20));
            var contexts = entries.Select(e => matchmaking.GetBadgeBattleContext(e.EntryId)!).ToArray();
            Assert.Equal(contexts[0].BattleId, contexts[1].BattleId);
            Assert.NotEqual(contexts[0].OwnTeamType, contexts[1].OwnTeamType);

            clock.Now = DateTimeOffset.UtcNow.AddMinutes(5);
            foreach (var e in entries)
                using (await PostAsync(client, e.Player, "/battle/start",
                           new { battleId = contexts[0].BattleId, battleRuleId = KothRules.RankedRuleId })) { }

            // 180 s of battle plus the default 60 s overtime. The silent-drop deadline is start + 180 + 120 s.
            clock.Now = clock.Now.AddSeconds(240);
            await ops.FlushAsync(TimeSpan.FromSeconds(5));
            ops.Sweep(clock.Now.UtcDateTime);
            await ops.FlushAsync(TimeSpan.FromSeconds(5));
            var rows = await ops.Store.LoadBattleParticipantsAsync(contexts[0].BattleId!, CancellationToken.None);
            var humans = rows.Where(r => r.UserId == first.PlayerId.ToString() || r.UserId == second.PlayerId.ToString()).ToArray();
            Assert.Equal(2, humans.Length);
            Assert.All(humans, r => Assert.DoesNotContain("drop", r.Status.ToString(), StringComparison.OrdinalIgnoreCase));

            for (var i = 0; i < 2; i++)
            {
                var (player, entryId) = (entries[i].Player, entries[i].EntryId);
                var team = contexts[i].OwnTeamType!.Value;
                var (own, other) = i == 0 ? (firstScore, secondScore) : (secondScore, firstScore);
                var before = Points(player, Hill);
                using var result = await PostAsync(client, player, "/battle/result", new
                {
                    battleEntryId = entryId,
                    teamScoreList = new[]
                    {
                        new { teamType = team, score = own },
                        new { teamType = 1 - team, score = other }
                    },
                    userScoreList = new[]
                    {
                        new { userId = player.PlayerId, score = 1, mvpFlag = false, aiFlag = false, breakawayFlag = false, badConnectionFlag = false }
                    }
                });
                Assert.Equal(KothRules.BattleRuleType,
                    result.RootElement.GetProperty("userBattleRank").GetProperty("battleRuleType").GetInt32());
                // Losing 20 is held at session's floor, as in the other ranked modes.
                Assert.Equal(own > other ? before + 50 : own < other ? Math.Max(FakeOtomoSocial.Floor, before - 20) : before,
                    Points(player, Hill));
                Assert.Equal(own > other ? "win" : own < other ? "loss" : "tie",
                    BattleFact(player, entryId).GetProperty("outcome").GetString());
            }

            cancel.Cancel();
            foreach (var e in entries)
                try { await e.Stream; } catch (OperationCanceledException) { }
        }

        await Battle(1, 0);
        Assert.Equal((250, 200), (Points(first, Hill), Points(second, Hill)));
        await Battle(0, 1);
        Assert.Equal((230, 250), (Points(first, Hill), Points(second, Hill)));
        await Battle(0, 0);
        Assert.Equal((230, 250), (Points(first, Hill), Points(second, Hill)));
        // Nothing of this reached Flag Flight.
        Assert.DoesNotContain(_otomo.Awards, award => award.RuleType != Hill);
    }

    private sealed class Writer : IServerStreamWriter<GetAssignmentsResponse>
    {
        private readonly TaskCompletionSource<string> _final = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public WriteOptions? WriteOptions { get; set; }
        public Task<string> Final => _final.Task;

        public Task WriteAsync(GetAssignmentsResponse message)
        {
            if (!string.IsNullOrWhiteSpace(message.Assignment.Connection)) _final.TrySetResult(message.Assignment.Connection);
            return Task.CompletedTask;
        }
    }

    private static async Task<Session> AuthAsync(HttpClient client)
    {
        var uuid = Guid.NewGuid().ToString("N");
        var payload = JsonSerializer.Serialize(new { hash = SessionKey, uuid });
        using var request = new HttpRequestMessage(HttpMethod.Post, "/auth/index")
        {
            Content = new ByteArrayContent(D2CCodec.Encode(Encoding.UTF8.GetBytes(payload), Encoding.ASCII.GetBytes(CommonCode), new byte[16]))
        };
        request.Headers.Host = Host;
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return new Session(response.Headers.GetValues("x-app-access-token").Single(), Encoding.ASCII.GetBytes(SessionKey),
            long.Parse(response.Headers.GetValues("x-app-user-id").Single(), CultureInfo.InvariantCulture),
            OtomoTestEnvironment.Server.AccountFor(OtomoDeviceId.FromDeviceUuid(uuid))!);
    }

    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, Session session, string path, object payload)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = new ByteArrayContent(D2CCodec.Encode(JsonSerializer.SerializeToUtf8Bytes(payload), session.Key, new byte[16]))
        };
        request.Headers.Host = Host;
        request.Headers.Add("x-app-access-token", session.Token);
        var response = await client.SendAsync(request);
        // A refused festival entry is the one answer sent with an HTTP error, so the client reads its text.
        if (path != "/battle/entry" || response.StatusCode != HttpStatusCode.BadRequest)
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return response;
    }

    private static async Task<JsonDocument> PostAsync(HttpClient client, Session session, string path, object payload)
    {
        using var response = await SendAsync(client, session, path, payload);
        Assert.Equal("0", response.Headers.GetValues("x-app-status-code").Single());
        return JsonDocument.Parse(D2CCodec.Decode(await response.Content.ReadAsByteArrayAsync(), session.Key));
    }
}
