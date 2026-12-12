using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Wrenchwell.Data.Migrations;

/// <summary>
/// Context used only by the migrate step (as ww_owner). Its model is empty: the schema comes from the SQL generated from
/// the Gate 1 PDM (decision D01). History is kept in platform.__ef_migrations_history (PDM section 12, M001).
/// </summary>
public sealed class MigrationDbContext(DbContextOptions<MigrationDbContext> options) : DbContext(options)
{
    public const string HistoryTable = "__ef_migrations_history";
    public const string HistorySchema = "platform";
}

/// <summary>Reads the embedded migration SQL files.</summary>
public static class MigrationSql
{
    private static readonly Assembly Asm = typeof(MigrationSql).Assembly;

    /// <summary>All embedded SQL resources for a group, generated first, then hand-written controls.</summary>
    public static IReadOnlyList<(string Name, string Sql)> ForGroup(string group)
    {
        var prefix = $"Wrenchwell.Data.Migrations.Sql.{group}_";
        return Asm.GetManifestResourceNames()
            .Where(n => n.StartsWith(prefix, StringComparison.Ordinal))
            .OrderBy(n => n.EndsWith(".generated.sql", StringComparison.Ordinal) ? 0 : n.EndsWith(".controls.sql", StringComparison.Ordinal) ? 2 : 1)
            .ThenBy(n => n, StringComparer.Ordinal)
            .Select(n => (n, Read(n)))
            .ToList();
    }

    public static IReadOnlyList<string> AllResourceNames() =>
        Asm.GetManifestResourceNames().Where(n => n.EndsWith(".sql", StringComparison.Ordinal)).OrderBy(n => n, StringComparer.Ordinal).ToList();

    public static string Read(string resourceName)
    {
        using var stream = Asm.GetManifestResourceStream(resourceName) ?? throw new InvalidOperationException($"missing resource {resourceName}");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}

public abstract class SqlGroupMigration : Migration
{
    protected abstract string Group { get; }

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        foreach (var (_, sql) in MigrationSql.ForGroup(Group)) migrationBuilder.Sql(sql);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Rollback is restore-from-backup with the previous image tag (PDM section 12); down migrations are not relied on.");
}

[DbContext(typeof(MigrationDbContext))]
[Migration("20261030000001_M001_Foundations")]
public sealed class M001_Foundations : SqlGroupMigration { protected override string Group => "M001"; }

[DbContext(typeof(MigrationDbContext))]
[Migration("20261030000002_M002_PlatformRegistry")]
public sealed class M002_PlatformRegistry : SqlGroupMigration { protected override string Group => "M002"; }

[DbContext(typeof(MigrationDbContext))]
[Migration("20261030000003_M003_LocationsSitesFiles")]
public sealed class M003_LocationsSitesFiles : SqlGroupMigration { protected override string Group => "M003"; }

[DbContext(typeof(MigrationDbContext))]
[Migration("20261030000004_M004_IdentityAndAccess")]
public sealed class M004_IdentityAndAccess : SqlGroupMigration { protected override string Group => "M004"; }

[DbContext(typeof(MigrationDbContext))]
[Migration("20261030000005_M005_Audit")]
public sealed class M005_Audit : SqlGroupMigration { protected override string Group => "M005"; }

[DbContext(typeof(MigrationDbContext))]
[Migration("20261030000006_M006_RetentionRulesConfiguration")]
public sealed class M006_RetentionRulesConfiguration : SqlGroupMigration { protected override string Group => "M006"; }

[DbContext(typeof(MigrationDbContext))]
[Migration("20261030000007_M007_NotificationsJobsIdempotency")]
public sealed class M007_NotificationsJobsIdempotency : SqlGroupMigration { protected override string Group => "M007"; }

[DbContext(typeof(MigrationDbContext))]
[Migration("20261030000008_M008_AssetCore")]
public sealed class M008_AssetCore : SqlGroupMigration { protected override string Group => "M008"; }

[DbContext(typeof(MigrationDbContext))]
[Migration("20261030000009_M009_DocumentsMetersReadings")]
public sealed class M009_DocumentsMetersReadings : SqlGroupMigration { protected override string Group => "M009"; }

[DbContext(typeof(MigrationDbContext))]
[Migration("20261030000010_M010_ImportStaging")]
public sealed class M010_ImportStaging : SqlGroupMigration { protected override string Group => "M010"; }

[DbContext(typeof(MigrationDbContext))]
[Migration("20261030000011_M011_ReportingViews")]
public sealed class M011_ReportingViews : SqlGroupMigration { protected override string Group => "M011"; }

[DbContext(typeof(MigrationDbContext))]
[Migration("20261030000012_M012_TriggerArgsFix")]
public sealed class M012_TriggerArgsFix : SqlGroupMigration { protected override string Group => "M012"; }

[DbContext(typeof(MigrationDbContext))]
[Migration("20261030000013_M013_AuditOwnerGuard")]
public sealed class M013_AuditOwnerGuard : SqlGroupMigration { protected override string Group => "M013"; }

[DbContext(typeof(MigrationDbContext))]
[Migration("20261030000018_M018_AssetsDataQualityKinds")]
public sealed class M018_AssetsDataQualityKinds : SqlGroupMigration { protected override string Group => "M018"; }

[DbContext(typeof(MigrationDbContext))]
[Migration("20261030000020_M020_ImportHierarchyKind")]
public sealed class M020_ImportHierarchyKind : SqlGroupMigration { protected override string Group => "M020"; }

[DbContext(typeof(MigrationDbContext))]
[Migration("20261030000021_M021_LabelFormatGeometry")]
public sealed class M021_LabelFormatGeometry : SqlGroupMigration { protected override string Group => "M021"; }

[DbContext(typeof(MigrationDbContext))]
[Migration("20261030000023_M023_MeterRollover")]
public sealed class M023_MeterRollover : SqlGroupMigration { protected override string Group => "M023"; }

[DbContext(typeof(MigrationDbContext))]
[Migration("20261030000024_M024_TeamRoleAssignment")]
public sealed class M024_TeamRoleAssignment : SqlGroupMigration { protected override string Group => "M024"; }

[DbContext(typeof(MigrationDbContext))]
[Migration("20261030000025_M025_PersonPreference")]
public sealed class M025_PersonPreference : SqlGroupMigration { protected override string Group => "M025"; }

[DbContext(typeof(MigrationDbContext))]
[Migration("20261030000026_M026_PasskeyFactor")]
public sealed class M026_PasskeyFactor : SqlGroupMigration { protected override string Group => "M026"; }

[DbContext(typeof(MigrationDbContext))]
[Migration("20261030000027_M027_SamlFederation")]
public sealed class M027_SamlFederation : SqlGroupMigration { protected override string Group => "M027"; }

[DbContext(typeof(MigrationDbContext))]
[Migration("20261030000028_M028_Custody")]
public sealed class M028_Custody : SqlGroupMigration { protected override string Group => "M028"; }

[DbContext(typeof(MigrationDbContext))]
[Migration("20261102000029_M029_WorkCheckWidening")]
public sealed class M029_WorkCheckWidening : SqlGroupMigration { protected override string Group => "M029"; }

[DbContext(typeof(MigrationDbContext))]
[Migration("20261102000030_M030_WorkOrderCore")]
public sealed class M030_WorkOrderCore : SqlGroupMigration { protected override string Group => "M030"; }

[DbContext(typeof(MigrationDbContext))]
[Migration("20261102000031_M031_PermissionVerbs")]
public sealed class M031_PermissionVerbs : SqlGroupMigration { protected override string Group => "M031"; }

[DbContext(typeof(MigrationDbContext))]
[Migration("20261102000032_M032_RetentionRecordTypes")]
public sealed class M032_RetentionRecordTypes : SqlGroupMigration { protected override string Group => "M032"; }

[DbContext(typeof(MigrationDbContext))]
[Migration("20261102000033_M033_Requests")]
public sealed class M033_Requests : SqlGroupMigration { protected override string Group => "M033"; }

[DbContext(typeof(MigrationDbContext))]
[Migration("20261102000034_M034_RequestCategoriesRouting")]
public sealed class M034_RequestCategoriesRouting : SqlGroupMigration { protected override string Group => "M034"; }

[DbContext(typeof(MigrationDbContext))]
[Migration("20261102000035_M035_TriageConversion")]
public sealed class M035_TriageConversion : SqlGroupMigration { protected override string Group => "M035"; }

[DbContext(typeof(MigrationDbContext))]
[Migration("20261102000036_M036_AssignmentApproval")]
public sealed class M036_AssignmentApproval : SqlGroupMigration { protected override string Group => "M036"; }

[DbContext(typeof(MigrationDbContext))]
[Migration("20261102000037_M037_Checklists")]
public sealed class M037_Checklists : SqlGroupMigration { protected override string Group => "M037"; }

[DbContext(typeof(MigrationDbContext))]
[Migration("20261102000038_M038_SignaturesSafety")]
public sealed class M038_SignaturesSafety : SqlGroupMigration { protected override string Group => "M038"; }

[DbContext(typeof(MigrationDbContext))]
[Migration("20261102000039_M039_ExecutionData")]
public sealed class M039_ExecutionData : SqlGroupMigration { protected override string Group => "M039"; }

[DbContext(typeof(MigrationDbContext))]
[Migration("20261102000040_M040_Comments")]
public sealed class M040_Comments : SqlGroupMigration { protected override string Group => "M040"; }

[DbContext(typeof(MigrationDbContext))]
[Migration("20261102000041_M041_Closeout")]
public sealed class M041_Closeout : SqlGroupMigration { protected override string Group => "M041"; }

[DbContext(typeof(MigrationDbContext))]
[Migration("20261103000042_M042_Addenda")]
public sealed class M042_Addenda : SqlGroupMigration { protected override string Group => "M042"; }

[DbContext(typeof(MigrationDbContext))]
[Migration("20261104000043_M043_ListsImport")]
public sealed class M043_ListsImport : SqlGroupMigration { protected override string Group => "M043"; }

[DbContext(typeof(MigrationDbContext))]
[Migration("20261104000044_M044_SignatureSeal")]
public sealed class M044_SignatureSeal : SqlGroupMigration { protected override string Group => "M044"; }

[DbContext(typeof(MigrationDbContext))]
[Migration("20261104000045_M045_ImportedAndCustomValueSeal")]
public sealed class M045_ImportedAndCustomValueSeal : SqlGroupMigration { protected override string Group => "M045"; }

[DbContext(typeof(MigrationDbContext))]
[Migration("20261105000046_M046_ClocksTimeZonesPermissions")]
public sealed class M046_ClocksTimeZonesPermissions : SqlGroupMigration { protected override string Group => "M046"; }

[DbContext(typeof(MigrationDbContext))]
[Migration("20261105000047_M047_PmCore")]
public sealed class M047_PmCore : SqlGroupMigration { protected override string Group => "M047"; }

[DbContext(typeof(MigrationDbContext))]
[Migration("20261105000048_M048_PmGenerationReminders")]
public sealed class M048_PmGenerationReminders : SqlGroupMigration { protected override string Group => "M048"; }

[DbContext(typeof(MigrationDbContext))]
[Migration("20261105000049_M049_PmMetersEventsPartsImport")]
public sealed class M049_PmMetersEventsPartsImport : SqlGroupMigration { protected override string Group => "M049"; }

[DbContext(typeof(MigrationDbContext))]
[Migration("20261105000050_M050_MeterOutlierHardMaxBreach")]
public sealed class M050_MeterOutlierHardMaxBreach : SqlGroupMigration { protected override string Group => "M050"; }

[DbContext(typeof(MigrationDbContext))]
[Migration("20261105000051_M051_Inspections")]
public sealed class M051_Inspections : SqlGroupMigration { protected override string Group => "M051"; }

[DbContext(typeof(MigrationDbContext))]
[Migration("20261106000052_M052_PreuseInspectionInsert")]
public sealed class M052_PreuseInspectionInsert : SqlGroupMigration { protected override string Group => "M052"; }

[DbContext(typeof(MigrationDbContext))]
[Migration("20261106000053_M053_Planning")]
public sealed class M053_Planning : SqlGroupMigration { protected override string Group => "M053"; }

[DbContext(typeof(MigrationDbContext))]
[Migration("20261106000054_M054_PlanningR6b")]
public sealed class M054_PlanningR6b : SqlGroupMigration { protected override string Group => "M054"; }

[DbContext(typeof(MigrationDbContext))]
[Migration("20261106000055_M055_Automation")]
public sealed class M055_Automation : SqlGroupMigration { protected override string Group => "M055"; }

[DbContext(typeof(MigrationDbContext))]
[Migration("20261106000056_M056_Projects")]
public sealed class M056_Projects : SqlGroupMigration { protected override string Group => "M056"; }

[DbContext(typeof(MigrationDbContext))]
[Migration("20261106000057_M057_Gate4Fixes")]
public sealed class M057_Gate4Fixes : SqlGroupMigration { protected override string Group => "M057"; }

[DbContext(typeof(MigrationDbContext))]
[Migration("20261107000058_M058_ReviewFix1")]
public sealed class M058_ReviewFix1 : SqlGroupMigration { protected override string Group => "M058"; }

[DbContext(typeof(MigrationDbContext))]
[Migration("20261107000059_M059_InventoryCore")]
public sealed class M059_InventoryCore : SqlGroupMigration { protected override string Group => "M059"; }

[DbContext(typeof(MigrationDbContext))]
[Migration("20261107000060_M060_InventoryLinks")]
public sealed class M060_InventoryLinks : SqlGroupMigration { protected override string Group => "M060"; }

[DbContext(typeof(MigrationDbContext))]
[Migration("20261107000061_M061_InventoryContext")]
public sealed class M061_InventoryContext : SqlGroupMigration { protected override string Group => "M061"; }

[DbContext(typeof(MigrationDbContext))]
[Migration("20261107000062_M062_Vendors")]
public sealed class M062_Vendors : SqlGroupMigration { protected override string Group => "M062"; }

[DbContext(typeof(MigrationDbContext))]
[Migration("20261107000063_M063_Purchasing")]
public sealed class M063_Purchasing : SqlGroupMigration { protected override string Group => "M063"; }

[DbContext(typeof(MigrationDbContext))]
[Migration("20261108000064_M064_Counts")]
public sealed class M064_Counts : SqlGroupMigration { protected override string Group => "M064"; }

[DbContext(typeof(MigrationDbContext))]
[Migration("20261108000065_M065_Calibration")]
public sealed class M065_Calibration : SqlGroupMigration { protected override string Group => "M065"; }

[DbContext(typeof(MigrationDbContext))]
[Migration("20261108000066_M066_InventoryWidenings")]
public sealed class M066_InventoryWidenings : SqlGroupMigration { protected override string Group => "M066"; }

[DbContext(typeof(MigrationDbContext))]
[Migration("20261108000067_M067_InventoryGate4")]
public sealed class M067_InventoryGate4 : SqlGroupMigration { protected override string Group => "M067"; }

[DbContext(typeof(MigrationDbContext))]
[Migration("20261108000068_M068_ReceiptLineExpiry")]
public sealed class M068_ReceiptLineExpiry : SqlGroupMigration { protected override string Group => "M068"; }

[DbContext(typeof(MigrationDbContext))]
[Migration("20261109000069_M069_ReportingCore")]
public sealed class M069_ReportingCore : SqlGroupMigration { protected override string Group => "M069"; }

[DbContext(typeof(MigrationDbContext))]
[Migration("20261109000070_M070_ReportingKpiSets")]
public sealed class M070_ReportingKpiSets : SqlGroupMigration { protected override string Group => "M070"; }

[DbContext(typeof(MigrationDbContext))]
[Migration("20261109000071_M071_ReportingReportsDashboards")]
public sealed class M071_ReportingReportsDashboards : SqlGroupMigration { protected override string Group => "M071"; }

[DbContext(typeof(MigrationDbContext))]
[Migration("20261109000072_M072_ReportingDeliveryPlatform")]
public sealed class M072_ReportingDeliveryPlatform : SqlGroupMigration { protected override string Group => "M072"; }

[DbContext(typeof(MigrationDbContext))]
[Migration("20261109000073_M073_CarryOverConstraints")]
public sealed class M073_CarryOverConstraints : SqlGroupMigration { protected override string Group => "M073"; }

[DbContext(typeof(MigrationDbContext))]
[Migration("20261110000074_M074_Run6Gate4Hardening")]
public sealed class M074_Run6Gate4Hardening : SqlGroupMigration { protected override string Group => "M074"; }

[DbContext(typeof(MigrationDbContext))]
[Migration("20261111000075_M075_RuleSetWithdrawn")]
public sealed class M075_RuleSetWithdrawn : SqlGroupMigration { protected override string Group => "M075"; }

[DbContext(typeof(MigrationDbContext))]
[Migration("20261111000076_M076_KpiVersionGuardFinal")]
public sealed class M076_KpiVersionGuardFinal : SqlGroupMigration { protected override string Group => "M076"; }

[DbContext(typeof(MigrationDbContext))]
[Migration("20261111000077_M077_RequestPurgeDefinerHardening")]
public sealed class M077_RequestPurgeDefinerHardening : SqlGroupMigration { protected override string Group => "M077"; }

[DbContext(typeof(MigrationDbContext))]
[Migration("20261111000078_M078_OrgIdentifierHashKey")]
public sealed class M078_OrgIdentifierHashKey : SqlGroupMigration { protected override string Group => "M078"; }

[DbContext(typeof(MigrationDbContext))]
[Migration("20261111000079_M079_OnboardingImportWidenings")]
public sealed class M079_OnboardingImportWidenings : SqlGroupMigration { protected override string Group => "M079"; }

[DbContext(typeof(MigrationDbContext))]
[Migration("20261111000080_M080_ReportExportRequest")]
public sealed class M080_ReportExportRequest : SqlGroupMigration { protected override string Group => "M080"; }

[DbContext(typeof(MigrationDbContext))]
[Migration("20261111000081_M081_ReportExportSpecSnapshot")]
public sealed class M081_ReportExportSpecSnapshot : SqlGroupMigration { protected override string Group => "M081"; }

[DbContext(typeof(MigrationDbContext))]
[Migration("20261112000082_M082_FileContentCleared")]
public sealed class M082_FileContentCleared : SqlGroupMigration { protected override string Group => "M082"; }

[DbContext(typeof(MigrationDbContext))]
[Migration("20261112000083_M083_FileContentRemoved")]
public sealed class M083_FileContentRemoved : SqlGroupMigration { protected override string Group => "M083"; }

// Run 9 R1 (PEN-06 to PEN-09; Addendum D29: M084 to M099 reserved for Run 9, build order)
[DbContext(typeof(MigrationDbContext))]
[Migration("20261112000084_M084_CalculationRegistry")]
public sealed class M084_CalculationRegistry : SqlGroupMigration { protected override string Group => "M084"; }

// Run 9 R1b (PEN-02 to PEN-05, PEN-07, PEN-09 clock half; forks K502 to K504, K550)
[DbContext(typeof(MigrationDbContext))]
[Migration("20261112000085_M085_ClockEngineHooks")]
public sealed class M085_ClockEngineHooks : SqlGroupMigration { protected override string Group => "M085"; }

// Run 9 R1b (PEN-10 review tasks; fork K509)
[DbContext(typeof(MigrationDbContext))]
[Migration("20261112000086_M086_ReviewTasks")]
public sealed class M086_ReviewTasks : SqlGroupMigration { protected override string Group => "M086"; }

// Run 9 R1b (PEN-07 calculated checklist step, PEN-12 keep-running PM; fork K501)
[DbContext(typeof(MigrationDbContext))]
[Migration("20261112000087_M087_CalculatedStepsPmKeepRunning")]
public sealed class M087_CalculatedStepsPmKeepRunning : SqlGroupMigration { protected override string Group => "M087"; }

// Run 9 R1-FIX (F6/S2 series per site index; CR7 a calculated step may return to pending)
[DbContext(typeof(MigrationDbContext))]
[Migration("20261113000088_M088_R1FixSeriesSiteCalculatedPending")]
public sealed class M088_R1FixSeriesSiteCalculatedPending : SqlGroupMigration { protected override string Group => "M088"; }

// Run 9 R2 (PEN-13 pack records, record signatures; forks K511, K512, K520)
[DbContext(typeof(MigrationDbContext))]
[Migration("20261113000089_M089_PackRecords")]
public sealed class M089_PackRecords : SqlGroupMigration { protected override string Group => "M089"; }

// Run 9 R2 (PEN-15 source floor and acknowledgment, PEN-16 anchors; forks K512, K513)
[DbContext(typeof(MigrationDbContext))]
[Migration("20261113000090_M090_RetentionFloorAnchors")]
public sealed class M090_RetentionFloorAnchors : SqlGroupMigration { protected override string Group => "M090"; }

// Run 9 R2 (PEN-14 signature level per record type; fork K514)
[DbContext(typeof(MigrationDbContext))]
[Migration("20261113000091_M091_RecordTypeSignatureLevel")]
public sealed class M091_RecordTypeSignatureLevel : SqlGroupMigration { protected override string Group => "M091"; }

// Run 9 R2 (PEN-17 attributes, site time zone edit kinds, calculation input sources; forks K516, K518)
[DbContext(typeof(MigrationDbContext))]
[Migration("20261113000092_M092_AttributesZoneKinds")]
public sealed class M092_AttributesZoneKinds : SqlGroupMigration { protected override string Group => "M092"; }

// Run 9 R2 (PEN-18 pack transaction types; Addendum D22)
[DbContext(typeof(MigrationDbContext))]
[Migration("20261113000093_M093_PackTransactionTypes")]
public sealed class M093_PackTransactionTypes : SqlGroupMigration { protected override string Group => "M093"; }

// Run 9 R2 (PEN-15-AC2, D20: the never-lower rule fires before the row version check)
[DbContext(typeof(MigrationDbContext))]
[Migration("20261113000094_M094_RetentionStampNeverLowerFirst")]
public sealed class M094_RetentionStampNeverLowerFirst : SqlGroupMigration { protected override string Group => "M094"; }

// Run 9 R3 (PEN-19 to PEN-28, AM-05: signature content, slots, step-up, identity, sign-only accounts, certification; forks K519 to K526)
[DbContext(typeof(MigrationDbContext))]
[Migration("20261113000095_M095_SignaturesIdentitySignOff")]
public sealed class M095_SignaturesIdentitySignOff : SqlGroupMigration { protected override string Group => "M095"; }

// Run 9 R3-FIX A (the first two-component signing of a session, the relaxed step-up gate)
[DbContext(typeof(MigrationDbContext))]
[Migration("20261113000096_M096_SessionFirstTwoFactorSigned")]
public sealed class M096_SessionFirstTwoFactorSigned : SqlGroupMigration { protected override string Group => "M096"; }

// Run 9 R4 (PEN-29 to PEN-33, PEN-39, PEN-40: qualification scope and requirements, visibility rules, external_read accounts, location pack
// flags, storeroom custom fields, the qualification reminder item type; forks K526 to K531, K625)
[DbContext(typeof(MigrationDbContext))]
[Migration("20261114000097_M097_PeopleAccessPackFlags")]
public sealed class M097_PeopleAccessPackFlags : SqlGroupMigration { protected override string Group => "M097"; }

// Run 9 R3-FIX2 R3d-1 (RS: one successor per certification, the database backstop of the serialized correction; fork K643)
[DbContext(typeof(MigrationDbContext))]
[Migration("20261114000098_M098_CertificationOneSuccessor")]
public sealed class M098_CertificationOneSuccessor : SqlGroupMigration { protected override string Group => "M098"; }

// Run 9 R5 (PEN-34 to PEN-38, AM-06 to AM-08, PEN-31-AC8/AC9, AM-15-AC2: permit template versions and permits without a work order, document
// revision approval, links, pins and the controlled register, holds and the mothballed status; forks K532 to K537, K545; ALL R5 schema, K658)
[DbContext(typeof(MigrationDbContext))]
[Migration("20261114000099_M099_PermitsDocumentsHolds")]
public sealed class M099_PermitsDocumentsHolds : SqlGroupMigration { protected override string Group => "M099"; }

// Run 9 R6 (PEN-41 to PEN-47, AM-18 to AM-20, AM-24, RS-19: asset couplings, derived valid-through dates, checklist attach by pack flag and limit
// sets, instruments on readings, part flag checks and their warnings, timed entry plans and entries; forks K704 to K716; ALL R6 schema, K658)
[DbContext(typeof(MigrationDbContext))]
[Migration("20261114000100_M100_CouplingValidityChecklistsHooks")]
public sealed class M100_CouplingValidityChecklistsHooks : SqlGroupMigration { protected override string Group => "M100"; }

// Run 9 R7 (PEN-48 to PEN-53, AM-09, AM-23, AM-25: packet required items, export protection, release records and install checks, clock checks,
// clock template pack key, the packet cover choice, the hold visibility rule shape, platform.migration_ids and platform.upgrade_facts; forks
// K719 and up; ALL R7 schema; range M110 to M119)
[DbContext(typeof(MigrationDbContext))]
[Migration("20261115000110_M110_PlatformExport")]
public sealed class M110_PlatformExport : SqlGroupMigration { protected override string Group => "M110"; }

/// <summary>Run 9 Gate 4 S8 (K761): the database floor of K740 signed_at (BEFORE INSERT on app.signature and app.record_signature; additive).</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261115000111_M111_SignedAtDatabaseClock")]
public sealed class M111_SignedAtDatabaseClock : SqlGroupMigration { protected override string Group => "M111"; }

/// <summary>Run 9 Gate 4 L3: REVOKE EXECUTE ON FUNCTION app.record_is_closed(text, uuid) FROM PUBLIC (ww_app keeps its M100 grant; additive).</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261115000112_M112_RecordIsClosedRevokePublic")]
public sealed class M112_RecordIsClosedRevokePublic : SqlGroupMigration { protected override string Group => "M112"; }

// Run 8 groups start at M200 (D39): the fixed later date 20261201 makes every M2xx id sort after any Run 7 id (M075+)
// regardless of build day, and the 6-digit sequence equals the M number.
[DbContext(typeof(MigrationDbContext))]
[Migration("20261201000200_M200_MobileDevicesAndTokens")]
public sealed class M200_MobileDevicesAndTokens : SqlGroupMigration { protected override string Group => "M200"; }

[DbContext(typeof(MigrationDbContext))]
[Migration("20261201000201_M201_MobileSync")]
public sealed class M201_MobileSync : SqlGroupMigration { protected override string Group => "M201"; }

[DbContext(typeof(MigrationDbContext))]
[Migration("20261201000202_M202_OfflineDocumentMarks")]
public sealed class M202_OfflineDocumentMarks : SqlGroupMigration { protected override string Group => "M202"; }

/// <summary>
/// Run 8 R4a (MR8-20, PLT-27-R8): push registrations, push provider settings, 'push' in the five channel CHECKs, the
/// registration purge and the accepted-push-final outbox guard. Number M203 kept although M204 landed first (R8-15,
/// K8-43): EF applies a migration absent from the history regardless of order (Run8/M203OrderTests).
/// </summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261201000203_M203_PushChannel")]
public sealed class M203_PushChannel : SqlGroupMigration { protected override string Group => "M203"; }

/// <summary>Run 8 R3a (WOM-51-R8): auth_method gains device_pin_offline, coupled to the simple level by CHECK.</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261201000204_M204_OfflineSignatureMethod")]
public sealed class M204_OfflineSignatureMethod : SqlGroupMigration { protected override string Group => "M204"; }

/// <summary>Run 8 R4b review fix (K8-66 S4): sync_quarantine_item.author_verified, set once at intake.</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261201000205_M205_QuarantineAuthorVerified")]
public sealed class M205_QuarantineAuthorVerified : SqlGroupMigration { protected override string Group => "M205"; }

/// <summary>Run 8 K8-74 (Run 7 guards CO_R7_15_AC5/AC8): the three M201 owner purge/read policies name app.org_id; the three Run 8 purge definers end search_path with pg_temp.</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261201000206_M206_Run8DefinerHardening")]
public sealed class M206_Run8DefinerHardening : SqlGroupMigration { protected override string Group => "M206"; }

/// <summary>Run 8 W4a (K8-96 (2)/(4)): sync_conflict.device_reason, the technician's Keep mine reason, set once at raise.</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261201000207_M207_SyncConflictDeviceReason")]
public sealed class M207_SyncConflictDeviceReason : SqlGroupMigration { protected override string Group => "M207"; }

/// <summary>Run 8 W5a (K8-101 (5), MR8-11-AC5): mobile_device.store_damaged_count and last_store_damaged_at, counted from the device report.</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261201000208_M208_DeviceStoreDamaged")]
public sealed class M208_DeviceStoreDamaged : SqlGroupMigration { protected override string Group => "M208"; }

/// <summary>Run 8 W5b (K8-102): inspection_preuse_check.occurred_at, late_entry and late_reason, the device pre-use submit's late entry.</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261201000209_M209_PreuseLateEntry")]
public sealed class M209_PreuseLateEntry : SqlGroupMigration { protected override string Group => "M209"; }

/// <summary>Run 8 K8-136 F2: sync_quarantine_item.replayed, the accept's replay outcome, served to the device route.</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261201000210_M210_QuarantineReplayed")]
public sealed class M210_QuarantineReplayed : SqlGroupMigration { protected override string Group => "M210"; }

// Run 12 groups (Pack A Safety) take M113 upward on the build day 20261116 (the 6-digit sequence equals the M number); they sort before the
// M2xx ids, which EF tolerates (a migration absent from the history is applied regardless of order, Run8/M203OrderTests).
/// <summary>Run 12 R1 (S5b, S5c, F504): app.pack_record_link and app.pack_record_entry.</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261116000113_M113_PackRecordLinksEntries")]
public sealed class M113_PackRecordLinksEntries : SqlGroupMigration { protected override string Group => "M113"; }

/// <summary>Run 12 R1 (S1, S5f, F501, F523): pack_record layout version and lock on signing, record_type versioned layouts, pack content hash.</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261116000114_M114_PackRecordLockLayouts")]
public sealed class M114_PackRecordLockLayouts : SqlGroupMigration { protected override string Group => "M114"; }

/// <summary>Run 12 R1 (S6, F515, F517, F518): revision approval signatures, revision waiver columns and freeze, document kind, document link type and location.</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261116000115_M115_RevisionSignaturesDocumentKinds")]
public sealed class M115_RevisionSignaturesDocumentKinds : SqlGroupMigration { protected override string Group => "M115"; }

/// <summary>Run 12 R1 (S9, S15, F511, F512): qualification requirement subject and check point widenings, per-person review tasks.</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261116000116_M116_QualificationScopeRetrainingTasks")]
public sealed class M116_QualificationScopeRetrainingTasks : SqlGroupMigration { protected override string Group => "M116"; }

/// <summary>Run 12 R1 (S3, S22, S31, F521): permission verbs templates and acknowledge_floor, pack umbrella, role template code, flag family.</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261116000117_M117_SafetyVerbsUmbrellaTemplates")]
public sealed class M117_SafetyVerbsUmbrellaTemplates : SqlGroupMigration { protected override string Group => "M117"; }

/// <summary>Run 12 R1d (S6, S8, S9, F511, F519): the procedure of an unpinned lockout item, the effective date at approval, retraining task due date and trigger, the pin notice claim.</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261116000118_M118_ProcedurePinsRetraining")]
public sealed class M118_ProcedurePinsRetraining : SqlGroupMigration { protected override string Group => "M118"; }

/// <summary>Run 12 R2 (S17c, S27): app.permit_field_entry, the append-only post-sign values of a permit.</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261116000119_M119_PermitFieldEntries")]
public sealed class M119_PermitFieldEntries : SqlGroupMigration { protected override string Group => "M119"; }

/// <summary>Run 12 R2 (S17, S18, S28, S34, S37, F510, F513, F526): permit template version, template and permit columns; expired to cancelled on the permit row and through the child seal; clock subject permit; program review reminder.</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261116000120_M120_PermitEngineColumns")]
public sealed class M120_PermitEngineColumns : SqlGroupMigration { protected override string Group => "M120"; }

/// <summary>Run 12 R2b (S17 d i, SAF-50, F670): the minimum-wait clock of a permit (subject permit, rule type minutes, no template); one per permit.</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261116000121_M121_PermitWaitClock")]
public sealed class M121_PermitWaitClock : SqlGroupMigration { protected override string Group => "M121"; }

/// <summary>Run 12 R3 (S36, SAF-26, SAF-27, SAF-29): slot rule allow_after_lock, review template renews_on_complete, review task triggered_by_event and triggered_by_ref, reminder item no_eligible_inspector.</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261116000122_M122_InspectionReviewSlotColumns")]
public sealed class M122_InspectionReviewSlotColumns : SqlGroupMigration { protected override string Group => "M122"; }

/// <summary>Run 12 R3 (S22, SAF-25, SAF-26-AC3): review template and task assignee role template (exactly one assignee), slot rule excluded set record_creator.</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261116000123_M123_InspectionAssigneeCreatorSet")]
public sealed class M123_InspectionAssigneeCreatorSet : SqlGroupMigration { protected override string Group => "M123"; }

/// <summary>Run 12 R4 (S19, S38, SAF-05, SAF-36, SAF-59, SAF-60): on_fail and on_out_of_range out_of_service, qualification type maximum validity and citation, qualification evaluated_on, checklist template inspection tier, status event idle_since, PM basis kind and note.</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261116000124_M124_EquipmentOperatorColumns")]
public sealed class M124_EquipmentOperatorColumns : SqlGroupMigration { protected override string Group => "M124"; }

/// <summary>Run 12 R4 (F528, SAF-36): out-of-service status event sources preuse, inspection and step_limit (an order optional for them), qualification type expiry reminder lead days.</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261116000125_M125_OutOfServiceByCheckSources")]
public sealed class M125_OutOfServiceByCheckSources : SqlGroupMigration { protected override string Group => "M125"; }

/// <summary>Run 12 R4 fix (SAF-58-AC5, checklist A2): the recorded time of an asset status event and of a pre-use check is the statement clock (clock_timestamp()), so it follows the asset row lock order.</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261116000126_M126_StatusEvidenceStatementClock")]
public sealed class M126_StatusEvidenceStatementClock : SqlGroupMigration { protected override string Group => "M126"; }

/// <summary>Run 12 review fix cluster E (fixitems_r4 items 4 and 6): the pack item code of a materialized asset class and checklist template (the stable link to the pack item, so a rename keeps the pack data).</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261116000127_M127_PackItemCodes")]
public sealed class M127_PackItemCodes : SqlGroupMigration { protected override string Group => "M127"; }

/// <summary>Run 12 review fix cluster H (fixitems_r4b cluster-F 3, F888): the stable pack step code of a template step and of its work order step snapshot (skippability follows the code, not the label).</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261116000128_M128_PackStepCodes")]
public sealed class M128_PackStepCodes : SqlGroupMigration { protected override string Group => "M128"; }

/// <summary>Run 12 R6 part A (SAF-07, SAF-62, SAF-64, SAF-68; F913, F914): SDS revision label and date received, part use areas, retention acknowledgment before its proposal, review task trigger code and reason, reminder item pack_follow_up.</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261116000129_M129_PpeSdsRetentionColumns")]
public sealed class M129_PpeSdsRetentionColumns : SqlGroupMigration { protected override string Group => "M129"; }

/// <summary>Run 12 R6 part B (SAF-11, SAF-65, SAF-67; F530, F907, F908): record type audit_reads, visibility rule role template code and owner visible, config list code, request converted to an incident.</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261116000130_M130_IncidentsPrivacyFieldReport")]
public sealed class M130_IncidentsPrivacyFieldReport : SqlGroupMigration { protected override string Group => "M130"; }

// Run 13 groups (Pack B Fleet) continue the M2xx series from M211 on the fixed date 20261202 (ruling F1200): each id sorts after the highest
// applied id 20261201000210 (M210), and the 6-digit sequence equals the M number.
/// <summary>Run 13 R1 (FL2, FL3, FL5, FL14, FL26; F1205, F1206): asset_class.pack_config, hold content_version_id and clearance_rule_snapshot (placement stamp), meter.code (write-once, unique per asset), checklist_template.empty_allowed.</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261202000211_M211_FleetFoundationColumns")]
public sealed class M211_FleetFoundationColumns : SqlGroupMigration { protected override string Group => "M211"; }

/// <summary>Run 13 R1 (FL5, F1224): app.asset_disposal_decision, the append-only decision a person records about a disposal blocker (clock, out-of-service episode or order).</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261202000212_M212_AssetDisposalDecision")]
public sealed class M212_AssetDisposalDecision : SqlGroupMigration { protected override string Group => "M212"; }

/// <summary>Run 13 R2 (F1217, FLT-56-AC4): app.pack_site_setting, a protected pack setting of an organization or a site from a date (draft, approved by a second administrator, superseded or withdrawn; frozen once not a draft).</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261202000213_M213_PackSiteSetting")]
public sealed class M213_PackSiteSetting : SqlGroupMigration { protected override string Group => "M213"; }

/// <summary>Run 13 R2 (F1220, F1223): platform.notification_type audience_role and template_key (the pack notification_types keys).</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261202000214_M214_NotificationAudience")]
public sealed class M214_NotificationAudience : SqlGroupMigration { protected override string Group => "M214"; }

/// <summary>Run 13 R2 (FL9, F1212): app.pack_record occurred_at, late_entry and late_reason (written at insert, immutable) and the index by creator and occurrence.</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261202000215_M215_PackRecordOccurrence")]
public sealed class M215_PackRecordOccurrence : SqlGroupMigration { protected override string Group => "M215"; }

/// <summary>Run 13 R2 (FL10, FL11, FL13; F1218): certification linked_work_order_id and the reason relaxed to repair_unnecessary only, request status converted_to_record (frozen), record_signature entry_id (the signature of a pack record entry).</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261202000216_M216_CertificationDvir")]
public sealed class M216_CertificationDvir : SqlGroupMigration { protected override string Group => "M216"; }

/// <summary>Run 13 R3 (FL6, FL36; F1203, F1223): rules.retention_anchor_stamp, one anchor stamp per record and clock slot (anchor date only moves later); rules.retention_policy clock_slot (1 or 2) and applies_to_class_code, the version key per slot and class.</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261202000217_M217_RetentionAnchorStamp")]
public sealed class M217_RetentionAnchorStamp : SqlGroupMigration { protected override string Group => "M217"; }

/// <summary>Run 13 R3 (FL7, FL15, FL16, FL26; F1205, F1214): pm_target pack_flag targets (pack_flag_code), pm_schedule completion_sources, custom field type requirement default_value and asset_class_code, custom field definition pack_item_code, derived_validity earliest_component_plus_months, work_order_clock content_version_id.</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261202000218_M218_FleetMaintenanceColumns")]
public sealed class M218_FleetMaintenanceColumns : SqlGroupMigration { protected override string Group => "M218"; }

/// <summary>Run 13 R4 (FL6, FL20, FL21; F1224): qualification_type basis_schema and ends_on_deactivation, pack_record_link kind qualification, asset_status_event source official_order (its work order optional).</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261202000219_M219_FleetQualificationOrderColumns")]
public sealed class M219_FleetQualificationOrderColumns : SqlGroupMigration { protected override string Group => "M219"; }

/// <summary>Run 13 R4 (FL21, FL22; F1215; section 1 removed by Developer ruling F1283): packet_required_item kinds latest_passing, count and flag (vehicle cover), background_job_record packet_include_tamper_check.</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261202000220_M220_FleetRoadsidePacketColumns")]
public sealed class M220_FleetRoadsidePacketColumns : SqlGroupMigration { protected override string Group => "M220"; }

/// <summary>Run 13 R5 (FLT-60; FL24): pack_record offline_unverified (the server's offline verdict) and client_hold_as_of (the device's hold check instant).</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261202000221_M221_FleetOfflineFlagColumns")]
public sealed class M221_FleetOfflineFlagColumns : SqlGroupMigration { protected override string Group => "M221"; }

/// <summary>Run 13 Gate 4 (CS13-19): the M221 offline verdict columns are write-once (tg_immutable, WW003).</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261202000222_M222_FleetOfflineFlagImmutable")]
public sealed class M222_FleetOfflineFlagImmutable : SqlGroupMigration { protected override string Group => "M222"; }

/// <summary>Run 14 R1 (RR26, RR27, RC4; F1337): permission action CHECK widened with accept_history (refrigerant.accept_history, template-only).</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261202000223_M223_RefrigerantPermissionVerb")]
public sealed class M223_RefrigerantPermissionVerb : SqlGroupMigration { protected override string Group => "M223"; }

/// <summary>Run 14 R1 (RR1, F1351): asset_class pack_id (the pack that provisioned the class, FK platform.pack).</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261202000224_M224_RefrigerantAssetClassPackId")]
public sealed class M224_RefrigerantAssetClassPackId : SqlGroupMigration { protected override string Group => "M224"; }

/// <summary>Run 14 R1 (RR14, RC6; F1302): work_order_clock provisional flag, state, decision columns, the provisional guard (WW003) and the daily list index.</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261202000225_M225_RefrigerantProvisionalClock")]
public sealed class M225_RefrigerantProvisionalClock : SqlGroupMigration { protected override string Group => "M225"; }

/// <summary>Run 14 R1 (RR5, RR28, RC10; F1317, F1322): the pack-own append-only refrigerant_transaction table with the performer stamp columns.</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261202000226_M226_RefrigerantTransaction")]
public sealed class M226_RefrigerantTransaction : SqlGroupMigration { protected override string Group => "M226"; }

/// <summary>Run 14 R2 (REF-11, REF-12, REF-14; RC10, F1322): refrigerant_transaction reason, service event, cylinder (plain), contractor company columns, CHECKs, the reversal-cylinder trigger and the contractor index.</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261202000227_M227_RefrigerantTransactionServiceColumns")]
public sealed class M227_RefrigerantTransactionServiceColumns : SqlGroupMigration { protected override string Group => "M227"; }

/// <summary>Run 14 R2 (REF-11; F1322, F1348): the append-only refrigerant_transaction_addendum (contractor documentation and notes).</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261202000228_M228_RefrigerantTransactionAddendum")]
public sealed class M228_RefrigerantTransactionAddendum : SqlGroupMigration { protected override string Group => "M228"; }

/// <summary>Run 14 R2 (REF-15; F1348): the refrigerant_cylinder register (column-level UPDATE, row version, immutable keys, never deleted).</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261202000229_M229_RefrigerantCylinder")]
public sealed class M229_RefrigerantCylinder : SqlGroupMigration { protected override string Group => "M229"; }

/// <summary>Run 14 R2 (REF-15, REF-16; RC10, F1317, F1348): the append-only refrigerant_cylinder_event with the performer stamp columns.</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261202000230_M230_RefrigerantCylinderEvent")]
public sealed class M230_RefrigerantCylinderEvent : SqlGroupMigration { protected override string Group => "M230"; }

/// <summary>Run 14 R2 (REF-15, REF-16): the transaction cylinder FK and the cylinder event recovery transaction FK, with their indexes.</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261202000231_M231_RefrigerantTransactionCylinderLink")]
public sealed class M231_RefrigerantTransactionCylinderLink : SqlGroupMigration { protected override string Group => "M231"; }

/// <summary>Run 14 R3 (REF-29, REF-33, REF-34; RR12, F1332, F1335): clock_template_version pause and resume filters, variant_length, cap_months, length_anchor; the capped CHECK relaxed to one cap in days or months.</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261202000232_M232_ClockTemplateVersionR3Glue")]
public sealed class M232_ClockTemplateVersionR3Glue : SqlGroupMigration { protected override string Group => "M232"; }

/// <summary>Run 14 R3 (REF-26; RR10, F1328): the append-only calc_selftest_run.</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261202000233_M233_CalcSelftestRun")]
public sealed class M233_CalcSelftestRun : SqlGroupMigration { protected override string Group => "M233"; }

/// <summary>Run 14 R3 (REF-24; F1323, F1326, F1352): the append-only refrigerant_restatement supersession pairs.</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261202000234_M234_RefrigerantRestatement")]
public sealed class M234_RefrigerantRestatement : SqlGroupMigration { protected override string Group => "M234"; }

/// <summary>Run 14 R4 (REF-38; RR11): pack_record.source_ref, write-once, unique per organization and record type among keyed rows. M235 is left to the parallel review fix.</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261202000236_M236_PackRecordSourceRef")]
public sealed class M236_PackRecordSourceRef : SqlGroupMigration { protected override string Group => "M236"; }

/// <summary>Run 14 R4 (REF-36, REF-39, REF-40, REF-46; RR12, RC14): work_order_clock variant, late_discovered, closed_reason_kind, start_record_review_since and their guard.</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261202000237_M237_WorkOrderClockR4Glue")]
public sealed class M237_WorkOrderClockR4Glue : SqlGroupMigration { protected override string Group => "M237"; }

/// <summary>Run 14 R4 (REF-40, REF-46): clock_template_version.variant_cap_days.</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261202000238_M238_ClockTemplateVersionVariantCap")]
public sealed class M238_ClockTemplateVersionVariantCap : SqlGroupMigration { protected override string Group => "M238"; }

/// <summary>Run 14 R4 (REF-46; RR16): work_order_clock_extension status recorded (no approver), source record, submission date, request clock and cap.</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261202000239_M239_ClockExtensionRecorded")]
public sealed class M239_ClockExtensionRecorded : SqlGroupMigration { protected override string Group => "M239"; }

/// <summary>Run 14 R4 (REF-36, REF-40, REF-46; RC14): work_order_clock_correction kind, cause (idempotent apply) and both variant and second-input values; corrected_by stays NOT NULL (a person's act, RC14).</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261202000240_M240_ClockCorrectionKinds")]
public sealed class M240_ClockCorrectionKinds : SqlGroupMigration { protected override string Group => "M240"; }

/// <summary>Run 14 R4 (REF-41; RR15): pack_code and pack_item_code on work_order_type_setting and work_order_template, unique and write-once.</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261202000241_M241_WorkOrderPackItemCodes")]
public sealed class M241_WorkOrderPackItemCodes : SqlGroupMigration { protected override string Group => "M241"; }

/// <summary>Run 14 R4 (REF-38-AC4): platform.latest_restore_at(timestamptz), the SECURITY DEFINER read of the latest restore date of the current organization or installation after an instant; no table grant to ww_app.</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261202000242_M242_RestoreDateRead")]
public sealed class M242_RestoreDateRead : SqlGroupMigration { protected override string Group => "M242"; }

/// <summary>Run 14 R5 (REF-58; RR22): asset_disposal_decision blocker kind pm_cycle, decision kept_open (retire only), for_action (retire or dispose, default dispose) and the blocker key per action.</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261202000243_M243_AssetDisposalDecisionRetire")]
public sealed class M243_AssetDisposalDecisionRetire : SqlGroupMigration { protected override string Group => "M243"; }

/// <summary>Run 14 R5 (REF-53, REF-58; RR12, RR22): ix_review_task_subject, review tasks by subject in any state (the widened regulated-clock guard and the clocks panels).</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261202000244_M244_ReviewTaskSubjectIndex")]
public sealed class M244_ReviewTaskSubjectIndex : SqlGroupMigration { protected override string Group => "M244"; }

/// <summary>Run 14 R5 (REF-48; RR27, RC4, F1337): platform.permission action CHECK widened with the verb word release_schedule (template-only).</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261202000245_M245_RefrigerantReleaseScheduleVerb")]
public sealed class M245_RefrigerantReleaseScheduleVerb : SqlGroupMigration { protected override string Group => "M245"; }

/// <summary>Run 14 R6 (REF-59; RR23): qualification_status_check widened with suspended (relaxing) and the status transition backstop (revoked terminal, suspended from valid, to valid or revoked).</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261202000246_M246_QualificationStatusSuspended")]
public sealed class M246_QualificationStatusSuspended : SqlGroupMigration { protected override string Group => "M246"; }

/// <summary>Run 14 R6 (REF-59; RR23, Q-R6-5): qualification_type.person_only (default false), never cleared once set.</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261202000247_M247_QualificationTypePersonOnly")]
public sealed class M247_QualificationTypePersonOnly : SqlGroupMigration { protected override string Group => "M247"; }

/// <summary>Run 14 R6 (REF-59, REF-60; RR23): app.qualification_status_history, append-only, the as-at read of the performer stamp.</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261202000248_M248_QualificationStatusHistory")]
public sealed class M248_QualificationStatusHistory : SqlGroupMigration { protected override string Group => "M248"; }

/// <summary>Run 14 R6 (REF-59; Q-R6-3): data only, idempotent: the reconstructed (not observed) backfilled history rows of every existing qualification.</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261202000249_M249_QualificationStatusHistoryBackfill")]
public sealed class M249_QualificationStatusHistoryBackfill : SqlGroupMigration { protected override string Group => "M249"; }

/// <summary>Run 14 R6 (REF-61, REF-62; RR23): qualification_requirement.any_of_group (immutable), the any-of requirement group of the gate.</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261202000250_M250_QualificationRequirementAnyOfGroup")]
public sealed class M250_QualificationRequirementAnyOfGroup : SqlGroupMigration { protected override string Group => "M250"; }

/// <summary>Run 14 R7 (REF-73; RR27, RC4, F1465): platform.permission action CHECK widened with the verb words decide_start and approve_migration (template-only).</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261202000251_M251_RefrigerantDecisionVerbs")]
public sealed class M251_RefrigerantDecisionVerbs : SqlGroupMigration { protected override string Group => "M251"; }

/// <summary>Run 14 R7 (FX14-5, K12, F505): qualification_requirement.pack_provisioned (backfilled from the provisioned audit rows, immutable).</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261202000252_M252_QualificationRequirementPackProvisioned")]
public sealed class M252_QualificationRequirementPackProvisioned : SqlGroupMigration { protected override string Group => "M252"; }

/// <summary>Run 14 R7 Gate 4 (CO-R7-15 AC8): platform.latest_restore_at (M242, SECURITY DEFINER) search_path ends with pg_temp.</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261202000253_M253_RestoreDateReadSearchPath")]
public sealed class M253_RestoreDateReadSearchPath : SqlGroupMigration { protected override string Group => "M253"; }

/// <summary>Run 14 R7 (REF-69; RR26, F1468): app.imported_history_row (staged imported refrigerant history, person-decided once) and the refrigerant_history import kind (relaxing).</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261202000255_M255_RefrigerantImportedHistory")]
public sealed class M255_RefrigerantImportedHistory : SqlGroupMigration { protected override string Group => "M255"; }

/// <summary>Run 14 R7 (REF-69; F1472): calc_recompute_request.trigger_run_id nullable (relaxing) and its source (an accepted imported history row) for the recompute job.</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261202000256_M256_CalcRecomputeImportedSource")]
public sealed class M256_CalcRecomputeImportedSource : SqlGroupMigration { protected override string Group => "M256"; }

/// <summary>Run 13b R2 (HCF-20, HCF-21): clock_template_version.breach_strict and the warn lead, recipient and escalation recipient setting keys; escalation_hours admits 0 (relaxing).</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261202000257_M257_ClockTemplateStrictAndSettingKeys")]
public sealed class M257_ClockTemplateStrictAndSettingKeys : SqlGroupMigration { protected override string Group => "M257"; }

/// <summary>Run 13b R2 (HCF-24): signature_slot_rule excluded_sets gains repairer (relaxing).</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261202000258_M258_SignatureRepairerSet")]
public sealed class M258_SignatureRepairerSet : SqlGroupMigration { protected override string Group => "M258"; }

/// <summary>Run 13b R2 (HCF-23): record_timed_entry.area (nullable, written at insert).</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261202000259_M259_TimedEntryArea")]
public sealed class M259_TimedEntryArea : SqlGroupMigration { protected override string Group => "M259"; }

/// <summary>Run 13b R2 (HCF-21, HCF-26): pack_site_setting.value also accepts a JSON array (a list setting); relaxing only.</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261202000260_M260_PackSettingListValue")]
public sealed class M260_PackSettingListValue : SqlGroupMigration { protected override string Group => "M260"; }

/// <summary>Run 13b R3 (HCF-44, SA-10): checklist_template_step.note_required_on_range (a number step only), frozen with its version.</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261202000261_M261_ChecklistStepNoteRequiredOnRange")]
public sealed class M261_ChecklistStepNoteRequiredOnRange : SqlGroupMigration { protected override string Group => "M261"; }

/// <summary>Run 13b R3 (HCF-46): request_category sets_safety_flag, urgency_floor and pack_item_code (unique per organization when set).</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261202000262_M262_RequestCategoryLifeSafety")]
public sealed class M262_RequestCategoryLifeSafety : SqlGroupMigration { protected override string Group => "M262"; }

/// <summary>Run 13b R4 (HCF-40, F1516): background_job_record.progress (a JSON object when set), written by the job while it builds.</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261202000263_M263_BackgroundJobProgress")]
public sealed class M263_BackgroundJobProgress : SqlGroupMigration { protected override string Group => "M263"; }

/// <summary>Run 15 R1 (REC-02, REC-05, REC-08; F1600): record_signature content_version_id and meaning_label, signature content_version_id (nullable, written at insert; the frozen triggers refuse any update).</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261202000264_M264_SignatureContentVersionAndLabel")]
public sealed class M264_SignatureContentVersionAndLabel : SqlGroupMigration { protected override string Group => "M264"; }

/// <summary>Run 15 R1 (REC-12, PD17; F1600): app.signature_verification_run (append-only; one row per bulk signature verify).</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261202000265_M265_SignatureVerificationRun")]
public sealed class M265_SignatureVerificationRun : SqlGroupMigration { protected override string Group => "M265"; }

/// <summary>Run 15 R2 (REC-20, REC-32; F1602 merge of R2 3.1 and R3 3.1): app.credential_reset_request (mutable; status moves once from pending).</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261202000266_M266_CredentialResetRequest")]
public sealed class M266_CredentialResetRequest : SqlGroupMigration { protected override string Group => "M266"; }

/// <summary>Run 15 R2 (REC-20, PD12): the two-person CHECK of app.credential_reset_request keeps the floor for signer targets and lets the requester apply a non-signer's request.</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261202000267_M267_CredentialResetNonSignerApply")]
public sealed class M267_CredentialResetNonSignerApply : SqlGroupMigration { protected override string Group => "M267"; }

/// <summary>Run 15 R3 (REC-33, REC-32, PD12; F1600): app.signing_lock (signing disabled after N failed attempts; inserted open, cleared once by an applied signing_unlock request, then frozen) and the FK app.credential_reset_request.signing_lock_id deferred by M266.</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261202000268_M268_SigningLock")]
public sealed class M268_SigningLock : SqlGroupMigration { protected override string Group => "M268"; }

/// <summary>Run 15 R3 (REC-34, PD12; F1600): app.credential_check (periodic authenticator check; one row per person, kind and due date; pending moves once).</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261202000269_M269_CredentialCheck")]
public sealed class M269_CredentialCheck : SqlGroupMigration { protected override string Group => "M269"; }

/// <summary>Run 15 R4 (REC-48, PD19; F1600, F1614): app.policy_acknowledgment (append-only; one acknowledgment per person and approved policy revision; DB-clock acknowledged_at; a person acknowledges only for themself).</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261202000270_M270_PolicyAcknowledgment")]
public sealed class M270_PolicyAcknowledgment : SqlGroupMigration { protected override string Group => "M270"; }

/// <summary>Run 15 R4 (REC-50, RC11; F1600): app.record_signature gains pack_record_addendum_id (subject kind pack_record_addendum; one signature per addendum, signed by its author); the table stays append-only.</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261202000271_M271_RecordSignatureAddendumSubject")]
public sealed class M271_RecordSignatureAddendumSubject : SqlGroupMigration { protected override string Group => "M271"; }

/// <summary>Run 15 R5 (FDA-07, FDA-11, RC1, RC3; F1600, F1625): checklist_template_step and work_order_step gain notify_on_skip (default false); the work_order_step immutable-keys trigger is re-created with the full M128 list plus notify_on_skip.</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261202000272_M272_ChecklistStepNotifyOnSkip")]
public sealed class M272_ChecklistStepNotifyOnSkip : SqlGroupMigration { protected override string Group => "M272"; }

/// <summary>Run 15 R5 (FDA-10; F1600): part_flag_check gains notice_type_code and pack_item_code (nullable) and a partial unique index on (org_id, pack_code, pack_item_code).</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261202000273_M273_PartFlagCheckPackItemNotice")]
public sealed class M273_PartFlagCheckPackItemNotice : SqlGroupMigration { protected override string Group => "M273"; }

/// <summary>Run 15 R5 (F1609, SA23; F1600): platform.permission action CHECK widened with the verb word reclassify (food.reclassify); the full M251 list restated plus one.</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261202000274_M274_FoodReclassifyVerb")]
public sealed class M274_FoodReclassifyVerb : SqlGroupMigration { protected override string Group => "M274"; }

/// <summary>Run 15 R6 (FDA-25, FDA-26, FDA-28; PD26; F1600, SA27, SA32): calibration_record gains record_kind, occurred_at, late_entry/late_reason, procedure revision/text, standard asset and certificate expiry, environment, adjustment_made, correction_reason, source_work_order_id, pm_cycle_id (once from null, unique) and the applied profile; the seal keeps pm_cycle_id; immutable keys plus four.</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261202000275_M275_CalibrationRecordExtension")]
public sealed class M275_CalibrationRecordExtension : SqlGroupMigration { protected override string Group => "M275"; }

/// <summary>Run 15 R6 (FDA-26, FDA-27; PD26; F1600): calibration_point gains tolerance_mode, tolerance_input, span_value, the exact found/left limits and the found/left calc_run ids; the M065 flag checks restated for null-mode rows; mode rows are checked against the limit definition and the exact comparison.</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261202000276_M276_CalibrationPointToleranceRuns")]
public sealed class M276_CalibrationPointToleranceRuns : SqlGroupMigration { protected override string Group => "M276"; }

/// <summary>Run 15 R6 (FDA-28; PD26; F1600): asset_status_event source calibration (the live list restated in full plus one), a calibration episode needs no order, and reason_key (out_of_calibration, at_vendor; key pattern, out-of-service rows only, immutable).</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261202000277_M277_StatusEventCalibrationSource")]
public sealed class M277_StatusEventCalibrationSource : SqlGroupMigration { protected override string Group => "M277"; }

/// <summary>Run 15 R6 (FDA-25; PD26, R6-RC3; F1600): pm_schedule.completes_calibration_kind (calibration | accuracy_check, null = completes as today) with a partial index.</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261202000278_M278_PmScheduleCompletesCalibrationKind")]
public sealed class M278_PmScheduleCompletesCalibrationKind : SqlGroupMigration { protected override string Group => "M278"; }

/// <summary>Run 15 R7 (FDA-39, FDA-41; R7-RC11; F1600): pack_record_link link kind CHECK restated from the live list (M219) plus calibration_record and work_order_step.</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261202000279_M279_PackRecordLinkCalibrationStep")]
public sealed class M279_PackRecordLinkCalibrationStep : SqlGroupMigration { protected override string Group => "M279"; }

/// <summary>Run 15 R7 (FDA-36; PD27; F1600): review_task_template.subject_kinds and review_task.subject_kind CHECKs restated in full plus calibration_record.</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261202000280_M280_ReviewSubjectCalibrationRecord")]
public sealed class M280_ReviewSubjectCalibrationRecord : SqlGroupMigration { protected override string Group => "M280"; }

/// <summary>Run 15 R7 (FDA-32, FDA-36; R7-RC13, R7-RC15; F1600, SA32): review_task_template.complete_by_record (default false); calibration_record gains the vendor certificate_date and certificate_expiry (nullable, expiry not before date; sealed at approval by the unchanged M275 seal body).</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261202000281_M281_ReviewCompleteByRecordVendorCertificate")]
public sealed class M281_ReviewCompleteByRecordVendorCertificate : SqlGroupMigration { protected override string Group => "M281"; }

/// <summary>Run 15 R7 triage (QA, F1704): audit.ensure_partitions skips (WARNING) a month whose rows already sit in audit_event_default instead of failing the whole call with 23514; audit rows are never moved or deleted.</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261202000282_M282_AuditPartitionDefaultRowsSkip")]
public sealed class M282_AuditPartitionDefaultRowsSkip : SqlGroupMigration { protected override string Group => "M282"; }

/// <summary>Run 15 R8 (FDA-53; PD29, PD31; F1600): platform.import_template_target_kind_check restated in full (the M255 list) plus food_outside_records (relaxing); no new table, no data change.</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261202000283_M283_ImportTemplateFoodOutsideRecords")]
public sealed class M283_ImportTemplateFoodOutsideRecords : SqlGroupMigration { protected override string Group => "M283"; }

/// <summary>Run 16 R1 (INV-14; RE1-RE4; F1800/F1801): part_cost FIFO bookkeeping columns (fifo_cutover_id, next_layer_seq, uncovered_qty, last_layer_unit_cost_usd) and stock_transaction.costing_method (average | fifo, null = average).</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261204000284_M284_PartCostFifoColumns")]
public sealed class M284_PartCostFifoColumns : SqlGroupMigration { protected override string Group => "M284"; }

/// <summary>Run 16 R1 (INV-14; RE1-RE4; F1800/F1801): append-only app.costing_cutover (method in force = latest row, effective_at on the DB clock, one per approved draft) and the part_cost.fifo_cutover_id FK.</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261204000285_M285_CostingCutover")]
public sealed class M285_CostingCutover : SqlGroupMigration { protected override string Group => "M285"; }

/// <summary>Run 16 R1 (INV-14a; RE1-RE4; F1800/F1801): app.part_cost_layer (FIFO layers per part; only remaining_qty and state move, WW001; never deleted).</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261204000286_M286_PartCostLayer")]
public sealed class M286_PartCostLayer : SqlGroupMigration { protected override string Group => "M286"; }

/// <summary>Run 16 R1 (INV-14a; RE1-RE4; F1800/F1801): append-only app.part_cost_layer_consumption (split of a ledger row over layers; null layer = uncovered shortfall).</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261204000287_M287_PartCostLayerConsumption")]
public sealed class M287_PartCostLayerConsumption : SqlGroupMigration { protected override string Group => "M287"; }

/// <summary>Run 16 R1 (INV-14c; RE1-RE4; F1800/F1801): view app.part_valuation (security_invoker; method, open layer quantities and value, next issue cost, valuation cost computed from the layer rows).</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261204000288_M288_PartValuationView")]
public sealed class M288_PartValuationView : SqlGroupMigration { protected override string Group => "M288"; }

/// <summary>Run 16 R2 (INV-25, INV-25a, INV-25c; RE5, RE6; F1800 numbering, F1811): app.vendor_invoice (recorded against a PO, vendor equals the PO's vendor by trigger, number unique per vendor among recorded, never edited: only the void once and the document once, created_at and voided_at on the DB clock; never deleted).</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261204000289_M289_VendorInvoice")]
public sealed class M289_VendorInvoice : SqlGroupMigration { protected override string Group => "M289"; }

/// <summary>Run 16 R2 (INV-25; RE6; F1800 numbering, F1811): app.vendor_invoice_line (immutable; kind goods, freight, tax or other; a PO line must belong to the invoice's PO by trigger; never on a voided invoice).</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261204000290_M290_VendorInvoiceLine")]
public sealed class M290_VendorInvoiceLine : SqlGroupMigration { protected override string Group => "M290"; }

/// <summary>Run 16 R4 (FX16-26, RS-R16-26; FX16-27, RS-R16-27): ck_credential_reset_request_unlock_signer NOT VALID (a signing unlock is always about a signer, 23514) and app.tg_policy_acknowledgment_stamp() replaced to refuse a null session (WW001 ck_policy_acknowledgment_session); M267 and M270 not edited.</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261204000291_M291_CredentialRequestAndPolicyAckGuards")]
public sealed class M291_CredentialRequestAndPolicyAckGuards : SqlGroupMigration { protected override string Group => "M291"; }

/// <summary>Run 16 review fix (OR2, calculation integrity): app.part_valuation replaced (CREATE OR REPLACE VIEW, same columns): under an active FIFO cut-over valuation_unit_cost_usd divides the exact priced open value by the WHOLE open quantity (unpriced open layers count and carry no value), so on hand x unit cost is the priced open value; else the average as before. M288 not edited.</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261204000292_M292_PartValuationOpenQtyDivisor")]
public sealed class M292_PartValuationOpenQtyDivisor : SqlGroupMigration { protected override string Group => "M292"; }

/// <summary>Run 17 R2 (FX17-20, F1704 follow-on; F1912): audit.ensure_partitions replaced (CREATE OR REPLACE, relaxing) to skip a month an existing partition already covers (a range attached by AuditDefaultRepartition); M005 and M282 not edited.</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261206000293_M293_AuditPartitionCoveredMonthSkip")]
public sealed class M293_AuditPartitionCoveredMonthSkip : SqlGroupMigration { protected override string Group => "M293"; }

/// <summary>Run 18 R1 (E1c FX18-2; F1955 amended by F1974, RS secrets): app.intake_link_qr_once, the link token of a link just created or rotated, sealed with the key ring for 10 minutes (DB clock) and taken once by any API copy; app.intake_link is not altered.</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261208000294_M294_IntakeLinkQrOnce")]
public sealed class M294_IntakeLinkQrOnce : SqlGroupMigration { protected override string Group => "M294"; }

/// <summary>Run 18 Gate 4 review fix O3 (F2024, RS identity): app.sync_quarantine_rate, one counter row per mobile device for the quarantine intake's per-minute limit, shared by every API copy.</summary>
[DbContext(typeof(MigrationDbContext))]
[Migration("20261209000295_M295_SyncQuarantineRate")]
public sealed class M295_SyncQuarantineRate : SqlGroupMigration { protected override string Group => "M295"; }
