using System.Net;
using Wrenchwell.Modules.Identity;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Usability;

/// <summary>
/// UX1 Round B, contract B (UI Standard v2 rules 10.7 and 10.9; Orchestrator ruling 4): a password sign-in that answers
/// mfa_enrolment_required also sets the ww_enrol cookie (the same stateless ticket; HttpOnly, SameSite=Strict,
/// Path=/api/v1/auth/mfa/enrol; since F24 a session cookie); GET /auth/mfa/enrol/pending tells the first-time setup page
/// whether step 2 can resume (never whose); since F24 (CSE-UX1-01) enrol/start and enrol/confirm take the ticket from the
/// body only - the cookie alone is refused, so resuming after a refresh needs the password again; a successful confirm
/// clears the cookie and the ticket is single use; sign-out and a new password sign-in clear it; the ticket is never logged.
/// All calls go to the R6 host (captured logs). The people are fresh users with a password and no authenticator factor.
/// </summary>
/// <remarks>
/// contract assumptions: the cookie value, URL-decoded, equals the ticket in the sign-in body; the test host runs with
/// secure cookies off, so the Secure flag is not asserted here; a used ticket in the cookie also makes /pending answer
/// false; a refused reuse answers 401 or 422 (the contract allows either).
/// </remarks>
public sealed class EnrolmentTicketCookieTests(TestDatabase fx)
{
    private const string SignIn = "/api/v1/auth/sign-in";
    private const string Pending = "/api/v1/auth/mfa/enrol/pending";
    private const string Start = "/api/v1/auth/mfa/enrol/start";
    private const string Confirm = "/api/v1/auth/mfa/enrol/confirm";

    private sealed record Signed(CookieJarClient Jar, string Email, string Ticket, string SetCookie, HttpResponseMessage Response);

    private async Task<Signed> PasswordSignInAsync(ApprovalOrg o, string name, CookieJarClient? jar = null)
    {
        var (_, email) = await UxB.UnenrolledPersonAsync(fx, o, name, BaselineRoles.Technician);
        jar ??= new CookieJarClient(R6.Host(fx));
        var res = await jar.PostAsync(SignIn, new { organization = o.Org.Code, email, password = fx.Password });
        var body = await CookieJarClient.JsonAsync(res);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal("mfa_enrolment_required", (string?)body["status"]);
        var cookies = UxB.SetCookies(res, UxB.EnrolCookie);
        Assert.True(cookies.Count == 1, $"sign-in answering mfa_enrolment_required must set exactly one {UxB.EnrolCookie} cookie, got {cookies.Count}");
        return new Signed(jar, email, (string)body["ticket"]!, cookies[0], res);
    }

    // Developer, UX1 F24 (CSE-UX1-01, 2026-11-01): the ticket travels in the body only (the page that just signed in with
    // the password); the cookie alone never starts or confirms an enrolment (see Enrol_GivenCookieOnly_...Refused)
    private static async Task<(string EnrolmentId, byte[] Secret)> StartWithTicketAsync(CookieJarClient jar, string ticket)
    {
        var res = await jar.PostAsync(Start, new { ticket });
        var body = await CookieJarClient.JsonAsync(res);
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"enrol/start with the body ticket: expected 200, got {(int)res.StatusCode}: {body.ToJsonString()}");
        var secret = Base32.Decode(((string)body["manualKey"]!).Replace(" ", string.Empty, StringComparison.Ordinal));
        return ((string)body["enrolmentId"]!, secret);
    }

    private static string CodeNow(byte[] secret) => Totp.Code(secret, Totp.StepAt(DateTimeOffset.UtcNow));

    /// <summary>A full enrolment through the cookie (sign-in, start, confirm); returns the confirm response.</summary>
    private static async Task<HttpResponseMessage> EnrolWithTicketAsync(CookieJarClient jar, string ticket)
    {
        var (enrolmentId, secret) = await StartWithTicketAsync(jar, ticket);
        return await jar.PostAsync(Confirm, new { ticket, enrolmentId, code = CodeNow(secret) });
    }

    private static void AssertRefused(HttpResponseMessage res, string what) =>
        Assert.True(res.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.UnprocessableEntity,
            $"{what}: expected 401 or 422, got {(int)res.StatusCode}");

    [Fact] // contract B: the cookie is ww_enrol = the ticket, HttpOnly, SameSite=Strict, Path=/api/v1/auth/mfa/enrol, Max-Age about 600
    public async Task SignIn_GivenPersonWithoutFactor_WhenPasswordAccepted_ThenEnrolCookieWithStrictAttributes()
    {
        var o = await R2.OrgAsync(fx, "ux1b-enrol-attr");
        var s = await PasswordSignInAsync(o, "Ena Attr");

        Assert.Equal(s.Ticket, UxB.Decoded(UxB.CookieValue(s.SetCookie)));
        Assert.True(UxB.HasFlag(s.SetCookie, "httponly"), $"HttpOnly missing: {s.SetCookie}");
        Assert.Equal("strict", UxB.Attribute(s.SetCookie, "samesite"), ignoreCase: true);
        Assert.Equal(UxB.EnrolPath, UxB.Attribute(s.SetCookie, "path"));
        // F24: a session cookie (no Max-Age, no Expires): it never outlives the browser session
        Assert.Null(UxB.Attribute(s.SetCookie, "max-age"));
        Assert.Null(UxB.Attribute(s.SetCookie, "expires"));
        Assert.Null(UxB.Attribute(s.SetCookie, "domain"));

        // no session cookie yet: the person is not signed in until the authenticator is confirmed
        Assert.False(s.Jar.Cookies.ContainsKey("ww_session"));
    }

    [Fact] // contract B: GET /pending (public) answers pending true + own email with a valid cookie, pending false without one or with a tampered one
    public async Task Pending_GivenCookieOrNot_WhenAsked_ThenTrueWithEmailOnlyForValidTicket()
    {
        var o = await R2.OrgAsync(fx, "ux1b-enrol-pend");
        var s = await PasswordSignInAsync(o, "Pen Ding");

        var yes = await R2.OkJsonAsync(await s.Jar.GetAsync(Pending));
        Assert.True((bool)yes["pending"]!);
        Assert.Null(yes["email"]); // F24: never whose setup is pending

        var none = await R2.OkJsonAsync(await new CookieJarClient(R6.Host(fx)).GetAsync(Pending));
        Assert.False((bool)none["pending"]!);
        Assert.Null((string?)none["email"]);

        var tampered = new CookieJarClient(R6.Host(fx));
        var raw = UxB.CookieValue(s.SetCookie);
        tampered.Cookies[UxB.EnrolCookie] = raw[..^4] + (raw.EndsWith("AAAA", StringComparison.Ordinal) ? "BBBB" : "AAAA");
        var bad = await R2.OkJsonAsync(await tampered.GetAsync(Pending));
        Assert.False((bool)bad["pending"]!);
        Assert.Null((string?)bad["email"]);
    }

    [Fact] // contract B: start with an empty body and confirm without a ticket work from the cookie; confirm returns recovery codes, signs in and clears the cookie (Max-Age 0 or expired, same path)
    public async Task Enrol_GivenBodyTicket_WhenStartAndConfirm_ThenRecoveryCodesSessionAndCookieCleared()
    {
        var o = await R2.OrgAsync(fx, "ux1b-enrol-flow");
        var s = await PasswordSignInAsync(o, "Flo Cookie");

        var res = await EnrolWithTicketAsync(s.Jar, s.Ticket);
        var body = await CookieJarClient.JsonAsync(res);
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"confirm with the cookie: {(int)res.StatusCode} {body.ToJsonString()}");
        Assert.NotEmpty(body["recoveryCodes"]!.AsArray());
        Assert.True((bool)body["signedIn"]!);
        Assert.True(s.Jar.Cookies.ContainsKey("ww_session"), "confirm sets the session cookie");

        var cleared = UxB.SetCookies(res, UxB.EnrolCookie);
        Assert.True(cleared.Count == 1 && UxB.Clears(cleared[0]), $"confirm must clear {UxB.EnrolCookie}: {string.Join(" | ", cleared)}");
        Assert.Equal(UxB.EnrolPath, UxB.Attribute(cleared[0], "path"));
        Assert.False(s.Jar.Cookies.ContainsKey(UxB.EnrolCookie));
        Assert.False((bool)(await R2.OkJsonAsync(await s.Jar.GetAsync(Pending)))["pending"]!);

        // the session works
        await R2.OkJsonAsync(await s.Jar.GetAsync("/api/v1/auth/me"));
    }

    [Fact] // contract B: single use - the old cookie value sent again after a successful confirm is refused for start and for confirm (401/422), and /pending says false
    public async Task Enrol_GivenUsedCookieValue_WhenReplayed_ThenStartAndConfirmRefused()
    {
        var o = await R2.OrgAsync(fx, "ux1b-enrol-replay");
        var s = await PasswordSignInAsync(o, "Rey Play");
        var raw = UxB.CookieValue(s.SetCookie);
        var (enrolmentId, secret) = await StartWithTicketAsync(s.Jar, s.Ticket);
        var ok = await s.Jar.PostAsync(Confirm, new { ticket = s.Ticket, enrolmentId, code = CodeNow(secret) });
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);

        var replay = new CookieJarClient(R6.Host(fx));
        replay.Cookies[UxB.EnrolCookie] = raw;
        AssertRefused(await replay.PostAsync(Start, new { }), "enrol/start with a used ticket cookie");
        AssertRefused(await replay.PostAsync(Confirm, new { enrolmentId, code = CodeNow(secret) }), "enrol/confirm with a used ticket cookie");
        AssertRefused(await replay.PostAsync(Start, new { ticket = raw }), "enrol/start with the used ticket in the body");
        Assert.False(replay.Cookies.ContainsKey("ww_session"), "a replayed ticket never signs anyone in");
        Assert.False((bool)(await R2.OkJsonAsync(await replay.GetAsync(Pending)))["pending"]!);
    }

    [Fact] // Developer, UX1 F24 (CSE-UX1-01): a pending-setup cookie left in a shared browser lets nobody enrol: with the cookie
           // alone (no body ticket) start and confirm are refused and no session is issued
    public async Task Enrol_GivenCookieOnly_WhenStartingOrConfirming_ThenRefused()
    {
        var o = await R2.OrgAsync(fx, "ux1b-enrol-shared");
        var s = await PasswordSignInAsync(o, "Sha Red");
        var next = new CookieJarClient(R6.Host(fx));
        next.Cookies[UxB.EnrolCookie] = UxB.CookieValue(s.SetCookie);
        AssertRefused(await next.PostAsync(Start, new { }), "enrol/start with the cookie only");
        AssertRefused(await next.PostAsync(Confirm, new { enrolmentId = Guid.NewGuid().ToString(), code = "123456" }), "enrol/confirm with the cookie only");
        Assert.False(next.Cookies.ContainsKey("ww_session"));
        Assert.True((bool)(await R2.OkJsonAsync(await next.GetAsync(Pending)))["pending"]!); // it only says a setup is pending
    }

    [Fact] // contract B: start and confirm with neither a body ticket nor a cookie are refused (control: the cookie alone works, see the flow test)
    public async Task Enrol_GivenNoTicketAnywhere_WhenStarting_ThenRefused()
    {
        var jar = new CookieJarClient(R6.Host(fx));
        var res = await jar.PostAsync(Start, new { });
        Assert.True(res.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.UnprocessableEntity or HttpStatusCode.BadRequest,
            $"start without any ticket: expected 400/401/422, got {(int)res.StatusCode}");
        res = await jar.PostAsync(Confirm, new { enrolmentId = Guid.NewGuid().ToString(), code = "123456" });
        Assert.True(res.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.UnprocessableEntity or HttpStatusCode.BadRequest,
            $"confirm without any ticket: expected 400/401/422, got {(int)res.StatusCode}");
    }

    [Fact] // contract B: sign-out clears ww_enrol (a browser holding a session and a pending enrolment of another person)
    public async Task SignOut_GivenEnrolCookie_WhenSigningOut_ThenCookieCleared()
    {
        var o = await R2.OrgAsync(fx, "ux1b-enrol-out");
        var first = await PasswordSignInAsync(o, "Sig Nedin");
        Assert.Equal(HttpStatusCode.OK, (await EnrolWithTicketAsync(first.Jar, first.Ticket)).StatusCode); // the jar now has a session
        var second = await PasswordSignInAsync(o, "Pen Dingtwo", first.Jar);                  // and a pending enrolment cookie
        Assert.True(first.Jar.Cookies.ContainsKey(UxB.EnrolCookie));

        var res = await first.Jar.PostAsync("/api/v1/auth/sign-out", null);
        Assert.True(res.StatusCode is HttpStatusCode.NoContent or HttpStatusCode.OK, $"sign-out: {(int)res.StatusCode}");
        var cleared = UxB.SetCookies(res, UxB.EnrolCookie);
        Assert.True(cleared.Count == 1 && UxB.Clears(cleared[0]), $"sign-out must clear {UxB.EnrolCookie}: {string.Join(" | ", cleared)}");
        Assert.Equal(UxB.EnrolPath, UxB.Attribute(cleared[0], "path"));
        Assert.False((bool)(await R2.OkJsonAsync(await first.Jar.GetAsync(Pending)))["pending"]!);
        Assert.False(string.IsNullOrEmpty(second.Ticket));
    }

    [Fact] // contract B: a new password sign-in clears the cookie (here the second person already has an authenticator: mfa_required, not an enrolment)
    public async Task SignIn_GivenEnrolCookieThenOtherPasswordSignIn_WhenAnswered_ThenCookieCleared()
    {
        var o = await R2.OrgAsync(fx, "ux1b-enrol-new");
        var enrolled = await PasswordSignInAsync(o, "Ena Rolled");
        Assert.Equal(HttpStatusCode.OK, (await EnrolWithTicketAsync(enrolled.Jar, enrolled.Ticket)).StatusCode);

        var pending = await PasswordSignInAsync(o, "Pen Dingthree");
        Assert.True((bool)(await R2.OkJsonAsync(await pending.Jar.GetAsync(Pending)))["pending"]!);

        var res = await pending.Jar.PostAsync(SignIn, new { organization = o.Org.Code, email = enrolled.Email, password = fx.Password });
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal("mfa_required", (string?)(await CookieJarClient.JsonAsync(res))["status"]);
        var cleared = UxB.SetCookies(res, UxB.EnrolCookie);
        Assert.True(cleared.Count == 1 && UxB.Clears(cleared[0]), $"a new password sign-in must clear {UxB.EnrolCookie}: {string.Join(" | ", cleared)}");
        Assert.False((bool)(await R2.OkJsonAsync(await pending.Jar.GetAsync(Pending)))["pending"]!);
    }

    [Fact] // contract B "Never logged": neither the ticket nor the cookie value appears in the API's log output through the whole flow
    public async Task Ticket_GivenWholeFlow_WhenLogged_ThenTicketAbsentFromLogs()
    {
        var o = await R2.OrgAsync(fx, "ux1b-enrol-log");
        var s = await PasswordSignInAsync(o, "Lou Ticket");
        await s.Jar.GetAsync(Pending);
        var (enrolmentId, _) = await StartWithTicketAsync(s.Jar, s.Ticket);
        await s.Jar.PostAsync(Confirm, new { enrolmentId, code = "000000" }); // a wrong code (logged as a failure, never with the ticket)
        var raw = UxB.CookieValue(s.SetCookie);
        var replay = new CookieJarClient(R6.Host(fx));
        replay.Cookies[UxB.EnrolCookie] = raw;
        await replay.GetAsync(Pending);

        Assert.True(s.Ticket.Length >= 16, "setup: the ticket is long enough to search for");
        Assert.DoesNotContain(R6.Logs.Lines, l => l.Contains(s.Ticket, StringComparison.Ordinal));
        Assert.DoesNotContain(R6.Logs.Lines, l => l.Contains(raw, StringComparison.Ordinal));
    }
}
