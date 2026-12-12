using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Catalog.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Catalog;

/// <summary>
/// Asset classes (AST-09, scr-ast-class-list / scr-ast-class-form): the library ships empty; a class carries a parent
/// class (no cycles: checked here, ctrg_asset_class_no_cycle is the backstop), default fields (custom fields that apply
/// to assets of the class, with a default value and a required flag), a naming convention (AST-06), a default
/// criticality level (AST-10) and a downtime cost rate (AST-29). A class is retired, never deleted: it stays on the
/// assets that use it and cannot be chosen for new ones. Every change is audited in the same unit of work.
/// </summary>
public sealed partial class AssetClassService(
    AppDbContext db, IAuditWriter audit, RuleLookup rules, CriticalityService criticality, DowntimeRateService rates, NamingConventionService naming)
    : IAssetClassCatalog
{
    /// <summary>Server sort (UX1 contract E): name, naming convention and status; default name ascending.</summary>
    private static readonly SortMap<AssetClass> ListSorts = SortMap<AssetClass>.By(c => c.Id)
        .Key("name", c => c.NameNormalized).Key("namingConvention", c => c.NamingConvention).Key("status", c => c.Status);

    public Task<AssetClassPage> ListAsync(string? search, string? status, int page, int pageSize, CancellationToken ct = default) =>
        ListAsync(search, status, page, pageSize, SortRequest.None, ct);

    public async Task<AssetClassPage> ListAsync(string? search, string? status, int page, int pageSize, SortRequest? sort, CancellationToken ct = default)
    {
        var max = await rules.IntAsync(RuleSets.Operational, "page.max_size", ct);
        pageSize = Math.Clamp(pageSize <= 0 ? 25 : pageSize, 1, max);
        page = Math.Max(page, 1);
        var q = db.Set<AssetClass>().AsQueryable();
        if (status is "active" or "retired") q = q.Where(c => c.Status == status);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var words = Words().Matches(search).Select(m => m.Value.ToLowerInvariant()).Take(8).ToList();
            if (words.Count == 0) return new AssetClassPage([], 0, page, pageSize);
            var query = string.Join(" & ", words.Select(w => w + ":*"));
            q = q.Where(c => c.SearchVector.Matches(EF.Functions.ToTsQuery("simple", query)));
        }

        var total = await q.CountAsync(ct);
        var ordered = ListSorts.Apply(q, sort) ?? q.OrderBy(c => c.NameNormalized).ThenBy(c => c.Id);
        var pageIds = await ordered.Skip((page - 1) * pageSize).Take(pageSize).Select(c => c.Id).ToListAsync(ct);
        var rows = (await (from c in db.Set<AssetClass>()
                          where pageIds.Contains(c.Id)
                          join p in db.Set<AssetClass>() on c.ParentClassId equals p.Id into ps
                          from p in ps.DefaultIfEmpty()
                          join l in db.Set<CriticalityLevel>() on c.DefaultCriticalityLevelId equals l.Id into ls
                          from l in ls.DefaultIfEmpty()
                          select new
                          {
                              c.Id, c.Name, Parent = p != null ? p.Name : null, c.NamingConvention, Level = l != null ? l.Label : null, c.Status,
                              Assets = db.Set<Asset>().Count(a => a.AssetClassId == c.Id),
                          }).ToListAsync(ct)).OrderBy(r => pageIds.IndexOf(r.Id)).ToList();
        var items = new List<AssetClassRow>();
        foreach (var r in rows)
        {
            var rate = await rates.ClassRateAsync(r.Id, null, ct);
            items.Add(new AssetClassRow(r.Id, r.Name, r.Parent, r.NamingConvention, r.Level, rate?.RatePerHour, r.Status, r.Assets));
        }

        return new AssetClassPage(items, total, page, pageSize);
    }

    public async Task<AssetClassDetail> GetAsync(Guid id, CancellationToken ct = default) =>
        await DetailAsync(await LoadAsync(id, ct), ct);

    /// <summary>
    /// Creates a class. Run 7 R3 ONB-R7-2 (RB-9): <paramref name="source"/> names where the class came from when it is not the class form
    /// (the starter class library); the create audit then carries <c>source</c> and the library entry code. Everything else is the same path.
    /// </summary>
    public async Task<AssetClassDetail> CreateAsync(SaveAssetClass req, CancellationToken ct = default, AssetClassSource? source = null)
    {
        var id = Ids.New();
        var v = await ValidateAsync(req, id, true, ct);
        var cls = new AssetClass
        {
            Id = id, Name = v.Name, Description = v.Description, ParentClassId = req.ParentClassId, NamingConvention = v.Naming,
            DefaultCriticalityLevelId = req.DefaultCriticalityLevelId, Status = "active", IsPortable = req.IsPortable ?? false,
        };
        db.Add(cls);
        foreach (var f in v.Fields) db.Add(new ClassDefaultField { Id = Ids.New(), AssetClassId = id, CustomFieldDefinitionId = f.FieldId, DefaultValue = f.Json, RequiredForClass = f.Required });
        await db.SaveChangesAsync(ct);
        var fields = v.Fields.Select(f => new { f.FieldId, f.Json, f.Required }).ToList();
        object created = source is null
            ? new
            {
                name = cls.Name, description = cls.Description, parent_class_id = cls.ParentClassId, naming_convention = cls.NamingConvention,
                default_criticality_level_id = cls.DefaultCriticalityLevelId, default_fields = fields, is_portable = cls.IsPortable,
            }
            : new
            {
                name = cls.Name, description = cls.Description, parent_class_id = cls.ParentClassId, naming_convention = cls.NamingConvention,
                default_criticality_level_id = cls.DefaultCriticalityLevelId, default_fields = fields, is_portable = cls.IsPortable,
                source = source.Kind, library_code = source.Code,
            };
        await audit.WriteAsync(new AuditEntry("asset_class.created", "asset_class", id, null, created, v.Note), ct);
        await rates.SetClassRateAsync(id, req.DowntimeRatePerHour, v.Note, ct);
        return await DetailAsync(cls, ct);
    }

    public async Task<AssetClassDetail> UpdateAsync(Guid id, SaveAssetClass req, CancellationToken ct = default)
    {
        var cls = await LoadAsync(id, ct);
        if (req.RowVersion != cls.RowVersion) throw new ConcurrencyException();
        if (cls.Status == "retired") throw new ConflictException("This class is retired and read only.");
        var v = await ValidateAsync(req, id, false, ct);

        var current = await db.Set<ClassDefaultField>().Where(f => f.AssetClassId == id).ToListAsync(ct);
        var old = new Dictionary<string, object?>
        {
            ["name"] = cls.Name, ["description"] = cls.Description, ["parent_class_id"] = cls.ParentClassId, ["naming_convention"] = cls.NamingConvention,
            ["default_criticality_level_id"] = cls.DefaultCriticalityLevelId,
            ["default_fields"] = FieldsText(current.Select(f => (f.CustomFieldDefinitionId, f.DefaultValue, f.RequiredForClass))),
            ["is_portable"] = cls.IsPortable,
        };
        // Run 2 AST-30 (custody spec 4.6): the portable flag cannot be cleared while assets of the class are checked out
        if (req.IsPortable == false && cls.IsPortable
            && await (from r in db.Set<CustodyRecord>() join a in db.Set<Asset>() on r.AssetId equals a.Id where a.AssetClassId == id && r.Status == "out" select r.Id).AnyAsync(ct))
        {
            throw new CodedException(409, "class_has_open_custody", "Assets of this class are checked out. Check them in before the class stops being portable.");
        }

        if (req.IsPortable is { } portable) cls.IsPortable = portable;
        cls.Name = v.Name;
        cls.Description = v.Description;
        cls.ParentClassId = req.ParentClassId;
        cls.NamingConvention = v.Naming;
        cls.DefaultCriticalityLevelId = req.DefaultCriticalityLevelId;
        foreach (var gone in current.Where(c => v.Fields.All(f => f.FieldId != c.CustomFieldDefinitionId))) db.Remove(gone);
        foreach (var f in v.Fields)
        {
            var existing = current.SingleOrDefault(c => c.CustomFieldDefinitionId == f.FieldId);
            if (existing is null)
            {
                db.Add(new ClassDefaultField { Id = Ids.New(), AssetClassId = id, CustomFieldDefinitionId = f.FieldId, DefaultValue = f.Json, RequiredForClass = f.Required });
            }
            else
            {
                existing.DefaultValue = f.Json;
                existing.RequiredForClass = f.Required;
            }
        }

        var now = new Dictionary<string, object?>
        {
            ["name"] = cls.Name, ["description"] = cls.Description, ["parent_class_id"] = cls.ParentClassId, ["naming_convention"] = cls.NamingConvention,
            ["default_criticality_level_id"] = cls.DefaultCriticalityLevelId, ["default_fields"] = FieldsText(v.Fields.Select(f => (f.FieldId, f.Json, f.Required))),
            ["is_portable"] = cls.IsPortable,
        };
        var changed = old.Keys.Where(k => !Equals(old[k], now[k])).ToList();
        if (changed.Count > 0)
        {
            db.Entry(cls).State = EntityState.Modified; // the class row version guards its default fields as well
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync(new AuditEntry("asset_class.updated", "asset_class", id, changed.ToDictionary(k => k, k => old[k]),
                changed.ToDictionary(k => k, k => now[k]), v.Note), ct);
        }

        await rates.SetClassRateAsync(id, req.DowntimeRatePerHour, v.Note, ct);
        return await DetailAsync(cls, ct);
    }

    /// <summary>AST-09 AC4: retire, never delete. Existing assets keep the class; it cannot be chosen for new assets.</summary>
    public async Task<AssetClassDetail> RetireAsync(Guid id, RetireAssetClass req, CancellationToken ct = default)
    {
        var cls = await LoadAsync(id, ct);
        if (req.RowVersion != cls.RowVersion) throw new ConcurrencyException();
        var reason = (req.Reason ?? string.Empty).Trim();
        if (reason.Length == 0) throw new ValidationException("reason", "Give a reason.");
        if (reason.Length > 500) throw new ValidationException("reason", "Keep the reason to 500 characters.");
        if (cls.Status == "retired") throw new ConflictException("This class is already retired.");
        cls.Status = "retired";
        await db.SaveChangesAsync(ct);
        var inUse = await db.Set<Asset>().CountAsync(a => a.AssetClassId == id, ct);
        await audit.WriteAsync(new AuditEntry("asset_class.retired", "asset_class", id, new { status = "active" }, new { status = "retired", assets_keeping_class = inUse }, reason), ct);
        return await DetailAsync(cls, ct);
    }

    public async Task<NamingPlaceholders> PlaceholdersAsync(CancellationToken ct = default) =>
        new([.. NamingPattern.Fixed.Select(f => "{" + f + "}"), "{nn}", .. (await naming.NodeTypeKeysAsync(ct)).Where(k => !NamingPattern.Fixed.Contains(k)).Select(k => "{" + k + "}")]);

    /// <summary>Asset custom fields offered as class defaults: organization-wide ones and those of this class.</summary>
    public async Task<IReadOnlyList<ClassFieldOption>> FieldOptionsAsync(Guid? classId, CancellationToken ct = default) =>
        (await db.Set<CustomFieldDefinition>().Where(d => d.AppliesTo == "asset" && (d.AssetClassId == null || d.AssetClassId == classId))
            .OrderBy(d => d.SortOrder).ThenBy(d => d.Label).ToListAsync(ct))
        .Select(d => new ClassFieldOption(d.Id, d.Label, d.DataKind, Choices(d.Choices), d.AssetClassId, d.Active)).ToList();

    // ---------------------------------------------------------------- IAssetClassCatalog

    public async Task<AssetClassDefaults?> FindAsync(Guid classId, CancellationToken ct = default)
    {
        var cls = await db.Set<AssetClass>().SingleOrDefaultAsync(c => c.Id == classId, ct);
        if (cls is null) return null;
        var fields = await FieldViewsAsync(classId, ct);
        return new AssetClassDefaults(cls.Id, cls.Name, cls.Status, cls.ParentClassId, cls.NamingConvention, cls.DefaultCriticalityLevelId,
            fields.Select(f => new ClassDefaultFieldRef(f.View.CustomFieldDefinitionId, f.View.Label, f.View.DataKind, f.Json, f.View.DefaultValue, f.View.Required)).ToList());
    }

    public async Task<AssetClassDefaults> RequireSelectableAsync(Guid classId, string field = "assetClassId", CancellationToken ct = default)
    {
        var cls = await FindAsync(classId, ct) ?? throw new ValidationException(field, "Choose an asset class from the list.");
        if (cls.Status != "active") throw new ValidationException(field, $"Asset class {cls.Name} is retired and cannot be chosen for new assets.");
        return cls;
    }

    public async Task<IReadOnlyList<AssetClassOption>> ListSelectableAsync(CancellationToken ct = default) =>
        await db.Set<AssetClass>().Where(c => c.Status == "active").OrderBy(c => c.NameNormalized)
            .Select(c => new AssetClassOption(c.Id, c.Name, c.ParentClassId, c.NamingConvention, c.DefaultCriticalityLevelId)).ToListAsync(ct);

    // ---------------------------------------------------------------- helpers

    private async Task<AssetClass> LoadAsync(Guid id, CancellationToken ct) =>
        await db.Set<AssetClass>().SingleOrDefaultAsync(c => c.Id == id, ct) ?? throw new NotFoundException("Asset class");

    private async Task<AssetClassDetail> DetailAsync(AssetClass c, CancellationToken ct)
    {
        var parent = c.ParentClassId is { } pid ? await db.Set<AssetClass>().Where(x => x.Id == pid).Select(x => x.Name).SingleOrDefaultAsync(ct) : null;
        var level = c.DefaultCriticalityLevelId is { } lid ? await criticality.FindAsync(lid, ct) : null;
        var fields = await FieldViewsAsync(c.Id, ct);
        var updatedBy = await db.Set<AppUser>().Where(u => u.Id == c.UpdatedBy).Select(u => u.FullName).SingleOrDefaultAsync(ct);
        var retired = c.Status == "retired";
        return new AssetClassDetail(c.Id, c.Name, c.Description, c.ParentClassId, parent, c.NamingConvention, c.DefaultCriticalityLevelId, level?.Label, level?.ConsequenceText,
            await rates.ClassRateAsync(c.Id, null, ct), await rates.ClassRateHistoryAsync(c.Id, ct), fields.Select(f => f.View).ToList(), c.Status,
            await db.Set<Asset>().CountAsync(a => a.AssetClassId == c.Id, ct), c.RowVersion, c.UpdatedAt, updatedBy,
            retired ? c.UpdatedAt : null, retired ? updatedBy : null, c.IsPortable);
    }

    private async Task<List<(ClassDefaultFieldView View, string? Json)>> FieldViewsAsync(Guid classId, CancellationToken ct)
    {
        var rows = await (from f in db.Set<ClassDefaultField>()
                          join d in db.Set<CustomFieldDefinition>() on f.CustomFieldDefinitionId equals d.Id
                          where f.AssetClassId == classId
                          orderby d.SortOrder, d.Label
                          select new { f, d }).ToListAsync(ct);
        return rows.Select(r => (new ClassDefaultFieldView(r.f.Id, r.d.Id, r.d.Label, r.d.DataKind, Choices(r.d.Choices), DisplayValue(r.f.DefaultValue), r.f.RequiredForClass), r.f.DefaultValue)).ToList();
    }

    private sealed record ValidField(Guid FieldId, string? Json, bool Required);

    private sealed record Valid(string Name, string? Description, string? Naming, List<ValidField> Fields, string? Note);

    private async Task<Valid> ValidateAsync(SaveAssetClass req, Guid self, bool isNew, CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        var name = (req.Name ?? string.Empty).Trim();
        if (name.Length == 0) errors["name"] = ["Name is required."];
        else if (name.Length > 150) errors["name"] = ["Keep the name to 150 characters."];
        var description = string.IsNullOrWhiteSpace(req.Description) ? null : req.Description.Trim();
        if (description is { Length: > 1000 }) errors["description"] = ["Keep the description to 1000 characters."];
        var pattern = string.IsNullOrWhiteSpace(req.NamingConvention) ? null : req.NamingConvention.Trim();
        if (pattern is { Length: > 200 }) errors["namingConvention"] = ["Keep the naming convention to 200 characters."];
        else if (pattern is not null && NamingPattern.Parse(pattern, await naming.NodeTypeKeysAsync(ct)).Error is { } namingError) errors["namingConvention"] = [namingError];
        if (req.DowntimeRatePerHour is { } rate)
        {
            if (rate < 0) errors["downtimeRatePerHour"] = ["The downtime cost rate cannot be negative."];
            else if (rate > 9_999_999_999.99m) errors["downtimeRatePerHour"] = ["The downtime cost rate is too large."];
            else if (decimal.Round(rate, 2) != rate) errors["downtimeRatePerHour"] = ["Use at most two decimal places, for example 120.00."];
        }

        var note = req.Note?.Trim();
        if (note is { Length: > 500 }) errors["note"] = ["Keep the note to 500 characters."];
        if (string.IsNullOrEmpty(note)) note = null;

        if (name.Length is > 0 and <= 150)
        {
            var lower = name.ToLowerInvariant();
            if (await db.Set<AssetClass>().AnyAsync(c => c.NameNormalized == lower && c.Id != self, ct)) errors["name"] = ["A class with this name already exists."];
        }

        if (req.ParentClassId is { } parentId)
        {
            var parent = await db.Set<AssetClass>().Where(c => c.Id == parentId).Select(c => new { c.Id, c.Status }).SingleOrDefaultAsync(ct);
            if (parent is null) errors["parentClassId"] = ["Choose a parent class from the list."];
            else if (parentId == self || (!isNew && await IsDescendantAsync(parentId, self, ct))) errors["parentClassId"] = ["A class cannot be placed under itself or one of its own subclasses."];
            else if (parent.Status != "active")
            {
                var unchanged = !isNew && await db.Set<AssetClass>().AnyAsync(c => c.Id == self && c.ParentClassId == parentId, ct);
                if (!unchanged) errors["parentClassId"] = ["The parent class is retired. Choose an active class."];
            }
        }

        if (req.DefaultCriticalityLevelId is { } levelId)
        {
            var level = await criticality.FindAsync(levelId, ct);
            var unchanged = !isNew && await db.Set<AssetClass>().AnyAsync(c => c.Id == self && c.DefaultCriticalityLevelId == levelId, ct);
            if (level is null) errors["defaultCriticalityLevelId"] = ["Choose a criticality level from the list."];
            else if (!level.Active && !unchanged) errors["defaultCriticalityLevelId"] = [$"Criticality level {level.Label} is inactive. Choose an active level."];
        }

        var fields = new List<ValidField>();
        var requested = req.DefaultFields ?? [];
        if (requested.Select(f => f.CustomFieldDefinitionId).Distinct().Count() != requested.Count) errors["defaultFields"] = ["Each field can be added once."];
        var ids = requested.Select(f => f.CustomFieldDefinitionId).ToList();
        var defs = await db.Set<CustomFieldDefinition>().Where(d => ids.Contains(d.Id)).ToDictionaryAsync(d => d.Id, ct);
        var existing = isNew ? [] : await db.Set<ClassDefaultField>().Where(f => f.AssetClassId == self).Select(f => f.CustomFieldDefinitionId).ToListAsync(ct);
        for (var i = 0; i < requested.Count; i++)
        {
            var f = requested[i];
            var key = $"defaultFields[{i}]";
            if (!defs.TryGetValue(f.CustomFieldDefinitionId, out var d) || d.AppliesTo != "asset" || (d.AssetClassId is { } owner && owner != self))
            {
                errors[key] = ["Choose an asset custom field from the list."];
                continue;
            }

            if (!d.Active && !existing.Contains(d.Id))
            {
                errors[key] = [$"Custom field {d.Label} is inactive."];
                continue;
            }

            var (json, error) = ToJson(d, f.DefaultValue);
            if (error is not null)
            {
                errors[key] = [error];
                continue;
            }

            fields.Add(new ValidField(d.Id, json, f.Required));
        }

        if (errors.Count > 0) throw new ValidationException(errors);
        return new Valid(name, description, pattern, fields, note);
    }

    /// <summary>True when <paramref name="candidate"/> sits below <paramref name="classId"/> in the class tree.</summary>
    private async Task<bool> IsDescendantAsync(Guid candidate, Guid classId, CancellationToken ct)
    {
        var seen = new HashSet<Guid>();
        Guid? current = candidate;
        while (current is { } c && seen.Add(c))
        {
            if (c == classId) return true;
            current = await db.Set<AssetClass>().Where(x => x.Id == c).Select(x => x.ParentClassId).SingleOrDefaultAsync(ct);
        }

        return false;
    }

    /// <summary>A default value typed by the field's data kind, stored as JSON; blank means no default.</summary>
    public static (string? Json, string? Error) ToJson(CustomFieldDefinition d, string? raw)
    {
        var v = raw?.Trim();
        if (string.IsNullOrEmpty(v)) return (null, null);
        switch (d.DataKind)
        {
            case "number":
                return decimal.TryParse(v, NumberStyles.Number, CultureInfo.InvariantCulture, out var n)
                    ? (JsonSerializer.Serialize(n), null) : (null, $"{d.Label}: enter a number, for example 12.5.");
            case "date":
                return DateOnly.TryParseExact(v, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
                    ? (JsonSerializer.Serialize(date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)), null) : (null, $"{d.Label}: enter a date as YYYY-MM-DD.");
            case "boolean":
                return v.ToLowerInvariant() switch
                {
                    "true" or "yes" => ("true", null),
                    "false" or "no" => ("false", null),
                    _ => (null, $"{d.Label}: choose yes or no."),
                };
            case "choice":
                var choices = Choices(d.Choices) ?? [];
                return choices.Contains(v, StringComparer.Ordinal) ? (JsonSerializer.Serialize(v), null) : (null, $"{d.Label}: choose one of the listed values.");
            default:
                return v.Length > 1000 ? (null, $"{d.Label}: keep the default to 1000 characters.") : (JsonSerializer.Serialize(v), null);
        }
    }

    public static string? DisplayValue(string? json)
    {
        if (json is null) return null;
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.ValueKind switch
        {
            JsonValueKind.String => doc.RootElement.GetString(),
            JsonValueKind.True => "yes",
            JsonValueKind.False => "no",
            _ => doc.RootElement.GetRawText(),
        };
    }

    private static IReadOnlyList<string>? Choices(string? json) => json is null ? null : JsonSerializer.Deserialize<List<string>>(json);

    private static string FieldsText(IEnumerable<(Guid Id, string? Json, bool Required)> fields) =>
        string.Join("; ", fields.OrderBy(f => f.Id).Select(f => $"{f.Id}={f.Json ?? "null"}{(f.Required ? " required" : string.Empty)}"));

    [GeneratedRegex(@"[\p{L}\p{N}]+")]
    private static partial Regex Words();
}
