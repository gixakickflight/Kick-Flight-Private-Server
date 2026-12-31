using System.Text.Json;
using System.Text.Json.Serialization;

namespace KickFlight.BootstrapApi.BalanceUpdates;

[JsonConverter(typeof(EntityKindConverter))]
public enum EntityKind { Disc, Kicker }

/// <summary>Writes <see cref="EntityKind"/> as <c>disc</c> / <c>kicker</c>.</summary>
public sealed class EntityKindConverter() : JsonStringEnumConverter<EntityKind>(JsonNamingPolicy.CamelCase);

/// <summary>One disc or kicker. <see cref="Names"/> is keyed by language and always has <c>en</c>.</summary>
public sealed record CatalogEntity(EntityKind Kind, int Id, IReadOnlyDictionary<string, string> Names)
{
    /// <summary>Other accepted spellings; never used when writing.</summary>
    [JsonIgnore]
    public IReadOnlyList<string> Aliases { get; init; } = [];

    /// <summary>The name in a language, or the English one when there is none.</summary>
    public string NameIn(string language) => Names.GetValueOrDefault(language) ?? Names["en"];

    /// <summary>Every name and alias this entity answers to.</summary>
    [JsonIgnore]
    public IEnumerable<string> KnownNames => Names.Values.Concat(Aliases);
}

/// <summary>Either an exact <see cref="Match"/>, or no match and the closest entities (possibly none).</summary>
public sealed record NameResolution(CatalogEntity? Match, IReadOnlyList<CatalogEntity> Suggestions);

/// <summary>The names of every disc and kicker, as used in <c>{{ Name }}</c> placeholders.</summary>
public sealed class NameCatalog
{
    private const int MaxSuggestions = 3;
    /// <summary>Longer than any name; comparing longer text letter by letter would only cost time.</summary>
    private const int MaxSuggestedQueryLength = 64;
    private readonly Dictionary<string, CatalogEntity> _byName = new(StringComparer.Ordinal);
    private const string KickerResource = "BalanceUpdates.reference-kickers.json";

    private sealed record ReferenceKicker(int Id, Dictionary<string, string> Names, string[] Aliases);

    public NameCatalog(IEnumerable<CatalogEntity> entities)
    {
        Entities = entities.OrderBy(entity => entity.Kind).ThenBy(entity => entity.Id).ToList();
        foreach (var entity in Entities)
        {
            foreach (var known in entity.KnownNames) _byName.TryAdd(Normalise(known), entity);
        }
    }

    /// <summary>The embedded catalogue: the reference discs (en, ja) and the kickers.</summary>
    public static NameCatalog Load() => FromReference(DiscReference.Load());

    public static NameCatalog FromReference(DiscReference reference) => new(
        reference.Discs
            .Select(disc => new CatalogEntity(EntityKind.Disc, disc.Id,
                new Dictionary<string, string> { ["en"] = disc.Name, ["ja"] = disc.NameJa }))
            .Concat(LoadKickers()));

    private static IEnumerable<CatalogEntity> LoadKickers()
    {
        using var stream = typeof(NameCatalog).Assembly.GetManifestResourceStream(KickerResource)
            ?? throw new InvalidOperationException($"Missing embedded resource {KickerResource}");
        var kickers = JsonSerializer.Deserialize<List<ReferenceKicker>>(
                stream, new JsonSerializerOptions(JsonSerializerDefaults.Web))
            ?? throw new InvalidOperationException($"Empty embedded resource {KickerResource}");
        return kickers.Select(kicker =>
            new CatalogEntity(EntityKind.Kicker, kicker.Id, kicker.Names) { Aliases = kicker.Aliases });
    }

    public IReadOnlyList<CatalogEntity> Entities { get; }

    /// <summary>English name, or a placeholder for an id that is not in the catalogue.</summary>
    public string NameOf(EntityKind kind, int id) =>
        Entities.FirstOrDefault(entity => entity.Kind == kind && entity.Id == id)?.Names["en"] ?? $"{kind} {id}";

    /// <summary>The exact match of <see cref="Resolve"/>, without looking for suggestions.</summary>
    public CatalogEntity? Find(string name) => _byName.GetValueOrDefault(Normalise(name));

    /// <summary>Finds an entity by any known name or alias, ignoring case and extra spaces.</summary>
    public NameResolution Resolve(string name)
    {
        var query = Normalise(name);
        if (query.Length == 0) return new NameResolution(null, []);

        var match = _byName.GetValueOrDefault(query);
        if (match is not null) return new NameResolution(match, []);

        // Spaces are dropped here so that "fairylizard" still finds "Fairy Lizard".
        var compact = query.Replace(" ", "");
        if (compact.Length > MaxSuggestedQueryLength) return new NameResolution(null, []);
        var suggestions = Entities
            .Select(entity => (Entity: entity, Distance: entity.KnownNames
                .Min(known => Distance(compact, Normalise(known).Replace(" ", "")))))
            .Where(candidate => candidate.Distance <= Math.Max(2, compact.Length / 3))
            .OrderBy(candidate => candidate.Distance)
            .ThenBy(candidate => candidate.Entity.Names["en"], StringComparer.OrdinalIgnoreCase)
            .Take(MaxSuggestions)
            .Select(candidate => candidate.Entity)
            .ToList();
        return new NameResolution(null, suggestions);
    }

    public static string Normalise(string name) =>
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
