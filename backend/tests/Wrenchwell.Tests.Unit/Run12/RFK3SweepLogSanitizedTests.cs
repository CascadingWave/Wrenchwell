using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;
using Wrenchwell.Data;
using Wrenchwell.Modules.Retention;

namespace Wrenchwell.Tests.Unit.Run12;

/// <summary>
/// Run 12 review fix cluster K item 3 (QA29, red first; head 0f57d467): work\fixitems_r5c.txt item 3 (LOW-MEDIUM, CLAUDE.md "never log secrets
/// or PII, including exception messages") under ruling F1035: LockoutSweeps logs the record id, the exception type name and the SqlState only -
/// never the exception object or its message. QA contract (each lives here once; the Developer honours it or raises it):
/// K3a. A record whose work throws a PostgresException (23505, Detail "Key (code)=(QA-SECRET-...)") is logged ONCE at Error with NO exception
///      argument, and neither the rendered message nor any structured value carries the exception message or the Detail text; the rendered
///      message carries the record id, "PostgresException" and "23505". The record answers null (failed, retried next cycle).
/// K3b. (sibling) A non-Postgres exception (InvalidOperationException with a message naming record content): no exception argument, the
///      message is not rendered anywhere, the type name and the record id are.
/// Cross-organization: not applicable (a log line of one record; no organization data is read).
/// Driven through the private InSavepointAsync by reflection as RFG5 G5b (an AppDbContext that never connects, no transaction). If the fix
/// renames it, the Developer points this test at the successor (a disclosed set-up change).
/// CONFLICT (disclosed, not changed): RFG5SweepAndShiftEndTests.G5_GivenRecordWorkThrows_WhenSwept_ThenErrorLoggedWithExceptionObject (ruling
/// F882) asserts the exception object IS logged; F1035 reverses it, so that existing test goes red with the fix - the Orchestrator/Developer
/// retires or amends it under F1035.
/// </summary>
public sealed class RFK3SweepLogSanitizedTests
{
    private static readonly Guid RecordId = Guid.Parse("01a1d6fa-0000-7000-8000-00000000f003");
    private const string Secret = "QA-SECRET-Ana-L118";

    private sealed record Entry(LogLevel Level, string Message, Exception? Exception, IReadOnlyList<KeyValuePair<string, object?>> Values);

    private sealed class CaptureLogger : ILogger<LockoutSweeps>
    {
        public List<Entry> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            var values = state is IEnumerable<KeyValuePair<string, object?>> kv ? kv.ToList() : [];
            Entries.Add(new Entry(logLevel, formatter(state, exception), exception, values));
        }
    }

    private static readonly MethodInfo InSavepoint = typeof(LockoutSweeps).GetMethod("InSavepointAsync", BindingFlags.Instance | BindingFlags.NonPublic)
                                                     ?? throw new InvalidOperationException("K3: LockoutSweeps.InSavepointAsync (or its successor) is the method under test");

    private static async Task<(bool? Result, CaptureLogger Log)> FailOnceAsync(Exception boom)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>().UseNpgsql("Host=127.0.0.1;Port=1;Database=qa_never_connects").Options;
        await using var db = new AppDbContext(options);
        var log = new CaptureLogger();
        var sweeps = new LockoutSweeps(db, null!, null!, null!, null!, log);
        Func<Task<bool>> work = () => throw boom;
        var result = await (Task<bool?>)InSavepoint.Invoke(sweeps, [RecordId, work, CancellationToken.None])!;
        return (result, log);
    }

    private static void NoContent(Entry e, params string[] forbidden)
    {
        Assert.Null(e.Exception);
        foreach (var f in forbidden)
        {
            Assert.DoesNotContain(f, e.Message, StringComparison.Ordinal);
            foreach (var v in e.Values) Assert.DoesNotContain(f, v.Value?.ToString() ?? string.Empty, StringComparison.Ordinal);
        }
    }

    [Fact] // K3a (red): a PostgresException 23505 with record values in Detail -> one Error, no exception object, no message/Detail text; id, type name and SqlState rendered
    public async Task K3_GivenPostgresUniqueViolation_WhenSwept_ThenLogCarriesIdTypeAndSqlStateOnly()
    {
        var boom = new PostgresException($"duplicate key value violates unique constraint \"ux_qa_{Secret}\"", "ERROR", "ERROR", "23505",
            detail: $"Key (code)=({Secret}) already exists.");
        var (result, log) = await FailOnceAsync(boom);
        Assert.Null(result);
        var error = Assert.Single(log.Entries, e => e.Level >= LogLevel.Error);
        NoContent(error, Secret, "already exists", "duplicate key");
        Assert.Contains(RecordId.ToString(), error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(nameof(PostgresException), error.Message, StringComparison.Ordinal);
        Assert.Contains("23505", error.Message, StringComparison.Ordinal);
    }

    [Fact] // K3b sibling (red): a non-Postgres exception -> no exception object, its message nowhere; id and type name rendered
    public async Task K3_Sibling_GivenOtherException_WhenSwept_ThenNoExceptionObjectNorMessage()
    {
        var boom = new InvalidOperationException($"QA boom: {Secret} at Press 4");
        var (result, log) = await FailOnceAsync(boom);
        Assert.Null(result);
        var error = Assert.Single(log.Entries, e => e.Level >= LogLevel.Error);
        NoContent(error, Secret, "QA boom");
        Assert.Contains(RecordId.ToString(), error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(nameof(InvalidOperationException), error.Message, StringComparison.Ordinal);
    }
}
