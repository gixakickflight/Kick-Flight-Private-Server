using System.Text.Json;

namespace KickFlight.BootstrapApi.BalanceUpdates;

public sealed record ReferenceLevel(double Hp, double Atk, double CoolTime);

/// <summary>One disc of the reference data. <see cref="Coefficient"/> is the per-hit damage multiplier, when known.</summary>
public sealed record ReferenceDisc(
    int Id, string Name, string NameJa, ReferenceLevel Lv1, ReferenceLevel Lv10, double? Coefficient);

/// <summary>The reference disc data embedded in the API (a compact copy of <c>docs/disc_cards.json</c>).</summary>
public sealed record DiscReference(DateTimeOffset TakenAt, IReadOnlyList<ReferenceDisc> Discs)
{
    private const string ResourceName = "BalanceUpdates.reference-discs.json";

    public static DiscReference Load()
    {
        using var stream = typeof(DiscReference).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"Missing embedded resource {ResourceName}");
        return JsonSerializer.Deserialize<DiscReference>(stream, new JsonSerializerOptions(JsonSerializerDefaults.Web))
            ?? throw new InvalidOperationException($"Empty embedded resource {ResourceName}");
    }

    /// <summary>
    /// The baseline for the first post: the live snapshot with HP, attack, cooldown and the known damage
    /// multipliers replaced by the reference values. Every other value is the live one, so it yields no change.
    /// </summary>
    public BalanceSnapshot ComposeBaseline(BalanceSnapshot live)
    {
        var byId = Discs.ToDictionary(disc => disc.Id);
        var discs = new SortedDictionary<int, EntityStats>();
        foreach (var (id, stats) in live.Discs)
        {
            var fields = new SortedDictionary<string, double>(stats.Fields, StringComparer.Ordinal);
            if (byId.TryGetValue(id, out var reference))
            {
                Replace(fields, BalanceFields.HpMin, reference.Lv1.Hp);
                Replace(fields, BalanceFields.HpMax, reference.Lv10.Hp);
                Replace(fields, BalanceFields.AttackMin, reference.Lv1.Atk);
                Replace(fields, BalanceFields.AttackMax, reference.Lv10.Atk);
                Replace(fields, BalanceFields.DiscCooldownMin, reference.Lv1.CoolTime);
                Replace(fields, BalanceFields.DiscCooldownMax, reference.Lv10.CoolTime);
                Replace(fields, BalanceFields.SkillCooldown, reference.Lv10.CoolTime);
                if (reference.Coefficient is { } coefficient)
                {
                    Replace(fields, BalanceFields.DamageMin, coefficient);
                    Replace(fields, BalanceFields.DamageMax, coefficient);
                }
            }

            discs[id] = stats with { Fields = fields };
        }

        return BalanceSnapshot.Create(discs, TakenAt, live.SchemaVersion, live.Kickers);
    }

    // A field the live snapshot does not have cannot be compared, so it is not invented here.
    private static void Replace(SortedDictionary<string, double> fields, string field, double value)
    {
        if (fields.ContainsKey(field)) fields[field] = value;
    }
}
