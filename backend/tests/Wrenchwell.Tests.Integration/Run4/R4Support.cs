using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Hosting;
using Wrenchwell.Modules.Scheduling.Contracts;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;

namespace Wrenchwell.Tests.Integration.Run4;

/// <summary>
/// Run 4 R4 QA helpers (R3 leftovers K47-K56; meter triggers PMS-04/PMS-20, event triggers PMS-05, parts PMS-17, CSV import/export PMS-18;
/// forks K47-K61 in dev_scratch\briefs\r4_forks.md; contracts PmR4Contracts.cs and the R4 additions in PmContracts.cs). Everything new is
/// reached through HTTP (JSON camelCase of the contracts; JsonNode where no C# DTO exists), SQL text (M049 column names) or reflection, so
/// the project compiles before the round exists and the tests fail at run time (red). Assumptions encoded once here (QA; the Developer
/// rules at Gate 4 if they differ), on top of G1-G6 (R3Support) and B1-B5 (R2Support):
/// R1. Meter and event trigger params are camelCase JSON keys of PmTriggerInput.Params: meterId, intervalValue, countFrom, leadValue,
///     suppressWhileOpen (meter, spec 5.2) and eventCode (event, spec 5.3, a key of <see cref="PmEventCodes.AuditEventOf"/>). One constant
///     each below, so a different spelling is a one-line change.
/// R2. The parts port is observed by swapping <see cref="IPmPartsEvents"/> for <see cref="RecordingPartsEvents"/> in (a) a job service
///     provider of its own (sweeps: <see cref="SweepAsync"/>) and (b) an API host of its own (<see cref="PartsHost"/>, the R1bQa.ShiftHost
///     pattern) whose users sign in on that host (<see cref="PartsUserAsync"/>). Events are filtered by PM id, never cleared.
/// R3. The K50 corrected completion is filed through the Run 3 addendum route (POST /work-orders/{id}/addenda) with targetKind "field",
///     fieldName <see cref="CompletionField"/> and newValue the corrected completion instant (ISO 8601 with offset).
/// R4. PM CSV import is multipart/form-data with the file in the part named <see cref="ImportFilePart"/>; preview answers 200 or 201 with
///     PmImportReport; commit answers 200 with PmImportReport (state committed). The CSV header is the export's header: tests read the
///     header of an export and address columns by name through <see cref="Csv.Col"/> (tolerant to snake_case / camelCase / spaces), so
///     the column set is the Developer's.
/// R5. Every sweeping test owns its organization (G1); meter readings are posted with observed times in the recent past, ascending, after
///     the PM is activated and a first sweep has run (the cursor exists before the readings it must consume).
/// </summary>
public static class R4Pm
{
    public const string Pm = R2Pm.Pm;
    public const string Chicago = R1b.Chicago;

    // ------------------------------------------------------------------------------------------- R1 trigger param keys

    public const string PMeterId = "meterId";
    public const string PInterval = "intervalValue";
    public const string PCountFrom = "countFrom";
    public const string PLead = "leadValue";
    public const string PSuppress = "suppressWhileOpen";
    public const string PEventCode = "eventCode";

    /// <summary>R3: the addendum field name of a corrected completion instant (camelCase like the existing "estimatedCost").</summary>
    public const string CompletionField = "completedAt";

    /// <summary>R4: the multipart part name of the import file.</summary>
    public const string ImportFilePart = "file";

    // ------------------------------------------------------------------------------------------- R2 the recording parts adapter

    /// <summary>Records every call of the parts port (thread-safe; never cleared: tests filter by PM id).</summary>
    public sealed class RecordingPartsEvents : IPmPartsEvents
    {
        public ConcurrentQueue<(string Kind, object Payload)> Calls { get; } = new();

        public Task PartsPlannedAsync(PartsPlanned e, CancellationToken ct = default) => Add("planned", e);

        public Task PmSuspendedAsync(PmInstancesChanged e, CancellationToken ct = default) => Add("suspended", e);

        public Task PmRetiredAsync(PmInstancesChanged e, CancellationToken ct = default) => Add("retired", e);

        public Task PmRescheduledAsync(PmRescheduled e, CancellationToken ct = default) => Add("rescheduled", e);

        public Task OrderReleasedAsync(PmOrderReleased e, CancellationToken ct = default) => Add("released", e);

        private Task Add(string kind, object payload)
        {
            Calls.Enqueue((kind, payload));
            return Task.CompletedTask;
        }
    }

    public static readonly RecordingPartsEvents Parts = new();

    public static PartsPlanned[] Planned(Guid pm) => [.. Parts.Calls.Where(c => c.Kind == "planned").Select(c => (PartsPlanned)c.Payload).Where(p => p.PmScheduleId == pm)];

    public static PmInstancesChanged[] Suspended(Guid pm) =>
        [.. Parts.Calls.Where(c => c.Kind == "suspended").Select(c => (PmInstancesChanged)c.Payload).Where(p => p.PmScheduleId == pm)];

    public static PmInstancesChanged[] Retired(Guid pm) =>
        [.. Parts.Calls.Where(c => c.Kind == "retired").Select(c => (PmInstancesChanged)c.Payload).Where(p => p.PmScheduleId == pm)];

    public static PmRescheduled[] Rescheduled(Guid pm) =>
        [.. Parts.Calls.Where(c => c.Kind == "rescheduled").Select(c => (PmRescheduled)c.Payload).Where(p => p.PmScheduleId == pm)];

    public static PmOrderReleased[] Released(Guid pm) =>
        [.. Parts.Calls.Where(c => c.Kind == "released").Select(c => (PmOrderReleased)c.Payload).Where(p => p.PmScheduleId == pm)];

    private static readonly object Gate = new();
    private static WebApplicationFactory<Program>? _host;
    private static ServiceProvider? _jobs;

    /// <summary>The API host whose IPmPartsEvents is <see cref="Parts"/> and whose IClock is the shared shifted clock (R2).</summary>
    public static WebApplicationFactory<Program> PartsHost(TestDatabase fx)
    {
        lock (Gate)
        {
            _ = fx.Api;
            return _host ??= fx.Api.WithWebHostBuilder(b => b.ConfigureTestServices(s =>
            {
                s.AddSingleton<IClock>(R1bQa.Shifted);
                s.AddSingleton<IPmPartsEvents>(Parts);
            }));
        }
    }

    /// <summary>A new user of a baseline role (optionally limited to sites) signed in on <see cref="PartsHost"/>.</summary>
    public static async Task<R3bQa.U> PartsUserAsync(TestDatabase fx, R2Pm.Ctx c, string role, string who, params Guid[] sites)
    {
        var email = $"{who}.{Guid.NewGuid():N}"[..24].ToLowerInvariant() + $"@{c.X.O.Org.Code}.test";
        var name = $"{who} {Guid.NewGuid().ToString("N")[..4]}";
        var id = await fx.CreateUserAsync(c.Org, name, email, WoQa.Roles(role), sites.Length == 0 ? null : sites);
        var client = await ApiClient.SignInWithEnrolmentAsync(PartsHost(fx), c.X.O.Org.Code, email, fx.Password);
        return new R3bQa.U(id, client, name, email);
    }

    private static ServiceProvider Jobs
    {
        get
        {
            lock (Gate)
            {
                if (_jobs is not null) return _jobs;
                var services = new ServiceCollection();
                services.AddLogging(b => b.SetMinimumLevel(LogLevel.Trace).AddFilter("Microsoft", LogLevel.Warning).AddFilter("Npgsql", LogLevel.Warning).AddProvider(R3Pm.Logs));
                var problems = services.AddWrenchwell(TestEnvironment.Configuration(), "wrenchwell-tests-r4-pm");
                if (problems.Count > 0) throw new InvalidOperationException("Missing settings: " + string.Join(", ", problems));
                services.AddSingleton<IClock>(R1bQa.Shifted);
                services.AddSingleton<IPmPartsEvents>(Parts);
                _jobs = services.BuildServiceProvider();
                return _jobs;
            }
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

    private static async Task<PmSweepResult?> InvokeSweepAsync(Guid org)
    {
        var type = FindType("PmGenerationJobs");
        Assert.True(type is not null, "PmGenerationJobs does not exist (PM spec 7.2)");
        var method = type!.GetMethod("RunForOrganizationAsync", BindingFlags.Public | BindingFlags.Instance, [typeof(Guid), typeof(bool), typeof(CancellationToken)]);
        Assert.True(method is not null, "PmGenerationJobs has no RunForOrganizationAsync(Guid, bool, CancellationToken)");
        await using var scope = Jobs.CreateAsyncScope(); // a new scope per call: a "restart" is a new scope
        var job = scope.ServiceProvider.GetService(type) ?? ActivatorUtilities.CreateInstance(scope.ServiceProvider, type);
        var task = (Task)method!.Invoke(job, [org, true, CancellationToken.None])!;
        await task;
        return task.GetType().IsGenericType ? task.GetType().GetProperty("Result")?.GetValue(task) as PmSweepResult : null;
    }

    /// <summary>One forced PM sweep of one organization with the clock at <paramref name="at"/> (null = now), the parts port recorded (R2).</summary>
    public static async Task<PmSweepResult?> SweepAsync(Guid org, DateTimeOffset? at = null)
    {
        R1bQa.Shifted.Shift = at is { } a ? a - DateTimeOffset.UtcNow : TimeSpan.Zero;
        try
        {
            return await InvokeSweepAsync(org);
        }
        finally
        {
            R1bQa.Shifted.Shift = TimeSpan.Zero;
        }
    }

    /// <summary>Two sweeps of the same organization at once from two scopes (two workers).</summary>
    public static async Task<PmSweepResult?[]> SweepConcurrentlyAsync(Guid org) => await Task.WhenAll(InvokeSweepAsync(org), InvokeSweepAsync(org));

    // ------------------------------------------------------------------------------------------- rule data

    public static Task<int> RuleIntAsync(TestDatabase fx, Guid org, string key) =>
        fx.RunAsync(org, async sp => await sp.GetRequiredService<RuleLookup>().IntAsync(PmRuleKeys.RuleSet, key));

    // ------------------------------------------------------------------------------------------- bodies

    public static Dictionary<string, object?> MeterTrigger(Guid meter, decimal interval, string? countFrom = null, bool? suppressWhileOpen = null, decimal? leadValue = null) => new()
    {
        ["id"] = null, ["kind"] = "meter", ["calendar"] = null, ["active"] = true,
        ["params"] = new Dictionary<string, object?>
        {
            [PMeterId] = meter, [PInterval] = interval, [PCountFrom] = countFrom, [PLead] = leadValue, [PSuppress] = suppressWhileOpen,
        },
    };

    public static Dictionary<string, object?> EventTrigger(string code) => new()
    {
        ["id"] = null, ["kind"] = "event", ["calendar"] = null, ["active"] = true, ["params"] = new Dictionary<string, object?> { [PEventCode] = code },
    };

    /// <summary>A non-regulated PM body on one asset whose triggers are exactly <paramref name="triggers"/> (lead 14 unless given).</summary>
    public static Dictionary<string, object?> BodyWith(R2Pm.Ctx c, Guid asset, IEnumerable<Dictionary<string, object?>> triggers, int lead = 14, Guid? site = null, Guid? team = null)
    {
        var input = R2Pm.Input(c, targets: [R2Pm.AssetTarget(asset, site ?? c.Site)], triggers: triggers);
        input["leadTimeDays"] = lead;
        input["assigneeTeamId"] = team;
        return input;
    }

    public static Dictionary<string, object?> PartLine(string description, decimal quantity, string unit, string? itemCode = null, Guid? id = null) => new()
    {
        ["id"] = id, ["itemCode"] = itemCode, ["description"] = description, ["quantity"] = quantity, ["unit"] = unit,
    };

    /// <summary>The meter trigger id of a PM view (the one trigger of kind meter).</summary>
    public static Guid MeterTriggerId(JsonObject view) => R1b.Id(R2Pm.TriggersOf(view).Single(t => (string?)t["kind"] == "meter"));

    public static Guid TriggerIdOf(JsonObject view, string kind) => R1b.Id(R2Pm.TriggersOf(view).Single(t => (string?)t["kind"] == kind));

    // ------------------------------------------------------------------------------------------- meters (Meters module API, read only for R4)

    public static Task<Guid> HoursUnitAsync(TestDatabase fx, Guid org) => fx.ListValueAsync(org, "Meter unit", "hours");

    /// <summary>A cumulative hour meter on the asset (optional rollover value); the name is unique per call.</summary>
    public static async Task<(Guid Meter, string Name)> MeterAsync(TestDatabase fx, R2Pm.Ctx c, Guid asset, decimal? rollover = null, ApiClient? as_ = null)
    {
        var name = "Run hours " + Guid.NewGuid().ToString("N")[..6];
        var id = await R5Meters.CreateMeterAsync(as_ ?? c.Admin, asset, R5Meters.Meter(name, await HoursUnitAsync(fx, c.Org), rollover: rollover));
        return (id, name);
    }

    /// <summary>Posts one accepted reading (201) and returns the result body (readingId, outcome, flags, current, rollover).</summary>
    public static Task<JsonObject> ReadAsync(ApiClient c, Guid meter, decimal value, DateTimeOffset at, string? key = null) => R5Meters.ReadAsync(c, meter, value, at, key);

    public static Guid ReadingId(JsonObject r) => Guid.Parse((string)r["readingId"]!);

    public static string[] Flags(JsonObject r) => r["flags"]?.AsArray().Select(f => (string)f!).ToArray() ?? [];

    public static Task<HttpResponseMessage> ResolveAsync(ApiClient c, Guid reading, string reason, decimal? correctedValue = null, string? note = "QA resolution (synthetic)") =>
        c.PostAsync($"/api/v1/meter-readings/{reading}/resolve", new { reason, correctedValue, note });

    public static Task<HttpResponseMessage> CorrectAsync(ApiClient c, Guid reading, decimal value, string note = "Digits swapped at entry (synthetic)") =>
        c.PostAsync($"/api/v1/meter-readings/{reading}/correct", new { value, note });

    public static async Task<HttpResponseMessage> ReplaceMeterAsync(ApiClient c, Guid meter, DateTimeOffset replacedAt, decimal initialValue = 0m, string reason = "Hour meter failed and was swapped (synthetic)")
    {
        var rv = (int)(await R5Meters.SummaryAsync(c, meter))["rowVersion"]!;
        return await c.PostAsync($"/api/v1/meters/{meter}/replace", new { replacedAt, initialValue, reason, rowVersion = rv });
    }

    /// <summary>Imports readings through the Run 1 import framework (kind meter_readings): staged, then committed.</summary>
    public static async Task<JsonObject> ImportReadingsAsync(ApiClient c, string assetTag, string meterName, params (string Key, decimal Value, DateTimeOffset At)[] rows)
    {
        var sb = new StringBuilder("external_key,asset_tag,meter_name,observed_at,value,unit\n");
        foreach (var r in rows)
            sb.Append(CultureInfo.InvariantCulture, $"{r.Key},{assetTag},{meterName},{r.At.ToUniversalTime():yyyy-MM-ddTHH:mm:ssZ},{r.Value.ToString(CultureInfo.InvariantCulture)},hours\n");
        var staged = await R5Imports.StageAsync(c, "meter_readings", sb.ToString(), "readings.csv");
        return await R5Imports.CommitAsync(c, R5Imports.Id(staged));
    }

    // ------------------------------------------------------------------------------------------- R4 routes

    public static Task<HttpResponseMessage> MeterForecastAsync(ApiClient c, Guid pm) => c.GetAsync($"{Pm}/{pm}/meter-forecast");

    public static async Task<JsonObject[]> MeterForecastOkAsync(ApiClient c, Guid pm) => R1b.Items(await R1b.OkAsync(await MeterForecastAsync(c, pm), "GET meter forecast"));

    public static Task<HttpResponseMessage> PartsForecastAsync(ApiClient c, int days) => c.GetAsync($"{Pm}/parts-forecast?days={days}");

    public static async Task<JsonObject> PartsForecastOkAsync(ApiClient c, int days) => await R1b.OkAsync(await PartsForecastAsync(c, days), $"GET parts forecast {days}");

    public static Task<HttpResponseMessage> SkipGroupAsync(ApiClient c, Guid cycle, string? reason) =>
        c.PostAsync($"{Pm}/cycles/{cycle}/skip-group", new Dictionary<string, object?> { ["reason"] = reason });

    public static Task<HttpResponseMessage> ExportAsync(ApiClient c, string? q = null, string? state = null)
    {
        var parts = new List<string>();
        if (q is not null) parts.Add("q=" + Uri.EscapeDataString(q));
        if (state is not null) parts.Add("state=" + Uri.EscapeDataString(state));
        return c.GetAsync($"{Pm}/export" + (parts.Count == 0 ? string.Empty : "?" + string.Join("&", parts)));
    }

    /// <summary>GET export answered 200 text/csv; returns the file text.</summary>
    public static async Task<string> ExportOkAsync(ApiClient c, string? q = null, string? state = null)
    {
        var res = await ExportAsync(c, q, state);
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"export: expected 200, got {(int)res.StatusCode}: {text}");
        Assert.True(res.Content.Headers.ContentType?.MediaType == "text/csv", $"export: expected text/csv, got {res.Content.Headers.ContentType}");
        return text;
    }

    public static Task<HttpResponseMessage> PreviewAsync(ApiClient c, string csv, string fileName = "pm-import.csv")
    {
        var content = new MultipartFormDataContent();
        var file = new ByteArrayContent(Encoding.UTF8.GetBytes(csv));
        file.Headers.ContentType = new MediaTypeHeaderValue("text/csv");
        content.Add(file, ImportFilePart, fileName);
        return c.PostAsync($"{Pm}/import/preview", content);
    }

    public static async Task<JsonObject> PreviewOkAsync(ApiClient c, string csv, string fileName = "pm-import.csv") =>
        await R3Pm.OkOrCreatedAsync(await PreviewAsync(c, csv, fileName), "import preview");

    public static Task<HttpResponseMessage> CommitAsync(ApiClient c, Guid batch) => c.PostAsync($"{Pm}/import/{batch}/commit", new Dictionary<string, object?>());

    public static async Task<JsonObject> CommitOkAsync(ApiClient c, Guid batch) => await R1b.OkAsync(await CommitAsync(c, batch), "import commit");

    public static Guid BatchId(JsonObject report) => Guid.Parse((string)report["batchId"]!);

    public static int N(JsonObject o, string key) => (int?)o[key] ?? 0;

    public static JsonObject[] Errors(JsonObject report) => R1b.Items(report, "errors");

    // ------------------------------------------------------------------------------------------- database reads (ww_app in the org's scope)

    private static async Task<JsonObject[]> RowsAsync(TestDatabase fx, Guid org, string sql, params (string Name, object? Value)[] p) =>
        [.. (await fx.AsAppAsync(org, c => Sql.RowsAsync(c, sql, p))).Select(t => (JsonNode.Parse(t) as JsonObject)!)];

    public static Task<JsonObject[]> InstanceMetersAsync(TestDatabase fx, Guid org, Guid instance) =>
        RowsAsync(fx, org, "SELECT to_jsonb(m)::text FROM app.pm_instance_meter m WHERE instance_id = @i ORDER BY created_at", ("i", instance));

    public static Task<JsonObject[]> CursorAsync(TestDatabase fx, Guid org, string source) =>
        RowsAsync(fx, org, "SELECT to_jsonb(x)::text FROM app.pm_source_cursor x WHERE source = @s", ("s", source));

    public static Task<JsonObject[]> PartLineRowsAsync(TestDatabase fx, Guid org, Guid pm) =>
        RowsAsync(fx, org, "SELECT to_jsonb(x)::text FROM app.pm_part_line x WHERE pm_schedule_id = @p ORDER BY created_at", ("p", pm));

    public static Task<JsonObject[]> OrderPartLinesAsync(TestDatabase fx, Guid org, Guid wo) =>
        RowsAsync(fx, org, "SELECT to_jsonb(x)::text FROM app.work_order_part_line x WHERE work_order_id = @w ORDER BY created_at", ("w", wo));

    /// <summary>Work order part lines on every order of a PM (the "never early" check).</summary>
    public static Task<long> PmOrderPartLineCountAsync(TestDatabase fx, Guid org, Guid pm) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.work_order_part_line l JOIN app.work_order w ON w.org_id = l.org_id AND w.id = l.work_order_id WHERE w.pm_schedule_id = @p", ("p", pm));

    public static Task<JsonObject[]> ImportBatchAsync(TestDatabase fx, Guid org, Guid batch) =>
        RowsAsync(fx, org, "SELECT to_jsonb(x)::text FROM app.pm_import_batch x WHERE id = @b", ("b", batch));

    public static Task<long> SchedulesByNamePrefixAsync(TestDatabase fx, Guid org, string prefix) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.pm_schedule WHERE name LIKE @n", ("n", "%" + prefix + "%"));

    public static Task<JsonObject[]> SchedulesByNameAsync(TestDatabase fx, Guid org, string name) =>
        RowsAsync(fx, org, "SELECT to_jsonb(p)::text FROM app.pm_schedule p WHERE name = @n", ("n", name));

    public static Task<JsonObject[]> ProposalsOfAsync(TestDatabase fx, Guid org, Guid pm) =>
        RowsAsync(fx, org, "SELECT to_jsonb(x)::text FROM app.pm_change_proposal x WHERE pm_schedule_id = @p ORDER BY created_at", ("p", pm));

    /// <summary>The id of the newest audit row of <paramref name="action"/> on <paramref name="entity"/> (the event trigger's cycle key source).</summary>
    public static Task<Guid> AuditRowIdAsync(TestDatabase fx, Guid org, string action, Guid entity) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM audit.audit_event WHERE action = @a AND entity_id = @e ORDER BY seq DESC LIMIT 1", ("a", action), ("e", entity)));

    /// <summary>Count and text (payloads, reason, actor kind) of every scheduling.export.created row of the organization.</summary>
    public static async Task<(long Count, string Text)> ExportAuditAsync(TestDatabase fx, Guid org)
    {
        var count = await fx.CountAsync(org, "SELECT count(*) FROM audit.audit_event WHERE action = @a", ("a", SchedulingEvents.ExportCreated));
        var text = await fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, """
            SELECT coalesce(string_agg(coalesce(old_value::text, '') || ' ' || coalesce(new_value::text, '') || ' ' || coalesce(reason, '') || ' ' || actor_kind, ' | ' ORDER BY seq), '')
            FROM audit.audit_event WHERE action = @a
            """, ("a", SchedulingEvents.ExportCreated)));
        return (count, text);
    }

    /// <summary>The newest scheduling.export.created row's payload text.</summary>
    public static Task<string> LastExportAuditAsync(TestDatabase fx, Guid org) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, """
            SELECT coalesce((SELECT coalesce(old_value::text, '') || ' ' || coalesce(new_value::text, '') || ' ' || coalesce(reason, '')
                             FROM audit.audit_event WHERE action = @a ORDER BY seq DESC LIMIT 1), '')
            """, ("a", SchedulingEvents.ExportCreated)));

    public static Task<long> PmAuditCountAsync(TestDatabase fx, Guid org, string action) =>
        fx.CountAsync(org, "SELECT count(*) FROM audit.audit_event WHERE action = @a", ("a", action));

    public static decimal Dec(JsonNode? n) => n is null ? throw new InvalidOperationException("null number") : decimal.Parse(n.ToJsonString().Trim('"'), CultureInfo.InvariantCulture);

    public static decimal? DecN(JsonNode? n) => n is null ? null : Dec(n);

    // ------------------------------------------------------------------------------------------- CSV

    /// <summary>A minimal RFC 4180 reader/writer for the tests (quotes, doubled quotes, CRLF or LF).</summary>
    public static class Csv
    {
        public static List<string[]> Parse(string text)
        {
            var rows = new List<string[]>();
            var row = new List<string>();
            var cell = new StringBuilder();
            var quoted = false;
            if (text.Length > 0 && text[0] == '﻿') text = text[1..];
            for (var i = 0; i < text.Length; i++)
            {
                var ch = text[i];
                if (quoted)
                {
                    if (ch == '"' && i + 1 < text.Length && text[i + 1] == '"')
                    {
                        cell.Append('"');
                        i++;
                    }
                    else if (ch == '"') quoted = false;
                    else cell.Append(ch);
                    continue;
                }

                switch (ch)
                {
                    case '"':
                        quoted = true;
                        break;
                    case ',':
                        row.Add(cell.ToString());
                        cell.Clear();
                        break;
                    case '\r':
                        break;
                    case '\n':
                        row.Add(cell.ToString());
                        cell.Clear();
                        rows.Add([.. row]);
                        row.Clear();
                        break;
                    default:
                        cell.Append(ch);
                        break;
                }
            }

            if (cell.Length > 0 || row.Count > 0)
            {
                row.Add(cell.ToString());
                rows.Add([.. row]);
            }

            return rows;
        }

        public static string Write(IEnumerable<string[]> rows)
        {
            var sb = new StringBuilder();
            foreach (var r in rows)
            {
                sb.Append(string.Join(",", r.Select(Quote)));
                sb.Append("\r\n");
            }

            return sb.ToString();
        }

        private static string Quote(string v) =>
            v.IndexOfAny([',', '"', '\r', '\n']) >= 0 ? "\"" + v.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : v;

        private static string Norm(string s) => string.Concat(s.Where(char.IsLetterOrDigit)).ToLowerInvariant();

        /// <summary>The index of the first header cell matching one of <paramref name="names"/> (case, spaces, underscores ignored); fails naming the header.</summary>
        public static int Col(string[] header, params string[] names)
        {
            for (var i = 0; i < header.Length; i++)
                if (names.Any(n => Norm(n) == Norm(header[i]))) return i;
            Assert.Fail($"export header has no column {string.Join(" / ", names)}: {string.Join(",", header)}");
            return -1;
        }

        public static int? TryCol(string[] header, params string[] names)
        {
            for (var i = 0; i < header.Length; i++)
                if (names.Any(n => Norm(n) == Norm(header[i]))) return i;
            return null;
        }
    }

    // column name candidates (R4)
    public static readonly string[] ColNumber = ["number", "pm_number", "pmNumber"];
    public static readonly string[] ColName = ["name", "pm_name"];
    public static readonly string[] ColAssetTag = ["asset_tag", "asset_tags", "assetTag", "assetTags", "assets", "tags", "tag"];
    public static readonly string[] ColInterval = ["interval_n", "intervalN", "interval", "interval_value", "trigger_interval"];
    public static readonly string[] ColTriggerKind = ["trigger_kind", "triggerKind", "trigger", "kind_of_trigger"];
    public static readonly string[] ColHardMax = ["hard_max_value", "hardMaxValue", "hard_max", "hardMax"];
    public static readonly string[] ColEstimatedHours = ["estimated_hours", "estimatedHours"];
}
