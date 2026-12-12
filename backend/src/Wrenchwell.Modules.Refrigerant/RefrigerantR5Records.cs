using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Refrigerant.Contracts;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;
using V4 = Wrenchwell.Modules.Refrigerant.Contracts.RefrigerantR4Values;
using V5 = Wrenchwell.Modules.Refrigerant.Contracts.RefrigerantR5Values;

namespace Wrenchwell.Modules.Refrigerant;

/// <summary>
/// Run 14 R5 (REF-48 design, spec 2.4 suggested_band; QA W3): the band suggestion from the shipped inspection_bands rows {category, min_lb (inclusive),
/// max_lb (exclusive, null open), band}. An unknown category or full charge gives no suggestion (never evaluated as zero). No number is held here.
/// </summary>
public static class InspectionBandRules
{
    public static string? Suggest(JsonArray rows, string? category, decimal? fullChargeLb)
    {
        ArgumentNullException.ThrowIfNull(rows);
        if (string.IsNullOrWhiteSpace(category) || fullChargeLb is not { } lb) return null;
        foreach (var r in rows.OfType<JsonObject>())
        {
            if ((string?)r["category"] != category) continue;
            var min = Num(r["min_lb"]);
            var max = Num(r["max_lb"]);
            if (min is { } a && lb < a) continue;
            if (max is { } b && lb >= b) continue;
            return (string?)r["band"];
        }

        return null;
    }

    private static decimal? Num(JsonNode? n) =>
        n is JsonValue v && (v.TryGetValue<decimal>(out var d) || (v.TryGetValue<string>(out var s) && decimal.TryParse(s, NumberStyles.Number, CultureInfo.InvariantCulture, out d))) ? d : null;

    /// <summary>The rows of refrigerant.rule.&lt;set&gt;.inspection_bands of the content (rows, else values[0].value), or an empty list.</summary>
    public static JsonArray Rows(JsonObject? content, string ruleSet)
    {
        var name = $"{LeakRateObserver.SetPrefix}rule.{ExceedanceContent.Bare(ruleSet)}.inspection_bands";
        var set = (content?["ruleSets"] as JsonArray ?? []).OfType<JsonObject>().FirstOrDefault(s => (string?)s["name"] == name);
        return set?["rows"] as JsonArray ?? ((set?["values"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault()?["value"] as JsonArray) ?? [];
    }
}

/// <summary>Run 14 R5: small reads and writes shared by the R5 services (pack record fields, clocks by subject, content lists).</summary>
public sealed class RefrigerantR5Support(AppDbContext db, IClock clock)
{
    public static string Ds(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static DateOnly? Date(string? s) =>
        s is { Length: >= 10 } && DateOnly.TryParseExact(s[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;

    public static Guid? Id(string? s) => Guid.TryParse(s, out var g) ? g : null;

    public static Dictionary<string, string?> Fields(string json) => ExceedanceService.PackFields(json);

    public static string Write(IReadOnlyDictionary<string, string?> fields)
    {
        var o = new JsonObject();
        foreach (var (k, v) in fields.OrderBy(x => x.Key, StringComparer.Ordinal)) o[k] = v is null ? null : JsonValue.Create(v);
        return o.ToJsonString();
    }

    /// <summary>The record with its type code (RLS: the organization only), or null.</summary>
    public async Task<(PackRecord Row, string Type)?> RecordAsync(Guid id, CancellationToken ct)
    {
        var hit = await (from r in db.Set<PackRecord>().AsNoTracking()
                         join t in db.Set<RecordType>().AsNoTracking() on r.RecordTypeId equals t.Id
                         where r.Id == id
                         select new { r, t.Code }).SingleOrDefaultAsync(ct);
        return hit is null ? null : (hit.r, hit.Code);
    }

    /// <summary>Header fields written by the owning module into the record (same unit of work; the record's own audit rows say why).</summary>
    public async Task SetFieldsAsync(Guid recordId, IReadOnlyDictionary<string, string?> changes, CancellationToken ct)
    {
        var row = await db.Set<PackRecord>().SingleAsync(r => r.Id == recordId, ct);
        var f = Fields(row.Fields);
        foreach (var (k, v) in changes) f[k] = v;
        row.Fields = Write(f);
        await db.SaveChangesAsync(ct);
    }

    public async Task<string> ZoneAsync(Guid siteId, CancellationToken ct) =>
        await db.Set<Site>().AsNoTracking().Where(s => s.Id == siteId).Select(s => s.TimeZone).SingleOrDefaultAsync(ct) ?? "UTC";

    public async Task<DateOnly> TodayAsync(Guid siteId, CancellationToken ct) => SiteDateMath.ToSiteLocalDate(clock.UtcNow, await ZoneAsync(siteId, ct));

    public DateTimeOffset Now => clock.UtcNow;

    /// <summary>The clocks hosted by review tasks of <paramref name="subjectId"/> (any state): id, template code, status, start, due, start ref.</summary>
    public async Task<List<SubjectClock>> ClocksOfAsync(Guid subjectId, CancellationToken ct) =>
        (await (from t in db.Set<ReviewTask>().AsNoTracking()
                join k in db.Set<WorkOrderClock>().AsNoTracking() on t.ClockId equals k.Id
                join tp in db.Set<ClockTemplate>().AsNoTracking() on k.ClockTemplateId equals tp.Id
                where t.SubjectId == subjectId
                orderby k.CreatedAt
                select new { k.Id, tp.Code, k.DeadlineStatus, k.StartLocalDate, k.DueLocalDate, k.StartEventRef, k.SecondInputLocalDate }).ToListAsync(ct))
        .Select(x => new SubjectClock(x.Id, x.Code, x.DeadlineStatus ?? string.Empty, x.StartLocalDate, x.DueLocalDate, x.StartEventRef, x.SecondInputLocalDate)).ToList();

    public static bool Open(SubjectClock k) => k.Status is not ("satisfied" or "closed" or "cancelled" or "transferred");

    /// <summary>The codes of a content config list (by code), with their items.</summary>
    public static IReadOnlyList<JsonObject> ListItems(JsonObject? content, string list) =>
        [.. ((content?["config_lists"] as JsonArray ?? []).OfType<JsonObject>().FirstOrDefault(l => (string?)l["code"] == list)?["values"] as JsonArray ?? []).OfType<JsonObject>()];

    public static bool InList(JsonObject? content, string list, string? code) =>
        code is { Length: > 0 } && ListItems(content, list).Any(i => (string?)i["code"] == code);

    public async Task LockAsync(string key, CancellationToken ct) =>
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))", ct);

    /// <summary>The asset's class item code (pack_item_code of its class), or null.</summary>
    public async Task<string?> ClassItemOfAsync(Guid assetId, CancellationToken ct) =>
        await (from a in db.Set<Asset>().AsNoTracking()
               join c in db.Set<AssetClass>().AsNoTracking() on a.AssetClassId equals c.Id
               where a.Id == assetId
               select c.PackItemCode).SingleOrDefaultAsync(ct);

    /// <summary>True when the two assets are coupled on <paramref name="on"/> (a period started on or before it, not ended before it).</summary>
    public Task<bool> CoupledOnAsync(Guid a, Guid b, DateOnly on, CancellationToken ct)
    {
        var lo = a.CompareTo(b) < 0 ? a : b;
        var hi = a.CompareTo(b) < 0 ? b : a;
        return db.Set<AssetCoupling>().AsNoTracking().AnyAsync(c => ((c.AssetLoId == lo && c.AssetHiId == hi) || (c.AssetLoId == hi && c.AssetHiId == lo))
                                                                   && c.StartedOn <= on && (c.EndedOn == null || c.EndedOn >= on), ct);
    }
}

public sealed record SubjectClock(Guid Id, string Code, string Status, DateOnly? Start, DateOnly? Due, string? StartRef, DateOnly? SecondInput);

/// <summary>
/// Run 14 R5 (REF-48 to REF-58; spec 2.4, 3.1 to 3.8; QA seams V2, V4, P4): the record hook of the twelve R5 record types (the generic
/// IPackRecordTypeHook of the pack record create and final signature). It fills the system fields (the follow-up test date from the held test,
/// the suggested band from the content rows, the plan date at signing, the ALD alert source, the request keys and windows, the submission's
/// recorder and window flag), checks what the layout cannot say in data (the start of a later exceedance, the request numbers, the removal or its
/// reason), starts the request clocks of R3's templates through IReviewClockStarter once by their start keys, and writes the round's events in
/// the record's transaction. No number of the rules is held here: lengths and bands are content.
/// </summary>
public sealed class RefrigerantR5RecordHook(AppDbContext db, ExceedanceContent content, RefrigerantR5Support s, IReviewClockStarter starter, RefrigerantAccess access)
    : IPackRecordTypeHook
{
    private const int ReleaseReasonMin = 10;
    private const int ReasonMax = 500;
    private const int LateReasonMin = 3;
    private const string ManualSource = "manual";
    private const string ApiSource = "api";
    private const string RecordEntity = ExceedanceService.RecordEntity;

    public bool Handles(string recordTypeCode) => V5.Types.Contains(recordTypeCode);

    // ------------------------------------------------------------------------------------------------ create

    public async Task<string?> PrepareCreateAsync(PackRecordHookContext c, Dictionary<string, string?> fields, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(c);
        ArgumentNullException.ThrowIfNull(fields);
        string? key;
        key = await PrepareCreateCoreAsync(c, fields, ct);
        await LateDateAsync(c, fields, ct);
        return key;
    }

    /// <summary>
    /// Spec 2.4 (the Run 13 occurrence rule for a DATE record; QA V1): a record whose occurrence field is a site-local date (start, inspection,
    /// ALD audit and calibration) is late when it is entered more days after that date than the content setting refrigerant.test_late_margin_days;
    /// a late record needs late_reason (422 occurrence_late_reason_required) and carries late_entry true. A future date is the PM's refusal at
    /// signing (pm_performed_date_in_future), not here.
    /// </summary>
    private async Task LateDateAsync(PackRecordHookContext c, Dictionary<string, string?> fields, CancellationToken ct)
    {
        var field = c.RecordTypeCode switch
        {
            V5.StartType => "follow_up_test_date",
            V5.InspectionType => "inspection_date",
            V5.AldAuditType or V5.AldCalibrationType => "performed_on",
            _ => null,
        };
        if (field is null || RefrigerantR5Support.Date(fields.GetValueOrDefault(field)) is not { } on) return;
        var today = SiteDateMath.ToSiteLocalDate(c.Now, c.SiteTimeZone);
        var margin = await content.IntSettingAsync(c.SiteId, LateMarginDaysSetting, c.Now, ct);
        if (margin is not { } days || today.DayNumber - on.DayNumber <= days)
        {
            fields["late_entry"] = "false";
            return;
        }

        var why = fields.GetValueOrDefault("late_reason")?.Trim();
        if (why is null || why.Length is < LateReasonMin or > ReasonMax)
            throw new CodedException(422, RefrigerantCodes.LateReasonRequired, "This record is entered late. Say why it is entered late.",
                new Dictionary<string, object?> { ["field"] = "late_reason" });
        fields["late_entry"] = "true";
    }

    private const string LateMarginDaysSetting = "refrigerant.test_late_margin_days";

    private async Task<string?> PrepareCreateCoreAsync(PackRecordHookContext c, Dictionary<string, string?> fields, CancellationToken ct)
    {
        switch (c.RecordTypeCode)
        {
            case V5.StartType:
            {
                var appliance = await ApplianceAsync(c, fields, ct);
                var ex = await ExceedanceAsync(fields.GetValueOrDefault("exceedance_record"), appliance, "exceedance_record", ct);
                var entryId = RefrigerantR5Support.Id(fields.GetValueOrDefault("follow_up_entry")) ?? throw new ValidationException("follow_up_entry", "Choose the follow-up verification test.");
                var entry = await db.Set<PackRecordEntry>().AsNoTracking().SingleOrDefaultAsync(e => e.Id == entryId && e.PackRecordId == ex && e.EntryKind == V4.KindFollowupTest, ct)
                            ?? throw new ValidationException("follow_up_entry", "Choose a follow-up verification test of this exceedance.");
                var performed = RefrigerantR5Support.Fields(entry.Fields).GetValueOrDefault("performed_on")
                                ?? RefrigerantR5Support.Ds(SiteDateMath.ToSiteLocalDate(entry.OccurredAt, c.SiteTimeZone));
                fields["follow_up_test_date"] = performed;
                fields["suggested_band"] = null;
                // Developer ruling (Ref48 relay): the write-once key at insert, keyed by the follow-up entry (M236 makes source_ref immutable after
                // the insert); a second start draft for the same held test is refused 409 at create (RS: the AC8 race is decided at create, not at signing)
                var startKey = $"inspection_start:{entryId:D}";
                await ExistsRefusedAsync(V5.StartType, startKey, ct, RefrigerantR5Codes.ScheduleActive);
                return startKey;
            }
            case V5.ReleaseType:
            {
                var appliance = await ApplianceAsync(c, fields, ct);
                var start = RefrigerantR5Support.Id(fields.GetValueOrDefault("schedule_start_record")) ?? throw new ValidationException("schedule_start_record", "Choose the schedule start record.");
                var row = await s.RecordAsync(start, ct);
                if (row is not { } r || r.Type != V5.StartType || r.Row.AssetId != appliance || r.Row.Status != V5.Final)
                    throw new ValidationException("schedule_start_record", "Choose a signed schedule start record of this appliance.");
                fields["evidence"] = null;
                fields["evidence_hash"] = null;
                return null;
            }
            case V5.InspectionType or V5.RetirementType:
                await ApplianceAsync(c, fields, ct);
                return null;
            case V5.AldAuditType or V5.AldCalibrationType:
            {
                var ald = c.AssetId ?? RefrigerantR5Support.Id(fields.GetValueOrDefault("asset")) ?? throw new ValidationException("assetId", "Choose the leak detection unit.");
                if (await s.ClassItemOfAsync(ald, ct) != V5.AldClassItem) throw new CodedException(422, RefrigerantR5Codes.NotAnAld, "Choose an automatic leak detection unit.");
                fields["asset"] = ald.ToString("D");
                return null;
            }
            case V5.AlertType:
                return await PrepareAlertAsync(c, fields, ct);
            case V5.PlanType:
            {
                var appliance = await ApplianceAsync(c, fields, ct);
                var ex = await ExceedanceAsync(fields.GetValueOrDefault("exceedance_record"), appliance, "exceedance_record", ct);
                if (string.IsNullOrEmpty(fields.GetValueOrDefault("required_date")) && await FirstTriggerAsync(ex, ct) is { } trigger) fields["required_date"] = trigger;
                fields["signature_mode"] = fields.GetValueOrDefault("signature_mode") ?? "in_product";
                fields["plan_date"] = null;
                return null;
            }
            case V5.ReliefType:
            {
                var appliance = await ApplianceAsync(c, fields, ct);
                var planId = RefrigerantR5Support.Id(fields.GetValueOrDefault("plan_record")) ?? throw new ValidationException("plan_record", "Choose the plan.");
                var plan = await s.RecordAsync(planId, ct);
                if (plan is not { } p || p.Type != V5.PlanType || p.Row.AssetId != appliance) throw new ValidationException("plan_record", "Choose a plan of this appliance.");
                fields["exceedance_record"] = RefrigerantR5Support.Fields(p.Row.Fields).GetValueOrDefault("exceedance_record");
                fields["signature_mode"] = fields.GetValueOrDefault("signature_mode") ?? "in_product";
                fields["epa_notice_info"] = V5.NoEpaNotice;
                fields["late_flag"] = "false";
                var key = $"relief:{planId:D}";
                await ExistsRefusedAsync(V5.ReliefType, key, ct);
                return key;
            }
            case V5.ScheduleExtType:
            {
                await ApplianceAsync(c, fields, ct);
                // RS (disclosed, REF-57-AC3): the request may name an exceedance of another appliance or site of the organization (the test world
                // drafts a Plant 2 request for a Plant 1 exceedance); the exceedance is read under RLS (organization) only
                var exId = RefrigerantR5Support.Id(fields.GetValueOrDefault("exceedance_record")) ?? throw new ValidationException("exceedance_record", "Choose the exceedance.");
                if (await s.RecordAsync(exId, ct) is not { Type: V4.ExceedanceType }) throw new ValidationException("exceedance_record", "Choose an exceedance record.");
                var number = int.TryParse(fields.GetValueOrDefault("request_number"), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0;
                if (number is not (1 or 2)) throw new CodedException(422, RefrigerantR5Codes.RequestNumberInvalid, "A schedule extension request is number 1 or number 2.",
                    new Dictionary<string, object?> { ["field"] = "request_number" });
                fields["signature_mode"] = fields.GetValueOrDefault("signature_mode") ?? "in_product";
                fields["epa_notice_info"] = V5.NoEpaNotice;
                fields["late_flag"] = "false";
                var key = $"request:{exId:D}:{number.ToString(CultureInfo.InvariantCulture)}";
                await ExistsRefusedAsync(V5.ScheduleExtType, key, ct);
                return key;
            }
            case V5.StatementType:
                fields["signature_mode"] = fields.GetValueOrDefault("signature_mode") ?? "in_product";
                return null;
            case V5.SubmissionType:
            {
                var source = RefrigerantR5Support.Id(fields.GetValueOrDefault("source_record")) ?? throw new ValidationException("source_record", "Choose the record the notice is about.");
                var row = await s.RecordAsync(source, ct) ?? throw new NotFoundException("Pack record");
                if (row.Row.SiteId != c.SiteId) throw new NotFoundException("Pack record");
                var signed = row.Row.LockedAt is not null || row.Row.ClosedAt is not null
                             || await db.Set<RecordSignature>().AsNoTracking().AnyAsync(x => x.PackRecordId == source, ct);
                if (!signed) throw new CodedException(422, RefrigerantR5Codes.SourceNotFinal, "Record the submission after the record is signed.");
                fields["recorded_by"] = c.ActorId.ToString("D");
                fields["within_request_clock"] = null;
                return null;
            }
            default:
                return null;
        }
    }

    public async Task CreatedAsync(PackRecordHookContext c, CancellationToken ct = default)
    {
        await CreatedCoreAsync(c, ct);
    }

    private async Task CreatedCoreAsync(PackRecordHookContext c, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(c);
        if (c.RecordId is not { } id) return;
        var row = await db.Set<PackRecord>().AsNoTracking().SingleAsync(r => r.Id == id, ct);
        var f = RefrigerantR5Support.Fields(row.Fields);
        var changes = new Dictionary<string, string?>(StringComparer.Ordinal);
        if (row.LateEntry) changes["late_entry"] = "true";
        switch (c.RecordTypeCode)
        {
            case V5.StartType:
            {
                var root = await content.ContentAsync(c.SiteId, ct);
                var set = f.GetValueOrDefault("rule_set") ?? string.Empty;
                decimal? charge = decimal.TryParse(f.GetValueOrDefault("full_charge_lb"), NumberStyles.Number, CultureInfo.InvariantCulture, out var d) ? d : null;
                changes["suggested_band"] = set.Length == 0 ? null : InspectionBandRules.Suggest(InspectionBandRules.Rows(root, set), f.GetValueOrDefault("category"), charge);
                break;
            }
            case V5.ReliefType when RefrigerantR5Support.Id(f.GetValueOrDefault("plan_record")) is { } planId:
            {
                var plan = await s.RecordAsync(planId, ct);
                if (plan is { } p && RefrigerantR5Support.Date(RefrigerantR5Support.Fields(p.Row.Fields).GetValueOrDefault("plan_date")) is { } planDate)
                {
                    var due = await StartAsync(V5.ClockReliefRequest, id, c, planDate, $"relief:{planId:D}", ct);
                    await LateAsync(c, f, due, changes, ct);
                }

                break;
            }
            case V5.ScheduleExtType when RefrigerantR5Support.Id(f.GetValueOrDefault("exceedance_record")) is { } exId:
            {
                var ex = await s.RecordAsync(exId, ct);
                var exDate = ex is { } e ? RefrigerantR5Support.Date(RefrigerantR5Support.Fields(e.Row.Fields).GetValueOrDefault("exceedance_date")) : null;
                if (exDate is not { } start) break;
                DateOnly? due;
                if (f.GetValueOrDefault("request_number") == "2")
                {
                    due = await StartAsync(V5.ClockSecondRequest, id, c, start, $"second_request:{exId:D}", ct);
                }
                else
                {
                    // spec 3.5 says R3's engine started ref84.schedule_extension_request from the exceedance; nothing on disk starts it (finding):
                    // the first request starts it once on the exceedance (subject the exceedance, keyed), never from the request date
                    var existing = (await s.ClocksOfAsync(exId, ct)).FirstOrDefault(k => k.Code == V5.ClockScheduleExtension);
                    due = existing?.Due ?? await StartOnAsync(V5.ClockScheduleExtension, exId, ex!.Value.Row.SiteId, c, start, $"schedule_extension:{exId:D}", ct);
                }

                await LateAsync(c, f, due, changes, ct);
                break;
            }
        }

        if (changes.Count > 0) await s.SetFieldsAsync(id, changes, ct);
    }

    // ------------------------------------------------------------------------------------------------ final signature

    public async Task<IReadOnlyDictionary<string, string?>?> PrepareFinalSignAsync(PackRecordHookContext c, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(c);
        var f = c.Fields;
        var today = SiteDateMath.ToSiteLocalDate(s.Now, c.SiteTimeZone); // the site day of the application clock (the scenario clock in tests); the signature instant itself is the database clock
        switch (c.RecordTypeCode)
        {
            case V5.StartType:
                return await SignStartAsync(c, ct);
            case V5.ReleaseType:
            {
                var reason = f.GetValueOrDefault("release_reason")?.Trim();
                if (reason is null || reason.Length is < ReleaseReasonMin or > ReasonMax)
                    throw new CodedException(422, RefrigerantR5Codes.ReasonLength, $"Give the reason in {ReleaseReasonMin} to {ReasonMax} characters.",
                        new Dictionary<string, object?> { ["field"] = "release_reason" });
                await UnresultedAdditionsAsync(c, today, ct);
                return null;
            }
            case V5.PlanType:
            {
                var changes = new Dictionary<string, string?>(StringComparer.Ordinal) { ["plan_date"] = RefrigerantR5Support.Ds(today) };
                if (f.GetValueOrDefault("signature_mode") == "attached_copy") changes["signature_note"] = V5.UploadedCopy;
                return changes;
            }
            case V5.ReliefType or V5.ScheduleExtType or V5.StatementType:
                return f.GetValueOrDefault("signature_mode") == "attached_copy" ? new Dictionary<string, string?> { ["signature_note"] = V5.UploadedCopy } : null;
            case V5.SubmissionType:
                return await SignSubmissionAsync(c, today, ct);
            case V5.RetirementType:
            {
                foreach (var field in new[] { "circuit_unusable_date", "performed_on" })
                    if (RefrigerantR5Support.Date(f.GetValueOrDefault(field)) is { } d && d > today) throw Future(field);
                var removals = await db.Set<PackRecordEntry>().AsNoTracking().CountAsync(e => e.PackRecordId == c.RecordId && e.EntryKind == V5.KindRemoval, ct);
                if (removals == 0 && string.IsNullOrWhiteSpace(f.GetValueOrDefault("no_removal_reason")))
                    throw new CodedException(422, RefrigerantR5Codes.NoRemovalReason, "Add the refrigerant removed, or say why none was removed.",
                        new Dictionary<string, object?> { ["field"] = "no_removal_reason" });
                return null;
            }
            default:
                return null;
        }
    }

    /// <summary>
    /// Spec 3.1 rows 1 to 4 (RR18): a person starts the schedule of the appliance. The asset row is held FOR UPDATE by the signing path, so two
    /// starts are decided one after the other: a schedule still active (signed start without a signed release) from the SAME exceedance or a
    /// test on or after this one refuses 409 schedule_already_active; a later exceedance's later pass restarts it (the set_flag effect ends the
    /// earlier instance). The band differing from the suggestion needs the reason. records.inspectionschedule.started is written after the lock (RefrigerantR5SignedEvents), never before a later check.
    /// </summary>
    private async Task<IReadOnlyDictionary<string, string?>?> SignStartAsync(PackRecordHookContext c, CancellationToken ct)
    {
        var f = c.Fields;
        var band = f.GetValueOrDefault("band");
        var suggested = f.GetValueOrDefault("suggested_band");
        if (suggested is { Length: > 0 } && band != suggested && string.IsNullOrWhiteSpace(f.GetValueOrDefault("band_override_reason")))
            throw new CodedException(422, PackCertifyRules.Code, "Say why the band differs from the suggested band.",
                new Dictionary<string, object?> { ["fields"] = new[] { "band_override_reason" } });
        var mine = RefrigerantR5Support.Date(f.GetValueOrDefault("follow_up_test_date"));
        var ex = f.GetValueOrDefault("exceedance_record");
        foreach (var other in await ActiveStartsAsync(c.AssetId, c.RecordId, ct))
        {
            var of = RefrigerantR5Support.Fields(other.Fields);
            var theirs = RefrigerantR5Support.Date(of.GetValueOrDefault("follow_up_test_date"));
            if (of.GetValueOrDefault("exceedance_record") == ex || theirs is null || mine is null || theirs >= mine)
                throw new CodedException(409, RefrigerantR5Codes.ScheduleActive, "An inspection schedule of this appliance is already active from this or a later follow-up test.",
                    new Dictionary<string, object?> { ["activeStartRecordId"] = other.Id });
        }

        return null;
    }

    /// <summary>
    /// REF-48-AC4 (Developer relay; RS, fail closed on a legal release): once the window is complete, an addition of the appliance inside it with no
    /// current official leak-rate result (the post derived unknown and stored no run, for example a blank full charge), or with an unknown or
    /// needs-review result, refuses the release 422 release_results_unknown naming the additions. The window and band come from the start record
    /// and the content; an incomplete window is left to the precondition (release_window_not_met first).
    /// </summary>
    private async Task UnresultedAdditionsAsync(PackRecordHookContext c, DateOnly today, CancellationToken ct)
    {
        if (c.AssetId is not { } appliance || RefrigerantR5Support.Id(c.Fields.GetValueOrDefault("schedule_start_record")) is not { } startId
            || await s.RecordAsync(startId, ct) is not { } st) return;
        var sf = RefrigerantR5Support.Fields(st.Row.Fields);
        var (n, m) = InspectionScheduleReads.WindowOf(await content.ContentAsync(c.SiteId, ct), sf.GetValueOrDefault("band"));
        if (RefrigerantR5Support.Date(sf.GetValueOrDefault("follow_up_test_date")) is not { } start || n is not { } periods || m is not { } months) return;
        var end = ReleaseWindowMath.End(start, periods, months);
        if (today < end) return;
        var adds = await db.Set<RefrigerantTransaction>().AsNoTracking()
            .Where(t => t.ApplianceAssetId == appliance && t.Direction == RefrigerantValues.DirectionAdd && t.ReversesId == null && !db.Set<RefrigerantTransaction>().Any(x => x.ReversesId == t.Id))
            .Select(t => new { t.Id, t.ServiceDate, t.OccurredAt, t.SiteTimeZone }).ToListAsync(ct);
        var inside = adds.Where(t => (t.ServiceDate ?? SiteDateMath.ToSiteLocalDate(t.OccurredAt, t.SiteTimeZone)) is var d && d >= start && d < end).Select(t => t.Id.ToString("D")).ToHashSet();
        if (inside.Count == 0) return;
        var series = LeakRateObserver.SeriesKey(appliance);
        var runs = (await db.Set<CalcRun>().AsNoTracking()
                .Where(r => r.SeriesKey == series && LeakRateCalculations.Official.Contains(r.CalculationName) && !db.Set<CalcRun>().Any(x => x.SupersedesRunId == r.Id))
                .Select(r => new { r.Inputs, r.Results }).ToListAsync(ct))
            .Select(r => (Tx: RefrigerantR5Support.Fields(r.Inputs).GetValueOrDefault("transaction_id"), State: RefrigerantR5Support.Fields(r.Results).GetValueOrDefault("state")))
            .Where(r => r.Tx is not null).GroupBy(r => r.Tx!).ToDictionary(g => g.Key, g => g.Last().State);
        var unknown = inside.Where(tx => !runs.TryGetValue(tx, out var state) || state is null || ReleaseWindowMath.UnknownStates.Contains(state)).ToList();
        if (unknown.Count > 0)
            throw new CodedException(422, ReleaseWindowMath.ResultsUnknown, "An addition in the release window has no known leak-rate result; the schedule is not released.",
                new Dictionary<string, object?> { ["transactionIds"] = unknown });
    }

    /// <summary>The signed start records of the appliance with no signed release naming them (the active schedule, oldest first).</summary>
    public async Task<List<PackRecord>> ActiveStartsAsync(Guid? appliance, Guid? except, CancellationToken ct)
    {
        if (appliance is not { } a) return [];
        var starts = await TypedAsync(V5.StartType, a, ct);
        var releases = (await TypedAsync(V5.ReleaseType, a, ct)).Where(r => r.Status == V5.Final)
            .Select(r => RefrigerantR5Support.Fields(r.Fields).GetValueOrDefault("schedule_start_record")).ToHashSet(StringComparer.Ordinal);
        return [.. starts.Where(r => r.Id != except && r.Status == V5.Final && !releases.Contains(r.Id.ToString("D")))];
    }

    private Task<List<PackRecord>> TypedAsync(string type, Guid asset, CancellationToken ct) =>
        (from r in db.Set<PackRecord>().AsNoTracking()
         join t in db.Set<RecordType>().AsNoTracking() on r.RecordTypeId equals t.Id
         where t.Code == type && r.AssetId == asset
         orderby r.CreatedAt
         select r).ToListAsync(ct);

    /// <summary>Spec 3.7 (REF-56-AC3, AC4): submitted_on not in the future; within_request_clock against the request window of the source record.</summary>
    private async Task<IReadOnlyDictionary<string, string?>?> SignSubmissionAsync(PackRecordHookContext c, DateOnly today, CancellationToken ct)
    {
        var f = c.Fields;
        var on = RefrigerantR5Support.Date(f.GetValueOrDefault("submitted_on"));
        if (on is { } d && d > today) throw Future("submitted_on");
        string within = "unknown";
        if (on is { } sub && RefrigerantR5Support.Id(f.GetValueOrDefault("source_record")) is { } source && await s.RecordAsync(source, ct) is { } src)
        {
            var sf = RefrigerantR5Support.Fields(src.Row.Fields);
            var subjects = new List<Guid> { source };
            if (RefrigerantR5Support.Id(sf.GetValueOrDefault("exceedance") ?? sf.GetValueOrDefault("exceedance_record")) is { } ex) subjects.Add(ex);
            var window = new List<SubjectClock>();
            foreach (var subject in subjects) window.AddRange(await s.ClocksOfAsync(subject, ct));
            var due = window.Where(k => k.Due is not null && (k.Code.EndsWith("_request", StringComparison.Ordinal) || k.Code.EndsWith(V5.ChronicReportClock, StringComparison.Ordinal)))
                .Select(k => k.Due).FirstOrDefault();
            if (due is { } dd) within = sub <= dd ? "true" : "false";
        }

        return new Dictionary<string, string?> { ["within_request_clock"] = within };
    }

    // ------------------------------------------------------------------------------------------------ helpers

    private async Task<string?> PrepareAlertAsync(PackRecordHookContext c, Dictionary<string, string?> fields, CancellationToken ct)
    {
        var ald = c.AssetId ?? throw new ValidationException("assetId", "Choose the leak detection unit that raised the alert.");
        if (await s.ClassItemOfAsync(ald, ct) != V5.AldClassItem) throw new CodedException(422, RefrigerantR5Codes.NotAnAld, "Choose an automatic leak detection unit.");
        var appliance = RefrigerantR5Support.Id(fields.GetValueOrDefault("appliance")) ?? throw new ValidationException("appliance", "Choose the appliance of the alert.");
        if (!DateTimeOffset.TryParse(fields.GetValueOrDefault("alert_at"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at))
            throw new ValidationException("alert_at", "Give the time of the alert.");
        var on = SiteDateMath.ToSiteLocalDate(at.ToUniversalTime(), c.SiteTimeZone);
        if (!await s.CoupledOnAsync(ald, appliance, on, ct))
            throw new CodedException(422, RefrigerantR5Codes.AldNotCoupled, $"The appliance is not covered by this leak detection unit on {RefrigerantR5Support.Ds(on)}.",
                new Dictionary<string, object?> { ["field"] = "appliance" });
        fields["source"] = c.ActorKind == ActorKind.User ? ManualSource : ApiSource;
        return null;
    }

    private async Task<Guid> ApplianceAsync(PackRecordHookContext c, Dictionary<string, string?> fields, CancellationToken ct)
    {
        var appliance = c.AssetId ?? RefrigerantR5Support.Id(fields.GetValueOrDefault("appliance")) ?? throw new ValidationException("assetId", "Choose the appliance.");
        if (await s.ClassItemOfAsync(appliance, ct) != access.Pack.ApplianceClassItemCode)
            throw new CodedException(422, RefrigerantCodes.NotAnAppliance, "Choose a refrigerant appliance.", new Dictionary<string, object?> { ["field"] = "assetId" });
        fields["appliance"] = appliance.ToString("D");
        return appliance;
    }

    private async Task<Guid> ExceedanceAsync(string? raw, Guid appliance, string field, CancellationToken ct)
    {
        var id = RefrigerantR5Support.Id(raw) ?? throw new ValidationException(field, "Choose the exceedance record.");
        var row = await s.RecordAsync(id, ct);
        if (row is not { } r || r.Type != V4.ExceedanceType || r.Row.AssetId != appliance) throw new ValidationException(field, "Choose an exceedance record of this appliance.");
        return id;
    }

    /// <summary>The earliest plan trigger date recorded on the exceedance, or null.</summary>
    private async Task<string?> FirstTriggerAsync(Guid exceedance, CancellationToken ct) =>
        (await db.Set<PackRecordEntry>().AsNoTracking().Where(e => e.PackRecordId == exceedance && e.EntryKind == V5.KindPlanTrigger).Select(e => e.Fields).ToListAsync(ct))
        .Select(x => RefrigerantR5Support.Date(RefrigerantR5Support.Fields(x).GetValueOrDefault("trigger_date"))).Where(d => d is not null).Min() is { } min
            ? RefrigerantR5Support.Ds(min)
            : null;

    /// <summary>P4: one request per key under an advisory lock; a second is 409 request_exists (the 23505 path never reached).</summary>
    private async Task ExistsRefusedAsync(string type, string key, CancellationToken ct, string code = RefrigerantR5Codes.RequestExists)
    {
        await s.LockAsync(key, ct);
        var taken = await (from r in db.Set<PackRecord>().AsNoTracking()
                           join t in db.Set<RecordType>().AsNoTracking() on r.RecordTypeId equals t.Id
                           where t.Code == type && r.SourceRef == key
                           select r.Id).AnyAsync(ct);
        if (taken) throw new CodedException(409, code, "This record is already recorded for this source.", new Dictionary<string, object?> { ["sourceRef"] = key });
    }

    private Task<DateOnly?> StartAsync(string template, Guid subject, PackRecordHookContext c, DateOnly start, string key, CancellationToken ct) =>
        StartOnAsync(template, subject, c.SiteId, c, start, key, ct);

    /// <summary>A review-task clock of R3's template on <paramref name="subject"/> from the site-local <paramref name="start"/> (once by the key); its due.</summary>
    private async Task<DateOnly?> StartOnAsync(string template, Guid subject, Guid site, PackRecordHookContext c, DateOnly start, string key, CancellationToken ct)
    {
        var zone = await s.ZoneAsync(site, ct);
        var at = new DateTimeOffset(start.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        var id = await starter.StartAsync(new ReviewClockStart(template, RecordEntity, subject, site, at, start, zone, key), ct);
        return id is { } k ? await db.Set<WorkOrderClock>().AsNoTracking().Where(x => x.Id == k).Select(x => x.DueLocalDate).SingleOrDefaultAsync(ct) : null;
    }

    /// <summary>Spec 3.5: a request drafted after its window's due is accepted with late_flag and a late reason (never blocked).</summary>
    private async Task LateAsync(PackRecordHookContext c, Dictionary<string, string?> f, DateOnly? due, Dictionary<string, string?> changes, CancellationToken ct)
    {
        if (due is not { } d) return;
        changes["request_clock_due"] = RefrigerantR5Support.Ds(d);
        if (await s.TodayAsync(c.SiteId, ct) <= d) return;
        var why = f.GetValueOrDefault("late_reason")?.Trim();
        if (why is null || why.Length is < LateReasonMin or > ReasonMax)
            throw new CodedException(422, RefrigerantR5Codes.LateReasonRequired, $"This request is recorded after its window ended on {RefrigerantR5Support.Ds(d)}. Say why in late_reason.",
                new Dictionary<string, object?> { ["field"] = "late_reason" });
        changes["late_flag"] = "true";
    }

    private static CodedException Future(string field) =>
        new(422, RefrigerantCodes.OccurrenceFuture, "The date is later than today. Give the date it happened.", new Dictionary<string, object?> { ["field"] = field });
}

/// <summary>
/// Run 14 R5 (spec 7; Developer relay: a hook's audit row is written only after every check passed): the round's events of a FINAL signature,
/// written by the signing path's lifecycle hook after the record locked (same transaction, after the preconditions and the lock), so a refusal
/// written in its own unit is never held behind them: records.inspectionschedule.started, records.inspectionschedule.released (with the frozen
/// evidence hash) and records.epasubmission.recorded.
/// </summary>
public sealed class RefrigerantR5SignedEvents(AppDbContext db, IAuditWriter audit, RefrigerantR5Support s, IClock clock) : IPackRecordLifecycle
{
    public Task ClosedAsync(Guid packRecordId, CancellationToken ct = default) => Task.CompletedTask;

    public Task FieldAmendedAsync(Guid packRecordId, string fieldCode, CancellationToken ct = default) => Task.CompletedTask;

    public async Task SlotSignedAsync(Guid packRecordId, int slotNo, Guid signatureId, bool afterLock, CancellationToken ct = default)
    {
        if (afterLock || await s.RecordAsync(packRecordId, ct) is not { } r || r.Row.LockedAt is null) return;
        var f = RefrigerantR5Support.Fields(r.Row.Fields);
        switch (r.Type)
        {
            case V5.StartType:
                await audit.WriteAsync(new AuditEntry(RefrigerantR5Events.ScheduleStarted, PackRecordEntityTypes.Record, packRecordId, null,
                    new
                    {
                        appliance_id = r.Row.AssetId, band = f.GetValueOrDefault("band"), suggested_band = f.GetValueOrDefault("suggested_band"),
                        follow_up_test_date = f.GetValueOrDefault("follow_up_test_date"), activated_on = f.GetValueOrDefault("follow_up_test_date"),
                        late = f.GetValueOrDefault("late_entry") == "true", exceedance_record = f.GetValueOrDefault("exceedance_record"), signature_id = signatureId,
                    }, null, SiteId: r.Row.SiteId), ct);
                break;
            case V5.ReleaseType:
            {
                var zone = await s.ZoneAsync(r.Row.SiteId, ct);
                await audit.WriteAsync(new AuditEntry(RefrigerantR5Events.ScheduleReleased, PackRecordEntityTypes.Record, packRecordId, null,
                    new
                    {
                        appliance_id = r.Row.AssetId, schedule_start_record = f.GetValueOrDefault("schedule_start_record"), evidence_hash = f.GetValueOrDefault("evidence_hash"),
                        released_on = RefrigerantR5Support.Ds(SiteDateMath.ToSiteLocalDate(clock.UtcNow, zone)), reason = f.GetValueOrDefault("release_reason"), signature_id = signatureId,
                    }, null, SiteId: r.Row.SiteId), ct);
                break;
            }
            case V5.SubmissionType:
                await audit.WriteAsync(new AuditEntry(RefrigerantR5Events.SubmissionRecorded, PackRecordEntityTypes.Record, packRecordId, null,
                    new
                    {
                        notice_kind = f.GetValueOrDefault("notice_kind"), source_record = f.GetValueOrDefault("source_record"), submitted_on = f.GetValueOrDefault("submitted_on"),
                        channel = f.GetValueOrDefault("channel"), within_request_clock = f.GetValueOrDefault("within_request_clock"), filed_by_product = false, signature_id = signatureId,
                    }, null, SiteId: r.Row.SiteId), ct);
                break;
        }

        _ = db;
    }
}
