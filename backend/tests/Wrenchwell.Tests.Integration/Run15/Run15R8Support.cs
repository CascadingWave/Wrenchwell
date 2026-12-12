using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run5;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;
using E = Wrenchwell.Tests.Integration.Run15.R15e;
using F6 = Wrenchwell.Tests.Integration.Run15.R15f;

namespace Wrenchwell.Tests.Integration.Run15;

/// <summary>
/// Run 15 round R8 QA helpers (Pack D Food F2: FDA-46..57; Functional Spec PackD R8 sections 1 to 14; rc_R8; Addendum PD16, PD27, PD29, PD32, RC4;
/// decision register F1600..F1704), written red first: every new route is JSON over HTTP, every new column or row is read through to_jsonb or
/// SQL text, so the project compiles before the round exists. RC4: R8 reads the R5 to R7 names FROM THE CODE AS BUILT (one file food/food.pack.json,
/// version read from the file; the /inventory/calibration routes; record types fda_corrective_action, fda_correction, fda_record_review; the
/// pack_food_* report sources, F1612; the packet route POST /exports {kind record_packet, entityType} (spec O4: the spec's /reports/packets is
/// the as-built /exports). Synthetic data only; fixed calendar dates only (2027, the R9Clk mutable clock). A date the DATABASE clock stamps (a
/// pack record's created_at) is never compared with a fixed date: it is read back from the row (today is a month boundary). QA contracts (each
/// lives here once; the Developer honours them or raises them at Gate 4):
/// H1. World: R15e.WorldAsync / R15f.CalWorldAsync (Alpha at 2027-03-02 09:00 America/Chicago; Plant 1 = x.South with Food on; Plant 2 = x.Main,
///     Food off unless said). The entries' people map to the built fixtures: Elena = Priya (administrator A), Sam = Dana (administrator B), Tom /
///     Lena / Rita = R15g.PeopleAsync persons, Nadia = Bravo (R15e.BravoAsync), Ravi (staff Auditor) = a Read-only/Auditor baseline user.
/// H2. Record quality (FDA-46, spec 3.1.1, 4.1): the Food work-record layouts' occurrence block names margin_setting food.late_margin_minutes
///     (default 60, data), future_tolerance_minutes 5 and the reason field late_reason. Refusals are the AS-BUILT layout codes
///     occurrence_late_reason_required (422 with lateMarginMinutes) and occurrence_future_time (422). The stored row (to_jsonb pack_record) carries
///     occurred_at, late_entry, late_reason. X-Client-Time is evidence only: audit.audit_event.client_time of the create row.
/// H3. Print (FDA-47, FDA-48, spec 3.3): GET /pack-records/{id}/print gains facilityName, facilityAddress, occurredAtSite, recordedAtSite,
///     performerNamePrinted and performerInitials (Food records only; other packs unchanged). Initials (food.show_initials, setting through the
///     R6 food settings routes, two administrators) = first letter of the first and the last token of the stored printed name, upper case.
/// H4. Calibration CSV (FDA-48): GET /inventory/calibration/export.csv keeps the eleven existing columns in order and appends facility_name,
///     facility_address, occurred_at_site, recorded_at_site, performer at the END only where Food is on at the filtered site.
/// H5. Retention (FDA-49, FDA-50): the record retention panel GET /pack-records/{id}/retention shows a retain-until date (any key containing
///     "retainUntil"), the citation and the word unverified; stamps are rules.retention_stamp rows (R6Ret.StampsAsync "yyyy-MM-dd|status");
///     the pass is R2Pack.PassAsync. The calibration slot 1 applies only to assets of the class pack item food.monitoring_instrument.
/// H6. Packet (FDA-52): kind instrument = POST /exports {kind record_packet, entityType instrument, packetKind instrument, entityId asset}; the
///     ZIP is read through R15h.PacketZipAsync. Unknown / foreign-site / foreign-org answer the SAME 404 body; a caller without records.export
///     who can read the instrument may answer 403 (FX15-9: the as-built rights refusal of the Safety kinds) or that 404.
/// H7. Import (FDA-53): kind food_outside_records through POST /imports, dry-run and commit (R5Imports); a row whose record_kind (or any column)
///     names a Food regulated type is a row error regulated_type_not_importable; created rows are fda_imported_record (regulated false) with
///     source_ref batch:&lt;batch&gt;:&lt;row&gt;.
/// H8. Reports (FDA-54): codes food.sanitation_vs_due, food.corrective_actions, food.review_tasks (sources pack_food_*, F1612) beside the R5/R6
///     codes; GET /reports/compliance list items carry formulaText and definitionVersion; GET /reports/{code}/rows?siteId= answers {items}.
/// H9. Floor (FDA-55): GET /food/floor?siteId= answers {items:[{kind, title, assetId?, dueAt?, state, link}]}; pack off, an invisible site or a
///     foreign site = the unknown-site 404 body.
/// H10. Guards (FDA-56): at a Food-on site the calibration record writers refuse a non-person 403 regulated_action_person_only and the
///     instrument flag 403 protected_attribute_person_only, each with ONE refusal row: food.action.refused (approve keeps its as-built
///     records.regulatedaction.refused row since R6, F1690; either event counts, exactly one per attempt). Food off: today's behaviour.
/// H11. Pack-off (FDA-57): PackBlockKinds open_review_task (new) beside open_regulated_record; the switch refusal is 409 pack_switch_blocked
///     with items [{kind, ...}] and one config.pack_switch.blocked row per refused request.
/// </summary>
public static class R15h
{
    private const string V1 = "/api/v1";
    public const string PackRecords = V1 + "/pack-records";
    public const string Calibration = V1 + "/inventory/calibration";
    public const string CalibrationCsv = Calibration + "/export.csv";
    public const string Floor = V1 + "/food/floor";
    public const string Exports = V1 + "/exports";
    public const string Compliance = V1 + "/reports/compliance";

    // content (spec 3.1, 3.4, 3.6)
    public const string LateMargin = "food.late_margin_minutes";
    public const string ShowInitials = "food.show_initials";
    public const string OutsideType = "fda_outside_record";
    public const string ImportedType = "fda_imported_record";
    public const string ImportKind = "food_outside_records";
    public const string UseDiscontinued = "use_discontinued_on";
    public const string InstrumentClassItem = "food.monitoring_instrument";
    public const string InstrumentKind = "instrument";
    public const string RepSanitation = "food.sanitation_vs_due";
    public const string RepCorrective = "food.corrective_actions";
    public const string RepReviews = "food.review_tasks";

    // codes
    public const string LateCode = "occurrence_late_reason_required";
    public const string FutureCode = "occurrence_future_time";
    public const string NotImportable = "regulated_type_not_importable";
    public const string BelowFloor = "retention_below_floor";
    public const string SwitchBlocked = "pack_switch_blocked";
    public const string OpenReviewTask = "open_review_task";
    public const string OpenRegulatedRecord = "open_regulated_record";

    // events
    public const string FoodRefused = "food.action.refused";
    public const string RegulatedRefused = "records.regulatedaction.refused";
    public const string SwitchBlockedEvent = "config.pack_switch.blocked";
    public const string PacketCreated = "reporting.packet.created";

    /// <summary>The eleven existing calibration CSV columns, in order (CalibrationService.ExportCsvAsync as built).</summary>
    public static readonly string[] CsvColumns =
        ["Record", "State", "Instrument tag", "Instrument", "Site", "Class", "Performed on", "Result", "Next due", "Calibration status", "Follow-up work order"];

    public static readonly string[] FacilityColumns = ["facility_name", "facility_address", "occurred_at_site", "recorded_at_site", "performer"];

    // ------------------------------------------------------------------------------------------- generic


    public static DateOnly SiteDate(DateTimeOffset t) => Wrenchwell.Modules.Tenancy.Contracts.SiteDateMath.ToSiteLocalDate(t, Chicago);

    public static async Task<string> TextAsync(HttpResponseMessage r) => await r.Content.ReadAsStringAsync();

    public static Task<HttpResponseMessage> PostWithAsync(ApiClient c, string path, object body, IDictionary<string, string> headers)
    {
        var h = new Dictionary<string, string>(headers) { [R9Calc.OpHeader] = Guid.NewGuid().ToString() };
        return c.PostAsync(path, body, h);
    }

    /// <summary>A machine client for <paramref name="key"/> (a fresh one per request: the operation-id header is per client).</summary>
    public static HttpClient Machine(TestDatabase fx, string key) => R4P.Machine(fx, key);

    public static Task<HttpResponseMessage> MachinePostAsync(TestDatabase fx, string key, string path, object body)
    {
        var http = Machine(fx, key);
        return System.Net.Http.Json.HttpClientJsonExtensions.PostAsJsonAsync(http, path, body);
    }

    public static Task<HttpResponseMessage> MachinePutAsync(TestDatabase fx, string key, string path, object body)
    {
        var http = Machine(fx, key);
        return System.Net.Http.Json.HttpClientJsonExtensions.PutAsJsonAsync(http, path, body);
    }

    /// <summary>Exactly one refusal row (H10) between <paramref name="before"/> and now, across food.action.refused and records.regulatedaction.refused.</summary>
    public static async Task<long> RefusalRowsAsync(TestDatabase fx, Guid org) =>
        await E.AuditAsync(fx, org, FoodRefused) + await E.AuditAsync(fx, org, RegulatedRefused);

    public static Task<string> SiteNameAsync(TestDatabase fx, Guid org, Guid site) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT coalesce((SELECT name FROM app.location_node WHERE id = @s), '')", ("s", site)));

    public static Task<string> SiteCodeAsync(TestDatabase fx, Guid org, Guid site) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT coalesce(to_jsonb(l) ->> 'code', to_jsonb(l) ->> 'short_code', l.name) FROM app.location_node l WHERE l.id = @s", ("s", site)));

    /// <summary>"yyyy-MM-dd" site date of the stored created_at of a row (DB truth; never the run date).</summary>
    public static async Task<DateOnly> CreatedSiteDateAsync(TestDatabase fx, Guid org, string table, Guid id)
    {
        var text = await fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, $"SELECT to_char(created_at AT TIME ZONE 'America/Chicago', 'YYYY-MM-DD') FROM app.{table} WHERE id = @i", ("i", id)));
        return DateOnly.ParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture);
    }

    public static Task<List<string>> StampsAsync(TestDatabase fx, Guid org, Guid record) => Run12.R6Ret.StampsAsync(fx, org, record);

    // ------------------------------------------------------------------------------------------- records (H2)

    /// <summary>A corrective action body (fields as built, R15g) with an optional late reason.</summary>
    public static Dictionary<string, object?> CaBody(E.W w, string title, DateTimeOffset foundAt, string? lateReason = null)
    {
        var fields = R15g.CaFields(foundAt);
        if (lateReason is not null) fields["late_reason"] = lateReason;
        return R15g.Body(w, R15g.CaType, title, fields);
    }

    public static Task<JsonObject> RowAsync(TestDatabase fx, Guid org, Guid id) => R15.RowAsync(fx, org, "pack_record", id);

    public static Task<long> TitledAsync(TestDatabase fx, Guid org, string title) => fx.CountAsync(org, "SELECT count(*) FROM app.pack_record WHERE title = @t", ("t", title));

    // ------------------------------------------------------------------------------------------- calibration (H4, H5, H10)

    /// <summary>The Food monitoring instrument class of the organization (provisioned by the switch-on, R6).</summary>
    public static async Task<Guid> InstrumentClassAsync(TestDatabase fx, E.W w)
    {
        var ids = await fx.AsAppAsync(w.Org, c => Sql.RowsAsync(c, """
            SELECT id::text FROM app.asset_class c WHERE to_jsonb(c) ->> 'pack_item_code' = @p OR name = @n ORDER BY created_at
            """, ("p", E.C(w, InstrumentClassItem)), ("n", F6.InstrumentClass)));
        Assert.True(ids.Count >= 1, "R6 (FDA-24): the switch-on provisioned the class Food monitoring instrument");
        return Guid.Parse(ids[0]);
    }

    /// <summary>A measuring instrument in the Food monitoring instrument class at <paramref name="site"/> (default Plant 1).</summary>
    public static async Task<R6Q.AssetRef> FoodInstrumentAsync(TestDatabase fx, E.W w, string tag, Guid? site = null)
    {
        var a = await E.AssetAsync(fx, w, "Probe thermometer " + tag, tag, site, await InstrumentClassAsync(fx, w));
        await R9Calc.OkAsync(await Inv.SetInstrumentAsync(w.Priya, a.Id), "flag the measuring instrument " + tag);
        return a;
    }

    /// <summary>A pass calibration recorded by Priya (performer Priya) and approved by Dana; its id.</summary>
    public static async Task<Guid> ApprovedAsync(E.W w, Guid asset, Guid ref01)
    {
        var id = await F6.RecordOkAsync(w.Priya, F6.PassBody(asset, w.PriyaId, ref01));
        await R9Calc.OkAsync(await F6.ApproveAsync(w.Dana, id), "Dana approves the calibration");
        return id;
    }

    public static async Task<(string[] Header, List<string[]> Rows, string Text)> CsvAsync(ApiClient c, Guid? site, Guid? asset = null)
    {
        var path = CalibrationCsv + "?" + (site is { } s ? $"siteId={s}&" : string.Empty) + (asset is { } a ? $"assetId={a}" : string.Empty);
        var res = await c.GetAsync(path.TrimEnd('&', '?'));
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"GET calibration CSV: 200, got {(int)res.StatusCode}: {text}");
        var lines = text.Replace("\r", string.Empty, StringComparison.Ordinal).TrimStart('﻿').Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Where(l => !l.StartsWith('#')).ToList();
        Assert.True(lines.Count >= 1, "the CSV has a header line");
        return (SplitCsv(lines[0]), [.. lines.Skip(1).Select(SplitCsv)], text);
    }

    public static string[] SplitCsv(string line)
    {
        var cells = new List<string>();
        var sb = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < line.Length; i++)
        {
            var ch = line[i];
            if (quoted)
            {
                if (ch == '"' && i + 1 < line.Length && line[i + 1] == '"') { sb.Append('"'); i++; }
                else if (ch == '"') quoted = false;
                else sb.Append(ch);
            }
            else if (ch == '"') quoted = true;
            else if (ch == ',') { cells.Add(sb.ToString()); sb.Clear(); }
            else sb.Append(ch);
        }

        cells.Add(sb.ToString());
        return [.. cells];
    }

    // ------------------------------------------------------------------------------------------- packets (H6)

    public static Dictionary<string, object?> PacketBody(string kind, Guid entity, string? from = null, string? to = null) => new()
    {
        ["kind"] = "record_packet", ["entityType"] = kind, ["packetKind"] = kind, ["entityId"] = entity, ["from"] = from, ["to"] = to,
        ["formats"] = new[] { "readable", "electronic" }, ["deliveredTo"] = null, ["cover"] = true,
    };

    public static Task<HttpResponseMessage> PacketAsync(ApiClient c, string kind, Guid entity, string? from = null, string? to = null, string? op = null) =>
        R9Calc.OpPostAsync(c, Exports, PacketBody(kind, entity, from, to), op);

    /// <summary>Requests a packet, runs the queue (bounded) and answers the job and every ZIP entry as text (null when it did not get ready).</summary>
    public static async Task<(JsonObject Job, Dictionary<string, string>? Files)> PacketZipAsync(Guid org, ApiClient c, string kind, Guid entity, string? from = null, string? to = null)
    {
        var res = await PacketAsync(c, kind, entity, from, to);
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode is HttpStatusCode.OK or HttpStatusCode.Accepted or HttpStatusCode.Created, $"the {kind} packet request: 2xx, got {(int)res.StatusCode}: {text}");
        var id = R9Calc.Id(JsonNode.Parse(text));
        JsonObject job = [];
        for (var i = 0; i < 10; i++)
        {
            await Wrenchwell.Tests.Integration.Run9.R7.RunQueueAsync(org);
            job = await R9Calc.OkAsync(await c.GetAsync($"{Exports}/{id}"), "GET the packet job");
            if (Run6.R4Fix.IsReady(job) || Run6.R4Fix.IsFailed(job)) break;
        }

        if (!Run6.R4Fix.IsReady(job)) return (job, null);
        var file = await c.GetAsync($"{Exports}/{id}/file");
        Assert.True(file.StatusCode == HttpStatusCode.OK, $"the packet file: 200, got {(int)file.StatusCode}");
        var zip = await Run6.R4Fix.UnzipAsync(await file.Content.ReadAsByteArrayAsync());
        return (job, zip.ToDictionary(z => z.Key, z => Encoding.UTF8.GetString(z.Value), StringComparer.Ordinal));
    }

    // ------------------------------------------------------------------------------------------- import (H7)

    public const string ImportHeader = "external_key,site_code,record_kind,location,owner,reference,source_system,original_record_date,description";

    public static string ImportRow(string key, string site, string kind, string reference, string date = "2025-06-10") =>
        $"{key},{site},{kind},Lab LIMS shelf 3,QA Lab,{reference},Old CMMS,{date},Cooler log carried over (synthetic)";

    // ------------------------------------------------------------------------------------------- reports, floor (H8, H9)

    public static Task<HttpResponseMessage> FloorAsync(ApiClient c, Guid site) => c.GetAsync($"{Floor}?siteId={site}");

    public static async Task<JsonObject[]> FloorItemsAsync(ApiClient c, Guid site) => R9Calc.Items((await R9Calc.OkAsync(await FloorAsync(c, site), "GET the floor list"))["items"]);

    public static async Task<JsonObject?> ListItemAsync(ApiClient c, string code) =>
        (await R9Calc.ListAsync(c, Compliance)).FirstOrDefault(i => R9Calc.S(i, "code") == code);

    // ------------------------------------------------------------------------------------------- pack-off (H11)

    public static Task<HttpResponseMessage> OffAsync(ApiClient c, E.W w, Guid site, string reason = "Closing line 2") =>
        R12Pack.SwitchAsync(c, w.PackId, "off", site, reason);

    /// <summary>The kinds of the items of a 409 pack_switch_blocked body.</summary>
    public static List<string> BlockKinds(string body)
    {
        var node = JsonNode.Parse(body);
        var kinds = new List<string>();
        void Walk(JsonNode? n)
        {
            switch (n)
            {
                case JsonObject o:
                    if (o["kind"] is JsonValue v && v.TryGetValue<string>(out var k)) kinds.Add(k);
                    foreach (var p in o) Walk(p.Value);
                    break;
                case JsonArray a:
                    foreach (var e in a) Walk(e);
                    break;
            }
        }

        Walk(node);
        return kinds;
    }

    /// <summary>The open food review tasks of the organization (database truth): id text.</summary>
    public static async Task<List<Guid>> OpenFoodTasksAsync(TestDatabase fx, E.W w) =>
        [.. (await fx.AsAppAsync(w.Org, c => Sql.RowsAsync(c, """
            SELECT k.id::text FROM app.review_task k JOIN app.review_task_template t ON t.id = k.template_id WHERE k.state = 'open' AND t.pack_code = @p
            """, ("p", w.Code)))).Select(Guid.Parse)];

    public static async Task CancelFoodTasksAsync(TestDatabase fx, E.W w)
    {
        foreach (var t in await OpenFoodTasksAsync(fx, w))
            await R9Calc.OkAsync(await R9Calc.OpPostAsync(w.Priya, $"{ReviewTasks}/{t}/cancel", new { reason = "Line 2 closed; no review needed (QA)" }), "cancel the review task");
    }
}
