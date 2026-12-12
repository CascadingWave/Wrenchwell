using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Wrenchwell.Hosting;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 review fix clusters G and H (QA25): helpers of the RFG*/RFH* classes. <see cref="Services"/> is a job-side service provider like
/// R9Clk.JobServices (AddWrenchwell, the R9Clk clock) whose logging goes to <see cref="Logs"/>, so a test can read what a service logged.
/// <see cref="CountCommandsAsync"/> counts the SQL commands one AppDbContext sends while a piece of work runs (EF Core's DiagnosticListener,
/// filtered on that context instance, so parallel tests do not mix).
/// </summary>
public static class R12Rfgh
{
    public sealed record LogEntry(string Category, LogLevel Level, string Message, string? Template, Exception? Exception);

    /// <summary>Every log entry written through <see cref="Services"/> since the process started.</summary>
    public static ConcurrentQueue<LogEntry> Logs { get; } = new();

    private sealed class NowClock : IClock
    {
        public DateTimeOffset UtcNow => R9Clk.Now;
    }

    private sealed class CaptureProvider : ILoggerProvider
    {
        public ILogger CreateLogger(string categoryName) => new Capture(categoryName);

        public void Dispose()
        {
        }
    }

    private sealed class Capture(string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel)) return;
            var template = state is IEnumerable<KeyValuePair<string, object?>> kv ? kv.FirstOrDefault(p => p.Key == "{OriginalFormat}").Value as string : null;
            Logs.Enqueue(new LogEntry(category, logLevel, formatter(state, exception), template, exception));
        }
    }

    private static readonly object Gate = new();
    private static ServiceProvider? _services;

    public static ServiceProvider Services
    {
        get
        {
            lock (Gate)
            {
                if (_services is not null) return _services;
                var services = new ServiceCollection();
                services.AddLogging(b => b.AddProvider(new CaptureProvider()).SetMinimumLevel(LogLevel.Information));
                var problems = services.AddWrenchwell(TestEnvironment.Configuration(), "wrenchwell-tests-run12-rfgh");
                if (problems.Count > 0) throw new InvalidOperationException("Missing settings: " + string.Join(", ", problems));
                services.AddSingleton<IClock>(new NowClock());
                _services = services.BuildServiceProvider();
                return _services;
            }
        }
    }

    /// <summary>
    /// Runs <paramref name="work"/> in a unit of work of <paramref name="org"/> on <see cref="Services"/> as <paramref name="kind"/>
    /// (actor <paramref name="actorId"/>, source <paramref name="source"/>); returns the exception thrown (unwrapped), or null.
    /// </summary>
    public static async Task<Exception?> AsAsync(Guid org, ActorKind kind, Guid actorId, string source, Func<IServiceProvider, Task> work)
    {
        var ex = await Record.ExceptionAsync(() => Services.GetRequiredService<IUnitOfWork>().RunAsync(org, async sp =>
        {
            var actor = sp.GetRequiredService<ActorContext>();
            actor.ActorKind = kind;
            actor.ActorId = actorId;
            actor.ActorName = "QA " + kind;
            actor.Source = source;
            await work(sp);
            return 0;
        }));
        return ex is System.Reflection.TargetInvocationException t ? t.InnerException : ex;
    }

    /// <summary>The service <typeparamref name="T"/> of the unit (registered, else created with its dependencies).</summary>
    public static T Service<T>(IServiceProvider sp) where T : class => sp.GetService<T>() ?? ActivatorUtilities.CreateInstance<T>(sp);

    /// <summary>The number of SQL commands <paramref name="context"/> executes while <paramref name="work"/> runs whose text contains <paramref name="marker"/>.</summary>
    public static async Task<int> CountCommandsAsync(object context, string marker, Func<Task> work)
    {
        var count = 0;
        using var observer = new ListenerObserver(context, marker, () => Interlocked.Increment(ref count));
        using (DiagnosticListener.AllListeners.Subscribe(observer)) await work();
        return count;
    }

    private sealed class ListenerObserver(object context, string marker, Action hit) : IObserver<DiagnosticListener>, IDisposable
    {
        private readonly List<IDisposable> _subs = [];

        public void Dispose()
        {
            lock (_subs)
            {
                foreach (var s in _subs) s.Dispose();
                _subs.Clear();
            }
        }

        public void OnCompleted()
        {
        }

        public void OnError(Exception error)
        {
        }

        public void OnNext(DiagnosticListener value)
        {
            if (value.Name != "Microsoft.EntityFrameworkCore") return;
            lock (_subs) _subs.Add(value.Subscribe(new EventObserver(context, marker, hit)));
        }
    }

    private sealed class EventObserver(object context, string marker, Action hit) : IObserver<KeyValuePair<string, object?>>
    {
        public void OnCompleted()
        {
        }

        public void OnError(Exception error)
        {
        }

        public void OnNext(KeyValuePair<string, object?> value)
        {
            if (value.Key != "Microsoft.EntityFrameworkCore.Database.Command.CommandExecuting") return;
            if (value.Value is Microsoft.EntityFrameworkCore.Diagnostics.CommandEventData d && ReferenceEquals(d.Context, context)
                && d.Command.CommandText.Contains(marker, StringComparison.OrdinalIgnoreCase)) hit();
        }
    }
}
