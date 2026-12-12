using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Audit;

/// <summary>PLT-22 / obligation O2: the per-organization SHA-256 audit chain can be recomputed from stored rows.</summary>
public sealed class AuditChainTests(TestDatabase fx)
{
    [Fact]
    public async Task PLT22_GivenProvisionedOrganization_WhenRecomputingEveryRowHashInSeqOrder_ThenHashesAndLinksMatch()
    {
        var (events, head) = await fx.RunAsync(fx.Alpha.OrgId, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            return (await db.Set<AuditEvent>().AsNoTracking().OrderBy(e => e.Seq).ToListAsync(), await db.Set<AuditChainHead>().AsNoTracking().SingleAsync());
        });

        Assert.True(events.Count >= 5, $"provisioning and user creation should have written audit rows, found {events.Count}");
        Assert.All(events, e => Assert.Equal(fx.Alpha.OrgId, e.OrgId));
        var expectedPrev = new byte[32];
        for (var i = 0; i < events.Count; i++)
        {
            var e = events[i];
            Assert.Equal((long)(i + 1), (long)e.Seq);
            Assert.Equal(expectedPrev, e.PrevHash);
            Assert.Equal(Convert.ToHexString(e.RowHash), Convert.ToHexString(AuditWriter.ComputeRowHash(e)));
            expectedPrev = e.RowHash;
        }

        Assert.Equal((long)events[^1].Seq, (long)head.LastSeq);
        Assert.Equal(events[^1].RowHash, head.LastHash);
    }

    [Fact] // control: the recomputation detects a changed value (the check is not blind)
    public async Task PLT22_GivenStoredRow_WhenAFieldIsAlteredInMemory_ThenRecomputedHashDiffers()
    {
        var e = await fx.RunAsync(fx.Alpha.OrgId, sp => sp.GetRequiredService<AppDbContext>().Set<AuditEvent>().AsNoTracking().OrderBy(x => x.Seq).FirstAsync());
        Assert.Equal(e.RowHash, AuditWriter.ComputeRowHash(e));
        e.Action += ".tampered";
        Assert.NotEqual(e.RowHash, AuditWriter.ComputeRowHash(e));
    }
}
