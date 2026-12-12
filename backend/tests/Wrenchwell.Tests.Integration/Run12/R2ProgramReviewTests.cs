using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 R2c (QA, red first): SAF-49 the permit program review list (Addendum S18, S5 (b) (f), S25, S26, S27; forks F501, F544, F508): the
/// shipped safety_permits pack record type permit_program_review per site; GET /permits/review-list (reports.view, site scoped) lists the
/// permits of templates with program_review_months - with problems and by date - with the review that covered them; a permit cancelled with
/// problems_noted is linked to the site's open review record (pack_record_link kind permit); PermitProgramReviewJobs reminds the site's Safety
/// Coordinator once per site per day a year after the link unless a closed review links the permit; a review needs at least one permit and
/// locks on signing; the report cmp_permit_register (manifest report definition) is readable. Contract: R12PermitR2cSupport.cs N1, N4 to N6.
/// Synthetic data only; IClock is the database clock (N1). SAF-49-AC6 (incident add) waits for the R6 incident record type (S18, S21).
/// Red today: no review-list route, no link at cancel, no review job, no review_needs_permits rule, the register report is a stub.
/// </summary>
public sealed class R2ProgramReviewTests(TestDatabase fx)
{
    private const string Alarm = "Atmosphere alarm at 09:20, entrants exited, retested clear";

    private static string Range(R12Prc.Rw r) =>
        $"siteId={r.X.South}&from={R12Prm.Day(Now.AddDays(-1))}&to={R12Prm.Day(Now.AddDays(1))}";

    private static string In12Months(DateTimeOffset at) => R12Prm.SiteDay(at).AddMonths(12).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static async Task<DateTimeOffset> LinkCreatedAsync(TestDatabase fx, Guid org, Guid permit)
    {
        var rows = await fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT to_char(min(created_at) AT TIME ZONE 'UTC', 'YYYY-MM-DD"T"HH24:MI:SS"Z"') FROM app.pack_record_link WHERE link_kind = 'permit' AND target_id = @p
            """, ("p", permit)));
        Assert.True(rows.Count == 1 && rows[0].Length > 0, "the permit has a permit link (F544)");
        return DateTimeOffset.Parse(rows[0], CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);
    }

    // ============================================================================ AC1 the list

    [Fact] // SAF-49-AC1: P-0021 cancelled with problems_noted and P-0023 cancelled without problems at Plant 1 are both on the coordinator's list: P-0021 because of problems, P-0023 by date, review due 12 months after the link (P-0021, F544) and after the issue (P-0023), reviewed-in blank
    public async Task SAF49_AC1_GivenCancelledPermits_WhenListRead_ThenProblemsAndByDate()
    {
        var r = await R12Prc.ReviewWorldAsync(fx, "ac1");
        // Run 12 R2c (disclosed amendment, F684): S27, the system never creates the review record, so the coordinator's review is open before
        // the problem cancel links P-0021 to it (the link the review-due date runs from); every assertion is kept
        await R12Prc.ReviewAsync(fx, r, "PR-2027-01");
        var p21 = await R12Prc.CancelledAsync(fx, r, "P-0021", Alarm);
        var p23 = await R12Prc.CancelledAsync(fx, r, "P-0023", null);

        var rows = await R12Prc.ReviewRowsAsync(r.Ines.Client, Range(r));
        var r21 = R12Prc.RowOf(rows, p21);
        var r23 = R12Prc.RowOf(rows, p23);
        Assert.True(r21 is not null && r23 is not null, $"both permits are listed: {new JsonArray([.. rows.Select(x => x.DeepClone())]).ToJsonString()}");
        Assert.Equal("problems", R9Calc.S(r21, "listedBecause"));
        Assert.Equal("true", R9Calc.S(r21, "problemsNoted"));
        Assert.Contains("Atmosphere alarm", R9Calc.S(r21, "problemsText") ?? string.Empty, StringComparison.Ordinal);
        Assert.Equal("by_date", R9Calc.S(r23, "listedBecause"));
        Assert.Equal("false", R9Calc.S(r23, "problemsNoted"));
        Assert.Equal("P-0021", R9Calc.S(r21, "permitNumber"));
        Assert.Equal(r.X.South, R9Calc.G(r21, "siteId"));
        Assert.Null(R9Calc.G(r21, "reviewedInRecordId"));
        Assert.Null(R9Calc.G(r23, "reviewedInRecordId"));
        Assert.Equal(In12Months(await LinkCreatedAsync(fx, r.X.Org, p21)), R9Calc.S(r21, "reviewDue"));
        Assert.Equal(In12Months(R12Prm.Ts(await R12Prm.RowAsync(fx, r.X.Org, p23), "issued_at")!.Value), R9Calc.S(r23, "reviewDue"));
    }

    // ============================================================================ F544 the link at cancel

    // Run 12 R2c (disclosed amendment, F684): S27, the system never creates a regulated record. With no open permit_program_review record at the
    // site, problem cancels create nothing and link nothing; the permits show on the review list as needing review (listed for problems,
    // unlinked). Every other assertion is kept: a permit without problems is not linked, and once the coordinator opens a review the next
    // problem permit joins that one site record.
    [Fact] // F544 / F684: with no open review, problem cancels create no permit_program_review record and no link; the permits are listed as needing review; a later problem permit joins the review the coordinator opened; a permit without problems is not linked
    public async Task SAF49_F544_GivenProblemCancels_WhenNoReviewOpen_ThenSiteRecordCreatedAndLinked()
    {
        var r = await R12Prc.ReviewWorldAsync(fx, "f544a");
        Assert.Equal(0L, await R12Prc.ReviewRecordsAsync(fx, r.X.Org, r.X.South));
        var p21 = await R12Prc.CancelledAsync(fx, r, "P-0021", Alarm);
        var p22 = await R12Prc.CancelledAsync(fx, r, "P-0022", "Attendant radio failed at 10:05");
        var p23 = await R12Prc.CancelledAsync(fx, r, "P-0023", null);

        Assert.Equal(0L, await R12Prc.ReviewRecordsAsync(fx, r.X.Org, r.X.South));
        Assert.Empty(await R12Prc.ReviewLinksAsync(fx, r.X.Org, p21));
        Assert.Empty(await R12Prc.ReviewLinksAsync(fx, r.X.Org, p22));
        var open = await R12Prc.ReviewRowsAsync(r.Ines.Client, Range(r) + "&needsReview=true");
        foreach (var p in new[] { p21, p22 })
        {
            var row = R12Prc.RowOf(open, p);
            Assert.True(row is not null, $"{p} needs review (unlinked)");
            Assert.Equal("problems", R9Calc.S(row, "listedBecause"));
            Assert.Null(R9Calc.G(row, "reviewedInRecordId"));
        }

        var rec = await R12Prc.ReviewAsync(fx, r);
        var p24 = await R12Prc.CancelledAsync(fx, r, "P-0024", "Gas meter alarm during entry");
        var l24 = await R12Prc.ReviewLinksAsync(fx, r.X.Org, p24);
        Assert.True(l24.Count == 1, $"P-0024 is linked once: {string.Join(" || ", l24)}");
        var f = l24[0].Split('|');
        Assert.Equal(rec.ToString(), f[0]);
        Assert.Equal([R12Prc.ReviewType, r.X.South.ToString(), "open"], f[1..]);
        Assert.Empty(await R12Prc.ReviewLinksAsync(fx, r.X.Org, p23));
        Assert.Equal(1L, await R12Prc.ReviewRecordsAsync(fx, r.X.Org, r.X.South));
    }

    [Fact] // F544: when the coordinator already has an open review at the site, the problem permit is linked to it (no second record)
    public async Task SAF49_F544_GivenOpenReview_WhenProblemCancel_ThenLinkedToIt()
    {
        var r = await R12Prc.ReviewWorldAsync(fx, "f544b");
        var rec = await R12Prc.ReviewAsync(fx, r);
        var p21 = await R12Prc.CancelledAsync(fx, r, "P-0021", Alarm);
        var links = await R12Prc.ReviewLinksAsync(fx, r.X.Org, p21);
        Assert.True(links.Count == 1 && links[0].Split('|')[0] == rec.ToString(), $"P-0021 is linked to Ines's open review: {string.Join(" || ", links)}");
        Assert.Equal(1L, await R12Prc.ReviewRecordsAsync(fx, r.X.Org, r.X.South));
    }

    // ============================================================================ AC2 record a review

    [Fact] // SAF-49-AC2: Ines creates a permit_program_review, links P-0021 and P-0023 and signs (program_reviewed): the record is closed and locked, the list shows it as "reviewed in" for both, needsReview hides them, and a later edit is 409 record_locked with the addendum route named
    public async Task SAF49_AC2_GivenLinkedReview_WhenSigned_ThenClosedLockedAndListed()
    {
        var r = await R12Prc.ReviewWorldAsync(fx, "ac2");
        var p21 = await R12Prc.CancelledAsync(fx, r, "P-0021", Alarm);
        var p23 = await R12Prc.CancelledAsync(fx, r, "P-0023", null);
        var rec = await R12Prc.ReviewAsync(fx, r, "PR-2027-12");
        await R12Rec.CreatedAsync(await R12Prc.LinkPermitAsync(r.Ines.Client, rec, p21), "link P-0021");
        await R12Rec.CreatedAsync(await R12Prc.LinkPermitAsync(r.Ines.Client, rec, p23), "link P-0023");
        await R9Calc.OkAsync(await R12Prc.SignReviewAsync(fx, r.Ines, rec), "Ines signs the review");

        var lockRow = await R12Rec.LockRowAsync(fx, r.X.Org, rec);
        Assert.True(lockRow.Closed && lockRow.LockedAt is not null, $"closed and locked on signing (S5f, F501): {lockRow}");
        Assert.Equal(1L, await R12Prc.RecordSignaturesAsync(fx, r.X.Org, rec));

        var rows = await R12Prc.ReviewRowsAsync(r.Ines.Client, Range(r));
        foreach (var p in new[] { p21, p23 })
        {
            var row = R12Prc.RowOf(rows, p);
            Assert.True(row is not null, $"{p} still listed");
            Assert.Equal(rec, R9Calc.G(row, "reviewedInRecordId"));
            Assert.Equal("PR-2027-12", R9Calc.S(row, "reviewedInTitle"));
            Assert.NotNull(R9Calc.S(row, "reviewedOn"));
        }

        var open = await R12Prc.ReviewRowsAsync(r.Ines.Client, Range(r) + "&needsReview=true");
        Assert.Null(R12Prc.RowOf(open, p21));
        Assert.Null(R12Prc.RowOf(open, p23));

        var view = await R2Pack.GetAsync(r.Ines.Client, rec);
        await R9Calc.RefusedAsync(await R2Pack.PatchAsync(r.Ines.Client, rec, await R12Prc.ReviewFieldsAsync(fx, r.Ines.Id, "Edited after signing"), R2Pack.RowVersion(view)),
            409, R12Rec.RecordLocked, "addendum", "edit after signing");
    }

    [Fact] // SAF-49 needsReview: a permit linked only to an OPEN review still needs review; the filter keeps it
    public async Task SAF49_AC2_GivenOpenReviewOnly_WhenNeedsReview_ThenStillListed()
    {
        var r = await R12Prc.ReviewWorldAsync(fx, "ac2o");
        var p21 = await R12Prc.CancelledAsync(fx, r, "P-0021", Alarm);
        var rows = await R12Prc.ReviewRowsAsync(r.Ines.Client, Range(r) + "&needsReview=true");
        var row = R12Prc.RowOf(rows, p21);
        Assert.True(row is not null, "an open (unsigned) review does not count as reviewed");
        Assert.Null(R9Calc.G(row, "reviewedInRecordId"));
    }

    // ============================================================================ AC3 no permits

    [Fact] // SAF-49-AC3: signing a review with no linked permit is 422 review_needs_permits ("Link at least one permit that was reviewed"); no signature row, the record stays open; an ended link does not count
    public async Task SAF49_AC3_GivenNoLinkedPermit_WhenSigned_Then422NoSignature()
    {
        var r = await R12Prc.ReviewWorldAsync(fx, "ac3");
        var rec = await R12Prc.ReviewAsync(fx, r);
        await R9Calc.RefusedAsync(await R12Prc.SignReviewAsync(fx, r.Ines, rec), 422, R12Prc.ReviewNeedsPermits, "Link at least one permit that was reviewed", "sign without permits");
        Assert.Equal(0L, await R12Prc.RecordSignaturesAsync(fx, r.X.Org, rec));
        Assert.False((await R12Rec.LockRowAsync(fx, r.X.Org, rec)).Closed);

        var p23 = await R12Prc.CancelledAsync(fx, r, "P-0023", null);
        var link = await R12Rec.CreatedAsync(await R12Prc.LinkPermitAsync(r.Ines.Client, rec, p23), "link P-0023");
        await R9Calc.OkAsync(await R12Rec.EndLinkAsync(r.Ines.Client, rec, R9Calc.Id(link), "Linked by mistake (QA)"), "end the link");
        await R9Calc.RefusedAsync(await R12Prc.SignReviewAsync(fx, r.Ines, rec), 422, R12Prc.ReviewNeedsPermits, null, "sign with an ended link only");
        Assert.Equal(0L, await R12Prc.RecordSignaturesAsync(fx, r.X.Org, rec));
    }

    // ============================================================================ AC4 the reminder

    [Fact] // SAF-49-AC4 (N6): problem permits linked 13 months ago (P-0021, P-0024) are due: the sweep claims one reminder_log row each and sends ONE permit_program_review_due notice to Ines (Safety Coordinator at Plant 1) with one workorders.permit.review_reminder_sent; a second sweep the same day adds nothing; a permit linked 11 months ago (P-0025) and one covered by a closed review (P-0026) are not claimed
    public async Task SAF49_AC4_GivenDueLinks_WhenSweepRunsTwice_ThenOneNoticePerSitePerDay()
    {
        var r = await R12Prc.ReviewWorldAsync(fx, "ac4");
        var p21 = await R12Prc.CancelledAsync(fx, r, "P-0021", Alarm);
        var p24 = await R12Prc.CancelledAsync(fx, r, "P-0024", "Gas meter alarm during entry");
        var p25 = await R12Prc.CancelledAsync(fx, r, "P-0025", "Ventilation fan tripped");
        var p26 = await R12Prc.CancelledAsync(fx, r, "P-0026", "Rescue tripod missing");
        var reviewed = await R12Prc.ReviewAsync(fx, r, "PR-2026-11");
        await R12Rec.CreatedAsync(await R12Prc.LinkPermitAsync(r.Ines.Client, reviewed, p26), "link P-0026 to the closed review");
        await R9Calc.OkAsync(await R12Prc.SignReviewAsync(fx, r.Ines, reviewed), "Ines signs the review of P-0026");
        foreach (var p in new[] { p21, p24, p26 }) await R12Prc.AgeAsync(fx, p, 13);
        await R12Prc.AgeAsync(fx, p25, 11);

        await R12Prc.ProgramReviewJobAsync(r.X.Org, Now);
        Assert.Equal(1L, await R12Prc.ReviewClaimsAsync(fx, r.X.Org, p21));
        Assert.Equal(1L, await R12Prc.ReviewClaimsAsync(fx, r.X.Org, p24));
        Assert.Equal(0L, await R12Prc.ReviewClaimsAsync(fx, r.X.Org, p25));
        Assert.Equal(0L, await R12Prc.ReviewClaimsAsync(fx, r.X.Org, p26));
        Assert.Equal(1L, await R12Prc.NoticesOfTypeAsync(fx, r.X.Org, R12Prc.ProgramReviewDue, r.Ines.Id));
        Assert.Equal(0L, await R12Prc.NoticesOfTypeAsync(fx, r.X.Org, R12Prc.ProgramReviewDue, r.Dana.Id));
        Assert.Equal(1L, await R9Calc.AuditAsync(fx, r.X.Org, R12Prc.ReviewReminderSent));

        await R12Prc.ProgramReviewJobAsync(r.X.Org, Now.AddHours(1), times: 2);
        Assert.Equal(2L, await R12Prc.ReviewClaimsAsync(fx, r.X.Org));
        Assert.Equal(1L, await R12Prc.NoticesOfTypeAsync(fx, r.X.Org, R12Prc.ProgramReviewDue, r.Ines.Id));
        Assert.Equal(1L, await R9Calc.AuditAsync(fx, r.X.Org, R12Prc.ReviewReminderSent));
    }

    [Fact] // SAF-49-AC4 cross-org: Bravo's sweep never claims or notifies for Alpha's due permits; Alpha's sweep never notifies Bravo's coordinator
    public async Task SAF49_AC4_GivenTwoOrganizations_WhenSweeps_ThenEachOwnOnly()
    {
        var a = await R12Prc.ReviewWorldAsync(fx, "ac4a");
        var b = await R12Prc.ReviewWorldAsync(fx, "ac4b");
        var pa = await R12Prc.CancelledAsync(fx, a, "P-0021", Alarm);
        await R12Prc.AgeAsync(fx, pa, 13);
        await R12Prc.ProgramReviewJobAsync(b.X.Org, Now);
        Assert.Equal(0L, await R12Prc.ReviewClaimsAsync(fx, a.X.Org));
        Assert.Equal(0L, await R12Prc.ReviewClaimsAsync(fx, b.X.Org));
        Assert.Equal(0L, await R12Prc.NoticesOfTypeAsync(fx, b.X.Org, R12Prc.ProgramReviewDue, b.Ines.Id));
        await R12Prc.ProgramReviewJobAsync(a.X.Org, Now);
        Assert.Equal(1L, await R12Prc.ReviewClaimsAsync(fx, a.X.Org, pa));
        Assert.Equal(1L, await R12Prc.NoticesOfTypeAsync(fx, a.X.Org, R12Prc.ProgramReviewDue, a.Ines.Id));
        Assert.Equal(0L, await R12Prc.NoticesOfTypeAsync(fx, b.X.Org, R12Prc.ProgramReviewDue, b.Ines.Id));
    }

    // ============================================================================ AC5 isolation

    [Fact] // SAF-49-AC5: Bravo's administrator and an Alpha user outside Plant 1 get 404 for the Plant 1 list (same body as an unknown permit) and for the review record id (same body as an unknown record) and no row unfiltered; NC1 Ines sees both rows (200); NC2 Ines creates a review (201); no session 401; Luis without reports.view 403
    public async Task SAF49_AC5_GivenOutsiders_WhenListAndRecordRead_Then404_NC()
    {
        var r = await R12Prc.ReviewWorldAsync(fx, "ac5");
        var p21 = await R12Prc.CancelledAsync(fx, r, "P-0021", Alarm);
        var p23 = await R12Prc.CancelledAsync(fx, r, "P-0023", null);
        var rec = await R12Prc.ReviewAsync(fx, r);
        var bravo = await R12Prm.BravoAsync(fx, "rv-ac5");

        foreach (var (c, who) in new[] { (bravo.AdminA, "Bravo administrator"), (r.X.OutOfSite, "Alpha user outside Plant 1") })
        {
            Assert.Equal(await R12Prm.UnknownPermitBodyAsync(c), await R5.NotFoundAsync(await R12Prc.ReviewListAsync(c, Range(r)), $"{who}: the Plant 1 list"));
            Assert.Equal(await R12Rec.UnknownRecordAsync(c), await R5.NotFoundAsync(await c.GetAsync($"{R12Rec.PackRecords}/{rec}"), $"{who}: the review record"));
            var mine = await R12Prc.ReviewRowsAsync(c);
            Assert.Null(R12Prc.RowOf(mine, p21));
            Assert.Null(R12Prc.RowOf(mine, p23));
        }

        var rows = await R12Prc.ReviewRowsAsync(r.Ines.Client, Range(r)); // NC1
        Assert.NotNull(R12Prc.RowOf(rows, p21));
        Assert.NotNull(R12Prc.RowOf(rows, p23));
        Assert.Equal(HttpStatusCode.Created, (await R12Prc.CreateReviewAsync(r.Ines.Client, r.X.South, "PR-2027-02", await R12Prc.ReviewFieldsAsync(fx, r.Ines.Id))).StatusCode); // NC2

        Assert.Equal(HttpStatusCode.Unauthorized, (await R12Prc.ReviewListAsync(new ApiClient(Host(fx)), Range(r))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await R12Prc.ReviewListAsync(r.Luis.Client, Range(r))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await R12Prc.LinkPermitAsync(r.Ines.Client, rec, Guid.CreateVersion7())).StatusCode);
    }

    // ============================================================================ AC7 atomicity, replay

    [Fact] // SAF-49-AC7: when the lock audit row of the review's signature cannot be written, Ines's signature fails: no signature row and the record is neither closed nor locked; the same signature replayed with one operation id signs once
    public async Task SAF49_AC7_GivenAuditFails_WhenSigned_ThenNoSignatureNotClosed_ReplayOnce()
    {
        var r = await R12Prc.ReviewWorldAsync(fx, "ac7");
        var p21 = await R12Prc.CancelledAsync(fx, r, "P-0021", Alarm);
        var rec = await R12Prc.ReviewAsync(fx, r);
        await R12Rec.CreatedAsync(await R12Prc.LinkPermitAsync(r.Ines.Client, rec, p21), "link P-0021");

        var failed = await R9Calc.WithAuditRefusedAsync(fx, r.X.Org, R12Rec.Locked, () => R12Prc.SignReviewAsync(fx, r.Ines, rec));
        Assert.False(failed.IsSuccessStatusCode, $"the signature fails with its audit: {(int)failed.StatusCode}");
        Assert.Equal(0L, await R12Prc.RecordSignaturesAsync(fx, r.X.Org, rec));
        var row = await R12Rec.LockRowAsync(fx, r.X.Org, rec);
        Assert.False(row.Closed || row.LockedAt is not null, $"neither closed nor locked: {row}");

        var op = Guid.NewGuid().ToString();
        await R9Calc.OkAsync(await R12Prc.SignReviewAsync(fx, r.Ines, rec, op), "Ines signs");
        var replay = await R12Prc.SignReviewAsync(fx, r.Ines, rec, op);
        Assert.True(replay.IsSuccessStatusCode || replay.StatusCode == HttpStatusCode.Conflict, $"the replay never signs twice: {(int)replay.StatusCode}");
        Assert.Equal(1L, await R12Prc.RecordSignaturesAsync(fx, r.X.Org, rec));
        Assert.Equal(1L, await R9Calc.AuditAsync(fx, r.X.Org, R12Rec.Locked, rec));
    }

    // ============================================================================ the register report (RW-CM-06, S25)

    [Fact] // SAF-49 design / D-16: the compliance report cmp_permit_register is available (no longer the stub) and its live run at Plant 1 lists P-0021 with problems noted
    public async Task SAF49_Report_GivenPermitRegister_WhenRun_ThenAvailableWithRows()
    {
        var r = await R12Prc.ReviewWorldAsync(fx, "rep");
        await R12Prc.CancelledAsync(fx, r, "P-0021", Alarm);
        var list = await R9Calc.ListAsync(r.Ines.Client, $"{R12Prm.V1}/reports/compliance");
        var entry = list.FirstOrDefault(i => R9Calc.S(i, "code") == "cmp_permit_register");
        Assert.True(entry is not null, "the register is in the compliance catalog");
        Assert.Equal("true", R9Calc.S(entry, "available"));

        var run = await R9Calc.OkAsync(await r.Ines.Client.GetAsync($"{R12Prm.V1}/reports/compliance/cmp_permit_register?siteId={r.X.South}"), "run the register");
        Assert.Equal("true", R9Calc.S(run, "available"));
        Assert.Contains("P-0021", run["rows"]?.ToJsonString() ?? string.Empty, StringComparison.Ordinal);
    }
}
