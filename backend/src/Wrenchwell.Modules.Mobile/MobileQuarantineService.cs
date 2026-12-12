using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Mobile.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Mobile;

/// <summary>
/// Run 8 R2 (MR8-15; OfflineSync spec v1 section 10; D13, D37, OS5, K8-13): the quarantine intake and the admin
/// decisions. Intake is authenticated by device id + device SECRET only (no bearer, no cookie), reads nothing, is
/// rate capped at 20 envelopes per minute per device and 256 KB per envelope, and never accepts file bytes (R8-17).
/// Held items are accepted or rejected with a reason, never purged; the item's author may not decide it.
/// </summary>
public sealed class MobileQuarantineService(AppDbContext db, ActorContext actor, IAuditWriter audit, IClock clock,
    RuleLookup rules, IQuarantineReplayer replayer)
{
    private const int MaxEnvelopeBodyBytes = 256 * 1024; // R8-17 / OS5
    private const int DefaultPerMinute = 20; // K8-13 (stricter of OS5 and R8-17)

    private static readonly string[] Kinds =
        ["time_entry", "step_result", "reading", "note", "photo", "safety_ack", "signature", "closeout", "transition", "stock_issue", "other"];

    /// <summary>D13: ONLY technician-owned fact ops replay; the rest is reviewed and re-entered by the Administrator.</summary>
    private static readonly string[] FactKinds = ["time_entry", "step_result", "reading", "note", "photo", "safety_ack"];

    private static readonly string[] Methods = ["POST", "PUT", "PATCH", "DELETE"];

    /// <summary>
    /// The intake (A12). The device secret carries the organization (K8-25, the refresh-token Compose pattern): parse,
    /// scope, verify the hash, store the envelopes as held items with the reason computed SERVER-side. Always answers
    /// the same generic 401 for a missing, malformed or wrong credential - no detail about why (MR8-15-AC4).
    /// </summary>
    public async Task<int> IntakeAsync(Guid deviceId, string? deviceSecret, QuarantineIntakeRequest req, CancellationToken ct = default)
    {
        var parsed = Parse(deviceSecret);
        if (parsed is not { } cred) throw new UnauthenticatedException();
        var opened = false;
        if (!db.InTenantScope)
        {
            using (db.UnscopedRegistryRead())
            {
                var status = await db.Set<Organization>().Where(o => o.Id == cred.OrgId).Select(o => o.Status).SingleOrDefaultAsync(ct);
                if (status != "active") throw new UnauthenticatedException();
            }

            await db.BeginTenantScopeAsync(cred.OrgId, ct);
            opened = true;
        }

        try
        {
            var device = await db.Set<MobileDevice>().AsNoTracking().SingleOrDefaultAsync(d => d.Id == deviceId, ct)
                ?? throw new UnauthenticatedException();
            var hash = SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(deviceSecret!));
            if (device.SecretHash is not { } stored || !CryptographicOperations.FixedTimeEquals(stored, hash))
            {
                throw new UnauthenticatedException();
            }

            var items = req.Items ?? [];
            await EnforceRateAsync(cred.OrgId, deviceId, device.RegisteredByUserId, items.Count, await PerMinuteAsync(ct), ct);
            if (opened)
            {
                // review fix round 2 (A, F2028, RS identity): the counter is committed on its own before the envelopes are checked, so a
                // request refused later (400 invalid, 413 too large, an audit failure) still counts; the intake work runs in a new scope
                await db.CommitTenantScopeAsync(ct);
                await db.BeginTenantScopeAsync(cred.OrgId, ct);
            }

            var user = await db.Set<AppUser>().AsNoTracking().Where(u => u.Id == device.RegisteredByUserId)
                .Select(u => new { u.Id, u.Status }).SingleAsync(ct);
            // the reasons the server can check itself are computed here and win; only while the user and the device are
            // still active does the device-reported apply refusal count (W6-E, K8-116 (3): a 403 at apply is "forbidden")
            var serverReason = user.Status != "active" ? "user_deactivated"
                : device.Status is "revoked" or "wiped" ? "device_revoked"
                : null;
            var reason = serverReason ?? "auth_lost"; // the app only uploads what lost authority at apply (403/404/auth-lost)

            // the intake acts AS the device's user for created_by and the audit row (received-from attribution);
            // source stays inside the M005 CHECK vocabulary - 'api' is the credentialed non-browser delivery
            actor.OrgId = cred.OrgId;
            actor.ActorId = user.Id;
            actor.ActorKind = ActorKind.User;
            actor.Source = "api";

            // fix 3 (verify_48f3a92 #10a): one opId delivered twice in a BATCH (or a concurrent retry) is the same
            // envelope - first wins in the batch, and the INSERT itself lands ON CONFLICT DO NOTHING on the unique
            // (org, client_operation_id), so a race answers "already held" instead of a 500 the device re-sends
            var incoming = items.Select(e => Validate(e)).DistinctBy(i => i.OpId, StringComparer.Ordinal).ToList();
            // K8-66 S4: the envelope's author is recorded ONLY when that person has held a session on THIS device (any time,
            // ended or not; the tenant scope makes another organization's user invisible). Otherwise the device owner is
            // recorded and the author marked unverified, so a workstation user's work is never silently pinned on someone else.
            var named = incoming.Select(i => i.AuthorId).OfType<Guid>().Where(a => a != user.Id).Distinct().ToList();
            HashSet<Guid> seen = named.Count == 0 ? [] : (await db.Set<Session>().AsNoTracking()
                .Where(s => s.MobileDeviceId == deviceId && named.Contains(s.UserId)).Select(s => s.UserId).Distinct().ToListAsync(ct)).ToHashSet();
            var held = 0;
            var forbidden = 0; // K8-119 #5: rows THIS upload inserted with reason forbidden (a replayed envelope counts 0)
            foreach (var e in incoming)
            {
                var (author, verified) = e.AuthorId is not { } a || a == user.Id ? (user.Id, true)
                    : seen.Contains(a) ? (a, true)
                    : (user.Id, false);
                var itemReason = serverReason ?? (e.ApplyStatus == 403 ? "forbidden" : "auth_lost");
                var inserted = await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO app.sync_quarantine_item
                      (org_id, id, device_id, user_id, client_operation_id, op_kind, method, path, body,
                       occurred_at, client_time, reason_code, status, author_verified, created_by, updated_by)
                    VALUES ({cred.OrgId}, {Ids.New()}, {deviceId}, {author}, {e.OpId}, {e.Kind}, {e.Method}, {e.Path},
                       {e.BodyJson}::jsonb, {e.OccurredAt}, {e.ClientTime}, {itemReason}, 'held', {verified}, {user.Id}, {user.Id})
                    ON CONFLICT (org_id, client_operation_id) DO NOTHING
                    """, ct);
                held += inserted;
                if (inserted > 0 && itemReason == "forbidden") forbidden++;
            }

            await audit.WriteAsync(new AuditEntry(MobileEvents.QuarantineReceived, "mobile_device", deviceId, null,
                new { received = items.Count, held, replayed_upload = items.Count - held, device_id = deviceId, reason_code = reason,
                    forbidden }), ct);
            // fix 3 (#10b): commit ONLY on success - an audit failure rolls the held items back with it, so a held
            // row never exists without its mobile.quarantine.received trail (the Pipeline.cs scope idiom)
            if (opened && db.InTenantScope) await db.CommitTenantScopeAsync(CancellationToken.None);
            return held;
        }
        catch
        {
            if (opened && db.InTenantScope) await db.RollbackTenantScopeAsync(CancellationToken.None);
            throw;
        }
    }

    /// <summary>
    /// GET /devices/quarantine (devices.view): held and decided envelopes, metadata only. Run 8 R4b (K8-62(7)): each row also
    /// names its device and a short record label (the work order number its path names), so an administrator sees WHAT they
    /// accept; the body, the device secret and any credential are never read into the row.
    /// </summary>
    public async Task<IReadOnlyList<QuarantineItemRow>> ListAsync(CancellationToken ct = default)
    {
        var rows = await (from q in db.Set<SyncQuarantineItem>().AsNoTracking()
                          join u in db.Set<AppUser>().AsNoTracking() on q.UserId equals u.Id
                          join d in db.Set<MobileDevice>().AsNoTracking() on q.DeviceId equals d.Id into devices
                          from d in devices.DefaultIfEmpty()
                          orderby q.CreatedAt descending
                          select new QuarantineItemRow(q.Id, q.OpKind, q.Method, q.Path, q.ReasonCode, q.Status, q.DeviceId,
                              q.UserId, u.FullName, q.OccurredAt, q.CreatedAt, q.DecidedBy, q.DecidedAt, q.DecisionReason,
                              d == null ? null : d.DeviceName, null, q.AuthorVerified))
            .Take(500).ToListAsync(ct);
        var ids = rows.Select(r => WorkOrderIdOf(r.Path)).OfType<Guid>().Distinct().ToList();
        if (ids.Count == 0) return rows;
        var numbers = await db.Set<WorkOrder>().AsNoTracking().Where(w => ids.Contains(w.Id)).Select(w => new { w.Id, w.Number }).ToDictionaryAsync(w => w.Id, w => w.Number, ct);
        return rows.Select(r => WorkOrderIdOf(r.Path) is { } id && numbers.TryGetValue(id, out var n) ? r with { RecordLabel = n } : r).ToList();
    }

    /// <summary>
    /// GET /mobile/sync/quarantine (Run 8 W6-E, K8-116 (4), MR8-18-AC3; the K8-96 device-route pattern): ONLY the calling device's
    /// own items in the caller's organization, newest first, metadata only. EVERY held item of the device (at most
    /// <see cref="DeviceHeldMax"/>; a held one is never cut off by newer decided ones) plus the ones decided in the last
    /// <see cref="RecentlyDecidedDays"/> days (at most <see cref="RecentlyDecidedMax"/>).
    /// </summary>
    public async Task<IReadOnlyList<DeviceQuarantineRow>> DeviceListAsync(Guid deviceId, CancellationToken ct = default)
    {
        var org = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var mine = db.Set<SyncQuarantineItem>().AsNoTracking().Where(q => q.OrgId == org && q.DeviceId == deviceId);
        var held = await mine.Where(q => q.Status == "held").OrderByDescending(q => q.CreatedAt).Take(DeviceHeldMax)
            .Select(DeviceRow)
            .ToListAsync(ct);
        var since = clock.UtcNow.AddDays(-RecentlyDecidedDays);
        var decided = await mine.Where(q => q.Status != "held" && q.DecidedAt != null && q.DecidedAt >= since)
            .OrderByDescending(q => q.DecidedAt).Take(RecentlyDecidedMax)
            .Select(DeviceRow)
            .ToListAsync(ct);
        return [.. held.Concat(decided).OrderByDescending(r => r.CreatedAt).ThenByDescending(r => r.Id)];
    }

    /// <summary>K8-136 F2: the device row of one envelope. Replayed is true ONLY for an accepted envelope the server replayed
    /// (M210 replayed = true); a reviewed-only accept, an accept from before M210 (null) and a held or rejected one are false.</summary>
    internal static readonly System.Linq.Expressions.Expression<Func<SyncQuarantineItem, DeviceQuarantineRow>> DeviceRow = q =>
        new DeviceQuarantineRow(q.Id, q.ClientOperationId, q.OpKind, q.Status, q.ReasonCode, q.DecisionReason, q.DecidedAt, q.CreatedAt,
            q.Status == "accepted" && q.Replayed == true);

    private const int DeviceHeldMax = 500;
    private const int RecentlyDecidedDays = 30;
    private const int RecentlyDecidedMax = 200;

    /// <summary>The work order id a replay path names (/api/v1/work-orders/{id}/...), else null.</summary>
    private static Guid? WorkOrderIdOf(string? path)
    {
        const string marker = "/work-orders/";
        var at = path?.IndexOf(marker, StringComparison.OrdinalIgnoreCase) ?? -1;
        if (at < 0) return null;
        var rest = path![(at + marker.Length)..];
        var end = rest.IndexOfAny(['/', '?']);
        return Guid.TryParse(end < 0 ? rest : rest[..end], out var id) ? id : null;
    }

    /// <summary>
    /// MR8-15-AC2 (D13): ACCEPT replays only technician-owned fact ops through the owning service as the ORIGINAL
    /// user (K8-66 S4: the RECORDED author - the verified envelope author, else the device owner); signatures, closeout, transitions and stock issues are never replayed - the acceptance records a
    /// reviewed note and the Administrator re-enters them. The author may not decide their own item (AC3).
    /// </summary>
    public async Task AcceptAsync(Guid itemId, string? reason, CancellationToken ct = default)
    {
        var (item, cleaned) = await ForDecisionAsync(itemId, reason, ct);
        var outcome = QuarantineReplayOutcome.ReviewedOnly;
        if (FactKinds.Contains(item.OpKind, StringComparer.Ordinal))
        {
            outcome = await replayer.ReplayAsync(new QuarantineReplayItem(item.Id, item.OpKind, item.Method, item.Path,
                item.Body, item.UserId, item.OccurredAt), cleaned, ct);
        }

        item.Status = "accepted";
        item.Replayed = outcome == QuarantineReplayOutcome.Replayed; // M210, K8-136 F2: the device route serves it
        item.DecidedBy = actor.ActorId;
        item.DecidedAt = clock.UtcNow;
        item.DecisionReason = outcome == QuarantineReplayOutcome.Replayed
            ? cleaned
            : Cap($"{cleaned}. Reviewed: re-enter by an administrator", 500);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(MobileEvents.QuarantineAccepted, "sync_quarantine_item", item.Id, null,
            new { accepted_by = actor.ActorId, replayed = outcome == QuarantineReplayOutcome.Replayed, op_kind = item.OpKind, device_id = item.DeviceId, user_id = item.UserId,
                author_verified = item.AuthorVerified },
            cleaned), ct);
    }

    public async Task RejectAsync(Guid itemId, string? reason, CancellationToken ct = default)
    {
        var (item, cleaned) = await ForDecisionAsync(itemId, reason, ct);
        item.Status = "rejected";
        item.DecidedBy = actor.ActorId;
        item.DecidedAt = clock.UtcNow;
        item.DecisionReason = cleaned;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(MobileEvents.QuarantineRejected, "sync_quarantine_item", item.Id, null,
            new { rejected_by = actor.ActorId, op_kind = item.OpKind, device_id = item.DeviceId, user_id = item.UserId }, cleaned), ct);
    }

    private async Task<(SyncQuarantineItem Item, string Reason)> ForDecisionAsync(Guid itemId, string? reason, CancellationToken ct)
    {
        var cleaned = reason?.Trim();
        if (cleaned is not { Length: >= 3 and <= 500 }) throw new ValidationException("reason", "Give a reason (3 to 500 characters).");
        var item = await db.Set<SyncQuarantineItem>().SingleOrDefaultAsync(q => q.Id == itemId, ct) ?? throw new NotFoundException("Held item");
        if (item.Status != "held") throw new ConflictException("This item was already decided.");
        if (item.UserId == actor.ActorId) throw new ForbiddenException("The person whose work is held may not decide it. Ask another administrator.");
        return (item, cleaned);
    }

    // ============================================================================ intake helpers

    private sealed record Incoming(string OpId, string Kind, string Method, string Path, string? BodyJson,
        DateTimeOffset? OccurredAt, DateTimeOffset? ClientTime, Guid? AuthorId, int? ApplyStatus);

    private static Incoming Validate(QuarantineEnvelope e)
    {
        if (e.OpId is not { } opId || opId == Guid.Empty) throw new ValidationException("opId", "Every envelope carries its op id.");
        var kind = Kinds.Contains(e.Kind, StringComparer.Ordinal) ? e.Kind! : "other";
        var method = e.Method?.ToUpperInvariant();
        if (!Methods.Contains(method, StringComparer.Ordinal)) throw new ValidationException("method", "The method is POST, PUT, PATCH or DELETE.");
        var path = e.Path?.Trim();
        if (path is not { Length: >= 1 and <= 300 }) throw new ValidationException("path", "The path is 1 to 300 characters.");
        string? body = null;
        if (e.Body is { ValueKind: not JsonValueKind.Undefined and not JsonValueKind.Null } b)
        {
            body = b.GetRawText();
            if (System.Text.Encoding.UTF8.GetByteCount(body) > MaxEnvelopeBodyBytes)
            {
                // 413 (MR8-15-AC4): the excess stays on the device and retries smaller; file BYTES never come here (R8-17)
                throw new CodedException(413, "envelope_too_large", "An envelope body is capped at 256 KB. Send file bytes through the upload route after acceptance, never here.");
            }
        }

        return new Incoming(opId.ToString(), kind, method!, path, body, e.OccurredAt, e.ClientTime, e.UserId is { } u && u != Guid.Empty ? u : null, e.ApplyStatus);
    }

    /// <summary>
    /// Per-device envelope limit (K8-13; Run 18 Gate 4 review fixes O3 and round 2 A, F2024/F2028, RS identity): every received envelope
    /// counts, a replay of a held envelope and an empty batch (as one) too, in the device's counter row (M295) that every API copy shares.
    /// Under the per-device advisory lock the row is created once, then one UPDATE starts a new minute or adds to the current one and returns
    /// the count. Over the limit the request is refused 429 and its increment rolls back (refused requests do not extend the wait); within
    /// the limit the caller commits the counter before the envelopes are checked, so a request refused later still counts.
    /// </summary>
    private async Task EnforceRateAsync(Guid orgId, Guid deviceId, Guid by, int envelopes, int perMinute, CancellationToken ct)
    {
        var counted = Math.Max(1, envelopes);
        if (counted > perMinute) throw RateLimited();
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({"quarantine:" + deviceId.ToString("N")}, 0))", ct);
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO app.sync_quarantine_rate (org_id, id, device_id, window_start, envelope_count, created_by, updated_by)
            VALUES ({orgId}, {Ids.New()}, {deviceId}, now(), 0, {by}, {by})
            ON CONFLICT (org_id, device_id) DO NOTHING
            """, ct);
        var total = await db.Database.SqlQuery<int>($"""
            UPDATE app.sync_quarantine_rate SET
              envelope_count = CASE WHEN window_start <= now() - interval '1 minute' THEN {counted} ELSE envelope_count + {counted} END,
              window_start = CASE WHEN window_start <= now() - interval '1 minute' THEN now() ELSE window_start END,
              row_version = row_version + 1, updated_by = {by}
            WHERE org_id = {orgId} AND device_id = {deviceId}
            RETURNING envelope_count AS "Value"
            """).ToListAsync(ct);
        if (total.Count != 1 || total[0] > perMinute) throw RateLimited();
    }

    private static CodedException RateLimited() =>
        new(429, "rate_limited", "This device sent too many envelopes this minute. They stay saved on the device; try again shortly.");

    private async Task<int> PerMinuteAsync(CancellationToken ct) =>
        Math.Clamp((await rules.TryGetAsync(RuleSets.MobileSync, "quarantine_intake_per_minute", null, ct))?.Number is { } n ? (int)n : DefaultPerMinute, 1, 100);

    /// <summary>K8-25: the secret is "{orgN}.{token}" like the refresh token, so the intake can scope BEFORE auth.</summary>
    private static (Guid OrgId, string Token)? Parse(string? secret)
    {
        if (string.IsNullOrWhiteSpace(secret)) return null;
        var dot = secret.IndexOf('.');
        if (dot != 32 || !Guid.TryParseExact(secret[..dot], "N", out var orgId)) return null;
        return (orgId, secret[(dot + 1)..]);
    }

    private static string Cap(string s, int max) => s.Length <= max ? s : s[..max];
}
