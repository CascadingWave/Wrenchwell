using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Config.Contracts;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Retention;

/// <summary>Stamping and hold checks (A8 amended): retain_until stamped once from the longest applicable rule, never shortened.</summary>
public sealed class RetentionStamper(AppDbContext db, IClock clock, IServiceProvider services) : IRetentionStamper
{
    public async Task<bool> StampAsync(string recordTypeCode, Guid recordId, DateTimeOffset triggerOccurredAt, CancellationToken ct = default)
    {
        var orgId = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var type = await db.Set<RecordType>().SingleAsync(t => t.Code == recordTypeCode, ct);
        var triggerDate = await BusinessDate.DateOfAsync(db, triggerOccurredAt, ct);
        var policy = await LongestApplicableAsync(db, type.Id, triggerDate, ct);
        if (policy is null) return false; // D32: no approved policy, no stamp; the record is kept
        // Run 14 R6 (K3, CS13-23; spec 3.3, RS retention): a record a slot policy applies to is the slot pass's alone: no end date here while any
        // applicable slot is unanchored (a vehicle work order before its disposal, a refrigerant work order before the appliance's retire date)
        if (await services.GetRequiredService<RetentionSlotPass>().AppliesAsync(type, recordId, triggerDate, ct)) return false;
        // Run 9 R2 (PEN-16): an evaluated anchor (later_of with its second event, linked with its relation) is stamped by the daily pass once
        // every anchor date exists (RetentionService.RunEligibilityAsync); until then the record has no stamp and is not purgeable
        if (RetentionAnchorRules.IsResolvable(policy)) return false;
        var until = Until(policy, triggerDate);
        var existing = await db.Set<RetentionStamp>().SingleOrDefaultAsync(s => s.RecordTypeId == type.Id && s.RecordId == recordId, ct);
        if (existing is null)
        {
            db.Add(new RetentionStamp
            {
                OrgId = orgId, Id = Ids.New(), RecordTypeId = type.Id, RecordId = recordId, TriggerOccurredAt = triggerOccurredAt,
                PolicyId = policy.Id, PolicyVersion = policy.Version, RetainUntil = until, StampedAt = clock.UtcNow,
            });
        }
        else if (until > existing.RetainUntil)
        {
            // a longer rule lengthens; a shorter one never shrinks (tg_retention_stamp_monotonic also enforces it)
            existing.RetainUntil = until;
            existing.PolicyId = policy.Id;
            existing.PolicyVersion = policy.Version;
        }

        await db.SaveChangesAsync(ct);
        return true;
    }

    public async Task<bool> IsHeldAsync(string recordTypeCode, Guid recordId, CancellationToken ct = default)
    {
        var type = await db.Set<RecordType>().SingleAsync(t => t.Code == recordTypeCode, ct);
        return await db.Set<LegalHold>().AnyAsync(h => h.ReleasedAt == null &&
            ((h.ScopeRecordId == recordId && h.ScopeKind != "record_type_range") || (h.ScopeKind == "record_type_range" && h.ScopeRecordTypeId == type.Id)), ct);
    }

    /// <summary>The longest approved policy effective on the date (platform default, pack default or organization override).</summary>
    internal static async Task<RetentionPolicy?> LongestApplicableAsync(AppDbContext db, Guid recordTypeId, DateOnly on, CancellationToken ct) =>
        (await ApplicableAsync(db, recordTypeId, on, ct)).OrderByDescending(p => Until(p, on)).FirstOrDefault();

    /// <summary>The approved policies in force on the date, the latest version per scope (an acknowledged override replaces its floor, PEN-15).</summary>
    internal static async Task<List<RetentionPolicy>> ApplicableAsync(AppDbContext db, Guid recordTypeId, DateOnly on, CancellationToken ct)
    {
        var candidates = await db.Set<RetentionPolicy>()
            .Where(p => p.RecordTypeId == recordTypeId && p.EffectiveFrom <= on && (p.EffectiveTo == null || p.EffectiveTo > on))
            .ToListAsync(ct);
        // Run 13 R3 (FL6, FL36): the slot policies (slot 2, a class filter, a field-date anchor) are evaluated by the slot pass, never here
        candidates = [.. candidates.Where(p => !RetentionSlotPass.IsSlotPolicy(p))];
        // Run 9 R2 (PEN-15, K513, D20): an acknowledged shorter override in force replaces the source floor it acknowledged, for stamps whose
        // date is on or after the acknowledgment's effective date only (earlier stamps keep their date; the monotonic trigger is kept)
        if (db.ScopeOrgId is not null && candidates.Any(p => p.Scope == "pack_default"))
        {
            var acks = await db.Set<RetentionAcknowledgment>().AsNoTracking()
                .Where(a => a.RecordTypeId == recordTypeId && a.Status == RetentionAcknowledgmentStates.Applied && a.EffectiveFrom <= on)
                .Select(a => new { a.FloorPolicyId, a.PolicyId }).ToListAsync(ct);
            var replaced = acks.Where(a => candidates.Any(c => c.Id == a.PolicyId)).Select(a => a.FloorPolicyId).ToHashSet();
            candidates = [.. candidates.Where(c => !replaced.Contains(c.Id))];
        }

        // latest version per scope applies; across scopes the longest period wins (the caller orders)
        return [.. candidates.GroupBy(p => (p.Scope, p.OrgId, p.ClockSlot, p.AppliesToClassCode)).Select(g => g.OrderByDescending(p => p.Version).First())];
    }

    /// <summary>
    /// "Eligible: never" (PEN-16-AC2, decision D10a fail keep): the retain-until of a record whose policy anchor the engine
    /// cannot evaluate. It never passes, so the eligibility run never marks the record eligible and the purge guard
    /// (rules.tg_guard_retention_delete: retain_until before today) never lets it go. Stored as the largest date.
    /// </summary>
    public static readonly DateOnly NeverEligible = DateOnly.MaxValue;

    /// <summary>
    /// The retain-until a policy gives a record whose trigger event fell on <paramref name="trigger"/> (PEN-16): own_event =
    /// trigger date + period; later_of and linked_record_event are not evaluated (Addendum D17) and keep the record.
    /// </summary>
    [RuleGoverned]
    public static DateOnly Until(RetentionPolicy policy, DateOnly trigger) =>
        RetentionAnchorKinds.IsEvaluated(policy.AnchorKind) ? RetainUntil(trigger, policy.PeriodValue, policy.PeriodUnit) : NeverEligible;

    [RuleGoverned]
    public static DateOnly RetainUntil(DateOnly trigger, int periodValue, string periodUnit) => periodUnit switch
    {
        "day" => trigger.AddDays(periodValue),
        "month" => trigger.AddMonths(periodValue),
        "year" => trigger.AddYears(periodValue),
        _ => throw new InvalidOperationException($"unknown period unit {periodUnit}"),
    };
}

/// <summary>
/// Policies, proposals (D33), stamps, legal holds, purge policies and purge execution (PLT-23, PLT-47 purge part).
/// Creator-cannot-approve is on for retention changes, hold release and purge approval (D34).
/// </summary>
public sealed class RetentionService(AppDbContext db, ActorContext actor, IAuditWriter audit, IClock clock, IRetentionStamper stamper, IApprovalPolicy approvals,
    IEnumerable<IPurgeObserver> purgeObservers, PackTypeCatalog catalog, RetentionAnchors anchors, IAccessEvaluator accessEvaluator,
    IRecordVisibility visibility, PackRecordAccess recordAccess, RecordsSideEffects side, RetentionSlotPass slots)
{
    private const string ProposalItem = "retention_policy_proposal";

    /// <summary>
    /// The record types an administrator works with (SCR-AUD-005): every type that does not follow another, plus a following type
    /// that is itself followed (Run 3 R5b, PEN-13-AC1: comment follows its request yet carries its own revisions, mentions and
    /// attachments, so it is listed). Plain child tables of one record (attachments, history rows) stay off the list.
    /// </summary>
    /// <para>Run 9 R2 (K517, AM-12-AC2, PEN-15-AC4): a pack type is listed only when its pack is on for the organization or one of its sites; a pack
    /// type carries its pack code, the source floor and citation of its pack default policy, its default signature level and, when an
    /// acknowledged shorter override is in force, the line "Shorter than the source floor, acknowledged by (name) on (date)".</para>
    public async Task<IReadOnlyList<RecordTypeView>> RecordTypesAsync(CancellationToken ct = default)
    {
        var types = await db.Set<RecordType>().AsNoTracking().Where(t => t.FollowsRecordTypeId == null || db.Set<RecordType>().Any(c => c.FollowsRecordTypeId == t.Id))
            .OrderBy(t => t.Name).ToListAsync(ct);
        var sites = await db.Set<Site>().AsNoTracking().Select(s => s.Id).ToListAsync(ct);
        // Run 12 R6 (SAF-68 AC2/AC3, QA assumption 38a): a pack type of any table (a pack permit type too) is offered while its pack is on
        var onPacks = await PacksOnAsync(types.Where(t => t.PackCode is not null).Select(t => t.PackCode!).Distinct().ToList(), sites, ct);
        // Run 12 R6b (R6-D4, F1018; PEN-32, Gate 4 V1): a pack type hidden from the caller looks absent here as on GET /pack-records/types, so every
        // pack-coded type this page lists answers its signature levels (a hidden type's levels stay the unknown-type 404)
        var hiddenTypes = await visibility.HiddenTypesAsync(ct);
        types = [.. types.Where(t => t.PackCode is null || (onPacks.Contains(t.PackCode) && !hiddenTypes.Contains(t.Code)))];
        var packTypes = types.Where(t => t.PackCode is not null).Select(t => t.Id).ToList();
        var defaults = await db.Set<RetentionPolicy>().AsNoTracking().Where(p => p.OrgId == null && p.Scope == PackDefaultScope && packTypes.Contains(p.RecordTypeId))
            .OrderByDescending(p => p.Version).ToListAsync(ct);
        var acks = await (from a in db.Set<RetentionAcknowledgment>().AsNoTracking()
                          join u in db.Set<AppUser>().AsNoTracking() on a.AcknowledgedBy equals u.Id
                          where a.Status == RetentionAcknowledgmentStates.Applied
                          orderby a.AcknowledgedAt descending
                          select new { a.RecordTypeId, a.AcknowledgedAt, a.PolicyId, u.FullName }).ToListAsync(ct);
        // R-FIX2 R2-7: the banner shows only while the acknowledged override is the organization override in force (the latest version in force
        // today). Run 9 R3-FIX Y1: no override in force today (a future-dated one only) means no banner
        var today = await TodayAsync(ct);
        var overrides = await db.Set<RetentionPolicy>().AsNoTracking().Where(p => p.OrgId != null && p.Scope == "org_override" && packTypes.Contains(p.RecordTypeId))
            .Select(p => new { p.Id, p.RecordTypeId, p.Version, p.EffectiveFrom, p.EffectiveTo }).ToListAsync(ct);
        var result = new List<RecordTypeView>();
        foreach (var t in types)
        {
            var floor = defaults.FirstOrDefault(p => p.RecordTypeId == t.Id);
            var mine = overrides.Where(p => p.RecordTypeId == t.Id).ToList();
            var inForce = mine.Where(p => p.EffectiveFrom <= today && (p.EffectiveTo == null || p.EffectiveTo > today)).MaxBy(p => p.Version)?.Id;
            var ack = acks.FirstOrDefault(a => a.RecordTypeId == t.Id && a.PolicyId is not null && a.PolicyId == inForce);
            var banner = ack is null ? null : $"Shorter than the source floor, acknowledged by {ack.FullName} on {await BusinessDate.DateOfAsync(db, ack.AcknowledgedAt, ct):yyyy-MM-dd}";
            result.Add(new RecordTypeView(t.Id, t.Code, t.Name, t.OwningModule, t.TableName, t.TriggerEvent, t.PurgeSupported, t.Description, t.Regulated, t.PackCode,
                floor?.SourceFloorValue, floor?.SourceFloorUnit, floor?.SourceCitation, t.SignatureLevel, banner));
        }

        return result;
    }

    private const string PackDefaultScope = "pack_default";
    private const string PlatformDefaultScope = "platform_default";
    private const int AckReasonMin = 10;
    private const int AckReasonMax = 1000;

    /// <summary>"1 year", "6 months": a period as the floor refusal says it.</summary>
    private static string Period(int value, string unit) => $"{value} {unit}{(value == 1 ? string.Empty : "s")}";

    private Task<DateOnly> TodayAsync(CancellationToken ct) => BusinessDate.DateOfAsync(db, clock.UtcNow, ct); // K575: the R2 date paths read IClock

    public async Task<IReadOnlyList<PolicyView>> PoliciesAsync(Guid? recordTypeId, string? scope, CancellationToken ct = default)
    {
        var today = await BusinessDate.TodayAsync(db, ct);
        var q = from p in db.Set<RetentionPolicy>()
                join t in db.Set<RecordType>() on p.RecordTypeId equals t.Id
                join u in db.Set<AppUser>() on p.ApprovedBy equals (Guid?)u.Id into us
                from u in us.DefaultIfEmpty()
                select new { p, t, ApprovedByName = u == null ? null : u.FullName };
        if (recordTypeId is { } rt) q = q.Where(x => x.p.RecordTypeId == rt);
        if (!string.IsNullOrWhiteSpace(scope)) q = q.Where(x => x.p.Scope == scope);
        // Run 12 Gate 4 (CSE-26, F1027): a record type hidden from the caller has no policies here (filtered by its id: the answer of a random id)
        var hiddenTypes = (await visibility.HiddenTypesAsync(ct)).ToList();
        if (hiddenTypes.Count > 0) q = q.Where(x => !hiddenTypes.Contains(x.t.Code));
        var rows = await q.OrderBy(x => x.t.Name).ThenByDescending(x => x.p.Version).ToListAsync(ct);
        var current = new HashSet<Guid>();
        foreach (var g in rows.GroupBy(r => r.t.Id))
        {
            var applies = await RetentionStamper.LongestApplicableAsync(db, g.Key, today, ct);
            if (applies is not null) current.Add(applies.Id);
        }

        return rows.Select(x => new PolicyView(x.p.Id, x.t.Id, x.t.Code, x.t.Name, x.p.PeriodValue, x.p.PeriodUnit, x.p.TriggerEvent, x.p.Basis, x.p.SourceCitation,
            x.p.Version, x.p.EffectiveFrom, x.p.EffectiveTo, x.p.Scope, x.p.ApprovedBy, x.ApprovedByName, current.Contains(x.p.Id),
            x.p.AnchorKind, x.p.AnchorEvent, !RetentionAnchorKinds.IsEvaluated(x.p.AnchorKind) && !RetentionAnchorRules.IsResolvable(x.p), x.p.AnchorEventB, x.p.AnchorLinkRelation,
            x.p.SourceFloorValue, x.p.SourceFloorUnit)).ToList();
    }

    public async Task<IReadOnlyList<PolicyProposal>> ProposalsAsync(CancellationToken ct = default)
    {
        var changes = await db.Set<ConfigurationChange>().Where(c => c.ItemType == ProposalItem).OrderByDescending(c => c.CreatedAt).ToListAsync(ct);
        var result = new List<PolicyProposal>();
        var hiddenTypes = await visibility.HiddenTypesAsync(ct); // Run 12 Gate 4 (CSE-26, F1027): a proposal of a hidden type is not listed
        foreach (var group in changes.GroupBy(c => c.ItemId))
        {
            var proposed = group.LastOrDefault(c => c.Summary.StartsWith("proposed", StringComparison.Ordinal));
            if (proposed is null) continue;
            var status = group.Any(c => c.Summary.StartsWith("approved", StringComparison.Ordinal)) ? "approved"
                : group.Any(c => c.Summary.StartsWith("withdrawn", StringComparison.Ordinal)) ? "withdrawn" : "pending";
            var ev = await db.Set<AuditEvent>().Where(e => e.Id == proposed.AuditEventId && e.OccurredAt == proposed.AuditOccurredAt).SingleAsync(ct);
            var d = JsonSerializer.Deserialize<ProposalBody>(ev.NewValue!, SnakeOpts)!;
            var typeRow = await db.Set<RecordType>().Where(t => t.Id == d.RecordTypeId).Select(t => new { t.Name, t.Code }).SingleAsync(ct);
            if (hiddenTypes.Contains(typeRow.Code)) continue;
            var typeName = typeRow.Name;
            result.Add(new PolicyProposal(group.Key, d.RecordTypeId, typeName, d.PeriodValue, d.PeriodUnit, d.Basis, d.SourceCitation, ev.ActorId ?? SystemActor.Id, ev.ActorName, ev.OccurredAt, status,
                d.AnchorKind ?? RetentionAnchorKinds.OwnEvent, d.AnchorEvent));
        }

        return result;
    }

    public async Task<Guid> ProposeAsync(ProposePolicyRequest req, CancellationToken ct = default)
    {
        var errors = new Dictionary<string, string[]>();
        var type = await db.Set<RecordType>().SingleOrDefaultAsync(t => t.Id == req.RecordTypeId && t.FollowsRecordTypeId == null, ct);
        // Run 12 Gate 4 (CSE-26, F1027): a record type hidden from the caller answers like an unknown type (no proposal, no oracle)
        if (type is not null && (await visibility.HiddenTypesAsync(ct)).Contains(type.Code)) type = null;
        if (type is null) errors["recordTypeId"] = ["Choose a record type."];
        if (req.PeriodValue <= 0) errors["periodValue"] = ["Enter a period greater than zero."];
        if (req.PeriodUnit is not ("day" or "month" or "year")) errors["periodUnit"] = ["Choose days, months or years."];
        if (req.Basis is not ("regulation" or "contract" or "company_policy")) errors["basis"] = ["Choose a basis."];
        // Run 13b R4 (HCF-39-AC2, spec 2.5): a record type whose pack data asks it (retention.require_source) needs the licensee's typed source
        // whatever the basis (this message first); the source text is the licensee's own, never shipped
        if (type is not null && string.IsNullOrWhiteSpace(req.SourceCitation) && await RequiresSourceAsync(type.Code, ct))
            errors["sourceCitation"] = ["Type the source of this period."];
        else if (req.Basis == "regulation" && string.IsNullOrWhiteSpace(req.SourceCitation)) errors["sourceCitation"] = ["A regulatory basis needs a source citation."];
        // PEN-16 (M032): absent = own_event; the other kinds are stored and never evaluated (the record is kept)
        var anchorKind = req.AnchorKind ?? RetentionAnchorKinds.OwnEvent;
        var anchorEvent = Blank(req.AnchorEvent);
        if (!RetentionAnchorKinds.All.Contains(anchorKind))
        {
            errors["anchorKind"] = ["Choose an anchor: the record's own event, the later of two events, or a linked record's event."];
        }
        else if (anchorKind != RetentionAnchorKinds.OwnEvent && anchorEvent is null)
        {
            errors["anchorEvent"] = ["Name the anchor event."];
        }
        else if (anchorKind == RetentionAnchorKinds.OwnEvent && anchorEvent is not null && type is not null && anchorEvent != type.TriggerEvent
                 && (await ShippedAnchorAsync(type, ct))?.AnchorEvent != anchorEvent) // Run 14 R6 (F1458): the shipped pack policy's own anchor is accepted too
        {
            errors["anchorEvent"] = [$"An own-event anchor uses the record type's trigger event ({type.TriggerEvent})."];
        }

        if (anchorEvent is { Length: > 200 }) errors["anchorEvent"] = ["Use at most 200 characters."];
        if (type?.PackCode is { } packCode && !(await PacksOnAsync([packCode], await db.Set<Site>().AsNoTracking().Select(s => s.Id).ToListAsync(ct), ct)).Contains(packCode))
        {
            errors["recordTypeId"] = ["Choose a record type."]; // K517: a type of a pack that is off is not offered (Run 12 R6: any table of the pack)
        }

        // R-FIX2 R2-4 (conservative): anchored policies are stamped by the pack record pass only, so a type without a pack code takes its own event
        if (anchorKind != RetentionAnchorKinds.OwnEvent && RetentionAnchorKinds.All.Contains(anchorKind) && type is not null && type.PackCode is null)
        {
            errors["anchorKind"] = ["This record type takes its own event as the anchor; later-of and linked-record anchors are for pack record types."];
        }

        if (errors.Count > 0) throw new ValidationException(errors);
        var (anchorEventB, relation, relationB) = CheckAnchors(anchorKind, anchorEvent, Blank(req.AnchorEventB), Blank(req.AnchorLinkRelation), Blank(req.AnchorLinkRelationB));

        // an override may lengthen but not shorten a regulatory platform default (PLT-23 AC5, kept unchanged for platform policies, K513)
        var today = await TodayAsync(ct);
        var regulatory = await db.Set<RetentionPolicy>().Where(p => p.RecordTypeId == type!.Id && p.OrgId == null && p.Basis == "regulation" && p.Scope != PackDefaultScope
            && p.EffectiveFrom <= today && (p.EffectiveTo == null || p.EffectiveTo > today)).ToListAsync(ct);
        foreach (var r in regulatory)
        {
            if (RetentionStamper.RetainUntil(today, req.PeriodValue, req.PeriodUnit) < RetentionStamper.RetainUntil(today, r.PeriodValue, r.PeriodUnit))
            {
                throw new ValidationException("periodValue", "An organization override may lengthen but not shorten a regulatory default.");
            }
        }

        // PEN-15 (K513): a pack source floor allows a shorter organization setting only with a recorded acknowledgment (reason 10 to 1000)
        // F1462: only floors whose class filter is null or the proposal's class (the class of the shipped policy it inherits, F1458), never another pack's class
        var proposalClass = (await ShippedAnchorAsync(type!, ct))?.AppliesToClassCode;
        // F1462 (disclosed, conservative): and only floors of packs SWITCHED ON for this organization (a pack default carries no org id, so any loaded
        // pack's floor would otherwise reach every organization); a pack default without a content version keeps applying (as built)
        // Run 14 R7 (FXR6-3): "switched on" is the shared in-force predicate for the business date (effective_from on or before today and
        // effective_to null or after it), not "state on with no end": a switch starting in the future or already ended lends no floor
        var onPacks = await PackSwitchInForce.OnPackIdsAsync(db, today, ct);
        var onVersions = db.Set<PackContentVersion>().AsNoTracking().Where(v => onPacks.Contains(v.PackId)).Select(v => v.Id);
        var floor = await db.Set<RetentionPolicy>().AsNoTracking().Where(p => p.RecordTypeId == type!.Id && p.OrgId == null && p.Scope == PackDefaultScope
            && (p.AppliesToClassCode == null || p.AppliesToClassCode == proposalClass)
            && (p.PackContentVersionId == null || onVersions.Contains(p.PackContentVersionId.Value))
            && p.SourceFloorValue != null && p.EffectiveFrom <= today && (p.EffectiveTo == null || p.EffectiveTo > today)).OrderByDescending(p => p.Version).FirstOrDefaultAsync(ct);
        string? ackReason = null;
        if (floor is not null && RetentionStamper.RetainUntil(today, req.PeriodValue, req.PeriodUnit) < RetentionStamper.RetainUntil(today, floor.SourceFloorValue!.Value, floor.SourceFloorUnit!))
        {
            if (req.Acknowledgment is null)
            {
                throw new CodedException(422, PackRecordCodes.BelowFloor,
                    $"This is shorter than the {Period(floor.SourceFloorValue.Value, floor.SourceFloorUnit!)} the source requires. Record why before saving a shorter period.");
            }

            ackReason = Blank(req.Acknowledgment.Reason);
            if (ackReason is null || ackReason.Length < AckReasonMin || ackReason.Length > AckReasonMax)
            {
                throw new ValidationException("acknowledgment.reason", $"Say why the shorter period is acceptable, in {AckReasonMin} to {AckReasonMax} characters.");
            }
        }

        var id = Ids.New();
        // Run 12 R6 (SAF-68 AC2/AC3, S23, F913, F923): for a Safety pack type the acknowledgment is a holder's (retention.acknowledge_floor): a
        // pending holder acknowledgment of the same type and period is joined; a proposer holding the verb acknowledges as before; anyone else
        // is refused 409 retention_acknowledgment_required and nothing is written
        RetentionAcknowledgment? joined = null;
        if (ackReason is not null && await HolderRuleAppliesAsync(type!, floor, ct))
        {
            // Run 12 Gate 4 (CSE-18, Developer ruling F1061): a holder acknowledgment not joined within its lapse days lapses (withdrawn, its own
            // audit row) and is never joined; a pending one joins only while its holder still holds retention.acknowledge_floor on all sites
            await LapseStaleAsync(type!, ct);
            joined = await db.Set<RetentionAcknowledgment>().SingleOrDefaultAsync(a => a.RecordTypeId == type!.Id && a.Status == RetentionAcknowledgmentStates.Pending
                && a.ProposalId == null && a.SetValue == req.PeriodValue && a.SetUnit == req.PeriodUnit, ct);
            if (joined is not null && !await HoldsAcknowledgeFloorAsync(joined.AcknowledgedBy, ct)) joined = null;
            if (joined is null && !await HoldsAcknowledgeFloorAsync(ct))
                throw new CodedException(409, PackR6Codes.RetentionAcknowledgmentRequired, RetentionAcknowledgmentRequiredText);
        }

        // the joined acknowledgment row is not changed (its keys are immutable, M090): the proposal names it (AcknowledgmentId) and the approval applies it
        if (joined is null && ackReason is not null)
        {
            var acknowledgedAt = await DbClock.NowAsync(db, ct); // Run 12 Gate 4 (CR2-3): the clock the lapse cutoff reads (CR1-7)
            var ack = new RetentionAcknowledgment
            {
                Id = Ids.New(), ProposalId = id, FloorPolicyId = floor!.Id, RecordTypeId = type!.Id, FloorValue = floor.SourceFloorValue!.Value, FloorUnit = floor.SourceFloorUnit!,
                SetValue = req.PeriodValue, SetUnit = req.PeriodUnit, Reason = ackReason, AcknowledgedBy = actor.ActorId, AcknowledgedAt = acknowledgedAt,
                Status = RetentionAcknowledgmentStates.Pending,
            };
            db.Add(ack);
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: "23505", ConstraintName: Run9RecordValues.AcknowledgmentPendingUnique })
            {
                db.Entry(ack).State = EntityState.Detached;
                throw new ConflictException($"A shorter period for {type.Name} is already waiting for approval.");
            }

            await audit.WriteAsync(new AuditEntry(RetentionEvents.FloorAcknowledged, PackRecordEntityTypes.Acknowledgment, ack.Id, null,
                new
                {
                    record_type = type.Code, proposal_id = id, floor_policy_id = floor.Id, floor_value = ack.FloorValue, floor_unit = ack.FloorUnit, set_value = ack.SetValue,
                    set_unit = ack.SetUnit, source_citation = floor.SourceCitation, acknowledged_at = ack.AcknowledgedAt,
                }, ackReason), ct);
        }

        var body = new ProposalBody(type!.Id, req.PeriodValue, req.PeriodUnit, req.Basis, Blank(req.SourceCitation), req.EffectiveFrom ?? today, anchorKind, anchorEvent,
            anchorEventB, relation, relationB, joined?.Id);
        var ev = await audit.WriteAsync(new AuditEntry("retention_policy.proposed", "retention_policy_proposal", id, null, body), ct);
        await LogChangeAsync(id, $"proposed {type.Name}: {req.PeriodValue} {req.PeriodUnit}", ev, ct);
        return id;
    }

    private const string RetentionAcknowledgmentRequiredText = "A person with the right to acknowledge a retention floor must approve a shorter period.";
    private const string AcknowledgeForbiddenText = "You need the right to acknowledge a retention floor.";
    private const string SafetyUmbrella = "safety";

    /// <summary>Run 13b R4 (HCF-39): whether a switched-on pack's record_types item for the code carries retention.require_source true (data).</summary>
    private async Task<bool> RequiresSourceAsync(string recordTypeCode, CancellationToken ct)
    {
        foreach (var (_, item) in await PackItems.OfKeyAsync(db, "record_types", ct))
            if ((string?)item["code"] == recordTypeCode && item["retention"] is System.Text.Json.Nodes.JsonObject r && r["require_source"] is System.Text.Json.Nodes.JsonValue v
                && v.TryGetValue<bool>(out var b) && b) return true;
        return false;
    }

    /// <summary>
    /// Run 12 R6 (SAF-68 AC3, S23, F913): a holder of retention.acknowledge_floor (role template grant, F537) records the acknowledgment of a
    /// shorter period for a pack record type with a source floor: pending, no proposal yet; one pending acknowledgment per type (a second is 409);
    /// records.retentionfloor.acknowledged in the same transaction. A person only; anyone without the verb is 403 retention_acknowledge_forbidden
    /// and nothing is written. The proposal of the same type and period joins it; the approval applies it forward only (PEN-15).
    /// </summary>
    public async Task<RetentionAcknowledgmentView> AcknowledgeFloorAsync(AcknowledgeFloorRequest req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        if (actor.ActorKind != ActorKind.User || !await HoldsAcknowledgeFloorAsync(ct))
            throw new CodedException(403, PackR6Codes.RetentionAcknowledgeForbidden, AcknowledgeForbiddenText);
        // the record types a proposal may name (a pack type while its pack is on); the floor below decides whether an acknowledgment applies
        var type = req.RecordTypeId is { } typeId ? await db.Set<RecordType>().AsNoTracking().SingleOrDefaultAsync(t => t.Id == typeId && t.FollowsRecordTypeId == null, ct) : null;
        // Run 12 Gate 4 (CSE-26, F1027): a record type hidden from the caller answers like an unknown type (no row)
        if (type is not null && (await visibility.HiddenTypesAsync(ct)).Contains(type.Code)) type = null;
        if (type is null || (type.PackCode is { } typePack && !(await PacksOnAsync([typePack], await db.Set<Site>().AsNoTracking().Select(s => s.Id).ToListAsync(ct), ct)).Contains(typePack)))
            throw new ValidationException("recordTypeId", "Choose a record type.");
        if (req.PeriodValue is not > 0) throw new ValidationException("periodValue", "Enter a period greater than zero.");
        if (req.PeriodUnit is not ("day" or "month" or "year")) throw new ValidationException("periodUnit", "Choose days, months or years.");
        var reason = Blank(req.Reason);
        if (reason is null || reason.Length < AckReasonMin || reason.Length > AckReasonMax)
            throw new ValidationException("reason", $"Say why the shorter period is acceptable, in {AckReasonMin} to {AckReasonMax} characters.");
        var today = await TodayAsync(ct);
        var floor = await db.Set<RetentionPolicy>().AsNoTracking().Where(p => p.RecordTypeId == type.Id && p.OrgId == null && p.Scope == PackDefaultScope
            && p.SourceFloorValue != null && p.EffectiveFrom <= today && (p.EffectiveTo == null || p.EffectiveTo > today)).OrderByDescending(p => p.Version).FirstOrDefaultAsync(ct);
        if (floor is null || RetentionStamper.RetainUntil(today, req.PeriodValue.Value, req.PeriodUnit) >= RetentionStamper.RetainUntil(today, floor.SourceFloorValue!.Value, floor.SourceFloorUnit!))
            throw new ValidationException("periodValue", "This period is not shorter than a source floor; no acknowledgment is needed.");
        await LapseStaleAsync(type, ct); // Run 12 Gate 4 (CSE-18, F1061): a lapsed acknowledgment no longer blocks a new one
        var acknowledgedAt = await DbClock.NowAsync(db, ct); // Run 12 Gate 4 (CR2-3): the clock the lapse cutoff reads (CR1-7)
        var ack = new RetentionAcknowledgment
        {
            Id = Ids.New(), ProposalId = null, FloorPolicyId = floor.Id, RecordTypeId = type.Id, FloorValue = floor.SourceFloorValue!.Value, FloorUnit = floor.SourceFloorUnit!,
            SetValue = req.PeriodValue.Value, SetUnit = req.PeriodUnit, Reason = reason, AcknowledgedBy = actor.ActorId, AcknowledgedAt = acknowledgedAt,
            Status = RetentionAcknowledgmentStates.Pending,
        };
        db.Add(ack);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: "23505", ConstraintName: Run9RecordValues.AcknowledgmentPendingUnique })
        {
            db.Entry(ack).State = EntityState.Detached;
            throw new ConflictException($"A shorter period for {type.Name} is already waiting for approval.");
        }

        try
        {
            await audit.WriteAsync(new AuditEntry(RetentionEvents.FloorAcknowledged, PackRecordEntityTypes.Acknowledgment, ack.Id, null,
                new
                {
                    record_type = type.Code, proposal_id = (Guid?)null, floor_policy_id = floor.Id, floor_value = ack.FloorValue, floor_unit = ack.FloorUnit, set_value = ack.SetValue,
                    set_unit = ack.SetUnit, source_citation = floor.SourceCitation, acknowledged_at = ack.AcknowledgedAt, holder = true,
                }, reason), ct);
        }
        catch (Exception ex) when (ex is not DomainException and not OperationCanceledException)
        {
            // SAF-68 AC7 (RS audit, ATX): the acknowledgment and its audit row commit together; a refused audit row is a server failure (500) and
            // the acknowledgment rolls back with the request
            throw new CodedException(500, "audit_write_failed", "The acknowledgment could not be recorded. Nothing was saved; try again.");
        }
        return (await AcknowledgmentViewsAsync([ack], ct))[0];
    }

    /// <summary>
    /// Run 12 R6 (F923): the holder rule applies to a floor a pack under the Safety umbrella states (platform.pack.umbrella_code, data): the pack
    /// of the record type, or the pack whose content version wrote the floor policy (a record type registered without a pack code, such as a
    /// procedure kind's revision type). Other packs keep the proposer's acknowledgment (PEN-15).
    /// </summary>
    private async Task<bool> HolderRuleAppliesAsync(RecordType type, RetentionPolicy? floor, CancellationToken ct)
    {
        var code = type.PackCode;
        var version = floor?.PackContentVersionId;
        // Run 13 R3 (FLT-22 AC2; spec 10, RS retention, conservative): the holder rule generalised from the Safety umbrella to pack data: the
        // content version that wrote the floor states floor_holder_rule true on the type's retention (Fleet); Safety keeps its umbrella rule
        return await db.Database.SqlQuery<bool>($"""
            SELECT (EXISTS (SELECT 1 FROM platform.pack p WHERE p.umbrella_code = {SafetyUmbrella}
              AND (p.code = {code} OR p.id = (SELECT v.pack_id FROM platform.pack_content_version v WHERE v.id = {version}))))
              OR EXISTS (SELECT 1 FROM platform.pack_content_version v, jsonb_array_elements(coalesce(v.content -> 'record_types', '[]'::jsonb)) t
                         WHERE v.id = {version} AND t ->> 'code' = {type.Code} AND (t -> 'retention' ->> 'floor_holder_rule') = 'true') AS "Value"
            """).SingleAsync(ct);
    }

    /// <summary>
    /// Whether the person holds retention.acknowledge_floor (role template grants count, F537). Run 12 Gate 4 (CSE-33, Developer rulings F1061,
    /// F1070): a retention acknowledgment is organization-level, so the verb counts only when held on ALL sites.
    /// </summary>
    private async Task<bool> HoldsAcknowledgeFloorAsync(CancellationToken ct) =>
        actor.ActorKind == ActorKind.User && await HoldsAcknowledgeFloorAsync(actor.ActorId, ct);

    /// <summary>Run 12 Gate 4 (CSE-18, F1061): whether <paramref name="userId"/> holds retention.acknowledge_floor on all sites now (re-checked at a join).</summary>
    private async Task<bool> HoldsAcknowledgeFloorAsync(Guid userId, CancellationToken ct) =>
        (await accessEvaluator.ForUserAsync(userId, null, ct)).OwnSitesFor($"{Areas.Retention}.{Actions.AcknowledgeFloor}") is { AllSites: true }; // ruling RS: an all-sites requirement reads the own grant

    /// <summary>Run 12 Gate 4 (CSE-18, Developer ruling F1061): the days within which a holder acknowledgment must be joined by a proposal.</summary>
    public const int AcknowledgmentLapseDays = 30;

    /// <summary>
    /// Run 12 Gate 4 (CSE-18, F1061): the pending holder acknowledgments of the type not joined by a proposal for more than
    /// <see cref="AcknowledgmentLapseDays"/> days are withdrawn (lapsed), each with its records.retentionfloor.lapsed row; a lapsed
    /// acknowledgment is never joined and no longer blocks a new one. Run 12 Gate 4 self-close review: the lapse is written and committed in a
    /// unit of its own (RecordsSideEffects, as the refusal rows are), so a later 409 of the same request does not roll it back (CR1-3); the
    /// cutoff is the database clock (DbClock), the clock acknowledged_at is compared against (CR1-7). Each row is re-read FOR UPDATE inside that
    /// unit and lapsed only while still pending and unjoined, so two requests never lapse it twice.
    /// </summary>
    private async Task LapseStaleAsync(RecordType type, CancellationToken ct)
    {
        var cutoff = (await DbClock.NowAsync(db, ct)).AddDays(-AcknowledgmentLapseDays);
        var stale = await db.Set<RetentionAcknowledgment>().AsNoTracking()
            .Where(a => a.RecordTypeId == type.Id && a.Status == RetentionAcknowledgmentStates.Pending && a.ProposalId == null && a.AcknowledgedAt < cutoff)
            .Select(a => a.Id).ToListAsync(ct);
        if (stale.Count == 0) return;
        var named = new HashSet<Guid>();
        foreach (var p in (await ProposalsAsync(ct)).Where(x => x.Status == "pending"))
        {
            if ((await ProposalBodyAsync(p.Id, ct)).AcknowledgmentId is { } joinedId) named.Add(joinedId);
        }

        var lapse = stale.Where(id => !named.Contains(id)).ToList();
        if (lapse.Count == 0) return;
        await side.RunAsync(async sp =>
        {
            var unit = sp.GetRequiredService<AppDbContext>();
            var unitAudit = sp.GetRequiredService<IAuditWriter>();
            foreach (var id in lapse)
            {
                await unit.Database.ExecuteSqlAsync($"SELECT 1 FROM rules.retention_acknowledgment WHERE id = {id} FOR UPDATE", ct);
                var a = await unit.Set<RetentionAcknowledgment>().SingleOrDefaultAsync(x => x.Id == id && x.Status == RetentionAcknowledgmentStates.Pending && x.ProposalId == null, ct);
                if (a is null) continue;
                a.Status = RetentionAcknowledgmentStates.Withdrawn;
                await unit.SaveChangesAsync(ct);
                await unitAudit.WriteAsync(new AuditEntry(RetentionEvents.FloorAcknowledgmentLapsed, PackRecordEntityTypes.Acknowledgment, a.Id,
                    new { status = RetentionAcknowledgmentStates.Pending },
                    new { record_type = type.Code, status = a.Status, acknowledged_at = a.AcknowledgedAt, lapse_days = AcknowledgmentLapseDays }, "Not joined by a proposal in time"), ct);
            }
        }, ct);
    }

    /// <summary>
    /// The pack codes of <paramref name="packs"/> on for the organization or one of <paramref name="sites"/>. Run 12 review fix J4 (fixitems_r6a
    /// 4): one lookup for the organization and one per site for the packs still off (never one per pack and site).
    /// </summary>
    private async Task<HashSet<string>> PacksOnAsync(IReadOnlyList<string> packs, IReadOnlyList<Guid> sites, CancellationToken ct)
    {
        var on = new HashSet<string>(StringComparer.Ordinal);
        if (packs.Count == 0) return on;
        on.UnionWith(await catalog.ActiveAsync(packs, null, ct));
        foreach (var s in sites)
        {
            var rest = packs.Where(p => !on.Contains(p)).ToList();
            if (rest.Count == 0) break;
            on.UnionWith(await catalog.ActiveAsync(rest, s, ct));
        }

        return on;
    }

    /// <summary>
    /// PEN-16 (spec 3.3): an evaluated anchor names registered, available sources (422 anchor_source_unavailable for a source not built yet);
    /// later_of names its second event; linked_record_event names its registered relation (422 anchor_relation_required). Own-event
    /// anchors take none of the extra columns.
    /// </summary>
    private (string? EventB, string? Relation, string? RelationB) CheckAnchors(string kind, string? anchorEvent, string? eventB, string? relation, string? relationB)
    {
        if (kind == RetentionAnchorKinds.OwnEvent) return (null, null, null);
        foreach (var ev in new[] { anchorEvent, eventB }.OfType<string>())
        {
            if (ev.Length > 200 || !anchors.IsKnownSource(ev)) throw new ValidationException(ev == anchorEvent ? "anchorEvent" : "anchorEventB", "Choose a registered anchor event.");
            if (!anchors.IsAvailableSource(ev)) throw new CodedException(422, PackRecordCodes.AnchorSourceUnavailable, $"The anchor event {ev} is not available yet.");
        }

        if (kind == RetentionAnchorKinds.LaterOf && eventB is null) throw new ValidationException("anchorEventB", "Name the second event of a later-of anchor.");
        if (kind == RetentionAnchorKinds.LinkedRecordEvent && relation is null)
            throw new CodedException(422, PackRecordCodes.AnchorRelationRequired, "Name the relation to the linked record (for example pack_record.asset).");
        foreach (var r in new[] { relation, relationB }.OfType<string>())
        {
            if (!anchors.IsKnownRelation(r)) throw new ValidationException("anchorLinkRelation", "Choose a registered relation.");
        }

        // R-FIX2 R2-3 (RS): a relation reaches the linked asset(s): it pairs only with asset.retired or asset.disposed
        if (relation is not null && anchorEvent is not null && !RetentionAnchors.PairsWithRelation(anchorEvent))
            throw new ValidationException("anchorLinkRelation", $"A relation to the linked asset pairs only with {RetentionAnchors.AssetRetired} or {RetentionAnchors.AssetDisposed}.");
        if (relationB is not null && eventB is not null && !RetentionAnchors.PairsWithRelation(eventB))
            throw new ValidationException("anchorLinkRelationB", $"A relation to the linked asset pairs only with {RetentionAnchors.AssetRetired} or {RetentionAnchors.AssetDisposed}.");

        return (kind == RetentionAnchorKinds.LaterOf ? eventB : null, relation, relationB);
    }

    public async Task<Guid> ApproveProposalAsync(Guid proposalId, CancellationToken ct = default)
    {
        var p = (await ProposalsAsync(ct)).SingleOrDefault(x => x.Id == proposalId) ?? throw new NotFoundException("Proposal");
        if (p.Status != "pending") throw new ConflictException("This proposal is no longer pending.");
        // R6f observation 7 (D84): retention policy governs regulated records, so like hold release and purge approval it is
        // two-person always, whatever the organization's creator-cannot-approve setting says
        approvals.EnsureSeparateApprover(p.ProposedBy, actor.ActorId, "You created this version. Another administrator must approve it.");
        var orgId = db.ScopeOrgId!.Value;
        var type = await db.Set<RecordType>().SingleAsync(t => t.Id == p.RecordTypeId, ct);
        var version = (await db.Set<RetentionPolicy>().Where(x => x.RecordTypeId == type.Id && x.Scope == "org_override").MaxAsync(x => (int?)x.Version, ct) ?? 0) + 1;
        var change = await db.Set<ConfigurationChange>().FirstAsync(c => c.ItemId == proposalId && c.Summary.StartsWith("proposed"), ct);
        var ev0 = await db.Set<AuditEvent>().SingleAsync(e => e.Id == change.AuditEventId && e.OccurredAt == change.AuditOccurredAt, ct);
        var body = JsonSerializer.Deserialize<ProposalBody>(ev0.NewValue!, SnakeOpts)!;
        var previous = await db.Set<RetentionPolicy>().Where(x => x.RecordTypeId == type.Id && x.Scope == "org_override")
            .OrderByDescending(x => x.Version).FirstOrDefaultAsync(ct);
        // Run 14 R6 (F1458, RS retention): an organization period for a type whose shipped pack policy names its own anchor (RR22: the appliance on
        // asset.attribute:source_retire_date, class refrigerant_appliance) changes the LENGTH only: it keeps that policy's anchor, slot, class filter,
        // floor and basis. A proposal naming a different anchor was refused at proposal (anchorEvent).
        var shipped = (body.AnchorKind ?? RetentionAnchorKinds.OwnEvent) == RetentionAnchorKinds.OwnEvent && (body.AnchorEvent is null || body.AnchorEvent == (await ShippedAnchorAsync(type, ct))?.AnchorEvent)
            ? await ShippedAnchorAsync(type, ct) : null;
        var policy = new RetentionPolicy
        {
            OrgId = orgId, Id = Ids.New(), RecordTypeId = type.Id, PeriodValue = body.PeriodValue, PeriodUnit = body.PeriodUnit, TriggerEvent = type.TriggerEvent,
            Basis = body.Basis, SourceCitation = body.SourceCitation, Version = version, EffectiveFrom = body.EffectiveFrom, Scope = "org_override", ApprovedBy = actor.ActorId,
            AnchorKind = body.AnchorKind ?? RetentionAnchorKinds.OwnEvent, AnchorEvent = body.AnchorEvent, AnchorEventB = body.AnchorEventB,
            AnchorLinkRelation = body.AnchorLinkRelation, AnchorLinkRelationB = body.AnchorLinkRelationB,
        };
        if (shipped is not null)
        {
            policy.AnchorKind = shipped.AnchorKind;
            policy.AnchorEvent = shipped.AnchorEvent;
            policy.AnchorEventB = shipped.AnchorEventB;
            policy.AnchorLinkRelation = shipped.AnchorLinkRelation;
            policy.AnchorLinkRelationB = shipped.AnchorLinkRelationB;
            policy.ClockSlot = shipped.ClockSlot;
            policy.AppliesToClassCode = shipped.AppliesToClassCode;
            policy.Basis = shipped.Basis;
            policy.SourceCitation = shipped.SourceCitation;
            // the floor stays on the shipped policy (a floor is pack data only, ck_retention_policy_source_floor); the proposal was checked against it
        }
        // Run 12 R6 (F913): a proposal that joined a holder's acknowledgment is approved only while that acknowledgment is still pending
        RetentionAcknowledgment? holderAck = null;
        if (body.AcknowledgmentId is { } joinedId)
        {
            holderAck = await db.Set<RetentionAcknowledgment>().SingleOrDefaultAsync(a => a.Id == joinedId && a.Status == RetentionAcknowledgmentStates.Pending, ct)
                        ?? throw new CodedException(409, PackR6Codes.RetentionAcknowledgmentRequired, RetentionAcknowledgmentRequiredText);
        }

        db.Add(policy);
        await db.SaveChangesAsync(ct);
        // PEN-15 (F1): the acknowledgment of the proposal gets its policy and its effective date (later stamps only: from the approval day on)
        var acknowledged = holderAck
                           ?? await db.Set<RetentionAcknowledgment>().SingleOrDefaultAsync(a => a.ProposalId == proposalId && a.Status == RetentionAcknowledgmentStates.Pending, ct);
        if (acknowledged is not null)
        {
            var approvalDay = await TodayAsync(ct);
            acknowledged.Status = RetentionAcknowledgmentStates.Applied;
            acknowledged.PolicyId = policy.Id;
            acknowledged.EffectiveFrom = policy.EffectiveFrom > approvalDay ? policy.EffectiveFrom : approvalDay;
            await db.SaveChangesAsync(ct);
        }
        var ev = await audit.WriteAsync(new AuditEntry("retention_policy.approved", "retention_policy", policy.Id, null,
            new { record_type = type.Code, policy.PeriodValue, policy.PeriodUnit, policy.Basis, policy.SourceCitation, policy.Version, proposal_id = proposalId, policy.AnchorKind, policy.AnchorEvent }), ct);
        if (previous is not null)
        {
            // PEN-16-AC4: a new approved version changes the organization's policy; the old and new anchor (and period) are recorded
            await audit.WriteAsync(new AuditEntry("records.retentionpolicy.updated", "retention_policy", policy.Id,
                new { record_type = type.Code, policy_id = previous.Id, previous.Version, previous.PeriodValue, previous.PeriodUnit, previous.AnchorKind, previous.AnchorEvent },
                new { record_type = type.Code, policy_id = policy.Id, policy.Version, policy.PeriodValue, policy.PeriodUnit, policy.AnchorKind, policy.AnchorEvent }), ct);
        }

        await LogChangeAsync(proposalId, $"approved {type.Name} v{version}", ev, ct);
        var (supported, stamped, notStamped) = await BackStampAsync(type, ct);
        // Run 7 CO-R7-19 (RS): what the approval stamped, in the same unit of work; ids and counts only
        await audit.WriteAsync(new AuditEntry(BackStampedEvent, "retention_policy", policy.Id, null,
            new { record_type = type.Code, policy_id = policy.Id, stamped, not_stamped_no_policy = notStamped, supported }), ct);
        return policy.Id;
    }

    /// <summary>
    /// Run 14 R6 (F1458): the shipped pack policy (pack default, slot 1, latest version in force) of a type whose anchor is not the type's own trigger
    /// event or which carries a class filter (an organization period keeps it); null when the type's shipped policy is a plain own-event one.
    /// </summary>
    private async Task<RetentionPolicy?> ShippedAnchorAsync(RecordType type, CancellationToken ct)
    {
        var today = await TodayAsync(ct);
        var all = await db.Set<RetentionPolicy>().AsNoTracking()
            .Where(x => x.RecordTypeId == type.Id && x.OrgId == null && x.ClockSlot == Run13FleetR3Values.SlotRecord && x.EffectiveFrom <= today && (x.EffectiveTo == null || x.EffectiveTo > today))
            .ToListAsync(ct);
        // Run 14 R7 (F1470, conservative): only pack defaults of packs SWITCHED ON for this organization today (the shared in-force predicate) lend
        // their anchor, as the floor above; a pack default without a content version keeps applying (as built)
        var onPacks = await PackSwitchInForce.OnPackIdsAsync(db, today, ct);
        var onVersions = await db.Set<PackContentVersion>().AsNoTracking().Where(v => onPacks.Contains(v.PackId)).Select(v => v.Id).ToListAsync(ct);
        all = [.. all.Where(x => x.Scope != PackDefaultScope || x.PackContentVersionId is not { } pv || onVersions.Contains(pv))];
        var latest = all.GroupBy(x => (x.Scope, x.AppliesToClassCode)).Select(g => g.OrderByDescending(x => x.Version).First()).ToList();
        // F1462: only the RR22 case (a class-filtered or asset.attribute:-anchored shipped policy); a pack record type's own anchored default is not inherited
        bool Anchored(RetentionPolicy x) => x.AppliesToClassCode is not null || RetentionAnchors.AttributeCode(x.AnchorEvent) is not null;
        // conservative: only when the type's slot-1 defaults are exactly one anchored pack policy (a type shared by several packs or with a plain default
        // keeps the as-built organization period on its trigger event)
        return latest.Count == 1 && latest[0].Scope == PackDefaultScope && Anchored(latest[0]) ? latest[0] : null;
    }

    /// <summary>Run 7 CO-R7-19: written by every approval right after the back-stamp (catalog: docs/audit/event-catalog.md).</summary>
    public const string BackStampedEvent = "records.retentionpolicy.backstamped";

    public async Task WithdrawProposalAsync(Guid proposalId, string reason, CancellationToken ct = default)
    {
        var p = (await ProposalsAsync(ct)).SingleOrDefault(x => x.Id == proposalId) ?? throw new NotFoundException("Proposal");
        if (p.Status != "pending") throw new ConflictException("This proposal is no longer pending.");
        // Run 12 review fix J2 (fixitems_r6a 2): a proposal that joined a holder's acknowledgment (F913: the acknowledgment keeps a null proposal_id
        // and is named by the proposal body) withdraws it too, unless another pending proposal still names it
        var joinedId = (await ProposalBodyAsync(proposalId, ct)).AcknowledgmentId;
        var stillNamed = false;
        if (joinedId is { } jid)
        {
            foreach (var other in (await ProposalsAsync(ct)).Where(x => x.Id != proposalId && x.Status == "pending"))
            {
                if ((await ProposalBodyAsync(other.Id, ct)).AcknowledgmentId != jid) continue;
                stillNamed = true;
                break;
            }
        }

        var ev = await audit.WriteAsync(new AuditEntry("retention_policy.withdrawn", "retention_policy_proposal", proposalId, null, null, reason), ct);
        await LogChangeAsync(proposalId, $"withdrawn {p.RecordTypeName}", ev, ct);
        var acknowledged = await db.Set<RetentionAcknowledgment>().Where(a => a.Status == RetentionAcknowledgmentStates.Pending
                && (a.ProposalId == proposalId || (!stillNamed && joinedId != null && a.Id == joinedId)))
            .ToListAsync(ct);
        foreach (var a in acknowledged) a.Status = RetentionAcknowledgmentStates.Withdrawn;
        if (acknowledged.Count > 0) await db.SaveChangesAsync(ct);
    }

    /// <summary>The body of a proposal as its "proposed" change recorded it (the approval reads it the same way).</summary>
    private async Task<ProposalBody> ProposalBodyAsync(Guid proposalId, CancellationToken ct)
    {
        var change = await db.Set<ConfigurationChange>().AsNoTracking().FirstAsync(c => c.ItemId == proposalId && c.Summary.StartsWith("proposed"), ct);
        var ev = await db.Set<AuditEvent>().AsNoTracking().SingleAsync(e => e.Id == change.AuditEventId && e.OccurredAt == change.AuditOccurredAt, ct);
        return JsonSerializer.Deserialize<ProposalBody>(ev.NewValue!, SnakeOpts)!;
    }

    /// <summary>
    /// Stamps existing records of the type that have no stamp yet and whose trigger event is known from a column (created,
    /// deactivated), each under the policy in force on its own date (the stamper; D32: none in force, no stamp, the record is
    /// kept). An existing stamp is never revisited. Answers whether the type is supported and the stamped and unstamped counts.
    /// </summary>
    private async Task<(bool Supported, int Stamped, int NotStamped)> BackStampAsync(RecordType type, CancellationToken ct)
    {
        var column = type.TriggerEvent switch { "created" => "created_at", "deactivated" when type.TableName == "app.app_user" => "deactivated_at", _ => null };
        if (column is null) return (false, 0, 0);
        var fact = SchemaCatalogExtras.All().SingleOrDefault(t => t.FullName == type.TableName && t.OrgIdNotNull) ?? throw new InvalidOperationException($"unknown table {type.TableName}");
        var sql = $"SELECT x.id AS \"Id\", x.{column} AS \"At\" FROM {fact.FullName} x WHERE x.{column} IS NOT NULL"
            + $" AND NOT EXISTS (SELECT 1 FROM rules.retention_stamp s WHERE s.org_id = x.org_id AND s.record_type_id = '{type.Id}' AND s.record_id = x.id)";
        var rows = await db.Database.SqlQueryRaw<IdAt>(sql).ToListAsync(ct);
        var stamped = 0;
        foreach (var r in rows)
        {
            if (await stamper.StampAsync(type.Code, r.Id, r.At, ct)) stamped++;
        }

        return (true, stamped, rows.Count - stamped);
    }

    /// <summary>Server sort (UX1 contract E): record type, trigger time, retain-until, status and stamp time; default retain-until ascending.</summary>
    private static readonly SortMap<StampWithType> StampSorts = SortMap<StampWithType>.By(x => x.S.Id)
        .Key("recordTypeName", x => x.T.Name).Key("triggerOccurredAt", x => x.S.TriggerOccurredAt).Key("retainUntil", x => x.S.RetainUntil)
        .Key("status", x => x.S.Status).Key("stampedAt", x => x.S.StampedAt);

    private sealed class StampWithType
    {
        public RetentionStamp S { get; init; } = default!;
        public RecordType T { get; init; } = default!;
    }

    public Task<Page<StampView>> StampsAsync(string? recordTypeCode, string? status, DateOnly? from, DateOnly? to, int page, int size, CancellationToken ct = default) =>
        StampsAsync(recordTypeCode, status, from, to, page, size, SortRequest.None, ct);

    public async Task<Page<StampView>> StampsAsync(string? recordTypeCode, string? status, DateOnly? from, DateOnly? to, int page, int size, SortRequest? sort,
        CancellationToken ct = default, Guid? assetId = null)
    {
        // Run 13 fix round 2 (A1, RS): the route waives its all-sites requirement only for an asset id; without one the read is organization-wide,
        // so it fails closed here too unless the caller holds records.view on all sites as an own grant (the AllSitesFilter rule)
        if (assetId is null && (await accessEvaluator.ForUserAsync(actor.ActorId, null, ct)).OwnSitesFor($"{Areas.Records}.{Actions.View}") is not { AllSites: true })
            throw new ForbiddenException("This needs the permission on all sites; yours is limited to named sites.");
        var q = from s in db.Set<RetentionStamp>() join t in db.Set<RecordType>() on s.RecordTypeId equals t.Id select new StampWithType { S = s, T = t };
        // Run 13 R4 (FLT-51-AC5): the stamps of one asset's records (its pack records and work orders), read at the asset's site with records.view
        // there; an asset out of the caller's sites, of another organization or unknown answers an empty page (no existence oracle)
        if (assetId is { } asset)
        {
            var location = await db.Set<Asset>().AsNoTracking().Where(a => a.Id == asset).Select(a => (Guid?)a.LocationId).SingleOrDefaultAsync(ct);
            var site = location is { } loc ? await db.Database.SqlQuery<Guid>($"""
                SELECT r.id AS "Value" FROM app.location_closure c JOIN app.location_node r ON r.org_id = c.org_id AND r.id = c.ancestor_id AND r.is_root
                WHERE c.descendant_id = {loc}
                """).Select(g => (Guid?)g).FirstOrDefaultAsync(ct) : null;
            var granted = await accessEvaluator.ForUserAsync(actor.ActorId, null, ct);
            if (site is not { } s0 || !granted.HasForSite(Areas.Records, Actions.View, s0)) return new Page<StampView>([], 0, Math.Max(page, 1), size);
            // Run 13 Gate 4 (CS13-22): each record is read by its own site and type: a pack record of a type hidden from the caller, or at a site
            // without records.view (the asset moved), and a work order of such a site, are left out
            var hiddenTypes = (await visibility.HiddenTypesAsync(ct)).ToList();
            var viewSites = granted.SitesFor($"{Areas.Records}.{Actions.View}");
            var allSites = viewSites is { AllSites: true };
            var siteIds = viewSites?.SiteIds.ToList() ?? [];
            var records = (from r in db.Set<PackRecord>()
                           join t in db.Set<RecordType>() on r.RecordTypeId equals t.Id
                           where r.AssetId == asset && !hiddenTypes.Contains(t.Code) && (allSites || siteIds.Contains(r.SiteId))
                           select r.Id)
                .Union(from w in db.Set<WorkOrderAsset>()
                       join o in db.Set<WorkOrder>() on w.WorkOrderId equals o.Id
                       where w.AssetId == asset && w.RemovedAt == null && (allSites || siteIds.Contains(o.SiteId))
                       select w.WorkOrderId);
            q = q.Where(x => records.Contains(x.S.RecordId));
        }

        if (!string.IsNullOrWhiteSpace(recordTypeCode)) q = q.Where(x => x.T.Code == recordTypeCode);
        if (!string.IsNullOrWhiteSpace(status)) q = q.Where(x => x.S.Status == status);
        if (from is { } f) q = q.Where(x => x.S.RetainUntil >= f);
        if (to is { } tt) q = q.Where(x => x.S.RetainUntil <= tt);
        var total = await q.CountAsync(ct);
        var ordered = StampSorts.Apply(q, sort) ?? q.OrderBy(x => x.S.RetainUntil).ThenBy(x => x.S.Id);
        var items = await ordered.Skip((Math.Max(page, 1) - 1) * size).Take(size)
            .Select(x => new StampView(x.S.Id, x.T.Code, x.T.Name, x.S.RecordId, x.S.TriggerOccurredAt, x.S.RetainUntil, x.S.PolicyVersion, x.S.Status, x.S.StampedAt)).ToListAsync(ct);
        return new Page<StampView>(items, total, Math.Max(page, 1), size);
    }

    /// <summary>Nightly eligibility (PLT-23 AC3): expired becomes "eligible, kept"; covered by an active hold becomes "held".</summary>
    [RuleGoverned]
    public async Task<(int Eligible, int Held, int Released)> RunEligibilityAsync(CancellationToken ct = default)
    {
        // Run 9 R2 (PEN-16-AC11): two passes of one organization run one after the other (the second sees the first's stamps)
        if (db.ScopeOrgId is { } passOrg) await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({"ww.retention.pass." + passOrg}, 0))", ct);
        var today = await TodayAsync(ct);
        await ResolveAnchorsAsync(ct);
        await slots.RunAsync(ct); // Run 13 R3 (FL6, FL36; FLT-21, FLT-22): the clock slots and their effective end
        var holds = await db.Set<LegalHold>().Where(h => h.ReleasedAt == null).ToListAsync(ct);
        var stamps = await db.Set<RetentionStamp>().Where(s => s.Status == "running" || s.Status == "eligible_kept" || s.Status == "held").ToListAsync(ct);
        int eligible = 0, held = 0, released = 0;
        foreach (var s in stamps)
        {
            var isHeld = holds.Any(h => Covers(h, s));
            var target = isHeld ? "held" : s.RetainUntil < today ? "eligible_kept" : "running";
            if (target == s.Status) continue;
            if (target == "held") held++;
            else if (s.Status == "held") released++;
            if (target == "eligible_kept") eligible++;
            s.Status = target;
        }

        await db.SaveChangesAsync(ct);
        return (eligible, held, released);
    }

    // ---------- anchors (PEN-16) ----------

    /// <summary>One record's retention under the policies in force on its trigger date: the longest retain-until, or the anchor still missing.</summary>
    private sealed record AnchorOutcome(RetentionPolicy? Policy, DateOnly? Until, DateOnly? AnchorDate, string? Missing, string? AnchorKind);

    private async Task<AnchorOutcome> EvaluateAsync(Guid recordTypeId, Guid recordId, DateTimeOffset triggerAt, CancellationToken ct)
    {
        var trigger = await BusinessDate.DateOfAsync(db, triggerAt, ct);
        RetentionPolicy? best = null;
        DateOnly? bestUntil = null, bestAnchor = null;
        foreach (var p in await RetentionStamper.ApplicableAsync(db, recordTypeId, trigger, ct))
        {
            DateOnly until;
            DateOnly anchor = trigger;
            if (RetentionAnchorRules.IsResolvable(p))
            {
                var a = await anchors.DateAsync(p.AnchorEvent!, p.AnchorKind == RetentionAnchorKinds.LinkedRecordEvent ? p.AnchorLinkRelation : p.AnchorLinkRelation, recordId, ct);
                if (a is null) return new AnchorOutcome(null, null, null, p.AnchorEvent, p.AnchorKind);
                anchor = a.Value;
                if (p.AnchorKind == RetentionAnchorKinds.LaterOf)
                {
                    var b = await anchors.DateAsync(p.AnchorEventB!, p.AnchorLinkRelationB, recordId, ct);
                    if (b is null) return new AnchorOutcome(null, null, null, p.AnchorEventB, p.AnchorKind);
                    if (b.Value > anchor) anchor = b.Value;
                }

                until = RetentionStamper.RetainUntil(anchor, p.PeriodValue, p.PeriodUnit);
            }
            else
            {
                until = RetentionStamper.Until(p, trigger);
            }

            if (bestUntil is null || until > bestUntil)
            {
                best = p;
                bestUntil = until;
                bestAnchor = anchor;
            }
        }

        return new AnchorOutcome(best, bestUntil, bestAnchor, null, best?.AnchorKind);
    }

    /// <summary>The closed pack records whose type has an evaluated anchor in some policy (records with no trigger yet wait for their close).</summary>
    private async Task<List<(Guid Id, Guid TypeId, Guid SiteId, string Title, DateTimeOffset ClosedAt)>> AnchoredRecordsAsync(CancellationToken ct)
    {
        var typeIds = await db.Set<RetentionPolicy>().AsNoTracking()
            .Where(p => (p.AnchorKind == RetentionAnchorKinds.LaterOf && p.AnchorEventB != null) || (p.AnchorKind == RetentionAnchorKinds.LinkedRecordEvent && p.AnchorLinkRelation != null)
                        || (p.AnchorKind == RetentionAnchorKinds.OwnEvent && p.AnchorEvent == RetentionAnchors.QualificationEnded)) // Run 13 R4 (FLT-47)
            .Select(p => p.RecordTypeId).Distinct().ToListAsync(ct);
        if (typeIds.Count == 0) return [];
        var rows = await db.Set<PackRecord>().AsNoTracking().Where(r => typeIds.Contains(r.RecordTypeId) && r.ClosedAt != null)
            .OrderBy(r => r.ClosedAt).ThenBy(r => r.Id).Select(r => new { r.Id, r.RecordTypeId, r.SiteId, r.Title, r.ClosedAt }).ToListAsync(ct);
        return [.. rows.Select(r => (r.Id, r.RecordTypeId, r.SiteId, r.Title, r.ClosedAt!.Value))];
    }

    /// <summary>
    /// PEN-16 (spec 3.3, D20): the daily pass stamps a record once every anchor date exists (insert once, ON CONFLICT on uq_retention_stamp_record),
    /// raises a stamp whose anchor moved later, and never lowers one (an earlier anchor, or a stamp written as 9999-12-31 before this run, stays).
    /// Each stamp or raise writes records.retentionstamp.anchored (old and new retain_until) in the same unit of work.
    /// </summary>
    private async Task ResolveAnchorsAsync(CancellationToken ct)
    {
        var org = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var slotTypes = new Dictionary<Guid, RecordType>();
        foreach (var r in await AnchoredRecordsAsync(ct))
        {
            // Run 14 R6 (K3, spec 3.3; RS retention): a record a slot policy applies to is the slot pass's alone (no end while any slot is unanchored)
            if (!slotTypes.TryGetValue(r.TypeId, out var rt)) slotTypes[r.TypeId] = rt = await db.Set<RecordType>().AsNoTracking().SingleAsync(t => t.Id == r.TypeId, ct);
            if (await slots.AppliesAsync(rt, r.Id, await BusinessDate.DateOfAsync(db, clock.UtcNow, ct), ct)) continue;
            var outcome = await EvaluateAsync(r.TypeId, r.Id, r.ClosedAt, ct);
            if (outcome.Policy is not { } policy || outcome.Until is not { } until) continue;
            var existing = await db.Set<RetentionStamp>().AsNoTracking().Where(s => s.RecordTypeId == r.TypeId && s.RecordId == r.Id)
                .Select(s => new { s.Id, s.RetainUntil }).SingleOrDefaultAsync(ct);
            var triggerAt = new DateTimeOffset(outcome.AnchorDate!.Value.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
            if (existing is null)
            {
                var inserted = await db.Database.SqlQuery<Guid>($"""
                    INSERT INTO rules.retention_stamp (org_id, id, record_type_id, record_id, trigger_occurred_at, policy_id, policy_version, retain_until, status, stamped_at, created_by, updated_by)
                    VALUES ({org}, uuidv7(), {r.TypeId}, {r.Id}, {triggerAt}, {policy.Id}, {policy.Version}, {until}, 'running', {clock.UtcNow}, {actor.ActorId}, {actor.ActorId})
                    ON CONFLICT (org_id, record_type_id, record_id) DO NOTHING
                    RETURNING id AS "Value"
                    """).ToListAsync(ct);
                if (inserted.Count == 0) continue;
                await audit.WriteAsync(new AuditEntry(RetentionEvents.StampAnchored, PackRecordEntityTypes.Record, r.Id, null,
                    new { retain_until = until, stamp_id = inserted[0], policy_id = policy.Id, policy_version = policy.Version, anchor_kind = policy.AnchorKind, anchor_date = outcome.AnchorDate },
                    null, SiteId: r.SiteId), ct);
            }
            else if (until > existing.RetainUntil)
            {
                await db.Database.ExecuteSqlAsync($"""
                    UPDATE rules.retention_stamp SET retain_until = {until}, policy_id = {policy.Id}, policy_version = {policy.Version}, updated_by = {actor.ActorId}, row_version = row_version + 1
                    WHERE id = {existing.Id} AND retain_until < {until}
                    """, ct);
                await audit.WriteAsync(new AuditEntry(RetentionEvents.StampAnchored, PackRecordEntityTypes.Record, r.Id, new { retain_until = existing.RetainUntil },
                    new { retain_until = until, stamp_id = existing.Id, policy_id = policy.Id, policy_version = policy.Version, anchor_kind = policy.AnchorKind, anchor_date = outcome.AnchorDate },
                    null, SiteId: r.SiteId), ct);
            }
        }
    }

    /// <summary>
    /// PEN-16 (GET /records/retention/pending-anchors): the closed records of the caller's records.view sites with no stamp because an anchor
    /// date is missing, with the missing anchor named. A record id that is not one of the caller's (another organization, another site,
    /// unknown) answers 404 with the body of an unknown id.
    /// </summary>
    /// <remarks>
    /// Run 9 Gate 4 V5 (PEN-32): a record of a type hidden from the caller is left out and its id answers the unknown-id 404; an external account
    /// (sign-only or external read) is not shown the organization's retention work: it lists none and every record id answers the same 404.
    /// </remarks>
    public async Task<IReadOnlyList<PendingAnchorView>> PendingAnchorsAsync(Guid? recordId, CancellationToken ct = default)
    {
        var sites = await RecordsViewSitesAsync(ct);
        var hiddenTypes = await visibility.HiddenTypesAsync(ct);
        var types = (await catalog.AllAsync(ct)).Where(t => !hiddenTypes.Contains(t.Code)).ToDictionary(t => t.Id);
        var external = await recordAccess.ExternalAsync(ct);
        if (recordId is { } wanted)
        {
            var rec = await db.Set<PackRecord>().AsNoTracking().Where(r => r.Id == wanted).Select(r => new { r.SiteId, r.RecordTypeId }).SingleOrDefaultAsync(ct);
            if (external || rec is null || (sites is not null && !sites.Contains(rec.SiteId)) || !types.TryGetValue(rec.RecordTypeId, out var wt)
                || !await catalog.PackOnAsync(wt.PackCode!, rec.SiteId, ct)) throw new NotFoundException("Record");
        }

        if (external) return [];

        var result = new List<PendingAnchorView>();
        foreach (var r in await AnchoredRecordsAsync(ct))
        {
            if (recordId is { } only && r.Id != only) continue;
            if (sites is not null && !sites.Contains(r.SiteId)) continue;
            if (!types.TryGetValue(r.TypeId, out var t) || !await catalog.PackOnAsync(t.PackCode!, r.SiteId, ct)) continue;
            if (await db.Set<RetentionStamp>().AsNoTracking().AnyAsync(s => s.RecordTypeId == r.TypeId && s.RecordId == r.Id, ct)) continue;
            var outcome = await EvaluateAsync(r.TypeId, r.Id, r.ClosedAt, ct);
            if (outcome.Missing is null) continue;
            result.Add(new PendingAnchorView(r.Id, t.Code, t.Name, r.SiteId, r.Title, outcome.AnchorKind ?? RetentionAnchorKinds.OwnEvent, outcome.Missing));
        }

        return result;
    }

    private async Task<IReadOnlySet<Guid>?> RecordsViewSitesAsync(CancellationToken ct)
    {
        if (!ActorKinds.IsEvaluated(actor.ActorKind)) return null;
        var a = await accessEvaluator.ForUserAsync(actor.ActorId, null, ct);
        if (!a.Grants.TryGetValue($"{Areas.Records}.{Actions.View}", out var set)) return new HashSet<Guid>();
        return set.AllSites ? null : set.SiteIds;
    }

    // ---------- acknowledgments (PEN-15) ----------

    /// <summary>The acknowledgments report (PEN-15-AC4): by record type code and the effective date range (from, to inclusive).</summary>
    public async Task<IReadOnlyList<RetentionAcknowledgmentView>> AcknowledgmentsAsync(string? recordType, DateOnly? from, DateOnly? to, CancellationToken ct = default)
    {
        var q = db.Set<RetentionAcknowledgment>().AsNoTracking();
        if (!string.IsNullOrWhiteSpace(recordType))
        {
            var code = recordType.Trim();
            q = q.Where(a => db.Set<RecordType>().Any(t => t.Id == a.RecordTypeId && t.Code == code));
        }

        if (from is { } f) q = q.Where(a => a.EffectiveFrom != null && a.EffectiveFrom >= f);
        if (to is { } t2) q = q.Where(a => a.EffectiveFrom != null && a.EffectiveFrom <= t2);
        q = await WithoutHiddenTypesAsync(q, ct); // Run 12 Gate 4 (CSE-26, F1027)
        return await AcknowledgmentViewsAsync(await q.OrderByDescending(a => a.AcknowledgedAt).Take(500).ToListAsync(ct), ct);
    }

    public async Task<RetentionAcknowledgmentView> AcknowledgmentAsync(Guid id, CancellationToken ct = default) =>
        (await AcknowledgmentViewsAsync([await (await WithoutHiddenTypesAsync(db.Set<RetentionAcknowledgment>().AsNoTracking(), ct)).SingleOrDefaultAsync(a => a.Id == id, ct)
                                         ?? throw new NotFoundException("Retention acknowledgment")], ct))[0];

    /// <summary>Run 12 Gate 4 (CSE-26, F1027): the acknowledgments of a record type hidden from the caller are left out (by id: the unknown-id 404).</summary>
    private async Task<IQueryable<RetentionAcknowledgment>> WithoutHiddenTypesAsync(IQueryable<RetentionAcknowledgment> q, CancellationToken ct)
    {
        var hidden = (await visibility.HiddenTypesAsync(ct)).ToList();
        return hidden.Count == 0 ? q : q.Where(a => !db.Set<RecordType>().Any(t => t.Id == a.RecordTypeId && hidden.Contains(t.Code)));
    }

    private async Task<List<RetentionAcknowledgmentView>> AcknowledgmentViewsAsync(List<RetentionAcknowledgment> rows, CancellationToken ct)
    {
        var typeIds = rows.Select(r => r.RecordTypeId).Distinct().ToList();
        var types = await db.Set<RecordType>().AsNoTracking().Where(t => typeIds.Contains(t.Id)).ToDictionaryAsync(t => t.Id, ct);
        var floorIds = rows.Select(r => r.FloorPolicyId).Distinct().ToList();
        var floors = await db.Set<RetentionPolicy>().AsNoTracking().Where(p => floorIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.SourceCitation, ct);
        var userIds = rows.Select(r => r.AcknowledgedBy).Distinct().ToList();
        var names = await db.Set<AppUser>().AsNoTracking().Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        return rows.Select(r => new RetentionAcknowledgmentView(r.Id, r.RecordTypeId, types[r.RecordTypeId].Code, types[r.RecordTypeId].Name, r.FloorValue, r.FloorUnit,
            floors.GetValueOrDefault(r.FloorPolicyId), r.SetValue, r.SetUnit, r.Reason, r.AcknowledgedBy, names.GetValueOrDefault(r.AcknowledgedBy), r.AcknowledgedAt, r.EffectiveFrom,
            r.Status, r.ProposalId, r.PolicyId)).ToList();
    }

    private static bool Covers(LegalHold h, RetentionStamp s) => h.ScopeKind switch
    {
        "record_type_range" => h.ScopeRecordTypeId == s.RecordTypeId
            && (h.DateFrom == null || DateOnly.FromDateTime(s.TriggerOccurredAt.UtcDateTime) >= h.DateFrom)
            && (h.DateTo == null || DateOnly.FromDateTime(s.TriggerOccurredAt.UtcDateTime) <= h.DateTo),
        _ => h.ScopeRecordId == s.RecordId,
    };

    // ---------- legal holds ----------

    public async Task<IReadOnlyList<HoldView>> HoldsAsync(bool? active, CancellationToken ct = default)
    {
        var q = db.Set<LegalHold>().AsQueryable();
        if (active == true) q = q.Where(h => h.ReleasedAt == null);
        if (active == false) q = q.Where(h => h.ReleasedAt != null);
        var holds = await q.OrderByDescending(h => h.PlacedAt).ToListAsync(ct);
        return await ToViewsAsync(holds, ct);
    }

    public async Task<HoldView> HoldAsync(Guid id, CancellationToken ct = default) =>
        (await ToViewsAsync([await db.Set<LegalHold>().SingleOrDefaultAsync(h => h.Id == id, ct) ?? throw new NotFoundException("Legal hold")], ct))[0];

    public async Task<Guid> PlaceHoldAsync(PlaceHoldRequest req, CancellationToken ct = default)
    {
        var errors = new Dictionary<string, string[]>();
        if (req.ScopeKind is not ("record" or "asset" or "user" or "record_type_range")) errors["scopeKind"] = ["Choose what the hold covers."];
        if (req.ScopeKind is "record" or "asset" or "user" && req.ScopeRecordId is null) errors["scopeRecordId"] = ["Scope target is required."];
        if (req.ScopeKind == "record_type_range" && req.ScopeRecordTypeId is null) errors["scopeRecordTypeId"] = ["Scope target is required."];
        if (string.IsNullOrWhiteSpace(req.Reason)) errors["reason"] = ["Reason is required."];
        if (req.DateFrom is { } df && req.DateTo is { } dt && dt < df) errors["dateTo"] = ["The end date is before the start date."];
        if (errors.Count > 0) throw new ValidationException(errors);
        if (req.ScopeKind == "user" && !await db.Set<AppUser>().AnyAsync(u => u.Id == req.ScopeRecordId, ct)) throw new ValidationException("scopeRecordId", "No user with this id in this organization.");
        // Run 12 Gate 4 (CSE-26, F1027): a record type hidden from the caller answers like an unknown type
        var hiddenTypes = (await visibility.HiddenTypesAsync(ct)).ToList();
        if (req.ScopeKind == "record_type_range" && !await db.Set<RecordType>().AnyAsync(t => t.Id == req.ScopeRecordTypeId && !hiddenTypes.Contains(t.Code), ct))
            throw new ValidationException("scopeRecordTypeId", "Choose a record type.");
        // Run 12 Gate 4 (CSE-26): a pack record of a hidden type answers like an unknown id (the 404-vs-200 existence oracle closed)
        if (req.ScopeKind == "record" && hiddenTypes.Count > 0 && await (from p in db.Set<PackRecord>().AsNoTracking()
                                                                          join t in db.Set<RecordType>().AsNoTracking() on p.RecordTypeId equals t.Id
                                                                          where p.Id == req.ScopeRecordId && hiddenTypes.Contains(t.Code)
                                                                          select p.Id).AnyAsync(ct))
            throw new NotFoundException("Record");
        // Run 3 R6b (WOM-49 AC4): a hold names a record of the caller's own organization; another organization's id (or none) answers 404
        if (req.ScopeKind == "asset" && !await db.Set<Asset>().AnyAsync(a => a.Id == req.ScopeRecordId, ct)) throw new NotFoundException("Record");
        if (req.ScopeKind == "record" && !await RecordExistsAsync(req.ScopeRecordId!.Value, ct)) throw new NotFoundException("Record");
        var hold = new LegalHold
        {
            OrgId = db.ScopeOrgId!.Value, Id = Ids.New(), ScopeKind = req.ScopeKind, ScopeRecordTypeId = req.ScopeKind == "record_type_range" ? req.ScopeRecordTypeId : null,
            ScopeRecordId = req.ScopeKind == "record_type_range" ? null : req.ScopeRecordId, DateFrom = req.DateFrom, DateTo = req.DateTo, Reason = req.Reason.Trim(),
            PlacedBy = actor.ActorId, PlacedAt = clock.UtcNow,
        };
        db.Add(hold);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("legal_hold.placed", "legal_hold", hold.Id, null,
            new { hold.ScopeKind, hold.ScopeRecordTypeId, hold.ScopeRecordId, hold.DateFrom, hold.DateTo, hold.Reason }, hold.Reason), ct);
        await stamper.StampAsync(RecordTypes.LegalHold, hold.Id, hold.PlacedAt, ct);
        await RunEligibilityAsync(ct);
        return hold.Id;
    }

    private static readonly System.Text.RegularExpressions.Regex TableName = new(@"^[a-z_][a-z0-9_]*\.[a-z_][a-z0-9_]*$");

    /// <summary>
    /// Run 3 R6b (WOM-49 AC4): whether the id is a row of a registered record type's table that the caller's organization can see. The
    /// tables come from the record-type catalog (rules.record_type.table_name), limited to tenant-owned tables (an id and an org_id
    /// column) the application role may read; the lookup runs as the application role under row-level security, so another
    /// organization's row is not found.
    /// </summary>
    private async Task<bool> RecordExistsAsync(Guid id, CancellationToken ct)
    {
        var catalog = await db.Set<RecordType>().AsNoTracking().Select(t => t.TableName).Distinct().ToListAsync(ct);
        var names = catalog.ToArray();
        var tables = await db.Database.SqlQuery<string>($"""
            SELECT c.table_schema || '.' || c.table_name AS "Value" FROM information_schema.columns c
            WHERE c.column_name = 'id' AND (c.table_schema || '.' || c.table_name) = ANY({names})
              AND EXISTS (SELECT 1 FROM information_schema.columns o WHERE o.table_schema = c.table_schema AND o.table_name = c.table_name AND o.column_name = 'org_id')
              AND has_table_privilege(current_user, quote_ident(c.table_schema) || '.' || quote_ident(c.table_name), 'SELECT')
            """).ToListAsync(ct);
        var safe = tables.Where(t => TableName.IsMatch(t)).Distinct().ToList();
        if (safe.Count == 0) return false;
        var sql = "SELECT (" + string.Join(" OR ", safe.Select(t => $"EXISTS (SELECT 1 FROM {t} WHERE id = {{0}})")) + ") AS \"Value\"";
        return await db.Database.SqlQueryRaw<bool>(sql, id).SingleAsync(ct);
    }

    public async Task ReleaseHoldAsync(Guid id, ReleaseHoldRequest req, CancellationToken ct = default)
    {
        var hold = await db.Set<LegalHold>().SingleOrDefaultAsync(h => h.Id == id, ct) ?? throw new NotFoundException("Legal hold");
        if (hold.ReleasedAt is not null) throw new ConflictException("This hold is already released.");
        if (hold.RowVersion != req.RowVersion) throw new ConcurrencyException();
        if (string.IsNullOrWhiteSpace(req.Reason)) throw new ValidationException("reason", "Release needs a reason.");
        // R6j C3 (D90): releasing through a delegation on the placer's behalf counts as the placer releasing (PLT-17)
        approvals.EnsureSeparateApprover(hold.PlacedBy, actor.ActorId, "You placed this hold, or act for the person who did. Another person must release it.");
        hold.ReleasedAt = clock.UtcNow;
        hold.ReleasedBy = actor.ActorId;
        hold.ReleaseReason = req.Reason.Trim();
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("legal_hold.released", "legal_hold", hold.Id, new { released = false }, new { released = true }, hold.ReleaseReason), ct);
        await RunEligibilityAsync(ct);
    }

    private async Task<List<HoldView>> ToViewsAsync(List<LegalHold> holds, CancellationToken ct)
    {
        var userIds = holds.SelectMany(h => new[] { h.PlacedBy, h.ReleasedBy ?? Guid.Empty }).Distinct().ToList();
        var names = await db.Set<AppUser>().Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        var types = await db.Set<RecordType>().ToDictionaryAsync(t => t.Id, t => t.Name, ct);
        return holds.Select(h => new HoldView(h.Id, Reference("HOLD", h.Id), h.ScopeKind, h.ScopeRecordTypeId,
            h.ScopeRecordTypeId is { } t ? types.GetValueOrDefault(t) : null, h.ScopeRecordId, h.DateFrom, h.DateTo, h.Reason, h.PlacedBy,
            names.GetValueOrDefault(h.PlacedBy, "Unknown"), h.PlacedAt, h.ReleasedBy, h.ReleasedBy is { } r ? names.GetValueOrDefault(r) : null, h.ReleasedAt, h.ReleaseReason, h.RowVersion)).ToList();
    }

    // ---------- purge ----------

    public async Task<IReadOnlyList<PurgePolicyView>> PurgePoliciesAsync(CancellationToken ct = default)
    {
        var list = await db.Set<PurgePolicy>().OrderByDescending(p => p.CreatedAt).ToListAsync(ct);
        var result = new List<PurgePolicyView>();
        foreach (var p in list) result.Add(await ToViewAsync(p, ct));
        return result;
    }

    public async Task<PurgePolicyView> PurgePolicyAsync(Guid id, CancellationToken ct = default) =>
        await ToViewAsync(await db.Set<PurgePolicy>().SingleOrDefaultAsync(p => p.Id == id, ct) ?? throw new NotFoundException("Purge policy"), ct);

    public async Task<Guid> CreatePurgePolicyAsync(CreatePurgePolicyRequest req, CancellationToken ct = default)
    {
        var type = await db.Set<RecordType>().SingleOrDefaultAsync(t => t.Id == req.RecordTypeId, ct) ?? throw new ValidationException("recordTypeId", "Choose a record type.");
        if (!type.PurgeSupported) throw new ValidationException("recordTypeId", $"{type.Name} records cannot be purged.");
        var existing = await db.Set<PurgePolicy>().FirstOrDefaultAsync(p => p.RecordTypeId == type.Id && p.Status != "withdrawn", ct);
        if (existing is not null) throw new ConflictException($"A purge policy for {type.Name} already exists ({Reference("PRG", existing.Id)}). Open it instead.");
        var policy = new PurgePolicy
        {
            OrgId = db.ScopeOrgId!.Value, Id = Ids.New(), RecordTypeId = type.Id, Status = "draft",
            Criteria = JsonSerializer.Serialize(new { status = "eligible_kept", held = false }),
        };
        db.Add(policy);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("purge_policy.created", "purge_policy", policy.Id, null, new { record_type = type.Code, criteria = "eligible_kept, not held" }), ct);
        return policy.Id;
    }

    /// <summary>Dry run: counts what would be purged and what a hold excludes; changes nothing but the stored preview.</summary>
    public async Task<PurgePreview> PreviewAsync(Guid id, CancellationToken ct = default)
    {
        var policy = await db.Set<PurgePolicy>().SingleOrDefaultAsync(p => p.Id == id, ct) ?? throw new NotFoundException("Purge policy");
        if (policy.Status is "withdrawn") throw new ConflictException("A withdrawn policy cannot be previewed.");
        await RunEligibilityAsync(ct);
        var (candidates, excluded, ruleVersion) = await CandidatesAsync(policy, ct);
        var preview = new PurgePreview(Ids.New(), clock.UtcNow, candidates.Count, excluded, ruleVersion);
        policy.PreviewResult = JsonSerializer.Serialize(preview, JsonOpts);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("purge_policy.previewed", "purge_policy", policy.Id, null, new { would_purge = preview.WouldPurge, excluded_by_hold = excluded, dry_run_ref = preview.DryRunRef }), ct);
        return preview;
    }

    public async Task ApproveAsync(Guid id, int rowVersion, CancellationToken ct = default)
    {
        var policy = await db.Set<PurgePolicy>().SingleOrDefaultAsync(p => p.Id == id, ct) ?? throw new NotFoundException("Purge policy");
        if (policy.RowVersion != rowVersion) throw new ConcurrencyException();
        if (policy.Status != "draft" && policy.Status != "suspended") throw new ConflictException("Only a draft or suspended policy can be approved.");
        if (policy.PreviewResult is null) throw new ConflictException("Run the dry run preview before approval.");
        // R6j C3 (D90): approving through a delegation on the creator's behalf counts as the creator approving (PLT-17)
        approvals.EnsureSeparateApprover(policy.CreatedBy, actor.ActorId, "You created this draft, or act for the person who did; another approver is required.");
        policy.Status = "approved";
        policy.ApprovedBy = actor.ActorId;
        policy.ApprovedAt = clock.UtcNow;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("purge_policy.approved", "purge_policy", policy.Id, new { status = "draft" }, new { status = "approved" }), ct);
    }

    public async Task SetStatusAsync(Guid id, string status, string reason, CancellationToken ct = default)
    {
        if (status is not ("suspended" or "withdrawn")) throw new ValidationException("status", "Choose suspend or withdraw.");
        if (string.IsNullOrWhiteSpace(reason)) throw new ValidationException("reason", "Give a reason.");
        var policy = await db.Set<PurgePolicy>().SingleOrDefaultAsync(p => p.Id == id, ct) ?? throw new NotFoundException("Purge policy");
        if (policy.Status == "withdrawn") throw new ConflictException("This policy is withdrawn.");
        var before = policy.Status;
        policy.Status = status;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry($"purge_policy.{status}", "purge_policy", policy.Id, new { status = before }, new { status }, reason), ct);
    }

    /// <summary>
    /// Executes an approved, previewed policy: writes the purge record first, sets app.purge_record_id for the database
    /// guard, deletes only eligible-kept unheld records (children first), marks their stamps purged, audits the run.
    /// </summary>
    public async Task<PurgeRecordView> ExecuteAsync(Guid id, CancellationToken ct = default)
    {
        var policy = await db.Set<PurgePolicy>().SingleOrDefaultAsync(p => p.Id == id, ct) ?? throw new NotFoundException("Purge policy");
        if (policy.Status != "approved") throw new ConflictException("Execute is available after approval.");
        var preview = policy.PreviewResult is null ? null : JsonSerializer.Deserialize<PurgePreview>(policy.PreviewResult, JsonOpts);
        if (preview is null) throw new ConflictException("Run the dry run preview first.");
        await RunEligibilityAsync(ct);
        var type = await db.Set<RecordType>().SingleAsync(t => t.Id == policy.RecordTypeId, ct);
        var (candidates, _, ruleVersion) = await CandidatesAsync(policy, ct);
        var ids = candidates.Select(c => c.RecordId).OrderBy(x => x).ToList();
        var manifestHash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', ids))));
        var record = new PurgeRecord
        {
            OrgId = db.ScopeOrgId!.Value, Id = Ids.New(), PurgePolicyId = policy.Id, RecordTypeId = type.Id, RecordsPurged = ids.Count, RuleVersion = ruleVersion,
            ApprovedBy = policy.ApprovedBy!.Value, ExecutedBy = actor.ActorId, ExecutedAt = clock.UtcNow, ManifestHash = manifestHash, DryRunRef = preview.DryRunRef,
        };
        db.Add(record);
        await db.SaveChangesAsync(ct);
        await db.Database.ExecuteSqlAsync($"SELECT set_config('app.purge_record_id', {record.Id.ToString()}, true)", ct);
        if (ids.Count > 0)
        {
            // R3a (T25): the owning module audits its own records before they go (the audit rows stay after the purge)
            foreach (var observer in purgeObservers) await observer.OnPurgingAsync(type.Code, ids, policy.Id, record.Id, ct);
            if (type.Code == RecordTypes.WorkRequest)
            {
                // Run 7 CO-R7-15 I-1 (Run 3 ruling 1): ww_app holds no DELETE on the request family; the SECURITY DEFINER function
                // deletes the children and then the requests of this organization, with the delete guard still firing per row
                var deleted = await db.Database.SqlQueryRaw<int>("SELECT rules.purge_request_family({0}) AS \"Value\"", new object[] { ids.ToArray() }).SingleAsync(ct);
                if (deleted != ids.Count)
                    throw new ConflictException($"{ids.Count - deleted} of {ids.Count} could not be purged; nothing was purged."); // review fix round 2 (28): the ids were recomputed in this transaction
            }
            else
            {
                var table = SchemaCatalogExtras.All().Single(t => t.FullName == type.TableName && t.OrgIdNotNull).FullName;
                var children = await db.Set<RecordType>().Where(t => t.FollowsRecordTypeId == type.Id).ToListAsync(ct);
                foreach (var child in children)
                {
                    var childTable = SchemaCatalogExtras.All().Single(t => t.FullName == child.TableName && t.OrgIdNotNull).FullName;
                    var col = child.FollowsColumn!;
                    if (!col.All(c => char.IsAsciiLetterLower(c) || c == '_')) throw new InvalidOperationException("invalid follows column");
                    // table and column come from the schema catalog allow-list and the record_type registry, never from input
                    var childSql = "DELETE FROM " + childTable + " WHERE " + col + " = ANY(@p0)";
                    await db.Database.ExecuteSqlRawAsync(childSql, [ids.ToArray()], ct);
                }

                var deleteSql = "DELETE FROM " + table + " WHERE id = ANY(@p0)";
                await db.Database.ExecuteSqlRawAsync(deleteSql, [ids.ToArray()], ct);
            }

            foreach (var s in candidates) s.Status = "purged";
            await db.SaveChangesAsync(ct);
        }

        await db.Database.ExecuteSqlAsync($"SELECT set_config('app.purge_record_id', '', true)", ct);
        await audit.WriteAsync(new AuditEntry("purge.executed", "purge_record", record.Id, null,
            new { record_type = type.Code, records_purged = ids.Count, rule_version = ruleVersion, manifest_hash = manifestHash, dry_run_ref = preview.DryRunRef }), ct);
        await stamper.StampAsync(RecordTypes.PurgeRecord, record.Id, record.ExecutedAt, ct);
        return (await PurgeRecordsAsync(policy.Id, ct)).Single(r => r.Id == record.Id);
    }

    public async Task<IReadOnlyList<PurgeRecordView>> PurgeRecordsAsync(Guid? policyId, CancellationToken ct = default)
    {
        var q = db.Set<PurgeRecord>().AsQueryable();
        if (policyId is { } p) q = q.Where(r => r.PurgePolicyId == p);
        var rows = await q.OrderByDescending(r => r.ExecutedAt).ToListAsync(ct);
        var userIds = rows.SelectMany(r => new[] { r.ApprovedBy, r.ExecutedBy }).Distinct().ToList();
        var names = await db.Set<AppUser>().Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        var types = await db.Set<RecordType>().ToDictionaryAsync(t => t.Id, t => t.Name, ct);
        return rows.Select(r => new PurgeRecordView(r.Id, r.PurgePolicyId, types[r.RecordTypeId], r.RecordsPurged, r.RuleVersion,
            names.GetValueOrDefault(r.ApprovedBy, "Unknown"), names.GetValueOrDefault(r.ExecutedBy, "Unknown"), r.ExecutedAt, r.ManifestHash, r.DryRunRef)).ToList();
    }

    private async Task<(List<RetentionStamp> Candidates, int Excluded, int RuleVersion)> CandidatesAsync(PurgePolicy policy, CancellationToken ct)
    {
        var today = await BusinessDate.TodayAsync(db, ct);
        var expired = await db.Set<RetentionStamp>().Where(s => s.RecordTypeId == policy.RecordTypeId && s.RetainUntil < today
            && (s.Status == "eligible_kept" || s.Status == "held")).ToListAsync(ct);
        var holds = await db.Set<LegalHold>().Where(h => h.ReleasedAt == null).ToListAsync(ct);
        var candidates = expired.Where(s => s.Status == "eligible_kept" && !holds.Any(h => Covers(h, s))).ToList();
        var ruleVersion = candidates.Count == 0 ? 0 : candidates.Max(s => s.PolicyVersion);
        return (candidates, expired.Count - candidates.Count, ruleVersion);
    }

    private async Task<PurgePolicyView> ToViewAsync(PurgePolicy p, CancellationToken ct)
    {
        var type = await db.Set<RecordType>().SingleAsync(t => t.Id == p.RecordTypeId, ct);
        var ids = new[] { p.CreatedBy, p.ApprovedBy ?? Guid.Empty };
        var names = await db.Set<AppUser>().Where(u => ids.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        var preview = p.PreviewResult is null ? null : JsonSerializer.Deserialize<PurgePreview>(p.PreviewResult, JsonOpts);
        return new PurgePolicyView(p.Id, Reference("PRG", p.Id), type.Id, type.Name, "Eligible and kept, not held", p.Status, p.CreatedBy, names.GetValueOrDefault(p.CreatedBy, "Unknown"),
            p.ApprovedBy, p.ApprovedBy is { } a ? names.GetValueOrDefault(a) : null, p.ApprovedAt, preview, p.RowVersion);
    }

    private async Task LogChangeAsync(Guid itemId, string summary, AuditRef ev, CancellationToken ct)
    {
        db.Add(new ConfigurationChange
        {
            OrgId = db.ScopeOrgId!.Value, Id = Ids.New(), ItemType = ProposalItem, ItemId = itemId, Summary = summary,
            AuditEventId = ev.Id, AuditOccurredAt = ev.OccurredAt,
        });
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Human reference derived from the id (prefix plus the last six hex digits); numbering sequences arrive in R3.</summary>
    public static string Reference(string prefix, Guid id) => $"{prefix}-{id.ToString("N")[^6..].ToUpperInvariant()}";

    private static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

    // audit old/new values are written in snake_case (AuditWriter.ToJson)
    private static readonly JsonSerializerOptions SnakeOpts = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    // AnchorKind and AnchorEvent (PEN-16) are absent from proposals stored before M032 and read as own_event
    private sealed record ProposalBody(Guid RecordTypeId, int PeriodValue, string PeriodUnit, string Basis, string? SourceCitation, DateOnly EffectiveFrom,
        string? AnchorKind = null, string? AnchorEvent = null, string? AnchorEventB = null, string? AnchorLinkRelation = null, string? AnchorLinkRelationB = null,
        Guid? AcknowledgmentId = null); // Run 12 R6 (F913): the holder's pending acknowledgment the proposal joined (its row keeps a null proposal_id)

    private sealed record IdAt(Guid Id, DateTimeOffset At);
}

public sealed record Page<T>(IReadOnlyList<T> Items, int Total, int PageNumber, int PageSize);

/// <summary>Run 9 R2 (PEN-16): which anchored policies the engine evaluates now.</summary>
public static class RetentionAnchorRules
{
    /// <summary>
    /// later_of with its second event, or linked_record_event with its relation: evaluated by the daily pass. A Run 3 policy of those kinds
    /// without them stays unevaluated (the record is kept, "eligible: never").
    /// </summary>
    public static bool IsResolvable(RetentionPolicy p) =>
        (p.AnchorKind == RetentionAnchorKinds.LaterOf && p.AnchorEventB is not null) || (p.AnchorKind == RetentionAnchorKinds.LinkedRecordEvent && p.AnchorLinkRelation is not null)
        || IsDeferredOwnEvent(p);

    /// <summary>
    /// Run 13 R4 (FLT-47, FL6): an own-event anchor that happens after the record closes (qualification.ended: the ended date of the linked
    /// qualification or the record's own ended date) is stamped by the daily pass once the date exists, like the evaluated anchors; until then
    /// the record waits (listed by the pending anchors).
    /// </summary>
    public static bool IsDeferredOwnEvent(RetentionPolicy p) =>
        p.AnchorKind == RetentionAnchorKinds.OwnEvent && p.AnchorEvent == RetentionAnchors.QualificationEnded;
}

/// <summary>The states of rules.retention_acknowledgment (M090).</summary>
public static class RetentionAcknowledgmentStates
{
    public const string Pending = "pending";
    public const string Applied = "applied";
    public const string Withdrawn = "withdrawn";
}
