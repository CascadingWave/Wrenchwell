using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run2;

/// <summary>
/// Run 2 Round A, C-16 (tokens out of URL paths). One-time links carry their token in the fragment
/// (/invitation#&lt;orgIdN&gt;.&lt;token&gt;, /password-reset#&lt;orgIdN&gt;.&lt;token&gt;, /operator/sign-in#setup=&lt;token&gt;),
/// and new public POST endpoints take the token in the JSON body: /auth/invitations/peek|accept,
/// /auth/password-reset/peek|complete, /operator/auth/setup. The old token-in-path endpoints keep working and every
/// answer of theirs carries "Deprecation: true"; the new ones do not. Expired, used and other-organization tokens are all
/// refused with the same generic detail per flow and change nothing. Synthetic data only; no token is printed.
/// </summary>
public sealed class LinkTokenTests(TestDatabase fx)
{
    private const string InvitationDetail = "This invitation is not valid or has expired.";
    private const string ResetDetail = "This reset link is not valid, was already used or has expired.";

    private ApiClient Anonymous() => new(fx.Api);

    private static string Short() => Guid.NewGuid().ToString("N")[..8];

    private async Task<(Guid UserId, string Email, string AcceptPath)> InviteAsync(ApprovalOrg o, ApiClient admin)
    {
        var role = await fx.RoleIdAsync(o.Org.OrgId, BaselineRoles.Technician);
        var email = $"c16.{Short()}@{o.Org.Code}.test";
        var created = await R3.CreatedJsonAsync(await admin.PostAsync("/api/v1/users", new { fullName = "Lin Link", email, roleId = role, allSites = true }));
        return (Guid.Parse((string)created["userId"]!), email, (string)created["acceptPath"]!);
    }

    /// <summary>A delivered password-reset link for the address (anonymous request, outbox made due, delivered to the sink).</summary>
    private async Task<string> ResetLinkAsync(ApprovalOrg o, SmtpSink sink, string email)
    {
        Assert.Equal(HttpStatusCode.Accepted, (await Anonymous().PostAsync("/api/v1/auth/password-reset", new { organization = o.Org.Code, email })).StatusCode);
        await fx.MakeOutboxDueAsync(o.Org.OrgId);
        await fx.DeliverAsync(o.Org.OrgId);
        var message = sink.Messages.Where(m => m.To.Contains(email)).Select(m => m.Unfold()).Last(LinkTokens.HasResetLink);
        var m = System.Text.RegularExpressions.Regex.Match(message, @"/password-reset[/#]?[0-9a-f]{32}\.[A-Za-z0-9_\-]+");
        Assert.True(m.Success, "the email carries a reset link");
        return m.Value;
    }

    private static async Task<string?> DetailAsync(HttpResponseMessage res)
    {
        var text = await res.Content.ReadAsStringAsync();
        return string.IsNullOrWhiteSpace(text) ? null : (string?)(JsonNode.Parse(text) as JsonObject)?["detail"];
    }

    private static bool Deprecated(HttpResponseMessage res) =>
        // CO-R7-17 AC8 (disclosed edit; was the literal "true"): the header is the RFC 9745 structured date @<unix seconds>
        res.Headers.TryGetValues("Deprecation", out var v) && v.Any(x => System.Text.RegularExpressions.Regex.IsMatch(x.Trim(), @"^@\d+$"));

    /// <summary>A token with its organization part replaced (the secret part kept).</summary>
    private static string WithOrg(string token, Guid org) => $"{org:N}{token[token.IndexOf('.', StringComparison.Ordinal)..]}";

    // ------------------------------------------------------------------ AC1: link formats

    [Fact] // C-16 AC1: the invite answer and the invitation email carry /invitation#<org>.<token>; nothing before '#' but /invitation
    public async Task C16_AC1_GivenInvite_WhenLinkReturnedAndEmailed_ThenTokenOnlyInFragment()
    {
        var o = await R2.OrgAsync(fx, "r2-c16-fmt");
        var admin = await fx.AdminAsync(o);
        await using var sink = new SmtpSink();
        await R3.UseSinkAsync(admin, sink);
        var (_, email, path) = await InviteAsync(o, admin);

        var hash = path.IndexOf('#', StringComparison.Ordinal);
        Assert.True(hash > 0, "the accept path carries the token after '#'");
        Assert.Equal("/invitation", path[..hash]);
        Assert.DoesNotContain("?", path, StringComparison.Ordinal);
        var token = path[(hash + 1)..];
        Assert.Matches(@"^[0-9a-f]{32}\.[A-Za-z0-9_\-]+$", token);
        Assert.Equal(o.Org.OrgId.ToString("N"), token[..32]);

        await fx.DeliverAsync(o.Org.OrgId);
        var mail = Assert.Single(sink.Messages, m => m.To.Contains(email)).Unfold();
        Assert.Contains("/invitation#" + token, mail, StringComparison.Ordinal);
        Assert.DoesNotContain("/invitation/", mail, StringComparison.Ordinal);
    }

    [Fact] // C-16 AC1: the password-reset email carries /password-reset#<org>.<token>, never the token in the path
    public async Task C16_AC1_GivenResetRequest_WhenEmailed_ThenTokenOnlyInFragment()
    {
        var o = await R2.OrgAsync(fx, "r2-c16-fmt-rs");
        var admin = await fx.AdminAsync(o);
        await using var sink = new SmtpSink();
        await R3.UseSinkAsync(admin, sink);
        var email = $"c16.rs.{Short()}@{o.Org.Code}.test";
        await fx.CreateUserAsync(o.Org.OrgId, "Rhea Reset", email, BaselineRoles.Technician);
        var link = await ResetLinkAsync(o, sink, email);
        Assert.StartsWith("/password-reset#", link, StringComparison.Ordinal);
        Assert.Equal("/password-reset", link[..link.IndexOf('#', StringComparison.Ordinal)]);
        Assert.Equal(o.Org.OrgId.ToString("N"), LinkTokens.Of(link)[..32]);
        Assert.DoesNotContain(sink.Messages.Where(m => m.To.Contains(email)), m => m.Unfold().Contains("/password-reset/", StringComparison.Ordinal));
    }

    [Fact] // C-16 AC1: a new operator's one-time setup link is /operator/sign-in#setup=<token> (no query string)
    public async Task C16_AC1_GivenNewOperator_WhenSetupLinkReturned_ThenTokenOnlyInFragment()
    {
        var op = await fx.AdminAsync();
        var created = await R2.OkJsonAsync(await op.Client.PostAsync("/api/v1/operator/accounts", new { name = "Fran Fragment", email = $"fran.{Short()}@ops.test", role = "support" }));
        var setup = (string)created["setupPath"]!;
        Assert.StartsWith("/operator/sign-in#setup=", setup, StringComparison.Ordinal);
        Assert.Equal("/operator/sign-in", setup[..setup.IndexOf('#', StringComparison.Ordinal)]);
        Assert.DoesNotContain("?", setup, StringComparison.Ordinal);
        Assert.False(string.IsNullOrEmpty(LinkTokens.Of(setup)));
    }

    // ------------------------------------------------------------------ AC2: new body-token endpoints

    [Fact] // C-16 AC2: POST /auth/invitations/peek does not consume (twice 200, same view); accept once 200, again 404 with the generic detail; no Deprecation header
    public async Task C16_AC2_GivenInvitationToken_WhenPeekedTwiceThenAccepted_ThenSameViewAcceptedOnceAndNoDeprecation()
    {
        var o = await R2.OrgAsync(fx, "r2-c16-inv");
        var admin = await fx.AdminAsync(o);
        var (userId, email, path) = await InviteAsync(o, admin);
        var token = LinkTokens.Of(path);
        var anon = Anonymous();

        using var peek1 = await anon.PostAsync("/api/v1/auth/invitations/peek", new { token });
        var v1 = await R2.OkJsonAsync(peek1);
        Assert.False(Deprecated(peek1), "the new endpoint is not deprecated");
        var v2 = await R2.OkJsonAsync(await anon.PostAsync("/api/v1/auth/invitations/peek", new { token }));
        Assert.Equal(email, (string?)v1["email"]);
        Assert.Equal(o.Org.Code, (string?)v1["organizationCode"]);
        Assert.Equal(v1.ToJsonString(), v2.ToJsonString());
        // the same view as the old GET (which still works)
        var old = await R2.OkJsonAsync(await anon.GetAsync($"/api/v1/auth/invitations/{token}"));
        Assert.Equal(old.ToJsonString(), v1.ToJsonString());

        using var accepted = await anon.PostAsync("/api/v1/auth/invitations/accept", new { token, password = fx.Password, fullName = "Lin Link" });
        var body = await R2.OkJsonAsync(accepted);
        Assert.True((bool)body["accepted"]!);
        Assert.False(Deprecated(accepted));
        Assert.Equal("active", await fx.AsAppAsync(o.Org.OrgId, c => Sql.ScalarAsync<string>(c, "SELECT status FROM app.app_user WHERE id = @u", ("u", userId))));

        using var again = await anon.PostAsync("/api/v1/auth/invitations/accept", new { token, password = fx.Password + "x" });
        Assert.Equal(HttpStatusCode.NotFound, again.StatusCode);
        Assert.Equal(InvitationDetail, await DetailAsync(again));
        using var peekUsed = await anon.PostAsync("/api/v1/auth/invitations/peek", new { token });
        Assert.Equal(HttpStatusCode.NotFound, peekUsed.StatusCode);
    }

    [Fact] // C-16 AC2: POST /auth/password-reset/peek and /complete give the old routes' results; no Deprecation header; a used link is 404
    public async Task C16_AC2_GivenResetToken_WhenPeekedAndCompletedByBody_ThenSameResultsAsOldRoutes()
    {
        var o = await R2.OrgAsync(fx, "r2-c16-rs");
        var admin = await fx.AdminAsync(o);
        await using var sink = new SmtpSink();
        await R3.UseSinkAsync(admin, sink);
        var email = $"c16.rs.{Short()}@{o.Org.Code}.test";
        await fx.CreateUserAsync(o.Org.OrgId, "Rory Reset", email, BaselineRoles.Technician);
        var token = LinkTokens.Of(await ResetLinkAsync(o, sink, email));
        var anon = Anonymous();

        using var peek = await anon.PostAsync("/api/v1/auth/password-reset/peek", new { token });
        var view = await R2.OkJsonAsync(peek);
        Assert.False(Deprecated(peek));
        Assert.Equal(o.Org.Name, (string?)view["organizationName"]);
        var oldView = await R2.OkJsonAsync(await anon.GetAsync($"/api/v1/auth/password-reset/{token}"));
        Assert.Equal(oldView.ToJsonString(), view.ToJsonString()); // peek does not consume

        await R2.AssertStatusAsync((HttpStatusCode)422, await anon.PostAsync("/api/v1/auth/password-reset/complete", new { token, password = "short" }));
        var newPassword = "Reset-" + Guid.NewGuid().ToString("N")[..12] + "!";
        using var done = await anon.PostAsync("/api/v1/auth/password-reset/complete", new { token, password = newPassword });
        Assert.True((bool)(await R2.OkJsonAsync(done))["reset"]!);
        Assert.False(Deprecated(done));
        using var again = await anon.PostAsync("/api/v1/auth/password-reset/complete", new { token, password = newPassword + "x" });
        Assert.Equal(HttpStatusCode.NotFound, again.StatusCode);
        Assert.Equal(ResetDetail, await DetailAsync(again));
        Assert.Equal(HttpStatusCode.OK, (await anon.PostAsync("/api/v1/auth/sign-in", new { organization = o.Org.Code, email, password = newPassword })).StatusCode);
    }

    [Fact] // C-16 AC2: POST /operator/auth/setup {token, password} sets the password once (same as /setup/{token}); no Deprecation header
    public async Task C16_AC2_GivenOperatorSetupToken_WhenSetByBody_ThenPasswordSetOnce()
    {
        var op = await fx.AdminAsync();
        var email = $"sid.{Short()}@ops.test";
        var created = await R2.OkJsonAsync(await op.Client.PostAsync("/api/v1/operator/accounts", new { name = "Sid Setup", email, role = "support" }));
        var token = LinkTokens.Of((string)created["setupPath"]!);
        var password = Ops.NewPassword();
        await R2.AssertStatusAsync((HttpStatusCode)422, await Anonymous().PostAsync("/api/v1/operator/auth/setup", new { token, password = "short" }));
        using var set = await Anonymous().PostAsync("/api/v1/operator/auth/setup", new { token, password });
        Assert.True((bool)(await R2.OkJsonAsync(set))["passwordSet"]!);
        Assert.False(Deprecated(set));
        await R2.AssertStatusAsync(HttpStatusCode.NotFound, await Anonymous().PostAsync("/api/v1/operator/auth/setup", new { token, password })); // one-time
        var signIn = await R2.OkJsonAsync(await Anonymous().PostAsync("/api/v1/operator/auth/sign-in", new { email, password }));
        Assert.False(string.IsNullOrEmpty((string?)signIn["status"]));
    }

    [Fact] // C-16 AC2: the old token-in-path endpoints keep working and every answer (success or refusal) carries Deprecation: true
    public async Task C16_AC2_GivenOldPathEndpoints_WhenCalled_ThenStillWorkAndCarryDeprecationTrue()
    {
        var o = await R2.OrgAsync(fx, "r2-c16-old");
        var admin = await fx.AdminAsync(o);
        await using var sink = new SmtpSink();
        await R3.UseSinkAsync(admin, sink);
        var anon = Anonymous();

        // invitations: GET and POST {token}
        var (_, _, path) = await InviteAsync(o, admin);
        var inv = LinkTokens.Of(path);
        using (var r = await anon.GetAsync($"/api/v1/auth/invitations/{inv}")) { Assert.Equal(HttpStatusCode.OK, r.StatusCode); Assert.True(Deprecated(r), "GET /auth/invitations/{token} 200"); }
        using (var r = await anon.PostAsync($"/api/v1/auth/invitations/{inv}", new { password = fx.Password })) { Assert.Equal(HttpStatusCode.OK, r.StatusCode); Assert.True(Deprecated(r), "POST /auth/invitations/{token} 200"); }
        using (var r = await anon.GetAsync("/api/v1/auth/invitations/not-a-token")) { Assert.Equal(HttpStatusCode.NotFound, r.StatusCode); Assert.True(Deprecated(r), "GET /auth/invitations/{token} 404"); }
        using (var r = await anon.PostAsync("/api/v1/auth/invitations/not-a-token", new { password = fx.Password })) { Assert.Equal(HttpStatusCode.NotFound, r.StatusCode); Assert.True(Deprecated(r), "POST /auth/invitations/{token} 404"); }

        // password reset: GET and POST {token}
        var email = $"c16.old.{Short()}@{o.Org.Code}.test";
        await fx.CreateUserAsync(o.Org.OrgId, "Olly Old", email, BaselineRoles.Technician);
        var rs = LinkTokens.Of(await ResetLinkAsync(o, sink, email));
        using (var r = await anon.GetAsync($"/api/v1/auth/password-reset/{rs}")) { Assert.Equal(HttpStatusCode.OK, r.StatusCode); Assert.True(Deprecated(r), "GET /auth/password-reset/{token} 200"); }
        using (var r = await anon.PostAsync($"/api/v1/auth/password-reset/{rs}", new { password = "Reset-" + Guid.NewGuid().ToString("N")[..12] + "!" })) { Assert.Equal(HttpStatusCode.OK, r.StatusCode); Assert.True(Deprecated(r), "POST /auth/password-reset/{token} 200"); }
        using (var r = await anon.GetAsync("/api/v1/auth/password-reset/not-a-token")) { Assert.Equal(HttpStatusCode.NotFound, r.StatusCode); Assert.True(Deprecated(r), "GET /auth/password-reset/{token} 404"); }

        // operator setup: POST /setup/{token}
        var op = await fx.AdminAsync();
        var created = await R2.OkJsonAsync(await op.Client.PostAsync("/api/v1/operator/accounts", new { name = "Odo Old", email = $"odo.{Short()}@ops.test", role = "support" }));
        var setup = LinkTokens.Of((string)created["setupPath"]!);
        using (var r = await anon.PostAsync($"/api/v1/operator/auth/setup/{setup}", new { password = Ops.NewPassword() })) { Assert.Equal(HttpStatusCode.OK, r.StatusCode); Assert.True(Deprecated(r), "POST /operator/auth/setup/{token} 200"); }
        using (var r = await anon.PostAsync("/api/v1/operator/auth/setup/not-a-token", new { password = Ops.NewPassword() })) { Assert.Equal(HttpStatusCode.NotFound, r.StatusCode); Assert.True(Deprecated(r), "POST /operator/auth/setup/{token} 404"); }
    }

    // ------------------------------------------------------------------ AC4: negatives

    [Fact] // C-16 AC4: expired, used and other-organization invitation tokens on the new endpoints: all 404 with the same detail; nothing changes
    public async Task C16_AC4_GivenExpiredUsedOrOtherOrgInvitationToken_WhenPeekedOrAccepted_ThenAll404SameDetailNothingChanged()
    {
        var a = await R2.OrgAsync(fx, "r2-c16-neg-a");
        var b = await R2.OrgAsync(fx, "r2-c16-neg-b");
        var adminA = await fx.AdminAsync(a);
        var adminB = await fx.AdminAsync(b);
        var anon = Anonymous();

        var (_, expiredEmail, expiredPath) = await InviteAsync(a, adminA);
        await fx.SuperExecAsync("UPDATE app.invitation SET issued_at = issued_at - interval '30 days', expires_at = now() - interval '1 second', row_version = row_version + 1 WHERE org_id = @o AND lower(email) = @e",
            ("o", a.Org.OrgId), ("e", expiredEmail));
        var (_, _, usedPath) = await InviteAsync(a, adminA);
        await R2.OkJsonAsync(await anon.PostAsync($"/api/v1/auth/invitations/{LinkTokens.Of(usedPath)}", new { password = fx.Password })); // used (old route, still working)
        var (bUser, bEmail, bPath) = await InviteAsync(b, adminB);
        var bToken = LinkTokens.Of(bPath);

        var refused = new Dictionary<string, string>
        {
            ["expired"] = LinkTokens.Of(expiredPath),
            ["used"] = LinkTokens.Of(usedPath),
            ["other org id"] = WithOrg(bToken, a.Org.OrgId), // B's secret presented under A's organization
            ["fabricated org id"] = WithOrg(bToken, Guid.NewGuid()),
            ["unknown"] = WithOrg("x.not-a-real-secret", a.Org.OrgId),
        };
        var details = new List<string>();
        foreach (var (what, token) in refused)
        {
            using var peek = await anon.PostAsync("/api/v1/auth/invitations/peek", new { token });
            Assert.True(peek.StatusCode == HttpStatusCode.NotFound, $"peek {what}: {(int)peek.StatusCode}");
            details.Add(await DetailAsync(peek) ?? "(none)");
            using var accept = await anon.PostAsync("/api/v1/auth/invitations/accept", new { token, password = fx.Password });
            Assert.True(accept.StatusCode == HttpStatusCode.NotFound, $"accept {what}: {(int)accept.StatusCode}");
            details.Add(await DetailAsync(accept) ?? "(none)");
        }

        Assert.All(details, d => Assert.Equal(InvitationDetail, d)); // one generic detail; nothing tells the cases apart

        // nothing changed: B's invitation is still pending and its person still invited, with no credential
        Assert.Equal("pending", await fx.AsAppAsync(b.Org.OrgId, c => Sql.ScalarAsync<string>(c, "SELECT status FROM app.invitation WHERE lower(email) = @e", ("e", bEmail))));
        Assert.Equal("invited", await fx.AsAppAsync(b.Org.OrgId, c => Sql.ScalarAsync<string>(c, "SELECT status FROM app.app_user WHERE id = @u", ("u", bUser))));
        Assert.Equal(0L, await fx.CountAsync(b.Org.OrgId, "SELECT count(*) FROM app.credential WHERE user_id = @u", ("u", bUser)));
        Assert.Equal("pending", await fx.AsAppAsync(a.Org.OrgId, c => Sql.ScalarAsync<string>(c, "SELECT status FROM app.invitation WHERE lower(email) = @e", ("e", expiredEmail))));
        // control: B's real token still opens
        await R2.OkJsonAsync(await anon.PostAsync("/api/v1/auth/invitations/peek", new { token = bToken }));
    }

    [Fact] // C-16 AC4: expired, used and other-organization reset tokens on the new endpoints: all 404 with the same detail; nothing changes
    public async Task C16_AC4_GivenExpiredUsedOrOtherOrgResetToken_WhenPeekedOrCompleted_ThenAll404SameDetailNothingChanged()
    {
        var a = await R2.OrgAsync(fx, "r2-c16-rneg-a");
        var b = await R2.OrgAsync(fx, "r2-c16-rneg-b");
        var adminA = await fx.AdminAsync(a);
        var adminB = await fx.AdminAsync(b);
        await using var sinkA = new SmtpSink();
        await using var sinkB = new SmtpSink();
        await R3.UseSinkAsync(adminA, sinkA);
        await R3.UseSinkAsync(adminB, sinkB);
        var anon = Anonymous();

        var expiredEmail = $"c16.exp.{Short()}@{a.Org.Code}.test";
        var expiredUser = await fx.CreateUserAsync(a.Org.OrgId, "Esa Expired", expiredEmail, BaselineRoles.Technician);
        var expired = LinkTokens.Of(await ResetLinkAsync(a, sinkA, expiredEmail));
        await fx.AsAppAsync(a.Org.OrgId, cn => Sql.ExecAsync(cn,
            "UPDATE app.password_reset_request SET requested_at = now() - interval '3 hours', expires_at = now() - interval '1 second', row_version = row_version + 1 WHERE user_id = @u AND used_at IS NULL", ("u", expiredUser)), commit: true);

        var usedEmail = $"c16.used.{Short()}@{a.Org.Code}.test";
        await fx.CreateUserAsync(a.Org.OrgId, "Uma Used", usedEmail, BaselineRoles.Technician);
        var used = LinkTokens.Of(await ResetLinkAsync(a, sinkA, usedEmail));
        await R2.OkJsonAsync(await anon.PostAsync($"/api/v1/auth/password-reset/{used}", new { password = "Reset-" + Guid.NewGuid().ToString("N")[..12] + "!" }));

        var bEmail = $"c16.b.{Short()}@{b.Org.Code}.test";
        var bUser = await fx.CreateUserAsync(b.Org.OrgId, "Bo Bravo", bEmail, BaselineRoles.Technician);
        var bToken = LinkTokens.Of(await ResetLinkAsync(b, sinkB, bEmail));
        var bVerifier = await fx.AsAppAsync(b.Org.OrgId, c => Sql.ScalarAsync<string>(c, "SELECT password_verifier FROM app.credential WHERE user_id = @u", ("u", bUser)));

        var refused = new Dictionary<string, string>
        {
            ["expired"] = expired,
            ["used"] = used,
            ["other org id"] = WithOrg(bToken, a.Org.OrgId),
            ["fabricated org id"] = WithOrg(bToken, Guid.NewGuid()),
        };
        var details = new List<string>();
        foreach (var (what, token) in refused)
        {
            using var peek = await anon.PostAsync("/api/v1/auth/password-reset/peek", new { token });
            Assert.True(peek.StatusCode == HttpStatusCode.NotFound, $"peek {what}: {(int)peek.StatusCode}");
            details.Add(await DetailAsync(peek) ?? "(none)");
            using var complete = await anon.PostAsync("/api/v1/auth/password-reset/complete", new { token, password = "Reset-" + Guid.NewGuid().ToString("N")[..12] + "!" });
            Assert.True(complete.StatusCode == HttpStatusCode.NotFound, $"complete {what}: {(int)complete.StatusCode}");
            details.Add(await DetailAsync(complete) ?? "(none)");
        }

        Assert.All(details, d => Assert.Equal(ResetDetail, d));
        // nothing changed for B: the password and the open request are as they were
        Assert.Equal(bVerifier, await fx.AsAppAsync(b.Org.OrgId, c => Sql.ScalarAsync<string>(c, "SELECT password_verifier FROM app.credential WHERE user_id = @u", ("u", bUser))));
        Assert.Equal(1L, await fx.CountAsync(b.Org.OrgId, "SELECT count(*) FROM app.password_reset_request WHERE user_id = @u AND used_at IS NULL", ("u", bUser)));
        await R2.OkJsonAsync(await anon.PostAsync("/api/v1/auth/password-reset/peek", new { token = bToken })); // control
    }

    [Fact] // C-16 AC4: expired and used operator setup tokens on POST /operator/auth/setup: 404 with the same detail; nothing changes
    public async Task C16_AC4_GivenExpiredOrUsedOperatorSetupToken_WhenSetByBody_ThenAll404SameDetail()
    {
        var op = await fx.AdminAsync();
        var anon = Anonymous();
        var expiredAccount = await R2.OkJsonAsync(await op.Client.PostAsync("/api/v1/operator/accounts", new { name = "Exa Expired", email = $"exa.{Short()}@ops.test", role = "support" }));
        var expired = LinkTokens.Of((string)expiredAccount["setupPath"]!);
        await fx.SuperExecAsync("UPDATE platform.operator_password_reset_request SET requested_at = requested_at - interval '30 days', expires_at = now() - interval '1 second', row_version = row_version + 1 WHERE operator_id = @o AND used_at IS NULL",
            ("o", Guid.Parse((string)expiredAccount["id"]!)));
        var usedAccount = await R2.OkJsonAsync(await op.Client.PostAsync("/api/v1/operator/accounts", new { name = "Usa Used", email = $"usa.{Short()}@ops.test", role = "support" }));
        var used = LinkTokens.Of((string)usedAccount["setupPath"]!);
        await R2.OkJsonAsync(await anon.PostAsync($"/api/v1/operator/auth/setup/{used}", new { password = Ops.NewPassword() }));

        var details = new List<string>();
        foreach (var token in new[] { expired, used, "not-a-real-setup-token" })
        {
            using var r = await anon.PostAsync("/api/v1/operator/auth/setup", new { token, password = Ops.NewPassword() });
            Assert.Equal(HttpStatusCode.NotFound, r.StatusCode);
            details.Add(await DetailAsync(r) ?? "(none)");
        }

        Assert.Single(details.Distinct());
        Assert.Equal(0L, await fx.SuperCountAsync("SELECT count(*) FROM platform.operator_credential WHERE operator_id = @o", ("o", Guid.Parse((string)expiredAccount["id"]!))));

        // control: a valid token on the same endpoint is accepted (so the refusals above are the token check, not a missing route)
        var fresh = await R2.OkJsonAsync(await op.Client.PostAsync("/api/v1/operator/accounts", new { name = "Ctl Control", email = $"ctl.{Short()}@ops.test", role = "support" }));
        await R2.OkJsonAsync(await anon.PostAsync("/api/v1/operator/auth/setup", new { token = LinkTokens.Of((string)fresh["setupPath"]!), password = Ops.NewPassword() }));
    }

    // ------------------------------------------------------------------ AC3: log hygiene

    [Fact] // C-16 AC3: the new POST endpoints log their route, and no token (real or marker) appears in any captured log line
    public async Task C16_AC3_GivenNewBodyTokenEndpoints_WhenCalled_ThenLogsShowRouteNeverToken()
    {
        var o = await R2.OrgAsync(fx, "r2-c16-logs");
        var (_, _, admin) = await R6.PersonAsync(fx, o, "Log Admin", BaselineRoles.Administrator, "198.51.100.81");
        var role = await fx.RoleIdAsync(o.Org.OrgId, BaselineRoles.Technician);
        var invited = await R3.CreatedJsonAsync(await admin.PostAsync("/api/v1/users", new { fullName = "Log Invitee", email = $"log.{Short()}@{o.Org.Code}.test", roleId = role, allSites = true }));
        var token = LinkTokens.Of((string)invited["acceptPath"]!);
        var secret = token.Split('.')[1];
        var markers = Enumerable.Range(0, 5).Select(_ => "tok" + Guid.NewGuid().ToString("N")).ToArray();

        var anon = new ApiClient(R6.Host(fx));
        anon.Headers[R6.RemoteIpHeader] = "198.51.100.82";
        Assert.Equal(HttpStatusCode.OK, (await anon.PostAsync("/api/v1/auth/invitations/peek", new { token })).StatusCode); // control: the real token opens
        await anon.PostAsync("/api/v1/auth/invitations/peek", new { token = markers[0] });
        await anon.PostAsync("/api/v1/auth/invitations/accept", new { token = markers[1], password = "Whatever-Pass-1234!" });
        await anon.PostAsync("/api/v1/auth/password-reset/peek", new { token = markers[2] });
        await anon.PostAsync("/api/v1/auth/password-reset/complete", new { token = markers[3], password = "Whatever-Pass-1234!" });
        await anon.PostAsync("/api/v1/operator/auth/setup", new { token = markers[4], password = "Whatever-Pass-1234!" });
        Assert.Equal(HttpStatusCode.OK, (await anon.PostAsync("/api/v1/auth/invitations/accept", new { token, password = fx.Password })).StatusCode);

        foreach (var m in markers.Append(secret).Append(token))
        {
            Assert.DoesNotContain(R6.Logs.Lines, l => l.Contains(m, StringComparison.Ordinal));
            Assert.Equal(0L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM audit.audit_event e WHERE to_jsonb(e)::text LIKE '%' || @s || '%'", ("s", m)));
        }

        // control: the requests were logged by their route
        Assert.Contains(R6.Logs.Lines, l => l.Contains("Request POST /api/v1/auth/invitations/peek answered 200", StringComparison.Ordinal));
        Assert.Contains(R6.Logs.Lines, l => l.Contains("Request POST /api/v1/auth/invitations/accept answered 200", StringComparison.Ordinal));
        Assert.Contains(R6.Logs.Lines, l => l.Contains("Request POST /api/v1/auth/password-reset/peek answered 404", StringComparison.Ordinal));
        Assert.Contains(R6.Logs.Lines, l => l.Contains("Request POST /api/v1/auth/password-reset/complete answered 404", StringComparison.Ordinal));
        Assert.Contains(R6.Logs.Lines, l => l.Contains("Request POST /api/v1/operator/auth/setup answered 404", StringComparison.Ordinal));
    }
}

internal static class Run2Sql
{
    /// <summary>A count as the database superuser (platform tables outside any organization).</summary>
    public static async Task<long> SuperCountAsync(this TestDatabase fx, string sql, params (string Name, object? Value)[] p)
    {
        await using var c = await fx.OpenAsync(DbRole.Super);
        return await Sql.ScalarAsync<long>(c, sql, p);
    }
}
