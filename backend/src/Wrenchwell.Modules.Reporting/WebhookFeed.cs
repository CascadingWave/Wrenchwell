using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Reporting.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;
using V = Wrenchwell.Data.Entities.Run6ReportingValues;

namespace Wrenchwell.Modules.Reporting;

/// <summary>
/// The pull feed GET /api/v1/events?after= (PLT-30 AC3, digest R4.6 E-03/E-04): served to the subscription's own service account
/// (machine only; a person is refused machine_only). Events are paged by seq after the cursor the caller gives; a repeat of the same
/// "after" answers the same events (retry by poll); "after" also acknowledges everything up to it. Every served event is re-checked
/// against the account's source permission now (withheld otherwise) and signed at serve time with a fresh t; each serve is logged
/// "served" by seq, without the payload, address or URL. A paused subscription serves nothing; a revoked one is 409.
/// </summary>
public sealed class WebhookFeed(AppDbContext db, IClock clock, ActorContext actor, IDataProtectionProvider protection)
{
    /// <summary>REL-R7-2: the events per pull when the caller gives no limit, and the most one pull returns.</summary>
    private const int DefaultPageSize = 100;
    private const int MaxPageSize = 200;

    public async Task<WebhookFeedPage> PullAsync(long? after, int? limit, Guid? subscriptionId, CancellationToken ct = default)
    {
        var account = RequireMachine();
        var from = after ?? 0;
        if (from < 0) throw new CodedException(422, WebhookErrors.CursorInvalid, "after is a sequence number of 0 or more.");
        var size = limit ?? DefaultPageSize;
        if (size is < 1 or > MaxPageSize) throw new CodedException(422, WebhookErrors.CursorInvalid, $"limit is 1 to {MaxPageSize}.");
        var s = await SubscriptionAsync(account, subscriptionId, ct);
        // R2-8: one pull per subscription at a time (transaction-scoped), so two concurrent polls never both log the same withheld seq
        var lockKey = "reporting.webhook_pull:" + s.Id;
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({lockKey}, 0))", ct);
        var now = clock.UtcNow;
        var cursor = await db.Set<WebhookCursor>().AsNoTracking().SingleAsync(c => c.SubscriptionId == s.Id, ct);
        if (from > cursor.LastSeq) throw new CodedException(422, WebhookErrors.CursorInvalid, $"after is beyond the last event ({cursor.LastSeq}).");

        var items = new List<WebhookFeedItem>();
        var logs = new List<WebhookDeliveryLog>();
        var examined = from; // CR_01: the cursor moves past every event examined, served or withheld
        if (s.State == V.StateActive && s.SecretProtected is { } protectedSecret)
        {
            var secret = Encoding.UTF8.GetString(WebhookSigning.Protector(protection).Unprotect(protectedSecret));
            var scopes = await ScopesAsync(account, ct);
            var events = await db.Set<WebhookEvent>().AsNoTracking().Where(e => e.SubscriptionId == s.Id && e.Seq > from).OrderBy(e => e.Seq).Take(size).ToListAsync(ct);
            var seqs = events.Select(e => e.Seq).ToList();
            var served = await db.Set<WebhookDeliveryLog>().AsNoTracking()
                .Where(l => l.SubscriptionId == s.Id && l.Outcome == V.OutcomeServed && l.EventSeq != null && seqs.Contains(l.EventSeq!.Value))
                .GroupBy(l => l.EventSeq!.Value).Select(g => new { Seq = g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Seq, x => x.N, ct);
            // CR_01: a withheld event is logged once, never again on a repeat poll of the same range
            var withheld = (await db.Set<WebhookDeliveryLog>().AsNoTracking()
                .Where(l => l.SubscriptionId == s.Id && l.Outcome == V.OutcomeWithheldScope && l.EventSeq != null && seqs.Contains(l.EventSeq!.Value))
                .Select(l => l.EventSeq!.Value).ToListAsync(ct)).ToHashSet();
            if (events.Count > 0) examined = events[^1].Seq;
            var t = now.ToUnixTimeSeconds();
            foreach (var e in events)
            {
                var attempt = served.GetValueOrDefault(e.Seq) + 1;
                if (WebhookEventTypes.SourceOf(e.EventType) is not { } source || !scopes.Contains(source))
                {
                    if (withheld.Add(e.Seq)) logs.Add(Log(s, V.OutcomeWithheldScope, e.Seq, attempt, now));
                    continue;
                }

                var payload = JsonNode.Parse(WebhookSigning.Canonical(JsonNode.Parse(e.Payload)))!;
                items.Add(new WebhookFeedItem(e.Seq, e.Id, e.EventType, e.OccurredAt, e.SiteId, payload, e.PayloadSha256,
                    new WebhookSignature(t, WebhookSigning.V1(secret, t, e.PayloadSha256, e.Seq), s.SecretVersion), attempt, false));
                logs.Add(Log(s, V.OutcomeServed, e.Seq, attempt, now));
            }
        }

        db.AddRange(logs);
        await db.SaveChangesAsync(ct);
        var lastServed = items.Count > 0 ? items[^1].Seq : 0;
        var acked = Math.Min(from, cursor.LastSeq);
        var by = actor.ActorId;
        await db.Set<WebhookCursor>().Where(c => c.Id == cursor.Id).ExecuteUpdateAsync(u => u
            .SetProperty(c => c.LastServedSeq, c => c.LastServedSeq > lastServed ? c.LastServedSeq : lastServed)
            .SetProperty(c => c.LastAckedSeq, c => c.LastAckedSeq > acked ? c.LastAckedSeq : acked)
            .SetProperty(c => c.LastPollAt, now)
            .SetProperty(c => c.UpdatedBy, by).SetProperty(c => c.RowVersion, c => c.RowVersion + 1), ct);
        return new WebhookFeedPage(s.Id, items, examined, now);
    }

    /// <summary>POST /events/ack: everything up to <c>upTo</c> is acknowledged (forward only).</summary>
    public async Task<WebhookAckResult> AckAsync(WebhookAckBody body, CancellationToken ct = default)
    {
        var account = RequireMachine();
        var s = await SubscriptionAsync(account, body.SubscriptionId, ct);
        var cursor = await db.Set<WebhookCursor>().AsNoTracking().SingleAsync(c => c.SubscriptionId == s.Id, ct);
        if (body.UpTo is not { } upTo || upTo < 0 || upTo > cursor.LastSeq) throw new CodedException(422, WebhookErrors.CursorInvalid, $"upTo is 0 to {cursor.LastSeq}.");
        var now = clock.UtcNow;
        var by = actor.ActorId;
        await db.Set<WebhookCursor>().Where(c => c.Id == cursor.Id).ExecuteUpdateAsync(u => u
            .SetProperty(c => c.LastAckedSeq, c => c.LastAckedSeq > upTo ? c.LastAckedSeq : upTo)
            .SetProperty(c => c.UpdatedBy, by).SetProperty(c => c.RowVersion, c => c.RowVersion + 1), ct);
        db.Add(new WebhookDeliveryLog
        {
            OrgId = s.OrgId, Id = Ids.New(), SubscriptionId = s.Id, Outcome = V.OutcomeAcknowledged, FromSeq = 0, ToSeq = upTo, ServiceAccountId = account,
            ApiKeyId = actor.ApiKeyId, At = now, CreatedBy = by,
        });
        await db.SaveChangesAsync(ct);
        return new WebhookAckResult(s.Id, upTo, Math.Max(cursor.LastAckedSeq, upTo));
    }

    private Guid RequireMachine()
    {
        if (actor.ActorKind != ActorKind.ServiceAccount) throw new CodedException(403, WebhookErrors.MachineOnly, "The event feed is read by the subscription's service account with its API key.");
        return actor.ActorId;
    }

    private async Task<WebhookSubscription> SubscriptionAsync(Guid account, Guid? subscriptionId, CancellationToken ct)
    {
        var mine = await db.Set<WebhookSubscription>().AsNoTracking().Where(s => s.ServiceAccountId == account)
            .Where(s => subscriptionId == null || s.Id == subscriptionId).ToListAsync(ct);
        var live = mine.Where(s => s.State != V.StateRevoked).ToList();
        if (live.Count == 1) return live[0];
        if (live.Count > 1) throw new CodedException(422, WebhookErrors.SubscriptionRequired, "This service account has more than one subscription: give subscriptionId.");
        if (mine.Count > 0) throw new CodedException(409, WebhookErrors.SubscriptionRevoked, "The subscription of this service account is revoked.");
        throw new CodedException(409, WebhookErrors.NoSubscription, "This service account has no webhook subscription.");
    }

    private async Task<HashSet<string>> ScopesAsync(Guid account, CancellationToken ct)
    {
        var a = await db.Set<ServiceAccount>().AsNoTracking().Where(x => x.Id == account).Select(x => new { x.Status, x.Permissions }).SingleAsync(ct);
        if (a.Status != "active") return [];
        // the key's own scopes bound the account's (what this caller may read now)
        var scopes = WebhookService.ParseScopes(a.Permissions);
        if (actor.CredentialScopes is { } credential) scopes.IntersectWith(credential);
        return scopes;
    }

    private WebhookDeliveryLog Log(WebhookSubscription s, string outcome, long seq, int attempt, DateTimeOffset at) => new()
    {
        OrgId = s.OrgId, Id = Ids.New(), SubscriptionId = s.Id, Outcome = outcome, EventSeq = seq, EventCount = 1, AttemptNo = attempt, ServiceAccountId = s.ServiceAccountId,
        ApiKeyId = actor.ApiKeyId, At = at, CreatedBy = actor.ActorId,
    };
}

/// <summary>
/// The emit side of the outbox (WebhookEmitJob, digest R4.6 P 6.3): per organization, per non-revoked subscription, under a row lock on
/// its cursor, the audit stream after the cursor's position is read for the A9 sources (work order created, status changes and closed;
/// requests.request.submitted; reporting.alert.fired), plus the open PM cycles past their due date; each event the account may read
/// (source permission) and the site narrowing allows is written once (uq_webhook_event_source) with a thin payload (ids, type, site,
/// subject number, status, times; never cost, names or free text), its SHA-256 and the emit-time signature. A paused subscription
/// writes nothing and its cursor moves past the period (no backfill), logged suppressed_paused.
/// </summary>
public sealed class WebhookEmitter(AppDbContext db, IClock clock, ActorContext actor, IDataProtectionProvider protection)
{
    private const int Batch = 500;

    private static readonly string[] WorkOrderTransitions =
    [
        WorkOrderEvents.Submitted, WorkOrderEvents.Approved, WorkOrderEvents.Declined, WorkOrderEvents.Planned, WorkOrderEvents.Scheduled,
        WorkOrderEvents.Unscheduled, WorkOrderEvents.Started, WorkOrderEvents.Held, WorkOrderEvents.Released, WorkOrderEvents.Completed,
        WorkOrderEvents.Returned, WorkOrderEvents.Closed, WorkOrderEvents.Reopened, WorkOrderEvents.Cancelled,
    ];

    private static readonly string[] Sources = [WorkOrderEvents.Created, .. WorkOrderTransitions, RequestEvents.Submitted, ReportingEvents.AlertFired];

    private sealed record Candidate(string Type, string SourceRef, string SubjectKind, Guid SubjectId, DateTimeOffset OccurredAt, string Transition);

    private sealed record Subject(Guid? SiteId, string? Number, string? Status, JsonObject Data);

    public async Task<WebhookEmitResult> RunAsync(CancellationToken ct = default)
    {
        var subs = await db.Set<WebhookSubscription>().AsNoTracking().Where(s => s.State != V.StateRevoked).OrderBy(s => s.CreatedAt).ToListAsync(ct);
        if (subs.Count == 0) return new WebhookEmitResult(0, 0, 0);
        var high = await db.Set<AuditEvent>().MaxAsync(a => (long?)a.Seq, ct) ?? 0;
        var today = await BusinessDate.TodayAsync(db, ct);
        int emitted = 0, suppressed = 0;
        foreach (var s in subs)
        {
            var (e, p) = await EmitForAsync(s, high, today, ct);
            emitted += e;
            suppressed += p;
        }

        return new WebhookEmitResult(subs.Count, emitted, suppressed);
    }

    private async Task<(int Emitted, int Suppressed)> EmitForAsync(WebhookSubscription s, long high, DateOnly today, CancellationToken ct)
    {
        // one writer per subscription: the cursor row is locked until the unit of work commits (a parallel run waits, then sees the new position)
        var cursor = (await db.Set<WebhookCursor>().FromSql($"SELECT * FROM app.webhook_cursor WHERE subscription_id = {s.Id} FOR UPDATE").AsTracking().ToListAsync(ct)).Single();
        var now = clock.UtcNow;
        var audits = await db.Set<AuditEvent>().AsNoTracking()
            .Where(a => a.Seq > cursor.AuditSeqEmitted && a.Seq <= high && Sources.Contains(a.Action))
            .OrderBy(a => a.Seq).Take(Batch).Select(a => new { a.Id, a.Seq, a.Action, a.EntityId, a.OccurredAt, a.SiteId }).ToListAsync(ct);
        var position = audits.Count == Batch ? audits[^1].Seq : high;
        if (position < cursor.AuditSeqEmitted) position = cursor.AuditSeqEmitted;

        if (s.State != V.StateActive)
        {
            cursor.AuditSeqEmitted = position;
            if (audits.Count > 0)
            {
                db.Add(new WebhookDeliveryLog
                {
                    OrgId = s.OrgId, Id = Ids.New(), SubscriptionId = s.Id, Outcome = V.OutcomeSuppressedPaused, EventCount = audits.Count, At = now, CreatedBy = actor.ActorId,
                });
            }

            await db.SaveChangesAsync(ct);
            return (0, audits.Count);
        }

        var candidates = new List<Candidate>();
        foreach (var a in audits)
        {
            var transition = a.Action[(a.Action.LastIndexOf('.') + 1)..];
            if (a.Action == WorkOrderEvents.Created) candidates.Add(new(V.EventWorkOrderCreated, a.Id.ToString("N"), "work_order", a.EntityId, a.OccurredAt, transition));
            else if (a.Action == RequestEvents.Submitted) candidates.Add(new(V.EventRequestCreated, a.Id.ToString("N"), "work_request", a.EntityId, a.OccurredAt, transition));
            else if (a.Action == ReportingEvents.AlertFired) candidates.Add(new(V.EventKpiAlert, a.Id.ToString("N"), "kpi_alert_rule", a.EntityId, a.OccurredAt, transition));
            else
            {
                candidates.Add(new(V.EventWorkOrderStatusChanged, a.Id.ToString("N"), "work_order", a.EntityId, a.OccurredAt, transition));
                if (a.Action == WorkOrderEvents.Closed) candidates.Add(new(V.EventWorkOrderClosed, a.Id.ToString("N"), "work_order", a.EntityId, a.OccurredAt, transition));
            }
        }

        if (s.EventTypes.Contains(V.EventPmOverdue)) candidates.AddRange(await OverdueCyclesAsync(s, today, ct));
        candidates = [.. candidates.Where(c => s.EventTypes.Contains(c.Type))];

        var account = await db.Set<ServiceAccount>().AsNoTracking().Where(x => x.Id == s.ServiceAccountId).Select(x => new { x.Status, x.Permissions }).SingleAsync(ct);
        var scopes = account.Status == "active" ? WebhookService.ParseScopes(account.Permissions) : [];
        candidates = [.. candidates.Where(c => WebhookEventTypes.SourceOf(c.Type) is { } src && scopes.Contains(src))];

        var refs = candidates.Select(c => c.SourceRef).Distinct().ToList();
        var existing = (await db.Set<WebhookEvent>().AsNoTracking().Where(e => e.SubscriptionId == s.Id && refs.Contains(e.SourceRef))
            .Select(e => new { e.EventType, e.SourceRef }).ToListAsync(ct)).Select(x => (x.EventType, x.SourceRef)).ToHashSet();
        var subjects = await SubjectsAsync(candidates, ct);
        var secret = s.SecretProtected is { } p ? Encoding.UTF8.GetString(WebhookSigning.Protector(protection).Unprotect(p)) : null;
        var emitted = 0;
        foreach (var c in candidates)
        {
            if (secret is null || !existing.Add((c.Type, c.SourceRef))) continue;
            var subject = subjects.GetValueOrDefault((c.SubjectKind, c.SubjectId)) ?? new Subject(null, null, null, []);
            if (s.SiteIds is { } narrowed && (subject.SiteId is not { } site || !narrowed.Contains(site))) continue;
            var id = Ids.New();
            var data = (JsonObject)subject.Data.DeepClone();
            if (c.Type == V.EventWorkOrderStatusChanged) data["transition"] = c.Transition;
            if (subject.Status is { } status) data["status"] = c.Type == V.EventWorkOrderClosed ? "closed" : status;
            var payload = new JsonObject
            {
                ["id"] = id.ToString(), ["type"] = c.Type, ["occurredAt"] = WebhookService.Iso(c.OccurredAt), ["siteId"] = subject.SiteId?.ToString(),
                ["subject"] = new JsonObject { ["kind"] = c.SubjectKind, ["id"] = c.SubjectId.ToString(), ["number"] = subject.Number },
                ["data"] = data,
            };
            var text = WebhookSigning.Canonical(payload);
            if (Encoding.UTF8.GetByteCount(text) > V.WebhookEventPayloadMaxBytes) continue;
            var sha = WebhookSigning.Sha256Hex(text);
            var seq = ++cursor.LastSeq;
            var t = now.ToUnixTimeSeconds();
            db.Add(new WebhookEvent
            {
                OrgId = s.OrgId, Id = id, SubscriptionId = s.Id, Seq = seq, EventType = c.Type, SourceRef = c.SourceRef, SiteId = subject.SiteId, SubjectKind = c.SubjectKind,
                SubjectId = c.SubjectId, OccurredAt = c.OccurredAt, Payload = text, PayloadSha256 = sha, Signature = WebhookSigning.Stored(t, WebhookSigning.V1(secret, t, sha, seq)),
                SignedAt = now, SecretVersion = s.SecretVersion, CreatedAt = now, CreatedBy = actor.ActorId,
            });
            emitted++;
        }

        cursor.AuditSeqEmitted = position;
        await db.SaveChangesAsync(ct);
        return (emitted, 0);
    }

    /// <summary>Open PM cycles past their due date (once per cycle; only cycles due since the subscription began, no history).</summary>
    private async Task<List<Candidate>> OverdueCyclesAsync(WebhookSubscription s, DateOnly today, CancellationToken ct)
    {
        // G4 (R2_04 day-boundary): the subscription start as the ORGANIZATION's business date, the same calendar as the due dates and today
        // (the UTC date ran a day ahead in the evening west of UTC and skipped cycles due the day before)
        var since = (await BusinessDate.DateOfAsync(db, s.CreatedAt, ct)).AddDays(-1);
        var narrowed = s.SiteIds;
        // R2_03: cycles already emitted for this subscription are left out IN the query (so a full batch never starves newer cycles), and so
        // are cycles at sites a narrowed subscription does not cover (they would never be emitted)
        var cycles = await db.Set<PmCycle>().AsNoTracking()
            .Where(c => c.Outcome == "open" && c.CompletedAt == null && c.DueLocalDate < today && c.DueLocalDate >= since)
            .Where(c => !db.Set<WebhookEvent>().Any(e => e.SubscriptionId == s.Id && e.EventType == V.EventPmOverdue && e.SubjectId == c.Id)) // the event of source_ref <cycle>:overdue
            .Where(c => narrowed == null || db.Set<PmInstance>().Any(i => i.Id == c.InstanceId && narrowed.Contains(i.SiteId)))
            .OrderBy(c => c.DueLocalDate).ThenBy(c => c.Id).Take(Batch).Select(c => new { c.Id, c.DueLocalDate }).ToListAsync(ct);
        return [.. cycles.Select(c => new Candidate(V.EventPmOverdue, $"{c.Id:N}:overdue", "pm_cycle", c.Id,
            new DateTimeOffset(c.DueLocalDate.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero), "overdue"))];
    }

    /// <summary>Site, number and status of each subject (ids and codes only: never a title, name, cost or free text).</summary>
    private async Task<Dictionary<(string, Guid), Subject>> SubjectsAsync(List<Candidate> candidates, CancellationToken ct)
    {
        var map = new Dictionary<(string, Guid), Subject>();
        var orders = candidates.Where(c => c.SubjectKind == "work_order").Select(c => c.SubjectId).Distinct().ToList();
        if (orders.Count > 0)
        {
            foreach (var w in await db.Set<WorkOrder>().AsNoTracking().Where(w => orders.Contains(w.Id)).Select(w => new { w.Id, w.SiteId, w.Number, w.Status }).ToListAsync(ct))
            {
                map[("work_order", w.Id)] = new Subject(w.SiteId, w.Number, w.Status, []);
            }
        }

        var requests = candidates.Where(c => c.SubjectKind == "work_request").Select(c => c.SubjectId).Distinct().ToList();
        if (requests.Count > 0)
        {
            foreach (var r in await db.Set<WorkRequest>().AsNoTracking().Where(r => requests.Contains(r.Id)).Select(r => new { r.Id, r.SiteId, r.Status }).ToListAsync(ct))
            {
                map[("work_request", r.Id)] = new Subject(r.SiteId, null, r.Status, []);
            }
        }

        var alerts = candidates.Where(c => c.SubjectKind == "kpi_alert_rule").Select(c => c.SubjectId).Distinct().ToList();
        if (alerts.Count > 0)
        {
            foreach (var a in await db.Set<KpiAlertRule>().AsNoTracking().Where(a => alerts.Contains(a.Id)).Select(a => new { a.Id, a.SiteId, a.KpiDefinitionId }).ToListAsync(ct))
            {
                // a cost KPI alert carries no value either: the event says only that a threshold was breached
                map[("kpi_alert_rule", a.Id)] = new Subject(a.SiteId, null, null, new JsonObject { ["breached"] = true, ["kpiDefinitionId"] = a.KpiDefinitionId.ToString() });
            }
        }

        var cycles = candidates.Where(c => c.SubjectKind == "pm_cycle").Select(c => c.SubjectId).Distinct().ToList();
        if (cycles.Count > 0)
        {
            // R2_04: the cycle's site is its PM instance's site (so a site-narrowed subscription gets its own sites' overdue cycles)
            foreach (var c in await (from x in db.Set<PmCycle>().AsNoTracking().Where(x => cycles.Contains(x.Id))
                                     join i in db.Set<PmInstance>().AsNoTracking() on x.InstanceId equals i.Id
                                     select new { x.Id, x.PmScheduleId, x.DueLocalDate, x.WorkOrderId, i.SiteId }).ToListAsync(ct))
            {
                map[("pm_cycle", c.Id)] = new Subject(c.SiteId, null, "overdue", new JsonObject
                {
                    ["pmScheduleId"] = c.PmScheduleId.ToString(), ["dueDate"] = c.DueLocalDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    ["workOrderId"] = c.WorkOrderId?.ToString(),
                });
            }
        }

        return map;
    }
}
