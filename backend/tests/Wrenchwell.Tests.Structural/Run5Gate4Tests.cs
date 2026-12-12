using System.Text.RegularExpressions;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 5 Gate 4 fix loop, fixer F1 (inventory; cse_r5_report.md, g4_fix_brief.md K251, K252, K258, K259): source and migration text asserts for the
/// fixes that an integration test cannot drive deterministically (lock order, unit-of-work boundaries, migration content). Comments are stripped
/// before matching, so a fix explained in a comment but missing in code fails.
/// </summary>
public sealed class Run5Gate4InventoryTests
{
    private static readonly string Src = Path.Combine(RepoPaths.Backend, "src");

    private static string Code(params string[] parts)
    {
        var text = File.ReadAllText(Path.Combine([Src, .. parts]));
        text = Regex.Replace(text, @"/\*.*?\*/", string.Empty, RegexOptions.Singleline);
        return Regex.Replace(text, @"//[^\n]*", string.Empty);
    }

    private static string Sql(string file) => File.ReadAllText(Path.Combine(Src, "Wrenchwell.Data", "Migrations", "Sql", file));

    private static string SqlCode(string file) => Regex.Replace(Sql(file), @"--[^\n]*", string.Empty);

    [Fact] // CSE-R5-01 / K258: the reverse endpoint refuses every movement with a document (source other than manual) with reverse_through_document
    public void CSE01_GivenStockService_WhenRead_ThenOnlyManualMovementsReversed()
    {
        var s = Code("Wrenchwell.Modules.Inventory", "StockService.cs");
        Assert.Matches(@"SourceType\s*!=\s*LedgerSources\.Manual", s);
        Assert.Contains("InventoryR4Errors.ReverseThroughDocument", s, StringComparison.Ordinal);
    }

    [Fact] // CSE-R5-02 / -06 / K258: the un-reversed remainder is checked INSIDE the ledger, after its advisory lock; the transfer cancel compensates the remainder only
    public void CSE02_GivenLedger_WhenRead_ThenReversalRemainderCheckedUnderTheLock()
    {
        var s = Code("Wrenchwell.Modules.Inventory", "StockLedger.cs");
        var lockAt = s.IndexOf("pg_advisory_xact_lock", StringComparison.Ordinal);
        var checkAt = s.IndexOf("reversedSoFar", StringComparison.Ordinal);
        Assert.True(lockAt > 0 && checkAt > lockAt, "the reversal remainder is read after the advisory lock");
        Assert.Contains("InventoryErrors.AlreadyReversed", s, StringComparison.Ordinal);
        var t = Code("Wrenchwell.Modules.Inventory", "TransferService.cs");
        Assert.Matches(@"-remaining,\s*null,\s*LedgerSources\.TransferLine", t);
        Assert.DoesNotContain("-original.QuantityBase", t, StringComparison.Ordinal);
    }

    [Fact] // CSE-R5-07 / K259: the service refuses below zero only a movement that lowers stock; M067 replaces the backstop with the same rule
    public void CSE07_GivenLedgerAndM067_WhenRead_ThenOnlyDecreasesRefusedBelowZero()
    {
        Assert.Matches(@"after\s*<\s*0\s*&&\s*qtyBase\s*<\s*0", Code("Wrenchwell.Modules.Inventory", "StockLedger.cs"));
        var m = SqlCode("M067_InventoryGate4.sql");
        Assert.Contains("CREATE OR REPLACE FUNCTION app.tg_stock_balance_apply()", m, StringComparison.Ordinal);
        Assert.Contains("NEW.quantity_base < 0 AND new_on_hand < 0 AND NOT NEW.negative_override", m, StringComparison.Ordinal);
        Assert.Contains("SECURITY DEFINER SET search_path = pg_catalog, app, pg_temp", m, StringComparison.Ordinal);
    }

    [Fact] // CSE-R5-08 / K252: stock_reservation (and no other table) gains the DELETE grant, guarded by rules.tg_guard_retention_delete instead of tg_reject_delete
    public void CSE08_GivenM067_WhenRead_ThenOnlyStockReservationBecomesPurgeable()
    {
        var m = SqlCode("M067_InventoryGate4.sql");
        var grants = Regex.Matches(m, @"GRANT\s+DELETE\s+ON\s+(\S+)", RegexOptions.IgnoreCase).Select(g => g.Groups[1].Value).ToList();
        Assert.Equal(["app.stock_reservation"], grants);
        Assert.Contains("DROP TRIGGER tg_reject_delete ON app.stock_reservation;", m, StringComparison.Ordinal);
        Assert.Contains("CREATE TRIGGER tg_guard_retention_delete BEFORE DELETE ON app.stock_reservation", m, StringComparison.Ordinal);
        Assert.Single(Regex.Matches(m, @"DROP\s+TRIGGER", RegexOptions.IgnoreCase));
    }

    [Fact] // CSE-R5-19: each Run 5 reminder source runs in its own unit of work with its own catch (never inside the PMS-22 run's transaction)
    public void CSE19_GivenReminderJobs_WhenRead_ThenRun5SourcesIsolated()
    {
        var s = Code("Wrenchwell.Hosting", "ReminderJobs.cs");
        Assert.Matches(@"SourceAsync\(org,\s*""inventory"",[^\n]*InventoryReminders", s);
        Assert.Matches(@"SourceAsync\(org,\s*""vendor_insurance"",[^\n]*InsuranceReminders", s);
        Assert.Single(Regex.Matches(s, @"InventoryReminders>\(\)"));
        Assert.Single(Regex.Matches(s, @"InsuranceReminders>\(\)"));
    }

    [Fact] // CSE-R5-21: M067 reads the bin FOR SHARE in the ledger check and the bin close locks the location row FOR UPDATE before its emptiness check
    public void CSE21_GivenM067AndLocationClose_WhenRead_ThenBinCloseAndMovementSerialize()
    {
        Assert.Matches(@"FROM app\.stock_location l WHERE l\.org_id = NEW\.org_id AND l\.id = NEW\.bin_id FOR SHARE", SqlCode("M067_InventoryGate4.sql"));
        var s = Code("Wrenchwell.Modules.Inventory", "LocationService.cs");
        var lockAt = s.IndexOf("FROM app.stock_location WHERE org_id = {org} AND id = {row.Id} FOR UPDATE", StringComparison.Ordinal);
        var checkAt = lockAt < 0 ? -1 : s.IndexOf("b.OnHand != 0", lockAt, StringComparison.Ordinal); // Developer: the close's own check, after the lock (another method checks bins earlier in the file)
        Assert.True(lockAt > 0 && checkAt > lockAt, "the location row is locked before the emptiness check");
    }

    [Fact] // CSE-R5-22 / -23 / -24: multi-line posts in part order; the part cost row inserted ON CONFLICT DO NOTHING; the stock-level import locks before reading on hand
    public void CSE22_GivenLedgerWriters_WhenRead_ThenLockOrderAndRaceSafeCostRow()
    {
        Assert.True(Regex.Matches(Code("Wrenchwell.Modules.Inventory", "TransferService.cs"), @"OrderBy\(l => l\.PartId\)").Count >= 3, "transfer ship, receive and cancel post in part order");
        Assert.Matches(@"OrderBy\(l => l\.PartId\)", Code("Wrenchwell.Modules.Inventory", "CountService.cs"));
        Assert.Contains("ON CONFLICT (org_id, part_id) DO NOTHING", Code("Wrenchwell.Modules.Inventory", "StockLedger.cs"), StringComparison.Ordinal);
        var import = Code("Wrenchwell.Modules.Inventory", "StockLevelImport.cs");
        var lockAt = import.IndexOf("pg_advisory_xact_lock", StringComparison.Ordinal);
        Assert.True(lockAt > 0 && lockAt < import.IndexOf("var hasLedger", StringComparison.Ordinal), "the import takes the ledger lock before reading on hand");
    }

    [Fact] // CSE-R5-26: M067 freezes every line of a posted sheet, and the post saves the lines before it posts the sheet
    public void CSE26_GivenM067AndCountPost_WhenRead_ThenPostedLinesFrozen()
    {
        Assert.Contains("IF s_state IN ('cancelled','posted') AND (to_jsonb(NEW) - keep_cols) IS DISTINCT FROM (to_jsonb(OLD) - keep_cols)", SqlCode("M067_InventoryGate4.sql"),
            StringComparison.Ordinal);
        var s = Code("Wrenchwell.Modules.Inventory", "CountService.cs");
        Assert.Matches(@"await db\.SaveChangesAsync\(ct\);\s*s\.State = Run5R4Values\.CountPosted;", s);
    }

    [Fact] // CSE-R5-42 / -43: the day marker is written only after the work ran under its lock; the nightly balance check takes a per-organization try-lock
    public void CSE42_GivenR4Jobs_WhenRead_ThenMarkerAfterWorkAndBalanceCheckLocked()
    {
        var h = Code("Wrenchwell.Hosting", "InventoryR4Jobs.cs");
        foreach (var (work, guard) in new[] { (".PlanAsync(ct)", "if (result.LockTaken) await InventoryJobDay.MarkAsync"), (".RunNightlyAsync(ct)", "if (result is not null) await InventoryJobDay.MarkAsync"),
                     ("<InventoryDailySweeps>().RunAsync(ct)", "if (result.LockTaken) await InventoryJobDay.MarkAsync") })
        {
            var workAt = h.IndexOf(work, StringComparison.Ordinal);
            Assert.True(workAt > 0 && h.IndexOf(guard, workAt, StringComparison.Ordinal) > workAt, $"{work}: the marker follows the work");
        }

        Assert.DoesNotContain("db.Add(new BackgroundJobRecord", h[..h.IndexOf("public static async Task MarkAsync", StringComparison.Ordinal)], StringComparison.Ordinal);
        Assert.Contains("TryLockAsync(\"inventory.balance_check\"", Code("Wrenchwell.Modules.Inventory", "InventoryR4Jobs.cs"), StringComparison.Ordinal);
    }

    [Fact] // CSE-R5-15 / -37: organization-wide writes and reads need the verb on all sites (review create-part; the consistency route)
    public void CSE15_GivenReviewAndConsistency_WhenRead_ThenAllSitesRequired()
    {
        Assert.Contains("SitesAsync(Areas.Inventory, Actions.Create, ct) is not null", Code("Wrenchwell.Modules.Inventory", "PartReviewService.cs"), StringComparison.Ordinal);
        Assert.Matches(@"""/inventory/consistency""[^;]*\.Requires\(Areas\.Inventory, Actions\.Administer\)\.OnAllSites\(\)", Code("Wrenchwell.Api", "Endpoints", "InventoryR4Endpoints.cs"));
    }

    [Fact] // CSE-R5-16 / K251: the part-line issue and return check the bin's site against the order's site before posting
    public void CSE16_GivenPartLineService_WhenRead_ThenIssueAndReturnCheckTheSite()
    {
        var s = Code("Wrenchwell.Modules.Work", "WorkOrderPartLinesR2.cs");
        Assert.Equal(2, Regex.Matches(s, @"await EnsureBinAtOrderSiteAsync\(w, binId, ct\);").Count);
        Assert.Contains("InventoryR4Errors.StoreroomOtherSite", s, StringComparison.Ordinal);
    }

    [Fact] // CSE-R5-03 / -14 / -36: the new audit names are written by product code (the calibration draft edit, the count entry, the withdrawn settings draft)
    public void CSE03_GivenServices_WhenRead_ThenEditsAndEntriesAudited()
    {
        var cal = Code("Wrenchwell.Modules.Inventory", "CalibrationService.cs");
        Assert.True(Regex.Matches(cal, @"InventoryEvents\.CalibrationRecorded").Count >= 2, "record and every draft edit write calibration.recorded");
        Assert.Contains("InventoryR4Errors.CalibrationNotRecorder", cal, StringComparison.Ordinal);
        Assert.Contains("InventoryEvents.CountLineCounted", Code("Wrenchwell.Modules.Inventory", "CountService.cs"), StringComparison.Ordinal);
        Assert.Contains("InventoryEvents.SettingsWithdrawn", Code("Wrenchwell.Modules.Inventory", "InventoryAdmin.cs"), StringComparison.Ordinal);
    }

    [Fact] // M067 is locked and registered (CO-1-AC10 pattern)
    public void M067_GivenLockFileAndMigrations_WhenRead_ThenRegistered()
    {
        Assert.Contains("Wrenchwell.Data.Migrations.Sql.M067_InventoryGate4.sql", File.ReadAllText(Path.Combine(RepoPaths.Backend, "tests", "Wrenchwell.Tests.Structural", "migrations.lock.json")),
            StringComparison.Ordinal);
        Assert.Contains("M067_InventoryGate4 : SqlGroupMigration", File.ReadAllText(Path.Combine(Src, "Wrenchwell.Data", "Migrations", "Migrations.cs")), StringComparison.Ordinal);
    }
}
