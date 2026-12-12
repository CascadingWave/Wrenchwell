using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Notifications.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// The sender of the requester email outbox (contract F40; replaces the R2a send-at-commit path). Runs in the organization's
/// unit of work as the system job: every due row (not sent, not failed, next attempt reached) is written from the request's
/// current state and sent through <see cref="IContactMailer"/> to the address read from request_contact now. Single-use
/// secrets are issued at send time and only their hash is stored: the confirmation token (confirm) and the status token
/// (status_link, resend; the previous status token stops working). A failed attempt waits the backoff and after
/// requests.contact_mail_max_attempts the row is failed; both outcomes are audited without the address or the text.
/// </summary>
public sealed class ContactMailSender(AppDbContext db, IContactMailer mailer, IAuditWriter audit, RuleLookup rules, IClock clock, IServiceProvider services,
    WorkSideEffects side, ILogger<ContactMailSender> log)
{
    private const int Batch = 200;

    /// <summary>What the first unit of work of one row prepared: a terminal outcome without sending, or the message to send.</summary>
    internal sealed record Prepared(Guid RowId, string Kind, Guid? SiteId, string? Outcome, ContactMail? Mail);

    /// <summary>
    /// CSE-9 (F151): one row per unit of work. For each due row: (1) a short unit claims the row (the attempt is counted and the
    /// next attempt moved past the backoff, so a parallel run does not take it), issues the single-use token and commits; (2) the
    /// message is sent by SMTP outside any transaction and without the audit-chain lock; (3) a second short unit records sent_at
    /// or the retry or failure, and the audit event. A failure on one row is logged and never rolls back another row.
    /// </summary>
    public async Task<(int Sent, int Failed)> RunAsync(CancellationToken ct = default)
    {
        var now = clock.UtcNow;
        var due = await db.Set<ContactMailOutbox>().AsNoTracking().Where(m => m.SentAt == null && m.FailedAt == null && m.NextAttemptAt <= now)
            .OrderBy(m => m.NextAttemptAt).ThenBy(m => m.Id).Take(Batch).Select(m => m.Id).ToListAsync(ct);
        if (due.Count == 0) return (0, 0);
        var maxAttempts = await rules.IntAsync(RuleSets.RequestsTriage, "requests.contact_mail_max_attempts", ct);
        var backoff = await rules.IntAsync(RuleSets.RequestsTriage, "requests.contact_mail_backoff_minutes", ct);
        int sent = 0, failed = 0;
        foreach (var id in due)
        {
            try
            {
                Prepared? prepared = null;
                await side.RunAsync(async sp => prepared = await sp.GetRequiredService<ContactMailSender>().PrepareAsync(id, backoff, ct), ct);
                if (prepared is null) continue; // no longer due (sent, failed or claimed by another run)

                var outcome = prepared.Outcome;
                if (outcome is null)
                {
                    try
                    {
                        outcome = await mailer.SendAsync(prepared.Mail!, ct) switch
                        {
                            "sent" => "sent",
                            "not_configured" => "mail.not_configured",
                            "suppressed" => "mail.suppressed", // CO-R7-10 (CSE-R6-19): a sandbox organization, terminal (never retried)
                            _ => "smtp.failed",
                        };
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        log.LogWarning("Requester email {OutboxId} could not be handed to the mail server ({Error})", id, ex.GetType().Name);
                        outcome = "smtp.failed";
                    }
                }

                // F163: a mail the server accepted is marked handed off in its own short unit before the record unit, so a record
                // unit that keeps failing never leads to a second email (the next cycle records the earlier hand-off as sent)
                if (outcome == "sent" && prepared.Outcome is null) await MarkHandedOffAsync(id, ct);

                var final = await RecordWithRetryAsync(prepared, outcome, maxAttempts, backoff, ct);
                if (final == "sent") sent++;
                else if (final == "failed") failed++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // the row's own units rolled back; every other row keeps what it committed
                log.LogError(ex, "Requester email {OutboxId} was not processed in this cycle", id);
            }
        }

        return (sent, failed);
    }

    /// <summary>Unit 1 (CSE-9): claim the row, count the attempt, compose (issuing a token hash) and commit; null when the row is not due.</summary>
    internal async Task<Prepared?> PrepareAsync(Guid rowId, int backoff, CancellationToken ct)
    {
        var now = clock.UtcNow;
        var row = await db.Set<ContactMailOutbox>().SingleOrDefaultAsync(m => m.Id == rowId && m.SentAt == null && m.FailedAt == null && m.NextAttemptAt <= now, ct);
        if (row is null) return null;
        if (row.LastErrorClass == HandoffMade)
        {
            // F163: an earlier cycle handed this mail to the server but could not record it: record it sent now - no new send,
            // no new token, no new attempt
            row.NextAttemptAt = now.AddMinutes(Math.Max(backoff, 1));
            var site = await db.Set<WorkRequest>().AsNoTracking().Where(x => x.Id == row.RequestId).Select(x => (Guid?)x.SiteId).SingleOrDefaultAsync(ct);
            await db.SaveChangesAsync(ct);
            return new Prepared(row.Id, row.Kind, site, "sent", null);
        }

        row.Attempts++;
        row.NextAttemptAt = now.AddMinutes(Math.Max(backoff, 1)); // the claim; the record step sets the real next attempt
        var r = await db.Set<WorkRequest>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == row.RequestId, ct);
        var contact = await db.Set<RequestContact>().SingleOrDefaultAsync(c => c.Id == row.ContactId, ct);
        string? outcome = null;
        ContactMail? mail = null;
        if (r is null || contact is null) outcome = "request.missing";
        else if (contact.UnsubscribedAt is not null) outcome = "contact.unsubscribed";
        else
        {
            mail = await ComposeAsync(row, r, contact, now, ct);
            if (mail is null) outcome = "mail.nothing_to_send";
        }

        await db.SaveChangesAsync(ct);
        return new Prepared(row.Id, row.Kind, r?.SiteId, outcome, mail);
    }

    /// <summary>
    /// F163: the marker that the server accepted the mail of a row whose record unit has not committed yet. It lives in the outbox's
    /// own last_error_class column (a lower-case code, M035), written in its own short unit right after the hand-off; the record unit
    /// clears it with sent_at.
    /// </summary>
    public const string HandoffMade = "handoff.made";

    /// <summary>F163: the waits before the 2nd, 3rd and 4th try of the record unit (bounded; then the row is left to the next cycle).</summary>
    private static readonly int[] RecordRetryDelaysMs = [200, 500, 1000];

    private async Task MarkHandedOffAsync(Guid rowId, CancellationToken ct)
    {
        try
        {
            await side.RunAsync(async sp =>
            {
                var sdb = sp.GetRequiredService<AppDbContext>();
                var row = await sdb.Set<ContactMailOutbox>().SingleAsync(m => m.Id == rowId, ct);
                if (row.SentAt is not null) return;
                row.LastErrorClass = HandoffMade;
                await sdb.SaveChangesAsync(ct);
            }, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogWarning("Requester email {OutboxId}: the hand-off could not be marked ({Error})", rowId, ex.GetType().Name);
        }
    }

    /// <summary>F163: the record unit, tried again after short waits when it fails; the last failure is thrown to the row's handler.</summary>
    private async Task<string?> RecordWithRetryAsync(Prepared prepared, string outcome, int maxAttempts, int backoff, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                string? final = null;
                await side.RunAsync(async sp => final = await sp.GetRequiredService<ContactMailSender>().RecordAsync(prepared, outcome, maxAttempts, backoff, ct), ct);
                return final;
            }
            catch (Exception ex) when (ex is not OperationCanceledException && attempt < RecordRetryDelaysMs.Length)
            {
                log.LogWarning("Requester email {OutboxId}: recording the outcome failed ({Error}); trying again", prepared.RowId, ex.GetType().Name);
                await Task.Delay(RecordRetryDelaysMs[attempt], ct);
            }
        }
    }

    /// <summary>Unit 2 (CSE-9): sent_at, or the next attempt or failure, and the audit event; "sent", "failed" or "retry".</summary>
    internal async Task<string> RecordAsync(Prepared prepared, string outcome, int maxAttempts, int backoff, CancellationToken ct)
    {
        var row = await db.Set<ContactMailOutbox>().SingleAsync(m => m.Id == prepared.RowId, ct);
        if (outcome == "sent")
        {
            row.SentAt = clock.UtcNow;
            row.LastErrorClass = null;
        }
        else
        {
            row.LastErrorClass = outcome;
            var next = outcome is "request.missing" or "contact.unsubscribed" or "mail.nothing_to_send" or "mail.suppressed" ? null
                : ContactMailBackoff.NextAttempt(row.Attempts, clock.UtcNow, maxAttempts, backoff);
            if (next is { } at) row.NextAttemptAt = at;
            else row.FailedAt = clock.UtcNow;
        }

        await db.SaveChangesAsync(ct);
        if (row.SentAt is not null || row.FailedAt is not null)
        {
            await audit.WriteAsync(new AuditEntry(row.SentAt is not null ? RequestEvents.ContactMailSent : RequestEvents.ContactMailFailed, RequestEntityTypes.ContactMail, row.Id, null,
                new { outbox_id = row.Id, request_id = row.RequestId, kind = row.Kind, attempts = row.Attempts, error_class = row.LastErrorClass }, SiteId: prepared.SiteId), ct);
        }

        log.LogInformation("Requester email {OutboxId} ({Kind}) attempt {Attempt}: {Outcome}", row.Id, row.Kind, row.Attempts, outcome);
        return row.SentAt is not null ? "sent" : row.FailedAt is not null ? "failed" : "retry";
    }

    private string Base(JsonElement payload) =>
        (services.GetService(typeof(IConfiguration)) as IConfiguration)?["Notifications:PublicBaseUrl"] is { Length: > 0 } b ? b.TrimEnd('/')
        : payload.TryGetProperty("base", out var p) && p.GetString() is { Length: > 0 } pb ? pb.TrimEnd('/') : string.Empty;

    /// <summary>The message of a row from the request's current state (requester-visible content only; R-8).</summary>
    private async Task<ContactMail?> ComposeAsync(ContactMailOutbox row, WorkRequest r, RequestContact c, DateTimeOffset now, CancellationToken ct)
    {
        var payload = JsonDocument.Parse(string.IsNullOrWhiteSpace(row.Payload) ? "{}" : row.Payload).RootElement;
        var code = RequestReferenceCodes.Display(r.ReferenceCode);
        // CO-R7-14 (CSE-21): the contact's name and the requester-visible texts are cleaned of control characters for the mail only
        var cleanName = ContactMailText.Line(c.ContactName);
        var toName = cleanName.Length == 0 ? null : cleanName;
        var name = cleanName.Length == 0 ? ContactMailText.NoName : cleanName;
        switch (row.Kind)
        {
            case ContactMailKinds.Confirm:
            {
                var token = RequestTokens.New(RequestTokens.ConfirmTokenBytes);
                var hours = await rules.IntAsync(RuleSets.RequestsIntake, "intake.confirm_link_hours", ct);
                c.ConfirmTokenHash = RequestTokens.Hash(token);
                c.ConfirmTokenExpiresAt = now.AddHours(hours);
                await db.SaveChangesAsync(ct);
                var notice = r.IntakeLinkId is { } lid ? await db.Set<IntakeLink>().AsNoTracking().Where(l => l.Id == lid).Select(l => l.EmergencyNotice).SingleOrDefaultAsync(ct) : null;
                return new ContactMail(c.ContactEmail, toName, $"Confirm your report {code}",
                    $"""
                    Hello {name},

                    We received your report {code}. Confirm your email address so that it can be reviewed:

                    {Base(payload)}/r/confirm#t={token}

                    The link works for {hours} hours. If you did not send this report, you can ignore this email.
                    {(notice is { } n ? Environment.NewLine + ContactMailText.Block(n) : string.Empty)}
                    """);
            }

            case ContactMailKinds.StatusLink:
            case ContactMailKinds.Resend:
            {
                var token = RequestTokens.New(RequestTokens.StatusTokenBytes);
                c.StatusTokenHash = RequestTokens.Hash(token);
                await db.SaveChangesAsync(ct);
                var intro = row.Kind == ContactMailKinds.Resend
                    ? $"You asked for the status link of your report {code} again. The earlier link no longer works."
                    : $"Thank you for confirming your report {code}. A person will review it.";
                return new ContactMail(c.ContactEmail, toName, $"Your report {code}",
                    $"""
                    Hello {name},

                    {intro}

                    Check its status at any time with this link (keep it to yourself; it is your own):

                    {Base(payload)}/r/status?c={code}#t={token}
                    """);
            }

            case ContactMailKinds.InfoRequested:
            {
                var commentId = payload.TryGetProperty("comment_id", out var ci) && ci.TryGetGuid(out var g) ? g : (Guid?)null;
                var question = commentId is { } id
                    ? await db.Set<Comment>().AsNoTracking().Where(x => x.Id == id && x.Visibility == CommentValues.RequesterVisible && x.Status == CommentValues.Posted)
                        .Select(x => x.Body).SingleOrDefaultAsync(ct)
                    : null;
                return new ContactMail(c.ContactEmail, toName, $"More information needed for your report {code}",
                    $"""
                    Hello {name},

                    The maintenance team needs more information about your report {code}:

                    {(question is null ? "Please open your status page to read the question." : ContactMailText.Block(question))}

                    Reply on your status page (the link we sent you when you confirmed the report).
                    """);
            }

            case ContactMailKinds.Notice when payload.TryGetProperty("event", out var ev) && ev.GetString() == "comment":
            {
                // R5b spec 9 comment_requester_visible (contact): the first characters of a comment that is still visible and posted;
                // an internal or hidden comment is never read here (the filter is in the query)
                var commentId = payload.TryGetProperty("comment_id", out var ci) && ci.TryGetGuid(out var g) ? g : (Guid?)null;
                var text = commentId is { } id
                    ? await db.Set<Comment>().AsNoTracking().Where(x => x.Id == id && x.Visibility == CommentValues.RequesterVisible && x.Status == CommentValues.Posted)
                        .Select(x => x.Body).SingleOrDefaultAsync(ct)
                    : null;
                return new ContactMail(c.ContactEmail, toName, $"New message about your report {code}",
                    $"""
                    Hello {name},

                    The maintenance team wrote about your report {code}:

                    {(text is null ? "Please open your status page to read it." : CommentRules.Excerpt(ContactMailText.Block(text)))}

                    Read it and reply on your status page (the link we sent you when you confirmed the report).
                    """);
            }

            default:
            {
                var label = await LabelAsync(r, ct);
                var reason = r.Status == RequestStatuses.Declined ? await DeclineTextAsync(r, ct) : null;
                var lines = row.Kind == ContactMailKinds.Digest ? "There were several updates today. This is the latest." : "There is an update.";
                return new ContactMail(c.ContactEmail, toName, $"Update on your report {code}",
                    $"""
                    Hello {name},

                    {lines}

                    Your report {code} is now: {label}.
                    {(reason is null ? string.Empty : Environment.NewLine + "Reason: " + ContactMailText.Line(reason))}

                    Check it on your status page (the link we sent you when you confirmed the report).
                    """);
            }
        }
    }

    private async Task<string> LabelAsync(WorkRequest r, CancellationToken ct)
    {
        var wo = r.ConvertedWorkOrderId is { } w ? await db.Set<WorkOrder>().AsNoTracking().Where(x => x.Id == w).Select(x => x.Status).SingleOrDefaultAsync(ct) : null;
        return RequestStatusLabels.Requester(r.Status, wo);
    }

    /// <summary>The decline reason as the requester sees it: the text exactly as entered, else the reason's label.</summary>
    internal async Task<string?> DeclineTextAsync(WorkRequest r, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(r.DeclinedReasonText)) return r.DeclinedReasonText;
        return r.DeclinedReasonId is { } id ? await db.Set<ConfigListValue>().AsNoTracking().Where(v => v.Id == id).Select(v => v.Label).SingleOrDefaultAsync(ct) : null;
    }
}
