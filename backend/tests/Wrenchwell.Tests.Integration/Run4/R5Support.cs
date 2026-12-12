using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Data;
using Wrenchwell.Modules.Scheduling.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;

namespace Wrenchwell.Tests.Integration.Run4;

/// <summary>
/// Run 4 R5 QA helpers (inspections: WOM-50 tracker, PMS-23 pre-use checks, PMS-24 routes, PMS-22 AC5/AC6; Functional Spec Inspections v1
/// sections 4-9, 11, 13, 14; forks K79-K87 in dev_scratch\briefs\r5_forks.md; contracts InspectionContracts.cs and the R5 additions in
/// PmContracts.cs / PmR4Contracts.cs). Everything new is reached through HTTP (JSON camelCase of the contracts), SQL text (M051 column names
/// per spec 4.1 and K79/K81/K82) or the R3/R4 job helpers, so the project compiles before the round exists and the tests fail at run time
/// (red). Assumptions encoded once here (QA; the Developer rules at Gate 4 if they differ), on top of G1-G6 (R3Support), B1-B5 (R2Support)
/// and R1-R5 (R4Support):
/// I1. Routes (K79/K81/K82), all under /api/v1: GET /scheduling/inspections?tab=tracker&amp;...; GET /scheduling/inspections/preuse (the Pre-use tab, K88); GET /scheduling/inspections/{id};
///     POST .../{id}/result (RecordInspectionResult); POST .../{id}/addenda (InspectionAddendumInput); POST .../{id}/schedule;
///     POST .../existing (ExistingCertificateInput); GET .../export; GET .../preuse/{cycleId} (PreuseCheckView); POST .../preuse/{cycleId}/submit
///     (SubmitPreuseCheck); POST /work-orders/{id}/assets/{lineId}/skip {reason}. GET .../preuse answers {items: PreuseCheckDue[]} (a bare
///     array is accepted too, <see cref="ItemsOf"/>).
/// I2. CONTRACT GAP: PmScheduleInput has no Regulatory, Authority or RequirementText field, yet K79 generates instances only for a PM with
///     regulatory = true. The set-up sets kind inspection_periodic through the API and then pm_schedule.regulatory, authority and
///     requirement_text as the database superuser with triggers off BEFORE activation (the R1b A4 pattern), never to assert behaviour.
/// I3. The generated order is not completed before the result: the planner records the result "with a reason" (IS4 guard, K79 "least
///     invasive path"), so every result body carries <see cref="RecordReason"/> unless a test is about that guard.
/// I4. A certificate file is uploaded through the existing order file route (POST /work-orders/{id}/attachments, R5aQa E11) on the
///     generated order; its fileId is the certificateFileId. There is no free-standing file route, so an entered certificate (no order)
///     carries no file in these tests.
/// I5. Inspection audit rows carry the inspection instance id as entity_id (entity type 'inspection', K80); pre-use rows carry the
///     submission id or the cycle id (<see cref="PreuseAuditAsync"/> counts both).
/// I6. Inspection reminder rows in reminder_log carry the inspection instance id as item_id and thresholds "ins-due-N" / "ins-exp-N" (K83).
/// I7. A pre-use PM is created with one daily fixed calendar trigger (K88: the accepted carrier; the server applies per_working_day); the site
///     calendar is set through the existing route PUT /sites/{id}/calendar/pattern (all seven days working unless the test is about the
///     weekly pattern) and closed days through POST /sites/{id}/calendar/exceptions (kind closed).
/// I8. A route PM is created with kind route, Stops (PmRouteStopInput) and an EMPTY Targets list (K82 does not say whether targets are also
///     sent; ambiguity reported). K88: WorkOrderView carries pmScheduleKind and skippedStopCount; lines carry skipReason.
/// I9. K97 (replaces the K79 "seal in the same submit" reading): a pass leaves the instance Passed; POST .../{id}/seal (SealInspection {rowVersion})
///     by a different person with scheduling.approve seals it. The default sealer is the second administrator (<see cref="PassAndSealAsync"/>).
/// I10. K98: every pre-use submission creates an inspection_instance (tier preuse, source preuse_submission) whose id is PreuseCheckView.InspectionId;
///     corrections go through the existing addenda route on that instance.
/// </summary>
public static class R5Ins
{
    public const string Ins = "/api/v1/scheduling/inspections";
    public const string Wo = "/api/v1/work-orders";
    public const string Sites = "/api/v1/sites";
    public const string Chicago = R1b.Chicago;
    public const string Auckland = R1b.Auckland;

    public const string KindPeriodic = "inspection_periodic";
    public const string KindPreuse = "inspection_preuse";
    public const string KindRoute = "route";

    public const string RuleSet = "scheduling.inspections";
    public const string RecordReason = "Inspector's paper report received before the order closed (synthetic)";
    public const string Authority = "QA Synthetic Authority (not a real regulator)";
    public const string RequirementText = "Annual thorough examination of the lifting equipment (synthetic requirement)";
    public const string DefectNotice = "inspection_defect";

    public static DateOnly T => R1b.LocalToday(Chicago);

    public static string Unique(string prefix = "QA INS") => $"{prefix} {Guid.NewGuid().ToString("N")[..8]}";

    // ------------------------------------------------------------------------------------------- jobs (shifted clock, R3/R4 helpers)

    public static Task<PmSweepResult?> SweepAsync(Guid org, DateTimeOffset? at = null) => R4Pm.SweepAsync(org, at);

    public static Task<object?> RemindAsync(Guid org, DateTimeOffset at) => R3Pm.RemindAsync(org, at);

    public static DateTimeOffset Morning(DateOnly day, string zone = Chicago) => R3Pm.Morning(day, zone);

    // ------------------------------------------------------------------------------------------- rule data

    public static Task<int> RuleIntAsync(TestDatabase fx, Guid org, string key) =>
        fx.RunAsync(org, async sp => await sp.GetRequiredService<RuleLookup>().IntAsync(RuleSet, key));

    // ------------------------------------------------------------------------------------------- regulatory PM (WOM-50)

    /// <summary>
    /// A regulated annual PM of kind inspection_periodic on <paramref name="assets"/> (hard maximum 12 months, due in <paramref name="dueIn"/>
    /// days, lead 14), made regulatory by set-up SQL (I2), activated by the second administrator and swept now; returns the PM id.
    /// </summary>
    public static async Task<Guid> RegulatoryAsync(TestDatabase fx, R2Pm.Ctx c, Guid[] assets, bool certificateRequired = false, int dueIn = 10, Guid? team = null,
        Guid? site = null, IEnumerable<Dictionary<string, object?>>? moreTriggers = null, bool sweep = true)
    {
        var body = RegulatoryBody(c, assets, certificateRequired, dueIn, team, site, moreTriggers);
        var pm = R1b.Id(await R2Pm.CreateOkAsync(c.Admin, body));
        await MakeRegulatoryAsync(fx, pm);
        await R2Pm.ActivateOkAsync(await R2Pm.Admin2Async(fx, c), pm, c.Admin);
        if (sweep) await SweepAsync(c.Org);
        return pm;
    }

    public static Dictionary<string, object?> RegulatoryBody(R2Pm.Ctx c, Guid[] assets, bool certificateRequired = false, int dueIn = 10, Guid? team = null, Guid? site = null,
        IEnumerable<Dictionary<string, object?>>? moreTriggers = null)
    {
        var triggers = new List<Dictionary<string, object?>> { R2Pm.Trigger(R2Pm.Cal(12, "months", "fixed", T.AddDays(dueIn))) };
        if (moreTriggers is not null) triggers.AddRange(moreTriggers);
        var input = R2Pm.Input(c, name: Unique("QA annual examination"), targets: assets.Select(a => R2Pm.AssetTarget(a, site ?? c.Site)), triggers: triggers);
        R2Pm.Regulated(input, 12, "months");
        input["kind"] = KindPeriodic;
        input["leadTimeDays"] = 14;
        input["assigneeTeamId"] = team;
        input["certificateRequired"] = certificateRequired;
        return input;
    }

    /// <summary>I2 set-up: regulatory = true with the synthetic authority and requirement text (PmScheduleInput has no field for them).</summary>
    public static Task<int> MakeRegulatoryAsync(TestDatabase fx, Guid pm) =>
        fx.SuperExecWithoutTriggersAsync("UPDATE app.pm_schedule SET regulated = true, regulatory = true, authority = @a, requirement_text = @t WHERE id = @p",
            ("a", Authority), ("t", RequirementText), ("p", pm));

    // ------------------------------------------------------------------------------------------- pre-use PM (PMS-23)

    /// <summary>A published inspection checklist with two check steps (the pre-use questions); returns the template id.</summary>
    public static async Task<Guid> PreuseChecklistAsync(R2Pm.Ctx c, string name = "Forklift pre-use check") =>
        (await R4aQa.PublishedAsync(c.Admin, R4aQa.Unique(name), [R4aQa.Step("check", "Horn works"), R4aQa.Step("check", "Forks free of cracks")], kind: "inspection")).Template;

    /// <summary>An active pre-use PM (kind inspection_preuse, daily trigger, I7) on one asset; returns the PM id.</summary>
    public static async Task<Guid> PreusePmAsync(R2Pm.Ctx c, Guid asset, Guid checklist, Guid? site = null)
    {
        var input = R2Pm.Input(c, name: Unique("QA pre-use"), targets: [R2Pm.AssetTarget(asset, site ?? c.Site)],
            triggers: [R2Pm.Trigger(R2Pm.Cal(1, "days", "fixed", T))]);
        input["kind"] = KindPreuse;
        input["checklistTemplateId"] = checklist;
        input["leadTimeDays"] = 0;
        return R1b.Id(await R2Pm.ActiveAsync(c, input));
    }

    /// <summary>I7: every weekday 06:00-18:00 working at the site (existing calendar route).</summary>
    public static async Task AllDaysWorkingAsync(ApiClient admin, Guid site) =>
        await PatternAsync(admin, site, [0, 1, 2, 3, 4, 5, 6]);

    public static async Task PatternAsync(ApiClient admin, Guid site, int[] weekdays)
    {
        var res = await admin.PutAsync($"{Sites}/{site}/calendar/pattern", new
        {
            days = weekdays.Select(d => new { weekday = d, start = "06:00", end = "18:00" }).ToArray(), effectiveFrom = (string?)null, note = "QA working pattern (synthetic)",
        });
        Assert.True(res.IsSuccessStatusCode, $"set the working pattern: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
    }

    /// <summary>I7: a closed day of the site calendar (existing calendar route).</summary>
    public static async Task ClosedDayAsync(ApiClient admin, Guid site, DateOnly day)
    {
        var res = await admin.PostAsync($"{Sites}/{site}/calendar/exceptions", new
        {
            date = R1b.Day(day), kind = "closed", start = (string?)null, end = (string?)null, repeatsYearly = false, note = "QA closed day (synthetic)",
        });
        Assert.True(res.IsSuccessStatusCode, $"add the closed day: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
    }

    /// <summary>The submit body: one line per step of the check view, all pass unless a step label is in <paramref name="failing"/>.</summary>
    public static Dictionary<string, object?> PreuseBody(JsonObject view, string[]? failing = null, DateTimeOffset? clientTime = null, string? deviceId = "qa-phone-320")
    {
        var lines = R1b.Items(view, "steps").Select(s =>
        {
            var label = (string?)s["label"];
            var fail = failing?.Contains(label) == true;
            return new Dictionary<string, object?>
            {
                ["stepId"] = s["stepId"]?.DeepClone(), ["label"] = label, ["result"] = fail ? "fail" : "pass", ["note"] = fail ? "Crack at the heel of the left fork (synthetic)" : null,
            };
        }).ToList();
        return new Dictionary<string, object?> { ["results"] = lines, ["clientTime"] = clientTime ?? DateTimeOffset.UtcNow.AddSeconds(-30), ["deviceId"] = deviceId };
    }

    // ------------------------------------------------------------------------------------------- route PM (PMS-24)

    public static Dictionary<string, object?> Stop(Guid? asset, Guid? location, Guid? checklist, int sequence) => new()
    {
        ["assetId"] = asset, ["locationId"] = location, ["checklistTemplateId"] = checklist, ["sequence"] = sequence,
    };

    /// <summary>A route PM body (kind route, I8): monthly fixed due in <paramref name="dueIn"/> days, lead 14, the given stops, no targets.</summary>
    public static Dictionary<string, object?> RouteBody(R2Pm.Ctx c, IEnumerable<Dictionary<string, object?>> stops, int dueIn = 5)
    {
        var input = R2Pm.Input(c, name: Unique("QA route"), targets: [], triggers: [R2Pm.Trigger(R2Pm.Monthly(T.AddDays(dueIn)))]);
        input["kind"] = KindRoute;
        input["leadTimeDays"] = 14;
        input["stops"] = stops.ToList();
        return input;
    }

    public static Task<HttpResponseMessage> SkipStopAsync(ApiClient c, Guid wo, Guid line, string? reason) =>
        c.PostAsync($"{Wo}/{wo}/assets/{line}/skip", new Dictionary<string, object?> { ["reason"] = reason });

    // ------------------------------------------------------------------------------------------- inspection routes (I1)

    public static Task<HttpResponseMessage> ListAsync(ApiClient c, string? query = null) => c.GetAsync(Ins + (string.IsNullOrEmpty(query) ? string.Empty : "?" + query));

    public static async Task<JsonObject> ListOkAsync(ApiClient c, string? query = null) => await R1b.OkAsync(await ListAsync(c, query), $"GET inspections {query}");

    public static Task<HttpResponseMessage> GetAsync(ApiClient c, Guid id) => c.GetAsync($"{Ins}/{id}");

    public static async Task<JsonObject> ViewAsync(ApiClient c, Guid id) => await R1b.OkAsync(await GetAsync(c, id), "GET inspection");

    public static int Rv(JsonObject view) => (int?)view["rowVersion"] ?? 0;

    /// <summary>The ins-result body (camelCase of RecordInspectionResult); pass by default, performed today by an internal user, reason per I3.</summary>
    public static Dictionary<string, object?> ResultBody(string? result = "pass", DateOnly? performed = null, string? performedByKind = "internal", Guid? inspectorUserId = null,
        string? inspectorName = "QA Inspector (synthetic)", string? inspectorCompany = null, string? qualificationRef = null, string? certificateNumber = null,
        DateOnly? certificateExpiry = null, Guid? certificateFileId = null, string? findingLevel = null, string? findingNote = null, bool? outOfServiceRequested = false,
        string? note = null, string? reason = RecordReason) => new()
    {
        ["performedLocalDate"] = R1b.Day(performed ?? T), ["performedByKind"] = performedByKind, ["inspectorUserId"] = inspectorUserId, ["inspectorName"] = inspectorName,
        ["inspectorCompany"] = inspectorCompany, ["inspectorQualificationRef"] = qualificationRef, ["result"] = result, ["certificateNumber"] = certificateNumber,
        ["certificateExpiryLocalDate"] = certificateExpiry is { } e ? R1b.Day(e) : null, ["certificateFileId"] = certificateFileId, ["findingLevel"] = findingLevel,
        ["findingNote"] = findingNote, ["outOfServiceRequested"] = outOfServiceRequested, ["note"] = note, ["reason"] = reason, ["rowVersion"] = null,
    };

    public static Dictionary<string, object?> PassBody(DateOnly? certificateExpiry = null, string? certificateNumber = "QA-CERT-0001", Guid? fileId = null, DateOnly? performed = null) =>
        ResultBody("pass", performed: performed, certificateNumber: certificateNumber, certificateExpiry: certificateExpiry, certificateFileId: fileId);

    public static Dictionary<string, object?> FailBody(string? level = "major", string? note = "Wire rope broken strands beyond the discard criterion (synthetic)") =>
        ResultBody("fail", findingLevel: level, findingNote: note);

    /// <summary>POST result with the current row version read by <paramref name="reader"/> (default the caller) when the body has none.</summary>
    public static async Task<HttpResponseMessage> RecordAsync(ApiClient c, Guid id, Dictionary<string, object?> body, ApiClient? reader = null)
    {
        if (body.GetValueOrDefault("rowVersion") is null)
        {
            var res = await GetAsync(reader ?? c, id);
            if (res.StatusCode == HttpStatusCode.OK) body["rowVersion"] = Rv((JsonNode.Parse(await res.Content.ReadAsStringAsync()) as JsonObject)!);
        }

        return await c.PostAsync($"{Ins}/{id}/result", body);
    }

    public static async Task<JsonObject> RecordOkAsync(ApiClient c, Guid id, Dictionary<string, object?> body) => await R1b.OkAsync(await RecordAsync(c, id, body), "record inspection result");

    /// <summary>K97: POST .../{id}/seal {rowVersion} (SealInspection) with the current row version read by <paramref name="reader"/> (default the caller) when none is given.</summary>
    public static async Task<HttpResponseMessage> SealAsync(ApiClient c, Guid id, int? rowVersion = null, ApiClient? reader = null)
    {
        if (rowVersion is null)
        {
            var res = await GetAsync(reader ?? c, id);
            if (res.StatusCode == HttpStatusCode.OK) rowVersion = Rv((JsonNode.Parse(await res.Content.ReadAsStringAsync()) as JsonObject)!);
        }

        return await c.PostAsync($"{Ins}/{id}/seal", new Dictionary<string, object?> { ["rowVersion"] = rowVersion });
    }

    public static async Task<JsonObject> SealOkAsync(ApiClient c, Guid id) => await R1b.OkAsync(await SealAsync(c, id), "seal inspection");

    /// <summary>K97 two-person path: <paramref name="recorder"/> records the pass (Passed), the second administrator (scheduling.approve, a different person) seals; returns the sealed view.</summary>
    public static async Task<JsonObject> PassAndSealAsync(TestDatabase fx, R2Pm.Ctx c, ApiClient recorder, Guid id, Dictionary<string, object?> body, ApiClient? sealer = null)
    {
        var passed = await RecordOkAsync(recorder, id, body);
        Assert.Equal(InspectionStates.Passed, (string?)passed["state"]);
        return await SealOkAsync(sealer ?? await R2Pm.Admin2Async(fx, c), id);
    }

    public static Dictionary<string, object?> AddendumBody(string? kind, string? reason = "Certificate received from the inspection body (synthetic)", DateOnly? effective = null,
        Guid? fileId = null, Dictionary<string, object?>? after = null) => new()
    {
        ["kind"] = kind, ["effectiveLocalDate"] = R1b.Day(effective ?? T), ["reason"] = reason, ["fileId"] = fileId, ["after"] = after,
    };

    public static Task<HttpResponseMessage> AddendumAsync(ApiClient c, Guid id, Dictionary<string, object?> body) => c.PostAsync($"{Ins}/{id}/addenda", body);

    public static Dictionary<string, object?> ExistingBody(Guid? asset, Guid? location, string? requirementName = null, DateOnly? performed = null, DateOnly? expiry = null,
        string? inspectorName = "Contract Inspector (synthetic)", string? company = "QA Lifting Surveys Ltd (synthetic)", string? certificateNumber = "QA-EXIST-0001",
        string? authority = Authority, Guid? fileId = null) => new()
    {
        ["assetId"] = asset, ["locationId"] = location, ["requirementName"] = requirementName ?? Unique("QA existing certificate"), ["authority"] = authority,
        ["performedLocalDate"] = R1b.Day(performed ?? T.AddDays(-30)), ["inspectorName"] = inspectorName, ["inspectorCompany"] = company,
        ["certificateNumber"] = certificateNumber, ["certificateExpiryLocalDate"] = R1b.Day(expiry ?? T.AddMonths(11)), ["certificateFileId"] = fileId,
        ["note"] = "Entered from the paper certificate (synthetic)",
    };

    public static Task<HttpResponseMessage> ExistingAsync(ApiClient c, Dictionary<string, object?> body) => c.PostAsync($"{Ins}/existing", body);

    public static async Task<JsonObject> ExistingOkAsync(ApiClient c, Dictionary<string, object?> body) => await R3Pm.OkOrCreatedAsync(await ExistingAsync(c, body), "add existing certificate");

    public static Task<HttpResponseMessage> ScheduleAsync(ApiClient c, Guid id, DateTimeOffset? start, DateTimeOffset? end, string? reason = "Booked with the contractor (synthetic)") =>
        c.PostAsync($"{Ins}/{id}/schedule", new Dictionary<string, object?> { ["scheduledStart"] = start, ["scheduledEnd"] = end, ["reason"] = reason });

    public static Task<HttpResponseMessage> ExportAsync(ApiClient c, string? query = null) => c.GetAsync($"{Ins}/export" + (string.IsNullOrEmpty(query) ? string.Empty : "?" + query));

    public static async Task<string> ExportOkAsync(ApiClient c, string? query = null)
    {
        var res = await ExportAsync(c, query);
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"inspection export: expected 200, got {(int)res.StatusCode}: {text}");
        Assert.True(res.Content.Headers.ContentType?.MediaType == "text/csv", $"inspection export: expected text/csv, got {res.Content.Headers.ContentType}");
        return text;
    }

    public static Task<HttpResponseMessage> PreuseListAsync(ApiClient c) => c.GetAsync($"{Ins}/preuse"); // K88

    public static async Task<JsonObject[]> PreuseListOkAsync(ApiClient c)
    {
        var res = await PreuseListAsync(c);
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"GET pre-use tab: expected 200, got {(int)res.StatusCode}: {text}");
        return ItemsOf(JsonNode.Parse(text));
    }

    public static Task<HttpResponseMessage> PreuseCheckAsync(ApiClient c, Guid cycle) => c.GetAsync($"{Ins}/preuse/{cycle}");

    public static async Task<JsonObject> PreuseCheckOkAsync(ApiClient c, Guid cycle) => await R1b.OkAsync(await PreuseCheckAsync(c, cycle), "GET pre-use check");

    public static Task<HttpResponseMessage> SubmitPreuseAsync(ApiClient c, Guid cycle, Dictionary<string, object?> body) => c.PostAsync($"{Ins}/preuse/{cycle}/submit", body);

    public static async Task<JsonObject> SubmitPreuseOkAsync(ApiClient c, Guid cycle, Dictionary<string, object?> body) =>
        await R3Pm.OkOrCreatedAsync(await SubmitPreuseAsync(c, cycle, body), "submit pre-use check");

    /// <summary>{items: [...]} or a bare array.</summary>
    public static JsonObject[] ItemsOf(JsonNode? node) =>
        node is JsonArray a ? [.. a.Select(n => n!.AsObject())] : R1b.Items(node);

    // ------------------------------------------------------------------------------------------- files (I4)

    /// <summary>Uploads a synthetic certificate scan to the order through the existing file route; returns its file id.</summary>
    public static async Task<Guid> CertificateFileAsync(ApiClient c, Guid wo, string name = "certificate.jpg")
    {
        var a = await R5aQa.CreatedOrOkAsync(await R5aQa.AttachAsync(c, wo, Images.Jpeg(withExif: false), name, "image/jpeg"), "upload certificate scan");
        return Guid.Parse((string)a["fileId"]!);
    }

    // ------------------------------------------------------------------------------------------- database reads (ww_app in the org's scope)

    private static async Task<JsonObject[]> RowsAsync(TestDatabase fx, Guid org, string sql, params (string Name, object? Value)[] p) =>
        [.. (await fx.AsAppAsync(org, c => Sql.RowsAsync(c, sql, p))).Select(t => (JsonNode.Parse(t) as JsonObject)!)];

    public static Task<JsonObject> InstanceRowAsync(TestDatabase fx, Guid org, Guid id) =>
        R6aQa.RowAsync(fx, org, "SELECT to_jsonb(x)::text FROM app.inspection_instance x WHERE id = @id", id);

    public static Task<JsonObject[]> InstancesOfPmAsync(TestDatabase fx, Guid org, Guid pm) =>
        RowsAsync(fx, org, "SELECT to_jsonb(x)::text FROM app.inspection_instance x WHERE pm_schedule_id = @p ORDER BY created_at, id", ("p", pm));

    public static Task<JsonObject[]> AddendaRowsAsync(TestDatabase fx, Guid org, Guid instance) =>
        RowsAsync(fx, org, "SELECT to_jsonb(x)::text FROM app.inspection_addendum x WHERE instance_id = @i ORDER BY recorded_at, id", ("i", instance));

    public static Task<JsonObject[]> PreuseRowsAsync(TestDatabase fx, Guid org, Guid pm) =>
        RowsAsync(fx, org, "SELECT to_jsonb(x)::text FROM app.inspection_preuse_check x WHERE pm_schedule_id = @p ORDER BY submitted_at, id", ("p", pm));

    public static Task<JsonObject[]> CycleRowsAsync(TestDatabase fx, Guid org, Guid pm) => R3Pm.CyclesAsync(fx, org, pm);

    public static Task<long> InstancesByNumberPrefixAsync(TestDatabase fx, Guid org, Guid pm) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.inspection_instance WHERE pm_schedule_id = @p AND number ~ '^INS-[0-9]{6,}$'", ("p", pm));

    /// <summary>Audit rows of <paramref name="action"/> on one inspection instance (I5).</summary>
    public static Task<long> InsAuditAsync(TestDatabase fx, Guid org, string action, Guid instance) =>
        fx.CountAsync(org, "SELECT count(*) FROM audit.audit_event WHERE action = @a AND entity_id = @e", ("a", action), ("e", instance));

    /// <summary>Payloads and reasons of every row of <paramref name="action"/> on one entity, as one text.</summary>
    public static Task<string> InsAuditTextAsync(TestDatabase fx, Guid org, string action, Guid entity) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, """
            SELECT coalesce(string_agg(coalesce(entity_type, '') || ' ' || coalesce(old_value::text, '') || ' ' || coalesce(new_value::text, '') || ' ' || coalesce(reason, ''), ' | ' ORDER BY seq), '')
            FROM audit.audit_event WHERE action = @a AND entity_id = @e
            """, ("a", action), ("e", entity)));

    /// <summary>Audit rows of <paramref name="action"/> on a pre-use submission or its cycle (I5).</summary>
    public static Task<long> PreuseAuditAsync(TestDatabase fx, Guid org, string action, Guid cycle) =>
        fx.CountAsync(org, """
            SELECT count(*) FROM audit.audit_event WHERE action = @a
              AND (entity_id = @c OR entity_id IN (SELECT id FROM app.inspection_preuse_check WHERE pm_cycle_id = @c))
            """, ("a", action), ("c", cycle));

    /// <summary>Organization-wide count of an action (each sweeping test owns its organization, G1).</summary>
    public static Task<long> OrgAuditAsync(TestDatabase fx, Guid org, string action) =>
        fx.CountAsync(org, "SELECT count(*) FROM audit.audit_event WHERE action = @a", ("a", action));

    /// <summary>Reminder rows about one inspection instance (I6).</summary>
    public static Task<JsonObject[]> InsReminderRowsAsync(TestDatabase fx, Guid org, Guid instance) => R3Pm.ReminderRowsAsync(fx, org, instance);

    public static JsonObject[] Sent(IEnumerable<JsonObject> rows) => [.. rows.Where(r => (string?)r["state"] == "sent")];

    /// <summary>Orders created as follow-ups (source follow_up or failed_step: the two existing follow-up sources) that carry <paramref name="asset"/> on a line.</summary>
    public static Task<long> FollowUpsOnAssetAsync(TestDatabase fx, Guid org, Guid asset) =>
        fx.CountAsync(org, """
            SELECT count(*) FROM app.work_order w
            WHERE w.source IN ('follow_up','failed_step') AND EXISTS (SELECT 1 FROM app.work_order_asset a WHERE a.org_id = w.org_id AND a.work_order_id = w.id AND a.asset_id = @a)
            """, ("a", asset));

    public static Task<JsonObject[]> LinesOfAsync(TestDatabase fx, Guid org, Guid wo) =>
        RowsAsync(fx, org, "SELECT to_jsonb(a)::text FROM app.work_order_asset a WHERE work_order_id = @w ORDER BY sequence", ("w", wo));

    public static Task<long> LineStepsFromTemplateAsync(TestDatabase fx, Guid org, Guid line, Guid template) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.work_order_step WHERE work_order_asset_id = @l AND source_template_id = @t", ("l", line), ("t", template));

    // ------------------------------------------------------------------------------------------- set-up SQL (A4)

    /// <summary>Moves an instance's due and hard maximum dates back (the inspection "sat" overdue); set-up only.</summary>
    public static Task<int> BackdateInstanceAsync(TestDatabase fx, Guid instance, DateOnly due, DateOnly hardMax) =>
        fx.SuperExecWithoutTriggersAsync("UPDATE app.inspection_instance SET due_local_date = @d, hard_max_local_date = @h WHERE id = @i", ("d", due), ("h", hardMax), ("i", instance));

    /// <summary>A pre-use cycle that was due on <paramref name="day"/> and never submitted (the check "was not done"); set-up only.</summary>
    public static async Task<Guid> PastPreuseCycleAsync(TestDatabase fx, Guid org, Guid pm, DateOnly day, string zone = Chicago)
    {
        var instance = await fx.AsAppAsync(org, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.pm_instance WHERE pm_schedule_id = @p ORDER BY created_at LIMIT 1", ("p", pm)));
        var id = Guid.CreateVersion7();
        await fx.SuperExecWithoutTriggersAsync("""
            INSERT INTO app.pm_cycle (org_id, id, instance_id, pm_schedule_id, cycle_key, trigger_kind, due_local_date, regulated, site_tz_id, created_by, updated_by, created_at)
            VALUES (@o, @id, @i, @p, @key, 'calendar', @d, false, @z, @a, @a, now() - make_interval(days => @n))
            """, ("o", org), ("id", id), ("i", instance), ("p", pm), ("key", R1b.Day(day)), ("d", day), ("z", zone), ("a", Wrenchwell.SharedKernel.SystemActor.Id),
            ("n", Math.Max(0, T.DayNumber - day.DayNumber)));
        return id;
    }

    // ------------------------------------------------------------------------------------------- json

    public static string? S(JsonObject o, string key) => (string?)o[key];

    public static Guid Gid(JsonObject o, string key) => Guid.Parse((string)o[key]!);

    public static Guid? GidN(JsonObject o, string key) => o[key] is null ? null : Guid.Parse((string)o[key]!);

    public static DateOnly D(JsonObject o, string key) => R1b.ParseDay(o[key]);

    public static DateOnly? Dn(JsonObject o, string key) => o[key] is null ? null : R1b.ParseDay(o[key]);

    public static bool B(JsonObject o, string key) => (bool?)o[key] ?? false;

    public static string[] Allowed(JsonObject view) => view["allowedActions"]?.AsArray().Select(n => (string)n!).ToArray() ?? [];

    /// <summary>The integer of the first property whose name (letters only, lower case) contains every part of <paramref name="parts"/>; null when none.</summary>
    public static int? IntPropertyLike(JsonObject o, params string[] parts)
    {
        foreach (var (k, v) in o)
        {
            var n = string.Concat(k.Where(char.IsLetter)).ToLowerInvariant();
            if (parts.All(p => n.Contains(p, StringComparison.Ordinal)) && v is JsonValue jv && jv.TryGetValue<int>(out var i)) return i;
        }

        return null;
    }
}
