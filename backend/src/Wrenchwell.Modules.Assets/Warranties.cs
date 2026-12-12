using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Assets.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Notifications.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Assets;

/// <summary>
/// Warranty records on an asset (AST-21): several per asset, each with provider, dates, terms, linked documents and an
/// alert lead time in days. The lead time on Add warranty is pre-filled from rule data (assets.warranty_defaults /
/// warranty.default_alert_lead_days, an organization may approve its own version) and is stored on the warranty.
/// Status is computed from the dates; expiry never deletes a warranty (S4). No delete route exists.
/// </summary>
public sealed class WarrantyService(AppDbContext db, IAuditWriter audit, AssetRecordGuard guard, RuleLookup rules, IClock clock)
{
    public const string RecordType = "warranty";
    public const string RuleSet = "assets.warranty_defaults";
    public const string LeadDaysKey = "warranty.default_alert_lead_days";

    public async Task<AssetWarrantiesView> ListAsync(Guid assetId, CancellationToken ct = default)
    {
        var (asset, loc) = await guard.ViewAsync(assetId, Areas.Assets, ct);
        var today = await BusinessDate.DateOfAsync(db, clock.UtcNow, ct);
        var warranties = await db.Set<Warranty>().Where(w => w.AssetId == assetId).OrderBy(w => w.EndDate).ThenBy(w => w.Provider).ToListAsync(ct);
        var rows = await RowsAsync(warranties, today, ct);
        var lead = await rules.GetAsync(RuleSet, LeadDaysKey, today, ct);
        var choices = await db.Set<Document>().Where(d => d.AssetId == assetId).OrderBy(d => d.Title)
            .Select(d => new WarrantyDocumentRef(d.Id, d.Title)).ToListAsync(ct);
        var why = await guard.WhyNotAsync(asset, loc, Areas.Assets, Actions.Edit, ct);
        return new AssetWarrantiesView(assetId, today, rows, (int)(lead.Number ?? 0m), lead.Citation ?? string.Empty, choices, why is null, why);
    }

    /// <summary>AST-21 S1/S3: provider, start, end (not before start), terms, lead time and linked documents of this asset.</summary>
    public async Task<WarrantyRow> AddAsync(Guid assetId, NewWarranty req, CancellationToken ct = default)
    {
        var orgId = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var (asset, loc) = await guard.ViewAsync(assetId, Areas.Assets, ct);
        await guard.EnsureChangeAsync(asset, loc, Areas.Assets, Actions.Edit, ct);
        var errors = new Dictionary<string, string[]>();
        var provider = AssetRecordGuard.Clean(req.Provider);
        if (provider is null) errors["provider"] = ["Provider is required."];
        else if (provider.Length > 200) errors["provider"] = ["Keep the provider to 200 characters."];
        if (req.StartDate is null) errors["startDate"] = ["Start date is required."];
        if (req.EndDate is null) errors["endDate"] = ["End date is required."];
        else if (req.StartDate is { } s && req.EndDate < s) errors["endDate"] = ["The end date cannot be before the start date."];
        var terms = AssetRecordGuard.Clean(req.Terms);
        if (terms is { Length: > 4000 }) errors["terms"] = ["Keep the terms to 4000 characters."];
        if (req.AlertLeadDays is not { } lead) errors["alertLeadDays"] = ["Enter the alert lead time in days."];
        else if (lead < 0) errors["alertLeadDays"] = ["The lead time cannot be negative."];
        else if (req.EndDate is { } end && lead >= end.DayNumber) errors["alertLeadDays"] = ["The lead time is too long."];
        var docIds = (req.DocumentIds ?? []).Distinct().ToList();
        if (docIds.Count > 0)
        {
            var mine = await db.Set<Document>().Where(d => docIds.Contains(d.Id) && d.AssetId == assetId).Select(d => d.Id).ToListAsync(ct);
            if (mine.Count != docIds.Count) errors["documentIds"] = ["Choose documents of this asset."];
        }

        if (errors.Count > 0) throw new ValidationException(errors);
        var w = new Warranty
        {
            OrgId = orgId, Id = Ids.New(), AssetId = assetId, Provider = provider!, StartDate = req.StartDate!.Value, EndDate = req.EndDate!.Value, Terms = terms,
            AlertLeadDays = req.AlertLeadDays!.Value,
        };
        db.Add(w);
        await db.SaveChangesAsync(ct);
        foreach (var d in docIds) db.Add(new WarrantyDocument { OrgId = orgId, Id = Ids.New(), WarrantyId = w.Id, DocumentId = d });
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("warranty.added", RecordType, w.Id, null, new
        {
            asset_id = assetId, provider, start_date = w.StartDate, end_date = w.EndDate, terms, alert_lead_days = w.AlertLeadDays, document_ids = docIds,
        }, SiteId: loc.SiteId), ct);
        var today = await BusinessDate.DateOfAsync(db, clock.UtcNow, ct);
        return (await RowsAsync([w], today, ct))[0];
    }

    /// <summary>Status from the dates (LDM D9): expired after the end date, expiring from the alert day, not started before the start date.</summary>
    public static string StatusOf(DateOnly today, DateOnly start, DateOnly end, int leadDays) =>
        today > end ? WarrantyStatuses.Expired
        : today >= AlertFrom(end, leadDays) ? WarrantyStatuses.Expiring
        : today < start ? WarrantyStatuses.NotStarted
        : WarrantyStatuses.Active;

    /// <summary>The first day the expiry alert is due: the end date minus the lead time.</summary>
    public static DateOnly AlertFrom(DateOnly end, int leadDays) => end.AddDays(-leadDays);

    private async Task<List<WarrantyRow>> RowsAsync(IReadOnlyList<Warranty> list, DateOnly today, CancellationToken ct)
    {
        var ids = list.Select(w => w.Id).ToList();
        var links = await (from l in db.Set<WarrantyDocument>()
                           join d in db.Set<Document>() on l.DocumentId equals d.Id
                           where ids.Contains(l.WarrantyId) && l.UnlinkedAt == null
                           orderby d.Title
                           select new { l.WarrantyId, d.Id, d.Title }).ToListAsync(ct);
        var names = await AssetRecordGuard.NamesAsync(db, list.Select(w => w.CreatedBy), ct);
        return list.Select(w => new WarrantyRow(w.Id, w.Provider, w.StartDate, w.EndDate, w.Terms, w.AlertLeadDays, AlertFrom(w.EndDate, w.AlertLeadDays),
            StatusOf(today, w.StartDate, w.EndDate, w.AlertLeadDays), links.Where(l => l.WarrantyId == w.Id).Select(l => new WarrantyDocumentRef(l.Id, l.Title)).ToList(),
            w.CreatedAt, names.GetValueOrDefault(w.CreatedBy, "Unknown"))).ToList();
    }
}

/// <summary>
/// The warranty expiry alert (fn-ast-warranty-alert, AST-21 S2): run by the Worker once per business day per
/// organization. A warranty whose alert day (end date minus its lead time) has been reached and whose end date has not
/// passed raises one warranty_expiring notification to the organization's administrators (PLT-27 delivers it). The
/// dedupe key names the warranty, its end date and lead time, so the alert is sent once per warranty and threshold:
/// later runs, and a re-run the same day, find it and send nothing; changing the end date or lead time is a new threshold.
/// Warranties of retired and disposed assets are not alerted.
/// Each alert raised writes one audit event.
/// </summary>
public sealed class WarrantyAlerts(AppDbContext db, INotifier notifier, IAuditWriter audit, IClock clock)
{
    public static string DedupeKey(Guid warrantyId, DateOnly end, int leadDays) =>
        $"warranty:{warrantyId:N}:{end.ToString("yyyyMMdd", CultureInfo.InvariantCulture)}:{leadDays.ToString(CultureInfo.InvariantCulture)}";

    /// <summary>Returns the number of warranties alerted in this run.</summary>
    public async Task<int> RunAsync(CancellationToken ct = default)
    {
        var today = await BusinessDate.DateOfAsync(db, clock.UtcNow, ct);
        var due = await (from w in db.Set<Warranty>()
                         join a in db.Set<Asset>() on w.AssetId equals a.Id
                         where w.EndDate >= today && a.Status != AssetStatuses.Disposed && a.Status != AssetStatuses.Retired
                         select new { w.Id, w.Provider, w.EndDate, w.AlertLeadDays, a.Tag, a.Name, AssetId = a.Id }).ToListAsync(ct);
        var typeId = await db.Set<NotificationType>().Where(t => t.Code == NotificationTypes.WarrantyExpiring).Select(t => t.Id).SingleAsync(ct);
        var alerted = 0;
        foreach (var w in due.Where(w => today >= WarrantyService.AlertFrom(w.EndDate, w.AlertLeadDays)))
        {
            var key = DedupeKey(w.Id, w.EndDate, w.AlertLeadDays);
            if (await db.Set<Notification>().AnyAsync(n => n.NotificationTypeId == typeId && n.DedupeKey != null && n.DedupeKey.StartsWith(key + ":"), ct)) continue;
            var result = await notifier.NotifyAdministratorsAsync(NotificationTypes.WarrantyExpiring, new Dictionary<string, string>
            {
                ["asset"] = $"{w.Tag} {w.Name}", ["date"] = w.EndDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), ["provider"] = w.Provider,
            }, WarrantyService.RecordType, w.Id, key, ct);
            if (result.Recipients.Count == 0) continue; // nobody to tell yet: the next run tries again
            await audit.WriteAsync(new AuditEntry("warranty.expiry_alerted", WarrantyService.RecordType, w.Id, null, new
            {
                asset_id = w.AssetId, end_date = w.EndDate, alert_lead_days = w.AlertLeadDays, recipients = result.Recipients.Count,
            }), ct);
            alerted++;
        }

        return alerted;
    }
}
