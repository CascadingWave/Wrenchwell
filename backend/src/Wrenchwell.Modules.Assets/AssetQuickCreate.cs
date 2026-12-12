using Wrenchwell.Modules.Assets.Contracts;

namespace Wrenchwell.Modules.Assets;

/// <summary>Run 14 R1 (F1308; REF-10): IAssetQuickCreate over the one Add asset path (AssetService.CreateAsync), in the caller's unit of work.</summary>
public sealed class AssetQuickCreate(AssetService assets) : IAssetQuickCreate
{
    public Task<CreatedAsset> CreateAsync(CreateAsset req, CancellationToken ct = default) => assets.CreateAsync(req, ct);
}

/// <summary>Run 14 R1 (REF-06): IAttributeBatchPort over the attribute batch (VehicleAttributeBatch, the one batch path).</summary>
public sealed class AttributeBatchPort(VehicleAttributeBatch batch) : IAttributeBatchPort
{
    public async Task<IReadOnlyList<AttributeBatchWrite>> SaveAsync(Guid assetId, AttributeBatch req, CancellationToken ct = default) =>
        [.. (await batch.SaveAsync(assetId, req, ct)).Select(w => new AttributeBatchWrite(w.Code, w.OldValue, w.NewValue, w.EffectiveFrom, w.EditKind))];
}
