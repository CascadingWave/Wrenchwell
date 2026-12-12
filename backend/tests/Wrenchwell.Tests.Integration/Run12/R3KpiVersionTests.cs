using System.Reflection;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Hosting;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run12.R12Insp;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 R3 (QA, red first): ruling F741 (Tier 1 KPI). cmp.clock_breaches now counts work-order, review-task and permit clocks (the RPT-15 left
/// join, F535), so the KPI's displayed definition must change by a NEW definition version (RPT-08: definitions are versioned data and a new
/// version never restates history), never by editing version 1 in place. How the code exposes versions (read on disk, R3 head):
/// K1. Each organization holds app.kpi_definition + app.kpi_definition_version rows (ReportingBaseline copies version 1 from KpiComputeRegistry
///     text at provisioning; existing organizations are reached only by an ITenantUpgradeStep run by TenantBaselineUpgrades /
///     ITenantProvisioning.EnsureBaselineUpgradesAsync). The version in force on a date is the latest approved one with effective_from on or
///     before it (KpiStore.InForce).
/// K2. GET /api/v1/kpis/{code}/definition answers the version in force today {definitionVersion, effectiveFrom, formulaText, inclusionRules,
///     timeBasis}; GET /api/v1/reports/kpis/{code} answers {current, versions[{versionNo, status, formulaText, effectiveFrom, effectiveTo}]}.
/// K3. A snapshot row is labelled with the version in force at its period end when first computed (KpiSnapshotService) and keeps it on repair;
///     GET /api/v1/kpis/{code}/values?siteId&amp;from&amp;to&amp;grain=day answers values[{periodStart, definitionVersion, asOf}].
/// QA reading: the release is modelled as an organization provisioned before R3 (set-up only: its cmp.clock_breaches holds the Run 6 version 1
/// text and nothing else) that the upgrade reaches on 2027-03-01. The test expects the upgrade to add version 2 (approved, effective the
/// upgrade's organization date, its text naming work order, review task and permit clocks), version 1 kept with its text and an end date, the
/// day 2027-02-20 computed before the upgrade still labelled 1, the day 2027-03-05 labelled 2, and a second upgrade adding nothing.
/// </summary>
public sealed class R3KpiVersionTests(TestDatabase fx)
{
    private const string Code = "cmp.clock_breaches";
    private const string OldText = "Clock breaches = the number of work orders with a breached deadline clock.";
    private const string Kpis = R2Pack.V1 + "/kpis";
    private const string Library = R2Pack.V1 + "/reports/kpis";

    /// <summary>Set-up only (superuser, triggers off; the product never does this): the organization's cmp.clock_breaches is the pre-R3 version 1 alone
    /// (its text and its parameters as stored before R3: no clock_subjects; F743 amendment).</summary>
    private static async Task PreR3Async(TestDatabase fx, Guid org)
    {
        await using var super = await fx.OpenAsync(DbRole.Super);
        await using var tx = await super.BeginTransactionAsync();
        await Sql.ExecAsync(super, "SET LOCAL session_replication_role = replica");
        const string def = "(SELECT id FROM app.kpi_definition WHERE org_id = @o AND code = @c)";
        await Sql.ExecAsync(super, $"DELETE FROM app.kpi_snapshot WHERE org_id = @o AND kpi_definition_id = {def}", ("o", org), ("c", Code));
        await Sql.ExecAsync(super, $"DELETE FROM app.kpi_definition_version WHERE org_id = @o AND kpi_definition_id = {def} AND version_no > 1", ("o", org), ("c", Code));
        await Sql.ExecAsync(super, $"""
            UPDATE app.kpi_definition_version SET formula_text = @t, parameters = jsonb_build_object(), effective_from = DATE '2026-11-01', effective_to = NULL
            WHERE org_id = @o AND kpi_definition_id = {def} AND version_no = 1
            """, ("o", org), ("c", Code), ("t", OldText));
        await tx.CommitAsync();
    }

    /// <summary>The release upgrade of one organization at <paramref name="at"/> (what TenantBaselineUpgrades runs at Worker start); the rows it added.</summary>
    private static async Task<int> UpgradeAsync(Guid org, DateTimeOffset at)
    {
        Now = at;
        return await JobServices.GetRequiredService<IUnitOfWork>().RunAsync(org, sp => sp.GetRequiredService<ITenantProvisioning>().EnsureBaselineUpgradesAsync(CancellationToken.None));
    }

    /// <summary>The KPI snapshot job for one organization at <paramref name="at"/>, forced (the hour gate and the once-a-day mark do not decide).</summary>
    private static async Task SnapshotAsync(Guid org, DateTimeOffset at)
    {
        var type = JobType("KpiSnapshotJob");
        Assert.True(type is not null, "KpiSnapshotJob exists");
        var run = type!.GetMethod("RunInScopeAsync", BindingFlags.Public | BindingFlags.Static);
        Assert.True(run is not null, "KpiSnapshotJob.RunInScopeAsync exists");
        Now = at;
        var task = (Task)run!.Invoke(null, [JobServices.GetRequiredService<IServiceScopeFactory>(), org, CancellationToken.None, true])!;
        await task;
    }

    /// <summary>Set-up only (superuser, triggers off): the deadline clock of the procedure's inspection task breached at <paramref name="at"/>.</summary>
    private static async Task BreachedAsync(TestDatabase fx, Guid org, IEnumerable<Guid> headers, DateTimeOffset at)
    {
        await using var super = await fx.OpenAsync(DbRole.Super);
        await using var tx = await super.BeginTransactionAsync();
        await Sql.ExecAsync(super, "SET LOCAL session_replication_role = replica");
        await Sql.ExecAsync(super, """
            UPDATE app.work_order_clock k SET breached_at = @at FROM app.review_task t
            WHERE t.org_id = @o AND k.org_id = t.org_id AND k.id = t.clock_id AND t.subject_kind = 'pack_record' AND t.subject_id = ANY(@h)
            """, ("o", org), ("at", at), ("h", headers.ToArray()));
        await tx.CommitAsync();
    }

    // Run 12 R3 (disclosed amendment, F743): ruling F743 rejected a release-approved version (F742c). The upgrade now writes version 2 as a DRAFT
    // (created by the system actor) that a person approves through the existing path; version 1 stays in force until then, and the calculator
    // counts what the version in force names (its clock_subjects). The test proves: after the upgrade v2 is a draft and v1 rules (work order
    // clocks only: a review task clock breached on 2027-03-05 is not counted); a second person approves v2 (effective 2027-04-01, the next month
    // start); the day 2027-04-05 carries v2 and counts the review task clock breached that day; the idempotency assertions are kept.
    [Fact] // F741 / F743 / RPT-08: the upgrade drafts cmp.clock_breaches version 2 naming the clocks it counts; v1 stays in force (work order clocks only) until a person approves v2; then v2 counts review task clocks; a second upgrade adds nothing
    public async Task F741_GivenPreR3Organization_WhenUpgraded_ThenNewKpiVersionAndHistoryKept()
    {
        var w = await WorldAsync(fx, "k-f741", Chi(2027, 2, 1, 9), "ECP-031", authorizedRoster: false);
        var (_, headersB) = await ProcedureAsync(fx, w, "ECP-032", Chi(2027, 2, 1, 10));
        var x = w.X;
        await PreR3Async(fx, x.Org);
        await BreachedAsync(fx, x.Org, w.Headers, Chi(2027, 3, 5, 12));
        await BreachedAsync(fx, x.Org, headersB, Chi(2027, 4, 5, 12));
        await SnapshotAsync(x.Org, Chi(2027, 2, 21, 10));
        await UpgradeAsync(x.Org, Chi(2027, 3, 1, 9));
        await SnapshotAsync(x.Org, Chi(2027, 3, 6, 10));
        Now = Chi(2027, 3, 6, 11);

        // after the upgrade: version 2 is a draft (system actor, effective the next month start); version 1 still in force with its text
        var def = await R9Calc.OkAsync(await x.AdminA.GetAsync($"{Kpis}/{Code}/definition"), "the definition in force");
        Assert.Equal("1", R9Calc.S(def, "definitionVersion"));
        Assert.Equal(OldText, R9Calc.S(def, "formulaText"));
        var lib = await R9Calc.OkAsync(await x.AdminA.GetAsync($"{Library}/{Code}"), "the KPI library entry");
        var draft = (lib["versions"] as JsonArray)!.OfType<JsonObject>().Single(v => (int?)v["versionNo"] == 2);
        Assert.Equal("draft", R9Calc.S(draft, "status"));
        Assert.Equal("2027-04-01", R9Calc.S(draft, "effectiveFrom"));
        var text = (R9Calc.S(draft, "formulaText") ?? string.Empty).ToLowerInvariant();
        foreach (var kind in new[] { "work order", "review task", "permit" }) Assert.Contains(kind, text, StringComparison.Ordinal);
        Assert.NotEqual(OldText.ToLowerInvariant(), text);
        Assert.Equal(1L, await fx.CountAsync(x.Org, """
            SELECT count(*) FROM app.kpi_definition_version v JOIN app.kpi_definition d ON d.id = v.kpi_definition_id
            WHERE d.code = @c AND v.version_no = 2 AND v.created_by = @s AND v.approved_by IS NULL
            """, ("c", Code), ("s", SystemActor.Id)));

        Assert.Equal(0, await UpgradeAsync(x.Org, Chi(2027, 3, 7, 9)));
        Assert.Equal(2L, await fx.CountAsync(x.Org, """
            SELECT count(*) FROM app.kpi_definition_version v JOIN app.kpi_definition d ON d.id = v.kpi_definition_id WHERE d.code = @c
            """, ("c", Code)));

        // a second person (not the system, not the drafter) approves version 2 before its date
        Now = Chi(2027, 3, 10, 9);
        await R9Calc.OkAsync(await Wrenchwell.Tests.Integration.Run6.Rpt.WriteAsync(x.AdminA, $"{Library}/{Code}/versions/2/approve", new { }), "a person approves version 2");
        await SnapshotAsync(x.Org, Chi(2027, 4, 6, 10));
        Now = Chi(2027, 4, 6, 11);

        def = await R9Calc.OkAsync(await x.AdminA.GetAsync($"{Kpis}/{Code}/definition"), "the definition in force after approval");
        Assert.Equal("2", R9Calc.S(def, "definitionVersion"));
        Assert.Equal("2027-04-01", R9Calc.S(def, "effectiveFrom"));
        lib = await R9Calc.OkAsync(await x.AdminA.GetAsync($"{Library}/{Code}"), "the KPI library entry after approval");
        var versions = (lib["versions"] as JsonArray)!.OfType<JsonObject>().ToList();
        var v1 = versions.Single(v => (int?)v["versionNo"] == 1);
        Assert.Equal(OldText, R9Calc.S(v1, "formulaText"));
        Assert.Equal("2027-03-31", R9Calc.S(v1, "effectiveTo"));
        Assert.Equal("approved", R9Calc.S(versions.Single(v => (int?)v["versionNo"] == 2), "status"));
        Assert.Equal(1L, await fx.CountAsync(x.Org, """
            SELECT count(*) FROM app.kpi_definition_version v JOIN app.kpi_definition d ON d.id = v.kpi_definition_id
            WHERE d.code = @c AND v.version_no = 2 AND v.approved_by = @a AND v.approved_by <> v.created_by
            """, ("c", Code), ("a", x.AdminAId)));

        var values = await R9Calc.OkAsync(await x.AdminA.GetAsync($"{Kpis}/{Code}/values?siteId={x.South}&from=2027-02-20&to=2027-04-05&grain=day"), "the values");
        var list = (values["values"] as JsonArray)!.OfType<JsonObject>().ToList();
        JsonObject? On(string day) => list.SingleOrDefault(v => R9Calc.S(v, "periodStart") == day);
        Assert.Equal("1", R9Calc.S(On("2027-02-20"), "definitionVersion"));
        Assert.Equal("1", R9Calc.S(On("2027-03-05"), "definitionVersion"));
        Assert.NotEqual(1m, (decimal?)On("2027-03-05")?["value"]); // version 1 counts work order clocks only: the review task breach is not counted
        Assert.Equal("2", R9Calc.S(On("2027-04-05"), "definitionVersion"));
        Assert.Equal(1m, (decimal?)On("2027-04-05")?["value"]); // version 2 counts the review task clock breached that day

        Assert.Equal(0, await UpgradeAsync(x.Org, Chi(2027, 4, 7, 9)));
        Assert.Equal(2L, await fx.CountAsync(x.Org, """
            SELECT count(*) FROM app.kpi_definition_version v JOIN app.kpi_definition d ON d.id = v.kpi_definition_id WHERE d.code = @c
            """, ("c", Code)));
    }

    [Fact] // F741 (Developer, R3b): a NEWLY provisioned organization's version 1 already states the current definition (the registry text), and the release upgrade adds no version to it
    public async Task F741_GivenNewOrganization_WhenProvisioned_ThenVersion1StatesTheClocksAndUpgradeAddsNothing()
    {
        var x = await R12Pack.OrgAsync(fx, "k-f741-new", Chi(2027, 3, 1, 9));
        await UpgradeAsync(x.Org, Chi(2027, 3, 2, 9));
        Now = Chi(2027, 3, 2, 10);

        var def = await R9Calc.OkAsync(await x.AdminA.GetAsync($"{Kpis}/{Code}/definition"), "the definition in force");
        Assert.Equal("1", R9Calc.S(def, "definitionVersion"));
        var text = (R9Calc.S(def, "formulaText") ?? string.Empty).ToLowerInvariant();
        foreach (var kind in new[] { "work order", "review task", "permit" }) Assert.Contains(kind, text, StringComparison.Ordinal);
        Assert.NotEqual(OldText.ToLowerInvariant(), text);
        Assert.Equal(1L, await fx.CountAsync(x.Org, """
            SELECT count(*) FROM app.kpi_definition_version v JOIN app.kpi_definition d ON d.id = v.kpi_definition_id WHERE d.code = @c
            """, ("c", Code)));
    }
}
