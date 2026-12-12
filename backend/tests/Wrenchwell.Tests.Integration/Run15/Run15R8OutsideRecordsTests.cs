using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run15.R15h;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;
using E = Wrenchwell.Tests.Integration.Run15.R15e;
using G7 = Wrenchwell.Tests.Integration.Run15.R15g;

namespace Wrenchwell.Tests.Integration.Run15;

/// <summary>
/// Run 15 R8, FDA-53 (existing and outside records): the reference type fda_outside_record (non-regulated, no slot, statuses listed and retired)
/// and the CSV import food_outside_records creating fda_imported_record rows (non-regulated, flagged imported, source_ref batch:&lt;id&gt;:&lt;row&gt;);
/// a row naming a Food regulated type is a dry-run row error regulated_type_not_importable audited once per batch (food.import.row_refused);
/// re-imports give no duplicates; regulated Food records are never imported (PD29). Red first. Contract: R15h H1, H7. Synthetic data only.
/// </summary>
public sealed class Run15R8OutsideRecordsTests(TestDatabase fx)
{
    private static async Task<string> CsvAsync(TestDatabase fx, E.W w, string prefix, bool withRegulated)
    {
        var site = await SiteCodeAsync(fx, w.Org, w.Plant1);
        var lines = new List<string>
        {
            ImportHeader, ImportRow(prefix + "-1", site, "imported", "LOG-2025-061"), ImportRow(prefix + "-2", site, "imported", "LOG-2025-062"),
            ImportRow(prefix + "-3", site, "imported", "LOG-2025-063"),
        };
        if (withRegulated) lines.Add(ImportRow(prefix + "-4", site, G7.CaType, "CA-OLD-7"));
        return string.Join("\n", lines) + "\n";
    }

    private static Task<long> ImportedAsync(TestDatabase fx, E.W w) => G7.RecordsOfAsync(fx, w, ImportedType);

    [Fact] // FDA-53-AC1: Priya lists an outside record (location "Lab LIMS, shelf 3", owner "QA Lab", reference "CCP-2027-0302"): stored non-regulated with its fields; no signature slot (a signing attempt is refused); the only status move is to retired
    public async Task FDA53_AC1_GivenOutsideRecord_WhenCreated_ThenReferenceOnlyNoSlot()
    {
        var w = await E.WorldAsync(fx, "r8-53a1");
        var p = await G7.PeopleAsync(fx, w);
        var id = await G7.CreateOkAsync(p.Tom.Client, R15g.Body(w, OutsideType, "Cooler monitoring log", new()
        {
            ["location"] = "Lab LIMS, shelf 3", ["owner"] = "QA Lab", ["reference"] = "CCP-2027-0302", ["description"] = "Held by the lab (synthetic)",
        }), "list an outside record");
        var view = await Run9.R2Pack.GetAsync(p.Tom.Client, id);
        Assert.Equal("QA Lab", Run9.R2Pack.Field(view, "owner"));
        Assert.Equal("Lab LIMS, shelf 3", Run9.R2Pack.Field(view, "location"));
        Assert.Equal("false", await fx.AsAppAsync(w.Org, c => Sql.ScalarAsync<string>(c,
            "SELECT t.regulated::text FROM app.pack_record r JOIN rules.record_type t ON t.id = r.record_type_id WHERE r.id = @i", ("i", id))));
        Assert.False((await G7.SignAsync(fx, p.Tom, id, 1)).IsSuccessStatusCode, "an outside record has no signature slot");
        Assert.False((await Run9.R2Pack.StatusAsync(p.Tom.Client, id, "closed")).IsSuccessStatusCode, "no status move other than retired");
        await R9Calc.OkAsync(await Run9.R2Pack.StatusAsync(p.Tom.Client, id, "retired", "Lab moved the log to the archive (QA)"), "retire the outside record");
    }

    [Fact] // FDA-53-AC2: a CSV of 3 imported rows plus one row naming fda_corrective_action: the dry run lists 1 row error regulated_type_not_importable; the commit creates 3 fda_imported_record rows each with source_ref batch:<id>:<row>, none regulated; one food.import.row_refused row for the batch
    public async Task FDA53_AC2_GivenCsvWithRegulatedRow_WhenDryRunAndCommit_ThenThreeImportedOneRefusal()
    {
        var w = await E.WorldAsync(fx, "r8-53a2");
        var batch = R5Imports.Id(await R5Imports.StageAsync(w.Priya, ImportKind, await CsvAsync(fx, w, "K53", withRegulated: true), "food-history.csv"));
        await R5Imports.DryRunAsync(w.Priya, batch);
        var rows = await R5Imports.RowsAsync(w.Priya, batch);
        Assert.Single(rows, r => r.ToJsonString().Contains(NotImportable, StringComparison.Ordinal));
        await R5Imports.CommitAsync(w.Priya, batch, skip: true);
        Assert.Equal(3L, await ImportedAsync(fx, w));
        Assert.Equal(3L, await fx.CountAsync(w.Org, "SELECT count(*) FROM app.pack_record WHERE source_ref LIKE @s", ("s", $"batch:{batch}:%")));
        Assert.Equal(0L, await G7.RecordsOfAsync(fx, w, G7.CaType));
        Assert.Equal(1L, await E.AuditAsync(fx, w.Org, "food.import.row_refused"));
    }

    [Fact] // FDA-53-AC3 (replay, concurrency, isolation): the same file re-imported adds no rows; two commits of one batch at the same instant leave one set; an API key creating a regulated Food record is 403; Nadia reading Alpha's batch gets the unknown-id 404 body; control: Priya reads it
    public async Task FDA53_AC3_GivenReimportRaceMachineAndBravo_WhenRun_ThenNoDuplicatesAndRefusals()
    {
        var w = await E.WorldAsync(fx, "r8-53a3");
        var csv = await CsvAsync(fx, w, "K53R", withRegulated: false);
        var first = R5Imports.Id(await R5Imports.StageAsync(w.Priya, ImportKind, csv, "food-history.csv"));
        var raced = await Task.WhenAll(R5Imports.RunAsync(w.Priya, first, "commit"), R5Imports.RunAsync(w.Priya.Clone(Host(fx)), first, "commit"));
        Assert.All(raced, r => Assert.True((int)r.StatusCode < 500, $"a raced commit never answers 5xx: {(int)r.StatusCode}"));
        Assert.Equal(3L, await ImportedAsync(fx, w));
        var again = R5Imports.Id(await R5Imports.StageAsync(w.Priya, ImportKind, csv, "food-history-again.csv"));
        await R5Imports.CommitAsync(w.Priya, again);
        Assert.Equal(3L, await ImportedAsync(fx, w));

        var key = await R4P.MachineKeyAsync(w.X, "pack_records.view", "pack_records.create");
        Assert.True(key is not null, "pack_records.create is a machine scope");
        var machine = await MachinePostAsync(fx, key!, PackRecords, R15g.Body(w, G7.CaType, "CA-FEED", G7.CaFields(Now.AddMinutes(-5))));
        Assert.Equal(HttpStatusCode.Forbidden, machine.StatusCode);
        Assert.Equal(0L, await G7.RecordsOfAsync(fx, w, G7.CaType));

        var b = await E.BravoAsync(fx, "r8-53a3");
        await E.SameNotFoundAsync(() => b.Priya.GetAsync($"{V1}/imports/{Guid.CreateVersion7()}"), () => b.Priya.GetAsync($"{V1}/imports/{first}"), "Nadia reads Alpha's batch");
        await R9Calc.OkAsync(await w.Priya.GetAsync($"{V1}/imports/{first}"), "control: Priya reads her batch");
    }
}
