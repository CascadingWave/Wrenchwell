namespace Wrenchwell.Api.Endpoints;

/// <summary>C-16 (D8): request bodies that carry a one-time link token, so the token never sits in a URL path or query.</summary>
public sealed record LinkTokenBody(string? Token) { public override string ToString() => "LinkTokenBody { [redacted] }"; /* Run 16 R3 (FX16-7): a credential member is never printed */ }

/// <summary>Accept an invitation: the token plus the fields of the path form.</summary>
public sealed record AcceptInvitationBody(string? Token, string? Password, string? FullName = null)
{
    /// <summary>Never printed: a record's generated ToString would include the secret members (Run 7 CO-R7-15 I-3).</summary>
    public override string ToString() => nameof(AcceptInvitationBody);
}

/// <summary>Complete a password reset.</summary>
public sealed record PasswordResetTokenBody(string? Token, string? Password)
{
    /// <summary>Never printed: a record's generated ToString would include the secret members (Run 7 CO-R7-15 I-3).</summary>
    public override string ToString() => nameof(PasswordResetTokenBody);
}

/// <summary>Operator first password from the setup link.</summary>
public sealed record OperatorSetupBody(string? Token, string? Password)
{
    /// <summary>Never printed: a record's generated ToString would include the secret members (Run 7 CO-R7-15 I-3).</summary>
    public override string ToString() => nameof(OperatorSetupBody);
}

/// <summary>
/// C-16: the path-token endpoints stay for one release so links already emailed keep working. Every answer carries
/// <c>Deprecation: @&lt;unix seconds&gt;</c> (RFC 9745: a structured-field Date, the instant the routes became deprecated; Run 7 CO-R7-17,
/// was the literal <c>true</c>), and a warning naming the route template (never the token) is logged. No Sunset header (no date decided).
/// </summary>
public static class LinkTokenDeprecation
{
    /// <summary>
    /// The C-16 deprecation instant: the Run 2 release (merged to main 2026-11-02), taken as the start of that day in UTC. Confirmed by
    /// Scott (Run 7 fix round 3, FR-R7-4 b; K365); the one place the value lives.
    /// </summary>
    public static readonly DateTimeOffset DeprecatedSince = new(2026, 11, 2, 0, 0, 0, TimeSpan.Zero);

    private static readonly string HeaderValue = "@" + DeprecatedSince.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture);

    public static void Mark(HttpContext http)
    {
        http.Response.Headers["Deprecation"] = HeaderValue;
        http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(LinkTokenDeprecation))
            .LogWarning("Deprecated link-token route used: {Method} {Route}", http.Request.Method, Infrastructure.ProblemMiddleware.RouteOf(http));
    }
}
