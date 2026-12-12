using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run5;

namespace Wrenchwell.Tests.Integration.Run8;

/// <summary>
/// Run 8 R2 review fix round 3 (QA Engineer, tests first, RED): the server halves of verify_48f3a92.md findings 8
/// (stuck cursor over a full page) and 10 (duplicate opId in one intake batch), and verify_74739ad.md finding 1
/// (the device secret can be re-issued to its own device). Contracts FIXED by the Developer for this round:
///   B1 (#8):  the changes page size becomes rule data - set name "mobile.sync", key "page_size" (number, clamped
///             2..500, default 500), drafted/approved through the existing rules workflow. Paging with successive
///             cursors delivers EVERY scoped row even when more than a page's worth share one updated_at second
///             (true keyset (updated_at, id)); the 2-minute overlap re-delivers recent rows ONCE on the next pull
///             with the SAME rowVersion; an empty page keeps the cursor usable.
///   B2 (#10): one intake batch carrying the SAME opId twice answers 2xx and stores exactly ONE
///             sync_quarantine_item row; an exact retry of a whole already-held batch answers 2xx with no new rows.
///   B3 (74739ad #1): a second register for the SAME install with body {device, missingSecret: true} and a FRESH
///             operationId answers 200 with a NEW secret (the old intake credential dies, the new one works); a
///             second register WITHOUT missingSecret still returns no secret; the reissue is audited as
///             mobile.device.updated with "reissued": true in the payload (K8-77 rename).
/// Red reason today: the page size is a constant 500 and the keyset tie-break is subsumed by the overlap branch
/// (MobileSyncService.cs); the intake de-duplicates against the database only (MobileQuarantineService.cs, unique
/// violation -> 500); RegisterAsync issues the secret only while SecretIssuedAt is null (DeviceRegistryService.cs).
/// </summary>
public sealed class ReviewFix3Tests(TestDatabase fx)
{
    private sealed record Tech(WoQa.Ctx X, R8.MobileUser U, R3bQa.U Web, R8.MobileSession S);

    private async Task<Tech> TechAsync(string key, string who = "tec", string role = "TEC")
    {
        var x = await WoQa.SetupAsync(fx, key);
        var u = await R8.EnrolledUserAsync(fx, x.Org, x.O.Org.Code, who, WoQa.Roles(role));
        var web = new R3bQa.U(u.Id, u.Web, "Mo Bile " + who, u.Email);
        var s = await R8.MobileSignInAsync(fx, x.O.Org.Code, u);
        return new Tech(x, u, web, s);
    }

    /// <summary>B1: sets mobile.sync page_size through the rules workflow (SetMinVersionAsync pattern; number value).</summary>
    private async Task SetSyncPageSizeAsync(ApprovalOrg o, int pageSize)
    {
        var admin = await fx.AdminAsync(o);
        var res = await admin.PostAsync("/api/v1/rules/drafts", new
        {
            name = "mobile.sync",
            effectiveFrom = DateOnly.FromDateTime(DateTime.UtcNow.Date).ToString("yyyy-MM-dd"),
            sourceCitation = "QA review fix 3: cursor paging probe",
            values = new[] { new { key = "page_size", number = pageSize } },
        });
        var draft = await ApiClient.JsonAsync(res);
        Assert.True((int)res.StatusCode < 300, $"draft the sync page-size rule ({(int)res.StatusCode}: {draft.ToJsonString()})");
        var versionId = (string?)draft["id"] ?? (string?)draft["versionId"];
        Assert.False(string.IsNullOrEmpty(versionId), "the draft answer carries its version id");
        var admin2 = await fx.Admin2Async(o);
        var approve = await admin2.PostAsync($"/api/v1/rules/versions/{versionId}/approve", new { reason = "QA approve" });
        Assert.True((int)approve.StatusCode < 300, $"approve the sync page-size rule ({(int)approve.StatusCode})");
    }

    private async Task<(JsonArray Items, string? Cursor, HttpStatusCode Status)> ChangesPageAsync(Tech t, string? cursor)
    {
        var url = "/api/v1/mobile/sync/changes?collection=work_order"
            + (cursor is null ? string.Empty : "&cursor=" + Uri.EscapeDataString(cursor));
        var res = await R8.BearerAsync(fx, t.S.AccessToken, HttpMethod.Get, url);
        if (res.StatusCode != HttpStatusCode.OK) return (new JsonArray(), null, res.StatusCode);
        var body = await R8.JsonAsync(res);
        return (body["items"]!.AsArray(), (string?)body["cursor"], res.StatusCode);
    }

    [Fact] // verify_48f3a92 #8: more rows than one page inside ONE second all reach the device; overlap stays idempotent
    public async Task B1_GivenTwelveOrdersInOneSecondAndPageSizeFive_WhenPaged_ThenAllDeliveredNoStuckCursor()
    {
        var t = await TechAsync("r8-f3-cur");
        await SetSyncPageSizeAsync(t.X.O, 5);

        var ids = new List<Guid>();
        for (var i = 0; i < 12; i++)
        {
            ids.Add(await R5aQa.InProgressAsync(fx, t.X, t.Web, title: $"Cursor probe r8-f3-cur {i:D2}"));
        }

        // every row lands in the SAME second, 30 s ago: the keyset tie-break (updated_at, id) is the only way forward
        await fx.SuperExecAsync(
            "SET session_replication_role = replica; UPDATE app.work_order SET updated_at = date_trunc('second', now()) - interval '30 seconds' WHERE title LIKE 'Cursor probe r8-f3-cur %'; SET session_replication_role = DEFAULT" /* Developer mechanics: tg_bump_row_version FORCES updated_at = now(), so a time shift must bypass triggers on the super connection */);

        var seenVersion = new Dictionary<string, int>();
        var previousPage = new List<string>();
        string? cursor = null;
        for (var page = 0; page < 20; page++)
        {
            var (items, next, status) = await ChangesPageAsync(t, cursor);
            Assert.Equal(HttpStatusCode.OK, status);
            var pageIds = items.Select(i => (string)i!["id"]!).ToList();
            Assert.Equal(pageIds.Count, pageIds.Distinct().Count()); // never the same row twice in one page
            foreach (var item in items)
            {
                var id = (string)item!["id"]!;
                var rv = (int)item["rowVersion"]!;
                if (seenVersion.TryGetValue(id, out var prior)) Assert.Equal(prior, rv); // overlap = SAME rowVersion
                seenVersion[id] = rv;
            }

            if (previousPage.Count > 0 && pageIds.Count > 0)
            {
                // RED today: the tie-break branch is subsumed, so page 2 repeats page 1 with the same cursor forever
                Assert.False(pageIds.SequenceEqual(previousPage), "each page advances strictly - a repeated page is the stuck cursor");
            }

            previousPage = pageIds;
            cursor = next;
            if (pageIds.Count < 5) break; // the final short page
        }

        foreach (var id in ids) Assert.Contains(id.ToString(), seenVersion.Keys);

        // the NEXT pull after the short page re-delivers the recent rows ONCE each, with the SAME rowVersion (2-min overlap)
        var (again, cursorAfter, againStatus) = await ChangesPageAsync(t, cursor);
        Assert.Equal(HttpStatusCode.OK, againStatus);
        var againIds = again.Select(i => (string)i!["id"]!).ToList();
        Assert.Equal(againIds.Count, againIds.Distinct().Count());
        Assert.True(againIds.Count >= 1, "rows changed 30 s ago are inside the 2-minute overlap of a fresh pull");
        foreach (var item in again) Assert.Equal(seenVersion[(string)item!["id"]!], (int)item["rowVersion"]!);

        // an EMPTY page keeps the cursor usable: age every row out of the overlap, pull empty, then progress again
        await fx.SuperExecAsync(
            "SET session_replication_role = replica; UPDATE app.work_order SET updated_at = now() - interval '10 minutes' WHERE title LIKE 'Cursor probe r8-f3-cur %'; SET session_replication_role = DEFAULT");
        var (empty, cursorEmpty, emptyStatus) = await ChangesPageAsync(t, cursorAfter);
        Assert.Equal(HttpStatusCode.OK, emptyStatus); // never a 422 on the device's own stored cursor
        Assert.Empty(empty);
        Assert.False(string.IsNullOrEmpty(cursorEmpty), "an empty page still answers a usable cursor");

        await fx.SuperExecAsync(
            "UPDATE app.work_order SET updated_at = now(), row_version = row_version + 1 WHERE id = @i", ("i", ids[0]));
        var (progressed, _, progressedStatus) = await ChangesPageAsync(t, cursorEmpty);
        Assert.Equal(HttpStatusCode.OK, progressedStatus);
        Assert.Contains(progressed, i => (string?)i!["id"] == ids[0].ToString()); // the cursor still progresses later
    }

    [Fact] // verify_48f3a92 #10: a duplicate opId inside ONE batch, and an exact whole-batch retry, are both idempotent
    public async Task B2_GivenSameOpIdTwiceInOneBatch_WhenDelivered_Then2xxAndExactlyOneHeldRow()
    {
        var t = await TechAsync("r8-f3-dup");
        var wo = await R5aQa.InProgressAsync(fx, t.X, t.Web, title: "Duplicate opId probe order");
        await R8.DeactivateAsync(fx, t.X.O, t.U.Id, "QA review fix 3 B2"); // the envelopes are held, not applied
        var op = Guid.CreateVersion7();
        var envelope = R8.Envelope(op, "time_entry", "POST", $"/api/v1/work-orders/{wo}/time",
            new { id = op, hours = 1.0m, note = "Duplicate opId probe" });

        var res = await R8.QuarantineIntakeAsync(fx, t.S.DeviceId, t.S.DeviceSecret, envelope, envelope);
        // RED today: `known` is built from the database only, so the in-batch twin trips
        // uq_sync_quarantine_item_operation and the whole batch answers 500 - the device resends forever
        Assert.True(res.IsSuccessStatusCode, $"a batch with an in-batch duplicate is accepted ({(int)res.StatusCode}: {await res.Content.ReadAsStringAsync()})");
        Assert.Equal(1L, await fx.AsAppAsync(t.X.Org, c => Sql.ScalarAsync<long>(c,
            "SELECT count(*) FROM app.sync_quarantine_item WHERE client_operation_id = @o", ("o", op.ToString())))); // Developer mechanics: text column, string param

        var retry = await R8.QuarantineIntakeAsync(fx, t.S.DeviceId, t.S.DeviceSecret, envelope, envelope);
        Assert.True(retry.IsSuccessStatusCode, $"an exact retry of the already-held batch is a no-op ({(int)retry.StatusCode})");
        Assert.Equal(1L, await fx.AsAppAsync(t.X.Org, c => Sql.ScalarAsync<long>(c,
            "SELECT count(*) FROM app.sync_quarantine_item WHERE client_operation_id = @o", ("o", op.ToString())))); // Developer mechanics: text column, string param
    }

    [Fact] // verify_74739ad #1: a lost registration answer is recoverable - the device's OWN install can ask for a re-issue
    public async Task B3_GivenLostSecret_WhenReregisteredWithMissingSecret_ThenNewSecretOldOneDeadAndAudited()
    {
        var t = await TechAsync("r8-f3-sec");
        var secret1 = t.S.DeviceSecret;
        Assert.False(string.IsNullOrEmpty(secret1), "registration issued the first secret");

        // a plain repeat registration still answers NO secret (the one-time rule stands, R8-40/K8-08)
        var plain = await R8.BearerAsync(fx, t.S.AccessToken, HttpMethod.Post, "/api/v1/mobile/devices",
            new { device = R8.Install(t.S.InstallId) }, operationId: Guid.CreateVersion7().ToString());
        Assert.True(plain.IsSuccessStatusCode, $"the repeat registration is accepted ({(int)plain.StatusCode})");
        Assert.True(string.IsNullOrEmpty((string?)(await R8.JsonAsync(plain))["deviceSecret"]), "no secret without missingSecret");

        // the client holds no secret (lost response): missingSecret + a FRESH operationId rotates it
        var reissue = await R8.BearerAsync(fx, t.S.AccessToken, HttpMethod.Post, "/api/v1/mobile/devices",
            new { device = R8.Install(t.S.InstallId), missingSecret = true }, operationId: Guid.CreateVersion7().ToString());
        // RED today: RegisterAsync issues the secret only while SecretIssuedAt is null - the credential is gone forever
        Assert.True(reissue.StatusCode == HttpStatusCode.OK, $"the re-issue answers 200 ({(int)reissue.StatusCode}: {await reissue.Content.ReadAsStringAsync()})");
        var secret2 = (string?)(await R8.JsonAsync(reissue))["deviceSecret"];
        Assert.False(string.IsNullOrEmpty(secret2), "a NEW secret is returned");
        Assert.NotEqual(secret1, secret2);

        var env = R8.Envelope(Guid.CreateVersion7(), "note", "POST", "/api/v1/work-orders/x/comments", new { body = "after rotate" });
        Assert.Equal(HttpStatusCode.Unauthorized, (await R8.QuarantineIntakeAsync(fx, t.S.DeviceId, secret1, env)).StatusCode); // the old credential died with the rotation
        Assert.True((await R8.QuarantineIntakeAsync(fx, t.S.DeviceId, secret2,
            R8.Envelope(Guid.CreateVersion7(), "note", "POST", "/api/v1/work-orders/x/comments", new { body = "after rotate 2" }))).IsSuccessStatusCode,
            "the new credential delivers");

        Assert.True(await fx.AsAppAsync(t.X.Org, c => Sql.ScalarAsync<long>(c,
            "SELECT count(*) FROM audit.audit_event WHERE action = 'mobile.device.updated' AND coalesce((new_value ->> 'reissued')::boolean, false) AND entity_id = @d",
            ("d", t.S.DeviceId))) >= 1L, "the re-issue leaves a mobile.device.updated audit row flagged reissued (K8-77: renamed from secret_reissued, which IsSecretName redacted)");
    }
}
