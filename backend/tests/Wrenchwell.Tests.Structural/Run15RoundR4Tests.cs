using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 15 round R4 (Pack D training, policy acknowledgment, guards and reports: REC-47 to REC-53, REC-57; Functional Spec Pack D R4 sections 3,
/// 4.3, 4.6, 4.7, 4.8, 6, 10, 11; Addendum PD14, PD19, PD21, PD24, RC2, RC3; Developer forks F1601, F1607, F1614, F1615, F1619, SA22) structural
/// checks, QA red first. Every scanner has a planted control proving it can fail; the guards that already hold stay green before and after R4.
/// QA seams (each lives here once; the Developer honours them or raises them at Gate 4):
/// G1. Signature writers (REC-49-AC2, RC7): the non-generated C# files of backend/src that construct RecordSignature, Signature or
///     SignatureContent are exactly <see cref="SignatureWriters"/> (7); each one that constructs RecordSignature or Signature names
///     HumanSigner.Ensure or a RegulatedActor* guard. A new writer fails until it is added here with a reason.
/// G2. Guard-call coverage (REC-50, REC-48; Run12RoundR1cTests W1 helpers): PackRecordLevels.cs SaveAsync and ApproveAsync and
///     PolicyAcknowledgmentService.AcknowledgeAsync name a RegulatedActor* guard (a refusal row per attempt, RC8); RegulatedSubjects.All holds
///     record_type_level.
/// G3. Wording (REC-53-AC2, F1615, RC5): the closed list audit ready, compliant, complies, meets Part 117, meets Part 11, certified, fda approved
///     (whole words, case-insensitive, NO negation exception) over every string of regulated_records.pack.json outside a citation property,
///     frontend/src/app/features/regulated-records/** (*.ts, *.html; specs excluded) and core/strings/regulated-records*.ts (comments excluded;
///     the R4 screens' strings live in core/strings/regulated-records-r4.ts, the -r2/-r3 pattern).
/// G4. Content (spec 3.2, 3.4; F1607, F1614, F1619, SA22; the version read from the file, never pinned): the top-level content keys are exactly
///     <see cref="ContentKeys"/> (RC2); the six protected settings with their defaults; esign_policy is a value of the "Controlled document
///     type" list (extends_list_name), no document_kinds key; import_review "Review of imported record" in signature_meanings; one
///     qualification_requirements item of the type "Electronic records and signature training" (warn, at signing, cited 21 CFR 11.10(i), no
///     validity number); the seven report definitions with their sources; three dataset_flag_count tiles (signers: training_gap,
///     policy_ack_missing; verification_runs: mismatch_count, SA22); the notice regulated_records.system_definitions (placeholder, two
///     counsel_to_confirm statements citing 21 CFR 11.3(b)(4) and 11.3(b)(9), no definition text).
/// G5. Public routes (REC-52-AC2): no route marked .Public() has a path segment sign, signatures or slots.
/// G6. Schema and seed (spec 3.1, 10): one migration creates app.policy_acknowledgment append-only (FORCE RLS, SELECT and INSERT to ww_app only,
///     stamp and frozen triggers, the unique key); one adds record_signature.pack_record_addendum_id with the pack_record_addendum subject kind;
///     record type policy_acknowledgment purge false; the R4 events are catalog rows; the seven row sources are served.
/// </summary>
public sealed class Run15RoundR4Tests
{
    private static string Src => Path.Combine(RepoPaths.Backend, "src");

    private static string RepoRoot => Path.GetDirectoryName(RepoPaths.Backend)!;

    private static string Frontend => Path.Combine(RepoRoot, "frontend");

    private static string StripComments(string cs) => Regex.Replace(cs, @"//[^\n]*|/\*.*?\*/", string.Empty, RegexOptions.Singleline);

    private static IEnumerable<string> SourceFiles(string pattern = "*.cs") =>
        Directory.EnumerateFiles(Src, pattern, SearchOption.AllDirectories)
            .Where(f => !Path.GetRelativePath(Src, f).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(s => s is "bin" or "obj"));

    private static string Rel(string f) => Path.GetRelativePath(Src, f).Replace('\\', '/');

    private static JsonObject Content() =>
        (JsonNode.Parse(File.ReadAllText(Path.Combine(Src, "Wrenchwell.Packs.Content", "regulated_records", "regulated_records.pack.json")))!["content"] as JsonObject)!;

    private static JsonObject[] Objs(JsonNode? n) => n is JsonArray a ? [.. a.OfType<JsonObject>()] : [];

    private static JsonObject? Item(JsonObject c, string key, string field, string value) => Objs(c[key]).FirstOrDefault(o => (string?)o[field] == value);

    // ============================================================================ G1 signature writers (REC-49-AC2)

    /// <summary>The closed list of signature writers (RC7: G3 listed six; SignatureContentStore stores the as-signed content of a work order signature).</summary>
    public static readonly string[] SignatureWriters =
    [
        "Wrenchwell.Modules.Retention/FleetDriverService.cs", "Wrenchwell.Modules.Retention/PackRecordService.cs", "Wrenchwell.Modules.Retention/PermitSigning.cs",
        "Wrenchwell.Modules.Retention/ProcedureHeaders.cs", "Wrenchwell.Modules.Retention/RecordSigning.cs", "Wrenchwell.Modules.Work/SignatureContentStore.cs",
        "Wrenchwell.Modules.Work/SignatureService.cs",
    ];

    private static readonly Regex Constructs = new(@"\bnew\s+(RecordSignature|Signature|SignatureContent)\s*(\{|\(|\r?\n)", RegexOptions.Compiled);

    private static readonly Regex ConstructsSignature = new(@"\bnew\s+(RecordSignature|Signature)\s*(\{|\(|\r?\n)", RegexOptions.Compiled);

    private static readonly Regex PersonGuard = new(@"\bHumanSigner\.Ensure\b|\bRegulatedActor\w*", RegexOptions.Compiled);

    /// <summary>G1: the files (name, text) that construct a signature row, and those of them that construct a signature without naming a person guard.</summary>
    public static (List<string> Writers, List<string> Unguarded) WriterFindings(IEnumerable<(string Name, string Text)> files)
    {
        var writers = new List<string>();
        var unguarded = new List<string>();
        foreach (var (name, text) in files)
        {
            var t = StripComments(text);
            if (!Constructs.IsMatch(t)) continue;
            writers.Add(name);
            if (ConstructsSignature.IsMatch(t) && !PersonGuard.IsMatch(t)) unguarded.Add(name);
        }

        return (writers, unguarded);
    }

    private static List<(string Name, string Text)> Tree() =>
        [.. SourceFiles().Where(f => !Rel(f).StartsWith("Wrenchwell.Data/", StringComparison.Ordinal)).Select(f => (Rel(f), File.ReadAllText(f)))];

    [Fact] // REC-49-AC2 (pin, RC7): exactly the 7 allowed files construct a signature row, and every one that constructs a signature names the person guard
    public void REC49_AC2_GivenSourceTree_WhenSignatureWritersScanned_ThenExactlyTheAllowListGuarded()
    {
        var (writers, unguarded) = WriterFindings(Tree());
        Assert.Equal(SignatureWriters.Order(StringComparer.Ordinal), writers.Order(StringComparer.Ordinal));
        Assert.True(unguarded.Count == 0, "signature writers without HumanSigner.Ensure or a RegulatedActor guard: " + string.Join(", ", unguarded));
    }

    [Fact] // REC-49-AC2 control: a planted writer outside the list is reported, and unguarded; a comment and a view model are not writers
    public void REC49_AC2_Control_GivenPlantedWriter_WhenScanned_ThenReported()
    {
        var (writers, unguarded) = WriterFindings([
            ("Wrenchwell.Modules.Ai/AutoSign.cs", "class AutoSign { void M() { db.Add(new RecordSignature { SignerUserId = bot }); } }"),
            ("x.cs", "// new RecordSignature { }"),
            ("y.cs", "var v = new RecordSignatureView(id);"),
            ("z.cs", "HumanSigner.Ensure(actor); db.Add(new Signature { Id = id });"),
        ]);
        Assert.Equal(["Wrenchwell.Modules.Ai/AutoSign.cs", "z.cs"], writers);
        Assert.Equal(["Wrenchwell.Modules.Ai/AutoSign.cs"], unguarded);
        Assert.DoesNotContain("Wrenchwell.Modules.Ai/AutoSign.cs", SignatureWriters);
    }

    [Fact] // REC-49 / PD21 (pin): no ai_provenance literal in backend/src (the key is reserved, never built) and no source outside the shared kernel and the guards assigns ActorKind.Ai
    public void REC49_GivenSourceTree_WhenScanned_ThenNoAiProvenanceAndNoAiActorAssignment()
    {
        var files = Tree();
        Assert.True(files.Count > 100, "detector control: the tree is scanned");
        var provenance = files.Where(f => StripComments(f.Text).Contains("ai_provenance", StringComparison.Ordinal)).Select(f => f.Name).ToList();
        Assert.True(provenance.Count == 0, "ai_provenance appears in code (PD21 reserves it): " + string.Join(", ", provenance));
        var setAi = files.Where(f => !f.Name.StartsWith("Wrenchwell.SharedKernel/", StringComparison.Ordinal) && Regex.IsMatch(StripComments(f.Text), @"\bActorKind\s*=\s*ActorKind\.Ai\b"))
            .Select(f => f.Name).ToList();
        Assert.True(setAi.Count == 0, "a source sets the AI actor kind: " + string.Join(", ", setAi));
        Assert.Matches(@"\bActorKind\s*=\s*ActorKind\.Ai\b", "actor.ActorKind = ActorKind.Ai;"); // the pattern bites
    }

    // ============================================================================ G2 guard-call coverage (REC-50, REC-48)

    [Fact] // REC-50 RC8 / REC-48 (red first): the level change and approval and the acknowledgment call the RegulatedActor guard in their own bodies (one refusal row per attempt)
    public void REC50_GivenLevelAndAcknowledgmentServices_WhenScanned_ThenEachCallsTheGuard()
    {
        var ack = SourceFiles().FirstOrDefault(f => Regex.IsMatch(File.ReadAllText(f), @"\bclass\s+PolicyAcknowledgmentService\b"));
        var methods = new List<(string File, string Method, string? Text)>
        {
            ("Wrenchwell.Modules.Retention/PackRecordLevels.cs", "SaveAsync", File.ReadAllText(Path.Combine(Src, "Wrenchwell.Modules.Retention", "PackRecordLevels.cs"))),
            ("Wrenchwell.Modules.Retention/PackRecordLevels.cs", "ApproveAsync", File.ReadAllText(Path.Combine(Src, "Wrenchwell.Modules.Retention", "PackRecordLevels.cs"))),
            (ack is null ? "PolicyAcknowledgmentService (absent)" : Rel(ack), "AcknowledgeAsync", ack is null ? null : File.ReadAllText(ack)),
        };
        var missing = Run12RoundR1cTests.CoverageFindings(methods);
        Assert.True(missing.Count == 0, "methods without the RegulatedActor guard: " + string.Join(", ", missing));
    }

    [Fact] // REC-50 (red first, spec 4.4 item 3): RegulatedSubjects.All holds record_type_level beside the seven built subjects
    public void REC50_GivenRegulatedSubjects_WhenRead_ThenRecordTypeLevelAdded()
    {
        var all = Wrenchwell.SharedKernel.RegulatedSubjects.All;
        Assert.Contains("pack_record", all); // detector control
        Assert.Contains("record_type_level", all);
    }

    // ============================================================================ G3 wording (REC-53-AC2, F1615)

    public static readonly string[] Banned = ["audit ready", "compliant", "complies", "meets Part 117", "meets Part 11", "certified", "fda approved"];

    /// <summary>G3: the banned-word findings of one text (whole words, case-insensitive, no negation exception).</summary>
    public static List<string> WordHits(string where, string text) =>
        [.. Banned.Where(b => Regex.IsMatch(text, $@"(?<![\w-]){Regex.Escape(b)}(?![\w-]|\.\d)", RegexOptions.IgnoreCase)).Select(b => $"{where}: \"{b}\"")];

    private static IEnumerable<(string Path, string Text)> Strings(JsonNode? n, string path = "$")
    {
        switch (n)
        {
            case JsonObject o:
                foreach (var p in o.Where(p => p.Key != "citation")) foreach (var x in Strings(p.Value, path + "." + p.Key)) yield return x;
                break;
            case JsonArray a:
                var i = 0;
                foreach (var e in a) foreach (var x in Strings(e, $"{path}[{i++}]")) yield return x;
                break;
            case JsonValue v when v.TryGetValue<string>(out var s):
                yield return (path, s);
                break;
        }
    }

    private static string StripTs(string ts) => Regex.Replace(ts, @"//[^\n]*|/\*[\s\S]*?\*/", string.Empty);

    [Fact] // REC-53-AC2 (red first): no banned word in any regulated_records content string outside citation, the regulated-records screens or their strings files; the R4 strings file exists (today the R1 scope notice says "compliant", F1615 allows no negation)
    public void REC53_AC2_GivenShippedSurfaces_WhenWordingScanned_ThenNoBannedWord()
    {
        var hits = new List<string>();
        foreach (var (path, text) in Strings(Content())) hits.AddRange(WordHits("regulated_records.pack.json" + path, text));
        var feature = Path.Combine(Frontend, "src", "app", "features", "regulated-records");
        Assert.True(Directory.Exists(feature), "features/regulated-records exists");
        foreach (var f in Directory.GetFiles(feature, "*.*", SearchOption.AllDirectories).Where(f => (f.EndsWith(".ts", StringComparison.Ordinal) || f.EndsWith(".html", StringComparison.Ordinal)) && !f.EndsWith(".spec.ts", StringComparison.Ordinal)))
            hits.AddRange(WordHits(Path.GetFileName(f), StripTs(File.ReadAllText(f))));
        var strings = Path.Combine(Frontend, "src", "app", "core", "strings");
        if (!File.Exists(Path.Combine(strings, "regulated-records-r4.ts"))) hits.Add("core/strings/regulated-records-r4.ts is missing (the R4 screens' strings, G3)");
        foreach (var f in Directory.GetFiles(strings, "regulated-records*.ts").Where(f => !f.EndsWith(".spec.ts", StringComparison.Ordinal)))
            hits.AddRange(WordHits(Path.GetFileName(f), StripTs(File.ReadAllText(f))));
        Assert.True(hits.Count == 0, "REC-53: banned words found:\n" + string.Join("\n", hits));
    }

    [Fact] // REC-53-AC2 control (the scan bites): "The pack is compliant" is reported, a negation too, each listed phrase is caught, a citation-like "Part 11 applies" and "certification" are not
    public void REC53_AC2_Control_GivenPlantedStrings_WhenScanned_ThenReported()
    {
        Assert.NotEmpty(WordHits("planted", "The pack is compliant"));
        Assert.NotEmpty(WordHits("planted", "It does not make your program compliant")); // no negation exception (F1615)
        foreach (var b in Banned) Assert.NotEmpty(WordHits("planted", $"This system {b.ToUpperInvariant()} today"));
        Assert.Empty(WordHits("planted", "Whether Part 11 applies is for your counsel to decide; e-signature certification letter"));
        Assert.Empty(WordHits("planted", "meets Part 11.10 of the outline")); // a section reference is the citation scan's business, not a claim word
        var planted = JsonNode.Parse("""{ "a": "Audit ready in one click", "b": { "citation": "certified by nobody" } }""");
        Assert.Equal(["$.a"], Strings(planted).Where(s => WordHits(s.Path, s.Text).Count > 0).Select(s => s.Path));
    }

    // ============================================================================ G4 content (spec 3.2, 3.4)

    /// <summary>RC2 / spec 3.4: every top-level content key a round claims (R1 to R4); nothing else, nothing missing.</summary>
    public static readonly string[] ContentKeys =
    [
        "citation", "config_lists", "contentStatus", "dashboard_tiles", "effectiveFrom", "identity", "identity_verification_methods", "notices", "pack_settings",
        "qualification_requirements", "record_layouts", "record_types", "releasedOn", "report_definitions", "role_templates", "signature_level_suggestions",
        "signature_meanings", "signature_slot_rules", "signing_statements", "starterLabel", "summary", "unverifiedReason", "version", "visibility_rules",
    ];

    [Fact] // RC2 / spec 3.4 (red first): the content's top-level keys are exactly the claimed inventory (qualification_requirements and dashboard_tiles are R4's; no document_kinds, F1614); the version is semantic and read from the file
    public void REC_R4_Inventory_GivenContent_WhenKeysListed_ThenExactlyClaimed()
    {
        var c = Content();
        Assert.Matches(new Regex(@"^\d+\.\d+\.\d+$"), (string?)c["version"] ?? string.Empty);
        var keys = c.Select(p => p.Key).Order(StringComparer.Ordinal).ToList();
        Assert.True(keys.SequenceEqual(ContentKeys.Order(StringComparer.Ordinal)), $"unclaimed: {string.Join(", ", keys.Except(ContentKeys))}; missing: {string.Join(", ", ContentKeys.Except(keys))}");
    }

    [Fact] // REC-48 / REC-52 / REC-53 (red first, spec 3.2): the six protected settings with their defaults, verb pack_records.administer and a citation
    public void REC_R4_Settings_GivenContent_WhenRead_ThenSixProtectedKeys()
    {
        var c = Content();
        var expect = new (string Key, string Type, string Default)[]
        {
            ("regulated_records.policy_ack_block", "bool", "true"), ("regulated_records.policy_ack_document_kinds", "list", "[\"esign_policy\"]"),
            ("regulated_records.signing_statement_text", "text", "\"\""), ("regulated_records.allow_external_signers_part11", "bool", "false"),
            ("regulated_records.esystem_classification", "choice", "\"not_decided\""), ("regulated_records.esystem_classification_note", "text", "\"\""),
        };
        foreach (var (key, type, def) in expect)
        {
            var s = Item(c, "pack_settings", "key", key);
            Assert.True(s is not null, $"{key} ships");
            Assert.True((string?)s!["type"] == type && (bool?)s["protected"] == true && (string?)s["verb"] == "pack_records.administer" && !string.IsNullOrWhiteSpace((string?)s["citation"]),
                $"{key}: {type}, protected, pack_records.administer, cited: {s.ToJsonString()}");
            Assert.True((s["default"]?.ToJsonString() ?? "\"\"") == def, $"{key} default {def}: {s["default"]?.ToJsonString()}");
        }

        Assert.Equal(["closed", "not_decided", "open"], Objs(c["pack_settings"]).Single(s => (string?)s["key"] == "regulated_records.esystem_classification")["choices"]!.AsArray().Select(x => (string)x!).Order(StringComparer.Ordinal));
        Assert.Equal(2000, (int?)Item(c, "pack_settings", "key", "regulated_records.signing_statement_text")!["max_length"]);
        Assert.Equal(1000, (int?)Item(c, "pack_settings", "key", "regulated_records.esystem_classification_note")!["max_length"]);
    }

    [Fact] // REC-48 / REC-51 / REC-47 (red first; F1614, F1619, RS-2): esign_policy is a Controlled document type value; import_review is a signature meaning; the training type ships warn at signing, cited, with no validity number
    public void REC_R4_Values_GivenContent_WhenRead_ThenPolicyTypeMeaningAndTraining()
    {
        var c = Content();
        var types = Objs(c["config_lists"]).Where(l => (string?)l["extends_list_name"] == "Controlled document type").SelectMany(l => Objs(l["values"])).ToList();
        Assert.Contains(types, v => (string?)v["code"] == "esign_policy");
        Assert.Null(c["document_kinds"]); // SA20: a document_kind_code would make the policy a procedure
        Assert.Contains(Objs(c["signature_meanings"]), m => (string?)m["code"] == "import_review" && (string?)m["label"] == "Review of imported record");
        var training = Objs(c["qualification_requirements"]).Where(q => (string?)q["qualification_type"]?["name"] == "Electronic records and signature training").ToList();
        Assert.True(training.Count >= 1, "one ers_training item at least (spec 3.2)");
        Assert.All(training, q =>
        {
            Assert.Equal("warn", (string?)q["mode"]);
            Assert.Contains("signing", q["check_at"]!.AsArray().Select(x => (string?)x));
            Assert.Contains("11.10(i)", (string?)q["citation"] ?? string.Empty, StringComparison.Ordinal);
            Assert.True(q["qualification_type"]?["max_validity_months"] is null && (bool?)q["qualification_type"]?["requires_expiry"] != true, "no validity number ships (RS-2): " + q.ToJsonString());
        });
    }

    [Fact] // REC-57 (red first, spec 4.8, SA22): the seven report definitions name their sources; three dataset_flag_count tiles on the signers and verification runs reports
    public void REC_R4_Reports_GivenContent_WhenRead_ThenSevenDefinitionsAndThreeTiles()
    {
        var c = Content();
        var expect = new Dictionary<string, string>
        {
            ["regulated_records.awaiting_signature"] = "pack_awaiting_signature", ["regulated_records.signers"] = "pack_signers", ["regulated_records.failed_signings"] = "pack_failed_signings",
            ["regulated_records.credential_events"] = "pack_credential_events", ["regulated_records.access_reviews"] = "pack_access_reviews",
            ["regulated_records.verification_runs"] = "pack_verification_runs", ["regulated_records.inspection_copies"] = "pack_inspection_copies",
            ["regulated_records.signatures_by_signer"] = "pack_signatures",
        };
        foreach (var (code, source) in expect)
            Assert.True((string?)Item(c, "report_definitions", "code", code)?["source"] == source, $"report {code} reads {source}");
        var tiles = Objs(c["dashboard_tiles"]).Select(t => (Code: (string?)t["code"], Kind: (string?)t["measure"]?["kind"], Report: (string?)t["measure"]?["report"], Key: (string?)t["measure"]?["key"])).ToList();
        var expected = new List<(string?, string?, string?, string?)>
        {
            ("regulated_records.last_verification_mismatches", "dataset_flag_count", "regulated_records.verification_runs", "mismatch_count"),
            ("regulated_records.policy_ack_gap", "dataset_flag_count", "regulated_records.signers", "policy_ack_missing"),
            ("regulated_records.training_gap", "dataset_flag_count", "regulated_records.signers", "training_gap"),
        };
        Assert.Equal(expected, tiles.OrderBy(t => t.Code, StringComparer.Ordinal).Select(t => (t.Code, t.Kind, t.Report, t.Key)).ToList());
    }

    [Fact] // REC-53-AC2 / RC2 (red first): the notice system_definitions is a placeholder with two counsel_to_confirm statements citing 11.3(b)(4) and 11.3(b)(9) and no definition text
    public void REC53_GivenContent_WhenDefinitionsNoticeRead_ThenCitationsOnly()
    {
        var notice = Item(Content(), "notices", "code", "regulated_records.system_definitions");
        Assert.True(notice is not null, "notice regulated_records.system_definitions ships");
        Assert.Equal("placeholder", (string?)notice!["text_status"]);
        var statements = Objs(notice["statements"]);
        Assert.Equal(2, statements.Length);
        Assert.All(statements, s => Assert.True((bool?)s["counsel_to_confirm"] == true, "counsel_to_confirm: " + s.ToJsonString()));
        var cited = notice.ToJsonString();
        Assert.Contains("21 CFR 11.3(b)(4)", cited, StringComparison.Ordinal);
        Assert.Contains("21 CFR 11.3(b)(9)", cited, StringComparison.Ordinal);
        Assert.All(Strings(notice), s => Assert.DoesNotContain("environment in which", s.Text, StringComparison.OrdinalIgnoreCase));
        Assert.Empty(Run15RoundR3Tests.WordingFindings(notice)); // no regulation text outside citation (R3 scanner)
    }

    // ============================================================================ G5 public routes (REC-52-AC2)

    /// <summary>G5: the path literal of every mapped route whose statement ends in .Public() (the nearest Map*("...") before the marker).</summary>
    public static List<string> PublicRoutes(string text)
    {
        var t = StripComments(text);
        var routes = new List<string>();
        foreach (Match m in Regex.Matches(t, @"\.Public\(\)"))
        {
            var maps = Regex.Matches(t[..m.Index], @"\.Map(?:Get|Post|Put|Patch|Delete|Methods|Group)\(\s*""([^""]*)""");
            if (maps.Count > 0) routes.Add(maps[^1].Groups[1].Value);
        }

        return routes;
    }

    public static List<string> SigningSegments(IEnumerable<string> routes) =>
        [.. routes.Where(r => r.Split('/', StringSplitOptions.RemoveEmptyEntries).Any(s => s is "sign" or "signatures" or "slots"))];

    [Fact] // REC-52-AC2 (pin): no public route has a sign, signatures or slots path segment
    public void REC52_AC2_GivenApiEndpoints_WhenPublicRoutesScanned_ThenNoSigningSegment()
    {
        var routes = SourceFiles().Where(f => Rel(f).StartsWith("Wrenchwell.Api/", StringComparison.Ordinal)).SelectMany(f => PublicRoutes(File.ReadAllText(f))).ToList();
        Assert.True(routes.Count >= 20 && routes.Contains("/sign-in"), $"detector control: the public routes are found ({routes.Count})");
        var bad = SigningSegments(routes);
        Assert.True(bad.Count == 0, "public routes with a signing segment: " + string.Join(", ", bad));
    }

    [Fact] // REC-52-AC2 control (planted route): a public /pack-records/{id}/signatures route is reported; /auth/sign-in and a signed-in signing route are not
    public void REC52_AC2_Control_GivenPlantedRoute_WhenScanned_ThenReported()
    {
        const string planted = """
            g.MapPost("/sign-in", (Req r) => Results.Ok()).Public();
            g.MapPost("/pack-records/{id:guid}/signatures", (Guid id) => Results.Ok()).Public();
            g.MapPost("/pack-records/{id:guid}/sign", (Guid id) => Results.Ok()).Requires(Areas.PackRecords, Actions.Sign);
            """;
        var routes = PublicRoutes(planted);
        Assert.Equal(["/sign-in", "/pack-records/{id:guid}/signatures"], routes);
        Assert.Equal(["/pack-records/{id:guid}/signatures"], SigningSegments(routes));
    }

    // ============================================================================ G6 schema, seed, events, sources (spec 3.1, 6, 10)

    private static string StripSql(string sql) => Regex.Replace(sql, @"--[^\n]*", string.Empty);

    private static IEnumerable<(string Name, string Text)> Migrations() =>
        Directory.GetFiles(Path.Combine(Src, "Wrenchwell.Data", "Migrations", "Sql"), "M*.sql").Select(f => (Path.GetFileName(f), StripSql(File.ReadAllText(f))));

    [Fact] // REC-48 (red first, spec 3.1): one migration creates app.policy_acknowledgment append-only: FORCE RLS, SELECT and INSERT to ww_app (no UPDATE, no DELETE), the stamp and frozen triggers, unique per person, document and revision
    public void REC48_GivenMigrations_WhenRead_ThenAcknowledgmentTableAppendOnly()
    {
        var m = Migrations().Where(f => Regex.IsMatch(f.Text, @"CREATE TABLE app\.policy_acknowledgment\b")).ToList();
        var t = Assert.Single(m).Text;
        Assert.Matches(@"(?i)ALTER TABLE app\.policy_acknowledgment\s+FORCE ROW LEVEL SECURITY", t);
        Assert.Matches(@"(?i)GRANT\s+SELECT\s*,\s*INSERT\s+ON\s+(TABLE\s+)?app\.policy_acknowledgment\s+TO\s+ww_app", t);
        Assert.DoesNotMatch(@"(?i)GRANT[^;]*(UPDATE|DELETE)[^;]*ON\s+(TABLE\s+)?app\.policy_acknowledgment\b", t);
        Assert.Contains("tg_policy_acknowledgment_stamp", t, StringComparison.Ordinal);
        Assert.Contains("ck_policy_acknowledgment_self", t, StringComparison.Ordinal);
        Assert.Matches(@"(?i)tg_reject_update_delete", t);
        Assert.Matches(@"(?is)UNIQUE\s*\(\s*org_id\s*,\s*user_id\s*,\s*document_id\s*,\s*revision_no\s*\)", t);
    }

    [Fact] // REC-50 (red first, spec 10 M291): one migration adds record_signature.pack_record_addendum_id and restates the subject kind check with pack_record_addendum
    public void REC50_GivenMigrations_WhenRead_ThenAddendumSubjectKind()
    {
        var m = Migrations().Where(f => Regex.IsMatch(f.Text, @"(?is)ALTER TABLE app\.record_signature\b.*ADD COLUMN\s+(IF NOT EXISTS\s+)?pack_record_addendum_id\b")).ToList();
        var t = Assert.Single(m).Text;
        Assert.Contains("'pack_record_addendum'", t, StringComparison.Ordinal);
        Assert.Matches(@"(?i)REFERENCES\s+app\.pack_record_addendum", t);
    }

    [Fact] // REC-48 / spec 6, 10 (red first): the seed registers policy_acknowledgment (purge false); the catalog names the four R4 events
    public void REC_R4_GivenSeedAndCatalog_WhenRead_ThenRegisteredAndCatalogued()
    {
        var seed = File.ReadAllText(Path.Combine(Src, "Wrenchwell.Data", "Seed", "system-seed.json"));
        Assert.Matches(@"(?s)""code""\s*:\s*""policy_acknowledgment""[^}]*""purge""\s*:\s*false", seed);
        var catalog = File.ReadAllText(Path.Combine(RepoRoot, "docs", "audit", "event-catalog.md"));
        foreach (var e in new[] { "identity.policyack.acknowledged", "identity.policyack.refused", "identity.qualification.warning_at_grant", "records.packaddendum.signed" })
        {
            Assert.Equal(3, e.Split('.').Length);
            Assert.Contains($"`{e}`", catalog, StringComparison.Ordinal);
        }
    }

    [Fact] // REC-57 (red first, spec 4.8): the seven row sources are served (PackReportSources.Served) beside R3's pack_signatures
    public void REC57_GivenReportingSources_WhenRead_ThenSevenServed()
    {
        var served = Wrenchwell.Modules.Reporting.PackReportSources.Served;
        Assert.Contains("pack_signatures", served); // detector control (R3)
        foreach (var s in new[] { "pack_awaiting_signature", "pack_signers", "pack_failed_signings", "pack_credential_events", "pack_access_reviews", "pack_verification_runs", "pack_inspection_copies" })
            Assert.Contains(s, served);
    }
}
