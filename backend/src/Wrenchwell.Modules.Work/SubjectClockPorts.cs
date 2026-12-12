using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;
using DS = Wrenchwell.Modules.Work.Contracts.DeadlineStatuses;
using RS = Wrenchwell.Modules.Work.Contracts.ReviewTaskStates;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// Run 14 R4 (spec 2.1, 4.7, 13 risk 1): the informational (optional) clock templates of the switched-on packs' content: a clock_templates item
/// with optional true, or a code listed in any "optional" array of the content's ruleSets. Informational windows are shown, never notified
/// overdue and never counted on the overdue reader, tile or board.
/// </summary>
public static class InformationalClocks
{
    public static async Task<HashSet<string>> CodesAsync(AppDbContext db, CancellationToken ct)
    {
        var codes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (_, item) in await PackItems.OfKeyAsync(db, "clock_templates", ct))
            if (ClockR4Data.IsOptionalItem(item) && (string?)item["code"] is { } code) codes.Add(code);
        foreach (var (_, item) in await PackItems.OfKeyAsync(db, "ruleSets", ct)) ClockR4Data.CollectOptional(item, codes);
        return codes;
    }
}

/// <summary>
/// Run 14 R4 (spec 4.1 step 5, 3.2, 4.4, 4.8; RR12): the review-task clock ports the pack record services call in their unit of work. The
/// inline start creates the review task of the active review template hosting the clock template (subject kind listed) with the engine's own
/// start key as its source event reference, so the event starter later finds it and makes nothing (idempotent); late_discovered, the variant
/// and the second date are written at insert. Satisfy and close complete the hosting task with the record's outcome; the start-record flag is
/// set by a job (nothing moves), cleared and closed not applicable by a person (the governance decision verb).
/// </summary>
public sealed class SubjectClockPorts(AppDbContext db, DeadlineClocks clocks, ReviewTaskService reviews, ClockR4Guard guard, WorkAccess access, IAuditWriter audit, IClock clock)
    : IReviewClockStarter, ISubjectClocks
{
    private const int OutcomeMax = 4000;
    private const string NotApplicableOutcome = "not_applicable";

    public async Task<Guid?> StartAsync(ReviewClockStart s, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(s);
        var templates = await db.Set<ReviewTaskTemplate>().AsNoTracking().Where(t => t.ClockTemplateCode == s.ClockTemplateCode && t.Status == ReviewTemplateStates.Active)
            .OrderBy(t => t.Code).ToListAsync(ct);
        var t = templates.FirstOrDefault(x => x.SubjectKinds.Contains(s.SubjectKind));
        if (t is null) return null;
        var existing = await db.Set<ReviewTask>().AsNoTracking().Where(x => x.TemplateId == t.Id && x.SourceEventRef == s.StartEventRef).Select(x => x.ClockId).FirstOrDefaultAsync(ct);
        if (existing is { } known) return known;
        var taskId = await reviews.CreateFromEventAsync(t, s.SubjectKind, s.SubjectId, s.SiteId, s.StartEventRef, ct, s.StartAt,
            s.TriggeredByEvent, s.TriggeredByRef,
            new SubjectClockStart(s.StartEventRef, s.SourceRunId, 0, s.StartLocalDate, s.SiteTzId, s.SecondInputLocalDate, s.Variant, s.LateDiscovered));
        if (taskId is { } id) return await db.Set<ReviewTask>().AsNoTracking().Where(x => x.Id == id).Select(x => x.ClockId).SingleAsync(ct);
        // an open task of the template on the subject already runs (one open task per template and subject): its clock
        return await db.Set<ReviewTask>().AsNoTracking().Where(x => x.TemplateId == t.Id && x.SubjectKind == s.SubjectKind && x.SubjectId == s.SubjectId && x.State == RS.Open)
            .Select(x => x.ClockId).FirstOrDefaultAsync(ct);
    }

    public async Task<bool> SatisfyAsync(Guid clockId, string outcome, string reason, CancellationToken ct = default) => await StopAsync(clockId, outcome, reason, true, ct);

    public async Task<bool> SatisfyAtAsync(Guid clockId, string outcome, string reason, DateTimeOffset satisfiedAt, CancellationToken ct = default) =>
        await StopAsync(clockId, outcome, reason, true, ct, satisfiedAt);

    public async Task<bool> CloseAsync(Guid clockId, string outcome, string reason, CancellationToken ct = default) => await StopAsync(clockId, outcome, reason, false, ct);

    private async Task<bool> StopAsync(Guid clockId, string outcome, string reason, bool satisfy, CancellationToken ct, DateTimeOffset? satisfiedAt = null)
    {
        ArgumentNullException.ThrowIfNull(outcome);
        var gov = await clocks.GovernanceOfAsync(clockId, ct);
        await guard.EnsurePersonAsync(clockId, gov, satisfy ? "clock_satisfy" : "clock_close", ct);
        if (!await clocks.StopSubjectClockAsync(clockId, satisfy, Bound(reason), ct, satisfiedAt)) return false;
        await CompleteTaskAsync(clockId, outcome, ct);
        return true;
    }

    public async Task<bool> FlagStartReviewAsync(Guid clockId, string cause, CancellationToken ct = default) => await clocks.FlagStartReviewCoreAsync(clockId, cause, ct);

    public async Task<bool> ClearStartReviewAsync(Guid clockId, string reason, CancellationToken ct = default)
    {
        var (c, site, _) = await guard.PersonOnClockAsync(clockId, "clock_start_review_clear", ClockR4Guard.Verb.Decision, alsoAdminister: false, ct);
        return await clocks.ClearStartReviewCoreAsync(c, site, Bound(reason), ct);
    }

    public async Task CloseNotApplicableAsync(Guid clockId, string reason, CancellationToken ct = default)
    {
        var (c, site, _) = await guard.PersonOnClockAsync(clockId, "clock_not_applicable", ClockR4Guard.Verb.Decision, alsoAdminister: false, ct);
        await clocks.CloseNotApplicableCoreAsync(c, site, Bound(reason), ct);
        await CompleteTaskAsync(clockId, NotApplicableOutcome, ct);
    }

    /// <summary>The open review task hosting the clock is done with the outcome, completed by the person whose request this is.</summary>
    private async Task CompleteTaskAsync(Guid clockId, string outcome, CancellationToken ct)
    {
        var task = await db.Set<ReviewTask>().SingleOrDefaultAsync(x => x.ClockId == clockId, ct);
        if (task is null || task.State != RS.Open) return;
        var now = clock.UtcNow;
        var text = outcome.Length > OutcomeMax ? outcome[..OutcomeMax] : outcome;
        task.ClaimedBy ??= access.ActorId;
        task.ClaimedAt ??= now;
        task.State = RS.Done;
        task.Outcome = text;
        task.CompletedBy = access.ActorId;
        task.CompletedAt = now;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(ReviewEvents.TaskCompleted, ReviewEntityTypes.Task, task.Id, new { state = RS.Open },
            new { state = task.State, outcome = text, completed_by = task.CompletedBy, completed_at = now, clock_id = clockId }, null, SiteId: task.SiteId), ct);
    }

    private static string Bound(string? s)
    {
        var t = string.IsNullOrWhiteSpace(s) ? "-" : s.Trim();
        return t.Length > 1000 ? t[..1000] : t;
    }
}

/// <summary>
/// Run 14 R4 (REF-39; spec 2.2, 5): the display fields of the review-task clocks of records: start event (content label), zone, version with
/// citation and effective date, the length (the variant length when the clock runs a variant), variant, due and the due before any change,
/// days left, pauses, extensions and every change with actor kind, who, when, reason, old and new values. The caller has checked the record's
/// visibility; nothing here is editable.
/// </summary>
public sealed class SubjectClockViews(AppDbContext db, DeadlineClocks clocks, IClock clock) : ISubjectClockViews
{
    private const string StartLabelKey = "start_event_label";

    public async Task<IReadOnlyList<SubjectClockView>> ForSubjectsAsync(IReadOnlyCollection<Guid> subjectIds, CancellationToken ct = default)
    {
        if (subjectIds.Count == 0) return [];
        var tasks = await db.Set<ReviewTask>().AsNoTracking().Where(t => t.SubjectId != null && subjectIds.Contains(t.SubjectId.Value) && t.ClockId != null)
            .Select(t => new { t.Id, t.SubjectId, ClockId = t.ClockId!.Value }).ToListAsync(ct);
        var ids = tasks.Select(t => t.ClockId).Distinct().ToList();
        var rows = await db.Set<WorkOrderClock>().AsNoTracking().Where(c => ids.Contains(c.Id) && c.RuleType == DeadlineClocks.Kind).OrderBy(c => c.CreatedAt).ThenBy(c => c.Id).ToListAsync(ct);
        if (rows.Count == 0) return [];
        var templateIds = rows.Select(r => r.ClockTemplateId!.Value).Distinct().ToList();
        var templates = await db.Set<ClockTemplate>().AsNoTracking().Where(t => templateIds.Contains(t.Id)).ToDictionaryAsync(t => t.Id, ct);
        var versionIds = rows.Select(r => r.ClockTemplateVersionId!.Value).Distinct().ToList();
        var versions = await db.Set<ClockTemplateVersion>().AsNoTracking().Where(v => versionIds.Contains(v.Id)).ToDictionaryAsync(v => v.Id, ct);
        var corrections = await db.Set<WorkOrderClockCorrection>().AsNoTracking().Where(x => ids.Contains(x.ClockId))
            .Select(x => new { x.ClockId, x.Kind, x.Cause, x.CorrectedBy, x.RecordedAt, x.Reason, x.OldStartLocalDate, x.NewStartLocalDate, x.OldDueLocalDate, x.NewDueLocalDate, x.OldVariant,
                x.NewVariant, x.OldSecondInputLocalDate, x.NewSecondInputLocalDate }).ToListAsync(ct);
        var extensions = await db.Set<WorkOrderClockExtension>().AsNoTracking().Where(x => ids.Contains(x.ClockId)).ToListAsync(ct);
        var pauses = await db.Set<WorkOrderClockPause>().AsNoTracking().Where(x => ids.Contains(x.ClockId)).ToListAsync(ct);
        var users = corrections.Select(x => x.CorrectedBy).Concat(extensions.Select(x => x.RequestedBy)).Concat(pauses.Select(x => x.PausedBy))
            .Concat(pauses.Where(p => p.ResumedBy != null).Select(p => p.ResumedBy!.Value)).Distinct().ToList();
        var names = await db.Set<AppUser>().AsNoTracking().Where(u => users.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        var started = await clocks.StartedDuesAsync(ids, ct);
        var informational = await InformationalClocks.CodesAsync(db, ct);
        var labels = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var (_, item) in await PackItems.OfKeyAsync(db, "clock_templates", ct))
            if ((string?)item["code"] is { } code && item[StartLabelKey] is JsonValue lv && lv.TryGetValue<string>(out var label)) labels[code] = label;
        var now = clock.UtcNow;
        var result = new List<SubjectClockView>();
        foreach (var r in rows)
        {
            var t = templates[r.ClockTemplateId!.Value];
            var v = versions[r.ClockTemplateVersionId!.Value];
            var task = tasks.First(x => x.ClockId == r.Id);
            var zone = r.SiteTzId!;
            var events = new List<(DateTimeOffset At, ClockChangeView View, DateOnly? DueAfter)>();
            foreach (var x in corrections.Where(x => x.ClockId == r.Id))
            {
                var (oldV, newV) = x.Kind switch
                {
                    ClockCorrectionKinds.Variant => ($"variant {x.OldVariant ?? "none"}, due {Day(x.OldDueLocalDate)}", $"variant {x.NewVariant ?? "none"}, due {Day(x.NewDueLocalDate)}"),
                    ClockCorrectionKinds.SecondInput => ($"second date {D(x.OldSecondInputLocalDate)}, due {Day(x.OldDueLocalDate)}", $"second date {D(x.NewSecondInputLocalDate)}, due {Day(x.NewDueLocalDate)}"),
                    _ => ($"start {Day(x.OldStartLocalDate)}, due {Day(x.OldDueLocalDate)}", $"start {Day(x.NewStartLocalDate)}, due {Day(x.NewDueLocalDate)}"),
                };
                events.Add((x.RecordedAt, new ClockChangeView(x.Kind, "user", x.CorrectedBy, names.GetValueOrDefault(x.CorrectedBy), x.RecordedAt, x.Reason, oldV, newV,
                    x.NewDueLocalDate < x.OldDueLocalDate, x.Cause), x.NewDueLocalDate));
            }

            foreach (var p in pauses.Where(p => p.ClockId == r.Id))
            {
                events.Add((p.PausedAt, new ClockChangeView("pause", ActorOf(p.PausedByKind), p.PausedBy, names.GetValueOrDefault(p.PausedBy), p.PausedAt, p.Reason, D(p.DueBefore), D(p.DueBefore)),
                    p.DueBefore));
                if (p.ResumedAt is { } resumed)
                    events.Add((resumed, new ClockChangeView(p.EndKind ?? "resume", ActorOf(p.ResumedByKind), p.ResumedBy, p.ResumedBy is { } rb ? names.GetValueOrDefault(rb) : null, resumed,
                        null, D(p.DueBefore), D(p.DueAfter)), p.DueAfter));
            }

            var ordered = new List<(DateTimeOffset At, ClockChangeView View, DateOnly? DueAfter)>(events);
            foreach (var e in extensions.Where(e => e.ClockId == r.Id)) ordered.Add((e.RequestedAt, new ClockChangeView("extension_" + e.Status, "user", e.RequestedBy,
                names.GetValueOrDefault(e.RequestedBy), e.RequestedAt, e.Reason, null, Day(e.NewDueLocalDate)), e.Status is ClockExtensionStatuses.Recorded or ClockExtensionStatuses.Approved
                ? e.NewDueLocalDate : null));
            ordered = [.. ordered.OrderBy(x => x.At)];
            // the due before each change: the started due, then each change's due after (an extension row stores only its new due)
            var original = started.GetValueOrDefault(r.Id, r.DueLocalDate!.Value);
            var prev = original;
            var changes = new List<ClockChangeView>();
            foreach (var (_, view, after) in ordered)
            {
                var shown = view.Kind.StartsWith("extension_", StringComparison.Ordinal) ? view with { OldValue = Day(prev) } : view;
                changes.Add(shown);
                if (after is { } a) prev = a;
            }

            var open = pauses.Where(p => p.ClockId == r.Id && p.ResumedAt == null).OrderBy(p => p.PausedAt).LastOrDefault();
            var at = r.DeadlineStatus == ClockPauseStatus.Paused && open is not null ? open.PausedAt : now;
            var today = SiteDateMath.ToSiteLocalDate(at, zone);
            var length = r.Variant is not null && v.VariantLength is { } vl ? vl : v.Length;
            result.Add(new SubjectClockView(r.Id, task.Id, task.SubjectId, t.Code, t.Name, r.DeadlineStatus!, r.StartLocalDate!.Value, r.DueLocalDate!.Value, original, zone,
                SiteDateMath.DaysBetween(today, r.DueLocalDate!.Value), r.Variant, r.Variant?.Replace('_', ' '), labels.GetValueOrDefault(t.Code) ?? t.StartEventCode ?? r.StartEventRef ?? string.Empty,
                r.StartEventRef, r.ClockTemplateVersion ?? v.Version, v.Citation, v.EffectiveFrom, length, v.Unit, r.SecondInputLocalDate, r.CapLocalDate, r.LateDiscovered,
                r.ClosedReasonKind, r.StartRecordReviewSince, r.Regulated, r.SourceRunId,
                [.. pauses.Where(p => p.ClockId == r.Id).OrderBy(p => p.PausedAt).Select(p => new ClockPauseSpan(p.Id, p.PausedAt, SiteDateMath.ToSiteLocalDate(p.PausedAt, zone), p.ResumedAt,
                    p.ResumedAt is { } ra ? SiteDateMath.ToSiteLocalDate(ra, zone) : null, p.Reason, p.PauseKind, p.EndKind, p.DaysShifted))],
                [.. extensions.Where(e => e.ClockId == r.Id).OrderBy(e => e.RequestedAt).Select(e => new ClockExtensionSpan(e.Id, e.Status, e.NewDueLocalDate, e.SubmittedOn,
                    e.SourcePackRecordId, e.CapLocalDate, e.RequestClockId, e.RequestedAt, e.Reason))],
                changes, informational.Contains(t.Code)));
        }

        return result;
    }

    private static string ActorOf(string? kind) => kind == ClockPauseKinds.User ? "user" : "system";

    private static string Day(DateOnly d) => d.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    private static string? D(DateOnly? d) => d is { } x ? Day(x) : null;
}
