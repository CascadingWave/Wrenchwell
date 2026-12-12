using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Notifications.Contracts;
using Wrenchwell.Modules.Purchasing.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Purchasing;

/// <summary>
/// The purchasing notices (r3_design.md section 3; PLT-27): users only, in-app and email enqueued through INotifier in the caller's
/// transaction, each with a dedupe key. Data carries numbers, site names, totals and links only: never a vendor contact address, phone
/// number, tax id or free text. Recipients are active users holding the verb (and view) at the site; the actor is never notified of
/// their own action.
/// </summary>
public sealed class PurchasingNotices(AppDbContext db, INotifier notifier, IAccessEvaluator access, PurchasingAccess me, PurchasingLookups lookups)
{
    private readonly Dictionary<Guid, EffectiveAccess> _access = [];
    private List<Guid>? _active;

    /// <summary>purchasing.requisition_submitted to the approvers at the site (not the requester), once per requisition and round.</summary>
    public async Task RequisitionSubmittedAsync(Requisition r, int round, CancellationToken ct)
    {
        var to = (await HoldersAsync(Areas.Purchasing, Actions.Approve, r.SiteId, ct)).Where(u => u != r.RequesterUserId).ToList();
        if (to.Count == 0) return;
        await notifier.NotifyAsync(new NotifyRequest(PurchasingNotificationTypes.RequisitionSubmitted, to, await DataAsync(r, ct), PurchasingEntityTypes.Requisition, r.Id,
            $"{PurchasingNotificationTypes.RequisitionSubmitted}:{r.Id:N}:{round.ToString(CultureInfo.InvariantCulture)}"), ct);
    }

    /// <summary>purchasing.requisition_decided to the requester (approved, rejected or changed).</summary>
    public async Task RequisitionDecidedAsync(Requisition r, string decision, CancellationToken ct)
    {
        if (r.RequesterUserId == SystemActor.Id || r.RequesterUserId == me.ActorId) return;
        var data = await DataAsync(r, ct);
        data["decision"] = decision switch { RequisitionDecisions.Approve => "approved", RequisitionDecisions.Reject => "rejected", _ => "changed by the approver" };
        var round = await db.Set<RequisitionDecision>().CountAsync(d => d.RequisitionId == r.Id, ct);
        await notifier.NotifyAsync(new NotifyRequest(PurchasingNotificationTypes.RequisitionDecided, [r.RequesterUserId], data, PurchasingEntityTypes.Requisition, r.Id,
            $"{PurchasingNotificationTypes.RequisitionDecided}:{r.Id:N}:{round.ToString(CultureInfo.InvariantCulture)}"), ct);
    }

    /// <summary>purchasing.receipt_held to the approvers at the site, never the receiver.</summary>
    public async Task ReceiptHeldAsync(PoReceipt receipt, string? orderNumber, int heldLines, CancellationToken ct)
    {
        var to = (await HoldersAsync(Areas.Purchasing, Actions.Approve, receipt.SiteId, ct)).Where(u => u != receipt.ReceivedBy).ToList();
        if (to.Count == 0) return;
        var site = (await lookups.SiteNamesAsync([receipt.SiteId], ct)).GetValueOrDefault(receipt.SiteId) ?? string.Empty;
        var data = new Dictionary<string, string>
        {
            ["receipt"] = receipt.Number, ["order"] = orderNumber ?? string.Empty, ["site"] = site, ["count"] = heldLines.ToString(CultureInfo.InvariantCulture),
            ["link"] = "/purchasing/receiving?held=true",
        };
        await notifier.NotifyAsync(new NotifyRequest(PurchasingNotificationTypes.ReceiptHeld, to, data, PurchasingEntityTypes.Receipt, receipt.Id,
            $"{PurchasingNotificationTypes.ReceiptHeld}:{receipt.Id:N}"), ct);
    }

    /// <summary>Active users holding area.action AND area.view at the site.</summary>
    public async Task<IReadOnlyList<Guid>> HoldersAsync(string area, string action, Guid siteId, CancellationToken ct)
    {
        var result = new List<Guid>();
        foreach (var u in await ActiveUsersAsync(ct))
        {
            var a = await AccessOfAsync(u, ct);
            if (a.HasForSite(area, action, siteId) && a.HasForSite(area, Actions.View, siteId)) result.Add(u);
        }

        return result;
    }

    /// <summary>Active users holding purchasing.action on every site (the recipients of organization-wide vendor notices).</summary>
    public async Task<IReadOnlyList<Guid>> AllSiteHoldersAsync(IReadOnlyList<string> actions, CancellationToken ct)
    {
        var result = new List<Guid>();
        foreach (var u in await ActiveUsersAsync(ct))
        {
            var a = await AccessOfAsync(u, ct);
            // ruling RS (item A): an organization-wide notice goes to OWN all-sites holders only, never through a delegation
            if (actions.Any(x => a.OwnSitesFor($"{Areas.Purchasing}.{x}") is { AllSites: true })) result.Add(u);
        }

        return result;
    }

    private async Task<Dictionary<string, string>> DataAsync(Requisition r, CancellationToken ct) => new()
    {
        ["number"] = r.Number, ["site"] = (await lookups.SiteNamesAsync([r.SiteId], ct)).GetValueOrDefault(r.SiteId) ?? string.Empty,
        ["total"] = r.TotalUsd.ToString("0.00", CultureInfo.InvariantCulture), ["link"] = $"/purchasing/requisitions/{r.Id}",
    };

    private async Task<List<Guid>> ActiveUsersAsync(CancellationToken ct) =>
        _active ??= await db.Set<AppUser>().AsNoTracking().Where(u => u.Status == "active" && u.Id != SystemActor.Id).OrderBy(u => u.Id).Select(u => u.Id).ToListAsync(ct);

    private async Task<EffectiveAccess> AccessOfAsync(Guid user, CancellationToken ct)
    {
        if (!_access.TryGetValue(user, out var a)) _access[user] = a = await access.ForUserAsync(user, null, ct);
        return a;
    }
}
