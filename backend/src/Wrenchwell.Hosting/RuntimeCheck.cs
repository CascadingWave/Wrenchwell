using Microsoft.Extensions.Logging;

namespace Wrenchwell.Hosting;

/// <summary>Run 7 fix round 3 FR-R7-5: the result of the runtime check (warn only; it never blocks start or readiness).</summary>
public enum RuntimeLevel
{
    Ok,
    Warn,
}

/// <summary>
/// The running .NET runtime against the minimum: <see cref="Status"/> "ok" or "warn" for the API answer; <see cref="ToString"/> names the
/// level (Ok or Warn) and the versions. Never contains anything but version numbers.
/// </summary>
public sealed record RuntimeStatus(RuntimeLevel Level, string Version, string Minimum, string? Message)
{
    public string Status => Level == RuntimeLevel.Ok ? "ok" : "warn";

    public override string ToString() => $"{Level}: runtime {Version}, minimum {Minimum}" + (Message is null ? string.Empty : $" ({Message})");
}

/// <summary>
/// Run 7 fix round 3 FR-R7-5 (ruling 10, FND-R7-0): the installation needs .NET 10.0.15 or newer (CVE-2026-118747, System.Formats.Cbor).
/// The machine's runtime is never changed by the product; the API and the Worker WARN once at startup when the running runtime is older,
/// and GET /api/v1/jobs (the Background jobs page, organization.view) carries the status. /healthz (public) does not disclose it.
/// </summary>
public static class RuntimeCheck
{
    /// <summary>The minimum runtime (release notes, upgrade note 1).</summary>
    public static readonly Version Minimum = new(10, 0, 15);

    public static RuntimeStatus Evaluate(Version running, Version minimum)
    {
        ArgumentNullException.ThrowIfNull(running);
        ArgumentNullException.ThrowIfNull(minimum);
        var ok = Normal(running) >= Normal(minimum);
        return new RuntimeStatus(ok ? RuntimeLevel.Ok : RuntimeLevel.Warn, Text(running), Text(minimum),
            ok ? null : $"Update the .NET runtime to {Text(minimum)} or newer.");
    }

    /// <summary>The running runtime against <see cref="Minimum"/>.</summary>
    public static RuntimeStatus Current() => Evaluate(Environment.Version, Minimum);

    /// <summary>One warning at startup when the runtime is older than the minimum; nothing otherwise (never throws, never blocks).</summary>
    public static void LogAtStartup(ILogger log)
    {
        var s = Current();
        if (s.Level == RuntimeLevel.Warn)
            log.LogWarning("The .NET runtime {RuntimeVersion} is older than the minimum {MinimumRuntime}; update the runtime (release notes, upgrade note 1)", s.Version, s.Minimum);
    }

    private static Version Normal(Version v) => new(v.Major, Math.Max(0, v.Minor), Math.Max(0, v.Build));

    private static string Text(Version v) => $"{v.Major}.{Math.Max(0, v.Minor)}.{Math.Max(0, v.Build)}";
}
