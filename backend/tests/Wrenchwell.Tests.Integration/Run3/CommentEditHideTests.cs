using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run3.R5bQa;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 R5b, edits, hide and the audit trail (WOM-59 AC1-AC4; Comments spec 5 C2, C4, C5, 7; contract F76). Edit: author only,
/// inside comments.edit_window_minutes (default 15), not after_seal, not hidden; prior text to app.comment_revision and the
/// comments.comment.edited payload. Hide only (reason required; comments.administer or the author inside the window); unhide with
/// comments.administer; no delete route. Revisions readable by comments.administer and auditors. AC5 (phone, failing connection) is
/// covered by the E2E and frontend unit specs; the 412 conflict half is here. Helper assumptions: R5bQa H1-H12.
/// </summary>
public sealed class CommentEditHideTests(TestDatabase fx)
{
    [Fact] // WOM-59-AC1: the author edits twice within the window: latest text with the edited marker, two comment_revision rows with both prior texts, two comments.comment.edited carrying the prior text, row version increased
    public async Task WOM59_AC1_GivenAuthorWithinWindow_WhenEditedTwice_ThenRevisionsKeptAndAudited()
    {
        var x = await WoQa.SetupAsync(fx, "r5b-edt-ac1");
        var tec = await R3bQa.UserAsync(fx, x, "TEC", "edtec", x.O.Org.SiteId);
        var wo = await AssignedOrderAsync(fx, x, tec.Id);
        var id = await PostWoOkAsync(tec.Client, wo, "Version one: pump noisy");
        var rv0 = int.Parse((await RowPartsAsync(fx, x.Org, id))[5]);

        await WoQa.OkAsync(await EditAsync(fx, x.Org, tec.Client, id, "Version two: pump very noisy"), "first edit");
        await WoQa.OkAsync(await EditAsync(fx, x.Org, tec.Client, id, "Version three: bearing noise"), "second edit");

        var row = await RowPartsAsync(fx, x.Org, id);
        Assert.Equal("Version three: bearing noise", row[0]);
        Assert.Equal("2", row[3]);
        Assert.True(int.Parse(row[5]) > rv0, "row version increased");
        Assert.Equal(2L, await RevisionRowsAsync(fx, x.Org, id));
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.comment_revision WHERE comment_id = @c AND prior_body = 'Version one: pump noisy'", ("c", id)));
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.comment_revision WHERE comment_id = @c AND prior_body = 'Version two: pump very noisy'", ("c", id)));
        Assert.Equal(2L, await AuditAsync(fx, x.Org, Edited, id));
        var audit = await AuditTextAsync(fx, x.Org, Edited, id);
        // Gate 4 CSE-3 / F145 (disclosed edit, Developer authorised): the edit event carries the SHA-256 and length of each text, never the text
        Assert.DoesNotContain("Version one: pump noisy", audit, StringComparison.Ordinal);
        Assert.Contains(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes("Version one: pump noisy"))), audit.ToLowerInvariant(), StringComparison.Ordinal);
        Assert.Contains(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes("Version two: pump very noisy"))), audit.ToLowerInvariant(), StringComparison.Ordinal);

        var shown = Find(await WoThreadOkAsync(x.Admin, wo), id)!;
        Assert.Equal("Version three: bearing noise", (string?)shown["body"]);
        Assert.True(IsEdited(shown), "the thread shows the edited marker");
    }

    [Fact] // spec 7 / H7: both prior versions can be read by comments.administer and by an Auditor; a planner who is neither gets 403; organization B 404
    public async Task WOM59_AC4_GivenEditedComment_WhenRevisionsRead_ThenAdministerAndAuditorOnly()
    {
        var x = await WoQa.SetupAsync(fx, "r5b-edt-rev");
        var b = await WoQa.SetupAsync(fx, "r5b-edt-rev-b");
        var tec = await R3bQa.UserAsync(fx, x, "TEC", "revtec", x.O.Org.SiteId);
        var pln = await R3bQa.UserAsync(fx, x, "PLN", "revpln", x.O.Org.SiteId);
        var aud = await R3bQa.UserAsync(fx, x, "AUD", "revaud");
        var wo = await AssignedOrderAsync(fx, x, tec.Id);
        var id = await PostWoOkAsync(tec.Client, wo, "Rev A");
        await WoQa.OkAsync(await EditAsync(fx, x.Org, tec.Client, id, "Rev B"), "edit 1");
        await WoQa.OkAsync(await EditAsync(fx, x.Org, tec.Client, id, "Rev C"), "edit 2");

        foreach (var reader in new[] { x.Admin, aud.Client })
        {
            var items = Items(await R5aQa.OkNodeAsync(await RevisionsAsync(reader, id), "revisions"));
            var bodies = items.Select(i => (string?)i["priorBody"] ?? (string?)i["body"]).ToList();
            Assert.Contains("Rev A", bodies);
            Assert.Contains("Rev B", bodies);
        }

        await WoQa.RefusedAsync(await RevisionsAsync(pln.Client, id), HttpStatusCode.Forbidden, null, "planner reads revisions");
        Assert.Equal(HttpStatusCode.NotFound, (await RevisionsAsync(b.Admin, id)).StatusCode);
    }

    [Fact] // WOM-59-AC3 (window): the author's edit after the 15-minute window is 409 edit_window_closed and nothing changes; at 14 minutes it still saves (boundary)
    public async Task WOM59_AC3_GivenWindowPassed_WhenAuthorEdits_ThenEditWindowClosed()
    {
        var x = await WoQa.SetupAsync(fx, "r5b-edt-win");
        var tec = await R3bQa.UserAsync(fx, x, "TEC", "wintec", x.O.Org.SiteId);
        var wo = await AssignedOrderAsync(fx, x, tec.Id);
        var inside = await PostWoOkAsync(tec.Client, wo, "Still editable");
        var outside = await PostWoOkAsync(tec.Client, wo, "Too old to edit");
        await AgeAsync(fx, inside, EditWindowMinutes - 1);
        await AgeAsync(fx, outside, EditWindowMinutes + 1);

        await WoQa.OkAsync(await EditAsync(fx, x.Org, tec.Client, inside, "Still editable (fixed)"), "edit at 14 minutes");
        await WoQa.RefusedAsync(await EditAsync(fx, x.Org, tec.Client, outside, "Changed late"), HttpStatusCode.Conflict, EditWindowClosed, "edit at 16 minutes");

        var row = await RowPartsAsync(fx, x.Org, outside);
        Assert.Equal("Too old to edit", row[0]);
        Assert.Equal("0", row[3]);
        Assert.Equal(0L, await RevisionRowsAsync(fx, x.Org, outside));
        Assert.Equal(0L, await AuditAsync(fx, x.Org, Edited, outside));
    }

    [Fact] // WOM-59-AC3 (people): a second user, an Auditor and the administrator (moderators hide, never rewrite) cannot edit the author's text (403); organization B gets 404; a stale row version is 412; nothing changes
    public async Task WOM59_AC3_GivenOthers_WhenEditingSomeoneElsesComment_ThenRefusedAndUnchanged()
    {
        var x = await WoQa.SetupAsync(fx, "r5b-edt-who");
        var b = await WoQa.SetupAsync(fx, "r5b-edt-who-b");
        var tec = await R3bQa.UserAsync(fx, x, "TEC", "whotec", x.O.Org.SiteId);
        var other = await R3bQa.UserAsync(fx, x, "TEC", "whooth", x.O.Org.SiteId);
        var aud = await R3bQa.UserAsync(fx, x, "AUD", "whoaud");
        var wo = await AssignedOrderAsync(fx, x, tec.Id);
        var id = await PostWoOkAsync(tec.Client, wo, "Mine to edit");

        foreach (var (who, c) in new[] { ("second user", other.Client), ("auditor", aud.Client), ("administrator", x.Admin) })
        {
            await WoQa.RefusedAsync(await EditAsync(fx, x.Org, c, id, $"Rewritten by {who}"), HttpStatusCode.Forbidden, null, $"{who} edit");
        }

        Assert.Equal(HttpStatusCode.NotFound, (await EditAsync(fx, x.Org, b.Admin, id, "B rewrites")).StatusCode);
        var rv = await CommentRvAsync(fx, x.Org, id);
        await WoQa.RefusedAsync(await EditAsync(fx, x.Org, tec.Client, id, "Stale edit", rowVersion: rv - 1 < 1 ? rv + 5 : rv - 1), HttpStatusCode.PreconditionFailed, "row_version_conflict",
            "stale row version");

        Assert.Equal("Mine to edit", (await RowPartsAsync(fx, x.Org, id))[0]);
        Assert.Equal(0L, await RevisionRowsAsync(fx, x.Org, id));
    }

    [Fact] // spec 2.5 boundaries on edit: empty, whitespace-only and 4001 characters are 422 and change nothing
    public async Task WOM59_GivenBoundaryBodies_WhenEdited_Then422AndUnchanged()
    {
        var x = await WoQa.SetupAsync(fx, "r5b-edt-bound");
        var wo = await OrderAsync(fx, x);
        var id = await PostWoOkAsync(x.Admin, wo, "Original text");

        foreach (var bad in new[] { string.Empty, "   ", new string('x', 4001) })
        {
            var res = await EditAsync(fx, x.Org, x.Admin, id, bad);
            Assert.True((int)res.StatusCode == 422, $"edit to length {bad.Length}: expected 422, got {(int)res.StatusCode}");
        }

        Assert.Equal("Original text", (await RowPartsAsync(fx, x.Org, id))[0]);
    }

    [Fact] // WOM-59-AC2: the administrator hides with a reason: status hidden, text and attachments stay stored, one comments.comment.hidden; a planner sees "hidden" with who, when and reason and without the text; the administrator still reads the text; DELETE answers refused and the database refuses a delete outside a purge
    public async Task WOM59_AC2_GivenAdministrator_WhenHidingWithReason_ThenHiddenNotRemoved()
    {
        var x = await WoQa.SetupAsync(fx, "r5b-edt-hide");
        var tec = await R3bQa.UserAsync(fx, x, "TEC", "hidtec", x.O.Org.SiteId);
        var pln = await R3bQa.UserAsync(fx, x, "PLN", "hidpln", x.O.Org.SiteId);
        var wo = await AssignedOrderAsync(fx, x, tec.Id);
        var file = await UploadOkAsync(tec.Client, "work_order", wo, Images.Jpeg(withExif: false), "panel.jpg", "image/jpeg");
        var secret = $"Call me on 555-0199 {Guid.NewGuid():N}"[..32];
        var id = await PostWoOkAsync(tec.Client, wo, secret, attachmentIds: [file]);

        await WoQa.OkAsync(await HideAsync(fx, x.Org, x.Admin, id, "Contained personal contact details"), "hide");

        var row = await RowPartsAsync(fx, x.Org, id);
        Assert.Equal(secret, row[0]); // the text stays in the record
        Assert.Equal("hidden", row[1]);
        Assert.Equal(1L, await AttachmentRowsAsync(fx, x.Org, id));
        Assert.Equal(1L, await AuditAsync(fx, x.Org, HiddenEvent, id));
        Assert.Contains("Contained personal contact details", await AuditTextAsync(fx, x.Org, HiddenEvent, id), StringComparison.Ordinal);

        var planner = Find(await WoThreadOkAsync(pln.Client, wo), id);
        Assert.NotNull(planner);
        Assert.True(IsHidden(planner!), "staff see the comment as hidden");
        Assert.DoesNotContain(secret, planner!.ToJsonString(), StringComparison.Ordinal);
        Assert.Equal("Contained personal contact details", (string?)planner["hideReason"]);
        Assert.False(string.IsNullOrWhiteSpace((string?)planner["hiddenByName"]), "who hid it");
        Assert.NotNull(planner["hiddenAt"]);
        Assert.Contains(secret, Find(await WoThreadOkAsync(x.Admin, wo), id)!.ToJsonString(), StringComparison.Ordinal); // comments.administer reads the text

        var del = await x.Admin.SendAsync(HttpMethod.Delete, $"{Comments}/{id}", null);
        Assert.True(del.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed, $"DELETE /comments/{{id}}: {(int)del.StatusCode}");
        var pg = await fx.AsAppAsync(x.Org, c => Sql.RaisesAsync(c, "DELETE FROM app.comment WHERE id = @i", ("i", id)));
        Assert.True(pg.SqlState is "WW002" or "42501", $"delete outside a purge: {pg.SqlState} {pg.MessageText}");
        Assert.Equal(1L, await RowsOnAsync(fx, x.Org, wo));
    }

    [Fact] // spec 5 C4/C5: a blank hide reason is 422; a planner (no administer, not the author) cannot hide (403); the author hides inside the window but not after it (403); an edit of a hidden comment is 409 comment_hidden; unhide needs administer and a reason and restores posted with one unhidden event
    public async Task WOM59_C4C5_GivenHideAndUnhideRules_WhenApplied_ThenGuarded()
    {
        var x = await WoQa.SetupAsync(fx, "r5b-edt-c4");
        var tec = await R3bQa.UserAsync(fx, x, "TEC", "c4tec", x.O.Org.SiteId);
        var pln = await R3bQa.UserAsync(fx, x, "PLN", "c4pln", x.O.Org.SiteId);
        var wo = await AssignedOrderAsync(fx, x, tec.Id);
        var own = await PostWoOkAsync(tec.Client, wo, "Posted by mistake");
        var old = await PostWoOkAsync(tec.Client, wo, "Older comment");
        await AgeAsync(fx, old, EditWindowMinutes + 1);

        await WoQa.FieldErrorAsync(await HideAsync(fx, x.Org, x.Admin, own, "  "), "reason", "blank hide reason");
        await WoQa.RefusedAsync(await HideAsync(fx, x.Org, pln.Client, own), HttpStatusCode.Forbidden, null, "planner hides");
        await WoQa.RefusedAsync(await HideAsync(fx, x.Org, tec.Client, old), HttpStatusCode.Forbidden, null, "author hides after the window");
        Assert.Equal("posted", (await RowPartsAsync(fx, x.Org, old))[1]);

        await WoQa.OkAsync(await HideAsync(fx, x.Org, tec.Client, own, "Wrong order"), "author hides inside the window");
        Assert.Equal("hidden", (await RowPartsAsync(fx, x.Org, own))[1]);
        await WoQa.RefusedAsync(await EditAsync(fx, x.Org, tec.Client, own, "Edit while hidden"), HttpStatusCode.Conflict, CommentHidden, "edit a hidden comment");

        await WoQa.RefusedAsync(await UnhideAsync(fx, x.Org, tec.Client, own), HttpStatusCode.Forbidden, null, "author unhides (needs administer)");
        await WoQa.FieldErrorAsync(await UnhideAsync(fx, x.Org, x.Admin, own, ""), "reason", "blank unhide reason");
        await WoQa.OkAsync(await UnhideAsync(fx, x.Org, x.Admin, own, "Hidden by mistake"), "unhide");
        Assert.Equal("posted", (await RowPartsAsync(fx, x.Org, own))[1]);
        Assert.Equal(1L, await AuditAsync(fx, x.Org, UnhiddenEvent, own));
    }

    [Fact] // WOM-59-AC4 (auditor view): an Auditor opening the thread sees the hidden comment listed with a hidden label (the record keeps it), and reads its edit trail
    public async Task WOM59_AC4_GivenHiddenEditedComment_WhenAuditorOpensThread_ThenListedAsHiddenWithTrail()
    {
        var x = await WoQa.SetupAsync(fx, "r5b-edt-aud");
        var aud = await R3bQa.UserAsync(fx, x, "AUD", "audview");
        var wo = await OrderAsync(fx, x);
        var id = await PostWoOkAsync(x.Admin, wo, "First wording");
        await WoQa.OkAsync(await EditAsync(fx, x.Org, x.Admin, id, "Second wording"), "edit");
        await WoQa.OkAsync(await HideAsync(fx, x.Org, x.Admin, id, "Duplicate of the step note"), "hide");

        var seen = Find(await WoThreadOkAsync(aud.Client, wo), id);

        Assert.NotNull(seen);
        Assert.True(IsHidden(seen!), "the auditor sees it labelled hidden");
        var items = Items(await R5aQa.OkNodeAsync(await RevisionsAsync(aud.Client, id), "auditor revisions"));
        // Gate 4 CSE-3 / F145 (disclosed edit, Developer authorised): the auditor reads the trail of a HIDDEN comment as rows (editor, time) without text
        Assert.Single(items);
        Assert.All(items, i => Assert.True(string.IsNullOrEmpty((string?)i["priorBody"]) && i["editedAt"] is not null));
    }
}
