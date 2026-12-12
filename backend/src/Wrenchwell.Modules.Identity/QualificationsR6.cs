using Microsoft.EntityFrameworkCore;
using Npgsql;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Identity.Contracts;
using Wrenchwell.SharedKernel;
using V6 = Wrenchwell.Data.Entities.Run14RefrigerantR6Values;

namespace Wrenchwell.Modules.Identity;

/// <summary>
/// Run 14 R6 (REF-59, REF-61; Functional Spec Refrigerant R6 sections 1.1 items 1 to 4, 7, 10; 2.2, 2.5, 3.4, 4.1, 5; M246 to M250): the
/// certification chain of a qualification. Suspend and reinstate (a person's audited act, effective from the start of a site-local day,
/// never in the future, never before the latest history row; F1452: these date rules are service rules on the application clock), the
/// append-only status history written with every add, update, suspend, reinstate and revoke in the same transaction as the change and its
/// audit row, person-only types (a non-person actor refused 403 with identity.qualification.refused in its own unit), the K4 ended_on window
/// and the any-of group check. Generic: no pack code or type name.
/// </summary>
public sealed partial class QualificationService
{
    private const int ReasonMin = V6.ReasonMin;
    private const int ReasonMax = V6.ReasonMax;

    /// <summary>The display name of a group (its member names), also the TypeName of its warning.</summary>
    public static string GroupName(RequirementGroup g) => string.Join(", ", g.MemberNames);

    // ---------------------------------------------------------------------------------------------- suspend and reinstate

    /// <summary>REF-59-AC2 to AC6: valid to suspended (409 qualification_status_conflict from any other status), a person only, reason 10 to 500.</summary>
    public async Task<QualificationView> SuspendAsync(Guid id, QualificationStatusChange req, CancellationToken ct = default) =>
        await ChangeStatusAsync(id, req, QualificationStatus.Valid, QualificationStatus.Suspended, V6.ChangeSuspended, IdentityR6Events.QualificationSuspended, ct);

    /// <summary>REF-59-AC2: suspended to valid; effective not before the suspension (the latest history row).</summary>
    public async Task<QualificationView> ReinstateAsync(Guid id, QualificationStatusChange req, CancellationToken ct = default) =>
        await ChangeStatusAsync(id, req, QualificationStatus.Suspended, QualificationStatus.Valid, V6.ChangeReinstated, IdentityR6Events.QualificationReinstated, ct);

    private async Task<QualificationView> ChangeStatusAsync(Guid id, QualificationStatusChange req, string from, string to, string kind, string auditEvent, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(req);
        var action = kind == V6.ChangeSuspended ? "suspend_qualification" : "reinstate_qualification";
        // F1430 (= F1105): a non-person actor meets the guard first (403); a person through a refused source meets visibility first
        if (actor.ActorKind != ActorKind.User) await RefusePersonOnlyAsync(id, null, action, ct);
        await LockAsync(id, ct);
        var q = await db.Set<Qualification>().SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Qualification");
        await EnsureHolderInScopeAsync(q.UserId, ct);
        await RefusePersonOnlyAsync(q.Id, q.QualificationTypeId, action, ct);
        if (q.Status != from)
            throw new CodedException(409, IdentityR6Codes.StatusConflict, $"This qualification is {q.Status}; it can be {(kind == V6.ChangeSuspended ? "suspended only while active" : "reinstated only while suspended")}.");
        var reason = StatusReason(req.Reason);
        var today = await HolderTodayAsync(q.UserId, ct);
        var effective = req.EffectiveOn ?? today;
        await EnsureEffectiveAsync(q.Id, effective, today, ct);
        var type = await db.Set<QualificationType>().AsNoTracking().SingleAsync(t => t.Id == q.QualificationTypeId, ct);
        var before = q.Status;
        q.Status = to;
        await SaveStatusAsync(ct);
        var history = await WriteHistoryAsync(q, kind, to == QualificationStatus.Suspended ? V6.HistorySuspended : V6.HistoryValid, effective, reason, ct);
        await audit.WriteAsync(new AuditEntry(auditEvent, EntityType, q.Id, new { status = before },
            new { status = to, effective_on = effective, history_id = history.Id, type = type.Name, user_id = q.UserId, entered_later = effective < today }, reason, null, "status"), ct);
        return await GetAsync(q.Id, ct);
    }

    /// <summary>The status-history rows of a qualification, oldest first (by effective day, then by sequence). 404 for an unknown or unseen one.</summary>
    public async Task<IReadOnlyList<QualificationStatusHistoryView>> StatusHistoryAsync(Guid id, CancellationToken ct = default)
    {
        var q = await db.Set<Qualification>().AsNoTracking().Where(x => x.Id == id).Select(x => new { x.Id, x.UserId }).SingleOrDefaultAsync(ct) ?? throw new NotFoundException("Qualification");
        await EnsureHolderInScopeAsync(q.UserId, ct);
        var rows = await (from h in db.Set<QualificationStatusHistory>().AsNoTracking()
                          join u in db.Set<AppUser>().AsNoTracking() on h.RecordedBy equals u.Id into us
                          from u in us.DefaultIfEmpty()
                          where h.QualificationId == id
                          orderby h.EffectiveOn, h.Seq
                          select new { H = h, Name = u == null ? null : u.FullName }).ToListAsync(ct);
        var dates = await RecordedDatesAsync(q.UserId, rows.Select(r => r.H.RecordedAt).ToList(), ct);
        return [.. rows.Select((r, i) => new QualificationStatusHistoryView(r.H.Id, r.H.ChangeKind, r.H.Status, r.H.CertificateNumber, r.H.Issuer, r.H.IssuedOn, r.H.ExpiresOn,
            r.H.EffectiveOn, r.H.RecordedAt, r.H.RecordedBy, r.Name, r.H.Reason, r.H.ChangeKind != V6.ChangeBackfilled && dates[i] > r.H.EffectiveOn, r.H.ChangeKind == V6.ChangeBackfilled))];
    }

    /// <summary>
    /// Spec 6: GET /users/{id}/certification-as-at: the stamp JSON a record occurring on <paramref name="on"/> at <paramref name="siteId"/> would
    /// carry (the same stamper). Writes nothing and no audit row. An unknown, foreign or unseen person, or an unknown site, is the unknown 404.
    /// </summary>
    public async Task<string> CertificationAsAtAsync(Guid userId, DateOnly? on, Guid? siteId, CancellationToken ct = default)
    {
        if (!await db.Set<AppUser>().AsNoTracking().AnyAsync(u => u.Id == userId && u.Id != SystemActor.Id, ct)) throw new NotFoundException("User");
        try
        {
            await EnsureHolderInScopeAsync(userId, ct);
        }
        catch (NotFoundException)
        {
            throw new NotFoundException("User");
        }

        if (on is not { } day) throw new ValidationException("on", "Give the date (yyyy-MM-dd).");
        // Run 13b R4 (FX13b-3): a site the caller cannot see is the same 404 as an unknown one (no existence leak)
        if (siteId is not { } site || !await db.Set<Site>().AsNoTracking().AnyAsync(s => s.Id == site, ct) || !await SeesSiteAsync(site, ct)) throw new NotFoundException("User");
        var stamp = await new PerformerQualificationStamper(db, clock).StampAsync(
            new CertificationStampRequest(userId, null, clock.UtcNow, site, "as_at_preview", AsOfDate: day), ct);
        return stamp.Json;
    }

    // ---------------------------------------------------------------------------------------------- group check (REF-61, REF-62)

    /// <summary>
    /// Spec 5: an any-of group is satisfied when any member type is held today (<see cref="QualificationStatus.Holds"/>); otherwise one warning
    /// naming the members, status group_suspended, group_expired, group_revoked or group_missing in that precedence. Never a block here.
    /// </summary>
    public async Task<IReadOnlyList<QualificationWarning>> CheckGroupsAsync(Guid userId, IReadOnlyList<RequirementGroup> groups, CancellationToken ct = default)
    {
        if (groups.Count == 0) return [];
        var (today, window) = await WindowAsync(ct);
        var rows = await RecordsQuery().Where(r => r.Q.UserId == userId && r.Q.ScopeKind == null).ToListAsync(ct);
        var views = rows.Select(r => View(r.Q, r.TypeName, r.VerifiedByName, today, window)).ToList();
        var warnings = new List<QualificationWarning>();
        foreach (var g in groups)
        {
            var mine = views.Where(v => g.MemberTypeIds.Contains(v.QualificationTypeId)).ToList();
            if (mine.Any(v => QualificationStatus.Holds(v.Status, v.EndedOn, v.ExpiresOn, today))) continue;
            var status = mine.Any(v => v.Status == QualificationStatus.Suspended) ? RequirementGroupStatuses.Suspended
                : mine.Any(v => v.Status is QualificationStatus.Expired or QualificationScopes.Ended) ? RequirementGroupStatuses.Expired
                : mine.Any(v => v.Status == QualificationStatus.Revoked) ? RequirementGroupStatuses.Revoked
                : RequirementGroupStatuses.Missing;
            var word = status switch
            {
                RequirementGroupStatuses.Suspended => " (suspended)",
                RequirementGroupStatuses.Expired => " (expired)",
                RequirementGroupStatuses.Revoked => " (revoked)",
                _ => string.Empty,
            };
            warnings.Add(new QualificationWarning(userId, null, GroupName(g), status, null, $"No active qualification of any of: {GroupName(g)} on record{word}."));
        }

        return warnings;
    }

    // ---------------------------------------------------------------------------------------------- shared rules

    /// <summary>Spec 4.1, Q-R6-5: a non-person actor on a person-only act (a person-only type, or <paramref name="typeId"/> null: always) is refused 403 with its own refusal row.</summary>
    private async Task RefusePersonOnlyAsync(Guid subjectId, Guid? typeId, string action, CancellationToken ct)
    {
        if (RegulatedActorGuard.IsAllowed(actor.ActorKind, actor.Source)) return;
        if (typeId is { } t && !await db.Set<QualificationType>().AsNoTracking().AnyAsync(x => x.Id == t && x.PersonOnly, ct)) return;
        await refusals.WriteAsync(new AuditEntry(IdentityR6Events.QualificationRefused, EntityType, subjectId, null,
            new
            {
                actor_kind = ActorKinds.ToDb(actor.ActorKind), source = actor.Source, action, subject_kind = RegulatedSubjects.Certification, qualification_type_id = typeId,
                reason = "human_only", code = RegulatedActorGuard.Code,
            }), ct);
        RegulatedActorGuard.Ensure(actor.ActorKind, actor.Source);
    }

    /// <summary>The row lock of a status change (two administrators at once: the second sees the first one's status, 409).</summary>
    private async Task LockAsync(Guid id, CancellationToken ct) =>
        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM app.qualification WHERE id = {id} FOR UPDATE", ct);

    /// <summary>M246's transition trigger (WW001) as the 409 of spec 4.1.</summary>
    private async Task SaveStatusAsync(CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: "WW001" })
        {
            throw new CodedException(409, IdentityR6Codes.StatusConflict, "This qualification's status cannot change that way.");
        }

    }

    private static string StatusReason(string? reason)
    {
        var r = reason?.Trim();
        if (r is null || r.Length < ReasonMin || r.Length > ReasonMax)
        {
            throw new CodedException(422, IdentityR6Codes.ReasonInvalid, $"Give a reason of {ReasonMin} to {ReasonMax} characters.",
                new Dictionary<string, object?> { ["errors"] = new Dictionary<string, string[]> { ["reason"] = [$"Give a reason of {ReasonMin} to {ReasonMax} characters."] } });
        }

        return r;
    }

    /// <summary>F1452: not after the holder's site-local today (application clock); not before the latest history row (the history stays in order).</summary>
    private async Task EnsureEffectiveAsync(Guid qualificationId, DateOnly effective, DateOnly today, CancellationToken ct)
    {
        if (effective > today)
        {
            throw new CodedException(422, IdentityR6Codes.EffectiveInFuture, "The effective date cannot be in the future.",
                new Dictionary<string, object?> { ["errors"] = new Dictionary<string, string[]> { ["effectiveOn"] = ["The effective date cannot be in the future."] } });
        }

        var latest = await db.Set<QualificationStatusHistory>().AsNoTracking().Where(h => h.QualificationId == qualificationId).MaxAsync(h => (DateOnly?)h.EffectiveOn, ct);
        if (latest is { } l && effective < l)
        {
            throw new CodedException(422, IdentityR6Codes.EffectiveBeforeHistory, $"The effective date cannot be before {l:yyyy-MM-dd}, the latest change on record.",
                new Dictionary<string, object?> { ["errors"] = new Dictionary<string, string[]> { ["effectiveOn"] = [$"Give {l:yyyy-MM-dd} or later."] } });
        }
    }

    /// <summary>The holder's site-local today: the zone of their primary site, else the organization's (H26 fork: the backfill used the same).</summary>
    private async Task<DateOnly> HolderTodayAsync(Guid userId, CancellationToken ct)
    {
        var site = await db.Set<AppUser>().AsNoTracking().Where(u => u.Id == userId).Select(u => u.PrimarySiteId).SingleOrDefaultAsync(ct);
        return site is { } s ? await R5Reads.LocalDateAsync(db, s, clock.UtcNow, ct) : await BusinessDate.DateOfAsync(db, clock.UtcNow, ct);
    }

    private async Task<List<DateOnly>> RecordedDatesAsync(Guid userId, IReadOnlyList<DateTimeOffset> instants, CancellationToken ct)
    {
        var site = await db.Set<AppUser>().AsNoTracking().Where(u => u.Id == userId).Select(u => u.PrimarySiteId).SingleOrDefaultAsync(ct);
        var result = new List<DateOnly>(instants.Count);
        foreach (var i in instants) result.Add(site is { } s ? await R5Reads.LocalDateAsync(db, s, i, ct) : await BusinessDate.DateOfAsync(db, i, ct));
        return result;
    }

    /// <summary>K4 (spec 3.4): ended_on in [issued_on, holder's today plus one day]; outside is 422 ended_on_out_of_range (validation, not audited).</summary>
    private async Task EnsureEndedWindowAsync(Qualification q, DateOnly endedOn, CancellationToken ct)
    {
        var today = await HolderTodayAsync(q.UserId, ct);
        if ((q.IssuedOn is { } issued && endedOn < issued) || endedOn > today.AddDays(1))
        {
            var text = q.IssuedOn is { } i && endedOn < i ? "The ended date cannot be before the issue date." : "The ended date cannot be later than tomorrow.";
            throw new CodedException(422, IdentityR6Codes.EndedOutOfRange, text,
                new Dictionary<string, object?>
                {
                    // the Run 9 code of the same refusal, kept for readers of the earlier answer (PEN-29-AC4)
                    ["detailCode"] = q.IssuedOn is { } j && endedOn < j ? IdentityR4Codes.EndedBeforeIssued : null,
                    ["errors"] = new Dictionary<string, string[]> { ["endedOn"] = [text] },
                });
        }
    }

    /// <summary>One append-only history row in the change's transaction (recorded_at is the database clock, set by the M248 trigger).</summary>
    private async Task<QualificationStatusHistory> WriteHistoryAsync(Qualification q, string kind, string status, DateOnly effective, string? reason, CancellationToken ct)
    {
        var h = new QualificationStatusHistory
        {
            OrgId = q.OrgId, Id = Ids.New(), QualificationId = q.Id, UserId = q.UserId, QualificationTypeId = q.QualificationTypeId, ChangeKind = kind, Status = status,
            CertificateNumber = q.CertificateNumber, Issuer = q.Issuer, IssuedOn = q.IssuedOn, ExpiresOn = q.ExpiresOn, EffectiveOn = effective,
            Reason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim(), RecordedBy = actor.ActorId,
        };
        db.Add(h);
        await db.SaveChangesAsync(ct);
        db.Entry(h).State = EntityState.Detached; // append-only: never tracked for a later save (the audit columns would make it an UPDATE, refused WW001)
        return h;
    }

    /// <summary>The history status of a stored status (expiry is computed from the dates, never stored in the history).</summary>
    private static string HistoryStatusOf(string stored) => stored switch
    {
        QualificationStatus.Suspended => V6.HistorySuspended,
        QualificationStatus.Revoked => V6.HistoryRevoked,
        _ => V6.HistoryValid,
    };
}
