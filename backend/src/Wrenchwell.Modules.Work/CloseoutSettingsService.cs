using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Config.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;
using K = Wrenchwell.Modules.Work.Contracts.CloseoutRuleKeys;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// The closeout settings (Run 3 R6a; Functional Spec Closeout v1 section 7; F90, F92, F97, F98): reopen window, creator exception,
/// failure fields shown and the low-risk criticality rank. Nothing is stored outside rule data. Run 7 CO-R7-3 (F114; ruling RS): a change
/// is a DRAFT organization version of rule set workorders.closeout and takes effect only when a DIFFERENT administrator approves it (the
/// fixed separation of rule data, IApprovalPolicy.EnsureSeparateApprover, as RulesService.ApproveAsync; not a setting, no break-glass path):
/// the approval supersedes the previous approved version and stamps the approver, then workorders.closeout.settings_updated records old
/// and new values. One open draft per organization; the drafter may withdraw it and another administrator may reject it (status
/// withdrawn, M075). An organization with one administrator therefore cannot change these settings until a second exists. Closed orders
/// never change (each round stores its mode).
/// </summary>
public sealed class CloseoutSettingsService(AppDbContext db, IAuditWriter audit, IActorContext actor, IClock clock, RuleLookup rules, IApprovalPolicy approvals,
    ILogger<CloseoutSettingsService> log)
{
    private const int ReopenMin = 1;
    private const int ReopenMax = 365;
    private const int FieldsMin = 1;
    private const int FieldsMax = 6;
    private const int RankMin = 1;
    private const int RankMax = short.MaxValue;
    private const int ReasonMax = 1000;
    private const string Citation = "Organization setting changed in Closeout settings";
    private const string Approved = "approved";
    private const string Superseded = "superseded";
    private const string Draft = "draft";
    private const string Withdrawn = "withdrawn";

    public async Task<CloseoutSettingsView> GetAsync(CancellationToken ct = default)
    {
        var today = await BusinessDate.TodayAsync(db, ct);
        var current = await CurrentSetAsync(today, ct);
        return new CloseoutSettingsView(
            await IntAsync(K.ReopenWindowDays, ct), await rules.BoolAsync(K.RuleSet, K.VerifierMayBeCreator, ct), await IntAsync(K.FailureFieldsMax, ct),
            await IntAsync(K.LowRiskExcludedRankMax, ct), (int?)(await rules.TryGetAsync(K.RuleSet, K.AutoCloseDays, null, ct))?.Number,
            current?.Version, current?.OrgId is null ? "platform" : "organization", current?.EffectiveFrom ?? today, current?.SourceCitation,
            current is { OrgId: not null } own ? own.RowVersion : 0, await PendingDraftAsync(ct));
    }

    /// <summary>PUT: validates and stores the change as the organization's one open DRAFT (nothing takes effect until another administrator approves).</summary>
    public async Task<CloseoutSettingsView> SaveAsync(SaveCloseoutSettings req, CancellationToken ct = default)
    {
        var orgId = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        await LockAsync(orgId, ct);
        var before = await GetAsync(ct);
        if ((req.RowVersion is { } rv && rv != before.RowVersion) || (req.Version is { } v && before.Source == "organization" && v != before.Version))
        {
            throw new ConcurrencyException(before);
        }

        var today = await BusinessDate.TodayAsync(db, ct);
        var reopen = req.ReopenWindowDays ?? before.ReopenWindowDays;
        var creator = req.VerifierMayBeCreator ?? before.VerifierMayBeCreator;
        var fields = req.FailureFieldsMax ?? before.FailureFieldsMax;
        var rank = req.LowRiskExcludedRankMax ?? before.LowRiskExcludedRankMax;
        var from = req.EffectiveFrom ?? today;
        var errors = Validate(reopen, fields, rank);
        if (from < today) errors["effectiveFrom"] = ["A setting cannot start before today."]; // the approve path has its own start-date check
        if (errors.Count > 0) throw new ValidationException(errors);
        if (reopen == before.ReopenWindowDays && creator == before.VerifierMayBeCreator && fields == before.FailureFieldsMax && rank == before.LowRiskExcludedRankMax
            && req.EffectiveFrom is null)
        {
            return before;
        }

        if (before.PendingDraft is { } open)
        {
            throw new CodedException(409, CloseoutCodes.SettingsDraftOpen,
                "A change to the closeout settings is already waiting for approval. Approve, reject or withdraw it before drafting another.",
                new Dictionary<string, object?> { ["draft"] = open });
        }

        var version = (await db.Set<RuleSet>().Where(s => s.Name == K.RuleSet && s.OrgId == orgId).MaxAsync(s => (int?)s.Version, ct) ?? 0) + 1;
        var set = new RuleSet { OrgId = orgId, Id = Ids.New(), Name = K.RuleSet, Version = version, EffectiveFrom = from, Status = Draft, SourceCitation = Citation };
        db.Add(set);
        void Number(string key, int value, string unit) => db.Add(new RuleValue
        {
            OrgId = orgId, Id = Ids.New(), RuleSetId = set.Id, RuleKey = key, ValueKind = "number", ValueNumber = value, Unit = unit, Citation = Citation, EffectiveFrom = from,
        });
        Number(K.ReopenWindowDays, reopen, "days");
        Number(K.FailureFieldsMax, fields, "fields");
        Number(K.LowRiskExcludedRankMax, rank, "rank");
        db.Add(new RuleValue
        {
            OrgId = orgId, Id = Ids.New(), RuleSetId = set.Id, RuleKey = K.VerifierMayBeCreator, ValueKind = "bool", ValueBool = creator, Citation = Citation, EffectiveFrom = from,
        });
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(CloseoutEvents.SettingsDrafted, "rule_set", set.Id, Values(before),
            new { reopen_window_days = reopen, creator_may_verify = creator, failure_fields_max = fields, low_risk_excluded_rank_max = rank, version, effective_from = from }), ct);
        log.LogInformation("Closeout settings drafted: organization version {Version} of {RuleSet} effective {From}", version, K.RuleSet, from);
        return await GetAsync(ct);
    }

    /// <summary>
    /// POST {draftId}/approve: a DIFFERENT administrator approves the open draft (made here or through the generic rule-set route), which then
    /// takes effect from its start date: 403 for the drafter (also on the drafter's behalf through a delegation), 404 for a draft that is not
    /// this organization's, 409 for a draft that is no longer open, 422 when its start date has passed (the draft stays open).
    /// </summary>
    public async Task<CloseoutSettingsView> ApproveAsync(Guid draftId, CancellationToken ct = default)
    {
        var orgId = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        await LockAsync(orgId, ct);
        var set = await DraftForChangeAsync(orgId, draftId, ct);
        approvals.EnsureSeparateApprover(set.CreatedBy, actor.ActorId, "You drafted these settings; another administrator must approve them.");
        var today = await BusinessDate.TodayAsync(db, ct);
        if (set.EffectiveFrom < today)
        {
            throw new ValidationException("effectiveFrom", "The start date of this change has passed. Withdraw it and draft the change again.");
        }

        var before = await GetAsync(ct);
        var drafted = await DraftValuesAsync(set.Id, before, ct);
        // Review fix round 1 (2): the approved values pass the same checks as a save (a draft may come from the generic route or old data)
        var invalid = Validate(drafted.ReopenWindowDays, drafted.FailureFieldsMax, drafted.LowRiskExcludedRankMax);
        if (invalid.Count > 0) throw new ValidationException(invalid);
        // Review fix round 1 (3): an older draft never rolls back a newer approved version
        if (await db.Set<RuleSet>().AnyAsync(s => s.Name == K.RuleSet && s.OrgId == orgId && s.Status == Approved && s.Version > set.Version, ct))
        {
            throw new ConflictException("A newer version of the closeout settings was approved after this draft. Withdraw it and draft the change again.");
        }

        var previous = await db.Set<RuleSet>().Where(s => s.Name == K.RuleSet && s.OrgId == orgId && s.Status == Approved && s.Id != set.Id).ToListAsync(ct);
        foreach (var p in previous)
        {
            p.Status = Superseded;
            if (p.EffectiveTo is null || p.EffectiveTo > set.EffectiveFrom) p.EffectiveTo = set.EffectiveFrom > p.EffectiveFrom ? set.EffectiveFrom : null;
        }

        set.Status = Approved;
        set.ApprovedBy = actor.ActorId;
        set.ApprovedAt = clock.UtcNow;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(CloseoutEvents.SettingsUpdated, "rule_set", set.Id, Values(before),
            new
            {
                reopen_window_days = drafted.ReopenWindowDays, creator_may_verify = drafted.VerifierMayBeCreator, failure_fields_max = drafted.FailureFieldsMax,
                low_risk_excluded_rank_max = drafted.LowRiskExcludedRankMax, version = set.Version, effective_from = set.EffectiveFrom,
            }), ct);
        log.LogInformation("Closeout settings approved: organization version {Version} of {RuleSet} effective {From}", set.Version, K.RuleSet, set.EffectiveFrom);
        return await GetAsync(ct);
    }

    /// <summary>POST {draftId}/reject: the drafter withdraws, or another administrator rejects, the open draft with a reason (status withdrawn, final).</summary>
    public async Task<CloseoutSettingsView> RejectAsync(Guid draftId, RejectCloseoutDraft? req, CancellationToken ct = default)
    {
        var orgId = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var reason = req?.Reason?.Trim() ?? string.Empty;
        if (reason.Length is 0 or > ReasonMax) throw new ValidationException("reason", $"Give a reason of 1 to {ReasonMax} characters.");
        await LockAsync(orgId, ct);
        var set = await DraftForChangeAsync(orgId, draftId, ct);
        var byDrafter = set.CreatedBy == actor.ActorId;
        set.Status = Withdrawn;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(CloseoutEvents.SettingsRejected, "rule_set", set.Id, new { status = Draft, version = set.Version },
            new { status = Withdrawn, version = set.Version, withdrawn_by_drafter = byDrafter }, reason), ct);
        log.LogInformation("Closeout settings draft {Version} of {RuleSet} withdrawn", set.Version, K.RuleSet);
        return await GetAsync(ct);
    }

    /// <summary>The value ranges (review fix round 2, 28: the start date is checked by each caller once, not here as well).</summary>
    private static Dictionary<string, string[]> Validate(int reopen, int fields, int rank)
    {
        var errors = new Dictionary<string, string[]>();
        if (reopen is < ReopenMin or > ReopenMax) errors["reopenWindowDays"] = [$"Use {ReopenMin} to {ReopenMax} days."];
        if (fields is < FieldsMin or > FieldsMax) errors["failureFieldsMax"] = [$"Use {FieldsMin} to {FieldsMax} fields."];
        if (rank is < RankMin or > RankMax) errors["lowRiskExcludedRankMax"] = [$"Use a rank of {RankMin} or more."];
        return errors;
    }

    /// <summary>
    /// The audit payload of the settings. Run 7 CO-R7-3: the creator exception is named creator_may_verify in the audit, because the audit
    /// writer redacts every member with a "verifier" segment (a WebAuthn and PKCE secret word), which made the old and new values of
    /// verifier_may_be_creator read "[redacted]" in every settings_updated row since Run 3 (FND-R7-3).
    /// </summary>
    private static object Values(CloseoutSettingsView v) => new
    {
        reopen_window_days = v.ReopenWindowDays, creator_may_verify = v.VerifierMayBeCreator, failure_fields_max = v.FailureFieldsMax,
        low_risk_excluded_rank_max = v.LowRiskExcludedRankMax, version = v.Version, source = v.Source,
    };

    /// <summary>One change at a time per organization: drafting, approving and rejecting serialise on this transaction lock.</summary>
    private Task LockAsync(Guid orgId, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({"workorders.closeout:" + orgId}, 0))", ct);

    private async Task<RuleSet> DraftForChangeAsync(Guid orgId, Guid draftId, CancellationToken ct)
    {
        var set = await db.Set<RuleSet>().SingleOrDefaultAsync(s => s.Id == draftId && s.OrgId == orgId && s.Name == K.RuleSet, ct)
            ?? throw new NotFoundException("Closeout settings draft");
        if (set.Status != Draft) throw new ConflictException("Only an open draft can be approved, rejected or withdrawn.");
        return set;
    }

    /// <summary>The open draft of this organization (newest first: the generic rule-set route may have made one), or null.</summary>
    private async Task<CloseoutPendingDraft?> PendingDraftAsync(CancellationToken ct)
    {
        if (db.ScopeOrgId is not { } orgId) return null;
        var draft = await db.Set<RuleSet>().AsNoTracking().Where(s => s.Name == K.RuleSet && s.OrgId == orgId && s.Status == Draft)
            .OrderByDescending(s => s.Version).FirstOrDefaultAsync(ct);
        if (draft is null) return null;
        var drafter = await db.Set<AppUser>().AsNoTracking().Where(u => u.Id == draft.CreatedBy).Select(u => u.FullName).FirstOrDefaultAsync(ct);
        var values = await db.Set<RuleValue>().AsNoTracking().Where(v => v.RuleSetId == draft.Id).ToListAsync(ct);
        int? Num(string key) => values.FirstOrDefault(v => v.RuleKey == key)?.ValueNumber is { } n ? (int)n : null;
        return new CloseoutPendingDraft(draft.Id, draft.Version, Num(K.ReopenWindowDays), values.FirstOrDefault(v => v.RuleKey == K.VerifierMayBeCreator)?.ValueBool,
            Num(K.FailureFieldsMax), Num(K.LowRiskExcludedRankMax), draft.EffectiveFrom, draft.CreatedBy, drafter, draft.CreatedAt, draft.CreatedBy == actor.ActorId);
    }

    /// <summary>The values a draft sets; a key the draft does not carry (a generic-route draft) keeps the value in force.</summary>
    private async Task<CloseoutSettingsView> DraftValuesAsync(Guid setId, CloseoutSettingsView before, CancellationToken ct)
    {
        var values = await db.Set<RuleValue>().AsNoTracking().Where(v => v.RuleSetId == setId).ToListAsync(ct);
        int Num(string key, int fallback) => values.FirstOrDefault(v => v.RuleKey == key)?.ValueNumber is { } n ? (int)n : fallback;
        return before with
        {
            ReopenWindowDays = Num(K.ReopenWindowDays, before.ReopenWindowDays),
            VerifierMayBeCreator = values.FirstOrDefault(v => v.RuleKey == K.VerifierMayBeCreator)?.ValueBool ?? before.VerifierMayBeCreator,
            FailureFieldsMax = Num(K.FailureFieldsMax, before.FailureFieldsMax),
            LowRiskExcludedRankMax = Num(K.LowRiskExcludedRankMax, before.LowRiskExcludedRankMax),
        };
    }

    private async Task<int> IntAsync(string key, CancellationToken ct) => await rules.IntAsync(K.RuleSet, key, ct);

    /// <summary>The version that applies today: the organization's own approved one first, else the platform's.</summary>
    private async Task<RuleSet?> CurrentSetAsync(DateOnly today, CancellationToken ct) =>
        await db.Set<RuleSet>().AsNoTracking()
            .Where(s => s.Name == K.RuleSet && (s.Status == Approved || s.Status == Superseded) && s.EffectiveFrom <= today && (s.EffectiveTo == null || s.EffectiveTo > today))
            .OrderBy(s => s.OrgId == null).ThenByDescending(s => s.Version).FirstOrDefaultAsync(ct);
}
