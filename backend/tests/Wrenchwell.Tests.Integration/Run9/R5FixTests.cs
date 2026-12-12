using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Data;
using Wrenchwell.Hosting;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run2;
using Wrenchwell.Tests.Integration.Run3;
using static Wrenchwell.Tests.Integration.Run9.R5;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run9;

/// <summary>
/// Run 9 R5-FIX (QA, red first): one test (or a pair) per review item R5-1 to R5-9 of dev_scratch/r5fix_items.md, plus the optional L4 and L5.
/// The R5 contract (R5Support.cs T1 to T10) holds; additions assumed here (the Developer honours them or raises them):
/// F1. PUT /permits/{id} {fieldValues, rowVersion} refuses 409 (any code) once any slot signature of the permit exists; the row lock is the one
///     SignSlotAsync takes.
/// F2. PUT /documents/{id}/approval {approvalRequired false} needs documents.approve (403 otherwise); turning it on keeps documents.edit.
/// F3. Linked documents (asset and location lists) and the document picker show a document only when its own site (the owner asset's site, or
///     the register row's site; organization-wide register rows to everyone) is visible to the caller.
/// F4. GET /permits/status and the order's safety panel (work order view safety.permits) leave out a linked permit whose own site the caller
///     cannot see; the start gate still counts it (a current hidden-site permit satisfies the gate).
/// F5. PUT /holds/{id} changes only the fields present in the body.
/// F6. CancelPermit accepts the credential/secondFactor aliases of SignPermitSlot.
/// F7. The reminder jobs notify once per sweep for the smallest lead due and claim the larger due leads silently (claims kept for idempotency).
/// F8. POST /controlled-documents/{id}/review {reviewedOn, rowVersion}: a date before the last review answers 422; a missing rowVersion 422; a
///     stale one 409 (concurrent_update or the generic stale answer).
/// R5-9 verified on disk (AssetService.Detail.cs:132): IdleAsync takes the first 2000 idle assets by tag BEFORE the site filter, so the defect
///     is real and the test is red.
/// L1 to L3 are not written in this step: L1 and L2 need a planted audit row (an event shape no current writer produces: a pack-record event
///     whose FieldName is a hidden field code; a visibility-rule event whose rule row is gone) through set-up SQL into the hash-chained audit
///     table, and L3 needs the R4-FIX3 export fixture; they stay carried open for Gate 5 unless the Developer folds them in.
/// </summary>
public sealed class R5FixTests(TestDatabase fx)
{
    /// <summary>Run 9 Gate 4 K765 (disclosed): set-up SQL placing a permit's issue and expiry relative to the DATABASE clock (minutes; negative = past).</summary>
    private Task DbTimesAsync(Guid org, Guid permit, int issuedMinutes, int expiresMinutes) =>
        fx.AsAppAsync(org, c => Sql.ExecAsync(c, """
            UPDATE app.work_order_permit SET issued_at = clock_timestamp() + make_interval(mins => @i), expires_at = clock_timestamp() + make_interval(mins => @e),
                   row_version = row_version + 1 WHERE id = @p
            """, ("i", issuedMinutes), ("e", expiresMinutes), ("p", permit)), commit: true);

    // ============================================================================ R5-1 (HIGH)

    private async Task<(R9Calc.Ctx X, Guid Permit, R2Pack.Person Iris)> TwoSlotPermitAsync(string key)
    {
        var x = await CtxAsync(fx, key, ChiY(12, 10, 7));
        var (t, _) = await TemplateAsync(x.AdminA, "Hot work");
        var v = await PublishedVersionAsync(x.AdminA, t, VersionBody(480, [Slot(1, "issued", "issuer"), Slot(2, "approved", "safety_supervisor")]));
        var wo = await OrderAsync(fx, x);
        var iris = await PermitSignerAsync(fx, x, "Iris");
        Now = ChiY(12, 10, 8);
        return (x, await WoPermitAsync(x.AdminA, wo, t, v, "HW-F1-" + Hex(4)), iris);
    }

    private static async Task<HttpResponseMessage> PutFieldsAsync(ApiClient c, Guid permit, string location) =>
        await c.PutAsync($"{Permits}/{permit}", new { fieldValues = new Dictionary<string, object?> { ["location_detail"] = location }, rowVersion = (int)(await PermitAsync(c, permit))["rowVersion"]! });

    private Task<string> FieldValuesAsync(Guid org, Guid permit) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT coalesce(field_values::text, '') FROM app.work_order_permit WHERE id = @p", ("p", permit)));

    [Fact] // R5-1: slot 1 of a pending permit is signed; a PUT of new field values is refused 409 and the stored values are unchanged (what was signed stays what is stored)
    public async Task R5_1_GivenSignedSlot_WhenFieldsChanged_Then409Unchanged()
    {
        var (x, p, iris) = await TwoSlotPermitAsync("r5f1");
        await R9Calc.OkAsync(await SignSlotAsync(fx, iris, p, 1), "slot 1");
        var before = await FieldValuesAsync(x.Org, p);
        var res = await PutFieldsAsync(x.AdminA, p, "Changed after signing (QA)");
        Assert.True(res.StatusCode == HttpStatusCode.Conflict, $"field change after a signature: expected 409, got {(int)res.StatusCode}: {await TextAsync(res)}");
        Assert.Equal(before, await FieldValuesAsync(x.Org, p));
        Assert.Equal(0L, await AuditAsync(fx, x.Org, PermitUpdated, p));
    }

    [Fact] // R5-1 guard: with no signature yet the same PUT succeeds and stores the value (workorders.permit.updated once)
    public async Task R5_1_GivenNoSignature_WhenFieldsChanged_ThenStored()
    {
        var (x, p, _) = await TwoSlotPermitAsync("r5f1g");
        await R9Calc.OkAsync(await PutFieldsAsync(x.AdminA, p, "Mezzanine rail, grid D2"), "change the fields before any signature");
        Assert.Contains("Mezzanine rail, grid D2", await FieldValuesAsync(x.Org, p), StringComparison.Ordinal);
        Assert.Equal(1L, await AuditAsync(fx, x.Org, PermitUpdated, p));
    }

    // ============================================================================ R5-2

    [Fact] // R5-2: approval required on: an edit-only user may turn it on (200) but not off (403, nothing changes); a documents.approve holder turns it off (200)
    public async Task R5_2_GivenApprovalRequired_WhenTurnedOff_ThenNeedsApprove()
    {
        var x = await CtxAsync(fx, "r5f2", ChiY(12, 1, 8));
        var asset = await R2Pack.AssetAsync(fx, x, x.South, "Compressor C-31", "C31");
        var doc = await DocumentAsync(fx, x, asset, "D-31 compressor procedure");
        var ed = await R4P.PersonAsync(fx, x, "Ed", [x.South], "documents.view", "documents.edit", "assets.view");
        var ann = await R4P.PersonAsync(fx, x, "Ann", [x.South], "documents.view", "documents.edit", "documents.approve", "assets.view");
        async Task<HttpResponseMessage> SetAsync(ApiClient c, bool on) =>
            await c.PutAsync($"{Documents}/{doc}/approval", new { approvalRequired = on, reason = "Controlled procedure (QA)", rowVersion = await DocRowVersionAsync(fx, x.Org, doc) });
        await R9Calc.OkAsync(await SetAsync(ed.Client, true), "edit-only user turns approval on");
        var off = await SetAsync(ed.Client, false);
        Assert.True(off.StatusCode == HttpStatusCode.Forbidden, $"edit-only user turns approval off: expected 403, got {(int)off.StatusCode}: {await TextAsync(off)}");
        Assert.True(await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<bool>(c, "SELECT approval_required FROM app.document WHERE id = @d", ("d", doc))));
        await R9Calc.OkAsync(await SetAsync(ann.Client, false), "approver turns approval off");
        Assert.False(await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<bool>(c, "SELECT approval_required FROM app.document WHERE id = @d", ("d", doc))));
    }

    // ============================================================================ R5-3 (site isolation)

    [Fact] // R5-3: a South document linked to a Main Plant asset and location, and a South register document: the Main-only user's asset documents, location documents and picker never list them; the administrator's do (control)
    public async Task R5_3_GivenOtherSiteDocumentsLinkedOrRegistered_WhenMainOnlyUserLists_ThenNoneListed()
    {
        var x = await CtxAsync(fx, "r5f3", ChiY(12, 1, 8));
        var south = await R2Pack.AssetAsync(fx, x, x.South, "Pump P-12", "P12");
        var main = await R2Pack.AssetAsync(fx, x, x.Main, "Pump M-1", "M1");
        var mainLoc = await fx.LocationAsync(x.Org, x.Main, "Main boiler room " + Hex(4));
        var title = "SOUTH-DOC-" + Hex(6).ToUpperInvariant();
        var doc = await DocumentAsync(fx, x, south, title);
        await R9Calc.OkAsync(await LinkAsync(x.AdminA, doc, "asset", main), "link to the Main asset");
        await R9Calc.OkAsync(await LinkAsync(x.AdminA, doc, "location_node", mainLoc), "link to the Main location");
        var plan = await ListValueAsync(fx, x, "Controlled document type", "plan", "Plan");
        var planTitle = "SOUTH-PLAN-" + Hex(6).ToUpperInvariant();
        var made = await R9Calc.OkAsync(await RegisterAsync(x.AdminA, RegisterForm(planTitle, plan, x.South, x.AdminAId, 12, DY(6, 30, yearOffset: 1))), "South register document");
        var planDoc = R9Calc.G(made, "documentId")!.Value;

        foreach (var (path, id, what) in new[]
                 {
                     ($"{ApiV1}/assets/{main}/documents", doc, "the Main asset's documents"), ($"{ApiV1}/locations/{mainLoc}/documents", doc, "the Main location's documents"),
                     ($"{Documents}?q={Uri.EscapeDataString(title)}", doc, "the picker (linked document)"), ($"{Documents}?q={Uri.EscapeDataString(planTitle)}", planDoc, "the picker (register document)"),
                 })
        {
            Assert.True(await ListsDocAsync(x.AdminA, path, id), $"control: the administrator sees it in {what}");
            var res = await x.OutOfSite.GetAsync(path);
            var body = await TextAsync(res);
            Assert.False(body.Contains(id.ToString(), StringComparison.OrdinalIgnoreCase), $"the Main-only user sees a South document in {what}: {(int)res.StatusCode} {body}");
        }
    }

    // ============================================================================ R5-4 (site isolation; the gate keeps counting)

    [Fact] // R5-4: a current permit on a site-2 asset linked to a Main Plant order: the Main-only technician's GET /permits/status and safety panel do not show it, but the start gate counts it (the start succeeds); the administrator's status lists it (control)
    public async Task R5_4_GivenLinkedPermitAtHiddenSite_WhenStatusPanelAndStart_ThenHiddenButGateSatisfied()
    {
        var x = await WoQa.SetupAsync(fx, "r5f4");
        var tec = await R3bQa.UserAsync(fx, x, "TEC", "gus", x.O.Org.SiteId);
        var (pt, name) = await R4bQa.PermitTemplateAsync(x.Admin, "Hot work permit", true);
        var (t, _) = await R4bQa.TemplateAsync(x, "Gate r5f4", [R4aQa.Step("check", "Seal seated")], [R4aQa.Safety("hazard", "Hot surface"), R4aQa.Safety("permit", name, permitTemplate: pt)]);
        var wo = await R4bQa.AssignedOrderAsync(fx, x, t, tec.Id);
        var v = await PublishedVersionAsync(x.Admin, pt, VersionBody(480));
        var permit = R9Calc.Id(await R9Calc.OkAsync(await SubjectPermitAsync(x.Admin, v, "asset", x.Site2Asset, "HW-SITE2"), "a permit on the depot compressor (site 2)"));
        await R9Calc.OkAsync(await R9Calc.OpPostAsync(x.Admin, $"{Permits}/{permit}/links", new { targetKind = "work_order", targetId = wo, linkKind = "covers" }), "link to the order");

        Assert.Contains(permit.ToString(), await TextAsync(await x.Admin.GetAsync($"{PermitStatus}?workOrderId={wo}")), StringComparison.OrdinalIgnoreCase); // control
        var status = await tec.Client.GetAsync($"{PermitStatus}?workOrderId={wo}");
        Assert.Equal(HttpStatusCode.OK, status.StatusCode);
        Assert.DoesNotContain(permit.ToString(), await TextAsync(status), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(R4bQa.Permits(await WoQa.ViewAsync(tec.Client, wo)), o => R9Calc.Id(o) == permit);

        await R4bQa.AckOkAsync(tec.Client, wo);
        // Run 9 Gate 4 K765 (disclosed): H6 (Gate 4 finding) - a linked permit counts for the gate only at the order's own site and on its
        // subject; this permit is on a site-2 asset, so the start is now REFUSED (was: the hidden-site permit satisfied the gate). The display
        // half of R5-4 (hidden from the Main-only technician) is unchanged above.
        await WoQa.RefusedAsync(await R4bQa.StartAsync(tec.Client, wo), HttpStatusCode.Conflict, "wo_gate_blocked", "start: a linked permit of another site does not satisfy the gate");
        Assert.Equal("approved", await fx.DbStatusAsync(x.Org, wo));
    }

    // ============================================================================ R5-5

    [Fact] // R5-5: a hold with an expected end and a note; a PUT carrying only countsAsDowntime (and rowVersion) keeps both
    public async Task R5_5_GivenHold_WhenDowntimeOnlyPut_ThenOtherFieldsKept()
    {
        var x = await R2Pack.OrgAsync(fx, "r5f5");
        Now = R4P.Feb(4, 8);
        var truck = await R2Pack.AssetAsync(fx, x, x.South, "TRK-204", "TRK");
        var reason = await ListValueAsync(fx, x, "Hold reason", Sprinkler, "Sprinkler impairment");
        var hold = await HoldAsync(x.AdminA, HoldBody("asset", truck, reason, "Body shop check (QA)", expectedEnd: DY(2, 20, yearOffset: 1)));
        var seen = await GetHoldAsync(x.AdminA, hold);
        await R9Calc.OkAsync(await x.AdminA.PutAsync($"{Holds}/{hold}", new Dictionary<string, object?> { ["countsAsDowntime"] = true, ["rowVersion"] = (int)seen["rowVersion"]! }), "downtime-only PUT");
        var after = await GetHoldAsync(x.AdminA, hold);
        Assert.Equal((DY(2, 20, yearOffset: 1), "Body shop check (QA)", "true"), (R9Calc.S(after, "expectedEndOn"), R9Calc.S(after, "reasonNote"), R9Calc.S(after, "countsAsDowntime")));
    }

    // ============================================================================ R5-6

    private async Task<(R9Calc.Ctx X, Guid Version, Guid Pump, R2Pack.Person Iris)> CancelSignatureSetupAsync(string key)
    {
        var x = await CtxAsync(fx, key, ChiY(12, 10, 8));
        var (t, _) = await TemplateAsync(x.AdminA, "Confined space");
        var v = await PublishedVersionAsync(x.AdminA, t, VersionBody(480, cancelSignature: true));
        var pump = await R2Pack.AssetAsync(fx, x, x.South, "PUMP-12", "PUMP");
        var iris = await PermitSignerAsync(fx, x, "Iris");
        Now = ChiY(12, 10, 9);
        return (x, v, pump, iris);
    }

    [Fact] // R5-6: a cancel that needs a signature, sent with the credential/secondFactor aliases (as the slot signing accepts them), cancels the permit
    public async Task R5_6_GivenCancelSignatureAliases_WhenCancelled_ThenAccepted()
    {
        var (x, v, pump, iris) = await CancelSignatureSetupAsync("r5f6");
        var p = R9Calc.Id(await R9Calc.OkAsync(await SubjectPermitAsync(iris.Client, v, "asset", pump, "CS-F6"), "permit"));
        Now = ChiY(12, 10, 10);
        var code = R3Sig.CodeOf(iris);
        await R9Calc.OkAsync(await R9Calc.OpPostAsync(iris.Client, $"{Permits}/{p}/cancel", new { reason = "Entry finished (QA)", credential = fx.Password, secondFactor = code }), "cancel with the aliases");
        Assert.Equal("cancelled", await PermitColumnAsync(fx, x.Org, p, "status"));
    }

    [Fact] // R5-6 guard: the same cancel with password and secondFactorCode cancels too
    public async Task R5_6_GivenCancelSignatureFields_WhenCancelled_ThenAccepted()
    {
        var (x, v, pump, iris) = await CancelSignatureSetupAsync("r5f6g");
        var p = R9Calc.Id(await R9Calc.OkAsync(await SubjectPermitAsync(iris.Client, v, "asset", pump, "CS-F6G"), "permit"));
        Now = ChiY(12, 10, 10);
        var code = R3Sig.CodeOf(iris);
        await R9Calc.OkAsync(await R9Calc.OpPostAsync(iris.Client, $"{Permits}/{p}/cancel", new { reason = "Entry finished (QA)", password = fx.Password, secondFactorCode = code }), "cancel");
        Assert.Equal("cancelled", await PermitColumnAsync(fx, x.Org, p, "status"));
    }

    // ============================================================================ R5-7

    [Fact] // R5-7: leads 1440, 60 and 15 on a permit of 1500 minutes; the first sweep 30 minutes before expiry finds the 1440 and 60 leads past and sends ONE notice (the larger lead claimed silently); a later sweep sends nothing more until the 15 lead
    public async Task R5_7_GivenSeveralPastLeads_WhenSwept_ThenOneNotice()
    {
        var x = await CtxAsync(fx, "r5f7", ChiY(12, 10, 8));
        var (t, _) = await TemplateAsync(x.AdminA, "Hot work");
        var v = await PublishedVersionAsync(x.AdminA, t, VersionBody(1500, leads: [1440, 60, 15]));
        var wo = await OrderAsync(fx, x);
        Now = ChiY(12, 10, 10);
        var dbFrom = await R7.DbNowAsync(fx); // Run 9 R6-FIX (disclosed amendment, register K745): K742 makes the activation time the database clock
        var p = await WoPermitAsync(x.AdminA, wo, t, v, "HW-F7");
        var dbTo = await R7.DbNowAsync(fx);
        // Run 9 R6-FIX (disclosed amendment, register K745): K742 (issued_at is the database clock), was expiresAt == 2026-12-11 11:00 Chicago (set-up control)
        var issued = await PermitAsync(x.AdminA, p);
        Assert.InRange(At(issued["issuedAt"]), dbFrom.AddMilliseconds(-5), dbTo.AddMilliseconds(5));
        Assert.Equal(At(issued["issuedAt"]).AddMinutes(1500), At(issued["expiresAt"]));
        // Run 9 R6-FIX (disclosed amendment, register K745): K742 moves the expiry to the database clock, so the sweep instants are relative to the
        // returned expiresAt (was 10:30, 10:35 and 10:45 Chicago for an expiry at 11:00): 30, 25 and 15 minutes before it
        // Run 9 Gate 4 K765 (disclosed): H4 (K749) makes the leads due by the DATABASE clock, so the expiry is placed 30, 25 and 15 minutes after
        // it by set-up SQL before each sweep (was: the host clock moved to 30, 25 and 15 minutes before the returned expiresAt)
        // Run 13 Gate 4 (F1292, orchestrator ruling; disclosed existing-test change): the three placements (was 30, 25 and 15 minutes) are chosen
        // from the database's seconds to the site midnight so the three expiries fall on one site date (the claim key's due_local_date): a run near
        // site midnight no longer claims the 60 lead a second time. The assertions are unchanged.
        var e = await F1292Placement.ChooseAsync(fx, x.Org, p, s =>
            F1292Placement.OneSiteDate(s, 1800, 1500, 900) ? [1800, 1500, 900]
            : s >= 932 && F1292Placement.OneSiteDate(s, Math.Min(1800, (int)s - 16), Math.Min(1500, (int)s - 16), 600) ? [Math.Min(1800, (int)s - 16), Math.Min(1500, (int)s - 16), 600]
            : null);
        await F1292Placement.PlaceAsync(fx, x.Org, p, e[0] - 1500 * 60, e[0]);
        await PermitReminderAsync(x.Org, Now);
        Assert.Equal(1L, await NoticesAsync(fx, x.Org, ReminderNotice, x.AdminAId));
        Assert.Contains("60", await ClaimsAsync(fx, x.Org, "work_order_permit", p));
        await F1292Placement.PlaceAsync(fx, x.Org, p, e[1] - 1500 * 60, e[1]);
        await PermitReminderAsync(x.Org, Now);
        Assert.Equal(1L, await NoticesAsync(fx, x.Org, ReminderNotice, x.AdminAId)); // the 1440 lead never notifies later
        await F1292Placement.PlaceAsync(fx, x.Org, p, e[2] - 1500 * 60, e[2]);
        await PermitReminderAsync(x.Org, Now);
        Assert.Equal(2L, await NoticesAsync(fx, x.Org, ReminderNotice, x.AdminAId));
    }

    [Fact] // R5-7 (controlled documents): leads 30 and 7 days and a review due in 5 days: the first sweep sends ONE notice to the owner and claims both leads
    public async Task R5_7_GivenRegisterReviewDueSoon_WhenSwept_ThenOneNotice()
    {
        var x = await CtxAsync(fx, "r5f7cd", ChiY(6, 25, 9, yearOffset: 1));
        var luis = await R4P.PersonAsync(fx, x, "Luis", [x.South], "documents.view", "documents.create", "documents.edit");
        var plan = await ListValueAsync(fx, x, "Controlled document type", "plan", "Plan");
        var id = R9Calc.Id(await R9Calc.OkAsync(await RegisterAsync(x.AdminA, RegisterForm("Late plan", plan, x.South, luis.Id, 12, DY(6, 30, yearOffset: 1))), "register"));
        await ControlledReminderAsync(x.Org, ChiY(6, 25, 10, yearOffset: 1));
        Assert.Equal(1L, await NoticesAsync(fx, x.Org, ReviewNotice, luis.Id));
        Assert.Equal(["30", "7"], await ClaimsAsync(fx, x.Org, "controlled_document", id));
    }

    // ============================================================================ R5-8

    [Fact] // R5-8: after a review on 2027-06-20, a review dated 2027-06-10 (before the last) is 422 and changes nothing; a review without rowVersion is 422; one with a stale rowVersion 409
    public async Task R5_8_GivenLastReview_WhenEarlierOrStaleReview_ThenRefused()
    {
        var x = await CtxAsync(fx, "r5f8", ChiY(6, 1, 9, yearOffset: 1));
        var plan = await ListValueAsync(fx, x, "Controlled document type", "plan", "Plan");
        var id = R9Calc.Id(await R9Calc.OkAsync(await RegisterAsync(x.AdminA, RegisterForm("Review plan", plan, x.South, x.AdminAId, 12, DY(6, 30, yearOffset: 1))), "register"));
        async Task<int> RvAsync() => (int)(await R9Calc.OkAsync(await x.AdminA.GetAsync($"{Controlled}/{id}"), "GET register row"))["rowVersion"]!;
        Now = ChiY(6, 25, 9, yearOffset: 1);
        var stale = await RvAsync();
        await R9Calc.OkAsync(await R9Calc.OpPostAsync(x.AdminA, $"{Controlled}/{id}/review", new { reviewedOn = DY(6, 20, yearOffset: 1), rowVersion = stale }), "review 2027-06-20");
        var earlier = await R9Calc.OpPostAsync(x.AdminA, $"{Controlled}/{id}/review", new { reviewedOn = DY(6, 10, yearOffset: 1), rowVersion = await RvAsync() });
        Assert.True(earlier.StatusCode == HttpStatusCode.UnprocessableEntity, $"a review before the last: expected 422, got {(int)earlier.StatusCode}: {await TextAsync(earlier)}");
        var missing = await R9Calc.OpPostAsync(x.AdminA, $"{Controlled}/{id}/review", new { reviewedOn = DY(6, 24, yearOffset: 1) });
        Assert.True(missing.StatusCode == HttpStatusCode.UnprocessableEntity, $"a review without rowVersion: expected 422, got {(int)missing.StatusCode}: {await TextAsync(missing)}");
        var conflict = await R9Calc.OpPostAsync(x.AdminA, $"{Controlled}/{id}/review", new { reviewedOn = DY(6, 24, yearOffset: 1), rowVersion = stale });
        Assert.True(conflict.StatusCode == HttpStatusCode.Conflict, $"a stale rowVersion: expected 409, got {(int)conflict.StatusCode}: {await TextAsync(conflict)}");
        Assert.Equal($"{DY(6, 20, yearOffset: 2)}|{DY(6, 20, yearOffset: 1)}", (await fx.AsAppAsync(x.Org, c => Sql.RowsAsync(c,
            "SELECT review_due_on::text, last_reviewed_on::text FROM app.controlled_document WHERE id = @i", ("i", id)))).Single());
        Assert.Equal(1L, await AuditAsync(fx, x.Org, CdReviewed, id));
    }

    // ============================================================================ R5-9 (verified: Take(2000) before the site filter)

    [Fact] // R5-9: 2001 standby assets at Main Plant whose tags sort first and one standby asset at South: GET /assets/idle?siteId=South lists the South asset
    public async Task R5_9_GivenMoreThan2000IdleAssetsElsewhere_WhenIdleListedForSite_ThenSiteAssetListed()
    {
        var x = await CtxAsync(fx, "r5f9", ChiY(12, 1, 8));
        var template = await R2Pack.AssetAsync(fx, x, x.Main, "Spare motor", "AAA");
        await R9Calc.OkAsync(await StatusAsync(x.AdminA, template, new() { ["status"] = "standby" }), "standby template asset");
        var cls = await fx.ClassAsync(x.Org, "Pumps " + Hex(4));
        var loc = await fx.LocationAsync(x.Org, x.South, "South yard " + Hex(4));
        var southAsset = await R4Assets.CreateAssetAsync(x.AdminA, R4Assets.NewAsset(cls, loc, "Spare pump", "ZZZ-IDLE-" + Hex(4).ToUpperInvariant()));
        await R9Calc.OkAsync(await StatusAsync(x.AdminA, southAsset, new() { ["status"] = "standby" }), "standby South asset");

        // set-up SQL (superuser, triggers off): 2001 copies of the Main template asset, tags AAA-0001.. (sorting before ZZZ), status standby
        await using (var owner = await fx.OpenAsync(DbRole.Owner))
        {
            var cols = await Sql.RowsAsync(owner, "SELECT column_name FROM information_schema.columns WHERE table_schema = 'app' AND table_name = 'asset' AND is_generated <> 'ALWAYS' ORDER BY ordinal_position");
            var list = string.Join(", ", cols);
            var select = string.Join(", ", cols.Select(c => c switch
            {
                "id" => "uuidv7()",
                // Run 12 Gate 4 (flaky test fixed at root cause, F1120): the template asset's tag is AAA-<4 random hex>, so copies tagged
                // AAA-0001..AAA-2001 collided on uq_asset_tag_live whenever the hex was 0001-2001 (~3%); an X (not a hex digit) cannot collide.
                "tag" => "'AAA-X' || lpad(g::text, 4, '0')",
                "short_code" => "'QAI' || lpad(g::text, 5, '0')",
                "serial_number" => "NULL",
                "status" => "'standby'",
                _ => "a." + c,
            }));
            await fx.SuperExecWithoutTriggersAsync($"INSERT INTO app.asset ({list}) SELECT {select} FROM app.asset a, generate_series(1, 2001) g WHERE a.id = @t", ("t", template));
        }

        Assert.True(await fx.CountAsync(x.Org, "SELECT count(*) FROM app.asset WHERE status = 'standby'") > 2001, "set-up control: more than 2000 idle assets");
        var items = await R9Calc.ListAsync(x.AdminA, $"{ApiV1}/assets/idle?siteId={x.South}");
        Assert.Contains(items, r => R9Calc.G(r, "assetId") == southAsset);
    }

    // ============================================================================ L4, L5 (optional LOW)

    [Fact] // L4: a review task create naming a pack record hidden from the creator's role answers exactly as for an unknown record id (no existence oracle) and creates nothing
    public async Task L4_GivenHiddenPackRecord_WhenReviewTaskCreated_ThenSameAsUnknown()
    {
        var x = await R2Pack.OrgAsync(fx, "r5fl4");
        Now = R4P.Jan(20, 9);
        var leadRole = await CustodyQa.CustomRoleAsync(x.AdminA, "Safety Lead", ["pack_records.view", "pack_records.create", "pack_records.edit", "pack_records.sign"]);
        var hiddenRole = await CustodyQa.CustomRoleAsync(x.AdminA, "Reviews only", ["pack_records.view", "reviews.view", "reviews.create"]);
        var lead = await R2Pack.PersonAsync(fx, x, leadRole, "Lena", x.South);
        var rita = await R2Pack.PersonAsync(fx, x, hiddenRole, "Rita", x.South);
        await R4P.RuleOkAsync(x.AdminA, "record_type", R4P.SafetyIncident, null, leadRole, "visible_only");
        var incident = await R4P.IncidentAsync(lead.Client, x, "SI-" + Hex(6).ToUpperInvariant());
        var clockCode = Code();
        await TemplateAsync(x.AdminA, Version(3), code: clockCode);
        var template = R9Calc.Id(await R9Calc.OkAsync(await x.AdminA.PostAsync(ReviewTemplates, new Dictionary<string, object?>
        {
            ["code"] = Code(), ["name"] = "Incident review " + Hex(4), ["assigneeRoleId"] = hiddenRole, ["clockTemplateCode"] = clockCode, ["subjectKinds"] = new[] { "pack_record" },
            ["batchAllowed"] = false, ["signatureRequired"] = false, ["justificationMinLength"] = 10, ["createOnEventCode"] = null,
        }), "review template on pack records"));
        async Task<(int, string)> CreateAsync(Guid subject)
        {
            var res = await R9Calc.OpPostAsync(rita.Client, ReviewTasks, new Dictionary<string, object?>
            {
                ["templateId"] = template, ["siteId"] = x.South, ["subjectKind"] = "pack_record", ["subjectId"] = subject, ["batchRef"] = null, ["batchItems"] = null,
            });
            var o = JsonNode.Parse(await TextAsync(res)) as JsonObject ?? [];
            o.Remove("traceId");
            return ((int)res.StatusCode, o.ToJsonString());
        }

        var unknown = await CreateAsync(Guid.CreateVersion7());
        Assert.True(unknown.Item1 >= 400, $"control: an unknown record is refused: {unknown}");
        Assert.Equal(unknown, await CreateAsync(incident));
        Assert.Equal(0L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.review_task WHERE subject_id = @i", ("i", incident)));
    }

    [Fact] // L5 guard: HiddenByEntityAsync over 2500 pack-record event ids (more than one 1000-id chunk) answers without error (empty: no record exists)
    public async Task L5_GivenMoreThan1000Ids_WhenHiddenByEntityRead_ThenNoError()
    {
        var x = await R2Pack.OrgAsync(fx, "r5fl5");
        var events = Enumerable.Range(0, 2500).Select(_ => ("pack_record", Guid.CreateVersion7())).ToList();
        var result = await JobServices.GetRequiredService<IUnitOfWork>().RunAsync(x.Org, async sp =>
            await PackFieldMask.HiddenByEntityAsync(sp.GetRequiredService<AppDbContext>(), events, _ => Task.FromResult<IReadOnlySet<string>>(new HashSet<string>()), CancellationToken.None));
        Assert.Empty(result);
    }
    // ============================================================================ K664: the export manifest names masked audit-trail rows

    private async Task<JsonObject> ManifestOfExportAsync(string key, bool hideField)
    {
        var x = await R2Pack.OrgAsync(fx, key);
        Now = R4P.Jan(20, 9);
        var role = await CustodyQa.CustomRoleAsync(x.AdminA, "Records exporter", ["records.export", "records.view", "pack_records.view"]);
        var rex = await R2Pack.PersonAsync(fx, x, role, "Rex");
        if (hideField) await R4P.RuleOkAsync(x.AdminA, "field", R4P.SafetyIncident, "injured_party_name", role, "hide");
        var incident = await R4P.IncidentAsync(x.AdminA, x, "SI-" + Hex(6).ToUpperInvariant(), "Pat Lemaire-" + Hex(6).ToUpperInvariant(), "serious");
        await R9Calc.OkAsync(await R2Pack.SignAsync(x.AdminA, incident, "reviewed", fx.Password), "the administrator signs");
        await R9Calc.OkAsync(await R2Pack.AddendumAsync(x.AdminA, incident, "injured_party_name", "Pat Lemaire-Hart-" + Hex(6).ToUpperInvariant(), "Spelling of the name corrected (QA)"),
            "the field-change addendum");
        var made = await R9Calc.OkAsync(await R9Calc.OpPostAsync(rex.Client, R2Pack.Exports,
            new { kind = "single_record", entityType = "pack_record", entityId = incident, formats = new[] { "electronic" } }), "Rex exports the incident");
        var files = await R2.DownloadExportAsync(rex.Client, R9Calc.Id(made));
        Assert.True(files.ContainsKey("manifest.json"), "the export carries manifest.json");
        return (JsonNode.Parse(Encoding.UTF8.GetString(files["manifest.json"])) as JsonObject)!;
    }

    [Fact] // K664: a single-record export of an incident whose injured_party_name is hidden from the exporter (the R4-FIX3 V1 fixture): manifest.json counts the masked trail rows (> 0) and its note says a masked row no longer matches the row hash stored in the audit chain
    public async Task K664_GivenHiddenField_WhenSingleRecordExported_ThenManifestCountsMaskedRowsWithNote()
    {
        var m = await ManifestOfExportAsync("r5f-k664h", hideField: true);
        Assert.True((int?)m["audit_trail_masked_rows"] > 0, $"audit_trail_masked_rows > 0: {m["audit_trail_masked_rows"]?.ToJsonString()}");
        var note = R9Calc.S(m, "audit_trail_note") ?? string.Empty;
        Assert.Contains("no longer matches the row hash stored in the audit chain", note, StringComparison.Ordinal);
    }

    [Fact] // K664 guard: the same export by a role nothing is hidden from: audit_trail_masked_rows 0 and no note
    public async Task K664_GivenNothingHidden_WhenSingleRecordExported_ThenZeroAndNoNote()
    {
        var m = await ManifestOfExportAsync("r5f-k664n", hideField: false);
        Assert.Equal(0, (int?)m["audit_trail_masked_rows"]);
        Assert.True(m["audit_trail_note"] is null, $"no note: {m["audit_trail_note"]?.ToJsonString()}");
    }
}
