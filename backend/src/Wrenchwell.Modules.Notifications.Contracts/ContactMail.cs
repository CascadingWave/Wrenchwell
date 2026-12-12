namespace Wrenchwell.Modules.Notifications.Contracts;

/// <summary>An email to a person who is not a user of the organization (the contact of an anonymous request).</summary>
public sealed record ContactMail(string To, string? ToName, string Subject, string Body);

/// <summary>
/// Mail to an address that belongs to no user (Run 3 R2a, F25: the confirmation and status links of an anonymous request).
/// Sent only through the organization's own mail server (PLT-28), the same server and transport as invitations and the
/// test send; every attempt writes a delivery log entry. There is no outbox retry: app.notification and app.outbox_message
/// address a user, so a contact message is sent at once and a failure is an outcome in the log, not an error.
/// The body must not carry the request description (F25); it is never logged.
/// </summary>
public interface IContactMailer
{
    /// <summary>"sent", "failed" (with the logged reason), "not_configured" or "suppressed" (a sandbox organization: no email is sent, CO-R7-10).</summary>
    Task<string> SendAsync(ContactMail mail, CancellationToken ct = default);
}
