using System.Net;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Config.Contracts;
using Wrenchwell.Modules.Inventory.Contracts;
using Wrenchwell.Modules.Labels.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Inventory;

public sealed record UnitBody(string Code, string Name, string Kind, short Scale, bool? Active, int? RowVersion);

public sealed record UnitView(Guid Id, string Code, string Name, string Kind, short Scale, bool Active, bool Seeded, bool InUse, int RowVersion);

/// <summary>
/// Units of measure (INV-01, spec 4; Addendum D3): an organization list (seeded baseline, inventory.administer on all sites to change).
/// The scale may be raised but never lowered once a ledger row uses the unit; a seeded unit keeps its code.
/// </summary>
public sealed class UnitService(AppDbContext db, InventoryAccess access, IAuditWriter audit, IClock clock)
{
    private static readonly string[] Kinds = ["count", "weight", "volume", "length", "time", "other"];

    public async Task<IReadOnlyList<UnitView>> ListAsync(CancellationToken ct)
    {
        var used = await db.Set<StockTransaction>().Select(t => t.EnteredUnitId).Distinct().ToListAsync(ct);
        var bases = await db.Set<Part>().Select(p => p.BaseUnitId).Distinct().ToListAsync(ct);
        var rows = await db.Set<UnitOfMeasure>().OrderBy(u => u.CodeKey).ToListAsync(ct);
        return rows.Select(u => new UnitView(u.Id, u.Code, u.Name, u.Kind, u.Scale, u.Active, u.Seeded, used.Contains(u.Id) || bases.Contains(u.Id), u.RowVersion)).ToList();
    }

    public async Task<UnitView> CreateAsync(UnitBody body, CancellationToken ct)
    {
        var org = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var code = Validate(body);
        if (await db.Set<UnitOfMeasure>().AnyAsync(u => u.CodeKey == code.ToLower(), ct)) throw new CodedException(422, InventoryErrors.CodeTaken, $"The unit {code} already exists.");
        var now = clock.UtcNow;
        var u = new UnitOfMeasure
        {
            OrgId = org, Id = Ids.New(), Code = code, Name = body.Name.Trim(), Kind = body.Kind, Scale = body.Scale, Active = body.Active ?? true, Seeded = false,
            CreatedAt = now, CreatedBy = access.ActorId, UpdatedAt = now, UpdatedBy = access.ActorId,
        };
        db.Add(u);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(InventoryEvents.UnitCreated, InventoryEntityTypes.Unit, u.Id, null, new { u.Code, u.Name, u.Kind, u.Scale }), ct);
        return (await ListAsync(ct)).First(x => x.Id == u.Id);
    }

    public async Task<UnitView> EditAsync(Guid id, UnitBody body, CancellationToken ct)
    {
        var u = await db.Set<UnitOfMeasure>().SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Unit");
        if (body.RowVersion is { } rv && rv != u.RowVersion) throw new ConcurrencyException();
        var code = Validate(body);
        if (u.Seeded && !string.Equals(code, u.Code, StringComparison.Ordinal)) throw new ValidationException("code", "A baseline unit keeps its code; deactivate it instead.");
        if (!string.Equals(code, u.Code, StringComparison.Ordinal) && await db.Set<UnitOfMeasure>().AnyAsync(x => x.Id != id && x.CodeKey == code.ToLower(), ct))
            throw new CodedException(422, InventoryErrors.CodeTaken, $"The unit {code} already exists.");
        var used = await db.Set<StockTransaction>().AnyAsync(t => t.EnteredUnitId == id, ct) || await db.Set<Part>().AnyAsync(p => p.BaseUnitId == id && p.FirstTransactionAt != null, ct);
        if (body.Scale < u.Scale && used) throw new CodedException(422, InventoryErrors.ScaleLoweredInUse, "The scale of a unit in use can be raised, never lowered.");
        if (used && !string.Equals(code, u.Code, StringComparison.Ordinal)) throw new CodedException(409, InventoryErrors.UnitFrozen, "The code of a unit in use cannot change.");
        var before = new { u.Code, u.Name, u.Kind, u.Scale, u.Active };
        u.Code = code;
        u.Name = body.Name.Trim();
        u.Kind = body.Kind;
        u.Scale = body.Scale;
        u.Active = body.Active ?? u.Active;
        u.UpdatedAt = clock.UtcNow;
        u.UpdatedBy = access.ActorId;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(InventoryEvents.UnitUpdated, InventoryEntityTypes.Unit, u.Id, before, new { u.Code, u.Name, u.Kind, u.Scale, u.Active }), ct);
        return (await ListAsync(ct)).First(x => x.Id == u.Id);
    }

    private static string Validate(UnitBody b)
    {
        var code = (b.Code ?? string.Empty).Trim();
        var errors = new Dictionary<string, string[]>();
        if (code.Length is < 1 or > 12 || code.Any(char.IsWhiteSpace)) errors["code"] = ["Enter a code of 1 to 12 characters without spaces."];
        if (string.IsNullOrWhiteSpace(b.Name) || b.Name.Trim().Length > 60) errors["name"] = ["Enter a name of 1 to 60 characters."];
        if (!Kinds.Contains(b.Kind)) errors["kind"] = ["Choose count, weight, volume, length, time or other."];
        if (b.Scale is < 0 or > 4) errors["scale"] = ["The scale is 0 to 4 decimals."];
        if (errors.Count > 0) throw new ValidationException(errors);
        return code;
    }
}

/// <summary>The inventory settings view. Run 16 R1 (INV-14): <see cref="CostingMethod"/> is the method in force (the latest cut-over; none = average) and <see cref="CostingSince"/> its effective time.</summary>
public sealed record SettingsView(bool AllowNegativeStock, PendingSettingsDraft? PendingDraft, string CostingMethod = CostingMethods.Average, DateTimeOffset? CostingSince = null);

public sealed record PendingSettingsDraft(Guid DraftId, bool AllowNegativeStock, Guid DraftedBy, string? DraftedByName, DateTimeOffset DraftedAt, string Status = "draft", string? CostingMethod = null);

/// <summary>Run 16 R1 (INV-14, F1803): <see cref="CostingMethod"/> average | fifo; null keeps the current value.</summary>
public sealed record SettingsBody(bool AllowNegativeStock, string? Reason, string? CostingMethod = null);

/// <summary>Run 16 R1 (INV-14): one costing method change (newest first in the history).</summary>
public sealed record CostingCutoverView(Guid Id, string Method, string PreviousMethod, DateTimeOffset EffectiveAt, Guid ApprovedBy, string? ApprovedByName, Guid DraftId, string Reason);

/// <summary>
/// The negative-stock setting (INV-12, spec 7.4, RS1, A6; standing ruling 3-11 second person for loosening a control): an
/// organization version of rule set inventory.stock. Only inventory.administer (all sites) drafts it; a DIFFERENT administrator
/// approves it before it is in force (the rule engine's fixed separation of duties). Both steps audited.
/// </summary>
public sealed class InventorySettingsService(AppDbContext db, InventoryAccess access, IAuditWriter audit, RuleLookup rules, IApprovalPolicy approvals, IClock clock)
{
    public async Task<SettingsView> GetAsync(CancellationToken ct)
    {
        var allow = await rules.BoolAsync(InventoryRules.StockSet, InventoryRules.AllowNegativeStock, ct);
        // a draft is pending only while it is the newest version of the organization's set (rules.rule_set has no withdrawn status:
        // a replaced draft keeps status draft, is no longer pending, and its withdrawal is the inventory.settings.withdrawn audit row)
        var newestDecided = await db.Set<RuleSet>().Where(s => s.Name == InventoryRules.StockSet && s.OrgId != null && s.Status != "draft").MaxAsync(s => (int?)s.Version, ct) ?? 0;
        var draft = await (from s in db.Set<RuleSet>().Where(s => s.Name == InventoryRules.StockSet && s.OrgId != null && s.Status == "draft" && s.Version > newestDecided)
                           join v in db.Set<RuleValue>() on s.Id equals v.RuleSetId
                           where v.RuleKey == InventoryRules.AllowNegativeStock
                           join u in db.Set<AppUser>() on s.CreatedBy equals u.Id into users
                           from u in users.DefaultIfEmpty()
                           orderby s.Version descending
                           select new PendingSettingsDraft(s.Id, v.ValueBool ?? false, s.CreatedBy, u == null ? null : u.FullName, s.CreatedAt, "draft", null)).FirstOrDefaultAsync(ct);
        // Run 16 R1 (INV-14; RE1, SA4): the method in force is read from the cut-over table, never from the rule's effective date
        var cutover = await FifoCosting.LatestCutoverAsync(db, ct);
        var method = cutover?.Method ?? CostingMethods.Average;
        if (draft is not null)
        {
            var drafted = await db.Set<RuleValue>().Where(v => v.RuleSetId == draft.DraftId && v.RuleKey == InventoryRules.CostingMethod).Select(v => v.ValueText).FirstOrDefaultAsync(ct);
            draft = draft with { CostingMethod = drafted ?? method };
        }

        return new SettingsView(allow, draft, method, cutover?.EffectiveAt);
    }

    /// <summary>Run 16 R1 (INV-14): the costing method history, newest first.</summary>
    public async Task<IReadOnlyList<CostingCutoverView>> CutoversAsync(CancellationToken ct) =>
        await (from c in db.Set<CostingCutover>().AsNoTracking()
               join u in db.Set<AppUser>() on c.ApprovedBy equals u.Id into users
               from u in users.DefaultIfEmpty()
               orderby c.EffectiveAt descending, c.Id descending
               select new CostingCutoverView(c.Id, c.Method, c.PreviousMethod, c.EffectiveAt, c.ApprovedBy, u == null ? null : u.FullName, c.DraftRuleSetId, c.Reason)).Take(200).ToListAsync(ct);

    public async Task<PendingSettingsDraft> DraftAsync(SettingsBody body, CancellationToken ct)
    {
        var org = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var reason = body.Reason?.Trim();
        if (reason is null || reason.Length is < 3 or > 500) throw new ValidationException("reason", "Give a reason of 3 to 500 characters.");
        if (body.CostingMethod is not null && !CostingMethods.IsKnown(body.CostingMethod))
            throw new CodedException(422, InventoryErrors.CostingMethodInvalid, "Choose average or fifo as the costing method.");
        // Gate 4 CSE-R5-36: a replaced draft is withdrawn on the record (who and when), never silently. rules.rule_set allows only draft,
        // approved and superseded (M006 CHECK; the earlier status = "withdrawn" write failed with 23514), so the draft row keeps its status, is
        // no longer pending (a newer version exists) and can no longer be approved; the audit row is the withdrawal
        var withdrawn = db.Set<AuditEvent>().Where(e => e.Action == InventoryEvents.SettingsWithdrawn).Select(e => e.EntityId);
        var stale = await db.Set<RuleSet>().Where(s => s.Name == InventoryRules.StockSet && s.OrgId == org && s.Status == "draft" && !withdrawn.Contains(s.Id)).ToListAsync(ct);
        foreach (var s in stale)
            await audit.WriteAsync(new AuditEntry(InventoryEvents.SettingsWithdrawn, InventoryEntityTypes.Settings, s.Id, new { status = "draft" },
                new { status = "withdrawn", s.Version, replacedByNewDraft = true }, reason), ct);
        var today = await BusinessDate.TodayAsync(db, ct);
        var current = await CurrentValuesAsync(ct);
        var methodBefore = (await FifoCosting.LatestCutoverAsync(db, ct))?.Method ?? CostingMethods.Average;
        // Run 16 R1 (F1803): the costing key is carried like every other key; a draft that names a method sets it (absent before = average)
        if (body.CostingMethod is not null && current.All(v => v.RuleKey != InventoryRules.CostingMethod))
            current.Add(new RuleValue { RuleKey = InventoryRules.CostingMethod, ValueKind = "text" });
        var version = (await db.Set<RuleSet>().Where(s => s.Name == InventoryRules.StockSet && s.OrgId == org).MaxAsync(s => (int?)s.Version, ct) ?? 0) + 1;
        var set = new RuleSet
        {
            OrgId = org, Id = Ids.New(), Name = InventoryRules.StockSet, Version = version, EffectiveFrom = today, Status = "draft",
            SourceCitation = $"Organization setting (inventory.administer): {reason}",
        };
        db.Add(set);
        foreach (var v in current)
        {
            var isTarget = v.RuleKey == InventoryRules.AllowNegativeStock;
            if (v.RuleKey == InventoryRules.CostingMethod && body.CostingMethod is not null)
            {
                db.Add(new RuleValue
                {
                    OrgId = org, Id = Ids.New(), RuleSetId = set.Id, RuleKey = v.RuleKey, ValueKind = "text", ValueText = body.CostingMethod, Unit = null,
                    Citation = set.SourceCitation, EffectiveFrom = today,
                });
                continue;
            }

            db.Add(new RuleValue
            {
                OrgId = org, Id = Ids.New(), RuleSetId = set.Id, RuleKey = v.RuleKey, ValueKind = isTarget ? "bool" : v.ValueKind, ValueNumber = isTarget ? null : v.ValueNumber,
                ValueBool = isTarget ? body.AllowNegativeStock : v.ValueBool, ValueText = isTarget ? null : v.ValueText, ValueJson = isTarget ? null : v.ValueJson,
                Unit = isTarget ? null : v.Unit, Citation = set.SourceCitation, EffectiveFrom = today,
            });
        }

        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(InventoryEvents.SettingsDrafted, InventoryEntityTypes.Settings, set.Id,
            new { allowNegativeStock = await rules.BoolAsync(InventoryRules.StockSet, InventoryRules.AllowNegativeStock, ct), costingMethod = methodBefore },
            new { allowNegativeStock = body.AllowNegativeStock, set.Version, costingMethod = body.CostingMethod ?? methodBefore }, reason), ct);
        return (await GetAsync(ct)).PendingDraft!;
    }

    public async Task<SettingsView> ApproveAsync(Guid draftId, CancellationToken ct)
    {
        var set = await db.Set<RuleSet>().SingleOrDefaultAsync(s => s.Id == draftId && s.OrgId != null && s.Name == InventoryRules.StockSet, ct) ?? throw new NotFoundException("Setting draft");
        if (set.Status != "draft"
            || await db.Set<RuleSet>().AnyAsync(s => s.Name == set.Name && s.OrgId == set.OrgId && s.Version > set.Version, ct)
            || await db.Set<AuditEvent>().AnyAsync(e => e.Action == InventoryEvents.SettingsWithdrawn && e.EntityId == set.Id, ct))
            throw new CodedException(409, InventoryErrors.DraftNotPending, "This setting change is no longer waiting for approval.");
        approvals.EnsureSeparateApprover(set.CreatedBy, access.ActorId, "You drafted this change; another administrator must approve it.");
        var previous = await db.Set<RuleSet>().Where(s => s.Name == set.Name && s.OrgId == set.OrgId && s.Status == "approved").ToListAsync(ct);
        foreach (var p in previous)
        {
            p.Status = "superseded";
            if (p.EffectiveTo is null || p.EffectiveTo > set.EffectiveFrom) p.EffectiveTo = set.EffectiveFrom > p.EffectiveFrom ? set.EffectiveFrom : null;
        }

        set.Status = "approved";
        set.ApprovedBy = access.ActorId;
        set.ApprovedAt = clock.UtcNow;
        // Run 16 R1 (spec 9.4, F1827): two approvers racing one draft: the loser answers the existing draft_not_pending (not the generic 412)
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { throw new CodedException(409, InventoryErrors.DraftNotPending, "This setting change is no longer waiting for approval."); }
        var value = await db.Set<RuleValue>().Where(v => v.RuleSetId == set.Id && v.RuleKey == InventoryRules.AllowNegativeStock).Select(v => v.ValueBool).SingleAsync(ct);

        // Run 16 R1 (INV-14; RE1, RE2, spec 4.1, 9.4): a draft whose method differs from the method in force writes ONE cut-over row in this
        // transaction (DB clock, approver, draft id, the draft's reason) and the cut-over audit event. Nothing posted is touched (RE2): layers
        // open lazily on each part's next posting. A second insert for the same draft (an approval race) is 409 draft_not_pending.
        var drafted = await db.Set<RuleValue>().Where(v => v.RuleSetId == set.Id && v.RuleKey == InventoryRules.CostingMethod).Select(v => v.ValueText).FirstOrDefaultAsync(ct);
        var inForce = (await FifoCosting.LatestCutoverAsync(db, ct))?.Method ?? CostingMethods.Average;
        var newMethod = drafted ?? inForce;
        if (newMethod != inForce)
        {
            var draftReason = await db.Set<AuditEvent>().Where(e => e.Action == InventoryEvents.SettingsDrafted && e.EntityId == set.Id).Select(e => e.Reason).FirstOrDefaultAsync(ct);
            var cut = new CostingCutover
            {
                OrgId = set.OrgId!.Value, Id = Ids.New(), Method = newMethod, PreviousMethod = inForce, ApprovedBy = access.ActorId,
                DraftRuleSetId = set.Id, Reason = string.IsNullOrWhiteSpace(draftReason) ? "Costing method changed by an approved settings draft" : draftReason.Trim(), CreatedBy = access.ActorId,
            };
            db.Add(cut);
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateException e) when (e.InnerException is Npgsql.PostgresException { SqlState: "23505" })
            {
                throw new CodedException(409, InventoryErrors.DraftNotPending, "This setting change is no longer waiting for approval.");
            }

            // F1820: effective_at is stamped by the database (tg_a_costing_cutover_stamp, now()); read back the stored instant for the audit row
            cut.EffectiveAt = await db.Set<CostingCutover>().AsNoTracking().Where(c => c.Id == cut.Id).Select(c => c.EffectiveAt).SingleAsync(ct);

            await audit.WriteAsync(new AuditEntry(InventoryEvents.CostingCutover, InventoryEntityTypes.CostingCutover, cut.Id, new { method = inForce },
                new { method = newMethod, effectiveAt = cut.EffectiveAt, draftId = set.Id }, cut.Reason), ct);
        }

        await audit.WriteAsync(new AuditEntry(InventoryEvents.SettingsApproved, InventoryEntityTypes.Settings, set.Id, new { status = "draft" },
            new { status = "approved", allowNegativeStock = value, set.Version, costingMethod = newMethod }), ct);
        return await GetAsync(ct);
    }

    private async Task<List<RuleValue>> CurrentValuesAsync(CancellationToken ct)
    {
        // Gate 4 CSE-R5-36: every key of the set in force is carried into the new version (not a fixed list of five)
        var keys = await (from rs in db.Set<RuleSet>().AsNoTracking()
                          join v in db.Set<RuleValue>() on rs.Id equals v.RuleSetId
                          where rs.Name == InventoryRules.StockSet && (rs.Status == "approved" || rs.Status == "superseded")
                          select v.RuleKey).Distinct().OrderBy(k => k).ToListAsync(ct);
        if (!keys.Contains(InventoryRules.AllowNegativeStock)) keys.Add(InventoryRules.AllowNegativeStock);
        var result = new List<RuleValue>();
        foreach (var k in keys)
        {
            var v = await rules.TryGetAsync(InventoryRules.StockSet, k, null, ct);
            if (v is null) continue;
            result.Add(new RuleValue
            {
                RuleKey = k, ValueKind = v.Bool is not null ? "bool" : v.Number is not null ? "number" : v.Text is not null ? "text" : "json",
                ValueNumber = v.Number, ValueBool = v.Bool, ValueText = v.Text, ValueJson = v.Json, Unit = v.Unit,
            });
        }

        return result;
    }
}

public sealed record ScanResolution(string Kind, Guid Id, string Code, string? PartNumber, string? Description, string? Status, string? StoreroomCode, string? BinCode, Guid? SiteId);

public sealed record LabelRequest(IReadOnlyList<Guid>? PartIds, IReadOnlyList<Guid>? BinIds, Guid? FormatId, int? Copies);

public sealed record LabelDocument(string ContentType, string Content, string Zpl, int Labels);

/// <summary>
/// Part and bin labels and scan lookup (INV-08; spec 14; Addendum D21). Codes P-nnnnnn and B-nnnnnn are opaque and org-scoped; an
/// unknown code, another organization's code and an out-of-site bin answer the same 404. The label print view is self-contained HTML
/// (QR of the phone URL /p/code plus Code 128 of the code, rendered by the existing ICodeRenderer) and ZPL text; no PDF, no print record
/// (Gate 3 F9). Code 128 camera decode is not built: typed entry is the fallback.
/// </summary>
public sealed class InventoryLabelService(AppDbContext db, InventoryAccess access, ICodeRenderer codes)
{
    public async Task<ScanResolution> ResolveAsync(string? code, CancellationToken ct)
    {
        var text = (code ?? string.Empty).Trim();
        var slash = text.LastIndexOf('/');
        if (slash >= 0) text = text[(slash + 1)..];
        if (text.Length is < 3 or > 40) throw new NotFoundException("Code");
        var upper = text.ToUpperInvariant();
        if (upper.StartsWith("P-", StringComparison.Ordinal))
        {
            var p = await db.Set<Part>().SingleOrDefaultAsync(x => x.ShortCode.ToUpper() == upper, ct) ?? throw new NotFoundException("Code");
            return new ScanResolution("part", p.Id, p.ShortCode, p.PartNumber, p.Description, p.Status, null, null, null);
        }

        if (upper.StartsWith("B-", StringComparison.Ordinal))
        {
            var b = await db.Set<StockLocation>().SingleOrDefaultAsync(x => x.ShortCode != null && x.ShortCode.ToUpper() == upper, ct) ?? throw new NotFoundException("Code");
            if (!await access.HasForSiteAsync(Areas.Inventory, Actions.View, b.SiteId, ct)) throw new NotFoundException("Code");
            var room = await db.Set<StockLocation>().SingleAsync(x => x.Id == b.ParentId, ct);
            return new ScanResolution("bin", b.Id, b.ShortCode!, null, b.Name, b.Status, room.Code, b.Code, b.SiteId);
        }

        throw new NotFoundException("Code");
    }

    public async Task<LabelDocument> LabelsAsync(LabelRequest req, CancellationToken ct)
    {
        var partIds = req.PartIds ?? [];
        var binIds = req.BinIds ?? [];
        if (partIds.Count + binIds.Count == 0) throw new CodedException(422, InventoryErrors.NothingSelected, "Choose at least one part or bin.");
        if (partIds.Count + binIds.Count > 500) throw new ValidationException("partIds", "Print at most 500 labels at a time.");
        var copies = Math.Clamp(req.Copies ?? 1, 1, 20);
        if (req.FormatId is { } fid && !await db.Set<LabelFormat>().AnyAsync(f => f.Id == fid, ct))
            throw new CodedException(422, InventoryErrors.FormatNotFound, "The label format was not found.");
        var labels = new List<(string Code, string Title, string Line, bool Hazard, bool Retired)>();
        foreach (var p in await db.Set<Part>().Where(p => partIds.Contains(p.Id)).OrderBy(p => p.PartNumberKey).ToListAsync(ct))
            labels.Add((p.ShortCode, p.PartNumber, p.Description, p.Hazardous, p.Status == PartStates.Retired));
        var bins = await (from b in db.Set<StockLocation>().Where(b => binIds.Contains(b.Id) && b.Kind == LocationStates.Bin)
                          join s in db.Set<StockLocation>() on b.ParentId equals s.Id
                          select new { b, Room = s.Code }).ToListAsync(ct);
        foreach (var x in bins.OrderBy(x => x.Room).ThenBy(x => x.b.Code))
        {
            if (!await access.HasForSiteAsync(Areas.Inventory, Actions.View, x.b.SiteId, ct)) throw new NotFoundException("Part or bin"); // CSE-R5-34: one body for out of site and missing
            labels.Add((x.b.ShortCode!, $"{x.Room} / {x.b.Code}", x.b.Name ?? string.Empty, false, x.b.Status != LocationStates.Active));
        }

        if (labels.Count != partIds.Count + binIds.Count) throw new NotFoundException("Part or bin");
        var html = new StringBuilder();
        html.Append("<!DOCTYPE html><html lang=\"en\"><head><meta charset=\"utf-8\"><title>Part and bin labels</title><style>")
            .Append("@page{margin:10mm}body{font-family:Arial,sans-serif;margin:0}.sheet{display:grid;grid-template-columns:repeat(3,63mm);gap:4mm}")
            .Append(".label{border:1px solid #999;padding:3mm;height:38mm;box-sizing:border-box;break-inside:avoid;display:grid;grid-template-columns:20mm 1fr;gap:2mm}")
            .Append(".qr svg{width:20mm;height:20mm}.bar svg{width:100%;height:9mm}.t{font-weight:bold;font-size:11pt}.l{font-size:8pt}.c{font-size:8pt;letter-spacing:1px}")
            .Append(".flag{font-size:8pt;font-weight:bold}@media print{.label{border-color:#000}}</style></head><body><div class=\"sheet\">");
        var zpl = new StringBuilder();
        foreach (var l in labels)
        {
            for (var i = 0; i < copies; i++)
            {
                html.Append("<div class=\"label\"><div class=\"qr\">").Append(codes.QrSvg("/p/" + l.Code)).Append("</div><div><div class=\"t\">")
                    .Append(WebUtility.HtmlEncode(l.Title)).Append("</div><div class=\"l\">").Append(WebUtility.HtmlEncode(l.Line)).Append("</div>");
                if (l.Hazard) html.Append("<div class=\"flag\">Hazardous - see SDS</div>");
                if (l.Retired) html.Append("<div class=\"flag\">Retired</div>");
                html.Append("<div class=\"bar\">").Append(codes.Code128Svg(l.Code)).Append("</div><div class=\"c\">").Append(WebUtility.HtmlEncode(l.Code)).Append("</div></div></div>");
                zpl.Append("^XA^FO20,20^BQN,2,4^FDQA,/p/").Append(l.Code).Append("^FS^FO200,30^A0N,30,30^FD").Append(Zpl(l.Title)).Append("^FS^FO200,70^A0N,22,22^FD")
                    .Append(Zpl(l.Line)).Append("^FS^FO200,110^BCN,60,Y,N,N^FD").Append(l.Code).Append("^FS^XZ\n");
            }
        }

        html.Append("</div></body></html>");
        return new LabelDocument("text/html; charset=utf-8", html.ToString(), zpl.ToString(), labels.Count * copies);
    }

    private static string Zpl(string s) => new(s.Where(c => c is not ('^' or '~') && !char.IsControl(c)).Take(60).ToArray());
}
