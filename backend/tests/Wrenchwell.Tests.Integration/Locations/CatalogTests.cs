using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Modules.Catalog.Contracts;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Locations;

/// <summary>Asset classes (AST-09), naming convention (AST-06 part), criticality scale (AST-10) and class downtime rate (AST-29).</summary>
public sealed class CatalogTests(TestDatabase fx)
{
    private static Task<long> CountAsync(TestDatabase fx, Guid org, string sql, params (string, object?)[] p) => fx.AsAppAsync(org, c => Sql.ScalarAsync<long>(c, sql, p));

    private static async Task<Guid> FieldAsync(ApiClient admin, string label, string kind, string[]? choices = null, string appliesTo = "asset") =>
        R4.Id(await R2.OkJsonAsync(await admin.PostAsync("/api/v1/config/custom-fields", new { appliesTo, label, dataKind = kind, choices, required = false })));

    private static async Task<JsonObject> LevelsAsync(ApiClient c) => await R2.OkJsonAsync(await c.GetAsync("/api/v1/criticality"));

    private static async Task<Guid> LevelIdAsync(ApiClient c, string label) => R4.Id((await LevelsAsync(c))["levels"]!.AsArray().Single(l => (string?)l!["label"] == label));

    [Fact] // AST-09 AC1 + AST-10 AC1: a new organization has an empty class library (empty state, no seeded classes) and the default scale A, B, C each with a consequence to fill in
    public async Task AST09_AC1_AST10_AC1_GivenNewOrganization_WhenOpeningClassesAndScale_ThenEmptyLibraryAndDefaultScale()
    {
        var o = await R2.OrgAsync(fx, "cat-new");
        var admin = await fx.AdminAsync(o);
        var page = await R2.OkJsonAsync(await admin.GetAsync("/api/v1/asset-classes"));
        Assert.Equal(0, (int)page["total"]!);
        Assert.Empty(page["items"]!.AsArray());
        Assert.Equal(0L, await CountAsync(fx, o.Org.OrgId, "SELECT count(*) FROM app.asset_class"));

        var scale = await LevelsAsync(admin);
        var levels = scale["levels"]!.AsArray();
        Assert.Equal(["A", "B", "C"], levels.Select(l => (string)l!["label"]!).ToList());
        Assert.Equal([1, 2, 3], levels.Select(l => (int)l!["rank"]!).ToList());
        Assert.All(levels, l => Assert.Contains("not yet written", (string)l!["consequenceText"]!, StringComparison.Ordinal));
        Assert.Equal(1L, await CountAsync(fx, o.Org.OrgId, "SELECT count(*) FROM app.criticality_scale WHERE is_default"));
        // provisioning is idempotent: running the baseline again adds no second scale
        await fx.ProvisionAsync(o.Org.OrgId, o.Org.Name);
        Assert.Equal(3L, await CountAsync(fx, o.Org.OrgId, "SELECT count(*) FROM app.criticality_level"));
    }

    [Fact] // AST-09 AC2 (class side) + AST-06 AC1 + AST-29 AC1: a class with default fields, naming convention, default criticality and a rate; the asset module receives the defaults through IAssetClassCatalog
    public async Task AST09_AC2_GivenClassWithDefaults_WhenSaved_ThenDefaultsAvailableToAssetsAndAudited()
    {
        var o = await R2.OrgAsync(fx, "cat-defaults");
        var admin = await fx.AdminAsync(o);
        var maker = await FieldAsync(admin, "Maker", "text");
        var installed = await FieldAsync(admin, "Installed on", "date");
        var seal = await FieldAsync(admin, "Seal type", "choice", ["Mechanical", "Packing"]);
        var levelB = await LevelIdAsync(admin, "B");
        // the class form offers asset custom fields without a configuration permission (a planner can add defaults)
        await fx.PlannerAsync(o, "planner@qa-cat-defaults.test");
        var planner = await fx.SessionAsync(o.Org.Code, "planner@qa-cat-defaults.test");
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await planner.GetAsync("/api/v1/config/custom-fields")); // control
        var options = await R2.OkArrayAsync(await planner.GetAsync("/api/v1/asset-classes/field-options"));
        Assert.Equal(["Maker", "Installed on", "Seal type"], options.Select(x => (string)x!["label"]!).ToList());
        Assert.Equal(["Mechanical", "Packing"], options.Single(x => (string?)x!["label"] == "Seal type")!["choices"]!.AsArray().Select(c => (string)c!).ToList());
        var res = await admin.PostAsync("/api/v1/asset-classes", new
        {
            name = "Pumps", description = "Centrifugal pumps", namingConvention = "PMP-{site}-{nnn}", defaultCriticalityLevelId = levelB, downtimeRatePerHour = 500m,
            defaultFields = new object[]
            {
                new { customFieldDefinitionId = maker, defaultValue = "Example Pump Co", required = false },
                new { customFieldDefinitionId = installed, defaultValue = (string?)null, required = true },
                new { customFieldDefinitionId = seal, defaultValue = "Mechanical", required = false },
            },
            note = "First class",
        });
        var cls = await R2.OkJsonAsync(res);
        var id = R4.Id(cls);
        Assert.Equal("B", (string?)cls["defaultCriticalityLabel"]);
        Assert.Equal(500m, (decimal)cls["currentRate"]!["ratePerHour"]!);
        Assert.Equal("USD", (string?)cls["currentRate"]!["currency"]);
        Assert.Equal(3, cls["defaultFields"]!.AsArray().Count);
        Assert.Equal("Example Pump Co", (string?)cls["defaultFields"]!.AsArray().Single(f => (string?)f!["label"] == "Maker")!["defaultValue"]);

        var defaults = await fx.RunAsync(o.Org.OrgId, sp => sp.GetRequiredService<IAssetClassCatalog>().RequireSelectableAsync(id));
        Assert.Equal(levelB, defaults.DefaultCriticalityLevelId);
        Assert.Equal("PMP-{site}-{nnn}", defaults.NamingConvention);
        Assert.True(defaults.Fields.Single(f => f.Label == "Installed on").Required);
        Assert.Equal("\"Example Pump Co\"", defaults.Fields.Single(f => f.Label == "Maker").DefaultValueJson);
        var rate = await fx.RunAsync(o.Org.OrgId, sp => sp.GetRequiredService<IDowntimeRates>().ClassRateAsync(id));
        Assert.Equal(500m, rate!.RatePerHour);

        var actions = await fx.AsAppAsync(o.Org.OrgId, c => Sql.RowsAsync(c, "SELECT action FROM audit.audit_event WHERE entity_type IN ('asset_class', 'downtime_cost_rate') ORDER BY seq"));
        Assert.Equal(["asset_class.created", "downtime_cost_rate.set"], actions);

        // edit: remove one default field, change another; one class audit event with old and new values
        var edited = await R2.OkJsonAsync(await admin.PutAsync($"/api/v1/asset-classes/{id}", new
        {
            name = "Pumps", description = "Centrifugal pumps", namingConvention = "PMP-{site}-{nnn}", defaultCriticalityLevelId = levelB, downtimeRatePerHour = 500m,
            defaultFields = new object[] { new { customFieldDefinitionId = maker, defaultValue = "Other Pump Co", required = true } }, rowVersion = (int)cls["rowVersion"]!,
        }));
        Assert.Single(edited["defaultFields"]!.AsArray());
        Assert.True((bool)edited["defaultFields"]![0]!["required"]!);
        Assert.Equal(1L, await CountAsync(fx, o.Org.OrgId, "SELECT count(*) FROM audit.audit_event WHERE action = 'asset_class.updated' AND entity_id = @id", ("id", id)));
        await R2.AssertStatusAsync(HttpStatusCode.PreconditionFailed, await admin.PutAsync($"/api/v1/asset-classes/{id}", new { name = "Stale", rowVersion = (int)cls["rowVersion"]! }));
    }

    [Fact] // AST-09 / AST-29 AC3 / AST-06 negatives: required name, unique name, negative rate, unknown placeholder, wrong default kind, a location custom field, an unknown level - field errors, nothing written
    public async Task AST09_AST29_AC3_GivenInvalidClass_WhenSaved_ThenFieldErrorsAndNothingWritten()
    {
        var o = await R2.OrgAsync(fx, "cat-invalid");
        var admin = await fx.AdminAsync(o);
        await R4.ClassAsync(admin, "Conveyors");
        var number = await FieldAsync(admin, "Flow", "number");
        var locField = await FieldAsync(admin, "Fire zone", "text", appliesTo: "location_node");
        var before = await CountAsync(fx, o.Org.OrgId, "SELECT count(*) FROM app.asset_class");
        await R4.AssertProblemFieldAsync(await admin.PostAsync("/api/v1/asset-classes", new { name = " " }), "name");
        await R4.AssertProblemFieldAsync(await admin.PostAsync("/api/v1/asset-classes", new { name = new string('x', 151) }), "name");
        await R4.AssertProblemFieldAsync(await admin.PostAsync("/api/v1/asset-classes", new { name = "conveyors" }), "name");
        await R4.AssertProblemFieldAsync(await admin.PostAsync("/api/v1/asset-classes", new { name = "Fans", downtimeRatePerHour = -1m }), "downtimeRatePerHour");
        await R4.AssertProblemFieldAsync(await admin.PostAsync("/api/v1/asset-classes", new { name = "Fans", downtimeRatePerHour = 1.234m }), "downtimeRatePerHour");
        await R4.AssertProblemFieldAsync(await admin.PostAsync("/api/v1/asset-classes", new { name = "Fans", namingConvention = "FAN-{colour}-{nn}" }), "namingConvention");
        await R4.AssertProblemFieldAsync(await admin.PostAsync("/api/v1/asset-classes", new { name = "Fans", namingConvention = "FAN-{nn" }), "namingConvention");
        await R4.AssertProblemFieldAsync(await admin.PostAsync("/api/v1/asset-classes", new
        {
            name = "Fans", defaultFields = new[] { new { customFieldDefinitionId = number, defaultValue = "a lot", required = false } },
        }), "defaultFields[0]");
        await R4.AssertProblemFieldAsync(await admin.PostAsync("/api/v1/asset-classes", new
        {
            name = "Fans", defaultFields = new[] { new { customFieldDefinitionId = locField, defaultValue = (string?)null, required = false } },
        }), "defaultFields[0]");
        await R4.AssertProblemFieldAsync(await admin.PostAsync("/api/v1/asset-classes", new { name = "Fans", defaultCriticalityLevelId = Guid.CreateVersion7() }), "defaultCriticalityLevelId");
        await R4.AssertProblemFieldAsync(await admin.PostAsync("/api/v1/asset-classes", new { name = "Fans", parentClassId = Guid.CreateVersion7() }), "parentClassId");
        Assert.Equal(before, await CountAsync(fx, o.Org.OrgId, "SELECT count(*) FROM app.asset_class"));
        Assert.Equal(0L, await CountAsync(fx, o.Org.OrgId, "SELECT count(*) FROM app.downtime_cost_rate"));
        // a technician cannot add a class
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await (await fx.TechAsync(o)).PostAsync("/api/v1/asset-classes", new { name = "Tech class" }));
    }

    [Fact] // AST-09 AC4: a class used by assets has no delete; Retire class (administrator) keeps it on those assets and it can no longer be chosen for new assets or as a parent
    public async Task AST09_AC4_GivenClassInUse_WhenRetired_ThenKeptOnAssetsAndNotSelectable()
    {
        var o = await R2.OrgAsync(fx, "cat-retire");
        var admin = await fx.AdminAsync(o);
        var id = await R4.ClassAsync(admin, "Forklifts");
        var (building, _, _) = await fx.StandardTypesAsync(o);
        var b = await R4.NodeAsync(admin, "Warehouse", building, o.Org.SiteId, "WH");
        var asset = await fx.AssetAsync(o.Org.OrgId, id, b, "AST-FORK-1");
        var cls = await R2.OkJsonAsync(await admin.GetAsync($"/api/v1/asset-classes/{id}"));
        Assert.Equal(1, (int)cls["assetCount"]!);

        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await admin.SendAsync(HttpMethod.Delete, $"/api/v1/asset-classes/{id}", null)).StatusCode);
        Assert.Equal("42501", (await fx.AsAppAsync(o.Org.OrgId, c => Sql.RaisesAsync(c, "DELETE FROM app.asset_class WHERE id = @id", ("id", id)))).SqlState);
        await fx.PlannerAsync(o, "planner@qa-cat-retire.test");
        var planner = await fx.SessionAsync(o.Org.Code, "planner@qa-cat-retire.test");
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await planner.PostAsync($"/api/v1/asset-classes/{id}/retire", new { reason = "x", rowVersion = (int)cls["rowVersion"]! }));
        await R4.AssertProblemFieldAsync(await admin.PostAsync($"/api/v1/asset-classes/{id}/retire", new { reason = " ", rowVersion = (int)cls["rowVersion"]! }), "reason");

        var retired = await R2.OkJsonAsync(await admin.PostAsync($"/api/v1/asset-classes/{id}/retire", new { reason = "Fleet replaced", rowVersion = (int)cls["rowVersion"]! }));
        Assert.Equal("retired", (string?)retired["status"]);
        Assert.Equal("Ada Admin", (string?)retired["retiredByName"]);
        Assert.Equal(id, await fx.AsAppAsync(o.Org.OrgId, c => Sql.ScalarAsync<Guid>(c, "SELECT asset_class_id FROM app.asset WHERE id = @a", ("a", asset))));
        var err = await Assert.ThrowsAsync<ValidationException>(() => fx.RunAsync(o.Org.OrgId, sp => sp.GetRequiredService<IAssetClassCatalog>().RequireSelectableAsync(id)));
        Assert.True(err.Errors.ContainsKey("assetClassId"));
        Assert.DoesNotContain(await R2.OkArrayAsync(await admin.GetAsync("/api/v1/asset-classes/selectable")), x => (string?)x!["id"] == id.ToString());
        Assert.Equal("retired", (await fx.RunAsync(o.Org.OrgId, sp => sp.GetRequiredService<IAssetClassCatalog>().FindAsync(id)))!.Status);
        Assert.Single((await R2.OkJsonAsync(await admin.GetAsync("/api/v1/asset-classes?status=retired")))["items"]!.AsArray());
        await R2.AssertStatusAsync(HttpStatusCode.Conflict, await admin.PutAsync($"/api/v1/asset-classes/{id}", new { name = "Forklifts 2", rowVersion = (int)retired["rowVersion"]! }));
        await R4.AssertProblemFieldAsync(await admin.PostAsync("/api/v1/asset-classes", new { name = "Electric forklifts", parentClassId = id }), "parentClassId");
        Assert.Equal("Fleet replaced", await fx.AsAppAsync(o.Org.OrgId, c => Sql.ScalarAsync<string>(c, "SELECT reason FROM audit.audit_event WHERE action = 'asset_class.retired' AND entity_id = @id", ("id", id))));
    }

    [Fact] // AST-09 class tree: a class cannot be placed under itself or its own subclass (service), and the database trigger refuses a cycle written directly
    public async Task AST09_GivenClassTree_WhenParentWouldCycle_ThenRefusedByServiceAndDatabase()
    {
        var o = await R2.OrgAsync(fx, "cat-cycle");
        var admin = await fx.AdminAsync(o);
        var rotating = await R4.ClassAsync(admin, "Rotating equipment");
        var pumps = await R4.ClassAsync(admin, "Pump family", new { parentClassId = rotating });
        var small = await R4.ClassAsync(admin, "Small pumps", new { parentClassId = pumps });
        var r = await R2.OkJsonAsync(await admin.GetAsync($"/api/v1/asset-classes/{rotating}"));
        await R4.AssertProblemFieldAsync(await admin.PutAsync($"/api/v1/asset-classes/{rotating}", new { name = "Rotating equipment", parentClassId = small, rowVersion = (int)r["rowVersion"]! }), "parentClassId");
        await R4.AssertProblemFieldAsync(await admin.PutAsync($"/api/v1/asset-classes/{rotating}", new { name = "Rotating equipment", parentClassId = rotating, rowVersion = (int)r["rowVersion"]! }), "parentClassId");
        var err = await fx.AsAppAsync(o.Org.OrgId, async c =>
        {
            await Sql.ExecAsync(c, "UPDATE app.asset_class SET parent_class_id = @s, row_version = row_version + 1 WHERE id = @r", ("s", small), ("r", rotating));
            return await Sql.RaisesAsync(c, "SET CONSTRAINTS ALL IMMEDIATE");
        });
        Assert.Equal("23514", err.SqlState);
        Assert.Equal("Pump family", (string?)(await R2.OkJsonAsync(await admin.GetAsync($"/api/v1/asset-classes/{small}")))["parentClassName"]);
    }

    [Fact] // AST-10 AC3 + AC4 + ref-ast-criticality: a level used by assets is made inactive (kept on the assets, shown inactive, audited) and never removed; only administrators maintain the scale
    public async Task AST10_AC3_AC4_GivenLevelInUse_WhenMadeInactive_ThenAssetsKeepItAndPlannerGets403()
    {
        var o = await R2.OrgAsync(fx, "cat-crit");
        var admin = await fx.AdminAsync(o);
        var levelC = await LevelIdAsync(admin, "C");
        var cls = await R4.ClassAsync(admin, "Fans");
        var (building, _, _) = await fx.StandardTypesAsync(o);
        var b = await R4.NodeAsync(admin, "Fan house", building, o.Org.SiteId, "FH");
        var asset = await fx.AssetAsync(o.Org.OrgId, cls, b, "AST-FAN-1", levelC);

        // AC4: a planner can read but not change the scale (403 on every write)
        await fx.PlannerAsync(o, "planner@qa-cat-crit.test");
        var planner = await fx.SessionAsync(o.Org.Code, "planner@qa-cat-crit.test");
        var view = await LevelsAsync(planner);
        var c = view["levels"]!.AsArray().Single(l => (string?)l!["label"] == "C")!;
        Assert.Equal(1, (int)c["assetCount"]!);
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await planner.PutAsync($"/api/v1/criticality/levels/{levelC}", new { label = "C", consequenceText = "x", rowVersion = (int)c["rowVersion"]! }));
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await planner.PostAsync("/api/v1/criticality/levels", new { label = "D", consequenceText = "x" }));
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await planner.PostAsync($"/api/v1/criticality/levels/{levelC}/deactivate", new { reason = "x" }));
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await planner.PostAsync("/api/v1/criticality/reorder", new { levelIds = Array.Empty<Guid>() }));

        // AC3: make C inactive while in use
        var after = await R2.OkJsonAsync(await admin.PostAsync($"/api/v1/criticality/levels/{levelC}/deactivate", new { reason = "Two levels are enough" }));
        var inactive = after["levels"]!.AsArray().Single(l => (string?)l!["id"] == levelC.ToString())!;
        Assert.False((bool)inactive["active"]!);
        Assert.Equal(1, (int)inactive["assetCount"]!);
        Assert.Equal(levelC, await fx.AsAppAsync(o.Org.OrgId, cn => Sql.ScalarAsync<Guid>(cn, "SELECT criticality_level_id FROM app.asset WHERE id = @a", ("a", asset))));
        var found = await fx.RunAsync(o.Org.OrgId, sp => sp.GetRequiredService<ICriticalityLevels>().FindAsync(levelC));
        Assert.False(found!.Active); // the asset screen shows it as inactive
        Assert.Equal(1L, await CountAsync(fx, o.Org.OrgId, "SELECT count(*) FROM audit.audit_event WHERE action = 'criticality_level.deactivated' AND entity_id = @l AND reason = 'Two levels are enough'", ("l", levelC)));
        // ... and cannot be removed: there is no delete route and the application role cannot delete levels
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await admin.SendAsync(HttpMethod.Delete, $"/api/v1/criticality/levels/{levelC}", null)).StatusCode);
        Assert.Equal("42501", (await fx.AsAppAsync(o.Org.OrgId, cn => Sql.RaisesAsync(cn, "DELETE FROM app.criticality_level WHERE id = @l", ("l", levelC)))).SqlState);
        // an inactive level cannot be chosen anew
        await R4.AssertProblemFieldAsync(await admin.PostAsync("/api/v1/asset-classes", new { name = "Blowers", defaultCriticalityLevelId = levelC }), "defaultCriticalityLevelId");
        await Assert.ThrowsAsync<ValidationException>(() => fx.RunAsync(o.Org.OrgId, sp => sp.GetRequiredService<ICriticalityLevels>().RequireSelectableAsync(levelC)));
        Assert.Equal(2, (await fx.RunAsync(o.Org.OrgId, sp => sp.GetRequiredService<ICriticalityLevels>().ListAsync())).Count);
    }

    [Fact] // ref-ast-criticality: consequence required, relabel keeps the level on its assets, add and reorder levels, all audited
    public async Task AST10_GivenScale_WhenEditedAddedAndReordered_ThenAuditedAndAssetsKeepLevel()
    {
        var o = await R2.OrgAsync(fx, "cat-scale");
        var admin = await fx.AdminAsync(o);
        var scale = await LevelsAsync(admin);
        var a = scale["levels"]!.AsArray().Single(l => (string?)l!["label"] == "A")!;
        var aId = R4.Id(a);
        await R4.AssertProblemFieldAsync(await admin.PutAsync($"/api/v1/criticality/levels/{aId}", new { label = "A", consequenceText = "  ", rowVersion = (int)a["rowVersion"]! }), "consequenceText");
        await R4.AssertProblemFieldAsync(await admin.PostAsync("/api/v1/criticality/levels", new { label = "b", consequenceText = "Duplicate label" }), "label");
        var updated = await R2.OkJsonAsync(await admin.PutAsync($"/api/v1/criticality/levels/{aId}", new { label = "1", consequenceText = "Production stops; no workaround.", rowVersion = (int)a["rowVersion"]! }));
        Assert.Equal("Production stops; no workaround.", (string?)updated["levels"]![0]!["consequenceText"]);
        Assert.Equal(aId.ToString(), (string?)updated["levels"]![0]!["id"]); // relabelled, same level
        var withD = await R2.OkJsonAsync(await admin.PostAsync("/api/v1/criticality/levels", new { label = "D", consequenceText = "Cosmetic only." }));
        var ids = withD["levels"]!.AsArray().Select(l => R4.Id(l)).ToList();
        Assert.Equal(4, ids.Count);
        await R4.AssertProblemFieldAsync(await admin.PostAsync("/api/v1/criticality/reorder", new { levelIds = ids.Take(3) }), "levelIds");
        var reversed = Enumerable.Reverse(ids).ToList();
        var reordered = await R2.OkJsonAsync(await admin.PostAsync("/api/v1/criticality/reorder", new { levelIds = reversed }));
        Assert.Equal(["D", "C", "B", "1"], reordered["levels"]!.AsArray().Select(l => (string)l!["label"]!).ToList());
        Assert.Equal([1, 2, 3, 4], reordered["levels"]!.AsArray().Select(l => (int)l!["rank"]!).ToList());
        var actions = await fx.AsAppAsync(o.Org.OrgId, c => Sql.RowsAsync(c, "SELECT action FROM audit.audit_event WHERE action LIKE 'criticality%' ORDER BY seq"));
        Assert.Equal(["criticality_scale.created", "criticality_level.updated", "criticality_level.created", "criticality_scale.reordered"], actions);
    }

    [Fact] // AST-29 AC1 + AC4: the class rate applies to its assets and is the customer's figure (USD); a change ends one row and starts another, never rewriting the old one; clearing ends it
    public async Task AST29_AC1_AC4_GivenClassRate_WhenChanged_ThenNewRowOldKeptAndAudited()
    {
        var o = await R2.OrgAsync(fx, "cat-rate");
        var admin = await fx.AdminAsync(o);
        var id = await R4.ClassAsync(admin, "Compressors", new { downtimeRatePerHour = 500m });
        var cls = await R2.OkJsonAsync(await admin.GetAsync($"/api/v1/asset-classes/{id}"));
        var today = await fx.TodayAsync(o.Org.OrgId);
        Assert.Equal(500m, (decimal)cls["currentRate"]!["ratePerHour"]!);
        Assert.Equal(today.ToString("yyyy-MM-dd"), (string?)cls["currentRate"]!["effectiveFrom"]);
        var list = await R2.OkJsonAsync(await admin.GetAsync("/api/v1/asset-classes?q=compress"));
        Assert.Equal(500m, (decimal)list["items"]![0]!["downtimeRatePerHour"]!);

        var changed = await R2.OkJsonAsync(await admin.PutAsync($"/api/v1/asset-classes/{id}", new { name = "Compressors", downtimeRatePerHour = 650m, rowVersion = (int)cls["rowVersion"]!, note = "New labour rates" }));
        var history = changed["rateHistory"]!.AsArray();
        Assert.Equal(2, history.Count);
        var newRow = history[0]!;
        var oldRow = history[1]!;
        Assert.Equal(650m, (decimal)newRow["ratePerHour"]!);
        Assert.Equal(500m, (decimal)oldRow["ratePerHour"]!); // the old row is kept as it was
        Assert.Equal((string?)newRow["effectiveFrom"], (string?)oldRow["effectiveTo"]);
        // not retroactive: a valuation for today (the old row started today, so the change applies from tomorrow) still uses 500
        var rates = await fx.RunAsync(o.Org.OrgId, async sp =>
        {
            var r = sp.GetRequiredService<IDowntimeRates>();
            return (Today: await r.ClassRateAsync(id, today), Later: await r.ClassRateAsync(id, today.AddDays(30)));
        });
        Assert.Equal(500m, rates.Today!.RatePerHour);
        Assert.Equal(650m, rates.Later!.RatePerHour);
        var ev = await fx.AsAppAsync(o.Org.OrgId, c => Sql.RowsAsync(c, "SELECT old_value::text || ' -> ' || new_value::text || ' by ' || actor_id::text FROM audit.audit_event WHERE action = 'downtime_cost_rate.set' ORDER BY seq"));
        Assert.Equal(2, ev.Count);
        Assert.Contains("500", ev[1], StringComparison.Ordinal);
        Assert.Contains("650", ev[1], StringComparison.Ordinal);
        Assert.Contains(o.Org.AdminId.ToString(), ev[1], StringComparison.Ordinal);

        // a negative rate is refused at the field (AC3) and nothing changes
        await R4.AssertProblemFieldAsync(await admin.PutAsync($"/api/v1/asset-classes/{id}", new { name = "Compressors", downtimeRatePerHour = -5m, rowVersion = (int)changed["rowVersion"]! }), "downtimeRatePerHour");
        // clearing the rate ends the open row; rows are never deleted
        var cleared = await R2.OkJsonAsync(await admin.PutAsync($"/api/v1/asset-classes/{id}", new { name = "Compressors", downtimeRatePerHour = (decimal?)null, rowVersion = (int)changed["rowVersion"]! }));
        Assert.Equal(2, cleared["rateHistory"]!.AsArray().Count);
        Assert.All(cleared["rateHistory"]!.AsArray(), r => Assert.NotNull((string?)r!["effectiveTo"]));
        Assert.Equal(2L, await CountAsync(fx, o.Org.OrgId, "SELECT count(*) FROM app.downtime_cost_rate"));
        Assert.Equal(2, (await R2.OkArrayAsync(await admin.GetAsync($"/api/v1/asset-classes/{id}/rates"))).Count);
    }

    [Fact] // AST-06 AC1 (class side): the naming convention is validated on save and used to suggest and check names for new assets (warn, never block)
    public async Task AST06_AC1_GivenNamingConvention_WhenCheckingNames_ThenSuggestionAndFit()
    {
        var o = await R2.OrgAsync(fx, "cat-naming");
        var admin = await fx.AdminAsync(o);
        var (building, _, room) = await fx.StandardTypesAsync(o);
        var b = await R4.NodeAsync(admin, "Building A", building, o.Org.SiteId, "BLDA");
        var r = await R4.NodeAsync(admin, "Pump room", room, b, "PR");
        var id = await R4.ClassAsync(admin, "Pumps", new { namingConvention = "PMP-{building}-{nnn}" });
        var placeholders = (await R2.OkJsonAsync(await admin.GetAsync("/api/v1/asset-classes/naming-placeholders")))["placeholders"]!.AsArray().Select(p => (string)p!).ToList();
        Assert.Contains("{building}", placeholders);
        Assert.Contains("{site}", placeholders);

        var suggest = await R2.OkJsonAsync(await admin.PostAsync($"/api/v1/asset-classes/{id}/naming-check", new { locationId = r, sequence = 7 }));
        Assert.Equal("PMP-BLDA-007", (string?)suggest["suggestion"]);
        Assert.Null(suggest["matches"]);
        var fits = await R2.OkJsonAsync(await admin.PostAsync($"/api/v1/asset-classes/{id}/naming-check", new { locationId = r, name = "pmp-blda-012" }));
        Assert.True((bool)fits["matches"]!);
        var misfit = await R2.OkJsonAsync(await admin.PostAsync($"/api/v1/asset-classes/{id}/naming-check", new { locationId = r, name = "Feed pump 1" }));
        Assert.False((bool)misfit["matches"]!);
        Assert.Contains("PMP-BLDA-###", (string)misfit["message"]!, StringComparison.Ordinal);
        var plain = await R4.ClassAsync(admin, "No convention");
        var none = await fx.RunAsync(o.Org.OrgId, sp => sp.GetRequiredService<INamingConvention>().SuggestOrCheckAsync(plain, new NamingAttributes(r, null, null, null), "Anything"));
        Assert.Null(none.Convention);
        Assert.Null(none.Matches);
    }
}
