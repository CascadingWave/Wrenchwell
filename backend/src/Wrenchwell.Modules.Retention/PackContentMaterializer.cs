using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Config.Contracts;
using Wrenchwell.Modules.Identity.Contracts;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Retention;

/// <summary>
/// Run 9 R2 (Addendum D1, fork K511; PEN-14 design, PEN-17, PEN-18): when a pack is switched on for the organization or a site, its registered
/// content becomes tenant rows in the switch's unit of work: the approved signature level row of each of its record types (the pack default
/// from the switch-on date), its attribute definitions and its transaction types (from the manifest stored with the latest content version).
/// Idempotent: a row that exists (by type, by code) is kept as it is, so switching off and on again changes nothing. The record type
/// definitions themselves are platform catalog rows registered by SystemSeeder as ww_owner, never written here. The switch is audited by the
/// pack switch service (pack_switch.changed); the reference rows carry no event of their own.
/// </summary>
/// <remarks>It depends on nothing that reads the pack switches (the switch service calls it: a dependency on it would be a cycle).</remarks>
/// <remarks>
/// Run 9 R3 (Q1; PEN-20, PEN-23, PEN-27, PEN-28, AM-05): the switch-on also materializes the signature meanings, identity verification methods
/// and certification types (config list values), the signature slot rules (app.signature_slot_rule, records.slotrule.registered per rule) and
/// the status clearance rules (app.status_clearance_rule, records.clearancerule.registered), and sets the organization's password aging once
/// from identity.password_aging_default_days when it is not set (identity.passwordpolicy.defaulted); a later administrator value is kept and
/// switching off changes nothing. Slot rules naming an unknown meaning or record type, or not numbered 1..n per type, refuse the switch-on
/// (422 slot_rule_invalid) and nothing is stored (the switch's unit of work rolls back).
/// </remarks>
public sealed class PackContentMaterializer(AppDbContext db, IActorContext actor, IClock clock, IAuditWriter audit) : IPackSwitchObserver
{
    /// <summary>
    /// Run 14 R1 (RR4, F6; spec R1 2.4): an adopted newer content version adds what a switch-on adds; an existing CHOICE attribute of this pack
    /// gains the newer content's new choices (appended, never removed or reordered). A definition whose value type, scale, protected or
    /// effective-dated mark differs from the newer content is refused 409 adopt_definition_changed (the adopt rolls back).
    /// </summary>
    public async Task OnContentAdoptedAsync(Guid packId, string packCode, Guid? siteId, Guid fromVersionId, Guid toVersionId, DateTimeOffset at, CancellationToken ct = default)
    {
        var content = await db.Set<PackContentVersion>().AsNoTracking().Where(v => v.Id == toVersionId).Select(v => v.Content).SingleOrDefaultAsync(ct);
        if (content is not null && JsonNode.Parse(content) is JsonObject manifest && manifest["attribute_definitions"] is JsonArray attributes)
        {
            foreach (var a in attributes.OfType<JsonObject>())
            {
                var code = (string)a["code"]!;
                var kind = (string?)a["subject_kind"] ?? "asset";
                var d = await db.Set<AttributeDefinition>().SingleOrDefaultAsync(x => x.SubjectKind == kind && x.Code == code && x.PackCode == packCode, ct);
                if (d is null) continue;
                var scale = a["scale"] is JsonValue sv ? (short?)sv.GetValue<int>() : null;
                if (d.ValueType != ((string?)a["value_type"] ?? "text") || d.Scale != scale || d.Protected != ((bool?)a["protected"] ?? false)
                    || d.EffectiveDated != ((bool?)a["effective_dated"] ?? true))
                    throw new CodedException(409, "adopt_definition_changed", $"The newer content changes the definition of attribute {code}; it cannot be adopted.");
                if (d.ValueType != "choice" || a["choices"] is not JsonArray newer) continue;
                var current = d.Choices is { } c && JsonNode.Parse(c) is JsonArray arr ? arr.Select(x => (string?)x).OfType<string>().ToList() : [];
                var added = newer.Select(x => (string?)x).OfType<string>().Where(x => !current.Contains(x)).ToList();
                if (added.Count == 0) continue;
                d.Choices = new JsonArray([.. current.Concat(added).Select(x => (JsonNode)JsonValue.Create(x))]).ToJsonString();
                await db.SaveChangesAsync(ct);
                await audit.WriteAsync(new AuditEntry(Wrenchwell.Modules.Assets.Contracts.AttributeDefinitionEvents.ChoicesAdded, "attribute_definition", d.Id, null, new { code, pack = packCode, added }, null, SiteId: siteId), ct);
            }
        }

        await OnSwitchedOnAsync(packId, packCode, siteId, at, ct);
    }

    public async Task OnSwitchedOnAsync(Guid packId, string packCode, Guid? siteId, DateTimeOffset at, CancellationToken ct = default)
    {
        var from = await BusinessDate.DateOfAsync(db, at, ct);
        var types = await db.Set<RecordType>().AsNoTracking().Where(t => t.PackCode == packCode && t.TableName == PackTypeCatalog.PackRecordTable).ToListAsync(ct);
        foreach (var t in types) await EnsureDefaultLevelAsync(t, from, ct);

        var content = await PackContentPins.SwitchedOn(db, packId, siteId) // Run 12 Gate 4 (CSE-17): the version pinned at the switch-on
            .Select(v => v.Content).FirstOrDefaultAsync(ct);
        if (content is null || JsonNode.Parse(content) is not JsonObject manifest) return;

        if (manifest["attribute_definitions"] is JsonArray attributes)
        {
            var existing = await db.Set<AttributeDefinition>().Select(a => new { Key = a.SubjectKind + "/" + a.Code, a.PackCode }).ToListAsync(ct);
            foreach (var a in attributes.OfType<JsonObject>())
            {
                var code = (string)a["code"]!;
                var kind = (string?)a["subject_kind"] ?? "asset";
                if (existing.FirstOrDefault(e => e.Key == kind + "/" + code) is { } same)
                {
                    // Run 13 R1 (F1210): a code another pack or the organization already uses is refused, never silently reused
                    if (same.PackCode != packCode)
                        throw new CodedException(409, "pack_attribute_code_taken", $"The attribute code {code} is already used in this organization; the pack cannot be switched on.");
                    continue;
                }
                db.Add(new AttributeDefinition
                {
                    Id = Ids.New(), PackCode = packCode, Code = code, SubjectKind = kind, Label = (string?)a["label"] ?? code, ValueType = (string?)a["value_type"] ?? "text",
                    Scale = a["scale"] is JsonValue sv ? (short?)sv.GetValue<int>() : null, Choices = a["choices"] is JsonArray ch ? ch.ToJsonString() : null,
                    Protected = (bool?)a["protected"] ?? false, EffectiveDated = (bool?)a["effective_dated"] ?? true,
                });
            }
        }

        if (manifest["transaction_types"] is JsonArray txTypes)
        {
            var existing = await db.Set<PackTransactionType>().Select(x => x.Code).ToListAsync(ct);
            foreach (var x in txTypes.OfType<JsonObject>())
            {
                var code = (string)x["code"]!;
                if (existing.Contains(code)) continue;
                var baseKind = (string)x["base_kind"]!;
                db.Add(new PackTransactionType
                {
                    Id = Ids.New(), PackCode = packCode, Code = code, Label = (string?)x["label"] ?? code, BaseKind = baseKind, TargetKind = (string?)x["target_kind"] ?? "bin",
                    RequiresReason = baseKind == "adjust" || ((bool?)x["requires_reason"] ?? true), ReversalAllowed = (bool?)x["reversal_allowed"] ?? false,
                    ReversalVerb = (string?)x["reversal_verb"] ?? "adjust", AllowImport = (bool?)x["allow_import"] ?? false,
                });
            }
        }

        await db.SaveChangesAsync(ct);

        // ---------------------------------------------------------------- Run 9 R3 content
        await EnsureValuesAsync(R3Values.SignatureMeaningList, "checklists", "category", manifest["signature_meanings"] as JsonArray, null, ct);
        await EnsureValuesAsync(R3Values.IdentityMethodList, "users", "category", manifest["identity_verification_methods"] as JsonArray, "other", ct);
        await EnsureValuesAsync(R3Values.CertificationTypeList, "pack_records", "category", manifest["certification_types"] as JsonArray, null, ct);
        if (manifest["signature_slot_rules"] is JsonArray slots) await SlotRulesAsync(packCode, slots, from, ct);
        if (manifest["status_clearance_rules"] is JsonArray clearance) await ClearanceRulesAsync(packCode, clearance, from, ct);
        if (manifest["identity"] is JsonObject identity && identity["password_aging_default_days"] is JsonValue days && days.TryGetValue<int>(out var d) && d > 0)
            await AgingDefaultAsync(packCode, d, ct);
    }

    /// <summary>A config list (created when missing, with its core value) and the pack's values (by code; an existing value is kept).</summary>
    private async Task<ConfigList> EnsureValuesAsync(string name, string area, string kind, JsonArray? values, string? coreCode, CancellationToken ct)
    {
        var normalized = name.ToLowerInvariant();
        var list = await db.Set<ConfigList>().SingleOrDefaultAsync(l => l.NameNormalized == normalized && l.OwningArea == area, ct);
        if (list is null)
        {
            list = new ConfigList { Id = Ids.New(), Name = name, Kind = kind, OwningArea = area };
            db.Add(list);
            await db.SaveChangesAsync(ct);
        }

        var codes = await db.Set<ConfigListValue>().Where(v => v.ListId == list.Id).Select(v => v.Code).ToListAsync(ct);
        var order = codes.Count * 10;
        if (coreCode is not null && !codes.Contains(coreCode))
        {
            order += 10;
            db.Add(new ConfigListValue { Id = Ids.New(), ListId = list.Id, Code = coreCode, Label = "Other", SortOrder = order, SystemDefined = true });
            codes.Add(coreCode);
        }

        foreach (var v in values?.OfType<JsonObject>() ?? [])
        {
            var code = (string?)v["code"];
            if (string.IsNullOrWhiteSpace(code) || codes.Contains(code)) continue;
            order += 10;
            db.Add(new ConfigListValue { Id = Ids.New(), ListId = list.Id, Code = code, Label = (string?)v["label"] ?? code, SortOrder = order });
            codes.Add(code);
        }

        await db.SaveChangesAsync(ct);
        return list;
    }

    private async Task<Dictionary<string, ConfigListValue>> ValuesAsync(string listName, CancellationToken ct)
    {
        var normalized = listName.ToLowerInvariant();
        var rows = await (from v in db.Set<ConfigListValue>().AsNoTracking()
                          join l in db.Set<ConfigList>().AsNoTracking() on v.ListId equals l.Id
                          where l.NameNormalized == normalized
                          select v).ToListAsync(ct);
        return rows.GroupBy(v => v.Code).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
    }

    private static CodedException Invalid(string message) => new(422, RecordSigningCodes.SlotRuleInvalid, message);

    /// <summary>
    /// Run 9 R3-FIX H: a slot rule is refused by name (422 slot_rule_invalid) where the app.signature_slot_rule CHECKs would refuse it (never a 500):
    /// the slot number 1 to 99, the signer role and mode of the allowed sets, min_signers (at least 1) on a group slot only, sign_only_max_days 1 to 365.
    /// </summary>
    private static void ValidateAgainstChecks(JsonObject r, string? code, int slot)
    {
        if (slot is < 1 or > 99) throw Invalid($"Slot {slot} of {code}: the slot number is 1 to 99.");
        var role = StrOrNull(r["signer_role"], $"Slot {slot} of {code}: signer_role") ?? "completer";
        if (!SignatureValues.SignerRoles.Contains(role)) throw Invalid($"Slot {slot} of {code} names the signer role '{role}', which is not one of {string.Join(", ", SignatureValues.SignerRoles)}.");
        var mode = StrOrNull(r["signer_mode"], $"Slot {slot} of {code}: signer_mode") ?? R3Values.SingleMode;
        if (mode is not (R3Values.SingleMode or R3Values.GroupMode)) throw Invalid($"Slot {slot} of {code} names the signer mode '{mode}' (single or group).");
        var min = IntOrNull(r["min_signers"], "min_signers", code, slot);
        if (min is { } m && (m < 1 || mode != R3Values.GroupMode)) throw Invalid($"Slot {slot} of {code}: min_signers is at least 1 and only on a group slot.");
        var days = IntOrNull(r["sign_only_max_days"], "sign_only_max_days", code, slot);
        if (days is { } d && d is < 1 or > 365) throw Invalid($"Slot {slot} of {code}: sign_only_max_days is 1 to 365.");
        foreach (var name in (string[])["label", "procedure_ref_field", "override_notice_role"]) StrOrNull(r[name], $"Slot {slot} of {code}: {name}");
        foreach (var name in (string[])["required", "allow_override", "require_identity_attestation", "allow_after_lock"]) BoolOrNull(r[name], $"Slot {slot} of {code}: {name}");
    }

    /// <summary>
    /// Run 9 R3-FIX2 R3d-3: a text value of a slot rule read by its JSON kind: absent or null is null, a JSON string is its text, any other kind
    /// (a number, an object, an array, true or false) is refused by name (422 slot_rule_invalid), never an InvalidOperationException (500).
    /// </summary>
    private static string? StrOrNull(JsonNode? node, string what) =>
        node is null ? null
        : node is JsonValue v && v.GetValueKind() == System.Text.Json.JsonValueKind.String ? v.GetValue<string>()
        : throw Invalid($"{what} is text.");

    private static bool? BoolOrNull(JsonNode? node, string what) =>
        node is null ? null
        : node is JsonValue v && v.GetValueKind() is System.Text.Json.JsonValueKind.True or System.Text.Json.JsonValueKind.False ? v.GetValue<bool>()
        : throw Invalid($"{what} is true or false.");

    private static int? IntOrNull(JsonNode? node, string name, string? code, int slot) =>
        node is null ? null : node is JsonValue v && v.TryGetValue<int>(out var n) ? n : throw Invalid($"Slot {slot} of {code}: {name} is a whole number.");

    /// <summary>PEN-20-AC3: the slot rules of the pack (validated whole before one is stored), one in force per type and slot.</summary>
    private async Task SlotRulesAsync(string packCode, JsonArray slots, DateOnly from, CancellationToken ct)
    {
        var meanings = await ValuesAsync(R3Values.SignatureMeaningList, ct);
        var types = await db.Set<RecordType>().AsNoTracking().ToListAsync(ct);
        var parsed = new List<(RecordType Type, JsonObject Rule, int Slot, ConfigListValue Meaning)>();
        foreach (var r in slots.OfType<JsonObject>())
        {
            var code = StrOrNull(r["record_type"], "The record_type of a slot rule");
            var type = types.FirstOrDefault(t => t.Code == code) ?? throw Invalid($"A slot rule names an unknown record type '{code}'.");
            var slot = r["slot_no"] is JsonValue sv && sv.TryGetValue<int>(out var n) ? n : throw Invalid($"A slot rule of {code} has no slot number.");
            var meaning = StrOrNull(r["meaning"], $"Slot {slot} of {code}: meaning") ?? string.Empty;
            if (!meanings.TryGetValue(meaning, out var m)) throw Invalid($"Slot {slot} of {code} names the meaning '{meaning}', which is not in the Signature meaning list.");
            foreach (var set in r["excluded_sets"] as JsonArray ?? [])
            {
                if (!SeparationSets.All.Contains(StrOrNull(set, $"Slot {slot} of {code}: an excluded set"))) throw Invalid($"Slot {slot} of {code} names an unknown excluded set '{set}'.");
            }

            ValidateAgainstChecks(r, code, slot);
            parsed.Add((type, r, slot, m));
        }

        foreach (var g in parsed.GroupBy(p => p.Type.Id))
        {
            var numbers = g.Select(p => p.Slot).Order().ToList();
            if (!numbers.SequenceEqual(Enumerable.Range(1, numbers.Count))) throw Invalid($"The slots of {g.First().Type.Code} are not numbered 1 to {numbers.Count} without gaps.");
        }

        var roles = await db.Set<Role>().AsNoTracking().Where(x => x.Status == "active").ToListAsync(ct);
        foreach (var (type, r, slot, meaning) in parsed)
        {
            if (await db.Set<SignatureSlotRule>().AnyAsync(x => x.RecordTypeId == type.Id && x.SlotNo == slot && x.EffectiveTo == null, ct)) continue;
            var noticeRole = (string?)r["override_notice_role"];
            var rule = new SignatureSlotRule
            {
                Id = Ids.New(), RecordTypeId = type.Id, PackCode = packCode, SlotNo = slot, SlotLabel = (string?)r["label"] ?? $"Slot {slot}", MeaningId = meaning.Id,
                MeaningCode = meaning.Code, SignerRole = (string?)r["signer_role"] ?? "completer", Required = (bool?)r["required"] ?? true,
                SignerMode = (string?)r["signer_mode"] ?? R3Values.SingleMode, MinSigners = (int?)r["min_signers"],
                ExcludedSets = [.. (r["excluded_sets"] as JsonArray ?? []).Select(x => (string)x!)], ProcedureRefField = (string?)r["procedure_ref_field"],
                AllowOverride = (bool?)r["allow_override"] ?? false, RequireIdentityAttestation = (bool?)r["require_identity_attestation"] ?? false,
                SignOnlyMaxDays = (int?)r["sign_only_max_days"], EffectiveFrom = from, AllowAfterLock = (bool?)r["allow_after_lock"] ?? false, // Run 12 R3 (S36, M122)
                OverrideNoticeRoleId = noticeRole is null ? null : roles.FirstOrDefault(x => string.Equals(x.Name, noticeRole, StringComparison.OrdinalIgnoreCase))?.Id,
            };
            db.Add(rule);
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync(new AuditEntry(RecordSigningEvents.SlotRuleRegistered, RecordSigningEntityTypes.SlotRule, rule.Id, null,
                new
                {
                    pack_code = packCode, record_type_id = type.Id, slot_no = slot, meaning_id = meaning.Id, signer_role = rule.SignerRole, required = rule.Required,
                    signer_mode = rule.SignerMode, min_signers = rule.MinSigners, excluded_sets = rule.ExcludedSets, allow_override = rule.AllowOverride,
                    override_notice_role_id = rule.OverrideNoticeRoleId, require_identity_attestation = rule.RequireIdentityAttestation,
                    sign_only_max_days = rule.SignOnlyMaxDays, effective_from = from, allow_after_lock = rule.AllowAfterLock,
                }), ct);
        }
    }

    /// <summary>PEN-28: the status clearance rules of the pack (one in force per type, status and template).</summary>
    private async Task ClearanceRulesAsync(string packCode, JsonArray rules, DateOnly from, CancellationToken ct)
    {
        var certTypes = await ValuesAsync(R3Values.CertificationTypeList, ct);
        var types = await db.Set<RecordType>().AsNoTracking().ToListAsync(ct);
        foreach (var r in rules.OfType<JsonObject>())
        {
            var code = (string?)r["record_type"];
            var type = types.FirstOrDefault(t => t.Code == code) ?? throw Invalid($"A clearance rule names an unknown record type '{code}'.");
            var status = (string?)r["status_code"] ?? throw Invalid($"A clearance rule of {code} names no status.");
            var certCode = (string?)r["certification_type"] ?? string.Empty;
            if (!certTypes.TryGetValue(certCode, out var certType)) throw Invalid($"A clearance rule of {code} names an unknown certification type '{certCode}'.");
            var template = (string?)r["template_code"];
            // Run 13 R2 (FL12, FLT-30): a hold rule naming its reason with a label adds that reason to the organization's hold reason list (by code;
            // an existing value is kept), so a pack's own hold reason exists wherever its clearance rule does
            if (type.Code == Wrenchwell.Modules.Assets.Contracts.AssetR5EntityTypes.Hold && template is not null && (string?)r["template_label"] is { Length: > 0 } templateLabel)
                await EnsureValuesAsync(Data.Entities.WorkOrderLists.HoldReason, "work_orders", "reason", [new JsonObject { ["code"] = template, ["label"] = templateLabel }], null, ct);
            if (await db.Set<StatusClearanceRule>().AnyAsync(x => x.RecordTypeId == type.Id && x.StatusCode == status && x.TemplateCode == template && x.EffectiveTo == null, ct)) continue;
            var rule = new StatusClearanceRule
            {
                Id = Ids.New(), RecordTypeId = type.Id, PackCode = packCode, StatusCode = status, CertificationTypeId = certType.Id, CertificationTypeCode = certType.Code,
                TemplateCode = template, AllowOverride = (bool?)r["allow_override"] ?? false, EffectiveFrom = from,
            };
            db.Add(rule);
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync(new AuditEntry(RecordSigningEvents.ClearanceRuleRegistered, RecordSigningEntityTypes.ClearanceRule, rule.Id, null,
                new { pack_code = packCode, record_type_id = type.Id, status_code = status, certification_type_id = certType.Id, template_code = template, allow_override = rule.AllowOverride, effective_from = from }), ct);
        }
    }

    /// <summary>AM-05 (D39, K524): the pack's default password aging, set once when the organization has none; audited in the switch's unit of work.</summary>
    private async Task AgingDefaultAsync(string packCode, int days, CancellationToken ct)
    {
        var config = await db.Set<TenantConfiguration>().SingleAsync(ct);
        if (config.PasswordAgingDays is not null) return;
        config.PasswordAgingDays = days;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(IdentityR3Events.PasswordPolicyDefaulted, "tenant_configuration", config.Id, new { password_aging_days = (int?)null },
            new { password_aging_days = days, pack_code = packCode }), ct);
    }

    /// <summary>
    /// The switch-on level row (PEN-14 design, D1): the pack default level of a type, approved and in force from the switch-on date. Idempotent:
    /// a type that has any level row of the organization keeps its rows.
    /// </summary>
    private async Task EnsureDefaultLevelAsync(RecordType type, DateOnly from, CancellationToken ct)
    {
        if (await db.Set<RecordTypeSignatureLevel>().AnyAsync(r => r.RecordTypeId == type.Id, ct)) return;
        var now = clock.UtcNow;
        db.Add(new RecordTypeSignatureLevel
        {
            Id = Ids.New(), RecordTypeId = type.Id, Level = type.SignatureLevel ?? PackSignatureLevels.Simple, EffectiveFrom = from, Reason = "Pack default at switch-on",
            ProposedBy = actor.ActorId, ProposedAt = now, ApprovedBy = actor.ActorId, ApprovedAt = now,
        });
        await db.SaveChangesAsync(ct);
    }

    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
}
