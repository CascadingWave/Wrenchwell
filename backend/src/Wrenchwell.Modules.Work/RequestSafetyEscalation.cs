using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// T23 fn-wrq-safety-escalation (WRQ-09-AC3; Functional Spec Requests v1 section 4.4; contract F43; R-13): every Worker cycle,
/// a safety-flagged open (or withdrawn, Run 7 CSE-24) request not acknowledged within requests.safety_ack_minutes of its submission rises to level 1 (the
/// fallback reviewers are alerted) and after twice that to level 2 (the users holding requests.administer at the site).
/// Each level is reached, audited requests.request.safety_escalated and notified once; an acknowledgement stops it.
/// Runs in the organization's unit of work as the system job and reads the time from <see cref="IClock"/>.
/// </summary>
public sealed class RequestSafetyEscalation(AppDbContext db, IAuditWriter audit, RequestNotices notices, RuleLookup rules, IClock clock, ILogger<RequestSafetyEscalation> log)
{
    private const int TopLevel = 2;

    public async Task<int> RunAsync(CancellationToken ct = default)
    {
        var now = clock.UtcNow;
        var minutes = await rules.IntAsync(RuleSets.RequestsIntake, "requests.safety_ack_minutes", ct);
        var first = now.AddMinutes(-minutes);
        // Run 7 CO-R7-15 CSE-24 (Run 3 ruling 2): a withdrawn concern keeps escalating until it is acknowledged (T23 from withdrawn)
        string[] open = [.. RequestStatuses.Open, RequestStatuses.Withdrawn];
        var due = await db.Set<WorkRequest>()
            .Where(r => r.SafetyFlag && r.SafetyAckAt == null && open.Contains(r.Status) && r.SafetyEscalatedLevel < TopLevel && r.SubmittedAt <= first)
            .ToListAsync(ct);
        var raised = 0;
        foreach (var r in due)
        {
            var elapsed = now - r.SubmittedAt;
            var target = Math.Min(TopLevel, (int)(elapsed.TotalMinutes / Math.Max(minutes, 1)));
            while (r.SafetyEscalatedLevel < target)
            {
                var level = r.SafetyEscalatedLevel + 1;
                r.SafetyEscalatedLevel = level;
                await db.SaveChangesAsync(ct);
                var to = level == 1
                    ? await notices.ReviewersAsync(r, "fallback", ct)
                    : await notices.UsersWithAsync(Areas.Requests, Actions.Administer, r.SiteId, ct);
                await audit.WriteAsync(new AuditEntry(RequestEvents.SafetyEscalated, RequestEntityTypes.Request, r.Id, new { safety_escalated_level = level - 1 },
                    new { request_id = r.Id, reference_code = r.ReferenceCode, site_id = r.SiteId, status = r.Status, safety_escalated_level = level, notified = to.Count, actor_kind = "system" },
                    SiteId: r.SiteId), ct);
                await notices.NotifyAsync(RequestNotices.SafetyAlert, to, r, ct, $"level{level}");
                raised++;
                log.LogWarning("Safety request {RequestId} not acknowledged: escalated to level {Level} ({Count} notified)", r.Id, level, to.Count);
            }
        }

        return raised;
    }
}
