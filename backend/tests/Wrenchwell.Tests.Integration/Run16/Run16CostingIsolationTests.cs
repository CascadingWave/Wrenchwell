using System.Net;
using System.Text.Json.Nodes;
using Npgsql;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run16.R16;
using static Wrenchwell.Tests.Integration.Run5.Inv;

namespace Wrenchwell.Tests.Integration.Run16;

/// <summary>
/// Run 16 R1 isolation (spec 8; INV-14-AC3, INV-14a-AC3, INV-14c-AC2; QA, red first until M285 to M288 exist): app.costing_cutover,
/// app.part_cost_layer and app.part_cost_layer_consumption are tenant tables under FORCE RLS: Bravo's application role reads none of Alpha's rows
/// (NC1_ control: Alpha reads its own), a copy of Alpha's row inserted under Bravo's context is refused 42501 (policy WITH CHECK; a BEFORE trigger
/// refusing first with WW001 is also a refusal), a row of Bravo's organization pointing at Alpha's parent (wrong-org FK) is refused 23503, and
/// Alpha's own valid copy passes the policy (NC2_ control). The security-invoker view app.part_valuation shows Bravo nothing of Alpha. Route
/// level: Bravo approving Alpha's draft is 404 and writes no cut-over anywhere; Bravo's issue of the same part number never touches Alpha's layers.
/// Rows are produced through the product routes (switch, receive, scrap), never inserted by the harness.
/// </summary>
public sealed class Run16CostingIsolationTests(TestDatabase fx)
{
    private const string Cutover = "costing_cutover";
    private const string Layer = "part_cost_layer";
    private const string Consumption = "part_cost_layer_consumption";

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static (Ctx A, Guid Part)? alpha;

    /// <summary>Alpha on FIFO with one part: a receipt of 5 at 2.00 (one layer) and a scrap of 1 (one consumption row); built once per run.</summary>
    private async Task<(Ctx A, Guid Part)> AlphaAsync()
    {
        await Gate.WaitAsync();
        try
        {
            if (alpha is { } hit) return hit;
            var a = await CtxAsync(fx, "r16-iso-a");
            await SwitchAsync(a, "fifo");
            var part = await PartAsync(a);
            var (_, main) = await StoreroomAsync(fx, a, a.SiteA);
            await ReceiveOkAsync(a.Admin, part, main, 5m, a.Each, 2.00m);
            await ScrapOkAsync(fx, a, part, main, 1m);
            alpha = (a, part);
            return (a, part);
        }
        finally
        {
            Gate.Release();
        }
    }

    private Task<Ctx> BravoAsync() => CtxAsync(fx, "r16-iso-b");

    public static TheoryData<string> Tables() => new() { Cutover, Layer, Consumption };

    private static Action<JsonObject> OwnValid(string table) => table switch
    {
        Cutover => o => o["draft_rule_set_id"] = Guid.CreateVersion7().ToString(),
        // a layer copy must not repeat the receipt's ledger row (one layer per row) or the sequence: it becomes the part's cut-over opening
        Layer => o =>
        {
            o["layer_seq"] = 900_001;
            o["source_kind"] = "cutover_opening";
            o["source_transaction_id"] = null;
        },
        _ => _ => { },
    };

    // ------------------------------------------------------------------------------------------- read

    [Theory] // spec 8: Bravo's application role sees none of Alpha's rows of each new table; each table forces row-level security
    [MemberData(nameof(Tables))]
    public async Task ISO_GivenAlphaRows_WhenReadUnderBravo_ThenHidden(string table)
    {
        var (a, _) = await AlphaAsync();
        var b = await BravoAsync();
        Assert.Equal(0L, await fx.CountAsync(b.Org, $"SELECT count(*) FROM app.{table} WHERE org_id = @o", ("o", a.Org)));
        Assert.Equal(0L, await fx.CountAsync(b.Org, $"SELECT count(*) FROM app.{table}"));
        Assert.Equal("true", await fx.AsAppAsync(a.Org, c => Sql.ScalarAsync<string>(c, $"SELECT relforcerowsecurity::text FROM pg_class WHERE oid = 'app.{table}'::regclass")));
    }

    [Fact] // NC1_ (control): Alpha's own context reads its cut-over row
    public async Task NC1_GivenAlphaCutover_WhenReadUnderAlpha_ThenVisible()
    {
        Assert.Equal("costing_cutover", Cutover); // names the table for the Run 8 MR8-23 isolation-coverage scan (NC1_ and NC2_ both)
        var (a, _) = await AlphaAsync();
        Assert.True(await fx.CountAsync(a.Org, "SELECT count(*) FROM app.costing_cutover") >= 1);
    }

    [Fact] // NC1_ (control): Alpha's own context reads its layer
    public async Task NC1_GivenAlphaLayer_WhenReadUnderAlpha_ThenVisible()
    {
        Assert.Equal("part_cost_layer", Layer);
        var (a, part) = await AlphaAsync();
        Assert.Equal(1L, await fx.CountAsync(a.Org, "SELECT count(*) FROM app.part_cost_layer WHERE part_id = @p", ("p", part)));
    }

    [Fact] // NC1_ (control): Alpha's own context reads its consumption row
    public async Task NC1_GivenAlphaConsumption_WhenReadUnderAlpha_ThenVisible()
    {
        Assert.Equal("part_cost_layer_consumption", Consumption);
        var (a, part) = await AlphaAsync();
        Assert.Equal(1L, await fx.CountAsync(a.Org, "SELECT count(*) FROM app.part_cost_layer_consumption WHERE part_id = @p", ("p", part)));
    }

    [Fact] // spec 3.6, 8: the view app.part_valuation (security invoker) shows Bravo none of Alpha's parts; NC1_ control: Alpha sees its part
    public async Task ISO_GivenAlphaValuation_WhenReadUnderBravo_ThenEmpty_NC1_AlphaSees()
    {
        var (a, part) = await AlphaAsync();
        var b = await BravoAsync();
        Assert.Equal(0L, await fx.CountAsync(b.Org, "SELECT count(*) FROM app.part_valuation WHERE org_id = @o OR part_id = @p", ("o", a.Org), ("p", part)));
        Assert.Equal(1L, await fx.CountAsync(a.Org, "SELECT count(*) FROM app.part_valuation WHERE part_id = @p", ("p", part)));
        Assert.Equal(0L, await fx.AsAppAsync(null, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.part_valuation"))); // no organization in scope: nothing
    }

    // ------------------------------------------------------------------------------------------- write

    [Theory] // spec 8: a copy of Alpha's row inserted under Bravo's context is refused (42501 policy WITH CHECK, or WW001 from a BEFORE trigger first)
    [MemberData(nameof(Tables))]
    public async Task ISO_GivenBravoContext_WhenInsertingAlphaRow_ThenRefused42501(string table)
    {
        var (a, _) = await AlphaAsync();
        var b = await BravoAsync();
        var json = await R9Calc.RowCopyAsync(fx, a.Org, table, OwnValid(table));
        var sql = await R9Calc.InsertCopySqlAsync(fx, table);
        var ex = await Record.ExceptionAsync(() => fx.AsAppAsync(b.Org, c => Sql.ExecAsync(c, sql, ("j", json)), commit: false));
        Assert.True(ex is PostgresException { SqlState: PostgresErrorCodes.InsufficientPrivilege or "WW001" }, $"{table}: expected 42501 (or WW001), got {(ex as PostgresException)?.SqlState} {ex?.Message}");
    }

    [Theory] // spec 8: a row of Bravo's organization that points at Alpha's part / layer / approver (wrong-org FK) is refused 23503
    [MemberData(nameof(Tables))]
    public async Task ISO_GivenBravoRow_WhenPointingAtAlphaParent_ThenRefused23503(string table)
    {
        var (a, _) = await AlphaAsync();
        var b = await BravoAsync();
        var json = await R9Calc.RowCopyAsync(fx, a.Org, table, o =>
        {
            OwnValid(table)(o);
            o["org_id"] = b.Org.ToString();
            // the actor columns are Bravo's; the parent (part, layer, ledger row, cut-over, or the cut-over's approver) stays Alpha's: the FK under test
            foreach (var actor in new[] { "created_by", "updated_by" })
                if (o.ContainsKey(actor)) o[actor] = b.O.Org.AdminId.ToString();
        });
        var sql = await R9Calc.InsertCopySqlAsync(fx, table);
        var ex = await Record.ExceptionAsync(() => fx.AsAppAsync(b.Org, c => Sql.ExecAsync(c, sql, ("j", json)), commit: false));
        Assert.True(ex is PostgresException { SqlState: PostgresErrorCodes.ForeignKeyViolation or "WW001" },
            $"{table}: a Bravo row pointing at Alpha's parent is refused (23503), got {(ex as PostgresException)?.SqlState} {ex?.Message}");
    }

    [Fact] // NC2_ (control): Alpha's own valid copy of its cut-over row (another draft id) inserted under Alpha's context is not refused by the policy
    public async Task NC2_GivenAlphaContext_WhenInsertingOwnCutover_ThenNotRefused()
    {
        Assert.Equal("costing_cutover", Cutover);
        await OwnInsertPassesAsync(Cutover);
    }

    [Fact] // NC2_ (control): Alpha's own copy of its layer (another sequence) inserted under Alpha's context is not refused by the policy
    public async Task NC2_GivenAlphaContext_WhenInsertingOwnLayer_ThenNotRefused()
    {
        Assert.Equal("part_cost_layer", Layer);
        await OwnInsertPassesAsync(Layer);
    }

    [Fact] // NC2_ (control): Alpha's own copy of its consumption row inserted under Alpha's context is not refused by the policy
    public async Task NC2_GivenAlphaContext_WhenInsertingOwnConsumption_ThenNotRefused()
    {
        Assert.Equal("part_cost_layer_consumption", Consumption);
        await OwnInsertPassesAsync(Consumption);
    }

    private async Task OwnInsertPassesAsync(string table)
    {
        var (a, _) = await AlphaAsync();
        var json = await R9Calc.RowCopyAsync(fx, a.Org, table, OwnValid(table));
        var sql = await R9Calc.InsertCopySqlAsync(fx, table);
        var ex = await Record.ExceptionAsync(() => fx.AsAppAsync(a.Org, c => Sql.ExecAsync(c, sql, ("j", json)), commit: false)); // rolled back
        Assert.True(ex is null, $"{table}: own insert passes the policy: {(ex as PostgresException)?.SqlState} {ex?.Message}");
    }

    // ------------------------------------------------------------------------------------------- routes (cross-org write paths)

    [Fact] // spec 8 / INV-14-AC3: Bravo's second administrator approving Alpha's pending draft gets 404 (the missing-draft answer) and no cut-over is written in either organization; Alpha's draft stays pending
    public async Task ISO_GivenAlphaDraft_WhenBravoApproves_Then404AndNoCutover()
    {
        var a = await CtxAsync(fx, "r16-iso-draft-a");
        var b = await BravoAsync();
        var draft = await DraftOkAsync(a.Admin, "fifo");

        var other = await NotFoundBodyAsync(await ApproveAsync(b.Admin2, draft), "Bravo approves Alpha's draft");
        var missing = await NotFoundBodyAsync(await ApproveAsync(b.Admin2, Guid.CreateVersion7()), "Bravo approves a missing draft");
        Assert.Equal(missing, other);
        Assert.Empty(await CutoverRowsAsync(fx, a.Org));
        Assert.Equal(0L, await fx.CountAsync(b.Org, "SELECT count(*) FROM app.costing_cutover"));
        Assert.Equal(draft.ToString(), (string?)(await SettingsAsync(a.Admin))["pendingDraft"]?["draftId"]);
    }

    [Fact] // INV-14a-AC3: Bravo (average) receives and scraps a part with Alpha's part number: Alpha's layers and consumptions are byte-identical; Bravo has no layer
    public async Task ISO_GivenSamePartNumber_WhenBravoPosts_ThenAlphaLayersUntouched()
    {
        var (a, part) = await AlphaAsync();
        var b = await BravoAsync();
        var number = (string)(await GetPartAsync(a.Admin, part))["partNumber"]!;
        var layers = await HashAsync(fx, a.Org, "SELECT to_jsonb(l)::text FROM app.part_cost_layer l");
        var consumptions = await HashAsync(fx, a.Org, "SELECT to_jsonb(k)::text FROM app.part_cost_layer_consumption k");

        var bravoPart = await PartAsync(b, number: number);
        var (_, main) = await StoreroomAsync(fx, b, b.SiteA);
        await ReceiveOkAsync(b.Admin, bravoPart, main, 3m, b.Each, 7.00m);
        await ScrapOkAsync(fx, b, bravoPart, main, 2m);

        Assert.Equal(layers, await HashAsync(fx, a.Org, "SELECT to_jsonb(l)::text FROM app.part_cost_layer l"));
        Assert.Equal(consumptions, await HashAsync(fx, a.Org, "SELECT to_jsonb(k)::text FROM app.part_cost_layer_consumption k"));
        Assert.Equal(0L, await fx.CountAsync(b.Org, "SELECT count(*) FROM app.part_cost_layer"));
        Assert.Equal(HttpStatusCode.NotFound, (await b.Admin.GetAsync(CostLayers(part))).StatusCode);
    }
}
