using System.Diagnostics;
using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using static Wrenchwell.Tests.Integration.Run4.R7;

namespace Wrenchwell.Tests.Integration.Run4;

/// <summary>
/// Run 4 R7: the automation run log (PLT-57; Functional Spec Automation v1 sections 4.3, 4.4, 7.2, 8, 9 scr-aut-run-log, 13 E8/E24/E25; forks K132,
/// K140, K141). Run rows come from the engine (the job, Q6); the retention purge goes through the Run 1 retention engine only (record type
/// automation_run, purge-supported; RetentionTests precedent: Ada proposes and creates, Bea approves). Contract and assumptions: <see cref="R7"/>
/// Q1-Q11, plus L1: the run list answers {items, total} (or a bare array) whose items carry id, ruleId, ruleCode, ruleVersion, eventCode (or
/// triggerEvent), subjectType, subjectId, outcome, reasonCode, attempts, startedAt/finishedAt and the site's zone id somewhere in the item (spec 2.4
/// "every date on the run log shows the zone"); GET /runs/{id} adds "actions" [{index, kind, state, result}]. Red until the round exists.
/// </summary>
public sealed class AutomationRunLogTests(TestDatabase fx)
{
    private async Task<(R2Pm.Ctx C, Guid SupRole, R3bQa.U Sup)> SetupAsync(string key)
    {
        var c = await CtxAsync(fx, key);
        var sup = await UserAsync(fx, c, "SUP", "r7sup", c.Site);
        return (c, await SupervisorRoleAsync(fx, c), sup);
    }

    /// <summary>A rule that has fired once on a fresh order; returns (rule view, order, run row).</summary>
    private async Task<(JsonObject Rule, Guid Wo, JsonObject Run)> FiredAsync(R2Pm.Ctx c, Guid supRole, string? name = null, Guid[]? sites = null, bool site2 = false)
    {
        var view = await EnabledAsync(c, OnCreated(c, [NotifyRole(supRole)], name: name, sites: sites));
        var wo = await DraftAsync(c, site2: site2);
        await CyclesAsync(c.Org, 2);
        var run = Assert.Single(await RunsOfAsync(fx, c.Org, R1b.Id(view), Executed, wo));
        return (view, wo, run);
    }

    [Fact] // PLT-57-AC1 / spec 4.3 / 9: the row shows rule (id and code), version 1, trigger event, the order, outcome executed and times with the site zone; the run detail lists the action log (notify, done); automation.run.executed is audited with actor kind rule
    public async Task PLT57_AC1_GivenRuleFired_WhenLogOpened_ThenRowShowsRuleVersionEventSubjectOutcomeAndZone()
    {
        var (c, supRole, _) = await SetupAsync("log-row");
        var (rule, wo, run) = await FiredAsync(c, supRole);
        var runId = Id(run);

        var items = await ListOkAsync(c.Admin, $"{Runs}?ruleId={R1b.Id(rule)}");
        var item = Assert.Single(items);
        var text = item.ToJsonString();
        Assert.Equal(runId.ToString(), S(item, "id"));
        Assert.Equal(S(rule, "code"), S(item, "ruleCode"));
        Assert.Equal(1, (int?)item["ruleVersion"]);
        Assert.Contains(WorkOrderEvents.Created, text, StringComparison.Ordinal);
        Assert.Equal(wo.ToString(), S(item, "subjectId"));
        Assert.Equal(Executed, S(item, "outcome"));
        Assert.Contains(Chicago, text, StringComparison.Ordinal);
        Assert.Equal(1L, await AuditByKindAsync(fx, c.Org, RunExecuted, runId, "rule"));

        var detail = await R1b.OkAsync(await RunViewAsync(c.Admin, runId), "GET run");
        var action = Assert.Single(R1b.Items(detail, "actions"));
        Assert.Equal("notify", S(action, "kind"));
        Assert.Equal("done", S(action, "state"));
        var row = Assert.Single(await ActionRowsAsync(fx, c.Org, runId));
        Assert.Equal(0, ActionIndex(row));
    }

    [Fact] // spec 9 scr-aut-run-log filters: ruleId narrows to one rule, outcome narrows to one outcome, a date range before the run returns nothing
    public async Task PLT57_GivenFilters_WhenListed_ThenRuleOutcomeAndDateNarrow()
    {
        var (c, supRole, _) = await SetupAsync("log-filter");
        var (one, _, run) = await FiredAsync(c, supRole, Unique("Filter one"));
        var (two, _, _) = await FiredAsync(c, supRole, Unique("Filter two"));

        var byRule = await ListOkAsync(c.Admin, $"{Runs}?ruleId={R1b.Id(one)}");
        Assert.All(byRule, i => Assert.Equal(R1b.Id(one).ToString(), S(i, "ruleId")));
        Assert.Contains(byRule, i => S(i, "id") == Id(run).ToString());

        Assert.Empty(await ListOkAsync(c.Admin, $"{Runs}?ruleId={R1b.Id(two)}&outcome={LoopBlocked}"));
        var yesterday = Day(Today().AddDays(-2));
        Assert.Empty(await ListOkAsync(c.Admin, $"{Runs}?from={yesterday}&to={yesterday}"));
        Assert.True((await ListOkAsync(c.Admin, $"{Runs}?outcome={Executed}")).Length >= 2);
    }

    [Fact] // PLT-57-AC2 / RN3 / spec 4.3: a notify action that keeps failing (retry_limit 1 from rule data) leaves the run Failed with a bounded reason and the attempt count, readable in the log, automation.run.failed audited; no recipient address anywhere (CSE-17)
    public async Task PLT57_AC2_GivenFailingAction_WhenRunCompletes_ThenFailedWithBoundedReasonAndAttempts()
    {
        var (c, supRole, _) = await SetupAsync("log-fail");
        await EngineRulesAsync(fx, c, ("retry_limit", 1));
        var rule = R1b.Id(await EnabledAsync(c, OnCreated(c, [NotifyRole(supRole)])));

        var wo = await DraftAsync(c);
        await JobAsync(c.Org, failing: true);
        await JobAsync(c.Org, DateTimeOffset.UtcNow.AddHours(2), failing: true);

        var run = Assert.Single(await RunsOfAsync(fx, c.Org, rule, subject: wo));
        Assert.Equal(Failed, Outcome(run));
        Assert.False(string.IsNullOrWhiteSpace(Reason(run)), "a failed run carries a reason code");
        Assert.Equal(1, Attempts(run));
        Assert.Equal(1L, await AuditByKindAsync(fx, c.Org, RunFailed, Id(run), "rule"));

        var detail = await R1b.StatusAsync(await RunViewAsync(c.Admin, Id(run)), HttpStatusCode.OK, "GET failed run");
        Assert.Contains(Failed, detail, StringComparison.Ordinal);
        Assert.DoesNotContain(R3Pm.VictimAddress, detail, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(R3Pm.VictimAddress, run.ToJsonString(), StringComparison.OrdinalIgnoreCase);
        Assert.True(((string?)run["error_text"] ?? string.Empty).Length <= 500, "error text bounded to 500 (spec 4.3)");
    }

    [Fact] // PLT-57-AC3 / K132 / spec 4.3 (RS retention): automation_run is purge-supported and purged ONLY through the retention engine: an expired run row is removed by the approved purge, its audit rows stay, the purge audits itself; a run inside retention stays; rules are not purge-supported
    public async Task PLT57_AC3_GivenExpiredRunRows_WhenRetentionPurgeRuns_ThenOnlyRunRowsRemovedAuditKept()
    {
        var (c, supRole, _) = await SetupAsync("log-purge");
        var o = c.X.O;
        await fx.ApproveRetentionAsync(o, "automation_run", 1, "day");
        var (rule, _, oldRun) = await FiredAsync(c, supRole, Unique("Purge old"));
        var (_, _, newRun) = await FiredAsync(c, supRole, Unique("Purge new"));
        Assert.True(await fx.StampStatusAsync(c.Org, Id(oldRun)) is not null, "the run row is stamped by the retention engine when written");
        await fx.BackdateStampAsync(c.Org, Id(oldRun), new DateOnly(2020, 1, 1));

        var typeId = await fx.RecordTypeIdAsync(c.Org, "automation_run");
        var admin = await fx.AdminAsync(o);
        var approver = await fx.Admin2Async(o);
        var policy = Guid.Parse((string)(await R2.OkJsonAsync(await admin.PostAsync("/api/v1/records/purge-policies", new { recordTypeId = typeId })))["id"]!);
        await R2.OkJsonAsync(await admin.PostAsync($"/api/v1/records/purge-policies/{policy}/preview", null));
        var rv = (int)(await R2.OkJsonAsync(await admin.GetAsync($"/api/v1/records/purge-policies/{policy}")))["policy"]!["rowVersion"]!;
        await R2.AssertStatusAsync(HttpStatusCode.NoContent, await approver.PostAsync($"/api/v1/records/purge-policies/{policy}/approve", new { rowVersion = rv }));
        var record = await R2.OkJsonAsync(await admin.PostAsync($"/api/v1/records/purge-policies/{policy}/execute", null));

        Assert.True((long?)record["recordsPurged"] >= 1, $"the old run is purged: {record.ToJsonString()}");
        Assert.Equal(0L, await fx.CountAsync(c.Org, "SELECT count(*) FROM app.automation_run WHERE id = @r", ("r", Id(oldRun))));
        Assert.Equal(1L, await fx.CountAsync(c.Org, "SELECT count(*) FROM app.automation_run WHERE id = @r", ("r", Id(newRun))));
        Assert.Equal(1L, await AuditAsync(fx, c.Org, RunExecuted, Id(oldRun)));
        Assert.True(await OrgAuditAsync(fx, c.Org, "purge.executed") >= 1, "the purge audits itself");
        Assert.Equal(1L, await fx.CountAsync(c.Org, "SELECT count(*) FROM app.automation_rule WHERE id = @r", ("r", R1b.Id(rule))));

        var ruleType = await fx.RecordTypeIdAsync(c.Org, "automation_rule");
        var refused = await admin.PostAsync("/api/v1/records/purge-policies", new { recordTypeId = ruleType });
        Assert.True(refused.StatusCode is HttpStatusCode.UnprocessableEntity or HttpStatusCode.BadRequest or HttpStatusCode.Conflict,
            $"rules are retained, never purged: {(int)refused.StatusCode} {await refused.Content.ReadAsStringAsync()}");
    }

    [Fact] // PLT-57-AC4 (negative) / K141 / spec 2.3: no delete action or endpoint exists for a run (DELETE answers 404 or 405 and the row stays); a Technician gets 404 on the log (K141: Technicians 404 on every route; the entry's 403 is superseded) and a Planner 403
    public async Task PLT57_AC4_GivenRunLog_WhenDeleteOrTechnician_ThenNoDeleteAnd404()
    {
        var (c, supRole, _) = await SetupAsync("log-nodelete");
        var (_, _, run) = await FiredAsync(c, supRole);

        var del = await c.Admin.SendAsync(HttpMethod.Delete, $"{Runs}/{Id(run)}", null);
        Assert.True(del.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed, $"no delete route: {(int)del.StatusCode}");
        Assert.Equal(1L, await fx.CountAsync(c.Org, "SELECT count(*) FROM app.automation_run WHERE id = @r", ("r", Id(run))));

        var tec = await UserAsync(fx, c, "TEC", "r7tec");
        await R1b.StatusAsync(await RunListAsync(tec.Client), HttpStatusCode.NotFound, "Technician GET runs");
        await R1b.StatusAsync(await RunViewAsync(tec.Client, Id(run)), HttpStatusCode.NotFound, "Technician GET run");
        var pln = await UserAsync(fx, c, "PLN", "r7pln");
        await R1b.StatusAsync(await RunListAsync(pln.Client), HttpStatusCode.Forbidden, "Planner GET runs");
    }

    [Fact] // E25 / K141 (RS audit): GET runs/export.csv (automation.view) answers text/csv through the server writer: the rule's run, a formula-leading rule name neutralised (never starts with = + - @), audited automation.runlog.exported with the filter and the row count; the Auditor may export; a Planner gets 403 and nothing is audited
    public async Task E25_GivenRunLog_WhenExportedAsCsv_ThenNeutralisedAndAuditedWithFilterAndCount()
    {
        var (c, supRole, _) = await SetupAsync("log-csv");
        var formula = "=HYPERLINK(\"http://example.test\") " + Guid.NewGuid().ToString("N")[..6];
        var (rule, _, run) = await FiredAsync(c, supRole, formula);
        var ruleId = R1b.Id(rule);

        var csv = await R6a.CsvOkAsync(await ExportAsync(c.Admin, $"ruleId={ruleId}"), "export run log");
        var rows = R4Pm.Csv.Parse(csv);
        Assert.Equal(2, rows.Count); // header + the one run
        Assert.Contains(S(rule, "code")!, csv, StringComparison.Ordinal);
        Assert.DoesNotContain(rows.SelectMany(r => r), cell => cell.Length > 0 && "=+-@".Contains(cell[0]));
        Assert.Contains(rows[1], cell => cell.Contains("HYPERLINK", StringComparison.Ordinal));
        Assert.Equal(1L, await OrgAuditAsync(fx, c.Org, RunLogExported));
        var audit = await OrgAuditTextAsync(fx, c.Org, RunLogExported);
        Assert.Contains(ruleId.ToString(), audit, StringComparison.OrdinalIgnoreCase);
        Assert.Matches(@"\b1\b", audit);
        Assert.DoesNotContain(Id(run).ToString(), audit, StringComparison.OrdinalIgnoreCase); // filters and count, never the rows

        var aud = await UserAsync(fx, c, "AUD", "r7aud");
        await R6a.CsvOkAsync(await ExportAsync(aud.Client, $"ruleId={ruleId}"), "Auditor export");
        var pln = await UserAsync(fx, c, "PLN", "r7plncsv");
        await R1b.StatusAsync(await ExportAsync(pln.Client), HttpStatusCode.Forbidden, "Planner export");
        Assert.Equal(2L, await OrgAuditAsync(fx, c.Org, RunLogExported));
    }

    [Fact] // PLT-57-AC5 / E7 / E8 (RS): a Bravo user requesting an Alpha run gets 404 and does not see it listed; a Site B-only viewer lists no Site A run, gets 404 opening it and exports no Site A row
    public async Task PLT57_AC5_GivenOtherOrgOrOtherSite_WhenRunRequested_Then404AndAbsent()
    {
        var (a, supRole, _) = await SetupAsync("log-iso-a");
        var b = await CtxAsync(fx, "log-iso-b");
        var (rule, _, run) = await FiredAsync(a, supRole, sites: [a.Site]);
        var runId = Id(run);

        await R1b.StatusAsync(await RunViewAsync(b.Admin, runId), HttpStatusCode.NotFound, "Bravo GET Alpha run");
        Assert.DoesNotContain(await ListOkAsync(b.Admin, Runs), i => S(i, "id") == runId.ToString());

        var viewerB = await RoleUserAsync(fx, a, "siteblog", [a.Site2], "automation.view");
        Assert.DoesNotContain(await ListOkAsync(viewerB.Client, Runs), i => S(i, "id") == runId.ToString());
        await R1b.StatusAsync(await RunViewAsync(viewerB.Client, runId), HttpStatusCode.NotFound, "Site B viewer GET Site A run");
        var csv = await R6a.CsvOkAsync(await ExportAsync(viewerB.Client), "Site B viewer export");
        Assert.DoesNotContain(S(rule, "code")!, csv, StringComparison.Ordinal);

        Assert.Contains(await ListOkAsync(a.Admin, Runs), i => S(i, "id") == runId.ToString()); // control
    }

    [Fact] // E24 / QA performance floor: with 300 run rows of one rule (set-up copies of a real run with fresh event ids, superuser, triggers off) the filtered, paged list answers within 3 seconds and reports the total
    public async Task E24_GivenManyRuns_WhenListed_ThenPagedWithinThreshold()
    {
        var (c, supRole, _) = await SetupAsync("log-volume");
        var (rule, _, run) = await FiredAsync(c, supRole);
        await fx.SuperExecWithoutTriggersAsync("""
            INSERT INTO app.automation_run
            SELECT (jsonb_populate_record(NULL::app.automation_run, to_jsonb(r) || jsonb_build_object('id', uuidv7())
                || CASE WHEN r.event_audit_id IS NOT NULL THEN jsonb_build_object('event_audit_id', uuidv7()) ELSE '{}'::jsonb END
                || CASE WHEN r.synthetic_event_id IS NOT NULL THEN jsonb_build_object('synthetic_event_id', md5(random()::text)) ELSE '{}'::jsonb END)).*
            FROM app.automation_run r, generate_series(1, 300) g WHERE r.id = @id
            """, ("id", Id(run)));

        var sw = Stopwatch.StartNew();
        var res = await RunListAsync(c.Admin, $"ruleId={R1b.Id(rule)}");
        sw.Stop();
        var text = await R1b.StatusAsync(res, HttpStatusCode.OK, "GET runs (volume)");
        var page = JsonNode.Parse(text);

        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(3), $"the run list answered in {sw.Elapsed.TotalMilliseconds:F0} ms");
        Assert.True(page is JsonObject o && (int?)o["total"] >= 301, $"the page reports the total: {text[..Math.Min(300, text.Length)]}");
        Assert.True(R5Ins.ItemsOf(page).Length < 301, "the list is paged");
    }
}
