using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Infrastructure.R5Imports;

namespace Wrenchwell.Tests.Integration.Imports;

/// <summary>
/// Gate 4 fix round R6g (decision D87), from the integrator's /code-review medium self-check on f75d2a3:
/// item 2 (the R6f finding 6 visibility rule also governs dry run, commit, undo check and undo) and item 5 (a fixed error
/// file round-trips: the neutralising apostrophe the error file adds is stripped when the error file is uploaded again).
/// </summary>
public sealed class R6gImportTests(TestDatabase fx)
{
    private static async Task<string> BodyWithoutTrace(HttpResponseMessage res)
    {
        var json = (JsonNode.Parse(await res.Content.ReadAsStringAsync()) as JsonObject)!;
        json.Remove("traceId");
        return json.ToJsonString();
    }

    [Fact] // R6g item 2: a site-scoped importer gets 404 (identical to a missing batch) for another person's dry run, commit, undo check and undo; nothing runs
    public async Task R6g_2_GivenSiteScopedImporter_WhenRunningOrUndoingOthersBatch_Then404LikeMissingAndNothingRuns()
    {
        var o = await R2.OrgAsync(fx, "r6g-imports");
        var admin = await fx.AdminAsync(o);
        await fx.LocationsAsync(o, admin, "G2");
        await fx.ClassAsync(o.Org.OrgId, "Pumps g2");
        var staged = Id(await StageAsync(admin, "assets", AssetsCsv("G2S", "Pumps g2", "LOC-G2-1", 2)));
        var committed = Id(await StageAsync(admin, "assets", AssetsCsv("G2C", "Pumps g2", "LOC-G2-1", 2)));
        await CommitAsync(admin, committed);

        var suffix = Guid.NewGuid().ToString("N")[..8];
        var role = Guid.Parse((string)(await R2.OkJsonAsync(await admin.PostAsync("/api/v1/roles",
            new { name = "Site importers " + suffix, description = (string?)null, sessionTimeoutOverrideMinutes = (int?)null,
                  permissions = new[] { "imports.view", "imports.create", "imports.administer", "assets.view", "assets.create" }, rowVersion = (int?)null })))["id"]!);
        var email = $"ivy.site.{suffix}@{o.Org.Code}.test";
        await fx.CreateUserWithRoleAsync(o.Org.OrgId, "Ivy Siteimport", email, role, [o.Org.SiteId]);
        var site = await fx.SessionAsync(o.Org.Code, email);

        var stagedDetail = await DetailAsync(admin, staged);
        var committedDetail = await DetailAsync(admin, committed);
        const string otherThanDenials = "SELECT count(*) FROM audit.audit_event WHERE action <> 'security.access_denied'";
        const string denials = "SELECT count(*) FROM audit.audit_event WHERE action = 'security.access_denied'";
        var auditBefore = await fx.CountAsync(o.Org.OrgId, otherThanDenials);
        var denialsBefore = await fx.CountAsync(o.Org.OrgId, denials);
        var missing = Guid.NewGuid();

        foreach (var step in new[] { "dry-run", "commit" })
        {
            var body = new { mode = "create_only", skipBadRows = true, rowVersion = (int)stagedDetail["rowVersion"]! };
            var refused = await site.PostAsync($"/api/v1/imports/{staged}/{step}", body);
            Assert.Equal(HttpStatusCode.NotFound, refused.StatusCode);
            Assert.Equal(await BodyWithoutTrace(await site.PostAsync($"/api/v1/imports/{missing}/{step}", body)), await BodyWithoutTrace(refused));
        }

        var check = await site.GetAsync($"/api/v1/imports/{committed}/undo-check");
        Assert.Equal(HttpStatusCode.NotFound, check.StatusCode);
        Assert.Equal(await BodyWithoutTrace(await site.GetAsync($"/api/v1/imports/{missing}/undo-check")), await BodyWithoutTrace(check));

        var undoBody = new { reason = "Not mine", rowVersion = (int)committedDetail["rowVersion"]! };
        var undo = await site.PostAsync($"/api/v1/imports/{committed}/undo", undoBody);
        Assert.Equal(HttpStatusCode.NotFound, undo.StatusCode);
        Assert.Equal(await BodyWithoutTrace(await site.PostAsync($"/api/v1/imports/{missing}/undo", undoBody)), await BodyWithoutTrace(undo));

        // nothing ran: both batches as they were, no asset created, no audit event other than the access denials
        var stagedAfter = await DetailAsync(admin, staged);
        Assert.Equal((string)stagedDetail["status"]!, (string)stagedAfter["status"]!);
        Assert.Equal((int)stagedDetail["rowVersion"]!, (int)stagedAfter["rowVersion"]!);
        Assert.Equal(0L, await fx.AssetsWithPrefixAsync(o.Org.OrgId, "G2S"));
        Assert.Equal("committed", (string)(await DetailAsync(admin, committed))["status"]!);
        Assert.Equal(2L, await fx.AssetsWithPrefixAsync(o.Org.OrgId, "G2C"));
        Assert.Equal(auditBefore, await fx.CountAsync(o.Org.OrgId, otherThanDenials));
        // each refusal is audited like its sibling, the 404 of a missing batch: 4 refused and 4 missing requests, 8 denials
        Assert.Equal(denialsBefore + 8, await fx.CountAsync(o.Org.OrgId, denials));

        // control: the same person runs and checks their own batch
        var own = Id(await StageAsync(site, "assets", AssetsCsv("G2O", "Pumps g2", "LOC-G2-1", 1)));
        Assert.Equal("dry_run_done", (string)(await DryRunAsync(site, own))["status"]!);
        Assert.Equal(HttpStatusCode.OK, (await site.GetAsync($"/api/v1/imports/{own}/undo-check")).StatusCode);
        // control: the uploader (all sites) runs the other batch
        Assert.Equal("dry_run_done", (string)(await DryRunAsync(admin, staged))["status"]!);
    }

    [Fact] // R6g item 5: error file -> fix -> upload again -> the stored values equal the originals (the neutralising apostrophe is removed, nothing else)
    public async Task R6g_5_GivenErrorFileWithNeutralisedCells_WhenFixedAndUploadedAgain_ThenStoredValuesEqualOriginals()
    {
        var o = await R2.OrgAsync(fx, "r6g-roundtrip");
        var admin = await fx.AdminAsync(o);
        await fx.LocationsAsync(o, admin, "G5");
        await fx.ClassAsync(o.Org.OrgId, "Pumps g5");
        // one row with values that start with - + @ = (and a tab), broken only by its class
        const string name = "-5 spare pump";
        const string serial = "+1 555 0100";
        const string manufacturer = "@Northfield";
        const string model = "=NF-200";
        const string description = "\t- spare unit";
        var csv = AssetHeader + "\n"
                  + "G5-00001,Good pump g5,Pumps g5,LOC-G5-1,G5-T00001,SN-G5-1,Northfield Pumps,NF-200,,,2024-01-15,2024-01-01,1250.00,,,,no\n"
                  + $"G5-00002,{name},No such class,LOC-G5-1,G5-T00002,{serial},{manufacturer},{model},\"{description}\",,2024-01-15,2024-01-01,1250.00,,,,no\n";
        var first = Id(await StageAsync(admin, "assets", csv));
        await CommitAsync(admin, first, skip: true);

        var errorFile = Encoding.UTF8.GetString(await (await admin.GetAsync($"/api/v1/imports/{first}/error-file")).Content.ReadAsByteArrayAsync());
        Assert.Contains("'-5 spare pump", errorFile, StringComparison.Ordinal); // setup: the error file neutralised the cells
        Assert.Contains("'=NF-200", errorFile, StringComparison.Ordinal);

        var fixedFile = errorFile.Replace(",No such class,", ",Pumps g5,", StringComparison.Ordinal);
        var second = Id(await StageAsync(admin, "assets", fixedFile, "import-errors.csv"));
        var done = await CommitAsync(admin, second);
        Assert.Equal("committed", (string)done["status"]!);
        Assert.Equal(1, Count(done, "created"));

        var stored = await fx.AsAppAsync(o.Org.OrgId, c => Sql.RowsAsync(c,
            "SELECT name, serial_number, manufacturer, model, description FROM app.asset WHERE external_key = 'G5-00002'"));
        Assert.Equal($"{name}|{serial}|{manufacturer}|{model}|{description.Trim()}", Assert.Single(stored));
    }
}
