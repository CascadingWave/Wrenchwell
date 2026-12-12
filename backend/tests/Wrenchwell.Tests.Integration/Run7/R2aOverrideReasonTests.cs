using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run5;
using static Wrenchwell.Tests.Integration.Run5.Inv;

namespace Wrenchwell.Tests.Integration.Run7;

/// <summary>
/// Run 7 R2a (QA qa4, red first): CO-R7-12 CSE-R6-29, the negative-stock override CSV and the on-screen override report read the stored
/// app.stock_transaction.override_reason FIRST, then the inventory.stock.override audit reason, then reason_text (the movement reason).
/// Row 1 is planted the way the Run 6 5400-row fixture plants overrides (R3Fix.PlantOverridesAsync: superuser, triggers off, copied from a real
/// ledger row) with its own override_reason, a different reason_text and NO audit event; row 2 is posted through the API (override reason and
/// audit reason both "Supervisor approved"). AC5 (count, cap, single event, order) is the Run 6 CO_R6_6_AC3 test (net); the order is pinned here
/// on two rows. Each test owns its organization key. Synthetic data only.
/// </summary>
public sealed class R2aOverrideReasonTests(TestDatabase fx)
{
    private const string OverrideCsv = Inv.Api + "/inventory/reports/negative-overrides.csv";
    private const string StoredReason = "Count shows stock; bin label wrong";
    private const string MovementNote = "QA movement note R7 (not the override reason)";
    private const string ApiReason = "Supervisor approved";

    private static readonly SemaphoreSlim NegGate = new(1, 1);
    private static readonly HashSet<string> NegOn = [];

    private async Task<Ctx> NegOnAsync(string key)
    {
        var x = await CtxAsync(fx, key);
        await NegGate.WaitAsync();
        try
        {
            if (NegOn.Add(key)) await SetNegativeStockAsync(x, true);
        }
        finally
        {
            NegGate.Release();
        }

        return x;
    }

    /// <summary>A 201 negative override scrap through the API (receive 2, scrap 3) with <paramref name="overrideReason"/>; returns (part, transaction id).</summary>
    private async Task<(Guid Part, Guid Tx)> PostedOverrideAsync(Ctx x, string overrideReason)
    {
        var who = await x.RoleUserAsync(fx, "r7r2a-overrider", "inventory.view", "inventory.adjust", "inventory.override");
        var (_, bin) = await StoreroomAsync(fx, x, x.SiteA);
        var part = await PartAsync(x);
        await ReceiveOkAsync(x.Admin, part, bin, 2m, x.Each);
        var body = await StatusAsync(await ScrapAsync(who.Client, AdjustBody(part, bin, 3m, x.Each, await ReasonAsync(fx, x.Org), overrideReason: overrideReason, withOverride: true)),
            HttpStatusCode.Created, "override scrap");
        var tx = await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<Guid>(c,
            "SELECT id FROM app.stock_transaction WHERE part_id = @p AND negative_override ORDER BY recorded_at DESC LIMIT 1", ("p", part)));
        _ = body;
        return (part, tx);
    }

    /// <summary>Plants one override row copied from <paramref name="source"/> with its own override_reason and reason_text and no audit event (superuser, triggers off; setup only, the Run 6 fixture way).</summary>
    private async Task<Guid> PlantAsync(Guid org, Guid source, string overrideReason, string reasonText)
    {
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        var cols = (await Sql.RowsAsync(owner, """
            SELECT column_name FROM information_schema.columns WHERE table_schema = 'app' AND table_name = 'stock_transaction' AND is_generated <> 'ALWAYS' ORDER BY ordinal_position
            """)).Select(x => x.Trim('"')).ToArray();
        var list = string.Join(", ", cols);
        var id = Guid.CreateVersion7();
        var rows = await fx.SuperExecWithoutTriggersAsync($"""
            INSERT INTO app.stock_transaction ({list})
            SELECT {list} FROM (
              SELECT (jsonb_populate_record(NULL::app.stock_transaction, to_jsonb(s) || jsonb_build_object(
                'id', @id::uuid, 'idempotency_key', 'qa-r7-ovr-' || @id::text, 'negative_override', true, 'kind', 'adjust', 'quantity_base', -1,
                'override_reason', @or::text, 'reason_text', @rt::text, 'recorded_at', s.recorded_at + interval '1 second'))).*
              FROM app.stock_transaction s WHERE s.org_id = @o AND s.id = @src) r
            """, ("o", org), ("src", source), ("id", id), ("or", overrideReason), ("rt", reasonText));
        Assert.Equal(1, rows);
        Assert.Equal(0L, await fx.CountAsync(org, "SELECT count(*) FROM audit.audit_event WHERE entity_id = @t", ("t", id))); // no audit event for row 1
        return id;
    }

    private static async Task<string?> ScreenReasonAsync(ApiClient c, Guid tx)
    {
        var rows = await ListAsync(c, OverrideReport);
        var row = rows.SingleOrDefault(r => (string?)r["transactionId"] == tx.ToString());
        Assert.True(row is not null, $"override report lists transaction {tx}");
        return (string?)row!["reason"];
    }

    [Fact] // CO-R7-12-AC4: row 1 (override_reason stored, different reason_text, no audit event) shows the override reason in the CSV and the screen report; row 2 (API, audit and override reason equal) as before; CSV order (recorded_at, id) desc (red on main: the movement note is shown for row 1)
    public async Task CO_R7_12_AC4_GivenStoredOverrideReasonWithoutAudit_WhenExportedAndReported_ThenStoredReasonShown()
    {
        var x = await NegOnAsync("r7r2a-ovr-ac4");
        var (_, tx2) = await PostedOverrideAsync(x, ApiReason);
        var tx1 = await PlantAsync(x.Org, tx2, StoredReason, MovementNote);

        var sheet = await Run6.R3Fix.StreamedCsvAsync(x.Admin, OverrideCsv);
        Assert.True(sheet.Text.Contains(StoredReason, StringComparison.Ordinal), "CSV Reason of row 1 is the stored override reason: " + sheet.Text);
        Assert.False(sheet.Text.Contains(MovementNote, StringComparison.Ordinal), "CSV never shows the movement note as the override reason: " + sheet.Text);
        Assert.Contains(ApiReason, sheet.Text, StringComparison.Ordinal);
        var lines = sheet.Lines;
        var i1 = Array.FindIndex(lines, l => l.Contains(StoredReason, StringComparison.Ordinal));
        var i2 = Array.FindIndex(lines, l => l.Contains(ApiReason, StringComparison.Ordinal));
        Assert.True(i1 > 0 && i2 > 0 && i1 < i2, $"order (recorded_at, id) desc: row 1 (planted 1 s later) before row 2 (lines {i1}, {i2})"); // CO-R7-12-AC5 order pin

        Assert.Equal(StoredReason, await ScreenReasonAsync(x.Admin, tx1));
        Assert.Equal(ApiReason, await ScreenReasonAsync(x.Admin, tx2));
    }

    [Fact] // CO-R7-12-AC6: an override reason with a trigger, a comma and a quote is neutralised then RFC 4180 quoted in the CSV; the screen report returns the raw text
    public async Task CO_R7_12_AC6_GivenTriggerCommaQuoteReason_WhenExported_ThenNeutralisedQuotedCellAndRawScreenText()
    {
        const string reason = "=1+1, \"quoted\"";
        var x = await NegOnAsync("r7r2a-ovr-ac6");
        var (_, tx) = await PostedOverrideAsync(x, reason);

        var sheet = await Run6.R3Fix.StreamedCsvAsync(x.Admin, OverrideCsv);
        Assert.Contains("\"'=1+1, \"\"quoted\"\"\"", sheet.Text, StringComparison.Ordinal);
        Assert.Equal(reason, await ScreenReasonAsync(x.Admin, tx));
        var stored = await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<string>(c, "SELECT override_reason FROM app.stock_transaction WHERE id = @t", ("t", tx)));
        Assert.Equal(reason, stored);
    }
}
