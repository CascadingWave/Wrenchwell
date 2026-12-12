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

namespace Wrenchwell.Tests.Integration.Run16;

/// <summary>
/// Run 16 R5, FX16-33 (F1717; spec R5 4.3): the advisory shutdown-prompt read at a work order START runs under a savepoint
/// (TrackerSnapshot.InObserverSavepointAsync or the AssetService.Status savepoint pattern), so a database error in it never aborts the start's
/// transaction: 200, status in_progress, one start status event and one workorders.workorder.started audit row committed, no prompts. The fault
/// is the FX15-6 one: a real database error (SELECT 1/0, 22012) on the command tagged ShutdownPromptReads.QueryTag, raised by a command
/// interceptor on a host derived from the R9 clock host, only for the asset ids the test names. World: Run 13b R2 ImpWorldAsync (sprinkler SP-E3
/// of the pack class with pack_config.shutdown_prompt). Red first: AC1 and the faulted replay (today the caught error leaves the transaction
/// aborted, 25P02, and the start is lost); AC2 and the isolation case are pins.
/// </summary>
public sealed class Run16RoundR5ShutdownPromptSavepointTests(TestDatabase fx)
{
    public const string Started = "workorders.workorder.started";

    // ------------------------------------------------------------------------------------------- the faulting host (FX15-6 pattern, own state)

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

    // ------------------------------------------------------------------------------------------- helpers

    private static async Task<int> RvAsync(ApiClient c, Guid wo) => (int)(await R9Calc.OkAsync(await c.GetAsync($"{WorkOrders}/{wo}"), "GET work order"))["rowVersion"]!;

    private static Dictionary<string, object?> Transition(string transition, int rv) => new()
    {
        ["transition"] = transition, ["rowVersion"] = rv, ["reasonId"] = null, ["reasonText"] = null, ["occurredAt"] = null, ["lateReason"] = null,
        ["scheduledStart"] = null, ["gateReason"] = null,
    };

    /// <summary>Approve and acknowledge the safety panel (the HR2.StartOrderAsync steps before the start).</summary>
    private static async Task ReadyAsync(ApiClient c, Guid wo)
    {
        await R9Calc.OkAsync(await MoveAsync(c, wo, "approve"), "approve the order");
        _ = await R9Calc.OpPostAsync(c, $"{WorkOrders}/{wo}/safety-ack", new Dictionary<string, object?> { ["occurredAt"] = null });
    }

    private static async Task<HttpResponseMessage> StartAsync(ApiClient c, Guid wo, string? op = null, int? rv = null) =>
        await R9Calc.OpPostAsync(c, $"{WorkOrders}/{wo}/transitions", Transition("start", rv ?? await RvAsync(c, wo)), op);

    private Task<string> StatusFromNewConnectionAsync(Guid org, Guid wo) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT status FROM app.work_order WHERE id = @w", ("w", wo)));

    private Task<long> StartEventsAsync(Guid org, Guid wo) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.work_order_status_event WHERE work_order_id = @w AND transition = 'start'", ("w", wo));

    // ------------------------------------------------------------------------------------------- AC1, AC2

    [Fact] // FX16-33-AC1 (red first: the start is lost today): the prompt read for SP-E3 is forced to fail: 200, no 25P02, no prompts, the order reads in_progress from a new connection, one start status event, one started audit row
    public async Task FX16_33_AC1_GivenFaultedPromptRead_WhenOrderStarted_ThenStartCommits()
    {
        var i = await ImpWorldAsync(fx, "r16r5sp1");
        var wo = await OrderOnAsync(fx, i, i.Sprinkler, i.Level3);
        Now = At(6, 15, 8, 2);
        var client = i.Admin.Clone(FaultHost(fx));
        await ReadyAsync(client, wo);
        Faulted[i.Sprinkler] = 0;
        try
        {
            var res = await StartAsync(client, wo);
            var text = await res.Content.ReadAsStringAsync();
            Assert.DoesNotContain("25P02", text, StringComparison.Ordinal);
            Assert.True(res.StatusCode == HttpStatusCode.OK, $"the start succeeds although the prompt read failed: {(int)res.StatusCode} {text}");
            var answer = JsonNode.Parse(text)!;
            Assert.Empty(Prompts(answer));
            Assert.Equal("in_progress", R9Calc.S(answer, "status") ?? R9Calc.S(answer["view"], "status"));
            Assert.Equal("in_progress", await StatusFromNewConnectionAsync(i.Org, wo));
            Assert.Equal(1L, await StartEventsAsync(i.Org, wo));
            Assert.Equal(1L, await R9Calc.AuditAsync(fx, i.Org, Started, wo));
        }
        finally
        {
            Faulted.TryRemove(i.Sprinkler, out _);
        }
    }

    [Fact] // FX16-33-AC2 (pin): the same start on the fault host for an asset NOT faulted answers the open_impairment prompt exactly as before (HCF-26-AC1)
    public async Task FX16_33_AC2_GivenNoFault_WhenOrderStarted_ThenPromptAsBefore()
    {
        var i = await ImpWorldAsync(fx, "r16r5sp2");
        var wo = await OrderOnAsync(fx, i, i.Sprinkler, i.Level3);
        Now = At(6, 15, 8, 2);
        var client = i.Admin.Clone(FaultHost(fx));
        await ReadyAsync(client, wo);
        var started = await R9Calc.OkAsync(await StartAsync(client, wo), "start the order");
        Assert.True(HasPrompt(started, i.Sprinkler), "the start answer carries the open_impairment prompt: " + started.ToJsonString());
        Assert.Equal("in_progress", await StatusFromNewConnectionAsync(i.Org, wo));
        Assert.Equal(0L, await ImpairmentsAsync(fx, i.Org)); // a prompt only
    }

    // ------------------------------------------------------------------------------------------- AC3

    [Fact] // FX16-33-AC3 (replay, red first with the fault): the faulted start sent twice with one operation id: the same answer, one start status event, one started row
    public async Task FX16_33_AC3_GivenFaultedStartReplayed_WhenSentTwice_ThenOneStatusEvent()
    {
        var i = await ImpWorldAsync(fx, "r16r5sp3");
        var wo = await OrderOnAsync(fx, i, i.Sprinkler, i.Level3);
        Now = At(6, 15, 8, 2);
        var client = i.Admin.Clone(FaultHost(fx));
        await ReadyAsync(client, wo);
        var rv = await RvAsync(client, wo);
        var op = Guid.NewGuid().ToString();
        Faulted[i.Sprinkler] = 0;
        try
        {
            var first = await StartAsync(client, wo, op, rv);
            var firstText = await first.Content.ReadAsStringAsync();
            Assert.True(first.StatusCode == HttpStatusCode.OK, $"the first start: {(int)first.StatusCode} {firstText}");
            var second = await StartAsync(client, wo, op, rv);
            var secondText = await second.Content.ReadAsStringAsync();
            Assert.True(second.StatusCode == HttpStatusCode.OK, $"the replay answers the first result: {(int)second.StatusCode} {secondText}");
            Assert.True(JsonNode.DeepEquals(JsonNode.Parse(firstText), JsonNode.Parse(secondText)), $"the replay answers the first result: {firstText} || {secondText}");
            Assert.Equal(1L, await StartEventsAsync(i.Org, wo));
            Assert.Equal(1L, await R9Calc.AuditAsync(fx, i.Org, Started, wo));
        }
        finally
        {
            Faulted.TryRemove(i.Sprinkler, out _);
        }
    }

    [Fact] // FX16-33-AC3 (isolation with a control): Bravo's administrator starts Alpha's order id: the unknown-id 404 body, the order stays approved with no start event; control: Alpha starts it (200)
    public async Task FX16_33_AC3_GivenBravoAdministrator_WhenStartingAlphaOrder_Then404AndControl()
    {
        var i = await ImpWorldAsync(fx, "r16r5sp4");
        var bravo = await BravoWorldAsync(fx, "r16r5sp4");
        var wo = await OrderOnAsync(fx, i, i.Sprinkler, i.Level3);
        Now = At(6, 15, 8, 2);
        await ReadyAsync(i.Admin, wo);
        await SameNotFoundAsync(
            () => R9Calc.OpPostAsync(bravo.Dana, $"{WorkOrders}/{Guid.CreateVersion7()}/transitions", Transition("start", 1)),
            () => R9Calc.OpPostAsync(bravo.Dana, $"{WorkOrders}/{wo}/transitions", Transition("start", 1)),
            "Bravo starts Alpha's order");
        Assert.NotEqual("in_progress", await StatusFromNewConnectionAsync(i.Org, wo));
        Assert.Equal(0L, await StartEventsAsync(i.Org, wo));
        await R9Calc.OkAsync(await StartAsync(i.Admin, wo), "control: Alpha starts its order");
        Assert.Equal(1L, await StartEventsAsync(i.Org, wo));
    }
}
