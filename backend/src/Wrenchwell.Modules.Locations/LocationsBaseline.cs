using Wrenchwell.Modules.Tenancy.Contracts;

namespace Wrenchwell.Modules.Locations;

/// <summary>Per-organization baseline of the location tree: the site (root) node type. Idempotent.</summary>
public sealed class LocationsBaseline(LocationTypeService types) : ITenantBaselineStep
{
    public async Task EnsureAsync(CancellationToken ct = default) => await types.EnsureRootTypeAsync(ct);
}
