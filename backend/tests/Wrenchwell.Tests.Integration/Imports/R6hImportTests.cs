using System.Text;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Infrastructure.R5Imports;

namespace Wrenchwell.Tests.Integration.Imports;

/// <summary>
/// Review fix round R6h (decision D88), CR4: the error-file round trip is reversible for every value. A cell that already
/// starts with one or more apostrophes before = + - @ (tab, CR) gets one more apostrophe in the error file, so the importer
/// strips exactly that one and the stored value equals the original. Red on d1ee8e3 ('=A1 came back as =A1), green after.
/// </summary>
public sealed class R6hImportTests(TestDatabase fx)
{
    [Fact] // R6h CR4: error file -> fix -> upload again -> values starting with apostrophes before a trigger keep their apostrophes
    public async Task R6h_CR4_GivenErrorFileWithApostropheValues_WhenFixedAndUploadedAgain_ThenStoredValuesEqualOriginals()
    {
        var o = await R2.OrgAsync(fx, "r6h-roundtrip");
        var admin = await fx.AdminAsync(o);
        await fx.LocationsAsync(o, admin, "H4");
        await fx.ClassAsync(o.Org.OrgId, "Pumps h4");
        const string name = "'=A1";
        const string serial = "''-5";
        const string manufacturer = "-5";
        const string model = "=SUM(1)";
        const string description = "'";
        var csv = AssetHeader + "\n"
                  + "H4-00001,Plain text pump,Pumps h4,LOC-H4-1,H4-T00001,SN-H4-1,Northfield Pumps,NF-200,plain text,,2024-01-15,2024-01-01,1250.00,,,,no\n"
                  + $"H4-00002,{name},No such class,LOC-H4-1,H4-T00002,{serial},{manufacturer},{model},{description},,2024-01-15,2024-01-01,1250.00,,,,no\n";
        var first = Id(await StageAsync(admin, "assets", csv));
        await CommitAsync(admin, first, skip: true);

        var errorFile = Encoding.UTF8.GetString(await (await admin.GetAsync($"/api/v1/imports/{first}/error-file")).Content.ReadAsByteArrayAsync());
        Assert.Contains("''=A1", errorFile, StringComparison.Ordinal); // setup: one more apostrophe in front of the existing one
        Assert.Contains("'''-5", errorFile, StringComparison.Ordinal);
        Assert.Contains("'-5", errorFile, StringComparison.Ordinal);

        var fixedFile = errorFile.Replace(",No such class,", ",Pumps h4,", StringComparison.Ordinal);
        var second = Id(await StageAsync(admin, "assets", fixedFile, "import-errors.csv"));
        var done = await CommitAsync(admin, second);
        Assert.Equal("committed", (string)done["status"]!);
        Assert.Equal(1, Count(done, "created"));

        var stored = await fx.AsAppAsync(o.Org.OrgId, c => Sql.RowsAsync(c,
            "SELECT name, serial_number, manufacturer, model, description FROM app.asset WHERE external_key = 'H4-00002'"));
        Assert.Equal($"{name}|{serial}|{manufacturer}|{model}|{description}", Assert.Single(stored));
    }
}
