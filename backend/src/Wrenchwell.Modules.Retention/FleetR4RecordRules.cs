using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Assets.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Retention;

/// <summary>
/// Run 13 R4 (FLT-48, FLT-49; Functional Spec Fleet R4 sections 3, 4; Addendum FL21; build contract items 2, 3, 7): the rules of the R4 layout
/// keys, generic over layout data (no pack, record type or field code is named here):
/// <list type="bullet">
/// <item>one_of_required [{fields, message}]: at create at least one of the fields is answered (422 required_fields_missing naming them).</item>
/// <item>sets_out_of_service {source, reason_list_value, reason_text, asset_field, requires {area, verb}}: the creator needs the verb at the
/// site (403 otherwise, nothing written) and the create puts the vehicle out of service in the same transaction (IOfficialOrderOutOfService).</item>
/// <item>entry kind completion {status, note_field, note_min, note_max, work_order_link}: an entry moves to the status only when its repair work
/// order is completed (409 repair_work_order_not_completed) or, without one, with a completion note (the status reason); records.oosorder.repair_completed.</item>
/// <item>entry kind flag_open_entries {field, entry_kind}: the entry records whether entries of that kind were still open (a boolean field),
/// and records.oosorder.sticker_recorded is written.</item>
/// <item>entry_clearance [{entry_kind, closed_statuses, label_field}]: the final signature needs every such entry closed (409
/// status_clearance_required listing the open ones).</item>
/// <item>required_for_status on a field: a status change into one of the statuses needs the field (422 required_fields_missing).</item>
/// <item>record_review_tasks [{template, complete_on_status | complete_on_sign, late_event}]: the review tasks (with their clocks) the record's
/// create opens from the record's occurred-at; they complete on that status or at the final signature.</item>
/// </list>
/// </summary>
public sealed class FleetR4RecordRules(PackRecordAccess access, IServiceProvider services, AppDbContext db, IAuditWriter audit) : IPackRecordTypeRules
{
    public async Task PrepareAsync(PackRecordRuleContext context, Dictionary<string, string?> fields, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(fields);
        if (context.Existing is not null) return; // create only
        var layout = PackLayout.Of(context.Type, 1)?.Json; // the create's layout version is not in the context: the first layout carries these keys
        if (layout is null) return;
        foreach (var rule in (layout["one_of_required"] as JsonArray ?? []).OfType<JsonObject>())
        {
            var codes = (rule["fields"] as JsonArray ?? []).Select(f => (string?)f).OfType<string>().ToList();
            if (codes.Count > 0 && codes.All(c => string.IsNullOrWhiteSpace(fields.GetValueOrDefault(c))))
                throw new CodedException(422, PackRecordR12Codes.RequiredFieldsMissing, (string?)rule["message"] ?? PackCertifyRules.Message(codes),
                    new Dictionary<string, object?> { ["fields"] = codes });
        }

        if (layout["sets_out_of_service"] is not JsonObject oos) return;
        // Run 13 fix round 2 (A2, RS): the vehicle the order names (asset_field) is of the record's site (the PackRecordService assetId wording,
        // 422), so the verb below is checked at the vehicle's site
        await EnsureVehicleOfSiteAsync(oos, fields, context.SiteId, ct);
        if (oos["requires"] is JsonObject requires && (string?)requires["area"] is { } area && (string?)requires["verb"] is { } verb
            && !await access.HasInAreaAsync(area, verb, context.SiteId, ct))
            throw new ForbiddenException("Recording this order puts the vehicle out of service; you need the permission to change the vehicle's status at this site.");
    }

    /// <summary>
    /// Run 13 fix round 2 (A2, RS): a vehicle named in the layout's asset_field must be an asset of <paramref name="siteId"/> (an asset of another
    /// site, or one the scope cannot see, is refused alike with 422 naming the field: "Choose an asset of this site.").
    /// </summary>
    private async Task EnsureVehicleOfSiteAsync(JsonObject oos, IReadOnlyDictionary<string, string?> fields, Guid siteId, CancellationToken ct)
    {
        if ((string?)oos["asset_field"] is not { } af || !Guid.TryParse(fields.GetValueOrDefault(af), out var vehicle)) return;
        if (await R5Reads.SiteOfAssetAsync(db, vehicle, ct) != siteId) throw new ValidationException(af, "Choose an asset of this site.");
    }

    public async Task CreatedAsync(PackRecord row, RecordType type, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (PackLayout.Of(type, row.LayoutVersion)?.Json["sets_out_of_service"] is not JsonObject oos) return;
        var fields = PackRecordFields.Read(row.Fields);
        // Run 13 Gate 4 (CS13-13; Tier 1 candidate): the order acts on its asset_id only, the value the clearance gates, the disposal guard and the
        // board read (the create made the named vehicle the asset); a named vehicle that differs is refused
        if (row.AssetId is not { } assetId) throw new ValidationException((string?)oos["asset_field"] ?? "vehicle", "Choose the vehicle the order is for.");
        if ((string?)oos["asset_field"] is { } af && Guid.TryParse(fields.GetValueOrDefault(af), out var named) && named != assetId)
            throw new ValidationException(af, "The vehicle must be the record's asset.");
        // Run 13 fix round 2 (A2, RS): re-checked before the status is written: the vehicle is of the record's site and the creator holds the verb there
        if (await R5Reads.SiteOfAssetAsync(db, assetId, ct) != row.SiteId) throw new ValidationException((string?)oos["asset_field"] ?? "vehicle", "Choose an asset of this site.");
        if (oos["requires"] is JsonObject requires && (string?)requires["area"] is { } area && (string?)requires["verb"] is { } verb
            && !await access.HasInAreaAsync(area, verb, row.SiteId, ct))
            throw new ForbiddenException("Recording this order puts the vehicle out of service; you need the permission to change the vehicle's status at this site.");
        var port = (IOfficialOrderOutOfService?)services.GetService(typeof(IOfficialOrderOutOfService)) ?? throw new InvalidOperationException("IOfficialOrderOutOfService is not registered.");
        await port.SetAsync(assetId, row.Id, (string?)oos["reason_text"] ?? "order", (string?)oos["reason_list_value"], ct);
    }

    /// <summary>
    /// Run 13 Gate 4 (CS13-11; Tier 1 candidate): an open order whose vehicle is corrected by addendum (FLT-58) acts on the effective vehicle: it
    /// is put out of service by the order (the same port and verb as the create; a vehicle already out of service keeps its episode). The open-order
    /// checks follow the effective vehicle (OpenOrderRecords), so the vehicle first named is no longer held by this order.
    /// </summary>
    public async Task FieldAmendedAsync(PackRecord row, RecordType type, string fieldCode, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (row.ClosedAt is not null) return;
        if (PackLayout.Of(type, row.LayoutVersion)?.Json["sets_out_of_service"] is not JsonObject oos || (string?)oos["asset_field"] != fieldCode) return;
        if (await PackRecordVehicles.EffectiveAsync(db, row.Id, row.AssetId, ct) is not { } vehicle) return;
        var site = await R5Reads.SiteOfAssetAsync(db, vehicle, ct) ?? throw new NotFoundException("Vehicle");
        if (oos["requires"] is JsonObject requires && (string?)requires["area"] is { } area && (string?)requires["verb"] is { } verb
            && !await access.HasInAreaAsync(area, verb, site, ct))
            throw new ForbiddenException("Correcting this order puts the vehicle out of service; you need the permission to change the vehicle's status at its site.");
        var port = (IOfficialOrderOutOfService?)services.GetService(typeof(IOfficialOrderOutOfService)) ?? throw new InvalidOperationException("IOfficialOrderOutOfService is not registered.");
        await port.SetAsync(vehicle, row.Id, (string?)oos["reason_text"] ?? "order", (string?)oos["reason_list_value"], ct);

        // Run 13 Gate 4 code review round 1 (CR1-2; Tier 1 candidate; ruling F1295): the vehicle the order named before this correction is NOT
        // returned to service automatically (a status change needs a person), and its WOM-47 sign-off is not loosened: it fails safe, out of
        // service. When no other open order of this type holds it, the move is audited on the order (records.oosorder.vehicle_moved, both
        // vehicles and the first one's status) so a person is pointed at it. Audit only: no Fleet notification type fits (a new one would be
        // pack content 1.0.8).
        if (await PreviousVehicleAsync(row, ct) is not { } from || from == vehicle) return;
        if ((await new OpenOrderRecords(db).OpenAsync(from, [type.Code], ct)).Count > 0) return;
        var fromStatus = await db.Set<Asset>().AsNoTracking().Where(a => a.Id == from).Select(a => a.Status).SingleOrDefaultAsync(ct);
        // Code review round 2 (CR2-6): no constant field (the row is only written when no other open order holds the first vehicle); audit only,
        // no notice (decided in round 1)
        await audit.WriteAsync(new AuditEntry(RecordsFleetR4Events.VehicleMoved, PackRecordEntityTypes.Record, row.Id, null,
            new { pack_record_id = row.Id, record_type = type.Code, from_asset_id = from, to_asset_id = vehicle, from_status = fromStatus },
            null, SiteId: row.SiteId), ct);
    }

    /// <summary>CR1-2: the effective vehicle before the latest vehicle correction (the same rule as PackRecordVehicles, without the newest addendum).</summary>
    private async Task<Guid?> PreviousVehicleAsync(PackRecord row, CancellationToken ct)
    {
        var changes = await db.Set<PackRecordAddendum>().AsNoTracking()
            .Where(a => a.PackRecordId == row.Id && a.Kind == PackRecordVehicles.FieldChange && a.FieldCode == PackRecordVehicles.Field)
            .OrderBy(a => a.Seq).Select(a => new { a.Kind, a.FieldCode, a.NewValue, a.CreatedAt }).ToListAsync(ct);
        if (changes.Count == 0) return null;
        return PackRecordVehicles.Pick(row.AssetId, changes.Take(changes.Count - 1).Select(a => (a.Kind, (string?)a.FieldCode, a.NewValue, a.CreatedAt)));
    }
}

/// <summary>Run 13 R4 (FLT-48): the open order records of an asset and their open required entries (the entry_clearance kinds of each layout).</summary>
public sealed class OpenOrderRecords(AppDbContext db) : IOpenOrderRecords
{
    public async Task<IReadOnlyList<OpenOrderRecord>> OpenAsync(Guid assetId, IReadOnlyList<string> recordTypeCodes, CancellationToken ct = default)
    {
        // Run 13 Gate 4 (CS13-11; Tier 1 candidate): an order counts on its effective vehicle (FLT-58: the latest vehicle correction, else asset_id,
        // the PackRecordVehicles rule), so an order corrected from V1 to V2 blocks V2 and no longer V1
        var corrected = await PackRecordVehicles.CorrectedToAsync(db, assetId, ct);
        var rows = await (from r in db.Set<PackRecord>().AsNoTracking()
                          join t in db.Set<RecordType>().AsNoTracking() on r.RecordTypeId equals t.Id
                          where (r.AssetId == assetId || corrected.Contains(r.Id)) && r.ClosedAt == null && recordTypeCodes.Contains(t.Code)
                          select new { R = r, T = t }).ToListAsync(ct);
        var effective = await PackRecordVehicles.EffectiveAsync(db, [.. rows.Select(x => (x.R.Id, x.R.AssetId))], ct);
        var result = new List<OpenOrderRecord>();
        foreach (var x in rows.Where(x => effective.GetValueOrDefault(x.R.Id) == assetId))
        {
            var open = await FleetR4LayoutRules.OpenClearanceEntriesAsync(db, x.T, x.R, ct);
            result.Add(new OpenOrderRecord(x.R.Id, x.R.Title, open));
        }

        return result;
    }
}

/// <summary>Run 13 R4: the layout-key checks the record services call (entries, status changes, final signatures, review tasks).</summary>
public static class FleetR4LayoutRules
{
    /// <summary>Run 13 Gate 4 (CS13-13): the field a layout's sets_out_of_service names as the vehicle (asset_field), or null.</summary>
    internal static string? OrderAssetField(PackLayout? layout) => (string?)(layout?.Json["sets_out_of_service"] as JsonObject)?["asset_field"];
    public const string CompletionKey = "completion";
    public const string FlagOpenEntriesKey = "flag_open_entries";
    public const string EntryClearanceKey = "entry_clearance";
    public const string RequiredForStatusKey = "required_for_status";
    public const string ReviewTasksKey = "record_review_tasks";

    /// <summary>The link role of a repair entry's work order (the entry's sequence; a role is a lower-case code).</summary>
    public static string EntryRole(int seq) => "entry_" + seq.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>The labels of the entries of the entry_clearance kinds still open (layout order, then sequence).</summary>
    public static async Task<IReadOnlyList<string>> OpenClearanceEntriesAsync(AppDbContext db, RecordType type, PackRecord row, CancellationToken ct)
    {
        var rules = (PackLayout.Of(type, row.LayoutVersion)?.Json[EntryClearanceKey] as JsonArray ?? []).OfType<JsonObject>().ToList();
        if (rules.Count == 0) return [];
        var entries = await db.Set<PackRecordEntry>().AsNoTracking().Where(e => e.PackRecordId == row.Id).OrderBy(e => e.Seq).ToListAsync(ct);
        var open = new List<string>();
        foreach (var rule in rules)
        {
            var kind = (string?)rule["entry_kind"];
            var closed = (rule["closed_statuses"] as JsonArray ?? []).Select(s => (string?)s).OfType<string>().ToHashSet(StringComparer.Ordinal);
            var label = (string?)rule["label_field"];
            foreach (var e in entries.Where(e => e.EntryKind == kind && !closed.Contains(e.Status)))
                open.Add(label is not null && PackRecordFields.Read(e.Fields).GetValueOrDefault(label) is { Length: > 0 } text ? text : $"{kind} {e.Seq}");
        }

        return open;
    }

    /// <summary>F21 (FLT-48-AC3, FLT-49-AC3): the final signature needs every entry_clearance entry closed (409 status_clearance_required listing them).</summary>
    public static async Task EnsureEntriesClearedAsync(AppDbContext db, RecordType type, PackRecord row, CancellationToken ct)
    {
        var open = await OpenClearanceEntriesAsync(db, type, row, ct);
        if (open.Count == 0) return;
        throw new CodedException(409, RecordSigningCodes.ClearanceRequired, "These items are still open: " + string.Join("; ", open) + ".",
            new Dictionary<string, object?> { ["openItems"] = open });
    }

    /// <summary>FLT-49-AC2: a status change into a status a field is required_for_status needs that field (422 required_fields_missing).</summary>
    public static void EnsureFieldsForStatus(JsonObject? layout, IReadOnlyDictionary<string, string?> values, string toStatus)
    {
        var missing = (layout?["fields"] as JsonArray ?? []).OfType<JsonObject>()
            .Where(f => (f[RequiredForStatusKey] as JsonArray ?? []).Any(s => (string?)s == toStatus) && (string?)f["code"] is { } c && string.IsNullOrWhiteSpace(values.GetValueOrDefault(c)))
            .Select(f => (string)f["code"]!).ToList();
        if (missing.Count > 0)
            throw new CodedException(422, PackRecordR12Codes.RequiredFieldsMissing, PackCertifyRules.Message(missing), new Dictionary<string, object?> { ["fields"] = missing });
    }

    /// <summary>FLT-49-AC2, AC3: completes the record's open review tasks of the templates the layout ties to this status (or to the final signature).</summary>
    public static async Task CompleteReviewTasksAsync(AppDbContext db, IServiceProvider services, RecordType type, PackRecord row, string? toStatus, bool signed, DateTimeOffset at,
        CancellationToken ct)
    {
        var codes = (PackLayout.Of(type, row.LayoutVersion)?.Json[ReviewTasksKey] as JsonArray ?? []).OfType<JsonObject>()
            .Where(r => (toStatus is not null && (string?)r["complete_on_status"] == toStatus) || (signed && (bool?)r["complete_on_sign"] == true))
            .Select(r => (string?)r["template"]).OfType<string>().ToList();
        if (codes.Count == 0) return;
        var tasks = await (from t in db.Set<ReviewTask>().AsNoTracking()
                           join tt in db.Set<ReviewTaskTemplate>().AsNoTracking() on t.TemplateId equals tt.Id
                           where t.SubjectKind == PackRecordEntityTypes.Record && t.SubjectId == row.Id && t.State == "open" && codes.Contains(tt.Code)
                           select t.Id).ToListAsync(ct);
        if (tasks.Count == 0) return;
        var engine = (IReviewTaskEngine?)services.GetService(typeof(IReviewTaskEngine)) ?? throw new InvalidOperationException("IReviewTaskEngine is not registered.");
        foreach (var id in tasks) await engine.CompleteFromRecordAsync(id, signed ? "Completed by the record's signature" : $"Completed by the record status {toStatus}", at, ct);
    }

    /// <summary>The boolean value of a flag field written into an entry's stored fields (the JSON keeps a boolean, never the text "true").</summary>
    public static string WithBoolean(string fieldsJson, string field, bool value)
    {
        var o = JsonNode.Parse(fieldsJson) as JsonObject ?? [];
        o[field] = value;
        return o.ToJsonString();
    }
}

/// <summary>
/// Run 13 R4 (FLT-49-AC1; F1283: the Run 12 R3 clock-subject design kept): the review tasks a record's layout names (record_review_tasks) are
/// opened on the record itself (subject pack_record) when it is created, their clocks starting at the record's occurred-at (the layout
/// occurrence field, F1215), not at the entry time; a clock already past its due starts breached and records.roadside.clock_started_late is
/// written on the record. A template some layout of its pack names is decided here for every created record (no task for a record whose
/// layout does not name it); any other template is left to the other hooks.
/// </summary>
public sealed class FleetR4ReviewSubjects(AppDbContext db) : IReviewEventSubjects
{
    private const string CreatedAction = "records.packrecord.created";

    public async Task<IReadOnlyList<ReviewEventSubject>?> SubjectsAsync(ReviewEventTemplate template, ReviewEventRow row, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(template);
        ArgumentNullException.ThrowIfNull(row);
        if (row.Action != CreatedAction || template.PackCode is null) return null;
        var layouts = await db.Set<RecordType>().AsNoTracking().Where(t => t.PackCode == template.PackCode && t.Layouts != null).Select(t => t.Layouts!).ToListAsync(ct);
        if (!layouts.Any(l => l.Contains(FleetR4LayoutRules.ReviewTasksKey, StringComparison.Ordinal) && l.Contains($"\"{template.Code}\"", StringComparison.Ordinal))) return null;
        var rec = await db.Set<PackRecord>().AsNoTracking().SingleOrDefaultAsync(r => r.Id == row.EntityId, ct);
        if (rec is null) return [];
        var type = await db.Set<RecordType>().AsNoTracking().SingleAsync(t => t.Id == rec.RecordTypeId, ct);
        var item = (PackLayout.Of(type, rec.LayoutVersion)?.Json[FleetR4LayoutRules.ReviewTasksKey] as JsonArray ?? []).OfType<JsonObject>()
            .FirstOrDefault(r => (string?)r["template"] == template.Code);
        if (item is null) return [];
        var late = (bool?)item["late_event"] == true;
        return [new ReviewEventSubject(PackRecordEntityTypes.Record, rec.Id, rec.SiteId, rec.OccurredAt ?? row.OccurredAt, CreatedAction, rec.Id,
            late ? RecordsFleetR4Events.ClockStartedLate : null, late ? new Dictionary<string, object?> { ["when_started_late"] = true } : null)];
    }
}
