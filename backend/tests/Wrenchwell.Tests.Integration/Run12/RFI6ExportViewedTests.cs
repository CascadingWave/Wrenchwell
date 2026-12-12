using System.Net;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 review fix cluster I item 6 (QA29, red first; head 0f57d467): work\fixitems_r6b.txt item 6 (LOW Confirmed). ExportService.PackViewedAsync
/// lacks the system-job skip and the audit_write_failed wrapper of PackRecordPrivacy.ViewedAsync. QA contract:
/// I6a. With records.packrecord.viewed refused, Lee's single-record export of INC-0007 answers 500 with code audit_write_failed (the read rule's
///      words), carries no record content, and leaves no export manifest of the record (red: today an unwrapped audit failure).
/// I6b. Sibling paths: with the writer working, Lee's export writes exactly one viewed row (via export) and Dana's own export writes none (guard).
///      The system-job skip is not drivable over HTTP: pinned by the structural twin Run12RoundRFITests.I6 (red).
/// I6c. Cross-organization: Bravo's administrator exporting Alpha's INC-0007 gets the unknown-id 404 body, no viewed row in Alpha (guard).
/// R12R6 world (Plant 2, America/New_York); Lee holds records.export at Plant 2 through a custom role (the SAF65_AC2 set-up).
/// </summary>
public sealed class RFI6ExportViewedTests(TestDatabase fx)
{
    private async Task<(R12R6.World W, R2Pack.Person Lee, Guid Inc)> SetupAsync(string key)
    {
        // the SAF65_AC2 set-up (Developer ruling F964): the world at the database's own time, so the export's audit rows never precede the
        // fixture's system-clock rows; Now then moves forward only
        var w = await R12R6.WorldAsync(fx, key, await R12Prc.WorldStartAsync(fx) /* F1073 */);
        var lee = await R2Pack.BaselinePersonAsync(fx, w.X, BaselineRoles.Supervisor, "Lee", w.Plant2);
        var exportRole = await R4P.RoleAsync(w.X, "records.export");
        foreach (var p in new[] { lee, w.Dana })
        {
            await R9Calc.OkAsync(await w.Alex.PostAsync($"{R12R6.V1}/users/{p.Id}/role-assignments",
                new { roleId = exportRole, allSites = false, siteIds = new[] { w.Plant2 }, reason = "Exports records at Plant 2 (QA29 set-up)" }), $"{p.Name} gets records.export at Plant 2");
        }

        Now = R6Inc.Created;
        var inc = await R6Inc.IncidentAsync(w.Dana.Client, w.Plant2);
        Now = R12R6.Nyc(2027, 5, 13, 11);
        return (w, lee, inc);
    }

    private static Task<HttpResponseMessage> ExportAsync(ApiClient c, Guid id) =>
        R9Calc.OpPostAsync(c, R2Pack.Exports, new { kind = "single_record", entityType = "pack_record", entityId = id, formats = new[] { "electronic" } });

    private Task<List<string>> ViewedAsync(Guid org, Guid record) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, "SELECT actor_id::text || '|' || coalesce(new_value->>'via', '') FROM audit.audit_event WHERE action = @a AND entity_id = @r ORDER BY seq",
            ("a", R12R6.PackViewed), ("r", record)));

    private Task<long> ManifestsAsync(Guid org, Guid record) =>
        fx.CountAsync(org, "SELECT count(*) FROM audit.export_manifest WHERE export_kind = 'single_record' AND scope::text LIKE '%' || @r || '%'", ("r", record.ToString()));

    // ================================================================================= I6a (red)

    [Fact] // I6a (red, fail closed): viewed row refused -> Lee's single-record export answers 500 audit_write_failed, no record content, no manifest, no viewed row
    public async Task I6_GivenViewedRowRefused_WhenNonOwnerExports_Then500AuditWriteFailed()
    {
        var (w, lee, inc) = await SetupAsync("rfi6a");
        var res = await R9Calc.WithAuditRefusedAsync(fx, w.Org, R12R6.PackViewed, () => ExportAsync(lee.Client, inc));
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.InternalServerError && text.Contains("audit_write_failed", StringComparison.Ordinal),
            $"I6a: the export with the viewed row refused answers 500 audit_write_failed: {(int)res.StatusCode} {text}");
        Assert.DoesNotContain(R6Inc.WhatHappened, text, StringComparison.Ordinal);
        Assert.Equal(0L, await ManifestsAsync(w.Org, inc));
        Assert.Empty(await ViewedAsync(w.Org, inc));
    }

    // ================================================================================= I6b sibling (guard)

    [Fact] // I6b (guard): with the writer working Lee's export writes exactly one viewed row via export; Dana's own export writes none
    public async Task I6_Sibling_GivenWriterWorking_WhenExported_ThenOneRowForNonOwnerNoneForOwner()
    {
        var (w, lee, inc) = await SetupAsync("rfi6g");
        await R9Calc.OkAsync(await ExportAsync(w.Dana.Client, inc), "Dana exports her own incident");
        Assert.Empty(await ViewedAsync(w.Org, inc));
        await R9Calc.OkAsync(await ExportAsync(lee.Client, inc), "Lee exports INC-0007");
        Assert.Equal([$"{lee.Id}|export"], await ViewedAsync(w.Org, inc));
    }

    // ================================================================================= I6c cross-organization (guard)

    [Fact] // I6c cross-org: Bravo's administrator exports Alpha's INC-0007 -> the unknown-id 404 body; no viewed row in Alpha, no manifest in Bravo naming it
    public async Task I6_CrossOrg_GivenBravo_WhenExportsAlphaIncident_Then404NoRow()
    {
        var (w, _, inc) = await SetupAsync("rfi6x");
        var bravo = await R12R6.BravoAsync(fx, "rfi6x");
        Assert.Equal(await R12Rec.NotFoundAsync(await ExportAsync(bravo.AdminA, Guid.CreateVersion7()), "Bravo exports a random id"),
            await R12Rec.NotFoundAsync(await ExportAsync(bravo.AdminA, inc), "Bravo exports Alpha's INC-0007"));
        Assert.Empty(await ViewedAsync(w.Org, inc));
        Assert.Equal(0L, await ManifestsAsync(bravo.Org, inc));
    }
}
