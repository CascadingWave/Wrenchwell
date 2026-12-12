using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Reporting.Contracts;
using Wrenchwell.SharedKernel;
using V = Wrenchwell.Data.Entities.Run6ReportingValues;

namespace Wrenchwell.Modules.Reporting;

/// <summary>
/// The six event types of the feed (A9) and the source permission a subscribing service account must hold for each: the account
/// sees an event only when it could read the record it is about (re-checked when the event is written and again when it is pulled).
/// </summary>
public static class WebhookEventTypes
{
    public static readonly IReadOnlyList<WebhookEventTypeView> All =
    [
        new(V.EventWorkOrderClosed, "Work order closed", Areas.WorkOrders + "." + Actions.View),
        new(V.EventRequestCreated, "Request created", Areas.Requests + "." + Actions.View),
        new(V.EventPmOverdue, "PM overdue", Areas.Scheduling + "." + Actions.View),
        new(V.EventKpiAlert, "KPI alert", Areas.Reports + "." + Actions.View),
        new(V.EventWorkOrderCreated, "Work order created", Areas.WorkOrders + "." + Actions.View),
        new(V.EventWorkOrderStatusChanged, "Work order status changed", Areas.WorkOrders + "." + Actions.View),
    ];

    public static string? SourceOf(string type) => All.FirstOrDefault(t => t.Code == type)?.SourcePermission;
}

/// <summary>
/// Signing of the event outbox (digest R4.6 P 7): the secret is "whsec_" + base32 of 32 random bytes, shown once and stored only as
/// Data Protection ciphertext (HMAC needs the secret, so it is never hashed). A payload is canonical JSON (keys sorted, no whitespace);
/// payloadSha256 is the hex SHA-256 of its UTF-8 bytes; v1 is the hex HMAC-SHA256 over "t.payloadSha256.seq" keyed by the UTF-8 bytes
/// of the secret.
/// </summary>
public static class WebhookSigning
{
    public const string SecretPrefix = "whsec_";
    private const string Purpose = "Wrenchwell.Reporting.WebhookSecret.v1";
    private const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

    public static IDataProtector Protector(IDataProtectionProvider provider) => provider.CreateProtector(Purpose);

    public static string NewSecret() => SecretPrefix + Base32(RandomNumberGenerator.GetBytes(32));

    public static string Last4(string secret) => secret[^4..];

    public static string Canonical(JsonNode? node) => Sorted(node)?.ToJsonString() ?? "null";

    public static string Sha256Hex(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

    public static string V1(string secret, long t, string payloadSha256, long seq) =>
        Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes($"{t}.{payloadSha256}.{seq}"))).ToLowerInvariant();

    public static string Stored(long t, string v1) => $"t={t},v1={v1}";

    private static JsonNode? Sorted(JsonNode? node) => node switch
    {
        JsonObject o => new JsonObject(o.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => KeyValuePair.Create(p.Key, Sorted(p.Value)))),
        JsonArray a => new JsonArray([.. a.Select(Sorted)]),
        null => null,
        _ => JsonNode.Parse(node.ToJsonString()),
    };

    private static string Base32(byte[] data)
    {
        var sb = new StringBuilder((data.Length * 8 + 4) / 5);
        int buffer = 0, bits = 0;
        foreach (var b in data)
        {
            buffer = (buffer << 8) | b;
            bits += 8;
            while (bits >= 5)
            {
                sb.Append(Alphabet[(buffer >> (bits - 5)) & 31]);
                bits -= 5;
            }
        }

        if (bits > 0) sb.Append(Alphabet[(buffer << (5 - bits)) & 31]);
        return sb.ToString();
    }
}

/// <summary>
/// Webhook subscriptions (PLT-30, D17, C-09; digest R4.6 E-05 to E-15). Creating one needs reports.administer AND
/// service_accounts.administer (C-09: the route requires the first, this service the second); managing one is human-only (a key is
/// refused person_only). The subscribing service account must be active, hold reports.view and the source permission of every chosen
/// type. The target URL is optional, https only, stored for the consumer's own tooling and NEVER called (no outbound HTTP, RS6). The
/// secret is shown once (create, rotate) and stored only as Data Protection ciphertext; revoke destroys it. Events start at the
/// subscription: its cursor begins at the organization's current audit position, so nothing that happened before is emitted.
/// </summary>
public sealed class WebhookService(
    AppDbContext db, IAuditWriter audit, IClock clock, RuleLookup rules, ActorContext actor, IAccessEvaluator access, IDataProtectionProvider protection,
    IWebhookPushDispatcher push)
{
    private const string EntityType = "webhook_subscription";

    public IReadOnlyList<WebhookEventTypeView> EventTypes() => WebhookEventTypes.All;

    public async Task<IReadOnlyList<WebhookSubscriptionView>> ListAsync(string? state, CancellationToken ct = default)
    {
        RequirePerson();
        var q = db.Set<WebhookSubscription>().AsNoTracking();
        if (!string.IsNullOrWhiteSpace(state)) q = q.Where(s => s.State == state);
        var rows = await q.OrderBy(s => s.Name).ThenBy(s => s.Id).ToListAsync(ct);
        var views = new List<WebhookSubscriptionView>(rows.Count);
        foreach (var s in rows) views.Add(await ViewAsync(s, ct));
        return views;
    }

    public async Task<WebhookSubscriptionView> GetAsync(Guid id, CancellationToken ct = default)
    {
        RequirePerson();
        return await ViewAsync(await db.Set<WebhookSubscription>().AsNoTracking().SingleOrDefaultAsync(s => s.Id == id, ct) ?? throw new NotFoundException("Webhook subscription"), ct);
    }

    public async Task<WebhookSecretShown> CreateAsync(WebhookSubscribeBody body, CancellationToken ct = default)
    {
        await RequireAdministerAsync(ct);
        var orgId = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var name = body.Name?.Trim() ?? string.Empty;
        if (name.Length is 0 or > 120) throw new ValidationException("name", "Enter a name of 1 to 120 characters.");
        var types = NormalizeTypes(body.EventTypes);
        var account = body.ServiceAccountId is { } accountId ? await db.Set<ServiceAccount>().AsNoTracking().SingleOrDefaultAsync(a => a.Id == accountId, ct) : null;
        if (account is null) throw new ValidationException("serviceAccountId", "Choose a service account.");
        EnsureEligible(account, types);
        var sites = await NormalizeSitesAsync(body.SiteIds, ct);
        var url = TargetUrl(body.TargetUrl);
        var retry = await BoundedAsync(body.RetryLimit, WebhookRules.RetryLimit, 1, 20, "retryLimit", ct);
        var window = await BoundedAsync(body.ReplayWindowSeconds, WebhookRules.ReplayWindowSeconds, 1, 86400, "replayWindowSeconds", ct);
        var max = await rules.IntAsync(WebhookRules.Set, WebhookRules.MaxSubscriptions, ct);
        if (await db.Set<WebhookSubscription>().CountAsync(s => s.State != V.StateRevoked, ct) >= max)
        {
            throw new CodedException(409, WebhookErrors.LimitReached, $"This organization already has {max} webhook subscriptions. Revoke one first.");
        }

        var lowered = name.ToLowerInvariant();
        if (await db.Set<WebhookSubscription>().AnyAsync(s => s.State != V.StateRevoked && s.Name.ToLower() == lowered, ct))
        {
            throw new CodedException(409, WebhookErrors.NameTaken, "Another webhook subscription has this name.");
        }

        var secret = WebhookSigning.NewSecret();
        var s = new WebhookSubscription
        {
            OrgId = orgId, Id = Ids.New(), Name = name, ServiceAccountId = account.Id, EventTypes = [.. types], SiteIds = sites is null ? null : [.. sites], TargetUrl = url,
            SecretProtected = WebhookSigning.Protector(protection).Protect(Encoding.UTF8.GetBytes(secret)), SecretLast4 = WebhookSigning.Last4(secret), SecretVersion = 1,
            ReplayWindowSeconds = window, RetryLimit = retry, State = V.StateActive, CreatedAt = clock.UtcNow,
        };
        db.Add(s);
        // the feed starts here: the cursor's audit position is the organization's current one (nothing earlier is emitted)
        var position = await db.Set<AuditEvent>().MaxAsync(a => (long?)a.Seq, ct) ?? 0;
        db.Add(new WebhookCursor { OrgId = orgId, Id = Ids.New(), SubscriptionId = s.Id, AuditSeqEmitted = position });
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { ConstraintName: V.WebhookNameUnique })
        {
            throw new CodedException(409, WebhookErrors.NameTaken, "Another webhook subscription has this name.");
        }

        await audit.WriteAsync(new AuditEntry(ReportingEvents.WebhookSubscribed, EntityType, s.Id, null,
            new { s.Name, service_account_id = s.ServiceAccountId, event_types = types, site_ids = sites, target_host = HostOf(url), signing_version = s.SecretVersion }), ct); // CO-R7-18 AC4: a version number, not secret material (was secret_version, redacted by IsSecretName)
        return new WebhookSecretShown(s.Id, secret, s.SecretVersion, await ViewAsync(s, ct));
    }

    public async Task<WebhookSubscriptionView> EditAsync(Guid id, WebhookEditBody body, CancellationToken ct = default)
    {
        await RequireAdministerAsync(ct);
        var s = await ForChangeAsync(id, body.RowVersion, ct);
        var before = new { event_types = s.EventTypes, site_ids = s.SiteIds, target_host = HostOf(s.TargetUrl), retry_limit = s.RetryLimit, replay_window_seconds = s.ReplayWindowSeconds };
        if (body.EventTypes is not null)
        {
            var types = NormalizeTypes(body.EventTypes);
            var account = await db.Set<ServiceAccount>().AsNoTracking().SingleAsync(a => a.Id == s.ServiceAccountId, ct);
            EnsureEligible(account, types); // widening uses the create eligibility guard (and RequireAdministerAsync the create rights, CSE-R6-05)
            s.EventTypes = [.. types];
        }

        if (body.SiteIds is not null) s.SiteIds = (await NormalizeSitesAsync(body.SiteIds, ct)) is { } sites ? [.. sites] : null;
        if (body.TargetUrl is not null) s.TargetUrl = TargetUrl(body.TargetUrl);
        if (body.RetryLimit is not null) s.RetryLimit = await BoundedAsync(body.RetryLimit, WebhookRules.RetryLimit, 1, 20, "retryLimit", ct);
        if (body.ReplayWindowSeconds is not null) s.ReplayWindowSeconds = await BoundedAsync(body.ReplayWindowSeconds, WebhookRules.ReplayWindowSeconds, 1, 86400, "replayWindowSeconds", ct);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(ReportingEvents.WebhookEdited, EntityType, s.Id, before,
            new { event_types = s.EventTypes, site_ids = s.SiteIds, target_host = HostOf(s.TargetUrl), retry_limit = s.RetryLimit, replay_window_seconds = s.ReplayWindowSeconds }), ct);
        return await ViewAsync(s, ct);
    }

    public async Task<WebhookSubscriptionView> PauseAsync(Guid id, WebhookReasonBody body, CancellationToken ct = default)
    {
        await RequireAdministerAsync(ct);
        var reason = Reason(body.Reason);
        var s = await ForChangeAsync(id, body.RowVersion, ct);
        if (s.State != V.StateActive) throw new CodedException(409, WebhookErrors.StateInvalid, "Only an active subscription can be paused.");
        s.State = V.StatePaused;
        s.PausedReason = reason;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(ReportingEvents.WebhookPaused, EntityType, s.Id, new { state = V.StateActive }, new { state = s.State }, reason), ct);
        return await ViewAsync(s, ct);
    }

    /// <summary>Resume: events that happened while paused are not backfilled (the emit job moved the cursor past them).</summary>
    public async Task<WebhookSubscriptionView> ResumeAsync(Guid id, WebhookReasonBody body, CancellationToken ct = default)
    {
        await RequireAdministerAsync(ct);
        var reason = Reason(body.Reason);
        var s = await ForChangeAsync(id, body.RowVersion, ct);
        if (s.State != V.StatePaused) throw new CodedException(409, WebhookErrors.StateInvalid, "Only a paused subscription can be resumed.");
        s.State = V.StateActive;
        s.PausedReason = null;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(ReportingEvents.WebhookResumed, EntityType, s.Id, new { state = V.StatePaused }, new { state = s.State }, reason), ct);
        return await ViewAsync(s, ct);
    }

    public async Task<WebhookSecretShown> RotateAsync(Guid id, WebhookRotateBody body, CancellationToken ct = default)
    {
        await RequireAdministerAsync(ct);
        var s = await ForChangeAsync(id, body.RowVersion, ct);
        var secret = WebhookSigning.NewSecret();
        var before = s.SecretVersion;
        s.SecretProtected = WebhookSigning.Protector(protection).Protect(Encoding.UTF8.GetBytes(secret));
        s.SecretLast4 = WebhookSigning.Last4(secret);
        s.SecretVersion = before + 1;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(ReportingEvents.WebhookRotated, EntityType, s.Id, new { signing_version = before }, new { signing_version = s.SecretVersion }), ct); // CO-R7-18 AC4 (was secret_version, redacted)
        return new WebhookSecretShown(s.Id, secret, s.SecretVersion, await ViewAsync(s, ct));
    }

    /// <summary>Revoke is final: the protected secret is destroyed, the subscription serves nothing more (409 webhook_subscription_revoked).</summary>
    public async Task<WebhookSubscriptionView> RevokeAsync(Guid id, WebhookReasonBody body, CancellationToken ct = default)
    {
        await RequireAdministerAsync(ct);
        var reason = Reason(body.Reason);
        var s = await ForChangeAsync(id, body.RowVersion, ct);
        var before = s.State;
        s.State = V.StateRevoked;
        s.PausedReason = null;
        s.SecretProtected = null;
        s.RevokedAt = clock.UtcNow;
        s.RevokedBy = actor.ActorId;
        s.RevokeReason = reason;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(ReportingEvents.WebhookRevoked, EntityType, s.Id, new { state = before }, new { state = s.State, reason }, reason), ct);
        return await ViewAsync(s, ct);
    }

    public async Task<IReadOnlyList<WebhookDeliveryView>> DeliveriesAsync(Guid id, DateTimeOffset? from, DateTimeOffset? to, string? outcome, CancellationToken ct = default)
    {
        RequirePerson();
        if (from is { } f && to is { } t && t < f) throw new CodedException(422, WebhookErrors.RangeInvalid, "The end of the range is before its start.");
        if (!await db.Set<WebhookSubscription>().AnyAsync(s => s.Id == id, ct)) throw new NotFoundException("Webhook subscription");
        var q = db.Set<WebhookDeliveryLog>().AsNoTracking().Where(l => l.SubscriptionId == id);
        if (from is { } a) q = q.Where(l => l.At >= a);
        if (to is { } b) q = q.Where(l => l.At <= b);
        if (!string.IsNullOrWhiteSpace(outcome)) q = q.Where(l => l.Outcome == outcome);
        return await q.OrderByDescending(l => l.At).ThenByDescending(l => l.Id).Take(500)
            .Select(l => new WebhookDeliveryView(l.Id, l.Outcome, l.EventSeq, l.FromSeq, l.ToSeq, l.EventCount, l.At, l.Reason)).ToListAsync(ct);
    }

    // ------------------------------------------------------------------ helpers

    private void RequirePerson()
    {
        if (actor.ActorKind != ActorKind.User) throw new CodedException(403, WebhookErrors.PersonOnly, "Webhook subscriptions are managed by a person, not by an API key.");
    }

    /// <summary>
    /// C-09 (CSE-R6-05): BOTH reports.administer and service_accounts.administer for every management action (create, edit, rotate, pause,
    /// resume, revoke), whichever one the route checks; a key is refused person_only.
    /// </summary>
    private async Task RequireAdministerAsync(CancellationToken ct)
    {
        RequirePerson();
        var mine = await access.ForUserAsync(actor.ActorId, null, ct);
        if (!mine.Has(Areas.ServiceAccounts, Actions.Administer) || !mine.Has(Areas.Reports, Actions.Administer)) throw new ForbiddenException("Managing webhook subscriptions needs service_accounts.administer as well as reports.administer.");
    }

    private async Task<WebhookSubscription> ForChangeAsync(Guid id, int? rowVersion, CancellationToken ct)
    {
        var s = await db.Set<WebhookSubscription>().SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Webhook subscription");
        if (s.State == V.StateRevoked) throw new CodedException(409, WebhookErrors.SubscriptionRevoked, "This subscription is revoked; a revocation is final.");
        if (rowVersion is not { } rv || rv != s.RowVersion) throw new ConcurrencyException();
        return s;
    }

    private static List<string> NormalizeTypes(IReadOnlyList<string>? requested)
    {
        var types = (requested ?? []).Select(t => t?.Trim() ?? string.Empty).Where(t => t.Length > 0).Distinct(StringComparer.Ordinal).ToList();
        if (types.Count == 0) throw new ValidationException("eventTypes", "Choose at least one event type.");
        if (types.FirstOrDefault(t => WebhookEventTypes.SourceOf(t) is null) is { } unknown)
        {
            throw new CodedException(422, WebhookErrors.EventTypeUnknown, $"\"{unknown}\" is not an event type. Choose from: {string.Join(", ", WebhookEventTypes.All.Select(x => x.Code))}.");
        }

        return [.. types.OrderBy(t => t, StringComparer.Ordinal)];
    }

    /// <summary>The account is active, may be a machine reader of reports and holds the source permission of every type.</summary>
    private static void EnsureEligible(ServiceAccount account, IReadOnlyList<string> types)
    {
        var scopes = ParseScopes(account.Permissions);
        if (account.Status != "active" || !scopes.Contains(Areas.Reports + "." + Actions.View))
        {
            throw new CodedException(422, WebhookErrors.AccountNotEligible, "Choose an active service account that holds reports.view.");
        }

        if (types.FirstOrDefault(t => !scopes.Contains(WebhookEventTypes.SourceOf(t)!)) is { } missing)
        {
            throw new CodedException(422, WebhookErrors.AccountLacksSourceAccess,
                $"The service account cannot read the records of \"{missing}\": give it {WebhookEventTypes.SourceOf(missing)} first.");
        }
    }

    internal static HashSet<string> ParseScopes(string json)
    {
        try
        {
            return [.. JsonSerializer.Deserialize<List<string>>(json) ?? []];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private async Task<List<Guid>?> NormalizeSitesAsync(IReadOnlyList<Guid>? requested, CancellationToken ct)
    {
        if (requested is null || requested.Count == 0) return null;
        var ids = requested.Distinct().ToList();
        if (ids.Count > 100) throw new ValidationException("siteIds", "Choose at most 100 sites.");
        var known = await db.Set<Site>().Where(s => ids.Contains(s.Id)).Select(s => s.Id).ToListAsync(ct);
        if (known.Count != ids.Count) throw new CodedException(422, WebhookErrors.SiteNotInScope, "A chosen site is not a site of this organization.");
        return ids;
    }

    /// <summary>
    /// Optional; https only; never called (RS6). A literal private, loopback or link-local address and localhost are refused so a later
    /// push decision does not inherit an internal target.
    /// </summary>
    private static string? TargetUrl(string? raw)
    {
        var text = raw?.Trim();
        if (string.IsNullOrEmpty(text)) return null;
        if (text.Length > 2048 || !Uri.TryCreate(text, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps || string.IsNullOrEmpty(uri.Host)
            || text.Any(char.IsWhiteSpace) || !string.IsNullOrEmpty(uri.UserInfo) || IsInternalHost(uri))
        {
            throw new CodedException(422, WebhookErrors.UrlRefused, "Enter an https address of a public host (it is stored for your own tooling; Wrenchwell does not call it).");
        }

        return text;
    }

    private static bool IsInternalHost(Uri uri)
    {
        if (uri.IsLoopback || uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || uri.Host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase)) return true;
        if (!System.Net.IPAddress.TryParse(uri.DnsSafeHost, out var ip)) return false;
        if (ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || ip.IsIPv6UniqueLocal || System.Net.IPAddress.IsLoopback(ip)) return true;
        var b = ip.MapToIPv4().GetAddressBytes();
        return ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork
            && (b[0] == 10 || b[0] == 127 || b[0] == 0 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) || (b[0] == 192 && b[1] == 168) || (b[0] == 169 && b[1] == 254) || (b[0] == 100 && b[1] >= 64 && b[1] <= 127));
    }

    private static string? HostOf(string? url) => url is not null && Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.Host : null;

    private async Task<int> BoundedAsync(int? value, string key, int min, int max, string field, CancellationToken ct)
    {
        var v = value ?? await rules.IntAsync(WebhookRules.Set, key, ct);
        if (v < min || v > max) throw new ValidationException(field, $"Use a value from {min} to {max}.");
        return v;
    }

    private static string Reason(string? reason)
    {
        var r = reason?.Trim() ?? string.Empty;
        if (r.Length is 0 or > 1000) throw new ValidationException("reason", "Give a reason of 1 to 1000 characters.");
        return r;
    }

    private async Task<WebhookSubscriptionView> ViewAsync(WebhookSubscription s, CancellationToken ct)
    {
        var account = await db.Set<ServiceAccount>().AsNoTracking().Where(a => a.Id == s.ServiceAccountId).Select(a => new { a.Name, a.Status, a.Permissions }).SingleAsync(ct);
        var cursor = await db.Set<WebhookCursor>().AsNoTracking().SingleOrDefaultAsync(c => c.SubscriptionId == s.Id, ct);
        var acked = cursor?.LastAckedSeq ?? 0;
        var open = await db.Set<WebhookEvent>().CountAsync(e => e.SubscriptionId == s.Id && e.Seq > acked, ct);
        var derived = s.State != V.StateActive ? s.State
            : account.Status != "active" || !ParseScopes(account.Permissions).Contains(Areas.Reports + "." + Actions.View) ? "suspended"
            : s.State;
        return new WebhookSubscriptionView(s.Id, s.Name, s.ServiceAccountId, account.Name, s.EventTypes, s.SiteIds, s.TargetUrl, s.SecretLast4, s.SecretVersion,
            s.ReplayWindowSeconds, s.RetryLimit, s.State, derived, s.PausedReason, s.RevokedAt, s.RevokeReason, cursor?.LastPollAt, cursor?.LastSeq ?? 0, acked, open,
            push.Available, s.CreatedAt, s.RowVersion);
    }

    internal static string Iso(DateTimeOffset t) => t.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
}

/// <summary>The only push dispatcher of this installation (C-09): push is disabled by design (no outbound call, RS6).</summary>
public sealed class DisabledWebhookPushDispatcher : IWebhookPushDispatcher
{
    public bool Available => false;

    public Task<WebhookPushOutcome> DispatchAsync(Guid subscriptionId, long seq, CancellationToken ct = default) => Task.FromResult(WebhookPushOutcome.Unavailable);
}
