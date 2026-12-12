using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// The failure lists (Run 3 R6a: WOM-20; Closeout spec 8.3, 8.4; contract F97). Pickers read the active codes offered for an asset class:
/// the organization's generic list (the starter list from the configuration baseline, with a system "Other" per kind) plus the codes
/// scoped to that class; nothing is pre-selected. Administration (work_orders.administer, organization-wide) adds codes and retires
/// them; there is no delete: a retired code stays on old orders, a system code is never retired. Another organization's class codes
/// are never offered (RLS).
/// </summary>
public sealed partial class FailureCodeService(AppDbContext db, IAuditWriter audit, ILogger<FailureCodeService> log)
{
    private const int LabelMax = 100;
    private const int ReasonMax = 1000;
    private const int SortStep = 10;

    [GeneratedRegex("^[a-z0-9_]{1,60}$")]
    private static partial Regex CodePattern();

    /// <summary>GET /work-orders/failure-codes?assetClassId=: the active generic codes plus the class's own codes, by kind and order.</summary>
    public async Task<IReadOnlyList<FailureCodeView>> OfferedAsync(Guid? assetClassId, CancellationToken ct = default)
    {
        var rows = await db.Set<FailureCode>().AsNoTracking()
            .Where(c => c.Active && (c.AssetClassId == null || (assetClassId != null && c.AssetClassId == assetClassId))).ToListAsync(ct);
        return Order(rows);
    }

    /// <summary>GET /admin/failure-codes: every code, active and retired.</summary>
    public async Task<IReadOnlyList<FailureCodeView>> AllAsync(CancellationToken ct = default) => Order(await db.Set<FailureCode>().AsNoTracking().ToListAsync(ct));

    private static List<FailureCodeView> Order(IEnumerable<FailureCode> rows) =>
        [.. rows.OrderBy(c => FailureRules.Kinds.ToList().IndexOf(c.Kind)).ThenBy(c => c.AssetClassId is null ? 1 : 0).ThenBy(c => c.Code == FailureRules.OtherCode ? 1 : 0)
            .ThenBy(c => c.SortOrder).ThenBy(c => c.Label, StringComparer.Ordinal).Select(View)];

    private static FailureCodeView View(FailureCode c) => new(c.Id, c.Kind, c.Code, c.Label, c.AssetClassId, c.Active, c.System, c.SortOrder);

    public async Task<FailureCodeView> AddAsync(SaveFailureCode req, CancellationToken ct = default)
    {
        var errors = new Dictionary<string, string[]>();
        var kind = req.Kind?.Trim();
        if (kind is null || !FailureRules.Kinds.Contains(kind)) errors["kind"] = ["Choose the list: observed failure, cause, mechanism, failed component, how detected or remedy."];
        var code = req.Code?.Trim().ToLowerInvariant();
        if (code is null || !CodePattern().IsMatch(code)) errors["code"] = ["Use lower-case letters, digits and underscores (1 to 60)."];
        else if (code == FailureRules.OtherCode) errors["code"] = ["\"other\" is the system value of every list."];
        var label = req.Label?.Trim();
        if (string.IsNullOrEmpty(label) || label.Length > LabelMax) errors["label"] = [$"Enter a label of 1 to {LabelMax} characters."];
        if (req.AssetClassId is { } cls && !await db.Set<AssetClass>().AnyAsync(a => a.Id == cls, ct)) errors["assetClassId"] = ["Choose an asset class of your organization."];
        if (errors.Count > 0) throw new ValidationException(errors);
        if (await db.Set<FailureCode>().AnyAsync(c => c.Kind == kind && c.Code == code && c.AssetClassId == req.AssetClassId, ct))
        {
            throw new CodedException(409, CloseoutCodes.FailureCodeExists, "This list already has that code.");
        }

        var last = await db.Set<FailureCode>().Where(c => c.Kind == kind && c.AssetClassId == req.AssetClassId).Select(c => (int?)c.SortOrder).MaxAsync(ct);
        var row = new FailureCode { Id = Ids.New(), Kind = kind!, Code = code!, Label = label!, AssetClassId = req.AssetClassId, Active = true, SortOrder = (last ?? 0) + SortStep };
        db.Add(row);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(CloseoutEvents.FailureCodeCreated, CloseoutEntityTypes.FailureCode, row.Id, null,
            new { kind = row.Kind, code = row.Code, label = row.Label, asset_class_id = row.AssetClassId }), ct);
        log.LogInformation("Failure code {FailureCodeId} added to list {Kind}", row.Id, row.Kind);
        return View(row);
    }

    public async Task<FailureCodeView> RetireAsync(Guid id, RetireFailureCode req, CancellationToken ct = default)
    {
        var row = await db.Set<FailureCode>().SingleOrDefaultAsync(c => c.Id == id, ct) ?? throw new NotFoundException("Failure code");
        if (row.System) throw new CodedException(409, CloseoutCodes.FailureCodeSystem, "\"Other\" is a system value and is never retired.");
        var reason = WorkOrderService.Clean(req.Reason);
        if (reason is { Length: > ReasonMax }) throw new ValidationException("reason", $"Keep the reason to {ReasonMax} characters.");
        if (!row.Active) return View(row);
        row.Active = false;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(CloseoutEvents.FailureCodeRetired, CloseoutEntityTypes.FailureCode, row.Id, new { active = true },
            new { kind = row.Kind, code = row.Code, label = row.Label, active = false }, reason), ct);
        log.LogInformation("Failure code {FailureCodeId} retired", row.Id);
        return View(row);
    }
}
