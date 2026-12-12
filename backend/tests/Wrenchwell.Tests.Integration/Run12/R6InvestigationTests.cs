using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 R6 QA26 helpers for the incident investigation (SAF-66) and the field report (SAF-67). Built on R12R6 (K1 to K7). Seams (QA26 area
/// INV; the Developer honours them or raises them):
/// K-INV1. safety_incident fields (SAF-11 AC1, SAF-66): incident_type (list incident_type), severity (list incident_severity), occurred_at
///     (datetime, ISO with offset), what_happened, immediate_action, people_involved (free text, 1 to 2000), investigator (user_ref), findings
///     (text). Statuses open -&gt; investigating -&gt; closed (closing); the incident does NOT lock on signing (the approval is not the final
///     record step); it seals on close (sealed_regulated): PATCH 409 record_sealed (PackRecordCodes.SealedText), reopen 409
///     record_sealed_regulated. Assignment = PATCH fields.investigator (the assignee gets an in-app notification whose subject and body carry
///     no free text field value).
/// K-INV2. Approval: slot 1 of safety_incident (meaning approved, signer needs pack_records.approve at the site) through POST
///     /pack-records/{id}/signatures (R3Sig). Run 12 R6 (Developer ruling F909): the closing status without that signature answers 409
///     close_requirements_open through the R5 data-driven close_requires, whose body names the approval slot item ("Slot 1 (...) is not
///     signed.", the R12Lock L4 wording); no status_clearance_required code.
/// K-INV3. POST /pack-records/{id}/corrective-work-orders {title, description, priorityId, assetId, dueOn} (X-Client-Operation-Id;
///     pack_records.edit AND work_orders.create at the record's site; person only) answers 201 {workOrderId, linkId} (replay 200, same ids): a
///     corrective work order through IInspectionOrderPort.CreateCorrectiveAsync (source follow_up) at the incident's site plus one
///     pack_record_link kind work_order, in one transaction (records.packlink.added; work order audit as built). Hidden or unknown record 404
///     with the unknown-id body. Run 12 R6 (Developer ruling F920): the route is person-only (it writes a link on a regulated incident record):
///     the seam PackRecordService.CreateCorrectiveWorkOrderAsync(recordId, body) runs the S27 guard first (403 regulated_action_person_only,
///     exactly one records.regulatedaction.refused row, no work order, no link).
/// K-INV4. Follow-ups (PackFollowUpService, data in the incident layout follow_ups, evaluated at create, link add and status change, idempotent,
///     records.packfollowup.created per created item): unauthorized_permit_space_entry with a permit link -&gt; the permit is linked (pack_record_link
///     kind permit) to the site's OPEN permit_program_review record once (F544; review list row listedBecause "incident" naming the incident);
///     near_miss on an asset of class powered_industrial_truck -&gt; one review task of the truck_operator_refresher template (code ending
///     truck_operator_refresher) with subject the incident; unexpected_energization -&gt; neither. A re-evaluation (a later status change) creates
///     nothing.
/// K-INV5. Claim warning (F543, C-8): GET of an energy_exception claim on the same asset shows to an incident viewer the SAF-18 text "An
///     unexpected energization incident is recorded for this asset on {site-local date of occurred_at}. Review this exception." - no free text.
/// K-INV6. Convert: POST /requests/{id}/convert-to-incident {incidentType, severity?, occurredAt?} (X-Client-Operation-Id; requests.triage AND
///     pack_records.create at the request's site; person only, service RequestConversion.ConvertToIncidentAsync(Guid, body)) answers 201 (replay
///     200) {requestId, incidentId}: a safety_incident at the request's site and asset (occurred_at = the request's submitted_at when not
///     given), the request status converted_to_incident with converted_pack_record_id = the incident (F530; description, history and
///     attachments kept), audit requests.request.converted_to_incident and records.packrecord.created in one transaction. Unflagged 422
///     request_not_safety_concern; already converted (either way) 409 request_already_converted "This request has already been converted." on
///     the convert-to-incident route; Run 12 R6 (Developer ruling F921): the WORK ORDER convert of a converted_to_incident request answers the
///     existing already_converted (no new code).
/// </summary>
public static class R6Inv
{
    public const string UnexpectedEnergization = "unexpected_energization";
    public const string NearMiss = "near_miss";
    public const string PermitSpaceEntry = "unauthorized_permit_space_entry";
    public const string UnsafeCondition = "unsafe_condition";
    public const string WhatHappened = "Press cycled during die change";
    public const string ImmediateAction = "Press isolated, area cleared";
    public const string People = "Die setter (A shift)";
    public const string Findings = "Interlock bypassed during die change";

    public const string ClearanceRequired = "status_clearance_required";
    public const string CloseOpen = "close_requirements_open";
    public const string RecordSealed = "record_sealed";
    public const string SealedText = "This record is closed. Add an addendum with a reason instead of editing it.";
    public const string SealedRegulatedText = "A regulated record cannot be reopened.";
    public const string NotSafety = "request_not_safety_concern";
    public const string NotSafetyText = "Only a request marked as a safety concern can be converted to an incident.";
    public const string AlreadyConverted = "request_already_converted";
    public const string AlreadyConvertedText = "This request has already been converted.";

    /// <summary>Run 12 R6 (Developer ruling F921): the existing work order conversion refusal, kept for a converted_to_incident request.</summary>
    public const string WoAlreadyConverted = "already_converted";
    public const string ConvertedToIncidentStatus = "converted_to_incident";

    public sealed record InvW(R12R6.World W, R2Pack.Person Lee, Guid Press4)
    {
        public R9Calc.Ctx X => W.X;

        public Guid Org => W.Org;

        public R2Pack.Person Dana => W.Dana;
    }

    /// <summary>R12R6 world plus Lee Park (Supervisor at Plant 2 with the safety_coordinator template there, A-INV3) and Press 4 at Plant 2.</summary>
    public static async Task<InvW> WorldAsync(TestDatabase fx, string key)
    {
        var w = await R12R6.WorldAsync(fx, "inv-" + key);
        var lee = await R12R6.PersonAsync(fx, w, "Lee", BaselineRoles.Supervisor, R12R6.SafetyCoordinator, w.Plant2);
        var press4 = await R2Pack.AssetAsync(fx, w.X, w.Plant2, "Press 4", "P4");
        return new InvW(w, lee, press4);
    }

    public static string Iso(DateTimeOffset t) => t.ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture);

    public static Dictionary<string, object?> Fields(string type, DateTimeOffset occurred, string severity = "serious", string what = WhatHappened) => new()
    {
        ["incident_type"] = type, ["occurred_at"] = Iso(occurred), ["severity"] = severity, ["what_happened"] = what,
        ["immediate_action"] = ImmediateAction, ["people_involved"] = People,
    };

    public static Task<HttpResponseMessage> CreateAsync(ApiClient c, Guid site, string title, Dictionary<string, object?> fields, Guid? asset = null, string? op = null) =>
        R12R6.CreateAsync(c, R12R6.Body(R12R6.Incident, site, title, fields, asset), op);

    /// <summary>INC-0007 of the entries: unexpected energization on Press 4 at Plant 2, occurred 2027-05-12 21:40 NY, created by Dana 2027-05-13 10:05 NY.</summary>
    public static async Task<Guid> Inc0007Async(InvW w)
    {
        Now = R12R6.Nyc(2027, 5, 13, 10, 5);
        return R9Calc.Id(await R12Rec.CreatedAsync(await CreateAsync(w.Dana.Client, w.W.Plant2, "INC-0007", Fields(UnexpectedEnergization, R12R6.Nyc(2027, 5, 12, 21, 40)), w.Press4),
            "Dana records INC-0007"));
    }

    public static async Task<JsonObject> ReadAsync(ApiClient c, Guid id) => await R2Pack.GetAsync(c, id);

    public static async Task<HttpResponseMessage> PatchAsync(ApiClient c, Guid id, Dictionary<string, object?> fields) =>
        await R2Pack.PatchAsync(c, id, fields, R2Pack.RowVersion(await ReadAsync(c, id)));

    /// <summary>2027-05-14 09:00 NY: Lee is assigned (investigator), the status moves to investigating, the findings are saved (K-INV1).</summary>
    public static async Task InvestigateAsync(InvW w, Guid id)
    {
        Now = R12R6.Nyc(2027, 5, 14, 9);
        await R9Calc.OkAsync(await PatchAsync(w.Dana.Client, id, new() { ["investigator"] = w.Lee.Id.ToString() }), "Dana assigns Lee as investigator");
        await R9Calc.OkAsync(await R2Pack.StatusAsync(w.Dana.Client, id, "investigating"), "the incident moves to investigating");
        Now = R12R6.Nyc(2027, 5, 14, 11);
        await R9Calc.OkAsync(await PatchAsync(w.Lee.Client, id, new() { ["findings"] = Findings }), "Lee saves the findings");
    }

    public static Task<HttpResponseMessage> ApproveAsync(TestDatabase fx, R2Pack.Person p, Guid id) => R3Sig.SignAsync(fx, p, id, 1);

    public static async Task<Dictionary<string, object?>> CorrectiveBodyAsync(TestDatabase fx, InvW w, string title = "Replace interlock on Press 4") => new()
    {
        ["title"] = title, ["description"] = "Follow-up of the incident investigation (QA)",
        ["priorityId"] = await fx.ListValueAsync(w.Org, "Work order priority", "routine"), ["assetId"] = w.Press4, ["dueOn"] = "2027-05-28",
    };

    public static string CorrectivePath(Guid id) => $"{R12R6.PackRecords}/{id}/corrective-work-orders";

    public static Task<HttpResponseMessage> CorrectiveAsync(ApiClient c, Guid id, Dictionary<string, object?> body, string? op = null) => R9Calc.OpPostAsync(c, CorrectivePath(id), body, op);

    public static Task<long> WorkOrdersTitledAsync(TestDatabase fx, Guid org, string title) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.work_order WHERE title = @t", ("t", title));

    public static Task<long> LinksAsync(TestDatabase fx, Guid org, Guid record, string kind) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.pack_record_link WHERE pack_record_id = @r AND link_kind = @k AND ended_at IS NULL", ("r", record), ("k", kind));

    /// <summary>The notifications to <paramref name="user"/> about <paramref name="record"/> as "subject|body".</summary>
    public static Task<List<string>> NoticesAsync(TestDatabase fx, Guid org, Guid record, Guid user) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, "SELECT subject || '|' || body FROM app.notification WHERE subject_record_id = @r AND recipient_user_id = @u", ("r", record), ("u", user)));

    /// <summary>Run 12 R6 (Developer ruling F909): a refused close is 409 close_requirements_open naming the approval slot item (slot 1 not signed).</summary>
    public static async Task ClearanceRefusedAsync(HttpResponseMessage res, string what)
    {
        var body = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.Conflict, $"{what}: expected 409, got {(int)res.StatusCode}: {body}");
        Assert.True(body.Contains(CloseOpen, StringComparison.Ordinal), $"{what}: code close_requirements_open (F909): {body}");
        Assert.DoesNotContain(ClearanceRequired, body, StringComparison.Ordinal);
        // Run 12 R6b (disclosed amendment, F1019): the shipped close_requires[0] slots_signed rule carries a message, so the open item is the
        // layout's words (R6-D1) - the approval is still named, no longer by the generic slot text
        Assert.True(body.Contains("The incident needs its approval signature before it closes.", StringComparison.Ordinal),
            $"{what}: the answer names the approval item in the layout's words (F1019): {body}");
    }

    // ------------------------------------------------------------------------------------------- requests (K-INV6)

    public sealed record ReqW(InvW I, R2Pack.Person Tom, R2Pack.Person Dana, R2Pack.Person Rita, Guid Line3, Guid Conveyor3)
    {
        public Guid Org => I.Org;

        public Guid Plant1 => I.W.Plant1;
    }

    /// <summary>
    /// The SAF-67 world: Tom Ware (baseline Technician at Plant 1, the requester), Dana (reviewer at Plant 1: requests view and triage, work
    /// order create, plus the safety_coordinator template), Rita (a second reviewer with the same rights and template), location "Line 3" and
    /// asset "Conveyor 3" at Plant 1 (America/Chicago).
    /// </summary>
    public static async Task<ReqW> RequestWorldAsync(TestDatabase fx, string key)
    {
        var i = await WorldAsync(fx, "rq-" + key);
        var x = i.X;
        var tom = await R2Pack.BaselinePersonAsync(fx, x, BaselineRoles.Technician, "Tom", x.South);
        string[] reviewer = ["requests.view", "requests.create", "requests.triage", "work_orders.view", "work_orders.create"];
        var dana = await R4P.PersonAsync(fx, x, "DanaR", [x.South], reviewer);
        await R12R6.GrantAsync(x, dana, R12R6.SafetyCoordinator, x.South);
        var rita = await R4P.PersonAsync(fx, x, "Rita", [x.South], reviewer);
        await R12R6.GrantAsync(x, rita, R12R6.SafetyCoordinator, x.South);
        var line3 = await fx.LocationAsync(x.Org, x.South, "Line 3 " + Hex(4));
        var cls = await fx.ClassAsync(x.Org, "Conveyor " + Hex(4));
        var conveyor3 = await R4Assets.CreateAssetAsync(x.AdminA, R4Assets.NewAsset(cls, line3, "Conveyor 3", "CV3-" + Hex(4).ToUpperInvariant()));
        return new ReqW(i, tom, dana, rita, line3, conveyor3);
    }

    /// <summary>A staff-entered request by Tom at Plant 1, Line 3, Conveyor 3; its id.</summary>
    public static async Task<Guid> RequestAsync(ReqW r, string description = "Guard missing on conveyor 3", bool safety = true)
    {
        var res = await r.Tom.Client.PostAsync($"{R12R6.V1}/requests", new Dictionary<string, object?>
        {
            ["siteId"] = r.Plant1, ["locationId"] = r.Line3, ["assetId"] = r.Conveyor3, ["description"] = description, ["suggestedUrgency"] = "normal",
            ["safetyConcern"] = safety,
        });
        return R9Calc.Id(await R12Rec.CreatedAsync(res, $"Tom submits \"{description}\""));
    }

    public static string ConvertPath(Guid request) => $"{R12R6.V1}/requests/{request}/convert-to-incident";

    public static Dictionary<string, object?> ConvertBody(string type = UnsafeCondition, string severity = "minor") => new() { ["incidentType"] = type, ["severity"] = severity };

    public static Task<HttpResponseMessage> ConvertAsync(ApiClient c, Guid request, Dictionary<string, object?>? body = null, string? op = null) =>
        R9Calc.OpPostAsync(c, ConvertPath(request), body ?? ConvertBody(), op);

    /// <summary>The work order conversion (existing POST /requests/{id}/convert) to a corrective order at Line 3.</summary>
    public static async Task<HttpResponseMessage> ConvertToOrderAsync(TestDatabase fx, ReqW r, ApiClient c, Guid request) =>
        await R9Calc.OpPostAsync(c, $"{R12R6.V1}/requests/{request}/convert", new Dictionary<string, object?>
        {
            ["typeId"] = await fx.ListValueAsync(r.Org, "Work order type", "corrective"), ["priorityId"] = await fx.ListValueAsync(r.Org, "Work order priority", "routine"),
            ["locationId"] = r.Line3, ["assetIds"] = new[] { r.Conveyor3 }, ["title"] = "Fit the conveyor 3 guard",
        });

    public static Guid IncidentIdOf(JsonObject o) => R9Calc.G(o, "incidentId") ?? throw new Xunit.Sdk.XunitException("the answer names incidentId: " + o.ToJsonString());

    /// <summary>The request row as "status|converted_pack_record_id|description|submitted_description|safety_flag".</summary>
    public static async Task<string> RequestRowAsync(TestDatabase fx, Guid org, Guid request)
    {
        var rows = await fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT r.status, coalesce(to_jsonb(r) ->> 'converted_pack_record_id', ''), r.description, r.submitted_description, r.safety_flag::text
            FROM app.work_request r WHERE r.id = @r
            """, ("r", request)));
        Assert.Single(rows);
        return rows[0];
    }

    public static Task<DateTimeOffset> SubmittedAtAsync(TestDatabase fx, Guid org, Guid request) =>
        fx.AsAppAsync(org, async c => new DateTimeOffset(DateTime.SpecifyKind(await Sql.ScalarAsync<DateTime>(c, "SELECT submitted_at FROM app.work_request WHERE id = @r", ("r", request)), DateTimeKind.Utc)));

    public static Task<long> HistoryAsync(TestDatabase fx, Guid org, Guid request, string? to = null) =>
        to is null
            ? fx.CountAsync(org, "SELECT count(*) FROM app.request_status_history WHERE request_id = @r", ("r", request))
            : fx.CountAsync(org, "SELECT count(*) FROM app.request_status_history WHERE request_id = @r AND to_status = @t", ("r", request), ("t", to));

    public static Task<long> IncidentsAsync(TestDatabase fx, Guid org) => R12R6.RecordsOfTypeAsync(fx, org, R12R6.Incident);
}

/// <summary>
/// Run 12 R6 (QA26, red first): SAF-66 investigation and links (Functional Spec Safety R6 sections 3, 4, 5; Addendum S18, S21, S27, S39, S42;
/// forks F501, F502, F543, F544). Contract: R6Inv K-INV1 to K-INV5 above and R12R6Support.cs K1 to K7. Dates: America/New_York at Plant 2
/// (2027-05-13 to 2027-05-20). Red today: no safety_incident type (safety_incidents pack), no corrective-work-orders route, no follow-ups.
/// </summary>
public sealed class R6InvestigationTests(TestDatabase fx)
{
    // ============================================================================ AC1

    [Fact] // SAF-66-AC1: Lee assigned and investigating (2027-05-14), findings saved, WO-1051 "Replace interlock on Press 4" due 2027-05-28 through the corrective route, Dana approves and closes on 2027-05-20: closed, closed_at 2027-05-20 (NY), WO-1051 linked and open, audits updated, status_changed x2, packsignature.signed, closed; the assignee notice has no free text
    public async Task SAF66_AC1_GivenIncident_WhenInvestigatedApprovedClosed_ThenClosedWithLinkedOrder()
    {
        var w = await R6Inv.WorldAsync(fx, "66ac1");
        var inc = await R6Inv.Inc0007Async(w);
        await R6Inv.InvestigateAsync(w, inc);

        Now = R12R6.Nyc(2027, 5, 14, 14);
        var made = await R12Rec.CreatedAsync(await R6Inv.CorrectiveAsync(w.Lee.Client, inc, await R6Inv.CorrectiveBodyAsync(fx, w)), "Lee creates WO-1051");
        var wo = R9Calc.G(made, "workOrderId") ?? throw new Xunit.Sdk.XunitException("workOrderId: " + made.ToJsonString());
        Assert.NotNull(R9Calc.G(made, "linkId"));

        Now = R12R6.Nyc(2027, 5, 20, 10);
        await R9Calc.OkAsync(await R6Inv.ApproveAsync(fx, w.Dana, inc), "Dana signs the approval");
        Now = R12R6.Nyc(2027, 5, 20, 10, 30);
        await R9Calc.OkAsync(await R2Pack.StatusAsync(w.Dana.Client, inc, "closed"), "Dana closes INC-0007");

        var view = await R6Inv.ReadAsync(w.Dana.Client, inc);
        Assert.Equal("closed", (string?)view["status"]);
        var closedAt = DateTimeOffset.Parse((string)view["closedAt"]!, CultureInfo.InvariantCulture);
        Assert.Equal("2027-05-20", TimeZoneInfo.ConvertTime(closedAt, R12R6.NewYork).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));

        Assert.Equal(1L, await R6Inv.LinksAsync(fx, w.Org, inc, "work_order"));
        var woStatus = await fx.AsAppAsync(w.Org, c => Sql.ScalarAsync<string>(c, "SELECT status FROM app.work_order WHERE id = @w", ("w", wo)));
        Assert.DoesNotContain(woStatus, new[] { "closed", "cancelled", "completed" });
        await R9Calc.OkAsync(await w.X.AdminA.GetAsync($"{R12R6.V1}/work-orders/{wo}"), "WO-1051 is in the normal planner flow");
        // Run 12 R6 (QA set-up fix, B29b, F967): the work order's due date column on disk is due_date (M030); due_on and due_at are kept as read
        Assert.Equal("2027-05-28", await fx.AsAppAsync(w.Org, c => Sql.ScalarAsync<string>(c,
            "SELECT coalesce(to_jsonb(w) ->> 'due_date', to_jsonb(w) ->> 'due_on', to_char((to_jsonb(w) ->> 'due_at')::timestamptz AT TIME ZONE 'America/New_York', 'YYYY-MM-DD'), '') FROM app.work_order w WHERE id = @w", ("w", wo))));

        Assert.True(await R12R6.AuditCountAsync(fx, w.Org, R12R6.PackUpdated, inc) >= 1, "records.packrecord.updated");
        Assert.Equal(2L, await R12R6.AuditCountAsync(fx, w.Org, R12R6.PackStatusChanged, inc));
        Assert.Equal(1L, await fx.CountAsync(w.Org, "SELECT count(*) FROM audit.audit_event WHERE action = @a AND (entity_id = @e OR new_value::text LIKE '%' || @t || '%')",
            ("a", R12R6.SignatureSigned), ("e", inc), ("t", inc.ToString())));
        Assert.Equal(1L, await R12R6.AuditCountAsync(fx, w.Org, R12R6.PackClosed, inc));

        var notices = await R6Inv.NoticesAsync(fx, w.Org, inc, w.Lee.Id);
        Assert.True(notices.Count >= 1, "Lee is notified of the assignment");
        foreach (var n in notices)
            foreach (var t in new[] { R6Inv.WhatHappened, R6Inv.ImmediateAction, R6Inv.People, R6Inv.Findings })
                Assert.DoesNotContain(t, n, StringComparison.Ordinal);
    }

    // ============================================================================ AC2

    [Fact] // SAF-66-AC2: close without an approval 409 close_requirements_open naming the approval slot (F909, K-INV2); on the closed INC-0007 PATCH 409 record_sealed, reopen 409 record_sealed_regulated; an addendum "Root cause confirmed after supplier test" is accepted and /effective shows it, the original unchanged
    public async Task SAF66_AC2_GivenNoApprovalOrClosed_WhenClosedEditedReopened_ThenRefusedAndAddendumOnly()
    {
        var w = await R6Inv.WorldAsync(fx, "66ac2");
        var first = await R6Inv.Inc0007Async(w);
        await R6Inv.InvestigateAsync(w, first);
        var seq = await R12R6.SeqAsync(fx, w.Org);
        await R6Inv.ClearanceRefusedAsync(await R2Pack.StatusAsync(w.Lee.Client, first, "closed"), "close without an approval");
        Assert.Equal("investigating", (string?)(await R6Inv.ReadAsync(w.Lee.Client, first))["status"]);
        Assert.DoesNotContain(await R12R6.AuditSinceAsync(fx, w.Org, seq), r => r.StartsWith(R12R6.PackClosed + "|", StringComparison.Ordinal));

        Now = R12R6.Nyc(2027, 5, 20, 10);
        await R9Calc.OkAsync(await R6Inv.ApproveAsync(fx, w.Dana, first), "Dana approves");
        await R9Calc.OkAsync(await R2Pack.StatusAsync(w.Dana.Client, first, "closed"), "Dana closes");

        Now = R12R6.Nyc(2027, 5, 21, 9);
        // Run 12 R6 (QA set-up fix, B29b, F968): POST /pack-records/{id}/reopen is a pack_records.administer route (Run9RoundR2Tests pins it) and a
        // Supervisor with the safety_coordinator template holds no administer verb, so Lee's reopen answered the route's 403 before the record was
        // looked at; Lee gets a custom role with pack_records.administer at Plant 2 (assigned by Alex) so the regulated-reopen refusal is reached
        var adminRole = await R4P.RoleAsync(w.X, "pack_records.administer");
        await R9Calc.OkAsync(await w.W.Alex.PostAsync($"{R12R6.V1}/users/{w.Lee.Id}/role-assignments",
            new { roleId = adminRole, allSites = false, siteIds = new[] { w.W.Plant2 }, reason = "Administers pack records at Plant 2 (QA set-up, F968)" }),
            "Lee gets pack_records.administer at Plant 2");
        await R9Calc.RefusedAsync(await R6Inv.PatchAsync(w.Lee.Client, first, new() { ["findings"] = "Changed after close" }), 409, R6Inv.RecordSealed, R6Inv.SealedText, "PATCH on the closed incident");
        await R9Calc.RefusedAsync(await R2Pack.ReopenAsync(w.Lee.Client, first), 409, R12R6.SealedRegulated, R6Inv.SealedRegulatedText, "reopen the closed incident");
        await R9Calc.OkAsync(await R2Pack.AddendumAsync(w.Lee.Client, first, "findings", "Interlock bypassed; supplier test confirmed the root cause", "Root cause confirmed after supplier test"),
            "the addendum is accepted");
        var effective = await R2Pack.EffectiveAsync(w.Lee.Client, first);
        Assert.Contains("supplier test confirmed", effective.ToJsonString(), StringComparison.Ordinal);
        Assert.Equal(R6Inv.Findings, R2Pack.Field(await R6Inv.ReadAsync(w.Lee.Client, first), "findings"));
    }

    // ============================================================================ AC3

    [Fact] // SAF-66-AC3: INC-0008 (unauthorized_permit_space_entry, linked to the cancelled CS-0031) puts CS-0031 once on the permit program review list (reason INC-0008); INC-0009 (near_miss on Forklift 12, powered_industrial_truck) gets one truck_operator_refresher task; INC-0007 creates neither and the Press 4 claim shows the SAF-18 text (F543); one records.packfollowup.created each; a re-evaluation creates nothing
    public async Task SAF66_AC3_GivenIncidentTypes_WhenCreatedAndReevaluated_ThenFollowUpsOnce()
    {
        // INC-0008: the shipped permit world (R2c review world, Plant 1 there: A-INV5) with the R6 content switched on as well
        var r = await R12Prc.ReviewWorldAsync(fx, "66ac3");
        await R12R6.ShippedOnAsync(fx, r.X, r.X.South);
        // Ines already holds the safety_coordinator template at Plant 1 in the R2c review world
        var review = await R12Prc.ReviewAsync(fx, r, "PR-2027-01");
        var cs0031 = await R12Prc.CancelledAsync(fx, r, "CS-0031", null);
        // Run 12 R6 (QA set-up fix, B29b, F966): INC-0008's own permit link to CS-0031 (the K-INV4 requires_link precondition, made by this test)
        // is an open permit link too, so the count is taken over the program review records' links: exactly one more after the follow-up
        static int ReviewCount(List<string> links) => links.Count(l => l.Split('|')[1] == R12Prc.ReviewType);
        var linksBefore = ReviewCount(await R12Prc.ReviewLinksAsync(fx, r.X.Org, cs0031));
        var inc8 = R9Calc.Id(await R12Rec.CreatedAsync(await R6Inv.CreateAsync(r.Ines.Client, r.X.South, "INC-0008", R6Inv.Fields(R6Inv.PermitSpaceEntry, Now.AddHours(-1))),
            "INC-0008"));
        await R12Rec.CreatedAsync(await R12Rec.LinkAsync(r.Ines.Client, inc8, "permit", cs0031), "INC-0008 links CS-0031");
        await R9Calc.OkAsync(await R2Pack.StatusAsync(r.Ines.Client, inc8, "investigating"), "INC-0008 re-evaluated by a status change");
        var links = await R12Prc.ReviewLinksAsync(fx, r.X.Org, cs0031);
        Assert.Equal(linksBefore + 1, ReviewCount(links)); // Run 12 R6 (QA set-up fix, B29b, F966)
        Assert.Contains(links, l => l.StartsWith(review + "|", StringComparison.Ordinal));
        var row = R12Prc.RowOf(await R12Prc.ReviewRowsAsync(r.Ines.Client, $"siteId={r.X.South}&from={R12Prm.Day(Now.AddDays(-1))}&to={R12Prm.Day(Now.AddDays(1))}"), cs0031);
        Assert.True(row is not null, "CS-0031 is on the review list");
        Assert.Equal("incident", R9Calc.S(row, "listedBecause"));
        Assert.True(row!.ToJsonString().Contains("INC-0008", StringComparison.Ordinal) || row.ToJsonString().Contains(inc8.ToString(), StringComparison.Ordinal),
            "the list row names INC-0008 as the reason: " + row.ToJsonString());
        Assert.Equal(1L, await R12R6.AuditCountAsync(fx, r.X.Org, R12R6.FollowUpCreated, inc8));

        // INC-0009 and INC-0007 in the R6 world (Plant 2, New York)
        var w = await R6Inv.WorldAsync(fx, "66ac3");
        var truckClass = await R12Eq.ClassAsync(fx, w.Org, R12Eq.TruckClass);
        var loc = await fx.LocationAsync(w.Org, w.W.Plant2, "Dock " + Hex(4));
        var forklift = await R4Assets.CreateAssetAsync(w.X.AdminA, R4Assets.NewAsset(truckClass, loc, "Forklift 12", "FL12-" + Hex(4).ToUpperInvariant()));
        Now = R12R6.Nyc(2027, 5, 13, 11);
        var inc9 = R9Calc.Id(await R12Rec.CreatedAsync(await R6Inv.CreateAsync(w.Dana.Client, w.W.Plant2, "INC-0009", R6Inv.Fields(R6Inv.NearMiss, R12R6.Nyc(2027, 5, 13, 8), "minor"), forklift),
            "INC-0009"));
        var inc7 = await R6Inv.Inc0007Async(w);
        Now = R12R6.Nyc(2027, 5, 14, 9);
        foreach (var i in new[] { inc9, inc7 }) await R9Calc.OkAsync(await R2Pack.StatusAsync(w.Dana.Client, i, "investigating"), "re-evaluation by a status change");

        Assert.Equal(1L, await RefresherTasksAsync(w.Org, inc9));
        Assert.Equal(1L, await R12R6.AuditCountAsync(fx, w.Org, R12R6.FollowUpCreated, inc9));
        Assert.Equal(0L, await RefresherTasksAsync(w.Org, inc7));
        Assert.Equal(0L, await R6Inv.LinksAsync(fx, w.Org, inc7, "permit"));
        Assert.Equal(0L, await R12R6.AuditCountAsync(fx, w.Org, R12R6.FollowUpCreated, inc7));

        // the exception claim on Press 4 (F543, C-8): type and site-local date of occurred_at only
        var claim = R9Calc.Id(await R12Rec.CreatedAsync(await R12R6.CreateAsync(w.Dana.Client, R12R6.Body("energy_exception", w.W.Plant2, "EXC-0007",
            new() { ["summary"] = "Press 4 die change exception (QA)", ["equipment"] = w.Press4.ToString() }, w.Press4)), "the Press 4 claim"));
        var claimView = await R6Inv.ReadAsync(w.Dana.Client, claim);
        var warnings = claimView["warnings"]?.ToJsonString() ?? string.Empty;
        Assert.Contains("An unexpected energization incident is recorded for this asset on 2027-05-12. Review this exception.", warnings, StringComparison.Ordinal);
        foreach (var t in new[] { R6Inv.WhatHappened, R6Inv.ImmediateAction, R6Inv.People }) Assert.DoesNotContain(t, warnings, StringComparison.Ordinal);
    }

    private Task<long> RefresherTasksAsync(Guid org, Guid incident) =>
        fx.CountAsync(org, """
            SELECT count(*) FROM app.review_task t JOIN app.review_task_template tt ON tt.org_id = t.org_id AND tt.id = t.template_id
            WHERE tt.code LIKE '%truck_operator_refresher' AND t.subject_kind = 'pack_record' AND t.subject_id = @r
            """, ("r", incident));

    // ============================================================================ AC4

    [Fact] // SAF-66-AC4: Bruno (Bravo administrator) and an Alpha Supervisor limited to Plant 1 get the unknown-id 404 body on GET, the corrective route and GET /reviews/tasks?subject= (no row); NC1 Lee reads (200), NC2 Lee creates a corrective work order (201)
    public async Task SAF66_AC4_GivenOtherOrgOrSite_WhenReadOrCorrective_Then404AndNc()
    {
        var w = await R6Inv.WorldAsync(fx, "66ac4");
        var inc = await R6Inv.Inc0007Async(w);
        await R6Inv.InvestigateAsync(w, inc);
        var bravo = await R12R6.BravoAsync(fx, "66ac4");
        var mo = await R2Pack.BaselinePersonAsync(fx, w.X, BaselineRoles.Supervisor, "Mo", w.W.Plant1);
        var body = await R6Inv.CorrectiveBodyAsync(fx, w);
        var before = await R6Inv.WorkOrdersTitledAsync(fx, w.Org, "Replace interlock on Press 4");
        foreach (var (c, who) in new[] { (bravo.AdminA, "Bruno"), (mo.Client, "Mo (Plant 1 only)") })
        {
            await R12R6.SameAsUnknownAsync(c, await R12R6.GetAsync(c, inc), $"{who} reads INC-0007");
            Assert.Equal(await R12Rec.NotFoundAsync(await R6Inv.CorrectiveAsync(c, Guid.CreateVersion7(), body), $"{who}: corrective on a random id"),
                await R12Rec.NotFoundAsync(await R6Inv.CorrectiveAsync(c, inc, body), $"{who}: corrective on INC-0007"));
            var random = await c.GetAsync($"{R12R6.V1}/reviews/tasks?subject={Guid.CreateVersion7()}");
            var real = await c.GetAsync($"{R12R6.V1}/reviews/tasks?subject={inc}");
            Assert.Equal(random.StatusCode, real.StatusCode);
            var text = await real.Content.ReadAsStringAsync();
            Assert.DoesNotContain(inc.ToString(), text, StringComparison.OrdinalIgnoreCase);
        }

        Assert.Equal(before, await R6Inv.WorkOrdersTitledAsync(fx, w.Org, "Replace interlock on Press 4"));
        await R9Calc.OkAsync(await R12R6.GetAsync(w.Lee.Client, inc), "NC1: Lee reads INC-0007");
        var nc2 = await R6Inv.CorrectiveAsync(w.Lee.Client, inc, body);
        Assert.Equal(HttpStatusCode.Created, nc2.StatusCode);
    }

    // ============================================================================ AC5

    [Fact] // SAF-66-AC5: the corrective request with X-Client-Operation-Id 0192f0aa-0066-7000-8000-000000000066 twice: one work order, one link, the replay 200 with the same ids; with records.packlink.added refused neither the work order nor the link exists
    public async Task SAF66_AC5_GivenReplayOrAuditFailure_WhenCorrective_ThenOneOrNone()
    {
        var w = await R6Inv.WorldAsync(fx, "66ac5");
        var inc = await R6Inv.Inc0007Async(w);
        await R6Inv.InvestigateAsync(w, inc);

        var failing = await R6Inv.CorrectiveBodyAsync(fx, w, "Failing corrective order (QA)");
        var failed = await R9Calc.WithAuditRefusedAsync(fx, w.Org, R12R6.LinkAdded, () => R6Inv.CorrectiveAsync(w.Lee.Client, inc, failing));
        Assert.False(failed.IsSuccessStatusCode, "the corrective create fails with its link audit row");
        Assert.Equal(0L, await R6Inv.WorkOrdersTitledAsync(fx, w.Org, "Failing corrective order (QA)"));
        Assert.Equal(0L, await R6Inv.LinksAsync(fx, w.Org, inc, "work_order"));

        const string op = "0192f0aa-0066-7000-8000-000000000066";
        var body = await R6Inv.CorrectiveBodyAsync(fx, w);
        var first = await R6Inv.CorrectiveAsync(w.Lee.Client, inc, body, op);
        var again = await R6Inv.CorrectiveAsync(w.Lee.Client, inc, body, op);
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        var a = await R9Calc.OkAsync(first, "first");
        var b = await R9Calc.OkAsync(again, "replay");
        Assert.Equal(R9Calc.G(a, "workOrderId"), R9Calc.G(b, "workOrderId"));
        Assert.Equal(R9Calc.G(a, "linkId"), R9Calc.G(b, "linkId"));
        Assert.Equal(1L, await R6Inv.WorkOrdersTitledAsync(fx, w.Org, "Replace interlock on Press 4"));
        Assert.Equal(1L, await R6Inv.LinksAsync(fx, w.Org, inc, "work_order"));
    }

    // ============================================================================ AC6

    [Fact] // SAF-66-AC6: an approved incident (record_version 5) closed by Dana and Lee in the same second: one 200, the other 409; exactly one records.packrecord.closed
    public async Task SAF66_AC6_GivenApprovedIncident_WhenTwoCloseAtOnce_ThenOneClose()
    {
        var w = await R6Inv.WorldAsync(fx, "66ac6");
        var inc = await R6Inv.Inc0007Async(w);
        await R6Inv.InvestigateAsync(w, inc);
        Now = R12R6.Nyc(2027, 5, 20, 10);
        await R9Calc.OkAsync(await R6Inv.ApproveAsync(fx, w.Dana, inc), "Dana approves");
        Now = R12R6.Nyc(2027, 5, 20, 10, 30);
        var both = await Task.WhenAll(R2Pack.StatusAsync(w.Dana.Client, inc, "closed"), R2Pack.StatusAsync(w.Lee.Client, inc, "closed"));
        Assert.Equal(1, both.Count(r => r.StatusCode == HttpStatusCode.OK));
        Assert.Equal(1, both.Count(r => r.StatusCode == HttpStatusCode.Conflict));
        Assert.Equal(1L, await R12R6.AuditCountAsync(fx, w.Org, R12R6.PackClosed, inc));
        Assert.Equal("closed", (string?)(await R6Inv.ReadAsync(w.Dana.Client, inc))["status"]);
    }

    // ============================================================================ person only (S27, F502)

    [Theory] // S27 / F502: a non-person actor closing an investigated incident is refused 403 regulated_action_person_only with exactly one records.regulatedaction.refused row; the status is unchanged
    [MemberData(nameof(NonPersons))]
    public async Task S27_GivenNonPerson_WhenClosingIncident_ThenPersonOnly(ActorKind kind, string source, string dbKind)
    {
        var w = await R6Inv.WorldAsync(fx, "66np" + dbKind[..2] + source[..2]);
        var inc = await R6Inv.Inc0007Async(w);
        await R6Inv.InvestigateAsync(w, inc);
        var actor = kind == ActorKind.User ? w.Dana.Id : Guid.CreateVersion7();
        var seq = await R12R6.SeqAsync(fx, w.Org);
        if (kind == ActorKind.ServiceAccount)
        {
            // Run 12 Gate 4 (disclosed amendment, F1064): a status move loads the record under visibility first (the F880 order); this random
            // service account sees no site, so it gets exactly the unknown-id answer and no audit row (as F905, F1076); the status is unchanged
            var unknown = await R12Rec.InvokeAsync(w.Org, kind, actor, source, "PackRecordService", "ChangeStatusAsync", new { toStatus = "closed" }, [Guid.CreateVersion7()]);
            seq = await R12R6.SeqAsync(fx, w.Org);
            var hidden = await R12Rec.InvokeAsync(w.Org, kind, actor, source, "PackRecordService", "ChangeStatusAsync", new { toStatus = "closed" }, [inc]);
            Assert.True(hidden is not null && unknown is not null && R12Rec.Show(hidden) == R12Rec.Show(unknown), $"{R12Rec.Show(hidden)} / {R12Rec.Show(unknown)}");
            Assert.Empty(await R12Rec.AuditSinceAsync(fx, w.Org, seq));
            Assert.Equal("investigating", (string?)(await R6Inv.ReadAsync(w.Dana.Client, inc))["status"]);
            return;
        }

        var ex = await R12Rec.InvokeAsync(w.Org, kind, actor, source, "PackRecordService", "ChangeStatusAsync", new { toStatus = "closed" }, [inc]);
        Assert.True(R12Rec.IsPersonOnly(ex), $"{source} closes an incident: {R12Rec.Show(ex)}");
        await R12Rec.OneRefusalAsync(fx, w.Org, seq, dbKind, source + " closes an incident");
        Assert.Equal("investigating", (string?)(await R6Inv.ReadAsync(w.Dana.Client, inc))["status"]);
    }

    [Theory] // Run 12 R6 (Developer ruling F920) / S27 / F502: a non-person actor creating a corrective work order from an incident is refused 403 regulated_action_person_only with exactly one records.regulatedaction.refused row; no work order and no link are written
    [MemberData(nameof(NonPersons))]
    public async Task F920_GivenNonPerson_WhenCorrectiveWorkOrder_ThenPersonOnlyOneRefusal(ActorKind kind, string source, string dbKind)
    {
        var w = await R6Inv.WorldAsync(fx, "66cw" + dbKind[..2] + source[..2]);
        var inc = await R6Inv.Inc0007Async(w);
        await R6Inv.InvestigateAsync(w, inc);
        var body = await R6Inv.CorrectiveBodyAsync(fx, w, "Corrective order by a machine (QA)");
        var actor = kind == ActorKind.User ? w.Lee.Id : Guid.CreateVersion7();
        var seq = await R12R6.SeqAsync(fx, w.Org);
        var ex = await R12Rec.InvokeAsync(w.Org, kind, actor, source, "PackRecordService", "CreateCorrectiveWorkOrderAsync", body, [inc]);
        Assert.True(R12Rec.IsPersonOnly(ex), $"{source} creates a corrective work order from an incident: {R12Rec.Show(ex)}");
        await R12Rec.OneRefusalAsync(fx, w.Org, seq, dbKind, source + " creates a corrective work order");
        Assert.Equal(0L, await R6Inv.WorkOrdersTitledAsync(fx, w.Org, "Corrective order by a machine (QA)"));
        Assert.Equal(0L, await R6Inv.LinksAsync(fx, w.Org, inc, "work_order"));
    }

    // ============================================================================ Run 12 R6 (Developer ruling F980): a closed incident takes addenda only

    /// <summary>INC-0007 investigated, approved by Dana and closed (2027-05-20 NY): sealed.</summary>
    private static async Task<Guid> ClosedInc0007Async(TestDatabase fx, R6Inv.InvW w)
    {
        var inc = await R6Inv.Inc0007Async(w);
        await R6Inv.InvestigateAsync(w, inc);
        Now = R12R6.Nyc(2027, 5, 20, 10);
        await R9Calc.OkAsync(await R6Inv.ApproveAsync(fx, w.Dana, inc), "Dana approves INC-0007");
        Now = R12R6.Nyc(2027, 5, 20, 10, 30);
        await R9Calc.OkAsync(await R2Pack.StatusAsync(w.Dana.Client, inc, "closed"), "Dana closes INC-0007");
        Now = R12R6.Nyc(2027, 5, 21, 9);
        return inc;
    }

    [Fact] // Run 12 R6 (Developer ruling F980; RS regulated record; SAF-66 "a closed incident takes addenda only"): Lee's corrective work order on the CLOSED INC-0007 answers 409 record_sealed with exactly one refusal row (records.regulatedaction.refused naming record_sealed and the action), no work order and no link
    public async Task F980_GivenClosedIncident_WhenCorrectiveWorkOrder_Then409SealedOneRefusal()
    {
        var w = await R6Inv.WorldAsync(fx, "f980");
        var inc = await ClosedInc0007Async(fx, w);
        var body = await R6Inv.CorrectiveBodyAsync(fx, w, "Corrective order after close (QA F980)");
        var seq = await R12R6.SeqAsync(fx, w.Org);
        await R9Calc.RefusedAsync(await R6Inv.CorrectiveAsync(w.Lee.Client, inc, body), 409, R6Inv.RecordSealed, R6Inv.SealedText, "corrective work order on the closed INC-0007");
        var rows = await R12R6.AuditSinceAsync(fx, w.Org, seq);
        Assert.True(rows.Count == 1, $"F980: exactly one audit row for the refused attempt, got {rows.Count}: {string.Join(" || ", rows)}");
        var p = rows[0].Split('|', 5);
        Assert.Equal(R12Rec.RegulatedRefused, p[0]);
        Assert.Equal("user", p[1]);
        foreach (var t in new[] { R6Inv.RecordSealed, "corrective_work_order", R12R6.Incident })
            Assert.True(p[4].Contains(t, StringComparison.Ordinal), $"F980: the refusal payload names {t}: {p[4]}");
        Assert.Equal(0L, await R6Inv.WorkOrdersTitledAsync(fx, w.Org, "Corrective order after close (QA F980)"));
        Assert.Equal(0L, await R6Inv.LinksAsync(fx, w.Org, inc, "work_order"));
        Assert.Equal("closed", (string?)(await R6Inv.ReadAsync(w.Dana.Client, inc))["status"]);
    }

    [Fact] // Run 12 R6 (Developer ruling F980), sibling paths: on the same closed INC-0007 a dated addendum is still accepted (the one path left open), and the corrective route on an OPEN incident of the same site still answers 201 with one work order and one link (NC)
    public async Task F980_GivenClosedIncident_WhenAddendumOrOpenSibling_ThenAddendumAndOpenOrderStillWork()
    {
        var w = await R6Inv.WorldAsync(fx, "f980s");
        var closed = await ClosedInc0007Async(fx, w);
        await R9Calc.OkAsync(await R2Pack.AddendumAsync(w.Lee.Client, closed, "findings", "Interlock bypassed; supplier test confirmed the root cause", "Root cause confirmed after supplier test"),
            "the addendum on the closed incident is accepted");
        await R9Calc.RefusedAsync(await R6Inv.CorrectiveAsync(w.Lee.Client, closed, await R6Inv.CorrectiveBodyAsync(fx, w, "Closed sibling order (QA F980)")), 409,
            R6Inv.RecordSealed, R6Inv.SealedText, "corrective on the closed incident");

        var open = R9Calc.Id(await R12Rec.CreatedAsync(await R6Inv.CreateAsync(w.Dana.Client, w.W.Plant2, "INC-0010", R6Inv.Fields(R6Inv.UnsafeCondition, R12R6.Nyc(2027, 5, 20, 8)), w.Press4),
            "Dana records INC-0010 (open)"));
        var made = await R12Rec.CreatedAsync(await R6Inv.CorrectiveAsync(w.Lee.Client, open, await R6Inv.CorrectiveBodyAsync(fx, w, "Open sibling order (QA F980)")),
            "NC: corrective on the open INC-0010");
        Assert.NotNull(R9Calc.G(made, "workOrderId"));
        Assert.Equal(1L, await R6Inv.WorkOrdersTitledAsync(fx, w.Org, "Open sibling order (QA F980)"));
        Assert.Equal(1L, await R6Inv.LinksAsync(fx, w.Org, open, "work_order"));
        Assert.Equal(0L, await R6Inv.WorkOrdersTitledAsync(fx, w.Org, "Closed sibling order (QA F980)"));
        Assert.Equal(0L, await R6Inv.LinksAsync(fx, w.Org, closed, "work_order"));
    }

    [Fact] // Run 12 R6 (Developer ruling F980), isolation: Bravo's administrator asking for a corrective order on Alpha's CLOSED INC-0007 gets the unknown-id 404 body (not the 409: no existence oracle) and no refusal row is written in Alpha; NC Lee's own request is the 409 with its one row
    public async Task F980_GivenOtherOrg_WhenCorrectiveOnClosedIncident_Then404NoOracle()
    {
        var w = await R6Inv.WorldAsync(fx, "f980x");
        var inc = await ClosedInc0007Async(fx, w);
        var bravo = await R12R6.BravoAsync(fx, "f980x");
        var body = await R6Inv.CorrectiveBodyAsync(fx, w, "Cross-org corrective (QA F980)");
        var seq = await R12R6.SeqAsync(fx, w.Org);
        Assert.Equal(await R12Rec.NotFoundAsync(await R6Inv.CorrectiveAsync(bravo.AdminA, Guid.CreateVersion7(), body), "Bravo: corrective on a random id"),
            await R12Rec.NotFoundAsync(await R6Inv.CorrectiveAsync(bravo.AdminA, inc, body), "Bravo: corrective on Alpha's closed INC-0007"));
        Assert.DoesNotContain(await R12R6.AuditSinceAsync(fx, w.Org, seq), r => r.StartsWith(R12Rec.RegulatedRefused + "|", StringComparison.Ordinal));
        Assert.Equal(0L, await R6Inv.WorkOrdersTitledAsync(fx, w.Org, "Cross-org corrective (QA F980)"));
        await R9Calc.RefusedAsync(await R6Inv.CorrectiveAsync(w.Lee.Client, inc, body), 409, R6Inv.RecordSealed, R6Inv.SealedText, "NC: Lee on the closed INC-0007");
        Assert.Single(await R12R6.AuditSinceAsync(fx, w.Org, seq), r => r.StartsWith(R12Rec.RegulatedRefused + "|", StringComparison.Ordinal));
    }

    public static TheoryData<ActorKind, string, string> NonPersons()
    {
        var d = new TheoryData<ActorKind, string, string>();
        foreach (var (k, s, db) in R12Rec.NonPersons()) d.Add(k, s, db);
        return d;
    }
}
