using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Reporting.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Reporting;

/// <summary>
/// Run 15 R4 (REC-57, spec Pack D R4 4.8; RC9, SA22, RS-5): the seven row sources of the regulated_records reports, one class per source. Every
/// source reads inside the caller's tenant scope (RLS: another organization's rows are absent by construction), writes nothing (no audit row, no
/// table row: a run twice is read-only), bounds its read at <see cref="RegulatedRecordsReportRows.MaxRows"/> rows (then Truncated) and leaves out
/// the record types hidden from the caller. The audit-backed sources are organization-level reads for audit.view holders (the records.signature.*
/// refusal rows carry no site); the awaiting-signature source is site-scoped (pack_records.view at the run's sites).
/// Run 15 final review (S1): the five organization-level sources (failed signings, credential events, inspection copies, verification runs,
/// signers) are <see cref="IPackRowSourceOrgWide"/>: audit.view at EVERY site, as the audit viewer (a holder at some sites only is refused 403).
/// </summary>
public static class RegulatedRecordsReportRows
{
    /// <summary>The bound of one run (the runner's row cap applies after; a bounded read answers Truncated).</summary>
    public const int MaxRows = 5000;

    /// <summary>The name of the training qualification type the regulated_records content ships (REC-47; found by normalized name).</summary>
    public const string TrainingTypeNormalized = "electronic records and signature training";

    internal static string Utc(DateTimeOffset t) => t.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    internal static string? Utc(DateTimeOffset? t) => t is { } v ? Utc(v) : null;

    internal static string Day(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    internal static string? Day(DateOnly? d) => d is { } v ? Day(v) : null;

    /// <summary>The audit rows of <paramref name="actions"/> (exact) or <paramref name="prefixes"/> (a LIKE pattern each) whose organization business day is in [from, to].</summary>
    internal static async Task<List<AuditRow>> AuditAsync(AppDbContext db, string[] actions, string[] prefixes, DateOnly? from, DateOnly? to, int limit, CancellationToken ct)
    {
        var lo = from ?? DateOnly.MinValue;
        var hi = to ?? DateOnly.MaxValue;
        var patterns = prefixes.Select(p => p.Replace("_", "\\_", StringComparison.Ordinal) + "%").ToArray();
        return await db.Database.SqlQuery<AuditRow>($"""
            SELECT e.occurred_at AS "OccurredAt", e.seq AS "Seq", e.actor_id AS "ActorId", e.actor_name AS "ActorName", e.actor_kind AS "ActorKind", e.action AS "Action",
                   e.entity_type AS "EntityType", e.entity_id AS "EntityId", e.new_value::text AS "NewValue", e.old_value::text AS "OldValue", e.reason AS "Reason"
            FROM audit.audit_event e
            JOIN platform.organization o ON o.id = e.org_id
            WHERE (e.action = ANY({actions}) OR e.action LIKE ANY({patterns}))
              AND (e.occurred_at AT TIME ZONE o.default_time_zone)::date BETWEEN {lo} AND {hi}
            ORDER BY e.occurred_at, e.seq
            LIMIT {limit}
            """).ToListAsync(ct);
    }

    internal sealed class AuditRow
    {
        public DateTimeOffset OccurredAt { get; set; }
        public long Seq { get; set; }
        public Guid? ActorId { get; set; }
        public string ActorName { get; set; } = "";
        public string ActorKind { get; set; } = "";
        public string Action { get; set; } = "";
        public string EntityType { get; set; } = "";
        public Guid EntityId { get; set; }
        public string? NewValue { get; set; }
        public string? OldValue { get; set; }
        public string? Reason { get; set; }

        public JsonObject Payload => (NewValue is null ? null : JsonNode.Parse(NewValue) as JsonObject) ?? [];

        public JsonObject Before => (OldValue is null ? null : JsonNode.Parse(OldValue) as JsonObject) ?? [];
    }

    internal static string? Str(JsonObject o, params string[] keys)
    {
        foreach (var k in keys)
        {
            switch (o[k])
            {
                case JsonValue v when v.TryGetValue<string>(out var s): return s;
                case JsonValue v: return v.ToJsonString();
                case JsonNode n: return n.ToJsonString();
            }
        }

        return null;
    }

    internal static bool? Bool(JsonObject o, params string[] keys)
    {
        foreach (var k in keys)
            if (o[k] is JsonValue v && v.TryGetValue<bool>(out var b)) return b;
        return null;
    }

    internal static int? Int(JsonObject o, params string[] keys)
    {
        foreach (var k in keys)
        {
            if (o[k] is JsonValue v && v.TryGetValue<int>(out var n)) return n;
            if (o[k] is JsonArray a) return a.Count;
        }

        return null;
    }

    /// <summary>The names of the people named by id (inside the tenant scope).</summary>
    internal static async Task<Dictionary<Guid, string>> NamesAsync(AppDbContext db, IEnumerable<Guid> ids, CancellationToken ct)
    {
        var list = ids.Distinct().ToList();
        return list.Count == 0 ? [] : await db.Set<AppUser>().AsNoTracking().Where(u => list.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
    }

    /// <summary>The site names (the site's location node) of the ids.</summary>
    internal static async Task<Dictionary<Guid, string>> SiteNamesAsync(AppDbContext db, IEnumerable<Guid> ids, CancellationToken ct)
    {
        var list = ids.Distinct().ToList();
        return list.Count == 0 ? [] : await db.Set<LocationNode>().AsNoTracking().Where(n => list.Contains(n.Id)).ToDictionaryAsync(n => n.Id, n => n.Name, ct);
    }

    internal static Dictionary<string, string?> Fields(string json)
    {
        var result = new Dictionary<string, string?>(StringComparer.Ordinal);
        if (JsonNode.Parse(json) is not JsonObject o) return result;
        foreach (var (k, v) in o) result[k] = v is JsonValue jv && jv.TryGetValue<string>(out var s) ? s : v?.ToJsonString();
        return result;
    }

    internal static List<JsonObject> Bound(List<JsonObject> rows, Action<bool> truncated)
    {
        truncated(rows.Count > MaxRows);
        return rows.Count > MaxRows ? rows[..MaxRows] : rows;
    }
}

/// <summary>pack_awaiting_signature (spec 4.8): the active slot assignments with no signature of that person and slot, at the run's sites.</summary>
public sealed class PackAwaitingSignatureRows(AppDbContext db, IRecordVisibility visibility, IClock clock) : IPackRowSource, IPackRowSourceFiltered, IPackRowSourceTruncation
{
    public bool Truncated { get; private set; }

    public string Source => PackReportSources.PackAwaitingSignature;

    public IReadOnlyList<PackRowColumn> Columns { get; } =
    [
        new("record_type", "Record type", "text"), new("record", "Record", "text"), new("record_id", "Record id", "text"), new("site", "Site", "text"),
        new("slot_no", "Slot", "number"), new("meaning", "Meaning", "text"), new("assigned_person", "Assigned person", "text"), new("assigned_at", "Assigned at (UTC)", "text"),
        new("age_days", "Days waiting", "number"), new("awaiting", "Awaiting", "number"),
    ];

    public (string Area, string Action) Permission => (Areas.PackRecords, Actions.View);

    public Task<IReadOnlyList<JsonObject>> RowsAsync(IReadOnlySet<Guid>? sites, CancellationToken ct = default) =>
        RowsAsync(sites, new PackRowFilter(null, null, null, new Dictionary<string, string>()), ct);

    public async Task<IReadOnlyList<JsonObject>> RowsAsync(IReadOnlySet<Guid>? sites, PackRowFilter filter, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(filter);
        var hidden = (await visibility.HiddenTypesAsync(ct)).ToArray();
        var all = sites is null;
        var siteIds = sites?.ToArray() ?? [];
        var rows = await (from a in db.Set<RecordSlotAssignment>().AsNoTracking()
                          join p in db.Set<PackRecord>().AsNoTracking() on a.PackRecordId equals p.Id
                          join t in db.Set<RecordType>().AsNoTracking() on p.RecordTypeId equals t.Id
                          where a.WithdrawnAt == null && (all || siteIds.Contains(p.SiteId)) && !hidden.Contains(t.Code)
                                && !db.Set<RecordSignature>().Any(s => s.PackRecordId == a.PackRecordId && s.SlotNo == a.SlotNo && s.SignerUserId == a.AssignedUserId)
                          orderby a.CreatedAt, a.Id
                          select new { a.Id, a.SlotNo, a.AssignedUserId, a.CreatedAt, RecordId = p.Id, p.Title, p.SiteId, p.RecordTypeId, TypeCode = t.Code })
            .Take(RegulatedRecordsReportRows.MaxRows + 1).ToListAsync(ct);
        var typeIds = rows.Select(r => r.RecordTypeId).Distinct().ToList();
        var meanings = (await db.Set<SignatureSlotRule>().AsNoTracking().Where(r => typeIds.Contains(r.RecordTypeId) && r.EffectiveTo == null)
            .Select(r => new { r.RecordTypeId, r.SlotNo, r.MeaningCode }).ToListAsync(ct)).GroupBy(r => (r.RecordTypeId, r.SlotNo)).ToDictionary(g => g.Key, g => g.First().MeaningCode);
        var names = await RegulatedRecordsReportRows.NamesAsync(db, rows.Select(r => r.AssignedUserId), ct);
        var siteNames = await RegulatedRecordsReportRows.SiteNamesAsync(db, rows.Select(r => r.SiteId), ct);
        var now = clock.UtcNow;
        var list = rows.Select(r => new JsonObject
        {
            ["record_type"] = r.TypeCode, ["record"] = r.Title, ["record_id"] = r.RecordId.ToString(), ["site"] = siteNames.GetValueOrDefault(r.SiteId) ?? r.SiteId.ToString(),
            ["slot_no"] = r.SlotNo, ["meaning"] = meanings.GetValueOrDefault((r.RecordTypeId, r.SlotNo)), ["assigned_person"] = names.GetValueOrDefault(r.AssignedUserId),
            ["assigned_at"] = RegulatedRecordsReportRows.Utc(r.CreatedAt), ["age_days"] = Math.Max(0, (int)(now - r.CreatedAt).TotalDays), ["awaiting"] = 1,
            ["siteId"] = r.SiteId.ToString(),
        }).ToList();
        return RegulatedRecordsReportRows.Bound(list, t => Truncated = t);
    }
}

/// <summary>pack_failed_signings (spec 4.8): the refused and failed signing attempts, the qualification blocks and the signing locks set.</summary>
public sealed class PackFailedSigningsRows(AppDbContext db, IRecordVisibility visibility) : IPackRowSource, IPackRowSourceFiltered, IPackRowSourceTruncation, IPackRowSourceOrgWide
{
    public static readonly string[] FailedActions =
    [
        "records.signature.refused", "records.signature.attempt_failed", "workorders.signature.refused", "workorders.signature.attempt_failed",
        "identity.qualification.signing_blocked", "identity.signinglock.set",
    ];

    public bool Truncated { get; private set; }

    public string Source => PackReportSources.PackFailedSignings;

    public IReadOnlyList<PackRowColumn> Columns { get; } =
    [
        new("occurred_at", "Occurred at (UTC)", "text"), new("person", "Person", "text"), new("record_type", "Record type", "text"), new("record_id", "Record id", "text"),
        new("event", "Event", "text"), new("code", "Code", "text"), new("throttled", "Throttled", "bool"),
    ];

    public (string Area, string Action) Permission => (Areas.Audit, Actions.View);

    public Task<IReadOnlyList<JsonObject>> RowsAsync(IReadOnlySet<Guid>? sites, CancellationToken ct = default) =>
        RowsAsync(sites, new PackRowFilter(null, null, null, new Dictionary<string, string>()), ct);

    public async Task<IReadOnlyList<JsonObject>> RowsAsync(IReadOnlySet<Guid>? sites, PackRowFilter filter, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(filter);
        var hidden = await visibility.HiddenTypesAsync(ct);
        var rows = await RegulatedRecordsReportRows.AuditAsync(db, FailedActions, [], filter.From, filter.To, RegulatedRecordsReportRows.MaxRows + 1, ct);
        var list = new List<JsonObject>();
        foreach (var e in rows)
        {
            var p = e.Payload;
            var type = RegulatedRecordsReportRows.Str(p, "record_type");
            if (type is not null && hidden.Contains(type)) continue;
            var code = RegulatedRecordsReportRows.Str(p, "code", "reason");
            list.Add(new JsonObject
            {
                ["occurred_at"] = RegulatedRecordsReportRows.Utc(e.OccurredAt), ["person"] = e.ActorName, ["record_type"] = type,
                ["record_id"] = RegulatedRecordsReportRows.Str(p, "pack_record_id", "work_order_id", "record_id") ?? e.EntityId.ToString(), ["event"] = e.Action, ["code"] = code,
                ["throttled"] = code == "signature_throttled" || RegulatedRecordsReportRows.Bool(p, "throttled") == true,
            });
        }

        return RegulatedRecordsReportRows.Bound(list, t => Truncated = t);
    }
}

/// <summary>pack_credential_events (spec 4.8): the credential and access events of people (password, authenticator, lockout, deactivation, recalls, checks).</summary>
public sealed class PackCredentialEventsRows(AppDbContext db, IClock clock) : IPackRowSource, IPackRowSourceFiltered, IPackRowSourceTruncation, IPackRowSourceOrgWide
{
    public static readonly string[] Exact =
    [
        "security.password_changed", "security.password_expired", "security.mfa_reset", "security.mfa_enrolled", "security.lockout", "user.deactivated", "user.reactivated",
        "role_assignment.revoked", "identity.credential.recalled", "identity.credential.deauthorized", "identity.signinglock.cleared",
    ];

    public static readonly string[] Prefixes = ["identity.credentialreset.", "identity.credentialcheck."];

    public bool Truncated { get; private set; }

    public string Source => PackReportSources.PackCredentialEvents;

    public IReadOnlyList<PackRowColumn> Columns { get; } =
    [
        new("occurred_at", "Occurred at (UTC)", "text"), new("person", "Person", "text"), new("action", "Event", "text"), new("by", "By", "text"),
        new("by_kind", "By (kind)", "text"), new("reason", "Reason", "text"),
    ];

    public (string Area, string Action) Permission => (Areas.Audit, Actions.View);

    public Task<IReadOnlyList<JsonObject>> RowsAsync(IReadOnlySet<Guid>? sites, CancellationToken ct = default) =>
        RowsAsync(sites, new PackRowFilter(null, null, null, new Dictionary<string, string>()), ct);

    public async Task<IReadOnlyList<JsonObject>> RowsAsync(IReadOnlySet<Guid>? sites, PackRowFilter filter, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(filter);
        var rows = await RegulatedRecordsReportRows.AuditAsync(db, Exact, Prefixes, filter.From, filter.To, RegulatedRecordsReportRows.MaxRows + 1, ct);
        // role_assignment.revoked counts only for a role that holds a signing verb now (spec 4.8: signing roles)
        var now = clock.UtcNow;
        var signingRoles = (await (from r in db.Set<Role>().AsNoTracking()
                                   join rp in db.Set<RolePermission>().AsNoTracking() on r.Id equals rp.RoleId
                                   join p in db.Set<Permission>().AsNoTracking() on rp.PermissionId equals p.Id
                                   where p.Action == "sign" && rp.EffectiveFrom <= now && (rp.EffectiveTo == null || rp.EffectiveTo > now)
                                   select r.Name).Distinct().ToListAsync(ct)).ToHashSet(StringComparer.Ordinal);
        var subjects = rows.Select(r => Subject(r)).OfType<Guid>().ToList();
        var names = await RegulatedRecordsReportRows.NamesAsync(db, subjects, ct);
        var list = new List<JsonObject>();
        foreach (var e in rows)
        {
            if (e.Action == "role_assignment.revoked" && !(RegulatedRecordsReportRows.Str(e.Before, "role") is { } role && signingRoles.Contains(role))) continue;
            var subject = Subject(e);
            list.Add(new JsonObject
            {
                ["occurred_at"] = RegulatedRecordsReportRows.Utc(e.OccurredAt), ["person"] = subject is { } s ? names.GetValueOrDefault(s) ?? s.ToString() : null, ["action"] = e.Action,
                ["by"] = e.ActorName, ["by_kind"] = e.ActorKind, ["reason"] = e.Reason,
            });
        }

        return RegulatedRecordsReportRows.Bound(list, t => Truncated = t);
    }

    /// <summary>The person the event is about: the payload's user (target, user_id, subject_user_id), else the audited entity when it is a user, else the actor.</summary>
    private static Guid? Subject(RegulatedRecordsReportRows.AuditRow e)
    {
        var p = e.Payload;
        foreach (var k in new[] { "target_user_id", "user_id", "subject_user_id" })
            if (Guid.TryParse(RegulatedRecordsReportRows.Str(p, k), out var g)) return g;
        if (e.EntityType is "app_user" or "user") return e.EntityId;
        return e.ActorId;
    }
}

/// <summary>pack_inspection_copies (spec 4.8): the export requests, the packets built and the inspection copies built or refused.</summary>
public sealed class PackInspectionCopiesRows(AppDbContext db) : IPackRowSource, IPackRowSourceFiltered, IPackRowSourceTruncation, IPackRowSourceOrgWide
{
    public static readonly string[] CopyActions = ["export.requested", "reporting.packet.created", "records.inspectioncopy.built", "records.inspectioncopy.refused"];

    public bool Truncated { get; private set; }

    public string Source => PackReportSources.PackInspectionCopies;

    public IReadOnlyList<PackRowColumn> Columns { get; } =
    [
        new("requested_at", "Requested at (UTC)", "text"), new("requester", "Requested by", "text"), new("kind", "Kind", "text"), new("scope", "Scope", "text"),
        new("record_count", "Records", "number"), new("partial", "Partial", "bool"), new("protected", "Protected", "bool"), new("file_expires_at", "File expires at", "text"),
        new("event", "Event", "text"),
    ];

    public (string Area, string Action) Permission => (Areas.Audit, Actions.View);

    public Task<IReadOnlyList<JsonObject>> RowsAsync(IReadOnlySet<Guid>? sites, CancellationToken ct = default) =>
        RowsAsync(sites, new PackRowFilter(null, null, null, new Dictionary<string, string>()), ct);

    public async Task<IReadOnlyList<JsonObject>> RowsAsync(IReadOnlySet<Guid>? sites, PackRowFilter filter, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(filter);
        var rows = await RegulatedRecordsReportRows.AuditAsync(db, CopyActions, [], filter.From, filter.To, RegulatedRecordsReportRows.MaxRows + 1, ct);
        var list = rows.Select(e =>
        {
            var p = e.Payload;
            return new JsonObject
            {
                ["requested_at"] = RegulatedRecordsReportRows.Utc(e.OccurredAt), ["requester"] = e.ActorName, ["kind"] = RegulatedRecordsReportRows.Str(p, "kind", "packet_kind", "export_kind"),
                ["scope"] = RegulatedRecordsReportRows.Str(p, "scope", "scope_text"), ["record_count"] = RegulatedRecordsReportRows.Int(p, "record_count", "records", "count"),
                ["partial"] = RegulatedRecordsReportRows.Bool(p, "partial") ?? false, ["protected"] = RegulatedRecordsReportRows.Bool(p, "protected", "password_protected") ?? false,
                ["file_expires_at"] = RegulatedRecordsReportRows.Str(p, "file_expires_at", "expires_at"), ["event"] = e.Action,
            };
        }).ToList();
        return RegulatedRecordsReportRows.Bound(list, t => Truncated = t);
    }
}

/// <summary>pack_verification_runs (spec 4.8, SA22): the bulk signature verification runs of the organization (R1 M265), newest first.</summary>
/// <remarks>Organization-level (a run has no site) and not date-filtered: started_at is the DB clock (the time of record), so the run's
/// as-of and date range of the report runner (the application clock) are not applied to it.</remarks>
public sealed class PackVerificationRunsRows(AppDbContext db) : IPackRowSource, IPackRowSourceFiltered, IPackRowSourceTruncation, IPackRowSourceOrgWide
{
    public bool Truncated { get; private set; }

    public string Source => PackReportSources.PackVerificationRuns;

    public IReadOnlyList<PackRowColumn> Columns { get; } =
    [
        new("started_at", "Started at (UTC)", "text"), new("finished_at", "Finished at (UTC)", "text"), new("trigger", "Trigger", "text"), new("checked_count", "Checked", "number"),
        new("verified_count", "Verified", "number"), new("mismatch_count", "Mismatches", "number"), new("first_mismatch", "First mismatch", "text"),
        new("hash_alg_counts", "Hash algorithms", "text"),
    ];

    public (string Area, string Action) Permission => (Areas.Audit, Actions.View);

    public Task<IReadOnlyList<JsonObject>> RowsAsync(IReadOnlySet<Guid>? sites, CancellationToken ct = default) =>
        RowsAsync(sites, new PackRowFilter(null, null, null, new Dictionary<string, string>()), ct);

    public async Task<IReadOnlyList<JsonObject>> RowsAsync(IReadOnlySet<Guid>? sites, PackRowFilter filter, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(filter);
        var runs = await db.Set<SignatureVerificationRun>().AsNoTracking().OrderByDescending(r => r.StartedAt).ThenByDescending(r => r.Id)
            .Take(RegulatedRecordsReportRows.MaxRows + 1).ToListAsync(ct);
        var list = runs.Select(r => new JsonObject
        {
            ["started_at"] = RegulatedRecordsReportRows.Utc(r.StartedAt), ["finished_at"] = RegulatedRecordsReportRows.Utc(r.FinishedAt), ["trigger"] = r.Trigger,
            ["checked_count"] = r.CheckedCount, ["verified_count"] = r.VerifiedCount, ["mismatch_count"] = r.MismatchCount, ["first_mismatch"] = r.FirstMismatch,
            ["hash_alg_counts"] = r.HashAlgCounts,
        }).ToList();
        return RegulatedRecordsReportRows.Bound(list, t => Truncated = t);
    }
}

/// <summary>pack_access_reviews (spec 4.8, RC9): R3's access_review pack records at the run's sites (a type hidden from the caller lists nothing), with their slot 1 signature.</summary>
public sealed class PackAccessReviewsRows(AppDbContext db, IRecordVisibility visibility) : IPackRowSource, IPackRowSourceFiltered, IPackRowSourceTruncation
{
    public const string AccessReviewType = "access_review";

    public bool Truncated { get; private set; }

    public string Source => PackReportSources.PackAccessReviews;

    public IReadOnlyList<PackRowColumn> Columns { get; } =
    [
        new("cycle_due_on", "Cycle due on", "date"), new("snapshot_at", "Snapshot at", "text"), new("holders_count", "Holders", "number"),
        new("added_since_last", "Added since last", "number"), new("removed_since_last", "Removed since last", "number"), new("status", "Status", "text"),
        new("reviewer", "Reviewer", "text"), new("signed_at", "Signed at (UTC)", "text"), new("changes_made_present", "Changes recorded", "bool"), new("record_id", "Record id", "text"),
    ];

    public (string Area, string Action) Permission => (Areas.Audit, Actions.View);

    public Task<IReadOnlyList<JsonObject>> RowsAsync(IReadOnlySet<Guid>? sites, CancellationToken ct = default) =>
        RowsAsync(sites, new PackRowFilter(null, null, null, new Dictionary<string, string>()), ct);

    public async Task<IReadOnlyList<JsonObject>> RowsAsync(IReadOnlySet<Guid>? sites, PackRowFilter filter, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(filter);
        Truncated = false;
        if ((await visibility.HiddenTypesAsync(ct)).Contains(AccessReviewType)) return [];
        var all = sites is null;
        var siteIds = sites?.ToArray() ?? [];
        var records = await (from p in db.Set<PackRecord>().AsNoTracking()
                             join t in db.Set<RecordType>().AsNoTracking() on p.RecordTypeId equals t.Id
                             where t.Code == AccessReviewType && (all || siteIds.Contains(p.SiteId))
                             orderby p.CreatedAt descending, p.Id
                             select new { p.Id, p.Status, p.Fields, p.SiteId }).Take(RegulatedRecordsReportRows.MaxRows + 1).ToListAsync(ct);
        var ids = records.Select(r => r.Id).ToList();
        var signatures = (await db.Set<RecordSignature>().AsNoTracking().Where(s => s.PackRecordId != null && ids.Contains(s.PackRecordId.Value) && s.SlotNo == 1)
            .Select(s => new { RecordId = s.PackRecordId!.Value, s.SignerNamePrinted, s.SignedAt }).ToListAsync(ct)).GroupBy(s => s.RecordId).ToDictionary(g => g.Key, g => g.OrderBy(s => s.SignedAt).First());
        var list = records.Select(r =>
        {
            var f = RegulatedRecordsReportRows.Fields(r.Fields);
            static int? N(string? s) => int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : null;
            var sig = signatures.GetValueOrDefault(r.Id);
            return new JsonObject
            {
                ["cycle_due_on"] = f.GetValueOrDefault("cycle_due_on"), ["snapshot_at"] = f.GetValueOrDefault("snapshot_at"), ["holders_count"] = N(f.GetValueOrDefault("holders_count")),
                ["added_since_last"] = N(f.GetValueOrDefault("added_since_last")), ["removed_since_last"] = N(f.GetValueOrDefault("removed_since_last")), ["status"] = r.Status,
                ["reviewer"] = sig?.SignerNamePrinted, ["signed_at"] = RegulatedRecordsReportRows.Utc(sig?.SignedAt),
                ["changes_made_present"] = !string.IsNullOrWhiteSpace(f.GetValueOrDefault("changes_made")), ["record_id"] = r.Id.ToString(), ["siteId"] = r.SiteId.ToString(),
            };
        }).ToList();
        return RegulatedRecordsReportRows.Bound(list, t => Truncated = t);
    }
}

/// <summary>
/// pack_signers (spec 4.8, REC-47, REC-48, REC-52): one row per person holding a role with a sign verb (any area) now, and every sign-only
/// external account holder: identity attestation, training state (the shipped training type; warn data only), the policy acknowledgment state
/// (the exact revision in force, PD19), authenticator, last sign-in, last credential event, the external account kind and expiry.
/// </summary>
public sealed class PackSignersRows(AppDbContext db, IClock clock) : IPackRowSource, IPackRowSourceFiltered, IPackRowSourceTruncation, IPackRowSourceOrgWide
{
    public bool Truncated { get; private set; }

    public string Source => PackReportSources.PackSigners;

    public IReadOnlyList<PackRowColumn> Columns { get; } =
    [
        new("person", "Person", "text"), new("user_id", "User id", "text"), new("roles_with_sign", "Roles with a signing permission", "text"), new("sites", "Sites", "text"),
        new("identity_attested", "Identity checked", "bool"), new("attestation_method", "Identity check method", "text"), new("attested_on", "Identity checked on", "date"),
        new("training_state", "Training", "text"), new("training_expires_on", "Training expires on", "date"), new("training_gap", "Training gap", "bool"),
        new("policy_ack_state", "Policy acknowledgment", "text"), new("policy_ack_missing", "Policy acknowledgment missing", "bool"),
        new("authenticator_enrolled", "Authenticator", "bool"), new("last_sign_in", "Last sign-in (UTC)", "text"), new("last_credential_event", "Last credential event (UTC)", "text"),
        new("external_kind", "External account", "text"), new("external_expires_at", "External account expires (UTC)", "text"),
    ];

    public (string Area, string Action) Permission => (Areas.Audit, Actions.View);

    public Task<IReadOnlyList<JsonObject>> RowsAsync(IReadOnlySet<Guid>? sites, CancellationToken ct = default) =>
        RowsAsync(sites, new PackRowFilter(null, null, null, new Dictionary<string, string>()), ct);

    public async Task<IReadOnlyList<JsonObject>> RowsAsync(IReadOnlySet<Guid>? sites, PackRowFilter filter, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(filter);
        var now = clock.UtcNow;
        var today = filter.AsOf ?? await BusinessDate.DateOfAsync(db, now, ct);
        var grants = await (from ra in db.Set<RoleAssignment>().AsNoTracking()
                            join r in db.Set<Role>().AsNoTracking() on ra.RoleId equals r.Id
                            join rp in db.Set<RolePermission>().AsNoTracking() on r.Id equals rp.RoleId
                            join p in db.Set<Permission>().AsNoTracking() on rp.PermissionId equals p.Id
                            where p.Action == "sign" && r.Status == "active" && ra.EffectiveFrom <= now && (ra.EffectiveTo == null || ra.EffectiveTo > now)
                                  && rp.EffectiveFrom <= now && (rp.EffectiveTo == null || rp.EffectiveTo > now)
                            select new { ra.UserId, Role = r.Name, ra.SiteScopeId }).Distinct().ToListAsync(ct);
        var externals = await db.Set<ExternalAccount>().AsNoTracking().Where(a => a.Kind == R3Values.SignOnlyKind).ToListAsync(ct);
        var candidates = grants.Select(g => g.UserId).Concat(externals.Select(e => e.UserId)).Distinct().ToList();
        var users = await db.Set<AppUser>().AsNoTracking().Where(u => candidates.Contains(u.Id) && u.Status != "deactivated" && u.Id != SystemActor.Id)
            .Select(u => new { u.Id, u.FullName }).ToListAsync(ct);
        var ids = users.Select(u => u.Id).ToList();

        var scopeIds = grants.Select(g => g.SiteScopeId).Distinct().ToList();
        var allScopes = (await db.Set<SiteScope>().AsNoTracking().Where(s => scopeIds.Contains(s.Id) && s.AppliesToAll).Select(s => s.Id).ToListAsync(ct)).ToHashSet();
        var scopeSites = (await db.Set<SiteScopeSite>().AsNoTracking().Where(s => scopeIds.Contains(s.SiteScopeId)).Select(s => new { s.SiteScopeId, s.SiteId }).ToListAsync(ct))
            .GroupBy(s => s.SiteScopeId).ToDictionary(g => g.Key, g => g.Select(s => s.SiteId).ToList());
        var siteNames = await RegulatedRecordsReportRows.SiteNamesAsync(db, scopeSites.Values.SelectMany(s => s), ct);

        var attestations = (await db.Set<UserIdentityAttestation>().AsNoTracking().Where(a => ids.Contains(a.UserId) && a.RevokedAt == null)
            .Select(a => new { a.UserId, a.MethodCode, a.VerifiedOn, a.CreatedAt }).ToListAsync(ct)).GroupBy(a => a.UserId).ToDictionary(g => g.Key, g => g.OrderByDescending(a => a.VerifiedOn).ThenByDescending(a => a.CreatedAt).First());

        var trainingType = await db.Set<QualificationType>().AsNoTracking().Where(t => t.NameNormalized == RegulatedRecordsReportRows.TrainingTypeNormalized).Select(t => (Guid?)t.Id).FirstOrDefaultAsync(ct);
        var quals = trainingType is { } tt
            ? (await db.Set<Qualification>().AsNoTracking().Where(q => ids.Contains(q.UserId) && q.QualificationTypeId == tt)
                .Select(q => new { q.UserId, q.Status, q.EndedOn, q.ExpiresOn, q.CreatedAt }).ToListAsync(ct)).GroupBy(q => q.UserId).ToDictionary(g => g.Key, g => g.ToList())
            : [];

        var policies = await PolicyDocumentsQuery.PoliciesAsync(db, null, today, ct);
        var policyIds = policies.Select(p => p.DocumentId).ToList();
        var acks = policyIds.Count == 0 ? [] : (await db.Set<PolicyAcknowledgment>().AsNoTracking().Where(a => ids.Contains(a.UserId) && policyIds.Contains(a.DocumentId))
            .Select(a => new { a.UserId, a.DocumentId, a.RevisionNo }).ToListAsync(ct)).GroupBy(a => (a.UserId, a.DocumentId)).ToDictionary(g => g.Key, g => g.Select(a => a.RevisionNo).ToHashSet());

        var enrolled = (await db.Set<MfaFactor>().AsNoTracking().Where(f => ids.Contains(f.UserId) && f.Active && f.VerifiedAt != null && f.Kind == Run15R3Values.CheckKindAuthenticatorApp)
            .Select(f => f.UserId).Distinct().ToListAsync(ct)).ToHashSet();
        var lastSignIn = (await db.Set<Session>().AsNoTracking().Where(s => ids.Contains(s.UserId)).GroupBy(s => s.UserId).Select(g => new { g.Key, At = g.Max(s => s.StartedAt) }).ToListAsync(ct))
            .ToDictionary(x => x.Key, x => x.At);
        var idArray = ids.ToArray();
        var credentialActions = PackCredentialEventsRows.Exact;
        var credentialPatterns = PackCredentialEventsRows.Prefixes.Select(p => p + "%").ToArray();
        var lastCredential = idArray.Length == 0 ? [] : (await db.Database.SqlQuery<LastEvent>($"""
            SELECT e.entity_id AS "UserId", max(e.occurred_at) AS "At" FROM audit.audit_event e
            WHERE e.entity_id = ANY({idArray}) AND (e.action = ANY({credentialActions}) OR e.action LIKE ANY({credentialPatterns}))
            GROUP BY e.entity_id
            """).ToListAsync(ct)).ToDictionary(x => x.UserId, x => x.At);

        var list = new List<JsonObject>();
        foreach (var u in users.OrderBy(u => u.FullName, StringComparer.Ordinal).ThenBy(u => u.Id))
        {
            var mine = grants.Where(g => g.UserId == u.Id).ToList();
            var siteText = mine.Any(g => allScopes.Contains(g.SiteScopeId))
                ? "all sites"
                : string.Join(", ", mine.SelectMany(g => scopeSites.GetValueOrDefault(g.SiteScopeId) ?? []).Distinct().Select(s => siteNames.GetValueOrDefault(s) ?? s.ToString()).Order(StringComparer.Ordinal));
            var att = attestations.GetValueOrDefault(u.Id);
            var (state, expires) = Training(quals.GetValueOrDefault(u.Id)?.Select(q => (q.Status, q.EndedOn, q.ExpiresOn, q.CreatedAt)).ToList(), today);
            var policyStates = policies.Select(p => PolicyAckRules.State(p.InForce(today), (IReadOnlyCollection<int>?)acks.GetValueOrDefault((u.Id, p.DocumentId)) ?? [])).ToList();
            var policyState = policyStates.Contains(PolicyAckRules.StateMissing) ? PolicyAckRules.StateMissing
                : policyStates.Contains(PolicyAckRules.StateCurrent) ? PolicyAckRules.StateCurrent : PolicyAckRules.StateNoPolicy;
            var external = externals.Where(e => e.UserId == u.Id).OrderByDescending(e => e.ExpiresAt).FirstOrDefault();
            list.Add(new JsonObject
            {
                ["person"] = u.FullName, ["user_id"] = u.Id.ToString(), ["roles_with_sign"] = string.Join(", ", mine.Select(g => g.Role).Distinct().Order(StringComparer.Ordinal)),
                ["sites"] = siteText, ["identity_attested"] = att is not null, ["attestation_method"] = att?.MethodCode, ["attested_on"] = RegulatedRecordsReportRows.Day(att?.VerifiedOn),
                ["training_state"] = state, ["training_expires_on"] = RegulatedRecordsReportRows.Day(expires), ["training_gap"] = state != Valid,
                ["policy_ack_state"] = policyState, ["policy_ack_missing"] = policyState == PolicyAckRules.StateMissing, ["authenticator_enrolled"] = enrolled.Contains(u.Id),
                ["last_sign_in"] = RegulatedRecordsReportRows.Utc(lastSignIn.TryGetValue(u.Id, out var si) ? si : null),
                ["last_credential_event"] = RegulatedRecordsReportRows.Utc(lastCredential.TryGetValue(u.Id, out var ce) ? ce : null),
                ["external_kind"] = external?.Kind, ["external_expires_at"] = RegulatedRecordsReportRows.Utc(external?.ExpiresAt),
            });
        }

        return RegulatedRecordsReportRows.Bound(list, t => Truncated = t);
    }

    private const string Valid = "valid";

    /// <summary>
    /// The training state on <paramref name="today"/> (the QualificationHolding rule): valid when a row is held (valid status, not ended, not
    /// expired), else the state of the newest row (revoked, suspended, expired), else missing.
    /// Run 15 G4 (ST-2, FLT-47-AC3): the held test calls <see cref="Wrenchwell.Modules.Identity.Contracts.QualificationHolding.Holds"/> itself
    /// instead of a second copy of its comparison, so the report's training gap and the REC-47 signing warning (Run15R4Identity) read one rule.
    /// </summary>
    internal static (string State, DateOnly? ExpiresOn) Training(IReadOnlyList<(string Status, DateOnly? EndedOn, DateOnly? ExpiresOn, DateTimeOffset CreatedAt)>? rows, DateOnly today)
    {
        if (rows is null || rows.Count == 0) return ("missing", null);
        var held = rows.Where(r => Wrenchwell.Modules.Identity.Contracts.QualificationHolding.Holds(r.Status, r.EndedOn, r.ExpiresOn, today)).ToList();
        if (held.Count > 0) return (Valid, held.Any(r => r.ExpiresOn is null) ? null : held.Max(r => r.ExpiresOn));
        var newest = rows.OrderByDescending(r => r.CreatedAt).First();
        return (newest.Status switch { "revoked" => "revoked", "suspended" => "suspended", _ => "expired" }, newest.ExpiresOn);
    }

    private sealed class LastEvent
    {
        public Guid UserId { get; set; }
        public DateTimeOffset At { get; set; }
    }
}
