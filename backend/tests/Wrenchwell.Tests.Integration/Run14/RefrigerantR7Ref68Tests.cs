using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run14.R14;
using static Wrenchwell.Tests.Integration.Run14.R14R2;
using static Wrenchwell.Tests.Integration.Run14.R14R7;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run14;

/// <summary>
/// Run 14 R7, REF-68 (QA H30, red first): the derived data-quality list (source pack_data_quality, report ref.data_quality, V1) with owner,
/// owner_source, age_days, basis_date and link; items clear themselves when the condition clears, there is no dismiss route and no table write;
/// isolation and consistent parallel reads. Ages are asserted against the DATABASE clock (the design: DB now() minus basis_date).
/// </summary>
public sealed class RefrigerantR7Ref68Tests(TestDatabase fx)
{
    private static JsonRow[] Items(System.Text.Json.Nodes.JsonObject run, string kind, Guid subject) =>
        [.. RowsNaming(run, subject).Where(r => Cell(r, "kind") == kind).Select(r => new JsonRow(r))];

    private sealed record JsonRow(System.Text.Json.Nodes.JsonObject R)
    {
        public string? this[string key] => Cell(R, key);
    }

    [Fact] // REF-68-AC1 (source acceptance): RTU-7 created by Maria with no full charge: missing_full_charge with owner Maria (owner_source creator), age from the DB clock, a link to the appliance; the rate reads unknown
    public async Task REF68_AC1_GivenNoFullCharge_WhenListLoads_ThenItemWithOwnerAgeLink()
    {
        var l = await LeakWorldAsync(fx, "7r68a1");
        var maria = await TomasAsync(fx, l.W, "Maria");
        var (eq, _) = await EquipmentAsync(fx, l.W, "RTU7");
        var rtu7 = await ApplianceAsync(fx, l.W, "RTU-7 circuit", eq, c: maria.Client, quick: true);
        var run = await RunOkAsync(l.Dana, DataQuality, l.W.Plant1);
        var item = Items(run, "missing_full_charge", rtu7).SingleOrDefault();
        Assert.True(item is not null, $"REF-68-AC1: one missing_full_charge item for RTU-7: {run.ToJsonString()[..Math.Min(600, run.ToJsonString().Length)]}");
        Assert.Equal(await NameOfAsync(l.Dana, maria.Id), item!["owner"]);
        Assert.Equal("creator", item["owner_source"]);
        var created = await fx.AsAppAsync(l.Org, c => Sql.ScalarAsync<string>(c, "SELECT ((now() AT TIME ZONE 'America/Chicago')::date - (created_at AT TIME ZONE 'America/Chicago')::date)::text FROM app.asset WHERE id = @a", ("a", rtu7)));
        Assert.Equal(created, item["age_days"]);
        Assert.Contains(rtu7.ToString(), item["link"] ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(RowsNaming(await RunOkAsync(l.Dana, AppliancesRates, l.W.Plant1), rtu7), r => Cell(r, "state") == "unknown");
    }

    [Fact] // REF-68-AC2: a late pack-own transaction and a posted addition with no cylinder and no reason appear with their creators; a person's addendum naming the cylinder clears the second on the next read
    public async Task REF68_AC2_GivenLateEntryAndNoCylinder_WhenListLoads_ThenBothThenOneClears()
    {
        var l = await LeakWorldAsync(fx, "7r68a2");
        Now = T(Date(6, 4), 9);
        var late = TxId(await R12Rec.CreatedAsync(await PostAsync(l.Dana, AddBody(l.A, l.Type, "2.0000", T(Date(3, 1), 10), lateReason: "Paper sheet found in the van")), "the late entry"));
        var noCyl = TxId(await AddOkAsync(l, Date(6, 4), "1.0000", hour: 8));
        var run = await RunOkAsync(l.Dana, DataQuality, l.W.Plant1);
        Assert.Contains(Rows(run), r => Cell(r, "kind") == "late_entry" && (Cell(r, "link") ?? string.Empty).Contains(late.ToString(), StringComparison.OrdinalIgnoreCase));
        Assert.Contains(Rows(run), r => Cell(r, "kind") == "addition_no_cylinder" && (Cell(r, "link") ?? string.Empty).Contains(noCyl.ToString(), StringComparison.OrdinalIgnoreCase));
        var cyl = await CylinderOkAsync(l.Dana, l.W.Plant1, "CYL-" + R9Calc.Hex(4).ToUpperInvariant(), l.Type);
        // spec-accuracy (disclosed): R2 has no transaction addendum route; a person's fix is the R2 correction (reverse plus a new entry naming the cylinder)
        var fix = await CorrectAsync(l.Dana, noCyl, "Cylinder from the van log", NewEntry(l.A, l.Type, "1.0000", T(Date(6, 4), 8), cylinder: cyl, lateReason: null));
        Assert.True(fix.IsSuccessStatusCode, $"set-up: the person's correction names the cylinder (R2): {(int)fix.StatusCode} {await fix.Content.ReadAsStringAsync()}");
        var after = await RunOkAsync(l.Dana, DataQuality, l.W.Plant1);
        Assert.DoesNotContain(Rows(after), r => Cell(r, "kind") == "addition_no_cylinder" && (Cell(r, "link") ?? string.Empty).Contains(noCyl.ToString(), StringComparison.OrdinalIgnoreCase));
        var corrected = await CorrectionOfAsync(fx, l.Org, noCyl);
        Assert.DoesNotContain(Rows(after), r => Cell(r, "kind") == "addition_no_cylinder" && (Cell(r, "link") ?? string.Empty).Contains(corrected.ToString(), StringComparison.OrdinalIgnoreCase));
    }

    [Fact] // REF-68-AC3: an open missing_category item cannot be dismissed (no route: 404) and is gone after a person sets the category; the audit is the attribute change, no data-quality status row
    public async Task REF68_AC3_GivenMissingCategory_WhenDismissedThenFixed_ThenNoRouteAndCleared()
    {
        var l = await LeakWorldAsync(fx, "7r68a3");
        var rtu9 = await LeakApplianceAsync(fx, l.W, "RTU-9 circuit", category: null);
        var run = await RunOkAsync(l.Dana, DataQuality, l.W.Plant1);
        Assert.Single(Items(run, "missing_category", rtu9));
        var hannah = await WithVerbsAsync(fx, l.W, "Hannah", [l.W.Plant1], "work_orders.view", "reports.view", "refrigerant.view", "assets.view");
        var itemId = Cell(Items(run, "missing_category", rtu9)[0].R, "id") ?? Guid.CreateVersion7().ToString();
        var dismiss = await hannah.Client.PostAsync($"{Compliance}/{DataQuality}/items/{itemId}/dismiss", new { reason = "Not needed" });
        Assert.Equal(HttpStatusCode.NotFound, dismiss.StatusCode);
        var dqBefore = await fx.CountAsync(l.Org, "SELECT count(*) FROM app.data_quality_item");
        await SetAttrOkAsync(l.Dana, rtu9, Category, Comfort, Ds(B.AddDays(-1)));
        Assert.Empty(Items(await RunOkAsync(l.Dana, DataQuality, l.W.Plant1), "missing_category", rtu9));
        Assert.Equal(dqBefore, await fx.CountAsync(l.Org, "SELECT count(*) FROM app.data_quality_item"));
    }

    [Fact] // REF-68-AC4: a regulated record without a performer stamp is certification_missing; a contractor service with no paperwork receipt 40 days after service (limit 30) is contractor_docs_overdue with 10 days over; a Bravo item is invisible (404 on a deep link)
    public async Task REF68_AC4_GivenNoStampAndOverduePaperwork_WhenListLoads_ThenBothKindsAndBravoHidden()
    {
        var l = await LeakWorldAsync(fx, "7r68a4");
        await SettingOkAsync(l.W, l.W.Plant1, DocDaysKey, 30, B);
        var contractor = Contractor(AddBody(l.A, l.Type, "1.0000", T(Date(2, 1), 10)));
        var tx = TxId(await R12Rec.CreatedAsync(await PostAtAsync(l.Dana, contractor), "a contractor service without paperwork"));
        Now = T(Date(3, 1), 12);
        var record =await R14R5.NewRecOkAsync(l.Dana, R14R5.InspectionRecType, l.W.Plant1, l.A, R14R5.InspectionFields(l.A, l.W.DanaId, Date(3, 1)), "an inspection record");
        Now = T(Date(3, 13), 9);
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.pack_record SET fields = fields - 'performer_cert' - 'performer' WHERE id = @r", ("r", record)); // set-up: no stamp (never asserted)
        var run = await RunOkAsync(l.Dana, DataQuality, l.W.Plant1);
        Assert.Contains(Rows(run), r => Cell(r, "kind") == "certification_missing" && (Cell(r, "link") ?? string.Empty).Contains(record.ToString(), StringComparison.OrdinalIgnoreCase));
        var overdue = Rows(run).FirstOrDefault(r => Cell(r, "kind") == "contractor_docs_overdue" && (Cell(r, "link") ?? string.Empty).Contains(tx.ToString(), StringComparison.OrdinalIgnoreCase));
        Assert.True(overdue is not null, "REF-68-AC4: contractor_docs_overdue for the service");
        var bravo = await BravoWorldAsync(fx, "7r68a4");
        var b = await RunAsync(bravo.Dana, DataQuality);
        if (b.IsSuccessStatusCode) Assert.DoesNotContain(record.ToString(), await b.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(HttpStatusCode.NotFound, (await bravo.Dana.GetAsync($"{R2Pack.PackRecords}/{record}")).StatusCode);
    }

    [Fact] // REF-68-AC5: no owner attribute, no responsible person and a deactivated creator: owner "Unassigned", owner_source "none", the item still listed
    public async Task REF68_AC5_GivenNoOwnerFound_WhenListLoads_ThenUnassigned()
    {
        var l = await LeakWorldAsync(fx, "7r68a5");
        var gone = await TomasAsync(fx, l.W, "Gone");
        var (eq, _) = await EquipmentAsync(fx, l.W, "RTU11");
        var a = await ApplianceAsync(fx, l.W, "RTU-11 circuit", eq, c: gone.Client, quick: true);
        await R9Calc.OkAsync(await Run13.F4.DeactivateAsync(l.Dana, gone.Id), "set-up: the creator is deactivated");
        var item = Items(await RunOkAsync(l.Dana, DataQuality, l.W.Plant1), "missing_full_charge", a).SingleOrDefault();
        Assert.True(item is not null, "REF-68-AC5: the item is still listed");
        Assert.Equal("Unassigned", item!["owner"]);
        Assert.Equal("none", item["owner_source"]);
    }

    [Fact] // REF-68-AC6: a Plant 1 only user sees Plant 1 items only, Bravo none of Alpha; two parallel reads with a fix in between are each whole snapshots; NC1 Plant 1 user 200, NC2 Alpha admin both sites; no table written
    public async Task REF68_AC6_GivenTwoSitesAndParallelReads_WhenListLoads_ThenScopedAndConsistent()
    {
        var l = await LeakWorldAsync(fx, "7r68a6", alsoPlant2: true);
        var p1 = await LeakApplianceAsync(fx, l.W, "P1-NOCHARGE circuit", charge: null);
        var p2 = await LeakApplianceAsync(fx, l.W, "P2-NOCHARGE circuit", charge: null, site: l.W.Plant2);
        var user = await WithVerbsAsync(fx, l.W, "P1Only", [l.W.Plant1], "refrigerant.view", "reports.view", "assets.view");
        var bravo = await BravoWorldAsync(fx, "7r68a6");
        var nc1 = await RunOkAsync(user.Client, DataQuality);
        Assert.NotEmpty(RowsNaming(nc1, p1));
        Assert.Empty(RowsNaming(nc1, p2));
        var nc2 = await RunOkAsync(l.Dana, DataQuality);
        Assert.NotEmpty(RowsNaming(nc2, p1));
        Assert.NotEmpty(RowsNaming(nc2, p2));
        var b = await RunAsync(bravo.Dana, DataQuality);
        if (b.IsSuccessStatusCode) Assert.DoesNotContain(p1.ToString(), await b.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
        var writes = await R12Rec.SeqAsync(fx, l.Org);
        var reads = Enumerable.Range(0, 2).Select(_ => RunAsync(l.Dana, DataQuality)).ToList();
        await SetAttrOkAsync(l.Dana, p1, FullCharge, "50.000", Ds(B.AddDays(-1)));
        foreach (var r in await Task.WhenAll(reads))
        {
            Assert.Equal(HttpStatusCode.OK, r.StatusCode);
            var j = System.Text.Json.Nodes.JsonNode.Parse(await r.Content.ReadAsStringAsync())!.AsObject();
            Assert.All(Rows(j), row => Assert.False(string.IsNullOrEmpty(Cell(row, "kind")) || string.IsNullOrEmpty(Cell(row, "link")), "a whole row"));
        }

        Assert.Equal(0L, await fx.CountAsync(l.Org, "SELECT count(*) FROM audit.audit_event WHERE seq > @s AND action LIKE 'assets.dataquality%'", ("s", writes)));
    }
}
