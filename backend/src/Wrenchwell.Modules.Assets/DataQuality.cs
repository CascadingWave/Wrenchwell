using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Assets.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Assets;

/// <summary>Data-quality item kinds (app.data_quality_item.kind; naming_convention and date_order added by M018).</summary>
public static class DataQualityKinds
{
    public const string DuplicateSerial = "duplicate_serial";
    public const string SimilarName = "similar_name";
    public const string CatchAll = "catch_all_asset";
    public const string TagReuse = "tag_reuse";
    public const string MissingField = "missing_field";
    public const string ImportWarning = "import_warning";
    public const string MeterDecrease = "meter_decrease";
    public const string NamingConvention = "naming_convention";
    public const string DateOrder = "date_order";

    /// <summary>Run 6 R2 (RPT-18 spec-accuracy): the tenth CHECK kind (M051), written by the meter reading service (Run 4 R5, K85b).</summary>
    public const string MeterOutlier = "meter_outlier";

    /// <summary>Every kind of data_quality_item_kind_check (structural test: equal to the CHECK list).</summary>
    public static readonly string[] All = [DuplicateSerial, SimilarName, CatchAll, TagReuse, MissingField, ImportWarning, MeterDecrease, NamingConvention, DateOrder, MeterOutlier];

    public static string ForWarning(string warningCode) => warningCode switch
    {
        AssetWarningCodes.DuplicateSerial => DuplicateSerial,
        AssetWarningCodes.SimilarName => SimilarName,
        AssetWarningCodes.NamingConvention => NamingConvention,
        AssetWarningCodes.PurchaseAfterInstall => DateOrder,
        AssetWarningCodes.TagReuse => TagReuse,
        _ => string.Empty,
    };
}

/// <summary>Writes data-quality items (AST-06, AST-07, AST-18): one live item per kind and subject (uq_data_quality_item_live).</summary>
public sealed class DataQualityRecorder(AppDbContext db, IClock clock)
{
    public async Task RecordAsync(string kind, string subjectType, Guid subjectId, string detectedByKind, object detail, CancellationToken ct)
    {
        if (await db.Set<DataQualityItem>().AnyAsync(d => d.Kind == kind && d.SubjectType == subjectType && d.SubjectId == subjectId && d.Status != "resolved", ct)) return;
        db.Add(new DataQualityItem
        {
            OrgId = db.ScopeOrgId ?? throw new TenantContextRequiredException(), Id = Ids.New(), Kind = kind, SubjectType = subjectType, SubjectId = subjectId,
            DetectedAt = clock.UtcNow, DetectedByKind = detectedByKind, Detail = JsonSerializer.Serialize(detail), Status = "open",
        });
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Resolves the open items of a kind for a subject (for example missing fields once the record is completed).</summary>
    public async Task ResolveAsync(string kind, string subjectType, Guid subjectId, string reason, CancellationToken ct)
    {
        var items = await db.Set<DataQualityItem>().Where(d => d.Kind == kind && d.SubjectType == subjectType && d.SubjectId == subjectId && d.Status != "resolved").ToListAsync(ct);
        foreach (var i in items)
        {
            i.Status = "resolved";
            i.StatusReason = reason;
            i.ResolvedAt = clock.UtcNow;
        }

        if (items.Count > 0) await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Run 13b R1 (HR3, HCF-11-AC2, AC3): a flag the asset's class expects (pack_config expected_flags) was set or cleared by a person. The one
    /// live missing_field item of the asset (uq_data_quality_item_live) carries the missing flags in detail.missing_flags: a set removes the
    /// flag (the item resolves when no flag is missing and the asset needs no completion); a clear adds it (the item is created when none is
    /// live). Never refuses anything (D4).
    /// </summary>
    public async Task ExpectedFlagChangedAsync(Guid assetId, string flagCode, bool set, CancellationToken ct)
    {
        var row = await (from a in db.Set<Asset>() join c in db.Set<AssetClass>() on a.AssetClassId equals c.Id where a.Id == assetId select new { a.NeedsCompletion, c.PackConfig })
            .SingleOrDefaultAsync(ct);
        if (row is null || !ClassPackConfigRules.ExpectedFlags(row.PackConfig).Contains(flagCode, StringComparer.Ordinal)) return;
        var item = await db.Set<DataQualityItem>().FirstOrDefaultAsync(d => d.Kind == DataQualityKinds.MissingField && d.SubjectType == "asset" && d.SubjectId == assetId && d.Status != "resolved", ct);
        if (item is null)
        {
            if (set) return;
            await RecordAsync(DataQualityKinds.MissingField, "asset", assetId, "rule", new { source = "Expected flag cleared", missing_flags = new[] { flagCode } }, ct);
            return;
        }

        var detail = (System.Text.Json.Nodes.JsonNode.Parse(item.Detail ?? "{}") as System.Text.Json.Nodes.JsonObject) ?? [];
        var flags = (detail["missing_flags"] as System.Text.Json.Nodes.JsonArray ?? []).Select(x => (string?)x).OfType<string>().ToList();
        if (set) flags.RemoveAll(f => f == flagCode);
        else if (!flags.Contains(flagCode)) flags.Add(flagCode);
        if (set && flags.Count == 0 && !row.NeedsCompletion && detail["missing_flags"] is not null)
        {
            await ResolveAsync(DataQualityKinds.MissingField, "asset", assetId, "Expected flag set", ct);
            return;
        }

        detail["missing_flags"] = new System.Text.Json.Nodes.JsonArray([.. flags.Select(f => (System.Text.Json.Nodes.JsonNode)f)]);
        item.Detail = detail.ToJsonString();
        await db.SaveChangesAsync(ct);
    }
}

/// <summary>The data-quality list (scr-ast-dq-list): organization- and site-scoped; acknowledge needs a reason; mark resolved.</summary>
public sealed class DataQualityService(AppDbContext db, IAuditWriter audit, AssetAccess access, IAssetStructureReader structure, IClock clock)
{
    /// <summary>Server sort (UX1 contract E): kind, status and detection time; default newest first.</summary>
    private static readonly SortMap<DataQualityItem> ListSorts = SortMap<DataQualityItem>.By(d => d.Id)
        .Key("kind", d => d.Kind).Key("status", d => d.Status).Key("detectedAt", d => d.DetectedAt);

    public async Task<DataQualityPage> ListAsync(DataQualityQuery q, CancellationToken ct = default)
    {
        var page = Math.Max(1, q.Page);
        var size = Math.Clamp(q.PageSize, 1, 200);
        var visible = await VisibleAsync(ct);
        var any = await visible.AnyAsync(ct);
        var query = visible;
        if (!string.IsNullOrWhiteSpace(q.Kind)) query = query.Where(d => d.Kind == q.Kind);
        if (q.Status is "open" or "acknowledged" or "resolved") query = query.Where(d => d.Status == q.Status);
        var total = await query.CountAsync(ct);
        var ordered = ListSorts.Apply(query, q.Sort) ?? query.OrderByDescending(d => d.DetectedAt).ThenBy(d => d.Id);
        var rows = await ordered.Skip((page - 1) * size).Take(size).ToListAsync(ct);
        var subjectIds = rows.Where(r => r.SubjectType == "asset").Select(r => r.SubjectId).ToList();
        var labels = await db.Set<Asset>().Where(a => subjectIds.Contains(a.Id)).ToDictionaryAsync(a => a.Id, a => $"{a.ShortCode} {a.Name}", ct);
        var creators = rows.Select(r => r.CreatedBy).Distinct().ToList();
        var names = await db.Set<AppUser>().Where(u => creators.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        var canEdit = await access.HasAsync(Areas.DataQuality, Actions.Edit, ct);
        return new DataQualityPage(rows.Select(r => new DataQualityListItem(r.Id, r.Kind, r.SubjectType, r.SubjectId, labels.GetValueOrDefault(r.SubjectId, r.SubjectType),
            r.DetectedAt, DetectedBy(r, names), r.Status, r.StatusReason, r.RowVersion)).ToList(), total, page, size, any, canEdit);
    }

    public Task<DataQualityListItem> AcknowledgeAsync(Guid id, DataQualityAction req, CancellationToken ct = default) => SetAsync(id, "acknowledged", req, ct);

    public Task<DataQualityListItem> ResolveAsync(Guid id, DataQualityAction req, CancellationToken ct = default) => SetAsync(id, "resolved", req, ct);

    private async Task<DataQualityListItem> SetAsync(Guid id, string status, DataQualityAction req, CancellationToken ct)
    {
        var item = await (await VisibleAsync(ct)).SingleOrDefaultAsync(d => d.Id == id, ct) ?? throw new NotFoundException("Data-quality item");
        if (req.RowVersion != item.RowVersion) throw new ConcurrencyException();
        var reason = string.IsNullOrWhiteSpace(req.Reason) ? null : req.Reason.Trim();
        if (status == "acknowledged" && reason is null) throw new ValidationException("reason", "Give a reason for acknowledging.");
        if (reason is { Length: > 500 }) throw new ValidationException("reason", "Keep the reason to 500 characters.");
        if (item.Status == "resolved") throw new ConflictException("This item is already resolved.");
        if (item.Status == status) throw new ConflictException("This item is already acknowledged.");
        var old = item.Status;
        item.Status = status;
        item.StatusReason = reason ?? item.StatusReason;
        if (status == "resolved") item.ResolvedAt = clock.UtcNow;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry($"data_quality.{status}", "data_quality_item", id, new { status = old }, new { status }, reason), ct);
        var name = await db.Set<AppUser>().Where(u => u.Id == item.CreatedBy).Select(u => u.FullName).SingleOrDefaultAsync(ct);
        var label = item.SubjectType == "asset"
            ? await db.Set<Asset>().Where(a => a.Id == item.SubjectId).Select(a => a.ShortCode + " " + a.Name).SingleOrDefaultAsync(ct)
            : null;
        return new DataQualityListItem(item.Id, item.Kind, item.SubjectType, item.SubjectId, label ?? item.SubjectType, item.DetectedAt,
            DetectedBy(item, new Dictionary<Guid, string> { [item.CreatedBy] = name ?? "Unknown" }), item.Status, item.StatusReason, item.RowVersion);
    }

    /// <summary>Items whose subject asset is inside the viewer's site scope (assets.view); non-asset subjects need the whole organization.</summary>
    private async Task<IQueryable<DataQualityItem>> VisibleAsync(CancellationToken ct)
    {
        var sites = await access.SitesAsync(Areas.Assets, Actions.View, ct);
        if (sites is null) return db.Set<DataQualityItem>();
        var locations = structure.LocationsUnderSites(sites);
        var assets = db.Set<Asset>().Where(a => locations.Contains(a.LocationId)).Select(a => a.Id);
        return db.Set<DataQualityItem>().Where(d => d.SubjectType == "asset" && assets.Contains(d.SubjectId));
    }

    private static string DetectedBy(DataQualityItem d, IReadOnlyDictionary<Guid, string> names)
    {
        var who = names.GetValueOrDefault(d.CreatedBy, "Unknown");
        var source = d.Detail is null ? null : JsonDocument.Parse(d.Detail).RootElement.TryGetProperty("source", out var s) ? s.GetString() : null;
        return d.DetectedByKind == "rule" ? $"{source ?? "Rule"} ({who})" : who;
    }
}
