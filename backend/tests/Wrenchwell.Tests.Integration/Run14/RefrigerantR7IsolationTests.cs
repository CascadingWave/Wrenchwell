using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run14.R14;
using static Wrenchwell.Tests.Integration.Run14.R14R2;
using static Wrenchwell.Tests.Integration.Run14.R14R7;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run14;

/// <summary>
/// Run 14 R7 (RS isolation; spec R7 2.1, 10; builder H32): the one new tenant table of the round, "imported_history_row" (M255). Another
/// organization's administrator lists, accepts and rejects Alpha's staged row and batch: the unknown-id 404 body each time; at the database
/// floor the row is invisible under Bravo's tenant context (RLS, FORCE). Negative controls: NC1_ Alpha's administrator lists its batch (200),
/// NC2_ Bravo lists its own batch (200). Fixed dates; synthetic data only.
/// </summary>
public sealed class RefrigerantR7IsolationTests(TestDatabase fx)
{
    private const string Table = "imported_history_row";

    private sealed record Staged(LW L, Guid Batch, Guid Row);

    private async Task<Staged> StagedWorldAsync(string key)
    {
        var l = await LeakWorldAsync(fx, key, method: "rolling_average", charge: "120.000");
        Now = T(Date(10, 1), 9);
        var tag = await TagAsync(fx, l.Org, l.A);
        var batch = await CommittedAsync(l.Dana, HistoryCsv((tag, Date(3, 10), 18, 0, "R-404A", "leak_service", "iso line")));
        return new Staged(l, batch, RowId((await StagedAsync(fx, l.Org, l.A)).Single()));
    }

    [Fact] // RS: Bravo's administrator reads and decides Alpha's imported history: the unknown-id body; the row stays pending; RLS hides the row from Bravo's context
    public async Task ISO_ImportedHistoryRow_GivenOtherOrg_WhenReadOrDecided_ThenSame404AndHidden()
    {
        var a = await StagedWorldAsync("7iso1a");
        var b = await StagedWorldAsync("7iso1b");
        await SameNotFoundAsync(() => ListHistoryAsync(b.L.Dana, Guid.CreateVersion7()), () => ListHistoryAsync(b.L.Dana, a.Batch), "Bravo lists Alpha's batch");
        await SameNotFoundAsync(() => AcceptAsync(b.L.Dana, Guid.CreateVersion7()), () => AcceptAsync(b.L.Dana, a.Row), "Bravo accepts Alpha's row");
        await SameNotFoundAsync(() => RejectAsync(b.L.Dana, Guid.CreateVersion7()), () => RejectAsync(b.L.Dana, a.Row), "Bravo rejects Alpha's row");
        Assert.Contains("|pending|", (await StagedAsync(fx, a.L.Org, a.L.A)).Single(), StringComparison.Ordinal);
        Assert.Equal(0L, await fx.CountAsync(b.L.Org, $"SELECT count(*) FROM app.{Table} WHERE id = @r", ("r", a.Row)));
    }

    [Fact] // NC1_ negative control: Alpha's administrator lists its own batch and sees its row in app.imported_history_row
    public async Task NC1_ImportedHistoryRow_GivenOwner_WhenListed_Then200()
    {
        var a = await StagedWorldAsync("7iso2a");
        var listed = await R9Calc.OkAsync(await ListHistoryAsync(a.L.Dana, a.Batch), "NC1: Alpha lists its batch");
        Assert.Contains(a.Row.ToString(), listed.ToJsonString(), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1L, await OwnRowsAsync("imported_history_row", a.L.Org, a.Row)); // the table named as a literal (Run 8 MR8-23 scan)
    }

    [Fact] // NC2_ negative control: Bravo lists its own batch (200) while Alpha's exists
    public async Task NC2_ImportedHistoryRow_GivenOtherOrgOwnBatch_WhenListed_Then200()
    {
        _ = await StagedWorldAsync("7iso3a");
        var b = await StagedWorldAsync("7iso3b");
        var listed = await R9Calc.OkAsync(await ListHistoryAsync(b.L.Dana, b.Batch), "NC2: Bravo lists its own batch");
        Assert.Contains(b.Row.ToString(), listed.ToJsonString(), StringComparison.OrdinalIgnoreCase);
        // R7 close (Run 8 MR8-23 scan: the control names its table as a literal): Bravo's own row is present in app.imported_history_row
        Assert.Equal(1L, await OwnRowsAsync("imported_history_row", b.L.Org, b.Row));
    }

    /// <summary>R7 close: the owner-context row count of <paramref name="table"/> (the controls name their table as a literal for the Run 8 MR8-23 scan).</summary>
    private Task<long> OwnRowsAsync(string table, Guid org, Guid row) => fx.CountAsync(org, $"SELECT count(*) FROM app.{table} WHERE id = @r", ("r", row));
}
