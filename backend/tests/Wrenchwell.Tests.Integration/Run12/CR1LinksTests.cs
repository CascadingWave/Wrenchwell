using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Packs.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run12.R12Rec;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 Gate 4 self-close review round 1 (QA31, red first; head 280d968f): code_review_r1_280d968f.json findings 1 and 4 under the Developer
/// dispositions CR1-1 and CR1-4 (dev_status.md; F1056 extended). Each finding re-read on disk at the head before its test was written:
/// CR1-1 PackRecordLinksEntries.cs:201-204 (TargetAllowedAsync, kind inspection: an app.inspection_record target leaves site null, so the final
/// "site is not { } s" lets it through); CR1-4 PackRecordLinksEntries.cs:139 (EnsureLinkableAsync returns for a post_lock_link_kinds kind before
/// the locked AND the closed/sealed tests). QA contract (each lives here once; the Developer honours it or raises it):
/// L1a. (red, CR1-1) Wren (pack_records.view/create/edit and work_orders.view at Plant 1 only) links a Plant 1 claim to an app.inspection_record
///      of a Main Plant work order: the answer equals the random-id answer (404, same body), nothing stored, no records.packlink.added.
/// L1b. (guard, sibling) the same with an inspection record of a Plant 1 work order: 201 (the site is derived from the record's work order).
/// L1c. (guard, cross-org) Bravo's inspection record id answers exactly like a random id (404, same body), nothing stored.
/// L1 note. "No derivable site -> refused": app.inspection_record.work_order_id is NOT NULL (M037) and a work order always has a site, so an
///      inspection record without a derivable site cannot be made through any route or set-up; not constructible, no test (recorded).
/// Run 12 Gate 4 (withdrawn by Developer ruling F1098): L4a and L4b below are withdrawn (methods deleted); kept here as the record of the contract.
/// L4a. (red, CR1-4) A fixture layout marking work_order in post_lock_link_kinds; a claim closed by a status move (closing, NOT locked): a
///      work_order link is 409 record_sealed with exactly one records.regulatedaction.refused row naming it; nothing stored.
/// L4b. (red, CR1-4 sibling: end) ending an open work_order link of that closed (unlocked) claim is 409 record_sealed with one refusal row; the
///      link stays open.
/// L4c. (guard, sibling) on a LOCKED claim (both slots signed) the post_lock kind work_order is still linked (201): the lock exemption of
///      post_lock_link_kinds is kept (F1056); a kind not in the list stays 409 record_locked.
/// L4d. (guard, cross-org) Bravo's administrator linking to the closed claim gets the unknown-id 404 body; nothing stored, no Alpha audit row.
/// Assumption A1 (QA): the disposition "early return only for the lock check" means the closed/sealed refusal applies to a record closed
///      WITHOUT the lock; a locked record is closed too (F501 sets closed_at), and L4c pins that its post_lock kinds keep working.
/// Conflict noted (not changed): the review text says entries refuse a closed parent for post_lock kinds; on disk EnsureParentOpen
///      (PackRecordLinksEntries.cs:377-384) returns early for a post_lock entry kind on a closed parent too - links and entries will differ after
///      CR1-4; QA does not pin entries here.
/// Synthetic data only; fixture record_ext.pack.json (R12Rec E1) at the fixed 2027-03 dates on R9Clk.
/// </summary>
public sealed class CR1LinksTests(TestDatabase fx)
{
    private Task<long> LinksOfAsync(Guid org, Guid record) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.pack_record_link WHERE pack_record_id = @r", ("r", record));

    private Task<long> OpenLinkAsync(Guid org, Guid link) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.pack_record_link WHERE id = @l AND ended_at IS NULL", ("l", link));

    // ================================================================================= CR1-1 (inspection record targets)

    /// <summary>
    /// An app.inspection_record of a fresh work order on <paramref name="asset"/>: a checklist template (inspection, produces a record) and its
    /// version 1, then the record (set-up SQL as ww_app, committed; synthetic).
    /// </summary>
    private async Task<Guid> InspectionRecordAsync(R9Calc.Ctx x, Guid asset, string what)
    {
        var order = await R12Proc.OrderOnAsync(fx, x, asset, $"Inspection order for {what} (QA31)");
        Guid t = Guid.CreateVersion7(), v = Guid.CreateVersion7(), id = Guid.CreateVersion7();
        await fx.AsAppAsync(x.Org, async c =>
        {
            (string, object?) o = ("o", x.Org), a = ("a", x.AdminAId);
            await Sql.ExecAsync(c, """
                INSERT INTO app.checklist_template (org_id, id, name, kind, produces_inspection_record, created_by, updated_by)
                VALUES (@o, @t, 'QA31 inspection ' || substr(md5(random()::text), 1, 12), 'inspection', true, @a, @a)
                """, o, ("t", t), a);
            await Sql.ExecAsync(c, "INSERT INTO app.checklist_template_version (org_id, id, template_id, version_no, created_by, updated_by) VALUES (@o, @v, @t, 1, @a, @a)",
                o, ("v", v), ("t", t), a);
            await Sql.ExecAsync(c, """
                INSERT INTO app.inspection_record (org_id, id, work_order_id, checklist_template_id, checklist_version_id, occurred_at, inspector_user_id, inspector_name,
                                                   description, result, created_by, updated_by)
                VALUES (@o, @id, @w, @t, @v, now(), @a, 'Ivy Inspector', 'QA31 synthetic inspection', 'pass', @a, @a)
                """, o, ("id", id), ("w", order), ("t", t), ("v", v), a);
            return 0;
        }, commit: true);
        return id;
    }

    private async Task<(Ext E, R2Pack.Person Wren, Guid Rec)> WrenAsync(string key)
    {
        var e = await FixtureOrgAsync(fx, key);
        var wren = await R4P.PersonAsync(fx, e.X, "Wren", [e.X.South], "pack_records.view", "pack_records.create", "pack_records.edit", "work_orders.view");
        var rec = await ClaimAsync(e.Marcus.Client, e);
        return (e, wren, rec);
    }

    [Fact] // L1a (red, CR1-1): Wren (Plant 1 only) linking an inspection record of a Main Plant work order answers like a random id (404, same body), nothing stored - today 201
    public async Task CR1_1_GivenInspectionRecordAtSiteCallerCannotView_WhenLinked_ThenSameAsUnknownTarget()
    {
        var (e, wren, rec) = await WrenAsync("cr11a");
        var mainAsset = await R2Pack.AssetAsync(fx, e.X, e.X.Main, "Main Plant hoist 4", "MH");
        var mainInspection = await InspectionRecordAsync(e.X, mainAsset, "Main Plant hoist 4");
        var random = await NotFoundAsync(await LinkAsync(wren.Client, rec, "inspection", Guid.CreateVersion7()), "a random inspection id");
        var seq = await SeqAsync(fx, e.X.Org);
        var res = await LinkAsync(wren.Client, rec, "inspection", mainInspection);
        Assert.True(res.StatusCode == HttpStatusCode.NotFound,
            $"L1a: an inspection record at a site Wren cannot view is refused like an unknown one: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
        Assert.Equal(random, await NotFoundAsync(res, "the Main Plant inspection record"));
        Assert.Equal(0L, await LinksOfAsync(e.X.Org, rec));
        Assert.DoesNotContain(await AuditSinceAsync(fx, e.X.Org, seq), r => r.StartsWith(LinkAdded + "|", StringComparison.Ordinal));
    }

    [Fact] // L1b (guard, sibling): an inspection record of a Plant 1 work order is linked (201)
    public async Task CR1_1_Sibling_GivenInspectionRecordAtOwnSite_WhenLinked_Then201()
    {
        var (e, wren, rec) = await WrenAsync("cr11b");
        var inspection = await InspectionRecordAsync(e.X, e.Asset, "Hand grinder 12");
        await CreatedAsync(await LinkAsync(wren.Client, rec, "inspection", inspection), "L1b: a Plant 1 inspection record");
        Assert.Equal(1L, await LinksOfAsync(e.X.Org, rec));
    }

    [Fact] // L1c (guard, cross-org): Bravo's inspection record id answers like a random id (404, same body), nothing stored
    public async Task CR1_1_CrossOrg_GivenBravoInspectionRecord_WhenLinked_ThenSameAsUnknownTarget()
    {
        var b = await R12Pack.OrgAsync(fx, "rc-cr11x-b", Mar1);
        var bravoAsset = await R2Pack.AssetAsync(fx, b, b.South, "Bravo hoist", "BH");
        var bravoInspection = await InspectionRecordAsync(b, bravoAsset, "Bravo hoist");
        var (e, wren, rec) = await WrenAsync("cr11x");
        Assert.Equal(await NotFoundAsync(await LinkAsync(wren.Client, rec, "inspection", Guid.CreateVersion7()), "a random inspection id"),
            await NotFoundAsync(await LinkAsync(wren.Client, rec, "inspection", bravoInspection), "Bravo's inspection record id"));
        Assert.Equal(0L, await LinksOfAsync(e.X.Org, rec));
    }

    // ================================================================================= CR1-4 (post_lock link kinds on a closed, unlocked record)

    private const string PostLockKind = "work_order";

    /// <summary>The R12Rec E1 organization with the fixture's claim layout marking <see cref="PostLockKind"/> in post_lock_link_kinds.</summary>
    private async Task<Ext> PostLockOrgAsync(string key)
    {
        var x = await R12Pack.OrgAsync(fx, "rc-" + key, Mar1);
        var pack = R12Pack.NewCode();
        var o = await R12Pack.LoadAsync(Fixture, pack, change: text =>
        {
            var root = (JsonNode.Parse(text) as JsonObject)!;
            var layout = root["content"]!["record_layouts"]!.AsArray().OfType<JsonObject>().Single(l => (string?)l["record_type_code"] == R12Pack.Rt(pack));
            layout["post_lock_link_kinds"] = new JsonArray(PostLockKind);
            return root.ToJsonString();
        });
        Assert.True(o.Outcome == PackFileOutcome.Loaded, $"set-up: the fixture with post_lock_link_kinds loads: {R12Pack.Show(o)}");
        var packId = await R12Pack.PackIdAsync(fx, pack);
        await R9Calc.OkAsync(await R12Pack.SwitchAsync(x.AdminA, packId, "on", null, "QA31 post-lock link kinds programme starts"), "fixture pack on (organization)");
        var marcus = await R3Sig.SignerAsync(fx, x, "Marcus");
        var dana = await R3Sig.SignerAsync(fx, x, "Dana");
        var luis = await R3Sig.SignerAsync(fx, x, "Luis");
        var asset = await R2Pack.AssetAsync(fx, x, x.South, "Hand grinder 12", "HG");
        return new Ext(x, pack, packId, marcus, dana, luis, asset);
    }

    /// <summary>A claim with an open work_order link, then closed by a status move (closing, not locked).</summary>
    private async Task<(Ext E, Guid Rec, Guid Link, Guid Order2)> ClosedUnlockedAsync(string key)
    {
        var e = await PostLockOrgAsync(key);
        var rec = await ClaimAsync(e.Marcus.Client, e);
        var order1 = await R12Proc.OrderOnAsync(fx, e.X, e.Asset, "Replace the grinder guard (QA31)");
        var order2 = await R12Proc.OrderOnAsync(fx, e.X, e.Asset, "Replace the grinder cord (QA31)");
        var link = R9Calc.Id(await CreatedAsync(await LinkAsync(e.Marcus.Client, rec, PostLockKind, order1), "link order 1 while open"));
        await R9Calc.OkAsync(await R2Pack.StatusAsync(e.Marcus.Client, rec, "closed", "Claim no longer needed"), "close without signing");
        var row = await LockRowAsync(fx, e.X.Org, rec);
        Assert.True(row.Closed && row.LockedAt is null, $"set-up premise: closed and not locked: {row}");
        return (e, rec, link, order2);
    }

    // Run 12 Gate 4 (withdrawn by Developer ruling F1098): L4a (a post_lock kind link added to a closed, unlocked record -> 409 record_sealed)
    // and L4b (ending one -> 409 record_sealed) and their helpers OneSealedRefusalAsync / SealedAsync are deleted. CR1-4 was ruled not a defect:
    // entries already allow post_lock kinds on a closed parent by design (EnsureParentOpen; F910, addenda after close), and post_lock link kinds
    // on a closed record stay allowed for consistency. The L4c and L4d guards are kept.

    [Fact] // L4c (guard, sibling): on a locked claim the post_lock kind is still linked (201); a kind not in the list stays 409 record_locked
    public async Task CR1_4_Sibling_GivenLockedRecord_WhenPostLockKindLinked_ThenAllowedOtherKindLocked()
    {
        var e = await PostLockOrgAsync("cr14c");
        var rec = await ClaimAsync(e.Marcus.Client, e);
        var other = await ClaimAsync(e.Marcus.Client, e, "EXC-0002");
        var order = await R12Proc.OrderOnAsync(fx, e.X, e.Asset, "Corrective order after certification (QA31)");
        Now = Mar2;
        await SignBothAsync(fx, e, rec);
        Assert.NotNull((await LockRowAsync(fx, e.X.Org, rec)).LockedAt); // set-up premise
        await CreatedAsync(await LinkAsync(e.Marcus.Client, rec, PostLockKind, order), "L4c: the post_lock kind on the locked claim");
        var res = await LinkAsync(e.Marcus.Client, rec, "pack_record", other);
        var body = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.Conflict && body.Contains($"\"{RecordLocked}\"", StringComparison.Ordinal),
            $"L4c: a kind not in post_lock_link_kinds stays 409 {RecordLocked}: {(int)res.StatusCode} {body}");
        Assert.Equal(1L, await LinksOfAsync(e.X.Org, rec));
    }

    [Fact] // L4d (guard, cross-org): Bravo's administrator linking to Alpha's closed claim gets the unknown-id 404 body; nothing stored, no Alpha audit row
    public async Task CR1_4_CrossOrg_GivenBravo_WhenLinksAlphaClosedRecord_Then404NoChange()
    {
        var b = await R12Pack.OrgAsync(fx, "rc-cr14x-b", Mar1);
        var bravoAsset = await R2Pack.AssetAsync(fx, b, b.South, "Bravo press", "BP");
        var bravoOrder = await R12Proc.OrderOnAsync(fx, b, bravoAsset, "Bravo press service (QA31)");
        var (e, rec, link, _) = await ClosedUnlockedAsync("cr14x");
        var seq = await SeqAsync(fx, e.X.Org);
        var unknown = await NotFoundAsync(await LinkAsync(b.AdminA, Guid.CreateVersion7(), PostLockKind, bravoOrder), "link on a random record id");
        Assert.Equal(unknown, await NotFoundAsync(await LinkAsync(b.AdminA, rec, PostLockKind, bravoOrder), "Bravo links Alpha's closed claim"));
        await NotFoundAsync(await EndLinkAsync(b.AdminA, rec, link, "Ended from another organization"), "Bravo ends Alpha's link");
        Assert.Equal(1L, await LinksOfAsync(e.X.Org, rec));
        Assert.Equal(1L, await OpenLinkAsync(e.X.Org, link));
        Assert.Empty(await AuditSinceAsync(fx, e.X.Org, seq));
    }
}
