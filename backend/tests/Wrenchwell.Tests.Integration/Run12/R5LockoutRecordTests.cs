using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run12.R12Lock;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 R5 (QA22, red first): SAF-37 lockout record on a work order (Functional Spec Safety R5 3.1, 3.2, 5; Addendum S5, S8, S15, S16, S27;
/// forks F502, F504, F509). Contract: R12LockoutSupport.cs L1 to L3, L7 to L9. Isolation (SAF-37-AC5) is in R5LockoutIsolationTests. Red today:
/// no lockout_record type, no /lockout-records routes, no LockoutRecordService.
/// </summary>
public sealed class R5LockoutRecordTests(TestDatabase fx)
{
    // ============================================================================ AC1

    [Fact] // SAF-37-AC1: Ana opens the record on the pinned WO-1042 at 07:10 and applies L-118 at 07:12; Ben applies T-044 at 07:20: links to the order, the asset and the pinned revision; two device rows each under its own user at 13:12Z / 13:20Z; recorded_at the database clock; records.packrecord.created of type lockout_record and two records.packentry.added (device)
    public async Task SAF37_AC1_GivenPinnedOrder_WhenTwoPeopleApply_ThenLinksAndOwnRows()
    {
        var w = await WorldAsync(fx, "37ac1");
        Now = Mar8(6, 30);
        var wo = await PinnedOrderAsync(fx, w);
        Now = Mar8(7, 10);
        var rec = await OpenAsync(w.Ana.Client, wo, what: "Ana opens the record (the revision from the pin)");
        Now = Mar8(7, 12);
        var l118 = await AppliedAsync(w.Ana.Client, rec, "L-118", "lock", "Main disconnect", "electrical");
        Now = Mar8(7, 20);
        var t044 = await AppliedAsync(w.Ben.Client, rec, "T-044", "tag", "Air supply valve", "pneumatic");
        var db = await R12Rec.DbNowAsync(fx);

        var links = await R12Insp.LinkRowsAsync(fx, w.Org, rec);
        Assert.Contains(links, l => l.StartsWith($"work_order|{wo}|", StringComparison.Ordinal));
        Assert.Contains(links, l => l.StartsWith($"asset|{w.Press4}|", StringComparison.Ordinal));
        Assert.Contains(links, l => l.StartsWith($"document_revision|{w.Rev}|", StringComparison.Ordinal));

        var a = await RowAsync(fx, w.Org, rec, l118);
        var b = await RowAsync(fx, w.Org, rec, t044);
        Assert.Equal(("device", "applied", w.Ana.Id, "L-118"), (a.Kind, a.Status, a.Actor, a.F("code")));
        Assert.Equal(("device", "applied", w.Ben.Id, "T-044"), (b.Kind, b.Status, b.Actor, b.F("code")));
        Assert.Equal(("lock", "Main disconnect", "tag", "Air supply valve"), (a.F("device_kind"), a.F("point_label"), b.F("device_kind"), b.F("point_label")));
        Assert.Equal(Utc(2027, 3, 8, 13, 12), a.OccurredAt);
        Assert.Equal(Utc(2027, 3, 8, 13, 20), b.OccurredAt);
        R12Rec.IsDbClock(a.RecordedAt, db, a.OccurredAt, "L-118 recorded_at");
        Assert.DoesNotContain(w.Ben.Id.ToString(), a.FieldsText, StringComparison.Ordinal);
        Assert.DoesNotContain(w.Ana.Id.ToString(), b.FieldsText, StringComparison.Ordinal);

        Assert.Equal(1L, await CreatedAuditAsync(fx, w.Org, rec));
        Assert.Equal(2L, await EntryAuditAsync(fx, w.Org, rec, EntryAdded, "device"));
        Assert.Equal("approved", await WoStatusAsync(fx, w.Org, wo));
        var view = await ViewTextAsync(w.Carla.Client, rec);
        Assert.Contains("L-118", view, StringComparison.Ordinal);
        Assert.Contains("T-044", view, StringComparison.Ordinal);
    }

    // ============================================================================ AC2

    [Theory] // SAF-37-AC2: Ben applies L-119 naming Ana (appliedBy or onBehalfOf): 422 entry_actor_is_caller with the text; no entry, no audit row
    [InlineData("appliedBy")]
    [InlineData("onBehalfOf")]
    public async Task SAF37_AC2_GivenOtherPersonNamed_WhenApplying_Then422NothingWritten(string field)
    {
        var w = await WorldAsync(fx, "37ac2" + field[..2]);
        var wo = await PinnedOrderAsync(fx, w);
        Now = Mar8(7, 10);
        var rec = await OpenAsync(w.Ana.Client, wo);
        var seq = await R12Rec.SeqAsync(fx, w.Org);
        var body = DeviceBody("L-119");
        body[field] = w.Ana.Id;
        await R9Calc.RefusedAsync(await ApplyAsync(w.Ben.Client, rec, body), 422, ActorIsCaller, ActorIsCallerText, "Ben applies on behalf of Ana");
        Assert.Empty(await DevicesAsync(fx, w.Org, rec));
        Assert.Empty(await R12Rec.AuditSinceAsync(fx, w.Org, seq));
    }

    // ============================================================================ AC3

    [Fact] // SAF-37-AC3: on an order with no pin, revision 2 (superseded 2027-02-01) is 422 revision_superseded with the text, the draft revision 4 is 422 revision_not_approved, a noProcedureReason without a revision is 201 with no revision link; the order status never changes
    public async Task SAF37_AC3_GivenSupersededOrDraft_WhenCreated_ThenRefusedAndReasonPathSucceeds()
    {
        var w = await WorldAsync(fx, "37ac3", revisions: 3);
        Now = Chi(2027, 2, 5, 9);
        var draft = await R12Proc.DraftAsync(w.L, w.Doc, "Revision 4: QA draft");
        Assert.Equal(4, draft.No);
        var rev2 = await R12Proc.RevisionIdAsync(fx, w.Org, w.Doc, 2);
        var rev4 = await R12Proc.RevisionIdAsync(fx, w.Org, w.Doc, 4);
        Now = Mar8(6);
        var wo = await OrderAsync(fx, w, w.Press5, "WO-1043 temporary conveyor");
        Now = Mar8(7, 10);

        await R9Calc.RefusedAsync(await CreateAsync(w.Ana.Client, CreateBody(wo, rev2)), 422, Superseded, SupersededText, "revision 2");
        await R9Calc.RefusedAsync(await CreateAsync(w.Ana.Client, CreateBody(wo, rev4)), 422, NotApproved, null, "draft revision 4");
        Assert.Equal(0L, await RecordCountAsync(fx, w.Org));
        Assert.Equal("approved", await WoStatusAsync(fx, w.Org, wo));

        var made = await R12Rec.CreatedAsync(await CreateAsync(w.Ana.Client, CreateBody(wo, null, noProcedureReason: "No procedure on file for temporary conveyor")), "no procedure, reason given");
        var rec = R9Calc.Id(made);
        Assert.DoesNotContain(await R12Insp.LinkRowsAsync(fx, w.Org, rec), l => l.StartsWith("document_revision|", StringComparison.Ordinal));
        Assert.Contains(await R12Insp.LinkRowsAsync(fx, w.Org, rec), l => l.StartsWith($"work_order|{wo}|", StringComparison.Ordinal));
        Assert.Equal("approved", await WoStatusAsync(fx, w.Org, wo));
    }

    [Theory] // SAF-37 design / spec 5: no revision and no reason is 422 procedure_required; a reason under 10 or over 500 characters is refused (422); exactly 10 is accepted
    [InlineData(null, false)]
    [InlineData("Too short", false)]
    [InlineData("Ten chars!", true)]
    [InlineData("LONG", false)]
    public async Task SAF37_GivenNoRevision_WhenReasonMissingOrOutOfRange_Then422(string? reason, bool ok)
    {
        var w = await WorldAsync(fx, "37rq" + (reason?.Length ?? 0));
        var wo = await OrderAsync(fx, w, w.Press5, "WO-1044 conveyor guard");
        Now = Mar8(7, 10);
        var text = reason == "LONG" ? new string('r', 501) : reason;
        var res = await CreateAsync(w.Ana.Client, CreateBody(wo, null, noProcedureReason: text));
        if (ok)
        {
            await R12Rec.CreatedAsync(res, "a 10-character reason");
            return;
        }

        Assert.Equal(422, (int)res.StatusCode);
        if (reason is null) await R9Calc.RefusedAsync(res, 422, ProcedureRequired, null, "no revision, no reason");
        Assert.Equal(0L, await RecordCountAsync(fx, w.Org));
    }

    // ============================================================================ AC4

    [Fact] // SAF-37-AC4: Eli (template, no authorized qualification) applies L-120 with no before notice: saved (201) with warnings not_authorized_for_procedure and affected_not_notified_before_application, stored on the entry; the SAF-35 path records the warning
    public async Task SAF37_AC4_GivenUnauthorizedApplier_WhenApplying_ThenWarnedNotBlocked()
    {
        var w = await WorldAsync(fx, "37ac4");
        var eli = await AuthorizedAsync(fx, w, "Eli");
        var wo = await PinnedOrderAsync(fx, w);
        Now = Mar8(7, 10);
        var rec = await OpenAsync(w.Ana.Client, wo);
        var seq = await R12Rec.SeqAsync(fx, w.Org);
        Now = Mar8(7, 25);
        var res = await ApplyAsync(eli.Client, rec, DeviceBody("L-120"));
        var body = await R12Rec.CreatedAsync(res, "Eli applies L-120");
        Assert.Contains(NotAuthorized, WarningsText(body), StringComparison.Ordinal);
        Assert.Contains(NotNotifiedBefore, WarningsText(body), StringComparison.Ordinal);
        var row = Assert.Single(await DevicesAsync(fx, w.Org, rec, "L-120"));
        Assert.Equal(eli.Id, row.Actor);
        Assert.Contains(NotAuthorized, row.FieldsText, StringComparison.Ordinal);
        Assert.Contains(NotNotifiedBefore, row.FieldsText, StringComparison.Ordinal);
        Assert.Contains(await R12Rec.AuditSinceAsync(fx, w.Org, seq), r => r.StartsWith(WarningShown + "|", StringComparison.Ordinal));
    }

    [Fact] // SAF-37-AC4 control: Ana (authorized) applies after a before-phase notice: no warning
    public async Task SAF37_AC4_GivenAuthorizedAfterNotice_WhenApplying_ThenNoWarning()
    {
        var w = await WorldAsync(fx, "37ac4c");
        var wo = await PinnedOrderAsync(fx, w);
        Now = Mar8(7, 10);
        var rec = await OpenAsync(w.Ana.Client, wo);
        await R12Rec.CreatedAsync(await NoticeAsync(w.Ana.Client, rec, "before", [w.Ben.Id], ["Press operator on shift"], "in_person"), "Ana records the before notice");
        Now = Mar8(7, 12);
        var body = await R12Rec.CreatedAsync(await ApplyAsync(w.Ana.Client, rec, DeviceBody("L-118")), "Ana applies L-118");
        Assert.DoesNotContain(NotAuthorized, WarningsText(body), StringComparison.Ordinal);
        Assert.DoesNotContain(NotNotifiedBefore, WarningsText(body), StringComparison.Ordinal);
        var notice = Assert.Single(await RowsAsync(fx, w.Org, rec, "notification"));
        Assert.Equal(w.Ana.Id, notice.Actor);
        Assert.Contains(w.Ben.Id.ToString(), notice.FieldsText, StringComparison.Ordinal);
    }

    // ============================================================================ AC6

    [Fact] // SAF-37-AC6: apply with X-Client-Operation-Id 0192f0aa-3700-7000-8000-000000000001 twice: one entry, one records.packentry.added (device), the replay 200 with the same entry
    public async Task SAF37_AC6_GivenSameOperationId_WhenAppliedTwice_ThenOneEntry()
    {
        var w = await WorldAsync(fx, "37ac6");
        var wo = await PinnedOrderAsync(fx, w);
        Now = Mar8(7, 10);
        var rec = await OpenAsync(w.Ana.Client, wo);
        const string op = "0192f0aa-3700-7000-8000-000000000001";
        var first = await ApplyAsync(w.Ana.Client, rec, DeviceBody("L-118"), op);
        var again = await ApplyAsync(w.Ana.Client, rec, DeviceBody("L-118"), op);
        Assert.Equal(201, (int)first.StatusCode);
        Assert.Equal(200, (int)again.StatusCode);
        Assert.Equal(R9Calc.Id(await R9Calc.OkAsync(first, "first")), R9Calc.Id(await R9Calc.OkAsync(again, "replay")));
        Assert.Single(await DevicesAsync(fx, w.Org, rec));
        Assert.Equal(1L, await EntryAuditAsync(fx, w.Org, rec, EntryAdded, "device"));
    }

    [Fact] // SAF-37-AC6: with records.packentry.added refused the apply fails and no entry row exists (same transaction)
    public async Task SAF37_AC6_GivenAuditFails_WhenApplied_ThenNoEntry()
    {
        var w = await WorldAsync(fx, "37ac6f");
        var wo = await PinnedOrderAsync(fx, w);
        Now = Mar8(7, 10);
        var rec = await OpenAsync(w.Ana.Client, wo);
        var res = await R9Calc.WithAuditRefusedAsync(fx, w.Org, EntryAdded, () => ApplyAsync(w.Ana.Client, rec, DeviceBody("L-121")));
        Assert.False(res.IsSuccessStatusCode, "the apply fails with its audit row");
        Assert.Empty(await DevicesAsync(fx, w.Org, rec));
    }

    [Fact] // SAF-37 design: create is idempotent by operation id (one record, one records.packrecord.created, the replay 200 same id); a failing create audit leaves no record
    public async Task SAF37_GivenCreateReplayOrAuditFailure_WhenCreated_ThenOneRecordOrNone()
    {
        var w = await WorldAsync(fx, "37cr");
        var wo = await PinnedOrderAsync(fx, w);
        Now = Mar8(7, 10);
        var failed = await R9Calc.WithAuditRefusedAsync(fx, w.Org, PackCreated, () => CreateAsync(w.Ana.Client, CreateBody(wo)));
        Assert.False(failed.IsSuccessStatusCode, "the create fails with its audit row");
        Assert.Equal(0L, await RecordCountAsync(fx, w.Org));

        var op = Guid.NewGuid().ToString();
        var first = await CreateAsync(w.Ana.Client, CreateBody(wo), op);
        var again = await CreateAsync(w.Ana.Client, CreateBody(wo), op);
        Assert.Equal(201, (int)first.StatusCode);
        Assert.Equal(200, (int)again.StatusCode);
        var rec = R9Calc.Id(await R9Calc.OkAsync(first, "first"));
        Assert.Equal(rec, R9Calc.Id(await R9Calc.OkAsync(again, "replay")));
        Assert.Equal(1L, await RecordCountAsync(fx, w.Org));
        Assert.Equal(1L, await CreatedAuditAsync(fx, w.Org, rec));
    }

    // ============================================================================ AC7

    [Theory] // SAF-37-AC7: WO-0990 Closed (or Cancelled): 409 work_order_closed with the text; no row written
    [InlineData("closed")]
    [InlineData("cancelled")]
    public async Task SAF37_AC7_GivenClosedOrder_WhenCreated_Then409NoRow(string status)
    {
        var w = await WorldAsync(fx, "37ac7" + status[..2]);
        var wo = await OrderAsync(fx, w, w.Press5, "WO-0990 belt change");
        if (status == "closed") await ClosedBySqlAsync(fx, wo);
        else await CancelledBySqlAsync(fx, wo);
        Now = Mar8(7, 10);
        var seq = await R12Rec.SeqAsync(fx, w.Org);
        await R9Calc.RefusedAsync(await CreateAsync(w.Ana.Client, CreateBody(wo, w.Rev)), 409, WoClosed, status == "closed" ? WoClosedText : null, $"a {status} order");
        Assert.Equal(0L, await RecordCountAsync(fx, w.Org));
        Assert.DoesNotContain(await R12Rec.AuditSinceAsync(fx, w.Org, seq), r => r.StartsWith(PackCreated + "|", StringComparison.Ordinal));
    }

    // ============================================================================ person-only (S27, F502)

    [Theory] // S27 / F502: an AI, rule, service account, system job, import or sync actor opening a lockout record or applying a device is refused 403 regulated_action_person_only with exactly one records.regulatedaction.refused row; nothing written
    [MemberData(nameof(NonPersons))]
    public async Task S27_GivenNonPerson_WhenOpeningOrApplying_ThenPersonOnly(ActorKind kind, string source, string dbKind)
    {
        var w = await WorldAsync(fx, "37np" + dbKind[..2] + source[..2]);
        var wo = await PinnedOrderAsync(fx, w);
        Now = Mar8(7, 10);
        var rec = await OpenAsync(w.Ana.Client, wo);
        var actor = kind == ActorKind.User ? w.Ana.Id : Guid.CreateVersion7();

        var seq = await R12Rec.SeqAsync(fx, w.Org);
        var create = await R12Rec.InvokeAsync(w.Org, kind, actor, source, "LockoutRecordService", "CreateAsync",
            new { workOrderId = wo, procedureRevisionId = w.Rev, groupMode = false, workDescription = "Replace platen seal" });
        Assert.True(R12Rec.IsPersonOnly(create), $"{source} opens a lockout record: {R12Rec.Show(create)}");
        await R12Rec.OneRefusalAsync(fx, w.Org, seq, dbKind, source + " opens a lockout record");
        Assert.Equal(1L, await RecordCountAsync(fx, w.Org));

        seq = await R12Rec.SeqAsync(fx, w.Org);
        var apply = await R12Rec.InvokeAsync(w.Org, kind, actor, source, "LockoutRecordService", "ApplyDeviceAsync",
            new { deviceId = "L-130", deviceKind = "lock", pointLabel = "Main disconnect", energyType = "electrical" }, [rec]);
        Assert.True(R12Rec.IsPersonOnly(apply), $"{source} applies a device: {R12Rec.Show(apply)}");
        await R12Rec.OneRefusalAsync(fx, w.Org, seq, dbKind, source + " applies a device");
        Assert.Empty(await DevicesAsync(fx, w.Org, rec));
    }

    public static TheoryData<ActorKind, string, string> NonPersons()
    {
        var d = new TheoryData<ActorKind, string, string>();
        foreach (var (k, s, db) in R12Rec.NonPersons()) d.Add(k, s, db);
        return d;
    }
}
