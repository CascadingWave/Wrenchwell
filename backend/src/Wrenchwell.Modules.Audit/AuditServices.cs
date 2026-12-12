using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Audit;

public sealed record AuditEventRow(
    Guid Id, long Seq, DateTimeOffset OccurredAt, string ActorName, string ActorKind, string? ActorRoleSnapshot, string Action, string EntityType,
    Guid EntityId, string? FieldName, string? OldValue, string? NewValue, Guid? SiteId, string Source);

public sealed record AuditEventDetail(
    Guid Id, long Seq, DateTimeOffset OccurredAt, Guid? ActorId, string ActorKind, string ActorName, string? ActorRoleSnapshot, DateTimeOffset? ClientTime,
    string? DeviceId, int? ClientClockOffsetMs, DateTimeOffset? SyncedAt, string Action, string EntityType, Guid EntityId, string? FieldName,
    string? OldValue, string? NewValue, string? Reason, Guid RequestId, string? ClientOperationKey, Guid? SessionId, string? SourceAddress, string Source,
    Guid? SiteId, string PrevHash, string RowHash, Guid? PreviousId, Guid? NextId);

public sealed record AuditQuery(
    string? Search, string? EntityType, Guid? EntityId, Guid? ActorId, string? Action, Guid? SiteId, DateOnly? From, DateOnly? To, bool SecurityOnly, int Page, int PageSize,
    SortRequest? Sort = null,
    Guid? RelatedToRecordId = null); // Run 15 R3 (REC-39): the record's events and those of its signatures, addenda, entries, links and certifications

public sealed record AuditPage(IReadOnlyList<AuditEventRow> Items, int Total, int PageNumber, int PageSize);

public sealed record SecurityReport(DateTimeOffset AsOf, DateOnly From, DateOnly To, IReadOnlyDictionary<string, int> CountsByKind,
    IReadOnlyList<SecurityDay> Days, IReadOnlyList<AuditEventRow> Events);

public sealed record SecurityDay(DateOnly Day, int FailedSignIn, int PermissionDenied, int Lockout, int AdminChange);

public sealed record SealView(Guid Id, DateOnly SealDate, long FirstSeq, long LastSeq, string HeadHash, DateTimeOffset SealedAt, DateTimeOffset? LastVerifiedAt, string? Result);

public sealed record VerificationView(Guid Id, DateTimeOffset VerifiedAt, string Result, long? BreakSeq, string? Detail, long EventsChecked);

/// <summary>Read-only audit trail (PLT-22 AC7: nothing here edits or deletes) and the security report (PLT-26).</summary>
public sealed class AuditQueryService(AppDbContext db, IClock clock, Wrenchwell.Modules.Access.Contracts.IRecordVisibility visibility, IActorContext actor,
    Wrenchwell.Modules.Access.Contracts.IAccessEvaluator access)
{
    public static readonly string[] AdminChangeActions =
        ["role.created", "role.updated", "role.retired", "role_assignment.granted", "role_assignment.revoked", "user.deactivated", "user.invited", SecurityActions.MfaReset, "configuration.created",
         // Run 9 R4 (PEN-33 spec 7): external read accounts are administrator changes
         "identity.externalaccount.created", "identity.externalaccount.extended", "identity.externalaccount.expired",
         // Run 15 R2 (REC-20, REC-25): credential requests decided by two administrators and refused signing-role grants are administrator changes
         "identity.credentialreset.requested", "identity.credentialreset.approved", "identity.credentialreset.applied", "identity.credentialreset.rejected",
         "identity.credentialreset.withdrawn", "identity.credentialreset.expired", "identity.credentialreset.refused", "identity.roleassignment.refused"];

    public async Task<AuditPage> SearchAsync(AuditQuery q, CancellationToken ct = default)
    {
        var filtered = Filter(db.Set<AuditEvent>().AsNoTracking(), q);
        // Run 15 R3 (REC-39, spec 4.6): set-based expansion to the record's related rows; the viewer's visibility below applies unchanged
        if (q.RelatedToRecordId is { } related) filtered = filtered.RelatedToPackRecord(db, related);
        var query = await VisibleAsync(filtered, ct);
        if (q.From is { } f)
        {
            var start = await StartOfAsync(f, ct);
            query = query.Where(e => e.OccurredAt >= start);
        }

        if (q.To is { } t)
        {
            var end = await StartOfAsync(t.AddDays(1), ct);
            query = query.Where(e => e.OccurredAt < end);
        }
        var size = Math.Clamp(q.PageSize, 1, 200);
        var page = Math.Max(1, q.Page);
        var total = await query.CountAsync(ct);
        // UX1 rule 9.3: sort and dir (AuditSort keys); without them the Run 1 order, newest event first
        var ordered = AuditSort.Apply(query, q.Sort) ?? query.OrderByDescending(e => e.Seq);
        var rows = await ordered.Skip((page - 1) * size).Take(size).Select(Row).ToListAsync(ct);
        return new AuditPage(await MaskAsync(rows, ct), total, page, size);
    }

    /// <summary>
    /// Run 9 R4-FIX3 (sweep a; PEN-32-AC3, D14): the fields hidden from the viewer are taken out of the old and new values of the events of a
    /// pack record and of its addenda (PackFieldMask; the stored events are unchanged). Set-based for the page (PackFieldMask.HiddenByEntityAsync).
    /// </summary>
    private async Task<List<AuditEventRow>> MaskAsync(List<AuditEventRow> rows, CancellationToken ct)
    {
        var hidden = await PackFieldMask.HiddenByEntityAsync(db, rows.Select(r => (r.EntityType, r.EntityId)), code => visibility.HiddenFieldsAsync(code, ct), ct);
        // Run 12 Gate 4 (CSE-14, Developer ruling F1060): detail_only values of an audit_reads type read "recorded, view on the record" for every reader
        var detail = await PackFieldMask.DetailOnlyByEntityAsync(db, rows.Select(r => (r.EntityType, r.EntityId)), ct);
        // Run 13 R5 FX13-3 D1, D3 (Developer rulings): for a viewer an incident type is hidden from, a link event reads the follow-up role
        // "incident" as null (PackLinkRoleMask), and a request converted to a hidden incident does not name that record
        var hiddenTypes = await visibility.HiddenTypesAsync(ct);
        var neutral = PackLinkRoleMask.Hides(hiddenTypes);
        var hiddenIncidents = neutral ? await PackLinkRoleMask.HiddenConvertedIncidentsAsync(db, rows.Select(r => (r.Action, r.NewValue)), hiddenTypes, ct) : [];
        if (hidden.Count == 0 && detail.Count == 0 && !neutral) return rows;
        return [.. rows.Select(r =>
        {
            var (oldValue, newValue) = hidden.TryGetValue(r.EntityId, out var h) ? (PackFieldMask.Mask(r.OldValue, h), PackFieldMask.Mask(r.NewValue, h)) : (r.OldValue, r.NewValue);
            if (detail.TryGetValue(r.EntityId, out var d)) (oldValue, newValue) = (PackFieldMask.Redact(oldValue, d), PackFieldMask.Redact(newValue, d));
            if (neutral) (oldValue, newValue) = (PackLinkRoleMask.Payload(oldValue), PackLinkRoleMask.Payload(newValue));
            if (r.Action == PackLinkRoleMask.ConvertedToIncident) newValue = PackLinkRoleMask.WithoutRecordId(newValue, hiddenIncidents);
            return r with { OldValue = oldValue, NewValue = newValue };
        })];
    }

    /// <summary>
    /// Run 9 R4 (PEN-32-AC4, D14): the events of a pack record whose type is hidden from the viewer are not listed (no existence oracle in the
    /// audit viewer); the organization's own administrators of the rules see the rule events as before. R4-FIX2 R4-3: nor the events of its
    /// addenda and record signatures (one query, PackAuditVisibility).
    /// </summary>
    /// <remarks>
    /// Run 12 R6 (SAF-65 AC4, F538): passing a type's visibility rule never opens another site's record: the events of a record of a rule-governed
    /// type (a record type a visible_only rule restricts) at a site outside the viewer's pack_records.view sites are left out too.
    /// </remarks>
    private async Task<IQueryable<AuditEvent>> VisibleAsync(IQueryable<AuditEvent> query, CancellationToken ct)
    {
        var hidden = await visibility.HiddenTypesAsync(ct);
        query = query.WithoutHiddenPackRecords(db, hidden.ToList());
        if (!ActorKinds.IsEvaluated(actor.ActorKind)) return query;
        var governed = await db.Set<VisibilityRule>().AsNoTracking()
            .Where(r => r.SubjectKind == "record_type" && r.Effect == "visible_only" && r.RetiredAt == null).Select(r => r.SubjectCode).Distinct().ToListAsync(ct);
        governed = [.. governed.Where(c => !hidden.Contains(c))];
        if (governed.Count == 0) return query;
        var grants = (await access.ForUserAsync(actor.ActorId, null, ct)).SitesFor("pack_records.view");
        return grants is { AllSites: true } ? query : query.WithoutGovernedPackRecordsOutside(db, governed, grants?.SiteIds ?? new HashSet<Guid>());
    }

    private static IQueryable<AuditEvent> Filter(IQueryable<AuditEvent> query, AuditQuery q)
    {
        if (!string.IsNullOrWhiteSpace(q.EntityType)) query = query.Where(e => e.EntityType == q.EntityType);
        if (q.EntityId is { } id) query = query.Where(e => e.EntityId == id);
        if (q.ActorId is { } a) query = query.Where(e => e.ActorId == a);
        if (!string.IsNullOrWhiteSpace(q.Action)) query = query.Where(e => e.Action == q.Action || e.Action.EndsWith("." + q.Action));
        if (q.SiteId is { } s) query = query.Where(e => e.SiteId == s);
        if (q.SecurityOnly) query = query.Where(e => e.Action.StartsWith(SecurityActions.Prefix));
        if (!string.IsNullOrWhiteSpace(q.Search))
        {
            var term = q.Search.Trim().ToLowerInvariant();
            query = query.Where(e => e.ActorName.ToLower().Contains(term) || e.Action.Contains(term) || e.EntityType.Contains(term));
        }

        return query;
    }

    private static readonly System.Linq.Expressions.Expression<Func<AuditEvent, AuditEventRow>> Row = e => new AuditEventRow(
        e.Id, e.Seq, e.OccurredAt, e.ActorName, e.ActorKind, e.ActorRoleSnapshot, e.Action, e.EntityType, e.EntityId, e.FieldName, e.OldValue, e.NewValue, e.SiteId, e.Source);

    public async Task<AuditEventDetail> GetAsync(Guid id, CancellationToken ct = default)
    {
        var visible = await VisibleAsync(db.Set<AuditEvent>().AsNoTracking(), ct);
        var e = await visible.SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Audit event");
        // R4-FIX2 R4-3: the neighbours are the nearest events the viewer may see (an event hidden from the viewer is never named)
        var prev = await visible.Where(x => x.Seq < e.Seq).OrderByDescending(x => x.Seq).Select(x => (Guid?)x.Id).FirstOrDefaultAsync(ct);
        var next = await visible.Where(x => x.Seq > e.Seq).OrderBy(x => x.Seq).Select(x => (Guid?)x.Id).FirstOrDefaultAsync(ct);
        // Run 13 Gate 4 (relay item 2, CS13-24; Tier 1 candidate: incident privacy): the detail is masked by the list's own rule, one row through
        // MaskAsync: the hidden fields, the detail_only values, the incident role and the converted_to_incident record id of a hidden incident
        var masked = (await MaskAsync([new AuditEventRow(e.Id, e.Seq, e.OccurredAt, e.ActorName, e.ActorKind, e.ActorRoleSnapshot, e.Action, e.EntityType, e.EntityId,
            e.FieldName, e.OldValue, e.NewValue, e.SiteId, e.Source)], ct))[0];
        var (oldValue, newValue) = (masked.OldValue, masked.NewValue);
        return new AuditEventDetail(e.Id, e.Seq, e.OccurredAt, e.ActorId, e.ActorKind, e.ActorName, e.ActorRoleSnapshot, e.ClientTime, e.DeviceId, e.ClientClockOffsetMs,
            e.SyncedAt, e.Action, e.EntityType, e.EntityId, e.FieldName, oldValue, newValue, e.Reason, e.RequestId, e.ClientOperationKey, e.SessionId,
            e.SourceAddress?.ToString(), e.Source, e.SiteId, Convert.ToHexStringLower(e.PrevHash), Convert.ToHexStringLower(e.RowHash), prev, next);
    }

    /// <summary>Counts by kind and day over a period of business dates in the organization's time zone (PLT-26 AC2).</summary>
    public async Task<SecurityReport> SecurityAsync(DateOnly from, DateOnly to, string? kind, Guid? userId, CancellationToken ct = default)
    {
        var start = await StartOfAsync(from, ct);
        var end = await StartOfAsync(to.AddDays(1), ct);
        var q = db.Set<AuditEvent>().AsNoTracking().Where(e => e.OccurredAt >= start && e.OccurredAt < end
            && (e.Action == SecurityActions.SignInFailed || e.Action == SecurityActions.AccessDenied || e.Action == SecurityActions.Lockout || AdminChangeActions.Contains(e.Action)));
        if (userId is { } u) q = q.Where(e => e.ActorId == u || e.EntityId == u);
        var events = await q.OrderByDescending(e => e.Seq).Select(Row).ToListAsync(ct);
        if (!string.IsNullOrWhiteSpace(kind)) events = events.Where(e => KindOf(e.Action) == kind).ToList();
        var dated = new List<(DateOnly Day, string Kind, AuditEventRow Row)>();
        foreach (var e in events) dated.Add((await BusinessDate.DateOfAsync(db, e.OccurredAt, ct), KindOf(e.Action), e));
        var days = dated.GroupBy(d => d.Day).OrderByDescending(g => g.Key).Select(g => new SecurityDay(g.Key,
            g.Count(x => x.Kind == "failed_sign_in"), g.Count(x => x.Kind == "permission_denied"), g.Count(x => x.Kind == "lockout"), g.Count(x => x.Kind == "admin_change"))).ToList();
        var counts = new Dictionary<string, int>
        {
            ["failed_sign_in"] = dated.Count(d => d.Kind == "failed_sign_in"),
            ["permission_denied"] = dated.Count(d => d.Kind == "permission_denied"),
            ["lockout"] = dated.Count(d => d.Kind == "lockout"),
            ["admin_change"] = dated.Count(d => d.Kind == "admin_change"),
        };
        return new SecurityReport(clock.UtcNow, from, to, counts, days, events.Take(200).ToList());
    }

    public static string KindOf(string action) => action switch
    {
        SecurityActions.SignInFailed => "failed_sign_in",
        SecurityActions.AccessDenied => "permission_denied",
        SecurityActions.Lockout => "lockout",
        _ => "admin_change",
    };

    private async Task<DateTimeOffset> StartOfAsync(DateOnly day, CancellationToken ct)
    {
        var org = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        // the date travels as text and is read as a local timestamp in the organization's zone (no DateTime Kind games)
        var dt = day.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        return await db.Database.SqlQuery<DateTimeOffset>(
            $"SELECT ({dt}::date::timestamp AT TIME ZONE o.default_time_zone) AS \"Value\" FROM platform.organization o WHERE o.id = {org}").SingleAsync(ct);
    }
}

/// <summary>
/// Daily seals and chain verification (PDM section 6, PLT-22 AC4). Seals are per business day of the organization;
/// verification recomputes every row hash in sequence and checks every seal's head hash.
/// </summary>
public sealed class AuditChainService(AppDbContext db, IClock clock) : IAuditChain
{
    async Task<ChainCheck> IAuditChain.VerifyAsync(CancellationToken ct)
    {
        var v = await VerifyAsync(ct);
        return new ChainCheck(v.Id, v.Result, v.BreakSeq, v.Detail);
    }

    /// <summary>
    /// Seals every closed business day since the last seal that has events. Returns the number of seals written.
    /// L-DD1: a day that already has a seal is skipped and never changed (seals are immutable); before Run 2 a verify
    /// could seal a day that was still open, and sealing the rest of that day then hit uq_audit_chain_seal_day.
    /// </summary>
    public async Task<int> SealAsync(CancellationToken ct = default)
    {
        var orgId = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var today = await BusinessDate.DateOfAsync(db, clock.UtcNow, ct); // L-DD1: the injected clock decides which days are closed
        var lastSeal = await db.Set<AuditChainSeal>().OrderByDescending(s => s.LastSeq).FirstOrDefaultAsync(ct);
        var sealedDays = (await db.Set<AuditChainSeal>().Select(s => s.SealDate).ToListAsync(ct)).ToHashSet();
        var fromSeq = (lastSeal?.LastSeq ?? 0) + 1;
        var rows = await db.Set<AuditEvent>().AsNoTracking().Where(e => e.Seq >= fromSeq).OrderBy(e => e.Seq)
            .Select(e => new { e.Seq, e.OccurredAt, e.RowHash }).ToListAsync(ct);
        var written = 0;
        var byDay = new List<(DateOnly Day, long First, long Last, byte[] Head)>();
        foreach (var r in rows)
        {
            var day = await BusinessDate.DateOfAsync(db, r.OccurredAt, ct);
            // Run 13 R4 (F1284, RS tamper resistance): seals follow the sequence, so a day never goes backwards: an event whose occurred_at
            // falls on an earlier day than the event before it (clock skew, a back-dated clock) joins the current day's range. Before, the
            // earlier day started a second group and the second seal of that day hit uq_audit_chain_seal_day (the check answered 409)
            if (byDay.Count > 0 && day < byDay[^1].Day) day = byDay[^1].Day;
            if (day >= today) break; // only closed days are sealed
            if (byDay.Count > 0 && byDay[^1].Day == day) byDay[^1] = (day, byDay[^1].First, r.Seq, r.RowHash);
            else byDay.Add((day, r.Seq, r.Seq, r.RowHash));
        }

        // CSE-R2-04: a day that already has a seal (a legacy early seal written while it was open) never gets a second one;
        // its later events go into the next closed day's seal, so the seal ranges stay contiguous and cover every event
        long? carriedFirst = null;
        foreach (var d in byDay)
        {
            if (sealedDays.Contains(d.Day))
            {
                carriedFirst ??= d.First;
                continue;
            }

            db.Add(new AuditChainSeal { OrgId = orgId, Id = Ids.New(), SealDate = d.Day, FirstSeq = carriedFirst ?? d.First, LastSeq = d.Last, HeadHash = d.Head, SealedAt = clock.UtcNow });
            carriedFirst = null;
            written++;
        }

        await db.SaveChangesAsync(ct);
        return written;
    }

    /// <summary>
    /// Recomputes the chain from seq 1 and checks each seal. Writes a verification row against the latest seal (sealing
    /// the current head first when no seal exists yet) and returns it. A break names the first bad position.
    /// </summary>
    public async Task<VerificationView> VerifyAsync(CancellationToken ct = default)
    {
        var orgId = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        long? breakSeq = null;
        string? detail = null;
        var prev = new byte[32];
        long expected = 1, checkedCount = 0;
        var seals = await db.Set<AuditChainSeal>().AsNoTracking().OrderBy(s => s.LastSeq).ToListAsync(ct);
        var heads = seals.ToDictionary(s => s.LastSeq, s => s.HeadHash);
        const int batch = 5000;
        while (breakSeq is null)
        {
            var chunk = await db.Set<AuditEvent>().AsNoTracking().Where(e => e.Seq >= expected).OrderBy(e => e.Seq).Take(batch).ToListAsync(ct);
            if (chunk.Count == 0) break;
            foreach (var e in chunk)
            {
                checkedCount++;
                if (e.Seq != expected) { breakSeq = expected; detail = $"Sequence gap: expected {expected}, found {e.Seq}."; break; }
                if (!e.PrevHash.AsSpan().SequenceEqual(prev)) { breakSeq = e.Seq; detail = "Previous-hash link does not match the preceding row."; break; }
                var recomputed = AuditWriter.ComputeRowHash(e);
                if (!recomputed.AsSpan().SequenceEqual(e.RowHash)) { breakSeq = e.Seq; detail = "Row content does not match its hash."; break; }
                if (heads.TryGetValue(e.Seq, out var head) && !head.AsSpan().SequenceEqual(e.RowHash)) { breakSeq = e.Seq; detail = "Sealed head hash does not match the row."; break; }
                prev = e.RowHash;
                expected++;
            }
        }

        if (breakSeq is null && seals.Count > 0 && seals[^1].LastSeq >= expected)
        {
            breakSeq = expected;
            detail = $"Sealed events up to {seals[^1].LastSeq} are missing from position {expected}.";
        }

        // CSE-R2-04: the seals must cover the chain without a gap (each seal starts right after the previous one ends)
        for (var i = 0; breakSeq is null && i < seals.Count; i++)
        {
            var start = i == 0 ? 1 : seals[i - 1].LastSeq + 1;
            if (seals[i].FirstSeq > start)
            {
                breakSeq = start;
                detail = $"Events {start} to {seals[i].FirstSeq - 1} are not covered by any seal.";
            }
        }

        // L-DD1 (Orchestrator ruling): verify never seals a day that is not closed. Closed days are sealed first (the
        // same SealAsync as the daily job); the verification is recorded against the latest seal. With no closed day
        // yet, the chain is recomputed and the result answered, but nothing is written (there is no seal to anchor on).
        if (breakSeq is null && await SealAsync(ct) > 0)
        {
            seals = await db.Set<AuditChainSeal>().AsNoTracking().OrderBy(s => s.LastSeq).ToListAsync(ct);
        }

        var seal = seals.LastOrDefault();
        if (seal is null)
        {
            var noAnchor = breakSeq is null
                ? (checkedCount == 0 ? "No audit events yet." : $"{checkedCount} events recomputed: intact. No business day has closed yet, so nothing was sealed or recorded.")
                : detail;
            return new VerificationView(Guid.Empty, clock.UtcNow, breakSeq is null ? "intact" : "break_found", breakSeq, noAnchor, checkedCount);
        }

        var v = new AuditChainVerification
        {
            OrgId = orgId, Id = Ids.New(), SealId = seal.Id, VerifiedAt = clock.UtcNow, Result = breakSeq is null ? "intact" : "break_found",
            BreakSeq = breakSeq, Detail = detail ?? $"{checkedCount} events recomputed; {seals.Count} seals checked.",
        };
        db.Add(v);
        await db.SaveChangesAsync(ct);
        return new VerificationView(v.Id, v.VerifiedAt, v.Result, v.BreakSeq, v.Detail, checkedCount);
    }

    public async Task<IReadOnlyList<SealView>> SealsAsync(DateOnly? from, DateOnly? to, string? result, CancellationToken ct = default)
    {
        var q = db.Set<AuditChainSeal>().AsNoTracking();
        if (from is { } f) q = q.Where(s => s.SealDate >= f);
        if (to is { } t) q = q.Where(s => s.SealDate <= t);
        var seals = await q.OrderByDescending(s => s.SealDate).ToListAsync(ct);
        var latest = await db.Set<AuditChainVerification>().AsNoTracking().OrderByDescending(v => v.VerifiedAt).FirstOrDefaultAsync(ct);
        var views = seals.Select(s => new SealView(s.Id, s.SealDate, s.FirstSeq, s.LastSeq, Convert.ToHexStringLower(s.HeadHash), s.SealedAt,
            latest?.VerifiedAt, latest is null ? null : latest.Result == "intact" || (latest.BreakSeq ?? long.MaxValue) > s.LastSeq ? "intact" : "break_found")).ToList();
        if (!string.IsNullOrWhiteSpace(result)) views = views.Where(v => v.Result == result).ToList();
        return views;
    }

    public async Task<VerificationView?> LatestVerificationAsync(CancellationToken ct = default) =>
        await db.Set<AuditChainVerification>().AsNoTracking().OrderByDescending(v => v.VerifiedAt)
            .Select(v => new VerificationView(v.Id, v.VerifiedAt, v.Result, v.BreakSeq, v.Detail, 0)).FirstOrDefaultAsync(ct);

    public static string Json(object o) => JsonSerializer.Serialize(o);
}

/// <summary>UX1 (contract E): the audit trail's sortable columns, by the list item's JSON field names.</summary>
internal static class AuditSort
{
    private static readonly SortMap<AuditEvent> Map = SortMap<AuditEvent>.By(e => e.Seq)
        .Key("seq", e => e.Seq).Key("occurredAt", e => e.OccurredAt).Key("actorName", e => e.ActorName)
        .Key("action", e => e.Action).Key("entityType", e => e.EntityType).Key("source", e => e.Source);

    public static IOrderedQueryable<AuditEvent>? Apply(IQueryable<AuditEvent> q, SortRequest? sort) => Map.Apply(q, sort);
}
