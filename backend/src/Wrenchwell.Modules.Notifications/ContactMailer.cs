using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Modules.Notifications.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Notifications;

/// <summary>
/// <see cref="IContactMailer"/> over the organization's own mail server (the invitation and test-send path:
/// <see cref="MailSettingsService.ServerAsync"/> and <see cref="IMailTransport"/>). The outcome is logged with the
/// organization id only (never the address, which is personal data). No delivery log row: app.delivery_log_entry needs a
/// notification or the test-send mark (ck_delivery_log_entry_notification_or_test), and a contact has neither.
/// </summary>
public sealed class ContactMailer(AppDbContext db, MailSettingsService mail, IMailTransport transport, ILogger<ContactMailer> log) : IContactMailer
{
    public async Task<string> SendAsync(ContactMail message, CancellationToken ct = default)
    {
        var orgId = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        // CO-R7-10 (CSE-R6-19, RS): a sandbox sends no email through any path; checked before the not-configured branch (one rule, no dependence on settings)
        if (await OrgEnvironment.IsSandboxAsync(db, ct))
        {
            log.LogInformation("A contact email of organization {OrgId} was not sent: the organization is a sandbox", orgId);
            return "suppressed";
        }

        var server = await mail.ServerAsync(ct);
        if (server is null)
        {
            log.LogWarning("A contact email of organization {OrgId} was not sent: mail is not configured", orgId);
            return "not_configured";
        }

        try
        {
            await transport.SendAsync(server, new OutgoingMail(message.To, message.ToName ?? message.To, message.Subject, message.Body), ct);
            log.LogInformation("A contact email of organization {OrgId} was sent", orgId);
            return "sent";
        }
        catch (MailDeliveryException e)
        {
            // Run 4 R1b CO-4 (CSE-17, K13): the SMTP reply can quote the recipient address, so only a failure code is logged (never the reply text)
            log.LogWarning("A contact email of organization {OrgId} could not be sent: failure code {Code}", orgId, MailFailureCodes.Of(e.Reason));
            return "failed";
        }
    }
}

/// <summary>Run 4 R1b CO-4: a stable failure code for a mail delivery error, derived from the SMTP status number only (no reply text, no address).</summary>
public static class MailFailureCodes
{
    public static string Of(string? reason)
    {
        if (string.IsNullOrWhiteSpace(reason)) return "mail_failed";
        var m = System.Text.RegularExpressions.Regex.Match(reason, @"\b([245]\d\d)\b");
        return m.Success ? "smtp_" + m.Groups[1].Value : "mail_failed";
    }
}
