using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13.F13;
using static Wrenchwell.Tests.Integration.Run13.F3;
using static Wrenchwell.Tests.Integration.Run13.F4;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13;

/// <summary>
/// Run 13 R4, FLT-44 (red first): the periodic vehicle inspector qualification (type periodic_vehicle_inspector, basis_schema read from pack
/// data, 422 qualification_basis_incomplete naming the missing item, evidence required for every basis) and the evidence record type
/// periodic_inspector_evidence (employee or outside person; signed by a person; locked; addenda only; presence checked, adequacy never judged).
/// Seams G3 and G4 (FleetR4Support). Non-person signers (service account, AI) are driven through the services (R12Rec.InvokeAsync): a service
/// account cannot hold pack_records.sign (R1 "Developer fix after green run 5"), so the API key case is the service actor.
/// </summary>
public sealed class FleetR4Flt44Tests(TestDatabase fx)
{
    private async Task<(Pi P, R2Pack.Person Luis, Guid Type)> QualWorldAsync(string key)
    {
        var p = await R4WorldAsync(fx, key);
        await MoveAsync(fx, p.W, At(2, 8, 10));
        var luis = await TechAsync(fx, p.W, "LuisO");
        return (p, luis, await QualTypeIdAsync(fx, p.Org, PeriodicType));
    }

    private async Task<(Pi P, Guid Rec)> OutsideRecordAsync(string key, string? entity = "Gulf Coast Truck Repair", string? summary = null, string title = "PIE-0001")
    {
        var p = await R4WorldAsync(fx, key);
        await MoveAsync(fx, p.W, At(2, 8, 9));
        var doc = await DocAsync(fx, p.W, p.Trk101, "pellegrin-certificate.pdf");
        var rec = await RecordAsync(p.Dana, PeriodicEvidence, p.North, title,
            EvidenceFields("outside", null, "Ana Pellegrin", entity, "program_or_certificate", doc, summary: summary));
        return (p, rec);
    }

    private async Task<R2Pack.Person> SignerAsync(Pi p, string who = "DanaW") =>
        await R4P.PersonAsync(fx, p.X, who, [p.North], "assets.view", "pack_records.view", "pack_records.create", "pack_records.edit", "pack_records.sign");

    [Fact] // FLT-44-AC1: Dana saves for Luis a "Periodic vehicle inspector" qualification (training_or_experience, carrier_or_provider_maintenance, both ticks, assessor Rene Gautreaux, assessed 5 February, an evidence PDF) on 8 February: saved, the type is evidence-required, the history shows the values as entered and nothing is judged
    public async Task FLT44_AC1_GivenCompleteBasis_WhenSaved_ThenStoredAsEnteredAndTypeNeedsEvidence()
    {
        var (p, luis, type) = await QualWorldAsync("44a1");
        var data = QualData(type, Basis("training_or_experience", "carrier_or_provider_maintenance"), PeriodicTicks());
        var made = await R12Rec.CreatedAsync(await SaveQualAsync(p.Dana, luis.Id, data), "save the qualification");
        var id = R9Calc.Id(made);
        Assert.True(await fx.AsAppAsync(p.Org, c => Sql.ScalarAsync<bool>(c, "SELECT requires_evidence FROM app.qualification_type WHERE id = @t", ("t", type))),
            "the type is flagged evidence-required by pack data (requires_evidence)");
        var view = await R9Calc.OkAsync(await p.Dana.GetAsync(QualPath(id)), "GET qualification");
        var text = view.ToJsonString();
        foreach (var v in new[] { "training_or_experience", "carrier_or_provider_maintenance", Assessor, "understands_criteria", "mastered_methods" })
            Assert.Contains(v, text, StringComparison.Ordinal);
        NoClaim(text + made.ToJsonString(), "the qualification answers");
        Assert.Equal(1L, await AuditAboutAsync(fx, p.Org, QualCreated, id));
        // Developer fix (R4 green run): the history route answers a JSON array, which R9Calc.OkAsync reads as {} (it parses objects only); the raw text is read
        var historyRes = await p.Dana.GetAsync(QualPath(id) + "/history");
        Assert.True(historyRes.IsSuccessStatusCode, $"GET history: {(int)historyRes.StatusCode}");
        Assert.Contains("carrier_or_provider_maintenance", await historyRes.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    public static TheoryData<string, string> Missing() => new()
    {
        { "basis", ChooseBasis }, { "tick", TickMastered }, { "assessor", NameAssessor }, { "file", AttachEvidence },
    };

    [Theory] // FLT-44-AC2 (negative): no basis, one tick unset, no assessor or no evidence file: 422 qualification_basis_incomplete naming the missing item and no row is written
    [MemberData(nameof(Missing))]
    public async Task FLT44_AC2_GivenMissingItem_WhenSaved_Then422NamingItAndNoRow(string missing, string message)
    {
        var (p, luis, type) = await QualWorldAsync("44a2" + missing);
        var basis = Basis(missing == "basis" ? null : "training_or_experience", "carrier_or_provider_maintenance", assessor: missing == "assessor" ? null : Assessor);
        var data = QualData(type, basis, PeriodicTicks(mastered: missing != "tick"));
        await RefusedAsync(await SaveQualAsync(p.Dana, luis.Id, data, withFile: missing != "file"), 422, BasisIncomplete, $"save without the {missing}", message);
        Assert.Equal(0L, await QualRowsAsync(fx, p.Org, luis.Id));
    }

    [Fact] // FLT-44-AC2 boundary: a basis value outside the pack's allowed values is refused 422 and an experience_summary of whitespace only is not a basis
    public async Task FLT44_AC2_GivenUnknownBasisValue_WhenSaved_Then422()
    {
        var (p, luis, type) = await QualWorldAsync("44a2u");
        var res = await SaveQualAsync(p.Dana, luis.Id, QualData(type, Basis("six_months_at_a_tire_shop"), PeriodicTicks()));
        Assert.Equal(422, (int)res.StatusCode);
        var blank = await SaveQualAsync(p.Dana, luis.Id, QualData(type, Basis("   "), PeriodicTicks()));
        await RefusedAsync(blank, 422, BasisIncomplete, "a whitespace basis", ChooseBasis);
        Assert.Equal(0L, await QualRowsAsync(fx, p.Org, luis.Id));
    }

    [Fact] // FLT-44-AC3: Dana creates and signs (8 February) an outside evidence record (Ana Pellegrin, Gulf Coast Truck Repair, program_or_certificate): locked, and no app_user or qualification row is created for Ana
    public async Task FLT44_AC3_GivenOutsideInspector_WhenRecordedAndSigned_ThenLockedAndNoUserRow()
    {
        var (p, rec) = await OutsideRecordAsync("44a3");
        var signer = await SignerAsync(p); // Developer fix (R4 green run): the signer (a new user) is made before the counts, so the count compares the signing alone
        var users = await fx.CountAsync(p.Org, "SELECT count(*) FROM app.app_user");
        var quals = await fx.CountAsync(p.Org, "SELECT count(*) FROM app.qualification");
        await R9Calc.OkAsync(await SignSlotAsync(fx, signer, rec), "sign the outside evidence");
        Assert.Equal("true", (await RecordStateAsync(fx, p.Org, rec)).Split('|')[1]);
        Assert.Equal(users, await fx.CountAsync(p.Org, "SELECT count(*) FROM app.app_user"));
        Assert.Equal(quals, await fx.CountAsync(p.Org, "SELECT count(*) FROM app.qualification"));
        Assert.Equal(0L, await fx.CountAsync(p.Org, "SELECT count(*) FROM app.app_user WHERE full_name ILIKE '%Pellegrin%'"));
        Assert.Equal("Ana Pellegrin", Str(await StoredFieldsAsync(fx, p.Org, rec), "outside_name"));
    }

    [Fact] // FLT-44-AC3 (negative): signing with person_kind outside and an empty outside_entity answers 422 required_fields_missing naming outside_entity; the record stays open
    public async Task FLT44_AC3_GivenOutsideWithoutEntity_WhenSigned_Then422NamingField()
    {
        var (p, rec) = await OutsideRecordAsync("44a3n", entity: null, title: "PIE-NOENT");
        var signer = await SignerAsync(p);
        await RefusedAsync(await SignSlotAsync(fx, signer, rec), 422, RequiredMissing, "sign without outside_entity", "outside_entity");
        Assert.Equal(0L, await SignaturesAsync(fx, p.Org, rec));
        Assert.Equal("false", (await RecordStateAsync(fx, p.Org, rec)).Split('|')[1]);
    }

    [Fact] // FLT-44-AC3 (conditional requirement): person_kind employee with no employee named is refused at signing naming employee (required_when)
    public async Task FLT44_AC3_GivenEmployeeKindWithoutEmployee_WhenSigned_Then422NamingEmployee()
    {
        var p = await R4WorldAsync(fx, "44a3e");
        await MoveAsync(fx, p.W, At(2, 8, 9));
        var doc = await DocAsync(fx, p.W, p.Trk101);
        var rec = await RecordAsync(p.Dana, PeriodicEvidence, p.North, "PIE-NOEMP", EvidenceFields("employee", null, null, null, "training_or_experience", doc,
            experienceKind: "carrier_or_provider_maintenance"));
        var signer = await SignerAsync(p);
        await RefusedAsync(await SignSlotAsync(fx, signer, rec), 422, RequiredMissing, "sign an employee record without the employee", "employee");
    }

    [Fact] // FLT-44-AC4: a draft whose summary reads "6 months at a tire shop" is signed by a person (presence only; the answer says recorded, no claim word); a service account and an AI actor are each refused 403 regulated_action_person_only with one records.regulatedaction.refused row naming the actor kind
    public async Task FLT44_AC4_GivenThinExperience_WhenPersonAndMachinesSign_ThenPersonOnlyAndNoAdequacyJudgement()
    {
        var (p, rec) = await OutsideRecordAsync("44a4", summary: "6 months at a tire shop");
        foreach (var (kind, source, db) in new[] { (ActorKind.ServiceAccount, "api", "service_account"), (ActorKind.Ai, "ai", "ai") })
        {
            var seq = await R12Rec.SeqAsync(fx, p.Org);
            var ex = await R12Rec.InvokeAsync(p.Org, kind, Guid.CreateVersion7(), source, "RecordSignatureService", "SignAsync",
                new { slotNo = 1, recordVersion = 1, password = fx.Password, meaning = "recorded" }, [rec]);
            Assert.True(ex is CodedException { Status: 403 } c && c.Code == PersonOnly, $"{kind}: 403 {PersonOnly}, got {R12Rec.Show(ex)}");
            await R12Rec.OneRefusalAsync(fx, p.Org, seq, db, $"{kind} signs the evidence");
        }

        Assert.Equal(0L, await SignaturesAsync(fx, p.Org, rec));
        var signer = await SignerAsync(p);
        var signed = await R9Calc.OkAsync(await SignSlotAsync(fx, signer, rec), "Dana signs");
        var view = await R2Pack.GetAsync(signer.Client, rec);
        NoClaim(signed.ToJsonString() + view.ToJsonString(), "the signed evidence record");
        Assert.Equal("6 months at a tire shop", Str(await StoredFieldsAsync(fx, p.Org, rec), "experience_summary"));
    }

    [Fact] // FLT-44-AC5: on the signed record a PATCH of assessor_name answers 409 record_locked; the addendum "Rene Gautreaux Jr." with reason "Name spelled wrong on the form" is written with records.packaddendum.added and the original stays beside it
    public async Task FLT44_AC5_GivenSignedRecord_WhenPatchedThenAddended_ThenLockedAndAddendumOnly()
    {
        var (p, rec) = await OutsideRecordAsync("44a5");
        var signer = await SignerAsync(p);
        await R9Calc.OkAsync(await SignSlotAsync(fx, signer, rec), "sign");
        var seen = await R2Pack.GetAsync(signer.Client, rec);
        await RefusedAnyAsync(await R2Pack.PatchAsync(signer.Client, rec, new Dictionary<string, object?> { ["assessor_name"] = "Rene Gautreaux Jr." }, R2Pack.RowVersion(seen)), 409,
            LockedCodes, "PATCH a locked evidence record");
        await R9Calc.OkAsync(await R2Pack.AddendumAsync(signer.Client, rec, "assessor_name", "Rene Gautreaux Jr.", "Name spelled wrong on the form"), "addendum");
        Assert.True(await AuditAboutAsync(fx, p.Org, AddendumAdded, rec) >= 1, "records.packaddendum.added");
        Assert.Equal(Assessor, Str(await StoredFieldsAsync(fx, p.Org, rec), "assessor_name"));
        var effective = await R2Pack.EffectiveAsync(signer.Client, rec);
        Assert.Contains("Rene Gautreaux Jr.", effective.ToJsonString(), StringComparison.Ordinal);
        Assert.Contains(Assessor, effective.ToJsonString(), StringComparison.Ordinal);
    }

    [Fact] // FLT-44 concurrency (contract 11): two tabs sign the same draft together: one signature, the other 409
    public async Task FLT44_GivenTwoTabs_WhenBothSign_ThenOneSignature()
    {
        var (p, rec) = await OutsideRecordAsync("44cc");
        var signer = await SignerAsync(p);
        // Developer fix (R4 green run): one ApiClient's headers are not safe for two requests at once (the operation id header is set and removed
        // per request); the second tab is a second session of the signer (the FLT37_AC5 pattern)
        var tab2 = await R3Sig.SignInAgainAsync(fx, p.X, signer);
        var version = await R3Sig.VersionAsync(signer.Client, rec);
        var results = await Task.WhenAll(SignSlotAsync(fx, signer, rec), R3Sig.PostSigAsync(tab2, rec, R3Sig.SigBody(1, version, fx.Password, null)));
        Assert.Equal(1, results.Count(Ok));
        await RefusedAnyAsync(results.Single(r => !Ok(r)), 409, [.. SlotDone, "record_version_changed", RecordLocked, "concurrent_update"], "the second tab");
        Assert.Equal(1L, await SignaturesAsync(fx, p.Org, rec));
    }

    [Fact] // FLT-44-AC6: Bravo's administrator and the Alpha administrator limited to Depot South get the unknown-record 404 body for GET /pack-records/{id}
    public async Task FLT44_AC6_GivenOtherOrgOrOutOfSite_WhenRecordRead_ThenSame404()
    {
        var (p, rec) = await OutsideRecordAsync("44a6");
        var bravo = await F2.BravoFleetAsync(fx, p.W, "44a6");
        foreach (var (c, who) in new[] { (bravo.AdminA, "Bravo"), (p.X.OutOfSite, "Depot South only") })
            await SameNotFoundAsync(() => c.GetAsync($"{R2Pack.PackRecords}/{Guid.CreateVersion7()}"), () => c.GetAsync($"{R2Pack.PackRecords}/{rec}"), who);
    }

    [Fact] // FLT-44-AC6 negative controls: NC1 Alpha's Depot North user lists and reads the evidence record; NC2 the same user adds an addendum (200)
    public async Task FLT44_AC6_NC_GivenAlphaNorthUser_WhenReadAndAddendum_ThenServed()
    {
        var (p, rec) = await OutsideRecordAsync("44a6n");
        var signer = await SignerAsync(p);
        await R9Calc.OkAsync(await SignSlotAsync(fx, signer, rec), "sign");
        var list = await R9Calc.ListAsync(signer.Client, $"{R2Pack.PackRecords}?type={PeriodicEvidence}");
        Assert.Contains(list, r => R9Calc.G(r, "id") == rec); // NC1
        await R9Calc.OkAsync(await R2Pack.AddendumAsync(signer.Client, rec, "outside_entity", "Gulf Coast Truck Repair LLC", "Legal name on the invoice"), "NC2 addendum");
    }
}
