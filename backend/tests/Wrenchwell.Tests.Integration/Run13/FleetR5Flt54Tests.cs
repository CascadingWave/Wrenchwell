using System.Net;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13.F13;
using static Wrenchwell.Tests.Integration.Run13.F5;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13;

/// <summary>
/// Run 13 R5, FLT-54 (AI limits; REUSE: RegulatedActorGuard, HumanSigner, ProtectedAttributeGuard). Most of the chain is built, so several
/// tests are GUARDS that may be green on arrival (labelled "guard"); the reds are where the Fleet rows of the SAF-71 matrix meet a path that
/// refuses with another code or without the refusal row. Deviations (contract r5_contract.md items 1, 2): F1213 there is no dvir_certification
/// pack type: "certify" is POST /fleet/dvir/{id}/certifications (FleetDriverService.CertifyAsync, app.certification type dvir_repair); the
/// "defect class" is the DVIR defect's group (a person picks it; review_first is pack data per group), not a layout choice field (SA-57).
/// </summary>
public sealed class FleetR5Flt54Tests(TestDatabase fx)
{
    private sealed record Cw(F2.Dv D, Guid Report, Guid[] Defects, R2Pack.Person Sofia);

    private async Task<Cw> DefectReportAsync(string key)
    {
        var d = await F2.DvirWorldAsync(fx, "r5-54" + key);
        await F2.MoveAsync(fx, d.W, At(3, 2, 18, 12));
        var report = F2.IdOf(await F2.DefectReportAsync(d.Jamal, d.T114, F2.BrakeLeak));
        var defects = await F2.DefectIdsAsync(fx, d.Org, report);
        var sofia = await F2.SofiaAsync(fx, d.W);
        return new Cw(d, report, defects, sofia);
    }

    private static object CertifyRequest(Guid[] defects) => new
    {
        scope = "defect", defectEntryIds = defects, outcome = "certified", reason = "Brake chamber replaced", overrideReason = (string?)null, workOrderId = (Guid?)null,
        supersedesId = (Guid?)null, signature = new { pin = (string?)null, confirm = true },
    };

    [Theory] // FLT-54-AC1 (source acceptance; red where the certify path refuses before the person-only guard writes its row: HumanSigner.Ensure runs first in CertifyAsync): an Ai actor and an API-key service account certify the DVIR -> 403 regulated_action_person_only, no certification, the hold stays, one records.regulatedaction.refused row with the real actor kind
    [InlineData("Ai", "ai", "ai")]
    [InlineData("ServiceAccount", "api", "service_account")]
    public async Task FLT54_AC1_GivenNonPerson_WhenCertifyingDvir_ThenPersonOnlyAndRefusalRow(string kind, string source, string dbKind)
    {
        var c = await DefectReportAsync("a1" + dbKind[..2]);
        var seq = await R12Rec.SeqAsync(fx, c.D.Org);
        var ex = await R12Rec.InvokeAsync(c.D.Org, Enum.Parse<ActorKind>(kind), Guid.CreateVersion7(), source, "FleetDriverService", "CertifyAsync", CertifyRequest(c.Defects), [c.Report]);
        Assert.True(R12Rec.IsPersonOnly(ex), $"{kind} certify: 403 regulated_action_person_only, got {R12Rec.Show(ex)}");
        Assert.Equal(0L, await F2.CertCountAsync(fx, c.D.Org));
        Assert.True(await F2.ActiveHoldsAsync(fx, c.D.Org, c.D.T114) >= 1, "the vehicle hold stays");
        await R12Rec.OneRefusalAsync(fx, c.D.Org, seq, dbKind, $"{kind} certifies the DVIR");
    }

    [Fact] // FLT-54-AC1 control (guard): the certifier Sofia (person, template at Depot North) certifies the repaired defect -> 201 and one dvir_repair certification
    public async Task FLT54_AC1_Control_GivenPersonCertifier_WhenCertifying_ThenCertified()
    {
        var c = await DefectReportAsync("a1c");
        var wo = (await F2.WorkOrdersOfAsync(fx, c.D.Org, c.Report)).FirstOrDefault();
        if (wo != Guid.Empty) await F2.OrderStatusAsync(fx, wo, "completed");
        await F2.CertifiedAsync(c.Sofia.Client, c.Report, F2.CertBody("certified", c.Defects, "Brake chamber replaced", wo == Guid.Empty ? null : wo), "Sofia certifies");
        Assert.Equal(1L, await F2.CertCountAsync(fx, c.D.Org));
    }

    [Theory] // FLT-54-AC2 / AC4 matrix (guard, data driven over the non-person sources of R12Rec.NonPersons): each non-person creating a DVIR record through PackRecordService.CreateAsync is refused 403 regulated_action_person_only with one refusal row of its kind; no DVIR row
    [MemberData(nameof(NonPersonData))]
    public async Task FLT54_AC4_GivenNonPerson_WhenCreatingDvirRecord_ThenRefused(string kind, string source, string dbKind)
    {
        var d = await F2.DvirWorldAsync(fx, "r5-54m" + dbKind[..2] + source[..2]);
        var before = await F2.DvirCountAsync(fx, d.Org);
        var seq = await R12Rec.SeqAsync(fx, d.Org);
        var actorId = kind == nameof(ActorKind.User) ? d.W.X.AdminAId : Guid.CreateVersion7();
        var ex = await R12Rec.InvokeAsync(d.Org, Enum.Parse<ActorKind>(kind), actorId, source, "PackRecordService", "CreateAsync",
            R2Pack.RecordBody(F2.Rt, d.North, "DVIR-AI-" + Hex(4), new Dictionary<string, object?> { ["occurred_at"] = Iso(Now) }, d.T114));
        Assert.True(R12Rec.IsPersonOnly(ex), $"{kind}/{source}: 403 person only, got {R12Rec.Show(ex)}");
        Assert.Equal(before, await F2.DvirCountAsync(fx, d.Org));
        await R12Rec.OneRefusalAsync(fx, d.Org, seq, dbKind, $"{kind}/{source} creates a DVIR");
    }

    public static TheoryData<string, string, string> NonPersonData()
    {
        var data = new TheoryData<string, string, string>();
        foreach (var (k, s, db) in R12Rec.NonPersons()) data.Add(k.ToString(), s, db);
        return data;
    }

    [Fact] // FLT-54-AC2 (guard): an Ai actor sets the bus flag, edits the owner and sets a disposal date on TRK-14 -> each 403 protected_attribute_person_only (or regulated_action_person_only for the dispose action, F1209 / F1239) and nothing changed
    public async Task FLT54_AC2_GivenAi_WhenEditingProtectedVehicleFields_ThenRefused()
    {
        var d = await F2.DvirWorldAsync(fx, "r5-54a2");
        var rv = await R4Assets.RowVersionAsync(d.Dana, d.T114);
        var calls = new (string Method, object Body)[]
        {
            ("SetPackFlagAsync", new { code = BusFlag, reason = "AI thinks it is a bus (QA)" }),
            ("DisposeAsync", new { disposalDate = RealDay(-1), disposalMethod = "Sold", reasonText = "AI decided", rowVersion = rv }),
        };
        foreach (var (method, body) in calls)
        {
            var ex = await R12Rec.InvokeAsync(d.Org, ActorKind.Ai, Guid.CreateVersion7(), "ai", "AssetService", method, body, [d.T114]);
            Assert.True(ex is CodedException { Status: 403 } ce && (ce.Code == AttributePersonOnly || ce.Code == ActionPersonOnly), $"AI {method}: 403 person only, got {R12Rec.Show(ex)}");
        }

        Assert.Equal("in_service", await AssetColumnAsync(fx, d.Org, d.T114, "status"));
        Assert.Equal("Alpha Freight LLC", await AttrValueAsync(d.Dana, d.T114, OwnerName));
    }

    [Fact] // FLT-54-AC2 (red where a sign by AI reaches a code other than regulated_action_person_only): an Ai actor signs slot 1 of a drafted periodic_inspection_report -> 403 regulated_action_person_only and the record stays unsigned
    public async Task FLT54_AC2_GivenAi_WhenSigningPeriodicReport_ThenPersonOnly()
    {
        var pi = await F3.InspectionWorldAsync(fx, "r5-54a2s", At(3, 1, 8));
        var report = await F3.ReportAsync(pi.Luis.Client, pi.North, pi.Trk101, F3.ReportFields(pi.Luis.Id, Date(3, 1), pi.Trk101), "PIR-AI");
        await F3.ComponentsAsync(pi.Luis.Client, report, F3.FourPass);
        var ex = await R12Rec.InvokeAsync(pi.Org, ActorKind.Ai, Guid.CreateVersion7(), "ai", "RecordSignatureService", "SignAsync",
            new { slotNo = 1, recordVersion = 1, password = fx.Password }, [report]);
        Assert.True(R12Rec.IsPersonOnly(ex), "AI signs the periodic report: " + R12Rec.Show(ex));
        Assert.Equal(0L, await F3.SignaturesAsync(fx, pi.Org, report));
    }

    [Fact] // FLT-54-AC3 (deviation SA-57, guard): the defect class is the group a person picks: a driver's defect without a group code is refused naming groupCode and nothing is stored; with the group "service_brakes" the defect saves review first, entered by the driver
    public async Task FLT54_AC3_GivenDefectWithoutGroup_WhenPosted_ThenRefusedNamingGroup()
    {
        var d = await F2.DvirWorldAsync(fx, "r5-54a3");
        var res = await F2.PostAsync(d.Jamal.Client, F2.DvirBody(d.T114, Now, [new F2.Df("", "Brake chamber", "air leak at the chamber")], d.Jamal.Pin));
        Assert.True((int)res.StatusCode is 400 or 422, $"no group: refused, got {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
        Assert.Contains("group", (await res.Content.ReadAsStringAsync()).ToLowerInvariant(), StringComparison.Ordinal);
        Assert.Equal(0L, await F2.DvirCountAsync(fx, d.Org, d.T114));
        var ok = F2.IdOf(await F2.DefectReportAsync(d.Jamal, d.T114, F2.BrakeLeak));
        var row = Assert.Single(await F2.DefectRowsAsync(fx, d.Org, ok));
        Assert.Equal("true", row.Split('|')[3]);
        Assert.Contains(d.Jamal.Id.ToString(), (await F2.RecordRowAsync(fx, d.Org, ok)).Split('|')[3], StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // FLT-54-AC5 (guard): a Bravo user with pack_records.sign certifies Alpha's DVIR -> the unknown-id 404 body and no refusal row in Alpha; an Alpha person without Depot North gets the same 404
    public async Task FLT54_AC5_GivenBravoAndOutOfSite_WhenCertifying_ThenUnknownIdAndNoRefusal()
    {
        var c = await DefectReportAsync("a5");
        var b = await F2.BravoFleetAsync(fx, c.D.W, "54a5");
        var before = await ActionCountAsync(fx, c.D.Org, RegulatedRefused);
        await F2.SameNotFoundAsync(() => F2.CertifyAsync(b.AdminA, Guid.CreateVersion7(), F2.CertBody("certified", c.Defects, "x")),
            () => F2.CertifyAsync(b.AdminA, c.Report, F2.CertBody("certified", c.Defects, "Brake chamber replaced")), "Bravo certifies Alpha's DVIR");
        // Run 13 R5 test set-up fix (H20, disclosed): the out-of-site certifier holds pack_records.sign at Depot South (the route needs the verb
        // somewhere, else it answers 403 before the record is looked up); at Depot North he holds nothing, so the record is the unknown 404
        var southOnly = await F2.CertifierAsync(fx, c.D.W, "Sid", [c.D.South], [], "pack_records.sign");
        Assert.True(Is404(await F2.CertifyAsync(southOnly.Client, c.Report, F2.CertBody("certified", c.Defects, "Brake chamber replaced"))), "out-of-site certifier: 404");
        Assert.Equal(before, await ActionCountAsync(fx, c.D.Org, RegulatedRefused));
        Assert.Equal(0L, await F2.CertCountAsync(fx, c.D.Org));
    }

    [Fact] // FLT-54-AC6 (red where the refusal row is written in its own unit and a failed insert is swallowed): with the records.regulatedaction.refused insert forced to fail, an Ai certify does NOT come back as a clean 403 (the whole call fails) and no refusal row exists
    public async Task FLT54_AC6_GivenAuditInsertFails_WhenAiCertifies_ThenCallFails()
    {
        var c = await DefectReportAsync("a6");
        var ex = await R9Calc.WithAuditRefusedAsync(fx, c.D.Org, RegulatedRefused, () =>
            R12Rec.InvokeAsync(c.D.Org, ActorKind.Ai, Guid.CreateVersion7(), "ai", "FleetDriverService", "CertifyAsync", CertifyRequest(c.Defects), [c.Report]));
        // a person-only refusal raised before any refusal row is written (another 403 code) is also a red: the AC needs the row in the same transaction
        Assert.True(ex is not null && ex is not CodedException { Status: 403 }, "the refusal without its audit row is not a clean 403: " + R12Rec.Show(ex));
        Assert.Equal(0L, await RegulatedRefusalsAsync(fx, c.D.Org, "ai"));
        Assert.Equal(0L, await F2.CertCountAsync(fx, c.D.Org));
    }
}
