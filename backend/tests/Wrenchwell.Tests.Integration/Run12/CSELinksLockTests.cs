using System.Net;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run12.R12Rec;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 Gate 4 security fix loop, area links and lock (QA30 writer A, red first; head 3b26a0b9): CSE report gate4\cse_report.md CSE-1 (High),
/// CSE-23 (Low) under Developer ruling F1056 (RS regulated record; supersedes the F990 Tier 2 note), and the CSE-33 sub-item "non-person refusal
/// before visibility" under F1064 (load under visibility first, then the guard - the F880 order). QA contract (each lives here once; the
/// Developer honours it or raises it):
/// K1a. (red, the report's scenario 1) Ines signs and so closes and locks a permit_program_review at Plant 1; she then links a further permit P to
///      it (POST /pack-records/{review}/links {permit}): 409 with the code record_locked or record_sealed, no link row, no records.packlink.added,
///      and exactly ONE audit row for the attempt - records.regulatedaction.refused naming the code (the F980 SealedRefusalAsync precedent).
/// K1b. (red, scenario 2) Ending an open link of a locked record (the fixture claim locked by its final slot): 409 record_locked, the link stays
///      open (ended_at null), exactly one refusal row, no records.packlink.ended.
/// K1c. (red, scenario 3, F990 widened) A closed (not signed) record: add and end are 409 record_sealed with one refusal row each; nothing stored.
/// K1d. (guard, sibling) On an open record add and end still answer 201 / 200 (the allowed path is untouched).
/// K1e. (guard, cross-org) Bravo's administrator adding to or ending a link of Alpha's locked record gets the unknown-id 404 body; no row change
///      and no audit row in Alpha.
/// K2a. (red, CSE-23 site) Wren (pack_records.edit and work_orders.view at Plant 1 only) links a work order of Main Plant to a Plant 1 record:
///      the answer equals the random-id answer (404, same body; the asset branch's rule extended to every kind), nothing stored.
/// K2b. (red, CSE-23 type) A link of kind incident whose target is a pack record of another (non-incident) type is refused (404 like an unknown
///      target, or 422 - QA does not pin which), nothing stored.
/// K2c. (guard, sibling) Wren links a work order of Plant 1 (201).
/// K2d. (guard, cross-org) Bravo's work order id answers like a random id (404, same body), nothing stored.
/// K3a. (red, F1064 order) A non-person (a person's id under source import_batch, F522) changing the status of an existing Plant 1 record that
///      it cannot see (its person holds pack_records at Main Plant only) gets exactly the answer of an unknown id (NotFoundException, same
///      message) and NO refusal row - today 403 regulated_action_person_only first (an existence oracle for non-person callers).
/// K3b. (guard, sibling) The same non-person on a record its person CAN see is still refused 403 regulated_action_person_only with exactly one
///      records.regulatedaction.refused row (S27 kept).
/// K3c. (guard, cross-org) A Bravo non-person on Alpha's record id gets the unknown-id answer and no row in either organization.
/// Synthetic data only; fixture record_ext.pack.json (R12Rec E1, Plant 1 = x.South, America/Chicago) at the fixed 2027-03 dates on R9Clk; the
/// program review world (R12Prc.ReviewWorldAsync) runs on the database clock (N1).
/// </summary>
public sealed class CSELinksLockTests(TestDatabase fx)
{
    private const string LockedOrSealed = "record_locked|record_sealed";

    /// <summary>The attempt wrote exactly one audit row: records.regulatedaction.refused naming <paramref name="codes"/> (one of, '|'-separated).</summary>
    private async Task OneLockRefusalAsync(Guid org, long seq, string codes, string what)
    {
        var rows = await AuditSinceAsync(fx, org, seq);
        Assert.True(rows.Count == 1, $"{what}: exactly one audit row for the refused attempt, got {rows.Count}: {string.Join(" || ", rows)}");
        Assert.True(rows[0].StartsWith(RegulatedRefused + "|", StringComparison.Ordinal), $"{what}: the row is {RegulatedRefused}: {rows[0]}");
        Assert.True(codes.Split('|').Any(c => rows[0].Contains(c, StringComparison.Ordinal)), $"{what}: the refusal names {codes}: {rows[0]}");
    }

    private static async Task<string> LockedRefusedAsync(HttpResponseMessage res, string codes, string what)
    {
        var body = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.Conflict && codes.Split('|').Any(c => body.Contains($"\"{c}\"", StringComparison.Ordinal)),
            $"{what}: expected 409 {codes}, got {(int)res.StatusCode}: {body}");
        return body;
    }

    private Task<long> LinksOfAsync(Guid org, Guid record) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.pack_record_link WHERE pack_record_id = @r", ("r", record));

    private Task<long> OpenLinkAsync(Guid org, Guid link) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.pack_record_link WHERE id = @l AND ended_at IS NULL", ("l", link));

    /// <summary>A claim with a link to its asset made while open, then locked by both slots (Now = Mar2).</summary>
    private async Task<(Ext E, Guid Rec, Guid Link)> LockedClaimAsync(string key)
    {
        var e = await FixtureOrgAsync(fx, key);
        var rec = await ClaimAsync(e.Marcus.Client, e);
        var link = R9Calc.Id(await CreatedAsync(await LinkAsync(e.Marcus.Client, rec, "asset", e.Asset, role: "covered"), "link the asset while open"));
        Now = Mar2;
        await SignBothAsync(fx, e, rec);
        Assert.Equal("locked", (await LockRowAsync(fx, e.X.Org, rec)).Status); // set-up premise
        return (e, rec, link);
    }

    // ================================================================================= CSE-1 / F1056

    [Fact] // K1a (red, CSE-1 scenario 1): a permit linked to a signed (closed, locked) program review is 409 record_locked/record_sealed, no link, one refusal row - today 201 and the review counts P as reviewed
    public async Task CSE1_GivenSignedProgramReview_WhenPermitLinkedAfter_Then409NoLinkOneRefusal()
    {
        var r = await R12Prc.ReviewWorldAsync(fx, "cse1a");
        var p21 = await R12Prc.CancelledAsync(fx, r, "P-0021", null);
        var p22 = await R12Prc.CancelledAsync(fx, r, "P-0022", null);
        var rec = await R12Prc.ReviewAsync(fx, r, "PR-2027-31");
        await CreatedAsync(await R12Prc.LinkPermitAsync(r.Ines.Client, rec, p21), "link P-0021 before signing");
        await R9Calc.OkAsync(await R12Prc.SignReviewAsync(fx, r.Ines, rec), "Ines signs the review");
        Assert.NotNull((await LockRowAsync(fx, r.X.Org, rec)).LockedAt); // set-up premise

        var seq = await SeqAsync(fx, r.X.Org);
        await LockedRefusedAsync(await R12Prc.LinkPermitAsync(r.Ines.Client, rec, p22), LockedOrSealed, "K1a: link P-0022 to the signed review");
        Assert.Equal(1L, await LinksOfAsync(r.X.Org, rec));
        Assert.DoesNotContain(await R12Prc.ReviewLinksAsync(fx, r.X.Org, p22), l => l.StartsWith(rec.ToString(), StringComparison.Ordinal));
        await OneLockRefusalAsync(r.X.Org, seq, LockedOrSealed, "K1a");
    }

    [Fact] // K1b (red, CSE-1 scenario 2): ending an open link of a locked record is 409 record_locked; the link stays open; one refusal row - today 200 ended
    public async Task CSE1_GivenLockedRecord_WhenLinkEnded_Then409LinkStaysOpenOneRefusal()
    {
        var (e, rec, link) = await LockedClaimAsync("cse1b");
        var seq = await SeqAsync(fx, e.X.Org);
        await LockedRefusedAsync(await EndLinkAsync(e.Marcus.Client, rec, link, "Ended after certification (QA)"), RecordLocked, "K1b: end a link of the locked claim");
        Assert.Equal(1L, await OpenLinkAsync(e.X.Org, link));
        await OneLockRefusalAsync(e.X.Org, seq, RecordLocked, "K1b");
    }

    [Fact] // K1b (red, CSE-1 on the claim): a new link on a locked record is 409 record_locked, nothing stored, one refusal row - today 201
    public async Task CSE1_GivenLockedRecord_WhenLinkAdded_Then409NothingStoredOneRefusal()
    {
        var (e, rec, _) = await LockedClaimAsync("cse1c");
        var other = await ClaimAsync(e.Marcus.Client, e, "EXC-0002");
        var seq = await SeqAsync(fx, e.X.Org);
        await LockedRefusedAsync(await LinkAsync(e.Marcus.Client, rec, "pack_record", other), RecordLocked, "K1b: link added to the locked claim");
        Assert.Equal(1L, await LinksOfAsync(e.X.Org, rec));
        await OneLockRefusalAsync(e.X.Org, seq, RecordLocked, "K1b add");
    }

    [Fact] // K1c (red, CSE-1 scenario 3 / F990 widened): a closed (not signed) record takes no link add or end: 409 record_sealed with one refusal row each; nothing stored - today 201 / 200
    public async Task CSE1_GivenClosedRecord_WhenLinkAddedOrEnded_Then409SealedOneRefusalEach()
    {
        var e = await FixtureOrgAsync(fx, "cse1d");
        var rec = await ClaimAsync(e.Marcus.Client, e);
        var link = R9Calc.Id(await CreatedAsync(await LinkAsync(e.Marcus.Client, rec, "asset", e.Asset), "link while open"));
        await R9Calc.OkAsync(await R2Pack.StatusAsync(e.Marcus.Client, rec, "closed", "Claim no longer needed"), "close without signing");
        var other = await ClaimAsync(e.Marcus.Client, e, "EXC-0003");

        var seq = await SeqAsync(fx, e.X.Org);
        await LockedRefusedAsync(await LinkAsync(e.Marcus.Client, rec, "pack_record", other), "record_sealed", "K1c: link added to a closed record");
        await OneLockRefusalAsync(e.X.Org, seq, "record_sealed", "K1c add");
        seq = await SeqAsync(fx, e.X.Org);
        await LockedRefusedAsync(await EndLinkAsync(e.Marcus.Client, rec, link, "Ended after closing (QA)"), "record_sealed", "K1c: link ended on a closed record");
        await OneLockRefusalAsync(e.X.Org, seq, "record_sealed", "K1c end");
        Assert.Equal(1L, await LinksOfAsync(e.X.Org, rec));
        Assert.Equal(1L, await OpenLinkAsync(e.X.Org, link));
    }

    [Fact] // K1d (guard, sibling): on an open record a link is added (201) and ended (200) with records.packlink.added / ended
    public async Task CSE1_Sibling_GivenOpenRecord_WhenLinkAddedAndEnded_ThenAllowed()
    {
        var e = await FixtureOrgAsync(fx, "cse1e");
        var rec = await ClaimAsync(e.Marcus.Client, e);
        var other = await ClaimAsync(e.Marcus.Client, e, "EXC-0004");
        var link = R9Calc.Id(await CreatedAsync(await LinkAsync(e.Marcus.Client, rec, "pack_record", other), "link on an open claim"));
        await R9Calc.OkAsync(await EndLinkAsync(e.Marcus.Client, rec, link, "Linked the wrong claim (QA)"), "end on an open claim");
        Assert.Equal(1L, await R9Calc.AuditAsync(fx, e.X.Org, LinkAdded, link));
        Assert.Equal(1L, await R9Calc.AuditAsync(fx, e.X.Org, LinkEnded, link));
    }

    [Fact] // K1e (guard, cross-org): Bravo adding to or ending a link of Alpha's locked record gets the unknown-id 404 body; no row change and no audit row in Alpha
    public async Task CSE1_CrossOrg_GivenBravo_WhenLinksOfAlphaLockedRecord_Then404NoChange()
    {
        var b = await R12Pack.OrgAsync(fx, "rc-cse1x-b", Mar1);
        var bravoAsset = await R2Pack.AssetAsync(fx, b, b.South, "Bravo press", "BP");
        var (e, rec, link) = await LockedClaimAsync("cse1x");
        var seq = await SeqAsync(fx, e.X.Org);
        var unknown = await NotFoundAsync(await LinkAsync(b.AdminA, Guid.CreateVersion7(), "asset", bravoAsset), "link on a random record id");
        Assert.Equal(unknown, await NotFoundAsync(await LinkAsync(b.AdminA, rec, "asset", bravoAsset), "Bravo links Alpha's locked record"));
        await NotFoundAsync(await EndLinkAsync(b.AdminA, rec, link, "Ended from another organization"), "Bravo ends Alpha's link");
        Assert.Equal(1L, await LinksOfAsync(e.X.Org, rec));
        Assert.Equal(1L, await OpenLinkAsync(e.X.Org, link));
        Assert.Empty(await AuditSinceAsync(fx, e.X.Org, seq));
    }

    // ================================================================================= CSE-23 / F1056 (targets by type and site)

    private async Task<(Ext E, R2Pack.Person Wren, Guid Rec)> WrenAsync(string key)
    {
        var e = await FixtureOrgAsync(fx, key);
        var wren = await R4P.PersonAsync(fx, e.X, "Wren", [e.X.South], "pack_records.view", "pack_records.create", "pack_records.edit", "work_orders.view");
        var rec = await ClaimAsync(e.Marcus.Client, e);
        return (e, wren, rec);
    }

    [Fact] // K2a (red, CSE-23 site): Wren (Plant 1 only) linking a Main Plant work order answers exactly like a random id (404, same body), nothing stored - today 201
    public async Task CSE23_GivenWorkOrderAtSiteCallerCannotView_WhenLinked_ThenSameAsUnknownTarget()
    {
        var (e, wren, rec) = await WrenAsync("cse23a");
        var mainAsset = await R2Pack.AssetAsync(fx, e.X, e.X.Main, "Main Plant compressor 2", "MC");
        var mainOrder = await R12Proc.OrderOnAsync(fx, e.X, mainAsset, "Service the Main Plant compressor (QA)");
        var random = await NotFoundAsync(await LinkAsync(wren.Client, rec, "work_order", Guid.CreateVersion7()), "a random work order id");
        var res = await LinkAsync(wren.Client, rec, "work_order", mainOrder);
        Assert.True(res.StatusCode == HttpStatusCode.NotFound, $"K2a: a Main Plant work order is refused like an unknown one: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
        Assert.Equal(random, await NotFoundAsync(res, "the Main Plant work order"));
        Assert.Equal(0L, await LinksOfAsync(e.X.Org, rec));
    }

    [Fact] // K2b (red, CSE-23 type): a link of kind incident to a pack record that is not an incident is refused (404 or 422), nothing stored - today 201
    public async Task CSE23_GivenIncidentKindToNonIncidentRecord_WhenLinked_ThenRefusedNothingStored()
    {
        var (e, wren, rec) = await WrenAsync("cse23b");
        var notIncident = await ClaimAsync(e.Marcus.Client, e, "EXC-0005");
        var res = await LinkAsync(wren.Client, rec, "incident", notIncident);
        Assert.True(res.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.UnprocessableEntity,
            $"K2b: an incident link to a claim (not an incident) is refused 404/422: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
        Assert.Equal(0L, await LinksOfAsync(e.X.Org, rec));
    }

    [Fact] // K2c (guard, sibling): Wren links a Plant 1 work order (201)
    public async Task CSE23_Sibling_GivenWorkOrderAtOwnSite_WhenLinked_Then201()
    {
        var (e, wren, rec) = await WrenAsync("cse23c");
        var order = await R12Proc.OrderOnAsync(fx, e.X, e.Asset, "Replace the grinder cord (QA)");
        await CreatedAsync(await LinkAsync(wren.Client, rec, "work_order", order), "K2c: a Plant 1 work order");
        Assert.Equal(1L, await LinksOfAsync(e.X.Org, rec));
    }

    [Fact] // K2d (guard, cross-org): Bravo's work order id answers like a random id (404, same body), nothing stored
    public async Task CSE23_CrossOrg_GivenBravoWorkOrder_WhenLinked_ThenSameAsUnknownTarget()
    {
        var b = await R12Pack.OrgAsync(fx, "rc-cse23x-b", Mar1);
        var bravoAsset = await R2Pack.AssetAsync(fx, b, b.South, "Bravo press", "BP");
        var bravoOrder = await R12Proc.OrderOnAsync(fx, b, bravoAsset, "Bravo press service (QA)");
        var (e, wren, rec) = await WrenAsync("cse23x");
        Assert.Equal(await NotFoundAsync(await LinkAsync(wren.Client, rec, "work_order", Guid.CreateVersion7()), "a random work order id"),
            await NotFoundAsync(await LinkAsync(wren.Client, rec, "work_order", bravoOrder), "Bravo's work order id"));
        Assert.Equal(0L, await LinksOfAsync(e.X.Org, rec));
    }

    // ================================================================================= CSE-33 refusal order / F1064 (visibility first, then the guard)

    private static readonly object CloseBody = new { toStatus = "closed", reason = "Closed by an import batch (QA)" };

    [Fact] // K3a (red, F1064): a non-person whose person cannot see the Plant 1 record gets the unknown-id answer and no refusal row - today 403 regulated_action_person_only (an existence oracle)
    public async Task CSE33_GivenNonPersonWithoutView_WhenStatusChanged_ThenSameAsUnknownIdNoRow()
    {
        var e = await FixtureOrgAsync(fx, "cse33a");
        var rec = await ClaimAsync(e.Marcus.Client, e);
        var nora = await R4P.PersonAsync(fx, e.X, "Nora", [e.X.Main], "pack_records.view", "pack_records.create", "pack_records.edit");
        var seq = await SeqAsync(fx, e.X.Org);
        var unknown = await InvokeAsync(e.X.Org, ActorKind.User, nora.Id, "import_batch", "PackRecordService", "ChangeStatusAsync", CloseBody, [Guid.CreateVersion7()]);
        var hidden = await InvokeAsync(e.X.Org, ActorKind.User, nora.Id, "import_batch", "PackRecordService", "ChangeStatusAsync", CloseBody, [rec]);
        Assert.True(unknown is NotFoundException, $"set-up premise: an unknown id is NotFound: {Show(unknown)}");
        Assert.True(hidden is NotFoundException && Show(hidden) == Show(unknown),
            $"K3a: the record Nora cannot see answers like an unknown id (visibility first, F1064): {Show(hidden)} vs {Show(unknown)}");
        Assert.DoesNotContain(await AuditSinceAsync(fx, e.X.Org, seq), r => r.StartsWith(RegulatedRefused, StringComparison.Ordinal));
        Assert.Equal("open", (await LockRowAsync(fx, e.X.Org, rec)).Status);
    }

    [Fact] // K3b (guard, sibling): the same non-person on a record its person can see is 403 regulated_action_person_only with exactly one refusal row
    public async Task CSE33_Sibling_GivenNonPersonWithView_WhenStatusChanged_Then403PersonOnlyOneRow()
    {
        var e = await FixtureOrgAsync(fx, "cse33b");
        var rec = await ClaimAsync(e.Marcus.Client, e);
        var seq = await SeqAsync(fx, e.X.Org);
        var ex = await InvokeAsync(e.X.Org, ActorKind.User, e.Marcus.Id, "import_batch", "PackRecordService", "ChangeStatusAsync", CloseBody, [rec]);
        Assert.True(IsPersonOnly(ex), $"K3b: 403 {PersonOnly}: {Show(ex)}");
        await OneRefusalAsync(fx, e.X.Org, seq, "user", "K3b", "import_batch");
        Assert.Equal("open", (await LockRowAsync(fx, e.X.Org, rec)).Status);
    }

    [Fact] // K3c (guard, cross-org): a Bravo non-person on Alpha's record id gets the unknown-id answer; no row in either organization
    public async Task CSE33_CrossOrg_GivenBravoNonPerson_WhenAlphaRecordStatusChanged_ThenUnknownNoRow()
    {
        var b = await R12Pack.OrgAsync(fx, "rc-cse33x-b", Mar1);
        var e = await FixtureOrgAsync(fx, "cse33x");
        var rec = await ClaimAsync(e.Marcus.Client, e);
        var seqA = await SeqAsync(fx, e.X.Org);
        var seqB = await SeqAsync(fx, b.Org);
        var unknown = await InvokeAsync(b.Org, ActorKind.User, b.AdminAId, "import_batch", "PackRecordService", "ChangeStatusAsync", CloseBody, [Guid.CreateVersion7()]);
        var foreign = await InvokeAsync(b.Org, ActorKind.User, b.AdminAId, "import_batch", "PackRecordService", "ChangeStatusAsync", CloseBody, [rec]);
        Assert.True(foreign is NotFoundException && Show(foreign) == Show(unknown), $"K3c: Alpha's id answers like an unknown id: {Show(foreign)} vs {Show(unknown)}");
        Assert.Empty(await AuditSinceAsync(fx, e.X.Org, seqA));
        Assert.DoesNotContain(await AuditSinceAsync(fx, b.Org, seqB), r => r.StartsWith(RegulatedRefused, StringComparison.Ordinal));
        Assert.Equal("open", (await LockRowAsync(fx, e.X.Org, rec)).Status);
    }
}
