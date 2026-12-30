using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace KickFlight.BootstrapApi;

/// <summary>
/// Per-language master text. The client sends its language as x-app-language on every API request (including
/// POST /download/master) and clears its translation masters when the player changes language, so the server only
/// has to answer with that language's tables and master hash. English is the served config itself; ja/es/pt/zh (Traditional, the only Chinese the client has) are
/// overlays from config/i18n/*.psv, and anything without an entry stays in English.
///
/// UI files (ui*.psv, official.psv): key|en|ja|es|pt|zh, matched against Translation.key.
/// masters.psv: en|ja|es|pt|zh, matched against the exact English value of the columns in <see cref="TextColumns"/>.
/// </summary>
public sealed class MasterLocalization
{
    public const string English = "en";
    public const string HeaderName = "x-app-language";
    public static readonly string[] Languages = ["ja", "es", "pt", "zh"];

    private static readonly Dictionary<string, string[]> TextColumns = new(StringComparer.Ordinal)
    {
        ["BattleRankingClass"] = ["name"],
        ["BattleReplayChannel"] = ["name"],
        ["BattleRule"] = ["name", "seasonName", "festivalName"],
        ["BattleRuleParameter"] = ["description", "subRuleName"],
        ["Capsule"] = ["name"],
        ["ChatRoom"] = ["name"],
        ["Festival"] = ["theme"],
        ["FestivalTeam"] = ["name"],
        ["DiscGacha"] = ["lotteryDiscRarityGroupName", "lastLotteryDiscRarityGroupName"],
        ["Frame"] = ["name"],
        ["GachaGroup"] = ["name", "informationText", "noticeText"],
        ["GuardianParameter"] = ["name"],
        ["Gear"] = ["name"],
        ["GearSkill"] = ["name"],
        ["Honor"] = ["name"],
        ["Item"] = ["name"],
        ["Kicker"] = ["name", "shortName", "nameSpelling", "voiceActorName", "cv"],
        ["KickerCostume"] = ["costumeName"],
        ["Mission"] = ["title"],
        ["KickerDetail"] =
        [
            "kickerIntroductionText", "profileText", "profile",
            "kickerSkillName", "kickerSkillShortText", "kickerSkillLongText", "kickerSkillDescription",
            "specialSkillName", "specialSkillShortText", "specialSkillLongText", "specialSkillDescription",
            "kickerAbilityName", "kickerAbilityShortText", "kickerAbilityLongText", "abilityName", "abilityDescription",
        ],
        ["Skill"] = ["description"],
    };

    private static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly Dictionary<string, Dictionary<string, string>> _byKey = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Dictionary<string, string>> _byEnglish = new(StringComparer.Ordinal);

    private MasterLocalization()
    {
        foreach (var language in Languages)
        {
            _byKey[language] = new(StringComparer.Ordinal);
            _byEnglish[language] = new(StringComparer.Ordinal);
        }
    }

    /// <summary>
    /// The language served for a client's x-app-language value. Regional codes (es-419, pt_BR, ja-JP) use their
    /// language (every Chinese variant gets the Traditional text); anything unsupported or missing is English.
    /// </summary>
    public static string Normalize(string? header)
    {
        var value = header?.Trim().ToLowerInvariant().Split('-', '_')[0];
        return value is not null && Array.IndexOf(Languages, value) >= 0 ? value : English;
    }

    public static MasterLocalization Load(string contentRoot, ILogger? logger = null)
    {
        var localization = new MasterLocalization();
        var directory = RepositoryPaths.Resolve("config/i18n", contentRoot);
        if (!Directory.Exists(directory))
        {
            logger?.LogWarning("No {Directory}; every client gets English masters", directory);
            return localization;
        }
        var files = Directory.GetFiles(directory, "*.psv").Order(StringComparer.Ordinal).ToArray();
        if (files.Length == 0)
            logger?.LogWarning("No *.psv files in {Directory}; every client gets English masters", directory);
        foreach (var file in files)
        {
            try
            {
                localization.Add(file, logger);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                logger?.LogWarning("Could not read {File}; its texts stay in English: {Error}", file, ex.Message);
            }
        }
        return localization;
    }

    private void Add(string file, ILogger? logger)
    {
        var byEnglish = Path.GetFileName(file) == "masters.psv";
        foreach (var line in File.ReadLines(file))
        {
            if (line.Length == 0 || line.StartsWith("# ", StringComparison.Ordinal)) continue;
            var cells = line.Split('|').Select(c => c.Replace("\\n", "\n")).ToArray();
            // key|en|ja|es|pt|zh or en|ja|es|pt|zh
            var first = byEnglish ? 1 : 2;
            if (cells.Length != first + Languages.Length)
            {
                logger?.LogWarning("{File}: ignored malformed line starting {Start}", Path.GetFileName(file), cells[0]);
                continue;
            }
            var target = byEnglish ? _byEnglish : _byKey;
            for (var i = 0; i < Languages.Length; i++)
            {
                if (cells[first + i].Length > 0) target[Languages[i]][cells[0]] = cells[first + i];
            }
        }
    }

    /// <summary>A server-generated sentence in the given language, or the sentence itself.</summary>
    public string Text(string language, string english) =>
        _byEnglish.TryGetValue(language, out var map) && map.TryGetValue(english, out var text) ? text : english;

    /// <summary>The localized table JSON, or null when nothing in it changes for that language.</summary>
    public string? Localize(string language, string table, string json)
    {
        if (!_byKey.TryGetValue(language, out var byKey)) return null;
        var byEnglish = _byEnglish[language];
        var translation = table == "Translation";
        TextColumns.TryGetValue(table, out var columns);
        if (!translation && columns is null) return null;

        JsonNode? root;
        try { root = JsonNode.Parse(json); }
        catch (JsonException) { return null; }
        if (root is not JsonArray rows) return null;

        var changed = false;
        foreach (var row in rows.OfType<JsonObject>())
        {
            if (translation)
            {
                // A blank row is deliberate (rule help pages covered by banner images): keep it blank.
                if (Str(row["key"]) is { } key && Str(row["text"]) is { Length: > 0 } current
                    && ((FestivalWrites(key) && byEnglish.TryGetValue(current, out var text)) || byKey.TryGetValue(key, out text))
                    && current != text)
                {
                    row["text"] = text;
                    changed = true;
                }
                continue;
            }
            foreach (var column in columns!)
            {
                if (Str(row[column]) is { } english && byEnglish.TryGetValue(english, out var text) && text != english)
                {
                    row[column] = text;
                    changed = true;
                }
            }
        }
        return changed ? rows.ToJsonString(Json) : null;
    }

    // FestivalEvent.Texts puts its own sentence under these client keys ("{0} wins!" where the client's table says
    // "Result"), so the sentence is translated, and the key's usual translation is only the fallback.
    private static bool FestivalWrites(string key) =>
        key.StartsWith("festival.", StringComparison.Ordinal)
        || key.StartsWith("battleSummary.festival", StringComparison.Ordinal)
        || key.StartsWith("battleRuleDescription.festival", StringComparison.Ordinal)
        || key.StartsWith("common.battleRuleFestival", StringComparison.Ordinal)
        || key is "common.lastDay" or "season.termFormat" or "matching.festivalFixedLevelDescription";

    private static string? Str(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<string>(out var s) ? s : null;
}
