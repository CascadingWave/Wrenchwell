using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Wrenchwell.Data;
using Wrenchwell.Data.Setup;
using Wrenchwell.Modules.Exports;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run3.WoQa;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 R1b, PEN-13 pack record type registry hook (R1b contract section 5; WorkOrders spec 7.12; Addendum D17).
/// R1b scope: work_order registered in rules.record_type through the system-seed record_types path (the shared registration
/// call) with regulated true, its children following it; the additive column rules.record_type.regulated; an unknown table
/// refused at registration with nothing registered; hold, retention status and export for work orders with no type-specific code.
/// Deferred by dependency: request and comment types (AC1 rest: R2, R5); the addenda-only edit refusal of AC2 (WOM-30, R6).
///
/// Registration call (AC4) - QA contract, called by reflection so this project compiles first: a public static method on
/// <c>Wrenchwell.Data.Setup.SystemSeeder</c> whose name starts with "RegisterRecordType" taking any of DatabaseOptions or
/// NpgsqlConnection, the record_types fragment as a JSON string or JsonElement (same keys as system-seed.json record_types),
/// and optionally a CancellationToken; it throws (any exception) whose message names the unknown table, and writes nothing.
/// Registration audit (AC2 second half, contract 5: the builder's choice): either audit.audit_event action
/// records.recordtype.registered, or a platform log row (platform.platform_job_record job_kind, or platform.operator_action_log
/// action) named records.recordtype.registered - the test accepts any one of these and the report names the choice.
/// </summary>
public sealed class RetentionRegistryTests(TestDatabase fx)
{
    private const string WorkOrderType = "work_order";

    private Task<T> SuperScalarAsync<T>(string sql, params (string, object?)[] p) =>
        SuperAsync(c => Sql.ScalarAsync<T>(c, sql, p));

    private async Task<T> SuperAsync<T>(Func<NpgsqlConnection, Task<T>> work)
    {
        await using var c = await fx.OpenAsync(DbRole.Super);
        return await work(c);
    }

    // ============================================================================ AC1 / AC2 catalog and flag

    [Fact] // PEN-13-AC1 (work order part): the Record types screen API lists work_order with its trigger event "closed"; its children are not listed as separate types
    public async Task PEN13_AC1_GivenRun3Seed_WhenAdministratorListsRecordTypes_ThenWorkOrderListedWithClosedTrigger()
    {
        var x = await SetupAsync(fx, "r3b-reg-ac1");
        var types = await OkArrayAsync(await x.Admin.GetAsync("/api/v1/records/record-types"), "record types");

        var wo = types.Select(t => t!.AsObject()).Where(t => (string?)t["code"] == WorkOrderType).ToList();
        Assert.Single(wo);
        Assert.Equal("closed", (string?)wo[0]["triggerEvent"]);
        Assert.Equal("app.work_order", (string?)wo[0]["tableName"]);
        Assert.False(string.IsNullOrWhiteSpace((string?)wo[0]["name"]));
        Assert.DoesNotContain(types, t => (string?)t!["tableName"] is "app.work_order_asset" or "app.work_order_status_event");
    }

    [Fact] // PEN-13-AC2 (contract 5): rules.record_type.regulated is boolean NOT NULL DEFAULT false; work_order is regulated; existing S1 types are not
    public async Task PEN13_AC2_GivenCatalog_WhenRead_ThenRegulatedColumnAndWorkOrderRegulated()
    {
        var col = await SuperScalarAsync<string>("""
            SELECT data_type || '|' || is_nullable || '|' || coalesce(column_default, '') FROM information_schema.columns
            WHERE table_schema = 'rules' AND table_name = 'record_type' AND column_name = 'regulated'
            """);
        Assert.Equal("boolean|NO|false", col);
        Assert.True(await SuperScalarAsync<bool>("SELECT regulated FROM rules.record_type WHERE code = 'work_order'"));
        Assert.False(await SuperScalarAsync<bool>("SELECT bool_or(regulated) FROM rules.record_type WHERE code IN ('user', 'role', 'site', 'export_manifest', 'legal_hold', 'operator')"));
        Assert.Equal("closed|app.work_order|", await SuperScalarAsync<string>(
            "SELECT trigger_event || '|' || table_name || '|' || coalesce(follows_record_type_id::text, '') FROM rules.record_type WHERE code = 'work_order'"));
    }

    [Theory] // PEN-13 (contract 5): work_order_asset and work_order_status_event follow work_order on work_order_id (retention, hold and purge follow the parent)
    [InlineData("app.work_order_asset")]
    [InlineData("app.work_order_status_event")]
    public async Task PEN13_GivenCatalog_WhenRead_ThenChildrenFollowWorkOrder(string table)
    {
        var row = await SuperScalarAsync<string>("""
            SELECT p.code || '|' || c.follows_column FROM rules.record_type c JOIN rules.record_type p ON p.id = c.follows_record_type_id
            WHERE c.table_name = @t
            """, ("t", table));
        Assert.Equal("work_order|work_order_id", row);
    }

    [Fact] // PEN-13-AC2 second half (contract 5): the registration of work_order was recorded as records.recordtype.registered (tenant audit or the platform log, builder's choice)
    public async Task PEN13_AC2_GivenSeededCatalog_WhenRegistrationLogRead_ThenWorkOrderRegistrationRecorded()
    {
        var typeId = await SuperScalarAsync<Guid>("SELECT id FROM rules.record_type WHERE code = 'work_order'");
        var inAudit = await SuperScalarAsync<long>("SELECT count(*) FROM audit.audit_event WHERE action = 'records.recordtype.registered' AND entity_id = @id", ("id", typeId));
        var inJobs = await SuperScalarAsync<long>(
            "SELECT count(*) FROM platform.platform_job_record WHERE job_kind = 'records.recordtype.registered' AND coalesce(related_ref, '') LIKE '%work_order%'");
        var inLog = await SuperScalarAsync<long>(
            "SELECT count(*) FROM platform.operator_action_log WHERE action = 'records.recordtype.registered' AND (entity_id = @id OR coalesce(detail::text, '') LIKE '%work_order%')", ("id", typeId));
        Assert.True(inAudit + inJobs + inLog >= 1, $"records.recordtype.registered for work_order (audit {inAudit}, job record {inJobs}, operator log {inLog})");
    }

    // ============================================================================ AC4 unknown table refused

    private static MethodInfo RegistrationCall()
    {
        var m = typeof(SystemSeeder).GetMethods(BindingFlags.Public | BindingFlags.Static)
            .FirstOrDefault(x => x.Name.StartsWith("RegisterRecordType", StringComparison.Ordinal));
        Assert.True(m is not null, "SystemSeeder has a public static RegisterRecordType* registration call (contract 5, the shared registration call a pack would use)");
        return m!;
    }

    private async Task InvokeRegistrationAsync(MethodInfo m, string fragmentJson)
    {
        await using var conn = await fx.OpenAsync(DbRole.Owner);
        var args = m.GetParameters().Select<ParameterInfo, object?>(p =>
            p.ParameterType == typeof(DatabaseOptions) ? fx.Db
            : p.ParameterType == typeof(NpgsqlConnection) ? conn
            : p.ParameterType == typeof(string) ? fragmentJson
            : p.ParameterType == typeof(JsonElement) ? JsonDocument.Parse(fragmentJson).RootElement
            : p.ParameterType == typeof(CancellationToken) ? CancellationToken.None
            : p.ParameterType == typeof(Guid) ? SystemActor.Id
            : throw new InvalidOperationException($"QA: cannot supply a {p.ParameterType.Name} to {m.Name}; state the registration signature")).ToArray();
        var result = m.Invoke(null, args);
        if (result is Task t) await t;
    }

    [Fact] // PEN-13-AC4: a registration naming a table that does not exist is refused with a clear message naming the table, and nothing is registered
    public async Task PEN13_AC4_GivenRegistrationOfUnknownTable_WhenRun_ThenRefusedWithClearMessageAndNothingRegistered()
    {
        var code = $"qa_r1b_bad_{Guid.NewGuid():N}"[..28];
        var fragment = $$"""[{ "code": "{{code}}", "name": "QA fixture unknown table", "module": "work", "table": "app.qa_no_such_table", "event": "created", "purge": false, "regulated": true }]""";

        var call = RegistrationCall();
        var ex = await Record.ExceptionAsync(() => InvokeRegistrationAsync(call, fragment));

        Assert.NotNull(ex);
        var inner = ex is TargetInvocationException tie ? tie.InnerException! : ex!;
        Assert.DoesNotContain("QA: cannot supply", inner.Message, StringComparison.Ordinal);
        Assert.Contains("app.qa_no_such_table", inner.Message, StringComparison.Ordinal);
        Assert.Equal(0L, await SuperScalarAsync<long>("SELECT count(*) FROM rules.record_type WHERE code = @c", ("c", code)));
    }

    [Fact] // PEN-13-AC4 negative control on the same call: a follower naming an unknown parent column table is refused too, nothing registered
    public async Task PEN13_AC4_GivenFollowerOfUnknownTable_WhenRun_ThenRefusedAndNothingRegistered()
    {
        var code = $"qa_r1b_child_{Guid.NewGuid():N}"[..28];
        var fragment = $$"""[{ "code": "{{code}}", "name": "QA fixture child", "module": "work", "table": "app.qa_missing_child", "event": "created", "purge": false, "follows": "work_order", "follows_column": "work_order_id" }]""";

        var call = RegistrationCall();
        var ex = await Record.ExceptionAsync(() => InvokeRegistrationAsync(call, fragment));

        Assert.NotNull(ex);
        var inner = ex is TargetInvocationException tie ? tie.InnerException! : ex!;
        Assert.Contains("app.qa_missing_child", inner.Message, StringComparison.Ordinal);
        Assert.Equal(0L, await SuperScalarAsync<long>("SELECT count(*) FROM rules.record_type WHERE code = @c", ("c", code)));
    }

    // ============================================================================ AC3 hold, retention status, export

    private async Task StampAsync(Guid org, Guid wo, DateTimeOffset closedAt) =>
        await fx.RunAsync(org, async sp => await sp.GetRequiredService<IRetentionStamper>().StampAsync(WorkOrderType, wo, closedAt));

    [Fact] // PEN-13-AC3 (ruling: work_order is not purge-supported, D18): a legal hold on a work order shows "held" in its retention status (SCR-AUD-007 API), IsHeld answers true, the eligibility listing does not include it, there is no purge path for work orders, and nothing is deleted
    public async Task PEN13_AC3_GivenWorkOrderUnderHold_WhenRetentionStatusRead_ThenHeldNotEligibleAndNothingDeleted()
    {
        var x = await SetupAsync(fx, "r3b-reg-ac3");
        await fx.ApprovePolicyAsync(x.O, WorkOrderType, 1, "day", R1bQa.PolicyFrom); // in force before the records' event (ruling 2)
        var wo = Id(await CreateOkAsync(x.Admin, NewWo(x, title: "Held work order")));
        var other = Id(await CreateOkAsync(x.Admin, NewWo(x, title: "Unheld work order")));
        await StampAsync(x.Org, wo, DateTimeOffset.UtcNow.AddDays(-30));
        await StampAsync(x.Org, other, DateTimeOffset.UtcNow.AddDays(-30));
        Assert.NotNull(await fx.StampStatusAsync(x.Org, wo)); // the stamp was written under the policy in force on the event date
        await fx.BackdateStampAsync(x.Org, wo, new DateOnly(2020, 1, 1));
        await fx.BackdateStampAsync(x.Org, other, new DateOnly(2020, 1, 1));

        var hold = await R2.OkJsonAsync(await x.Admin.PostAsync("/api/v1/records/holds", new { scopeKind = "record", scopeRecordId = wo, reason = "QA claim about this repair" }));
        await R2.OkJsonAsync(await x.Admin.PostAsync("/api/v1/records/eligibility/run", null));

        Assert.Equal("held", await fx.StampStatusAsync(x.Org, wo));
        Assert.Equal("eligible_kept", await fx.StampStatusAsync(x.Org, other)); // control: unheld and expired is eligible (still kept)
        Assert.True(await fx.RunAsync(x.Org, sp => sp.GetRequiredService<IRetentionStamper>().IsHeldAsync(WorkOrderType, wo)));
        var held = await R2.OkJsonAsync(await x.Admin.GetAsync("/api/v1/records/stamps?recordType=work_order&status=held"));
        Assert.Contains(held["items"]!.AsArray(), s => (string?)s!["recordId"] == wo.ToString() && (string?)s["recordTypeCode"] == WorkOrderType);
        var eligible = await R2.OkJsonAsync(await x.Admin.GetAsync("/api/v1/records/stamps?recordType=work_order&status=eligible_kept"));
        Assert.DoesNotContain(eligible["items"]!.AsArray(), s => (string?)s!["recordId"] == wo.ToString());
        Assert.Contains(eligible["items"]!.AsArray(), s => (string?)s!["recordId"] == other.ToString()); // control

        // no purge path exists for work orders (not purge-supported): a purge policy is refused, so nothing can be deleted
        var typeId = await fx.RecordTypeIdAsync(x.Org, WorkOrderType);
        await RefusedAsync(await x.Admin.PostAsync("/api/v1/records/purge-policies", new { recordTypeId = typeId }), (HttpStatusCode)422, null, "purge policy for work orders");
        Assert.Equal(2L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.work_order WHERE id IN (@w, @o)", ("w", wo), ("o", other)));
        Assert.NotNull(hold["id"]);
    }

    [Fact] // PEN-13-AC3: the complete organization export includes work orders and their children with no type-specific code
    public async Task PEN13_AC3_GivenWorkOrder_WhenCompleteExportRuns_ThenWorkOrderTablesAreInTheExport()
    {
        var x = await SetupAsync(fx, "r3b-reg-export");
        var wo = Id(await CreateOkAsync(x.Admin, NewWo(x, title: "Exported work order")));
        await StepAsync(x.Admin, wo, "approve");

        var exportId = await fx.RunAsync(x.Org, async sp =>
        {
            var svc = sp.GetRequiredService<ExportService>();
            var id = await svc.RequestAsync(new Modules.Exports.Contracts.ExportRequest("tenant_full", null, null, null, null, ["electronic"], null));
            await svc.RunTenantFullAsync(id);
            return id;
        });
        var files = await R2.DownloadExportAsync(x.Admin, exportId);

        foreach (var table in new[] { "app.work_order", "app.work_order_asset", "app.work_order_status_event", "app.work_order_clock" })
        {
            Assert.True(files.ContainsKey($"data/{table}.jsonl"), $"the export carries {table}");
            Assert.Contains(wo.ToString(), Encoding.UTF8.GetString(files[$"data/{table}.jsonl"]), StringComparison.Ordinal);
        }
    }

    // ============================================================================ AC5 tenant isolation

    [Fact] // PEN-13-AC5: organization B's administrator sees only B's holds and policies; A's work order hold id answers 404 (view and release)
    public async Task PEN13_AC5_GivenOrgAHoldAndPolicyOnWorkOrders_WhenOrgBAdministratorReads_ThenOnlyOwnAnd404()
    {
        var a = await SetupAsync(fx, "r3b-reg-isoa");
        var b = await SetupAsync(fx, "r3b-reg-isob");
        var aPolicy = await fx.ApproveRetentionAsync(a.O, WorkOrderType, 5, "year");
        var wo = Id(await CreateOkAsync(a.Admin, NewWo(a, title: "A held order")));
        var aHold = (string)(await R2.OkJsonAsync(await a.Admin.PostAsync("/api/v1/records/holds", new { scopeKind = "record", scopeRecordId = wo, reason = "QA A hold" })))["id"]!;

        await RefusedAsync(await b.Admin.GetAsync($"/api/v1/records/holds/{aHold}"), HttpStatusCode.NotFound, null, "B views A's hold");
        await RefusedAsync(await b.Admin.PostAsync($"/api/v1/records/holds/{aHold}/release", new { reason = "not mine", rowVersion = 1 }), HttpStatusCode.NotFound, null, "B releases A's hold");
        Assert.DoesNotContain(await OkArrayAsync(await b.Admin.GetAsync("/api/v1/records/holds"), "B holds"), h => (string?)h!["id"] == aHold);
        var typeId = await fx.RecordTypeIdAsync(b.Org, WorkOrderType);
        var bPolicies = await OkArrayAsync(await b.Admin.GetAsync($"/api/v1/records/policies?recordTypeId={typeId}"), "B policies");
        Assert.DoesNotContain(bPolicies, p => (string?)p!["id"] == aPolicy.ToString());
        Assert.Contains(await OkArrayAsync(await a.Admin.GetAsync($"/api/v1/records/policies?recordTypeId={typeId}"), "A policies"), p => (string?)p!["id"] == aPolicy.ToString()); // control
        Assert.Null((await R2.OkJsonAsync(await a.Admin.GetAsync($"/api/v1/records/holds/{aHold}")))["releasedAt"]?.GetValue<string?>());
    }
}
