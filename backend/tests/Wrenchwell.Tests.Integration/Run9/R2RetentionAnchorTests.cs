using System.Text.Json.Nodes;
using Wrenchwell.Modules.Retention;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run9.R2Pack;

namespace Wrenchwell.Tests.Integration.Run9;

/// <summary>
/// Run 9 R2 (QA, red first): PEN-16 retention anchors evaluated (AC6 to AC9, AC11; AC10 isolation lives in Run9RetentionIsolationTests), plus
/// the stamp arithmetic table at the integration layer. Fixture types (R2Pack P1): test_pack_vehicle_service (linked_record_event, relation
/// pack_record.asset, event asset.disposed, 6 months) and test_pack_inspection_log (later_of pack_record.closed and pack_record.signed, 2 years).
/// Mutable-clock host (R9Clk K1); the retention pass is the existing eligibility run extended (R2Pack.PassAsync). Synthetic data. QA readings:
/// A1. Asset disposal is set-up SQL (superuser, triggers off: status disposed, disposal_date, retired_at) because the dispose route refuses a
///     disposal date after the REAL date (BusinessDate); the anchor resolver reads app.asset.disposal_date (SAF-R9-20). A "correction" of the
///     disposal date is the same set-up SQL.
/// A2. The record dates of AC6 (created 2025-02-01, closed 2025-02-03) and AC7 (closed 2026-05-10, signed 2026-06-20) fall before the pack
///     switch-on (2027-01-04); the record dates are shifted into 2027 (AC6: 2027-02-01 / 2027-02-03; AC7: closed 2027-05-10, signed
///     2027-06-20, pass 2027-06-21, retain_until 2029-06-20). The anchors and the arithmetic of the entry are unchanged.
/// A3. records.retentionstamp.anchored carries new_value.retain_until (yyyy-MM-dd) and old_value.retain_until (absent or null on the first
///     stamp); the pending-anchors row carries recordId, recordTypeCode and missingAnchor (the event name).
/// A4. The 2027-12-15 purge attempt is a superuser DELETE of the pack record with triggers on (the guard fires; ww_app has no DELETE grant):
///     refused with "delete refused: record is inside its retention period or not stamped". On 2028-01-02 the pass marks the stamp
///     eligible_kept; pack record types are purge false, so a purge policy for the type is refused (the record can be purged only by an
///     approved purge policy, which this type cannot have).
/// </summary>
public sealed class R2RetentionAnchorTests(TestDatabase fx)
{
    private const string VsTitle = "VS-0007";

    private sealed record Vs(R9Calc.Ctx X, Guid Truck, Guid Record);

    /// <summary>AC6 set-up: TRK-14 at South (not disposed) and VS-0007 on it, created 2027-02-01 and closed 2027-02-03.</summary>
    private async Task<Vs> VehicleRecordAsync(string key)
    {
        var x = await OrgAsync(fx, "r2a-" + key);
        var truck = await AssetAsync(fx, x, x.South, "Truck 14", "TRK-14");
        R9Clk.Now = R9Clk.Utc(2027, 2, 1);
        var id = R9Calc.Id(await CreateOkAsync(x.AdminA, RecordBody(VehicleService, x.South, VsTitle, new Dictionary<string, object?> { ["service"] = "Brake service" }, truck)));
        R9Clk.Now = R9Clk.Utc(2027, 2, 3);
        await StatusOkAsync(x.AdminA, id, "closed");
        return new Vs(x, truck, id);
    }

    private Task<int> DisposeSqlAsync(Guid asset, string date) =>
        fx.SuperExecWithoutTriggersAsync(
            "UPDATE app.asset SET status = 'disposed', disposal_date = @d::date, retired_at = coalesce(retired_at, (@d::date + time '12:00') AT TIME ZONE 'UTC') WHERE id = @a",
            ("d", date), ("a", asset));

    private Task<int> CorrectDisposalSqlAsync(Guid asset, string date) =>
        fx.SuperExecWithoutTriggersAsync("UPDATE app.asset SET disposal_date = @d::date WHERE id = @a", ("d", date), ("a", asset));

    private Task<List<string>> AnchoredValuesAsync(Guid org, Guid record) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT coalesce(old_value->>'retain_until', 'none'), coalesce(new_value->>'retain_until', 'none') FROM audit.audit_event
            WHERE action = @a AND entity_id = @r ORDER BY seq
            """, ("a", StampAnchored), ("r", record)));

    private static async Task<bool> PendingListedAsync(ApiClient c, Guid record, string missing)
    {
        var rows = await R9Calc.ListAsync(c, PendingAnchors);
        return rows.Any(r => R9Calc.G(r, "recordId") == record && (string?)r["missingAnchor"] == missing);
    }

    // ============================================================================ AC6

    [Fact] // PEN-16-AC6: no stamp and listed under pending anchors on 2027-06-01; TRK-14 disposed 2027-06-30, the pass of 2027-07-01 stamps 2027-12-30 (running) with one anchored row; a purge on 2027-12-15 is refused by the guard; on 2028-01-02 the stamp is eligible_kept and the type has no purge path
    public async Task PEN16_AC6_GivenVehicleNotDisposed_WhenPassesRun_ThenKeptUntilSixMonthsAfterDisposal()
    {
        var v = await VehicleRecordAsync("ac6");
        await PassAsync(v.X.AdminA, R9Clk.Utc(2027, 6, 1));
        Assert.Equal(0L, (await StampAsync(fx, v.X.Org, v.Record)).Count);
        Assert.True(await PendingListedAsync(v.X.AdminA, v.Record, "asset.disposed"), "VS-0007 is listed under pending anchors with the missing anchor asset.disposed");

        R9Clk.Now = R9Clk.Utc(2027, 6, 30);
        await DisposeSqlAsync(v.Truck, "2027-06-30");
        await PassAsync(v.X.AdminA, R9Clk.Utc(2027, 7, 1));
        var stamp = await StampAsync(fx, v.X.Org, v.Record);
        Assert.Equal(("2027-12-30", "running", 1L), stamp);
        Assert.Equal(["none|2027-12-30"], await AnchoredValuesAsync(v.X.Org, v.Record));
        Assert.False(await PendingListedAsync(v.X.AdminA, v.Record, "asset.disposed"), "no longer pending once stamped");

        R9Clk.Now = R9Clk.Utc(2027, 12, 15);
        await using (var super = await fx.OpenAsync(DbRole.Super))
        {
            await using var tx = await super.BeginTransactionAsync();
            var ex = await R9Calc.TryAsync(super, "DELETE FROM app.pack_record WHERE id = @r", ("r", v.Record));
            Assert.True(ex is not null && ex.MessageText.Contains("record is inside its retention period or not stamped", StringComparison.Ordinal),
                $"the guard refuses the purge: {ex?.SqlState} {ex?.MessageText}");
            await tx.RollbackAsync();
        }

        await PassAsync(v.X.AdminA, R9Clk.Utc(2028, 1, 2));
        Assert.Equal("eligible_kept", (await StampAsync(fx, v.X.Org, v.Record)).Status);
        Assert.Equal(1L, await fx.CountAsync(v.X.Org, "SELECT count(*) FROM app.pack_record WHERE id = @r", ("r", v.Record)));
        var type = await TypeIdAsync(fx, v.X.Org, VehicleService);
        await R9Calc.RefusedAsync(await v.X.AdminA.PostAsync(V1 + "/records/purge-policies", new { recordTypeId = type }), 422, null, "cannot be purged", "purge policy for a pack type (purge false)");
    }

    // ============================================================================ AC7

    // Run 9 R7 (disclosed amendment, register K741, authorized by the Orchestrator): the signing time is the database clock (DE4). The case is dated
    // from the database clock: the organization starts one minute ahead of it (SQL-created grants are dated by now()), the records are created and
    // closed on the host clock, the signature takes the real instant (asserted between two database reads), and the expected stamp is the later
    // site-local date of the stored close and signature plus 2 years (LaterPlusTwoYearsAsync). Was: closed 2027-05-10, signed 2027-06-20 on the
    // mutable clock, expected 2029-06-20.
    private async Task<(R9Calc.Ctx X, Person Clerk, Guid Signed, Guid Unsigned)> InspectionAsync(string key)
    {
        var at = (await R7.DbNowAsync(fx)).AddMinutes(1);
        var x = await OrgAsync(fx, "r2a-" + key, at: at);
        var clerk = await ClerkAsync(fx, x, "insp", [x.South]);
        R9Clk.Now = at.AddMinutes(1);
        var signed = R9Calc.Id(await CreateOkAsync(clerk.Client, RecordBody(InspectionLog, x.South, "IL-0001", new Dictionary<string, object?> { ["finding"] = "Guard loose" })));
        var unsigned = R9Calc.Id(await CreateOkAsync(clerk.Client, RecordBody(InspectionLog, x.South, "IL-0002", new Dictionary<string, object?> { ["finding"] = "Label faded" })));
        R9Clk.Now = at.AddMinutes(2);
        await StatusOkAsync(clerk.Client, signed, "closed");
        await StatusOkAsync(clerk.Client, unsigned, "closed");
        R9Clk.Now = at.AddMinutes(3);
        var before = await R7.DbNowAsync(fx);
        await R9Calc.OkAsync(await SignAsync(clerk.Client, signed, "approved", fx.Password, Code(clerk)), "sign IL-0001");
        var after = await R7.DbNowAsync(fx);
        var signedAt = await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<DateTime>(c, "SELECT signed_at AT TIME ZONE 'UTC' FROM app.record_signature WHERE pack_record_id = @r", ("r", signed)));
        Assert.InRange(new DateTimeOffset(DateTime.SpecifyKind(signedAt, DateTimeKind.Utc)), before.AddMilliseconds(-5), after.AddMilliseconds(5));
        return (x, clerk, signed, unsigned);
    }

    /// <summary>K741: the expected retain-until, the later America/Chicago date of the stored close and signature of <paramref name="record"/> plus 2 years.</summary>
    private Task<string> LaterPlusTwoYearsAsync(Guid org, Guid record) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, """
            SELECT to_char((greatest((r.closed_at AT TIME ZONE 'America/Chicago')::date, (s.signed_at AT TIME ZONE 'America/Chicago')::date) + interval '2 years')::date, 'YYYY-MM-DD')
            FROM app.pack_record r JOIN app.record_signature s ON s.pack_record_id = r.id WHERE r.id = @r
            """, ("r", record)));

    [Fact] // PEN-16-AC7: later_of closed (2027-05-10) and signed (2027-06-20), 2 years: the pass of 2027-06-21 stamps 2029-06-20 with exactly one anchored row (old empty, new 2029-06-20); the closed but never signed record has no stamp
    public async Task PEN16_AC7_GivenClosedAndSigned_WhenPassRuns_ThenLaterDatePlusTwoYears()
    {
        var (x, _, signed, unsigned) = await InspectionAsync("ac7");
        var until = await LaterPlusTwoYearsAsync(x.Org, signed); // K741 (authorized by the Orchestrator): was the fixed 2029-06-20
        await PassAsync(x.AdminA, R9Clk.Now.AddDays(1));
        Assert.Equal((until, "running", 1L), await StampAsync(fx, x.Org, signed));
        Assert.Equal([$"none|{until}"], await AnchoredValuesAsync(x.Org, signed));
        Assert.Equal(0L, (await StampAsync(fx, x.Org, unsigned)).Count);
        Assert.True(await PendingListedAsync(x.AdminA, unsigned, "pack_record.signed"), "the unsigned record waits for its signature");
    }

    [Fact] // PEN-16-AC7 (same transaction): with records.retentionstamp.anchored refused by the database the pass stores no stamp; once the audit works again the next pass stores it with one anchored row
    public async Task PEN16_AC7_GivenAuditWriterFails_WhenPassRuns_ThenNoStamp()
    {
        var (x, _, signed, _) = await InspectionAsync("ac7-atomic");
        var until = await LaterPlusTwoYearsAsync(x.Org, signed); // K741 (authorized by the Orchestrator): was the fixed 2029-06-20
        var day = R9Clk.Now;
        R9Clk.Now = day.AddDays(1);
        await R9Calc.WithAuditRefusedAsync(fx, x.Org, StampAnchored, () => x.AdminA.PostAsync(EligibilityRun, null));
        Assert.Equal(0L, (await StampAsync(fx, x.Org, signed)).Count);
        Assert.Equal(0L, await AuditAsync(fx, x.Org, StampAnchored, signed));

        await PassAsync(x.AdminA, day.AddDays(2));
        Assert.Equal(until, (await StampAsync(fx, x.Org, signed)).Until);
        Assert.Equal(1L, await AuditAsync(fx, x.Org, StampAnchored, signed));
    }

    // ============================================================================ AC8

    [Fact] // PEN-16-AC8: a policy naming qualification.ended is 422 anchor_source_unavailable with the entry text; linked_record_event without a relation is 422 anchor_relation_required; no proposal stored; a 9999-12-31 stamp written before this run is unchanged by the pass
    public async Task PEN16_AC8_GivenUnavailableSourceOrMissingRelation_WhenSaved_Then422AndNothingStored()
    {
        var v = await VehicleRecordAsync("ac8");
        var type = await TypeIdAsync(fx, v.X.Org, VehicleService);
        static int Pending(JsonObject[] rows, Guid t) => rows.Count(p => R9Calc.G(p, "recordTypeId") == t && (string?)p["status"] == "pending");
        R9Clk.Now = R9Clk.Utc(2027, 3, 1);
        var before = Pending(await R9Calc.ListAsync(v.X.AdminA, Proposals), type);

        // Developer fix (Run 13 R4, FL6, QA-listed): qualification.ended is available from R4 (FLT-47); the still-unavailable asset.use_discontinued (R5) keeps the check
        await R9Calc.RefusedAsync(await ProposeAsync(v.X.AdminA, ProposalBody(type, 6, "month", anchorKind: "linked_record_event", anchorEvent: "asset.use_discontinued", relation: "pack_record.asset")),
            422, "anchor_source_unavailable", "The anchor event asset.use_discontinued is not available yet.", "unavailable source");
        await R9Calc.RefusedAsync(await ProposeAsync(v.X.AdminA, ProposalBody(type, 6, "month", anchorKind: "linked_record_event", anchorEvent: "asset.disposed")),
            422, "anchor_relation_required", null, "linked event without a relation");
        await R9Calc.RefusedAsync(await ProposeAsync(v.X.AdminA, ProposalBody(type, 6, "month", anchorKind: "later_of", anchorEvent: "pack_record.closed")),
            422, null, null, "later_of without a second event");
        Assert.Equal(before, Pending(await R9Calc.ListAsync(v.X.AdminA, Proposals), type));

        // a never-eligible stamp written before this run (Run 3 behaviour) stays as it is
        var policy = await fx.AsAppAsync(v.X.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM rules.retention_policy WHERE record_type_id = @t AND scope = 'pack_default'", ("t", type)));
        await fx.SuperExecWithoutTriggersAsync("""
            INSERT INTO rules.retention_stamp (org_id, id, record_type_id, record_id, trigger_occurred_at, policy_id, policy_version, retain_until, status, created_by, updated_by)
            VALUES (@o, uuidv7(), @t, @r, now(), @p, 1, DATE '9999-12-31', 'running', @u, @u)
            """, ("o", v.X.Org), ("t", type), ("r", v.Record), ("p", policy), ("u", v.X.AdminAId));
        await DisposeSqlAsync(v.Truck, "2027-02-10");
        await PassAsync(v.X.AdminA, R9Clk.Utc(2027, 3, 2));
        Assert.Equal(("9999-12-31", "running", 1L), await StampAsync(fx, v.X.Org, v.Record));
    }

    // ============================================================================ AC9

    [Fact] // PEN-16-AC9: from 2027-12-30, a disposal corrected to 2027-06-01 leaves the stamp at 2027-12-30 with no error and no new anchored row; corrected to 2027-08-31 it rises to 2028-02-29 (month-end clamp) with an anchored row old 2027-12-30, new 2028-02-29
    public async Task PEN16_AC9_GivenAnchorMoved_WhenPassRuns_ThenStampRisesNeverFalls()
    {
        var v = await VehicleRecordAsync("ac9");
        await DisposeSqlAsync(v.Truck, "2027-06-30");
        await PassAsync(v.X.AdminA, R9Clk.Utc(2027, 7, 1));
        Assert.Equal("2027-12-30", (await StampAsync(fx, v.X.Org, v.Record)).Until);

        await CorrectDisposalSqlAsync(v.Truck, "2027-06-01");
        await PassAsync(v.X.AdminA, R9Clk.Utc(2027, 9, 1));
        Assert.Equal("2027-12-30", (await StampAsync(fx, v.X.Org, v.Record)).Until);
        Assert.Equal(["none|2027-12-30"], await AnchoredValuesAsync(v.X.Org, v.Record));

        await CorrectDisposalSqlAsync(v.Truck, "2027-08-31");
        await PassAsync(v.X.AdminA, R9Clk.Utc(2027, 9, 2));
        Assert.Equal(("2028-02-29", "running", 1L), await StampAsync(fx, v.X.Org, v.Record));
        Assert.Equal(["none|2027-12-30", "2027-12-30|2028-02-29"], await AnchoredValuesAsync(v.X.Org, v.Record));
    }

    [Theory] // PEN-16 / spec 9 stamp arithmetic (green now, guards the clamp the anchors rely on): anchor date + period by RetentionStamper.RetainUntil, month ends clamped
    [InlineData("2027-08-31", 6, "month", "2028-02-29")]
    [InlineData("2027-06-30", 6, "month", "2027-12-30")]
    [InlineData("2027-06-20", 2, "year", "2029-06-20")]
    [InlineData("2028-02-29", 1, "year", "2029-02-28")]
    [InlineData("2027-01-05", 1, "year", "2028-01-05")]
    [InlineData("2027-03-10", 6, "month", "2027-09-10")]
    [InlineData("2027-12-31", 1, "day", "2028-01-01")]
    public void PEN16_GivenAnchorDateAndPeriod_WhenComputed_ThenRetainUntil(string anchor, int value, string unit, string expected) =>
        Assert.Equal(DateOnly.Parse(expected, System.Globalization.CultureInfo.InvariantCulture),
            RetentionStamper.RetainUntil(DateOnly.Parse(anchor, System.Globalization.CultureInfo.InvariantCulture), value, unit));

    // ============================================================================ AC11

    [Fact] // PEN-16-AC11: two passes at the same moment resolve VS-0007 once (one stamp, one anchored row); with a legal hold placed 2027-12-01 the pass of 2028-01-02 marks it held, the record stays and the type has no purge path
    public async Task PEN16_AC11_GivenConcurrentPassesAndHold_WhenRun_ThenOneStampAndHeldRecordKept()
    {
        var v = await VehicleRecordAsync("ac11");
        await DisposeSqlAsync(v.Truck, "2027-06-30");
        await PassAsync(v.X.AdminA, R9Clk.Utc(2027, 7, 1), times: 2);
        Assert.Equal(("2027-12-30", "running", 1L), await StampAsync(fx, v.X.Org, v.Record));
        Assert.Equal(1L, await AuditAsync(fx, v.X.Org, StampAnchored, v.Record));

        R9Clk.Now = R9Clk.Utc(2027, 12, 1);
        await R9Calc.OkAsync(await v.X.AdminA.PostAsync(Holds, new { scopeKind = "record", scopeRecordId = v.Record, reason = "QA litigation hold on a vehicle record" }), "place the hold");
        await PassAsync(v.X.AdminA, R9Clk.Utc(2028, 1, 2), times: 2);
        Assert.Equal("held", (await StampAsync(fx, v.X.Org, v.Record)).Status);
        Assert.Equal(1L, await fx.CountAsync(v.X.Org, "SELECT count(*) FROM app.pack_record WHERE id = @r", ("r", v.Record)));
        Assert.Equal(1L, await AuditAsync(fx, v.X.Org, StampAnchored, v.Record));
        var held = await R9Calc.OkAsync(await v.X.AdminA.GetAsync($"{V1}/records/stamps?recordType={VehicleService}&status=held"), "held stamps");
        Assert.Contains(R9Calc.Items(held), s => R9Calc.G(s, "recordId") == v.Record);
    }
}
