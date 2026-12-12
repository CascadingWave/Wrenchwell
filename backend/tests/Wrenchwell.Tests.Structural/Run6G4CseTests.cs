using System.Text.RegularExpressions;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 6 Gate 4, Compliance/Security Engineer findings that a source read proves (Runs/Run6/work/cse_r6_report.md). Comments are stripped
/// before matching, so a fix explained in a comment but missing in code fails.
/// </summary>
public sealed class Run6G4CseTests
{
    private static readonly string Src = Path.Combine(RepoPaths.Backend, "src");

    private static string Code(params string[] parts)
    {
        var text = File.ReadAllText(Path.Combine([Src, .. parts]));
        text = Regex.Replace(text, @"/\*.*?\*/", string.Empty, RegexOptions.Singleline);
        return Regex.Replace(text, @"//[^\n]*", string.Empty);
    }

    [Fact] // CSE-R6-20 (CSE-R5-48 convention): WebhookEmitJob never passes the exception object to the logger (no Log*(ex, ...)); it logs the error type name only
    public void CSE_R6_20_GivenWebhookEmitJob_WhenRead_ThenLogsErrorTypeOnly()
    {
        var s = Code("Wrenchwell.Hosting", "WebhookEmitJob.cs");
        Assert.DoesNotMatch(@"\.Log(Error|Warning|Critical|Information|Debug|Trace)?\s*\(\s*(LogLevel\.\w+\s*,\s*)?ex\s*,", s);
        Assert.DoesNotMatch(@"ex\.(Message|ToString\(\)|StackTrace|InnerException)", s);
        Assert.Matches(@"ex\.GetType\(\)\.Name", s);
    }

    [Fact] // R2_06 (ReportBuilder site filter): an organization-wide dataset (OrgWide) compiled with a siteId keeps SiteFilter null (its rows cover all sites, the siteId never narrows them): the narrowing is conditioned on OrgWide
    public void R2_06_GivenOrgWideDataset_WhenCompiledWithSiteId_ThenSiteFilterNull()
    {
        var s = Code("Wrenchwell.Modules.Reporting", "ReportBuilder.cs");
        Assert.Matches(@"(narrowed\s*=\s*[^;]*OrgWide|SiteFilter\s*=\s*[^;}]*OrgWide)", s);
    }

    [Fact] // R3_05: KpiAlertService decides cost hiding through KpiCostRule.NeedsCost (the version-aware rule: bad actors ranked by cost), never the bare definition flag
    public void R3_05_GivenKpiAlertService_WhenRead_ThenCostHidingUsesKpiCostRule()
    {
        var s = Code("Wrenchwell.Modules.Reporting", "KpiAlertService.cs");
        Assert.Contains("KpiCostRule.NeedsCost(", s, StringComparison.Ordinal);
        Assert.DoesNotMatch(@"\bd\.NeedsCost\b", s);
    }

    [Fact] // R3_06: the roll-up audit after a site recompute hides cost when EITHER the site version or the roll-up row's own version needs cost (the cost rule evaluated per roll-up row, or both OR-ed)
    public void R3_06_GivenRollUpAudit_WhenRead_ThenCostHiddenIfEitherVersionNeedsCost()
    {
        var s = Code("Wrenchwell.Modules.Reporting", "KpiSnapshotService.cs");
        Assert.Matches(@"(rollCostHidden\s*=\s*[^;]*NeedsCost[^;]*\|\|[^;]*NeedsCost|in rolled\)[\s\S]{0,800}?NeedsCost\()", s);
    }

    [Fact] // R3_03b (ruling): the delivered site set never stores an empty array: an empty intersection of the report's site filter with the recipient's scope falls back to the recipient's scope sites
    public void R3_03b_GivenReportScheduleService_WhenRead_ThenEmptySiteSetFallsBackToScopeSites()
    {
        var s = Code("Wrenchwell.Modules.Reporting", "ReportScheduleService.cs");
        Assert.Matches(@"(\bsites\s*=\s*[^;]*(Length\s*[=>]=?\s*0|\.Any\(\)|Count\s*[=>]=?\s*0)[^;]*scopeSites[^;]*;|if\s*\(\s*sites\.Length\s*==\s*0\s*\)\s*sites\s*=\s*scopeSites)", s);
    }

    // Run 7 CO-R7-2 AC3 (disclosed rewrite, un-skipped): the Orchestrator ruled option (b) - one ordered statement per export, AppDbContext.cs
    // untouched - so the old REPEATABLE READ assertion no longer stated the fix. Run 7 fix round 3 FR-R7-2 (second disclosed rewrite, QA qa25):
    // the count and the read are now ONE snapshot, so the CO-R7-2 line "ExportPlan uses no isolation overload" is replaced by the FR-R7-2
    // contract (Run7FixR4Tests.SnapshotPlanProblems): AppDbContext keeps BeginTenantScopeAsync(Guid, CancellationToken = default) unchanged
    // (default isolation) and gains BeginTenantScopeAsync(Guid, IsolationLevel, CancellationToken); ExportPlan.BeginSnapshotAsync(AppDbContext,
    // CancellationToken) commits and re-opens the scope through that overload at IsolationLevel.RepeatableRead; StreamAsync does not
    // commit-and-reopen in snapshot mode; the six interactive callers (AssetExport, LocationExport, AssetClassExport, StockService,
    // AutomationRunLog, the report builder streamed export) call BeginSnapshotAsync before their count. The one-statement (no OFFSET pager)
    // checks of CO-R7-2 are kept unchanged. The behavioural proof is Integration/Run7/FixR4SnapshotTests and ExportSnapshotTests.
    [Fact] // R4_02 (rewritten Run 7 FR-R7-2): one REPEATABLE READ snapshot holds the count, the export event and the one ordered read; the paged sources still read through ExportPlan.OneStatement
    public void R4_02_GivenExportPlan_WhenStreamingTransactionOpened_ThenOneSnapshotForAllBatches()
    {
        foreach (var (project, file) in new[] { ("Wrenchwell.Modules.Work", "WorkOrderListQuery.cs"), ("Wrenchwell.Modules.Work", "RequestService.cs"), ("Wrenchwell.Modules.Automation", "AutomationRunLog.cs") })
        {
            var s = Code(project, file);
            Assert.DoesNotMatch(@"\.Skip\(\s*skip\s*\)", s);
            Assert.DoesNotMatch(@"Take\(\s*CsvStreamWriter\.BatchRows\s*\)", s);
            Assert.True(s.Contains("ExportPlan.OneStatement(", StringComparison.Ordinal), $"{file} reads its export through ExportPlan.OneStatement");
        }

        var plan = Code("Wrenchwell.Data", "ExportPlan.cs");
        Assert.Matches(@"OneStatement\s*<\s*T\s*>\s*\(", plan);

        var problems = Run7FixR4Tests.SnapshotPlanProblems(Run7FixR4Tests.LiveSnapshotSources());
        Assert.True(problems.Count == 0, "FR-R7-2 one snapshot for the count and the read:\n" + string.Join("\n", problems));
    }

    // RF1_F2 (a string match on ResetAsync's catch block) was replaced in Run 7 CO-R7-1 by behavioural tests: Run6 G4CseTests.RF2_F2 and
    // Run7 SandboxResetConcurrencyTests AC3 and AC4 (the half-built and the completed replacement are retired); see dev_status section 7.
}
