using System.Globalization;
using System.Net;
using System.Reflection;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Hosting;
using Wrenchwell.Modules.Identity;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run4;
using Wrenchwell.Tests.Integration.Run5;

namespace Wrenchwell.Tests.Integration.Run9;

/// <summary>
/// Run 9 round R1b QA helpers (clocks: PEN-01-AC16 to AC18, PEN-02 to PEN-05, PEN-07, PEN-09 clock half, PEN-10, AM-01 to AM-03), written red
/// first: new routes are JSON over HTTP, new tables SQL text, the new Worker jobs are found by name. Synthetic data only. Reuses R9Calc (C2-C6:
/// routes, bodies, refusal matching, forced audit failure) and R1b (clock template and start bodies, clock reads). QA seams assumed (each once;
/// the Developer honours them or raises them):
/// K1. Time: ONE mutable clock (<see cref="Now"/>) shared by an API host and the job services of these classes (the tests are sequential:
///     xunit parallelizeTestCollections false). A test sets <see cref="Now"/> before it builds its organization and moves it forward to the
///     entry's instants. Users sign in on that host with a TOTP of <see cref="Now"/>; their sessions are then extended to 2099 by set-up SQL
///     (<see cref="KeepSessionsAsync"/>) so moving the clock forward does not expire them. Template versions take their default effective date
///     from the REAL business date (K1b, ServerToday), which precedes every 2027 start. Calendar dates are the entries' fixed 2027 dates.
/// K2. Bodies (camelCase; Developer brief, Gate 3): the version object adds unit "hours", warnLeadHours [], escalationHours [], pauseAllowed,
///     pauseReasonRequired, pauseEventCode, resumeEventCode, pauseExtendsCap, minWaitLength, minWaitUnit ("hours"|"days"), earlyClose
///     ("block"|"reason"); the template adds startEventFilter (object) and repeatEventPolicy. Try it (POST /clocks/templates/try, clocks.administer)
///     takes startAt (instant) beside startLocalDate and answers dueAt and dueLocal. An hour extension request sends newDueAt (instant).
///     A version change: POST /clocks/instances/{clockId}/version-changes {toVersionId, reason}; approve {note, acceptShortening}; reject {note}.
/// K3. Clock read model (deadline view of GET /work-orders/{id}/clocks and GET /clocks/instances[/{id}]): dueAt, dueLocal (site zone text with
///     abbreviation, "yyyy-MM-dd HH:mm ABBR"), siteTzId, remainingSeconds, earliestCloseAt, earlyCloseMode, subjectKind, subjectId, siteId,
///     sourceRunId, lateEntry, status (adds "paused"), pausedTotalDays, pauses [] (pausedAt, resumedAt, reason, daysShifted). GET /clocks/instances
///     answers a JSON array or {items}.
/// K4. Jobs (K505/K506): Wrenchwell.Hosting.HourClockJobs and ClockEventStarterJob, each with static RunInScopeAsync(IServiceScopeFactory, Guid,
///     CancellationToken); the daily day-clock breach is the existing WorkOrderClockJobs. "Two workers" = concurrent invocations in own scopes.
/// K5. Audit rows of a clock carry the clock id as entity_id (Run 4 A2); a pause row's events may carry the pause row id instead: counts look
///     at the clock id OR its pause rows.
/// </summary>
public static class R9Clk
{
    public const string V1 = "/api/v1";
    public const string Wo = V1 + "/work-orders";
    public const string Templates = V1 + "/clocks/templates";
    public const string Instances = V1 + "/clocks/instances";
    public const string VersionChanges = V1 + "/clocks/version-changes";
    public const string ReviewTasks = V1 + "/reviews/tasks";
    public const string ReviewTemplates = V1 + "/reviews/templates";
    public const string Chicago = "America/Chicago";

    public const string Started = "workorders.clock.started";
    public const string Stopped = "workorders.clock.stopped";
    public const string Breached = "workorders.clock.breached";
    public const string Retargeted = "workorders.clock.retargeted";
    public const string Paused = "workorders.clock.paused";
    public const string Resumed = "workorders.clock.resumed";
    public const string Versioned = "clocks.template.versioned";

    public static string Hex(int n = 6) => Guid.NewGuid().ToString("N")[..n];

    public static string Code() => ("qa_" + Guid.NewGuid().ToString("N"))[..20];

    public static DateTimeOffset Utc(int y, int m, int d, int h = 15, int min = 0) => new(y, m, d, h, min, 0, TimeSpan.Zero);

    public static string Day(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static DateOnly D(int y, int m, int d) => new(y, m, d);

    /// <summary>
    /// K1b: the clock-template "today" (default effective date, "not in the past") is BusinessDate.TodayAsync, which reads DateTimeOffset.UtcNow,
    /// NOT the injected IClock (found on disk, Run 4 behaviour kept). Template versions therefore start at the real date; tests that check
    /// effective-date rules use this real business date (America/Chicago test orgs) instead of the mutable clock.
    /// </summary>
    public static DateOnly ServerToday() => SiteDateMath.ToSiteLocalDate(DateTimeOffset.UtcNow, Chicago);

    // ------------------------------------------------------------------------------------------- time (K1)

    private sealed class MutableClock : IClock
    {
        public DateTimeOffset UtcNow { get; set; } = Utc(2027, 4, 10);
    }

    private static readonly MutableClock Clock = new();
    private static readonly object Gate = new();
    private static WebApplicationFactory<Program>? _host;
    private static ServiceProvider? _jobs;

    /// <summary>The instant the API host and the jobs of these classes read as "now".</summary>
    public static DateTimeOffset Now
    {
        get => Clock.UtcNow;
        set => Clock.UtcNow = value;
    }

    public static WebApplicationFactory<Program> Host(TestDatabase fx)
    {
        lock (Gate)
        {
            _ = fx.Api;
            return _host ??= fx.Api.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddSingleton<IClock>(Clock)));
        }
    }

    public static ServiceProvider JobServices
    {
        get
        {
            lock (Gate)
            {
                if (_jobs is not null) return _jobs;
                var services = new ServiceCollection();
                services.AddLogging();
                var problems = services.AddWrenchwell(TestEnvironment.Configuration(), "wrenchwell-tests-run9-clock");
                if (problems.Count > 0) throw new InvalidOperationException("Missing settings: " + string.Join(", ", problems));
                services.AddSingleton<IClock>(Clock);
                _jobs = services.BuildServiceProvider();
                return _jobs;
            }
        }
    }

    /// <summary>The first sign-in with authenticator enrolment on the mutable-clock host (the R9Calc.SignInAsync pattern, the code taken at <see cref="Now"/>).</summary>
    public static async Task<ApiClient> SignInAsync(TestDatabase fx, string org, string email)
    {
        var client = new ApiClient(Host(fx));
        var res = await client.PostAsync("/api/v1/auth/sign-in", new { organization = org, email, password = fx.Password });
        var body = await ApiClient.JsonAsync(res);
        Assert.True(res.StatusCode == HttpStatusCode.OK && (string?)body["status"] == "mfa_enrolment_required", $"sign-in {email}: {(int)res.StatusCode} {body.ToJsonString()}");
        var ticket = (string)body["ticket"]!;
        res = await client.PostAsync("/api/v1/auth/mfa/enrol/start", new { ticket });
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var start = await ApiClient.JsonAsync(res);
        var secret = Base32.Decode(((string)start["manualKey"]!).Replace(" ", string.Empty, StringComparison.Ordinal));
        var code = Totp.Code(secret, Totp.StepAt(Now));
        res = await client.PostAsync("/api/v1/auth/mfa/enrol/confirm", new { ticket, enrolmentId = (string)start["enrolmentId"]!, code });
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"enrol/confirm {email}: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
        return client;
    }

    /// <summary>K1 set-up: every open session of the organization stays valid whatever the test clock says (superuser, triggers off; never asserted).</summary>
    public static Task<int> KeepSessionsAsync(TestDatabase fx, Guid org) =>
        fx.SuperExecWithoutTriggersAsync(
            "UPDATE app.session SET idle_expires_at = '2099-01-01T00:00:00Z', absolute_expires_at = '2099-01-01T00:00:00Z' WHERE org_id = @o AND ended_at IS NULL", ("o", org));

    /// <summary>A user of a baseline role (optionally limited to sites) signed in on the mutable-clock host; sessions kept (K1).</summary>
    public static async Task<(Guid Id, ApiClient Client)> UserAsync(TestDatabase fx, R9Calc.Ctx x, string role, string who, params Guid[] sites)
    {
        var email = $"{who}.{Hex(8)}@{x.O.Org.Code}.test";
        var id = await fx.CreateUserAsync(x.Org, $"{who} {Hex(4)}", email, role, sites.Length == 0 ? null : sites);
        var c = await SignInAsync(fx, x.O.Org.Code, email);
        await KeepSessionsAsync(fx, x.Org);
        return (id, c);
    }

    /// <summary>A user holding a custom role (by id) at <paramref name="sites"/>, signed in on the mutable-clock host.</summary>
    public static async Task<(Guid Id, ApiClient Client)> RoleUserAsync(TestDatabase fx, R9Calc.Ctx x, Guid roleId, string who, params Guid[] sites)
    {
        var email = $"{who}.{Hex(8)}@{x.O.Org.Code}.test";
        var id = await fx.CreateUserWithRoleAsync(x.Org, $"{who} {Hex(4)}", email, roleId, sites.Length == 0 ? null : sites);
        var c = await SignInAsync(fx, x.O.Org.Code, email);
        await KeepSessionsAsync(fx, x.Org);
        return (id, c);
    }

    // ------------------------------------------------------------------------------------------- organizations

    /// <summary>
    /// A fresh organization at <paramref name="at"/> (<see cref="Now"/> is set first): the R9Calc.Ctx shape (administrators A and B, site South in
    /// America/Chicago, a South technician, an administrator limited to Main Plant = the out-of-site user), signed in on the mutable-clock host.
    /// </summary>
    public static async Task<R9Calc.Ctx> CtxAsync(TestDatabase fx, string key, DateTimeOffset at)
    {
        Now = at;
        var safe = new string([.. key.ToLowerInvariant().Select(ch => char.IsAsciiLetterOrDigit(ch) ? ch : '-')]);
        var o = await R2.OrgAsync(fx, "r9c-" + safe[..Math.Min(safe.Length, 16)] + "-" + Hex());
        var org = o.Org.OrgId;
        var south = await fx.CreateSiteAsync(org, "South", "SO");
        await R1b.SetSiteZoneSqlAsync(fx, south, Chicago);
        await R1b.SetSiteZoneSqlAsync(fx, o.Org.SiteId, Chicago);
        var southEmail = $"south.{Hex(8)}@{o.Org.Code}.test";
        await fx.CreateUserAsync(org, "Sol South", southEmail, BaselineRoles.Technician, [south]);
        var mainEmail = $"mainonly.{Hex(8)}@{o.Org.Code}.test";
        await fx.CreateUserAsync(org, "Olga Main", mainEmail, BaselineRoles.Administrator, [o.Org.SiteId]);
        var x = new R9Calc.Ctx(o, south,
            await SignInAsync(fx, o.Org.Code, o.Org.AdminEmail),
            await SignInAsync(fx, o.Org.Code, o.Admin2Email),
            await SignInAsync(fx, o.Org.Code, southEmail),
            await SignInAsync(fx, o.Org.Code, mainEmail));
        await KeepSessionsAsync(fx, org);
        return x;
    }

    // ------------------------------------------------------------------------------------------- work orders

    /// <summary>A draft corrective work order at <paramref name="site"/> (default South) created by administrator A, its creation moved back 800 days so 2027 start instants are not "before the order exists" (Run 4 A4).</summary>
    public static async Task<Guid> OrderAsync(TestDatabase fx, R9Calc.Ctx x, Guid? site = null, string title = "Hot work on mezzanine rail")
    {
        var location = await fx.LocationAsync(x.Org, site ?? x.South, "Bay " + Hex(4));
        var body = new Dictionary<string, object?>
        {
            ["id"] = null, ["title"] = title, ["description"] = "Synthetic QA order (Run 9 R1b)",
            ["typeId"] = await fx.ListValueAsync(x.Org, "Work order type", "corrective"), ["priorityId"] = await fx.ListValueAsync(x.Org, "Work order priority", "routine"),
            ["locationId"] = location, ["assetIds"] = Array.Empty<Guid>(), ["dueDate"] = null, ["estimatedHours"] = null, ["estimatedCost"] = null,
            ["contactUserId"] = null, ["plannedWork"] = null, ["occurredAt"] = null, ["lateReason"] = null,
        };
        var res = await x.AdminA.PostAsync(Wo, body);
        var view = await R9Calc.OkAsync(res, "create work order");
        var wo = R9Calc.Id(view);
        await R1b.BackdateOrderAsync(fx, wo, 800);
        return wo;
    }

    // ------------------------------------------------------------------------------------------- templates (K2)

    /// <summary>A template version body with every Run 4 and Run 9 field (defaults: no warnings, no pause, no minimum wait, effective from the clock's date).</summary>
    public static Dictionary<string, object?> Version(int length, string unit = "days", string kind = "duration", int? capDays = null, string capAnchor = "start",
        int? fixedMonth = null, int? fixedDay = null, int fixedYearOffset = 0, DateOnly? effectiveFrom = null, int[]? warnLeadHours = null, int[]? escalationHours = null,
        Guid? escalationRoleId = null, int extensionMaxCount = 0, int? extensionCapDays = null, bool pauseAllowed = false, bool pauseReasonRequired = true,
        string? pauseEventCode = null, string? resumeEventCode = null, bool pauseExtendsCap = false, int? minWaitLength = null, string? minWaitUnit = null,
        string? earlyClose = null, string? citation = "fixture") => new()
    {
        ["kind"] = kind, ["unit"] = unit, ["length"] = length, ["capDays"] = capDays, ["capAnchor"] = capAnchor, ["fixedMonth"] = fixedMonth, ["fixedDay"] = fixedDay,
        ["fixedYearOffset"] = fixedYearOffset, ["startDayCounts"] = false, ["endInclusive"] = true, ["roll"] = "none", ["citation"] = citation,
        ["effectiveFrom"] = effectiveFrom is { } e ? Day(e) : null, ["warnLeadDays"] = Array.Empty<int>(), ["escalationRoleId"] = escalationRoleId,
        ["extensionMaxCount"] = extensionMaxCount, ["extensionCapDays"] = extensionCapDays,
        ["warnLeadHours"] = warnLeadHours ?? [], ["escalationHours"] = escalationHours ?? [],
        ["pauseAllowed"] = pauseAllowed, ["pauseReasonRequired"] = pauseReasonRequired, ["pauseEventCode"] = pauseEventCode, ["resumeEventCode"] = resumeEventCode,
        ["pauseExtendsCap"] = pauseExtendsCap, ["minWaitLength"] = minWaitLength, ["minWaitUnit"] = minWaitUnit, ["earlyClose"] = earlyClose,
    };

    public static Dictionary<string, object?> TemplateBody(Dictionary<string, object?> version, string? code = null, bool regulated = false, string? startEventCode = null,
        object? startEventFilter = null, string? repeatEventPolicy = null, Guid? next = null) => new()
    {
        ["id"] = Guid.CreateVersion7(), ["code"] = code ?? Code(), ["name"] = "QA R1b clock " + Hex(4), ["regulated"] = regulated, ["startEventCode"] = startEventCode,
        ["nextTemplateId"] = next, ["version"] = version, ["reason"] = "QA R1b template", ["startEventFilter"] = startEventFilter, ["repeatEventPolicy"] = repeatEventPolicy,
    };

    public static Task<HttpResponseMessage> CreateTemplateAsync(ApiClient admin, Dictionary<string, object?> body) => admin.PostAsync(Templates, body);

    public static async Task<JsonObject> TemplateAsync(ApiClient admin, Dictionary<string, object?> version, string? code = null, bool regulated = false, string? startEventCode = null,
        object? startEventFilter = null, string? repeatEventPolicy = null) =>
        await R1b.CreatedAsync(await CreateTemplateAsync(admin, TemplateBody(version, code, regulated, startEventCode, startEventFilter, repeatEventPolicy)), "create clock template");

    public static async Task<JsonObject> GetTemplateAsync(ApiClient c, Guid template) => await R1b.OkAsync(await c.GetAsync($"{Templates}/{template}"), "GET template");

    public static async Task<HttpResponseMessage> PublishAsync(ApiClient admin, Guid template, Dictionary<string, object?> version, string reason = "Pack rule update")
    {
        var t = await GetTemplateAsync(admin, template);
        return await admin.PostAsync($"{Templates}/{template}/versions", new Dictionary<string, object?> { ["version"] = version, ["reason"] = reason, ["rowVersion"] = (int)t["rowVersion"]! });
    }

    /// <summary>The id of version <paramref name="n"/> of a template (from its versions list, selected by number).</summary>
    public static async Task<Guid> VersionIdAsync(ApiClient c, Guid template, int n) =>
        R1b.Id(R1b.Items(await GetTemplateAsync(c, template), "versions").Single(v => (int)v["version"]! == n));

    // ------------------------------------------------------------------------------------------- clocks (K3)

    public static async Task<JsonObject> StartOkAsync(ApiClient c, Guid wo, Guid template, DateTimeOffset startAt, string? startEventRef = null, DateOnly? second = null)
    {
        var res = await R1b.StartClockAsync(c, wo, template, startAt, startEventRef, second);
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode is HttpStatusCode.Created or HttpStatusCode.OK, $"start clock: expected 201, got {(int)res.StatusCode}: {text}");
        return (JsonNode.Parse(text) as JsonObject)!;
    }

    public static async Task<JsonObject> DeadlineAsync(ApiClient c, Guid wo, Guid clock) => R1b.DeadlineOf(await R1b.ClocksAsync(c, wo), clock);

    public static async Task<JsonObject> InstanceAsync(ApiClient c, Guid clock) => await R1b.OkAsync(await c.GetAsync($"{Instances}/{clock}"), $"GET clock instance {clock}");

    public static Task<JsonObject[]> InstancesAsync(ApiClient c, string query = "") => R9Calc.ListAsync(c, Instances + query);

    public static Task<HttpResponseMessage> PauseAsync(ApiClient c, Guid wo, Guid clock, string? reason, string? op = null) =>
        R9Calc.OpPostAsync(c, $"{Wo}/{wo}/clocks/{clock}/pause", new Dictionary<string, object?> { ["reason"] = reason }, op);

    public static Task<HttpResponseMessage> ResumeAsync(ApiClient c, Guid wo, Guid clock, string? reason = "Appliance back in service", string? op = null) =>
        R9Calc.OpPostAsync(c, $"{Wo}/{wo}/clocks/{clock}/resume", new Dictionary<string, object?> { ["reason"] = reason }, op);

    public static Task<HttpResponseMessage> SubjectPauseAsync(ApiClient c, Guid clock, string? reason, string verb = "pause") =>
        R9Calc.OpPostAsync(c, $"{Instances}/{clock}/{verb}", new Dictionary<string, object?> { ["reason"] = reason });

    public static Task<HttpResponseMessage> CloseAsync(ApiClient c, Guid wo, Guid clock, string? reason) => R1b.CloseClockAsync(c, wo, clock, reason);

    public static Task<HttpResponseMessage> ExtendAtAsync(ApiClient c, Guid wo, Guid clock, DateTimeOffset newDueAt, string? reason) =>
        c.PostAsync($"{Wo}/{wo}/clocks/{clock}/extensions", new Dictionary<string, object?> { ["newDueAt"] = newDueAt, ["newDueLocalDate"] = null, ["reason"] = reason });

    public static Task<HttpResponseMessage> ProposeAsync(ApiClient c, Guid clock, Guid toVersionId, string? reason = "Pack rule update") =>
        R9Calc.OpPostAsync(c, $"{Instances}/{clock}/version-changes", new Dictionary<string, object?> { ["toVersionId"] = toVersionId, ["reason"] = reason });

    public static Task<HttpResponseMessage> ApproveChangeAsync(ApiClient c, Guid change, string? note = "Checked against the pack bulletin", bool? acceptShortening = null) =>
        R9Calc.OpPostAsync(c, $"{VersionChanges}/{change}/approve", new Dictionary<string, object?> { ["note"] = note, ["acceptShortening"] = acceptShortening });

    public static Task<HttpResponseMessage> RejectChangeAsync(ApiClient c, Guid change, string? note = "Keep the rule the job started under") =>
        R9Calc.OpPostAsync(c, $"{VersionChanges}/{change}/reject", new Dictionary<string, object?> { ["note"] = note });

    public static Task<JsonObject> ClockRowAsync(TestDatabase fx, Guid org, Guid clock) => R1b.ClockRowAsync(fx, org, clock);

    public static DateTimeOffset Instant(JsonNode? n) => DateTimeOffset.Parse((string)n!, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);

    public static DateOnly LocalDate(JsonNode? n) => R1b.ParseDay(n);

    /// <summary>Audit rows of <paramref name="action"/> about the clock or one of its pause rows (K5).</summary>
    public static Task<long> ClockAuditAsync(TestDatabase fx, Guid org, string action, Guid clock) =>
        fx.CountAsync(org, """
            SELECT count(*) FROM audit.audit_event WHERE action = @a
            AND (entity_id = @c OR entity_id IN (SELECT id FROM app.work_order_clock_pause WHERE clock_id = @c)
                 OR entity_id IN (SELECT id FROM app.work_order_clock_extension WHERE clock_id = @c)
                 OR entity_id IN (SELECT id FROM app.work_order_clock_correction WHERE clock_id = @c))
            """, ("a", action), ("c", clock));

    /// <summary>The old and new values (and reason) of the audit rows of <paramref name="action"/> about the clock, one string.</summary>
    public static Task<string> ClockAuditTextAsync(TestDatabase fx, Guid org, string action, Guid clock) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, """
            SELECT coalesce(string_agg(coalesce(old_value::text, '') || ' ' || coalesce(new_value::text, '') || ' ' || coalesce(reason, '') || ' ' || actor_kind, ' | '), '')
            FROM audit.audit_event WHERE action = @a AND entity_id = @c
            """, ("a", action), ("c", clock)));

    // ------------------------------------------------------------------------------------------- Worker jobs (K4)

    public static Type? JobType(string name) => typeof(OrganizationJobs).Assembly.GetTypes().FirstOrDefault(t => t.IsClass && t.Name == name);

    /// <summary>Runs the Worker job <paramref name="name"/> for one organization at <paramref name="at"/> (the clock is set), <paramref name="times"/> concurrent invocations.</summary>
    public static async Task JobAsync(string name, Guid org, DateTimeOffset at, int times = 1)
    {
        var type = JobType(name);
        Assert.True(type is not null, $"the Worker job {name} does not exist yet (Run 9 R1b, K506: Wrenchwell.Hosting, registered in OrganizationJobs)");
        var run = type!.GetMethod("RunInScopeAsync", BindingFlags.Public | BindingFlags.Static, [typeof(IServiceScopeFactory), typeof(Guid), typeof(CancellationToken)]);
        Assert.True(run is not null, $"{name} has a static RunInScopeAsync(IServiceScopeFactory, Guid, CancellationToken)");
        Now = at;
        var scopes = JobServices.GetRequiredService<IServiceScopeFactory>();
        await Task.WhenAll(Enumerable.Range(0, times).Select(_ => Task.Run(() => (Task)run!.Invoke(null, [scopes, org, CancellationToken.None])!)));
    }

    public static Task HourJobAsync(Guid org, DateTimeOffset at, int times = 1) => JobAsync("HourClockJobs", org, at, times);

    public static Task StarterAsync(Guid org, DateTimeOffset at, int times = 1) => JobAsync("ClockEventStarterJob", org, at, times);

    /// <summary>The existing day-clock job (the daily breach, Run 3/4 WorkOrderClockJobs) at <paramref name="at"/>.</summary>
    public static Task DailyBreachAsync(Guid org, DateTimeOffset at) => JobAsync("WorkOrderClockJobs", org, at);

    /// <summary>Resets the starter cursor of an organization (a "retry after a crash"; set-up SQL, never asserted).</summary>
    public static Task<int> ResetCursorAsync(TestDatabase fx, Guid org) =>
        fx.SuperExecWithoutTriggersAsync("UPDATE app.clock_event_cursor SET last_occurred_at = NULL, last_audit_id = NULL WHERE org_id = @o", ("o", org));

    // ------------------------------------------------------------------------------------------- the 404 parity check

    /// <summary>The 404 body of an unknown clock instance id (problem type urn:wrenchwell:problem:not-found; the product body has no "not_found" text).</summary>
    public static async Task<string> UnknownClockBodyAsync(ApiClient c)
    {
        var body = await Inv.NotFoundBodyAsync(await c.GetAsync($"{Instances}/{Guid.CreateVersion7()}"), "unknown clock id");
        Assert.Contains("urn:wrenchwell:problem:not-found", body, StringComparison.Ordinal);
        return body;
    }
}
