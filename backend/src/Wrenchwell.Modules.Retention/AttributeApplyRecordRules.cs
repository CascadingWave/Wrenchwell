using System.Text.Json.Nodes;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Assets.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Retention;

/// <summary>
/// Run 14 R1 (REF-06, F1357; spec R1 3.5): a pack record whose layout carries an <c>applies_attributes</c> block writes the asset attribute
/// batch it states, from its date, in the record's own unit of work (the retrofit record: from and to refrigerant, GWP, category). Generic: the
/// asset field, the date field, the edit kind and reason fields, the field-to-attribute map and the extra verb are layout data. The batch goes
/// through the one attribute batch path (person-only, class verbs, the back-dated change refused pointing to a correction, all or none): a
/// refused batch rolls the record back with it. Audited records.packrecord.attributes_applied.
/// </summary>
public sealed class AttributeApplyRecordRules(PackRecordAccess access, IAttributeBatchPort batch, IAuditWriter audit) : IPackRecordTypeRules
{
    public const string AppliedEvent = "records.packrecord.attributes_applied";

    public async Task PrepareAsync(PackRecordRuleContext context, Dictionary<string, string?> fields, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(fields);
        if (context.Existing is not null || Block(context.Type, 1) is not { } block) return;
        if (!access.IsPerson) throw new CodedException(403, RegulatedActorGuard.Code, RegulatedActorGuard.Message);
        if ((string?)block["verb"] is { } verb && verb.IndexOf('.', StringComparison.Ordinal) is > 0 and var dot
            && !await access.HasInAreaAsync(verb[..dot], verb[(dot + 1)..], context.SiteId, ct))
            throw new ForbiddenException($"You need {verb} at this site for this record.");
        var kind = (string?)block["edit_kind_field"] is { } kf ? fields.GetValueOrDefault(kf) ?? AttributeEditKinds.Changed : AttributeEditKinds.Changed;
        if (!AttributeEditKinds.All.Contains(kind)) throw new ValidationException((string?)block["edit_kind_field"] ?? "edit_kind", "Choose changed or correction.");
        if (kind == AttributeEditKinds.Correction && (string?)block["reason_field"] is { } rf && (fields.GetValueOrDefault(rf)?.Trim() ?? string.Empty).Length is < 10 or > 500)
            throw new ValidationException(rf, "A correction needs a reason of 10 to 500 characters.");
    }

    public async Task CreatedAsync(PackRecord row, RecordType type, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (Block(type, row.LayoutVersion) is not { } block) return;
        var fields = PackRecordFields.Read(row.Fields);
        var assetField = (string?)block["asset_field"] ?? "appliance";
        if (!Guid.TryParse(fields.GetValueOrDefault(assetField), out var assetId)) throw new ValidationException(assetField, "Choose the asset.");
        var dateField = (string?)block["date_field"];
        DateOnly? from = dateField is not null && DateOnly.TryParse(fields.GetValueOrDefault(dateField), System.Globalization.CultureInfo.InvariantCulture, out var d) ? d : null;
        var kind = (string?)block["edit_kind_field"] is { } kf ? fields.GetValueOrDefault(kf) ?? AttributeEditKinds.Changed : AttributeEditKinds.Changed;
        var reason = (string?)block["reason_field"] is { } rf ? fields.GetValueOrDefault(rf) : null;
        var items = new List<AssetAttributeInput>();
        foreach (var (field, attr) in (block["map"] as JsonObject ?? []).Select(p => (p.Key, (string?)p.Value)))
            if (attr is not null && !string.IsNullOrWhiteSpace(fields.GetValueOrDefault(field))) items.Add(new AssetAttributeInput(attr, fields[field]!.Trim()));
        if (items.Count == 0) return;
        var writes = await batch.SaveAsync(assetId, new AttributeBatch(from, kind, reason, items), ct);
        if (writes.Count == 0)
            throw new CodedException(409, AttributeCodes.EffectiveDateTaken, "These values are already in force from this date; the record was recorded already.");
        await audit.WriteAsync(new AuditEntry(AppliedEvent, "pack_record", row.Id, null,
            new { record_type = type.Code, asset_id = assetId, effective_from = from, edit_kind = kind, writes = writes.Select(w => new { w.Code, old = w.OldValue, @new = w.NewValue }).ToList() },
            reason, SiteId: row.SiteId), ct);
    }

    private static JsonObject? Block(RecordType type, int? layoutVersion) =>
        layoutVersion is { } v && PackRecordFields.Layout(type, v) is { } l && l["applies_attributes"] is JsonObject b ? b : null;
}
