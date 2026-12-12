using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Usability;

/// <summary>
/// UX1 Round A, per-person preferences store (UI Standard v2 rule 9.12; contract "Database (M025)" and "GET/PUT
/// /me/preferences"): a person reads and changes only their own preferences; an administrator cannot read another
/// person's; the database floor (FORCE RLS on org_id AND app.user_id, ww_app not owner, no BYPASSRLS, no DELETE, nothing
/// for ww_operator) holds even for raw SQL. Each isolation assertion has a control that shows the data is really there.
/// </summary>
public sealed class PreferencesIsolationTests(TestDatabase fx)
{
    private SeededOrg Alpha => fx.Alpha;

    [Fact] // 9.12: GET /me/preferences returns only the caller's own rows (control: each person sees their own values)
    public async Task Preferences_GivenTwoPeopleWithPreferences_WhenEachReads_ThenOnlyOwnRowsReturned()
    {
        var (_, a) = await Ux.PersonAsync(fx, Alpha, "Ana Prefs", BaselineRoles.Technician);
        var (_, b) = await Ux.PersonAsync(fx, Alpha, "Ben Prefs", BaselineRoles.Technician);
        await Ux.SetPrefAsync(a, "view.theme", "\"dark\"");
        await Ux.SetPrefAsync(b, "view.theme", "\"light\"");
        await Ux.SetPrefAsync(b, "menu.favorites", "[\"/assets\"]");

        var mine = await Ux.PrefsAsync(a);
        var theirs = await Ux.PrefsAsync(b);

        var only = Assert.Single(mine);
        Assert.Equal("view.theme", (string?)only!["key"]);
        Assert.Equal("dark", (string?)only["value"]);
        Assert.Equal(2, theirs.Count); // control: B's own rows are readable by B
        Assert.Equal("light", (string?)theirs.Single(i => (string?)i!["key"] == "view.theme")!["value"]);
        Assert.DoesNotContain(mine, i => (string?)i!["key"] == "menu.favorites");
    }

    [Fact] // 9.12: the person is never taken from the request: a person id in the body or query is ignored, only the caller's row changes
    public async Task Preferences_GivenOtherPersonIdInRequest_WhenWriting_ThenOnlyCallersRowWritten()
    {
        var (aId, a) = await Ux.PersonAsync(fx, Alpha, "Ana Writer", BaselineRoles.Technician);
        var (bId, b) = await Ux.PersonAsync(fx, Alpha, "Ben Target", BaselineRoles.Technician);

        var body = Ux.PrefBody("compact", null);
        body["userId"] = bId.ToString();
        body["personId"] = bId.ToString();
        var res = await a.PutAsync($"/api/v1/me/preferences/view.density?userId={bId}&personId={bId}", body);
        // contract assumption: unknown JSON properties and query values are ignored (System.Text.Json default), so the write succeeds for the caller
        await R2.AssertStatusAsync(HttpStatusCode.OK, res);

        Assert.Null(await Ux.PrefAsync(b, "view.density"));
        Assert.Null(await fx.StoredPrefAsync(bId, "view.density"));
        Assert.Equal("compact", (string?)(await Ux.PrefAsync(a, "view.density"))!["value"]);
        Assert.Equal("\"compact\"", (await fx.StoredPrefAsync(aId, "view.density"))!.Value.Value);
    }

    [Fact] // 9.12: an administrator cannot read another person's preferences: no route takes a person id, and a person id in the query is ignored
    public async Task Preferences_GivenAdministrator_WhenReadingAnotherPersonsPreferences_ThenNothingOfTheirsIsReturned()
    {
        var (bId, b) = await Ux.PersonAsync(fx, Alpha, "Ben Private", BaselineRoles.Technician);
        await Ux.SetPrefAsync(b, "menu.favorites", "[\"/assets/transfers\"]");
        var (_, admin) = await Ux.PersonAsync(fx, Alpha, "Ada Prefadmin", BaselineRoles.Administrator);

        var own = await R2.OkJsonAsync(await admin.GetAsync($"/api/v1/me/preferences?userId={bId}&personId={bId}"));
        Assert.Empty(own["items"]!.AsArray()); // the administrator has stored nothing; B's row never appears

        foreach (var path in new[] { $"/api/v1/users/{bId}/preferences", $"/api/v1/me/preferences/{bId}", $"/api/v1/preferences/{bId}", $"/api/v1/preferences?userId={bId}" })
        {
            var res = await admin.GetAsync(path);
            var text = await res.Content.ReadAsStringAsync();
            Assert.False(res.StatusCode == HttpStatusCode.OK, $"{path} answered 200: {text}");
            Assert.DoesNotContain("/assets/transfers", text, StringComparison.Ordinal);
        }

        Assert.Equal("[\"/assets/transfers\"]", ((JsonArray)(await Ux.PrefAsync(b, "menu.favorites"))!["value"]!).ToJsonString()); // control
    }

    [Fact] // M025 floor: as ww_app with app.user_id = B, none of A's rows are visible or updatable and an INSERT for A is refused (RLS WITH CHECK); Bravo context sees nothing
    public async Task PersonPreference_GivenAppRoleWithOtherPersonContext_WhenReadingUpdatingAndInserting_ThenRefused()
    {
        var (aId, a) = await Ux.PersonAsync(fx, Alpha, "Ana Rowowner", BaselineRoles.Technician);
        var (bId, _) = await Ux.PersonAsync(fx, Alpha, "Ben Rowreader", BaselineRoles.Technician);
        await Ux.SetPrefAsync(a, "view.theme", "\"dark\"");
        await Ux.SetPrefAsync(a, "menu.narrow", "true");

        // control: with A's own context the rows are there (the suite proves nothing if they are not)
        var ownCount = await fx.AsPersonAsync(Alpha.OrgId, aId, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.person_preference WHERE user_id = @a", ("a", aId)));
        Assert.Equal(2, ownCount);

        var (seen, total, updated) = await fx.AsPersonAsync(Alpha.OrgId, bId, async c => (
            await Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.person_preference WHERE user_id = @a", ("a", aId)),
            await Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.person_preference WHERE user_id <> @b", ("b", bId)),
            await Sql.ExecAsync(c, "UPDATE app.person_preference SET value = '\"light\"'::jsonb WHERE user_id = @a", ("a", aId))));
        Assert.Equal(0, seen);
        Assert.Equal(0, total);
        Assert.Equal(0, updated);

        var refused = await fx.AsPersonAsync(Alpha.OrgId, bId, c => Sql.RaisesAsync(c, """
            INSERT INTO app.person_preference (org_id, id, user_id, pref_key, value, created_by, updated_by)
            VALUES (@o, uuidv7(), @a, 'view.density', '"compact"'::jsonb, @b, @b)
            """, ("o", Alpha.OrgId), ("a", aId), ("b", bId)));
        Assert.Equal("42501", refused.SqlState);

        // org context alone (no app.user_id) and the other tenant's context: zero rows
        Assert.Equal(0, await fx.AsPersonAsync(Alpha.OrgId, null, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.person_preference")));
        Assert.Equal(0, await fx.AsPersonAsync(fx.Bravo.OrgId, aId, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.person_preference")));
        Assert.Equal(0, await fx.AsPersonAsync(fx.Bravo.OrgId, null, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.person_preference WHERE user_id = @a", ("a", aId))));
        Assert.Equal("\"dark\"", (await fx.StoredPrefAsync(aId, "view.theme"))!.Value.Value); // nothing changed
    }

    [Fact] // M025 grants and catalog: FORCE RLS, policy on org_id and app.user_id, ww_app not owner and no BYPASSRLS, ww_app SELECT/INSERT/UPDATE only, nothing for ww_operator
    public async Task PersonPreference_GivenCatalog_WhenInspected_ThenForcedRlsNotOwnedNoBypassNoDeleteAndNoOperatorGrant()
    {
        await using var c = await fx.OpenAsync(DbRole.Super);
        var rel = (await Sql.RowsAsync(c, """
            SELECT c.relrowsecurity::text, c.relforcerowsecurity::text, pg_get_userbyid(c.relowner)
            FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace WHERE n.nspname = 'app' AND c.relname = 'person_preference'
            """)).Single().Split('|');
        Assert.Equal("True", rel[0], ignoreCase: true);
        Assert.Equal("True", rel[1], ignoreCase: true);
        Assert.NotEqual("ww_app", rel[2]);

        Assert.False(await Sql.ScalarAsync<bool>(c, "SELECT rolbypassrls FROM pg_roles WHERE rolname = 'ww_app'"));
        Assert.False(await Sql.ScalarAsync<bool>(c, "SELECT rolsuper FROM pg_roles WHERE rolname = 'ww_app'"));

        async Task<bool> Priv(string role, string p) => await Sql.ScalarAsync<bool>(c, "SELECT has_table_privilege(@r, 'app.person_preference', @p)", ("r", role), ("p", p));
        Assert.True(await Priv("ww_app", "SELECT"));
        Assert.True(await Priv("ww_app", "INSERT"));
        Assert.True(await Priv("ww_app", "UPDATE"));
        Assert.False(await Priv("ww_app", "DELETE"));
        Assert.False(await Priv("ww_app", "TRUNCATE"));
        foreach (var p in new[] { "SELECT", "INSERT", "UPDATE", "DELETE", "TRUNCATE", "REFERENCES", "TRIGGER" })
        {
            Assert.False(await Priv("ww_operator", p), $"ww_operator must hold no {p} on app.person_preference");
        }

        var policies = await Sql.RowsAsync(c, """
            SELECT coalesce(qual, '-'), coalesce(with_check, '-') FROM pg_policies
            WHERE schemaname = 'app' AND tablename = 'person_preference' AND 'ww_app' = ANY(roles)
            """);
        Assert.NotEmpty(policies);
        Assert.All(policies, p =>
        {
            var parts = p.Split('|');
            foreach (var expr in parts)
            {
                Assert.Contains("app.org_id", expr, StringComparison.Ordinal);
                Assert.Contains("app.user_id", expr, StringComparison.Ordinal);
            }
        });
    }

    [Fact] // floor: every new UX1 endpoint answers 401 without a session
    public async Task UsabilityEndpoints_GivenNoSession_WhenCalled_ThenUnauthenticated()
    {
        var anon = new ApiClient(fx.Api);
        await R2.AssertStatusAsync(HttpStatusCode.Unauthorized, await anon.GetAsync("/api/v1/me/preferences"));
        await R2.AssertStatusAsync(HttpStatusCode.Unauthorized, await anon.PutAsync("/api/v1/me/preferences/view.theme", Ux.PrefBody("dark", null)));
        await R2.AssertStatusAsync(HttpStatusCode.Unauthorized, await anon.GetAsync("/api/v1/me/recents"));
        await R2.AssertStatusAsync(HttpStatusCode.Unauthorized, await anon.PostAsync("/api/v1/me/recents", new { kind = "asset", id = Guid.NewGuid() }));
        await R2.AssertStatusAsync(HttpStatusCode.Unauthorized, await anon.GetAsync("/api/v1/search?q=pump"));
        await R2.AssertStatusAsync(HttpStatusCode.Unauthorized, await anon.PostAsync("/api/v1/notifications/unread", new { ids = new[] { Guid.NewGuid() } }));
        await R2.AssertStatusAsync(HttpStatusCode.Unauthorized, await anon.PostAsync("/api/v1/notifications/read-all", null));
    }
}
