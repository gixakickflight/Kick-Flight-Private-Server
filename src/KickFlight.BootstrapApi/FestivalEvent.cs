using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace KickFlight.BootstrapApi;

public sealed record FestivalTeam(int Id, string Name, string Color);

public sealed record FestivalRulePage(string Title, string Text);

/// <summary>Before the start, open for play, counting (the client's "aggregate"), results shown, over.</summary>
public enum FestivalPhase { Before, Open, Counting, Results, Over }

/// <summary>
/// One festival (the original game called its event "Flying Fes"): two teams, festival matches on their own arenas, a team result.
/// Read from festival_settings.json, whose dates carry their UTC offset. The client reads a date without one in the phone's
/// own time zone, which would open the event at a different moment in every country, so the served dates carry it too.
/// </summary>
public sealed record FestivalEvent(string EventId, string Name, string Theme, DateTimeOffset Start, DateTimeOffset End,
    DateTimeOffset ResultAt, DateTimeOffset ResultUntil, int Crystals, int WinPoints, int LossPoints,
    int WinnerDiscs, int OtherDiscs, IReadOnlyList<int> Fields, IReadOnlyList<FestivalTeam> Teams, IReadOnlyList<FestivalRulePage> Rules)
{
    /// <summary>The festival battle rule (matchType 4). Every event reuses it; EventId tells them apart here.</summary>
    public const int RuleId = 6;
    public const int MatchType = 4;
    public const int BattleRuleType = 1;
    /// <summary>Rank S. The client opens a festival only to players whose best rank is at least this.</summary>
    public const int MinimumRank = 7;
    public const string SettingsFileName = "festival_settings.json";
    private const string DateFormat = "yyyy-MM-ddTHH:mm:sszzz";

    public FestivalPhase PhaseAt(DateTimeOffset now) =>
        now < Start ? FestivalPhase.Before
        : now < End ? FestivalPhase.Open
        : now < ResultAt ? FestivalPhase.Counting
        : now < ResultUntil ? FestivalPhase.Results
        : FestivalPhase.Over;

    public static string Wire(DateTimeOffset value) =>
        value.ToString(DateFormat, CultureInfo.InvariantCulture);

    /// <summary>The override directory's file wins over config/. Throws when it is missing or not a usable event.</summary>
    public static FestivalEvent Load(string contentRoot, string overrideDir)
    {
        var path = Path.Combine(overrideDir, SettingsFileName);
        if (!File.Exists(path)) path = RepositoryPaths.Resolve("config/" + SettingsFileName, contentRoot);
        return Parse(File.ReadAllText(path));
    }

    public static FestivalEvent Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        string Text(JsonElement from, string name) => from.GetProperty(name).GetString() is { Length: > 0 } value
            ? value : throw new InvalidDataException($"{name} is empty");
        DateTimeOffset Date(string name) => DateTimeOffset.ParseExact(Text(root, name), DateFormat, CultureInfo.InvariantCulture);

        var parsed = new FestivalEvent(Text(root, "event_id"), Text(root, "name"), Text(root, "theme"),
            Date("start"), Date("end"), Date("result_at"), Date("result_until"),
            root.GetProperty("crystals").GetInt32(), root.GetProperty("win_points").GetInt32(),
            root.GetProperty("loss_points").GetInt32(),
            root.GetProperty("winner_discs").GetInt32(), root.GetProperty("other_discs").GetInt32(),
            root.GetProperty("fields").EnumerateArray().Select(field => field.GetInt32()).ToArray(),
            root.GetProperty("teams").EnumerateArray()
                .Select(team => new FestivalTeam(team.GetProperty("id").GetInt32(), Text(team, "name"), Text(team, "color"))).ToArray(),
            root.GetProperty("rules").EnumerateArray()
                .Select(rule => new FestivalRulePage(Text(rule, "title"), Text(rule, "text"))).ToArray());

        if (!(parsed.Start < parsed.End && parsed.End <= parsed.ResultAt && parsed.ResultAt < parsed.ResultUntil))
            throw new InvalidDataException("the dates must run start < end <= result_at < result_until");
        // The windows have a left and a right side, and the explanation has five pages.
        if (parsed.Teams.Count != 2 || parsed.Teams[0].Id == parsed.Teams[1].Id || parsed.Teams.Any(team => team.Id <= 0))
            throw new InvalidDataException("a festival has exactly two teams with different positive ids");
        if (parsed.Teams.Any(team => !System.Text.RegularExpressions.Regex.IsMatch(team.Color, "^#[0-9A-Fa-f]{6}$")))
            throw new InvalidDataException("a team color is #RRGGBB");
        if (parsed.Rules.Count != 5) throw new InvalidDataException("the explanation needs exactly five pages");
        if (parsed.Fields.Count == 0 || parsed.Fields.Any(field => field <= 0) || parsed.Fields.Distinct().Count() != parsed.Fields.Count)
            throw new InvalidDataException("fields must name at least one arena, each once");
        if (parsed.Crystals is < 1 or > 100) throw new InvalidDataException("crystals must be 1..100");
        // economy.rules declares match.capsule.festival.1 to .5.
        if (parsed.WinnerDiscs is < 1 or > 5 || parsed.OtherDiscs is < 1 or > 5)
            throw new InvalidDataException("winner_discs and other_discs must be 1..5");
        if (parsed.WinPoints < 0 || parsed.LossPoints < 0) throw new InvalidDataException("points cannot be negative");
        return parsed;
    }

    // --- masters -------------------------------------------------------------------------------------------------

    private static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>Tables ApplyTo reads and replaces.</summary>
    public static readonly string[] Tables = ["BattleRule", "BattleRuleField", "BattleRuleParameter", "Field", "Festival", "FestivalTeam", "Translation"];

    /// <summary>Writes this event into the served tables (name to plain JSON). Rows of other rules never move.</summary>
    public void ApplyTo(IDictionary<string, string> tables)
    {
        var rules = Rows(tables, "BattleRule");
        var rule = rules.OfType<JsonObject>().FirstOrDefault(row => Int(row, "id") == RuleId)
                   ?? throw new InvalidDataException($"BattleRule has no row {RuleId}");
        rule["name"] = Name;
        rule["festivalName"] = Name;
        rule["matchType"] = MatchType;
        rule["battleRuleType"] = BattleRuleType;
        rule["crystalAmount"] = Crystals;
        rule["startDatetime"] = Wire(Start);
        rule["endDatetime"] = Wire(End);

        var ruleFields = Rows(tables, "BattleRuleField");
        foreach (var row in ruleFields.OfType<JsonObject>().Where(row => Int(row, "battleRuleId") == RuleId).ToList())
            ruleFields.Remove(row);
        var nextId = ruleFields.OfType<JsonObject>().Max(row => Int(row, "id") ?? 0);
        foreach (var field in Fields)
            ruleFields.Add((JsonNode)new JsonObject { ["id"] = ++nextId, ["battleRuleId"] = RuleId, ["fieldId"] = field, ["ratio"] = 16 });

        // The line under the event's name on the home card.
        var parameters = Rows(tables, "BattleRuleParameter");
        foreach (var row in parameters.OfType<JsonObject>().Where(row => Int(row, "battleRuleId") == RuleId))
            row["subRuleName"] = $"{Crystals} crystals";

        // A seasonal arena is its base arena's id + 1 and has no minimap of its own; the client maps its layout the
        // same way (FieldObjectInfo.GetConversionFieldId).
        var fields = Rows(tables, "Field");
        foreach (var field in Fields.Where(field => fields.OfType<JsonObject>().All(row => Int(row, "id") != field)))
        {
            var baseField = field / 100 * 100 + 1;
            var source = fields.OfType<JsonObject>().FirstOrDefault(row => Int(row, "id") == baseField)
                         ?? throw new InvalidDataException($"Field has no row {baseField} to base arena {field} on");
            var copy = source.DeepClone().AsObject();
            copy["id"] = field;
            copy["name"] = $"FLD{field:00000}";
            fields.Add((JsonNode)copy);
        }

        var translation = Rows(tables, "Translation");
        foreach (var (key, text) in Texts()) Upsert(translation, key, text);

        tables["BattleRule"] = rules.ToJsonString(Json);
        tables["BattleRuleField"] = ruleFields.ToJsonString(Json);
        tables["BattleRuleParameter"] = parameters.ToJsonString(Json);
        tables["Field"] = fields.ToJsonString(Json);
        tables["Translation"] = translation.ToJsonString(Json);
        tables["Festival"] = JsonSerializer.Serialize(new[] { new { id = 1, battleRuleId = RuleId, theme = Theme } }, Json);
        tables["FestivalTeam"] = JsonSerializer.Serialize(
            Teams.Select(team => new { id = team.Id, battleRuleId = RuleId, name = team.Name, color = team.Color }), Json);
    }

    private IEnumerable<(string Key, string Text)> Texts()
    {
        yield return ("common.battleRuleFestival", Name);
        yield return ("common.battleRuleFestivalMatch", Name);
        for (var page = 0; page < Rules.Count; page++)
        {
            yield return ($"battleRuleDescription.festival{page + 1}Title", Rules[page].Title);
            yield return ($"battleRuleDescription.festival{page + 1}", Rules[page].Text);
        }
        yield return ("battleRuleDescription.festivalRule1Title", $"{Crystals} crystals");
        yield return ("battleRuleDescription.festivalRule1", "Hold more crystals than the other team when time runs out.");
        yield return ("festival.ruleTitle", "How it works");
        yield return ("festival.festivalPoint", "Festival points");
        yield return ("festival.getFestivalPoint", "Festival points earned");
        yield return ("festival.joinTeam", "Your team");
        yield return ("festival.aggregate", "Counting points");
        yield return ("festival.aggregateClose", "Counting points");
        // {0} is the player's team. The list below it is the players this one follows.
        yield return ("festival.detailTeam", "Your team: {0}");
        yield return ("festival.detailEmpty", "No friends have joined yet");
        yield return ("matching.festivalFixedLevelDescription", "Disc levels are fixed in festival matches");
        // The client formats both of these (days left; start and end) and the served texts have no place for the values.
        yield return ("common.lastDay", "{0} days left");
        yield return ("season.termFormat", "{0} - {1}");
        // One line on the results window; {0} is the winning team's name.
        yield return ("festival.resultMessage", "{0} wins!");
        yield return ("festival.resultDraw", "It's a draw!");
        yield return ("festival.presentMessage", "Players win a Festival Capsule!");
        yield return ("festival.resultPoint", "Your points");
        yield return ("festival.resultVote", "Players");
        yield return ("battleSummary.festivalLog", "Festivals");
        yield return ("battleSummary.festivalEmpty", "No festivals yet");
        yield return ("battleSummary.festivalPoint", "Your points");
        yield return ("battleSummary.festivalTeam", "Your team");
        yield return ("battleSummary.festivalTeamRate", "{0} players"); // {0} is a team
    }

    private static JsonArray Rows(IDictionary<string, string> tables, string name) =>
        tables.TryGetValue(name, out var json) && JsonNode.Parse(json) is JsonArray rows
            ? rows : throw new InvalidDataException($"{name} is not served as a list of rows");

    private static int? Int(JsonObject row, string column) =>
        row[column] is JsonValue value && value.TryGetValue<int>(out var number) ? number : null;

    private static void Upsert(JsonArray translation, string key, string text)
    {
        var matches = translation.OfType<JsonObject>()
            .Where(row => row["key"] is JsonValue value && value.TryGetValue<string>(out var found) && found == key).ToList();
        foreach (var row in matches) row["text"] = text;
        if (matches.Count > 0) return;
        var nextId = translation.OfType<JsonObject>().Select(row => Int(row, "id") ?? 0).DefaultIfEmpty(0).Max() + 1;
        translation.Add((JsonNode)new JsonObject { ["id"] = nextId, ["key"] = key, ["text"] = text });
    }
}

/// <summary>One player's part in one festival, inside their saved state. Another event's entry reads as "no team".</summary>
public sealed class FestivalEntry
{
    public string EventId { get; set; } = "";
    public int TeamId { get; set; }
    public int Points { get; set; }
    /// <summary>What each recent battle earned, so a result the client sends twice counts once.</summary>
    public Dictionary<string, int> Battles { get; set; } = new();
    public bool ResultShown { get; set; }
    /// <summary>Whether this event's prize has been added to SessionState.FestivalPrizes (or there is none to add).</summary>
    public bool PrizeDecided { get; set; }
}

/// <summary>A capsule of featured discs won in one event.</summary>
public sealed record FestivalPrize(string EventId, int Discs);

/// <summary>What one team has: its players and their points together.</summary>
public sealed record FestivalTeamTotal(int TeamId, int Players, long Points);
