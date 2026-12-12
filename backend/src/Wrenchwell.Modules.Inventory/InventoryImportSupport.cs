using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Imports.Contracts;
using Wrenchwell.Modules.Inventory.Contracts;

namespace Wrenchwell.Modules.Inventory;

/// <summary>Rule data of the Run 5 R4 imports (system-seed.json rule set inventory.import; fork K233).</summary>
public static class InventoryImportRules
{
    public const string Set = "inventory.import";

    /// <summary>At most this many data rows per parts, stock levels or vendors file, in addition to the organization's limit.import_rows.</summary>
    public const string MaxRows = "max_rows";
}

/// <summary>Row error codes of the Run 5 R4 import templates (INV-33; named in the row message so the error file carries them).</summary>
public static class InventoryImportErrors
{
    public const string StoreroomNotFound = "storeroom_not_found";
    public const string BinNotFound = "bin_not_found";
    public const string PartNotFound = "part_not_found";
    public const string PartRetired = "part_retired";
    public const string UnitFrozen = "unit_frozen_by_history";
    public const string FactorDiffers = "conversion_factor_differs";
    public const string AlreadyExists = "already_exists";
}

/// <summary>Cell parsing shared by the inventory templates. Cells arrive restored by the framework (formula quote removed); text is stored as written.</summary>
internal static class ImportCells
{
    public static string? Text(IReadOnlyDictionary<string, string?> values, string column) =>
        values.TryGetValue(column, out var v) && !string.IsNullOrWhiteSpace(v) ? v.Trim() : null;

    public static decimal? Decimal(IReadOnlyDictionary<string, string?> values, string column, List<ImportMessage> errors, string label)
    {
        if (Text(values, column) is not { } t) return null;
        if (decimal.TryParse(t, NumberStyles.Number, CultureInfo.InvariantCulture, out var d)) return d;
        errors.Add(new(column, $"'{t}' is not a number for {label} (use a dot for decimals)."));
        return null;
    }

    public static int? Int(IReadOnlyDictionary<string, string?> values, string column, List<ImportMessage> errors, string label)
    {
        if (Text(values, column) is not { } t) return null;
        if (int.TryParse(t, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i)) return i;
        errors.Add(new(column, $"'{t}' is not a whole number for {label}."));
        return null;
    }

    public static bool? YesNo(IReadOnlyDictionary<string, string?> values, string column, List<ImportMessage> errors)
    {
        if (Text(values, column) is not { } t) return null;
        switch (t.ToLowerInvariant())
        {
            case "yes" or "y" or "true" or "1": return true;
            case "no" or "n" or "false" or "0": return false;
            default:
                errors.Add(new(column, $"'{t}' is not yes or no."));
                return null;
        }
    }

    public static DateOnly? Date(IReadOnlyDictionary<string, string?> values, string column, List<ImportMessage> errors)
    {
        if (Text(values, column) is not { } t) return null;
        if (DateOnly.TryParseExact(t, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) return d;
        errors.Add(new(column, $"'{t}' is not a date (use yyyy-mm-dd)."));
        return null;
    }

    public static string Num(decimal d) => d.ToString(CultureInfo.InvariantCulture);
}

/// <summary>Lookups shared by the inventory templates (all through the tenant-scoped context; nothing outside the organization is read).</summary>
internal static class ImportLookups
{
    public static Task<UnitOfMeasure?> UnitAsync(AppDbContext db, string code, CancellationToken ct)
    {
        var key = code.Trim().ToLowerInvariant();
        return db.Set<UnitOfMeasure>().AsNoTracking().FirstOrDefaultAsync(u => u.CodeKey == key && u.Active, ct);
    }

    /// <summary>
    /// The one active storeroom with the code among <paramref name="sites"/> (null = every site). A storeroom at a site outside the set is
    /// treated exactly like a missing one (CO-2-AC3 / INV-33-AC9: never revealed).
    /// </summary>
    public static async Task<(StockLocation? Room, int Matches)> StoreroomAsync(AppDbContext db, string code, IReadOnlySet<Guid>? sites, CancellationToken ct)
    {
        var key = code.Trim().ToLowerInvariant();
        var q = db.Set<StockLocation>().AsNoTracking().Where(l => l.Kind == LocationStates.Storeroom && l.Status == LocationStates.Active && l.CodeKey == key);
        if (sites is not null) q = q.Where(l => sites.Contains(l.SiteId));
        var rooms = await q.Take(2).ToListAsync(ct);
        return (rooms.Count == 1 ? rooms[0] : null, rooms.Count);
    }

    public static ImportMessage StoreroomUnknown(string column, string code) =>
        new(column, $"No storeroom {code} in your sites ({InventoryImportErrors.StoreroomNotFound}).");

    public static ImportMessage StoreroomAmbiguous(string column, string code) =>
        new(column, $"More than one of your storerooms has the code {code}; the row cannot tell which one is meant.");

    /// <summary>The sites the actor holds inventory.action at intersected with inventory.view (null = every site).</summary>
    public static async Task<IReadOnlySet<Guid>?> UsableSitesAsync(InventoryAccess access, string action, CancellationToken ct)
    {
        var view = await access.SitesAsync(Areas.Inventory, Actions.View, ct);
        var verb = await access.SitesAsync(Areas.Inventory, action, ct);
        return Intersect(view, verb);
    }

    public static IReadOnlySet<Guid>? Intersect(IReadOnlySet<Guid>? a, IReadOnlySet<Guid>? b) =>
        a is null ? b : b is null ? a : a.Where(b.Contains).ToHashSet();
}
