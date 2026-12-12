using System.Net;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run15.R15h;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;
using E = Wrenchwell.Tests.Integration.Run15.R15e;
using F6 = Wrenchwell.Tests.Integration.Run15.R15f;

namespace Wrenchwell.Tests.Integration.Run15;

/// <summary>
/// Run 15 R8, FDA-56 (automation limits): where the Food pack is on at the instrument's site, the core calibration writers are person only
/// (record, edit, approve: 403 regulated_action_person_only; the instrument flag: 403 protected_attribute_person_only; RC2), each refusal writes
/// exactly ONE refusal row (food.action.refused; approve keeps its as-built records.regulatedaction.refused, F1690) and changes nothing; Food-off
/// sites and other tenants keep today's behaviour (RC6, PD1). Red first. Contract: R15h H1, H10. The 500-on-unwritable-refusal case (AC3) is
/// pinned structurally (Run15RoundR8Tests: the guard writes through IRefusalAudit.WriteRequiredOrFailAsync); no fault injection in the host.
/// Synthetic data only; fixed dates (2027).
/// </summary>
public sealed class Run15R8AutomationLimitsTests(TestDatabase fx)
{
    private static bool PersonOnly(Exception? ex, string code) => ex is CodedException { Status: 403 } c && c.Code == code;

    [Theory] // FDA-56-AC1: an AI, rule, API key, job, import (job and person) and sync caller each recording, editing a draft of, and flagging a Food-site instrument is refused (403 with the RC2 code) with exactly one refusal row per attempt; nothing is created, changed or unflagged
    [MemberData(nameof(R15g.NonPersonSources), MemberType = typeof(R15g))]
    public async Task FDA56_AC1_GivenNonPersonActor_WhenCalibrationWritesAttempted_ThenRefusedOneRowEach(string key)
    {
        var (kind, source, _) = R15g.NonPerson(key);
        var (w, ref01) = await F6.CalWorldAsync(fx, "r8-56n" + Math.Abs(key.GetHashCode(StringComparison.Ordinal) % 9973));
        var t101 = await FoodInstrumentAsync(fx, w, "T-101");
        var draft = await F6.RecordOkAsync(w.Priya, F6.PassBody(t101.Id, w.PriyaId, ref01.Id), "Priya's draft");
        var actor = R15g.ActorOf(kind, w.PriyaId);
        var records = await F6.RecordsAsync(fx, w.Org, t101.Id);
        var before = await RefusalRowsAsync(fx, w.Org);
        if (key == "service_account/api")
        {
            // Run 16 R4 (FX16-17, RS-R16-17, F1858 disclosed amendment): the person-only guard now runs after visibility and the verb; this
            // service account holds no scope, so each write is the unknown-instrument 404 before the guard: no refusal row, nothing changed
            foreach (var (method, body, args) in new (string, object, Guid[]?)[]
                     {
                         ("RecordAsync", F6.PassBody(t101.Id, w.PriyaId, ref01.Id), null), ("EditAsync", F6.PassBody(t101.Id, w.PriyaId, ref01.Id), [draft]),
                         ("SetInstrumentAsync", new { measuringInstrument = false }, [t101.Id]),
                     })
            {
                var refused = await R15d.ActAsync(w.Org, kind, actor, source, "CalibrationService", method, body, args);
                Assert.True(refused is NotFoundException, $"{key} {method}: {R12Rec.Show(refused)}");
            }

            Assert.Equal(before, await RefusalRowsAsync(fx, w.Org));
            Assert.Equal(records, await F6.RecordsAsync(fx, w.Org, t101.Id));
            return;
        }

        var rec = await R15d.ActAsync(w.Org, kind, actor, source, "CalibrationService", "RecordAsync", F6.PassBody(t101.Id, w.PriyaId, ref01.Id));
        Assert.True(PersonOnly(rec, E.RegulatedPersonOnly), $"{key} record: {R12Rec.Show(rec)}");
        Assert.Equal(before + 1, await RefusalRowsAsync(fx, w.Org));

        var edit = await R15d.ActAsync(w.Org, kind, actor, source, "CalibrationService", "EditAsync", F6.PassBody(t101.Id, w.PriyaId, ref01.Id), [draft]);
        Assert.True(PersonOnly(edit, E.RegulatedPersonOnly), $"{key} edit: {R12Rec.Show(edit)}");
        Assert.Equal(before + 2, await RefusalRowsAsync(fx, w.Org));

        var flag = await R15d.ActAsync(w.Org, kind, actor, source, "CalibrationService", "SetInstrumentAsync", new { measuringInstrument = false }, [t101.Id]);
        Assert.True(PersonOnly(flag, E.ProtectedPersonOnly), $"{key} flag: {R12Rec.Show(flag)}");
        Assert.Equal(before + 3, await RefusalRowsAsync(fx, w.Org));

        Assert.Equal(records, await F6.RecordsAsync(fx, w.Org, t101.Id));
        Assert.Equal("true", await fx.AsAppAsync(w.Org, c => Sql.ScalarAsync<string>(c, "SELECT measuring_instrument::text FROM app.asset WHERE id = @a", ("a", t101.Id))));
        Assert.Equal("draft", R9Calc.S(await F6.RecordRowAsync(fx, w.Org, draft), "state"));
        Assert.Contains(source, string.Join("\n", await E.AuditRowsAsync(fx, w.Org, FoodRefused)) + await E.AuditTextAsync(fx, w.Org, FoodRefused), StringComparison.Ordinal);
    }

    [Fact] // FDA-56-AC1 (HTTP): an API key with inventory and asset scopes at the Food site: record 403 regulated_action_person_only, flag 403 protected_attribute_person_only, approve 403 regulated_action_person_only; one refusal row each; nothing changes
    public async Task FDA56_AC1_GivenApiKey_WhenRecordFlagApprove_Then403OneRowEach()
    {
        var (w, ref01) = await F6.CalWorldAsync(fx, "r8-56k");
        var t101 = await FoodInstrumentAsync(fx, w, "T-101");
        var draft = await F6.RecordOkAsync(w.Priya, F6.PassBody(t101.Id, w.PriyaId, ref01.Id), "Priya's draft");
        var key = await R4P.MachineKeyAsync(w.X, "inventory.view", "inventory.create", "inventory.edit", "assets.view", "assets.edit");
        Assert.True(key is not null, "the inventory and asset scopes are machine scopes");
        var before = await RefusalRowsAsync(fx, w.Org);
        await R9Calc.RefusedAsync(await MachinePostAsync(fx, key!, Calibration, F6.PassBody(t101.Id, null, ref01.Id)), 403, E.RegulatedPersonOnly, null, "an API key records");
        await R9Calc.RefusedAsync(await MachinePutAsync(fx, key!, $"{V1}/assets/{t101.Id}/measuring-instrument", new { measuringInstrument = false }), 403, E.ProtectedPersonOnly, null,
            "an API key clears the instrument flag");
        await R9Calc.RefusedAsync(await MachinePostAsync(fx, key!, $"{Calibration}/{draft}/approve", new { }), 403, E.RegulatedPersonOnly, null, "an API key approves");
        Assert.Equal(before + 3, await RefusalRowsAsync(fx, w.Org));
        Assert.Equal(1L, await F6.RecordsAsync(fx, w.Org, t101.Id));
        Assert.Equal("draft", R9Calc.S(await F6.RecordRowAsync(fx, w.Org, draft), "state"));
    }

    [Fact] // FDA-56-AC2 (control): persons with the rights are allowed: Priya sets the flag, records a calibration, Dana approves; each audited with the person's id; no refusal row
    public async Task FDA56_AC2_GivenPersons_WhenWriting_ThenAllowedAndAudited()
    {
        var (w, ref01) = await F6.CalWorldAsync(fx, "r8-56a2");
        var before = await RefusalRowsAsync(fx, w.Org);
        var t101 = await FoodInstrumentAsync(fx, w, "T-101");
        var id = await ApprovedAsync(w, t101.Id, ref01.Id);
        Assert.Contains(w.DanaId.ToString(), await fx.AsAppAsync(w.Org, c => Sql.ScalarAsync<string>(c,
            "SELECT coalesce(string_agg(actor_id::text, ','), '') FROM audit.audit_event WHERE action = @a AND entity_id = @e", ("a", F6.Approved), ("e", id))), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(before, await RefusalRowsAsync(fx, w.Org));
    }

    [Fact] // FDA-56-AC4 (control, RC6 / PD1): at Plant 2 (Food off) an API key with inventory.create records a calibration as before this round (201) and no food.action.refused row is written
    public async Task FDA56_AC4_GivenFoodOffSite_WhenApiKeyRecords_ThenTodaysBehaviour()
    {
        var (w, ref01) = await F6.CalWorldAsync(fx, "r8-56a4");
        var pg = await F6.InstrumentAsync(fx, w, "PG-22", w.Plant2, "Pressure gauge");
        var key = await R4P.MachineKeyAsync(w.X, "inventory.view", "inventory.create");
        Assert.True(key is not null, "inventory.create is a machine scope");
        var res = await MachinePostAsync(fx, key!, Calibration,
            Run5.Inv.CalBody(pg.Id, null, new DateOnly(2027, 3, 1), new DateOnly(2027, 9, 1), false, Run5.Inv.CalPoint(10.02m, 10.02m)));
        Assert.True(res.StatusCode is HttpStatusCode.Created or HttpStatusCode.OK, $"a Food-off record by an API key keeps today's behaviour: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
        Assert.Equal(0L, await E.AuditAsync(fx, w.Org, FoodRefused));
        _ = ref01;
    }

    [Fact] // FDA-56-AC5: Nadia (Bravo, a person) clearing Alpha's instrument flag and approving Alpha's draft gets the unknown-id 404 body; nothing changes and no refusal row is written for Alpha; control: Priya sets Alpha's flag (200)
    public async Task FDA56_AC5_GivenBravoPerson_WhenWritingAlphaInstrument_ThenSameNotFound()
    {
        var (w, ref01) = await F6.CalWorldAsync(fx, "r8-56a5");
        var t101 = await FoodInstrumentAsync(fx, w, "T-101");
        var draft = await F6.RecordOkAsync(w.Priya, F6.PassBody(t101.Id, w.PriyaId, ref01.Id), "Priya's draft");
        var b = await E.BravoAsync(fx, "r8-56a5");
        var before = await RefusalRowsAsync(fx, w.Org);
        await E.SameNotFoundAsync(() => Run5.Inv.SetInstrumentAsync(b.Priya, Guid.CreateVersion7(), false), () => Run5.Inv.SetInstrumentAsync(b.Priya, t101.Id, false), "Nadia clears Alpha's flag");
        await E.SameNotFoundAsync(() => F6.ApproveAsync(b.Dana, Guid.CreateVersion7()), () => F6.ApproveAsync(b.Dana, draft), "Nadia's administrator approves Alpha's draft");
        Assert.Equal(before, await RefusalRowsAsync(fx, w.Org));
        Assert.Equal("draft", R9Calc.S(await F6.RecordRowAsync(fx, w.Org, draft), "state"));
        await R9Calc.OkAsync(await Run5.Inv.SetInstrumentAsync(w.Priya, t101.Id), "control: Priya sets Alpha's flag");
    }
}
