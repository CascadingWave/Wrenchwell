using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run14.R14;
using static Wrenchwell.Tests.Integration.Run14.R14R2;
using static Wrenchwell.Tests.Integration.Run14.R14R3;
using static Wrenchwell.Tests.Integration.Run14.R14R4;
using static Wrenchwell.Tests.Integration.Run14.R14R5;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run14;

/// <summary>
/// Run 14 R5, REF-50 (red first, PARTIAL; RR19, RR1, RR13, RR22; spec 2.3, 2.5, 4): the ALD is an asset of class refrigerant_ald (type and
/// install date required), two regulated PMs ref_ald_audit and ref_ald_calibration activated on ald_install_date (activation_date_source,
/// G10) and completed by the signed ald_audit_record / ald_calibration_record (completion_sources); coverage is an app.asset_coupling of a
/// ref_ald_coupling_kinds kind with the covered portion in the note; the advisory is the served source pack_ald_advisory under report
/// ref_ald_advisory. QA seams beyond the R14R5 header: the advisory is read through the existing GET /reports/compliance/{code} (R4
/// ComplianceRowsAsync) and its rows carry the appliance id with the wording; the tracker is GET /scheduling/inspections?tab=tracker&amp;assetId=.
/// Dates: the entries' "2025", "2026", "2027", "2028" are Y - 2, Y - 1, Y, Y + 1 (V1).
/// </summary>
public sealed class RefrigerantR5Ref50Tests(TestDatabase fx)
{
    private const string LateReason = "Entered from the paper service log";

    /// <summary>An ALD record dated <paramref name="on"/> signed by the technician, with a late reason (dates before the scenario day are late entries).</summary>
    private async Task<Guid> SignedAldRecordAsync(W w, R2Pack.Person tech, Guid ald, string type, DateOnly on, DateTimeOffset now)
    {
        Now = now;
        var fields = AldRecordFields(ald, tech.Id, on);
        fields["late_reason"] = LateReason;
        var rec = await NewRecOkAsync(tech.Client, type, w.Plant1, ald, fields, $"the {type} draft of {Ds(on)}");
        await SignRecOkAsync(fx, tech, rec, 1, $"{tech.Name} signs the {type} of {Ds(on)}");
        return rec;
    }

    private Task<List<Inst>> AuditInstAsync(Guid org, Guid ald) => InstancesAsync(fx, org, ald, AldAuditType);

    private Task<List<Inst>> CalibrationInstAsync(Guid org, Guid ald) => InstancesAsync(fx, org, ald, AldCalibrationType);

    [Fact] // REF-50-AC1: ALD-7 installed 2025-11-01, audit signed 2027-11-02, calibration signed 2026-11-10, today 2027-12-10: the calibration shows overdue since 2027-11-10, the audit current until 2028-11-02, and the regulatory tracker lists the calibration instance as overdue
    public async Task REF50_AC1_GivenCalibration13MonthsAgo_WhenPanelAndTrackerRead_ThenOverdue()
    {
        var l = await LeakWorldAsync(fx, "50a1");
        var ald = await AldAsync(fx, l.W, "ALD-7", Ds(Date(11, 1, -2)));
        var tanya = await TanyaAsync(fx, l);
        await SignedAldRecordAsync(l.W, tanya, ald, AldCalibrationType, Date(11, 10, -1), T(Date(1, 5), 10));
        await SignedAldRecordAsync(l.W, tanya, ald, AldAuditType, Date(11, 2), T(Date(11, 2), 15));
        var calibration = (await CalibrationInstAsync(l.Org, ald)).Single();
        var audit = (await AuditInstAsync(l.Org, ald)).Single();
        Assert.Equal(Ds(Date(11, 10)), calibration.HardMax);
        Assert.Equal(Ds(Date(11, 2, 1)), audit.HardMax);
        Assert.Equal(Ds(Date(11, 2)), audit.LastCompletion);
        await Run4.R4Pm.SweepAsync(l.Org, T(Date(12, 10), 6));
        Now = T(Date(12, 10), 9);
        Assert.Equal("overdue", (await CalibrationInstAsync(l.Org, ald)).Single().State);
        Assert.NotEqual("overdue", (await AuditInstAsync(l.Org, ald)).Single().State);
        var tracker = await R9Calc.OkAsync(await l.Dana.GetAsync($"{Inspections}?tab=tracker&assetId={ald}"), "GET the regulatory tracker of ALD-7");
        var row = R9Calc.Items(tracker).FirstOrDefault(r => r.ToJsonString().Contains(calibration.Id.ToString(), StringComparison.Ordinal));
        Assert.True(row is not null, "the tracker lists the calibration instance (regulatory true): " + tracker.ToJsonString());
        Assert.Contains("overdue", row!.ToJsonString(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // REF-50-AC2: RC-501 (commercial, 1,600 lb, no ALD) is listed with "no ALD recorded" and install-by information, RC-502 (1,400 lb) is not, RC-503 (charge blank) is in the group "full charge unknown, advisory not evaluated"; coupling an ALD to RC-501 removes it; no string says non-compliant or required
    public async Task REF50_AC2_GivenLargeCommercialWithoutAld_WhenAdvisoryRun_ThenListedWithWording()
    {
        var l = await LeakWorldAsync(fx, "50a2", category: Commercial, charge: "1600.000");
        var rc501 = l.A;
        var rc502 = await LeakApplianceAsync(fx, l.W, "RC-502 circuit", "1400.000", "rule_84_106", Commercial);
        var rc503 = await LeakApplianceAsync(fx, l.W, "RC-503 circuit", null, "rule_84_106", Commercial);
        var text = await ComplianceRowsAsync(l.Dana, AdvisoryReport);
        Assert.Contains(rc501.ToString(), text, StringComparison.Ordinal);
        Assert.Contains("no ALD recorded", text, StringComparison.Ordinal);
        Assert.Contains("install", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(rc502.ToString(), text, StringComparison.Ordinal);
        Assert.Contains(rc503.ToString(), text, StringComparison.Ordinal);
        Assert.Contains("full charge unknown, advisory not evaluated", text, StringComparison.Ordinal);
        foreach (var word in new[] { "non-compliant", "noncompliant", "required", "compliant" }) Assert.DoesNotContain(word, text, StringComparison.OrdinalIgnoreCase);

        var ald = await AldAsync(fx, l.W, "ALD-501", Ds(Date(11, 1, -1)));
        await R12Rec.CreatedAsync(await CoverAsync(fx, l.Dana, l.Org, ald, rc501, Ds(Date(1, 2))), "couple the ALD to RC-501");
        Assert.DoesNotContain(rc501.ToString(), await ComplianceRowsAsync(l.Dana, AdvisoryReport), StringComparison.Ordinal);
    }

    [Fact] // REF-50-AC3: an ALD registered after its install date: the audit and calibration first due one year after ald_install_date (activation_date_source), not one year after registration; an ALD without an install date is 422 required_field (the creation-date fallback applies only to rows provisioned without the date and is not reachable through the form)
    public async Task REF50_AC3_GivenInstallBeforeRegistration_WhenInstancesCreated_ThenDueFromInstall()
    {
        var l = await LeakWorldAsync(fx, "50a3");
        Now = T(Date(1, 2), 11);
        var ald = await AldAsync(fx, l.W, "ALD-7", Ds(Date(11, 1, -1)));
        foreach (var inst in new[] { (await AuditInstAsync(l.Org, ald)).Single(), (await CalibrationInstAsync(l.Org, ald)).Single() })
        {
            Assert.Equal(Ds(Date(11, 1, -1)), inst.Activated);
            Assert.Equal(Ds(Date(11, 1)), inst.HardMax);
            Assert.NotEqual(Ds(Date(1, 2, 1)), inst.HardMax);
        }

        var none = await NewAldAsync(fx, l.W, "ALD-8", null);
        // QA H23 (disclosed seam fix, Developer relay): the on-disk convention for a missing class required field at asset create is the
        // 422 validation problem with errors keyed by the field (ClassPackRules.CheckRequired; FleetR1Flt12Tests AC1), not a code
        // required_field; the entry's "422 required_field" is that refusal. Asserted: 422, the validation problem, an error naming the field.
        var noneBody = await BodyAsync(none);
        Assert.True((int)none.StatusCode == 422 && noneBody.Contains("urn:wrenchwell:problem:validation", StringComparison.Ordinal), $"an ALD without ald_install_date: 422 validation, got {(int)none.StatusCode}: {noneBody}");
        var errors = System.Text.Json.Nodes.JsonNode.Parse(noneBody)?["errors"]?.ToJsonString() ?? string.Empty;
        Assert.True(errors.Contains(AldInstallDate, StringComparison.Ordinal) || errors.Contains("aldInstallDate", StringComparison.Ordinal), "the errors name ald_install_date: " + errors);
    }

    [Fact] // REF-50-AC4: Tanya signs an ald_audit_record performed 2027-11-02: only the audit instance completes (scheduling.pmcycle.completed_by_record), the calibration stays due; a performed_on in the future is 422 pm_performed_date_in_future and nothing completes
    public async Task REF50_AC4_GivenBothDue_WhenAuditSigned_ThenOnlyAuditCompletes()
    {
        var l = await LeakWorldAsync(fx, "50a4");
        var ald = await AldAsync(fx, l.W, "ALD-7", Ds(Date(11, 1, -2)));
        var tanya = await TanyaAsync(fx, l);
        var calBefore = (await CalibrationInstAsync(l.Org, ald)).Single();
        var rec = await SignedAldRecordAsync(l.W, tanya, ald, AldAuditType, Date(11, 2), T(Date(11, 2), 15));
        var audit = (await AuditInstAsync(l.Org, ald)).Single();
        Assert.Equal(Ds(Date(11, 2)), audit.LastCompletion);
        Assert.Equal(1L, await CompletedCyclesAsync(fx, l.Org, audit.Id));
        Assert.Equal(1L, await AuditNamingAsync5(fx, l.Org, CycleCompletedByRecord, rec));
        var cal = (await CalibrationInstAsync(l.Org, ald)).Single();
        Assert.Equal(0L, await CompletedCyclesAsync(fx, l.Org, cal.Id));
        Assert.Equal(calBefore.HardMax, cal.HardMax);

        Now = T(Date(11, 3), 9);
        var fields = AldRecordFields(ald, tanya.Id, Date(11, 4));
        var future = await NewRecOkAsync(tanya.Client, AldCalibrationType, l.W.Plant1, ald, fields, "a calibration dated tomorrow");
        await IsCodeAsync(await SignRecAsync(fx, tanya, future), 422, PerformedFuture, "performed_on in the future");
        Assert.Equal(0L, await CompletedCyclesAsync(fx, l.Org, cal.Id));
        Assert.Equal(0L, await LockedAsync(fx, l.Org, future));
    }

    [Fact] // REF-50-AC5: Hannah (assets.edit at both sites) couples ALD-7 to RC-204 from 2026-05-01 with note "evaporator section only": saved, assets.coupling.started; an overlapping second coupling of the pair is 409; a user with assets.edit at one site only is 403
    public async Task REF50_AC5_GivenAldAndAppliance_WhenCoupled_ThenPeriodAndOverlapRule()
    {
        var l = await LeakWorldAsync(fx, "50a5", alsoPlant2: true);
        var ald = await AldAsync(fx, l.W, "ALD-7", Ds(Date(11, 1, -2)), l.W.Plant2);
        var hannah = await WithVerbsAsync(fx, l.W, "Hannah", [l.W.Plant1, l.W.Plant2], "assets.view", "assets.edit", "refrigerant.view");
        var pete = await WithVerbsAsync(fx, l.W, "Pete", [l.W.Plant1], "assets.view", "assets.edit", "refrigerant.view");
        var before = await AuditAsync(fx, l.Org, CouplingStarted);
        var first = await R12Rec.CreatedAsync(await CoverAsync(fx, hannah.Client, l.Org, ald, l.A, Ds(Date(5, 1, -1))), "Hannah couples ALD-7 to RC-204");
        Assert.Equal(before + 1, await AuditAsync(fx, l.Org, CouplingStarted));
        Assert.Contains("evaporator section only", first.ToJsonString() + await fx.AsAppAsync(l.Org, c => Sql.ScalarAsync<string>(c,
            "SELECT coalesce((SELECT string_agg(coalesce(note, ''), '|') FROM app.asset_coupling WHERE asset_lo_id = @a OR asset_hi_id = @a), '')", ("a", ald))), StringComparison.Ordinal); // H25 disclosed: the pair columns are asset_lo_id and asset_hi_id (Run 9 M-PEN-41)
        Is(await CoverAsync(fx, hannah.Client, l.Org, ald, l.A, Ds(Date(6, 1, -1))), HttpStatusCode.Conflict, "an overlapping coupling of the same pair");
        Is(await CoverAsync(fx, pete.Client, l.Org, ald, l.A, Ds(Date(1, 1, 1))), HttpStatusCode.Forbidden, "assets.edit at one site only");
    }

    [Fact] // REF-50-AC6: Bravo's administrator and an Alpha viewer at another site reading ALD-7, the advisory and signing an audit record get the unknown-id 404 body and see no ALD tag in the advisory; NC1 an Alpha user at Plant 1 reads 200, NC2 Tanya signs an audit 200
    public async Task REF50_AC6_GivenOtherOrgAndSite_WhenReadingAndSigning_ThenSame404()
    {
        var l = await LeakWorldAsync(fx, "50a6", category: Commercial, charge: "1600.000", alsoPlant2: true);
        var ald = await AldAsync(fx, l.W, "ALD-7", Ds(Date(11, 1, -2)));
        var tanya = await TanyaAsync(fx, l);
        Now = T(Date(1, 5), 10);
        var draft = await NewRecOkAsync(tanya.Client, AldAuditType, l.W.Plant1, ald, AldRecordFields(ald, tanya.Id, Date(1, 5)), "the audit draft");
        var bravo = await BravoWorldAsync(fx, "50a6");
        var other = await WithVerbsAsync(fx, l.W, "Otto", [l.W.Plant2], "assets.view", "refrigerant.view", "refrigerant.create", "reports.view", "pack_records.view", "pack_records.sign");
        foreach (var (who, client) in new[] { ("Bravo", bravo.Dana), ("Otto", other.Client) })
        {
            await SameNotFoundAsync(() => client.GetAsync($"{R14.Assets}/{Guid.CreateVersion7()}"), () => client.GetAsync($"{R14.Assets}/{ald}"), $"{who} reads ALD-7");
            await SameNotFoundAsync(() => R3Sig.PostSigAsync(client, Guid.CreateVersion7(), R3Sig.SigBody(1, 1, fx.Password, null)),
                () => R3Sig.PostSigAsync(client, draft, R3Sig.SigBody(1, 1, fx.Password, null)), $"{who} signs the audit record");
            var report = await client.GetAsync($"{Compliance}/{AdvisoryReport}?page=1&pageSize=200");
            var text = await BodyAsync(report);
            Assert.DoesNotContain(ald.ToString(), text, StringComparison.Ordinal);
            Assert.DoesNotContain(l.A.ToString(), text, StringComparison.Ordinal);
        }

        await R9Calc.OkAsync(await l.Dana.GetAsync($"{R14.Assets}/{ald}"), "NC1: an Alpha user at Plant 1 reads ALD-7");
        await SignRecOkAsync(fx, tanya, draft, 1, "NC2: Tanya signs the audit");
    }

    [Fact] // REF-50-AC7 (content half; the code scan that nothing in Calculations, Retention or Scheduling compares a reading with the figures is the structural class Run14RoundR5Tests): the shipped ref_ald_sensor_checklist is a starter, its figures are text items each with a citation, and the ALD rule set carries relief_requires and advisory_min_full_charge_lb with citations
    public void REF50_AC7_GivenShippedChecklist_WhenRead_ThenFiguresAreTextWithCitation()
    {
        var root = HvacRoot();
        Assert.Equal(ContentVersionR5, (string?)root["pack"]?["version"] ?? (string?)root["pack"]?["content_version"]);
        var checklist = Item(root, "checklist_templates", AldChecklist);
        Assert.Contains("starter", checklist.ToJsonString(), StringComparison.OrdinalIgnoreCase);
        var items = (checklist["items"] as JsonArray)?.OfType<JsonObject>().ToList() ?? [];
        Assert.True(items.Count > 0, "spec 2.3: the sensor checklist has items: " + checklist.ToJsonString());
        foreach (var i in items)
        {
            Assert.True(i["citation"] is JsonValue, "each sensor figure item carries a citation: " + i.ToJsonString());
            Assert.DoesNotContain("threshold", i.Select(p => p.Key));
            Assert.DoesNotContain("min", i.Select(p => p.Key));
            Assert.DoesNotContain("max", i.Select(p => p.Key));
        }

        Assert.Contains(items, i => i.ToJsonString().Contains("ppm", StringComparison.OrdinalIgnoreCase));
        var ald = Items(root, "ruleSets").FirstOrDefault(r => ((string?)r["name"] ?? (string?)r["code"]) == "refrigerant.rule.84_106.ald");
        Assert.True(ald is not null, "spec 2.3: the ruleSet refrigerant.rule.84_106.ald ships");
        var text = ald!.ToJsonString();
        foreach (var key in new[] { "advisory_min_full_charge_lb", "relief_requires", "install_by", "citation" }) Assert.Contains(key, text, StringComparison.Ordinal);
    }
}
