using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Assets.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Assets;

/// <summary>
/// Documents on the timeline (AST-25, LDM L17 "adding a document and a revision are timeline events"): one event per
/// revision (revision 1 is "added") and one when a document is archived. The location at the time is the asset's
/// location then (derived from its completed transfers).
/// </summary>
public sealed class DocumentTimelineSource(AppDbContext db) : SqlTimelineSource(db)
{
    public override string EventType => TimelineEventTypes.Document;

    public override async Task<IReadOnlyList<TimelineEvent>> ReadAsync(TimelineScope s, int take, CancellationToken ct = default)
    {
        var revAt = LocationAt("d.asset_id", "r.created_at");
        var arcAt = LocationAt("d.asset_id", "d.archived_at");
        var sql = $"""
            SELECT * FROM (
              SELECT r.id AS "Id", d.asset_id AS "SubjectId", r.created_at AS "At", r.created_at AS "RecordedAt", r.created_by AS "ActorId", NULL::text AS "ActorName",
                     ({revAt}) AS "LocationAt", d.title AS "A", r.revision_no::text AS "B", r.revision_note AS "C"
              FROM app.document_revision r JOIN app.document d ON d.org_id = r.org_id AND d.id = r.document_id
              WHERE r.org_id = @org AND d.asset_id IS NOT NULL AND {AssetScope(s, "d.asset_id", revAt)} AND {SiteScope(revAt)} AND {Range("r.created_at")}
              UNION ALL
              SELECT d.id, d.asset_id, d.archived_at, d.updated_at, d.updated_by, NULL::text, ({arcAt}), d.title, 'archived', NULL::text
              FROM app.document d
              WHERE d.org_id = @org AND d.status = 'archived' AND d.asset_id IS NOT NULL AND {AssetScope(s, "d.asset_id", arcAt)} AND {SiteScope(arcAt)} AND {Range("d.archived_at")}
            ) x ORDER BY x."At" DESC, x."RecordedAt" DESC LIMIT @take
            """;
        return (await QueryAsync(sql, s, take, ct)).Select(r => new TimelineEvent(EventType, r.At, r.RecordedAt, r.ActorId, null,
            r.B == "archived" ? $"Document {r.A} archived"
            : r.B == "1" ? $"Document {r.A} added"
            : $"Document {r.A} revised to revision {r.B}{(r.C is null ? string.Empty : $" ({r.C})")}",
            r.B == "archived" ? $"document:{r.Id}" : $"document_revision:{r.Id}", r.LocationAt, r.SubjectId)).ToList();
    }
}

/// <summary>Warranties on the timeline (AST-25): one event when a warranty is recorded.</summary>
public sealed class WarrantyTimelineSource(AppDbContext db) : SqlTimelineSource(db)
{
    public override string EventType => TimelineEventTypes.Warranty;

    public override async Task<IReadOnlyList<TimelineEvent>> ReadAsync(TimelineScope s, int take, CancellationToken ct = default)
    {
        var at = LocationAt("w.asset_id", "w.created_at");
        var sql = $"""
            SELECT w.id AS "Id", w.asset_id AS "SubjectId", w.created_at AS "At", w.created_at AS "RecordedAt", w.created_by AS "ActorId", NULL::text AS "ActorName",
                   ({at}) AS "LocationAt", w.provider AS "A", to_char(w.start_date, 'YYYY-MM-DD') AS "B", to_char(w.end_date, 'YYYY-MM-DD') AS "C"
            FROM app.warranty w
            WHERE w.org_id = @org AND {AssetScope(s, "w.asset_id", at)} AND {SiteScope(at)} AND {Range("w.created_at")}
            ORDER BY w.created_at DESC LIMIT @take
            """;
        return (await QueryAsync(sql, s, take, ct)).Select(r => new TimelineEvent(EventType, r.At, r.RecordedAt, r.ActorId, null,
            $"Warranty from {r.A} recorded ({r.B} to {r.C})", $"warranty:{r.Id}", r.LocationAt, r.SubjectId)).ToList();
    }
}

/// <summary>Run 2 AST-30: custody check-outs and check-ins on the asset timeline (spec section 8, custody panel).</summary>
public sealed class CustodyTimelineSource(AppDbContext db, AssetAccess access) : SqlTimelineSource(db)
{
    public override string EventType => TimelineEventTypes.Custody;

    public override async Task<IReadOnlyList<TimelineEvent>> ReadAsync(TimelineScope s, int take, CancellationToken ct = default)
    {
        var at = LocationAt("c.asset_id", "c.checked_out_at");
        var sql = $"""
            SELECT c.id AS "Id", c.asset_id AS "SubjectId", c.checked_out_at AS "At", c.created_at AS "RecordedAt", c.checked_out_by AS "ActorId", NULL::text AS "ActorName",
                   ({at}) AS "LocationAt", u.full_name || '|' || c.site_id::text AS "A", c.condition_out AS "B",
                   CASE WHEN c.status = 'returned' THEN to_char(c.checked_in_at AT TIME ZONE 'UTC', 'YYYY-MM-DD HH24:MI') || ' UTC, ' || c.condition_in ELSE NULL END AS "C"
            FROM app.custody_record c JOIN app.app_user u ON u.org_id = c.org_id AND u.id = c.holder_user_id
            WHERE c.org_id = @org AND {AssetScope(s, "c.asset_id", at)} AND {SiteScope(at)} AND {Range("c.checked_out_at")}
            ORDER BY c.checked_out_at DESC LIMIT @take
            """;
        // CR-02 (spec 4.7): the holder is named only where the viewer holds custody.view at the record's site
        var custodySites = await access.SitesAsync(Areas.Custody, Actions.View, ct);
        return (await QueryAsync(sql, s, take, ct)).Select(r =>
        {
            var parts = (r.A ?? string.Empty).Split('|');
            var named = parts.Length == 2 && Guid.TryParse(parts[1], out var site) && (custodySites is null || custodySites.Contains(site));
            var who = named ? $"Checked out to {parts[0]}" : "Checked out";
            return new TimelineEvent(EventType, r.At, r.RecordedAt, r.ActorId, null,
                r.C is null ? $"{who} (condition {r.B})" : $"{who} (condition {r.B}); checked in {r.C}", $"custody:{r.Id}", r.LocationAt, r.SubjectId);
        }).ToList();
    }
}


/// <summary>
/// Run 9 R3 (PEN-28-AC1): certifications of an asset on its timeline (one event per certification, its outcome and type; a correction is its
/// own event). The location at the time is the asset's location then; the viewer's site scope applies through the certification's site.
/// </summary>
/// <remarks>Run 9 Gate 4 V8: an external account (sign-only or external read) reads none of the organization's certifications: no entry for it.</remarks>
public sealed class CertificationTimelineSource(AppDbContext db, IActorContext actor) : SqlTimelineSource(db)
{
    private readonly AppDbContext _db = db;

    public override string EventType => TimelineEventTypes.Certification;

    public override async Task<IReadOnlyList<TimelineEvent>> ReadAsync(TimelineScope s, int take, CancellationToken ct = default)
    {
        if (actor.ActorKind == ActorKind.User
            && await _db.Set<Wrenchwell.Data.Entities.ExternalAccount>().AsNoTracking().AnyAsync(a => a.UserId == actor.ActorId, ct)) return [];
        var locAt = LocationAt("c.subject_id", "c.certified_at");
        var sql = $"""
            SELECT c.id AS "Id", c.subject_id AS "SubjectId", c.certified_at AS "At", c.created_at AS "RecordedAt", c.certifier_user_id AS "ActorId", NULL::text AS "ActorName",
                   ({locAt}) AS "LocationAt", coalesce(v.label, c.certification_type_code) AS "A", c.outcome AS "B", c.reason AS "C"
            FROM app.certification c
            LEFT JOIN app.config_list_value v ON v.org_id = c.org_id AND v.id = c.certification_type_id
            WHERE c.org_id = @org AND c.subject_type = 'asset' AND {AssetScope(s, "c.subject_id", locAt)} AND (@allsites OR c.site_id = ANY(@sites)) AND {Range("c.certified_at")}
            ORDER BY c.certified_at DESC, c.created_at DESC LIMIT @take
            """;
        return (await QueryAsync(sql, s, take, ct)).Select(r => new TimelineEvent(EventType, r.At, r.RecordedAt, r.ActorId, null,
            $"{r.A}: {(r.B ?? string.Empty).Replace('_', ' ')}{(r.C is null ? string.Empty : $" ({r.C})")}", $"certification:{r.Id}", r.LocationAt, r.SubjectId)).ToList();
    }
}
