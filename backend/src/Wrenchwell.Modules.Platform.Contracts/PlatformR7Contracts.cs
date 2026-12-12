namespace Wrenchwell.Modules.Platform.Contracts;

// Run 9 R7 (PEN-50, PEN-51; Addendum D23, DE4; K6 A1, A2; contract R7Support T5, T6, T9): release evidence and server clock health. No
// network egress: the time source seam ships a null and a fake provider only (a real source is configuration only and off).

/// <summary>The R7 platform audit events (three segments; each is backticked in docs/audit/event-catalog.md).</summary>
public static class PlatformR7Events
{
    public const string ReleaseRecorded = "platform.release_record.recorded";
    public const string InstallCheckCompleted = "platform.install_check.completed";
    public const string InstallCheckFailed = "platform.install_check.failed";
    public const string ClockDriftDetected = "platform.clock_check.drift_detected";
    public const string ClockRecovered = "platform.clock_check.recovered";
}

/// <summary>The R7 platform problem codes.</summary>
public static class PlatformR7Codes
{
    public const string ToleranceInvalid = "clock_tolerance_invalid";
    public const string IntervalInvalid = "clock_interval_invalid";
    public const string ProviderUnknown = "clock_provider_unknown";
    public const string RunTooSoon = "run_too_soon";
}

/// <summary>
/// PEN-51 (D23): a source of the current time to compare the host clock with. Implementations never open a network connection; the
/// shipped ones are "none" (no reading) and "fake" (configuration driven, for tests).
/// </summary>
public interface ITimeSourceProvider
{
    /// <summary>The provider's code (clock.provider).</summary>
    string Name { get; }

    /// <summary>The provider's reading of the current instant (throws when the source cannot be read).</summary>
    Task<DateTimeOffset> ReadAsync(CancellationToken ct = default);
}

/// <summary>The newest ops upgrade to a version: its outcome and finish time.</summary>
public sealed record UpgradeFacts(string Outcome, DateTimeOffset? FinishedAt);

/// <summary>PEN-50 (SAF-50c, K6 A2): reads the installation's upgrade log (ww_operator only) through platform.upgrade_facts.</summary>
public interface IUpgradeLogReader
{
    Task<UpgradeFacts?> ForVersionAsync(string version, CancellationToken ct = default);
}
