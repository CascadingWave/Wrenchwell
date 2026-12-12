using System.Text.RegularExpressions;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 18 round R2 (workstream C, E1b; FX18-13..20; rulings F1962-F1967) structural checks, red first (QA). Missing files make a test FAIL
/// with a message. Every scanner has a planted control.
/// S1. FX18-20 docs/install/storage.md names Storage:Provider, AzureBlob, S3 and the verbs files-archive, files-restore, backup-put, backup-get.
/// S2. F1962 docs/licence-register.md has a row for Azure.Storage.Blobs, Azure.Identity and AWSSDK.S3 at the version in Directory.Packages.props.
/// S3. FX18-16 Wrenchwell.Tools Program.cs dispatches "files-archive", "files-restore", "backup-put", "backup-get"; the backup and restore
///     scripts (sh and ps1) branch on WW_Storage__Provider and call backup-put / backup-get (F1966).
/// S4. FX18-13 / FX18-18 deploy/env.example documents WW_Storage__Provider; docs/security/egress.md names the storage endpoint as reached only
///     when Storage:Provider selects it; docs/api/openapi.v1.json carries storageProvider (F1967, OpenAPI appended).
/// S5. FX18-13 secrets: no file under backend/src holds a literal AccountKey= or an AWS access key id (AKIA + 16); planted controls.
/// S6. FX18-19 TenantImport.cs writes no file itself (no File.WriteAllBytes / WriteAllBytesAsync) and reads no Files:Root (F1965).
/// S7. FX18-13 WrenchwellServices.cs requires Files:Root only for the Local provider; LocalFileStore uses StorageKey (no regex of its own).
/// </summary>
public sealed class Run18RoundR2Tests
{
    private static string Src => Path.Combine(RepoPaths.Backend, "src");

    private static string RepoRoot => Path.GetDirectoryName(RepoPaths.Backend)!;

    private static string StripComments(string cs) => Regex.Replace(cs, @"//[^\n]*|/\*.*?\*/", string.Empty, RegexOptions.Singleline);

    private static string ReadOrFail(string path)
    {
        Assert.True(File.Exists(path), $"{Path.GetFileName(path)} exists ({path})");
        return File.ReadAllText(path);
    }

    private static void Names(string text, string what, params string[] names)
    {
        var missing = names.Where(n => !text.Contains(n, StringComparison.Ordinal)).ToList();
        Assert.True(missing.Count == 0, $"{what} names: {string.Join(", ", missing)}");
    }

    // ============================================================================ S1 FX18-20 storage.md

    [Fact] // FX18-20 / S1: docs/install/storage.md exists and names the setting, both cloud providers and the four operator verbs
    public void FX18_20_GivenStorageDoc_WhenRead_ThenNamesSettingProvidersAndVerbs()
    {
        var doc = ReadOrFail(Path.Combine(RepoRoot, "docs", "install", "storage.md"));
        Names(doc, "docs/install/storage.md", "Storage:Provider", "WW_Storage__Provider", "AzureBlob", "S3", "files-archive", "files-restore", "backup-put", "backup-get");
    }

    // ============================================================================ S2 F1962 licence register

    /// <summary>True when a markdown table row's FIRST cell names the package (as a whole token) and the row carries the version.</summary>
    internal static bool RegisterHasRow(string register, string package, string version) =>
        register.Split('\n').Select(l => l.Trim()).Where(l => l.StartsWith('|')).Any(l =>
        {
            var cells = l.Split('|');
            return cells.Length > 2
                && Regex.IsMatch(cells[1], $@"(^|[\s(,]){Regex.Escape(package)}($|[\s),])")
                && cells.Skip(2).Any(c => Regex.IsMatch(c, $@"(^|[^\d.]){Regex.Escape(version)}($|[^\d.])"));
        });

    private static string PropsVersion(string props, string package)
    {
        var m = Regex.Match(props, $@"<PackageVersion\s+Include=""{Regex.Escape(package)}""\s+Version=""([^""]+)""");
        Assert.True(m.Success, $"Directory.Packages.props pins {package}");
        return m.Groups[1].Value;
    }

    [Fact] // F1962 / S2: the three storage SDK packages each have a licence register row at the pinned version
    public void FX18_13_GivenStoragePackages_WhenLicenceRegisterRead_ThenRowAtPinnedVersion()
    {
        var props = ReadOrFail(Path.Combine(RepoPaths.Backend, "Directory.Packages.props"));
        var register = ReadOrFail(Path.Combine(RepoRoot, "docs", "licence-register.md"));
        var missing = new[] { "Azure.Storage.Blobs", "Azure.Identity", "AWSSDK.S3" }
            .Select(p => (p, v: PropsVersion(props, p))).Where(x => !RegisterHasRow(register, x.p, x.v)).Select(x => $"{x.p} {x.v}").ToList();
        Assert.True(missing.Count == 0, "docs/licence-register.md has no row for: " + string.Join(", ", missing));
    }

    [Fact] // S2 scanner control: a planted row at the right version passes; a wrong version, a mention outside the first cell and a prefix name fail
    public void FX18_13_RegisterScannerControl_GivenPlantedRows_WhenScanned_ThenOnlyTheExactRowPasses()
    {
        const string Good = "| Azure.Storage.Blobs | 12.30.2 | blob provider | MIT | 2026-12-08 | yes |";
        Assert.True(RegisterHasRow(Good, "Azure.Storage.Blobs", "12.30.2"));
        Assert.False(RegisterHasRow("| Azure.Storage.Blobs | 12.30.1 | x | MIT | d | yes |", "Azure.Storage.Blobs", "12.30.2"));
        Assert.False(RegisterHasRow("| Azure.Storage.Blobs | 12.30.20 | x | MIT | d | yes |", "Azure.Storage.Blobs", "12.30.2"));
        Assert.False(RegisterHasRow("| Azure.Core | 12.30.2 | used by Azure.Storage.Blobs | MIT | d | yes |", "Azure.Storage.Blobs", "12.30.2"));
        Assert.False(RegisterHasRow("| AWSSDK.S3Control | 4.1.4 | x | Apache-2.0 | d | yes |", "AWSSDK.S3", "4.1.4"));
        Assert.True(RegisterHasRow("| AWSSDK.S3 (+ AWSSDK.Core 4.1.1.3) | 4.1.4 | x | Apache-2.0 | d | yes |", "AWSSDK.S3", "4.1.4"));
    }

    // ============================================================================ S3 FX18-16 tools verbs and scripts

    [Fact] // FX18-16 / S3: Wrenchwell.Tools dispatches the four storage verbs
    public void FX18_16_GivenToolsProgram_WhenRead_ThenDispatchesStorageVerbs()
    {
        var program = StripComments(ReadOrFail(Path.Combine(Src, "Wrenchwell.Tools", "Program.cs")));
        var missing = new[] { "files-archive", "files-restore", "backup-put", "backup-get" }
            .Where(v => !Regex.IsMatch(program, $@"case\s+""{Regex.Escape(v)}""")).ToList();
        Assert.True(missing.Count == 0, "Program.cs has no case for: " + string.Join(", ", missing));
    }

    [Fact] // F1966 / S3: the backup scripts branch on WW_Storage__Provider and put the finished folder with backup-put; the restore scripts use backup-get
    public void FX18_16_GivenBackupAndRestoreScripts_WhenRead_ThenBranchOnProvider()
    {
        var ops = Path.Combine(RepoRoot, "scripts", "ops");
        var problems = new List<string>();
        foreach (var (file, verb) in new[] { ("backup.sh", "backup-put"), ("backup.ps1", "backup-put"), ("restore.sh", "backup-get"), ("restore.ps1", "backup-get") })
        {
            var text = ReadOrFail(Path.Combine(ops, file));
            if (!text.Contains("WW_Storage__Provider", StringComparison.Ordinal)) problems.Add($"{file}: no WW_Storage__Provider branch");
            if (!text.Contains(verb, StringComparison.Ordinal)) problems.Add($"{file}: no {verb}");
            if (!text.Contains("files-archive", StringComparison.Ordinal) && !text.Contains("files-restore", StringComparison.Ordinal)) problems.Add($"{file}: no files-archive / files-restore");
        }

        Assert.True(problems.Count == 0, string.Join("; ", problems));
    }

    // ============================================================================ S4 env.example, egress, OpenAPI

    [Fact] // FX18-13 / S4: deploy/env.example documents WW_Storage__Provider (Local default) and the provider settings by name
    public void FX18_13_GivenEnvExample_WhenRead_ThenStorageProviderDocumented()
    {
        var env = ReadOrFail(Path.Combine(RepoRoot, "deploy", "env.example"));
        Assert.Matches(new Regex(@"(?m)^#?\s*WW_Storage__Provider=(Local)?\s*$"), env);
        Names(env, "deploy/env.example", "WW_Storage__AzureBlob__Container", "WW_Storage__S3__Bucket");
    }

    [Fact] // FX18-13 / S4 (F1963): docs/security/egress.md names the storage endpoint as reached only when Storage:Provider selects it
    public void FX18_13_GivenEgressDoc_WhenRead_ThenStorageEndpointConditionalOnProvider()
    {
        var doc = ReadOrFail(Path.Combine(RepoRoot, "docs", "security", "egress.md"));
        Assert.True(doc.Contains("Storage:Provider", StringComparison.Ordinal) || doc.Contains("WW_Storage__Provider", StringComparison.Ordinal), "egress.md names Storage:Provider");
        Assert.Contains("Blob", doc, StringComparison.Ordinal);
        Assert.Contains("S3", doc, StringComparison.Ordinal);
    }

    [Fact] // FX18-18 / S4 (F1967): the OpenAPI document carries the About view's storageProvider
    public void FX18_18_GivenOpenApi_WhenRead_ThenAboutHasStorageProvider()
    {
        // F1988 (Developer, disclosed): the generated openapi.v1.json carries no response schemas (it is regenerated from the routes and
        // checked by --openapi-check), so the additive AboutView field is recorded where response changes are documented: docs/api/CHANGELOG.md
        var api = ReadOrFail(Path.Combine(RepoRoot, "docs", "api", "CHANGELOG.md"));
        Assert.Contains("storageProvider", api, StringComparison.Ordinal);
    }

    // ============================================================================ S5 secrets in source

    private static readonly Regex AccountKeyLiteral = new(@"AccountKey\s*=", RegexOptions.Compiled);
    private static readonly Regex AwsKeyId = new(@"\bAKIA[0-9A-Z]{16}\b", RegexOptions.Compiled);

    internal static IEnumerable<string> SecretHits(string text) =>
        AccountKeyLiteral.Matches(text).Select(_ => "AccountKey=").Concat(AwsKeyId.Matches(text).Select(_ => "AKIA key id"));

    [Fact] // FX18-13 / S5: no source file under backend/src holds a literal AccountKey= or an AWS access key id
    public void FX18_13_GivenBackendSource_WhenScanned_ThenNoStorageSecretLiteral()
    {
        var hits = new List<string>();
        foreach (var f in Directory.EnumerateFiles(Src, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(Src, f);
            if (rel.Split(Path.DirectorySeparatorChar).Any(p => p is "bin" or "obj")) continue;
            if (Path.GetExtension(f) is not (".cs" or ".json" or ".props" or ".csproj" or ".config" or ".xml" or ".txt" or ".md" or ".sql" or ".yml" or ".yaml" or ".env")) continue;
            hits.AddRange(SecretHits(File.ReadAllText(f)).Select(h => $"{rel}: {h}"));
        }

        Assert.True(hits.Count == 0, "secret-looking literals: " + string.Join("; ", hits.Distinct()));
    }

    [Fact] // S5 scanner control: planted secrets are flagged; the setting names and the FAKE id are not
    public void FX18_13_SecretScannerControl_GivenPlantedValues_WhenScanned_ThenFlagged()
    {
        Assert.NotEmpty(SecretHits("DefaultEndpointsProtocol=https;AccountName=x;AccountKey=abc=="));
        Assert.NotEmpty(SecretHits("var id = \"AKIAABCDEFGHIJKLMNOP\";"));
        Assert.Empty(SecretHits("Storage:AzureBlob:ConnectionStringFile; Storage:S3:AccessKeyIdFile; FAKEKEYID; AKIA-short"));
    }

    // ============================================================================ S6 FX18-19 TenantImport

    [Fact] // FX18-19 / S6 (F1965): TenantImport writes files through IFileStore: no File.WriteAllBytes(Async), no Files:Root
    public void FX18_19_GivenTenantImport_WhenRead_ThenWritesThroughFileStore()
    {
        var code = StripComments(ReadOrFail(Path.Combine(Src, "Wrenchwell.Tools", "TenantImport.cs")));
        Assert.DoesNotMatch(new Regex(@"File\.WriteAllBytes(Async)?\s*\("), code);
        Assert.DoesNotContain("Files:Root", code, StringComparison.Ordinal);
        Assert.Contains("IFileStore", code, StringComparison.Ordinal);
    }

    // ============================================================================ S7 FX18-13 composition root and LocalFileStore

    /// <summary>True when a Files:Root requirement stands on its own (its condition does not mention the provider or Local).</summary>
    internal static bool FilesRootUnconditional(string code)
    {
        foreach (Match m in Regex.Matches(code, @"problems\.Add\(\s*""Files:Root"))
        {
            var start = code.LastIndexOf("if", m.Index, StringComparison.Ordinal);
            var before = code[Math.Max(0, m.Index - 400)..m.Index];
            var condition = start < 0 ? string.Empty : code[start..m.Index];
            var guarded = condition.Contains("Local", StringComparison.Ordinal) || condition.Contains("Provider", StringComparison.Ordinal)
                || Regex.IsMatch(before, @"if\s*\([^)]*(Local|Provider)[^)]*\)\s*\{[^}]*$", RegexOptions.Singleline);
            if (!guarded) return true;
        }

        return false;
    }

    [Fact] // FX18-13 / S7: WrenchwellServices requires Files:Root only when Storage:Provider is Local
    public void FX18_13_GivenWrenchwellServices_WhenRead_ThenFilesRootRequiredOnlyForLocal()
    {
        var code = StripComments(ReadOrFail(Path.Combine(Src, "Wrenchwell.Hosting", "WrenchwellServices.cs")));
        Assert.Contains("Files:Root", code, StringComparison.Ordinal);
        Assert.False(FilesRootUnconditional(code), "Files:Root is still required whatever Storage:Provider is");
    }

    [Fact] // S7 scanner control: today's unconditional line is flagged; a Local-guarded line (inline or in a block) passes
    public void FX18_13_FilesRootScannerControl_GivenPlantedCode_WhenScanned_ThenOnlyUnguardedFlagged()
    {
        Assert.True(FilesRootUnconditional("if (string.IsNullOrWhiteSpace(cfg[\"Files:Root\"])) problems.Add(\"Files:Root (WW_Files__Root)\");"));
        Assert.False(FilesRootUnconditional("if (storage.Provider == StorageProviders.Local && string.IsNullOrWhiteSpace(cfg[\"Files:Root\"])) problems.Add(\"Files:Root (WW_Files__Root)\");"));
        Assert.False(FilesRootUnconditional("if (storage.Provider == StorageProviders.Local)\n{\n    if (string.IsNullOrWhiteSpace(cfg[\"Files:Root\"])) problems.Add(\"Files:Root (WW_Files__Root)\");\n}"));
    }

    [Fact] // FX18-13 / S7: LocalFileStore checks keys with the shared StorageKey rule and declares no regex of its own
    public void FX18_13_GivenLocalFileStore_WhenRead_ThenUsesStorageKey()
    {
        var code = StripComments(ReadOrFail(Path.Combine(Src, "Wrenchwell.Modules.Files", "FileService.cs")));
        var start = code.IndexOf("class LocalFileStore", StringComparison.Ordinal);
        Assert.True(start >= 0, "FileService.cs declares LocalFileStore");
        var next = Regex.Match(code[(start + 1)..], @"\n(public|internal)\s+(sealed\s+|static\s+|partial\s+)*class\s");
        var body = next.Success ? code[start..(start + 1 + next.Index)] : code[start..];
        Assert.Contains("StorageKey.", body, StringComparison.Ordinal);
        Assert.DoesNotContain("GeneratedRegex", body, StringComparison.Ordinal);
        Assert.DoesNotContain("Guid.TryParseExact", body, StringComparison.Ordinal);
    }
}
