using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Infrastructure.R5Imports;

namespace Wrenchwell.Tests.Integration.Imports;

/// <summary>
/// CSV import framework and asset templates (AST-08 S1-S6, AST-06 S4, AST-07 S3; PLT-31 framework), round R5a.
/// Every file is synthetic. Rows are numbered as the user sees them: the header is row 1.
/// </summary>
public sealed class ImportTests(TestDatabase fx)
{
    private sealed record Setup(ApprovalOrg O, ApiClient Admin, string Location, string ClassName);

    private async Task<Setup> SetupAsync(string key)
    {
        var o = await R2.OrgAsync(fx, key);
        var admin = await fx.AdminAsync(o);
        var cls = "Pumps " + key;
        if (await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM app.asset_class WHERE name = @n", ("n", cls)) == 0)
        {
            await fx.LocationsAsync(o, admin, "A");
            await fx.ClassAsync(o.Org.OrgId, cls);
        }

        return new Setup(o, admin, "LOC-A-1", cls);
    }

    private static int[] ErrorRows(IEnumerable<JsonObject> rows) => rows.Where(r => (string)r["outcome"]! is "error" or "skipped").Select(r => (int)r["rowNumber"]!).Order().ToArray();

    [Fact] // AST-08 S1: a dry run of 100 assets with 3 bad rows writes nothing (no asset, no audit event, no data-quality item) and lists the 3 row numbers with reasons
    public async Task AST08_S1_GivenHundredAssetsWithThreeBadRows_WhenDryRun_ThenNothingWrittenAndBadRowsListed()
    {
        var s = await SetupAsync("imp-s1");
        var org = s.O.Org.OrgId;
        var batch = await StageAsync(s.Admin, "assets", AssetsCsv("S1", s.ClassName, s.Location, 100, 10, 50, 77));
        Assert.Equal("validated", (string)batch["status"]!);
        Assert.Equal(100, (int)batch["rowsTotal"]!);
        var auditBefore = await fx.AuditCountAsync(org);
        var dqBefore = await fx.CountAsync(org, "SELECT count(*) FROM app.data_quality_item");

        var dry = await DryRunAsync(s.Admin, Id(batch));
        Assert.Equal("dry_run_done", (string)dry["status"]!);
        Assert.Equal(97, Count(dry, "created"));
        Assert.Equal(3, Count(dry, "errors"));
        Assert.Equal(0, await fx.AssetsWithPrefixAsync(org, "S1"));
        Assert.Equal(auditBefore, await fx.AuditCountAsync(org));
        Assert.Equal(dqBefore, await fx.CountAsync(org, "SELECT count(*) FROM app.data_quality_item"));
        var rows = await RowsAsync(s.Admin, Id(batch));
        Assert.Equal([11, 51, 78], ErrorRows(rows));
        var messages = rows.Where(r => (string)r["outcome"]! == "error").Select(r => r["messages"]!.AsArray().Select(m => (string?)m!["column"]).ToList()).ToList();
        Assert.Contains("class", messages[0]);
        Assert.Contains("install_date", messages[1]);
        Assert.Contains("tag", messages[2]);
        Assert.True((bool)dry["hasErrorFile"]!);
    }

    [Fact] // AST-08 S2 (negative): the default all-or-nothing commit imports nothing, rejects the batch, keeps the row results and lists the 3 bad rows
    public async Task AST08_S2_GivenThreeBadRows_WhenCommitInDefaultMode_ThenNothingImportedAndBatchRejected()
    {
        var s = await SetupAsync("imp-s2");
        var org = s.O.Org.OrgId;
        var batch = await StageAsync(s.Admin, "assets", AssetsCsv("S2", s.ClassName, s.Location, 100, 10, 50, 77));
        var done = await CommitAsync(s.Admin, Id(batch));
        Assert.Equal("rejected", (string)done["status"]!);
        Assert.Equal(0, await fx.AssetsWithPrefixAsync(org, "S2"));
        Assert.Equal(0L, await fx.CountAsync(org, "SELECT count(*) FROM audit.audit_event WHERE action = 'asset.created' AND source = 'import_batch'"));
        Assert.Equal(1L, await fx.CountAsync(org, "SELECT count(*) FROM audit.audit_event WHERE action = 'import_batch.rejected' AND entity_id = @b", ("b", Id(batch))));
        var rows = await RowsAsync(s.Admin, Id(batch));
        Assert.Equal(100, rows.Count);
        Assert.Equal([11, 51, 78], ErrorRows(rows));
        Assert.All(rows.Where(r => (string)r["outcome"]! != "error"), r => Assert.Equal("pending", (string)r["outcome"]!));
        // a rejected batch is final: running it again is refused
        await AssertProblemAsync(await RunAsync(s.Admin, Id(batch), "commit", skipBadRows: true), HttpStatusCode.Conflict, "rejected");
    }

    [Fact] // AST-08 S3: skip bad rows imports 97, the error file is the same CSV (same columns, same order) plus row number and error for the 3 rows, one batch audit event
    public async Task AST08_S3_GivenSkipBadRows_WhenCommit_Then97ImportedAndErrorFileHoldsThreeRows()
    {
        var s = await SetupAsync("imp-s3");
        var org = s.O.Org.OrgId;
        var csv = AssetsCsv("S3", s.ClassName, s.Location, 100, 10, 50, 77);
        var batch = await StageAsync(s.Admin, "assets", csv);
        var done = await CommitAsync(s.Admin, Id(batch), skip: true);
        Assert.Equal("committed", (string)done["status"]!);
        Assert.Equal(97, Count(done, "created"));
        Assert.Equal(3, Count(done, "skipped"));
        Assert.Equal(97, await fx.AssetsWithPrefixAsync(org, "S3"));
        Assert.Equal(1L, await fx.CountAsync(org, "SELECT count(*) FROM audit.audit_event WHERE action = 'import_batch.committed' AND entity_id = @b", ("b", Id(batch))));
        Assert.Equal(97L, await fx.CountAsync(org, "SELECT count(*) FROM audit.audit_event WHERE action = 'asset.created' AND source = 'import_batch' AND new_value->>'import_batch_id' = @b",
            ("b", Id(batch).ToString())));
        Assert.Equal(3, ErrorRows(await RowsAsync(s.Admin, Id(batch))).Length);

        var res = await s.Admin.GetAsync($"/api/v1/imports/{Id(batch)}/error-file");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var lines = (await res.Content.ReadAsStringAsync()).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(AssetHeader + ",row_number,error", lines[0]);
        Assert.Equal(4, lines.Length);
        var source = csv.Split('\n');
        Assert.StartsWith(source[10] + ",11,\"class: ", lines[1]); // the error cell is quoted because the message quotes the value
        Assert.StartsWith(source[50] + ",51,install_date: ", lines[2]);
        Assert.StartsWith(source[77] + ",78,tag: ", lines[3]);
    }

    [Fact] // AST-08 S3 round trip: the error file, fixed and uploaded again, is accepted (its row_number and error columns are ignored) and imports the rest
    public async Task AST08_S3_GivenErrorFileFixed_WhenUploadedAgain_ThenRemainingRowsImport()
    {
        var s = await SetupAsync("imp-rt");
        var org = s.O.Org.OrgId;
        var batch = await StageAsync(s.Admin, "assets", AssetsCsv("RT", s.ClassName, s.Location, 5, 2));
        await CommitAsync(s.Admin, Id(batch), skip: true);
        var errorCsv = await (await s.Admin.GetAsync($"/api/v1/imports/{Id(batch)}/error-file")).Content.ReadAsStringAsync();
        var fixedCsv = errorCsv.Replace("No such class", s.ClassName, StringComparison.Ordinal);
        var again = await StageAsync(s.Admin, "assets", fixedCsv, "fixed.csv");
        Assert.Empty(again["warnings"]!.AsArray());
        var done = await CommitAsync(s.Admin, Id(again));
        Assert.Equal("committed", (string)done["status"]!);
        Assert.Equal(1, Count(done, "created"));
        Assert.Equal(5, await fx.AssetsWithPrefixAsync(org, "RT"));
    }

    [Fact] // AST-08 dry run equals commit: the same file gives the same outcome on every row in the dry run and in the commit (one apply path), and only the commit writes
    public async Task AST08_GivenSameFile_WhenDryRunThenCommit_ThenSameOutcomePerRowAndOnlyCommitWrites()
    {
        var s = await SetupAsync("imp-same");
        var org = s.O.Org.OrgId;
        var batch = await StageAsync(s.Admin, "assets", AssetsCsv("SC", s.ClassName, s.Location, 30, 7, 19, 23));
        await DryRunAsync(s.Admin, Id(batch), skip: true);
        var dry = (await RowsAsync(s.Admin, Id(batch))).ToDictionary(r => (int)r["rowNumber"]!, r => (string)r["outcome"]!);
        Assert.Equal(0, await fx.AssetsWithPrefixAsync(org, "SC"));
        await CommitAsync(s.Admin, Id(batch), skip: true);
        var committed = (await RowsAsync(s.Admin, Id(batch))).ToDictionary(r => (int)r["rowNumber"]!, r => (string)r["outcome"]!);
        Assert.Equal(dry.Keys.Order(), committed.Keys.Order());
        foreach (var (row, outcome) in dry) Assert.Equal(outcome == "error" ? "skipped" : outcome, committed[row]);
        Assert.Equal(dry.Count(d => d.Value == "created"), (int)await fx.AssetsWithPrefixAsync(org, "SC"));
    }

    [Fact] // AST-08 S4 (edge): the same file again warns that it was imported, and its commit creates nothing and reports every row unchanged
    public async Task AST08_S4_GivenCommittedBatch_WhenSameFileUploadedAgain_ThenDuplicateWarningAndAllUnchanged()
    {
        var s = await SetupAsync("imp-s4");
        var org = s.O.Org.OrgId;
        var csv = AssetsCsv("S4", s.ClassName, s.Location, 100);
        var first = await StageAsync(s.Admin, "assets", csv);
        Assert.Equal(100, Count(await CommitAsync(s.Admin, Id(first)), "created"));
        var second = await StageAsync(s.Admin, "assets", csv);
        Assert.Equal((string)first["batchNumber"]!, (string)second["duplicateOfBatch"]!);
        Assert.Contains(second["warnings"]!.AsArray(), w => ((string)w!).Contains("already imported", StringComparison.Ordinal));
        var done = await CommitAsync(s.Admin, Id(second));
        Assert.Equal("committed", (string)done["status"]!);
        Assert.Equal(0, Count(done, "created"));
        Assert.Equal(100, Count(done, "unchanged"));
        Assert.Equal(100, await fx.AssetsWithPrefixAsync(org, "S4"));
    }

    [Fact] // AST-08 idempotency: a changed row errors in create-only mode and updates in update mode (same asset, no duplicate); the change is listed per column
    public async Task AST08_GivenChangedRow_WhenCreateOnlyThenUpdate_ThenErrorThenUpdatedWithoutDuplicate()
    {
        var s = await SetupAsync("imp-upd");
        var org = s.O.Org.OrgId;
        await CommitAsync(s.Admin, Id(await StageAsync(s.Admin, "assets", AssetsCsv("UP", s.ClassName, s.Location, 3))));
        var changed = AssetsCsv("UP", s.ClassName, s.Location, 3).Replace("NF-200,,,2024-01-15,2024-01-01,1250.00,,,,no\nUP-00003", "NF-200,,,2024-01-15,2024-01-01,1250.00,,,,no\nUP-00003", StringComparison.Ordinal)
            .Replace("UP-00002,Imported pump UP 2,", "UP-00002,Imported pump UP 2 renamed,", StringComparison.Ordinal);

        var createOnly = await StageAsync(s.Admin, "assets", changed);
        var dry = await DryRunAsync(s.Admin, Id(createOnly));
        Assert.Equal(1, Count(dry, "errors"));
        Assert.Equal(2, Count(dry, "unchanged"));
        var err = (await RowsAsync(s.Admin, Id(createOnly), "error")).Single();
        Assert.Contains("update existing", (string)err["messages"]![0]!["text"]!, StringComparison.Ordinal);

        var update = await StageAsync(s.Admin, "assets", changed);
        var done = await CommitAsync(s.Admin, Id(update), mode: "update");
        Assert.Equal(1, Count(done, "updated"));
        Assert.Equal(2, Count(done, "unchanged"));
        var row = (await RowsAsync(s.Admin, Id(update), "updated")).Single();
        Assert.Equal("name", (string)row["messages"]![0]!["column"]!);
        Assert.Equal(3, await fx.AssetsWithPrefixAsync(org, "UP"));
        Assert.Equal(1L, await fx.CountAsync(org, "SELECT count(*) FROM app.asset WHERE name = 'Imported pump UP 2 renamed'"));
        Assert.Equal(1L, await fx.CountAsync(org, "SELECT count(*) FROM audit.audit_event WHERE action = 'asset.updated' AND source = 'import_batch'"));
    }

    [Fact] // AST-08: duplicate external keys inside one file are errors on every occurrence; the other rows follow the mode
    public async Task AST08_GivenDuplicateKeysInFile_WhenDryRun_ThenEveryOccurrenceIsAnError()
    {
        var s = await SetupAsync("imp-dupkey");
        var csv = AssetsCsv("DK", s.ClassName, s.Location, 4).Replace("DK-00003,", "DK-00001,", StringComparison.Ordinal);
        var batch = await StageAsync(s.Admin, "assets", csv);
        var dry = await DryRunAsync(s.Admin, Id(batch));
        Assert.Equal(2, Count(dry, "errors"));
        var errors = await RowsAsync(s.Admin, Id(batch), "error");
        Assert.Equal([2, 4], errors.Select(r => (int)r["rowNumber"]!).Order().ToArray());
        Assert.All(errors, r => Assert.Contains("more than once", (string)r["messages"]![0]!["text"]!, StringComparison.Ordinal));
    }

    [Fact] // AST-08 S5 (negative): rows whose parents point at each other are errors ("cycle in file"); a child listed before its parent still imports (parents first)
    public async Task AST08_S5_GivenParentCycleInFile_WhenDryRun_ThenCycleRowsAreErrorsAndOthersFollowMode()
    {
        var s = await SetupAsync("imp-s5");
        var csv = new StringBuilder(AssetHeader).Append('\n')
            .Append($"CY-A,Cycle A,{s.ClassName},{s.Location},CY-TA,,,,,,,,,,,CY-B,\n")
            .Append($"CY-B,Cycle B,{s.ClassName},{s.Location},CY-TB,,,,,,,,,,,CY-A,\n")
            .Append($"CY-C,Child C,{s.ClassName},{s.Location},CY-TC,,,,,,,,,,,CY-D,\n")
            .Append($"CY-D,Parent D,{s.ClassName},{s.Location},CY-TD,,,,,,,,,,,,\n").ToString();
        var batch = await StageAsync(s.Admin, "assets", csv);
        var dry = await DryRunAsync(s.Admin, Id(batch));
        Assert.Equal(2, Count(dry, "errors"));
        Assert.Equal(2, Count(dry, "created"));
        var errors = await RowsAsync(s.Admin, Id(batch), "error");
        Assert.Equal([2, 3], errors.Select(r => (int)r["rowNumber"]!).Order().ToArray());
        Assert.All(errors, r => Assert.Contains("cycle", (string)r["messages"]![0]!["text"]!, StringComparison.Ordinal));

        var done = await CommitAsync(s.Admin, Id(batch), skip: true);
        Assert.Equal(2, Count(done, "created"));
        var child = await fx.AssetIdAsync(s.O.Org.OrgId, "CY-C");
        var parent = await fx.AssetIdAsync(s.O.Org.OrgId, "CY-D");
        Assert.Equal(parent.ToString(), (string)(await R4Assets.DetailAsync(s.Admin, child))["parent"]!["id"]!);
    }

    [Fact] // AST-08 S6 (edge): undo is refused when a created asset was edited since (told to retire instead); an unused batch is undone (assets retired, never deleted), one batch audit event, keys released
    public async Task AST08_S6_GivenCommittedBatch_WhenUndo_ThenRefusedIfUsedElseRetiredAndAudited()
    {
        var s = await SetupAsync("imp-s6");
        var org = s.O.Org.OrgId;
        var used = await StageAsync(s.Admin, "assets", AssetsCsv("U6", s.ClassName, s.Location, 3));
        await CommitAsync(s.Admin, Id(used));
        var edited = await fx.AssetIdAsync(org, "U6-00002");
        var detail = await R4Assets.DetailAsync(s.Admin, edited);
        await R2.OkJsonAsync(await s.Admin.PostAsync($"/api/v1/assets/{edited}/downtime-rate", new { ratePerHour = 25m }));
        var check = await R2.OkJsonAsync(await s.Admin.GetAsync($"/api/v1/imports/{Id(used)}/undo-check"));
        Assert.False((bool)check["canUndo"]!);
        Assert.Contains("row 3", (string)check["reason"]!, StringComparison.Ordinal);
        var refused = await s.Admin.PostAsync($"/api/v1/imports/{Id(used)}/undo", new { reason = "Wrong file", rowVersion = (int)(await DetailAsync(s.Admin, Id(used)))["rowVersion"]! });
        await AssertProblemAsync(refused, HttpStatusCode.Conflict, "Retire the records instead");
        Assert.Equal(3, await fx.AssetsWithPrefixAsync(org, "U6"));
        Assert.Equal("committed", (string)(await DetailAsync(s.Admin, Id(used)))["status"]!);
        Assert.NotNull(detail);

        var clean = await StageAsync(s.Admin, "assets", AssetsCsv("C6", s.ClassName, s.Location, 3));
        await CommitAsync(s.Admin, Id(clean));
        Assert.True((bool)(await R2.OkJsonAsync(await s.Admin.GetAsync($"/api/v1/imports/{Id(clean)}/undo-check")))["canUndo"]!);
        var undone = await R2.OkJsonAsync(await s.Admin.PostAsync($"/api/v1/imports/{Id(clean)}/undo", new { reason = "Wrong file", rowVersion = (int)(await DetailAsync(s.Admin, Id(clean)))["rowVersion"]! }));
        Assert.Equal("undone", (string)undone["status"]!);
        Assert.Equal(3L, await fx.CountAsync(org, "SELECT count(*) FROM app.asset WHERE name LIKE 'Imported pump C6 %' AND status = 'retired' AND external_key IS NULL"));
        Assert.Equal(1L, await fx.CountAsync(org, "SELECT count(*) FROM audit.audit_event WHERE action = 'import_batch.undone' AND entity_id = @b", ("b", Id(clean))));

        // the released keys can be imported again (a corrected file) and create new assets
        var again = await StageAsync(s.Admin, "assets", AssetsCsv("C6", s.ClassName, s.Location, 3).Replace("C6-T", "C6-N", StringComparison.Ordinal));
        Assert.Equal(3, Count(await CommitAsync(s.Admin, Id(again)), "created"));
    }

    [Fact] // AST-08 S6 permission: a planner sees batches read only and cannot undo (only administrators undo)
    public async Task AST08_S6_GivenPlanner_WhenUndo_Then403()
    {
        var s = await SetupAsync("imp-s6p");
        var batch = await StageAsync(s.Admin, "assets", AssetsCsv("P6", s.ClassName, s.Location, 1));
        await CommitAsync(s.Admin, Id(batch));
        await fx.PlannerAsync(s.O, "planner@imp-s6p.test");
        var planner = await fx.SessionAsync(s.O.Org.Code, "planner@imp-s6p.test");
        Assert.False((bool)(await DetailAsync(planner, Id(batch)))["canUndo"]!);
        var res = await planner.PostAsync($"/api/v1/imports/{Id(batch)}/undo", new { reason = "x", rowVersion = 1 });
        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
        Assert.Equal("committed", (string)(await DetailAsync(s.Admin, Id(batch)))["status"]!);
    }

    [Fact] // AST-06 S4: an import raises the same warnings; a duplicate serial is reported on the row in the dry run and becomes a data-quality item only when the batch commits
    public async Task AST06_S4_GivenDuplicateSerial_WhenDryRunThenCommit_ThenWarningAndDataQualityItemOnlyAfterCommit()
    {
        var s = await SetupAsync("imp-dq");
        var org = s.O.Org.OrgId;
        await CommitAsync(s.Admin, Id(await StageAsync(s.Admin, "assets", AssetsCsv("DQ", s.ClassName, s.Location, 1))));
        var dup = AssetsCsv("DQX", s.ClassName, s.Location, 1).Replace("SN-DQX-00001", "SN-DQ-00001", StringComparison.Ordinal);
        var batch = await StageAsync(s.Admin, "assets", dup);
        var dqBefore = await fx.CountAsync(org, "SELECT count(*) FROM app.data_quality_item WHERE kind = 'duplicate_serial'");
        var dry = await DryRunAsync(s.Admin, Id(batch));
        Assert.Equal(1, Count(dry, "created"));
        var row = (await RowsAsync(s.Admin, Id(batch))).Single();
        var warning = row["messages"]!.AsArray().Single(m => (string?)m!["column"] == "serial_number");
        Assert.True((bool)warning!["isWarning"]!);
        Assert.Equal(dqBefore, await fx.CountAsync(org, "SELECT count(*) FROM app.data_quality_item WHERE kind = 'duplicate_serial'"));

        await CommitAsync(s.Admin, Id(batch));
        var created = await fx.AssetIdAsync(org, "DQX-00001");
        Assert.Equal(1L, await fx.CountAsync(org, "SELECT count(*) FROM app.data_quality_item WHERE kind = 'duplicate_serial' AND subject_id = @a AND detail->>'source' LIKE 'Import IMP-%'", ("a", created)));
    }

    [Fact] // AST-07 S3 (edge): a catch-all row imported by a non-administrator errors with a reason and nothing is written
    public async Task AST07_S3_GivenPlannerAndCatchAllRow_WhenDryRunAndCommit_ThenRowErrorsAndNothingWritten()
    {
        var s = await SetupAsync("imp-ca");
        var org = s.O.Org.OrgId;
        await fx.PlannerAsync(s.O, "planner@imp-ca.test");
        var planner = await fx.SessionAsync(s.O.Org.Code, "planner@imp-ca.test");
        var csv = AssetsCsv("CA", s.ClassName, s.Location, 1).TrimEnd('\n')[..^2] + "yes\n";
        var batch = await StageAsync(planner, "assets", csv);
        var dry = await DryRunAsync(planner, Id(batch));
        Assert.Equal(1, Count(dry, "errors"));
        var row = (await RowsAsync(planner, Id(batch))).Single();
        Assert.Equal("catch_all", (string)row["messages"]![0]!["column"]!);
        Assert.Contains("administrator", (string)row["messages"]![0]!["text"]!, StringComparison.Ordinal);
        Assert.Equal("rejected", (string)(await CommitAsync(planner, Id(batch)))["status"]!);
        Assert.Equal(0, await fx.AssetsWithPrefixAsync(org, "CA"));

        // control: the administrator's catch-all row imports and is reported as a data-quality item
        var adminBatch = await StageAsync(s.Admin, "assets", csv);
        Assert.Equal(1, Count(await CommitAsync(s.Admin, Id(adminBatch)), "created"));
        Assert.Equal(1L, await fx.CountAsync(org, "SELECT count(*) FROM app.data_quality_item d JOIN app.asset a ON a.id = d.subject_id WHERE d.kind = 'catch_all_asset' AND a.external_key = 'CA-00001'"));
    }

    [Fact] // AST-08 permissions: importing needs imports.create and the template's permission; a technician (no imports.create) is refused and nothing is staged
    public async Task AST08_GivenTechnician_WhenUpload_Then403AndNothingStaged()
    {
        var s = await SetupAsync("imp-perm");
        var tech = await fx.TechAsync(s.O);
        var before = await fx.CountAsync(s.O.Org.OrgId, "SELECT count(*) FROM app.import_batch");
        var res = await UploadAsync(tech, "assets", AssetsCsv("TP", s.ClassName, s.Location, 1));
        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
        Assert.Equal(before, await fx.CountAsync(s.O.Org.OrgId, "SELECT count(*) FROM app.import_batch"));
        Assert.Equal(HttpStatusCode.Unauthorized, (await new ApiClient(fx.Api).GetAsync("/api/v1/imports")).StatusCode);
    }

    [Theory] // AST-08 step 2 checks: header against the template version, encoding, delimiter, empty file; the file is refused at the field and nothing is staged
    [InlineData("external_key,name,class,location\nK1,Pump,Pumps,LOC\n", "Required column \\\"tag\\\" is missing")]
    [InlineData("external_key;name;class;location;tag\nK1;Pump;Pumps;LOC;T1\n", "semicolons")]
    [InlineData("external_key,name,class,location,tag\n", "no data rows")]
    [InlineData("external_key,name,class,location,tag,name\nK1,P,C,L,T,P\n", "more than once")]
    [InlineData("external_key,name,class,location,tag\nK1,\"Pump,C,L,T\n", "not closed")]
    public async Task AST08_GivenBadFile_WhenUpload_ThenRefusedWithReasonAndNothingStaged(string csv, string reason)
    {
        var s = await SetupAsync("imp-hdr");
        var before = await fx.CountAsync(s.O.Org.OrgId, "SELECT count(*) FROM app.import_batch");
        await AssertProblemAsync(await UploadAsync(s.Admin, "assets", csv), (HttpStatusCode)422, reason);
        Assert.Equal(before, await fx.CountAsync(s.O.Org.OrgId, "SELECT count(*) FROM app.import_batch"));
    }

    [Fact] // AST-08 step 2: a file that is not UTF-8 is refused; an unknown column is accepted with a warning and ignored; an unknown template is refused
    public async Task AST08_GivenNonUtf8OrUnknownColumnOrKind_WhenUpload_ThenRefusedOrWarned()
    {
        var s = await SetupAsync("imp-enc");
        var latin1 = Encoding.Latin1.GetBytes("external_key,name,class,location,tag\nK1,Pompe été,C,L,T\n");
        await AssertProblemAsync(await UploadBytesAsync(s.Admin, "assets", latin1), (HttpStatusCode)422, "not UTF-8");
        var withColour = AssetsCsv("UC", s.ClassName, s.Location, 1).Replace(",catch_all\n", ",catch_all,colour\n", StringComparison.Ordinal).Replace(",no\n", ",no,red\n", StringComparison.Ordinal);
        var batch = await StageAsync(s.Admin, "assets", withColour);
        Assert.Contains(batch["warnings"]!.AsArray(), w => ((string)w!).Contains("colour", StringComparison.Ordinal));
        Assert.Equal(1, Count(await DryRunAsync(s.Admin, Id(batch)), "created"));
        await AssertProblemAsync(await UploadAsync(s.Admin, "spare_parts", "a\n1\n"), (HttpStatusCode)422, "template");
        var bom = new byte[] { 0xEF, 0xBB, 0xBF }.Concat(Encoding.UTF8.GetBytes(AssetsCsv("BOM", s.ClassName, s.Location, 1))).ToArray();
        Assert.Equal(1, Count(await DryRunAsync(s.Admin, Id(await R3.CreatedJsonAsync(await UploadBytesAsync(s.Admin, "assets", bom)))), "created"));
    }

    // Run 7 ONB-R7-7 K368 (disclosed amendment): the tenant import_rows limit now answers the one size-refusal shape, 422 import_too_large
    // (rowCount, maxRows, errors.file), instead of 429; the method name keeps its Run 1 spelling so the history stays traceable
    [Fact] // AST-08 open question (row limit): the organization's import_rows limit (PLT-49) refuses a larger file with 422 import_too_large naming the limit
    public async Task AST08_GivenRowLimit_WhenFileHasMoreRows_Then429()
    {
        var s = await SetupAsync("imp-limit");
        await fx.SuperExecAsync("""
            INSERT INTO platform.tenant_limit (org_id, id, limit_kind, limit_value, unit, effective_from, created_by, updated_by)
            VALUES (@o, uuidv7(), 'import_rows', 5, 'rows', current_date - 1, @o, @o)
            """, ("o", s.O.Org.OrgId));
        await AssertProblemAsync(await UploadAsync(s.Admin, "assets", AssetsCsv("LM", s.ClassName, s.Location, 6)), HttpStatusCode.UnprocessableEntity, "import_too_large");
        Assert.Equal(HttpStatusCode.Created, (await UploadAsync(s.Admin, "assets", AssetsCsv("LM", s.ClassName, s.Location, 5))).StatusCode);
    }

    [Fact] // AST-08 concurrency: a stale row version is refused (412); nothing runs; an unknown mode is refused at the field
    public async Task AST08_GivenStaleRowVersion_WhenCommit_Then412()
    {
        var s = await SetupAsync("imp-conc");
        var batch = await StageAsync(s.Admin, "assets", AssetsCsv("CV", s.ClassName, s.Location, 1));
        await DryRunAsync(s.Admin, Id(batch));
        var res = await RunAsync(s.Admin, Id(batch), "commit", rowVersion: (int)batch["rowVersion"]!);
        Assert.Equal(HttpStatusCode.PreconditionFailed, res.StatusCode);
        Assert.Equal(0, await fx.AssetsWithPrefixAsync(s.O.Org.OrgId, "CV"));
        await AssertProblemAsync(await RunAsync(s.Admin, Id(batch), "commit", mode: "replace"), (HttpStatusCode)422, "mode");
    }

    [Fact] // AST-25: an asset created by a committed batch shows an "import" event on its timeline
    public async Task AST08_GivenCommittedAsset_WhenTimelineRead_ThenImportEventListed()
    {
        var s = await SetupAsync("imp-tl");
        var batch = await StageAsync(s.Admin, "assets", AssetsCsv("TL", s.ClassName, s.Location, 1));
        var done = await CommitAsync(s.Admin, Id(batch));
        var id = await fx.AssetIdAsync(s.O.Org.OrgId, "TL-00001");
        var page = await R2.OkJsonAsync(await s.Admin.GetAsync($"/api/v1/timeline/assets/{id}?eventType=import"));
        var item = page["items"]!.AsArray().Single();
        Assert.Equal($"Created by import {(string)done["batchNumber"]!}", (string)item!["summary"]!);
        Assert.DoesNotContain("import", page["notYetAvailableTypes"]!.AsArray().Select(t => (string)t!));
    }

    [Fact] // AST-08 templates: classes (parent by key in the same file), locations (parent by key and by short-code path) and the hierarchy template (parent links, cycle against the tree refused)
    public async Task AST08_GivenClassLocationAndHierarchyTemplates_WhenCommitted_ThenRecordsLinked()
    {
        var o = await R2.OrgAsync(fx, "imp-tpl");
        var org = o.Org.OrgId;
        var admin = await fx.AdminAsync(o);
        var classes = await StageAsync(admin, "asset_classes",
            "external_key,name,description,parent_class,naming_convention,default_criticality\nC-SUB,Booster pumps,,C-ROOT,,\nC-ROOT,Rotating equipment,,,,\n");
        var cdone = await CommitAsync(admin, Id(classes));
        Assert.Equal(2, Count(cdone, "created"));
        Assert.Equal(1L, await fx.CountAsync(org, "SELECT count(*) FROM app.asset_class c JOIN app.asset_class p ON p.id = c.parent_class_id WHERE c.name = 'Booster pumps' AND p.name = 'Rotating equipment' AND c.import_batch_id = @b",
            ("b", Id(classes))));
        Assert.Equal(2, Count(await CommitAsync(admin, Id(await StageAsync(admin, "asset_classes",
            "external_key,name,description,parent_class,naming_convention,default_criticality\nC-SUB,Booster pumps,,C-ROOT,,\nC-ROOT,Rotating equipment,,,,\n"))), "unchanged"));

        await fx.LocationAsync(org, o.Org.SiteId, "Type seed");
        var locs = await StageAsync(admin, "locations",
            "external_key,name,node_type,short_code,parent_external_key,parent_path,description\nL-ROOM,Pump room,Area,PR,L-BLD,,\nL-BLD,Building A,Area,BA,,MP,\nL-LAB,Lab,Area,LB,,MP/BA,\n");
        var ldone = await CommitAsync(admin, Id(locs));
        Assert.Equal(3, Count(ldone, "created"));
        Assert.Equal(2L, await fx.CountAsync(org, "SELECT count(*) FROM app.location_node c JOIN app.location_node p ON p.id = c.parent_id WHERE p.external_key = 'L-BLD' AND c.import_batch_id = @b",
            ("b", Id(locs))));

        var assets = await StageAsync(admin, "assets", AssetHeader + "\n" +
            "H-1,Booster set,C-SUB,L-ROOM,H-T1,,,,,,,,,,,,\nH-2,Booster motor,Booster pumps,MP/BA/PR,H-T2,,,,,,,,,,,,\nH-3,Booster drive,C-SUB,L-ROOM,H-T3,,,,,,,,,,,,\n");
        Assert.Equal(3, Count(await CommitAsync(admin, Id(assets)), "created"));
        var hierarchy = await StageAsync(admin, "asset_hierarchy", "external_key,parent_external_key\nH-2,H-1\nH-3,H-2\n");
        var hdone = await CommitAsync(admin, Id(hierarchy));
        Assert.Equal(2, Count(hdone, "updated"));
        Assert.Equal(1L, await fx.CountAsync(org, "SELECT count(*) FROM app.asset c JOIN app.asset p ON p.id = c.parent_asset_id WHERE c.external_key = 'H-3' AND p.external_key = 'H-2'"));
        var cycle = await StageAsync(admin, "asset_hierarchy", "external_key,parent_external_key\nH-1,H-3\n");
        var cdry = await DryRunAsync(admin, Id(cycle), mode: "update");
        Assert.Equal(1, Count(cdry, "errors"));
        Assert.Contains("cycle", (string)(await RowsAsync(admin, Id(cycle))).Single()["messages"]![0]!["text"]!, StringComparison.Ordinal);
        Assert.False((bool)(await R2.OkJsonAsync(await admin.GetAsync($"/api/v1/imports/{Id(hierarchy)}/undo-check")))["canUndo"]!);
    }

    [Fact] // AST-08 step 1: the templates list in import order with their columns; the template download is the header plus one example row
    public async Task AST08_GivenTemplates_WhenListedAndDownloaded_ThenHeaderAndExampleRow()
    {
        var s = await SetupAsync("imp-dl");
        var list = await R2.OkArrayAsync(await s.Admin.GetAsync("/api/v1/imports/templates"));
        var kinds = list.Select(t => (string)t!["kind"]!).ToList();
        Assert.Equal(["asset_classes", "locations", "assets", "asset_hierarchy"], kinds.Where(k => k is "asset_classes" or "locations" or "assets" or "asset_hierarchy").ToList());
        Assert.All(list, t => Assert.True((bool)t!["canImport"]!));
        var res = await s.Admin.GetAsync("/api/v1/imports/templates/assets/csv");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var lines = (await res.Content.ReadAsStringAsync()).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2, lines.Length);
        // Run 9 R4 (disclosed amendment, register K624): D40 imports never set the safety-critical flag; the assets template no longer offers the column
        Assert.Equal(AssetHeader, lines[0]); // K624 extended: AssetHeader (R5ImportSupport) is now the current template header
        Assert.DoesNotContain("safety_critical", lines[0], StringComparison.Ordinal);
        var tech = await fx.TechAsync(s.O);
        Assert.Equal(HttpStatusCode.Forbidden, (await tech.GetAsync("/api/v1/imports/templates")).StatusCode);
    }
}
