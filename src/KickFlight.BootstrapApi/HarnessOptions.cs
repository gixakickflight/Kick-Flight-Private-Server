namespace KickFlight.BootstrapApi;

public sealed class HarnessOptions
{
    public bool StrictMode { get; set; } = true;
    public string FixtureDirectory { get; set; } = "config/fixtures";
    public string ResourceCatalogPath { get; set; } = "config/resources/catalog.json";
    /// <summary>
    /// Optional, isolated iOS Octo resources. The immutable catalog and payload tree are staged below the existing
    /// read-only .local mount; absence keeps the iOS profile disabled rather than falling back to Android assets.
    /// </summary>
    public string IosResourceCatalogPath { get; set; } = ".local/ios-resources/12346-r7/catalog.json";
    /// <summary>Tracked, versioned manifest whose bytes must match the staged immutable iOS catalog.</summary>
    public string IosResourceManifestPath { get; set; } = Path.Combine(AppContext.BaseDirectory, "catalog-ios-12346.json");
    public string IosBootFixturePath { get; set; } = Path.Combine(AppContext.BaseDirectory, "boot-index-ios-platform-2.json");
    /// <summary>
    /// Explicitly opts into the offline, test-only iOS profile (see config/ios-profile-release.json). The profile is
    /// incomplete and has unverified reconstructed wire rows; keep this disabled unless an operator explicitly activates it.
    /// </summary>
    public bool EnableIosTestProfile { get; set; }
    /// <summary>Serves the King of the Hill battle rules (KothMasterOverlay) and adds them to the ranked rotation.</summary>
    public bool EnableKoth { get; set; }
    /// <summary>
    /// First Android versionName whose libkfpatch shows King of the Hill's own rank; /home/index adds the
    /// battleRuleType 10 entry from that version on. Empty or unparsable = never sent.
    /// </summary>
    public string KothRankMinClientVersion { get; set; } = "2.11.900";
    /// <summary>
    /// Runs the festival described by festival_settings.json (FestivalEvent): team choice, festival matches, results.
    /// </summary>
    public bool EnableFestival { get; set; }

    /// <summary>
    /// One-time carry-over of pre-otomo player data: "off" (default), "dryrun" (log counts only) or "apply".
    /// </summary>
    public string LegacyImport { get; set; } = "off";
    /// <summary>Wire asset version of the staged iOS test profile. Supplied by deployment (0 = not configured).</summary>
    public int IosTestProfileAssetVersion { get; set; }
    /// <summary>Current revision of the staged iOS test profile. Supplied by deployment (0 = not configured).</summary>
    public int IosTestProfileRevision { get; set; }
    /// <summary>
    /// Read-only staging root containing the profile catalog, fixtures, and payload-r7 directory. When empty it is
    /// derived as .local/ios-resources/&lt;assetVersion&gt;-r&lt;revision&gt;/profile.
    /// </summary>
    public string IosTestProfilePath { get; set; } = "";
    public string CaptureDirectory { get; set; } = "captures";
    public bool PersistCaptures { get; set; }
    public int MaxCapturedBodyBytes { get; set; } = 65_536;
    public string[] FirstPartyHosts { get; set; } =
    [
        "kickflight-api.grenge.jp",
        "colorful-api-octo-sb.grenge.jp",
        "kickflight-resource-api.grenge.jp"
    ];
    public string[] DirectClientHosts { get; set; } = [];

    /// <summary>
    /// Optional Octo CDN url format (e.g. "https://pub-xxxx.r2.dev/{o}") handed to direct clients instead of
    /// "{scheme}://{request host}/cdn/{o}". Lets the asset bundles live on an external static host so the initial
    /// 700 MB download does not have to squeeze through this machine's uplink.
    /// </summary>
    public string? OctoCdnUrlFormat { get; set; }

    /// <summary>
    /// Optional CDN URL formats for specific direct-client hosts. This is useful when a public TLS proxy
    /// fronts the API but the app sees its internal HTTP scheme. The host-specific format is used only when
    /// OctoCdnUrlFormat is not set; unmatched hosts keep the request-scheme fallback.
    /// </summary>
    public Dictionary<string, string> OctoCdnUrlFormatsByHost { get; set; } = new(StringComparer.OrdinalIgnoreCase)
    {
        ["kick-flight-fenix.us.ci"] = "https://kick-flight-fenix.us.ci/cdn/{o}"
    };

    /// <summary>
    /// Canonical origins for master downloads when the public TLS proxy forwards requests to the API over HTTP.
    /// Unmatched hosts retain the request scheme and host, which keeps direct Android/IP clients on their HTTP origin.
    /// </summary>
    public Dictionary<string, string> MasterDownloadOriginsByHost { get; set; } = new(StringComparer.OrdinalIgnoreCase)
    {
        ["kick-flight-fenix.us.ci"] = "https://kick-flight-fenix.us.ci"
    };

    /// <summary>Host-specific HTTPS origin for the separate iOS asset catalog.</summary>
    public Dictionary<string, string> IosOctoCdnUrlFormatsByHost { get; set; } = new(StringComparer.OrdinalIgnoreCase)
    {
        ["kick-flight-fenix.us.ci"] = "https://kick-flight-fenix.us.ci/ios/cdn/{o}"
    };
}
