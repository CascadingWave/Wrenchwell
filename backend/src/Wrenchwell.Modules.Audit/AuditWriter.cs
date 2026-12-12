using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Audit;

/// <summary>
/// Append-only audit writer with the per-organization SHA-256 hash chain (PDM section 6, A7):
/// lock audit_chain_head FOR UPDATE, row_hash = SHA-256(prev_hash || RFC 8785 JSON of the row without the hashes),
/// insert in the caller's transaction. tg_audit_chain_check refuses an event that does not continue the head.
/// </summary>
public sealed class AuditWriter(AppDbContext db, IActorContext actor, IClock clock) : IAuditWriter
{
    // R6f finding 9 (D84): whole name segments (snake_case or camelCase), never substrings, so assets_keeping_class is kept.
    // R6g item 8 (D87): a secret word in ANY segment redacts (secret_key, token_value, access_token_plain, passwordNew), unless
    // the last segment marks metadata about the secret (password_set_at, token_expires_at, password_history_depth)
    private static readonly HashSet<string> SecretWords = new(StringComparer.Ordinal)
    {
        "password", "passwords", "passwd", "passphrase", "secret", "secrets", "token", "tokens", "pin", "pins", "verifier", "verifiers", "otp", "totp",
        "credential", "credentials",
    };

    // a last segment that describes the secret rather than holding it; "endpoint" keeps an identity provider's token_endpoint address
    private static readonly HashSet<string> MetadataSuffixes = new(StringComparer.Ordinal)
    {
        "at", "on", "date", "time", "length", "count", "days", "minutes", "hours", "seconds", "depth", "required", "enabled", "changed", "policy", "ttl",
        "expires", "expiry", "history", "endpoint",
    };

    // key material: secret when another segment gives it a secret context (key_hash, api_key, private_key, recovery_code_hashes)
    private static readonly HashSet<string> KeyMaterial = new(StringComparer.Ordinal) { "key", "keys", "hash", "hashes", "enc", "encrypted", "code", "codes" };

    private static readonly HashSet<string> KeyContext = new(StringComparer.Ordinal)
    {
        "key", "recovery", "private", "signing", "api", "access", "secret", "password", "token", "pin",
        // Run 9 R7 (PEN-49, D24): the protected download request names a raw key in base64 (keyB64, key_b64)
        "b64", "base64",
    };

    /// <summary>
    /// Whether a member name names secret material: any segment is a secret word, or a key, hash, encrypted value or code
    /// segment has a secret context in another segment; unless the last segment marks metadata about the secret.
    /// </summary>
    public static bool IsSecretName(string name)
    {
        var parts = Segments(name);
        if (parts.Count == 0) return false;
        if (parts.Count > 1 && MetadataSuffixes.Contains(parts[^1])) return false;
        if (parts.Any(SecretWords.Contains)) return true;
        for (var i = 0; i < parts.Count; i++)
        {
            if (!KeyMaterial.Contains(parts[i])) continue;
            for (var j = 0; j < parts.Count; j++)
            {
                if (j != i && KeyContext.Contains(parts[j])) return true;
            }
        }

        return false;
    }

    private static List<string> Segments(string name)
    {
        var parts = new List<string>();
        var sb = new StringBuilder();
        for (var i = 0; i < name.Length; i++)
        {
            var c = name[i];
            var boundary = c is '_' or '-' or '.' or ' ';
            var camel = char.IsUpper(c) && i > 0 && (char.IsLower(name[i - 1]) || (i + 1 < name.Length && char.IsLower(name[i + 1]) && char.IsUpper(name[i - 1])));
            if ((boundary || camel) && sb.Length > 0)
            {
                parts.Add(sb.ToString());
                sb.Clear();
            }

            if (!boundary) sb.Append(char.ToLowerInvariant(c));
        }

        if (sb.Length > 0) parts.Add(sb.ToString());
        return parts;
    }

    public async Task<AuditRef> WriteAsync(AuditEntry entry, CancellationToken ct = default)
    {
        var orgId = db.ScopeOrgId ?? throw new TenantContextRequiredException();

        var head = await db.Set<AuditChainHead>()
            .FromSqlInterpolated($"SELECT * FROM audit.audit_chain_head WHERE org_id = {orgId} FOR UPDATE")
            .AsNoTracking()
            .SingleOrDefaultAsync(ct);
        if (head is null)
        {
            // the chain head is normally created at provisioning; a missing head starts the chain here
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"INSERT INTO audit.audit_chain_head (org_id, last_seq, last_hash) VALUES ({orgId}, 0, {new byte[32]}) ON CONFLICT DO NOTHING", ct);
            head = await db.Set<AuditChainHead>()
                .FromSqlInterpolated($"SELECT * FROM audit.audit_chain_head WHERE org_id = {orgId} FOR UPDATE")
                .AsNoTracking()
                .SingleAsync(ct);
        }

        var ev = new AuditEvent
        {
            OrgId = orgId,
            Id = Ids.New(),
            Seq = head.LastSeq + 1,
            SiteId = entry.SiteId,
            ActorId = actor.ActorKind == ActorKind.Contact ? null : actor.ActorId, // SF-20 (F46): a contact action has no actor id
            ActorKind = ActorKinds.ToDb(actor.ActorKind),
            ActorName = Truncate(actor.ActorName, 200),
            ActorRoleSnapshot = await RoleSnapshotAsync(ct),
            OccurredAt = clock.UtcNow,
            Action = entry.Action,
            EntityType = entry.EntityType,
            EntityId = entry.EntityId,
            FieldName = entry.FieldName,
            OldValue = ToJson(entry.OldValue),
            NewValue = ToJson(entry.NewValue),
            Reason = string.IsNullOrWhiteSpace(entry.Reason) ? null : entry.Reason,
            RequestId = actor.RequestId,
            ClientOperationKey = actor.ClientOperationKey, // PLT-22 AC8
            // Run 8 MR8-06 (G3, DE4): the request-context headers land on every audit row of the request; recorded_at
            // (OccurredAt) stays the server clock. A malformed header was ignored upstream and is noted in the payload.
            ClientTime = actor is ActorContext { ClientTime: { } clientTime } ? clientTime : null,
            DeviceId = actor is ActorContext { ClientDeviceId: { } deviceId } ? deviceId : null,
            ClientClockOffsetMs = actor is ActorContext { ClientClockOffsetMs: { } offset } ? offset : null,
            SessionId = actor.SessionId,
            SourceAddress = actor.SourceAddress,
            Source = actor.Source,
            PrevHash = head.LastHash,
            SigSignerId = entry.Signature?.SignerId,
            SigMeaning = entry.Signature is { } sig ? Truncate(sig.Meaning, 200) : null,
            SigTime = entry.Signature?.SignedAt,
            SigRecordVersionHash = entry.Signature?.RecordVersionHash,
        };
        // Run 8 R8-08: a malformed request-context header is noted in the payload; the invalid values were never stored
        if (actor is ActorContext { ClientContextInvalid: true }) ev.NewValue = NoteClientContextInvalid(ev.NewValue);
        ev.RowHash = ComputeRowHash(ev);
        db.Add(ev);
        await db.SaveChangesAsync(ct);
        return new AuditRef(ev.Id, ev.OccurredAt, ev.Seq);
    }

    /// <summary>Names of the roles the acting user holds now ("role at the time"); null for non-user actors.</summary>
    private async Task<string?> RoleSnapshotAsync(CancellationToken ct)
    {
        // PLT-20: a service account's "role" is the scope of the key it used
        if (actor is ActorContext { ActorKind: ActorKind.ServiceAccount, CredentialScopes: { } scopes })
        {
            return Truncate("Service account; key scope: " + string.Join(", ", scopes.Order(StringComparer.Ordinal)), 500);
        }

        if (actor.ActorKind != ActorKind.User) return null;
        var now = clock.UtcNow;
        var names = await (from ra in db.Set<RoleAssignment>()
                           join r in db.Set<Role>() on ra.RoleId equals r.Id
                           where ra.UserId == actor.ActorId && ra.EffectiveFrom <= now && (ra.EffectiveTo == null || ra.EffectiveTo > now)
                           select r.Name).Distinct().OrderBy(n => n).ToListAsync(ct);
        var roles = names.Count == 0 ? null : string.Join(", ", names);
        // PLT-17 AC1: an action allowed only through a delegation is recorded as performed by the delegate on behalf of the approver
        if (actor.OnBehalfOfName is { } delegator) roles = (roles is null ? string.Empty : roles + "; ") + $"delegate on behalf of {delegator}";
        return roles is null ? null : Truncate(roles, 500);
    }

    /// <summary>The canonical member set hashed for a row (every column except prev_hash and row_hash).</summary>
    public static IReadOnlyDictionary<string, object?> CanonicalMembers(AuditEvent e)
    {
        return new Dictionary<string, object?>
        {
            ["org_id"] = e.OrgId.ToString("D"),
            ["id"] = e.Id.ToString("D"),
            ["seq"] = e.Seq,
            ["site_id"] = e.SiteId?.ToString("D"),
            ["actor_id"] = e.ActorId?.ToString("D"), // F46: null only for a contact action; earlier rows hash exactly as before
            ["actor_kind"] = e.ActorKind,
            ["actor_name"] = e.ActorName,
            ["actor_role_snapshot"] = e.ActorRoleSnapshot,
            ["occurred_at"] = Ts(e.OccurredAt),
            ["client_time"] = e.ClientTime is { } ct ? Ts(ct) : null,
            ["device_id"] = e.DeviceId,
            ["client_clock_offset_ms"] = e.ClientClockOffsetMs,
            ["synced_at"] = e.SyncedAt is { } s ? Ts(s) : null,
            ["action"] = e.Action,
            ["entity_type"] = e.EntityType,
            ["entity_id"] = e.EntityId.ToString("D"),
            ["field_name"] = e.FieldName,
            ["old_value"] = e.OldValue is null ? null : JsonNode.Parse(e.OldValue),
            ["new_value"] = e.NewValue is null ? null : JsonNode.Parse(e.NewValue),
            ["reason"] = e.Reason,
            ["request_id"] = e.RequestId.ToString("D"),
            ["client_operation_key"] = e.ClientOperationKey,
            ["session_id"] = e.SessionId?.ToString("D"),
            ["source_address"] = e.SourceAddress?.ToString(),
            ["source"] = e.Source,
            ["ai_origin"] = e.AiOrigin,
            ["ai_model"] = e.AiModel,
            ["ai_model_version"] = e.AiModelVersion,
            ["ai_suggestion_ref"] = e.AiSuggestionRef,
            ["ai_approved_by"] = e.AiApprovedBy?.ToString("D"),
            ["ai_approved_at"] = e.AiApprovedAt is { } a ? Ts(a) : null,
            ["sig_signer_id"] = e.SigSignerId?.ToString("D"),
            ["sig_meaning"] = e.SigMeaning,
            ["sig_time"] = e.SigTime is { } st ? Ts(st) : null,
            ["sig_record_version_hash"] = e.SigRecordVersionHash is null ? null : Convert.ToBase64String(e.SigRecordVersionHash),
        };
    }

    public static byte[] ComputeRowHash(AuditEvent e)
    {
        var canonical = Encoding.UTF8.GetBytes(CanonicalJson.Serialize(CanonicalMembers(e)));
        var buffer = new byte[e.PrevHash.Length + canonical.Length];
        e.PrevHash.CopyTo(buffer, 0);
        canonical.CopyTo(buffer, e.PrevHash.Length);
        return SHA256.HashData(buffer);
    }

    private static string Ts(DateTimeOffset t) => t.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'", CultureInfo.InvariantCulture);

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max];

    /// <summary>Serializes old/new values, dropping secret-looking members (A7: secrets redacted).</summary>
    /// <summary>Run 8 R8-08: merges the marker into the payload object (or makes one) without touching other members.</summary>
    internal static string NoteClientContextInvalid(string? newValue)
    {
        var node = newValue is null ? new JsonObject() : JsonNode.Parse(newValue) as JsonObject ?? new JsonObject { ["value"] = JsonNode.Parse(newValue) };
        node["client_context_invalid"] = true;
        return node.ToJsonString();
    }

    public static string? ToJson(object? value)
    {
        if (value is null) return null;
        var node = JsonSerializer.SerializeToNode(value, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower });
        Redact(node);
        return node?.ToJsonString();
    }

    private static void Redact(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach (var name in obj.Select(p => p.Key).ToList())
                {
                    if (IsSecretName(name)) obj[name] = "[redacted]";
                    else Redact(obj[name]);
                }

                break;
            case JsonArray arr:
                foreach (var item in arr) Redact(item);
                break;
        }
    }
}
