using Wrenchwell.Modules.Notifications;

namespace Wrenchwell.Tests.Integration.Run16;

/// <summary>
/// Run 16 R3, FX16-7 (F1729; spec R3 4.6; the Run 15 ST-5 pattern): the MailServer record never prints its Secret (the mail account password).
/// ToString (and string interpolation, and a record nesting it) prints every other member and "Secret = [redacted]" when set, "Secret = (none)"
/// when null; equality, hashing, "with" copies and the transport still carry the real secret. Synthetic values only. Red first: AC1 (the
/// compiler-generated ToString prints the secret today); AC2 is a pin. The assembly-wide scan (AC3) is in the structural class Run16RoundR3Tests.
/// </summary>
public sealed class Run16RoundR3MailServerToStringTests
{
    private const string SecretValue = "s3cr3t-test";

    private static MailServer Server(string? secret = SecretValue) =>
        new("smtp.example.test", 587, "starttls", "mailer", secret, "Wrench", "noreply@example.test", 30);

    private sealed record Wrapper(MailServer Server, string Note);

    private sealed class CapturingTransport : IMailTransport
    {
        public MailServer? Seen { get; private set; }

        public Task SendAsync(MailServer server, OutgoingMail mail, CancellationToken ct = default)
        {
            Seen = server;
            return Task.CompletedTask;
        }
    }

    [Fact] // FX16-7-AC1 (red first): ToString and interpolation show host, port and account, never the secret; the secret reads "Secret = [redacted]"
    public void FX16_7_AC1_GivenServerWithSecret_WhenPrinted_ThenSecretRedacted()
    {
        var s = Server();
        foreach (var text in new[] { s.ToString(), $"{s}", new Wrapper(s, "log line").ToString() })
        {
            Assert.DoesNotContain(SecretValue, text, StringComparison.Ordinal);
            Assert.Contains("smtp.example.test", text, StringComparison.Ordinal);
            Assert.Contains("587", text, StringComparison.Ordinal);
            Assert.Contains("mailer", text, StringComparison.Ordinal);
            Assert.Contains("noreply@example.test", text, StringComparison.Ordinal);
            Assert.Contains("Secret = [redacted]", text, StringComparison.Ordinal);
        }
    }

    [Fact] // FX16-7-AC1 (null secret, red first): a server with no account secret prints "Secret = (none)" and never "[redacted]"
    public void FX16_7_AC1_GivenServerWithoutSecret_WhenPrinted_ThenNone()
    {
        var text = Server(null).ToString();
        Assert.Contains("Secret = (none)", text, StringComparison.Ordinal);
        Assert.DoesNotContain("[redacted]", text, StringComparison.Ordinal);
        Assert.Contains("smtp.example.test", text, StringComparison.Ordinal);
    }

    [Fact] // FX16-7-AC2 (control, pin): equality and hashing use the real members (secret included); a "with" copy keeps the secret; the transport receives the real secret
    public async Task FX16_7_AC2_GivenTwoEqualServers_WhenComparedAndSent_ThenEqualAndRealSecret()
    {
        var a = Server();
        var b = Server();
        Assert.Equal(a, b);
        Assert.True(a == b);
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
        Assert.NotEqual(a, Server("other-secret"));
        Assert.Equal(SecretValue, (a with { Port = 465 }).Secret);

        var transport = new CapturingTransport();
        await transport.SendAsync(a, new OutgoingMail("tom@example.test", "Tom", "Test", "Body"));
        Assert.Equal(SecretValue, transport.Seen?.Secret);
    }
}
