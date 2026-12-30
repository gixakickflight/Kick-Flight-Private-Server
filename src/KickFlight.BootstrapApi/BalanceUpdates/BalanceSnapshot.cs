using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace KickFlight.BootstrapApi.BalanceUpdates;

/// <summary>
/// Balance values of one disc. <see cref="Fields"/> holds the disc and skill columns; <see cref="Effects"/> holds
/// the sub-table rows, keyed by effect (<c>condition:{type}:{trigger}</c>, <c>heal:{type}</c>, <c>blowOff</c>,
/// <c>pullIn</c>, <c>trap:{type}</c>; a second row of the same effect gets a <c>#2</c> suffix).
/// </summary>
public sealed record DiscStats(
    SortedDictionary<string, double> Fields,
    SortedDictionary<string, SortedDictionary<string, double>> Effects);

/// <summary>Balance values of every disc at one moment.</summary>
public sealed record BalanceSnapshot(
    int SchemaVersion,
    string Hash,
    DateTimeOffset TakenAt,
    SortedDictionary<int, DiscStats> Discs)
{
    /// <summary>
    /// Raise this when a field or effect is added to the extractor, so that comparing with an older snapshot does
    /// not report the addition as a balance change.
    /// </summary>
    public const int CurrentSchemaVersion = 1;

    public static BalanceSnapshot Create(
        SortedDictionary<int, DiscStats> discs, DateTimeOffset takenAt, int schemaVersion = CurrentSchemaVersion) =>
        new(schemaVersion, ComputeHash(schemaVersion, discs), takenAt, discs);

    /// <summary>SHA-256 of a canonical text form: independent of <see cref="TakenAt"/> and of any row order.</summary>
    public static string ComputeHash(int schemaVersion, IReadOnlyDictionary<int, DiscStats> discs)
    {
        var text = new StringBuilder().Append(CultureInfo.InvariantCulture, $"schema={schemaVersion}\n");
        foreach (var (id, disc) in discs.OrderBy(pair => pair.Key))
        {
            text.Append(CultureInfo.InvariantCulture, $"disc={id}\n");
            AppendValues(text, "", disc.Fields);
            foreach (var (effect, values) in disc.Effects.OrderBy(pair => pair.Key, StringComparer.Ordinal))
            {
                text.Append(CultureInfo.InvariantCulture, $"effect={effect}\n");
                AppendValues(text, effect + ".", values);
            }
        }

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString()))).ToLowerInvariant();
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
