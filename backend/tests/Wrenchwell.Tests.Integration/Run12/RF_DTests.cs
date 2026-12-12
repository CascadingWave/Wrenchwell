using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Wrenchwell.Modules.Reporting;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run12.R12Insp;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 review fix cluster D (QA, red first; head a41a6eaa): work\fixitems_r3.txt items 1 to 7 and the Developer's own O-1. Each item has a
/// red-first test, a sibling-path test and a cross-org test (another organization's id or site answers the same 404 body as an unknown one),
/// except where stated. Item O-1's frontend half is frontend/src/app/features/safety/safety-rf-d.spec.ts. Synthetic data only; the R12Insp
/// world (I1 dates moved one year; ECP-014 approved 2027-01-05 at Plant 1 = x.South, due 2028-01-05). QA contract (each lives here once):
/// RD1 (item 1, MEDIUM, RS scope). cmp_clock_breaches (GET /reports/compliance/cmp_clock_breaches) and the clock_breaches dataset (catalog
///     RW-CM-03, GET /reports/catalog/RW-CM-03/run) show a review-task clock whose subject is a pack record only to a caller who may see that
///     record: pack_records.view at the record's site AND the record's type not hidden from them (PEN-32 visibility rule). A caller with
///     work_orders.view and no pack_records.view (or one the record type is hidden from) gets no such row: no id, no identifier, no title, no
///     dates (in this world there is no work-order clock, so their rows are empty and the summary counts no breach). A pack-record viewer at
///     the site gets the row. Another organization asking the site answers the same 404 body as an unknown site id.
/// RD2 (item 2, MEDIUM, RS scope). The inspection register (cmp_lockout_inspections) row of a procedure at a site takes its last inspection
///     date, inspector and open deviation count only from inspections recorded AT THAT SITE: an inspection of the same procedure recorded at
///     Main Plant never shows on the Plant 1 row. Set-up (disclosed): since ruling F759 the API refuses an inspection away from the
///     procedure's site (RD8), so the Main Plant inspection models a legacy row: recorded at Plant 1 through the API (performed_by Mo, one
///     deviation), then moved to Main Plant and marked certified by set-up SQL (site_id, locked_at, a placeholder locked_by_signature_id with no
///     signature row, status locked; triggers and FK checks off in replica mode), so that no inspection clock is renewed by it.
/// RD8 (ruling F759, RS scope; QA finding). A lockout_inspection must be at its procedure's site: creating one at Main Plant for ECP-014
///     (registered at Plant 1) is 422 <c>inspection_site_mismatch</c> (also for an all-sites administrator) and nothing is created (no record,
///     no stamped link, no roster, no records.packrecord.created); consequently certification never completes another site's clock task. A
///     create at the procedure's site is 201. Another organization naming Alpha's procedure gets the same answer as an unknown procedure id
///     and nothing is created.
/// RD3 (item 3, MEDIUM). A second follow-up of the SAME kind on the same open deviation (a double click: a new X-Client-Operation-Id each
///     time) is 409 <c>deviation_followup_exists</c> (QA code) and creates nothing (no work order, no review task, no link); the other kind
///     still works; the same X-Client-Operation-Id replays the first answer (the same work order).
/// RD4 (item 4). The procedure-user set counts a pinning work order's assignees only for a pin (assets.documentpin.moved) inside the 12-month
///     window of the inspection date AND at the inspection record's site: a person pinned at Main Plant, or 13 months before, is not excluded.
///     Read through GET /pack-records/{id}/eligible-inspectors as an editor (items and excluded).
/// RD5 (item 5). The early-warning coordinators exclude a Safety Coordinator role assignment whose effective_from is in the future (set-up SQL,
///     triggers off: effective_from 2099-01-01); a coordinator in force gets the inspection_due notice.
/// RD6 (item 6). The pack tile/report code pattern escapes the dot: a code with any other character where the family dot goes ("safety-x",
///     "safety x", "safety/x", "safety:x") is refused "must be a lower-case code"; "safety.inspections_overdue" and "cmp_permit_register"
///     pass. Pure validation (DashboardTilesPackHandler and ReportDefinitionsPackHandler .Validate); cross-org not applicable (no organization).
/// RD7 (item 7). (a) The procedure of an inspection is immutable UNCONDITIONALLY: also when the stored record carries no procedure value
///     (set-up SQL removes it; triggers off), a PATCH that sets one is refused 422 "The procedure of an inspection is set when the inspection
///     is opened."; changing it to another procedure stays refused; a PATCH that keeps it is accepted. (b) An occurred_at edit that changes the
///     revision in force is 409 <c>inspection_revision_changed</c> (QA code; the option pinned is REFUSAL, not restamping), the field and the
///     stamped document_revision link unchanged; an edit inside the same revision is accepted. (c) A marker is activated only by a signature
///     on slot 1 (InspectionRecordRules.SlotSignedAsync driven directly with slot 2 leaves it proposed; slot 1 activates). (d) and (e)
///     (InspectionDateAsync reuse in InspectionCertificationService; DeclaredReports effective content version and per-request cache): NO
///     behavioural test: refactors with no observable change (reviewed: the certificate date and the declared report list are already pinned by
///     R3CertificationTests and R3RegisterTests).
/// RDO1 (O-1). GET /pack-records/{id} carries <c>eligibleInspectorsApplicable</c>: true for a lockout_inspection (a slot excludes the
///     procedure-user set and requires the inspector qualification), false for a procedure_inspection_marker (its only exclusion is the
///     record creator; no qualification).
/// </summary>
public sealed class RF_DTests(TestDatabase fx)
{
    private const string FollowUpExists = "deviation_followup_exists";
    private const string RevisionChanged = "inspection_revision_changed";
    private const string ProcedureFixedText = "The procedure of an inspection is set when the inspection is opened.";
    private static readonly DateTimeOffset Feb10 = Chi(2027, 2, 10, 13, 30);
    private static readonly string[] ReportVerbs = ["reports.view", "reports.export", "work_orders.view", "work_orders.export"];

    private static void Yes(Dictionary<string, object?> f)
    {
        f["deviations_found"] = "yes";
        f["result"] = "deviations_found";
    }

    /// <summary>Status and body (traceId removed) of a refusal, to compare another organization's answer with an unknown id's.</summary>
    private static async Task<string> ShapeAsync(HttpResponseMessage res)
    {
        var text = await res.Content.ReadAsStringAsync();
        text = Regex.Replace(text, "\"traceId\"\\s*:\\s*\"[^\"]*\",?", string.Empty);
        return $"{(int)res.StatusCode} {text}";
    }

    // ================================================================================= RD1 (item 1): clock breaches gated on pack-record visibility

    private const string Breaches = Compliance + "/cmp_clock_breaches";
    private const string Catalog = R2Pack.V1 + "/reports/catalog/RW-CM-03/run";

    private sealed record B(World W, Guid Clock, string HeaderType);

    /// <summary>ECP-014 never inspected; the daily breach job on 2028-01-10 breaches its review-task clock (due 2028-01-05). No work order exists.</summary>
    private async Task<B> BreachedAsync(string key)
    {
        var w = await WorldAsync(fx, key);
        await DailyBreachAsync(w.Org, Chi(2028, 1, 10, 9));
        Now = Chi(2028, 1, 10, 10);
        var clocks = await fx.AsAppAsync(w.Org, c => Sql.RowsAsync(c, """
            SELECT k.id::text FROM app.work_order_clock k JOIN app.review_task t ON t.org_id = k.org_id AND t.id = k.subject_id
            WHERE k.subject_kind = 'review_task' AND k.breached_at IS NOT NULL AND t.subject_kind = 'pack_record' AND t.subject_id = ANY(@h)
            """, ("h", w.Headers.ToArray())));
        Assert.True(clocks.Count == 1, $"set-up: one breached review-task clock on ECP-014: {string.Join(", ", clocks)}");
        var type = await fx.AsAppAsync(w.Org, c => Sql.ScalarAsync<string>(c,
            "SELECT t.code FROM app.pack_record p JOIN rules.record_type t ON t.id = p.record_type_id WHERE p.id = @h", ("h", w.Headers[0])));
        return new B(w, Guid.Parse(clocks[0]), type);
    }

    private static async Task<JsonObject> RunAsync(ApiClient c, string url, Guid site, string what) =>
        await R9Calc.OkAsync(await c.GetAsync($"{url}?page=1&pageSize=200&siteId={site}"), what);

    private static void NoPackRow(JsonObject run, B b, string what)
    {
        var text = run.ToJsonString();
        Assert.True(R9Calc.Items(run).Length == 0, $"{what}: no row (no work-order clock exists; the pack-record breach is not theirs to see): {text}");
        Assert.DoesNotContain(b.Clock.ToString(), text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("ECP-014", text, StringComparison.Ordinal);
        Assert.DoesNotContain("2028-01-05", text, StringComparison.Ordinal);
    }

    [Fact] // item 1 (red): Wes (reports, work_orders.view and export at Plant 1, NO pack_records.view) runs cmp_clock_breaches and RW-CM-03 at Plant 1: no pack-record row (today the ECP-014 review-task breach with its identifier and dates); the summary counts no breach
    public async Task RD1_GivenWorkOrdersViewOnly_WhenClockBreachesRun_ThenNoPackRecordRow()
    {
        var b = await BreachedAsync("rd1a");
        var wes = await R4P.PersonAsync(fx, b.W.X, "Wes", [b.W.X.South], ReportVerbs);
        var report = await RunAsync(wes.Client, Breaches, b.W.X.South, "cmp_clock_breaches by a work-order viewer");
        NoPackRow(report, b, "cmp_clock_breaches, work_orders.view only");
        var breaches = report["summary"]?["breaches"];
        Assert.True(breaches is null || breaches.GetValue<long>() == 0, "the summary counts no pack-record breach: " + report.ToJsonString());
        NoPackRow(await RunAsync(wes.Client, Catalog, b.W.X.South, "RW-CM-03 by a work-order viewer"), b, "RW-CM-03 (ds_clock_breaches), work_orders.view only");
    }

    [Fact] // item 1 (red, PEN-32): Hal holds pack_records.view at Plant 1 but the procedure header type is visible only to another role: no pack-record row in either report
    public async Task RD1_GivenRecordTypeHiddenByVisibilityRule_WhenClockBreachesRun_ThenNoPackRecordRow()
    {
        var b = await BreachedAsync("rd1h");
        var other = await R4P.RoleAsync(b.W.X, "pack_records.view");
        await R4P.RuleOkAsync(b.W.X.AdminA, "record_type", b.HeaderType, null, other, "visible_only");
        var hal = await R4P.PersonAsync(fx, b.W.X, "Hal", [b.W.X.South], [.. ReportVerbs, "pack_records.view"]);
        Assert.Equal(await R12Rec.UnknownRecordAsync(hal.Client), await R12Rec.NotFoundAsync(await hal.Client.GetAsync(RecordPath(b.W.Headers[0])), "Hal reads the hidden header"));
        NoPackRow(await RunAsync(hal.Client, Breaches, b.W.X.South, "cmp_clock_breaches, type hidden"), b, "cmp_clock_breaches, type hidden");
        NoPackRow(await RunAsync(hal.Client, Catalog, b.W.X.South, "RW-CM-03, type hidden"), b, "RW-CM-03, type hidden");
    }

    [Fact] // item 1 sibling: Pia (the same verbs plus pack_records.view at Plant 1, no rule) sees the ECP-014 review-task row in cmp_clock_breaches (id, subjectKind review_task, label ECP-014) and a row in RW-CM-03
    public async Task RD1_Sibling_GivenPackRecordsViewAtTheSite_WhenClockBreachesRun_ThenThePackRecordRow()
    {
        var b = await BreachedAsync("rd1s");
        var pia = await R4P.PersonAsync(fx, b.W.X, "Pia", [b.W.X.South], [.. ReportVerbs, "pack_records.view"]);
        var rows = R9Calc.Items(await RunAsync(pia.Client, Breaches, b.W.X.South, "cmp_clock_breaches by a pack-record viewer"));
        var row = rows.SingleOrDefault(r => R9Calc.G(r, "id") == b.Clock);
        Assert.True(row is not null, "the review-task breach is listed: " + new JsonArray([.. rows.Select(r => r.DeepClone())]).ToJsonString());
        Assert.Equal("review_task", R9Calc.S(row, "subjectKind"));
        Assert.Contains("ECP-014", R9Calc.S(row, "subjectLabel") ?? string.Empty, StringComparison.Ordinal);
        Assert.NotEmpty(R9Calc.Items(await RunAsync(pia.Client, Catalog, b.W.X.South, "RW-CM-03 by a pack-record viewer")));
    }

    [Fact] // item 1 cross-org: Bravo's administrator asking either report for Alpha's Plant 1 gets the same answer as for an unknown site id (404 body); never a row
    public async Task RD1_CrossOrg_GivenAlphaSite_WhenBravoRunsClockBreaches_ThenUnknownSiteAnswer()
    {
        var b = await BreachedAsync("rd1-iso");
        var bravo = await R12Pack.OrgAsync(fx, "rd1-bravo", Now);
        foreach (var url in new[] { Breaches, Catalog })
        {
            var unknown = await R12Rec.NotFoundAsync(await bravo.AdminA.GetAsync($"{url}?page=1&pageSize=200&siteId={Guid.CreateVersion7()}"), "unknown site " + url);
            var alpha = await R12Rec.NotFoundAsync(await bravo.AdminA.GetAsync($"{url}?page=1&pageSize=200&siteId={b.W.X.South}"), "Alpha's site " + url);
            Assert.Equal(unknown, alpha);
            Assert.DoesNotContain("ECP-014", alpha, StringComparison.Ordinal);
        }
    }

    // ================================================================================= RD2 (item 2): the register reads its own site only

    /// <summary>
    /// An ECP-014 inspection performed by Mo (inspector at Main Plant only, qualified on ECP-099) on <paramref name="at"/> with one open
    /// deviation, standing at Main Plant. Since ruling F759 (an inspection record must be at the procedure's site; RD8) the API refuses that
    /// create, so it models a legacy row: Bao records it at Plant 1 through the API (performed_by Mo) with its deviation, then set-up SQL
    /// (replica mode: triggers and FK checks off) moves it to Main Plant and marks it certified (locked_at, placeholder
    /// locked_by_signature_id, status locked) without renewing any clock. The record id.
    /// </summary>
    private async Task<Guid> MainInspectionAsync(World w, DateTimeOffset at)
    {
        var mo = await R4P.PersonAsync(fx, w.X, "Mo", [w.X.Main], InspectorVerbs);
        await R12Proc.ScopedAsync(fx, w.L, mo.Id, w.OtherDoc, 1, "authorized", "2027-01-05");
        Now = at.AddMinutes(30);
        var rec = R9Calc.Id(await R12Rec.CreatedAsync(await CreateAsync(w.Bao.Client, w, Fields(w, mo.Id, at, Yes), "INS-MAIN-0001"),
            "the ECP-014 inspection performed by Mo"));
        await R12Rec.CreatedAsync(await DeviationAsync(w.Bao.Client, rec, "Main Plant: guard interlock bypass found"), "Main Plant deviation");
        Assert.Equal(1, await fx.SuperExecWithoutTriggersAsync(
            "UPDATE app.pack_record SET site_id = @main, locked_at = @at, locked_by_signature_id = @sig, status = 'locked' WHERE id = @r",
            ("main", w.X.Main), ("at", at.AddHours(1)), ("sig", Guid.CreateVersion7()), ("r", rec)));
        return rec;
    }

    private static async Task<JsonObject> SouthRowAsync(World w, ApiClient c, string what)
    {
        var code = await ReportCodeAsync(w.Priti.Client);
        var row = RowOf(await RowsAsync(c, code, w.X.South), "ECP-014");
        Assert.True(row is not null, $"{what}: the ECP-014 row at Plant 1");
        return row!;
    }

    [Fact] // item 2 (red): ECP-014 inspected only at Main Plant (2027-03-01, Mo, one open deviation): Priti's Plant 1 row shows no last inspection, no inspector and 0 open deviations (today Main Plant's date, Mo and 1); the same for administrator A asking Plant 1
    public async Task RD2_GivenInspectionAtAnotherSite_WhenRegisterRun_ThenTheSiteRowShowsNoneOfIt()
    {
        var w = await WorldAsync(fx, "rd2a");
        await MainInspectionAsync(w, Chi(2027, 3, 1, 10));
        Now = Chi(2027, 3, 10, 9);
        foreach (var (c, who) in new[] { (w.Priti.Client, "Priti (Plant 1)"), (w.X.AdminA, "administrator A (all sites) asking Plant 1") })
        {
            var row = await SouthRowAsync(w, c, who);
            Assert.True(R9Calc.S(row, "lastInspectionDate") is null, $"{who}: no last inspection from Main Plant: {row.ToJsonString()}");
            Assert.True(R9Calc.S(row, "inspector") is null, $"{who}: no inspector from Main Plant: {row.ToJsonString()}");
            Assert.Equal("0", R9Calc.S(row, "openDeviations"));
            Assert.Equal("never_inspected", R9Calc.S(row, "status"));
            Assert.DoesNotContain("Mo ", row.ToJsonString(), StringComparison.Ordinal);
        }
    }

    [Fact] // item 2 sibling: ECP-014 certified at Plant 1 by Bao on 2027-02-10 and inspected later at Main Plant (2027-03-01, Mo, one deviation): the Plant 1 row shows Bao, 2027-02-10 and 0 open deviations
    public async Task RD2_Sibling_GivenInspectionsAtBothSites_WhenRegisterRun_ThenTheOwnSiteInspection()
    {
        var w = await WorldAsync(fx, "rd2s");
        await CertifiedAsync(fx, w, Feb10);
        await MainInspectionAsync(w, Chi(2027, 3, 1, 10));
        Now = Chi(2027, 3, 10, 9);
        var row = await SouthRowAsync(w, w.Priti.Client, "Priti");
        Assert.Equal("2027-02-10", R9Calc.S(row, "lastInspectionDate"));
        Assert.Contains(w.Bao.Name, R9Calc.S(row, "inspector") ?? string.Empty, StringComparison.Ordinal);
        Assert.Equal("0", R9Calc.S(row, "openDeviations"));
    }

    [Fact] // item 2 cross-org: Bravo's administrator asking the register for Alpha's Plant 1 gets the same answer as for an unknown site id; no Alpha identifier
    public async Task RD2_CrossOrg_GivenAlphaSite_WhenBravoRunsRegister_ThenUnknownSiteAnswer()
    {
        var w = await WorldAsync(fx, "rd2-iso");
        var code = await ReportCodeAsync(w.Priti.Client);
        var bravo = await R12Pack.OrgAsync(fx, "rd2-bravo", Now);
        var unknown = await ShapeAsync(await bravo.AdminA.GetAsync($"{Compliance}/{code}?page=1&pageSize=50&siteId={Guid.CreateVersion7()}"));
        var alpha = await ShapeAsync(await bravo.AdminA.GetAsync($"{Compliance}/{code}?page=1&pageSize=50&siteId={w.X.South}"));
        Assert.Equal(unknown, alpha);
        Assert.StartsWith("404", alpha, StringComparison.Ordinal);
        Assert.DoesNotContain("ECP-0", alpha, StringComparison.Ordinal);
    }

    // ================================================================================= RD3 (item 3): one follow-up of a kind per deviation

    private async Task<(World W, Guid Rec, Guid Dev)> OpenDeviationAsync(string key)
    {
        var w = await WorldAsync(fx, key);
        var rec = await RecordAsync(w, Feb10, Yes);
        var dev = R9Calc.Id(await R12Rec.CreatedAsync(await R12Insp.DeviationAsync(w.Bao.Client, rec, "Step 6 lockout point missing from procedure"), "record the deviation"));
        return (w, rec, dev);
    }

    private Task<long> OrdersAsync(Guid org) => fx.CountAsync(org, "SELECT count(*) FROM app.work_order");

    private Task<long> RetrainingTasksAsync(Guid org, Guid rec) => fx.CountAsync(org, """
        SELECT count(*) FROM app.review_task t JOIN app.review_task_template tt ON tt.id = t.template_id WHERE tt.code = @c AND t.subject_id = @r
        """, ("c", RetrainingTemplate), ("r", rec));

    private async Task<int> LinksOfKindAsync(Guid org, Guid rec, string kind) => (await LinkRowsAsync(fx, org, rec)).Count(l => l.StartsWith(kind + "|", StringComparison.Ordinal));

    [Fact] // item 3 (red): the work-order follow-up clicked twice (two operation ids): the second is 409 deviation_followup_exists; one corrective work order, one work_order link
    public async Task RD3_GivenWorkOrderFollowUp_WhenClickedTwice_Then409AndOneOrder()
    {
        var (w, rec, dev) = await OpenDeviationAsync("rd3a");
        await R12Rec.CreatedAsync(await FollowUpAsync(w.Bao.Client, rec, dev, "work_order"), "first work-order follow-up");
        var orders = await OrdersAsync(w.Org);
        await R9Calc.RefusedAsync(await FollowUpAsync(w.Bao.Client, rec, dev, "work_order"), 409, FollowUpExists, null, "second work-order follow-up");
        Assert.Equal(orders, await OrdersAsync(w.Org));
        Assert.Equal(1, await LinksOfKindAsync(w.Org, rec, "work_order"));
    }

    [Fact] // item 3 (red): the retraining follow-up clicked twice: the second is 409 deviation_followup_exists; one retraining task, one review_task link
    public async Task RD3_GivenRetrainingFollowUp_WhenClickedTwice_Then409AndOneTask()
    {
        var (w, rec, dev) = await OpenDeviationAsync("rd3b");
        await R12Rec.CreatedAsync(await FollowUpAsync(w.Bao.Client, rec, dev, "retraining", w.Priti.Id), "first retraining follow-up");
        await R9Calc.RefusedAsync(await FollowUpAsync(w.Bao.Client, rec, dev, "retraining", w.Priti.Id), 409, FollowUpExists, null, "second retraining follow-up");
        Assert.Equal(1L, await RetrainingTasksAsync(w.Org, rec));
        Assert.Equal(1, await LinksOfKindAsync(w.Org, rec, "review_task"));
    }

    [Fact] // item 3 sibling: a work-order follow-up then a retraining follow-up on the same deviation both work; the same operation id replays the first answer (same order), no second order
    public async Task RD3_Sibling_GivenOtherKindOrSameOperationId_WhenFollowedUp_ThenAllowedOrReplayed()
    {
        const string op = "0192f0aa-3100-7000-8000-00000000d3a1";
        var (w, rec, dev) = await OpenDeviationAsync("rd3s");
        var first = await R12Rec.CreatedAsync(await FollowUpAsync(w.Bao.Client, rec, dev, "work_order", op: op), "work-order follow-up");
        var orders = await OrdersAsync(w.Org);
        var replay = await R9Calc.OkAsync(await FollowUpAsync(w.Bao.Client, rec, dev, "work_order", op: op), "the same operation id replays");
        Assert.Equal(R9Calc.G(first, "workOrderId"), R9Calc.G(replay, "workOrderId"));
        Assert.Equal(orders, await OrdersAsync(w.Org));
        await R12Rec.CreatedAsync(await FollowUpAsync(w.Bao.Client, rec, dev, "retraining", w.Priti.Id), "the other kind (retraining) still works");
        Assert.Equal(1, await LinksOfKindAsync(w.Org, rec, "work_order"));
        Assert.Equal(1, await LinksOfKindAsync(w.Org, rec, "review_task"));
    }

    [Fact] // item 3 cross-org: Bravo's administrator following up Alpha's deviation gets the same 404 body as a random record; nothing is created
    public async Task RD3_CrossOrg_GivenAlphaDeviation_WhenBravoFollowsUp_ThenUnknownId404()
    {
        var (w, rec, dev) = await OpenDeviationAsync("rd3-iso");
        var bravo = await R12Pack.OrgAsync(fx, "rd3-bravo", Now);
        var orders = await OrdersAsync(w.Org);
        var unknown = await R12Rec.NotFoundAsync(await FollowUpAsync(bravo.AdminA, Guid.CreateVersion7(), dev, "work_order"), "random record");
        Assert.Equal(unknown, await R12Rec.NotFoundAsync(await FollowUpAsync(bravo.AdminA, rec, dev, "work_order"), "Bravo follows up Alpha's deviation"));
        Assert.Equal(orders, await OrdersAsync(w.Org));
        Assert.Equal(0, await LinksOfKindAsync(w.Org, rec, "work_order"));
    }

    // ================================================================================= RD4 (item 4): pins count in the window and at the site

    /// <summary>A work order on <paramref name="asset"/> assigned to <paramref name="assignee"/> and pinned (safety panel acknowledged) at <paramref name="at"/> (R3InspectorTests set-up).</summary>
    private async Task PinnedByAsync(World w, R2Pack.Person assignee, Guid asset, DateTimeOffset at, string title)
    {
        Now = at.AddHours(-1);
        var wo = await R12Proc.OrderOnAsync(fx, w.X, asset, title);
        var assign = await R12Proc.AssignAsync(w.X.AdminA, wo, assignee.Id, ack: true, reason: "Only qualified fitter on shift (QA)");
        Assert.True(assign.IsSuccessStatusCode, $"assign {title}: {(int)assign.StatusCode} {await assign.Content.ReadAsStringAsync()}");
        await R9Calc.OkAsync(await R12Proc.MoveAsync(w.X.AdminA, wo, "approve"), "approve " + title);
        Now = at;
        await R9Calc.OkAsync(await R12Proc.AckAsync(assignee.Client, wo), "the assignee acknowledges " + title);
    }

    private Task<long> PinsAsync(Guid org, Guid doc, Guid site) => fx.CountAsync(org,
        "SELECT count(*) FROM audit.audit_event WHERE action = @a AND new_value ->> 'document_id' = @d AND site_id = @s", ("a", R12Proc.PinMoved), ("d", doc.ToString()), ("s", site));

    private async Task<R2Pack.Person> QualifiedAsync(World w, string who, Guid[] sites)
    {
        var p = await R4P.PersonAsync(fx, w.X, who, sites, InspectorVerbs);
        await R12Proc.ScopedAsync(fx, w.L, p.Id, w.OtherDoc, 1, "authorized", "2027-01-05");
        return p;
    }

    private async Task<(JsonObject[] Items, JsonObject[] Excluded)> EligibleAsync(World w, Guid rec)
    {
        var body = await R9Calc.OkAsync(await w.Bao.Client.GetAsync(EligiblePath(rec)), "Bao (editor) reads the eligible inspectors");
        return (R9Calc.Items(body), body["excluded"] is JsonArray a ? [.. a.OfType<JsonObject>()] : []);
    }

    [Fact] // item 4 (red): Carl was assigned to and pinned ECP-014 on an order at MAIN PLANT (2027-09-14); the 2028-02-10 inspection is at Plant 1: Carl is eligible, not excluded work_order_assignee_12m (today excluded: the site is ignored)
    public async Task RD4_GivenPinAtAnotherSite_WhenEligibleRead_ThenNotExcluded()
    {
        var w = await WorldAsync(fx, "rd4a");
        await R12Rec.ShippedOnAsync(fx, w.X, w.X.Main);
        await R9Calc.OkAsync(await R12Proc.LinkAssetAsync(w.X.AdminA, w.Doc, w.Press9), "ECP-014 covers Press 9 (Main Plant)");
        var carl = await QualifiedAsync(w, "Carl", [w.X.South, w.X.Main]);
        await PinnedByAsync(w, carl, w.Press9, Chi(2027, 9, 14, 8), "WO-5410 ram seal (Main Plant)");
        Assert.True(await PinsAsync(w.Org, w.Doc, w.X.Main) >= 1, "set-up: the pin was recorded at Main Plant");
        var gina = await QualifiedAsync(w, "Gina", [w.X.South]);
        var rec = await RecordAsync(w, Chi(2028, 2, 10, 9), by: gina);
        var (items, excluded) = await EligibleAsync(w, rec);
        Assert.DoesNotContain(excluded, e => R9Calc.G(e, "userId") == carl.Id);
        Assert.Contains(items, i => R9Calc.G(i, "userId") == carl.Id);
    }

    [Fact] // item 4 sibling (guard): at Plant 1, Carl pinned 2027-09-14 (inside the window) is excluded work_order_assignee_12m; Dee pinned 2027-01-09 (13 months before 2028-02-10) is eligible
    public async Task RD4_Sibling_GivenPinsAtTheSiteInsideAndOutsideTheWindow_WhenEligibleRead_ThenOnlyTheInsideOneExcluded()
    {
        var w = await WorldAsync(fx, "rd4s");
        await R9Calc.OkAsync(await R12Proc.LinkAssetAsync(w.L.Marcus.Client, w.Doc, w.Press4), "ECP-014 covers Press 4");
        var dee = await QualifiedAsync(w, "Dee", [w.X.South]);
        var carl = await QualifiedAsync(w, "Carl", [w.X.South]);
        await PinnedByAsync(w, dee, w.Press4, Chi(2027, 1, 9, 8), "WO-4801 die change (13 months before)");
        await PinnedByAsync(w, carl, w.Press4, Chi(2027, 9, 14, 8), "WO-5410 ram seal");
        var gina = await QualifiedAsync(w, "Gina", [w.X.South]);
        var rec = await RecordAsync(w, Chi(2028, 2, 10, 9), by: gina);
        var (items, excluded) = await EligibleAsync(w, rec);
        var c = excluded.SingleOrDefault(e => R9Calc.G(e, "userId") == carl.Id);
        Assert.True(c is not null, "Carl (pinned inside the window at the site) is excluded");
        Assert.Equal("work_order_assignee_12m", R9Calc.S(c, "reasonSet"));
        Assert.DoesNotContain(excluded, e => R9Calc.G(e, "userId") == dee.Id);
        Assert.Contains(items, i => R9Calc.G(i, "userId") == dee.Id);
    }

    [Fact] // item 4 cross-org: Bravo's administrator reading Alpha's eligible inspectors gets the unknown-id 404 body; no Alpha name
    public async Task RD4_CrossOrg_GivenAlphaRecord_WhenBravoReadsEligible_ThenUnknownId404()
    {
        var w = await WorldAsync(fx, "rd4-iso");
        var rec = await RecordAsync(w, Feb10);
        var bravo = await R12Pack.OrgAsync(fx, "rd4-bravo", Now);
        var body = await R12Rec.NotFoundAsync(await bravo.AdminA.GetAsync(EligiblePath(rec)), "Bravo reads Alpha's eligible inspectors");
        Assert.Equal(await UnknownBodyAsync(bravo.AdminA, EligiblePath), body);
        Assert.DoesNotContain(w.Bao.Name, body, StringComparison.Ordinal);
    }

    // ================================================================================= RD5 (item 5): coordinators in force only

    /// <summary>Fay, a second Safety Coordinator of Plant 1 whose role assignment starts on 2099-01-01 (set-up SQL, triggers off).</summary>
    private async Task<R2Pack.Person> FutureCoordinatorAsync(World w)
    {
        var fay = await R4P.PersonAsync(fx, w.X, "Fay", [w.X.South], CoordinatorVerbs);
        await R12Rec.CreatedAsync(await R12Rec.InstantiateAsync(w.X.AdminA, "safety_coordinator", fay.Id, w.X.South, "Safety coordinator of Plant 1 from 2099 (QA)"), "Fay is a future coordinator");
        var moved = await fx.SuperExecWithoutTriggersAsync("""
            UPDATE app.role_assignment a SET effective_from = TIMESTAMPTZ '2099-01-01 00:00:00+00'
            WHERE a.org_id = @o AND a.user_id = @u AND a.effective_to IS NULL
              AND EXISTS (SELECT 1 FROM app.role r WHERE r.org_id = a.org_id AND r.id = a.role_id AND r.template_code = 'safety_coordinator')
            """, ("o", w.Org), ("u", fay.Id));
        Assert.True(moved == 1, $"set-up: Fay's coordinator assignment starts in 2099 ({moved} rows)");
        return fay;
    }

    private static Task EarlyWarningAsync(Guid org, DateTimeOffset at) =>
        JobAsync(JobType("InspectionEarlyWarningJob") is not null ? "InspectionEarlyWarningJob" : "ReminderJobs", org, at);

    [Fact] // item 5 (red): at the 60-day lead (2027-11-06) the inspection_due notice goes to Priti (in force) and NOT to Fay (assignment from 2099; today notified)
    public async Task RD5_GivenCoordinatorFromTheFuture_WhenEarlyWarningRuns_ThenNotNotified()
    {
        var w = await WorldAsync(fx, "rd5a");
        var fay = await FutureCoordinatorAsync(w);
        await EarlyWarningAsync(w.Org, Chi(2027, 11, 6, 7));
        Assert.Equal(1L, await NoticesAsync(fx, w.Org, "inspection_due", w.Priti.Id));
        Assert.Equal(0L, await NoticesAsync(fx, w.Org, "inspection_due", fay.Id));
    }

    [Fact] // item 5 sibling: a second coordinator in force (Ned, assigned now) gets the inspection_due notice with Priti
    public async Task RD5_Sibling_GivenCoordinatorInForce_WhenEarlyWarningRuns_ThenNotified()
    {
        var w = await WorldAsync(fx, "rd5s");
        var ned = await R4P.PersonAsync(fx, w.X, "Ned", [w.X.South], CoordinatorVerbs);
        await R12Rec.CreatedAsync(await R12Rec.InstantiateAsync(w.X.AdminA, "safety_coordinator", ned.Id, w.X.South, "Second safety coordinator of Plant 1 (QA)"), "Ned is a coordinator");
        await EarlyWarningAsync(w.Org, Chi(2027, 11, 6, 7));
        Assert.Equal(1L, await NoticesAsync(fx, w.Org, "inspection_due", w.Priti.Id));
        Assert.Equal(1L, await NoticesAsync(fx, w.Org, "inspection_due", ned.Id));
    }

    [Fact] // item 5 cross-org: Bravo's administrator reading Alpha's inspection review task gets the unknown-id 404 body; Bravo receives no inspection notice from Alpha's sweep
    public async Task RD5_CrossOrg_GivenAlphaTask_WhenBravoReads_ThenUnknownId404AndNoNotice()
    {
        var w = await WorldAsync(fx, "rd5-iso");
        var task = Guid.Parse((await OneTaskAsync(fx, w.Org, w.Headers))[0]);
        var bravo = await R12Pack.OrgAsync(fx, "rd5-bravo", Now);
        await EarlyWarningAsync(w.Org, Chi(2027, 11, 6, 7));
        var unknown = await R12Rec.NotFoundAsync(await bravo.AdminA.GetAsync($"{ReviewTasks}/{Guid.CreateVersion7()}"), "unknown task");
        Assert.Equal(unknown, await R12Rec.NotFoundAsync(await bravo.AdminA.GetAsync($"{ReviewTasks}/{task}"), "Bravo reads Alpha's task"));
        Assert.Equal(0L, await NoticesAsync(fx, bravo.Org, "inspection_due", bravo.AdminAId));
    }

    // ================================================================================= RD6 (item 6): the code pattern escapes the dot

    private static IEnumerable<Wrenchwell.Packs.Contracts.PackProblem> Validate(string code)
    {
        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(new[] { new { code, label = "QA tile", name = "QA report", source = "ds_clock_breaches" } }));
        return new DashboardTilesPackHandler().Validate("qa.pack.json", "content.dashboard_tiles", doc.RootElement.Clone());
    }

    [Theory] // item 6 (red): a character other than the dot between the family and the code is refused "must be a lower-case code" (today "safety-x" etc. match the unescaped dot)
    [InlineData("safety-inspections_overdue")]
    [InlineData("safety inspections_overdue")]
    [InlineData("safety/inspections_overdue")]
    [InlineData("safety:inspections_overdue")]
    public void RD6_GivenCodeWithAnotherCharacterForTheDot_WhenValidated_ThenRefused(string code)
    {
        var problems = Validate(code).ToList();
        Assert.True(problems.Any(p => p.Message == "must be a lower-case code"), $"{code}: refused as a code: [{string.Join(" | ", problems.Select(p => p.Path + ": " + p.Message))}]");
    }

    [Theory] // item 6 sibling: a family-prefixed code with a real dot and a plain code pass
    [InlineData("safety.inspections_overdue")]
    [InlineData("cmp_permit_register")]
    public void RD6_Sibling_GivenDottedOrPlainCode_WhenValidated_ThenAccepted(string code)
    {
        var problems = Validate(code).ToList();
        Assert.True(problems.Count == 0, $"{code}: accepted: [{string.Join(" | ", problems.Select(p => p.Path + ": " + p.Message))}]");
    }

    [Fact] // item 6 (red, the report definitions handler shares the pattern): "safety-x_report" is refused as a code there too
    public void RD6_GivenReportDefinitionCodeWithAnotherCharacter_WhenValidated_ThenRefused()
    {
        using var doc = JsonDocument.Parse("""[{"code":"safety-x_report","name":"QA report","source":"ds_clock_breaches"}]""");
        var problems = new ReportDefinitionsPackHandler().Validate("qa.pack.json", "content.report_definitions", doc.RootElement.Clone()).ToList();
        Assert.True(problems.Any(p => p.Message == "must be a lower-case code"), "refused as a code: " + string.Join(" | ", problems.Select(p => p.Path + ": " + p.Message)));
    }

    // ================================================================================= RD7 (item 7): inspection record rules

    [Fact] // item 7 (a) (red): the stored inspection carries no procedure (set-up SQL); a PATCH that sets one is 422 "The procedure of an inspection is set when the inspection is opened." and the field stays absent
    public async Task RD7a_GivenStoredProcedureMissing_WhenPatchSetsOne_Then422()
    {
        var w = await WorldAsync(fx, "rd7a");
        var rec = await RecordAsync(w, Feb10);
        Assert.Equal(1, await fx.SuperExecWithoutTriggersAsync("UPDATE app.pack_record SET fields = fields - 'procedure' WHERE id = @r", ("r", rec)));
        await R9Calc.RefusedAsync(await PatchFreshAsync(w.Bao.Client, rec, new() { ["procedure"] = w.Doc.ToString() }), 422, null, ProcedureFixedText, "set the procedure afterwards");
        Assert.Null(R2Pack.Field(await R2Pack.GetAsync(w.Bao.Client, rec), "procedure"));
    }

    [Fact] // item 7 (a) sibling: changing the procedure to ECP-099 stays 422; a PATCH keeping the procedure (method changed) is accepted
    public async Task RD7a_Sibling_GivenStoredProcedure_WhenChangedOrKept_ThenRefusedOrAccepted()
    {
        var w = await WorldAsync(fx, "rd7as");
        var rec = await RecordAsync(w, Feb10);
        await R9Calc.RefusedAsync(await PatchFreshAsync(w.Bao.Client, rec, new() { ["procedure"] = w.OtherDoc.ToString() }), 422, null, ProcedureFixedText, "change the procedure");
        Assert.Equal(w.Doc.ToString(), R2Pack.Field(await R2Pack.GetAsync(w.Bao.Client, rec), "procedure"));
        await R9Calc.OkAsync(await PatchFreshAsync(w.Bao.Client, rec, new() { ["procedure"] = w.Doc.ToString(), ["method"] = "walk_through" }), "keep the procedure, change the method");
        Assert.Equal("walk_through", R2Pack.Field(await R2Pack.GetAsync(w.Bao.Client, rec), "method"));
    }

    /// <summary>ECP-077: revision 1 approved 2027-01-06, revision 2 approved 2027-03-01 (in force from that day); the starter run.</summary>
    private async Task<(World W, Guid Doc, Guid Rev1, Guid Rev2)> TwoRevisionsAsync(string key)
    {
        var w = await WorldAsync(fx, key);
        var (doc, _) = await R12Proc.ApprovedAsync(fx, w.L, "ECP-077", Chi(2027, 1, 6, 9), Chi(2027, 3, 1, 9));
        await StarterAsync(w.Org, Now);
        return (w, doc, await R12Proc.RevisionIdAsync(fx, w.Org, doc, 1), await R12Proc.RevisionIdAsync(fx, w.Org, doc, 2));
    }

    private Task<List<string>> RevisionLinksAsync(Guid org, Guid rec) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, "SELECT target_id::text FROM app.pack_record_link WHERE pack_record_id = @r AND link_kind = 'document_revision' AND ended_at IS NULL", ("r", rec)));

    [Fact] // item 7 (b) (red): an ECP-077 inspection of 2027-03-10 is stamped to revision 2; moving occurred_at to 2027-02-10 (revision 1 in force) is 409 inspection_revision_changed; occurred_at and the stamped link unchanged
    public async Task RD7b_GivenOccurredAtMovedAcrossRevisions_WhenPatched_Then409()
    {
        var (w, doc, _, rev2) = await TwoRevisionsAsync("rd7b");
        var rec = await RecordAsync(w, Chi(2027, 3, 10, 9), doc: doc);
        Assert.Equal([rev2.ToString()], await RevisionLinksAsync(w.Org, rec));
        var before = R2Pack.Field(await R2Pack.GetAsync(w.Bao.Client, rec), "occurred_at");
        await R9Calc.RefusedAsync(await PatchFreshAsync(w.Bao.Client, rec, new() { ["occurred_at"] = Iso(Chi(2027, 2, 10, 9)) }), 409, RevisionChanged, null,
            "occurred_at moved into revision 1");
        Assert.Equal(before, R2Pack.Field(await R2Pack.GetAsync(w.Bao.Client, rec), "occurred_at"));
        Assert.Equal([rev2.ToString()], await RevisionLinksAsync(w.Org, rec));
    }

    [Fact] // item 7 (b) sibling: moving occurred_at to 2027-03-09 (revision 2 still in force) is accepted; the link stays revision 2
    public async Task RD7b_Sibling_GivenOccurredAtMovedWithinTheRevision_WhenPatched_ThenAccepted()
    {
        var (w, doc, _, rev2) = await TwoRevisionsAsync("rd7bs");
        var rec = await RecordAsync(w, Chi(2027, 3, 10, 9), doc: doc);
        await R9Calc.OkAsync(await PatchFreshAsync(w.Bao.Client, rec, new() { ["occurred_at"] = Iso(Chi(2027, 3, 9, 9)) }), "occurred_at within revision 2");
        Assert.Equal([rev2.ToString()], await RevisionLinksAsync(w.Org, rec));
    }

    [Fact] // item 7 (a)/(b) cross-org: Bravo's administrator patching Alpha's inspection (procedure or occurred_at) gets the unknown-id 404 body; nothing changes
    public async Task RD7ab_CrossOrg_GivenAlphaInspection_WhenBravoPatches_ThenUnknownId404()
    {
        var w = await WorldAsync(fx, "rd7-iso");
        var rec = await RecordAsync(w, Feb10);
        var version = R2Pack.RowVersion(await R2Pack.GetAsync(w.Bao.Client, rec));
        var bravo = await R12Pack.OrgAsync(fx, "rd7-bravo", Now);
        var unknown = await R12Rec.NotFoundAsync(await PatchAsync(bravo.AdminA, Guid.CreateVersion7(), new() { ["occurred_at"] = Iso(Chi(2027, 2, 9, 9)) }, version), "random record");
        Assert.Equal(unknown, await R12Rec.NotFoundAsync(await PatchAsync(bravo.AdminA, rec, new() { ["occurred_at"] = Iso(Chi(2027, 2, 9, 9)) }, version), "Bravo moves occurred_at"));
        Assert.Equal(unknown, await R12Rec.NotFoundAsync(await PatchAsync(bravo.AdminA, rec, new() { ["procedure"] = w.OtherDoc.ToString() }, version), "Bravo changes the procedure"));
        Assert.Equal(w.Doc.ToString(), R2Pack.Field(await R2Pack.GetAsync(w.Bao.Client, rec), "procedure"));
    }

    /// <summary>A proposed marker on ECP-014 by DanaO naming Priti (R3MarkerTests set-up).</summary>
    private async Task<(World W, Guid Marker)> MarkerAsync(string key)
    {
        var w = await WorldAsync(fx, key);
        var dana = await R4P.PersonAsync(fx, w.X, "DanaO", [w.X.South], CoordinatorVerbs);
        Now = Chi(2027, 6, 10, 9);
        var marker = R9Calc.Id(await R12Rec.CreatedAsync(await CreateAsync(dana.Client, w, new()
        {
            ["procedure"] = w.Doc.ToString(), ["marker_kind"] = "rarely_used", ["reason"] = "Seasonal line, run twice a year at most", ["approver"] = w.Priti.Id.ToString(),
            ["effective_on"] = "2027-06-11",
        }, "MRK-ECP-014", type: Marker), "the marker"));
        Now = Chi(2027, 6, 11, 9);
        return (w, marker);
    }

    private static Task<Exception?> SlotSignedAsync(Guid org, Guid actor, Guid marker, int slot) =>
        R12Rec.InvokeAsync(org, ActorKind.User, actor, "ui", "InspectionRecordRules", "SlotSignedAsync", false, [marker, Guid.CreateVersion7()], slot);

    private Task<string> MarkerStatusAsync(Guid org, Guid marker) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT status FROM app.pack_record WHERE id = @m", ("m", marker)));

    [Fact] // item 7 (c) (red): the lifecycle hook told of a slot 2 signature on a proposed marker leaves it proposed (no records.inspectionmarker.activated); today it activates
    public async Task RD7c_GivenSignatureOnSlotTwo_WhenMarkerHookRuns_ThenStillProposed()
    {
        var (w, marker) = await MarkerAsync("rd7c");
        var ex = await SlotSignedAsync(w.Org, w.Priti.Id, marker, 2);
        Assert.True(ex is null, "the hook runs: " + R12Rec.Show(ex));
        Assert.Equal("proposed", await MarkerStatusAsync(w.Org, marker));
        Assert.Equal(0L, await AuditNamingAsync(fx, w.Org, MarkerActivated, marker));
    }

    [Fact] // item 7 (c) sibling: the hook told of a slot 1 signature activates the proposed marker with one records.inspectionmarker.activated
    public async Task RD7c_Sibling_GivenSignatureOnSlotOne_WhenMarkerHookRuns_ThenActive()
    {
        var (w, marker) = await MarkerAsync("rd7cs");
        var ex = await SlotSignedAsync(w.Org, w.Priti.Id, marker, 1);
        Assert.True(ex is null, "the hook runs: " + R12Rec.Show(ex));
        Assert.Equal("active", await MarkerStatusAsync(w.Org, marker));
        Assert.Equal(1L, await AuditNamingAsync(fx, w.Org, MarkerActivated, marker));
    }

    [Fact] // item 7 (c) cross-org: the hook run in Bravo's organization with Alpha's marker id changes nothing (RLS); Bravo signing slot 1 of Alpha's marker gets the unknown-id 404 body
    public async Task RD7c_CrossOrg_GivenAlphaMarker_WhenBravoSignsOrHookRuns_ThenNothing()
    {
        var (w, marker) = await MarkerAsync("rd7c-iso");
        var bravo = await R12Pack.OrgAsync(fx, "rd7c-bravo", Now);
        var ex = await SlotSignedAsync(bravo.Org, bravo.AdminAId, marker, 1);
        Assert.True(ex is null || ex is NotFoundException, "Bravo's hook: " + R12Rec.Show(ex));
        Assert.Equal("proposed", await MarkerStatusAsync(w.Org, marker));
        var unknown = await R12Rec.NotFoundAsync(await bravo.AdminA.GetAsync(RecordPath(Guid.CreateVersion7())), "unknown record");
        Assert.Equal(unknown, await R12Rec.NotFoundAsync(await bravo.AdminA.GetAsync(RecordPath(marker)), "Bravo reads Alpha's marker"));
        Assert.Equal(0L, await AuditNamingAsync(fx, w.Org, MarkerActivated, marker));
    }

    // ================================================================================= RD8 (ruling F759): an inspection is at its procedure's site

    private const string SiteMismatch = "inspection_site_mismatch";

    private Task<long> InspectionsAsync(Guid org) => fx.CountAsync(org,
        "SELECT count(*) FROM app.pack_record p JOIN rules.record_type t ON t.id = p.record_type_id WHERE t.code = @c", ("c", Inspection));

    [Fact] // F759 (red): Mo (inspector at Main Plant, pack on there) and administrator A (all sites) each create an ECP-014 inspection at Main Plant: 422 inspection_site_mismatch; no record, no records.packrecord.created (today 201)
    public async Task RD8_GivenProcedureOfAnotherSite_WhenInspectionCreated_Then422AndNothingCreated()
    {
        var w = await WorldAsync(fx, "rd8a");
        await R12Rec.ShippedOnAsync(fx, w.X, w.X.Main);
        var mo = await R4P.PersonAsync(fx, w.X, "Mo", [w.X.Main], InspectorVerbs);
        await R12Proc.ScopedAsync(fx, w.L, mo.Id, w.OtherDoc, 1, "authorized", "2027-01-05");
        Now = Feb10.AddMinutes(30);
        var before = await InspectionsAsync(w.Org);
        var created = await AuditCountAsync(fx, w.Org, PackCreated);
        foreach (var (c, who) in new[] { (mo.Client, "Mo at Main Plant"), (w.X.AdminA, "administrator A at Main Plant") })
        {
            await R9Calc.RefusedAsync(await R2Pack.CreateAsync(c, R2Pack.RecordBody(Inspection, w.X.Main, "INS-MAIN-0002", Fields(w, mo.Id, Feb10))), 422, SiteMismatch, null,
                $"{who}: ECP-014 (Plant 1) inspected at Main Plant");
        }

        Assert.Equal(before, await InspectionsAsync(w.Org));
        Assert.Equal(created, await AuditCountAsync(fx, w.Org, PackCreated));
    }

    [Fact] // F759 sibling: Bao creates the ECP-014 inspection at Plant 1 (the procedure's site): 201, the revision link stamped
    public async Task RD8_Sibling_GivenProcedureOfTheSameSite_WhenInspectionCreated_Then201()
    {
        var w = await WorldAsync(fx, "rd8s");
        var rec = await RecordAsync(w, Feb10);
        Assert.Equal([w.Rev1.ToString()], (await LinkRowsAsync(fx, w.Org, rec)).Where(l => l.StartsWith("document_revision|", StringComparison.Ordinal)).Select(l => l.Split('|')[1]).ToList());
    }

    [Fact] // F759 cross-org: Bravo (pack on at its Plant 1) naming Alpha's ECP-014 gets the same answer as an unknown procedure id; nothing is created in either organization
    public async Task RD8_CrossOrg_GivenAlphaProcedure_WhenBravoCreatesInspection_ThenUnknownProcedureAnswer()
    {
        var w = await WorldAsync(fx, "rd8-iso");
        var bravo = await R12Pack.OrgAsync(fx, "rd8-bravo", Now);
        await R12Rec.ShippedOnAsync(fx, bravo);
        var body = (Guid doc) => R2Pack.RecordBody(Inspection, bravo.South, "INS-B-0001", Fields(w, bravo.AdminAId, Feb10, doc: doc));
        Now = Feb10.AddMinutes(30);
        var unknown = await ShapeAsync(await R2Pack.CreateAsync(bravo.AdminA, body(Guid.CreateVersion7())));
        var alpha = await ShapeAsync(await R2Pack.CreateAsync(bravo.AdminA, body(w.Doc)));
        Assert.Equal(unknown, alpha);
        Assert.False(alpha.StartsWith('2'), "never created: " + alpha);
        Assert.DoesNotContain("ECP-014", alpha, StringComparison.Ordinal);
        Assert.Equal(0L, await InspectionsAsync(bravo.Org));
    }

    // ================================================================================= RDO1 (O-1): the detail says whether eligible inspectors apply

    private static bool? Applicable(JsonObject rec) => rec["eligibleInspectorsApplicable"] is JsonValue v && v.TryGetValue<bool>(out var b) ? b : null;

    [Fact] // O-1 (red): GET /pack-records/{id} of a proposed marker carries eligibleInspectorsApplicable false (today absent)
    public async Task RDO1_GivenMarker_WhenDetailRead_ThenEligibleInspectorsNotApplicable()
    {
        var (w, marker) = await MarkerAsync("rdo1");
        var rec = await R2Pack.GetAsync(w.Priti.Client, marker);
        Assert.True(Applicable(rec) == false, "a marker: eligibleInspectorsApplicable false: " + rec.ToJsonString());
    }

    [Fact] // O-1 sibling (red): GET /pack-records/{id} of a lockout inspection carries eligibleInspectorsApplicable true
    public async Task RDO1_Sibling_GivenInspection_WhenDetailRead_ThenEligibleInspectorsApplicable()
    {
        var w = await WorldAsync(fx, "rdo1s");
        var rec = await R2Pack.GetAsync(w.Bao.Client, await RecordAsync(w, Feb10));
        Assert.True(Applicable(rec) == true, "an inspection: eligibleInspectorsApplicable true: " + rec.ToJsonString());
    }

    [Fact] // O-1 cross-org: Bravo's administrator reading Alpha's inspection detail gets the unknown-id 404 body (no flag, no field)
    public async Task RDO1_CrossOrg_GivenAlphaInspection_WhenBravoReadsDetail_ThenUnknownId404()
    {
        var w = await WorldAsync(fx, "rdo1-iso");
        var rec = await RecordAsync(w, Feb10);
        var bravo = await R12Pack.OrgAsync(fx, "rdo1-bravo", Now);
        var body = await R12Rec.NotFoundAsync(await bravo.AdminA.GetAsync(RecordPath(rec)), "Bravo reads Alpha's inspection");
        Assert.Equal(await R12Rec.UnknownRecordAsync(bravo.AdminA), body);
        Assert.DoesNotContain("eligibleInspectorsApplicable", body, StringComparison.Ordinal);
    }
}
