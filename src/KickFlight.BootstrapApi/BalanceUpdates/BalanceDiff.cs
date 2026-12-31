using System.Globalization;
using System.Text.Json.Serialization;

namespace KickFlight.BootstrapApi.BalanceUpdates;

[JsonConverter(typeof(JsonStringEnumConverter<ChangeDirection>))]
public enum ChangeDirection { Buff, Nerf, Neutral }

[JsonConverter(typeof(JsonStringEnumConverter<ChangeGroup>))]
public enum ChangeGroup { Buff, Nerf, Adjustment }

[JsonConverter(typeof(JsonStringEnumConverter<ChangeVisibility>))]
public enum ChangeVisibility
{
    /// <summary>Published with its before and after values.</summary>
    Numbers,

    /// <summary>Published as an "effect adjusted" line without numbers.</summary>
    Line,

    /// <summary>Never published.</summary>
    Operator,
}

/// <summary>
/// One changed value. <see cref="Field"/> is a <see cref="BalanceFields"/> name or column name,
/// <c>effect.{key}.{value}</c>, or <c>effect.{key}</c> (no before/after) when a whole effect was added or removed.
/// <see cref="Note"/> holds the exact values for staff, whatever <see cref="Visibility"/> says about publishing them.
/// </summary>
public sealed record BalanceChange(
    EntityKind Kind,
    int EntityId,
    string Field,
    double? Before,
    double? After,
    ChangeDirection Direction,
    ChangeVisibility Visibility,
    string Note);

/// <summary>A staff-only remark that is not a value change; the panel translates <see cref="Code"/>.</summary>
public sealed record BalanceNote(string Code, EntityKind Kind, int EntityId, string? Field = null);

public static class BalanceNoteCodes
{
    public const string EntityAdded = "entity_added";
    public const string EntityRemoved = "entity_removed";

    /// <summary>A value changed that the client may ignore.</summary>
    public const string MayNotAffectGame = "may_not_affect_game";

    /// <summary>A value that looks like a typo; staff should check it. Never blocks publication.</summary>
    public const string CheckValue = "check_value";
}

public static class BalanceDiff
{
    /// <summary>
    /// The disc card and battle cooldown of a player disc is <c>Disc.minCoolTime/maxCoolTime</c>, floored
    /// (<c>DiscParameterUtil.CalcCoolTime</c>, 2.11.0), so those numbers may be published.
    /// <c>Skill.coolTime</c> does not affect player discs: it is never published and does not decide a group.
    /// For a kicker skill, <c>Skill.coolTime</c> is the real cooldown.
    /// </summary>
    public const bool DiscCooldownIsPublicSafe = true;

    public static IReadOnlyList<BalanceChange> Compare(BalanceSnapshot before, BalanceSnapshot after)
    {
        var changes = new List<BalanceChange>();
        // An older schema may simply not have recorded an effect, so only same-schema snapshots can tell
        // that one was added or removed.
        var comparableSets = before.SchemaVersion == after.SchemaVersion;
        Compare(changes, EntityKind.Disc, before.Discs, after.Discs, comparableSets);
        Compare(changes, EntityKind.Kicker, before.Kickers, after.Kickers, comparableSets);
        return changes;
    }

    private static void Compare(
        List<BalanceChange> changes, EntityKind kind,
        SortedDictionary<int, EntityStats> before, SortedDictionary<int, EntityStats> after, bool comparableSets)
    {
        foreach (var (id, newStats) in after)
        {
            if (!before.TryGetValue(id, out var oldStats)) continue;

            foreach (var (field, newValue) in newStats.Fields)
            {
                if (oldStats.Fields.TryGetValue(field, out var oldValue))
                {
                    Add(changes, kind, id, field, oldValue, newValue, oldStats, newStats);
                }
            }

            foreach (var key in oldStats.Effects.Keys.Union(newStats.Effects.Keys)
                         .OrderBy(k => k, StringComparer.Ordinal))
            {
                var hadIt = oldStats.Effects.TryGetValue(key, out var oldValues);
                var hasIt = newStats.Effects.TryGetValue(key, out var newValues);
                if (hadIt && hasIt)
                {
                    foreach (var (name, newValue) in newValues!)
                    {
                        if (!oldValues!.TryGetValue(name, out var oldValue)) continue;
                        var direction = kind == EntityKind.Disc && name == "duration"
                            ? DurationDirection(key, oldValues, newValues)
                            : null;
                        Add(changes, kind, id, $"{BalanceFields.EffectPrefix}{key}.{name}", oldValue, newValue,
                            oldStats, newStats, direction);
                    }
                }
                else if (comparableSets)
                {
                    var values = string.Join(", ", (hasIt ? newValues! : oldValues!)
                        .Select(pair => string.Create(CultureInfo.InvariantCulture, $"{pair.Key}={pair.Value}")));
                    changes.Add(new BalanceChange(kind, id, BalanceFields.EffectPrefix + key, null, null,
                        ChangeDirection.Neutral, ChangeVisibility.Line,
                        $"effect {(hasIt ? "added" : "removed")} ({key}): {values}"));
                }
            }
        }
    }

    /// <summary>
    /// Entities present in only one of the two snapshots, changes the client may ignore, and suspicious values.
    /// </summary>
    public static IReadOnlyList<BalanceNote> Notes(BalanceSnapshot before, BalanceSnapshot after)
    {
        var notes = new List<BalanceNote>();

        void Membership(EntityKind kind, SortedDictionary<int, EntityStats> from, SortedDictionary<int, EntityStats> to)
        {
            // A snapshot that recorded no entity of a kind says nothing about which ones are new.
            if (from.Count == 0) return;
            notes.AddRange(to.Keys.Where(id => !from.ContainsKey(id))
                .Select(id => new BalanceNote(BalanceNoteCodes.EntityAdded, kind, id)));
            notes.AddRange(from.Keys.Where(id => !to.ContainsKey(id))
                .Select(id => new BalanceNote(BalanceNoteCodes.EntityRemoved, kind, id)));
        }

        Membership(EntityKind.Disc, before.Discs, after.Discs);
        Membership(EntityKind.Kicker, before.Kickers, after.Kickers);
        var changes = Compare(before, after);
        notes.AddRange(changes
            .Where(change => MayNotAffectGame(change, after))
            .Select(change => new BalanceNote(BalanceNoteCodes.MayNotAffectGame, change.Kind, change.EntityId))
            .Distinct());
        notes.AddRange(changes
            .Where(Suspicious)
            .Select(change => (change.Kind, change.EntityId, change.Field))
            .Concat(NowLongerWithLevel(before, after)
                .Select(id => (Kind: EntityKind.Disc, EntityId: id, Field: BalanceFields.DiscCooldownMax)))
            .Distinct()
            .Select(value => new BalanceNote(BalanceNoteCodes.CheckValue, value.Kind, value.EntityId, value.Field)));
        return notes;
    }

    // More than double or less than half of a published number, a stat gone to 0, or an instant disc skill.
    private static bool Suspicious(BalanceChange change)
    {
        if (change is not { Before: { } before, After: { } after }) return false;
        if (change.Visibility == ChangeVisibility.Numbers && (after > before * 2 || after < before / 2)) return true;
        if (change.Kind == EntityKind.Disc && change.Field == BalanceFields.SkillCooldown && after <= 1) return true;
        // Sub-table values and the columns that select a kind of thing are not stats.
        return after == 0 && !change.Field.StartsWith(BalanceFields.EffectPrefix, StringComparison.Ordinal) &&
               !Structural.Contains(change.Field) && !IsDiscStructural(change.Field);
    }

    /// <summary>Discs whose cooldown, as players see it, only now grows from level 1 to the max level.</summary>
    private static IEnumerable<int> NowLongerWithLevel(BalanceSnapshot before, BalanceSnapshot after)
    {
        static bool Longer(EntityStats stats) =>
            stats.Fields.TryGetValue(BalanceFields.DiscCooldownMin, out var min) &&
            stats.Fields.TryGetValue(BalanceFields.DiscCooldownMax, out var max) &&
            Math.Floor(min) < Math.Floor(max);

        return after.Discs
            .Where(pair => before.Discs.TryGetValue(pair.Key, out var old) && !Longer(old) && Longer(pair.Value))
            .Select(pair => pair.Key);
    }

    /// <summary>
    /// The section an entity belongs to, from its published changes: all better is a buff, all worse a nerf,
    /// anything else an adjustment.
    /// </summary>
    public static ChangeGroup GroupOf(IEnumerable<BalanceChange> entityChanges)
    {
        var directions = entityChanges.Where(c => c.Visibility != ChangeVisibility.Operator)
            .Select(c => c.Direction).Distinct().ToList();
        return directions switch
        {
            [ChangeDirection.Buff] => ChangeGroup.Buff,
            [ChangeDirection.Nerf] => ChangeGroup.Nerf,
            _ => ChangeGroup.Adjustment,
        };
    }

    /// <summary>A value as players see it; values that format the same are not a change.</summary>
    public static string Format(EntityKind kind, string field, double value) =>
        kind == EntityKind.Disc ? FormatDisc(field, value) : FormatKicker(field, value);

    private static string FormatDisc(string field, double value)
    {
        var number = value.ToString("0.##", CultureInfo.InvariantCulture);
        return field switch
        {
            BalanceFields.HpMin or BalanceFields.HpMax or BalanceFields.AttackMin or BalanceFields.AttackMax =>
                value.ToString("0", CultureInfo.InvariantCulture),
            BalanceFields.DamageMin or BalanceFields.DamageMax => "x" + number,
            _ when IsHeal(field) => "x" + number,
            // The client floors the interpolated cooldown to whole seconds.
            _ when IsDiscCooldown(field) => Math.Floor(value).ToString("0", CultureInfo.InvariantCulture) + "s",
            _ when IsDuration(field) || field == BalanceFields.SkillCooldown => number + "s",
            _ => number,
        };
    }

    private static string FormatKicker(string field, double value)
    {
        // Special charge per unit moved is small (0.1351), so two decimals would hide real edits.
        var number = value.ToString("0.####", CultureInfo.InvariantCulture);
        if (field == BalanceFields.KickerSkillPower || IsAttackCoefficient(field))
        {
            return "x" + value.ToString("0.0###", CultureInfo.InvariantCulture);
        }

        return field is BalanceFields.KickerSkillCooldown or BalanceFields.SpecialDuration ? number + "s" : number;
    }

    // A duration only has a direction when who gets the effect and whether it helps them are both known
    // (docs/COMBAT_MASTERS_FILL_IN.md, ConditionTriggerType, ConditionType and TrapType). Anything else is neutral.

    /// <summary>Poison, paralysis, stun, silent, restrained, prison, damage over time.</summary>
    private static readonly HashSet<int> HarmfulConditions = [5, 6, 8, 9, 14, 16, 17];

    private const int Regeneration = 11;

    /// <summary>Attack, speed, attack speed and boost recovery multipliers: above 1 helps.</summary>
    private static readonly HashSet<int> Multipliers = [1, 2, 28, 31];

    /// <summary>Incoming damage multiplier: below 1 helps.</summary>
    private const int DamageRate = 4;

    private static ChangeDirection? DurationDirection(
        string key, IReadOnlyDictionary<string, double> oldValues, IReadOnlyDictionary<string, double> newValues)
    {
        var parts = key.Split('#')[0].Split(':');
        var longerIsBuff = parts is ["condition", var type, var trigger]
            ? LongerConditionIsBuff(
                int.Parse(type, CultureInfo.InvariantCulture), int.Parse(trigger, CultureInfo.InvariantCulture),
                oldValues, newValues)
            : null;
        if (longerIsBuff is null) return null;
        return newValues["duration"] > oldValues["duration"] == longerIsBuff
            ? ChangeDirection.Buff
            : ChangeDirection.Nerf;
    }

    private static bool? LongerConditionIsBuff(
        int type, int trigger,
        IReadOnlyDictionary<string, double> oldValues, IReadOnlyDictionary<string, double> newValues)
    {
        var helps = Helps(type, oldValues);
        if (helps is null || helps != Helps(type, newValues)) return null;
        return trigger switch
        {
            // On the caster or the own team (execute, own-team trap).
            3 or 6 => helps,
            // On the enemy (hit, enemy-team trap). A status that helps the enemy is not a confirmed case.
            1 or 5 => helps == false ? true : null,
            _ => null,
        };
    }

    private static bool? Helps(int type, IReadOnlyDictionary<string, double> values)
    {
        if (HarmfulConditions.Contains(type)) return false;
        if (type == Regeneration) return true;
        if (!values.TryGetValue("effectValue", out var value) || value == 1) return null;
        if (Multipliers.Contains(type)) return value > 1;
        return type == DamageRate ? value < 1 : null;
    }

    private static void Add(
        List<BalanceChange> changes, EntityKind kind, int id, string field, double before, double after,
        EntityStats oldStats, EntityStats newStats, ChangeDirection? durationDirection = null)
    {
        var oldText = Format(kind, field, before);
        var newText = Format(kind, field, after);
        if (oldText == newText) return;

        var (direction, visibility) = kind == EntityKind.Disc
            ? ClassifyDisc(field, before, after, durationDirection)
            : ClassifyKicker(field, before, after);
        // A fixed damage replaces "attack x coefficient", so the coefficient does nothing while one is set.
        if (kind == EntityKind.Kicker && IsOverridden(field, oldStats, newStats))
        {
            (direction, visibility) = (ChangeDirection.Neutral, ChangeVisibility.Operator);
        }

        changes.Add(new BalanceChange(
            kind, id, field, before, after, direction, visibility, $"{field}: {oldText} -> {newText}"));
    }

    private static (ChangeDirection, ChangeVisibility) ClassifyDisc(
        string field, double before, double after, ChangeDirection? durationDirection)
    {
        if (field == BalanceFields.SkillCooldown || IsDiscStructural(field) || IsDiscTrapShape(field))
        {
            return (ChangeDirection.Neutral, ChangeVisibility.Operator);
        }

        if (IsDiscCooldown(field))
        {
            return (Better(after < before),
                DiscCooldownIsPublicSafe ? ChangeVisibility.Numbers : ChangeVisibility.Line);
        }

        var higherIsBetter = field is BalanceFields.DamageMin or BalanceFields.DamageMax
            or BalanceFields.HpMin or BalanceFields.HpMax
            or BalanceFields.AttackMin or BalanceFields.AttackMax
            || IsHeal(field);
        if (higherIsBetter) return (Better(after > before), ChangeVisibility.Numbers);

        // Durations are seconds even when their direction is unknown. Units of radius, distance, rigor time and
        // effect values are not confirmed.
        return (durationDirection ?? ChangeDirection.Neutral,
            IsDuration(field) ? ChangeVisibility.Numbers : ChangeVisibility.Line);
    }

    /// <summary>Columns that select what a kicker or its skill is, not how strong it is.</summary>
    private static readonly HashSet<string> Structural = new(StringComparer.Ordinal)
    {
        "roleType", "weaponType", "skillId", "skill.skillType", "skill.skillActionType", "skill.skillCategoryType",
        "skill.targetAreaType", "skill.summonId", "skill.attributeType",
    };

    // Only confirmed meanings get a direction and numbers; everything else is a line without them.
    private static (ChangeDirection, ChangeVisibility) ClassifyKicker(string field, double before, double after)
    {
        if (Structural.Contains(field)) return (ChangeDirection.Neutral, ChangeVisibility.Operator);
        if (field == BalanceFields.KickerSkillCooldown) return (Better(after < before), ChangeVisibility.Numbers);
        // 0 means "attack x coefficient", so switching to or from a fixed damage cannot be compared.
        if (IsFixedDamage(field))
        {
            return before >= 1 && after >= 1
                ? (Better(after > before), ChangeVisibility.Numbers)
                : (ChangeDirection.Neutral, ChangeVisibility.Line);
        }

        var higherIsBetter = field is BalanceFields.MoveSpeed or BalanceFields.MoveCharge or BalanceFields.HitCharge
            or BalanceFields.KickerSkillPower or BalanceFields.SpecialDuration
            || IsAttackCoefficient(field);
        return higherIsBetter
            ? (Better(after > before), ChangeVisibility.Numbers)
            : (ChangeDirection.Neutral, ChangeVisibility.Line);
    }

    private static bool IsOverridden(string field, EntityStats oldStats, EntityStats newStats)
    {
        var hit = field == BalanceFields.KickerSkillPower ? "skillHit"
            : IsAttackCoefficient(field)
                ? "attackHit:" + field[(BalanceFields.EffectPrefix + "attack:").Length..^".coefficient".Length]
                : null;
        return hit is not null && Fixed(oldStats) && Fixed(newStats);

        bool Fixed(EntityStats stats) =>
            stats.Effects.TryGetValue(hit, out var values) && values.GetValueOrDefault("fixedDamage") >= 1;
    }

    private static bool MayNotAffectGame(BalanceChange change, BalanceSnapshot after) => change.Kind switch
    {
        EntityKind.Disc => IsDiscTrapShape(change.Field),
        _ => change.Visibility == ChangeVisibility.Operator &&
             (change.Field == BalanceFields.KickerSkillPower || IsAttackCoefficient(change.Field)),
    };

    private static ChangeDirection Better(bool better) => better ? ChangeDirection.Buff : ChangeDirection.Nerf;

    private static bool IsDiscStructural(string field) =>
        field is BalanceFields.TargetArea or BalanceFields.Attribute;

    // The client may rebuild a trap's duration and radius from the clips in the APK.
    private static bool IsDiscTrapShape(string field) =>
        field.StartsWith(BalanceFields.EffectPrefix + "trap:", StringComparison.Ordinal) &&
        (field.EndsWith(".duration", StringComparison.Ordinal) || field.EndsWith(".radius", StringComparison.Ordinal));

    private static bool IsAttackCoefficient(string field) =>
        field.StartsWith(BalanceFields.EffectPrefix + "attack:", StringComparison.Ordinal) &&
        field.EndsWith(".coefficient", StringComparison.Ordinal);

    private static bool IsFixedDamage(string field) => field.EndsWith(".fixedDamage", StringComparison.Ordinal);

    private static bool IsDiscCooldown(string field) =>
        field is BalanceFields.DiscCooldownMin or BalanceFields.DiscCooldownMax;

    private static bool IsHeal(string field) =>
        field.StartsWith(BalanceFields.EffectPrefix + "heal:", StringComparison.Ordinal) &&
        field.EndsWith(".coefficient", StringComparison.Ordinal);

    private static bool IsDuration(string field) =>
        field.StartsWith(BalanceFields.EffectPrefix, StringComparison.Ordinal) &&
        field.EndsWith(".duration", StringComparison.Ordinal);
}
