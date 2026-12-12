using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Calculations.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// Clock templates (Run 4 R1a; PEN-01, PMS-21; Functional Spec Clocks v1 sections 4, 5, 6.1 and 7.1; Addendum D20). Organization-wide
/// configuration: reads need clocks.view, changes clocks.administer on all sites (route markers). State table 6.1: create (CT1) and
/// publish a new version (CT2) keep the template Active; retire (CT4) is terminal; a published version is never edited (409
/// clk_invalid_transition). Every change is audited in the request's transaction. Clock lengths are template DATA: this class holds no
/// clock length, cap or fixed date (NoLiteralClockLengthTests); the length maximum is rule data (clocks.engine / max_length).
/// </summary>
public sealed class ClockTemplateService(AppDbContext db, IAuditWriter audit, IActorContext actor, RuleLookup rules, ISiteCalendarReader calendars, ICalculationRegistry calculations, IRefusalAudit refusals)
    : IClockTemplateService
{
    public const string RuleSet = "clocks.engine";
    public const string MaxLengthKey = "max_length";
    public const string TryNotice = "Not saved. This does not create a clock.";

    private const string Entity = "Clock template";
    private const int NameMin = 3;
    private const int NameMax = 200;
    private const int TextMax = 500;
    private const int EventCodeMax = 120;
    private const int WarnThresholdsMax = 10;
    private static readonly System.Text.RegularExpressions.Regex CodePattern = new("^[a-z][a-z0-9_]{2,59}$", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>K550 (M085): a pack template code is namespaced by its pack ("test_pack.repair_30"), 3 to 120 characters.</summary>
    private static readonly System.Text.RegularExpressions.Regex PackCodePattern = new(@"^[a-z][a-z0-9_]*(\.[a-z0-9_]+)+$", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    private const int PackCodeMax = 120;
    private const string ChooseRegisteredEvent = "Choose a registered event.";

    private Guid Me => actor.ActorId;

    public async Task<IReadOnlyList<ClockTemplateSummary>> ListAsync(bool includeRetired, CancellationToken ct = default)
    {
        var templates = db.Set<ClockTemplate>().AsNoTracking();
        if (!includeRetired) templates = templates.Where(t => t.State == ClockTemplateStates.Active);
        var rows = await (from t in templates
                          join v in db.Set<ClockTemplateVersion>().AsNoTracking() on new { t.Id, V = t.CurrentVersion } equals new { Id = v.TemplateId, V = v.Version }
                          orderby t.Name
                          select new ClockTemplateSummary(t.Id, t.Code, t.Name, t.State, t.Regulated, t.CurrentVersion, v.Kind, v.Length, v.Unit, v.EffectiveFrom, v.CapDays, (int?)v.FixedMonth, (int?)v.FixedDay)).ToListAsync(ct);
        return rows;
    }

    public async Task<ClockTemplateView> GetAsync(Guid id, CancellationToken ct = default) => await ViewAsync(await FindAsync(id, ct), ct);

    public async Task<ClockTemplateView> CreateAsync(CreateClockTemplate request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var errors = new Dictionary<string, string[]>();
        if (!Ids.IsVersion7(request.Id)) errors["id"] = ["The id must be a version 7 UUID."];
        var code = request.Code?.Trim() ?? string.Empty;
        if (!CodePattern.IsMatch(code) && !(PackCodePattern.IsMatch(code) && code.Length <= PackCodeMax))
        {
            errors["code"] = ["Use 3 to 60 lowercase letters, digits or underscores, starting with a letter."];
        }
        var name = Clean(request.Name);
        if (name is null || name.Length is < NameMin or > NameMax) errors["name"] = [$"Use {NameMin} to {NameMax} characters."];
        var startEvent = Clean(request.StartEventCode);
        if (startEvent is { Length: > EventCodeMax }) errors["startEventCode"] = [$"Keep the event code to {EventCodeMax} characters."];
        else if (startEvent is not null && !IsRegisteredStartEvent(startEvent)) errors["startEventCode"] = [ChooseRegisteredEvent]; // PEN-07-AC6
        var policy = Clean(request.RepeatEventPolicy) ?? ClockRepeatPolicies.EarliestWins;
        if (!ClockRepeatPolicies.All.Contains(policy)) errors["repeatEventPolicy"] = ["Choose earliest_wins or each_event."];
        string? filter = null;
        if (request.StartEventFilter is { } f && f.ValueKind is not (System.Text.Json.JsonValueKind.Null or System.Text.Json.JsonValueKind.Undefined))
        {
            if (f.ValueKind != System.Text.Json.JsonValueKind.Object) errors["startEventFilter"] = ["The start event filter is an object of payload values."];
            else if (startEvent is null) errors["startEventFilter"] = ["A start event filter needs a start event."];
            else filter = f.GetRawText();
        }
        var reason = Clean(request.Reason);
        if (reason is { Length: > TextMax }) errors["reason"] = [$"Keep the reason to {TextMax} characters."];
        if (request.Version is null) errors["version"] = ["Enter the rule of the first version."];
        if (errors.Count > 0) throw new ValidationException(errors);

        var today = await BusinessDate.TodayAsync(db, ct);
        var v = await BuildVersionAsync(request.Version!, request.Regulated, today, null, ct);
        if (request.NextTemplateId is { } next && !await db.Set<ClockTemplate>().AnyAsync(t => t.Id == next && t.State == ClockTemplateStates.Active, ct))
        {
            throw new ValidationException("nextTemplateId", "Choose an active clock template of this organization.");
        }

        if (await db.Set<ClockTemplate>().AnyAsync(t => t.Code == code, ct)) throw new CodedException(409, ClockCodes.CodeTaken, "Another clock template already uses this code.");

        var t = new ClockTemplate
        {
            Id = request.Id, Code = code, Name = name!, State = ClockTemplateStates.Active, Regulated = request.Regulated, StartEventCode = startEvent,
            NextTemplateId = request.NextTemplateId, CurrentVersion = 1, RepeatEventPolicy = policy, StartEventFilter = filter,
        };
        db.Add(t);
        await db.SaveChangesAsync(ct);
        v.TemplateId = t.Id;
        v.Version = 1;
        v.Reason = reason;
        db.Add(v);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(ClockEvents.TemplateCreated, ClockEntityTypes.Template, t.Id, null,
            new
            {
                code = t.Code, name = t.Name, regulated = t.Regulated, start_event_code = t.StartEventCode, next_template_id = t.NextTemplateId, version = 1, version_id = v.Id, rule = Snapshot(v),
                repeat_event_policy = t.RepeatEventPolicy, start_event_filter = filter,
            },
            reason), ct);
        return await GetAsync(t.Id, ct);
    }

    public async Task<ClockTemplateView> PublishVersionAsync(Guid id, PublishClockVersion request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var t = await FindAsync(id, ct, track: true);
        if (request.RowVersion != t.RowVersion) throw new ConcurrencyException(await ViewAsync(t, ct));
        if (t.State != ClockTemplateStates.Active) throw new CodedException(409, ClockCodes.InvalidTransition, "A retired clock template cannot get a new version. Create a new template.");
        // Run 13b R2 (F1510, RS-14; HR6 one owner of a regulated limit): a regulated clock template a pack provisioned changes only by a pack content
        // version (adopted by an administrator), never by a hand-published version of the organization
        // Run 13b R3 (HCF-48-AC1, F1550, RS): a non-person changing a regulated pack clock is refused person-only FIRST, with one refusal row
        // in its own unit (a person still meets the pack-owned rule below)
        if (t.Regulated && !RegulatedActorGuard.IsAllowed(actor.ActorKind, actor.Source))
        {
            await refusals.WriteAsync(new AuditEntry(RegulatedActorGuard.RefusedEvent, ClockEntityTypes.Template, t.Id, null,
                new { action = "publish_version", template_code = t.Code, actor_kind = ActorKinds.ToDb(actor.ActorKind), source = actor.Source, code = RegulatedActorGuard.Code }, null), ct);
            throw new CodedException(403, RegulatedActorGuard.Code, RegulatedActorGuard.Message);
        }

        if (t.Regulated && t.PackId is not null)
            throw new CodedException(409, ClockCodes.PackOwnedTemplate, "This regulated clock template belongs to a pack: its rule changes only with a new pack content version.");
        var reason = Clean(request.Reason);
        if (reason is null) throw new ValidationException("reason", "Say why a new version is published.");
        if (reason.Length > TextMax) throw new ValidationException("reason", $"Keep the reason to {TextMax} characters.");
        if (request.Version is null) throw new ValidationException("version", "Enter the rule of the new version.");

        var current = await db.Set<ClockTemplateVersion>().SingleAsync(x => x.TemplateId == t.Id && x.Version == t.CurrentVersion, ct);
        var today = await BusinessDate.TodayAsync(db, ct);
        var v = await BuildVersionAsync(request.Version, t.Regulated, today, current, ct);

        // CT2 write order (M046): close the open version, insert the new one, bump current_version
        current.EffectiveTo = v.EffectiveFrom.AddDays(-1);
        await db.SaveChangesAsync(ct);
        v.TemplateId = t.Id;
        v.Version = t.CurrentVersion + 1;
        v.Reason = reason;
        db.Add(v);
        await db.SaveChangesAsync(ct);
        var old = t.CurrentVersion;
        t.CurrentVersion = v.Version;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(ClockEvents.TemplateVersioned, ClockEntityTypes.Template, t.Id,
            new { version = old, version_id = current.Id, effective_to = current.EffectiveTo, rule = Snapshot(current) },
            new { version = v.Version, version_id = v.Id, effective_from = v.EffectiveFrom, rule = Snapshot(v), migration = false }, reason), ct);
        return await GetAsync(t.Id, ct);
    }

    public async Task<ClockTemplateView> RetireAsync(Guid id, RetireClockTemplate request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var t = await FindAsync(id, ct, track: true);
        if (request.RowVersion != t.RowVersion) throw new ConcurrencyException(await ViewAsync(t, ct));
        if (t.State != ClockTemplateStates.Active) throw new CodedException(409, ClockCodes.InvalidTransition, "This clock template is already retired.");
        var reason = Clean(request.Reason);
        if (reason is null) throw new ValidationException("reason", "Say why the template is retired.");
        if (reason.Length > TextMax) throw new ValidationException("reason", $"Keep the reason to {TextMax} characters.");
        t.State = ClockTemplateStates.Retired;
        t.RetiredAt = DateTimeOffset.UtcNow;
        t.RetiredBy = Me;
        t.RetireReason = reason;
        await db.SaveChangesAsync(ct);
        // CT4: open clocks continue on their version; chain templates pointing to this one are listed in the payload
        var chained = await db.Set<ClockTemplate>().Where(x => x.NextTemplateId == t.Id && x.State == ClockTemplateStates.Active).Select(x => x.Code).ToListAsync(ct);
        var running = await db.Set<WorkOrderClock>().CountAsync(c => c.ClockTemplateId == t.Id && c.DeadlineStatus != null &&
            (c.DeadlineStatus == "running" || c.DeadlineStatus == "extended" || c.DeadlineStatus == "breached"), ct);
        await audit.WriteAsync(new AuditEntry(ClockEvents.TemplateRetired, ClockEntityTypes.Template, t.Id, new { state = ClockTemplateStates.Active },
            new { state = t.State, code = t.Code, open_clocks_continue = running, chained_from = chained }, reason), ct);
        return await GetAsync(t.Id, ct);
    }

    public async Task<TryClockResult> TryAsync(TryClockRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Version is null) throw new ValidationException("version", "Enter the rule to try.");
        var calendar = await calendars.ForSiteAsync(request.SiteId, ct) ?? throw new NotFoundException("Site");
        var rule = ToRule(request.Version);
        var errors = await RuleErrorsAsync(request.Version, rule, regulated: false, citation: null, ct);
        if (errors.Count > 0) throw new ValidationException(errors);
        if (rule.Unit == ClockHourUnit.Hours)
        {
            // Run 9 R1b (PEN-02 Design): an hour rule counts from the start instant (StartAt, else the start of the local start date)
            var startAt = request.StartAt ?? SiteDateMath.StartOfLocalDay(request.StartLocalDate, calendar.TimeZone);
            var instant = ClockInstantMath.ComputeDueInstant(rule, startAt, calendar.TimeZone);
            return new TryClockResult(instant.DueLocalDate, null, false, null, calendar.TimeZone, false, instant.Explanation, TryNotice, instant.DueAt,
                ClockInstantMath.FormatLocal(instant.DueAt, calendar.TimeZone));
        }

        var due = Compute(rule, request.StartLocalDate, calendar, request.SecondInputLocalDate);
        var lines = due.Explanation.Concat(ClockInstantMath.RuleNotes(rule, request.StartLocalDate, request.SecondInputLocalDate)).ToList(); // PEN-01-AC16
        return new TryClockResult(due.Due, due.Cap, due.CapWon, due.CompleteBefore, calendar.TimeZone, due.CalendarAssumed, lines, TryNotice);
    }

    public async Task<ClockTemplateVersionView> VersionForStartAsync(Guid templateId, DateOnly startLocalDate, CancellationToken ct = default)
    {
        var t = await FindAsync(templateId, ct);
        if (t.State != ClockTemplateStates.Active) throw new CodedException(409, ClockCodes.InvalidTransition, "This clock template is retired; no new clock can start from it.");
        var v = await db.Set<ClockTemplateVersion>().AsNoTracking()
            .Where(x => x.TemplateId == t.Id && x.EffectiveFrom <= startLocalDate && (x.EffectiveTo == null || x.EffectiveTo >= startLocalDate))
            .OrderByDescending(x => x.Version).FirstOrDefaultAsync(ct)
            ?? throw new CodedException(409, ClockCodes.NotEffective, $"No version of this clock template applies to a start on {startLocalDate:yyyy-MM-dd}.");
        return (await VersionViewsAsync([v], ct))[0];
    }

    /// <summary>ComputeDue with its refusals mapped to field errors (422), never a 500.</summary>
    internal static ClockDue Compute(ClockRule rule, DateOnly start, CalendarView? calendar, DateOnly? second)
    {
        try
        {
            return ClockComputation.ComputeDue(rule, start, calendar, second);
        }
        catch (ClockRuleException e)
        {
            throw new ValidationException(e.Field, e.Message);
        }
    }

    internal static ClockRule ToRule(ClockTemplateVersionInput i) => new(
        i.Kind?.Trim() ?? string.Empty, i.Unit?.Trim() ?? string.Empty, i.Length, i.CapDays, i.CapAnchor?.Trim() ?? ClockCapAnchors.Start, i.FixedMonth, i.FixedDay,
        i.FixedYearOffset ?? 0, i.StartDayCounts ?? false, i.EndInclusive ?? true, i.Roll?.Trim() ?? ClockRolls.None);

    internal static ClockRule ToRule(ClockTemplateVersion v) => new(
        v.Kind, v.Unit, v.Length, v.CapDays, v.CapAnchor, v.FixedMonth, v.FixedDay, v.FixedYearOffset, v.StartDayCounts, v.EndInclusive, v.Roll,
        v.CapMonths, v.LengthAnchor); // Run 14 R3 (M232, F1332)

    /// <summary>
    /// Run 14 R4 (REF-40, REF-46; M238): the rule of a version for a clock running <paramref name="variant"/>: the variant length replaces the
    /// length and the variant cap (when the version has one) replaces the cap in days. No variant, or a version without a variant length, is the
    /// version's own rule.
    /// </summary>
    internal static ClockRule ToRule(ClockTemplateVersion v, string? variant) =>
        variant is null || v.VariantLength is not { } length ? ToRule(v) : ToRule(v) with { Length = length, CapDays = v.VariantCapDays ?? v.CapDays };

    private async Task<ClockTemplateVersion> BuildVersionAsync(ClockTemplateVersionInput input, bool regulated, DateOnly today, ClockTemplateVersion? previous, CancellationToken ct)
    {
        var rule = ToRule(input);
        var citation = Clean(input.Citation);
        var errors = await RuleErrorsAsync(input, rule, regulated, citation, ct);
        if (citation is { Length: > TextMax }) errors["citation"] = [$"Keep the citation to {TextMax} characters."];
        var warn = (input.WarnLeadDays ?? []).Distinct().OrderByDescending(x => x).ToArray();
        if (warn.Any(x => x <= 0)) errors["warnLeadDays"] = ["Warning thresholds are whole days greater than 0."];
        else if (warn.Length > WarnThresholdsMax) errors["warnLeadDays"] = [$"Name at most {WarnThresholdsMax} warning thresholds."];
        if (input.ExtensionMaxCount is < 0) errors["extensionMaxCount"] = ["The number of extensions cannot be negative."];
        if (input.ExtensionCapDays is <= 0) errors["extensionCapDays"] = ["The extension limit must be greater than 0."];
        var from = input.EffectiveFrom ?? today;
        if (previous is not null)
        {
            // fork K27 (DBE S4): a new version starts after the current one started and not in the past, so the current one closes the day before
            // PEN-05-AC5 (QA R1b reading): "not in the past" is checked first
            if (from < today) errors["effectiveFrom"] = ["A new version cannot start in the past; running clocks keep their version."];
            else if (from <= previous.EffectiveFrom) errors["effectiveFrom"] = [$"The new version must start after {previous.EffectiveFrom:yyyy-MM-dd}, when the current version started."];
        }

        if (errors.Count > 0) throw new ValidationException(errors);
        if (input.EscalationRoleId is { } role && !await db.Set<Role>().AnyAsync(r => r.Id == role, ct))
        {
            throw new ValidationException("escalationRoleId", "Choose a role of this organization.");
        }

        return new ClockTemplateVersion
        {
            Id = Ids.New(), Kind = rule.Kind, Unit = rule.Unit, Length = rule.Length, CapDays = rule.CapDays, CapAnchor = rule.CapAnchor,
            FixedMonth = (short?)rule.FixedMonth, FixedDay = (short?)rule.FixedDay, FixedYearOffset = (short)rule.FixedYearOffset,
            StartDayCounts = rule.StartDayCounts, EndInclusive = rule.EndInclusive, Roll = rule.Roll, Citation = citation, EffectiveFrom = from,
            WarnLeadDays = warn, EscalationRoleId = input.EscalationRoleId, ExtensionMaxCount = input.ExtensionMaxCount ?? 0, ExtensionCapDays = input.ExtensionCapDays,
            PublishedBy = Me, PublishedAt = DateTimeOffset.UtcNow,
            WarnLeadHours = [.. (input.WarnLeadHours ?? []).Distinct().OrderByDescending(x => x)], EscalationHours = [.. (input.EscalationHours ?? []).Distinct().Order()],
            PauseAllowed = input.PauseAllowed ?? false, PauseReasonRequired = input.PauseReasonRequired ?? true, PauseEventCode = Clean(input.PauseEventCode),
            ResumeEventCode = Clean(input.ResumeEventCode), PauseExtendsCap = input.PauseExtendsCap ?? false, MinWaitLength = input.MinWaitLength, MinWaitUnit = Clean(input.MinWaitUnit),
            EarlyClose = Clean(input.EarlyClose),
        };
    }

    /// <summary>
    /// The rule's field errors: the Run 4 checks (ClockComputation.Validate) and the Run 9 R1b ones: hours only for duration templates, 1 to
    /// clocks.engine max_length_hours (PEN-02-AC4); warning leads shorter than the length; the pause rule with registered event codes; the
    /// minimum wait all-or-none (PEN-03-AC7). Limits are rule or template data.
    /// </summary>
    private async Task<Dictionary<string, string[]>> RuleErrorsAsync(ClockTemplateVersionInput input, ClockRule rule, bool regulated, string? citation, CancellationToken ct)
    {
        var max = await rules.IntAsync(RuleSet, MaxLengthKey, ct);
        var hours = rule.Unit == ClockHourUnit.Hours;
        var checkedRule = hours ? rule with { Unit = ClockUnits.Days, Length = 1 } : rule;
        var errors = ClockComputation.Validate(checkedRule, max, regulated, citation).ToDictionary(e => e.Key, e => new[] { e.Value });
        var warnH = (input.WarnLeadHours ?? []).Distinct().ToArray();
        var escH = (input.EscalationHours ?? []).Distinct().ToArray();
        if (hours)
        {
            errors.Remove("unit");
            if (rule.Kind != ClockKinds.Duration) errors["unit"] = ["Hours are allowed only for duration templates."];
            var maxHours = await rules.IntAsync(ClockRun9RuleKeys.ClockRuleSet, ClockRun9RuleKeys.MaxLengthHours, ct);
            if (rule.Length < 1 || rule.Length > maxHours) errors["length"] = [$"Length must be 1 to {maxHours} hours."];
            if (warnH.Any(x => x <= 0)) errors["warnLeadHours"] = ["Warning leads are whole hours greater than 0."];
            else if (warnH.Any(x => x >= rule.Length)) errors["warnLeadHours"] = ["A warning lead must be shorter than the clock length."];
            else if (warnH.Length > WarnThresholdsMax) errors["warnLeadHours"] = [$"Name at most {WarnThresholdsMax} warning leads."];
            if (escH.Any(x => x <= 0)) errors["escalationHours"] = ["Escalation steps are whole hours greater than 0."];
            else if (escH.Length > WarnThresholdsMax) errors["escalationHours"] = [$"Name at most {WarnThresholdsMax} escalation steps."];
            if ((input.WarnLeadDays ?? []).Count > 0) errors["warnLeadDays"] = ["An hour clock warns in hours (warnLeadHours)."];
        }
        else
        {
            if (warnH.Length > 0) errors["warnLeadHours"] = ["Warning leads in hours apply only to hour clocks."];
            if (escH.Length > 0) errors["escalationHours"] = ["Escalation steps in hours apply only to hour clocks."];
        }

        var pauseAllowed = input.PauseAllowed ?? false;
        foreach (var (field, code) in new[] { ("pauseEventCode", Clean(input.PauseEventCode)), ("resumeEventCode", Clean(input.ResumeEventCode)) })
        {
            if (code is null) continue;
            if (!pauseAllowed) errors[field] = ["Pause and resume events need a rule that allows a pause."];
            else if (code.Length > EventCodeMax || ClockEventCodes.PauseActionOf(code) is null) errors[field] = [ChooseRegisteredEvent];
        }

        var waitUnit = Clean(input.MinWaitUnit);
        var mode = Clean(input.EarlyClose);
        if (input.MinWaitLength is not null || waitUnit is not null || mode is not null)
        {
            if (input.MinWaitLength is not > 0) errors["minWaitLength"] = ["Enter the minimum wait (greater than 0) with its unit and early-close mode."];
            if (waitUnit is not (ClockHourUnit.Hours or ClockUnits.Days)) errors["minWaitUnit"] = ["Choose hours or days for the minimum wait."];
            if (mode is null || !ClockEarlyCloseModes.All.Contains(mode)) errors["earlyClose"] = ["Choose the early-close mode of the minimum wait: block or reason."];
        }

        return errors;
    }

    /// <summary>PEN-07-AC6: an allow-listed event code, or "calc.&lt;event&gt;" declared by a registered calculation.</summary>
    private bool IsRegisteredStartEvent(string code)
    {
        if (ClockEventCodes.AuditEventOf.ContainsKey(code)) return true;
        if (!ClockEventCodes.IsCalc(code)) return false;
        var name = code[ClockEventCodes.CalcPrefix.Length..];
        return calculations.All.Any(c => c.Descriptor.Events.Any(e => string.Equals(e.EventName, name, StringComparison.Ordinal)));
    }

    private static object Snapshot(ClockTemplateVersion v) => new
    {
        kind = v.Kind, unit = v.Unit, length = v.Length, cap_days = v.CapDays, cap_anchor = v.CapAnchor, fixed_month = v.FixedMonth, fixed_day = v.FixedDay,
        fixed_year_offset = v.FixedYearOffset, start_day_counts = v.StartDayCounts, end_inclusive = v.EndInclusive, roll = v.Roll, citation = v.Citation,
        effective_from = v.EffectiveFrom, warn_lead_days = v.WarnLeadDays, escalation_role_id = v.EscalationRoleId, extension_max_count = v.ExtensionMaxCount,
        extension_cap_days = v.ExtensionCapDays, warn_lead_hours = v.WarnLeadHours, escalation_hours = v.EscalationHours, pause_allowed = v.PauseAllowed,
        pause_reason_required = v.PauseReasonRequired, pause_event_code = v.PauseEventCode, resume_event_code = v.ResumeEventCode, pause_extends_cap = v.PauseExtendsCap,
        min_wait_length = v.MinWaitLength, min_wait_unit = v.MinWaitUnit, early_close = v.EarlyClose,
    };

    private async Task<ClockTemplate> FindAsync(Guid id, CancellationToken ct, bool track = false)
    {
        var q = track ? db.Set<ClockTemplate>() : db.Set<ClockTemplate>().AsNoTracking();
        return await q.SingleOrDefaultAsync(t => t.Id == id, ct) ?? throw new NotFoundException(Entity);
    }

    private async Task<ClockTemplateView> ViewAsync(ClockTemplate t, CancellationToken ct)
    {
        var versions = await db.Set<ClockTemplateVersion>().AsNoTracking().Where(v => v.TemplateId == t.Id).OrderByDescending(v => v.Version).ToListAsync(ct);
        var views = await VersionViewsAsync(versions, ct);
        var current = views.First(v => v.Version == t.CurrentVersion);
        System.Text.Json.JsonElement? filter = t.StartEventFilter is null ? null : System.Text.Json.JsonDocument.Parse(t.StartEventFilter).RootElement.Clone();
        return new ClockTemplateView(t.Id, t.Code, t.Name, t.State, t.Regulated, t.StartEventCode, t.NextTemplateId, t.RowVersion, current, views, t.RepeatEventPolicy, filter);
    }

    private async Task<List<ClockTemplateVersionView>> VersionViewsAsync(IReadOnlyList<ClockTemplateVersion> versions, CancellationToken ct)
    {
        var userIds = versions.Select(v => v.PublishedBy).Distinct().ToList();
        var names = await db.Set<AppUser>().AsNoTracking().Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        return versions.Select(v => new ClockTemplateVersionView(v.Id, v.Version, v.Kind, v.Unit, v.Length, v.CapDays, v.CapAnchor, v.FixedMonth, v.FixedDay, v.FixedYearOffset,
            v.StartDayCounts, v.EndInclusive, v.Roll, v.Citation, v.EffectiveFrom, v.EffectiveTo, v.WarnLeadDays, v.EscalationRoleId, v.ExtensionMaxCount, v.ExtensionCapDays,
            v.PublishedBy, names.GetValueOrDefault(v.PublishedBy), v.PublishedAt, v.Reason, v.WarnLeadHours, v.EscalationHours, v.PauseAllowed, v.PauseReasonRequired, v.PauseEventCode,
            v.ResumeEventCode, v.PauseExtendsCap, v.MinWaitLength, v.MinWaitUnit, v.EarlyClose)).ToList();
    }

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}
