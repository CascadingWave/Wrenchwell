using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Reporting.Contracts;
using Wrenchwell.Modules.Retention.Contracts;

namespace Wrenchwell.Modules.Reporting;

/// <summary>
/// Run 15 R3 (REC-40, spec 4.7, PD16): the row source pack_signatures: one row per signature of a pack record (app.record_signature joined to
/// the record) at the caller's pack_records.view sites (the run's site set; reports.view is the route's gate), record types hidden from the
/// caller left out (IRecordVisibility), another organization's rows absent by RLS. status is valid when the signed record_version equals the
/// record's current version, else content_changed (never superseded: that applies to work-order signatures only, RC14). Filters (spec open
/// point O1: the runner applies no column filter to a pack source, so the source filters itself): from/to (the site business day the
/// signing was recorded, QueryAsync), signerUserId, signerName (the stored printed-name snapshot, or the person's current name: a renamed signer is found under both),
/// meaning, recordType, level, status. Rows sorted by signed_at (UTC), then id.
/// </summary>
public sealed class PackSignaturesSource(AppDbContext db, IRecordVisibility visibility) : IPackRowSource, IPackRowSourceFiltered, IPackRowSourceTruncation
{
    public const string StatusValid = "valid";
    public const string StatusContentChanged = "content_changed";

    /// <summary>The bound of one run (the runner's row cap applies after; a bounded read answers Truncated).</summary>
    private const int MaxRows = 5000;

    public bool Truncated { get; private set; }

    public string Source => PackReportSources.PackSignatures;

    public IReadOnlyList<PackRowColumn> Columns { get; } =
    [
        new("signed_at", "Signed at (UTC)", "text"), new("signature_id", "Signature id", "text"), new("record_id", "Record id", "text"), new("record_type", "Record type", "text"),
        new("site", "Site", "text"), new("title", "Title", "text"), new("signer_name_printed", "Signed by (printed name)", "text"), new("signer_user_id", "Signer id", "text"),
        new("meaning", "Meaning", "text"), new("level", "Level", "text"), new("record_version", "Signed version", "number"), new("current_version", "Current version", "number"),
        new("status", "Status", "text"),
    ];

    public (string Area, string Action) Permission => (Areas.PackRecords, Actions.View);

    public Task<IReadOnlyList<JsonObject>> RowsAsync(IReadOnlySet<Guid>? sites, CancellationToken ct = default) =>
        RowsAsync(sites, new PackRowFilter(null, null, null, new Dictionary<string, string>()), ct);

    public async Task<IReadOnlyList<JsonObject>> RowsAsync(IReadOnlySet<Guid>? sites, PackRowFilter filter, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(filter);
        Truncated = false;
        var status = filter.Text("status");
        if (status is not null && status is not (StatusValid or StatusContentChanged)) return [];
        var recordType = filter.Text("recordtype") ?? filter.Text("record_type");
        var query = new SignatureQuery(sites, [.. await visibility.HiddenTypesAsync(ct)], recordType is null ? [] : [recordType], filter.From, filter.To,
            Guid.TryParse(filter.Text("signeruserid"), out var g) ? g : null, filter.Text("signername"), filter.Text("meaning"), filter.Text("level"), status, null);
        var rows = await QueryAsync(db, query, MaxRows + 1, ct);
        Truncated = rows.Count > MaxRows;
        if (Truncated) rows = rows[..MaxRows];
        return [.. rows.Select(r => new JsonObject
        {
            ["signed_at"] = SignatureCopyFiles.Utc(r.SignedAt), ["signature_id"] = r.SignatureId.ToString(), ["record_id"] = r.RecordId.ToString(), ["record_type"] = r.RecordType,
            ["site"] = r.Site, ["title"] = r.Title, ["signer_name_printed"] = r.SignerNamePrinted, ["signer_user_id"] = r.SignerUserId.ToString(), ["meaning"] = r.Meaning,
            ["level"] = r.Level, ["record_version"] = r.RecordVersion, ["current_version"] = r.CurrentVersion,
            ["status"] = r.RecordVersion == r.CurrentVersion ? StatusValid : StatusContentChanged,
        })];
    }

    /// <summary>
    /// One signature search (the screen's rows and the inspection_set's signature filter read the same query, so the copy holds exactly the
    /// screen's records). <see cref="Sites"/> null = every site; <see cref="RecordTypes"/> empty = every pack type.
    /// </summary>
    internal sealed record SignatureQuery(IReadOnlySet<Guid>? Sites, string[] HiddenTypes, string[] RecordTypes, DateOnly? From, DateOnly? To, Guid? SignerUserId, string? SignerName,
        string? Meaning, string? Level, string? Status, Guid? SiteId);

    /// <summary>
    /// The matching signatures in (signed_at, id) order, at most <paramref name="limit"/>. The date range is the site business day on which the
    /// signing was recorded: the server clock of its records.signature.signed audit row (PD20, the time of record; equal to signed_at but for
    /// the clock source), else signed_at.
    /// </summary>
    internal static async Task<List<Row>> QueryAsync(AppDbContext db, SignatureQuery q, int limit, CancellationToken ct)
    {
        var all = q.Sites is null;
        var siteIds = q.Sites?.ToArray() ?? [];
        var anyType = q.RecordTypes.Length == 0;
        var namePattern = q.SignerName is null
            ? null
            : "%" + q.SignerName.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal) + "%";
        var lo = q.From ?? DateOnly.MinValue;
        var hi = q.To ?? DateOnly.MaxValue;
        return await db.Database.SqlQuery<Row>($"""
            SELECT s.id AS "SignatureId", p.id AS "RecordId", t.code AS "RecordType", coalesce(n.name, p.site_id::text) AS "Site", p.title AS "Title",
              s.signer_name_printed AS "SignerNamePrinted", s.signer_user_id AS "SignerUserId", s.meaning AS "Meaning", s.signed_at AS "SignedAt", s.level AS "Level",
              s.record_version AS "RecordVersion", p.record_version AS "CurrentVersion", p.site_id AS "SiteId"
            FROM app.record_signature s
            JOIN app.pack_record p ON p.org_id = s.org_id AND p.id = s.pack_record_id
            JOIN rules.record_type t ON t.id = p.record_type_id
            JOIN app.site st ON st.org_id = p.org_id AND st.id = p.site_id
            LEFT JOIN app.location_node n ON n.org_id = p.org_id AND n.id = p.site_id
            LEFT JOIN LATERAL (SELECT min(e.occurred_at) AS at FROM audit.audit_event e
                               WHERE e.org_id = s.org_id AND e.entity_type = {SignatureEntity} AND e.entity_id = s.id AND e.action = {RecordSigningEvents.Signed}) rec ON true
            WHERE ({all} OR p.site_id = ANY({siteIds}))
              AND ({q.SiteId}::uuid IS NULL OR p.site_id = {q.SiteId})
              AND NOT (t.code = ANY({q.HiddenTypes}))
              AND ({anyType} OR t.code = ANY({q.RecordTypes}))
              AND (coalesce(rec.at, s.signed_at) AT TIME ZONE st.time_zone)::date BETWEEN {lo} AND {hi}
              AND ({q.SignerUserId}::uuid IS NULL OR s.signer_user_id = {q.SignerUserId})
              AND ({namePattern}::text IS NULL OR s.signer_name_printed ILIKE {namePattern}
                   OR s.signer_user_id IN (SELECT u.id FROM app.app_user u WHERE u.full_name ILIKE {namePattern}))
              AND ({q.Meaning}::text IS NULL OR s.meaning = {q.Meaning})
              AND ({q.Level}::text IS NULL OR s.level = {q.Level})
              AND ({q.Status}::text IS NULL OR ({q.Status}::text = {StatusValid}) = (s.record_version = p.record_version))
            ORDER BY s.signed_at, s.id
            LIMIT {limit}
            """).ToListAsync(ct);
    }

    /// <summary>The entity type of a record signature's audit rows (PackRecordEntityTypes.Signature).</summary>
    private const string SignatureEntity = PackRecordEntityTypes.Signature;

    internal sealed class Row
    {
        public Guid SignatureId { get; set; }
        public Guid RecordId { get; set; }
        public string RecordType { get; set; } = "";
        public string Site { get; set; } = "";
        public string? Title { get; set; }
        public string SignerNamePrinted { get; set; } = "";
        public Guid SignerUserId { get; set; }
        public string Meaning { get; set; } = "";
        public DateTimeOffset SignedAt { get; set; }
        public string Level { get; set; } = "";
        public int RecordVersion { get; set; }
        public int CurrentVersion { get; set; }
        public Guid SiteId { get; set; }
    }
}
