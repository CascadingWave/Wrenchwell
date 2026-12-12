using System.Net;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Api.Infrastructure;
using Wrenchwell.Data;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Reporting.Contracts;
using Wrenchwell.Modules.Retention;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13.F13;
using static Wrenchwell.Tests.Integration.Run13.F3;
using static Wrenchwell.Tests.Integration.Run13.F4;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13;

/// <summary>
/// Run 13 review fix round 2 (orchestrator relay 2026-11-22 16:35; fix2r_brief.md items A1 to A5 of the R4 review 693965d2..38f536c8 and
/// fix2_brief.md items B1 to B5 of the R3 review 9072eaf8..693965d2), red first: one test per item, named Fix2_&lt;item&gt;_&lt;what&gt;. Each test says
/// in its comment the item, the review and why it is red on the code of 38f536c8. Builds on F13 / F3 / F4 (FleetR1/R3/R4Support.cs); synthetic
/// data only; dates through F13.At / D / Date (the scenario year), never a literal year; Fleet content 1.0.5. Seams:
/// X1 (B2). RetentionSlotPass.TargetRowsRead (an instance counter, read by reflection so the class is the seam): the number of record rows
///     the last read of the slot pass materialized; one SlotsAsync call for one record reads that record only.
/// X2 (A4). The cover item finder latest_passing is called in a scope of the organization (no route reaches one schedule in isolation).
/// X3 (B5). The follow-up's date is removed by set-up SQL after its signing (the shipped layout asks the date at certify; the defect is a
///     record of a component-set layout whose date is empty).
/// </summary>
public sealed class FleetFix2Tests(TestDatabase fx)
{
    // ============================================================================================ A. R4 review (693965d2..38f536c8)

    // ------------------------------------------------------------------------------------------- A1 (RS, site isolation)

    /// <summary>Runs <paramref name="work"/> in a unit of work of the organization as the person <paramref name="user"/> (the request actor).</summary>
    private Task<T> AsPersonAsync<T>(Guid org, Guid user, Func<IServiceProvider, Task<T>> work) =>
        fx.RunAsync(org, sp =>
        {
            var actor = sp.GetRequiredService<ActorContext>();
            actor.ActorKind = ActorKind.User;
            actor.ActorId = user;
            actor.ActorName = "QA fix 2 A1";
            actor.Source = "api";
            return work(sp);
        });

    /// <summary>AllSitesFilter on a GET /records/stamps-shaped endpoint (records.view on all sites, waived by assetId) with <paramref name="query"/>: "next" or the exception.</summary>
    private static async Task<object?> FilterAsync(IServiceProvider sp, string query)
    {
        var http = new DefaultHttpContext { RequestServices = sp };
        http.Request.QueryString = new QueryString(query);
        http.SetEndpoint(new Endpoint(null, new EndpointMetadataCollection(new RequirePermissionAttribute("records", "view"), new AllSitesWaivedByQueryAttribute("assetId")), "QA stamps"));
        try
        {
            return await new AllSitesFilter().InvokeAsync(new DefaultEndpointFilterInvocationContext(http), _ => ValueTask.FromResult<object?>("next"));
        }
        catch (Exception e)
        {
            return e;
        }
    }

    [Fact] // Fix2 A1 (MEDIUM, RS; R4 review): AllSitesFilter waives the all-sites requirement of GET /records/stamps only for a non-empty Guid in assetId: for Rhea (records.view at Depot North only) ?assetId= and ?assetId=not-a-guid are refused 403 (ForbiddenException), ?assetId=<a vehicle> passes to the service (control). Over HTTP the empty value never answers 200 (the binder answers 422 before the filter runs, seen at 38f536c8). Red now: the filter waives on the mere presence of the key (Request.Query.ContainsKey), so both pass
    public async Task Fix2_A1_GivenOneSiteRecordsViewer_WhenFilterSeesEmptyOrBadAssetId_ThenForbidden()
    {
        var p = await InspectionWorldAsync(fx, "x2a1", alsoSouth: true);
        var rhea = await R4P.PersonAsync(fx, p.X, "Rhea", [p.North], "records.view", "assets.view");
        var http = await rhea.Client.GetAsync(Stamps + "?assetId=");
        Assert.True((int)http.StatusCode is 403 or 422, $"?assetId= over HTTP: 403 or 422 (never the org-wide page), got {(int)http.StatusCode}");
        var (empty, bad, own) = await AsPersonAsync(p.Org, rhea.Id, async sp => (await FilterAsync(sp, "?assetId="), await FilterAsync(sp, "?assetId=not-a-guid"),
            await FilterAsync(sp, "?assetId=" + p.Trk101)));
        Assert.IsType<ForbiddenException>(empty);
        Assert.IsType<ForbiddenException>(bad);
        Assert.Equal("next", own); // control: a vehicle id is decided by the service at the vehicle's site
    }

    [Fact] // Fix2 A1 (MEDIUM, RS; R4 review): RetentionService.StampsAsync with no assetId fails closed for Rhea (records.view at Depot North only): ForbiddenException, nothing read; Dana (all sites) reads the page (control). Red now: the service scopes only when assetId has a value, so the one-site caller reads the organization's stamps
    public async Task Fix2_A1_GivenWaivedRequirementAndNoAssetId_WhenServiceReads_ThenForbidden()
    {
        var p = await InspectionWorldAsync(fx, "x2a1s", alsoSouth: true);
        var rhea = await R4P.PersonAsync(fx, p.X, "Rhea", [p.North], "records.view", "assets.view");
        var refused = await AsPersonAsync(p.Org, rhea.Id, async sp => await Record.ExceptionAsync(() =>
            sp.GetRequiredService<RetentionService>().StampsAsync(null, null, null, null, 1, 25, SortRequest.None, default, null)));
        Assert.IsType<ForbiddenException>(refused);
        var page = await AsPersonAsync(p.Org, p.X.AdminAId, sp => sp.GetRequiredService<RetentionService>().StampsAsync(null, null, null, null, 1, 25, SortRequest.None, default, null));
        Assert.NotNull(page); // control
    }

    // ------------------------------------------------------------------------------------------- A2 (RS, site isolation)

    private Task<long> StatusEventsAsync(Guid org, Guid asset) => fx.CountAsync(org, "SELECT count(*) FROM app.asset_status_event WHERE asset_id = @a", ("a", asset));

    [Fact] // Fix2 A2 (MEDIUM, RS; R4 review): Abe holds pack_records.create and assets.edit at Depot North only and records an out_of_service_order at Depot North whose fields.vehicle names a Depot South vehicle: 422 or 403, no record, no app.asset_status_event row and the vehicle's status unchanged. Red now: FleetR4RecordRules takes the vehicle from fields.vehicle with no site check, so the create succeeds and the Depot South vehicle goes out of service
    public async Task Fix2_A2_GivenNorthOnlyRecorder_WhenOrderNamesSouthVehicle_ThenRefusedAndNothingWritten()
    {
        var p = await R4WorldAsync(fx, "x2a2", alsoSouth: true);
        var abe = await R4P.PersonAsync(fx, p.X, "Abe", [p.North], "assets.view", "assets.edit", "pack_records.view", "pack_records.create");
        var south = await F2.TruckAsync(fx, p.W, "T-514", site: p.South);
        await MoveAsync(fx, p.W, At(3, 10, 8, 15));
        var statusBefore = await AssetStatusAsync(fx, p.Org, south);
        var eventsBefore = await StatusEventsAsync(p.Org, south);
        var res = await CreateRecordAsync(abe.Client, OosOrder, p.North, "OOS-X2A2", OrderFields(south, At(3, 10, 8, 15)));
        Assert.True((int)res.StatusCode is 422 or 403, $"an order at Depot North naming a Depot South vehicle: 422 or 403, got {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
        Assert.Equal(0L, await RecordsOfTypeAsync(fx, p.Org, OosOrder));
        Assert.Equal(eventsBefore, await StatusEventsAsync(p.Org, south));
        Assert.Equal(statusBefore, await AssetStatusAsync(fx, p.Org, south));
    }

    [Fact] // Fix2 A2 control (R4 review): the same recorder records the order for a Depot North vehicle at Depot North (2xx) and the vehicle is out of service
    public async Task Fix2_A2_GivenNorthOnlyRecorder_WhenOrderNamesNorthVehicle_ThenOutOfService()
    {
        var p = await R4WorldAsync(fx, "x2a2c", alsoSouth: true);
        var abe = await R4P.PersonAsync(fx, p.X, "Abe", [p.North], "assets.view", "assets.edit", "pack_records.view", "pack_records.create");
        var north = await F2.TruckAsync(fx, p.W, "T-114");
        await MoveAsync(fx, p.W, At(3, 10, 8, 15));
        var res = await CreateRecordAsync(abe.Client, OosOrder, p.North, "OOS-X2A2C", OrderFields(north, At(3, 10, 8, 15)));
        Assert.True(Ok(res), $"the same-site order: 2xx, got {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
        Assert.Equal("out_of_service", await AssetStatusAsync(fx, p.Org, north));
        Assert.Equal(1L, await EpisodesAsync(fx, p.Org, north));
    }

    // ------------------------------------------------------------------------------------------- A3

    private static JsonObject CoverOf(Pk pk)
    {
        Assert.True(pk.Zip!.TryGetValue("cover.json", out var bytes), "the packet carries cover.json");
        return (JsonNode.Parse(System.Text.Encoding.UTF8.GetString(bytes)) as JsonObject)!;
    }

    [Fact] // Fix2 A3 (LOW; R4 review): the DVIR type is visible only to Vera's role: Gina's vehicle packet cover shows dvir_range.count 0 and files_in_retention excludes the DVIR stamps (0), while Vera's cover counts the DVIR (control). Red now: FleetR4VehicleCover counts the DVIRs and the stamps of every record of the vehicle without the requester's hidden types and visible sites
    public async Task Fix2_A3_GivenDvirTypeHidden_WhenPacketCoverBuilt_ThenNoDvirCountAndNoHiddenFiles()
    {
        var p = await R4WorldAsync(fx, "x2a3");
        var hiddenRole = await R4P.RoleAsync(p.X, GinaVerbs);
        var seeingRole = await R4P.RoleAsync(p.X, [.. GinaVerbs, "assets.create"]); // a distinct permission set: R3Sig.RoleAsync reuses a role per set
        var gina = await R2Pack.PersonAsync(fx, p.X, hiddenRole, "GinaH", p.North);
        var vera = await R2Pack.PersonAsync(fx, p.X, seeingRole, "Vera", p.North);
        var t114 = await F2.TruckAsync(fx, p.W, "T-114");
        await MoveAsync(fx, p.W, At(9, 10, 7));
        var jamal = await DriverOfAsync(fx, p.W);
        await F2.NoDefectReportAsync(jamal, t114);
        await PassAsync(p.Dana, At(9, 11, 6));
        await R4P.RuleOkAsync(p.Dana, "record_type", F2.Rt, null, seeingRole, "visible_only");
        await MoveAsync(fx, p.W, At(10, 4, 9));

        var seen = CoverOf(Ready(await PacketAsync(p.X, vera.Client, t114)));
        Assert.Equal(1, (int?)seen["dvir_range"]?["count"]);
        Assert.True((int?)seen["files_in_retention"]?["count"] >= 1, "control: the DVIR's stamp is a file in retention for Vera: " + seen["files_in_retention"]?.ToJsonString());

        var hidden = CoverOf(Ready(await PacketAsync(p.X, gina.Client, t114)));
        Assert.Equal(0, (int?)hidden["dvir_range"]?["count"]);
        Assert.Equal(0, (int?)hidden["files_in_retention"]?["count"]);
    }

    // ------------------------------------------------------------------------------------------- A4

    [Fact] // Fix2 A4 (nit; R4 review): two live schedules on bus TRK-205, the shipped bus_exit_test one (last 1 May, due 30 July) and a copy completed by busXexitXtest (last 1 April, due 30 June): the latest_passing finder for bus_exit_test answers its own schedule (1 May, 30 July). Red now: the finder matches completion_sources::text LIKE '%"bus_exit_test"%', where _ is a wildcard, so the copy's earlier due wins (1 April, 30 June)
    public async Task Fix2_A4_GivenLookalikeTypeCode_WhenBusFinderRuns_ThenOnlyItsOwnSchedule()
    {
        var p = await InspectionWorldAsync(fx, "x2a4");
        var bus = await BusAsync(fx, p.W, "TRK-205");
        var pm = await BusPmAsync(fx, p.Org);
        await SweepAsync(p.Org, At(1, 17, 5));
        await InstanceOkAsync(fx, p.Org, pm, bus);
        var lookalike = BusTest.Replace('_', 'X');
        await fx.SuperExecWithoutTriggersAsync(
            "UPDATE app.pm_instance SET last_completion_local_date = @l, next_due_local_date = @d, effective_due_local_date = @d, row_version = row_version + 1 WHERE pm_schedule_id = @p AND asset_id = @a",
            ("l", Date(5, 1)), ("d", Date(7, 30)), ("p", pm), ("a", bus));
        await fx.SuperExecWithoutTriggersAsync("""
            WITH s2 AS (
              INSERT INTO app.pm_schedule
              SELECT (jsonb_populate_record(NULL::app.pm_schedule, to_jsonb(s) || jsonb_build_object('id', uuidv7(), 'number', 'QA-X2A4-' || substr(md5(random()::text), 1, 6),
                     'name', s.name || ' (QA fix 2 A4)', 'completion_sources', replace(s.completion_sources::text, @code, @look)::jsonb))).*
              FROM app.pm_schedule s WHERE s.id = @p
              RETURNING id)
            INSERT INTO app.pm_instance
            SELECT (jsonb_populate_record(NULL::app.pm_instance, to_jsonb(i) || jsonb_build_object('id', uuidv7(), 'pm_schedule_id', s2.id,
                   'last_completion_local_date', @l, 'next_due_local_date', @d, 'effective_due_local_date', @d))).*
            FROM app.pm_instance i, s2 WHERE i.pm_schedule_id = @p AND i.asset_id = @a
            """, ("code", BusTest), ("look", lookalike), ("p", pm), ("a", bus), ("l", Date(4, 1)), ("d", Date(6, 30)));

        var found = await fx.RunAsync(p.Org, async sp =>
        {
            var finder = new LatestPassingItemFinder(sp.GetRequiredService<AppDbContext>(), sp.GetRequiredService<IRecordVisibility>());
            return await finder.FindAsync(new PacketItemQuery("vehicle", bus, "bus_test", new JsonObject { ["record_type"] = BusTest }.ToJsonString(), p.Luis.Id));
        });
        Assert.NotNull(found);
        Assert.Equal(Date(5, 1), found!.FoundOn);
        Assert.Equal(Date(7, 30), found.ValidThrough);
    }

    // ------------------------------------------------------------------------------------------- A5

    private static JsonObject QualItemFor(string code, string rt, string suffix, string name) => new()
    {
        ["code"] = code + "_" + suffix,
        ["qualification_type"] = new JsonObject { ["code"] = code + "_" + suffix, ["name"] = name, ["requires_evidence"] = false, ["ends_on_deactivation"] = false },
        ["subject_kind"] = "record_type", ["subject_ref"] = rt, ["slot_no"] = 1, ["mode"] = "warn", ["check_at"] = new JsonArray("signing"),
        ["notify_on_override"] = new JsonObject { ["type"] = OverrideNotice, ["record_fields"] = new JsonArray("summary") }, ["citation"] = "none stated",
    };

    [Fact] // Fix2 A5 (nit; R4 review): a test pack whose record type asks TWO qualifications at slot 1, both notifying the one type fleet_qualification_signing_override; Paul (neither) signs with a reason: Gina (Supervisor at Depot North) gets two notices, one per requirement, and two override_notice_sent rows. Red now: the dedupe key is noticeType:overrideAuditId, so the second notice collapses into the first (one notice) while two override_notice_sent rows are written
    public async Task Fix2_A5_GivenTwoRequirementsOneNoticeType_WhenSignedWithReason_ThenOneNoticePerRequirement()
    {
        var p = await R4WorldAsync(fx, "x2a5");
        var code = NewCode();
        var rt = code + "_vehicle_note";
        var root = (JsonNode.Parse(TestPackJson(code, "1.0.1", D(1, 15))) as JsonObject)!;
        root["content"]!["qualification_requirements"] = new JsonArray(
            QualItemFor(code, rt, "qa", "QA fix 2 first check " + code), QualItemFor(code, rt, "qb", "QA fix 2 second check " + code));
        await LoadedTextAsync(code, root.ToJsonString());
        var packId = await R12Pack.PackIdAsync(fx, code);
        await R9Calc.OkAsync(await R12Pack.SwitchAsync(p.Dana, packId, "on", p.North, "Vehicle notes at Depot North (QA fix 2 A5)"), "test pack on at Depot North");
        var gina = await SupervisorAsync(fx, p.W, "Gina", p.North);
        var paul = await R4P.PersonAsync(fx, p.X, "Paul", [p.North], "assets.view", "pack_records.view", "pack_records.create", "pack_records.sign");
        var t114 = await F2.TruckAsync(fx, p.W, "T-114");
        var rec = R9Calc.Id(await NoteOkAsync(paul.Client, new TestPack(code, packId), p.North, t114, "NOTE-X2A5", NoteFields(null)));

        await RefusedAsync(await SignSlotAsync(fx, paul, rec), 409, QualWarning, "sign without a reason");
        await R9Calc.OkAsync(await SignSlotAsync(fx, paul, rec, "Both checks lapsed; the shop lead reviewed the note"), "sign with the reason");
        Assert.Equal(2L, await R9Calc.AuditAsync(fx, p.Org, OverrideNoticeSent));
        Assert.Equal(2L, await NoticesAsync(fx, p.Org, OverrideNotice, gina.Id));
    }

    // ============================================================================================ B. R3 review (9072eaf8..693965d2)

    // ------------------------------------------------------------------------------------------- B1

    [Fact] // Fix2 B1 (MEDIUM; R3 review): the original PIR fails Tires and its signed follow-up covers Steering only (passing): GET /pack-records/{followUpId}/summary is 409 summary_requires_all_pass listing Tires. Red now: PackRecordPrintService builds the set from the printed record (the follow-up as its own root), whose components all pass: 200
    public async Task Fix2_B1_GivenFollowUpOfFailedOriginal_WhenFollowUpSummary_Then409AllPass()
    {
        var p = await InspectionWorldAsync(fx, "x2b1");
        var rec = await SignedReportAsync(fx, p, Date(3, 2), TiresFail);
        var follow = await FollowUpAsync(fx, p, rec, Date(3, 20), [("Steering", "pass")]);
        await SignOkAsync(fx, p.Luis, follow, what: "the follow-up is signed");
        await RefusedAsync(await p.Luis.Client.GetAsync(SummaryPath(follow)), 409, SummaryRequiresAllPass, "summary of the follow-up of a failed set", "Tires");
    }

    [Fact] // Fix2 B1 (MEDIUM; R3 review): the follow-up that completes the set (Tires pass) prints with the set's valid-through (2 March Y+1, stored on the original) on the page and in the records.packrecord.printed payload. Red now: the print reads the derived validity of the printed record (the follow-up), which has none: validThrough null
    public async Task Fix2_B1_GivenCompletingFollowUp_WhenPrinted_ThenValidThroughOfTheSet()
    {
        var p = await InspectionWorldAsync(fx, "x2b1v");
        var rec = await SignedReportAsync(fx, p, Date(3, 2), TiresFail);
        var follow = await FollowUpAsync(fx, p, rec, Date(3, 20), [("Tires", "pass")]);
        await SignOkAsync(fx, p.Luis, follow, what: "the follow-up is signed");
        var page = await R9Calc.OkAsync(await p.Luis.Client.GetAsync(PrintPath(follow)), "print the follow-up");
        Assert.Equal(R5.Iso(Date(3, 2, 1)), R9Calc.S(page, "validThrough"));
        Assert.Contains("\"valid_through\": \"" + R5.Iso(Date(3, 2, 1)) + "\"", await PayloadAsync(fx, p.Org, Printed, follow), StringComparison.Ordinal);
    }

    [Fact] // Fix2 B1 (MEDIUM; R3 review): a report with every component passing whose closed_at is set while locked_at is null (set-up SQL) answers 409 summary_requires_signed_report. Red now: signed = LockedAt or ClosedAt, so the closed unsigned report prints its summary (200)
    public async Task Fix2_B1_GivenClosedButUnlocked_WhenSummary_Then409SignedRequired()
    {
        var p = await InspectionWorldAsync(fx, "x2b1s");
        await MoveAsync(fx, p.W, R5.Chi(Date(3, 3).Year, 3, 3, 14));
        var open = await ReportAsync(p.Luis.Client, p.North, p.Trk101, ReportFields(p.Luis.Id, Date(3, 3), p.Trk101), "PIR-X2B1");
        await ComponentsAsync(p.Luis.Client, open, FourPass);
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.pack_record SET closed_at = @t, closed_by = @u WHERE id = @r AND locked_at IS NULL", ("t", At(3, 3, 15)), ("u", p.Luis.Id), ("r", open));
        await RefusedAsync(await p.Luis.Client.GetAsync(SummaryPath(open)), 409, SummaryRequiresSigned, "summary of a closed report with no final signature");
    }

    // ------------------------------------------------------------------------------------------- B2

    private static int TargetRowsRead(RetentionSlotPass pass)
    {
        var prop = typeof(RetentionSlotPass).GetProperty("TargetRowsRead");
        Assert.True(prop is not null, "seam X1 (B2): RetentionSlotPass.TargetRowsRead counts the record rows the last read materialized");
        return (int)prop!.GetValue(pass)!;
    }

    [Fact] // Fix2 B2 (MEDIUM; R3 review): with three work orders on TRK-101, one SlotsAsync("work_order", one) reads one record row (seam X1) and still answers that slot policies apply. Red now: SlotsAsync loads every record of the type (TargetsAsync) and picks the one: three rows or more
    public async Task Fix2_B2_GivenSeveralOrders_WhenSlotsOfOne_ThenOnlyThatRecordRead()
    {
        var p = await InspectionWorldAsync(fx, "x2b2");
        var type = await TypeAsync(fx, p.Org, "corrective");
        var orders = new List<Guid>();
        for (var i = 1; i <= 3; i++) orders.Add(await OrderAsync(fx, p.W, p.Trk101, type, $"WO-X2B2-{i} Air leak repair"));
        var (applies, read) = await fx.RunAsync(p.Org, async sp =>
        {
            var pass = sp.GetRequiredService<RetentionSlotPass>();
            var result = await pass.SlotsAsync("work_order", orders[1]);
            return (result.SlotPoliciesApply, TargetRowsRead(pass));
        });
        Assert.True(applies, "the work order slot policies apply to the order on a vehicle");
        Assert.Equal(1, read);
    }

    // ------------------------------------------------------------------------------------------- B3

    [Fact] // Fix2 B3 (LOW; R3 review): Fleet is on at Depot North only; Sam holds the report verbs at Depot North and Depot South; the schedule completeness run without siteId lists TRK-101 (Depot North, no PM instance yet) and not TRK-S01 (Depot South). Red now: with no siteId the run is not intersected with the sites where the pack is on, so TRK-S01 is listed
    public async Task Fix2_B3_GivenPackOnOneSite_WhenCoverageRunWithoutSite_ThenNoOffSiteRow()
    {
        var p = await InspectionWorldAsync(fx, "x2b3");
        await VehicleAsync(fx, p.W, "TRK-S01", site: p.South);
        var sam = await R4P.PersonAsync(fx, p.X, "Sam", [p.North, p.South], "reports.view", "assets.view", "scheduling.view");
        var rows = await RowsAsync(sam.Client, await ReportCodeAsync(p.Dana, CoverageTitle));
        Assert.NotNull(RowOfTag(rows, "TRK-101")); // control: the Depot North gap is listed
        Assert.Null(RowOfTag(rows, "TRK-S01"));
    }

    // ------------------------------------------------------------------------------------------- B4

    [Fact] // Fix2 B4 (LOW; R3 review): a completed order with lines TRK-101 and TRK-102, TRK-102's line removed (set-up SQL, the removal fields): TRK-102's timeline has no row of the order and TRK-101's has it (control). Red now: WorkOrderTimelineSource joins work_order_asset without removed_at IS NULL
    public async Task Fix2_B4_GivenRemovedLine_WhenTimelineRead_ThenNoRowForRemovedAsset()
    {
        var p = await InspectionWorldAsync(fx, "x2b4");
        var trk102 = await VehicleAsync(fx, p.W, "TRK-102");
        await MoveAsync(fx, p.W, At(3, 2, 9));
        var wo = await OrderAsync(fx, p.W, p.Trk101, await TypeAsync(fx, p.Org, "corrective"), "WO-X2B4 Brake repair");
        await StartAsync(p.Dana, wo);
        Assert.True(Ok(await CompleteAsync(p.Dana, wo)), "the order completes");
        await fx.SuperExecWithoutTriggersAsync("""
            INSERT INTO app.work_order_asset (org_id, id, work_order_id, asset_id, sequence, created_by, updated_by, removed_at, removed_by, removal_reason)
            SELECT l.org_id, uuidv7(), l.work_order_id, @b, l.sequence + 1, l.created_by, l.updated_by, now(), l.created_by, 'Wrong unit on the order (QA fix 2 B4)'
            FROM app.work_order_asset l WHERE l.work_order_id = @w AND l.asset_id = @a
            """, ("b", trk102), ("w", wo), ("a", p.Trk101));

        static bool OfOrder(JsonObject i, Guid wo) =>
            R9Calc.S(i, "eventType") == "work_order" && (R9Calc.S(i, "detailRef") ?? string.Empty).Contains(wo.ToString(), StringComparison.OrdinalIgnoreCase);
        Assert.Contains(await R6Q.TimelineAsync(p.Dana, p.Trk101, coupled: false), i => OfOrder(i, wo)); // control
        Assert.DoesNotContain(await R6Q.TimelineAsync(p.Dana, trk102, coupled: false), i => OfOrder(i, wo));
    }

    // ------------------------------------------------------------------------------------------- B5

    [Fact] // Fix2 B5 (LOW; R3 review): the original (2 March) fails Tires; its signed follow-up passes Tires and its date is empty (seam X3): the original's summary is 409 summary_requires_all_pass (an undated result never outranks a dated one). Red now: PackComponentSets orders a null date as DateOnly.MaxValue, so the undated pass is the latest and the set passes (200)
    public async Task Fix2_B5_GivenUndatedPassingFollowUp_WhenSummaryOfOriginal_ThenNotAllPass()
    {
        var p = await InspectionWorldAsync(fx, "x2b5");
        var rec = await SignedReportAsync(fx, p, Date(3, 2), TiresFail);
        var follow = await FollowUpAsync(fx, p, rec, Date(3, 20), [("Tires", "pass")]);
        await SignOkAsync(fx, p.Luis, follow, what: "the follow-up is signed");
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.pack_record SET fields = fields - 'inspection_date' WHERE id = @f", ("f", follow));
        await RefusedAsync(await p.Luis.Client.GetAsync(SummaryPath(rec)), 409, SummaryRequiresAllPass, "summary of a set whose passing result is undated", "Tires");
    }
}
