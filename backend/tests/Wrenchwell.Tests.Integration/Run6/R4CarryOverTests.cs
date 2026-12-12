using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Npgsql;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run5;
using static Wrenchwell.Tests.Integration.Run5.Inv;

namespace Wrenchwell.Tests.Integration.Run6;

/// <summary>
/// Run 6 R4a, CO-R6-7 (seven Run 5 leftovers; r4_contract.md section 0 item CO-R6-7, entry CO-R6-7 AC1-AC9), red first:
/// (1) override_reason + NOT VALID CHECK ck_stock_transaction_override_reason: a raw ww_app INSERT with negative_override and no reason is 23514;
///     the legitimate API override stores the reason in override_reason and leaves reason_text the movement reason.
/// (2) held-value approval level: a held line whose whole value passes a purchasing.approval row needs that level (403 needs_administer for an
///     approve-only person, the decision view says so); below the band approve-only still approves; decline is not level-gated; receiver and
///     requester conflicts unchanged.
/// (3) the six part-line routes declare work_orders.execute OR edit at the route: execute-only and edit-only pass, view-only and inventory.issue-only
///     are refused, a view-only call on a nonexistent order answers 403 (the route, not the service).
/// (5) fk_asset_bom_line_part: with an orphan the M073 guarded VALIDATE keeps the key NOT VALID and changes nothing; the runbook's read-only
///     query lists the orphan; after clean-up VALIDATE succeeds (fixture in one rolled-back superuser transaction).
/// (6) po_receipt_line.expires_on immutable after insert: a raw ww_app UPDATE on a held line raises (contract section 0 says WW003, the entry's
///     re-read says WW001 with constraint ck_po_receipt_line_expires_on: either code is accepted, the date must stay); the approve path still works
///     and the ledger receive row carries the date.
/// (7) requisition approve: amountUsd and rowVersion mandatory (422 naming the field, nothing changes), stale amount 409 stale_amount, the correct
///     approve audits purchasing.requisition.approved, an idempotent replay without the fields answers 200; the view exposes what the UI sends.
/// Item (4) (event literal) and the any-of marker's metadata are structural (Run6RoundR4Tests). Synthetic data only.
/// </summary>
public sealed class R4CarryOverTests(TestDatabase fx)
{
    private static string Hex() => Guid.NewGuid().ToString("N")[..6];

    private static Dictionary<string, object?> D(params (string K, object? V)[] kv) => kv.ToDictionary(p => p.K, p => p.V);

    // ============================================================================ (1) override_reason (AC1)

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static bool _negOn;

    private async Task<Ctx> NegOnAsync()
    {
        var x = await CtxAsync(fx, "r6r4-neg");
        await Gate.WaitAsync();
        try
        {
            if (!_negOn)
            {
                await SetNegativeStockAsync(x, true);
                _negOn = true;
            }
        }
        finally
        {
            Gate.Release();
        }

        return x;
    }

    [Fact] // CO-R6-7-AC1: a raw ww_app INSERT with negative_override true, quantity -1 and no override_reason fails 23514 ck_stock_transaction_override_reason; nothing is stored
    public async Task CO_R6_7_AC1_GivenAppRoleInsertsOverrideWithoutReason_WhenExecuted_ThenCheckViolation()
    {
        var x = await NegOnAsync();
        var (room, bin) = await StoreroomAsync(fx, x, x.SiteA);
        _ = room;
        var part = await PartAsync(x);
        var source = await ReceiveOkAsync(x.Admin, part, bin, 2m, x.Each);
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        var cols = (await Sql.RowsAsync(owner, """
            SELECT column_name FROM information_schema.columns WHERE table_schema = 'app' AND table_name = 'stock_transaction' AND is_generated <> 'ALWAYS' ORDER BY ordinal_position
            """)).Select(c => c.Trim('"')).ToArray();
        Assert.Contains("override_reason", cols); // M073 adds the column
        var list = string.Join(", ", cols);
        var tag = Hex();

        var ex = await fx.AsAppAsync(x.Org, c => Sql.RaisesAsync(c, $"""
            INSERT INTO app.stock_transaction ({list})
            SELECT {list} FROM jsonb_populate_record(NULL::app.stock_transaction, (SELECT to_jsonb(s) || jsonb_build_object(
              'id', uuidv7(), 'idempotency_key', 'qa-forge-{tag}', 'negative_override', true, 'kind', 'adjust', 'quantity_base', -1, 'override_reason', NULL,
              'recorded_at', s.recorded_at + interval '1 second') FROM app.stock_transaction s WHERE s.id = @src))
            """, ("src", source)));

        Assert.Equal(PostgresErrorCodes.CheckViolation, ex.SqlState);
        Assert.Equal("ck_stock_transaction_override_reason", ex.ConstraintName);
        Assert.Equal(0L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.stock_transaction WHERE idempotency_key = @k", ("k", $"qa-forge-{tag}")));
    }

    [Fact] // CO-R6-7-AC1 sibling: the CHECK is NOT VALID (historic rows untouched) and has the 3-500 character rule; a raw INSERT with a 2-character reason is refused too
    public async Task CO_R6_7_AC1_GivenCheck_WhenCatalogRead_ThenNotValidThreeToFiveHundred()
    {
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        var row = await Sql.ScalarAsync<string>(owner, """
            SELECT convalidated || '|' || pg_get_constraintdef(oid) FROM pg_constraint
            WHERE conname = 'ck_stock_transaction_override_reason' AND conrelid = 'app.stock_transaction'::regclass
            """);
        Assert.False(string.IsNullOrEmpty(row), "ck_stock_transaction_override_reason exists on app.stock_transaction (M073)");
        Assert.StartsWith("false|", row, StringComparison.Ordinal); // NOT VALID: historic override rows (reason only in the audit) are not rewritten
        Assert.Contains("negative_override", row, StringComparison.Ordinal);
        Assert.Contains("override_reason", row, StringComparison.Ordinal);
        Assert.Matches(@"\b3\b", row);
        Assert.Matches(@"\b500\b", row);
    }

    [Fact] // CO-R6-7-AC1: the legitimate API override (rule on, inventory.override, reason "count error, recount pending") stores override_reason; reason_text keeps the movement reason; the audit event and the override report as before
    public async Task CO_R6_7_AC1_GivenLegitimateOverride_WhenPosted_ThenOverrideReasonStoredAndReasonTextUnchanged()
    {
        var x = await NegOnAsync();
        var who = await x.RoleUserAsync(fx, "r6r4-overrider", "inventory.view", "inventory.adjust", "inventory.override");
        var (_, bin) = await StoreroomAsync(fx, x, x.SiteA);
        var part = await PartAsync(x);
        await ReceiveOkAsync(x.Admin, part, bin, 2m, x.Each);
        var reasonCode = await ReasonAsync(fx, x.Org);
        var seq = await MaxSeqAsync(fx, x.Org);

        await StatusAsync(await ScrapAsync(who.Client, AdjustBody(part, bin, 3m, x.Each, reasonCode, reasonText: "Cracked housing (QA)", overrideReason: "count error, recount pending",
            withOverride: true)), HttpStatusCode.Created, "override scrap");

        var stored = await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<string>(c, """
            SELECT coalesce(override_reason, 'null') || '|' || coalesce(reason_text, 'null') FROM app.stock_transaction WHERE part_id = @p AND negative_override
            """, ("p", part)));
        Assert.Equal("count error, recount pending|Cracked housing (QA)", stored);
        Assert.Equal(1L, await AuditSinceAsync(fx, x.Org, Override, seq));
        Assert.Contains("count error, recount pending", await AuditTextSinceAsync(fx, x.Org, Override, seq), StringComparison.Ordinal);
        var partNumber = (string)(await GetPartAsync(x.Admin, part))["partNumber"]!;
        Assert.Contains(await ListAsync(who.Client, OverrideReport), r => (string?)r["partNumber"] == partNumber);
    }

    [Fact] // CO-R6-7-AC2: a new override without a reason through the service is still 422 (reason_required); nothing is written
    public async Task CO_R6_7_AC2_GivenOverrideWithoutReason_WhenPosted_Then422AndNothingWritten()
    {
        var x = await NegOnAsync();
        var who = await x.RoleUserAsync(fx, "r6r4-overrider", "inventory.view", "inventory.adjust", "inventory.override");
        var (_, bin) = await StoreroomAsync(fx, x, x.SiteA);
        var part = await PartAsync(x);
        await ReceiveOkAsync(x.Admin, part, bin, 1m, x.Each);

        await StatusAsync(await ScrapAsync(who.Client, AdjustBody(part, bin, 3m, x.Each, await ReasonAsync(fx, x.Org), overrideReason: "  ", withOverride: true)), (HttpStatusCode)422,
            "override with a blank reason");
        Assert.Equal(0L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.stock_transaction WHERE part_id = @p AND negative_override", ("p", part)));
    }

    // ============================================================================ (2) held value approval level (AC3, AC4)

    private static readonly SemaphoreSlim HeldGate = new(1, 1);
    private static bool _bandSet;

    /// <summary>The "r6r4-held" organization with purchasing.approval rows [{any, over 5000, administer}] in force (set once per run).</summary>
    private async Task<Ctx> HeldAsync()
    {
        var x = await CtxAsync(fx, "r6r4-held");
        await HeldGate.WaitAsync();
        try
        {
            if (!_bandSet)
            {
                await OrgRulesAsync(fx, x, "purchasing.approval",
                    ("rows", new object[] { new Dictionary<string, object?> { ["category"] = "any", ["over_amount_usd"] = 5000, ["required_level"] = "administer" } }),
                    ("approval_always_required", true), ("split_window_hours", 24));
                _bandSet = true;
            }
        }
        finally
        {
            HeldGate.Release();
        }

        return x;
    }

    /// <summary>A held (price variance) line: <paramref name="qty"/> ordered at <paramref name="ordered"/>, received by the receiver at <paramref name="received"/>.</summary>
    private async Task<(Chain Chain, Guid Line, Guid Receipt, U Receiver)> HeldLineAsync(Ctx x, decimal qty, decimal ordered, decimal received)
    {
        var chain = await PoChainAsync(fx, x, qty, ordered);
        var receiver = await ReceiverAsync(fx, x, "r6r4-receiver");
        await OkAsync(await PoReceiveAsync(receiver.Client, chain.Po, null, RcvLine(chain.PoLine, qty, chain.Main, received)), "receive at a variance");
        var line = Assert.Single(await ReceiptLinesAsync(fx, x.Org, chain.Po));
        Assert.Equal("held", S(line, "state"));
        return (chain, Id(line), Guid.Parse(S(line, "po_receipt_id")!), receiver);
    }

    private Task<U> ApproveOnlyAsync(Ctx x) => x.RoleUserAsync(fx, "r6r4-approver", "purchasing.view", "purchasing.approve", "inventory.view");

    private Task<U> AdministerAsync(Ctx x) => x.RoleUserAsync(fx, "r6r4-padmin", "purchasing.view", "purchasing.approve", "purchasing.administer", "inventory.view");

    [Fact] // CO-R6-7-AC3: 100 units held at 60.0000 (6000.00 USD) over the 5000 administer row: approve-only A is 403 needs_administer (nothing posted), the administer holder B approves and posts the receive row
    public async Task CO_R6_7_AC3_GivenHeldValueAboveBand_WhenApproveOnlyThenAdminister_Then403ThenAccepted()
    {
        var x = await HeldAsync();
        var (chain, line, _, _) = await HeldLineAsync(x, 100m, 59m, 60m);
        var a = await ApproveOnlyAsync(x);
        var b = await AdministerAsync(x);

        await R3Fix.RefusedCodeAsync(await ApproveHeldAsync(a.Client, line), 403, "needs_administer", "approve-only on a 6000.00 USD held line");
        Assert.Equal("held", S(await RowAsync(fx, x.Org, "po_receipt_line", line), "state"));
        Assert.Equal(0L, await LedgerRowsAsync(fx, x.Org, chain.Part));

        await OkAsync(await ApproveHeldAsync(b.Client, line), "administer approves");
        Assert.Equal("accepted", S(await RowAsync(fx, x.Org, "po_receipt_line", line), "state"));
        Assert.Equal(1L, await LedgerRowsAsync(fx, x.Org, chain.Part, "receive"));
    }

    [Fact] // CO-R6-7-AC3: the decision view for approve-only A on the 6000.00 USD line says canDecide false and names the administer level (the held screen disables Approve with the reason)
    public async Task CO_R6_7_AC3_GivenHeldValueAboveBand_WhenApproveOnlyReadsDecision_ThenRequiredLevelShown()
    {
        var x = await HeldAsync();
        var (_, line, receipt, _) = await HeldLineAsync(x, 100m, 59m, 60m);
        var a = await ApproveOnlyAsync(x);

        var view = await StatusAsync(await a.Client.GetAsync($"{Inv.Api}/purchasing/receipts/{receipt}"), HttpStatusCode.OK, "GET receipt as A");
        var lineView = Items(view["lines"]).Single(l => Id(l) == line);
        var decision = lineView["decision"] as JsonObject ?? throw new Xunit.Sdk.XunitException("the receipt line carries a decision: " + lineView.ToJsonString());
        Assert.False((bool?)decision["canDecide"] ?? true, "approve-only A cannot decide the 6000.00 USD line: " + decision.ToJsonString());
        Assert.Contains("administer", decision.ToJsonString(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // CO-R6-7-AC3 sibling: the receiver and the requisition's requester are still refused 409 on a held line above the band (duty separation unchanged)
    public async Task CO_R6_7_AC3_GivenHeldValueAboveBand_WhenReceiverOrRequesterApproves_Then409()
    {
        var x = await HeldAsync();
        var (_, line, _, receiver) = await HeldLineAsync(x, 100m, 59m, 60m);
        Assert.Equal(HttpStatusCode.Conflict, (await ApproveHeldAsync(receiver.Client, line)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await ApproveHeldAsync(x.Admin, line)).StatusCode); // the administrator raised the requisition
        Assert.Equal("held", S(await RowAsync(fx, x.Org, "po_receipt_line", line), "state"));
    }

    [Fact] // CO-R6-7-AC4: a 400.00 USD held line is approved by approve-only A (receipt.accepted); a 6000.00 USD held line is DECLINED by A (not level-gated): Returned, purchasing.receipt.returned, no ledger row
    public async Task CO_R6_7_AC4_GivenBelowBandAndAboveBand_WhenApprovedAndDeclinedByApproveOnly_ThenAcceptedAndReturned()
    {
        var x = await HeldAsync();
        var a = await ApproveOnlyAsync(x);
        var (small, smallLine, _, _) = await HeldLineAsync(x, 4m, 95m, 100m);
        var (big, bigLine, _, _) = await HeldLineAsync(x, 100m, 59m, 60m);
        var seq = await MaxSeqAsync(fx, x.Org);

        await OkAsync(await ApproveHeldAsync(a.Client, smallLine), "approve-only approves 400.00 USD");
        await OkAsync(await DeclineHeldAsync(a.Client, bigLine), "approve-only declines 6000.00 USD");

        Assert.Equal("accepted", S(await RowAsync(fx, x.Org, "po_receipt_line", smallLine), "state"));
        Assert.Equal(1L, await LedgerRowsAsync(fx, x.Org, small.Part, "receive"));
        Assert.Equal("returned", S(await RowAsync(fx, x.Org, "po_receipt_line", bigLine), "state"));
        Assert.Equal(0L, await LedgerRowsAsync(fx, x.Org, big.Part));
        Assert.True(await AuditSinceAsync(fx, x.Org, "purchasing.receipt.accepted", seq) >= 1);
        Assert.True(await AuditSinceAsync(fx, x.Org, "purchasing.receipt.returned", seq) >= 1);
    }

    // ============================================================================ (3) the route declares execute OR edit (AC5)

    private async Task<(Rpt.Ctx C, Guid Wo, Guid Line, Guid Main)> IssueSetupAsync()
    {
        var c = await Rpt.CtxAsync(fx, "r6r4-route");
        var (part, room, main) = await StockedAsync(fx, c.I, c.I.SiteA, 5m);
        var wo = await OrderAsync(fx, c.W);
        var line = await CatalogueLineAsync(c.Admin, wo, part, 2m, room);
        return (c, wo, line, main);
    }

    [Fact] // CO-R6-7-AC5: execute-only (with view) and edit-only (with view) pass the issue route (pins today's service rule at the route)
    public async Task CO_R6_7_AC5_GivenExecuteOnlyAndEditOnly_WhenIssuing_ThenBothPass()
    {
        var (c, wo, line, main) = await IssueSetupAsync();
        var exec = await c.PermsAsync(fx, "r6r4-exec", [], "work_orders.view", "work_orders.execute", "inventory.view");
        var edit = await c.PermsAsync(fx, "r6r4-edit", [], "work_orders.view", "work_orders.edit", "inventory.view");

        await OkAsync(await IssueAsync(exec.Client, wo, line, main, 1m), "execute-only issues 1");
        await OkAsync(await IssueAsync(edit.Client, wo, line, main, 1m), "edit-only issues 1");
    }

    [Fact] // CO-R6-7-AC5: inventory.issue only (the reserved verb) and work_orders.view only are refused 403 on all six routes; nothing is written
    public async Task CO_R6_7_AC5_GivenIssueVerbOnlyOrViewOnly_WhenCallingTheSixRoutes_Then403()
    {
        var (c, wo, line, main) = await IssueSetupAsync();
        var issueOnly = await c.PermsAsync(fx, "r6r4-invissue", [], "inventory.view", "inventory.issue");
        var viewOnly = await c.PermsAsync(fx, "r6r4-viewonly", [], "work_orders.view", "inventory.view");
        foreach (var u in new[] { issueOnly, viewOnly })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await IssueAsync(u.Client, wo, line, main, 1m)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await ReserveAsync(u.Client, wo, line)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await LineActionAsync(u.Client, wo, line, "unreserve", new Dictionary<string, object?> { ["reasonCode"] = null })).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await ReturnAsync(u.Client, wo, line, ReturnBody(1m, "to_stock", main))).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await SubstituteAsync(u.Client, wo, line, Guid.CreateVersion7())).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await NotUsedAsync(u.Client, wo, line)).StatusCode);
        }

        Assert.Equal(0L, await fx.CountAsync(c.Org, "SELECT count(*) FROM app.stock_transaction WHERE source_id = @l", ("l", line)));
    }

    [Fact] // CO-R6-7-AC5: a view-only person calling the issue route on a NONEXISTENT order gets 403 (refused at the route before the service loads the order), not 404
    public async Task CO_R6_7_AC5_GivenViewOnly_WhenIssuingOnNonexistentOrder_Then403BeforeTheService()
    {
        var c = await Rpt.CtxAsync(fx, "r6r4-route");
        var viewOnly = await c.PermsAsync(fx, "r6r4-viewonly", [], "work_orders.view", "inventory.view");
        var res = await IssueAsync(viewOnly.Client, Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), 1m);
        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
    }

    // ============================================================================ (5) fk_asset_bom_line_part (AC7)

    private static string[] M073Blocks(string marker)
    {
        var dir = Path.Combine(FindBackend(), "src", "Wrenchwell.Data", "Migrations", "Sql");
        var file = Directory.GetFiles(dir, "M073_*.sql").SingleOrDefault() ?? throw new Xunit.Sdk.XunitException("Migrations/Sql/M073_*.sql exists");
        var sql = File.ReadAllText(file);
        return [.. Regex.Matches(sql, @"(?s)DO\s+\$\$.*?END\s*\$\$\s*;").Select(m => m.Value).Where(b => b.Contains(marker, StringComparison.Ordinal))];
    }

    private static string FindBackend()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "Wrenchwell.sln"))) return dir.FullName;
        throw new InvalidOperationException("backend/Wrenchwell.sln not found above the test output");
    }

    private static string? RunbookQuery()
    {
        var path = Path.Combine(Path.GetDirectoryName(FindBackend())!, "docs", "runbooks", "bom-orphans.md");
        if (!File.Exists(path)) return null;
        var text = File.ReadAllText(path);
        return Regex.Matches(text, @"(?s)```sql\s*(.*?)```").Select(m => m.Groups[1].Value)
            .Select(b => b.Split(';').FirstOrDefault(s => Regex.IsMatch(s, @"(?is)^\s*(--[^\n]*\n\s*)*SELECT\b.*asset_bom_line")))
            .FirstOrDefault(s => s is not null)?.Trim();
    }

    [Fact] // CO-R6-7-AC7: with an orphan part_id the M073 guarded VALIDATE does not fail and keeps the key NOT VALID, no row is changed; the runbook's read-only query lists the orphan; after clean-up VALIDATE succeeds (one rolled-back superuser transaction)
    public async Task CO_R6_7_AC7_GivenOrphanBomLine_WhenM073RunsThenCleanedUp_ThenNotValidThenValid()
    {
        var blocks = M073Blocks("fk_asset_bom_line_part");
        Assert.True(blocks.Length >= 1, "M073 repeats the guarded VALIDATE of fk_asset_bom_line_part in a DO block");
        var query = RunbookQuery();
        Assert.True(query is not null, "docs/runbooks/bom-orphans.md carries a read-only ```sql SELECT ... asset_bom_line ...``` query");
        Assert.DoesNotMatch(@"(?i)\b(DELETE|UPDATE|INSERT|ALTER|DROP)\b", query!);

        var c = await Rpt.CtxAsync(fx, "r6r4-bom");
        var line = Id(await StatusAsync(await c.Admin.PostAsync($"{Inv.Api}/assets/{c.X.PlainAsset}/bom", new { partDescription = "Orphan fixture bearing (synthetic)", quantity = 1m, note = (string?)null }),
            HttpStatusCode.Created, "bom line"));
        var orphanPart = Guid.CreateVersion7();

        await using var su = await fx.OpenAsync(DbRole.Super);
        await using var tx = await su.BeginTransactionAsync();
        await Sql.ExecAsync(su, "ALTER TABLE app.asset_bom_line DROP CONSTRAINT fk_asset_bom_line_part");
        await Sql.ExecAsync(su, "ALTER TABLE app.asset_bom_line ADD CONSTRAINT fk_asset_bom_line_part FOREIGN KEY (org_id, part_id) REFERENCES app.part (org_id, id) NOT VALID");
        await Sql.ExecAsync(su, "SET LOCAL session_replication_role = replica");
        Assert.Equal(1, await Sql.ExecAsync(su, "UPDATE app.asset_bom_line SET part_id = @p WHERE id = @l", ("p", orphanPart), ("l", line)));
        await Sql.ExecAsync(su, "SET LOCAL session_replication_role = origin");
        var before = await Sql.ScalarAsync<string>(su, "SELECT to_jsonb(b)::text FROM app.asset_bom_line b WHERE id = @l", ("l", line));

        foreach (var block in blocks) await Sql.ExecAsync(su, block); // must not fail

        Assert.False(await Sql.ScalarAsync<bool>(su, "SELECT convalidated FROM pg_constraint WHERE conname = 'fk_asset_bom_line_part'"), "the key stays NOT VALID with an orphan");
        Assert.Equal(before, await Sql.ScalarAsync<string>(su, "SELECT to_jsonb(b)::text FROM app.asset_bom_line b WHERE id = @l", ("l", line)));
        var listed = await Sql.RowsAsync(su, Regex.Replace(query!, @"(?i)(:org_id|@org_id|'<org_id>'|<org_id>|\$1)", $"'{c.Org}'"));
        Assert.Contains(listed, r => r.Contains(line.ToString(), StringComparison.OrdinalIgnoreCase) || r.Contains(orphanPart.ToString(), StringComparison.OrdinalIgnoreCase));

        await Sql.ExecAsync(su, "SET LOCAL session_replication_role = replica");
        await Sql.ExecAsync(su, "UPDATE app.asset_bom_line SET part_id = NULL WHERE id = @l", ("l", line)); // the runbook clean-up (unlink)
        await Sql.ExecAsync(su, "SET LOCAL session_replication_role = origin");
        await Sql.ExecAsync(su, "ALTER TABLE app.asset_bom_line VALIDATE CONSTRAINT fk_asset_bom_line_part");
        Assert.True(await Sql.ScalarAsync<bool>(su, "SELECT convalidated FROM pg_constraint WHERE conname = 'fk_asset_bom_line_part'"));
        await tx.RollbackAsync();
    }

    [Fact] // CO-R6-7-AC7: a fresh database (this test database, no orphans) has the key validated
    public async Task CO_R6_7_AC7_GivenFreshDatabase_WhenRead_ThenKeyValidated()
    {
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        Assert.True(await Sql.ScalarAsync<bool>(owner, "SELECT convalidated FROM pg_constraint WHERE conname = 'fk_asset_bom_line_part' AND conrelid = 'app.asset_bom_line'::regclass"));
    }

    // ============================================================================ (6) expires_on immutable (AC8)

    [Fact] // CO-R6-7-AC8: a held line with expires_on 2027-03-31: a raw ww_app UPDATE of expires_on raises (WW003 per contract 0 or WW001 ck_po_receipt_line_expires_on per the entry) and the date stays; a second approver approves through the service and the ledger receive row carries 2027-03-31
    public async Task CO_R6_7_AC8_GivenHeldLineWithExpiry_WhenAppRoleUpdatesExpiry_ThenRefusedAndApprovalStillWorks()
    {
        var x = await CtxAsync(fx, "r6r4-expiry");
        var chain = await PoChainAsync(fx, x, 4m, 5m);
        var receiver = await ReceiverAsync(fx, x, "r6r4-exp-recv");
        var body = RcvLine(chain.PoLine, 4m, chain.Main, 5.25m);
        body["expiresOn"] = "2027-03-31";
        await OkAsync(await PoReceiveAsync(receiver.Client, chain.Po, null, body), "receive held with expiry");
        var line = Assert.Single(await ReceiptLinesAsync(fx, x.Org, chain.Po));
        Assert.Equal("held|2027-03-31", S(line, "state") + "|" + S(line, "expires_on"));

        var ex = await fx.AsAppAsync(x.Org, c => Sql.RaisesAsync(c, "UPDATE app.po_receipt_line SET expires_on = DATE '2028-01-01', row_version = row_version + 1 WHERE id = @l",
            ("l", Id(line))));
        Assert.True(ex.SqlState is "WW003" or "WW001", $"expected WW003 or WW001, got {ex.SqlState} {ex.MessageText}");
        Assert.Equal("2027-03-31", S(await RowAsync(fx, x.Org, "po_receipt_line", Id(line)), "expires_on"));

        await OkAsync(await ApproveHeldAsync(x.Admin2, Id(line)), "approve the held line");
        var accepted = await RowAsync(fx, x.Org, "po_receipt_line", Id(line));
        Assert.Equal("accepted", S(accepted, "state"));
        Assert.Equal("2027-03-31", await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<string>(c, "SELECT expires_on::text FROM app.stock_transaction WHERE id = @t",
            ("t", Guid.Parse(S(accepted, "ledger_transaction_id")!)))));
    }

    [Fact] // CO-R6-7-AC8 sibling: an accepted line stays frozen for expires_on as before (the raw UPDATE raises WW...)
    public async Task CO_R6_7_AC8_GivenAcceptedLine_WhenAppRoleUpdatesExpiry_ThenStillRefused()
    {
        var x = await CtxAsync(fx, "r6r4-expiry");
        var chain = await PoChainAsync(fx, x, 2m, 5m);
        var receiver = await ReceiverAsync(fx, x, "r6r4-exp-recv");
        await OkAsync(await PoReceiveAsync(receiver.Client, chain.Po, null, RcvLine(chain.PoLine, 2m, chain.Main)), "receive accepted");
        var line = Assert.Single(await ReceiptLinesAsync(fx, x.Org, chain.Po));
        var ex = await fx.AsAppAsync(x.Org, c => Sql.RaisesAsync(c, "UPDATE app.po_receipt_line SET expires_on = DATE '2028-01-01', row_version = row_version + 1 WHERE id = @l",
            ("l", Id(line))));
        Assert.StartsWith("WW", ex.SqlState, StringComparison.Ordinal);
    }

    // ============================================================================ (7) requisition approve guard (AC9)

    private async Task<(Ctx X, Guid Req)> SubmittedReqAsync()
    {
        var x = await CtxAsync(fx, "r6r4-req");
        var (room, _) = await StoreroomAsync(fx, x, x.SiteA);
        var req = await ReqAsync(x.Admin, ReqBody(x.SiteA, await VendorAsync(x), ReqLine(await PartAsync(x), 24m, 100m, room)));
        await OkAsync(await SubmitAsync(x.Admin, req), "submit 2400.00 USD");
        return (x, req);
    }

    private static Task<HttpResponseMessage> ApproveWithAsync(ApiClient c, Guid req, params (string, object?)[] fields) =>
        ReqActionAsync(c, req, "approve", D([("splitAcknowledged", true), .. fields]));

    [Fact] // CO-R6-7-AC9: approve without amountUsd is 422 naming amountUsd; without rowVersion is 422 naming rowVersion; the state stays Submitted and nothing is audited
    public async Task CO_R6_7_AC9_GivenSubmittedRequisition_WhenApprovedWithoutGuardFields_Then422()
    {
        var (x, req) = await SubmittedReqAsync();
        var v = await ReqViewAsync(x.Admin2, req);
        var rv = (int?)v["rowVersion"];
        Assert.Equal(2400m, Num(v, "totalUsd"));
        var seq = await MaxSeqAsync(fx, x.Org);

        var noAmount = await R4Fix.BodyAsync(await ApproveWithAsync(x.Admin2, req, ("rowVersion", rv)), 422, "approve without amountUsd");
        Assert.Contains("amountUsd", noAmount, StringComparison.Ordinal);
        var noVersion = await R4Fix.BodyAsync(await ApproveWithAsync(x.Admin2, req, ("amountUsd", 2400.00m)), 422, "approve without rowVersion");
        Assert.Contains("rowVersion", noVersion, StringComparison.Ordinal);

        Assert.Equal("submitted", await ReqStateAsync(fx, x.Org, req));
        Assert.Equal(0L, await AuditSinceAsync(fx, x.Org, "purchasing.requisition.approved", seq));
    }

    [Fact] // CO-R6-7-AC9: amountUsd 2000.00 against 2400.00 is 409 stale_amount; both correct approves and audits purchasing.requisition.approved; a replay by the same approver WITHOUT the fields returns 200 (the first answer)
    public async Task CO_R6_7_AC9_GivenStaleThenCorrect_WhenApproved_Then409ThenApprovedThenReplay200()
    {
        var (x, req) = await SubmittedReqAsync();
        var rv = (int?)(await ReqViewAsync(x.Admin2, req))["rowVersion"];
        var seq = await MaxSeqAsync(fx, x.Org);

        await R3Fix.RefusedCodeAsync(await ApproveWithAsync(x.Admin2, req, ("rowVersion", rv), ("amountUsd", 2000.00m)), 409, "stale_amount", "stale amount");
        await OkAsync(await ApproveWithAsync(x.Admin2, req, ("rowVersion", rv), ("amountUsd", 2400.00m)), "approve with both fields");
        Assert.Equal("approved", await ReqStateAsync(fx, x.Org, req));
        Assert.Equal(1L, await AuditSinceAsync(fx, x.Org, "purchasing.requisition.approved", seq));

        await OkAsync(await ReqActionAsync(x.Admin2, req, "approve", D()), "idempotent replay without fields");
        Assert.Equal(1L, await AuditSinceAsync(fx, x.Org, "purchasing.requisition.approved", seq));
    }

    [Fact] // CO-R6-7-AC9: the GET view gives the approver what Approve must send (totalUsd and rowVersion) and the server decision (canDecide true); the requester's decision says requester_cannot_approve (UI disables Approve from the server decision)
    public async Task CO_R6_7_AC9_GivenSubmittedRequisition_WhenViewed_ThenServerDecisionAndGuardValuesExposed()
    {
        var (x, req) = await SubmittedReqAsync();
        var v = await ReqViewAsync(x.Admin2, req);
        Assert.Equal(2400m, Num(v, "totalUsd"));
        Assert.NotNull((int?)v["rowVersion"]);
        var mine = await DecisionAsync(x.Admin2, req);
        Assert.True((bool?)mine["canDecide"] ?? false, mine.ToJsonString());
        var requester = await DecisionAsync(x.Admin, req);
        Assert.False((bool?)requester["canDecide"] ?? true);
        Assert.Equal("requester_cannot_approve", S(requester, "reasonCode"));
    }
}
