using System.Net;
using System.Reflection;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Hosting;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 round R1b helpers (response clock, priority settings, retention hooks), added beside <see cref="WoQa"/> without
/// changing it. Contract: Runs/Run3/work/dev_scratch/briefs/R1b_contract.md. As in R1a, everything new is reached through
/// HTTP, SQL text or reflection, so this project compiles before the round exists and the tests fail at run time (red).
///
/// Clock contract read here (contract section 1): the work order view carries
/// <c>clock: { state: none|running|paused|stopped|breached, startedAt, targetMinutes, remainingMinutes, breachedAt, basis }</c>;
/// GET /work-orders/settings/priorities answers
/// <c>[{ valueId, code, label, active, rank, emergency, responseTargetMinutes, clockBasis, breachAction, inUse, rowVersion }]</c>
/// and PUT /work-orders/settings/priorities/{valueId} takes the same editable fields with rowVersion.
/// Breach job (spec 10.3): <c>WorkOrderClockJobs</c> (Wrenchwell.Hosting or Wrenchwell.Modules.Work) with either an instance
/// <c>RunForOrganizationAsync(Guid, CancellationToken)</c> or a static <c>RunInScopeAsync(IServiceScopeFactory, Guid, CancellationToken)</c>
/// (the CustodyOverdueJobs pattern), resolved from a service provider whose IClock is the shared <see cref="Shifted"/> clock.
/// Clock audit events are counted on the order id OR the clock row id (the entity the builder chooses).
/// </summary>
public static class R1bQa
{
    public const string Priorities = WoQa.Base + "/settings/priorities";
    public const string BreachType = "work_order.clock_breached";

    // ------------------------------------------------------------------------------------------- time

    /// <summary>IClock = real time plus a shift; zero except inside a test step. One instance for the API host and the job services.</summary>
    public sealed class ShiftClock : IClock
    {
        public TimeSpan Shift { get; set; }

        public DateTimeOffset UtcNow => DateTimeOffset.UtcNow + Shift;
    }

    public static readonly ShiftClock Shifted = new();

    private static readonly object Gate = new();
    private static WebApplicationFactory<Program>? _host;
    private static ServiceProvider? _services;

    /// <summary>The API host whose IClock is <see cref="Shifted"/> (the CustodyTests CR-09 pattern).</summary>
    public static WebApplicationFactory<Program> ShiftHost(TestDatabase fx)
    {
        lock (Gate)
        {
            _ = fx.Api;
            return _host ??= fx.Api.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddSingleton<IClock>(Shifted)));
        }
    }

    private static ServiceProvider JobServices
    {
        get
        {
            lock (Gate)
            {
                if (_services is not null) return _services;
                var services = new ServiceCollection();
                services.AddLogging();
                var problems = services.AddWrenchwell(TestEnvironment.Configuration(), "wrenchwell-tests-r1b-clock");
                if (problems.Count > 0) throw new InvalidOperationException("Missing settings: " + string.Join(", ", problems));
                services.AddSingleton<IClock>(Shifted);
                _services = services.BuildServiceProvider();
                return _services;
            }
        }
    }

    private static Type? FindType(string name)
    {
        foreach (var asm in new[] { "Wrenchwell.Hosting", "Wrenchwell.Modules.Work" })
        {
            try
            {
                var a = Assembly.Load(asm);
                var t = a.GetTypes().FirstOrDefault(x => x.Name == name);
                if (t is not null) return t;
            }
            catch (FileNotFoundException)
            {
            }
            catch (ReflectionTypeLoadException)
            {
            }
        }

        return null;
    }

    /// <summary>Runs the clock job for one organization with the clock moved <paramref name="shift"/> ahead of real time.</summary>
    public static async Task RunClockJobAsync(Guid org, TimeSpan shift)
    {
        var type = FindType("WorkOrderClockJobs");
        Assert.True(type is not null, "WorkOrderClockJobs does not exist yet (spec 10.3)");
        Shifted.Shift = shift;
        try
        {
            var instance = type!.GetMethod("RunForOrganizationAsync", BindingFlags.Public | BindingFlags.Instance, [typeof(Guid), typeof(CancellationToken)]);
            if (instance is not null)
            {
                await using var scope = JobServices.CreateAsyncScope();
                var job = scope.ServiceProvider.GetService(type) ?? ActivatorUtilities.CreateInstance(scope.ServiceProvider, type);
                await (Task)instance.Invoke(job, [org, CancellationToken.None])!;
                return;
            }

            var stat = type.GetMethod("RunInScopeAsync", BindingFlags.Public | BindingFlags.Static, [typeof(IServiceScopeFactory), typeof(Guid), typeof(CancellationToken)]);
            Assert.True(stat is not null, "WorkOrderClockJobs has neither RunForOrganizationAsync(Guid, CancellationToken) nor RunInScopeAsync(IServiceScopeFactory, Guid, CancellationToken)");
            await (Task)stat!.Invoke(null, [JobServices.GetRequiredService<IServiceScopeFactory>(), org, CancellationToken.None])!;
        }
        finally
        {
            Shifted.Shift = TimeSpan.Zero;
        }
    }

    // ------------------------------------------------------------------------------------------- priorities

    public static async Task<JsonObject[]> PrioritiesAsync(ApiClient c) =>
        [.. (await WoQa.OkArrayAsync(await c.GetAsync(Priorities), "priorities")).Select(n => n!.AsObject())];

    public static async Task<JsonObject> PriorityAsync(ApiClient c, Guid valueId) =>
        (await PrioritiesAsync(c)).Single(p => Guid.Parse((string)p["valueId"]!) == valueId);

    /// <summary>The PUT body for a priority: every editable field copied from GET, then the given changes applied (null values are sent as null).</summary>
    public static async Task<Dictionary<string, object?>> PriorityBodyAsync(ApiClient admin, Guid valueId, params (string Key, object? Value)[] changes)
    {
        var p = await PriorityAsync(admin, valueId);
        var body = new Dictionary<string, object?>
        {
            ["label"] = (string?)p["label"],
            ["active"] = (bool?)p["active"],
            ["rank"] = (int?)p["rank"],
            ["emergency"] = (bool?)p["emergency"],
            ["responseTargetMinutes"] = (int?)p["responseTargetMinutes"],
            ["clockBasis"] = (string?)p["clockBasis"],
            ["breachAction"] = (string?)p["breachAction"],
            ["rowVersion"] = (int?)p["rowVersion"],
        };
        foreach (var (k, v) in changes) body[k] = v;
        return body;
    }

    public static Task<HttpResponseMessage> PutPriorityAsync(ApiClient c, Guid valueId, object body) => c.PutAsync($"{Priorities}/{valueId}", body);

    public static async Task<JsonObject> SetPriorityAsync(ApiClient admin, Guid valueId, params (string Key, object? Value)[] changes) =>
        await WoQa.OkAsync(await PutPriorityAsync(admin, valueId, await PriorityBodyAsync(admin, valueId, changes)), "PUT priority");

    // ------------------------------------------------------------------------------------------- clock reads

    public static JsonObject Clock(JsonObject view)
    {
        Assert.True(view["clock"] is JsonObject, $"the work order view carries a clock object: {view.ToJsonString()}");
        return view["clock"]!.AsObject();
    }

    public static string ClockState(JsonObject view) => (string)Clock(view)["state"]!;

    public static decimal Remaining(JsonObject view) => (decimal)Clock(view)["remainingMinutes"]!;

    /// <summary>Audit events of an action on the order or on its clock row.</summary>
    public static Task<long> ClockAuditAsync(this TestDatabase fx, Guid org, string action, Guid wo) =>
        fx.CountAsync(org, """
            SELECT count(*) FROM audit.audit_event WHERE action = @a
            AND (entity_id = @w OR entity_id IN (SELECT id FROM app.work_order_clock WHERE work_order_id = @w))
            """, ("a", action), ("w", wo));

    /// <summary>All workorders.clock.* audit events of an order (either entity).</summary>
    public static Task<long> ClockAuditTotalAsync(this TestDatabase fx, Guid org, Guid wo) =>
        fx.CountAsync(org, """
            SELECT count(*) FROM audit.audit_event WHERE action LIKE 'workorders.clock.%'
            AND (entity_id = @w OR entity_id IN (SELECT id FROM app.work_order_clock WHERE work_order_id = @w))
            """, ("w", wo));

    /// <summary>Text of the latest audit event of an action on the order or its clock (old, new, reason, actor kind).</summary>
    public static Task<string> ClockAuditTextAsync(this TestDatabase fx, Guid org, string action, Guid wo) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, """
            SELECT coalesce(old_value::text, '') || ' ' || coalesce(new_value::text, '') || ' ' || coalesce(reason, '') || ' ' || actor_kind
            FROM audit.audit_event WHERE action = @a
            AND (entity_id = @w OR entity_id IN (SELECT id FROM app.work_order_clock WHERE work_order_id = @w))
            ORDER BY seq DESC LIMIT 1
            """, ("a", action), ("w", wo)));

    /// <summary>Whether the two audit events (each the latest of its action on the order or its clock) carry the same request id (one request, one transaction).</summary>
    public static Task<long> SameRequestAsync(this TestDatabase fx, Guid org, string actionA, string actionB, Guid wo) =>
        fx.CountAsync(org, """
            SELECT count(*) FROM audit.audit_event a JOIN audit.audit_event b ON a.request_id = b.request_id
            WHERE a.action = @a AND b.action = @b
            AND (a.entity_id = @w OR a.entity_id IN (SELECT id FROM app.work_order_clock WHERE work_order_id = @w))
            AND (b.entity_id = @w OR b.entity_id IN (SELECT id FROM app.work_order_clock WHERE work_order_id = @w))
            """, ("a", actionA), ("b", actionB), ("w", wo));

    /// <summary>The clock row as "state|started|stopped|breached|response_met|target" (empty fields for null; "" when no row).</summary>
    public static Task<string> ClockRowAsync(this TestDatabase fx, Guid org, Guid wo) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, """
            SELECT coalesce((SELECT state || '|' || coalesce(started_at::text, '') || '|' || coalesce(stopped_at::text, '') || '|' || coalesce(breached_at::text, '')
                   || '|' || coalesce(response_met_at::text, '') || '|' || coalesce(parameters->>'target_minutes', '')
                   FROM app.work_order_clock WHERE work_order_id = @w), '')
            """, ("w", wo)));

    /// <summary>Breach notices (app.notification of type work_order.clock_breached) to a recipient about one order.</summary>
    public static Task<long> BreachNotesAsync(this TestDatabase fx, Guid org, Guid recipient, Guid wo) =>
        fx.CountAsync(org, """
            SELECT count(*) FROM app.notification n JOIN platform.notification_type t ON t.id = n.notification_type_id
            WHERE t.code = @t AND n.recipient_user_id = @u AND n.subject_record_id = @r
            """, ("t", BreachType), ("u", recipient), ("r", wo));

    public static Task<long> AllBreachNotesAsync(this TestDatabase fx, Guid org, Guid wo) =>
        fx.CountAsync(org, """
            SELECT count(*) FROM app.notification n JOIN platform.notification_type t ON t.id = n.notification_type_id
            WHERE t.code = @t AND n.subject_record_id = @r
            """, ("t", BreachType), ("r", wo));

    /// <summary>A fresh user of a role signed in on the shifted host (enrolment at shift zero; each user enrols once).</summary>
    public static async Task<(Guid Id, ApiClient Client)> ShiftUserAsync(this TestDatabase fx, ApprovalOrg o, string role, string who)
    {
        Shifted.Shift = TimeSpan.Zero;
        var email = $"{who}.{Guid.NewGuid():N}"[..24] + $"@{o.Org.Code}.test";
        var id = await fx.CreateUserAsync(o.Org.OrgId, $"{who} {Guid.NewGuid().ToString("N")[..4]}", email, role);
        return (id, await ApiClient.SignInWithEnrolmentAsync(ShiftHost(fx), o.Org.Code, email, fx.Password));
    }

    /// <summary>A date well before every record event the R1b retention tests use (the stamper applies the policy in force on the event date).</summary>
    public static readonly DateOnly PolicyFrom = new(2000, 1, 1);

    /// <summary>
    /// Proposes (Ada) and approves (Bea) an organization retention policy effective from <paramref name="effectiveFrom"/>, optionally
    /// with an anchor (R1b ruling: every policy a test relies on must be in force before the record's event). Returns the policy id.
    /// </summary>
    public static async Task<Guid> ApprovePolicyAsync(this TestDatabase fx, ApprovalOrg o, string recordTypeCode, int value, string unit, DateOnly effectiveFrom,
        string? anchorKind = null, string? anchorEvent = null)
    {
        var typeId = await fx.RecordTypeIdAsync(o.Org.OrgId, recordTypeCode);
        var admin = await fx.AdminAsync(o);
        object body = anchorKind is null
            ? new { recordTypeId = typeId, periodValue = value, periodUnit = unit, basis = "company_policy", sourceCitation = "QA test policy", effectiveFrom }
            : new { recordTypeId = typeId, periodValue = value, periodUnit = unit, basis = "company_policy", sourceCitation = "QA test policy", effectiveFrom, anchorKind, anchorEvent };
        var proposed = await R2.OkJsonAsync(await admin.PostAsync("/api/v1/records/proposals", body));
        var approver = await fx.Admin2Async(o);
        var approved = await R2.OkJsonAsync(await approver.PostAsync($"/api/v1/records/proposals/{(string)proposed["id"]!}/approve", null));
        return Guid.Parse((string)approved["policyId"]!);
    }

    public static async Task<string> TextAsync(HttpResponseMessage res) => await res.Content.ReadAsStringAsync();

    public static void NoCostIn(string body, string what)
    {
        Assert.DoesNotContain("estimatedCost", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("laborCost", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("totalCost", body, StringComparison.OrdinalIgnoreCase);
        Assert.False(System.Text.RegularExpressions.Regex.IsMatch(body, "\"[a-zA-Z]*[Rr]ate\""), $"{what}: a rate field in the body: {body}");
    }

    public static HttpStatusCode Status(HttpResponseMessage res) => res.StatusCode;
}
