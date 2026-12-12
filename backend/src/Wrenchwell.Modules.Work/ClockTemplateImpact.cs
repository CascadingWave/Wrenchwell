using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;
using DS = Wrenchwell.Modules.Work.Contracts.DeadlineStatuses;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// Run 14 R3 (REF-35, F1341, F1354; Functional Spec Refrigerant R3 sections 4 and 5): GET /clocks/templates/{code}/impact?toVersion=. Read only:
/// the open clocks (running, extended, paused, breached) of the template on another version, at the sites where the caller may view clocks,
/// each with its due now, the due the target version would give from the same start (its pauses kept) and whether that shortens it. Nothing
/// moves: a move is the version-change flow decided by a second person. A code the organization does not have answers 404.
/// </summary>
public sealed class ClockTemplateImpactService(AppDbContext db, DeadlineClocks clocks)
{
    private const string Entity = "Clock template";

    public async Task<ClockTemplateImpactView> ImpactAsync(string code, int? toVersion, CancellationToken ct = default)
    {
        var key = code?.Trim() ?? string.Empty;
        var t = await db.Set<ClockTemplate>().AsNoTracking().SingleOrDefaultAsync(x => x.Code == key, ct) ?? throw new NotFoundException(Entity);
        var number = toVersion ?? t.CurrentVersion;
        var target = await db.Set<ClockTemplateVersion>().AsNoTracking().SingleOrDefaultAsync(v => v.TemplateId == t.Id && v.Version == number, ct)
                     ?? throw new NotFoundException("Clock template version");
        var lines = await clocks.ImpactLinesAsync(t.Id, target, ct);
        return new ClockTemplateImpactView(t.Code, target.Version, target.EffectiveFrom, lines);
    }
}

public sealed partial class DeadlineClocks
{
    private const int ImpactMax = 500;

    /// <summary>
    /// Run 14 R3 (REF-30-AC4, spec 3.2): a restated run of the same root that still crosses leaves the open clock as it is and records the new run
    /// (one explanation line, audited workorders.clock.retargeted action source_restated; never a second clock, never a moved due).
    /// </summary>
    internal async Task<bool> NoteSourceRestatedAsync(Guid clockId, Guid newRunId, CancellationToken ct)
    {
        var c = await db.Set<WorkOrderClock>().SingleAsync(x => x.Id == clockId, ct);
        if (c.DeadlineStatus is not (DS.Running or DS.Extended or DS.Breached or ClockPauseStatus.Paused) || c.SourceRunId == newRunId) return false;
        var line = $"Source run restated by {newRunId}; the result still exceeds the limit; the clock is unchanged";
        if (ReadExplanation(c.Explanation)?.Lines.Contains(line) == true) return false;
        AppendLine(c, line);
        await SaveOrConflictAsync(ct);
        var (site, _) = await SiteAndNumberAsync(c, ct);
        await audit.WriteAsync(new AuditEntry(WorkOrderEvents.ClockRetargeted, WorkEntityTypes.Clock, c.Id, new { source_run_id = c.SourceRunId },
            new { action = "source_restated", restated_by_run_id = newRunId, work_order_id = c.WorkOrderId, status = c.DeadlineStatus, due_local_date = c.DueLocalDate, due_at = c.DueAt },
            null, SiteId: site), ct);
        return true;
    }

    /// <summary>Run 14 R3 (REF-35-AC2): the open clocks of a template not on <paramref name="target"/>, due now and due under the target (read only).</summary>
    internal async Task<IReadOnlyList<ClockImpactLine>> ImpactLinesAsync(Guid templateId, ClockTemplateVersion target, CancellationToken ct)
    {
        var visible = await VisibleClockIdsAsync(ct);
        var open = new[] { DS.Running, DS.Extended, DS.Breached, ClockPauseStatus.Paused };
        var rows = await db.Set<WorkOrderClock>().AsNoTracking()
            .Where(c => c.RuleType == Kind && c.ClockTemplateId == templateId && c.ClockTemplateVersionId != target.Id && c.DeadlineStatus != null && open.Contains(c.DeadlineStatus)
                        && visible.Contains(c.Id))
            .OrderBy(c => c.DueLocalDate).ThenBy(c => c.Id).Take(ImpactMax).ToListAsync(ct);
        var lines = new List<ClockImpactLine>();
        foreach (var c in rows)
        {
            if (c.StartedAt is not { } startedAt || c.StartLocalDate is not { } startLocal || c.SiteTzId is null) continue;
            var (site, number) = await SiteAndNumberAsync(c, ct);
            DateOnly? after;
            try
            {
                after = (await DueWithPausesAsync(c, target, startedAt, startLocal, site, ct)).DueLocalDate;
            }
            catch (DomainException)
            {
                after = null; // the target cannot compute this start (for example a second date it needs): listed without a new due
            }

            lines.Add(new ClockImpactLine(c.Id, c.ClockTemplateVersion ?? 0, c.DeadlineStatus!, site, number, c.SubjectKind, c.SubjectId, c.SiteTzId, startLocal, c.DueLocalDate,
                after, after is { } a && c.DueLocalDate is { } b && a < b));
        }

        return lines;
    }
}
