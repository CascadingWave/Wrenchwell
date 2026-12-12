using System.Net;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run4;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run12.R12Eq;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 R4 (QA17, red first): overhead cranes - SAF-59 inspection tiers and the hook / chain certification, SAF-60 idle and standby cranes
/// and the return-to-service gate, SAF-61 deficiencies corrected first (Functional Spec Safety R4 sections 2 to 5; Addendum S5f, S19, S27,
/// S38; forks F501 to F503, F528, F529). Contract: R12EquipSupport.cs E1, E4 to E8, E12. Cranes are assets of the shipped class overhead_crane
/// at Plant 1 (America/Chicago); hooks and chains are child assets of classes crane_hook / crane_chain with their own serial number.
/// Isolation (SAF-59-AC4, SAF-60-AC5, SAF-61-AC5) is in Run12SafetyR4IsolationTests. Red today: no R4 content handlers, no tier on shipped
/// templates, no idle date, no gate, no readiness route, no inspection-driven out of service.
/// </summary>
public sealed class R4CraneTests(TestDatabase fx)
{
    private static readonly string[] SignerVerbs = ["pack_records.view", "pack_records.create", "pack_records.edit", "pack_records.sign", "assets.view"];

    // ============================================================================ SAF-59 certification (pack record crane_component_certification)

    private async Task<(Eq E, Guid Crane, R2Pack.Person Joseph)> CraneAsync(string key, DateTimeOffset at)
    {
        var e = await WorldAsync(fx, key, at);
        var crane = await AssetAsync(fx, e, e.Crane, "Crane CR-07", "CR07");
        var joseph = await R4P.PersonAsync(fx, e.X, "Joseph", [e.Site], SignerVerbs);
        return (e, crane, joseph);
    }

    private static Task<HttpResponseMessage> CreateCertAsync(ApiClient c, Eq e, Guid component, Dictionary<string, object?> fields, string? op = null) =>
        R2Pack.CreateAsync(c, R2Pack.RecordBody(Certification, e.Site, "Monthly certification " + Hex(4), fields, component), op);

    private static Dictionary<string, object?> CertFields(string? inspectedOn = null, string? identifier = null)
    {
        var f = new Dictionary<string, object?> { ["inspected_on"] = inspectedOn ?? R5.DY(3, 31, yearOffset: 1), ["result"] = "pass" };
        if (identifier is not null) f["item_identifier"] = identifier;
        return f;
    }

    [Fact] // SAF-59-AC1: HK-07-A (serial H-883412) certified 2027-03-31 by Joseph: identifier prefilled, one signature (32-byte hash), locked (edit 409 record_locked, F501), a correction only by addendum
    public async Task SAF59_AC1_GivenHookCertification_WhenSigned_ThenCertifiedLockedAddendumOnly()
    {
        var (e, crane, joseph) = await CraneAsync("59ac1", R5.ChiY(3, 31, 9, yearOffset: 1));
        var hook = await AssetAsync(fx, e, e.Hook, "Hook HK-07-A", "HK07A", serial: "H-883412", parent: crane);
        var rec = R9Calc.Id(await R12Rec.CreatedAsync(await CreateCertAsync(joseph.Client, e, hook, CertFields()), "Joseph opens the certification"));
        Assert.Equal("H-883412", R2Pack.Field(await R2Pack.GetAsync(joseph.Client, rec), "item_identifier"));

        Now = R5.ChiY(3, 31, 14, yearOffset: 1);
        await R3Sig.SignOkAsync(fx, joseph, rec, 1, R3Sig.F.Both, what: "Joseph signs inspected");
        var sig = await fx.AsAppAsync(e.Org, c => Sql.RowsAsync(c, "SELECT octet_length(record_hash)::text FROM app.record_signature WHERE pack_record_id = @r", ("r", rec)));
        Assert.Equal(["32"], sig);
        var row = await R12Rec.LockRowAsync(fx, e.Org, rec);
        Assert.True(row.Status == "locked" && row.LockedAt is not null && row.Sealed, $"certified and locked: {row}");
        Assert.Equal(R5.DY(3, 31, yearOffset: 1), R2Pack.Field(await R2Pack.GetAsync(joseph.Client, rec), "inspected_on"));
        await R9Calc.RefusedAsync(await R12Insp.PatchFreshAsync(joseph.Client, rec, new() { ["result"] = "fail" }), 409, R12Rec.RecordLocked, null, "edit after certification");
        await R9Calc.OkAsync(await R2Pack.AddendumAsync(joseph.Client, rec, null, null, "Hook re-tagged 2027-04-02, same item"), "a correction is an addendum");
    }

    [Fact] // SAF-59-AC2: CH-07-B without a serial and an empty identifier -> 422 required_fields_missing naming item_identifier, no signature; with "CH-07-B tag 41" it signs
    public async Task SAF59_AC2_GivenEmptyIdentifier_WhenSigned_ThenRequiredThenSigns()
    {
        var (e, crane, joseph) = await CraneAsync("59ac2", R5.ChiY(3, 31, 9, yearOffset: 1));
        var chain = await AssetAsync(fx, e, e.Chain, "Chain CH-07-B", "CH07B", parent: crane);
        var rec = R9Calc.Id(await R12Rec.CreatedAsync(await CreateCertAsync(joseph.Client, e, chain, CertFields()), "open the chain certification"));
        Now = R5.ChiY(3, 31, 14, yearOffset: 1);
        var body = await R9Calc.RefusedAsync(await R3Sig.SignAsync(fx, joseph, rec, 1, R3Sig.F.Both), 422, R12Rec.RequiredMissing, null, "sign without an identifier");
        Assert.Contains("item_identifier", body, StringComparison.Ordinal);
        Assert.Equal(0L, await R3Sig.SigCountAsync(fx, e.Org, rec));
        await R9Calc.OkAsync(await R12Insp.PatchFreshAsync(joseph.Client, rec, new() { ["item_identifier"] = "CH-07-B tag 41" }), "enter the identifier");
        Now = R5.ChiY(3, 31, 14, 5, yearOffset: 1);
        await R3Sig.SignOkAsync(fx, joseph, rec, 1, R3Sig.F.Both, what: "sign with the identifier");
    }

    [Fact] // SAF-59-AC3 / S38: a new crane (2027-04-12) and a person's asset_altered (2027-09-02) each give one initial-tier inspection due that day; "Initial inspection pending" until sealed; altered_recorded written; use is not blocked
    public async Task SAF59_AC3_GivenNewAndAlteredCrane_WhenPmEngineRuns_ThenInitialInspectionsAndPending()
    {
        var e = await WorldAsync(fx, "59ac3", R5.ChiY(4, 12, 8, yearOffset: 1));
        await R4Pm.SweepAsync(e.Org, R5.ChiY(4, 12, 8, yearOffset: 1)); // the event cursor exists before the event (Run 4 pattern)
        var crane = await AssetAsync(fx, e, e.Crane, "Crane CR-09", "CR09");
        await R4Pm.SweepAsync(e.Org, R5.ChiY(4, 12, 9, yearOffset: 1));
        Task<List<string>> InitialAsync() => fx.AsAppAsync(e.Org, c => Sql.RowsAsync(c, """
            SELECT i.due_local_date::text FROM app.inspection_instance i JOIN app.pm_schedule p ON p.id = i.pm_schedule_id
            JOIN app.checklist_template t ON t.id = p.checklist_template_id WHERE i.asset_id = @a AND t.inspection_tier = 'initial' ORDER BY i.due_local_date
            """, ("a", crane)));
        Assert.Equal([R5.DY(4, 12, yearOffset: 1)], await InitialAsync());
        Assert.True((bool?)(await R4Assets.DetailAsync(e.X.AdminA, crane))["initialInspectionPending"] == true, "the asset page shows Initial inspection pending");
        Assert.Equal("in_service", await AssetStatusAsync(fx, e.Org, crane)); // records and reminds, never blocks (S38)

        Now = R5.ChiY(9, 2, 9, yearOffset: 1);
        await R9Calc.OkAsync(await R9Calc.OpPostAsync(e.X.AdminA, $"{AssetsApi}/{crane}/altered", new { alteredOn = R5.DY(9, 2, yearOffset: 1), note = "Hoist replaced with a larger unit" }), "a person records the alteration");
        Assert.Equal(1L, await AuditAsync(fx, e.Org, Altered, crane));
        await R4Pm.SweepAsync(e.Org, R5.ChiY(9, 2, 10, yearOffset: 1));
        Assert.Equal([R5.DY(4, 12, yearOffset: 1), R5.DY(9, 2, yearOffset: 1)], await InitialAsync());
    }

    [Theory] // SAF-59-AC5 / S27 / F502: a rule and an AI actor creating or signing a certification -> 403 regulated_action_person_only, one refusal row with the actor kind, no signature
    [InlineData(ActorKind.Rule, "rule", "rule")]
    [InlineData(ActorKind.Ai, "ai", "ai")]
    public async Task SAF59_AC5_GivenNonPerson_WhenCreatesOrSigns_ThenPersonOnly(ActorKind kind, string source, string dbKind)
    {
        var (e, crane, joseph) = await CraneAsync("59ac5" + source, R5.ChiY(3, 31, 9, yearOffset: 1));
        var hook = await AssetAsync(fx, e, e.Hook, "Hook HK-07-A", "HK07A", serial: "H-883412", parent: crane);
        var rec = R9Calc.Id(await R12Rec.CreatedAsync(await CreateCertAsync(joseph.Client, e, hook, CertFields()), "a person opens the record"));

        var seq = await R12Rec.SeqAsync(fx, e.Org);
        var sign = await R12Rec.InvokeAsync(e.Org, kind, joseph.Id, source, "RecordSignatureService", "SignAsync", new { slotNo = 1, recordVersion = 1, password = fx.Password }, [rec]);
        Assert.True(R12Rec.IsPersonOnly(sign), $"{source} signs: {R12Rec.Show(sign)}");
        await R12Rec.OneRefusalAsync(fx, e.Org, seq, dbKind, source + " signs the certification");
        Assert.Equal(0L, await R3Sig.SigCountAsync(fx, e.Org, rec));

        seq = await R12Rec.SeqAsync(fx, e.Org);
        var create = await R12Rec.InvokeAsync(e.Org, kind, joseph.Id, source, "PackRecordService", "CreateAsync",
            R2Pack.RecordBody(Certification, e.Site, "Rule-made certification", CertFields(identifier: "H-883412"), hook));
        Assert.True(R12Rec.IsPersonOnly(create), $"{source} creates: {R12Rec.Show(create)}");
        await R12Rec.OneRefusalAsync(fx, e.Org, seq, dbKind, source + " creates a certification");
    }

    [Fact] // SAF-59-AC6: the sign sent twice with one key -> one signature and one records.packsignature.signed; under a failing audit writer no signature
    public async Task SAF59_AC6_GivenRepeatedSignAndFailingAudit_WhenSent_ThenOneSignatureOrNone()
    {
        var (e, crane, joseph) = await CraneAsync("59ac6", R5.ChiY(3, 31, 9, yearOffset: 1));
        var hook = await AssetAsync(fx, e, e.Hook, "Hook HK-07-A", "HK07A", serial: "H-883412", parent: crane);
        var rec = R9Calc.Id(await R12Rec.CreatedAsync(await CreateCertAsync(joseph.Client, e, hook, CertFields()), "open"));
        var other = R9Calc.Id(await R12Rec.CreatedAsync(await CreateCertAsync(joseph.Client, e, hook, CertFields()), "open a second"));
        Now = R5.ChiY(3, 31, 14, yearOffset: 1);
        const string op = "0192f0dd-5900-7000-8000-000000000001";
        // B18 set-up fix (disclosed): the replay sends the SAME request; the helper re-read the record version (which the first signature's lock
        // bumped) and drew a fresh one-time code each call, so the second body differed (a key reused with another body, 422). The body is built
        // once (version read once, one code) and sent twice with the one key
        var version = (int?)(await R2Pack.GetAsync(joseph.Client, rec))["recordVersion"] ?? 1;
        var body = R3Sig.SigBody(1, version, fx.Password, R3Sig.CodeOf(joseph));
        var a = await R3Sig.PostSigAsync(joseph.Client, rec, body, op);
        var b = await R3Sig.PostSigAsync(joseph.Client, rec, body, op);
        Assert.True(a.IsSuccessStatusCode && b.IsSuccessStatusCode, $"both answers succeed (replay): {(int)a.StatusCode}/{(int)b.StatusCode} {await b.Content.ReadAsStringAsync()}");
        Assert.Equal(1L, await R3Sig.SigCountAsync(fx, e.Org, rec));
        Assert.Equal(1L, await AuditNamingAsync(fx, e.Org, PackSigned, rec));

        Now = R5.ChiY(3, 31, 14, 5, yearOffset: 1);
        var res = await R9Calc.WithAuditRefusedAsync(fx, e.Org, PackSigned, () => R3Sig.SignAsync(fx, joseph, other, 1, R3Sig.F.Both));
        Assert.False(res.IsSuccessStatusCode, $"the sign fails with the audit writer: {(int)res.StatusCode}");
        Assert.Equal(0L, await R3Sig.SigCountAsync(fx, e.Org, other));
    }

    // ============================================================================ SAF-60 idle and standby

    /// <summary>A crane set to standby by administrator A on <paramref name="enteredOn"/> with idle_since <paramref name="idle"/>.</summary>
    private async Task<(Eq E, Guid Crane)> StandbyAsync(string key, DateTimeOffset enteredOn, string idle, string name = "Crane CR-03")
    {
        var e = await WorldAsync(fx, key, enteredOn);
        var crane = await AssetAsync(fx, e, e.Crane, name, name.Replace("Crane ", string.Empty).Replace("-", string.Empty));
        await R9Calc.OkAsync(await StatusAsync(e.X.AdminA, crane, "standby", idle), $"a person sets standby with idle_since {idle}");
        return (e, crane);
    }

    [Fact] // SAF-60-AC1: idle 2027-01-15, a sealed passed frequent inspection 2027-03-10, return 2027-03-12 -> passes, in service, gate_passed written; the idle date is stored and audited
    public async Task SAF60_AC1_GivenFrequentAfterIdle_WhenReturned_ThenGatePassed()
    {
        var (e, crane) = await StandbyAsync("60ac1", R5.ChiY(1, 15, 9, yearOffset: 1), R5.DY(1, 15, yearOffset: 1));
        Assert.Equal(R5.DY(1, 15, yearOffset: 1), (await StatusEventsAsync(fx, e.Org, crane))[^1].Split('|')[4]);
        Assert.Equal(1L, await AuditAsync(fx, e.Org, IdleRecorded, crane));
        await TierInspectionAsync(fx, e, crane, "frequent", R5.DateY(3, 10, yearOffset: 1));
        Now = R5.ChiY(3, 12, 9, yearOffset: 1);
        await R9Calc.OkAsync(await StatusAsync(e.X.AdminA, crane, "in_service"), "return CR-03 to service");
        Assert.Equal("in_service", await AssetStatusAsync(fx, e.Org, crane));
        Assert.Equal(1L, await AuditNamingAsync(fx, e.Org, RtsPassed, crane));
    }

    [Fact] // SAF-60-AC2: no inspection after 2027-01-15 -> 409 return_to_service_inspection_required (text), stays standby, returntoservice.refused audited
    public async Task SAF60_AC2_GivenNoInspection_WhenReturned_ThenRefusedAndAudited()
    {
        var (e, crane) = await StandbyAsync("60ac2", R5.ChiY(1, 15, 9, yearOffset: 1), R5.DY(1, 15, yearOffset: 1));
        Now = R5.ChiY(3, 12, 9, yearOffset: 1);
        await R9Calc.RefusedAsync(await StatusAsync(e.X.AdminA, crane, "in_service"), 409, InspectionRequired, InspectionRequiredText, "return without the frequent inspection");
        Assert.Equal("standby", await AssetStatusAsync(fx, e.Org, crane));
        Assert.Equal(1L, await AuditNamingAsync(fx, e.Org, RtsRefused, crane));
    }

    [Fact] // SAF-60-AC3: idle since 2026-06-01, frequent only (2027-03-01) -> refused naming periodic on 2027-03-05; after a sealed passed periodic (2027-03-04) it passes
    public async Task SAF60_AC3_GivenIdleOverSixMonths_WhenFrequentOnly_ThenPeriodicMissingThenPasses()
    {
        var (e, crane) = await StandbyAsync("60ac3", R5.ChiY(12, 1, 9), R5.DY(6, 1), "Crane CR-04");
        await TierInspectionAsync(fx, e, crane, "frequent", R5.DateY(3, 1, yearOffset: 1));
        Now = R5.ChiY(3, 5, 9, yearOffset: 1);
        var body = await R9Calc.RefusedAsync(await StatusAsync(e.X.AdminA, crane, "in_service"), 409, InspectionRequired, null, "frequent only after more than 6 months");
        Assert.Contains("periodic", body, StringComparison.Ordinal);
        await TierInspectionAsync(fx, e, crane, "periodic", R5.DateY(3, 4, yearOffset: 1));
        Now = R5.ChiY(3, 5, 10, yearOffset: 1);
        await R9Calc.OkAsync(await StatusAsync(e.X.AdminA, crane, "in_service"), "return with both tiers");
    }

    [Fact] // SAF-60-AC4: a future idle_since (2027-04-01 on 2027-03-15) -> 422, nothing written; an import setting standby is refused by the person-only guard (one refusal row), no idle date
    public async Task SAF60_AC4_GivenFutureIdleDateOrImport_WhenSubmitted_ThenRefused()
    {
        var e = await WorldAsync(fx, "60ac4", R5.ChiY(3, 15, 9, yearOffset: 1));
        var crane = await AssetAsync(fx, e, e.Crane, "Crane CR-06", "CR06");
        var seq = await R12Rec.SeqAsync(fx, e.Org);
        await R9Calc.RefusedAsync(await StatusAsync(e.X.AdminA, crane, "standby", R5.DY(4, 1, yearOffset: 1)), 422, null, null, "a future idle date");
        Assert.Empty(await StatusEventsAsync(fx, e.Org, crane));
        Assert.Empty(await R12Rec.AuditSinceAsync(fx, e.Org, seq));

        var rv = await R4Assets.RowVersionAsync(e.X.AdminA, crane);
        var ex = await R12Rec.InvokeAsync(e.Org, ActorKind.User, e.X.AdminAId, "import_batch", "AssetService", "ChangeStatusAsync", new { status = "standby", rowVersion = rv }, [crane]);
        Assert.True(R12Rec.IsPersonOnly(ex), $"an import sets standby: {R12Rec.Show(ex)}");
        await R12Rec.OneRefusalAsync(fx, e.Org, seq, "user", "import sets standby");
        Assert.Equal("in_service", await AssetStatusAsync(fx, e.Org, crane));
    }

    [Fact] // SAF-60-AC1 / E6: the readiness list names the required tier, what is present and what is missing
    public async Task SAF60_GivenStandbyCrane_WhenReadinessRead_ThenRequiredPresentMissing()
    {
        var (e, crane) = await StandbyAsync("60rdy", R5.ChiY(1, 15, 9, yearOffset: 1), R5.DY(1, 15, yearOffset: 1));
        Now = R5.ChiY(3, 12, 9, yearOffset: 1);
        var r = await R9Calc.OkAsync(await ReadinessAsync(e.X.AdminA, crane), "GET return-readiness");
        Assert.Equal("[\"frequent\"]", r["requiredTiers"]!.ToJsonString());
        Assert.Equal("[\"frequent\"]", r["missingTiers"]!.ToJsonString());
        Assert.False((bool)r["ready"]!);
        await TierInspectionAsync(fx, e, crane, "frequent", R5.DateY(3, 10, yearOffset: 1));
        r = await R9Calc.OkAsync(await ReadinessAsync(e.X.AdminA, crane), "GET return-readiness after the inspection");
        Assert.Equal("[]", r["missingTiers"]!.ToJsonString());
        Assert.True((bool)r["ready"]!);
    }

    [Fact] // SAF-60-AC6: CR-05 on standby, last completed inspection 2027-01-20 -> the standby PM's hard maximum is 2027-07-20; two returns in the same second -> one status event, one gate row, the other 409
    public async Task SAF60_AC6_GivenStandbyPmAndConcurrentReturns_WhenRun_ThenHardMaxAndOneReturn()
    {
        var (e, crane) = await StandbyAsync("60ac6", R5.ChiY(1, 20, 8, yearOffset: 1), R5.DY(1, 20, yearOffset: 1), "Crane CR-05");
        var standbyName = Str(Shipped("pm_definitions", "ww_safety.crane_standby_semiannual"), "name")!;
        await R4Pm.SweepAsync(e.Org, R5.ChiY(1, 20, 9, yearOffset: 1));
        await TierInspectionAsync(fx, e, crane, "frequent", R5.DateY(1, 20, yearOffset: 1));
        await R4Pm.SweepAsync(e.Org, R5.ChiY(1, 21, 9, yearOffset: 1));
        var hardMax = await fx.AsAppAsync(e.Org, c => Sql.RowsAsync(c, """
            SELECT coalesce(i.hard_max_due_local_date::text, '') FROM app.pm_instance i JOIN app.pm_schedule p ON p.id = i.pm_schedule_id
            WHERE i.asset_id = @a AND lower(p.name) LIKE lower(@n) || '%'
            """, ("a", crane), ("n", standbyName)));
        Assert.Equal([R5.DY(7, 20, yearOffset: 1)], hardMax);

        Now = R5.ChiY(3, 1, 9, yearOffset: 1);
        var both = await Task.WhenAll(StatusAsync(e.X.AdminA, crane, "in_service"), StatusAsync(e.X.AdminB, crane, "in_service"));
        Assert.Single(both, r => r.IsSuccessStatusCode);
        Assert.Single(both, r => r.StatusCode == HttpStatusCode.Conflict);
        Assert.Single(await StatusEventsAsync(fx, e.Org, crane), r => r.StartsWith("in_service|", StringComparison.Ordinal));
        Assert.Equal(1L, await AuditNamingAsync(fx, e.Org, RtsPassed, crane));
    }

    private static string? Str(System.Text.Json.JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == System.Text.Json.JsonValueKind.String ? v.GetString() : null;

    // ============================================================================ SAF-61 deficiencies corrected first

    private sealed record Deficiency(Eq E, Guid Crane, Guid Inspection, Guid FollowUp, R2Pack.Person Joseph, R2Pack.Person Hugo, R2Pack.Person Mireille);

    /// <summary>
    /// CR-07 (safety critical, so D2a needs a second person) with a licensee crane checklist "Hoist brake" (on_fail out_of_service) attached to
    /// it; Joseph (designated person) fails "Hoist brake" on 2027-05-04 09:30 Chicago. Hugo (Supervisor, designated) signs returns; Mireille
    /// (Technician) holds no designated-person record. The follow-up order is assigned to the repairer and started.
    /// </summary>
    private async Task<Deficiency> DeficiencyAsync(string key, bool designatedRepairer)
    {
        var e = await WorldAsync(fx, key, R5.ChiY(5, 4, 8, yearOffset: 1));
        var crane = await AssetAsync(fx, e, e.Crane, "Crane CR-07", "CR07", safety: true);
        var joseph = await R4P.BaselineAsync(fx, e.X, BaselineRoles.Technician, "Joseph", e.Site);
        var hugo = await R4P.BaselineAsync(fx, e.X, BaselineRoles.Supervisor, "Hugo", e.Site);
        var mireille = await R4P.BaselineAsync(fx, e.X, BaselineRoles.Technician, "Mireille", e.Site);
        var designated = await QualTypeAsync(fx, e.Org, DesignatedPerson);
        foreach (var p in new[] { joseph, hugo }) await HoldsAsync(e.X.AdminA, p.Id, designated, R5.DY(12, 1), R5.DY(12, 1, yearOffset: 2));

        await R4aQa.PublishedAsync(e.X.AdminA, R4aQa.Unique("Crane frequent (licensee)"),
            [R4aQa.Step("check", "Hoist brake", onFail: "out_of_service"), R4aQa.Step("check", "Pendant controls")], attachments: [R4aQa.Attach("asset", crane, true)]);
        var inspection = await OrderAsync(fx, e, crane, "Frequent inspection CR-07");
        await R12Proc.AssignAsync(e.X.AdminA, inspection, joseph.Id);
        await R6Q.StartAsync(e.X.AdminA, inspection);
        Now = R5.ChiY(5, 4, 9, 30, yearOffset: 1);
        await R9Calc.OkAsync(await R6Q.RecordStepAsync(joseph.Client, inspection, await StepAsync(fx, e.Org, inspection, "Hoist brake"), "failed"), "Joseph fails Hoist brake");
        var followUp = await FollowUpAsync(fx, e.Org, inspection);
        Assert.True(followUp is not null, "one follow-up order exists");
        var repairer = designatedRepairer ? joseph : mireille;
        await R12Proc.AssignAsync(e.X.AdminA, followUp!.Value, repairer.Id, ack: true, reason: "Repair by the crane crew");
        await R6Q.StartAsync(e.X.AdminA, followUp.Value);
        return new Deficiency(e, crane, inspection, followUp.Value, joseph, hugo, mireille);
    }

    private static readonly string[] Confirmations = ["Guards reinstalled", "Safety devices reactivated", "Maintenance equipment removed"];

    private async Task ConfirmAsync(Deficiency d, R2Pack.Person by, params string[] notPassed)
    {
        foreach (var label in Confirmations)
            await R9Calc.OkAsync(await R6Q.RecordStepAsync(by.Client, d.FollowUp, await StepAsync(fx, d.E.Org, d.FollowUp, label), notPassed.Contains(label) ? "failed" : "passed"), $"{label} recorded");
    }

    [Fact] // SAF-61-AC1: the failed "Hoist brake" item -> CR-07 out of service "Failed inspection: Hoist brake", one follow-up order, set_by_check source inspection in the same transaction
    public async Task SAF61_AC1_GivenUnsafeItem_WhenFailed_ThenOutOfServiceWithFollowUp()
    {
        var d = await DeficiencyAsync("61ac1", designatedRepairer: true);
        Assert.Equal("out_of_service", await AssetStatusAsync(fx, d.E.Org, d.Crane));
        Assert.Equal([$"inspection|{d.FollowUp}|Failed inspection: Hoist brake|{d.Joseph.Id}"], await OosEventsAsync(fx, d.E.Org, d.Crane));
        var payload = Assert.Single(await R9Calc.AuditPayloadsAsync(fx, d.E.Org, OosByCheck, d.Crane));
        Assert.Contains("inspection", payload, StringComparison.Ordinal);
    }

    [Fact] // SAF-61-AC2: the repair recorded by Mireille (no Designated person) -> the return 409 qualification_required naming her, audited; recorded by a designated person -> proceeds
    public async Task SAF61_AC2_GivenUndesignatedRepairer_WhenReturned_ThenQualificationRequiredThenProceeds()
    {
        var d = await DeficiencyAsync("61ac2", designatedRepairer: false);
        await ConfirmAsync(d, d.Mireille);
        Now = R5.ChiY(5, 6, 9, yearOffset: 1);
        await R9Calc.RefusedAsync(await ReturnAsync(d.Hugo.Client, d.FollowUp, d.Crane), 409, QualificationRequired, d.Mireille.Name, "return after Mireille's repair");
        Assert.Equal("out_of_service", await AssetStatusAsync(fx, d.E.Org, d.Crane));
        Assert.Equal(1L, await AuditNamingAsync(fx, d.E.Org, RtsRefused, d.Crane));

        var ok = await DeficiencyAsync("61ac2b", designatedRepairer: true);
        await ConfirmAsync(ok, ok.Joseph);
        Now = R5.ChiY(5, 6, 9, yearOffset: 1);
        await R9Calc.OkAsync(await ReturnAsync(ok.Hugo.Client, ok.FollowUp, ok.Crane), "return after the designated person's repair");
    }

    [Fact] // SAF-61-AC3: "Safety devices reactivated" not passed -> 409 return_confirmation_incomplete naming it; all three passed and Hugo (second person) signing -> in service and gate_passed
    public async Task SAF61_AC3_GivenConfirmationNotPassed_WhenReturned_ThenIncompleteThenInService()
    {
        var d = await DeficiencyAsync("61ac3", designatedRepairer: true);
        await ConfirmAsync(d, d.Joseph, "Safety devices reactivated");
        Now = R5.ChiY(5, 6, 9, yearOffset: 1);
        await R9Calc.RefusedAsync(await ReturnAsync(d.Hugo.Client, d.FollowUp, d.Crane), 409, ConfirmationIncomplete, "Safety devices reactivated", "a confirmation not passed");
        await R9Calc.OkAsync(await R6Q.RecordStepAsync(d.Joseph.Client, d.FollowUp, await StepAsync(fx, d.E.Org, d.FollowUp, "Safety devices reactivated"), "passed"), "reactivated");
        Now = R5.ChiY(5, 6, 10, yearOffset: 1);
        await R9Calc.OkAsync(await ReturnAsync(d.Hugo.Client, d.FollowUp, d.Crane), "Hugo signs the return");
        Assert.Equal("in_service", await AssetStatusAsync(fx, d.E.Org, d.Crane));
        Assert.Equal(1L, await AuditNamingAsync(fx, d.E.Org, RtsPassed, d.Crane));
    }

    [Theory] // SAF-61-AC4 / S27: an AI service account and a rule signing the return or recording the repair -> named, audited refusal (actor kind); the crane stays out of service
    [InlineData(ActorKind.Ai, "ai", "ai")]
    [InlineData(ActorKind.Rule, "rule", "rule")]
    public async Task SAF61_AC4_GivenNonPerson_WhenReturnsOrRecordsRepair_ThenPersonOnly(ActorKind kind, string source, string dbKind)
    {
        var d = await DeficiencyAsync("61ac4" + source, designatedRepairer: true);
        await ConfirmAsync(d, d.Joseph);
        var seq = await R12Rec.SeqAsync(fx, d.E.Org);
        var ex = await R12Rec.InvokeAsync(d.E.Org, kind, d.Hugo.Id, source, "CloseoutService", "ReturnToServiceAsync",
            new { assetId = d.Crane, signature = new { meaning = "Returned to service" } }, [d.FollowUp]);
        Assert.True(R12Rec.IsPersonOnly(ex), $"{source} signs the return: {R12Rec.Show(ex)}");
        await R12Rec.OneRefusalAsync(fx, d.E.Org, seq, dbKind, source + " signs the return");

        seq = await R12Rec.SeqAsync(fx, d.E.Org);
        var step = await StepAsync(fx, d.E.Org, d.FollowUp, "Guards reinstalled");
        var rec = await R12Rec.InvokeAsync(d.E.Org, kind, d.Joseph.Id, source, "WorkOrderStepService", "RecordAsync", new { result = "passed" }, [d.FollowUp, step]);
        Assert.True(R12Rec.IsPersonOnly(rec), $"{source} records the repair: {R12Rec.Show(rec)}");
        await R12Rec.OneRefusalAsync(fx, d.E.Org, seq, dbKind, source + " records the repair");
        Assert.Equal("out_of_service", await AssetStatusAsync(fx, d.E.Org, d.Crane));
    }

    [Fact] // SAF-61-AC6: two returns with one key (0192f0ee-...) and a third with another key together -> the repeated key the same result, one status event and one gate row, the other 409
    public async Task SAF61_AC6_GivenConcurrentReturns_WhenSent_ThenOneReturn()
    {
        var d = await DeficiencyAsync("61ac6", designatedRepairer: true);
        await ConfirmAsync(d, d.Joseph);
        Now = R5.ChiY(5, 6, 9, yearOffset: 1);
        const string op = "0192f0ee-6100-7000-8000-000000000001";
        var first = await ReturnAsync(d.Hugo.Client, d.FollowUp, d.Crane, op);
        var all = await Task.WhenAll(ReturnAsync(d.Hugo.Client, d.FollowUp, d.Crane, op), ReturnAsync(d.Hugo.Client, d.FollowUp, d.Crane));
        Assert.True(first.IsSuccessStatusCode, $"the first return: {(int)first.StatusCode} {await first.Content.ReadAsStringAsync()}");
        Assert.Equal(first.StatusCode, all[0].StatusCode);
        // B18 fix (disclosed): the replayed answer is the stored JSON (jsonb: key order and spacing are the database's), so the bodies are compared
        // as JSON values (every property and value equal), not as character strings
        Assert.True(System.Text.Json.Nodes.JsonNode.DeepEquals(System.Text.Json.Nodes.JsonNode.Parse(await first.Content.ReadAsStringAsync()),
            System.Text.Json.Nodes.JsonNode.Parse(await all[0].Content.ReadAsStringAsync())), "the repeated key answers the same result");
        Assert.Equal(HttpStatusCode.Conflict, all[1].StatusCode);
        Assert.Single(await StatusEventsAsync(fx, d.E.Org, d.Crane), r => r.StartsWith("in_service|", StringComparison.Ordinal));
        Assert.Equal(1L, await AuditNamingAsync(fx, d.E.Org, RtsPassed, d.Crane));
    }
}
