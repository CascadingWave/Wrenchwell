using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run12.R12Rec;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 R1c, SAF-18 exception claim (S5f, S10, S27, S42; forks F501, F502, F503, F543), red first, on the SHIPPED record type energy_exception
/// of backend/src/Wrenchwell.Packs.Content/safety/safety_energy_control.pack.json (R1b), switched on at Plant 1 (South) with its notice
/// confirmed. The shipped names are used: decider (the entry's decided_by), reviewer, decided_on, c1..c8, withdrawn. The shipped file as
/// committed in R1b carries the layout without the certify marks, the reviewer slot, the withdrawn flag and the warning rule: the builder
/// amends it (structural Run12RoundR1cTests W5 states the data; QA assumption 11). AC5 uses the fixture pair &lt;pack&gt;_exception and
/// &lt;pack&gt;_incident of record_ext.pack.json because the real safety_incident type arrives in R6 (SAF-18a): R6 re-verifies with it. The system
/// never decides: a "no" answer is stored as entered and the claim still locks (S10). No expiry (S10, structural). AC1's "leaves the
/// no-procedure list" is SAF-17 (the no-procedure list round) and is not asserted here.
/// </summary>
public sealed class R1ExceptionLockTests(TestDatabase fx)
{
    private sealed record Claim(R9Calc.Ctx X, R2Pack.Person Marcus, R2Pack.Person Dana, R2Pack.Person Luis, Guid Grinder);

    private async Task<Claim> SetupAsync(string key)
    {
        var x = await R12Pack.OrgAsync(fx, "rx-" + key, Mar1);
        await ShippedOnAsync(fx, x);
        var marcus = await R3Sig.SignerAsync(fx, x, "Marcus");
        var dana = await R3Sig.SignerAsync(fx, x, "Dana");
        var luis = await R3Sig.SignerAsync(fx, x, "Luis");
        var grinder = await R2Pack.AssetAsync(fx, x, x.South, "Hand grinder 12", "HG");
        return new Claim(x, marcus, dana, luis, grinder);
    }

    private static Dictionary<string, object?> Answers(Claim c, Action<Dictionary<string, object?>>? change = null)
    {
        var f = new Dictionary<string, object?>
        {
            ["summary"] = "Hand grinder 12: one cord and plug under the user's exclusive control (QA)", ["equipment"] = c.Grinder.ToString(),
            ["decider"] = c.Marcus.Id.ToString(), ["reviewer"] = c.Dana.Id.ToString(), ["decided_on"] = "2027-03-01",
        };
        for (var i = 1; i <= 8; i++) f["c" + i] = "true";
        change?.Invoke(f);
        return f;
    }

    private static Task<HttpResponseMessage> CreateAsync(ApiClient by, Claim c, string title, Dictionary<string, object?> fields) =>
        R2Pack.CreateAsync(by, R2Pack.RecordBody(EnergyException, c.X.South, title, fields, c.Grinder));

    private async Task<Guid> ClaimOkAsync(Claim c, string title = "EXC-0001", Dictionary<string, object?>? fields = null) =>
        R9Calc.Id(await R9Calc.OkAsync(await CreateAsync(c.Marcus.Client, c, title, fields ?? Answers(c)), $"Marcus records {title}"));

    private async Task LockAsync(Claim c, Guid rec)
    {
        Now = Mar1.AddHours(1);
        await R3Sig.SignOkAsync(fx, c.Marcus, rec, 1, what: "Marcus signs slot 1 (decided) on 2027-03-01");
        Now = Mar2;
        await R3Sig.SignOkAsync(fx, c.Dana, rec, 2, what: "Dana signs slot 2 (reviewed) on 2027-03-02");
    }

    // ============================================================================ AC1

    [Fact] // SAF-18-AC1 / S5f / A2: Marcus decides (slot 1) on 2027-03-01, Dana reviews (slot 2) on 2027-03-02: status locked, locked_at the database clock of the second signature, one record_signature per slot at the same record version, closed and sealed_regulated, one records.packrecord.locked
    public async Task SAF18_AC1_GivenDecidedAndReviewed_WhenSlotTwoSigned_ThenLocked()
    {
        var c = await SetupAsync("ac1");
        var rec = await ClaimOkAsync(c);
        Now = Mar1.AddHours(1);
        await R3Sig.SignOkAsync(fx, c.Marcus, rec, 1, what: "slot 1");
        Assert.NotEqual("locked", (await LockRowAsync(fx, c.X.Org, rec)).Status);
        Now = Mar2;
        var s2 = await R3Sig.SignOkAsync(fx, c.Dana, rec, 2, what: "slot 2");
        var db = await DbNowAsync(fx);
        var row = await LockRowAsync(fx, c.X.Org, rec);
        Assert.Equal("locked", row.Status);
        IsDbClock(row.LockedAt, db, Mar2, "locked_at");
        Assert.Equal(R9Calc.Id(s2), row.LockedBy);
        Assert.True(row.Closed && row.Sealed, $"closed and sealed_regulated: {row}");
        var sigs = await R3Sig.SigRowsAsync(fx, c.X.Org, rec);
        Assert.Equal(2, sigs.Count);
        Assert.Equal(["1", "2"], sigs.Select(s => s.Split('|')[0]));
        Assert.Single(sigs.Select(s => s.Split('|')[2]).Distinct()); // both signed the same record version
        Assert.Equal(1L, await R3Sig.AuditAboutAsync(fx, c.X.Org, Locked, rec));
    }

    [Fact] // S10: the system never decides: a claim answering "no" to c3 is stored as entered and locks like any other (no rule or code evaluates c1..c8)
    public async Task S10_GivenNoAnswer_WhenSignedByBoth_ThenStoredAsEnteredAndLocked()
    {
        var c = await SetupAsync("s10");
        var rec = await ClaimOkAsync(c, fields: Answers(c, f => f["c3"] = "false"));
        await LockAsync(c, rec);
        Assert.Equal("locked", (await LockRowAsync(fx, c.X.Org, rec)).Status);
        Assert.Equal("false", R2Pack.Field(await R2Pack.GetAsync(c.Marcus.Client, rec), "c3"));
    }

    // ============================================================================ AC2

    [Fact] // SAF-18-AC2: PATCH c4 false on the locked claim is 409 record_locked with the entry's text and no audit row; the addendum "Guard removed on 2027-06-10" setting withdrawn true is stored with records.packaddendum.added; stored c4 stays true; the effective view shows withdrawn true
    public async Task SAF18_AC2_GivenLockedClaim_WhenPatchedThenAddendum_ThenRefusedThenAddendum()
    {
        var c = await SetupAsync("ac2");
        var rec = await ClaimOkAsync(c);
        await LockAsync(c, rec);
        Now = Utc(2027, 6, 10, 15);
        var view = await R2Pack.GetAsync(c.Marcus.Client, rec);
        var seq = await SeqAsync(fx, c.X.Org);
        await R9Calc.RefusedAsync(await R2Pack.PatchAsync(c.Marcus.Client, rec, new() { ["c4"] = "false" }, R2Pack.RowVersion(view)), 409, RecordLocked, RecordLockedText, "edit of the locked claim");
        // Run 15 R4 (disclosed amendment, F1666): the refused edit of a locked record now writes exactly one records.regulatedaction.refused row (RC8)
        Assert.Single(await AuditSinceAsync(fx, c.X.Org, seq), r => r.StartsWith("records.", StringComparison.Ordinal));
        Assert.Single(await AuditSinceAsync(fx, c.X.Org, seq), r => r.StartsWith("records.regulatedaction.refused|", StringComparison.Ordinal));
        await R9Calc.OkAsync(await R2Pack.AddendumAsync(c.Marcus.Client, rec, "withdrawn", "true", "Guard removed on 2027-06-10"), "the addendum");
        Assert.Contains("Guard removed on 2027-06-10", await R3Sig.AuditTextAboutAsync(fx, c.X.Org, R2Pack.PackAddendumAdded, rec), StringComparison.Ordinal);
        Assert.Equal("true", R2Pack.Field(await R2Pack.GetAsync(c.Marcus.Client, rec), "c4"));
        Assert.Equal("true", R2Pack.Field(await R2Pack.EffectiveAsync(c.Marcus.Client, rec), "withdrawn"));
        Assert.Equal("locked", (await LockRowAsync(fx, c.X.Org, rec)).Status);
    }

    // ============================================================================ AC3

    [Fact] // SAF-18-AC3 / F503: c7 left empty, slot 1 signed: Dana's slot 2 is 422 required_fields_missing "Complete these answers before the final signature: c7."; nothing is locked and no slot 2 signature exists
    public async Task SAF18_AC3_GivenC7Empty_WhenSlotTwoSigned_Then422AndNotLocked()
    {
        var c = await SetupAsync("ac3");
        var rec = await ClaimOkAsync(c, fields: Answers(c, f => f.Remove("c7")));
        Now = Mar1.AddHours(1);
        await R3Sig.SignOkAsync(fx, c.Marcus, rec, 1, what: "slot 1 with c7 empty");
        Now = Mar2;
        await R9Calc.RefusedAsync(await R3Sig.SignAsync(fx, c.Dana, rec, 2), 422, RequiredMissing, "Complete these answers before the final signature: c7.", "slot 2 with c7 empty");
        Assert.Equal(0L, await R3Sig.SigCountAsync(fx, c.X.Org, rec, 2));
        var row = await LockRowAsync(fx, c.X.Org, rec);
        Assert.True(row.LockedAt is null && row.Status != "locked" && !row.Closed, $"not locked: {row}");
    }

    // ============================================================================ AC4

    [Fact] // SAF-18-AC4: decider and reviewer both Marcus: the save is 422 reviewer_same_as_decider (nothing stored); on a valid claim naming Dana, Luis signing slot 2 is 403 not_slot_signer
    public async Task SAF18_AC4_GivenSameDeciderReviewerOrWrongSigner_WhenSavedOrSigned_Then422And403()
    {
        var c = await SetupAsync("ac4");
        await R9Calc.RefusedAsync(await CreateAsync(c.Marcus.Client, c, "EXC-SAME", Answers(c, f => f["reviewer"] = c.Marcus.Id.ToString())), 422, "reviewer_same_as_decider", null,
            "decider = reviewer");
        Assert.Equal(0L, await fx.CountAsync(c.X.Org, "SELECT count(*) FROM app.pack_record WHERE title = 'EXC-SAME'"));
        var rec = await ClaimOkAsync(c);
        var view = await R2Pack.GetAsync(c.Marcus.Client, rec);
        await R9Calc.RefusedAsync(await R2Pack.PatchAsync(c.Marcus.Client, rec, new() { ["reviewer"] = c.Marcus.Id.ToString() }, R2Pack.RowVersion(view)), 422, "reviewer_same_as_decider", null,
            "an edit making the decider the reviewer");
        Now = Mar1.AddHours(1);
        await R3Sig.SignOkAsync(fx, c.Marcus, rec, 1, what: "slot 1");
        Now = Mar2;
        await R9Calc.RefusedAsync(await R3Sig.SignAsync(fx, c.Luis, rec, 2), 403, NotSlotSigner, null, "Luis signs the reviewer's slot");
        Assert.Equal(0L, await R3Sig.SigCountAsync(fx, c.X.Org, rec, 2));
    }

    // ============================================================================ AC5 (fixture incident type, SAF-18a)

    [Fact] // SAF-18-AC5 / S42 / F543: a fixture incident of type unexpected_energization on the grinder (2027-03-02): the safety coordinator (incident view) sees on the claim the warning with type and date only, never the incident's free text; a technician-level viewer without incident view sees no warning and no hint; the claim is not changed
    public async Task SAF18_AC5_GivenIncidentOnAsset_WhenCoordinatorAndOtherViewerOpenClaim_ThenWarningOnlyForIncidentViewer()
    {
        var e = await FixtureOrgAsync(fx, "x-ac5");
        var coordRole = await CustodyQaRoleAsync(e.X, "Safety coordinator", "pack_records.view", "pack_records.create", "pack_records.edit");
        var coordinator = await R2Pack.PersonAsync(fx, e.X, coordRole, "Cora", e.X.South);
        await R4P.RuleOkAsync(e.X.AdminA, "record_type", e.Incident, null, coordRole, "visible_only");
        var viewer = await R3Sig.SignerAsync(fx, e.X, "Tom", "view");
        var rec = await ClaimAsync(e.Marcus.Client, e);
        var before = await R2Pack.GetAsync(e.Marcus.Client, rec);
        Assert.Empty(before["warnings"] as JsonArray ?? []);

        const string secret = "QA-SECRET-DETAIL-7731";
        Now = Mar2;
        await R9Calc.OkAsync(await R2Pack.CreateAsync(coordinator.Client, R2Pack.RecordBody(e.Incident, e.X.South, "INC-0001",
            new() { ["incident_type"] = "unexpected_energization", ["occurred_on"] = "2027-03-02", ["details"] = secret }, e.Asset)), "the fixture incident on the grinder");
        await R9Calc.OkAsync(await R2Pack.CreateAsync(coordinator.Client, R2Pack.RecordBody(e.Incident, e.X.South, "INC-0002",
            new() { ["incident_type"] = "near_miss", ["occurred_on"] = "2027-03-03" }, e.Asset)), "a near miss (does not match)");

        var seen = await R2Pack.GetAsync(coordinator.Client, rec);
        var warnings = (seen["warnings"] as JsonArray)?.OfType<JsonObject>().ToList() ?? [];
        var w = Assert.Single(warnings);
        Assert.Equal("incident_on_asset", R9Calc.S(w, "code"));
        Assert.Equal("2027-03-02", R9Calc.S(w, "occurredOn"));
        Assert.Equal("An unexpected energization incident is recorded for this asset on 2027-03-02. Review this exception.", R9Calc.S(w, "message"));
        Assert.DoesNotContain(secret, seen.ToJsonString(), StringComparison.Ordinal);

        var other = await R2Pack.GetAsync(viewer.Client, rec);
        Assert.Empty(other["warnings"] as JsonArray ?? []);
        var text = other.ToJsonString();
        Assert.DoesNotContain("incident", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(secret, text, StringComparison.Ordinal);

        var after = await R2Pack.GetAsync(e.Marcus.Client, rec);
        Assert.Equal((R9Calc.S(before, "status"), R2Pack.RowVersion(before), before["fields"]!.ToJsonString()), (R9Calc.S(after, "status"), R2Pack.RowVersion(after), after["fields"]!.ToJsonString()));
    }

    private static Task<Guid> CustodyQaRoleAsync(R9Calc.Ctx x, string name, params string[] perms) => Wrenchwell.Tests.Integration.Run2.CustodyQa.CustomRoleAsync(x.AdminA, name, perms);

    // ============================================================================ AC6

    [Fact] // SAF-18-AC6 / A10: an Alpha user outside Plant 1 and Bravo's administrator reading Alpha's claim get the unknown-id 404 body; NC1 Marcus (Plant 1) reads it (200); NC2 Bravo records its own claim (201)
    public async Task SAF18_AC6_GivenAlphaClaim_WhenOutOfSiteAndOtherOrgRead_Then404AndNc()
    {
        var b = await R12Pack.OrgAsync(fx, "rx-ac6-b", Mar1);
        await ShippedOnAsync(fx, b);
        var c = await SetupAsync("ac6");
        var rec = await ClaimOkAsync(c);
        var path = $"{PackRecords}/{rec}";
        var unknownOut = await UnknownRecordAsync(c.X.OutOfSite);
        Assert.Equal(unknownOut, await NotFoundAsync(await c.X.OutOfSite.GetAsync(path), "Alpha user outside Plant 1"));
        var unknownB = await UnknownRecordAsync(b.AdminA);
        Assert.Equal(unknownB, await NotFoundAsync(await b.AdminA.GetAsync(path), "Bravo administrator"));
        await R2Pack.GetAsync(c.Marcus.Client, rec); // NC1
        var bravoGrinder = await R2Pack.AssetAsync(fx, b, b.South, "Bravo grinder", "BG");
        var bravoFields = new Dictionary<string, object?> { ["summary"] = "Bravo claim (QA)", ["equipment"] = bravoGrinder.ToString(), ["decider"] = b.AdminAId.ToString(), ["decided_on"] = "2027-03-01" };
        for (var i = 1; i <= 8; i++) bravoFields["c" + i] = "true";
        await R9Calc.OkAsync(await R2Pack.CreateAsync(b.AdminA, R2Pack.RecordBody(EnergyException, b.South, "EXC-B-1", bravoFields, bravoGrinder)), "NC2: Bravo records its own claim");
    }

    // ============================================================================ AC7

    [Fact] // SAF-18-AC7 / A1: Dana submits slot 2 twice in the same second (two sessions): exactly one signature and one records.packrecord.locked; the other answer is 409 signature_already_signed (the entry's slot_already_signed)
    public async Task SAF18_AC7_GivenConcurrentSlotTwo_WhenBothRun_ThenOneSignatureOneLock()
    {
        var c = await SetupAsync("ac7");
        var rec = await ClaimOkAsync(c);
        Now = Mar1.AddHours(1);
        await R3Sig.SignOkAsync(fx, c.Marcus, rec, 1, what: "slot 1");
        Now = Mar2;
        var second = await R3Sig.SignInAgainAsync(fx, c.X, c.Dana);
        var v = await R3Sig.VersionAsync(c.Dana.Client, rec);
        var both = await Task.WhenAll(R3Sig.PostSigAsync(c.Dana.Client, rec, R3Sig.SigBody(2, v, fx.Password, null)), R3Sig.PostSigAsync(second, rec, R3Sig.SigBody(2, v, fx.Password, null)));
        Assert.Equal(1, both.Count(r => r.IsSuccessStatusCode));
        await R9Calc.RefusedAsync(both.Single(r => !r.IsSuccessStatusCode), 409, AlreadySigned, null, "the second slot 2");
        Assert.Equal(1L, await R3Sig.SigCountAsync(fx, c.X.Org, rec, 2));
        Assert.Equal(1L, await R3Sig.AuditAboutAsync(fx, c.X.Org, Locked, rec));
    }

    [Fact] // SAF-18-AC7 (failing audit): with records.packrecord.locked refused at the database, slot 2 fails and no signature, no lock and no status change persist
    public async Task SAF18_AC7_GivenLockAuditFailing_WhenSlotTwoSigned_ThenNothingPersists()
    {
        var c = await SetupAsync("ac7f");
        var rec = await ClaimOkAsync(c);
        Now = Mar1.AddHours(1);
        await R3Sig.SignOkAsync(fx, c.Marcus, rec, 1, what: "slot 1");
        var status = (await LockRowAsync(fx, c.X.Org, rec)).Status;
        Now = Mar2;
        var res = await R9Calc.WithAuditRefusedAsync(fx, c.X.Org, Locked, () => R3Sig.SignAsync(fx, c.Dana, rec, 2));
        Assert.False(res.IsSuccessStatusCode, $"slot 2 fails with the lock audit refused: {(int)res.StatusCode}");
        Assert.Equal(0L, await R3Sig.SigCountAsync(fx, c.X.Org, rec, 2));
        var row = await LockRowAsync(fx, c.X.Org, rec);
        Assert.True(row.LockedAt is null && row.Status == status && !row.Closed, $"nothing persisted: {row}");
    }

    // ============================================================================ AC8

    [Fact] // SAF-18-AC8 / F502 / F522: a rule, an AI service account, an import (system job or user with source import_batch), a sync replay, a service account and a system job creating an energy_exception are each refused 403 regulated_action_person_only; exactly one records.regulatedaction.refused row with the actor kind and source survives each rolled-back unit; no record is stored
    public async Task SAF18_AC8_GivenNonPersons_WhenCreatingClaim_ThenEachRefusedWithOneRefusalRow()
    {
        var c = await SetupAsync("ac8c");
        foreach (var (kind, source, dbKind) in NonPersons())
        {
            var seq = await SeqAsync(fx, c.X.Org);
            var actor = kind == ActorKind.User ? c.Marcus.Id : kind == ActorKind.SystemJob ? SystemActor.Id : Guid.CreateVersion7();
            var ex = await InvokeAsync(c.X.Org, kind, actor, source, "PackRecordService", "CreateAsync",
                new { recordTypeCode = EnergyException, siteId = c.X.South, assetId = c.Grinder, title = "EXC-AUTO", fields = Answers(c) });
            Assert.True(IsPersonOnly(ex), $"{kind}/{source}: {Show(ex)}");
            await OneRefusalAsync(fx, c.X.Org, seq, dbKind, $"{kind}/{source} create", source, "pack_record");
        }

        Assert.Equal(0L, await fx.CountAsync(c.X.Org, "SELECT count(*) FROM app.pack_record WHERE title = 'EXC-AUTO'"));
    }

    [Fact] // SAF-18-AC8: the same actors signing slot 1 of a person's claim are each refused regulated_action_person_only (not signature_human_only), one refusal row each (no records.signature.refused beside it), no signature
    public async Task SAF18_AC8_GivenNonPersons_WhenSigningClaim_ThenEachRefusedWithOneRefusalRow()
    {
        var c = await SetupAsync("ac8s");
        var rec = await ClaimOkAsync(c);
        foreach (var (kind, source, dbKind) in NonPersons())
        {
            var seq = await SeqAsync(fx, c.X.Org);
            var actor = kind == ActorKind.User ? c.Marcus.Id : kind == ActorKind.SystemJob ? SystemActor.Id : Guid.CreateVersion7();
            var ex = await InvokeAsync(c.X.Org, kind, actor, source, "RecordSignatureService", "SignAsync", new { slotNo = 1, recordVersion = 1, password = fx.Password }, [rec]);
            Assert.True(IsPersonOnly(ex), $"{kind}/{source}: {Show(ex)}");
            await OneRefusalAsync(fx, c.X.Org, seq, dbKind, $"{kind}/{source} sign", source);
        }

        Assert.Equal(0L, await R3Sig.SigCountAsync(fx, c.X.Org, rec));
    }
}
