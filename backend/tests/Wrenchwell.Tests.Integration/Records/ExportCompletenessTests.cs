using System.Diagnostics;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Modules.Exports;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Records;

/// <summary>
/// PLT-41 / PLT-46 AC4 export completeness and PLT-40 AC3 export schema (R6 finding D85): the complete organization export
/// carries every table that holds organization data - including tables added by later migrations (M024
/// app.team_role_assignment was missing) - and its schema.json lists each table's columns with the database's names,
/// types and nullability.
/// </summary>
public sealed class ExportCompletenessTests(TestDatabase fx)
{
    [Fact]
    public async Task PLT41_PLT40_AC3_GivenCompleteExport_WhenRead_ThenEveryOrganizationTableAndItsColumnsAreDescribed()
    {
        var o = await R2.OrgAsync(fx, "export-complete");
        var admin = await fx.AdminAsync(o);
        var exportId = await fx.RunAsync(o.Org.OrgId, async sp =>
        {
            var svc = sp.GetRequiredService<ExportService>();
            var id = await svc.RequestAsync(new Modules.Exports.Contracts.ExportRequest("tenant_full", null, null, null, null, ["electronic"], null));
            await svc.RunTenantFullAsync(id);
            return id;
        });
        var files = await R2.DownloadExportAsync(admin, exportId);

        // every table with an org_id column the application role can read (partitions excluded) is in the export
        var expected = await fx.AsAppAsync(o.Org.OrgId, c => Sql.RowsAsync(c, """
            SELECT n.nspname || '.' || c.relname FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE n.nspname IN ('platform', 'app', 'audit', 'rules') AND c.relkind IN ('r', 'p') AND NOT c.relispartition
              AND EXISTS (SELECT 1 FROM pg_attribute a WHERE a.attrelid = c.oid AND a.attname = 'org_id' AND NOT a.attisdropped)
              AND has_table_privilege(current_user, c.oid, 'SELECT')
            ORDER BY 1
            """));
        // UX1 (Orchestrator ruling 2026-11-01): the per-person preferences table - personal interface settings, not
        // tenant records. Run 8 (D36, MR8-08, register K8-07; REVIEWED change to this protected test): the secret-bearing
        // mobile tables and the secret_hash column of app.mobile_device. These EXACT lists and nothing else: a future
        // secret-bearing table fails this test until a person decides (R8-11).
        Assert.Equal(["app.person_preference"], ExportExclusions.PersonalTables);
        // Run 8 R4a (MR8-20, D36; REVIEWED change to this protected test): the push token and push provider credential
        // tables join the exact list with M203
        // Run 18 R1 (F1974, disclosed amendment): app.intake_link_qr_once (the key-ring-sealed intake link token) joins the list
        Assert.Equal(["app.mobile_refresh_token", "app.push_registration", "app.push_provider_setting", "app.intake_link_qr_once"], ExportExclusions.SecretTables);
        // Run 8 review fix R1a-3 (K8-07 follow-up, REVIEWED change): app.session.access_token_hash joins the exact list
        Assert.Equal(["app.mobile_device", "app.session"], ExportExclusions.SecretColumnsByTable.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(["secret_hash"], ExportExclusions.SecretColumnsByTable["app.mobile_device"]);
        Assert.Equal(["access_token_hash"], ExportExclusions.SecretColumnsByTable["app.session"]);
        foreach (var excluded in ExportExclusions.PersonalTables.Concat(ExportExclusions.SecretTables))
        {
            Assert.Contains(excluded, expected);
            Assert.False(files.ContainsKey($"data/{excluded}.jsonl"), $"the export must leave out {excluded}");
        }

        expected = [.. expected.Where(t => !ExportExclusions.Excludes(t))];
        Assert.Contains("app.team_role_assignment", expected);
        foreach (var table in expected) Assert.True(files.ContainsKey($"data/{table}.jsonl"), $"the export is missing {table}");

        // schema.json describes the same tables with the database's columns (names, types, nullability in order)
        var schema = JsonNode.Parse(Encoding.UTF8.GetString(files["schema.json"]))!.AsArray();
        Assert.Equal(expected, schema.Select(t => (string)t!["table"]!).OrderBy(x => x, StringComparer.Ordinal).ToList());
        var described = schema.Single(t => (string)t!["table"]! == "app.team_role_assignment")!;
        var dbColumns = await fx.AsAppAsync(o.Org.OrgId, c => Sql.RowsAsync(c, """
            SELECT column_name || ':' || data_type || ':' || is_nullable FROM information_schema.columns
            WHERE table_schema = 'app' AND table_name = 'team_role_assignment' ORDER BY ordinal_position
            """));
        var exportColumns = described["columns"]!.AsArray()
            .Select(col => $"{(string)col!["name"]!}:{(string)col["type"]!}:{((bool)col["nullable"]! ? "YES" : "NO")}").ToList();
        Assert.Equal(dbColumns, exportColumns);
        Assert.Contains("org_id:uuid:NO", exportColumns);
    }
    [Fact] // R6g item 10 (Low): the export schema reads information_schema.columns once for all exported tables, not once per table
    public async Task R6g_10_GivenCompleteExport_WhenSchemaDescribed_ThenColumnsReadInOneQuery()
    {
        var o = await R2.OrgAsync(fx, "export-complete");
        using var counter = new ColumnQueryCounter();
        await fx.RunAsync(o.Org.OrgId, async sp =>
        {
            var svc = sp.GetRequiredService<ExportService>();
            var id = await svc.RequestAsync(new Modules.Exports.Contracts.ExportRequest("tenant_full", null, null, null, null, ["electronic"], null));
            counter.Active.Value = true;
            await svc.RunTenantFullAsync(id);
            counter.Active.Value = false;
            return id;
        });
        Assert.Equal(1, counter.Count);
    }

    /// <summary>Counts EF commands reading information_schema.columns that run in this test's async flow (tests run one at a time).</summary>
    private sealed class ColumnQueryCounter : IObserver<DiagnosticListener>, IObserver<KeyValuePair<string, object?>>, IDisposable
    {
        private readonly IDisposable _all;
        private readonly List<IDisposable> _subscriptions = [];
        private int _count;

        public ColumnQueryCounter() => _all = DiagnosticListener.AllListeners.Subscribe(this);

        public AsyncLocal<bool> Active { get; } = new();

        public int Count => Volatile.Read(ref _count);

        public void OnNext(DiagnosticListener value)
        {
            if (value.Name == DbLoggerCategory.Name) lock (_subscriptions) _subscriptions.Add(value.Subscribe(this));
        }

        public void OnNext(KeyValuePair<string, object?> value)
        {
            if (Active.Value && value.Key == RelationalEventId.CommandExecuting.Name && value.Value is CommandEventData e
                && e.Command.CommandText.Contains("information_schema.columns", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref _count);
            }
        }

        public void OnCompleted()
        {
        }

        public void OnError(Exception error)
        {
        }

        public void Dispose()
        {
            _all.Dispose();
            lock (_subscriptions) _subscriptions.ForEach(s => s.Dispose());
        }
    }
}
