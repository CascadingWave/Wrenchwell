using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Config.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.Packs.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// Run 12 R4 (S19, F552; spec 2): the checklist_templates handler. Items {code, name, kind checklist|inspection, inspection_tier?,
/// asset_class, auto_attach?, starter, starter_label, citation, steps[{label, step_type check, required, skippable, on_fail}]} are content data
/// of the pack version; the organization's templates are written at switch-on (<see cref="PackChecklistTemplateProvisioner"/>).
/// </summary>
public sealed class ChecklistTemplatesPackHandler : IPackContentHandler
{
    private static readonly string[] Tiers = ["initial", "frequent", "periodic"];
    private const int HandlerOrder = 96;
    private const int CodeMin = 3;
    private const int CodeMax = 120;
    private const int NameMin = 3;
    private const int NameMax = 200;
    private const int LabelMax = 200;
    private const int ChoicesMax = 20; // Run 15 R5 (spec Pack D R5 3.3)
    private const int ChoiceMax = 100; // the choice value bound of the template service (ChoiceValueMax)

    public string Key => "checklist_templates";

    public int Order => HandlerOrder;

    public IEnumerable<PackProblem> Validate(string fileName, string path, JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Array)
        {
            yield return new PackProblem(fileName, path, "must be a list of checklist templates");
            yield break;
        }

        var i = 0;
        foreach (var item in value.EnumerateArray())
        {
            var at = $"{path}[{i++}]";
            if (Str(item, "code") is not { Length: >= CodeMin and <= CodeMax }) yield return new PackProblem(fileName, at + ".code", "is required");
            if (Str(item, "name") is not { Length: >= NameMin and <= NameMax }) yield return new PackProblem(fileName, at + ".name", $"is required ({NameMin} to {NameMax} characters)");
            if (Str(item, "kind") is not (ChecklistKinds.Checklist or ChecklistKinds.Inspection)) yield return new PackProblem(fileName, at + ".kind", "must be checklist or inspection");
            if (Str(item, "inspection_tier") is { } tier && !Tiers.Contains(tier)) yield return new PackProblem(fileName, at + ".inspection_tier", "must be initial, frequent or periodic");
            // Run 13 R1 (FL14, FLT-10 AC2): a template marked empty_allowed ships with no steps (the licensee loads its own components)
            if (item.ValueKind == JsonValueKind.Object && item.TryGetProperty("empty_allowed", out var ea) && ea.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                yield return new PackProblem(fileName, at + ".empty_allowed", "is true or false");
            var emptyAllowed = EmptyAllowed(item);
            if (!item.TryGetProperty("steps", out var steps) || steps.ValueKind != JsonValueKind.Array || steps.GetArrayLength() == 0)
            {
                if (emptyAllowed && (!item.TryGetProperty("steps", out var none) || none.ValueKind == JsonValueKind.Array)) continue;
                yield return new PackProblem(fileName, at + ".steps", $"template {Str(item, "code") ?? at} must list at least one step");
                continue;
            }

            var k = 0;
            var stepCodes = new HashSet<string>(StringComparer.Ordinal);
            foreach (var s in steps.EnumerateArray())
            {
                var sp = $"{at}.steps[{k++}]";
                if (Str(s, "label") is not { Length: >= 1 and <= LabelMax }) yield return new PackProblem(fileName, sp + ".label", "is required");
                // Run 12 R6 cluster H (M128, F888): the stable step code, optional, 1 to 120 characters and unique within the template
                if (s.ValueKind == JsonValueKind.Object && s.TryGetProperty("code", out _))
                {
                    if (Str(s, "code") is not { Length: >= 1 and <= CodeMax } stepCode) yield return new PackProblem(fileName, sp + ".code", $"must be 1 to {CodeMax} characters");
                    else if (!stepCodes.Add(stepCode)) yield return new PackProblem(fileName, sp + ".code", "is used by another step of this template");
                }
                if (Str(s, "on_fail") is { } onFail && !ChecklistOnFail.All.Contains(onFail)) yield return new PackProblem(fileName, sp + ".on_fail", "is not a step on-fail action");
                // Run 13b R3 (HR20, HCF-43-AC2): the reading keys are for a number step only; a pack ships no unit (units, ranges and limits are the licensee's own)
                var isNumber = (Str(s, "step_type") ?? ChecklistStepTypes.Check) == ChecklistStepTypes.Number;
                foreach (var key in new[] { "limit_key", "on_out_of_range", "note_required_on_range", "unit_code" })
                    if (s.ValueKind == JsonValueKind.Object && s.TryGetProperty(key, out _) && !isNumber) yield return new PackProblem(fileName, sp + "." + key, $"{key} is for a number step only");
                if (s.ValueKind == JsonValueKind.Object && s.TryGetProperty("unit_code", out _))
                    yield return new PackProblem(fileName, sp + ".unit_code", "unit_code is not a shipped unit: a pack names no unit (the licensee chooses it)");
                if (Str(s, "on_out_of_range") is { } onRange && !R6Values.RangeActions.Contains(onRange))
                    yield return new PackProblem(fileName, sp + ".on_out_of_range", "on_out_of_range must be one of: " + string.Join(", ", R6Values.RangeActions));
                if (Str(s, "limit_key") is { } lk && !System.Text.RegularExpressions.Regex.IsMatch(lk, "^[a-z][a-z0-9_]{0,79}$"))
                    yield return new PackProblem(fileName, sp + ".limit_key", "limit_key must be lower-case letters, digits and underscores");
                if (s.ValueKind == JsonValueKind.Object && s.TryGetProperty("note_required_on_range", out var nr) && nr.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                    yield return new PackProblem(fileName, sp + ".note_required_on_range", "note_required_on_range must be true or false");
                // Run 15 R5 (spec Pack D R5 3.3): a pick_list step ships its choices (1 to 20 texts of 1 to 100 characters: the choice value and label);
                // a signature step names its meaning (a signature meaning value); the signature stays the person's act
                var type = Str(s, "step_type") ?? ChecklistStepTypes.Check;
                if (s.ValueKind == JsonValueKind.Object && s.TryGetProperty("choices", out var choices))
                {
                    if (type != ChecklistStepTypes.PickList) yield return new PackProblem(fileName, sp + ".choices", "choices are for a pick_list step only");
                    // Run 15 R6 (FDA-18, spec Pack D R6 3.1): an EMPTY list is allowed (the customer lists its own choices, e.g. the sanitation agent)
                    else if (choices.ValueKind != JsonValueKind.Array || choices.GetArrayLength() > ChoicesMax
                             || choices.EnumerateArray().Any(c => c.ValueKind != JsonValueKind.String || c.GetString()!.Trim().Length is < 1 or > ChoiceMax))
                        yield return new PackProblem(fileName, sp + ".choices", $"must list 0 to {ChoicesMax} choices of 1 to {ChoiceMax} characters");
                }
                else if (type == ChecklistStepTypes.PickList) yield return new PackProblem(fileName, sp + ".choices", "a pick_list step lists its choices");
                if (Str(s, "meaning") is { } meaning && (type != ChecklistStepTypes.Signature || meaning.Trim().Length is < 1 or > LabelMax))
                    yield return new PackProblem(fileName, sp + ".meaning", "meaning is the label of a signature step's meaning (a signature step only)");
                if (s.ValueKind == JsonValueKind.Object && s.TryGetProperty("skippable", out var sk) && sk.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                    yield return new PackProblem(fileName, sp + ".skippable", "skippable must be true or false");
            }
        }
    }

    public Task ApplyAsync(PackApplyContext context, JsonElement value, CancellationToken ct) => Task.CompletedTask;

    internal static bool EmptyAllowed(JsonElement e) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty("empty_allowed", out var v) && v.ValueKind == JsonValueKind.True;

    internal static string? Str(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}

/// <summary>
/// Run 12 R4 (S19; spec 2): at switch-on each checklist template of the pack's latest content becomes one published organization template
/// (found by name, else created through the template service: version 1 with the steps, published; its inspection tier; attached to the
/// organization class of its asset_class, automatically when auto_attach). The starter label is the description (F552). Idempotent by the
/// pack item code the template carries (M127), else by name; a template of that name with no published version (half created) is completed.
/// </summary>
public sealed class PackChecklistTemplateProvisioner(AppDbContext db, IServiceProvider services) : IPackSwitchObserver
{
    /// <summary>
    /// Run 15 R5 (FDA-03, PD25, D3; spec Pack D R5 3.4): an adopted newer content version adds the templates it has, as a switch-on does
    /// (additions only: a template found by its item code or name is kept as it is, never overwritten, so a licensee's own edits stay).
    /// </summary>
    public Task OnContentAdoptedAsync(Guid packId, string packCode, Guid? siteId, Guid fromVersionId, Guid toVersionId, DateTimeOffset at, CancellationToken ct = default) =>
        OnSwitchedOnAsync(packId, packCode, siteId, at, ct);

    public async Task OnSwitchedOnAsync(Guid packId, string packCode, Guid? siteId, DateTimeOffset at, CancellationToken ct = default)
    {
        var content = await PackContentPins.SwitchedOn(db, packId, siteId) // Run 12 Gate 4 (CSE-17): the version pinned at the switch-on
            .Select(v => v.Content).FirstOrDefaultAsync(ct);
        if (content is null || JsonNode.Parse(content) is not JsonObject manifest || manifest["checklist_templates"] is not JsonArray items) return;
        var classes = manifest["asset_classes"] as JsonArray ?? [];
        // resolved here, not in the constructor: the template service depends (through the pack switches) on the switch service that holds the observers
        var templates = (ChecklistTemplateService)services.GetService(typeof(ChecklistTemplateService))!;
        foreach (var item in items.OfType<JsonObject>())
        {
            var name = ((string?)item["name"])?.Trim();
            if (string.IsNullOrEmpty(name)) continue;
            var code = (string?)item["code"];
            var normalized = name.ToLowerInvariant();
            // review fix cluster E (fixitems_r4 4, M127): the template carrying the item's code is the pack template whatever its name now is;
            // else the template of that name (idempotent by name). A published one is kept as it is; one with no published version (a crash
            // between create and publish) is completed in place below.
            var existing = (code is null ? null : await db.Set<ChecklistTemplate>().AsNoTracking().Where(t => t.PackItemCode == code)
                               .Select(t => new { t.Id, t.CurrentVersionId, t.PackItemCode }).FirstOrDefaultAsync(ct))
                           ?? await db.Set<ChecklistTemplate>().AsNoTracking().Where(t => t.Name.Trim().ToLower() == normalized)
                               .Select(t => new { t.Id, t.CurrentVersionId, t.PackItemCode }).FirstOrDefaultAsync(ct);
            if (existing?.CurrentVersionId is not null) continue;
            // Run 12 R6 cluster H (F884): an unpublished template of that name is completed only when it is provably the provisioner's own (it
            // carries this item's pack item code, or its newest draft carries the provisioner's change note); a licensee draft is left
            // untouched - no save, no publish, no stamping
            if (existing is not null && !await OwnUnfinishedAsync(existing.Id, existing.PackItemCode, code, packCode, ct)) continue;
            var attachments = new List<AttachmentInput>();
            var classCode = (string?)item["asset_class"];
            var classId = await PackClassIdAsync(classes, classCode, ct);
            if (classId is { } cid) attachments.Add(new AttachmentInput("asset_class", cid, (bool?)item["auto_attach"] == true));
            // Run 15 R5 (FDA-09, spec Pack D R5 3.3): attach_flags: an auto-attach pack_flag rule per flag of this pack (the order creation attaches the
            // template to an order on an asset carrying a live flag, while the pack is on at the site)
            foreach (var flagCode in (item["attach_flags"] as JsonArray ?? []).Select(f => (string?)f).OfType<string>())
            {
                var flagId = await db.Set<PackFlagDefinition>().AsNoTracking().Where(f => f.Code == flagCode && f.PackId == packId).Select(f => (Guid?)f.Id).FirstOrDefaultAsync(ct);
                if (flagId is { } fid) attachments.Add(new AttachmentInput(ChecklistTargetKinds.PackFlag, fid, true));
            }
            Guid templateId;
            if (existing is null)
            {
                var starter = (bool?)item["starter"] == true ? (string?)item["starter_label"] : null;
                templateId = (await templates.CreateAsync(new CreateChecklistTemplate(Ids.New(), name, (string?)item["kind"] ?? ChecklistKinds.Checklist, starter, false, false, attachments), ct)).Id;
                // Run 12 R6 cluster H (F886): the marker at CREATE, so a crash between this create and the first save still leaves a template the
                // next switch-on recognizes as its own
                if (code is not null || (bool?)item["empty_allowed"] == true)
                {
                    var created = await db.Set<ChecklistTemplate>().SingleAsync(x => x.Id == templateId, ct);
                    created.PackItemCode = code;
                    created.EmptyAllowed = (bool?)item["empty_allowed"] == true; // Run 13 R1 (FL14): published with no steps
                    await db.SaveChangesAsync(ct);
                }
            }
            else
            {
                templateId = existing.Id;
                if (attachments.Count > 0 && !await db.Set<ChecklistTemplateAttachment>().AnyAsync(a => a.TemplateId == templateId && a.Active, ct))
                {
                    var rv = await db.Set<ChecklistTemplate>().AsNoTracking().Where(t => t.Id == templateId).Select(t => t.RowVersion).SingleAsync(ct);
                    await templates.UpdateAsync(templateId, new EditChecklistTemplate(null, null, null, null, attachments, rv), ct);
                }
            }

            // the draft to fill: version 1 of a new template, the newest draft of a half-created one (none: left for a person to finish)
            var version = await db.Set<ChecklistTemplateVersion>().AsNoTracking().Where(v => v.TemplateId == templateId && v.State == ChecklistValues.Draft)
                .OrderByDescending(v => v.VersionNo).Select(v => new { v.Id, v.RowVersion }).FirstOrDefaultAsync(ct);
            if (version is null) continue;
            var seq = 0;
            var steps = (item["steps"] as JsonArray ?? []).OfType<JsonObject>().Select(s => new StepDefinitionInput(
                Id: null, Sequence: ++seq, StepType: (string?)s["step_type"] ?? ChecklistStepTypes.Check, Label: (string?)s["label"], HelpText: null,
                Required: (bool?)s["required"] ?? true, BeforeStart: false, BlockMode: null, RepeatPerAsset: false, UnitValueId: null, MinValue: null, MaxValue: null,
                MeterId: null, MaxLength: null, MinCount: null, AllowBeforeAfter: null, Meaning: (string?)s["meaning"], SignerRoleId: null, Choices: ChoicesOf(s),
                OnFail: (string?)s["on_fail"] ?? ChecklistOnFail.None, NotifyRoleIds: null, NotifyUserIds: null, FollowUpTypeId: null, OfferOutOfService: null,
                // Run 13b R3 (HR20, HCF-43-AC2): the reading keys a number step ships (no unit, min or max ships)
                LimitKey: (string?)s["limit_key"], OnOutOfRange: (string?)s["on_out_of_range"], NoteRequiredOnRange: (bool?)s["note_required_on_range"])).ToList();
            // F887: the full pack step list is the version (the save replaces every step of the draft; only the provisioner's content can be there)
            var saved = await templates.SaveVersionAsync(templateId, version.Id, new SaveChecklistVersion(StarterNote(packCode), steps, null, version.RowVersion), ct);
            await StampStepCodesAsync(version.Id, item, ct);
            await StampNotifyOnSkipAsync(version.Id, item, ct);
            await templates.PublishAsync(templateId, version.Id, new ChecklistVersionAction(StarterNote(packCode), null, saved.RowVersion), ct);
            var t = await db.Set<ChecklistTemplate>().SingleAsync(x => x.Id == templateId, ct);
            if ((string?)item["inspection_tier"] is { } tier) t.InspectionTier = tier;
            t.PackItemCode = code; // M127: the stable link to the item (the step recorder reads the pack step flags through it)
            await db.SaveChangesAsync(ct);
        }
    }

    /// <summary>The change note of the provisioner's save and publish (also its marker on a draft, F884).</summary>
    internal static string StarterNote(string packCode) => $"Pack {packCode} starter";

    /// <summary>
    /// Run 12 R6 cluster H (F884): the unpublished template is the provisioner's own: it carries this item's pack item code (stamped at create,
    /// F886), or its newest draft carries the provisioner's change note.
    /// </summary>
    private async Task<bool> OwnUnfinishedAsync(Guid templateId, string? templateCode, string? itemCode, string packCode, CancellationToken ct)
    {
        if (itemCode is not null && string.Equals(templateCode, itemCode, StringComparison.Ordinal)) return true;
        var note = await db.Set<ChecklistTemplateVersion>().AsNoTracking().Where(v => v.TemplateId == templateId && v.State == ChecklistValues.Draft)
            .OrderByDescending(v => v.VersionNo).Select(v => v.ChangeNote).FirstOrDefaultAsync(ct);
        return string.Equals(note?.Trim(), StarterNote(packCode), StringComparison.Ordinal);
    }

    /// <summary>
    /// Run 12 R6 cluster H (M128, F888): the stable code of each pack step (steps[].code, shipped content) stamped on the saved draft step of the
    /// same sequence (the provisioner saved the steps in the item's order, from 1), before the version is published.
    /// </summary>
    private async Task StampStepCodesAsync(Guid versionId, JsonObject item, CancellationToken ct)
    {
        var codes = (item["steps"] as JsonArray ?? []).OfType<JsonObject>().Select(s => (string?)s["code"]).ToList();
        if (codes.All(c => c is null)) return;
        var rows = await db.Set<ChecklistTemplateStep>().Where(s => s.VersionId == versionId && s.RemovedAt == null).OrderBy(s => s.Sequence).ToListAsync(ct);
        foreach (var row in rows)
        {
            if (row.Sequence >= 1 && row.Sequence <= codes.Count) row.PackStepCode = codes[row.Sequence - 1];
        }

        await db.SaveChangesAsync(ct);
    }

    /// <summary>Run 15 R5 (spec Pack D R5 3.3): the shipped choice texts of a pick_list step (each text is the choice value and its label).</summary>
    private static List<ChoiceInput>? ChoicesOf(JsonObject step) =>
        step["choices"] is JsonArray a ? [.. a.Select(c => ((string?)c)?.Trim()).OfType<string>().Select(c => new ChoiceInput(c, c, false))] : null;

    /// <summary>
    /// Run 15 R5 (M272; FDA-07, FDA-11; F1625): the step content key notify_on_skip (true, or the notification type of the skip notice) stamped on
    /// the saved draft step of the same sequence before the version is published (the notice type itself stays pack data, read at the skip).
    /// </summary>
    private async Task StampNotifyOnSkipAsync(Guid versionId, JsonObject item, CancellationToken ct)
    {
        var flags = (item["steps"] as JsonArray ?? []).OfType<JsonObject>().Select(s => SkipNoticeOn(s["notify_on_skip"])).ToList();
        if (!flags.Any(f => f)) return;
        var rows = await db.Set<ChecklistTemplateStep>().Where(s => s.VersionId == versionId && s.RemovedAt == null).OrderBy(s => s.Sequence).ToListAsync(ct);
        foreach (var row in rows)
        {
            if (row.Sequence >= 1 && row.Sequence <= flags.Count) row.NotifyOnSkip = flags[row.Sequence - 1];
        }

        await db.SaveChangesAsync(ct);
    }

    /// <summary>notify_on_skip is on when it is true or names a notice type.</summary>
    internal static bool SkipNoticeOn(JsonNode? value) =>
        value is JsonValue v && ((v.TryGetValue<bool>(out var b) && b) || (v.TryGetValue<string>(out var s) && !string.IsNullOrWhiteSpace(s)));

    /// <summary>The organization class of a pack asset class item: the class carrying its code (M127), else a class of its name without a code.</summary>
    private async Task<Guid?> PackClassIdAsync(JsonArray classes, string? classCode, CancellationToken ct)
    {
        if (classCode is null) return null;
        if (await db.Set<AssetClass>().AsNoTracking().Where(c => c.PackItemCode == classCode).Select(c => (Guid?)c.Id).FirstOrDefaultAsync(ct) is { } coded) return coded;
        var className = classes.OfType<JsonObject>().FirstOrDefault(c => (string?)c["code"] == classCode)?["name"]?.GetValue<string>()?.Trim().ToLowerInvariant();
        return className is null ? null
            : await db.Set<AssetClass>().AsNoTracking().Where(c => c.NameNormalized == className && c.PackItemCode == null).Select(c => (Guid?)c.Id).FirstOrDefaultAsync(ct);
    }
}
