using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run15;

/// <summary>
/// Run 15 final review at d260fe3a, red first. S1: the five organization-level regulated_records report sources (failed signings, credential
/// events, inspection copies, verification runs, signers) need their source verb (audit.view) at EVERY site, as the audit viewer and the other
/// organization-wide report sources do (403 report_source_forbidden for a holder at one site; an all-sites holder still runs them). S2: the
/// Part 11 procedure revision approval runs the REC-48 policy acknowledgment gate and writes the required records.signature.refused row of its
/// refusal (the F1693 savepoint path). C6: a credential check throttle count of 0 turns the throttle off (never a 429 on every attempt).
/// Synthetic data only.
/// </summary>
public sealed class Run15FinalReviewTests(TestDatabase fx)
{
    private const string Refused = "records.signature.refused";
    private const string Forbidden = "report_source_forbidden";

    /// <summary>The five organization-level sources of S1 (the awaiting-signature and access-review sources are site-scoped and stay as they are).</summary>
    private static readonly string[] OrgLevelReports = [R15d.RepFailed, R15d.RepCredential, R15d.RepCopies, R15d.RepRuns, R15d.RepSigners];

    // ============================================================================ S1

    [Fact] // S1 (red first): Sol holds reports.view and audit.view at South only: each of the five organization-level reports answers 403 report_source_forbidden and names no person of the organization
    public async Task S1_GivenSingleSiteAuditViewHolder_WhenOrgLevelReportsRun_ThenForbidden()
    {
        var w = await R15c.WorldAsync(fx, "r15fr-s1a");
        var sol = await R4P.PersonAsync(fx, w.X, "Sol", [w.X.South], "reports.view", "audit.view");
        foreach (var code in OrgLevelReports)
        {
            var res = await sol.Client.GetAsync(R15d.RowsPath(code));
            var text = await res.Content.ReadAsStringAsync();
            Assert.True(res.StatusCode == HttpStatusCode.Forbidden, $"{code} for a single-site audit.view holder: {(int)res.StatusCode} {text}");
            Assert.Contains(Forbidden, text, StringComparison.Ordinal);
            foreach (var id in new[] { w.Dana.Id, w.Rosalie.Id }) Assert.DoesNotContain(id.ToString(), text, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact] // S1 control: Ana holds reports.view and audit.view at every site: the five reports run (200) and the signers report lists Dana
    public async Task S1_Control_GivenAllSitesAuditViewHolder_WhenOrgLevelReportsRun_ThenRows()
    {
        var w = await R15c.WorldAsync(fx, "r15fr-s1c");
        var ana = await R4P.PersonAsync(fx, w.X, "Ana", [], "reports.view", "audit.view");
        foreach (var code in OrgLevelReports)
        {
            var res = await ana.Client.GetAsync(R15d.RowsPath(code));
            Assert.True(res.StatusCode == HttpStatusCode.OK, $"{code} for an all-sites audit.view holder: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
        }

        var signers = await R15d.RowsAsync(ana.Client, R15d.RepSigners);
        Assert.Contains(signers, r => R15c.Str(r, "user_id") == w.Dana.Id.ToString());
    }

    // ============================================================================ S2

    private static Dictionary<string, object?> Part11ApproveBody(TestDatabase fx, R2Pack.Person by) => new()
    {
        ["meaning"] = "approved", ["password"] = fx.Password, ["credential"] = fx.Password, ["secondFactorCode"] = R3Sig.CodeOf(by),
    };

    [Fact] // S2 (red first): the procedure header type at Part 11, regulated_records on, the e-signature policy in force: Dana (attested, policy not acknowledged) approving revision 1 is 409 policy_ack_required with one records.signature.refused row about the header naming the code; nothing approved or signed. Control: after she acknowledges, the same approval succeeds with one signature on the revision
    public async Task S2_GivenUnacknowledgedSigner_WhenPart11ProcedureApproved_ThenRefusedAndAudited()
    {
        var l = await R12Proc.LibAsync(fx, "r15fr-s2");
        await R15.RrOnAsync(fx, l.X);
        await R15b.AttestAsync(l.X.AdminB, l.Dana.Id);
        await R3Sig.Part11Async(l.X, R12Proc.Kind);
        var policy = await R15d.PolicyAsync(fx, l.X);
        var identifier = "LOTO-FR-" + R9Calc.Hex(4).ToUpperInvariant();
        var p = await R12Proc.CreateOkAsync(l.Marcus.Client, l.X.South, identifier);
        await R12Proc.CompleteAsync(l, p, identifier);
        Now = Now.AddMinutes(5);

        var path = $"{R12Proc.Documents}/{p.Doc}/revisions/1/approve";
        var refused = await R9Calc.OpPostAsync(l.Dana.Client, path, Part11ApproveBody(fx, l.Dana));
        var body = await refused.Content.ReadAsStringAsync();
        Assert.True((int)refused.StatusCode == 409, $"an unacknowledged signer is refused with the REC-48 code, never approved nor a 500: {(int)refused.StatusCode} {body}");
        Assert.Contains(R15d.AckRequired, body, StringComparison.Ordinal);
        Assert.Equal(1L, await fx.CountAsync(l.X.Org,
            "SELECT count(*) FROM audit.audit_event WHERE action = @a AND entity_id = @h AND new_value ->> 'code' = @c", ("a", Refused), ("h", p.Header), ("c", R15d.AckRequired)));
        Assert.StartsWith("draft|", await R12Proc.RevRowAsync(fx, l.X.Org, p.Doc, 1), StringComparison.Ordinal);
        var revision = await R12Proc.RevisionIdAsync(fx, l.X.Org, p.Doc, 1);
        Assert.Equal(0L, await fx.CountAsync(l.X.Org, "SELECT count(*) FROM app.record_signature WHERE document_revision_id = @r", ("r", revision)));

        await R15d.AckOkAsync(fx, l.X, l.Dana, policy, 1);
        Now = Now.AddMinutes(1);
        await R9Calc.OkAsync(await R9Calc.OpPostAsync(l.Dana.Client, path, Part11ApproveBody(fx, l.Dana)), "Dana approves after acknowledging the policy");
        Assert.StartsWith("approved|", await R12Proc.RevRowAsync(fx, l.X.Org, p.Doc, 1), StringComparison.Ordinal);
        Assert.Equal(1L, await fx.CountAsync(l.X.Org, "SELECT count(*) FROM app.record_signature WHERE document_revision_id = @r", ("r", revision)));
        Assert.Equal(1L, await fx.CountAsync(l.X.Org, "SELECT count(*) FROM audit.audit_event WHERE action = @a AND entity_id = @h", ("a", Refused), ("h", p.Header)));
    }

    // ============================================================================ C6

    [Fact] // C6 (red first): signature.failure_throttle_count 0 turns the credential check throttle off (as failure_disable_count 0 is "not set"): a wrong code is the ordinary refusal, never 429, and Rosalie's valid code then passes the check
    public async Task C6_GivenThrottleCountZero_WhenCheckCompleted_ThenNoThrottle()
    {
        var w = await R15c.WorldAsync(fx, "r15fr-c6");
        await R15c.PolicyAsync(w.X, R15c.KeyCheckInterval, 90);
        await R15c.CheckJobAsync(w.X.Org, R3Sig.Day16(10));
        await R5.RuleNumberAsync(fx, w.X, "workorders.signature", "signature.failure_throttle_count", 0, "failed attempts");
        Now = R3Sig.Day16(10, 5);

        var wrong = await R9Calc.OpPostAsync(w.Rosalie.Client, R15c.MyCheck, new { code = "000000" });
        Assert.True(wrong.StatusCode != HttpStatusCode.TooManyRequests && !wrong.IsSuccessStatusCode, $"a wrong code with the throttle off: {(int)wrong.StatusCode} {await wrong.Content.ReadAsStringAsync()}");
        await R9Calc.OkAsync(await R9Calc.OpPostAsync(w.Rosalie.Client, R15c.MyCheck, new { code = R3Sig.CodeOf(w.Rosalie) }), "Rosalie completes the check with the throttle off");
        Assert.StartsWith("passed", (await R15c.CheckRowsAsync(fx, w.X.Org, w.Rosalie.Id))[0], StringComparison.Ordinal);
    }
}
