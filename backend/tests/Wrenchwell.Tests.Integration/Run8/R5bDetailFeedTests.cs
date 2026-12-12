using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Mobile.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;

namespace Wrenchwell.Tests.Integration.Run8;

/// <summary>
/// Run 8 R5b (QA Engineer, tests first, RED): the SERVER half of MOB-06-AC2 (the order's documents ride the downloaded work
/// order) and MOB-10-AC4 (the order's time entries carry the SERVER recorded time and the entered-by person's name). The device
/// already reads value.documents [{id, name, offline}] (mobile/src/testing/r5bContract.ts B1, B7) and RecordTimes (B3); today the
/// work_order detail (WorkOrderSyncDetail, MobileFeedAssembler) carries neither, and the K8-71 stamp (MobileSyncFeed
/// WorkOrderStampsAsync) sums no app.work_order_attachment and no app.time_entry row.
///
/// CONTRACT PINNED HERE (QA; the Developer builds to it and rules at round time on any name - this header is the one place it lives):
/// D1. WorkOrderSyncDetail gains
///       Documents    IReadOnlyList&lt;SyncDocument&gt;   - JSON detail.documents [{id, name}]
///       TimeEntries  IReadOnlyList&lt;SyncTimeEntry&gt;  - JSON detail.timeEntries [{id, occurredAt, recordedAt, enteredBy, hours, late, lateReason}]
///     record SyncDocument(Guid Id, string Name): one row per app.work_order_attachment of THE order that GET
///       /work-orders/{id}/attachments shows the SAME caller (id = the attachment id, the id the content route takes; name = its
///       fileName = file_object.original_name). Never a storage key, hash or person's email.
///     record SyncTimeEntry(Guid Id, DateTimeOffset OccurredAt, DateTimeOffset RecordedAt, string EnteredBy, decimal? Hours, bool Late,
///       string? LateReason): one row per app.time_entry of THE order as GET /work-orders/{id}/time shows it (occurredAt, recordedAt
///       = the server clock column recorded_at, hours = the entry as recorded, late = lateEntry, lateReason); enteredBy = the
///       DISPLAY NAME (app_user.full_name) of time_entry.entered_by - the person who typed it, which may differ from the person the
///       time is for. Name only: no user id, no email.
/// D2. K8-71 extended: the row's top-level rowVersion moves strictly up when a time entry or an attachment is added to the order
///     (the stamp sums app.time_entry and app.work_order_attachment rows of the order), so an idle device re-downloads it.
/// D4. (QA fork, MOB-10 "display uses the site time zone"; the device has no other source) WorkOrderSyncDetail gains
///     string SiteTimeZone - JSON detail.siteTimeZone = app.site.time_zone of the order's site (IANA).
/// D3. Scope: another order's attachments/time never ride this order's detail; another organization's never appear in the feed.
/// Red reason today: WorkOrderSyncDetail has no Documents/TimeEntries; detail JSON has no documents/timeEntries; the stamp does not
/// include the two tables.
/// </summary>
public sealed class R5bDetailFeedTests(TestDatabase fx)
{
    private sealed record Tech(WoQa.Ctx X, R8.MobileUser U, R3bQa.U Web, R8.MobileSession S);

    private static readonly string[] DocumentKeys = ["id", "name"];
    private static readonly string[] TimeKeys = ["id", "occurredAt", "recordedAt", "enteredBy", "hours", "late", "lateReason"];

    private async Task<Tech> TechAsync(string key, string who = "tec", string role = "TEC")
    {
        var x = await WoQa.SetupAsync(fx, key);
        var u = await R8.EnrolledUserAsync(fx, x.Org, x.O.Org.Code, who, WoQa.Roles(role), null);
        var web = new R3bQa.U(u.Id, u.Web, "Mo Bile " + who, u.Email);
        var s = await R8.MobileSignInAsync(fx, x.O.Org.Code, u);
        return new Tech(x, u, web, s);
    }

    private sealed record Page(HttpStatusCode Status, JsonObject[] Items, string? Cursor, string Text);

    private async Task<Page> ChangesAsync(string access, string? cursor = null)
    {
        var url = "/api/v1/mobile/sync/changes?collection=work_order" + (cursor is null ? string.Empty : "&cursor=" + Uri.EscapeDataString(cursor));
        var res = await R8.BearerAsync(fx, access, HttpMethod.Get, url);
        var text = await res.Content.ReadAsStringAsync();
        if (res.StatusCode != HttpStatusCode.OK) return new Page(res.StatusCode, [], null, text);
        var body = (JsonNode.Parse(text) as JsonObject)!;
        var items = body["items"] is JsonArray a ? a.Select(n => n!.AsObject()).ToArray() : [];
        return new Page(res.StatusCode, items, (string?)body["cursor"], text);
    }

    /// <summary>Every work_order row of the caller from a fresh cursor (last version wins) and the raw text of every page.</summary>
    private async Task<(List<JsonObject> Rows, string Text)> AllAsync(string access)
    {
        var seen = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        var text = new System.Text.StringBuilder();
        string? cursor = null;
        for (var i = 0; i < 20; i++)
        {
            var page = await ChangesAsync(access, cursor);
            Assert.True(page.Status == HttpStatusCode.OK, $"changes work_order answers 200 ({(int)page.Status}: {page.Text})");
            text.AppendLine(page.Text);
            foreach (var item in page.Items) seen[(string)item["id"]!] = item;
            if (page.Items.Length == 0 || page.Cursor == cursor || page.Items.Length < 500) break;
            cursor = page.Cursor;
        }

        return ([.. seen.Values], text.ToString());
    }

    private async Task<JsonObject> RowAsync(Tech t, Guid wo)
    {
        var row = (await AllAsync(t.S.AccessToken)).Rows.SingleOrDefault(r => (string?)r["id"] == wo.ToString());
        Assert.True(row is not null, $"the work order {wo} is in the caller's change feed");
        return row!;
    }

    private static JsonObject Detail(JsonObject row)
    {
        Assert.True(row["detail"] is JsonObject, $"the work_order sync row carries a 'detail' object: {row.ToJsonString()}");
        return row["detail"]!.AsObject();
    }

    private static JsonObject[] Arr(JsonObject detail, string key)
    {
        Assert.True(detail[key] is JsonArray, $"D1: detail.{key} is an array (camelCase, as the feed serialises it): {detail.ToJsonString()}");
        return [.. detail[key]!.AsArray().Select(n => n!.AsObject())];
    }

    private static void KeysWithin(JsonObject o, string[] allowed, string[] required, string what)
    {
        var keys = o.Select(p => p.Key).ToArray();
        foreach (var k in required) Assert.True(o.ContainsKey(k), $"{what} carries '{k}': {o.ToJsonString()}");
        var extra = keys.Except(allowed, StringComparer.Ordinal).ToArray();
        Assert.True(extra.Length == 0, $"{what} carries only [{string.Join(", ", allowed)}]; extra: [{string.Join(", ", extra)}]");
    }

    private Task<string> FullNameOfEntererAsync(Guid org, Guid entry) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c,
            "SELECT u.full_name FROM app.time_entry t JOIN app.app_user u ON u.org_id = t.org_id AND u.id = t.entered_by WHERE t.id = @e", ("e", entry)));

    private async Task<Guid> AttachOkAsync(ApiClient c, Guid wo, string fileName) =>
        WoQa.Id(await R5aQa.CreatedOrOkAsync(await R5aQa.AttachAsync(c, wo, R5Records.Pdf(fileName + Guid.NewGuid()), fileName, "application/pdf"), "attach " + fileName));

    // ============================================================================ D1: the C# names (the implementer matches them)

    [Fact] // D1: WorkOrderSyncDetail.Documents : IReadOnlyList<SyncDocument(Guid Id, string Name)>; TimeEntries : IReadOnlyList<SyncTimeEntry(...)>
    public void D1_GivenContracts_WhenReflected_ThenDocumentsAndTimeEntriesNamed()
    {
        static Type Element(string property)
        {
            var p = typeof(WorkOrderSyncDetail).GetProperty(property);
            Assert.True(p is not null, $"WorkOrderSyncDetail has a property '{property}'");
            var t = p!.PropertyType;
            Assert.True(t.IsGenericType && t.GetGenericTypeDefinition() == typeof(IReadOnlyList<>), $"{property} is IReadOnlyList<...> (got {t})");
            return t.GetGenericArguments()[0];
        }

        static void Has(Type t, string name, Type type)
        {
            var p = t.GetProperty(name);
            Assert.True(p is not null, $"{t.Name} has '{name}'");
            Assert.Equal(type, p!.PropertyType);
        }

        var doc = Element("Documents");
        Assert.Equal("SyncDocument", doc.Name);
        Assert.Equal(typeof(WorkOrderSyncDetail).Namespace, doc.Namespace);
        Has(doc, "Id", typeof(Guid));
        Has(doc, "Name", typeof(string));

        var time = Element("TimeEntries");
        Assert.Equal("SyncTimeEntry", time.Name);
        Assert.Equal(typeof(WorkOrderSyncDetail).Namespace, time.Namespace);
        Has(time, "Id", typeof(Guid));
        Has(time, "OccurredAt", typeof(DateTimeOffset));
        Has(time, "RecordedAt", typeof(DateTimeOffset));
        Has(time, "EnteredBy", typeof(string));
        Has(time, "Hours", typeof(decimal?));
        Has(time, "Late", typeof(bool));
        Has(time, "LateReason", typeof(string));
    }

    // ============================================================================ D1: documents (MOB-06-AC2)

    [Fact] // MOB-06-AC2 / D1: detail.documents [{id, name}] equals GET /work-orders/{id}/attachments of the same caller; nothing of another order
    public async Task D1_GivenAttachments_WhenChangesRead_ThenDocumentsEqualOrderAttachments()
    {
        var t = await TechAsync("r8-r5b-docs");
        var wo = await R5aQa.InProgressAsync(fx, t.X, t.Web, title: "R5b documents probe");
        var other = await R5aQa.InProgressAsync(fx, t.X, t.Web, title: "R5b other order");
        var a1 = await AttachOkAsync(t.X.Admin, wo, "pump-manual.pdf");
        var a2 = await AttachOkAsync(t.Web.Client, wo, "seal-drawing.pdf");
        var foreign = await AttachOkAsync(t.X.Admin, other, "other-order-only.pdf");

        var source = await R5aQa.AttachmentsAsync(t.Web.Client, wo); // the server's own view, as the caller
        var detail = Detail(await RowAsync(t, wo));
        var docs = Arr(detail, "documents");
        foreach (var d in docs) KeysWithin(d, DocumentKeys, DocumentKeys, "a document");

        var expected = source.ToDictionary(s => (string)s["id"]!, s => (string)s["fileName"]!);
        Assert.Contains(a1.ToString(), expected.Keys); // control: the view shows both files
        Assert.Contains(a2.ToString(), expected.Keys);
        var actual = docs.ToDictionary(d => (string)d["id"]!, d => (string?)d["name"]);
        Assert.True(expected.Keys.ToHashSet().SetEquals(actual.Keys),
            $"documents = the order's attachments: expected [{string.Join(", ", expected.Keys)}] got [{string.Join(", ", actual.Keys)}]");
        foreach (var (id, name) in expected) Assert.Equal(name, actual[id]);
        Assert.Equal("pump-manual.pdf", actual[a1.ToString()]);

        // scope: the other order's file rides only on the other order
        Assert.DoesNotContain(foreign.ToString(), detail.ToJsonString(), StringComparison.Ordinal);
        Assert.DoesNotContain("other-order-only.pdf", detail.ToJsonString(), StringComparison.Ordinal);
        var otherDocs = Arr(Detail(await RowAsync(t, other)), "documents");
        Assert.Equal([foreign.ToString()], otherDocs.Select(d => (string)d["id"]!).ToArray());
    }

    [Fact] // MOB-06-AC2 / D3 negative: another organization's order files never appear in the caller's work_order feed
    public async Task D3_GivenOtherOrgAttachment_WhenChangesRead_ThenNeverPresent()
    {
        var t = await TechAsync("r8-r5b-docs-a");
        var mine = await R5aQa.InProgressAsync(fx, t.X, t.Web, title: "R5b org A order");
        await AttachOkAsync(t.X.Admin, mine, "org-a-manual.pdf");
        var b = await TechAsync("r8-r5b-docs-b");
        var orgB = await R5aQa.InProgressAsync(fx, b.X, b.Web, title: "R5b org B order");
        var secret = await AttachOkAsync(b.X.Admin, orgB, "org-b-secret.pdf");
        var bEntry = await R5aQa.AddTimeOkAsync(b.Web.Client, orgB, 1.25m);

        var (rows, text) = await AllAsync(t.S.AccessToken);
        Assert.Contains(rows, r => (string?)r["id"] == mine.ToString()); // control
        Assert.Contains("org-a-manual.pdf", string.Join("\n", Arr(Detail(rows.Single(r => (string?)r["id"] == mine.ToString())), "documents")
            .Select(d => (string?)d["name"]))); // the detail carries documents at all (RED today)
        Assert.DoesNotContain(orgB.ToString(), text, StringComparison.Ordinal);
        Assert.DoesNotContain(secret.ToString(), text, StringComparison.Ordinal);
        Assert.DoesNotContain("org-b-secret.pdf", text, StringComparison.Ordinal);
        Assert.DoesNotContain(bEntry.ToString(), text, StringComparison.Ordinal);
    }

    // ============================================================================ D1: time entries (MOB-10-AC4)

    [Fact] // MOB-10-AC4 / D1: detail.timeEntries equal GET /work-orders/{id}/time; recordedAt = the server clock; enteredBy = the enterer's NAME (no id, no email)
    public async Task D1_GivenTimeEntries_WhenChangesRead_ThenTimeEntriesCarryServerTimeAndEntererName()
    {
        var t = await TechAsync("r8-r5b-time");
        var wo = await R5aQa.InProgressAsync(fx, t.X, t.Web, title: "R5b time probe");
        var other = await R5aQa.InProgressAsync(fx, t.X, t.Web, title: "R5b other time order");
        var own = await R5aQa.AddTimeOkAsync(t.Web.Client, wo, 1.5m, DateTimeOffset.UtcNow.AddMinutes(-1));
        var late = await R5aQa.AddTimeOkAsync(t.Web.Client, wo, 2m, DateTimeOffset.UtcNow.AddDays(-2), lateReason: "Entered after the night shift");
        var forTech = await R5aQa.AddTimeOkAsync(t.X.Admin, wo, 0.5m, DateTimeOffset.UtcNow.AddMinutes(-2), userId: t.U.Id); // typed by the admin FOR the tech
        var foreign = await R5aQa.AddTimeOkAsync(t.Web.Client, other, 3m);

        var sheet = await R5aQa.TimeAsync(t.Web.Client, wo); // the server's own view
        var detail = Detail(await RowAsync(t, wo));
        var entries = Arr(detail, "timeEntries");
        foreach (var e in entries) KeysWithin(e, TimeKeys, ["id", "occurredAt", "recordedAt", "enteredBy", "hours", "late"], "a time entry");

        var ids = entries.Select(e => (string)e["id"]!).ToHashSet();
        Assert.True(ids.SetEquals([own.ToString(), late.ToString(), forTech.ToString()]),
            $"timeEntries = the order's entries only: got [{string.Join(", ", ids)}]");
        Assert.DoesNotContain(foreign.ToString(), detail.ToJsonString(), StringComparison.Ordinal);

        foreach (var entry in new[] { own, late, forTech })
        {
            var src = R5aQa.Entry(sheet, entry);
            var e = entries.Single(x => (string?)x["id"] == entry.ToString());
            Assert.Equal(DateTimeOffset.Parse((string)src["recordedAt"]!), DateTimeOffset.Parse((string)e["recordedAt"]!)); // the SERVER recorded time
            Assert.Equal(DateTimeOffset.Parse((string)src["occurredAt"]!), DateTimeOffset.Parse((string)e["occurredAt"]!));
            Assert.Equal((decimal?)src["hours"], (decimal?)e["hours"]);
            Assert.Equal((bool)src["lateEntry"]!, (bool)e["late"]!);
            Assert.Equal((string?)src["lateReason"], (string?)e["lateReason"]);
            Assert.Equal(await FullNameOfEntererAsync(t.X.Org, entry), (string?)e["enteredBy"]); // the DISPLAY NAME of time_entry.entered_by
        }

        var lateRow = entries.Single(x => (string?)x["id"] == late.ToString());
        Assert.Equal(true, (bool?)lateRow["late"]);
        Assert.Equal("Entered after the night shift", (string?)lateRow["lateReason"]);
        Assert.Equal(false, (bool?)entries.Single(x => (string?)x["id"] == own.ToString())["late"]);

        // the admin typed it: enteredBy names the admin, not the technician the time is for
        var typedByAdmin = (string?)entries.Single(x => (string?)x["id"] == forTech.ToString())["enteredBy"];
        Assert.NotEqual(await FullNameOfEntererAsync(t.X.Org, own), typedByAdmin);

        // name only: never a person's id or email in the time entries
        var json = new JsonArray([.. entries.Select(e => (JsonNode)e.DeepClone())]).ToJsonString();
        Assert.DoesNotContain(t.U.Email, json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("@", json, StringComparison.Ordinal);
        Assert.DoesNotContain(t.U.Id.ToString(), json, StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // MOB-10-AC4 / D4 (QA fork): the times display in the SITE time zone, so detail.siteTimeZone = app.site.time_zone of the order's site
    public async Task D4_GivenOrder_WhenChangesRead_ThenDetailCarriesSiteTimeZone()
    {
        Assert.True(typeof(WorkOrderSyncDetail).GetProperty("SiteTimeZone")?.PropertyType == typeof(string), "WorkOrderSyncDetail has string SiteTimeZone");
        var t = await TechAsync("r8-r5b-tz");
        var wo = await R5aQa.InProgressAsync(fx, t.X, t.Web, title: "R5b site time zone probe");
        var zone = await fx.AsAppAsync(t.X.Org, c => Sql.ScalarAsync<string>(c,
            "SELECT s.time_zone FROM app.work_order w JOIN app.site s ON s.org_id = w.org_id AND s.id = w.site_id WHERE w.id = @w", ("w", wo)));
        Assert.False(string.IsNullOrWhiteSpace(zone)); // control
        Assert.Equal(zone, (string?)Detail(await RowAsync(t, wo))["siteTimeZone"]);
    }

    // ============================================================================ D2: the K8-71 stamp moves with time entries and attachments

    private async Task<string> IdleCursorAsync(string access)
    {
        string? cursor = null;
        for (var i = 0; i < 40; i++)
        {
            var page = await ChangesAsync(access, cursor);
            Assert.True(page.Status == HttpStatusCode.OK, $"changes work_order ({(int)page.Status}: {page.Text})");
            cursor = page.Cursor;
            if (page.Items.Length == 0) return cursor!;
        }

        throw new Xunit.Sdk.XunitException("work_order: the feed never went idle (an idle device must get an empty page)");
    }

    private async Task<JsonObject> ResentAsync(Tech t, string cursor, Guid wo, string what)
    {
        var page = await ChangesAsync(t.S.AccessToken, cursor);
        Assert.Equal(HttpStatusCode.OK, page.Status);
        var row = page.Items.SingleOrDefault(r => (string?)r["id"] == wo.ToString());
        Assert.True(row is not null, $"D2 / K8-71: {what} re-sends the order's row on the next pull from the stored cursor (got {page.Items.Length} rows)");
        return row!;
    }

    [Fact] // D2 / K8-71: a time entry, then an attachment, added after the device went idle each re-send the row with a strictly higher rowVersion and the new child
    public async Task D2_GivenIdleCursor_WhenTimeThenAttachmentAdded_ThenEachResentHigher()
    {
        var t = await TechAsync("r8-r5b-stamp");
        var wo = await R5aQa.InProgressAsync(fx, t.X, t.Web, title: "R5b K8-71 detail stamp probe");
        var v0 = (int)(await RowAsync(t, wo))["rowVersion"]!;

        // (a) a time entry added online
        var cursor = await IdleCursorAsync(t.S.AccessToken);
        var entry = await R5aQa.AddTimeOkAsync(t.Web.Client, wo, 1m);
        var timed = await ResentAsync(t, cursor, wo, "a new time entry");
        var v1 = (int)timed["rowVersion"]!;
        Assert.True(v1 > v0, $"rowVersion strictly higher after a time entry ({v0} -> {v1})");
        Assert.Contains(Arr(Detail(timed), "timeEntries"), e => (string?)e["id"] == entry.ToString());

        // (b) an attachment added online
        cursor = await IdleCursorAsync(t.S.AccessToken);
        var att = await AttachOkAsync(t.X.Admin, wo, "stamp-probe.pdf");
        var filed = await ResentAsync(t, cursor, wo, "a new attachment");
        var v2 = (int)filed["rowVersion"]!;
        Assert.True(v2 > v1, $"rowVersion strictly higher after an attachment ({v1} -> {v2})");
        Assert.Contains(Arr(Detail(filed), "documents"), d => (string?)d["id"] == att.ToString() && (string?)d["name"] == "stamp-probe.pdf");
    }
}
