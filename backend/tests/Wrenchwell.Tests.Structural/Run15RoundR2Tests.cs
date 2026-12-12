using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 15 round R2 (Pack D ceremony, identity and authority: REC-15 to REC-22, REC-24 to REC-30; Functional Spec Pack D R2 sections 3, 4, 6, 10,
/// 11, Developer forks F1602, F1605, F1620) structural checks, QA red first. Every scanner has a planted control proving it can fail. QA seams
/// (each lives here once; the Developer honours them or raises them at Gate 4):
/// T1. ActorKind matrix (REC-21, PD10): a decision table names every ActorKind (User signs; every other kind is refused); RegulatedActorGuard and
///     HumanSigner agree with it. A new ActorKind without a decision here fails the build.
/// T2. Operator boundary (REC-19-AC3): no source file of Wrenchwell.Modules.Platform and no endpoint file mapping an /operator group names
///     RecordSignatureService, RecordSigningCore, SignatureService or ISigningCeremony.
/// T3. Fail closed (PD10, F1620): in the signing sources (RecordSigning.cs, PackRecordService.cs, SignatureService.cs) no signing refusal row
///     (RecordSigningEvents.Refused, SignatureEvents.Refused) is written through the swallowing AuditAsync(new AuditEntry(...)).
/// T4. Codes (spec 4, F1602): every R2 refusal code is declared once as a const string in a Wrenchwell assembly.
/// T5. Audit names (spec 6, 10; F1602): docs/audit/event-catalog.md and the audit action list (Modules.Audit/AuditServices.cs) name the
///     identity.credentialreset.* events; the rule key security.credential_request_expiry_hours (72) and the retention row
///     credential_reset_request (purge false) are in system-seed.json.
/// T6. Shipped content (spec 3.2, PD11, PD13, PD15): regulated_records.pack.json: every slot rule is required, allow_override false, slot 2 and
///     later exclude earlier_signer and require an identity attestation; pack_settings carries regulated_records.signing_device_check (choice
///     off|ranges|registered_devices, default off) and regulated_records.signing_ranges; the e_signature_certification value of the "Controlled
///     document type" list; the content version is above R1's 1.0.0 (RC13, F1607).
/// </summary>
public sealed class Run15RoundR2Tests
{
    private static string Src => Path.Combine(RepoPaths.Backend, "src");

    private static string RepoRoot => Path.GetDirectoryName(RepoPaths.Backend)!;

    private static string StripComments(string cs) => Regex.Replace(cs, @"//[^\n]*|/\*.*?\*/", string.Empty, RegexOptions.Singleline);

    private static string Read(params string[] parts) => File.ReadAllText(Path.Combine([Src, .. parts]));

    // ============================================================================ T1: every ActorKind has a signing decision (REC-21)

    /// <summary>The signing decision of every actor kind: only a person signs (PD10).</summary>
    public static readonly IReadOnlyDictionary<ActorKind, bool> Decided = new Dictionary<ActorKind, bool>
    {
        [ActorKind.User] = true,
        [ActorKind.ServiceAccount] = false,
        [ActorKind.SystemJob] = false,
        [ActorKind.Operator] = false,
        [ActorKind.Ai] = false,
        [ActorKind.Contact] = false,
        [ActorKind.Rule] = false,
    };

    public static List<ActorKind> Undecided(IReadOnlyDictionary<ActorKind, bool> decided) => [.. Enum.GetValues<ActorKind>().Where(k => !decided.ContainsKey(k))];

    private static bool HumanSignerAllows(ActorKind kind)
    {
        var t = Assembly.Load("Wrenchwell.Modules.Work.Contracts").GetTypes().First(x => x.Name == "HumanSigner");
        return (bool)t.GetMethod("IsPerson", BindingFlags.Public | BindingFlags.Static)!.Invoke(null, [kind])!;
    }

    [Fact] // REC-21-AC1 / PD10: every ActorKind (the enum read at run time) has a signing decision; the person-only guards agree (User only)
    public void REC21_AC1_GivenActorKindEnum_WhenDecided_ThenEveryKindDecidedAndGuardsAgree()
    {
        Assert.True(Undecided(Decided).Count == 0, "ActorKind values without a signing decision: " + string.Join(", ", Undecided(Decided)));
        foreach (var (kind, signs) in Decided)
        {
            Assert.Equal(signs, RegulatedActorGuard.IsAllowed(kind, null));
            Assert.Equal(signs, HumanSignerAllows(kind));
        }

        Assert.Equal([ActorKind.User], Decided.Where(d => d.Value).Select(d => d.Key));
    }

    [Fact] // REC-21-AC1 control: a decision table missing a kind is flagged (a seventh kind added to the enum without a decision fails)
    public void REC21_AC1_Control_GivenTableMissingAKind_WhenChecked_ThenFlagged()
    {
        var partial = Decided.Where(d => d.Key != ActorKind.Contact).ToDictionary(d => d.Key, d => d.Value);
        Assert.Equal([ActorKind.Contact], Undecided(partial));
    }

    // ============================================================================ T2: the operator realm never reaches signing (REC-19-AC3)

    private static readonly Regex SigningService = new(@"\b(RecordSignatureService|RecordSigningCore|SignatureService|ISigningCeremony)\b", RegexOptions.Compiled);

    public static List<string> SigningReferences(IEnumerable<(string File, string Text)> files) =>
        [.. files.Where(f => SigningService.IsMatch(StripComments(f.Text))).Select(f => f.File)];

    private static IEnumerable<(string File, string Text)> OperatorFiles()
    {
        var platform = Path.Combine(Src, "Wrenchwell.Modules.Platform");
        foreach (var f in Directory.EnumerateFiles(platform, "*.cs", SearchOption.AllDirectories).Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                     && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)))
            yield return (Path.GetRelativePath(Src, f), File.ReadAllText(f));
        foreach (var f in Directory.EnumerateFiles(Path.Combine(Src, "Wrenchwell.Api", "Endpoints"), "*.cs", SearchOption.AllDirectories))
        {
            var text = File.ReadAllText(f);
            if (Regex.IsMatch(text, @"MapGroup\(\s*""(/api/v1)?/operator")) yield return (Path.GetRelativePath(Src, f), text);
        }
    }

    [Fact] // REC-19-AC3 / spec 4.3 item 3: no Modules.Platform source and no /operator endpoint file names a signing service
    public void REC19_AC3_GivenOperatorRealm_WhenScanned_ThenNoSigningServiceReference()
    {
        var files = OperatorFiles().ToList();
        Assert.True(files.Count >= 3, $"detector control: the operator sources are found ({files.Count})");
        var hits = SigningReferences(files);
        Assert.True(hits.Count == 0, "operator-realm files naming a signing service: " + string.Join(", ", hits));
    }

    [Fact] // REC-19-AC3 control: a planted operator file naming RecordSignatureService is flagged; a comment naming it is not
    public void REC19_AC3_Control_GivenPlantedReference_WhenScanned_ThenFlagged()
    {
        Assert.Equal(["planted.cs"], SigningReferences([("planted.cs", "class X(RecordSignatureService s) { }"), ("comment.cs", "// RecordSignatureService is never used here\nclass Y { }")]));
    }

    // ============================================================================ T3: every signing refusal fails closed (PD10, F1620)

    private static readonly Regex SwallowedRefusal = new(@"\bAuditAsync\s*\(\s*new\s+AuditEntry\s*\(\s*(RecordSigningEvents\.Refused|SignatureEvents\.Refused)\b", RegexOptions.Compiled);

    public static List<string> SwallowedRefusals(IEnumerable<(string File, string Text)> files) =>
        [.. files.SelectMany(f => SwallowedRefusal.Matches(StripComments(f.Text)).Select(m => $"{f.File}@{m.Index} {m.Groups[1].Value}"))];

    [Fact] // PD10 / F1620 (REC-18-AC5, REC-21-AC3): no signing refusal row is written through the swallowing AuditAsync in the signing sources (record and work order)
    public void PD10_GivenSigningSources_WhenRefusalWritesScanned_ThenNoneSwallowed()
    {
        var files = new[] { Path.Combine("Wrenchwell.Modules.Retention", "RecordSigning.cs"), Path.Combine("Wrenchwell.Modules.Retention", "PackRecordService.cs"), Path.Combine("Wrenchwell.Modules.Work", "SignatureService.cs") }
            .Select(f => (f, File.ReadAllText(Path.Combine(Src, f)))).ToList();
        Assert.True(files.All(f => f.Item2.Contains("Refused", StringComparison.Ordinal)), "detector control: the signing sources write refusals");
        var hits = SwallowedRefusals(files);
        Assert.True(hits.Count == 0, "signing refusals written through the swallowing AuditAsync: " + string.Join(", ", hits));
    }

    [Fact] // PD10 control: a planted swallowed refusal is flagged; AuditRequiredAsync and a non-signing refusal are not
    public void PD10_Control_GivenPlantedWrites_WhenScanned_ThenOnlySwallowedFlagged()
    {
        Assert.Equal(["a@0 RecordSigningEvents.Refused"], SwallowedRefusals([("a", "AuditAsync(new AuditEntry(RecordSigningEvents.Refused, x))")]));
        Assert.Empty(SwallowedRefusals([("b", "AuditRequiredAsync(new AuditEntry(RecordSigningEvents.Refused, x))"), ("c", "AuditAsync(new AuditEntry(RecordSigningEvents.ClearanceRefused, x))")]));
    }

    // ============================================================================ T4: the R2 refusal codes are declared (spec 4, F1602)

    public static readonly string[] R2Codes =
    [
        "signature_second_factor_unavailable", "signature_badge_session_not_allowed", "signature_delegate_not_allowed", "signature_credential_reset_pending",
        "signature_device_not_allowed", "identity_attestation_required", "request_already_pending", "request_not_pending", "request_expired",
        "second_administrator_required", "credential_self_target",
    ];

    private static HashSet<string> DeclaredCodes()
    {
        foreach (var name in new[] { "Wrenchwell.Modules.Retention", "Wrenchwell.Modules.Retention.Contracts", "Wrenchwell.Modules.Work", "Wrenchwell.Modules.Work.Contracts",
                     "Wrenchwell.Modules.Identity", "Wrenchwell.Modules.Identity.Contracts", "Wrenchwell.Modules.Access", "Wrenchwell.Modules.Access.Contracts", "Wrenchwell.SharedKernel" })
        {
            try
            {
                Assembly.Load(name);
            }
            catch (FileNotFoundException)
            {
            }
        }

        return [.. AppDomain.CurrentDomain.GetAssemblies().Where(a => a.GetName().Name?.StartsWith("Wrenchwell", StringComparison.Ordinal) == true)
            .SelectMany(a =>
            {
                try
                {
                    return a.GetTypes();
                }
                catch (ReflectionTypeLoadException e)
                {
                    return e.Types.OfType<Type>();
                }
            })
            .SelectMany(t => t.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static).Where(f => f.IsLiteral && f.FieldType == typeof(string)))
            .Select(f => (string)f.GetRawConstantValue()!)];
    }

    [Fact] // spec 4 / F1602: every R2 refusal code is declared as a constant (one place); today none of them exists
    public void R2Codes_GivenWrenchwellAssemblies_WhenConstantsRead_ThenEveryRefusalCodeDeclared()
    {
        var declared = DeclaredCodes();
        Assert.Contains("signature_human_only", declared); // detector control: an existing code is found
        var missing = R2Codes.Where(c => !declared.Contains(c)).ToList();
        Assert.True(missing.Count == 0, "R2 refusal codes not declared: " + string.Join(", ", missing));
    }

    // ============================================================================ T5: audit names, rule key, retention row (spec 6, 10)

    public static readonly string[] CredentialEvents =
    [
        "identity.credentialreset.requested", "identity.credentialreset.approved", "identity.credentialreset.rejected", "identity.credentialreset.withdrawn",
        "identity.credentialreset.applied", "identity.credentialreset.refused", "identity.roleassignment.refused",
    ];

    [Fact] // spec 6 / F1602: the event catalog and the audit action list name every identity.credentialreset event and identity.roleassignment.refused (three segments)
    public void REC20_GivenEventCatalogAndActionList_WhenRead_ThenCredentialEventsNamed()
    {
        var catalog = File.ReadAllText(Path.Combine(RepoRoot, "docs", "audit", "event-catalog.md"));
        var actions = Read("Wrenchwell.Modules.Audit", "AuditServices.cs");
        Assert.Contains("records.signature.refused", catalog, StringComparison.Ordinal); // detector control
        var missing = CredentialEvents.Where(e => !catalog.Contains(e, StringComparison.Ordinal)).ToList();
        Assert.True(missing.Count == 0, "events missing from docs/audit/event-catalog.md: " + string.Join(", ", missing));
        Assert.True(actions.Contains("identity.credentialreset.", StringComparison.Ordinal), "the audit action list names identity.credentialreset.*");
        Assert.All(CredentialEvents, e => Assert.Equal(3, e.Split('.').Length));
    }

    [Fact] // spec 3.3 / F1602: system-seed.json carries the rule key security.credential_request_expiry_hours (72) and the retention row credential_reset_request (purge false)
    public void REC20_GivenSystemSeed_WhenRead_ThenExpiryRuleAndRetentionRow()
    {
        using var seed = JsonDocument.Parse(Read("Wrenchwell.Data", "Seed", "system-seed.json"));
        var text = seed.RootElement.GetRawText();
        Assert.Matches(new Regex(@"""security\.credential_request_expiry_hours""[^}]*\b72\b"), text);
        Assert.Matches(new Regex(@"""code""\s*:\s*""credential_reset_request""[^}]*""purge""\s*:\s*false"), text);
    }

    // ============================================================================ T6: the shipped regulated_records content (spec 3.2)

    private static JsonElement Content(JsonDocument d) => d.RootElement.GetProperty("content");

    private static JsonDocument Shipped() => JsonDocument.Parse(Read("Wrenchwell.Packs.Content", "regulated_records", "regulated_records.pack.json"));

    /// <summary>PD11/PD13 findings over a signature_slot_rules array.</summary>
    public static List<string> SlotRuleFindings(JsonElement rules)
    {
        var bad = new List<string>();
        if (rules.ValueKind != JsonValueKind.Array) return bad;
        foreach (var r in rules.EnumerateArray())
        {
            var id = $"{(r.TryGetProperty("record_type", out var t) ? t.GetString() : "?")}#{(r.TryGetProperty("slot_no", out var s) ? s.GetInt32() : 0)}";
            var slot = r.TryGetProperty("slot_no", out var sn) ? sn.GetInt32() : 0;
            if (!r.TryGetProperty("required", out var req) || req.ValueKind != JsonValueKind.True) bad.Add(id + " not required");
            if (r.TryGetProperty("allow_override", out var ao) && ao.ValueKind == JsonValueKind.True) bad.Add(id + " allows override");
            var sets = r.TryGetProperty("excluded_sets", out var es) && es.ValueKind == JsonValueKind.Array ? es.EnumerateArray().Select(x => x.GetString()).ToList() : [];
            if (slot >= 2 && !sets.Contains("earlier_signer")) bad.Add(id + " lacks earlier_signer");
            if (!r.TryGetProperty("require_identity_attestation", out var ria) || ria.ValueKind != JsonValueKind.True) bad.Add(id + " lacks require_identity_attestation");
        }

        return bad;
    }

    [Fact] // REC-22-AC3 / PD11, PD13, RC8: every slot rule of the shipped regulated_records content is required, never overridable, excludes earlier signers from slot 2 and requires an attestation
    public void REC22_AC3_GivenShippedContent_WhenSlotRulesChecked_ThenPd11AndPd13Hold()
    {
        using var d = Shipped();
        var rules = Content(d).TryGetProperty("signature_slot_rules", out var r) ? r : default;
        var bad = SlotRuleFindings(rules);
        Assert.True(bad.Count == 0, "shipped slot rules breaking PD11/PD13: " + string.Join(", ", bad));
    }

    [Fact] // REC-22-AC3 control: a planted rule list (optional slot, override allowed, slot 2 without earlier_signer, no attestation) is flagged on every count
    public void REC22_AC3_Control_GivenPlantedRules_WhenChecked_ThenFlagged()
    {
        using var d = JsonDocument.Parse("""
            [ { "record_type": "qa_t", "slot_no": 1, "required": false, "excluded_sets": [], "require_identity_attestation": true },
              { "record_type": "qa_t", "slot_no": 2, "required": true, "allow_override": true, "excluded_sets": [ "record_creator" ] } ]
            """);
        var bad = SlotRuleFindings(d.RootElement);
        Assert.Contains("qa_t#1 not required", bad);
        Assert.Contains("qa_t#2 allows override", bad);
        Assert.Contains("qa_t#2 lacks earlier_signer", bad);
        Assert.Contains("qa_t#2 lacks require_identity_attestation", bad);
    }

    [Fact] // REC-30 / PD15 (red first; deferrable): pack_settings carries signing_device_check (choice off, ranges, registered_devices; default off) and signing_ranges
    public void REC30_GivenShippedContent_WhenPackSettingsRead_ThenDeviceCheckShipsOff()
    {
        using var d = Shipped();
        Assert.True(Content(d).TryGetProperty("pack_settings", out var ps) && ps.ValueKind == JsonValueKind.Array, "regulated_records ships pack_settings");
        var items = ps.EnumerateArray().ToList();
        var check = items.SingleOrDefault(i => i.TryGetProperty("key", out var k) && k.GetString() == "regulated_records.signing_device_check");
        Assert.True(check.ValueKind == JsonValueKind.Object, "regulated_records.signing_device_check is shipped");
        var text = check.GetRawText();
        foreach (var choice in new[] { "off", "ranges", "registered_devices" }) Assert.Contains($"\"{choice}\"", text, StringComparison.Ordinal);
        Assert.Matches(new Regex(@"""default""\s*:\s*""off"""), text);
        Assert.Contains(items, i => i.TryGetProperty("key", out var k) && k.GetString() == "regulated_records.signing_ranges");
    }

    [Fact] // REC-26 / RC13 (red first): the content adds e_signature_certification to the "Controlled document type" list and its version is above R1's 1.0.0
    public void REC26_GivenShippedContent_WhenRead_ThenCertificationValueAndVersionBump()
    {
        using var d = Shipped();
        var text = Content(d).GetRawText();
        Assert.Contains("\"e_signature_certification\"", text, StringComparison.Ordinal);
        Assert.Contains("Controlled document type", text, StringComparison.Ordinal);
        var version = Version.Parse(Content(d).GetProperty("version").GetString()!);
        Assert.True(version > new Version(1, 0, 0), $"content version above 1.0.0: {version}");
    }
}
