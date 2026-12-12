using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Operations.Contracts;

/// <summary>Limit kinds of platform.tenant_limit (PLT-49). There is no seat or user-count limit (P2, PLT-42 AC3).</summary>
public static class LimitKinds
{
    public const string RequestsPerPeriod = "requests_per_period";
    public const string FileStorageBytes = "file_storage_bytes";
    public const string ConcurrentJobs = "concurrent_jobs";
    public const string ImportRows = "import_rows";

    public static readonly string[] All = [RequestsPerPeriod, FileStorageBytes, ConcurrentJobs, ImportRows];
}

/// <summary>
/// Per-tenant limits and fairness (PLT-49, fn-plt-limits-enforcement). Limit values are data: the organization's own
/// platform.tenant_limit row (set by the operator) or the platform default rule value. Runs in the caller's tenant
/// scope; a refusal names the limit and the current usage and leaves other organizations unaffected.
/// </summary>
public interface ITenantLimits
{
    /// <summary>
    /// Refuses with <see cref="TenantLimitExceededException"/> when adding <paramref name="amount"/> would exceed the
    /// limit. requests_per_period counts the call in the current period; file_storage_bytes compares stored bytes plus
    /// the amount; concurrent_jobs counts queued and running jobs plus the amount; import_rows compares the amount.
    /// </summary>
    Task EnsureWithinAsync(string kind, long amount = 1, CancellationToken ct = default);

    Task<IReadOnlyList<LimitStatus>> StatusAsync(CancellationToken ct = default);
}

public sealed record LimitStatus(string Kind, decimal Limit, string Unit, long Current, string Source);

/// <summary>A per-tenant limit was reached (429 with the limit named, PLT-49 AC1/AC2/AC4).</summary>
public sealed class TenantLimitExceededException(string kind, decimal limit, long current, string message) : DomainException(message)
{
    public string Kind { get; } = kind;
    public decimal Limit { get; } = limit;
    public long Current { get; } = current;
    public override int Status => 429;
    public override string ProblemType => "urn:wrenchwell:problem:tenant-limit";
    public override string Title => "Organization limit reached";
}

/// <summary>A data source could not be read: shown as unavailable, never as an empty list (PLT-06 AC2, UI Standard section 3).</summary>
public sealed class SourceUnavailableException(string what) : DomainException($"{what} could not be read right now. This is not an empty result.")
{
    public override int Status => 503;
    public override string ProblemType => "urn:wrenchwell:problem:unavailable";
    public override string Title => "Unavailable";
}

// ---------- background job monitor (PLT-06) ----------

public sealed record JobRow(Guid Id, string Kind, string KindName, string Status, DateTimeOffset QueuedAt, DateTimeOffset? StartedAt, DateTimeOffset? FinishedAt,
    int Attempts, string? FailureDetail, string? RelatedType, Guid? RelatedId, bool CanRetry, bool CanCancel, bool AlertRaised);

public sealed record JobPage(IReadOnlyList<JobRow> Items, int Total, int PageNumber, int PageSize);

/// <summary>Background job kinds and the names the monitor shows.</summary>
public static class JobKinds
{
    public const string TenantFullExport = "tenant_full_export";
    public const string NightlyRecords = "nightly_records";
    public const string NotificationDelivery = "notification_delivery";

    /// <summary>
    /// Kinds the worker can run again from the same job record (Retry job keeps one outcome record, PLT-06 AC4). R6d: the
    /// nightly records set (seal, verify, retention eligibility) is retryable too; each of its steps is safe to repeat.
    /// </summary>
    public static readonly string[] Retryable = [TenantFullExport, NightlyRecords];

    public static string Name(string kind) => kind switch
    {
        TenantFullExport => "Complete organization export",
        NightlyRecords => "Audit chain verification and retention",
        NotificationDelivery => "Notification delivery",
        "import" => "Import",
        "imports.discard_expired" => "Unfinished import clean-up", // UX1 draft lifetime (a literal: the job class owns the Kind constant)
        _ => kind.Replace('_', ' '),
    };
}

// ---------- about and diagnostic bundle (PLT-05, PLT-42) ----------

/// <summary>
/// Identity of the install shown to every signed-in user. There is deliberately no licence key, expiry or activation
/// field (PLT-42): licence terms are contractual.
/// </summary>
/// <param name="SecretsProtectedAtRest">C-15: the Data Protection key ring is encrypted with the licensee certificate.</param>
/// <param name="StorageProvider">Run 18 R2 (E1b C6, F1967): the active file and backup storage provider (Local, AzureBlob or S3); never an account, container, endpoint or key.</param>
public sealed record AboutView(string ProductVersion, string Build, string LicenseeName, string DeploymentMode, DateTimeOffset? InstalledAt, string ProfileSource, bool SecretsProtectedAtRest = false, string? StorageProvider = null);

public sealed record DiagnosticBundleView(Guid Id, string Reference, DateTimeOffset RequestedAt, string RequestedByName, DateTimeOffset? CompletedAt, int? FileCount, Guid? OutputFileId);
