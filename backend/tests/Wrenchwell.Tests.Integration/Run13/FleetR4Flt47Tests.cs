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
/// Run 13 R4, FLT-47 (red first): qualification evidence retention. The anchor qualification.ended becomes available (linked qualification
/// row, else the record's effective ended_on); 12 months after the ended date, floor 12 months (422 retention_period_below_floor without the
/// acknowledgment); no ended date means no stamp ("waiting", listed by the pending anchors); deactivation ends the inspector roles in the same
/// transaction (identity.qualification.ended_by_deactivation per row, person only); "ended" is EXCLUSIVE since Run 16 R3 (FX16-2, F1845,
/// disclosed amendment: not held on the ended date, was inclusive); a
/// correction that would shorten a written stamp is 409 retention_period_shortened; a state-program inspection never asks for evidence.
/// Contradiction raised at Gate 4: R3 split the state program into its own record type state_program_inspection (closed, not signed), so
/// the entry's "PIR-0011 with inspection_program state" and the skip_when key have no field to read; AC5 asserts the outcome (no warning, no
/// notice on the state-program record; the warning on the own-shop report).
/// </summary>
public sealed class FleetR4Flt47Tests(TestDatabase fx)
{
    private sealed record Ev(Pi P, R2Pack.Person Luis, Guid Qual, Guid Rec, R2Pack.Person Signer);

    /// <summary>Luis (employee) with a periodic qualification and a signed evidence record linked to it (8 February).</summary>
    private async Task<Ev> EvidenceAsync(string key, bool alsoSouth = false)
    {
        var p = await R4WorldAsync(fx, key, alsoSouth: alsoSouth);
        await MoveAsync(fx, p.W, At(2, 8, 9));
        var luis = await TechAsync(fx, p.W, "LuisO");
        var qual = await QualifyAsync(fx, p.W, luis.Id);
        var doc = await DocAsync(fx, p.W, p.Trk101);
        var rec = await RecordAsync(p.Dana, PeriodicEvidence, p.North, "PIE-LUIS",
            EvidenceFields("employee", luis.Id, null, null, "training_or_experience", doc, experienceKind: "carrier_or_provider_maintenance"));
        await R12Rec.CreatedAsync(await R12Rec.LinkAsync(p.Dana, rec, "qualification", qual), "link the evidence to the qualification");
        var signer = await R4P.PersonAsync(fx, p.X, "DanaW", [p.North], "assets.view", "pack_records.view", "pack_records.create", "pack_records.edit", "pack_records.sign",
            "records.view");
        await R9Calc.OkAsync(await SignSlotAsync(fx, signer, rec), "sign the evidence");
        return new Ev(p, luis, qual, rec, signer);
    }

    private static async Task<bool> WaitingAsync(ApiClient c, Guid record) =>
        (await R9Calc.ListAsync(c, R2Pack.PendingAnchors)).Any(r => R9Calc.G(r, "recordId") == record && (string?)r["missingAnchor"] == RetentionAnchorsQualificationEnded);

    private const string RetentionAnchorsQualificationEnded = "qualification.ended";

    [Fact] // FLT-47-AC1: the pass of 30 June finds no ended date (no stamp, listed waiting); the qualification is ended on 30 June "Moved to dispatch" and the pass of 1 July writes the stamp 30 June Y+1 (records.retentionstamp.anchored); a legal hold keeps it
    public async Task FLT47_AC1_GivenLinkedQualification_WhenEndedAndPassRuns_ThenStampedTwelveMonthsAfter()
    {
        var e = await EvidenceAsync("47a1");
        await PassAsync(e.P.Dana, At(6, 30, 6));
        Assert.Equal(0L, (await R2Pack.StampAsync(fx, e.P.Org, e.Rec)).Count);
        Assert.True(await WaitingAsync(e.P.Dana, e.Rec), "the record is listed as waiting for the ended date (pending anchors, qualification.ended)");

        await MoveAsync(fx, e.P.W, At(6, 30, 10));
        await R9Calc.OkAsync(await R4P.EndAsync(e.P.Dana, e.Qual, D(6, 30), "Moved to dispatch"), "end the qualification");
        await PassAsync(e.P.Dana, At(7, 1, 6));
        var (until, _, count) = await R2Pack.StampAsync(fx, e.P.Org, e.Rec);
        Assert.Equal(1L, count);
        Assert.Equal(D(6, 30, yearOffset: 1), until);
        Assert.Equal(1L, await AuditAboutAsync(fx, e.P.Org, StampAnchored, e.Rec));
        Assert.Contains(D(6, 30), await PayloadAsync(fx, e.P.Org, StampAnchored, e.Rec), StringComparison.Ordinal);
        await R9Calc.OkAsync(await HoldRecordAsync(e.P.Dana, e.Rec), "legal hold");
        await PassAsync(e.P.Dana, At(7, 1, 6, yearOffset: 1));
        Assert.Equal(1L, await fx.CountAsync(e.P.Org, "SELECT count(*) FROM app.pack_record WHERE id = @r", ("r", e.Rec)));
    }

    [Fact] // FLT-47-AC1 (outside inspector, spec 11 note): an outside evidence record with no linked qualification anchors on its effective ended_on (set by addendum); without it the record waits
    public async Task FLT47_AC1_GivenOutsideRecord_WhenEndedOnAddended_ThenStampedFromField()
    {
        var p = await R4WorldAsync(fx, "47a1o");
        await MoveAsync(fx, p.W, At(2, 8, 9));
        var doc = await DocAsync(fx, p.W, p.Trk101);
        var rec = await RecordAsync(p.Dana, PeriodicEvidence, p.North, "PIE-ANA", EvidenceFields("outside", null, "Ana Pellegrin", "Gulf Coast Truck Repair", "program_or_certificate", doc));
        var signer = await R4P.PersonAsync(fx, p.X, "DanaW", [p.North], "assets.view", "pack_records.view", "pack_records.create", "pack_records.edit", "pack_records.sign");
        await R9Calc.OkAsync(await SignSlotAsync(fx, signer, rec), "sign");
        await PassAsync(p.Dana, At(5, 1, 6));
        Assert.Equal(0L, (await R2Pack.StampAsync(fx, p.Org, rec)).Count);
        await MoveAsync(fx, p.W, At(5, 2, 9));
        await R9Calc.OkAsync(await R2Pack.AddendumAsync(signer.Client, rec, "ended_on", D(5, 1), "Gulf Coast no longer inspects for us"), "ended_on by addendum");
        await PassAsync(p.Dana, At(5, 3, 6));
        Assert.Equal(D(5, 1, yearOffset: 1), (await R2Pack.StampAsync(fx, p.Org, rec)).Until);
    }

    [Fact] // FLT-47 (design): after the stamp, a correction of the ended date that would shorten the retention is 409 retention_period_shortened and the stamp is unchanged
    public async Task FLT47_GivenWrittenStamp_WhenEndedDateCorrectedEarlier_Then409Shortened()
    {
        var e = await EvidenceAsync("47sh");
        await MoveAsync(fx, e.P.W, At(6, 30, 10));
        await R9Calc.OkAsync(await R4P.EndAsync(e.P.Dana, e.Qual, D(6, 30), "Moved to dispatch"), "end");
        await PassAsync(e.P.Dana, At(7, 1, 6));
        var view = await R4P.QualAsync(e.P.Dana, e.Qual);
        var type = await QualTypeIdAsync(fx, e.P.Org, PeriodicType);
        var body = QualData(type, Basis("training_or_experience", "carrier_or_provider_maintenance"), PeriodicTicks(), endedOn: D(5, 31));
        body["rowVersion"] = (int)view["rowVersion"]!;
        body["reason"] = "Ended date keyed wrong";
        await RefusedAsync(await e.P.Dana.PutAsync(QualPath(e.Qual), body), 409, PeriodShortened, "shorten the written stamp");
        Assert.Equal(D(6, 30, yearOffset: 1), (await R2Pack.StampAsync(fx, e.P.Org, e.Rec)).Until);
    }

    [Fact] // FLT-47-AC2: Dana deactivates Marcel (active periodic and brake qualifications) on 15 September (Chicago): both get ended_on 15 September with two ended_by_deactivation rows, and the confirmation lists the two roles
    public async Task FLT47_AC2_GivenTwoInspectorRoles_WhenDeactivated_ThenBothEndedAndAudited()
    {
        var p = await R4WorldAsync(fx, "47a2");
        var marcel = await TechAsync(fx, p.W, "Marcel");
        var periodic = await QualifyAsync(fx, p.W, marcel.Id);
        var brake = await QualifyAsync(fx, p.W, marcel.Id, BrakeType);
        await MoveAsync(fx, p.W, At(9, 15, 16));
        var res = await DeactivateAsync(p.Dana, marcel.Id, "Left the company");
        var confirmation = (await R9Calc.OkAsync(res, "deactivate Marcel")).ToJsonString();
        Assert.Equal(D(9, 15), (await QualRowAsync(fx, p.Org, periodic)).Split('|')[0]);
        Assert.Equal(D(9, 15), (await QualRowAsync(fx, p.Org, brake)).Split('|')[0]);
        Assert.Equal(2L, await R9Calc.AuditAsync(fx, p.Org, EndedByDeactivation));
        Assert.Contains(TypeName(PeriodicType), confirmation, StringComparison.Ordinal);
        Assert.Contains(TypeName(BrakeType), confirmation, StringComparison.Ordinal);
    }

    [Fact] // FLT-47-AC2 (negative, person only): a deactivation by an AI actor and by an import is refused as any user change and ends nothing
    public async Task FLT47_AC2_GivenAiOrImport_WhenDeactivating_ThenRefusedAndNothingEnded()
    {
        var p = await R4WorldAsync(fx, "47a2n");
        var marcel = await TechAsync(fx, p.W, "Marcel");
        var periodic = await QualifyAsync(fx, p.W, marcel.Id);
        var rv = await UserRowVersionAsync(p.Dana, marcel.Id);
        foreach (var (kind, source) in new[] { (ActorKind.Ai, "ai"), (ActorKind.User, "import_batch") })
        {
            var ex = await R12Rec.InvokeAsync(p.Org, kind, kind == ActorKind.User ? p.X.AdminAId : Guid.CreateVersion7(), source, "UserService", "DeactivateAsync",
                new { reason = "Left the company", rowVersion = rv }, [marcel.Id]);
            Assert.True(ex is CodedException { Status: 403 }, $"{kind}/{source}: refused 403, got {R12Rec.Show(ex)}");
        }

        Assert.Equal(string.Empty, (await QualRowAsync(fx, p.Org, periodic)).Split('|')[0]);
        Assert.Equal(0L, await R9Calc.AuditAsync(fx, p.Org, EndedByDeactivation));
    }

    [Fact] // FLT-47-AC2 (design): reactivating the user does not clear ended_on
    public async Task FLT47_AC2_GivenDeactivatedThenReactivated_WhenRead_ThenStillEnded()
    {
        var p = await R4WorldAsync(fx, "47a2r");
        var marcel = await TechAsync(fx, p.W, "Marcel");
        var periodic = await QualifyAsync(fx, p.W, marcel.Id);
        await MoveAsync(fx, p.W, At(9, 15, 16));
        await R9Calc.OkAsync(await DeactivateAsync(p.Dana, marcel.Id), "deactivate");
        await MoveAsync(fx, p.W, At(9, 20, 9));
        var react = await p.Dana.PostAsync($"{Users}/{marcel.Id}/reactivate", new { reason = "Rehired (QA)", rowVersion = await UserRowVersionAsync(p.Dana, marcel.Id) });
        Assert.True(react.IsSuccessStatusCode, $"reactivate: {(int)react.StatusCode} {await react.Content.ReadAsStringAsync()}");
        Assert.Equal(D(9, 15), (await QualRowAsync(fx, p.Org, periodic)).Split('|')[0]);
    }

    [Fact] // FLT-47-AC3, amended Run 16 R3 (FX16-2, RS-R16-2, F1845, disclosed): a qualification with ended_on 15 September is current on 14 September and ended ON 15 September (exclusive: the QualificationHolding.Holds meaning; was inclusive)
    public async Task FLT47_AC3_GivenEndedOnDate_WhenReadOnAndAfter_ThenInclusive()
    {
        var p = await R4WorldAsync(fx, "47a3");
        var marcel = await TechAsync(fx, p.W, "Marcel");
        var qual = await QualifyAsync(fx, p.W, marcel.Id);
        // R6 K4 (spec 3.4), F1457 (disclosed): ended_on lies in [issued_on, the holder's today plus one day], so the clock is on 15 September when the end is recorded
        await MoveAsync(fx, p.W, At(9, 15, 12));
        await R9Calc.OkAsync(await R4P.EndAsync(p.Dana, qual, D(9, 15), "Moved to dispatch"), "end on 15 September");
        Assert.Equal("ended", await QualStatusAsync(p.Dana, qual)); // Run 16 R3 (FX16-2): ended ON the ended date
        // (the assignment-check read answers {} here: Marcel has no required qualification, so it pins nothing about the ended date; the status
        // reads above and below are the pin)
        await R9Calc.OkAsync(await p.Dana.GetAsync($"{Users}/{marcel.Id}/qualifications/assignment-check"), "assignment check on the ended date");
        await MoveAsync(fx, p.W, At(9, 16, 12));
        Assert.Equal("ended", await QualStatusAsync(p.Dana, qual));
    }

    [Fact] // FLT-47-AC4 (negative): with no ended date nothing expires: the period lowered to 6 months without the acknowledgment is 422 retention_period_below_floor; a pass on 1 January Y+3 stamps nothing and the record waits; with the acknowledgment the proposal is accepted
    public async Task FLT47_AC4_GivenNoEndedDate_WhenFloorLoweredAndPurgeRuns_ThenRefusedAndKept()
    {
        var e = await EvidenceAsync("47a4");
        var type = await R2Pack.TypeIdAsync(fx, e.P.Org, PeriodicEvidence);
        await RefusedAnyAsync(await R2Pack.ProposeAsync(e.P.Dana, R2Pack.ProposalBody(type, 6, "month")), 422, BelowFloor, "lower the period without the acknowledgment");
        await PassAsync(e.P.Dana, At(1, 1, 6, yearOffset: 3));
        Assert.Equal(0L, (await R2Pack.StampAsync(fx, e.P.Org, e.Rec)).Count);
        Assert.Equal(1L, await fx.CountAsync(e.P.Org, "SELECT count(*) FROM app.pack_record WHERE id = @r", ("r", e.Rec)));
        Assert.True(await WaitingAsync(e.P.Dana, e.Rec), "still waiting for the ended date");
        // Developer fix (R4 green run): the evidence types follow the floor holder rule (RS retention: the 12-month floor lowers only with
        // retention.acknowledge_floor), as FLT-22-AC2 does for the periodic report: a holder of that right acknowledges first, then Dana proposes
        var holder = await R4P.PersonAsync(fx, e.P.X, "Hollis", [e.P.North], "records.view", "assets.view");
        await R9Calc.OkAsync(await e.P.Dana.PostAsync($"{R2Pack.V1}/users/{holder.Id}/role-assignments",
            new { roleId = await R4P.RoleAsync(e.P.X, "retention.acknowledge_floor"), allSites = true, siteIds = (Guid[]?)null, reason = "Acknowledges retention floors (QA set-up)" }),
            "Hollis acknowledges retention floors on all sites");
        const string AckReason = "Counsel advised six months for our outside garage (QA)";
        await R12Rec.CreatedAsync(await R6Ret.AcknowledgeAsync(holder.Client, type, 6, "month", AckReason), "the holder acknowledges the shorter period");
        var acked = await R2Pack.ProposeAsync(e.P.Dana, R2Pack.ProposalBody(type, 6, "month", ackReason: AckReason));
        Assert.True(acked.IsSuccessStatusCode, $"with the acknowledgment the proposal is accepted: {(int)acked.StatusCode} {await acked.Content.ReadAsStringAsync()}");
    }

    [Fact] // FLT-47-AC5: a state-program inspection closed by Paul (no inspector qualification) on 14 March asks for no evidence (no warning, no notice); the same signer on an own-shop report PIR-0012 gets 409 qualification_warning
    public async Task FLT47_AC5_GivenStateProgram_WhenClosedByUnqualified_ThenNoQualificationCheck()
    {
        var p = await R4WorldAsync(fx, "47a5");
        var paul = await InspectorAsync(fx, p.W, "Paul");
        var gina = await SupervisorAsync(fx, p.W, "Gina", p.North);
        await MoveAsync(fx, p.W, At(3, 14, 14));
        var scan = await ScanAsync(fx, p.W, p.Trk101, "state-annual-scan.pdf");
        var state = await ReportAsync(paul.Client, p.North, p.Trk101,
            new Dictionary<string, object?> { ["performed_on"] = D(3, 14), ["program_name"] = "State annual inspection", ["scan"] = scan.ToString() }, "PIR-0011", StateProgram);
        var closed = await R2Pack.StatusAsync(paul.Client, state, "recorded");
        Assert.DoesNotContain(QualWarning, await closed.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.True(Ok(closed), $"the state-program record closes: {(int)closed.StatusCode}");
        Assert.Equal(0L, await NoticesAsync(fx, p.Org, OverrideNotice, gina.Id));

        var own = await ReportAsync(paul.Client, p.North, p.Trk101, ReportFields(paul.Id, Date(3, 14), p.Trk101), "PIR-0012");
        await ComponentsAsync(paul.Client, own, FourPass);
        await RefusedAsync(await SignSlotAsync(fx, paul, own), 409, QualWarning, "the own-shop report");
    }

    [Fact] // FLT-47-AC6: Bravo's administrator and the Alpha administrator limited to Depot South get the unknown-record 404 on the pending anchors and the record retention reads
    public async Task FLT47_AC6_GivenOtherOrgOrOutOfSite_WhenRetentionRead_ThenSame404()
    {
        var e = await EvidenceAsync("47a6");
        var bravo = await F2.BravoFleetAsync(fx, e.P.W, "47a6");
        foreach (var (c, who) in new[] { (bravo.AdminA, "Bravo"), (e.P.X.OutOfSite, "Depot South only") })
        {
            await SameNotFoundAsync(() => c.GetAsync(PendingPath(Guid.CreateVersion7())), () => c.GetAsync(PendingPath(e.Rec)), who + " pending anchors");
            await SameNotFoundAsync(() => c.GetAsync(RecordRetentionPath(Guid.CreateVersion7())), () => c.GetAsync(RecordRetentionPath(e.Rec)), who + " retention");
        }
    }

    [Fact] // FLT-47-AC6 negative controls: NC1 the Alpha Depot North user reads the stamp (200); NC2 adds an addendum (200); the stamp wrote one records.retentionstamp.anchored row
    public async Task FLT47_AC6_NC_GivenAlphaNorthUser_WhenReadAndAddendum_ThenServed()
    {
        var e = await EvidenceAsync("47a6n");
        await MoveAsync(fx, e.P.W, At(6, 30, 10));
        await R9Calc.OkAsync(await R4P.EndAsync(e.P.Dana, e.Qual, D(6, 30), "Moved to dispatch"), "end");
        await PassAsync(e.P.Dana, At(7, 1, 6));
        await R9Calc.OkAsync(await e.Signer.Client.GetAsync(RecordRetentionPath(e.Rec)), "NC1 read the retention");
        await R9Calc.OkAsync(await R2Pack.AddendumAsync(e.Signer.Client, e.Rec, "assessor_name", "Rene Gautreaux Jr.", "Name spelled wrong on the form"), "NC2 addendum");
        Assert.Equal(1L, await AuditAboutAsync(fx, e.P.Org, StampAnchored, e.Rec));
    }
}
