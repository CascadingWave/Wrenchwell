using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Data;
using Wrenchwell.Hosting;
using Wrenchwell.Modules.Imports.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Infrastructure.R5Meters;

namespace Wrenchwell.Tests.Integration.Meters;

/// <summary>
/// The CSV templates "meter_readings" (PLT-34 AC4) and "meters", called the way the import framework (PLT-31, builder
/// R5a) calls them: ApplyRowAsync row by row inside one tenant transaction, the dry run rolled back, the commit run
/// committed, with the same code. The framework's own parts (parsing, all-or-nothing versus skip-bad-rows, the error
/// file) are tested with the framework.
/// </summary>
public sealed class MeterImportTemplateTests(TestDatabase fx)
{
    private static Dictionary<string, string?> Row(params (string Key, string? Value)[] cells) => cells.ToDictionary(c => c.Key, c => c.Value);

    private async Task<T> InTransactionAsync<T>(Guid org, bool commit, Func<IServiceProvider, Task<T>> work, Guid? userId = null)
    {
        await using var scope = fx.Services.CreateAsyncScope();
        var sp = scope.ServiceProvider;
        var actor = sp.GetRequiredService<ActorContext>();
        actor.OrgId = org;
        if (userId is { } u) actor.SetUser(org, u, "Import user", null);
        var db = sp.GetRequiredService<AppDbContext>();
        await db.BeginTenantScopeAsync(org);
        try
        {
            var result = await work(sp);
            if (commit) await db.CommitTenantScopeAsync();
            else await db.RollbackTenantScopeAsync();
            return result;
        }
        catch
        {
            if (db.InTenantScope) await db.RollbackTenantScopeAsync();
            throw;
        }
    }

    private static IImportTemplate Template(IServiceProvider sp, string kind) => sp.GetServices<IImportTemplate>().Single(t => t.TargetKind == kind);

    [Fact] // PLT-34 AC4: a valid row, a duplicate row and a bad unit: the dry run reports three outcomes with the same code as commit and writes nothing; the commit stores one reading
    public async Task PLT34_AC4_GivenReadingsCsvRows_WhenDryRunThenCommit_ThenSameOutcomesAndOnlyCommitPersists()
    {
        var c = await fx.NewAssetAsync();
        var meter = await CreateMeterAsync(c.Admin, c.Asset, Meter("Run hours", c.Hours, source: "csv"));
        var tag = await TagAsync(c.Admin, c.Asset);
        var org = c.Org.Org.OrgId;
        var rows = new[]
        {
            Row(("external_key", "PLC-1"), ("asset_tag", tag), ("meter_name", "run hours"), ("observed_at", "2026-10-20T08:00:00-05:00"), ("value", "1,200.5"), ("unit", "hours")),
            Row(("external_key", "PLC-1"), ("asset_tag", tag), ("meter_name", "Run hours"), ("observed_at", "2026-10-20T08:00:00-05:00"), ("value", "1200.5"), ("unit", "Hours")),
            Row(("external_key", "PLC-2"), ("asset_tag", tag), ("meter_name", "Run hours"), ("observed_at", "2026-10-20T09:00:00-05:00"), ("value", "1201"), ("unit", "miles")),
        };

        async Task<List<ImportRowOutcome>> RunAsync(bool commit) => await InTransactionAsync(org, commit, async sp =>
        {
            var t = Template(sp, "meter_readings");
            var outcomes = new List<ImportRowOutcome>();
            for (var i = 0; i < rows.Length; i++) outcomes.Add(await t.ApplyRowAsync(new ImportRowContext(Ids.New(), "IMP-QA", i + 1, "create_only", !commit), rows[i]));
            return outcomes;
        });

        var dry = await RunAsync(false);
        Assert.Equal([ImportOutcomes.Created, ImportOutcomes.Unchanged, ImportOutcomes.Error], dry.Select(o => o.Outcome));
        Assert.Equal("unit", dry[2].Messages.Single().Column);
        Assert.Equal(0, await fx.CountAsync(org, "SELECT count(*) FROM app.meter_reading WHERE meter_id = @m", ("m", meter)));

        var commitRun = await RunAsync(true);
        Assert.Equal(dry.Select(o => (o.Outcome, o.Messages.Count)), commitRun.Select(o => (o.Outcome, o.Messages.Count)));
        Assert.Equal(1, await fx.CountAsync(org, "SELECT count(*) FROM app.meter_reading WHERE meter_id = @m AND source = 'csv' AND source_ref = 'PLC-1'", ("m", meter)));
        Assert.Equal(1200.5m, Num((await SummaryAsync(c.Admin, meter))["current"]!["value"]));
        Assert.Equal(1, await fx.CountAsync(org, "SELECT count(*) FROM audit.audit_event WHERE action = 'meter_reading.recorded' AND entity_id = @r", ("r", commitRun[0].TargetRecordId!.Value)));

        // re-importing the same file: the good row is unchanged, nothing new is written
        var again = await RunAsync(true);
        Assert.Equal(ImportOutcomes.Unchanged, again[0].Outcome);
        Assert.Equal(1, await fx.CountAsync(org, "SELECT count(*) FROM app.meter_reading WHERE meter_id = @m", ("m", meter)));
    }

    [Fact] // PLT-34 AC4 bad rows: missing columns, not a number, unknown asset or meter, future time, same key with another value, a lower value is stored flagged with a warning
    public async Task PLT34_AC4_GivenBadReadingRows_WhenApplied_ThenErrorsByColumnAndWarnings()
    {
        var c = await fx.NewAssetAsync();
        var meter = await CreateMeterAsync(c.Admin, c.Asset, Meter("Run hours", c.Hours));
        var tag = await TagAsync(c.Admin, c.Asset);
        var org = c.Org.Org.OrgId;
        var future = DateTimeOffset.UtcNow.AddDays(2).ToString("yyyy-MM-ddTHH:mm:ssZ");
        var outcomes = await InTransactionAsync(org, false, async sp =>
        {
            var t = Template(sp, "meter_readings");
            var ctx = new ImportRowContext(Ids.New(), "IMP-QA", 1, "create_only", true);
            return new[]
            {
                await t.ApplyRowAsync(ctx, Row(("asset_tag", tag), ("meter_name", "Run hours"), ("observed_at", "2026-10-20 08:00"))),
                await t.ApplyRowAsync(ctx, Row(("asset_tag", tag), ("meter_name", "Run hours"), ("observed_at", "2026-10-20 08:00"), ("value", "lots"))),
                await t.ApplyRowAsync(ctx, Row(("asset_tag", "NO-SUCH-TAG"), ("meter_name", "Run hours"), ("observed_at", "2026-10-20 08:00"), ("value", "1"))),
                await t.ApplyRowAsync(ctx, Row(("asset_tag", tag), ("meter_name", "Odometer"), ("observed_at", "2026-10-20 08:00"), ("value", "1"))),
                await t.ApplyRowAsync(ctx, Row(("asset_tag", tag), ("meter_name", "Run hours"), ("observed_at", "yesterday-ish"), ("value", "1"))),
                await t.ApplyRowAsync(ctx, Row(("asset_tag", tag), ("meter_name", "Run hours"), ("observed_at", future), ("value", "1"))),
                await t.ApplyRowAsync(ctx, Row(("external_key", "K1"), ("asset_tag", tag), ("meter_name", "Run hours"), ("observed_at", "2026-10-20 08:00"), ("value", "500"))),
                await t.ApplyRowAsync(ctx, Row(("external_key", "K1"), ("asset_tag", tag), ("meter_name", "Run hours"), ("observed_at", "2026-10-20 08:00"), ("value", "501"))),
                await t.ApplyRowAsync(ctx, Row(("external_key", "K2"), ("asset_tag", tag), ("meter_name", "Run hours"), ("observed_at", "2026-10-21 08:00"), ("value", "400"))),
                await t.ApplyRowAsync(ctx, Row(("asset_tag", tag), ("meter_name", "Run hours"), ("observed_at", "2026-10-22 08:00"), ("value", "-3"))),
            };
        });

        Assert.Equal("value", outcomes[0].Messages.Single().Column);
        Assert.Equal("value", outcomes[1].Messages.Single().Column);
        Assert.Equal("asset_tag", outcomes[2].Messages.Single().Column);
        Assert.Equal("meter_name", outcomes[3].Messages.Single().Column);
        Assert.Equal("observed_at", outcomes[4].Messages.Single().Column);
        Assert.Equal("observed_at", outcomes[5].Messages.Single().Column);
        Assert.Equal(ImportOutcomes.Created, outcomes[6].Outcome);
        Assert.Equal(ImportOutcomes.Error, outcomes[7].Outcome);
        Assert.Contains("source reference", outcomes[7].Messages.Single().Text);
        Assert.Equal(ImportOutcomes.Created, outcomes[8].Outcome);
        Assert.True(outcomes[8].Messages.Single().IsWarning);
        Assert.Equal("value", outcomes[9].Messages.Single().Column);
        Assert.All(outcomes.Where(o => o.Outcome == ImportOutcomes.Error), o => Assert.NotEmpty(o.Messages));
        Assert.Equal(0, await fx.CountAsync(org, "SELECT count(*) FROM app.meter_reading WHERE meter_id = @m", ("m", meter))); // rolled back
    }

    [Fact] // the local time in a CSV is read in the site's time zone (C5): 08:00 in America/Chicago on 2026-10-20 is 13:00 UTC
    public async Task PLT34_AC4_GivenLocalTimeWithoutOffset_WhenImported_ThenReadInSiteZone()
    {
        var c = await fx.NewAssetAsync();
        var meter = await CreateMeterAsync(c.Admin, c.Asset, Meter("Run hours", c.Hours));
        var tag = await TagAsync(c.Admin, c.Asset);
        var org = c.Org.Org.OrgId;
        await InTransactionAsync(org, true, async sp =>
            await Template(sp, "meter_readings").ApplyRowAsync(new ImportRowContext(Ids.New(), "IMP-QA", 1, "create_only", false),
                Row(("asset_tag", tag), ("meter_name", "Run hours"), ("observed_at", "2026-10-20 08:00"), ("value", "10"))));
        var observed = await fx.AsAppAsync(org, conn => Sql.ScalarAsync<DateTime>(conn, "SELECT observed_at FROM app.meter_reading WHERE meter_id = @m", ("m", meter)));
        Assert.Equal(new DateTime(2026, 10, 20, 13, 0, 0, DateTimeKind.Utc), observed.ToUniversalTime());
    }

    [Fact] // an importer whose sites exclude the asset's site gets a row error naming no hidden record; the import permission is meters.create
    public async Task PLT34_AC4_GivenImporterOutsideSite_WhenRowApplied_ThenErrorAndNothingWritten()
    {
        var c = await fx.NewAssetAsync();
        var meter = await CreateMeterAsync(c.Admin, c.Asset, Meter("Run hours", c.Hours));
        var tag = await TagAsync(c.Admin, c.Asset);
        var org = c.Org.Org.OrgId;
        var user = await fx.CreateUserAsync(org, "Other Site Planner", $"imp-{Guid.NewGuid():N}@{c.Org.Org.Code}.test", BaselineRoles.Planner, [c.Structure.Site2]);
        var outcome = await InTransactionAsync(org, true, async sp =>
        {
            var t = Template(sp, "meter_readings");
            Assert.Equal(("meters", "create"), t.Permission);
            return await t.ApplyRowAsync(new ImportRowContext(Ids.New(), "IMP-QA", 1, "create_only", false),
                Row(("asset_tag", tag), ("meter_name", "Run hours"), ("observed_at", "2026-10-20 08:00"), ("value", "10")));
        }, user);
        Assert.Equal(ImportOutcomes.Error, outcome.Outcome);
        Assert.Equal($"No active asset with tag {tag} in your sites.", outcome.Messages.Single().Text);
        Assert.Equal(0, await fx.CountAsync(org, "SELECT count(*) FROM app.meter_reading WHERE meter_id = @m", ("m", meter)));
    }

    [Fact] // the "meters" template: create, unchanged on re-import, refused in create-only when different, updated in update mode; undo is blocked once readings exist
    public async Task PLT31_GivenMetersCsvRows_WhenApplied_ThenCreatedUnchangedRefusedAndUpdated()
    {
        var c = await fx.NewAssetAsync();
        var tag = await TagAsync(c.Admin, c.Asset);
        var org = c.Org.Org.OrgId;
        var row = Row(("asset_tag", tag), ("meter_name", "Odometer"), ("kind", "cumulative"), ("unit", "miles"), ("source", "csv"), ("rollover_value", "1000000"));
        var changed = Row(("asset_tag", tag), ("meter_name", "Odometer"), ("kind", "cumulative"), ("unit", "miles"), ("source", "api"), ("rollover_value", "1000000"));
        var outcomes = await InTransactionAsync(org, true, async sp =>
        {
            var t = Template(sp, "meters");
            return new[]
            {
                await t.ApplyRowAsync(new ImportRowContext(Ids.New(), "IMP-QA", 1, "create_only", false), row),
                await t.ApplyRowAsync(new ImportRowContext(Ids.New(), "IMP-QA", 2, "create_only", false), row),
                await t.ApplyRowAsync(new ImportRowContext(Ids.New(), "IMP-QA", 3, "create_only", false), changed),
                await t.ApplyRowAsync(new ImportRowContext(Ids.New(), "IMP-QA", 4, "update", false), changed),
                await t.ApplyRowAsync(new ImportRowContext(Ids.New(), "IMP-QA", 5, "create_only", false), Row(("asset_tag", tag), ("meter_name", "Temp"), ("kind", "gauge"), ("unit", "furlongs"))),
                await t.ApplyRowAsync(new ImportRowContext(Ids.New(), "IMP-QA", 6, "create_only", false), Row(("asset_tag", tag), ("meter_name", "Temp"), ("kind", "gauge"), ("unit", "count"), ("rollover_value", "5"))),
            };
        });
        Assert.Equal([ImportOutcomes.Created, ImportOutcomes.Unchanged, ImportOutcomes.Error, ImportOutcomes.Updated, ImportOutcomes.Error, ImportOutcomes.Error],
            outcomes.Select(o => o.Outcome));
        Assert.Equal("unit", outcomes[4].Messages.Single().Column);
        Assert.Equal("rollover_value", outcomes[5].Messages.Single().Column);
        var meter = outcomes[0].TargetRecordId!.Value;
        var s = await SummaryAsync(c.Admin, meter);
        Assert.Equal("api", (string)s["source"]!);
        Assert.Equal(1_000_000m, Num(s["rolloverValue"]));

        var blocker = await InTransactionAsync(org, false, sp => Template(sp, "meters").UndoBlockerAsync("meter", meter));
        Assert.Null(blocker);
        await ReadAsync(c.Admin, meter, 5m, DateTimeOffset.UtcNow.AddMinutes(-5));
        blocker = await InTransactionAsync(org, false, sp => Template(sp, "meters").UndoBlockerAsync("meter", meter));
        Assert.NotNull(blocker);
        var readingsBlocker = await InTransactionAsync(org, false, sp => Template(sp, "meter_readings").UndoBlockerAsync("meter_reading", Ids.New()));
        Assert.NotNull(readingsBlocker);
    }
}
