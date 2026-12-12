using Wrenchwell.Data;
using Wrenchwell.Modules.Assets.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Assets;

/// <summary>Run 12 R4 (SAF-59-AC3; spec 5): a person records that the asset was altered (the asset_altered event code; an initial inspection follows by data).</summary>
public sealed partial class AssetService
{
    private const int AlteredNoteMax = 1000;

    public async Task<AssetDetail> RecordAlteredAsync(Guid id, RecordAssetAltered req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        var (asset, loc) = await LoadAsync(id, ct);
        if (!RegulatedActorGuard.IsAllowed(actor.ActorKind, actor.Source))
        {
            await refusals.WriteAsync(new AuditEntry(RegulatedActorGuard.RefusedEvent, RecordType, asset.Id, null,
                new
                {
                    actor_kind = ActorKinds.ToDb(actor.ActorKind), source = actor.Source, action = "asset_altered", subject_kind = RecordType, reason = "human_only",
                    code = RegulatedActorGuard.Code,
                }), ct);
            RegulatedActorGuard.Ensure(actor.ActorKind, actor.Source);
        }

        await EnsureEditableAsync(asset, loc, ct);
        var today = await R5Reads.LocalDateAsync(db, loc.SiteId, clock.UtcNow, ct);
        var on = req.AlteredOn ?? today;
        var note = Clean(req.Note);
        var errors = new Dictionary<string, string[]>();
        if (on > today) errors["alteredOn"] = ["The alteration date cannot be after today at the asset's site."];
        if (note is null) errors["note"] = ["Describe the alteration."];
        else if (note.Length > AlteredNoteMax) errors["note"] = [$"Keep the note to {AlteredNoteMax} characters."];
        if (errors.Count > 0) throw new ValidationException(errors);
        await audit.WriteAsync(new AuditEntry(AssetR12Events.AlteredRecorded, RecordType, asset.Id, null,
            new { asset_id = asset.Id, altered_on = on, note, class_id = asset.AssetClassId }, note, SiteId: loc.SiteId), ct);
        return await DetailAsync(id, ct);
    }
}
