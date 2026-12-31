using System.Security.Cryptography.X509Certificates;
using KickFlight.BootstrapApi;
using KickFlight.BootstrapApi.BalanceUpdates;
using KickFlight.BootstrapApi.Ops;
using KickFlight.BootstrapApi.Otomo;
using KickFlight.BootstrapApi.PlayerStore;
using Microsoft.Extensions.Options;

var builder = WebApplication.CreateBuilder(args);

builder.Logging.ClearProviders();
builder.Logging.AddJsonConsole(options =>
{
    options.IncludeScopes = true;
    options.TimestampFormat = "yyyy-MM-ddTHH:mm:ss.fffZ";
    options.UseUtcTimestamp = true;
});

builder.Services.Configure<HarnessOptions>(builder.Configuration.GetSection("Harness"));
builder.Services.Configure<PhotonServerOptions>(builder.Configuration.GetSection(PhotonServerOptions.SectionName));
builder.Services.AddSingleton<FixtureStore>();
builder.Services.AddSingleton<ResourceCatalogStore>();
builder.Services.AddSingleton<IosTestProfileStore>();
builder.Services.AddSingleton<SafeRequestInspector>();
builder.Services.AddSingleton<IPhotonServerManager, PhotonServerManager>();
builder.Services.AddSingleton<MaintenanceState>();
// The update gate is otomo's when Otomo:UpdateGate:SnapshotUrl is set (Otomo/OtomoUpdateGate.cs): ops' snapshot,
// polled as the optional game_server reader. Unset, ClientUpdateState keeps its own minimum as before.
builder.Services.Configure<KickFlight.BootstrapApi.Otomo.OtomoUpdateGateOptions>(
    builder.Configuration.GetSection(KickFlight.BootstrapApi.Otomo.OtomoUpdateGateOptions.SectionName));
builder.Services.AddSingleton<KickFlight.BootstrapApi.Otomo.OtomoUpdateGate>();
builder.Services.AddHostedService(services => services.GetRequiredService<KickFlight.BootstrapApi.Otomo.OtomoUpdateGate>());
builder.Services.AddSingleton<ClientUpdateState>();
builder.Services.AddSingleton<LatestInformationState>();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<IBotAiProfileProvider, BotAiProfileProvider>();
builder.Services.AddSingleton<BattleMatchmakingService>();
builder.Services.AddSingleton<BattleReplayService>();
builder.Services.AddSingleton<OpenMatchFrontendService>();
// Player state: PostgreSQL when a connection string is configured, the per-user JSON files otherwise.
builder.Services.AddSingleton<IPlayerStore>(services => PlayerStoreFactory.Create(services, builder.Configuration));
// Identity: otomo owns every account (see docs/OTOMO_IDENTITY.md). This adapter's client for it is a singleton
// because its per-device token cache is the only session state in the process.
builder.Services.Configure<OtomoOptions>(builder.Configuration.GetSection(OtomoOptions.SectionName));
builder.Services.AddSingleton(services => new KfAccessTokenCodec(
    builder.Configuration[$"{OtomoOptions.SectionName}:TokenSecret"],
    services.GetRequiredService<ILogger<KfAccessTokenCodec>>()));
builder.Services.AddSingleton<IOtomoIdentity>(services => OtomoIdentity.Create(
    services.GetRequiredService<IOptions<OtomoOptions>>(),
    services.GetRequiredService<TimeProvider>(),
    services.GetRequiredService<ILogger<OtomoIdentity>>()));
// Economy: every balance, ticket, disc and costume is otomo's (docs/OTOMO_ECONOMY.md). One client, holding no state
// of its own: a request reads the slices it needs on the player's own token, and this process keeps nothing.
builder.Services.Configure<OtomoEconomyOptions>(builder.Configuration.GetSection(OtomoEconomyOptions.SectionName));
builder.Services.AddSingleton<IOtomoEconomy>(services => OtomoEconomy.Create(
    services.GetRequiredService<IOptions<OtomoEconomyOptions>>(),
    services.GetRequiredService<ILogger<OtomoEconomy>>()));
builder.Services.AddSingleton<EconomyRedelivery>();
builder.Services.AddHostedService(services => services.GetRequiredService<EconomyRedelivery>());
// Social: who follows whom, and the ranking board built on those points, are otomo's session service
// (DemoSessionApi.SocialRanking.cs). One client, holding no edge of its own: migration 6 dropped the three tables this
// adapter used to keep, and nothing here writes a follow anywhere but otomo.
builder.Services.Configure<OtomoSocialOptions>(builder.Configuration.GetSection(OtomoSocialOptions.SectionName));
builder.Services.AddSingleton<IOtomoSocial>(services => OtomoSocial.Create(
    services.GetRequiredService<IOptions<OtomoSocialOptions>>(),
    services.GetRequiredService<ILogger<OtomoSocial>>()));
// Rank: every player's battle points are otomo's session service (DemoSessionApi.SocialRanking.cs, the battle result).
// One client, holding no standing of its own: migration 7 dropped player_ranks, and the tier thresholds are read from
// the published session.rank document through OtomoMasters.
builder.Services.Configure<OtomoRankOptions>(builder.Configuration.GetSection(OtomoRankOptions.SectionName));
builder.Services.AddSingleton(services => OtomoRank.Create(
    services.GetRequiredService<IOptions<OtomoRankOptions>>(),
    services.GetRequiredService<IOptions<OtomoSocialOptions>>(),
    services.GetRequiredService<ILogger<OtomoRank>>()));
builder.Services.AddSingleton<IOtomoRank>(services => services.GetRequiredService<OtomoRank>());
// Profile: a player's loadout (decks, gears, the active deck, a pending gear roll) is ext on their session card. Same
// listener, key and failure model as the rank client above, so it is the same instance behind a second interface.
builder.Services.AddSingleton<IOtomoProfile>(services => services.GetRequiredService<OtomoRank>());
// Recordings: replays are otomo's patch service (BattleReplayService, DemoSessionApi.Replay.cs). One client, holding no
// replay, index or rotation of its own: the Replays:* storage section is gone, and retention is patch's.
builder.Services.Configure<OtomoRecordingsOptions>(builder.Configuration.GetSection(OtomoRecordingsOptions.SectionName));
builder.Services.AddSingleton<IOtomoRecordings>(services => OtomoRecordings.Create(
    services.GetRequiredService<IOptions<OtomoRecordingsOptions>>(),
    services.GetRequiredService<IOptions<OtomoSocialOptions>>(),
    services.GetRequiredService<ILogger<OtomoRecordings>>()));
// Masters: otomo publishes them as a release and this adapter follows the channel (docs/OTOMO_MASTERS.md). The
// tables named in Otomo:Masters:Tables are read from otomo and from nowhere else; every other table is still a
// file under config/. The refresher is what turns a publish into a running server's new values.
builder.Services.Configure<OtomoMastersOptions>(builder.Configuration.GetSection(OtomoMastersOptions.SectionName));
builder.Services.AddSingleton(services => OtomoMasters.Create(
    services.GetRequiredService<IOptions<OtomoMastersOptions>>(),
    services.GetRequiredService<TimeProvider>(),
    services.GetRequiredService<ILogger<OtomoMasters>>()));
builder.Services.AddHostedService<OtomoMastersRefresher>();
// Ops telemetry (Ops/OpsTelemetryService): the Record* calls are made by DemoSessionApi and the matchmaking room
// events; the same singleton is the background batch writer and 60 s status sweep.
builder.Services.AddSingleton<OpsTelemetryService>();
builder.Services.AddHostedService(services => services.GetRequiredService<OpsTelemetryService>());
// Chat is otomo's (services/chat). The adapter translates the client's websocket frames and HTTP write onto it.
builder.Services.Configure<OtomoChatOptions>(builder.Configuration.GetSection(OtomoChatOptions.SectionName));
builder.Services.AddSingleton<IOtomoChat>(services => OtomoChat.Create(
    services.GetRequiredService<IOptions<OtomoChatOptions>>(),
    services.GetRequiredService<ILogger<OtomoChat>>()));
builder.Services.AddSingleton<IChatSenders, ChatSenders>();
KickFlight.BootstrapApi.Push.PushServiceCollectionExtensions.AddRankedPush(builder.Services, builder.Configuration);
KickFlight.BootstrapApi.ChatTranslation.ChatTranslationServiceCollectionExtensions.AddChatTranslation(builder.Services);
builder.Services.AddSingleton<ChatService>();
builder.Services.AddSingleton<DemoSessionApi>();
builder.Services.AddBalanceUpdates(builder.Configuration);
builder.Services.AddGrpc();

var certificatePath = builder.Configuration["Certificate:Path"];
var certificatePassword = builder.Configuration["Certificate:Password"];
var httpPort = builder.Configuration.GetValue("HttpPort", 8080);
var grpcPort = builder.Configuration.GetValue("GrpcPort", 18081);

builder.Services.Configure<Microsoft.AspNetCore.Http.Features.FormOptions>(o => o.MultipartBodyLengthLimit = 256L * 1024 * 1024);
builder.WebHost.ConfigureKestrel(options =>
{
    options.Limits.MaxRequestBodySize = 256L * 1024 * 1024; // phone bug-report zips on /diag/upload-file
    options.ListenAnyIP(httpPort, o => o.Protocols = Microsoft.AspNetCore.Server.Kestrel.Core.HttpProtocols.Http1);
    options.ListenAnyIP(grpcPort, o => o.Protocols = Microsoft.AspNetCore.Server.Kestrel.Core.HttpProtocols.Http2);
    if (!string.IsNullOrWhiteSpace(certificatePath) && File.Exists(certificatePath))
    {
        options.ListenAnyIP(builder.Configuration.GetValue("HttpsPort", 8443), listen =>
            listen.UseHttps(new X509Certificate2(certificatePath, certificatePassword)));
    }
});

var app = builder.Build();

// With identity on, the access token handed to the client is signed with this secret. Left empty, the key is random per
// process and every restart signs every player out, so outside Development that is refused at boot.
if (!app.Environment.IsDevelopment() &&
    app.Configuration.GetValue<bool>($"{OtomoOptions.SectionName}:Enabled") &&
    string.IsNullOrWhiteSpace(app.Configuration[$"{OtomoOptions.SectionName}:TokenSecret"]))
{
    throw new InvalidOperationException(
        "Otomo:TokenSecret must be set to a stable, non-empty value when Otomo:Enabled is true outside Development.");
}

// Resolve the player store here rather than on the first request. Its constructor is what applies the schema
// migrations and opens the connection pool, so a database that is unreachable has to fail the start loudly: if
// this were left lazy, the first request would throw and /health/ready - which never touches the store - would
// keep answering "ready" for a server that cannot serve a single player.
app.Services.GetRequiredService<IPlayerStore>();
// Loads data/maintenance.json now, so a restart during hard maintenance answers 503 from the first request.
app.Services.GetRequiredService<MaintenanceState>();
// Loads data/client-update.json now, so a restart keeps the forced-update minimum from the first request.
app.Services.GetRequiredService<ClientUpdateState>();
app.Services.GetRequiredService<LatestInformationState>();
// Masters that come from otomo are fetched before the API resolves them: DemoSessionApi reads the tables it needs
// in its constructor, so this is the one place where "otomo first, then files for the rest" is decided. It blocks
// the boot on purpose - the same reason the player store is resolved here - and falls back to the last good bundle
// on disk, so a restart while otomo is down still serves what it last served.
await app.Services.GetRequiredService<OtomoMasters>().LoadInitialAsync(CancellationToken.None);
// The provider the bot AI profiles are read from has to be in place before the matchmaker and the adapter are
// resolved, so their reload subscriptions exist from the first request.
ExperimentalAiRoleService.CurrentProvider = app.Services.GetRequiredService<IBotAiProfileProvider>();
// Loads every master now (rather than on the first player request) so the one-line "master overrides"
// startup summary - and any missing config - is reported while the server boots.
var demoSessionApi = app.Services.GetRequiredService<DemoSessionApi>();
// Balance-change posts: the startup diff runs in the background and reports its own failures (/status).
var balanceUpdates = app.Services.GetRequiredService<BalanceUpdatesService>();
balanceUpdates.Start();
// A shutdown during the diff lets it finish writing instead of pulling the services and files from under it.
app.Lifetime.ApplicationStopping.Register(() => balanceUpdates.Startup.Wait(TimeSpan.FromSeconds(8))); // under Docker's 10 s stop timeout
// One server_runs row per start, tagged with the release (KF_RELEASE_SHA from the deploy workflow): the Health
// dashboard's default window starts at the first run of the current release.
app.Services.GetRequiredService<OpsTelemetryService>().RecordServerStart(
    demoSessionApi.MasterVersion, app.Services.GetRequiredService<ClientUpdateState>().Current.MinimumVersion);

app.UseMiddleware<RequestCaptureMiddleware>();
app.MapGrpcService<OpenMatchFrontendService>();

app.MapGet("/health/live", () => Results.Json(new { status = "live" }));
// Gym mode: open these in any browser (phone too) while the server runs; applies to the next match you start.
app.MapGet("/gym", () => Results.Json(new { gym = BattleMatchmakingService.GymEnabled, bots = BattleMatchmakingService.GymBotCount, usage = "/gym/on | /gym/off" }));
app.MapGet("/gym/on", () => { BattleMatchmakingService.GymEnabled = true; return Results.Text("gym ON: next match = you vs 3 mannequin bots + harmless guardian"); });
app.MapGet("/gym/off", () => { BattleMatchmakingService.GymEnabled = false; return Results.Text("gym OFF: normal 4v4 bot matches"); });
// Maintenance switch (MaintenanceState): loopback only, from inside the container, e.g.
//   docker exec deploy-api-1 curl -s -X POST http://127.0.0.1:8080/admin/maintenance -d '{"mode":"hard"}'
app.MapGet("/admin/maintenance", MaintenanceAdmin.Get);
app.MapPost("/admin/maintenance", MaintenanceAdmin.PostAsync);
// Forced client update (ClientUpdateState): same loopback-only switch, e.g.
//   docker exec deploy-api-1 curl -s -X POST http://127.0.0.1:8080/admin/client-update -d '{"minimumVersion":"2.12.0"}'
app.MapGet("/admin/client-update", ClientUpdateAdmin.Get);
app.MapPost("/admin/client-update", ClientUpdateAdmin.PostAsync);
app.MapGet("/admin/latest-information", LatestInformationAdmin.Get);
app.MapPost("/admin/latest-information", LatestInformationAdmin.PostAsync);
app.MapBalanceUpdatesAdmin();
// Ops telemetry for the balance tool's Health tab (OpsAdmin): read-only, same loopback-only rule.
app.MapGet("/admin/ops/summary", (HttpContext context, OpsTelemetryService ops, TimeProvider time, string? window) =>
    OpsAdmin.SummaryAsync(context, ops, time, window));
app.MapGet("/admin/ops/exceptions", (HttpContext context, OpsTelemetryService ops, TimeProvider time, string? window) =>
    OpsAdmin.ExceptionsAsync(context, ops, time, window));
app.MapGet("/admin/ops/battle/{battleId}", (HttpContext context, OpsTelemetryService ops, TimeProvider time, string battleId) =>
    OpsAdmin.BattleAsync(context, ops, time, battleId));
app.Map("/admin/{**rest}", () => Results.NotFound());
// The client's noticeboard opens a WebView and paints its network-error page for any non-200 answer, so every
// /webview/ URL has to return HTML: the real one below, and the catch-all for every other page it may link to.
IResult Announcements(HttpContext context, LatestInformationState latestInformation, DemoSessionApi api) =>
    latestInformation.Serve(context, english => api.PageText(context, english),
        new AnnouncementTabs(BalancePages.ResolveLanguage(context), () => BalancePages.HasPublished(balanceUpdates)));
app.MapGet("/webview/information/index", Announcements);
// The public website's name for the same page (nginx rewrites it), and where the tabs link to.
app.MapGet("/updates", Announcements);
app.MapBalancePages();
app.MapGet("/webview/{**rest}", (HttpContext context, string? rest, DemoSessionApi api) => Results.Content($"""
<!doctype html><html><meta charset="utf-8">
<meta name=viewport content="width=device-width,initial-scale=1">
<title>/webview/{rest}</title>
<body style="font-family:sans-serif;padding:24px;max-width:640px">
<h2>/webview/{rest}</h2>
<p>{api.PageText(context, "This page is not available on this server.") ?? "This page is not available on this server."}</p>
</body></html>
""", "text/html; charset=utf-8"));
// APK download for phones: http://<server>:18080/apk (LAN build) and /apk/remote (kickflightsg.ddns.net build).
// Files live in .local/ (git-ignored, produced by .local/build.sh); 404 with the expected path when missing.
var repoRoot = RepositoryPaths.FindRoot(AppContext.BaseDirectory);
var diagnosticUploadDirectory = builder.Configuration["Diagnostics:UploadDirectory"]
    ?? Path.Combine(repoRoot, ".local", "run");
var diagnosticUploads = new DiagnosticUploadStore(diagnosticUploadDirectory);
IResult ServeApk(string fileName)
{
    var path = Path.Combine(repoRoot, ".local", fileName);
    return File.Exists(path)
        ? Results.File(path, "application/vnd.android.package-archive", fileName, enableRangeProcessing: true)
        : Results.Json(new { error = "apk-not-built", expected = path }, statusCode: 404);
}
app.MapGet("/apk", () => ServeApk("KickFlight-2.11.0-current-patches.apk"));
app.MapGet("/apk/remote", () => ServeApk("Fenix-2.11.1000.apk"));
app.MapGet("/apk/diag", () => ServeApk("KickFlight-2.11.0-DIAG.apk"));
app.MapGet("/apk/diag-remote", () => ServeApk("KickFlight-2.11.0-DIAG-remote.apk"));
// Merged patch set (offline combat + Photon 2-player, scripts/patch-il2cpp-endpoints.py since 46f9392), built by
// OUT=.local/KickFlight-2.11.0-merged.apk .local/build.sh (LAN) and with URL=http://kickflightsg.ddns.net:18080 (remote).
app.MapGet("/apk/merged", () => ServeApk("KickFlight-2.11.0-merged.apk"));
app.MapGet("/apk/merged-remote", () => ServeApk("KickFlight-2.11.0-merged-remote.apk"));
app.MapGet("/apk/merged-diag", () => ServeApk("KickFlight-2.11.0-merged-DIAG.apk"));
app.MapGet("/apk/merged-diag-remote", () => ServeApk("KickFlight-2.11.0-merged-DIAG-remote.apk"));
// Photon flavour (KF_PHOTON=1, KF_PHOTON_HOST=51.79.241.70): real 2-player rooms on the LuxonServer hosted at 51.79.241.70.
app.MapGet("/apk/photon-remote", () => ServeApk("KickFlight-2.11.0-photon-remote.apk"));
app.MapGet("/apk/photon-diag", () => ServeApk("KickFlight-2.11.0-photon-DIAG.apk"));
app.MapGet("/apk/photon-diag-remote", () => ServeApk("KickFlight-2.11.0-photon-DIAG-remote.apk"));
// Diagnostic uploads are private server-side files. Production sets Diagnostics__UploadDirectory to a dedicated
// writable bind mount; local runs fall back to .local/run. Nginx exposes only these POST routes.
app.MapGet("/diag", () => Results.Content("""
<!doctype html><meta name=viewport content="width=device-width,initial-scale=1">
<title>KF diag upload</title>
<body style="font-family:sans-serif;padding:24px;max-width:480px">
<h2>Fenix diag upload</h2>
<form method=post action="/diag/upload-file" enctype="multipart/form-data">
<p><input type=file name=file required></p>
<p><input type=submit value="Upload" style="font-size:1.2em;padding:8px 24px"></p>
</form>
<p style="color:#666">Bug report: Ajustes &gt; Opciones de desarrollador &gt; "Crear informe de errores" (interactivo), luego
comparte el zip a Archivos/Descargas y subelo aqui. Max 200 MB.</p>
</body>
""", "text/html; charset=utf-8"));
app.MapPost("/diag/upload-file", async (HttpContext context) =>
{
    if (!context.Request.HasFormContentType) return Results.Json(new { error = "multipart form expected" }, statusCode: 400);
    IFormCollection form;
    try { form = await context.Request.ReadFormAsync(context.RequestAborted); }
    catch (InvalidDataException) { return Results.Json(new { error = "invalid multipart form" }, statusCode: 400); }
    var file = form.Files.GetFile("file");
    if (file is null || file.Length == 0) return Results.Json(new { error = "no file" }, statusCode: 400);
    const long max = 200L * 1024 * 1024;
    if (file.Length > max) return Results.Json(new { error = "too-large", max }, statusCode: 413);
    try
    {
        await using var source = file.OpenReadStream();
        var saved = await diagnosticUploads.SaveAsync(source, file.FileName, max, context.RequestAborted);
        return Results.Json(new { saved = saved.Name, bytes = saved.Bytes });
    }
    catch (DiagnosticUploadTooLargeException ex)
    {
        return Results.Json(new { error = "too-large", max = ex.MaxBytes }, statusCode: 413);
    }
    catch (DiagnosticUploadCapacityException ex)
    {
        return Results.Json(new { error = "diagnostic-storage-full", maxStoredBytes = ex.MaxBytes }, statusCode: 507);
    }
}).WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(210L * 1024 * 1024));
app.MapPost("/diag/upload", async (HttpContext context) =>
{
    const long max = 4L * 1024 * 1024;
    try
    {
        var saved = await diagnosticUploads.SaveAsync(context.Request.Body, "logcat.txt", max, context.RequestAborted);
        return Results.Json(new { saved = saved.Name, bytes = saved.Bytes });
    }
    catch (DiagnosticUploadTooLargeException ex)
    {
        return Results.Json(new { error = "too-large", max = ex.MaxBytes }, statusCode: 413);
    }
    catch (DiagnosticUploadCapacityException ex)
    {
        return Results.Json(new { error = "diagnostic-storage-full", maxStoredBytes = ex.MaxBytes }, statusCode: 507);
    }
}).WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(5L * 1024 * 1024));
app.MapGet("/health/photon", async (IPhotonServerManager photonManager, CancellationToken ct) =>
{
    var status = await photonManager.CheckHealthAsync(ct);
    return Results.Json(status, statusCode: (status.MasterReachable || !status.Enabled) ? 200 : 503);
});
app.MapGet("/health/ready", async (FixtureStore store, ResourceCatalogStore resourceStore,
    IosTestProfileStore iosProfileStore, IOptions<HarnessOptions> options, IPhotonServerManager photonManager,
    CancellationToken ct) =>
{
    var snapshot = store.GetSnapshot();
    var resourceSnapshot = resourceStore.GetSnapshot();
    var useIosTestProfile = options.Value.EnableIosTestProfile;
    var iosResourceSnapshot = useIosTestProfile ? iosProfileStore.GetSnapshot() : resourceStore.GetIosSnapshot();
    var iosCatalogReady = useIosTestProfile ? iosProfileStore.IsReady : resourceStore.IsIosCatalogReady;
    var iosProfileName = useIosTestProfile ? iosProfileStore.ProfileName : "native";
    var iosProfileRevision = iosResourceSnapshot.Revision;
    var iosBootFixtureReady = store.GetIosBootFixture() is not null;
    var photonStatus = await photonManager.CheckHealthAsync(ct);
    var iosErrors = iosResourceSnapshot.Errors.ToList();
    if (iosCatalogReady && !iosBootFixtureReady)
        iosErrors.Add("The iOS platform-2 boot fixture is missing or invalid.");
    var errors = snapshot.Errors.Concat(resourceSnapshot.Errors).Concat(iosErrors).ToList();
    if (photonStatus.Enabled && !photonStatus.MasterReachable)
    {
        errors.Add($"Photon MasterServer unreachable at {photonStatus.Host}:{photonStatus.MasterServerPort}");
    }
    return errors.Count == 0
        ? Results.Json(new
        {
            status = "ready", fixtureCount = snapshot.Fixtures.Count,
            resourceCount = resourceSnapshot.Resources.Count,
            iosResourceCount = iosResourceSnapshot.Resources.Count,
            iosCatalogReady,
            iosProfile = iosProfileName,
            iosProfileRevision,
            iosBootFixtureReady,
            iosCatalogErrors = iosErrors,
            photon = photonStatus
        })
        : Results.Json(new
        {
            status = "not-ready", errors, iosResourceCount = iosResourceSnapshot.Resources.Count,
            iosCatalogReady, iosProfile = iosProfileName, iosProfileRevision,
            iosBootFixtureReady, iosCatalogErrors = iosErrors, photon = photonStatus
        }, statusCode: 503);
});

// Firebase-RTDB-compatible chat websocket (docs/re-notes/chat.md). The client's Firebase URL is patched to this
// host, so the SDK connects to /.ws?ns=<ns>&v=5[&ls=<sid>]. Must be mapped before the catch-all.
app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(30) });
app.Map("/.ws", async (HttpContext context, ChatService chat, KickFlight.BootstrapApi.ChatTranslation.ChatLanguageResolver chatLanguages,
    KickFlight.BootstrapApi.ChatTranslation.ClientIpResolver chatIps) =>
{
    if (!context.WebSockets.IsWebSocketRequest) return Results.BadRequest();
    using var socket = await context.WebSockets.AcceptWebSocketAsync();
    // Reader language from the client IP (X-Real-IP / X-Forwarded-For only via a trusted proxy) -> country -> pt/es/ja/en.
    // Only resolved when translation is on; otherwise the original text is served exactly as before.
    var connection = chat.Register(socket, chat.TranslationEnabled ? chatLanguages.Resolve(context) : null,
        chat.TranslationEnabled ? chatIps.Resolve(context)?.ToString() : null);
    try
    {
        await connection.SendAsync(ChatService.Handshake(context.Request.Host.Value, Guid.NewGuid().ToString("N")[..12]));
        var buffer = new byte[16 * 1024];
        while (socket.State == System.Net.WebSockets.WebSocketState.Open)
        {
            using var message = new MemoryStream();
            System.Net.WebSockets.WebSocketReceiveResult result;
            do
            {
                result = await socket.ReceiveAsync(buffer, context.RequestAborted);
                if (result.MessageType == System.Net.WebSockets.WebSocketMessageType.Close) return Results.Empty;
                message.Write(buffer, 0, result.Count);
            } while (!result.EndOfMessage);
            await chat.HandleFrameAsync(connection, System.Text.Encoding.UTF8.GetString(message.ToArray()));
        }
    }
    catch (Exception ex) when (ex is System.Net.WebSockets.WebSocketException or OperationCanceledException) { }
    finally { chat.Unregister(connection); }
    return Results.Empty;
});

app.MapMethods("/{**path}", new[] { "GET", "POST", "PUT", "PATCH", "DELETE", "HEAD", "OPTIONS" },
    async (HttpContext context, FixtureStore store, ResourceCatalogStore resourceStore,
        IosTestProfileStore iosProfileStore, DemoSessionApi demoSessionApi,
        IOptions<HarnessOptions> options, ILoggerFactory loggerFactory) =>
    {
        var host = FixtureStore.NormalizeHost(context.Request.Host.Host);
        var firstParty = options.Value.FirstPartyHosts.Contains(host, StringComparer.OrdinalIgnoreCase);
        var directClient = options.Value.DirectClientHosts.Contains(host, StringComparer.OrdinalIgnoreCase)
            || (!options.Value.StrictMode && System.Net.IPAddress.TryParse(host, out _));
        if (!firstParty && !directClient)
        {
            return Results.Json(new { error = "local-host-not-allowed", host }, statusCode: 421);
        }

        var demoResult = await demoSessionApi.TryHandleAsync(context);
        if (demoResult is not null) return demoResult;

        var requestPath = context.Request.Path.Value ?? "/";
        var useIosTestProfile = options.Value.EnableIosTestProfile;
        var iosListAssetVersion = useIosTestProfile ? iosProfileStore.AssetVersion : ResourceCatalogStore.IosAssetVersion;
        var isIosList = requestPath.StartsWith($"/v1/list/{iosListAssetVersion}/", StringComparison.Ordinal);
        var isIosCdn = requestPath.StartsWith("/ios/cdn/", StringComparison.Ordinal);
        var iosCatalogReady = useIosTestProfile ? iosProfileStore.IsReady : resourceStore.IsIosCatalogReady;
        var isIosBoot = directClient && HttpMethods.IsPost(context.Request.Method) && requestPath == "/boot/index" &&
                        int.TryParse(context.Request.Headers["x-app-asset-platform"], out var platform) && platform == 2;
        if (directClient && (isIosBoot || isIosList || isIosCdn) &&
            (!iosCatalogReady || (isIosBoot && store.GetIosBootFixture() is null)))
        {
            context.Response.Headers["x-app-status-code"] = "1";
            return Results.Json(new { error = "ios-resource-catalog-unavailable", assetVersion = ResourceCatalogStore.IosAssetVersion },
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }

        if (HttpMethods.IsGet(context.Request.Method) || HttpMethods.IsHead(context.Request.Method))
        {
            if (directClient && isIosList)
            {
                var listPrefix = $"/v1/list/{iosListAssetVersion}/";
                var fromRevisionText = requestPath[listPrefix.Length..];
                var maxRevision = useIosTestProfile ? iosProfileStore.Revision : ResourceCatalogStore.IosWireRevision;
                if (fromRevisionText.Length == 0 || !fromRevisionText.All(char.IsAsciiDigit) ||
                    !int.TryParse(fromRevisionText, out var fromRevision) || fromRevision < 0 || fromRevision > maxRevision)
                    return Results.Json(new { error = "unsupported-ios-catalog-revision" }, statusCode: StatusCodes.Status404NotFound);

                if (useIosTestProfile)
                {
                    var profileFixture = iosProfileStore.GetListDatabase(fromRevision);
                    if (profileFixture is null)
                        return Results.Json(new { error = "unsupported-ios-catalog-revision" }, statusCode: StatusCodes.Status404NotFound);
                    var urlFormat = options.Value.IosOctoCdnUrlFormatsByHost.FirstOrDefault(pair =>
                        string.Equals(FixtureStore.NormalizeHost(pair.Key), host, StringComparison.OrdinalIgnoreCase)).Value;
                    if (!string.Equals(urlFormat, IosTestProfileStore.CdnUrlFormat, StringComparison.Ordinal))
                        return Results.Json(new { error = "ios-cdn-url-unavailable" }, statusCode: StatusCodes.Status503ServiceUnavailable);
                    foreach (var header in profileFixture.Headers) context.Response.Headers[header.Key] = header.Value;
                    var profileBody = OctoDatabaseUrl.Rewrite(profileFixture.Body, urlFormat);
                    return new LocalFixtureResult(profileBody, "application/x-protobuf", StatusCodes.Status200OK);
                }

                var database = IosOctoDatabase.Build(resourceStore.GetIosSnapshot(), fromRevision);
                return new LocalFixtureResult(database, "application/x-protobuf", StatusCodes.Status200OK);
            }
            var resource = directClient
                ? isIosCdn
                    ? useIosTestProfile ? iosProfileStore.MatchDirect(requestPath) : resourceStore.MatchIosDirect(requestPath)
                    : resourceStore.MatchDirect(requestPath)
                : resourceStore.Match(host, requestPath);
            if (resource is not null)
            {
                context.Response.Headers.CacheControl = "public,max-age=31536000,immutable";
                context.Response.Headers.ETag = $"\"{resource.Definition.Sha256.ToLowerInvariant()}\"";
                loggerFactory.CreateLogger("ResourceRouting").LogInformation(
                    "request -> resource: {Method} {Host}{Path} -> {ResourceId} ({LogicalName})",
                    context.Request.Method, host, context.Request.Path, resource.Definition.Id, resource.Definition.LogicalName);
                return Results.File(resource.SourceFile, resource.Definition.ContentType, enableRangeProcessing: true);
            }
        }

        var fixture = directClient
            ? isIosBoot ? store.GetIosBootFixture() : store.MatchDirect(context.Request.Method, requestPath)
            : store.Match(host, context.Request.Method, requestPath);
        if (fixture is null)
        {
            loggerFactory.CreateLogger("FixtureRouting").LogWarning(
                "No local fixture for {Method} {Host}{Path}; upstream is disabled",
                context.Request.Method, host, context.Request.Path);
            return Results.Json(new
            {
                error = options.Value.StrictMode ? "local-fixture-missing" : "local-no-response",
                upstream = "disabled",
                host,
                method = context.Request.Method,
                path = context.Request.Path.Value
            }, statusCode: options.Value.StrictMode ? 404 : 501);
        }

        foreach (var header in fixture.Headers)
        {
            context.Response.Headers[header.Key] = header.Value;
        }

        loggerFactory.CreateLogger("FixtureRouting").LogInformation(
            "request -> fixture -> response: {Method} {Host}{Path} -> {FixtureId} -> {StatusCode}",
            context.Request.Method, host, context.Request.Path, fixture.Id, fixture.StatusCode);

        var body = fixture.GetBodyBytes();
        if (directClient && requestPath.StartsWith("/v1/list/", StringComparison.Ordinal))
        {
            // The Octo database carries the CDN url format (field 5). It is baked with the LAN address at build time,
            // but a client reaching us through another name (kickflightsg.ddns.net from outside) must download from
            // that same name, so rewrite the format to the host the request actually came through - or to the
            // configured external CDN when the bundles are hosted elsewhere.
            string? urlFormat;
            if (isIosList)
            {
                urlFormat = options.Value.IosOctoCdnUrlFormatsByHost.FirstOrDefault(pair =>
                    string.Equals(pair.Key, context.Request.Host.Host, StringComparison.OrdinalIgnoreCase)).Value;
                if (string.IsNullOrWhiteSpace(urlFormat))
                    urlFormat = $"{context.Request.Scheme}://{context.Request.Host}/ios/cdn/{{o}}";
            }
            else
            {
                urlFormat = options.Value.OctoCdnUrlFormat;
                if (string.IsNullOrWhiteSpace(urlFormat))
                {
                    var hostFormat = options.Value.OctoCdnUrlFormatsByHost.FirstOrDefault(pair =>
                        string.Equals(pair.Key, context.Request.Host.Host, StringComparison.OrdinalIgnoreCase)).Value;
                    urlFormat = string.IsNullOrWhiteSpace(hostFormat)
                        ? $"{context.Request.Scheme}://{context.Request.Host}/cdn/{{o}}"
                        : hostFormat;
                }
            }
            body = OctoDatabaseUrl.Rewrite(body, urlFormat);
        }
        return new LocalFixtureResult(body, fixture.ContentType, fixture.StatusCode);
    });

app.Run();

public partial class Program;

/// <summary>Replaces the top-level string field 5 (urlFormat) of an Octo.Proto.Database message.</summary>
public static class OctoDatabaseUrl
{
    public static byte[] Rewrite(byte[] message, string urlFormat)
    {
        var output = new List<byte>(message.Length + 64);
        var i = 0;
        while (i < message.Length)
        {
            var start = i;
            if (!TryReadVarint(message, ref i, out var key)) return message;
            var field = (int)(key >> 3);
            var wireType = (int)(key & 7);
            switch (wireType)
            {
                case 0: if (!TryReadVarint(message, ref i, out _)) return message; break;
                case 1: i += 8; break;
                case 5: i += 4; break;
                case 2:
                    if (!TryReadVarint(message, ref i, out var length)) return message;
                    i += (int)length;
                    break;
                default: return message; // unknown wire type: leave the message untouched
            }
            if (i > message.Length) return message;
            if (field != 5) output.AddRange(message[start..i]);
        }
        var text = System.Text.Encoding.UTF8.GetBytes(urlFormat);
        output.Add((5 << 3) | 2);
        WriteVarint(output, (ulong)text.Length);
        output.AddRange(text);
        return output.ToArray();
    }

    private static bool TryReadVarint(byte[] data, ref int index, out ulong value)
    {
        value = 0;
        var shift = 0;
        while (index < data.Length && shift < 64)
        {
            var b = data[index++];
            value |= (ulong)(b & 0x7F) << shift;
            if ((b & 0x80) == 0) return true;
            shift += 7;
        }
        return false;
    }

    private static void WriteVarint(List<byte> output, ulong value)
    {
        while (value >= 0x80) { output.Add((byte)(value | 0x80)); value >>= 7; }
        output.Add((byte)value);
    }
}
