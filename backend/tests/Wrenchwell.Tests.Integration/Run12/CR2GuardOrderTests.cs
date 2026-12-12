using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run12.R12Rec;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 Gate 4 self-close review round 2 (QA32, red first; head 832b2ab0): code_review_r2_832b2ab0.json finding 5 under the Developer
/// disposition CR2-5 and ruling F1105 (consistency with F880: load under visibility first, then the person-only guard). Re-read on disk at the
/// head: RecordSignatureService.SignAsync (RecordSigning.cs:175-195), AssignAsync (:571-577) and WithdrawAsync (:609-614) call
/// RegulatedActorGate.RegulatedActorRecordAsync - which reads the record under row-level security only (PackRecordR12Support.cs:241-249) and
/// writes the refusal row - BEFORE records.VisibleAsync; WorkOrderService.AddPermitAsync (WorkOrderPermits.cs:29-32) calls
/// permitCore.RegulatedActorGuardAsync (a refusal row for ANY id, PermitService.cs:76-86) before VisibleAsync. A non-person of the organization
/// therefore gets 403 regulated_action_person_only plus a refusal row for a record or order at a site it cannot see (an existence oracle and an
/// audit row about an unseen record). QA contract (each lives here once; the Developer honours it or raises it):
/// G5a. (red) Ivo (pack_records view, edit and sign at Main Plant only) behind an import or a sync replay SIGNS slot 1 of the Plant 1 claim
///      EXC-0001 -> exactly the answer of an unknown record id (a 404 NotFound, the same type, code and message) and NO audit row; no signature.
/// G5b. (red) the same replay ASSIGNS Luis to slot 1 of the claim -> the unknown-id 404, no audit row, no assignment.
/// G5c. (red) the same replay WITHDRAWS Marcus's assignment of Luis -> the unknown-id 404 (an unknown record and assignment id), no audit row,
///      the assignment stays active.
/// G5d. (red) Olga (work_orders view and execute at Main Plant only) behind an import or a sync replay ADDS a cse_entry permit to a Plant 1 work
///      order -> a 404 NotFound identical to the answer for an unknown order id, NO audit row, no permit (today 403 and a refusal row; the unknown
///      id answers 403 with a row too, so the 404 itself is pinned).
/// G5e. (guard, sibling) Marcus (Plant 1) behind an import replay: sign, assign and withdraw on the claim he can see stay 403
///      regulated_action_person_only with exactly ONE refusal row each (actor kind user); nothing changes.
/// G5f. (guard, sibling) Luis (Plant 1) behind an import replay adding the permit to the visible order: 403 with exactly one refusal row; no permit.
/// G5g. (guard, cross-org) a Bravo import replay (its administrator) naming Alpha's claim (sign, assign, withdraw) or Alpha's order (add a permit)
///      gets the same answer as an unknown id; no audit row in Alpha.
/// The actor kinds that are not evaluated against a user's site grants (AI, rule, service account, job) are refused before any load by design
/// (F522; covered by CSESigningTests G31c and R2 tests) and are not pinned here. Synthetic data only; R12Rec E1 fixture organization (2027-03-01)
/// and R12Prc.NowWorldAsync for the order.
/// </summary>
public sealed class CR2GuardOrderTests(TestDatabase fx)
{
    public static TheoryData<string> Replays() => new() { "import_batch", "sync" };

    private sealed record R(Ext E, R2Pack.Person Ivo, Guid Claim, Guid Assignment);

    private async Task<R> RecordWorldAsync(string key)
    {
        var e = await FixtureOrgAsync(fx, "cr25" + key);
        var claim = await ClaimAsync(e.Marcus.Client, e);
        var assignment = R9Calc.Id(await R9Calc.OkAsync(await R9Calc.OpPostAsync(e.Marcus.Client, $"{PackRecords}/{claim}/slot-assignments", new { slotNo = 1, userId = e.Luis.Id }),
            "Marcus assigns Luis to slot 1"));
        var ivo = await R4P.PersonAsync(fx, e.X, "Ivo", [e.X.Main], "pack_records.view", "pack_records.edit", "pack_records.sign");
        return new R(e, ivo, claim, assignment);
    }

    private Task<Exception?> SignAsync(Guid org, Guid actor, string source, Guid record) =>
        InvokeAsync(org, ActorKind.User, actor, source, "RecordSignatureService", "SignAsync", new { slotNo = 1, recordVersion = 1, password = fx.Password }, [record]);

    private static Task<Exception?> AssignAsync(Guid org, Guid actor, string source, Guid record, Guid user) =>
        InvokeAsync(org, ActorKind.User, actor, source, "RecordSignatureService", "AssignAsync", new { slotNo = 1, userId = user }, [record]);

    private static Task<Exception?> WithdrawAsync(Guid org, Guid actor, string source, Guid record, Guid assignment) =>
        InvokeAsync(org, ActorKind.User, actor, source, "RecordSignatureService", "WithdrawAsync", new { reason = "Left the site (QA32 replay)" }, [record, assignment]);

    private Task<long> SignaturesAsync(Guid org, Guid record) => fx.CountAsync(org, "SELECT count(*) FROM app.record_signature WHERE pack_record_id = @r", ("r", record));

    private Task<long> AssignmentsAsync(Guid org, Guid record, bool activeOnly = false) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.record_slot_assignment WHERE pack_record_id = @r AND (NOT @a OR withdrawn_at IS NULL)", ("r", record), ("a", activeOnly));

    private static void Is404(Exception? ex, string what) =>
        Assert.True(ex is DomainException { Status: 404 }, $"{what}: the unknown-id 404 (F1105), got {Show(ex)}");

    private async Task UnseenAsync(Guid org, long seq, Exception? unknown, Exception? unseen, string what)
    {
        Is404(unseen, what);
        Assert.Equal(Show(unknown), Show(unseen));
        Assert.Empty(await AuditSinceAsync(fx, org, seq));
    }

    // ================================================================================= record signing, slot assign and withdraw (unseen site)

    [Theory] // G5a (red): an import/sync replay of Ivo (Main Plant only) signs the Plant 1 claim -> the unknown-id 404, no audit row (today 403 and a refusal row)
    [MemberData(nameof(Replays))]
    public async Task CR2_5_GivenRecordAtUnseenSite_WhenReplaySigns_ThenUnknownIdNoRow(string source)
    {
        var r = await RecordWorldAsync("a" + source[..2]);
        var unknown = await SignAsync(r.E.X.Org, r.Ivo.Id, source, Guid.CreateVersion7());
        var seq = await SeqAsync(fx, r.E.X.Org);
        await UnseenAsync(r.E.X.Org, seq, unknown, await SignAsync(r.E.X.Org, r.Ivo.Id, source, r.Claim), $"G5a: {source} replay signs");
        Assert.Equal(0L, await SignaturesAsync(r.E.X.Org, r.Claim));
    }

    [Theory] // G5b (red): the replay assigns a slot of the unseen claim -> the unknown-id 404, no audit row, no assignment (today 403 and a refusal row)
    [MemberData(nameof(Replays))]
    public async Task CR2_5_GivenRecordAtUnseenSite_WhenReplayAssigns_ThenUnknownIdNoRow(string source)
    {
        var r = await RecordWorldAsync("b" + source[..2]);
        var unknown = await AssignAsync(r.E.X.Org, r.Ivo.Id, source, Guid.CreateVersion7(), r.E.Dana.Id);
        var seq = await SeqAsync(fx, r.E.X.Org);
        await UnseenAsync(r.E.X.Org, seq, unknown, await AssignAsync(r.E.X.Org, r.Ivo.Id, source, r.Claim, r.E.Dana.Id), $"G5b: {source} replay assigns");
        Assert.Equal(1L, await AssignmentsAsync(r.E.X.Org, r.Claim));
    }

    [Theory] // G5c (red): the replay withdraws the assignment of the unseen claim -> the unknown-id 404, no audit row, still active (today 403 and a refusal row)
    [MemberData(nameof(Replays))]
    public async Task CR2_5_GivenRecordAtUnseenSite_WhenReplayWithdraws_ThenUnknownIdNoRow(string source)
    {
        var r = await RecordWorldAsync("c" + source[..2]);
        var unknown = await WithdrawAsync(r.E.X.Org, r.Ivo.Id, source, Guid.CreateVersion7(), Guid.CreateVersion7());
        var seq = await SeqAsync(fx, r.E.X.Org);
        await UnseenAsync(r.E.X.Org, seq, unknown, await WithdrawAsync(r.E.X.Org, r.Ivo.Id, source, r.Claim, r.Assignment), $"G5c: {source} replay withdraws");
        Assert.Equal(1L, await AssignmentsAsync(r.E.X.Org, r.Claim, activeOnly: true));
    }

    [Fact] // G5e (guard, sibling): Marcus (Plant 1) behind an import replay: sign, assign and withdraw on the visible claim -> 403 person-only, one refusal row each
    public async Task CR2_5_Sibling_GivenVisibleRecord_WhenReplaySignsAssignsWithdraws_ThenPersonOnlyOneRowEach()
    {
        var r = await RecordWorldAsync("s");
        var org = r.E.X.Org;
        var seq = await SeqAsync(fx, org);
        var ex = await SignAsync(org, r.E.Marcus.Id, "import_batch", r.Claim);
        Assert.True(IsPersonOnly(ex), "G5e sign: " + Show(ex));
        await OneRefusalAsync(fx, org, seq, "user", "G5e: import replay signs a visible claim");
        seq = await SeqAsync(fx, org);
        ex = await AssignAsync(org, r.E.Marcus.Id, "import_batch", r.Claim, r.E.Dana.Id);
        Assert.True(IsPersonOnly(ex), "G5e assign: " + Show(ex));
        await OneRefusalAsync(fx, org, seq, "user", "G5e: import replay assigns on a visible claim");
        seq = await SeqAsync(fx, org);
        ex = await WithdrawAsync(org, r.E.Marcus.Id, "import_batch", r.Claim, r.Assignment);
        Assert.True(IsPersonOnly(ex), "G5e withdraw: " + Show(ex));
        await OneRefusalAsync(fx, org, seq, "user", "G5e: import replay withdraws on a visible claim");
        Assert.Equal(0L, await SignaturesAsync(org, r.Claim));
        Assert.Equal(1L, await AssignmentsAsync(org, r.Claim, activeOnly: true));
    }

    [Fact] // G5g (guard, cross-org): a Bravo import replay naming Alpha's claim (sign, assign, withdraw) -> the unknown-id answer each; no audit row in Alpha
    public async Task CR2_5_CrossOrg_GivenBravoReplay_WhenActsOnAlphaRecord_ThenUnknownIdNoRow()
    {
        var r = await RecordWorldAsync("x");
        var b = await R12Pack.OrgAsync(fx, "rc-cr25x-b", Mar1);
        var seq = await SeqAsync(fx, r.E.X.Org);
        Assert.Equal(Show(await SignAsync(b.Org, b.AdminAId, "import_batch", Guid.CreateVersion7())), Show(await SignAsync(b.Org, b.AdminAId, "import_batch", r.Claim)));
        Assert.Equal(Show(await AssignAsync(b.Org, b.AdminAId, "import_batch", Guid.CreateVersion7(), b.AdminAId)),
            Show(await AssignAsync(b.Org, b.AdminAId, "import_batch", r.Claim, b.AdminAId)));
        Assert.Equal(Show(await WithdrawAsync(b.Org, b.AdminAId, "import_batch", Guid.CreateVersion7(), Guid.CreateVersion7())),
            Show(await WithdrawAsync(b.Org, b.AdminAId, "import_batch", r.Claim, r.Assignment)));
        Assert.Empty(await AuditSinceAsync(fx, r.E.X.Org, seq));
        Assert.Equal(1L, await AssignmentsAsync(r.E.X.Org, r.Claim, activeOnly: true));
    }

    // ================================================================================= a permit added to a work order (unseen site)

    private sealed record O(R12Prm.World W, Guid Order, Guid Version, R2Pack.Person Olga);

    private async Task<O> OrderWorldAsync(string key)
    {
        var w = await R12Prc.NowWorldAsync(fx, "cr25" + key);
        var v1 = await R12Prm.PublishedAsync(fx, w, R12Prm.Cse);
        var wo = await R12Prm.OrderAsync(fx, w, w.Tank);
        var olga = await R4P.PersonAsync(fx, w.X, "Olga", [w.X.Main], "work_orders.view", "work_orders.execute");
        _ = R12Prm.ServiceTypes; // loads the Work module for the service lookup
        return new O(w, wo, v1, olga);
    }

    private static Task<Exception?> AddPermitAsync(O o, Guid org, Guid actor, string source, Guid order) =>
        InvokeAsync(org, ActorKind.User, actor, source, "WorkOrderService", "AddPermitAsync",
            new { permitTemplateVersionId = o.Version, permitNumber = "P-0565", fieldValues = R12Prm.CseValues(o.W), requestedDurationMinutes = 240 }, [order]);

    private Task<long> PermitsAsync(Guid org, Guid order) => fx.CountAsync(org, "SELECT count(*) FROM app.work_order_permit WHERE work_order_id = @w", ("w", order));

    [Theory] // G5d (red): an import/sync replay of Olga (Main Plant only) adds a permit to the Plant 1 order -> the unknown-order 404, no audit row (today 403 and a refusal row)
    [MemberData(nameof(Replays))]
    public async Task CR2_5_GivenOrderAtUnseenSite_WhenReplayAddsPermit_ThenUnknownIdNoRow(string source)
    {
        var o = await OrderWorldAsync("d" + source[..2]);
        var org = o.W.X.Org;
        var unknown = await AddPermitAsync(o, org, o.Olga.Id, source, Guid.CreateVersion7());
        var seq = await SeqAsync(fx, org);
        await UnseenAsync(org, seq, unknown, await AddPermitAsync(o, org, o.Olga.Id, source, o.Order), $"G5d: {source} replay adds a permit");
        Assert.Equal(0L, await PermitsAsync(org, o.Order));
    }

    [Fact] // G5f (guard, sibling): Luis (Plant 1) behind an import replay adds a permit to the visible order -> 403 person-only with one refusal row; no permit
    public async Task CR2_5_Sibling_GivenVisibleOrder_WhenReplayAddsPermit_ThenPersonOnlyOneRow()
    {
        var o = await OrderWorldAsync("f");
        var org = o.W.X.Org;
        var seq = await SeqAsync(fx, org);
        var ex = await AddPermitAsync(o, org, o.W.Luis.Id, "import_batch", o.Order);
        Assert.True(IsPersonOnly(ex), "G5f: " + Show(ex));
        await OneRefusalAsync(fx, org, seq, "user", "G5f: import replay adds a permit to a visible order", "permit");
        Assert.Equal(0L, await PermitsAsync(org, o.Order));
    }

    [Fact] // G5g (guard, cross-org): a Bravo import replay adding a permit to Alpha's order -> the unknown-id answer; no audit row in Alpha; no permit
    public async Task CR2_5_CrossOrg_GivenBravoReplay_WhenAddsPermitToAlphaOrder_ThenUnknownIdNoRow()
    {
        var o = await OrderWorldAsync("x");
        var b = await R12Prm.BravoAsync(fx, "cr25x");
        var unknown = await AddPermitAsync(o, b.Org, b.AdminAId, "import_batch", Guid.CreateVersion7());
        var seq = await SeqAsync(fx, o.W.X.Org);
        Assert.Equal(Show(unknown), Show(await AddPermitAsync(o, b.Org, b.AdminAId, "import_batch", o.Order)));
        Assert.Empty(await AuditSinceAsync(fx, o.W.X.Org, seq));
        Assert.Equal(0L, await PermitsAsync(o.W.X.Org, o.Order));
    }
}
