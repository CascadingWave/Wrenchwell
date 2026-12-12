using System.Net.Mail;
using System.Text;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Notifications.Contracts;
using Wrenchwell.Modules.Operations.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Notifications;

/// <summary>
/// Mail through the licensee's own mail server (PLT-28). Settings live on the organization's tenant_configuration; the
/// account secret is encrypted with ASP.NET Core Data Protection and is never returned, exported, logged or audited.
/// </summary>
public sealed class MailSettingsService(
    AppDbContext db, IDataProtectionProvider protection, IAuditWriter audit, IMailTransport transport, RuleLookup rules, ITenantLimits limits, IClock clock)
{
    private const string Purpose = "Wrenchwell.MailSecret.v1";
    private static readonly string[] SecurityModes = ["none", "starttls", "tls"];

    public async Task<MailSettingsView> GetAsync(CancellationToken ct = default)
    {
        var c = await ConfigAsync(ct);
        return new MailSettingsView(c.MailHost, c.MailPort, c.MailSecurity, c.MailSenderName, c.MailSenderAddress, c.MailAccountName, c.MailSecretEnc is { Length: > 0 },
            c.MailHost is not null, c.RowVersion);
    }

    public async Task<MailSettingsView> SaveAsync(SaveMailSettingsRequest req, CancellationToken ct = default)
    {
        var c = await ConfigAsync(ct);
        if (c.RowVersion != req.RowVersion) throw new ConcurrencyException();
        var host = Blank(req.Host);
        var errors = new Dictionary<string, string[]>();
        if (host is not null)
        {
            if (host.Length > 255 || Uri.CheckHostName(host) == UriHostNameType.Unknown) errors["host"] = ["Enter the mail server host name or address."];
            // the product never relays through its maker (PLT-04 AC5): the host is the licensee's own server
            else if (host.Contains("cascadingwave", StringComparison.OrdinalIgnoreCase)) errors["host"] = ["Use your own organization's mail server."];
            // Run 17 R4 (S17-3): in the hosted edition the mail server is never on a loopback, private or link-local network
            else if (!await PrivateNetworkAllowedAsync(ct) && PrivateAddresses.IsLocalOrPrivateHost(host)) errors["host"] = [PrivateHostText];
            if (req.Port is not (>= 1 and <= 65535)) errors["port"] = ["Enter a port from 1 to 65535."];
            if (req.Security is null || !SecurityModes.Contains(req.Security)) errors["security"] = ["Choose none, STARTTLS or TLS."];
            if (!IsEmail(req.SenderAddress)) errors["senderAddress"] = ["Enter the sender email address."];
        }

        if (Blank(req.SenderName) is { Length: > 200 }) errors["senderName"] = ["Use at most 200 characters."];
        if (Blank(req.AccountName) is { Length: > 200 }) errors["accountName"] = ["Use at most 200 characters."];
        if (req.Secret is { Length: > 1000 }) errors["secret"] = ["The secret is too long."];
        if (errors.Count > 0) throw new ValidationException(errors);

        var before = Snapshot(c);
        var credentialChanged = req.ClearSecret || !string.IsNullOrEmpty(req.Secret);
        c.MailHost = host;
        c.MailPort = host is null ? null : req.Port;
        c.MailSecurity = host is null ? null : req.Security;
        c.MailSenderAddress = host is null ? null : req.SenderAddress!.Trim();
        c.MailSenderName = Blank(req.SenderName);
        c.MailAccountName = Blank(req.AccountName);
        if (req.ClearSecret) c.MailSecretEnc = null;
        else if (!string.IsNullOrEmpty(req.Secret)) c.MailSecretEnc = protection.CreateProtector(Purpose).Protect(Encoding.UTF8.GetBytes(req.Secret));
        await db.SaveChangesAsync(ct);
        // the credential itself never enters the audit trail; only the fact that it changed
        var ev = await audit.WriteAsync(new AuditEntry("configuration.mail_changed", "tenant_configuration", c.Id, before,
            new { mail_host = c.MailHost, mail_port = c.MailPort, mail_security = c.MailSecurity, mail_sender_name = c.MailSenderName, mail_sender_address = c.MailSenderAddress,
                mail_account_name = c.MailAccountName, credential_changed = credentialChanged }), ct);
        db.Add(new ConfigurationChange
        {
            OrgId = c.OrgId, Id = Ids.New(), ItemType = "mail_settings", ItemId = c.Id,
            Summary = host is null ? "Mail server removed" : $"Mail server set to {host}:{c.MailPort} ({c.MailSecurity})", AuditEventId = ev.Id, AuditOccurredAt = ev.OccurredAt,
        });
        await db.SaveChangesAsync(ct);
        return await GetAsync(ct);
    }

    /// <summary>
    /// Sends a test email now through the saved settings (fn-ntf-mail-test-send). The real outcome is returned and a
    /// delivery log entry is written either way (PLT-28 AC1); a failure is an outcome, not an error.
    /// </summary>
    public async Task<TestSendResult> TestSendAsync(TestSendRequest req, CancellationToken ct = default)
    {
        if (!IsEmail(req.To)) throw new ValidationException("to", "Enter the email address to send the test to.");
        await limits.EnsureWithinAsync(LimitKinds.RequestsPerPeriod, 1, ct);
        // CO-R7-10 (CSE-R6-19, RS): a sandbox sends no email through any path, so the transport is never reached; the delivery log keeps
        // the attempt (PLT-28 AC1) as outcome failed with a "Suppressed:" reason (the M007 CHECK has no suppressed outcome; no migration)
        if (await OrgEnvironment.IsSandboxAsync(db, ct)) return await LogTestSendAsync(req, SuppressedOutcome, SuppressedReason, "failed", SuppressedLogReason, ct);
        var server = await ServerAsync(ct) ?? throw new ConflictException("Mail is not configured. Save the mail server settings first.");
        // Run 17 R4 (S17-3): a private host saved before the organization became hosted is refused before any connection is made
        if (!server.AllowPrivateNetwork && PrivateAddresses.IsLocalOrPrivateHost(server.Host)) throw new CodedException(422, PrivateHostCode, PrivateHostText);
        string outcome = "sent";
        string? reason = null;
        try
        {
            await transport.SendAsync(server, new OutgoingMail(req.To.Trim(), req.To.Trim(), "Wrenchwell test email",
                "This is a test email from Wrenchwell, sent through your organization's own mail server. No action is needed."), ct);
        }
        catch (MailDeliveryException e)
        {
            outcome = "failed";
            reason = NotificationData.Trim(e.Reason, 500);
        }

        return await LogTestSendAsync(req, outcome, reason, outcome, reason, ct);
    }

    /// <summary>CO-R7-10: the answer outcome of a test send in a sandbox organization (no email is sent).</summary>
    public const string SuppressedOutcome = "suppressed";

    /// <summary>CO-R7-10: the reason answered for a suppressed test send.</summary>
    public const string SuppressedReason = "This is a sandbox organization; no email is sent.";

    /// <summary>CO-R7-10: the delivery log failure reason of a suppressed test send.</summary>
    public const string SuppressedLogReason = "Suppressed: sandbox organization, no email sent.";

    /// <summary>Writes the test-send delivery log row and its audit event; <paramref name="logOutcome"/> is the outcome the M007 CHECK allows.</summary>
    private async Task<TestSendResult> LogTestSendAsync(TestSendRequest req, string outcome, string? reason, string logOutcome, string? logReason, CancellationToken ct)
    {
        var entry = new DeliveryLogEntry
        {
            OrgId = db.ScopeOrgId!.Value, Id = Ids.New(), IsTestSend = true, Channel = Channels.Email, AttemptedAt = clock.UtcNow, Outcome = logOutcome,
            FailureReason = logReason, RecipientAddress = req.To.Trim(),
        };
        db.Add(entry);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("notification.test_send", "delivery_log_entry", entry.Id, null, new { to = entry.RecipientAddress, outcome, reason }), ct);
        return new TestSendResult(outcome, reason, entry.Id);
    }

    /// <summary>The organization's mail server with the secret decrypted, or null when mail is not configured.</summary>
    public async Task<MailServer?> ServerAsync(CancellationToken ct = default)
    {
        var c = await db.Set<TenantConfiguration>().AsNoTracking().SingleOrDefaultAsync(ct);
        if (c?.MailHost is null || c.MailPort is null || c.MailSecurity is null || c.MailSenderAddress is null) return null;
        var secret = c.MailSecretEnc is { Length: > 0 } enc ? Encoding.UTF8.GetString(protection.CreateProtector(Purpose).Unprotect(enc)) : null;
        return new MailServer(c.MailHost, c.MailPort.Value, c.MailSecurity, c.MailAccountName, secret, c.MailSenderName, c.MailSenderAddress,
            await rules.IntAsync(NotificationRuleSets.Defaults, "mail.timeout_seconds", ct), await PrivateNetworkAllowedAsync(ct));
    }

    /// <summary>Run 17 R4 (S17-3): the code of a refused private or local mail server in the hosted edition.</summary>
    public const string PrivateHostCode = "mail_host_not_public";

    private const string PrivateHostText = "Enter a public mail server address; this organization cannot use a mail server on a private or local network.";

    /// <summary>
    /// Run 17 R4 (S17-3): only an installed organization may use a mail server on a loopback, private or link-local network (the licensee's
    /// own server); an organization in the hosted edition may not (platform.organization.deployment_mode, as for identity providers).
    /// </summary>
    private async Task<bool> PrivateNetworkAllowedAsync(CancellationToken ct)
    {
        var org = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var mode = await db.Database.SqlQuery<string>($"SELECT o.deployment_mode AS \"Value\" FROM platform.organization o WHERE o.id = {org}").SingleAsync(ct);
        return string.Equals(mode, "installed", StringComparison.Ordinal);
    }

    public async Task<bool> ConfiguredAsync(CancellationToken ct = default) =>
        await db.Set<TenantConfiguration>().AnyAsync(c => c.MailHost != null, ct);

    private async Task<TenantConfiguration> ConfigAsync(CancellationToken ct) =>
        await db.Set<TenantConfiguration>().SingleOrDefaultAsync(ct) ?? throw new NotFoundException("Organization settings");

    private static object Snapshot(TenantConfiguration c) => new
    {
        mail_host = c.MailHost, mail_port = c.MailPort, mail_security = c.MailSecurity, mail_sender_name = c.MailSenderName, mail_sender_address = c.MailSenderAddress,
        mail_account_name = c.MailAccountName,
    };

    public static bool IsEmail(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 320) return false;
        return MailAddress.TryCreate(value.Trim(), out var a) && a.Address == value.Trim();
    }

    private static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}
