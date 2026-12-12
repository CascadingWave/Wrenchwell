using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Config.Contracts;
using Wrenchwell.Modules.Identity.Contracts;
using Wrenchwell.Packs.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Identity;

/// <summary>
/// Run 12 R1b (S9; spec R1 section 2.1; F505): the qualification_requirements handler. The items are content data of the pack version
/// (the validator holds the shape and the F505 mode rule: warn, block only for check_at signing); the rows of an organization are written
/// when the pack is switched on (<see cref="PackQualificationRequirementProvisioner"/>), never at load time (the catalog has no organization).
/// </summary>
public sealed class QualificationRequirementsPackHandler : IPackContentHandler
{
    public string Key => "qualification_requirements";

    public int Order => 60;

    public IEnumerable<PackProblem> Validate(string fileName, string path, JsonElement value) => [];

    public Task ApplyAsync(PackApplyContext context, JsonElement value, CancellationToken ct) => Task.CompletedTask;
}

/// <summary>
/// Run 12 R1b (S9, F505; spec R1 section 7 event 27): at switch-on, each qualification requirement of the latest content of the pack whose
/// subject resolves now (asset_flag: a pack flag definition; record_type: a record type code) becomes one app.qualification_requirement row
/// of the organization with its qualification type (found or created by name), check_at and enforcement (warn, or block at signing only),
/// audited identity.qualificationrequirement.provisioned. Idempotent: an open requirement of the same subject and type is kept. A
/// document-subject requirement (a procedure kind) gets no row until a procedure of that kind exists: the procedure slice resolves it.
/// </summary>
public sealed class PackQualificationRequirementProvisioner(AppDbContext db, IAuditWriter audit) : IPackSwitchObserver
{
    /// <summary>Run 14 R6: the subject kind of an item that ships a qualification type only (no requirement row).</summary>
    public const string TypeOnlySubject = "type_only";

    public async Task OnSwitchedOnAsync(Guid packId, string packCode, Guid? siteId, DateTimeOffset at, CancellationToken ct = default)
    {
        var content = await PackContentPins.SwitchedOn(db, packId, siteId) // Run 12 Gate 4 (CSE-17): the version pinned at the switch-on
            .Select(v => v.Content).FirstOrDefaultAsync(ct);
        if (content is null || JsonNode.Parse(content) is not JsonObject manifest || manifest["qualification_requirements"] is not JsonArray items) return;
        foreach (var q in items.OfType<JsonObject>())
        {
            var kind = (string?)q["subject_kind"];
            var subjectRef = (string?)q["subject_ref"];
            Guid? subjectId = null;
            string? subjectCode = null;
            switch (kind)
            {
                case "asset_flag" when subjectRef is not null:
                    subjectId = await db.Set<PackFlagDefinition>().AsNoTracking().Where(f => f.Code == subjectRef && f.Active).Select(f => (Guid?)f.Id).FirstOrDefaultAsync(ct);
                    break;
                case "record_type" when subjectRef is not null:
                    subjectCode = subjectRef;
                    break;
                case "asset_class" when subjectRef is not null:
                    // Run 12 R4 (S9, S19): the organization class materialized from the pack's asset class of that code (found by its name)
                    var className = (manifest["asset_classes"] as JsonArray ?? []).OfType<JsonObject>().FirstOrDefault(c => (string?)c["code"] == subjectRef)?["name"]
                        ?.GetValue<string>().Trim().ToLowerInvariant();
                    subjectId = className is null ? null
                        : await db.Set<AssetClass>().AsNoTracking().Where(c => c.NameNormalized == className).Select(c => (Guid?)c.Id).FirstOrDefaultAsync(ct);
                    break;
                case "work_order_template" when subjectRef is not null:
                    // Run 14 R6 (REF-61, spec 8): the organization's work order template provisioned from the pack item of that code (R4's provisioner
                    // runs first, PackContentRegistration order); a template not provisioned yet gets no row
                    subjectId = await db.Set<WorkOrderTemplate>().AsNoTracking().Where(t => t.PackCode == packCode && t.PackItemCode == subjectRef)
                        .Select(t => (Guid?)t.Id).FirstOrDefaultAsync(ct);
                    break;
                case TypeOnlySubject:
                    // Run 14 R6 (REF-63, spec 8): a type the pack ships that no requirement asks for (the apprentice type): the type only, no row
                    break;
                case "checklist_template" when subjectRef is not null:
                    // Run 13 R4 (FLT-45, FLT-46): the organization's checklist template materialized from the pack item of that code (pack_item_code)
                    subjectId = await db.Set<ChecklistTemplate>().AsNoTracking().Where(c => c.PackItemCode == subjectRef).Select(c => (Guid?)c.Id).FirstOrDefaultAsync(ct);
                    break;
                default:
                    continue;
            }

            if (subjectId is null && subjectCode is null && kind != TypeOnlySubject) continue;
            var typeName = (string?)q["qualification_type"]?["name"];
            if (string.IsNullOrWhiteSpace(typeName)) continue;
            var normalized = typeName.Trim().ToLowerInvariant();
            var type = await db.Set<QualificationType>().FirstOrDefaultAsync(t => t.NameNormalized == normalized, ct);
            if (type is null)
            {
                type = new QualificationType
                {
                    OrgId = db.ScopeOrgId ?? throw new TenantContextRequiredException(), Id = Ids.New(), Name = typeName.Trim(), RequiresExpiry = false,
                    RequiresEvidence = false, Status = "active",
                };
                db.Add(type);
                await db.SaveChangesAsync(ct);
            }

            // Run 12 R4 (S38, SAF-36): the type's evaluation cap with its source and its expiry reminder lead are pack data (never a literal in code)
            var typeData = q["qualification_type"] as JsonObject;
            if (typeData?["max_validity_months"] is JsonValue cap && cap.TryGetValue<int>(out var months) && type.MaxValidityMonths is null)
            {
                type.MaxValidityMonths = months;
                type.MaxValidityCitation = ((string?)typeData["max_validity_citation"])?.Trim() ?? (string?)q["citation"];
            }

            if (typeData?["expiry_warn_lead_days"] is JsonValue lead && lead.TryGetValue<int>(out var leadDays) && type.ExpiryWarnLeadDays is null) type.ExpiryWarnLeadDays = leadDays;
            // Run 13 R4 (FLT-44, FLT-45, FLT-47; FL20, M219): the type's evidence flag, its ends-on-deactivation flag and its basis schema are pack data
            // (presence only, never adequacy); a newer content version re-applies them
            if (typeData?["requires_evidence"] is JsonValue re && re.TryGetValue<bool>(out var requiresEvidence) && requiresEvidence) type.RequiresEvidence = true;
            if (typeData?["ends_on_deactivation"] is JsonValue ed && ed.TryGetValue<bool>(out var endsOnDeactivation)) type.EndsOnDeactivation = endsOnDeactivation;
            if (typeData?["basis_schema"] is JsonObject schema) type.BasisSchema = schema.ToJsonString();
            // Run 14 R6 (REF-59, Q-R6-5; M247): content can make a type person-only, never relax it (the database refuses clearing the flag)
            if (typeData?["person_only"] is JsonValue po && po.TryGetValue<bool>(out var personOnly) && personOnly) type.PersonOnly = true;
            await db.SaveChangesAsync(ct);
            if (kind == TypeOnlySubject) continue;

            // Run 12 R3 (SAF-27, F505): a record_type requirement may name its signing slot (slot_no): the inspector requirement holds at slot 2 only
            var group = ((string?)q["any_of_group"])?.Trim() is { Length: > 0 } g ? g : null; // Run 14 R6 (M250): rows of one group are one OR requirement
            var slotCode = q["slot_no"] is JsonValue sv && sv.TryGetValue<int>(out var slotNo) && slotNo >= 1 ? slotNo.ToString(System.Globalization.CultureInfo.InvariantCulture) : null;
            var exists = await db.Set<QualificationRequirement>().AnyAsync(r => r.SubjectKind == kind && r.SubjectId == subjectId && r.SubjectCode == subjectCode
                                                                                 && r.QualificationTypeId == type.Id && r.SlotCode == slotCode && r.AnyOfGroup == group && r.RetiredAt == null, ct);
            if (exists) continue;
            string[] checkAt = q["check_at"] is JsonArray ca ? [.. ca.Select(c => (string)c!)] : ["assignment"];
            var block = (string?)q["mode"] == "block" && checkAt.All(c => c == "signing"); // F505: the validator refused any other block
            var row = new QualificationRequirement
            {
                Id = Ids.New(), SubjectKind = kind!, SubjectId = subjectId, SubjectCode = subjectCode, QualificationTypeId = type.Id,
                RoleCode = (string?)q["role_code"], CheckAt = checkAt, Enforcement = block ? "block" : "warn", SlotCode = slotCode, AnyOfGroup = group,
                EnforcementReason = block ? $"Pack {packCode} requirement {(string?)q["code"]} (signing slot)" : null,
                PackProvisioned = true, // Run 14 R7 (FX14-5, M252): the durable pack-provisioned flag (immutable once written)
            };
            db.Add(row);
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync(new AuditEntry(QualificationRequirementPackEvents.Provisioned, "qualification_requirement", row.Id, null,
                new
                {
                    pack = packCode, code = (string?)q["code"], subject_kind = kind, subject_id = subjectId, subject_code = subjectCode, qualification_type = type.Name,
                    check_at = checkAt, enforcement = row.Enforcement, slot = slotCode, any_of_group = group,
                }, null, SiteId: siteId), ct);
        }
    }
}
