using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Identity.Contracts;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Retention;

/// <summary>
/// Run 12 R3 (SAF-25 to SAF-33): the codes of the shipped Safety structure the R3 services work on (the record types, the clock and review
/// templates, the field codes of the lockout_inspection layout). Content codes, never a regulatory number: the 12 months, the leads and the
/// exclusions are pack data (clock template safety.proc_inspection, the slot rules).
/// </summary>
public static class InspectionR12Values
{
    public const string InspectionType = InspectionRegisterCodes.InspectionType;
    public const string MarkerType = InspectionRegisterCodes.MarkerType;
    public const string LockoutRecordType = "lockout_record";
    public const string DeviceEntryKind = "device"; // R5 (F739p): the appliers are the people of the device entries (LockoutValues.Device)
    public const string ClockTemplate = InspectionRegisterCodes.ClockTemplate;
    public const string FirstTemplate = "safety.proc_inspection_first";
    public const string UseTemplate = InspectionRegisterCodes.UseTemplate;
    public const string RetrainingTemplate = "safety.deviation_retraining";
    public const string CoordinatorTemplate = "safety_coordinator";
    public const string FieldProcedure = "procedure";
    public const string FieldOccurredAt = "occurred_at";
    public const string FieldPerformedBy = "performed_by";
    public const string FieldMethod = "method";
    public const string FieldResult = "result";
    public const string FieldDeviationsFound = "deviations_found";
    public const string FieldUsesTagout = "uses_tagout";
    public const string FieldFullProtectionPrompt = "full_protection_prompt";
    public const string FieldMarkerKind = "marker_kind";
    public const string DeviationKind = "deviation";
    public const string IsolationPointKind = "isolation_point";
    public const string RoleAuthorized = "authorized";
    public const string RoleAffected = "affected";
    public const string MarkerActive = "active";
    public const string MarkerProposed = "proposed";
    public const string Yes = "yes";
    public const string AuditPinMoved = "assets.documentpin.moved";
    public const string DocumentScope = "document";
    public const string Revoked = "revoked";
    public const int RosterSlot = 1;
    public const int CertifySlot = 2;
}

/// <summary>
/// Run 12 R3 (SAF-27, S12, F505; spec 4 InspectionEligibilityService and ProcedureUserAsync): the procedure-user set of a procedure on an
/// inspection date is (1) the people with a qualification scoped to the procedure, role authorized, in force on that date (authorized_employee);
/// (2) the assignees of the work orders that pinned the procedure (assets.documentpin.moved) in the 12 calendar months up to that date, window
/// start inclusive (work_order_assignee_12m); (3) the applicants in the lockout records of the procedure in the same window (lockout_applicant,
/// R5's lockout record; nobody until it lands). The old text-keyed procedure_authorization store is neither read nor extended (S12). The eligible
/// inspectors are the holders of the inspector qualification requirement's type in the role it names (any document scope) minus that set.
/// Reads only (RLS: the caller's organization).
/// </summary>
public sealed class InspectionEligibilityService(AppDbContext db, IClock clock, PackRecordAccess access) : IEligibleInspectorsRead
{
    private int? windowMonths;

    /// <summary>
    /// Run 12 R4 (F776): the look-back in months is the clock template's hard maximum (pack data: clock_templates hard_max_months of the pack
    /// that owns the template, with its citation), else the template version's length in months; never a literal in code.
    /// </summary>
    private async Task<int> WindowMonthsAsync(CancellationToken ct)
    {
        if (windowMonths is { } known) return known;
        var template = await db.Set<ClockTemplate>().AsNoTracking().Where(t => t.Code == InspectionR12Values.ClockTemplate).Select(t => new { t.Id, t.PackId }).FirstOrDefaultAsync(ct)
                       ?? throw new InvalidOperationException("The procedure inspection clock template is not provisioned.");
        int? months = null;
        if (template.PackId is { } pack)
        {
            var content = await db.Set<PackContentVersion>().AsNoTracking().Where(v => v.PackId == pack && v.Content != null)
                .OrderByDescending(v => v.EffectiveFrom).ThenByDescending(v => v.CreatedAt).Select(v => v.Content).FirstOrDefaultAsync(ct);
            var item = content is null ? null : (JsonNode.Parse(content)?["clock_templates"] as JsonArray)?.OfType<JsonObject>()
                .FirstOrDefault(c => (string?)c["code"] == InspectionR12Values.ClockTemplate);
            if (item?["hard_max_months"] is JsonValue v && v.TryGetValue<int>(out var m)) months = m;
        }

        months ??= await db.Set<ClockTemplateVersion>().AsNoTracking().Where(v => v.TemplateId == template.Id && v.Unit == "months")
            .OrderByDescending(v => v.Version).Select(v => (int?)v.Length).FirstOrDefaultAsync(ct);
        windowMonths = months ?? throw new InvalidOperationException("The procedure inspection clock template has no hard maximum in months.");
        return windowMonths.Value;
    }

    public sealed record Excluded(Guid UserId, string ReasonSet);

    /// <summary>The site-local date of the inspection (its occurred_at field), else the site's today.</summary>
    public async Task<DateOnly> InspectionDateAsync(PackRecord row, CancellationToken ct)
    {
        var zone = await ZoneAsync(row.SiteId, ct);
        return SiteDateMath.ToSiteLocalDate(OccurredAt(row) ?? clock.UtcNow, zone);
    }

    /// <summary>The inspection's occurred_at field (round-trip ISO), or null when absent or unreadable (the one parse; Run 12 RF D item 7).</summary>
    public static DateTimeOffset? OccurredAt(PackRecord row)
    {
        ArgumentNullException.ThrowIfNull(row);
        var at = PackRecordFields.Read(row.Fields).GetValueOrDefault(InspectionR12Values.FieldOccurredAt);
        return at is not null && DateTimeOffset.TryParse(at, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var t) ? t : null;
    }

    public async Task<string> ZoneAsync(Guid siteId, CancellationToken ct) =>
        await db.Set<Site>().AsNoTracking().Where(s => s.Id == siteId).Select(s => s.TimeZone).SingleOrDefaultAsync(ct) ?? "UTC";

    /// <summary>S12: the procedure-user set on <paramref name="date"/> with the first reason set of each person (authorized, then assignee, then applicant).</summary>
    public async Task<IReadOnlyList<Excluded>> ProcedureUsersAsync(Guid documentId, Guid siteId, DateOnly date, CancellationToken ct)
    {
        var result = new Dictionary<Guid, string>();
        foreach (var u in await AuthorizedAsync(documentId, date, ct)) result.TryAdd(u, ProcedureUserReasons.AuthorizedEmployee);
        foreach (var u in await PinningAssigneesAsync(documentId, siteId, date, ct)) result.TryAdd(u, ProcedureUserReasons.WorkOrderAssignee);
        foreach (var u in await ApplicantsAsync(documentId, siteId, date, ct)) result.TryAdd(u, ProcedureUserReasons.LockoutApplicant);
        return [.. result.Select(r => new Excluded(r.Key, r.Value))];
    }

    /// <summary>The reason set that excludes <paramref name="userId"/>, or null.</summary>
    public async Task<string?> ReasonAsync(Guid userId, Guid documentId, Guid siteId, DateOnly date, CancellationToken ct) =>
        (await ProcedureUsersAsync(documentId, siteId, date, ct)).FirstOrDefault(e => e.UserId == userId)?.ReasonSet;

    private async Task<List<Guid>> AuthorizedAsync(Guid documentId, DateOnly date, CancellationToken ct) =>
        await db.Set<Qualification>().AsNoTracking()
            .Where(q => q.ScopeKind == InspectionR12Values.DocumentScope && q.ScopeRefId == documentId && q.RoleCode == InspectionR12Values.RoleAuthorized
                        && Wrenchwell.Modules.Identity.Contracts.QualificationHolding.NotWithdrawn.Contains(q.Status) /* Run 14 R6 (R6-1): suspended is not held */ && (q.IssuedOn == null || q.IssuedOn <= date) && (q.EndedOn == null || q.EndedOn >= Wrenchwell.SharedKernel.QualificationEndedRule.CurrentEndedFloor(date) /* Run 16 R3 (FX16-2): exclusive, the shared rule */)
                        && (q.ExpiresOn == null || q.ExpiresOn >= date))
            .Select(q => q.UserId).Distinct().ToListAsync(ct);

    /// <summary>
    /// The assignees of the work orders whose pin to the procedure was recorded at the inspection record's site (<paramref name="siteId"/>)
    /// inside the window of <paramref name="date"/> (site-local days). Run 12 RF D (fixitems_r3 item 4): the site and the window are in SQL.
    /// </summary>
    private async Task<List<Guid>> PinningAssigneesAsync(Guid documentId, Guid siteId, DateOnly date, CancellationToken ct)
    {
        var text = documentId.ToString();
        var zone = await ZoneAsync(siteId, ct);
        var start = SiteDateMath.StartOfLocalDay(ProcedureUserWindow.Start(date, await WindowMonthsAsync(ct)), zone);
        var end = SiteDateMath.StartOfLocalDay(date.AddDays(1), zone);
        var orders = await db.Database.SqlQuery<Guid>($"""
            SELECT DISTINCT e.entity_id AS "Value"
            FROM audit.audit_event e
            WHERE e.action = {InspectionR12Values.AuditPinMoved} AND e.new_value ->> 'document_id' = {text} AND e.site_id = {siteId}
              AND e.occurred_at >= {start} AND e.occurred_at < {end}
            """).ToListAsync(ct);
        if (orders.Count == 0) return [];
        return await db.Set<WorkOrderAssignment>().AsNoTracking().Where(a => orders.Contains(a.WorkOrderId) && a.AssigneeUserId != null)
            .Select(a => a.AssigneeUserId!.Value).Distinct().ToListAsync(ct);
    }

    /// <summary>
    /// R5 (F739p, S12): the appliers of the procedure's lockout records in the window: the person (actor) of each device entry of a lockout
    /// record at the inspection's site linked to any revision of the procedure (its document_revision link), applied in the window.
    /// </summary>
    private async Task<List<Guid>> ApplicantsAsync(Guid documentId, Guid siteId, DateOnly date, CancellationToken ct)
    {
        var from = ProcedureUserWindow.Start(date, await WindowMonthsAsync(ct));
        var zone = await ZoneAsync(siteId, ct);
        var start = SiteDateMath.StartOfLocalDay(from, zone);
        var end = SiteDateMath.StartOfLocalDay(date.AddDays(1), zone);
        return await db.Database.SqlQuery<Guid>($"""
            SELECT DISTINCT en.actor_user_id AS "Value"
            FROM app.pack_record_entry en
            JOIN app.pack_record p ON p.org_id = en.org_id AND p.id = en.pack_record_id
            JOIN rules.record_type t ON t.id = p.record_type_id
            WHERE t.code = {InspectionR12Values.LockoutRecordType} AND en.entry_kind = {InspectionR12Values.DeviceEntryKind} AND p.site_id = {siteId}
              AND EXISTS (SELECT 1 FROM app.pack_record_link l JOIN app.document_revision r ON r.org_id = l.org_id AND r.id = l.target_id
                          WHERE l.org_id = p.org_id AND l.pack_record_id = p.id AND l.link_kind = 'document_revision' AND r.document_id = {documentId})
              AND en.occurred_at >= {start} AND en.occurred_at < {end}
            """).ToListAsync(ct);
    }

    /// <summary>
    /// The holders of the inspector requirement (record type lockout_inspection, the certify slot): a qualification of its type in its role on
    /// <paramref name="date"/> (any document scope), active people.
    /// </summary>
    public async Task<List<Guid>> QualifiedAsync(DateOnly date, CancellationToken ct)
    {
        var slot = InspectionR12Values.CertifySlot.ToString(CultureInfo.InvariantCulture);
        var reqs = await db.Set<QualificationRequirement>().AsNoTracking()
            .Where(r => r.RetiredAt == null && r.SubjectKind == QualificationScopes.SubjectRecordType && r.SubjectCode == InspectionR12Values.InspectionType
                        && (r.SlotCode == null || r.SlotCode == slot))
            .Select(r => new { r.QualificationTypeId, r.RoleCode }).ToListAsync(ct);
        if (reqs.Count == 0) return [];
        var types = reqs.Select(r => r.QualificationTypeId).Distinct().ToList();
        var role = reqs.Select(r => r.RoleCode).FirstOrDefault(r => r is not null);
        var q = db.Set<Qualification>().AsNoTracking().Where(x => types.Contains(x.QualificationTypeId) && Wrenchwell.Modules.Identity.Contracts.QualificationHolding.NotWithdrawn.Contains(x.Status) /* Run 14 R6 (R6-1) */
                                                                  && (x.IssuedOn == null || x.IssuedOn <= date) && (x.EndedOn == null || x.EndedOn >= Wrenchwell.SharedKernel.QualificationEndedRule.CurrentEndedFloor(date) /* Run 16 R3 (FX16-2): exclusive, the shared rule */)
                                                                  && (x.ExpiresOn == null || x.ExpiresOn >= date));
        if (role is not null) q = q.Where(x => x.RoleCode == role);
        var users = await q.Select(x => x.UserId).Distinct().ToListAsync(ct);
        return await db.Set<AppUser>().AsNoTracking().Where(u => users.Contains(u.Id) && u.Status == "active" && u.Id != SystemActor.Id).Select(u => u.Id).ToListAsync(ct);
    }

    /// <summary>The eligible inspectors of a procedure on a date (qualified minus the procedure-user set).</summary>
    public async Task<(List<Guid> Eligible, IReadOnlyList<Excluded> Excluded)> EligibleAsync(Guid documentId, Guid siteId, DateOnly date, CancellationToken ct)
    {
        var excluded = await ProcedureUsersAsync(documentId, siteId, date, ct);
        var set = excluded.Select(e => e.UserId).ToHashSet();
        return ([.. (await QualifiedAsync(date, ct)).Where(u => !set.Contains(u))], excluded);
    }

    /// <summary>The record type this read serves (the lockout inspection, InspectionR12Values.InspectionType).</summary>
    public bool Serves(RecordType type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return type.Code == InspectionR12Values.InspectionType;
    }

    /// <summary>
    /// GET /pack-records/{id}/eligible-inspectors (SAF-27-AC5): the candidates on the record's inspection date; the excluded people with their
    /// reason set only for a holder of pack_records.edit at the record's site. The record is reached by the detail rule (404 otherwise).
    /// </summary>
    public async Task<EligibleInspectorsView> ForRecordAsync(PackRecordService records, Guid recordId, CancellationToken ct)
    {
        var (row, type) = await records.VisibleAsync(recordId, track: false, ct);
        if (!Serves(type)) throw new NotFoundException(PackRecordService.Entity);
        var doc = Guid.TryParse(PackRecordFields.Read(row.Fields).GetValueOrDefault(InspectionR12Values.FieldProcedure), out var d) ? d : Guid.Empty;
        var date = await InspectionDateAsync(row, ct);
        var (eligible, excluded) = await EligibleAsync(doc, row.SiteId, date, ct);
        var ids = eligible.Concat(excluded.Select(e => e.UserId)).Distinct().ToList();
        var names = await db.Set<AppUser>().AsNoTracking().Where(u => ids.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        var items = eligible.Select(u => new EligibleInspectorView(u, names.GetValueOrDefault(u) ?? string.Empty)).OrderBy(v => v.Name, StringComparer.OrdinalIgnoreCase).ToList();
        IReadOnlyList<ExcludedInspectorView>? shown = await access.HasAsync(Actions.Edit, row.SiteId, ct)
            ? [.. excluded.Select(e => new ExcludedInspectorView(e.UserId, names.GetValueOrDefault(e.UserId) ?? string.Empty, e.ReasonSet)).OrderBy(v => v.Name, StringComparer.OrdinalIgnoreCase)]
            : null;
        return new EligibleInspectorsView(items, items.Count, shown);
    }

    internal static JsonObject? Json(string? text) => text is null ? null : JsonNode.Parse(text) as JsonObject;
}

/// <summary>
/// Review fix cluster F (fixitems_r3b 3): a read that serves the records of some types (the eligible-inspectors read registers the inspection
/// type it answers for); the generic record service's eligibleInspectorsApplicable flag asks the registered reads, never a type literal.
/// </summary>
public interface IEligibleInspectorsRead
{
    bool Serves(RecordType type);
}
