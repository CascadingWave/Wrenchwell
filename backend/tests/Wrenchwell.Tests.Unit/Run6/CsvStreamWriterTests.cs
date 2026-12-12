using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Tests.Unit.Run6;

/// <summary>
/// Run 6 R3a (QA, red first): the streaming CSV writer (CO-R6-6-AC1, RPT-23 test notes; r3_contract.md section 1). The writer does not exist
/// yet, so it is reached by reflection BY NAME (this file compiles before the round): a class CsvStreamWriter in Wrenchwell.SharedKernel (or,
/// per the digest R3.6, Wrenchwell.Modules.Reporting) with WriteAsync(Stream, IReadOnlyList&lt;string&gt;, IAsyncEnumerable&lt;IReadOnlyList&lt;object?&gt;&gt;,
/// CancellationToken) returning Task or ValueTask (static, or an instance made with a parameterless constructor).
/// Proved here: the bytes equal CsvText.Write for the same rows (BOM once, CRLF, RFC 4180 quoting, neutralisation, header neutralised, typed
/// numbers); the first bytes reach the stream before the last row is pulled (a counting enumerable); a cancelled token stops the pulling.
/// </summary>
public sealed class CsvStreamWriterTests
{
    private static MethodInfo? FindWriteAsync(out Type? type)
    {
        type = null;
        var candidates = new List<Assembly> { typeof(CsvText).Assembly };
        try
        {
            candidates.Add(Assembly.Load("Wrenchwell.Modules.Reporting"));
        }
        catch (FileNotFoundException)
        {
        }

        foreach (var asm in candidates)
        {
            Type[] types;
            try
            {
                types = asm.GetTypes();
            }
            catch (ReflectionTypeLoadException e)
            {
                types = [.. e.Types.Where(t => t is not null).Cast<Type>()];
            }

            var t = types.FirstOrDefault(x => x.Name == "CsvStreamWriter");
            if (t is null) continue;
            type = t;
            return t.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.Instance).FirstOrDefault(m =>
            {
                if (m.Name != "WriteAsync") return false;
                var p = m.GetParameters();
                return p.Length == 4 && typeof(Stream).IsAssignableFrom(p[0].ParameterType) && p[1].ParameterType.IsAssignableFrom(typeof(string[]))
                       && p[2].ParameterType == typeof(IAsyncEnumerable<IReadOnlyList<object?>>) && p[3].ParameterType == typeof(CancellationToken);
            });
        }

        return null;
    }

    /// <summary>Calls CsvStreamWriter.WriteAsync(stream, header, rows, ct).</summary>
    private static async Task WriteAsync(Stream stream, IReadOnlyList<string> header, IAsyncEnumerable<IReadOnlyList<object?>> rows, CancellationToken ct)
    {
        var m = FindWriteAsync(out var type);
        Assert.True(type is not null, "CsvStreamWriter exists (SharedKernel, next to CsvText; CO-R6-6 required behaviour 1)");
        Assert.True(m is not null, "CsvStreamWriter.WriteAsync(Stream, IReadOnlyList<string>, IAsyncEnumerable<IReadOnlyList<object?>>, CancellationToken)");
        var target = m!.IsStatic ? null : Activator.CreateInstance(type!);
        object? result;
        try
        {
            result = m.Invoke(target, [stream, header.ToArray(), rows, ct]);
        }
        catch (TargetInvocationException e) when (e.InnerException is not null)
        {
            throw e.InnerException;
        }

        switch (result)
        {
            case Task t:
                await t;
                break;
            case ValueTask vt:
                await vt;
                break;
            default:
                Assert.Fail("WriteAsync returns Task or ValueTask");
                break;
        }
    }

    /// <summary>An async enumerable over <paramref name="rows"/> that counts the rows pulled and calls <paramref name="onPull"/> on each.</summary>
    private sealed class Counting(IReadOnlyList<IReadOnlyList<object?>> rows, Action<int>? onPull = null) : IAsyncEnumerable<IReadOnlyList<object?>>
    {
        public int Pulled { get; private set; }

        public async IAsyncEnumerator<IReadOnlyList<object?>> GetAsyncEnumerator(CancellationToken cancellationToken = default)
        {
            foreach (var r in rows)
            {
                await Task.Yield();
                Pulled++;
                onPull?.Invoke(Pulled);
                yield return r;
            }
        }
    }

    /// <summary>A forward-only stream (like a response body): records how many rows had been pulled when the first byte arrived.</summary>
    private sealed class Probe(Func<int> pulled) : Stream
    {
        private readonly MemoryStream _inner = new();

        public int? PulledAtFirstByte { get; private set; }

        public int Flushes { get; private set; }

        public byte[] Bytes => _inner.ToArray();

        public override bool CanRead => false;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => throw new NotSupportedException("a response body has no length");

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush() => Flushes++;

        public override Task FlushAsync(CancellationToken cancellationToken)
        {
            Flushes++;
            return Task.CompletedTask;
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count)
        {
            if (count > 0) PulledAtFirstByte ??= pulled();
            _inner.Write(buffer, offset, count);
        }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            if (buffer.Length > 0) PulledAtFirstByte ??= pulled();
            _inner.Write(buffer);
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Write(buffer.Span);
            return ValueTask.CompletedTask;
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            Write(buffer, offset, count);
            return Task.CompletedTask;
        }
    }

    private static readonly string[] Header = ["Recorded at (UTC)", "Part number", "=Danger", "Quantity", "Cost", "On", "Due"];

    /// <summary><paramref name="n"/> synthetic ledger-like rows mixing triggers, quoting cases, nulls and typed cells.</summary>
    private static List<IReadOnlyList<object?>> Rows(int n)
    {
        string[] texts = ["=1+1", "plain, with comma", "say \"hi\"", "two\nlines", " edge ", "-5", "@cmd", "\n=1+1", " =cmd", "＝1", "'=A1", "a=b", "BRG-6204", ""];
        var rows = new List<IReadOnlyList<object?>>(n);
        var t0 = new DateTimeOffset(2026, 11, 9, 8, 0, 0, TimeSpan.Zero);
        for (var i = 0; i < n; i++)
        {
            rows.Add([t0.AddMinutes(i), $"P-{i:D5}", texts[i % texts.Length], -5m + i, i % 3 == 0 ? null : 12.3456m, i % 2 == 0, new DateOnly(2026, 11, 1 + (i % 28))]);
        }

        return rows;
    }

    private static async Task<byte[]> StreamBytesAsync(IReadOnlyList<string> header, IReadOnlyList<IReadOnlyList<object?>> rows)
    {
        var counting = new Counting(rows);
        var probe = new Probe(() => counting.Pulled);
        await WriteAsync(probe, header, counting, CancellationToken.None);
        return probe.Bytes;
    }

    [Theory] // CO-R6-6-AC1 / RPT-23 test notes: WriteAsync bytes equal CsvText.Write bytes for the same rows (golden; header-only, one row, across batches)
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(1201)]
    [InlineData(2000)]
    public async Task CO_R6_6_AC1_GivenSameRows_WhenStreamed_ThenBytesEqualBufferedWriter(int n)
    {
        var rows = Rows(n);
        var golden = CsvText.Write(Header, rows);

        var streamed = await StreamBytesAsync(Header, rows);

        Assert.True(golden.AsSpan().SequenceEqual(streamed), $"streamed bytes ({streamed.Length}) equal CsvText.Write ({golden.Length}) for {n} rows");
    }

    [Fact] // CO-R6-6-AC1: one BOM, CRLF line ends, header neutralised, numbers typed (never neutralised), the widened triggers neutralised
    public async Task CO_R6_6_AC1_GivenEdgeCells_WhenStreamed_ThenBomOnceCrlfNeutralisedAndTyped()
    {
        IReadOnlyList<IReadOnlyList<object?>> rows = [["\n=1+1", -5m, " =cmd"], ["＠SUM", 1234.5m, "plain"]];

        var bytes = await StreamBytesAsync(["=x", "Qty", "Note"], rows);

        Assert.True(bytes.Length > 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF, "UTF-8 byte-order mark");
        Assert.False(bytes.Length > 6 && bytes[3] == 0xEF && bytes[4] == 0xBB && bytes[5] == 0xBF, "only one byte-order mark");
        var text = new UTF8Encoding(false).GetString(bytes, 3, bytes.Length - 3);
        Assert.Equal("'=x,Qty,Note\r\n\"'\n=1+1\",-5,' =cmd\r\n'＠SUM,1234.5,plain\r\n", text);
    }

    [Fact] // CO-R6-6-AC1: the first batch reaches the stream before the last row is enumerated (fewer than all rows pulled at the first byte)
    public async Task CO_R6_6_AC1_GivenTwoThousandRows_WhenStreamed_ThenFirstBytesBeforeLastRowPulled()
    {
        var rows = Rows(2000);
        var counting = new Counting(rows);
        var probe = new Probe(() => counting.Pulled);

        await WriteAsync(probe, Header, counting, CancellationToken.None);

        Assert.Equal(2000, counting.Pulled);
        Assert.True(probe.PulledAtFirstByte is { } p && p < 2000, $"the first bytes were written when {probe.PulledAtFirstByte} of 2000 rows had been pulled (streamed in batches)");
        Assert.True(probe.Flushes >= 1, "the writer flushes per batch");
    }

    [Fact] // CO-R6-6 / RPT-23-AC7 (abort): a cancelled token stops the pulling and surfaces as a cancellation (never a complete-looking file)
    public async Task CO_R6_6_AC5_GivenCancelledMidway_WhenStreaming_ThenPullingStopsAndCancels()
    {
        using var cts = new CancellationTokenSource();
        var rows = Rows(5000);
        var counting = new Counting(rows, pulled =>
        {
            if (pulled == 10) cts.Cancel();
        });
        var probe = new Probe(() => counting.Pulled);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => WriteAsync(probe, Header, counting, cts.Token));

        Assert.True(counting.Pulled < 5000, $"pulling stopped after the cancellation ({counting.Pulled} of 5000 rows pulled)");
    }

    [Fact] // CO-R6-6 required behaviour 1: a source that throws mid-stream surfaces the error (the endpoint aborts the connection), no swallowed short file
    public async Task CO_R6_6_AC5_GivenSourceErrorAtRow500_WhenStreaming_ThenErrorSurfaces()
    {
        var probe = new Probe(() => 0);

        await Assert.ThrowsAsync<InvalidOperationException>(() => WriteAsync(probe, Header, Failing(500), CancellationToken.None));

        static async IAsyncEnumerable<IReadOnlyList<object?>> Failing(int at, [EnumeratorCancellation] CancellationToken ct = default)
        {
            for (var i = 1; ; i++)
            {
                await Task.Yield();
                if (i == at) throw new InvalidOperationException("forced error at row 500 (QA)");
                yield return [i, "row"];
            }
        }
    }

    [Fact] // CO-R6-6 structural intent: the writer re-uses CsvText's cell code (single-sourced): every cell kind writes exactly as CsvText.Cell
    public async Task CO_R6_6_AC1_GivenEveryCellKind_WhenStreamed_ThenEachCellAsCsvTextCell()
    {
        object?[] cells = [null, "=1+1", true, 1.5m, 7, 9L, 2.25d, new DateOnly(2026, 11, 4), new DateTimeOffset(2026, 11, 4, 13, 5, 0, TimeSpan.FromHours(-6)), Guid.Parse("018f2a1e-0000-7000-8000-000000000001")];
        var expected = string.Join(",", cells.Select(CsvText.Cell)) + "\r\n";

        var bytes = await StreamBytesAsync(["h"], [cells]);

        Assert.Equal("h\r\n" + expected, new UTF8Encoding(false).GetString(bytes, 3, bytes.Length - 3));
    }
}
