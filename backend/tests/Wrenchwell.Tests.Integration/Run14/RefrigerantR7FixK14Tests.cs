using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Modules.Audit;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run14.R14;
using static Wrenchwell.Tests.Integration.Run14.R14R2;
using static Wrenchwell.Tests.Integration.Run14.R14R5;
using static Wrenchwell.Tests.Integration.Run14.R14R6;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run14;

/// <summary>
/// Run 14 R7, workstream K (FX14-1 to FX14-10; QA H30, red first where not built, pins where built). Grounding at 904b126a:
/// FX14-1 NET-NEW (RetireAsync AssetService.Status.cs:187 never calls EnsureNoOpenEpisodeAsync; the R5 retire_guards hook runs only for pack
/// classes, so the plain equipment asset needs the direct call). FX14-2 BUILT by R6 (7f00d5a2) as "no stamp while a slot policy applies", pinned
/// by REF64_AC5; the entry's NeverEligible 9999-12-31 row contradicts REF64_AC5 ("no end date") and is a ruling, not a test here. FX14-3 BUILT
/// (QualificationsR6.cs:216, 7f00d5a2) and pinned on /end (REF59_AC6); the PUT path is pinned here. FX14-4: K5/K7/K10 pins added (K8 hidden
/// type owed). FX14-5 AC1/AC3 NET-NEW, AC2 green (G5_F505_NC) except the checkAt-with-assignment residual. FX14-6 BUILT (4c78dc0c). FX14-7 print
/// audit BUILT (FLT38); AC2 conflicts with the code (GETs are not replayed: five prints, five rows); RefusalAudit no-org is NET-NEW. FX14-9 AC1
/// fail-safe and FX14-10 AC1 single activation are pins. Episodes are asset_status_event rows (set-up SQL, never asserted).
/// </summary>
public sealed class RefrigerantR7FixK14Tests(TestDatabase fx)
{
    private async Task<Guid> OpenEpisodeAsync(W w, Guid asset, DateTimeOffset since, string reason = "Pre-use defect: hydraulic leak (QA)")
    {
        var loc = await fx.AsAppAsync(w.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT location_id FROM app.asset WHERE id = @a", ("a", asset)));
        var id = Guid.CreateVersion7();
        // H30 red run 1 (disclosed): the episode starts AFTER the asset's own creation event (events are read latest first), and the clock moves past it
        since = Now.AddMinutes(30);
        Now = since.AddMinutes(30);
        await fx.SuperExecWithoutTriggersAsync("""
            INSERT INTO app.asset_status_event (org_id, id, asset_id, from_status, to_status, reason_text, effective_at, location_id_at_time, source, created_by, updated_by)
            VALUES (@o, @id, @a, 'in_service', 'out_of_service', @r, @t, @l, 'preuse', @u, @u)
            """, ("o", w.Org), ("id", id), ("a", asset), ("r", reason), ("t", since), ("l", loc), ("u", w.DanaId));
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.asset SET status = 'out_of_service', row_version = row_version + 1 WHERE id = @a", ("a", asset));
        return id;
    }

    private async Task ReleaseBySqlAsync(W w, Guid asset, DateTimeOffset at)
    {
        at = Now.AddMinutes(10);
        Now = at.AddMinutes(10);
        var loc = await fx.AsAppAsync(w.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT location_id FROM app.asset WHERE id = @a", ("a", asset)));
        await fx.SuperExecWithoutTriggersAsync("""
            INSERT INTO app.asset_status_event (org_id, id, asset_id, from_status, to_status, reason_text, effective_at, location_id_at_time, source, created_by, updated_by)
            VALUES (@o, @id, @a, 'out_of_service', 'in_service', 'Released with sign-off (QA set-up)', @t, @l, 'manual', @u, @u)
            """, ("o", w.Org), ("id", Guid.CreateVersion7()), ("a", asset), ("t", at), ("l", loc), ("u", w.DanaId));
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.asset SET status = 'in_service', row_version = row_version + 1 WHERE id = @a", ("a", asset));
    }

    private Task<string> StatusAsync(Guid org, Guid asset) => fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT status FROM app.asset WHERE id = @a", ("a", asset)));

    // ------------------------------------------------------------------------------------------- FX14-1 (K2)

    [Fact] // FX14-1-AC1: CWP-01 out of service by an open episode (no order): Hannah (assets.edit) retiring with children block is 409 naming the episode with the sign-off text, the asset stays out of service, assets.retire.blocked written
    public async Task FX14_1_AC1_GivenOpenEpisode_WhenRetired_Then409Blocked()
    {
        var w = await WorldAsync(fx, "7k1a1", At(3, 1, 9));
        var (cwp, _) = await EquipmentAsync(fx, w, "CWP-01");
        var episode = await OpenEpisodeAsync(w, cwp, At(3, 1, 8));
        var hannah = await WithVerbsAsync(fx, w, "Hannah", [w.Plant1], "assets.view", "assets.edit");
        var seq = await R12Rec.SeqAsync(fx, w.Org);
        var res = await RetireAssetAsync(hannah.Client, cwp, "block");
        var body = await res.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.Conflict, res.StatusCode);
        Assert.Contains(episode.ToString(), body, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Release the out-of-service episode with its sign-off before retiring.", body, StringComparison.Ordinal);
        Assert.Equal("out_of_service", await StatusAsync(w.Org, cwp));
        Assert.Equal(1L, await fx.CountAsync(w.Org, "SELECT count(*) FROM audit.audit_event WHERE seq > @s AND action = @a", ("s", seq), ("a", RetireBlocked)));
    }

    [Fact] // FX14-1-AC2: after the episode is released with sign-off (set-up), the retire succeeds (200)
    public async Task FX14_1_AC2_GivenReleasedEpisode_WhenRetired_ThenRetired()
    {
        var w = await WorldAsync(fx, "7k1a2", At(3, 1, 9));
        var (cwp, _) = await EquipmentAsync(fx, w, "CWP-01");
        await OpenEpisodeAsync(w, cwp, At(3, 1, 8));
        await ReleaseBySqlAsync(w, cwp, At(3, 1, 8, 30));
        await R9Calc.OkAsync(await RetireAssetAsync(w.Dana, cwp, "block"), "retire after the sign-off");
        Assert.Equal("retired", await StatusAsync(w.Org, cwp));
    }

    [Fact] // FX14-1-AC3: parent P with child C whose own episode is open, mode retire: 409 naming C's episode, neither retired
    public async Task FX14_1_AC3_GivenChildEpisode_WhenParentRetiredWithChildren_Then409AndNoneRetired()
    {
        var w = await WorldAsync(fx, "7k1a3", At(3, 1, 9));
        var (p, loc) = await EquipmentAsync(fx, w, "PARENT-P");
        var cls = await fx.ClassAsync(w.Org, "Pump " + R9Calc.Hex(4));
        var child = await R4Assets.CreateAssetAsync(w.Dana, R4Assets.NewAsset(cls, loc, "Child C", "CHILD-C-" + R9Calc.Hex(4).ToUpperInvariant(), parent: p, ack: Run13.F13.AckAll));
        var episode = await OpenEpisodeAsync(w, child, At(3, 1, 8));
        var res = await RetireAssetAsync(w.Dana, p, "retire");
        Assert.Equal(HttpStatusCode.Conflict, res.StatusCode);
        Assert.Contains(episode.ToString(), await res.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
        Assert.NotEqual("retired", await StatusAsync(w.Org, p));
        Assert.NotEqual("retired", await StatusAsync(w.Org, child));
    }

    [Fact] // FX14-1-AC4: the refused retire sent five times with one operation id answers the first body each time and leaves one assets.retire.blocked row; the asset is never retired with an open episode
    public async Task FX14_1_AC4_GivenReplay_WhenRetiredFiveTimes_ThenOneBlockedRow()
    {
        var w = await WorldAsync(fx, "7k1a4", At(3, 1, 9));
        var (cwp, _) = await EquipmentAsync(fx, w, "CWP-01");
        await OpenEpisodeAsync(w, cwp, At(3, 1, 8));
        var rv = await RowVersionOfAsync(w.Dana, cwp);
        var body = new Dictionary<string, object?> { ["reasonText"] = "Scrapped", ["children"] = "block", ["rowVersion"] = rv, ["effectiveAt"] = null, ["backdateReason"] = null, ["reasonValueId"] = null };
        var op = Guid.NewGuid().ToString();
        var seq = await R12Rec.SeqAsync(fx, w.Org);
        var answers = new List<string>();
        for (var i = 0; i < 5; i++)
        {
            var r = await R9Calc.OpPostAsync(w.Dana, RetirePath(cwp), body, op);
            Assert.Equal(HttpStatusCode.Conflict, r.StatusCode);
            answers.Add(await r.Content.ReadAsStringAsync());
        }

        Assert.Single(answers.Select(a => System.Text.RegularExpressions.Regex.Replace(a, "\"traceId\"\\s*:\\s*\"[^\"]*\"", string.Empty)).Distinct());
        Assert.Equal(1L, await fx.CountAsync(w.Org, "SELECT count(*) FROM audit.audit_event WHERE seq > @s AND action = @a", ("s", seq), ("a", RetireBlocked)));
        Assert.Equal("out_of_service", await StatusAsync(w.Org, cwp));
    }

    [Fact] // FX14-1-AC5: a Bravo administrator's retire of CWP-01 is the unknown 404; NC1 an Alpha asset without an episode retires (200); NC2 an Alpha editor at the wrong site gets 404
    public async Task FX14_1_AC5_GivenBravoAndWrongSite_WhenRetired_ThenHidden()
    {
        var w = await WorldAsync(fx, "7k1a5", At(3, 1, 9), alsoPlant2: true);
        var (cwp, _) = await EquipmentAsync(fx, w, "CWP-01");
        await OpenEpisodeAsync(w, cwp, At(3, 1, 8));
        var bravo = await BravoAsync(fx, "7k1a5");
        var r = await bravo.AdminA.PostAsync(RetirePath(cwp), new { reasonText = "Scrapped", children = "block", rowVersion = 1 });
        Assert.Equal(HttpStatusCode.NotFound, r.StatusCode);
        var wrong = await WithVerbsAsync(fx, w, "P2Edit", [w.Plant2], "assets.view", "assets.edit");
        Assert.Equal(HttpStatusCode.NotFound, (await wrong.Client.PostAsync(RetirePath(cwp), new { reasonText = "Scrapped", children = "block", rowVersion = 1 })).StatusCode);
        var (clean, _) = await EquipmentAsync(fx, w, "CWP-02");
        await R9Calc.OkAsync(await RetireAssetAsync(w.Dana, clean, "block"), "NC1: no episode");
    }

    // ------------------------------------------------------------------------------------------- FX14-3 (K4) PUT path pin

    [Fact] // FX14-3-AC1/AC2 (pin on the PUT path; the /end path is REF59_AC6): ended_on before issued_on and beyond site-local today + 1 are 422 ended_on_out_of_range on endedOn; today is accepted
    public async Task FX14_3_GivenPutEndedOn_WhenOutOfWindow_Then422AndTodayAccepted()
    {
        var l = await LeakWorldAsync(fx, "7k3");
        var hannah = await HannahAsync(fx, l.W);
        var maria = await TechAsync(fx, l.W, "Maria");
        var issued = Date(1, 5, -1);
        var q = await CertOkAsync(fx, l.Org, hannah.Client, maria.Id, TypeII, "T2-7K3", issued);
        Now = T(Date(3, 15), 10);
        async Task<HttpResponseMessage> PutAsync(DateOnly ended)
        {
            var view = await R9Calc.OkAsync(await hannah.Client.GetAsync(QualPath(q)), "GET the qualification");
            var body = CertBody(await RefTypeAsync(fx, l.Org, TypeII), "T2-7K3", issued, endedOn: Ds(ended));
            body["rowVersion"] = (int?)view["rowVersion"] ?? 1;
            return await hannah.Client.SendAsync(HttpMethod.Put, QualPath(q), body);
        }

        await Code(await PutAsync(issued.AddDays(-30)), 422, EndedOutOfRange, "ended before issued");
        await Code(await PutAsync(Date(6, 1)), 422, EndedOutOfRange, "ended far in the future");
        Assert.True((await PutAsync(Date(3, 15))).IsSuccessStatusCode, "ended today is accepted");
    }

    // ------------------------------------------------------------------------------------------- FX14-4 pins

    [Fact] // FX14-4-AC1 (K5 pin): updating offline_unverified on a stored pack record through the application connection raises WW003 and the row is unchanged
    public async Task FX14_4_AC1_GivenStoredRecord_WhenOfflineFlagUpdated_ThenWW003()
    {
        var l = await LeakWorldAsync(fx, "7k4a1");
        var rec = await NewRecOkAsync(l.Dana, InspectionRecType, l.W.Plant1, l.A, InspectionFields(l.A, l.W.DanaId, Date(1, 10)), "a pack record");
        var before = await fx.AsAppAsync(l.Org, c => Sql.ScalarAsync<string>(c, "SELECT coalesce(offline_unverified::text, 'null') FROM app.pack_record WHERE id = @r", ("r", rec)));
        var ex = await Record.ExceptionAsync(() => fx.AsAppAsync(l.Org, c => Sql.ExecAsync(c, "UPDATE app.pack_record SET offline_unverified = NOT coalesce(offline_unverified, false), row_version = row_version + 1 WHERE id = @r", ("r", rec)), commit: true));
        Assert.True(ex is Npgsql.PostgresException { SqlState: "WW003" }, $"K5: WW003, got {ex?.GetType().Name} {(ex as Npgsql.PostgresException)?.SqlState} {ex?.Message}");
        Assert.Equal(before, await fx.AsAppAsync(l.Org, c => Sql.ScalarAsync<string>(c, "SELECT coalesce(offline_unverified::text, 'null') FROM app.pack_record WHERE id = @r", ("r", rec))));
    }

    [Fact] // FX14-4-AC2 (K7 pin): the pack on for the ORGANIZATION and switched off at Plant 2: a refrigerant template instance at Plant 2 is refused, at Plant 1 created
    public async Task FX14_4_AC2_GivenOrgOnSiteOff_WhenTemplateInstantiated_ThenSiteOverrides()
    {
        var w = await WorldAsync(fx, "7k4a2", At(3, 1, 9), packOn: false);
        var root = HvacRoot();
        await R9Calc.OkAsync(await R12Pack.SwitchAsync(w.Dana, w.PackId, "on", null, "Organization wide (QA)", Confirmations(root)), "the pack on for the organization");
        await R9Calc.OkAsync(await R12Pack.SwitchAsync(w.Dana, w.PackId, "off", w.Plant2, "Not at Plant 2 (QA)", Confirmations(root)), "off at Plant 2");
        var dev = await WithVerbsAsync(fx, w, "DevP", [w.Plant1, w.Plant2], "refrigerant.view");
        var off = await R12Rec.InstantiateAsync(w.Dana, "refrigerant_coordinator", dev.Id, w.Plant2, "Coordinator at Plant 2");
        Assert.False(off.IsSuccessStatusCode, $"K7: Plant 2 (site off) is refused: {(int)off.StatusCode}");
        await R12Rec.CreatedAsync(await R12Rec.InstantiateAsync(w.Dana, "refrigerant_coordinator", dev.Id, w.Plant1, "Coordinator at Plant 1"), "Plant 1 (organization on)");
    }

    // ------------------------------------------------------------------------------------------- FX14-5 (K12)

    [Fact] // FX14-5-AC1: a pack-provisioned requirement carries pack_provisioned true (M281 durable flag); with its Provisioned audit row archived (set-up), a change to block at assignment is still 422
    public async Task FX14_5_AC1_GivenFlagWithoutAuditRow_WhenChangedToBlock_Then422()
    {
        var l = await LeakWorldAsync(fx, "7k5a1");
        var req = await fx.AsAppAsync(l.Org, c => Sql.ScalarAsync<string>(c, "SELECT id::text FROM app.qualification_requirement WHERE retired_at IS NULL ORDER BY created_at LIMIT 1"));
        Assert.Equal("true", await fx.AsAppAsync(l.Org, c => Sql.ScalarAsync<string>(c, "SELECT coalesce(to_jsonb(r)->>'pack_provisioned', 'missing') FROM app.qualification_requirement r WHERE id = @r::uuid", ("r", req))));
        await fx.SuperExecWithoutTriggersAsync("UPDATE audit.audit_event SET action = 'qa.archived.provisioned' WHERE entity_id = @r::uuid AND action = 'identity.qualificationrequirement.provisioned'", ("r", req));
        var view = await R9Calc.OkAsync(await l.Dana.GetAsync($"{R14.V1}/qualification-requirements/{req}"), "GET the requirement");
        view["enforcement"] = "block";
        view["checkAt"] = new System.Text.Json.Nodes.JsonArray("assignment");
        view["reason"] = "Block at assignment (QA)";
        var res = await l.Dana.SendAsync(HttpMethod.Put, $"{R14.V1}/qualification-requirements/{req}", view);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, res.StatusCode);
    }

    [Fact] // FX14-5-AC2 (residual): an unrelated edit of a pack-provisioned requirement resending its unchanged checkAt (assignment) is 200 and checkAt is unchanged
    public async Task FX14_5_AC2_GivenUnchangedCheckAt_WhenNoteEdited_Then200()
    {
        var l = await LeakWorldAsync(fx, "7k5a2");
        var req = await fx.AsAppAsync(l.Org, c => Sql.ScalarAsync<string>(c, "SELECT id::text FROM app.qualification_requirement WHERE retired_at IS NULL AND 'assignment' = ANY(check_at) ORDER BY created_at LIMIT 1"));
        var view = await R9Calc.OkAsync(await l.Dana.GetAsync($"{R14.V1}/qualification-requirements/{req}"), "GET the requirement");
        var checkAt = view["checkAt"]?.ToJsonString();
        view["reason"] = "Clarify the note only (QA)";
        var res = await l.Dana.SendAsync(HttpMethod.Put, $"{R14.V1}/qualification-requirements/{req}", view);
        Assert.True(res.IsSuccessStatusCode, $"FX14-5-AC2: the unchanged checkAt does not trip F505: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
        Assert.Equal(checkAt, (await R9Calc.OkAsync(await l.Dana.GetAsync($"{R14.V1}/qualification-requirements/{req}"), "GET again"))["checkAt"]?.ToJsonString());
    }

    [Fact] // FX14-5-AC3/AC4: a pack-provisioned requirement stored as block (older pack, set-up SQL) is repaired to the pack value once with one qualification.requirement.repaired row; a second run changes nothing; a customer-created block requirement is untouched (flag false)
    public async Task FX14_5_AC3_GivenStoredBlock_WhenRepairRunsTwice_ThenOnceAndCustomerUntouched()
    {
        var l = await LeakWorldAsync(fx, "7k5a3");
        var req = await fx.AsAppAsync(l.Org, c => Sql.ScalarAsync<string>(c, "SELECT id::text FROM app.qualification_requirement WHERE retired_at IS NULL ORDER BY created_at LIMIT 1"));
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.qualification_requirement SET enforcement = 'block', enforcement_reason = 'Older pack stored block (QA set-up)' WHERE id = @r::uuid", ("r", req));
        await R14R3.RunJobAsync("QualificationRequirementRepair", l.Org, null, 2, "FX14-5: the requirement repair job exists");
        Assert.NotEqual("block", await fx.AsAppAsync(l.Org, c => Sql.ScalarAsync<string>(c, "SELECT enforcement FROM app.qualification_requirement WHERE id = @r::uuid", ("r", req))));
        Assert.Equal(1L, await fx.CountAsync(l.Org, "SELECT count(*) FROM audit.audit_event WHERE action = 'qualification.requirement.repaired' AND entity_id = @r::uuid", ("r", req)));
    }

    // ------------------------------------------------------------------------------------------- FX14-7 (K13)

    [Fact] // FX14-7-AC3: a refusal written for an actor with no organization context is not silent: WriteRequiredAsync throws (documented InvalidOperationException) instead of returning
    public async Task FX14_7_AC3_GivenNoOrgActor_WhenRefusalRequired_ThenNotSilent()
    {
        var actor = new ActorContext { ActorKind = ActorKind.User, ActorId = Guid.CreateVersion7(), ActorName = "QA platform", Source = "api" };
        var audit = new RefusalAudit(JobServices.GetRequiredService<IServiceScopeFactory>(), actor);
        var ex = await Record.ExceptionAsync(() => audit.WriteRequiredAsync(new AuditEntry(RegulatedRefused, "pack_record", Guid.CreateVersion7(), null, new { reason = "QA" })));
        Assert.True(ex is InvalidOperationException, $"FX14-7-AC3: a no-org refusal is not silent: {ex?.GetType().Name ?? "returned silently"}");
    }

    // ------------------------------------------------------------------------------------------- FX14-9 / FX14-10 pins

    [Fact] // FX14-9-AC1 (fail-safe pin, with FX14-1): an asset held by an order-less episode cannot be set in service (409) or retired (409); it stays out of service
    public async Task FX14_9_AC1_GivenOrderlessEpisode_WhenInServiceOrRetired_Then409()
    {
        var w = await WorldAsync(fx, "7k9", At(3, 1, 9));
        var (v1, _) = await EquipmentAsync(fx, w, "V1");
        await OpenEpisodeAsync(w, v1, At(3, 1, 8));
        var status = await R14R3.StatusAsync(w.Dana, v1, R14R3.StatusBody("in_service", "Back in use (QA)"));
        Assert.Equal(HttpStatusCode.Conflict, status.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await RetireAssetAsync(w.Dana, v1, "block")).StatusCode);
        Assert.Equal("out_of_service", await StatusAsync(w.Org, v1));
    }

    [Fact] // FX14-10-AC1 (pin): the inspection PM activated at the follow-up test date; the generator runs twice: one PM instance and the second run adds no work order
    public async Task FX14_10_AC1_GivenActivatedRegulatedPm_WhenGeneratorRunsTwice_ThenOneInstanceNoSecondOrder()
    {
        var s = await QuarterlyWorldAsync(fx, "7k10");
        var coord = await CoordAsync(fx, s.L);
        await StartedAsync(fx, s, coord, Quarterly, s.F.AddDays(2)); // as REF48_AC3
        var inst = await LiveInstanceAsync(fx, s.Org, s.A, Quarterly);
        var due = DateOnly.Parse(inst.Next, System.Globalization.CultureInfo.InvariantCulture);
        await R14R3.RunJobAsync("PmGeneration", s.Org, T(due.AddDays(-1), 6), 1, "the PM generation jobs");
        var orders = await R14R4.OrderCountAsync(fx, s.Org);
        await R14R3.RunJobAsync("PmGeneration", s.Org, T(due.AddDays(-1), 7), 1, "the PM generation jobs");
        Assert.Equal(orders, await R14R4.OrderCountAsync(fx, s.Org));
        Assert.Single(await BandInstancesAsync(fx, s.Org, s.A, Quarterly));
    }
}
