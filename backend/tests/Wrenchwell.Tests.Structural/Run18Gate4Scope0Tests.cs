using System.Text.RegularExpressions;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 18 Gate 4 scope 0 fixes after code review pass 3 (head e99f2c02), structural layer. QA, red first; the Developer fixes afterwards.
/// S1 scripts/ops/backup.sh: when the row counts changed during pg_dump, rowcounts.before.tsv stays in the folder, so it must be added to LISTED
///    (the SHA256SUMS list) when present, after the base LISTED assignment and before SHA256SUMS is written (otherwise backup-get refuses the
///    stored backup forever: an unlisted file). Accepted: `[ ! -f "$DIR/rowcounts.before.tsv" ] || LISTED="$LISTED rowcounts.before.tsv"`, the
///    `[ -f ... ] &amp;&amp;` / `if [ -f ... ]; then` forms, or a guard on COUNTS_STABLE. Unconditional listing is refused (the file is removed when
///    the counts are equal). The StorageMaintenance round trip is in Run18Gate4Scope0IntegrationTests (green: it cannot show the script fix).
/// S2 deploy/aws/install.sh / install.ps1: the rerun secret check captures stderr of get-secret-value (no 2&gt;/dev/null, 2&gt;$null or
///    &gt;/dev/null 2&gt;&amp;1), tests for ResourceNotFoundException before a password is generated, and otherwise fails naming the secret (the
///    loop variable, or $1 in a helper). The behaviour is executed by scripts/ops/tests/scope0-r18.test.mjs (faked aws).
/// S3 scripts/ops/restore.sh reuse branch (`if [ -d "$FROM/$FROM_STORE" ]`): the branch, or a function it calls (restore.sh or lib/common.sh,
///    transitively), checks every SHA256SUMS line with one pattern of 64 hex digits, two spaces and a plain file name class (A-Za-z0-9._-), and
///    checks for files SHA256SUMS does not list (a loop over the folder, find, ls or comm, with SHA256SUMS and a failure within 8 lines).
/// S4 deploy/aws/install.ps1: the -target `aws_ecs_task_definition.app["tools"]` reaches terraform on 5.1 and 7.3+: either (a) the target call
///    uses --%, (b) `$PSNativeCommandArgumentPassing = 'Legacy'` is set before the first target and the escaped form [\"tools\"] is used, or
///    (c) a condition on $PSVersionTable / $PSNativeCommandArgumentPassing chooses between the escaped form and the plain form ['...["tools"]'
///    or [`"tools`"]].
/// S5 IntakeLinkService.ExpireDueAsync: the raw UPDATE of app.intake_link_qr_once names org_id (org_id = {..} / IN / = ANY).
/// S6 deploy/aws/iam.tf: a statement whose Resource is the backups bucket objects (store["backups"].arn}/*) allows s3:AbortMultipartUpload.
/// Every scanner answers its problems (empty = fine) and has planted controls: today's form is reported, a fixed form passes.
/// </summary>
public sealed class Run18Gate4Scope0Tests
{
    private static string RepoRoot => Path.GetDirectoryName(RepoPaths.Backend)!;

    private static string Read(params string[] parts)
    {
        var path = Path.Combine([RepoRoot, .. parts]);
        Assert.True(File.Exists(path), $"{string.Join('/', parts)} exists");
        return Run18RoundR4KitTests.N(File.ReadAllText(path));
    }

    private static string Problems(List<string> p) => p.Count == 0 ? "(none)" : string.Join("; ", p);

    private static string Cut(string l) => l.Trim()[..Math.Min(100, l.Trim().Length)];

    private static int Indent(string l) => l.Length - l.TrimStart().Length;

    private static List<string> Sh(string script) => Run18Gate4KitTests.CodeLines(Run18RoundR4KitTests.NoComments(script));

    private static bool Fails(string l) => Regex.IsMatch(l, @"\b(fail|die|throw)\b|\bexit\s+[1-9]|\breturn\s+[1-9]");

    // ============================================================================ S1 backup.sh lists rowcounts.before.tsv when present

    internal static List<string> RowcountsBeforeProblems(string backup)
    {
        var code = Sh(backup);
        var write = code.FindIndex(l => Regex.IsMatch(l, @">\s*""?\$\{?DIR\}?/SHA256SUMS""?"));
        if (write < 0) return ["backup.sh: no line writing $DIR/SHA256SUMS"];
        var baseAt = code.FindIndex(l => Regex.IsMatch(l, @"^\s*LISTED=""database\.dump"));
        if (baseAt < 0) return ["backup.sh: no base LISTED=\"database.dump ...\" assignment"];
        if (code[baseAt].Contains("rowcounts.before.tsv", StringComparison.Ordinal))
        {
            return ["backup.sh: rowcounts.before.tsv is listed unconditionally (it is removed when the counts are equal, so SHA256SUMS would fail)"];
        }

        for (var i = baseAt + 1; i < write; i++)
        {
            var l = code[i];
            if (!l.Contains("rowcounts.before.tsv", StringComparison.Ordinal) || !Regex.IsMatch(l, @"\bLISTED=""?\$\{?LISTED\b")) continue;
            if (Regex.IsMatch(l, @"(\[\s*!?\s*-[fes]\s+""?\$\{?DIR\}?/rowcounts\.before\.tsv|test\s+!?\s*-[fes]|COUNTS_STABLE)")) return [];
            var guarded = Enumerable.Range(Math.Max(baseAt, i - 5), i - Math.Max(baseAt, i - 5))
                .Any(g => Regex.IsMatch(code[g], @"^\s*(if|elif)\b.*(rowcounts\.before\.tsv|COUNTS_STABLE)") && Indent(code[g]) < Indent(l));
            if (guarded) return [];
            return [$"backup.sh: rowcounts.before.tsv is added to LISTED without checking the file is there: {Cut(l)}"];
        }

        return ["backup.sh: rowcounts.before.tsv (kept when the row counts changed during pg_dump) is never added to LISTED before SHA256SUMS is written, so backup-put uploads an unlisted file and backup-get refuses the backup"];
    }

    private const string PlantedS1Bad = """
        if cmp -s "$DIR/rowcounts.before.tsv" "$DIR/rowcounts.tsv"; then
          COUNTS_STABLE=true
          rm -f -- "$DIR/rowcounts.before.tsv"
        else
          COUNTS_STABLE=false
        fi
        LISTED="database.dump files.tar keys.tar rowcounts.tsv migrations.txt config-inventory.txt missing-files.txt manifest.json"
        [ ! -f "$DIR/provider-missing-files.txt" ] || LISTED="$LISTED provider-missing-files.txt"
        ( cd -- "$DIR" && for f in $LISTED; do
            printf '%s  %s\n' "$(sha256_of "$f")" "$f"; done ) > "$DIR/SHA256SUMS" || die "writing SHA256SUMS failed"
        """;

    private static readonly string PlantedS1Good = PlantedS1Bad.Replace(
        "[ ! -f \"$DIR/provider-missing-files.txt\" ] || LISTED=\"$LISTED provider-missing-files.txt\"\n",
        "[ ! -f \"$DIR/provider-missing-files.txt\" ] || LISTED=\"$LISTED provider-missing-files.txt\"\n[ ! -f \"$DIR/rowcounts.before.tsv\" ] || LISTED=\"$LISTED rowcounts.before.tsv\"\n",
        StringComparison.Ordinal);

    [Fact] // S1: backup.sh adds rowcounts.before.tsv to LISTED when the file is there (row counts changed during pg_dump)
    public void S1_GivenBackupScript_WhenScanned_ThenRowcountsBeforeListedWhenPresent()
    {
        var p = RowcountsBeforeProblems(Read("scripts", "ops", "backup.sh"));
        Assert.True(p.Count == 0, Problems(p));
    }

    [Fact] // S1 controls
    public void S1_Control_GivenPlantedBackup_WhenScanned_ThenBadReportedGoodPassed()
    {
        Assert.Contains(RowcountsBeforeProblems(PlantedS1Bad), p => p.Contains("never added", StringComparison.Ordinal));
        Assert.Equal("(none)", Problems(RowcountsBeforeProblems(PlantedS1Good)));
        Assert.Equal("(none)", Problems(RowcountsBeforeProblems(PlantedS1Bad.Replace("( cd --", "if [ \"$COUNTS_STABLE\" = false ]; then\n  LISTED=\"$LISTED rowcounts.before.tsv\"\nfi\n( cd --", StringComparison.Ordinal))));
        Assert.Contains(RowcountsBeforeProblems(PlantedS1Bad.Replace("( cd --", "LISTED=\"$LISTED rowcounts.before.tsv\"\n( cd --", StringComparison.Ordinal)), p => p.Contains("without checking", StringComparison.Ordinal));
        Assert.Contains(RowcountsBeforeProblems(PlantedS1Bad.Replace("manifest.json\"\n", "manifest.json rowcounts.before.tsv\"\n", StringComparison.Ordinal)), p => p.Contains("unconditionally", StringComparison.Ordinal));
        // added BEFORE the base assignment (overwritten by it) does not count
        Assert.NotEmpty(RowcountsBeforeProblems(PlantedS1Bad.Replace("  COUNTS_STABLE=false\n", "  COUNTS_STABLE=false\n  [ ! -f \"$DIR/rowcounts.before.tsv\" ] || LISTED=\"$LISTED rowcounts.before.tsv\"\n", StringComparison.Ordinal)));
    }

    // ============================================================================ S2 install scripts: only ResourceNotFoundException means "no password stored"

    internal static List<string> SecretReadProblems(string script, string name, bool ps1)
    {
        var code = ps1 ? Run18Gate4KitTests.CodeLines(script) : Sh(script);
        var get = code.FindIndex(l => l.Contains("get-secret-value", StringComparison.Ordinal));
        if (get < 0) return [$"{name}: no aws secretsmanager get-secret-value"];
        var problems = new List<string>();
        if (Regex.IsMatch(code[get], @"2>\s*/dev/null|2>\s*\$null|&>\s*/dev/null|>\s*/dev/null\s+2>&1|\*>\s*\$null"))
        {
            problems.Add($"{name}: the get-secret-value error is thrown away (stderr to null), so ANY failure reads as \"no password stored\": {Cut(code[get])}");
        }

        // the window: inside a helper function, its body; else from the get line to the password generation
        var fns = Run18Gate4Orch2Tests.Functions(code, ps1);
        var holder = fns.Where(f => f.Value.Start <= get && get <= f.Value.End).Select(f => f.Value).Cast<(int Start, int End)?>().FirstOrDefault();
        var gen = code.FindIndex(get, l => Regex.IsMatch(l, @"\bnew_password\b|Get-RandomPassword|NewPassword") && !Regex.IsMatch(l, @"^\s*(function\b|\w+\s*\(\)\s*\{)"));
        var (from, to) = holder is { } h ? (h.Start, h.End) : (get, gen < 0 ? Math.Min(code.Count - 1, get + 12) : gen);
        var window = Enumerable.Range(from, to - from + 1).Select(i => code[i]).ToList();
        if (!window.Any(l => l.Contains("ResourceNotFoundException", StringComparison.Ordinal)))
        {
            problems.Add($"{name}: the rerun secret check does not test the error for ResourceNotFoundException before generating a password");
        }

        var loopVar = Enumerable.Range(0, get + 1).Reverse().Select(i => Regex.Match(code[i], ps1 ? @"foreach\s*\(\s*\$(\w+)\s+in\b" : @"^\s*for\s+(\w+)\s+in\b")).FirstOrDefault(m => m.Success)?.Groups[1].Value;
        var names = new List<string> { "$1", "${1}" };
        if (loopVar is not null) names.AddRange([$"${loopVar}", $"${{{loopVar}}}", $"$({loopVar})"]);
        if (!window.Any(l => Fails(l) && names.Any(n => l.Contains(n, StringComparison.Ordinal))))
        {
            problems.Add($"{name}: another get-secret-value error does not stop the script naming the secret (fail/die/throw/exit with the secret name)");
        }

        return problems;
    }

    private const string PlantedS2ShBad = """
        for n in $NAMES; do
          if aws secretsmanager get-secret-value --region "$REGION" --secret-id "$(out secret_ids "$n")" --query VersionId --output text >/dev/null 2>&1; then
            echo "  $n is already stored: kept"; continue
          fi
          new_password > "$TMP/$n"
          aws secretsmanager put-secret-value --region "$REGION" --secret-id "$(out secret_ids "$n")" --secret-string "file://$TMP/$n" >/dev/null || fail "put-secret-value $n"
        done
        """;

    private const string PlantedS2ShGood = """
        for n in $NAMES; do
          if ERR=$(aws secretsmanager get-secret-value --region "$REGION" --secret-id "$(out secret_ids "$n")" --query VersionId --output text 2>&1 >/dev/null); then
            echo "  $n is already stored: kept"; continue
          fi
          case "$ERR" in
            *ResourceNotFoundException*) ;;
            *) fail "could not read secret $n (not ResourceNotFoundException); nothing was generated" ;;
          esac
          new_password > "$TMP/$n"
          aws secretsmanager put-secret-value --region "$REGION" --secret-id "$(out secret_ids "$n")" --secret-string "file://$TMP/$n" >/dev/null || fail "put-secret-value $n"
        done
        """;

    private const string PlantedS2Ps1Bad = """
            foreach ($n in $names) {
                & aws secretsmanager get-secret-value --region $region --secret-id $out.secret_ids.value.$n --query VersionId --output text 2>$null | Out-Null
                if ($LASTEXITCODE -eq 0) { Write-Output "  $n is already stored: kept"; continue }
                Write-PrivateFile "$tmp\$n" (Get-RandomPassword)
            }
        """;

    private const string PlantedS2Ps1Good = """
            foreach ($n in $names) {
                $err = & aws secretsmanager get-secret-value --region $region --secret-id $out.secret_ids.value.$n --query VersionId --output text 2>&1 | Out-String
                if ($LASTEXITCODE -eq 0) { Write-Output "  $n is already stored: kept"; continue }
                if ($err -notmatch 'ResourceNotFoundException') { throw "could not read secret $n (not ResourceNotFoundException); nothing was generated" }
                Write-PrivateFile "$tmp\$n" (Get-RandomPassword)
            }
        """;

    [Fact] // S2: the AWS install scripts generate a password only when get-secret-value fails with ResourceNotFoundException; any other error stops, naming the secret
    public void S2_GivenAwsInstallScripts_WhenScanned_ThenOnlyResourceNotFoundGenerates()
    {
        var p = SecretReadProblems(Read("deploy", "aws", "install.sh"), "aws/install.sh", ps1: false)
            .Concat(SecretReadProblems(Read("deploy", "aws", "install.ps1"), "aws/install.ps1", ps1: true)).ToList();
        Assert.True(p.Count == 0, Problems(p));
    }

    [Fact] // S2 controls
    public void S2_Control_GivenPlantedSecretChecks_WhenScanned_ThenBadReportedGoodPassed()
    {
        var shBad = SecretReadProblems(PlantedS2ShBad, "bad sh", ps1: false);
        Assert.Equal(3, shBad.Count);
        Assert.Equal(3, SecretReadProblems(PlantedS2Ps1Bad, "bad ps1", ps1: true).Count);
        Assert.Equal("(none)", Problems(SecretReadProblems(PlantedS2ShGood, "good sh", ps1: false)));
        Assert.Equal("(none)", Problems(SecretReadProblems(PlantedS2Ps1Good, "good ps1", ps1: true)));
        // a failure that does not name the secret is reported
        Assert.Contains(SecretReadProblems(PlantedS2ShGood.Replace("could not read secret $n", "could not read a secret", StringComparison.Ordinal), "unnamed", ps1: false),
            p => p.Contains("naming the secret", StringComparison.Ordinal));
        // a helper function holding the check is accepted
        const string helper = """
            secret_state() {
              ERR=$(aws secretsmanager get-secret-value --region "$REGION" --secret-id "$(out secret_ids "$1")" --query VersionId --output text 2>&1 >/dev/null) && { echo stored; return 0; }
              case "$ERR" in *ResourceNotFoundException*) echo absent ;; *) fail "could not read secret $1" ;; esac
            }
            for n in $NAMES; do
              [ "$(secret_state "$n")" = absent ] || continue
              new_password > "$TMP/$n"
            done
            """;
        Assert.Equal("(none)", Problems(SecretReadProblems(helper, "helper", ps1: false)));
    }

    // ============================================================================ S3 restore.sh reuse branch checks like backup-get

    private static readonly Regex SumsLine = new(
        @"(\[0-9a-fA-F\]|\[0-9A-Fa-f\]|\[0-9a-f\]|\[a-f0-9\]|\[a-fA-F0-9\]|\[\[:xdigit:\]\])\s*\\?\{64\\?\}( {2}|\\s\\s|\\s\{2\}| \\?\{2\\?\}|\[ \]\\?\{2\\?\}).*(A-Za-z0-9\._-|A-Za-z0-9_\.-|A-Za-z0-9\\\._-|-A-Za-z0-9\._|\[:alnum:\]\._-)");

    internal static List<string> ReuseBranchProblems(string restore, string common)
    {
        var lib = Sh(common);
        var rs = Sh(restore);
        var code = lib.Concat(rs).ToList();
        var at = code.FindIndex(lib.Count, l => Regex.IsMatch(l, @"^\s*if\s+\[\s+-d\s+""\$\{?FROM\}?/\$\{?FROM_STORE\}?""\s+\]"));
        if (at < 0) return ["restore.sh: no reuse branch `if [ -d \"$FROM/$FROM_STORE\" ]`"];
        var end = code.FindIndex(at + 1, l => Indent(l) == Indent(code[at]) && Regex.IsMatch(l, @"^\s*(else|elif|fi)\b"));
        if (end < 0) end = code.Count;
        var branch = Enumerable.Range(at, end - at).ToList();
        var fns = Run18Gate4Orch2Tests.Functions(code, ps1: false);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var lines = new List<int>(branch);
        for (var k = 0; k < lines.Count; k++)
        {
            foreach (var (fn, (s, e)) in fns)
            {
                if (seen.Contains(fn) || !Regex.IsMatch(code[lines[k]], $@"(?<![\w-]){Regex.Escape(fn)}(?![\w-])") || (lines[k] >= s && lines[k] <= e && lines[k] == s)) continue;
                seen.Add(fn);
                lines.AddRange(Enumerable.Range(s, e - s + 1));
            }
        }

        var text = lines.Distinct().Order().Select(i => code[i]).ToList();
        var problems = new List<string>();
        if (!text.Any(l => SumsLine.IsMatch(l)))
        {
            problems.Add("restore.sh reuse branch: no check that every SHA256SUMS line is 64 hex digits, two spaces and a plain file name [A-Za-z0-9._-]+ (backup-get's rule)");
        }

        var unlisted = Enumerable.Range(0, text.Count).Any(i =>
            Regex.IsMatch(text[i], @"^\s*for\s+\w+\s+in\s+.*\*|\bfind\s+|\bls\s+|\bcomm\s+")
            && Enumerable.Range(i, Math.Min(9, text.Count - i)).Any(j => text[j].Contains("SHA256SUMS", StringComparison.Ordinal))
            && Enumerable.Range(i, Math.Min(9, text.Count - i)).Any(j => Fails(text[j])));
        if (!unlisted) problems.Add("restore.sh reuse branch: no check for files in the folder that SHA256SUMS does not list (backup-get refuses unlisted files)");
        return problems;
    }

    private const string PlantedS3Bad = """
        if [ -n "${FROM_STORE:-}" ]; then
          if [ -d "$FROM/$FROM_STORE" ]; then
            if [ -f "$FROM/$FROM_STORE/SHA256SUMS" ] && sha256_check "$FROM/$FROM_STORE" >/dev/null 2>&1; then
              log "reused"
            else
              die "does not verify"
            fi
          else
            tools "$DATABASE" backup-get --name "$FROM_STORE" --to "$(tools_path "$FROM")" || die "backup-get failed"
          fi
        fi
        """;

    private const string PlantedS3Common = """
        sha256_check() {
          ( cd -- "$1" && sha256sum -c SHA256SUMS )
        }
        die() { echo "ERROR: $*"; exit 1; }
        """;

    private const string PlantedS3CommonGood = PlantedS3Common + """

        # strict_sums <folder>: backup-get's rules
        strict_sums() {
          grep -Evq '^[0-9a-fA-F]{64}  [A-Za-z0-9._-]+$' "$1/SHA256SUMS" && return 1
          for f in "$1"/*; do
            n=$(basename -- "$f")
            [ "$n" = SHA256SUMS ] && continue
            grep -q "  $n\$" "$1/SHA256SUMS" || return 1
          done
          return 0
        }
        """;

    private static readonly string PlantedS3Good = PlantedS3Bad.Replace("&& sha256_check \"$FROM/$FROM_STORE\" >/dev/null 2>&1; then",
        "&& strict_sums \"$FROM/$FROM_STORE\" && sha256_check \"$FROM/$FROM_STORE\" >/dev/null 2>&1; then", StringComparison.Ordinal);

    [Fact] // S3: the restore.sh --from-store reuse branch applies backup-get's checks (well-formed SHA256SUMS lines, no unlisted file)
    public void S3_GivenRestoreScript_WhenReuseBranchScanned_ThenBackupGetChecksApplied()
    {
        var p = ReuseBranchProblems(Read("scripts", "ops", "restore.sh"), Read("scripts", "ops", "lib", "common.sh"));
        Assert.True(p.Count == 0, Problems(p));
    }

    [Fact] // S3 controls
    public void S3_Control_GivenPlantedRestore_WhenScanned_ThenBadReportedGoodPassed()
    {
        Assert.Equal(2, ReuseBranchProblems(PlantedS3Bad, PlantedS3Common).Count);
        Assert.Equal("(none)", Problems(ReuseBranchProblems(PlantedS3Good, PlantedS3CommonGood)));
        // the strict function defined but not called from the reuse branch does not count
        Assert.Equal(2, ReuseBranchProblems(PlantedS3Bad, PlantedS3CommonGood).Count);
        // the checks only in the backup-get (else) branch do not count
        var elseOnly = PlantedS3Bad.Replace("tools \"$DATABASE\" backup-get", "strict_sums \"$FROM\" || die \"x\"\n    tools \"$DATABASE\" backup-get", StringComparison.Ordinal);
        Assert.Equal(2, ReuseBranchProblems(elseOnly, PlantedS3CommonGood).Count);
        // inline form
        var inline = PlantedS3Bad.Replace("      log \"reused\"\n",
            "      grep -Evq '^[0-9a-f]{64}  [A-Za-z0-9._-]+$' \"$FROM/$FROM_STORE/SHA256SUMS\" && die \"malformed SHA256SUMS line\"\n      for f in \"$FROM/$FROM_STORE\"/*; do\n        b=$(basename -- \"$f\"); [ \"$b\" = SHA256SUMS ] && continue\n        grep -q \"  $b\\$\" \"$FROM/$FROM_STORE/SHA256SUMS\" || die \"$b is not listed in SHA256SUMS\"\n      done\n      log \"reused\"\n", StringComparison.Ordinal);
        Assert.Equal("(none)", Problems(ReuseBranchProblems(inline, PlantedS3Common)));
    }

    // ============================================================================ S4 install.ps1 -target quoting on 5.1 and 7.3+

    internal static List<string> TargetQuotingProblems(string ps1)
    {
        var code = Run18Gate4KitTests.CodeLines(ps1);
        var forms = code.Select((l, i) => (l, i)).Where(x => x.l.Contains("aws_ecs_task_definition.app[", StringComparison.Ordinal)).ToList();
        if (forms.Count == 0) return ["install.ps1: no aws_ecs_task_definition.app[...] target"];
        var first = forms[0].i;
        bool Escaped(string l) => Regex.IsMatch(l, @"app\[\\""tools\\""\]|app\[\\\\`""tools\\\\`""\]");
        bool Plain(string l) => Regex.IsMatch(l, @"'[^']*app\[""tools""\][^']*'|app\[`""tools`""\]");
        if (forms.Any(f => f.l.Contains("--%", StringComparison.Ordinal))) return [];
        var legacy = code.FindIndex(l => Regex.IsMatch(l, @"\$PSNativeCommandArgumentPassing\s*=\s*['""]Legacy['""]"));
        if (legacy >= 0 && legacy < first && forms.All(f => Escaped(f.l))) return [];
        var chooses = code.Any(l => Regex.IsMatch(l, @"\$PSVersionTable|\$PSNativeCommandArgumentPassing") && Regex.IsMatch(l, @"\bif\b|-ge\b|-gt\b|-lt\b|-eq\b|-ne\b|\?"));
        if (chooses && forms.Any(f => Escaped(f.l)) && forms.Any(f => Plain(f.l))) return [];
        return [$"install.ps1: the -target form is not chosen for the PowerShell version ([\\\"tools\\\"] is right on 5.1 but reaches terraform as [\\\"tools\\\"] on 7.3+ Standard argument passing): {Cut(forms[0].l)}"];
    }

    private const string PlantedS4Bad = """
            if ($appsExist) {
                Invoke-Checked terraform ($tf + @('plan', '-input=false', "-var-file=$varPath", '-var', 'enable_apps=true', '-target=aws_ecs_task_definition.app[\"tools\"]', "-out=$tmp\tools.plan"))
            }
        """;

    private const string PlantedS4GoodChoose = """
            # 5.1 (and 7.x Legacy) pass the argument as written; 7.3+ Standard escapes embedded quotes itself
            $toolsTarget = if ($PSVersionTable.PSVersion.Major -ge 7 -and $PSNativeCommandArgumentPassing -ne 'Legacy') { '-target=aws_ecs_task_definition.app["tools"]' } else { '-target=aws_ecs_task_definition.app[\"tools\"]' }
            if ($appsExist) {
                Invoke-Checked terraform ($tf + @('plan', '-input=false', "-var-file=$varPath", '-var', 'enable_apps=true', $toolsTarget, "-out=$tmp\tools.plan"))
            }
        """;

    private const string PlantedS4GoodLegacy = """
            $PSNativeCommandArgumentPassing = 'Legacy'
            if ($appsExist) {
                Invoke-Checked terraform ($tf + @('plan', '-input=false', "-var-file=$varPath", '-var', 'enable_apps=true', '-target=aws_ecs_task_definition.app[\"tools\"]', "-out=$tmp\tools.plan"))
            }
        """;

    [Fact] // S4: install.ps1 passes the tools -target correctly on Windows PowerShell 5.1 and PowerShell 7.3+
    public void S4_GivenAwsInstallPs1_WhenScanned_ThenTargetQuotingFitsBothPowerShells()
    {
        var p = TargetQuotingProblems(Read("deploy", "aws", "install.ps1"));
        Assert.True(p.Count == 0, Problems(p));
    }

    [Fact] // S4 controls
    public void S4_Control_GivenPlantedTargets_WhenScanned_ThenBadReportedGoodPassed()
    {
        Assert.NotEmpty(TargetQuotingProblems(PlantedS4Bad));
        Assert.Equal("(none)", Problems(TargetQuotingProblems(PlantedS4GoodChoose)));
        Assert.Equal("(none)", Problems(TargetQuotingProblems(PlantedS4GoodLegacy)));
        Assert.Equal("(none)", Problems(TargetQuotingProblems(PlantedS4Bad.Replace("Invoke-Checked terraform ($tf + @(", "& terraform --% ", StringComparison.Ordinal))));
        // the plain form alone breaks 5.1; a Legacy line AFTER the target does not count
        Assert.NotEmpty(TargetQuotingProblems(PlantedS4Bad.Replace("app[\\\"tools\\\"]", "app[\"tools\"]", StringComparison.Ordinal)));
        Assert.NotEmpty(TargetQuotingProblems(PlantedS4Bad + "\n$PSNativeCommandArgumentPassing = 'Legacy'\n"));
    }

    // ============================================================================ S5 ExpireDueAsync cleanup names org_id

    internal static List<string> ExpireOrgProblems(string src)
    {
        var region = Run18Gate4KitTests.Member(src, @"public async Task<int> ExpireDueAsync\(");
        if (region.Length == 0) return ["IntakeLinkService.ExpireDueAsync not found"];
        var statements = Regex.Matches(region, @"\bUPDATE\s+app\.intake_link_qr_once\b[\s\S]*?(""""""|"")").Select(m => m.Value).ToList();
        if (statements.Count == 0) return ["ExpireDueAsync: no raw UPDATE of app.intake_link_qr_once found"];
        return [.. statements.Where(s => !Regex.IsMatch(s, @"\b(\w+\.)?org_id\s*(=|\bIN\b)", RegexOptions.IgnoreCase))
            .Select(s => $"ExpireDueAsync: the raw UPDATE of app.intake_link_qr_once has no org_id predicate: {Cut(s.Replace('\n', ' '))}")];
    }

    private const string PlantedS5Bad = """"
            public async Task<int> ExpireDueAsync(CancellationToken ct = default)
            {
                await db.Database.ExecuteSqlAsync($"""
                    UPDATE app.intake_link_qr_once SET qr_token_sealed = NULL, row_version = row_version + 1, updated_by = {SystemActor.Id} WHERE qr_token_sealed IS NOT NULL AND expires_at <= now()
                    """, ct);
                return 0;
            }
        """";

    private static readonly string PlantedS5Good = PlantedS5Bad.Replace("WHERE qr_token_sealed", "WHERE org_id = {org} AND qr_token_sealed", StringComparison.Ordinal);

    [Fact] // S5: the ExpireDueAsync raw cleanup UPDATE of app.intake_link_qr_once names org_id
    public void S5_GivenIntakeLinkService_WhenExpireScanned_ThenQrCleanupNamesOrgId()
    {
        var p = ExpireOrgProblems(Read("backend", "src", "Wrenchwell.Modules.Work", "IntakeLinkService.cs"));
        Assert.True(p.Count == 0, Problems(p));
    }

    [Fact] // S5 controls
    public void S5_Control_GivenPlantedExpire_WhenScanned_ThenBadReportedGoodPassed()
    {
        Assert.NotEmpty(ExpireOrgProblems(PlantedS5Bad));
        Assert.Equal("(none)", Problems(ExpireOrgProblems(PlantedS5Good)));
        Assert.Equal("(none)", Problems(ExpireOrgProblems(PlantedS5Bad.Replace("WHERE qr_token_sealed", "WHERE org_id = ANY({orgs}) AND qr_token_sealed", StringComparison.Ordinal))));
        // an org_id in the SET list only (updated_by-like) is not a predicate: org_id appears after WHERE in the good forms; a comment does not count
        Assert.NotEmpty(ExpireOrgProblems(PlantedS5Bad.Replace("await db", "// org_id = {org}\n            await db", StringComparison.Ordinal)));
    }

    // ============================================================================ S6 iam.tf: AbortMultipartUpload on the backup objects

    internal static List<string> AbortProblems(string iam)
    {
        var actions = Regex.Matches(iam, @"\bAction\s*=\s*(\[[^\]]*\]|""[^""]*"")").ToList();
        var resources = Regex.Matches(iam, @"\bResource\s*=\s*([^\n]*)").ToList();
        for (var k = 0; k < actions.Count; k++)
        {
            var a = actions[k];
            if (!a.Groups[1].Value.Contains("s3:AbortMultipartUpload", StringComparison.Ordinal)) continue;
            // the statement's Resource: the first one after this Action and before the next Action, else the last one between the previous Action and it
            var next = k + 1 < actions.Count ? actions[k + 1].Index : int.MaxValue;
            var prev = k > 0 ? actions[k - 1].Index : -1;
            var r = resources.FirstOrDefault(x => x.Index > a.Index && x.Index < next) ?? resources.LastOrDefault(x => x.Index < a.Index && x.Index > prev);
            if (r is not null && Regex.IsMatch(r.Groups[1].Value, @"store\[""backups""\]\.arn\}/\*")) return [];
        }

        return ["iam.tf: no statement allows s3:AbortMultipartUpload on the backups bucket objects (store[\"backups\"].arn}/*); the S3 store aborts a failed multipart backup upload"];
    }

    private const string PlantedS6Bad = """
        resource "aws_iam_role_policy" "task" {
          policy = jsonencode({
            Statement = [
              { Effect = "Allow", Action = ["s3:GetObject", "s3:PutObject", "s3:DeleteObject"], Resource = ["${aws_s3_bucket.store["files"].arn}/*"] },
              { Effect = "Allow", Action = ["s3:GetObject", "s3:PutObject"], Resource = ["${aws_s3_bucket.store["backups"].arn}/*"] },
              { Effect = "Allow", Action = ["s3:ListBucket"], Resource = [aws_s3_bucket.store["files"].arn, aws_s3_bucket.store["backups"].arn] },
            ]
          })
        }
        """;

    private static readonly string PlantedS6Good = PlantedS6Bad.Replace("Action = [\"s3:GetObject\", \"s3:PutObject\"], Resource = [\"${aws_s3_bucket.store[\"backups\"]",
        "Action = [\"s3:GetObject\", \"s3:PutObject\", \"s3:AbortMultipartUpload\"], Resource = [\"${aws_s3_bucket.store[\"backups\"]", StringComparison.Ordinal);

    [Fact] // S6: the task role may s3:AbortMultipartUpload on the backups bucket objects
    public void S6_GivenIam_WhenScanned_ThenAbortMultipartUploadOnBackups()
    {
        var p = AbortProblems(Read("deploy", "aws", "iam.tf"));
        Assert.True(p.Count == 0, Problems(p));
    }

    [Fact] // S6 controls
    public void S6_Control_GivenPlantedIam_WhenScanned_ThenBadReportedGoodPassed()
    {
        Assert.NotEmpty(AbortProblems(PlantedS6Bad));
        Assert.Equal("(none)", Problems(AbortProblems(PlantedS6Good)));
        // granted on the FILES bucket only does not count
        Assert.NotEmpty(AbortProblems(PlantedS6Bad.Replace("\"s3:DeleteObject\"]", "\"s3:DeleteObject\", \"s3:AbortMultipartUpload\"]", StringComparison.Ordinal)));
        // a separate multi-line statement is accepted
        Assert.Equal("(none)", Problems(AbortProblems(PlantedS6Bad.Replace("    ]\n", "      {\n        Effect   = \"Allow\"\n        Action   = [\"s3:AbortMultipartUpload\"]\n        Resource = [\"${aws_s3_bucket.store[\"backups\"].arn}/*\"]\n      },\n    ]\n", StringComparison.Ordinal))));
    }
}
