using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace KickFlight.BootstrapApi;

/// <summary>
/// King of the Hill battle rules. Both are Flag Flight rules (battleRuleType 2) under new ids; two are needed because
/// rank points are gated on matchType 2.
/// </summary>
public static class KothRules
{
    public const int CasualRuleId = 9;   // mirrors rule 2 (matchType 1)
    public const int RankedRuleId = 10;  // mirrors rule 8 (matchType 2)
    public const int BattleRuleType = 2;
    public const int BattleTimeSeconds = 180;
    public const string Name = "King of the Hill";
    public const string SettingsFileName = "koth_settings.json";
}

/// <summary>
/// Adds the King of the Hill rows on top of the fully resolved masters (config, overrides and inline fallbacks),
/// only when Harness:EnableKoth is set. Every table keyed by a battle rule id gets a copy of the Flag Flight rows,
/// so existing rows and their ids never move. All or nothing: any problem leaves the tables untouched.
/// </summary>
public static class KothMasterOverlay
{
    // Keep non-ASCII master text as it was served, not \uXXXX escaped.
    private static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static readonly (string Key, long Default, long Min, long Max)[] Settings =
    [
        ("capture_ms", 90_000, 10_000, 150_000),
        ("radius_cm", 600, 500, 1_000),
        ("speed_permille", 700, 300, 1_000),
        ("lead_percent", 1, 1, 10),
        ("overtime_max_ms", 60_000, 0, 120_000),
    ];

    private static readonly (int Source, int Target, int MatchType)[] Rules =
    [
        (2, KothRules.CasualRuleId, 1),
        (RankedModeRotation.FlagRuleId, KothRules.RankedRuleId, 2),
    ];

    /// <param name="tables">Table name to plain JSON; changed tables are replaced in place on success.</param>
    /// <returns>The names of the changed tables, or null when KotH could not be applied.</returns>
    public static IReadOnlyList<string>? TryApply(IDictionary<string, string> tables, string contentRoot,
        string overrideDir, ILogger logger)
    {
        try
        {
            var changed = new Dictionary<string, JsonArray>(StringComparer.Ordinal);
            foreach (var (name, json) in tables)
            {
                // The ranker schedule is generated from the rotation, not cloned.
                if (name is "RankerMatchBattleSchedule" || JsonNode.Parse(json) is not JsonArray rows) continue;
                if (name == "BattleRule" ? CloneRules(rows) : CloneKeyedRows(name, rows)) changed[name] = rows;
            }

            Require(changed, "BattleRule", "id");
            Require(changed, "BattleRuleFlagFlightScore", "battleRuleId");
            Require(changed, "BattleRuleField", "battleRuleId");
            Require(changed, "GuardianParameter", "matchType");
            var schedule = changed.GetValueOrDefault("RegularMatchBattleSchedule")?.OfType<JsonObject>()
                .Where(r => Int(r, "battleRuleId") == KothRules.CasualRuleId)
                .Select(r => Int(r, "seasonMatchBattleRuleType")).ToHashSet();
            if (schedule is null || !schedule.Contains(3) || !schedule.Contains(-1))
                throw new InvalidOperationException("RegularMatchBattleSchedule has no rule 2 row in both groups 3 and -1");

            var translation = JsonNode.Parse(tables["Translation"])!.AsArray();
            AddTranslations(translation, contentRoot, overrideDir, logger);
            changed["Translation"] = translation;

            foreach (var (name, rows) in changed) tables[name] = rows.ToJsonString(Json);
            return changed.Keys.ToList();
        }
        catch (Exception error)
        {
            logger.LogError("King of the Hill is enabled but stays OFF: {Error}", error.Message);
            return null;
        }
    }

    private static void Require(Dictionary<string, JsonArray> changed, string table, string column)
    {
        var found = changed.GetValueOrDefault(table)?.OfType<JsonObject>().Select(r => Int(r, column)).ToHashSet();
        if (found is null || Rules.Any(rule => !found.Contains(rule.Target)))
            throw new InvalidOperationException($"{table} lacks the Flag Flight rows (rules 2 and 8) to copy");
    }

    private static int? Int(JsonObject row, string column) =>
        row[column] is JsonValue value && value.TryGetValue<int>(out var number) ? number : null;

    private static bool CloneRules(JsonArray rows)
    {
        var existing = rows.OfType<JsonObject>().ToList();
        if (existing.Any(r => Rules.Any(rule => Int(r, "id") == rule.Target)))
            throw new InvalidOperationException("BattleRule already uses id 9 or 10");
        foreach (var (source, target, matchType) in Rules)
        {
            var row = existing.FirstOrDefault(r => Int(r, "id") == source);
            if (row is null) continue;
            var copy = row.DeepClone().AsObject();
            copy["id"] = target;
            copy["name"] = KothRules.Name;
            copy["matchType"] = matchType;
            copy["battleRuleType"] = KothRules.BattleRuleType;
            copy["battleTimeSecond"] = KothRules.BattleTimeSeconds;
            rows.Add((JsonNode)copy);
        }
        return rows.Count > existing.Count;
    }

    private static bool CloneKeyedRows(string table, JsonArray rows)
    {
        // GuardianParameter carries the rule id in "matchType" (the client predicate, see GuardianBalance).
        var column = table == "GuardianParameter" ? "matchType" : "battleRuleId";
        var existing = rows.OfType<JsonObject>().ToList();
        if (existing.Any(r => Rules.Any(rule => Int(r, column) == rule.Target)))
            throw new InvalidOperationException($"{table} already has rows for battle rule 9 or 10");

        var ids = existing.Select(r => Int(r, "id") ?? 0).ToHashSet();
        var nextId = ids.DefaultIfEmpty(0).Max();
        foreach (var (source, target, _) in Rules)
        foreach (var row in existing.Where(r => Int(r, column) == source))
        {
            var copy = row.DeepClone().AsObject();
            copy[column] = target;
            var id = Int(row, "id") ?? 0;
            // Keep the existing id conventions: the score lookup is by row id (= rule id), GuardianParameter ids are
            // rule id x 100 + rank, and two more tables number their rows by rule id.
            var newId = table switch
            {
                "BattleRuleFlagFlightScore" => target,
                "GuardianParameter" => id + (target - source) * 100,
                "BattleRuleParameter" or "BattleRankingClass" when id == source => target,
                _ => ++nextId
            };
            if (!ids.Add(newId)) throw new InvalidOperationException($"{table} row id {newId} is already taken");
            copy["id"] = newId;
            if (table == "RegularMatchBattleSchedule")
            {
                copy["sortOrder"] = 1 + rows.OfType<JsonObject>()
                    .Where(r => Int(r, "seasonMatchBattleRuleType") == Int(row, "seasonMatchBattleRuleType") &&
                                Int(r, "groupId") == Int(row, "groupId"))
                    .Max(r => Int(r, "sortOrder") ?? 0);
            }
            rows.Add((JsonNode)copy);
        }
        return rows.Count > existing.Count;
    }

    private static void AddTranslations(JsonArray translation, string contentRoot, string overrideDir, ILogger logger)
    {
        var texts = ReadSettings(contentRoot, overrideDir, logger)
            .Select(s => (Key: "koth." + s.Key, Text: s.Value.ToString(CultureInfo.InvariantCulture)))
            .ToList();

        try
        {
            var path = RepositoryPaths.Resolve("config/koth_translation.json", contentRoot);
            if (File.Exists(path))
            {
                using var document = JsonDocument.Parse(File.ReadAllText(path));
                var named = document.RootElement.EnumerateArray()
                    .Select(e => (Key: e.GetProperty("key").GetString()!, Text: e.GetProperty("text").GetString()!))
                    .Where(e => e.Key.StartsWith("koth.", StringComparison.Ordinal) && texts.All(t => t.Key != e.Key))
                    .ToList();
                texts.AddRange(named);
            }
        }
        catch (Exception error)
        {
            logger.LogWarning("Ignoring unreadable koth_translation.json: {Error}", error.Message);
        }

        Upsert(translation, texts);
    }

    /// <summary>Writes the koth.bot.&lt;kickerId&gt; rows into a served Translation master; existing ids never move.</summary>
    public static string ApplyBotRows(string translationJson, BotAiProfileSnapshot snapshot)
    {
        var translation = JsonNode.Parse(translationJson)!.AsArray();
        Upsert(translation, KothBotProfiles.TranslationRows(snapshot));
        return translation.ToJsonString(Json);
    }

    private static void Upsert(JsonArray translation, IEnumerable<(string Key, string Text)> texts)
    {
        var nextId = translation.OfType<JsonObject>().Select(r => Int(r, "id") ?? 0).DefaultIfEmpty(0).Max();
        foreach (var (key, text) in texts)
        {
            var matches = translation.OfType<JsonObject>()
                .Where(r => r["key"] is JsonValue v && v.TryGetValue<string>(out var k) && k == key).ToList();
            foreach (var row in matches) row["text"] = text;
            if (matches.Count == 0)
                translation.Add((JsonNode)new JsonObject { ["id"] = ++nextId, ["key"] = key, ["text"] = text });
        }
    }

    /// <summary>The override directory's file wins over config/; anything missing or broken falls back to defaults.</summary>
    public static IReadOnlyList<(string Key, long Value)> ReadSettings(string contentRoot, string overrideDir, ILogger logger)
    {
        JsonObject? file = null;
        try
        {
            var path = Path.Combine(overrideDir, KothRules.SettingsFileName);
            if (!File.Exists(path))
                path = RepositoryPaths.Resolve("config/" + KothRules.SettingsFileName, contentRoot);
            if (File.Exists(path)) file = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
            else logger.LogWarning("{File} not found; using the defaults", KothRules.SettingsFileName);
        }
        catch (Exception error)
        {
            logger.LogWarning("Ignoring unreadable {File}: {Error}", KothRules.SettingsFileName, error.Message);
        }

        var result = new List<(string, long)>(Settings.Length);
        foreach (var (key, fallback, min, max) in Settings)
        {
            var value = fallback;
            try
            {
                if (file?[key] is JsonValue node && node.TryGetValue<long>(out var number))
                {
                    value = Math.Clamp(number, min, max);
                    if (value != number)
                        logger.LogWarning("KotH {Key}={Value} is outside {Min}..{Max}; using {Clamped}", key, number, min, max, value);
                }
                else if (file is not null)
                {
                    logger.LogWarning("KotH {Key} is missing or not an integer; using {Default}", key, fallback);
                }
            }
            catch (ArgumentException error)
            {
                // Duplicate keys surface on first lookup.
                logger.LogWarning("KotH {Key} is unreadable ({Error}); using {Default}", key, error.Message, fallback);
            }
            result.Add((key, value));
        }
        return result;
    }
}
