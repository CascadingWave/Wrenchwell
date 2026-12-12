using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Retention.Contracts;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// Run 15 R1 (REC-12, O3): the live content of work-order step signatures for the bulk verify, built by the one step content builder of the
/// signing service (<see cref="SignatureService.StepContent"/>); read under the caller's organization (RLS), no visibility filter (a system run).
/// </summary>
public sealed class WorkSignatureContent(AppDbContext db) : IWorkSignatureContent
{
    public async Task<IReadOnlyDictionary<Guid, JsonElement>> StepContentsAsync(IReadOnlyCollection<Guid> stepIds, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(stepIds);
        if (stepIds.Count == 0) return new Dictionary<Guid, JsonElement>();
        var steps = await db.Set<WorkOrderStep>().AsNoTracking().Where(s => stepIds.Contains(s.Id)).ToListAsync(ct);
        return steps.ToDictionary(s => s.Id, s =>
        {
            using var doc = JsonDocument.Parse(SignatureService.StepContent(s).ToJsonString());
            return doc.RootElement.Clone();
        });
    }
}
