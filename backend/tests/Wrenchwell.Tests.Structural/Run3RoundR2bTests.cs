using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 3 round R2b structural checks (R2b contract: F33-F38, "Events", "Tests"). Source text, seed JSON and SQL only, so the file
/// compiles before the round exists.
/// 1. The R2b events exist in the RequestEvents / WorkOrderEvents catalogs (Modules.Work*), three segments, unique.
/// 2. M034 is in the lock file; its SQL creates request_category, request_category_version, request_routing_rule,
///    request_site_queue and custom_field_type_requirement, adds work_request.routing_reason additively (routed_team_id exists
///    since M033), rejects updates on request_category_version (platform.tg_reject_update) and adds 'source' to the work order's
///    tg_immutable_keys (a re-created trigger; QA assumption on the form F37 offered first); no DROP TABLE/COLUMN or RENAME.
///    Note: re-creating the trigger needs DROP TRIGGER, which the additive check below allows (only DROP TABLE/COLUMN refused).
/// 3. No literal 25 (the custom field limit) and no literal field-count comparison in the Work module or CustomFieldService:
///    the limit is rule data workorders.custom_fields_max (seeded, default 25, "to confirm").
/// Assumptions: the limit rule is seeded in system-seed.json rule_sets (key workorders.custom_fields_max) in any rule set.
/// </summary>
public sealed class Run3RoundR2bTests
{
    private static string Src => Path.Combine(RepoPaths.Backend, "src");

    private static IEnumerable<string> CsFiles(string dir) =>
        Directory.EnumerateFiles(dir, "*.cs", SearchOption.AllDirectories)
            .Where(f => !Path.GetRelativePath(dir, f).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(s => s is "bin" or "obj"));

    private static IEnumerable<string> WorkFiles() => Directory.EnumerateDirectories(Src, "Wrenchwell.Modules.Work*").SelectMany(CsFiles);

    // ============================================================================ 1. events

    private static HashSet<string> CatalogValues(params string[] classNames)
    {
        var values = new HashSet<string>(StringComparer.Ordinal);
        foreach (var f in WorkFiles())
        {
            var root = CSharpSyntaxTree.ParseText(File.ReadAllText(f), path: f).GetRoot();
            foreach (var cls in root.DescendantNodes().OfType<ClassDeclarationSyntax>().Where(c => classNames.Contains(c.Identifier.ValueText)))
            {
                foreach (var v in cls.Members.OfType<FieldDeclarationSyntax>().SelectMany(m => m.Declaration.Variables))
                {
                    if (v.Initializer?.Value is LiteralExpressionSyntax lit && lit.IsKind(SyntaxKind.StringLiteralExpression)) values.Add(lit.Token.ValueText);
                }
            }
        }

        return values;
    }

    [Fact] // contract "Events": the R2b events are in the catalogs, each three segments (module.entity.transition)
    public void WRQ10_WRQ11_WOM40_GivenEventCatalogs_WhenRead_ThenR2bEventsPresentAndThreeSegments()
    {
        var values = CatalogValues("RequestEvents", "WorkOrderEvents");
        string[] expected =
        [
            "requests.category.created", "requests.category.updated", "requests.category.versioned", "requests.category.retired", "requests.category.activated",
            "requests.routingrule.created", "requests.routingrule.updated", "requests.routingrule.retired",
            "requests.sitequeue.updated", "requests.request.routed",
            "workorders.customfield.requirement_updated",
        ];
        var missing = expected.Where(e => !values.Contains(e)).ToList();
        Assert.True(missing.Count == 0, "missing events: " + string.Join(", ", missing));
        Assert.All(values, v => Assert.Matches(@"^[a-z]+\.[a-z][a-z_]*\.[a-z][a-z_]*$", v));
    }

    // ============================================================================ 2. migration M034

    [Fact] // contract header "Next migration: M034": registered in the lock file (hashes: MigrationLockTests)
    public void WRQ_GivenLockFile_WhenRead_ThenM034Registered()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(RepoPaths.Backend, "tests", "Wrenchwell.Tests.Structural", "migrations.lock.json")));
        Assert.Contains(doc.RootElement.GetProperty("migrations").EnumerateObject().Select(p => p.Name), n => n.Contains(".M034_", StringComparison.Ordinal));
    }

    private static string M034Sql()
    {
        var dir = Path.Combine(Src, "Wrenchwell.Data", "Migrations", "Sql");
        var files = Directory.EnumerateFiles(dir, "M034_*.sql").ToList();
        Assert.True(files.Count >= 1, "M034_*.sql exists");
        return Regex.Replace(string.Join("\n", files.Select(File.ReadAllText)), @"\s+", " ").ToLowerInvariant();
    }

    [Fact] // F33, F34, F38: the five new tables, the additive work_request columns, the version freeze, the immutable source; additive only
    public void WRQ_GivenM034_WhenRead_ThenTablesColumnsFreezeAndAdditive()
    {
        var sql = M034Sql();
        foreach (var t in new[] { "request_category", "request_category_version", "request_routing_rule", "request_site_queue", "custom_field_type_requirement" })
        {
            Assert.Matches($@"create table (if not exists )?app\.{t} \(", sql);
        }

        // routed_team_id already exists (M033, with its team foreign key); routing_reason is the additive column of this round
        Assert.Matches(@"alter table app\.work_request[^;]*add column (if not exists )?routing_reason text", sql);
        Assert.Matches(@"on app\.request_category_version for each row execute function platform\.tg_reject_update(_delete)?\(", sql);
        Assert.Matches(@"'create' ?, ?'start' ?, ?'closeout'", sql);
        // the work order source joins the immutable keys (M030's trigger lists number, qr_code, created_at, created_by)
        Assert.Matches(@"on app\.work_order for each row execute function platform\.tg_immutable_keys\([^)]*'source'", sql);
        Assert.Contains("'other'", sql, StringComparison.Ordinal); // the locked seed's system code
        Assert.DoesNotMatch(@"\bdrop (table|column)\b|\brename\b", sql);
        Assert.DoesNotMatch(@"\bdelete from\b", sql);
    }

    // ============================================================================ 3. no literal limit

    [Fact] // F38 / stack rules "no literal threshold": the field-count limit is rule data: no literal 25 in the Work module or CustomFieldService, and the rule is seeded
    public void WOM40_GivenSources_WhenScanned_ThenNoLiteralFieldLimitAndRuleSeeded()
    {
        // R5b (disclosed edit): the comment files are out of this scan; their caps (role expansion ceiling 25 and the rest) are rule
        // data clamped by contract ceilings, checked by Run3RoundR5bTests' own no-literal scan
        var files = WorkFiles().Where(f => !Path.GetFileName(f).StartsWith("Comment", StringComparison.Ordinal))
            .Append(Path.Combine(Src, "Wrenchwell.Modules.Config", "CustomFieldService.cs")).ToList();
        var findings = new List<string>();
        foreach (var f in files)
        {
            var root = CSharpSyntaxTree.ParseText(File.ReadAllText(f), path: f).GetRoot();
            foreach (var lit in root.DescendantNodes().OfType<LiteralExpressionSyntax>().Where(l => l.IsKind(SyntaxKind.NumericLiteralExpression)))
            {
                if (lit.Ancestors().Any(a => a is AttributeListSyntax)) continue;
                if (Convert.ToDecimal(lit.Token.Value, System.Globalization.CultureInfo.InvariantCulture) == 25m)
                {
                    findings.Add($"{Path.GetFileName(f)}:{lit.GetLocation().GetLineSpan().StartLinePosition.Line + 1} literal {lit.Token.Text}");
                }
            }
        }

        Assert.True(findings.Count == 0, "literal field limit: " + string.Join("; ", findings));
        var config = File.ReadAllText(Path.Combine(Src, "Wrenchwell.Modules.Config", "CustomFieldService.cs"))
            + string.Join("\n", WorkFiles().Select(File.ReadAllText));
        Assert.Contains("custom_fields_max", config, StringComparison.Ordinal);

        // the rule is "workorders.custom_fields_max": either the full key in any set, or key custom_fields_max in the set "workorders"
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(Src, "Wrenchwell.Data", "Seed", "system-seed.json")));
        var seeded = doc.RootElement.GetProperty("rule_sets").EnumerateArray()
            .SelectMany(s => s.GetProperty("values").EnumerateArray().Select(v => (Set: s.GetProperty("name").GetString(), Value: v)))
            .Where(p => p.Value.GetProperty("key").GetString() is { } k && (k == "workorders.custom_fields_max" || $"{p.Set}.{k}" == "workorders.custom_fields_max"))
            .Select(p => p.Value).ToList();
        Assert.True(seeded.Count == 1, "workorders.custom_fields_max seeded once");
        Assert.Equal(25m, seeded[0].GetProperty("number").GetDecimal());
    }
}
