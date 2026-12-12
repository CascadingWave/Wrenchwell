using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 15 round R1 (Pack D signature foundation: REC-01 to REC-14; Functional Spec Pack D R1 sections 3, 4, 10, 11) structural checks, red first
/// (QA). Every scanner has a planted control proving it can fail. QA seams (each lives here once; the Developer honours them or raises them at
/// Gate 4):
/// S1. Writers (REC-05-AC3): an object initializer "new RecordSignature { ... }" or "new Signature { ... }" that sets RecordHash is a signature
///     write; it must set MeaningLabel inside the same initializer. In-memory probes without RecordHash (RecordSigning's pending probe) are not writes.
/// S2. Renderers (REC-07-AC3, spec 4.11): a type named SignedRecordRenderers (any Wrenchwell assembly) exposes a public static collection of
///     strings (field or property). A source file that reads RecordSignature or app.record_signature AND the printed name (SignerNamePrinted or
///     signer_name_printed) renders a manifestation: it must also read the meaning (Meaning / meaning / MeaningLabel / meaning_label) and its file
///     name (without .cs) must appear inside one of the list's strings ("pack print: PackRecordPrintService" counts).
/// S3. Content (REC-01, REC-02, spec 3.3): backend/src/Wrenchwell.Packs.Content/regulated_records/regulated_records.pack.json; no regulation
///     section number (NN CFR, 11.x, 117.x) outside a property named citation.
/// S4. Work-order source refusal (REC-13, spec 4.10): RegulatedActorGuard.IsRefusedSource is called inside SignatureService.SignAsync and
///     SignatureService.PreVerifyAsync.
/// S5. Per-type level (REC-03, spec 4.3): SignatureService.PolicyOfAsync takes the subject type and reads CoreSignedKinds.
/// </summary>
public sealed class Run15RoundR1Tests
{
    private static string Src => Path.Combine(RepoPaths.Backend, "src");

    private static string RepoRoot => Path.GetDirectoryName(RepoPaths.Backend)!;

    private static string StripComments(string cs) => Regex.Replace(cs, @"//[^\n]*|/\*.*?\*/", string.Empty, RegexOptions.Singleline);

    private static string StripSql(string sql) => Regex.Replace(sql.Replace("\r\n", "\n", StringComparison.Ordinal), @"--[^\n]*", string.Empty);

    private static readonly string[] Excluded = ["bin", "obj", "Generated", "Migrations"];

    private static List<(string File, string Text)> CsFiles() =>
        [.. Directory.EnumerateFiles(Src, "*.cs", SearchOption.AllDirectories)
            .Where(f => !Path.GetRelativePath(Src, f).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(s => Excluded.Contains(s, StringComparer.OrdinalIgnoreCase)))
            .Select(f => (Path.GetRelativePath(Src, f), File.ReadAllText(f)))];

    /// <summary>The text between the first '{' at or after <paramref name="start"/> and its matching '}'.</summary>
    private static string Block(string text, int start)
    {
        var open = text.IndexOf('{', start);
        if (open < 0) return string.Empty;
        var depth = 0;
        for (var i = open; i < text.Length; i++)
        {
            if (text[i] == '{') depth++;
            else if (text[i] == '}' && --depth == 0) return text[open..(i + 1)];
        }

        return text[open..];
    }

    // ============================================================================ S1: every signature writer sets MeaningLabel (REC-05-AC3)

    private static readonly Regex NewSignature = new(@"\bnew\s+(RecordSignature|Signature)\s*(\r?\n\s*)?\{", RegexOptions.Compiled);

    public static List<string> LabelFindings(IEnumerable<(string File, string Text)> files) =>
        [.. files.SelectMany(f =>
        {
            var text = StripComments(f.Text);
            return NewSignature.Matches(text).Select(m => (m, body: Block(text, m.Index)))
                .Where(x => x.body.Contains("RecordHash", StringComparison.Ordinal) && !Regex.IsMatch(x.body, @"\bMeaningLabel\s*="))
                .Select(x => $"{f.File} ({x.m.Groups[1].Value} at {x.m.Index})");
        })];

    [Fact] // REC-05-AC3 / spec 4.4: every initializer that writes a signature row (sets RecordHash) also sets MeaningLabel (today the four record_signature writers do not)
    public void REC05_AC3_GivenSourceTree_WhenSignatureWritersScanned_ThenEachSetsMeaningLabel()
    {
        var files = CsFiles();
        var writers = files.Where(f => NewSignature.Matches(StripComments(f.Text)).Any(m => Block(StripComments(f.Text), m.Index).Contains("RecordHash", StringComparison.Ordinal))).ToList();
        Assert.True(writers.Count >= 3, $"detector control: the signature writers are found ({writers.Count}: {string.Join(", ", writers.Select(w => w.File))})");
        var missing = LabelFindings(files);
        Assert.True(missing.Count == 0, "signature writers without MeaningLabel: " + string.Join(", ", missing));
    }

    [Fact] // REC-05-AC3 control: a planted writer that omits MeaningLabel is flagged; with it, or a probe without RecordHash, is not; a comment does not count
    public void REC05_AC3_Control_GivenPlantedWriters_WhenScanned_ThenFlagged()
    {
        Assert.Single(LabelFindings([("a.cs", "var s = new RecordSignature\n{\n Id = id, RecordHash = h, Meaning = m,\n};")]));
        Assert.Single(LabelFindings([("b.cs", "var s = new Signature { Id = id, RecordHash = h, // MeaningLabel = x\n };")]));
        Assert.Empty(LabelFindings([("c.cs", "var s = new RecordSignature { Id = id, RecordHash = h, MeaningLabel = label };")]));
        Assert.Empty(LabelFindings([("d.cs", "var pending = new RecordSignature { SignerUserId = me, SlotNo = slotNo };")]));
    }

    // ============================================================================ S2: renderers (REC-07-AC3)

    private static readonly Regex ReadsRecordSignature = new(@"\bRecordSignatures?\b|app\.record_signature\b", RegexOptions.Compiled);
    private static readonly Regex ReadsName = new(@"\bSignerNamePrinted\b|\bsigner_name_printed\b", RegexOptions.Compiled);
    private static readonly Regex ReadsMeaning = new(@"\.Meaning\b|\bMeaningLabel\b|\bmeaning_label\b|\bmeaning\b", RegexOptions.Compiled);

    public static List<string> RendererFindings(IEnumerable<(string File, string Text)> files, IReadOnlyCollection<string> listed) =>
        [.. files.Select(f => (f.File, Text: StripComments(f.Text)))
            .Where(f => ReadsRecordSignature.IsMatch(f.Text) && ReadsName.IsMatch(f.Text))
            .SelectMany(f =>
            {
                var name = Path.GetFileNameWithoutExtension(f.File);
                var hits = new List<string>();
                if (!ReadsMeaning.IsMatch(f.Text)) hits.Add($"{f.File} reads the signer name without the meaning");
                if (!listed.Any(l => l.Contains(name, StringComparison.Ordinal))) hits.Add($"{f.File} is not named in SignedRecordRenderers");
                return hits;
            })];

    private static IReadOnlyCollection<string>? RendererList()
    {
        foreach (var asm in new[] { "Wrenchwell.Modules.Retention.Contracts", "Wrenchwell.Modules.Retention", "Wrenchwell.Modules.Reporting", "Wrenchwell.Modules.Work.Contracts", "Wrenchwell.SharedKernel" })
        {
            try
            {
                Assembly.Load(asm);
            }
            catch (FileNotFoundException)
            {
            }
        }

        var type = AppDomain.CurrentDomain.GetAssemblies().Where(a => a.GetName().Name?.StartsWith("Wrenchwell", StringComparison.Ordinal) == true)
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
            }).FirstOrDefault(t => t.Name == "SignedRecordRenderers");
        if (type is null) return null;
        var values = type.GetFields(BindingFlags.Public | BindingFlags.Static).Select(f => f.GetValue(null))
            .Concat(type.GetProperties(BindingFlags.Public | BindingFlags.Static).Select(p => p.GetValue(null)));
        return [.. values.OfType<IEnumerable<string>>().SelectMany(v => v)];
    }

    [Fact] // REC-07-AC3 / spec 4.11: SignedRecordRenderers lists the renderers; every file that reads a record signature's printed name also reads its meaning and is listed (today the type is absent and the pack print reads the name only)
    public void REC07_AC3_GivenSourceTree_WhenRenderersScanned_ThenEachReadsNameAndMeaningAndIsListed()
    {
        var listed = RendererList();
        Assert.True(listed is not null, "a static type SignedRecordRenderers exists (spec 4.11)");
        Assert.True(listed!.Count >= 4, $"SignedRecordRenderers names the renderers (pack screen, pack print, permit print, packet, single export, work-order screen): {string.Join(", ", listed)}");
        // F1626 (Developer, disclosed): entity definitions in Wrenchwell.Data declare the columns and are not renderers (false positive on Run9Records.cs)
        var files = CsFiles().Where(f => !f.File.StartsWith("Wrenchwell.Data" + Path.DirectorySeparatorChar, StringComparison.Ordinal)).ToList();
        var renderers = files.Where(f => ReadsRecordSignature.IsMatch(StripComments(f.Text)) && ReadsName.IsMatch(StripComments(f.Text))).ToList();
        Assert.Contains(renderers, f => f.File.EndsWith("PackRecordPrintService.cs", StringComparison.Ordinal)); // detector control
        var findings = RendererFindings(files, listed);
        Assert.True(findings.Count == 0, "renderers: " + string.Join("; ", findings));
    }

    [Fact] // REC-07-AC3 control: a planted renderer without the meaning is flagged; an unlisted renderer is flagged; a listed complete one passes; a file without the name is not a renderer
    public void REC07_AC3_Control_GivenPlantedRenderers_WhenScanned_ThenFlagged()
    {
        string[] listed = ["pack print: PackRecordPrintService"];
        Assert.Equal(["PackRecordPrintService.cs reads the signer name without the meaning"],
            RendererFindings([("PackRecordPrintService.cs", "var s = db.Set<RecordSignature>().Select(x => x.SignerNamePrinted);")], listed));
        Assert.Equal(["NewExport.cs is not named in SignedRecordRenderers"],
            RendererFindings([("NewExport.cs", "SELECT signer_name_printed, meaning FROM app.record_signature")], listed));
        Assert.Empty(RendererFindings([("PackRecordPrintService.cs", "db.Set<RecordSignature>().Select(x => new { x.SignerNamePrinted, x.Meaning, x.MeaningLabel });")], listed));
        Assert.Empty(RendererFindings([("Counter.cs", "db.Set<RecordSignature>().CountAsync();")], listed));
    }

    [Fact] // REC-07-AC2 / spec 4.11: the packet's signature section reads meaning_label beside meaning (PacketSafetyKinds)
    public void REC07_AC2_GivenPacketSignatureSection_WhenRead_ThenMeaningLabelColumn()
    {
        var text = StripComments(File.ReadAllText(Path.Combine(Src, "Wrenchwell.Modules.Reporting", "PacketSafetyKinds.cs")));
        Assert.Contains("meaning_label", text, StringComparison.Ordinal);
    }

    // ============================================================================ S3: the content file (REC-01, REC-02)

    private static string ContentPath => Path.Combine(Src, "Wrenchwell.Packs.Content", "regulated_records", "regulated_records.pack.json");

    private static readonly Regex RegulationText = new(@"\b\d{2}\s*CFR\b|(?<![\d.$])11\.\d+|(?<![\d.$])117\.\d+", RegexOptions.Compiled);

    public static List<string> RegulationTextFindings(JsonElement e, string path = "$", string? property = null)
    {
        var hits = new List<string>();
        switch (e.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var p in e.EnumerateObject()) hits.AddRange(RegulationTextFindings(p.Value, $"{path}.{p.Name}", p.Name));
                break;
            case JsonValueKind.Array:
                var i = 0;
                foreach (var item in e.EnumerateArray()) hits.AddRange(RegulationTextFindings(item, $"{path}[{i++}]", property));
                break;
            case JsonValueKind.String:
                if (property != "citation" && RegulationText.IsMatch(e.GetString()!)) hits.Add(path);
                break;
        }

        return hits;
    }

    private static JsonElement Content()
    {
        Assert.True(File.Exists(ContentPath), $"the regulated records content file exists: {Path.GetRelativePath(RepoRoot, ContentPath)} (spec 3.3)");
        using var doc = JsonDocument.Parse(File.ReadAllText(ContentPath));
        var root = doc.RootElement.Clone();
        return root.TryGetProperty("content", out var c) ? c : root;
    }

    private static IEnumerable<JsonElement> Arr(JsonElement e, string key) => e.TryGetProperty(key, out var a) && a.ValueKind == JsonValueKind.Array ? a.EnumerateArray() : [];

    private static string? Str(JsonElement e, string key) => e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    [Fact] // REC-01 / spec 3.3: the content file ships structure only: no regulation section number outside a property named citation
    public void REC01_GivenContentFile_WhenScanned_ThenNoRegulationTextOutsideCitation()
    {
        var content = Content();
        Assert.Contains("CFR", content.GetRawText(), StringComparison.Ordinal); // detector control: the citations name the part
        var hits = RegulationTextFindings(content);
        Assert.True(hits.Count == 0, "regulation text outside a citation: " + string.Join(", ", hits));
    }

    [Fact] // REC-01 control: the scan flags a planted section number in a statement and ignores it inside citation
    public void REC01_Control_GivenPlantedText_WhenScanned_ThenFlagged()
    {
        using var bad = JsonDocument.Parse("""{"notices":[{"citation":"21 CFR 11.1","statements":[{"text":"Under 11.10(a) you must validate."},{"text":"See 21 CFR Part 11."},{"text":"Part 117.3 applies."}]}]}""");
        Assert.Equal(3, RegulationTextFindings(bad.RootElement).Count);
        using var ok = JsonDocument.Parse("""{"notices":[{"citation":"21 CFR 11.1","statements":[{"text":"Whether Part 11 applies to your records is for your counsel to decide."}]}]}""");
        Assert.Empty(RegulationTextFindings(ok.RootElement));
    }

    [Fact] // REC-01-AC1 / spec 3.3: notice regulated_records.scope v1 placeholder with four counsel_to_confirm statements (one in group switch_off) and the six R1 turns_on behaviours
    public void REC01_AC1_GivenContentFile_WhenNoticeRead_ThenStatementsAndBehaviours()
    {
        var notice = Arr(Content(), "notices").SingleOrDefault(n => Str(n, "code") == "regulated_records.scope");
        Assert.True(notice.ValueKind == JsonValueKind.Object, "notice regulated_records.scope");
        Assert.Equal(1, notice.GetProperty("version").GetInt32());
        Assert.Equal("placeholder", Str(notice, "text_status"));
        Assert.Equal("21 CFR 11.1", Str(notice, "citation"));
        var statements = Arr(notice, "statements").ToList();
        Assert.Equal(["applicability_is_yours", "not_compliance_claim", "scope_note", "switch_off_new_only"], statements.Select(s => Str(s, "code")).Order(StringComparer.Ordinal));
        Assert.All(statements, s => Assert.True(s.TryGetProperty("counsel_to_confirm", out var c) && c.ValueKind == JsonValueKind.True, $"{Str(s, "code")} is counsel_to_confirm"));
        Assert.Equal("switch_off", Str(statements.Single(s => Str(s, "code") == "switch_off_new_only"), "group"));
        Assert.Equal(["per_type_signature_level", "signature_content_version", "signature_manifestation", "signature_verify_all", "signing_statement", "view_as_signed"],
            Arr(notice, "turns_on").Select(t => t.ValueKind == JsonValueKind.String ? t.GetString() : Str(t, "code")).Order(StringComparer.Ordinal));
    }

    [Fact] // REC-02 / REC-09 / spec 3.3: signing_statements item default v1 placeholder without body (cited); signature_level_suggestions advise only core kinds or the pack's own types, each cited; signature_meanings carry {code,label} (F1619)
    public void REC02_GivenContentFile_WhenNewKeysRead_ThenShapes()
    {
        var content = Content();
        var statement = Arr(content, "signing_statements").Single(s => Str(s, "code") == "default");
        Assert.Equal(1, statement.GetProperty("version").GetInt32());
        Assert.Equal("placeholder", Str(statement, "text_status"));
        Assert.Equal("21 CFR 11.50", Str(statement, "citation"));
        Assert.False(statement.TryGetProperty("body", out _), "a placeholder statement ships no body");
        var suggestions = Arr(content, "signature_level_suggestions").ToList();
        Assert.Contains(suggestions, s => Str(s, "record_type") == "work_order" && Str(s, "level") == "part11");
        Assert.Contains(suggestions, s => Str(s, "record_type") == "work_order_step");
        Assert.All(suggestions, s => Assert.False(string.IsNullOrWhiteSpace(Str(s, "citation")), "a suggestion is cited"));
        Assert.All(suggestions, s => Assert.Contains(Str(s, "record_type"), Wrenchwell.Modules.Work.Contracts.CoreSignedKinds.SubjectsByRecordType.Keys));
        var meanings = Arr(content, "signature_meanings").Select(m => Str(m, "code")).ToList();
        // Run 15 R4 (disclosed amendment, F1667): later rounds add meanings (F1619 import_review); R1's four stay
        foreach (var code in new[] { "approval", "authorship", "responsibility", "review" }) Assert.Contains(code, meanings);
    }

    [Fact] // REC-02 / spec 3.3: the two new manifest keys are declared and cited (PackManifestKeys, CitedKeys; SA5), so a missing citation is refused at load
    public void REC02_GivenManifestValidation_WhenRead_ThenNewKeysDeclaredAndCited()
    {
        var contracts = string.Concat(Directory.EnumerateFiles(Path.Combine(Src, "Wrenchwell.Packs.Contracts"), "*.cs").Select(File.ReadAllText));
        var cited = Regex.Match(contracts, @"CitedKeys\s*=\s*\[([^\]]*)\]").Groups[1].Value;
        Assert.Contains("\"signing_statements\"", cited, StringComparison.Ordinal);
        Assert.Contains("\"signature_level_suggestions\"", cited, StringComparison.Ordinal);
    }

    // ============================================================================ S4 / S5: work-order signing (REC-13, REC-03)

    private static string SignatureService => StripComments(File.ReadAllText(Path.Combine(Src, "Wrenchwell.Modules.Work", "SignatureService.cs")));

    private static string MethodBody(string text, string signature)
    {
        var at = text.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(at >= 0, $"detector control: {signature} is found");
        return Block(text, at);
    }

    [Theory] // REC-13-AC2 / spec 4.10: the step route (SignAsync) and the closeout path (PreVerifyAsync) refuse a refused source after the person check
    [InlineData("Task<(SignatureView View, bool Replayed)> SignAsync(")]
    [InlineData("Task<VerifiedSigning> PreVerifyAsync(")]
    public void REC13_AC2_GivenSignatureService_WhenSigningPathsRead_ThenSourceRefusalCalled(string signature) =>
        Assert.Contains("RegulatedActorGuard.IsRefusedSource", MethodBody(SignatureService, signature), StringComparison.Ordinal);

    [Fact] // REC-03 / spec 4.3 (SA3): PolicyOfAsync takes the subject type and reads CoreSignedKinds; the wired list is exactly the kinds its callers sign
    public void REC03_GivenSignatureService_WhenPolicyRead_ThenPerTypeLevelByCoreSignedKinds()
    {
        var text = SignatureService;
        Assert.Matches(@"PolicyOfAsync\(\s*string\??\s+subjectType", text);
        Assert.Contains("CoreSignedKinds.", text, StringComparison.Ordinal);
        Assert.DoesNotMatch(@"PolicyOfAsync\(\s*ct\s*\)", text);
        var kinds = StripComments(File.ReadAllText(Path.Combine(Src, "Wrenchwell.Modules.Work.Contracts", "CoreSignedKinds.cs")));
        Assert.DoesNotContain("document_revision\"]", kinds, StringComparison.Ordinal);
        Assert.DoesNotContain("calibration_record\"]", kinds, StringComparison.Ordinal);
    }

    // ============================================================================ REC-12: bulk verify wiring, events, isolation coverage

    [Fact] // REC-12-AC3 / spec 4.9: the nightly job runs the signature verify after the chain verify; Tools audit-verify prints the signature line; the service is ISignatureIntegrity
    public void REC12_AC3_GivenJobsAndTools_WhenRead_ThenSignatureVerifyWired()
    {
        var jobs = StripComments(File.ReadAllText(Path.Combine(Src, "Wrenchwell.Hosting", "OrganizationJobs.cs")));
        Assert.Matches(@"VerifyAllAsync\(|ISignatureIntegrity", jobs);
        var tools = StripComments(File.ReadAllText(Path.Combine(Src, "Wrenchwell.Tools", "OpsCommands.cs")));
        Assert.Matches(@"VerifyAllAsync\(|ISignatureIntegrity", tools);
        Assert.Contains(CsFiles(), f => Regex.IsMatch(StripComments(f.Text), @"\binterface\s+ISignatureIntegrity\b"));
    }

    [Fact] // REC-12 / spec 6: the new event records.signature.verifiedall is in the event catalogue
    public void REC12_GivenEventCatalog_WhenRead_ThenVerifiedAllListed() =>
        Assert.Contains("`records.signature.verifiedall`", File.ReadAllText(Path.Combine(RepoRoot, "docs", "audit", "event-catalog.md")), StringComparison.Ordinal);

    [Fact] // REC-12-AC4 / spec 3.2 / F1601: every Run 15 table is named by an INT/Run15 class with "Isolation" in its name carrying NC1_ and NC2_, and the Run 6 coverage scan reads the Run15 folder
    public void REC12_AC4_GivenRun15Tables_WhenIsolationClassesScanned_ThenCovered()
    {
        var sqlDir = Path.Combine(Src, "Wrenchwell.Data", "Migrations", "Sql");
        var tables = Directory.GetFiles(sqlDir, "M2*.sql").Where(f => string.CompareOrdinal(Path.GetFileName(f), "M264") >= 0)
            .SelectMany(f => Regex.Matches(StripSql(File.ReadAllText(f)), @"CREATE TABLE app\.([a-z_]+) \(").Select(m => m.Groups[1].Value)).Distinct().ToList();
        Assert.Contains("signature_verification_run", tables); // detector control (M265)
        // Disclosed amendment (Run 16 Gate 4, F1877): the table scan is open-ended (M264 onward), so the isolation classes of later runs count too
        // (the Run 16 tables are covered by Run16CostingIsolationTests and Run16InvoiceIsolationTests); the rule is unchanged
        // Run 18 R1 (disclosed amendment, F1975): INT/Run18 joins for the Run 18 table (M294); the rule is unchanged
        var dirs = new[] { "Run15", "Run16", "Run18" }.Select(r => Path.Combine(RepoPaths.Backend, "tests", "Wrenchwell.Tests.Integration", r)).Where(Directory.Exists).ToList();
        var classes = dirs.Count > 0
            ? dirs.SelectMany(d => Directory.GetFiles(d, "*.cs")).Select(File.ReadAllText).Where(t => Regex.IsMatch(t, @"\bclass\s+\w*Isolation\w*\b") && t.Contains("NC1_", StringComparison.Ordinal) && t.Contains("NC2_", StringComparison.Ordinal)).ToList()
            : [];
        var uncovered = tables.Where(t => !classes.Any(c => c.Contains('"' + t + '"', StringComparison.Ordinal))).ToList();
        Assert.True(uncovered.Count == 0, "Run 15 tables without an isolation class: " + string.Join(", ", uncovered));
        Assert.Contains("\"Run15\"", File.ReadAllText(Path.Combine(RepoPaths.Backend, "tests", "Wrenchwell.Tests.Structural", "Run6RoundR1ReportingTests.cs")), StringComparison.Ordinal);
    }

    [Fact] // REC-12 / spec 3.2: M265 creates the run table append-only (FORCE RLS, SELECT and INSERT only, the frozen and truncate triggers); M264 adds the three nullable columns
    public void REC12_GivenMigrations_WhenRead_ThenTableAndColumnsShaped()
    {
        var sqlDir = Path.Combine(Src, "Wrenchwell.Data", "Migrations", "Sql");
        var m265 = Directory.GetFiles(sqlDir, "M265_*.sql").Select(f => StripSql(File.ReadAllText(f))).SingleOrDefault();
        Assert.True(m265 is not null, "M265_*.sql exists");
        Assert.Contains("ALTER TABLE app.signature_verification_run FORCE ROW LEVEL SECURITY", m265, StringComparison.Ordinal);
        Assert.Matches(@"GRANT SELECT, INSERT ON app\.signature_verification_run TO ww_app;", m265);
        Assert.DoesNotMatch(@"GRANT[^;]*(UPDATE|DELETE)[^;]*signature_verification_run", m265);
        Assert.Contains("tg_reject_update_delete", m265, StringComparison.Ordinal);
        Assert.Contains("tg_reject_truncate", m265, StringComparison.Ordinal);
        var m264 = Directory.GetFiles(sqlDir, "M264_*.sql").Select(f => StripSql(File.ReadAllText(f))).SingleOrDefault();
        Assert.True(m264 is not null, "M264_*.sql exists");
        Assert.Matches(@"ALTER TABLE app\.record_signature ADD COLUMN (IF NOT EXISTS )?content_version_id uuid;", m264);
        Assert.Matches(@"ALTER TABLE app\.record_signature ADD COLUMN (IF NOT EXISTS )?meaning_label text;", m264);
        Assert.Matches(@"ALTER TABLE app\.signature ADD COLUMN (IF NOT EXISTS )?content_version_id uuid;", m264);
        Assert.DoesNotMatch(@"(?i)UPDATE\s+app\.(record_signature|signature)\b", m264); // no backfill (frozen tables)
    }

    // ============================================================================ REC-06-AC2: no writer changes a stored signature

    private static readonly Regex SignatureChange = new(@"(?i)\b(UPDATE|DELETE\s+FROM)\s+app\.(record_signature|signature_content|signature_verification_run)\b|Set<(RecordSignature|SignatureContent|SignatureVerificationRun)>\(\)\s*\.\s*(Remove|Update|ExecuteUpdate|ExecuteDelete)", RegexOptions.Compiled);

    public static List<string> SignatureChangeFindings(IEnumerable<(string File, string Text)> files) =>
        [.. files.Where(f => SignatureChange.IsMatch(StripComments(f.Text))).Select(f => f.File)];

    [Fact] // REC-06-AC2: no C# file outside the migrations issues an UPDATE or DELETE of app.record_signature, app.signature_content or app.signature_verification_run
    public void REC06_AC2_GivenSourceTree_WhenScanned_ThenNoSignatureChange()
    {
        var hits = SignatureChangeFindings(CsFiles());
        Assert.True(hits.Count == 0, "files changing a stored signature: " + string.Join(", ", hits));
    }

    [Fact] // REC-06-AC2 control: a planted UPDATE and an EF Remove are flagged; a SELECT is not
    public void REC06_AC2_Control_GivenPlantedChange_WhenScanned_ThenFlagged()
    {
        Assert.Equal(["a.cs"], SignatureChangeFindings([("a.cs", "await Exec(\"UPDATE app.record_signature SET meaning_label = 'x'\");")]));
        Assert.Equal(["b.cs"], SignatureChangeFindings([("b.cs", "db.Set<RecordSignature>().Remove(row);")]));
        Assert.Empty(SignatureChangeFindings([("c.cs", "SELECT meaning_label FROM app.record_signature")]));
    }

    // ============================================================================ no new library (spec 11, 12)

    [Fact] // REC-07 / spec 4.11 and 12: "PDF" is the browser print; no PDF or rendering library is referenced
    public void REC07_GivenPackages_WhenRead_ThenNoPdfLibrary()
    {
        var props = File.ReadAllText(Path.Combine(RepoPaths.Backend, "Directory.Packages.props"));
        foreach (var lib in new[] { "QuestPDF", "PdfSharp", "itext", "iText7", "DinkToPdf", "PuppeteerSharp", "Syncfusion", "PDFsharp", "IronPdf" })
            Assert.DoesNotContain(lib, props, StringComparison.OrdinalIgnoreCase);
    }
}
