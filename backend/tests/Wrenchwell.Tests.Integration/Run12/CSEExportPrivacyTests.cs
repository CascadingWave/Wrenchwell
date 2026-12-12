using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Hosting;
using Wrenchwell.Modules.Notifications;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 Gate 4 security fix loop (QA30 writer B, red first; head 3b26a0b9): Compliance/Security report gate4\cse_report.md items CSE-2, CSE-11,
/// CSE-12 (Developer ruling F1057), CSE-24, CSE-25 and the CSE-33 people-read sub-item. Each item: a red-first test at the report's scenario, a
/// sibling path and a cross-organization case. Synthetic data only; R12R6 world (Plant 2 = America/New_York) on the RFI6 set-up (world at the
/// database's own time, F964; then R9Clk.Now moves forward only). QA contract (each lives here once; the Developer honours it or raises it):
/// X2a. (red, CSE-2, F1057) Dana (owner, safety coordinator) exports INC-0007 (single record). Alex (Administrator, records.export on all sites,
///      fails the incident rule) and Sam (pack_records.view + records.export at Plant 2, fails the rule) do not see it in GET /exports, and
///      GET /exports/{id}, /download and POST /verify answer exactly the unknown-export 404 (status and body apart from traceId).
/// X2b. (red, CSE-2, F1057) Lee (Supervisor at Plant 2, passes the rule, view + export at Plant 2) downloads Dana's export: 200 and exactly one
///      records.packrecord.viewed row (Lee, via export) for the download; Dana's own download writes none (guard half).
/// X2c. (red, CSE-2, F1057) Dana (records.export on all sites) requests an audit packet over the incident's day: Alex (fails the rule) does not
///      see it listed and its download answers the unknown-export 404.
/// X2d. (guard, sibling) the requester (Dana) still lists, reads, downloads and verifies her own export; Lee still lists it.
/// X2e. (guard, cross-org) Bravo's administrator gets the unknown-export 404 on Alpha's export id (detail and download) and no list row.
/// X11a. (red, CSE-11, F1057 / F949) Mo (Supervisor at Plant 1: passes the rule by role, pack_records.view at Plant 1 only) with records.export on
///      all sites: his audit packet over the incident's day names neither INC-0007's id nor its free text.
/// X11b. (guard, sibling) Lee with records.export on all sites (view at Plant 2): his audit packet carries INC-0007's events (the filter is the
///      governed-site one, not a blanket removal).
/// X11c. (guard, cross-org) Bravo's administrator's audit packet names no Alpha incident.
/// X12a. (red, CSE-12, F1057) Mo with records.export at Plant 2 (no pack_records.view there) exports INC-0007: the unknown-record 404 (same body as a
///      random id), no manifest naming the record, no viewed row.
/// X12b. (guard, sibling) the same Mo once he also holds pack_records.view at Plant 2 exports it (200).
/// X12c. (guard, cross-org) Bravo's administrator: the unknown-record 404, no manifest in Bravo.
/// X24a. (red, CSE-24, F532) the safety_incident_reported notice escalated to Sam (who cannot see the incident) carries the fixed F532 words
///      "a record needs attention" and neither the notification type's name nor the word incident, no subject record.
/// X24b. (guard, sibling) the copy to Lee (who sees it) carries the subject record.
/// X24c. (guard, cross-org) Bravo's escalation run writes no copy naming Alpha's incident.
/// X25a. (red, CSE-25) the program review link made by an incident follow-up is answered with role incident only to a viewer who may see
///      incidents: Quinn (pack_records.view at Plant 1, fails the rule) reads the review's links (200) with no link of role "incident".
/// X25b. (guard, sibling) Ines (safety coordinator) sees the link with role incident.
/// X25c. (guard, cross-org) Bravo's administrator gets the unknown-record 404 on the review's links.
/// X25d. (red, CSE-25) the truck_operator_refresher review task of INC-0009 (near miss on a forklift at Plant 2) notifies only template holders
///      who may open the incident: Tess (Technician + truck_operator_evaluator at Plant 2, fails the rule) gets no review-task notice.
/// X25e. (guard, sibling) Lee (Supervisor + coordinator + truck_operator_evaluator at Plant 2) gets it.
/// X25f. (guard, cross-org) no Bravo notification names Alpha's task.
/// X33a. (red, CSE-33 people read) a person named only in a field hidden from the caller is not listed by GET /pack-records/{id}/people: Ivy (an
///      active person of Plant 1 only) is INC-0007's investigator; the investigator field is then hidden by a field hide rule naming no role;
///      Lee (DR-11 write right at Plant 2) gets 200 without Ivy.
/// X33b. (guard, sibling) Dana (no hide rule) gets Ivy (named people are always listed, F1036).
/// X33c. (guard, cross-org) Bravo's administrator: the unknown-record 404, no Ivy.
/// </summary>
public sealed class CSEExportPrivacyTests(TestDatabase fx)
{
    private sealed record Ctx(R12R6.World W, Guid Inc);

    /// <summary>The RFI6 set-up (F964): the world at the database's own time; <paramref name="before"/> runs before INC-0007 is created by Dana at Plant 2.</summary>
    private async Task<Ctx> SetupAsync(string key, Func<R12R6.World, Task>? before = null, bool exportForDana = true)
    {
        var w = await R12R6.WorldAsync(fx, "cseb-" + key, await R12Prc.WorldStartAsync(fx) /* F1073 */);
        if (exportForDana) await AssignAsync(w, w.Dana, [w.Plant2], "records.export");
        if (before is not null) await before(w);
        Now = R6Inc.Created;
        var inc = await R6Inc.IncidentAsync(w.Dana.Client, w.Plant2);
        Now = R12R6.Nyc(2027, 5, 13, 11);
        return new Ctx(w, inc);
    }

    /// <summary>Alex assigns a custom role of <paramref name="verbs"/> to <paramref name="p"/> at <paramref name="sites"/> (null = all sites).</summary>
    private static async Task AssignAsync(R12R6.World w, R2Pack.Person p, Guid[]? sites, params string[] verbs)
    {
        var role = await R4P.RoleAsync(w.X, verbs);
        await R9Calc.OkAsync(await w.Alex.PostAsync($"{R12R6.V1}/users/{p.Id}/role-assignments",
            new { roleId = role, allSites = sites is null, siteIds = sites, reason = "QA30 set-up role (synthetic)" }), $"{p.Name} gets {string.Join(",", verbs)}");
    }

    private static Task<HttpResponseMessage> ExportAsync(ApiClient c, Guid id) =>
        R9Calc.OpPostAsync(c, R2Pack.Exports, new { kind = "single_record", entityType = "pack_record", entityId = id, formats = new[] { "electronic" } });

    private static string Day(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static Task<HttpResponseMessage> PacketAsync(ApiClient c)
    {
        var day = DateOnly.FromDateTime(R6Inc.Created.UtcDateTime);
        return R9Calc.OpPostAsync(c, R2Pack.Exports, new { kind = "audit_packet", from = Day(day.AddDays(-1)), to = Day(day.AddDays(1)), formats = new[] { "electronic" } });
    }

    private static async Task<Guid> OkIdAsync(HttpResponseMessage res, string what) => R9Calc.Id(await R9Calc.OkAsync(res, what));

    private static async Task<string> ZipTextAsync(ApiClient c, Guid export) =>
        string.Join("\n", (await R2.DownloadExportAsync(c, export)).Values.Select(b => Encoding.UTF8.GetString(b)));

    private Task<List<string>> ViewedAsync(Guid org, Guid record) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, "SELECT actor_id::text || '|' || coalesce(new_value->>'via', '') FROM audit.audit_event WHERE action = @a AND entity_id = @r ORDER BY seq",
            ("a", R12R6.PackViewed), ("r", record)));

    private Task<long> ManifestsAsync(Guid org, Guid record) =>
        fx.CountAsync(org, "SELECT count(*) FROM audit.export_manifest WHERE export_kind = 'single_record' AND scope::text LIKE '%' || @r || '%'", ("r", record.ToString()));

    private static async Task<string> ListTextAsync(ApiClient c, string who)
    {
        var res = await c.GetAsync(R2Pack.Exports);
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"{who}: GET /exports answers 200 (set-up premise): {(int)res.StatusCode} {text}");
        return text;
    }

    /// <summary>F1057: the export is not listed for <paramref name="c"/>; detail, download and verify answer exactly the unknown-export 404.</summary>
    private static async Task HiddenExportAsync(ApiClient c, Guid export, string who, bool verify = true)
    {
        Assert.DoesNotContain(export.ToString(), await ListTextAsync(c, who), StringComparison.OrdinalIgnoreCase);
        var random = Guid.CreateVersion7();
        Assert.Equal(await R12Rec.NotFoundAsync(await c.GetAsync($"{R2Pack.Exports}/{random}"), $"{who}: detail of a random export"),
            await R12Rec.NotFoundAsync(await c.GetAsync($"{R2Pack.Exports}/{export}"), $"{who}: detail of the export"));
        Assert.Equal(await R12Rec.NotFoundAsync(await c.GetAsync($"{R2Pack.Exports}/{random}/download"), $"{who}: download of a random export"),
            await R12Rec.NotFoundAsync(await c.GetAsync($"{R2Pack.Exports}/{export}/download"), $"{who}: download of the export"));
        if (verify)
        {
            Assert.Equal(await R12Rec.NotFoundAsync(await c.PostAsync($"{R2Pack.Exports}/{random}/verify", null), $"{who}: verify a random export"),
                await R12Rec.NotFoundAsync(await c.PostAsync($"{R2Pack.Exports}/{export}/verify", null), $"{who}: verify the export"));
        }
    }

    // ================================================================================= CSE-2 (F1057)

    [Fact] // X2a (red, CSE-2): Dana's single-record export of INC-0007 is not listed for Alex (all-sites exporter, fails the rule) nor Sam (export at Plant 2, fails the rule); detail, download, verify = the unknown-export 404 (today listed and 200)
    public async Task CSE2_GivenOwnersIncidentExport_WhenExporterFailingTheRuleListsOrDownloads_ThenNotListedAnd404()
    {
        R2Pack.Person? sam = null;
        var c = await SetupAsync("x2a", async w => sam = await R4P.PersonAsync(fx, w.X, "Sam", [w.Plant2], "pack_records.view", "records.export"));
        var export = await OkIdAsync(await ExportAsync(c.W.Dana.Client, c.Inc), "Dana exports INC-0007");
        await R12R6.SameAsUnknownAsync(c.W.Alex, await R12R6.GetAsync(c.W.Alex, c.Inc), "set-up premise: Alex cannot read INC-0007");
        await R12R6.SameAsUnknownAsync(sam!.Client, await R12R6.GetAsync(sam.Client, c.Inc), "set-up premise: Sam cannot read INC-0007");
        await HiddenExportAsync(c.W.Alex, export, "Alex (Administrator, all sites)");
        await HiddenExportAsync(sam.Client, export, "Sam (records.export at Plant 2)");
        Assert.Empty(await ViewedAsync(c.W.Org, c.Inc));
    }

    [Fact] // X2b (red, CSE-2): Lee (passes the rule, view + export at Plant 2) downloads Dana's export: 200 and exactly one viewed row (Lee, via export); Dana's own download none (today no row on download)
    public async Task CSE2_GivenOwnersIncidentExport_WhenNonRequesterDownloads_ThenOneViewedRow()
    {
        R2Pack.Person? lee = null;
        var c = await SetupAsync("x2b", async w =>
        {
            lee = await R2Pack.BaselinePersonAsync(fx, w.X, BaselineRoles.Supervisor, "Lee", w.Plant2);
            await AssignAsync(w, lee, [w.Plant2], "records.export");
        });
        var export = await OkIdAsync(await ExportAsync(c.W.Dana.Client, c.Inc), "Dana exports INC-0007");
        Assert.Contains(R6Inc.WhatHappened, await ZipTextAsync(c.W.Dana.Client, export), StringComparison.Ordinal);
        Assert.Empty(await ViewedAsync(c.W.Org, c.Inc)); // the owner's export and download are not views
        Assert.Contains(R6Inc.WhatHappened, await ZipTextAsync(lee!.Client, export), StringComparison.Ordinal);
        Assert.Equal([$"{lee.Id}|export"], await ViewedAsync(c.W.Org, c.Inc));
    }

    [Fact] // X2c (red, CSE-2): Dana's audit packet (records.export on all sites) over INC-0007's day is not listed for Alex (fails the rule) and its download is the unknown-export 404 (today every all-sites exporter downloads it)
    public async Task CSE2_GivenCoordinatorsAuditPacket_WhenAllSitesExporterFailingTheRuleDownloads_ThenNotListedAnd404()
    {
        var c = await SetupAsync("x2c", w => AssignAsync(w, w.Dana, null, "records.export"), exportForDana: false);
        var packet = await OkIdAsync(await PacketAsync(c.W.Dana.Client), "Dana's audit packet");
        Assert.Contains(c.Inc.ToString(), await ZipTextAsync(c.W.Dana.Client, packet), StringComparison.OrdinalIgnoreCase); // premise: the packet carries INC-0007
        await HiddenExportAsync(c.W.Alex, packet, "Alex (Administrator, all sites)");
    }

    [Fact] // X2d (guard, sibling): the requester lists, reads, downloads and verifies her own single-record export; Lee (passes the rule, export at Plant 2) still lists it
    public async Task CSE2_Sibling_GivenOwnExport_WhenRequesterAndAllowedViewerUseIt_ThenServed()
    {
        R2Pack.Person? lee = null;
        var c = await SetupAsync("x2d", async w =>
        {
            lee = await R2Pack.BaselinePersonAsync(fx, w.X, BaselineRoles.Supervisor, "Lee", w.Plant2);
            await AssignAsync(w, lee, [w.Plant2], "records.export");
        });
        var export = await OkIdAsync(await ExportAsync(c.W.Dana.Client, c.Inc), "Dana exports INC-0007");
        Assert.Contains(export.ToString(), await ListTextAsync(c.W.Dana.Client, "Dana"), StringComparison.OrdinalIgnoreCase);
        await R9Calc.OkAsync(await c.W.Dana.Client.GetAsync($"{R2Pack.Exports}/{export}"), "Dana reads her export");
        await R9Calc.OkAsync(await c.W.Dana.Client.PostAsync($"{R2Pack.Exports}/{export}/verify", null), "Dana verifies her export");
        Assert.Contains(R6Inc.WhatHappened, await ZipTextAsync(c.W.Dana.Client, export), StringComparison.Ordinal);
        Assert.Contains(export.ToString(), await ListTextAsync(lee!.Client, "Lee"), StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // X2e (guard, cross-org): Bravo's administrator gets the unknown-export 404 on Alpha's export (detail and download) and no list row
    public async Task CSE2_CrossOrg_GivenAlphaExport_WhenBravoReadsOrDownloads_ThenUnknown404()
    {
        var c = await SetupAsync("x2e");
        var export = await OkIdAsync(await ExportAsync(c.W.Dana.Client, c.Inc), "Dana exports INC-0007");
        var bravo = await R12R6.BravoAsync(fx, "cseb-x2e");
        await HiddenExportAsync(bravo.AdminA, export, "Bravo's administrator", verify: false);
        Assert.Empty(await ViewedAsync(c.W.Org, c.Inc));
    }

    // ================================================================================= CSE-11 (F1057, F949 on the audit packet)

    [Fact] // X11a (red, CSE-11): Mo (Supervisor at Plant 1, records.export on all sites, no view at Plant 2) gets an audit packet without INC-0007's id or free text (today the packet carries its create events with what_happened)
    public async Task CSE11_GivenRuleRoleElsewhere_WhenAuditPacketExported_ThenNoGovernedRecordOutsideViewSites()
    {
        R2Pack.Person? mo = null;
        var c = await SetupAsync("x11a", async w =>
        {
            mo = await R2Pack.BaselinePersonAsync(fx, w.X, BaselineRoles.Supervisor, "Mo", w.Plant1);
            await AssignAsync(w, mo, null, "records.export");
        });
        await R12R6.SameAsUnknownAsync(mo!.Client, await R12R6.GetAsync(mo.Client, c.Inc), "set-up premise: Mo cannot read INC-0007");
        var text = await ZipTextAsync(mo.Client, await OkIdAsync(await PacketAsync(mo.Client), "Mo's audit packet"));
        Assert.DoesNotContain(c.Inc.ToString(), text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(R6Inc.WhatHappened, text, StringComparison.Ordinal);
    }

    [Fact] // X11b (guard, sibling): Lee (Supervisor with view at Plant 2, records.export on all sites) gets an audit packet that carries INC-0007's events
    public async Task CSE11_Sibling_GivenViewAtTheSite_WhenAuditPacketExported_ThenRecordEventsKept()
    {
        R2Pack.Person? lee = null;
        var c = await SetupAsync("x11b", async w =>
        {
            lee = await R2Pack.BaselinePersonAsync(fx, w.X, BaselineRoles.Supervisor, "Lee", w.Plant2);
            await AssignAsync(w, lee, null, "records.export");
        });
        var text = await ZipTextAsync(lee!.Client, await OkIdAsync(await PacketAsync(lee.Client), "Lee's audit packet"));
        Assert.Contains(c.Inc.ToString(), text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // X11c (guard, cross-org): Bravo's administrator's audit packet names no Alpha incident
    public async Task CSE11_CrossOrg_GivenBravoAuditPacket_ThenNoAlphaIncident()
    {
        var c = await SetupAsync("x11c");
        var bravo = await R12R6.BravoAsync(fx, "cseb-x11c");
        var text = await ZipTextAsync(bravo.AdminA, await OkIdAsync(await PacketAsync(bravo.AdminA), "Bravo's audit packet"));
        Assert.DoesNotContain(c.Inc.ToString(), text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(R6Inc.WhatHappened, text, StringComparison.Ordinal);
    }

    // ================================================================================= CSE-12 (F1057)

    [Fact] // X12a (red, CSE-12): Mo (Supervisor at Plant 1, records.export at Plant 2, no pack_records.view at Plant 2) exporting INC-0007 gets the unknown-record 404 (today 200 with the full record); no manifest, no viewed row
    public async Task CSE12_GivenExportAtSiteWithoutView_WhenIncidentExported_ThenUnknown404()
    {
        R2Pack.Person? mo = null;
        var c = await SetupAsync("x12a", async w =>
        {
            mo = await R2Pack.BaselinePersonAsync(fx, w.X, BaselineRoles.Supervisor, "Mo", w.Plant1);
            await AssignAsync(w, mo, [w.Plant2], "records.export");
        });
        var res = await ExportAsync(mo!.Client, c.Inc);
        var text = await res.Content.ReadAsStringAsync();
        Assert.DoesNotContain(R6Inc.WhatHappened, text, StringComparison.Ordinal);
        Assert.Equal(await R12Rec.NotFoundAsync(await ExportAsync(mo.Client, Guid.CreateVersion7()), "Mo exports a random id"),
            await R12Rec.NotFoundAsync(res, "Mo exports INC-0007"));
        Assert.Equal(0L, await ManifestsAsync(c.W.Org, c.Inc));
        Assert.Empty(await ViewedAsync(c.W.Org, c.Inc));
    }

    [Fact] // X12b (guard, sibling): with pack_records.view at Plant 2 as well, Mo's export of INC-0007 is served (200) and writes his viewed row
    public async Task CSE12_Sibling_GivenExportAndViewAtSite_WhenIncidentExported_ThenServed()
    {
        R2Pack.Person? mo = null;
        var c = await SetupAsync("x12b", async w =>
        {
            mo = await R2Pack.BaselinePersonAsync(fx, w.X, BaselineRoles.Supervisor, "Mo", w.Plant1);
            await AssignAsync(w, mo, [w.Plant2], "records.export", "pack_records.view");
        });
        await R9Calc.OkAsync(await ExportAsync(mo!.Client, c.Inc), "Mo exports INC-0007");
        Assert.Equal([$"{mo.Id}|export"], await ViewedAsync(c.W.Org, c.Inc));
    }

    [Fact] // X12c (guard, cross-org): Bravo's administrator exporting Alpha's INC-0007 gets the unknown-record 404; no manifest in Bravo naming it
    public async Task CSE12_CrossOrg_GivenBravo_WhenExportsAlphaIncident_ThenUnknown404()
    {
        var c = await SetupAsync("x12c");
        var bravo = await R12R6.BravoAsync(fx, "cseb-x12c");
        Assert.Equal(await R12Rec.NotFoundAsync(await ExportAsync(bravo.AdminA, Guid.CreateVersion7()), "Bravo exports a random id"),
            await R12Rec.NotFoundAsync(await ExportAsync(bravo.AdminA, c.Inc), "Bravo exports Alpha's INC-0007"));
        Assert.Equal(0L, await ManifestsAsync(bravo.Org, c.Inc));
    }

    // ================================================================================= CSE-24 (F532 not-reveal text)

    private sealed record Esc(Ctx C, R2Pack.Person Sam, R2Pack.Person Lee, string TypeCode, string TypeName);

    /// <summary>INC-0007's safety_incident_reported notices escalated (rules on its type, wait 1 minute) to Sam (fails the rule) and Lee (passes it).</summary>
    private async Task<Esc> EscalatedAsync(string key)
    {
        R2Pack.Person? sam = null, lee = null;
        var c = await SetupAsync(key, async w =>
        {
            sam = await R4P.PersonAsync(fx, w.X, "Sam", [w.Plant2], "pack_records.view");
            lee = await R2Pack.BaselinePersonAsync(fx, w.X, BaselineRoles.Supervisor, "Lee", w.Plant2);
        }, exportForDana: false);
        var types = await fx.AsAppAsync(c.W.Org, x => Sql.RowsAsync(x, """
            SELECT DISTINCT t.code, t.name FROM app.notification n JOIN platform.notification_type t ON t.id = n.notification_type_id
            WHERE n.subject_record_id = @r AND t.code LIKE '%safety_incident_reported'
            """, ("r", c.Inc)));
        var type = Assert.Single(types).Split('|', 2);
        foreach (var target in new[] { sam!.Id, lee!.Id })
        {
            await R9Calc.OkAsync(await c.W.Alex.PostAsync($"{R12R6.V1}/notifications/escalation-rules",
                new { typeCode = type[0], waitMinutes = 1, targetKind = "user", targetId = target, repeatLimit = 2 }), "escalation rule");
        }

        await fx.SuperExecWithoutTriggersAsync("UPDATE app.notification SET created_at = created_at - interval '10 minutes' WHERE org_id = @o", ("o", c.W.Org));
        Now = R6Inc.Created.AddMinutes(30);
        await JobServices.GetRequiredService<IUnitOfWork>().RunAsync(c.W.Org, sp => sp.GetRequiredService<EscalationService>().RunAsync());
        return new Esc(c, sam, lee, type[0], type[1]);
    }

    private Task<List<string>> CopiesAsync(Guid org, Guid user) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT coalesce(subject_record_type, ''), coalesce(subject_record_id::text, ''), replace(subject || ' ' || body, '|', '/')
            FROM app.notification WHERE dedupe_key LIKE 'esc:%' AND recipient_user_id = @u ORDER BY created_at, id
            """, ("u", user)));

    [Fact] // X24a (red, CSE-24): Sam's escalated copy of the incident notice carries the F532 words "a record needs attention", not the type name nor the word incident, no subject (today "a <type name> notification was not acknowledged")
    public async Task CSE24_GivenHiddenIncidentNotice_WhenEscalatedToNonViewer_ThenFixedF532Text()
    {
        var e = await EscalatedAsync("x24a");
        var copies = await CopiesAsync(e.C.W.Org, e.Sam.Id);
        Assert.NotEmpty(copies);
        Assert.All(copies, row =>
        {
            var p = row.Split('|', 3);
            Assert.Equal((string.Empty, string.Empty), (p[0], p[1]));
            Assert.Contains("a record needs attention", p[2], StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(e.TypeName, p[2], StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("incident", p[2], StringComparison.OrdinalIgnoreCase);
        });
    }

    [Fact] // X24b (guard, sibling): Lee's escalated copy (he may see the incident) carries the subject record
    public async Task CSE24_Sibling_GivenIncidentNotice_WhenEscalatedToViewer_ThenSubjectRevealed()
    {
        var e = await EscalatedAsync("x24b");
        var copies = await CopiesAsync(e.C.W.Org, e.Lee.Id);
        Assert.NotEmpty(copies);
        Assert.All(copies, row => Assert.StartsWith($"pack_record|{e.C.Inc}|", row, StringComparison.Ordinal));
    }

    [Fact] // X24c (guard, cross-org): Bravo's escalation run writes no copy naming Alpha's incident
    public async Task CSE24_CrossOrg_GivenBravoEscalationRun_ThenNoAlphaIncident()
    {
        var e = await EscalatedAsync("x24c");
        var bravo = await R12R6.BravoAsync(fx, "cseb-x24c");
        await JobServices.GetRequiredService<IUnitOfWork>().RunAsync(bravo.Org, sp => sp.GetRequiredService<EscalationService>().RunAsync());
        Assert.Equal(0L, await fx.CountAsync(bravo.Org, "SELECT count(*) FROM app.notification WHERE subject_record_id = @r OR body LIKE '%' || @t || '%'",
            ("r", e.C.Inc), ("t", e.C.Inc.ToString())));
    }

    // ================================================================================= CSE-25 (incident existence hints)

    private sealed record Rev(R12Prc.Rw R, Guid Review, Guid Incident);

    /// <summary>The SAF-66-AC3 set-up: INC-0008 (unauthorized permit-space entry) linked to the cancelled CS-0031 puts CS-0031 on PR-2027-01 with role incident.</summary>
    private async Task<Rev> ReviewLinkedAsync(string key)
    {
        var r = await R12Prc.ReviewWorldAsync(fx, "cseb-" + key);
        await R12R6.ShippedOnAsync(fx, r.X, r.X.South);
        var review = await R12Prc.ReviewAsync(fx, r, "PR-2027-01");
        var cs0031 = await R12Prc.CancelledAsync(fx, r, "CS-0031", null);
        var inc8 = R9Calc.Id(await R12Rec.CreatedAsync(await R6Inv.CreateAsync(r.Ines.Client, r.X.South, "INC-0008", R6Inv.Fields(R6Inv.PermitSpaceEntry, Now.AddHours(-1))), "INC-0008"));
        await R12Rec.CreatedAsync(await R12Rec.LinkAsync(r.Ines.Client, inc8, "permit", cs0031), "INC-0008 links CS-0031");
        await R9Calc.OkAsync(await R2Pack.StatusAsync(r.Ines.Client, inc8, "investigating"), "INC-0008 re-evaluated by a status change");
        return new Rev(r, review, inc8);
    }

    [Fact] // X25a (red, CSE-25): Quinn (pack_records.view at Plant 1, fails the incident rule) reads PR-2027-01's links (200) and no link carries role "incident" (today the follow-up link shows role incident)
    public async Task CSE25_GivenIncidentFollowUpLink_WhenNonIncidentViewerReadsReviewLinks_ThenNoIncidentRole()
    {
        var v = await ReviewLinkedAsync("x25a");
        var quinn = await R4P.PersonAsync(fx, v.R.X, "Quinn", [v.R.X.South], "pack_records.view");
        await R12R6.SameAsUnknownAsync(quinn.Client, await R12R6.GetAsync(quinn.Client, v.Incident), "set-up premise: Quinn cannot read INC-0008");
        var links = await R12Rec.LinksAsync(quinn.Client, v.Review);
        Assert.NotEmpty(links);
        Assert.DoesNotContain(links, l => (string?)l["role"] == "incident");
        Assert.DoesNotContain(v.Incident.ToString(), string.Join("\n", links.Select(l => l.ToJsonString())), StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // X25b (guard, sibling): Ines (safety coordinator) sees the follow-up link with role incident
    public async Task CSE25_Sibling_GivenIncidentFollowUpLink_WhenCoordinatorReadsReviewLinks_ThenIncidentRoleShown()
    {
        var v = await ReviewLinkedAsync("x25b");
        Assert.Contains(await R12Rec.LinksAsync(v.R.Ines.Client, v.Review), l => (string?)l["role"] == "incident");
    }

    [Fact] // X25c (guard, cross-org): Bravo's administrator reading PR-2027-01's links gets the unknown-record 404
    public async Task CSE25_CrossOrg_GivenBravo_WhenReadingReviewLinks_ThenUnknown404()
    {
        var v = await ReviewLinkedAsync("x25c");
        var bravo = await R12R6.BravoAsync(fx, "cseb-x25c");
        Assert.Equal(await R12Rec.NotFoundAsync(await bravo.AdminA.GetAsync(R12Rec.LinksPath(Guid.CreateVersion7())), "Bravo reads a random record's links"),
            await R12Rec.NotFoundAsync(await bravo.AdminA.GetAsync(R12Rec.LinksPath(v.Review)), "Bravo reads PR-2027-01's links"));
    }

    private sealed record Truck(R6Inv.InvW W, R2Pack.Person Tess, Guid Inc9);

    /// <summary>INC-0009 (near miss on Forklift 12 at Plant 2) by Dana; Tess (Technician + truck_operator_evaluator at Plant 2); Lee also holds the evaluator template.</summary>
    private async Task<Truck> TruckAsync(string key)
    {
        var w = await R6Inv.WorldAsync(fx, "cseb-" + key);
        var tess = await R12R6.PersonAsync(fx, w.W, "Tess", BaselineRoles.Technician, "truck_operator_evaluator", w.W.Plant2);
        await R12R6.GrantAsync(w.X, w.Lee, "truck_operator_evaluator", w.W.Plant2);
        var truckClass = await R12Eq.ClassAsync(fx, w.Org, R12Eq.TruckClass);
        var loc = await fx.LocationAsync(w.Org, w.W.Plant2, "Dock " + Hex(4));
        var forklift = await R4Assets.CreateAssetAsync(w.X.AdminA, R4Assets.NewAsset(truckClass, loc, "Forklift 12", "FL12-" + Hex(4).ToUpperInvariant()));
        Now = R12R6.Nyc(2027, 5, 13, 11);
        var inc9 = R9Calc.Id(await R12Rec.CreatedAsync(await R6Inv.CreateAsync(w.Dana.Client, w.W.Plant2, "INC-0009", R6Inv.Fields(R6Inv.NearMiss, R12R6.Nyc(2027, 5, 13, 8), "minor"), forklift),
            "INC-0009"));
        Now = R12R6.Nyc(2027, 5, 14, 9);
        await R9Calc.OkAsync(await R2Pack.StatusAsync(w.Dana.Client, inc9, "investigating"), "re-evaluation by a status change");
        return new Truck(w, tess, inc9);
    }

    private Task<long> TaskNoticesAsync(Guid org, Guid incident, Guid user) =>
        fx.CountAsync(org, """
            SELECT count(*) FROM app.notification n JOIN app.review_task t ON t.org_id = n.org_id AND n.dedupe_key LIKE 'review_task_created:' || replace(t.id::text, '-', '') || ':%'
            WHERE t.subject_kind = 'pack_record' AND t.subject_id = @r AND n.recipient_user_id = @u
            """, ("r", incident), ("u", user));

    private Task<long> RefresherTasksAsync(Guid org, Guid incident) =>
        fx.CountAsync(org, """
            SELECT count(*) FROM app.review_task t JOIN app.review_task_template tt ON tt.org_id = t.org_id AND tt.id = t.template_id
            WHERE tt.code LIKE '%truck_operator_refresher' AND t.subject_kind = 'pack_record' AND t.subject_id = @r
            """, ("r", incident));

    [Fact] // X25d (red, CSE-25): Tess (truck_operator_evaluator holder, fails the incident rule) gets no review-task notice for INC-0009's refresher task (today every template holder is notified)
    public async Task CSE25_GivenRefresherTaskOnIncident_WhenHolderCannotOpenIncident_ThenNotNotified()
    {
        var t = await TruckAsync("x25d");
        Assert.Equal(1L, await RefresherTasksAsync(t.W.Org, t.Inc9)); // set-up premise
        await R12R6.SameAsUnknownAsync(t.Tess.Client, await R12R6.GetAsync(t.Tess.Client, t.Inc9), "set-up premise: Tess cannot read INC-0009");
        Assert.Equal(0L, await TaskNoticesAsync(t.W.Org, t.Inc9, t.Tess.Id));
    }

    [Fact] // X25e (guard, sibling): Lee (evaluator holder who may open the incident) gets the review-task notice
    public async Task CSE25_Sibling_GivenRefresherTaskOnIncident_WhenHolderMayOpen_ThenNotified()
    {
        var t = await TruckAsync("x25e");
        Assert.True(await TaskNoticesAsync(t.W.Org, t.Inc9, t.W.Lee.Id) >= 1, "Lee is notified of the refresher task");
    }

    [Fact] // X25f (guard, cross-org): no Bravo notification names Alpha's refresher task or INC-0009
    public async Task CSE25_CrossOrg_GivenAlphaRefresherTask_ThenNoBravoNotice()
    {
        var t = await TruckAsync("x25f");
        var bravo = await R12R6.BravoAsync(fx, "cseb-x25f");
        Assert.Equal(0L, await fx.CountAsync(bravo.Org, "SELECT count(*) FROM app.notification WHERE subject_record_id = @r OR body LIKE '%' || @t || '%'",
            ("r", t.Inc9), ("t", t.Inc9.ToString())));
    }

    // ================================================================================= CSE-33 (people read: people named in hidden fields)

    private sealed record Named(R6Inv.InvW W, Guid Inc, R2Pack.Person Ivy);

    /// <summary>
    /// INC-0007 with investigator Ivy (an active person of Plant 1 only), then (when <paramref name="hide"/>) a field hide rule naming no role on
    /// the investigator field (a field is hidden only when every role of the person hides it, RecordVisibility.HiddenFields; a rule naming no
    /// role hides it from everyone).
    /// </summary>
    private async Task<Named> NamedAsync(string key, bool hide = true)
    {
        var w = await R6Inv.WorldAsync(fx, "cseb-" + key);
        var ivy = await R2Pack.BaselinePersonAsync(fx, w.X, BaselineRoles.Technician, "Ivy", w.W.Plant1);
        var inc = await R6Inv.Inc0007Async(w);
        Now = R12R6.Nyc(2027, 5, 14, 9);
        await R9Calc.OkAsync(await R6Inv.PatchAsync(w.Dana.Client, inc, new() { ["investigator"] = ivy.Id.ToString() }), "Dana names Ivy as investigator");
        if (hide) await R4P.RuleOkAsync(w.X.AdminA, "field", R12R6.Incident, "investigator", null, "hide");
        return new Named(w, inc, ivy);
    }

    private static async Task<string> PeopleTextAsync(ApiClient c, Guid rec, string who)
    {
        var res = await c.GetAsync($"{R12R6.PackRecords}/{rec}/people");
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"{who}: the people read answers 200: {(int)res.StatusCode} {text}");
        return text;
    }

    [Fact] // X33a (red, CSE-33): Lee (write right, investigator field hidden from everyone) reads INC-0007's people (200) without Ivy, who is named only in the hidden field (today NamedOnAsync adds her)
    public async Task CSE33_GivenPersonNamedOnlyInHiddenField_WhenPeopleRead_ThenNotListed()
    {
        var n = await NamedAsync("x33a");
        var rec = await R6Inv.ReadAsync(n.W.Lee.Client, n.Inc);
        Assert.False((rec["fields"] as JsonObject)?.ContainsKey("investigator") ?? false, $"set-up premise: the investigator field is hidden from Lee: {rec.ToJsonString()}");
        var text = await PeopleTextAsync(n.W.Lee.Client, n.Inc, "Lee");
        Assert.DoesNotContain(n.Ivy.Id.ToString(), text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // X33b (guard, sibling): without a hide rule, Lee's people read lists Ivy (named people always included, F1036)
    public async Task CSE33_Sibling_GivenNoHideRule_WhenPeopleRead_ThenNamedPersonListed()
    {
        var n = await NamedAsync("x33b", hide: false);
        Assert.Contains(n.Ivy.Id.ToString(), await PeopleTextAsync(n.W.Lee.Client, n.Inc, "Lee"), StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // X33c (guard, cross-org): Bravo's administrator reading INC-0007's people gets the unknown-record 404 and no Ivy
    public async Task CSE33_CrossOrg_GivenBravo_WhenPeopleRead_ThenUnknown404()
    {
        var n = await NamedAsync("x33c");
        var bravo = await R12R6.BravoAsync(fx, "cseb-x33c");
        var real = await bravo.AdminA.GetAsync($"{R12R6.PackRecords}/{n.Inc}/people");
        Assert.Equal(await R12Rec.NotFoundAsync(await bravo.AdminA.GetAsync($"{R12R6.PackRecords}/{Guid.CreateVersion7()}/people"), "Bravo: random id"),
            await R12Rec.NotFoundAsync(real, "Bravo: INC-0007"));
    }
}
