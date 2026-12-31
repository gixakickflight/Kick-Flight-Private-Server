using System.Globalization;
using System.Text.Json.Serialization;

namespace KickFlight.BootstrapApi.BalanceUpdates;

[JsonConverter(typeof(JsonStringEnumConverter<ChangeDirection>))]
public enum ChangeDirection { Buff, Nerf, Neutral }

[JsonConverter(typeof(JsonStringEnumConverter<ChangeGroup>))]
public enum ChangeGroup { Buff, Nerf, Adjustment }

/// <summary>
/// One changed value. <see cref="Field"/> is a <see cref="BalanceFields"/> name, <c>effect.{key}.{value}</c>, or
/// <c>effect.{key}</c> (no before/after) when a whole effect was added or removed. When
/// <see cref="PublicSafe"/> is false the numbers must not be published; <see cref="Note"/> holds them for staff.
/// </summary>
public sealed record BalanceChange(
    int DiscId,
    string Field,
    double? Before,
    double? After,
    ChangeDirection Direction,
    bool PublicSafe,
    string Note);

/// <summary>A staff-only remark that is not a value change; the panel translates <see cref="Code"/>.</summary>
public sealed record BalanceNote(string Code, int DiscId);

public static class BalanceNoteCodes
{
    public const string DiscAdded = "disc_added";
    public const string DiscRemoved = "disc_removed";
}

public static class BalanceDiff
{
    /// <summary>
    /// The disc card and battle cooldown of a player disc is <c>Disc.minCoolTime/maxCoolTime</c>, floored
    /// (<c>DiscParameterUtil.CalcCoolTime</c>, 2.11.0), so those numbers may be published.
    /// <c>Skill.coolTime</c> does not affect player discs: it is never published and does not decide a group.
    /// </summary>
    public const bool DiscCooldownIsPublicSafe = true;

    public static IReadOnlyList<BalanceChange> Compare(BalanceSnapshot before, BalanceSnapshot after)
    {
        var changes = new List<BalanceChange>();
        foreach (var (id, newDisc) in after.Discs)
        {
            if (!before.Discs.TryGetValue(id, out var oldDisc)) continue;

            foreach (var (field, newValue) in newDisc.Fields)
            {
                if (oldDisc.Fields.TryGetValue(field, out var oldValue)) Add(changes, id, field, oldValue, newValue);
            }

            // An older schema may simply not have recorded an effect, so only same-schema snapshots can tell
            // that one was added or removed.
            var comparableSets = before.SchemaVersion == after.SchemaVersion;
            foreach (var key in oldDisc.Effects.Keys.Union(newDisc.Effects.Keys)
                         .OrderBy(k => k, StringComparer.Ordinal))
            {
                var hadIt = oldDisc.Effects.TryGetValue(key, out var oldValues);
                var hasIt = newDisc.Effects.TryGetValue(key, out var newValues);
                if (hadIt && hasIt)
                {
                    foreach (var (name, newValue) in newValues!)
                    {
                        if (oldValues!.TryGetValue(name, out var oldValue))
                        {
                            var direction = name == "duration" ? DurationDirection(key, oldValues, newValues) : null;
                            Add(changes, id, $"{BalanceFields.EffectPrefix}{key}.{name}", oldValue, newValue, direction);
                        }
                    }
                }
                else if (comparableSets)
                {
                    var values = string.Join(", ", (hasIt ? newValues! : oldValues!)
                        .Select(pair => string.Create(CultureInfo.InvariantCulture, $"{pair.Key}={pair.Value}")));
                    changes.Add(new BalanceChange(id, BalanceFields.EffectPrefix + key, null, null,
                        ChangeDirection.Neutral, false, $"effect {(hasIt ? "added" : "removed")}: {values}"));
                }
            }
        }

        return changes;
    }

    /// <summary>Discs present in only one of the two snapshots.</summary>
    public static IReadOnlyList<BalanceNote> DiscNotes(BalanceSnapshot before, BalanceSnapshot after) =>
    [
        .. after.Discs.Keys.Where(id => !before.Discs.ContainsKey(id))
            .Select(id => new BalanceNote(BalanceNoteCodes.DiscAdded, id)),
        .. before.Discs.Keys.Where(id => !after.Discs.ContainsKey(id))
            .Select(id => new BalanceNote(BalanceNoteCodes.DiscRemoved, id)),
    ];

    /// <summary>The section a disc belongs to: all better is a buff, all worse a nerf, anything else an adjustment.</summary>
    public static ChangeGroup GroupOf(IEnumerable<BalanceChange> discChanges)
    {
        var directions = discChanges.Where(c => c.Field != BalanceFields.SkillCooldown)
            .Select(c => c.Direction).Distinct().ToList();
        return directions switch
        {
            [ChangeDirection.Buff] => ChangeGroup.Buff,
            [ChangeDirection.Nerf] => ChangeGroup.Nerf,
            _ => ChangeGroup.Adjustment,
        };
    }

    /// <summary>A value as players see it; values that format the same are not a change.</summary>
    public static string Format(string field, double value)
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

    // A duration only has a direction when who gets the effect and whether it helps them are both known
    // (docs/COMBAT_MASTERS_FILL_IN.md, ConditionTriggerType, ConditionType and TrapType). Anything else is neutral.

    /// <summary>Slow, silent, turret, decoy, inhale, smog, condition. For a bomb the duration is a fuse.</summary>
    private static readonly HashSet<int> LastingTraps = [1, 2, 3, 4, 5, 6, 8];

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
        var longerIsBuff = parts switch
        {
            ["trap", var trap] when LastingTraps.Contains(int.Parse(trap, CultureInfo.InvariantCulture)) => true,
            ["condition", var type, var trigger] => LongerConditionIsBuff(
                int.Parse(type, CultureInfo.InvariantCulture), int.Parse(trigger, CultureInfo.InvariantCulture),
                oldValues, newValues),
            _ => (bool?)null,
        };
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
        List<BalanceChange> changes, int discId, string field, double before, double after,
        ChangeDirection? durationDirection = null)
    {
        var oldText = Format(field, before);
        var newText = Format(field, after);
        if (oldText == newText) return;

        var higherIsBetter = field is BalanceFields.DamageMin or BalanceFields.DamageMax
            or BalanceFields.HpMin or BalanceFields.HpMax
            or BalanceFields.AttackMin or BalanceFields.AttackMax
            || IsHeal(field);
        var direction = IsDiscCooldown(field) ? (after < before ? ChangeDirection.Buff : ChangeDirection.Nerf)
            : higherIsBetter ? (after > before ? ChangeDirection.Buff : ChangeDirection.Nerf)
            : durationDirection ?? ChangeDirection.Neutral;
        // Durations are seconds even when their direction is unknown. Units of radius, distance, rigor time and effect values are not confirmed.
        var publicSafe = IsDiscCooldown(field) ? DiscCooldownIsPublicSafe : higherIsBetter || IsDuration(field);

        changes.Add(new BalanceChange(
            discId, field, before, after, direction, publicSafe, $"{field}: {oldText} -> {newText}"));
    }

    private static bool IsDiscCooldown(string field) =>
        field is BalanceFields.DiscCooldownMin or BalanceFields.DiscCooldownMax;

    private static bool IsHeal(string field) =>
        field.StartsWith(BalanceFields.EffectPrefix + "heal:", StringComparison.Ordinal) &&
        field.EndsWith(".coefficient", StringComparison.Ordinal);

    private static bool IsDuration(string field) =>
        field.StartsWith(BalanceFields.EffectPrefix, StringComparison.Ordinal) &&
        field.EndsWith(".duration", StringComparison.Ordinal);
}
