using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Notifications.Contracts;
using Wrenchwell.Modules.Refrigerant.Contracts;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;
using V4 = Wrenchwell.Modules.Refrigerant.Contracts.RefrigerantR4Values;

namespace Wrenchwell.Modules.Refrigerant;

/// <summary>
/// Run 14 R4 (REF-46; spec 2.3, 3.3, 4.8; RR16, RC7): the extension request record of an exceedance and its clocks. The request window clock
/// starts with the request (subject the request, start the chain's start, the chain's variant); a components delivery starts (or corrects) the
/// cap clock whose length runs from the delivered or promised date and whose cap runs from the start (content, the chain's variant cap); an
/// estimate change starts the estimate notice clock; a submission is a customer-entered fact: on time and within the cap it moves the repair due
/// through the recorded path (no approver, never "approved"), late it is flagged and moves nothing. Wrenchwell never files with EPA.
/// </summary>
public sealed class ExtensionRequestService(
    AppDbContext db, RefrigerantAccess access, IActorContext actor, IRefusalAudit refusals, IAuditWriter audit, IKeyedPackRecords keyed, IReviewClockStarter starter,
    ISubjectClocks subjectClocks, IClockCorrections corrections, IRecordedClockExtensions recorded, ExceedanceService exceedances, ExceedanceContent content, IClock clock,
    IAudienceNotifier notices)
{
    public const string EntityName = "Extension request";
    private const int ReasonMin = 3;
    private const int ReasonMax = 500;
    private static readonly string[] Conditions = ["radiological_contamination", "other_law_makes_repair_impossible", V4.ConditionComponents];

    private async Task EnsurePersonAsync(string route, Guid id, CancellationToken ct)
    {
        if (RegulatedActorGuard.IsAllowed(actor.ActorKind, actor.Source)) return;
        await refusals.WriteAsync(new AuditEntry(RefrigerantR4Events.ActionRefused, PackRecordEntityTypes.Record, id, null,
            new { route, actor_kind = actor.ActorKind.ToString(), source = actor.Source, code = RegulatedActorGuard.Code }), ct);
        throw new CodedException(403, RegulatedActorGuard.Code, "Only a person can record this on a regulated refrigerant record.");
    }

    public async Task<JsonObject> CreateAsync(Guid exceedanceId, CreateExtensionRequest req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        await EnsurePersonAsync("refrigerant.extension_requests.create", exceedanceId, ct);
        var ex = await exceedances.VisibleRecordAsync(exceedanceId, ct);
        await access.EnsureVerbAsync(Actions.Create, ex.SiteId, ct);
        var condition = req.Condition?.Trim();
        if (condition is null || !Conditions.Contains(condition)) throw new CodedException(422, RefrigerantR4Codes.ConditionInvalid, "Choose the condition of the request.",
            new Dictionary<string, object?> { ["field"] = "condition" });
        var made = await keyed.GetOrCreateAsync(new KeyedPackRecordRequest(V4.RequestType, ex.SiteId, ex.AssetId, "Refrigerant repair extension request", new Dictionary<string, string?>
        {
            ["exceedance"] = ex.Id.ToString("D"), ["condition"] = condition, ["appliance"] = ex.AssetId?.ToString("D"),
            ["estimated_completion_on"] = req.EstimatedCompletionOn is { } e ? ExceedanceService.Ds(e) : null, ["reasons"] = req.Reasons?.Trim(),
        }, $"extension_request:{ex.Id:N}:{condition}"), ct);
        if (!made.Created) throw new CodedException(409, RefrigerantR4Codes.OpenRequest, "A request for this condition is already recorded on the exceedance.",
            new Dictionary<string, object?> { ["requestId"] = made.Id });
        await keyed.LinkAsync(ex.Id, Run12SafetyValues.LinkPackRecord, made.Id, V4.RoleExtensionRequest, ct);
        var (repair, root, ruleSet) = await RepairAsync(ex, ct);
        Guid? window = null;
        if (repair is not null && ExceedanceContent.ClockCode(root, ruleSet, "extension_request") is { } code)
            window = await starter.StartAsync(new ReviewClockStart(code, ExceedanceService.RecordEntity, made.Id, ex.SiteId, repair.StartedAt ?? clock.UtcNow, repair.StartLocalDate!.Value,
                repair.SiteTzId ?? "UTC", $"extension_request:{made.Id:N}", null, false, repair.Variant), ct);
        await audit.WriteAsync(new AuditEntry(RefrigerantR4Events.RequestCreated, PackRecordEntityTypes.Record, made.Id, null,
            new { request_id = made.Id, exceedance_id = ex.Id, condition, window_clock_id = window, estimated_completion_on = req.EstimatedCompletionOn }, null, SiteId: ex.SiteId), ct);
        return new JsonObject { ["id"] = made.Id, ["exceedanceId"] = ex.Id, ["condition"] = condition, ["windowClockId"] = window };
    }

    public async Task<JsonObject> GetAsync(Guid id, CancellationToken ct = default)
    {
        var (row, fields) = await VisibleAsync(id, ct);
        var entries = await db.Set<PackRecordEntry>().AsNoTracking().Where(e => e.PackRecordId == row.Id).OrderBy(e => e.Seq).ToListAsync(ct);
        var subs = entries.Where(e => e.EntryKind == V4.KindSubmission).Select(e => ExceedanceService.PackFields(e.Fields)).ToList();
        var notice = subs.Select(s => s.GetValueOrDefault("epa_notice_on")).LastOrDefault(s => !string.IsNullOrEmpty(s));
        var condition = fields.GetValueOrDefault("condition");
        var list = new JsonArray();
        foreach (var e in entries)
        {
            var o = new JsonObject { ["id"] = e.Id, ["kind"] = e.EntryKind, ["status"] = e.Status, ["recordedBy"] = e.ActorUserId, ["occurredAt"] = e.OccurredAt };
            foreach (var (k, v) in ExceedanceService.PackFields(e.Fields)) o[k] = v;
            list.Add(o);
        }

        return new JsonObject
        {
            ["id"] = row.Id, ["exceedanceId"] = fields.GetValueOrDefault("exceedance"), ["condition"] = condition, ["applianceId"] = fields.GetValueOrDefault("appliance"),
            ["estimatedCompletionOn"] = fields.GetValueOrDefault("estimated_completion_on"), ["reasons"] = fields.GetValueOrDefault("reasons"),
            ["capRule"] = condition == V4.ConditionComponents ? "capped from the start of the repair period" : V4.ToTheExtentNeeded,
            ["epaNotice"] = notice is null ? V4.NoEpaNotice : $"EPA notice recorded on {notice}", ["entries"] = list, ["clocks"] = await ClocksJsonAsync(row.Id, ct),
            ["officialSignatureSlot"] = "declared (the authorized official signs in a later round)",
        };
    }

    public async Task<CapLines> AddDeliveryAsync(Guid id, RecordDelivery req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        await EnsurePersonAsync("refrigerant.extension_requests.delivery", id, ct);
        var (row, fields) = await VisibleAsync(id, ct);
        await access.EnsureVerbAsync(Actions.Create, row.SiteId, ct);
        if (fields.GetValueOrDefault("condition") != V4.ConditionComponents)
            throw new CodedException(422, RefrigerantR4Codes.NotComponents, "A delivery is recorded only on a request for components that are unavailable.");
        if (req.PromisedOn is null && req.DeliveredOn is null) throw new ValidationException("deliveredOn", "Give the delivered or promised date.");
        var ex = await ExceedanceOfAsync(fields, ct);
        var (repair, root, ruleSet) = await RepairAsync(ex, ct);
        var code = ExceedanceContent.ClockCode(root, ruleSet, "extension_cap") ?? throw new CodedException(422, RefrigerantR4Codes.NotComponents, "The content has no cap clock.");
        var item = ExceedanceContent.ClockItem(root, code);
        var variant = repair?.Variant;
        var variantItem = variant is null ? null : (item?["variants"] as JsonArray ?? []).OfType<JsonObject>().FirstOrDefault(v => (string?)v["code"] == variant);
        var length = (int?)(variantItem?["value"]) ?? (int?)item?["value"] ?? 0;
        var capDays = (int?)(variantItem?["cap_days"]) ?? (int?)item?["cap_days"];
        var start = repair?.StartLocalDate ?? ExceedanceOutcomeReads.Date(ExceedanceService.PackFields(ex.Fields).GetValueOrDefault("exceedance_date")) ?? DateOnly.FromDateTime(clock.UtcNow.UtcDateTime);
        var second = req.DeliveredOn ?? req.PromisedOn!.Value;
        var basis = req.DeliveredOn is not null ? "based on delivered date" : "based on promised date";
        var lengthDate = second.AddDays(length);
        DateOnly? cap = capDays is { } cd ? start.AddDays(cd) : null;
        var applies = cap is { } c && c < lengthDate ? c : lengthDate;
        var won = cap is { } c2 && c2 < lengthDate ? "cap from the start" : "length from the " + (req.DeliveredOn is not null ? "delivered date" : "promised date");
        var existing = await (from t in db.Set<ReviewTask>().AsNoTracking()
                              join k in db.Set<WorkOrderClock>().AsNoTracking() on t.ClockId equals k.Id
                              join tp in db.Set<ClockTemplate>().AsNoTracking() on k.ClockTemplateId equals tp.Id
                              where t.SubjectId == row.Id && tp.Code == code && k.DeadlineStatus != "closed" && k.DeadlineStatus != "satisfied"
                              select (Guid?)k.Id).FirstOrDefaultAsync(ct);
        Guid? capClock = existing;
        if (existing is { } k0)
            await corrections.CorrectSubjectClockAsync(k0, new CorrectSubjectClock(start, "Components delivery recorded: " + basis, null, ClockCorrectionKinds.SecondInput, null, second), ct);
        else if (repair is not null)
            capClock = await starter.StartAsync(new ReviewClockStart(code, ExceedanceService.RecordEntity, row.Id, row.SiteId, repair.StartedAt ?? clock.UtcNow, start, repair.SiteTzId ?? "UTC",
                $"extension_cap:{row.Id:N}", null, false, variant, second), ct);
        var entry = await keyed.AddEntryAsync(row.Id, V4.KindDelivery, null, new Dictionary<string, string?>
        {
            ["promised_on"] = D(req.PromisedOn), ["delivered_on"] = D(req.DeliveredOn), ["length_date"] = ExceedanceService.Ds(lengthDate), ["cap_date"] = D(cap),
            ["applies"] = ExceedanceService.Ds(applies), ["won"] = won, ["basis"] = basis,
        }, clock.UtcNow, null, ct);
        await audit.WriteAsync(new AuditEntry(RefrigerantR4Events.DeliveryRecorded, PackRecordEntityTypes.Record, row.Id, null,
            new { request_id = row.Id, entry_id = entry, promised_on = D(req.PromisedOn), delivered_on = D(req.DeliveredOn), length_date = ExceedanceService.Ds(lengthDate), cap_date = D(cap),
                applies = ExceedanceService.Ds(applies), won, basis, cap_clock_id = capClock }, null, SiteId: row.SiteId), ct);
        return new CapLines(row.Id, entry, start, second, basis, lengthDate, cap, applies, won, capClock);
    }

    public async Task<JsonObject> AddEstimateChangeAsync(Guid id, RecordEstimateChange req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        await EnsurePersonAsync("refrigerant.extension_requests.estimate", id, ct);
        var (row, fields) = await VisibleAsync(id, ct);
        await access.EnsureVerbAsync(Actions.Create, row.SiteId, ct);
        if (req.NewEstimateOn is not { } estimate) throw new ValidationException("newEstimateOn", "Give the new estimated completion date.");
        var reason = req.Reason?.Trim();
        if (string.IsNullOrEmpty(reason) || reason.Length is < ReasonMin or > ReasonMax) throw new ValidationException("reason", $"Say why, in {ReasonMin} to {ReasonMax} characters.");
        var ex = await ExceedanceOfAsync(fields, ct);
        var (repair, root, ruleSet) = await RepairAsync(ex, ct);
        var zone = repair?.SiteTzId ?? await db.Set<Site>().AsNoTracking().Where(s => s.Id == row.SiteId).Select(s => s.TimeZone).SingleAsync(ct);
        var now = clock.UtcNow;
        var entry = await keyed.AddEntryAsync(row.Id, V4.KindEstimateChange, null, new Dictionary<string, string?> { ["new_estimate_on"] = ExceedanceService.Ds(estimate), ["reason"] = reason }, now,
            null, ct);
        Guid? notice = null;
        if (ExceedanceContent.ClockCode(root, ruleSet, "estimate_notice") is { } code)
            notice = await starter.StartAsync(new ReviewClockStart(code, ExceedanceService.RecordEntity, row.Id, row.SiteId, now, SiteDateMath.ToSiteLocalDate(now, zone), zone,
                $"estimate_notice:{entry:N}"), ct);
        await audit.WriteAsync(new AuditEntry(RefrigerantR4Events.EstimateChanged, PackRecordEntityTypes.Record, row.Id, null,
            new { request_id = row.Id, entry_id = entry, new_estimate_on = ExceedanceService.Ds(estimate), reason, notice_clock_id = notice }, reason, SiteId: row.SiteId), ct);
        return new JsonObject { ["id"] = entry, ["requestId"] = row.Id, ["noticeClockId"] = notice, ["newEstimateOn"] = ExceedanceService.Ds(estimate) };
    }

    public async Task<SubmissionResult> RecordSubmissionAsync(Guid id, RecordSubmission req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        await EnsurePersonAsync("refrigerant.extension_requests.submission", id, ct);
        var (row, fields) = await VisibleAsync(id, ct);
        await access.EnsureVerbAsync(Actions.Edit, row.SiteId, ct);
        if (!await access.HasAsync(Areas.Clocks, Actions.Administer, row.SiteId, ct)) throw new ForbiddenException("You need clocks.administer at this site.");
        var kind = req.SubmissionKind?.Trim();
        if (kind is not (V4.SubmissionRequest or V4.SubmissionEstimateNotice)) throw new ValidationException("submissionKind", "Choose request or estimate_notice.");
        if (req.SubmittedOn is not { } submitted) throw new ValidationException("submittedOn", "Give the date the submission was made.");
        var channel = req.Channel?.Trim();
        if (string.IsNullOrEmpty(channel)) throw new ValidationException("channel", "Say how it was submitted.");
        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM app.pack_record WHERE id = {row.Id} FOR UPDATE", ct);
        var estimate = req.EstimatedCompletionOn ?? ExceedanceOutcomeReads.Date(fields.GetValueOrDefault("estimated_completion_on"));
        var prior = await db.Set<PackRecordEntry>().AsNoTracking().Where(e => e.PackRecordId == row.Id && e.EntryKind == V4.KindSubmission).Select(e => e.Fields).ToListAsync(ct);
        if (prior.Select(ExceedanceService.PackFields).Any(p => p.GetValueOrDefault("submission_kind") == kind && p.GetValueOrDefault("submitted_on") == ExceedanceService.Ds(submitted)
                                                                 && p.GetValueOrDefault("estimated_completion_on") == D(estimate)))
            throw new CodedException(409, RefrigerantR4Codes.DuplicateSubmission, "This submission is already recorded.");
        var ex = await ExceedanceOfAsync(fields, ct);
        var (repair, root, ruleSet) = await RepairAsync(ex, ct);
        var judgeCode = ExceedanceContent.ClockCode(root, ruleSet, kind == V4.SubmissionRequest ? "extension_request" : "estimate_notice");
        var judge = await (from t in db.Set<ReviewTask>().AsNoTracking()
                           join k in db.Set<WorkOrderClock>().AsNoTracking() on t.ClockId equals k.Id
                           join tp in db.Set<ClockTemplate>().AsNoTracking() on k.ClockTemplateId equals tp.Id
                           where t.SubjectId == row.Id && tp.Code == judgeCode
                           orderby k.CreatedAt descending
                           select new { k.Id, k.DueLocalDate, k.DeadlineStatus }).FirstOrDefaultAsync(ct);
        var late = judge?.DueLocalDate is { } jd && submitted > jd;
        // Run 14 R4 review fix R4-3: no window clock (or one with no due date) to judge the submission fails CLOSED: it is recorded and flagged
        // for review and does not move the repair due date (REF-46: "flagged ... and does not move the date"); the answer says why
        var unjudged = judge?.DueLocalDate is null;
        string? notMovedReason = late ? V4.NotMovedLate : unjudged ? V4.NotMovedNoWindow : null;
        DateOnly? cap = null;
        if (fields.GetValueOrDefault("condition") == V4.ConditionComponents)
        {
            var deliveries = await db.Set<PackRecordEntry>().AsNoTracking().Where(e => e.PackRecordId == row.Id && e.EntryKind == V4.KindDelivery).OrderByDescending(e => e.Seq)
                .Select(e => e.Fields).FirstOrDefaultAsync(ct);
            cap = deliveries is null ? null : ExceedanceOutcomeReads.Date(ExceedanceService.PackFields(deliveries).GetValueOrDefault("applies"));
        }

        var moved = false;
        DateOnly? newDue = null;
        var entryFields = new Dictionary<string, string?>
        {
            ["submission_kind"] = kind, ["submitted_on"] = ExceedanceService.Ds(submitted), ["channel"] = channel, ["epa_notice_on"] = D(req.EpaNoticeOn), ["note"] = req.Note?.Trim(),
            ["estimated_completion_on"] = D(estimate), ["late"] = late ? "true" : "false", ["cap_date"] = D(cap),
        };
        if (!late && !unjudged && repair is not null && estimate is { } est)
        {
            if (cap is { } c && est > c)
                throw new CodedException(422, RefrigerantR4Codes.BeyondCap, $"The estimated completion is after the cap {ExceedanceService.Ds(c)}.",
                    new Dictionary<string, object?> { ["capDate"] = ExceedanceService.Ds(c) });
            if (repair.DueLocalDate is { } current && est > current)
            {
                await recorded.ApplyAsync(new RecordedExtension(repair.Id, est, cap, row.Id, submitted, judge?.Id, $"Recorded {kind} submission of {ExceedanceService.Ds(submitted)} ({channel})"), ct);
                moved = true;
                newDue = est;
            }
        }

        entryFields["moved_due"] = moved ? "true" : "false";
        entryFields["new_due"] = D(newDue);
        var entry = await keyed.AddEntryAsync(row.Id, V4.KindSubmission, null, entryFields, clock.UtcNow, null, ct);
        if (judge is not null && judge.DeadlineStatus is not ("closed" or "satisfied"))
        {
            if (late) await subjectClocks.CloseAsync(judge.Id, "late", $"Submission recorded late on {ExceedanceService.Ds(submitted)}", ct);
            else await subjectClocks.SatisfyAsync(judge.Id, "done", $"Submission recorded on {ExceedanceService.Ds(submitted)}", ct);
        }

        if (unjudged)
        {
            // fix delta FX2-2: a submission no window clock judges is flagged for review and moves nothing; the refrigerant coordinators of the
            // site (fallback: its administrators) are told in this unit through the existing under-review notice (no new content type)
            await notices.NotifyAudienceAsync(RefrigerantR4Notices.UnderReview, row.SiteId, new Dictionary<string, string>
            {
                ["subject"] = "A refrigerant extension submission is flagged for review",
                ["body"] = $"A {kind} submission of {ExceedanceService.Ds(submitted)} was recorded with no request window clock to judge it; the repair due date was not moved. A person reviews it.",
            }, ExceedanceService.RecordEntity, row.Id, $"refrigerant.submission_flagged:{entry:N}", null, ct);
        }

        await audit.WriteAsync(new AuditEntry(RefrigerantR4Events.SubmissionRecorded, PackRecordEntityTypes.Record, row.Id, null,
            new { request_id = row.Id, entry_id = entry, submission_kind = kind, submitted_on = ExceedanceService.Ds(submitted), late, moved, new_due = D(newDue), cap_date = D(cap),
                epa_notice_on = D(req.EpaNoticeOn), recorded_by = actor.ActorId, flagged_for_review = unjudged, not_moved_reason = moved ? null : notMovedReason }, null, SiteId: row.SiteId), ct);
        return new SubmissionResult(row.Id, entry, late, moved, newDue, cap, req.EpaNoticeOn is { } n ? $"EPA notice recorded on {ExceedanceService.Ds(n)}" : V4.NoEpaNotice,
            moved ? null : notMovedReason);
    }

    // ------------------------------------------------------------------------------------------- support

    private sealed record RepairClock(Guid Id, DateOnly? StartLocalDate, DateOnly? DueLocalDate, string? SiteTzId, string? Variant, DateTimeOffset? StartedAt);

    private async Task<(RepairClock? Repair, JsonObject? Content, string RuleSet)> RepairAsync(PackRecord ex, CancellationToken ct)
    {
        var root = await content.ContentAsync(ex.SiteId, ct);
        var ruleSet = ExceedanceService.PackFields(ex.Fields).GetValueOrDefault("rule_set") ?? string.Empty;
        var code = ExceedanceContent.ClockCode(root, ruleSet, "repair");
        var repair = code is null ? null : await (from t in db.Set<ReviewTask>().AsNoTracking()
                                                  join k in db.Set<WorkOrderClock>().AsNoTracking() on t.ClockId equals k.Id
                                                  join tp in db.Set<ClockTemplate>().AsNoTracking() on k.ClockTemplateId equals tp.Id
                                                  where t.SubjectId == ex.Id && tp.Code == code
                                                  orderby k.CreatedAt
                                                  select new RepairClock(k.Id, k.StartLocalDate, k.DueLocalDate, k.SiteTzId, k.Variant, k.StartedAt)).FirstOrDefaultAsync(ct);
        return (repair, root, ruleSet);
    }

    private async Task<PackRecord> ExceedanceOfAsync(Dictionary<string, string?> fields, CancellationToken ct) =>
        Guid.TryParse(fields.GetValueOrDefault("exceedance"), out var exId)
            ? await db.Set<PackRecord>().AsNoTracking().SingleAsync(r => r.Id == exId, ct)
            : throw new NotFoundException(EntityName);

    private async Task<(PackRecord Row, Dictionary<string, string?> Fields)> VisibleAsync(Guid id, CancellationToken ct)
    {
        var row = await (from r in db.Set<PackRecord>().AsNoTracking()
                         join t in db.Set<RecordType>().AsNoTracking() on r.RecordTypeId equals t.Id
                         where r.Id == id && t.Code == V4.RequestType
                         select r).SingleOrDefaultAsync(ct) ?? throw new NotFoundException(EntityName);
        await access.EnsureVisibleAsync(row.SiteId, EntityName, ct);
        return (row, ExceedanceService.PackFields(row.Fields));
    }

    internal async Task<JsonArray> ClocksJsonAsync(Guid recordId, CancellationToken ct)
    {
        var list = new JsonArray();
        foreach (var k in await (from t in db.Set<ReviewTask>().AsNoTracking()
                                 join c in db.Set<WorkOrderClock>().AsNoTracking() on t.ClockId equals c.Id
                                 join tp in db.Set<ClockTemplate>().AsNoTracking() on c.ClockTemplateId equals tp.Id
                                 where t.SubjectId == recordId
                                 orderby c.CreatedAt
                                 select new { c.Id, tp.Code, tp.Name, c.DeadlineStatus, c.StartLocalDate, c.DueLocalDate, c.SecondInputLocalDate }).ToListAsync(ct))
        {
            list.Add(new JsonObject
            {
                ["clockId"] = k.Id, ["templateCode"] = k.Code, ["name"] = k.Name, ["status"] = k.DeadlineStatus, ["startLocalDate"] = D(k.StartLocalDate), ["dueLocalDate"] = D(k.DueLocalDate),
                ["secondInputLocalDate"] = D(k.SecondInputLocalDate),
            });
        }

        return list;
    }

    private static string? D(DateOnly? d) => d is { } x ? ExceedanceService.Ds(x) : null;
}
