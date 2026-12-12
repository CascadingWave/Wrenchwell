using System.Text;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Identity.Contracts;
using Wrenchwell.Modules.Labels.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// The token of a link just created or rotated, for the one GET /qr that follows (contract section 3: "the plain token exists only in
/// the create/rotate response and in the QR returned right then"). Run 18 R1 (E1c FX18-2; F1955/F1974, RS secrets): it was process
/// memory, which another API copy behind a load balancer could not see; it is now SEALED with the Data Protection key ring (never
/// stored plain) in app.intake_link_qr_once for 10 minutes (DB clock) and taken once by a single UPDATE ... RETURNING, so any copy
/// answers the QR once and a later GET /qr answers 409 token_not_retrievable as before. The link row is not touched (its row_version,
/// held by the administrator's screen, does not change). Writes share the request's transaction.
/// </summary>
public sealed class IntakeQrOnce(AppDbContext db, IDataProtectionProvider protection)
{
    private const string Purpose = "Wrenchwell.IntakeLinkQrOnce";

    private IDataProtector Protector => protection.CreateProtector(Purpose);

    // review fix O8 (CSE-A-4): the raw UPDATEs stamp updated_by as a save would (the interceptor's actor, the system actor otherwise)
    private Guid Actor => db.Actor?.ActorId ?? SystemActor.Id;

    public async Task PutAsync(Guid org, Guid link, string token, CancellationToken ct = default)
    {
        db.Add(new IntakeLinkQrOnce { OrgId = org, Id = Ids.New(), LinkId = link, QrTokenSealed = Protector.Protect(Encoding.UTF8.GetBytes(token)) });
        await db.SaveChangesAsync(ct);
    }

    /// <summary>The token once (null when taken, expired or never kept). One statement: two copies asking together get it once.</summary>
    public async Task<string?> TakeAsync(Guid org, Guid link, CancellationToken ct = default)
    {
        // the row is locked by the first copy; a second copy waits, re-reads it (READ COMMITTED) and finds it taken; RETURNING names the
        // locked row's sealed value from before the update
        var sealedTokens = await db.Database.SqlQuery<byte[]>($"""
            WITH t AS (
              SELECT org_id, id, qr_token_sealed FROM app.intake_link_qr_once
              WHERE org_id = {org} AND link_id = {link} AND qr_token_sealed IS NOT NULL AND expires_at > now()
              FOR UPDATE)
            UPDATE app.intake_link_qr_once q SET qr_token_sealed = NULL, taken_at = now(), row_version = q.row_version + 1, updated_by = {Actor}
            FROM t WHERE q.org_id = t.org_id AND q.id = t.id AND q.qr_token_sealed IS NOT NULL
            RETURNING t.qr_token_sealed AS "Value"
            """).ToListAsync(ct);
        return sealedTokens.Count == 0 ? null : Encoding.UTF8.GetString(Protector.Unprotect(sealedTokens[0]));
    }

    public async Task ForgetAsync(Guid org, Guid link, CancellationToken ct = default) =>
        await db.Database.ExecuteSqlAsync($"""
            UPDATE app.intake_link_qr_once SET qr_token_sealed = NULL, row_version = row_version + 1, updated_by = {Actor}
            WHERE org_id = {org} AND link_id = {link} AND qr_token_sealed IS NOT NULL
            """, ct);
}

/// <summary>
/// The intake link aggregate L1 to L6 (Functional Spec Requests v1 sections 5.1 to 5.3; WRQ-12, MOB-03; contract section 3
/// "Admin"). Only the SHA-256 of a link token is stored; the token is shown in the create and rotate answers and once in
/// the QR. Enable checks the preconditions of 5.2 (designated and fallback reviewers set, active, eligible at the site and
/// different people; emergency notice; a passed mail test send) and, from R2b (fork F34), the routing queue: the link's site
/// has a default queue whose team is active. Every write and its audit event share the request's transaction.
/// </summary>
public sealed class IntakeLinkService(
    AppDbContext db,
    IAuditWriter audit,
    IAccessEvaluator accessEvaluator,
    ICodeRenderer codes,
    IntakeQrOnce qrOnce,
    IClock clock,
    RuleLookup rules,
    ILogger<IntakeLinkService> log)
{
    private const string Entity = "Intake link";
    private const int LabelMax = 100;
    private const int NoticeMax = 500;
    private const int ReasonMax = 500;

    /// <summary>
    /// Spec 5.3 L4 (R-4): the most days the old link may keep working after a rotation. Run 3 R7b (F137): rule data
    /// (rule set requests.intake, key intake.rotation_grace_days_max, seeded 30 days); the value in force is held to the
    /// product range <see cref="IntakeLinkLimitRanges.GraceDaysMaxFloor"/> to <see cref="IntakeLinkLimitRanges.GraceDaysMaxCeiling"/>.
    /// </summary>
    public const string GraceDaysMaxKey = "intake.rotation_grace_days_max";

    /// <summary>The organization's grace maximum in force (rule data, held to the product range).</summary>
    public async Task<int> MaxGraceDaysAsync(CancellationToken ct = default) =>
        Math.Clamp(await rules.IntAsync(RuleSets.RequestsIntake, GraceDaysMaxKey, ct), IntakeLinkLimitRanges.GraceDaysMaxFloor, IntakeLinkLimitRanges.GraceDaysMaxCeiling);

    private readonly RequestLocations locations = new(db);

    public static class Statuses
    {
        public const string Disabled = "disabled";
        public const string Enabled = "enabled";
        public const string Expired = "expired";
        public const string Retired = "retired";
    }

    public static class Missing
    {
        public const string DesignatedReviewer = "designated_reviewer";
        public const string FallbackReviewer = "fallback_reviewer";
        public const string DistinctReviewers = "distinct_reviewers";
        public const string EmergencyNotice = "emergency_notice";
        public const string MailTest = "mail_test";
        public const string RoutingQueue = "routing_queue";
    }

    // ------------------------------------------------------------------------------------------------ reads

    public async Task<IReadOnlyList<IntakeLinkView>> ListAsync(CancellationToken ct = default)
    {
        var links = await db.Set<IntakeLink>().AsNoTracking().OrderBy(l => l.Status == Statuses.Retired).ThenByDescending(l => l.CreatedAt).ToListAsync(ct);
        var views = new List<IntakeLinkView>();
        foreach (var l in links) views.Add(await ViewAsync(l, ct));
        return views;
    }

    public async Task<IntakeLinkView> GetAsync(Guid id, CancellationToken ct = default) => await ViewAsync(await FindAsync(id, ct, track: false), ct);

    private async Task<IntakeLink> FindAsync(Guid id, CancellationToken ct, bool track = true)
    {
        var q = db.Set<IntakeLink>().AsQueryable();
        if (!track) q = q.AsNoTracking();
        return await q.SingleOrDefaultAsync(l => l.Id == id, ct) ?? throw new NotFoundException(Entity);
    }

    private async Task<IntakeLinkView> ViewAsync(IntakeLink l, CancellationToken ct)
    {
        var info = await locations.InfoAsync([l.SiteId, l.ScopeLocationId], ct);
        var reviewers = await (from r in db.Set<IntakeReviewer>().AsNoTracking()
                               join u in db.Set<AppUser>().AsNoTracking() on r.UserId equals u.Id
                               where r.LinkId == l.Id && r.Active
                               orderby r.Kind, u.FullName
                               select new { r.UserId, u.FullName, r.Kind, u.Status }).ToListAsync(ct);
        var views = new List<IntakeReviewerView>();
        foreach (var r in reviewers) views.Add(new IntakeReviewerView(r.UserId, r.FullName, r.Kind, r.Status == "active" && await EligibleAsync(r.UserId, l.SiteId, ct)));
        var site = info.GetValueOrDefault(l.SiteId);
        var scope = info.GetValueOrDefault(l.ScopeLocationId);
        return new IntakeLinkView(l.Id, l.SiteId, site?.SiteName ?? string.Empty, l.Label, l.Status, l.ExpiresAt, l.ScopeLocationId, scope?.Label ?? string.Empty,
            l.EmergencyNotice, l.ShowSiteName, l.HoldUnknownContacts, l.RotatedFromId, l.RetiredAt, l.GraceUntil, views, l.CreatedAt, l.UpdatedAt, l.RowVersion,
            l.RatePerIpHour, l.RatePerLinkHour, l.RatePerContactDay, l.SafetyBypassPerLinkHour, l.SafetyBypassPerContactDay);
    }

    /// <summary>A reviewer must hold requests.triage at the link's site (spec 5.2 "in the site scope"; spec 13: reviewer-eligible roles).</summary>
    private async Task<bool> EligibleAsync(Guid userId, Guid siteId, CancellationToken ct) =>
        (await accessEvaluator.ForUserAsync(userId, null, ct)).HasForSite(Areas.Requests, Actions.Triage, siteId);

    // ------------------------------------------------------------------------------------------------ L1 create, settings

    public async Task<IntakeLinkIssued> CreateAsync(SaveIntakeLink req, string publicBase, CancellationToken ct = default)
    {
        var errors = new Dictionary<string, string[]>();
        if (req.SiteId is null) errors["siteId"] = ["Choose the site."];
        var label = RequestRules.Clean(req.Label);
        if (label is null) errors["label"] = ["Name the link (for example the poster's place)."];
        else if (label.Length > LabelMax) errors["label"] = [$"Keep the name to {LabelMax} characters."];
        if (req.ScopeLocationId is null) errors["scopeLocationId"] = ["Choose the locations the form offers."];
        var notice = RequestRules.Clean(req.EmergencyNotice);
        if (notice is { Length: > NoticeMax }) errors["emergencyNotice"] = [$"Keep the notice to {NoticeMax} characters."];
        if (req.ExpiresAt is { } exp && exp <= clock.UtcNow) errors["expiresAt"] = ["The expiry must be in the future."];
        CheckLimits(req, errors);
        if (errors.Count > 0) throw new ValidationException(errors);
        await CheckSiteAndScopeAsync(req.SiteId!.Value, req.ScopeLocationId!.Value, ct);

        var token = RequestTokens.New(RequestTokens.LinkTokenBytes);
        var l = new IntakeLink
        {
            Id = Ids.New(), SiteId = req.SiteId!.Value, Label = label!, TokenHash = RequestTokens.Hash(token), Status = Statuses.Disabled, ExpiresAt = req.ExpiresAt,
            ScopeLocationId = req.ScopeLocationId!.Value, ShowSiteName = req.ShowSiteName ?? false, EmergencyNotice = notice, HoldUnknownContacts = req.HoldUnknownContacts ?? true,
            RatePerIpHour = req.RatePerIpHour, RatePerLinkHour = req.RatePerLinkHour, RatePerContactDay = req.RatePerContactDay,
            SafetyBypassPerLinkHour = req.SafetyBypassPerLinkHour, SafetyBypassPerContactDay = req.SafetyBypassPerContactDay,
        };
        db.Add(l);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(RequestEvents.LinkCreated, RequestEntityTypes.IntakeLink, l.Id, null, Snapshot(l), SiteId: l.SiteId), ct);
        await qrOnce.PutAsync(l.OrgId, l.Id, token, ct);
        log.LogInformation("Intake link {LinkId} created at site {SiteId}", l.Id, l.SiteId);
        return new IntakeLinkIssued(await ViewAsync(l, ct), token, PublicUrl(publicBase, token));
    }

    public async Task<IntakeLinkView> UpdateAsync(Guid id, SaveIntakeLink req, CancellationToken ct = default)
    {
        var l = await FindAsync(id, ct);
        CheckRowVersion(l, req.RowVersion);
        if (l.Status == Statuses.Retired) throw new CodedException(409, RequestCodes.LinkState, "A retired link cannot be changed.");
        var errors = new Dictionary<string, string[]>();
        var label = req.Label is null ? l.Label : RequestRules.Clean(req.Label);
        if (label is null) errors["label"] = ["Name the link."];
        else if (label.Length > LabelMax) errors["label"] = [$"Keep the name to {LabelMax} characters."];
        var notice = req.EmergencyNotice is null ? l.EmergencyNotice : RequestRules.Clean(req.EmergencyNotice);
        if (notice is { Length: > NoticeMax }) errors["emergencyNotice"] = [$"Keep the notice to {NoticeMax} characters."];
        if (req.SiteId is { } s && s != l.SiteId) errors["siteId"] = ["A link serves one site; create a new link for another site."];
        if (req.ExpiresAt is { } exp && exp <= clock.UtcNow) errors["expiresAt"] = ["The expiry must be in the future."];
        CheckLimits(req, errors);
        if (errors.Count > 0) throw new ValidationException(errors);
        if (req.ScopeLocationId is { } scope && scope != l.ScopeLocationId) await CheckSiteAndScopeAsync(l.SiteId, scope, ct);

        var before = Snapshot(l);
        l.Label = label!;
        l.EmergencyNotice = notice;
        l.ScopeLocationId = req.ScopeLocationId ?? l.ScopeLocationId;
        l.ShowSiteName = req.ShowSiteName ?? l.ShowSiteName;
        l.HoldUnknownContacts = req.HoldUnknownContacts ?? l.HoldUnknownContacts;
        if (req.ExpiresAt is not null) l.ExpiresAt = req.ExpiresAt;
        // PUT carries the whole body: a missing or null limit returns the link to the requests.intake rule value
        l.RatePerIpHour = req.RatePerIpHour;
        l.RatePerLinkHour = req.RatePerLinkHour;
        l.RatePerContactDay = req.RatePerContactDay;
        l.SafetyBypassPerLinkHour = req.SafetyBypassPerLinkHour;
        l.SafetyBypassPerContactDay = req.SafetyBypassPerContactDay;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(RequestEvents.LinkUpdated, RequestEntityTypes.IntakeLink, l.Id, before, Snapshot(l), SiteId: l.SiteId), ct);
        return await ViewAsync(l, ct);
    }

    private async Task CheckSiteAndScopeAsync(Guid siteId, Guid scopeId, CancellationToken ct)
    {
        var site = await locations.OneAsync(siteId, ct);
        if (site is null || !site.IsSite || site.SiteId != siteId) throw new ValidationException("siteId", "Choose a site.");
        if (!await locations.InSubtreeAsync(siteId, scopeId, ct)) throw new ValidationException("scopeLocationId", "Choose a location at the link's site.");
    }

    // ------------------------------------------------------------------------------------------------ reviewers

    /// <summary>Replaces the designated and fallback reviewers (active people of the organization); replaced rows are deactivated, never deleted.</summary>
    public async Task<IntakeLinkView> SetReviewersAsync(Guid id, ReviewersBody req, CancellationToken ct = default)
    {
        var l = await FindAsync(id, ct);
        CheckRowVersion(l, req.RowVersion);
        if (l.Status == Statuses.Retired) throw new CodedException(409, RequestCodes.LinkState, "A retired link cannot be changed.");
        var designated = (req.Designated ?? []).Distinct().ToList();
        var fallback = (req.Fallback ?? []).Distinct().ToList();
        var wanted = designated.Concat(fallback).Distinct().ToList();
        var active = await db.Set<AppUser>().AsNoTracking().Where(u => wanted.Contains(u.Id) && u.Status == "active" && u.Id != SystemActor.Id).Select(u => u.Id).ToListAsync(ct);
        if (active.Count != wanted.Count) throw new ValidationException("reviewers", "Choose active people of the organization as reviewers.");

        var rows = await db.Set<IntakeReviewer>().Where(r => r.LinkId == l.Id).ToListAsync(ct);
        var before = rows.Where(r => r.Active).Select(r => new { r.UserId, r.Kind }).ToList();
        foreach (var (kind, users) in new[] { ("designated", designated), ("fallback", fallback) })
        {
            foreach (var r in rows.Where(r => r.Kind == kind))
            {
                var keep = users.Contains(r.UserId);
                if (r.Active != keep) r.Active = keep;
            }

            foreach (var u in users.Where(u => !rows.Any(r => r.Kind == kind && r.UserId == u)))
            {
                db.Add(new IntakeReviewer { Id = Ids.New(), LinkId = l.Id, UserId = u, Kind = kind, Active = true });
            }
        }

        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(RequestEvents.LinkReviewersUpdated, RequestEntityTypes.IntakeLink, l.Id, new { reviewers = before },
            new { reviewers = designated.Select(u => new { UserId = u, Kind = "designated" }).Concat(fallback.Select(u => new { UserId = u, Kind = "fallback" })) }, SiteId: l.SiteId), ct);
        return await ViewAsync(l, ct);
    }

    /// <summary>The reviewer preconditions of spec 5.2 for a link (empty when met).</summary>
    private async Task<List<string>> ReviewerGapsAsync(IntakeLink l, Guid? leaving, CancellationToken ct)
    {
        var rows = await (from r in db.Set<IntakeReviewer>().AsNoTracking()
                          join u in db.Set<AppUser>().AsNoTracking() on r.UserId equals u.Id
                          where r.LinkId == l.Id && r.Active && u.Status == "active"
                          select new { r.UserId, r.Kind }).ToListAsync(ct);
        var eligible = new List<(Guid UserId, string Kind)>();
        foreach (var r in rows.Where(r => r.UserId != leaving))
        {
            if (await EligibleAsync(r.UserId, l.SiteId, ct)) eligible.Add((r.UserId, r.Kind));
        }

        var designated = eligible.Where(e => e.Kind == "designated").Select(e => e.UserId).ToHashSet();
        var fallback = eligible.Where(e => e.Kind == "fallback").Select(e => e.UserId).ToHashSet();
        var gaps = new List<string>();
        if (designated.Count == 0) gaps.Add(Missing.DesignatedReviewer);
        if (fallback.Count == 0) gaps.Add(Missing.FallbackReviewer);
        // "different people": at least one fallback reviewer who is not also a designated reviewer, and the other way round
        if (designated.Count > 0 && fallback.Count > 0 && (fallback.All(designated.Contains) || designated.All(fallback.Contains))) gaps.Add(Missing.DistinctReviewers);
        return gaps;
    }

    // ------------------------------------------------------------------------------------------------ L2 enable, L3 disable

    public async Task<IntakeLinkView> EnableAsync(Guid id, LinkActionBody req, CancellationToken ct = default)
    {
        var l = await FindAsync(id, ct);
        CheckRowVersion(l, req.RowVersion);
        if (l.Status == Statuses.Enabled) return await ViewAsync(l, ct);
        if (l.Status != Statuses.Disabled) throw new CodedException(409, RequestCodes.LinkState, l.Status == Statuses.Expired ? "This link has expired. Extend its expiry to enable it again." : "A retired link cannot be enabled.");
        var missing = await ReviewerGapsAsync(l, null, ct);
        if (l.EmergencyNotice is null) missing.Add(Missing.EmergencyNotice);
        if (!await MailTestPassedAsync(ct)) missing.Add(Missing.MailTest);
        if (!await SiteQueueSetAsync(l.SiteId, ct)) missing.Add(Missing.RoutingQueue);
        if (missing.Count > 0)
        {
            throw new CodedException(422, RequestCodes.IntakeNotReady, "This link cannot be enabled yet: " + string.Join(", ", missing.Select(Explain)) + ".",
                new Dictionary<string, object?> { ["missing"] = missing });
        }

        if (l.ExpiresAt is { } exp && exp <= clock.UtcNow) throw new CodedException(409, RequestCodes.LinkState, "This link's expiry has passed. Extend its expiry first.");
        l.Status = Statuses.Enabled;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(RequestEvents.LinkEnabled, RequestEntityTypes.IntakeLink, l.Id, new { status = Statuses.Disabled }, new { status = l.Status }, SiteId: l.SiteId), ct);
        return await ViewAsync(l, ct);
    }

    private static string Explain(string missing) => missing switch
    {
        Missing.DesignatedReviewer => "a designated reviewer",
        Missing.FallbackReviewer => "a fallback reviewer",
        Missing.DistinctReviewers => "the designated and fallback reviewers must be different people",
        Missing.EmergencyNotice => "an emergency notice",
        Missing.MailTest => "a passed mail test send (Settings, Mail)",
        Missing.RoutingQueue => "a default request queue for the site (Request routing)",
        _ => missing,
    };

    /// <summary>R2b (F34; spec 5.2 "routing queue"): the site has a default queue and its team is active, so no request of the link is left unrouted.</summary>
    private Task<bool> SiteQueueSetAsync(Guid siteId, CancellationToken ct) =>
        (from q in db.Set<RequestSiteQueue>().AsNoTracking()
         join t in db.Set<Team>().AsNoTracking() on q.TeamId equals t.Id
         where q.SiteId == siteId && t.Status == "active"
         select q.Id).AnyAsync(ct);

    /// <summary>
    /// The mail precondition (spec 5.2, REUSE fn-ntf-mail-test-send): the organization's mail server is saved and a test send
    /// through it was answered "sent" (a test-send delivery log entry). Both readings of contract section 3 are met at once.
    /// </summary>
    private async Task<bool> MailTestPassedAsync(CancellationToken ct) =>
        await db.Set<TenantConfiguration>().AnyAsync(c => c.MailHost != null, ct)
        && await db.Set<DeliveryLogEntry>().AnyAsync(e => e.IsTestSend && e.Outcome == "sent", ct);

    public async Task<IntakeLinkView> DisableAsync(Guid id, LinkActionBody req, CancellationToken ct = default)
    {
        var l = await FindAsync(id, ct);
        CheckRowVersion(l, req.RowVersion);
        if (l.Status == Statuses.Disabled) return await ViewAsync(l, ct);
        if (l.Status != Statuses.Enabled) throw new CodedException(409, RequestCodes.LinkState, "Only an enabled link can be disabled.");
        await DisableCoreAsync(l, RequestRules.Clean(req.Reason), system: false, ct);
        return await ViewAsync(l, ct);
    }

    private async Task DisableCoreAsync(IntakeLink l, string? reason, bool system, CancellationToken ct)
    {
        l.Status = Statuses.Disabled;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(RequestEvents.LinkDisabled, RequestEntityTypes.IntakeLink, l.Id, new { status = Statuses.Enabled }, new { status = l.Status, by_system = system },
            reason, SiteId: l.SiteId), ct);
    }

    /// <summary>
    /// Spec 5.2: when a reviewer is deactivated, every enabled link that falls below the minimum (designated, fallback, different
    /// people) is disabled by the system in the same transaction, audited. The reviewer rows of the person are deactivated.
    /// </summary>
    public async Task OnUserDeactivatedAsync(Guid userId, CancellationToken ct = default)
    {
        var rows = await db.Set<IntakeReviewer>().Where(r => r.UserId == userId && r.Active).ToListAsync(ct);
        if (rows.Count == 0) return;
        var linkIds = rows.Select(r => r.LinkId).Distinct().ToList();
        foreach (var r in rows) r.Active = false;
        await db.SaveChangesAsync(ct);
        // Run 6 CO-R6-4 CSE-27 #3: each ended reviewer row is audited on its link in the same unit of work (who may review the public link)
        var sites = await db.Set<IntakeLink>().AsNoTracking().Where(x => linkIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x.SiteId, ct);
        foreach (var r in rows)
            await audit.WriteAsync(new AuditEntry(RequestEvents.ReviewerDeactivated, RequestEntityTypes.IntakeLink, r.LinkId, new { reviewer_row_id = r.Id, active = true },
                new { reviewer_row_id = r.Id, user_id = r.UserId, kind = r.Kind, active = false, by_system = true }, "The reviewer was deactivated.", SiteId: sites.GetValueOrDefault(r.LinkId)), ct);
        foreach (var l in await db.Set<IntakeLink>().Where(x => linkIds.Contains(x.Id) && x.Status == Statuses.Enabled).ToListAsync(ct))
        {
            if ((await ReviewerGapsAsync(l, userId, ct)).Count == 0) continue;
            await DisableCoreAsync(l, "Disabled by the system: a reviewer was deactivated and the link no longer has the reviewers it needs.", system: true, ct);
            log.LogWarning("Intake link {LinkId} disabled by the system: reviewers below the minimum", l.Id);
        }
    }

    // ------------------------------------------------------------------------------------------------ L4 rotate, L5 extend

    /// <summary>
    /// L4: the old row is retired at once (no grace unless days and a reason are given, R-4, at most <see cref="MaxGraceDaysAsync"/>);
    /// a new row with the same settings, reviewers and state and a new token replaces it. The new token is answered once.
    /// </summary>
    public async Task<IntakeLinkIssued> RotateAsync(Guid id, LinkActionBody req, string publicBase, CancellationToken ct = default)
    {
        var old = await FindAsync(id, ct);
        CheckRowVersion(old, req.RowVersion);
        if (old.Status is not (Statuses.Enabled or Statuses.Disabled)) throw new CodedException(409, RequestCodes.LinkState, "Only an enabled or disabled link can be rotated.");
        var reason = RequestRules.Clean(req.Reason);
        var days = req.GraceDays ?? 0;
        var errors = new Dictionary<string, string[]>();
        var maxGrace = await MaxGraceDaysAsync(ct);
        if (days < 0 || days > maxGrace) errors["graceDays"] = [$"Choose 0 to {maxGrace} days."];
        else if (days > 0 && reason is null) errors["reason"] = ["Give the reason the old link keeps working."];
        if (reason is { Length: > ReasonMax }) errors["reason"] = [$"Keep the reason to {ReasonMax} characters."];
        if (errors.Count > 0) throw new ValidationException(errors);

        var now = clock.UtcNow;
        var token = RequestTokens.New(RequestTokens.LinkTokenBytes);
        var fresh = new IntakeLink
        {
            Id = Ids.New(), SiteId = old.SiteId, Label = old.Label, TokenHash = RequestTokens.Hash(token), Status = old.Status, ExpiresAt = old.ExpiresAt,
            ScopeLocationId = old.ScopeLocationId, ShowSiteName = old.ShowSiteName, EmergencyNotice = old.EmergencyNotice, HoldUnknownContacts = old.HoldUnknownContacts,
            RatePerIpHour = old.RatePerIpHour, RatePerLinkHour = old.RatePerLinkHour, RatePerContactDay = old.RatePerContactDay, SafetyBypassPerLinkHour = old.SafetyBypassPerLinkHour,
            SafetyBypassPerContactDay = old.SafetyBypassPerContactDay, ProofOfWork = old.ProofOfWork, AttachmentsEnabled = old.AttachmentsEnabled, RotatedFromId = old.Id,
        };
        var oldStatus = old.Status;
        old.Status = Statuses.Retired;
        old.RetiredAt = now;
        old.GraceUntil = days > 0 ? now.AddDays(days) : null;
        old.GraceReason = days > 0 ? reason : null;
        db.Add(fresh);
        foreach (var r in await db.Set<IntakeReviewer>().AsNoTracking().Where(r => r.LinkId == old.Id && r.Active).ToListAsync(ct))
        {
            db.Add(new IntakeReviewer { Id = Ids.New(), LinkId = fresh.Id, UserId = r.UserId, Kind = r.Kind, Active = true });
        }

        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(RequestEvents.LinkRotated, RequestEntityTypes.IntakeLink, old.Id, new { status = oldStatus },
            new { status = old.Status, new_link_id = fresh.Id, grace_until = old.GraceUntil, grace_reason = old.GraceReason }, reason, SiteId: old.SiteId), ct);
        await audit.WriteAsync(new AuditEntry(RequestEvents.LinkRotated, RequestEntityTypes.IntakeLink, fresh.Id, null,
            new { status = fresh.Status, rotated_from_id = old.Id }, reason, SiteId: fresh.SiteId), ct);
        await qrOnce.ForgetAsync(old.OrgId, old.Id, ct);
        await qrOnce.PutAsync(fresh.OrgId, fresh.Id, token, ct);
        log.LogInformation("Intake link {LinkId} rotated to {NewLinkId} (grace {GraceDays} days)", old.Id, fresh.Id, days);
        return new IntakeLinkIssued(await ViewAsync(fresh, ct), token, PublicUrl(publicBase, token));
    }

    public async Task<IntakeLinkView> ExtendAsync(Guid id, LinkActionBody req, CancellationToken ct = default)
    {
        var l = await FindAsync(id, ct);
        CheckRowVersion(l, req.RowVersion);
        if (l.Status == Statuses.Retired) throw new CodedException(409, RequestCodes.LinkState, "A retired link cannot be extended.");
        if (req.ExpiresAt is not { } until || until <= clock.UtcNow) throw new ValidationException("expiresAt", "Choose an expiry later than now.");
        var before = new { status = l.Status, expires_at = l.ExpiresAt };
        l.ExpiresAt = until;
        if (l.Status == Statuses.Expired) l.Status = Statuses.Enabled; // L5: expired -> enabled
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(RequestEvents.LinkExpiryExtended, RequestEntityTypes.IntakeLink, l.Id, before, new { status = l.Status, expires_at = l.ExpiresAt },
            RequestRules.Clean(req.Reason), SiteId: l.SiteId), ct);
        return await ViewAsync(l, ct);
    }

    // ------------------------------------------------------------------------------------------------ QR (MOB-03)

    /// <summary>The QR of the link's URL, served once right after create or rotate (audited qr_printed); afterwards 409 token_not_retrievable.</summary>
    public async Task<string> QrOnceAsync(Guid id, string publicBase, CancellationToken ct = default)
    {
        var l = await FindAsync(id, ct, track: false);
        var token = await qrOnce.TakeAsync(l.OrgId, l.Id, ct)
                    ?? throw new CodedException(409, RequestCodes.TokenNotRetrievable, "The link's code was shown when it was made and is not kept. Rotate the link to print a new code.");
        await audit.WriteAsync(new AuditEntry(RequestEvents.LinkQrPrinted, RequestEntityTypes.IntakeLink, l.Id, null, new { status = l.Status }, SiteId: l.SiteId), ct);
        return codes.QrSvg(PublicUrl(publicBase, token), "Q");
    }

    // ------------------------------------------------------------------------------------------------ L6 expire (job)

    /// <summary>L6: enabled links whose expiry has passed become expired (system job, each Worker cycle, idempotent).</summary>
    public async Task<int> ExpireDueAsync(CancellationToken ct = default)
    {
        var now = clock.UtcNow;
        var due = await db.Set<IntakeLink>().Where(l => l.Status == Statuses.Enabled && l.ExpiresAt != null && l.ExpiresAt <= now).ToListAsync(ct);
        foreach (var l in due)
        {
            l.Status = Statuses.Expired;
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync(new AuditEntry(RequestEvents.LinkExpired, RequestEntityTypes.IntakeLink, l.Id, new { status = Statuses.Enabled }, new { status = l.Status, expires_at = l.ExpiresAt },
                SiteId: l.SiteId), ct);
        }

        // Run 18 R1 (FX18-2, F1974): a sealed QR token nobody took within its 10 minutes is cleared (UPDATE, never DELETE)
        // scope 0 fix (F2036): the raw statement names the organization like every raw tenant statement (RLS also limits it)
        var org = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        await db.Database.ExecuteSqlAsync($"""
            UPDATE app.intake_link_qr_once SET qr_token_sealed = NULL, row_version = row_version + 1, updated_by = {SystemActor.Id}
            WHERE org_id = {org} AND qr_token_sealed IS NOT NULL AND expires_at <= now()
            """, ct);
        return due.Count;
    }

    // ------------------------------------------------------------------------------------------------ helpers

    public static string PublicUrl(string publicBase, string token) => $"{publicBase.TrimEnd('/')}/r/{token}";

    private static void CheckRowVersion(IntakeLink l, int? rowVersion)
    {
        if (rowVersion is { } rv && rv != l.RowVersion) throw new ConcurrencyException();
    }

    private static object Snapshot(IntakeLink l) => new
    {
        site_id = l.SiteId, label = l.Label, status = l.Status, expires_at = l.ExpiresAt, scope_location_id = l.ScopeLocationId, show_site_name = l.ShowSiteName,
        emergency_notice = l.EmergencyNotice, hold_unknown_contacts = l.HoldUnknownContacts,
        rate_per_ip_hour = l.RatePerIpHour, rate_per_link_hour = l.RatePerLinkHour, rate_per_contact_day = l.RatePerContactDay,
        safety_bypass_per_link_hour = l.SafetyBypassPerLinkHour, safety_bypass_per_contact_day = l.SafetyBypassPerContactDay,
    };

    /// <summary>A link's own limits must sit inside the ranges of Requests spec section 6 (null = the rule value).</summary>
    private static void CheckLimits(SaveIntakeLink req, Dictionary<string, string[]> errors)
    {
        static void One(Dictionary<string, string[]> errors, string field, int? value, int max)
        {
            if (value is { } v && (v < 1 || v > max)) errors[field] = [$"Choose a number from 1 to {max}, or leave it empty to use the organization setting."];
        }
        One(errors, "ratePerIpHour", req.RatePerIpHour, IntakeLinkLimitRanges.PerIpHourMax);
        One(errors, "ratePerLinkHour", req.RatePerLinkHour, IntakeLinkLimitRanges.PerLinkHourMax);
        One(errors, "ratePerContactDay", req.RatePerContactDay, IntakeLinkLimitRanges.PerContactDayMax);
        One(errors, "safetyBypassPerLinkHour", req.SafetyBypassPerLinkHour, IntakeLinkLimitRanges.SafetyBypassPerLinkHourMax);
        One(errors, "safetyBypassPerContactDay", req.SafetyBypassPerContactDay, IntakeLinkLimitRanges.SafetyBypassPerContactDayMax);
    }
}

/// <summary>Spec 5.2: a deactivated reviewer can leave a link without the reviewers it needs; the link is then disabled by the system.</summary>
public sealed class IntakeReviewerWatch(IntakeLinkService links) : IUserDeactivationListener
{
    public Task UserDeactivatedAsync(Guid userId, CancellationToken ct = default) => links.OnUserDeactivatedAsync(userId, ct);
}
