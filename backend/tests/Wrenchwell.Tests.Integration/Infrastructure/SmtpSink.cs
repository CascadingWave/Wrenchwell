using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace Wrenchwell.Tests.Integration.Infrastructure;

/// <summary>A message the sink accepted.</summary>
public sealed record SinkMessage(string From, IReadOnlyList<string> To, string Data);

/// <summary>
/// A tiny in-process SMTP server for tests (PLT-28 test notes: "SMTP client against in-process stub"). Listens on
/// 127.0.0.1 with an ephemeral port chosen by the OS (no fixed port, no external service, no container). It speaks
/// just enough ESMTP for MailKit: EHLO, optional STARTTLS (with a self-signed certificate the client must refuse),
/// AUTH PLAIN/LOGIN, MAIL, RCPT, DATA, RSET, NOOP, QUIT. Modes let a test force refusals.
/// </summary>
public sealed class SmtpSink : IAsyncDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();
    private readonly X509Certificate2? _certificate;
    private readonly Task _loop;

    public SmtpSink(bool offerStartTls = false)
    {
        if (offerStartTls) _certificate = SelfSigned();
        _listener.Start();
        _loop = Task.Run(AcceptLoopAsync);
    }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    /// <summary>When true, every RCPT is refused with 550 (a permanent failure the retry path still retries).</summary>
    public bool RejectRecipients { get; set; }

    public ConcurrentQueue<SinkMessage> Messages { get; } = new();

    /// <summary>Credentials presented with AUTH (user, secret), so a test can prove the stored secret was decrypted and used.</summary>
    public ConcurrentQueue<(string User, string Secret)> Logins { get; } = new();

    public int Connections => _connections;

    /// <summary>MAIL FROM commands seen (any, including ones later refused): proves whether plain-text sending was attempted.</summary>
    public int MailCommands => _mailCommands;

    private int _connections;
    private int _mailCommands;

    private async Task AcceptLoopAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(_stop.Token);
            }
            catch (Exception) when (_stop.IsCancellationRequested)
            {
                return;
            }
            catch (ObjectDisposedException)
            {
                return;
            }

            Interlocked.Increment(ref _connections);
            _ = Task.Run(() => SessionAsync(client));
        }
    }

    private async Task SessionAsync(TcpClient client)
    {
        using var _ = client;
        Stream stream = client.GetStream();
        try
        {
            var (reader, writer) = Wrap(stream);
            await writer.WriteAsync("220 sink.test ESMTP\r\n");
            var secured = false;
            string from = string.Empty;
            var to = new List<string>();
            while (await reader.ReadLineAsync(_stop.Token) is { } line)
            {
                var upper = line.ToUpperInvariant();
                if (upper.StartsWith("EHLO", StringComparison.Ordinal))
                {
                    var sb = new StringBuilder("250-sink.test\r\n");
                    if (_certificate is not null && !secured) sb.Append("250-STARTTLS\r\n");
                    sb.Append("250-AUTH PLAIN LOGIN\r\n250 SIZE 10485760\r\n");
                    await writer.WriteAsync(sb.ToString());
                }
                else if (upper.StartsWith("HELO", StringComparison.Ordinal)) await writer.WriteAsync("250 sink.test\r\n");
                else if (upper == "STARTTLS" && _certificate is not null)
                {
                    await writer.WriteAsync("220 Ready to start TLS\r\n");
                    var ssl = new SslStream(stream, false);
                    // the client refuses the self-signed certificate; the handshake fails and the session ends here
                    await ssl.AuthenticateAsServerAsync(_certificate, false, false);
                    stream = ssl;
                    (reader, writer) = Wrap(stream);
                    secured = true;
                }
                else if (upper.StartsWith("AUTH PLAIN", StringComparison.Ordinal))
                {
                    var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    var payload = parts.Length > 2 ? parts[2] : await ChallengeAsync(reader, writer, "334 \r\n");
                    var decoded = Encoding.UTF8.GetString(Convert.FromBase64String(payload ?? string.Empty)).Split('\0');
                    Logins.Enqueue((decoded.ElementAtOrDefault(1) ?? string.Empty, decoded.ElementAtOrDefault(2) ?? string.Empty));
                    await writer.WriteAsync("235 2.7.0 Authentication successful\r\n");
                }
                else if (upper.StartsWith("AUTH LOGIN", StringComparison.Ordinal))
                {
                    var user = await ChallengeAsync(reader, writer, "334 VXNlcm5hbWU6\r\n");
                    var secret = await ChallengeAsync(reader, writer, "334 UGFzc3dvcmQ6\r\n");
                    Logins.Enqueue((B64(user), B64(secret)));
                    await writer.WriteAsync("235 2.7.0 Authentication successful\r\n");
                }
                else if (upper.StartsWith("MAIL FROM:", StringComparison.Ordinal))
                {
                    Interlocked.Increment(ref _mailCommands);
                    from = Address(line);
                    to.Clear();
                    await writer.WriteAsync("250 2.1.0 OK\r\n");
                }
                else if (upper.StartsWith("RCPT TO:", StringComparison.Ordinal))
                {
                    if (RejectRecipients) await writer.WriteAsync("550 5.2.2 Mailbox full\r\n");
                    else
                    {
                        to.Add(Address(line));
                        await writer.WriteAsync("250 2.1.5 OK\r\n");
                    }
                }
                else if (upper == "DATA")
                {
                    await writer.WriteAsync("354 End data with <CR><LF>.<CR><LF>\r\n");
                    var data = new StringBuilder();
                    while (await reader.ReadLineAsync(_stop.Token) is { } d && d != ".") data.Append(d.StartsWith("..", StringComparison.Ordinal) ? d[1..] : d).Append('\n');
                    Messages.Enqueue(new SinkMessage(from, [.. to], data.ToString()));
                    await writer.WriteAsync("250 2.0.0 Queued\r\n");
                }
                else if (upper is "RSET" or "NOOP") await writer.WriteAsync("250 OK\r\n");
                else if (upper == "QUIT")
                {
                    await writer.WriteAsync("221 Bye\r\n");
                    return;
                }
                else await writer.WriteAsync("500 Unknown command\r\n");
            }
        }
        catch (Exception)
        {
            // a client that drops the connection (or refuses our certificate) ends the session
        }
    }

    private static (StreamReader, StreamWriter) Wrap(Stream s) =>
        (new StreamReader(s, Encoding.ASCII, false, 1024, leaveOpen: true), new StreamWriter(s, new UTF8Encoding(false), 1024, leaveOpen: true) { AutoFlush = true, NewLine = "\r\n" });

    private async Task<string?> ChallengeAsync(StreamReader reader, StreamWriter writer, string prompt)
    {
        await writer.WriteAsync(prompt);
        return await reader.ReadLineAsync(_stop.Token);
    }

    private static string B64(string? s) => s is null ? string.Empty : Encoding.UTF8.GetString(Convert.FromBase64String(s));

    private static string Address(string line)
    {
        var start = line.IndexOf('<', StringComparison.Ordinal);
        var end = line.IndexOf('>', StringComparison.Ordinal);
        return start >= 0 && end > start ? line[(start + 1)..end] : line[(line.IndexOf(':', StringComparison.Ordinal) + 1)..].Trim();
    }

    private static X509Certificate2 SelfSigned()
    {
        using var rsa = RSA.Create(2048);
        var req = new CertificateRequest("CN=sink.test", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var cert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddHours(1));
        return X509CertificateLoader.LoadPkcs12(cert.Export(X509ContentType.Pfx), null);
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        _listener.Stop();
        try
        {
            await _loop;
        }
        catch (OperationCanceledException)
        {
        }

        _certificate?.Dispose();
        _stop.Dispose();
    }
}
