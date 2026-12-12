using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Packs.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 R6 (QA26, red first; RS privacy, isolation, audit, export): SAF-65 privacy of incident records (Functional Spec Safety R6 sections 2, 4,
/// 5, 8; Addendum S21, S22, S42; forks F532, F538, F543). Contract: R12R6Support.cs K1 to K7, R6Inc K-INC1 to K-INC6 and:
/// K-PRV1. Visibility (F538, SAF-65b): the shipped visibility_rules seed, at switch-on, a visible_only rule for safety_incident naming the
///         Safety Coordinator template's roles and the Supervisor role, owner visible; site scoping applies as for every pack record. General
///         records permissions (Administrator, Auditor, Technician) and a Supervisor of another site get the unknown-id 404 (same body, same
///         audit rows as a random id: no existence oracle), and lists, search and counts are computed as if the incident did not exist.
/// K-PRV2. detail_only: GET /pack-records lists omit what_happened, immediate_action, people_involved and findings for EVERY viewer; only GET
///         /pack-records/{id} returns them.
/// K-PRV3. Read audit (rules.record_type.audit_reads true for safety_incident): GET /pack-records/{id} by a user other than created_by writes ONE
///         records.packrecord.viewed (actor the reader, entity the record, site_id the record's site, new_value.via ui | export | packet,
///         new_value.record_type safety_incident) in the read's transaction; the owner's read, a refused read and list reads write none; if the
///         row cannot be written the read answers 500 with no record body. The single-record export (POST /exports single_record pack_record)
///         by a non-owner writes one viewed row with via export.
/// K-PRV4. Notification safety_incident_reported (manifest type, plain or safety.-prefixed code) at create: recipients pass the visibility rule
///         (never the Administrator, Auditor or Technician without it); subject and body carry no free text; subject_record_id is the record.
/// K-PRV5. Audit viewer GET /audit/events?entityId= and ?action=records.packrecord.viewed honour the rule (no row of a hidden incident).
/// K-PRV6. Manifest visibility_rules item shape (assumption): {record_type, effect "visible_only", roles [role or template labels],
///         owner_visible}; a role label no baseline role or role template defines refuses the whole file (outcome Refused) with a message naming
///         the label, and nothing of the file is registered; a reload creates no further rule row; each created rule writes
///         access.visibilityrule.created.
/// </summary>
public sealed class R6IncidentPrivacyTests(TestDatabase fx)
{
    private sealed record Ctx(R12R6.World W, Guid Incident, R2Pack.Person Lee, R2Pack.Person Mo, R2Pack.Person Sam);

    /// <summary>INC-0007 created by Dana at Plant 2 on 2027-05-13 10:05 New York; Lee Supervisor at Plant 2, Mo Supervisor at Plant 1, Sam Technician at Plant 2.</summary>
    private async Task<Ctx> SetupAsync(string key, Func<R12R6.World, R2Pack.Person, Task>? beforeIncident = null, DateTimeOffset? at = null)
    {
        var w = await R12R6.WorldAsync(fx, key, at);
        var lee = await R2Pack.BaselinePersonAsync(fx, w.X, BaselineRoles.Supervisor, "Lee", w.Plant2);
        var mo = await R2Pack.BaselinePersonAsync(fx, w.X, BaselineRoles.Supervisor, "Mo", w.Plant1);
        // Run 12 R6 (QA set-up fix, B29a, F538): the baseline Technician holds no pack_records grant on disk (K525), so every GET /pack-records/{id}
        // of Sam answered the route's 403 (a random id too) and the no-oracle comparison never ran; Sam is the general records reader the
        // contract names (K-PRV1): a person with pack_records.view at Plant 2 and no incident view (no template, no role the rule names)
        var sam = await R4P.PersonAsync(fx, w.X, "Sam", [w.Plant2], "pack_records.view");
        // Run 12 R6 (Developer ruling F964): the set-up a test adds runs here, before Now moves past the fixture rows (system clock), so its audit rows
        // never interleave with the mutable-clock API rows across seal days
        if (beforeIncident is not null) await beforeIncident(w, lee);
        Now = R6Inc.Created;
        var inc = await R6Inc.IncidentAsync(w.Dana.Client, w.Plant2);
        return new Ctx(w, inc, lee, mo, sam);
    }

    private Task<long> ViewedAsync(Guid org, Guid record) =>
        fx.CountAsync(org, "SELECT count(*) FROM audit.audit_event WHERE action = @a AND entity_id = @r", ("a", R12R6.PackViewed), ("r", record));

    private Task<List<string>> ViewedRowsAsync(Guid org, Guid record) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT actor_id::text, coalesce(site_id::text, ''), coalesce(new_value->>'via', ''), coalesce(new_value->>'record_type', '')
            FROM audit.audit_event WHERE action = @a AND entity_id = @r ORDER BY seq
            """, ("a", R12R6.PackViewed), ("r", record)));

    /// <summary>The audit rows written in (from, to] with the asked id masked (PEN-32-AC1 oracle shape).</summary>
    private Task<List<string>> MaskedRowsAsync(Guid org, long from, long to, Guid asked) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT action || '|' || coalesce(entity_type, '') || '|' || (CASE WHEN entity_id = @a THEN '{id}' ELSE 'other' END) || '|'
                || (CASE WHEN jsonb_typeof(new_value) = 'object' THEN (SELECT coalesce(string_agg(k, ',' ORDER BY k), '') FROM jsonb_object_keys(new_value) k) ELSE '' END)
                || '|' || (strpos(coalesce(new_value::text, ''), @t) > 0)::text FROM audit.audit_event WHERE seq > @f AND seq <= @to ORDER BY seq
            """, ("a", asked), ("t", asked.ToString()), ("f", from), ("to", to)));

    // ============================================================================ AC1

    [Fact] // SAF-65-AC1: on 2027-05-13 Dana (owner) and Lee (Supervisor, Plant 2) read INC-0007 (200, full record); Mo (Supervisor, Plant 1), Sam (Technician) and Alex (Administrator without the template) get the unknown-id 404 with the same audit rows as a random id (no oracle); the list and a search for INC-0007 show it to Dana and Lee only
    public async Task SAF65_AC1_GivenNamedRoles_WhenEachReads_ThenOnlyNamedSee()
    {
        var c = await SetupAsync("65ac1");
        Now = R12R6.Nyc(2027, 5, 13, 11);
        foreach (var (who, cl) in new[] { ("Dana", c.W.Dana.Client), ("Lee", c.Lee.Client) })
        {
            var rec = await R6Inc.ReadAsync(cl, c.Incident, $"{who} reads INC-0007");
            Assert.Equal(R6Inc.WhatHappened, R2Pack.Field(rec, "what_happened"));
            Assert.Single(await R6Inc.IncidentListAsync(cl), r => R9Calc.Id(r) == c.Incident);
        }

        foreach (var (who, cl) in new[] { ("Mo", c.Mo.Client), ("Sam", c.Sam.Client), ("Alex", c.W.Alex) })
        {
            var random = Guid.CreateVersion7();
            var seq0 = await R12R6.SeqAsync(fx, c.W.Org);
            var randomBody = await R12Rec.NotFoundAsync(await R12R6.GetAsync(cl, random), $"{who} reads a random id");
            var seq1 = await R12R6.SeqAsync(fx, c.W.Org);
            Assert.Equal(randomBody, await R12Rec.NotFoundAsync(await R12R6.GetAsync(cl, c.Incident), $"{who} reads INC-0007"));
            var seq2 = await R12R6.SeqAsync(fx, c.W.Org);
            Assert.Equal(await MaskedRowsAsync(c.W.Org, seq0, seq1, random), await MaskedRowsAsync(c.W.Org, seq1, seq2, c.Incident)); // no refusal-row difference
            Assert.DoesNotContain(await R6Inc.IncidentListAsync(cl), r => R9Calc.Id(r) == c.Incident);
            Assert.Empty(await R9Calc.ListAsync(cl, $"{R12R6.PackRecords}?q={R6Inc.Title7}"));
        }

        Assert.Equal(1L, await ViewedAsync(c.W.Org, c.Incident)); // only Lee's read is a non-owner full view; refused, owner and list reads write none
    }

    // ============================================================================ F907 owner visible

    [Fact] // Run 12 R6 (Developer ruling F907, SAF-65e, S42): Tom (Technician with the authorized_employee template at Plant 2: pack_records view and create, no incident view) reports INC-0011 and reads it back (200, full record, no records.packrecord.viewed: the owner's read); Ben (the same rights, not the creator) gets the unknown-id 404 on INC-0011; Tom's list shows his own incident and not Dana's INC-0007
    public async Task F907_GivenCreatorWithoutIncidentView_WhenReadingOwnIncident_ThenOwnerVisibleOnly()
    {
        var c = await SetupAsync("65own");
        var tom = await R12R6.PersonAsync(fx, c.W, "Tom", BaselineRoles.Technician, R12R6.AuthorizedEmployee, c.W.Plant2);
        var ben = await R12R6.PersonAsync(fx, c.W, "Ben", BaselineRoles.Technician, R12R6.AuthorizedEmployee, c.W.Plant2);
        Now = R12R6.Nyc(2027, 5, 13, 11);
        var own = await R6Inc.IncidentAsync(tom.Client, c.W.Plant2, "INC-0011");
        var rec = await R6Inc.ReadAsync(tom.Client, own, "Tom reads his own INC-0011");
        Assert.Equal(R6Inc.WhatHappened, R2Pack.Field(rec, "what_happened"));
        Assert.Equal(0L, await ViewedAsync(c.W.Org, own));

        Assert.Equal(await R12Rec.NotFoundAsync(await R12R6.GetAsync(ben.Client, Guid.CreateVersion7()), "Ben reads a random id"),
            await R12Rec.NotFoundAsync(await R12R6.GetAsync(ben.Client, own), "Ben reads Tom's INC-0011"));
        var list = await R6Inc.IncidentListAsync(tom.Client);
        Assert.Contains(list, r => R9Calc.Id(r) == own);
        Assert.DoesNotContain(list, r => R9Calc.Id(r) == c.Incident);
        Assert.Equal(await R12Rec.NotFoundAsync(await R12R6.GetAsync(tom.Client, Guid.CreateVersion7()), "Tom reads a random id"),
            await R12Rec.NotFoundAsync(await R12R6.GetAsync(tom.Client, c.Incident), "Tom reads Dana's INC-0007"));
    }

    // ============================================================================ AC2

    [Fact] // SAF-65-AC2: Lee's list row has none of the four free-text fields; the safety_incident_reported notice carries no free text and reaches no general user; Rae (Auditor, not permitted) runs the audit packet export: no INC-0007 event; Lee's single-record export holds the full record and writes records.packrecord.viewed via export
    public async Task SAF65_AC2_GivenFreeText_WhenListedNotifiedExported_ThenOnlyPermittedSeeIt()
    {
        R2Pack.Person? auditor = null;
        // Run 12 R6 (Developer ruling F964): the system-clock fixture rows must never follow mutable-clock API rows of a later audit day (the packet
        // seals the audit days in seq order). So the world is made at the database's own time (R12R6.WorldAsync at; the default SwitchOn world
        // interleaves 2027-01-04 API rows with the fixture's own day), Rae and Lee's export role are made before Now moves to the incident
        // (SetupAsync's beforeIncident), and Now then moves forward only
        var c = await SetupAsync("65ac2", async (w, lee) =>
        {
            // Run 12 R6 (QA set-up fix, B29a): the audit packet is organization-wide and needs records.export on all sites (R6h SR1, D88); an Auditor
            // limited to Plant 1 and Plant 2 was refused 403 before the packet was built, so Rae holds the baseline Auditor role at every site
            auditor = await R2Pack.BaselinePersonAsync(fx, w.X, BaselineRoles.Auditor, "Rae");
            // Run 12 R6 (QA set-up fix, B29a): POST /exports needs records.export (at the record's site for a single-record export) and the baseline
            // Supervisor holds no records verb, so Lee (who keeps the Supervisor role the incident rule names) also gets a custom role with
            // records.export at Plant 2, assigned by Alex
            var exportRole = await R4P.RoleAsync(w.X, "records.export");
            await R9Calc.OkAsync(await w.Alex.PostAsync($"{R12R6.V1}/users/{lee.Id}/role-assignments",
                new { roleId = exportRole, allSites = false, siteIds = new[] { w.Plant2 }, reason = "Exports records at Plant 2 (QA26 set-up)" }), "Lee gets records.export at Plant 2");
        }, await R12Prc.WorldStartAsync(fx) /* F1073 */);
        var rae = auditor!;
        Now = R12R6.Nyc(2027, 5, 13, 11);
        var row = Assert.Single(await R6Inc.IncidentListAsync(c.Lee.Client), r => R9Calc.Id(r) == c.Incident);
        var fields = row["fields"] as JsonObject;
        foreach (var f in R6Inc.FreeText) Assert.False(fields?.ContainsKey(f) == true, $"K-PRV2: the list row omits {f}");
        Assert.DoesNotContain(R6Inc.WhatHappened, row.ToJsonString(), StringComparison.Ordinal);

        var notices = await fx.AsAppAsync(c.W.Org, x => Sql.RowsAsync(x, """
            SELECT n.recipient_user_id::text, n.subject || ' ' || n.body, coalesce(n.subject_record_id::text, '')
            FROM app.notification n JOIN platform.notification_type t ON t.id = n.notification_type_id
            WHERE t.code IN ('safety_incident_reported', 'safety.safety_incident_reported')
            """));
        Assert.NotEmpty(notices);
        foreach (var n in notices.Select(r => r.Split('|', 3)))
        {
            foreach (var t in new[] { R6Inc.WhatHappened, R6Inc.ImmediateAction, R6Inc.PeopleInvolved }) Assert.DoesNotContain(t, n[1], StringComparison.Ordinal);
            Assert.Equal(c.Incident.ToString(), n[2]);
            Assert.DoesNotContain(n[0], new[] { c.W.X.AdminAId.ToString(), rae.Id.ToString(), c.Sam.Id.ToString(), c.Mo.Id.ToString() });
        }

        var day = DateOnly.FromDateTime(R6Inc.Created.UtcDateTime);
        var packet = await R9Calc.OkAsync(await R9Calc.OpPostAsync(rae.Client, R2Pack.Exports,
            new { kind = "audit_packet", from = Day(day.AddDays(-1)), to = Day(day.AddDays(1)), formats = new[] { "electronic" } }), "Rae's audit packet");
        var zip = await R2.DownloadExportAsync(rae.Client, R9Calc.Id(packet));
        var all = string.Join("\n", zip.Values.Select(b => Encoding.UTF8.GetString(b)));
        Assert.DoesNotContain(c.Incident.ToString(), all, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(R6Inc.Title7, all, StringComparison.Ordinal);

        var before = await ViewedAsync(c.W.Org, c.Incident);
        var export = await R9Calc.OkAsync(await R9Calc.OpPostAsync(c.Lee.Client, R2Pack.Exports,
            new { kind = "single_record", entityType = "pack_record", entityId = c.Incident, formats = new[] { "electronic" } }), "Lee's single-record export");
        var files = await R2.DownloadExportAsync(c.Lee.Client, R9Calc.Id(export));
        Assert.Contains(R6Inc.WhatHappened, string.Join("\n", files.Values.Select(b => Encoding.UTF8.GetString(b))), StringComparison.Ordinal);
        Assert.Equal(before + 1, await ViewedAsync(c.W.Org, c.Incident));
        Assert.Contains(await ViewedRowsAsync(c.W.Org, c.Incident), r => r.StartsWith(c.Lee.Id + "|", StringComparison.Ordinal) && r.Split('|')[2] == "export");
    }

    // ============================================================================ AC3

    [Fact] // SAF-65-AC3: Lee opens the detail at 2027-05-13 10:30 New York: exactly one records.packrecord.viewed (Lee, via ui, record type, site Plant 2); Dana's own read, Sam's refused read and every list read write none
    public async Task SAF65_AC3_GivenNonOwnerRead_WhenOpened_ThenOneViewedRowOwnerAndRefusedNone()
    {
        var c = await SetupAsync("65ac3");
        Now = R12R6.Nyc(2027, 5, 13, 10, 30);
        await R6Inc.IncidentListAsync(c.Lee.Client);
        await R6Inc.IncidentListAsync(c.W.Dana.Client);
        await R6Inc.ReadAsync(c.W.Dana.Client, c.Incident, "Dana reads her own record");
        Assert.Equal(HttpStatusCode.NotFound, (await R12R6.GetAsync(c.Sam.Client, c.Incident)).StatusCode);
        Assert.Equal(0L, await ViewedAsync(c.W.Org, c.Incident));
        await R6Inc.ReadAsync(c.Lee.Client, c.Incident, "Lee opens INC-0007");
        var rows = await ViewedRowsAsync(c.W.Org, c.Incident);
        Assert.Equal([$"{c.Lee.Id}|{c.W.Plant2}|ui|{R12R6.Incident}"], rows);
    }

    // ============================================================================ AC4

    [Fact] // SAF-65-AC4: Bruno (Bravo, its own incident pack and rules on) and Mo (Plant 1) get the unknown-id 404 on INC-0007 and no row naming it in the audit viewer (by entity and by the viewed action); NC1 Lee reads (200); NC2 an Alpha coordinator with audit.view at Plant 2 sees Lee's viewed row (200)
    public async Task SAF65_AC4_GivenOtherOrgAndOtherSite_WhenReadingAndAuditViewer_Then404AndNc()
    {
        var c = await SetupAsync("65ac4");
        var bravo = await R12R6.BravoAsync(fx, "65ac4");
        await R12R6.ShippedOnAsync(fx, bravo, bravo.South);
        // Run 12 R6 (Developer ruling F948): GET /audit/events stays organization-wide (OnAllSites), so the NC2 coordinator holds audit.view at ALL
        // sites (a second role assigned by Alex); pack_records.view and the safety_coordinator template stay at Plant 2
        var auditDana = await R4P.PersonAsync(fx, c.W.X, "Dana", [c.W.Plant2], "pack_records.view");
        var auditRole = await R4P.RoleAsync(c.W.X, "audit.view");
        await R9Calc.OkAsync(await c.W.Alex.PostAsync($"{R12R6.V1}/users/{auditDana.Id}/role-assignments",
            new { roleId = auditRole, allSites = true, siteIds = (Guid[]?)null, reason = "Reads the audit trail (QA26 set-up, F948)" }), "Dana gets audit.view at all sites");
        await R12R6.GrantAsync(c.W.X, auditDana, R12R6.SafetyCoordinator, c.W.Plant2);
        Now = R12R6.Nyc(2027, 5, 13, 10, 30);
        await R6Inc.ReadAsync(c.Lee.Client, c.Incident, "NC1: Lee reads INC-0007");
        foreach (var (who, cl) in new[] { ("Bruno", bravo.AdminA), ("Mo", c.Mo.Client) })
        {
            await R12R6.SameAsUnknownAsync(cl, await R12R6.GetAsync(cl, c.Incident), $"{who} reads INC-0007");
            var byEntity = await cl.GetAsync($"{R12R6.V1}/audit/events?entityId={c.Incident}");
            Assert.DoesNotContain(c.Incident.ToString(), await byEntity.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
            var byAction = await cl.GetAsync($"{R12R6.V1}/audit/events?action={R12R6.PackViewed}");
            Assert.DoesNotContain(c.Incident.ToString(), await byAction.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
        }

        var nc2 = await auditDana.Client.GetAsync($"{R12R6.V1}/audit/events?entityId={c.Incident}");
        Assert.Equal(HttpStatusCode.OK, nc2.StatusCode);
        Assert.Contains(R12R6.PackViewed, await nc2.Content.ReadAsStringAsync(), StringComparison.Ordinal); // the 404 above comes from the guard
    }

    // ============================================================================ AC5

    [Fact] // SAF-65-AC5: with records.packrecord.viewed refused Lee's read answers 500 with no record body and no viewed row; with the writer working the body and the row commit together
    public async Task SAF65_AC5_GivenViewedAuditFails_WhenLeeReads_Then500NoBody()
    {
        var c = await SetupAsync("65ac5");
        Now = R12R6.Nyc(2027, 5, 13, 10, 30);
        var res = await R9Calc.WithAuditRefusedAsync(fx, c.W.Org, R12R6.PackViewed, () => R12R6.GetAsync(c.Lee.Client, c.Incident));
        Assert.Equal(HttpStatusCode.InternalServerError, res.StatusCode);
        Assert.DoesNotContain(R6Inc.WhatHappened, await res.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal(0L, await ViewedAsync(c.W.Org, c.Incident));
        var ok = await R6Inc.ReadAsync(c.Lee.Client, c.Incident, "Lee reads with the writer working");
        Assert.Equal(R6Inc.WhatHappened, R2Pack.Field(ok, "what_happened"));
        Assert.Equal(1L, await ViewedAsync(c.W.Org, c.Incident));
    }

    // ============================================================================ AC6

    private static string Manifest(string pack, string role) => $$"""
        {
          "pack": { "code": "{{pack}}", "name": "QA visibility fixture ({{pack}})", "version": "1.0.0" },
          "content": {
            "version": "1", "citation": "starter structure", "effectiveFrom": "2027-01-01", "releasedOn": "2027-01-01",
            "summary": "QA26 visibility_rules fixture",
            "record_types": [ { "code": "{{pack}}_incident", "name": "Incident (QA {{pack}})", "module": "records", "table": "app.pack_record", "event": "closed",
              "purge": false, "regulated": false, "pack_code": "{{pack}}", "signature_level": "simple",
              "fields_schema": [ { "code": "summary", "label": "Summary", "kind": "text", "required": true, "max_length": 200 } ],
              "status_list": [ { "code": "open", "label": "Open", "closing": false }, { "code": "closed", "label": "Closed", "closing": true } ],
              "retention": "none stated" } ],
            "visibility_rules": [ { "record_type": "{{pack}}_incident", "effect": "visible_only", "roles": [ "{{role}}" ], "owner_visible": true } ]
          }
        }
        """;

    private static async Task<PackFileOutcome> LoadManifestAsync(string pack, string role)
    {
        var dir = R12Pack.NewFolder("qa26-vis");
        await File.WriteAllBytesAsync(Path.Combine(dir, pack + ".pack.json"), new UTF8Encoding(false).GetBytes(Manifest(pack, role)));
        var report = await R12Pack.Loader().LoadFolderAsync(dir);
        return Assert.Single(report.Files);
    }

    private Task<long> RulesAsync(Guid org, string type) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.visibility_rule WHERE subject_kind = 'record_type' AND subject_code = @t AND retired_at IS NULL", ("t", type));

    [Fact] // SAF-65-AC6: a manifest naming "Safety Coordinator" seeds its rule rows once at switch-on (access.visibilityrule.created; a second load and switch creates none); a manifest naming "Safety Chief" (no template defines it) is refused naming "Safety Chief" and registers nothing
    public async Task SAF65_AC6_GivenManifestRules_WhenLoadedTwiceAndUnknownRole_ThenOnceAndRefused()
    {
        var w = await R12R6.WorldAsync(fx, "65ac6");
        var pack = R12Pack.NewCode();
        var loaded = await LoadManifestAsync(pack, "Safety Coordinator");
        Assert.True(loaded.Outcome == PackFileOutcome.Loaded, R12Pack.Show(loaded));
        var packId = await R12Pack.PackIdAsync(fx, pack);
        await R9Calc.OkAsync(await R12Pack.SwitchAsync(w.Alex, packId, "on", w.Plant1, "QA26 visibility fixture on"), "fixture on");
        var rules = await RulesAsync(w.Org, pack + "_incident");
        Assert.True(rules >= 1, "the Safety Coordinator rule rows exist after switch-on");
        var created = await R12R6.AuditCountAsync(fx, w.Org, R12R6.VisibilityRuleCreated);
        Assert.True(created >= rules, $"access.visibilityrule.created per rule row: {created} for {rules}");

        var again = await LoadManifestAsync(pack, "Safety Coordinator");
        Assert.True(again.Outcome is PackFileOutcome.Loaded or PackFileOutcome.Unchanged, R12Pack.Show(again));
        await R9Calc.OkAsync(await R12Pack.SwitchAsync(w.Alex, packId, "on", w.Plant2, "QA26 visibility fixture on at Plant 2"), "fixture on again");
        Assert.Equal(rules, await RulesAsync(w.Org, pack + "_incident"));
        Assert.Equal(created, await R12R6.AuditCountAsync(fx, w.Org, R12R6.VisibilityRuleCreated));

        var chief = R12Pack.NewCode();
        var refused = await LoadManifestAsync(chief, "Safety Chief");
        R12Pack.Refused(refused, null, "Safety Chief");
        Assert.Equal(0L, await R12Pack.RecordTypesAsync(fx, chief));
    }
}
