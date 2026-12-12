using System.Text.RegularExpressions;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 12 R1c (QA): no machine path reaches a regulated write (S27; SAF-23 AC2, AC6; SAF-24 AC2; forks F522, F548). Rules stay limited to
/// notify, assign, set_field and create_work_order; no import mapping and no AI seam names a regulated write service or entity; no code outside
/// the guard branches on the AI or rule actor next to a regulated write path; document Q&amp;A (AIF-14) is not built, so its limit is recorded,
/// with nothing to enforce yet (F548), and this suite fails the day a Q&amp;A path appears without the guard. Scans are text over backend/src
/// (comments stripped; bin and obj skipped); every scanner has a planted control. These are guards: green before and after R1c unless a
/// path is added.
/// </summary>
public sealed class NoAiPathToRegulatedWritesTests
{
    private static string Src => Path.Combine(RepoPaths.Backend, "src");

    private static readonly string[] Excluded = ["bin", "obj"];

    private static string StripComments(string cs) => Regex.Replace(cs, @"//[^\n]*|/\*.*?\*/", string.Empty, RegexOptions.Singleline);

    private static IEnumerable<string> Files(string root, string pattern = "*.cs") =>
        Directory.EnumerateFiles(root, pattern, SearchOption.AllDirectories)
            .Where(f => !Path.GetRelativePath(root, f).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(s => Excluded.Contains(s, StringComparer.OrdinalIgnoreCase)));

    /// <summary>The regulated write services and entities (pack records and their entries, links and signatures; document revisions; pack flags).</summary>
    public static readonly string[] RegulatedWriteNames =
    [
        "PackRecordService", "RecordSignatureService", "DocumentService", "PackRecordEntry", "PackRecordLink", "PackRecordEntryService", "PackRecordLinkService",
        "RecordSignature", "DocumentRevision", "AssetPackFlag", "LocationPackFlag", "SetPackFlagAsync", "RoleTemplateService",
    ];

    public static List<string> RegulatedReferenceFindings(IEnumerable<(string File, string Text)> files) =>
        [.. files.SelectMany(f => RegulatedWriteNames.Where(n => Regex.IsMatch(StripComments(f.Text), $@"\b{n}\b")).Select(n => $"{f.File} names {n}"))];

    // ------------------------------------------------------------------------------------------- rules

    [Fact] // S27 / SAF-23-AC2: the rule action allow-list is exactly notify, assign, set_field, create_work_order (M055, M057) and no later migration re-defines the action check
    public void S27_GivenMigrations_WhenScanned_ThenRuleActionsStayTheFourKinds()
    {
        var sqlDir = Path.Combine(Src, "Wrenchwell.Data", "Migrations", "Sql");
        var files = Directory.GetFiles(sqlDir, "M*.sql").Select(f => (Name: Path.GetFileName(f), Text: File.ReadAllText(f))).ToList();
        var m055 = files.Single(f => f.Name.StartsWith("M055_", StringComparison.Ordinal)).Text;
        Assert.Contains("'notify','assign','set_field','create_work_order'", m055, StringComparison.Ordinal);
        var later = files.Where(f => int.TryParse(Regex.Match(f.Name, @"^M(\d+)_").Groups[1].Value, out var n) && n > 57)
            .Where(f => Regex.IsMatch(f.Text, @"automation_actions_valid|automation_run_action[^;]*kind", RegexOptions.IgnoreCase)).Select(f => f.Name).ToList();
        Assert.True(later.Count == 0, "migrations after M057 that touch the rule action check: " + string.Join(", ", later));
    }

    [Fact] // S27: the Automation module (and its Contracts) names none of the regulated write services or entities
    public void S27_GivenAutomationModule_WhenScanned_ThenNoRegulatedWriteReference()
    {
        var dirs = Directory.GetDirectories(Src).Where(d => Regex.IsMatch(Path.GetFileName(d), @"^Wrenchwell\.Modules\.Automation(\.Contracts)?$")).ToList();
        Assert.True(dirs.Count >= 1, "detector control: the Automation module is scanned");
        var files = dirs.SelectMany(d => Files(d)).Select(f => (Path.GetRelativePath(Src, f), File.ReadAllText(f))).ToList();
        Assert.NotEmpty(files);
        var found = RegulatedReferenceFindings(files);
        Assert.True(found.Count == 0, string.Join("; ", found));
    }

    // ------------------------------------------------------------------------------------------- imports

    [Fact] // S27 / SAF-24-AC2: no import mapping (every IImportTemplate implementation, the Imports module, and any file that sets the import_batch source) names a regulated write service or entity
    public void S27_GivenImportMappings_WhenScanned_ThenNoRegulatedWriteReference()
    {
        var files = Files(Src).Select(f => (File: Path.GetRelativePath(Src, f), Text: File.ReadAllText(f)))
            .Where(f => !f.File.Contains("Generated", StringComparison.Ordinal))
            .Where(f => Regex.IsMatch(StripComments(f.Text), @"[:,]\s*IImportTemplate\b|\bSource\s*=\s*(""import_batch""|ImportSource\b)")
                        || f.File.StartsWith("Wrenchwell.Modules.Imports", StringComparison.Ordinal)).ToList();
        Assert.True(files.Count >= 8, $"detector control: the import mappings are found ({files.Count})");
        // the shared kernel and the audit module name the source to refuse or record it, never to write a regulated record
        var scanned = files.Where(f => !f.File.StartsWith("Wrenchwell.SharedKernel", StringComparison.Ordinal) && !f.File.StartsWith("Wrenchwell.Modules.Audit", StringComparison.Ordinal)).ToList();
        var found = RegulatedReferenceFindings(scanned);
        Assert.True(found.Count == 0, string.Join("; ", found));
    }

    // ------------------------------------------------------------------------------------------- AI and rule actors

    public static List<string> MachineBranchFindings(IEnumerable<(string File, string Text)> files) =>
        [.. files.Where(f =>
            {
                var t = StripComments(f.Text);
                return Regex.IsMatch(t, @"\bActorKind\.(Ai|Rule)\b") && RegulatedWriteNames.Any(n => Regex.IsMatch(t, $@"\b{n}\b"));
            }).Select(f => f.File)];

    [Fact] // SAF-23-AC6: no file outside the shared kernel branches on the AI or rule actor next to a regulated write path (the guard decides, one place)
    public void SAF23_AC6_GivenSourceTree_WhenScanned_ThenNoAiOrRuleBranchOnRegulatedWrites()
    {
        var files = Files(Src).Where(f => !Path.GetRelativePath(Src, f).StartsWith("Wrenchwell.SharedKernel", StringComparison.Ordinal))
            .Select(f => (Path.GetRelativePath(Src, f), File.ReadAllText(f))).ToList();
        var found = MachineBranchFindings(files);
        Assert.True(found.Count == 0, "files branching on ActorKind.Ai/Rule beside a regulated write: " + string.Join(", ", found));
    }

    [Fact] // SAF-23-AC6 / F548: document Q&A (AIF-14) is not built: no project, folder or type of a question-answering or AI module exists, so the limit is recorded with nothing to enforce yet
    public void SAF23_AC6_GivenRepository_WhenScanned_ThenNoDocumentQaPath_LimitRecordedNothingToEnforceYet()
    {
        var qa = new Regex(@"(?i)(DocumentQa|DocumentQuestion|QuestionAnswer|AnswerService|\bAskAsync\b|Assistant(Service|Endpoints)|ModelGateway\w*Answer|Wrenchwell\.Modules\.(Ai|Assistant|Qa)\b)");
        var dirs = Directory.GetDirectories(Src).Select(Path.GetFileName).Where(d => qa.IsMatch(d!)).ToList();
        Assert.True(dirs.Count == 0, "an AI or Q&A project exists; S27: its answers must quote the current approved revision with a link and the regulated write path must refuse it: " + string.Join(", ", dirs));
        var hits = Files(Src).Select(f => (File: Path.GetRelativePath(Src, f), Text: StripComments(File.ReadAllText(f)))).Where(f => qa.IsMatch(f.Text)).Select(f => f.File).ToList();
        Assert.True(hits.Count == 0, "document Q&A code found (no longer 'limit recorded, nothing to enforce yet'): " + string.Join(", ", hits));
    }

    // ------------------------------------------------------------------------------------------- planted controls

    [Fact] // control: a planted Automation file using PackRecordService or setting a pack flag is reported; a comment is not
    public void Control_GivenPlantedRegulatedReference_WhenScanned_ThenReported()
    {
        Assert.Equal(["a.cs names PackRecordService"], RegulatedReferenceFindings([("a.cs", "private readonly PackRecordService records;")]));
        Assert.Equal(["b.cs names SetPackFlagAsync"], RegulatedReferenceFindings([("b.cs", "await assets.SetPackFlagAsync(id, req, ct);")]));
        Assert.Empty(RegulatedReferenceFindings([("c.cs", "// never call PackRecordService from a rule")]));
        Assert.Empty(RegulatedReferenceFindings([("d.cs", "var view = new PackRecordViewModel();")]));
    }

    [Fact] // control: a planted branch on ActorKind.Ai beside DocumentService is reported; the same branch without a regulated name is not
    public void Control_GivenPlantedMachineBranch_WhenScanned_ThenReported()
    {
        Assert.Equal(["x.cs"], MachineBranchFindings([("x.cs", "class X(DocumentService documents) { async Task M() { if (actor.ActorKind == ActorKind.Ai) await documents.ApproveAsync(id, 2); } }")]));
        Assert.Equal(["y.cs"], MachineBranchFindings([("y.cs", "class Y(DocumentService documents) { bool M(IActorContext a) => a.ActorKind == ActorKind.Rule; }")]));
        Assert.Empty(MachineBranchFindings([("z.cs", "if (actor.ActorKind != ActorKind.Ai) return; RefuseAi();")]));
    }
}
