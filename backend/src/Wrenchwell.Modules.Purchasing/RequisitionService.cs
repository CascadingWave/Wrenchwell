using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Config.Contracts;
using Wrenchwell.Modules.Inventory.Contracts;
using Wrenchwell.Modules.Purchasing.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Purchasing;

/// <summary>
/// Requisitions (INV-23, INV-18; Functional Spec Purchasing v1 section 5, RQ1-RQ12): one site per requisition, standard (catalogue
/// parts into a storeroom of the site) or direct (one line for one open work order, A5). Draft &gt; Submitted &gt; Approved | Rejected |
/// Changed &gt; Ordered | Cancelled. The submitter becomes the requester; the approver is never the requester (RS2, computed on the
/// server: <see cref="DecisionAsync"/>). Lines carry the purchase unit and its exact conversion factor frozen at entry. A site outside
/// the caller's purchasing.view sites answers 404. Every transition is audited in the same unit of work. No delete: a line is
/// removed (soft), a requisition cancelled.
/// </summary>
public sealed partial class RequisitionService(
    AppDbContext db, PurchasingAccess access, IAuditWriter audit, INumberingService numbering, PurchasingLookups lookups, PurchasingRuleValues rules,
    InsuranceCheck insurance, PurchasingNotices notices, IClock clock, IRequisitionPriceVisibility priceVisibility)
{
    private const string Entity = "Requisition";

    // ------------------------------------------------------------------ reads

    public async Task<IReadOnlyList<RequisitionListRow>> ListAsync(string? state, string? kind, bool? mine, bool? awaitingMyApproval, Guid? siteId, Guid? vendorId,
        string? source, string? q, CancellationToken ct)
    {
        var sites = await access.SitesAsync(Actions.View, ct);
        var query = db.Set<Requisition>().AsNoTracking();
        if (sites is not null) query = query.Where(r => sites.Contains(r.SiteId));
        if (!string.IsNullOrWhiteSpace(state)) query = query.Where(r => r.State == state);
        if (!string.IsNullOrWhiteSpace(kind)) query = query.Where(r => r.Kind == kind);
        if (!string.IsNullOrWhiteSpace(source)) query = query.Where(r => r.Source == source);
        if (siteId is { } s) query = query.Where(r => r.SiteId == s);
        if (vendorId is { } v) query = query.Where(r => r.VendorId == v);
        if (mine == true) query = query.Where(r => r.RequesterUserId == access.ActorId);
        if (awaitingMyApproval == true)
        {
            var approveSites = await access.SitesAsync(Actions.Approve, ct);
            query = query.Where(r => r.State == RequisitionStates.Submitted && r.RequesterUserId != access.ActorId);
            if (approveSites is not null) query = query.Where(r => approveSites.Contains(r.SiteId));
        }

        if (!string.IsNullOrWhiteSpace(q)) { var t = q.Trim().ToLower(); query = query.Where(r => r.Number.ToLower().Contains(t)); }
        var rows = await query.OrderByDescending(r => r.CreatedAt).ThenByDescending(r => r.Id).Take(500).ToListAsync(ct);
        var ids = rows.Select(r => r.Id).ToList();
        var counts = await db.Set<RequisitionLine>().AsNoTracking().Where(l => ids.Contains(l.RequisitionId) && l.RemovedAt == null).GroupBy(l => l.RequisitionId)
            .Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N, ct);
        var users = await lookups.UserNamesAsync(rows.Select(r => (Guid?)r.RequesterUserId), ct);
        var siteNames = await lookups.SiteNamesAsync(rows.Select(r => r.SiteId), ct);
        var vendorIds = rows.Where(r => r.VendorId != null).Select(r => r.VendorId!.Value).Distinct().ToList();
        var vendors = await db.Set<Vendor>().AsNoTracking().Where(x => vendorIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x.Name, ct);
        var now = clock.UtcNow;
        var seen = new Dictionary<(Guid, Guid), bool>();
        foreach (var r in rows)
        {
            if (!seen.ContainsKey((r.RequesterUserId, r.SiteId))) seen[(r.RequesterUserId, r.SiteId)] = await access.SeesRequisitionPricesAsync(r.RequesterUserId, r.SiteId, ct); // K250
        }

        return rows.Select(r => new RequisitionListRow(r.Id, r.Number, r.Kind, r.Source, r.State, r.RequesterUserId, NameOf(users, r.RequesterUserId), r.SiteId,
            siteNames.GetValueOrDefault(r.SiteId), r.VendorId, r.VendorId is { } vid ? vendors.GetValueOrDefault(vid) : null,
            seen[(r.RequesterUserId, r.SiteId)] ? r.TotalUsd : null, counts.GetValueOrDefault(r.Id),
            r.SplitFlag, r.CreatedAt, r.SubmittedAt, (int)Math.Floor((now - (r.SubmittedAt ?? r.CreatedAt)).TotalDays))).ToList();
    }

    public async Task<RequisitionView> GetAsync(Guid id, CancellationToken ct) => await ViewAsync(await VisibleAsync(id, ct), ct);

    // ------------------------------------------------------------------ RQ1 create, RQ2 edit, copy

    public async Task<RequisitionView> CreateAsync(RequisitionBody body, CancellationToken ct)
    {
        var kind = body.Kind ?? RequisitionStates.KindStandard;
        if (kind is not (RequisitionStates.KindStandard or RequisitionStates.KindDirect)) throw new ValidationException("kind", "The kind is standard or direct.");
        var siteId = body.SiteId;
        WorkOrder? order = null;
        if (kind == RequisitionStates.KindDirect)
        {
            // refused before anything is stored: one line for one work order (422 direct_one_line; 422 workOrderId without an order)
            if ((body.Lines?.Count ?? 0) > 1) throw new CodedException(422, PurchasingErrors.DirectOneLine, "A direct purchase has exactly one line.");
            order = await DirectOrderAsync(body.WorkOrderId, ct);
            if (siteId == Guid.Empty) siteId = order.SiteId;
            if (siteId != order.SiteId) throw new ValidationException("siteId", "A direct purchase belongs to the site of its work order.");
        }

        await access.EnsureAsync(Actions.Create, siteId, "Site", "You cannot raise requisitions at this site.", ct);
        await EnsureVendorActiveAsync(body.VendorId, ct);
        var r = new Requisition
        {
            OrgId = db.ScopeOrgId ?? throw new TenantContextRequiredException(), Id = Ids.New(), Number = await numbering.NextAsync(InventoryNumbering.Requisition, null, ct),
            Kind = kind, Source = RequisitionStates.SourceManual, State = RequisitionStates.Draft, RequesterUserId = access.ActorId, DraftedByActorKind = "human",
            SiteId = siteId, VendorId = body.VendorId, WorkOrderId = order?.Id, RequiredBy = body.RequiredBy,
            Justification = PurchasingText.Optional(body.Justification, 500, "justification", "The justification"),
        };
        db.Add(r);
        await db.SaveChangesAsync(ct);
        await ApplyLinesAsync(r, body.Lines ?? [], ct);
        await audit.WriteAsync(new AuditEntry(PurchasingEvents.RequisitionCreated, PurchasingEntityTypes.Requisition, r.Id, null,
            new { number = r.Number, kind = r.Kind, source = r.Source, siteId = r.SiteId, vendorId = r.VendorId, workOrderId = r.WorkOrderId, copiedFrom = (Guid?)null },
            null, r.SiteId), ct);
        return await ViewAsync(r, ct);
    }

    public async Task<RequisitionView> EditAsync(Guid id, RequisitionBody body, CancellationToken ct)
    {
        var r = await VisibleAsync(id, ct);
        await EnsureRequesterOrEditAsync(r, ct);
        if (r.State != RequisitionStates.Draft) throw NotInState(r, "edit");
        if (body.RowVersion is { } rv && rv != r.RowVersion) throw new ConcurrencyException(await ViewAsync(r, ct));
        if (r.Kind == RequisitionStates.KindDirect && (body.Lines?.Count ?? 0) > 1)
            throw new CodedException(422, PurchasingErrors.DirectOneLine, "A direct purchase has exactly one line.");
        await ApplyHeaderAsync(r, body, ct);
        await db.SaveChangesAsync(ct);
        await ApplyLinesAsync(r, body.Lines ?? [], ct);
        return await ViewAsync(r, ct); // RQ2: no event; row_version records the change
    }

    public async Task<RequisitionView> CopyAsync(Guid id, CancellationToken ct)
    {
        var source = await VisibleAsync(id, ct);
        await access.EnsureAsync(Actions.Create, source.SiteId, Entity, "You cannot raise requisitions at this site.", ct);
        var copy = new Requisition
        {
            OrgId = source.OrgId, Id = Ids.New(), Number = await numbering.NextAsync(InventoryNumbering.Requisition, null, ct), Kind = source.Kind,
            Source = RequisitionStates.SourceManual, State = RequisitionStates.Draft, RequesterUserId = access.ActorId, DraftedByActorKind = "human", SiteId = source.SiteId,
            VendorId = source.VendorId, WorkOrderId = source.WorkOrderId, RequiredBy = source.RequiredBy, Justification = source.Justification,
            CopiedFromRequisitionId = source.Id,
        };
        db.Add(copy);
        var no = 0;
        foreach (var l in await LiveLinesAsync(source.Id, ct))
        {
            db.Add(new RequisitionLine
            {
                OrgId = copy.OrgId, Id = Ids.New(), RequisitionId = copy.Id, LineNo = ++no, PartId = l.PartId, Description = l.Description, Quantity = l.Quantity,
                PurchaseUnitId = l.PurchaseUnitId, ConversionFactor = l.ConversionFactor, UnitText = l.UnitText, EstimatedUnitPriceUsd = l.EstimatedUnitPriceUsd,
                LineTotalUsd = l.LineTotalUsd, CategoryId = l.CategoryId, StoreroomId = l.StoreroomId, NeededBy = l.NeededBy,
            });
        }

        copy.TotalUsd = source.TotalUsd;
        await db.SaveChangesAsync(ct);
        await RecomputeTotalAsync(copy, ct);
        await audit.WriteAsync(new AuditEntry(PurchasingEvents.RequisitionCreated, PurchasingEntityTypes.Requisition, copy.Id, null,
            new { number = copy.Number, kind = copy.Kind, source = copy.Source, siteId = copy.SiteId, vendorId = copy.VendorId, workOrderId = copy.WorkOrderId, copiedFrom = source.Id },
            null, copy.SiteId), ct);
        return await ViewAsync(copy, ct);
    }

    // ------------------------------------------------------------------ RQ3 submit, RQ7 resubmit, RQ8 edit after approval

    public async Task<RequisitionView> SubmitAsync(Guid id, SubmitBody body, CancellationToken ct)
    {
        var r = await VisibleAsync(id, ct);
        await access.EnsureAsync(Actions.Create, r.SiteId, Entity, "You cannot submit requisitions at this site.", ct);
        if (r.State != RequisitionStates.Draft) throw NotInState(r, "submit");
        if (r.RequesterUserId != access.ActorId && r.DraftedByActorKind == "human" && !await access.HasForSiteAsync(Actions.Edit, r.SiteId, ct))
            throw new ForbiddenException("Only the person who raised this requisition, or a person who may edit requisitions, can submit it.");
        r.RequesterUserId = access.ActorId; // spec 5.1: the requester is the human who submits (a reorder draft is drafted by the system)
        await SubmitCoreAsync(r, body.InsuranceOverrideReason, null, ct);
        return await ViewAsync(r, ct);
    }

    public async Task<RequisitionView> ResubmitAsync(Guid id, SubmitBody body, CancellationToken ct)
    {
        var r = await VisibleAsync(id, ct);
        await EnsureRequesterOrEditAsync(r, ct);
        if (r.State != RequisitionStates.Changed) throw NotInState(r, "resubmit");
        await SubmitCoreAsync(r, body.InsuranceOverrideReason, PurchasingEventKinds.Resubmitted, ct);
        return await ViewAsync(r, ct);
    }

    /// <summary>RQ8: Approved &gt; Submitted (the approval is withdrawn; nothing of it may be on an order yet); optional new lines are applied first.</summary>
    public async Task<RequisitionView> EditAfterApprovalAsync(Guid id, RequisitionBody? body, CancellationToken ct)
    {
        var r = await VisibleAsync(id, ct);
        await EnsureRequesterOrEditAsync(r, ct);
        if (r.State != RequisitionStates.Approved) throw NotInState(r, "edit_after_approval");
        if (body?.RowVersion is { } rv && rv != r.RowVersion) throw new ConcurrencyException(await ViewAsync(r, ct));
        await EnsureNoLiveOrderAsync(r, ct);
        var before = await SnapshotAsync(r, ct);
        if (body is not null)
        {
            await ApplyHeaderAsync(r, body, ct);
            await db.SaveChangesAsync(ct);
            if (body.Lines is { } lines) await ApplyLinesAsync(r, lines, ct);
        }

        var lineSet = await LiveLinesAsync(r.Id, ct);
        ValidateForSubmit(r, lineSet);
        await RecomputeTotalAsync(r, ct);
        r.State = RequisitionStates.Submitted;
        r.ApprovedAt = null;
        r.ApprovedBy = null;
        r.SubmittedAt = clock.UtcNow;
        r.SplitAcknowledgedBy = null;
        await ApplySplitAsync(r, ct);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(PurchasingEvents.RequisitionChanged, PurchasingEntityTypes.Requisition, r.Id, before,
            new { kind = PurchasingEventKinds.EditAfterApproval, after = await SnapshotAsync(r, ct) }, null, r.SiteId), ct);
        await notices.RequisitionSubmittedAsync(r, await RoundAsync(r.Id, ct), ct);
        return await ViewAsync(r, ct);
    }

    private async Task SubmitCoreAsync(Requisition r, string? insuranceReason, string? kind, CancellationToken ct)
    {
        var lines = await LiveLinesAsync(r.Id, ct);
        ValidateForSubmit(r, lines);
        await EnsurePartsActiveAsync(lines, ct);
        if (r.Kind == RequisitionStates.KindDirect) await DirectOrderAsync(r.WorkOrderId, ct);
        var reason = await insurance.CheckAsync(r.VendorId, r.SiteId, insuranceReason, ct);
        if (reason is not null) r.InsuranceOverrideReason = reason;
        await RecomputeTotalAsync(r, ct);
        r.State = RequisitionStates.Submitted;
        r.SubmittedAt = clock.UtcNow;
        r.SplitAcknowledgedBy = null;
        await ApplySplitAsync(r, ct);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(PurchasingEvents.RequisitionSubmitted, PurchasingEntityTypes.Requisition, r.Id, null,
            new
            {
                kind, number = r.Number, total = r.TotalUsd, splitFlag = r.SplitFlag, splitSiblings = r.SplitSiblingCount, insuranceReason = r.InsuranceOverrideReason,
                lines = lines.Select(l => new { l.Id, l.LineNo, l.PartId, l.Quantity, l.EstimatedUnitPriceUsd, l.LineTotalUsd, l.CategoryId, l.StoreroomId }).ToList(),
            }, null, r.SiteId), ct);
        await notices.RequisitionSubmittedAsync(r, await RoundAsync(r.Id, ct), ct);
    }

    /// <summary>RQ3 field guards (422 per field): at least one line, quantity &gt; 0, category and estimated price on every line; a direct requisition has exactly one line.</summary>
    private static void ValidateForSubmit(Requisition r, IReadOnlyList<RequisitionLine> lines)
    {
        if (lines.Count == 0) throw new CodedException(422, PurchasingErrors.NoLines, "Add at least one line before submitting.");
        if (r.Kind == RequisitionStates.KindDirect && lines.Count != 1)
            throw new CodedException(422, PurchasingErrors.DirectOneLine, "A direct purchase has exactly one line.");
        foreach (var l in lines)
        {
            // K222: the category is optional; an uncategorised line matches only "any category" approval rows (the default rule set has none)
            if (l.EstimatedUnitPriceUsd is null) throw new ValidationException($"lines[{l.LineNo}].estimatedUnitPriceUsd", $"Enter the estimated price of line {l.LineNo}.");
        }
    }

    // ------------------------------------------------------------------ RQ12 cancel

    public async Task<RequisitionView> CancelAsync(Guid id, ReasonBody body, CancellationToken ct)
    {
        var r = await VisibleAsync(id, ct);
        if (r.RequesterUserId != access.ActorId && !await access.HasForSiteAsync(Actions.Edit, r.SiteId, ct) && !await access.HasForSiteAsync(Actions.Administer, r.SiteId, ct))
            throw new ForbiddenException("Only the requester or a person who may edit requisitions can cancel it.");
        if (r.State is not (RequisitionStates.Draft or RequisitionStates.Submitted or RequisitionStates.Approved or RequisitionStates.Changed)) throw NotInState(r, "cancel");
        var reason = PurchasingText.Reason(body.Reason, 300);
        await EnsureNoLiveOrderAsync(r, ct);
        var from = r.State;
        r.State = RequisitionStates.Cancelled;
        r.CancelledReason = reason;
        r.CancelledAt = clock.UtcNow;
        r.CancelledBy = access.ActorId;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(PurchasingEvents.RequisitionCancelled, PurchasingEntityTypes.Requisition, r.Id, new { state = from }, new { state = r.State },
            reason, r.SiteId), ct);
        return await ViewAsync(r, ct);
    }

    // ------------------------------------------------------------------ lines

    private async Task ApplyHeaderAsync(Requisition r, RequisitionBody body, CancellationToken ct)
    {
        if (body.SiteId != Guid.Empty && body.SiteId != r.SiteId) throw new ValidationException("siteId", "The site of a saved requisition cannot change; copy it as a new draft instead.");
        if (body.VendorId != r.VendorId)
        {
            await EnsureVendorActiveAsync(body.VendorId, ct);
            r.VendorId = body.VendorId;
        }

        r.RequiredBy = body.RequiredBy;
        r.Justification = PurchasingText.Optional(body.Justification, 500, "justification", "The justification");
    }

    /// <summary>
    /// Replaces the live lines with the body: a line with a known LineId is updated, a new one inserted with the next line number, a live
    /// line not named is removed (soft). Units and factors are frozen from the part's purchase conversion at entry (spec 2.5).
    /// </summary>
    private async Task ApplyLinesAsync(Requisition r, IReadOnlyList<RequisitionLineBody> lines, CancellationToken ct)
    {
        var existing = await db.Set<RequisitionLine>().Where(l => l.RequisitionId == r.Id).ToListAsync(ct);
        var nextNo = existing.Count == 0 ? 0 : existing.Max(l => l.LineNo);
        var named = lines.Where(l => l.LineId is not null).Select(l => l.LineId!.Value).ToHashSet();
        foreach (var gone in existing.Where(l => l.RemovedAt == null && !named.Contains(l.Id)))
        {
            gone.RemovedAt = clock.UtcNow;
            gone.RemovedBy = access.ActorId;
        }

        await db.SaveChangesAsync(ct); // free the line numbers and the reorder slots before writing the new rows
        for (var i = 0; i < lines.Count; i++)
        {
            var body = lines[i];
            RequisitionLine line;
            if (body.LineId is { } lid)
            {
                line = existing.SingleOrDefault(l => l.Id == lid && l.RemovedAt == null) ?? throw new ValidationException($"lines[{i}].lineId", "This line is not on the requisition.");
            }
            else
            {
                line = new RequisitionLine { OrgId = r.OrgId, Id = Ids.New(), RequisitionId = r.Id, LineNo = ++nextNo };
                db.Add(line);
            }

            await FillLineAsync(r, line, body, i, ct);
        }

        await db.SaveChangesAsync(ct);
        await RecomputeTotalAsync(r, ct);
    }

    private async Task FillLineAsync(Requisition r, RequisitionLine line, RequisitionLineBody body, int i, CancellationToken ct)
    {
        var f = $"lines[{i}]";
        if (body.Quantity <= 0 || decimal.Round(body.Quantity, 4) != body.Quantity) throw new ValidationException($"{f}.quantity", "Enter a quantity greater than zero (at most 4 decimals).");
        if (body.EstimatedUnitPriceUsd is { } p && !VendorService.PriceFits(p)) throw new ValidationException($"{f}.estimatedUnitPriceUsd", "Enter a price of 0 or more with at most 4 decimals.");
        Part? part = null;
        if (body.PartId is { } pid)
        {
            part = await db.Set<Part>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == pid, ct) ?? throw new ValidationException($"{f}.partId", "Choose a part from the catalogue.");
            if (part.Status != Run5InventoryValues.PartActive) throw new CodedException(409, PurchasingErrors.PartRetired, $"Part {part.PartNumber} is retired.");
        }
        else if (r.Kind == RequisitionStates.KindStandard)
        {
            throw new ValidationException($"{f}.partId", "A standard requisition orders catalogue parts; choose a part.");
        }

        if (r.Kind == RequisitionStates.KindStandard)
        {
            var room = body.StoreroomId is { } sid ? await db.Set<StockLocation>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == sid && x.Kind == Run5InventoryValues.LocationStoreroom, ct) : null;
            if (room is null || room.SiteId != r.SiteId) throw new ValidationException($"{f}.storeroomId", "Choose the storeroom of this site the part goes to.");
            if (room.Status != Run5InventoryValues.LocationActive) throw new ValidationException($"{f}.storeroomId", $"Storeroom {room.Code} is closed.");
            line.StoreroomId = room.Id;
            line.UnitText = null;
        }
        else
        {
            line.StoreroomId = null;
            line.UnitText = PurchasingText.Optional(body.UnitText, 20, $"{f}.unitText", "The unit");
        }

        line.PartId = part?.Id;
        line.Description = PurchasingText.Required(body.Description ?? part?.Description, 1, 200, $"{f}.description", "The description");
        line.Quantity = body.Quantity;
        line.PurchaseUnitId = part is null || body.PurchaseUnitId == part.BaseUnitId ? null : body.PurchaseUnitId;
        line.ConversionFactor = part is null ? 1m : await VendorService.PurchaseFactorAsync(db, part.Id, part.BaseUnitId, body.PurchaseUnitId, ct);
        line.EstimatedUnitPriceUsd = body.EstimatedUnitPriceUsd;
        line.LineTotalUsd = body.EstimatedUnitPriceUsd is { } price ? PurchasingMath.Cents(body.Quantity * price) : null;
        line.CategoryId = body.CategoryId;
        line.NeededBy = body.NeededBy;
    }

    internal async Task RecomputeTotalAsync(Requisition r, CancellationToken ct)
    {
        var total = await db.Set<RequisitionLine>().Where(l => l.RequisitionId == r.Id && l.RemovedAt == null).SumAsync(l => (decimal?)l.LineTotalUsd, ct) ?? 0m;
        if (total == r.TotalUsd) return;
        r.TotalUsd = total;
        await db.SaveChangesAsync(ct);
    }

    // ------------------------------------------------------------------ guards and helpers

    internal async Task<Requisition> VisibleAsync(Guid id, CancellationToken ct)
    {
        var r = await db.Set<Requisition>().SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException(Entity);
        await access.EnsureVisibleAsync(r.SiteId, Entity, ct);
        return r;
    }

    private async Task EnsureRequesterOrEditAsync(Requisition r, CancellationToken ct)
    {
        if (r.RequesterUserId == access.ActorId && await access.HasForSiteAsync(Actions.Create, r.SiteId, ct)) return;
        if (!await access.HasForSiteAsync(Actions.Edit, r.SiteId, ct))
            throw new ForbiddenException("Only the person who raised this requisition, or a person who may edit requisitions, can change it.");
    }

    private async Task EnsureVendorActiveAsync(Guid? vendorId, CancellationToken ct)
    {
        if (vendorId is not { } vid) return;
        var v = await db.Set<Vendor>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == vid, ct) ?? throw new ValidationException("vendorId", "Choose a vendor from the list.");
        if (v.Status != VendorStates.Active) throw new CodedException(409, PurchasingErrors.VendorInactive, $"Vendor {v.Name} is inactive; choose an active vendor.");
    }

    private async Task EnsurePartsActiveAsync(IReadOnlyList<RequisitionLine> lines, CancellationToken ct)
    {
        var ids = lines.Where(l => l.PartId != null).Select(l => l.PartId!.Value).Distinct().ToList();
        var retired = await db.Set<Part>().AsNoTracking().Where(p => ids.Contains(p.Id) && p.Status != Run5InventoryValues.PartActive).Select(p => p.PartNumber).FirstOrDefaultAsync(ct);
        if (retired is not null) throw new CodedException(409, PurchasingErrors.PartRetired, $"Part {retired} is retired; remove the line or choose another part.");
    }

    /// <summary>A direct purchase names one work order that is open and that the caller may edit or execute (spec RQ1, A5).</summary>
    private async Task<WorkOrder> DirectOrderAsync(Guid? workOrderId, CancellationToken ct)
    {
        if (workOrderId is not { } wid) throw new ValidationException("workOrderId", "A direct purchase is for one work order; choose the work order.");
        var w = await db.Set<WorkOrder>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == wid, ct) ?? throw new ValidationException("workOrderId", "Choose a work order you can see.");
        var a = await access.AccessAsync(ct);
        if (a is not null && !a.HasForSite(Areas.WorkOrders, Actions.Edit, w.SiteId) && !a.HasForSite(Areas.WorkOrders, Actions.Execute, w.SiteId))
            throw new ValidationException("workOrderId", "Choose a work order you can see.");
        if (WorkOrderStatuses.IsSealed(w.Status))
            throw new CodedException(409, PurchasingErrors.WorkOrderClosed, $"Work order {w.Number} is {w.Status.Replace('_', ' ')}; record a late cost as a dated addendum instead.");
        return w;
    }

    /// <summary>409 requisition_has_live_order when a line is on a purchase order that is not cancelled.</summary>
    private async Task EnsureNoLiveOrderAsync(Requisition r, CancellationToken ct)
    {
        var live = await (from o in db.Set<PurchaseOrder>().AsNoTracking()
                          where o.RequisitionId == r.Id && o.State != PurchaseOrderStates.Cancelled
                          select o.Number).ToListAsync(ct);
        if (live.Count > 0)
            throw new CodedException(409, PurchasingErrors.HasLiveOrder, $"This requisition is on purchase order {string.Join(", ", live)}; cancel the order first.",
                new Dictionary<string, object?> { ["orders"] = live });
    }

    internal async Task<List<RequisitionLine>> LiveLinesAsync(Guid requisitionId, CancellationToken ct) =>
        await db.Set<RequisitionLine>().Where(l => l.RequisitionId == requisitionId && l.RemovedAt == null).OrderBy(l => l.LineNo).ToListAsync(ct);

    /// <summary>The current decision round: one more than the decisions recorded so far (each decision closes its round).</summary>
    internal async Task<int> RoundAsync(Guid requisitionId, CancellationToken ct) =>
        await db.Set<RequisitionDecision>().CountAsync(d => d.RequisitionId == requisitionId, ct) + 1;

    private async Task<object> SnapshotAsync(Requisition r, CancellationToken ct)
    {
        var lines = await LiveLinesAsync(r.Id, ct);
        return new { state = r.State, total = r.TotalUsd, vendorId = r.VendorId, lines = lines.Select(l => new { l.Id, l.LineNo, l.PartId, l.Quantity, l.EstimatedUnitPriceUsd }).ToList() };
    }

    private static CodedException NotInState(Requisition r, string transition) =>
        new(409, PurchasingErrors.RequisitionNotInState, $"Requisition {r.Number} is {r.State}; it cannot {transition.Replace('_', ' ')} now.",
            new Dictionary<string, object?> { ["state"] = r.State });

    private static string? NameOf(Dictionary<Guid, string> names, Guid id) => id == SystemActor.Id ? SystemActor.Name : names.GetValueOrDefault(id);
}
