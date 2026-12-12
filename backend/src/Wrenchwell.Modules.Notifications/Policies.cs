using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Notifications.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Notifications;

/// <summary>Notification rule values (PLT-37: platform defaults as data, set platform.notification_defaults).</summary>
public sealed record RetrySettings(int MaxAttempts, int BaseSeconds, int Factor, int MaxDelaySeconds);

public static class NotificationRuleSets
{
    public const string Defaults = "platform.notification_defaults";

    public static async Task<RetrySettings> RetryAsync(RuleLookup rules, CancellationToken ct) => new(
        await rules.IntAsync(Defaults, "notifications.retry_max_attempts", ct),
        await rules.IntAsync(Defaults, "notifications.retry_base_seconds", ct),
        await rules.IntAsync(Defaults, "notifications.retry_backoff_factor", ct),
        await rules.IntAsync(Defaults, "notifications.retry_max_delay_seconds", ct));
}

/// <summary>Retry with growing delay and a dead letter after the limit (fn-ntf-outbox-delivery). Every number comes from rule data.</summary>
public static class RetryPolicy
{
    /// <summary>After a failed attempt number <paramref name="attempts"/>: dead, or the delay before the next attempt.</summary>
    [RuleGoverned]
    public static (bool Dead, TimeSpan Delay) AfterFailure(int attempts, RetrySettings s)
    {
        if (attempts >= s.MaxAttempts) return (true, TimeSpan.Zero);
        var seconds = s.BaseSeconds * Math.Pow(s.Factor, Math.Max(attempts - 1, 0));
        return (false, TimeSpan.FromSeconds(Math.Min(seconds, s.MaxDelaySeconds)));
    }
}

/// <summary>
/// Quiet hours (PLT-27 AC2): one window per user, start and end in the user's own time zone, days 0 = Sunday ...
/// 6 = Saturday (empty = every day). A window ending at or before its start runs past midnight and belongs to the day
/// it starts. Emergency types never consult this.
/// </summary>
public static class QuietHours
{
    /// <summary>The local end of the quiet window containing <paramref name="localNow"/>, or null when not quiet.</summary>
    public static DateTime? QuietUntil(DateTime localNow, TimeOnly start, TimeOnly end, IReadOnlyCollection<int> days)
    {
        if (start == end) return null;
        foreach (var dayStart in new[] { localNow.Date, localNow.Date.AddDays(-1) })
        {
            if (days.Count > 0 && !days.Contains((int)dayStart.DayOfWeek)) continue;
            var from = dayStart + start.ToTimeSpan();
            var to = end > start ? dayStart + end.ToTimeSpan() : dayStart.AddDays(1) + end.ToTimeSpan();
            if (localNow >= from && localNow < to) return to;
        }

        return null;
    }

    public static string Describe(TimeOnly? start, TimeOnly? end, IReadOnlyCollection<int> days)
    {
        if (start is null || end is null) return "None";
        string[] names = ["Sun", "Mon", "Tue", "Wed", "Thu", "Fri", "Sat"];
        var which = days.Count == 0 ? "Every day" : string.Join(", ", days.Order().Select(d => names[d]));
        return $"{which} {start:HH\\:mm}-{end:HH\\:mm}";
    }
}

/// <summary>
/// Template safety (PLT-27 AC7, ref-ntf-templates): plain text with named placeholders; no remote images or outside
/// links; no secret, password or token beyond the single-use link the type already carries.
/// </summary>
public static partial class TemplateSafety
{
    [GeneratedRegex(@"\{\{\s*([a-zA-Z_][a-zA-Z0-9_]*)\s*\}\}")]
    public static partial Regex Placeholder();

    [GeneratedRegex(@"(?i)(https?:|ftp:|mailto:|www\.|<\s*img|<\s*a\s|src\s*=|href\s*=|url\s*\(|data:image)")]
    private static partial Regex RemoteContent();

    [GeneratedRegex(@"(?i)(password|passwd|secret|token|api[_-]?key|private[_-]?key|\bpin\b|otp|recovery[_-]?code)")]
    private static partial Regex SecretWord();

    [GeneratedRegex(@"[A-Za-z0-9+/=_\-]{32,}")]
    private static partial Regex HighEntropy();

    public static IReadOnlyList<string> PlaceholdersOf(string text) =>
        Placeholder().Matches(text).Select(m => m.Groups[1].Value).Distinct(StringComparer.Ordinal).ToList();

    /// <summary>Field errors for an override (empty when acceptable).</summary>
    public static Dictionary<string, string[]> Check(string? subject, string? body, IReadOnlyCollection<string> allowedPlaceholders)
    {
        var errors = new Dictionary<string, string[]>();
        void Field(string name, string? value, int max)
        {
            var problems = new List<string>();
            if (string.IsNullOrWhiteSpace(value))
            {
                problems.Add("Enter the text.");
            }
            else
            {
                if (value.Length > max) problems.Add($"Use at most {max} characters.");
                if (RemoteContent().IsMatch(value)) problems.Add("Remote images and outside links are not allowed in notifications.");
                var placeholders = PlaceholdersOf(value);
                var secretPlaceholders = placeholders.Where(p => SecretWord().IsMatch(p)).ToList();
                if (secretPlaceholders.Count > 0) problems.Add("A template cannot carry a password, secret or token.");
                var unknown = placeholders.Except(allowedPlaceholders, StringComparer.Ordinal).Except(secretPlaceholders).ToList();
                if (unknown.Count > 0) problems.Add($"Unknown placeholder: {string.Join(", ", unknown.Select(u => "{{" + u + "}}"))}.");
                var literal = Placeholder().Replace(value, string.Empty);
                if (HighEntropy().IsMatch(literal) || SecretAssignment().IsMatch(literal))
                {
                    problems.Add("The text looks like it contains a secret or key; remove it.");
                }
            }

            if (problems.Count > 0) errors[name] = [.. problems];
        }

        Field("subject", subject, 300);
        Field("body", body, 8000);
        // R6j C2 (D90): only the body of a secret-carrying notification is protected; the subject is stored and shown in
        // the inbox as written, so the single-use link may never be placed in it
        if (subject is not null && PlaceholdersOf(subject).Any(NotificationTypes.SecretPlaceholders.Contains))
        {
            errors["subject"] = [.. errors.GetValueOrDefault("subject") ?? [], "The single-use link can only be in the body, never in the subject."];
        }

        return errors;
    }

    [GeneratedRegex(@"(?i)(password|secret|token|api[_-]?key)\s*[:=]\s*\S+")]
    private static partial Regex SecretAssignment();

    /// <summary>Replaces {{name}} with the data value (missing values render as an empty string).</summary>
    public static string Render(string template, IReadOnlyDictionary<string, string>? data) =>
        Placeholder().Replace(template, m => data is not null && data.TryGetValue(m.Groups[1].Value, out var v) ? v : string.Empty);
}

/// <summary>Small shared lookups.</summary>
internal static class NotificationData
{
    /// <summary>Active users of the organization holding notifications.administer now (the administrators).</summary>
    /// <summary>
    /// Run 9 R3 (PEN-23-AC4): the active holders of the organization's security contact role (tenant_configuration.security_contact_role_id);
    /// empty when none is named. They are added to the administrators for the security alert types, never instead of them.
    /// </summary>
    public static async Task<List<Guid>> SecurityContactsAsync(AppDbContext db, IClock clock, CancellationToken ct)
    {
        var roleId = await db.Set<TenantConfiguration>().AsNoTracking().Select(c => c.SecurityContactRoleId).SingleOrDefaultAsync(ct);
        if (roleId is not { } role) return [];
        var now = clock.UtcNow;
        return await (
            from ra in db.Set<RoleAssignment>()
            join r in db.Set<Role>() on ra.RoleId equals r.Id
            join u in db.Set<AppUser>() on ra.UserId equals u.Id
            where ra.RoleId == role && r.Status == "active" && u.Status == "active" && ra.EffectiveFrom <= now && (ra.EffectiveTo == null || ra.EffectiveTo > now)
            select u.Id).Distinct().ToListAsync(ct);
    }

    /// <summary>Run 9 R3 (PEN-23-AC4): the notice types that also go to the security contact.</summary>
    public static readonly string[] SecurityContactTypes = [NotificationTypes.AccountLocked, NotificationTypes.SignatureFailures, NotificationTypes.SecurityUnauthorizedUse,
        // Run 15 R3 (spec Pack D R3 3.3): the signing lock (emergency), a lapsed authenticator check and a due access review
        "signature.disabled", "credential.check_lapsed", "access_review.due"];

    public static async Task<List<Guid>> AdministratorsAsync(AppDbContext db, IClock clock, CancellationToken ct)
    {
        var now = clock.UtcNow;
        return await (
            from ra in db.Set<RoleAssignment>()
            join r in db.Set<Role>() on ra.RoleId equals r.Id
            join rp in db.Set<RolePermission>() on r.Id equals rp.RoleId
            join p in db.Set<Permission>() on rp.PermissionId equals p.Id
            join u in db.Set<AppUser>() on ra.UserId equals u.Id
            where p.Area == "notifications" && p.Action == "administer" && r.Status == "active" && u.Status == "active"
                  && ra.EffectiveFrom <= now && (ra.EffectiveTo == null || ra.EffectiveTo > now)
                  && rp.EffectiveFrom <= now && (rp.EffectiveTo == null || rp.EffectiveTo > now)
            select u.Id).Distinct().ToListAsync(ct);
    }

    /// <summary>The wall-clock time now in a time zone (the database converts with the same zone data the triggers use).</summary>
    public static async Task<DateTime> LocalNowAsync(AppDbContext db, string zone, DateTimeOffset now, CancellationToken ct) =>
        await db.Database.SqlQuery<DateTime>($"SELECT ({now.ToUniversalTime()} AT TIME ZONE {zone}) AS \"Value\"").SingleAsync(ct);

    /// <summary>A wall-clock time in a zone as an instant.</summary>
    public static async Task<DateTimeOffset> InstantAsync(AppDbContext db, string zone, DateTime local, CancellationToken ct) =>
        await db.Database.SqlQuery<DateTimeOffset>(
            $"SELECT ({local.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture)}::timestamp AT TIME ZONE {zone}) AS \"Value\"").SingleAsync(ct);

    public static async Task<string> OrgZoneAsync(AppDbContext db, CancellationToken ct)
    {
        var org = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        return await db.Database.SqlQuery<string>($"SELECT o.default_time_zone AS \"Value\" FROM platform.organization o WHERE o.id = {org}").SingleAsync(ct);
    }

    /// <summary>Start of a business date of the organization as an instant.</summary>
    public static async Task<DateTimeOffset> StartOfDayAsync(AppDbContext db, DateOnly day, CancellationToken ct) =>
        await InstantAsync(db, await OrgZoneAsync(db, ct), day.ToDateTime(TimeOnly.MinValue), ct);

    public static string Trim(string s, int max) => s.Length <= max ? s : s[..max];
}
