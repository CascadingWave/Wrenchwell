using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13.F13;
using static Wrenchwell.Tests.Integration.Run13.F3;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13;

/// <summary>
/// Run 13 R3, FLT-19 (red first): the work order "nature" custom field provisioned by the manifest key custom_fields (contract 7), stamped at
/// create from the per-type mapping (custom_field_type_requirement.default_value, scoped by asset_class_code vehicle), ENFORCED at closeout for
/// every field required at closeout (FG13, a disclosed behaviour change), and the work order timeline source on occurred-at. The mapped and the
/// unmapped type are read from the shipped mapping rows (a row with default_value repair and a row with no default), so the tests do not
/// depend on which core type codes the pack maps (seam P7).
/// </summary>
public sealed class FleetR3Flt19Tests(TestDatabase fx)
{
    private sealed record Nw(Pi P, Guid Field, Guid Mapped, Guid Unmapped);

    private async Task<Nw> NatureWorldAsync(string key, bool alsoSouth = false)
    {
        var p = await InspectionWorldAsync(fx, key, At(3, 1, 8), alsoSouth);
        var field = await NatureFieldAsync(fx, p.Org);
        var rows = await NatureMappingAsync(fx, p.Org, field);
        var mapped = rows.FirstOrDefault(r => r.Split('|')[1] == "repair");
        var unmapped = rows.FirstOrDefault(r => r.Split('|')[1].Length == 0);
        Assert.True(mapped is not null && unmapped is not null, "the shipped mapping has a type mapped to repair and a type required at closeout with no default: " + string.Join(", ", rows));
        Assert.All(rows, r => Assert.Equal(ClassCode, r.Split('|')[2]));
        Assert.All(rows, r => Assert.Equal("closeout", r.Split('|')[3]));
        return new Nw(p, field, await TypeAsync(fx, p.Org, mapped!.Split('|')[0]), await TypeAsync(fx, p.Org, unmapped!.Split('|')[0]));
    }

    [Fact] // FLT-19-AC1: on 2 March the mapped type carries nature repair from creation; the unmapped type is refused at completion with a closeout item of kind custom_field naming nature; after the technician chooses maintenance it completes
    public async Task FLT19_AC1_GivenMappedAndUnmappedTypes_WhenCreatedAndCompleted_ThenStampedAndEnforced()
    {
        var n = await NatureWorldAsync("19a1");
        await MoveAsync(fx, n.P.W, At(3, 2, 9));
        var wo412 = await OrderAsync(fx, n.P.W, n.P.Trk101, n.Mapped, "WO-2027-0412 Brake repair");
        var wo413 = await OrderAsync(fx, n.P.W, n.P.Trk101, n.Unmapped, "WO-2027-0413 General service");
        Assert.Equal("repair", await NatureOfAsync(fx, n.P.Org, n.Field, wo412));
        Assert.Equal(string.Empty, await NatureOfAsync(fx, n.P.Org, n.Field, wo413));

        await StartAsync(n.P.Dana, wo413);
        var refused = await RefusedAsync(await CompleteAsync(n.P.Dana, wo413), 409, CloseoutMissing, "complete without nature", "custom_field");
        Assert.Contains("nature", refused, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("in_progress", (await WoQa.ViewAsync(n.P.Dana, wo413))["status"]?.GetValue<string>());

        await R9Calc.OkAsync(await SetCustomValueAsync(n.P.Dana, wo413, n.Field, "maintenance"), "the technician chooses maintenance");
        Assert.True(Ok(await CompleteAsync(n.P.Dana, wo413)), "completes once nature is chosen");
        Assert.Equal("maintenance", await NatureOfAsync(fx, n.P.Org, n.Field, wo413));
    }

    [Fact] // FLT-19-AC2: WO-2027-0412 completed with occurred-at 2 March 16:10 Chicago and recorded 3 March 07:05: the timeline row is dated 16:10 with nature repair, and 07:05 is only the recorded-at
    public async Task FLT19_AC2_GivenLateCompletion_WhenTimelineRead_ThenOccurredAtShown()
    {
        var n = await NatureWorldAsync("19a2");
        await MoveAsync(fx, n.P.W, At(3, 2, 9));
        var wo = await OrderAsync(fx, n.P.W, n.P.Trk101, n.Mapped, "WO-2027-0412 Brake repair");
        await StartAsync(n.P.Dana, wo);
        await MoveAsync(fx, n.P.W, At(3, 3, 7, 5));
        Assert.True(Ok(await R6aQa.CompleteViaCloseoutAsync(n.P.Dana, wo, occurredAt: At(3, 2, 16, 10), lateReason: "Entered next morning from the paper job card")), "late completion");

        var items = await R6Q.TimelineAsync(n.P.Dana, n.P.Trk101, coupled: false);
        var row = items.FirstOrDefault(i => R9Calc.S(i, "eventType") == "work_order" && (R9Calc.S(i, "detailRef") ?? string.Empty).Contains(wo.ToString(), StringComparison.OrdinalIgnoreCase));
        Assert.True(row is not null, "the asset timeline has a work_order row for the order: " + string.Join(", ", items.Select(i => R9Calc.S(i, "eventType"))));
        Assert.Equal(At(3, 2, 16, 10), Instant(row!["occurredAt"]));
        Assert.Equal(At(3, 3, 7, 5), Instant(row["recordedAt"]));
        Assert.Contains("repair", row.ToJsonString(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // FLT-19-AC3 (negative control): the same mapped type on a pump (not class vehicle) completes with no nature, and no nature value is stamped on it
    public async Task FLT19_AC3_GivenPumpAsset_WhenCompletedWithoutNature_ThenCompletesUnstamped()
    {
        var n = await NatureWorldAsync("19a3");
        var pump = await R2Pack.AssetAsync(fx, n.P.X, n.P.North, "Coolant pump", "PMP-2");
        await MoveAsync(fx, n.P.W, At(3, 2, 9));
        var wo = await OrderAsync(fx, n.P.W, pump, n.Mapped, "Brake repair on the pump bay");
        Assert.Equal(string.Empty, await NatureOfAsync(fx, n.P.Org, n.Field, wo));
        await StartAsync(n.P.Dana, wo);
        var res = await CompleteAsync(n.P.Dana, wo);
        Assert.True(Ok(res), $"the pump order completes with no nature: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
        Assert.Equal(string.Empty, await NatureOfAsync(fx, n.P.Org, n.Field, wo));
    }

    [Fact] // FLT-19-AC4 (FG13): a field inspection_ref required at closeout on type "Annual service" is now enforced: completing with it empty is refused naming the field
    public async Task FLT19_AC4_GivenOtherRequiredAtCloseoutField_WhenCompletedEmpty_ThenRefusedNamingIt()
    {
        var n = await NatureWorldAsync("19a4");
        // Developer fix after green run 2: a new list value has no type setting (closeout level), so an order of it cannot be created (422); the
        // existing type project stands for "Annual service" (the field's requirement replaces the type's requirement list, as the route does)
        var annual = await TypeAsync(fx, n.P.Org, "project");
        var label = "Inspection ref " + Hex(4);
        var created = await WoQa.OkAsync(await n.P.Dana.PostAsync(Rb.CustomFields, new
        {
            appliesTo = "work_order", assetClassId = (Guid?)null, label, dataKind = "text", choices = (string[]?)null, required = false, helpText = (string?)null,
            sortOrder = (int?)null, rowVersion = (int?)null, note = "QA",
        }), "create the inspection_ref field");
        var def = R9Calc.Id(created);
        await Rb.SetRequirementsAsync(n.P.Dana, (def, annual, "closeout"));
        var pump = await R2Pack.AssetAsync(fx, n.P.X, n.P.North, "Air compressor", "CMP-1");
        await MoveAsync(fx, n.P.W, At(3, 2, 9));
        var wo = await OrderAsync(fx, n.P.W, pump, annual, "Annual service of the compressor");
        await StartAsync(n.P.Dana, wo);
        await RefusedAsync(await CompleteAsync(n.P.Dana, wo), 409, CloseoutMissing, "complete with inspection_ref empty", "custom_field", label);
        // the build notes list "Annual service" among the affected existing configurations (FG13 disclosure): a documentation item, not asserted here
    }

    [Fact] // FLT-19-AC5: Bravo and an Alpha user outside Depot North calling the timeline of TRK-101 and WO-2027-0412 get the unknown-id 404 bodies
    public async Task FLT19_AC5_GivenOtherOrgOrOutOfSite_WhenTimelineAndOrderRead_Then404()
    {
        var n = await NatureWorldAsync("19a5");
        await MoveAsync(fx, n.P.W, At(3, 2, 9));
        var wo = await OrderAsync(fx, n.P.W, n.P.Trk101, n.Mapped, "WO-2027-0412 Brake repair");
        var bravo = await F2.BravoFleetAsync(fx, n.P.W, "19a5");
        foreach (var (c, who) in new[] { (bravo.AdminA, "Bravo"), (n.P.X.OutOfSite, "out of site") })
        {
            await SameNotFoundAsync(() => c.GetAsync($"{Timeline}/{Guid.CreateVersion7()}"), () => c.GetAsync($"{Timeline}/{n.P.Trk101}"), who + " timeline");
            await SameNotFoundAsync(() => c.GetAsync($"{WorkOrders}/{Guid.CreateVersion7()}"), () => c.GetAsync($"{WorkOrders}/{wo}"), who + " work order");
        }
    }

    [Fact] // FLT-19-AC5 negative controls: NC1 an in-scope Alpha user sees the timeline row; NC2 an Alpha technician completes a work order (200)
    public async Task FLT19_AC5_NC_GivenAlphaUsers_WhenReadAndComplete_ThenServed()
    {
        var n = await NatureWorldAsync("19a5n");
        await MoveAsync(fx, n.P.W, At(3, 2, 9));
        var wo = await OrderAsync(fx, n.P.W, n.P.Trk101, n.Mapped, "WO-2027-0412 Brake repair");
        await StartAsync(n.P.Dana, wo);
        var tess = await TechnicianAsync(fx, n.P.W);
        // Developer fix after green run 2: only the people working on the order (or a supervisor) complete it (WOM core rule); Tess is assigned first
        await Run3.R3bQa.AssignOkAsync(n.P.Dana, wo, [tess.Id], ack: true, reason: "Assigned for the QA completion");
        var done = await CompleteAsync(tess.Client, wo);
        Assert.True(Ok(done), $"NC2: the technician completes: {(int)done.StatusCode} {await done.Content.ReadAsStringAsync()}");
        var items = await R6Q.TimelineAsync(n.P.Dana, n.P.Trk101, coupled: false);
        Assert.Contains(items, i => R9Calc.S(i, "eventType") == "work_order"); // NC1
    }

    [Fact] // FLT-19-AC6: with the audit writer failing on workorders.nature.assigned the work order is not created and no nature value exists; on success one row with source type_mapping from the same transaction
    public async Task FLT19_AC6_GivenAuditFailure_WhenMappedOrderCreated_ThenNothingThenOneRow()
    {
        var n = await NatureWorldAsync("19a6");
        await MoveAsync(fx, n.P.W, At(3, 2, 9));
        var title = "WO-2027-0412 Brake repair " + Hex(4);
        var failed = await WithAuditRefusedAsync(fx, n.P.Org, NatureAssigned, () => CreateOrderAsync(fx, n.P.W, n.P.Dana, n.P.Trk101, n.Mapped, title));
        Assert.False(Ok(failed), "the create fails with the audit writer");
        Assert.Equal(0L, await fx.CountAsync(n.P.Org, "SELECT count(*) FROM app.work_order WHERE title = @t", ("t", title)));
        Assert.Equal(0L, await fx.CountAsync(n.P.Org, "SELECT count(*) FROM app.custom_field_value WHERE definition_id = @d", ("d", n.Field)));

        var wo = await OrderAsync(fx, n.P.W, n.P.Trk101, n.Mapped, title);
        Assert.Equal(1L, await AuditAboutAsync(fx, n.P.Org, NatureAssigned, wo));
        Assert.Contains("type_mapping", await PayloadAsync(fx, n.P.Org, NatureAssigned, wo), StringComparison.Ordinal);
    }
}
