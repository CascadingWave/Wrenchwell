using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Modules.Reporting.Contracts;
using Wrenchwell.Hosting;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run12.R12Insp;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run17;

/// <summary>
/// Run 17 R2, FX17-14 / OR56 (QA, red first; ruling F1905, RS KPI definition). The inv.stock_value definition changed in Run 16 (FIFO-aware valuation
/// unit cost): system-seed.json:459 carries the corrected source_note and KpiComputeRegistry.cs:251 the FIFO-aware formula text, but ReportingBaseline
/// (ReportingBaseline.cs:29-64) seeds only MISSING codes, so an organization provisioned before Run 16 keeps "Stock balances and average cost" and the
/// version 1 text "... x average unit cost ...". KpiDefinitionRevisions (the Run 12 precedent) is idempotent by canonical PARAMETERS, and
/// inv.stock_value's parameters are {} in both texts, so a revision entry built like the Run 12 one would be skipped.
/// CONTRACT (F1905): the tenant upgrade step (ITenantProvisioning.EnsureBaselineUpgradesAsync, what TenantBaselineUpgrades runs) for an
/// organization whose inv.stock_value still has the old text: (a) updates app.kpi_definition.source_note (mutable) to the seed text; (b) drafts ONE
/// next version (status draft, created_by the system actor, approved_by null, change_reason and citation set) whose formula_text is the registry's
/// FIFO-aware text (= the version 1 text of an organization provisioned now); version 1 keeps its text and stays approved and in force (WW003,
/// no SQL update of approved text); (c) a second upgrade drafts nothing more (idempotent by text); (d) an organization already corrected is untouched;
/// (e) another organization is unaffected; (f) the draft is approved only by a person (the existing path), never automatically.
/// Set-up only (superuser, triggers off: session_replication_role = replica; the product never does this): an "existing organization" is a
/// freshly provisioned one whose inv.stock_value rows are set back to the pre-Run-16 text (source_note, and version 1's formula_text and
/// inclusion_rules as 1bb6b03d's registry wrote them), all other versions of that KPI removed.
/// </summary>
public sealed class Run17RoundR2KpiDefinitionTests(TestDatabase fx)
{
    private const string Code = "inv.stock_value";
    private const string OldSourceNote = "Stock balances and average cost; spec R 12.4";
    private const string NewSourceNote = "Stock balances and the valuation unit cost (average, or FIFO open layers: app.part_valuation); spec R 12.4";
    private const string OldFormula = "Stock value = the sum of on-hand quantity x average unit cost, in USD, by site and storeroom.";
    private const string OldInclusion = "Parts with no cost are left out and counted.";
    private const string Library = R2Pack.V1 + "/reports/kpis";
    private const string Kpis = R2Pack.V1 + "/kpis";
    private const string Def = "(SELECT id FROM app.kpi_definition WHERE org_id = @o AND code = @c)";

    /// <summary>Set-up only (superuser, triggers off): the organization's inv.stock_value is the pre-Run-16 definition (old source note, version 1 old text, alone).</summary>
    private static async Task PreRun16Async(TestDatabase fx, Guid org)
    {
        await using var super = await fx.OpenAsync(DbRole.Super);
        await using var tx = await super.BeginTransactionAsync();
        await Sql.ExecAsync(super, "SET LOCAL session_replication_role = replica");
        await Sql.ExecAsync(super, $"DELETE FROM app.kpi_snapshot WHERE org_id = @o AND kpi_definition_id = {Def}", ("o", org), ("c", Code));
        await Sql.ExecAsync(super, $"DELETE FROM app.kpi_definition_version WHERE org_id = @o AND kpi_definition_id = {Def} AND version_no > 1", ("o", org), ("c", Code));
        await Sql.ExecAsync(super, $"""
            UPDATE app.kpi_definition_version SET formula_text = @t, inclusion_rules = @i, effective_from = DATE '2026-11-01', effective_to = NULL
            WHERE org_id = @o AND kpi_definition_id = {Def} AND version_no = 1
            """, ("o", org), ("c", Code), ("t", OldFormula), ("i", OldInclusion));
        await Sql.ExecAsync(super, "UPDATE app.kpi_definition SET source_note = @n WHERE org_id = @o AND code = @c", ("o", org), ("c", Code), ("n", OldSourceNote));
        await tx.CommitAsync();
    }

    private static async Task<int> UpgradeAsync(Guid org, DateTimeOffset at)
    {
        Now = at;
        return await JobServices.GetRequiredService<IUnitOfWork>().RunAsync(org, sp => sp.GetRequiredService<ITenantProvisioning>().EnsureBaselineUpgradesAsync(CancellationToken.None));
    }

    /// <summary>inv.stock_value's versions of the organization (superuser read): version_no|status|created_by|approved_by|formula_text|change_reason|citation.</summary>
    private static async Task<List<string[]>> VersionsAsync(TestDatabase fx, Guid org)
    {
        await using var super = await fx.OpenAsync(DbRole.Super);
        var rows = await Sql.RowsAsync(super, $"""
            SELECT version_no, status, created_by, coalesce(approved_by::text, 'null'), replace(formula_text, '|', '/'), coalesce(replace(change_reason, '|', '/'), ''), coalesce(replace(citation, '|', '/'), '')
            FROM app.kpi_definition_version WHERE org_id = @o AND kpi_definition_id = {Def} ORDER BY version_no
            """, ("o", org), ("c", Code));
        return [.. rows.Select(r => r.Split('|'))];
    }

    private static async Task<string?> SourceNoteAsync(TestDatabase fx, Guid org)
    {
        await using var super = await fx.OpenAsync(DbRole.Super);
        return await Sql.ScalarAsync<string?>(super, "SELECT source_note FROM app.kpi_definition WHERE org_id = @o AND code = @c", ("o", org), ("c", Code));
    }

    /// <summary>The registry's current (FIFO-aware) text: what ReportingBaseline writes as version 1 for an organization provisioned now.</summary>
    private async Task<string> CurrentRegistryTextAsync(Guid freshOrg)
    {
        var v = await VersionsAsync(fx, freshOrg);
        Assert.True(v.Count == 1, $"a freshly provisioned organization has inv.stock_value version 1 only: {v.Count}");
        Assert.Contains("FIFO", v[0][4], StringComparison.Ordinal);
        Assert.NotEqual(OldFormula, v[0][4]);
        return v[0][4];
    }

    [Fact] // FX17-14 / OR56 (red first): an organization with the pre-Run-16 text gets the seed source note and ONE system-drafted version 2 with the FIFO-aware text; version 1 stays approved and in force with its old text; a second upgrade adds nothing
    public async Task FX17_14_GivenOrgWithOldStockValueText_WhenUpgraded_ThenSourceNoteCorrectedAndOneDraftWithFifoText()
    {
        var fresh = await R12Pack.OrgAsync(fx, "r17-kpi-ref", Chi(2027, 3, 1, 9));
        var registryText = await CurrentRegistryTextAsync(fresh.Org);
        var x = await R12Pack.OrgAsync(fx, "r17-kpi-old", Chi(2027, 3, 1, 9));
        await PreRun16Async(fx, x.Org);
        Assert.Equal(OldSourceNote, await SourceNoteAsync(fx, x.Org));

        await UpgradeAsync(x.Org, Chi(2027, 3, 2, 9));

        Assert.Equal(NewSourceNote, await SourceNoteAsync(fx, x.Org));
        Assert.Equal(await SourceNoteAsync(fx, fresh.Org), await SourceNoteAsync(fx, x.Org)); // the same text a new organization gets
        var versions = await VersionsAsync(fx, x.Org);
        Assert.True(versions.Count == 2, $"exactly one new version is drafted: {string.Join(" ; ", versions.Select(v => string.Join(",", v.Take(4))))}");
        var v1 = versions[0];
        Assert.Equal("1", v1[0]);
        Assert.Equal("approved", v1[1]);
        Assert.Equal(OldFormula, v1[4]); // approved text is never rewritten (WW003)
        var v2 = versions[1];
        Assert.Equal("2", v2[0]);
        Assert.Equal("draft", v2[1]);
        Assert.Equal(SystemActor.Id.ToString(), v2[2]);
        Assert.Equal("null", v2[3]); // never approved automatically (two-person rule kept)
        Assert.Equal(registryText, v2[4]);
        Assert.False(string.IsNullOrWhiteSpace(v2[5]), "the draft carries a change reason (required from version 2)");
        Assert.False(string.IsNullOrWhiteSpace(v2[6]), "the draft carries a citation");
        Assert.Equal(1L, await R9Calc.AuditAsync(fx, x.Org, ReportingEvents.KpiVersionDrafted));

        // the version in force is still version 1 with the old text until a person approves the draft
        Now = Chi(2027, 3, 2, 10);
        var def = await R9Calc.OkAsync(await x.AdminA.GetAsync($"{Kpis}/{Code}/definition"), "the definition in force");
        Assert.Equal("1", R9Calc.S(def, "definitionVersion"));
        Assert.Equal(OldFormula, R9Calc.S(def, "formulaText"));

        // idempotent by text: a second (and third) upgrade drafts nothing and leaves the source note
        await UpgradeAsync(x.Org, Chi(2027, 3, 3, 9));
        await UpgradeAsync(x.Org, Chi(2027, 3, 4, 9));
        Assert.Equal(2, (await VersionsAsync(fx, x.Org)).Count);
        Assert.Equal(NewSourceNote, await SourceNoteAsync(fx, x.Org));
        Assert.Equal(1L, await R9Calc.AuditAsync(fx, x.Org, ReportingEvents.KpiVersionDrafted));
    }

    [Fact] // FX17-14 / OR56 (red first): a person (not the system drafter) approves the drafted version 2 through the existing path; from its date the definition in force is the FIFO-aware text; a later upgrade drafts nothing more
    public async Task FX17_14_GivenDraftedFifoVersion_WhenPersonApproves_ThenInForceFromItsDateAndNoFurtherDraft()
    {
        var x = await R12Pack.OrgAsync(fx, "r17-kpi-appr", Chi(2027, 3, 1, 9));
        await PreRun16Async(fx, x.Org);
        await UpgradeAsync(x.Org, Chi(2027, 3, 2, 9));
        var drafted = await VersionsAsync(fx, x.Org);
        Assert.True(drafted.Count == 2 && drafted[1][1] == "draft", "precondition: the upgrade drafted version 2");

        Now = Chi(2027, 3, 10, 9);
        var lib = await R9Calc.OkAsync(await x.AdminA.GetAsync($"{Library}/{Code}"), "the KPI library entry");
        var draft = (lib["versions"] as JsonArray)!.OfType<JsonObject>().Single(v => (int?)v["versionNo"] == 2);
        var from = R9Calc.S(draft, "effectiveFrom");
        Assert.False(string.IsNullOrEmpty(from), "the draft has an effective date");
        await R9Calc.OkAsync(await Wrenchwell.Tests.Integration.Run6.Rpt.WriteAsync(x.AdminA, $"{Library}/{Code}/versions/2/approve", new { }), "a person approves version 2");

        var after = await VersionsAsync(fx, x.Org);
        Assert.Equal("approved", after[1][1]);
        Assert.Equal(x.AdminAId.ToString(), after[1][3]);
        Assert.NotEqual(after[1][2], after[1][3]); // approver differs from the drafter

        var day = DateOnly.ParseExact(from!, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        Now = Chi(day.Year, day.Month, day.Day, 12);
        var def = await R9Calc.OkAsync(await x.AdminA.GetAsync($"{Kpis}/{Code}/definition"), "the definition in force on the draft's date");
        Assert.Equal("2", R9Calc.S(def, "definitionVersion"));
        Assert.Contains("FIFO", R9Calc.S(def, "formulaText") ?? string.Empty, StringComparison.Ordinal);

        await UpgradeAsync(x.Org, Chi(day.Year, day.Month, day.Day, 13));
        Assert.Equal(2, (await VersionsAsync(fx, x.Org)).Count);
    }

    [Fact] // FX17-14 / OR56 (pin, expected green): an organization provisioned with the current definition is untouched by the upgrade (no draft, source note unchanged)
    public async Task FX17_14_GivenOrgAlreadyCorrected_WhenUpgraded_ThenNothingChanges()
    {
        var x = await R12Pack.OrgAsync(fx, "r17-kpi-new", Chi(2027, 3, 1, 9));
        var before = await VersionsAsync(fx, x.Org);
        var note = await SourceNoteAsync(fx, x.Org);
        Assert.Equal(NewSourceNote, note);

        await UpgradeAsync(x.Org, Chi(2027, 3, 2, 9));
        await UpgradeAsync(x.Org, Chi(2027, 3, 3, 9));

        var after = await VersionsAsync(fx, x.Org);
        Assert.Equal(before.Select(v => string.Join("|", v)), after.Select(v => string.Join("|", v)));
        Assert.Equal(note, await SourceNoteAsync(fx, x.Org));
        Assert.Equal(0L, await R9Calc.AuditAsync(fx, x.Org, ReportingEvents.KpiVersionDrafted));
    }

    [Fact] // FX17-14 / OR56 (red first, cross-organization): two organizations with the old text; only A is upgraded: A corrected, B keeps its old note and version 1 alone; B's own upgrade later corrects B only
    public async Task FX17_14_GivenTwoOldOrgs_WhenOnlyAUpgraded_ThenBUnaffected()
    {
        var a = await R12Pack.OrgAsync(fx, "r17-kpi-xa", Chi(2027, 3, 1, 9));
        var b = await R12Pack.OrgAsync(fx, "r17-kpi-xb", Chi(2027, 3, 1, 9));
        await PreRun16Async(fx, a.Org);
        await PreRun16Async(fx, b.Org);

        await UpgradeAsync(a.Org, Chi(2027, 3, 2, 9));

        Assert.Equal(NewSourceNote, await SourceNoteAsync(fx, a.Org));
        Assert.Equal(2, (await VersionsAsync(fx, a.Org)).Count);
        Assert.Equal(OldSourceNote, await SourceNoteAsync(fx, b.Org));
        var bv = await VersionsAsync(fx, b.Org);
        Assert.Single(bv);
        Assert.Equal(OldFormula, bv[0][4]);
        Assert.Equal(0L, await R9Calc.AuditAsync(fx, b.Org, ReportingEvents.KpiVersionDrafted));
        // the draft rows are the organization's own (B's application role sees none of A's versions)
        Assert.Equal(0L, await fx.CountAsync(b.Org, "SELECT count(*) FROM app.kpi_definition_version WHERE org_id = @a", ("a", a.Org)));

        await UpgradeAsync(b.Org, Chi(2027, 3, 3, 9));
        Assert.Equal(NewSourceNote, await SourceNoteAsync(fx, b.Org));
        Assert.Equal(2, (await VersionsAsync(fx, b.Org)).Count);
        Assert.Equal(2, (await VersionsAsync(fx, a.Org)).Count);
    }
}
