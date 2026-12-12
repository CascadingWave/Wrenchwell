using System.Net;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 review fix cluster I item 5 (QA29, red first; head 0f57d467): work\fixitems_r6b.txt item 5 under ruling F1034 (RS incident privacy,
/// audit, conservative): the reads that return record content of an audit_reads type - entries, links, signatures, signature slots (and
/// addenda lists) - write the records.packrecord.viewed row exactly as the detail read does: one row per call, the reader as actor, the record
/// as entity; the creator and system jobs skipped; fail closed (500 audit_write_failed, no record content). QA contract:
/// I5a. Lee (incident viewer, not the creator) calls GET /pack-records/{id}/entries, /links, /signatures, /signature-slots on INC-0007: each
///      call adds exactly ONE viewed row with actor Lee (red: none today).
/// I5b. Sibling paths: Dana (the creator) calling the same four reads adds none (guard); with the viewed row refused, Lee's entries read answers
///      500 audit_write_failed without the record's content (red); the detail read still writes its one row (guard).
/// I5c. Cross-organization: Bravo's administrator calling the four reads on Alpha's INC-0007 gets the unknown-id 404 body each time and no
///      viewed row is written in Alpha (guard).
/// Assumption A-I5 (reported): pack records have no addenda LIST route (GET /pack-records/{id}/addenda does not exist; addenda travel in the
/// detail read, which already writes its row), so the addenda item of F1034 has no separate read to test. A system-job read is not drivable
/// over HTTP; the skip is the shared PackRecordPrivacy.ViewedAsync rule (covered by the existing SAF-65 tests and the RFI structural twin).
/// </summary>
public sealed class RFI5SubReadViewedTests(TestDatabase fx)
{
    private static readonly string[] Reads = ["entries", "links", "signatures", "signature-slots"];

    private static string SubPath(Guid id, string read) => $"{R12R6.PackRecords}/{id}/{read}";

    private async Task<(R12R6.World W, R2Pack.Person Lee, Guid Inc)> SetupAsync(string key)
    {
        var w = await R12R6.WorldAsync(fx, key);
        var lee = await R2Pack.BaselinePersonAsync(fx, w.X, BaselineRoles.Supervisor, "Lee", w.Plant2);
        Now = R6Inc.Created;
        var inc = await R6Inc.IncidentAsync(w.Dana.Client, w.Plant2);
        Now = R12R6.Nyc(2027, 5, 13, 11);
        return (w, lee, inc);
    }

    private Task<List<string>> ViewersAsync(Guid org, Guid record) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, "SELECT actor_id::text FROM audit.audit_event WHERE action = @a AND entity_id = @r ORDER BY seq", ("a", R12R6.PackViewed), ("r", record)));

    // ================================================================================= I5a (red)

    [Fact] // I5a (red, F1034): each of Lee's four sub-reads of INC-0007 (200) adds exactly one records.packrecord.viewed with actor Lee
    public async Task I5_GivenNonOwner_WhenSubReadsCalled_ThenOneViewedRowEach()
    {
        var (w, lee, inc) = await SetupAsync("rfi5a");
        var problems = new List<string>();
        foreach (var read in Reads)
        {
            var before = (await ViewersAsync(w.Org, inc)).Count;
            var res = await lee.Client.GetAsync(SubPath(inc, read));
            Assert.True(res.StatusCode == HttpStatusCode.OK, $"Lee GET {read}: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
            var after = await ViewersAsync(w.Org, inc);
            if (after.Count != before + 1 || after[^1] != lee.Id.ToString()) problems.Add($"{read}: {before} -> {after.Count} rows");
        }

        Assert.True(problems.Count == 0, "I5a (F1034): one viewed row per sub-read: " + string.Join("; ", problems));
    }

    // ================================================================================= I5b sibling (guards + red)

    [Fact] // I5b (guard): Dana (the creator) calls the four sub-reads and the detail: no viewed row; Lee's detail read writes its one row
    public async Task I5_Sibling_GivenCreator_WhenSubReadsCalled_ThenNoRowDetailStillOne()
    {
        var (w, lee, inc) = await SetupAsync("rfi5o");
        foreach (var read in Reads) Assert.Equal(HttpStatusCode.OK, (await w.Dana.Client.GetAsync(SubPath(inc, read))).StatusCode);
        await R6Inc.ReadAsync(w.Dana.Client, inc, "Dana reads her own incident");
        Assert.Empty(await ViewersAsync(w.Org, inc));
        await R6Inc.ReadAsync(lee.Client, inc, "Lee opens INC-0007");
        Assert.Equal([lee.Id.ToString()], await ViewersAsync(w.Org, inc));
    }

    [Fact] // I5b (red, fail closed): with records.packrecord.viewed refused, Lee's entries and signature-slots reads answer 500 audit_write_failed with no record content, and no row
    public async Task I5_Sibling_GivenViewedRowRefused_WhenSubRead_Then500AuditWriteFailed()
    {
        var (w, lee, inc) = await SetupAsync("rfi5f");
        foreach (var read in new[] { "entries", "signature-slots" })
        {
            var res = await R9Calc.WithAuditRefusedAsync(fx, w.Org, R12R6.PackViewed, () => lee.Client.GetAsync(SubPath(inc, read)));
            var text = await res.Content.ReadAsStringAsync();
            Assert.True(res.StatusCode == HttpStatusCode.InternalServerError && text.Contains("audit_write_failed", StringComparison.Ordinal),
                $"I5b (F1034 fail closed): {read} with the viewed row refused: {(int)res.StatusCode} {text}");
            Assert.DoesNotContain("\"items\"", text, StringComparison.Ordinal);
        }

        Assert.Empty(await ViewersAsync(w.Org, inc));
    }

    // ================================================================================= I5c cross-organization (guard)

    [Fact] // I5c cross-org: Bravo's administrator calls the four sub-reads on Alpha's INC-0007 -> the unknown-id 404 body each, no viewed row in Alpha
    public async Task I5_CrossOrg_GivenBravo_WhenSubReads_Then404NoRow()
    {
        var (w, _, inc) = await SetupAsync("rfi5x");
        var bravo = await R12R6.BravoAsync(fx, "rfi5x");
        foreach (var read in Reads)
        {
            Assert.Equal(await R12Rec.NotFoundAsync(await bravo.AdminA.GetAsync(SubPath(Guid.CreateVersion7(), read)), $"Bravo {read} of a random id"),
                await R12Rec.NotFoundAsync(await bravo.AdminA.GetAsync(SubPath(inc, read)), $"Bravo {read} of Alpha's INC-0007"));
        }

        Assert.Empty(await ViewersAsync(w.Org, inc));
        Assert.Equal(0L, await fx.CountAsync(bravo.Org, "SELECT count(*) FROM audit.audit_event WHERE action = @a AND entity_id = @r", ("a", R12R6.PackViewed), ("r", inc)));
    }
}
