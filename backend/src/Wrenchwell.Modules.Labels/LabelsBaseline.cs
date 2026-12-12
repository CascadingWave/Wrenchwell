using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Assets.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Labels.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Labels;

/// <summary>
/// ITenantBaselineStep (ref-ast-label-formats): every organization starts with two common sheet stocks and two
/// label-printer sizes. Geometry is the stock's published layout (not a regulatory value). Idempotent by name; an
/// organization may deactivate a format but never loses one.
/// </summary>
public sealed class LabelsBaseline(AppDbContext db, IAuditWriter audit) : ITenantBaselineStep
{
    private static readonly string[] AllFields = ["code", "tag", "name", "location", "licensee_name"];

    internal sealed record Default(string Name, string Kind, decimal W, decimal H, short? Cols, short? Rows, decimal? Top, decimal? Left, decimal? GapX, decimal? GapY,
        string Code, string Ecc, string[] Fields);

    internal static readonly Default[] Defaults =
    [
        new("Sheet A4 2 x 7 (99.1 x 38.1 mm)", LabelKinds.Sheet, 210m, 297m, 2, 7, 15.15m, 4.65m, 2.5m, 0m, LabelKinds.Qr, "Q", AllFields),
        new("Sheet Letter 2 x 5 (4 x 2 in)", LabelKinds.Sheet, 215.9m, 279.4m, 2, 5, 12.7m, 3.96m, 4.76m, 0m, LabelKinds.Qr, "Q", AllFields),
        new("Label printer 50 x 25 mm (QR)", LabelKinds.LabelPrinter, 50m, 25m, null, null, null, null, null, null, LabelKinds.Qr, "M", ["code", "tag", "name", "licensee_name"]),
        new("Label printer 50 x 25 mm (Code 128)", LabelKinds.LabelPrinter, 50m, 25m, null, null, null, null, null, null, LabelKinds.Code128, "M", ["code", "tag", "name"]),
    ];

    public async Task EnsureAsync(CancellationToken ct = default)
    {
        var orgId = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var existing = (await db.Set<LabelFormat>().Select(f => f.Name).ToListAsync(ct)).Select(n => n.ToLowerInvariant()).ToHashSet();
        foreach (var d in Defaults.Where(d => !existing.Contains(d.Name.ToLowerInvariant())))
        {
            var f = new LabelFormat
            {
                OrgId = orgId, Id = Ids.New(), Name = d.Name, Kind = d.Kind, PageWidthMm = d.W, PageHeightMm = d.H, GridColumns = d.Cols, GridRows = d.Rows,
                MarginTopMm = d.Top, MarginLeftMm = d.Left, GapXMm = d.GapX, GapYMm = d.GapY, CodeKind = d.Code, QrErrorCorrection = d.Ecc, QuietZoneModules = 4,
                FieldsPrinted = d.Fields, Active = true,
            };
            db.Add(f);
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync(new AuditEntry("label_format.created", "label_format", f.Id, null, new { f.Name, f.Kind, f.CodeKind }), ct);
        }
    }
}

/// <summary>Label prints on the asset timeline (AST-25): read only, from app.label_print_record.</summary>
public sealed class LabelTimelineSource(AppDbContext db) : ITimelineSource
{
    public const string Type = "label_print";

    public string EventType => Type;

    public async Task<IReadOnlyList<TimelineEvent>> ReadAsync(TimelineScope scope, int take, CancellationToken ct = default)
    {
        var q = from p in db.Set<LabelPrintRecord>()
                join a in db.Set<Asset>() on p.AssetId equals a.Id
                select new { p, a.LocationId };
        if (scope.SubjectKind == "asset")
        {
            var ids = scope.AssetIds.ToList();
            q = q.Where(x => ids.Contains(x.p.AssetId));
        }
        else
        {
            // label prints carry no location of their own; both tree bases use the asset's current location
            var locs = scope.LocationIds.ToList();
            q = q.Where(x => locs.Contains(x.LocationId));
        }

        if (scope.AllowedSiteIds is { } sites)
        {
            var allowed = sites.ToList();
            var visible = db.Set<LocationClosure>().Where(c => allowed.Contains(c.AncestorId)).Select(c => c.DescendantId);
            q = q.Where(x => visible.Contains(x.LocationId));
        }

        if (scope.From is { } from) q = q.Where(x => x.p.CreatedAt >= from);
        if (scope.To is { } to) q = q.Where(x => x.p.CreatedAt < to);
        var rows = await q.OrderByDescending(x => x.p.CreatedAt).Take(take).ToListAsync(ct);
        return rows.Select(x => new TimelineEvent(Type, x.p.CreatedAt, x.p.CreatedAt, x.p.CreatedBy, null,
            x.p.ReprintReason is null ? $"Label printed ({x.p.CodePrinted}, tag {x.p.TagPrinted})" : $"Label reprinted ({x.p.CodePrinted}, tag {x.p.TagPrinted}): {x.p.ReprintReason}",
            $"label_print_record:{x.p.Id}", x.LocationId, x.p.AssetId)).ToList();
    }
}
