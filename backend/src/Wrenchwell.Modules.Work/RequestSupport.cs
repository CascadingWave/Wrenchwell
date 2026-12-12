using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Work;

/// <summary>Secrets of the requests module: random URL-safe tokens and their SHA-256 (only the hash is ever stored, F21 and F25).</summary>
public static class RequestTokens
{
    /// <summary>192-bit link token (spec 5.1): 32 base64url characters.</summary>
    public const int LinkTokenBytes = 24;

    /// <summary>256-bit single-use confirmation token (F25).</summary>
    public const int ConfirmTokenBytes = 32;

    /// <summary>128-bit status token (spec 4.3).</summary>
    public const int StatusTokenBytes = 16;

    public static string New(int bytes) => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(bytes));

    public static byte[] Hash(string token) => SHA256.HashData(Encoding.UTF8.GetBytes(token));

    /// <summary>
    /// The only form of a contact email in an audit payload (spec 4.5): the first 12 lower-case hex digits of HMAC-SHA256 keyed
    /// with the organization's identifier hash key, over the trimmed, lower-cased email. Run 7 CO-R7-15 CSE-26a: the earlier
    /// unsalted SHA-256 prefix of a guessable value was a lookup table; rows written in that form are kept (append-only audit).
    /// </summary>
    public static string EmailHashPrefix(string email, byte[] key)
    {
        ArgumentNullException.ThrowIfNull(email);
        ArgumentNullException.ThrowIfNull(key);
        return Convert.ToHexStringLower(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(email.Trim().ToLowerInvariant())))[..HashPrefixLength];
    }

    private const int HashPrefixLength = 12;
}

/// <summary>
/// Run 7 CO-R7-15 CSE-26a: the current organization's identifier hash key (platform.organization.identifier_hash_key), read
/// only through the SECURITY DEFINER function platform.org_identifier_hash_key(), which answers the key of app.org_id and
/// nothing else (the application role cannot read the column). Never logged, never returned by an API.
/// </summary>
internal static class OrgIdentifierHashKey
{
    public static async Task<byte[]> CurrentAsync(AppDbContext db, CancellationToken ct)
    {
        _ = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var key = await db.Database.SqlQueryRaw<byte[]>("SELECT platform.org_identifier_hash_key() AS \"Value\"").SingleAsync(ct);
        return key is { Length: > 0 } ? key : throw new InvalidOperationException("The organization has no identifier hash key.");
    }
}

/// <summary>Location helpers over the closure table: site of a location, subtree membership and labels below the site.</summary>
internal sealed class RequestLocations(AppDbContext db)
{
    public sealed record Info(Guid Id, Guid SiteId, string SiteName, string Label, bool Active, bool IsSite);

    /// <summary>Label = the path of names below the site root ("Room 1", "Hall / Room 1"); a site node is labelled with its own name.</summary>
    public async Task<Dictionary<Guid, Info>> InfoAsync(IEnumerable<Guid> locationIds, CancellationToken ct)
    {
        var ids = locationIds.Distinct().ToList();
        if (ids.Count == 0) return [];
        var rows = await (from c in db.Set<LocationClosure>().AsNoTracking()
                          join n in db.Set<LocationNode>().AsNoTracking() on c.AncestorId equals n.Id
                          where ids.Contains(c.DescendantId)
                          select new { c.DescendantId, c.Depth, n.Id, n.Name, n.IsRoot, n.Status }).ToListAsync(ct);
        var result = new Dictionary<Guid, Info>();
        foreach (var g in rows.GroupBy(r => r.DescendantId))
        {
            var chain = g.OrderByDescending(r => r.Depth).ToList(); // root first
            var root = chain.FirstOrDefault(r => r.IsRoot) ?? chain[0];
            var below = chain.Where(r => !r.IsRoot).Select(r => r.Name).ToList();
            var self = chain[^1];
            result[g.Key] = new Info(g.Key, root.Id, root.Name, below.Count == 0 ? root.Name : string.Join(" / ", below), chain.All(r => r.Status == "active"), self.IsRoot);
        }

        return result;
    }

    public async Task<Info?> OneAsync(Guid locationId, CancellationToken ct) => (await InfoAsync([locationId], ct)).GetValueOrDefault(locationId);

    public Task<bool> InSubtreeAsync(Guid ancestorId, Guid locationId, CancellationToken ct) =>
        db.Set<LocationClosure>().AsNoTracking().AnyAsync(c => c.AncestorId == ancestorId && c.DescendantId == locationId, ct);

    /// <summary>The active, non-site locations of a subtree (the root of the subtree included unless it is a site).</summary>
    public async Task<List<Info>> SubtreeAsync(Guid ancestorId, CancellationToken ct)
    {
        var ids = await db.Set<LocationClosure>().AsNoTracking().Where(c => c.AncestorId == ancestorId).Select(c => c.DescendantId).ToListAsync(ct);
        var info = await InfoAsync(ids, ct);
        return [.. info.Values.Where(i => i.Active && !i.IsSite).OrderBy(i => i.Label, StringComparer.OrdinalIgnoreCase)];
    }
}

/// <summary>Shared rules of request writes: the reference code, the status history row and the field checks of spec 4.1 and 4.3.</summary>
internal static class RequestRules
{
    public const int DescriptionMax = 2000;
    public const int ContactNameMax = 100;
    public const int ContactEmailMax = 254;
    public const int ContactPhoneMax = 40;
    public static readonly string[] Urgencies = ["low", "normal", "urgent"];

    public static async Task<string> NewReferenceCodeAsync(AppDbContext db, CancellationToken ct)
    {
        while (true)
        {
            var code = RequestReferenceCodes.Generate();
            if (!await db.Set<WorkRequest>().AnyAsync(r => r.ReferenceCode == code, ct)) return code;
        }
    }

    public static RequestStatusHistory History(Guid requestId, string? from, string to, string transition, string actorKind, Guid? actorUserId, string? reason, DateTimeOffset at) =>
        new()
        {
            Id = Ids.New(), RequestId = requestId, FromStatus = from, ToStatus = to, Transition = transition, ActorKind = actorKind, ActorUserId = actorUserId,
            Reason = reason, OccurredAt = at, RecordedAt = at,
        };

    public static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    /// <summary>Description and urgency (spec 4.1): required, 1 to 2000 characters, plain text; low, normal or urgent (default normal).</summary>
    public static (string? Description, string Urgency) CheckWhat(string? description, string? urgency, Dictionary<string, string[]> errors)
    {
        var d = Clean(description);
        if (d is null) errors["description"] = ["Describe the problem."];
        else if (d.Length > DescriptionMax) errors["description"] = [$"Keep the description to {DescriptionMax} characters."];
        var u = Clean(urgency) ?? "normal";
        if (!Urgencies.Contains(u, StringComparer.Ordinal)) errors["suggestedUrgency"] = ["Choose low, normal or urgent."];
        return (d, u);
    }

    public static bool IsEmail(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > ContactEmailMax) return false;
        return System.Net.Mail.MailAddress.TryCreate(value.Trim(), out var a) && a.Address == value.Trim() && value.Contains('.', StringComparison.Ordinal);
    }

    public static string NormalizeTag(string tag) => System.Text.RegularExpressions.Regex.Replace(tag.Trim(), @"\s+", " ").ToLowerInvariant();
}
