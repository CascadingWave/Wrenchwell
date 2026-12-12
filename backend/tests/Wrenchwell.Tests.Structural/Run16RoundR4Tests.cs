using System.Reflection;
using System.Text.RegularExpressions;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 16 R4 (carried fixes group 2, FX16-11 to FX16-27; spec FunctionalSpec_Wrenchwell_Run16_R4_CarriedFixes2_v1 section 11), the structural
/// cases of the round in ONE class (run.ps1 shard check: Run16RoundR4). Each case reads comment-stripped source text or reflects over the built
/// assemblies; members the round adds are found BY NAME so the project compiles before the round exists. Red first unless marked "pin".
/// S1  FX16-12 the audit packet counts distinct entity ids in SQL (no materialised id list) and labels record_unreadable.
/// S2  FX16-13 SignInService.VerifyTotpFactorAsync : Task&lt;Guid?&gt;; VerifyTotpAsync delegates; the check no longer picks the oldest factor.
/// S3  FX16-14 migrate and partitions print the warning lines; InstallSelfChecksR3 has audit_partitions (never fail).
/// S4  FX16-15 the attribute filter reads the site business date (R5Reads.LocalDateAsync), not the UTC date.
/// S5  FX16-16 every work_orders.sign route outside POST /signatures declares SigningRouteKind; Pipeline uses SigningRefusalEvents.For;
///     the mapping's event names are in the catalog and the records.signature.refused row names the permit slot.
/// S6  FX16-17 visibility (404) and verb (403) before PersonGuardAsync on SetInstrument, Record and Edit (amends Run 15 R8 "guard first").
/// S7  FX16-20 both signing catch filters exclude already_approved and record_locked.
/// S8  FX16-22/23 FoodInstrumentPacket injects IRecordVisibility, filters by the requester's hidden types, readings by w.site_id.
/// S9  FX16-24 the acknowledgment service and the gate read HiddenTypeValueIdsAsync; the restricted sentence exists.
/// S10 FX16-25 the pack_record draft source checks hidden types and pack_records.view.
/// S11 FX16-26 ApplyAsync calls EnsureTwoPersonFloorAsync first; the guard re-derives with SigningHolders.IsSignerAsync and uses the single
///     parameter (SA-R16-17), not the row field.
/// S12 FX16-26/27 M291 is registered and carries the NOT VALID CHECK and the null-session refusal; the data dictionary lists the constraint.
/// S13 FX16-27 (pin) app.policy_acknowledgment has one writer (Run15R4Records.cs).
/// S14 catalog rows: identity.credentialreset.refused lists second_administrator_required; identity.credentialcheck.passed says "matched".
/// </summary>
public sealed class Run16RoundR4Tests
{
    private static string Src => Path.Combine(RepoPaths.Backend, "src");

    private static string RepoRoot => Path.GetDirectoryName(RepoPaths.Backend)!;

    private static readonly string[] Excluded = ["bin", "obj", "node_modules"];

    private static string StripComments(string cs) => Regex.Replace(cs, @"//[^\n]*|/\*.*?\*/", m => new string('\n', m.Value.Count(ch => ch == '\n')), RegexOptions.Singleline);

    private static string ReadOrFail(string path)
    {
        Assert.True(File.Exists(path), $"{Path.GetFileName(path)} exists ({path})");
        return File.ReadAllText(path);
    }

    private static string Rel(string path) => Path.GetRelativePath(Src, path).Replace('\\', '/');

    private static readonly Lazy<List<(string File, string Code)>> SourceFiles = new(() =>
        [.. Directory.GetFiles(Src, "*.cs", SearchOption.AllDirectories)
            .Where(f => !Path.GetRelativePath(Src, f).Split(Path.DirectorySeparatorChar).Any(Excluded.Contains))
            .Select(f => (f, StripComments(File.ReadAllText(f))))]);

    private static string SourceOf(string relative)
    {
        var hit = SourceFiles.Value.FirstOrDefault(f => Rel(f.File) == relative);
        Assert.True(hit.File is not null, $"{relative} exists");
        return hit.Code;
    }

    /// <summary>The text of <paramref name="code"/> from <paramref name="startMarker"/> up to <paramref name="endMarker"/> (or the end).</summary>
    private static string Between(string code, string startMarker, string? endMarker)
    {
        var start = code.IndexOf(startMarker, StringComparison.Ordinal);
        Assert.True(start >= 0, $"'{startMarker}' is found");
        var end = endMarker is null ? -1 : code.IndexOf(endMarker, start + startMarker.Length, StringComparison.Ordinal);
        return code[start..(end < 0 ? code.Length : end)];
    }

    private static string[] Catalog() => ReadOrFail(Path.Combine(RepoRoot, "docs", "audit", "event-catalog.md")).Split('\n');

    // ============================================================================ S1 FX16-12

    [Fact] // S1 FX16-12 (red first): AuditPacketAsync never reads the range's entity ids into memory; three SQL distinct counts; record_unreadable is a label it can give
    public void S1_FX16_12_GivenAuditPacket_WhenRead_ThenCountsInSqlAndUnreadableLabel()
    {
        var body = Between(SourceOf("Wrenchwell.Modules.Exports/ExportService.cs"), "private async Task<Guid> AuditPacketAsync(", "private async Task<Guid> QueueTenantFullAsync(");
        Assert.DoesNotMatch(@"\.Select\(\s*\w+\s*=>\s*\w+\.EntityId\s*\)\s*\.Distinct\(\)\s*\.ToListAsync\(", body);
        Assert.True(Regex.Matches(body, @"\.Distinct\(\)\s*\.CountAsync\(").Count >= 3, "three SQL counts of distinct entity ids (base, afterHidden, final)");
        Assert.Contains("CopyCompleteness.RecordUnreadable", body, StringComparison.Ordinal);
    }

    // ============================================================================ S2 FX16-13

    [Fact] // S2 FX16-13 (red first): SignInService.VerifyTotpFactorAsync(Guid, string, CancellationToken) : Task<Guid?>; VerifyTotpAsync uses it (one implementation); CompleteAsync uses it and no longer orders by EnrolledAt
    public void S2_FX16_13_GivenSignIn_WhenReflected_ThenMatchedFactorReturned()
    {
        var t = typeof(Wrenchwell.Modules.Identity.SignInService);
        var m = t.GetMethod("VerifyTotpFactorAsync", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance, [typeof(Guid), typeof(string), typeof(CancellationToken)]);
        Assert.True(m is not null && m.ReturnType == typeof(Task<Guid?>), "SignInService.VerifyTotpFactorAsync(Guid, string, CancellationToken) : Task<Guid?>");
        var sign = SourceOf("Wrenchwell.Modules.Identity/SignInService.cs");
        var verify = Regex.Match(sign, @"Task<bool>\s+VerifyTotpAsync\s*\((?:(?!\n    [a-z]).)*", RegexOptions.Singleline);
        Assert.True(verify.Success, "VerifyTotpAsync is found");
        Assert.Contains("VerifyTotpFactorAsync(", verify.Value, StringComparison.Ordinal);
        var check = SourceOf("Wrenchwell.Modules.Identity/Run15R3Identity.cs");
        Assert.Contains("VerifyTotpFactorAsync(", check, StringComparison.Ordinal);
        Assert.DoesNotContain(".OrderBy(f => f.EnrolledAt)", check, StringComparison.Ordinal);
    }

    // ============================================================================ S3 FX16-14

    [Fact] // S3 FX16-14 (red first): migrate and partitions print WarningLines(); the self-check has audit_partitions and never fails it
    public void S3_FX16_14_GivenToolsAndSelfChecks_WhenRead_ThenPartitionSurfacesPresent()
    {
        var program = SourceOf("Wrenchwell.Tools/Program.cs");
        foreach (var label in new[] { "case \"migrate\":", "case \"partitions\":" })
        {
            var at = program.IndexOf(label, StringComparison.Ordinal);
            Assert.True(at >= 0, label);
            var next = program.IndexOf("case \"", at + label.Length, StringComparison.Ordinal);
            Assert.Contains("WarningLines()", program[at..(next < 0 ? program.Length : next)], StringComparison.Ordinal);
        }

        var checks = SourceOf("Wrenchwell.Modules.Operations/InstallSelfChecksR3.cs");
        Assert.Contains("\"audit_partitions\"", checks, StringComparison.Ordinal);
        Assert.DoesNotMatch(@"Check\(\s*""audit_partitions""\s*,\s*""fail""", checks);
    }

    // ============================================================================ S4 FX16-15

    [Fact] // S4 FX16-15 (red first): AttributeMatchesAsync takes the site business date through LocalDateAsync and no UTC "today"
    public void S4_FX16_15_GivenAttributeFilter_WhenRead_ThenSiteBusinessDate()
    {
        var body = Between(SourceOf("Wrenchwell.Modules.Assets/AssetQueryService.cs"), "AttributeMatchesAsync(string attr", "BrowseAsync");
        Assert.DoesNotContain("DateOnly.FromDateTime(clock.UtcNow", body, StringComparison.Ordinal);
        Assert.Contains("LocalDateAsync(", body, StringComparison.Ordinal);
    }

    // ============================================================================ S5 FX16-16

    [Fact] // S5 FX16-16 (red first): every .Requires(Areas.WorkOrders, Actions.Sign) route other than SignatureEndpoints POST /signatures declares a SigningRouteKind (today PermitsDocumentsHoldsR5Endpoints.cs:68 does not)
    public void S5_FX16_16_GivenWorkOrderSignRoutes_WhenScanned_ThenRecordSlotRoutesDeclareKind()
    {
        var missing = new List<string>();
        var seen = 0;
        foreach (var (file, code) in SourceFiles.Value.Where(f => Rel(f.File).StartsWith("Wrenchwell.Api/", StringComparison.Ordinal)))
        {
            foreach (Match m in Regex.Matches(code, @"\.Requires\(\s*Areas\.WorkOrders\s*,\s*Actions\.Sign\s*\)"))
            {
                seen++;
                var start = code.LastIndexOf(".Map", m.Index, StringComparison.Ordinal);
                var end = code.IndexOf(';', m.Index);
                var stmt = code[Math.Max(0, start)..(end < 0 ? code.Length : end)];
                var route = Regex.Match(stmt, @"\.Map\w+\(\s*""([^""]*)""").Groups[1].Value;
                if (Path.GetFileName(file) == "SignatureEndpoints.cs" && route == "/signatures") continue;
                if (!stmt.Contains("SigningRouteKind.", StringComparison.Ordinal)) missing.Add($"{Path.GetFileName(file)} {route}");
            }
        }

        Assert.True(seen >= 2, "detector control: the work-order sign routes are found");
        Assert.True(missing.Count == 0, "work_orders.sign routes without a SigningRouteKind: " + string.Join(", ", missing));
    }

    [Fact] // S5 FX16-16 (red first): the permission filter's delegate refusal takes its event from the one mapping, not the two-way area test (Pipeline.cs:485)
    public void S5_FX16_16_GivenPipeline_WhenRead_ThenOneMapping()
    {
        var s = SourceOf("Wrenchwell.Api/Infrastructure/Pipeline.cs");
        Assert.Contains("SigningRefusalEvents.For(", s, StringComparison.Ordinal);
        Assert.DoesNotMatch(@"perm\.Area\s*==\s*Areas\.WorkOrders\s*\?", s);
        // Disclosed amendment (Run 16 Gate 4, F1877, W6): the healthcare area takes the Healthcare module's event in the pipeline, not in a core module
        Assert.Matches(@"perm\.Area\s*==\s*Areas\.Healthcare\s*\?\s*[\w.]*HcfR2Events\.SignRefused", s);
    }

    [Fact] // S5 FX16-16 (red first on the row text): the three mapped events are catalogued; the records.signature.refused row names the permit slot delegate refusal
    public void S5_FX16_16_GivenMappingEvents_WhenCatalogRead_ThenListed()
    {
        var catalog = Catalog();
        foreach (var e in new[] { "workorders.signature.refused", "records.signature.refused", "healthcare.impairment.sign_refused" })
            Assert.Contains(catalog, l => l.Contains($"`{e}`", StringComparison.Ordinal));
        var row = catalog.First(l => l.StartsWith("| `records.signature.refused`", StringComparison.Ordinal));
        Assert.Contains("permit slot", row, StringComparison.OrdinalIgnoreCase);
    }

    // ============================================================================ S6 FX16-17

    [Fact] // S6 FX16-17 (red first; RS-R16-17 reverses Run 15 R8 RC2/RC6): on SetInstrumentAsync, RecordAsync and EditAsync the person-only guard comes after visibility (404) and the verb (403) and still before the first write
    public void S6_FX16_17_GivenCalibrationWrites_ThenVisibilityAndVerbBeforePersonGuard()
    {
        var svc = SourceOf("Wrenchwell.Modules.Inventory/CalibrationService.cs");
        static string Body(string text, string name)
        {
            var m = Regex.Match(text, $@"public\s+async\s+Task<\w+>\s+{name}\s*\([\s\S]*?\n    \}}");
            Assert.True(m.Success, name + " is found");
            return m.Value;
        }

        var cases = new (string Method, string[] Before)[]
        {
            ("SetInstrumentAsync", ["Actions.View", "Actions.Edit"]),
            ("RecordAsync", ["InstrumentAsync(", "Actions.Create"]),
            ("EditAsync", ["LockedAsync(", "Actions.Create"]),
        };
        foreach (var (method, before) in cases)
        {
            var body = Body(svc, method);
            var guard = body.IndexOf("PersonGuardAsync(", StringComparison.Ordinal);
            Assert.True(guard >= 0, $"{method} calls PersonGuardAsync");
            foreach (var b in before)
            {
                var at = body.IndexOf(b, StringComparison.Ordinal);
                Assert.True(at >= 0 && at < guard, $"{method}: {b} comes before PersonGuardAsync (visibility 404, then verb 403, then the person-only guard)");
            }

            var save = body.IndexOf("SaveChangesAsync", StringComparison.Ordinal);
            Assert.True(save < 0 || guard < save, $"{method}: the guard still runs before the first write");
        }
    }

    // ============================================================================ S7 FX16-20

    private static string CatchFilter(string code, string what)
    {
        var f = Regex.Match(code, @"catch \(CodedException ex\) when \((?<f>[^\n]*?)\)\s*(\n|\{)");
        Assert.True(f.Success, what);
        return f.Groups["f"].Value;
    }

    [Fact] // S7 FX16-20 (red first; SA-R16-15 adds SignAsync): the procedure revision and the pack record signing catch filters exclude already_approved and record_locked (both still 409)
    public void S7_FX16_20_GivenSigningCatchFilters_WhenRead_ThenNonRefusalsExcluded()
    {
        // Disclosed edit (F1872, OR22): both catch filters now call the one shared predicate SigningRefusalAudit.IsAuditedRefusal; the excluded codes
        // (AlreadyApproved, RecordLocked) are pinned in the predicate instead of in each filter
        var proc = CatchFilter(SourceOf("Wrenchwell.Modules.Retention/ProcedureHeaders.cs"), "the procedure catch filter");
        var sign = CatchFilter(Between(SourceOf("Wrenchwell.Modules.Retention/PackRecordService.cs"), "public async Task<PackSignatureView> SignAsync(", null), "the SignAsync catch filter");
        foreach (var filter in new[] { proc, sign }) Assert.Contains("SigningRefusalAudit.IsAuditedRefusal", filter, StringComparison.Ordinal);
        var predicate = SourceOf("Wrenchwell.Modules.Retention/SigningRefusalAudit.cs");
        Assert.Contains("AlreadyApproved", predicate, StringComparison.Ordinal);
        Assert.Contains("RecordLocked", predicate, StringComparison.Ordinal);
    }

    // ============================================================================ S8 FX16-22, FX16-23

    [Fact] // S8 FX16-22/23 (red first): FoodInstrumentPacket injects IRecordVisibility, asks HiddenTypesForAsync(request.RequesterId ...), and the readings SQL is constrained to w.site_id
    public void S8_FX16_22_23_GivenFoodR8Packet_WhenRead_ThenHiddenTypesAndSiteFilter()
    {
        var s = SourceOf("Wrenchwell.Modules.Food/FoodR8Packet.cs");
        Assert.Matches(@"class\s+FoodInstrumentPacket\s*\([^)]*IRecordVisibility", s);
        Assert.Matches(@"HiddenTypesForAsync\(\s*request\.RequesterId", s);
        Assert.Matches(@"instrument_asset_id\s*=\s*\{0\}[^""]*w\.site_id\s*=|w\.site_id\s*=\s*\{\d\}[^""]*instrument_asset_id", s);
    }

    // ============================================================================ S9 FX16-24

    [Fact] // S9 FX16-24 (red first): the acknowledgment service and the gate read HiddenTypeValueIdsAsync; the restricted sentence of the gate's 409 exists
    public void S9_FX16_24_GivenPolicyAcknowledgment_WhenRead_ThenRestrictedFilter()
    {
        var src = SourceOf("Wrenchwell.Modules.Retention/Run15R4Records.cs");
        Assert.True(Regex.Matches(src, @"HiddenTypeValueIdsAsync\(").Count >= 2, "pending/acknowledge/list and the gate read HiddenTypeValueIdsAsync");
        var all = string.Concat(SourceFiles.Value.Where(f => Rel(f.File).StartsWith("Wrenchwell.Modules.Retention", StringComparison.Ordinal)).Select(f => File.ReadAllText(f.File)));
        Assert.Contains("One of these policies is restricted: ask an administrator to give you access, or to review the restricted-document roles.", all, StringComparison.Ordinal);
    }

    // ============================================================================ S10 FX16-25

    [Fact] // S10 FX16-25 (red first): the pack_record (default:) branch of PackRecordDraftFromService.SourceAsync asks the hidden types and pack_records.view
    public void S10_FX16_25_GivenDraftFromSource_WhenRead_ThenVisibilityChecked()
    {
        var s = SourceOf("Wrenchwell.Modules.Food/FoodActions.cs");
        var i = s.IndexOf("private async Task<Source?> SourceAsync", StringComparison.Ordinal);
        Assert.True(i > 0, "SourceAsync exists");
        var from = s.IndexOf("default:", i, StringComparison.Ordinal);
        var to = s.IndexOf("private static string Trim", from, StringComparison.Ordinal);
        Assert.True(from > 0 && to > from, "the default: branch of SourceAsync is found");
        var body = s[from..to];
        Assert.Contains("HiddenTypesForAsync(", body, StringComparison.Ordinal);
        Assert.Matches(@"Areas\.PackRecords\s*,\s*Actions\.View", body);
    }

    // ============================================================================ S11 FX16-26

    [Fact] // S11 FX16-26 (red first): ApplyAsync calls EnsureTwoPersonFloorAsync before any effect; the guard re-derives with SigningHolders.IsSignerAsync, treats signing_unlock as signer, refuses second_administrator_required and reads the single parameter, not row.SingleAdministrator (SA-R16-17)
    public void S11_FX16_26_GivenApply_WhenRead_ThenTwoPersonFloorFirst()
    {
        var src = SourceOf("Wrenchwell.Modules.Identity/Run15R2Identity.cs");
        var apply = Regex.Match(src, @"private async Task ApplyAsync\((?<p>[^)]*)\)\s*\{(?<b>.*?)\n    \}", RegexOptions.Singleline);
        Assert.True(apply.Success, "ApplyAsync exists");
        Assert.Contains("bool single", apply.Groups["p"].Value, StringComparison.Ordinal);
        var body = apply.Groups["b"].Value;
        var guard = body.IndexOf("EnsureTwoPersonFloorAsync(", StringComparison.Ordinal);
        var first = new[] { "mfa.ResetForUserAsync", "factor.Active", "SessionService.EndAllAsync", "credential.PasswordVerifier", "tracked.Status", "SaveChangesAsync" }
            .Select(s => body.IndexOf(s, StringComparison.Ordinal)).Where(i => i >= 0).DefaultIfEmpty(int.MaxValue).Min();
        Assert.True(guard >= 0 && guard < first, "EnsureTwoPersonFloorAsync runs first in ApplyAsync");
        var g = Regex.Match(src, @"Task\s+EnsureTwoPersonFloorAsync\(.*?\n    \}", RegexOptions.Singleline);
        Assert.True(g.Success, "EnsureTwoPersonFloorAsync is declared in Run15R2Identity.cs");
        foreach (var needle in new[] { "SigningHolders.IsSignerAsync(", "SecondAdministratorRequired" })
            Assert.Contains(needle, g.Value, StringComparison.Ordinal);
        Assert.Matches(@"signing_unlock|SigningUnlock", g.Value);
        Assert.DoesNotContain("SingleAdministrator", g.Value, StringComparison.Ordinal);
    }

    // ============================================================================ S12 FX16-26/27 migration

    [Fact] // S12 FX16-26/27: M291 is registered, its SQL carries the NOT VALID CHECK and the null-session refusal (WW001), no SECURITY DEFINER; the data dictionary lists the constraint
    public void S12_M291_GivenMigration_WhenRead_ThenBothGuardsPresent()
    {
        Assert.Contains("[Migration(\"20261204000291_M291_CredentialRequestAndPolicyAckGuards\")]", SourceOf("Wrenchwell.Data/Migrations/Migrations.cs"), StringComparison.Ordinal);
        var sql = ReadOrFail(Path.Combine(Src, "Wrenchwell.Data", "Migrations", "Sql", "M291_CredentialRequestAndPolicyAckGuards.sql"));
        Assert.Matches(@"ADD CONSTRAINT ck_credential_reset_request_unlock_signer\s+CHECK \(kind <> 'signing_unlock' OR target_is_signer\) NOT VALID", sql);
        Assert.Contains("CREATE OR REPLACE FUNCTION app.tg_policy_acknowledgment_stamp()", sql, StringComparison.Ordinal);
        Assert.Matches(@"NEW\.session_id IS NULL[\s\S]{0,400}?WW001[\s\S]{0,200}?ck_policy_acknowledgment_session", sql);
        Assert.DoesNotContain("SECURITY DEFINER", sql, StringComparison.Ordinal);
        Assert.Contains("ck_credential_reset_request_unlock_signer", ReadOrFail(Path.Combine(RepoRoot, "docs", "data-dictionary", "app.md")), StringComparison.Ordinal);
    }

    // ============================================================================ S13 FX16-27

    [Fact] // S13 FX16-27 (pin): app.policy_acknowledgment has one writer: new PolicyAcknowledgment only in Run15R4Records.cs
    public void S13_FX16_27_GivenSource_WhenScanned_ThenOneAcknowledgmentWriter()
    {
        var hits = SourceFiles.Value.Where(f => Regex.IsMatch(f.Code, @"new\s+PolicyAcknowledgment\b(?!View)|Set<PolicyAcknowledgment>\(\)\s*\.Add")).Select(f => Rel(f.File)).ToList();
        Assert.Equal(["Wrenchwell.Modules.Retention/Run15R4Records.cs"], hits);
    }

    // ============================================================================ S14 catalog rows

    [Fact] // S14 FX16-26/13 (red first on "matched"): identity.credentialreset.refused lists second_administrator_required; identity.credentialcheck.passed states the matched factor
    public void S14_GivenCatalog_WhenRead_ThenCredentialRowsUpdated()
    {
        var cat = Catalog();
        Assert.Contains("second_administrator_required", cat.Single(l => l.StartsWith("| `identity.credentialreset.refused`", StringComparison.Ordinal)), StringComparison.Ordinal);
        Assert.Contains("matched", cat.Single(l => l.StartsWith("| `identity.credentialcheck.passed`", StringComparison.Ordinal)), StringComparison.OrdinalIgnoreCase);
    }
}
