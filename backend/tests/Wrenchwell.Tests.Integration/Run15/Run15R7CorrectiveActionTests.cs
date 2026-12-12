using System.Net;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run15.R15g;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;
using E = Wrenchwell.Tests.Integration.Run15.R15e;
using F6 = Wrenchwell.Tests.Integration.Run15.R15f;

namespace Wrenchwell.Tests.Integration.Run15;

/// <summary>
/// Run 15 R7, FDA-39 (corrective action record: every element a field, closing needs the decision fields, the verification signature closes and
/// seals, person only, replay of a draft from one source, isolation) and FDA-42 (closed records take addenda only: edit, status, reopen refused
/// 409 record_sealed_regulated with the addendum path; no automated actor; concurrency on close; isolation). Red first. Contract: R15g G1, G2, G3.
/// PD28, RC12 (the real sealed code). Synthetic data only; fixed dates (2027).
/// </summary>
public sealed class Run15R7CorrectiveActionTests(TestDatabase fx)
{
    // ============================================================================ FDA-39

    [Fact] // FDA-39-AC1: Lena's draft corrective action (trigger calibration, what happened filled) moves to open; closed is refused 422 required_fields_missing naming the six decision fields; no field defaults to a decision value
    public async Task FDA39_AC1_GivenDraftWithWhatHappenedOnly_WhenOpenedThenClosed_ThenClosingNeedsDecisionFields()
    {
        var w = await E.WorldAsync(fx, "39a1");
        var p = await PeopleAsync(fx, w);
        var id = await CreateOkAsync(p.Lena.Client, Body(w, CaType, "CA-0101", CaFields(Now.AddHours(-1))), "Lena drafts the corrective action");
        Assert.Equal("draft", await StatusOfAsync(fx, w.Org, id));
        await OpenAsync(p.Lena.Client, id);
        var body = await R9Calc.RefusedAsync(await R2Pack.StatusAsync(p.Lena.Client, id, "closed"), 422, RequiredFieldsMissing, null, "close with the decision fields empty");
        foreach (var f in new[] { "steps_identify_correct", "steps_reduce_recurrence", "evaluated_by", "evaluation_conclusion", "prevented_from_commerce", "decided_by" })
            Assert.Contains(f, body, StringComparison.Ordinal);
        Assert.Equal("open", await StatusOfAsync(fx, w.Org, id));
        var fields = (await R2Pack.GetAsync(p.Lena.Client, id))["fields"]!.ToJsonString();
        Assert.DoesNotContain("no_affected_product", fields, StringComparison.Ordinal);
        Assert.Null(R2Pack.Field(await R2Pack.GetAsync(p.Lena.Client, id), "prevented_from_commerce"));
    }

    [Fact] // FDA-39-AC1 / O1 (negative): signing the final verification slot with the decision fields empty does not close the record (the lock path evaluates required_for_status)
    public async Task FDA39_O1_GivenEmptyDecisionFields_WhenFinalSlotSigned_ThenRefusedAndOpen()
    {
        var w = await E.WorldAsync(fx, "39o1");
        var p = await PeopleAsync(fx, w);
        var id = await CreateOkAsync(p.Lena.Client, Body(w, CaType, "CA-0102", CaFields(Now.AddHours(-1))), "draft");
        await OpenAsync(p.Lena.Client, id);
        await R9Calc.OkAsync(await SignAsync(fx, p.Lena, id, 1), "slot 1 decision");
        await R9Calc.RefusedAsync(await SignAsync(fx, p.Rita, id, 2), 422, RequiredFieldsMissing, null, "verification with the decision fields empty");
        Assert.False((await R12Rec.LockRowAsync(fx, w.Org, id)).Closed, "the record stays open");
    }

    [Fact] // FDA-39-AC2: all elements filled, Lena signs slot 1; Lena signing slot 2 is 403 separation_of_duties; Rita signs slot 2: closed, sealed, records.signature.signed and records.packrecord.closed audited
    public async Task FDA39_AC2_GivenFilledRecord_WhenVerifiedByAnotherPerson_ThenClosedAndSealed()
    {
        var w = await E.WorldAsync(fx, "39a2");
        var p = await PeopleAsync(fx, w);
        var id = await CreateOkAsync(p.Lena.Client, Body(w, CaType, "CA-0103", CaFull(Now.AddHours(-1), p.Lena.Id)), "Lena records every element");
        await OpenAsync(p.Lena.Client, id);
        await R9Calc.OkAsync(await SignAsync(fx, p.Lena, id, 1), "Lena signs the decision");
        await R9Calc.RefusedAsync(await SignAsync(fx, p.Lena, id, 2), 403, Separation, null, "Lena verifies her own decision");
        Assert.False((await R12Rec.LockRowAsync(fx, w.Org, id)).Closed, "still open after the refused verification");
        await R9Calc.OkAsync(await SignAsync(fx, p.Rita, id, 2), "Rita verifies");
        var row = await R12Rec.LockRowAsync(fx, w.Org, id);
        Assert.True(row.Closed && row.Sealed, $"closed and sealed: {row}");
        Assert.Equal("closed", row.Status);
        Assert.True(await fx.CountAsync(w.Org, "SELECT count(*) FROM audit.audit_event WHERE action = @a AND new_value::text LIKE '%' || @r || '%'", ("a", SignatureSigned), ("r", id.ToString())) == 2,
            "two records.signature.signed rows");
        Assert.Equal(1L, await AuditAsync(fx, w.Org, RecordClosed, id));
    }

    [Theory] // FDA-39-AC3 (negative): AI, rule, API key, job, import and sync callers creating a corrective action, setting decided_by or signing slot 1 are each refused 403 with ONE records.regulatedaction.refused row carrying the actor kind; nothing stored
    [MemberData(nameof(NonPersonSources), MemberType = typeof(R15g))]
    public async Task FDA39_AC3_GivenNonPersonActor_WhenCreatingEditingOrSigning_ThenRefusedOneRowEach(string key)
    {
        var (kind, source, dbKind) = NonPerson(key);
        var w = await E.WorldAsync(fx, "39n" + Math.Abs(key.GetHashCode(StringComparison.Ordinal) % 9973));
        var p = await PeopleAsync(fx, w);
        var open = await CreateOkAsync(p.Lena.Client, Body(w, CaType, "CA-0104", CaFields(Now.AddHours(-1))), "a person's open record");
        await OpenAsync(p.Lena.Client, open);
        var actor = ActorOf(kind, p.Lena.Id);

        var seq = await R12Rec.SeqAsync(fx, w.Org);
        var ex = await R12Rec.InvokeAsync(w.Org, kind, actor, source, "PackRecordService", "CreateAsync",
            new { recordTypeCode = E.C(w, CaType), siteId = w.Plant1, title = "CA-AUTO", fields = CaFields(Now.AddHours(-1)) });
        Assert.True(ex is CodedException { Status: 403 }, $"{key} create: {R12Rec.Show(ex)}");
        await R12Rec.OneRefusalAsync(fx, w.Org, seq, dbKind, $"{key} create", source);

        seq = await R12Rec.SeqAsync(fx, w.Org);
        ex = await R12Rec.InvokeAsync(w.Org, kind, actor, source, "PackRecordService", "EditAsync",
            new { fields = new Dictionary<string, object?> { ["decided_by"] = p.Lena.Id.ToString() }, rowVersion = 1 }, [open]);
        Assert.True(ex is CodedException { Status: 403 }, $"{key} edit: {R12Rec.Show(ex)}");
        await R12Rec.OneRefusalAsync(fx, w.Org, seq, dbKind, $"{key} edit", source);

        seq = await R12Rec.SeqAsync(fx, w.Org);
        ex = await R12Rec.InvokeAsync(w.Org, kind, actor, source, "RecordSignatureService", "SignAsync", new { slotNo = 1, recordVersion = 1, password = fx.Password }, [open]);
        Assert.True(ex is CodedException { Status: 403 }, $"{key} sign: {R12Rec.Show(ex)}");
        await R12Rec.OneRefusalAsync(fx, w.Org, seq, dbKind, $"{key} sign", source);

        Assert.Equal(1L, await RecordsOfAsync(fx, w, CaType));
        Assert.Null(R2Pack.Field(await R2Pack.GetAsync(p.Lena.Client, open), "decided_by"));
        Assert.Equal(0L, await R3Sig.SigCountAsync(fx, w.Org, open));
    }

    [Fact] // FDA-39-AC4 (replay): the confirmed draft from the approved out-of-tolerance CAL-0042 sent five times (two at once) gives ONE record linked calibration_record to CAL-0042 (source_ref draft:calibration:<id>:fda_corrective_action) and one food.action.draft_created row
    public async Task FDA39_AC4_GivenOneSource_WhenDraftSentFiveTimes_ThenOneRecordOneLinkOneRow()
    {
        var (w, ref01) = await F6.CalWorldAsync(fx, "r7-39a4");
        var p = await PeopleAsync(fx, w);
        var th = await F6.InstrumentAsync(fx, w, "TH-42");
        var cal = await F6.RecordOkAsync(w.Priya, F6.FailBody(th.Id, w.PriyaId, ref01.Id));
        await R9Calc.OkAsync(await F6.ApproveAsync(w.Dana, cal), "approve CAL-0042 (out of tolerance)");
        var body = DraftBody("calibration", cal, E.C(w, CaType), "lena-cal-0042");
        var raced = await Task.WhenAll(DraftFromAsync(p.Lena.Client, body), DraftFromAsync(p.Lena.Client.Clone(Host(fx)), body));
        Assert.All(raced, r => Assert.True(E.Is2xx(r) || r.StatusCode == HttpStatusCode.Conflict, $"a raced confirm answers the record or 409, never 500: {(int)r.StatusCode}"));
        for (var i = 0; i < 3; i++) Assert.True(E.Is2xx(await DraftFromAsync(p.Lena.Client, body)), "a replay answers the same record");
        var ids = await BySourceRefAsync(fx, w.Org, DraftRef("calibration", cal, E.C(w, CaType)));
        var id = Assert.Single(ids);
        Assert.Equal(1L, await RecordsOfAsync(fx, w, CaType));
        Assert.Equal(1L, await LinksAsync(fx, w.Org, id, "calibration_record", cal));
        Assert.Equal(1L, await AuditAsync(fx, w.Org, DraftCreated));
        Assert.Equal("draft", await StatusOfAsync(fx, w.Org, id));
        Assert.Equal("calibration", R2Pack.Field(await R2Pack.GetAsync(p.Lena.Client, id), "trigger_kind"));
    }

    [Fact] // FDA-39-AC5 (isolation): Lena linking Bravo's calibration record id to her corrective action is 404 (as an unknown id); Nadia reading Alpha's record is 404 with the unknown-id body; control: Lena reads hers, 200
    public async Task FDA39_AC5_GivenBravo_WhenLinkingForeignTargetOrReading_ThenNotFound()
    {
        var (w, ref01) = await F6.CalWorldAsync(fx, "r7-39a5");
        var p = await PeopleAsync(fx, w);
        var id = await CreateOkAsync(p.Lena.Client, Body(w, CaType, "CA-0105", CaFields(Now.AddHours(-1))), "Lena's record");
        var keep = Now;
        var (b, bref) = await F6.CalWorldAsync(fx, "r7-39a5b");
        Now = keep;
        var bth = await F6.InstrumentAsync(fx, b, "TH-B1");
        var bcal = await F6.RecordOkAsync(b.Priya, F6.PassBody(bth.Id, b.PriyaId, bref.Id));
        await R9Calc.OkAsync(await F6.ApproveAsync(b.Dana, bcal), "Bravo's approved record");

        var unknownLink = await R12Rec.NotFoundAsync(await R12Rec.LinkAsync(p.Lena.Client, id, "calibration_record", Guid.CreateVersion7()), "link an unknown calibration id");
        Assert.Equal(unknownLink, await R12Rec.NotFoundAsync(await R12Rec.LinkAsync(p.Lena.Client, id, "calibration_record", bcal), "link Bravo's calibration record"));
        Assert.Equal(0L, await LinksAsync(fx, w.Org, id, "calibration_record"));
        await E.SameNotFoundAsync(() => b.Priya.GetAsync($"{PackRecords}/{Guid.CreateVersion7()}"), () => b.Priya.GetAsync($"{PackRecords}/{id}"), "Nadia reads Alpha's record");
        await R9Calc.OkAsync(await p.Lena.Client.GetAsync($"{PackRecords}/{id}"), "control: Lena reads her record");
        Assert.True(E.Is2xx(await R12Rec.LinkAsync(p.Lena.Client, id, "calibration_record", await AlphaCalAsync(w, ref01))), "control: an Alpha calibration record links");
    }

    private async Task<Guid> AlphaCalAsync(E.W w, R6Q.AssetRef ref01)
    {
        var th = await F6.InstrumentAsync(fx, w, "TH-A9");
        var cal = await F6.RecordOkAsync(w.Priya, F6.PassBody(th.Id, w.PriyaId, ref01.Id));
        await R9Calc.OkAsync(await F6.ApproveAsync(w.Dana, cal), "an Alpha record");
        return cal;
    }

    // ============================================================================ FDA-42

    [Fact] // FDA-42-AC1: Lena edits what_happened on the closed CA-0011 and moves it back to open: both 409 record_sealed_regulated offering the addendum path, nothing changes, one records.regulatedaction.refused row per attempt with actor kind user
    public async Task FDA42_AC1_GivenClosedRecord_WhenEditedOrStatusMoved_ThenSealedWithAddendumPathOneRowEach()
    {
        var w = await E.WorldAsync(fx, "42a1");
        var p = await PeopleAsync(fx, w);
        var id = await ClosedCaAsync(fx, w, p.Lena, p.Rita);
        var before = (await R2Pack.GetAsync(p.Lena.Client, id))["fields"]!.ToJsonString();
        var refusals = await AuditAsync(fx, w.Org, RegulatedRefused);
        await SealedAsync(await PatchFreshAsync(p.Lena.Client, id, new Dictionary<string, object?> { ["what_happened"] = "Rewritten after the fact" }), "edit what_happened");
        await SealedAsync(await R2Pack.StatusAsync(p.Lena.Client, id, "open"), "move the closed record to open");
        Assert.Equal(refusals + 2, await AuditAsync(fx, w.Org, RegulatedRefused));
        Assert.All((await AuditRowsAsync(fx, w.Org, RegulatedRefused)).TakeLast(2), r => Assert.StartsWith("user|", r, StringComparison.Ordinal));
        Assert.Equal(before, (await R2Pack.GetAsync(p.Lena.Client, id))["fields"]!.ToJsonString());
        Assert.Equal("closed", await StatusOfAsync(fx, w.Org, id));
    }

    [Fact] // FDA-42-AC2: a dated addendum with a reason is stored and the original fields stay; reopen by an administrator is 409 record_sealed_regulated with one refusal row; never reopened
    public async Task FDA42_AC2_GivenClosedRecord_WhenAddendumThenReopen_ThenAddendumStoredReopenRefused()
    {
        var w = await E.WorldAsync(fx, "42a2");
        var p = await PeopleAsync(fx, w);
        var id = await ClosedCaAsync(fx, w, p.Lena, p.Rita);
        var original = R2Pack.Field(await R2Pack.GetAsync(p.Lena.Client, id), "product_lot");
        await R9Calc.OkAsync(await R2Pack.AddendumAsync(p.Lena.Client, id, "product_lot", "Lot 27-061, lot 27-062, lot 27-063", "Lot list corrected after supplier call"), "Lena's addendum");
        Assert.Equal(1L, await AddendaAsync(fx, w.Org, id));
        Assert.Equal(1L, await fx.CountAsync(w.Org, "SELECT count(*) FROM app.pack_record_addendum WHERE pack_record_id = @r AND reason = 'Lot list corrected after supplier call' AND created_at IS NOT NULL", ("r", id)));
        Assert.Equal(original, R2Pack.Field(await R2Pack.GetAsync(p.Lena.Client, id), "product_lot"));
        var refusals = await AuditAsync(fx, w.Org, RegulatedRefused);
        await SealedAsync(await R2Pack.ReopenAsync(w.Priya, id), "an administrator reopens");
        Assert.Equal(refusals + 1, await AuditAsync(fx, w.Org, RegulatedRefused));
        Assert.Equal("closed", await StatusOfAsync(fx, w.Org, id));
    }

    [Theory] // FDA-42-AC3 (negative): rule, import, sync, API key, job and AI each editing, moving the status, signing and adding an addendum on CA-0011 are refused 403 with exactly one audit row per attempt carrying the actor kind; nothing changes
    [MemberData(nameof(NonPersonSources), MemberType = typeof(R15g))]
    public async Task FDA42_AC3_GivenNonPersonActor_WhenTouchingClosedRecord_ThenRefusedOneRowEach(string key)
    {
        var (kind, source, dbKind) = NonPerson(key);
        var w = await E.WorldAsync(fx, "42n" + Math.Abs(key.GetHashCode(StringComparison.Ordinal) % 9973));
        var p = await PeopleAsync(fx, w);
        var id = await ClosedCaAsync(fx, w, p.Lena, p.Rita);
        var actor = ActorOf(kind, p.Lena.Id);
        var attempts = new (string Method, object Body)[]
        {
            ("EditAsync", new { fields = new Dictionary<string, object?> { ["what_happened"] = "machine" }, rowVersion = 1 }),
            ("ChangeStatusAsync", new { toStatus = "open", reason = "machine reopen" }),
            ("AddAddendumAsync", new { fieldCode = "product_lot", newValue = "machine", reason = "machine addendum" }),
        };
        foreach (var (method, body) in attempts)
        {
            var seq = await R12Rec.SeqAsync(fx, w.Org);
            var ex = await R12Rec.InvokeAsync(w.Org, kind, actor, source, "PackRecordService", method, body, [id]);
            // Run 15 R7 (disclosed amendment, F1700): the status route loads the record under visibility FIRST for every actor kind (pinned core
            // ruling F1463/F1469, Run14 RefrigerantReviewFixR7Tests FXR6_1): a service account whose id holds no grant at the record's site gets
            // the unknown 404 and writes NO row; the person-only 403 with one refusal row for a key that HAS the grant is proven through a real
            // key in FDA42_AC3_GivenServiceAccountKeyWithGrant_WhenTouchingClosedRecord_ThenRefusedOneRowEach
            if (kind == ActorKind.ServiceAccount && method == "ChangeStatusAsync")
            {
                Assert.True(ex is NotFoundException || ex is CodedException { Status: 404 }, $"{key} {method} (no site grant): the unknown 404 first: {R12Rec.Show(ex)}");
                Assert.Empty(await R12Rec.AuditSinceAsync(fx, w.Org, seq));
                continue;
            }

            Assert.True(ex is CodedException { Status: 403 }, $"{key} {method}: {R12Rec.Show(ex)}");
            await R12Rec.OneRefusalAsync(fx, w.Org, seq, dbKind, $"{key} {method}", source);
        }

        var sseq = await R12Rec.SeqAsync(fx, w.Org);
        var sx = await R12Rec.InvokeAsync(w.Org, kind, actor, source, "RecordSignatureService", "SignAsync", new { slotNo = 2, recordVersion = 1, password = fx.Password }, [id]);
        Assert.True(sx is CodedException { Status: 403 }, $"{key} sign: {R12Rec.Show(sx)}");
        await R12Rec.OneRefusalAsync(fx, w.Org, sseq, dbKind, $"{key} sign", source);
        Assert.Equal(0L, await AddendaAsync(fx, w.Org, id));
        Assert.Equal("closed", await StatusOfAsync(fx, w.Org, id));
    }

    [Fact] // FDA-42-AC3 (negative, Run 15 R7 disclosed amendment F1700): a REAL service account key holding pack_records.view/edit (it sees CA-0011) editing, moving the status and adding an addendum through the API is refused 403 regulated_action_person_only with exactly one refusal row each (the key's own api_key_used row set aside); nothing changes
    public async Task FDA42_AC3_GivenServiceAccountKeyWithGrant_WhenTouchingClosedRecord_ThenRefusedOneRowEach()
    {
        var w = await E.WorldAsync(fx, "42nk");
        var p = await PeopleAsync(fx, w);
        var id = await ClosedCaAsync(fx, w, p.Lena, p.Rita);
        var before = (await R2Pack.GetAsync(p.Lena.Client, id))["fields"]!.ToJsonString();
        var key = await R4P.MachineKeyAsync(w.X, "pack_records.view", "pack_records.create", "pack_records.edit");
        Assert.True(key is not null, "pack_records.view/create/edit are machine scopes");
        var calls = new (string What, HttpMethod Method, string Path, object Body)[]
        {
            ("status", HttpMethod.Post, $"{PackRecords}/{id}/status", new { toStatus = "open", reason = "Feed reopen attempt" }),
            ("edit", HttpMethod.Patch, $"{PackRecords}/{id}", new { fields = new Dictionary<string, object?> { ["what_happened"] = "machine" }, rowVersion = 1 }),
            ("addendum", HttpMethod.Post, $"{PackRecords}/{id}/addenda", new { fieldCode = "product_lot", newValue = "machine", reason = "Feed addendum attempt" }),
        };
        foreach (var (what, method, path, body) in calls)
        {
            using var http = R4P.Machine(fx, key!);
            var seq = await R12Rec.SeqAsync(fx, w.Org);
            using var req = new HttpRequestMessage(method, path) { Content = System.Net.Http.Json.JsonContent.Create(body) };
            await R9Calc.RefusedAsync(await http.SendAsync(req), 403, R12Rec.PersonOnly, null, "a service account key with the grant: " + what);
            await R12Rec.OneRefusalAsync(fx, w.Org, seq, "service_account", "the service account key: " + what);
        }

        Assert.Equal(0L, await AddendaAsync(fx, w.Org, id));
        Assert.Equal("closed", await StatusOfAsync(fx, w.Org, id));
        Assert.Equal(before, (await R2Pack.GetAsync(p.Lena.Client, id))["fields"]!.ToJsonString());
    }

    [Fact] // FDA-42-AC4 (concurrency): Lena's and Rita's devices sign the verification slot at the same instant: one signature, the record closes once, the other 409 (signature_already_signed / slot_signed); an addendum after the close is stored; a repeated signed call with the same operation id answers the stored result
    public async Task FDA42_AC4_GivenTwoDevices_WhenVerificationSignedTogether_ThenOneSignatureOneClose()
    {
        var w = await E.WorldAsync(fx, "42a4");
        var p = await PeopleAsync(fx, w);
        var tomRita = await ReviewerAsync(fx, w, "Ines");
        var id = await CreateOkAsync(p.Lena.Client, Body(w, CaType, "CA-0106", CaFull(Now.AddHours(-1), p.Lena.Id)), "record");
        await OpenAsync(p.Lena.Client, id);
        await R9Calc.OkAsync(await SignAsync(fx, p.Lena, id, 1), "decision");
        var op = Guid.NewGuid().ToString();
        var (a, b) = await F6.TogetherAsync(() => R3Sig.SignAsync(fx, p.Rita, id, 2, op: op), () => R3Sig.SignAsync(fx, tomRita, id, 2));
        Assert.Equal(1, F6.Ok(a, b));
        var loser = a.IsSuccessStatusCode ? b : a;
        var text = await loser.Content.ReadAsStringAsync();
        Assert.True(loser.StatusCode == HttpStatusCode.Conflict && (text.Contains("signature_already_signed", StringComparison.Ordinal) || text.Contains("slot_signed", StringComparison.Ordinal)
                                                                   || text.Contains("record_version_changed", StringComparison.Ordinal) || text.Contains(Sealed, StringComparison.Ordinal)),
            $"the loser is a 409 conflict: {(int)loser.StatusCode} {text}");
        Assert.Equal(1L, await R3Sig.SigCountAsync(fx, w.Org, id, 2));
        Assert.Equal(1L, await AuditAsync(fx, w.Org, RecordClosed, id));
        await R9Calc.OkAsync(await R2Pack.AddendumAsync(p.Lena.Client, id, "product_lot", "Lot 27-061", "Second lot released in error, removed"), "addendum after the close");
        if (a.IsSuccessStatusCode) Assert.True(E.Is2xx(await R3Sig.SignAsync(fx, p.Rita, id, 2, op: op)), "the repeated signed call with the same operation id answers the stored result");
        Assert.Equal(1L, await R3Sig.SigCountAsync(fx, w.Org, id, 2));
    }

    [Fact] // FDA-42-AC5 (isolation): Nadia (Bravo) and Ravi (Plant 2 only) reading CA-0011, posting an addendum and editing get the unknown-id 404 body; nothing changes; control: Lena reads 200
    public async Task FDA42_AC5_GivenOtherOrgOrSite_WhenReadingOrWriting_ThenSameNotFound()
    {
        var w = await E.WorldAsync(fx, "42a5");
        var p = await PeopleAsync(fx, w);
        var id = await ClosedCaAsync(fx, w, p.Lena, p.Rita);
        var b = await E.BravoAsync(fx, "42a5");
        foreach (var (who, c) in new[] { ("Nadia", b.Priya), ("Ravi", w.Ravi) })
        {
            await E.SameNotFoundAsync(() => c.GetAsync($"{PackRecords}/{Guid.CreateVersion7()}"), () => c.GetAsync($"{PackRecords}/{id}"), who + " reads CA-0011");
            await E.SameNotFoundAsync(() => R2Pack.AddendumAsync(c, Guid.CreateVersion7(), "product_lot", "x", "Foreign addendum attempt"),
                () => R2Pack.AddendumAsync(c, id, "product_lot", "x", "Foreign addendum attempt"), who + " adds an addendum");
            await E.SameNotFoundAsync(() => R2Pack.PatchAsync(c, Guid.CreateVersion7(), new Dictionary<string, object?> { ["what_happened"] = "x" }, 1),
                () => R2Pack.PatchAsync(c, id, new Dictionary<string, object?> { ["what_happened"] = "x" }, 1), who + " edits");
        }

        Assert.Equal(0L, await AddendaAsync(fx, w.Org, id));
        await R9Calc.OkAsync(await p.Lena.Client.GetAsync($"{PackRecords}/{id}"), "control: Lena reads CA-0011");
    }
}
