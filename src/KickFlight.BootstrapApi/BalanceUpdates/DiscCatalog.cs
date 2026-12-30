namespace KickFlight.BootstrapApi.BalanceUpdates;

public sealed record CatalogDisc(int Id, string NameEn, string NameJa);

/// <summary>Either an exact <see cref="Match"/>, or no match and the closest discs (possibly none).</summary>
public sealed record DiscNameResolution(CatalogDisc? Match, IReadOnlyList<CatalogDisc> Suggestions);

public sealed class DiscCatalog
{
    private const int MaxSuggestions = 3;

    public DiscCatalog(IEnumerable<CatalogDisc> discs)
    {
        Discs = discs.OrderBy(disc => disc.Id).ToList();
    }

    public static DiscCatalog FromReference(DiscReference reference) =>
        new(reference.Discs.Select(disc => new CatalogDisc(disc.Id, disc.Name, disc.NameJa)));

    public IReadOnlyList<CatalogDisc> Discs { get; }

    /// <summary>English name of a disc, or a placeholder for an id that is not in the catalogue.</summary>
    public string NameOf(int id) => Discs.FirstOrDefault(disc => disc.Id == id)?.NameEn ?? $"Disc {id}";

    /// <summary>Finds a disc by English or Japanese name, ignoring case and extra spaces.</summary>
    public DiscNameResolution Resolve(string name)
    {
        var query = Normalise(name);
        if (query.Length == 0) return new DiscNameResolution(null, []);

        var match = Discs.FirstOrDefault(
            disc => Normalise(disc.NameEn) == query || Normalise(disc.NameJa) == query);
        if (match is not null) return new DiscNameResolution(match, []);

        // Spaces are dropped here so that "fairylizard" still finds "Fairy Lizard".
        var compact = query.Replace(" ", "");
        var suggestions = Discs
            .Select(disc => (Disc: disc, Distance: Math.Min(
                Distance(compact, Normalise(disc.NameEn).Replace(" ", "")),
                Distance(compact, Normalise(disc.NameJa).Replace(" ", "")))))
            .Where(candidate => candidate.Distance <= Math.Max(2, compact.Length / 3))
            .OrderBy(candidate => candidate.Distance)
            .ThenBy(candidate => candidate.Disc.NameEn, StringComparer.OrdinalIgnoreCase)
            .Take(MaxSuggestions)
            .Select(candidate => candidate.Disc)
            .ToList();
        return new DiscNameResolution(null, suggestions);
    }

    private static string Normalise(string name) =>
        string.Join(' ', name.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToLowerInvariant();

    // Levenshtein distance.
    private static int Distance(string a, string b)
    {
        var row = Enumerable.Range(0, b.Length + 1).ToArray();
        for (var i = 1; i <= a.Length; i++)
        {
            var diagonal = row[0];
            row[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                var above = row[j];
                row[j] = Math.Min(Math.Min(above, row[j - 1]) + 1, diagonal + (a[i - 1] == b[j - 1] ? 0 : 1));
                diagonal = above;
            }
        }

        return row[b.Length];
    }
}
