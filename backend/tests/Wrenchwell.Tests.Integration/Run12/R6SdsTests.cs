using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run5;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 R6 SDS helpers (QA26, SAF-64; Functional Spec Safety R6 sections 2, 5, 7; Addendum S20, S22; F548). Seams (K-SDS, assumed; the
/// Developer honours them or raises them):
/// K-SDS1. Columns (NOT on disk at 2f960be2, assumption A-SDS1): app.part_attachment.revision_label (1..40), received_on (date),
///         app.part.sds_use_area_ids uuid[] NOT NULL DEFAULT '{}' (each element a location_node of the same org, checked by the service).
/// K-SDS2. PATCH /parts/{id}/attachments/{attId}/sds-details {revisionLabel, receivedOn "yyyy-MM-dd"} (inventory.edit, X-Client-Operation-Id
///         honoured: a replay answers the same 200 and writes nothing more) answers 200 {id, revisionLabel, receivedOn}; writes
///         inventory.sds.updated (entity the attachment) in the same transaction; a label of 0 / whitespace-only / 41 characters is 422
///         fields_invalid; another organization's part or attachment 404 with the unknown-id body.
/// K-SDS3. PUT /parts/{id}/sds-use-areas {locationNodeIds[]} (inventory.edit) answers 200 {partId, locationNodeIds}; writes ONE
///         inventory.sds.updated (entity the part) in the part update's transaction, and none when the set is unchanged; an id of another
///         organization or an unknown id is 422 fields_invalid with the SAME body for both (no oracle); another org's part 404.
/// K-SDS4. GET /work-orders/{id}/safety/sds (work_orders.view at the order's site) answers {items[{partLineId, partId, description,
///         sheetId (null when none), revisionLabel, receivedOn, noSheetText}]} for the order's hazardous catalogue part lines; the current sheet
///         only (never a superseded one); a part with no sheet carries noSheetText "No safety data sheet on file for this chemical" (never an
///         error). GET /work-orders/{id}/safety/sds/{attId}/content (work_orders.view) streams the sheet of a part on that order and writes
///         inventory.sds.opened in the same transaction BEFORE streaming (audit failure: 500 and no bytes).
/// K-SDS5. inventory.sds.opened: actor the reader, entity_id the attachment, site_id the order's site, occurred_at the API clock (AuditWriter
///         stamps clock.UtcNow), new_value carrying part_id, attachment_id, revision_label, work_order_id (when present), surface (safety_panel
///         from the safety route; parts_panel / area_list on the existing parts route through ?surface=), site_id. The existing parts content
///         route also writes it (surface parts_panel by default).
/// K-SDS6. GET /inventory/sds/areas/{locationNodeId} (inventory.view) answers {locationNodeId, items[{partId, description, sheetId,
///         revisionLabel, receivedOn}], emptyText}; emptyText "No chemicals recorded for this area" when no part names the area; an unknown or
///         other-org node 404 with the unknown-id body. POST /inventory/sds/areas/{id}/print (inventory.view, X-Client-Operation-Id) answers the
///         same list and writes ONE inventory.sds.list_printed (entity the node) - a POST, not a GET with a side effect (assumption A-SDS6).
/// K-SDS7. Report rw_sds_access through the existing catalog routes GET /reports/rw_sds_access/rows?from=&amp;to= (reports.view) and
///         /export.csv (reports.export): one row per inventory.sds.opened of the caller's organization with the reader's name, the time in the
///         site-local zone ("2027-03-08 07:42"), the part, the revision label and the work order; no reports.view is 403.
/// K-SDS8. AC6 (F548, S22): Operator and Driver has no work_orders area at all (TenantProvisioning.cs:76-78), so the safety panel SDS read is
///         403 for that baseline role (the gap, recorded); an administrator granting the shipped entry_supervisor template (work_orders.view)
///         at Plant 1 makes it 200. No baseline role changes.
/// </summary>
public static class R6Sds
{
    public const string Api = "/api/v1";
    public const string Ipa = "Isopropyl alcohol 99%";
    public const string NoSheetText = "No safety data sheet on file for this chemical";
    public const string EmptyAreaText = "No chemicals recorded for this area";
    public const string Report = "rw_sds_access";
    public const string SafetyPanel = "safety_panel";

    public static string WoSds(Guid wo) => $"{Api}/work-orders/{wo}/safety/sds";

    public static string WoSdsContent(Guid wo, Guid att) => $"{WoSds(wo)}/{att}/content";

    public static string Details(Guid part, Guid att) => $"{Inv.Parts}/{part}/attachments/{att}/sds-details";

    public static string UseAreas(Guid part) => $"{Inv.Parts}/{part}/sds-use-areas";

    public static string Area(Guid node) => $"{Api}/inventory/sds/areas/{node}";

    /// <summary>The SDS world: Alpha (R12R6 world), inventory units, a storeroom at Plant 1, Sam Reyes (baseline Technician at Plant 1), Gwen
    /// Hebert (inventory view and edit at Plant 1), the hazardous part "Isopropyl alcohol 99%" with its current sheet labelled 2026-C received
    /// 2027-01-15, and WO-2210 on "Mixer 1" at Plant 1 with a catalogue line of the part.</summary>
    public sealed record S(R12R6.World W, Inv.Ctx I, Guid Room, Guid Asset, R2Pack.Person Sam, R2Pack.Person Gwen, Guid Part, Guid Sheet, Guid Wo)
    {
        public Guid Org => W.Org;

        public R9Calc.Ctx X => W.X;
    }

    public static async Task<Inv.Ctx> InvAsync(R9Calc.Ctx x) => new()
    {
        O = x.O, SiteA = x.Main, SiteB = x.South, Admin = x.AdminA, Admin2 = x.AdminB,
        Each = await Inv.UnitAsync(x.AdminA, "Each (QA26)", "count", 0), Lb = await Inv.UnitAsync(x.AdminA, "Pound (QA26)", "weight", 4),
        Case = await Inv.UnitAsync(x.AdminA, "Case (QA26)", "count", 0),
    };

    /// <summary>
    /// Run 12 Gate 4 (disclosed amendment, F1037): an inventory editor on ALL sites (inventory view and edit, locations.view; a custom role
    /// with no site list) - the SDS writes (PUT sds-use-areas, PATCH sds-details) need inventory.edit on all sites since ruling F1033, so the
    /// write steps that Gwen (Plant 1 only) made are made by this editor; Gwen's reads are unchanged.
    /// </summary>
    public static Task<R2Pack.Person> AllSitesEditorAsync(TestDatabase fx, S s) =>
        R4P.PersonAsync(fx, s.X, "Gwen All", [], "inventory.view", "inventory.edit", "locations.view");

    public static async Task<S> WorldAsync(TestDatabase fx, string key)
    {
        var w = await R12R6.WorldAsync(fx, "sds-" + key, R12R6.Chi(2027, 1, 10, 9));
        var x = w.X;
        var inv = await InvAsync(x);
        var (room, _) = await Inv.StoreroomAsync(fx, inv, x.South);
        var sam = await R2Pack.BaselinePersonAsync(fx, x, BaselineRoles.Technician, "Sam", x.South);
        var gwen = await R4P.PersonAsync(fx, x, "Gwen", [x.South], "inventory.view", "inventory.edit", "locations.view");
        var part = await PartAsync(x, inv, Ipa, hazardous: true);
        Now = R12R6.Chi(2027, 1, 15, 10);
        var sheet = await SheetAsync(x.AdminA, part, "2026-C", "2027-01-15");
        var asset = await R2Pack.AssetAsync(fx, x, x.South, "Mixer 1", "MX1");
        var wo = await OrderWithLineAsync(fx, x, asset, room, "WO-2210 clean mixer seals", part);
        return new S(w, inv, room, asset, sam, gwen, part, sheet, wo);
    }

    public static async Task<Guid> PartAsync(R9Calc.Ctx x, Inv.Ctx inv, string description, bool hazardous) =>
        R9Calc.Id(await Inv.PartOkAsync(x.AdminA, Inv.PartBody(inv.Each, Inv.Unique("CHM"), description, hazardous: hazardous)));

    /// <summary>Uploads a sheet (it becomes current, the earlier one superseded, INV-04) and records its revision label and date received (K-SDS2).</summary>
    public static async Task<Guid> SheetAsync(ApiClient c, Guid part, string label, string receivedOn)
    {
        var att = R9Calc.Id(await R9Calc.OkAsync(await Inv.UploadAsync(c, part, "sds", Inv.Pdf("QA26 sheet " + label)), "upload sheet " + label));
        await R9Calc.OkAsync(await DetailsAsync(c, part, att, label, receivedOn), $"record revision {label} received {receivedOn}");
        return att;
    }

    public static async Task<HttpResponseMessage> DetailsAsync(ApiClient c, Guid part, Guid att, string? label, string? receivedOn, string? op = null)
    {
        using (ApiClient.FlowScope(ApiClient.Op(op ?? Guid.NewGuid().ToString(), Inv.OpHeader))) // FX13b-7: never the shared Headers
        {
            return await c.SendAsync(HttpMethod.Patch, Details(part, att), new Dictionary<string, object?> { ["revisionLabel"] = label, ["receivedOn"] = receivedOn });
        }
    }

    public static Task<HttpResponseMessage> SetAreasAsync(ApiClient c, Guid part, params Guid[] nodes) =>
        c.PutAsync(UseAreas(part), new Dictionary<string, object?> { ["locationNodeIds"] = nodes });

    /// <summary>A draft corrective order on <paramref name="asset"/> with one catalogue line of each part (storeroom at Plant 1).</summary>
    public static async Task<Guid> OrderWithLineAsync(TestDatabase fx, R9Calc.Ctx x, Guid asset, Guid room, string title, params Guid[] parts)
    {
        var wo = await R12Proc.OrderOnAsync(fx, x, asset, title);
        foreach (var p in parts) await R9Calc.OkAsync(await Inv.AddLineAsync(x.AdminA, wo, Inv.LineBody(p, 1m, room)), "part line on " + title);
        return wo;
    }

    /// <summary>A location node (Building type) under <paramref name="site"/>.</summary>
    public static async Task<Guid> NodeAsync(TestDatabase fx, R9Calc.Ctx x, Guid site, string name)
    {
        // Run 12 R6 (QA set-up fix, B28): fx.StandardTypesAsync signs the organization administrator in again expecting the first MFA enrolment
        // (mfa_enrolment_required), but R12Pack.OrgAsync has enrolled them already (mfa_required); the Building type is found or made through
        // administrator A's existing session on the R9Clk host instead (no assertion changes)
        var existing = await R2.OkArrayAsync(await x.AdminA.GetAsync("/api/v1/location-types"));
        var building = existing.OfType<JsonObject>().FirstOrDefault(t => (string?)t["name"] == "Building") is { } t ? R9Calc.Id(t)
            : await R4.TypeAsync(x.AdminA, "Building", await fx.RootTypeAsync(x.Org));
        return await R4.NodeAsync(x.AdminA, name, building, site, "N" + Hex(5).ToUpperInvariant());
    }

    public static async Task<JsonObject[]> PanelAsync(ApiClient c, Guid wo) => R9Calc.Items((await R9Calc.OkAsync(await c.GetAsync(WoSds(wo)), "GET the SDS section of the safety panel"))["items"]);

    public static Task<List<string>> OpenedRowsAsync(TestDatabase fx, Guid org) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT actor_id::text || '|' || entity_id::text || '|' || coalesce(site_id::text, '') || '|' || to_char(occurred_at AT TIME ZONE 'America/Chicago', 'YYYY-MM-DD HH24:MI')
                   || '|' || coalesce(new_value->>'part_id', '') || '|' || coalesce(new_value->>'revision_label', '') || '|' || coalesce(new_value->>'work_order_id', '')
                   || '|' || coalesce(new_value->>'surface', '')
            FROM audit.audit_event WHERE action = 'inventory.sds.opened' ORDER BY seq
            """));

    public static Task<string> UseAreaColumnAsync(TestDatabase fx, Guid org, Guid part) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT array_to_string(sds_use_area_ids, ',') FROM app.part WHERE id = @p", ("p", part)));

    public static Task<string> LabelColumnAsync(TestDatabase fx, Guid org, Guid att) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT coalesce(revision_label, '') || '|' || coalesce(to_char(received_on, 'YYYY-MM-DD'), '') FROM app.part_attachment WHERE id = @a", ("a", att)));

    public static bool IsPdf(byte[] b) => b.Length > 4 && b[0] == (byte)'%' && b[1] == (byte)'P' && b[2] == (byte)'D' && b[3] == (byte)'F';
}

/// <summary>
/// Run 12 R6 (QA26, red first): SAF-64 safety data sheet access (Functional Spec Safety R6 2, 5, 7, 8; Addendum S20, S22; F548). Contract:
/// R6Sds K-SDS1 to K-SDS8 and R12R6Support K1 to K7. AC1 is the integration half only (the two-tap count on a 390 x 844 phone and the glove /
/// real device behaviour are owed human checks, F548); AC6 asserts the actual answer for the stated condition. Red today: no SDS columns, no
/// safety panel SDS routes, no sds-details / use-area / area routes, no inventory.sds.* events, no rw_sds_access report.
/// </summary>
public sealed class R6SdsTests(TestDatabase fx)
{
    // ============================================================================ AC1

    [Fact] // SAF-64-AC1 (INT half, F548): Sam opens WO-2210's safety panel and the sheet at 2027-03-08 07:42 CT: the section lists the hazardous line with sheet 2026-C received 2027-01-15; the content answers 200 with the PDF and no prompt; exactly one inventory.sds.opened with Sam, the part, 2026-C, WO-2210, safety_panel, 07:42 Chicago
    public async Task SAF64_AC1_GivenHazardousLine_WhenSamOpensSheetFromPanel_ThenServedAndOneAccessRow()
    {
        var s = await R6Sds.WorldAsync(fx, "ac1");
        Now = R12R6.Chi(2027, 3, 8, 7, 42);
        var items = await R6Sds.PanelAsync(s.Sam.Client, s.Wo);
        var line = Assert.Single(items);
        Assert.Equal(s.Part.ToString(), (string?)line["partId"]);
        Assert.Equal(s.Sheet.ToString(), (string?)line["sheetId"]);
        Assert.Equal("2026-C", (string?)line["revisionLabel"]);
        Assert.Equal("2027-01-15", (string?)line["receivedOn"]);

        var res = await s.Sam.Client.GetAsync(R6Sds.WoSdsContent(s.Wo, s.Sheet));
        Assert.Equal(HttpStatusCode.OK, res.StatusCode); // no sign-in prompt, no confirmation step: the read answers the bytes directly
        Assert.True(R6Sds.IsPdf(await res.Content.ReadAsByteArrayAsync()), "the sheet bytes are streamed");
        var row = Assert.Single(await R6Sds.OpenedRowsAsync(fx, s.Org));
        Assert.Equal($"{s.Sam.Id}|{s.Sheet}|{s.X.South}|2027-03-08 07:42|{s.Part}|2026-C|{s.Wo}|{R6Sds.SafetyPanel}", row);
    }

    // ============================================================================ AC2

    [Fact] // SAF-64-AC2 (negative): WO-2211's hazardous part has no sheet: the section says "No safety data sheet on file for this chemical" (200, no error) and the order can still be started; a part whose 2025-A was superseded by 2026-C shows only 2026-C to Sam, the history only to an inventory.edit holder
    public async Task SAF64_AC2_GivenNoSheetOrSuperseded_WhenPanelOpened_ThenNeverBlocksAndCurrentOnly()
    {
        var s = await R6Sds.WorldAsync(fx, "ac2");
        var bare = await R6Sds.PartAsync(s.X, s.I, "Acetone (no sheet, QA26)", hazardous: true);
        var old = await R6Sds.PartAsync(s.X, s.I, "Mineral spirits (QA26)", hazardous: true);
        Now = R12R6.Chi(2027, 1, 20, 10);
        var first = await R6Sds.SheetAsync(s.X.AdminA, old, "2025-A", "2025-06-02");
        Now = R12R6.Chi(2027, 2, 1, 10);
        var current = await R6Sds.SheetAsync(s.X.AdminA, old, "2026-C", "2027-02-01");
        var wo2211 = await R6Sds.OrderWithLineAsync(fx, s.X, s.Asset, s.Room, "WO-2211 degrease gearbox", bare, old);

        Now = R12R6.Chi(2027, 3, 8, 7, 50);
        var res = await s.Sam.Client.GetAsync(R6Sds.WoSds(wo2211));
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"the section answers 200: {(int)res.StatusCode} {text}");
        var items = R9Calc.Items(JsonNode.Parse(text)!["items"]);
        var none = items.Single(i => (string?)i["partId"] == bare.ToString());
        Assert.Null((string?)none["sheetId"]);
        Assert.Equal(R6Sds.NoSheetText, (string?)none["noSheetText"]);
        var sup = items.Single(i => (string?)i["partId"] == old.ToString());
        Assert.Equal(current.ToString(), (string?)sup["sheetId"]);
        Assert.Equal("2026-C", (string?)sup["revisionLabel"]);
        Assert.DoesNotContain("2025-A", text, StringComparison.Ordinal);
        Assert.DoesNotContain(first.ToString(), text, StringComparison.Ordinal);

        // the history stays on the part detail for an inventory.edit holder
        var ctx = (await R9Calc.OkAsync(await s.Gwen.Client.GetAsync($"{Inv.Parts}/{old}/context"), "Gwen reads the part context")).ToJsonString();
        Assert.Contains("2025-A", ctx, StringComparison.Ordinal);

        // the missing sheet never blocks the work
        await R9Calc.OkAsync(await R12Proc.MoveAsync(s.X.AdminA, wo2211, "approve"), "approve WO-2211");
        await R9Calc.OkAsync(await R12Proc.AckAsync(s.Sam.Client, wo2211), "Sam acknowledges the safety panel");
        await R9Calc.OkAsync(await R12Proc.MoveAsync(s.Sam.Client, wo2211, "start"), "Sam starts WO-2211 with no sheet on file");
    }

    // ============================================================================ AC3

    [Fact] // SAF-64-AC3: "Paint Booth" on three chemicals: Gwen's area list shows the three with current sheet, revision and date received; an empty area shows "No chemicals recorded for this area"; the print writes one inventory.sds.list_printed; Dana's rw_sds_access for March 2027 shows the AC1 row with the user, 07:42 site-local and the work order, and exports; a user without reports.view gets 403
    public async Task SAF64_AC3_GivenPaintBooth_WhenListedPrintedAndReported_ThenRowsAndAudit()
    {
        var s = await R6Sds.WorldAsync(fx, "ac3");
        // Run 12 Gate 4 (disclosed amendment, F1037): the SDS writes need inventory.edit on all sites (F1033); the one-site Gwen becomes an all-sites editor
        var ed = await R6Sds.AllSitesEditorAsync(fx, s);
        var booth = await R6Sds.NodeAsync(fx, s.X, s.X.South, "Paint Booth");
        var empty = await R6Sds.NodeAsync(fx, s.X, s.X.South, "Wash Bay");
        var thinner = await R6Sds.PartAsync(s.X, s.I, "Lacquer thinner (QA26)", hazardous: true);
        var primer = await R6Sds.PartAsync(s.X, s.I, "Zinc primer (QA26)", hazardous: true);
        Now = R12R6.Chi(2027, 1, 18, 10);
        await R6Sds.SheetAsync(s.X.AdminA, thinner, "2024-B", "2027-01-18");
        await R6Sds.SheetAsync(s.X.AdminA, primer, "7.1", "2027-01-18");
        foreach (var p in new[] { s.Part, thinner, primer }) await R9Calc.OkAsync(await R6Sds.SetAreasAsync(ed.Client, p, booth), "use area Paint Booth");

        Now = R12R6.Chi(2027, 3, 8, 7, 42);
        // Run 12 R6 (QA set-up fix, B28): the sheet read answers the PDF bytes, which R9Calc.OkAsync cannot parse as JSON; the status is checked instead
        Assert.Equal(HttpStatusCode.OK, (await s.Sam.Client.GetAsync(R6Sds.WoSdsContent(s.Wo, s.Sheet))).StatusCode); // the AC1 access row

        Now = R12R6.Chi(2027, 3, 9, 9);
        var list = R9Calc.Items((await R9Calc.OkAsync(await s.Gwen.Client.GetAsync(R6Sds.Area(booth)), "Gwen opens the Paint Booth list"))["items"]);
        Assert.Equal(3, list.Length);
        var ipa = list.Single(i => (string?)i["partId"] == s.Part.ToString());
        Assert.Equal(s.Sheet.ToString(), (string?)ipa["sheetId"]);
        Assert.Equal("2026-C", (string?)ipa["revisionLabel"]);
        Assert.Equal("2027-01-15", (string?)ipa["receivedOn"]);
        var emptyBody = (await R9Calc.OkAsync(await s.Gwen.Client.GetAsync(R6Sds.Area(empty)), "an area with no chemical")).ToJsonString();
        Assert.Contains(R6Sds.EmptyAreaText, emptyBody, StringComparison.Ordinal);

        var before = await R12R6.AuditCountAsync(fx, s.Org, R12R6.SdsListPrinted);
        await R9Calc.OkAsync(await R9Calc.OpPostAsync(s.Gwen.Client, R6Sds.Area(booth) + "/print", null), "Gwen prints the list");
        Assert.Equal(before + 1, await R12R6.AuditCountAsync(fx, s.Org, R12R6.SdsListPrinted, booth));

        var dana = await R4P.PersonAsync(fx, s.X, "DanaRpt", [s.X.South], "reports.view", "reports.export", "inventory.view");
        var rows = await R9Calc.OkAsync(await dana.Client.GetAsync($"{R6Sds.Api}/reports/{R6Sds.Report}/rows?from=2027-03-01&to=2027-03-31"), "Dana runs rw_sds_access");
        var text = rows.ToJsonString();
        Assert.Single(R9Calc.Items(rows["items"]));
        Assert.Contains(s.Sam.Name, text, StringComparison.Ordinal);
        Assert.Contains("2027-03-08 07:42", text, StringComparison.Ordinal);
        Assert.Contains(s.Wo.ToString(), text, StringComparison.Ordinal);
        var csv = await dana.Client.GetAsync($"{R6Sds.Api}/reports/{R6Sds.Report}/export.csv?from=2027-03-01&to=2027-03-31");
        Assert.Equal(HttpStatusCode.OK, csv.StatusCode);
        Assert.Contains("2027-03-08 07:42", await csv.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        var noReports = await R4P.PersonAsync(fx, s.X, "Noor", [s.X.South], "inventory.view");
        await R9Calc.RefusedAsync(await noReports.Client.GetAsync($"{R6Sds.Api}/reports/{R6Sds.Report}/rows?from=2027-03-01&to=2027-03-31"), 403, null, null, "no reports.view");
    }

    // ============================================================================ AC4 (RS isolation)

    [Fact] // SAF-64-AC4: Bruno (Bravo administrator) gets the unknown-id 404 body on Alpha's sheet content and Alpha's area list, and the access report shows no Alpha row; NC1 Gwen reads the sheet (200), NC2 Gwen sets a use area (200)
    public async Task SAF64_AC4_GivenAlphaSheetAndArea_WhenBravoReads_Then404AndNoRow_Nc()
    {
        var s = await R6Sds.WorldAsync(fx, "ac4");
        var booth = await R6Sds.NodeAsync(fx, s.X, s.X.South, "Paint Booth");
        Now = R12R6.Chi(2027, 3, 8, 7, 42);
        // Run 12 R6 (QA set-up fix, B28): the sheet read answers PDF bytes (not JSON for R9Calc.OkAsync); the status is checked instead
        Assert.Equal(HttpStatusCode.OK, (await s.Sam.Client.GetAsync(R6Sds.WoSdsContent(s.Wo, s.Sheet))).StatusCode); // an Alpha access row
        var bravo = await R12R6.BravoAsync(fx, "sds-ac4");

        Assert.Equal(await Inv.NotFoundBodyAsync(await Inv.AttachmentContentAsync(bravo.AdminA, Guid.CreateVersion7(), Guid.CreateVersion7()), "unknown sheet"),
            await Inv.NotFoundBodyAsync(await Inv.AttachmentContentAsync(bravo.AdminA, s.Part, s.Sheet), "Bravo reads Alpha's sheet"));
        Assert.Equal(await Inv.NotFoundBodyAsync(await bravo.AdminA.GetAsync(R6Sds.Area(Guid.CreateVersion7())), "unknown area"),
            await Inv.NotFoundBodyAsync(await bravo.AdminA.GetAsync(R6Sds.Area(booth)), "Bravo reads Alpha's area"));
        Assert.Equal(await Inv.NotFoundBodyAsync(await bravo.AdminA.GetAsync(R6Sds.WoSdsContent(Guid.CreateVersion7(), Guid.CreateVersion7())), "unknown order sheet"),
            await Inv.NotFoundBodyAsync(await bravo.AdminA.GetAsync(R6Sds.WoSdsContent(s.Wo, s.Sheet)), "Bravo reads Alpha's order sheet"));
        var report = (await R9Calc.OkAsync(await bravo.AdminA.GetAsync($"{R6Sds.Api}/reports/{R6Sds.Report}/rows?from=2027-03-01&to=2027-03-31"), "Bravo runs the report")).ToJsonString();
        Assert.DoesNotContain(s.Part.ToString(), report, StringComparison.Ordinal);
        Assert.DoesNotContain(s.Wo.ToString(), report, StringComparison.Ordinal);
        Assert.Empty(R9Calc.Items(JsonNode.Parse(report)!["items"]));
        Assert.Single(await R6Sds.OpenedRowsAsync(fx, s.Org)); // Bruno's refused reads wrote no Alpha row

        var nc1 = await Inv.AttachmentContentAsync(s.Gwen.Client, s.Part, s.Sheet);
        Assert.Equal(HttpStatusCode.OK, nc1.StatusCode); // NC1
        // Run 12 Gate 4 (disclosed amendment, F1037): the SDS writes need inventory.edit on all sites (F1033); the one-site Gwen becomes an all-sites editor
        var ed = await R6Sds.AllSitesEditorAsync(fx, s);
        await R9Calc.OkAsync(await R6Sds.SetAreasAsync(ed.Client, s.Part, booth), "NC2: the all-sites editor sets the use area");
        Assert.Equal(booth.ToString(), await R6Sds.UseAreaColumnAsync(fx, s.Org, s.Part));
    }

    // ============================================================================ AC5 (RS audit)

    [Fact] // SAF-64-AC5: with inventory.sds.opened refused the read answers 500 and streams no bytes; with the writer working the read returns the sheet and the row is committed with it; a use area change with inventory.sds.updated refused leaves the part unchanged, and when it works writes the row with the part update
    public async Task SAF64_AC5_GivenAuditFails_WhenSheetReadOrAreaChanged_Then500NoBytesOrNoChange()
    {
        var s = await R6Sds.WorldAsync(fx, "ac5");
        var booth = await R6Sds.NodeAsync(fx, s.X, s.X.South, "Paint Booth");
        Now = R12R6.Chi(2027, 3, 8, 7, 42);
        var failed = await R9Calc.WithAuditRefusedAsync(fx, s.Org, R12R6.SdsOpened, () => s.Sam.Client.GetAsync(R6Sds.WoSdsContent(s.Wo, s.Sheet)));
        Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
        Assert.False(R6Sds.IsPdf(await failed.Content.ReadAsByteArrayAsync()), "no sheet bytes when the access row cannot be written");
        Assert.Empty(await R6Sds.OpenedRowsAsync(fx, s.Org));

        var ok = await s.Sam.Client.GetAsync(R6Sds.WoSdsContent(s.Wo, s.Sheet));
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.True(R6Sds.IsPdf(await ok.Content.ReadAsByteArrayAsync()), "the sheet is served");
        Assert.Single(await R6Sds.OpenedRowsAsync(fx, s.Org));

        // Run 12 Gate 4 (disclosed amendment, F1037): the SDS writes need inventory.edit on all sites (F1033); the one-site Gwen becomes an all-sites editor
        var ed = await R6Sds.AllSitesEditorAsync(fx, s);
        var refused = await R9Calc.WithAuditRefusedAsync(fx, s.Org, R12R6.SdsUpdated, () => R6Sds.SetAreasAsync(ed.Client, s.Part, booth));
        Assert.False(refused.IsSuccessStatusCode, "the use area change fails with its audit row");
        Assert.Equal(string.Empty, await R6Sds.UseAreaColumnAsync(fx, s.Org, s.Part));
        await R9Calc.OkAsync(await R6Sds.SetAreasAsync(ed.Client, s.Part, booth), "the use area change");
        Assert.Equal(booth.ToString(), await R6Sds.UseAreaColumnAsync(fx, s.Org, s.Part));
        Assert.Equal(1L, await R12R6.AuditCountAsync(fx, s.Org, R12R6.SdsUpdated, s.Part));
    }

    // ============================================================================ AC6 (RS roles)

    [Fact] // SAF-64-AC6 (F548, S22, stated condition only): an Operator and Driver user at Plant 1 has no work_orders.view (TenantProvisioning), so the safety panel SDS read answers 403 (the gap, recorded in the build notes; no baseline role change); after administrator A grants the shipped entry_supervisor template (work_orders.view) at Plant 1 it answers 200
    public async Task SAF64_AC6_GivenOperatorDriver_WhenPanelSdsRead_Then403UntilTemplateGrant()
    {
        var s = await R6Sds.WorldAsync(fx, "ac6");
        // Run 12 R6 (QA set-up fix, B28): the Operator and Driver user signs in on the R9Clk host (R2Pack.BaselinePersonAsync): Inv.Ctx.UserAsync's
        // session is on the real-clock host, where the template grant dated by the API clock (2027-03-08) is not yet in force (no assertion changes)
        var op = await R2Pack.BaselinePersonAsync(fx, s.X, BaselineRoles.OperatorDriver, "Opdrv", s.X.South);
        Now = R12R6.Chi(2027, 3, 8, 7, 45);
        await R9Calc.RefusedAsync(await op.Client.GetAsync(R6Sds.WoSds(s.Wo)), 403, null, null, "Operator and Driver reads the SDS section (gap: no work_orders.view)");
        await R12Rec.CreatedAsync(await R12Rec.InstantiateAsync(s.X.AdminA, R12R6.EntrySupervisor, op.Id, s.X.South, "Operator reads the work order safety panel (QA26)"), "the template grant");
        var items = R9Calc.Items((await R9Calc.OkAsync(await op.Client.GetAsync(R6Sds.WoSds(s.Wo)), "after the template grant"))["items"]);
        Assert.Single(items);
    }

    // ============================================================================ new write paths: validation, cross-org, replay, concurrency

    [Fact] // K-SDS2 checklist: a 41-character label, a whitespace-only label and a missing body are 422 fields_invalid; an inventory.view-only user is 403; nothing changes and no inventory.sds.updated row
    public async Task SAF64_SdsDetails_GivenInvalidOrUnauthorized_When422Or403_ThenUnchanged()
    {
        var s = await R6Sds.WorldAsync(fx, "dval");
        // Run 12 Gate 4 (disclosed amendment, F1037): the SDS writes need inventory.edit on all sites (F1033); the one-site Gwen becomes an all-sites editor
        var ed = await R6Sds.AllSitesEditorAsync(fx, s);
        var before = await R12R6.AuditCountAsync(fx, s.Org, R12R6.SdsUpdated);
        await R9Calc.RefusedAsync(await R6Sds.DetailsAsync(ed.Client, s.Part, s.Sheet, new string('R', 41), "2027-01-15"), 422, R12R6.FieldsInvalid, null, "41 characters");
        await R9Calc.RefusedAsync(await R6Sds.DetailsAsync(ed.Client, s.Part, s.Sheet, "   ", "2027-01-15"), 422, R12R6.FieldsInvalid, null, "whitespace only");
        await R9Calc.RefusedAsync(await ed.Client.SendAsync(HttpMethod.Patch, R6Sds.Details(s.Part, s.Sheet), new Dictionary<string, object?> { ["receivedOn"] = "not-a-date" }), 422, null, null, "malformed date");
        var viewer = await R4P.PersonAsync(fx, s.X, "Vic", [s.X.South], "inventory.view");
        await R9Calc.RefusedAsync(await R6Sds.DetailsAsync(viewer.Client, s.Part, s.Sheet, "2026-D", "2027-03-01"), 403, null, null, "inventory.view only");
        Assert.Equal("2026-C|2027-01-15", await R6Sds.LabelColumnAsync(fx, s.Org, s.Sheet));
        Assert.Equal(before, await R12R6.AuditCountAsync(fx, s.Org, R12R6.SdsUpdated));
    }

    [Fact] // K-SDS2/K-SDS3 cross-org (RS isolation): Bruno's sds-details and use-area writes on Alpha's part answer the unknown-id 404 body and change nothing; Gwen naming a Bravo location node answers 422 with the same body as an unknown node id (no oracle)
    public async Task SAF64_Writes_GivenOtherOrg_WhenWritten_Then404OrSame422_NoChange()
    {
        var s = await R6Sds.WorldAsync(fx, "xorg");
        // Run 12 Gate 4 (disclosed amendment, F1037): the SDS writes need inventory.edit on all sites (F1033); the one-site Gwen becomes an all-sites editor
        var ed = await R6Sds.AllSitesEditorAsync(fx, s);
        var bravo = await R12R6.BravoAsync(fx, "sds-xorg");
        var bravoNode = await R6Sds.NodeAsync(fx, bravo, bravo.Main, "Bravo Booth");
        Assert.Equal(await Inv.NotFoundBodyAsync(await R6Sds.DetailsAsync(bravo.AdminA, Guid.CreateVersion7(), Guid.CreateVersion7(), "X", "2027-01-01"), "unknown sheet"),
            await Inv.NotFoundBodyAsync(await R6Sds.DetailsAsync(bravo.AdminA, s.Part, s.Sheet, "BRAVO", "2027-01-01"), "Bravo writes Alpha's sheet details"));
        Assert.Equal(await Inv.NotFoundBodyAsync(await R6Sds.SetAreasAsync(bravo.AdminA, Guid.CreateVersion7(), bravoNode), "unknown part"),
            await Inv.NotFoundBodyAsync(await R6Sds.SetAreasAsync(bravo.AdminA, s.Part, bravoNode), "Bravo sets Alpha's use areas"));
        Assert.Equal("2026-C|2027-01-15", await R6Sds.LabelColumnAsync(fx, s.Org, s.Sheet));

        var foreign = await R9Calc.RefusedAsync(await R6Sds.SetAreasAsync(ed.Client, s.Part, bravoNode), 422, R12R6.FieldsInvalid, null, "a Bravo node");
        var unknown = await R9Calc.RefusedAsync(await R6Sds.SetAreasAsync(ed.Client, s.Part, Guid.CreateVersion7()), 422, R12R6.FieldsInvalid, null, "an unknown node");
        Assert.Equal(Strip(unknown), Strip(foreign));
        Assert.Equal(string.Empty, await R6Sds.UseAreaColumnAsync(fx, s.Org, s.Part));
        Assert.Equal(0L, await R12R6.AuditCountAsync(fx, s.Org, R12R6.SdsUpdated, s.Part));

        // the two bodies differ only by the echoed id (if any): compare with the ids and the trace id removed
        static string Strip(string body) => System.Text.RegularExpressions.Regex.Replace(body, "[0-9a-fA-F-]{32,36}|\"traceId\":\"[^\"]*\"", string.Empty);
    }

    [Fact] // K-SDS2/K-SDS3 replay and concurrency: the same sds-details operation id twice answers 200 twice and writes one inventory.sds.updated; setting the same use areas again writes no second row; two concurrent use-area changes leave one of the two sets and exactly one row per success
    public async Task SAF64_Writes_GivenReplayOrRace_WhenSent_ThenOneRowPerChange()
    {
        var s = await R6Sds.WorldAsync(fx, "replay");
        // Run 12 Gate 4 (disclosed amendment, F1037): the SDS writes need inventory.edit on all sites (F1033); the one-site Gwen becomes an all-sites editor
        var ed = await R6Sds.AllSitesEditorAsync(fx, s);
        var booth = await R6Sds.NodeAsync(fx, s.X, s.X.South, "Paint Booth");
        var bay = await R6Sds.NodeAsync(fx, s.X, s.X.South, "Wash Bay");
        var before = await R12R6.AuditCountAsync(fx, s.Org, R12R6.SdsUpdated, s.Sheet);
        var op = Guid.NewGuid().ToString();
        await R9Calc.OkAsync(await R6Sds.DetailsAsync(ed.Client, s.Part, s.Sheet, "2026-D", "2027-03-01", op), "first");
        await R9Calc.OkAsync(await R6Sds.DetailsAsync(ed.Client, s.Part, s.Sheet, "2026-D", "2027-03-01", op), "replay");
        Assert.Equal(before + 1, await R12R6.AuditCountAsync(fx, s.Org, R12R6.SdsUpdated, s.Sheet));
        Assert.Equal("2026-D|2027-03-01", await R6Sds.LabelColumnAsync(fx, s.Org, s.Sheet));

        await R9Calc.OkAsync(await R6Sds.SetAreasAsync(ed.Client, s.Part, booth), "set Paint Booth");
        await R9Calc.OkAsync(await R6Sds.SetAreasAsync(ed.Client, s.Part, booth), "the same set again");
        Assert.Equal(1L, await R12R6.AuditCountAsync(fx, s.Org, R12R6.SdsUpdated, s.Part));

        var both = await Task.WhenAll(R6Sds.SetAreasAsync(ed.Client, s.Part, bay), R6Sds.SetAreasAsync(s.X.AdminA, s.Part, booth, bay));
        Assert.All(both, r => Assert.True(r.StatusCode is HttpStatusCode.OK or HttpStatusCode.Conflict, $"200 or 409: {(int)r.StatusCode}"));
        var wins = both.Count(r => r.StatusCode == HttpStatusCode.OK);
        Assert.True(wins >= 1, "at least one change lands");
        var column = await R6Sds.UseAreaColumnAsync(fx, s.Org, s.Part);
        Assert.Contains(column, new[] { bay.ToString(), $"{booth},{bay}" });
        Assert.Equal(1L + wins, await R12R6.AuditCountAsync(fx, s.Org, R12R6.SdsUpdated, s.Part));
    }
}
