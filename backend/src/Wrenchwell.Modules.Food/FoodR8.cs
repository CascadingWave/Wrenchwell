using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Config.Contracts;
using Wrenchwell.Modules.Food.Contracts;
using Wrenchwell.Modules.Imports.Contracts;
using Wrenchwell.Modules.Inventory.Contracts;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Food;

/// <summary>
/// Run 15 R8 (FDA-56, PD10; spec Pack D R8 3.8, T2): the protected Food writes, one row each: the route, the guard used and the refusal code. The
/// matrix test iterates it; a protected write added without a row fails the structural scan. Rows marked as built name the guard of the round
/// that built the write (R5 to R7); the calibration rows are R8's (FoodCalibrationGuard, only where Food is on at the instrument's site, RC6).
/// </summary>
public static class FoodProtectedWrites
{
    public sealed record Row(string Write, string Route, string Guard, string RefusalCode);

    public const string Regulated = RegulatedActorGuard.Code; // regulated_action_person_only
    public const string Attribute = ProtectedAttributeGuard.Code; // protected_attribute_person_only

    public static readonly Row[] All =
    [
        new("set or clear the measuring-instrument flag", "PUT /api/v1/assets/{id}/measuring-instrument", "FoodCalibrationGuard (ProtectedAttributeGuard)", "protected_attribute_person_only"),
        new("set or clear a food-contact classification flag", "POST /api/v1/assets/{id}/flags, POST /api/v1/assets/{id}/flags/{code}/clear", "ProtectedAttributeGuard (R5)", "protected_attribute_person_only"),
        new("set or clear the preventive-control flag", "POST /api/v1/assets/{id}/flags", "ProtectedAttributeGuard (R7)", "protected_attribute_person_only"),
        new("change food_grade of a part", "POST /api/v1/parts/{id}/food-grade", "ProtectedAttributeGuard (R5, F1617)", "protected_attribute_person_only"),
        new("create a calibration record", "POST /api/v1/inventory/calibration", "FoodCalibrationGuard (RegulatedActorGuard)", "regulated_action_person_only"),
        new("edit a calibration draft (tolerance, next due)", "PUT /api/v1/inventory/calibration/{id}", "FoodCalibrationGuard (RegulatedActorGuard)", "regulated_action_person_only"),
        new("approve a calibration record", "POST /api/v1/inventory/calibration/{id}/approve", "RegulatedActorGuard (R6, F1690)", "regulated_action_person_only"),
        new("set the PM hard maximum (a proposal)", "PUT /api/v1/pm-schedules/{id}", "RegulatedActorGuard (as built)", "regulated_action_person_only"),
        new("change a retention setting or policy", "POST /api/v1/retention/proposals", "RegulatedActorGuard (as built)", "regulated_action_person_only"),
        new("set the classification or decision of a corrective action or correction", "PATCH /api/v1/pack-records/{id}", "RegulatedActorGuard (as built)", "regulated_action_person_only"),
        new("reclassify a correction or corrective action", "POST /api/v1/pack-records/{id}/reclassify", "RegulatedActorGuard (R7)", "regulated_action_person_only"),
        new("sign or close any Food pack record", "POST /api/v1/pack-records/{id}/signatures, POST /api/v1/pack-records/{id}/status", "RegulatedActorGuard (as built)", "regulated_action_person_only"),
        new("skip a release step", "POST /api/v1/work-orders/{id}/steps/{step}", "RegulatedActorGuard (R6)", "regulated_action_person_only"),
        new("sign a review record (fda_record_review slot)", "POST /api/v1/pack-records/{id}/signatures", "RegulatedActorGuard (R7)", "regulated_action_person_only"),
        new("set use_discontinued_on of an asset", "POST /api/v1/assets/{id}/attributes/use_discontinued_on", "ProtectedAttributeGuard (as built)", "protected_attribute_person_only"),
    ];
}

/// <summary>
/// Run 15 R8 (FDA-56, RC2, RC6, PD10, F1620; spec Pack D R8 4.8): the calibration writers are person only where Food is on at the instrument's
/// site. A non-person caller (an API key, a rule, a job, an AI hook) or a person through an import, sync, rule or AI source is refused 403
/// regulated_action_person_only (record, edit) or protected_attribute_person_only (the instrument flag) after ONE food.action.refused row in its
/// own unit (required: an unwritable row is a 500). Where Food is off the core keeps today's behaviour.
/// </summary>
public sealed class FoodCalibrationGuard(IActorContext actor, IPackSwitches switches, IRefusalAudit refusals) : ICalibrationWriteGuard
{
    public async Task EnsurePersonAsync(string action, Guid siteId, Guid targetId, bool attribute, CancellationToken ct = default)
    {
        var allowed = attribute ? ProtectedAttributeGuard.IsAllowed(actor.ActorKind, actor.Source) : RegulatedActorGuard.IsAllowed(actor.ActorKind, actor.Source);
        if (allowed || !await switches.IsActiveAsync(FoodPack.Code, siteId, ct)) return;
        var code = attribute ? ProtectedAttributeGuard.Code : RegulatedActorGuard.Code;
        await refusals.WriteRequiredOrFailAsync(new AuditEntry(FoodEvents.ActionRefused, attribute ? "asset" : "calibration_record", targetId, null,
            new { actor_kind = ActorKinds.ToDb(actor.ActorKind), source = actor.Source, action, target_id = targetId, code, reason = "human_only" }, null, siteId), ct);
        if (attribute) ProtectedAttributeGuard.EnsurePerson(actor.ActorKind, actor.Source);
        RegulatedActorGuard.Ensure(actor.ActorKind, actor.Source);
        throw new CodedException(403, code, "Only a person can make this change."); // unreachable: the guards above refuse every caller refused here
    }
}

/// <summary>Run 15 R8 (FDA-48, spec 3.3): the calibration CSV appends the facility columns where Food is on at the filtered site.</summary>
public sealed class FoodCalibrationIdentity(IPackSwitches switches) : ICalibrationExportIdentity
{
    public Task<bool> AppliesAsync(Guid siteId, CancellationToken ct = default) => switches.IsActiveAsync(FoodPack.Code, siteId, ct);
}

/// <summary>
/// Run 15 R8 (FDA-53, PD29; spec Pack D R8 3.4, 4.5): import template food_outside_records. Each row becomes ONE non-regulated pack record of the
/// Food pack at the row's site (Food on there): record_kind outside makes an fda_outside_record (a reference to a record kept elsewhere), imported
/// makes an fda_imported_record (flagged imported, unsigned). A row naming a regulated type (any column) or any other kind is a row error
/// regulated_type_not_importable (one food.import.row_refused row per committed batch with the count). Records are written only through the
/// keyed create (source_ref batch:&lt;batch&gt;:&lt;row&gt;, write-once); nothing is signed, closed or classified here. A re-import of a key
/// answers the record already made (unchanged).
/// </summary>
public sealed class FoodOutsideRecordsImport(AppDbContext db, IKeyedPackRecords records, IImportKeyMap keys, IPackSwitches switches, IAuditWriter audit, IActorContext actor,
    IAccessEvaluator access)
    : IImportTemplate, IImportBatchObserver, IImportRowLimit
{
    public const string Kind = "food_outside_records";
    public const string NotImportable = "regulated_type_not_importable";
    public const string OutsideType = "fda_outside_record";
    public const string ImportedType = "fda_imported_record";
    public const string MaxRowsSetting = "food.import_max_rows";
    private const string RowsKey = "payload_text";
    private const int TextMax = 1000;
    private const int RefMax = 300;
    private const int NameMax = 200;

    private int refusedThisRun;

    public string TargetKind => Kind;

    public int Version => 1;

    public int ImportOrder => 120;

    public IReadOnlyList<ImportColumn> Columns { get; } =
    [
        new("external_key", true, "Your key of the line (a re-import of the key changes nothing)", "LOG-2025-061"),
        new("site_code", true, "The site's short code (the Food pack must be on there)", "PLANT1"),
        new("record_kind", true, "outside (a record kept elsewhere) or imported (history carried over, unsigned)", "imported"),
        new("location", false, "Where the record is kept (outside records)", "Lab LIMS, shelf 3"),
        new("owner", false, "Who keeps it (outside records)", "QA Lab"),
        new("reference", false, "The record's own reference", "CCP-2027-0302"),
        new("source_system", false, "The system the history came from (imported records)", "Old CMMS"),
        new("original_record_date", false, "The date of the original record (YYYY-MM-DD)", "2025-06-10"),
        new("description", false, "What the record is", "Cooler log carried over"),
    ];

    public (string Area, string Action) Permission => (Areas.PackRecords, Actions.Create);

    public async Task<int> MaxRowsAsync(CancellationToken ct = default) =>
        (await PackSettingReads.ContentAsync(db, FoodPack.Code, null, ct) is { } content && PackSettingReads.Definition(content, MaxRowsSetting)?["default"] is System.Text.Json.Nodes.JsonValue v
         && v.TryGetValue<int>(out var n)) ? n : int.MaxValue;

    private static string? V(IReadOnlyDictionary<string, string?> values, string key) => values.TryGetValue(key, out var v) && !string.IsNullOrWhiteSpace(v) ? v.Trim() : null;

    public async Task<ImportRowOutcome> ApplyRowAsync(ImportRowContext context, IReadOnlyDictionary<string, string?> values, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(values);
        var key = V(values, "external_key");
        // a row naming a regulated type in any column, or a kind other than outside or imported, is never imported (PD29)
        var regulated = await db.Set<RecordType>().AsNoTracking().Where(t => t.PackCode == FoodPack.Code && t.Regulated).Select(t => t.Code).ToListAsync(ct);
        var kind = V(values, "record_kind");
        if (values.Values.Any(v => v is not null && regulated.Contains(v.Trim(), StringComparer.Ordinal)) || kind is not ("outside" or "imported"))
        {
            refusedThisRun++;
            return ImportRowOutcome.Fail(key, new ImportMessage("record_kind", $"{NotImportable}: only outside or imported records are imported; a regulated record is never imported."));
        }

        if (key is not null && await keys.FindAsync(Kind, key, ct) is { } known) return new ImportRowOutcome(ImportOutcomes.Unchanged, "pack_record", known, key, []);
        var siteCode = V(values, "site_code");
        var site = siteCode is null ? null : await SiteAsync(siteCode, ct);
        if (site is null) return ImportRowOutcome.Fail(key, new ImportMessage("site_code", $"No site {siteCode} where the Food pack is on was found."));
        var errors = new List<ImportMessage>();
        foreach (var (col, max) in new[] { ("location", NameMax), ("owner", NameMax), ("reference", RefMax), ("source_system", NameMax), ("description", TextMax) })
            if (V(values, col) is { } text && text.Length > max) errors.Add(new ImportMessage(col, $"Keep {col} to {max} characters."));
        var date = V(values, "original_record_date");
        if (date is not null && !DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
            errors.Add(new ImportMessage("original_record_date", "Enter the date as YYYY-MM-DD."));
        if (kind == "outside" && (V(values, "location") is null || V(values, "owner") is null || V(values, "reference") is null))
            errors.Add(new ImportMessage("reference", "An outside record names where it is kept, who keeps it and its reference."));
        if (errors.Count > 0) return ImportRowOutcome.Fail(key, [.. errors]);

        var outside = kind == "outside";
        var fields = outside
            ? new Dictionary<string, string?> { ["location"] = V(values, "location"), ["owner"] = V(values, "owner"), ["reference"] = V(values, "reference"), ["description"] = V(values, "description") }
            : new Dictionary<string, string?>
            {
                ["source_system"] = V(values, "source_system"), ["original_record_date"] = date, ["description"] = V(values, "description"),
                [RowsKey] = string.Join(" | ", Columns.Select(c => $"{c.Name}={V(values, c.Name)}")),
            };
        var title = V(values, "reference") ?? V(values, "description") ?? key ?? "Imported record";
        if (title.Length > NameMax) title = title[..NameMax];
        var made = await records.GetOrCreateAsync(new KeyedPackRecordRequest(outside ? OutsideType : ImportedType, site.Value, null, title, fields,
            $"batch:{context.BatchId}:{context.RowNumber}"), ct);
        return new ImportRowOutcome(made.Created ? ImportOutcomes.Created : ImportOutcomes.Unchanged, "pack_record", made.Id, key, []);
    }

    /// <summary>The site of the code (its root location's short code or name, case-insensitive) when the Food pack is on there.</summary>
    private async Task<Guid?> SiteAsync(string code, CancellationToken ct)
    {
        var lower = code.ToLowerInvariant();
        var ids = await (from n in db.Set<LocationNode>().AsNoTracking()
                         join s in db.Set<Site>().AsNoTracking() on n.Id equals s.Id
                         where n.ShortCode != null && n.ShortCode.ToLower() == lower || n.Name.ToLower() == lower
                         select n.Id).Take(2).ToListAsync(ct);
        if (ids.Count != 1) return null;
        if (!await switches.IsActiveAsync(FoodPack.Code, ids[0], ct)) return null;
        // Run 15 G4 (CSE-4; RS isolation, the RefrigerantR7Imports precedent): a site outside the importer's pack_records.create sites is the
        // unknown site (no oracle); a system job (not evaluated against site grants) has every site
        if (ActorKinds.IsEvaluated(actor.ActorKind) && !(await access.ForUserAsync(actor.ActorId, null, ct)).HasForSite(Areas.PackRecords, Actions.Create, ids[0])) return null;
        return ids[0];
    }

    public Task<string?> UndoBlockerAsync(string targetRecordType, Guid targetRecordId, CancellationToken ct = default) =>
        Task.FromResult<string?>("Outside and imported Food records are kept: retire an outside record instead.");

    public Task UndoAsync(string targetRecordType, Guid targetRecordId, string reason, CancellationToken ct = default) =>
        throw new ConflictException("Outside and imported Food records are kept: retire an outside record instead.");

    /// <summary>One food.import.row_refused row per committed batch that refused regulated rows (the count and the code; never one row per line).</summary>
    public async Task CommittedAsync(ImportBatchCommitted batch, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(batch);
        if (refusedThisRun == 0) return;
        await audit.WriteAsync(new AuditEntry(FoodEvents.ImportRowRefused, ImportEntityTypes.Batch, batch.BatchId, null,
            new { batch_id = batch.BatchId, batch_number = batch.BatchNumber, refused_rows = refusedThisRun, code = NotImportable, imported_by = actor.ActorId }), ct);
        refusedThisRun = 0;
    }
}
