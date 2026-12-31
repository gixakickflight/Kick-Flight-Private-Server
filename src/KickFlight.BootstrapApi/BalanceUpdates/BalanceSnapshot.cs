using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace KickFlight.BootstrapApi.BalanceUpdates;

/// <summary>
/// Balance values of one disc or kicker. <see cref="Fields"/> holds the main columns; <see cref="Effects"/> holds
/// the sub-table rows, keyed by effect (for example <c>condition:{type}:{trigger}</c> on a disc, or
/// <c>attack:{attackCount}</c> on a kicker; a second row of the same effect gets a <c>#2</c> suffix).
/// </summary>
public sealed record EntityStats(
    SortedDictionary<string, double> Fields,
    SortedDictionary<string, SortedDictionary<string, double>> Effects);

/// <summary>Balance values of every disc and kicker at one moment.</summary>
public sealed record BalanceSnapshot(
    int SchemaVersion,
    string Hash,
    DateTimeOffset TakenAt,
    SortedDictionary<int, EntityStats> Discs,
    SortedDictionary<int, EntityStats> Kickers)
{
    /// <summary>Empty for a snapshot taken before kickers were recorded.</summary>
    public SortedDictionary<int, EntityStats> Kickers { get; init; } = Kickers ?? [];

    /// <summary>
    /// Raise this when a field or effect is added to the extractor, so that comparing with an older snapshot does
    /// not report the addition as a balance change.
    /// </summary>
    public const int CurrentSchemaVersion = 2;

    public static BalanceSnapshot Create(
        SortedDictionary<int, EntityStats> discs, DateTimeOffset takenAt, int schemaVersion = CurrentSchemaVersion,
        SortedDictionary<int, EntityStats>? kickers = null) =>
        new(schemaVersion, ComputeHash(schemaVersion, discs, kickers), takenAt, discs, kickers ?? []);

    /// <summary>SHA-256 of a canonical text form: independent of <see cref="TakenAt"/> and of any row order.</summary>
    public static string ComputeHash(
        int schemaVersion, IReadOnlyDictionary<int, EntityStats> discs,
        IReadOnlyDictionary<int, EntityStats>? kickers = null)
    {
        var text = new StringBuilder().Append(CultureInfo.InvariantCulture, $"schema={schemaVersion}\n");
        AppendEntities(text, "disc", discs);
        if (kickers is not null) AppendEntities(text, "kicker", kickers);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString()))).ToLowerInvariant();
    }

    private static void AppendEntities(StringBuilder text, string kind, IReadOnlyDictionary<int, EntityStats> entities)
    {
        foreach (var (id, entity) in entities.OrderBy(pair => pair.Key))
        {
            text.Append(CultureInfo.InvariantCulture, $"{kind}={id}\n");
            AppendValues(text, "", entity.Fields);
            foreach (var (effect, values) in entity.Effects.OrderBy(pair => pair.Key, StringComparer.Ordinal))
            {
                text.Append(CultureInfo.InvariantCulture, $"effect={effect}\n");
                AppendValues(text, effect + ".", values);
            }
        }
    }

    private static void AppendValues(StringBuilder text, string prefix, IReadOnlyDictionary<string, double> values)
    {
        foreach (var (name, value) in values.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            text.Append(prefix).Append(name).Append('=')
                .Append(value.ToString("R", CultureInfo.InvariantCulture)).Append('\n');
        }
    }
}
