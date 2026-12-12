using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run12.R12Rec;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 R1c, pack record extensions (S5a to S5f; forks F500, F501, F503, F504; R1 spec sections 2.2, 2.4, 3.2, 3.3, 5; Developer addendum A1,
/// A2, A9, A10), red first: links (/pack-records/{id}/links), entries (/pack-records/{id}/entries, status), the four new field kinds checked
/// against the organization's records, required at certify, lock on signing at the final slot, the approve verb on a requires_verb status and
/// the template restriction. Each new write path: happy path, refusal (code and audit), cross-organization (the unknown-id 404 body), and a
/// concurrency or replay case. Contract: R12RecordSupport.cs E1 to E7. Fixed dates: 2027-03-01/02 Chicago on the mutable API clock; regulated
/// timestamps are the database clock.
/// </summary>
public sealed class R1PackRecordExtensionTests(TestDatabase fx)
{
    // ================================================================================================ links (S5b, F500)

    [Fact] // S5b / F500: Marcus links the claim to its asset (201, role covered); the list shows it; records.packlink.added; ending it with a reason keeps the row (ended_at) and writes records.packlink.ended; a second end is 409; the same target can be linked again once ended
    public async Task S5b_GivenClaim_WhenLinkAddedListedAndEnded_ThenRowsAndAudit()
    {
        var e = await FixtureOrgAsync(fx, "lnk-ok");
        var rec = await ClaimAsync(e.Marcus.Client, e);
        var link = await CreatedAsync(await LinkAsync(e.Marcus.Client, rec, "asset", e.Asset, role: "covered"), "link the asset");
        var linkId = R9Calc.Id(link);
        Assert.Equal(("asset", e.Asset.ToString(), "covered"), (R9Calc.S(link, "linkKind"), R9Calc.S(link, "targetId"), R9Calc.S(link, "role")));
        var listed = await LinksAsync(e.Marcus.Client, rec);
        Assert.Single(listed, l => R9Calc.Id(l) == linkId && l["endedAt"] is null);
        Assert.Equal(1L, await R9Calc.AuditAsync(fx, e.X.Org, LinkAdded, linkId));

        var ended = await R9Calc.OkAsync(await EndLinkAsync(e.Marcus.Client, rec, linkId, "Asset retired from Plant 1"), "end the link");
        Assert.NotNull(ended["endedAt"]);
        Assert.Contains("Asset retired from Plant 1", await R2Pack.AuditTextAsync(fx, e.X.Org, LinkEnded, linkId), StringComparison.Ordinal);
        Assert.Equal(1L, await fx.CountAsync(e.X.Org, "SELECT count(*) FROM app.pack_record_link WHERE id = @l AND ended_at IS NOT NULL", ("l", linkId)));
        var again = await EndLinkAsync(e.Marcus.Client, rec, linkId, "Ended twice by mistake");
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal(1L, await R9Calc.AuditAsync(fx, e.X.Org, LinkEnded, linkId));
        await CreatedAsync(await LinkAsync(e.Marcus.Client, rec, "asset", e.Asset, role: "covered"), "the same target again once the first link ended");
        Assert.Equal(1L, await fx.CountAsync(e.X.Org, "SELECT count(*) FROM app.pack_record_link WHERE pack_record_id = @r AND ended_at IS NULL", ("r", rec)));
    }

    [Fact] // S5b / A1: the same open link twice is 409 link_exists (one row, one added event); two people adding it at the same moment: exactly one 201, the other 409 link_exists
    public async Task S5b_GivenOpenLink_WhenAddedAgainOrConcurrently_Then409LinkExistsAndOneRow()
    {
        var e = await FixtureOrgAsync(fx, "lnk-dup");
        var rec = await ClaimAsync(e.Marcus.Client, e);
        await CreatedAsync(await LinkAsync(e.Marcus.Client, rec, "asset", e.Asset), "first link");
        await R9Calc.RefusedAsync(await LinkAsync(e.Marcus.Client, rec, "asset", e.Asset), 409, LinkExists, null, "the same link again");
        Assert.Equal(1L, await fx.CountAsync(e.X.Org, "SELECT count(*) FROM app.pack_record_link WHERE pack_record_id = @r", ("r", rec)));

        var rec2 = await ClaimAsync(e.Marcus.Client, e, "EXC-0002");
        var both = await Task.WhenAll(LinkAsync(e.Marcus.Client, rec2, "asset", e.Asset), LinkAsync(e.Dana.Client, rec2, "asset", e.Asset));
        Assert.Equal(1, both.Count(r => r.StatusCode == HttpStatusCode.Created || r.StatusCode == HttpStatusCode.OK));
        await R9Calc.RefusedAsync(both.Single(r => !r.IsSuccessStatusCode), 409, LinkExists, null, "the concurrent loser");
        Assert.Equal(1L, await fx.CountAsync(e.X.Org, "SELECT count(*) FROM app.pack_record_link WHERE pack_record_id = @r", ("r", rec2)));
        Assert.Equal(1L, await fx.CountAsync(e.X.Org, "SELECT count(*) FROM audit.audit_event WHERE action = @a AND new_value::text LIKE '%' || @r || '%'", ("a", LinkAdded), ("r", rec2.ToString())));
    }

    [Fact] // S5b (the service checks the target): another organization's asset id answers exactly like a random id (404, same body; no oracle); bad kind, missing target and a short or blank end reason are 422; nothing stored
    public async Task S5b_GivenForeignOrUnknownTargetOrBadInput_WhenLinked_ThenSameAnswerAndNothingStored()
    {
        var b = await R12Pack.OrgAsync(fx, "rc-lnk-tgt-b", Mar1);
        var bravoAsset = await R2Pack.AssetAsync(fx, b, b.South, "Bravo press", "BP");
        var e = await FixtureOrgAsync(fx, "lnk-tgt");
        var rec = await ClaimAsync(e.Marcus.Client, e);
        var random = await NotFoundAsync(await LinkAsync(e.Marcus.Client, rec, "asset", Guid.CreateVersion7()), "a random target id");
        Assert.Equal(random, await NotFoundAsync(await LinkAsync(e.Marcus.Client, rec, "asset", bravoAsset), "Bravo's asset id"));
        await R9Calc.RefusedAsync(await LinkAsync(e.Marcus.Client, rec, "spaceship", e.Asset), 422, null, null, "unknown link kind");
        var missing = await R9Calc.OpPostAsync(e.Marcus.Client, LinksPath(rec), new Dictionary<string, object?> { ["linkKind"] = "asset" });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, missing.StatusCode);
        Assert.Equal(0L, await fx.CountAsync(e.X.Org, "SELECT count(*) FROM app.pack_record_link WHERE pack_record_id = @r", ("r", rec)));
        var link = R9Calc.Id(await CreatedAsync(await LinkAsync(e.Marcus.Client, rec, "asset", e.Asset), "control: own asset"));
        foreach (var reason in new[] { "ab", "   ", null })
            await R9Calc.RefusedAsync(await EndLinkAsync(e.Marcus.Client, rec, link, reason), 422, null, null, $"end reason \"{reason}\"");
        await R9Calc.RefusedAsync(await EndLinkAsync(e.Marcus.Client, rec, link, new string('x', 501)), 422, null, null, "end reason of 501 characters");
        Assert.Equal(0L, await fx.CountAsync(e.X.Org, "SELECT count(*) FROM app.pack_record_link WHERE id = @l AND ended_at IS NOT NULL", ("l", link)));
    }

    [Fact] // RS isolation (A10): Bravo's administrator adding, listing or ending a link of Alpha's record gets the unknown-id 404 body; nothing stored; NC2 Alpha adds its own (201), NC1 Alpha lists it (200)
    public async Task S5b_GivenOtherOrganization_WhenLinkRoutes_Then404LikeUnknownAndNc()
    {
        var b = await R12Pack.OrgAsync(fx, "rc-lnk-iso-b", Mar1);
        var e = await FixtureOrgAsync(fx, "lnk-iso");
        var rec = await ClaimAsync(e.Marcus.Client, e);
        var link = R9Calc.Id(await CreatedAsync(await LinkAsync(e.Marcus.Client, rec, "asset", e.Asset), "NC2: Alpha links its own asset"));
        Assert.Single(await LinksAsync(e.Marcus.Client, rec)); // NC1
        var unknown = await NotFoundAsync(await LinkAsync(b.AdminA, Guid.CreateVersion7(), "asset", e.Asset), "link on a random record id");
        Assert.Equal(unknown, await NotFoundAsync(await LinkAsync(b.AdminA, rec, "asset", e.Asset), "Bravo links Alpha's record"));
        Assert.Equal(await NotFoundAsync(await b.AdminA.GetAsync(LinksPath(Guid.CreateVersion7())), "list of a random record"),
            await NotFoundAsync(await b.AdminA.GetAsync(LinksPath(rec)), "Bravo lists Alpha's links"));
        await NotFoundAsync(await EndLinkAsync(b.AdminA, rec, link, "Ended from another organization"), "Bravo ends Alpha's link");
        Assert.Equal(1L, await fx.CountAsync(e.X.Org, "SELECT count(*) FROM app.pack_record_link WHERE pack_record_id = @r AND ended_at IS NULL", ("r", rec)));
    }

    [Fact] // spec 5 (view; edit): a user with pack_records.view only is refused 403 on add and end; a client without a session is 401
    public async Task S5b_GivenViewOnlyOrAnonymous_WhenLinking_Then403Or401()
    {
        var e = await FixtureOrgAsync(fx, "lnk-auth");
        var rec = await ClaimAsync(e.Marcus.Client, e);
        var viewer = await R3Sig.SignerAsync(fx, e.X, "Vera", "view");
        Assert.Equal(HttpStatusCode.Forbidden, (await LinkAsync(viewer.Client, rec, "asset", e.Asset)).StatusCode);
        var anon = new ApiClient(Host(fx));
        Assert.Equal(HttpStatusCode.Unauthorized, (await LinkAsync(anon, rec, "asset", e.Asset)).StatusCode);
        Assert.Equal(0L, await fx.CountAsync(e.X.Org, "SELECT count(*) FROM app.pack_record_link WHERE pack_record_id = @r", ("r", rec)));
    }

    // ================================================================================================ entries (S5c, F504)

    [Fact] // S5c / F504: two isolation points get seq 1 and 2, status active, the actor; the list is in seq order; records.packentry.added names the kind; withdrawing one (reason) writes records.packentry.status_changed
    public async Task S5c_GivenClaim_WhenEntriesAddedAndWithdrawn_ThenSeqStatusAndAudit()
    {
        var e = await FixtureOrgAsync(fx, "ent-ok");
        var rec = await ClaimAsync(e.Marcus.Client, e);
        var first = await CreatedAsync(await PointAsync(e.Marcus.Client, rec, "IP-1"), "point IP-1");
        var second = await CreatedAsync(await PointAsync(e.Marcus.Client, rec, "IP-2", "pneumatic"), "point IP-2");
        Assert.Equal((1, 2), ((int)first["seq"]!, (int)second["seq"]!));
        Assert.Equal(("active", e.Marcus.Id), (R9Calc.S(first, "status"), R9Calc.G(first, "actorUserId") ?? Guid.Empty));
        Assert.Equal(["IP-1", "IP-2"], (await EntriesAsync(e.Marcus.Client, rec)).Select(x => R9Calc.S(x["fields"], "code")));
        var id = R9Calc.Id(first);
        Assert.Contains("point", await R2Pack.AuditTextAsync(fx, e.X.Org, EntryAdded, id), StringComparison.Ordinal);

        var res = await EntryStatusAsync(e.Dana.Client, rec, id, new { status = "withdrawn", reason = "Point removed from the machine" });
        Assert.Equal("withdrawn", R9Calc.S(await R9Calc.OkAsync(res, "withdraw IP-1"), "status"));
        Assert.Equal(1L, await R9Calc.AuditAsync(fx, e.X.Org, EntryStatusChanged, id));
        Assert.Equal(1L, await fx.CountAsync(e.X.Org, "SELECT count(*) FROM app.pack_record_entry WHERE id = @e AND status = 'withdrawn' AND status_changed_by = @u", ("e", id), ("u", e.Dana.Id)));
    }

    [Fact] // S5c unique_field / A1: a second active point IP-1 is 422 entry_duplicate; two people adding IP-7 at the same moment: exactly one 201, the other 422 entry_duplicate; one row, one added event
    public async Task S5c_GivenUniqueField_WhenDuplicateOrConcurrent_Then422EntryDuplicateAndOneRow()
    {
        var e = await FixtureOrgAsync(fx, "ent-dup");
        var rec = await ClaimAsync(e.Marcus.Client, e);
        await CreatedAsync(await PointAsync(e.Marcus.Client, rec, "IP-1"), "IP-1");
        await R9Calc.RefusedAsync(await PointAsync(e.Dana.Client, rec, "IP-1"), 422, EntryDuplicate, null, "IP-1 again");
        var both = await Task.WhenAll(PointAsync(e.Marcus.Client, rec, "IP-7"), PointAsync(e.Dana.Client, rec, "IP-7"));
        Assert.Equal(1, both.Count(r => r.IsSuccessStatusCode));
        await R9Calc.RefusedAsync(both.Single(r => !r.IsSuccessStatusCode), 422, EntryDuplicate, null, "the concurrent loser");
        Assert.Equal(1L, await fx.CountAsync(e.X.Org, "SELECT count(*) FROM app.pack_record_entry WHERE pack_record_id = @r AND fields ->> 'code' = 'IP-7'", ("r", rec)));
        Assert.Equal(2L, await fx.CountAsync(e.X.Org, "SELECT count(*) FROM audit.audit_event WHERE action = @a AND new_value::text LIKE '%' || @r || '%'", ("a", EntryAdded), ("r", rec.ToString())));
    }

    [Fact] // S5c / spec 3.3: the status route never changes fields (422 entry_immutable, fields unchanged); a transition the layout does not list is 422 status_invalid; a withdrawal without a reason (or 2 characters) is 422; nothing changes
    public async Task S5c_GivenEntry_WhenFieldsOrBadTransitionOrNoReason_Then422AndUnchanged()
    {
        var e = await FixtureOrgAsync(fx, "ent-imm");
        var rec = await ClaimAsync(e.Marcus.Client, e);
        var id = R9Calc.Id(await CreatedAsync(await PointAsync(e.Marcus.Client, rec, "IP-1"), "IP-1"));
        await R9Calc.RefusedAsync(await EntryStatusAsync(e.Marcus.Client, rec, id, new { status = "withdrawn", reason = "Wrong point", fields = new { code = "IP-9" } }),
            422, EntryImmutable, null, "fields on the status route");
        await R9Calc.RefusedAsync(await EntryStatusAsync(e.Marcus.Client, rec, id, new { status = "active_again", reason = "No such move" }), 422, "status_invalid", null, "an unknown transition");
        await R9Calc.RefusedAsync(await EntryStatusAsync(e.Marcus.Client, rec, id, new { status = "withdrawn", reason = (string?)null }), 422, null, null, "no reason");
        await R9Calc.RefusedAsync(await EntryStatusAsync(e.Marcus.Client, rec, id, new { status = "withdrawn", reason = "ab" }), 422, null, null, "a 2-character reason");
        Assert.Equal(1L, await fx.CountAsync(e.X.Org, "SELECT count(*) FROM app.pack_record_entry WHERE id = @e AND status = 'active' AND fields ->> 'code' = 'IP-1'", ("e", id)));
        await R9Calc.OkAsync(await EntryStatusAsync(e.Marcus.Client, rec, id, new { status = "withdrawn", reason = "Point removed" }), "control: withdraw");
        await R9Calc.RefusedAsync(await EntryStatusAsync(e.Marcus.Client, rec, id, new { status = "active", reason = "Back again" }), 422, "status_invalid", null, "withdrawn is closing (no transition back)");
        Assert.Equal(1L, await R9Calc.AuditAsync(fx, e.X.Org, EntryStatusChanged, id)); // only the control withdrawal; refusals change nothing
    }

    [Theory] // checklist floor (S5c fields validated by the entry kind's own fields): unknown kind, missing required code, blank code, code of 41 characters, energy type not a choice: 422, no row
    [InlineData("nope", "IP-1", "electrical")]
    [InlineData("point", null, "electrical")]
    [InlineData("point", "   ", "electrical")]
    [InlineData("point", "IP-12345678901234567890123456789012345678", "electrical")]
    [InlineData("point", "IP-1", "nuclear")]
    public async Task S5c_GivenInvalidEntry_WhenAdded_Then422AndNoRow(string kind, string? code, string energy)
    {
        var e = await FixtureOrgAsync(fx, "ent-bad-" + Hex(4));
        var rec = await ClaimAsync(e.Marcus.Client, e);
        var res = await EntryAsync(e.Marcus.Client, rec, EntryBody(kind, new() { ["code"] = code, ["energy_type"] = energy }, Now.AddMinutes(-10)));
        await R9Calc.RefusedAsync(res, 422, null, null, $"entry {kind}/{code}/{energy}");
        Assert.Equal(0L, await fx.CountAsync(e.X.Org, "SELECT count(*) FROM app.pack_record_entry WHERE pack_record_id = @r", ("r", rec)));
    }

    [Fact] // S5c / F504 / spec 3.3: on a record locked by its signature a point (not post_lock) is 409 record_locked and an earlier point's status change too; a follow_up (post_lock) is accepted and its status changes
    public async Task S5c_GivenLockedParent_WhenEntriesAddedOrChanged_ThenOnlyPostLockKinds()
    {
        var e = await FixtureOrgAsync(fx, "ent-lock");
        var rec = await ClaimAsync(e.Marcus.Client, e);
        var point = R9Calc.Id(await CreatedAsync(await PointAsync(e.Marcus.Client, rec, "IP-1"), "IP-1 before the lock"));
        Now = Mar2;
        await SignBothAsync(fx, e, rec);
        Assert.Equal("locked", (await LockRowAsync(fx, e.X.Org, rec)).Status);
        await R9Calc.RefusedAsync(await PointAsync(e.Marcus.Client, rec, "IP-2"), 409, RecordLocked, null, "a point after the lock");
        await R9Calc.RefusedAsync(await EntryStatusAsync(e.Marcus.Client, rec, point, new { status = "withdrawn", reason = "Removed after the lock" }), 409, RecordLocked, null, "a point's status after the lock");
        var note = await CreatedAsync(await EntryAsync(e.Marcus.Client, rec, EntryBody("follow_up", new() { ["note"] = "Guard checked after signing" }, Now.AddMinutes(-5))), "a post_lock follow_up");
        Assert.True((bool?)note["postLock"] == true, "the entry carries post_lock");
        await R9Calc.OkAsync(await EntryStatusAsync(e.Marcus.Client, rec, R9Calc.Id(note), new { status = "withdrawn", reason = "Entered on the wrong claim" }), "a post_lock status change");
        Assert.Equal(1L, await fx.CountAsync(e.X.Org, "SELECT count(*) FROM app.pack_record_entry WHERE pack_record_id = @r AND entry_kind = 'point'", ("r", rec)));
    }

    [Fact] // F504: on a closed (not signed) record a point is 409 record_sealed; a follow_up (post_lock) is accepted
    public async Task S5c_GivenClosedParent_WhenEntriesAdded_ThenOnlyPostLockKinds()
    {
        var e = await FixtureOrgAsync(fx, "ent-closed");
        var rec = await ClaimAsync(e.Marcus.Client, e);
        await R9Calc.OkAsync(await R2Pack.StatusAsync(e.Marcus.Client, rec, "closed", "Claim no longer needed"), "close without signing");
        await R9Calc.RefusedAsync(await PointAsync(e.Marcus.Client, rec, "IP-1"), 409, "record_sealed", null, "a point on a closed record");
        await CreatedAsync(await EntryAsync(e.Marcus.Client, rec, EntryBody("follow_up", new() { ["note"] = "Asset scrapped" }, Now.AddMinutes(-5))), "a post_lock follow_up on a closed record");
    }

    [Fact] // A2 / E7: recorded_at is the database clock; a client recordedAt in the body is ignored; occurred_at is the person's given time
    public async Task S5c_GivenClientTimes_WhenEntryAdded_ThenRecordedAtIsDbClock()
    {
        var e = await FixtureOrgAsync(fx, "ent-clock");
        var rec = await ClaimAsync(e.Marcus.Client, e);
        var occurred = Now.AddMinutes(-45);
        var body = EntryBody("point", new() { ["code"] = "IP-1", ["energy_type"] = "electrical" }, occurred);
        body["recordedAt"] = "2020-01-01T00:00:00Z";
        var id = R9Calc.Id(await CreatedAsync(await EntryAsync(e.Marcus.Client, rec, body), "IP-1 with client times"));
        var db = await DbNowAsync(fx);
        var times = await fx.AsAppAsync(e.X.Org, c => Sql.RowsAsync(c, """
            SELECT to_char(recorded_at AT TIME ZONE 'UTC', 'YYYY-MM-DD"T"HH24:MI:SS"Z"'), to_char(occurred_at AT TIME ZONE 'UTC', 'YYYY-MM-DD"T"HH24:MI:SS"Z"')
            FROM app.pack_record_entry WHERE id = @e
            """, ("e", id)));
        var p = times.Single().Split('|');
        IsDbClock(DateTimeOffset.Parse(p[0], System.Globalization.CultureInfo.InvariantCulture), db, new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero), "recorded_at");
        Assert.Equal(occurred.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture), p[1]);
    }

    [Fact] // RS isolation (A10): Bravo's administrator adding, listing or changing an entry of Alpha's record gets the unknown-id 404 body; nothing stored; NC2 Alpha adds (201), NC1 Alpha lists (200)
    public async Task S5c_GivenOtherOrganization_WhenEntryRoutes_Then404LikeUnknownAndNc()
    {
        var b = await R12Pack.OrgAsync(fx, "rc-ent-iso-b", Mar1);
        var e = await FixtureOrgAsync(fx, "ent-iso");
        var rec = await ClaimAsync(e.Marcus.Client, e);
        var id = R9Calc.Id(await CreatedAsync(await PointAsync(e.Marcus.Client, rec, "IP-1"), "NC2: Alpha adds IP-1"));
        Assert.Single(await EntriesAsync(e.Marcus.Client, rec)); // NC1
        var unknown = await NotFoundAsync(await PointAsync(b.AdminA, Guid.CreateVersion7(), "IP-1"), "entry on a random record id");
        Assert.Equal(unknown, await NotFoundAsync(await PointAsync(b.AdminA, rec, "IP-2"), "Bravo adds to Alpha's record"));
        Assert.Equal(await NotFoundAsync(await b.AdminA.GetAsync(EntriesPath(Guid.CreateVersion7())), "random list"),
            await NotFoundAsync(await b.AdminA.GetAsync(EntriesPath(rec)), "Bravo lists Alpha's entries"));
        await NotFoundAsync(await EntryStatusAsync(b.AdminA, rec, id, new { status = "withdrawn", reason = "From another organization" }), "Bravo withdraws Alpha's entry");
        Assert.Equal(1L, await fx.CountAsync(e.X.Org, "SELECT count(*) FROM app.pack_record_entry WHERE pack_record_id = @r AND status = 'active'", ("r", rec)));
    }

    // ================================================================================================ new field kinds (S5a)

    [Fact] // S5a: user_ref, document_ref and asset_ref must name a record of the caller's organization: a random id and another organization's id are both 422 fields_invalid with the same message; datetime needs an offset; valid references are accepted
    public async Task S5a_GivenReferenceFields_WhenUnknownForeignOrValid_ThenCheckedWithoutOracle()
    {
        var b = await R12Pack.OrgAsync(fx, "rc-kind-b", Mar1);
        var bravoAsset = await R2Pack.AssetAsync(fx, b, b.South, "Bravo press", "BP");
        var e = await FixtureOrgAsync(fx, "kinds");
        var manual = await R5.DocumentAsync(fx, e.X, e.Asset, "Grinder manual");

        async Task<string> RefusedAsync(string field, string value, string what)
        {
            var res = await CreateClaimAsync(e.Marcus.Client, e, "EXC-K-" + Hex(4), ClaimFields(e, f => f[field] = value));
            return await R9Calc.RefusedAsync(res, 422, "fields_invalid", field, what);
        }

        static string Strip(string body) => System.Text.RegularExpressions.Regex.Replace(body, "\"traceId\"\\s*:\\s*\"[^\"]*\",?", string.Empty);

        Assert.Equal(Strip(await RefusedAsync("decider", Guid.CreateVersion7().ToString(), "decider random id")),
            Strip(await RefusedAsync("decider", b.AdminAId.ToString(), "decider = Bravo's administrator")));
        Assert.Equal(Strip(await RefusedAsync("equipment", Guid.CreateVersion7().ToString(), "equipment random id")),
            Strip(await RefusedAsync("equipment", bravoAsset.ToString(), "equipment = Bravo's asset")));
        await RefusedAsync("manual", Guid.CreateVersion7().ToString(), "manual random id");
        await RefusedAsync("observed_at", "2027-03-01T08:00:00", "datetime without an offset");
        Assert.Equal(0L, await fx.CountAsync(e.X.Org, "SELECT count(*) FROM app.pack_record WHERE title LIKE 'EXC-K-%'"));
        await R9Calc.OkAsync(await CreateClaimAsync(e.Marcus.Client, e, "EXC-K-OK", ClaimFields(e, f =>
        {
            f["manual"] = manual.ToString();
            f["observed_at"] = "2027-03-01T08:00:00-06:00";
        })), "control: own document, own asset, own users, a datetime with offset");
    }

    // ================================================================================================ required at certify and lock on signing (S5e, S5f)

    [Fact] // S5e / F503: c2 left empty does not stop slot 1; the final slot is 422 required_fields_missing naming c2 (codes in the body); nothing locked, no slot 2 signature; once c2 is answered the final slot locks
    public async Task S5e_GivenCertifyFieldEmpty_WhenFinalSlotSigned_Then422NamesFieldAndNoLock()
    {
        var e = await FixtureOrgAsync(fx, "certify");
        var rec = await ClaimAsync(e.Marcus.Client, e, fields: ClaimFields(e, f => f.Remove("c2")));
        await R3Sig.SignOkAsync(fx, e.Marcus, rec, 1, what: "slot 1 with c2 empty");
        var body = await R9Calc.RefusedAsync(await R3Sig.SignAsync(fx, e.Dana, rec, 2), 422, RequiredMissing, "Complete these answers before the final signature: c2.", "final slot with c2 empty");
        Assert.Contains("\"c2\"", body, StringComparison.Ordinal);
        Assert.Equal(0L, await R3Sig.SigCountAsync(fx, e.X.Org, rec, 2));
        var row = await LockRowAsync(fx, e.X.Org, rec);
        Assert.True(row.LockedAt is null && row.Status != "locked", $"not locked: {row}");

        // Run 12 Gate 4 (disclosed amendment, F1067): once slot 1 is signed the answers are frozen (409 record_partially_signed), so c2 is
        // answered BEFORE slot 1 on a second claim and the final slot then locks; the 422-names-field assertions above are kept unchanged
        var view = await R2Pack.GetAsync(e.Marcus.Client, rec);
        await R9Calc.RefusedAsync(await R2Pack.PatchAsync(e.Marcus.Client, rec, new() { ["c2"] = "true" }, R2Pack.RowVersion(view)), 409, "record_partially_signed", null,
            "answer c2 after slot 1 (F1067)");
        var rec2 = await ClaimAsync(e.Marcus.Client, e, "EXC-0002", fields: ClaimFields(e, f => f.Remove("c2")));
        var view2 = await R2Pack.GetAsync(e.Marcus.Client, rec2);
        await R9Calc.OkAsync(await R2Pack.PatchAsync(e.Marcus.Client, rec2, new() { ["c2"] = "true" }, R2Pack.RowVersion(view2)), "answer c2 before slot 1");
        await R3Sig.SignOkAsync(fx, e.Marcus, rec2, 1, what: "slot 1 once complete");
        await R3Sig.SignOkAsync(fx, e.Dana, rec2, 2, what: "final slot once complete");
        Assert.Equal("locked", (await LockRowAsync(fx, e.X.Org, rec2)).Status);
    }

    [Fact] // S5f / F501 / A2: the final slot locks in the signature's transaction: status locked, locked_at the database clock (client time ignored), locked_by the slot 2 signature, closed, sealed_regulated; one records.packrecord.locked; the view shows lockedAt; slot 1 alone does not lock
    public async Task S5f_GivenTwoSlots_WhenFinalSigned_ThenLockedOnceWithDbClock()
    {
        var e = await FixtureOrgAsync(fx, "lock");
        var rec = await ClaimAsync(e.Marcus.Client, e);
        await R3Sig.SignOkAsync(fx, e.Marcus, rec, 1, what: "slot 1");
        Assert.Null((await LockRowAsync(fx, e.X.Org, rec)).LockedAt);
        Now = Mar2;
        var clientTime = new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var s2 = await R9Calc.OkAsync(await R3Sig.SignAsync(fx, e.Dana, rec, 2, clientTime: clientTime), "slot 2 with a client time");
        var db = await DbNowAsync(fx);
        var row = await LockRowAsync(fx, e.X.Org, rec);
        Assert.Equal("locked", row.Status);
        IsDbClock(row.LockedAt, db, clientTime, "locked_at");
        IsDbClock(row.LockedAt, db, Mar2, "locked_at (not the API clock 2027-03-02)");
        Assert.Equal(R9Calc.Id(s2), row.LockedBy);
        Assert.True(row.Closed && row.Sealed, $"closed and sealed: {row}");
        Assert.Equal(1L, await R3Sig.AuditAboutAsync(fx, e.X.Org, Locked, rec));
        var view = await R2Pack.GetAsync(e.Marcus.Client, rec);
        Assert.Equal("locked", R9Calc.S(view, "status"));
        Assert.NotNull(view["lockedAt"]);
    }

    [Fact] // S5f / spec 3.2: after the lock a PATCH is 409 record_locked with the text and writes no audit row; an addendum (reason) is accepted and shows on the effective view while the stored fields stay; reopen is 409 record_sealed_regulated
    public async Task S5f_GivenLockedRecord_WhenPatchedAddendumReopen_ThenLockedAddendumOnly()
    {
        var e = await FixtureOrgAsync(fx, "lock-after");
        var rec = await ClaimAsync(e.Marcus.Client, e);
        Now = Mar2;
        await SignBothAsync(fx, e, rec);
        var view = await R2Pack.GetAsync(e.Marcus.Client, rec);
        var seq = await SeqAsync(fx, e.X.Org);
        await R9Calc.RefusedAsync(await R2Pack.PatchAsync(e.Marcus.Client, rec, new() { ["c1"] = "false" }, R2Pack.RowVersion(view)), 409, RecordLocked, RecordLockedText, "edit after the lock");
        // Run 15 R4 (disclosed amendment, F1666): the refused edit of a locked record now writes exactly one records.regulatedaction.refused row (RC8)
        Assert.Single(await AuditSinceAsync(fx, e.X.Org, seq), r => r.StartsWith("records.", StringComparison.Ordinal));
        Assert.Single(await AuditSinceAsync(fx, e.X.Org, seq), r => r.StartsWith("records.regulatedaction.refused|", StringComparison.Ordinal));
        await R9Calc.OkAsync(await R2Pack.AddendumAsync(e.Marcus.Client, rec, "withdrawn", "true", "Guard removed on 2027-06-10"), "addendum after the lock");
        Assert.Equal(1L, await R3Sig.AuditAboutAsync(fx, e.X.Org, R2Pack.PackAddendumAdded, rec));
        Assert.Equal("true", R2Pack.Field(await R2Pack.EffectiveAsync(e.Marcus.Client, rec), "withdrawn"));
        Assert.Equal("true", R2Pack.Field(await R2Pack.GetAsync(e.Marcus.Client, rec), "c1"));
        var reopen = await R2Pack.ReopenAsync(e.X.AdminA, rec);
        await R9Calc.RefusedAsync(reopen, 409, "record_sealed_regulated", null, "reopen a locked record");
        Assert.Equal("locked", (await LockRowAsync(fx, e.X.Org, rec)).Status);
    }

    [Fact] // S5f slot_signers / SAF-18-AC4: only the user named in the slot's field signs it: Luis on slot 1 (decider Marcus) and on slot 2 (reviewer Dana) is 403 not_slot_signer; nothing stored
    public async Task S5f_GivenSlotSigners_WhenAnotherPersonSigns_Then403NotSlotSigner()
    {
        var e = await FixtureOrgAsync(fx, "slot-signer");
        var rec = await ClaimAsync(e.Marcus.Client, e);
        await R9Calc.RefusedAsync(await R3Sig.SignAsync(fx, e.Luis, rec, 1), 403, NotSlotSigner, null, "Luis on the decider's slot");
        await R3Sig.SignOkAsync(fx, e.Marcus, rec, 1, what: "Marcus decides");
        await R9Calc.RefusedAsync(await R3Sig.SignAsync(fx, e.Luis, rec, 2), 403, NotSlotSigner, null, "Luis on the reviewer's slot");
        Assert.Equal(1L, await R3Sig.SigCountAsync(fx, e.X.Org, rec));
        Assert.Null((await LockRowAsync(fx, e.X.Org, rec)).LockedAt);
    }

    [Fact] // A1 / SAF-18-AC7: Dana submits the final slot twice at the same moment (two sessions): exactly one signature, one lock event; the other is 409 signature_already_signed
    public async Task S5f_GivenDoubleFinalSignature_WhenConcurrent_ThenOneSignatureOneLock()
    {
        var e = await FixtureOrgAsync(fx, "lock-race");
        var rec = await ClaimAsync(e.Marcus.Client, e);
        await R3Sig.SignOkAsync(fx, e.Marcus, rec, 1, what: "slot 1");
        Now = Mar2;
        var second = await R3Sig.SignInAgainAsync(fx, e.X, e.Dana);
        var v = await R3Sig.VersionAsync(e.Dana.Client, rec);
        var both = await Task.WhenAll(R3Sig.PostSigAsync(e.Dana.Client, rec, R3Sig.SigBody(2, v, fx.Password, null)), R3Sig.PostSigAsync(second, rec, R3Sig.SigBody(2, v, fx.Password, null)));
        Assert.Equal(1, both.Count(r => r.IsSuccessStatusCode));
        await R9Calc.RefusedAsync(both.Single(r => !r.IsSuccessStatusCode), 409, AlreadySigned, null, "the second final signature");
        Assert.Equal(1L, await R3Sig.SigCountAsync(fx, e.X.Org, rec, 2));
        Assert.Equal(1L, await R3Sig.AuditAboutAsync(fx, e.X.Org, Locked, rec));
    }

    [Fact] // RS audit (same transaction): with records.packrecord.locked refused at the database the final signature fails and leaves no signature, no lock and no status change; once allowed it locks
    public async Task S5f_GivenLockAuditFails_WhenFinalSigned_ThenNothingPersists()
    {
        var e = await FixtureOrgAsync(fx, "lock-atx");
        var rec = await ClaimAsync(e.Marcus.Client, e);
        await R3Sig.SignOkAsync(fx, e.Marcus, rec, 1, what: "slot 1");
        var before = (await LockRowAsync(fx, e.X.Org, rec)).Status;
        var res = await R9Calc.WithAuditRefusedAsync(fx, e.X.Org, Locked, () => R3Sig.SignAsync(fx, e.Dana, rec, 2));
        Assert.False(res.IsSuccessStatusCode, $"the final signature fails with its lock audit: {(int)res.StatusCode}");
        Assert.Equal(0L, await R3Sig.SigCountAsync(fx, e.X.Org, rec, 2));
        var row = await LockRowAsync(fx, e.X.Org, rec);
        Assert.True(row.LockedAt is null && row.Status == before && !row.Closed, $"nothing persisted: {row}");
        Now = Now.AddMinutes(1);
        await R3Sig.SignOkAsync(fx, e.Dana, rec, 2, what: "control: the final signature once the audit is allowed");
        Assert.Equal("locked", (await LockRowAsync(fx, e.X.Org, rec)).Status);
    }

    // ================================================================================================ approve verb and template restriction (S22, S31)

    [Fact] // S22 / SAF-24-AC3: a status marked requires_verb approve needs pack_records.approve at the site: Marcus (view, create, edit, sign) is 403 and the status stays; a person holding pack_records.approve moves it (200)
    public async Task SAF24_AC3_GivenRequiresVerbApprove_WhenWithoutAndWithApprove_Then403Then200()
    {
        var e = await FixtureOrgAsync(fx, "approve");
        var rec = await ClaimAsync(e.Marcus.Client, e);
        var refused = await R2Pack.StatusAsync(e.Marcus.Client, rec, "reviewed", "Reviewed by the safety person");
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Equal("open", R9Calc.S(await R2Pack.GetAsync(e.Marcus.Client, rec), "status"));
        var roleRes = await e.X.AdminA.PostAsync("/api/v1/roles", new { name = "Claim approver " + Hex(6), description = "QA approve verb", sessionTimeoutOverrideMinutes = (int?)null,
            permissions = new[] { "pack_records.view", "pack_records.edit", "pack_records.approve" }, rowVersion = (int?)null });
        var role = R9Calc.Id(await R9Calc.OkAsync(roleRes, "a role holding pack_records.approve (the verb exists, S22)"));
        var approver = await R2Pack.PersonAsync(fx, e.X, role, "Ann", e.X.South);
        await R9Calc.OkAsync(await R2Pack.StatusAsync(approver.Client, rec, "reviewed", "Reviewed by the safety person"), "approve-verb holder moves to reviewed");
        Assert.Equal("reviewed", R9Calc.S(await R2Pack.GetAsync(e.Marcus.Client, rec), "status"));
    }

    [Fact] // S22 restrict_to_templates / SAF-24-AC4: a type restricted to a role template refuses a caller whose role was not instantiated from it (403 template_required on create), even with every pack_records verb; an unrestricted type of the same pack is created (control)
    public async Task SAF24_AC4_GivenRestrictedType_WhenPlainRole_Then403TemplateRequired()
    {
        var e = await FixtureOrgAsync(fx, "restrict");
        var res = await CreateClaimAsync(e.Marcus.Client, e, "DEV-1", new() { ["note"] = "Device record" }, type: e.Restricted);
        await R9Calc.RefusedAsync(res, 403, TemplateRequired, null, "plain role on a template-restricted type");
        Assert.Equal(0L, await fx.CountAsync(e.X.Org, "SELECT count(*) FROM app.pack_record WHERE title = 'DEV-1'"));
        await ClaimAsync(e.Marcus.Client, e, "EXC-CTRL");
    }
}
