using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 R5 QA helpers (QA22; the per-job lockout record SAF-37 to SAF-44; Functional Spec Safety R5; Addendum S5, S16, S22, S27, S39, S41;
/// forks F501 to F504, F509, F532, F590, F739m/p; B-3, B-31; brief_r5 overrides), written red first on the SHIPPED energy control pack switched
/// on at Plant 1 (x.South) through R12Proc.LibAsync. Synthetic data only. Reuses R12Proc (procedures, approval, pins, qualifications), R12Rec
/// (entries, lock row, person-only seam, role templates), R12Insp (links, audit naming), R3Sig (signing, sign-only accounts, status route),
/// R2Pack, R4P, R9Calc and R9Clk (ONE mutable clock and the Worker jobs). QA seams assumed (each lives here once; the Developer honours them or
/// raises them):
/// L1. Create: POST /lockout-records {workOrderId, procedureRevisionId?, groupMode, workDescription?, noProcedureReason?} (X-Client-Operation-Id;
///     pack_records.create at the order's site) answers 201 the record view {id, status, siteId, workOrderId, assetId, procedureRevisionId,
///     ...}; the same operation id again answers 200 with the same id. One transaction: a pack_record of type lockout_record (asset from the work
///     order), pack_record_links work_order, asset and (when a revision applies) document_revision (target = the app.document_revision id), and
///     records.packrecord.created (entity the record, payload record_type lockout_record) - no records.lockoutrecord.opened (F509, F739m). The
///     revision is the order's loto pin when present, else procedureRevisionId: a superseded revision 422 revision_superseded "Revision 2 of
///     LOTO-PRESS-04 was superseded by revision 3. Use revision 3.", a draft 422 revision_not_approved; neither a revision nor a
///     noProcedureReason (10 to 500) 422 procedure_required (a reason out of range 422 fields_invalid or procedure_required). A Closed or
///     Cancelled order 409 work_order_closed "This work order is closed. Open the lockout record on a new work order." The order is never
///     changed.
/// L2. Entries ride R1's app.pack_record_entry (B-3, F504): code and data go into fields at insert (immutable); the device identifier is
///     fields.code, with device_kind, point_label, energy_type; a step's code is fields.code with method, method_note, verified_at (ISO),
///     out_of_order ("true"/"false"), reason (a skip's reason) and continues_reason; warnings computed at insert are stored in fields.warnings
///     and returned as warnings[] (codes). The actor is the caller (actor_user_id), occurred_at the API clock (IClock), recorded_at and
///     status_changed_at the database clock. Removal is a STATUS move (removed | removed_by_other) with status_changed_by = the remover,
///     status_occurred_at = removedAt (default now) and the facts in status_reason / a removal_exception entry whose ref_entry_id is the device
///     entry. Every entry write answers 201 the entry {id, entryKind, status, fields, warnings[], ...} (a status move 200); events
///     records.packentry.added / records.packentry.status_changed with entry_kind in the payload, never records.lockoutentry.*.
/// L3. Routes (spec 5, area pack_records; X-Client-Operation-Id on every POST): POST /lockout-records/{id}/devices {deviceId, deviceKind,
///     pointLabel, energyType} (a body naming another person - appliedBy or onBehalfOf - is 422 entry_actor_is_caller); POST
///     .../devices/{entryId}/remove {removedAt?}; POST .../devices/{entryId}/remove-by-other {applierNotAtFacility {verifiedBy, verifiedAt},
///     contactEfforts, applierInformed, informedAt?} (pack_records.edit AND pack_records.approve at the site, else 403 forbidden); POST
///     .../steps {code, status, method?, methodNote?, verifiedAt?, reason?, continuesReason?} - {code verification_continues, status done,
///     continuesReason} ENDS the open verification_continues entry (one status move open -&gt; done, status_reason = the reason); POST
///     .../notifications {phase before|after, notifiedUserIds[], notifiedNames[], how}; POST .../participants {crew?, userId?} (userId other than
///     the caller 422 entry_actor_is_caller); POST .../participants/{entryId}/leave {reason}; POST .../responsible {role responsible|coordinator,
///     userId, reason?} (replacing a current responsible needs pack_records.approve and a reason: basis named_by_supervisor); POST .../handover
///     {side offgoing|oncoming, toUserId?}. GET /lockout-records/{id} answers the view with devices[{id, deviceId, status, appliedBy,
///     removalByOtherAvailable}], participants[{userId, exposed}], warnings[] and, at a site whose calendar has no shift end, the text "Shift end
///     is not set for this site; no shift-end alert is sent". GET /lockout-records/open?siteId= and GET
///     /lockout-records/skipped-steps?siteId=&amp;from=&amp;to= answer {items}; a siteId outside the caller's sites (or another organization's)
///     answers 404; without siteId the caller's sites only.
/// L4. Close: the existing POST /pack-records/{id}/status {toStatus closed | acknowledged} (pack_records.edit) runs the layout's close_requires:
///     409 close_requirements_open whose body names each open item ("Device T-044 is still applied.", "verification_continues",
///     "area_inspected", "Slot 2 (contractor acknowledged) is not signed."). A closed lockout record is sealed (B-31): an entry is 409
///     record_sealed (F590), a reopen 409 record_sealed_regulated.
/// L5. Sweeps: Worker jobs OpenLockoutJobs and LockoutShiftJobs (static RunInScopeAsync(IServiceScopeFactory, Guid, CancellationToken)) notify
///     the record site's baseline Supervisors and the Safety Coordinator template holders at the site (types lockout_open_at_completion,
///     lockout_no_responsible; subject_record_type pack_record, subject_record_id the record; DedupeKey per LockoutDedupeKeys) and write ONE
///     audit row per key (records.lockoutrecord.open_at_completion / shift_end_alerted, entity_id the record, system actor) in the notice's
///     transaction; they never change a record. The shift end is the site calendar (PUT /sites/{id}/calendar/pattern) for the local weekday.
/// L6. Procedure exchange: POST /procedure-exchanges {workOrderId, exchangeKind, fields {contractor_company, contractor_contact,
///     employer_informed_contractor, contractor_informed_employer, exchange_date, procedures_covered}} (pack_records.create) answers 201 {id};
///     GET /procedure-exchanges/{id} answers {id, status, fields, signatures[{slotNo, signerName, signedAt}]}; slots through POST
///     /pack-records/{id}/signatures (R3Sig), close through the status route to acknowledged; records.packrecord.created of type
///     procedure_exchange.
/// L7. People (S22, C-11): Ana, Ben (and Cole, Dan, Eli on demand) are baseline Technicians with the Authorized Employee template at Plant 1;
///     Carla Mendes is the Plant 1 baseline Supervisor with the Authorized Employee template (C-11: she closes records, no approve verb); Dev
///     Patel holds the Safety Coordinator template at Plant 1 (pack_records.approve). Ana and Ben hold the authorized qualification scoped to
///     the procedure; Dan and Eli do not.
/// L8. Person-only (F502): LockoutRecordService.CreateAsync(request), ApplyDeviceAsync(recordId, request), RemoveDeviceAsync(recordId,
///     entryId, request) and ProcedureExchangeService.CreateAsync(request) run the S27 guard first (403 regulated_action_person_only, one
///     records.regulatedaction.refused row in its own unit).
/// L9. Time: R9Clk.Now drives the API at the entries' fixed 2027 dates (America/Chicago, CST until 2027-03-14); regulated timestamps are the
///     database clock (R12Rec.IsDbClock).
/// </summary>
public static class R12Lock
{
    public const string V1 = R2Pack.V1;
    public const string Lockouts = V1 + "/lockout-records";
    public const string Exchanges = V1 + "/procedure-exchanges";
    public const string Identifier = "LOTO-PRESS-04";

    // types and kinds (LockoutValues)
    public const string Type = "lockout_record";
    public const string ExchangeType = "procedure_exchange";
    public const string AuthorizedEmployee = "authorized_employee";
    public const string SafetyCoordinator = "safety_coordinator";

    // events
    public const string PackCreated = "records.packrecord.created";
    public const string PackClosed = "records.packrecord.closed";
    public const string EntryAdded = R12Rec.EntryAdded;
    public const string EntryStatusChanged = R12Rec.EntryStatusChanged;
    public const string OpenAtCompletion = "records.lockoutrecord.open_at_completion";
    public const string ShiftEndAlerted = "records.lockoutrecord.shift_end_alerted";
    public const string SlotAssigned = "records.slotassignment.assigned";
    public const string ReviewTaskCreated = "reviews.task.created";
    public const string WarningShown = "identity.qualificationwarning.shown";

    // notification types and review template
    public const string OpenAtCompletionType = "lockout_open_at_completion";
    public const string NoResponsibleType = "lockout_no_responsible";
    public const string RemovedByOtherType = "lockout_removed_by_other";
    public const string RemovedByOtherReview = "lockout_removed_by_other_review";

    // codes and texts (entries)
    public const string ActorIsCaller = "entry_actor_is_caller";
    public const string ActorIsCallerText = "A device is recorded under the person who applies it. Ask that person to record it.";
    public const string WoClosed = "work_order_closed";
    public const string WoClosedText = "This work order is closed. Open the lockout record on a new work order.";
    public const string Superseded = "revision_superseded";
    public const string SupersededText = "Revision 2 of LOTO-PRESS-04 was superseded by revision 3. Use revision 3.";
    public const string NotApproved = "revision_not_approved";
    public const string ProcedureRequired = "procedure_required";
    public const string SkipReasonRequired = "skip_reason_required";
    public const string SkipReasonText = "Enter a reason for skipping this step (3 to 500 characters).";
    public const string ApplierOnly = "removal_by_applier_only";
    public const string ApplierOnlyText = "Only the person who applied this device can record its removal.";
    public const string AlreadyRemoved = "entry_already_removed";
    public const string ExceptionNotDefined = "removal_exception_not_defined";
    public const string ExceptionNotDefinedText = "The pinned procedure does not define removal by another person. The option is not available.";
    public const string HasAppliedDevice = "participant_has_applied_device";
    public const string HasAppliedDeviceText = "Remove your device before leaving the group.";
    public const string NotIncoming = "not_the_incoming_employee";
    public const string SamePerson = "handover_same_person";
    public const string CloseOpen = "close_requirements_open";
    public const string FieldsInvalid = "fields_invalid";
    public const string Forbidden = "forbidden";
    public const string RecordSealed = "record_sealed";
    public const string SealedRegulated = "record_sealed_regulated";
    public const string NotAuthorized = "not_authorized_for_procedure";
    public const string NotNotifiedBefore = "affected_not_notified_before_application";
    public const string ReleaseIncomplete = "release_steps_incomplete";
    public const string NoCoordinatorText = "No overall coordinator named";
    public const string ShiftEndNotSet = "Shift end is not set";

    // ------------------------------------------------------------------------------------------- time (L9)

    public static DateTimeOffset Chi(int y, int m, int d, int h, int min = 0) => R5.Chi(y, m, d, h, min);

    /// <summary>2027-03-08 (Monday, CST) at h:min Chicago: the entries' job day.</summary>
    public static DateTimeOffset Mar8(int h, int min = 0) => Chi(2027, 3, 8, h, min);

    public static DateTimeOffset Mar9(int h, int min = 0) => Chi(2027, 3, 9, h, min);

    /// <summary>The set-up instant (people, templates, the procedure) - well before every test instant (REG-R12-04).</summary>
    public static readonly DateTimeOffset SetUp = Chi(2027, 1, 10, 9);

    // ------------------------------------------------------------------------------------------- the world (L7)

    public sealed record W(R12Proc.Lib L, Guid Doc, List<Guid> Headers, Guid Rev, int RevNo, Guid Press4, Guid Press5, R2Pack.Person Ana, R2Pack.Person Ben,
        R2Pack.Person Carla, R2Pack.Person Dev)
    {
        public R9Calc.Ctx X => L.X;

        public Guid Org => L.X.Org;

        public Guid Site => L.X.South;
    }

    /// <summary>A person of <paramref name="baseline"/> at <paramref name="site"/> (default Plant 1) with <paramref name="template"/> instantiated there.</summary>
    public static async Task<R2Pack.Person> TemplatedAsync(TestDatabase fx, R9Calc.Ctx x, string baseline, string who, string template, Guid? site = null)
    {
        var s = site ?? x.South;
        var p = await R2Pack.BaselinePersonAsync(fx, x, baseline, who, s);
        await R12Rec.CreatedAsync(await R12Rec.InstantiateAsync(x.AdminA, template, p.Id, s, $"{who}: {template} at the site (QA)"), $"{who} gets the {template} template");
        return p;
    }

    public static Task<R2Pack.Person> AuthorizedAsync(TestDatabase fx, W w, string who, Guid? site = null) =>
        TemplatedAsync(fx, w.X, BaselineRoles.Technician, who, AuthorizedEmployee, site);

    /// <summary>
    /// The lockout organization at <see cref="SetUp"/>: R12Proc library (Marcus author, Dana approver), Ana, Ben, Carla, Dev (L7), Stamping
    /// Press 4 (linked to the procedure) and Conveyor 5 (not linked: no pin) at Plant 1; LOTO-PRESS-04 approved <paramref name="revisions"/>
    /// times (2027-01-12, 2027-01-20, 2027-02-01) - the header carries removal_exception_defined = <paramref name="exceptionDefined"/>, set by Dev
    /// (a person holding approve, S16 protected attribute) before the first approval; Ana and Ben authorized on the current revision. Now is then
    /// 2027-03-08 06:00 Chicago.
    /// </summary>
    public static async Task<W> WorldAsync(TestDatabase fx, string key, int revisions = 1, bool exceptionDefined = false)
    {
        var l = await R12Proc.LibAsync(fx, "lo-" + key, SetUp);
        var x = l.X;
        var ana = await TemplatedAsync(fx, x, BaselineRoles.Technician, "Ana", AuthorizedEmployee);
        var ben = await TemplatedAsync(fx, x, BaselineRoles.Technician, "Ben", AuthorizedEmployee);
        var carla = await TemplatedAsync(fx, x, BaselineRoles.Supervisor, "Carla", AuthorizedEmployee);
        var dev = await TemplatedAsync(fx, x, BaselineRoles.Technician, "Dev", SafetyCoordinator);
        var press4 = await R2Pack.AssetAsync(fx, x, x.South, "Stamping Press 4", "SP4");
        var press5 = await R2Pack.AssetAsync(fx, x, x.South, "Conveyor 5", "CV5");

        DateTimeOffset[] approvals = [Chi(2027, 1, 12, 9), Chi(2027, 1, 20, 9), Chi(2027, 2, 1, 9)];
        Now = approvals[0].AddDays(-1);
        var p = await R12Proc.CreateOkAsync(l.Marcus.Client, x.South, Identifier);
        await R12Proc.CompleteAsync(l, p, Identifier);
        if (exceptionDefined)
            await R9Calc.OkAsync(await R12Proc.PatchHeaderAsync(dev.Client, p.Header, new() { ["removal_exception_defined"] = "true" }), "Dev records the removal exception on the header");
        var headers = new List<Guid> { p.Header };
        for (var i = 0; i < revisions; i++)
        {
            if (i > 0)
            {
                Now = approvals[i].AddDays(-1);
                var made = await R12Rec.CreatedAsync(await R12Proc.NewRevisionAsync(l.Marcus.Client, p.Doc, $"Revision {i + 1}: QA change {Hex(4)}"), $"Marcus drafts revision {i + 1}");
                headers.Add(R9Calc.G(made, "headerRecordId") ?? await R12Proc.HeaderAsync(l.Marcus.Client, p.Doc, i + 1));
            }

            Now = approvals[i];
            await R9Calc.OkAsync(await R12Proc.ApproveAsync(fx, l.Dana.Client, p.Doc, i + 1), $"Dana approves revision {i + 1}");
        }

        await R12Rec.CreatedAsync(await R12Proc.LinkAssetAsync(l.Marcus.Client, p.Doc, press4), "LOTO-PRESS-04 covers Stamping Press 4");
        var rev = await R12Proc.RevisionIdAsync(fx, x.Org, p.Doc, revisions);
        var day = R12Proc.Day(approvals[revisions - 1]);
        foreach (var who in new[] { ana, ben }) await R12Proc.ScopedAsync(fx, l, who.Id, p.Doc, revisions, "authorized", day);
        Now = Mar8(6);
        return new W(l, p.Doc, headers, rev, revisions, press4, press5, ana, ben, carla, dev);
    }

    // ------------------------------------------------------------------------------------------- work orders

    /// <summary>A corrective order on <paramref name="asset"/> approved by administrator A (status approved).</summary>
    public static async Task<Guid> OrderAsync(TestDatabase fx, W w, Guid asset, string title)
    {
        var wo = await R12Proc.OrderOnAsync(fx, w.X, asset, title);
        await R9Calc.OkAsync(await R12Proc.MoveAsync(w.X.AdminA, wo, "approve"), "approve " + title);
        return wo;
    }

    /// <summary>WO-1042 on Stamping Press 4, approved, its safety panel acknowledged by Ana (the loto pin to the current revision).</summary>
    public static async Task<Guid> PinnedOrderAsync(TestDatabase fx, W w, string title = "WO-1042 replace platen seal")
    {
        var wo = await OrderAsync(fx, w, w.Press4, title);
        await R9Calc.OkAsync(await R12Proc.AckAsync(w.Ana.Client, wo), "Ana acknowledges the safety panel (pin)");
        return wo;
    }

    public static Task<string> WoStatusAsync(TestDatabase fx, Guid org, Guid wo) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT status FROM app.work_order WHERE id = @w", ("w", wo)));

    /// <summary>Set-up SQL (never asserted): the order completed.</summary>
    public static Task CompletedBySqlAsync(TestDatabase fx, Guid wo) =>
        fx.SuperExecWithoutTriggersAsync("UPDATE app.work_order SET status = 'completed', row_version = row_version + 1 WHERE id = @w", ("w", wo));

    /// <summary>Set-up SQL (never asserted): the order closed (R6Q.CloseBySqlAsync).</summary>
    public static Task ClosedBySqlAsync(TestDatabase fx, Guid wo) => R6Q.CloseBySqlAsync(fx, wo);

    public static Task CancelledBySqlAsync(TestDatabase fx, Guid wo) =>
        fx.SuperExecWithoutTriggersAsync("UPDATE app.work_order SET status = 'cancelled', row_version = row_version + 1 WHERE id = @w", ("w", wo));

    // ------------------------------------------------------------------------------------------- create and read (L1, L3)

    public static Dictionary<string, object?> CreateBody(Guid wo, Guid? revision = null, bool group = false, string? description = "Replace platen seal",
        string? noProcedureReason = null) => new()
    {
        ["workOrderId"] = wo, ["procedureRevisionId"] = revision, ["groupMode"] = group, ["workDescription"] = description, ["noProcedureReason"] = noProcedureReason,
    };

    public static Task<HttpResponseMessage> CreateAsync(ApiClient c, Dictionary<string, object?> body, string? op = null) => R9Calc.OpPostAsync(c, Lockouts, body, op);

    /// <summary>A lockout record opened by <paramref name="c"/> at Now; its id.</summary>
    public static async Task<Guid> OpenAsync(ApiClient c, Guid wo, Guid? revision = null, bool group = false, string what = "open the lockout record") =>
        R9Calc.Id(await R12Rec.CreatedAsync(await CreateAsync(c, CreateBody(wo, revision, group)), what));

    public static string RecordPath(Guid id) => $"{Lockouts}/{id}";

    public static Task<HttpResponseMessage> GetAsync(ApiClient c, Guid id) => c.GetAsync(RecordPath(id));

    public static async Task<JsonObject> ViewAsync(ApiClient c, Guid id) => await R9Calc.OkAsync(await GetAsync(c, id), $"GET lockout record {id}");

    public static async Task<string> ViewTextAsync(ApiClient c, Guid id) => (await ViewAsync(c, id)).ToJsonString();

    /// <summary>The participants of the view (participants[]) by user id.</summary>
    public static JsonObject? Participant(JsonObject view, Guid user) =>
        (view["participants"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault(p => R9Calc.G(p, "userId") == user);

    public static JsonObject? DeviceView(JsonObject view, Guid entry) =>
        (view["devices"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault(d => R9Calc.G(d, "id") == entry || R9Calc.G(d, "entryId") == entry);

    public static string WarningsText(JsonObject body) => body["warnings"]?.ToJsonString() ?? string.Empty;

    // ------------------------------------------------------------------------------------------- devices

    public static Dictionary<string, object?> DeviceBody(string deviceId, string kind = "lock", string point = "Main disconnect", string energy = "electrical") => new()
    {
        ["deviceId"] = deviceId, ["deviceKind"] = kind, ["pointLabel"] = point, ["energyType"] = energy,
    };

    public static Task<HttpResponseMessage> ApplyAsync(ApiClient c, Guid rec, Dictionary<string, object?> body, string? op = null) =>
        R9Calc.OpPostAsync(c, $"{RecordPath(rec)}/devices", body, op);

    /// <summary>The device applied by <paramref name="c"/> at Now; the entry id.</summary>
    public static async Task<Guid> AppliedAsync(ApiClient c, Guid rec, string deviceId, string kind = "lock", string point = "Main disconnect", string energy = "electrical") =>
        R9Calc.Id(await R12Rec.CreatedAsync(await ApplyAsync(c, rec, DeviceBody(deviceId, kind, point, energy)), $"apply {deviceId}"));

    public static Task<HttpResponseMessage> RemoveAsync(ApiClient c, Guid rec, Guid entry, DateTimeOffset? removedAt = null, string? op = null) =>
        R9Calc.OpPostAsync(c, $"{RecordPath(rec)}/devices/{entry}/remove", new Dictionary<string, object?> { ["removedAt"] = removedAt }, op);

    public static Dictionary<string, object?> FactsBody(DateTimeOffset verifiedAt, string? efforts = "Called mobile twice and left voicemail; spouse reached at 16:30, Ana is off site",
        string verifiedBy = "Plant manager L. Gray", string informed = "before_resuming", DateTimeOffset? informedAt = null) => new()
    {
        ["applierNotAtFacility"] = new Dictionary<string, object?> { ["verifiedBy"] = verifiedBy, ["verifiedAt"] = verifiedAt },
        ["contactEfforts"] = efforts, ["applierInformed"] = informed, ["informedAt"] = informedAt,
    };

    public static Task<HttpResponseMessage> RemoveByOtherAsync(ApiClient c, Guid rec, Guid entry, Dictionary<string, object?> body, string? op = null) =>
        R9Calc.OpPostAsync(c, $"{RecordPath(rec)}/devices/{entry}/remove-by-other", body, op);

    // ------------------------------------------------------------------------------------------- steps and notices

    public static Task<HttpResponseMessage> StepAsync(ApiClient c, Guid rec, string code, string status = "done", string? method = null, string? methodNote = null,
        DateTimeOffset? verifiedAt = null, string? reason = null, string? continuesReason = null, string? op = null) =>
        R9Calc.OpPostAsync(c, $"{RecordPath(rec)}/steps", new Dictionary<string, object?>
        {
            ["code"] = code, ["status"] = status, ["method"] = method, ["methodNote"] = methodNote, ["verifiedAt"] = verifiedAt, ["reason"] = reason,
            ["continuesReason"] = continuesReason,
        }, op);

    public static async Task StepOkAsync(ApiClient c, Guid rec, string code, string status = "done", string? reason = null) =>
        await R12Rec.CreatedAsync(await StepAsync(c, rec, code, status, reason: reason), $"step {code} {status}");

    public static Task<HttpResponseMessage> NoticeAsync(ApiClient c, Guid rec, string phase, Guid[]? users = null, string[]? names = null, string how = "in_person") =>
        R9Calc.OpPostAsync(c, $"{RecordPath(rec)}/notifications", new Dictionary<string, object?>
        {
            ["phase"] = phase, ["notifiedUserIds"] = users ?? [], ["notifiedNames"] = names ?? [], ["how"] = how,
        });

    /// <summary>The release side recorded by <paramref name="c"/>: area_inspected and employees_positioned done, the after notice to <paramref name="notified"/>.</summary>
    public static async Task ReleasedAsync(ApiClient c, Guid rec, Guid notified)
    {
        await StepOkAsync(c, rec, "area_inspected");
        await StepOkAsync(c, rec, "employees_positioned");
        await R12Rec.CreatedAsync(await NoticeAsync(c, rec, "after", [notified]), "the after notice");
    }

    public static Task<HttpResponseMessage> SkippedAsync(ApiClient c, Guid? site = null) =>
        c.GetAsync($"{Lockouts}/skipped-steps" + (site is { } s ? $"?siteId={s}&from=2027-03-01&to=2027-03-31" : string.Empty));

    public static Task<HttpResponseMessage> OpenListAsync(ApiClient c, Guid? site = null) =>
        c.GetAsync($"{Lockouts}/open" + (site is { } s ? $"?siteId={s}" : string.Empty));

    /// <summary>The ids of the items of a 200 list answer.</summary>
    public static async Task<List<Guid>> ItemIdsAsync(HttpResponseMessage res, string what, string key = "id")
    {
        var body = await R9Calc.OkAsync(res, what);
        return [.. R9Calc.Items(body).Select(i => R9Calc.G(i, key) ?? R9Calc.G(i, "recordId") ?? Guid.Empty)];
    }

    public static async Task<JsonObject[]> ItemsAsync(HttpResponseMessage res, string what) => R9Calc.Items(await R9Calc.OkAsync(res, what));

    // ------------------------------------------------------------------------------------------- group, responsible, handover

    public static Task<HttpResponseMessage> JoinAsync(ApiClient c, Guid rec, string? crew = "Press crew", Guid? userId = null, string? op = null) =>
        R9Calc.OpPostAsync(c, $"{RecordPath(rec)}/participants", new Dictionary<string, object?> { ["crew"] = crew, ["userId"] = userId }, op);

    public static Task<HttpResponseMessage> LeaveAsync(ApiClient c, Guid rec, Guid entry, string? reason = "Moved to another job before applying a device") =>
        R9Calc.OpPostAsync(c, $"{RecordPath(rec)}/participants/{entry}/leave", new Dictionary<string, object?> { ["reason"] = reason });

    public static Task<HttpResponseMessage> NameAsync(ApiClient c, Guid rec, Guid user, string role = "responsible", string? reason = null) =>
        R9Calc.OpPostAsync(c, $"{RecordPath(rec)}/responsible", new Dictionary<string, object?> { ["role"] = role, ["userId"] = user, ["reason"] = reason });

    public static Task<HttpResponseMessage> HandoverAsync(ApiClient c, Guid rec, string side, Guid? to = null, string? op = null) =>
        R9Calc.OpPostAsync(c, $"{RecordPath(rec)}/handover", new Dictionary<string, object?> { ["side"] = side, ["toUserId"] = to }, op);

    // ------------------------------------------------------------------------------------------- close (L4)

    public static Task<HttpResponseMessage> CloseAsync(ApiClient c, Guid rec, string toStatus = "closed") => R3Sig.StatusAsync(c, rec, toStatus);

    // ------------------------------------------------------------------------------------------- procedure exchange (L6)

    public static Dictionary<string, object?> ExchangeBody(Guid wo, string kind = "lockout", Action<Dictionary<string, object?>>? change = null)
    {
        var f = new Dictionary<string, object?>
        {
            ["contractor_company"] = "Delta Electric LLC", ["contractor_contact"] = "Sam Reyes, 555-0142", ["employer_informed_contractor"] = "true",
            ["contractor_informed_employer"] = "true", ["exchange_date"] = "2027-03-08", ["procedures_covered"] = "LOTO-PRESS-04 rev 3; Delta lockout card",
        };
        change?.Invoke(f);
        return new Dictionary<string, object?> { ["workOrderId"] = wo, ["exchangeKind"] = kind, ["fields"] = f };
    }

    public static Task<HttpResponseMessage> CreateExchangeAsync(ApiClient c, Dictionary<string, object?> body, string? op = null) => R9Calc.OpPostAsync(c, Exchanges, body, op);

    public static Task<HttpResponseMessage> GetExchangeAsync(ApiClient c, Guid id) => c.GetAsync($"{Exchanges}/{id}");

    // ------------------------------------------------------------------------------------------- database truth (L2)

    public sealed record Row(Guid Id, string Kind, int Seq, string Status, Guid Actor, Guid? Ref, Guid? StatusBy, DateTimeOffset? StatusOccurredAt, string StatusReason,
        DateTimeOffset OccurredAt, DateTimeOffset RecordedAt, DateTimeOffset? StatusChangedAt, JsonObject Fields)
    {
        public string? F(string key) => Fields[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : Fields[key]?.ToJsonString();

        public string FieldsText => Fields.ToJsonString();
    }

    private static DateTimeOffset? T(string s) => s.Length == 0 ? null : DateTimeOffset.Parse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);

    private static Guid? G(string s) => s.Length == 0 ? null : Guid.Parse(s);

    /// <summary>The entries of the record (database truth, owner context), by seq; <paramref name="kind"/> filters.</summary>
    public static async Task<List<Row>> RowsAsync(TestDatabase fx, Guid org, Guid rec, string? kind = null)
    {
        const string ts = "'YYYY-MM-DD\"T\"HH24:MI:SS.US\"Z\"'";
        var rows = await fx.AsAppAsync(org, c => Sql.RowsAsync(c, $"""
            SELECT id::text, entry_kind, seq::text, status, actor_user_id::text, coalesce(ref_entry_id::text, ''), coalesce(status_changed_by::text, ''),
                   coalesce(to_char(status_occurred_at AT TIME ZONE 'UTC', {ts}), ''), coalesce(replace(status_reason, '|', '/'), ''),
                   to_char(occurred_at AT TIME ZONE 'UTC', {ts}), to_char(recorded_at AT TIME ZONE 'UTC', {ts}),
                   coalesce(to_char(status_changed_at AT TIME ZONE 'UTC', {ts}), ''), fields::text
            FROM app.pack_record_entry WHERE pack_record_id = @r AND (@k = '' OR entry_kind = @k) ORDER BY seq
            """, ("r", rec), ("k", kind ?? string.Empty)));
        return [.. rows.Select(r =>
        {
            var p = r.Split('|', 13);
            return new Row(Guid.Parse(p[0]), p[1], int.Parse(p[2], CultureInfo.InvariantCulture), p[3], Guid.Parse(p[4]), G(p[5]), G(p[6]), T(p[7]), p[8], T(p[9])!.Value,
                T(p[10])!.Value, T(p[11]), (JsonNode.Parse(p[12]) as JsonObject) ?? []);
        })];
    }

    public static async Task<Row> RowAsync(TestDatabase fx, Guid org, Guid rec, Guid entry)
    {
        var row = (await RowsAsync(fx, org, rec)).SingleOrDefault(r => r.Id == entry);
        Assert.True(row is not null, $"entry {entry} of {rec} exists");
        return row!;
    }

    /// <summary>The device entries whose code (the device identifier) is <paramref name="device"/>.</summary>
    public static async Task<List<Row>> DevicesAsync(TestDatabase fx, Guid org, Guid rec, string? device = null) =>
        [.. (await RowsAsync(fx, org, rec, "device")).Where(r => device is null || r.F("code") == device)];

    public static async Task<List<Row>> StepsAsync(TestDatabase fx, Guid org, Guid rec, string? code = null) =>
        [.. (await RowsAsync(fx, org, rec, "step")).Where(r => code is null || r.F("code") == code)];

    /// <summary>The lockout records of the organization (database truth).</summary>
    public static Task<long> RecordCountAsync(TestDatabase fx, Guid org, string type = Type) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.pack_record p JOIN rules.record_type t ON t.id = p.record_type_id WHERE t.code = @c", ("c", type));

    public static Task<string> RecordStatusAsync(TestDatabase fx, Guid org, Guid rec) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT status FROM app.pack_record WHERE id = @r", ("r", rec)));

    /// <summary>Audit rows of <paramref name="action"/> about the record (pack_record_id in the payload) whose payload names <paramref name="entryKind"/>.</summary>
    public static Task<long> EntryAuditAsync(TestDatabase fx, Guid org, Guid rec, string action, string entryKind) =>
        fx.CountAsync(org, "SELECT count(*) FROM audit.audit_event WHERE action = @a AND new_value ->> 'pack_record_id' = @r AND new_value ->> 'entry_kind' = @k",
            ("a", action), ("r", rec.ToString()), ("k", entryKind));

    /// <summary>The records.packrecord.created rows of the record carrying the type in the payload.</summary>
    public static Task<long> CreatedAuditAsync(TestDatabase fx, Guid org, Guid rec, string type = Type) =>
        fx.CountAsync(org, "SELECT count(*) FROM audit.audit_event WHERE action = @a AND entity_id = @r AND new_value::text LIKE '%' || @t || '%'",
            ("a", PackCreated), ("r", rec), ("t", type));

    /// <summary>The notifications of <paramref name="type"/> (plain or safety.-prefixed) as "recipient|dedupe_key|subject_record_type|subject_record_id".</summary>
    public static Task<List<string>> NoticeRowsAsync(TestDatabase fx, Guid org, string type) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT n.recipient_user_id::text, coalesce(n.dedupe_key, ''), coalesce(n.subject_record_type, ''), coalesce(n.subject_record_id::text, '')
            FROM app.notification n JOIN platform.notification_type t ON t.id = n.notification_type_id
            WHERE t.code IN (@t, 'safety.' || @t) AND (n.dedupe_key IS NULL OR n.dedupe_key NOT LIKE 'esc:%') ORDER BY n.created_at, n.id
            """, ("t", type)));

    /// <summary>
    /// The dedupe keys of the notices of <paramref name="type"/> to <paramref name="recipient"/>. Developer set-up fix (R5 build): the notifier
    /// stores a notice's dedupe_key as "{key}:{recipient:N}" (Notifier.DispatchAsync; uq_notification_dedupe is per type and stored key, so the
    /// recipient is part of the stored key by design); the helper reads back the key the caller gave by removing that recipient suffix.
    /// </summary>
    public static async Task<List<string>> KeysAsync(TestDatabase fx, Guid org, string type, Guid recipient) =>
        [.. (await NoticeRowsAsync(fx, org, type)).Select(r => r.Split('|')).Where(p => p[0] == recipient.ToString())
            .Select(p => p[1].EndsWith(":" + recipient.ToString("N"), StringComparison.Ordinal) ? p[1][..^(recipient.ToString("N").Length + 1)] : p[1])];

    /// <summary>The slot assignments of the record (active) as "slot|user".</summary>
    public static Task<List<string>> RosterAsync(TestDatabase fx, Guid org, Guid rec) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, "SELECT slot_no::text, assigned_user_id::text FROM app.record_slot_assignment WHERE pack_record_id = @r AND withdrawn_at IS NULL ORDER BY slot_no, assigned_user_id",
            ("r", rec)));

    /// <summary>The review tasks of the template code on the record as "state|assignee_user_id|assignee_role_id".</summary>
    public static Task<List<string>> ReviewTasksAsync(TestDatabase fx, Guid org, Guid rec, string template = RemovedByOtherReview) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT t.state, coalesce(t.assignee_user_id::text, ''), coalesce(t.assignee_role_id::text, '')
            FROM app.review_task t JOIN app.review_task_template tt ON tt.org_id = t.org_id AND tt.id = t.template_id
            WHERE tt.code = @c AND t.subject_kind = 'pack_record' AND t.subject_id = @r
            """, ("c", template), ("r", rec)));

    // ------------------------------------------------------------------------------------------- sweeps and calendar (L5)

    public static Task OpenSweepAsync(Guid org, DateTimeOffset at, int times = 1) => JobAsync("OpenLockoutJobs", org, at, times);

    public static Task ShiftSweepAsync(Guid org, DateTimeOffset at, int times = 1) => JobAsync("LockoutShiftJobs", org, at, times);

    /// <summary>The site's weekly pattern: Monday to Friday <paramref name="start"/> to <paramref name="end"/> local (PLT-39).</summary>
    public static async Task CalendarAsync(ApiClient admin, Guid site, string start = "06:00", string end = "14:30")
    {
        var days = Enumerable.Range(1, 5).Select(d => new { weekday = d, start, end }).ToArray();
        await R9Calc.OkAsync(await admin.PutAsync($"{V1}/sites/{site}/calendar/pattern", new { days, note = "Day shift (QA)" }), "the site calendar day shift");
    }

    // ------------------------------------------------------------------------------------------- other organization and unknown ids

    /// <summary>Bravo: another organization (energy control family not switched on), its administrator.</summary>
    public static async Task<R9Calc.Ctx> BravoAsync(TestDatabase fx, string key) => await R12Pack.OrgAsync(fx, "lob-" + key, Now);

    /// <summary>The 404 body (traceId removed) of <paramref name="res"/>.</summary>
    public static Task<string> NotFoundAsync(HttpResponseMessage res, string what) => R12Rec.NotFoundAsync(res, what);

    public static bool Ok(HttpResponseMessage r) => r.StatusCode is HttpStatusCode.OK or HttpStatusCode.Created;

    public static async Task<string> BodyAsync(HttpResponseMessage r) => await r.Content.ReadAsStringAsync();
}
