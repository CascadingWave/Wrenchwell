using System.Globalization;
using Microsoft.Extensions.Configuration;
using Wrenchwell.Modules.Platform.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Platform;

/// <summary>Run 9 R7 (PEN-51, D23): the "none" time source (the default): no reading; the check compares the host and the database only.</summary>
public sealed class NullTimeSourceProvider : ITimeSourceProvider
{
    public const string Code = "none";

    public string Name => Code;

    public Task<DateTimeOffset> ReadAsync(CancellationToken ct = default) => throw new InvalidOperationException("No time source is configured.");
}

/// <summary>
/// Run 9 R7 (PEN-51-AC3, T6): the "fake" time source for tests and demonstrations: the host clock (IClock) plus Clock:Fake:OffsetMs, failing
/// while Clock:Fake:Throw is true; both are read from the configuration at every reading. It opens no connection of any kind.
/// </summary>
public sealed class FakeTimeSourceProvider(IClock clock, IConfiguration cfg) : ITimeSourceProvider
{
    public const string Code = "fake";
    public const string OffsetKey = "Clock:Fake:OffsetMs";
    public const string ThrowKey = "Clock:Fake:Throw";

    public string Name => Code;

    public Task<DateTimeOffset> ReadAsync(CancellationToken ct = default)
    {
        if (string.Equals(cfg[ThrowKey], "true", StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("The fake time source is set to fail.");
        var offset = long.TryParse(cfg[OffsetKey], NumberStyles.Integer, CultureInfo.InvariantCulture, out var ms) ? ms : 0;
        return Task.FromResult(clock.UtcNow.AddMilliseconds(offset));
    }
}
