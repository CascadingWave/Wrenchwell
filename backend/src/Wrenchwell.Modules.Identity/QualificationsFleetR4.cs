using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Identity.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Identity;

/// <summary>
/// Run 13 R4 (FLT-44, FLT-45, FLT-47; Functional Spec Fleet R4 sections 3, 4; Addendum FL6, FL20): the basis schema of a qualification type
/// (pack data, app.qualification_type.basis_schema, M219) is checked at every save for PRESENCE only, never adequacy: a basis chosen from the
/// schema's list, every attestation of the schema ticked, the assessor named, the evidence document attached. The first missing item answers 422
/// qualification_basis_incomplete naming it, before anything is written. Generic: no pack or type code is named here.
/// </summary>
public static class QualificationBasisSchema
{
    /// <summary>The refusal of a save against the type's schema (null: the type has no schema, or the save is complete).</summary>
    public static CodedException? Check(string? schemaJson, JsonElement? basis, IReadOnlyList<AttestationTick>? ticks, Guid? assessorUserId, bool hasEvidence)
    {
        if (string.IsNullOrWhiteSpace(schemaJson) || JsonNode.Parse(schemaJson) is not JsonObject schema) return null;
        var values = new Dictionary<string, string?>(StringComparer.Ordinal);
        if (basis is { ValueKind: JsonValueKind.Object } b)
        {
            foreach (var p in b.EnumerateObject()) values[p.Name] = p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString() : p.Value.ValueKind is JsonValueKind.Null ? null : p.Value.GetRawText();
        }

        var basisField = (string?)schema["basis_field"] ?? "basis";
        var chosen = values.GetValueOrDefault(basisField)?.Trim();
        var choices = (schema["basis_choices"] as JsonArray ?? []).Select(c => (string?)c).OfType<string>().ToList();
        if (string.IsNullOrEmpty(chosen) || (choices.Count > 0 && !choices.Contains(chosen, StringComparer.Ordinal)))
            return Refuse(IdentityFleetR4Codes.ChooseBasis, basisField);
        foreach (var a in (schema["attestations"] as JsonArray ?? []).OfType<JsonObject>())
        {
            var code = (string?)a["code"];
            if (code is null) continue;
            if (!(ticks ?? []).Any(t => string.Equals(t?.Code?.Trim(), code, StringComparison.Ordinal) && t?.Ticked == true))
                return Refuse(IdentityFleetR4Codes.Tick((string?)a["text"] ?? code), code);
        }

        if ((bool?)schema["assessor_required"] == true && string.IsNullOrWhiteSpace(values.GetValueOrDefault("assessor_name")) && assessorUserId is null)
            return Refuse(IdentityFleetR4Codes.NameAssessor, "assessor_name");
        if ((bool?)schema["evidence_required"] == true && !hasEvidence) return Refuse(IdentityFleetR4Codes.AttachEvidence, "file");
        return null;
    }

    private static CodedException Refuse(string message, string item) =>
        new(422, IdentityFleetR4Codes.BasisIncomplete, message, new Dictionary<string, object?> { ["item"] = item });
}

public sealed partial class QualificationService
{
    /// <summary>Run 13 R4 (FLT-44, FLT-45): the schema check of a save (an existing evidence file counts on an edit).</summary>
    private static void CheckBasisSchema(SaveQualification req, QualificationType type, bool hasEvidence)
    {
        if (QualificationBasisSchema.Check(type.BasisSchema, req.Basis, req.Attestations, req.AssessorUserId, hasEvidence) is { } refusal) throw refusal;
    }

    /// <summary>
    /// Run 13 R4 (FLT-47 design): a correction that moves the ended date of a qualification earlier is refused 409 retention_period_shortened
    /// when a retention stamp is already written for a record linked to it (link kind qualification): a written stamp never shortens.
    /// </summary>
    private async Task EnsureEndedNotShortenedAsync(Qualification q, DateOnly? newEndedOn, CancellationToken ct)
    {
        if (q.EndedOn is not { } was || (newEndedOn is { } now && now >= was)) return;
        var linked = await db.Set<PackRecordLink>().AsNoTracking()
            .Where(l => l.TargetId == q.Id && l.LinkKind == Run13FleetR4Values.LinkQualification && l.EndedAt == null).Select(l => l.PackRecordId).ToListAsync(ct);
        if (linked.Count == 0) return;
        if (await db.Set<RetentionStamp>().AsNoTracking().AnyAsync(s => linked.Contains(s.RecordId), ct))
            throw new CodedException(409, IdentityFleetR4Codes.RetentionPeriodShortened,
                "A retention date is already written from this ended date. A correction cannot make the evidence leave earlier.");
    }
}

/// <summary>
/// Run 13 R4 (FLT-47-AC2; FL6): the deactivation of a user ends, in the same transaction, each current qualification of a type flagged
/// ends_on_deactivation: ended_on is the organization's business date, one identity.qualification.ended_by_deactivation per row. A
/// reactivation never clears an ended date. Generic over the type flag.
/// </summary>
public static class DeactivationEndsQualifications
{
    public sealed record Ended(Guid QualificationId, string TypeName, DateOnly EndedOn);

    public static async Task<IReadOnlyList<Ended>> EndAsync(AppDbContext db, IAuditWriter audit, Guid userId, DateOnly today, Guid actorId, string reason, CancellationToken ct)
    {
        // the types first, then the qualifications TRACKED (a join with a no-tracking source would make the whole query no-tracking)
        var types = await db.Set<QualificationType>().AsNoTracking().Where(t => t.EndsOnDeactivation).ToDictionaryAsync(t => t.Id, t => t.Name, ct);
        var ids = types.Keys.ToList();
        var rows = (await db.Set<Qualification>().AsTracking()
                .Where(q => q.UserId == userId && ids.Contains(q.QualificationTypeId) && QualificationStatus.NotTerminal.Contains(q.Status) && q.EndedOn == null).ToListAsync(ct))
            .Select(q => new { Q = q, Name = types[q.QualificationTypeId] }).ToList();
        if (rows.Count == 0) return [];
        foreach (var r in rows) r.Q.EndedOn = today;
        await db.SaveChangesAsync(ct);
        var ended = new List<Ended>();
        foreach (var r in rows)
        {
            await audit.WriteAsync(new AuditEntry(IdentityFleetR4Events.EndedByDeactivation, "qualification", r.Q.Id, new { ended_on = (DateOnly?)null },
                new { qualification_id = r.Q.Id, user_id = userId, qualification_type = r.Name, ended_on = today, deactivated_by = actorId }, reason), ct);
            ended.Add(new Ended(r.Q.Id, r.Name, today));
        }

        return ended;
    }
}
