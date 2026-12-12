using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run2;
using Wrenchwell.Tests.Integration.Run4;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run14.R14R6;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run14;

/// <summary>
/// Run 14 R6 review fixes (QA H27, red first; the Orchestrator's R6 review items relayed by the Developer). One test per item, named
/// FIX_R6_&lt;n&gt;_..., test code only. A SUSPENDED status is made by set-up SQL on app.qualification (never asserted; M246 admits it), because
/// the readers under test read the stored status and the Run 12 and Run 4 worlds run on fixed 2027 instants that the history table's DB-clock
/// not_future check would refuse through the suspend route. Seams beyond R14R6: (X1) GET /pack-records/{id}/eligible-inspectors lists no person
/// whose only inspector qualification is suspended; (X2) a custody check-out by a holder whose only required qualification is suspended is
/// refused 409 qualification_warning without a reason (as for an expired one); (X3) a suspended qualification cannot become the primary craft
/// (422 primaryQualificationId) and gives no craft capacity; (X4) GET /work-orders/{id}/qualification-requirements answers ONE item for an
/// any-of group naming every member type; (X5) the stamper's "certified" means a type the refrigerant requirement rows name (never any type
/// some other requirement of the organization names). Not observable (reported, no test): MismatchAsync's per-subject counting needs a shipped
/// pressure class (REF-62 AC3 owed) to put two flags with one group code on one appliance.
/// </summary>
public sealed class RefrigerantReviewFixR6Tests(TestDatabase fx)
{
    private Task Suspend(Guid qualification) =>
        fx.SuperExecWithoutTriggersAsync("UPDATE app.qualification SET status = 'suspended' WHERE id = @q", ("q", qualification));

    // ------------------------------------------------------------------------------------------- R6-1 readers

    [Fact] // R6-1 (X1, Retention InspectionEligibility.QualifiedAsync): Bao's inspector qualification suspended: Bao is no longer an eligible inspector
    public async Task FIX_R6_1a_GivenSuspendedInspector_WhenEligibleRead_ThenNotListed()
    {
        var w = await R12Insp.WorldAsync(fx, "fx61a");
        var rec = await R12Insp.RecordAsync(w, R12Insp.Chi(2027, 2, 10, 13, 30));
        var before = R9Calc.Items(await R9Calc.OkAsync(await w.Bao.Client.GetAsync(R12Insp.EligiblePath(rec)), "eligible before")).Select(i => R9Calc.G(i, "userId")).ToList();
        Assert.Contains(w.Bao.Id, before); // set-up premise
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.qualification SET status = 'suspended' WHERE user_id = @u AND status = 'valid'", ("u", w.Bao.Id));
        var after = R9Calc.Items(await R9Calc.OkAsync(await w.Bao.Client.GetAsync(R12Insp.EligiblePath(rec)), "eligible after")).Select(i => R9Calc.G(i, "userId")).ToList();
        Assert.DoesNotContain(w.Bao.Id, after);
    }

    [Fact] // R6-1 (X2, Assets Custody.QualificationWarningAsync): Luc's current truck operator qualification suspended: the check-out without a reason is 409 qualification_warning (a suspended one is not held)
    public async Task FIX_R6_1b_GivenSuspendedOperator_WhenCheckingOut_ThenWarned()
    {
        var e = await R12Eq.WorldAsync(fx, "fx61b", R12Insp.Chi(2027, 2, 1, 9));
        var type = await R12Eq.QualTypeAsync(fx, e.Org, R12Eq.TruckOperator);
        var luc = await R4P.PersonAsync(fx, e.X, "Luc", [e.Site], "assets.view", "custody.view", "custody.create", "checklists.execute");
        await fx.MakePortableAsync(e.Org, e.Truck);
        var truck = await R12Eq.AssetAsync(fx, e, e.Truck, "Truck T-014", "T014");
        var q = await R12Eq.HoldsAsync(e.X.AdminA, luc.Id, type, "2026-03-01", "2029-02-28", evaluated: "2026-03-01");
        await Suspend(q);
        Now = R12Insp.Chi(2027, 3, 15, 7);
        await R9Calc.RefusedAsync(await R12Eq.CheckOutAsync(luc.Client, truck, luc.Id, null), 409, R12Eq.QualificationWarning, null, "check-out by a suspended operator without a reason");
    }

    [Fact] // R6-1 (X3, Scheduling PlanningCrafts): a suspended qualification cannot be set as the primary craft and gives no capacity under its craft
    public async Task FIX_R6_1c_GivenSuspendedCraft_WhenPrimarySetAndCapacityRead_ThenRefusedAndNotCounted()
    {
        var c = await R6a.CtxAsync(fx, "r4r6b-fx61c");
        var ana = await R6a.UserAsync(fx, c, "TEC", "ana", c.Site);
        await R6a.WorkingHoursOkAsync(c.Admin, ana.Id, c.Site, R6a.Today());
        var craft = await R6b.CraftAsync(c, ana.Id, "Electrician");
        await Suspend(craft.Qualification);
        var set = await R6b.SetPrimaryAsync(c.Admin, ana.Id, craft.Qualification);
        Assert.Equal(422, (int)set.StatusCode);
        Assert.Contains("primaryQualificationId", await set.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        var tue = R6a.NextWeekday(R6a.Today().AddDays(7), DayOfWeek.Tuesday);
        var board = await R6a.BoardOkAsync(c.Admin, "week", tue, "people", c.Site);
        var entry = R6b.CraftEntry(board, craft.Name, craft.Type);
        if (entry is not null)
        {
            var cell = R6a.CapacityOn(board, entry, tue);
            Assert.True(cell is null || R6a.Hours(cell, "availableHours") == 0m, $"a suspended craft carries no capacity: {entry.ToJsonString()}");
        }
    }

    // ------------------------------------------------------------------------------------------- R6-3 requirement list

    [Fact] // R6-3 (X4): the requirements of WO-3301 (template ref_leak_inspection, group ref_any_certification) are ONE item for the group naming Types I, II, III and Universal, not four
    public async Task FIX_R6_3_GivenAnyOfGroup_WhenRequirementsRead_ThenOneItemWithMembers()
    {
        var c = await R14R4.ChainWorldAsync(fx, "6fx63");
        var wo = await LeakOrderAsync(c.L.Dana, c.Record);
        var j = await R9Calc.OkAsync(await c.L.Dana.GetAsync($"{R14.V1}/work-orders/{wo}/qualification-requirements"), "GET the order's requirements");
        var items = R9Calc.Items(j).Where(i => i.ToJsonString().Contains("Refrigerant technician", StringComparison.Ordinal)).ToList();
        Assert.True(items.Count == 1, $"one requirement for the any-of group, found {items.Count}: {j.ToJsonString()}");
        foreach (var t in new[] { TypeI, TypeII, TypeIII, Universal }) Assert.Contains(t, items[0].ToJsonString(), StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------------------------------- R6-2 stamper role

    [Fact] // R6-2 (X5): a person holding only a forklift qualification (named by another requirement of the organization, not by the refrigerant rows) posts a transaction: the stamp role is not certified and the flag is no_certification
    public async Task FIX_R6_2_GivenOnlyUnrelatedType_WhenPosting_ThenNotCertified()
    {
        var l = await R14R2.LeakWorldAsync(fx, "6fx62");
        var fork = await R4P.QualTypeAsync(l.Dana, "Forklift operator " + R9Calc.Hex(4));
        var eqClass = Guid.Parse(await fx.AsAppAsync(l.Org, c => Sql.ScalarAsync<string>(c, "SELECT asset_class_id::text FROM app.asset WHERE id = (SELECT parent_asset_id FROM app.asset WHERE id = @a)", ("a", l.A))));
        await R4P.ReqOkAsync(l.Dana, R4P.ReqBody("asset_class", eqClass, null, fork, reason: "Forklift work on the equipment (QA)"), "an unrelated requirement");
        var tech = await TechAsync(fx, l.W, "Fred");
        await R9Calc.OkAsync(await AddCertAsync(l.Dana, tech.Id, CertBody(fork, "FL-1", R14.Date(1, 5, -1))), "Fred holds the forklift type");
        var tx = R14.TxId(await R12Rec.CreatedAsync(await PostStampedAsync(tech.Client, StampedBody(l, R14R2.T(R14.Date(4, 12), 10), tech.Id)), "Fred posts"));
        var (p, _, flags) = await TxStampAsync(fx, l.Org, tx);
        Assert.NotEqual("certified", R9Calc.S(p, "role"));
        Assert.Contains(NoCert, flags, StringComparison.Ordinal);
    }

    [Fact] // R6 fix-delta finding 2 (2b): with every live requirement row of the organization retired (set-up SQL, never asserted), a performer holding an ACTIVE apprentice type of the pack is stamped role apprentice with apprentice_no_supervisor (no supervisor named), never none/certification_scope_unknown; a performer holding nothing relevant is role none with certification_scope_unknown
    public async Task FIX_R6_2b_GivenNoLiveRequirementRows_WhenApprenticeAndNobodyPost_ThenApprenticeAndScopeUnknown()
    {
        const string ScopeUnknown = "certification_scope_unknown";
        var l = await R14R2.LeakWorldAsync(fx, "6fx62b");
        var hannah = await HannahAsync(fx, l.W);
        var tom = await TechAsync(fx, l.W, "TomK");
        await CertOkAsync(fx, l.Org, hannah.Client, tom.Id, Apprentice, null, R14.Date(1, 5, -1));
        var marcus = await TechAsync(fx, l.W, "MarcusO");
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.qualification_requirement SET retired_at = now(), retired_by = created_by, retire_reason = 'QA set-up: no live rows' WHERE org_id = @o AND retired_at IS NULL", ("o", l.Org));
        Assert.Equal(0L, await fx.CountAsync(l.Org, "SELECT count(*) FROM app.qualification_requirement WHERE retired_at IS NULL")); // set-up premise
        var t1 = R14.TxId(await R12Rec.CreatedAsync(await PostStampedAsync(tom.Client, StampedBody(l, R14R2.T(R14.Date(4, 12), 10), tom.Id)), "Tom posts"));
        var (p1, _, f1) = await TxStampAsync(fx, l.Org, t1);
        Assert.True(R9Calc.S(p1, "role") == "apprentice", $"the apprentice is stamped apprentice: {p1?.ToJsonString()} flags {f1}");
        Assert.Contains(NoSupervisor, f1, StringComparison.Ordinal);
        Assert.DoesNotContain(ScopeUnknown, f1, StringComparison.Ordinal);
        var t2 = R14.TxId(await R12Rec.CreatedAsync(await PostStampedAsync(marcus.Client, StampedBody(l, R14R2.T(R14.Date(4, 12), 11), marcus.Id)), "Marcus posts"));
        var (p2, _, f2) = await TxStampAsync(fx, l.Org, t2);
        Assert.Equal("none", R9Calc.S(p2, "role"));
        Assert.Contains(ScopeUnknown, f2, StringComparison.Ordinal);
    }

    [Fact] // R6 fix-delta (2c): a technician holding an active Type II (a type the refrigerant pack requires) records a cylinder receive event (no record type, no appliance): the event's stamp names the pack through the posting service, role certified, no certification_scope_unknown
    public async Task FIX_R6_2c_GivenCertifiedTech_WhenCylinderEventRecorded_ThenCertifiedStamp()
    {
        var l = await R14R2.LeakWorldAsync(fx, "6fx62c");
        var hannah = await HannahAsync(fx, l.W);
        var dana = await TechAsync(fx, l.W, "DanaW");
        await CertOkAsync(fx, l.Org, hannah.Client, dana.Id, TypeII, "T2-00417", R14.Date(2, 3, -2));
        var cyl = await R14R2.CylinderOkAsync(l.Dana, l.W.Plant1, "CYL-" + R9Calc.Hex(4).ToUpperInvariant(), l.Type);
        var ev = await R14R2.EventOkAsync(dana.Client, cyl, R14R2.EventBody("receive", R14R2.T(R14.Date(4, 12), 10), quantity: "25.0000", supplier: "Gulf Refrigerants", invoice: "INV-7731"),
            "Dana records the receipt");
        var row = await fx.AsAppAsync(l.Org, c => Sql.ScalarAsync<string>(c,
            "SELECT coalesce((SELECT coalesce(j->>'performer_cert', '') || E'\u001f' || coalesce(j->>'stamp_flags', '') FROM (SELECT to_jsonb(e) j FROM app.refrigerant_cylinder_event e WHERE e.id = @e) x), '')", ("e", ev)));
        var parts = row.Split('\u001f');
        var stamp = StampOf(parts[0]);
        Assert.True(R9Calc.S(stamp, "role") == "certified", $"the cylinder event stamp is certified: {parts[0]} flags {parts.ElementAtOrDefault(1)}");
        Assert.DoesNotContain("certification_scope_unknown", row, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------------------------------- nit: concurrent update and suspend

    [Fact] // nit: a PUT of the certificate number and a suspend of the same qualification at the same moment: at least one wins, a loser is 409, and the stored row never shows a suspend answer with a valid status (the status is re-read under the row lock)
    public async Task FIX_R6_N1_GivenConcurrentUpdateAndSuspend_WhenSent_ThenConsistent()
    {
        var w = await R14.WorldAsync(fx, "6fxn1", R14R2.T(R14.Date(6, 10), 9));
        var hannah = await HannahAsync(fx, w);
        var dana = await TechAsync(fx, w, "DanaW");
        var q = await CertOkAsync(fx, w.Org, hannah.Client, dana.Id, TypeII, "T2-00417", R14.Date(2, 3, -2));
        var view = await R4P.QualAsync(hannah.Client, q);
        var body = CertBody(await RefTypeAsync(fx, w.Org, TypeII), "T2-00999", R14.Date(2, 3, -2));
        body["rowVersion"] = (int)view["rowVersion"]!;
        var both = await Task.WhenAll(hannah.Client.PutAsync(QualPath(q), body), SuspendAsync(hannah.Client, q, R14.Date(6, 9), "Program notice received"));
        var (put, suspend) = (both[0], both[1]);
        Assert.True(put.IsSuccessStatusCode || suspend.IsSuccessStatusCode, $"one wins: PUT {(int)put.StatusCode}, suspend {(int)suspend.StatusCode}");
        // Disclosed alignment (QA H27, Developer relay; a 10-run race loop in dev14_fix, 1 x PUT 412, 9 x suspend 422): when the PUT wins it writes an
        // 'updated' history row effective the holder's today (10 Jun), so the suspend effective 9 Jun is refused by the F1452 history date order,
        // 422 effective_on_before_history, a correct refusal; any other 422 still fails
        foreach (var r in both.Where(r => !r.IsSuccessStatusCode))
        {
            var text = await r.Content.ReadAsStringAsync();
            Assert.True(r.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.PreconditionFailed
                        || ((int)r.StatusCode == 422 && ReferenceEquals(r, suspend) && text.Contains("\"effective_on_before_history\"", StringComparison.Ordinal)),
                $"the loser is 409, 412 (stale row version of the PUT) or the suspend's 422 effective_on_before_history: {(int)r.StatusCode} {text}");
        }
        var status = await QualStatusDbAsync(fx, w.Org, q);
        if (suspend.IsSuccessStatusCode) Assert.Equal("suspended", status);
        var number = await fx.AsAppAsync(w.Org, c => Sql.ScalarAsync<string>(c, "SELECT coalesce(certificate_number, '') FROM app.qualification WHERE id = @q", ("q", q)));
        if (put.IsSuccessStatusCode) Assert.Equal("T2-00999", number);
        var last = (await HistoryDbAsync(fx, w.Org, q)).Last().Split('|');
        Assert.Equal(status == "suspended" ? "suspended" : "valid", last[1]); // the newest history row agrees with the stored status
    }
}
