using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Modules.Retention;
using Wrenchwell.Modules.Retention.Contracts;

namespace Wrenchwell.Tests.Unit.Run12;

/// <summary>
/// Run 12 review fix cluster G item 5, unit half (QA25, red first; head 9ffcec86): work\fixitems_r5.txt item 5 (LOW Plausible) under ruling F882.
/// QA contract (each lives here once; the Developer honours it or raises it):
/// G5b. LockoutSweeps (one record's work in its own savepoint): a failed record is logged at Error WITH the exception object (the ILogger
///      exception argument is the thrown exception, so its type and message reach the structured log), and the message template carries no
///      record content (the exception's message is not interpolated into the template); the record answers null (failed, retried next cycle).
///      Driven through the private InSavepointAsync (reflection; no transaction: an AppDbContext that never connects). If the fix renames it,
///      the Developer points this test at the successor (a disclosed set-up change).
///      Run 12 Gate 4 (disclosed amendment, F1038): the "WITH the exception object" half is superseded by ruling F1035 (record id, exception
///      type name and SqlState only, never the exception object or message); G5b now pins the sanitized line. The template half is unchanged.
/// G5c. LockoutShiftRules.ShiftEndUtc resolves an AMBIGUOUS fall-back end time deliberately to the EARLIER instant of the pair (an open-lockout
///      alert must never come late): America/Chicago on 2027-11-07 (fall back 02:00 CDT -> 01:00 CST) with a period ending 01:30 -> 06:30Z (CDT,
///      -05:00), not 07:30Z (today: GetUtcOffset answers the standard offset). Siblings (guards): 01:30 the day before (CDT) = 06:30Z and the
///      day after (CST) = 07:30Z; 14:30 on 2027-11-07 (unambiguous, CST) = 20:30Z; the spring-forward gap (2027-03-14 02:30 does not exist) reads
///      one hour later = 08:30Z (03:30 CDT). Cross-organization: not applicable (pure rules; no organization data).
/// G5a (docs) is structural: Wrenchwell.Tests.Structural Run12RoundR6GTests.
/// </summary>
public sealed class RFG5SweepAndShiftEndTests
{
    private const string Chicago = "America/Chicago";

    private static DateTimeOffset Z(int y, int m, int d, int h, int min) => new(y, m, d, h, min, 0, TimeSpan.Zero);

    private static IReadOnlyList<SitePeriod> EndsAt(int h, int min, int startH = 0) => [new(new TimeOnly(startH, 0), new TimeOnly(h, min))];

    // ================================================================================= G5c ShiftEndUtc at the fall-back hour

    [Fact] // G5c (red): 2027-11-07 Chicago, a period ending 01:30 (ambiguous: CDT or CST) -> the earlier instant 06:30Z (today 07:30Z)
    public void G5_GivenAmbiguousFallBackEnd_WhenShiftEndComputed_ThenEarlierInstant() =>
        Assert.Equal(Z(2027, 11, 7, 6, 30), LockoutShiftRules.ShiftEndUtc(new DateOnly(2027, 11, 7), EndsAt(1, 30), Chicago));

    [Theory] // G5c siblings (guards): unambiguous ends around the change and the spring-forward gap
    [InlineData(2027, 11, 6, 1, 30, 0, 6, 30)]   // the day before, CDT
    [InlineData(2027, 11, 8, 1, 30, 0, 7, 30)]   // the day after, CST
    [InlineData(2027, 11, 7, 14, 30, 6, 20, 30)] // the change day, afternoon, CST
    [InlineData(2027, 3, 14, 2, 30, 0, 8, 30)]   // spring forward: 02:30 does not exist, read as 03:30 CDT
    public void G5_Sibling_GivenUnambiguousOrGapEnd_WhenShiftEndComputed_ThenAsBefore(int y, int m, int d, int h, int min, int startH, int zh, int zmin) =>
        Assert.Equal(Z(y, m, d, zh, zmin), LockoutShiftRules.ShiftEndUtc(new DateOnly(y, m, d), EndsAt(h, min, startH), Chicago));

    // ================================================================================= G5b the sweep logs the exception object

    private sealed record Entry(LogLevel Level, string Message, string? Template, Exception? Exception);

    private sealed class CaptureLogger : ILogger<LockoutSweeps>
    {
        public List<Entry> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            var template = state is IEnumerable<KeyValuePair<string, object?>> kv ? kv.FirstOrDefault(p => p.Key == "{OriginalFormat}").Value as string : null;
            Entries.Add(new Entry(logLevel, formatter(state, exception), template, exception));
        }
    }

    private static readonly MethodInfo InSavepoint = typeof(LockoutSweeps).GetMethod("InSavepointAsync", BindingFlags.Instance | BindingFlags.NonPublic)
                                                     ?? throw new InvalidOperationException("G5b: LockoutSweeps.InSavepointAsync (or its successor) is the method under test");

    private static async Task<(bool? Result, CaptureLogger Log)> FailOnceAsync(Exception boom)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>().UseNpgsql("Host=127.0.0.1;Port=1;Database=qa_never_connects").Options;
        await using var db = new AppDbContext(options);
        var log = new CaptureLogger();
        var sweeps = new LockoutSweeps(db, null!, null!, null!, null!, log);
        Func<Task<bool>> work = () => throw boom;
        var result = await (Task<bool?>)InSavepoint.Invoke(sweeps, [Guid.Parse("01a1d6fa-0000-7000-8000-00000000f001"), work, CancellationToken.None])!;
        return (result, log);
    }

    // Run 12 Gate 4 (disclosed amendment, F1038): ruling F1035 supersedes the logging half of F882 - the sweep logs the record id, the exception
    // type name and the SqlState only, never the exception object; this test now pins that sanitized line (renamed from
    // G5_GivenRecordWorkThrows_WhenSwept_ThenErrorLoggedWithExceptionObject). The null result and the single Error entry are kept.
    [Fact] // G5b (F1038): a record whose work throws -> null, one Error entry WITHOUT the exception object, naming the record id and the exception type
    public async Task G5_GivenRecordWorkThrows_WhenSwept_ThenErrorLoggedSanitizedWithoutExceptionObject()
    {
        var boom = new InvalidOperationException("QA boom: Ana's device L-118 at Press 4");
        var (result, log) = await FailOnceAsync(boom);
        Assert.Null(result);
        var error = Assert.Single(log.Entries, e => e.Level >= LogLevel.Error);
        Assert.Null(error.Exception);
        Assert.Contains("01a1d6fa-0000-7000-8000-00000000f001", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(nameof(InvalidOperationException), error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("QA boom", error.Message, StringComparison.Ordinal);
    }

    [Fact] // G5b (guard): the message template carries no record content - the exception's message is not interpolated into it
    public async Task G5_Sibling_GivenRecordWorkThrows_WhenSwept_ThenTemplateCarriesNoRecordContent()
    {
        var boom = new InvalidOperationException("QA boom: Ana's device L-118 at Press 4");
        var (_, log) = await FailOnceAsync(boom);
        var error = Assert.Single(log.Entries, e => e.Level >= LogLevel.Error);
        Assert.NotNull(error.Template);
        Assert.DoesNotContain("L-118", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Ana's", error.Template!, StringComparison.Ordinal);
    }
}
