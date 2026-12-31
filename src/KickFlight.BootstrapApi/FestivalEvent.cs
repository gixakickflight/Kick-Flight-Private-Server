using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using KickFlight.BootstrapApi.Otomo;

namespace KickFlight.BootstrapApi;

public sealed record FestivalTeam(int Id, string Name, string Color);

public sealed record FestivalRulePage(string Title, string Text);

/// <summary>One outcome of the point lottery (the client's LotteryFestivalPointParameter master).</summary>
public sealed record FestivalMultiplier(int Id, string Name, int Coefficient, int Weight);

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

    /// <summary>
    /// Drawn by the server for each festival match; the player chooses and pays nothing. Empty means no lottery.
    /// </summary>
    public IReadOnlyList<FestivalMultiplier> Multipliers { get; init; } = [];

    /// <summary>The Festival tab's missions. Empty unless missions_enabled: economy has to hold their tracks first.</summary>
    public IReadOnlyList<EconomyMissions.Mission> Missions { get; init; } = [];

    private const string LotteryTable = "LotteryFestivalPointParameter";
    private const string MissionTrackPrefix = "mission.festival.";
    private const int MissionTermId = 2, MissionConditionId = 2;

    /// <summary>
    /// The multiplier of one match: the same for everyone in it and for a repeated request, so nothing is stored and
    /// nothing is taken from the client. Null without a lottery or a match id.
    /// </summary>
    public FestivalMultiplier? Draw(string? battleId)
    {
        if (Multipliers.Count == 0 || string.IsNullOrEmpty(battleId)) return null;
        var hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes($"{EventId}:{battleId}"));
        var roll = (int)(System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(hash)
                         % (uint)Multipliers.Sum(row => row.Weight));
        return Multipliers.First(row => (roll -= row.Weight) < 0);
    }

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
                .Select(rule => new FestivalRulePage(Text(rule, "title"), Text(rule, "text"))).ToArray())
        {
            Multipliers = root.TryGetProperty("point_lottery", out var lottery)
                ? lottery.EnumerateArray().Select(row => new FestivalMultiplier(row.GetProperty("id").GetInt32(),
                    Text(row, "name"), row.GetProperty("coefficient").GetInt32(), row.GetProperty("weight").GetInt32())).ToArray()
                : [],
            Missions = ParseMissions(root)
        };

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
        // The client truncates the coefficient to an integer on screen, so only whole ones are honest.
        if (parsed.Multipliers.Any(row => row.Id <= 0 || row.Coefficient is < 1 or > 10 || row.Weight is < 1 or > 1000)
            || parsed.Multipliers.Select(row => row.Id).Distinct().Count() != parsed.Multipliers.Count)
            throw new InvalidDataException("point_lottery needs unique positive ids, coefficients 1..10 and weights 1..1000");
        return parsed;
    }

    // Checked whether or not they are switched on, so a bad table is found before the day it is.
    private static IReadOnlyList<EconomyMissions.Mission> ParseMissions(JsonElement root)
    {
        if (!root.TryGetProperty("missions", out var list)) return [];
        var missions = list.EnumerateArray().Select(row =>
        {
            var id = row.GetProperty("id").GetInt32();
            var track = row.GetProperty("track").GetString() ?? "";
            var title = row.GetProperty("title").GetString() ?? "";
            // MissionType (dump.cs): BattlePlay 4, BattleWin 5.
            var type = row.GetProperty("condition").GetString() switch
            {
                "play" => 4,
                "win" => 5,
                var other => throw new InvalidDataException($"a festival mission counts play or win, not {other}")
            };
            var steps = row.GetProperty("steps").EnumerateArray().Select((step, index) =>
            {
                var coins = step.TryGetProperty("coins", out var c) ? c.GetInt32() : 0;
                var tickets = step.TryGetProperty("tickets", out var t) ? t.GetInt32() : 0;
                var rewards = new List<EconomyMissions.Reward>();
                if (coins > 0) rewards.Add(EconomyMissions.Coins(coins));
                if (tickets > 0) rewards.Add(EconomyMissions.Tickets(tickets));
                var target = step.GetProperty("target").GetInt64();
                if (target <= 0 || coins < 0 || tickets < 0 || rewards.Count == 0)
                    throw new InvalidDataException("a festival mission step needs a positive target and a reward");
                return new EconomyMissions.Step(index, target, rewards);
            }).ToArray();
            // 4xx: the other mission ids are 1xx and 3xx.
            if (id is < 401 or > 499 || !track.StartsWith(MissionTrackPrefix, StringComparison.Ordinal) || title.Length == 0
                || steps.Length is 0 or > 9 || steps.Zip(steps.Skip(1)).Any(pair => pair.First.Target >= pair.Second.Target))
                throw new InvalidDataException("a festival mission needs an id 401..499, a mission.festival. track, a title and rising steps");
            return new EconomyMissions.Mission(track, id, type, 3 /* MissionTermType.Limited */, title, steps);
        }).ToArray();
        if (missions.Select(m => m.MissionId).Distinct().Count() != missions.Length
            || missions.Select(m => m.TrackId).Distinct().Count() != missions.Length)
            throw new InvalidDataException("festival mission ids and tracks are unique");
        return root.TryGetProperty("missions_enabled", out var enabled) && enabled.GetBoolean() ? missions : [];
    }

    // --- masters -------------------------------------------------------------------------------------------------

    private static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>Tables ApplyTo reads and replaces.</summary>
    public static readonly string[] Tables = ["BattleRule", "BattleRuleField", "BattleRuleParameter", "Field", "Festival", "FestivalTeam", "Translation"];

    /// <summary>The served tables this event needs to read.</summary>
    public IEnumerable<string> ReadTables => Missions.Count == 0
        ? Tables
        : Tables.Concat(["Mission", "MissionTask", "MissionReward", "MissionTerm", "MissionCondition"]);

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
        if (Multipliers.Count > 0)
            tables[LotteryTable] = JsonSerializer.Serialize(Multipliers.Select(row => new
            {
                id = row.Id, lotteryFestivalPointId = row.Id, name = row.Name, coefficient = row.Coefficient
            }), Json);
        if (Missions.Count > 0) ApplyMissions(tables);
    }

    // The client files a mission under its Festival tab by the condition's battleRuleId (MissionUtil.GetFestivalMissionTasks).
    private void ApplyMissions(IDictionary<string, string> tables)
    {
        var missionIds = Missions.Select(m => m.MissionId).ToHashSet();
        var taskIds = Missions.SelectMany(m => m.Steps.Select(step => m.TaskId(step.Index))).ToHashSet();

        JsonArray Without(string table, string column, HashSet<int> ids)
        {
            var rows = Rows(tables, table);
            foreach (var row in rows.OfType<JsonObject>().Where(row => Int(row, column) is { } id && ids.Contains(id)).ToList())
                rows.Remove(row);
            return rows;
        }
        void Add(JsonArray rows, object row) => rows.Add(JsonSerializer.SerializeToNode(row, Json));

        var missions = Without("Mission", "id", missionIds);
        var tasks = Without("MissionTask", "id", taskIds);
        var rewards = Without("MissionReward", "missionTaskId", taskIds);
        var rewardId = rewards.OfType<JsonObject>().Select(row => Int(row, "id") ?? 0).DefaultIfEmpty(0).Max();
        foreach (var mission in Missions)
        {
            Add(missions, new
            {
                id = mission.MissionId, missionType = mission.MissionType, missionTermType = mission.TermType,
                missionTargetType = 1, randomGroupId = 0, title = mission.Title, sortOrder = mission.MissionId,
                missionTermId = MissionTermId, missionConditionId = MissionConditionId, displayFlag = true, presentFlag = false
            });
            foreach (var step in mission.Steps)
            {
                Add(tasks, new { id = mission.TaskId(step.Index), missionId = mission.MissionId, value = step.Target, displayFlag = true });
                foreach (var reward in step.Rewards)
                    Add(rewards, new
                    {
                        id = ++rewardId, missionTaskId = mission.TaskId(step.Index), goodsType = reward.GoodsType,
                        goodsId = EconomyMissions.GoodsThumbnailId(reward.GoodsType), amount = reward.Amount
                    });
            }
        }

        var terms = Without("MissionTerm", "id", [MissionTermId]);
        Add(terms, new
        {
            id = MissionTermId, startDatetime = Wire(Start), endDatetime = Wire(End), entryStartDatetime = Wire(Start),
            entryEndDatetime = Wire(End), availableTermDay = 0, receiptExpirationDatetime = Wire(ResultUntil), displayFlag = true
        });
        var conditions = Without("MissionCondition", "id", [MissionConditionId]);
        Add(conditions, new
        {
            id = MissionConditionId, battleRuleId = RuleId, battleRuleType = -1, battleEntryType = -1, roleType = -1,
            kickerId = 0, premiumId = 0, seasonPassId = 0, missionTargetGroupId = 0, tweetText = ""
        });

        foreach (var (name, rows) in new[] { ("Mission", missions), ("MissionTask", tasks), ("MissionReward", rewards),
                     ("MissionTerm", terms), ("MissionCondition", conditions) })
            tables[name] = rows.ToJsonString(Json);
    }

    private IEnumerable<(string Key, string Text)> Texts()
    {
        yield return ("common.battleRuleFestival", Name);
        yield return ("common.battleRuleFestivalMatch", Name);
        // The mission window's Festival tab is a logo; the client writes this label over it. Blank in every language.
        yield return ("missionListType.festival", "");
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

    /// <summary>Records a battle, dropping the oldest ones past <paramref name="max"/>.</summary>
    public void Remember(string battleEntryId, int earned, int max)
    {
        // A new dictionary instead of Remove: a freed slot is reused, which would lose the insertion order.
        if (Battles.Count >= max) Battles = Battles.Skip(Battles.Count - max + 1).ToDictionary();
        Battles[battleEntryId] = earned;
    }

    public bool ResultShown { get; set; }
    /// <summary>Whether this event's prize has been added to SessionState.FestivalPrizes (or there is none to add).</summary>
    public bool PrizeDecided { get; set; }
}

/// <summary>A capsule of featured discs won in one event.</summary>
public sealed record FestivalPrize(string EventId, int Discs);

/// <summary>What one team has: its players and their points together.</summary>
public sealed record FestivalTeamTotal(int TeamId, int Players, long Points);
