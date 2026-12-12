using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run15.R15d;
using static Wrenchwell.Tests.Integration.Run9.R3Sig;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run15;

/// <summary>
/// Run 15 R4 REC-57 (pack reports: seven row sources plus R3's signatures report; RC9, SA22, RS-5), QA red first. Contract D8 of R15d. World:
/// R15c E1 (regulated_records on, Dana and Rosalie attested, 2027-01-18); Priya of the entries is administrator A (audit.view). Tiles are pinned
/// structurally (Run15RoundR4Tests: three dataset_flag_count tiles on the signers and verification runs reports); their "Not set up" rendering is
/// the built dashboard behaviour (P19). Synthetic data.
/// </summary>
public sealed class Run15R4ReportTests(TestDatabase fx)
{
    [Fact] // REC-57-AC1 (red first): Dana (no training, policy revision not acknowledged) is listed with training_gap and policy_ack_missing true; Sam (sign-only) with his scope and expiry; a refused signing is a failed_signings row; a verification run is a verification_runs row with mismatch_count (SA22)
    public async Task REC57_AC1_GivenGaps_WhenReportsRun_ThenSignersFailedAndRunsListed()
    {
        var w = await R15c.WorldAsync(fx, "r15-57a1");
        await PolicyAsync(fx, w.X);
        var (_, sam) = await SignOnlyPersonAsync(fx, w.X, "Sam", Local(22, 17));
        var rec = await Part11RecordAsync(w.X, w.Dana.Client, "CA-57");
        await R9Calc.RefusedAsync(await SignAsync(fx, w.Dana, rec, 1, F.Both), 409, AckRequired, null, "a refused signing (policy not acknowledged)");
        await R9Calc.OkAsync(await R15.VerifyAllAsync(w.X.AdminA), "a manual verification run");

        var signers = await RowsAsync(w.X.AdminA, RepSigners);
        var dana = RowOf(signers, "user_id", w.Dana.Id);
        Assert.True(dana is not null && Flag(dana, "training_gap") == true && Flag(dana, "policy_ack_missing") == true && R15c.Str(dana, "policy_ack_state") == "missing"
            && Flag(dana, "identity_attested") == true, "Dana's gaps: " + dana?.ToJsonString());
        var samRow = RowOf(signers, "user_id", sam.Id);
        Assert.True(samRow is not null && R15c.Str(samRow, "external_kind") == "sign_only" && R15c.Str(samRow, "external_expires_at") is { Length: > 0 }, "Sam with scope and expiry: " + samRow?.ToJsonString());

        var failed = await RowsAsync(w.X.AdminA, RepFailed);
        Assert.Contains(failed, r => R15c.Str(r, "record_id") == rec.ToString() && R15c.Str(r, "code") == AckRequired);
        var runs = await RowsAsync(w.X.AdminA, RepRuns);
        var run = Assert.Single(runs);
        Assert.True(R7.P(run, "mismatch_count") is not null && R7.N(run, "checked_count") >= 0, "the run row carries checked_count and mismatch_count: " + run.ToJsonString());
        Assert.Equal("manual", R15c.Str(run, "trigger"));
    }

    [Fact] // REC-57-AC2 (red first): Rosa (reports.view, pack_records.view at South only) gets 403 on the failed signings report without an existence oracle; the awaiting report lists the South assignment and never the one at a site she cannot read
    public async Task REC57_AC2_GivenSiteLimitedReader_WhenReportsRun_ThenScopedAndForbidden()
    {
        var w = await R15c.WorldAsync(fx, "r15-57a2");
        var second = await R4P.SiteAsync(fx, w.X, "Second Line", "SL");
        var lena = await R2Pack.PersonAsync(fx, w.X, await RoleAsync(w.X), "Lena", second);
        await R15b.AttestAsync(w.X.AdminB, lena.Id);
        var south = await SlottedAsync(w.Dana.Client, w.X, "CA-57S-" + Hex(4));
        await AssignAsync(w.X.AdminA, south, 2, w.Rosalie.Id);
        var other = R9Calc.Id(await R2Pack.CreateOkAsync(lena.Client, R2Pack.RecordBody(Slotted, second, "CA-57L-" + Hex(4), new() { ["root_cause"] = "worn seal" }), "create at the second site"));
        await AssignAsync(w.X.AdminA, other, 2, lena.Id);
        var rosa = await R4P.PersonAsync(fx, w.X, "Rosa", [w.X.South], "reports.view", "reports.export", "pack_records.view");

        var awaiting = await RowsAsync(rosa.Client, RepAwaiting);
        Assert.Contains(awaiting, r => R15c.Str(r, "record_id") == south.ToString());
        Assert.DoesNotContain(awaiting, r => R15c.Str(r, "record_id") == other.ToString());
        var forbidden = await rosa.Client.GetAsync(RowsPath(RepFailed));
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await rosa.Client.GetAsync(RowsPath(RepCredential))).StatusCode); // the other audit.view reports refuse alike
        Assert.DoesNotContain(w.Dana.Id.ToString(), await forbidden.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase); // no existence oracle
    }

    [Fact] // REC-57-AC3 (red first): Nadia (Bravo, audit.view) runs each of the eight reports and sees no Alpha row; Priya runs the signers report twice at the same as-of: identical rows, no audit row and no table row written; the failed signings CSV carries the same rows
    public async Task REC57_AC3_GivenForeignAdministratorAndReplay_WhenRun_ThenIsolatedAndReadOnly()
    {
        var w = await R15c.WorldAsync(fx, "r15-57a3");
        await PolicyAsync(fx, w.X);
        var rec = await Part11RecordAsync(w.X, w.Dana.Client, "CA-57C");
        await R9Calc.RefusedAsync(await SignAsync(fx, w.Dana, rec, 1, F.Both), 409, AckRequired, null, "a refused signing");
        var b = await R15c.WorldAsync(fx, "r15-57a3b");
        foreach (var code in R4Reports.Append(R15c.SignaturesReport))
        {
            var res = await b.X.AdminA.GetAsync(RowsPath(code));
            var text = await res.Content.ReadAsStringAsync();
            Assert.True(res.StatusCode == HttpStatusCode.OK, $"{code} runs for Bravo: {(int)res.StatusCode} {text}");
            foreach (var id in new[] { w.Dana.Id, w.Rosalie.Id, rec }) Assert.DoesNotContain(id.ToString(), text, StringComparison.OrdinalIgnoreCase);
        }

        var seq = await SeqAsync(fx, w.X.Org);
        var first = await RowsAsync(w.X.AdminA, RepSigners);
        var again = await RowsAsync(w.X.AdminA, RepSigners);
        Assert.NotEmpty(first);
        Assert.Equal(string.Join("\n", first.Select(r => r.ToJsonString())), string.Join("\n", again.Select(r => r.ToJsonString())));
        Assert.Empty(await SinceAsync(fx, w.X.Org, seq));
        Assert.Equal(0L, await fx.CountAsync(w.X.Org, "SELECT count(*) FROM app.policy_acknowledgment"));

        var csv = await w.X.AdminA.GetAsync($"{Reports}/{RepFailed}/export.csv?from=2027-01-01&to=2027-01-31");
        Assert.Equal(HttpStatusCode.OK, csv.StatusCode);
        Assert.Contains(rec.ToString(), await csv.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
    }
}
