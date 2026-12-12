using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run4;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13.F13;
using static Wrenchwell.Tests.Integration.Run13.F3;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13;

/// <summary>
/// Run 13 R3, FLT-37 (red first): certification by the recorded inspector only (slot_signers {1: inspector_user}, person-only, lock on
/// signing), one signing transaction (signature with hash, lock and close, retention stamp, the FLT-35 PM completion, the FLT-39 failure
/// orders) and the new event records.periodic.certified. Non-person actors (AI, rule) on the slot route and an import on the certification
/// tick are driven through the services (R12Rec.InvokeAsync, the F522 seam); each is 403 regulated_action_person_only with one
/// records.regulatedaction.refused row. A service account cannot hold pack_records.sign (R1 "Developer fix after green run 5"), so no API key
/// case is written.
/// </summary>
public sealed class FleetR3Flt37Tests(TestDatabase fx)
{
    private async Task<(Pi P, Guid Rec)> CompleteReportAsync(string key)
    {
        var p = await InspectionWorldAsync(fx, key);
        await MoveAsync(fx, p.W, At(3, 2, 14));
        var rec = await ReportAsync(p.Luis.Client, p.North, p.Trk101, ReportFields(p.Luis.Id, Date(3, 2), p.Trk101));
        await ComponentsAsync(p.Luis.Client, rec, FourPass);
        return (p, rec);
    }

    [Fact] // FLT-37-AC1: Dana (who holds pack_records.sign) is refused 409 not the slot signer with records.signature.refused; Luis signs on 2 March: certified, locked and closed, the printed name and the hash stored
    public async Task FLT37_AC1_GivenOtherSigner_WhenSigning_ThenOnlyTheInspectorSigns()
    {
        var (p, rec) = await CompleteReportAsync("37a1");
        var dana = await R4P.PersonAsync(fx, p.X, "Dana", [p.North], InspectorVerbs);
        await RefusedAsync(await SignAsync(fx, dana, rec), 409, NotSlotSigner, "Dana signs Luis's report");
        Assert.True(await AuditAboutAsync(fx, p.Org, SignatureRefused, rec) >= 1, "records.signature.refused is written");
        Assert.Equal(0L, await SignaturesAsync(fx, p.Org, rec));

        await SignOkAsync(fx, p.Luis, rec);
        Assert.Equal("true|true", string.Join('|', (await RecordStateAsync(fx, p.Org, rec)).Split('|')[1..]));
        var sig = await fx.AsAppAsync(p.Org, c => Sql.ScalarAsync<string>(c, "SELECT to_jsonb(s)::text FROM app.record_signature s WHERE pack_record_id = @r", ("r", rec)));
        Assert.Contains(p.Luis.Id.ToString(), sig, StringComparison.OrdinalIgnoreCase);
        // Developer fix after green run 2: record_hash is bytea, so to_jsonb writes it as "\\x<hex>"; the hex digits follow that prefix
        Assert.Matches(@"""[a-z_]*hash[a-z_]*"":\s*""(\\\\x)?[0-9a-fA-F]{32,}", sig);
        Assert.Equal(p.Luis.Name, Str(await StoredFieldsAsync(fx, p.Org, rec), "inspector_name_printed"));
        Assert.Equal(1L, await AuditAboutAsync(fx, p.Org, PeriodicCertified, rec));
    }

    [Fact] // FLT-37-AC2 (negative): an AI actor and a rule on the slot signature and an import on certification_statement_ack are each refused 403 person-only, one records.regulatedaction.refused row per attempt, and the record is unchanged
    public async Task FLT37_AC2_GivenNonPersonActors_WhenSignOrTick_Then403EachWithOneRefusal()
    {
        var (p, rec) = await CompleteReportAsync("37a2");
        foreach (var (kind, source, db) in new[] { (ActorKind.Ai, "ai", "ai"), (ActorKind.Rule, "rule", "rule") })
        {
            var seq = await R12Rec.SeqAsync(fx, p.Org);
            var ex = await R12Rec.InvokeAsync(p.Org, kind, Guid.CreateVersion7(), source, "RecordSignatureService", "SignAsync",
                new { slotNo = 1, recordVersion = 1, password = fx.Password, meaning = "certified" }, [rec]);
            Assert.True(ex is CodedException { Status: 403 } c && c.Code == PersonOnly, $"{kind}: 403 {PersonOnly}, got {R12Rec.Show(ex)}");
            await R12Rec.OneRefusalAsync(fx, p.Org, seq, db, $"{kind} signs");
        }

        var seqImport = await R12Rec.SeqAsync(fx, p.Org);
        var version = R2Pack.RowVersion(await R2Pack.GetAsync(p.Luis.Client, rec));
        var imp = await R12Rec.InvokeAsync(p.Org, ActorKind.User, p.Luis.Id, "import_batch", "PackRecordService", "EditAsync",
            new { fields = new Dictionary<string, object?> { ["certification_statement_ack"] = "true" }, rowVersion = version }, [rec]);
        Assert.True(imp is CodedException { Status: 403 } ci && ci.Code == PersonOnly, $"import: 403 {PersonOnly}, got {R12Rec.Show(imp)}");
        await R12Rec.OneRefusalAsync(fx, p.Org, seqImport, "user", "an import ticks the certification");
        Assert.Equal(0L, await SignaturesAsync(fx, p.Org, rec));
        Assert.Equal("open|false|false", await RecordStateAsync(fx, p.Org, rec));
    }

    [Fact] // FLT-37-AC3: on the signed report a new component entry is refused, the reopen is refused, and the addendum "wrong vehicle selected" on vehicle succeeds with the original kept
    public async Task FLT37_AC3_GivenSignedReport_WhenEditedReopenedAndAddended_ThenAddendumOnly()
    {
        var (p, rec) = await CompleteReportAsync("37a3");
        await SignOkAsync(fx, p.Luis, rec);
        await RefusedAnyAsync(await ComponentAsync(p.Luis.Client, rec, "Wipers", "pass"), 409, LockedCodes, "add a component after signing");
        // Developer fix after green run 2: the reopen route needs pack_records.administer (403 for the inspector before the record is read); an
        // administrator's reopen is the one the lock refuses
        await RefusedAnyAsync(await R2Pack.ReopenAsync(p.Dana, rec, "Reopen to fix a result"), 409, LockedCodes, "reopen the signed report");
        var trk102 = await VehicleAsync(fx, p.W, "TRK-102");
        await R9Calc.OkAsync(await R2Pack.AddendumAsync(p.Luis.Client, rec, "vehicle", trk102.ToString(), "wrong vehicle selected"), "addendum on vehicle");
        Assert.True(await AuditAboutAsync(fx, p.Org, AddendumAdded, rec) >= 1, "records.packaddendum.added");
        Assert.Equal(p.Trk101.ToString(), Str(await StoredFieldsAsync(fx, p.Org, rec), "vehicle"));
        Assert.Equal(4, (await ComponentRowsAsync(fx, p.Org, rec)).Count);
    }

    [Fact] // FLT-37-AC4: a one-person fleet: Luis signs an all-pass report dated 2 March: the PM cycle completes in the same transaction with hard maximum 2 March Y+1, records.periodic.certified and completed_by_record exist, and a later seal by another approver is refused 409 pm_completion_by_record
    public async Task FLT37_AC4_GivenOnePersonFleet_WhenInspectorSigns_ThenPmCompletesAndSealRefused()
    {
        var p = await InspectionWorldAsync(fx, "37a4");
        var pm = await PeriodicPmAsync(fx, p.Org);
        await SweepAsync(p.Org, At(1, 17, 5));
        var rec = await SignedReportAsync(fx, p, Date(3, 2), FourPass);
        var inst = await InstanceOkAsync(fx, p.Org, pm, p.Trk101);
        Assert.Equal(R5.Iso(Date(3, 2, 1)), inst.HardMax);
        Assert.Equal(1L, await AuditAboutAsync(fx, p.Org, PeriodicCertified, rec));
        Assert.Equal(1L, await AuditAboutAsync(fx, p.Org, CompletedByRecord, rec));
        var quinn = await ApproverAsync(fx, p.W);
        var tracker = await TrackerAsync(fx, p.Org, inst.Id) ?? throw new Xunit.Sdk.XunitException("the tracker instance exists");
        await RefusedAsync(await R5Ins.SealAsync(quinn.Client, tracker, reader: p.Dana), 409, PmCompletionByRecord, "a later seal by another approver");
    }

    [Fact] // FLT-37-AC5: two tabs submit the sign request together: exactly one signature is stored, the other answers 409 (slot already completed), one records.periodic.certified row
    public async Task FLT37_AC5_GivenTwoTabs_WhenBothSign_ThenOneSignature()
    {
        var (p, rec) = await CompleteReportAsync("37a5");
        // Developer fix after green run 3: one ApiClient's headers are not safe for two requests at once (the operation id header is set and removed
        // per request); the second tab is a second session of Luis (the Run 12 SAF18_AC7 pattern)
        var tab2 = await R3Sig.SignInAgainAsync(fx, p.X, p.Luis);
        var results = await Task.WhenAll(SignAsync(fx, p.Luis, rec), R3Sig.SignAsync(fx, p.Luis, rec, 1, client: tab2));
        Assert.Equal(1, results.Count(Ok));
        var loser = results.Single(r => !Ok(r));
        await RefusedAnyAsync(loser, 409, [.. SlotDone, "record_version_changed", RecordLocked], "the second tab");
        Assert.Equal(1L, await SignaturesAsync(fx, p.Org, rec));
        Assert.Equal(1L, await AuditAboutAsync(fx, p.Org, PeriodicCertified, rec));
    }

    [Fact] // FLT-37-AC6: Bravo's administrator and an Alpha user outside Depot North calling the sign route get the unknown-id 404 body and no record_signature row is written
    public async Task FLT37_AC6_GivenOtherOrgOrOutOfSite_WhenSignRouteCalled_Then404()
    {
        var (p, rec) = await CompleteReportAsync("37a6");
        var bravo = await F2.BravoFleetAsync(fx, p.W, "37a6");
        foreach (var (c, who) in new[] { (bravo.AdminA, "Bravo"), (p.X.OutOfSite, "out of site") })
            await SameNotFoundAsync(() => R3Sig.PostSigAsync(c, Guid.CreateVersion7(), R3Sig.SigBody(1, 1, fx.Password, null)),
                () => R3Sig.PostSigAsync(c, rec, R3Sig.SigBody(1, 1, fx.Password, null)), who + " signs");
        Assert.Equal(0L, await SignaturesAsync(fx, p.Org, rec));
    }

    [Fact] // FLT-37-AC6 negative controls: NC1 the Alpha inspector reads the record; NC2 the Alpha inspector signs (200)
    public async Task FLT37_AC6_NC_GivenAlphaInspector_WhenReadAndSign_ThenServed()
    {
        var (p, rec) = await CompleteReportAsync("37a6n");
        await R2Pack.GetAsync(p.Luis.Client, rec); // NC1
        await SignOkAsync(fx, p.Luis, rec, what: "NC2");
    }

    [Fact] // FLT-37-AC7: with the audit writer failing during signing no signature, lock, PM completion or retention stamp exists
    public async Task FLT37_AC7_GivenAuditFailure_WhenSigning_ThenAllRolledBack()
    {
        var p = await InspectionWorldAsync(fx, "37a7");
        var pm = await PeriodicPmAsync(fx, p.Org);
        await SweepAsync(p.Org, At(1, 17, 5));
        await MoveAsync(fx, p.W, At(3, 2, 14));
        var rec = await ReportAsync(p.Luis.Client, p.North, p.Trk101, ReportFields(p.Luis.Id, Date(3, 2), p.Trk101));
        await ComponentsAsync(p.Luis.Client, rec, FourPass);
        var res = await WithAuditRefusedAsync(fx, p.Org, PeriodicCertified, () => SignAsync(fx, p.Luis, rec));
        Assert.False(Ok(res), "the signature fails with the audit writer");
        Assert.Equal(0L, await SignaturesAsync(fx, p.Org, rec));
        Assert.Equal("open|false|false", await RecordStateAsync(fx, p.Org, rec));
        Assert.Equal(0L, await CompletedCyclesAsync(fx, p.Org, pm, p.Trk101));
        Assert.Empty(await SlotStampsAsync(fx, p.Org, rec));
        Assert.Equal(0L, await fx.CountAsync(p.Org, "SELECT count(*) FROM rules.retention_stamp WHERE record_id = @r", ("r", rec)));
    }
}
