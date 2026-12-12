using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Purchasing.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Purchasing;

/// <summary>
/// RQ4 approve, RQ5 reject, RQ6 change (spec 5.2, 5.3, 5.5, 5.6). The decision is computed on the server for the caller:
/// the requester never decides (requester_cannot_approve), the verb purchasing.approve at the site is needed, and administer when the
/// approval rule rows ask for it (highest level among the rows matching the total, each category subtotal and the related requisitions).
/// The split check is detective: a submitted requisition with related requisitions (same requester and vendor, or both vendor-less and
/// a shared category, within split_window_hours) needs the approver's "I have seen the related requisitions". The small-site
/// duty-separation exception is not built (setting off, r3_design.md section 0).
/// </summary>
public sealed partial class RequisitionService
{
    public async Task<RequisitionView> ApproveAsync(Guid id, ApproveBody body, CancellationToken ct)
    {
        var r = await VisibleAsync(id, ct);
        if (r.State == RequisitionStates.Approved && await LastDecisionByMeAsync(r.Id, RequisitionDecisions.Approve, ct)) return await ViewAsync(r, ct); // idempotent replay
        if (body.RowVersion is { } rv && rv != r.RowVersion) throw new ConcurrencyException(await ViewAsync(r, ct));
        var (level, split) = await EnsureCanDecideAsync(r, ct);
        // Run 7 CO-R7-13 (CSE-R6-28): a caller who cannot see the amount cannot approve it, and is never told it (no total in the body or
        // the message); checked before the amount fields, so the stale-amount answer below only reaches a caller who sees prices
        if (!await priceVisibility.SeesRequisitionPricesAsync(r.RequesterUserId, r.SiteId, ct))
            throw new CodedException(403, DecisionReasons.AmountUnavailable, "You cannot see this requisition's amount, so you cannot approve it.");
        // Run 6 CO-R6-7 item 7 (integrity, docs/api/CHANGELOG.md): the row version and the amount the approver reviewed are mandatory.
        // Checked after the idempotent replay (a replay without them answers the first result) and after the caller's decision (a person
        // who may not decide is still refused 403/409 first)
        if (body.RowVersion is null || body.AmountUsd is null)
        {
            const string message = "Send the row version and the amount you reviewed.";
            var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
            if (body.RowVersion is null) errors["rowVersion"] = [message];
            if (body.AmountUsd is null) errors["amountUsd"] = [message];
            throw new ValidationException(errors, message);
        }

        if (body.AmountUsd.Value != r.TotalUsd)
            throw new CodedException(409, PurchasingErrors.StaleAmount, $"The amount changed to {r.TotalUsd:0.00} USD since you opened it; review it again.",
                new Dictionary<string, object?> { ["totalUsd"] = r.TotalUsd });
        var reason = await insurance.CheckAsync(r.VendorId, r.SiteId, body.InsuranceOverrideReason ?? r.InsuranceOverrideReason, ct);
        if (reason is not null) r.InsuranceOverrideReason = reason;
        var acknowledged = body.SplitAcknowledged == true;
        if ((r.SplitFlag || split.Count > 0) && !acknowledged)
            throw new CodedException(422, PurchasingErrors.SplitAcknowledgementRequired,
                $"Related requisitions in the last window: {split.Count}, total {split.TotalUsd:0.00} USD. Tick \"I have seen the related requisitions\" to approve.");
        var now = clock.UtcNow;
        await AddDecisionAsync(r, RequisitionDecisions.Approve, null, level, acknowledged, null, ct);
        r.State = RequisitionStates.Approved;
        r.ApprovedAt = now;
        r.ApprovedBy = access.ActorId;
        if (acknowledged) r.SplitAcknowledgedBy = access.ActorId;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(PurchasingEvents.RequisitionApproved, PurchasingEntityTypes.Requisition, r.Id, new { state = RequisitionStates.Submitted },
            new { state = r.State, amount = r.TotalUsd, requiredLevel = level, exceptionUsed = false, splitAcknowledged = acknowledged }, null, r.SiteId), ct);
        await notices.RequisitionDecidedAsync(r, RequisitionDecisions.Approve, ct);
        return await ViewAsync(r, ct);
    }

    public async Task<RequisitionView> RejectAsync(Guid id, ReasonBody body, CancellationToken ct)
    {
        var r = await VisibleAsync(id, ct);
        var (level, _) = await EnsureCanDecideAsync(r, ct);
        var reason = PurchasingText.Reason(body.Reason, 300);
        await AddDecisionAsync(r, RequisitionDecisions.Reject, reason, level, false, null, ct);
        r.State = RequisitionStates.Rejected;
        r.RejectedReason = reason;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(PurchasingEvents.RequisitionRejected, PurchasingEntityTypes.Requisition, r.Id, new { state = RequisitionStates.Submitted },
            new { state = r.State }, reason, r.SiteId), ct);
        await notices.RequisitionDecidedAsync(r, RequisitionDecisions.Reject, ct);
        return await ViewAsync(r, ct);
    }

    /// <summary>RQ6: quantities and line removal only, at least one line stays; the changer cannot also approve in the same step (it goes back to the requester).</summary>
    public async Task<RequisitionView> ChangeAsync(Guid id, ChangeBody body, CancellationToken ct)
    {
        var r = await VisibleAsync(id, ct);
        if (body.RowVersion is { } rv && rv != r.RowVersion) throw new ConcurrencyException(await ViewAsync(r, ct));
        var (level, _) = await EnsureCanDecideAsync(r, ct);
        var reason = PurchasingText.Reason(body.Reason);
        var changes = body.Lines ?? [];
        if (changes.Count == 0) throw new ValidationException("lines", "Change at least one quantity or remove a line.");
        var lines = await LiveLinesAsync(r.Id, ct);
        var log = new List<object>();
        foreach (var c in changes)
        {
            var line = lines.SingleOrDefault(l => l.Id == c.LineId) ?? throw new ValidationException("lines", "A changed line is not on the requisition.");
            if (c.Remove == true)
            {
                line.RemovedAt = clock.UtcNow;
                line.RemovedBy = access.ActorId;
                line.RemovedByApprover = true;
                log.Add(new { lineId = line.Id, lineNo = line.LineNo, removed = true, quantityBefore = line.Quantity });
            }
            else if (c.Quantity is { } q)
            {
                if (q <= 0 || decimal.Round(q, 4) != q) throw new ValidationException("lines", "Enter a quantity greater than zero (at most 4 decimals).");
                log.Add(new { lineId = line.Id, lineNo = line.LineNo, quantityBefore = line.Quantity, quantityAfter = q });
                line.Quantity = q;
                line.LineTotalUsd = line.EstimatedUnitPriceUsd is { } p ? PurchasingMath.Cents(q * p) : null;
            }
        }

        if (lines.All(l => l.RemovedAt != null)) throw new CodedException(422, PurchasingErrors.NoLines, "At least one line must stay; reject the requisition instead.");
        var before = r.TotalUsd;
        await db.SaveChangesAsync(ct);
        await RecomputeTotalAsync(r, ct);
        await AddDecisionAsync(r, RequisitionDecisions.Change, reason, level, false, PurchasingText.ToJson(log), ct, before);
        r.State = RequisitionStates.Changed;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(PurchasingEvents.RequisitionChanged, PurchasingEntityTypes.Requisition, r.Id, new { state = RequisitionStates.Submitted, total = before },
            new { kind = PurchasingEventKinds.ApproverChange, state = r.State, total = r.TotalUsd, lines = log }, reason, r.SiteId), ct);
        await notices.RequisitionDecidedAsync(r, RequisitionDecisions.Change, ct);
        return await ViewAsync(r, ct);
    }

    // ------------------------------------------------------------------ the decision, computed for the caller

    /// <summary>
    /// The duty-separation decision of the CALLER on a requisition (r3_design.md section 3): canDecide with reasonCode null, or the first
    /// reason it is refused: not_submitted, requester_cannot_approve, missing_approve_permission, needs_administer.
    /// </summary>
    public async Task<DecisionView> DecisionAsync(Requisition r, CancellationToken ct)
    {
        var split = await SplitAsync(r, ct);
        var level = await RequiredLevelAsync(r, split.TotalUsd, ct);
        string? reason = null;
        if (r.State != RequisitionStates.Submitted) reason = DecisionReasons.NotSubmitted;
        else if (r.RequesterUserId == access.ActorId) reason = DecisionReasons.RequesterCannotApprove;
        else if ((await ContentAuthorsAsync(r, ct)).Contains(access.ActorId)) reason = DecisionReasons.EditorCannotApprove; // K255
        else if (!await access.HasForSiteAsync(Actions.Approve, r.SiteId, ct)) reason = DecisionReasons.MissingApprovePermission;
        else if (level == ApprovalLevels.Administer && !await access.HasForSiteAsync(Actions.Administer, r.SiteId, ct)) reason = DecisionReasons.NeedsAdminister;
        var prices = await access.SeesRequisitionPricesAsync(r.RequesterUserId, r.SiteId, ct); // K250
        return new DecisionView(reason is null, reason, level, new SplitView(split.Count, prices ? split.TotalUsd : null, r.SplitFlag || split.Count > 0));
    }

    /// <summary>
    /// K255 (CSE-R5-04, CSE-R5-09): every person who wrote the requisition's content: the person who drafted it (a human draft), the last
    /// person who saved it (submit, resubmit and edit after approval save it last before it is Submitted), everyone who added, edited or
    /// removed one of its lines (an approver's Change included) and every approver who changed it. None of them may decide it; the system
    /// actor of a reorder draft is not a person and is ignored.
    /// </summary>
    private async Task<HashSet<Guid>> ContentAuthorsAsync(Requisition r, CancellationToken ct)
    {
        var lines = await db.Set<RequisitionLine>().AsNoTracking().Where(l => l.RequisitionId == r.Id)
            .Select(l => new { l.CreatedBy, l.UpdatedBy, l.RemovedBy }).ToListAsync(ct);
        var changers = await db.Set<RequisitionDecision>().AsNoTracking().Where(d => d.RequisitionId == r.Id && d.Decision == RequisitionDecisions.Change)
            .Select(d => d.DecidedBy).ToListAsync(ct);
        var set = new HashSet<Guid> { r.RequesterUserId, r.CreatedBy, r.UpdatedBy };
        foreach (var l in lines)
        {
            set.Add(l.CreatedBy);
            set.Add(l.UpdatedBy);
            if (l.RemovedBy is { } rb) set.Add(rb);
        }

        set.UnionWith(changers);
        set.Remove(SystemActor.Id);
        return set;
    }

    private async Task<(string Level, (int Count, decimal TotalUsd) Split)> EnsureCanDecideAsync(Requisition r, CancellationToken ct)
    {
        var d = await DecisionAsync(r, ct);
        switch (d.ReasonCode)
        {
            case null: return (d.RequiredLevel, await SplitAsync(r, ct)); // the deciding approver sees amounts (K250); read them, not the view
            case DecisionReasons.NotSubmitted: throw NotInState(r, "be decided");
            case DecisionReasons.RequesterCannotApprove:
                throw new CodedException(409, PurchasingErrors.SelfApproval, "You raised this requisition; another person must decide it.");
            case DecisionReasons.EditorCannotApprove:
                throw new CodedException(409, PurchasingErrors.EditorCannotApprove,
                    "You drafted, edited, submitted or changed this requisition; another approver must decide it.");
            case DecisionReasons.NeedsAdminister:
                throw new CodedException(403, PurchasingErrors.NeedsAdminister, "This amount needs approval by a purchasing administrator.");
            default: throw new ForbiddenException("You cannot approve requisitions at this site.");
        }
    }

    /// <summary>
    /// The highest level among the matching rows of purchasing.approval (spec 5.3): a row {category (code or id) or "any", over_amount_usd,
    /// required_level} matches when its amount is exceeded by the evaluated amount: for "any" the larger of the own total and the own total
    /// plus the related requisitions (so a split cannot slip under a row), for a category the subtotal of its lines. Approval is always
    /// required (approval_always_required), so the floor is approve.
    /// </summary>
    [RuleGoverned]
    private async Task<string> RequiredLevelAsync(Requisition r, decimal siblingTotal, CancellationToken ct)
    {
        var rows = await rules.JsonAsync(PurchasingRules.ApprovalSet, PurchasingRules.ApprovalRows, ct);
        var level = ApprovalLevels.Approve;
        if (rows is not { ValueKind: JsonValueKind.Array } list) return level;
        var lines = await LiveLinesAsync(r.Id, ct);
        var categoryIds = lines.Where(l => l.CategoryId != null).Select(l => l.CategoryId!.Value).Distinct().ToList();
        var codes = await db.Set<ConfigListValue>().AsNoTracking().Where(v => categoryIds.Contains(v.Id)).ToDictionaryAsync(v => v.Id, v => v.Code, ct);
        var overall = Math.Max(r.TotalUsd, r.TotalUsd + siblingTotal);
        foreach (var row in list.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Object))
        {
            var over = row.TryGetProperty("over_amount_usd", out var o) && o.ValueKind == JsonValueKind.Number ? o.GetDecimal() : 0m;
            var required = row.TryGetProperty("required_level", out var l) ? l.GetString() : null;
            var category = row.TryGetProperty("category", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() : null;
            decimal amount;
            if (category is null || category == "any") amount = overall;
            else amount = lines.Where(x => CategoryMatches(category, x.CategoryId, codes)).Sum(x => x.LineTotalUsd ?? 0m);
            if (amount > over && ApprovalLevels.Rank(required) > ApprovalLevels.Rank(level)) level = required!;
        }

        return level;
    }

    /// <summary>
    /// Run 7 CO-R7-9 (a): the one category matcher of the purchasing.approval rows (requisition bands and held receipt lines): a row's
    /// category matches a line's category by its id string or by its code. A line without a category matches no category row.
    /// </summary>
    internal static bool CategoryMatches(string? rowCategory, Guid? lineCategoryId, IReadOnlyDictionary<Guid, string> codes) =>
        lineCategoryId is { } cid && (cid.ToString() == rowCategory || codes.GetValueOrDefault(cid) == rowCategory);

    /// <summary>
    /// Run 6 CO-R6-7 item 2 (CSE-R5-27 amount half, D24, RS11): the approval level a HELD receipt value of <paramref name="heldValueUsd"/>
    /// needs: the highest level among the purchasing.approval rows whose over_amount_usd the value exceeds (the same rule data as
    /// requisitions; no second set of numbers). Run 7 CO-R7-9 (a): rows of category "any" AND rows of the held goods' category
    /// (<paramref name="categoryId"/>, the requisition line's category) apply; with no category only "any" rows apply. The floor is approve.
    /// </summary>
    [RuleGoverned]
    internal async Task<string> HeldValueLevelAsync(decimal heldValueUsd, Guid? categoryId, CancellationToken ct)
    {
        var rows = await rules.JsonAsync(PurchasingRules.ApprovalSet, PurchasingRules.ApprovalRows, ct);
        var level = ApprovalLevels.Approve;
        if (rows is not { ValueKind: JsonValueKind.Array } list) return level;
        var codes = categoryId is { } cat
            ? await db.Set<ConfigListValue>().AsNoTracking().Where(v => v.Id == cat).ToDictionaryAsync(v => v.Id, v => v.Code, ct)
            : new Dictionary<Guid, string>();
        foreach (var row in list.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Object))
        {
            var category = row.TryGetProperty("category", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() : null;
            if (category is not null && category != "any" && !CategoryMatches(category, categoryId, codes)) continue;
            var over = row.TryGetProperty("over_amount_usd", out var o) && o.ValueKind == JsonValueKind.Number ? o.GetDecimal() : 0m;
            var required = row.TryGetProperty("required_level", out var l) ? l.GetString() : null;
            if (heldValueUsd > over && ApprovalLevels.Rank(required) > ApprovalLevels.Rank(level)) level = required!;
        }

        return level;
    }

    /// <summary>
    /// The split check (spec 5.5): OTHER requisitions by the same requester and the same vendor (or both without a vendor and sharing a
    /// category), Submitted, Approved, Changed or Ordered, submitted within split_window_hours of this one. Count and total.
    /// </summary>
    [RuleGoverned]
    internal async Task<(int Count, decimal TotalUsd)> SplitAsync(Requisition r, CancellationToken ct)
    {
        if (r.RequesterUserId == SystemActor.Id) return (0, 0m);
        var hours = await rules.NumberAsync(PurchasingRules.ApprovalSet, PurchasingRules.SplitWindowHours, ct);
        var at = r.SubmittedAt ?? clock.UtcNow;
        var from = at.AddTicks(-(long)(hours * TimeSpan.TicksPerHour));
        var to = at.AddTicks((long)(hours * TimeSpan.TicksPerHour));
        var candidates = await db.Set<Requisition>().AsNoTracking()
            .Where(x => x.Id != r.Id && x.RequesterUserId == r.RequesterUserId && RequisitionStates.SplitCounted.Contains(x.State) && x.SubmittedAt != null
                        && x.SubmittedAt >= from && x.SubmittedAt <= to && x.VendorId == r.VendorId)
            .Select(x => new { x.Id, x.TotalUsd }).ToListAsync(ct);
        if (r.VendorId is null && candidates.Count > 0)
        {
            var mine = await db.Set<RequisitionLine>().AsNoTracking().Where(l => l.RequisitionId == r.Id && l.RemovedAt == null && l.CategoryId != null)
                .Select(l => l.CategoryId!.Value).Distinct().ToListAsync(ct);
            var ids = candidates.Select(c => c.Id).ToList();
            var sharing = await db.Set<RequisitionLine>().AsNoTracking()
                .Where(l => ids.Contains(l.RequisitionId) && l.RemovedAt == null && l.CategoryId != null && mine.Contains(l.CategoryId.Value))
                .Select(l => l.RequisitionId).Distinct().ToListAsync(ct);
            candidates = candidates.Where(c => sharing.Contains(c.Id)).ToList();
        }

        return (candidates.Count, candidates.Sum(c => c.TotalUsd));
    }

    private async Task ApplySplitAsync(Requisition r, CancellationToken ct)
    {
        var (count, _) = await SplitAsync(r, ct);
        r.SplitFlag = count > 0;
        r.SplitSiblingCount = count;
    }

    private async Task AddDecisionAsync(Requisition r, string decision, string? reason, string level, bool splitAcknowledged, string? lineChanges, CancellationToken ct,
        decimal? amount = null)
    {
        var now = clock.UtcNow;
        db.Add(new RequisitionDecision
        {
            OrgId = r.OrgId, Id = Ids.New(), RequisitionId = r.Id, RoundNo = await RoundAsync(r.Id, ct), Decision = decision, DecidedBy = access.ActorId, DecidedAt = now,
            Reason = reason, AmountUsd = amount ?? r.TotalUsd, RequiredLevel = level, SplitAcknowledged = splitAcknowledged, LineChanges = lineChanges,
            CreatedAt = now, CreatedBy = access.ActorId,
        });
        await db.SaveChangesAsync(ct);
    }

    private async Task<bool> LastDecisionByMeAsync(Guid requisitionId, string decision, CancellationToken ct)
    {
        var last = await db.Set<RequisitionDecision>().AsNoTracking().Where(d => d.RequisitionId == requisitionId).OrderByDescending(d => d.RoundNo)
            .ThenByDescending(d => d.DecidedAt).FirstOrDefaultAsync(ct);
        return last is not null && last.Decision == decision && last.DecidedBy == access.ActorId;
    }
}

public static class RequisitionDecisions
{
    public const string Approve = "approve";
    public const string Reject = "reject";
    public const string Change = "change";
}
