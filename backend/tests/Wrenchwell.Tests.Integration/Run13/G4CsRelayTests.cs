using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Modules.Notifications.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13.F13;
using static Wrenchwell.Tests.Integration.Run13.F5;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13;

/// <summary>
/// Run 13 Gate 4 Compliance/Security fix loop: red-first tests of the orchestrator relay items added to the loop (relay 2026-11-23) and of
/// CS13-27. Synthetic data only. Set-ups are copied from the cited Run 12 and Run 13 tests.
/// Relay 2 (and CS13-24): the single audit event detail masks the converted_to_incident record id of a hidden incident, as the list does.
/// Relay 3: GET /api/v1/exports with an API key answers a bare JSON array (the cut is in the X-Truncated headers).
/// Relay 4: the first of two required certifications leaves the pending-certification notices open; the second acknowledges them.
/// Relay 5: the Administrators fallback runs only for an audience with no holder at all, never because the only holder is excluded.
/// Relay 6: the LegallyRequired author is the person who set the value in force, not the template's last editor.
/// CS13-27: a pack PM due notice is not sent at a site where the pack is switched off.
/// </summary>
public sealed class G4CsRelayTests(TestDatabase fx)
{
    // ============================================================================ relay 2 (CS13-24)

    [Fact] // relay 2 (Tier 1 candidate: incident privacy): REQ converted to an incident; Ava (audit.view on all sites, fails the incident rule) reads the converted_to_incident event detail and the list: no incident id; Vic (audit.view and the safety coordinator template) reads the id
    public async Task Relay2_GivenRequestConvertedToHiddenIncident_WhenAuditDetailRead_ThenRecordIdMasked()
    {
        var r = await R6Inv.RequestWorldAsync(fx, "g4r2");
        Now = R12R6.Chi(2027, 6, 2, 8, 30);
        var req = await R6Inv.RequestAsync(r);
        Now = R12R6.Chi(2027, 6, 2, 14, 10);
        var inc = R6Inv.IncidentIdOf(await R9Calc.OkAsync(await R6Inv.ConvertAsync(r.Dana.Client, req), "Dana converts the request"));
        var ev = await fx.AsAppAsync(r.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM audit.audit_event WHERE action = @a AND entity_id = @e",
            ("a", R12R6.ConvertedToIncident), ("e", req)));
        var auditRole = await R4P.RoleAsync(r.I.X, "audit.view");
        var ava = await R4P.PersonAsync(fx, r.I.X, "Ava", [r.I.X.South], "pack_records.view", "requests.view");
        var vic = await R4P.PersonAsync(fx, r.I.X, "Vic", [r.I.X.South], "pack_records.view", "requests.view");
        foreach (var p in new[] { ava, vic })
        {
            await R9Calc.OkAsync(await r.I.X.AdminA.PostAsync($"{R12R6.V1}/users/{p.Id}/role-assignments",
                new { roleId = auditRole, allSites = true, siteIds = (Guid[]?)null, reason = "Reads the audit trail (G4 set-up)" }), $"{p.Name} gets audit.view at all sites");
        }

        await R12R6.GrantAsync(r.I.X, vic, R12R6.SafetyCoordinator, r.I.X.South);
        await R12R6.SameAsUnknownAsync(ava.Client, await R12R6.GetAsync(ava.Client, inc), "premise: Ava cannot read the incident");

        var detail = await ava.Client.GetAsync($"{R2Pack.V1}/audit/events/{ev}");
        var text = await detail.Content.ReadAsStringAsync();
        Assert.True(detail.StatusCode == HttpStatusCode.OK, $"Ava reads the event: {(int)detail.StatusCode} {text}");
        Assert.False(text.Contains(inc.ToString(), StringComparison.OrdinalIgnoreCase), "the detail names no hidden incident: " + text);
        var list = await (await ava.Client.GetAsync($"{R2Pack.V1}/audit/events?action={R12R6.ConvertedToIncident}&entityId={req}&pageSize=200")).Content.ReadAsStringAsync();
        // the list's converted_to_incident row (Ava's own access_denied row of the premise GET names the path she typed, so it is not read here)
        var converted = (JsonNode.Parse(list)?["items"] as JsonArray ?? []).OfType<JsonObject>().Where(i => (string?)i["action"] == R12R6.ConvertedToIncident).ToList();
        Assert.Single(converted);
        Assert.DoesNotContain(inc.ToString(), (string?)converted[0]["newValue"] ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        var vicDetail = await (await vic.Client.GetAsync($"{R2Pack.V1}/audit/events/{ev}")).Content.ReadAsStringAsync();
        Assert.Contains(inc.ToString(), vicDetail, StringComparison.OrdinalIgnoreCase); // control: a viewer who passes the incident rule still reads it
    }

    // ============================================================================ relay 3

    [Fact] // relay 3 (contract): GET /api/v1/exports with an API key (records.export) answers 200 and a bare JSON array, with X-Truncated false
    public async Task Relay3_GivenApiKey_WhenExportsListed_ThenBareArray()
    {
        var w = await WorldAsync(fx, "g4r3", At(3, 1, 9));
        var key = await KeyClientAsync(fx, w, "records.view", "records.export");
        var res = await key.GetAsync("/api/v1/exports");
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"{(int)res.StatusCode} {text}");
        Assert.True(JsonNode.Parse(text) is JsonArray, "the list is a bare JSON array: " + text);
        Assert.Equal("false", res.Headers.TryGetValues("X-Truncated", out var v) ? v.FirstOrDefault() : null);
    }

    // ============================================================================ relay 4

    [Fact] // relay 4: a review-first defect needs two certifiers: after Sofia's repair_unnecessary the pending notice stays open and no records.packnotice.acknowledged is written; after Tomasz's it is acknowledged
    public async Task Relay4_GivenTwoRequiredCertifications_WhenFirstGiven_ThenPendingNoticeStaysOpen()
    {
        var d = await F2.DvirWorldAsync(fx, "g4r4");
        var sofia = await F2.SofiaAsync(fx, d.W);
        var tomasz = await F2.CertifierAsync(fx, d.W, "Tomasz", [d.North], [d.North]);
        await F2.MoveAsync(fx, d.W, At(3, 8, 18, 20));
        var report = F2.IdOf(await F2.DefectReportAsync(d.Jamal, d.T114, F2.BrakeLeak));
        var defect = (await F2.DefectIdsAsync(fx, d.Org, report)).Single();
        Assert.True(await OpenNoticesAsync(fx, d.Org, CertPendingNotice, sofia.Id) >= 1, "premise: the certifier is told");
        await F2.MoveAsync(fx, d.W, At(3, 8, 20));
        await F2.CertifiedAsync(sofia.Client, report, F2.CertBody("repair_unnecessary", [defect], "Leak was a loose fitting, tightened, test holds 120 psi"), "Sofia, the first certifier");
        Assert.Equal(0L, await F2.AuditAboutAsync(fx, d.Org, PackNoticeAcknowledged, report));
        Assert.True(await OpenNoticesAsync(fx, d.Org, CertPendingNotice, sofia.Id) >= 1, "the first of two certifications leaves the pending notice open");
        await F2.CertifiedAsync(tomasz.Client, report, F2.CertBody("repair_unnecessary", [defect], "Re-tested the chamber: no leak at 120 psi"), "Tomasz, the second person");
        Assert.Equal(1L, await F2.AuditAboutAsync(fx, d.Org, PackNoticeAcknowledged, report));
        Assert.Equal(0L, await OpenNoticesAsync(fx, d.Org, CertPendingNotice, sofia.Id));
    }

    // ============================================================================ relay 5

    // The notifier itself, in the organization's scope of the scenario-clock host (a badge driver cannot also hold a template, so the excluded holder
    // is named directly; the DVIR passes the reporting driver as exclude the same way, FleetDriverService)
    private async Task<AudienceSent> SendDefectNoticeAsync(F2.Dv d, IReadOnlyCollection<Guid> exclude)
    {
        using var scope = R9Clk.Host(fx).Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<Wrenchwell.Hosting.IUnitOfWork>().RunAsync(d.Org, sp => sp.GetRequiredService<IAudienceNotifier>().SendAsync(DefectNotice,
            d.North, new Dictionary<string, string> { ["subject"] = "G4 relay 5", ["body"] = "G4 relay 5" }, null, null, "g4-relay5:" + Hex(8), exclude));
    }

    [Fact] // relay 5: SoleLead is the only shop lead at Depot North and is excluded: nobody is told and the Administrators are not (count 0, fallback false; today the Administrators are told)
    public async Task Relay5_GivenOnlyHolderIsExcluded_WhenNotified_ThenNoFallback()
    {
        var d = await F2.DvirWorldAsync(fx, "g4r5");
        var lead = await F2.ShopLeadAsync(fx, d.W, "SoleLead");
        var sent = await SendDefectNoticeAsync(d, [lead.Id]);
        Assert.Equal(0, sent.Count);
        Assert.False(sent.Fallback);
        Assert.Equal(0L, await F2.NoticesAsync(fx, d.Org, DefectNotice, d.W.X.AdminAId));
    }

    [Fact] // relay 5 control: with no holder of the audience at all the notice still falls to the Administrators (as FLT59_AC4)
    public async Task Relay5_NC_GivenNoHolderAtAll_WhenNotified_ThenFallsBack()
    {
        var d = await F2.DvirWorldAsync(fx, "g4r5n");
        var sent = await SendDefectNoticeAsync(d, [d.Jamal.Id]);
        Assert.True(sent.Fallback);
        Assert.True(sent.Count >= 1, "the administrator gets the fallback notice");
        Assert.True(await F2.NoticesAsync(fx, d.Org, DefectNotice, d.W.X.AdminAId) >= 1);
    }

    // ============================================================================ relay 6

    private static async Task<HttpResponseMessage> PutTemplateAsync(ApiClient c, Guid t, string name, bool legal)
    {
        var rv = (int)(await R9Calc.OkAsync(await c.GetAsync($"{R5.PermitTemplates}/{t}"), "GET template"))["rowVersion"]!;
        return await c.PutAsync($"{R5.PermitTemplates}/{t}", new { id = t, name, legallyRequired = legal, validityHours = 8, requiresNumber = true, active = true, rowVersion = rv });
    }

    [Fact] // relay 6 (Tier 1 candidate: permit hard stop): template by administrator A; Luis (administer and approve on all sites) clears the flag; administrator B renames the template; Luis sets the flag again alone -> 409 legal_flag_second_person_required (today 200: the last editor is B)
    public async Task Relay6_GivenAuthorFlippedThenOtherRenamed_WhenAuthorFlipsAgain_Then409()
    {
        var x = await CtxAsync(fx, "g4r6", R5.ChiY(5, 3, 9));
        var (t, name) = await R5.TemplateAsync(x.AdminA, "Hot work close-out " + Hex(4), hardStop: true);
        var luis = await R4P.PersonAsync(fx, x, "Luis", [x.Main], "checklists.view");
        var role = await R4P.RoleAsync(x, "checklists.view", "checklists.administer", "work_orders.approve");
        await R9Calc.OkAsync(await x.AdminA.PostAsync($"{F13.V1}/users/{luis.Id}/role-assignments",
            new { roleId = role, allSites = true, siteIds = (Guid[]?)null, reason = "Template administrator with approval (G4 set-up)" }), "Luis administers and approves templates");
        await R9Calc.OkAsync(await PutTemplateAsync(luis.Client, t, name, false), "Luis, a second person, clears the flag");
        await R9Calc.OkAsync(await PutTemplateAsync(x.AdminB, t, name + " (renamed)", false), "administrator B renames the template");
        var res = await PutTemplateAsync(luis.Client, t, name + " (renamed)", true);
        Assert.Equal(HttpStatusCode.Conflict, res.StatusCode);
        Assert.Contains(LegalSecondPerson, await res.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal(false, (bool?)(await R9Calc.OkAsync(await x.AdminA.GetAsync($"{R5.PermitTemplates}/{t}"), "GET template"))["legallyRequired"]);
    }

    // ============================================================================ CS13-27

    [Fact] // CS13-27 (Low): the periodic PM of TRK-101 due 30 September; the Fleet pack is switched off at its site; the reminder job on 31 August tells nobody (today the content fallback to the organization's pin sends fleet_inspection_due)
    public async Task CS13_27_GivenPackOffAtSite_WhenReminderRuns_ThenNoDueNotice()
    {
        var pi = await F3.InspectionWorldAsync(fx, "g4cs27", At(2, 1, 8));
        var manager = await F2.FleetManagerAsync(fx, pi.W, "LuisM");
        await F3.SweepAsync(pi.Org, At(2, 1, 9));
        var pm = await F3.PeriodicPmAsync(fx, pi.Org);
        var inst = await F3.InstanceOkAsync(fx, pi.Org, pm, pi.Trk101);
        await F3.InstanceDueAsync(fx, inst.Id, Date(9, 30));
        // set-up SQL: the site's switch row as PackSwitchService writes it (the off move's own blocker checks are not the subject here)
        await fx.SuperExecWithoutTriggersAsync("""
            UPDATE app.pack_switch SET effective_to = greatest(now(), effective_from + interval '1 millisecond') WHERE pack_id = (SELECT id FROM platform.pack WHERE code = 'fleet')
              AND site_id = (SELECT site_id FROM app.pm_instance WHERE id = @i) AND effective_to IS NULL;
            INSERT INTO app.pack_switch (org_id, id, pack_id, scope, site_id, state, change_reason, effective_from, created_by, updated_by)
            SELECT i.org_id, uuidv7(), p.id, 'site', i.site_id, 'off', 'Fleet off at this site (G4 CS13-27 set-up)',
                   coalesce((SELECT max(s.effective_to) FROM app.pack_switch s WHERE s.pack_id = p.id AND s.site_id = i.site_id), now()), i.created_by, i.created_by
            FROM app.pm_instance i, platform.pack p WHERE i.id = @i AND p.code = 'fleet'
            """, ("i", inst.Id));
        await F3.RemindAsync(pi.Org, At(8, 31, 7));
        Assert.Equal(0L, await F2.NoticesAsync(fx, pi.Org, InspectionDueNotice, manager.Id));
    }
}
