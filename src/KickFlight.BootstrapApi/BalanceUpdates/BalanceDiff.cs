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
                            Add(changes, id, $"{BalanceFields.EffectPrefix}{key}.{name}", oldValue, newValue);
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

    private static void Add(List<BalanceChange> changes, int discId, string field, double before, double after)
    {
        var oldText = Format(field, before);
        var newText = Format(field, after);
        if (oldText == newText) return;

        var higherIsBetter = field is BalanceFields.DamageMin or BalanceFields.DamageMax
            or BalanceFields.HpMin or BalanceFields.HpMax
            or BalanceFields.AttackMin or BalanceFields.AttackMax
            || IsHeal(field) || IsDuration(field);
        var direction = IsDiscCooldown(field) ? (after < before ? ChangeDirection.Buff : ChangeDirection.Nerf)
            : higherIsBetter ? (after > before ? ChangeDirection.Buff : ChangeDirection.Nerf)
            : ChangeDirection.Neutral;
        // Units of radius, distance, rigor time and effect values are not confirmed.
        var publicSafe = IsDiscCooldown(field) ? DiscCooldownIsPublicSafe : higherIsBetter;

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
