using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13;

/// <summary>
/// FX13-3 (complete security read, red first; STAGED, not in the repo): incident privacy in exports, packets and the audit viewer. Defects
/// FX13-3-D1, D2 and D3 of docs/security/FX13-3_security_read.md. Set-ups reuse the Run 12 Gate 4 worlds (CSEExportPrivacyTests,
/// CSEAuditViewerTests). Synthetic data only.
/// D1 (red, CSE-25 residual): the follow-up link of INC-0008 puts permit CS-0031 on review PR-2027-01 with role "incident". GET
///     /pack-records/{id}/links neutralizes the role for a reader an incident type is hidden from (PackRecordLinksEntries.cs:37-38), but the
///     single-record export (related.json: FollowerRowsAsync, ExportService.cs:711-731; audit-trail.json) and the record packet (links part:
///     PacketSafetyKinds.cs:214; audit trail of records.packlink.added, payload role) carry it raw.
/// D2 (red, F1060 / CSE-14 scope; Orchestrator to confirm the ruling covers the packet): the audit viewer redacts detail_only free text of an
///     audit_reads type for every reader (AuditServices.cs:75-80); the audit packet does not (ExportService.cs:420-422), so INC-0007's
///     what_happened leaves in full with no viewed row.
/// D3 (red): with audit.view on all sites and failing the incident rule, the audit viewer lists the reviews.task.created row of INC-0009's
///     truck_operator_refresher task (subject_id = the incident id): PackAuditVisibility.WithoutPackRecords (PackAuditVisibility.cs:52-70) does
///     not cover review_task events whose subject is a hidden record.
/// NC controls: the premise rows exist in the database (the link has role incident; the events exist), so a green result is never vacuous.
/// </summary>
public sealed class FX13_3IncidentPrivacyTests(TestDatabase fx)
{
    private static readonly Regex IncidentRole = new("\"role\"\\s*:\\s*\"incident\"", RegexOptions.CultureInvariant);

    private static async Task AssignAsync(R12R6.World w, R2Pack.Person p, Guid[]? sites, params string[] verbs)
    {
        var role = await R4P.RoleAsync(w.X, verbs);
        await R9Calc.OkAsync(await w.Alex.PostAsync($"{R12R6.V1}/users/{p.Id}/role-assignments",
            new { roleId = role, allSites = sites is null, siteIds = sites, reason = "FX13-3 set-up role (synthetic)" }), $"{p.Name} gets {string.Join(",", verbs)}");
    }

    private static async Task<string> ZipTextAsync(ApiClient c, Guid export) =>
        string.Join("\n", (await R2.DownloadExportAsync(c, export)).Values.Select(b => Encoding.UTF8.GetString(b)));

    // ================================================================================= D1: the incident link role outside the links list

    private sealed record Rev(R12Prc.Rw R, Guid Review, Guid Incident);

    /// <summary>The SAF-66-AC3 set-up of CSEExportPrivacyTests.ReviewLinkedAsync: INC-0008 linked to the cancelled CS-0031 puts CS-0031 on PR-2027-01 with role incident.</summary>
    private async Task<Rev> ReviewLinkedAsync(string key)
    {
        var r = await R12Prc.ReviewWorldAsync(fx, "fx3d1-" + key);
        await R12R6.ShippedOnAsync(fx, r.X, r.X.South);
        var review = await R12Prc.ReviewAsync(fx, r, "PR-2027-01");
        var cs0031 = await R12Prc.CancelledAsync(fx, r, "CS-0031", null);
        var inc8 = R9Calc.Id(await R12Rec.CreatedAsync(await R6Inv.CreateAsync(r.Ines.Client, r.X.South, "INC-0008", R6Inv.Fields(R6Inv.PermitSpaceEntry, Now.AddHours(-1))), "INC-0008"));
        await R12Rec.CreatedAsync(await R12Rec.LinkAsync(r.Ines.Client, inc8, "permit", cs0031), "INC-0008 links CS-0031");
        await R9Calc.OkAsync(await R2Pack.StatusAsync(r.Ines.Client, inc8, "investigating"), "INC-0008 re-evaluated by a status change");
        // NC premise: the follow-up link with role incident exists on the review
        Assert.Equal(1L, await fx.CountAsync(r.X.Org, "SELECT count(*) FROM app.pack_record_link WHERE pack_record_id = @r AND role = 'incident'", ("r", review)));
        return new Rev(r, review, inc8);
    }

    [Fact] // FX13-3-D1a (red): Quinn (pack_records.view + records.export at Plant 1, fails the incident rule) exports PR-2027-01 as a single record: no "role":"incident" in related.json or the audit trail (today the raw link row and the records.packlink.added payload carry it)
    public async Task FX13_3_D1a_GivenIncidentFollowUpLink_WhenNonIncidentViewerExportsReview_ThenNoIncidentRole()
    {
        var v = await ReviewLinkedAsync("a");
        var quinn = await R4P.PersonAsync(fx, v.R.X, "Quinn", [v.R.X.South], "pack_records.view", "records.export");
        await R12R6.SameAsUnknownAsync(quinn.Client, await R12R6.GetAsync(quinn.Client, v.Incident), "set-up premise: Quinn cannot read INC-0008");
        var export = R9Calc.Id(await R9Calc.OkAsync(await R9Calc.OpPostAsync(quinn.Client, R2Pack.Exports,
            new { kind = "single_record", entityType = "pack_record", entityId = v.Review, formats = new[] { "electronic" } }), "Quinn exports PR-2027-01"));
        var text = await ZipTextAsync(quinn.Client, export);
        Assert.False(IncidentRole.IsMatch(text), "the single-record export of the review carries no link role incident for a reader incidents are hidden from (CSE-25)");
        Assert.DoesNotContain(v.Incident.ToString(), text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // FX13-3-D1b (red): Quinn with the packet export verbs at Plant 1 requests the pack_record packet of PR-2027-01: no "role":"incident" in any part (today records/links and audit_trail carry it)
    public async Task FX13_3_D1b_GivenIncidentFollowUpLink_WhenNonIncidentViewerRequestsReviewPacket_ThenNoIncidentRole()
    {
        var v = await ReviewLinkedAsync("b");
        var quinn = await R4P.PersonAsync(fx, v.R.X, "Quinn", [v.R.X.South], R6Rpt.ExportVerbs);
        await R12R6.SameAsUnknownAsync(quinn.Client, await R12R6.GetAsync(quinn.Client, v.Incident), "set-up premise: Quinn cannot read INC-0008");
        var (_, _, job, zip) = await R7.PacketAsync(v.R.X, quinn.Client, "pack_record", v.Review);
        Assert.True(zip is not null, $"Quinn's packet is ready: {job.ToJsonString()}");
        foreach (var (name, bytes) in zip!.Where(e => !e.Key.StartsWith("files/", StringComparison.Ordinal)))
        {
            var text = Encoding.UTF8.GetString(bytes);
            Assert.False(IncidentRole.IsMatch(text), $"packet part {name} carries no link role incident for a reader incidents are hidden from (CSE-25)");
            Assert.DoesNotContain(v.Incident.ToString(), text, StringComparison.OrdinalIgnoreCase);
        }
    }

    // ================================================================================= D2: detail_only free text in the audit packet

    [Fact] // FX13-3-D2 (red; ruling F1060 scope to confirm): Lee (Supervisor, view at Plant 2, records.export on all sites) gets an audit packet over INC-0007's day that carries its events but not the detail_only what_happened text (today the full text)
    public async Task FX13_3_D2_GivenAuditReadsIncident_WhenAuditPacketExported_ThenDetailOnlyTextRedacted()
    {
        var w = await R12R6.WorldAsync(fx, "fx3d2", await R12Prc.WorldStartAsync(fx));
        var lee = await R2Pack.BaselinePersonAsync(fx, w.X, BaselineRoles.Supervisor, "Lee", w.Plant2);
        await AssignAsync(w, lee, null, "records.export");
        Now = R6Inc.Created;
        var inc = await R6Inc.IncidentAsync(w.Dana.Client, w.Plant2);
        Now = R12R6.Nyc(2027, 5, 13, 11);
        var day = DateOnly.FromDateTime(R6Inc.Created.UtcDateTime);
        var packet = R9Calc.Id(await R9Calc.OkAsync(await R9Calc.OpPostAsync(lee.Client, R2Pack.Exports, new
        {
            kind = "audit_packet", from = day.AddDays(-1).ToString("yyyy-MM-dd"), to = day.AddDays(1).ToString("yyyy-MM-dd"), formats = new[] { "electronic" },
        }), "Lee's audit packet"));
        var text = await ZipTextAsync(lee.Client, packet);
        Assert.Contains(inc.ToString(), text, StringComparison.OrdinalIgnoreCase); // NC: the events are in the packet (X11b)
        foreach (var t in new[] { R6Inc.WhatHappened, R6Inc.ImmediateAction, R6Inc.PeopleInvolved })
            Assert.False(text.Contains(t, StringComparison.Ordinal), $"the audit packet redacts the detail_only text \"{t}\" as the audit viewer does (F1060)");
    }

    // ================================================================================= D3: review task events about a hidden incident

    [Fact] // FX13-3-D3 (red): Ava (audit.view on all sites, pack_records.view at Plant 2, no incident template) lists review_task events: none names INC-0009 or truck_operator_refresher (today reviews.task.created with subject_id INC-0009 is listed)
    public async Task FX13_3_D3_GivenRefresherTaskOnHiddenIncident_WhenAuditorListsReviewTaskEvents_ThenNotListed()
    {
        var w = await R6Inv.WorldAsync(fx, "fx3d3");
        await R12R6.GrantAsync(w.X, w.Lee, "truck_operator_evaluator", w.W.Plant2);
        var truckClass = await R12Eq.ClassAsync(fx, w.Org, R12Eq.TruckClass);
        var loc = await fx.LocationAsync(w.Org, w.W.Plant2, "Dock " + Hex(4));
        var forklift = await R4Assets.CreateAssetAsync(w.X.AdminA, R4Assets.NewAsset(truckClass, loc, "Forklift 12", "FL12-" + Hex(4).ToUpperInvariant()));
        Now = R12R6.Nyc(2027, 5, 13, 11);
        var inc9 = R9Calc.Id(await R12Rec.CreatedAsync(await R6Inv.CreateAsync(w.Dana.Client, w.W.Plant2, "INC-0009", R6Inv.Fields(R6Inv.NearMiss, R12R6.Nyc(2027, 5, 13, 8), "minor"), forklift),
            "INC-0009"));
        Now = R12R6.Nyc(2027, 5, 14, 9);
        await R9Calc.OkAsync(await R2Pack.StatusAsync(w.Dana.Client, inc9, "investigating"), "re-evaluation by a status change");

        var ava = await R4P.PersonAsync(fx, w.X, "Ava", [w.W.Plant2], "pack_records.view");
        var auditRole = await R4P.RoleAsync(w.X, "audit.view");
        await R9Calc.OkAsync(await w.W.Alex.PostAsync($"{R12R6.V1}/users/{ava.Id}/role-assignments",
            new { roleId = auditRole, allSites = true, siteIds = (Guid[]?)null, reason = "Reads the audit trail (FX13-3 set-up)" }), "Ava gets audit.view at all sites");
        await R12R6.SameAsUnknownAsync(ava.Client, await R12R6.GetAsync(ava.Client, inc9), "set-up premise: Ava cannot read INC-0009");
        // NC premise: the review task event about INC-0009 exists
        Assert.True(await fx.CountAsync(w.Org, "SELECT count(*) FROM audit.audit_event WHERE entity_type = 'review_task' AND new_value->>'subject_id' = @r", ("r", inc9.ToString())) >= 1);

        var res = await ava.Client.GetAsync($"{R2Pack.V1}/audit/events?entityType=review_task&pageSize=200");
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"Ava lists the review task events: {(int)res.StatusCode} {text}");
        Assert.DoesNotContain(inc9.ToString(), text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("truck_operator_refresher", text, StringComparison.Ordinal);
    }
}
