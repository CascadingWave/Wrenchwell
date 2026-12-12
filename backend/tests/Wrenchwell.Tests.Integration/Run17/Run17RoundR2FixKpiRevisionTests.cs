using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Hosting;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using static Wrenchwell.Tests.Integration.Run12.R12Insp;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run17;

/// <summary>
/// Run 17 R2 fix round (orchestrator review, item 5; QA red first; tests only, grounded at c337c588). KpiDefinitionRevisions.EnsureTextRevisionsAsync
/// (KpiDefinitionRevisions.cs:110) calls store.ValidateAndBuildAsync on the APPROVED version's stored parameters; when they fail validation it throws
/// 422 kpi_parameter_invalid, which aborts the WHOLE organization's tenant upgrade (the unit of work rolls back: the source-note correction, the
/// Run 12 cmp.clock_breaches revision and every later step). CONTRACT: that KPI is skipped (or its stored parameters used); the upgrade continues
/// without an exception and the other steps take effect.
/// Set-up only (superuser, triggers off: session_replication_role = replica; the product never does this): the organization's inv.stock_value is set
/// back to the pre-Run-16 source note, its approved version 1 parameters are forged to an invalid set ({"qa_bogus": 1}, an unknown parameter), and
/// its cmp.clock_breaches is set back to the pre-Run-12 parameters (version 1 alone, {"clock_subjects": ["work_order"]}) so the Run 12 revision
/// step (after the text step in the same upgrade) has work to do.
/// </summary>
public sealed class Run17RoundR2FixKpiRevisionTests(TestDatabase fx)
{
    private const string Stock = "inv.stock_value";
    private const string Clocks = "cmp.clock_breaches";
    private const string OldSourceNote = "Stock balances and average cost; spec R 12.4";
    private const string NewSourceNote = "Stock balances and the valuation unit cost (average, or FIFO open layers: app.part_valuation); spec R 12.4";
    private const string Def = "(SELECT id FROM app.kpi_definition WHERE org_id = @o AND code = @c)";

    private static async Task ForgeAsync(TestDatabase fx, Guid org, bool invalidStockParameters)
    {
        await using var super = await fx.OpenAsync(DbRole.Super);
        await using var tx = await super.BeginTransactionAsync();
        await Sql.ExecAsync(super, "SET LOCAL session_replication_role = replica");
        foreach (var code in new[] { Stock, Clocks })
        {
            await Sql.ExecAsync(super, $"DELETE FROM app.kpi_snapshot WHERE org_id = @o AND kpi_definition_id = {Def}", ("o", org), ("c", code));
            await Sql.ExecAsync(super, $"DELETE FROM app.kpi_definition_version WHERE org_id = @o AND kpi_definition_id = {Def} AND version_no > 1", ("o", org), ("c", code));
        }

        await Sql.ExecAsync(super, "UPDATE app.kpi_definition SET source_note = @n WHERE org_id = @o AND code = @c", ("o", org), ("c", Stock), ("n", OldSourceNote));
        if (invalidStockParameters)
        {
            await Sql.ExecAsync(super, $"UPDATE app.kpi_definition_version SET parameters = '{{\"qa_bogus\": 1}}' WHERE org_id = @o AND kpi_definition_id = {Def} AND version_no = 1",
                ("o", org), ("c", Stock));
        }

        await Sql.ExecAsync(super, $$"""
            UPDATE app.kpi_definition_version SET parameters = '{"clock_subjects": ["work_order"]}', effective_to = NULL
            WHERE org_id = @o AND kpi_definition_id = {{Def}} AND version_no = 1
            """, ("o", org), ("c", Clocks));
        await tx.CommitAsync();
    }

    private static async Task<Exception?> UpgradeAsync(Guid org, DateTimeOffset at)
    {
        Now = at;
        return await Record.ExceptionAsync(() =>
            JobServices.GetRequiredService<IUnitOfWork>().RunAsync(org, sp => sp.GetRequiredService<ITenantProvisioning>().EnsureBaselineUpgradesAsync(CancellationToken.None)));
    }

    private static async Task<string?> SourceNoteAsync(TestDatabase fx, Guid org)
    {
        await using var super = await fx.OpenAsync(DbRole.Super);
        return await Sql.ScalarAsync<string?>(super, "SELECT source_note FROM app.kpi_definition WHERE org_id = @o AND code = @c", ("o", org), ("c", Stock));
    }

    /// <summary>The KPI's versions (superuser read): "version_no|status|parameters".</summary>
    private static async Task<List<string>> VersionsAsync(TestDatabase fx, Guid org, string code)
    {
        await using var super = await fx.OpenAsync(DbRole.Super);
        return await Sql.RowsAsync(super, $"SELECT version_no::text || '|' || status || '|' || parameters::text FROM app.kpi_definition_version WHERE org_id = @o AND kpi_definition_id = {Def} ORDER BY version_no",
            ("o", org), ("c", code));
    }

    // Expected red (c337c588): the upgrade throws (422 kpi_parameter_invalid from ValidateAndBuildAsync) and rolls back: the source note stays old
    // and cmp.clock_breaches gets no draft.
    [Fact] // item 5 (red first): inv.stock_value's approved version holds invalid parameters: the tenant upgrade completes without an exception; the source note is corrected, inv.stock_value gets no draft built from the invalid set and version 1 stays approved; the Run 12 cmp.clock_breaches revision still drafts its version 2
    public async Task R2Fix_Item5_GivenInvalidStoredParameters_WhenUpgraded_ThenNoExceptionAndOtherStepsRun()
    {
        var x = await R12Pack.OrgAsync(fx, "r17-kpi-bad", Chi(2027, 3, 1, 9));
        await ForgeAsync(fx, x.Org, invalidStockParameters: true);
        Assert.Single(await VersionsAsync(fx, x.Org, Clocks)); // premise

        var ex = await UpgradeAsync(x.Org, Chi(2027, 3, 2, 9));

        Assert.True(ex is null, $"the upgrade must not fail for the whole organization: {ex?.GetType().Name}: {ex?.Message}");
        Assert.Equal(NewSourceNote, await SourceNoteAsync(fx, x.Org));
        var stock = await VersionsAsync(fx, x.Org, Stock);
        Assert.StartsWith("1|approved|", stock[0], StringComparison.Ordinal);
        Assert.DoesNotContain(stock.Skip(1), v => v.Contains("qa_bogus", StringComparison.Ordinal));
        var clocks = await VersionsAsync(fx, x.Org, Clocks);
        Assert.True(clocks.Count == 2 && clocks[1].StartsWith("2|draft|", StringComparison.Ordinal), $"the Run 12 revision still runs: {string.Join(" ; ", clocks)}");
        Assert.Contains("review_task", clocks[1], StringComparison.Ordinal);
    }

    [Fact] // item 5 (control, green today): the same organization state with VALID inv.stock_value parameters: the upgrade completes, the note is corrected and both KPIs get their draft
    public async Task R2Fix_Item5_GivenValidStoredParameters_WhenUpgraded_ThenBothRevisionsDrafted()
    {
        var x = await R12Pack.OrgAsync(fx, "r17-kpi-ok", Chi(2027, 3, 1, 9));
        await ForgeAsync(fx, x.Org, invalidStockParameters: false);

        var ex = await UpgradeAsync(x.Org, Chi(2027, 3, 2, 9));

        Assert.True(ex is null, $"{ex?.GetType().Name}: {ex?.Message}");
        Assert.Equal(NewSourceNote, await SourceNoteAsync(fx, x.Org));
        Assert.Equal(2, (await VersionsAsync(fx, x.Org, Clocks)).Count);
    }
}
