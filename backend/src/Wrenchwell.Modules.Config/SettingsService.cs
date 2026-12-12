using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Config.Contracts;
using Wrenchwell.Modules.Files.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Config;

/// <summary>
/// Organization settings (PLT-45, scr-plt-orgsettings-detail): one tenant_configuration row per organization created at
/// provisioning, never added or deleted here. Every edit checks the row version, writes one audit event with the changed
/// fields only (secrets never appear) and one configuration change entry in the same unit of work.
/// Organization name, code and default time zone belong to the platform registry (ww_app has SELECT only) and are
/// shown read only.
/// </summary>
public sealed class SettingsService(
    AppDbContext db,
    ActorContext actor,
    IAuditWriter audit,
    IConfigChangeLog changes,
    IApprovalPolicy approvals,
    RuleLookup rules,
    IFileService files,
    IClock clock) : IPrintBranding
{
    /// <summary>
    /// Top bar colours an organization may choose: token names of the UI Standard whose background keeps the top bar
    /// text (--ww-brand-dark) above the 4.5:1 contrast floor. "brand" is the product default.
    /// </summary>
    public static readonly IReadOnlyList<string> TopBarPalette = ["brand", "tint", "nav-active", "sidebar", "surface", "info", "success", "neutral"];

    private static readonly (string Key, string Label)[] DefaultKeys =
    [
        ("password.min_length", "Minimum password length"), ("password.history_depth", "Password history depth"), ("password.max_age_days", "Password aging"),
        ("lockout.threshold", "Lockout threshold"), ("lockout.base_minutes", "Lockout minutes"), ("session.idle_minutes", "Idle timeout"),
        ("session.absolute_hours", "Absolute session timeout"),
    ];

    public async Task<SettingsView> GetAsync(CancellationToken ct = default)
    {
        var cfg = await ConfigAsync(ct);
        return await ViewAsync(cfg, ct);
    }

    public async Task<SettingsView> UpdateOrganizationAsync(UpdateOrganizationSettings req, CancellationToken ct = default)
    {
        var cfg = await ConfigAsync(ct, req.RowVersion);
        var name = (req.LicenseeDisplayName ?? string.Empty).Trim();
        if (name.Length == 0) throw new ValidationException("licenseeDisplayName", "Enter the licensee name.");
        if (name.Length > 200) throw new ValidationException("licenseeDisplayName", "Keep the licensee name to 200 characters.");
        if (name == cfg.LicenseeDisplayName) return await ViewAsync(cfg, ct);
        var old = cfg.LicenseeDisplayName;
        cfg.LicenseeDisplayName = name;
        await SaveAsync(cfg, new { licensee_display_name = old }, new { licensee_display_name = name }, "Licensee name changed", req.Note, ct);
        return await ViewAsync(cfg, ct);
    }

    public async Task<SettingsView> UpdateBrandingAsync(UpdateBranding req, CancellationToken ct = default)
    {
        var cfg = await ConfigAsync(ct, req.RowVersion);
        var topBar = string.IsNullOrWhiteSpace(req.TopBar) ? null : req.TopBar.Trim();
        if (topBar is not null && !TopBarPalette.Contains(topBar)) throw new ValidationException("topBar", "Choose a colour from the list.");
        var old = TopBarOf(cfg);
        if (old == topBar) return await ViewAsync(cfg, ct);
        cfg.BrandColors = topBar is null ? null : new JsonObject { ["topBar"] = topBar }.ToJsonString();
        await SaveAsync(cfg, new { top_bar = old }, new { top_bar = topBar }, "Top bar colour changed", req.Note, ct);
        return await ViewAsync(cfg, ct);
    }

    /// <summary>PLT-38 AC3: refused by content-type allow-list, content check and size limit (both from rule data).</summary>
    public async Task<SettingsView> UploadLogoAsync(UploadLogo req, CancellationToken ct = default)
    {
        var cfg = await ConfigAsync(ct, req.RowVersion);
        byte[] bytes;
        try
        {
            bytes = Convert.FromBase64String(req.DataBase64 ?? string.Empty);
        }
        catch (FormatException)
        {
            throw new ValidationException("logo", "The file could not be read.");
        }

        var allowed = await AllowedLogoTypesAsync(ct);
        var max = await rules.IntAsync(RuleSets.Operational, "branding.logo_max_bytes", ct);
        var name = Path.GetFileName((req.FileName ?? string.Empty).Trim());
        var type = (req.ContentType ?? string.Empty).Trim().ToLowerInvariant();
        if (bytes.Length == 0) throw new ValidationException("logo", "Choose a logo file.");
        if (!allowed.Contains(type) || !LooksLike(type, bytes)) throw new ValidationException("logo", "Use a PNG or SVG image.");
        if (bytes.Length > max) throw new ValidationException("logo", $"The logo is too large; the limit is {max / 1024} KB.");
        if (name.Length is 0 or > 255) name = type == "image/png" ? "logo.png" : "logo.svg";

        var stored = await files.StoreAsync(name, type, bytes, "tenant_configuration", cfg.Id, ct);
        var oldId = cfg.LogoFileId;
        cfg.LogoFileId = stored.Id;
        await SaveAsync(cfg, new { logo_file_id = oldId }, new { logo_file_id = stored.Id, logo_name = stored.OriginalName, stored.ContentType, stored.SizeBytes, stored.Sha256 },
            "Logo uploaded", req.Note, ct);
        return await ViewAsync(cfg, ct);
    }

    public async Task<SettingsView> UpdatePolicyAsync(UpdatePolicy req, CancellationToken ct = default)
    {
        var cfg = await ConfigAsync(ct, req.RowVersion);
        var errors = new Dictionary<string, string[]>();
        var floor = await rules.IntAsync(RuleSets.Security, "password.min_length", ct);
        int Need(int? v, string field, string label, int min)
        {
            if (v is null) { errors[field] = [$"Enter {label}."]; return 0; }
            if (v < min) errors[field] = [$"{char.ToUpperInvariant(label[0])}{label[1..]} must be at least {min}."];
            return v.Value;
        }

        var minLen = Need(req.PasswordMinLength, "passwordMinLength", "the minimum password length", floor);
        var history = Need(req.PasswordHistoryDepth, "passwordHistoryDepth", "the password history depth", 0);
        var threshold = Need(req.LockoutThreshold, "lockoutThreshold", "the lockout threshold", 1);
        var lockMinutes = Need(req.LockoutMinutes, "lockoutMinutes", "the lockout minutes", 1);
        var idle = Need(req.SessionIdleMinutes, "sessionIdleMinutes", "a whole number of minutes for the idle timeout", 1);
        var absolute = Need(req.SessionAbsoluteMinutes, "sessionAbsoluteMinutes", "the absolute session timeout in minutes", 1);
        if (req.PasswordAgingDays is { } aging && aging < 1) errors["passwordAgingDays"] = ["Password aging must be at least 1 day, or blank for no aging."];
        var draftDays = cfg.ImportDraftDays;
        if (req.ImportDraftDays.ValueKind != JsonValueKind.Undefined)
        {
            if (req.ImportDraftDays.ValueKind == JsonValueKind.Number && req.ImportDraftDays.TryGetInt32(out var days) && days is >= MinImportDraftDays and <= MaxImportDraftDays)
            {
                draftDays = days;
            }
            else
            {
                errors["importDraftDays"] = [$"Enter how many days to keep unfinished imports: a whole number from {MinImportDraftDays} to {MaxImportDraftDays}."];
            }
        }

        if (!errors.ContainsKey("sessionAbsoluteMinutes") && !errors.ContainsKey("sessionIdleMinutes") && absolute < idle)
        {
            errors["sessionAbsoluteMinutes"] = ["The absolute timeout cannot be shorter than the idle timeout."];
        }

        if (minLen > short.MaxValue) errors["passwordMinLength"] = ["The minimum password length is too large."];
        if (history > short.MaxValue) errors["passwordHistoryDepth"] = ["The password history depth is too large."];
        if (threshold > short.MaxValue) errors["lockoutThreshold"] = ["The lockout threshold is too large."];
        if (errors.Count > 0) throw new ValidationException(errors);

        var before = Policy(cfg);
        cfg.PasswordMinLength = (short)minLen;
        cfg.PasswordHistoryDepth = (short)history;
        cfg.PasswordAgingDays = req.PasswordAgingDays;
        cfg.LockoutThreshold = (short)threshold;
        cfg.LockoutMinutes = lockMinutes;
        cfg.SessionIdleMinutes = idle;
        cfg.SessionAbsoluteMinutes = absolute;
        cfg.ImportDraftDays = draftDays;
        var after = Policy(cfg);
        if (before == after) return await ViewAsync(cfg, ct);
        var changed = new List<string>();
        if (before.PasswordMinLength != after.PasswordMinLength) changed.Add("minimum password length");
        if (before.PasswordHistoryDepth != after.PasswordHistoryDepth) changed.Add("password history depth");
        if (before.PasswordAgingDays != after.PasswordAgingDays) changed.Add("password aging");
        if (before.LockoutThreshold != after.LockoutThreshold) changed.Add("lockout threshold");
        if (before.LockoutMinutes != after.LockoutMinutes) changed.Add("lockout minutes");
        if (before.SessionIdleMinutes != after.SessionIdleMinutes) changed.Add($"idle timeout {before.SessionIdleMinutes} to {after.SessionIdleMinutes} minutes");
        if (before.SessionAbsoluteMinutes != after.SessionAbsoluteMinutes) changed.Add("absolute session timeout");
        if (before.ImportDraftDays != after.ImportDraftDays) changed.Add($"unfinished import drafts kept {before.ImportDraftDays} to {after.ImportDraftDays} days");
        await SaveAsync(cfg, before, after, "Password and session policy changed: " + string.Join(", ", changed), req.Note, ct);
        return await ViewAsync(cfg, ct);
    }

    public async Task<SettingsView> UpdateDiagnosticsAsync(UpdateDiagnostics req, CancellationToken ct = default)
    {
        var cfg = await ConfigAsync(ct, req.RowVersion);
        if (cfg.DiagnosticsOptIn == req.DiagnosticsOptIn) return await ViewAsync(cfg, ct);
        cfg.DiagnosticsOptIn = req.DiagnosticsOptIn;
        await SaveAsync(cfg, new { diagnostics_opt_in = !req.DiagnosticsOptIn }, new { diagnostics_opt_in = req.DiagnosticsOptIn },
            req.DiagnosticsOptIn ? "Diagnostics opt-in turned on" : "Diagnostics opt-in turned off", req.Note, ct);
        return await ViewAsync(cfg, ct);
    }

    /// <summary>
    /// Creator-cannot-approve (D33/D34 as a setting): written as a new organization version of the
    /// platform.approval_defaults rule set, approved by the administrator who changed the setting, superseding the
    /// organization's previous version. Turning it Off needs a note.
    /// </summary>
    public async Task<SettingsView> UpdateApprovalsAsync(UpdateApprovals req, CancellationToken ct = default)
    {
        var orgId = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var current = await approvals.CreatorCannotApproveAsync(ct);
        if (current == req.CreatorCannotApprove) return await GetAsync(ct);
        var note = ConfigChangeLog.CleanNote(req.Note);
        if (!req.CreatorCannotApprove && note is null) throw new ValidationException("note", "Give a note explaining why creators may approve their own changes.");

        var today = await BusinessDate.TodayAsync(db, ct);
        var previous = await db.Set<RuleSet>().Where(s => s.Name == RuleSets.Approval && s.OrgId == orgId && s.Status == "approved").ToListAsync(ct);
        foreach (var p in previous)
        {
            p.Status = "superseded";
            if (p.EffectiveTo is null || p.EffectiveTo > today) p.EffectiveTo = today > p.EffectiveFrom ? today : null;
        }

        var version = (await db.Set<RuleSet>().Where(s => s.Name == RuleSets.Approval && s.OrgId == orgId).MaxAsync(s => (int?)s.Version, ct) ?? 0) + 1;
        var set = new RuleSet
        {
            OrgId = orgId, Id = Ids.New(), Name = RuleSets.Approval, Version = version, EffectiveFrom = today, Status = "approved",
            SourceCitation = "Organization setting changed in Organization settings", ApprovedBy = actor.ActorId, ApprovedAt = clock.UtcNow,
        };
        db.Add(set);
        db.Add(new RuleValue
        {
            OrgId = orgId, Id = Ids.New(), RuleSetId = set.Id, RuleKey = ApprovalPolicy.Key, ValueKind = "bool", ValueBool = req.CreatorCannotApprove,
            Citation = set.SourceCitation, EffectiveFrom = today,
        });
        await db.SaveChangesAsync(ct);
        var cfg = await ConfigAsync(ct);
        var a = await audit.WriteAsync(new AuditEntry("configuration.updated", "tenant_configuration", cfg.Id,
            new { creator_cannot_approve = current }, new { creator_cannot_approve = req.CreatorCannotApprove, rule_set_version = version }, note), ct);
        await changes.RecordAsync(ConfigItemTypes.Setting, cfg.Id,
            req.CreatorCannotApprove ? "Creator cannot approve turned on" : "Creator cannot approve turned off", note, a, ct);
        return await ViewAsync(cfg, ct);
    }

    // ---------- branding for every signed-in user and printed output (PLT-38) ----------

    public async Task<BrandingView> BrandingAsync(CancellationToken ct = default)
    {
        var cfg = await ConfigAsync(ct);
        return new BrandingView(cfg.LicenseeDisplayName, TopBarOf(cfg), cfg.LogoFileId is not null);
    }

    public async Task<(StoredFile File, byte[] Content)?> LogoAsync(CancellationToken ct = default)
    {
        var cfg = await ConfigAsync(ct);
        return cfg.LogoFileId is { } id ? await files.ReadAsync(id, ct) : null;
    }

    /// <summary>fn-plt-branding-render: the name always; the logo only when stored and readable (PLT-38 AC2: no error).</summary>
    public async Task<PrintHeader> PrintHeaderAsync(CancellationToken ct = default)
    {
        var cfg = await ConfigAsync(ct);
        if (cfg.LogoFileId is not { } id) return new PrintHeader(cfg.LicenseeDisplayName, null, null);
        try
        {
            var logo = await files.ReadAsync(id, ct);
            return logo is { } l ? new PrintHeader(cfg.LicenseeDisplayName, l.File.ContentType, Convert.ToBase64String(l.Content)) : new PrintHeader(cfg.LicenseeDisplayName, null, null);
        }
        catch (IOException)
        {
            return new PrintHeader(cfg.LicenseeDisplayName, null, null);
        }
    }

    // ---------- internals ----------

    private async Task<TenantConfiguration> ConfigAsync(CancellationToken ct, int? expectedVersion = null)
    {
        var cfg = await db.Set<TenantConfiguration>().SingleOrDefaultAsync(ct) ?? throw new NotFoundException("Organization settings");
        if (expectedVersion is { } v && v != cfg.RowVersion) throw new ConcurrencyException();
        return cfg;
    }

    private async Task SaveAsync(TenantConfiguration cfg, object oldValue, object newValue, string summary, string? note, CancellationToken ct)
    {
        var cleanNote = ConfigChangeLog.CleanNote(note);
        await db.SaveChangesAsync(ct);
        var a = await audit.WriteAsync(new AuditEntry("configuration.updated", "tenant_configuration", cfg.Id, oldValue, newValue, cleanNote), ct);
        await changes.RecordAsync(ConfigItemTypes.Setting, cfg.Id, summary, cleanNote, a, ct);
    }

    private async Task<SettingsView> ViewAsync(TenantConfiguration cfg, CancellationToken ct)
    {
        OrganizationInfo org;
        using (db.UnscopedRegistryRead())
        {
            org = await db.Set<Organization>().Where(o => o.Id == cfg.OrgId)
                .Select(o => new OrganizationInfo(o.Id, o.Code, o.Name, o.DefaultTimeZone, o.Status)).SingleAsync(ct);
        }

        var defaults = new List<DefaultValue>();
        foreach (var (key, _) in DefaultKeys)
        {
            var v = await rules.GetAsync(RuleSets.Security, key, null, ct);
            defaults.Add(new DefaultValue(key, v.Number, v.Bool, v.Unit, v.Citation, v.SetVersion, v.EffectiveFrom));
        }

        string? logoName = null, logoType = null;
        if (cfg.LogoFileId is { } logoId)
        {
            var f = await db.Set<FileObject>().Where(x => x.Id == logoId).Select(x => new { x.OriginalName, x.ContentType }).SingleOrDefaultAsync(ct);
            logoName = f?.OriginalName;
            logoType = f?.ContentType;
        }

        var updatedBy = await db.Set<AppUser>().Where(u => u.Id == cfg.UpdatedBy).Select(u => u.FullName).SingleOrDefaultAsync(ct);
        return new SettingsView(cfg.Id, org, cfg.LicenseeDisplayName,
            new BrandingSettings(cfg.LicenseeDisplayName, TopBarOf(cfg), cfg.LogoFileId is not null, logoName, logoType),
            Policy(cfg), cfg.DiagnosticsOptIn, cfg.SsoEnabled, await approvals.CreatorCannotApproveAsync(ct), cfg.MailSecretEnc is not null,
            cfg.RowVersion, defaults, TopBarPalette, cfg.UpdatedAt, updatedBy);
    }

    private static PolicySettings Policy(TenantConfiguration c) => new(c.PasswordMinLength, c.PasswordHistoryDepth, c.PasswordAgingDays, c.LockoutThreshold,
        c.LockoutMinutes, c.SessionIdleMinutes, c.SessionAbsoluteMinutes, c.ImportDraftDays);

    /// <summary>Bounds of the import draft lifetime (the same bounds as the database check ck_tenant_configuration_import_draft_days, M025).</summary>
    public const int MinImportDraftDays = 1;

    public const int MaxImportDraftDays = 365;

    private static string? TopBarOf(TenantConfiguration cfg)
    {
        if (string.IsNullOrWhiteSpace(cfg.BrandColors)) return null;
        try
        {
            return JsonNode.Parse(cfg.BrandColors)?["topBar"]?.GetValue<string>();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private async Task<HashSet<string>> AllowedLogoTypesAsync(CancellationToken ct)
    {
        var v = await rules.GetAsync(RuleSets.Operational, "branding.logo_content_types", null, ct);
        return JsonSerializer.Deserialize<List<string>>(v.Json ?? "[]")!.Select(t => t.ToLowerInvariant()).ToHashSet();
    }

    /// <summary>The bytes must be what the declared type says: the PNG signature, or an XML document whose root is svg.</summary>
    public static bool LooksLike(string contentType, byte[] bytes)
    {
        if (contentType == "image/png")
        {
            byte[] sig = [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A];
            return bytes.Length > sig.Length && bytes.AsSpan(0, sig.Length).SequenceEqual(sig);
        }

        if (contentType == "image/svg+xml")
        {
            var head = Encoding.UTF8.GetString(bytes, 0, Math.Min(bytes.Length, 1024)).TrimStart('﻿', ' ', '\r', '\n', '\t');
            if (head.StartsWith("<?xml", StringComparison.Ordinal))
            {
                var end = head.IndexOf("?>", StringComparison.Ordinal);
                head = end < 0 ? string.Empty : head[(end + 2)..].TrimStart();
            }

            // active content is refused outright; the logo is also served with a sandboxing CSP
            var all = Encoding.UTF8.GetString(bytes);
            string[] active = ["<script", "javascript:", "<foreignobject", " onload", " onerror", " onclick", "<iframe", "<embed", "<object"];
            return head.StartsWith("<svg", StringComparison.OrdinalIgnoreCase) && !active.Any(a => all.Contains(a, StringComparison.OrdinalIgnoreCase));
        }

        return false;
    }
}
