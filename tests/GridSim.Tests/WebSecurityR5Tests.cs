using System.Net;
using System.Runtime.Versioning;
using System.Security.Claims;
using System.Text.RegularExpressions;
using GridSim.Web.Site;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using WebSite.Data.Sso;
using Xunit;

namespace GridSim.Tests;

/// <summary>
/// R5 security fixes (November 2026), the web host half: #419 the sign-on landing is bound to the browser that started
/// the flow (login CSRF), #420 sign-out is a POST with an antiforgery token (a GET only shows a confirmation), and #422
/// the key-ring folder is created owner-only off Windows and an unencrypted ring readable by others is named at
/// start-up. Every host is the real GridSim.Web app in memory with its own temporary key folder. Origins are
/// example.org / localhost; no real host, person or secret appears. Every test is new.
/// </summary>
public sealed class WebSecurityR5Tests
{
    private const string Authority = "https://login.example.org";

    private static WebApplicationFactory<Program> Factory(params (string Key, string Value)[] settings)
    {
        string keys = TestTemp.Under("gridsim-r5-keys-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(keys);
        return new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseSetting("Auth:KeysDirectory", keys);
            foreach ((string k, string v) in settings) b.UseSetting(k, v);
        });
    }

    private static HttpClient Client(WebApplicationFactory<Program> f)
        => f.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = false });

    private static ClaimsPrincipal Visitor() => new(new ClaimsIdentity(new[]
    {
        new Claim(ClaimTypes.NameIdentifier, "visitor-id-1"),
        new Claim(ClaimTypes.Name, "visitor-1"),
        new Claim(ClaimTypes.Role, "viewer"),
    }, "test"));

    private static string Ticket(WebApplicationFactory<Program> f)
        => f.Services.GetRequiredService<EstateSsoTickets>().Issue(Visitor(), "http://localhost");

    private static IEnumerable<string> SetCookies(HttpResponseMessage r)
        => r.Headers.TryGetValues("Set-Cookie", out IEnumerable<string>? v) ? v : Array.Empty<string>();

    private static bool SetsAuthCookie(HttpResponseMessage r) =>
        SetCookies(r).Any(s => s.StartsWith(".AspNetCore.Identity.Application=", StringComparison.Ordinal)
                               && !s.StartsWith(".AspNetCore.Identity.Application=;", StringComparison.Ordinal));

    private static bool ClearsAuthCookie(HttpResponseMessage r) =>
        SetCookies(r).Any(s => s.StartsWith(".AspNetCore.Identity.Application=;", StringComparison.Ordinal));

    /// <summary>The "name=value" part of the first Set-Cookie for <paramref name="name"/>, or null.</summary>
    private static string? CookiePair(HttpResponseMessage r, string name)
        => SetCookies(r).Where(s => s.StartsWith(name + "=", StringComparison.Ordinal)).Select(s => s.Split(';')[0]).FirstOrDefault();

    private static HttpRequestMessage Get(string path, string? cookie = null)
    {
        var m = new HttpRequestMessage(HttpMethod.Get, new Uri(path, UriKind.Relative));
        if (cookie is not null) m.Headers.Add("Cookie", cookie);
        return m;
    }

    // ------------------------------------------------------------------------------------------------------------
    // #419: login CSRF. The landing is bound to a state cookie set by this app.
    // ------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task R5_419_an_unsolicited_ticket_does_not_sign_in_and_restarts_the_flow_at_the_authority()
    {
        // The hole: a page elsewhere could send a visitor to /sso/land with the ATTACKER's ticket and sign the visitor in
        // as the attacker. A ticket that arrives without this browser's state is now never used: the flow restarts at
        // the authority, which gives a visitor signed in there their own ticket.
        await using var f = Factory(("Sso:Enabled", "true"), ("Sso:Authority", Authority));
        using HttpClient c = Client(f);
        using HttpResponseMessage r = await c.SendAsync(Get($"/sso/land?t={Uri.EscapeDataString(Ticket(f))}&r=%2Fafter"));

        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        Assert.False(SetsAuthCookie(r), "an unsolicited ticket must not sign anyone in");
        string location = r.Headers.Location!.OriginalString;
        Assert.StartsWith(Authority + "/sso/bridge?to=", location, StringComparison.Ordinal);
        string? state = CookiePair(r, EstateSso.StateCookieName(https: false));
        Assert.NotNull(state);
        string nonce = state!.Split('=', 2)[1];
        Assert.Matches("^[0-9a-f]{32}$", nonce);
        // The return address carries the same nonce, and the original target survives the round trip.
        string to = Uri.UnescapeDataString(Regex.Match(location, "to=([^&]*)").Groups[1].Value);
        Assert.Equal($"http://localhost/sso/land?s={nonce}", to);
        Assert.Equal("/after", Uri.UnescapeDataString(Regex.Match(location, "[?&]r=([^&]*)").Groups[1].Value));
        string raw = SetCookies(r).First(s => s.StartsWith(EstateSso.StateCookieName(false) + "=", StringComparison.Ordinal));
        Assert.Contains("httponly", raw, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=lax", raw, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task R5_419_a_ticket_with_this_browsers_state_signs_in_once_and_clears_the_state()
    {
        await using var f = Factory(("Sso:Enabled", "true"), ("Sso:Authority", Authority));
        using HttpClient c = Client(f);
        using HttpResponseMessage start = await c.SendAsync(Get($"/sso/land?t={Uri.EscapeDataString(Ticket(f))}&r=%2Fafter"));
        string state = CookiePair(start, EstateSso.StateCookieName(false))!;
        string nonce = state.Split('=', 2)[1];

        using HttpResponseMessage land = await c.SendAsync(Get($"/sso/land?s={nonce}&t={Uri.EscapeDataString(Ticket(f))}&r=%2Fafter", state));
        Assert.Equal(HttpStatusCode.Redirect, land.StatusCode);
        Assert.Equal("/after", land.Headers.Location?.OriginalString);
        Assert.True(SetsAuthCookie(land), "the visitor's own ticket, with the state this browser holds, signs in");
        Assert.Contains(SetCookies(land), s => s.StartsWith(EstateSso.StateCookieName(false) + "=;", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false)]   // the attacker's link names a state, the visitor's browser holds none
    [InlineData(true)]    // the browser holds a state, but not the one in the link
    public async Task R5_419_a_state_that_does_not_match_this_browser_is_refused(bool browserHoldsAnotherState)
    {
        await using var f = Factory(("Sso:Enabled", "true"), ("Sso:Authority", Authority));
        using HttpClient c = Client(f);
        string? cookie = browserHoldsAnotherState ? $"{EstateSso.StateCookieName(false)}={new string('b', 32)}" : null;
        using HttpResponseMessage land = await c.SendAsync(Get($"/sso/land?s={new string('a', 32)}&t={Uri.EscapeDataString(Ticket(f))}&r=%2Fafter", cookie));
        Assert.Equal(HttpStatusCode.Redirect, land.StatusCode);
        Assert.Equal("/", land.Headers.Location?.OriginalString);
        Assert.False(SetsAuthCookie(land));
    }

    // ------------------------------------------------------------------------------------------------------------
    // #420: sign-out is a POST with an antiforgery token.
    // ------------------------------------------------------------------------------------------------------------

    /// <summary>Sign a visitor in through /sso/land (no authority configured, so the landing needs no state) and return
    /// the "name=value" of the sign-in cookie.</summary>
    private static async Task<string> SignIn(WebApplicationFactory<Program> f, HttpClient c)
    {
        using HttpResponseMessage land = await c.SendAsync(Get($"/sso/land?t={Uri.EscapeDataString(Ticket(f))}&r=%2F"));
        Assert.True(SetsAuthCookie(land));
        return CookiePair(land, ".AspNetCore.Identity.Application")!;
    }

    [Fact]
    public async Task R5_420_a_get_of_logout_does_not_sign_out_and_shows_a_confirmation_form()
    {
        // The hole: GET /sso/logout signed the visitor out, so an image or link on any page could do it.
        await using var f = Factory(("Sso:Enabled", "true"));
        using HttpClient c = Client(f);
        string auth = await SignIn(f, c);
        using HttpResponseMessage r = await c.SendAsync(Get("/sso/logout", auth));
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.False(ClearsAuthCookie(r), "a GET must not sign out");
        string body = await r.Content.ReadAsStringAsync();
        Assert.Contains("method=\"post\"", body, StringComparison.Ordinal);
        Assert.Contains("action=\"/sso/logout\"", body, StringComparison.Ordinal);
        Assert.Contains("name=\"__RequestVerificationToken\"", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task R5_420_a_get_of_logout_when_not_signed_in_still_redirects_home()
    {
        // Old links and bookmarks keep working: nothing to sign out of, so home, as before.
        await using var f = Factory(("Sso:Enabled", "true"));
        using HttpClient c = Client(f);
        using HttpResponseMessage r = await c.SendAsync(Get("/sso/logout"));
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        Assert.Equal("/", r.Headers.Location?.OriginalString);
    }

    [Fact]
    public async Task R5_420_a_post_without_a_valid_antiforgery_token_is_refused_and_signs_nobody_out()
    {
        await using var f = Factory(("Sso:Enabled", "true"));
        using HttpClient c = Client(f);
        string auth = await SignIn(f, c);
        using var post = new HttpRequestMessage(HttpMethod.Post, new Uri("/sso/logout", UriKind.Relative))
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = "forged" }),
        };
        post.Headers.Add("Cookie", auth);
        using HttpResponseMessage r = await c.SendAsync(post);
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.False(ClearsAuthCookie(r));
    }

    [Fact]
    public async Task R5_420_a_post_with_the_confirmation_forms_token_signs_out()
    {
        await using var f = Factory(("Sso:Enabled", "true"));
        using HttpClient c = Client(f);
        string auth = await SignIn(f, c);
        using HttpResponseMessage page = await c.SendAsync(Get("/sso/logout", auth));
        string body = await page.Content.ReadAsStringAsync();
        string token = WebUtility.HtmlDecode(Regex.Match(body, "name=\"__RequestVerificationToken\" value=\"([^\"]*)\"").Groups[1].Value);
        Assert.NotEmpty(token);
        string antiforgery = SetCookies(page).Where(s => s.StartsWith(".AspNetCore.Antiforgery.", StringComparison.Ordinal))
            .Select(s => s.Split(';')[0]).Single();

        using var post = new HttpRequestMessage(HttpMethod.Post, new Uri("/sso/logout", UriKind.Relative))
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = token }),
        };
        post.Headers.Add("Cookie", $"{auth}; {antiforgery}");
        using HttpResponseMessage r = await c.SendAsync(post);
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        Assert.Equal("/", r.Headers.Location?.OriginalString);
        Assert.True(ClearsAuthCookie(r), "the confirmed POST signs the visitor out");
    }

    [Fact]
    public async Task R5_420_logout_answers_404_both_ways_when_sign_on_is_off()
    {
        await using var f = Factory();
        using HttpClient c = Client(f);
        using HttpResponseMessage get = await c.SendAsync(Get("/sso/logout"));
        Assert.Equal(HttpStatusCode.NotFound, get.StatusCode);
        using HttpResponseMessage post = await c.PostAsync(new Uri("/sso/logout", UriKind.Relative), new FormUrlEncodedContent(new Dictionary<string, string>()));
        Assert.Equal(HttpStatusCode.NotFound, post.StatusCode);
    }

    // ------------------------------------------------------------------------------------------------------------
    // #422: the key-ring folder off Windows.
    // ------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, false)]
    [InlineData(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute, true)]
    [InlineData(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute, true)]
    public void R5_422_an_unencrypted_ring_in_a_folder_others_can_read_is_named(UnixFileMode mode, bool named)
    {
        string? warning = KeyRingProtection.FolderAccessWarning("/srv/keys", mode, KeyRingProtection.Protector.None);
        Assert.Equal(named, warning is not null);
        if (warning is not null)
        {
            Assert.Contains("/srv/keys", warning, StringComparison.Ordinal);
            Assert.Contains("chmod 700", warning, StringComparison.Ordinal);
            Assert.Contains(KeyRingProtection.CertificatePathSetting, warning, StringComparison.Ordinal);
        }
        // An encrypted ring is not named, whoever can read the folder: the keys in it are useless without the protector.
        Assert.Null(KeyRingProtection.FolderAccessWarning("/srv/keys", mode, KeyRingProtection.Protector.Certificate));
    }

    [UnixFact("owner-only folder modes exist only on Linux and macOS")]
    [UnsupportedOSPlatform("windows")]
    public void R5_422_a_key_folder_the_host_creates_is_owner_only()
    {
        string keys = TestTemp.Under("gridsim-r5-newkeys-" + Guid.NewGuid().ToString("N"));
        Assert.False(Directory.Exists(keys));
        KeyRingProtection.EnsureKeysDirectory(keys);
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(keys));
    }

    [UnixFact("existing folder modes are a Linux and macOS concern")]
    [UnsupportedOSPlatform("windows")]
    public void R5_422_an_existing_key_folder_keeps_its_mode()
    {
        // A shared estate ring that other accounts read must keep working: the host never tightens a folder it did not
        // create (it names it at start-up instead).
        string keys = TestTemp.Under("gridsim-r5-oldkeys-" + Guid.NewGuid().ToString("N"));
        UnixFileMode shared = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute;
        Directory.CreateDirectory(keys, shared);
        File.SetUnixFileMode(keys, shared);
        KeyRingProtection.EnsureKeysDirectory(keys);
        Assert.Equal(shared, File.GetUnixFileMode(keys));
    }

    [Fact]
    public void R5_422_ensure_keys_directory_creates_the_folder_on_every_platform()
    {
        string keys = TestTemp.Under("gridsim-r5-anykeys-" + Guid.NewGuid().ToString("N"));
        KeyRingProtection.EnsureKeysDirectory(keys);
        Assert.True(Directory.Exists(keys));
        KeyRingProtection.EnsureKeysDirectory(keys);   // idempotent
        Assert.True(Directory.Exists(keys));
    }
}
