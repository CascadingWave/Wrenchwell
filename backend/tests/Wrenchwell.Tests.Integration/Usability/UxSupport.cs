using System.Net;
using System.Text.Json.Nodes;
using Npgsql;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Usability;

/// <summary>
/// Change run UX1 (usability standard, Round A) test helpers: fresh people per test, the per-person preferences API
/// (GET/PUT /me/preferences), recents, quick find, and a raw ww_app connection with both app.org_id and app.user_id set
/// (the person_preference policy matches both). Contract: dev_scratch\ux1\contract_roundA.md. Synthetic data only.
/// </summary>
public static class Ux
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly Dictionary<string, (Guid Id, ApiClient Client)> People = [];

    public static string Short() => Guid.NewGuid().ToString("N")[..8];

    /// <summary>A fresh person with a baseline role (optionally limited to sites), signed in through the full enrolment flow.</summary>
    public static async Task<(Guid Id, ApiClient Client)> PersonAsync(TestDatabase fx, SeededOrg org, string name, string role, IReadOnlyList<Guid>? sites = null)
    {
        var email = $"{name.ToLowerInvariant().Replace(' ', '.')}.{Short()}@{org.Code}.test";
        var id = await fx.CreateUserAsync(org.OrgId, name, email, role, sites);
        return (id, await fx.SessionAsync(org.Code, email));
    }

    /// <summary>A fresh person holding a custom role.</summary>
    public static async Task<(Guid Id, ApiClient Client)> PersonWithRoleAsync(TestDatabase fx, SeededOrg org, string name, Guid roleId, IReadOnlyList<Guid>? sites = null)
    {
        var email = $"{name.ToLowerInvariant().Replace(' ', '.')}.{Short()}@{org.Code}.test";
        var id = await fx.CreateUserWithRoleAsync(org.OrgId, name, email, roleId, sites);
        return (id, await fx.SessionAsync(org.Code, email));
    }

    /// <summary>One person per cache key for the whole run (a theory with many rows signs in once).</summary>
    public static async Task<(Guid Id, ApiClient Client)> CachedPersonAsync(TestDatabase fx, SeededOrg org, string key, string name, string role)
    {
        await Gate.WaitAsync();
        try
        {
            if (People.TryGetValue(key, out var p)) return p;
            p = await PersonAsync(fx, org, name, role);
            People[key] = p;
            return p;
        }
        finally
        {
            Gate.Release();
        }
    }

    public static async Task<Guid> RoleAsync(ApiClient admin, string name, params string[] permissions) =>
        Guid.Parse((string)(await R2.OkJsonAsync(await admin.PostAsync("/api/v1/roles",
            new { name, description = (string?)null, sessionTimeoutOverrideMinutes = (int?)null, permissions, rowVersion = (int?)null })))["id"]!);

    // ---------------------------------------------------------------- preferences

    public static JsonObject PrefBody(JsonNode? value, long? version) => new() { ["value"] = value, ["version"] = version };

    public static Task<HttpResponseMessage> PutPrefAsync(ApiClient c, string key, JsonNode? value, long? version) =>
        c.PutAsync($"/api/v1/me/preferences/{key}", PrefBody(value, version));

    /// <summary>A raw JSON value (for example "\"dark\"", "[1,2]") as the PUT value.</summary>
    public static Task<HttpResponseMessage> PutPrefRawAsync(ApiClient c, string key, string rawValue, long? version) =>
        PutPrefAsync(c, key, JsonNode.Parse(rawValue), version);

    /// <summary>PUT that must succeed; returns the new version.</summary>
    public static async Task<long> SetPrefAsync(ApiClient c, string key, string rawValue, long? version = null)
    {
        var body = await R2.OkJsonAsync(await PutPrefRawAsync(c, key, rawValue, version));
        Assert.Equal(key, (string?)body["key"]);
        return (long)body["version"]!;
    }

    public static async Task<JsonArray> PrefsAsync(ApiClient c) => (await R2.OkJsonAsync(await c.GetAsync("/api/v1/me/preferences")))["items"]!.AsArray();

    public static async Task<JsonObject?> PrefAsync(ApiClient c, string key) =>
        (await PrefsAsync(c)).Select(i => i!.AsObject()).SingleOrDefault(i => (string?)i["key"] == key);

    public static async Task<JsonObject> ProblemAsync(HttpResponseMessage res, HttpStatusCode expected)
    {
        await R2.AssertStatusAsync(expected, res);
        var text = await res.Content.ReadAsStringAsync();
        return (JsonNode.Parse(string.IsNullOrWhiteSpace(text) ? "{}" : text) as JsonObject)!;
    }

    // ---------------------------------------------------------------- search and recents

    public static Task<HttpResponseMessage> SearchRawAsync(ApiClient c, string q, string? group = null) =>
        c.GetAsync($"/api/v1/search?q={Uri.EscapeDataString(q)}" + (group is null ? string.Empty : $"&group={group}"));

    public static async Task<JsonArray> SearchAsync(ApiClient c, string q, string? group = null) =>
        (await R2.OkJsonAsync(await SearchRawAsync(c, q, group)))["groups"]!.AsArray();

    public static JsonObject? Group(JsonArray groups, string key) => groups.Select(g => g!.AsObject()).SingleOrDefault(g => (string?)g["key"] == key);

    /// <summary>Every result id of every group (labels items carry the asset id).</summary>
    public static IEnumerable<string> AllIds(JsonArray groups) =>
        groups.SelectMany(g => g!["items"]!.AsArray()).Select(i => (string)i!["id"]!);

    public static Task<HttpResponseMessage> PostRecentAsync(ApiClient c, string kind, object id) => c.PostAsync("/api/v1/me/recents", new { kind, id });

    public static async Task<List<string>> RecentIdsAsync(ApiClient c) =>
        [.. (await R2.OkJsonAsync(await c.GetAsync("/api/v1/me/recents")))["items"]!.AsArray().Select(i => (string)i!["id"]!)];

    // ---------------------------------------------------------------- database

    /// <summary>
    /// Runs work as ww_app in one transaction with app.org_id and app.user_id set transaction-locally (either may be null:
    /// not set). Always rolled back.
    /// </summary>
    public static async Task<T> AsPersonAsync<T>(this TestDatabase fx, Guid? org, Guid? user, Func<NpgsqlConnection, Task<T>> work)
    {
        await using var conn = await fx.OpenAsync(DbRole.App);
        await using var tx = await conn.BeginTransactionAsync();
        if (org is { } o) await Sql.ExecAsync(conn, "SELECT set_config('app.org_id', @o, true)", ("o", o.ToString()));
        if (user is { } u) await Sql.ExecAsync(conn, "SELECT set_config('app.user_id', @u, true)", ("u", u.ToString()));
        var result = await work(conn);
        await tx.RollbackAsync();
        return result;
    }

    /// <summary>The stored preference row as the superuser (id|value) or null.</summary>
    public static async Task<(Guid Id, string Value)?> StoredPrefAsync(this TestDatabase fx, Guid user, string key)
    {
        await using var c = await fx.OpenAsync(DbRole.Super);
        var rows = await Sql.RowsAsync(c, "SELECT id::text, value::text FROM app.person_preference WHERE user_id = @u AND pref_key = @k", ("u", user), ("k", key));
        if (rows.Count == 0) return null;
        var parts = rows.Single().Split('|', 2);
        return (Guid.Parse(parts[0]), parts[1]);
    }

    /// <summary>preference.changed audit rows of one person and key, oldest first: old_value|new_value|entity_type|entity_id|actor_id ('-' for null).</summary>
    public static Task<List<string>> PreferenceAuditAsync(this TestDatabase fx, Guid org, Guid actor, string key) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT coalesce(old_value::text, '-'), coalesce(new_value::text, '-'), entity_type, entity_id::text, actor_id::text
            FROM audit.audit_event WHERE action = 'preference.changed' AND actor_id = @a AND field_name = @k ORDER BY seq
            """, ("a", actor), ("k", key)));
}
