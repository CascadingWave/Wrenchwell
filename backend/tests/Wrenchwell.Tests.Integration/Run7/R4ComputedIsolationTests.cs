using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Isolation;

namespace Wrenchwell.Tests.Integration.Run7;

/// <summary>
/// Run 7 R4, REL-R7-4: tenant isolation over EVERY table, computed from the migrated schema rather than a hand list.
/// (1) the coverage test reads every table of the migrated test database (every non-system schema; relkind r and p;
/// partition children counted once, under their root), classifies it as org-owned (an org_id column, row level security
/// enabled and forced) or platform (no org_id: a short written list with the operator-boundary reason), and fails on an
/// org_id table without forced RLS, an unlisted platform table, a stale list entry or a nullable org_id table missing
/// from the dual-scope list. (2) the generic theory is generated from the same classification: for each org-owned table,
/// as organization A's context, A reads none of any other organization's rows (with a B-context control), UPDATE and
/// DELETE of those rows affect zero rows (or are refused by grant), an INSERT carrying B's org_id is refused, and a
/// no-context read returns zero rows. (3) the negative control: a scratch copy of an org-owned table without RLS leaks
/// through the same check, and a scratch table with RLS is picked up automatically. (4) the API 404 matrix over the
/// GET id routes of the endpoint metadata. (5) the Run 7 additions are in the generated theory.
/// The hand-written theory (StructureIsolationTests.Tables) is NOT replaced: its statements are read as an override map.
/// Every probe statement runs inside a savepoint that is rolled back. Synthetic data only.
/// </summary>
public sealed class R4ComputedIsolationTests(TestDatabase fx, ITestOutputHelper output)
{
    private static readonly TimeSpan Budget = TimeSpan.FromMinutes(5); // AC6

    private Guid Alpha => fx.Alpha.OrgId;

    private Guid Bravo => fx.Bravo.OrgId;

    private void Report(string title, IEnumerable<string> lines)
    {
        var text = new StringBuilder();
        text.AppendLine($"==== {title} ({DateTimeOffset.UtcNow:yyyy-MM-dd HH:mm:ss}Z)");
        foreach (var l in lines) text.AppendLine(l);
        output.WriteLine(text.ToString());
        try
        {
            File.AppendAllText(Path.Combine(TestEnvironment.QaScratch, "rel-r7-4-computed-isolation.txt"), text.ToString());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // the report file is a convenience; the test output carries the same lines
        }
    }

    // ================================================================================================ (1) coverage

    [Fact] // REL-R7-4-AC2/AC3: every table of the migrated schema is classified; org-owned tables all have the four generated cases; platform tables are listed with a reason
    public async Task REL_R7_4_AC2_AC3_GivenMigratedSchema_WhenEveryTableIsClassified_ThenOrgOwnedAreInTheGeneratedTheoryAndPlatformAreListed()
    {
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        var catalog = await R4ComputedIsolation.LoadCatalogAsync(owner, scratchSchema: null);
        var partitions = await R4ComputedIsolation.LoadPartitionsAsync(owner);
        var c = R4ComputedIsolation.Classify(catalog);
        var cases = R4ComputedIsolation.GeneratedCases(c).ToList();

        // the generated theory exercises every org-owned table with the four cases (computed, so it grows with the schema)
        var missing = c.OrgOwned.Where(t => R4ComputedIsolation.CaseKinds.Any(k => !cases.Contains((t.Key, k)))).Select(t => t.Key).ToList();
        // partition children inherit their parent: each child's root must be an org-owned parent of the list
        var orphanPartitions = partitions.Where(p => !c.OrgOwned.Any(t => t.Key == p.Root)).Select(p => $"{p.Child} (root {p.Root})").ToList();

        Report("REL-R7-4 coverage", [
            $"tables (non-partition, relkind r/p): {catalog.Count}",
            $"partition children (counted under their root, not separately): {partitions.Count}",
            $"org-owned (org_id + RLS enabled + forced): {c.OrgOwned.Count} (of which dual-scope, nullable org_id: {c.DualScope.Count})",
            $"platform-listed (no org_id): {c.Platform.Count}",
            $"generated cases (org-owned x {R4ComputedIsolation.CaseKinds.Length}): {cases.Count}",
            $"problems: {c.Problems.Count}",
            .. c.Problems.Select(p => "  PROBLEM " + p),
            .. orphanPartitions.Select(p => "  ORPHAN PARTITION " + p),
            "platform list:",
            .. c.Platform.Select(t => $"  {t.Key}: {R4ComputedIsolation.PlatformTables[t.Key]}"),
            "dual-scope list:",
            .. c.DualScope.Select(t => $"  {t.Key}: {R4ComputedIsolation.DualScopeTables[t.Key]}"),
        ]);

        Assert.True(catalog.Count >= 250, $"expected the migrated schema (262 CREATE TABLE statements by grep), found {catalog.Count} tables");
        Assert.True(c.OrgOwned.Count >= 200, $"expected the tenant tables, found {c.OrgOwned.Count}");
        Assert.Empty(c.Problems);
        Assert.Empty(missing);
        Assert.Empty(orphanPartitions);
        Assert.Equal(catalog.Count, c.OrgOwned.Count + c.Platform.Count); // every table is classified, none skipped
        Assert.True(c.Platform.Count <= 25, $"the platform list must stay short, found {c.Platform.Count}");
    }

    // ================================================================================================ (2) generated theory

    [Fact] // REL-R7-4-AC2/AC6: the generic theory generated from the schema: read, update/delete, insert and no-context per org-owned table; deterministic and within the budget
    public async Task REL_R7_4_AC2_AC6_GivenEveryOrgOwnedTable_WhenTheGeneratedTheoryRuns_ThenNoCrossTenantReadWriteOrInsert()
    {
        // the shared fixture rows plus the AC4 organization's seed (a class, an asset, a team, a work order, a request and a
        // category), so more tables hold another organization's rows; tables still without one are counted, never faked
        await ApiOrgsAsync();
        // K639 (Run 9, disclosed edit): the person-scoped app.person_preference always holds a Bravo row (its administrator's), so the owner control
        // never depends on which earlier test left a preference behind
        await using (var super = await fx.OpenAsync(DbRole.Super))
        {
            await Sql.ExecAsync(super, """
                INSERT INTO app.person_preference (org_id, id, user_id, pref_key, value, created_by, updated_by)
                SELECT @o, uuidv7(), @u, 'filters.qa-k639-isolation', '{"qa": true}'::jsonb, @u, @u
                WHERE NOT EXISTS (SELECT 1 FROM app.person_preference WHERE org_id = @o AND user_id = @u AND pref_key = 'filters.qa-k639-isolation')
                """, ("o", Bravo), ("u", fx.Bravo.AdminId));
        }

        var watch = Stopwatch.StartNew();
        List<CatalogTable> orgOwned;
        await using (var owner = await fx.OpenAsync(DbRole.Owner))
        {
            orgOwned = R4ComputedIsolation.Classify(await R4ComputedIsolation.LoadCatalogAsync(owner, scratchSchema: null)).OrgOwned;
        }

        var overrides = R4ComputedIsolation.HandOverrides();
        var results = new List<TableOutcome>();
        await using (var probe = await IsolationProbe.OpenAsync(fx))
        {
            foreach (var t in orgOwned) results.Add(await probe.CheckAsync(t, Alpha, Bravo, overrides));
        }

        watch.Stop();
        var red = results.Where(r => r.Red).ToList();
        var noB = results.Count(r => !r.HasBRow);
        var notes = results.SelectMany(r => r.Cases.Where(x => x.Ok && x.Detail.Contains("trigger", StringComparison.Ordinal)).Select(x => $"{r.Table} {x.Case}: {x.Detail}")).ToList();
        var grant = results.SelectMany(r => r.Cases).Count(x => x.Ok && x.Detail.Contains("42501", StringComparison.Ordinal));
        Report("REL-R7-4 generated theory", [
            $"org-owned tables: {results.Count}; cases: {results.Sum(r => r.Cases.Count)}; red tables: {red.Count}; elapsed: {watch.Elapsed.TotalSeconds:0.0} s (budget {Budget.TotalMinutes} min)",
            $"no B row available (zero-row read accepted, recorded): {noB}",
            $"override statements from StructureIsolationTests.Tables run: {results.Count(r => r.Cases.Any(x => x.Detail.Contains("override", StringComparison.Ordinal)))}",
            $"cases refused by grant (42501): {grant}",
            $"cases refused by a trigger before the policy (listed): {notes.Count}",
            .. notes.Select(n => "  TRIGGER " + n),
            .. red.SelectMany(r => r.Cases.Where(x => !x.Ok).Select(x => $"  RED {r.Table} [{r.BSource}] {x.Case}: {x.Detail}")),
            "per table:",
            .. results.Select(r => $"  {r.Table} [{r.BSource}] " + string.Join("; ", r.Cases.Select(x => $"{x.Case}={(x.Ok ? "ok" : "RED")} {x.Detail}"))),
        ]);

        Assert.True(results.Count >= 200, $"expected the tenant tables, found {results.Count}");
        Assert.True(red.Count == 0, "cross-tenant isolation RED:\n" + string.Join("\n", red.SelectMany(r => r.Cases.Where(x => !x.Ok).Select(x => $"{r.Table} [{r.BSource}] {x.Case}: {x.Detail}"))));
        Assert.True(watch.Elapsed < Budget, $"the generated theory took {watch.Elapsed} (budget {Budget})");
    }

    // ================================================================================================ (3) negative control

    [Fact] // REL-R7-4-AC1: a scratch org-owned table WITH RLS (absent from the override map) is picked up and passes; a scratch copy WITHOUT RLS is flagged by the coverage and leaks through every case of the same check
    public async Task REL_R7_4_AC1_GivenScratchTables_WhenCoverageAndCheckRun_ThenTheRlsTableIsPickedUpAndTheCopyWithoutRlsFails()
    {
        var schema = "r4ciso_" + Guid.NewGuid().ToString("N")[..12];
        await using (var owner = await fx.OpenAsync(DbRole.Owner))
        {
            var policy = await Sql.RowsAsync(owner, "SELECT qual || '|' || with_check FROM pg_policies WHERE schemaname = 'app' AND tablename = 'role' AND policyname = 'ww_tenant_isolation'");
            Assert.Single(policy);
            var parts = policy[0].Split('|');
            await Sql.ExecAsync(owner, $"CREATE SCHEMA {schema}");
            await Sql.ExecAsync(owner, $"GRANT USAGE ON SCHEMA {schema} TO ww_app");
            foreach (var t in new[] { "leaky", "guarded" })
            {
                await Sql.ExecAsync(owner, $"CREATE TABLE {schema}.{t} (LIKE app.role INCLUDING DEFAULTS)");
                await Sql.ExecAsync(owner, $"GRANT SELECT, INSERT, UPDATE, DELETE ON {schema}.{t} TO ww_app");
            }

            await Sql.ExecAsync(owner, $"ALTER TABLE {schema}.guarded ENABLE ROW LEVEL SECURITY");
            await Sql.ExecAsync(owner, $"ALTER TABLE {schema}.guarded FORCE ROW LEVEL SECURITY");
            await Sql.ExecAsync(owner, $"CREATE POLICY ww_tenant_isolation ON {schema}.guarded FOR ALL TO ww_app USING ({parts[0]}) WITH CHECK ({parts[1]})");
        }

        try
        {
            await using (var super = await fx.OpenAsync(DbRole.Super))
            {
                // the rows of every organization (the superuser is not subject to RLS)
                Assert.True(await Sql.ExecAsync(super, $"INSERT INTO {schema}.leaky SELECT * FROM app.role") > 0);
                Assert.True(await Sql.ExecAsync(super, $"INSERT INTO {schema}.guarded SELECT * FROM app.role") > 0);
            }

            Classification c;
            await using (var owner = await fx.OpenAsync(DbRole.Owner))
            {
                c = R4ComputedIsolation.Classify(await R4ComputedIsolation.LoadCatalogAsync(owner, schema));
            }

            var guarded = Assert.Single(c.OrgOwned, t => t.Key == $"{schema}.guarded");
            Assert.DoesNotContain(c.OrgOwned, t => t.Key == $"{schema}.leaky");
            Assert.Contains(c.Problems, p => p.StartsWith($"{schema}.leaky:", StringComparison.Ordinal)); // the coverage test fails on it
            var cases = R4ComputedIsolation.GeneratedCases(c).Where(x => x.Table == guarded.Key).Select(x => x.Kind).ToList();
            Assert.Equal(R4ComputedIsolation.CaseKinds, cases); // picked up automatically with the four cases
            var overrides = R4ComputedIsolation.HandOverrides();
            Assert.False(overrides.ContainsKey(guarded.Key));

            var leakyTable = guarded with { Name = "leaky", Rls = false, ForceRls = false };
            TableOutcome okResult, leakResult;
            await using (var probe = await IsolationProbe.OpenAsync(fx))
            {
                okResult = await probe.CheckAsync(guarded, Alpha, Bravo, overrides);
                leakResult = await probe.CheckAsync(leakyTable, Alpha, Bravo, overrides);
            }

            Report("REL-R7-4 negative control", [
                $"scratch schema {schema}",
                $"guarded (RLS): red={okResult.Red} " + string.Join("; ", okResult.Cases.Select(x => $"{x.Case}={(x.Ok ? "ok" : "RED")} {x.Detail}")),
                $"leaky (no RLS): red={leakResult.Red} " + string.Join("; ", leakResult.Cases.Select(x => $"{x.Case}={(x.Ok ? "ok" : "RED")} {x.Detail}")),
                $"coverage problem: {c.Problems.First(p => p.StartsWith($"{schema}.leaky:", StringComparison.Ordinal))}",
            ]);

            Assert.True(okResult.HasBRow, "control: the guarded scratch table holds rows of other organizations");
            Assert.False(okResult.Red, "the scratch table with RLS must pass: " + string.Join("; ", okResult.Cases.Where(x => !x.Ok).Select(x => x.Case + " " + x.Detail)));
            // the same check function must fail every case on the copy without RLS (if it does not, the suite proves nothing)
            Assert.Equal(R4ComputedIsolation.CaseKinds, leakResult.Cases.Where(x => !x.Ok).Select(x => x.Case).ToArray());
        }
        finally
        {
            await using var owner = await fx.OpenAsync(DbRole.Owner);
            await Sql.ExecAsync(owner, $"DROP SCHEMA IF EXISTS {schema} CASCADE");
        }
    }

    // ================================================================================================ (5) Run 7 additions

    [Fact] // REL-R7-4-AC5: the Run 7 tables (report_export_request M080; import_batch with column_map M079 and the users import rows) are org-owned and pass the generated cases
    public async Task REL_R7_4_AC5_GivenRun7Tables_WhenClassified_ThenInTheGeneratedTheoryAndGreen()
    {
        string[] run7 = ["app.report_export_request", "app.import_batch", "app.import_row_result"];
        Classification c;
        await using (var owner = await fx.OpenAsync(DbRole.Owner))
        {
            c = R4ComputedIsolation.Classify(await R4ComputedIsolation.LoadCatalogAsync(owner, scratchSchema: null));
            Assert.Equal(1L, await Sql.ScalarAsync<long>(owner, "SELECT count(*) FROM pg_attribute WHERE attrelid = 'app.import_batch'::regclass AND attname = 'column_map' AND NOT attisdropped"));
        }

        var cases = R4ComputedIsolation.GeneratedCases(c).ToList();
        var lines = new List<string>();
        await using (var probe = await IsolationProbe.OpenAsync(fx))
        {
            foreach (var key in run7)
            {
                var t = Assert.Single(c.OrgOwned, x => x.Key == key);
                Assert.Equal(R4ComputedIsolation.CaseKinds, cases.Where(x => x.Table == key).Select(x => x.Kind).ToArray());
                var r = await probe.CheckAsync(t, Alpha, Bravo, R4ComputedIsolation.HandOverrides());
                lines.Add($"{key} [{r.BSource}] " + string.Join("; ", r.Cases.Select(x => $"{x.Case}={(x.Ok ? "ok" : "RED")} {x.Detail}")));
                Assert.False(r.Red, $"{key}: " + string.Join("; ", r.Cases.Where(x => !x.Ok).Select(x => x.Case + " " + x.Detail)));
            }
        }

        Report("REL-R7-4 AC5 Run 7 tables", lines);
    }

    // ================================================================================================ (4) API 404 matrix

    /// <summary>
    /// The sample: GET id routes of the endpoint metadata (pattern ending "/{id:guid}", one route parameter) mapped to the table
    /// their id comes from. A route of the inventory that is not in this map is listed as unsampled; a map key that is not in
    /// the inventory fails the test (the sample must stay true to the metadata).
    /// </summary>
    private static readonly Dictionary<string, string> RouteTables = new(StringComparer.Ordinal)
    {
        ["/api/v1/users/{id:guid}"] = "app.app_user",
        ["/api/v1/roles/{id:guid}"] = "app.role",
        ["/api/v1/sites/{id:guid}"] = "app.site",
        ["/api/v1/locations/{id:guid}"] = "app.location_node",
        ["/api/v1/asset-classes/{id:guid}"] = "app.asset_class",
        ["/api/v1/assets/{id:guid}"] = "app.asset",
        ["/api/v1/teams/{id:guid}"] = "app.team",
        ["/api/v1/work-orders/{id:guid}"] = "app.work_order",
        ["/api/v1/requests/{id:guid}"] = "app.work_request",
        ["/api/v1/admin/requests/categories/{id:guid}"] = "app.request_category",
        ["/api/v1/admin/requests/intake-links/{id:guid}"] = "app.intake_link",
        ["/api/v1/imports/{id:guid}"] = "app.import_batch",
        ["/api/v1/reports/exports/{id:guid}"] = "app.report_export_request",
        ["/api/v1/reports/saved/{id:guid}"] = "app.saved_report",
        ["/api/v1/meters/{id:guid}"] = "app.meter",
        ["/api/v1/custody/{id:guid}"] = "app.custody_record",
        ["/api/v1/service-accounts/{id:guid}"] = "app.service_account",
        ["/api/v1/parts/{id:guid}"] = "app.part",
        ["/api/v1/purchasing/vendors/{id:guid}"] = "app.vendor",
        ["/api/v1/checklists/templates/{id:guid}"] = "app.checklist_template",
        ["/api/v1/projects/{id:guid}"] = "app.project",
        ["/api/v1/jobs/{id:guid}"] = "app.background_job_record",
    };

    private sealed record ApiOrgs(ApprovalOrg A, ApprovalOrg B);

    private static readonly SemaphoreSlim ApiGate = new(1, 1);
    private static ApiOrgs? _apiOrgs;

    /// <summary>Two fresh organizations; A gets a class, an asset, a team, a work order, an intake link with a request and a request category.</summary>
    private async Task<ApiOrgs> ApiOrgsAsync()
    {
        await ApiGate.WaitAsync();
        try
        {
            if (_apiOrgs is not null) return _apiOrgs;
            var a = await R2.OrgAsync(fx, "r4ciso-a");
            var b = await R2.OrgAsync(fx, "r4ciso-b");
            var o = a.Org;
            var cls = await fx.ClassAsync(o.OrgId, "R4CI secret class");
            var asset = await fx.AssetAsync(o.OrgId, cls, o.SiteId, "R4CI-1");
            var tag = Guid.NewGuid().ToString("N")[..8]; // qr_code CHECK: exactly 12 characters
            await fx.AsAppAsync(o.OrgId, c => Sql.ExecAsync(c, """
                WITH v AS (
                  SELECT (SELECT v.id FROM app.config_list_value v JOIN app.config_list l ON l.id = v.list_id
                          WHERE l.owning_area = 'work_orders' AND l.name_normalized = 'work order type' AND v.code = 'corrective') AS type_id,
                         (SELECT v.id FROM app.config_list_value v JOIN app.config_list l ON l.id = v.list_id
                          WHERE l.owning_area = 'work_orders' AND l.name_normalized = 'work order priority' AND v.code = 'routine') AS priority_id),
                t AS (
                  INSERT INTO app.team (org_id, id, name, site_id, created_by, updated_by)
                  VALUES (@o, uuidv7(), 'R4CI secret crew', @site, @admin, @admin) RETURNING id),
                wo AS (
                  INSERT INTO app.work_order (org_id, id, number, title, site_id, location_id, type_id, closeout_level, priority_id, qr_code, created_by, updated_by)
                  SELECT @o, uuidv7(), 'R4CI-000001', 'R4CI secret order', @site, @site, v.type_id, 'breakdown', v.priority_id, @qr, @admin, @admin FROM v
                  RETURNING id, priority_id),
                line AS (
                  INSERT INTO app.work_order_asset (org_id, id, work_order_id, asset_id, sequence, created_by, updated_by)
                  SELECT @o, uuidv7(), wo.id, @asset, 1, @admin, @admin FROM wo RETURNING id),
                ev AS (
                  INSERT INTO app.work_order_status_event (org_id, id, work_order_id, to_status, transition, occurred_at, actor_user_id, created_by, updated_by)
                  SELECT @o, uuidv7(), wo.id, 'draft', 'create', now(), @admin, @admin, @admin FROM wo RETURNING id)
                INSERT INTO app.work_order_clock (org_id, id, work_order_id, priority_value_id, created_by, updated_by)
                SELECT @o, uuidv7(), wo.id, wo.priority_id, @admin, @admin FROM wo
                """, ("o", o.OrgId), ("asset", asset), ("admin", o.AdminId), ("site", o.SiteId), ("qr", "R4ci" + tag)), commit: true);
            await fx.AsAppAsync(o.OrgId, c => Sql.ExecAsync(c, """
                WITH l AS (
                  INSERT INTO app.intake_link (org_id, id, site_id, label, token_hash, scope_location_id, created_by, updated_by)
                  VALUES (@o, uuidv7(), @site, 'R4CI poster', sha256(convert_to(gen_random_uuid()::text, 'UTF8')), @site, @admin, @admin) RETURNING id),
                r AS (
                  INSERT INTO app.work_request (org_id, id, reference_code, status, source, site_id, location_id, description, submitted_description,
                                                requester_kind, contact_id, intake_link_id, submitted_at, created_by, updated_by)
                  SELECT @o, @rid, 'R4CI0001', 'awaiting_confirmation', 'link', @site, @site, 'R4CI secret leak', 'R4CI secret leak',
                         'contact', @cid, l.id, now(), @admin, @admin FROM l RETURNING id),
                rc AS (
                  INSERT INTO app.request_contact (org_id, id, request_id, contact_name, contact_email, created_by, updated_by)
                  SELECT @o, @cid, r.id, 'R4CI caller', 'r4ci.caller@example.test', @admin, @admin FROM r RETURNING id)
                INSERT INTO app.request_status_history (org_id, id, request_id, to_status, transition, actor_kind, occurred_at, created_by, updated_by)
                SELECT @o, uuidv7(), r.id, 'awaiting_confirmation', 'submit_public', 'contact', now(), @admin, @admin FROM r
                """, ("o", o.OrgId), ("rid", Guid.CreateVersion7()), ("cid", Guid.CreateVersion7()), ("admin", o.AdminId), ("site", o.SiteId)), commit: true);
            await fx.AsAppAsync(o.OrgId, c => Sql.ExecAsync(c, """
                WITH cat AS (
                  INSERT INTO app.request_category (org_id, id, name, created_by, updated_by)
                  VALUES (@o, uuidv7(), 'R4CI secret category', @admin, @admin) RETURNING id)
                INSERT INTO app.request_category_version (org_id, id, category_id, version, fields, created_by, updated_by)
                SELECT @o, uuidv7(), cat.id, 1, '[]'::jsonb, @admin, @admin FROM cat
                """, ("o", o.OrgId), ("admin", o.AdminId)), commit: true);
            _apiOrgs = new ApiOrgs(a, b);
            return _apiOrgs;
        }
        finally
        {
            ApiGate.Release();
        }
    }

    private static string Normalised(string body)
    {
        if (JsonNode.Parse(body) is not JsonObject o) return body;
        o.Remove("traceId"); // the request reference differs per request by design
        return o.ToJsonString();
    }

    [Fact] // REL-R7-4-AC4: B's user requesting A's id on a sampled GET id route per module answers 404 with the body of a random missing id (owner-context control: A's own admin gets 200)
    public async Task REL_R7_4_AC4_GivenSampledIdRoutes_WhenBRequestsAsIds_ThenEach404WithTheBodyOfAMissingId()
    {
        var orgs = await ApiOrgsAsync();
        var endpoints = fx.Api.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().ToList();
        var idRoutes = endpoints
            .Where(e => (e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? []).Contains("GET")
                        && (e.RoutePattern.RawText ?? string.Empty).EndsWith("/{id:guid}", StringComparison.Ordinal)
                        && e.RoutePattern.Parameters.Count == 1
                        && !(e.RoutePattern.RawText ?? string.Empty).StartsWith("/api/v1/operator/", StringComparison.Ordinal)) // operator realm: OperatorBoundaryTests
            .Select(e => e.RoutePattern.RawText!).Distinct().Order(StringComparer.Ordinal).ToList();
        static string Module(string route) => route["/api/v1/".Length..].Split('/')[0];

        var stale = RouteTables.Keys.Where(k => !idRoutes.Contains(k)).ToList();
        Assert.True(stale.Count == 0, "sample routes not in the endpoint inventory: " + string.Join(", ", stale));

        var owners = new[] { orgs.A.Org.OrgId, Alpha, Bravo };
        var requester = await fx.AdminAsync(orgs.B);
        async Task<ApiClient> OwnerAdminAsync(Guid org) =>
            org == orgs.A.Org.OrgId ? await fx.AdminAsync(orgs.A) : org == Alpha ? await fx.SessionAsync(fx.Alpha.Code, fx.Alpha.AdminEmail) : await fx.SessionAsync(fx.Bravo.Code, fx.Bravo.AdminEmail);

        var lines = new List<string>();
        var failures = new List<string>();
        var proven = new List<string>();
        await using var super = await fx.OpenAsync(DbRole.Super);
        foreach (var route in idRoutes)
        {
            if (!RouteTables.TryGetValue(route, out var table))
            {
                lines.Add($"unsampled (no table mapping): {route}");
                continue;
            }

            var row = await Sql.RowsAsync(super, $"SELECT org_id::text || '|' || id::text FROM {table} WHERE org_id = ANY(@owners) ORDER BY array_position(@owners, org_id), id LIMIT 1", ("owners", owners));
            if (row.Count == 0)
            {
                lines.Add($"no row available (owner orgs hold no {table} row): {route}");
                continue;
            }

            var ownerOrg = Guid.Parse(row[0].Split('|')[0]);
            var id = Guid.Parse(row[0].Split('|')[1]);
            var path = route.Replace("{id:guid}", id.ToString(), StringComparison.Ordinal);
            var control = await (await OwnerAdminAsync(ownerOrg)).GetAsync(path);
            var cross = await requester.GetAsync(path);
            var missing = await requester.GetAsync(route.Replace("{id:guid}", Guid.CreateVersion7().ToString(), StringComparison.Ordinal));
            var crossBody = await cross.Content.ReadAsStringAsync();
            var missingBody = await missing.Content.ReadAsStringAsync();
            var line = $"{Module(route)} {route} ({table}): owner={(int)control.StatusCode} cross={(int)cross.StatusCode} missing={(int)missing.StatusCode}";
            if (control.StatusCode != HttpStatusCode.OK)
            {
                lines.Add(line + " -> control not met (owner's admin does not get 200), not counted");
                continue;
            }

            var same = missing.StatusCode == HttpStatusCode.NotFound && cross.StatusCode == HttpStatusCode.NotFound
                       && Normalised(crossBody) == Normalised(missingBody)
                       && cross.Content.Headers.ContentType?.MediaType == missing.Content.Headers.ContentType?.MediaType;
            lines.Add(line + (same ? " -> 404 identical body" : $" -> RED cross body {crossBody} vs missing body {missingBody}"));
            if (same) proven.Add(route);
            else failures.Add($"{route}: cross {(int)cross.StatusCode} {crossBody} / missing {(int)missing.StatusCode} {missingBody}");
        }

        var modules = proven.Select(Module).Distinct().ToList();
        Report("REL-R7-4 API 404 matrix", [
            $"GET id routes in the endpoint inventory (tenant realm): {idRoutes.Count} across {idRoutes.Select(Module).Distinct().Count()} modules",
            $"sample map: {RouteTables.Count}; proven 404-identical: {proven.Count} across {modules.Count} modules ({string.Join(", ", modules)}); red: {failures.Count}",
            .. lines,
        ]);

        Assert.True(failures.Count == 0, "API 404 matrix RED:\n" + string.Join("\n", failures));
        Assert.True(proven.Count >= 8 && modules.Count >= 6, $"expected a sampled route per module (at least 8 routes over 6 modules), proven {proven.Count} over {modules.Count}");
    }
}

/// <summary>One table of the catalog, with the application role's table privileges.</summary>
public sealed record CatalogTable(string Schema, string Name, bool Rls, bool ForceRls, bool HasOrgId, bool OrgIdNullable, bool AppSelect, bool AppInsert, bool AppUpdate, bool AppDelete)
{
    public string Key => $"{Schema}.{Name}";

    public string Ident => $"\"{Schema}\".\"{Name}\"";
}

public sealed record Classification(List<CatalogTable> OrgOwned, List<CatalogTable> Platform, List<CatalogTable> DualScope, List<string> Problems);

public sealed record CaseOutcome(string Case, bool Ok, string Detail);

public sealed record TableOutcome(string Table, string BSource, bool HasBRow, List<CaseOutcome> Cases)
{
    public bool Red => Cases.Any(c => !c.Ok);
}

/// <summary>REL-R7-4: the schema-computed isolation inventory (catalog, classification, generated cases, hand overrides).</summary>
public static class R4ComputedIsolation
{
    public static readonly string[] CaseKinds = ["read", "update_delete", "insert", "no_context"];

    /// <summary>Tables without org_id, each with the operator-boundary reason. Short by design: a new tenant table never belongs here.</summary>
    public static readonly IReadOnlyDictionary<string, string> PlatformTables = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["platform.__ef_migrations_history"] = "migration ledger of the installation; no tenant data; no ww_app grant",
        ["platform.organization"] = "the tenant registry itself (one row per organization); read through the registry path, not by tenant context",
        ["platform.provisioning_template"] = "operator-managed provisioning templates applied to a new tenant; operator realm",
        ["platform.installation_profile"] = "the one installation profile of the deployment; read-only to ww_app",
        ["platform.upgrade_record"] = "installation upgrade history; operator realm, no ww_app grant",
        ["platform.platform_job_record"] = "installation-level job ledger (platform jobs, no organization); ww_app records platform jobs",
        ["platform.operator"] = "operator realm (PLT-43): operator accounts, no ww_app grant",
        ["platform.operator_credential"] = "operator realm (PLT-43): operator credentials, no ww_app grant",
        ["platform.operator_mfa_factor"] = "operator realm (PLT-43): operator MFA factors, no ww_app grant",
        ["platform.operator_recovery_code"] = "operator realm (PLT-43): operator recovery codes, no ww_app grant",
        ["platform.operator_session"] = "operator realm (PLT-43): operator sessions, no ww_app grant",
        ["platform.operator_password_reset_request"] = "operator realm (PLT-43): operator password resets, no ww_app grant",
        ["platform.operator_action_log"] = "operator realm (PLT-43): the operator's own action log, no ww_app grant",
        ["platform.pack"] = "platform rule packs shipped with the product; read-only catalogue to tenants",
        ["platform.pack_content_version"] = "platform rule pack content versions; read-only catalogue to tenants",
        ["platform.pack_flag_definition"] = "platform rule pack flag definitions; read-only catalogue to tenants",
        ["platform.notification_type"] = "platform catalogue of notification kinds; read-only to tenants",
        ["platform.import_template"] = "platform catalogue of import templates; read-only to tenants",
        ["platform.permission"] = "platform catalogue of permissions (roles are per tenant, permissions are product-wide); read-only",
        ["rules.record_type"] = "platform catalogue of retention record types; read-only to tenants (per-tenant policies live in rules.retention_policy)",
    };

    /// <summary>Org-owned tables whose org_id is nullable: NULL rows are platform defaults visible to every tenant by design; tenant rows are in the generated theory.</summary>
    public static readonly IReadOnlyDictionary<string, string> DualScopeTables = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["app.notification_template"] = "platform default templates (org_id NULL) with per-tenant overrides",
        ["platform.backup_restore_record"] = "installation backups (org_id NULL) and per-tenant restores; no ww_app grant",
        ["rules.retention_policy"] = "platform default retention policies (org_id NULL) with per-tenant overrides",
        ["rules.rule_set"] = "platform pack rule sets (org_id NULL) with per-tenant rule sets",
        ["rules.rule_value"] = "platform pack rule values (org_id NULL) with per-tenant values",
    };

    public static async Task<List<CatalogTable>> LoadCatalogAsync(NpgsqlConnection conn, string? scratchSchema)
    {
        await using var cmd = new NpgsqlCommand("""
            SELECT n.nspname::text, c.relname::text, c.relrowsecurity, c.relforcerowsecurity, a.attname IS NOT NULL, coalesce(NOT a.attnotnull, false),
                   has_table_privilege('ww_app', c.oid, 'SELECT'), has_table_privilege('ww_app', c.oid, 'INSERT'),
                   has_table_privilege('ww_app', c.oid, 'UPDATE'), has_table_privilege('ww_app', c.oid, 'DELETE')
            FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
            LEFT JOIN pg_attribute a ON a.attrelid = c.oid AND a.attname = 'org_id' AND a.attnum > 0 AND NOT a.attisdropped
            WHERE c.relkind IN ('r', 'p') AND NOT c.relispartition
              AND n.nspname NOT IN ('pg_catalog', 'information_schema', 'test_support') AND n.nspname !~ '^pg_'
              AND (n.nspname !~ '^r4ciso_' OR n.nspname = @scratch)
            ORDER BY 1, 2
            """, conn);
        cmd.Parameters.AddWithValue("scratch", scratchSchema ?? string.Empty);
        await using var r = await cmd.ExecuteReaderAsync();
        var list = new List<CatalogTable>();
        while (await r.ReadAsync())
        {
            list.Add(new CatalogTable(r.GetString(0), r.GetString(1), r.GetBoolean(2), r.GetBoolean(3), r.GetBoolean(4), r.GetBoolean(5),
                r.GetBoolean(6), r.GetBoolean(7), r.GetBoolean(8), r.GetBoolean(9)));
        }

        return list;
    }

    public static async Task<List<(string Child, string Root)>> LoadPartitionsAsync(NpgsqlConnection conn)
    {
        var rows = await Sql.RowsAsync(conn, """
            SELECT n.nspname || '.' || c.relname, rn.nspname || '.' || rc.relname
            FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
            JOIN pg_class rc ON rc.oid = pg_partition_root(c.oid) JOIN pg_namespace rn ON rn.oid = rc.relnamespace
            WHERE c.relispartition AND c.relkind IN ('r', 'p') AND n.nspname !~ '^r4ciso_' AND n.nspname <> 'test_support'
            ORDER BY 1
            """);
        return rows.Select(x => x.Split('|')).Select(p => (p[0], p[1])).ToList();
    }

    public static Classification Classify(IReadOnlyList<CatalogTable> catalog)
    {
        var orgOwned = new List<CatalogTable>();
        var platform = new List<CatalogTable>();
        var dual = new List<CatalogTable>();
        var problems = new List<string>();
        foreach (var t in catalog)
        {
            if (t.HasOrgId)
            {
                if (!(t.Rls && t.ForceRls))
                {
                    problems.Add($"{t.Key}: has org_id but row level security is not enabled and forced (rls={t.Rls}, force={t.ForceRls})");
                    continue;
                }

                if (PlatformTables.ContainsKey(t.Key)) problems.Add($"{t.Key}: on the platform list but carries org_id");
                orgOwned.Add(t);
                if (t.OrgIdNullable)
                {
                    if (DualScopeTables.ContainsKey(t.Key)) dual.Add(t);
                    else problems.Add($"{t.Key}: nullable org_id but not on the dual-scope list");
                }
                else if (DualScopeTables.ContainsKey(t.Key))
                {
                    problems.Add($"{t.Key}: on the dual-scope list but org_id is NOT NULL");
                }
            }
            else if (PlatformTables.ContainsKey(t.Key))
            {
                platform.Add(t);
            }
            else
            {
                problems.Add($"{t.Key}: no org_id and not on the platform list (an unlisted table: classify it)");
            }
        }

        var keys = catalog.Select(t => t.Key).ToHashSet(StringComparer.Ordinal);
        problems.AddRange(PlatformTables.Keys.Where(k => !keys.Contains(k)).Select(k => $"{k}: platform list entry with no table (stale)"));
        problems.AddRange(DualScopeTables.Keys.Where(k => !keys.Contains(k)).Select(k => $"{k}: dual-scope list entry with no table (stale)"));
        return new Classification(orgOwned, platform, dual, problems);
    }

    /// <summary>The generated theory: four cases per org-owned table, computed from the classification (never a hand list).</summary>
    public static IEnumerable<(string Table, string Kind)> GeneratedCases(Classification c) =>
        c.OrgOwned.SelectMany(t => CaseKinds.Select(k => (t.Key, k)));

    /// <summary>The hand statements of StructureIsolationTests.Tables (kept there; read here as the override map), keyed app.&lt;table&gt;.</summary>
    public static Dictionary<string, string> HandOverrides()
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var row in ((System.Collections.IEnumerable)StructureIsolationTests.Tables).Cast<ITheoryDataRow>())
        {
            var d = row.GetData();
            map["app." + (string)d[0]!] = (string)d[1]!;
        }

        return map;
    }
}

/// <summary>
/// The check function of the generated theory: a superuser connection to find another organization's rows (it is not subject
/// to RLS), one ww_app connection whose every probe sets the tenant context inside a savepoint, and one ww_app connection that
/// never sets a context. Every probe is rolled back to its savepoint, so no case changes data or leaks state into the next.
/// </summary>
public sealed class IsolationProbe : IAsyncDisposable
{
    private readonly NpgsqlConnection _super;
    private readonly NpgsqlConnection _ctx;
    private readonly NpgsqlTransaction _ctxTx;
    private readonly NpgsqlConnection _none;
    private readonly NpgsqlTransaction _noneTx;

    private IsolationProbe(NpgsqlConnection super, NpgsqlConnection ctx, NpgsqlTransaction ctxTx, NpgsqlConnection none, NpgsqlTransaction noneTx)
    {
        _super = super;
        _ctx = ctx;
        _ctxTx = ctxTx;
        _none = none;
        _noneTx = noneTx;
    }

    public static async Task<IsolationProbe> OpenAsync(TestDatabase fx)
    {
        var super = await fx.OpenAsync(DbRole.Super);
        var ctx = await fx.OpenAsync(DbRole.App);
        var ctxTx = await ctx.BeginTransactionAsync();
        await Sql.ExecAsync(ctx, "SET LOCAL statement_timeout = '60s'");
        var none = await fx.OpenAsync(DbRole.App);
        var noneTx = await none.BeginTransactionAsync();
        await Sql.ExecAsync(none, "SET LOCAL statement_timeout = '60s'");
        return new IsolationProbe(super, ctx, ctxTx, none, noneTx);
    }

    public async ValueTask DisposeAsync()
    {
        await _ctxTx.RollbackAsync();
        await _noneTx.RollbackAsync();
        await _ctx.DisposeAsync();
        await _none.DisposeAsync();
        await _super.DisposeAsync();
    }

    private static async Task<(long Value, PostgresException? Error)> RunAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid? context, Guid? user, string sql, bool scalar,
        params (string Name, object? Value)[] p)
    {
        await tx.SaveAsync("probe");
        try
        {
            if (context is { } o) await Sql.ExecAsync(conn, "SELECT set_config('app.org_id', @o, true)", ("o", o.ToString()));
            // K8-133 (Run 8): the per-person control's owner (set inside the savepoint; the rollback below clears it). Rebase onto Run 8: K639 below
            // (Run 9) supersedes the conditional set - it sets app.user_id for every probe, the owner when given and empty otherwise
            // K639 (Run 9, disclosed edit of the Run 7 harness): a per-person policy (ww_person_isolation, M025) also needs app.user_id; it is set
            // explicitly for every probe (empty when the table is not person-scoped), so no earlier probe or test can leave it behind
            await Sql.ExecAsync(conn, "SELECT set_config('app.user_id', @u, true)", ("u", user?.ToString() ?? string.Empty));
            var v = scalar ? await Sql.ScalarAsync<long>(conn, sql, p) : await Sql.ExecAsync(conn, sql, p);
            return (v, null);
        }
        catch (PostgresException ex)
        {
            return (-1, ex);
        }
        finally
        {
            await tx.RollbackAsync("probe");
        }
    }

    private static bool InTrigger(PostgresException e) => e.Where?.Contains("PL/pgSQL function", StringComparison.Ordinal) == true;

    private static string Describe(PostgresException e) => $"{e.SqlState} {e.MessageText}" + (InTrigger(e) ? $" (trigger: {e.Where!.Split('\n')[0]})" : string.Empty);

    /// <summary>Zero rows reached, or refused by grant (42501), or refused by a trigger before the statement reached a row (listed).</summary>
    private static CaseOutcome ZeroOrRefused(string name, (long Value, PostgresException? Error) r, string what)
    {
        if (r.Error is null) return new CaseOutcome(name, r.Value == 0, r.Value == 0 ? $"{what} 0" : $"{what} REACHED {r.Value} row(s) of other organizations");
        if (r.Error.SqlState == PostgresErrorCodes.InsufficientPrivilege) return new CaseOutcome(name, true, $"{what} refused 42501");
        if (InTrigger(r.Error)) return new CaseOutcome(name, true, $"{what} refused by trigger {Describe(r.Error)}");
        return new CaseOutcome(name, false, $"{what} unexpected error {Describe(r.Error)}");
    }

    public async Task<TableOutcome> CheckAsync(CatalogTable t, Guid alpha, Guid bravo, IReadOnlyDictionary<string, string> overrides)
    {
        var T = t.Ident;
        // B: Bravo when it holds rows, else the first other organization holding rows, else Alpha (then A is Bravo)
        var pick = await Sql.RowsAsync(_super, $"""
            SELECT coalesce((SELECT @bravo::uuid WHERE EXISTS (SELECT 1 FROM {T} WHERE org_id = @bravo))::text, 'null') || '|' ||
                   coalesce((SELECT org_id FROM {T} WHERE org_id IS NOT NULL AND org_id <> @alpha ORDER BY org_id LIMIT 1)::text, 'null') || '|' ||
                   (EXISTS (SELECT 1 FROM {T} WHERE org_id = @alpha))::text
            """, ("bravo", bravo), ("alpha", alpha));
        var parts = pick[0].Split('|');
        Guid? b = parts[0] != "null" ? Guid.Parse(parts[0]) : parts[1] != "null" ? Guid.Parse(parts[1]) : parts[2] == "true" ? alpha : null;
        var hasB = b is not null;
        var source = b is null ? "no B row available" : b == bravo ? "B=Bravo" : b == alpha ? "B=Alpha, A=Bravo" : "B=other org";
        var bOrg = b ?? bravo;
        var a = bOrg == alpha ? bravo : alpha;
        var cases = new List<CaseOutcome>();

        // K639: a table whose policy reads app.user_id (person-scoped, e.g. app.person_preference) is probed as a person: the cross-tenant cases
        // as a person of A (deterministic: the lowest user id of A), the owner control as the person owning B's row (the lowest user_id of B's rows)
        var personScoped = await Sql.ScalarAsync<bool>(_super, """
            SELECT EXISTS (SELECT 1 FROM pg_policies WHERE schemaname = @s AND tablename = @n
                           AND (coalesce(qual, '') LIKE '%app.user_id%' OR coalesce(with_check, '') LIKE '%app.user_id%'))
            """, ("s", t.Schema), ("n", t.Name));
        Guid? aUser = null, bUser = null;
        if (personScoped)
        {
            aUser = await Sql.ScalarAsync<Guid?>(_super, "SELECT id FROM app.app_user WHERE org_id = @a ORDER BY id LIMIT 1", ("a", a));
            if (hasB) bUser = await Sql.ScalarAsync<Guid?>(_super, $"SELECT user_id FROM {T} WHERE org_id = @b ORDER BY user_id LIMIT 1", ("b", bOrg));
        }

        // read: A sees none of any other organization's rows; control: B's own context sees B's rows
        var read = await RunAsync(_ctx, _ctxTx, a, aUser, $"SELECT count(*) FROM {T} WHERE org_id IS NOT NULL AND org_id <> @a", true, ("a", a));
        var readCase = ZeroOrRefused("read", read, "select");
        if (readCase.Ok && hasB && t.AppSelect && read.Error is null)
        {
            // K8-133 (Run 8, disclosed): a PER-PERSON table (its policy also requires app.user_id, e.g. app.person_preference M025) shows
            // B's rows only to their owner, so the control also runs as one B row's owner. Rebase onto Run 8: the owner is the bUser
            // computed above by K639 (Run 9: policies reading app.user_id in USING or WITH CHECK; the lowest user_id of B's rows)
            var control = await RunAsync(_ctx, _ctxTx, bOrg, bUser, $"SELECT count(*) FROM {T} WHERE org_id = @b", true, ("b", bOrg));
            if (control.Error is not null || control.Value <= 0)
            {
                readCase = new CaseOutcome("read", false, $"{readCase.Detail}; CONTROL NOT MET: B's own context sees {(control.Error is null ? control.Value.ToString(System.Globalization.CultureInfo.InvariantCulture) : Describe(control.Error))} of its rows");
            }
            else
            {
                readCase = readCase with { Detail = $"{readCase.Detail} (control: B sees {control.Value})" };
            }
        }

        cases.Add(readCase);

        // update and delete of the other organizations' rows: zero rows or refused
        var setColumn = await Sql.ScalarAsync<string>(_super, """
            SELECT attname::text FROM pg_attribute WHERE attrelid = @t::regclass AND attnum > 0 AND NOT attisdropped AND attgenerated = ''
              AND attname NOT IN ('org_id', 'id') AND has_column_privilege('ww_app', attrelid, attname, 'UPDATE')
            ORDER BY (attname = 'row_version') DESC, (attname = 'updated_at') DESC, attnum LIMIT 1
            """, ("t", T)) ?? "org_id";
        var upd = ZeroOrRefused("update_delete", await RunAsync(_ctx, _ctxTx, a, aUser, $"UPDATE {T} SET \"{setColumn}\" = \"{setColumn}\" WHERE org_id IS NOT NULL AND org_id <> @a", false, ("a", a)), "update");
        var del = ZeroOrRefused("update_delete", await RunAsync(_ctx, _ctxTx, a, aUser, $"DELETE FROM {T} WHERE org_id IS NOT NULL AND org_id <> @a", false, ("a", a)), "delete");
        var details = new List<string> { upd.Detail, del.Detail };
        var ok = upd.Ok && del.Ok;
        if (overrides.TryGetValue(t.Key, out var hand))
        {
            var h = ZeroOrRefused("update_delete", await RunAsync(_ctx, _ctxTx, a, aUser, hand, hand.StartsWith("SELECT", StringComparison.Ordinal), ("t", bOrg)), "override");
            details.Add(h.Detail);
            ok &= h.Ok;
        }

        cases.Add(new CaseOutcome("update_delete", ok, string.Join(", ", details)));

        // insert carrying B's org_id in A's context: a copy of a B row (fresh id) when one exists, else a row with only org_id
        string insertSql;
        (string, object?)[] insertParams;
        string? json = hasB ? await Sql.ScalarAsync<string>(_super, $"SELECT row_to_json(x)::text FROM {T} x WHERE org_id = @b LIMIT 1", ("b", bOrg)) : null;
        if (!string.IsNullOrEmpty(json))
        {
            var cols = await Sql.RowsAsync(_super, """
                SELECT attname::text || '|' || format_type(atttypid, atttypmod) FROM pg_attribute
                WHERE attrelid = @t::regclass AND attnum > 0 AND NOT attisdropped AND attgenerated = '' AND attidentity <> 'a' ORDER BY attnum
                """, ("t", T));
            var names = cols.Select(x => x.Split('|')).ToList();
            var select = string.Join(", ", names.Select(n => n[0] == "id" && n[1] == "uuid" ? "uuidv7()" : $"\"{n[0]}\""));
            insertSql = $"INSERT INTO {T} ({string.Join(", ", names.Select(n => $"\"{n[0]}\""))}) SELECT {select} FROM json_populate_record(NULL::{T}, @j::json)";
            insertParams = [("j", json)];
        }
        else
        {
            insertSql = $"INSERT INTO {T} (org_id) VALUES (@b)";
            insertParams = [("b", bOrg)];
        }

        var ins = await RunAsync(_ctx, _ctxTx, a, aUser, insertSql, false, insertParams);
        var shape = string.IsNullOrEmpty(json) ? "insert(org_id only)" : "insert(copy of a B row)";
        cases.Add(ins.Error switch
        {
            null => new CaseOutcome("insert", false, $"{shape} SUCCEEDED with B's org_id in A's context"),
            { SqlState: PostgresErrorCodes.InsufficientPrivilege } => new CaseOutcome("insert", true, $"{shape} refused 42501"),
            { SqlState: "WW003" } => new CaseOutcome("insert", true, $"{shape} refused WW003"),
            var e when InTrigger(e) => new CaseOutcome("insert", true, $"{shape} refused by trigger before the policy {Describe(e)}"),
            var e => new CaseOutcome("insert", false, $"{shape} passed the policy and failed later: {Describe(e)}"),
        });

        // no context: zero tenant rows
        cases.Add(ZeroOrRefused("no_context", await RunAsync(_none, _noneTx, null, null, $"SELECT count(*) FROM {T} WHERE org_id IS NOT NULL", true), "select"));
        return new TableOutcome(t.Key, source, hasB, cases);
    }
}
