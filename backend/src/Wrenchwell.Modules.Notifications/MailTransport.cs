using System.Net;
using System.Net.Sockets;
using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using MimeKit;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Notifications;

/// <summary>The organization's own mail server (tenant_configuration mail_*), with the secret already decrypted in memory.</summary>
/// <remarks>
/// Run 17 R4 (S17-3): <see cref="AllowPrivateNetwork"/> is false for an organization in the hosted edition; the transport then connects only
/// to public addresses, checked at connect time (no DNS rebinding window).
/// </remarks>
public sealed record MailServer(string Host, int Port, string Security, string? AccountName, string? Secret, string? SenderName, string SenderAddress, int TimeoutSeconds,
    bool AllowPrivateNetwork = true)
{
    /// <summary>Run 16 R3 (FX16-7, F1729): the default record printing would show the mail account secret; it prints [redacted] (or (none)).</summary>
    public override string ToString() =>
        $"MailServer {{ Host = {Host}, Port = {Port}, Security = {Security}, AccountName = {AccountName}, Secret = {(Secret is null ? "(none)" : "[redacted]")}, SenderName = {SenderName}, SenderAddress = {SenderAddress}, TimeoutSeconds = {TimeoutSeconds} }}";
}

/// <summary>A plain-text message: no HTML, so no remote images or tracking pixels (PLT-28, Priya Nair).</summary>
public sealed record OutgoingMail(string ToAddress, string ToName, string Subject, string Body);

/// <summary>A send that did not succeed, with a reason fit to show an administrator (no secret, no stack trace).</summary>
public sealed class MailDeliveryException(string reason) : Exception(reason)
{
    public string Reason => Message;
}

public interface IMailTransport
{
    Task SendAsync(MailServer server, OutgoingMail mail, CancellationToken ct = default);
}

/// <summary>
/// SMTP through MailKit (MIT). Only the configured host is contacted (PLT-28 AC3, PLT-04): no relay, no fallback, and
/// certificate revocation is not fetched from the internet (an OCSP/CRL request would be an unconfigured third party;
/// see docs/security/egress.md). When TLS is required (starttls or tls) a refused certificate fails the send with a
/// stated reason and nothing is sent in plain text (PLT-28 AC4).
/// Run 17 R4 (S17-3): a failure to reach the server (refused, unreachable, a private address in the hosted edition, timed out, dropped)
/// is one generic reason, so the answer cannot be used to probe hosts and ports; the detail goes to the log only.
/// </summary>
public sealed class MailKitTransport(ILogger<MailKitTransport>? logger = null) : IMailTransport
{
    private readonly ILogger log = logger ?? NullLogger<MailKitTransport>.Instance;

    /// <summary>The one reason of a connection that could not be made or did not last.</summary>
    public static string ConnectFailure(string where) => $"Could not connect to the mail server {where}, or the connection did not complete.";

    public async Task SendAsync(MailServer server, OutgoingMail mail, CancellationToken ct = default)
    {
        var message = new MimeMessage();
        message.From.Add(new MailboxAddress(server.SenderName ?? string.Empty, server.SenderAddress));
        message.To.Add(new MailboxAddress(mail.ToName, mail.ToAddress));
        message.Subject = mail.Subject;
        message.Body = new TextPart("plain") { Text = mail.Body };

        var where = $"{server.Host}:{server.Port}";
        using var client = new SmtpClient { Timeout = checked(server.TimeoutSeconds * 1000), CheckCertificateRevocation = false };
        try
        {
            if (server.AllowPrivateNetwork) await client.ConnectAsync(server.Host, server.Port, Options(server.Security), ct);
            else await client.ConnectAsync(await PublicSocketAsync(server, ct), server.Host, server.Port, Options(server.Security), ct);
            if (!string.IsNullOrEmpty(server.AccountName)) await client.AuthenticateAsync(server.AccountName, server.Secret ?? string.Empty, ct);
            await client.SendAsync(message, ct);
            await client.DisconnectAsync(true, ct);
        }
        catch (SslHandshakeException)
        {
            throw new MailDeliveryException($"The TLS certificate of {where} was not accepted (invalid or untrusted). Nothing was sent in plain text.");
        }
        catch (NotSupportedException)
        {
            throw new MailDeliveryException($"The mail server {where} does not offer the required TLS (STARTTLS). Nothing was sent in plain text.");
        }
        catch (AuthenticationException)
        {
            throw new MailDeliveryException($"The mail server {where} did not accept the account name and secret.");
        }
        catch (SmtpCommandException e)
        {
            throw new MailDeliveryException($"The mail server {where} refused the message ({(int)e.StatusCode}): {Clean(e.Message)}");
        }
        catch (SmtpProtocolException)
        {
            throw new MailDeliveryException($"The mail server {where} broke the SMTP conversation.");
        }
        catch (SocketException e)
        {
            log.LogWarning("Mail server connection failed: {SocketError}", e.SocketErrorCode);
            throw new MailDeliveryException(ConnectFailure(where));
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            log.LogWarning("Mail server connection failed: {Failure}", "timeout");
            throw new MailDeliveryException(ConnectFailure(where));
        }
        catch (TimeoutException)
        {
            log.LogWarning("Mail server connection failed: {Failure}", "timeout");
            throw new MailDeliveryException(ConnectFailure(where));
        }
        catch (IOException)
        {
            log.LogWarning("Mail server connection failed: {Failure}", "connection_lost");
            throw new MailDeliveryException(ConnectFailure(where));
        }
        catch (ServiceNotConnectedException)
        {
            log.LogWarning("Mail server connection failed: {Failure}", "not_connected");
            throw new MailDeliveryException(ConnectFailure(where));
        }
    }

    /// <summary>
    /// Run 17 R4 (S17-3, hosted edition): resolves the host, refuses when any address is loopback, private or link-local
    /// (<see cref="PrivateAddresses"/>), and connects a socket to exactly the checked addresses (MailKit then speaks SMTP over it).
    /// </summary>
    private async Task<Socket> PublicSocketAsync(MailServer server, CancellationToken ct)
    {
        var where = $"{server.Host}:{server.Port}";
        IPAddress[] addresses;
        try
        {
            addresses = IPAddress.TryParse(server.Host.Trim('[', ']'), out var literal) ? [literal] : await Dns.GetHostAddressesAsync(server.Host, ct);
        }
        catch (SocketException e)
        {
            log.LogWarning("Mail server name did not resolve: {SocketError}", e.SocketErrorCode);
            throw new MailDeliveryException(ConnectFailure(where));
        }

        if (addresses.Length == 0 || addresses.Any(PrivateAddresses.IsPrivate))
        {
            log.LogWarning("Mail server connection refused: {Failure}", "private_network_address");
            throw new MailDeliveryException(ConnectFailure(where));
        }

        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(server.TimeoutSeconds));
            await socket.ConnectAsync(addresses, server.Port, timeout.Token);
            return socket;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private static SecureSocketOptions Options(string security) => security switch
    {
        "tls" => SecureSocketOptions.SslOnConnect,
        "starttls" => SecureSocketOptions.StartTls,
        _ => SecureSocketOptions.None,
    };

    private static string Clean(string s)
    {
        var one = s.ReplaceLineEndings(" ").Trim();
        return one.Length <= 200 ? one : one[..200];
    }
}
