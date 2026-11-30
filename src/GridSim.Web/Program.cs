using System.Globalization;
using GridSim.Core.Licensing;
using GridSim.Web.Api;
using GridSim.Web.Components;
using GridSim.Web.Model;
using GridSim.Web.Realtime;
using GridSim.Web.Sessions;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Identity;

// GridSim.Web - Blazor Server dashboard + REST/WebSocket API over GridSim.Core.
// The telemetry guard runs before anything else. It exits with code 78 (one line on stderr and the trace log) when the
// build marker is missing, a telemetry assembly is loaded or loads later, or an exporter variable is set; see
// GridSim.Core.Diagnostics.TelemetryGuard. A test runner hosting this app in process is not itself a GridSim assembly,
// so only the app's own assemblies are checked for the marker then.
GridSim.Core.Diagnostics.TelemetryGuard.EnforceAtStartup(
    "GridSim.Web", ["GridSim.Web", "GridSim.Core", "GridSim.Scripting"], foreignEntryAllowed: true);

// Pin InvariantCulture up front for the same reason the CLI does: every number we parse or emit
// (JSON, query strings) must be locale-independent so a comma-decimal host can't mis-read "0.5".
CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

// The telemetry guard's web check, as soon as the configuration can be read and before anything uses it: the
// Content-Security-Policy every answer carries, composed from this configuration exactly as the response-starting
// callback below composes it (the security headers, then the script policy), must keep connect-src 'self', and no
// third-party script origin may be configured (the removed Site analytics settings, or GridSim:ScriptCspSources). Either
// exits with code 78, as does a malformed GridSim:FrameAncestors, GridSim:Hsts or GridSim:ScriptCsp setting (the policy
// cannot be composed; the exit line names the setting).
GridSim.Core.Diagnostics.TelemetryGuard.EnforceWebPolicy("GridSim.Web", () => new GridSim.Core.Diagnostics.TelemetryWebPolicy(
    GridSim.Web.Site.SecurityHeaders.ConnectSrcOf(GridSim.Web.Site.SecurityHeaders.ServedPolicy(builder.Configuration)),
    GridSim.Web.Site.SecurityHeaders.ConfiguredScriptOrigins(builder.Configuration)));

// Public replay-only instance (GridSim:ReplayOnly=true): offer ONLY the raw public-data replay. The solve REST
// API + the sim WebSocket are not mapped, the realtime estimator stays off, and the Blazor UI hides every
// solver/physics surface (Home redirects straight to the raw replay; Dashboard shows only the raw-safe tabs).
bool replayOnly = builder.Configuration.GetValue<bool>("GridSim:ReplayOnly");

// Software licence, resolved once, offline. Precedence: the Licence:Key config value (set as the environment
// variable Licence__Key: ASP.NET Core maps a double underscore to the ':' separator, D-DOC-198), then the
// GRIDSIM_LICENCE environment variable, then %LOCALAPPDATA%\GridSim\licence.gridsim, then the free Personal tier.
// Registered as a singleton so components (footer) and the catalog can read it.
LicenceGate licence = LicenceGate.Resolve(builder.Configuration["Licence:Key"]);
builder.Services.AddSingleton(licence);

// One catalog for the process (filesystem discovery runs once); the session factory is stateless.
// GR-715: GridSim:CaseRoots (GridSim__CaseRoots), when set, limits the search for results/ and gda-out/ to the folders it
// names (read and checked once, here; a folder that does not exist stops start-up naming the setting). Unset: the earlier
// search of the install folder and its ancestors. Either way, a caller below CaseCatalog.PrivateListingRole is not shown
// those folders' models in a listing (/api/cases, the home page).
var catalog = new CaseCatalog(AppContext.BaseDirectory, licence, CaseCatalog.ParseCaseRoots(builder.Configuration[CaseCatalog.CaseRootsSetting]));
// A gda-out/ or results/ folder that could not be read is skipped, not fatal - but say which and why.
foreach (string skipped in catalog.SkippedFolders)
    Console.Error.WriteLine($"GridSim.Web: model scan skipped an unreadable folder: {skipped}");
builder.Services.AddSingleton(catalog);
builder.Services.AddSingleton<SessionManager>();
// Anonymised presence (who's online + the replay time they're viewing) and server CPU/RAM, shared by every
// Blazor circuit and shown in the LIVE tab.
builder.Services.AddSingleton<PresenceService>();

// Non-finite doubles (inf Q-limits, +inf purchased time) must serialize as null on EVERY
// HTTP JSON path, not just /ws/sim - /api/solve 500'd on any model carrying them (GS-H7).
builder.Services.ConfigureHttpJsonOptions(o =>
    o.SerializerOptions.Converters.Add(new NonFiniteDoubleConverter()));

// N086: the deployment's own identity (analytics, share-card metadata, security contact, footer links) comes from the
// Site:* settings, read and checked ONCE here so a malformed value stops start-up with a message naming the setting.
// Nothing configured = a neutral page: no third-party script, no host-specific metadata, security.txt answers 404.
var site = GridSim.Web.Site.SiteSettings.FromConfiguration(builder.Configuration, DateTimeOffset.UtcNow);
builder.Services.AddSingleton(site);

// Bug #170 (SECURITY): the Host names this instance answers (AllowedHosts; default the loopback names only), read and
// checked once here so a malformed value stops start-up naming the setting. The refusal itself is the first middleware
// after the exception handler (below), with a plain-text answer that names the setting. ASP.NET Core's built-in host
// filter reads the same key; it is set to answer everything so that the one GridSim filter (with the clear message)
// decides, instead of a bare 400 from the framework for some names and GridSim's answer for others.
var hostAllow = GridSim.Web.Site.HostAllowList.FromConfiguration(builder.Configuration);
builder.Services.AddSingleton(hostAllow);
builder.Services.PostConfigure<Microsoft.AspNetCore.HostFiltering.HostFilteringOptions>(o => o.AllowedHosts = new List<string> { "*" });
Console.Error.WriteLine($"GridSim.Web: answers the host names {hostAllow.Description}");
if (hostAllow.AllowsAny)
    Console.Error.WriteLine("GridSim.Web: WARNING AllowedHosts=* answers ANY host name, so a DNS-rebinding page can reach this instance; list the real names instead.");

// NCSC CAF B2 (November 2026): role-based access control on the solve surface (POST /api/solve, GET /api/topology, every
// /ws/sim control frame), through Core's RoleGuard (see Site/AccessControl.cs for each surface's band and the default).
// GridSim:AnonymousRole is read and checked HERE, once, before anything else is opened, so a malformed value stops
// start-up naming the setting. Unset, an anonymous caller holds Operator on an instance that answers only loopback names
// (the documented single-user `dotnet run` use keeps working) and Viewer on any instance reachable under another name
// (fail-safe: an unknown caller may read but not solve). The denial recorder is attached below, once the audit log (if
// any) is open; until then this instance carries none.
GridSim.Web.Site.AccessControl accessRoles = GridSim.Web.Site.AccessControl.FromConfiguration(
    builder.Configuration, hostAllow, GridSim.Web.Site.AccessDenialAudit.None);

// GR-218 / GR-221: the resource limits (concurrent solves, solve timeout, /ws/sim step and start rate), read and checked
// HERE, once, so a malformed GridSim:MaxConcurrentSolves, GridSim:SolveTimeoutSeconds, GridSim:WsControlRatePerSecond or
// GridSim:WsControlBurst stops start-up naming the setting. See Site/WebLimits.cs.
GridSim.Web.Site.WebLimits webLimits = GridSim.Web.Site.WebLimits.FromConfiguration(builder.Configuration);
builder.Services.AddSingleton(webLimits);
Console.Error.WriteLine($"GridSim.Web: resource limits: {webLimits.Description}");

// Per-client request limit on /api and /console (GridSim:MaxRequestsPerClientPerMinute; default 600, 0 = off). See Site/ClientRateLimiter.cs.
GridSim.Web.Site.ClientRateLimiter clientRateLimiter = GridSim.Web.Site.ClientRateLimiter.FromConfiguration(builder.Configuration);
builder.Services.AddSingleton(clientRateLimiter);
Console.Error.WriteLine($"GridSim.Web: request limit: {clientRateLimiter.Description}");

// Bug #179 (SECURITY): browser security headers (frame-ancestors / X-Frame-Options, nosniff, Referrer-Policy) and HSTS,
// checked once here (GridSim:FrameAncestors, GridSim:Hsts; see SecurityHeaders).
var securityHeaders = GridSim.Web.Site.SecurityHeaders.FromConfiguration(builder.Configuration);
builder.Services.AddSingleton(securityHeaders);
builder.Services.AddHsts(o =>
{
    // One year, this host only; no includeSubDomains and no preload, which would bind names GridSim does not own.
    o.MaxAge = TimeSpan.FromDays(365);
    o.IncludeSubDomains = false;
    o.Preload = false;
});
Console.Error.WriteLine($"GridSim.Web: security headers {securityHeaders.Description}");
// Opt-in script-src policy (GridSim:ScriptCsp = off | report-only | enforce; default off). See Site/ScriptCspPolicy.cs.
var scriptCsp = GridSim.Web.Site.ScriptCspPolicy.FromConfiguration(builder.Configuration);
Console.Error.WriteLine($"GridSim.Web: script policy: {scriptCsp.Description}");

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

// ---- Shared estate single-sign-on: lightweight CONSUMER (recognise only) ------------------------
// This is a public raw-replay demo with no user store of its own. It joins the estate SSO purely to
// RECOGNISE a visitor who is already signed in on the parent domain - nothing is forced, no login/
// register UI is added, no Identity DB is touched. The estate auth cookie is a self-contained,
// DataProtection-encrypted cookie: to DECRYPT it we only need (1) the SAME key ring, (2) the SAME
// application name and (3) a cookie authentication scheme bound to the SAME cookie name/domain.
// All of this is ADDITIVE - every page stays fully accessible anonymously.
//
// KeysDirectory MUST point at the shared estate key ring on the host (the same folder the estate's login site
// persists) for decryption to succeed; if it is unset we fall back to a local dir, which simply means
// the estate cookie won't decrypt and every visitor is treated as anonymous - the app still runs.
// N087: the application name is a deployment setting. Unset, it is the neutral product name (SiteSettings.
// DefaultApplicationName, "GridSim"); before N087 the code fell back to one specific estate's name, so every
// deployment silently shared that estate's cookie-protection purpose. An estate deployment sets Auth__ApplicationName.
var authAppName = builder.Configuration["Auth:ApplicationName"];
if (string.IsNullOrWhiteSpace(authAppName)) authAppName = GridSim.Web.Site.SiteSettings.DefaultApplicationName;
var authKeysDir = builder.Configuration["Auth:KeysDirectory"];
if (string.IsNullOrWhiteSpace(authKeysDir))
    authKeysDir = Path.Combine(builder.Environment.ContentRootPath, "App_Data", "keys");
// R5 (#422): a key folder created here is owner-only off Windows; an existing one keeps its mode (see below).
GridSim.Web.Site.KeyRingProtection.EnsureKeysDirectory(authKeysDir);
// D-DOC-064: the key ring is encrypted at rest with the platform's protector (DPAPI on Windows, a certificate where
// Auth:KeyCertificatePath is set), chosen by Auth:KeyProtection and checked here, before anything else is built, so a
// setting that cannot be honoured stops start-up naming itself. See Site/KeyRingProtection.cs for every mode.
// GR-719: the two key-ring certificate passwords are looked up once, here, in every mode (not only where the chosen mode
// reads them), so a secret given under BOTH environment spellings stops start-up with the refusal naming both variables.
GridSim.Core.Security.ISecretStore startupSecrets = WebSecretStore(builder.Configuration);
_ = GridSim.Core.Security.SecretStoreExtensions.Get(startupSecrets, GridSim.Web.Site.KeyRingProtection.CertificatePasswordSetting);
_ = GridSim.Core.Security.SecretStoreExtensions.Get(startupSecrets, GridSim.Web.Site.KeyRingProtection.PreviousCertificatePasswordSetting);
GridSim.Web.Site.KeyRingProtection.Plan keyPlan =
    GridSim.Web.Site.KeyRingProtection.Resolve(builder.Configuration, OperatingSystem.IsWindows(), startupSecrets);
GridSim.Web.Site.KeyRingProtection.RequireEncryptedIfAsked(builder.Configuration, keyPlan);   // Auth:RequireKeyProtection (opt-in)
Console.Error.WriteLine(keyPlan.LogLine);
// R5 (#422): an unencrypted ring in a folder other accounts can enter is named, with the fix.
if (GridSim.Web.Site.KeyRingProtection.FolderAccessWarningFor(authKeysDir, keyPlan) is { } keyFolderWarning)
    Console.Error.WriteLine(keyFolderWarning);
IDataProtectionBuilder dataProtection = builder.Services.AddDataProtection()
    .PersistKeysToFileSystem(new DirectoryInfo(authKeysDir))
    .SetApplicationName(authAppName);
GridSim.Web.Site.KeyRingProtection.Apply(dataProtection, keyPlan);

// GR-732: fail loud at start-up on a malformed Auth:SlidingHours / Auth:AbsoluteDays.
GridSim.Web.Site.SessionCookieSettings sessionCookie = GridSim.Web.Site.SessionCookieSettings.Read(builder.Configuration);
builder.Services.AddAuthentication(IdentityConstants.ApplicationScheme)
    .AddCookie(IdentityConstants.ApplicationScheme, options =>
    {
        var cookieName = builder.Configuration["Auth:CookieName"];
        options.Cookie.Name = string.IsNullOrWhiteSpace(cookieName)
            ? ".AspNetCore.Identity.Application"
            : cookieName;

        var cookieDomain = builder.Configuration["Auth:CookieDomain"];
        if (!string.IsNullOrWhiteSpace(cookieDomain)) options.Cookie.Domain = cookieDomain;

        options.Cookie.SameSite = SameSiteMode.Lax;
        // GR-733 (October 2026): with sign-on on, the sign-in cookie is ALWAYS Secure. It used to follow the request
        // scheme (SameAsRequest), so behind a proxy that does not send X-Forwarded-Proto (or one GridSim:TrustedProxies
        // does not trust) the estate sign-in cookie went out without Secure and could be sent over plain http. Sign-on
        // is documented as HTTPS-only, so nothing valid changes; with sign-on off this app issues no sign-in cookie of
        // its own and the policy stays as it was.
        options.Cookie.SecurePolicy = builder.Configuration.GetValue<bool>("Sso:Enabled")
            ? CookieSecurePolicy.Always
            : CookieSecurePolicy.SameAsRequest;
        options.SlidingExpiration = true;
        // GR-732: the idle window (Auth:SlidingHours, default 8) and the absolute cap from sign-in (Auth:AbsoluteDays,
        // default 14), read and checked once above. The cap is enforced from a sign-in time stored inside the cookie,
        // because a sliding renewal moves IssuedUtc.
        options.ExpireTimeSpan = sessionCookie.Sliding;
        options.Events.OnValidatePrincipal = ctx =>
            GridSim.Web.Site.SessionCookieSettings.ValidateAsync(ctx, sessionCookie.Absolute, TimeProvider.System);
        // Demo app: never bounce anyone to a login form - an unauthenticated visitor is simply anonymous.
        // D-DOC-170: this app serves no login or access-denied page, so a challenge must not redirect to the cookie
        // handler's defaults (/Account/Login, /Account/AccessDenied), which answered "Nothing at this address". A
        // challenge here answers 401 and a forbid 403, with no redirect. An SSO client (Sso:Enabled with an Authority)
        // replaces the login answer with the redirect to the authority's /sso/bridge (EstateSso.AddEstateSso, which
        // configures these options after this block).
        options.Events.OnRedirectToLogin = ctx =>
        {
            ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return Task.CompletedTask;
        };
        options.Events.OnRedirectToAccessDenied = ctx =>
        {
            ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
            return Task.CompletedTask;
        };
    });

// D-DOC-170: GridSim is never the SSO AUTHORITY. The authority's /sso/bridge challenges a visitor who is not signed in,
// and this app has no login page to send them to, so Sso:IsAuthority=true could only ever produce a dead end. Refused at
// start-up with the reason, rather than discovered by the first visitor. (The shared EstateSso code keeps its authority
// branch for the estate's own login site.)
if (builder.Configuration.GetValue<bool>("Sso:Enabled") && builder.Configuration.GetValue<bool>("Sso:IsAuthority"))
    throw new InvalidOperationException(
        "GridSim.Web: configuration setting Sso:IsAuthority=true is not supported: GridSim has no login page, so it cannot mint SSO tickets. Point Sso:Authority at the estate's login site instead.");

// D-DOC-171: Sso:PublicOrigin, when set, must be a bare http(s) origin; checked here so a typo stops start-up.
WebSite.Data.Sso.EstateSso.ValidatePublicOrigin(builder.Configuration["Sso:PublicOrigin"]);

// ---- Cross-domain SSO (client): federate login to the estate authority; host-only session. ----
WebSite.Data.Sso.EstateSso.AddEstateSso(builder.Services, builder.Configuration);

builder.Services.AddAuthorization();
// GR-235: the dashboard reads the caller's remote address through this, to count its sessions against the per-client quota.
builder.Services.AddHttpContextAccessor();
builder.Services.AddCascadingAuthenticationState();

// The resident real-time estimator runs only when explicitly enabled (Realtime:Enabled=true) with a case
// and a measurement-window directory - it streams replayed/permitted-age history through the guarded engine.
// Default off keeps the app's behaviour unchanged.
// D-DOC-060 (October 2026): the web host's audit log. Audit:LogPath (environment variable Audit__LogPath) names the
// tamper-evident log (gridsim-audit/1) the resident estimator records its run in, as `gridsim serve --audit-log` does;
// Audit:AnchorPath (Audit__AnchorPath) optionally keeps its anchor elsewhere (default <log>.anchor, D-DOC-062). The
// resident estimator is the only part of the host that produces evidence (estimates from recorded windows); the
// dashboard's live sessions and POST /api/solve are model solves, which the CLI does not audit either. A log path on
// a host that runs no resident estimator is refused at start-up, naming the settings, rather than ignored: nobody may
// believe a run was logged when it was not (the CLI refuses --audit-log on an unaudited verb for the same reason).
string? auditLogPath = builder.Configuration["Audit:LogPath"];
string? auditAnchorPath = builder.Configuration["Audit:AnchorPath"];
// NCSC CAF C1 wiring, as the CLI's flags (each only with Audit:LogPath; a value without the log stops start-up):
//   Audit:ForwardPath                 every entry also appended as a JSON line to this file (SIEM input / WORM copy)
//   Audit:IncidentLogPath             security events raised as incidents (single significant events and bursts)
//   Audit:AnchorSigningKeyPath        PEM ECDSA P-256 PRIVATE key: the anchor is signed after every entry
//   Audit:AnchorVerificationKeyPath   PEM ECDSA P-256 PUBLIC key: the anchor signature must verify at start-up
string?[] auditExtras =
{
    builder.Configuration["Audit:ForwardPath"], builder.Configuration["Audit:IncidentLogPath"],
    builder.Configuration["Audit:AnchorSigningKeyPath"], builder.Configuration["Audit:AnchorVerificationKeyPath"],
};
if (auditExtras.Any(v => !string.IsNullOrWhiteSpace(v)) && string.IsNullOrWhiteSpace(auditLogPath))
    throw new InvalidOperationException(
        "GridSim.Web: an Audit:ForwardPath, Audit:IncidentLogPath, Audit:AnchorSigningKeyPath or Audit:AnchorVerificationKeyPath "
        + "setting is set but Audit:LogPath is not; they all act on the audit log. Set Audit:LogPath too, or remove them.");
bool realtimeEnabled = !replayOnly && builder.Configuration.GetValue<bool>("Realtime:Enabled");
if (!string.IsNullOrWhiteSpace(auditAnchorPath) && string.IsNullOrWhiteSpace(auditLogPath))
    throw new InvalidOperationException(
        "GridSim.Web: configuration setting Audit:AnchorPath is set but Audit:LogPath is not; the anchor belongs to a log. "
        + "Set Audit:LogPath too, or remove Audit:AnchorPath.");
// 2.1.074 RC-4-Fixes: a host with no resident estimator may still keep an audit log. It holds no run, so it records the
// access denials the host makes (one AccessDenied entry each; see AccessDenialAudit) and any bridge reconnect events.
// Start-up checks the log's folder and builds the sinks and keys now, so a bad path or key stops the host naming the setting.
GridSim.Core.Diagnostics.AuditRecorderOptions? ownAuditOptions = null;
if (!string.IsNullOrWhiteSpace(auditLogPath) && !realtimeEnabled)
{
    string? ownDir = Path.GetDirectoryName(Path.GetFullPath(auditLogPath));
    if (ownDir is null || !Directory.Exists(ownDir))
        throw new InvalidOperationException(
            $"GridSim.Web: configuration setting Audit:LogPath ('{auditLogPath}') names a log whose folder does not exist. Create the folder or change the setting.");
    try { ownAuditOptions = BuildAuditOptions(builder.Configuration); }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
    {
        throw new InvalidOperationException($"GridSim.Web: the audit log settings under Audit: could not be read: {ex.Message}", ex);
    }
}

// CAF-9 / gap B2 (D1 distrusted-source containment): Realtime:DistrustedSources (environment variable
// Realtime__DistrustedSources) names, comma-separated, the measurement sources the resident estimator distrusts: their
// rows in every window are demoted to pseudo-measurements and left out of the chi-square redundancy, and the run records
// one DistrustedSource security event per source in the audit log (RealtimeEstimatorHostedService). It is read and
// validated ONCE, here, and every mistake stops start-up naming the setting (fail loud, never ignored):
//   * a malformed value (an empty item, a space in a tag, a reserved tag, a repeat): DistrustedSourceSetting.Parse;
//   * the list given as a configuration array (Realtime:DistrustedSources:0 ...), which a plain read would not see and
//     so would silently distrust nothing;
//   * the setting on a host that runs no resident estimator, where it would contain nothing.
// Absent (the default): null, and the resident estimator runs exactly as before.
GridSim.Core.Estimation.DistrustedSources? realtimeDistrust = null;
{
    const string distrustSetting = GridSim.Core.Estimation.DistrustedSourceSetting.WebSetting;
    string? distrustRaw = builder.Configuration[distrustSetting];
    if (builder.Configuration.GetSection(distrustSetting).GetChildren().Any())
        throw new InvalidOperationException(
            $"GridSim.Web: configuration setting {distrustSetting} is given as a list; give it as one comma-separated value "
            + "(for example \"scada,pmu\", or the environment variable Realtime__DistrustedSources=scada,pmu).");
    if (distrustRaw is not null)
    {
        if (!realtimeEnabled)
            throw new InvalidOperationException(
                $"GridSim.Web: configuration setting {distrustSetting} is set, but this host runs no resident estimator "
                + (replayOnly ? "(GridSim:ReplayOnly=true)" : "(Realtime:Enabled is not true)")
                + ", so it would contain nothing. Enable the resident estimator, or remove the setting.");
        try { realtimeDistrust = GridSim.Core.Estimation.DistrustedSourceSetting.Parse(distrustRaw, distrustSetting); }
        catch (ArgumentException ex)
        {
            throw new InvalidOperationException($"GridSim.Web: configuration setting {ex.Message}", ex);
        }
    }
}

// D-DOC-060 / B2: the resident estimator's audit recorder and the options it was opened with, kept outside the block so
// the access control below can record denials in the same log (null when there is no Audit:LogPath).
GridSim.Core.Diagnostics.AuditRunRecorder? realtimeAudit = null;
GridSim.Core.Diagnostics.AuditRecorderOptions? realtimeAuditOptions = null;
if (realtimeEnabled)
{
    string caseName = builder.Configuration["Realtime:Case"] ?? "case9";
    string windowsDir = builder.Configuration["Realtime:WindowsDir"] ?? "";
    // D-DOC-153: load the estimator's case HERE, once, and turn a refusal into a start-up message that names the
    // setting. Before, the load ran inside the feed's DI factory when the hosted service started, so a case the licence
    // does not cover surfaced as a raw LicenceException (and an unknown name as a KeyNotFoundException) from deep in
    // host start-up, with nothing saying which setting was wrong. Still fail loud: the host does not start.
    GridSim.Core.Model.GridModel realtimeModel = LoadRealtimeCase(catalog, caseName);
    // GR-242: the estimator reads its windows from this folder. A blank or misspelt setting used to give a run of 0
    // windows that "succeeded" (/api/realtime and /health reported from it, and the audit left the input out); it
    // stops start-up instead, naming the setting. (Checked after the case, so a bad case is still named first.)
    if (string.IsNullOrWhiteSpace(windowsDir) || !Directory.Exists(windowsDir))
        throw new InvalidOperationException(
            "GridSim.Web: configuration setting Realtime:WindowsDir " +
            (string.IsNullOrWhiteSpace(windowsDir) ? "is not set" : $"names '{windowsDir}', which is not a folder") +
            "; the resident estimator reads its measurement windows from it. Point it at the windows folder, or set Realtime:Enabled=false.");
    // D-DOC-060: open (and verify, against its anchor) the audit log NOW, before the host serves anything, so a tampered,
    // truncated, locked or misplaced log stops start-up with a message naming the setting.
    if (!string.IsNullOrWhiteSpace(auditLogPath))
        realtimeAudit = StartRealtimeAudit(auditLogPath, auditAnchorPath, caseName, windowsDir, builder.Configuration, out realtimeAuditOptions);
    builder.Services.AddSingleton<IRealtimeWindowFeed>(_ => new ReplayDirectoryWindowFeed(realtimeModel, windowsDir));
    // Registered as a singleton too, so GET /api/realtime can read its output (R100).
    // CAF-9 / gap B2: options only when Realtime:DistrustedSources is set; otherwise null, exactly as before (the service
    // then uses the default RealtimeEstimatorOptions, whose estimation options name no distrusted source).
    GridSim.Core.Simulation.RealtimeEstimatorOptions? realtimeOptions = realtimeDistrust is null
        ? null
        : new GridSim.Core.Simulation.RealtimeEstimatorOptions
        {
            Estimation = new GridSim.Core.Estimation.EstimationOptions { DistrustedSources = realtimeDistrust },
        };
    if (realtimeDistrust is not null)
        Console.Error.WriteLine("GridSim.Web: resident estimator distrusts source(s) "
            + string.Join(", ", GridSim.Core.Estimation.DistrustedSourceSetting.OrderedSources(realtimeDistrust))
            + $" ({GridSim.Core.Estimation.DistrustedSourceSetting.WebSetting}): their rows are demoted to pseudo-measurements and left out of the chi-square redundancy.");
    builder.Services.AddSingleton(sp => new RealtimeEstimatorHostedService(
        sp.GetRequiredService<IRealtimeWindowFeed>(), options: realtimeOptions, audit: realtimeAudit));
    builder.Services.AddHostedService(sp => sp.GetRequiredService<RealtimeEstimatorHostedService>());
}

// B2 (November 2026): the access control the REST and WebSocket surfaces resolve, now with its denial recorder: the
// resident estimator's audit log when Audit:LogPath is set (one AccessDenied entry per denial, through the same recorder
// and sinks as the estimator's own security events), else the host's own log at Audit:LogPath when there is no resident estimator, otherwise none (a denial is still refused, just not audited).
// Registered on every host, replay-only included, so a surface that asks for it can never find it missing.
GridSim.Web.Site.AccessControl accessControl = new(accessRoles.AnonymousRole, accessRoles.AnonymousRoleIsDefault,
    realtimeAudit is not null
        ? new GridSim.Web.Site.AccessDenialAudit(realtimeAudit, realtimeAuditOptions)
        : ownAuditOptions is not null
            ? new GridSim.Web.Site.AccessDenialAudit(auditLogPath!, auditAnchorPath, ownAuditOptions)
            : GridSim.Web.Site.AccessDenialAudit.None);
builder.Services.AddSingleton(accessControl);
// RC4: the script console (/console). Its role gate and limits are WebScriptConsole's; it uses the catalogue, the access control and the solve limits registered above.
builder.Services.AddSingleton(new GridSim.Web.Site.WebScriptConsole(catalog, accessControl, webLimits));
Console.Error.WriteLine($"GridSim.Web: access control: {accessControl.Description}");
if (accessControl.AnonymousRole > GridSim.Core.Security.OperationRole.Viewer && !hostAllow.LoopbackOnly && !replayOnly)
    Console.Error.WriteLine($"GridSim.Web: WARNING {GridSim.Web.Site.AccessControl.AnonymousRoleSetting}={accessControl.AnonymousRole} lets ANY anonymous caller "
        + "of this instance, which answers more than the loopback names, solve or drive sessions; give callers GridSim.<role> role claims through sign-in instead.");

// D-DOC-225: /api/topology caches a replay run's topology instead of reloading the whole run on every call.
// GR-870: the replay topology cache reuses a run's file fingerprint for a few seconds (see ReplayTopologyCache.StatLifetime).
builder.Services.AddSingleton(new ReplayTopologyCache(ReplayTopologyCache.DefaultStatLifetime, TimeProvider.System));

WebApplication app = builder.Build();

// D-DOC-076: build the session manager now, so a malformed GridSim:MaxSessions stops start-up (naming the setting)
// rather than failing the first visitor's request.
SessionManager sessionManager = app.Services.GetRequiredService<SessionManager>();
// Bridge reconnect attempts and give-ups are security events in the host's audit log (when it keeps one).
if (accessControl.Audit.IsConfigured) sessionManager.SecurityAudit = accessControl.Audit.RecordEvent;

// GR-720 (October 2026): the exception handler is the first middleware, so an exception thrown in any later one (the
// security.txt answer, the replay-only gate, the forwarded-header handling) gets the generic /Error page rather than
// the bare server default. It used to be registered after those three. ASP.NET's own guidance puts error handling
// ahead of the forwarded-headers middleware. Development still shows the developer exception page (the default
// `dotnet run` profile); run production under the Production environment.
if (!app.Environment.IsDevelopment())
    app.UseExceptionHandler("/Error", createScopeForErrors: true);

// Bug #179: every answer (pages, API, static files, errors and the refusals below) carries the browser security
// headers. They are added when the response starts, so a later middleware that ends the request still gets them.
app.Use(async (ctx, next) =>
{
    ctx.Response.OnStarting(() =>
    {
        securityHeaders.Apply(ctx.Response.Headers);
        scriptCsp.Apply(ctx.Response.Headers);
        return Task.CompletedTask;
    });
    await next();
});
if (securityHeaders.Hsts && !app.Environment.IsDevelopment())
    app.UseHsts();

// Bug #170 (SECURITY): refuse a Host this instance was not configured to answer, before security.txt, the replay-only
// gate, any page, the API or the simulation socket. This is what defeats DNS rebinding: the rebound name is not on the
// list. The answer names the setting, so a deployment reached under a public name sees at once what to set.
app.Use(async (ctx, next) =>
{
    string host = ctx.Request.Host.Value ?? "";
    // APP-02: the container health probe is pinned to "Host: localhost" from inside the container. Once AllowedHosts names
    // only the public host that probe would be refused and the instance marked unhealthy. A loopback Host name is therefore
    // answered when the TCP peer is itself loopback and the request carries no proxy header (a request relayed by a
    // reverse proxy has an X-Forwarded-* or Forwarded header). A rebinding page still fails: its Host is the attacker's
    // name, never a loopback name. The list itself (and so LoopbackOnly and the anonymous role) is unchanged.
    bool loopbackProbe = ctx.Connection.RemoteIpAddress is { } peer && System.Net.IPAddress.IsLoopback(peer)
        && GridSim.Web.Site.HostAllowList.IsLoopbackName(host)
        && !ctx.Request.Headers.ContainsKey("X-Forwarded-For")
        && !ctx.Request.Headers.ContainsKey("X-Forwarded-Host")
        && !ctx.Request.Headers.ContainsKey("Forwarded");
    if (!loopbackProbe && !hostAllow.IsAllowed(host))
    {
        ctx.Response.StatusCode = StatusCodes.Status400BadRequest;
        ctx.Response.ContentType = "text/plain; charset=utf-8";
        await Microsoft.AspNetCore.Http.HttpResponseWritingExtensions.WriteAsync(ctx.Response,
            GridSim.Web.Site.HostAllowList.RefusalText(host));
        return;
    }
    await next();
});

// --- security.txt (RFC 9116); served first so auth/setup gates cannot intercept it ---
// N086: the file is a deployment setting (Site:SecurityTxt:Contact / Expires / PreferredLanguages / Comment). With no
// contact configured the path answers 404 here, explicitly, so no later middleware or page route can claim it.
app.Use(async (ctx, next) =>
{
    if (ctx.Request.Path == "/.well-known/security.txt")
    {
        // GR-738: the Expires moment is re-checked on EVERY request (SecurityTxtAt), not only at start-up, so a host that
        // runs past the date answers 404 instead of publishing a stale contact. Start-up still refuses a past expiry.
        string? securityTxtBody = site.SecurityTxtAt(DateTimeOffset.UtcNow);
        if (securityTxtBody is null)
        {
            ctx.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }
        ctx.Response.ContentType = "text/plain; charset=utf-8";
        await Microsoft.AspNetCore.Http.HttpResponseWritingExtensions.WriteAsync(ctx.Response, securityTxtBody);
        return;
    }
    await next();
});

// D-DOC-016 (SECURITY): on a replay-only instance the dashboard route serves ONLY the raw public-data replay. Before,
// replay-only redirected just "/" and left /dashboard/<any case> open, so GET /dashboard/case9 started a LIVE solver
// session (with the AUDIT LOG tab) on a public host. This gate answers 404 for every other /dashboard/<id> before any
// page or session code runs (the same answer the unmapped /api and /ws/sim give). It is the first of two locks:
// SessionManager.Create refuses the same ids too, which also covers a navigation inside an already-open circuit that
// never makes an HTTP request.
if (replayOnly)
{
    app.Use(async (ctx, next) =>
    {
        if (ctx.Request.Path.StartsWithSegments("/dashboard", StringComparison.OrdinalIgnoreCase, out PathString rest))
        {
            // The route's one segment, as the router will see it (PathString is already URL-decoded once).
            string id = (rest.Value ?? "").TrimStart('/');
            // N346: against the replay cases this instance was configured for (GridSim:ReplayCases, default gb-full).
            if (!ctx.RequestServices.GetRequiredService<SessionManager>().IsAllowedHere(id))
            {
                ctx.Response.StatusCode = StatusCodes.Status404NotFound;
                ctx.Response.ContentType = "text/plain; charset=utf-8";
                await Microsoft.AspNetCore.Http.HttpResponseWritingExtensions.WriteAsync(ctx.Response,
                    "Not available: this is a replay-only instance (GridSim:ReplayOnly=true), which offers only the raw public-data replay.");
                return;
            }
        }
        // RC4 R4-10: the workbench is a live model solve too (it runs studies), so a replay-only instance answers 404 for it as well.
        // RC4: the script console runs solves and engines too, so a replay-only instance answers 404 for it as well.
        if (ctx.Request.Path.StartsWithSegments("/workbench", StringComparison.OrdinalIgnoreCase)
            || ctx.Request.Path.StartsWithSegments("/console", StringComparison.OrdinalIgnoreCase))
        {
            ctx.Response.StatusCode = StatusCodes.Status404NotFound;
            ctx.Response.ContentType = "text/plain; charset=utf-8";
            await Microsoft.AspNetCore.Http.HttpResponseWritingExtensions.WriteAsync(ctx.Response,
                "Not available: this is a replay-only instance (GridSim:ReplayOnly=true), which offers only the raw public-data replay.");
            return;
        }
        await next();
    });
}

// Behind nginx (loopback) terminating TLS - honour X-Forwarded-Proto/For so the request is seen as
// https (the SSO cookie itself is always Secure since GR-733). ADDITIVE: harmless for direct/local requests too.
// N226 (October 2026): only from the proxies GridSim:TrustedProxies names (default loopback; Docker Compose sets
// "loopback,private" because the host proxy reaches the container from the bridge gateway). Before N226 both known
// lists were cleared, which believes the headers from ANY caller. A malformed value stops start-up naming the setting.
var trustedProxies = GridSim.Web.Site.TrustedProxies.FromConfiguration(app.Configuration);
var fwd = new ForwardedHeadersOptions
{
    ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto
};
trustedProxies.ApplyTo(fwd);
Console.Error.WriteLine($"GridSim.Web: forwarded headers trusted from {trustedProxies.Description}");
// The loopback anonymous default is decided per request: it holds only for a request that came straight from a loopback peer
// with no proxy header. The fact is read here, before the forwarded-headers middleware rewrites the peer and removes the
// headers, and applied to the user after sign-in has run (below).
const string DirectLoopbackKey = "GridSim.DirectLoopback";
app.Use(async (ctx, next) =>
{
    ctx.Items[DirectLoopbackKey] = GridSim.Web.Site.AccessControl.IsDirectLoopback(ctx.Connection.RemoteIpAddress, ctx.Request.Headers);
    await next();
});
app.UseForwardedHeaders(fwd);

app.UseStaticFiles();

// Recognise the shared estate login cookie (decrypt-only; no forced auth). Placed after static files
// and before antiforgery/endpoints so User is populated for every component that reads it.
app.UseAuthentication();
app.UseAuthorization();
app.Use(async (ctx, next) =>
{
    if (ctx.Items[DirectLoopbackKey] is not true)
        ctx.User = GridSim.Web.Site.AccessControl.MarkNotDirectLoopback(ctx.User);
    await next();
});
// Per-client request limit, after sign-in is read and the forwarded address is applied, so the client is the real caller.
app.Use(async (ctx, next) =>
{
    if (clientRateLimiter.Enabled && GridSim.Web.Site.ClientRateLimiter.Covers(ctx.Request.Path)
        && !clientRateLimiter.TryAcquire(accessControl.ClientKeyFor(ctx.User, ctx.Connection.RemoteIpAddress)))
    {
        ctx.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        ctx.Response.Headers.RetryAfter = clientRateLimiter.RetryAfterSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
        ctx.Response.ContentType = "application/json";
        await ctx.Response.WriteAsync($"{{\"error\":\"Too many requests: this client is limited to {clientRateLimiter.MaxPerMinute} a minute ({GridSim.Web.Site.ClientRateLimiter.Setting}).\"}}");
        return;
    }
    await next();
});

// Serve the git-ignored geography snapshot (DNO/GSP/asset GeoJSON) under /geo when present, so the
// network map's admin-boundary overlays light up. Optional & graceful: if the folder is absent the
// map-geo.js loaders just get 404s and return [] (overlays unavailable), exactly like the WPF app.
string geoDir = Path.GetFullPath(Path.Combine(app.Environment.ContentRootPath, "..", "..", "gda-out", "geo"));
if (Directory.Exists(geoDir))
{
    // GR-708 (October 2026): only GeoJSON is served. ServeUnknownFileTypes used to publish EVERY file of the folder (a
    // stray CSV, a log, an editor backup) as application/geo+json to anonymous visitors. The content-type map now holds
    // just .geojson and .json, and any other extension is a 404, so dropping a file into the folder no longer publishes it.
    // The folder is resolved once, from the content root, and named on stderr so an operator sees what is served.
    var geoTypes = new Microsoft.AspNetCore.StaticFiles.FileExtensionContentTypeProvider();
    geoTypes.Mappings.Clear();
    geoTypes.Mappings[".geojson"] = "application/geo+json";
    geoTypes.Mappings[".json"] = "application/json";
    app.UseStaticFiles(new StaticFileOptions
    {
        FileProvider = new Microsoft.Extensions.FileProviders.PhysicalFileProvider(geoDir),
        RequestPath = "/geo",
        ContentTypeProvider = geoTypes,
        ServeUnknownFileTypes = false,
    });
    Console.Error.WriteLine($"GridSim.Web: /geo serves the .geojson and .json files of {geoDir}");
}

app.UseAntiforgery();

// The solve REST API (incl. POST /api/solve) and the raw sim WebSocket are external-consumer surfaces that drive
// the in-process solver - not offered on a replay-only instance. The Blazor UI drives its own SimSession, so the
// dashboard is unaffected. (Blazor's own SignalR circuit does not need app.UseWebSockets().)
if (!replayOnly)
{
    app.UseWebSockets();
    app.MapGroup("/api").MapGridSimApi();
    // Streaming endpoint for external consumers (the Blazor UI drives its own SimSession in-process).
    app.Map("/ws/sim", (HttpContext ctx, SessionManager manager) => SimWebSocket.HandleAsync(ctx, manager));
}

// CAF A4.b: a running instance states its build identity, SBOM hash and recorded control set. Anonymous, read-only,
// always mapped (even replay-only), so a reviewer can compare a production instance with the published release. Only a
// release build can read compliant; the controls not recorded Achieved are listed.
app.MapGet("/compliance", () =>
{
    GridSim.Core.Diagnostics.SupplyChain.ComplianceAttestation a =
        GridSim.Core.Diagnostics.SupplyChain.ComplianceAttestation.Current;
    return Results.Json(new
    {
        version = a.Version,
        commit = a.Commit,
        buildHash = a.BuildHash,
        sbomSha256 = a.SbomSha256,
        manifestHash = a.ManifestHash,
        releaseBuild = a.IsReleaseBuild,
        // Bug #176: the source-tree state the build stamped (clean, dirty or unknown), and why it is not a release build.
        sourceTree = a.SourceTree,
        notReleaseReason = a.NotReleaseReason,
        inScopeControls = a.InScopeControlCount,
        achievedControls = a.AchievedControlCount,
        compliant = a.IsCompliant,
        notAchieved = GridSim.Core.Diagnostics.SupplyChain.ComplianceManifest.InScope
            .Where(c => c.Status != GridSim.Core.Diagnostics.SupplyChain.ComplianceStatus.Achieved)
            .Select(c => new { id = c.Id, principle = c.Principle, status = c.Status.ToString() })
            .ToArray(),
    });
});

// CAF B5: a liveness and health probe. Always mapped. When the resident estimator is enabled, its own run counters are
// folded against the default service-level objective; a breach answers 503 so an orchestrator can act on it.
app.MapGet("/health", (IServiceProvider sp) =>
{
    // GR-709 (November 2026): the bridge sessions alive now, and how many of them have faulted, are named in every
    // answer. Information only: the status word and the status code below are exactly as before, so one visitor's
    // broken bridge session never makes an orchestrator restart a host that serves everyone else.
    (int bridgeActive, int bridgeFaulted) = (sp.GetService(typeof(SessionManager)) as SessionManager)?.BridgeSessionCounts() ?? (0, 0);
    var bridgeSessions = new { active = bridgeActive, faulted = bridgeFaulted };
    var svc = sp.GetService(typeof(GridSim.Web.Realtime.RealtimeEstimatorHostedService))
        as GridSim.Web.Realtime.RealtimeEstimatorHostedService;
    // No resident estimator configured: a plain liveness answer.
    if (svc is null)
        return Results.Ok(new { status = "ok", version = GridSim.Core.BuildInfo.Version, estimator = "not-configured", bridgeSessions });
    // GR-709 (October 2026): the estimator is configured but has not produced its first summary yet. This used to
    // answer "ok", which read as "checked and fine" although nothing had been checked. It now says "starting" (still
    // 200, so a liveness probe does not restart a host that is merely warming up) until the first summary arrives.
    GridSim.Core.Simulation.RealtimeRunSummary? summary = svc.LastSummary;
    if (summary is null)
        return Results.Ok(new { status = "starting", version = GridSim.Core.BuildInfo.Version, estimator = "starting", bridgeSessions });
    GridSim.Core.Simulation.Health.HealthReport report = new GridSim.Core.Simulation.Health.HealthProbe().Check(summary);
    return Results.Json(new
    {
        status = report.Healthy ? "healthy" : "degraded",
        version = GridSim.Core.BuildInfo.Version,
        convergedFraction = report.ConvergedFraction,
        rejectedFreshFraction = report.RejectedFreshFraction,
        breaches = report.BreachedObjectives,
        estimator = report.Healthy ? "healthy" : "degraded",
        bridgeSessions,
    }, statusCode: report.Healthy ? StatusCodes.Status200OK : StatusCodes.Status503ServiceUnavailable);
});

// Bug #179: Blazor's interactive server render mode writes its own Content-Security-Policy frame-ancestors (default
// 'self') on every page; it is given the configured value so the pages carry the same framing rule as every other answer.
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode(o => o.ContentSecurityFrameAncestorsPolicy = securityHeaders.FrameAncestors);

WebSite.Data.Sso.EstateSso.MapEstateSso(app);

app.Run();

// D-DOC-153: the resident estimator's case, loaded once at start-up. A case the licence does not cover, or a name the
// catalog does not know, stops start-up with one message naming Realtime:Case and the way out.
// D-DOC-060: open the resident estimator's audit log (action web-realtime, provenance DerivedFromRecorded: estimates
// from recorded windows) and add its inputs: the case (its id, or its files' hash) and the window directory (a hash of
// every file's name and bytes). Any refusal stops start-up, naming the setting.
// CAF B3 secrets: Secrets:Directory (Secrets__Directory) names a folder of one-file-per-secret (Docker / Compose secrets
// at /run/secrets, a Kubernetes secret volume, systemd $CREDENTIALS_DIRECTORY). Secrets are looked up there first and in
// the environment second, so a key-ring certificate password need never be in configuration or the environment. A
// directory that does not exist stops start-up naming the setting.
static GridSim.Core.Security.ISecretStore WebSecretStore(IConfiguration config)
{
    string? dir = config["Secrets:Directory"];
    if (string.IsNullOrWhiteSpace(dir)) return GridSim.Core.Security.EnvironmentSecretStore.Instance;
    try
    {
        return new GridSim.Core.Security.CompositeSecretStore(
            new GridSim.Core.Security.DirectorySecretStore(dir), GridSim.Core.Security.EnvironmentSecretStore.Instance);
    }
    catch (DirectoryNotFoundException ex)
    {
        throw new InvalidOperationException($"GridSim.Web: configuration setting Secrets:Directory: {ex.Message}", ex);
    }
}

// B2 (November 2026): the options the log was opened with (sinks, anchor keys) are handed back through
// recorderOptions, so the access control can reopen the same log with the same sinks and keys for a denial that
// arrives after the resident estimator's run has finished and closed it (Site/AccessControl.cs, AccessDenialAudit).
static GridSim.Core.Diagnostics.AuditRecorderOptions BuildAuditOptions(IConfiguration config)
{
        var sinks = new List<GridSim.Core.Diagnostics.IAuditSink>();
        var channels = new List<GridSim.Core.Diagnostics.IDeliveryChannel>();
        if (config["Audit:ForwardPath"] is { Length: > 0 } forwardPath)
        {
            var forward = new GridSim.Core.Diagnostics.JsonLinesAuditSink(forwardPath);
            sinks.Add(forward);
            channels.Add(forward);
        }
        if (config["Audit:IncidentLogPath"] is { Length: > 0 } incidentPath)
        {
            var incidents = new GridSim.Core.Diagnostics.Incident.JsonLinesIncidentSink(incidentPath);
            sinks.AddRange(GridSim.Core.Diagnostics.Incident.IncidentWiring.AuditSinksFor(incidents));
            channels.Add(incidents);
        }
        return new GridSim.Core.Diagnostics.AuditRecorderOptions
        {
            Sinks = sinks,
            DeliveryChannels = channels,
            AnchorSigningKey = config["Audit:AnchorSigningKeyPath"] is { Length: > 0 } signPath
                ? GridSim.Core.Diagnostics.AuditRecorderOptions.LoadKey(signPath, requirePrivate: true) : null,
            AnchorVerificationKey = config["Audit:AnchorVerificationKeyPath"] is { Length: > 0 } verifyPath
                ? GridSim.Core.Diagnostics.AuditRecorderOptions.LoadKey(verifyPath, requirePrivate: false) : null,
        };
}

static GridSim.Core.Diagnostics.AuditRunRecorder StartRealtimeAudit(string logPath, string? anchorPath, string caseName, string windowsDir,
    IConfiguration config, out GridSim.Core.Diagnostics.AuditRecorderOptions recorderOptions)
{
    try
    {
        var options = BuildAuditOptions(config);
        recorderOptions = options;
        GridSim.Core.Diagnostics.AuditRunRecorder audit = GridSim.Core.Diagnostics.AuditRunRecorder.Start(
            logPath, GridSim.Core.Diagnostics.AuditEvent.DefaultActor(), "web-realtime",
            GridSim.Core.Diagnostics.ProvenanceTag.DerivedFromRecorded, string.IsNullOrWhiteSpace(anchorPath) ? null : anchorPath, options);
        if (audit.AnchorWasMissing)
            Console.Error.WriteLine($"GridSim.Web: warning: audit log '{audit.FilePath}' has entries but no anchor file '{audit.AnchorPath}'; "
                + "tail truncation before this run cannot be detected. The anchor is written from this run on.");
        audit.AddInput(GridSim.Core.Diagnostics.AuditRunRecorder.InputForArgument("case", caseName));
        // Bug #175: the windows are recorded as they are consumed (input "windows-consumed", added by the hosted service
        // when the run ends: every estimated file by name and content hash). A hash of the whole folder taken here, once,
        // covered files the feed never reads and missed windows added after start-up. The folder itself is named by
        // its setting, Realtime:WindowsDir, in the configuration.
        _ = windowsDir;
        return audit;
    }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
    {
        throw new InvalidOperationException(
            $"GridSim.Web: configuration setting Audit:LogPath ('{logPath}') could not be opened as the audit log: {ex.Message}", ex);
    }
}

static GridSim.Core.Model.GridModel LoadRealtimeCase(CaseCatalog catalog, string caseName)
{
    try
    {
        return catalog.LoadModel(caseName);
    }
    catch (LicenceException ex)
    {
        throw new InvalidOperationException(
            $"GridSim.Web: configuration setting Realtime:Case names '{caseName}', which this licence does not cover: {ex.Message} "
            + "Choose a case the licence covers, install a licence (Licence:Key), or set Realtime:Enabled=false.", ex);
    }
    catch (KeyNotFoundException ex)
    {
        throw new InvalidOperationException(
            $"GridSim.Web: configuration setting Realtime:Case names '{caseName}', which is not a case this host knows. "
            + "Use a built-in name such as case9, a bundled GB case, or a model folder next to the app; or set Realtime:Enabled=false.", ex);
    }
}
