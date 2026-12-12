using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run13b;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run9.R9Calc;

namespace Wrenchwell.Tests.Integration.Run15;

/// <summary>
/// Run 15 K (FX15-25, red first): POST /api/v1/calculations/recompute-requests/{id}/requeue (calculations.administer, X-Client-Operation-Id).
/// A Failed request goes back to Pending with attempts 0 and no last error, audited calculations.recompute.requeued in the same unit, and the
/// next job run takes it. Refusals: not Failed 409 not_failed (nothing changes; a second requeue of the now Pending row is the concurrency pin);
/// an unknown or another organization's id the same 404 body; a non-person actor (rule, import, sync, AI, job, API key) 403
/// regulated_action_person_only with one calculations.recompute.action_refused row in its own unit. Replay of the operation id answers the
/// first result with one audit row, also when both arrive at the same instant. Nothing depends on the date the request failed. QA readings:
/// the Failed request is inserted directly (the R1-FIX F2 technique) over a real trigger run, so the job can complete it; the non-person cases
/// are driven at the service (HR2.InvokeServiceAsync, the Run 13b technique) because the API answers a non-person route call before the service.
/// </summary>
public sealed class Run15KRecomputeRequeueTests(TestDatabase fx)
{
    private const string Requeued = "calculations.recompute.requeued";
    private const string Refused = "calculations.recompute.action_refused";
    private const string Requests = "/api/v1/calculations/recompute-requests";

    private static string RequeuePath(Guid id) => $"{Requests}/{id}/requeue";

    private async Task<(Ctx X, Guid Request)> FailedAsync(string key, string state = "failed", int attempts = 5, DateTimeOffset? failedAt = null)
    {
        var x = await CtxAsync(fx, key);
        await SeriesSetAsync(x);
        var run = Id(await SeriesRunAsync(x, "5.000", On(2027, 2, 1)));
        var request = Guid.CreateVersion7();
        var at = failedAt ?? new DateTimeOffset(2027, 3, 1, 12, 0, 0, TimeSpan.Zero);
        await fx.AsAppAsync(x.Org, c => Sql.ExecAsync(c, """
            INSERT INTO app.calc_recompute_request (org_id, id, trigger_run_id, calculation_name, series_key, state, attempts, last_error, created_at, updated_at, created_by, updated_by)
            VALUES (@o, @i, @t, 'running_total', 'unit-12', @st, @n, 'InvalidOperationException', @at, @at, @u, @u)
            """, ("o", x.Org), ("i", request), ("t", run), ("st", state), ("n", attempts), ("at", at), ("u", x.AdminAId)), commit: true);
        return (x, request);
    }

    private Task<string> StateAsync(Guid org, Guid request) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c,
            "SELECT state || '|' || attempts::text || '|' || coalesce(last_error, '') FROM app.calc_recompute_request WHERE id = @i", ("i", request)));

    private Task<long> RequeuedByAsync(Guid org, Guid request, Guid actor) =>
        CountAsync(fx, org, "SELECT count(*) FROM audit.audit_event WHERE action = @a AND entity_id = @e AND actor_id = @u", ("a", Requeued), ("e", request), ("u", actor));

    // ------------------------------------------------------------------------------------------- AC1

    [Fact] // FX15-25-AC1: Avery (administrator) requeues a Failed request at the cap: 200, Pending, attempts 0, no last error, one requeued row with Avery's id; the next job run takes it (done)
    public async Task FX15_25_AC1_GivenFailedRequest_WhenRequeued_ThenPendingAuditedAndJobTakesIt()
    {
        var (x, request) = await FailedAsync("k25a1");
        var answer = await OkAsync(await OpPostAsync(x.AdminA, RequeuePath(request), new { }), "requeue");
        Assert.Equal("pending", S(answer, "state"));
        Assert.Equal(0, (int)answer["attempts"]!);
        Assert.Equal("pending|0|", await StateAsync(x.Org, request));
        Assert.Equal(1L, await RequeuedByAsync(x.Org, request, x.AdminAId));
        var payload = Assert.Single(await AuditPayloadsAsync(fx, x.Org, Requeued, request));
        Assert.Equal(5, (int)JsonNode.Parse(payload)!["attempts_before"]!);

        await RecomputeAsync(x.Org);
        Assert.StartsWith("done|", await StateAsync(x.Org, request), StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------------------------------- AC2

    [Fact] // FX15-25-AC2: a Pending request answers 409 not_failed and nothing changes (no row, same state)
    public async Task FX15_25_AC2_GivenPendingRequest_WhenRequeued_Then409NotFailed()
    {
        var (x, request) = await FailedAsync("k25a2p", state: "pending", attempts: 2);
        await RefusedAsync(await OpPostAsync(x.AdminA, RequeuePath(request), new { }), 409, "not_failed", null, "requeue a pending request");
        Assert.Equal("pending|2|InvalidOperationException", await StateAsync(x.Org, request));
        Assert.Equal(0L, await AuditAsync(fx, x.Org, Requeued, request));
    }

    [Theory] // FX15-25-AC2: a non-person (rule, import, sync, AI, job, API key) requeuing a Failed request: 403 person-only, one action_refused row with its actor kind, no change
    [MemberData(nameof(HR2.NonPersons), MemberType = typeof(HR2))]
    public async Task FX15_25_AC2_GivenNonPerson_WhenRequeued_Then403AuditedNoChange(ActorKind kind, string source, string dbKind)
    {
        var (x, request) = await FailedAsync("k25n" + source[..Math.Min(4, source.Length)]);
        var before = await StateAsync(x.Org, request);
        var actorId = kind == ActorKind.User ? x.AdminAId : Guid.CreateVersion7();
        var ex = await HR2.InvokeServiceAsync(x.Org, kind, actorId, source, "CalcRecomputeRequeueService", ["Requeue"], ids: [request]);
        Assert.True(ex is CodedException { Status: 403, Code: RegulatedActorGuard.Code }, $"{source}: refused 403 {RegulatedActorGuard.Code}: {R12Rec.Show(ex)}");
        Assert.Equal(1L, await CountAsync(fx, x.Org, "SELECT count(*) FROM audit.audit_event WHERE action = @a AND entity_id = @e AND actor_kind = @k",
            ("a", Refused), ("e", request), ("k", dbKind)));
        Assert.Equal(before, await StateAsync(x.Org, request));
        Assert.Equal(0L, await AuditAsync(fx, x.Org, Requeued, request));
    }

    // ------------------------------------------------------------------------------------------- AC3

    [Fact] // FX15-25-AC3: Nadia (Bravo's administrator) requeuing Alpha's Failed request: 404 with the unknown-id body, nothing changes; control: Avery's call succeeds
    public async Task FX15_25_AC3_GivenForeignOrg_WhenRequeued_ThenSame404AndControlSucceeds()
    {
        var (x, request) = await FailedAsync("k25a3");
        var bravo = await CtxAsync(fx, "k25a3b");
        await HR1.SameNotFoundAsync(() => OpPostAsync(bravo.AdminA, RequeuePath(Guid.CreateVersion7()), new { }),
            () => OpPostAsync(bravo.AdminA, RequeuePath(request), new { }), "Bravo requeues Alpha's request");
        Assert.Equal("failed|5|InvalidOperationException", await StateAsync(x.Org, request));
        Assert.Equal(0L, await AuditAsync(fx, x.Org, Requeued, request));
        await OkAsync(await OpPostAsync(x.AdminA, RequeuePath(request), new { }), "control: Avery requeues");
        Assert.Equal("pending|0|", await StateAsync(x.Org, request));
    }

    // ------------------------------------------------------------------------------------------- AC4

    [Fact] // FX15-25-AC4: OP-1 sent twice in a row: the same answer, one row; a second requeue under a NEW operation id finds Pending: 409 not_failed (the concurrency pin)
    public async Task FX15_25_AC4_GivenSameOperationTwice_ThenSameResultOneRow()
    {
        var (x, request) = await FailedAsync("k25a4");
        var op = Guid.NewGuid().ToString();
        var first = await OpPostAsync(x.AdminA, RequeuePath(request), new { }, op);
        var firstText = await first.Content.ReadAsStringAsync();
        Assert.True(first.StatusCode == HttpStatusCode.OK, $"first: {(int)first.StatusCode} {firstText}");
        var second = await OpPostAsync(x.AdminA, RequeuePath(request), new { }, op);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.True(second.Headers.Contains("Idempotent-Replayed"), "the second call is the replay");
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(firstText), JsonNode.Parse(await second.Content.ReadAsStringAsync())), "the replay answers the first result");
        Assert.Equal(1L, await AuditAsync(fx, x.Org, Requeued, request));
        await RefusedAsync(await OpPostAsync(x.AdminA, RequeuePath(request), new { }), 409, "not_failed", null, "a second requeue under a new id");
        Assert.Equal(1L, await AuditAsync(fx, x.Org, Requeued, request));
    }

    [Fact] // FX15-25-AC4: OP-1 sent at the same instant from two clients: both answer the same result, exactly one state change and one row
    public async Task FX15_25_AC4_GivenSameOperationAtOnce_ThenOneChange()
    {
        var (x, request) = await FailedAsync("k25a4c");
        var op = Guid.NewGuid().ToString();
        var a = x.AdminA.Clone(Host(fx));
        var b = x.AdminA.Clone(Host(fx));
        var answers = await Task.WhenAll(OpPostAsync(a, RequeuePath(request), new { }, op), OpPostAsync(b, RequeuePath(request), new { }, op));
        var texts = await Task.WhenAll(answers.Select(r => r.Content.ReadAsStringAsync()));
        Assert.True(answers.All(r => r.StatusCode == HttpStatusCode.OK), "both answer 200: " + string.Join(" || ", texts));
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(texts[0]), JsonNode.Parse(texts[1])), "the same result: " + string.Join(" || ", texts));
        Assert.Equal(1L, await AuditAsync(fx, x.Org, Requeued, request));
        Assert.Equal("pending|0|", await StateAsync(x.Org, request));
    }

    // ------------------------------------------------------------------------------------------- AC5

    [Theory] // FX15-25-AC5: the request failed on any date (a past Saturday night, a future Tuesday morning): the requeue behaves the same
    [InlineData(2020, 2, 29, 23)]
    [InlineData(2031, 7, 15, 10)]
    public async Task FX15_25_AC5_GivenAnyFailureDate_WhenRequeued_ThenSameBehaviour(int y, int m, int d, int h)
    {
        var (x, request) = await FailedAsync($"k25a5{y}", failedAt: new DateTimeOffset(y, m, d, h, 0, 0, TimeSpan.Zero));
        var answer = await OkAsync(await OpPostAsync(x.AdminA, RequeuePath(request), new { }), "requeue");
        Assert.Equal("pending", S(answer, "state"));
        Assert.Equal("pending|0|", await StateAsync(x.Org, request));
        Assert.Equal(1L, await AuditAsync(fx, x.Org, Requeued, request));
    }
}
