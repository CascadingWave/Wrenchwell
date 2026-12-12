using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Config.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Config;

/// <summary>
/// Configuration lists (PLT-36, ref-plt-config-lists): values are added, relabelled, reordered, made inactive and
/// reactivated; never deleted (ww_app has no DELETE grant). A value's code is its identity and never changes. A
/// system-defined value (for example 'disposed', terminal) cannot be made inactive (AC3). A meter unit used by a meter
/// with readings cannot be edited (AC6).
/// </summary>
public sealed class ConfigListService(AppDbContext db, IAuditWriter audit, IConfigChangeLog changes)
{
    public async Task<IReadOnlyList<ConfigListView>> ListsAsync(CancellationToken ct = default)
    {
        var lists = await db.Set<ConfigList>().OrderBy(l => l.OwningArea).ThenBy(l => l.NameNormalized).ToListAsync(ct);
        var values = await db.Set<ConfigListValue>().OrderBy(v => v.SortOrder).ThenBy(v => v.Label).ToListAsync(ct);
        var used = await UsedValueIdsAsync(ct);
        return lists.Select(l => View(l, values.Where(v => v.ListId == l.Id), used)).ToList();
    }

    /// <summary>
    /// Run 7 CO-R7-16 (D3): the named lists with their ACTIVE values only (code, label, order), for a read that needs a picker and not the
    /// configuration screen (no in-use facts are computed or returned: InUse is always false here).
    /// </summary>
    public async Task<IReadOnlyList<ConfigListView>> ActiveListsAsync(IReadOnlyCollection<string> names, CancellationToken ct = default)
    {
        var wanted = names.Select(n => n.Trim().ToLowerInvariant()).ToList();
        var lists = await db.Set<ConfigList>().AsNoTracking().Where(l => wanted.Contains(l.NameNormalized)).OrderBy(l => l.NameNormalized).ToListAsync(ct);
        var ids = lists.Select(l => l.Id).ToList();
        var values = await db.Set<ConfigListValue>().AsNoTracking().Where(v => ids.Contains(v.ListId) && v.Active).OrderBy(v => v.SortOrder).ThenBy(v => v.Label).ToListAsync(ct);
        return lists.Select(l => View(l, values.Where(v => v.ListId == l.Id), [])).ToList();
    }

    public async Task<ConfigListView> AddValueAsync(Guid listId, AddListValue req, CancellationToken ct = default)
    {
        var list = await db.Set<ConfigList>().SingleOrDefaultAsync(l => l.Id == listId, ct) ?? throw new NotFoundException("Configuration list");
        var code = (req.Code ?? string.Empty).Trim().ToLowerInvariant();
        var label = (req.Label ?? string.Empty).Trim();
        var errors = new Dictionary<string, string[]>();
        if (code.Length == 0) errors["code"] = ["Enter a code."];
        else if (code.Length > 60 || !code.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '_')) errors["code"] = ["Use up to 60 lower-case letters, digits or underscores."];
        if (label.Length == 0) errors["label"] = ["Enter a label."];
        else if (label.Length > 200) errors["label"] = ["Keep the label to 200 characters."];
        if (errors.Count > 0) throw new ValidationException(errors);
        if (list.IsSystemLocked) throw new ConflictException("This list is defined by the system; its values cannot be added to. Labels can still be changed.");
        if (await db.Set<ConfigListValue>().AnyAsync(v => v.ListId == listId && v.Code == code, ct)) throw new ValidationException("code", "A value with this code already exists in the list.");
        var order = req.SortOrder ?? ((await db.Set<ConfigListValue>().Where(v => v.ListId == listId).MaxAsync(v => (int?)v.SortOrder, ct) ?? 0) + 10);
        var value = new ConfigListValue { Id = Ids.New(), ListId = listId, Code = code, Label = label, SortOrder = order };
        db.Add(value);
        await db.SaveChangesAsync(ct);
        var note = ConfigChangeLog.CleanNote(req.Note);
        var a = await audit.WriteAsync(new AuditEntry("config_list_value.created", "config_list_value", value.Id, null, new { list = list.Name, value.Code, value.Label, value.SortOrder }, note), ct);
        await changes.RecordAsync(ConfigItemTypes.ListValue, value.Id, $"{list.Name}: value '{label}' added", note, a, ct);
        return await ListAsync(listId, ct);
    }

    public async Task<ConfigListView> UpdateValueAsync(Guid id, UpdateListValue req, CancellationToken ct = default)
    {
        var (value, list) = await ValueAsync(id, req.RowVersion, ct);
        var label = (req.Label ?? string.Empty).Trim();
        if (label.Length == 0) throw new ValidationException("label", "Enter a label.");
        if (label.Length > 200) throw new ValidationException("label", "Keep the label to 200 characters.");
        if (req.Code is { } code && code.Trim().ToLowerInvariant() != value.Code)
        {
            throw value.SystemDefined
                ? new ConflictException("This is a system value; its meaning cannot be changed.")
                : new ValidationException("code", "A value's code cannot change; add a new value and make this one inactive.");
        }

        if (label != value.Label && list.Kind == "unit_of_measure" && await UnitHasReadingsAsync(value.Id, ct))
        {
            throw new ConflictException("This unit is used by a meter with readings; it cannot be changed. Add a new unit instead.");
        }

        if (label == value.Label && req.SortOrder == value.SortOrder) return await ListAsync(list.Id, ct);
        var old = new { value.Label, value.SortOrder };
        value.Label = label;
        value.SortOrder = req.SortOrder;
        await db.SaveChangesAsync(ct);
        var note = ConfigChangeLog.CleanNote(req.Note);
        var a = await audit.WriteAsync(new AuditEntry("config_list_value.updated", "config_list_value", value.Id, old, new { value.Label, value.SortOrder }, note), ct);
        var summary = old.Label != label ? $"{list.Name}: value '{old.Label}' relabelled '{label}'" : $"{list.Name}: value '{label}' reordered";
        await changes.RecordAsync(ConfigItemTypes.ListValue, value.Id, summary, note, a, ct);
        return await ListAsync(list.Id, ct);
    }

    /// <summary>PLT-36 AC2: a value is made inactive, never deleted; records using it keep showing it.</summary>
    public async Task<ConfigListView> SetActiveAsync(Guid id, bool active, string? note, CancellationToken ct = default)
    {
        var (value, list) = await ValueAsync(id, null, ct);
        if (!active && value.SystemDefined) throw new ConflictException("This is a system value; it cannot be removed or made inactive.");
        if (value.Active == active) return await ListAsync(list.Id, ct);
        value.Active = active;
        await db.SaveChangesAsync(ct);
        var clean = ConfigChangeLog.CleanNote(note);
        var a = await audit.WriteAsync(new AuditEntry(active ? "config_list_value.reactivated" : "config_list_value.deactivated", "config_list_value", value.Id,
            new { active = !active }, new { active }, clean), ct);
        await changes.RecordAsync(ConfigItemTypes.ListValue, value.Id, $"{list.Name}: value '{value.Label}' {(active ? "reactivated" : "made inactive")}", clean, a, ct);
        return await ListAsync(list.Id, ct);
    }

    private async Task<ConfigListView> ListAsync(Guid listId, CancellationToken ct)
    {
        var list = await db.Set<ConfigList>().SingleAsync(l => l.Id == listId, ct);
        var values = await db.Set<ConfigListValue>().Where(v => v.ListId == listId).OrderBy(v => v.SortOrder).ThenBy(v => v.Label).ToListAsync(ct);
        return View(list, values, await UsedValueIdsAsync(ct));
    }

    private async Task<(ConfigListValue Value, ConfigList List)> ValueAsync(Guid id, int? rowVersion, CancellationToken ct)
    {
        var value = await db.Set<ConfigListValue>().SingleOrDefaultAsync(v => v.Id == id, ct) ?? throw new NotFoundException("List value");
        if (rowVersion is { } rv && rv != value.RowVersion) throw new ConcurrencyException();
        var list = await db.Set<ConfigList>().SingleAsync(l => l.Id == value.ListId, ct);
        return (value, list);
    }

    private Task<bool> UnitHasReadingsAsync(Guid unitValueId, CancellationToken ct) =>
        (from m in db.Set<Meter>()
         join r in db.Set<MeterReading>() on m.Id equals r.MeterId
         where m.UnitValueId == unitValueId
         select r.Id).AnyAsync(ct);

    private const string CustodyConditionArea = "custody";
    private static readonly string CustodyConditionList = CustodyRecord.ConditionListName.ToLowerInvariant();

    /// <summary>Values referenced by any record (asset retirement reason, status and transfer reasons, document category, meter unit, custody condition).</summary>
    private async Task<HashSet<Guid>> UsedValueIdsAsync(CancellationToken ct)
    {
        var used = new HashSet<Guid>();
        used.UnionWith(await db.Set<Asset>().Where(a => a.RetirementReasonId != null).Select(a => a.RetirementReasonId!.Value).Distinct().ToListAsync(ct));
        used.UnionWith(await db.Set<AssetStatusEvent>().Where(a => a.ReasonValueId != null).Select(a => a.ReasonValueId!.Value).Distinct().ToListAsync(ct));
        used.UnionWith(await db.Set<AssetTransfer>().Where(a => a.ReasonValueId != null).Select(a => a.ReasonValueId!.Value).Distinct().ToListAsync(ct));
        used.UnionWith(await db.Set<Document>().Select(d => d.CategoryValueId).Distinct().ToListAsync(ct));
        used.UnionWith(await db.Set<Meter>().Select(m => m.UnitValueId).Distinct().ToListAsync(ct));
        // Run 3 R1a: work order type and priority, and the hold, cancel and decline reasons of status events
        used.UnionWith(await db.Set<WorkOrder>().Select(w => w.TypeId).Union(db.Set<WorkOrder>().Select(w => w.PriorityId)).ToListAsync(ct));
        used.UnionWith(await db.Set<WorkOrderStatusEvent>().Where(e => e.ReasonId != null).Select(e => e.ReasonId!.Value).Distinct().ToListAsync(ct));
        // M028 custody: condition codes (not ids) in use by custody records, matched to the values of the Custody condition list
        var custodyCodes = db.Set<CustodyRecord>().Select(r => r.ConditionOut)
            .Union(db.Set<CustodyRecord>().Where(r => r.ConditionIn != null).Select(r => r.ConditionIn!));
        used.UnionWith(await (from v in db.Set<ConfigListValue>()
                              join l in db.Set<ConfigList>() on v.ListId equals l.Id
                              where l.OwningArea == CustodyConditionArea && l.NameNormalized == CustodyConditionList && custodyCodes.Contains(v.Code)
                              select v.Id).ToListAsync(ct));
        return used;
    }

    private static ConfigListView View(ConfigList l, IEnumerable<ConfigListValue> values, HashSet<Guid> used) =>
        new(l.Id, l.Kind, l.OwningArea, l.Name, l.IsSystemLocked,
            values.Select(v => new ConfigValueView(v.Id, v.Code, v.Label, v.SortOrder, v.Active, v.SystemDefined, v.MeaningFlags, v.RowVersion, used.Contains(v.Id))).ToList());
}
