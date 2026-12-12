using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Wrenchwell.Api.Infrastructure;
using Wrenchwell.Hosting;
using Wrenchwell.Modules.Identity;
using Wrenchwell.Modules.Notifications.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 Gate 4 security fixes, red first (QA). Contract: Runs/Run3/work/dev_scratch/briefs/G4_fix_contract.md (F143-F153, "Tests");
/// findings: Runs/Run3/work/dev_scratch/cse_report.md CSE-1 to CSE-11 (Where, Evidence, Scenario). CSE-7 (the signature seal in the
/// database, M044) belongs to the Database Engineer and is not here. Builds on WoQa, R3bQa, R4aQa, R4bQa, R5aQa, R5bQa, R6aQa, R6bQa,
/// R7aQa, RqQa and Tq (TriageQa). Synthetic data only; every test uses its own organization key.
///
/// Assumptions encoded (QA; the contract fixes the rule, not every JSON name - the Developer rules at Gate 4 if they differ):
/// G1. CSE-1: the order file view (GET /work-orders/{id}/attachments) and the comment attachment view carry "held" (bool) and
///     "previewable" (bool). Held means scan_status pending_scan or infected; a staff upload (scan_status not_scanned) is NOT held,
///     stays previewable and downloadable. The contract's words "true when not clean" are read this way, because taken literally they
///     would hold every staff upload (no scanner is configured; staff files are not_scanned). A held file's bytes answer 404 on every
///     route, exactly like a missing file.
/// G2. CSE-1 held state: anonymous photos come from the hold host (Files:AnonymousScanner=hold, Tq.HoldHost) and are stored
///     pending_scan; staff files are made held by a superuser statement on app.file_object.scan_status (triggers off), test set-up only.
/// G3. CSE-2: asserted through the limiter's own surface only. (a) IntakeLimitCache.ValuesAsync(kind, token, ct) - the R2a public
///     method - answers LinkKey "unresolved" for every token that does not resolve, so the window key is link:unresolved:...;
///     (b) the cache's entry count, read by reflection from a public "Count" property (the Developer's; no hook is added by QA): a miss
///     adds no entry, and a call refused by the per-address window adds none either. NOT asserted (no surface): that a refused call
///     runs no resolve_intake_link query, and the hard caps (intake.limiter_max_keys, default 20000) of the cache and the window table.
/// G4. CSE-3: hidden comment - revisions answer rows (version, editor, time) whose priorBody is null or empty for a caller without
///     comments.administer; the thread item of a hidden comment lists no attachments and carries "filesVisible" false for such a
///     caller; the download answers 404. The comments.comment.edited payload holds the SHA-256 (hex, any case) of the prior and the new
///     body and their lengths (a numeric property whose name contains "len", "char" or "size"), never the text.
/// G5. CSE-4: the second role at site B is a custom role (requests view/create/export, comments view/create/view_internal, locations
///     and assets view) added through POST /users/{id}/role-assignments; a request the caller may not see answers 404 on the detail
///     and on its comment thread; the caller's own request at B is read on the requester path (no internal comments).
/// G6. CSE-8: the PIN signer is an Operator and Driver user (badge issued while that is the only role) who then gets a custom role
///     with work_orders.view, execute and sign on all sites, and signs on a shared-device password session (sharedDevice true).
///     The badge counter is app.badge_token.failed_pin_attempts / locked_until; the threshold is app.tenant_configuration.lockout_threshold.
/// G7. CSE-9: the sender is run at the service level through the ContactMailJobs job (RunForOrganizationAsync(Guid, CancellationToken),
///     the R3a shape) from a service provider whose IContactMailer is a fake; "a failure on row k" is the fake throwing on its k-th send.
/// G8. CSE-10: an addendum occurredAt earlier than the order's last close answers 422 with a field error on "occurredAt" and the text
///     "An addendum is recorded after the close"; nothing is stored.
/// G9. CSE-11: addendum and correction request rows carry "valuesHidden" (bool); when true, oldValue/newValue (addendum) and
///     originalValue/requestedValue (correction request) are null and the values appear nowhere in the item.
/// </summary>
public sealed class Gate4SecurityFixTests(TestDatabase fx)
{
    private const string HeldMessage = "An addendum is recorded after the close";

    // ============================================================================ CSE-1 held files are never served (F143)

    [Fact] // CSE-1 / F143: anonymous photos held pending_scan, converted to a work order: the order lists them held and not previewable; download through the order 404; through the request route 404
    public async Task CSE_1_GivenHeldPhotosOnConvertedRequest_WhenOrderFilesListedAndDownloaded_ThenHeldNotPreviewableAnd404()
    {
        var x = await Tq.SetupAsync(fx, "g4-cse1-conv");
        await using var sink = new SmtpSink();
        var link = await Tq.OpenLinkAsync(x, sink);
        var (k, files) = await Tq.PublicRequestWithPhotosAsync(fx, x, sink, link, 2, "Grinding hand dryer by the west door");
        Assert.Equal(2, files.Length);
        Assert.Equal(2L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.file_object WHERE id = ANY(@f) AND scan_status = 'pending_scan'", ("f", files)));

        var wo = await Tq.ConvertOkAsync(x.Admin, k.Id, Tq.ConvertBody(x, assets: [x.W.PlainAsset], title: "Replace dryer bearing"));

        var items = (await R5aQa.AttachmentsAsync(x.Admin, wo)).Where(a => files.Contains(FileIdOf(a))).ToArray();
        Assert.Equal(2, items.Length); // the record stays complete: the photos are linked
        foreach (var a in items)
        {
            Assert.True((bool?)a["held"] == true, $"a pending_scan photo is shown held: {a.ToJsonString()}");
            Assert.True((bool?)a["previewable"] == false, $"a held photo is not previewable: {a.ToJsonString()}");
            var res = await R5aQa.ContentAsync(x.Admin, wo, WoQa.Id(a));
            Assert.True(res.StatusCode == HttpStatusCode.NotFound, $"download of a held photo through the work order: expected 404, got {(int)res.StatusCode}");
        }

        foreach (var att in await IdsAsync(x.Org, "SELECT id FROM app.request_attachment WHERE request_id = @r", k.Id))
        {
            Assert.Equal(HttpStatusCode.NotFound, (await x.Admin.GetAsync($"{RqQa.Requests}/{k.Id}/attachments/{att}")).StatusCode);
        }
    }

    [Fact] // CSE-1 / F143: a file held after upload is 404 on the order and on its follow-up (the link is copied, the bytes are not served); a staff upload (not_scanned) on the same order stays previewable and downloadable on both
    public async Task CSE_1_GivenHeldFileOnOrder_WhenFollowUpCreated_ThenHeldOnBothAnd404WhileStaffFileServed()
    {
        var x = await WoQa.SetupAsync(fx, "g4-cse1-fu");
        var (wo, _) = await WoQa.OrderInAsync(fx, x, "in_progress", WoQa.NewWo(x, type: x.TypeRoutinePm, description: "Seal leaking at drive end"));
        var heldFile = FileIdOf(await R5bQa.CreatedAsync(await R5aQa.AttachAsync(x.Admin, wo, Images.Jpeg(withExif: false), "held-pump.jpg", "image/jpeg"), "attach the file to hold"));
        var staffFile = FileIdOf(await R5bQa.CreatedAsync(await R5aQa.AttachAsync(x.Admin, wo, Images.Jpeg(withExif: false), "staff-pump.jpg", "image/jpeg"), "attach a staff file"));
        await HoldAsync(heldFile);

        await AssertHeldAndStaffAsync(x.Admin, wo, heldFile, staffFile, "parent order");

        await WoQa.OkAsync(await R6aQa.CompleteViaCloseoutAsync(x.Admin, wo), "complete (closeout)");
        var child = WoQa.Id(await R6bQa.FollowUpOkAsync(x.Admin, wo));

        await AssertHeldAndStaffAsync(x.Admin, child, heldFile, staffFile, "follow-up order");
    }

    [Fact] // CSE-1 / F143: a comment file that becomes held is 404 on the comment download route and is shown held in the thread (one place: FileService.ReadAsync)
    public async Task CSE_1_GivenHeldCommentFile_WhenDownloadedThroughCommentRoute_Then404AndShownHeld()
    {
        var x = await WoQa.SetupAsync(fx, "g4-cse1-cmt");
        var wo = await R5bQa.OrderAsync(fx, x);
        var file = await R5bQa.UploadOkAsync(x.Admin, "work_order", wo, Images.Jpeg(withExif: false), "panel.jpg", "image/jpeg");
        var comment = await R5bQa.PostWoOkAsync(x.Admin, wo, "Panel photo attached", attachmentIds: [file]);
        var att = (await IdsAsync(x.Org, "SELECT id FROM app.comment_attachment WHERE comment_id = @r", comment)).Single();
        var content = $"{R5bQa.Comments}/{comment}/attachments/{att}/content";
        Assert.Equal(HttpStatusCode.OK, (await x.Admin.GetAsync(content)).StatusCode); // control: a staff file (not_scanned) is served

        await HoldAsync(file);

        Assert.Equal(HttpStatusCode.NotFound, (await x.Admin.GetAsync(content)).StatusCode);
        var shown = R5bQa.Find(await R5bQa.WoThreadOkAsync(x.Admin, wo), comment)!;
        var a = AttachmentsOf(shown).Single();
        Assert.True((bool?)a["held"] == true, $"the held comment file is shown held: {a.ToJsonString()}");
        Assert.True((bool?)a["previewable"] != true, $"a held comment file is not previewable: {a.ToJsonString()}");
    }

    // ============================================================================ CSE-2 intake limiter (F144)

    [Fact] // CSE-2 / F144: every token that does not resolve shares one link key "unresolved" (window link:unresolved:...); a real link keeps its own key
    public async Task CSE_2_GivenUnknownTokens_WhenLimitValuesResolved_ThenAllShareTheUnresolvedLinkKey()
    {
        var x = await RqQa.SetupAsync(fx, "g4-cse2-key");
        await using var sink = new SmtpSink();
        var link = await RqQa.EnabledLinkAsync(x, sink);
        var cache = LimiterHost().Services.GetRequiredService<IntakeLimitCache>();

        var a = await cache.ValuesAsync(IntakeRouteKind.Link, RandomToken(), CancellationToken.None);
        var b = await cache.ValuesAsync(IntakeRouteKind.Link, RandomToken(), CancellationToken.None);
        var real = await cache.ValuesAsync(IntakeRouteKind.Link, link.Token, CancellationToken.None);

        Assert.Equal("unresolved", a.LinkKey);
        Assert.Equal(a.LinkKey, b.LinkKey);
        Assert.StartsWith("link:unresolved:", IntakeWindows.Key("link", a.LinkKey!, a.PerLink, TimeSpan.FromHours(1)), StringComparison.Ordinal);
        Assert.False(string.IsNullOrEmpty(real.LinkKey), "a real link has its own key");
        Assert.NotEqual(a.LinkKey, real.LinkKey);
    }

    [Fact] // CSE-2 / F144: unknown tokens are not cached; once the per-address window refuses (429) further calls add no cache entry either (the address is checked first)
    public async Task CSE_2_GivenUnknownTokensFromOneAddress_WhenWindowUsedUpAndRefused_ThenNoCacheEntryAdded()
    {
        var host = LimiterHost();
        var cache = host.Services.GetRequiredService<IntakeLimitCache>();
        var c = new ApiClient(host);
        c.Headers[R6.RemoteIpHeader] = RqQa.NextAddress();
        var start = CacheCount(cache);

        for (var i = 1; i <= 10; i++) // intake.per_ip_per_hour = 10 (platform value)
        {
            var res = await c.GetAsync($"{RqQa.Public}/intake/{RandomToken()}/form");
            Assert.True(res.StatusCode == HttpStatusCode.NotFound, $"call {i} with an unknown token: expected the neutral 404, got {(int)res.StatusCode}");
        }

        Assert.True(CacheCount(cache) <= start, $"misses are not cached: {start} entries before, {CacheCount(cache)} after ten unknown tokens");

        for (var i = 1; i <= 5; i++)
        {
            var res = await c.GetAsync($"{RqQa.Public}/intake/{RandomToken()}/form");
            Assert.True(res.StatusCode == HttpStatusCode.TooManyRequests, $"call {10 + i} from the address: expected 429, got {(int)res.StatusCode}");
        }

        Assert.True(CacheCount(cache) <= start, $"a refused call does no cache work: {start} entries before, {CacheCount(cache)} after");
    }

    // ============================================================================ CSE-3 hidden comments (F145)

    [Fact] // CSE-3 / F145: the files of a hidden comment are not listed and answer 404 for a planner and for the author (no comments.administer); the administrator still lists and downloads them
    public async Task CSE_3_GivenHiddenCommentWithFile_WhenNonAdministerReadsAndDownloads_ThenNotListedAnd404()
    {
        var x = await WoQa.SetupAsync(fx, "g4-cse3-files");
        var tec = await R3bQa.UserAsync(fx, x, "TEC", "g4c3tec", x.O.Org.SiteId);
        var pln = await R3bQa.UserAsync(fx, x, "PLN", "g4c3pln", x.O.Org.SiteId);
        var wo = await R5bQa.AssignedOrderAsync(fx, x, tec.Id);
        var file = await R5bQa.UploadOkAsync(tec.Client, "work_order", wo, Images.Jpeg(withExif: false), "panel.jpg", "image/jpeg");
        var id = await R5bQa.PostWoOkAsync(tec.Client, wo, "Panel photo with a phone number on the door", attachmentIds: [file]);
        var att = (await IdsAsync(x.Org, "SELECT id FROM app.comment_attachment WHERE comment_id = @r", id)).Single();
        var content = $"{R5bQa.Comments}/{id}/attachments/{att}/content";
        Assert.Equal(HttpStatusCode.OK, (await pln.Client.GetAsync(content)).StatusCode); // control before the hide

        await WoQa.OkAsync(await R5bQa.HideAsync(fx, x.Org, x.Admin, id, "Photo shows a private phone number"), "hide");

        foreach (var (who, c) in new[] { ("planner", pln.Client), ("author", tec.Client) })
        {
            var seen = R5bQa.Find(await R5bQa.WoThreadOkAsync(c, wo), id);
            Assert.NotNull(seen);
            Assert.Empty(AttachmentsOf(seen!));
            Assert.True((bool?)seen!["filesVisible"] == false, $"{who}: filesVisible false on a hidden comment: {seen.ToJsonString()}");
            Assert.DoesNotContain(file.ToString(), seen.ToJsonString(), StringComparison.OrdinalIgnoreCase);
            Assert.True((await c.GetAsync(content)).StatusCode == HttpStatusCode.NotFound, $"{who}: download of a hidden comment's file is 404");
        }

        var admin = R5bQa.Find(await R5bQa.WoThreadOkAsync(x.Admin, wo), id)!;
        Assert.Single(AttachmentsOf(admin));
        Assert.True((bool?)admin["filesVisible"] != false, "comments.administer lists the files of a hidden comment");
        Assert.Equal(HttpStatusCode.OK, (await x.Admin.GetAsync(content)).StatusCode);
    }

    [Fact] // CSE-3 / F145: an Auditor reads the revisions of a hidden comment as rows with editor and time but no text; the administrator reads the text; the auditor still reads the text of a comment that is not hidden (H7 unchanged)
    public async Task CSE_3_GivenHiddenEditedComment_WhenAuditorReadsRevisions_ThenRowsWithoutText()
    {
        var x = await WoQa.SetupAsync(fx, "g4-cse3-rev");
        var aud = await R3bQa.UserAsync(fx, x, "AUD", "g4c3aud");
        var wo = await R5bQa.OrderAsync(fx, x);
        var tag = Guid.NewGuid().ToString("N")[..8];
        var first = $"First wording {tag}";
        var hidden = await R5bQa.PostWoOkAsync(x.Admin, wo, first);
        await WoQa.OkAsync(await R5bQa.EditAsync(fx, x.Org, x.Admin, hidden, $"Second wording {tag}"), "edit");
        await WoQa.OkAsync(await R5bQa.HideAsync(fx, x.Org, x.Admin, hidden, "Wrong record"), "hide");
        var plainFirst = $"Plain first {tag}";
        var plain = await R5bQa.PostWoOkAsync(x.Admin, wo, plainFirst);
        await WoQa.OkAsync(await R5bQa.EditAsync(fx, x.Org, x.Admin, plain, $"Plain second {tag}"), "edit plain");

        var rows = R5aQa.Items(await R5aQa.OkNodeAsync(await R5bQa.RevisionsAsync(aud.Client, hidden), "auditor revisions of a hidden comment"));
        Assert.Single(rows);
        foreach (var r in rows)
        {
            Assert.True(string.IsNullOrEmpty((string?)r["priorBody"]) && string.IsNullOrEmpty((string?)r["body"]), $"no text for the auditor: {r.ToJsonString()}");
            Assert.True(r["editedAt"] is not null, "the row keeps the time");
            Assert.True(r["editedBy"] is not null || r["editedByName"] is not null, "the row keeps the editor");
            Assert.DoesNotContain(first, r.ToJsonString(), StringComparison.Ordinal);
        }

        var adminRows = R5aQa.Items(await R5aQa.OkNodeAsync(await R5bQa.RevisionsAsync(x.Admin, hidden), "administrator revisions"));
        Assert.Contains(adminRows, r => ((string?)r["priorBody"] ?? (string?)r["body"]) == first);
        var plainRows = R5aQa.Items(await R5aQa.OkNodeAsync(await R5bQa.RevisionsAsync(aud.Client, plain), "auditor revisions of a posted comment"));
        Assert.Contains(plainRows, r => ((string?)r["priorBody"] ?? (string?)r["body"]) == plainFirst);
    }

    [Fact] // CSE-3 / F145: the comments.comment.edited payload holds the SHA-256 (hex) and the length of the prior and the new body, never the text
    public async Task CSE_3_GivenEditedComment_WhenAuditPayloadRead_ThenHashesAndLengthsNoText()
    {
        var x = await WoQa.SetupAsync(fx, "g4-cse3-audit");
        var wo = await R5bQa.OrderAsync(fx, x);
        var prior = $"Prior text about the pump {Guid.NewGuid():N}";
        var next = $"New text, longer, about the bearing {Guid.NewGuid():N}";
        var id = await R5bQa.PostWoOkAsync(x.Admin, wo, prior);

        await WoQa.OkAsync(await R5bQa.EditAsync(fx, x.Org, x.Admin, id, next), "edit");

        Assert.Equal(1L, await R5bQa.AuditAsync(fx, x.Org, R5bQa.Edited, id));
        var text = await R5bQa.AuditTextAsync(fx, x.Org, R5bQa.Edited, id);
        Assert.DoesNotContain(prior, text, StringComparison.Ordinal);
        Assert.DoesNotContain(next, text, StringComparison.Ordinal);
        Assert.Contains(Sha256Hex(prior), text.ToLowerInvariant(), StringComparison.Ordinal);
        Assert.Contains(Sha256Hex(next), text.ToLowerInvariant(), StringComparison.Ordinal);
        var lengths = new List<double>();
        foreach (var column in new[] { "old_value", "new_value" })
        {
            var json = await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<string>(c,
                $"SELECT coalesce({column}::text, '{{}}') FROM audit.audit_event WHERE action = @a AND entity_id = @e", ("a", R5bQa.Edited), ("e", id)));
            CollectLengths(JsonNode.Parse(json), lengths);
        }

        Assert.Contains((double)prior.Length, lengths);
        Assert.Contains((double)next.Length, lengths);
    }

    // ============================================================================ CSE-4 sees all, per site (F146)

    [Fact] // CSE-4 / F146: a reviewer at site A who is an Operator-like requester at site B sees every request at A but only their own at B - list, detail, thread (no internal comments on their own) and CSV
    public async Task CSE_4_GivenReviewerAtAAndRequesterAtB_WhenListThreadAndCsvRead_ThenOnlyOwnAtB()
    {
        var x = await RqQa.SetupAsync(fx, "g4-cse4");
        var tag = "t-" + Guid.NewGuid().ToString("N")[..8]; // Developer edit (disclosed): an 8-character tag can parse as a reference code and turn the search into a code lookup
        var u = await R3bQa.UserAsync(fx, x.W, "SUP", "g4c4rev", x.Site);
        await AddRoleAsync(x.W, u, ["requests.view", "requests.create", "requests.export", "comments.view", "comments.create", "comments.view_internal", "locations.view", "assets.view"],
            [x.S.Site2]);

        var otherA = WoQa.Id(await RqQa.StaffCreateOkAsync(x.Admin, RqQa.StaffRequest(x, description: $"Other at A {tag}")));
        var otherB = WoQa.Id(await RqQa.StaffCreateOkAsync(x.Admin, RqQa.StaffRequest(x, site: x.S.Site2, location: x.S.Site2Room, description: $"Other at B {tag}")));
        var ownB = WoQa.Id(await RqQa.StaffCreateOkAsync(u.Client, RqQa.StaffRequest(x, site: x.S.Site2, location: x.S.Site2Room, description: $"Own at B {tag}")));
        var secretOther = $"Internal B note {tag}";
        var secretOwn = $"Internal own note {tag}";
        await Tq.CommentOkAsync(x.Admin, otherB, secretOther, "internal");
        await Tq.CommentOkAsync(x.Admin, ownB, secretOwn, "internal");

        // the list keeps every row at A and only the caller's own at B
        var ids = (await RqQa.ListItemsAsync(u.Client)).Select(WoQa.Id).ToList();
        Assert.Contains(otherA, ids);
        Assert.Contains(ownB, ids);
        Assert.DoesNotContain(otherB, ids);

        // detail and thread of another person's request at B: 404
        Assert.Equal(HttpStatusCode.NotFound, (await u.Client.GetAsync($"{RqQa.Requests}/{otherB}")).StatusCode);
        var otherThread = await R5bQa.ThreadAsync(u.Client, "request", otherB);
        Assert.True(otherThread.StatusCode == HttpStatusCode.NotFound, $"thread of another person's request at B: expected 404, got {(int)otherThread.StatusCode}");
        Assert.DoesNotContain(secretOther, await otherThread.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        // the caller's own request at B is read on the requester path: no internal comment
        var ownThread = await R5bQa.ThreadAsync(u.Client, "request", ownB);
        var ownText = await ownThread.Content.ReadAsStringAsync();
        Assert.True(ownThread.StatusCode == HttpStatusCode.OK, $"own thread: {(int)ownThread.StatusCode} {ownText}");
        Assert.DoesNotContain(secretOwn, ownText, StringComparison.Ordinal);

        // the CSV uses the same rule
        var sheet = await R7aQa.SheetAsync(await R7aQa.RequestExportAsync(u.Client, ("q", tag)), "request export by the two-site person");
        Assert.Contains($"Other at A {tag}", sheet.Text, StringComparison.Ordinal);
        Assert.Contains($"Own at B {tag}", sheet.Text, StringComparison.Ordinal);
        Assert.DoesNotContain($"Other at B {tag}", sheet.Text, StringComparison.Ordinal);

        // control: the administrator (all sites) sees all three
        var all = (await RqQa.ListItemsAsync(x.Admin)).Select(WoQa.Id).ToList();
        Assert.Contains(otherB, all);
    }

    // ============================================================================ CSE-5 execute at the order's site (F147)

    [Fact] // CSE-5 / F147: a technician (execute at site A) with only view at site B, assigned to an order at B, cannot record a step result or add a step photo there (403, nothing stored); at A the same person records
    public async Task CSE_5_GivenAssigneeWithoutExecuteAtSite_WhenRecordingStep_Then403AndNothingStored()
    {
        var x = await WoQa.SetupAsync(fx, "g4-cse5");
        var u = await R3bQa.UserAsync(fx, x, "TEC", "g4c5tec", x.O.Org.SiteId);
        await AddRoleAsync(x, u, ["work_orders.view", "assets.view", "locations.view"], [x.S.Site2]);
        var (t, _) = await R4aQa.PublishedAsync(x.Admin, R4aQa.Unique("G4 CSE-5 steps"), [R4aQa.Step("check", "Guard fitted"), R4aQa.Step("photo", "Nameplate photo", minCount: 1)]);
        var (far, _) = await WoQa.OrderInAsync(fx, x, "in_progress",
            R4aQa.With(WoQa.NewWo(x, title: "Depot compressor service", type: x.TypeRoutinePm, location: x.S.Site2Room, assets: [x.Site2Asset]), t));
        var (near, _) = await WoQa.OrderInAsync(fx, x, "in_progress", R4aQa.With(WoQa.NewWo(x, type: x.TypeRoutinePm), t));
        await R3bQa.AssignOkAsync(x.Admin, far, [u.Id], ack: true, reason: "QA cross-site assignment");
        await R3bQa.AssignOkAsync(x.Admin, near, [u.Id], ack: true, reason: "QA assignment");

        var farStep = await R4aQa.StepIdAsync(x.Admin, far, "Guard fitted");
        await WoQa.RefusedAsync(await R4aQa.RecordAsync(u.Client, far, farStep, "passed", rvFrom: x.Admin), HttpStatusCode.Forbidden, null, "record at a site without execute");
        Assert.Equal("pending", (await R4aQa.StepRowAsync(fx, x.Org, farStep)).Split('|')[0]);
        var farPhoto = await R4aQa.StepIdAsync(x.Admin, far, "Nameplate photo");
        var photo = await R4aQa.UploadPhotoAsync(u.Client, far, farPhoto, Images.Jpeg(withExif: false), "nameplate.jpg", "image/jpeg");
        Assert.True(photo.StatusCode == HttpStatusCode.Forbidden, $"step photo at a site without execute: expected 403, got {(int)photo.StatusCode}");
        Assert.Equal(0L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.work_order_attachment WHERE work_order_id = @w AND step_id IS NOT NULL", ("w", far)));
        Assert.Equal(0L, await R4aQa.StepAuditAsync(fx, x.Org, "checklists.step.recorded", far));

        var nearStep = await R4aQa.StepIdAsync(x.Admin, near, "Guard fitted");
        await R4aQa.RecordOkAsync(u.Client, near, nearStep, "passed"); // control: execute at the order's site
    }

    // ============================================================================ CSE-6 template writes on all sites (F148)

    [Fact] // CSE-6 / F148: a holder of the checklist permissions limited to one site gets 403 on template create, version save, publish, permit template create and work order template create; reads stay; the same permissions on all sites create
    public async Task CSE_6_GivenSiteLimitedChecklistRights_WhenWritingTemplates_Then403()
    {
        var x = await WoQa.SetupAsync(fx, "g4-cse6");
        string[] perms = ["checklists.view", "checklists.create", "checklists.edit", "checklists.approve", "checklists.administer"];
        var limited = await R7aQa.PermUserAsync(fx, x, "g4c6lim", perms, x.O.Org.SiteId);
        var everywhere = await R7aQa.PermUserAsync(fx, x, "g4c6all", perms);
        var (t, v) = await R4aQa.DraftAsync(x.Admin, R4aQa.Unique("G4 admin draft"), [R4aQa.Step("check", "Guard in place")]);

        await WoQa.RefusedAsync(await R4aQa.CreateTemplateAsync(limited.Client, R4aQa.NewTemplate(R4aQa.Unique("G4 site-limited template"))), HttpStatusCode.Forbidden, null,
            "site-limited template create");
        await WoQa.RefusedAsync(await R4aQa.PutVersionAsync(limited.Client, t, v, [R4aQa.Step("check", "Guard in place"), R4aQa.Step("check", "Hijacked step")], rvFrom: x.Admin),
            HttpStatusCode.Forbidden, null, "site-limited version save");
        await WoQa.RefusedAsync(await R4aQa.PublishAsync(limited.Client, t, v, rvFrom: x.Admin), HttpStatusCode.Forbidden, null, "site-limited publish");
        Assert.Equal("draft", await R4aQa.VersionStateAsync(fx, x.Org, v));
        await WoQa.RefusedAsync(await limited.Client.PostAsync(R4aQa.PermitTemplates, R4aQa.NewPermitTemplate(R4aQa.Unique("G4 hot work"))), HttpStatusCode.Forbidden, null,
            "site-limited permit template create");
        await WoQa.RefusedAsync(await limited.Client.PostAsync(R4aQa.WoTemplates, R4aQa.NewWoTemplate(x, R4aQa.Unique("G4 monthly pump check"))), HttpStatusCode.Forbidden, null,
            "site-limited work order template create");

        await WoQa.OkAsync(await limited.Client.GetAsync($"{R4aQa.Templates}/{t}"), "site-limited read"); // reads unchanged
        await R3.CreatedJsonAsync(await R4aQa.CreateTemplateAsync(everywhere.Client, R4aQa.NewTemplate(R4aQa.Unique("G4 all-sites template")))); // control
    }

    // ============================================================================ CSE-8 PIN signature path (F150)

    [Fact] // CSE-8 / F150 (and RR-11), review round 1 F164 (disclosed edit): a badge holder with work_orders.sign signs with the right PIN; wrong PINs in the signature path are counted per person (attempt_failed), never on a badge (none is presented), so the badge stays unlocked and the right PIN still signs
    public async Task CSE_8_GivenBadgeHolderWithSignRight_WhenWrongPinsReachLockoutThreshold_ThenNoBadgeLockedAndRightPinSigns() // review round 2 F169 (disclosed edit): renamed from ..._ThenBadgeLocked to match what it asserts; assertions unchanged (the lockout threshold, 5, stays below the F167 PIN suspension count, 10)
    {
        var s = await PinSignerAsync("g4-cse8-lock", throttleCount: 50);
        var threshold = (int)await fx.CountAsync(s.X.Org, "SELECT lockout_threshold::bigint FROM app.tenant_configuration");

        var sig = await R4bQa.SignedAsync(await R4bQa.SignStepAsync(s.Client, s.Step1, pin: PinOk), "right PIN on a shared device");
        Assert.Equal("pin", (string?)sig["authMethod"]);
        Assert.Equal("shared", (string?)sig["deviceClass"]);

        for (var i = 1; i <= threshold; i++)
        {
            await WoQa.RefusedAsync(await R4bQa.SignStepAsync(s.Client, s.Step2, pin: PinWrong), (HttpStatusCode)422, "signature_credential_invalid", $"wrong PIN {i} of {threshold}");
        }

        var badge = (await fx.AsAppAsync(s.X.Org, c => Sql.ScalarAsync<string>(c, """
            SELECT failed_pin_attempts::text || '|' || (locked_until IS NOT NULL AND locked_until > now())::text FROM app.badge_token WHERE user_id = @u AND revoked_at IS NULL
            """, ("u", s.User)))).Split('|');
        // Review round 1 F164 (disclosed edit, orchestrator contract G4_review_round1_contract.md): a wrong PIN counts only on the badge
        // that was PRESENTED; the signature path presents the person, not a badge code, so no badge is counted or locked (the person-level
        // attempt_failed count still throttles). Was: counter >= threshold, locked, badge status "locked", the right PIN refused 422/423
        // and no signature row. Now: counter 0, not locked, status "issued", and the right PIN signs.
        Assert.Equal("0", badge[0]);
        Assert.Equal("false", badge[1]);
        Assert.Equal("issued", (string?)(await R2.OkJsonAsync(await s.X.Admin.GetAsync($"/api/v1/users/{s.User}/badge")))["status"]);
        Assert.Equal(threshold, (int)await R4bQa.AuditAsync(fx, s.X.Org, R4bQa.AttemptFailed, s.Wo, s.User));

        await R4bQa.SignedAsync(await R4bQa.SignStepAsync(s.Client, s.Step2, pin: PinOk), "the right PIN still signs (no badge was locked)");
        Assert.Equal(1L, await R4bQa.SignatureRowsAsync(fx, s.X.Org, s.Step2));
    }

    [Fact] // CSE-8 / F150: parallel wrong PINs cannot pass the throttle (check and failure write serialized per user): at most the throttle count are refused as wrong, the rest 429; at most that many failures audited
    public async Task CSE_8_GivenParallelWrongPins_WhenSigning_ThenNeverMoreFailuresThanThrottle()
    {
        const int Throttle = 3;
        var s = await PinSignerAsync("g4-cse8-race", throttleCount: Throttle, throttleSeconds: 60);
        var clients = Enumerable.Range(0, 8).Select(_ => s.Client.Clone(fx.Api)).ToList();

        var results = await Task.WhenAll(clients.Select(c => R4bQa.SignStepAsync(c, s.Step2, pin: PinWrong)));

        var codes = results.Select(r => (int)r.StatusCode).ToList();
        Assert.All(codes, code => Assert.True(code is 422 or 429, $"every parallel attempt is refused as wrong (422) or throttled (429): {string.Join(",", codes)}"));
        Assert.True(codes.Count(code => code == 422) <= Throttle, $"at most {Throttle} wrong-PIN answers: {string.Join(",", codes)}");
        Assert.True(await R4bQa.AuditAsync(fx, s.X.Org, R4bQa.AttemptFailed, s.Wo, s.User) <= Throttle, "at most the throttle count of failures is recorded");
        Assert.Equal(0L, await R4bQa.SignatureRowsAsync(fx, s.X.Org, s.Step2));
    }

    [Fact] // CSE-8 / F150: the administrators' notice fires when the failures in the window are at or above the notice count (here the count is lowered below the failures already recorded; with "equal only" it never fires)
    public async Task CSE_8_GivenFailuresAboveNoticeCount_WhenAnotherFailure_ThenAdministratorsNotified()
    {
        var s = await PinSignerAsync("g4-cse8-notice", throttleCount: 50, noticeCount: 50);
        for (var i = 1; i <= 2; i++)
        {
            await WoQa.RefusedAsync(await R4bQa.SignStepAsync(s.Client, s.Step2, pin: PinWrong), (HttpStatusCode)422, "signature_credential_invalid", $"wrong PIN {i}");
        }

        Assert.Equal(0L, await R4bQa.NoticesToAsync(fx, s.X.Org, R4bQa.NoticeSignatureFailures, s.X.O.Org.AdminId));
        await fx.SuperExecWithoutTriggersAsync("UPDATE rules.rule_value SET value_number = 1 WHERE org_id = @o AND rule_key = @k", ("o", s.X.Org), ("k", R4bQa.KeyNoticeCount));

        await WoQa.RefusedAsync(await R4bQa.SignStepAsync(s.Client, s.Step2, pin: PinWrong), (HttpStatusCode)422, "signature_credential_invalid", "wrong PIN 3 (count now above the notice count)");

        Assert.True(await R4bQa.NoticesToAsync(fx, s.X.Org, R4bQa.NoticeSignatureFailures, s.X.O.Org.AdminId) >= 1, "the notice fires at or above the threshold");
    }

    // ============================================================================ CSE-9 contact mail, one unit per row (F151)

    [Fact] // CSE-9 / F151: the sender fails on the third row: the two rows sent before it keep sent_at and their audit, and the confirmation links already mailed work; no audit-chain lock is held while a mail is sent
    public async Task CSE_9_GivenFailureOnThirdRow_WhenSenderRuns_ThenEarlierRowsStaySentAndTokensValid()
    {
        var x = await Tq.SetupAsync(fx, "g4-cse9");
        await using var sink = new SmtpSink();
        var link = await Tq.OpenLinkAsync(x, sink);
        var ids = new List<Guid>();
        for (var i = 0; i < 3; i++) ids.Add((await Tq.PublicRequestAsync(fx, x, sink, link, description: $"Flickering light {i} in corridor", confirm: false)).Id);
        var rows = ids.ToArray();
        Assert.Equal(3L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.contact_mail_outbox WHERE request_id = ANY(@r) AND kind = 'confirm' AND sent_at IS NULL", ("r", rows)));
        await Tq.MakeContactMailDueAsync(fx, x.Org);

        var mailer = new FlakyMailer(fx, x.Org, failAt: 3);
        await RunContactMailWithAsync(mailer, x.Org);

        Assert.Equal(2, mailer.Sent.Count);
        Assert.Equal(2L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.contact_mail_outbox WHERE request_id = ANY(@r) AND kind = 'confirm' AND sent_at IS NOT NULL", ("r", rows)));
        Assert.Equal(2L, await fx.CountAsync(x.Org, """
            SELECT count(*) FROM audit.audit_event WHERE action = 'requests.contactmail.sent' AND (new_value->>'request_id')::uuid = ANY(@r)
            """, ("r", rows)));
        Assert.True(mailer.ChainLockedDuringSecondSend == false, "the organization's audit chain head is not locked while a mail is sent (it was checked during the second send)");
        foreach (var mail in mailer.Sent)
        {
            var token = RqQa.ConfirmTokenIn(mail.Body);
            Assert.True(token is not null, "the sent mail carries the confirmation link");
            await WoQa.OkAsync(await RqQa.ConfirmAsync(RqQa.PublicClient(fx), token!), "the mailed confirmation link works (its token hash was kept)");
        }
    }

    // ============================================================================ CSE-10 addendum time after the close (F152)

    [Fact] // CSE-10 / F152: an addendum dated before the order's last close (or before it existed) is 422 on occurredAt with the words, nothing stored; after the close (and now) it is recorded; the future stays refused
    public async Task CSE_10_GivenOccurredBeforeLastClose_WhenAddendumAdded_Then422AndNothingStored()
    {
        var c = await R6bQa.ClosedAsync(fx, "g4-cse10");
        var x = c.X;
        await R6bQa.BackdateCloseAsync(fx, c.Wo, 1);
        var lastClosed = await LastClosedAsync(x.Org, c.Wo);
        var before = await R6bQa.AddendumRowsAsync(fx, x.Org, c.Wo);

        foreach (var (what, at) in new[] { ("an hour before the close", lastClosed.AddHours(-1)), ("before the order existed", lastClosed.AddDays(-30)) })
        {
            var res = await R6bQa.AddAddendumAsync(x.Admin, c.Wo, WithOccurred(R6bQa.Addendum(), at));
            var text = await res.Content.ReadAsStringAsync();
            await WoQa.FieldErrorAsync(res, "occurredAt", $"addendum dated {what}");
            Assert.Contains(HeldMessage, text, StringComparison.Ordinal);
        }

        Assert.Equal(before, await R6bQa.AddendumRowsAsync(fx, x.Org, c.Wo));
        await WoQa.FieldErrorAsync(await R6bQa.AddAddendumAsync(x.Admin, c.Wo, WithOccurred(R6bQa.Addendum(), DateTimeOffset.UtcNow.AddDays(1))), "occurredAt", "addendum dated tomorrow");

        await R6bQa.AddAddendumOkAsync(x.Admin, c.Wo, WithOccurred(R6bQa.Addendum(), lastClosed.AddHours(1))); // after the close, in the past
        await R6bQa.AddAddendumOkAsync(x.Admin, c.Wo, R6bQa.Addendum(body: "Belt part number corrected")); // no time: now
        Assert.Equal(before + 2, await R6bQa.AddendumRowsAsync(fx, x.Org, c.Wo));
    }

    // ============================================================================ CSE-11 estimated cost hidden (F153)

    [Fact] // CSE-11 / F153: a field addendum and a correction request on estimatedCost hide the old and new values from a person without work_orders.view_costs (valuesHidden true); the administrator sees them (valuesHidden false)
    public async Task CSE_11_GivenEstimatedCostAddendumAndRequest_WhenReadWithoutViewCosts_ThenValuesHidden()
    {
        var c = await R6bQa.ClosedAsync(fx, "g4-cse11");
        var x = c.X;
        const string NewCost = "1234.50";
        const string AskedCost = "999.75";
        var added = await R6bQa.AddAddendumOkAsync(x.Admin, c.Wo, R6bQa.Addendum(reason: "Estimate was keyed wrong", targetKind: "field", fieldName: "estimatedCost", newValue: NewCost, body: null));
        var addendum = WoQa.Id(added);
        var asked = await R5bQa.CreatedAsync(await R4aQa.WithOpAsync(c.Tec.Client, Guid.CreateVersion7().ToString(), () => c.Tec.Client.PostAsync($"{WoQa.Base}/{c.Wo}/correction-requests",
            new { targetKind = "field", targetId = (Guid?)null, fieldName = "estimatedCost", reason = "The estimate on the record looks wrong", requestedValue = AskedCost })), "correction request on estimatedCost");
        var request = WoQa.Id(asked);

        // the technician (work_orders.view, no view_costs)
        var a = (await R6bQa.AddendaAsync(c.Tec.Client, c.Wo)).Single(i => WoQa.Id(i) == addendum);
        Assert.True((bool?)a["valuesHidden"] == true, $"addendum valuesHidden for a person without view_costs: {a.ToJsonString()}");
        Assert.Null((string?)a["newValue"]);
        Assert.Null((string?)a["oldValue"]);
        Assert.DoesNotContain("1234.5", a.ToJsonString(), StringComparison.Ordinal);
        var r = (await R6bQa.CorrectionRequestsAsync(c.Tec.Client, c.Wo)).Single(i => WoQa.Id(i) == request);
        Assert.True((bool?)r["valuesHidden"] == true, $"correction request valuesHidden for a person without view_costs: {r.ToJsonString()}");
        Assert.Null((string?)r["requestedValue"]);
        Assert.Null((string?)r["originalValue"]);
        Assert.DoesNotContain(AskedCost, r.ToJsonString(), StringComparison.Ordinal);

        // the administrator (view_costs)
        var aa = (await R6bQa.AddendaAsync(x.Admin, c.Wo)).Single(i => WoQa.Id(i) == addendum);
        Assert.True((bool?)aa["valuesHidden"] == false, $"addendum valuesHidden false with view_costs: {aa.ToJsonString()}");
        Assert.False(string.IsNullOrEmpty((string?)aa["newValue"]), "view_costs holders read the new value");
        var ar = (await R6bQa.CorrectionRequestsAsync(x.Admin, c.Wo)).Single(i => WoQa.Id(i) == request);
        Assert.True((bool?)ar["valuesHidden"] == false, $"correction request valuesHidden false with view_costs: {ar.ToJsonString()}");
        Assert.Equal(AskedCost, (string?)ar["requestedValue"]);
    }

    // ============================================================================ helpers

    private const string PinOk = "2580";
    private const string PinWrong = "1357";
    private const string Sig1 = "Operator sign-off";
    private const string Sig2 = "Operator second sign-off";

    private static Guid FileIdOf(JsonObject a) => Guid.Parse((string)a["fileId"]!);

    private static JsonObject[] AttachmentsOf(JsonObject comment) =>
        comment["attachments"] is JsonArray arr ? [.. arr.Where(n => n is not null).Select(n => n!.AsObject())] : [];

    private async Task<Guid[]> IdsAsync(Guid org, string sql, Guid r) =>
        [.. (await fx.AsAppAsync(org, c => Sql.RowsAsync(c, sql, ("r", r)))).Select(Guid.Parse)];

    /// <summary>G2: test set-up only - the file's scan status becomes pending_scan (superuser, triggers off).</summary>
    private Task<int> HoldAsync(Guid file) =>
        fx.SuperExecWithoutTriggersAsync("UPDATE app.file_object SET scan_status = 'pending_scan' WHERE id = @f", ("f", file));

    private static async Task AssertHeldAndStaffAsync(ApiClient c, Guid wo, Guid heldFile, Guid staffFile, string where)
    {
        var items = await R5aQa.AttachmentsAsync(c, wo);
        var held = items.Single(a => FileIdOf(a) == heldFile);
        Assert.True((bool?)held["held"] == true, $"{where}: the held file is shown held: {held.ToJsonString()}");
        Assert.True((bool?)held["previewable"] == false, $"{where}: the held file is not previewable: {held.ToJsonString()}");
        var res = await R5aQa.ContentAsync(c, wo, WoQa.Id(held));
        Assert.True(res.StatusCode == HttpStatusCode.NotFound, $"{where}: download of the held file: expected 404, got {(int)res.StatusCode}");

        var staff = items.Single(a => FileIdOf(a) == staffFile);
        Assert.True((bool?)staff["held"] == false, $"{where}: a staff upload (not_scanned) is not held: {staff.ToJsonString()}");
        Assert.True((bool?)staff["previewable"] == true, $"{where}: a staff JPEG stays previewable: {staff.ToJsonString()}");
        var ok = await R5aQa.ContentAsync(c, wo, WoQa.Id(staff));
        Assert.True(ok.StatusCode == HttpStatusCode.OK, $"{where}: download of the staff file: expected 200, got {(int)ok.StatusCode}");
    }

    /// <summary>A custom role holding exactly <paramref name="permissions"/>, added to the user on <paramref name="sites"/> (POST /users/{id}/role-assignments).</summary>
    private static async Task AddRoleAsync(WoQa.Ctx x, R3bQa.U u, string[] permissions, Guid[] sites)
    {
        var role = WoQa.Id(await Rb.CreatedAsync(await x.Admin.PostAsync("/api/v1/roles",
            new { name = $"QA G4 {Guid.NewGuid():N}"[..28], description = "Gate 4 QA role", sessionTimeoutOverrideMinutes = (int?)null, permissions, rowVersion = (int?)null }), "create role"));
        await R2.OkJsonAsync(await x.Admin.PostAsync($"/api/v1/users/{u.Id}/role-assignments",
            new { roleId = role, allSites = sites.Length == 0, siteIds = sites.Length == 0 ? null : sites, reason = "Gate 4 QA second role" }));
    }

    private static string Sha256Hex(string s) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(s)));

    private static void CollectLengths(JsonNode? node, List<double> into)
    {
        if (node is JsonObject o)
        {
            foreach (var (name, value) in o)
            {
                var n = name.ToLowerInvariant();
                if ((n.Contains("len", StringComparison.Ordinal) || n.Contains("char", StringComparison.Ordinal) || n.Contains("size", StringComparison.Ordinal))
                    && value is JsonValue v && v.TryGetValue<double>(out var d))
                {
                    into.Add(d);
                }

                CollectLengths(value, into);
            }
        }
        else if (node is JsonArray a)
        {
            foreach (var item in a) CollectLengths(item, into);
        }
    }

    private static Dictionary<string, object?> WithOccurred(Dictionary<string, object?> body, DateTimeOffset at)
    {
        body["occurredAt"] = at;
        return body;
    }

    private async Task<DateTimeOffset> LastClosedAsync(Guid org, Guid wo)
    {
        var at = await fx.AsAppAsync(org, c => Sql.ScalarAsync<DateTime>(c, "SELECT last_closed_at FROM app.work_order WHERE id = @w", ("w", wo)));
        return new DateTimeOffset(DateTime.SpecifyKind(at, DateTimeKind.Utc));
    }

    // ---------------------------------------------------------------------------------------- CSE-2 host and surface (G3)

    private static readonly object HostGate = new();
    private static WebApplicationFactory<Program>? _limiterHost;

    /// <summary>An API host of its own (its own limiter singletons) that takes the client address from the R6 header.</summary>
    private WebApplicationFactory<Program> LimiterHost()
    {
        lock (HostGate)
        {
            _ = fx.Api;
            return _limiterHost ??= fx.Api.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddSingleton<IStartupFilter, AddressFilter>()));
        }
    }

    private sealed class AddressFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (ctx, n) =>
            {
                if (ctx.Request.Headers.TryGetValue(R6.RemoteIpHeader, out var v) && IPAddress.TryParse(v.ToString(), out var ip)) ctx.Connection.RemoteIpAddress = ip;
                await n(ctx);
            });
            next(app);
        };
    }

    private static string RandomToken() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(24)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>G3: the cache's entry count through its public "Count" property (reflection, so this file compiles whatever the Developer names it).</summary>
    private static int CacheCount(IntakeLimitCache cache)
    {
        var p = typeof(IntakeLimitCache).GetProperty("Count", BindingFlags.Public | BindingFlags.Instance);
        Assert.True(p is not null, "IntakeLimitCache exposes no entry count (public int Count): misses-not-cached cannot be checked");
        return (int)p!.GetValue(cache)!;
    }

    // ---------------------------------------------------------------------------------------- CSE-8 PIN signer (G6)

    private sealed record PinSigner(WoQa.Ctx X, Guid User, ApiClient Client, Guid Wo, Guid Step1, Guid Step2);

    private async Task<PinSigner> PinSignerAsync(string key, int throttleCount, int throttleSeconds = 60, int noticeCount = 50)
    {
        var x = await WoQa.SetupAsync(fx, key);
        await R4bQa.SignatureRulesAsync(fx, x, throttleCount: throttleCount, throttleSeconds: throttleSeconds, noticeCount: noticeCount);
        var email = $"g4pin.{Guid.NewGuid():N}"[..22] + $"@{x.O.Org.Code}.test";
        var user = await fx.OperatorAsync(x.Org, "Opal Operator " + Guid.NewGuid().ToString("N")[..4], email);
        await fx.PasswordAsync(x.Org, user);
        await R5Labels.IssueBadgeAsync(x.Admin, user, PinOk); // issued while the Operator and Driver role is the only one (PLT-53 AC7)
        var role = WoQa.Id(await Rb.CreatedAsync(await x.Admin.PostAsync("/api/v1/roles", new
        {
            name = $"QA G4 signer {Guid.NewGuid():N}"[..28], description = "Gate 4 QA PIN signer", sessionTimeoutOverrideMinutes = (int?)null,
            permissions = new[] { "work_orders.view", "work_orders.execute", "work_orders.sign", "checklists.view" }, rowVersion = (int?)null,
        }), "create signer role"));
        await R2.OkJsonAsync(await x.Admin.PostAsync($"/api/v1/users/{user}/role-assignments", new { roleId = role, allSites = true, siteIds = (Guid[]?)null, reason = "Gate 4 QA signer" }));
        var client = await SharedSessionAsync(x, email);

        var (t, _) = await R4bQa.TemplateAsync(x, "G4 PIN sign-off",
            [R4aQa.Step("check", "Guard refitted"), R4aQa.Step("signature", Sig1, meaning: "Completed"), R4aQa.Step("signature", Sig2, meaning: "Completed")]);
        var wo = await R4bQa.AssignedOrderAsync(fx, x, t, user);
        await WoQa.OkAsync(await R4bQa.StartAsync(x.Admin, wo), "start");
        return new PinSigner(x, user, client, wo, await R4aQa.StepIdAsync(x.Admin, wo, Sig1), await R4aQa.StepIdAsync(x.Admin, wo, Sig2));
    }

    /// <summary>A password sign-in declared on a shared device (D5), through the first MFA enrolment.</summary>
    private async Task<ApiClient> SharedSessionAsync(WoQa.Ctx x, string email)
    {
        var c = new ApiClient(fx.Api);
        var body = await R2.OkJsonAsync(await c.PostAsync("/api/v1/auth/sign-in", R4bQa.SignInBody(x, email, fx.Password, shared: true)));
        Assert.Equal("mfa_enrolment_required", (string?)body["status"]);
        var ticket = (string)body["ticket"]!;
        var start = await R2.OkJsonAsync(await c.PostAsync("/api/v1/auth/mfa/enrol/start", new { ticket }));
        var secret = Base32.Decode(((string)start["manualKey"]!).Replace(" ", string.Empty, StringComparison.Ordinal));
        var stepMs = Totp.StepSeconds * 1000L;
        var into = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() % stepMs;
        if (into > stepMs - 4000) await Task.Delay(TimeSpan.FromMilliseconds(stepMs - into + 500));
        var confirm = await R2.OkJsonAsync(await c.PostAsync("/api/v1/auth/mfa/enrol/confirm",
            new { ticket, enrolmentId = (string)start["enrolmentId"]!, code = Totp.Code(secret, Totp.StepAt(DateTimeOffset.UtcNow)) }));
        Assert.True((bool)confirm["signedIn"]!);
        return c;
    }

    // ---------------------------------------------------------------------------------------- CSE-9 sender with a fake mailer (G7)

    private static async Task RunContactMailWithAsync(IContactMailer mailer, Guid org)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        var problems = services.AddWrenchwell(TestEnvironment.Configuration(), "wrenchwell-tests-g4-cse9");
        Assert.True(problems.Count == 0, "Missing settings: " + string.Join(", ", problems));
        services.AddSingleton(mailer);
        await using var sp = services.BuildServiceProvider();
        var type = typeof(ContactMailJobs);
        var run = type.GetMethod("RunForOrganizationAsync", BindingFlags.Public | BindingFlags.Instance, [typeof(Guid), typeof(CancellationToken)]);
        Assert.True(run is not null, "ContactMailJobs.RunForOrganizationAsync(Guid, CancellationToken) (the R3a job shape) is missing");
        await using var scope = sp.CreateAsyncScope();
        var job = scope.ServiceProvider.GetService(type) ?? ActivatorUtilities.CreateInstance(scope.ServiceProvider, type);
        await (Task)run!.Invoke(job, [org, CancellationToken.None])!;
    }

    /// <summary>Sends every mail except the <paramref name="failAt"/>-th, which throws; during the second send it checks whether the audit chain head is locked.</summary>
    private sealed class FlakyMailer(TestDatabase fx, Guid org, int failAt) : IContactMailer
    {
        private int _calls;

        public List<ContactMail> Sent { get; } = [];

        public bool? ChainLockedDuringSecondSend { get; private set; }

        public async Task<string> SendAsync(ContactMail mail, CancellationToken ct = default)
        {
            var n = Interlocked.Increment(ref _calls);
            if (n == 2) ChainLockedDuringSecondSend = await ChainLockedAsync();
            if (n == failAt) throw new InvalidOperationException("QA: the send of this row failed");
            lock (Sent) Sent.Add(mail);
            return "sent";
        }

        private async Task<bool> ChainLockedAsync()
        {
            await using var c = await fx.OpenAsync(DbRole.Super);
            await using var tx = await c.BeginTransactionAsync();
            try
            {
                await Sql.ExecAsync(c, "SELECT 1 FROM audit.audit_chain_head WHERE org_id = @o FOR UPDATE NOWAIT", ("o", org));
                return false;
            }
            catch (PostgresException e) when (e.SqlState == "55P03")
            {
                return true;
            }
            finally
            {
                await tx.RollbackAsync();
            }
        }
    }
}
