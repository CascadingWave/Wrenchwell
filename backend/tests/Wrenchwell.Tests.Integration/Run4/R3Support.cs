using System.Collections.Concurrent;
using System.Net;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Wrenchwell.Hosting;
using Wrenchwell.Modules.Notifications.Contracts;
using Wrenchwell.Modules.Scheduling.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;

namespace Wrenchwell.Tests.Integration.Run4;

/// <summary>
/// Run 4 R3 QA helpers (generation PMS-10, completion PMS-12, PMS-11, PMS-16, PLN-14, nested PMS-08, exclusions PLN-08 AC2-AC4, reminders
/// PMS-22, PLN-10, CO-4 AC2-AC5). Route contract: Developer's R3 brief (dev_scratch/briefs/qa_r3.md "Route contract"), all under /api/v1,
/// JSON camelCase of PmGenerationContracts. Jobs are driven the R1bQa way: the job class is found by reflection
/// (<c>Wrenchwell.Hosting.PmGenerationJobs.RunForOrganizationAsync(Guid, bool, CancellationToken)</c>,
/// <c>Wrenchwell.Hosting.ReminderJobs.RunForOrganizationAsync(Guid, CancellationToken)</c>), activated in a service provider of its own whose
/// IClock is the shared <see cref="R1bQa.Shifted"/> clock (moved to a chosen instant for one run) and whose loggers are captured
/// (<see cref="Logs"/>, CO-4 / CSE-17 scans). Assumptions encoded once here (QA; the Developer rules at Gate 4 if they differ):
/// G1. Every test that sweeps owns its organization (a shifted sweep advances every PM of the org, so sharing one would couple tests).
/// G2. The sweep is always run with force = true (the hourly sweep_minutes gate is not the subject of these tests).
/// G3. Set-up the R3 API cannot express runs as the database superuser with triggers off (the R1b A4 pattern): back-dating an instance's
///     due dates (worker downtime), pm_schedule.exclusion_roll and pm_schedule.parent_pm_schedule_id (PmScheduleInput has neither field:
///     contract gaps reported), never to assert product behaviour.
/// G4. Completion instants the API cannot reach (a completion "at 00:30 on 1 Apr in Auckland") are replayed through the contract seam
///     <see cref="IWorkOrderTransitionListener"/> as the system job, on an order driven to In progress through the API; ordinary
///     completions go through POST /work-orders/{id}/closeout with pmFinding.
/// G5. Cycle-level audit rows carry the PM, an instance, a cycle or a generated order (= the cycle id, K35) as entity_id (<see cref="AuditAsync"/>).
/// G6. Reminder runs happen at 09:00 site-local (after the digest hour 7 of the Inspections spec 7.5) on a chosen day.
/// </summary>
public static class R3Pm
{
    public const string Pm = R2Pm.Pm;
    public const string Auckland = R1b.Auckland;
    public const string Chicago = R1b.Chicago;
    public const string SystemJobKind = "system_job";
    public static readonly Regex EmailPattern = new(@"[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}", RegexOptions.Compiled);

    // ------------------------------------------------------------------------------------------- time

    public static DateOnly TodayIn(string zone) => R1b.LocalToday(zone);

    /// <summary>The UTC instant of a site-local wall time (SiteDateMath: invariant globalization, IANA ids through its map).</summary>
    public static DateTimeOffset At(string zone, DateOnly date, int hour, int minute = 0) =>
        Wrenchwell.Modules.Tenancy.Contracts.SiteDateMath.ResolveLocalTime(date, new TimeOnly(hour, minute), zone);

    /// <summary>The first date on or after <paramref name="from"/> that falls on <paramref name="day"/>.</summary>
    public static DateOnly NextWeekday(DateOnly from, DayOfWeek day)
    {
        var d = from;
        while (d.DayOfWeek != day) d = d.AddDays(1);
        return d;
    }

    /// <summary>The second Sunday of March (US spring-forward day) of the first year whose one is after <paramref name="after"/>.</summary>
    public static DateOnly SpringForwardAfter(DateOnly after)
    {
        for (var y = after.Year; ; y++)
        {
            var d = NextWeekday(new DateOnly(y, 3, 1), DayOfWeek.Sunday).AddDays(7);
            if (d > after) return d;
        }
    }

    // ------------------------------------------------------------------------------------------- jobs (reflection, shifted clock)

    /// <summary>Captures every log line of the job providers (message, structured values and exception text).</summary>
    public sealed class CaptureLoggerProvider : ILoggerProvider
    {
        public ConcurrentQueue<string> Lines { get; } = new();

        public ILogger CreateLogger(string categoryName) => new Capture(this, categoryName);

        public void Dispose()
        {
        }

        public string Text => string.Join("\n", Lines);

        private sealed class Capture(CaptureLoggerProvider owner, string category) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                var structured = state is IEnumerable<KeyValuePair<string, object?>> kv ? string.Join(" ", kv.Select(p => $"{p.Key}={p.Value}")) : string.Empty;
                owner.Lines.Enqueue($"{logLevel} {category}: {formatter(state, exception)} {structured} {exception}");
            }
        }
    }

    public static readonly CaptureLoggerProvider Logs = new();

    /// <summary>The address a failing transport "replies" with (CO-4 AC1): it must never reach a log line, a failure code or an audit payload.</summary>
    public const string VictimAddress = "victim.person@example.test";

    /// <summary>An INotifier that fails the way an SMTP refusal does, with the recipient address in the message (CO-4 AC1, CSE-17).</summary>
    public sealed class ThrowingNotifier : INotifier
    {
        public Task<NotifyResult> NotifyAsync(NotifyRequest request, CancellationToken ct = default) =>
            throw new InvalidOperationException($"550 5.1.1 <{VictimAddress}>: Recipient address rejected");

        public Task<NotifyResult> NotifyAdministratorsAsync(string typeCode, IReadOnlyDictionary<string, string>? data, string? subjectRecordType, Guid? subjectRecordId,
            string? dedupePrefix, CancellationToken ct = default) =>
            throw new InvalidOperationException($"550 5.1.1 <{VictimAddress}>: Recipient address rejected");

        // Run 16 R5 (FX16-40, disclosed F1861): the new INotifier member fails like the others
        public Task<NotifyResult> NotifySecurityContactsAsync(string typeCode, IReadOnlyDictionary<string, string>? data, string? subjectRecordType, Guid? subjectRecordId,
            string? dedupePrefix, CancellationToken ct = default, IReadOnlyCollection<Guid>? exclude = null) =>
            throw new InvalidOperationException($"550 5.1.1 <{VictimAddress}>: Recipient address rejected");

        public Task<bool> MailConfiguredAsync(CancellationToken ct = default) => Task.FromResult(true);
    }

    private static readonly object Gate = new();
    private static ServiceProvider? _jobs;
    private static ServiceProvider? _failing;

    private static ServiceProvider Build(bool failingNotifier)
    {
        var services = new ServiceCollection();
        // every application log line (Trace and up) is captured; framework chatter (EF Core SQL text, Npgsql) only from Warning
        services.AddLogging(b => b.SetMinimumLevel(LogLevel.Trace).AddFilter("Microsoft", LogLevel.Warning).AddFilter("Npgsql", LogLevel.Warning).AddProvider(Logs));
        var problems = services.AddWrenchwell(TestEnvironment.Configuration(), failingNotifier ? "wrenchwell-tests-r3-failing" : "wrenchwell-tests-r3-pm");
        if (problems.Count > 0) throw new InvalidOperationException("Missing settings: " + string.Join(", ", problems));
        services.AddSingleton<IClock>(R1bQa.Shifted);
        if (failingNotifier) services.AddScoped<INotifier, ThrowingNotifier>();
        return services.BuildServiceProvider();
    }

    private static ServiceProvider Jobs
    {
        get
        {
            lock (Gate) return _jobs ??= Build(false);
        }
    }

    private static ServiceProvider FailingJobs
    {
        get
        {
            lock (Gate) return _failing ??= Build(true);
        }
    }

    private static Type? FindType(string name)
    {
        foreach (var asm in new[] { "Wrenchwell.Hosting", "Wrenchwell.Modules.Scheduling" })
        {
            try
            {
                var t = Assembly.Load(asm).GetTypes().FirstOrDefault(x => x.Name == name);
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

    private static async Task<object?> InvokeJobAsync(ServiceProvider sp, string typeName, Guid org, bool? force)
    {
        var type = FindType(typeName);
        Assert.True(type is not null, $"{typeName} does not exist yet (PM spec 7.2 / Inspections spec 7.5)");
        MethodInfo? method = null;
        object[] args = [org, CancellationToken.None];
        if (force is { } f)
        {
            method = type!.GetMethod("RunForOrganizationAsync", BindingFlags.Public | BindingFlags.Instance, [typeof(Guid), typeof(bool), typeof(CancellationToken)]);
            if (method is not null) args = [org, f, CancellationToken.None];
        }

        method ??= type!.GetMethod("RunForOrganizationAsync", BindingFlags.Public | BindingFlags.Instance, [typeof(Guid), typeof(CancellationToken)]);
        Assert.True(method is not null, $"{typeName} has no RunForOrganizationAsync(Guid{(force is null ? string.Empty : ", bool")}, CancellationToken)");
        await using var scope = sp.CreateAsyncScope();
        var job = scope.ServiceProvider.GetService(type!) ?? ActivatorUtilities.CreateInstance(scope.ServiceProvider, type!);
        var task = (Task)method!.Invoke(job, args)!;
        await task;
        return task.GetType().IsGenericType ? task.GetType().GetProperty("Result")?.GetValue(task) : null;
    }

    private static async Task<T> ShiftedAsync<T>(DateTimeOffset? at, Func<Task<T>> run)
    {
        R1bQa.Shifted.Shift = at is { } a ? a - DateTimeOffset.UtcNow : TimeSpan.Zero;
        try
        {
            return await run();
        }
        finally
        {
            R1bQa.Shifted.Shift = TimeSpan.Zero;
        }
    }

    /// <summary>One PM sweep of one organization (force) with the clock at <paramref name="at"/> (null = now); the PmSweepResult when the job returns one.</summary>
    public static Task<PmSweepResult?> SweepAsync(Guid org, DateTimeOffset? at = null) =>
        ShiftedAsync(at, async () => await InvokeJobAsync(Jobs, "PmGenerationJobs", org, true) as PmSweepResult);

    /// <summary>Two sweeps of the same organization at the same time from two scopes (two workers, PMS-10 AC3).</summary>
    public static Task<PmSweepResult?[]> SweepConcurrentlyAsync(Guid org, DateTimeOffset? at = null) =>
        ShiftedAsync(at, async () =>
        {
            var a = InvokeJobAsync(Jobs, "PmGenerationJobs", org, true);
            var b = InvokeJobAsync(Jobs, "PmGenerationJobs", org, true);
            var results = await Task.WhenAll(a, b);
            return results.Select(r => r as PmSweepResult).ToArray();
        });

    /// <summary>One reminder run of one organization with the clock at <paramref name="at"/>; <paramref name="failing"/> swaps INotifier for <see cref="ThrowingNotifier"/>.</summary>
    public static Task<object?> RemindAsync(Guid org, DateTimeOffset at, bool failing = false) =>
        ShiftedAsync(at, () => InvokeJobAsync(failing ? FailingJobs : Jobs, "ReminderJobs", org, null));

    public static Task<object?[]> RemindConcurrentlyAsync(Guid org, DateTimeOffset at) =>
        ShiftedAsync(at, () => Task.WhenAll(InvokeJobAsync(Jobs, "ReminderJobs", org, null), InvokeJobAsync(Jobs, "ReminderJobs", org, null)));

    /// <summary>09:00 site-local on <paramref name="day"/> (G6).</summary>
    public static DateTimeOffset Morning(DateOnly day, string zone = Chicago) => At(zone, day, 9);

    // ------------------------------------------------------------------------------------------- PM set-up (HTTP)

    public static Task<R2Pm.Ctx> CtxAsync(TestDatabase fx, string key) => R2Pm.SetupAsync(fx, key);

    public static Task<Guid> NewAssetAsync(R2Pm.Ctx c, Guid? location = null, string? name = null) =>
        R2Pm.AssetAsync(c, c.X.S.PumpClass, location ?? c.X.S.Room1, name);

    /// <summary>A PM body on one asset with explicit lead time and the R3 options (null = the server default).</summary>
    public static Dictionary<string, object?> Body(R2Pm.Ctx c, Guid asset, Dictionary<string, object?> calendar, int lead = 14, Guid? site = null, bool regulated = false,
        int maxValue = 12, string maxUnit = "months", string? policy = null, string? autoApprove = null, int[]? season = null, Guid? jobPlan = null, Guid? team = null,
        IEnumerable<Dictionary<string, object?>>? moreTriggers = null)
    {
        var triggers = new List<Dictionary<string, object?>> { R2Pm.Trigger(calendar) };
        if (moreTriggers is not null) triggers.AddRange(moreTriggers);
        var input = R2Pm.Input(c, targets: [R2Pm.AssetTarget(asset, site ?? c.Site)], triggers: triggers);
        input["leadTimeDays"] = lead;
        input["openOrderPolicy"] = policy;
        input["autoApprove"] = autoApprove;
        input["seasonMonths"] = season;
        input["assigneeTeamId"] = team;
        if (jobPlan is { } j) input["checklistTemplateId"] = j;
        if (regulated) R2Pm.Regulated(input, maxValue, maxUnit);
        return input;
    }

    /// <summary>Creates and activates (regulated: activated by the second administrator); returns the active view.</summary>
    public static Task<JsonObject> ActivateAsync(TestDatabase fx, R2Pm.Ctx c, Dictionary<string, object?> body) =>
        (bool?)body["regulated"] == true ? R2Pm.ActiveRegulatedAsync(fx, c, body) : R2Pm.ActiveAsync(c, body);

    public static Guid InstanceId(JsonObject view) => R1b.Id(R2Pm.Instances(view).Single());

    public static Guid InstanceIdOf(JsonObject view, Guid asset) => R1b.Id(R2Pm.InstanceOf(view, asset));

    /// <summary>Moves an instance's due dates (set-up, G3): the PM "sat" with the worker down since <paramref name="due"/>.</summary>
    public static Task<int> BackdateAsync(TestDatabase fx, Guid pm, DateOnly due, DateOnly? activated = null) =>
        fx.SuperExecWithoutTriggersAsync("""
            UPDATE app.pm_instance SET next_due_local_date = @d, effective_due_local_date = @d,
                   activated_local_date = LEAST(activated_local_date, @a)
            WHERE pm_schedule_id = @p
            """, ("d", due), ("a", activated ?? due), ("p", pm));

    /// <summary>Sets pm_schedule.exclusion_roll (set-up, G3: PmScheduleInput has no field for it).</summary>
    public static Task<int> ExclusionRollAsync(TestDatabase fx, Guid pm, string roll) =>
        fx.SuperExecWithoutTriggersAsync("UPDATE app.pm_schedule SET exclusion_roll = @r WHERE id = @p", ("r", roll), ("p", pm));

    /// <summary>Links a child PM to its parent (set-up, G3: PmScheduleInput has no parent field).</summary>
    public static Task<int> NestAsync(TestDatabase fx, Guid child, Guid parent) =>
        fx.SuperExecWithoutTriggersAsync("UPDATE app.pm_schedule SET parent_pm_schedule_id = @p WHERE id = @c", ("p", parent), ("c", child));

    /// <summary>A second published job plan with two check steps (nested PMs carry each child's task group).</summary>
    public static async Task<Guid> JobPlanAsync(R2Pm.Ctx c, string name) =>
        (await R4aQa.PublishedAsync(c.Admin, R4aQa.Unique(name), [R4aQa.Step("check", name + " step 1"), R4aQa.Step("check", name + " step 2")])).Template;

    // ------------------------------------------------------------------------------------------- R3 routes

    public static Task<HttpResponseMessage> GenerateNowAsync(ApiClient c, Guid instance) =>
        c.PostAsync($"{Pm}/instances/{instance}/generate", new Dictionary<string, object?>());

    public static Task<HttpResponseMessage> SkipAsync(ApiClient c, Guid instance, string? reason) =>
        c.PostAsync($"{Pm}/instances/{instance}/skip", new Dictionary<string, object?> { ["reason"] = reason });

    public static Task<HttpResponseMessage> DecideSkipAsync(ApiClient c, Guid instance, bool? approve, string? reason = "Checked with the authority inspector (synthetic)") =>
        c.PostAsync($"{Pm}/instances/{instance}/skip/decide", new Dictionary<string, object?> { ["approve"] = approve, ["reason"] = reason });

    public static Task<HttpResponseMessage> LookaheadAsync(ApiClient c, int days) => c.GetAsync($"{Pm}/lookahead?days={days}");

    public static async Task<JsonObject[]> LookaheadOkAsync(ApiClient c, int days) => R1b.Items(await R1b.OkAsync(await LookaheadAsync(c, days), "GET look-ahead"));

    public static Task<HttpResponseMessage> FactsAsync(ApiClient c, Guid? pm = null, DateOnly? from = null, DateOnly? to = null, string? outcome = null)
    {
        var q = new List<string>();
        if (pm is { } p) q.Add($"pmScheduleId={p}");
        if (from is { } f) q.Add($"from={R1b.Day(f)}");
        if (to is { } t) q.Add($"to={R1b.Day(t)}");
        if (outcome is { } o) q.Add($"outcome={o}");
        return c.GetAsync($"{Pm}/cycles" + (q.Count == 0 ? string.Empty : "?" + string.Join("&", q)));
    }

    public static async Task<JsonObject[]> FactsOkAsync(ApiClient c, Guid? pm = null, string? outcome = null) =>
        R1b.Items(await R1b.OkAsync(await FactsAsync(c, pm, outcome: outcome), "GET cycle facts"));

    public static Task<HttpResponseMessage> KpiDefinitionsAsync(ApiClient c) => c.GetAsync($"{Pm}/kpi-definitions");

    public static Dictionary<string, object?> KpiBody(int graceRegulated, int graceNonRegulated, DateOnly effectiveFrom, string? reason = "Practitioner review (synthetic)") => new()
    {
        ["graceDaysRegulated"] = graceRegulated, ["graceDaysNonRegulated"] = graceNonRegulated, ["countCancelled"] = "not_completed", ["countSkipped"] = "excluded",
        ["countSuspended"] = "excluded", ["countConsolidated"] = "completed_if_survivor_on_time", ["effectiveFrom"] = R1b.Day(effectiveFrom), ["reason"] = reason,
    };

    public static Task<HttpResponseMessage> SaveKpiAsync(ApiClient c, Dictionary<string, object?> body) => c.PostAsync($"{Pm}/kpi-definitions", body);

    public static Task<HttpResponseMessage> WorkerStatusAsync(ApiClient c) => c.GetAsync($"{Pm}/worker-status");

    /// <summary>200 or 201 (a first generate-now may answer either; the contract does not fix it).</summary>
    public static async Task<JsonObject> OkOrCreatedAsync(HttpResponseMessage res, string what)
    {
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode is HttpStatusCode.OK or HttpStatusCode.Created, $"{what}: expected 200/201, got {(int)res.StatusCode}: {text}");
        return (JsonNode.Parse(text) as JsonObject)!;
    }

    // ------------------------------------------------------------------------------------------- orders (HTTP)

    /// <summary>Drives a generated order to In progress (approve when Draft or Pending approval, start) and records every pending check step passed.</summary>
    public static async Task ReadyAsync(ApiClient c, Guid wo)
    {
        var status = (string?)(await WoQa.ViewAsync(c, wo))["status"];
        if (status is "draft" or "pending_approval") status = (string?)(await WoQa.StepAsync(c, wo, "approve"))["status"];
        if (status is "approved" or "planned" or "scheduled") status = (string?)(await WoQa.StepAsync(c, wo, "start"))["status"];
        Assert.Equal("in_progress", status);
        foreach (var step in await R4aQa.StepsAsync(c, wo))
        {
            if ((string?)step["result"] is not ("pending" or null)) continue;
            var kind = (string?)step["stepType"];
            await R4aQa.RecordOkAsync(c, wo, R1b.Id(step), kind == "check" ? "passed" : "done", value: kind == "number" ? "1" : kind == "text" ? "ok" : null);
        }
    }

    /// <summary>The closeout body for a PM order (<see cref="R6aQa.CloseoutBodyForAsync"/> plus pmFinding and pmFindingNote).</summary>
    public static async Task<Dictionary<string, object?>> PmCloseoutAsync(ApiClient c, Guid wo, string? finding = PmFindings.Nothing, string? note = null)
    {
        var body = await R6aQa.CloseoutBodyForAsync(c, wo);
        body["pmFinding"] = finding;
        body["pmFindingNote"] = note;
        return body;
    }

    /// <summary>Readies and completes a PM order through POST /closeout with a finding; asserts 200/201.</summary>
    public static async Task CompleteOkAsync(ApiClient c, Guid wo, string finding = PmFindings.Nothing, string? note = null)
    {
        await ReadyAsync(c, wo);
        await R6aQa.CompleteOkAsync(c, wo, await PmCloseoutAsync(c, wo, finding, note));
    }

    /// <summary>Replays the "complete" step of an order to every IWorkOrderTransitionListener as the system job (G4).</summary>
    public static Task ReplayCompletionAsync(TestDatabase fx, Guid org, Guid wo, DateTimeOffset occurredAt, string? finding = PmFindings.Nothing) =>
        ReplayAsync(fx, org, wo, "complete", "in_progress", "completed", occurredAt, finding);

    public static async Task ReplayAsync(TestDatabase fx, Guid org, Guid wo, string transition, string from, string to, DateTimeOffset occurredAt, string? finding = null)
    {
        var row = await OrderRowAsync(fx, org, wo);
        Assert.True(row.Count > 0, $"order {wo} exists");
        var e = new WorkOrderTransitionEvent(wo, (string)row["number"]!, Guid.Parse((string)row["site_id"]!), G(row["pm_schedule_id"]), G(row["pm_cycle_id"]), transition, from, to,
            occurredAt, null, null, finding, null);
        await fx.RunAsync(org, async sp =>
        {
            var actor = sp.GetRequiredService<ActorContext>();
            actor.ActorId = SystemActor.Id;
            actor.ActorKind = ActorKind.SystemJob;
            actor.ActorName = $"{SystemActor.Name} (qa replay)";
            actor.Source = "job";
            var listeners = sp.GetServices<IWorkOrderTransitionListener>().ToList();
            Assert.True(listeners.Count > 0, "at least one IWorkOrderTransitionListener is registered (the PM completion listener)");
            foreach (var l in listeners) await l.OnTransitionAsync(e);
            return true;
        });
    }

    private static Guid? G(JsonNode? n) => n is null ? null : Guid.Parse((string)n!);

    // ------------------------------------------------------------------------------------------- database reads (ww_app in the org's scope)

    private static async Task<JsonObject[]> RowsAsync(TestDatabase fx, Guid org, string sql, params (string Name, object? Value)[] p) =>
        [.. (await fx.AsAppAsync(org, c => Sql.RowsAsync(c, sql, p))).Select(t => (JsonNode.Parse(t) as JsonObject)!)];

    public static Task<JsonObject[]> CyclesAsync(TestDatabase fx, Guid org, Guid pm) =>
        RowsAsync(fx, org, "SELECT to_jsonb(x)::text FROM app.pm_cycle x WHERE pm_schedule_id = @p ORDER BY due_local_date, created_at", ("p", pm));

    public static Task<JsonObject[]> CyclesOfInstanceAsync(TestDatabase fx, Guid org, Guid instance) =>
        RowsAsync(fx, org, "SELECT to_jsonb(x)::text FROM app.pm_cycle x WHERE instance_id = @i ORDER BY due_local_date, created_at", ("i", instance));

    public static Task<JsonObject[]> OrdersAsync(TestDatabase fx, Guid org, Guid pm) =>
        RowsAsync(fx, org, "SELECT to_jsonb(w)::text FROM app.work_order w WHERE pm_schedule_id = @p ORDER BY due_date, created_at", ("p", pm));

    /// <summary>Orders on an asset (any source), oldest first.</summary>
    public static Task<JsonObject[]> OrdersOnAssetAsync(TestDatabase fx, Guid org, Guid asset) =>
        RowsAsync(fx, org, """
            SELECT to_jsonb(w)::text FROM app.work_order w
            WHERE EXISTS (SELECT 1 FROM app.work_order_asset a WHERE a.work_order_id = w.id AND a.asset_id = @a) ORDER BY w.created_at
            """, ("a", asset));

    public static Task<JsonObject> OrderRowAsync(TestDatabase fx, Guid org, Guid wo) => R6aQa.OrderRowAsync(fx, org, wo);

    public static Task<JsonObject> InstanceRowAsync(TestDatabase fx, Guid org, Guid instance) =>
        R6aQa.RowAsync(fx, org, "SELECT to_jsonb(i)::text FROM app.pm_instance i WHERE id = @id", instance);

    public static Task<JsonObject[]> InstancesAsync(TestDatabase fx, Guid org, Guid pm) =>
        RowsAsync(fx, org, "SELECT to_jsonb(i)::text FROM app.pm_instance i WHERE pm_schedule_id = @p ORDER BY created_at", ("p", pm));

    public static Task<long> StepsFromTemplateAsync(TestDatabase fx, Guid org, Guid wo, Guid template) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.work_order_step WHERE work_order_id = @w AND source_template_id = @t", ("w", wo), ("t", template));

    public static Task<string?> AssetTagAsync(TestDatabase fx, Guid org, Guid asset) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string?>(c, "SELECT tag FROM app.asset WHERE id = @a", ("a", asset)));

    public static Task<string?> EquipmentIdentifierAsync(TestDatabase fx, Guid org, Guid wo) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string?>(c, "SELECT equipment_identifier FROM app.work_order_asset WHERE work_order_id = @w ORDER BY sequence LIMIT 1", ("w", wo)));

    public static Task<JsonObject[]> ReminderRowsAsync(TestDatabase fx, Guid org, params Guid[] items) =>
        RowsAsync(fx, org, "SELECT to_jsonb(r)::text FROM app.reminder_log r WHERE item_id = ANY(@i) ORDER BY claimed_at", ("i", items));

    /// <summary>Reminder rows about a PM: its instances, its cycles or its orders.</summary>
    public static Task<JsonObject[]> PmReminderRowsAsync(TestDatabase fx, Guid org, Guid pm) =>
        RowsAsync(fx, org, """
            SELECT to_jsonb(r)::text FROM app.reminder_log r
            WHERE r.item_id IN (SELECT id FROM app.pm_instance WHERE pm_schedule_id = @p)
               OR r.item_id IN (SELECT id FROM app.pm_cycle WHERE pm_schedule_id = @p)
            ORDER BY claimed_at
            """, ("p", pm));

    /// <summary>In-app notifications of one type for one recipient (every row, read or not).</summary>
    public static Task<JsonObject[]> NotificationsAsync(TestDatabase fx, Guid org, Guid user, string typeCode) =>
        RowsAsync(fx, org, """
            SELECT to_jsonb(n)::text FROM app.notification n JOIN platform.notification_type t ON t.id = n.notification_type_id
            WHERE n.recipient_user_id = @u AND t.code = @t ORDER BY n.created_at
            """, ("u", user), ("t", typeCode));

    /// <summary>Notifications of the scheduling module (PM types) for one recipient.</summary>
    public static Task<long> PmNotificationCountAsync(TestDatabase fx, Guid org, Guid user) =>
        fx.CountAsync(org, """
            SELECT count(*) FROM app.notification n JOIN platform.notification_type t ON t.id = n.notification_type_id
            WHERE n.recipient_user_id = @u AND t.code IN ('pm_due_digest','pm_overdue_regulated','pm_change_notice','clock_warning')
            """, ("u", user));

    private const string Family = """
        (entity_id = @p
         OR entity_id IN (SELECT id FROM app.pm_instance WHERE pm_schedule_id = @p)
         OR entity_id IN (SELECT id FROM app.pm_cycle WHERE pm_schedule_id = @p)
         OR entity_id IN (SELECT id FROM app.work_order WHERE pm_schedule_id = @p))
        """;

    /// <summary>Audit rows of an action on the PM, its instances, its cycles or its generated orders (G5).</summary>
    public static Task<long> AuditAsync(TestDatabase fx, Guid org, string action, Guid pm) =>
        fx.CountAsync(org, $"SELECT count(*) FROM audit.audit_event WHERE action = @a AND {Family}", ("a", action), ("p", pm));

    public static Task<long> AuditByKindAsync(TestDatabase fx, Guid org, string action, Guid pm, string kind) =>
        fx.CountAsync(org, $"SELECT count(*) FROM audit.audit_event WHERE action = @a AND actor_kind = @k AND {Family}", ("a", action), ("k", kind), ("p", pm));

    public static Task<string> AuditTextAsync(TestDatabase fx, Guid org, string action, Guid pm) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, $"""
            SELECT coalesce(string_agg(coalesce(old_value::text, '') || ' ' || coalesce(new_value::text, '') || ' ' || coalesce(reason, '') || ' ' || coalesce(entity_id::text, ''), ' | '), '')
            FROM audit.audit_event WHERE action = @a AND {Family}
            """, ("a", action), ("p", pm)));

    /// <summary>Every scheduling.reminder.sent row of the organization as one text (payloads and reasons), and their count.</summary>
    public static async Task<(long Count, string Text)> ReminderAuditAsync(TestDatabase fx, Guid org)
    {
        var count = await fx.CountAsync(org, "SELECT count(*) FROM audit.audit_event WHERE action = @a", ("a", SchedulingEvents.ReminderSent));
        var text = await fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, """
            SELECT coalesce(string_agg(coalesce(old_value::text, '') || ' ' || coalesce(new_value::text, '') || ' ' || coalesce(reason, ''), ' | '), '')
            FROM audit.audit_event WHERE action = @a
            """, ("a", SchedulingEvents.ReminderSent)));
        return (count, text);
    }

    // ------------------------------------------------------------------------------------------- json reads

    public static string? S(JsonObject o, string key) => (string?)o[key];

    public static DateOnly D(JsonObject o, string key) => R1b.ParseDay(o[key]);

    public static DateOnly? Dn(JsonObject o, string key) => o[key] is null ? null : R1b.ParseDay(o[key]);

    public static bool B(JsonObject o, string key) => (bool?)o[key] ?? false;

    public static Guid Gid(JsonObject o, string key) => Guid.Parse((string)o[key]!);

    public static JsonObject[] WithOutcome(IEnumerable<JsonObject> cycles, string outcome) => [.. cycles.Where(x => S(x, "outcome") == outcome)];

    /// <summary>Deactivates a user through the existing users route (reason, row version).</summary>
    public static async Task DeactivateAsync(ApiClient admin, Guid user)
    {
        var u = await R1b.OkAsync(await admin.GetAsync($"/api/v1/users/{user}"), "GET user");
        var res = await admin.PostAsync($"/api/v1/users/{user}/deactivate", new { reason = "Left the company (synthetic)", rowVersion = (int)u["rowVersion"]! });
        Assert.True(res.IsSuccessStatusCode, $"deactivate user: expected 2xx, got {(int)res.StatusCode}: {await res.Content.ReadAsStringAsync()}"); // the route answers 204
    }

    /// <summary>Mutes every channel of the given notification types for the caller (PUT /notifications/preferences).</summary>
    public static async Task<HttpResponseMessage> MuteAsync(ApiClient user, params string[] types)
    {
        var prefs = await R1b.OkAsync(await user.GetAsync("/api/v1/notifications/preferences"), "GET preferences");
        return await user.PutAsync("/api/v1/notifications/preferences", new
        {
            types = types.Select(t => new { typeCode = t, inApp = false, email = false }).ToArray(),
            quietStart = (string?)null, quietEnd = (string?)null, quietDays = Array.Empty<int>(), digest = "none", version = (int)prefs["version"]!,
        });
    }
}
