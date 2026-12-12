using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Usability;

/// <summary>
/// UX1 Round A, PUT /me/preferences/{key}: keys and values are validated (400 problem+json with errors), the version
/// is checked (412), a valid write round-trips with the version incremented, and every successful PUT writes exactly one
/// preference.changed audit event; for saved filters the audit holds only the names, never the filter values.
/// </summary>
public sealed class PreferencesValidationTests(TestDatabase fx)
{
    private static readonly string Name61 = new('n', 61);
    private static readonly string Name60 = new('n', 60);

    /// <summary>A person who never stores anything (every PUT in the invalid theory must be refused).</summary>
    private Task<(Guid Id, ApiClient Client)> RefusedPersonAsync() => Ux.CachedPersonAsync(fx, fx.Alpha, "ux1-prefs-refused", "Ivy Invalid", BaselineRoles.Technician);

    private static string Json(object o) => System.Text.Json.JsonSerializer.Serialize(o);

    private static string Filters(int count, int entries = 1, string? name = null, int valueLength = 5, int keyLength = 6) =>
        Json(Enumerable.Range(0, count).Select(i => new
        {
            name = name ?? $"Set {i}",
            filters = Enumerable.Range(0, entries).ToDictionary(e => (new string('k', Math.Max(1, keyLength - 3)) + e.ToString("D3", System.Globalization.CultureInfo.InvariantCulture))[..keyLength], _ => new string('v', valueLength)),
        }));

    public static TheoryData<string, string, string> InvalidCases()
    {
        var d = new TheoryData<string, string, string>
        {
            // unknown keys, including recents (written only through POST /me/recents)
            { "unknown key", "view.colour", "\"dark\"" },
            { "recents is not writable", "recents", "[]" },
            { "unknown menu key", "menu.other", "true" },
            { "filters list id upper case", "filters.Assets", "[]" },
            { "filters list id empty", "filters.", "[]" },
            // menu.groups: up to 20 strings matching ^[a-z0-9_-]{1,40}$ (Run 4 R1c disclosed edit: underscores allowed, the menu ids use them)
            { "groups not an array", "menu.groups", "\"assets\"" },
            { "groups upper case", "menu.groups", "[\"Assets\"]" },
            { "groups space", "menu.groups", "[\"a b\"]" },
            { "groups empty id", "menu.groups", "[\"\"]" },
            { "groups 41 chars", "menu.groups", Json(new[] { new string('a', 41) }) },
            { "groups 21 ids", "menu.groups", Json(Enumerable.Range(0, 21).Select(i => $"g{i}").ToArray()) },
            { "groups number", "menu.groups", "[1]" },
            // menu.narrow: boolean
            { "narrow string", "menu.narrow", "\"yes\"" },
            { "narrow number", "menu.narrow", "1" },
            // menu.favorites: up to 50 strings starting with "/" and at most 120 chars
            { "favorites no slash", "menu.favorites", "[\"assets\"]" },
            { "favorites 121 chars", "menu.favorites", Json(new[] { "/" + new string('a', 120) }) },
            { "favorites 51 routes", "menu.favorites", Json(Enumerable.Range(0, 51).Select(i => $"/r{i}").ToArray()) },
            { "favorites object", "menu.favorites", "[{\"route\":\"/assets\"}]" },
            { "favorites not array", "menu.favorites", "\"/assets\"" },
            // view.density, view.text_size, view.theme
            { "density unknown", "view.density", "\"dense\"" },
            { "density number", "view.density", "1" },
            { "text size 17", "view.text_size", "17" },
            { "text size 13", "view.text_size", "13" },
            { "text size 22", "view.text_size", "22" },
            { "text size string", "view.text_size", "\"16\"" },
            { "theme unknown", "view.theme", "\"blue\"" },
            { "theme null", "view.theme", "null" },
            // filters.<list-id>: up to 20 { name, filters }; name trimmed 1-60, no control characters, unique ignoring case
            { "filter name empty", "filters.assets", Json(new[] { new { name = "", filters = new Dictionary<string, string>() } }) },
            { "filter name whitespace", "filters.assets", Json(new[] { new { name = "   ", filters = new Dictionary<string, string>() } }) },
            { "filter name 61 chars", "filters.assets", Json(new[] { new { name = Name61, filters = new Dictionary<string, string>() } }) },
            { "filter name control char", "filters.assets", Json(new[] { new { name = "Bad\u0007name", filters = new Dictionary<string, string>() } }) },
            { "filter name DEL char", "filters.assets", Json(new[] { new { name = "Bad\u007Fname", filters = new Dictionary<string, string>() } }) },
            { "filter name duplicate ignoring case", "filters.assets", Json(new[] { new { name = "Mine", filters = new Dictionary<string, string>() }, new { name = "mINE", filters = new Dictionary<string, string>() } }) },
            { "filter name duplicate after trim", "filters.assets", Json(new[] { new { name = "Mine", filters = new Dictionary<string, string>() }, new { name = " mine ", filters = new Dictionary<string, string>() } }) },
            { "21 filters", "filters.assets", Filters(21) },
            { "filter 21 entries", "filters.assets", Filters(1, entries: 21) },
            { "filter key 41 chars", "filters.assets", Json(new[] { new { name = "Long key", filters = new Dictionary<string, string> { [new string('k', 41)] = "x" } } }) },
            { "filter key empty", "filters.assets", Json(new[] { new { name = "Empty key", filters = new Dictionary<string, string> { [""] = "x" } } }) },
            { "filter value 201 chars", "filters.assets", Filters(1, valueLength: 201) },
            { "filter value not string", "filters.assets", "[{\"name\":\"Num\",\"filters\":{\"status\":5}}]" },
            { "filter without name", "filters.assets", "[{\"filters\":{}}]" },
            { "filters not array", "filters.assets", "{\"name\":\"x\",\"filters\":{}}" },
            // whole value over 16 KB (each part within its own limits: 5 sets x 20 entries x 200 chars)
            { "value over 16 KB", "filters.assets", Filters(5, entries: 20, valueLength: 200, keyLength: 40) },
        };
        return d;
    }

    [Theory] // contract PUT /me/preferences/{key}: invalid key or value -> 400 problem+json with errors; nothing stored, nothing audited
    [MemberData(nameof(InvalidCases))]
    public async Task PutPreference_GivenInvalidKeyOrValue_WhenSaved_Then400AndNothingStored(string why, string key, string rawValue)
    {
        var (id, c) = await RefusedPersonAsync();
        var res = await Ux.PutPrefRawAsync(c, key, rawValue, null);
        var problem = await Ux.ProblemAsync(res, HttpStatusCode.UnprocessableEntity);
        Assert.True(problem["errors"] is JsonObject, $"{why}: the 400 must be problem+json with errors: {problem.ToJsonString()}");
        // checked per key, so one wrongly accepted row does not cascade into the others (the person is shared by the theory)
        Assert.Null(await Ux.PrefAsync(c, key));
        Assert.DoesNotContain(key, await fx.CountRefusedAuditAsync(fx.Alpha.OrgId, id));
    }

    public static TheoryData<string, string> ValidCases() => new()
    {
        { "menu.groups", Json(Enumerable.Range(0, 20).Select(i => i == 0 ? new string('a', 40) : $"g-{i}").ToArray()) },
        { "menu.groups", "[]" },
        { "menu.groups", "[\"requests\",\"work_orders\",\"assets\",\"scheduling\",\"admin\"]" }, // Run 4 R1c: the built menu's ids (work_orders has an underscore)
        { "menu.narrow", "false" },
        { "menu.favorites", Json(Enumerable.Range(0, 50).Select(i => i == 0 ? "/" + new string('a', 119) : $"/r{i}").ToArray()) },
        { "view.density", "\"compact\"" },
        { "view.density", "\"comfortable\"" },
        { "view.text_size", "14" },
        { "view.text_size", "20" },
        { "view.theme", "\"device\"" },
        { "filters.asset-list-2", Filters(20) },
        { "filters.assets", Json(new[] { new { name = "  " + Name60 + "  ", filters = new Dictionary<string, string> { [new string('k', 40)] = new string('v', 200) } } }) },
    };

    [Theory] // control for the invalid theory: boundary values inside the limits are accepted (20 groups, 50 favorites, 60-char name after trim, 20 sets)
    [MemberData(nameof(ValidCases))]
    public async Task PutPreference_GivenValueAtLimit_WhenSaved_Then200(string key, string rawValue)
    {
        var (_, c) = await Ux.PersonAsync(fx, fx.Alpha, "Val Limit", BaselineRoles.Technician);
        var body = await R2.OkJsonAsync(await Ux.PutPrefRawAsync(c, key, rawValue, null));
        Assert.Equal(key, (string?)body["key"]);
        Assert.NotNull(await Ux.PrefAsync(c, key));
    }

    [Fact] // contract: a valid write round-trips; the version increments; the stored value is what GET returns
    public async Task PutPreference_GivenValidWrites_WhenReadBack_ThenValueAndIncrementedVersion()
    {
        var (_, c) = await Ux.PersonAsync(fx, fx.Alpha, "Rob Roundtrip", BaselineRoles.Technician);
        var first = await R2.OkJsonAsync(await Ux.PutPrefRawAsync(c, "view.text_size", "18", null));
        Assert.Equal("view.text_size", (string?)first["key"]);
        Assert.Equal(18, (int)first["value"]!);
        var v1 = (long)first["version"]!;

        var read = (await Ux.PrefAsync(c, "view.text_size"))!;
        Assert.Equal(18, (int)read["value"]!);
        Assert.Equal(v1, (long)read["version"]!);

        var second = await R2.OkJsonAsync(await Ux.PutPrefRawAsync(c, "view.text_size", "20", v1));
        Assert.Equal(20, (int)second["value"]!);
        Assert.Equal(v1 + 1, (long)second["version"]!);
        Assert.Equal(v1 + 1, (long)(await Ux.PrefAsync(c, "view.text_size"))!["version"]!);

        var filters = "[{\"name\":\"Room 1 pumps\",\"filters\":{\"location\":\"room-1\",\"class\":\"pump\"}}]";
        var saved = await R2.OkJsonAsync(await Ux.PutPrefRawAsync(c, "filters.assets", filters, null));
        Assert.Equal("Room 1 pumps", (string?)saved["value"]![0]!["name"]);
        Assert.Equal("pump", (string?)(await Ux.PrefAsync(c, "filters.assets"))!["value"]![0]!["filters"]!["class"]);
    }

    [Fact] // contract: 412 when the version does not match, when null is given while a row exists, and when a number is given while none exists; nothing changes
    public async Task PutPreference_GivenStaleOrWrongVersion_WhenSaved_Then412AndValueUnchanged()
    {
        var (id, c) = await Ux.PersonAsync(fx, fx.Alpha, "Sam Stale", BaselineRoles.Technician);
        await R2.AssertStatusAsync(HttpStatusCode.PreconditionFailed, await Ux.PutPrefRawAsync(c, "view.theme", "\"dark\"", 1)); // number, no row yet
        Assert.Null(await Ux.PrefAsync(c, "view.theme"));

        var v1 = await Ux.SetPrefAsync(c, "view.theme", "\"dark\"");
        var v2 = await Ux.SetPrefAsync(c, "view.theme", "\"light\"", v1);
        await R2.AssertStatusAsync(HttpStatusCode.PreconditionFailed, await Ux.PutPrefRawAsync(c, "view.theme", "\"device\"", v1)); // stale
        await R2.AssertStatusAsync(HttpStatusCode.PreconditionFailed, await Ux.PutPrefRawAsync(c, "view.theme", "\"device\"", null)); // null while a row exists
        await R2.AssertStatusAsync(HttpStatusCode.PreconditionFailed, await Ux.PutPrefRawAsync(c, "view.theme", "\"device\"", v2 + 5)); // ahead

        var now = (await Ux.PrefAsync(c, "view.theme"))!;
        Assert.Equal("light", (string?)now["value"]);
        Assert.Equal(v2, (long)now["version"]!);
        Assert.Equal(2, (await fx.PreferenceAuditAsync(fx.Alpha.OrgId, id, "view.theme")).Count); // the refused writes are not audited
    }

    [Fact] // contract audit (UX1 fork F19, 2026-11-01): one preference.changed per successful PUT, entity person_preference = the row,
           // field = key, actor = caller; NO old or new values (rule 9.12: an administrator reading the audit trail must not read
           // another person's preferences; "who changed which preference key")
    public async Task PutPreference_GivenSuccessfulWrites_WhenAudited_ThenOneEventPerPutWithKeyAndNoValues()
    {
        var org = fx.Alpha.OrgId;
        var (id, c) = await Ux.PersonAsync(fx, fx.Alpha, "Aud Itor", BaselineRoles.Technician);
        var v1 = await Ux.SetPrefAsync(c, "view.density", "\"compact\"");
        await Ux.SetPrefAsync(c, "view.density", "\"comfortable\"", v1);
        await Ux.SetPrefAsync(c, "menu.narrow", "true");

        var row = (await fx.StoredPrefAsync(id, "view.density"))!.Value;
        var density = await fx.PreferenceAuditAsync(org, id, "view.density");
        Assert.Equal(2, density.Count);
        Assert.All(density, r =>
        {
            var p = r.Split('|');
            Assert.Equal("-", p[0]); // no old value recorded
            Assert.Equal("-", p[1]); // no new value recorded
        });
        Assert.All(density, r =>
        {
            var p = r.Split('|');
            Assert.Equal("person_preference", p[2]);
            Assert.Equal(row.Id.ToString(), p[3]);
            Assert.Equal(id.ToString(), p[4]);
        });
        Assert.Single(await fx.PreferenceAuditAsync(org, id, "menu.narrow"));
    }

    [Fact] // contract audit for filters.*: old and new values hold only the names ({"names":[...]}), never a filter value
    public async Task PutPreference_GivenSavedFilters_WhenAudited_ThenOnlyNamesAndNoFilterValues()
    {
        const string secret = "QA-DISTINCT-FILTER-VALUE-7731";
        const string secret2 = "QA-DISTINCT-FILTER-VALUE-8842";
        var org = fx.Alpha.OrgId;
        var (id, c) = await Ux.PersonAsync(fx, fx.Alpha, "Fil Ter", BaselineRoles.Technician);
        var v1 = await Ux.SetPrefAsync(c, "filters.assets", Json(new[] { new { name = "Pumps in Room 1", filters = new Dictionary<string, string> { ["search"] = secret } } }));
        await Ux.SetPrefAsync(c, "filters.assets", Json(new[]
        {
            new { name = "Pumps in Room 1", filters = new Dictionary<string, string> { ["search"] = secret } },
            new { name = "Out of service", filters = new Dictionary<string, string> { ["status"] = secret2 } },
        }), v1);

        var events = await fx.PreferenceAuditAsync(org, id, "filters.assets");
        Assert.Equal(2, events.Count);
        Assert.Equal("{\"names\": [\"Pumps in Room 1\"]}", events[0].Split('|')[1]);
        Assert.Equal("{\"names\": [\"Pumps in Room 1\"]}", events[1].Split('|')[0]);
        Assert.Equal("{\"names\": [\"Pumps in Room 1\", \"Out of service\"]}", events[1].Split('|')[1]);

        // no column of any audit row of this person carries a filter value
        var whole = await fx.AsAppAsync(org, conn => Sql.RowsAsync(conn,
            "SELECT a::text FROM audit.audit_event a WHERE a.actor_id = @u", ("u", id)));
        Assert.NotEmpty(whole);
        Assert.All(whole, r =>
        {
            Assert.DoesNotContain(secret, r, StringComparison.Ordinal);
            Assert.DoesNotContain(secret2, r, StringComparison.Ordinal);
        });
        // control: the stored preference does hold the values (the audit leaves them out on purpose)
        Assert.Contains(secret2, (await fx.StoredPrefAsync(id, "filters.assets"))!.Value.Value, StringComparison.Ordinal);
    }

    [Fact] // floor: malformed body (not JSON, missing value) -> 400, nothing stored
    public async Task PutPreference_GivenMalformedBody_WhenSaved_Then400()
    {
        var (_, c) = await RefusedPersonAsync();
        var text = await c.SendAsync(HttpMethod.Put, "/api/v1/me/preferences/view.theme", new StringContent("{not json", Encoding.UTF8, "application/json"));
        await R2.AssertStatusAsync(HttpStatusCode.UnprocessableEntity, text);
        // contract assumption: a body without "value" is the same as value null, which no key accepts
        await R2.AssertStatusAsync(HttpStatusCode.UnprocessableEntity, await c.PutAsync("/api/v1/me/preferences/view.theme", new { version = (long?)null }));
        Assert.Null(await Ux.PrefAsync(c, "view.theme"));
    }
}

internal static class PreferenceAuditExtensions
{
    /// <summary>Every preference.changed row of an actor (any key); a refused write must leave none behind.</summary>
    public static Task<List<string>> CountRefusedAuditAsync(this TestDatabase fx, Guid org, Guid actor) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, "SELECT field_name FROM audit.audit_event WHERE action = 'preference.changed' AND actor_id = @a", ("a", actor)));
}
