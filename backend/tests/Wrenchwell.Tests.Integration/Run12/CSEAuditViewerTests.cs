using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 Gate 4 security fix loop (QA30 writer B, red first; head 3b26a0b9): Compliance/Security report gate4\cse_report.md items CSE-13 (entry
/// fields hidden by a field rule leak through the entries list, the audit viewer and the audit packet) and CSE-14 (Developer ruling F1060: the
/// audit viewer masks detail_only values of audit_reads types for every reader). Each item: a red-first test at the report's scenario, a sibling
/// path and a cross-organization case. Synthetic data only. QA contract (each lives here once; the Developer honours it or raises it):
/// A13a. (red) LOTO-PRESS-3 revision 1 approved (energy source hydraulic, magnitude "2000 psi"); a field hide rule naming no role (hides it from
///      everyone, RecordVisibility.HiddenFields) on energy_control_procedure.magnitude. The administrator's GET /pack-records/{header}/entries
///      carries no "2000 psi" while energy_type stays (today the entries are answered unmasked; /procedures/{id} masks them - RF_R1c RB1).
/// A13b. (red) the administrator's audit viewer: GET /audit/events?entityType=pack_record_entry and GET /audit/events/{id} of the energy source's
///      records.packentry.added carry no "2000 psi" (PackFieldMask.HiddenByEntityAsync maps no entry events today).
/// A13c. (red) the administrator's audit packet over the procedure's days carries no "2000 psi" (the same mapping).
/// A13d. (guard, sibling) the single-record export of the header (entries travel as related rows and their trail rows are masked) carries no
///      "2000 psi"; without the hide rule the entries list answers "2000 psi" (the rule is what masks).
/// A13e. (guard, cross-org) Bravo's administrator: the unknown-record 404 on the header's entries; no Alpha entry event in Bravo's audit viewer.
/// A14a. (red, F1060) Ava (pack_records.view at Plant 2, audit.view on all sites, the safety_coordinator template at Plant 2: she passes the
///      incident rule and the F949 site filter) opens GET /audit/events/{id} of INC-0007's records.packrecord.created: 200, the free text
///      what_happened / immediate_action / people_involved is absent, and the event still says the field was recorded (the key what_happened is
///      present in the payload with a value that is not the text - the ruling's marker "recorded, view on the record"; exact words not pinned).
/// A14b. (red, F1060, sibling path) the list GET /audit/events?entityId=INC-0007 and the records.packrecord.updated event of Dana's findings
///      edit carry no free text either.
/// A14c. (guard, sibling) the full text stays on the record detail: Ava's GET /pack-records/{id} answers what_happened and writes her viewed row.
/// A14d. (guard, cross-org) Bravo's administrator: GET /audit/events/{id} of Alpha's event answers the same 404 as a random event id.
/// </summary>
public sealed class CSEAuditViewerTests(TestDatabase fx)
{
    private const string Psi = "2000 psi";

    // ================================================================================= CSE-13 (hidden entry fields)

    private sealed record Proc(R12Proc.Lib L, Guid Doc, Guid Header, DateTimeOffset Start);

    /// <summary>
    /// LOTO-PRESS-3 revision 1 approved (one energy source, magnitude 2000 psi), the organization made at the database's own time (F964: the
    /// set-up's fixture rows never follow the mutable-clock API rows across a seal day), the hide rule (no role) on magnitude when <paramref name="hide"/>.
    /// </summary>
    private async Task<Proc> ProcAsync(string key, bool hide = true)
    {
        var start = (await R12Prc.WorldStartAsync(fx) /* F1073 */).AddDays(R12Proc.SetUpLeadDays);
        var l = await R12Proc.LibAsync(fx, "cseb-" + key, start);
        var (doc, headers) = await R12Proc.ApprovedAsync(fx, l, "LOTO-PRESS-3", start);
        Now = start.AddMinutes(30);
        if (hide) await R4P.RuleOkAsync(l.X.AdminA, "field", R12Proc.Kind, "magnitude", null, "hide");
        Now = start.AddHours(1);
        return new Proc(l, doc, headers[0], start);
    }

    private static async Task<string> OkTextAsync(HttpResponseMessage res, string what)
    {
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"{what}: 200 expected: {(int)res.StatusCode} {text}");
        return text;
    }

    private Task<List<string>> EntryEventIdsAsync(Guid org, Guid header) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT e.id::text FROM audit.audit_event e JOIN app.pack_record_entry p ON p.org_id = e.org_id AND p.id = e.entity_id
            WHERE e.action = @a AND p.pack_record_id = @h AND p.entry_kind = 'energy_source' ORDER BY e.seq
            """, ("a", R12Rec.EntryAdded), ("h", header)));

    private static string Day(DateTimeOffset t) => DateOnly.FromDateTime(t.UtcDateTime).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    [Fact] // A13a (red, CSE-13): with magnitude hidden (rule naming no role) the administrator's GET /pack-records/{header}/entries carries no "2000 psi"; energy_type stays (today unmasked)
    public async Task CSE13_GivenEntryFieldHidden_WhenEntriesListed_ThenMasked()
    {
        var p = await ProcAsync("a13a");
        var text = await OkTextAsync(await p.L.X.AdminA.GetAsync(R12Rec.EntriesPath(p.Header)), "the administrator lists the header's entries");
        Assert.Contains("hydraulic", text, StringComparison.Ordinal);
        Assert.DoesNotContain(Psi, text, StringComparison.Ordinal);
    }

    [Fact] // A13b (red, CSE-13): the administrator's audit viewer (list by entity type pack_record_entry, and the energy source's records.packentry.added detail) carries no "2000 psi"
    public async Task CSE13_GivenEntryFieldHidden_WhenAuditViewerRead_ThenMasked()
    {
        var p = await ProcAsync("a13b");
        var ids = await EntryEventIdsAsync(p.L.X.Org, p.Header);
        Assert.NotEmpty(ids); // set-up premise: the energy source was added through the entries route
        var list = await OkTextAsync(await p.L.X.AdminA.GetAsync($"{R2Pack.V1}/audit/events?entityType=pack_record_entry&pageSize=200"), "audit list of entry events");
        Assert.Contains(ids[0], list, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Psi, list, StringComparison.Ordinal);
        var detail = await OkTextAsync(await p.L.X.AdminA.GetAsync($"{R2Pack.V1}/audit/events/{ids[0]}"), "audit detail of the energy source event");
        Assert.DoesNotContain(Psi, detail, StringComparison.Ordinal);
    }

    [Fact] // A13c (red, CSE-13): the administrator's audit packet over the procedure's days carries no "2000 psi"
    public async Task CSE13_GivenEntryFieldHidden_WhenAuditPacketExported_ThenMasked()
    {
        var p = await ProcAsync("a13c");
        var packet = R9Calc.Id(await R9Calc.OkAsync(await R9Calc.OpPostAsync(p.L.X.AdminA, R2Pack.Exports,
            new { kind = "audit_packet", from = Day(p.Start.AddDays(-3)), to = Day(p.Start.AddDays(1)), formats = new[] { "electronic" } }), "the administrator's audit packet"));
        var text = string.Join("\n", (await R2.DownloadExportAsync(p.L.X.AdminA, packet)).Values.Select(b => Encoding.UTF8.GetString(b)));
        Assert.Contains(p.Header.ToString(), text, StringComparison.OrdinalIgnoreCase); // premise: the packet carries the procedure's events
        Assert.DoesNotContain(Psi, text, StringComparison.Ordinal);
    }

    [Fact] // A13d (guard, sibling): the single-record export of the header carries no "2000 psi" (related rows and their trail are masked); without the rule the entries list answers it
    public async Task CSE13_Sibling_GivenEntryFieldHidden_WhenHeaderExported_ThenMaskedAndWithoutRuleShown()
    {
        var p = await ProcAsync("a13d");
        var export = R9Calc.Id(await R9Calc.OkAsync(await R9Calc.OpPostAsync(p.L.X.AdminA, R2Pack.Exports,
            new { kind = "single_record", entityType = "pack_record", entityId = p.Header, formats = new[] { "electronic" } }), "the administrator exports the header"));
        var text = string.Join("\n", (await R2.DownloadExportAsync(p.L.X.AdminA, export)).Values.Select(b => Encoding.UTF8.GetString(b)));
        Assert.Contains("hydraulic", text, StringComparison.Ordinal);
        Assert.DoesNotContain(Psi, text, StringComparison.Ordinal);

        var open = await ProcAsync("a13d-open", hide: false);
        Assert.Contains(Psi, await OkTextAsync(await open.L.X.AdminA.GetAsync(R12Rec.EntriesPath(open.Header)), "entries without the rule"), StringComparison.Ordinal);
    }

    [Fact] // A13e (guard, cross-org): Bravo's administrator gets the unknown-record 404 on the header's entries and sees no Alpha entry event
    public async Task CSE13_CrossOrg_GivenBravo_WhenEntriesAndAuditRead_ThenUnknown404()
    {
        var p = await ProcAsync("a13e");
        var bravo = await R12Pack.OrgAsync(fx, "cseb-a13e-b", Now);
        Assert.Equal(await R12Rec.NotFoundAsync(await bravo.AdminA.GetAsync(R12Rec.EntriesPath(Guid.CreateVersion7())), "Bravo: random record's entries"),
            await R12Rec.NotFoundAsync(await bravo.AdminA.GetAsync(R12Rec.EntriesPath(p.Header)), "Bravo: Alpha header's entries"));
        var ids = await EntryEventIdsAsync(p.L.X.Org, p.Header);
        var list = await bravo.AdminA.GetAsync($"{R2Pack.V1}/audit/events?entityType=pack_record_entry&pageSize=200");
        var text = await list.Content.ReadAsStringAsync();
        Assert.All(ids, id => Assert.DoesNotContain(id, text, StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(Psi, text, StringComparison.Ordinal);
    }

    // ================================================================================= CSE-14 (F1060: detail_only values masked in the audit viewer)

    private sealed record Inc(R12R6.World W, Guid Id, R2Pack.Person Ava);

    /// <summary>INC-0007 by Dana at Plant 2 (2027-05-13 10:05 NY) and Dana's findings edit; Ava as in SAF65_AC4's NC2 (view + coordinator at Plant 2, audit.view all sites).</summary>
    private async Task<Inc> IncidentAsync(string key)
    {
        var w = await R12R6.WorldAsync(fx, "cseb-" + key, await R12Prc.WorldStartAsync(fx) /* F1073 */);
        var ava = await R4P.PersonAsync(fx, w.X, "Ava", [w.Plant2], "pack_records.view");
        var auditRole = await R4P.RoleAsync(w.X, "audit.view");
        await R9Calc.OkAsync(await w.Alex.PostAsync($"{R12R6.V1}/users/{ava.Id}/role-assignments",
            new { roleId = auditRole, allSites = true, siteIds = (Guid[]?)null, reason = "Reads the audit trail (QA30 set-up, F948)" }), "Ava gets audit.view at all sites");
        await R12R6.GrantAsync(w.X, ava, R12R6.SafetyCoordinator, w.Plant2);
        Now = R6Inc.Created;
        var inc = await R6Inc.IncidentAsync(w.Dana.Client, w.Plant2);
        Now = R12R6.Nyc(2027, 5, 13, 10, 20);
        await R9Calc.OkAsync(await R6Inv.PatchAsync(w.Dana.Client, inc, new() { ["findings"] = R6Inv.Findings }), "Dana saves the findings");
        Now = R12R6.Nyc(2027, 5, 13, 11);
        return new Inc(w, inc, ava);
    }

    private Task<string> EventIdAsync(Guid org, Guid record, string action) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, "SELECT id::text FROM audit.audit_event WHERE action = @a AND entity_id = @r ORDER BY seq LIMIT 1", ("a", action), ("r", record)))
            .ContinueWith(t => Assert.Single(t.Result), TaskScheduler.Default);

    private static void NoFreeText(string text, string what)
    {
        foreach (var t in new[] { R6Inc.WhatHappened, R6Inc.ImmediateAction, R6Inc.PeopleInvolved, R6Inv.Findings })
            Assert.False(text.Contains(t, StringComparison.Ordinal), $"{what}: the detail_only text \"{t}\" is masked in the audit viewer (F1060): {text}");
    }

    [Fact] // A14a (red, CSE-14 / F1060): Ava opens INC-0007's records.packrecord.created in the audit viewer: no what_happened / immediate_action / people_involved text; the key what_happened still says it was recorded (today the full text)
    public async Task CSE14_GivenIncidentCreatedEvent_WhenOpenedInAuditViewer_ThenDetailOnlyMasked()
    {
        var c = await IncidentAsync("a14a");
        var id = await EventIdAsync(c.W.Org, c.Id, R12R6.PackCreated);
        var text = await OkTextAsync(await c.Ava.Client.GetAsync($"{R2Pack.V1}/audit/events/{id}"), "Ava opens the created event");
        NoFreeText(text, "the created event");
        var detail = JsonNode.Parse(text) as JsonObject;
        var newValue = detail?["newValue"] is JsonValue v && v.TryGetValue<string>(out var s) ? JsonNode.Parse(s) : detail?["newValue"];
        var marker = newValue?["fields"]?["what_happened"] ?? newValue?["what_happened"];
        Assert.True(marker is JsonValue mv && mv.TryGetValue<string>(out var m) && m.Length > 0 && m != R6Inc.WhatHappened,
            $"the created event still records what_happened, with a marker instead of the text (F1060): {text}");
    }

    [Fact] // A14b (red, CSE-14 / F1060, sibling path): the audit list by entity and the records.packrecord.updated event of the findings edit carry no free text
    public async Task CSE14_GivenIncidentEvents_WhenListedAndUpdateOpened_ThenDetailOnlyMasked()
    {
        var c = await IncidentAsync("a14b");
        var list = await OkTextAsync(await c.Ava.Client.GetAsync($"{R2Pack.V1}/audit/events?entityId={c.Id}"), "Ava lists INC-0007's events");
        Assert.Contains(R12R6.PackCreated, list, StringComparison.Ordinal); // premise: Ava sees the events (rule and site filter passed)
        NoFreeText(list, "the event list");
        var updated = await EventIdAsync(c.W.Org, c.Id, R12R6.PackUpdated);
        NoFreeText(await OkTextAsync(await c.Ava.Client.GetAsync($"{R2Pack.V1}/audit/events/{updated}"), "Ava opens the updated event"), "the updated event");
    }

    [Fact] // A14c (guard, sibling): the full text stays on the record detail - Ava's GET /pack-records/{id} answers what_happened and writes her one viewed row (via ui)
    public async Task CSE14_Sibling_GivenIncident_WhenDetailRead_ThenFullTextAndViewedRow()
    {
        var c = await IncidentAsync("a14c");
        var rec = await R6Inc.ReadAsync(c.Ava.Client, c.Id, "Ava reads INC-0007");
        Assert.Equal(R6Inc.WhatHappened, R2Pack.Field(rec, "what_happened"));
        Assert.Equal(1L, await fx.CountAsync(c.W.Org, "SELECT count(*) FROM audit.audit_event WHERE action = @a AND entity_id = @r AND actor_id = @u",
            ("a", R12R6.PackViewed), ("r", c.Id), ("u", c.Ava.Id)));
    }

    [Fact] // A14d (guard, cross-org): Bravo's administrator opening Alpha's created event gets the same 404 as a random event id
    public async Task CSE14_CrossOrg_GivenBravo_WhenOpeningAlphaEvent_ThenUnknown404()
    {
        var c = await IncidentAsync("a14d");
        var id = await EventIdAsync(c.W.Org, c.Id, R12R6.PackCreated);
        var bravo = await R12R6.BravoAsync(fx, "cseb-a14d");
        var random = await bravo.AdminA.GetAsync($"{R2Pack.V1}/audit/events/{Guid.CreateVersion7()}");
        var real = await bravo.AdminA.GetAsync($"{R2Pack.V1}/audit/events/{id}");
        Assert.Equal(await R12Rec.NotFoundAsync(random, "Bravo: random event"), await R12Rec.NotFoundAsync(real, "Bravo: Alpha's event"));
    }
}
