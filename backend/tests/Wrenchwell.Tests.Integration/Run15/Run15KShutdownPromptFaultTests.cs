using System.Collections.Concurrent;
using System.Data.Common;
using System.Net;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Data;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run13b;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13b.HR1;
using static Wrenchwell.Tests.Integration.Run13b.HR2;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run15;

/// <summary>
/// Run 15 K (FX15-6, red first): the advisory shutdown-prompt read on a move into out of service can never abort the status change. The fault
/// is a real database error (division by zero, SQLSTATE 22012) on the prompt's first read (the command tagged ShutdownPromptReads.QueryTag),
/// raised by a command interceptor added to a host derived from the R9 clock host, only for the asset ids the test names. Before the fix the
/// caught error leaves the request's transaction aborted (25P02) and the status change is lost; after it the read runs under a savepoint.
/// The HCF-26 prompt tests (Run13b HealthcareR2PromptTests) are the regression control for the normal path; AC2 repeats it here. Synthetic data.
/// </summary>
public sealed class Run15KShutdownPromptFaultTests(TestDatabase fx)
{
    private const string StatusChanged = "asset.status_changed";

    // ------------------------------------------------------------------------------------------- the faulting host

    private static readonly ConcurrentDictionary<Guid, byte> Faulted = new();
    private static readonly object HostGate = new();
    private static WebApplicationFactory<Program>? _faultHost;

    private sealed class PromptFault : DbCommandInterceptor
    {
        private static void Apply(DbCommand command)
        {
            if (!command.CommandText.Contains(ShutdownPromptReads.QueryTag, StringComparison.Ordinal)) return;
            if (command.Parameters.Cast<DbParameter>().Any(p => p.Value is Guid g && Faulted.ContainsKey(g))) command.CommandText = "SELECT 1/0";
        }

        public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
        {
            Apply(command);
            return result;
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            Apply(command);
            return ValueTask.FromResult(result);
        }
    }

    private static WebApplicationFactory<Program> FaultHost(TestDatabase fx)
    {
        lock (HostGate)
        {
            var parent = Host(fx);
            return _faultHost ??= parent.WithWebHostBuilder(b => b.ConfigureTestServices(s =>
                s.ConfigureDbContext<AppDbContext>(o => o.AddInterceptors(new PromptFault()), ServiceLifetime.Singleton)));
        }
    }

    private static async Task<HttpResponseMessage> OutOfServiceOnAsync(TestDatabase fx, ApiClient c, IW i, Guid asset, string? op = null)
    {
        var breakdown = await fx.ListValueAsync(i.Org, "Out-of-service reason", "breakdown");
        var body = new Dictionary<string, object?>
        {
            ["status"] = "out_of_service", ["reasonValueId"] = breakdown, ["confirmations"] = Array.Empty<string>(), ["rowVersion"] = await R4Assets.RowVersionAsync(c, asset),
        };
        return await R9Calc.OpPostAsync(c, $"{HR1.V1}/assets/{asset}/status", body, op);
    }

    private Task<string> StatusFromNewConnectionAsync(Guid org, Guid asset) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT status FROM app.asset WHERE id = @a", ("a", asset)));

    // ------------------------------------------------------------------------------------------- AC1, AC2

    [Fact] // FX15-6-AC1: a forced database error in the prompt read: 200 without prompts, the asset reads out_of_service from a new connection, one status audit row, no 25P02
    public async Task FX15_6_AC1_GivenFaultedPromptRead_WhenOutOfService_ThenStatusStands()
    {
        var i = await ImpWorldAsync(fx, "k6a1");
        Now = At(6, 15, 8, 2);
        Faulted[i.Sprinkler] = 0;
        try
        {
            var client = i.Admin.Clone(FaultHost(fx));
            var res = await OutOfServiceOnAsync(fx, client, i, i.Sprinkler);
            var text = await res.Content.ReadAsStringAsync();
            Assert.DoesNotContain("25P02", text, StringComparison.Ordinal);
            Assert.True(res.StatusCode == HttpStatusCode.OK, $"the status change succeeds although the prompt read failed: {(int)res.StatusCode} {text}");
            var answer = JsonNode.Parse(text)!;
            Assert.Empty(Prompts(answer)); // the failed read gives no prompt
            Assert.Equal("out_of_service", await StatusFromNewConnectionAsync(i.Org, i.Sprinkler));
            Assert.Equal(1L, await R9Calc.AuditAsync(fx, i.Org, StatusChanged, i.Sprinkler));
        }
        finally
        {
            Faulted.TryRemove(i.Sprinkler, out _);
        }
    }

    [Fact] // FX15-6-AC2 (control): the same move on the fault host for an asset NOT faulted answers the prompt exactly as before (HCF-26); the interceptor is inert for it
    public async Task FX15_6_AC2_GivenNoFault_WhenOutOfService_ThenPromptAsBefore()
    {
        var i = await ImpWorldAsync(fx, "k6a2");
        Now = At(6, 15, 8, 2);
        var client = i.Admin.Clone(FaultHost(fx));
        var answer = await R9Calc.OkAsync(await OutOfServiceOnAsync(fx, client, i, i.Sprinkler), "out of service");
        Assert.True(HasPrompt(answer, i.Sprinkler), "the status answer carries the open_impairment prompt: " + answer.ToJsonString());
        Assert.Equal("out_of_service", await StatusFromNewConnectionAsync(i.Org, i.Sprinkler));
    }

    // ------------------------------------------------------------------------------------------- AC3

    [Fact] // FX15-6-AC3: Bravo's administrator moving Alpha's asset: 404 with the unknown-id body, nothing changes; Alpha's operation id sent twice: the same answer, one status audit row
    public async Task FX15_6_AC3_GivenForeignOrgAndReplay_ThenSame404AndOneRow()
    {
        var i = await ImpWorldAsync(fx, "k6a3");
        var bravo = await BravoWorldAsync(fx, "k6a3");
        Now = At(6, 15, 8, 2);
        var breakdown = await fx.ListValueAsync(i.Org, "Out-of-service reason", "breakdown");
        object Body() => new Dictionary<string, object?> { ["status"] = "out_of_service", ["reasonValueId"] = breakdown, ["confirmations"] = Array.Empty<string>(), ["rowVersion"] = 1 };
        await SameNotFoundAsync(
            () => R9Calc.OpPostAsync(bravo.Dana, $"{HR1.V1}/assets/{Guid.CreateVersion7()}/status", Body()),
            () => R9Calc.OpPostAsync(bravo.Dana, $"{HR1.V1}/assets/{i.Sprinkler}/status", Body()),
            "Bravo moves Alpha's asset");
        Assert.Equal("in_service", await StatusFromNewConnectionAsync(i.Org, i.Sprinkler));
        Assert.Equal(0L, await R9Calc.AuditAsync(fx, i.Org, StatusChanged, i.Sprinkler));

        var op = Guid.NewGuid().ToString();
        var body = new Dictionary<string, object?>
        {
            ["status"] = "out_of_service", ["reasonValueId"] = breakdown, ["confirmations"] = Array.Empty<string>(), ["rowVersion"] = await R4Assets.RowVersionAsync(i.Admin, i.Sprinkler),
        };
        var first = await R9Calc.OpPostAsync(i.Admin, $"{HR1.V1}/assets/{i.Sprinkler}/status", body, op);
        var firstText = await first.Content.ReadAsStringAsync();
        Assert.True(first.StatusCode == HttpStatusCode.OK, $"the first call succeeds: {(int)first.StatusCode} {firstText}");
        var second = await R9Calc.OpPostAsync(i.Admin, $"{HR1.V1}/assets/{i.Sprinkler}/status", body, op);
        var secondText = await second.Content.ReadAsStringAsync();
        Assert.True(second.StatusCode == HttpStatusCode.OK, $"the replay answers the first result: {(int)second.StatusCode} {secondText}");
        Assert.True(second.Headers.Contains("Idempotent-Replayed"), "the second call is the replay");
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(firstText), JsonNode.Parse(secondText)), $"the replay answers the first result: {firstText} || {secondText}");
        Assert.Equal(1L, await R9Calc.AuditAsync(fx, i.Org, StatusChanged, i.Sprinkler));
        Assert.Equal("out_of_service", await StatusFromNewConnectionAsync(i.Org, i.Sprinkler));
    }
}
