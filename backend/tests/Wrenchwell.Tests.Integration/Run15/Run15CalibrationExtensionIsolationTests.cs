using Npgsql;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run15.R15f;
using E = Wrenchwell.Tests.Integration.Run15.R15e;

namespace Wrenchwell.Tests.Integration.Run15;

/// <summary>
/// Run 15 R6 isolation (QA, red first until the Database Engineer's M-numbers for the calibration_record / calibration_point / asset_status_event
/// additions exist; spec R6 3.3, 3.4, 8, 9; F1601). R6 adds no table; the new reference columns carry composite foreign keys (org_id, id) so a
/// forged id of another organization fails at the database even under the owner's context: standard_asset_id (asset), pm_cycle_id (pm_cycle),
/// source_work_order_id (work_order), found_run_id / left_run_id (calc_run). Rows are made through the API by the owner; the database checks run
/// as the application role (ww_app, the owner's org context). Every refusal is paired with a control NC1_ (own rows and new columns visible) or NC2_
/// (an own-organization write of a new column not refused). Synthetic data.
/// </summary>
public sealed class Run15CalibrationExtensionIsolationTests(TestDatabase fx)
{
    private async Task<(E.W W, Guid Record, Guid Bravo, E.W B)> DraftAsync(string key)
    {
        var (w, ref01) = await CalWorldAsync(fx, key);
        var th12 = await InstrumentAsync(fx, w, "TH-12");
        var rec = await RecordOkAsync(w.Priya, PassBody(th12.Id, w.PriyaId, ref01.Id));
        var b = await E.BravoAsync(fx, key);
        var bravoAsset = await InstrumentAsync(fx, b, "REF-09", name: "Bravo reference");
        return (w, rec, bravoAsset.Id, b);
    }

    /// <summary>Run 15 R6 (Developer F1688): the number of foreign keys on app.calibration_record over exactly (org_id, column) to the target table.</summary>
    private Task<long> CompositeFkAsync(Guid org, string column, string target) => fx.CountAsync(org, """
        SELECT count(*) FROM pg_constraint c
        WHERE c.conrelid = 'app.calibration_record'::regclass AND c.contype = 'f' AND c.confrelid = @t::regclass
          AND (SELECT array_agg(a.attname::text ORDER BY a.attname::text) FROM pg_attribute a WHERE a.attrelid = c.conrelid AND a.attnum = ANY (c.conkey)) = ARRAY['org_id', @c]::text[]
        """, ("t", target), ("c", column));

    private Task<PostgresException?> TryAsync(Guid org, string sql, params (string, object?)[] args) => fx.AsAppAsync(org, c => R9Calc.TryAsync(c, sql, args));

    [Fact] // spec 3.3 / 8: Alpha's draft given a Bravo instrument as standard_asset_id fails the composite foreign key (23503) under Alpha's own context
    public async Task ISO_GivenAlphaDraft_WhenStandardIsBravoAsset_ThenForeignKeyRefuses()
    {
        var (w, rec, bravo, _) = await DraftAsync("r6-iso-std");
        var ex = await TryAsync(w.Org, "UPDATE app.calibration_record SET standard_asset_id = @b, row_version = row_version + 1 WHERE id = @r", ("b", bravo), ("r", rec)); // Run 15 R6 (Developer F1688): row_version bumped so the CHECK/foreign key under test is reached
        Assert.True(ex?.SqlState == PostgresErrorCodes.ForeignKeyViolation, $"a Bravo asset cannot be Alpha's standard (23503): {ex?.SqlState} {ex?.MessageText}");
    }

    [Fact] // spec 3.3 / 8: Alpha's draft given a Bravo asset as source_work_order_id or an unknown pm_cycle_id fails the composite foreign key (23503)
    public async Task ISO_GivenAlphaDraft_WhenOrderOrCycleForged_ThenForeignKeyRefuses()
    {
        var (w, rec, bravo, _) = await DraftAsync("r6-iso-wo");
        // Run 15 R6 (Developer F1688; QA fork, disclosed): existing core wins - source_work_order_id is immutable (M275, WW003) and a draft cannot
        // carry pm_cycle_id (ck_calibration_record_pm_cycle, 23514), so an UPDATE never reaches the foreign key; the forged write is still refused,
        // and the composite (org_id, ...) foreign keys are proven present in the catalog
        var order = await TryAsync(w.Org, "UPDATE app.calibration_record SET source_work_order_id = @b, row_version = row_version + 1 WHERE id = @r", ("b", bravo), ("r", rec));
        Assert.True(order?.SqlState is "WW003" or PostgresErrorCodes.ForeignKeyViolation, $"a forged source_work_order_id is refused (WW003 immutable or 23503): {order?.SqlState} {order?.MessageText}");
        Assert.Equal(1L, await CompositeFkAsync(w.Org, "source_work_order_id", "app.work_order"));
        var cycle = await TryAsync(w.Org, "UPDATE app.calibration_record SET pm_cycle_id = @b, row_version = row_version + 1 WHERE id = @r", ("b", Guid.CreateVersion7()), ("r", rec));
        Assert.True(cycle?.SqlState is PostgresErrorCodes.CheckViolation or PostgresErrorCodes.ForeignKeyViolation, $"a forged pm_cycle_id is refused (23514 or 23503): {cycle?.SqlState} {cycle?.MessageText}");
        Assert.Equal(1L, await CompositeFkAsync(w.Org, "pm_cycle_id", "app.pm_cycle"));
    }

    [Fact] // spec 3.4 / FDA-27-AC4: Alpha's point given a run id that is not Alpha's (a fresh id, or one of Bravo's runs when present) fails the composite foreign key (23503)
    public async Task ISO_GivenAlphaPoint_WhenRunIdForged_ThenForeignKeyRefuses()
    {
        var (w, rec, _, b) = await DraftAsync("r6-iso-run");
        var bravoRun = await fx.AsAppAsync(b.Org, c => Sql.RowsAsync(c, "SELECT id::text FROM app.calc_run LIMIT 1"));
        var forged = bravoRun.Count == 1 ? Guid.Parse(bravoRun[0]) : Guid.CreateVersion7();
        var ex = await TryAsync(w.Org, "UPDATE app.calibration_point SET found_run_id = @x, row_version = row_version + 1 WHERE record_id = @r", ("x", forged), ("r", rec)); // Run 15 R6 (Developer F1688): row_version bumped so the CHECK/foreign key under test is reached
        Assert.True(ex?.SqlState == PostgresErrorCodes.ForeignKeyViolation, $"found_run_id is a composite foreign key (23503): {ex?.SqlState} {ex?.MessageText}");
    }

    [Fact] // spec 8: Bravo's application role sees none of Alpha's calibration records or points
    public async Task ISO_GivenAlphaRecord_WhenReadUnderBravo_ThenHidden()
    {
        var (w, rec, _, b) = await DraftAsync("r6-iso-read");
        Assert.Equal(0L, await fx.CountAsync(b.Org, "SELECT count(*) FROM app.calibration_record WHERE id = @r", ("r", rec)));
        Assert.Equal(0L, await fx.CountAsync(b.Org, "SELECT count(*) FROM app.calibration_point WHERE record_id = @r", ("r", rec)));
        _ = w;
    }

    [Fact] // NC1_ (control): Alpha's own context reads its record with the R6 columns (record_kind, profile_code) and its point with found_run_id
    public async Task NC1_GivenAlphaRecord_WhenReadUnderAlpha_ThenNewColumnsVisible()
    {
        var (w, rec, _, _) = await DraftAsync("r6-iso-nc1");
        var row = await RecordRowAsync(fx, w.Org, rec);
        Assert.Equal("calibration", R9Calc.S(row, "record_kind"));
        Assert.Equal(E.C(w, ProfileCode), R9Calc.S(row, "profile_code"));
        Assert.True(R9Calc.G((await PointRowsAsync(fx, w.Org, rec)).Single(), "found_run_id") is not null, "the point's found_run_id is visible to its owner");
    }

    [Fact] // NC2_ (control): Alpha's own write of a new column on its draft (procedure_text) is not refused by policy, key or seal
    public async Task NC2_GivenAlphaDraft_WhenOwnColumnWritten_ThenNotRefused()
    {
        var (w, rec, _, _) = await DraftAsync("r6-iso-nc2");
        var ex = await fx.AsAppAsync(w.Org, c => R9Calc.TryAsync(c, "UPDATE app.calibration_record SET procedure_text = 'CAL-01 rev 4', row_version = row_version + 1 WHERE id = @r", ("r", rec))); // Run 15 R6 (Developer F1688): row_version bumped so the CHECK/foreign key under test is reached
        Assert.True(ex is null, $"own draft write passes: {ex?.SqlState} {ex?.MessageText}");
    }

    [Fact] // spec 3.4 / M-number for asset_status_event (R7 at_vendor): an own-organization event row inserted with reason_key 'Out Of Calibration!' fails its CHECK (23514); NC2_-style control: the same row with source calibration and reason_key out_of_calibration (no work order) is not refused
    public async Task ISO_GivenStatusEventCopy_WhenReasonKeyMalformedOrWellFormed_ThenCheckRefusesOnlyMalformed()
    {
        var w = await E.WorldAsync(fx, "r6-iso-rk");
        var th = await InstrumentAsync(fx, w, "TH-31");
        await R9Calc.OkAsync(await StatusRouteAsync(w.Dana, th.Id, "out_of_service", "Dropped on the floor"), "an out-of-service event");
        var sql = await R9Calc.InsertCopySqlAsync(fx, "asset_status_event");
        var bad = await R9Calc.RowCopyAsync(fx, w.Org, "asset_status_event", o => { o["source"] = "calibration"; o["work_order_id"] = null; o["reason_key"] = "Out Of Calibration!"; },
            "asset_id = @a", ("a", th.Id));
        var refused = await fx.AsAppAsync(w.Org, c => R9Calc.TryAsync(c, sql, ("j", bad)));
        Assert.True(refused?.SqlState == PostgresErrorCodes.CheckViolation, $"a malformed reason key fails its CHECK (23514): {refused?.SqlState} {refused?.MessageText}");
        var good = await R9Calc.RowCopyAsync(fx, w.Org, "asset_status_event", o => { o["source"] = "calibration"; o["work_order_id"] = null; o["reason_key"] = "out_of_calibration"; },
            "asset_id = @a", ("a", th.Id));
        var ok = await fx.AsAppAsync(w.Org, c => R9Calc.TryAsync(c, sql, ("j", good)));
        Assert.True(ok is null, $"source calibration with reason key out_of_calibration and no work order passes: {ok?.SqlState} {ok?.MessageText}");
    }
}
