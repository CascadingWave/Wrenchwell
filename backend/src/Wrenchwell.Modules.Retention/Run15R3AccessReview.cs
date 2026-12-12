using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Config.Contracts;
using Wrenchwell.Modules.Identity.Contracts;
using Wrenchwell.Modules.Notifications.Contracts;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Retention;

/// <summary>
/// Run 15 R3 (REC-35, RC2, RC22; spec Pack D R3 4.4): the periodic access review. The review is a regulated pack record (record type
/// access_review of the regulated_records content), so a PERSON starts it (POST /access-reviews, users.administer; an automation rule or a job is
/// refused 403 regulated_action_person_only): the record of the due cycle is created once (source_ref access_review:&lt;due_on&gt;; a replay or a
/// second administrator gets the same record) with the snapshot written as entries in the starter's request: reviewed_person per holder of a
/// signing permission, deactivated_person per person deactivated since the previous closed review, flagged_event per sole-administrator
/// credential request and lapsed authenticator check since then. The Worker only sends the due notice (access_review.due, once per cycle). The due
/// date is the last closed review's cycle_due_on plus the interval, the first cycle the approved setting's effective date plus the interval
/// (regulated_records.access_review_interval_days, F1649; 0 = not set). The reviewer fills changes_made (certify field) and signs slot 1 (review).
/// </summary>
public sealed class AccessReviewService(AppDbContext db, IActorContext actor, IAuditWriter audit, IRefusalAudit refusals, IClock clock, IKeyedPackRecords keyed, RegulatedRecordsPack pack,
    INotifier notifier)
{
    public const string RecordType = "access_review";
    public const string SourcePrefix = "access_review:";
    public const string KindReviewed = "reviewed_person";
    public const string KindDeactivated = "deactivated_person";
    public const string KindFlagged = "flagged_event";
    public const string EntryStatus = "recorded";
    private const int HoldersCap = 1000; // spec Pack D R3 4.4: a snapshot larger than this is refused (422 review_too_large), nothing written

    public const string StateNotSet = "not_set";
    public const string StateUpcoming = "upcoming";
    public const string StateDue = "due";
    public const string StateOverdue = "overdue";

    private sealed record Cycle(int Interval, DateOnly? DueOn, DateTimeOffset? LastClosedAt, DateTimeOffset Since, Guid? PreviousId);

    public async Task<AccessReviewDueView> DueAsync(CancellationToken ct = default)
    {
        var cycle = await CycleAsync(ct);
        if (cycle.DueOn is not { } due) return new AccessReviewDueView(null, StateNotSet, cycle.LastClosedAt, null);
        var today = await BusinessDate.DateOfAsync(db, clock.UtcNow, ct);
        var open = await keyed.FindAsync(RecordType, SourcePrefix + Day(due), ct);
        return new AccessReviewDueView(due, State(due, today), cycle.LastClosedAt, open);
    }

    /// <summary>The Worker step: on or after the due date, access_review.due to the administrators and the security contact, once per cycle.</summary>
    public async Task<object> NotifyDueAsync(CancellationToken ct = default)
    {
        var sites = await db.Set<Site>().AsNoTracking().Select(s => s.Id).ToListAsync(ct);
        if (!await pack.IsOnAnywhereAsync(sites, ct)) return new { skipped = "pack_off" };
        var cycle = await CycleAsync(ct);
        if (cycle.DueOn is not { } due) return new { skipped = "interval_not_set" };
        var today = await BusinessDate.DateOfAsync(db, clock.UtcNow, ct);
        if (State(due, today) is not (StateDue or StateOverdue)) return new { due = Day(due), sent = false };
        var org = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({"ww.access_review.due." + org.ToString("N")}, 0))", ct);
        var result = await notifier.NotifyAdministratorsAsync(CredentialR3Notices.ReviewDue, new Dictionary<string, string> { ["due_on"] = Day(due) },
            RecordType, null, $"{CredentialR3Notices.ReviewDue}:{Day(due)}", ct);
        return new { due = Day(due), sent = result.Recipients.Count };
    }

    public async Task<AccessReviewStartedView> StartAsync(CancellationToken ct = default)
    {
        if (!RegulatedActorGuard.IsAllowed(actor.ActorKind, actor.Source))
        {
            await refusals.WriteRequiredAsync(new AuditEntry(RegulatedActorGuard.RefusedEvent, "pack_record", Guid.Empty, null,
                new { record_type = RecordType, action = "start", code = RegulatedActorGuard.Code, actor_kind = ActorKinds.ToDb(actor.ActorKind), source = actor.Source }), ct);
            throw new CodedException(403, RegulatedActorGuard.Code, RegulatedActorGuard.Message);
        }

        var cycle = await CycleAsync(ct);
        if (cycle.DueOn is not { } due) throw new CodedException(409, CredentialR3Codes.ReviewNotSet, "No access review interval is set for your organization.");
        var now = clock.UtcNow;
        var holders = (await SigningHoldersQuery.SignersAsync(db, now, ct)).ToList();
        if (holders.Count > HoldersCap)
            throw new CodedException(422, CredentialR3Codes.ReviewTooLarge, $"The review would list {holders.Count} people, more than {HoldersCap}. Ask for help splitting it.");
        var site = await SiteAsync(ct);
        var previous = cycle.PreviousId is { } pid
            ? await db.Set<PackRecordEntry>().AsNoTracking().Where(e => e.PackRecordId == pid && e.EntryKind == KindReviewed).Select(e => e.Fields).ToListAsync(ct)
            : [];
        var before = previous.Select(f => PackRecordFields.Read(f).GetValueOrDefault("user_id")).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        var nowIds = holders.Select(h => h.ToString()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var added = cycle.PreviousId is null ? holders.Count : nowIds.Count(i => !before.Contains(i));
        var removed = cycle.PreviousId is null ? 0 : before.Count(i => !nowIds.Contains(i));
        var fields = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["cycle_due_on"] = Day(due), ["snapshot_at"] = now.UtcDateTime.ToString("O", CultureInfo.InvariantCulture),
            ["holders_count"] = holders.Count.ToString(CultureInfo.InvariantCulture), ["added_since_last"] = added.ToString(CultureInfo.InvariantCulture),
            ["removed_since_last"] = removed.ToString(CultureInfo.InvariantCulture),
        };
        var made = await keyed.GetOrCreateAsync(new KeyedPackRecordRequest(RecordType, site, null, $"Access review due {Day(due)}", fields, SourcePrefix + Day(due)), ct);
        if (!made.Created) return new AccessReviewStartedView(made.Id, due, false, holders.Count);

        await SnapshotAsync(made.Id, holders, cycle.Since, now, ct);
        await audit.WriteAsync(new AuditEntry(CredentialR3Events.ReviewStarted, "pack_record", made.Id, null,
            new { pack_record_id = made.Id, record_type = RecordType, cycle_due_on = due, holders_count = holders.Count, added_since_last = added, removed_since_last = removed, started_by = actor.ActorId },
            null, SiteId: site), ct);
        return new AccessReviewStartedView(made.Id, due, true, holders.Count);
    }

    // ------------------------------------------------------------------------------------------------ the snapshot

    private async Task SnapshotAsync(Guid recordId, List<Guid> holders, DateTimeOffset since, DateTimeOffset now, CancellationToken ct)
    {
        var people = await db.Set<AppUser>().AsNoTracking().Where(u => holders.Contains(u.Id)).Select(u => new { u.Id, u.FullName }).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        var roles = await (from ra in db.Set<RoleAssignment>().AsNoTracking()
                           join r in db.Set<Role>().AsNoTracking() on ra.RoleId equals r.Id
                           where holders.Contains(ra.UserId) && ra.EffectiveFrom <= now && (ra.EffectiveTo == null || ra.EffectiveTo > now)
                           select new { ra.UserId, r.Name }).ToListAsync(ct);
        var attest = await db.Set<UserIdentityAttestation>().AsNoTracking().Where(a => holders.Contains(a.UserId) && a.RevokedAt == null)
            .Select(a => new { a.UserId, a.MethodCode, a.VerifiedOn }).ToListAsync(ct);
        var signIns = await db.Set<Session>().AsNoTracking().Where(s => holders.Contains(s.UserId)).GroupBy(s => s.UserId)
            .Select(g => new { UserId = g.Key, At = g.Max(s => s.StartedAt) }).ToDictionaryAsync(x => x.UserId, x => x.At, ct);
        var checks = await db.Set<CredentialCheck>().AsNoTracking().Where(c => holders.Contains(c.UserId)).OrderByDescending(c => c.RequestedAt)
            .Select(c => new { c.UserId, c.Result }).ToListAsync(ct);
        foreach (var h in holders.OrderBy(h => people.GetValueOrDefault(h), StringComparer.Ordinal))
        {
            var a = attest.Where(x => x.UserId == h).OrderByDescending(x => x.VerifiedOn).FirstOrDefault();
            await keyed.AddEntryAsync(recordId, KindReviewed, EntryStatus, new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["user_id"] = h.ToString(), ["name"] = people.GetValueOrDefault(h),
                ["roles"] = string.Join(", ", roles.Where(r => r.UserId == h).Select(r => r.Name).Distinct().Order(StringComparer.Ordinal)),
                ["attestation"] = a is null ? "none" : $"{a.MethodCode} {a.VerifiedOn:yyyy-MM-dd}",
                ["last_sign_in"] = signIns.TryGetValue(h, out var s) ? s.UtcDateTime.ToString("O", CultureInfo.InvariantCulture) : null,
                ["latest_check"] = checks.FirstOrDefault(c => c.UserId == h)?.Result ?? "none",
                ["self_in_set"] = (h == actor.ActorId) ? "true" : "false",
            }, now, null, ct);
        }

        var deactivated = await db.Set<AppUser>().AsNoTracking().Where(u => u.Status == "deactivated" && u.DeactivatedAt != null && u.DeactivatedAt >= since && u.Id != SystemActor.Id)
            .OrderBy(u => u.DeactivatedAt).Select(u => new { u.Id, u.FullName, u.DeactivatedAt }).ToListAsync(ct);
        foreach (var d in deactivated)
        {
            await keyed.AddEntryAsync(recordId, KindDeactivated, EntryStatus, new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["user_id"] = d.Id.ToString(), ["name"] = d.FullName, ["deactivated_at"] = d.DeactivatedAt!.Value.UtcDateTime.ToString("O", CultureInfo.InvariantCulture),
            }, now, null, ct);
        }

        var single = await db.Set<CredentialResetRequest>().AsNoTracking().Where(r => r.SingleAdministrator && r.AppliedAt != null && r.AppliedAt >= since)
            .Select(r => new { r.Id, r.TargetUserId, r.Kind }).ToListAsync(ct);
        foreach (var f in single)
        {
            await keyed.AddEntryAsync(recordId, KindFlagged, EntryStatus, new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["user_id"] = f.TargetUserId.ToString(), ["event"] = "single_administrator_request", ["ref_id"] = f.Id.ToString(), ["detail"] = f.Kind,
            }, now, null, ct);
        }

        var sinceDay = DateOnly.FromDateTime(since.UtcDateTime);
        var lapsed = await db.Set<CredentialCheck>().AsNoTracking().Where(c => c.Result == Run15R3Values.CheckLapsed && c.DueOn >= sinceDay).Select(c => new { c.Id, c.UserId }).ToListAsync(ct);
        foreach (var l in lapsed)
        {
            await keyed.AddEntryAsync(recordId, KindFlagged, EntryStatus, new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["user_id"] = l.UserId.ToString(), ["event"] = "credential_check_lapsed", ["ref_id"] = l.Id.ToString(), ["detail"] = Run15R3Values.CheckLapsed,
            }, now, null, ct);
        }
    }

    // ------------------------------------------------------------------------------------------------ the cycle

    private async Task<Cycle> CycleAsync(CancellationToken ct)
    {
        var now = clock.UtcNow;
        var today = await BusinessDate.DateOfAsync(db, now, ct);
        var setting = await PackSettingReads.ResolveAsync(db, RegulatedRecordsPack.Code, null, CredentialPolicyKeys.ReviewInterval, today, ct);
        var interval = setting.Int ?? 0;
        var closed = await (from r in db.Set<PackRecord>().AsNoTracking()
                            join t in db.Set<RecordType>().AsNoTracking() on r.RecordTypeId equals t.Id
                            where t.Code == RecordType && r.ClosedAt != null
                            orderby r.ClosedAt descending
                            select new { r.Id, r.ClosedAt, r.Fields }).FirstOrDefaultAsync(ct);
        DateOnly? lastDue = closed is not null && DateOnly.TryParseExact(PackRecordFields.Read(closed.Fields).GetValueOrDefault("cycle_due_on"), "yyyy-MM-dd",
            CultureInfo.InvariantCulture, DateTimeStyles.None, out var ld) ? ld : null;
        DateOnly? start = null;
        if (setting.RowId is { } rowId)
            start = await db.Set<PackSiteSetting>().AsNoTracking().Where(s => s.Id == rowId).Select(s => (DateOnly?)s.EffectiveFrom).SingleOrDefaultAsync(ct);
        var anchor = lastDue ?? start;
        var since = closed?.ClosedAt ?? (start is { } s0 ? new DateTimeOffset(s0.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero) : DateTimeOffset.MinValue);
        DateOnly? due = interval > 0 && anchor is { } a ? a.AddDays(interval) : null;
        return new Cycle(interval, due, closed?.ClosedAt, since, closed?.Id);
    }

    /// <summary>The site of the review record (O4): the first site where the pack is on, else the organization's first site.</summary>
    private async Task<Guid> SiteAsync(CancellationToken ct)
    {
        var sites = await db.Set<Site>().AsNoTracking().OrderBy(s => s.CreatedAt).ThenBy(s => s.Id).Select(s => s.Id).ToListAsync(ct);
        foreach (var s in sites)
            if (await pack.IsOnAsync(s, ct)) return s;
        return sites.Count > 0 ? sites[0] : throw new NotFoundException("Site");
    }

    private static string State(DateOnly due, DateOnly today) => today < due ? StateUpcoming : today == due ? StateDue : StateOverdue;

    private static string Day(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
