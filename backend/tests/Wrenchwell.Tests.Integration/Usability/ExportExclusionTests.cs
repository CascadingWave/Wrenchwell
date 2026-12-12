using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Data;
using Wrenchwell.Modules.Exports;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Usability;

/// <summary>
/// UX1 Round B, contract G (Orchestrator ruling 2 on Round A): the complete tenant export leaves out the per-person
/// preferences table app.person_preference through a named, documented exclusion list (ExportExclusions.PersonalTables) -
/// no data file and no schema entry for it - while every other org_id table stays, including app.team_role_assignment
/// with its migration group M024 now known to the export's schema description through the hand-written catalog addition
/// (SchemaCatalogExtras), never by editing the generated catalog. The export runs the way ExportCompletenessTests runs it.
/// </summary>
/// <remarks>
/// contract assumptions: ExportExclusions.PersonalTables and SchemaCatalogExtras are public static types (found by
/// reflection so this project compiles before they exist); SchemaCatalogExtras exposes its tables as a public static
/// sequence of TableFact. Note for the Developer: the Run 1 test ExportCompletenessTests.PLT41_PLT40_AC3 expects every
/// readable org_id table in the export and will fail once person_preference is excluded - QA did not change it (role rule:
/// never modify existing passing tests); its expected list needs the same named exclusion, an Orchestrator-visible change.
/// </remarks>
public sealed class ExportExclusionTests(TestDatabase fx)
{
    private async Task<Dictionary<string, byte[]>> FullExportAsync(ApprovalOrg o, ApiClient admin)
    {
        var exportId = await fx.RunAsync(o.Org.OrgId, async sp =>
        {
            var svc = sp.GetRequiredService<ExportService>();
            var id = await svc.RequestAsync(new Modules.Exports.Contracts.ExportRequest("tenant_full", null, null, null, null, ["electronic"], null));
            await svc.RunTenantFullAsync(id);
            return id;
        });
        return await R2.DownloadExportAsync(admin, exportId);
    }

    [Fact] // contract G: no person_preference file or schema entry even when the tenant has preference rows; every other org_id table is exported; team_role_assignment is described with group M024
    public async Task Export_GivenTenantWithPreferences_WhenFullExport_ThenPersonPreferenceExcludedAndTeamRoleAssignmentDescribed()
    {
        var o = await R2.OrgAsync(fx, "ux1b-export-excl");
        var (personId, person) = await Ux.PersonAsync(fx, o.Org, "Pref Holder", Modules.Tenancy.Contracts.BaselineRoles.Technician);
        await Ux.SetPrefAsync(person, "view.theme", "\"dark\"");
        Assert.NotNull(await fx.StoredPrefAsync(personId, "view.theme")); // setup: the tenant has a preference row to leave out
        var admin = await fx.AdminAsync(o);

        var files = await FullExportAsync(o, admin);

        Assert.DoesNotContain(files.Keys, k => k.Contains("person_preference", StringComparison.Ordinal));
        var schemaText = Encoding.UTF8.GetString(files["schema.json"]);
        var schema = JsonNode.Parse(schemaText)!.AsArray();
        Assert.DoesNotContain(schema, t => (string?)t!["table"] == "app.person_preference");
        // no preference row leaves in any other data file either (the audit trail may name the key: it is not the table)
        Assert.DoesNotContain(files, f => f.Key.EndsWith(".jsonl", StringComparison.Ordinal) && Encoding.UTF8.GetString(f.Value).Contains("\"pref_key\"", StringComparison.Ordinal));

        // every other org_id table stays (the Run 1 completeness rule minus the named exclusion)
        var expected = await fx.AsAppAsync(o.Org.OrgId, c => Sql.RowsAsync(c, """
            SELECT n.nspname || '.' || c.relname FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE n.nspname IN ('platform', 'app', 'audit', 'rules') AND c.relkind IN ('r', 'p') AND NOT c.relispartition
              AND EXISTS (SELECT 1 FROM pg_attribute a WHERE a.attrelid = c.oid AND a.attname = 'org_id' AND NOT a.attisdropped)
              AND has_table_privilege(current_user, c.oid, 'SELECT')
              AND n.nspname || '.' || c.relname <> 'app.person_preference'
            ORDER BY 1
            """));
        // Run 8 fix round 1 (disclosed, same REVIEWED change as ExportCompletenessTests, K8-07): the named Run 8 secret
        // tables are also left out; the exact list is pinned in ExportCompletenessTests
        expected = [.. expected.Where(t => !Wrenchwell.Modules.Exports.ExportExclusions.Excludes(t))];
        Assert.Contains("app.team_role_assignment", expected);
        foreach (var table in expected) Assert.True(files.ContainsKey($"data/{table}.jsonl"), $"the export is missing {table}");
        Assert.Equal(expected, schema.Select(t => (string)t!["table"]!).OrderBy(x => x, StringComparer.Ordinal).ToList());

        var tra = schema.Single(t => (string?)t!["table"] == "app.team_role_assignment")!;
        Assert.Equal("M024", (string?)tra["migration_group"]);
    }

    [Fact] // contract G: the named exclusion list ExportExclusions.PersonalTables holds app.person_preference (and only personal tables: no other org data table)
    public void Exclusions_GivenExportExclusions_WhenRead_ThenPersonPreferenceListed()
    {
        var type = UxB.WrenchwellTypes().FirstOrDefault(t => t.Name == "ExportExclusions");
        Assert.True(type is not null, "contract G: a type ExportExclusions with the named list PersonalTables");
        var tables = UxB.StaticSequenceValues(type!, "PersonalTables").Select(v => v.ToString()!).ToList();
        Assert.Contains("app.person_preference", tables);
        Assert.DoesNotContain("app.team_role_assignment", tables);
        Assert.DoesNotContain("app.asset", tables);
        Assert.DoesNotContain(tables, t => t.StartsWith("audit.", StringComparison.Ordinal));
    }

    [Fact] // contract G: the hand-written catalog addition lists app.person_preference (M025) and app.team_role_assignment (M024); the generated catalog is untouched (neither table in it)
    public void Catalog_GivenSchemaCatalogExtras_WhenRead_ThenM024AndM025TablesKnown()
    {
        var type = UxB.WrenchwellTypes().FirstOrDefault(t => t.Name == "SchemaCatalogExtras");
        Assert.True(type is not null, "contract G: a hand-written type SchemaCatalogExtras");
        var facts = UxB.StaticSequenceValues(type!).OfType<TableFact>().ToList();
        Assert.True(facts.Count > 0, "SchemaCatalogExtras exposes its tables as TableFact values");

        var pref = Assert.Single(facts, f => f.FullName == "app.person_preference");
        Assert.Equal("M025", pref.Group);
        Assert.True(pref.HasOrgId && pref.OrgIdNotNull);
        var tra = Assert.Single(facts, f => f.FullName == "app.team_role_assignment");
        Assert.Equal("M024", tra.Group);

        // never by editing the generated file: the generated catalog still does not list them
        Assert.DoesNotContain(SchemaCatalog.Tables, t => t.FullName is "app.person_preference" or "app.team_role_assignment");
    }
}
