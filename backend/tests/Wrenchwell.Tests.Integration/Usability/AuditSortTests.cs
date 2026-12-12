using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Usability;

/// <summary>
/// UX1 Round B (contract E, screen batch F4 gap G1, Developer): the audit trail pages on the server, so its sortable
/// columns sort on the server (seq, occurredAt, actorName, action, entityType, source); unknown keys are 422; no sort keeps
/// the Run 1 order (newest event first).
/// </summary>
public sealed class AuditSortTests(TestDatabase fx)
{
    [Fact]
    public async Task AuditEvents_GivenSortAndDir_WhenListed_ThenOrderedBothWaysAndDefaultUnchanged()
    {
        var admin = await fx.AdminAsync(await R2.OrgAsync(fx, "ux1-audit-sort"));
        const string q = "/api/v1/audit/events?pageSize=200";
        var asc = await UxB.ColumnAsync(admin, q + "&sort=action&dir=asc", "action");
        var desc = await UxB.ColumnAsync(admin, q + "&sort=action&dir=desc", "action");
        Assert.True(asc.Count > 1, "the new organization's setup writes several audit events");
        // the database collation decides the order of punctuation, so the test checks the order of the distinct values:
        // descending is ascending reversed, and each value's rows are together (sorted, not shuffled)
        var ascGroups = asc.Distinct().ToList();
        var descGroups = desc.Distinct().ToList();
        Assert.Equal(ascGroups.Count, asc.Select((v, i) => (v, i)).Count(x => x.i == 0 || asc[x.i - 1] != x.v));
        Assert.Equal(Enumerable.Reverse(ascGroups).ToList(), descGroups);
        Assert.Equal(asc.OrderBy(a => a).ToList(), desc.OrderBy(a => a).ToList());

        var seqDefault = await SeqAsync(admin, q);
        Assert.Equal(seqDefault.OrderByDescending(x => x).ToList(), seqDefault);
        var seqAsc = await SeqAsync(admin, q + "&sort=seq&dir=asc");
        Assert.Equal(seqAsc.OrderBy(x => x).ToList(), seqAsc);

        await R2.AssertStatusAsync(HttpStatusCode.UnprocessableEntity, await admin.GetAsync(q + "&sort=old_value&dir=asc"));
        await R2.AssertStatusAsync(HttpStatusCode.UnprocessableEntity, await admin.GetAsync(q + "&sort=action&dir=up"));
    }

    private static async Task<List<long>> SeqAsync(ApiClient c, string path) =>
        [.. (await R2.OkJsonAsync(await c.GetAsync(path)))["items"]!.AsArray().Select(i => (long)i!["seq"]!)];
}
