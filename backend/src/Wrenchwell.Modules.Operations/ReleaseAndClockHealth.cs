using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Notifications.Contracts;
using Wrenchwell.Modules.Platform.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Operations;

// ================================================================================================ views (R7Support T5, T6)

public sealed record ReleaseLastCheck(string Outcome, DateTimeOffset RunAt);

public sealed record ReleaseView(string Version, DateOnly? ReleasedOn, string? Build, JsonNode? ChangeList, JsonNode? MigrationList, string? PreviousVersion, string? UpgradeOutcome,
    DateTimeOffset? UpgradePerformedAt, string Source, DateTimeOffset RecordedAt, ReleaseLastCheck? LastCheck);

public sealed record ReleasesView(IReadOnlyList<ReleaseView> Releases);

public sealed record InstallCheckView(Guid Id, Guid ReleaseRecordId, string? Version, DateTimeOffset RunAt, string Trigger, string Outcome, JsonNode? Checks);

public sealed record InstallChecksView(IReadOnlyList<InstallCheckView> Results);

public sealed record ClockCheckView(Guid Id, DateTimeOffset CheckedAt, string Outcome, string CheckBasis, long HostOffsetMs, int RoundTripMs, string? ProviderName,
    long? ProviderOffsetMs, long ToleranceMs, Guid? EpisodeId, bool Notified);

public sealed record ClockEpisodeView(Guid EpisodeId, DateTimeOffset Since, long LatestOffsetMs);

public sealed record ClockSettingsView(int ToleranceSeconds, int CheckIntervalMinutes, string Provider);

public sealed record ClockHealthView(ClockCheckView? Latest, ClockEpisodeView? OpenEpisode, IReadOnlyList<ClockCheckView> Checks, ClockSettingsView Settings);

public sealed record SaveClockSettings(int? ToleranceSeconds, int? CheckIntervalMinutes, string? Provider);

/// <summary>The release record source (release-record.json): version, released_on, build, change_list, migration_list.</summary>
public sealed record ReleaseSource(string Version, DateOnly? ReleasedOn, string? Build, JsonArray ChangeList, JsonArray MigrationList);

/// <summary>Run 9 R7: an external account (sign-only or external read) reads none of the R7 platform data (ruling K718, RS external accounts).</summary>
internal static class R7External
{
    public static async Task<bool> IsExternalAsync(AppDbContext db, IActorContext actor, CancellationToken ct) =>
        actor.ActorKind == ActorKind.User && await db.Set<ExternalAccount>().AsNoTracking().AnyAsync(a => a.UserId == actor.ActorId, ct);
}

// ================================================================================================ PEN-50 release evidence

/// <summary>
/// Run 9 R7 (PEN-50, D23, SAF-50a to d; K6 A1: nothing writes installation_profile, so the trigger is the RUNNING build's release record;
/// contract R7Support T5). The build resource release-record.json (embedded in the Api and the Worker; Release:RecordFile replaces it, read
/// at every run) is copied into app.release_record once per organization and version (ux_release_record_version: a second run or a second
/// Worker is a no-op): previous_version is the organization's newest earlier version (source install when none, else upgrade with the outcome
/// and time of the newest ops upgrade row to the version, read through <see cref="IUpgradeLogReader"/>), audited
/// platform.release_record.recorded in the same transaction, then the self-check runs with trigger install or upgrade.
/// </summary>
public sealed class ReleaseRecordService(AppDbContext db, IAuditWriter audit, IUpgradeLogReader upgrades, InstallCheckService checks, IConfiguration cfg, IActorContext actor)
{
    public const string RecordFileKey = "Release:RecordFile";
    public const string ResourceName = "release-record.json";

    /// <summary>The release of the running build (the Release:RecordFile seam, else the embedded resource), or null when none is shipped.</summary>
    public ReleaseSource? Source()
    {
        string? text = null;
        if (cfg[RecordFileKey] is { Length: > 0 } path && File.Exists(path)) text = File.ReadAllText(path);
        else
        {
            foreach (var asm in new[] { Assembly.GetEntryAssembly() }.Concat(AppDomain.CurrentDomain.GetAssemblies()).OfType<Assembly>().Where(a => !a.IsDynamic))
            {
                string? name;
                try
                {
                    name = asm.GetManifestResourceNames().FirstOrDefault(n => n.EndsWith(ResourceName, StringComparison.Ordinal));
                }
                catch (NotSupportedException)
                {
                    continue;
                }

                if (name is null) continue;
                using var s = asm.GetManifestResourceStream(name);
                if (s is null) continue;
                using var r = new StreamReader(s);
                text = r.ReadToEnd();
                break;
            }
        }

        if (text is null || JsonNode.Parse(text) is not JsonObject o || (string?)o["version"] is not { Length: > 0 } version) return null;
        DateOnly? released = DateOnly.TryParseExact((string?)o["released_on"], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
        return new ReleaseSource(version, released, (string?)o["build"], o["change_list"] as JsonArray ?? [], o["migration_list"] as JsonArray ?? []);
    }

    /// <summary>The Worker step: records the running release when the organization has none of that version; null when nothing was written.</summary>
    public async Task<ReleaseRecord?> RecordCurrentAsync(CancellationToken ct = default)
    {
        if (Source() is not { } src) return null;
        if (await db.Set<ReleaseRecord>().AsNoTracking().AnyAsync(r => r.Version == src.Version, ct)) return null;
        var orgId = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var versions = await db.Set<ReleaseRecord>().AsNoTracking().Select(r => r.Version).ToListAsync(ct);
        var previous = versions.Where(v => Compare(v, src.Version) < 0).OrderByDescending(v => v, Comparer<string>.Create(Compare)).FirstOrDefault();
        var facts = previous is null ? null : await upgrades.ForVersionAsync(src.Version, ct);
        var outcome = facts?.Outcome is { } fo && R7Values.UpgradeOutcomes.Contains(fo) ? fo : null;
        var id = Ids.New();
        var me = actor.ActorKind == ActorKind.User ? actor.ActorId : SystemActor.Id;
        var source = previous is null ? R7Values.SourceInstall : R7Values.SourceUpgrade;
        var change = src.ChangeList.ToJsonString();
        var migrations = src.MigrationList.ToJsonString();
        var performed = outcome is null ? null : facts!.FinishedAt;
        // the unique key decides between two Workers: the second waits for the first and then inserts nothing
        var inserted = await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO app.release_record (org_id, id, version, released_on, build, change_list, migration_list, previous_version, upgrade_outcome, upgrade_performed_at, source,
              created_by, updated_by)
            VALUES ({orgId}, {id}, {src.Version}, {src.ReleasedOn}, {src.Build}, {change}::jsonb, {migrations}::jsonb, {previous}, {outcome}, {performed}, {source}, {me}, {me})
            ON CONFLICT (org_id, version) DO NOTHING
            """, ct);
        if (inserted == 0) return null;
        var row = await db.Set<ReleaseRecord>().AsNoTracking().SingleAsync(r => r.Id == id, ct);
        await audit.WriteAsync(new AuditEntry(PlatformR7Events.ReleaseRecorded, "release_record", row.Id, null, new
        {
            version = row.Version, released_on = row.ReleasedOn, build = row.Build, previous_version = row.PreviousVersion, source = row.Source, upgrade_outcome = row.UpgradeOutcome,
            changes = src.ChangeList.Count, migrations = src.MigrationList.Count,
        }), ct);
        await checks.RunAsync(row.Id, previous is null ? R7Values.TriggerInstall : R7Values.TriggerUpgrade, null, ct);
        return row;
    }

    /// <summary>GET /about/releases (signed in): newest first, with the last check's outcome and time only (no check details).</summary>
    public async Task<ReleasesView> ListAsync(CancellationToken ct = default)
    {
        if (await R7External.IsExternalAsync(db, actor, ct)) return new ReleasesView([]);
        var rows = await db.Set<ReleaseRecord>().AsNoTracking().ToListAsync(ct);
        var ids = rows.Select(r => r.Id).ToList();
        var last = (await db.Set<InstallCheckResult>().AsNoTracking().Where(c => ids.Contains(c.ReleaseRecordId)).ToListAsync(ct))
            .GroupBy(c => c.ReleaseRecordId).ToDictionary(g => g.Key, g => g.OrderByDescending(c => c.RunAt).ThenByDescending(c => c.Id).First());
        return new ReleasesView([.. rows.OrderByDescending(r => r.Version, Comparer<string>.Create(Compare)).ThenByDescending(r => r.RecordedAt).Select(r => new ReleaseView(
            r.Version, r.ReleasedOn, r.Build, JsonNode.Parse(r.ChangeList), JsonNode.Parse(r.MigrationList), r.PreviousVersion, r.UpgradeOutcome, r.UpgradePerformedAt, r.Source,
            r.RecordedAt, last.TryGetValue(r.Id, out var c) ? new ReleaseLastCheck(c.Outcome, c.RunAt) : null))]);
    }

    /// <summary>Version order: numeric dotted parts compared as numbers, otherwise ordinal.</summary>
    public static int Compare(string? a, string? b)
    {
        if (Version.TryParse(Core(a), out var va) && Version.TryParse(Core(b), out var vb)) return va.CompareTo(vb);
        return string.CompareOrdinal(a, b);
    }

    private static string? Core(string? v)
    {
        if (v is null) return null;
        var cut = v.IndexOfAny(['-', '+']);
        var core = cut < 0 ? v : v[..cut];
        return core.Count(c => c == '.') == 0 ? core + ".0" : core;
    }
}

/// <summary>
/// Run 9 R7 (PEN-50-AC2, AC3; T5; spec 3.2): the stored self-check of a release record: audit_chain (the chain recomputed; a break names its
/// first sequence), migrations_applied (every id of the record's migration list is in platform.migration_ids()), rls_forced (every org-owned
/// app table forces row-level security), key_ring_protected (pass, or warn when the key ring is not encrypted), clock_health (the latest
/// clock check: ok pass, anything else or none warn) and pack_content_signature (not_available). Roll-up: any fail is fail, else any warn is
/// warn, else pass; a check that throws stores error (never pass) with platform.install_check.failed, otherwise
/// platform.install_check.completed. Rows are never updated (a new run is a new row). A manual run (configuration.administer) at most once a
/// minute per organization (429).
/// </summary>
public sealed class InstallCheckService(AppDbContext db, IAuditWriter audit, IAuditChain chain, KeyRingProtectionStatus keyRing, IClock clock, IActorContext actor,
    InstallSelfChecksR3 r3)
{
    public const string Entity = "Install check";
    public static readonly TimeSpan ManualGap = TimeSpan.FromMinutes(1);

    /// <summary>U2: any fail is fail; else any warn is warn; else pass (not_available never fails).</summary>
    public static string RollUp(IEnumerable<string> checkOutcomes)
    {
        var all = checkOutcomes.ToList();
        if (all.Contains("fail")) return "fail";
        return all.Contains("warn") ? "warn" : "pass";
    }

    public async Task<InstallCheckView> ManualAsync(CancellationToken ct = default)
    {
        var now = clock.UtcNow;
        var lastManual = await db.Set<InstallCheckResult>().AsNoTracking().Where(c => c.Trigger == R7Values.TriggerManual).OrderByDescending(c => c.RunAt).Select(c => (DateTimeOffset?)c.RunAt)
            .FirstOrDefaultAsync(ct);
        if (lastManual is { } t && now - t < ManualGap && now >= t)
            throw new CodedException(429, PlatformR7Codes.RunTooSoon, "The install check ran less than a minute ago. Try again in a minute.");
        var release = await db.Set<ReleaseRecord>().AsNoTracking().ToListAsync(ct);
        var newest = release.OrderByDescending(r => r.Version, Comparer<string>.Create(ReleaseRecordService.Compare)).FirstOrDefault()
                     ?? throw new CodedException(409, "release_not_recorded", "No release is recorded for this organization yet; the Worker records it on its next cycle.");
        var row = await RunAsync(newest.Id, R7Values.TriggerManual, actor.ActorKind == ActorKind.User ? actor.ActorId : null, ct);
        return View(row, newest.Version);
    }

    /// <summary>Runs the named checks for <paramref name="releaseId"/> and stores the result (and its event) in the caller's transaction.</summary>
    public async Task<InstallCheckResult> RunAsync(Guid releaseId, string trigger, Guid? runBy, CancellationToken ct = default)
    {
        var release = await db.Set<ReleaseRecord>().AsNoTracking().SingleAsync(r => r.Id == releaseId, ct);
        var checks = new JsonArray();
        string outcome;
        var trackedBefore = db.ChangeTracker.Entries().Select(e => e.Entity).ToHashSet(ReferenceEqualityComparer.Instance);
        await db.Database.ExecuteSqlRawAsync("SAVEPOINT ww_install_check", ct);
        try
        {
            var v = await chain.VerifyAsync(ct);
            checks.Add(Check("audit_chain", v.BreakSeq is null ? "pass" : "fail",
                v.BreakSeq is { } seq ? $"The audit chain breaks at sequence {seq}: {v.Detail}" : "The audit chain recomputes without a break."));
            var applied = (await db.Database.SqlQuery<string>($"SELECT m AS \"Value\" FROM platform.migration_ids() m").ToListAsync(ct)).ToHashSet(StringComparer.Ordinal);
            var listed = (JsonNode.Parse(release.MigrationList) as JsonArray ?? []).Select(n => (string?)n).OfType<string>().ToList();
            var missing = listed.Where(m => !applied.Contains(m)).ToList();
            checks.Add(Check("migrations_applied", missing.Count == 0 ? "pass" : "fail",
                missing.Count == 0 ? $"All {listed.Count} migrations of the release are applied." : $"Not applied: {string.Join(", ", missing.Take(20))}."));
            var unforced = await db.Database.SqlQuery<string>($"""
                SELECT c.relname::text AS "Value" FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
                WHERE n.nspname = 'app' AND c.relkind IN ('r', 'p') AND NOT c.relforcerowsecurity
                  AND EXISTS (SELECT 1 FROM pg_attribute a WHERE a.attrelid = c.oid AND a.attname = 'org_id' AND NOT a.attisdropped)
                ORDER BY 1
                """).ToListAsync(ct);
            checks.Add(Check("rls_forced", unforced.Count == 0 ? "pass" : "fail",
                unforced.Count == 0 ? "Every organization-owned table forces row-level security." : $"Not forced: {string.Join(", ", unforced.Take(20))}."));
            checks.Add(Check("key_ring_protected", keyRing.Encrypted ? "pass" : "warn",
                keyRing.Encrypted ? "The key ring is encrypted at rest." : "The key ring is not encrypted at rest (set the key ring certificate)."));
            var clockOutcome = await db.Set<ClockCheck>().AsNoTracking().OrderByDescending(c => c.CheckedAt).ThenByDescending(c => c.Id).Select(c => c.Outcome).FirstOrDefaultAsync(ct);
            checks.Add(Check("clock_health", clockOutcome == R7Values.Ok ? "pass" : "warn",
                clockOutcome is null ? "No clock check is recorded yet." : $"The latest clock check: {clockOutcome}."));
            checks.Add(Check("pack_content_signature", "not_available",
                "Pack content signatures are not checked by the self-check: no signature is stored with a loaded version (a signed file is verified at import); the stored signature check is deferred."));
            // Run 15 R3 (REC-44): signature_integrity, permission_smoke, pack_content_integrity, credential_policy (read-only; the verify run row is undone below)
            await r3.AppendAsync(checks, ct);
            outcome = RollUp(checks.OfType<JsonObject>().Select(c => (string)c["outcome"]!));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            checks.Add(Check("self_check", "error", $"The self-check could not run ({ex.GetType().Name})."));
            outcome = "error";
        }

        // K738: the self-check only reads: whatever the chain verification wrote (a seal of closed days, a verification row) is undone, so a
        // self-check never changes the chain's own records (the nightly job seals and verifies); a failed statement is undone the same way
        await db.Database.ExecuteSqlRawAsync("ROLLBACK TO SAVEPOINT ww_install_check", CancellationToken.None);
        await db.Database.ExecuteSqlRawAsync("RELEASE SAVEPOINT ww_install_check", CancellationToken.None);
        foreach (var e in db.ChangeTracker.Entries().Where(e => e.Entity is AuditChainSeal or AuditChainVerification).ToList()) e.State = EntityState.Detached;
        // Run 15 R3 (REC-44): every entity tracked inside the savepoint (the signature verification run, its audit row) was undone with it
        foreach (var e in db.ChangeTracker.Entries().Where(e => !trackedBefore.Contains(e.Entity)).ToList()) e.State = EntityState.Detached;

        var me = actor.ActorKind == ActorKind.User ? actor.ActorId : SystemActor.Id;
        var row = new InstallCheckResult
        {
            Id = Ids.New(), ReleaseRecordId = releaseId, RunAt = clock.UtcNow, Trigger = trigger, RunBy = runBy, Outcome = outcome, Checks = checks.ToJsonString(),
            CreatedBy = me, UpdatedBy = me,
        };
        db.Add(row);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(outcome == "error" ? PlatformR7Events.InstallCheckFailed : PlatformR7Events.InstallCheckCompleted, "install_check_result", row.Id, null,
            new { release_record_id = releaseId, version = release.Version, trigger, outcome, checks = checks.OfType<JsonObject>().Select(c => new { code = (string?)c["code"], outcome = (string?)c["outcome"] }) }),
            ct);
        return row;
    }

    public async Task<InstallChecksView> ListAsync(int? limit, CancellationToken ct = default)
    {
        if (await R7External.IsExternalAsync(db, actor, ct)) return new InstallChecksView([]);
        var take = Math.Clamp(limit ?? 50, 1, 200);
        var rows = await db.Set<InstallCheckResult>().AsNoTracking().OrderByDescending(c => c.RunAt).ThenByDescending(c => c.Id).Take(take).ToListAsync(ct);
        var versions = await db.Set<ReleaseRecord>().AsNoTracking().ToDictionaryAsync(r => r.Id, r => r.Version, ct);
        return new InstallChecksView([.. rows.Select(r => View(r, versions.GetValueOrDefault(r.ReleaseRecordId)))]);
    }

    public async Task<InstallCheckView> GetAsync(Guid id, CancellationToken ct = default)
    {
        if (await R7External.IsExternalAsync(db, actor, ct)) throw new NotFoundException(Entity);
        var row = await db.Set<InstallCheckResult>().AsNoTracking().SingleOrDefaultAsync(c => c.Id == id, ct) ?? throw new NotFoundException(Entity);
        var version = await db.Set<ReleaseRecord>().AsNoTracking().Where(r => r.Id == row.ReleaseRecordId).Select(r => r.Version).SingleOrDefaultAsync(ct);
        return View(row, version);
    }

    private static InstallCheckView View(InstallCheckResult r, string? version) =>
        new(r.Id, r.ReleaseRecordId, version, r.RunAt, r.Trigger, r.Outcome, JsonNode.Parse(r.Checks));

    private static JsonObject Check(string code, string outcome, string detail) => new() { ["code"] = code, ["outcome"] = outcome, ["detail"] = detail };
}

// ================================================================================================ PEN-51 clock health

/// <summary>
/// Run 9 R7 (PEN-51, D23, DE4; T6; spec 3.1): one clock check stores one app.clock_check: the database clock (clock_timestamp()), the host
/// clock (IClock, the midpoint of the read), host_offset_ms = host minus database, the round trip, the tolerance (clock.tolerance_seconds) and,
/// with clock.provider set, the provider's reading (provider_offset_ms = provider minus host; basis database_and_provider). Episodes: the first
/// drift opens one (a new episode id, one clock_drift notice to the administrators, platform.clock_check.drift_detected), a drift inside it adds
/// the row only, an ok closes it (platform.clock_check.recovered); provider_unavailable changes nothing. The check never adjusts a stored
/// time and opens no network connection; time of record stays the database clock. Settings are rule values of platform.clock.
/// </summary>
public sealed class ClockHealthService(AppDbContext db, IClock clock, IEnumerable<ITimeSourceProvider> providers, IAuditWriter audit, INotifier notifier, IActorContext actor)
{
    public const string Entity = "Clock check";
    public const string RuleSet = "platform.clock";
    public const string ToleranceKey = "clock.tolerance_seconds";
    public const string IntervalKey = "clock.check_interval_minutes";
    public const string ProviderKey = "clock.provider";
    public const string NoProvider = "none";
    public const string NoticeType = "clock_drift";
    public const int ToleranceMin = 1;
    public const int ToleranceMax = 3600;
    public const int IntervalMin = 15;
    public const int IntervalMax = 1440;
    public static readonly TimeSpan ManualGap = TimeSpan.FromMinutes(1);

    public async Task<ClockSettingsView> SettingsAsync(CancellationToken ct = default)
    {
        var tolerance = await OrgRuleSettings.CurrentAsync(db, RuleSet, ToleranceKey, ct);
        var interval = await OrgRuleSettings.CurrentAsync(db, RuleSet, IntervalKey, ct);
        var provider = await OrgRuleSettings.CurrentAsync(db, RuleSet, ProviderKey, ct);
        return new ClockSettingsView((int)(tolerance?.ValueNumber ?? throw Missing(ToleranceKey)), (int)(interval?.ValueNumber ?? throw Missing(IntervalKey)),
            provider?.ValueText ?? throw Missing(ProviderKey));
    }

    private static InvalidOperationException Missing(string key) => new($"Rule {RuleSet}/{key} has no value (system seed missing?).");

    /// <summary>The Worker step: a check when the interval has passed since the last one (or <paramref name="force"/>); null when not due.</summary>
    public async Task<ClockCheck?> RunAsync(bool force, Guid? runBy, CancellationToken ct = default)
    {
        var settings = await SettingsAsync(ct);
        if (!force)
        {
            var last = await db.Set<ClockCheck>().AsNoTracking().OrderByDescending(c => c.CheckedAt).Select(c => (DateTimeOffset?)c.CheckedAt).FirstOrDefaultAsync(ct);
            if (last is { } l && await DbNowAsync(ct) - l < TimeSpan.FromMinutes(settings.CheckIntervalMinutes)) return null;
        }

        var watch = Stopwatch.StartNew();
        var host1 = clock.UtcNow;
        var dbAt = await DbNowAsync(ct);
        var host2 = clock.UtcNow;
        watch.Stop();
        var hostAt = host1 + (host2 - host1) / 2;
        var hostOffset = (long)Math.Round((hostAt - dbAt).TotalMilliseconds, MidpointRounding.AwayFromZero);
        var toleranceMs = settings.ToleranceSeconds * 1000L;
        string? providerName = settings.Provider == NoProvider ? null : settings.Provider;
        long? providerOffset = null;
        var unavailable = false;
        if (providerName is not null)
        {
            var provider = providers.FirstOrDefault(p => p.Name == providerName);
            try
            {
                if (provider is null) throw new InvalidOperationException("unknown provider");
                var reading = await provider.ReadAsync(ct);
                providerOffset = (long)Math.Round((reading - clock.UtcNow).TotalMilliseconds, MidpointRounding.AwayFromZero);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                unavailable = true;
            }
        }

        // Run 9 R6-FIX (R7-1, G2): the host-versus-database drift is evaluated first (a failing provider never masks it), then a provider failure,
        // then the provider's own drift
        var hostDrift = Math.Abs(hostOffset) > toleranceMs;
        var providerDrift = providerOffset is { } po && Math.Abs(po) > toleranceMs;
        var outcome = hostDrift ? R7Values.Drift : unavailable ? R7Values.ProviderUnavailable : providerDrift ? R7Values.Drift : R7Values.Ok;
        var open = await OpenEpisodeAsync(ct);
        Guid? episode = null;
        var notify = false;
        if (outcome == R7Values.Drift)
        {
            episode = open?.EpisodeId ?? Ids.New();
            notify = open is null;
        }

        var me = actor.ActorKind == ActorKind.User ? actor.ActorId : SystemActor.Id;
        var row = new ClockCheck
        {
            Id = Ids.New(), CheckedAt = dbAt, HostClockAt = hostAt, DbClockAt = dbAt, HostOffsetMs = hostOffset, RoundTripMs = (int)Math.Min(int.MaxValue, watch.ElapsedMilliseconds),
            ProviderName = providerName, ProviderOffsetMs = providerOffset, ToleranceMs = toleranceMs, Outcome = outcome,
            CheckBasis = providerName is null ? R7Values.BasisDatabase : R7Values.BasisProvider, EpisodeId = episode, Notified = notify, RunBy = runBy, CreatedBy = me, UpdatedBy = me,
        };
        db.Add(row);
        await db.SaveChangesAsync(ct);
        if (notify)
        {
            await audit.WriteAsync(new AuditEntry(PlatformR7Events.ClockDriftDetected, "clock_check", row.Id, null, new
            {
                episode_id = episode, host_offset_ms = hostOffset, provider = providerName, provider_offset_ms = providerOffset, tolerance_ms = toleranceMs, check_basis = row.CheckBasis,
            }), ct);
            await notifier.NotifyAdministratorsAsync(NoticeType, new Dictionary<string, string>
            {
                ["offset"] = (providerOffset is { } p && Math.Abs(p) > Math.Abs(hostOffset) ? p : hostOffset).ToString(CultureInfo.InvariantCulture),
                ["basis"] = providerName is null ? "database clock" : $"database clock and the {providerName} time source",
                ["time"] = dbAt.ToString("yyyy-MM-dd HH:mm:ss 'UTC'", CultureInfo.InvariantCulture), ["tolerance"] = toleranceMs.ToString(CultureInfo.InvariantCulture),
            }, "clock_check", row.Id, $"clock_drift:{episode:N}", ct);
        }
        else if (outcome == R7Values.Ok && open is not null)
        {
            await audit.WriteAsync(new AuditEntry(PlatformR7Events.ClockRecovered, "clock_check", row.Id, null, new
            {
                episode_id = open.EpisodeId, since = open.Since, host_offset_ms = hostOffset, provider_offset_ms = providerOffset, tolerance_ms = toleranceMs,
            }), ct);
        }

        return row;
    }

    /// <summary>POST /platform/clock-health/check (configuration.administer): a forced check, at most once a minute per organization (429).</summary>
    public async Task<ClockCheckView> ManualAsync(CancellationToken ct = default)
    {
        var last = await db.Set<ClockCheck>().AsNoTracking().Where(c => c.RunBy != null).OrderByDescending(c => c.CheckedAt).Select(c => (DateTimeOffset?)c.CheckedAt).FirstOrDefaultAsync(ct);
        if (last is { } l && await DbNowAsync(ct) - l < ManualGap) throw new CodedException(429, PlatformR7Codes.RunTooSoon, "The clock was checked less than a minute ago. Try again in a minute.");
        var row = await RunAsync(true, actor.ActorKind == ActorKind.User ? actor.ActorId : null, ct);
        return View(row!);
    }

    public async Task<ClockHealthView> ViewAsync(CancellationToken ct = default)
    {
        var settings = await SettingsAsync(ct);
        if (await R7External.IsExternalAsync(db, actor, ct)) return new ClockHealthView(null, null, [], settings);
        var rows = await db.Set<ClockCheck>().AsNoTracking().OrderByDescending(c => c.CheckedAt).ThenByDescending(c => c.Id).Take(50).ToListAsync(ct);
        return new ClockHealthView(rows.Count == 0 ? null : View(rows[0]), await OpenEpisodeAsync(ct), [.. rows.Select(View)], settings);
    }

    public async Task<ClockCheckView> GetAsync(Guid id, CancellationToken ct = default)
    {
        if (await R7External.IsExternalAsync(db, actor, ct)) throw new NotFoundException(Entity);
        return View(await db.Set<ClockCheck>().AsNoTracking().SingleOrDefaultAsync(c => c.Id == id, ct) ?? throw new NotFoundException(Entity));
    }

    /// <summary>PUT /platform/clock-health/settings: 422 clock_tolerance_invalid (1 to 3600 s), clock_interval_invalid (15 to 1440 min), clock_provider_unknown.</summary>
    public async Task<ClockSettingsView> SaveSettingsAsync(SaveClockSettings req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        if (req.ToleranceSeconds is not { } tol || tol < ToleranceMin || tol > ToleranceMax)
            throw new CodedException(422, PlatformR7Codes.ToleranceInvalid, $"The drift limit is {ToleranceMin} to {ToleranceMax} seconds.");
        if (req.CheckIntervalMinutes is not { } every || every < IntervalMin || every > IntervalMax)
            throw new CodedException(422, PlatformR7Codes.IntervalInvalid, $"The check interval is {IntervalMin} to {IntervalMax} minutes.");
        var provider = (req.Provider ?? NoProvider).Trim();
        if (provider != NoProvider && !providers.Any(p => p.Name == provider))
            throw new CodedException(422, PlatformR7Codes.ProviderUnknown, $"Choose a configured time source ({string.Join(", ", providers.Select(p => p.Name).Order(StringComparer.Ordinal))}).");
        var before = await SettingsAsync(ct);
        var after = new ClockSettingsView(tol, every, provider);
        if (before == after) return after;
        var set = await OrgRuleSettings.WriteAsync(db, RuleSet, [(ToleranceKey, tol, null, "seconds"), (IntervalKey, every, null, "minutes"), (ProviderKey, null, provider, null)],
            "Organization setting changed in the server clock settings (PEN-51)", actor.ActorId, clock.UtcNow, ct);
        await audit.WriteAsync(new AuditEntry("configuration.updated", "rule_set", set.Id,
            new Dictionary<string, object?> { [ToleranceKey] = before.ToleranceSeconds, [IntervalKey] = before.CheckIntervalMinutes, [ProviderKey] = before.Provider },
            new Dictionary<string, object?> { [ToleranceKey] = tol, [IntervalKey] = every, [ProviderKey] = provider, ["rule_set"] = RuleSet, ["rule_set_version"] = set.Version }), ct);
        return after;
    }

    /// <summary>The open drift episode: the latest check that is not provider_unavailable is a drift.</summary>
    private async Task<ClockEpisodeView?> OpenEpisodeAsync(CancellationToken ct)
    {
        var latest = await db.Set<ClockCheck>().AsNoTracking().Where(c => c.Outcome != R7Values.ProviderUnavailable).OrderByDescending(c => c.CheckedAt).ThenByDescending(c => c.Id)
            .FirstOrDefaultAsync(ct);
        if (latest is not { Outcome: R7Values.Drift, EpisodeId: { } episode }) return null;
        var since = await db.Set<ClockCheck>().AsNoTracking().Where(c => c.EpisodeId == episode).MinAsync(c => c.CheckedAt, ct);
        return new ClockEpisodeView(episode, since, latest.HostOffsetMs);
    }

    private async Task<DateTimeOffset> DbNowAsync(CancellationToken ct) =>
        await db.Database.SqlQuery<DateTimeOffset>($"SELECT clock_timestamp() AS \"Value\"").SingleAsync(ct);

    private static ClockCheckView View(ClockCheck c) =>
        new(c.Id, c.CheckedAt, c.Outcome, c.CheckBasis, c.HostOffsetMs, c.RoundTripMs, c.ProviderName, c.ProviderOffsetMs, c.ToleranceMs, c.EpisodeId, c.Notified);
}

/// <summary>Run 9 R7 (PEN-50, K6 A2): the installation's upgrade log read through platform.upgrade_facts (SECURITY DEFINER; the log is ww_operator only).</summary>
public sealed class UpgradeLogReader(AppDbContext db) : IUpgradeLogReader
{
    private sealed class Row
    {
        public string Outcome { get; set; } = "";
        public DateTimeOffset? FinishedAt { get; set; }
    }

    public async Task<UpgradeFacts?> ForVersionAsync(string version, CancellationToken ct = default)
    {
        var row = await db.Database.SqlQuery<Row>($"SELECT f.outcome AS \"Outcome\", f.finished_at AS \"FinishedAt\" FROM platform.upgrade_facts({version}) f").FirstOrDefaultAsync(ct);
        return row is null ? null : new UpgradeFacts(row.Outcome, row.FinishedAt);
    }
}
