using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Catalog.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Catalog;

/// <summary>
/// The criticality scale (AST-10, ref-ast-criticality): one default scale per organization with ordered levels, each
/// with the written consequence of failure (required). Assets and classes store the level id, so relabelling never
/// changes which level an asset has. A level is never removed (no delete path; ww_app has no DELETE grant): it is made
/// inactive, stays on the assets and classes that use it and is shown as inactive there. Every edit is audited.
/// </summary>
public sealed class CriticalityService(AppDbContext db, IAuditWriter audit) : ICriticalityLevels, ITenantBaselineStep
{
    public const string DefaultScaleName = "Criticality";

    /// <summary>The new-organization scale (AST-10 AC1): levels A, B and C, each waiting for its consequence text.</summary>
    private static readonly string[] DefaultLabels = ["A", "B", "C"];

    public async Task<CriticalityScaleView> GetAsync(CancellationToken ct = default)
    {
        var scale = await DefaultScaleAsync(ct);
        if (scale is null) return new CriticalityScaleView(null, DefaultScaleName, []);
        var levels = await db.Set<CriticalityLevel>().Where(l => l.ScaleId == scale.Id).OrderBy(l => l.Rank).ToListAsync(ct);
        var ids = levels.Select(l => l.Id).ToList();
        var assets = await db.Set<Asset>().Where(a => a.CriticalityLevelId != null && ids.Contains(a.CriticalityLevelId.Value))
            .GroupBy(a => a.CriticalityLevelId!.Value).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count, ct);
        var classes = await db.Set<AssetClass>().Where(c => c.DefaultCriticalityLevelId != null && ids.Contains(c.DefaultCriticalityLevelId.Value))
            .GroupBy(c => c.DefaultCriticalityLevelId!.Value).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count, ct);
        return new CriticalityScaleView(scale.Id, scale.Name,
            levels.Select(l => new CriticalityLevelView(l.Id, l.Label, l.Rank, l.ConsequenceText, l.Active, assets.GetValueOrDefault(l.Id), classes.GetValueOrDefault(l.Id), l.RowVersion)).ToList());
    }

    public async Task<CriticalityScaleView> AddLevelAsync(SaveCriticalityLevel req, CancellationToken ct = default)
    {
        var (label, consequence) = Validate(req);
        var scale = await DefaultScaleAsync(ct) ?? await CreateScaleAsync(ct);
        await CheckLabelAsync(scale.Id, label, null, ct);
        var rank = (short)((await db.Set<CriticalityLevel>().Where(l => l.ScaleId == scale.Id).MaxAsync(l => (int?)l.Rank, ct) ?? 0) + 1);
        var level = new CriticalityLevel { Id = Ids.New(), ScaleId = scale.Id, Label = label, Rank = rank, ConsequenceText = consequence, Active = true };
        db.Add(level);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("criticality_level.created", "criticality_level", level.Id, null,
            new { label, rank = (int)rank, consequence_text = consequence }, Note(req.Note)), ct);
        return await GetAsync(ct);
    }

    /// <summary>Relabel or rewrite the consequence. Assets keep the level (they hold its id).</summary>
    public async Task<CriticalityScaleView> UpdateLevelAsync(Guid id, SaveCriticalityLevel req, CancellationToken ct = default)
    {
        var level = await db.Set<CriticalityLevel>().SingleOrDefaultAsync(l => l.Id == id, ct) ?? throw new NotFoundException("Criticality level");
        if (req.RowVersion != level.RowVersion) throw new ConcurrencyException();
        var (label, consequence) = Validate(req);
        await CheckLabelAsync(level.ScaleId, label, id, ct);
        if (label == level.Label && consequence == level.ConsequenceText) return await GetAsync(ct);
        var old = new { label = level.Label, consequence_text = level.ConsequenceText };
        level.Label = label;
        level.ConsequenceText = consequence;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("criticality_level.updated", "criticality_level", id, old, new { label, consequence_text = consequence }, Note(req.Note)), ct);
        return await GetAsync(ct);
    }

    /// <summary>AST-10 AC3: make a level inactive (or active again); assets using it keep it, shown as inactive.</summary>
    public async Task<CriticalityScaleView> SetActiveAsync(Guid id, bool active, CriticalityLevelStatusChange change, CancellationToken ct = default)
    {
        var level = await db.Set<CriticalityLevel>().SingleOrDefaultAsync(l => l.Id == id, ct) ?? throw new NotFoundException("Criticality level");
        var reason = (change.Reason ?? string.Empty).Trim();
        if (reason.Length == 0) throw new ValidationException("reason", "Give a reason.");
        if (reason.Length > 500) throw new ValidationException("reason", "Keep the reason to 500 characters.");
        if (level.Active == active) throw new ConflictException(active ? "This level is already active." : "This level is already inactive.");
        level.Active = active;
        await db.SaveChangesAsync(ct);
        var inUse = await db.Set<Asset>().CountAsync(a => a.CriticalityLevelId == id, ct);
        await audit.WriteAsync(new AuditEntry(active ? "criticality_level.activated" : "criticality_level.deactivated", "criticality_level", id,
            new { active = !active }, new { active, assets_using = inUse }, reason), ct);
        return await GetAsync(ct);
    }

    /// <summary>Reorder: the full list of the scale's level ids, most critical first. One audit event.</summary>
    public async Task<CriticalityScaleView> ReorderAsync(ReorderCriticalityLevels req, CancellationToken ct = default)
    {
        var scale = await DefaultScaleAsync(ct) ?? throw new NotFoundException("Criticality scale");
        var levels = await db.Set<CriticalityLevel>().Where(l => l.ScaleId == scale.Id).ToListAsync(ct);
        var wanted = req.LevelIds ?? [];
        if (wanted.Count != levels.Count || wanted.Distinct().Count() != wanted.Count || wanted.Any(id => levels.All(l => l.Id != id)))
        {
            throw new ValidationException("levelIds", "List every level of the scale exactly once.");
        }

        var old = levels.OrderBy(l => l.Rank).Select(l => l.Label).ToList();
        if (old.SequenceEqual(wanted.Select(id => levels.Single(l => l.Id == id).Label))) return await GetAsync(ct);
        // (scale, rank) is unique and not deferrable: park the ranks above the current range, then set the final order
        var offset = (short)(levels.Max(l => l.Rank) + levels.Count);
        foreach (var l in levels) l.Rank = (short)(l.Rank + offset);
        await db.SaveChangesAsync(ct);
        for (var i = 0; i < wanted.Count; i++) levels.Single(l => l.Id == wanted[i]).Rank = (short)(i + 1);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("criticality_scale.reordered", "criticality_scale", scale.Id, new { order = old },
            new { order = wanted.Select(id => levels.Single(l => l.Id == id).Label).ToList() }, Note(req.Note)), ct);
        return await GetAsync(ct);
    }

    /// <summary>ITenantBaselineStep: a new organization gets the default scale A, B, C (AST-10 AC1). Idempotent.</summary>
    public async Task EnsureAsync(CancellationToken ct = default)
    {
        if (await db.Set<CriticalityScale>().AnyAsync(ct)) return;
        await CreateScaleAsync(ct);
    }

    // ---------------------------------------------------------------- ICriticalityLevels

    public async Task<CriticalityLevelRef?> FindAsync(Guid levelId, CancellationToken ct = default) =>
        await db.Set<CriticalityLevel>().Where(l => l.Id == levelId)
            .Select(l => new CriticalityLevelRef(l.Id, l.Label, l.Rank, l.ConsequenceText, l.Active)).SingleOrDefaultAsync(ct);

    public async Task<IReadOnlyList<CriticalityLevelRef>> ListAsync(bool includeInactive = false, CancellationToken ct = default)
    {
        var scale = await DefaultScaleAsync(ct);
        if (scale is null) return [];
        return await db.Set<CriticalityLevel>().Where(l => l.ScaleId == scale.Id && (includeInactive || l.Active)).OrderBy(l => l.Rank)
            .Select(l => new CriticalityLevelRef(l.Id, l.Label, l.Rank, l.ConsequenceText, l.Active)).ToListAsync(ct);
    }

    public async Task<CriticalityLevelRef> RequireSelectableAsync(Guid levelId, string field = "criticalityLevelId", CancellationToken ct = default)
    {
        var level = await FindAsync(levelId, ct) ?? throw new ValidationException(field, "Choose a criticality level from the list.");
        if (!level.Active) throw new ValidationException(field, $"Criticality level {level.Label} is inactive. Choose an active level.");
        return level;
    }

    // ---------------------------------------------------------------- helpers

    private async Task<CriticalityScale?> DefaultScaleAsync(CancellationToken ct) =>
        await db.Set<CriticalityScale>().Where(s => s.Status == "active").OrderByDescending(s => s.IsDefault).ThenBy(s => s.Id).FirstOrDefaultAsync(ct);

    private async Task<CriticalityScale> CreateScaleAsync(CancellationToken ct)
    {
        var scale = new CriticalityScale { Id = Ids.New(), Name = DefaultScaleName, IsDefault = true, Status = "active" };
        db.Add(scale);
        short rank = 0;
        foreach (var label in DefaultLabels)
        {
            rank++;
            db.Add(new CriticalityLevel { Id = Ids.New(), ScaleId = scale.Id, Label = label, Rank = rank, ConsequenceText = PendingConsequence(label), Active = true });
        }

        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("criticality_scale.created", "criticality_scale", scale.Id, null,
            new { name = scale.Name, levels = DefaultLabels }), ct);
        return scale;
    }

    /// <summary>The text a default level carries until the administrator writes the consequence (the column requires a text).</summary>
    public static string PendingConsequence(string label) => $"Consequence of failure for level {label} not yet written.";

    private static (string Label, string Consequence) Validate(SaveCriticalityLevel req)
    {
        var errors = new Dictionary<string, string[]>();
        var label = (req.Label ?? string.Empty).Trim();
        if (label.Length == 0) errors["label"] = ["Label is required."];
        else if (label.Length > 20) errors["label"] = ["Keep the label to 20 characters."];
        var consequence = (req.ConsequenceText ?? string.Empty).Trim();
        if (consequence.Length == 0) errors["consequenceText"] = ["Write the consequence of failure for this level."];
        else if (consequence.Length > 1000) errors["consequenceText"] = ["Keep the consequence to 1000 characters."];
        if (req.Note is { } n && n.Trim().Length > 500) errors["note"] = ["Keep the note to 500 characters."];
        if (errors.Count > 0) throw new ValidationException(errors);
        return (label, consequence);
    }

    private async Task CheckLabelAsync(Guid scaleId, string label, Guid? self, CancellationToken ct)
    {
        var lower = label.ToLowerInvariant();
        if (await db.Set<CriticalityLevel>().AnyAsync(l => l.ScaleId == scaleId && l.Id != self && l.Label.ToLower() == lower, ct))
        {
            throw new ValidationException("label", "Another level of the scale has this label.");
        }
    }

    private static string? Note(string? note)
    {
        var n = note?.Trim();
        if (n is { Length: > 500 }) throw new ValidationException("note", "Keep the note to 500 characters.");
        return string.IsNullOrEmpty(n) ? null : n;
    }
}
