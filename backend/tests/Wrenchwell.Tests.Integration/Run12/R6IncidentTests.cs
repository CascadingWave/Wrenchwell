using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 R6 incident helpers (QA26; SAF-11, SAF-65; reusable by the SAF-66/67 tests). Seams (QA26 assumptions; the Developer honours them or
/// raises them):
/// K-INC1. safety_incident fields (entry SAF-11 Design, layout 1): incident_type (list, required), severity (list), occurred_at (datetime: an
///         ISO instant with offset; the view returns the stored UTC instant), what_happened (text max 2000), immediate_action (text max 1000),
///         people_involved (text max 500), investigator (user_ref), findings (text max 4000); detail_only on the four text fields; statuses open,
///         investigating, closed. Title carries the INC-nnnn reference. No medical, diagnosis or injury_detail field code.
/// K-INC2. Lists (config_lists, F-SAF-11c): the two lists are app.config_list rows of the organization seeded at switch-on; app.config_list has
///         no code column on disk, so tests find the incident type list as the GET /config/lists item whose values hold unexpected_energization
///         and near_miss, and the severity list as the one holding minor, moderate and serious. An administrator adds a value with POST
///         /config/lists/{id}/values {code, label} and deactivates one with POST /config/values/{id}/deactivate {note} (configuration.edit,
///         existing routes). A new record with an inactive code answers 422 fields_invalid "incident_type must be one of the active values"; a
///         record that already holds it keeps and shows it.
/// K-INC3. Length cap: what_happened over 2000 characters answers 422 fields_invalid "what_happened allows up to 2000 characters".
/// K-INC4. Leadership page (SAF-11-AC3, S25, F541): GET /reports/operations?siteId= (RPT-20) shows a tile titled "Open incidents" with the
///         count of open incidents the viewer may see, only to viewers who pass the incident visibility rule; everyone else keeps a stopgap tile
///         whose title contains "Safety concerns open" (requests flagged safety concern) with no incident count; the old title "Safety pack
///         incident log not set up" is not shown once the type is registered. The page is not offered to the Technician baseline (RPT-19 D2), so
///         the AC3 viewers are Supervisor / Administrator baselines (assumption).
/// K-INC5. Person-only create (F502): PackRecordService.CreateAsync for safety_incident by every non-person actor answers 403
///         regulated_action_person_only with exactly one records.regulatedaction.refused row (R12Rec.OneRefusalAsync), never human_only.
/// K-INC6. recorded_at is the record's created_at, the database clock (R12Rec.IsDbClock), not the API clock; the entry's "14:05Z" is the API
///         instant of the request and is asserted only as the DB-clock rule (assumption, regulated timestamp rule).
/// </summary>
public static class R6Inc
{
    public const string Title7 = "INC-0007";
    public const string WhatHappened = "Press cycled during die change";
    public const string ImmediateAction = "Press isolated, area cleared";
    public const string PeopleInvolved = "Die setter (A shift)";
    public const string UnexpectedEnergization = "unexpected_energization";
    public const string ChemicalRelease = "chemical_release";
    public const string Other = "other";
    public const string Serious = "serious";
    public const string InactiveText = "incident_type must be one of the active values";
    public const string TooLongText = "what_happened allows up to 2000 characters";
    public static readonly string[] FreeText = ["what_happened", "immediate_action", "people_involved", "findings"];

    public static string ConfigLists => R12R6.V1 + "/config/lists";

    public static string Operations => R12R6.V1 + "/reports/operations";

    /// <summary>2027-05-12 21:40 New York (EDT): the AC1 occurred-at, 2027-05-13T01:40Z.</summary>
    public static readonly DateTimeOffset Occurred = R12R6.Nyc(2027, 5, 12, 21, 40);

    /// <summary>2027-05-13 10:05 New York: the AC1 create instant (14:05Z).</summary>
    public static readonly DateTimeOffset Created = R12R6.Nyc(2027, 5, 13, 10, 5);

    public static Dictionary<string, object?> IncidentFields(string type = UnexpectedEnergization, string severity = Serious, DateTimeOffset? occurredAt = null,
        string? what = WhatHappened, string? action = ImmediateAction, string? people = PeopleInvolved, Action<Dictionary<string, object?>>? change = null)
    {
        var f = new Dictionary<string, object?>
        {
            ["incident_type"] = type, ["severity"] = severity,
            ["occurred_at"] = (occurredAt ?? Occurred).ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture),
            ["what_happened"] = what, ["immediate_action"] = action, ["people_involved"] = people,
        };
        change?.Invoke(f);
        return f;
    }

    public static Dictionary<string, object?> IncidentBody(Guid site, string title = Title7, Dictionary<string, object?>? fields = null, Guid? asset = null) =>
        R12R6.Body(R12R6.Incident, site, title, fields ?? IncidentFields(), asset);

    public static Task<HttpResponseMessage> CreateIncidentAsync(ApiClient c, Guid site, string title = Title7, Dictionary<string, object?>? fields = null, Guid? asset = null, string? op = null) =>
        R12R6.CreateAsync(c, IncidentBody(site, title, fields, asset), op);

    public static async Task<Guid> IncidentAsync(ApiClient c, Guid site, string title = Title7, Dictionary<string, object?>? fields = null, Guid? asset = null) =>
        R9Calc.Id(await R12Rec.CreatedAsync(await CreateIncidentAsync(c, site, title, fields, asset), $"create {title}"));

    // ------------------------------------------------------------------------------------------- lists (K-INC2)

    private static IEnumerable<JsonObject> Arr(JsonNode? n) =>
        n is JsonArray a ? a.OfType<JsonObject>() : n is JsonObject o && o["items"] is JsonArray i ? i.OfType<JsonObject>() : [];

    /// <summary>The configuration list (id, values code->(id, active)) whose values include every one of <paramref name="codes"/>.</summary>
    public static async Task<(Guid Id, Dictionary<string, (Guid Id, bool Active)> Values)> ListAsync(ApiClient admin, params string[] codes)
    {
        var res = await admin.GetAsync(ConfigLists);
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"GET /config/lists: {(int)res.StatusCode} {text}");
        foreach (var l in Arr(JsonNode.Parse(text)))
        {
            var values = Arr(l["values"]).ToDictionary(v => (string)v["code"]!, v => (Guid.Parse((string)v["id"]!), (bool?)v["active"] ?? true));
            if (codes.All(values.ContainsKey)) return (Guid.Parse((string)l["id"]!), values);
        }

        Assert.Fail($"K-INC2: a configuration list holding {string.Join(", ", codes)} is seeded for the organization at switch-on (config_lists)");
        return default;
    }

    public static Task<(Guid Id, Dictionary<string, (Guid Id, bool Active)> Values)> TypeListAsync(ApiClient admin) => ListAsync(admin, UnexpectedEnergization, "near_miss");

    public static Task<HttpResponseMessage> AddValueAsync(ApiClient admin, Guid list, string code, string label) =>
        R9Calc.OpPostAsync(admin, $"{ConfigLists}/{list}/values", new Dictionary<string, object?> { ["code"] = code, ["label"] = label, ["sortOrder"] = null, ["note"] = "QA26" });

    public static Task<HttpResponseMessage> DeactivateAsync(ApiClient admin, Guid value) =>
        R9Calc.OpPostAsync(admin, $"{R12R6.V1}/config/values/{value}/deactivate", new Dictionary<string, object?> { ["note"] = "No longer used (QA26)" });

    // ------------------------------------------------------------------------------------------- reads

    public static async Task<JsonObject> ReadAsync(ApiClient c, Guid id, string what) => await R9Calc.OkAsync(await R12R6.GetAsync(c, id), what);

    public static async Task<JsonObject[]> IncidentListAsync(ApiClient c) => await R12R6.ListAsync(c, R12R6.Incident);

    public static async Task<JsonObject> OpsAsync(ApiClient c, Guid site) => await R9Calc.OkAsync(await c.GetAsync($"{Operations}?siteId={site}"), "GET the operations leader page");

    public static IEnumerable<JsonObject> Tiles(JsonObject page) => Arr(page["tiles"]);

    /// <summary>The audit rows written after <paramref name="seq"/> naming <paramref name="record"/> as entity or in the payload.</summary>
    /// <summary>
    /// Run 12 R6 (Developer ruling F963): the audit rows in (from, to] as "action|entity_type|entity ({id} when the asked id, other, or empty)|the
    /// new_value keys|whether new_value names the asked id": the masked-row comparison of the amended Run 9 PEN-32-AC1 (R4VisibilityTests).
    /// </summary>
    public static Task<List<string>> MaskedRowsAsync(TestDatabase fx, Guid org, long from, long to, Guid asked) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT action || '|' || coalesce(entity_type, '') || '|' || (CASE WHEN entity_id IS NULL THEN '' WHEN entity_id = @a THEN '{id}' ELSE 'other' END) || '|'
                || (CASE WHEN jsonb_typeof(new_value) = 'object' THEN (SELECT coalesce(string_agg(k, ',' ORDER BY k), '') FROM jsonb_object_keys(new_value) k) ELSE '' END)
                || '|' || (strpos(coalesce(new_value::text, ''), @t) > 0)::text FROM audit.audit_event WHERE seq > @f AND seq <= @to ORDER BY seq
            """, ("a", asked), ("t", asked.ToString()), ("f", from), ("to", to)));

    public static Task<long> RowsNamingAsync(TestDatabase fx, Guid org, long seq, Guid record) =>
        fx.CountAsync(org, "SELECT count(*) FROM audit.audit_event WHERE seq > @s AND (entity_id = @r OR coalesce(new_value::text, '') LIKE '%' || @t || '%')",
            ("s", seq), ("r", record), ("t", record.ToString()));
}

/// <summary>
/// Run 12 R6 (QA26, red first): SAF-11 incident and near-miss log (Functional Spec Safety R6 sections 2, 3, 5, 8; Addendum S5a, S21, S25, S27,
/// S33, S42; forks F502, F538, F541). Contract: R12R6Support.cs K1 to K7 and R6Inc K-INC1 to K-INC6. Red today: no safety_incident type, no
/// list field kind, no config_lists, no incident tile.
/// </summary>
public sealed class R6IncidentTests(TestDatabase fx)
{
    private sealed record Ctx(R12R6.World W, Guid Press4, Guid Wo1042);

    /// <summary>Alpha at the switch-on date; Press 4 at Plant 2 with WO-1042 on it.</summary>
    private async Task<Ctx> SetupAsync(string key)
    {
        var w = await R12R6.WorldAsync(fx, key);
        var press4 = await R2Pack.AssetAsync(fx, w.X, w.Plant2, "Press 4", "PR4");
        var wo = await R12Proc.OrderOnAsync(fx, w.X, press4, "WO-1042 die change on press 4");
        return new Ctx(w, press4, wo);
    }

    // ============================================================================ AC1

    [Fact] // SAF-11-AC1: Dana creates INC-0007 at Plant 2 (New York) on 2027-05-13 10:05 local, occurred 2027-05-12 21:40 local: open, occurred_at 2027-05-13T01:40Z, recorded_at the database clock, site Plant 2, asset Press 4, one work order link, records.packrecord.created
    public async Task SAF11_AC1_GivenDana_WhenIncidentCreated_ThenF1FieldsStored()
    {
        var c = await SetupAsync("11ac1");
        Now = R6Inc.Created;
        var made = await R12Rec.CreatedAsync(await R6Inc.CreateIncidentAsync(c.W.Dana.Client, c.W.Plant2, asset: c.Press4), "Dana creates INC-0007");
        var id = R9Calc.Id(made);
        var db = await R12Rec.DbNowAsync(fx);
        await R12Rec.CreatedAsync(await R12Rec.LinkAsync(c.W.Dana.Client, id, "work_order", c.Wo1042), "Dana links WO-1042");

        var rec = await R6Inc.ReadAsync(c.W.Dana.Client, id, "Dana reads INC-0007");
        Assert.Equal("open", R9Calc.S(rec, "status"));
        Assert.Equal(c.W.Plant2.ToString(), R9Calc.S(rec, "siteId"));
        Assert.Equal(c.Press4.ToString(), R9Calc.S(rec, "assetId"));
        var occurred = R2Pack.Field(rec, "occurred_at");
        Assert.True(occurred is not null && DateTimeOffset.Parse(occurred, CultureInfo.InvariantCulture) == new DateTimeOffset(2027, 5, 13, 1, 40, 0, TimeSpan.Zero),
            $"occurred_at is the instant 2027-05-13T01:40Z (21:40 EDT): {occurred}");
        Assert.Equal(R6Inc.UnexpectedEnergization, R2Pack.Field(rec, "incident_type"));
        Assert.Equal(R6Inc.Serious, R2Pack.Field(rec, "severity"));
        Assert.Equal(R6Inc.WhatHappened, R2Pack.Field(rec, "what_happened"));
        var created = new DateTimeOffset(DateTime.SpecifyKind(await fx.AsAppAsync(c.W.Org, x => Sql.ScalarAsync<DateTime>(x, "SELECT created_at FROM app.pack_record WHERE id = @i", ("i", id))), DateTimeKind.Utc));
        R12Rec.IsDbClock(created, db, R6Inc.Created.AddDays(-400), "recorded_at (created_at, K-INC6)");
        var links = await R12Rec.LinksAsync(c.W.Dana.Client, id);
        Assert.Single(links, l => R9Calc.S(l, "linkKind") == "work_order" && R9Calc.S(l, "targetId") == c.Wo1042.ToString());
        Assert.Equal(1L, await R12R6.AuditCountAsync(fx, c.W.Org, R12R6.PackCreated, id));
    }

    // ============================================================================ AC2

    [Fact] // SAF-11-AC2: Alex adds chemical_release (2027-05-14) and deactivates other (2027-06-01): chemical_release 201; other after 06-01 422 fields_invalid "incident_type must be one of the active values"; 2001 characters 422 "what_happened allows up to 2000 characters"; the older record holding other still shows it
    public async Task SAF11_AC2_GivenAdminExtendedList_WhenCreating_ThenActiveValuesAndCapEnforced()
    {
        var c = await SetupAsync("11ac2");
        Now = R12R6.Nyc(2027, 5, 13, 11);
        var older = await R6Inc.IncidentAsync(c.W.Dana.Client, c.W.Plant2, "INC-0005", R6Inc.IncidentFields(R6Inc.Other));
        Now = R12R6.Nyc(2027, 5, 14, 9);
        var list = await R6Inc.TypeListAsync(c.W.Alex);
        await R9Calc.OkAsync(await R6Inc.AddValueAsync(c.W.Alex, list.Id, R6Inc.ChemicalRelease, "Chemical release"), "Alex adds Chemical release");
        Now = R12R6.Nyc(2027, 5, 20, 9);
        var chem = await R6Inc.CreateIncidentAsync(c.W.Dana.Client, c.W.Plant2, "INC-0010", R6Inc.IncidentFields(R6Inc.ChemicalRelease));
        Assert.Equal(HttpStatusCode.Created, chem.StatusCode);

        Now = R12R6.Nyc(2027, 6, 1, 9);
        list = await R6Inc.TypeListAsync(c.W.Alex);
        await R9Calc.OkAsync(await R6Inc.DeactivateAsync(c.W.Alex, list.Values[R6Inc.Other].Id), "Alex deactivates other");
        Now = R12R6.Nyc(2027, 6, 2, 9);
        var before = await R12R6.RecordsOfTypeAsync(fx, c.W.Org, R12R6.Incident);
        await R9Calc.RefusedAsync(await R6Inc.CreateIncidentAsync(c.W.Dana.Client, c.W.Plant2, "INC-0011", R6Inc.IncidentFields(R6Inc.Other)), 422, R12R6.FieldsInvalid,
            R6Inc.InactiveText, "a deactivated type on a new record");
        await R9Calc.RefusedAsync(await R6Inc.CreateIncidentAsync(c.W.Dana.Client, c.W.Plant2, "INC-0012", R6Inc.IncidentFields(what: new string('x', 2001))), 422,
            R12R6.FieldsInvalid, R6Inc.TooLongText, "what_happened of 2001 characters");
        Assert.Equal(before, await R12R6.RecordsOfTypeAsync(fx, c.W.Org, R12R6.Incident));
        var ok2000 = await R6Inc.CreateIncidentAsync(c.W.Dana.Client, c.W.Plant2, "INC-0013", R6Inc.IncidentFields(what: new string('y', 2000)));
        Assert.Equal(HttpStatusCode.Created, ok2000.StatusCode); // boundary: exactly 2000 is accepted
        Assert.Equal(R6Inc.Other, R2Pack.Field(await R6Inc.ReadAsync(c.W.Dana.Client, older, "the older record"), "incident_type"));
    }

    // ============================================================================ AC3

    [Fact] // SAF-11-AC3: on 2027-05-14 a leader holding the Safety Coordinator template (Dana) sees "Open incidents" 1 and not "Safety pack incident log not set up"; Raymond (Administrator at Plant 2, no template, no view of the type) sees the stopgap "Safety concerns open" and no incident count
    public async Task SAF11_AC3_GivenOpenIncident_WhenLeadersOpenOpsPage_ThenTileOnlyForViewers()
    {
        var c = await SetupAsync("11ac3");
        var lead = await R12R6.PersonAsync(fx, c.W, "Dana", BaselineRoles.Supervisor, R12R6.SafetyCoordinator, c.W.Plant2); // K-INC4: the ops page is not offered to a Technician
        var raymond = await R2Pack.BaselinePersonAsync(fx, c.W.X, BaselineRoles.Administrator, "Raymond", c.W.Plant2);
        Now = R6Inc.Created;
        await R6Inc.IncidentAsync(c.W.Dana.Client, c.W.Plant2, asset: c.Press4);
        Now = R12R6.Nyc(2027, 5, 14, 9);

        var dana = R6Inc.Tiles(await R6Inc.OpsAsync(lead.Client, c.W.Plant2)).ToList();
        var open = dana.SingleOrDefault(t => R9Calc.S(t, "title") == "Open incidents");
        Assert.True(open is not null, "Dana sees the tile Open incidents: " + string.Join(", ", dana.Select(t => R9Calc.S(t, "title"))));
        Assert.Equal(1m, (decimal?)open!["value"]);
        Assert.DoesNotContain(dana, t => (R9Calc.S(t, "title") ?? string.Empty).Contains("Safety pack incident log not set up", StringComparison.Ordinal));

        var ray = R6Inc.Tiles(await R6Inc.OpsAsync(raymond.Client, c.W.Plant2)).ToList();
        Assert.DoesNotContain(ray, t => R9Calc.S(t, "title") == "Open incidents");
        var stop = ray.SingleOrDefault(t => (R9Calc.S(t, "title") ?? string.Empty).Contains("Safety concerns open", StringComparison.Ordinal));
        Assert.True(stop is not null, "Raymond keeps the stopgap tile Safety concerns open: " + string.Join(", ", ray.Select(t => R9Calc.S(t, "title"))));
        Assert.DoesNotContain(ray, t => (R9Calc.S(t, "title") ?? string.Empty).Contains("incident", StringComparison.OrdinalIgnoreCase)
            && t["value"] is not null && (R9Calc.S(t, "ref") ?? string.Empty).Contains("incident", StringComparison.OrdinalIgnoreCase));
    }

    // ============================================================================ AC4

    [Fact] // SAF-11-AC4: Bruno (Bravo, incidents not on) and two Alpha users outside Plant 2 (Olga the Main Plant administrator, Mo a Plant 1 Safety Coordinator) get the unknown-id 404 on GET id and on POST at Plant 2, and the list has no row; NC1 Dana reads (200), NC2 Dana creates (201)
    public async Task SAF11_AC4_GivenOtherOrgAndOutOfSite_WhenReadListCreate_Then404AndNc()
    {
        var c = await SetupAsync("11ac4");
        Now = R6Inc.Created;
        var id = await R6Inc.IncidentAsync(c.W.Dana.Client, c.W.Plant2, asset: c.Press4);
        var bravo = await R12R6.BravoAsync(fx, "11ac4");
        var mo = await R12R6.PersonAsync(fx, c.W, "Mo", BaselineRoles.Technician, R12R6.SafetyCoordinator, c.W.Plant1);
        foreach (var (who, client) in new[] { ("Bruno (Bravo)", bravo.AdminA), ("Olga (Main Plant)", c.W.X.OutOfSite), ("Mo (Plant 1 only)", mo.Client) })
        {
            // Run 12 R6 (Developer ruling F963): a refused read writes the PLT-09 security.access_denied row, and a random id writes the same row
            // (the path in its payload), so the reads are compared with the masked-row comparison of the amended Run 9 PEN-32-AC1 (same events,
            // same shape, the asked id masked) and the refused read names the record as no entity; the list and the create name it nowhere
            var randomId = Guid.CreateVersion7();
            var seq0 = await R12R6.SeqAsync(fx, c.W.Org);
            await R12Rec.NotFoundAsync(await R12R6.GetAsync(client, randomId), $"{who} reads a random id");
            var seq1 = await R12R6.SeqAsync(fx, c.W.Org);
            await R12Rec.NotFoundAsync(await R12R6.GetAsync(client, id), $"{who} reads INC-0007 (masked rows)");
            var seq2 = await R12R6.SeqAsync(fx, c.W.Org);
            Assert.Equal(await R6Inc.MaskedRowsAsync(fx, c.W.Org, seq0, seq1, randomId), await R6Inc.MaskedRowsAsync(fx, c.W.Org, seq1, seq2, id));
            Assert.Equal(0L, await fx.CountAsync(c.W.Org, "SELECT count(*) FROM audit.audit_event WHERE seq > @f AND seq <= @to AND entity_id = @i",
                ("f", seq1), ("to", seq2), ("i", id)));
            await R12R6.SameAsUnknownAsync(client, await R12R6.GetAsync(client, id), $"{who} reads INC-0007");
            var seq = await R12R6.SeqAsync(fx, c.W.Org);
            Assert.DoesNotContain(await R6Inc.IncidentListAsync(client), r => R9Calc.Id(r) == id);
            var unknownCreate = await R2Pack.UnknownTypeCreateBodyAsync(client, c.W.Plant2);
            Assert.Equal(unknownCreate, await R12Rec.NotFoundAsync(await R6Inc.CreateIncidentAsync(client, c.W.Plant2, "INC-X"), $"{who} creates at Plant 2"));
            Assert.Equal(0L, await R6Inc.RowsNamingAsync(fx, c.W.Org, seq, id));
        }

        Assert.Equal(1L, await R12R6.RecordsOfTypeAsync(fx, c.W.Org, R12R6.Incident));
        await R6Inc.ReadAsync(c.W.Dana.Client, id, "NC1: Dana reads INC-0007");
        Assert.Equal(HttpStatusCode.Created, (await R6Inc.CreateIncidentAsync(c.W.Dana.Client, c.W.Plant2, "INC-0008")).StatusCode); // NC2
    }

    // ============================================================================ AC5

    [Fact] // SAF-11-AC5: the create with operation id 0192f0aa-0011-7000-8000-000000000011 twice: one incident, one records.packrecord.created, the replay 200 with the same id; with the created audit refused no pack_record row exists
    public async Task SAF11_AC5_GivenReplayAndAuditFailure_WhenCreated_ThenOneOrNone()
    {
        var c = await SetupAsync("11ac5");
        Now = R6Inc.Created;
        var failed = await R9Calc.WithAuditRefusedAsync(fx, c.W.Org, R12R6.PackCreated, () => R6Inc.CreateIncidentAsync(c.W.Dana.Client, c.W.Plant2, "INC-FAIL"));
        Assert.False(failed.IsSuccessStatusCode, "the create fails with its audit row");
        Assert.Equal(0L, await R12R6.RecordsOfTypeAsync(fx, c.W.Org, R12R6.Incident));

        const string op = "0192f0aa-0011-7000-8000-000000000011";
        var first = await R6Inc.CreateIncidentAsync(c.W.Dana.Client, c.W.Plant2, op: op);
        var again = await R6Inc.CreateIncidentAsync(c.W.Dana.Client, c.W.Plant2, op: op);
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        var id = R9Calc.Id(await R9Calc.OkAsync(first, "first"));
        Assert.Equal(id, R9Calc.Id(await R9Calc.OkAsync(again, "replay")));
        Assert.Equal(1L, await R12R6.RecordsOfTypeAsync(fx, c.W.Org, R12R6.Incident));
        Assert.Equal(1L, await R12R6.AuditCountAsync(fx, c.W.Org, R12R6.PackCreated, id));
    }

    [Fact] // SAF-11 write path (concurrency/replay, A1): the same operation id sent twice at once stores one incident and one created row; both answers carry the same id
    public async Task SAF11_GivenSameOperationConcurrently_WhenCreated_ThenOneIncident()
    {
        var c = await SetupAsync("11cc");
        Now = R6Inc.Created;
        var op = Guid.NewGuid().ToString();
        var both = await Task.WhenAll(R6Inc.CreateIncidentAsync(c.W.Dana.Client, c.W.Plant2, op: op), R6Inc.CreateIncidentAsync(c.W.Dana.Client, c.W.Plant2, op: op));
        Assert.All(both, r => Assert.True(r.IsSuccessStatusCode || r.StatusCode == HttpStatusCode.Conflict, $"a replay answers the stored result or 409: {(int)r.StatusCode}"));
        Assert.Equal(1L, await R12R6.RecordsOfTypeAsync(fx, c.W.Org, R12R6.Incident));
        Assert.Equal(1L, await R12R6.AuditCountAsync(fx, c.W.Org, R12R6.PackCreated));
    }

    // ============================================================================ AC6

    [Fact] // SAF-11-AC6: the shipped safety_incident layout has no field code containing medical, diagnosis or injury_detail; an AI, a rule (and every other non-person actor) creating an incident is refused 403 regulated_action_person_only (F502, not human_only) with exactly one records.regulatedaction.refused row carrying the actor kind; no incident stored
    public async Task SAF11_AC6_GivenShippedLayoutAndNonPersons_WhenCreating_ThenNoMedicalFieldAndPersonOnly()
    {
        var layout = R12R6.ShippedItem("record_layouts", R12R6.Incident, "record_type_code");
        Assert.True(layout is not null, "the shipped content carries the safety_incident layout");
        var codes = layout!.Value.GetProperty("fields").EnumerateArray().Select(f => f.GetProperty("code").GetString()!).ToList();
        Assert.Contains("incident_type", codes);
        Assert.All(codes, f => Assert.DoesNotMatch("medical|diagnosis|injury_detail", f));

        var c = await SetupAsync("11ac6");
        Now = R6Inc.Created;
        foreach (var (kind, source, dbKind) in R12Rec.NonPersons())
        {
            var seq = await R12R6.SeqAsync(fx, c.W.Org);
            var actor = kind == ActorKind.User ? c.W.Dana.Id : kind == ActorKind.SystemJob ? SystemActor.Id : Guid.CreateVersion7();
            var ex = await R12Rec.InvokeAsync(c.W.Org, kind, actor, source, "PackRecordService", "CreateAsync",
                new { recordTypeCode = R12R6.Incident, siteId = c.W.Plant2, assetId = c.Press4, title = "INC-AUTO", fields = R6Inc.IncidentFields() });
            Assert.True(R12Rec.IsPersonOnly(ex), $"{kind}/{source}: {R12Rec.Show(ex)}");
            await R12Rec.OneRefusalAsync(fx, c.W.Org, seq, dbKind, $"{kind}/{source} create incident", source, "pack_record");
        }

        Assert.Equal(0L, await R12R6.RecordsOfTypeAsync(fx, c.W.Org, R12R6.Incident));
    }
}
