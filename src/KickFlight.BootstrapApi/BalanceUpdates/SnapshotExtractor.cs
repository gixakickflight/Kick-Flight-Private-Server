using System.Text.Json;

namespace KickFlight.BootstrapApi.BalanceUpdates;

/// <summary>
/// Raw JSON of the masters a snapshot is built from, as stored in <c>config/</c> (or the override directory):
/// before the anti-tamper offsets that <see cref="DemoSessionApi"/> adds when serving.
/// </summary>
public sealed record BalanceMasters(
    string Disc,
    string Skill,
    string SkillCondition,
    string SkillHeal,
    string SkillBlowOff,
    string SkillPullIn,
    string SkillTrap)
{
    /// <summary>Reads the live masters, honouring overrides like the server does.</summary>
    public static BalanceMasters Load(MasterOverrides overrides, string contentRoot) =>
        From(name => overrides.Read(contentRoot, $"config/masters_{name}.json", "[]"));

    /// <summary>Reads the checked-in masters, ignoring any override.</summary>
    public static BalanceMasters LoadShipped(string contentRoot) => From(name =>
    {
        var path = RepositoryPaths.Resolve($"config/masters_{name}.json", contentRoot);
        return File.Exists(path) ? File.ReadAllText(path) : "[]";
    });

    private static BalanceMasters From(Func<string, string> read) => new(
        read("disc"), read("skill"), read("skill_condition"), read("skill_heal"),
        read("skill_blow_off"), read("skill_pull_in"), read("skill_trap"));
}

/// <summary>Turns pre-offset master rows into a normalised <see cref="BalanceSnapshot"/>.</summary>
public static class SnapshotExtractor
{
    private sealed record EffectTable(string Name, string[] KeyColumns, string[] ValueColumns);

    public static BalanceSnapshot Extract(BalanceMasters masters, DateTimeOffset takenAt)
    {
        var skills = Rows(masters.Skill).ToDictionary(row => (int)row["id"]);
        var effects = new Dictionary<int, SortedDictionary<string, SortedDictionary<string, double>>>();

        AddEffects(effects, masters.SkillCondition,
            new("condition", ["conditionType", "triggerType"], ["duration", "interval", "effectValue"]));
        AddEffects(effects, masters.SkillHeal, new("heal", ["skillHealType"], ["coefficient"]));
        AddEffects(effects, masters.SkillBlowOff,
            new("blowOff", [], ["distance", "speed", "rigorTime", "directionType"]));
        AddEffects(effects, masters.SkillPullIn, new("pullIn", [], ["distance", "speed"]));
        AddEffects(effects, masters.SkillTrap,
            new("trap", ["trapType"], ["duration", "radius", "effectValue", "interval"]));

        var discs = new SortedDictionary<int, DiscStats>();
        foreach (var disc in Rows(masters.Disc))
        {
            var fields = new SortedDictionary<string, double>(StringComparer.Ordinal);
            Copy(disc, "minHp", fields, BalanceFields.HpMin);
            Copy(disc, "maxHp", fields, BalanceFields.HpMax);
            Copy(disc, "minAttack", fields, BalanceFields.AttackMin);
            Copy(disc, "maxAttack", fields, BalanceFields.AttackMax);
            Copy(disc, "minCoolTime", fields, BalanceFields.DiscCooldownMin);
            Copy(disc, "maxCoolTime", fields, BalanceFields.DiscCooldownMax);

            var discEffects = new SortedDictionary<string, SortedDictionary<string, double>>(StringComparer.Ordinal);
            if (disc.TryGetValue("skillId", out var skillId))
            {
                if (skills.TryGetValue((int)skillId, out var skill))
                {
                    Copy(skill, "coolTime", fields, BalanceFields.SkillCooldown);
                    Copy(skill, "range", fields, BalanceFields.Range);
                    Copy(skill, "speed", fields, BalanceFields.Speed);
                    Damage(disc, "minCoefficient", skill, fields, BalanceFields.DamageMin);
                    Damage(disc, "maxCoefficient", skill, fields, BalanceFields.DamageMax);
                }

                if (effects.TryGetValue((int)skillId, out var found)) discEffects = found;
            }

            discs[(int)disc["id"]] = new DiscStats(fields, discEffects);
        }

        return BalanceSnapshot.Create(discs, takenAt);
    }

    // The client floors the disc factor (DiscParameterUtil.CalcCoefficient) before using the skill coefficient.
    private static void Damage(
        Dictionary<string, double> disc, string column, Dictionary<string, double> skill,
        SortedDictionary<string, double> fields, string field)
    {
        if (disc.TryGetValue(column, out var factor) && skill.TryGetValue("coefficient", out var coefficient))
        {
            // Rounded to drop binary noise from the multiplication.
            fields[field] = Math.Round(Math.Floor(factor) * coefficient, 6);
        }
    }

    private static void Copy(
        Dictionary<string, double> row, string column, SortedDictionary<string, double> fields, string field)
    {
        if (row.TryGetValue(column, out var value)) fields[field] = value;
    }

    private static void AddEffects(
        Dictionary<int, SortedDictionary<string, SortedDictionary<string, double>>> effects, string json,
        EffectTable table)
    {
        // Ordered by row id so that the #2, #3 suffixes do not depend on the order of the file.
        foreach (var row in Rows(json).OrderBy(row => row.GetValueOrDefault("id")))
        {
            if (!row.TryGetValue("skillId", out var skillId)) continue;
            if (!effects.TryGetValue((int)skillId, out var bySkill))
            {
                effects[(int)skillId] = bySkill =
                    new SortedDictionary<string, SortedDictionary<string, double>>(StringComparer.Ordinal);
            }

            var baseKey = string.Join(':',
                table.KeyColumns.Select(column => ((int)row.GetValueOrDefault(column)).ToString())
                    .Prepend(table.Name));
            var key = baseKey;
            for (var n = 2; bySkill.ContainsKey(key); n++) key = $"{baseKey}#{n}";

            var values = new SortedDictionary<string, double>(StringComparer.Ordinal);
            foreach (var column in table.ValueColumns) Copy(row, column, values, column);
            bySkill[key] = values;
        }
    }

    // Numeric columns only; names, paths and dates are not balance values.
    private static List<Dictionary<string, double>> Rows(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.EnumerateArray()
            .Select(row => row.EnumerateObject()
                .Where(property => property.Value.ValueKind == JsonValueKind.Number)
                .ToDictionary(property => property.Name, property => property.Value.GetDouble(), StringComparer.Ordinal))
            .ToList();
    }
}
