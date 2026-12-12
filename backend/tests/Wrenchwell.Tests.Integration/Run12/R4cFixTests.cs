using System.Net;
using System.Text.Json.Nodes;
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
/// Run 12 R4c fix slice (QA, red first) for the R4 runtime-validation defects (dev_scratch\r4\runtime_validation_r4.md D-1, D-2, D-3, D-5, O-3).
/// Each defect has the failing path, a sibling path and a cross-organization case. Synthetic data only; fixed calendar dates through R9Clk
/// (Plant 1 = x.South, America/Chicago). Reuses R12EquipSupport (world, assets, readiness, statuses) and the Run 3 closeout helpers (R6aQa).
/// QA readings (each lives here once; the Developer honours them or raises them):
/// C1 (D-5, Tier 1 candidate). The return to service written by CloseoutService at V2 verify-and-close (ReturnEpisodesAsync) runs
///    IReturnToServiceGate.EnsureWorkOrderReturnAsync exactly as the detail's "Return to service" does: the class's confirmation items on the order
///    and the designated qualification (block at signing) of every doer (step recorders, time entries, assignees) and of the verifier. A
///    refusal answers the gate's 409 (return_confirmation_incomplete / qualification_required), writes one assets.returntoservice.refused row in
///    its own unit, and rolls back the whole verify: the order stays completed (not closed), no verifier signature, no in_service status
///    event, no workorders.closeout.returned_to_service row. A class without gate data (the truck) still returns at verify as before.
/// C2 (D-3, Tier 1 candidate). GET /assets/{id} idleSince and idleDays come from the recorded idle_since of the move into the idle status (the
///    date the gate counts from), not the status event's effective date; GET /assets/{id}/return-readiness idleSince is the same date. The idle
///    list GET /assets/idle (PEN-38-AC3, same figure, same defect class) answers the same date. A move without an explicit idle date keeps
///    today (the sibling).
/// C3 (D-1). The equipment content switched on at a site of an organization where energy control was never switched on succeeds: the
///    equipment file declares the signature meanings its own slot rules use (structural twin in Run12RoundR4cTests).
/// C4 (D-2). POST /pack-records crane_component_certification with assetId = the hook links the record to the hook (assetId in the answer) and
///    prefills item_identifier from the hook's serial; a chain without a serial is linked with the identifier empty; another organization's
///    asset id is refused (404 or 422) and nothing is created.
/// C5 (O-3). The shipped powered_industrial_truck class is portable (structural twin), so the materialized organization class has is_portable
///    true and a truck checks out (201) without editing the class; the crane class stays not portable (custody_not_portable).
/// </summary>
public sealed class R4cFixTests(TestDatabase fx)
{
    private const string CloseoutReturned = R6aQa.CloseoutReturnedToService;

    // ============================================================================ D-5: verify-and-close runs the return-to-service gate

    private sealed record Rts(Eq E, Guid Asset, Guid Wo, R2Pack.Person Repairer, R2Pack.Person Verifier);

    /// <summary>
    /// A crane (or truck) of the shipped class at Plant 1 (safety critical, so the completion needs a separate verifier), an order on it
    /// assigned to the repairer (Technician) and started; the repairer takes the asset out of service on the order. The verifier is a
    /// Supervisor. Designated person (cranes) is granted to whom the case says.
    /// </summary>
    private async Task<Rts> OutOnOrderAsync(string key, bool crane, bool designatedRepairer, bool designatedVerifier)
    {
        var e = await WorldAsync(fx, "r4c" + key, Chi(2027, 5, 4, 8));
        var asset = crane
            ? await AssetAsync(fx, e, e.Crane, "Crane CR-21", "CR21", safety: true)
            : await AssetAsync(fx, e, e.Truck, "Truck T-021", "T021", safety: true);
        var repairer = await BaselineAsync(fx, e, BaselineRoles.Technician, "Rene");
        var verifier = await BaselineAsync(fx, e, BaselineRoles.Supervisor, "Vera");
        if (designatedRepairer || designatedVerifier)
        {
            var designated = await QualTypeAsync(fx, e.Org, DesignatedPerson);
            if (designatedRepairer) await HoldsAsync(e.X.AdminA, repairer.Id, designated, "2026-12-01", "2028-12-01");
            if (designatedVerifier) await HoldsAsync(e.X.AdminA, verifier.Id, designated, "2026-12-01", "2028-12-01");
        }

        var wo = await OrderAsync(fx, e, asset, crane ? "Hoist brake repair CR-21" : "Mast chain repair T-021");
        var assign = await R12Proc.AssignAsync(e.X.AdminA, wo, repairer.Id);
        if (assign.StatusCode == HttpStatusCode.Conflict) assign = await R12Proc.AssignAsync(e.X.AdminA, wo, repairer.Id, ack: true, reason: "Repair by the crane crew");
        await R9Calc.OkAsync(assign, "assign the repairer");
        await R6Q.StartAsync(e.X.AdminA, wo);
        Now = Chi(2027, 5, 4, 9);
        await R6aQa.OkOrCreatedAsync(await R6aQa.OutOfServiceAsync(repairer.Client, wo, asset, await R5aQa.ReasonAsync(fx, e.Org)), "the repairer takes the asset out of service");
        Assert.Equal("out_of_service", await AssetStatusAsync(fx, e.Org, asset));
        return new Rts(e, asset, wo, repairer, verifier);
    }

    private static readonly string[] Confirmations = ["Guards reinstalled", "Safety devices reactivated", "Maintenance equipment removed"];

    /// <summary>The repairer records the three confirmation items (the named ones failed, the rest passed).</summary>
    private async Task ConfirmAsync(Rts r, params string[] failed)
    {
        foreach (var label in Confirmations)
        {
            await R9Calc.OkAsync(await R6Q.RecordStepAsync(r.Repairer.Client, r.Wo, await StepAsync(fx, r.E.Org, r.Wo, label), failed.Contains(label) ? "failed" : "passed"),
                $"{label} recorded");
        }
    }

    /// <summary>The repairer completes through the closeout (separate verifier required: the asset is out of service on this order and safety critical).</summary>
    private async Task CompleteAsync(Rts r)
    {
        Now = Chi(2027, 5, 6, 8);
        await R6aQa.OkOrCreatedAsync(await R6aQa.CompleteViaCloseoutAsync(r.Repairer.Client, r.Wo, "found"), "the repairer completes the order");
        Assert.Equal("separate_verifier", (string?)(await R6aQa.CloseoutRowAsync(fx, r.E.Org, r.Wo))["verification_mode"]);
        Now = Chi(2027, 5, 6, 9);
    }

    private Task<string> OrderStatusAsync(Rts r) =>
        fx.AsAppAsync(r.E.Org, c => Sql.ScalarAsync<string>(c, "SELECT status FROM app.work_order WHERE id = @w", ("w", r.Wo)));

    /// <summary>C1: nothing of the verify persisted (order completed, no verifier signature, no in_service event, no returned_to_service row), the asset out of service.</summary>
    private async Task NothingReturnedAsync(Rts r, string what)
    {
        Assert.True(await AssetStatusAsync(fx, r.E.Org, r.Asset) == "out_of_service", $"{what}: the asset stays out of service");
        Assert.True(await OrderStatusAsync(r) == "completed", $"{what}: the order stays completed (not closed)");
        Assert.True(await R6aQa.CloseoutSignaturesAsync(fx, r.E.Org, r.Wo, "verifier") == 0L, $"{what}: no verifier signature is kept");
        Assert.DoesNotContain(await StatusEventsAsync(fx, r.E.Org, r.Asset), x => x.StartsWith("in_service|", StringComparison.Ordinal));
        Assert.True(await R6aQa.AuditAsync(fx, r.E.Org, CloseoutReturned, r.Wo) == 0L, $"{what}: no workorders.closeout.returned_to_service row");
    }

    [Fact] // D-5 / SAF-61-AC3 / S38 (Tier 1 candidate): "Safety devices reactivated" recorded failed, both people designated -> verify 409 return_confirmation_incomplete naming it, one refusal row, nothing returned
    public async Task D5_GivenFailedConfirmation_WhenVerifiedAndClosed_ThenGateRefusesAndNothingReturned()
    {
        var r = await OutOnOrderAsync("d5conf", crane: true, designatedRepairer: true, designatedVerifier: true);
        await ConfirmAsync(r, "Safety devices reactivated");
        await CompleteAsync(r);

        await R9Calc.RefusedAsync(await R6aQa.VerifyAsync(r.Verifier.Client, r.Wo), 409, ConfirmationIncomplete, "Safety devices reactivated", "verify and close with a confirmation failed");
        await NothingReturnedAsync(r, "confirmation failed");
        Assert.Equal(1L, await AuditNamingAsync(fx, r.E.Org, RtsRefused, r.Asset));
        Assert.Equal(0L, await AuditNamingAsync(fx, r.E.Org, RtsPassed, r.Asset));
    }

    [Theory] // D-5 / SAF-61-AC2 / S38 (Tier 1 candidate): all three confirmations passed, but the repairer (a doer) or the verifier (the signer) holds no Designated person -> verify 409 qualification_required naming that person, one refusal row, nothing returned
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task D5_GivenUndesignatedDoerOrSigner_WhenVerifiedAndClosed_ThenQualificationRequiredAndNothingReturned(bool designatedRepairer, bool designatedVerifier)
    {
        var r = await OutOnOrderAsync("d5q" + (designatedRepairer ? "v" : "r"), crane: true, designatedRepairer, designatedVerifier);
        await ConfirmAsync(r);
        await CompleteAsync(r);
        var unqualified = designatedRepairer ? r.Verifier : r.Repairer;

        await R9Calc.RefusedAsync(await R6aQa.VerifyAsync(r.Verifier.Client, r.Wo), 409, QualificationRequired, unqualified.Name, "verify and close by or after an undesignated person");
        await NothingReturnedAsync(r, "undesignated " + (designatedRepairer ? "verifier" : "repairer"));
        Assert.Equal(1L, await AuditNamingAsync(fx, r.E.Org, RtsRefused, r.Asset));
    }

    [Fact] // D-5 / SAF-61-AC3: all three confirmations passed, repairer and verifier designated -> verify and close succeeds: crane in service, order closed, gate_passed once, returned_to_service once, no refusal
    public async Task D5_GivenEverythingPassed_WhenVerifiedAndClosed_ThenReturnedAndGatePassed()
    {
        var r = await OutOnOrderAsync("d5ok", crane: true, designatedRepairer: true, designatedVerifier: true);
        await ConfirmAsync(r);
        await CompleteAsync(r);

        await R9Calc.OkAsync(await R6aQa.VerifyAsync(r.Verifier.Client, r.Wo), "verify and close");
        Assert.Equal("in_service", await AssetStatusAsync(fx, r.E.Org, r.Asset));
        Assert.Equal("closed", await OrderStatusAsync(r));
        Assert.Equal(1L, await AuditNamingAsync(fx, r.E.Org, RtsPassed, r.Asset));
        Assert.Equal(0L, await AuditNamingAsync(fx, r.E.Org, RtsRefused, r.Asset));
        Assert.Equal(1L, await R6aQa.AuditAsync(fx, r.E.Org, CloseoutReturned, r.Wo));
    }

    [Fact] // D-5 sibling: a truck (class without a confirmation template or a block-at-signing requirement), nobody designated -> verify and close returns it as before, no refusal row
    public async Task D5_Sibling_GivenTruckWithoutGateData_WhenVerifiedAndClosed_ThenReturnedAsBefore()
    {
        var r = await OutOnOrderAsync("d5truck", crane: false, designatedRepairer: false, designatedVerifier: false);
        Assert.DoesNotContain(await StepsAsync(fx, r.E.Org, r.Wo), s => Confirmations.Contains(s.Label));
        await CompleteAsync(r);

        await R9Calc.OkAsync(await R6aQa.VerifyAsync(r.Verifier.Client, r.Wo), "verify and close the truck order");
        Assert.Equal("in_service", await AssetStatusAsync(fx, r.E.Org, r.Asset));
        Assert.Equal("closed", await OrderStatusAsync(r));
        Assert.Equal(0L, await AuditNamingAsync(fx, r.E.Org, RtsRefused, r.Asset));
        Assert.Equal(1L, await R6aQa.AuditAsync(fx, r.E.Org, CloseoutReturned, r.Wo));
    }

    [Fact] // D-5 cross-organization: Bravo's administrator verifying Alpha's completed crane order -> 404, Alpha's crane out of service, the order completed, no gate row of either kind
    public async Task D5_CrossOrg_GivenOtherOrganization_WhenVerifies_ThenNotFoundAndNothingWritten()
    {
        var r = await OutOnOrderAsync("d5x", crane: true, designatedRepairer: true, designatedVerifier: true);
        await ConfirmAsync(r);
        await CompleteAsync(r);
        var bravo = await BravoAsync(fx, "r4c-d5x");

        await R9Calc.RefusedAsync(await R6aQa.VerifyAsync(bravo, r.Wo, rvFrom: r.Verifier.Client), 404, null, null, "Bravo verifies Alpha's order");
        await NothingReturnedAsync(r, "cross-organization verify");
        Assert.Equal(0L, await AuditNamingAsync(fx, r.E.Org, RtsRefused, r.Asset));
        Assert.Equal(0L, await AuditNamingAsync(fx, r.E.Org, RtsPassed, r.Asset));
    }

    // ============================================================================ D-3: asset detail idle data = the recorded idle date

    [Fact] // D-3 (Tier 1 candidate): standby entered 2027-03-12 with idle date 2027-01-15 -> GET /assets/{id} idleSince 2027-01-15, idleDays 56; readiness and the idle list agree
    public async Task D3_GivenRecordedIdleDate_WhenDetailRead_ThenIdleSinceAndDaysFromIt()
    {
        var e = await WorldAsync(fx, "r4cd3", Chi(2027, 3, 12, 9));
        var crane = await AssetAsync(fx, e, e.Crane, "Crane CR-31", "CR31");
        await R9Calc.OkAsync(await StatusAsync(e.X.AdminA, crane, "standby", "2027-01-15"), "standby with the idle date 2027-01-15");

        var detail = await R4Assets.DetailAsync(e.X.AdminA, crane);
        Assert.Equal("2027-01-15", (string?)detail["idleSince"]);
        Assert.Equal(56, (int?)detail["idleDays"]); // 2027-01-15 to 2027-03-12 (site-local)
        var readiness = await R9Calc.OkAsync(await ReadinessAsync(e.X.AdminA, crane), "GET return-readiness");
        Assert.Equal((string?)readiness["idleSince"], (string?)detail["idleSince"]);

        var idle = R9Calc.Items((await R9Calc.OkAsync(await e.X.AdminA.GetAsync($"{AssetsApi}/idle?siteId={e.Site}"), "GET /assets/idle"))["items"]);
        var row = Assert.Single(idle, x => (string?)x["assetId"] == crane.ToString());
        Assert.Equal("2027-01-15", (string?)row["idleSince"]);
        Assert.Equal(56, (int?)row["idleDays"]);
    }

    [Fact] // D-3 sibling: standby without an explicit idle date (a person; default the site-local today) -> idleSince today, 0 days; readiness agrees; a later day counts from it
    public async Task D3_Sibling_GivenDefaultIdleDate_WhenDetailRead_ThenToday()
    {
        var e = await WorldAsync(fx, "r4cd3s", Chi(2027, 3, 12, 9));
        var crane = await AssetAsync(fx, e, e.Crane, "Crane CR-32", "CR32");
        await R9Calc.OkAsync(await StatusAsync(e.X.AdminA, crane, "standby"), "standby without an idle date");

        var detail = await R4Assets.DetailAsync(e.X.AdminA, crane);
        Assert.Equal("2027-03-12", (string?)detail["idleSince"]);
        Assert.Equal(0, (int?)detail["idleDays"]);
        Assert.Equal("2027-03-12", (string?)(await R9Calc.OkAsync(await ReadinessAsync(e.X.AdminA, crane), "GET return-readiness"))["idleSince"]);
        Now = Chi(2027, 3, 20, 9);
        Assert.Equal(8, (int?)(await R4Assets.DetailAsync(e.X.AdminA, crane))["idleDays"]);
    }

    [Fact] // D-3 cross-organization: Bravo reading Alpha's standby crane (detail and readiness) -> 404 with the unknown-asset body, no idle date leaked
    public async Task D3_CrossOrg_GivenOtherOrganization_WhenDetailOrReadinessRead_ThenNotFound()
    {
        var e = await WorldAsync(fx, "r4cd3x", Chi(2027, 3, 12, 9));
        var crane = await AssetAsync(fx, e, e.Crane, "Crane CR-33", "CR33");
        await R9Calc.OkAsync(await StatusAsync(e.X.AdminA, crane, "standby", "2027-01-15"), "standby with the idle date");
        var bravo = await BravoAsync(fx, "r4c-d3x");

        var unknown = await UnknownAssetBodyAsync(bravo, id => $"{AssetsApi}/{id}");
        var detail = await NotFoundAsync(await bravo.GetAsync($"{AssetsApi}/{crane}"), "Bravo reads Alpha's crane");
        Assert.Equal(unknown, detail);
        var readiness = await NotFoundAsync(await ReadinessAsync(bravo, crane), "Bravo reads Alpha's readiness");
        Assert.DoesNotContain("2027-01-15", readiness, StringComparison.Ordinal);
    }

    // ============================================================================ D-1: equipment content on without energy control

    [Fact] // D-1: an organization where energy control was never switched on switches each R4 equipment file on at Plant 1 -> succeeds; the meaning its certification slot uses is in the list; the classes are materialized
    public async Task D1_GivenNoEnergyControl_WhenEquipmentSwitchedOn_ThenSucceeds()
    {
        var x = await R12Pack.OrgAsync(fx, "r4cd1", Chi(2027, 3, 1, 9));
        await R12Rec.ShippedLoadedAsync(fx);
        foreach (var (pack, confirmations) in R4Packs())
        {
            var id = await R12Pack.PackIdAsync(fx, pack);
            await R9Calc.OkAsync(await R12Pack.SwitchAsync(x.AdminA, id, "on", x.South, "Plant 1 runs overhead cranes only", confirmations), $"{pack} on at Plant 1 without energy control");
        }

        Assert.Equal(1L, await MeaningCountAsync(x.Org, "certified"));
        await ClassAsync(fx, x.Org, CraneClass);
        await ClassAsync(fx, x.Org, HookClass);
    }

    [Fact] // D-1 sibling: energy control on first, then the equipment content (the integration world) -> still succeeds and the shared meaning is not duplicated
    public async Task D1_Sibling_GivenEnergyControlFirst_WhenEquipmentSwitchedOn_ThenOneMeaning()
    {
        var e = await WorldAsync(fx, "r4cd1s", Chi(2027, 3, 1, 9));
        Assert.Equal(1L, await MeaningCountAsync(e.Org, "certified"));
        await ClassAsync(fx, e.Org, CraneClass);
    }

    [Fact] // D-1 cross-organization: Alpha switching the equipment content on (no energy control) gives Bravo no crane class and no new meaning
    public async Task D1_CrossOrg_GivenAlphaSwitchedOn_WhenBravoRead_ThenNothingMaterialized()
    {
        var x = await R12Pack.OrgAsync(fx, "r4cd1x", Chi(2027, 3, 1, 9));
        var bravo = await R12Pack.OrgAsync(fx, "r4cd1xb", Chi(2027, 3, 1, 9));
        await R12Rec.ShippedLoadedAsync(fx);
        var certifiedBefore = await MeaningCountAsync(bravo.Org, "certified");
        foreach (var (pack, confirmations) in R4Packs())
        {
            var id = await R12Pack.PackIdAsync(fx, pack);
            await R9Calc.OkAsync(await R12Pack.SwitchAsync(x.AdminA, id, "on", x.South, "Plant 1 runs overhead cranes only", confirmations), $"{pack} on at Alpha");
        }

        var name = "overhead crane";
        Assert.Equal(0L, await fx.CountAsync(bravo.Org, "SELECT count(*) FROM app.asset_class WHERE name_normalized = @n", ("n", name)));
        Assert.Equal(certifiedBefore, await MeaningCountAsync(bravo.Org, "certified"));
    }

    private Task<long> MeaningCountAsync(Guid org, string code) => fx.CountAsync(org, """
        SELECT count(*) FROM app.config_list_value v JOIN app.config_list l ON l.org_id = v.org_id AND l.id = v.list_id
        WHERE l.name_normalized = 'signature meaning' AND v.code = @c
        """, ("c", code));

    // ============================================================================ D-2: certification linked to the hook, identifier prefilled

    private static Dictionary<string, object?> CertFields() => new() { ["inspected_on"] = "2027-03-31", ["result"] = "pass" };

    private static readonly string[] SignerVerbs = ["pack_records.view", "pack_records.create", "pack_records.edit", "pack_records.sign", "assets.view"];

    [Fact] // D-2 / SAF-59-AC1: a certification created with assetId = hook HK-41 (serial H-990041) -> the record names the hook (assetId) and item_identifier is H-990041
    public async Task D2_GivenHookAsset_WhenCertificationCreated_ThenLinkedAndIdentifierPrefilled()
    {
        var e = await WorldAsync(fx, "r4cd2", Chi(2027, 3, 31, 9));
        var crane = await AssetAsync(fx, e, e.Crane, "Crane CR-41", "CR41");
        var hook = await AssetAsync(fx, e, e.Hook, "Hook HK-41", "HK41", serial: "H-990041", parent: crane);
        var joseph = await R4P.PersonAsync(fx, e.X, "Joseph", [e.Site], SignerVerbs);

        var created = await R9Calc.OkAsync(await R2Pack.CreateAsync(joseph.Client, R2Pack.RecordBody(Certification, e.Site, "Hook HK-41 monthly", CertFields(), hook)), "create the hook certification");
        var rec = R9Calc.Id(created);
        var read = await R2Pack.GetAsync(joseph.Client, rec);
        Assert.Equal(hook.ToString(), (string?)read["assetId"]);
        Assert.Equal("H-990041", R2Pack.Field(read, "item_identifier"));
        Assert.Equal([hook.ToString()], await fx.AsAppAsync(e.Org, c => Sql.RowsAsync(c, "SELECT coalesce(asset_id::text, '') FROM app.pack_record WHERE id = @r", ("r", rec))));
    }

    [Fact] // D-2 sibling: a chain without a serial -> linked to the chain, item_identifier left empty (required only at certify, SAF-59-AC2)
    public async Task D2_Sibling_GivenChainWithoutSerial_WhenCertificationCreated_ThenLinkedIdentifierEmpty()
    {
        var e = await WorldAsync(fx, "r4cd2s", Chi(2027, 3, 31, 9));
        var crane = await AssetAsync(fx, e, e.Crane, "Crane CR-42", "CR42");
        var chain = await AssetAsync(fx, e, e.Chain, "Chain CH-42", "CH42", parent: crane);
        var joseph = await R4P.PersonAsync(fx, e.X, "Joseph", [e.Site], SignerVerbs);

        var rec = R9Calc.Id(await R9Calc.OkAsync(await R2Pack.CreateAsync(joseph.Client, R2Pack.RecordBody(Certification, e.Site, "Chain CH-42 monthly", CertFields(), chain)), "create the chain certification"));
        var read = await R2Pack.GetAsync(joseph.Client, rec);
        Assert.Equal(chain.ToString(), (string?)read["assetId"]);
        Assert.True(string.IsNullOrEmpty(R2Pack.Field(read, "item_identifier")), "no serial: the identifier stays empty");
    }

    [Fact] // D-2 cross-organization: Bravo (equipment content on) creating a certification naming Alpha's hook -> refused 404 or 422, no record in either organization, Alpha's serial never echoed
    public async Task D2_CrossOrg_GivenOtherOrganizationsHook_WhenCertificationCreated_ThenRefusedAndNothingCreated()
    {
        var e = await WorldAsync(fx, "r4cd2x", Chi(2027, 3, 31, 9));
        var crane = await AssetAsync(fx, e, e.Crane, "Crane CR-43", "CR43");
        var hook = await AssetAsync(fx, e, e.Hook, "Hook HK-43", "HK43", serial: "H-990043", parent: crane);
        var b = await WorldAsync(fx, "r4cd2xb", Chi(2027, 3, 31, 9));

        var res = await R2Pack.CreateAsync(b.X.AdminA, R2Pack.RecordBody(Certification, b.Site, "Foreign hook", CertFields(), hook));
        var body = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode is HttpStatusCode.NotFound or (HttpStatusCode)422, $"Bravo names Alpha's hook: expected 404/422, got {(int)res.StatusCode}: {body}");
        Assert.DoesNotContain("H-990043", body, StringComparison.Ordinal);
        Assert.Equal(0L, await fx.CountAsync(b.Org, "SELECT count(*) FROM app.pack_record WHERE title = 'Foreign hook'"));
        Assert.Equal(0L, await fx.CountAsync(e.Org, "SELECT count(*) FROM app.pack_record WHERE asset_id = @h", ("h", hook)));
    }

    // ============================================================================ O-3: the shipped truck class is portable

    [Fact] // O-3: the materialized Powered industrial truck class is portable; a qualified holder checks a truck out (201) without anyone editing the class
    public async Task O3_GivenShippedTruckClass_WhenCheckedOut_ThenPortableAndCreated()
    {
        var e = await WorldAsync(fx, "r4co3", Chi(2027, 3, 15, 7));
        Assert.True(await PortableAsync(e.Org, e.Truck), "the materialized truck class is portable (shipped data)");
        var luc = await R4P.PersonAsync(fx, e.X, "Luc", [e.Site], "assets.view", "custody.view", "custody.create", "checklists.execute");
        await HoldsAsync(e.X.AdminA, luc.Id, await QualTypeAsync(fx, e.Org, TruckOperator), "2027-01-20", "2030-01-20", evaluated: "2027-01-20");
        var truck = await AssetAsync(fx, e, e.Truck, "Truck T-031", "T031");

        var res = await CheckOutAsync(luc.Client, truck, luc.Id, null);
        Assert.True(res.StatusCode == HttpStatusCode.Created, $"check-out of a truck of the shipped class: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
    }

    [Fact] // O-3 sibling: the shipped crane class stays not portable -> check-out 422 custody_not_portable
    public async Task O3_Sibling_GivenCraneClass_WhenCheckedOut_ThenNotPortable()
    {
        var e = await WorldAsync(fx, "r4co3s", Chi(2027, 3, 15, 7));
        Assert.False(await PortableAsync(e.Org, e.Crane), "the crane class is not portable");
        var crane = await AssetAsync(fx, e, e.Crane, "Crane CR-51", "CR51");
        await R9Calc.RefusedAsync(await CheckOutAsync(e.X.AdminA, crane, e.X.AdminAId, null), 422, "custody_not_portable", null, "check-out of a crane");
    }

    [Fact] // O-3 cross-organization: Bravo's administrator checking out Alpha's truck -> 404, no custody row in Alpha
    public async Task O3_CrossOrg_GivenOtherOrganization_WhenChecksOut_ThenNotFound()
    {
        var e = await WorldAsync(fx, "r4co3x", Chi(2027, 3, 15, 7));
        var truck = await AssetAsync(fx, e, e.Truck, "Truck T-032", "T032");
        var bravo = await R12Pack.OrgAsync(fx, "r4co3xb", Now);
        await R9Calc.RefusedAsync(await CheckOutAsync(bravo.AdminA, truck, bravo.AdminAId, null), 404, null, null, "Bravo checks out Alpha's truck");
        Assert.Equal(0L, await fx.CountAsync(e.Org, "SELECT count(*) FROM app.custody_record WHERE asset_id = @a", ("a", truck)));
    }

    private Task<bool> PortableAsync(Guid org, Guid cls) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<bool>(c, "SELECT is_portable FROM app.asset_class WHERE id = @c", ("c", cls)));
}
