using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Retention;

/// <summary>
/// Run 12 R1c (S5a to S5f, S22, S42; spec R1 section 2.2): the parts of a record's own layout the services read (rules.record_type.layouts, the
/// version stamped on the record). A record made before layouts (Run 9 types) has none, and none of the R1c behaviour applies to it.
/// </summary>
internal sealed class PackLayout(JsonObject json)
{
    public const string CertifyStage = PackCertifyRules.RequiredAtCertify;

    public static PackLayout? Of(RecordType type, int? layoutVersion) =>
        layoutVersion is { } v && PackRecordFields.Layout(type, v) is { } l ? new PackLayout(l) : null;

    public bool LockOnSigning => json["lock_on_signing"] is JsonValue v && v.TryGetValue<bool>(out var b) && b;

    /// <summary>Run 13 R2 (FLT-23): the closing status the final signature locks the record in (locked_status, layout data); null keeps "locked".</summary>
    public string? LockedStatus => json["locked_status"] is JsonValue v && v.TryGetValue<string>(out var s) && !string.IsNullOrWhiteSpace(s) ? s : null;

    /// <summary>Run 13 R2 (FL12, FLT-30): the layout refuses a report without defects on an asset with an open hold (refuse_when_hold).</summary>
    public bool RefuseWhenHold => json["refuse_when_hold"] is JsonValue v && v.TryGetValue<bool>(out var b) && b;

    /// <summary>Run 13 R2 (FL9, F1215, FLT-26): the layout's occurrence block, or null.</summary>
    public PackOccurrence? Occurrence =>
        json["occurrence"] is JsonObject o && (string?)o["field"] is { Length: > 0 } occurrenceField
            ? new PackOccurrence(occurrenceField, (int?)o["late_margin_minutes"], (int?)o["future_tolerance_minutes"] ?? 0, (string?)o["reason_field"], (string?)o["margin_setting"],
                (string?)o["late_reason_code"] ?? PackOccurrence.LateReasonRequiredCode, (string?)o["future_code"] ?? PackOccurrence.FutureTimeCode)
            : null;

    /// <summary>Run 12 Gate 4 (F1056): the link kinds still added and ended on a locked or closed record (post_lock_link_kinds); empty = none.</summary>
    public IReadOnlyList<string> PostLockLinkKinds =>
        json["post_lock_link_kinds"] is JsonArray a ? [.. a.OfType<JsonValue>().Select(v => v.TryGetValue<string>(out var s) ? s : null).OfType<string>()] : [];

    /// <summary>
    /// Run 12 Gate 4 (CSE-7, F1067): the fields still edited once a slot is signed (a field marked allow_after_lock: the post-sign fields);
    /// every other field is frozen at the first signature.
    /// </summary>
    public IReadOnlySet<string> AfterSignFields =>
        json["fields"] is JsonArray fa
            ? fa.OfType<JsonObject>().Where(f => f["code"] is JsonValue && f["allow_after_lock"] is JsonValue v && v.TryGetValue<bool>(out var b) && b)
                .Select(f => (string)f["code"]!).ToHashSet(StringComparer.Ordinal)
            : new HashSet<string>(StringComparer.Ordinal);

    /// <summary>Run 12 R1d: the layout as loaded (the procedure approval reads min_count_at_certify and not_required_when from it).</summary>
    public JsonObject Json => json;

    /// <summary>
    /// Run 12 R3 (S5e, B-11): the fields as the conditional certify rule reads them: required_at, label and required_when {field_key, in[] or
    /// equals} (a bool compared as "true"/"false"), in layout order.
    /// </summary>
    public IReadOnlyList<PackCertifyField> CertifyFields =>
        json["fields"] is JsonArray fa
            ? [.. fa.OfType<JsonObject>().Select(f => new PackCertifyField((string)f["code"]!, (string?)f["label"] ?? (string)f["code"]!, (string?)f["required_at"], When(f["required_when"])))]
            : [];

    /// <summary>Run 12 R3 (SAF-31): the entry kinds needed (at least one entry) when their required_when holds.</summary>
    public IEnumerable<(string Kind, PackRequiredWhen When)> EntryRequirements =>
        json["entry_kinds"] is JsonArray a
            ? a.OfType<JsonObject>().Where(k => k["code"] is JsonValue && When(k["required_when"]) is not null).Select(k => ((string)k["code"]!, When(k["required_when"])!))
            : [];

    /// <summary>Run 12 R6 (SAF-62 AC2): the fields that must be answered "true" at the final signature (must_be_true), in layout order.</summary>
    public IReadOnlyList<string> MustBeTrueFields =>
        json["fields"] is JsonArray fa
            ? [.. fa.OfType<JsonObject>().Where(f => f["code"] is JsonValue && f[PackR6Values.MustBeTrue] is JsonValue m && m.TryGetValue<bool>(out var b) && b).Select(f => (string)f["code"]!)]
            : [];

    /// <summary>Run 12 R4 (SAF-59-AC1): the fields prefilled at create from the record's asset when no value is sent (prefill_from, e.g. asset.serial_number).</summary>
    public IReadOnlyList<(string Code, string Source)> PrefillFields =>
        json["fields"] is JsonArray fa
            ? [.. fa.OfType<JsonObject>().Where(f => f["prefill_from"] is JsonValue).Select(f => ((string)f["code"]!, (string)f["prefill_from"]!))]
            : [];

    /// <summary>Run 12 R3 (SAF-28, SAF-30): the fields the service derives (derived true); a value sent for them is replaced.</summary>
    public IReadOnlyList<string> DerivedFields =>
        json["fields"] is JsonArray fa
            ? [.. fa.OfType<JsonObject>().Where(f => f["derived"] is JsonValue d && d.TryGetValue<bool>(out var b) && b).Select(f => (string)f["code"]!)]
            : [];

    /// <summary>Run 12 R3 (SAF-26-AC3): the layout's wording of a separation refusal for a set or reason set (separation_messages), or null.</summary>
    public string? SeparationMessage(string key) =>
        json["separation_messages"] is JsonObject m && m[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    private static PackRequiredWhen? When(JsonNode? node)
    {
        if (node is not JsonObject o || (string?)o["field_key"] is not { } key) return null;
        if (o["in"] is JsonArray values) return new PackRequiredWhen(key, [.. values.OfType<JsonValue>().Select(Text).OfType<string>()]);
        return o["equals"] is JsonValue eq && Text(eq) is { } one ? new PackRequiredWhen(key, [one]) : null;
    }

    private static string? Text(JsonValue v) =>
        v.TryGetValue<string>(out var s) ? s : v.TryGetValue<bool>(out var b) ? (b ? "true" : "false") : v.ToJsonString();

    /// <summary>The fields as the certify rule reads them (code, kind, required_at), in layout order.</summary>
    public IReadOnlyList<PackLayoutFieldRule> FieldRules =>
        json["fields"] is JsonArray fa
            ? [.. fa.OfType<JsonObject>().Select(f => new PackLayoutFieldRule((string)f["code"]!, (string?)f["kind"] ?? "text", (string?)f["required_at"]))]
            : [];

    /// <summary>The user_ref field naming the one signer of <paramref name="slotNo"/> (slot_signers), or null.</summary>
    public string? SlotSigner(int slotNo) =>
        json["slot_signers"] is JsonObject s && s[slotNo.ToString(CultureInfo.InvariantCulture)] is JsonValue f && f.TryGetValue<string>(out var code) ? code : null;

    /// <summary>The role templates a person must hold at the record's site (restrict_to_templates); empty when unrestricted.</summary>
    public IReadOnlyList<string> RestrictToTemplates =>
        json["restrict_to_templates"] is JsonArray a ? [.. a.OfType<JsonValue>().Select(v => v.TryGetValue<string>(out var s) ? s : null).OfType<string>()] : [];

    /// <summary>The verb a status of the layout requires (requires_verb), or null.</summary>
    public string? RequiresVerb(string status) =>
        json["statuses"] is JsonArray a
            ? a.OfType<JsonObject>().FirstOrDefault(s => (string?)s["code"] == status)?["requires_verb"] is JsonValue v && v.TryGetValue<string>(out var verb) ? verb : null
            : null;

    /// <summary>Run 12 R5 (S16): the fields only a holder of a pack_records verb changes (requires_verb on the field), in layout order.</summary>
    public IReadOnlyList<(string Code, string Verb)> FieldVerbs =>
        json["fields"] is JsonArray fa
            ? [.. fa.OfType<JsonObject>().Where(f => f["code"] is JsonValue && f["requires_verb"] is JsonValue v && v.TryGetValue<string>(out _))
                .Select(f => ((string)f["code"]!, (string)f["requires_verb"]!))]
            : [];

    /// <summary>Pairs of fields that must not hold the same value (distinct_fields: fields, code, message).</summary>
    public IEnumerable<(IReadOnlyList<string> Fields, string Code, string Message)> DistinctFields =>
        json["distinct_fields"] is JsonArray a
            ? a.OfType<JsonObject>().Select(d => ((IReadOnlyList<string>)[.. (d["fields"] as JsonArray ?? []).OfType<JsonValue>().Select(v => v.GetValue<string>())],
                (string?)d["code"] ?? PackRecordCodes.FieldsInvalid, (string?)d["message"] ?? "These fields must name different people."))
            : [];

    /// <summary>
    /// Run 12 R3b (SAF-26, spec R3 3.3, S22): the user_ref fields whose named person must hold a pack_records verb at the record's site
    /// (user_ref_requires_verb: field, verb, code, message): a value naming a person without it is refused 422 with the layout's code and
    /// message (procedure_inspection_marker: approver needs approve, marker_approver_not_permitted). Data, never a pack-specific branch.
    /// </summary>
    public IEnumerable<(string Field, string Verb, string Code, string Message)> UserRefRequiresVerb =>
        json["user_ref_requires_verb"] is JsonArray a
            ? a.OfType<JsonObject>().Where(r => r["field"] is JsonValue && r["verb"] is JsonValue).Select(r => ((string)r["field"]!, (string)r["verb"]!,
                (string?)r["code"] ?? PackRecordCodes.FieldsInvalid, (string?)r["message"] ?? "The person named here does not hold the permission this role needs at the site."))
            : [];

    /// <summary>
    /// Run 12 R2c (SAF-49 AC3, S18): the link kinds a record needs open before its final signature (signing_requires_links: link_kind, code,
    /// message): a signature without an open link of the kind is refused 422 with the layout's code and message (permit_program_review:
    /// review_needs_permits). Data, never a pack-specific branch.
    /// </summary>
    public IEnumerable<(string LinkKind, string Code, string Message)> SigningRequiresLinks =>
        json["signing_requires_links"] is JsonArray a
            ? a.OfType<JsonObject>().Where(r => r["link_kind"] is JsonValue).Select(r => ((string)r["link_kind"]!, (string?)r["code"] ?? PackRecordCodes.FieldsInvalid,
                (string?)r["message"] ?? "Link the records this signature covers first."))
            : [];

    /// <summary>Run 12 R2c (SAF-49 AC2): the meanings a record-level signature of this layout may carry (signature_meanings); empty = any.</summary>
    public IReadOnlyList<string> SignatureMeanings =>
        json["signature_meanings"] is JsonArray a ? [.. a.OfType<JsonValue>().Select(v => v.TryGetValue<string>(out var s) ? s : null).OfType<string>()] : [];

    /// <summary>
    /// Run 14 R4 (REF-42-AC6, REF-43-AC7; spec 5): the layout's access block {view_verb, entry_verb} (area.verb): a record of the layout is
    /// readable with pack_records.view OR view_verb at its site, and an entry needs entry_verb (or the kind's requires_verb) at its site instead
    /// of pack_records.edit. Data, never a pack-specific branch; null for every layout without the block.
    /// </summary>
    public string? AccessViewVerb => json["access"] is JsonObject a && a["view_verb"] is JsonValue v && v.TryGetValue<string>(out var s) && s.Contains('.', StringComparison.Ordinal) ? s : null;

    public string? AccessEntryVerb => json["access"] is JsonObject a && a["entry_verb"] is JsonValue v && v.TryGetValue<string>(out var s) && s.Contains('.', StringComparison.Ordinal) ? s : null;

    /// <summary>The warning rules of the layout (S42): code, record_type, match {field: value}, scope.</summary>
    public IEnumerable<JsonObject> WarningRules => json["warning_rules"] is JsonArray a ? a.OfType<JsonObject>() : [];

    public PackEntryKind? Entry(string code) =>
        json["entry_kinds"] is JsonArray a && a.OfType<JsonObject>().FirstOrDefault(k => (string?)k["code"] == code) is { } k ? PackEntryKind.Of(k) : null;

    /// <summary>
    /// Run 12 R5 (S39): the layout's close requirements (close_requires: kind, entry_kind, statuses, codes, slots, message, or), checked by
    /// PackRecordService.ChangeStatusAsync before a closing status. Data, never a pack-specific branch; empty for every other layout.
    /// </summary>
    public IReadOnlyList<CloseRequirement> CloseRequires =>
        json["close_requires"] is JsonArray a ? [.. a.OfType<JsonObject>().Where(r => r["kind"] is JsonValue).Select(Requirement)] : [];

    private static CloseRequirement Requirement(JsonObject r) =>
        new((string)r["kind"]!, (string?)r["entry_kind"], StringsOrNull(r["statuses"]), StringsOrNull(r["codes"]),
            r["slots"] is JsonArray slots ? [.. slots.OfType<JsonValue>().Select(v => v.TryGetValue<int>(out var n) ? n : 0).Where(n => n > 0)] : null,
            (string?)r["message"], r["or"] is JsonObject alt && alt["kind"] is JsonValue ? Requirement(alt) : null);

    private static IReadOnlyList<string>? StringsOrNull(JsonNode? node) =>
        node is JsonArray a ? [.. a.OfType<JsonValue>().Select(v => v.TryGetValue<string>(out var s) ? s : null).OfType<string>()] : null;
}

/// <summary>An entry kind of a layout (S5c): its fields, statuses with transitions, the unique field and post_lock.</summary>
internal sealed record PackEntryKind(string Code, IReadOnlyList<PackFieldView> Fields, IReadOnlyList<(string Code, bool Closing, IReadOnlyList<string> Transitions)> Statuses,
    string? UniqueField, bool PostLock)
{
    /// <summary>Run 12 R1d (SAF-16-AC2): the layout's sentence for a second active entry with the same unique value ("{value}" is replaced), or null.</summary>
    public string? DuplicateMessage { get; init; }

    /// <summary>
    /// Run 12 R5 (F504, QA22 assumption 17): entries of this kind are written only through their own routes (dedicated_route), whose rules
    /// (who may move what) the generic entry routes do not know; the generic routes refuse them.
    /// </summary>
    public bool DedicatedRoute { get; init; }

    /// <summary>Run 13 R2 (FLT-31 AC6): an entry of this kind never changes once written (append_only): a status change is 409 entry_append_only.</summary>
    public bool AppendOnly { get; init; }

    /// <summary>Run 12 R5 (S39): the field that names an entry for the close requirements and lists (code_field; default code).</summary>
    public string CodeField { get; init; } = "code";

    /// <summary>Run 12 R5 (F838): the ordered codes an entry is flagged out of order against (sequence); empty when the kind has none.</summary>
    public IReadOnlyList<string> Sequence { get; init; } = [];

    /// <summary>Run 12 R5b (R5-D4): the words of an entry's code (code_labels, layout data: a step code to the step's name); empty when none.</summary>
    public IReadOnlyDictionary<string, string> CodeLabels { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>
    /// Run 14 R4 (REF-42 to REF-45; spec 2.2, 5): the verb (area.verb) an entry of this kind needs at the record's site instead of
    /// pack_records.edit (requires_verb, layout data), or null for the layout's access rule.
    /// </summary>
    public string? RequiresVerb { get; init; }

    /// <summary>Run 14 R4 (H6): the statuses a new entry may be created in (initial_statuses: the person chooses, a test held or failed); empty = the first status.</summary>
    public IReadOnlyList<string> InitialStatuses { get; init; } = [];

    /// <summary>
    /// Run 14 R4 (REF-42-AC2, REF-47-AC5): the fields a status change carries (status_fields {status: {required: [..], optional: [..]}}): a
    /// required one missing is 422 naming it; a field not listed is entry_immutable. The values are kept on the status change's audit row.
    /// </summary>
    public IReadOnlyDictionary<string, (IReadOnlyList<string> Required, IReadOnlyList<string> Optional)> StatusFields { get; init; } =
        new Dictionary<string, (IReadOnlyList<string>, IReadOnlyList<string>)>(StringComparer.Ordinal);

    /// <summary>The transitions of a status of this kind (empty when the status is final or unknown).</summary>
    public IReadOnlyList<string> TransitionsOf(string status) => Statuses.FirstOrDefault(s => s.Code == status).Transitions ?? [];

    private static List<string> Strings(JsonNode? n) => n is JsonArray a ? [.. a.OfType<JsonValue>().Select(v => v.TryGetValue<string>(out var c) ? c : null).OfType<string>()] : [];

    public static PackEntryKind Of(JsonObject k)
    {
        var fields = k["fields"] is JsonArray fa ? fa.OfType<JsonObject>().Select(PackRecordFields.FieldOf).ToList() : [];
        var statuses = k["statuses"] is JsonArray sa
            ? sa.OfType<JsonObject>().Select(s => ((string)s["code"]!, (bool?)s["closing"] ?? false,
                (IReadOnlyList<string>)[.. (s["transitions"] as JsonArray ?? []).OfType<JsonValue>().Select(t => t.GetValue<string>())])).ToList()
            : [];
        return new PackEntryKind((string)k["code"]!, fields, statuses, (string?)k["unique_field"], k["post_lock"] is JsonValue p && p.TryGetValue<bool>(out var b) && b)
        {
            DuplicateMessage = k["duplicate_message"] is JsonValue m && m.TryGetValue<string>(out var text) ? text : null,
            DedicatedRoute = k["dedicated_route"] is JsonValue d && d.TryGetValue<bool>(out var dedicated) && dedicated,
            AppendOnly = k["append_only"] is JsonValue ao && ao.TryGetValue<bool>(out var appendOnly) && appendOnly,
            CodeField = k["code_field"] is JsonValue cf && cf.TryGetValue<string>(out var codeField) && !string.IsNullOrWhiteSpace(codeField) ? codeField : "code",
            Sequence = k["sequence"] is JsonArray seq ? [.. seq.OfType<JsonValue>().Select(v => v.TryGetValue<string>(out var c) ? c : null).OfType<string>()] : [],
            RequiresVerb = k["requires_verb"] is JsonValue rv && rv.TryGetValue<string>(out var verb) && verb.Contains('.', StringComparison.Ordinal) ? verb : null,
            InitialStatuses = Strings(k["initial_statuses"]),
            StatusFields = k["status_fields"] is JsonObject sf
                ? sf.Where(p => p.Value is JsonObject).ToDictionary(p => p.Key, p => ((IReadOnlyList<string>)Strings(p.Value!["required"]), (IReadOnlyList<string>)Strings(p.Value!["optional"])),
                    StringComparer.Ordinal)
                : new Dictionary<string, (IReadOnlyList<string>, IReadOnlyList<string>)>(StringComparer.Ordinal),
            CodeLabels = k["code_labels"] is JsonObject cl
                ? cl.Where(p => p.Value is JsonValue v && v.TryGetValue<string>(out _)).ToDictionary(p => p.Key, p => p.Value!.GetValue<string>(), StringComparer.Ordinal)
                : new Dictionary<string, string>(StringComparer.Ordinal),
        };
    }
}

/// <summary>
/// Run 12 R1c (S27, F502, F522, F588): the person-only gate of regulated pack record actions, called right after the subject is loaded under
/// RLS and before the site, permission and validation checks. A regulated record type with a Run 12 layout refuses every non-person
/// (<see cref="RegulatedActorGuard"/>) with exactly one records.regulatedaction.refused row in its own unit (IRefusalAudit). A Run 9 regulated
/// type (no layout) keeps its own codes (pack_record_actor_not_allowed, signature_human_only); the import, rule, sync, AI and system sources
/// under a person's id are refused for it too (F588). An unknown subject is left to the caller's 404.
/// </summary>
public sealed class RegulatedActorGate(AppDbContext db, IActorContext actor, IRefusalAudit refusals)
{
    public const string ActionCreate = "create";
    public const string ActionEdit = "edit";
    public const string ActionStatus = "status";
    public const string ActionSign = "sign";
    public const string ActionAddendum = "addendum";
    public const string ActionEntry = "entry";
    public const string ActionEntryStatus = "entry_status";
    public const string ActionLink = "link";
    public const string ActionLinkEnd = "link_end";
    public const string ActionSlotAssign = "slot_assign";
    public const string ActionSlotWithdraw = "slot_withdraw";

    /// <summary>The outcome for a Run 9 regulated type (the caller answers with its own code).</summary>
    public enum Outcome
    {
        Allowed,
        Run9SourceRefused,
    }

    /// <summary>The gate of an action on an existing record (subject pack_record).</summary>
    public async Task<Outcome> RegulatedActorRecordAsync(Guid recordId, string action, CancellationToken ct)
    {
        var subject = await (from r in db.Set<PackRecord>().AsNoTracking()
                             join t in db.Set<RecordType>().AsNoTracking() on r.RecordTypeId equals t.Id
                             where r.Id == recordId
                             select new { r.SiteId, t.Code, t.Regulated, HasLayouts = t.Layouts != null }).SingleOrDefaultAsync(ct);
        if (subject is null) return Outcome.Allowed; // the caller's 404 (the unknown-id body)
        return await RegulatedActorDecideAsync(subject.Regulated, subject.HasLayouts, PackRecordEntityTypes.Record, recordId, subject.SiteId, subject.Code, action, ct);
    }

    /// <summary>
    /// Run 12 R6 (Developer ruling F980; SAF-66 "a closed incident takes addenda only"): the one refusal row of an action refused because the
    /// record is closed (sealed), written like the person-only refusal in its own unit (IRefusalAudit) so it outlives the refused request:
    /// records.regulatedaction.refused with the actor, the action, the record type and reason/code record_sealed. The caller then answers 409
    /// record_sealed and writes nothing else.
    /// </summary>
    /// <remarks>Run 12 Gate 4 (CSE-1, CSE-31, F1056): <paramref name="code"/> names the refusal (record_sealed, or record_locked for a record locked by its signature).</remarks>
    public Task SealedRefusalAsync(PackRecord row, string typeCode, string action, CancellationToken ct, string code = PackRecordCodes.RecordSealed)
    {
        ArgumentNullException.ThrowIfNull(row);
        return refusals.WriteAsync(new AuditEntry(RegulatedActorGuard.RefusedEvent, PackRecordEntityTypes.Record, row.Id, null,
            new
            {
                actor_kind = ActorKinds.ToDb(actor.ActorKind), source = actor.Source, action, subject_kind = RegulatedSubjects.PackRecord, record_type = typeCode,
                reason = code, code,
            }, null, SiteId: row.SiteId), ct);
    }

    /// <summary>The gate of a create of a record of <paramref name="typeCode"/> (subject pack_record; the refusal row names the record type).</summary>
    public async Task<Outcome> RegulatedActorTypeAsync(string? typeCode, Guid? siteId, CancellationToken ct)
    {
        var c = typeCode?.Trim();
        if (string.IsNullOrEmpty(c)) return Outcome.Allowed;
        var t = await db.Set<RecordType>().AsNoTracking().Where(x => x.Code == c && x.PackCode != null && x.TableName == PackTypeCatalog.PackRecordTable)
            .Select(x => new { x.Id, x.Regulated, HasLayouts = x.Layouts != null }).SingleOrDefaultAsync(ct);
        if (t is null) return Outcome.Allowed;
        return await RegulatedActorDecideAsync(t.Regulated, t.HasLayouts, "record_type", t.Id, siteId, c, ActionCreate, ct);
    }

    private async Task<Outcome> RegulatedActorDecideAsync(bool regulated, bool hasLayouts, string entityType, Guid entityId, Guid? siteId, string typeCode, string action,
        CancellationToken ct)
    {
        if (!regulated) return Outcome.Allowed;
        if (hasLayouts)
        {
            if (RegulatedActorGuard.IsAllowed(actor.ActorKind, actor.Source)) return Outcome.Allowed;
            // Run 13 R5 FLT-54-AC6: the refusal row is required: a failed insert fails the call (never a clean 403 without its row)
            await refusals.WriteRequiredAsync(new AuditEntry(RegulatedActorGuard.RefusedEvent, entityType, entityId, null,
                new
                {
                    actor_kind = ActorKinds.ToDb(actor.ActorKind), source = actor.Source, action, subject_kind = RegulatedSubjects.PackRecord, record_type = typeCode,
                    reason = "human_only", code = RegulatedActorGuard.Code,
                }, null, SiteId: siteId), ct);
            RegulatedActorGuard.Ensure(actor.ActorKind, actor.Source);
            return Outcome.Allowed;
        }

        // F588: a Run 9 regulated type keeps its code; the non-person kinds are refused by the callers' existing guards
        return actor.ActorKind == ActorKind.User && RegulatedActorGuard.IsRefusedSource(actor.Source) ? Outcome.Run9SourceRefused : Outcome.Allowed;
    }
}

/// <summary>
/// Run 12 R5 (S39): the facts the generic close requirements are decided on (<see cref="PackCloseRequirements"/>): the record's entries (each
/// named by its kind's code_field, default code), the slots signed and the slot labels of the type's rules in force. Generic; no record type
/// is named here.
/// </summary>
internal static class PackCloseFacts
{
    public static async Task<IReadOnlyList<CloseItem>> OpenItemsAsync(AppDbContext db, PackRecord row, RecordType type, PackLayout layout,
        IReadOnlyList<CloseRequirement> requires, CancellationToken ct)
    {
        var entries = await db.Set<PackRecordEntry>().AsNoTracking().Where(e => e.PackRecordId == row.Id).OrderBy(e => e.Seq)
            .Select(e => new { e.EntryKind, e.Fields, e.Status, e.Seq }).ToListAsync(ct);
        var codeFields = new Dictionary<string, string>(StringComparer.Ordinal);
        string CodeFieldOf(string kind)
        {
            if (!codeFields.TryGetValue(kind, out var field)) codeFields[kind] = field = layout.Entry(kind)?.CodeField ?? "code";
            return field;
        }

        var facts = entries.Select(e => new CloseEntry(e.EntryKind, PackRecordFields.Read(e.Fields).GetValueOrDefault(CodeFieldOf(e.EntryKind)), e.Status, e.Seq)).ToList();
        var slots = requires.Any(r => r.Kind == "slots_signed" || r.Or?.Kind == "slots_signed");
        IReadOnlyCollection<int> signed = [];
        IReadOnlyDictionary<int, string>? labels = null;
        if (slots)
        {
            signed = (await db.Set<RecordSignature>().AsNoTracking().Where(s => s.PackRecordId == row.Id && s.SlotNo != null).Select(s => s.SlotNo!.Value).Distinct().ToListAsync(ct))
                .ToHashSet();
            labels = (await db.Set<SignatureSlotRule>().AsNoTracking().Where(r => r.RecordTypeId == type.Id && r.EffectiveTo == null).Select(r => new { r.SlotNo, r.SlotLabel })
                    .ToListAsync(ct))
                .GroupBy(r => r.SlotNo).ToDictionary(g => g.Key, g => g.First().SlotLabel);
        }

        // Run 12 R5b (R5-D4): the code labels of the entry kinds the requirements name (layout data), so each open item is named in words
        var codeLabels = new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.Ordinal);
        foreach (var kind in requires.SelectMany(r => new[] { r.EntryKind, r.Or?.EntryKind }).OfType<string>().Distinct(StringComparer.Ordinal))
            if (layout.Entry(kind) is { CodeLabels.Count: > 0 } ek) codeLabels[kind] = ek.CodeLabels;
        return PackCloseRequirements.Open(requires, new CloseFacts(facts, signed, labels, codeLabels));
    }
}

/// <summary>
/// Run 13 R2 (FL9, F1215, FLT-26): a layout's occurrence block: the field holding the record's occurred-at, the late margin (minutes; a site
/// setting named by margin_setting overrides it), the future tolerance (minutes) and the field holding the late reason, with the refusal codes
/// (layout data; generic defaults).
/// </summary>
internal sealed record PackOccurrence(string Field, int? LateMarginMinutes, int FutureToleranceMinutes, string? ReasonField, string? MarginSetting, string LateReasonCode,
    string FutureCode)
{
    public const string LateReasonRequiredCode = "occurrence_late_reason_required";
    public const string FutureTimeCode = "occurrence_future_time";
}

/// <summary>Run 13 R2 (contract 7): what a create made: the row, its type and layout, the stored fields, the recording instant and the snapshot gaps.</summary>
internal sealed record PackCreated(PackRecord Row, RecordType Type, PackLayout? Layout, IReadOnlyDictionary<string, string?> Fields, DateTimeOffset RecordedAt,
    IReadOnlyList<string>? SnapshotGaps, IReadOnlyList<PackStampWarningView>? StampWarnings = null);
