using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Identity;

public sealed record PreferenceItem(string Key, JsonNode? Value, long Version);

public sealed record PreferenceList(IReadOnlyList<PreferenceItem> Items);

public sealed record PreferenceWrite(JsonElement Value, long? Version);

public sealed record RecentWrite(JsonElement Kind, JsonElement Id);

public sealed record RecentItem(string Kind, Guid Id, string Title, string? Meta);

public sealed record RecentList(IReadOnlyList<RecentItem> Items);

/// <summary>
/// The per-person preferences store (UX1, UI Standard v2 rule 9.12; app.person_preference, M025): menu groups, the narrow
/// menu, favorites, view options, saved filters per list and recent items. A person reads and changes only their own
/// rows: the person id comes from the session only, and row-level security matches org_id and app.user_id, so not even
/// an administrator can read another person's preferences. Every write is audited as preference.changed with the key
/// only (fork F19: no values, so the audit trail never shows another person's settings), except saved filters whose
/// names are recorded (never their filter values).
/// </summary>
public sealed partial class PersonPreferenceService(AppDbContext db, IActorContext actor, IAuditWriter audit, IEnumerable<IRecordOpenCheck> openChecks)
{
    public const string RecentsKey = "recents";
    public const int MaxBytes = 16384;
    public const int MaxRecents = 8;
    public const int MaxFilterLists = 40;
    private static readonly int[] TextSizes = [14, 15, 16, 18, 20];

    public async Task<PreferenceList> ListAsync(CancellationToken ct = default)
    {
        var me = Person();
        var rows = await db.Set<PersonPreference>().AsNoTracking().Where(p => p.UserId == me && p.PrefKey != RecentsKey).OrderBy(p => p.PrefKey).ToListAsync(ct);
        return new PreferenceList(rows.Select(r => new PreferenceItem(r.PrefKey, JsonNode.Parse(r.Value), r.RowVersion)).ToList());
    }

    public async Task<PreferenceItem> SaveAsync(string key, PreferenceWrite write, CancellationToken ct = default)
    {
        var me = Person();
        var (json, names) = Validate(key, write.Value);
        var row = await db.Set<PersonPreference>().SingleOrDefaultAsync(p => p.UserId == me && p.PrefKey == key, ct);
        if (row is null ? write.Version is not null : write.Version != row.RowVersion) throw new ConcurrencyException();
        // CSE-UX1-03: a person keeps saved filters for at most MaxFilterLists lists (rows are never deleted)
        if (row is null && names is not null
            && await db.Set<PersonPreference>().CountAsync(p => p.UserId == me && p.PrefKey.StartsWith("filters."), ct) >= MaxFilterLists)
        {
            throw new ValidationException("key", $"You can keep saved filters for up to {MaxFilterLists} lists.");
        }

        object? oldAudit = null;
        if (row is null)
        {
            row = new PersonPreference { OrgId = OrgId(), Id = Ids.New(), UserId = me, PrefKey = key, Value = json };
            db.Add(row);
        }
        else
        {
            if (names is not null) oldAudit = new { names = FilterNames(row.Value) };
            row.Value = json;
        }

        if (!await SaveInSavepointAsync(row, ct))
        {
            // UX1 L1: two first saves of one key raced; the loser answers the normal 412 "changed by someone else" path
            // (CO-A: the savepoint keeps the request's transaction usable, so the 412 is never a 25P02 500)
            throw new ConcurrencyException();
        }

        await audit.WriteAsync(new AuditEntry("preference.changed", "person_preference", row.Id, oldAudit, names is null ? null : new { names }, FieldName: key), ct);
        var saved = await db.Set<PersonPreference>().AsNoTracking().SingleAsync(p => p.Id == row.Id, ct);
        return new PreferenceItem(key, JsonNode.Parse(saved.Value), saved.RowVersion);
    }

    // ---------------------------------------------------------------- recent items (rule 9.7)

    /// <summary>Stores a recent record (newest first, de-duplicated, at most 8) only when the caller can open it now; otherwise nothing, same answer.</summary>
    public async Task AddRecentAsync(RecentWrite write, CancellationToken ct = default)
    {
        var me = Person();
        var kind = write.Kind.ValueKind == JsonValueKind.String ? write.Kind.GetString() : null;
        var check = openChecks.SingleOrDefault(c => c.Kind == kind) ?? throw new ValidationException("kind", "Choose a known kind of record.");
        if (write.Id.ValueKind != JsonValueKind.String || !Guid.TryParse(write.Id.GetString(), out var id)) throw new ValidationException("id", "Give the record id.");
        if (!(await check.OpenableAsync([id], ct)).ContainsKey(id)) return;

        var row = await db.Set<PersonPreference>().SingleOrDefaultAsync(p => p.UserId == me && p.PrefKey == RecentsKey, ct);
        var list = row is null ? [] : ReadRecents(row.Value);
        if (list.Count > 0 && list[0].Kind == check.Kind && list[0].Id == id) return; // already the newest: no write, no audit (code review)
        list.RemoveAll(r => r.Kind == check.Kind && r.Id == id);
        list.Insert(0, new StoredRecent(check.Kind, id));
        await StoreRecentsAsync(row, list.Take(MaxRecents).ToList(), me, ct);
    }

    /// <summary>The caller's recent records they can still open; the others are dropped from storage too.</summary>
    public async Task<RecentList> RecentsAsync(CancellationToken ct = default)
    {
        var me = Person();
        var row = await db.Set<PersonPreference>().SingleOrDefaultAsync(p => p.UserId == me && p.PrefKey == RecentsKey, ct);
        if (row is null) return new RecentList([]);
        var stored = ReadRecents(row.Value);
        var openable = new Dictionary<(string, Guid), SearchHit>();
        foreach (var group in stored.GroupBy(s => s.Kind))
        {
            var check = openChecks.SingleOrDefault(c => c.Kind == group.Key);
            if (check is null) continue;
            foreach (var (gid, hit) in await check.OpenableAsync(group.Select(g => g.Id).ToList(), ct)) openable[(group.Key, gid)] = hit;
        }

        var kept = stored.Where(s => openable.ContainsKey((s.Kind, s.Id))).ToList();
        // contract A of Round A: a record no longer openable is dropped from storage too (written only when something
        // was dropped). UX1 L4: the prune is best-effort; a concurrent write wins and the next read prunes again.
        if (kept.Count != stored.Count) await StoreRecentsAsync(row, kept, me, ct);
        return new RecentList(kept.Select(s => openable[(s.Kind, s.Id)]).Select(h => new RecentItem(h.Kind, h.Id, h.Title, h.Meta)).ToList());
    }

    private async Task StoreRecentsAsync(PersonPreference? row, List<StoredRecent> list, Guid me, CancellationToken ct)
    {
        var json = JsonSerializer.Serialize(list.Select(r => new { kind = r.Kind, id = r.Id }));
        if (row is null)
        {
            row = new PersonPreference { OrgId = OrgId(), Id = Ids.New(), UserId = me, PrefKey = RecentsKey, Value = json };
            db.Add(row);
        }
        else
        {
            row.Value = json;
        }

        if (!await SaveInSavepointAsync(row, ct))
        {
            // UX1 L1/L4: the recents list is best-effort. A racing first insert or a racing prune is dropped silently
            // (the other request stored its list; the next read prunes again) and nothing is audited for it. CO-A: the
            // savepoint rolled back only this write, so the request's transaction still commits.
            return;
        }

        // F3: who changed the recents key, never which records were viewed
        await audit.WriteAsync(new AuditEntry("preference.changed", "person_preference", row.Id, FieldName: RecentsKey), ct);
    }

    private sealed record StoredRecent(string Kind, Guid Id);

    private const string Savepoint = "ww_person_preference";

    /// <summary>
    /// CO-A (SF-6; spec 10.4): the preference write under its own savepoint, so a unique violation (two first saves of one key) or
    /// a concurrency miss rolls back only this write and never aborts the caller's transaction (no 25P02). False when the write
    /// lost the race (the row is detached); any other failure propagates.
    /// </summary>
    private async Task<bool> SaveInSavepointAsync(PersonPreference row, CancellationToken ct)
    {
        var tx = db.Database.CurrentTransaction;
        if (tx is not null) await tx.CreateSavepointAsync(Savepoint, ct);
        try
        {
            await db.SaveChangesAsync(ct);
            if (tx is not null) await tx.ReleaseSavepointAsync(Savepoint, ct);
            return true;
        }
        catch (DbUpdateException ex) when (ex is DbUpdateConcurrencyException || IsUniqueViolation(ex))
        {
            if (tx is not null) await tx.RollbackToSavepointAsync(Savepoint, CancellationToken.None);
            db.Entry(row).State = EntityState.Detached;
            return false;
        }
    }

    private static bool IsUniqueViolation(DbUpdateException ex) => ex.InnerException is Npgsql.PostgresException { SqlState: "23505" };

    private static List<StoredRecent> ReadRecents(string json)
    {
        var list = new List<StoredRecent>();
        if (JsonNode.Parse(json) is not JsonArray a) return list;
        foreach (var n in a)
        {
            if (n is JsonObject o && o["kind"]?.GetValue<string>() is { } k && Guid.TryParse(o["id"]?.GetValue<string>(), out var id)) list.Add(new StoredRecent(k, id));
        }

        return list;
    }

    // ---------------------------------------------------------------- validation

    /// <summary>The canonical JSON to store for a key, and the saved-filter names (filters.* only) for the audit entry.</summary>
    public static (string Json, List<string>? Names) Validate(string key, JsonElement value)
    {
        JsonNode? node = value.ValueKind == JsonValueKind.Undefined ? null : JsonNode.Parse(value.GetRawText());
        List<string>? names = null;
        switch (key)
        {
            case "menu.groups":
                StringArray(node, 20, s => GroupId().IsMatch(s), "Give up to 20 menu group ids (lower-case letters, digits, hyphens and underscores, at most 40 characters).");
                break;
            case "menu.narrow":
                if (node is not JsonValue nv || nv.GetValueKind() is not (JsonValueKind.True or JsonValueKind.False)) Fail("Give true or false.");
                break;
            case "menu.favorites":
                StringArray(node, 50, s => s.StartsWith('/') && s.Length <= 120, "Give up to 50 menu routes, each starting with / and at most 120 characters.");
                break;
            case "view.density":
                OneOf(node, ["comfortable", "compact"]);
                break;
            case "view.theme":
                OneOf(node, ["light", "dark", "device"]);
                break;
            case "view.text_size":
                if (node is not JsonValue tv || tv.GetValueKind() != JsonValueKind.Number || !tv.TryGetValue<int>(out var size) || !TextSizes.Contains(size)) Fail("Choose a text size of 14, 15, 16, 18 or 20.");
                break;
            case "scheduling.backlog.views": // Run 4 R6b (K120, M054): the backlog's saved views, the saved-filters shape
                (node, names) = SavedFilters(node);
                break;
            case "scheduling.myday.order": // Run 4 R6b (K122, M054): My day's remembered order
                OneOf(node, ["time", "location"]);
                break;
            default:
                if (!FilterKey().IsMatch(key)) throw new ValidationException("key", "This preference does not exist.");
                (node, names) = SavedFilters(node);
                break;
        }

        var json = node!.ToJsonString();
        if (Encoding.UTF8.GetByteCount(json) > MaxBytes) Fail("The value is too large (at most 16 KB).");
        return (json, names);
    }

    private static (JsonNode Node, List<string> Names) SavedFilters(JsonNode? node)
    {
        if (node is not JsonArray sets || sets.Count > 20) Fail("Give a list of up to 20 saved filters.");
        var result = new JsonArray();
        var names = new List<string>();
        foreach (var item in (JsonArray)node!)
        {
            if (item is not JsonObject o || o["name"] is not JsonValue nameNode || nameNode.GetValueKind() != JsonValueKind.String) Fail("Every saved filter needs a name.");
            var name = ((JsonObject)item!)["name"]!.GetValue<string>().Trim();
            if (name.Length is < 1 or > 60) Fail("Give a filter name of 1 to 60 characters.");
            if (UnsafeText.HasInvisible(name)) Fail("A filter name cannot contain control or invisible formatting characters.");
            if (names.Contains(name, StringComparer.OrdinalIgnoreCase)) Fail($"There is already a saved filter called {name}.");
            if (((JsonObject)item)["filters"] is not JsonObject f || f.Count > 20) Fail("Give up to 20 filter values.");
            var filters = new JsonObject();
            foreach (var (k, v) in (JsonObject)((JsonObject)item)["filters"]!)
            {
                if (k.Length is < 1 or > 40) Fail("Filter names must be 1 to 40 characters.");
                if (v is not JsonValue fv || fv.GetValueKind() != JsonValueKind.String || fv.GetValue<string>().Length > 200) Fail("Filter values must be text of at most 200 characters.");
                filters[k] = v!.GetValue<string>();
            }

            names.Add(name);
            result.Add(new JsonObject { ["name"] = name, ["filters"] = filters });
        }

        return (result, names);
    }

    private static void StringArray(JsonNode? node, int max, Func<string, bool> ok, string message)
    {
        if (node is not JsonArray a || a.Count > max) Fail(message);
        foreach (var n in (JsonArray)node!)
        {
            if (n is not JsonValue v || v.GetValueKind() != JsonValueKind.String || !ok(v.GetValue<string>())) Fail(message);
        }
    }

    private static void OneOf(JsonNode? node, string[] allowed)
    {
        if (node is not JsonValue v || v.GetValueKind() != JsonValueKind.String || !allowed.Contains(v.GetValue<string>())) Fail($"Choose one of: {string.Join(", ", allowed)}.");
    }

    private static List<string> FilterNames(string json) =>
        JsonNode.Parse(json) is JsonArray a ? a.Select(i => i?["name"]?.GetValue<string>() ?? string.Empty).ToList() : [];

    [System.Diagnostics.CodeAnalysis.DoesNotReturn]
    private static void Fail(string message) => throw new ValidationException("value", message);

    private Guid Person() =>
        actor.ActorKind == ActorKind.User ? actor.ActorId : throw new ForbiddenException("Preferences belong to a signed-in person.");

    private Guid OrgId() => db.ScopeOrgId ?? throw new TenantContextRequiredException();

    // Run 4 R1c (fix kept local): the menu group ids of the built menu use underscores (work_orders since Run 3, scheduling ids too), so "_" is allowed
    [GeneratedRegex("^[a-z0-9_-]{1,40}$")]
    private static partial Regex GroupId();

    [GeneratedRegex("^filters\\.[a-z0-9-]{1,40}$")]
    private static partial Regex FilterKey();
}
