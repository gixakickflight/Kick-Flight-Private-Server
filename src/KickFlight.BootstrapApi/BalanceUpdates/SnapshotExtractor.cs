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
    // Kickers only.
    public string SkillHit { get; init; } = "[]";
    public string SkillCollision { get; init; } = "[]";
    public string KickerParameter { get; init; } = "[]";
    public string KickerAbility { get; init; } = "[]";
    public string KickerAbilityCondition { get; init; } = "[]";
    public string SpecialSkill { get; init; } = "[]";
    public string SpecialCondition { get; init; } = "[]";
    public string SpecialHit { get; init; } = "[]";
    public string SpecialCollision { get; init; } = "[]";
    public string SpecialTrap { get; init; } = "[]";
    public string SpecialBlowOff { get; init; } = "[]";
    public string SpecialBullet { get; init; } = "[]";
    public string WeaponAttack { get; init; } = "[]";
    public string WeaponHit { get; init; } = "[]";
    public string WeaponCollision { get; init; } = "[]";
    public string WeaponBullet { get; init; } = "[]";
    public string WeaponCondition { get; init; } = "[]";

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
        read("skill_blow_off"), read("skill_pull_in"), read("skill_trap"))
    {
        SkillHit = read("skill_hit"),
        SkillCollision = read("skill_collision"),
        KickerParameter = read("kicker_parameter"),
        KickerAbility = read("kicker_ability"),
        KickerAbilityCondition = read("kicker_ability_condition"),
        SpecialSkill = read("special_skill"),
        SpecialCondition = read("special_skill_condition"),
        SpecialHit = read("special_skill_hit"),
        SpecialCollision = read("special_skill_collision"),
        SpecialTrap = read("special_skill_trap"),
        SpecialBlowOff = read("special_skill_blow_off"),
        SpecialBullet = read("special_skill_bullet"),
        WeaponAttack = read("weapon_attack"),
        WeaponHit = read("weapon_attack_hit"),
        WeaponCollision = read("weapon_attack_collision"),
        WeaponBullet = read("weapon_attack_bullet"),
        WeaponCondition = read("weapon_attack_condition"),
    };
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

        var discs = new SortedDictionary<int, EntityStats>();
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
                    Copy(skill, "targetAreaType", fields, BalanceFields.TargetArea);
                    Copy(skill, "attributeType", fields, BalanceFields.Attribute);
                    Damage(disc, "minCoefficient", skill, fields, BalanceFields.DamageMin);
                    Damage(disc, "maxCoefficient", skill, fields, BalanceFields.DamageMax);
                }

                if (effects.TryGetValue((int)skillId, out var found)) discEffects = found;
            }

            discs[(int)disc["id"]] = new EntityStats(fields, discEffects);
        }

        return BalanceSnapshot.Create(discs, takenAt, kickers: Kickers(masters, skills));
    }

    private static readonly string[] ParameterColumns =
    [
        "maxHp", "attack", "defense", "speed", "moveSpeedCoefficient", "moveTurningSpeedCoefficient",
        "moveDashSpeedCoefficient", "groundMoveSpeedCoefficient", "groundMoveTurningSpeedCoefficient", "acceleration",
        "attackTargetSearchDistance", "attackTargetSearchAngle", "dashAttackRange", "dashAttackSpeedWeight",
        "dashAttackTime", "dashAttackFollowThroughTime", "footHeight", "height", "recoveryBoostPoint",
        "recoveryBoostPointGround", "addMoveSpecialSkillPoint", "addWeaponAttackSpecialSkillPoint", "hpCorrection",
        "attackCorrection", "roleType", "weaponType", "skillId",
    ];

    private static readonly string[] KickerSkillColumns =
    [
        "coolTime", "coefficient", "range", "speed", "skillType", "skillActionType", "skillCategoryType",
        "targetAreaType", "summonId", "attributeType",
    ];

    private static readonly string[] SpecialColumns = ["duration", "coefficient", "range", "finishTime"];
    private static readonly string[] ConditionKey = ["conditionType", "triggerType"];
    private static readonly string[] ConditionValues = ["duration", "interval", "effectValue", "limitCount"];
    private static readonly string[] TrapValues = ["duration", "radius", "effectValue", "interval"];
    private static readonly string[] BlowOffValues = ["distance", "speed", "rigorTime", "directionType"];
    private static readonly string[] HitValues = ["fixedDamage", "knockBackFlag"];

    private static readonly string[] CollisionValues =
    [
        "collisionType", "collisionHitType", "hitLayer", "radius", "length", "scaleX", "scaleY", "scaleZ",
        "moveRadius", "originCenterFlag",
    ];

    private static readonly string[] BulletValues =
        ["distance", "speed", "homingAngle", "endType", "actionType", "removeOnOwnerDeadFlag"];

    // Sound, visual and attachment columns are not balance values and are not recorded.
    private static SortedDictionary<int, EntityStats> Kickers(
        BalanceMasters masters, IReadOnlyDictionary<int, Dictionary<string, double>> skills)
    {
        var kickers = new SortedDictionary<int, EntityStats>();
        var specials = Rows(masters.SpecialSkill);
        foreach (var parameter in Rows(masters.KickerParameter))
        {
            var id = (int)parameter["kickerId"];
            var fields = new SortedDictionary<string, double>(StringComparer.Ordinal);
            foreach (var column in ParameterColumns) Copy(parameter, column, fields, column);

            var effects = new Dictionary<int, SortedDictionary<string, SortedDictionary<string, double>>>();
            if (parameter.TryGetValue("skillId", out var skillId))
            {
                if (skills.TryGetValue((int)skillId, out var skill))
                {
                    foreach (var column in KickerSkillColumns)
                    {
                        Copy(skill, column, fields, BalanceFields.KickerSkillPrefix + column);
                    }
                }

                void SkillEffects(string json, string name, string[] key, string[] values) =>
                    AddEffects(effects, Joined(json, "skillId", (int)skillId, id), new(name, key, values), "kickerId");

                SkillEffects(masters.SkillCondition, "skillCondition", ConditionKey, ConditionValues);
                SkillEffects(masters.SkillHeal, "skillHeal", ["skillHealType"], ["coefficient"]);
                SkillEffects(masters.SkillBlowOff, "skillBlowOff", [], BlowOffValues);
                SkillEffects(masters.SkillPullIn, "skillPullIn", [], ["distance", "speed"]);
                SkillEffects(masters.SkillTrap, "skillTrap", ["trapType"], TrapValues);
                SkillEffects(masters.SkillHit, "skillHit", [], HitValues);
                SkillEffects(masters.SkillCollision, "skillCollision", [], CollisionValues);
            }

            foreach (var special in specials.Where(row => (int)row.GetValueOrDefault("kickerId") == id))
            {
                foreach (var column in SpecialColumns)
                {
                    Copy(special, column, fields, BalanceFields.SpecialPrefix + column);
                }

                var specialId = (int)special["id"];
                void SpecialEffects(string json, string name, string[] key, string[] values) => AddEffects(
                    effects, Joined(json, "specialSkillId", specialId, id), new(name, key, values), "kickerId");

                SpecialEffects(masters.SpecialCondition, "specialCondition", ConditionKey, ConditionValues);
                SpecialEffects(masters.SpecialHit, "specialHit", [], HitValues);
                SpecialEffects(masters.SpecialCollision, "specialCollision", [], CollisionValues);
                SpecialEffects(masters.SpecialTrap, "specialTrap", ["trapType"], TrapValues);
                SpecialEffects(masters.SpecialBlowOff, "specialBlowOff", [], BlowOffValues);
                SpecialEffects(masters.SpecialBullet, "specialBullet", [], BulletValues);
            }

            void WeaponEffects(string json, string name, string[] values) => AddEffects(
                effects, Joined(json, "kickerId", id, id), new(name, ["attackCount"], values), "kickerId");

            WeaponEffects(masters.WeaponAttack, "attack", ["coefficient"]);
            WeaponEffects(masters.WeaponHit, "attackHit", HitValues);
            WeaponEffects(masters.WeaponCollision, "attackCollision", CollisionValues);
            WeaponEffects(masters.WeaponBullet, "attackBullet", BulletValues);
            WeaponEffects(masters.WeaponCondition, "attackCondition",
                ["conditionType", "duration", "interval", "effectValue", "triggerType"]);

            var abilities = Rows(masters.KickerAbility)
                .Where(row => (int)row.GetValueOrDefault("kickerId") == id).ToList();
            AddEffects(effects, abilities, new("passive", ["triggerType"], ["time", "value", "overlapCount"]),
                "kickerId");
            var abilityIds = abilities.Select(row => (int)row["id"]).ToHashSet();
            var conditions = Rows(masters.KickerAbilityCondition)
                .Where(row => abilityIds.Contains((int)row.GetValueOrDefault("kickerAbilityId"))).ToList();
            foreach (var row in conditions) row["kickerId"] = id;
            AddEffects(effects, conditions, new("passiveCondition", ConditionKey, ConditionValues), "kickerId");

            kickers[id] = new EntityStats(fields,
                effects.GetValueOrDefault(id) ?? new(StringComparer.Ordinal));
        }

        return kickers;
    }

    /// <summary>The rows of a sub-table that belong to one owner, tagged with the kicker they belong to.</summary>
    private static List<Dictionary<string, double>> Joined(string json, string column, int owner, int kickerId)
    {
        var rows = Rows(json).Where(row => row.TryGetValue(column, out var value) && (int)value == owner).ToList();
        foreach (var row in rows) row["kickerId"] = kickerId;
        return rows;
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
        EffectTable table) => AddEffects(effects, Rows(json), table, "skillId");

    private static void AddEffects(
        Dictionary<int, SortedDictionary<string, SortedDictionary<string, double>>> effects,
        IEnumerable<Dictionary<string, double>> rows, EffectTable table, string ownerColumn)
    {
        // Ordered by row id so that the #2, #3 suffixes do not depend on the order of the file.
        foreach (var row in rows.OrderBy(row => row.GetValueOrDefault("id")))
        {
            if (!row.TryGetValue(ownerColumn, out var owner)) continue;
            if (!effects.TryGetValue((int)owner, out var bySkill))
            {
                effects[(int)owner] = bySkill =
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

    // Numeric and boolean columns only; names, paths and dates are not balance values.
    private static List<Dictionary<string, double>> Rows(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.EnumerateArray()
            .Select(row => row.EnumerateObject()
                .Where(property => property.Value.ValueKind
                    is JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False)
                .ToDictionary(property => property.Name, property => property.Value.ValueKind switch
                {
                    JsonValueKind.True => 1,
                    JsonValueKind.False => 0,
                    _ => property.Value.GetDouble(),
                }, StringComparer.Ordinal))
            .ToList();
    }
}
