using System.Net;
using System.Text.Json.Nodes;
using Npgsql;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run4;
using Wrenchwell.Tests.Integration.Run5;
using static Wrenchwell.Tests.Integration.Run9.R2Pack;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run9;

/// <summary>
/// Run 9 round R2 (QA, red first): the product scenarios of the amendments AM-11-AC2, AM-12-AC2, AM-15-AC1, AM-16-AC1, AM-17-AC1, AM-17-AC2,
/// AM-21-AC1 and AM-21-AC2 (the doc scans of every AM are structural: Run9RoundR2Tests). Mutable-clock host (R9Clk K1) with the fixture pack
/// test_pack (R2Pack P1). Synthetic data. QA readings (stated):
/// A1. AM-12-AC2: a pack type's row on GET /records/record-types carries packCode "test_pack", its floor (floorValue 1, floorUnit "year") and the
///     citation of the pack_default policy (floorCitation or sourceCitation "Test source 4.2(b)"); an organization without the pack does not see the
///     row; its "direct request for the type" is GET /records/record-types/{code}/signature-levels and POST /pack-records with the type, both
///     404 with the body of an unknown code (K517).
/// A2. AM-15-AC1: the asset retention policy "3 years on retired" is an organization override proposed by A and approved by B (effective
///     2020-01-01); APP-9 is a child of TRK-14 (an ordinary parent relation, the coupling link is PEN-41); TRK-14 is then RETIRED (not disposed)
///     on 2028-01-10 because the dispose route refuses a disposal date later than the real date; the assertion is unchanged: APP-9's stamp
///     does not move.
/// A3. AM-16-AC1: the zone change is the existing PUT /scheduling/sites/{siteId}/time-zone with effectiveDate 2027-03-01 (a future site date;
///     the Run 4 fork K30 accepted only the site's today: if it still does, this verify test is a discovered defect for Gate 4, not an R2 build
///     item). The history row carries previous zone, new zone, reason and open_clock_count 1.
/// A4. AM-17: the typed issue is POST /inventory/stock/issue (R2Pack.StockIssue) with packTypeCode and assetId (Run9RoundR2Tests S3).
/// </summary>
public sealed class R2AmendmentTests(TestDatabase fx)
{
    private static string Bare(string body)
    {
        var o = JsonNode.Parse(body) as JsonObject ?? [];
        o.Remove("traceId");
        return o.ToJsonString();
    }

    /// <summary>A corrective action at South moved open, in_review, closed by <paramref name="c"/> at <paramref name="closedAt"/>.</summary>
    private static async Task<Guid> ClosedCaAsync(ApiClient c, R9Calc.Ctx x, string title, DateTimeOffset createdAt, DateTimeOffset closedAt)
    {
        Now = createdAt;
        var id = R9Calc.Id(await CorrectiveActionAsync(c, x, title));
        await StatusOkAsync(c, id, "in_review");
        Now = closedAt;
        await StatusOkAsync(c, id, "closed");
        return id;
    }

    // ============================================================================ AM-11-AC2

    [Fact] // AM-11-AC2: floor 1 year (pack) and "6 months after disposal": 6 months without acknowledgment refused, with it stored (who, why, when); an already stamped record keeps its date after the approval; the vehicle record is stamped 2027-12-30 after the 2027-06-30 disposal and not purgeable before; the covered records' audit rows remain and rules.audit_covered_until covers them
    public async Task AM11_AC2_GivenFloorAndDisposalAnchor_WhenShorterSetAndAssetDisposed_ThenAmendedTextHolds()
    {
        var x = await OrgAsync(fx, "am11-ac2");
        var early = await ClosedCaAsync(x.AdminA, x, "CA-0100", R9Clk.Utc(2027, 1, 5, 14), R9Clk.Utc(2027, 1, 5, 16));
        Assert.Equal("2028-01-05", (await StampAsync(fx, x.Org, early)).Until);

        Now = R9Clk.Utc(2027, 2, 1);
        var type = await TypeIdAsync(fx, x.Org, CorrectiveAction);
        await R9Calc.RefusedAsync(await ProposeAsync(x.AdminA, ProposalBody(type, 6, "month")), 422, "retention_below_floor",
            "This is shorter than the 1 year the source requires. Record why before saving a shorter period.", "6 months without acknowledgment");
        var proposal = R9Calc.Id(await R9Calc.OkAsync(await ProposeAsync(x.AdminA, ProposalBody(type, 6, "month", "Records are also kept in the customer's archive system")), "6 months with acknowledgment"));
        // Run 12 Gate 4 (disclosed amendment, F1115): acknowledged_at ("when") is stamped on the database clock (CR2-3, 02632bb2), not the test
        // IClock (2027-02-01): asserted to be the database now (within 120 s); its Chicago date is reported when it is not. Who and why unchanged.
        var ack = await fx.AsAppAsync(x.Org, c => Sql.RowsAsync(c, """
            SELECT acknowledged_by::text, reason,
                   CASE WHEN abs(extract(epoch FROM acknowledged_at - clock_timestamp())) < 120 THEN 'db_clock'
                        ELSE to_char(acknowledged_at AT TIME ZONE 'America/Chicago', 'YYYY-MM-DD') END
            FROM rules.retention_acknowledgment WHERE record_type_id = @t
            """, ("t", type)));
        Assert.Equal([$"{x.AdminAId}|Records are also kept in the customer's archive system|db_clock"], ack);
        Now = R9Clk.Utc(2027, 3, 1);
        await R9Calc.OkAsync(await ApproveProposalAsync(x.AdminB, proposal), "B approves the acknowledged override");
        Assert.Equal("2028-01-05", (await StampAsync(fx, x.Org, early)).Until); // stamped before: unchanged

        Now = R9Clk.Utc(2027, 1, 10);
        var trk = await AssetAsync(fx, x, x.South, "Truck 14", "TRK-14");
        var vs = R9Calc.Id(await CreateOkAsync(x.AdminA, RecordBody(VehicleService, x.South, "VS-0100", new() { ["service"] = "Brake service" }, asset: trk)));
        await StatusOkAsync(x.AdminA, vs, "closed");
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.asset SET status = 'disposed', disposal_date = DATE '2027-06-30', retired_at = TIMESTAMPTZ '2027-06-30 17:00:00+00' WHERE id = @a", ("a", trk));
        await PassAsync(x.AdminA, R9Clk.Utc(2027, 7, 1));
        var stamp = await StampAsync(fx, x.Org, vs);
        Assert.Equal("2027-12-30", stamp.Until);
        Assert.Equal("running", stamp.Status);
        var guard = await fx.AsAppAsync(x.Org, c => R9Calc.TryAsync(c, "DELETE FROM app.pack_record WHERE id = @r", ("r", vs)));
        Assert.True(guard is not null, "a delete of the vehicle record before 2027-12-30 is refused");
        Assert.True(await CountAsync(fx, x.Org, "SELECT count(*) FROM audit.audit_event WHERE entity_id = @r", ("r", vs)) >= 2, "the covered record's audit rows remain");
        var covered = await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<DateTime?>(c, "SELECT rules.audit_covered_until(@o, @r)::timestamp", ("o", x.Org), ("r", vs)));
        Assert.True(covered is { } d && DateOnly.FromDateTime(d) >= new DateOnly(2027, 12, 30), $"audit rows of the vehicle record are covered until 2027-12-30 or later ({covered})");
    }

    // ============================================================================ AM-12-AC2

    [Fact] // AM-12-AC2: content version 1 of test_pack registers the type and its pack_default floor (1 year, "Test source 4.2(b)"); Alpha (pack on) lists the type with floor and citation, Bravo (pack off) does not and gets the unknown-code 404 on a direct request; the registration is a platform job record records.recordtype.registered
    public async Task AM12_AC2_GivenContentVersion_WhenApplied_ThenTypeAndFloorRegisteredAndOnlyPackOrgSeesThem()
    {
        var alpha = await OrgAsync(fx, "am12-alpha");
        var bravo = await OrgAsync(fx, "am12-bravo", packOn: false);

        var row = (await R9Calc.ListAsync(alpha.AdminA, RecordTypes)).SingleOrDefault(t => (string?)t["code"] == CorrectiveAction);
        Assert.True(row is not null, "Alpha lists the pack type on GET /records/record-types");
        Assert.Equal(PackCode, (string?)row!["packCode"]);
        Assert.Equal(1, (int?)row["floorValue"]);
        Assert.Equal("year", (string?)row["floorUnit"]);
        Assert.Contains("Test source 4.2(b)", row.ToJsonString(), StringComparison.Ordinal);
        Assert.True((bool?)row["regulated"] == true, row.ToJsonString());

        Assert.DoesNotContain(await R9Calc.ListAsync(bravo.AdminA, RecordTypes), t => ((string?)t["code"] ?? string.Empty).StartsWith("test_pack", StringComparison.Ordinal));
        Assert.Contains(await R9Calc.ListAsync(bravo.AdminA, RecordTypes), t => (string?)t["code"] == "work_order"); // control: Bravo's list is real
        Assert.DoesNotContain(await R9Calc.ListAsync(bravo.AdminA, PackTypes), t => (string?)t["code"] == CorrectiveAction);
        var unknownLevels = Bare(await R9Calc.RefusedAsync(await bravo.AdminA.GetAsync(LevelsPath("test_pack_no_such_type")), 404, null, null, "unknown type levels"));
        Assert.Equal(unknownLevels, Bare(await R9Calc.RefusedAsync(await bravo.AdminA.GetAsync(LevelsPath(CorrectiveAction)), 404, null, null, "Bravo reads the pack type")));
        Assert.Equal(await UnknownTypeCreateBodyAsync(bravo.AdminA, bravo.South),
            await Inv.NotFoundBodyAsync(await CreateAsync(bravo.AdminA, RecordBody(CorrectiveAction, bravo.South, "CA-B", CaFields())), "Bravo creates with the pack type"));

        await using var owner = await fx.OpenAsync(DbRole.Owner);
        Assert.Equal(1L, await Sql.ScalarAsync<long>(owner,
            "SELECT count(*) FROM platform.platform_job_record WHERE job_kind = 'records.recordtype.registered' AND related_ref = 'record_type:' || @c", ("c", CorrectiveAction)));
        Assert.Equal(1L, await Sql.ScalarAsync<long>(owner, """
            SELECT count(*) FROM rules.retention_policy p JOIN rules.record_type t ON t.id = p.record_type_id
            WHERE t.code = @c AND p.org_id IS NULL AND p.scope = 'pack_default' AND p.period_value = 1 AND p.period_unit = 'year'
              AND p.source_floor_value = 1 AND p.source_floor_unit = 'year' AND p.source_citation = 'Test source 4.2(b)'
            """, ("c", CorrectiveAction)));
        Assert.Equal(PackCode, await Sql.ScalarAsync<string>(owner, "SELECT pack_code FROM rules.record_type WHERE code = @c", ("c", CorrectiveAction)));
    }

    // ============================================================================ AM-15-AC1 (verify)

    [Fact] // AM-15-AC1 (verify, PK7): APP-9 (child of TRK-14) retired 2027-05-04 under "3 years on retired": stamp trigger 2027-05-04, retain_until 2030-05-04; TRK-14 has no stamp from that event; TRK-14 leaving service on 2028-01-10 does not change APP-9's stamp
    public async Task AM15_AC1_GivenApplianceOnTruck_WhenApplianceRetired_ThenOwnRetireEventAnchors()
    {
        var x = await OrgAsync(fx, "am15-ac1", packOn: false, at: R9Clk.Utc(2027, 1, 4));
        var assetType = await TypeIdAsync(fx, x.Org, "asset");
        var proposed = R9Calc.Id(await R9Calc.OkAsync(await ProposeAsync(x.AdminA, ProposalBody(assetType, 3, "year", effectiveFrom: "2020-01-01")), "asset policy 3 years"));
        await R9Calc.OkAsync(await ApproveProposalAsync(x.AdminB, proposed), "B approves");
        var trk = await AssetAsync(fx, x, x.South, "Truck 14", "TRK-14");
        var app = await AssetAsync(fx, x, x.South, "Rooftop appliance 9", "APP-9", parent: trk);
        var scrapped = await fx.ListValueAsync(x.Org, "Retirement reason", "scrapped");

        Now = R9Clk.Utc(2027, 5, 4);
        await R9Calc.OkAsync(await x.AdminA.PostAsync($"/api/v1/assets/{app}/retire", new { reasonValueId = scrapped, rowVersion = await R4Assets.RowVersionAsync(x.AdminA, app) }), "retire APP-9");
        var row = await fx.AsAppAsync(x.Org, c => Sql.RowsAsync(c,
            "SELECT to_char(trigger_occurred_at AT TIME ZONE 'America/Chicago', 'YYYY-MM-DD'), to_char(retain_until, 'YYYY-MM-DD') FROM rules.retention_stamp WHERE record_id = @a", ("a", app)));
        Assert.Equal(["2027-05-04|2030-05-04"], row);
        Assert.Equal(0L, (await StampAsync(fx, x.Org, trk)).Count);

        Now = R9Clk.Utc(2028, 1, 10);
        await R9Calc.OkAsync(await x.AdminA.PostAsync($"/api/v1/assets/{trk}/retire", new { reasonValueId = scrapped, rowVersion = await R4Assets.RowVersionAsync(x.AdminA, trk) }), "TRK-14 leaves service");
        Assert.Equal("2030-05-04", (await StampAsync(fx, x.Org, app)).Until);
        Assert.Equal("2031-01-10", (await StampAsync(fx, x.Org, trk)).Until); // control: TRK-14's own event stamps TRK-14
    }

    // ============================================================================ AM-16-AC1 (verify)

    private static async Task<HttpResponseMessage> ChangeZoneAsync(ApiClient c, Guid site, string zone, string reason, string effectiveDate)
    {
        var view = await R9Calc.OkAsync(await c.GetAsync($"/api/v1/scheduling/sites/{site}/time-zone"), "GET site zone");
        return await c.PutAsync($"/api/v1/scheduling/sites/{site}/time-zone", new Dictionary<string, object?>
        {
            ["timeZone"] = zone, ["reason"] = reason, ["effectiveFrom"] = null, ["rowVersion"] = (int)view["rowVersion"]!, ["effectiveDate"] = effectiveDate, ["editKind"] = "changed",
        });
    }

    [Fact] // AM-16-AC1 (verify): Plant 1 in Chicago; on 2027-02-20 Denver is recorded effective 2027-03-01: the history row holds previous Chicago, new Denver, effective 2027-03-01, the reason and open_clock_count 1; the closed clock due 2027-02-25 keeps its stored due; scheduling.sitetimezone.changed is written in the same transaction (forced failure: no row)
    public async Task AM16_AC1_GivenSiteZone_WhenChangedEffectiveLater_ThenHistoryRowAndClosedClockUnchanged()
    {
        var x = await OrgAsync(fx, "am16-ac1", packOn: false, at: R9Clk.Utc(2027, 1, 20));
        var t = R1b.Id(await TemplateAsync(x.AdminA, Version(30)));
        var wo = await OrderAsync(fx, x);
        Now = R9Clk.Utc(2027, 1, 26, 16); // Run 9 R2 (QA test fix): the clock is started on 2027-01-26, so "now" is that day (a start cannot be in the future)
        var closed = R1b.Id(await StartOkAsync(x.AdminA, wo, t, R9Clk.Utc(2027, 1, 26)));
        Now = R9Clk.Utc(2027, 2, 1, 16);
        var open = R1b.Id(await StartOkAsync(x.AdminA, wo, t, R9Clk.Utc(2027, 2, 1)));
        Now = R9Clk.Utc(2027, 2, 10, 16);
        await R9Calc.OkAsync(await CloseAsync(x.AdminA, wo, closed, "Inspection done early"), "close the first clock");
        var dueBefore = (string?)(await ClockRowAsync(fx, x.Org, closed))["due_local_date"]?.ToString();
        Assert.StartsWith("2027-02-25", dueBefore ?? string.Empty, StringComparison.Ordinal);

        Now = R9Clk.Utc(2027, 2, 20, 16);
        await R9Calc.OkAsync(await ChangeZoneAsync(x.AdminA, x.South, "America/Denver", "Site moved under the mountain region", "2027-03-01"), "record Denver from 2027-03-01");
        var hist = await fx.AsAppAsync(x.Org, c => Sql.RowsAsync(c, """
            SELECT coalesce(previous_tz_id, ''), tz_id, to_char(effective_from AT TIME ZONE 'America/Chicago', 'YYYY-MM-DD'), reason, open_clock_count::text
            FROM app.site_timezone_history WHERE site_id = @s AND tz_id = 'America/Denver'
            """, ("s", x.South)));
        Assert.Equal(["America/Chicago|America/Denver|2027-03-01|Site moved under the mountain region|1"], hist);
        Assert.Equal(dueBefore, (string?)(await ClockRowAsync(fx, x.Org, closed))["due_local_date"]?.ToString());
        Assert.Equal(1L, await CountAsync(fx, x.Org, "SELECT count(*) FROM audit.audit_event WHERE action = @a AND entity_id = @s", ("a", ZoneChanged), ("s", x.South)));
        Assert.NotEqual(Guid.Empty, open);

        var y = await OrgAsync(fx, "am16-ac1-fail", packOn: false, at: R9Clk.Utc(2027, 2, 20, 16));
        var res = await R9Calc.WithAuditRefusedAsync(fx, y.Org, ZoneChanged, () => ChangeZoneAsync(y.AdminA, y.South, "America/Denver", "Site moved under the mountain region", "2027-03-01"));
        Assert.False(res.IsSuccessStatusCode, $"with the audit write refused the change fails: {(int)res.StatusCode}");
        Assert.Equal(0L, await CountAsync(fx, y.Org, "SELECT count(*) FROM app.site_timezone_history WHERE site_id = @s AND tz_id = 'America/Denver'", ("s", y.South)));
    }

    // ============================================================================ AM-17 (AC1, AC2)

    private sealed record Stock(R9Calc.Ctx X, Guid Lb, Guid Part, Guid Bin, Guid? Reason);

    private async Task<Stock> StockAsync(string key)
    {
        var x = await OrgAsync(fx, key, at: R9Clk.Utc(2027, 3, 1));
        var lb = await Inv.UnitAsync(x.AdminA, "Pound (QA R2)", "weight", 4);
        var part = Inv.Id(await Inv.PartOkAsync(x.AdminA, Inv.PartBody(lb, description: "R-410A refrigerant (synthetic)")));
        var room = Inv.Id(await Inv.StatusAsync(await Inv.CreateStoreroomAsync(x.AdminA, x.South), HttpStatusCode.Created, "create storeroom"));
        var bin = await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<Guid>(c,
            "SELECT id FROM app.stock_location WHERE kind = 'bin' AND parent_id = @p AND code_key = 'main' AND status = 'active'", ("p", room)));
        Assert.NotEqual(Guid.Empty, bin);
        return new Stock(x, lb, part, bin, await Inv.ReasonAsync(fx, x.Org));
    }

    [Fact] // AM-17-AC1: CYL-22 holds 40.0000; a typed issue of -4.2500 (add to appliance) on 2027-03-15 and its reversal on 2027-03-16: two rows (the posting, a new linked adjust row), the first unchanged, balance 40.0000; a direct update of the first row is refused by the grants
    public async Task AM17_AC1_GivenPackTypeWithReversal_WhenPostedAndReversed_ThenTwoRowsAndBalanceRestored()
    {
        var s = await StockAsync("am17-ac1");
        var x = s.X;
        await Inv.StatusAsync(await Inv.ReceiveAsync(x.AdminA, Inv.ReceiveBody(s.Part, s.Bin, 40m, s.Lb)), HttpStatusCode.Created, "receive 40 lb");
        var rtu = await AssetAsync(fx, x, x.South, "Rooftop unit 3", "RTU-3");

        Now = R9Clk.Utc(2027, 3, 15);
        var body = Inv.ReceiveBody(s.Part, s.Bin, -4.25m, s.Lb, reasonText: "Topped up after leak repair");
        body["packTypeCode"] = AddToAppliance;
        body["assetId"] = rtu;
        var posted = Inv.TxId(await Inv.StatusAsync(await Inv.OpPostAsync(x.AdminA, StockIssue, body), HttpStatusCode.Created, "typed issue"));
        var original = await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<string>(c, "SELECT to_jsonb(t)::text FROM app.stock_transaction t WHERE id = @t", ("t", posted)));
        Assert.Equal("35.7500", await Inv.OnHandTextAsync(fx, x.Org, s.Part, s.Bin));

        Now = R9Clk.Utc(2027, 3, 16);
        await Inv.StatusAsync(await Inv.ReverseAsync(x.AdminA, posted, s.Reason, "Posted to the wrong appliance"), HttpStatusCode.Created, "reverse the typed issue");
        var rows = await fx.AsAppAsync(x.Org, c => Sql.RowsAsync(c, """
            SELECT kind, quantity_base::text, coalesce(reverses_transaction_id::text, ''), (pack_transaction_type_id IS NOT NULL)::text
            FROM app.stock_transaction WHERE part_id = @p AND kind <> 'receive' ORDER BY recorded_at, id
            """, ("p", s.Part)));
        Assert.Equal([$"issue|-4.2500||true", $"adjust|4.2500|{posted}|true"], rows);
        Assert.Equal(original, await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<string>(c, "SELECT to_jsonb(t)::text FROM app.stock_transaction t WHERE id = @t", ("t", posted))));
        Assert.Equal("40.0000", await Inv.OnHandTextAsync(fx, x.Org, s.Part, s.Bin));
        var denied = await fx.AsAppAsync(x.Org, c => R9Calc.TryAsync(c, "UPDATE app.stock_transaction SET quantity_base = -1.0000 WHERE id = @t", ("t", posted)));
        Assert.True(denied?.SqlState == PostgresErrorCodes.InsufficientPrivilege, $"ww_app UPDATE refused 42501, got {denied?.SqlState} {denied?.MessageText}");
    }

    [Fact] // AM-17-AC2 (verify, PEN-08 exactness on the numeric(18,4) ledger): ten receipts of 0.1000 lb give exactly 1.0000 (green when PEN-08 holds)
    public async Task AM17_AC2_GivenTenReceiptsOfPointOne_WhenSummed_ThenExactlyOne()
    {
        var s = await StockAsync("am17-ac2");
        for (var i = 0; i < 10; i++) await Inv.StatusAsync(await Inv.ReceiveAsync(s.X.AdminA, Inv.ReceiveBody(s.Part, s.Bin, 0.1m, s.Lb)), HttpStatusCode.Created, $"receipt {i + 1}");
        Assert.Equal("1.0000", await Inv.OnHandTextAsync(fx, s.X.Org, s.Part, s.Bin));
    }

    // ============================================================================ AM-21 (AC1, AC2)

    [Fact] // AM-21-AC1: CA-0001 (regulated pack type) closed 2027-03-10: an edit is 409 record_sealed, the addendum "Due date corrected after supplier reply" is stored with the stored fields unchanged, a reopen is 409 record_sealed_regulated
    public async Task AM21_AC1_GivenRegulatedPackType_WhenClosedRecordEdited_ThenAddendaOnlyAndNoReopen()
    {
        var x = await OrgAsync(fx, "am21-ac1");
        var id = await ClosedCaAsync(x.AdminA, x, "CA-0001", R9Clk.Utc(2027, 3, 1), R9Clk.Utc(2027, 3, 10));
        var before = await GetAsync(x.AdminA, id);

        await R9Calc.RefusedAsync(await PatchAsync(x.AdminA, id, CaFields("Gasket worn"), RowVersion(before)), 409, "record_sealed",
            "This record is closed. Add an addendum with a reason instead of editing it.", "edit a closed regulated record");
        await R9Calc.OkAsync(await AddendumAsync(x.AdminA, id, "due", "2027-04-15", "Due date corrected after supplier reply"), "addendum");
        await R9Calc.RefusedAsync(await ReopenAsync(x.AdminA, id), 409, "record_sealed_regulated", "A regulated record cannot be reopened.", "reopen a regulated record");

        var after = await GetAsync(x.AdminA, id);
        Assert.Equal("Seal worn", Field(after, "cause"));
        Assert.Equal("2027-03-15", Field(after, "due"));
        Assert.Equal("closed", (string?)after["status"]);
        Assert.Equal("2027-04-15", Field(await EffectiveAsync(x.AdminA, id), "due"));
        Assert.Equal(1L, await CountAsync(fx, x.Org, "SELECT count(*) FROM app.pack_record_addendum WHERE pack_record_id = @r AND reason = 'Due date corrected after supplier reply'", ("r", id)));
    }

    [Fact] // AM-21-AC2 (work orders unchanged): a work order closed at a regulated type refuses an edit (409 wo_sealed), accepts an addendum, and refuses a reopen (409 wo_sealed_regulated), exactly as before R2
    public async Task AM21_AC2_GivenRegulatedClosedWorkOrder_WhenEditedAddendedReopened_ThenBehavesAsBefore()
    {
        var w = await WoQa.SetupAsync(fx, "r9-am21-wo");
        await R6bQa.SetRegulatedAsync(w, w.TypeProject, true);
        var c = await R6bQa.ClosedAsync(fx, "r9-am21-wo", type: w.TypeProject);
        await WoQa.RefusedAsync(await WoQa.PatchAsync(w.Admin, c.Wo, new { description = "Edited after close", rowVersion = await R3bQa.RvAsync(w.Admin, c.Wo) }),
            HttpStatusCode.Conflict, R6bQa.SealedCode, "edit a regulated closed order");
        var a = await R6bQa.AddAddendumOkAsync(w.Admin, c.Wo, R6bQa.Addendum(reason: "Inspection note clarified", targetKind: "field", targetId: c.Wo, fieldName: "description",
            newValue: "Seal leaking at drive end", body: null));
        Assert.Equal("Inspection note clarified", (string?)a["reason"]);
        await WoQa.RefusedAsync(await R6bQa.ReopenAsync(w.Admin, c.Wo), HttpStatusCode.Conflict, R6bQa.SealedRegulatedCode, "reopen a regulated closed order");
        Assert.Equal("closed", await fx.DbStatusAsync(w.Org, c.Wo));
    }
}
