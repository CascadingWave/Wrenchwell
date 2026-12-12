using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Infrastructure.R5Imports;

namespace Wrenchwell.Tests.Integration.Usability;

/// <summary>
/// Change run UX1, Round B test helpers (contract dev_scratch\ux1\contract_roundB.md): import drafts (A), the enrolment
/// ticket cookie (B), server sort (E) and the tenant export exclusion (G). Kept apart from UxSupport.cs (Round A).
/// Types that Round B adds to production code (the expiry job, ExportExclusions, SchemaCatalogExtras) are reached by
/// reflection so this test project still compiles before they exist; a missing type fails the one test that needs it
/// with a clear message instead of breaking the whole suite. Synthetic data only.
/// </summary>
public static class UxB
{
    // ---------------------------------------------------------------- import drafts (contract A)

    public sealed record DraftOrg(ApprovalOrg O, ApiClient Owner, Guid OwnerId, ApiClient Admin2, string ClassName, string Location);

    /// <summary>
    /// A fresh organization per key with a location ("LOC-D-1") and an asset class, so assets files validate. Owner = Ada
    /// Admin (imports.create + assets), Admin2 = Bea Approver (an administrator: imports.view on all sites and
    /// imports.administer). Each key must be used by one test only (the location import is committed once per org).
    /// </summary>
    public static async Task<DraftOrg> DraftOrgAsync(TestDatabase fx, string key)
    {
        var o = await R2.OrgAsync(fx, key);
        var owner = await fx.AdminAsync(o);
        var cls = "Pumps " + key;
        if (await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM app.asset_class WHERE name = @n", ("n", cls)) == 0)
        {
            await fx.LocationsAsync(o, owner, "D");
            await fx.ClassAsync(o.Org.OrgId, cls);
        }

        return new DraftOrg(o, owner, o.Org.AdminId, await fx.Admin2Async(o), cls, "LOC-D-1");
    }

    /// <summary>Stages a small valid assets file (status validated = an uncommitted batch, draft step 3).</summary>
    public static async Task<Guid> StageDraftAsync(DraftOrg d, string prefix, string fileName = "draft.csv", int rows = 2) =>
        Id(await StageAsync(d.Owner, "assets", AssetsCsv(prefix, d.ClassName, d.Location, rows), fileName));

    public static async Task<JsonArray> ImportItemsAsync(ApiClient c, string? query = null) =>
        (await R2.OkJsonAsync(await c.GetAsync("/api/v1/imports?pageSize=200" + (query is null ? string.Empty : "&" + query))))["items"]!.AsArray();

    public static JsonObject? ImportItem(JsonArray items, Guid id) =>
        items.Select(i => i!.AsObject()).SingleOrDefault(i => (string?)i["id"] == id.ToString());

    public static Task<HttpResponseMessage> DiscardAsync(ApiClient c, Guid id, int rowVersion, string? reason = "No longer needed") =>
        c.PostAsync($"/api/v1/imports/{id}/discard", new { reason, rowVersion });

    /// <summary>The batch's row_version as stored (an administrator cannot GET another person's draft, so the test reads it).</summary>
    public static async Task<int> StoredRowVersionAsync(this TestDatabase fx, Guid batch)
    {
        await using var c = await fx.OpenAsync(DbRole.Super);
        return await Sql.ScalarAsync<int>(c, "SELECT row_version::int FROM app.import_batch WHERE id = @b", ("b", batch));
    }

    /// <summary>status|discarded_at is null|discarded_by ('-' for null) of one batch, as the superuser.</summary>
    public static async Task<(string Status, bool DiscardedAtSet, string DiscardedBy)> StoredDiscardAsync(this TestDatabase fx, Guid batch)
    {
        await using var c = await fx.OpenAsync(DbRole.Super);
        var row = (await Sql.RowsAsync(c, "SELECT status, (discarded_at IS NOT NULL)::text, coalesce(discarded_by::text, '-') FROM app.import_batch WHERE id = @b", ("b", batch))).Single().Split('|');
        return (row[0], row[1] == "true", row[2]);
    }

    /// <summary>Moves a batch's created_at into the past (superuser; row_version bumped because the update trigger requires it).</summary>
    public static Task<int> BackdateBatchAsync(this TestDatabase fx, Guid batch, int days) =>
        fx.SuperExecWithoutTriggersAsync($"UPDATE app.import_batch SET created_at = created_at - interval '{days} days', updated_at = updated_at - interval '{days} days', row_version = row_version + 1 WHERE id = @b", ("b", batch));

    public static async Task<string> BodyWithoutTraceAsync(HttpResponseMessage res)
    {
        var text = await res.Content.ReadAsStringAsync();
        if (JsonNode.Parse(string.IsNullOrWhiteSpace(text) ? "{}" : text) is not JsonObject json) return text;
        json.Remove("traceId");
        return json.ToJsonString();
    }

    /// <summary>Accepts 200 (with or without a body) or 204 as the success of a discard.</summary>
    public static async Task AssertSuccessAsync(HttpResponseMessage res)
    {
        if (res.StatusCode is not (HttpStatusCode.OK or HttpStatusCode.NoContent))
        {
            Assert.Fail($"expected 200/204, got {(int)res.StatusCode}: {await res.Content.ReadAsStringAsync()}");
        }
    }

    /// <summary>
    /// Runs the draft expiry job (contract A: worker job imports.discard_expired) for one organization, forced. Found by
    /// reflection: the public type that carries the string constant "imports.discard_expired"; it is resolved from the
    /// container (or created with ActivatorUtilities) and its run method is called with (org, force: true, ct) or (org, ct).
    /// </summary>
    /// <remarks>contract assumption: the job follows the WarrantyAlertJobs pattern (a class with a Kind constant and RunIfDueAsync(org, force, ct)).</remarks>
    public static async Task RunDraftExpiryJobAsync(this TestDatabase fx, Guid org)
    {
        const string kind = "imports.discard_expired";
        var type = WrenchwellTypes().FirstOrDefault(t => t.GetFields(BindingFlags.Public | BindingFlags.Static)
            .Any(f => f.FieldType == typeof(string) && (f.IsLiteral || f.IsInitOnly) && (string?)f.GetValue(null) == kind));
        Assert.True(type is not null, $"no type declares the job kind constant \"{kind}\" (contract A: worker job imports.discard_expired)");
        await using var scope = fx.Services.CreateAsyncScope();
        var job = scope.ServiceProvider.GetService(type!) ?? ActivatorUtilities.CreateInstance(scope.ServiceProvider, type!);
        var methods = type!.GetMethods(BindingFlags.Public | BindingFlags.Instance).Where(m => typeof(Task).IsAssignableFrom(m.ReturnType)).ToList();
        var withForce = methods.FirstOrDefault(m => m.GetParameters().Select(p => p.ParameterType).SequenceEqual([typeof(Guid), typeof(bool), typeof(CancellationToken)]));
        var plain = methods.FirstOrDefault(m => m.GetParameters().Select(p => p.ParameterType).SequenceEqual([typeof(Guid), typeof(CancellationToken)]));
        Task task;
        if (withForce is not null) task = (Task)withForce.Invoke(job, [org, true, CancellationToken.None])!;
        else if (plain is not null) task = (Task)plain.Invoke(job, [org, CancellationToken.None])!;
        else throw new InvalidOperationException($"{type!.FullName} has no Run(Guid org, [bool force,] CancellationToken) method");
        await task;
    }

    public static IEnumerable<Type> WrenchwellTypes()
    {
        foreach (var name in new[] { "Wrenchwell.Hosting", "Wrenchwell.Modules.Imports", "Wrenchwell.Modules.Exports", "Wrenchwell.Data", "Wrenchwell.Api" })
        {
            try
            {
                Assembly.Load(name);
            }
            catch (IOException)
            {
                // not referenced by this test project: skipped
            }
        }

        return AppDomain.CurrentDomain.GetAssemblies()
            .Where(a => a.GetName().Name?.StartsWith("Wrenchwell", StringComparison.Ordinal) == true && !a.GetName().Name!.Contains("Tests", StringComparison.Ordinal))
            .SelectMany(a =>
            {
                try
                {
                    return a.GetTypes();
                }
                catch (ReflectionTypeLoadException e)
                {
                    return e.Types.Where(t => t is not null).Cast<Type>();
                }
            });
    }

    /// <summary>The values of every public static member of a type that is a sequence (for catalog/exclusion lists found by reflection).</summary>
    public static IEnumerable<object> StaticSequenceValues(Type t, string? memberName = null)
    {
        var values = t.GetFields(BindingFlags.Public | BindingFlags.Static).Where(f => memberName is null || f.Name == memberName).Select(f => f.GetValue(null))
            .Concat(t.GetProperties(BindingFlags.Public | BindingFlags.Static).Where(p => memberName is null || p.Name == memberName).Select(p => p.GetValue(null)));
        foreach (var v in values)
        {
            if (v is string || v is not System.Collections.IEnumerable seq) continue;
            foreach (var item in seq) if (item is not null) yield return item;
        }
    }

    // ---------------------------------------------------------------- settings (contract A, draft lifetime)

    /// <summary>A PUT /settings/policy body: every policy value as read, with importDraftDays set, the row version and a note.</summary>
    public static JsonObject PolicyBody(JsonObject settings, JsonNode? importDraftDays, string? note = null)
    {
        var body = settings["policy"]!.DeepClone().AsObject();
        body["importDraftDays"] = importDraftDays?.DeepClone();
        body["rowVersion"] = (int)settings["rowVersion"]!;
        body["note"] = note;
        return body;
    }

    // ---------------------------------------------------------------- enrolment ticket cookie (contract B)

    public const string EnrolCookie = "ww_enrol";
    public const string EnrolPath = "/api/v1/auth/mfa/enrol";

    /// <summary>The Set-Cookie header values of a response for one cookie name (raw, attributes included).</summary>
    public static List<string> SetCookies(HttpResponseMessage res, string name) =>
        res.Headers.TryGetValues("Set-Cookie", out var all)
            ? all.Where(h => h.StartsWith(name + "=", StringComparison.Ordinal)).ToList()
            : [];

    public static string CookieValue(string setCookie)
    {
        var pair = setCookie.Split(';', 2)[0];
        return pair[(pair.IndexOf('=') + 1)..].Trim();
    }

    /// <summary>A cookie value as the browser would send it back, decoded (ASP.NET escapes cookie values).</summary>
    public static string Decoded(string value) => Uri.UnescapeDataString(value);

    /// <summary>The attribute value (case-insensitive name) of a Set-Cookie header, or null.</summary>
    public static string? Attribute(string setCookie, string attribute) =>
        setCookie.Split(';').Skip(1).Select(p => p.Trim()).Where(p => p.StartsWith(attribute, StringComparison.OrdinalIgnoreCase))
            .Select(p => p.Contains('=') ? p[(p.IndexOf('=') + 1)..] : string.Empty).FirstOrDefault();

    public static bool HasFlag(string setCookie, string flag) =>
        setCookie.Split(';').Skip(1).Any(p => p.Trim().Equals(flag, StringComparison.OrdinalIgnoreCase));

    /// <summary>A Set-Cookie that removes the cookie: empty value, Max-Age 0 (or less), or an expiry in 1970.</summary>
    public static bool Clears(string setCookie)
    {
        var maxAge = Attribute(setCookie, "max-age");
        var expires = Attribute(setCookie, "expires");
        return CookieValue(setCookie).Length == 0
            || (maxAge is not null && int.TryParse(maxAge, out var m) && m <= 0)
            || (expires is not null && expires.Contains("1970", StringComparison.Ordinal));
    }

    /// <summary>A person with a password and NO authenticator factor yet (fx.CreateUserAsync does not enrol; SessionAsync would).</summary>
    public static async Task<(Guid Id, string Email)> UnenrolledPersonAsync(TestDatabase fx, ApprovalOrg o, string name, string role)
    {
        var email = $"{name.ToLowerInvariant().Replace(' ', '.')}.{Ux.Short()}@{o.Org.Code}.test";
        return (await fx.CreateUserAsync(o.Org.OrgId, name, email, role), email);
    }

    // ---------------------------------------------------------------- sort (contract E, server sort)

    public static async Task<List<string>> ColumnAsync(ApiClient c, string path, string field)
    {
        var body = await R2.OkJsonAsync(await c.GetAsync(path));
        return [.. body["items"]!.AsArray().Select(i => (string)i![field]!)];
    }
}

/// <summary>
/// A browser-like client that keeps its cookies in the open (so a test can read Set-Cookie attributes, send an old
/// cookie value again, or carry two people's cookies at once) and echoes the double-submit CSRF token like ApiClient.
/// </summary>
public sealed class CookieJarClient
{
    private readonly HttpClient _http;

    public CookieJarClient(WebApplicationFactory<Program> host, string? remoteIp = "198.51.100.20")
    {
        _http = host.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false, AllowAutoRedirect = false });
        Cookies["XSRF-TOKEN"] = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        if (remoteIp is not null) Headers[R6.RemoteIpHeader] = remoteIp;
    }

    public Dictionary<string, string> Cookies { get; } = new(StringComparer.Ordinal);

    public Dictionary<string, string> Headers { get; } = new(StringComparer.OrdinalIgnoreCase);

    public Task<HttpResponseMessage> GetAsync(string path) => SendAsync(HttpMethod.Get, path, null);

    public Task<HttpResponseMessage> PostAsync(string path, object? body) => SendAsync(HttpMethod.Post, path, body);

    public async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, object? body)
    {
        using var req = new HttpRequestMessage(method, path);
        if (body is not null) req.Content = JsonContent.Create(body);
        req.Headers.Add("Cookie", string.Join("; ", Cookies.Select(c => $"{c.Key}={c.Value}")));
        if (Cookies.TryGetValue("XSRF-TOKEN", out var x)) req.Headers.Add("X-XSRF-TOKEN", x);
        foreach (var h in Headers) req.Headers.TryAddWithoutValidation(h.Key, h.Value);
        var res = await _http.SendAsync(req);
        if (res.Headers.TryGetValues("Set-Cookie", out var setCookies))
        {
            foreach (var sc in setCookies)
            {
                var pair = sc.Split(';', 2)[0];
                var name = pair[..pair.IndexOf('=')].Trim();
                if (UxB.Clears(sc)) Cookies.Remove(name);
                else Cookies[name] = UxB.CookieValue(sc);
            }
        }

        return res;
    }

    public static async Task<JsonObject> JsonAsync(HttpResponseMessage res)
    {
        var text = await res.Content.ReadAsStringAsync();
        return (JsonNode.Parse(string.IsNullOrWhiteSpace(text) ? "{}" : text) as JsonObject)!;
    }
}
