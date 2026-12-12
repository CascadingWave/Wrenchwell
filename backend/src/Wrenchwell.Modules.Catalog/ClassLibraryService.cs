using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Catalog.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Catalog;

/// <summary>Run 7 R3 audit events of the catalog module (ONB-R7-2, ONB-R7-6), listed in docs/audit/event-catalog.md.</summary>
public static class CatalogR7Events
{
    /// <summary>One per class library add request: library version, codes requested, added and skipped (with reason); never names.</summary>
    public const string LibraryAdded = "catalog.assetclass.library_added";

    /// <summary>One per asset class CSV export, written before the first byte: filter and row count, costs false; never rows.</summary>
    public const string ExportCreated = "catalog.assetclass.export_created";
}

/// <summary>Where a class came from when it was not made on the class form (ONB-R7-2: the starter class library and its entry code).</summary>
public sealed record AssetClassSource(string Kind, string Code)
{
    public const string ClassLibrary = "class_library";
}

/// <summary>Class library entry states (Functional Spec Onboarding 4.2), computed per request and never stored.</summary>
public static class ClassLibraryStates
{
    public const string Available = "available";
    public const string Present = "present";
    public const string Retired = "retired";
    public const string UnknownCode = "unknown_code";
}

public sealed record ClassLibraryEntryView(string Code, string Name, string? Description, string? NamingConvention, string State);

public sealed record ClassLibraryGroupView(string Name, IReadOnlyList<ClassLibraryEntryView> Entries);

public sealed record ClassLibraryView(int Version, IReadOnlyList<ClassLibraryGroupView> Groups);

public sealed record ClassLibraryAddRequest(IReadOnlyList<string?>? Codes);

public sealed record ClassLibraryAdded(string Code, Guid ClassId);

public sealed record ClassLibrarySkipped(string Code, string Reason);

public sealed record ClassLibraryAddResult(IReadOnlyList<ClassLibraryAdded> Added, IReadOnlyList<ClassLibrarySkipped> Skipped);

/// <summary>
/// The starter asset class library (ONB-R7-2, PLT-54 "a starter class library the licensee fills"; ruling RB-9). The library is shipped,
/// read-only data embedded in this assembly (ClassLibrary.json); nothing is created unless an administrator picks entries and confirms. An
/// add goes through <see cref="AssetClassService.CreateAsync"/> (name uniqueness, audit asset_class.created with source class_library and
/// the entry code); it never overwrites, edits or revives: an entry whose normalised name equals an ACTIVE class is skipped as present, a
/// RETIRED class as retired. No parent, criticality, custom field or downtime rate is created. One catalog.assetclass.library_added per
/// add request (codes and counts, never names). Idempotent through X-Client-Operation-Id (the pipeline). No table, no migration.
/// </summary>
public sealed class ClassLibraryService(AppDbContext db, AssetClassService classes, IAuditWriter audit)
{
    /// <summary>The most entries one add request takes (spec ONB-R7-2: a request limit of the screen, not a business threshold).</summary>
    public const int MaxCodesPerRequest = 60;

    /// <summary>Code review round 1 (9): the longest code a request may name (the library's own codes are far shorter).</summary>
    public const int MaxCodeLength = 100;

    public const string NothingSelected = "library_nothing_selected";
    public const string TooMany = "library_too_many";

    private const string ResourceName = "Wrenchwell.Modules.Catalog.ClassLibrary.json";

    public sealed record LibraryEntry(
        [property: JsonPropertyName("code")] string Code,
        [property: JsonPropertyName("name")] string Name,
        [property: JsonPropertyName("group")] string Group,
        [property: JsonPropertyName("description")] string? Description,
        [property: JsonPropertyName("naming_convention")] string? NamingConvention);

    public sealed record LibraryFile([property: JsonPropertyName("version")] int Version, [property: JsonPropertyName("entries")] IReadOnlyList<LibraryEntry> Entries);

    private static readonly Lazy<LibraryFile> Shipped = new(Load, LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>The shipped library (read once from the embedded resource).</summary>
    public static LibraryFile Library => Shipped.Value;

    private static LibraryFile Load()
    {
        using var stream = typeof(ClassLibraryService).Assembly.GetManifestResourceStream(ResourceName)
                           ?? throw new InvalidOperationException("The class library resource is missing from the catalog module.");
        return JsonSerializer.Deserialize<LibraryFile>(stream) ?? throw new InvalidOperationException("The class library resource could not be read.");
    }

    private static string Normalise(string name) => name.Trim().ToLowerInvariant();

    /// <summary>The library with each entry's state for this organization. A read writes nothing.</summary>
    public async Task<ClassLibraryView> GetAsync(CancellationToken ct = default)
    {
        var states = await StatesAsync(ct);
        var lib = Library;
        var groups = lib.Entries.GroupBy(e => e.Group)
            .Select(g => new ClassLibraryGroupView(g.Key, g.Select(e => new ClassLibraryEntryView(e.Code, e.Name, e.Description, e.NamingConvention, StateOf(states, e))).ToList()))
            .ToList();
        return new ClassLibraryView(lib.Version, groups);
    }

    public async Task<ClassLibraryAddResult> AddAsync(ClassLibraryAddRequest req, CancellationToken ct = default)
    {
        var requested = (req.Codes ?? []).Select(c => c?.Trim() ?? string.Empty).Where(c => c.Length > 0).ToList();
        if (requested.Count == 0) throw new CodedException(422, NothingSelected, "Choose at least one class from the library.");
        if (requested.Count > MaxCodesPerRequest)
        {
            throw new CodedException(422, TooMany, $"Add at most {MaxCodesPerRequest} classes at a time; {requested.Count} were chosen.",
                new Dictionary<string, object?> { ["count"] = requested.Count, ["max"] = MaxCodesPerRequest });
        }

        // code review round 1 (9): a code is at most MaxCodeLength characters, so no caller text of any size reaches the audit row
        if (requested.Any(c => c.Length > MaxCodeLength))
            throw new ValidationException("codes", $"A library code has at most {MaxCodeLength} characters.");

        var lib = Library;
        var byCode = lib.Entries.ToDictionary(e => e.Code, StringComparer.Ordinal);
        var states = await StatesAsync(ct);
        var added = new List<ClassLibraryAdded>();
        var skipped = new List<ClassLibrarySkipped>();
        foreach (var code in requested.Distinct(StringComparer.Ordinal))
        {
            if (!byCode.TryGetValue(code, out var entry))
            {
                skipped.Add(new ClassLibrarySkipped(code, ClassLibraryStates.UnknownCode));
                continue;
            }

            var state = StateOf(states, entry);
            if (state != ClassLibraryStates.Available)
            {
                skipped.Add(new ClassLibrarySkipped(code, state));
                continue;
            }

            var created = await classes.CreateAsync(new SaveAssetClass(entry.Name, entry.Description, null, entry.NamingConvention, null, null, [], null, null),
                ct, new AssetClassSource(AssetClassSource.ClassLibrary, entry.Code));
            states[Normalise(entry.Name)] = ClassLibraryStates.Present;
            added.Add(new ClassLibraryAdded(entry.Code, created.Id));
        }

        await audit.WriteAsync(new AuditEntry(CatalogR7Events.LibraryAdded, "asset_class_library", Ids.New(), null, new
        {
            library_version = lib.Version,
            requested = requested.Count,
            added = added.Count,
            added_codes = added.Select(a => a.Code).ToList(),
            skipped = skipped.Select(s => new { code = s.Code, reason = s.Reason }).ToList(),
        }), ct);
        return new ClassLibraryAddResult(added, skipped);
    }

    /// <summary>Normalised class name to present (an active class has it) or retired (only a retired class has it).</summary>
    private async Task<Dictionary<string, string>> StatesAsync(CancellationToken ct)
    {
        var rows = await db.Set<AssetClass>().AsNoTracking().Select(c => new { c.NameNormalized, c.Status }).ToListAsync(ct);
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var r in rows)
        {
            var key = Normalise(r.NameNormalized);
            if (r.Status == "active" || !map.ContainsKey(key)) map[key] = r.Status == "active" ? ClassLibraryStates.Present : ClassLibraryStates.Retired;
        }

        return map;
    }

    private static string StateOf(Dictionary<string, string> states, LibraryEntry e) =>
        states.TryGetValue(Normalise(e.Name), out var s) ? s : ClassLibraryStates.Available;
}
