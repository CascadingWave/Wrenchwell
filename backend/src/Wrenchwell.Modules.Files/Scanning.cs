using Wrenchwell.Modules.Files.Contracts;

namespace Wrenchwell.Modules.Files;

/// <summary>The default (F26): no scanner is wired, so anonymous files are refused (fail closed). Never scans anything.</summary>
public sealed class NoScannerConfigured : IMalwareScanner
{
    public bool IsConfigured => false;

    public Task<ScanVerdict> ScanAsync(byte[] content, string contentType, CancellationToken ct = default) =>
        throw new InvalidOperationException("No malware scanner is configured; anonymous files are not accepted.");
}

/// <summary>
/// Test and development only (Files:AnonymousScanner=hold; never a deploy default): accepts every file and holds it as
/// pending, so staff can neither view nor download it. Lets the held path be exercised without a real scanner.
/// </summary>
public sealed class HoldingScanner : IMalwareScanner
{
    public const string Setting = "Files:AnonymousScanner";
    public const string HoldValue = "hold";

    public bool IsConfigured => true;

    public Task<ScanVerdict> ScanAsync(byte[] content, string contentType, CancellationToken ct = default) => Task.FromResult(ScanVerdict.Pending);
}
