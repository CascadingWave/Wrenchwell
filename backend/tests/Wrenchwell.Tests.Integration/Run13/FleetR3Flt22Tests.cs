using System.Text.Json.Nodes;
using Wrenchwell.Packs.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13.F13;
using static Wrenchwell.Tests.Integration.Run13.F3;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13;

/// <summary>
/// Run 13 R3, FLT-22 (red first): the retention defaults shipped as pack data (record_types[].retention with citation, floor equal to the
/// period, purge false, the content version and the unverified marker), the field-date anchor pack_record.field:&lt;code&gt; (built once here,
/// contract 5), the holder rule for lowering a floor read from the pack's umbrella code (Fleet now follows it), and the loader sequencing.
/// Contract 5 moves the roadside_inspection row to R4 (F1223): AC1 and AC3 assert the dvir and periodic_inspection_report rows only, and the
/// roadside row is asserted ABSENT from the R3 content (raised at Gate 4). The proposal refusal code is the existing retention_below_floor
/// (contract 3 names retention_period_below_floor, the loader's code; the entries say below_floor: any of the three is accepted). The loader
/// event of a default is the existing records.retentionpolicy.pack_version_added (spec 7 "reuse", seam P6).
/// </summary>
public sealed class FleetR3Flt22Tests(TestDatabase fx)
{
    [Fact] // FLT-22-AC1: switch-on: dvir 3 months (396.11(a)(4)) and periodic_inspection_report 14 months (396.21(b)(1)) as pack defaults with floor equal to the period, purge false, the content version, the unverified marker and one default-loaded row per type; no roadside row in R3
    public async Task FLT22_AC1_GivenSwitchOn_WhenPoliciesRead_ThenDefaultsWithCitationFloorAndMarker()
    {
        var p = await InspectionWorldAsync(fx, "22a1");
        foreach (var (type, months, cite) in new[] { (Dvir, "3", "396.11(a)(4)"), (Report, "14", "396.21(b)(1)") })
        {
            var rows = (await PolicyRowsAsync(fx, p.Org, type)).Where(r => r.Split('|')[0] == "pack_default").ToList();
            Assert.True(rows.Count >= 1, $"a pack default policy for {type}");
            var parts = rows[^1].Split('|');
            Assert.Equal((months, "month"), (parts[1], parts[2]));
            Assert.Contains(cite, parts[5], StringComparison.Ordinal);
            Assert.Equal($"{months} month", parts[6]);
            Assert.True(await JobsAsync(fx, DefaultLoaded, type) >= 1, $"the loader wrote {DefaultLoaded} for {type}");
            Assert.Equal("false", await R12Pack.OwnerAsync<string>(fx, "SELECT purge_supported::text FROM rules.record_type WHERE code = @c", ("c", type)));
            Assert.Equal(1L, await R12Pack.OwnerAsync<long>(fx, """
                SELECT count(*) FROM rules.retention_policy p JOIN rules.record_type t ON t.id = p.record_type_id
                WHERE t.code = @c AND p.scope = 'pack_default' AND p.pack_content_version_id IS NOT NULL AND p.effective_to IS NULL
                """, ("c", type)));
        }

        var version = await ContentRowAsync(p.Dana, Pack, ContentR3);
        Assert.True(version is not null, "the Fleet content 1.0.7 is listed (Run 13 Gate 4, CS13-17: raised from 1.0.6; Developer fix R5: raised from 1.0.5; Developer fix R4, contract item 12: raised from 1.0.4; Developer fix R3 close: raised from 1.0.3)");
        Assert.Equal("unverified", R9Calc.S(version, "contentStatus"));
        Assert.NotEmpty(await PolicyRowsAsync(fx, p.Org, Roadside)); // Developer fix (Run 13 R4, contract 5, F1223): the roadside default loads in R4 (was empty in R3)
    }

    /// <summary>A person holding retention.acknowledge_floor on all sites (role assignment, R6Ret.CoordinatorAsync pattern, F1070).</summary>
    private async Task<R2Pack.Person> HolderAsync(Pi p, string who)
    {
        var person = await R4P.PersonAsync(fx, p.X, who, [p.North], "records.view", "assets.view");
        await R9Calc.OkAsync(await p.Dana.PostAsync($"{R2Pack.V1}/users/{person.Id}/role-assignments",
            new { roleId = await R4P.RoleAsync(p.X, "retention.acknowledge_floor"), allSites = true, siteIds = (Guid[]?)null, reason = "Acknowledges retention floors for the organization (QA set-up)" }),
            $"{who} acknowledges retention floors on all sites");
        return person;
    }

    [Fact] // FLT-22-AC2: 10 months for periodic_inspection_report without an acknowledgment is refused below the floor; a proposer without the holder right is refused (Fleet follows the holder rule); with a holder's acknowledgment "Customer keeps scans in a separate archive" and a second administrator's approval it applies and records.retentionfloor.acknowledged is written
    public async Task FLT22_AC2_GivenShorterSetting_WhenProposed_ThenAcknowledgmentAndHolderRequired()
    {
        var p = await InspectionWorldAsync(fx, "22a2");
        await MoveAsync(fx, p.W, At(2, 1, 9));
        var type = await fx.RecordTypeIdAsync(p.Org, Report);
        await RefusedAnyAsync(await R2Pack.ProposeAsync(p.Dana, R2Pack.ProposalBody(type, 10, "month")), 422, BelowFloor, "10 months with no acknowledgment");
        const string reason = "Customer keeps scans in a separate archive";
        await RefusedAsync(await R2Pack.ProposeAsync(p.Dana, R2Pack.ProposalBody(type, 10, "month", reason)), 409, R6Ret.AckRequired, "a proposer without the holder right (Fleet umbrella)");
        Assert.Equal(0L, await R6Ret.OverridesAsync(fx, p.Org, type));

        var holly = await HolderAsync(p, "Holly");
        var before = await R9Calc.AuditAsync(fx, p.Org, FloorAcknowledged);
        await R12Rec.CreatedAsync(await R6Ret.AcknowledgeAsync(holly.Client, type, 10, "month", reason), "the holder acknowledges the shorter period");
        var proposal = R9Calc.Id(await R9Calc.OkAsync(await R2Pack.ProposeAsync(p.Dana, R2Pack.ProposalBody(type, 10, "month", reason)), "Dana proposes 10 months"));
        await R9Calc.OkAsync(await R2Pack.ApproveProposalAsync(p.X.AdminB, proposal), "a second administrator approves");
        Assert.Equal(1L, await R6Ret.OverridesAsync(fx, p.Org, type));
        Assert.True(await R9Calc.AuditAsync(fx, p.Org, FloorAcknowledged) > before, "records.retentionfloor.acknowledged is written");
        Assert.Contains(holly.Id.ToString(), await AuditTextAsync(fx, p.Org, FloorAcknowledged), StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // FLT-22-AC3: end dates start from the field date, site-local: a DVIR at 22:30 Chicago on 2 March (04:30 UTC on 3 March) ends 2 June; a DVIR of 30 November ends three months later (clamped); a periodic report dated 2 March ends 2 May of Y+1; a report with its date empty shows no end date
    public async Task FLT22_AC3_GivenFieldDates_WhenPassStamps_ThenSiteLocalEndsAndEmptyAnchorWaits()
    {
        var d = await F2.DvirWorldAsync(fx, "22a3");
        var luis = await InspectorAsync(fx, d.W, "Luis");
        await MoveAsync(fx, d.W, At(3, 2, 22, 40));
        var late = F2.IdOf(await F2.PostedAsync(d.Jamal.Client, F2.DvirBody(d.T114, At(3, 2, 22, 30), null, d.Jamal.Pin), "DVIR 2 March 22:30"));
        var pi = new Pi(d.W, luis, d.T114);
        var report = await SignedReportAsync(fx, pi, Date(3, 3), FourPass, title: "PIR-0302"); // the clock moves to 3 March; the report is dated below
        var dated = await ReportAsync(luis.Client, d.North, d.T114, ReportFields(luis.Id, Date(3, 2), d.T114), "PIR-0302B");
        await ComponentsAsync(luis.Client, dated, FourPass);
        await SignOkAsync(fx, luis, dated);
        var empty = await ReportAsync(luis.Client, d.North, d.T114, ReportFields(luis.Id, null, d.T114), "PIR-EMPTY");
        await MoveAsync(fx, d.W, At(11, 30, 18));
        var nov = F2.IdOf(await F2.NoDefectReportAsync(d.Jamal, d.T114));
        await PassAsync(d.Dana, At(12, 1, 6));

        Assert.Equal(R5.Iso(Date(6, 2)), RetainUntil(await RecordRetentionAsync(d.Dana, late)));
        Assert.Equal(R5.Iso(Date(11, 30).AddMonths(3)), RetainUntil(await RecordRetentionAsync(d.Dana, nov)));
        Assert.Equal(R5.Iso(Date(5, 2, 1)), RetainUntil(await RecordRetentionAsync(d.Dana, dated)));
        Assert.Equal(R5.Iso(Date(5, 3, 1)), RetainUntil(await RecordRetentionAsync(d.Dana, report)));
        var none = await RecordRetentionAsync(d.Dana, empty);
        Assert.Null(RetainUntil(none));
        Assert.Contains("no end date", none.ToJsonString(), StringComparison.OrdinalIgnoreCase);
        Assert.NotEqual("eligible_kept", R9Calc.S(none, "status"));
    }

    [Fact] // FLT-22-AC4: after 2 June the DVIR cannot be deleted by ww_app, a purge policy for dvir is refused, the record is eligible for review only, and a legal hold keeps it
    public async Task FLT22_AC4_GivenExpiredDvir_WhenDeletedPurgedAndHeld_ThenKept()
    {
        var d = await F2.DvirWorldAsync(fx, "22a4");
        await MoveAsync(fx, d.W, At(3, 2, 22, 40));
        var dvir = F2.IdOf(await F2.PostedAsync(d.Jamal.Client, F2.DvirBody(d.T114, At(3, 2, 22, 30), null, d.Jamal.Pin), "DVIR 2 March"));
        await PassAsync(d.Dana, At(6, 3, 6));
        var err = await fx.AsAppAsync(d.Org, c => R9Calc.TryAsync(c, "DELETE FROM app.pack_record WHERE id = @r", ("r", dvir)));
        Assert.True(err is not null, "the delete is refused (WW002 or no grant)");
        var purge = await PurgePolicyAsync(d.Dana, await fx.RecordTypeIdAsync(d.Org, Dvir));
        Assert.False(Ok(purge), "no purge policy for dvir");
        var view = await RecordRetentionAsync(d.Dana, dvir);
        Assert.Equal(R5.Iso(Date(6, 2)), RetainUntil(view));
        Assert.Equal("eligible_kept", R9Calc.S(view, "status"));
        await R9Calc.OkAsync(await HoldRecordAsync(d.Dana, dvir), "legal hold on the DVIR");
        await PassAsync(d.Dana, At(6, 4, 6));
        Assert.Equal("held", R9Calc.S(await RecordRetentionAsync(d.Dana, dvir), "status"));
        Assert.Equal(1L, await fx.CountAsync(d.Org, "SELECT count(*) FROM app.pack_record WHERE id = @r", ("r", dvir)));
    }

    [Fact] // FLT-22-AC5: a manifest item naming the anchor qualification.ended before FLT-47 makes it available is refused anchor_source_unavailable; intermodal_driver_report is not in the shipped manifest (FLT-11 deferred)
    public async Task FLT22_AC5_GivenUnavailableAnchorAndDeferredType_WhenLoaderValidates_ThenRefusedAndAbsent()
    {
        var code = NewCode();
        var root = (JsonNode.Parse(TestPackJson(code, "1.0.1", D(1, 15))) as JsonObject)!;
        var rt = (root["content"]!["record_types"] as JsonArray)![0]!.AsObject();
        rt["retention"] = new JsonObject
        {
            ["period_value"] = 12, ["period_unit"] = "month", ["basis"] = "regulation", ["citation"] = "396.19(b)", ["floor_value"] = 12, ["floor_unit"] = "month",
            // Developer fix (Run 13 R4, FL6, QA-listed): qualification.ended is available from R4; the still-unavailable asset.use_discontinued (R5) keeps the refusal check
            ["anchor_kind"] = "own_event", ["anchor_event"] = "asset.use_discontinued",
        };
        var o = await LoadTextAsync(code, root.ToJsonString());
        Assert.True(o.Outcome == PackFileOutcome.Refused, "an unavailable anchor (asset.use_discontinued) is refused: " + R12Pack.Show(o));
        Assert.Contains(AnchorSourceUnavailable, R12Pack.Show(o), StringComparison.Ordinal);
        Assert.DoesNotContain(Items(FleetRoot(), "record_types"), t => (string?)t["code"] == "intermodal_driver_report");
        Assert.Contains(Items(FleetRoot(), "record_types"), t => (string?)t["code"] == Roadside); // Developer fix (Run 13 R4, contract 5): the roadside type ships in R4 (was absent in R3)
    }

    [Fact] // FLT-22-AC6: Bravo lists only its own policies and approving Alpha's proposal id answers the unknown-id 404 body
    public async Task FLT22_AC6_GivenAlphaOverride_WhenBravoListsAndApproves_ThenOwnRowsAnd404()
    {
        var p = await InspectionWorldAsync(fx, "22a6");
        var type = await fx.RecordTypeIdAsync(p.Org, Report);
        var proposal = R9Calc.Id(await R9Calc.OkAsync(await R2Pack.ProposeAsync(p.Dana, R2Pack.ProposalBody(type, 18, "month")), "Alpha proposes 18 months (above the floor)"));
        var bravo = await F2.BravoFleetAsync(fx, p.W, "22a6");
        var listed = await bravo.AdminA.GetAsync(Policies);
        var text = await listed.Content.ReadAsStringAsync();
        Assert.True(Ok(listed), $"Bravo lists policies: {(int)listed.StatusCode} {text}");
        Assert.DoesNotContain(p.Org.ToString(), text, StringComparison.OrdinalIgnoreCase);
        await SameNotFoundAsync(() => R2Pack.ApproveProposalAsync(bravo.AdminA, Guid.CreateVersion7()), () => R2Pack.ApproveProposalAsync(bravo.AdminA, proposal), "Bravo approves Alpha's proposal");
    }

    [Fact] // FLT-22-AC6 negative controls: NC1 Alpha lists its own override; NC2 Alpha proposes within the floor (200)
    public async Task FLT22_AC6_NC_GivenAlpha_WhenProposeAndList_ThenServed()
    {
        var p = await InspectionWorldAsync(fx, "22a6n");
        var type = await fx.RecordTypeIdAsync(p.Org, Report);
        var proposal = R9Calc.Id(await R9Calc.OkAsync(await R2Pack.ProposeAsync(p.Dana, R2Pack.ProposalBody(type, 18, "month")), "NC2: within the floor"));
        await R9Calc.OkAsync(await R2Pack.ApproveProposalAsync(p.X.AdminB, proposal), "approve");
        var list = await p.Dana.GetAsync(Policies + "?scope=org_override");
        var text = await list.Content.ReadAsStringAsync();
        Assert.True(Ok(list), $"NC1: list {(int)list.StatusCode} {text}");
        Assert.Contains(type.ToString(), text, StringComparison.OrdinalIgnoreCase);
    }
}
