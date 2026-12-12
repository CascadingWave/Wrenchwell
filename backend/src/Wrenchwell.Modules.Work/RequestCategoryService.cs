using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Work;

/// <summary>The stored shape of a category form version (request_category_version.fields, a jsonb array; camelCase keys).</summary>
internal static partial class CategoryFields
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private sealed record Stored(string Key, string Label, string Type, bool Required, List<string>? Options, bool VisibleToAnonymous);

    public static List<CategoryFieldDef> Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        var stored = JsonSerializer.Deserialize<List<Stored>>(json, Json) ?? [];
        return [.. stored.Select(s => new CategoryFieldDef(s.Key, s.Label, s.Type, s.Required, s.Options ?? [], s.VisibleToAnonymous))];
    }

    public static string Serialize(IEnumerable<CategoryFieldDef> fields) =>
        JsonSerializer.Serialize(fields.Select(f => new Stored(f.Key, f.Label, f.Type, f.Required, [.. f.Options ?? []], f.VisibleToAnonymous)).ToList(), Json);

    public static CategoryFieldView View(CategoryFieldDef f) => new(f.Key, f.Label, f.Type, f.Required, f.Options ?? [], f.VisibleToAnonymous);

    public static List<CategoryFieldView> Views(IEnumerable<CategoryFieldDef> fields) => [.. fields.Select(View)];

    [GeneratedRegex("^[a-z][a-z0-9_]{0,49}$")]
    public static partial Regex KeyPattern();
}

/// <summary>
/// Request categories with versioned forms (Run 3 R2b: WRQ-11; fork F33; Functional Spec Requests v1 sections 4.1, 14 and 15
/// scr-wrq-category-list / -form). A category and its version 1 are written in one SaveChanges, and a new version together
/// with the move of current_version (the deferred key fk_request_category_current_version is checked at commit). A stored
/// version is never changed (tg_reject_update): changing the fields writes the next version, and requests keep the version
/// they were captured under. "Other" (system code other) cannot be retired (409 category_system). Every change and its audit
/// event share the request's transaction. Requests use <see cref="ResolveForSubmitAsync"/> to validate and capture values.
/// </summary>
public sealed class RequestCategoryService(AppDbContext db, IAuditWriter audit, ILogger<RequestCategoryService> log)
{
    private const string Entity = "Request category";
    private const int NameMax = 100;
    private const int LabelMax = 200;
    private const int OptionMax = 100;
    private const int NoteMax = 500;
    private const int SortStep = 10;

    /// <summary>A pick question offers a real choice (form design, not a regulatory number).</summary>
    private const int PickOptionsMin = 2;

    // ------------------------------------------------------------------------------------------------ reads

    public async Task<IReadOnlyList<RequestCategoryView>> ListAsync(CancellationToken ct = default)
    {
        var categories = await db.Set<RequestCategory>().AsNoTracking().OrderByDescending(c => c.Active).ThenBy(c => c.SortOrder).ThenBy(c => c.Name).ToListAsync(ct);
        var current = await CurrentFieldsAsync(categories, ct);
        var teams = await TeamNamesAsync(categories.Where(c => c.DefaultTeamId != null).Select(c => c.DefaultTeamId!.Value), ct);
        return [.. categories.Select(c => View(c, current.GetValueOrDefault(c.Id) ?? [], teams, null))];
    }

    public async Task<RequestCategoryView> GetAsync(Guid id, CancellationToken ct = default)
    {
        var c = await db.Set<RequestCategory>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException(Entity);
        return await DetailAsync(c, ct);
    }

    private async Task<RequestCategoryView> DetailAsync(RequestCategory c, CancellationToken ct)
    {
        var versions = await db.Set<RequestCategoryVersion>().AsNoTracking().Where(v => v.CategoryId == c.Id).OrderByDescending(v => v.Version).ToListAsync(ct);
        var userIds = versions.Select(v => v.CreatedBy).Distinct().ToList();
        var names = await db.Set<AppUser>().AsNoTracking().Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        var teams = await TeamNamesAsync(c.DefaultTeamId is { } t ? new[] { t } : Array.Empty<Guid>(), ct);
        var current = versions.FirstOrDefault(v => v.Version == c.CurrentVersion);
        var history = versions.Select(v => new CategoryVersionView(v.Version, v.Note, v.CreatedAt, names.GetValueOrDefault(v.CreatedBy), CategoryFields.Views(CategoryFields.Parse(v.Fields)))).ToList();
        return View(c, CategoryFields.Parse(current?.Fields), teams, history);
    }

    private static RequestCategoryView View(RequestCategory c, IReadOnlyList<CategoryFieldDef> fields, IReadOnlyDictionary<Guid, string> teams, IReadOnlyList<CategoryVersionView>? versions) =>
        new(c.Id, c.Name, c.SystemCode, c.Active, c.DefaultTeamId, c.DefaultTeamId is { } t ? teams.GetValueOrDefault(t) : null, c.SortOrder, c.CurrentVersion,
            CategoryFields.Views(fields), c.UpdatedAt, c.RowVersion, versions)
        {
            SetsSafetyFlag = c.SetsSafetyFlag, UrgencyFloor = c.UrgencyFloor, PackItemCode = c.PackItemCode,
        };

    /// <summary>Run 13b R3 (HCF-46): the floor of a save: null keeps, "" clears, else low, normal or urgent (422 urgencyFloor).</summary>
    private static string? CheckFloor(string? floor, string? stored, Dictionary<string, string[]> errors)
    {
        if (floor is null) return stored;
        var f = floor.Trim();
        if (f.Length == 0) return null;
        if (RequestUrgencyFloor.Order.Contains(f, StringComparer.Ordinal)) return f;
        errors["urgencyFloor"] = ["Choose low, normal or urgent, or no floor."];
        return stored;
    }

    /// <summary>
    /// Run 13b R3 (HR21, HCF-46-AC4): a pack's request category, provisioned once per organization by its pack item code (M262 unique): an
    /// existing one is left exactly as the organization keeps it (a rename or a retire is kept; never reactivated). A name already taken by an
    /// active category of the organization gets the pack's name with " (pack)" (F1551). Version 1 has the pack's fields (none ship). Audited.
    /// </summary>
    internal async Task<bool> ProvisionPackAsync(string packItemCode, string name, bool setsSafetyFlag, string? urgencyFloor, CancellationToken ct)
    {
        if (await db.Set<RequestCategory>().AnyAsync(x => x.PackItemCode == packItemCode, ct)) return false;
        var clean = name.Trim();
        if (clean.Length > NameMax) clean = clean[..NameMax];
        // review fix (FX3-8): the first free name: "<name>", then "<name> (pack)", then "<name> (pack 2)" and so on (the unique active name index)
        var baseName = clean.Length > NameMax - 10 ? clean[..(NameMax - 10)] : clean;
        for (var n = 1; await db.Set<RequestCategory>().AnyAsync(x => x.Active && x.Name.ToLower() == clean.ToLower(), ct); n++)
            clean = n == 1 ? baseName + " (pack)" : $"{baseName} (pack {n})";
        var floor = RequestUrgencyFloor.Order.Contains(urgencyFloor ?? string.Empty, StringComparer.Ordinal) ? urgencyFloor : null;
        var sort = (await db.Set<RequestCategory>().MaxAsync(x => (int?)x.SortOrder, ct) ?? 0) + SortStep;
        var c = new RequestCategory
        {
            Id = Ids.New(), Name = clean, SystemCode = null, Active = true, SortOrder = sort, CurrentVersion = 1, SetsSafetyFlag = setsSafetyFlag, UrgencyFloor = floor,
            PackItemCode = packItemCode,
        };
        db.Add(c);
        db.Add(new RequestCategoryVersion { Id = Ids.New(), CategoryId = c.Id, Version = 1, Fields = CategoryFields.Serialize([]), Note = "Provisioned by the pack" });
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(RequestEvents.CategoryCreated, RequestEntityTypes.Category, c.Id, null,
            new { name = c.Name, active = c.Active, sort_order = c.SortOrder, version = 1, fields = Array.Empty<string>(), pack_item_code = packItemCode,
                  sets_safety_flag = setsSafetyFlag, urgency_floor = floor }, "Provisioned by the pack"), ct);
        return true;
    }

    private async Task<Dictionary<Guid, List<CategoryFieldDef>>> CurrentFieldsAsync(IReadOnlyList<RequestCategory> categories, CancellationToken ct)
    {
        var ids = categories.Select(c => c.Id).ToList();
        var rows = await db.Set<RequestCategoryVersion>().AsNoTracking().Where(v => ids.Contains(v.CategoryId)).Select(v => new { v.CategoryId, v.Version, v.Fields }).ToListAsync(ct);
        var currentOf = categories.ToDictionary(c => c.Id, c => c.CurrentVersion);
        return rows.Where(r => currentOf.GetValueOrDefault(r.CategoryId) == r.Version).ToDictionary(r => r.CategoryId, r => CategoryFields.Parse(r.Fields));
    }

    private async Task<Dictionary<Guid, string>> TeamNamesAsync(IEnumerable<Guid> teamIds, CancellationToken ct)
    {
        var ids = teamIds.Distinct().ToList();
        if (ids.Count == 0) return [];
        return await db.Set<Team>().AsNoTracking().Where(t => ids.Contains(t.Id)).ToDictionaryAsync(t => t.Id, t => t.Name, ct);
    }

    /// <summary>
    /// The active categories with their current form for the request forms, ordered for display. On the public form only the
    /// fields visible to anonymous people are served (WRQ-11-AC3).
    /// </summary>
    public async Task<IReadOnlyList<LookupCategory>> ActiveForFormsAsync(bool anonymous, CancellationToken ct = default)
    {
        var categories = await db.Set<RequestCategory>().AsNoTracking().Where(c => c.Active).OrderBy(c => c.SortOrder).ThenBy(c => c.Name).ToListAsync(ct);
        var current = await CurrentFieldsAsync(categories, ct);
        return [.. categories.Select(c =>
        {
            var fields = current.GetValueOrDefault(c.Id) ?? [];
            return new LookupCategory(c.Id, c.Name, c.CurrentVersion, CategoryFields.Views(anonymous ? fields.Where(f => f.VisibleToAnonymous) : fields));
        })];
    }

    /// <summary>The fields of one stored version of a category (empty when the version is unknown).</summary>
    internal async Task<List<CategoryFieldDef>> FieldsOfAsync(Guid categoryId, int version, CancellationToken ct) =>
        CategoryFields.Parse(await db.Set<RequestCategoryVersion>().AsNoTracking().Where(v => v.CategoryId == categoryId && v.Version == version)
            .Select(v => v.Fields).SingleOrDefaultAsync(ct));

    // ------------------------------------------------------------------------------------------------ submit (WRQ-11 AC1-AC4)

    /// <summary>A request's category as captured at submit: the category, the version validated against and the stored values (jsonb object).</summary>
    public sealed record Captured(Guid? CategoryId, int? Version, string CustomValues)
    {
        /// <summary>Run 13b R3 (HCF-46): the category's safety flag, urgency floor and pack item code.</summary>
        public bool SetsSafetyFlag { get; init; }

        public string? UrgencyFloor { get; init; }

        public string? PackItemCode { get; init; }
    }

    /// <summary>
    /// Validates the category and its values of a new request against the category's current version (spec 4.1, F33) and
    /// returns what to store. No category: nothing captured (values without a category are refused). An unknown category (or
    /// another organization's, invisible under row-level security) is a field error; a retired one 422 category_retired;
    /// missing required answers 422 category_field_required and wrong values 422 category_field_invalid, keyed by field.
    /// </summary>
    public async Task<Captured> ResolveForSubmitAsync(Guid? categoryId, JsonObject? values, bool anonymous, CancellationToken ct = default)
    {
        if (categoryId is not { } id)
        {
            if (values is { Count: > 0 }) throw new ValidationException("customValues", "Choose a category before answering its questions.");
            return new Captured(null, null, "{}");
        }

        var c = await db.Set<RequestCategory>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct)
                ?? throw new ValidationException("categoryId", "Choose a category from the list.");
        var fields = await FieldsOfAsync(c.Id, c.CurrentVersion, ct);
        var check = CategoryFormValidator.Validate(c.Active, fields, values, anonymous);
        if (!check.Ok)
        {
            var message = check.Code switch
            {
                CategoryFormValidator.Retired => "This category is no longer in use. Choose another category.",
                CategoryFormValidator.FieldRequired => "Answer the required questions of the category: " + string.Join(", ", check.Errors.Keys) + ".",
                _ => "Check the answers to the category's questions: " + string.Join(", ", check.Errors.Keys) + ".",
            };
            throw new CodedException(422, check.Code!, message, new Dictionary<string, object?>
            {
                ["errors"] = check.Errors.ToDictionary(e => $"customValues.{e.Key}", e => new[] { e.Value }),
                ["fields"] = check.Errors.Keys.ToArray(),
            });
        }

        return new Captured(c.Id, c.CurrentVersion, CategoryFormValidator.Captured(fields, values, anonymous).ToJsonString())
        {
            SetsSafetyFlag = c.SetsSafetyFlag, UrgencyFloor = c.UrgencyFloor, PackItemCode = c.PackItemCode,
        };
    }

    // ------------------------------------------------------------------------------------------------ administration (scr-wrq-category-form)

    public async Task<RequestCategoryView> CreateAsync(SaveRequestCategory req, CancellationToken ct = default)
    {
        var errors = new Dictionary<string, string[]>();
        var name = CheckName(req.Name, errors);
        var fields = CheckFields(req.Fields, errors);
        var note = CheckNote(req.Note, errors);
        if (req.SortOrder is < 0) errors["sortOrder"] = ["The order cannot be negative."];
        var floor = CheckFloor(req.UrgencyFloor, null, errors); // Run 13b R3 (HCF-46)
        if (errors.Count > 0) throw new ValidationException(errors);
        await EnsureNameFreeAsync(name!, null, ct);
        await EnsureTeamAsync(req.DefaultTeamId, ct);

        var sort = req.SortOrder ?? ((await db.Set<RequestCategory>().MaxAsync(c => (int?)c.SortOrder, ct) ?? 0) + SortStep);
        var c = new RequestCategory
        {
            Id = Ids.New(), Name = name!, SystemCode = null, Active = true, DefaultTeamId = req.DefaultTeamId, SortOrder = sort, CurrentVersion = 1,
            SetsSafetyFlag = req.SetsSafetyFlag ?? false, UrgencyFloor = floor,
        };
        db.Add(c);
        db.Add(new RequestCategoryVersion { Id = Ids.New(), CategoryId = c.Id, Version = 1, Fields = CategoryFields.Serialize(fields), Note = note });
        await SaveAsync(ct);
        await audit.WriteAsync(new AuditEntry(RequestEvents.CategoryCreated, RequestEntityTypes.Category, c.Id, null,
            new { name = c.Name, active = c.Active, default_team_id = c.DefaultTeamId, sort_order = c.SortOrder, version = 1, fields = fields.Select(f => f.Key).ToArray() }, note), ct);
        log.LogInformation("Request category {CategoryId} created with {FieldCount} form field(s)", c.Id, fields.Count);
        return await DetailAsync(c, ct);
    }

    /// <summary>
    /// Changes a category. Name, default team, order and active change the category row (audited updated, or retired /
    /// activated for the active flag); a changed field list writes the next form version and moves the pointer (audited
    /// versioned). Nothing that is unchanged is written. "Other" cannot be made inactive (409 category_system).
    /// </summary>
    public async Task<RequestCategoryView> UpdateAsync(Guid id, SaveRequestCategory req, CancellationToken ct = default)
    {
        var c = await db.Set<RequestCategory>().SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException(Entity);
        if (req.RowVersion is not { } rv) throw new ValidationException("rowVersion", "The row version is required.");
        if (rv != c.RowVersion) throw new ConcurrencyException(await DetailAsync(c, ct));
        var active = req.Active ?? c.Active;
        if (c.SystemCode is not null && !active) throw SystemLocked();

        var errors = new Dictionary<string, string[]>();
        var name = CheckName(req.Name, errors);
        var fields = req.Fields is null ? null : CheckFields(req.Fields, errors);
        var note = CheckNote(req.Note, errors);
        if (req.SortOrder is < 0) errors["sortOrder"] = ["The order cannot be negative."];
        var floor = CheckFloor(req.UrgencyFloor, c.UrgencyFloor, errors); // Run 13b R3 (HCF-46)
        if (errors.Count > 0) throw new ValidationException(errors);
        if (active) await EnsureNameFreeAsync(name!, c.Id, ct);
        if (req.DefaultTeamId != c.DefaultTeamId) await EnsureTeamAsync(req.DefaultTeamId, ct);

        var before = new { name = c.Name, default_team_id = c.DefaultTeamId, sort_order = c.SortOrder, sets_safety_flag = c.SetsSafetyFlag, urgency_floor = c.UrgencyFloor };
        var wasActive = c.Active;
        c.Name = name!;
        c.DefaultTeamId = req.DefaultTeamId;
        c.SortOrder = req.SortOrder ?? c.SortOrder;
        c.Active = active;
        c.SetsSafetyFlag = req.SetsSafetyFlag ?? c.SetsSafetyFlag;
        c.UrgencyFloor = floor;
        var after = new { name = c.Name, default_team_id = c.DefaultTeamId, sort_order = c.SortOrder, sets_safety_flag = c.SetsSafetyFlag, urgency_floor = c.UrgencyFloor };
        var attributesChanged = !before.Equals(after);

        var oldVersion = c.CurrentVersion;
        List<CategoryFieldDef>? newFields = null;
        if (fields is not null)
        {
            var currentFields = await FieldsOfAsync(c.Id, c.CurrentVersion, ct);
            if (CategoryFields.Serialize(currentFields) != CategoryFields.Serialize(fields))
            {
                newFields = fields;
                c.CurrentVersion = await db.Set<RequestCategoryVersion>().Where(v => v.CategoryId == c.Id).MaxAsync(v => v.Version, ct) + 1;
                db.Add(new RequestCategoryVersion { Id = Ids.New(), CategoryId = c.Id, Version = c.CurrentVersion, Fields = CategoryFields.Serialize(fields), Note = note });
            }
        }

        if (!attributesChanged && newFields is null && wasActive == active) return await DetailAsync(c, ct);
        await SaveAsync(ct);
        if (attributesChanged) await audit.WriteAsync(new AuditEntry(RequestEvents.CategoryUpdated, RequestEntityTypes.Category, c.Id, before, after, note), ct);
        if (newFields is not null)
        {
            await audit.WriteAsync(new AuditEntry(RequestEvents.CategoryVersioned, RequestEntityTypes.Category, c.Id, new { version = oldVersion },
                new { version = c.CurrentVersion, fields = newFields.Select(f => new { f.Key, f.Label, f.Type, f.Required, f.VisibleToAnonymous }).ToArray() }, note), ct);
        }

        if (wasActive != active)
        {
            await audit.WriteAsync(new AuditEntry(active ? RequestEvents.CategoryActivated : RequestEvents.CategoryRetired, RequestEntityTypes.Category, c.Id,
                new { active = wasActive }, new { active }, note), ct);
        }

        return await DetailAsync(c, ct);
    }

    /// <summary>Retire (no delete): absent from new forms, kept on old requests (WRQ-11-AC2). "Other" answers 409 category_system.</summary>
    public Task<RequestCategoryView> RetireAsync(Guid id, CategoryActionBody req, CancellationToken ct = default) => SetActiveAsync(id, false, req, ct);

    public Task<RequestCategoryView> ActivateAsync(Guid id, CategoryActionBody req, CancellationToken ct = default) => SetActiveAsync(id, true, req, ct);

    private async Task<RequestCategoryView> SetActiveAsync(Guid id, bool active, CategoryActionBody req, CancellationToken ct)
    {
        var c = await db.Set<RequestCategory>().SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException(Entity);
        if (!active && c.SystemCode is not null) throw SystemLocked();
        if (req.RowVersion is { } rv && rv != c.RowVersion) throw new ConcurrencyException(await DetailAsync(c, ct));
        if (c.Active == active) return await DetailAsync(c, ct);
        var errors = new Dictionary<string, string[]>();
        var note = CheckNote(req.Note, errors);
        if (errors.Count > 0) throw new ValidationException(errors);
        if (active && await NameTakenAsync(c.Name, c.Id, ct))
        {
            throw new CodedException(409, RequestCodes.DuplicateCategory, "An active category already has this name. Rename one of them first.");
        }

        c.Active = active;
        await SaveAsync(ct);
        await audit.WriteAsync(new AuditEntry(active ? RequestEvents.CategoryActivated : RequestEvents.CategoryRetired, RequestEntityTypes.Category, c.Id,
            new { active = !active }, new { active, name = c.Name }, note), ct);
        return await DetailAsync(c, ct);
    }

    // ------------------------------------------------------------------------------------------------ checks

    private static CodedException SystemLocked() => new(409, RequestCodes.CategorySystem, "\"Other\" is a system category. It cannot be retired.");

    private static string? CheckName(string? value, Dictionary<string, string[]> errors)
    {
        var name = RequestRules.Clean(value);
        if (name is null) errors["name"] = ["Enter a name."];
        else if (name.Length > NameMax) errors["name"] = [$"Keep the name to {NameMax} characters."];
        return name;
    }

    private static string? CheckNote(string? value, Dictionary<string, string[]> errors)
    {
        var note = RequestRules.Clean(value);
        if (note is { Length: > NoteMax }) errors["note"] = [$"Keep the note to {NoteMax} characters."];
        return note;
    }

    /// <summary>The form fields (F33): key (lower case, digits and underscores, unique), label, one of the six types, pick options (at least two), booleans default off.</summary>
    private static List<CategoryFieldDef> CheckFields(IReadOnlyList<CategoryFieldInput>? input, Dictionary<string, string[]> errors)
    {
        var result = new List<CategoryFieldDef>();
        var keys = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < (input?.Count ?? 0); i++)
        {
            var f = input![i];
            var at = $"fields[{i}]";
            if (f is null)
            {
                errors[at] = ["Describe the field."];
                continue;
            }

            var key = RequestRules.Clean(f.Key);
            var label = RequestRules.Clean(f.Label);
            var type = RequestRules.Clean(f.Type);
            if (key is null || !CategoryFields.KeyPattern().IsMatch(key)) errors[$"{at}.key"] = ["Use a key of lower-case letters, digits and underscores, starting with a letter."];
            else if (!keys.Add(key)) errors[$"{at}.key"] = ["Each field needs its own key."];
            if (label is null) errors[$"{at}.label"] = ["Enter the question."];
            else if (label.Length > LabelMax) errors[$"{at}.label"] = [$"Keep the question to {LabelMax} characters."];
            if (type is null || !CategoryFormValidator.Types.Contains(type, StringComparer.Ordinal)) errors[$"{at}.type"] = ["Choose text, number, date, pick, checkbox or yes/no."];
            List<string> options = [];
            if (type == "pick")
            {
                options = [.. (f.Options ?? []).Select(o => o?.Trim() ?? string.Empty).Where(o => o.Length > 0).Distinct(StringComparer.Ordinal)];
                if (options.Count < PickOptionsMin) errors[$"{at}.options"] = ["Give at least two options."];
                else if (options.Any(o => o.Length > OptionMax)) errors[$"{at}.options"] = [$"Keep each option to {OptionMax} characters."];
            }

            result.Add(new CategoryFieldDef(key ?? string.Empty, label ?? string.Empty, type ?? string.Empty, f.Required ?? false, options, f.VisibleToAnonymous ?? false));
        }

        return result;
    }

    private Task<bool> NameTakenAsync(string name, Guid? except, CancellationToken ct)
    {
        var normalized = name.Trim().ToLower();
        return db.Set<RequestCategory>().AnyAsync(c => c.Active && c.Id != except && c.Name.Trim().ToLower() == normalized, ct);
    }

    private async Task EnsureNameFreeAsync(string name, Guid? except, CancellationToken ct)
    {
        if (await NameTakenAsync(name, except, ct)) throw new ValidationException("name", "An active category already has this name.");
    }

    private async Task EnsureTeamAsync(Guid? teamId, CancellationToken ct)
    {
        if (teamId is not { } t) return;
        var team = await db.Set<Team>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == t, ct) ?? throw new ValidationException("defaultTeamId", "Choose a team from the list.");
        if (team.Status != "active") throw new ValidationException("defaultTeamId", "This team is retired. Choose an active team.");
    }

    /// <summary>Saves; a unique violation that slipped past the checks (two administrators at once) answers 409 duplicate_category.</summary>
    private async Task SaveAsync(CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: "23505" })
        {
            throw new CodedException(409, RequestCodes.DuplicateCategory, "An active category already has this name.");
        }
    }
}
