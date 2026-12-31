using System.Collections.Concurrent;
using System.Text.RegularExpressions;

namespace KickFlight.BootstrapApi.BalanceUpdates;

/// <summary>
/// Disc and kicker icons for the public pages: small copies of tools/balance/icons, embedded in the assembly
/// (scripts/generate_balance_web_icons.py).
/// </summary>
public static partial class BalanceIcons
{
    private const string Prefix = "balance-icons/";

    private static readonly HashSet<string> Names = typeof(BalanceIcons).Assembly.GetManifestResourceNames()
        .Where(name => name.StartsWith(Prefix, StringComparison.Ordinal))
        .Select(name => name[Prefix.Length..])
        .ToHashSet(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, byte[]> Cache = new(StringComparer.Ordinal);

    [GeneratedRegex(@"\A(disc|kicker)_[0-9]{1,9}\.png\z")]
    private static partial Regex FileName();

    public static string FileNameOf(CatalogEntity entity) =>
        $"{(entity.Kind == EntityKind.Disc ? "disc" : "kicker")}_{entity.Id}.png";

    /// <summary>The PNG, or null for anything that is not the name of an embedded icon.</summary>
    public static byte[]? Find(string fileName)
    {
        if (!FileName().IsMatch(fileName) || !Names.Contains(fileName)) return null;
        return Cache.GetOrAdd(fileName, name =>
        {
            using var stream = typeof(BalanceIcons).Assembly.GetManifestResourceStream(Prefix + name)!;
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            return buffer.ToArray();
        });
    }

    /// <summary>For the public pages.</summary>
    public static string? Url(CatalogEntity entity) =>
        Names.Contains(FileNameOf(entity)) ? "/updates/assets/" + FileNameOf(entity) : null;

    /// <summary>For the preview, which the panel shows from another host.</summary>
    public static string? DataUri(CatalogEntity entity) =>
        Find(FileNameOf(entity)) is { } png ? "data:image/png;base64," + Convert.ToBase64String(png) : null;
}
