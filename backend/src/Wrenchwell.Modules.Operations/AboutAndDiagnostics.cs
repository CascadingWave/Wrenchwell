using System.Globalization;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Files.Contracts;
using Wrenchwell.Modules.Operations.Contracts;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Operations;

/// <summary>Redaction for anything that leaves the system for support: addresses, tokens and assigned secrets (PLT-05 AC2).</summary>
public static partial class Scrub
{
    [GeneratedRegex(@"[A-Za-z0-9._%+\-]+@[A-Za-z0-9.\-]+\.[A-Za-z]{2,}")]
    private static partial Regex Email();

    [GeneratedRegex(@"(?i)\b(password|passwd|pwd|secret|token|api[_-]?key|authorization|cookie|bearer)\b(\s*[=:]\s*|(?<=bearer)\s+)\S+")]
    private static partial Regex Assigned();

    [GeneratedRegex(@"[A-Za-z0-9+/_\-]{24,}={0,2}")]
    private static partial Regex Token();

    [GeneratedRegex(@"\b[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\b")]
    private static partial Regex Uuid();

    public static string Text(string input)
    {
        // ids are kept (they carry no personal data and support needs them); everything token-like is removed
        var ids = new List<string>();
        var masked = Uuid().Replace(input, m =>
        {
            ids.Add(m.Value);
            return $"\u0001{ids.Count - 1}\u0001";
        });
        masked = Assigned().Replace(masked, m => $"{m.Groups[1].Value}=[redacted]");
        masked = Email().Replace(masked, "[email]");
        masked = Token().Replace(masked, "[redacted]");
        return Regex.Replace(masked, "\u0001(\\d+)\u0001", m => ids[int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)]);
    }
}

/// <summary>
/// About (scr-plt-about, PLT-05 AC1, PLT-42): product version, build, licensee and deployment mode. The installation
/// profile is used when the installer recorded one; otherwise the values come from the running build and the
/// organization. There is no licence key, expiry or activation anywhere: licence terms are contractual.
/// </summary>
public sealed class AboutService(AppDbContext db, KeyRingProtectionStatus keyRing, StorageProviderStatus storage)
{
    public async Task<AboutView> GetAsync(CancellationToken ct = default)
    {
        var (version, build) = BuildInfo();
        var orgId = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var profile = await db.Set<InstallationProfile>().AsNoTracking().SingleOrDefaultAsync(ct);
        if (profile is not null)
        {
            return new AboutView(profile.ProductVersion, profile.Build, profile.LicenseeName, ModeText(profile.DeploymentMode), profile.InstalledAt, "installation profile", keyRing.Encrypted, storage.Provider);
        }

        var licensee = await db.Set<TenantConfiguration>().AsNoTracking().Select(c => c.LicenseeDisplayName).SingleOrDefaultAsync(ct);
        var mode = await db.Database.SqlQuery<string>($"SELECT o.deployment_mode AS \"Value\" FROM platform.organization o WHERE o.id = {orgId}").SingleAsync(ct);
        return new AboutView(version, build, licensee ?? "Not recorded", ModeText(mode), null, "running build", keyRing.Encrypted, storage.Provider);
    }

    public static (string Version, string Build) BuildInfo()
    {
        var asm = typeof(AboutService).Assembly;
        var informational = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0";
        var plus = informational.IndexOf('+', StringComparison.Ordinal);
        var version = plus < 0 ? informational : informational[..plus];
        var build = plus < 0 ? asm.GetName().Version?.ToString() ?? "unknown" : informational[(plus + 1)..];
        return (version, build.Length > 12 ? build[..12] : build);
    }

    private static string ModeText(string mode) => mode switch
    {
        "installed" => "Licensee-operated",
        "hosted" => "Hosted by CascadingWave",
        _ => mode,
    };

    /// <summary>Open-source notices: the licence register shipped with this build.</summary>
    public static string Notices()
    {
        using var s = typeof(AboutService).Assembly.GetManifestResourceStream("Wrenchwell.Modules.Operations.licence-register.md");
        if (s is null) return "Open-source notices are not included in this build.";
        using var r = new StreamReader(s);
        return r.ReadToEnd();
    }
}

/// <summary>
/// Diagnostic bundle (PLT-05 AC2-AC4, fn-plt-diagnostic-bundle): a zip an administrator downloads and hands to support
/// themselves; nothing is transmitted anywhere. It holds versions, configuration names (never values), health, the
/// organization's own recent job failures and, when Diagnostics:LogPath is configured, the log lines that name this
/// organization, all redacted. No business record content, password, secret or token. Stored through the file
/// service with an export manifest entry (kind diagnostic_bundle) and an audit event.
/// </summary>
public sealed class DiagnosticBundleService(
    AppDbContext db, ActorContext actor, IAuditWriter audit, IFileService files, IRetentionStamper stamper, ITenantLimits limits, RuleLookup rules, IConfiguration cfg, IClock clock)
{
    /// <summary>Configuration sections whose key names are listed (values never are).</summary>
    private static readonly string[] Sections = ["Db", "DataProtection", "Files", "Identity", "Web", "Jobs", "Notifications", "Packs", "Diagnostics", "Logging", "AllowedHosts", "Kestrel"];

    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    public async Task<DiagnosticBundleView> CreateAsync(CancellationToken ct = default)
    {
        var orgId = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        await limits.EnsureWithinAsync(LimitKinds.RequestsPerPeriod, 1, ct);
        var now = clock.UtcNow;
        var (version, build) = AboutService.BuildInfo();
        var maxFailures = await rules.IntAsync(TenantLimits.RuleSet, "diagnostics.job_failures", ct);
        var maxLines = await rules.IntAsync(TenantLimits.RuleSet, "diagnostics.log_tail_lines", ct);

        var versions = new
        {
            product_version = version, build, runtime = RuntimeInformation.FrameworkDescription, os = RuntimeInformation.OSDescription,
            assemblies = AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetName()).Where(n => n.Name?.StartsWith("Wrenchwell", StringComparison.Ordinal) == true)
                .Select(n => new { name = n.Name, version = n.Version?.ToString() }).OrderBy(n => n.name, StringComparer.Ordinal).ToList(),
        };
        var configNames = cfg.AsEnumerable().Select(kv => kv.Key)
            .Where(k => Sections.Any(s => k.Equals(s, StringComparison.OrdinalIgnoreCase) || k.StartsWith(s + ":", StringComparison.OrdinalIgnoreCase)))
            .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList();
        var outbox = await db.Set<OutboxMessage>().GroupBy(o => o.Status).Select(g => new { status = g.Key, count = g.Count() }).ToListAsync(ct);
        var jobs = await db.Set<BackgroundJobRecord>().GroupBy(j => j.Status).Select(g => new { status = g.Key, count = g.Count() }).ToListAsync(ct);
        var health = new { database = "reachable", outbox_by_status = outbox, jobs_by_status = jobs, checked_at = now };
        var failures = (await db.Set<BackgroundJobRecord>().AsNoTracking().Where(j => j.Status == "failed").OrderByDescending(j => j.QueuedAt).Take(maxFailures).ToListAsync(ct))
            .Select(j => new { id = j.Id, kind = j.JobKind, queued_at = j.QueuedAt, started_at = j.StartedAt, finished_at = j.FinishedAt, attempts = j.Attempts,
                failure_detail = j.FailureDetail is null ? null : Scrub.Text(j.FailureDetail) }).ToList();
        var (logConfigured, logLines) = await LogTailAsync(orgId, maxLines, ct);

        var entries = new SortedDictionary<string, byte[]>(StringComparer.Ordinal)
        {
            ["README.txt"] = Encoding.UTF8.GetBytes(
                "Wrenchwell diagnostic bundle. Produced on request by an administrator and downloaded by them; it is not sent anywhere.\r\n" +
                "Contents: versions, configuration names (no values), health counts, this organization's recent job failures and, when a log path is configured, " +
                "log lines that name this organization. Passwords, secrets, tokens and email addresses are removed; no business records are included.\r\n"),
            ["versions.json"] = Json(versions),
            ["configuration-names.json"] = Json(new { note = "Names of the settings in effect; values are never included.", names = configNames }),
            ["health.json"] = Json(health),
            ["job-failures.json"] = Json(failures),
            ["log-tail.txt"] = Encoding.UTF8.GetBytes(logConfigured ? string.Join("\n", logLines) + "\n" : "No log path is configured (Diagnostics:LogPath); no log lines are included.\n"),
        };
        var zip = Zip(entries);
        var hashes = entries.ToDictionary(e => e.Key, e => Convert.ToHexStringLower(SHA256.HashData(e.Value)), StringComparer.Ordinal);

        var m = new ExportManifest
        {
            OrgId = orgId, Id = Ids.New(), ExportKind = "diagnostic_bundle", Scope = JsonSerializer.Serialize(new { organization = orgId, contents = entries.Keys }),
            RequestedBy = actor.ActorId, RequestedAt = now, SchemaVersion = "1.0", Formats = ["electronic"],
        };
        db.Add(m);
        await db.SaveChangesAsync(ct);
        var stored = await files.StoreAsync($"diagnostic-bundle-{now:yyyyMMdd-HHmmss}.zip", "application/zip", zip, "export_manifest", m.Id, ct);
        m.CompletedAt = clock.UtcNow;
        m.RowCount = failures.Count + logLines.Count;
        m.FileCount = entries.Count;
        m.FileHashes = JsonSerializer.Serialize(hashes);
        m.OutputFileId = stored.Id;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("export.diagnostic_bundle", "export_manifest", m.Id, null,
            new { kind = m.ExportKind, files = entries.Count, job_failures = failures.Count, log_lines = logLines.Count, output_sha256 = stored.Sha256 }), ct);
        await stamper.StampAsync(RecordTypes.ExportManifest, m.Id, m.RequestedAt, ct);
        return await ViewAsync(m, ct);
    }

    public async Task<IReadOnlyList<DiagnosticBundleView>> ListAsync(CancellationToken ct = default)
    {
        var list = await db.Set<ExportManifest>().AsNoTracking().Where(x => x.ExportKind == "diagnostic_bundle").OrderByDescending(x => x.RequestedAt).Take(50).ToListAsync(ct);
        var views = new List<DiagnosticBundleView>();
        foreach (var m in list) views.Add(await ViewAsync(m, ct));
        return views;
    }

    public async Task<(string Name, byte[] Content)> DownloadAsync(Guid id, CancellationToken ct = default)
    {
        var m = await db.Set<ExportManifest>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == id && x.ExportKind == "diagnostic_bundle", ct) ?? throw new NotFoundException("Bundle");
        var file = m.OutputFileId is { } fid ? await files.ReadAsync(fid, ct) : null;
        if (file is null) throw new NotFoundException("Bundle");
        await audit.WriteAsync(new AuditEntry("export.downloaded", "export_manifest", m.Id, null, new { kind = m.ExportKind }), ct);
        return (file.Value.File.OriginalName, file.Value.Content);
    }

    private async Task<DiagnosticBundleView> ViewAsync(ExportManifest m, CancellationToken ct)
    {
        var name = await db.Set<AppUser>().Where(u => u.Id == m.RequestedBy).Select(u => u.FullName).SingleOrDefaultAsync(ct) ?? "Unknown";
        return new DiagnosticBundleView(m.Id, $"DIAG-{m.Id.ToString("N")[^6..].ToUpperInvariant()}", m.RequestedAt, name, m.CompletedAt, m.FileCount, m.OutputFileId);
    }

    /// <summary>The last lines of the configured log that name this organization, redacted (lines of other organizations never qualify).</summary>
    private async Task<(bool Configured, List<string> Lines)> LogTailAsync(Guid orgId, int maxLines, CancellationToken ct)
    {
        var path = cfg["Diagnostics:LogPath"];
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return (false, []);
        var org = orgId.ToString();
        var lines = new List<string>();
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream);
        while (await reader.ReadLineAsync(ct) is { } line)
        {
            if (!line.Contains(org, StringComparison.OrdinalIgnoreCase)) continue;
            lines.Add(Scrub.Text(line));
            if (lines.Count > maxLines) lines.RemoveAt(0);
        }

        return (true, lines);
    }

    private static byte[] Json(object value) => JsonSerializer.SerializeToUtf8Bytes(value, Indented);

    private static byte[] Zip(IDictionary<string, byte[]> entries)
    {
        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, content) in entries)
            {
                var e = archive.CreateEntry(name, CompressionLevel.Optimal);
                using var s = e.Open();
                s.Write(content);
            }
        }

        return ms.ToArray();
    }
}
