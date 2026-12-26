using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using KickFlight.BootstrapApi;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace KickFlight.BootstrapApi.Tests;

// King of the Hill bot tuning: stored in separate config/koth_bot_profiles.json so bot_ai_profiles.json stays rollback-safe.
public sealed partial class KothTests
{
    private static string BaseSeedJson() =>
        File.ReadAllText(Path.Combine(RepositoryPaths.FindRoot(AppContext.BaseDirectory), "config", "bot_ai_profiles.json"));

    private static string KothSeedJson() =>
        File.ReadAllText(Path.Combine(RepositoryPaths.FindRoot(AppContext.BaseDirectory), "config", "koth_bot_profiles.json"));

    private static string SeedJson()
    {
        var merged = JsonNode.Parse(BaseSeedJson())!;
        var profiles = merged["profiles"]!.AsArray();
        foreach (var entry in JsonNode.Parse(KothSeedJson())!["profiles"]!.AsArray())
            profiles.Add(entry!.DeepClone());
        return merged.ToJsonString();
    }

    private static JsonObject BotEntry(JsonNode config, string mode, int kickerId) =>
        config["profiles"]!.AsArray().OfType<JsonObject>()
            .Single(p => p["mode"]!.GetValue<string>() == mode && p["kickerId"]!.GetValue<int>() == kickerId);

    private static JsonNode WithoutKoth(JsonNode config)
    {
        var rows = config["profiles"]!.AsArray();
        foreach (var row in rows.Where(r => r!["mode"]!.GetValue<string>() == KothBotProfiles.ModeName).ToList())
            rows.Remove(row);
        return config;
    }

    [Theory]
    [InlineData(50, 1500, 642554162u)]
    [InlineData(0, 500, 0u)]
    [InlineData(100, 8000, 4237898340u)]
    public void Koth_bot_weights_pack_as_the_client_contract(int weight, int interval, uint expected)
    {
        var step = (uint)(interval / 500 - 1);
        Assert.Equal(expected, (uint)weight | (uint)weight << 7 | (uint)weight << 14 | (uint)weight << 21 | step << 28);
        Assert.Equal(expected, KothBotProfiles.Pack(new(weight, weight, weight, weight, interval)));
    }

    [Fact]
    public void Koth_bot_packing_keeps_each_field_in_its_bits()
    {
        var packed = KothBotProfiles.Pack(new(1, 2, 3, 4, 2500));
        Assert.Equal(1u | 2u << 7 | 3u << 14 | 4u << 21 | 4u << 28, packed);
    }

    [Fact]
    public void Koth_bot_seed_files_are_separate_and_base_stays_rollback_safe()
    {
        var baseDoc = JsonNode.Parse(BaseSeedJson())!;
        var baseProfiles = baseDoc["profiles"]!.AsArray().OfType<JsonObject>().ToList();
        Assert.Equal(42, baseProfiles.Count);
        Assert.DoesNotContain(baseProfiles, p => p["mode"]!.GetValue<string>() == KothBotProfiles.ModeName);
        Assert.DoesNotContain(baseProfiles, p => p.ContainsKey("koth"));

        var kothResult = BotAiConfigurationValidator.ValidateKothOnly(KothSeedJson());
        Assert.True(kothResult.IsValid, string.Join("; ", kothResult.Errors));
        Assert.Equal(14, kothResult.Configuration!.Profiles.Count);
    }

    [Fact]
    public void Koth_bot_seed_matches_defaults_and_flag_values()
    {
        var result = BotAiConfigurationValidator.Validate(SeedJson());
        Assert.True(result.IsValid, string.Join("; ", result.Errors));
        var snapshot = result.ToSnapshot("seed");
        Assert.Equal(42, snapshot.AllPolicies.Count);
        Assert.Equal(14, snapshot.Koth.Count);
        foreach (var (kickerId, koth) in snapshot.Koth)
        {
            var flag = snapshot.GetPolicyByKicker(1, kickerId)!;
            Assert.Equal(KothBotProfiles.DefaultWeights(kickerId), koth.Weights);
            Assert.Equal(flag with { ParameterId = 71 + kickerId, ModeIndex = KothBotProfiles.ModeIndex }, koth.Native);
        }
    }

    [Fact]
    public void Koth_bot_gap_is_filled_from_the_files_own_flag_values()
    {
        var config = WithoutKoth(JsonNode.Parse(SeedJson())!);
        BotEntry(config, "FlagFlight", 4)["motivations"]!["attack"] = 11;
        var result = BotAiConfigurationValidator.Validate(config.ToJsonString());
        Assert.True(result.IsValid, string.Join("; ", result.Errors));
        var snapshot = result.ToSnapshot("old");
        Assert.Equal(11, snapshot.Koth[4].Native.AttackMotivation);
        Assert.Equal(KothBotProfiles.DefaultWeights(4), snapshot.Koth[4].Weights);
    }

    [Theory]
    [InlineData("capture", "0", true)]
    [InlineData("fight", "100", true)]
    [InlineData("decisionIntervalMs", "500", true)]
    [InlineData("decisionIntervalMs", "8000", true)]
    [InlineData("capture", "-1", false)]
    [InlineData("defend", "101", false)]
    [InlineData("block", "50.5", false)]
    [InlineData("fight", "\"50\"", false)]
    [InlineData("fight", "null", false)]
    [InlineData("decisionIntervalMs", "0", false)]
    [InlineData("decisionIntervalMs", "750", false)]
    [InlineData("decisionIntervalMs", "8500", false)]
    [InlineData("speed", "50", false)]
    public void Koth_bot_limits(string field, string value, bool valid)
    {
        var config = JsonNode.Parse(SeedJson())!;
        BotEntry(config, KothBotProfiles.ModeName, 3)["koth"]![field] = JsonNode.Parse(value);
        var result = BotAiConfigurationValidator.Validate(config.ToJsonString());
        Assert.Equal(valid, result.IsValid);
        if (!valid) Assert.Contains(result.Errors, e => e.Contains(field));
    }

    [Fact]
    public void Koth_bot_structure_rejections()
    {
        void Rejects(Action<JsonNode> change, string message)
        {
            var config = JsonNode.Parse(SeedJson())!;
            change(config);
            var result = BotAiConfigurationValidator.Validate(config.ToJsonString());
            Assert.False(result.IsValid);
            Assert.Contains(result.Errors, e => e.Contains(message));
        }

        const string koth = KothBotProfiles.ModeName;
        Rejects(c => BotEntry(c, koth, 14)["kickerId"] = 15, "unknown kickerId 15");
        Rejects(c => BotEntry(c, koth, 2).Remove("koth"), "requires a 'koth' object");
        Rejects(c => BotEntry(c, "FlagFlight", 2)["koth"] = BotEntry(c, koth, 2)["koth"]!.DeepClone(), "only allowed in mode");
        Rejects(c => c["profiles"]!.AsArray().Remove(BotEntry(c, koth, 9)), "mode 'KingOfTheHill' and kickerId 9");
        Rejects(c => BotEntry(c, koth, 9)["parameterId"] = 99, "canonical formula 80");
    }

    [Fact]
    public void Koth_rules_use_the_koth_profile_and_flag_rules_the_flag_one()
    {
        Environment.SetEnvironmentVariable(ExperimentalAiRoleService.EnvFlagName, "1");
        try
        {
            var snapshot = BotAiConfigurationValidator.Validate(SeedJson()).ToSnapshot("seed");
            for (var kicker = 1; kicker <= 14; kicker++)
            {
                foreach (var rule in new[] { KothRules.CasualRuleId, KothRules.RankedRuleId })
                {
                    Assert.Equal(71 + kicker, snapshot.ResolveParameterId(null, kicker, rule));
                    Assert.Equal(71 + kicker, snapshot.ResolveParameterId("hunter", kicker, rule));
                }
                foreach (var rule in new[] { 2, 8 })
                    Assert.Equal(BotAiDefaults.GetStableParameterId(1, kicker), snapshot.ResolveParameterId(null, kicker, rule));
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable(ExperimentalAiRoleService.EnvFlagName, null);
        }
    }

    private async Task<(string Version, string Translation, JsonArray Ai)> BotMastersAsync(HttpClient client)
    {
        async Task<(string, string)> Get(string name)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "/demo-master/" + name);
            request.Headers.Host = Host;
            using var response = await client.SendAsync(request);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return (response.Headers.GetValues("x-app-master-hash").Single(), Encoding.UTF8.GetString(
                D2CCodec.Decode(await response.Content.ReadAsByteArrayAsync(), Encoding.ASCII.GetBytes(CommonCode))));
        }

        var (version, translation) = await Get("Translation");
        var (_, ai) = await Get("KickerAiParameter");
        return (version, translation, JsonNode.Parse(ai)!.AsArray());
    }

    private static Dictionary<string, string> BotRows(string translation) =>
        JsonNode.Parse(translation)!.AsArray()
            .Where(r => r!["key"]!.GetValue<string>().StartsWith(KothBotProfiles.TranslationKeyPrefix, StringComparison.Ordinal))
            .ToDictionary(r => r!["key"]!.GetValue<string>(), r => r!["text"]!.GetValue<string>());

    private static string[] Rows(JsonArray table, Func<JsonNode, bool> keep) =>
        table.Where(r => keep(r!)).Select(r => r!.ToJsonString()).ToArray();

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Koth_bot_save_reaches_the_served_masters_without_restart(bool aiRoles)
    {
        var path = Path.Combine(_root, "bot_ai_profiles.json");
        var original = WithoutKoth(JsonNode.Parse(SeedJson())!).ToJsonString(); // an override from before KotH
        File.WriteAllText(path, original);
        Environment.SetEnvironmentVariable(BotAiProfileProvider.ConfigPathEnvVar, path);
        Environment.SetEnvironmentVariable(ExperimentalAiRoleService.EnvFlagName, aiRoles ? "1" : null);
        try
        {
            var client = Server(koth: true).CreateClient();
            var before = await BotMastersAsync(client);
            Assert.Equal(original, File.ReadAllText(path));
            var rows = BotRows(before.Translation);
            Assert.Equal(14, rows.Count);
            Assert.Equal(KothBotProfiles.Pack(KothBotProfiles.DefaultWeights(3)).ToString(), rows["koth.bot.3"]);
            Assert.Equal(aiRoles ? 14 : 0, Rows(before.Ai, r => Int(r, "id") is >= 72 and <= 85).Length);

            var config = JsonNode.Parse(SeedJson())!;
            BotEntry(config, KothBotProfiles.ModeName, 3)["koth"]!["capture"] = 99;
            BotEntry(config, "FlagFlight", 3)["motivations"]!["attack"] = 7;
            File.WriteAllText(path, config.ToJsonString()); // picked up by the file watcher

            var after = before;
            for (var i = 0; i < 100 && after.Version == before.Version; i++)
            {
                await Task.Delay(100);
                after = await BotMastersAsync(client);
            }

            Assert.NotEqual(before.Version, after.Version);
            var changed = BotRows(after.Translation);
            Assert.Equal(KothBotProfiles.Pack(KothBotProfiles.DefaultWeights(3) with { Capture = 99 }).ToString(),
                changed["koth.bot.3"]);
            Assert.Equal(rows.Where(r => r.Key != "koth.bot.3"), changed.Where(r => r.Key != "koth.bot.3"));
            Func<JsonNode, bool> notBot = r => !r["key"]!.GetValue<string>().StartsWith("koth.bot.", StringComparison.Ordinal);
            Assert.Equal(Rows(JsonNode.Parse(before.Translation)!.AsArray(), notBot),
                Rows(JsonNode.Parse(after.Translation)!.AsArray(), notBot));
            if (aiRoles)
            {
                var kothRow = after.Ai.Single(r => Int(r, "id") == 74)!;
                Assert.Equal(Int(config["profiles"]!.AsArray().First(p => Int(p, "parameterId") == 74)!["motivations"], "attack"),
                    Int(kothRow, "attackMotivation")); // the Flag edit did not reach KotH
                Assert.Equal(7, Int(after.Ai.Single(r => Int(r, "id") == 29), "attackMotivation"));
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable(BotAiProfileProvider.ConfigPathEnvVar, null);
            Environment.SetEnvironmentVariable(ExperimentalAiRoleService.EnvFlagName, null);
        }
    }

    [Fact]
    public async Task Koth_bot_separate_file_hot_reloads_without_touching_base_file()
    {
        var basePath = Path.Combine(_root, "bot_ai_profiles.json");
        var kothPath = Path.Combine(_root, KothBotProfiles.ConfigFileName);
        var baseOriginal = BaseSeedJson();
        File.WriteAllText(basePath, baseOriginal);
        File.WriteAllText(kothPath, KothSeedJson());
        Environment.SetEnvironmentVariable(BotAiProfileProvider.ConfigPathEnvVar, basePath);
        try
        {
            var client = Server(koth: true).CreateClient();
            var before = await BotMastersAsync(client);
            var rowsBefore = BotRows(before.Translation);
            Assert.Equal(KothBotProfiles.Pack(KothBotProfiles.DefaultWeights(5)).ToString(), rowsBefore["koth.bot.5"]);

            var kothDoc = JsonNode.Parse(KothSeedJson())!;
            BotEntry(kothDoc, KothBotProfiles.ModeName, 5)["koth"]!["defend"] = 88;
            File.WriteAllText(kothPath, kothDoc.ToJsonString());

            var after = before;
            for (var i = 0; i < 100 && after.Version == before.Version; i++)
            {
                await Task.Delay(100);
                after = await BotMastersAsync(client);
            }

            Assert.NotEqual(before.Version, after.Version);
            Assert.Equal(baseOriginal, File.ReadAllText(basePath));
            var rowsAfter = BotRows(after.Translation);
            Assert.Equal(KothBotProfiles.Pack(KothBotProfiles.DefaultWeights(5) with { Defend = 88 }).ToString(),
                rowsAfter["koth.bot.5"]);
        }
        finally
        {
            Environment.SetEnvironmentVariable(BotAiProfileProvider.ConfigPathEnvVar, null);
        }
    }

    [Fact]
    public async Task Koth_bot_rows_are_absent_when_koth_is_off_and_add_only_new_ids_when_on()
    {
        Environment.SetEnvironmentVariable(ExperimentalAiRoleService.EnvFlagName, "1");
        try
        {
            var off = await BotMastersAsync(Server(koth: false).CreateClient());
            var on = await BotMastersAsync(Server(koth: true).CreateClient());
            Assert.Empty(BotRows(off.Translation));
            Assert.Empty(Rows(off.Ai, r => Int(r, "id") is >= 72 and <= 85));
            Assert.Equal(Rows(off.Ai, _ => true), Rows(on.Ai, r => Int(r, "id") is not (>= 72 and <= 85)));
        }
        finally
        {
            Environment.SetEnvironmentVariable(ExperimentalAiRoleService.EnvFlagName, null);
        }
    }
}
