using System.Diagnostics;
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Data;
using Wrenchwell.Modules.Automation.Contracts;
using Wrenchwell.Modules.Purchasing;
using Wrenchwell.Modules.Work;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;

namespace Wrenchwell.Tests.Integration.Run7;

/// <summary>
/// Run 7 round R1a, CO-R7-2 (R4-2 / CSE-R6-47, CSE-R6-23, R4-9; Orchestrator ruling option (b): one ordered statement per export with LIMIT
/// max_rows and statement_timeout; AppDbContext.cs untouched). The exports are driven at the service seam inside a tenant scope with a
/// signed-in actor (the same plan the endpoints run), and the CSV rows are consumed by the test, which gives a deterministic hook between
/// slices: after the 500th row (the end of the first 500-row slice of the OFFSET pager) the test COMMITS a change on another connection and
/// then reads on. Rows are planted by SQL as the superuser with triggers off (setup only). Each test owns its organization. Synthetic data only.
/// AC3 (the structural pager check and the rewritten Run6G4CseTests.R4_02) lives in the structural project; AC5 is the Run 6 CO-R6-6 export
/// group (R3ExportStreamingTests) run whole as the regression net.
/// </summary>
public sealed class ExportSnapshotTests(TestDatabase fx)
{
    private const int Slice = 500; // CsvStreamWriter.BatchRows: the hook point, not a business threshold
    private const string Exported = "workorders.workorder.exported";

    // ------------------------------------------------------------------------------------------------ seams

    /// <summary>Runs <paramref name="work"/> as <paramref name="user"/> inside <paramref name="org"/>'s tenant scope (committed when it ends in scope).</summary>
    private async Task<T> AsUserAsync<T>(Guid org, Guid user, Func<IServiceProvider, AppDbContext, Task<T>> work)
    {
        await using var scope = fx.Services.CreateAsyncScope();
        var sp = scope.ServiceProvider;
        var actor = sp.GetRequiredService<ActorContext>();
        actor.SetUser(org, user, "QA exporter", null);
        var db = sp.GetRequiredService<AppDbContext>();
        await db.BeginTenantScopeAsync(org);
        try
        {
            var result = await work(sp, db);
            if (db.InTenantScope) await db.CommitTenantScopeAsync();
            return result;
        }
        catch
        {
            if (db.InTenantScope) await db.RollbackTenantScopeAsync(CancellationToken.None);
            throw;
        }
    }

    /// <summary>The first cell of every row; <paramref name="afterFirstSlice"/> runs once, right after row <see cref="Slice"/> was handed to the writer.</summary>
    private static async Task<List<string>> KeysAsync(CsvStream file, Func<Task>? afterFirstSlice = null)
    {
        var keys = new List<string>();
        await foreach (var row in file.Rows)
        {
            keys.Add(Convert.ToString(row[0], CultureInfo.InvariantCulture) ?? string.Empty);
            if (keys.Count == Slice && afterFirstSlice is not null) await afterFirstSlice();
        }

        return keys;
    }

    private static void AssertOneSnapshot(IReadOnlyList<string> exported, IReadOnlyCollection<string> atStart, int maxRows, string what)
    {
        var duplicated = exported.GroupBy(k => k, StringComparer.Ordinal).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
        Assert.True(duplicated.Count == 0, $"{what}: every row appears at most once; duplicated: {string.Join(", ", duplicated.Take(5))} ({exported.Count} rows)");
        var missing = atStart.Except(exported, StringComparer.Ordinal).ToList();
        Assert.True(missing.Count == 0, $"{what}: no row that existed when the read started is missing; missing: {string.Join(", ", missing.Take(5))} ({exported.Count} rows)");
        Assert.True(exported.Count <= maxRows, $"{what}: the file has at most max_rows ({maxRows}) rows, got {exported.Count}");
    }

    private static Task<int> MaxRowsAsync(IServiceProvider sp) => sp.GetRequiredService<RuleLookup>().IntAsync(ExportPlan.ExportsRuleSet, ExportPlan.MaxRows);

    private static string Prefix() => "Q" + Guid.NewGuid().ToString("N")[..5].ToUpperInvariant();

    /// <summary>Setup only: <paramref name="n"/> work orders numbered prefix-00001.., created one second apart (00001 newest).</summary>
    private Task PlantOrdersAsync(WoQa.Ctx x, string prefix, int n, int from = 1, string createdAt = "now() - g * interval '1 second'") =>
        fx.SuperExecWithoutTriggersAsync($"""
            INSERT INTO app.work_order (org_id, id, number, title, site_id, location_id, type_id, closeout_level, priority_id, qr_code, created_at, created_by, updated_by)
            SELECT @o, uuidv7(), @p || '-' || lpad(g::text, 5, '0'), 'QA snapshot order ' || g, @site, @loc, @type, 'breakdown', @prio,
                   substr(md5(@p || g::text), 1, 12), {createdAt}, @a, @a
            FROM generate_series(@from, @to) g
            """, ("o", x.Org), ("p", prefix), ("site", x.O.Org.SiteId), ("loc", x.S.Room1), ("type", x.TypeCorrective), ("prio", x.PrioRoutine),
            ("from", from), ("to", from + n - 1), ("a", x.O.Org.AdminId));

    /// <summary>Setup only: an approved organization version of <paramref name="set"/> with one number value (approver is the second administrator).</summary>
    private Task OrgRuleAsync(WoQa.Ctx x, string set, string key, decimal value) =>
        fx.SuperExecWithoutTriggersAsync("""
            WITH s AS (
              INSERT INTO rules.rule_set (org_id, id, name, version, source_citation, effective_from, status, approved_by, approved_at, created_by, updated_by)
              VALUES (@o, uuidv7(), @n, (SELECT coalesce(max(version), 0) + 1 FROM rules.rule_set WHERE org_id = @o AND name = @n), 'QA R7 export rule (synthetic)',
                      current_date - 1, 'approved', @a2, now(), @a, @a)
              RETURNING id)
            INSERT INTO rules.rule_value (org_id, id, rule_set_id, rule_key, value_kind, value_number, citation, effective_from, created_by, updated_by)
            SELECT @o, uuidv7(), s.id, @k, 'number', @v, 'QA R7 export rule (synthetic)', current_date - 1, @a, @a FROM s
            """, ("o", x.Org), ("n", set), ("k", key), ("v", value), ("a", x.O.Org.AdminId), ("a2", x.O.Admin2Id));

    private static WorkOrderQuery AllOrders() => new(null, null, null, null, null);

    // ================================================================================================ AC1 (work orders)

    [Fact] // CO-R7-2-AC1 (R4-2, red on main: a duplicated row): 1,200 work orders (three 500-row slices); after the first slice is written a committed change moves one already-exported order past the end of the sort and inserts one order sorting first: every order at most once, none of the 1,200 missing, at most max_rows rows
    public async Task CO_R7_2_AC1_GivenConcurrentEditBetweenSlices_WhenWorkOrdersExported_ThenOneSnapshot()
    {
        var x = await WoQa.SetupAsync(fx, "r7-exp-ac1-" + Guid.NewGuid().ToString("N")[..6]);
        var p = Prefix();
        await PlantOrdersAsync(x, p, 1200);
        var atStart = Enumerable.Range(1, 1200).Select(g => $"{p}-{g:00000}").ToList();

        var (keys, max) = await AsUserAsync(x.Org, x.O.Org.AdminId, async (sp, _) =>
        {
            var file = await sp.GetRequiredService<WorkExports>().WorkOrdersAsync(AllOrders());
            var exported = await KeysAsync(file, async () =>
            {
                await fx.SuperExecWithoutTriggersAsync("UPDATE app.work_order SET created_at = now() - interval '100 years' WHERE org_id = @o AND number = @n",
                    ("o", x.Org), ("n", $"{p}-00010"));
                await PlantOrdersAsync(x, p + "N", 1, createdAt: "now() + interval '1 hour'");
            });
            return (exported, await MaxRowsAsync(sp));
        });

        AssertOneSnapshot(keys, atStart, max, "work order export");
    }

    // ================================================================================================ AC2 (requests, automation run log)

    [Fact] // CO-R7-2-AC2 (requests, red on main): 1,200 requests in the queue order (safety first, then oldest); after the first slice a committed change moves an exported request past the end and inserts a safety-flagged one sorting first: the same three properties hold
    public async Task CO_R7_2_AC2_GivenConcurrentEditBetweenSlices_WhenRequestsExported_ThenOneSnapshot()
    {
        var x = await WoQa.SetupAsync(fx, "r7-exp-ac2r-" + Guid.NewGuid().ToString("N")[..6]);
        const string Plant = """
            INSERT INTO app.work_request (org_id, id, reference_code, status, source, site_id, location_id, description, submitted_description,
                                          requester_kind, requester_user_id, safety_flag, submitted_at, created_by, updated_by)
            SELECT @o, uuidv7(), @p || lpad(g::text, 5, '0'), 'new', 'signed_in', @site, @loc, 'QA snapshot request', 'QA snapshot request',
                   'user', @u, @safety, now() - (2000 - g) * interval '1 second', @u, @u
            FROM generate_series(@from, @to) g
            """;
        (string, object?)[] Args(string prefix, int from, int to, bool safety) =>
            [("o", x.Org), ("p", prefix), ("site", x.O.Org.SiteId), ("loc", x.S.Room1), ("u", x.O.Org.AdminId), ("safety", safety), ("from", from), ("to", to)];
        await fx.SuperExecWithoutTriggersAsync(Plant, Args("QSR", 1, 1200, false));
        var atStart = Enumerable.Range(1, 1200).Select(g => $"QSR{g:00000}").ToList();

        var (keys, max) = await AsUserAsync(x.Org, x.O.Org.AdminId, async (sp, _) =>
        {
            var file = await sp.GetRequiredService<WorkExports>().RequestsAsync(new RequestQuery(null, null, null, null));
            var exported = await KeysAsync(file, async () =>
            {
                await fx.SuperExecWithoutTriggersAsync("UPDATE app.work_request SET submitted_at = now() + interval '1 day' WHERE org_id = @o AND reference_code = 'QSR00010'", ("o", x.Org));
                await fx.SuperExecWithoutTriggersAsync(Plant, Args("QSN", 1, 1, true));
            });
            return (exported, await MaxRowsAsync(sp));
        });

        AssertOneSnapshot([.. keys.Select(k => k.Replace("-", string.Empty, StringComparison.Ordinal))], atStart, max, "request export"); // the CSV shows the reference code grouped (QSR0-0010)
    }

    [Fact] // CO-R7-2-AC2 (automation run log, red on main): 1,200 runs newest first; after the first slice a committed run newer than all of them is inserted: every run at most once, none of the 1,200 missing, at most max_rows rows
    public async Task CO_R7_2_AC2_GivenConcurrentInsertBetweenSlices_WhenRunLogExported_ThenOneSnapshot()
    {
        var x = await WoQa.SetupAsync(fx, "r7-exp-ac2a-" + Guid.NewGuid().ToString("N")[..6]);
        const string Plant = """
            INSERT INTO app.automation_run (org_id, id, outcome, reason_code, pause_period_at, site_id, started_at, finished_at, created_by, updated_by)
            SELECT @o, uuidv7(), 'skipped', 'engine_paused', now() - (g + @shift) * interval '1 minute', @site, now(), now(), @a, @a
            FROM generate_series(1, @n) g
            """;
        await fx.SuperExecWithoutTriggersAsync(Plant, ("o", x.Org), ("shift", 10), ("site", x.O.Org.SiteId), ("n", 1200), ("a", x.O.Org.AdminId));
        var atStart = (await fx.AsAppAsync(x.Org, c => Sql.RowsAsync(c, "SELECT id::text FROM app.automation_run WHERE org_id = @o", ("o", x.Org))));
        Assert.Equal(1200, atStart.Count);

        var (keys, max) = await AsUserAsync(x.Org, x.O.Org.AdminId, async (sp, _) =>
        {
            var csv = await sp.GetRequiredService<IAutomationService>().RunsCsvAsync(new RunQuery(null, null, null, null, null, null, null, null, null));
            var exported = await KeysAsync(csv.File, () => fx.SuperExecWithoutTriggersAsync(Plant, ("o", x.Org), ("shift", 0), ("site", x.O.Org.SiteId), ("n", 1), ("a", x.O.Org.AdminId)));
            return (exported, await MaxRowsAsync(sp));
        });

        AssertOneSnapshot(keys, atStart, max, "automation run log export");
    }

    // ================================================================================================ AC4 (CSE-R6-23)

    [Fact] // CO-R7-2-AC4 (LIMIT, red on main): the cap (exports max_rows 5) passed at the count query (5 orders), then 3 more orders are committed before the read: the file never has more than max_rows rows
    public async Task CO_R7_2_AC4_GivenRowsArriveAfterTheCount_WhenWorkOrdersExported_ThenAtMostMaxRows()
    {
        var x = await WoQa.SetupAsync(fx, "r7-exp-ac4l-" + Guid.NewGuid().ToString("N")[..6]);
        var p = Prefix();
        await PlantOrdersAsync(x, p, 5);
        await OrgRuleAsync(x, ExportPlan.ExportsRuleSet, ExportPlan.MaxRows, 5);

        var (keys, max) = await AsUserAsync(x.Org, x.O.Org.AdminId, async (sp, _) =>
        {
            var file = await sp.GetRequiredService<WorkExports>().WorkOrdersAsync(AllOrders()); // count 5 <= 5: passes the cap
            await PlantOrdersAsync(x, p, 3, from: 6, createdAt: "now() + g * interval '1 second'"); // between the count and the read
            return (await KeysAsync(file), await MaxRowsAsync(sp));
        });

        Assert.Equal(5, max);
        Assert.True(keys.Count <= max, $"the file never has more than max_rows ({max}) rows, got {keys.Count}: {string.Join(", ", keys)}");
    }

    [Fact] // CO-R7-2-AC4 (LIMIT on an ExportPlan.Rows caller, red on main): vendors export with max_rows 3: 3 vendors pass the count, 2 more are committed before the read: at most 3 rows
    public async Task CO_R7_2_AC4_GivenRowsArriveAfterTheCount_WhenVendorsExported_ThenAtMostMaxRows()
    {
        var x = await WoQa.SetupAsync(fx, "r7-exp-ac4v-" + Guid.NewGuid().ToString("N")[..6]);
        var p = Prefix();
        const string Vendors = """
            INSERT INTO app.vendor (org_id, id, name, created_by, updated_by)
            SELECT @o, uuidv7(), @p || ' vendor ' || lpad(g::text, 3, '0'), @a, @a FROM generate_series(@from, @to) g
            """;
        await fx.SuperExecWithoutTriggersAsync(Vendors, ("o", x.Org), ("p", p), ("from", 1), ("to", 3), ("a", x.O.Org.AdminId));
        var existing = await fx.CountAsync(x.Org, "SELECT count(*) FROM app.vendor WHERE status = 'active'");
        // Developer R1a (disclosed): the purchasing exports are capped by their own rule set purchasing.export max_rows (K253), not by exports
        await OrgRuleAsync(x, PurchasingExports.ExportRuleSet, ExportPlan.MaxRows, existing);

        var (keys, max) = await AsUserAsync(x.Org, x.O.Org.AdminId, async (sp, _) =>
        {
            var file = await sp.GetRequiredService<PurchasingExports>().VendorsAsync(null, CancellationToken.None);
            await fx.SuperExecWithoutTriggersAsync(Vendors, ("o", x.Org), ("p", p), ("from", 4), ("to", 5), ("a", x.O.Org.AdminId));
            return (await KeysAsync(file), await sp.GetRequiredService<RuleLookup>().IntAsync(PurchasingExports.ExportRuleSet, ExportPlan.MaxRows));
        });

        Assert.Equal((int)existing, max);
        Assert.True(keys.Count <= max, $"the file never has more than max_rows ({max}) rows, got {keys.Count}: {string.Join(", ", keys)}");
    }

    [Fact] // CO-R7-2-AC4 (statement_timeout, red on main: the read waits and completes): reporting.query timeout_seconds 1; the read is held by a lock past the timeout: it is cancelled at the timeout (no complete-looking file), no second export audit row, and the setting is gone after the scope ends
    public async Task CO_R7_2_AC4_GivenTimeoutRule_WhenStreamedReadExceedsIt_ThenCancelledNoSecondAuditAndSettingGone()
    {
        var x = await WoQa.SetupAsync(fx, "r7-exp-ac4t-" + Guid.NewGuid().ToString("N")[..6]);
        var p = Prefix();
        await PlantOrdersAsync(x, p, 3);
        await OrgRuleAsync(x, "reporting.query", "timeout_seconds", 1);
        string defaultTimeout;
        await using (var app = await fx.OpenAsync(DbRole.App))
        {
            defaultTimeout = await Sql.ScalarAsync<string>(app, "SELECT current_setting('statement_timeout')");
        }

        var (error, elapsed, rows, after) = await AsUserAsync(x.Org, x.O.Org.AdminId, async (sp, db) =>
        {
            var file = await sp.GetRequiredService<WorkExports>().WorkOrdersAsync(AllOrders());
            await using var locker = await fx.OpenAsync(DbRole.Super);
            await using var tx = await locker.BeginTransactionAsync();
            await Sql.ExecAsync(locker, "LOCK TABLE app.work_order IN ACCESS EXCLUSIVE MODE"); // the injected slow read: the statement waits on the lock
            var release = Task.Delay(TimeSpan.FromSeconds(6)).ContinueWith(_ => tx.RollbackAsync()).Unwrap();
            Exception? caught = null;
            var count = 0;
            var watch = Stopwatch.StartNew();
            try
            {
                count = (await KeysAsync(file)).Count;
            }
            catch (Exception e)
            {
                caught = e;
            }

            watch.Stop();
            await release;
            if (db.InTenantScope) await db.RollbackTenantScopeAsync(CancellationToken.None);
            await db.BeginTenantScopeAsync(x.Org);
            var setting = await db.Database.SqlQueryRaw<string>("SELECT current_setting('statement_timeout') AS \"Value\"").SingleAsync();
            return (caught, watch.Elapsed, count, setting);
        });

        Assert.True(error is not null, $"the read is cancelled by the 1 s statement timeout, but it waited {elapsed.TotalSeconds:0.0} s and returned {rows} rows (no timeout applied)");
        Assert.True(elapsed < TimeSpan.FromSeconds(5), $"cancelled at the timeout, not when the lock went away ({elapsed.TotalSeconds:0.0} s)");
        Assert.True(IsQueryCanceled(error), "the cancellation is the statement timeout (57014): " + error);
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM audit.audit_event WHERE action = @a", ("a", Exported)));
        Assert.Equal(defaultTimeout, after);
    }

    private static bool IsQueryCanceled(Exception? e)
    {
        for (; e is not null; e = e.InnerException)
        {
            if (e is Npgsql.PostgresException { SqlState: "57014" }) return true;
        }

        return false;
    }

    // ================================================================================================ AC6 (tenant isolation)

    [Fact] // CO-R7-2-AC6: organizations A and B with exportable orders: A's export has every A order and no B order, and the read runs inside A's re-opened tenant scope (app.org_id = A); a direct StreamAsync call outside a scope opens no transaction
    public async Task CO_R7_2_AC6_GivenTwoOrganizations_WhenAExports_ThenOnlyAsRowsInsideAsScope()
    {
        var a = await WoQa.SetupAsync(fx, "r7-exp-ac6a-" + Guid.NewGuid().ToString("N")[..6]);
        var b = await WoQa.SetupAsync(fx, "r7-exp-ac6b-" + Guid.NewGuid().ToString("N")[..6]);
        var pa = Prefix();
        var pb = Prefix();
        await PlantOrdersAsync(a, pa, 3);
        await PlantOrdersAsync(b, pb, 3);

        var (keys, scopeOrg) = await AsUserAsync(a.Org, a.O.Org.AdminId, async (sp, db) =>
        {
            var file = await sp.GetRequiredService<WorkExports>().WorkOrdersAsync(AllOrders());
            var exported = new List<string>();
            string? org = null;
            await foreach (var row in file.Rows)
            {
                exported.Add(Convert.ToString(row[0], CultureInfo.InvariantCulture) ?? string.Empty);
                org ??= await db.Database.SqlQueryRaw<string>("SELECT coalesce(current_setting('app.org_id', true), '') AS \"Value\"").SingleAsync();
            }

            return (exported, org);
        });

        Assert.Equal(a.Org.ToString(), scopeOrg);
        Assert.All(Enumerable.Range(1, 3), g => Assert.Contains($"{pa}-{g:00000}", keys));
        Assert.DoesNotContain(keys, k => k.StartsWith(pb, StringComparison.Ordinal));

        await using var scope = fx.Services.CreateAsyncScope();
        var unscoped = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var probe = await ExportPlan.StreamAsync(unscoped, "probe.csv", ["Probe"], CsvStream.FromList([["x"]]), CancellationToken.None);
        Assert.Equal("probe.csv", probe.FileName);
        Assert.False(unscoped.InTenantScope, "a direct call outside a scope opens no tenant scope");
        Assert.Null(unscoped.Database.CurrentTransaction);
    }
}
