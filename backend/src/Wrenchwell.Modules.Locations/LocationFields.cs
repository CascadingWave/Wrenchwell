using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Config.Contracts;
using Wrenchwell.Modules.Locations.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Locations;

/// <summary>
/// Run 9 R4 (PEN-40, PEN-39; Addendum D18, K530): custom field values and pack flags on a location and on a storeroom (a stock location of kind
/// storeroom; a bin takes neither). Field values REUSE the configuration custom fields (custom_field_definition applies_to location_node or
/// stock_location; values in custom_field_value with that record type). Pack flags are protected attributes: only a person sets or clears them
/// (ProtectedAttributeGuard, the refusal audited as locations.packflag.refused in its own unit); the definition must apply to locations and its
/// pack must be on at the site. A location outside the caller's sites, or of another organization, answers the same 404 as an unknown id. The
/// locations area governs locations; the inventory area governs storerooms.
/// </summary>
public sealed class LocationFields(
    AppDbContext db, IActorContext actor, IAuditWriter audit, IRefusalAudit refusals, IAccessEvaluator access, IPackSwitches packs, ILocationDirectory directory, IClock clock)
{
    public const string NodeRecord = "location_node";
    public const string StockRecord = "stock_location";
    private const string StoreroomKind = "storeroom";
    private const int TextMax = 1000;
    private const int NoteMax = 500;

    private sealed record Target(Guid Id, string RecordType, Guid SiteId);

    // ------------------------------------------------------------------------------------------------ fields

    public async Task<LocationFieldsView> FieldsAsync(Guid id, CancellationToken ct = default) => await ViewAsync(await NodeAsync(id, Actions.View, ct), ct);

    public async Task<LocationFieldsView> StockFieldsAsync(Guid id, CancellationToken ct = default) => await ViewAsync(await StoreroomAsync(id, Actions.View, ct), ct);

    /// <summary>The fields, the live flags and the settable flags of a location the caller already reached (the location detail view).</summary>
    internal async Task<LocationFieldsView> OfLocationAsync(Guid id, Guid siteId, CancellationToken ct) => await ViewAsync(new Target(id, NodeRecord, siteId), ct);

    private async Task<LocationFieldsView> ViewAsync(Target t, CancellationToken ct)
    {
        var flags = await (from f in db.Set<LocationPackFlag>().AsNoTracking()
                           join d in db.Set<PackFlagDefinition>().AsNoTracking() on f.PackFlagDefinitionId equals d.Id
                           join p in db.Set<Pack>().AsNoTracking() on d.PackId equals p.Id
                           join u in db.Set<AppUser>().AsNoTracking() on f.CreatedBy equals u.Id into us
                           from u in us.DefaultIfEmpty()
                           where f.ClearedAt == null && (t.RecordType == NodeRecord ? f.LocationNodeId == t.Id : f.StockLocationId == t.Id)
                           orderby d.Code
                           select new { d.Code, d.Name, f.Note, f.CreatedAt, By = u == null ? null : u.FullName, Pack = p.Code }).ToListAsync(ct);
        var options = await (from d in db.Set<PackFlagDefinition>().AsNoTracking()
                             join p in db.Set<Pack>().AsNoTracking() on d.PackId equals p.Id
                             where d.Active && d.AppliesTo != R4Values.AppliesAsset
                             orderby d.Code
                             select new { d.Code, d.Name, d.AppliesTo, Pack = p.Code }).ToListAsync(ct);
        var on = await packs.ActiveAsync([.. flags.Select(f => f.Pack).Concat(options.Select(o => o.Pack)).Distinct()], t.SiteId, ct);
        return new LocationFieldsView(await ValuesAsync(t, ct),
            [.. flags.Select(f => new LocationFlagView(f.Code, f.Name, f.Note, f.CreatedAt, f.By, on.Contains(f.Pack)))],
            [.. options.Where(o => on.Contains(o.Pack)).Select(o => new LocationFlagOption(o.Code, o.Name, o.AppliesTo))]);
    }

    public async Task<LocationFieldsView> SaveFieldsAsync(Guid id, SaveLocationFields req, CancellationToken ct = default) =>
        await SaveAsync(await NodeAsync(id, Actions.Edit, ct), req, ct);

    public async Task<LocationFieldsView> SaveStockFieldsAsync(Guid id, SaveLocationFields req, CancellationToken ct = default) =>
        await SaveAsync(await StoreroomAsync(id, Actions.Edit, ct), req, ct);

    private Task<IReadOnlyList<LocationFieldValue>> ValuesAsync(Target t, CancellationToken ct) => ValuesOfAsync(db, t.Id, t.RecordType, ct);

    /// <summary>The values (and the empty fields) of a target, for the fields route and the location view.</summary>
    internal static async Task<IReadOnlyList<LocationFieldValue>> ValuesOfAsync(AppDbContext db, Guid recordId, string recordType, CancellationToken ct)
    {
        var defs = await db.Set<CustomFieldDefinition>().AsNoTracking().Where(d => d.AppliesTo == recordType && d.Active).OrderBy(d => d.SortOrder).ThenBy(d => d.Label).ToListAsync(ct);
        var values = await db.Set<CustomFieldValue>().AsNoTracking().Where(v => v.RecordType == recordType && v.RecordId == recordId).ToDictionaryAsync(v => v.DefinitionId, ct);
        return [.. defs.Select(d => new LocationFieldValue(d.Id, d.Label, d.DataKind, d.Required, values.TryGetValue(d.Id, out var v) ? Text(v) : null))];
    }

    private async Task<LocationFieldsView> SaveAsync(Target t, SaveLocationFields req, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(req);
        var input = (req.Fields ?? []).ToList();
        var ids = input.Where(f => f.DefinitionId is not null).Select(f => f.DefinitionId!.Value).Distinct().ToList();
        var defs = await db.Set<CustomFieldDefinition>().AsNoTracking().Where(d => ids.Contains(d.Id)).ToDictionaryAsync(d => d.Id, ct);
        var existing = await db.Set<CustomFieldValue>().Where(v => v.RecordType == t.RecordType && v.RecordId == t.Id).ToListAsync(ct);
        var errors = new Dictionary<string, string[]>();
        var parsed = new Dictionary<Guid, (string? Text, decimal? Number, DateOnly? Date, bool? Bool)?>();
        foreach (var f in input)
        {
            if (f.DefinitionId is not { } defId || !defs.TryGetValue(defId, out var d) || d.AppliesTo != t.RecordType || !d.Active)
            {
                errors[$"fields.{f.DefinitionId}"] = [t.RecordType == NodeRecord ? "This is not a location field." : "This is not a storeroom field."];
                continue;
            }

            if (string.IsNullOrWhiteSpace(f.Value))
            {
                parsed[defId] = null;
                continue;
            }

            if (Parse(d, f.Value.Trim()) is { } p) parsed[defId] = p;
            else errors[$"fields.{defId}"] = [$"{d.Label} is not a valid {d.DataKind} value."];
        }

        // every required field of the target keeps a value after the save
        var required = await db.Set<CustomFieldDefinition>().AsNoTracking().Where(d => d.AppliesTo == t.RecordType && d.Active && d.Required).ToListAsync(ct);
        foreach (var d in required)
        {
            var has = parsed.TryGetValue(d.Id, out var p) ? p is not null : existing.Any(v => v.DefinitionId == d.Id);
            if (!has) errors[$"fields.{d.Id}"] = [$"{d.Label} is required."];
        }

        if (errors.Count > 0) throw new CodedException(422, LocationsR4Codes.FieldInvalid, string.Join(" ", errors.Values.SelectMany(v => v)), new Dictionary<string, object?> { ["errors"] = errors });
        var before = new Dictionary<string, string?>();
        var after = new Dictionary<string, string?>();
        foreach (var (defId, p) in parsed)
        {
            if (p is not { } value) continue; // an empty optional value leaves the stored one (values are never deleted)
            var row = existing.FirstOrDefault(v => v.DefinitionId == defId);
            before[defId.ToString()] = row is null ? null : Text(row);
            if (row is null)
            {
                row = new CustomFieldValue { Id = Ids.New(), DefinitionId = defId, RecordType = t.RecordType, RecordId = t.Id };
                db.Add(row);
            }

            (row.ValueText, row.ValueNumber, row.ValueDate, row.ValueBool) = value;
            after[defId.ToString()] = Text(row);
        }

        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(LocationsR4Events.FieldsUpdated, t.RecordType, t.Id, new { fields = before }, new { fields = after }, SiteId: t.SiteId), ct);
        return await ViewAsync(t, ct);
    }

    private static (string? Text, decimal? Number, DateOnly? Date, bool? Bool)? Parse(CustomFieldDefinition d, string value)
    {
        switch (d.DataKind)
        {
            case "text":
                return value.Length > TextMax ? null : (value, null, null, null);
            case "number":
                return decimal.TryParse(value, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var n) ? (null, n, null, null) : null;
            case "date":
                return DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt) ? (null, null, dt, null) : null;
            case "boolean":
                return value switch { "true" => (null, null, null, true), "false" => (null, null, null, false), _ => null };
            case "choice":
                var choices = d.Choices is null ? [] : JsonSerializer.Deserialize<string[]>(d.Choices) ?? [];
                return choices.Contains(value, StringComparer.Ordinal) ? (value, null, null, null) : null;
            default:
                return null;
        }
    }

    private static string? Text(CustomFieldValue v) =>
        v.ValueText ?? v.ValueNumber?.ToString(CultureInfo.InvariantCulture) ?? v.ValueDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
        ?? (v.ValueBool is { } b ? (b ? "true" : "false") : null);

    // ------------------------------------------------------------------------------------------------ pack flags

    public async Task<LocationFieldsView> SetPackFlagAsync(Guid id, SetLocationPackFlag req, CancellationToken ct = default)
    {
        await GuardAsync(id, NodeRecord, req?.Code, "set", ct);
        await SetAsync(await NodeAsync(id, Actions.Edit, ct), req!, ct);
        return await FieldsAsync(id, ct);
    }

    public async Task<LocationFieldsView> ClearPackFlagAsync(Guid id, string code, CancellationToken ct = default)
    {
        await GuardAsync(id, NodeRecord, code, "clear", ct);
        await ClearAsync(await NodeAsync(id, Actions.Edit, ct), code, ct);
        return await FieldsAsync(id, ct);
    }

    public async Task<LocationFieldsView> SetStockPackFlagAsync(Guid id, SetLocationPackFlag req, CancellationToken ct = default)
    {
        await GuardAsync(id, StockRecord, req?.Code, "set", ct);
        await SetAsync(await StoreroomAsync(id, Actions.Edit, ct), req!, ct);
        return await StockFieldsAsync(id, ct);
    }

    public async Task<LocationFieldsView> ClearStockPackFlagAsync(Guid id, string code, CancellationToken ct = default)
    {
        await GuardAsync(id, StockRecord, code, "clear", ct);
        await ClearAsync(await StoreroomAsync(id, Actions.Edit, ct), code, ct);
        return await StockFieldsAsync(id, ct);
    }

    /// <summary>PEN-39-AC2, PEN-40-AC4: a person only; any other actor kind is refused (403) and the refusal audited in its own unit.</summary>
    private async Task GuardAsync(Guid id, string recordType, string? code, string verb, CancellationToken ct)
    {
        if (ProtectedAttributeGuard.IsAllowed(actor.ActorKind, actor.Source)) return; // Run 12 R1c (F522): the source decides too
        await refusals.WriteAsync(new AuditEntry(LocationsR4Events.FlagRefused, recordType, id, null,
            new { flag = code?.Trim(), action = verb, actor_kind = ActorKinds.ToDb(actor.ActorKind), source = actor.Source, code = ProtectedAttributeGuard.Code }, null), ct);
        ProtectedAttributeGuard.EnsurePerson(actor.ActorKind, actor.Source);
    }

    private async Task SetAsync(Target t, SetLocationPackFlag req, CancellationToken ct)
    {
        ProtectedAttributeGuard.EnsurePerson(actor.ActorKind, actor.Source);
        var code = Clean(req.Code);
        var def = code is null ? null : await DefinitionAsync(code, ct);
        if (def is null) throw new ValidationException("code", "No installed pack registers this flag.");
        if (def.Value.AppliesTo == R4Values.AppliesAsset)
            throw new CodedException(422, LocationsR4Codes.FlagNotForLocation, "This flag is set on assets, not on locations or storerooms.");
        if (!await packs.IsActiveAsync(def.Value.PackCode, t.SiteId, ct)) throw new ValidationException("code", LocationsR4Codes.PackOffText);
        var note = Clean(req.Note);
        if (note is { Length: > NoteMax }) throw new ValidationException("note", $"Keep the note to {NoteMax} characters.");
        if (await LiveAsync(t, def.Value.Id, ct) is not null) throw new ConflictException("This flag is already set.");
        var row = new LocationPackFlag
        {
            Id = Ids.New(), LocationNodeId = t.RecordType == NodeRecord ? t.Id : null, StockLocationId = t.RecordType == StockRecord ? t.Id : null, PackFlagDefinitionId = def.Value.Id,
            Note = note,
        };
        db.Add(row);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException e) when (e.InnerException is PostgresException { SqlState: "23505" })
        {
            db.Entry(row).State = EntityState.Detached;
            throw new ConflictException("This flag is already set.");
        }

        await audit.WriteAsync(new AuditEntry(LocationsR4Events.FlagSet, t.RecordType, t.Id, new { flag = code, set = false }, new { flag = code, set = true, note }, SiteId: t.SiteId,
            FieldName: "pack_flag"), ct);
    }

    private async Task ClearAsync(Target t, string code, CancellationToken ct)
    {
        ProtectedAttributeGuard.EnsurePerson(actor.ActorKind, actor.Source);
        var def = await DefinitionAsync(code.Trim(), ct) ?? throw new ValidationException("code", "No installed pack registers this flag.");
        var row = await LiveAsync(t, def.Id, ct) ?? throw new ConflictException("This flag is not set.");
        row.ClearedAt = clock.UtcNow;
        row.ClearedBy = actor.ActorId;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(LocationsR4Events.FlagCleared, t.RecordType, t.Id, new { flag = def.Code, set = true }, new { flag = def.Code, set = false },
            SiteId: t.SiteId, FieldName: "pack_flag"), ct);
    }

    private Task<LocationPackFlag?> LiveAsync(Target t, Guid definitionId, CancellationToken ct) =>
        t.RecordType == NodeRecord
            ? db.Set<LocationPackFlag>().SingleOrDefaultAsync(f => f.LocationNodeId == t.Id && f.PackFlagDefinitionId == definitionId && f.ClearedAt == null, ct)
            : db.Set<LocationPackFlag>().SingleOrDefaultAsync(f => f.StockLocationId == t.Id && f.PackFlagDefinitionId == definitionId && f.ClearedAt == null, ct);

    private async Task<(Guid Id, string Code, string AppliesTo, string PackCode)?> DefinitionAsync(string code, CancellationToken ct)
    {
        var row = await (from f in db.Set<PackFlagDefinition>().AsNoTracking()
                         join p in db.Set<Pack>().AsNoTracking() on f.PackId equals p.Id
                         where f.Code == code && f.Active
                         select new { f.Id, f.Code, f.AppliesTo, PackCode = p.Code }).SingleOrDefaultAsync(ct);
        return row is null ? null : (row.Id, row.Code, row.AppliesTo, row.PackCode);
    }

    // ------------------------------------------------------------------------------------------------ targets

    /// <summary>A location at one of the caller's locations sites for the action; an unknown id or another site's location is the 404 (as LocationService.LoadAsync).</summary>
    private async Task<Target> NodeAsync(Guid id, string action, CancellationToken ct)
    {
        if (!await db.Set<LocationNode>().AsNoTracking().AnyAsync(n => n.Id == id, ct)) throw new NotFoundException("Location");
        var site = await directory.SiteOfAsync(id, ct) ?? throw new NotFoundException("Location");
        if (ActorKinds.IsEvaluated(actor.ActorKind))
        {
            var a = await access.ForUserAsync(actor.ActorId, null, ct);
            var set = a.Grants.TryGetValue($"{Areas.Locations}.{action}", out var granted) ? granted : null;
            if (set is null || !(set.AllSites || set.SiteIds.Contains(site))) throw new NotFoundException("Location");
        }

        return new Target(id, NodeRecord, site);
    }

    /// <summary>A storeroom at one of the caller's inventory sites for the action; a bin, an unknown id or another site's storeroom is the 404.</summary>
    private async Task<Target> StoreroomAsync(Guid id, string action, CancellationToken ct)
    {
        var row = await db.Set<StockLocation>().AsNoTracking().Where(s => s.Id == id).Select(s => new { s.Id, s.Kind, s.SiteId }).SingleOrDefaultAsync(ct)
                  ?? throw new NotFoundException("Storeroom");
        if (row.Kind != StoreroomKind) throw new NotFoundException("Storeroom");
        if (ActorKinds.IsEvaluated(actor.ActorKind) && !(await access.ForUserAsync(actor.ActorId, null, ct)).HasForSite(Areas.Inventory, action, row.SiteId))
            throw new NotFoundException("Storeroom");
        return new Target(row.Id, StockRecord, row.SiteId);
    }

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}
