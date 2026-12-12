using System.Text.RegularExpressions;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 17 Gate 4 fix loop (QA red first; tests only, grounded at 1ed17eb5). Source-level checks for G4-1, G4-2 (a, the command side), G4-4 and
/// G4-5 (the two-argument LIKE sites). The behavioural halves are in Wrenchwell.Tests.Integration/Run17/Run17Gate4Tests.cs.
/// </summary>
public sealed class Run17Gate4Tests
{
    private static string Src(params string[] parts) =>
        File.ReadAllText(Path.Combine([RepoPaths.Backend, "src", .. parts]));

    /// <summary>The text of the Tools command's "audit-repartition-default" case, up to the next case label.</summary>
    private static string RepartitionCase()
    {
        var s = Src("Wrenchwell.Tools", "Program.cs");
        var at = s.IndexOf("case \"audit-repartition-default\":", StringComparison.Ordinal);
        Assert.True(at >= 0, "Program.cs has the audit-repartition-default command");
        var next = s.IndexOf("case \"", at + 10, StringComparison.Ordinal);
        return s[at..(next < 0 ? s.Length : next)];
    }

    // ============================================================================ G4-1

    // Expected red (1ed17eb5): after a move whose chains do not verify the command prints a WARNING and returns 0.
    [Fact] // G4-1: the audit-repartition-default command returns exit code 3 when ChainIntactAfter is false (not only a warning line)
    public void G4_1_GivenChainNotIntactAfterMove_WhenRepartitionCommandEnds_ThenExitCode3()
    {
        var block = RepartitionCase();
        Assert.Matches(new Regex(@"ChainIntactAfter\s*==\s*false[\s\S]{0,600}?return\s+3\s*;", RegexOptions.CultureInvariant), block);
    }

    // ============================================================================ G4-2 (a), the command side

    // Expected red (1ed17eb5): no audit.default_repartitioned action exists and the command writes no audit record.
    [Fact] // G4-2(a): the action code audit.default_repartitioned is declared in the product source and the Tools command writes it (an AuditEntry in the repartition case, through the recordMove callback)
    public void G4_2a_GivenAppliedRepartition_WhenCommandRuns_ThenAuditEntryDefaultRepartitionedWritten()
    {
        var src = Path.Combine(RepoPaths.Backend, "src");
        var declaring = Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Select(f => File.ReadAllText(f))
            .FirstOrDefault(t => t.Contains("\"audit.default_repartitioned\"", StringComparison.Ordinal));
        Assert.True(declaring is not null, "the action code \"audit.default_repartitioned\" appears in backend/src");

        // the literal itself, or the constant that holds it
        var constant = Regex.Match(declaring!, @"const\s+string\s+(\w+)\s*=\s*""audit\.default_repartitioned""");
        var block = RepartitionCase();
        Assert.True(block.Contains("\"audit.default_repartitioned\"", StringComparison.Ordinal) || (constant.Success && block.Contains(constant.Groups[1].Value, StringComparison.Ordinal)),
            "the audit-repartition-default command names the audit.default_repartitioned action");
        Assert.Contains("AuditEntry(", block, StringComparison.Ordinal);
    }

    // ============================================================================ G4-4

    // Expected red (1ed17eb5): o["revoked_by"] = o["created_by"]?.DeepClone() (the subscription's creator is recorded as the one who revoked it).
    [Fact] // G4-4: a webhook subscription imported without its secret is revoked by the system actor (SystemActor.Id), never by its creator (created_by)
    public void G4_4_GivenSubscriptionWithoutSecret_WhenImported_ThenRevokedBySystemActorNotCreator()
    {
        var s = Src("Wrenchwell.Tools", "TenantImport.cs");
        var at = s.IndexOf("table == \"app.webhook_subscription\" && o[\"secret_protected\"] is null", StringComparison.Ordinal);
        Assert.True(at >= 0, "TenantImport revokes a webhook subscription that arrives without its secret");
        var block = s.Substring(at, Math.Min(900, s.Length - at));
        var line = block.Split('\n').FirstOrDefault(l => l.Contains("o[\"revoked_by\"]", StringComparison.Ordinal));
        Assert.True(line is not null, "the block sets revoked_by");
        Assert.Contains("SystemActor", line, StringComparison.Ordinal);
        Assert.DoesNotContain("created_by", line, StringComparison.Ordinal);
    }

    // ============================================================================ G4-5

    /// <summary>
    /// The EF.Functions.ILike / EF.Functions.Like calls of a source with exactly two top-level arguments (Npgsql renders them with ESCAPE '', so
    /// an input escaped with backslashes no longer matches itself). Returns the call texts.
    /// </summary>
    private static List<string> TwoArgumentLikeCalls(string source)
    {
        var found = new List<string>();
        foreach (Match m in Regex.Matches(source, @"EF\.Functions\.I?Like\("))
        {
            var i = m.Index + m.Length;
            int depth = 1, commas = 0;
            bool inString = false, verbatim = false;
            for (; i < source.Length && depth > 0; i++)
            {
                var c = source[i];
                if (inString)
                {
                    if (verbatim)
                    {
                        if (c == '"' && i + 1 < source.Length && source[i + 1] == '"') { i++; continue; }
                        if (c == '"') inString = false;
                        continue;
                    }

                    if (c == '\\' && i + 1 < source.Length) { i++; continue; }
                    if (c == '"') inString = false;
                    continue;
                }

                if (c == '\'')
                {
                    // a char literal ('\\', ',', '%')
                    var end = source.IndexOf('\'', i + (source[i + 1] == '\\' ? 3 : 2));
                    i = end < 0 ? i : end;
                    continue;
                }

                if (c == '"')
                {
                    inString = true;
                    verbatim = source[i - 1] == '@' || (source[i - 1] == '$' && source[i - 2] == '@');
                }
                else if (c is '(' or '[' or '{') depth++;
                else if (c is ')' or ']' or '}') depth--;
                else if (c == ',' && depth == 1) commas++;
            }

            if (commas == 1) found.Add(source[m.Index..i]);
        }

        return found;
    }

    // Expected red (1ed17eb5): each listed file escapes \ % _ with a backslash and then calls the two-argument form, so a search for a literal
    // "_" or "%" finds nothing (DashboardService is the G4-5 finding; the others are the same defect class, found by this sweep).
    [Theory] // G4-5: every search that escapes its input with backslashes names the escape character (the three-argument ILike/Like, the ConfigChangeLog and SiteService pattern)
    [InlineData("Wrenchwell.Modules.Reporting", "DashboardService.cs")]
    [InlineData("Wrenchwell.Modules.Work", "ChecklistTemplateService.cs")]
    [InlineData("Wrenchwell.Modules.Work", "RequestService.cs")]
    [InlineData("Wrenchwell.Modules.Retention", "PackRecordService.cs")]
    [InlineData("Wrenchwell.Modules.Work", "WorkOrderListQuery.cs")]
    [InlineData("Wrenchwell.Modules.Work", "WorkOrderLookupService.cs")]
    [InlineData("Wrenchwell.Modules.Work", "WorkOrderPartLines.cs")]
    public void G4_5_GivenEscapedSearchInput_WhenLikeBuilt_ThenThreeArgumentFormWithBackslashEscape(string module, string file)
    {
        var calls = TwoArgumentLikeCalls(Src(module, file));
        Assert.True(calls.Count == 0, $"{file}: two-argument LIKE with backslash-escaped input: {string.Join(" | ", calls)}");
    }

    [Theory] // G4-5 (control, green today and after): the files already on the three-argument form stay on it (DocumentPicker was named in the finding)
    [InlineData("Wrenchwell.Modules.Assets", "DocumentPicker.cs")]
    [InlineData("Wrenchwell.Modules.Config", "ConfigChangeLog.cs")]
    [InlineData("Wrenchwell.Modules.Tenancy", "SiteService.cs")]
    [InlineData("Wrenchwell.Modules.Work", "CommentMentions.cs")]
    [InlineData("Wrenchwell.Modules.Purchasing", "PurchaseOrderInvoices.cs")]
    public void G4_5_Control_GivenThreeArgumentLike_WhenScanned_ThenNoTwoArgumentCall(string module, string file)
    {
        var src = Src(module, file);
        Assert.Matches(new Regex(@"EF\.Functions\.I?Like\("), src);
        Assert.Empty(TwoArgumentLikeCalls(src));
    }

    // G4-6: the structural test G4_6_GivenDryRunLocksAuditTable_WhenCommandReports_ThenMaintenanceWindowNamedForTheDryRunToo was REMOVED in Gate 4
    // round 2 (disclosed): the orchestrator's OR-2 ruling makes the dry run read-only (no lock), so the operator text it asserted is untrue. The
    // behavioural replacement is Wrenchwell.Tests.Integration.Run17.Run17Gate4TestsAuditRepartition.G4_6_GivenRowExclusiveLockHeld_WhenDryRun_...

    // ============================================================================ OR-3 (Gate 4 round 2)

    /// <summary>The body of TeamService.AssignRoleWithWarningsAsync, up to the next member's doc comment.</summary>
    private static string AssignRoleWithWarnings()
    {
        var s = Src("Wrenchwell.Modules.Identity", "TeamsAndIpAllow.cs");
        var at = s.IndexOf("public async Task<TeamRoleGrantedView> AssignRoleWithWarningsAsync(", StringComparison.Ordinal);
        Assert.True(at >= 0, "TeamsAndIpAllow.cs has AssignRoleWithWarningsAsync");
        var end = s.IndexOf("/// <summary>", at, StringComparison.Ordinal);
        return s[at..(end < 0 ? s.Length : end)];
    }

    // Expected red (aa95b7d5): warned_count = warnings.Count, and "warnings" is the privacy-gated list (built with "detail ? ... : ...").
    [Fact] // OR-3 (RS audit): team.role_granted's warned_count is computed from the full findings, not from the list chosen by the actor's qualifications.view (the privacy view): neither its expression nor a local it reads mentions the MaySeeTrainingAtAsync result
    public void OR_3_GivenTeamRoleGrant_WhenAuditWarnedCountComputed_ThenItDoesNotReadThePrivacyGatedList()
    {
        var body = AssignRoleWithWarnings();
        var m = Regex.Match(body, @"warned_count\s*=\s*(?<e>[^,}\n]+)");
        Assert.True(m.Success, "team.role_granted's payload sets warned_count");
        var expr = m.Groups["e"].Value;
        var gate = Regex.Match(body, @"var\s+(?<v>\w+)\s*=\s*await\s+MaySeeTrainingAtAsync\(");
        var gateVar = gate.Success ? gate.Groups["v"].Value : "detail";
        Assert.DoesNotMatch(new Regex($@"\b{gateVar}\b"), expr);
        foreach (Match id in Regex.Matches(expr, @"\b[A-Za-z_]\w*\b"))
        {
            var decl = Regex.Match(body, $@"\bvar\s+{id.Value}\s*=\s*(?<init>[^;]*);");
            if (!decl.Success) continue;
            Assert.False(Regex.IsMatch(decl.Groups["init"].Value, $@"\b{gateVar}\b"),
                $"warned_count reads \"{id.Value}\", which is built from the actor's privacy view \"{gateVar}\": the audit value depends on who grants ({expr.Trim()})");
        }
    }

    // ============================================================================ Gate 4 self-close review round 2 (QA red first; tests only, grounded at db1888f8)

    // Expected red (db1888f8): Key(org, null, ip) returns AddressKey(org, ip) itself, so a device-less request shares the address bucket at the device
    // threshold and a success can never clear its own bucket.
    [Theory] // CR2-1: a request without a device id has its own device bucket: Key(org, null|blank, ip) differs from AddressKey(org, ip) and starts with it (the "|dev:-" bucket)
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void CR2_1_GivenNoDeviceId_WhenKeyBuilt_ThenOwnDeviceBucketDistinctFromAddressBucket(string? device)
    {
        var org = Guid.NewGuid();
        foreach (var ip in new System.Net.IPAddress?[] { System.Net.IPAddress.Parse("203.0.113.7"), System.Net.IPAddress.Parse("2001:db8::1"), null })
        {
            var key = Wrenchwell.Modules.Identity.BadgeAttemptLimiter.Key(org, device, ip);
            var address = Wrenchwell.Modules.Identity.BadgeAttemptLimiter.AddressKey(org, ip);
            Assert.NotEqual(address, key);
            Assert.StartsWith(address, key, StringComparison.Ordinal);
        }
    }

    [Fact] // CR2-1 (control, green today and after): a device id keeps its own key, distinct from the address key and from another device's
    public void CR2_1_Control_GivenDeviceIds_WhenKeyBuilt_ThenPerDeviceKeys()
    {
        var org = Guid.NewGuid();
        var ip = System.Net.IPAddress.Parse("203.0.113.7");
        var a = Wrenchwell.Modules.Identity.BadgeAttemptLimiter.Key(org, "dev-a", ip);
        var b = Wrenchwell.Modules.Identity.BadgeAttemptLimiter.Key(org, "dev-b", ip);
        Assert.NotEqual(a, b);
        Assert.StartsWith(Wrenchwell.Modules.Identity.BadgeAttemptLimiter.AddressKey(org, ip), a, StringComparison.Ordinal);
    }

    /// <summary>The body of OfflineDocumentMarkService.EnsureEditableAtSiteAsync, up to the next member's doc comment.</summary>
    private static string EnsureEditableAtSite()
    {
        var s = Src("Wrenchwell.Modules.Mobile", "OfflineDocumentMarkService.cs");
        var at = s.IndexOf("private async Task EnsureEditableAtSiteAsync(", StringComparison.Ordinal);
        Assert.True(at >= 0, "OfflineDocumentMarkService.cs has EnsureEditableAtSiteAsync");
        var end = s.IndexOf("/// <summary>", at, StringComparison.Ordinal);
        return s[at..(end < 0 ? s.Length : end)];
    }

    // Expected red (db1888f8): the all-sites fallback reads mine.SitesFor(...) (effective grants, delegated use included and audited).
    [Fact] // CR2-4: the all-sites fallback for an asset without a site reads the caller's OWN grants (EffectiveAccess.OwnSitesFor, as Pipeline.cs, PackNotices and FirstStepsService), never SitesFor
    public void CR2_4_GivenAssetWithoutSite_WhenAllSitesFallbackChecked_ThenOwnSitesForNotSitesFor()
    {
        var body = EnsureEditableAtSite();
        Assert.Matches(new Regex(@"\.OwnSitesFor\("), body);
        Assert.DoesNotMatch(new Regex(@"(?<!Own)SitesFor\("), body);
    }

    // Expected red (db1888f8): the command has no RecordFailures report and no exit code 4.
    [Fact] // CR2-5: the audit-repartition-default command reports the organizations whose move record failed (RecordFailures) and then returns non-zero: 4 when the chain is intact (3 stays for a broken chain)
    public void CR2_5_GivenRecordFailures_WhenRepartitionCommandEnds_ThenTheyArePrintedAndExitCode4()
    {
        var block = RepartitionCase();
        Assert.Matches(new Regex(@"RecordFailures[\s\S]{0,800}?Console\.(Error\.)?Write(Line)?\(", RegexOptions.CultureInvariant), block);
        Assert.Matches(new Regex(@"RecordFailures[\s\S]{0,800}?return\s+4\s*;", RegexOptions.CultureInvariant), block);
        Assert.Matches(new Regex(@"ChainIntactAfter\s*==\s*false[\s\S]{0,600}?return\s+3\s*;", RegexOptions.CultureInvariant), block); // G4-1 kept
    }
}

/// <summary>
/// Run 17 final review fix round (QA red first; tests only, grounded at 3dc21ce2). Source-level checks for FR-3 (the warranty job's failure detail
/// stores the exception type, never the exception text) and FR-4 (BadgeService: the CR1-3 comment and the dead key/address-key guards, dead since
/// CR2-1 made Key never equal AddressKey).
/// </summary>
public sealed class Run17FinalReviewTests
{
    private static string Src(params string[] parts) =>
        File.ReadAllText(Path.Combine([RepoPaths.Backend, "src", .. parts]));

    /// <summary>The warranty alert job's catch block in AssetRecordsRegistration.cs, from the catch to the job-record write after it.</summary>
    private static string WarrantyCatch()
    {
        var s = Src("Wrenchwell.Hosting", "AssetRecordsRegistration.cs");
        var at = s.IndexOf("catch (Exception ex) when (ex is not OperationCanceledException)", StringComparison.Ordinal);
        Assert.True(at >= 0, "AssetRecordsRegistration.cs has the warranty job's catch");
        var end = s.IndexOf("job.FailureDetail", at, StringComparison.Ordinal);
        Assert.True(end > at, "the job record's FailureDetail is written after the catch");
        return s[at..end];
    }

    // Expected red (3dc21ce2): detail = ex.Message (truncated to 2000) is stored on the job run.
    [Fact] // FR-3: the warranty alert job stores the exception TYPE as the run's failure detail (detail = ex.GetType().Name); ex.Message appears nowhere in the catch
    public void FR_3_GivenWarrantyJobFailure_WhenDetailStored_ThenExceptionTypeOnlyNeverMessage()
    {
        var block = WarrantyCatch();
        Assert.Matches(new Regex(@"detail\s*=\s*ex\.GetType\(\)\.Name\s*;"), block);
        Assert.DoesNotContain("ex.Message", block, StringComparison.Ordinal);
        Assert.Matches(new Regex(@"ErrorType[\s\S]*?ex\.GetType\(\)\.Name"), block); // control: the S17-19 log line keeps the type
    }

    // Expected red (3dc21ce2): BadgeService.cs still has four "addressKey != key" / "key != addressKey" guards and the CR1-3 comment that a request
    // without a device id "is keyed by its address, so it clears nothing".
    [Fact] // FR-4: BadgeService.cs has no "addressKey != key" / "key != addressKey" guard and no comment saying a device-less request is keyed by its address; the CR2-1 premise holds (Key never equals AddressKey)
    public void FR_4_GivenKeyNeverEqualsAddressKey_WhenBadgeServiceRead_ThenNoDeadGuardsAndNoStaleComment()
    {
        var s = Src("Wrenchwell.Modules.Identity", "BadgeService.cs");
        Assert.DoesNotContain("addressKey != key", s, StringComparison.Ordinal);
        Assert.DoesNotContain("key != addressKey", s, StringComparison.Ordinal);
        Assert.DoesNotMatch(new Regex(@"keyed by its address,\s*(//\s*)?so it clears nothing"), s);

        // the premise (as Run17Gate4Tests.CR2_1_...): with or without a device id, Key differs from AddressKey and starts with it
        var org = Guid.NewGuid();
        foreach (var ip in new System.Net.IPAddress?[] { System.Net.IPAddress.Parse("203.0.113.7"), System.Net.IPAddress.Parse("2001:db8::1"), null })
        foreach (var device in new string?[] { null, "", "   ", "dev-a" })
        {
            var key = Wrenchwell.Modules.Identity.BadgeAttemptLimiter.Key(org, device, ip);
            var address = Wrenchwell.Modules.Identity.BadgeAttemptLimiter.AddressKey(org, ip);
            Assert.NotEqual(address, key);
            Assert.StartsWith(address, key, StringComparison.Ordinal);
        }
    }
}
