using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Operations.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Operations;

/// <summary>
/// Per-tenant limits (PLT-49). The limit is the organization's own platform.tenant_limit row (operator data, read-only
/// to the application) or the platform default in rule set platform.operations_defaults. Usage counters
/// (platform.tenant_usage_counter) are maintained here. There is no seat limit: users are never counted against one.
/// </summary>
public sealed class TenantLimits(AppDbContext db, RuleLookup rules, IClock clock, ILogger<TenantLimits> log) : ITenantLimits
{
    public const string RuleSet = "platform.operations_defaults";

    private static readonly Dictionary<string, (string RuleKey, string Unit)> Defaults = new()
    {
        [LimitKinds.RequestsPerPeriod] = ("limit.requests_per_period", "requests"),
        [LimitKinds.FileStorageBytes] = ("limit.file_storage_bytes", "bytes"),
        [LimitKinds.ConcurrentJobs] = ("limit.concurrent_jobs", "jobs"),
        [LimitKinds.ImportRows] = ("limit.import_rows", "rows"),
    };

    public async Task EnsureWithinAsync(string kind, long amount = 1, CancellationToken ct = default)
    {
        if (!Defaults.ContainsKey(kind)) throw new ArgumentOutOfRangeException(nameof(kind), kind, "unknown limit kind");
        var orgId = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var (limit, unit, _) = await LimitAsync(kind, ct);
        var current = await CurrentAsync(kind, count: true, ct);
        if (LimitDecision.Exceeds(current, amount, limit))
        {
            // the breach is visible to the operator in the structured log (organization id, kind, limit, usage)
            log.LogWarning("Tenant limit reached for organization {OrgId}: {Kind} limit {Limit} {Unit}, current {Current}, requested {Amount}", orgId, kind, limit, unit, current, amount);
            throw new TenantLimitExceededException(kind, limit, current, Message(kind, limit, unit, current));
        }

        if (kind == LimitKinds.RequestsPerPeriod) await CountRequestAsync(orgId, amount, ct);
    }

    public async Task<IReadOnlyList<LimitStatus>> StatusAsync(CancellationToken ct = default)
    {
        var list = new List<LimitStatus>();
        foreach (var kind in LimitKinds.All)
        {
            var (limit, unit, source) = await LimitAsync(kind, ct);
            list.Add(new LimitStatus(kind, limit, unit, await CurrentAsync(kind, count: false, ct), source));
        }

        return list;
    }

    private async Task<(decimal Limit, string Unit, string Source)> LimitAsync(string kind, CancellationToken ct)
    {
        var today = DateOnly.FromDateTime(clock.UtcNow.UtcDateTime);
        var own = await db.Set<TenantLimit>().AsNoTracking().Where(l => l.LimitKind == kind && l.EffectiveFrom <= today)
            .OrderByDescending(l => l.EffectiveFrom).FirstOrDefaultAsync(ct);
        if (own is not null) return (own.LimitValue, own.Unit, "organization limit");
        var (key, unit) = Defaults[kind];
        var v = await rules.GetAsync(RuleSet, key, null, ct);
        return (v.Number ?? throw new InvalidOperationException($"Rule {RuleSet}/{key} is not a number."), v.Unit ?? unit, $"platform default ({v.Citation})");
    }

    private async Task<long> CurrentAsync(string kind, bool count, CancellationToken ct)
    {
        switch (kind)
        {
            case LimitKinds.RequestsPerPeriod:
            {
                var period = await rules.IntAsync(RuleSet, "limit.request_period_seconds", ct);
                var c = await db.Set<TenantUsageCounter>().AsNoTracking().SingleOrDefaultAsync(x => x.Metric == "requests", ct);
                return c is null || c.MeasuredAt <= clock.UtcNow.AddSeconds(-period) ? 0 : c.MetricValue;
            }

            case LimitKinds.FileStorageBytes:
            {
                var bytes = await db.Set<FileObject>().Where(f => f.Status == "stored").SumAsync(f => (long?)f.SizeBytes, ct) ?? 0;
                if (count) await UpsertAsync("file_bytes", bytes, replace: true, ct);
                return bytes;
            }

            case LimitKinds.ConcurrentJobs:
                return await db.Set<BackgroundJobRecord>().CountAsync(j => j.Status == "queued" || j.Status == "running", ct);

            default:
                return 0;
        }
    }

    /// <summary>Fixed window per organization: the counter restarts when its window (rule data) has passed.</summary>
    private async Task CountRequestAsync(Guid orgId, long amount, CancellationToken ct)
    {
        var period = await rules.IntAsync(RuleSet, "limit.request_period_seconds", ct);
        var now = clock.UtcNow;
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO platform.tenant_usage_counter (org_id, id, metric, metric_value, measured_at, created_by, updated_by)
            VALUES ({orgId}, {Ids.New()}, 'requests', {amount}, {now}, {SystemActor.Id}, {SystemActor.Id})
            ON CONFLICT (org_id, metric) DO UPDATE SET
              metric_value = CASE WHEN platform.tenant_usage_counter.measured_at <= {now.AddSeconds(-period)} THEN {amount} ELSE platform.tenant_usage_counter.metric_value + {amount} END,
              measured_at = CASE WHEN platform.tenant_usage_counter.measured_at <= {now.AddSeconds(-period)} THEN {now} ELSE platform.tenant_usage_counter.measured_at END,
              updated_at = {now}, row_version = platform.tenant_usage_counter.row_version + 1
            """, ct);
    }

    private async Task UpsertAsync(string metric, long value, bool replace, CancellationToken ct)
    {
        var orgId = db.ScopeOrgId!.Value;
        var now = clock.UtcNow;
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO platform.tenant_usage_counter (org_id, id, metric, metric_value, measured_at, created_by, updated_by)
            VALUES ({orgId}, {Ids.New()}, {metric}, {value}, {now}, {SystemActor.Id}, {SystemActor.Id})
            ON CONFLICT (org_id, metric) DO UPDATE SET metric_value = CASE WHEN {replace} THEN {value} ELSE platform.tenant_usage_counter.metric_value + {value} END,
              measured_at = {now}, updated_at = {now}, row_version = platform.tenant_usage_counter.row_version + 1
            """, ct);
    }

    private static string Message(string kind, decimal limit, string unit, long current) => kind switch
    {
        LimitKinds.RequestsPerPeriod => $"Your organization has reached its request limit of {limit:0.##} {unit} per period ({current} used). Try again shortly.",
        LimitKinds.FileStorageBytes => $"Your organization has reached its storage quota of {limit:0.##} {unit} ({current} {unit} stored).",
        LimitKinds.ConcurrentJobs => $"Your organization has reached its limit of {limit:0.##} concurrent background {unit} ({current} queued or running). Wait for one to finish.",
        LimitKinds.ImportRows => $"The import is larger than your organization's limit of {limit:0.##} {unit}.",
        _ => $"Your organization has reached its limit ({kind}: {limit:0.##} {unit}).",
    };
}

/// <summary>The limit decision itself; the numbers are data (PLT-37).</summary>
public static class LimitDecision
{
    [RuleGoverned]
    public static bool Exceeds(long current, long amount, decimal limit) => current + amount > limit;
}
