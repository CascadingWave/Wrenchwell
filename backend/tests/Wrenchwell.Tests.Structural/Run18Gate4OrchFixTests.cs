using System.Text.RegularExpressions;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 18 Gate 4 orchestrator review fix round (head 39762ee8), structural layer. QA, red first; the Developer fixes afterwards.
/// O1  deploy/aws/install.sh / install.ps1: phase 1 never plans enable_apps=false when the apps exist: `terraform state list` after init,
///     checked for aws_ecs_service, and the phase-1 plan either takes enable_apps from that check (a variable) or sits inside an if on it.
///     docs/install/aws.md section 6 no longer says "phase 1 shows no change". (Node test with a fake terraform: not feasible, the dry run
///     never reaches terraform; structural only.) Amended (F2025, Developer's finding): `terraform state list` exits 1 ("No state file was
///     found!") on a first install, so `terraform show -json` (exit 0, no resources, when there is no state) is accepted as the state read
///     too; the aws_ecs_service check between the read and the plan and the plan forms are unchanged.
/// O2  scripts/ops/restore.sh --from-store: the backup-get download happens only with --execute, OR goes to a mktemp folder that is removed,
///     OR is skipped when the target folder already exists and is verified against SHA256SUMS.
/// O7  scripts/ops/backup.sh: a failed --put-to-store records the failure in a variable (no `|| die` on backup-put), the operations-register
///     row takes the outcome from it (a variable --outcome, or a separate --outcome failed row), and the script exits non-zero AFTER the row.
/// O9a deploy/aws/install.sh / install.ps1: no `aws ecs wait tasks-stopped`; a loop on describe-tasks lastStatus until STOPPED with sleep, a
///     configurable timeout (sh: T=${T:-N} or an option with a default; ps1: [int]$...Timeout/Wait... = N parameter) and a failure on timeout.
/// O6  deploy/azure/install.sh / install.ps1: after the tools job start, a bounded poll of `az containerapp job execution show|list ...
///     status` (sleep, bound, failure) that requires Succeeded; no Read-Host / read prompt about "Succeeded" as the gate.
/// O8  Run 18 raw UPDATEs (SignInService TOTP step claim, OperatorAuthService TOTP step claim, IntakeLinkService QR take / forget / expire)
///     set updated_by, where the table has an updated_by column (read from the migrations).
/// O9b StorageMaintenance.ArchiveFilesAsync: the .missing.txt is written to a temporary name and File.Move'd into place (never written
///     straight to "{tar}.missing.txt").
/// Every scanner answers its problems (empty = fine) and has planted controls: today's form must be reported, a fixed form must pass.
/// </summary>
public sealed class Run18Gate4OrchFixTests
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

    private static List<string> Code(string script, bool ps1) =>
        ps1 ? Run18Gate4KitTests.CodeLines(script) : Run18Gate4KitTests.CodeLines(Run18RoundR4KitTests.NoComments(script));

    private static int Indent(string l) => l.Length - l.TrimStart().Length;

    private static bool IsLoopHeader(string l) => Regex.IsMatch(l, @"^\s*(while|until|for)\b|^\s*do\s*\{|^\s*(while|for)\s*\(");

    private static bool Fails(string text) => Regex.IsMatch(text, @"\b(fail|die|throw)\b|\bexit\s+[1-9]");

    // ============================================================================ O1 phase 1 respects existing apps

    internal static List<string> PhaseOneProblems(string script, string name, bool ps1)
    {
        var code = Code(script, ps1);
        var p = code.FindIndex(l => l.Contains("phase1.plan", StringComparison.Ordinal) && Regex.IsMatch(l, @"\bplan\b|'plan'") && l.Contains("enable_apps", StringComparison.Ordinal));
        if (p < 0) return [$"{name}: no phase-1 terraform plan with enable_apps"];
        var s = code.FindIndex(l => Regex.IsMatch(l, @"\bstate\s+list\b|'state'\s*,\s*'list'|\bshow\s+-json\b|'show'\s*,\s*'-json'"));
        if (s < 0 || s > p) return [$"{name}: no terraform state read (state list or show -json) before the phase-1 plan (an existing install is not detected): {Cut(code[p])}"];
        var e = code.FindIndex(s, l => l.Contains("aws_ecs_service", StringComparison.Ordinal));
        if (e < 0 || e > p) return [$"{name}: the state read is not checked for aws_ecs_service before the phase-1 plan"];
        if (Regex.IsMatch(code[p], @"enable_apps=(\$|""\s*\+|'\s*\+)")) return [];
        if (!code[p].Contains("enable_apps=false", StringComparison.Ordinal)) return [];
        var guarded = Enumerable.Range(e, p - e).Any(g => Regex.IsMatch(code[g], @"^\s*(if|elif|else)\b|^\s*\}\s*else\b|^\s*if\s*\(") && Indent(code[p]) > Indent(code[g]));
        return guarded ? [] : [$"{name}: the phase-1 plan with enable_apps=false runs whatever the state holds (a rerun would plan to destroy the apps): {Cut(code[p])}"];
    }

    internal static List<string> AwsUpgradeDocProblems(string md)
    {
        var s6 = Run18Gate4KitTests.Section(md, "6");
        if (s6.Length == 0) return ["aws.md: no section 6"];
        return Regex.IsMatch(s6, @"(?i)phase 1 shows no change") ? ["aws.md section 6 still says phase 1 shows no change on a rerun"] : [];
    }

    private const string PlantedO1ShBad = """
        "${TF[@]}" init -input=false || fail "terraform init"
        "${TF[@]}" plan -input=false "-var-file=$VARS_ABS" -var enable_apps=false "-out=$TMP/phase1.plan" || fail "terraform plan (phase 1)"
        """;

    private const string PlantedO1ShGood = """
        "${TF[@]}" init -input=false || fail "terraform init"
        APPS_EXIST=false
        if "${TF[@]}" state list | grep -q '^aws_ecs_service\.'; then APPS_EXIST=true; fi
        "${TF[@]}" plan -input=false "-var-file=$VARS_ABS" -var "enable_apps=$APPS_EXIST" "-out=$TMP/phase1.plan" || fail "terraform plan (phase 1)"
        """;

    // F2025: `terraform state list` exits 1 ("No state file was found!") on a first install; `terraform show -json` exits 0 with no resources
    private const string PlantedO1ShGoodShowJson = """
        "${TF[@]}" init -input=false || fail "terraform init"
        STATE=$("${TF[@]}" show -json) || fail "terraform show -json (reading the state)"
        APPS_EXIST=$(printf '%s' "$STATE" | "$PY" -c "import json,sys; s=json.load(sys.stdin); r=s.get('values',{}).get('root_module',{}).get('resources',[]); print('true' if any(x.get('type')=='aws_ecs_service' for x in r) else 'false')") || fail "reading the state"
        "${TF[@]}" plan -input=false "-var-file=$VARS_ABS" -var "enable_apps=$APPS_EXIST" "-out=$TMP/phase1.plan" || fail "terraform plan (phase 1)"
        """;

    private const string PlantedO1Ps1GoodShowJson = """
            Invoke-Checked terraform ($tf + @('init', '-input=false'))
            $stateJson = & terraform @tf show -json
            if ($LASTEXITCODE -ne 0) { throw 'terraform show -json failed (reading the state)' }
            $resources = @(($stateJson | ConvertFrom-Json).values.root_module.resources)
            $appsExist = if ($resources | Where-Object { $_.type -eq 'aws_ecs_service' }) { 'true' } else { 'false' }
            Invoke-Checked terraform ($tf + @('plan', '-input=false', "-var-file=$varPath", '-var', "enable_apps=$appsExist", "-out=$tmp\phase1.plan"))
        """;

    // reads the state with show -json but never checks it for aws_ecs_service
    private const string PlantedO1ShBadShowJsonUnchecked = """
        "${TF[@]}" init -input=false || fail "terraform init"
        STATE=$("${TF[@]}" show -json) || fail "terraform show -json"
        "${TF[@]}" plan -input=false "-var-file=$VARS_ABS" -var enable_apps=false "-out=$TMP/phase1.plan" || fail "terraform plan (phase 1)"
        """;

    private const string PlantedO1Ps1Bad = """
            Invoke-Checked terraform ($tf + @('init', '-input=false'))
            $state = & terraform @tf state list
            Invoke-Checked terraform ($tf + @('plan', '-input=false', "-var-file=$varPath", '-var', 'enable_apps=false', "-out=$tmp\phase1.plan"))
        """;

    private const string PlantedO1Ps1Good = """
            Invoke-Checked terraform ($tf + @('init', '-input=false'))
            $state = & terraform @tf state list
            if ($LASTEXITCODE -ne 0) { throw 'terraform state list failed' }
            $appsExist = [bool]($state | Where-Object { $_ -like 'aws_ecs_service.*' })
            if (-not $appsExist) {
                Invoke-Checked terraform ($tf + @('plan', '-input=false', "-var-file=$varPath", '-var', 'enable_apps=false', "-out=$tmp\phase1.plan"))
            }
        """;

    [Fact] // O1: the AWS install scripts read terraform state list after init and never plan enable_apps=false in phase 1 when an aws_ecs_service exists
    public void O1_GivenAwsInstallScripts_WhenScanned_ThenPhaseOneRespectsExistingApps()
    {
        var p = PhaseOneProblems(Read("deploy", "aws", "install.sh"), "install.sh", ps1: false)
            .Concat(PhaseOneProblems(Read("deploy", "aws", "install.ps1"), "install.ps1", ps1: true)).ToList();
        Assert.True(p.Count == 0, Problems(p));
    }

    [Fact] // O1: docs/install/aws.md section 6 no longer claims phase 1 shows no change on a rerun
    public void O1_GivenAwsGuide_WhenRead_ThenNoPhaseOneNoChangeClaim()
    {
        var p = AwsUpgradeDocProblems(Read("docs", "install", "aws.md"));
        Assert.True(p.Count == 0, Problems(p));
    }

    [Fact] // O1 controls
    public void O1_Control_GivenPlantedScripts_WhenScanned_ThenBadReportedGoodPassed()
    {
        Assert.NotEmpty(PhaseOneProblems(PlantedO1ShBad, "bad sh", ps1: false));
        Assert.NotEmpty(PhaseOneProblems(PlantedO1Ps1Bad, "bad ps1 (state read, never checked)", ps1: true));
        Assert.Equal("(none)", Problems(PhaseOneProblems(PlantedO1ShGood, "good sh", ps1: false)));
        Assert.Equal("(none)", Problems(PhaseOneProblems(PlantedO1Ps1Good, "good ps1", ps1: true)));
        Assert.Equal("(none)", Problems(PhaseOneProblems(PlantedO1ShGoodShowJson, "good sh show -json", ps1: false)));
        Assert.Equal("(none)", Problems(PhaseOneProblems(PlantedO1Ps1GoodShowJson, "good ps1 show -json", ps1: true)));
        Assert.NotEmpty(PhaseOneProblems(PlantedO1ShBadShowJsonUnchecked, "bad sh show -json unchecked", ps1: false));
        Assert.NotEmpty(AwsUpgradeDocProblems("## 6. Upgrade and rollback\n- **Upgrade:** run the script again: phase 1 shows no change, ...\n## 7. Scaling\n"));
        Assert.Empty(AwsUpgradeDocProblems("## 6. Upgrade and rollback\n- **Upgrade:** run the script again: phase 1 is skipped when the services exist ...\n## 7. Scaling\n"));
    }

    // ============================================================================ O2 restore --from-store dry run downloads nothing in place

    internal static List<string> FromStoreProblems(string restore)
    {
        var code = Code(restore, ps1: false);
        var b = code.FindIndex(l => Regex.IsMatch(l, @"backup-get\s+--"));
        if (b < 0) return ["restore.sh: no backup-get"];
        var line = code[b];
        var before = Enumerable.Range(Math.Max(0, b - 8), b - Math.Max(0, b - 8)).Select(i => code[i]).ToList();

        // (a) only with --execute
        if (line.Contains("EXECUTE", StringComparison.Ordinal)
            || before.Any(l => Regex.IsMatch(l, @"^\s*(if|elif)\b") && l.Contains("EXECUTE", StringComparison.Ordinal) && Indent(l) < Indent(line)))
            return [];

        // (b) into a mktemp folder that is removed
        var to = Regex.Match(line, @"--to\s+(.*)$");
        if (to.Success)
        {
            foreach (Match v in Regex.Matches(to.Groups[1].Value, @"\$\{?(\w+)"))
            {
                var n = Regex.Escape(v.Groups[1].Value);
                if (code.Any(l => Regex.IsMatch(l, $@"\b{n}=\$\(mktemp\b")) && code.Any(l => Regex.IsMatch(l, $@"\brm\s+-[a-z]*r[a-z]*f?[^\n]*\$\{{?{n}\b|\btrap\b[^\n]*\$\{{?{n}\b")))
                    return [];
            }
        }

        // (c) skipped when the target exists and verifies against SHA256SUMS
        var open = code.FindLastIndex(b, l => Regex.IsMatch(l, @"^\s*if\b[^\n]*FROM_STORE"));
        var block = open < 0 ? string.Empty : string.Join("\n", code.Skip(open).Take(b - open));
        if (before.Any(l => Regex.IsMatch(l, @"-[de]\s+""?\$\{?FROM[^\n]*FROM_STORE")) && Regex.IsMatch(block, @"sha256sum\s+-c|SHA256SUMS"))
            return [];

        return [$"restore.sh: --from-store downloads into the --from folder even in a dry run (a following --execute then fails 'already exists'): {Cut(line)}"];
    }

    private const string PlantedO2Bad = """
        if [ -n "${FROM_STORE:-}" ]; then
          [ "$STORAGE_PROVIDER" != "local" ] || die "--from-store needs WW_Storage__Provider AzureBlob or S3"
          tools "$DATABASE" backup-get --name "$FROM_STORE" --to "$(tools_path "$FROM")" || die "backup-get of $FROM_STORE failed; nothing was applied"
          FROM="$FROM/$FROM_STORE"
        fi
        """;

    private const string PlantedO2GoodExecute = """
        if [ -n "${FROM_STORE:-}" ]; then
          [ "$STORAGE_PROVIDER" != "local" ] || die "--from-store needs WW_Storage__Provider AzureBlob or S3"
          if [ "$EXECUTE" -eq 1 ]; then
            tools "$DATABASE" backup-get --name "$FROM_STORE" --to "$(tools_path "$FROM")" || die "backup-get of $FROM_STORE failed; nothing was applied"
          fi
          FROM="$FROM/$FROM_STORE"
        fi
        """;

    private const string PlantedO2GoodTemp = """
        if [ -n "${FROM_STORE:-}" ]; then
          GET_DIR=$(mktemp -d "$FROM/.from-store.XXXXXX") || die "cannot create a temporary folder"
          trap 'rm -rf -- "$GET_DIR"' EXIT
          tools "$DATABASE" backup-get --name "$FROM_STORE" --to "$(tools_path "$GET_DIR")" || die "backup-get of $FROM_STORE failed; nothing was applied"
          FROM="$GET_DIR/$FROM_STORE"
        fi
        """;

    private const string PlantedO2GoodReuse = """
        if [ -n "${FROM_STORE:-}" ]; then
          if [ -d "$FROM/$FROM_STORE" ]; then
            ( cd -- "$FROM/$FROM_STORE" && sha256sum -c --quiet SHA256SUMS ) || die "$FROM/$FROM_STORE exists but does not verify against its SHA256SUMS"
          else
            tools "$DATABASE" backup-get --name "$FROM_STORE" --to "$(tools_path "$FROM")" || die "backup-get of $FROM_STORE failed; nothing was applied"
          fi
          FROM="$FROM/$FROM_STORE"
        fi
        """;

    [Fact] // O2: restore.sh --from-store does not leave a downloaded folder from a dry run that makes the --execute run fail (execute-only, temp folder, or reuse-when-verified)
    public void O2_GivenRestoreSh_WhenScanned_ThenDryRunFromStoreLeavesNoTargetOrReusesIt()
    {
        var p = FromStoreProblems(Read("scripts", "ops", "restore.sh"));
        Assert.True(p.Count == 0, Problems(p));
    }

    [Fact] // O2 controls
    public void O2_Control_GivenPlantedRestore_WhenScanned_ThenBadReportedGoodPassed()
    {
        Assert.NotEmpty(FromStoreProblems(PlantedO2Bad));
        Assert.Empty(FromStoreProblems(PlantedO2GoodExecute));
        Assert.Empty(FromStoreProblems(PlantedO2GoodTemp));
        Assert.Empty(FromStoreProblems(PlantedO2GoodReuse));
        Assert.NotEmpty(FromStoreProblems(PlantedO2GoodTemp.Replace("  trap 'rm -rf -- \"$GET_DIR\"' EXIT\n", string.Empty, StringComparison.Ordinal))); // temp never removed
    }

    // ============================================================================ O7 backup.sh failed put still registered, then non-zero

    internal static List<string> PutFailureProblems(string backup)
    {
        var code = Code(backup, ps1: false);
        var put = code.FindIndex(l => Regex.IsMatch(l, @"backup-put\s+--"));
        if (put < 0) return ["backup.sh: no backup-put"];
        var problems = new List<string>();
        if (Regex.IsMatch(code[put], @"\|\|\s*(die|fail|exit)\b")) problems.Add($"backup.sh: a failed backup-put stops the script before the operations-register row: {Cut(code[put])}");

        string? v = Regex.Match(code[put], @"\|\|\s*\{?\s*(\w+)=") is { Success: true } m ? m.Groups[1].Value : null;
        if (v is null && Regex.IsMatch(code[put], @"\bif\s+!\s"))
            v = code.Skip(put + 1).Take(3).Select(l => Regex.Match(l, @"^\s*(\w+)=")).FirstOrDefault(x => x.Success)?.Groups[1].Value;
        if (v is null) return [.. problems, "backup.sh: a failed backup-put is not recorded in a variable for the register row and the exit status"];

        var r = code.FindIndex(l => l.Contains("ops-record", StringComparison.Ordinal));
        if (r < put) return [.. problems, "backup.sh: no operations-register row (ops-record) after the backup-put"];
        var rec = code[r];
        for (var i = r; i + 1 < code.Count && code[i].TrimEnd().EndsWith('\\'); i++) rec += "\n" + code[i + 1];
        if (!Regex.IsMatch(rec, @"--outcome\s+""?\$\{?\w+") && !code.Any(l => l.Contains("ops-record", StringComparison.Ordinal) && Regex.IsMatch(l, @"--outcome\s+""?failed")))
            problems.Add("backup.sh: the operations-register row always says --outcome succeeded (a failed put is not noted)");

        var n = Regex.Escape(v);
        var exits = code.Select((l, i) => (l, i)).Where(x => x.i > r && Regex.IsMatch(x.l, $@"\$\{{?{n}\b")
            && Regex.IsMatch(string.Join("\n", code.Skip(x.i).Take(3)), @"\bexit\s+[1-9]|\bdie\b|\bfail\b")).ToList();
        if (exits.Count == 0) problems.Add($"backup.sh: no non-zero exit on ${v} after the operations-register row");
        return problems;
    }

    private const string PlantedO7Bad = """
        if [ "$PUT_TO_STORE" -eq 1 ]; then
          tools "$DATABASE" backup-put --from "$(tools_path "$DIR")" || die "backup-put failed; the backup folder itself is complete"
          log "backup copied to the $STORAGE_PROVIDER backup container"
        fi
        if [ "$REGISTER" -eq 1 ]; then
          if REC=$(tools "$DATABASE" ops-record --kind backup --scope installation --outcome succeeded --checksum "$CHECKSUM" --started "$STARTED_AT" --finished "$(ts)" \
               --performed-by "scripts/ops/backup" --files-and-audit 2>&1); then
            log "recorded"
          fi
        fi
        echo "BACKUP_DIR=$DIR"
        """;

    private const string PlantedO7Good = """
        PUT_FAILED=0
        if [ "$PUT_TO_STORE" -eq 1 ]; then
          tools "$DATABASE" backup-put --from "$(tools_path "$DIR")" || { PUT_FAILED=1; log "WARNING: backup-put failed; the backup folder itself is complete"; }
        fi
        OUTCOME=succeeded; [ "$PUT_FAILED" -eq 0 ] || OUTCOME=failed
        if [ "$REGISTER" -eq 1 ]; then
          if REC=$(tools "$DATABASE" ops-record --kind backup --scope installation --outcome "$OUTCOME" --checksum "$CHECKSUM" --started "$STARTED_AT" --finished "$(ts)" \
               --performed-by "scripts/ops/backup" --files-and-audit 2>&1); then
            log "recorded"
          fi
        fi
        echo "BACKUP_DIR=$DIR"
        [ "$PUT_FAILED" -eq 0 ] || { log "FAILED: the copy to the backup container failed (recorded)"; exit 1; }
        """;

    [Fact] // O7: backup.sh --put-to-store failure: the register row is still written (noting the failure) and the script exits non-zero after it
    public void O7_GivenBackupSh_WhenScanned_ThenFailedPutRegisteredThenNonZeroExit()
    {
        var p = PutFailureProblems(Read("scripts", "ops", "backup.sh"));
        Assert.True(p.Count == 0, Problems(p));
    }

    [Fact] // O7 controls
    public void O7_Control_GivenPlantedBackup_WhenScanned_ThenBadReportedGoodPassed()
    {
        Assert.NotEmpty(PutFailureProblems(PlantedO7Bad));
        Assert.Equal("(none)", Problems(PutFailureProblems(PlantedO7Good)));
        Assert.Contains(PutFailureProblems(PlantedO7Good.Replace("--outcome \"$OUTCOME\"", "--outcome succeeded", StringComparison.Ordinal)), p => p.Contains("always says", StringComparison.Ordinal));
        Assert.Contains(PutFailureProblems(PlantedO7Good.Replace("[ \"$PUT_FAILED\" -eq 0 ] || { log \"FAILED: the copy to the backup container failed (recorded)\"; exit 1; }", string.Empty, StringComparison.Ordinal)),
            p => p.Contains("no non-zero exit", StringComparison.Ordinal));
    }

    // ============================================================================ O9a / O6 bounded polls

    internal static List<string> TaskWaitProblems(string script, string name, bool ps1)
    {
        var code = Code(script, ps1);
        var problems = new List<string>();
        foreach (var l in code.Where(l => Regex.IsMatch(l, @"tasks-stopped")))
            problems.Add($"{name}: aws ecs wait tasks-stopped gives up after about 10 minutes: {Cut(l)}");

        // the configurable timeout
        var names = new List<string>();
        if (ps1) names.AddRange(Regex.Matches(script, @"\[int\]\$(\w*(?:Timeout|Wait)\w*)\s*=\s*\d+", RegexOptions.IgnoreCase).Select(m => m.Groups[1].Value));
        else
        {
            names.AddRange(Regex.Matches(script, @"\b(\w*(?:TIMEOUT|WAIT)\w*)=""?\$\{\1:-\d+\}", RegexOptions.IgnoreCase).Select(m => m.Groups[1].Value));
            names.AddRange(Regex.Matches(script, @"\b(\w*(?:TIMEOUT|WAIT)\w*)=\d+", RegexOptions.IgnoreCase).Select(m => m.Groups[1].Value)
                .Where(n => Regex.IsMatch(script, $@"\)\s*{Regex.Escape(n)}=""?\$\{{?2")));
        }

        if (names.Count == 0) problems.Add($"{name}: no configurable tools timeout (sh: NAME=${{NAME:-60}} or an option with a default; ps1: an [int] ...Timeout... parameter with a default)");

        var polls = code.Select((l, i) => (l, i)).Where(x => x.l.Contains("describe-tasks", StringComparison.Ordinal) && x.l.Contains("lastStatus", StringComparison.Ordinal)).ToList();
        if (polls.Count == 0) problems.Add($"{name}: no describe-tasks ... lastStatus poll");
        var ok = polls.Any(x =>
        {
            var h = Enumerable.Range(Math.Max(0, x.i - 8), x.i - Math.Max(0, x.i - 8) + 1).Reverse().FirstOrDefault(j => IsLoopHeader(code[j]), -1);
            if (h < 0) return false;
            var w = string.Join("\n", code.Skip(Math.Max(0, h - 3)).Take(16));
            return Regex.IsMatch(w, @"\bsleep\s+\d|Start-Sleep") && w.Contains("STOPPED", StringComparison.Ordinal) && Fails(w)
                && names.Any(n => Regex.IsMatch(w, $@"\$\{{?{Regex.Escape(n)}\b|\b{Regex.Escape(n)}\b"));
        });
        if (polls.Count > 0 && !ok) problems.Add($"{name}: the lastStatus poll is not a loop with sleep, STOPPED, the configurable timeout and a failure on timeout");
        return problems;
    }

    internal static List<string> JobPollProblems(string script, string name, bool ps1)
    {
        var code = Code(script, ps1);
        var problems = new List<string>();
        foreach (var l in code.Where(l => Regex.IsMatch(l, @"(Read-Host|\bread\s)[^\n]*Succeeded")))
            problems.Add($"{name}: the operator is asked to press Enter when the execution shows Succeeded (no automatic check): {Cut(l)}");
        var polls = code.Select((l, i) => (l, i)).Where(x => Regex.IsMatch(x.l, @"job\s+execution\s+(show|list)\b|'execution'\s*,\s*'(show|list)'") && Regex.IsMatch(x.l, @"(?i)status")).ToList();
        if (polls.Count == 0) return [.. problems, $"{name}: no az containerapp job execution show|list ... status poll after the tools job start"];
        var ok = polls.Any(x =>
        {
            var h = Enumerable.Range(Math.Max(0, x.i - 8), x.i - Math.Max(0, x.i - 8) + 1).Reverse().FirstOrDefault(j => IsLoopHeader(code[j]), -1);
            if (h < 0) return false;
            var w = string.Join("\n", code.Skip(Math.Max(0, h - 3)).Take(16));
            return Regex.IsMatch(w, @"\bsleep\s+\d|Start-Sleep") && w.Contains("Succeeded", StringComparison.Ordinal) && Fails(w)
                && Regex.IsMatch(w, @"-(lt|le|gt|ge)\b|\$\(\(\s*\w+\s*\+\s*1\s*\)\)|Get-Date|date\s+\+%s|\+\+|(?i)timeout|deadline");
        });
        if (!ok) problems.Add($"{name}: the execution status poll is not a bounded loop (sleep, a bound, a failure) that requires Succeeded");
        return problems;
    }

    private const string PlantedO9ShBad = """
        VARS=""; ACCOUNT=""; TARBALL=""; DRY=0; NONINTERACTIVE=0
        for step in "bootstrap-managed --create-database" migrate bootstrap-verify; do
          TASK=$(aws ecs run-task --region "$REGION" --cluster "$CLUSTER" --task-definition "$TASKDEF" --query 'tasks[0].taskArn' --output text) || fail "tools $step did not start"
          aws ecs wait tasks-stopped --region "$REGION" --cluster "$CLUSTER" --tasks "$TASK" || fail "waiting for tools $step"
          CODE=$(aws ecs describe-tasks --region "$REGION" --cluster "$CLUSTER" --tasks "$TASK" --query 'tasks[0].containers[0].exitCode' --output text)
        done
        """;

    private const string PlantedO9ShGood = """
        VARS=""; ACCOUNT=""; TARBALL=""; DRY=0; NONINTERACTIVE=0
        TOOLS_TIMEOUT_MINUTES="${TOOLS_TIMEOUT_MINUTES:-60}"
        for step in "bootstrap-managed --create-database" migrate bootstrap-verify; do
          TASK=$(aws ecs run-task --region "$REGION" --cluster "$CLUSTER" --task-definition "$TASKDEF" --query 'tasks[0].taskArn' --output text) || fail "tools $step did not start"
          DEADLINE=$(( $(date +%s) + TOOLS_TIMEOUT_MINUTES * 60 ))
          while :; do
            STATUS=$(aws ecs describe-tasks --region "$REGION" --cluster "$CLUSTER" --tasks "$TASK" --query 'tasks[0].lastStatus' --output text) || fail "describe-tasks"
            [ "$STATUS" = "STOPPED" ] && break
            [ "$(date +%s)" -lt "$DEADLINE" ] || fail "tools $step did not stop within $TOOLS_TIMEOUT_MINUTES minutes"
            sleep 15
          done
        done
        """;

    private const string PlantedO9Ps1Bad = """
        param(
            [string]$VarFile,
            [switch]$NonInteractive
        )
                Invoke-Checked aws @('ecs', 'wait', 'tasks-stopped', '--region', $region, '--cluster', $out.cluster_name.value, '--tasks', $task)
        """;

    private const string PlantedO9Ps1Good = """
        param(
            [string]$VarFile,
            [switch]$NonInteractive,
            [int]$ToolsTimeoutMinutes = 60
        )
                $deadline = (Get-Date).AddMinutes($ToolsTimeoutMinutes)
                while ($true) {
                    $status = & aws ecs describe-tasks --region $region --cluster $cluster --tasks $task --query 'tasks[0].lastStatus' --output text
                    if ($LASTEXITCODE -ne 0) { throw 'describe-tasks failed' }
                    if ($status -eq 'STOPPED') { break }
                    if ((Get-Date) -gt $deadline) { throw "tools did not stop within $ToolsTimeoutMinutes minutes" }
                    Start-Sleep -Seconds 15
                }
        """;

    [Fact] // O9a: the AWS install scripts wait for each tools task with a bounded describe-tasks lastStatus loop and a configurable timeout, not ecs wait tasks-stopped
    public void O9a_GivenAwsInstallScripts_WhenScanned_ThenToolsWaitIsBoundedConfigurableLoop()
    {
        var p = TaskWaitProblems(Read("deploy", "aws", "install.sh"), "install.sh", ps1: false)
            .Concat(TaskWaitProblems(Read("deploy", "aws", "install.ps1"), "install.ps1", ps1: true)).ToList();
        Assert.True(p.Count == 0, Problems(p));
    }

    [Fact] // O9a controls
    public void O9a_Control_GivenPlantedScripts_WhenScanned_ThenBadReportedGoodPassed()
    {
        Assert.Contains(TaskWaitProblems(PlantedO9ShBad, "bad sh", ps1: false), p => p.Contains("tasks-stopped", StringComparison.Ordinal));
        Assert.Contains(TaskWaitProblems(PlantedO9Ps1Bad, "bad ps1", ps1: true), p => p.Contains("tasks-stopped", StringComparison.Ordinal));
        Assert.Equal("(none)", Problems(TaskWaitProblems(PlantedO9ShGood, "good sh", ps1: false)));
        Assert.Equal("(none)", Problems(TaskWaitProblems(PlantedO9Ps1Good, "good ps1", ps1: true)));
        Assert.NotEmpty(TaskWaitProblems(PlantedO9ShGood.Replace("TOOLS_TIMEOUT_MINUTES=\"${TOOLS_TIMEOUT_MINUTES:-60}\"\n", string.Empty, StringComparison.Ordinal), "no timeout", ps1: false));
        Assert.Empty(TaskWaitProblems(PlantedO9ShGood.Replace("TOOLS_TIMEOUT_MINUTES=\"${TOOLS_TIMEOUT_MINUTES:-60}\"\n", "TOOLS_TIMEOUT_MINUTES=60\n    --tools-timeout-minutes) TOOLS_TIMEOUT_MINUTES=\"${2:-}\"; shift 2 ;;\n", StringComparison.Ordinal), "option form", ps1: false));
    }

    private const string PlantedO6ShBad = """
        run_tools() {
          az containerapp job update --name "$JOB" --resource-group "$RG" --container-name tools --args "$1" -o none || fail "tools $1 (update)"
          az containerapp job start --name "$JOB" --resource-group "$RG" -o none || fail "tools $1"
          echo "  started; follow it with: az containerapp job execution list --name $JOB --resource-group $RG"
          read -r -p "Press Enter when this execution shows Succeeded (it must, before the next step) " _
        }
        """;

    private const string PlantedO6ShGood = """
        run_tools() {
          az containerapp job update --name "$JOB" --resource-group "$RG" --container-name tools --args "$1" -o none || fail "tools $1 (update)"
          EXEC=$(az containerapp job start --name "$JOB" --resource-group "$RG" --query name -o tsv) || fail "tools $1"
          i=0
          while :; do
            STATUS=$(az containerapp job execution show --name "$JOB" --resource-group "$RG" --job-execution-name "$EXEC" --query properties.status -o tsv) || fail "execution status of tools $1"
            [ "$STATUS" = "Succeeded" ] && break
            [ "$STATUS" = "Failed" ] && fail "tools $1 failed (az containerapp job logs show)"
            i=$((i + 1)); [ "$i" -lt 240 ] || fail "tools $1 did not finish within 60 minutes"
            sleep 15
          done
        }
        """;

    private const string PlantedO6Ps1Bad = """
                Az @('containerapp', 'job', 'start', '--name', $apps.toolsJobName.value, '--resource-group', $ResourceGroup, '-o', 'none')
                Write-Output "  started; follow it with: az containerapp job execution list --name $($apps.toolsJobName.value) --resource-group $ResourceGroup"
                Read-Host 'Press Enter when this execution shows Succeeded (it must, before the next step)' | Out-Null
        """;

    private const string PlantedO6Ps1Good = """
                $exec = & az containerapp job start --name $job --resource-group $ResourceGroup --query name -o tsv
                if ($LASTEXITCODE -ne 0) { throw "tools $step did not start" }
                $deadline = (Get-Date).AddMinutes(60)
                do {
                    Start-Sleep -Seconds 15
                    $status = & az containerapp job execution show --name $job --resource-group $ResourceGroup --job-execution-name $exec --query properties.status -o tsv
                    if ((Get-Date) -gt $deadline) { throw "tools $step did not finish within 60 minutes" }
                } while ($status -notin 'Succeeded', 'Failed')
                if ($status -ne 'Succeeded') { throw "tools $step ended $status" }
        """;

    [Fact] // O6: the Azure install scripts poll each tools job execution status in a bounded loop and fail unless it reaches Succeeded (no press-Enter gate)
    public void O6_GivenAzureInstallScripts_WhenScanned_ThenExecutionPolledUntilSucceeded()
    {
        var p = JobPollProblems(Read("deploy", "azure", "install.sh"), "install.sh", ps1: false)
            .Concat(JobPollProblems(Read("deploy", "azure", "install.ps1"), "install.ps1", ps1: true)).ToList();
        Assert.True(p.Count == 0, Problems(p));
    }

    [Fact] // O6 controls
    public void O6_Control_GivenPlantedScripts_WhenScanned_ThenBadReportedGoodPassed()
    {
        var shBad = JobPollProblems(PlantedO6ShBad, "bad sh", ps1: false);
        Assert.Contains(shBad, p => p.Contains("press Enter", StringComparison.Ordinal));
        Assert.Contains(shBad, p => p.Contains("no az containerapp job execution", StringComparison.Ordinal));
        Assert.Contains(JobPollProblems(PlantedO6Ps1Bad, "bad ps1", ps1: true), p => p.Contains("press Enter", StringComparison.Ordinal));
        Assert.Equal("(none)", Problems(JobPollProblems(PlantedO6ShGood, "good sh", ps1: false)));
        Assert.Equal("(none)", Problems(JobPollProblems(PlantedO6Ps1Good, "good ps1", ps1: true)));
        Assert.NotEmpty(JobPollProblems(PlantedO6ShGood.Replace("    sleep 15\n", string.Empty, StringComparison.Ordinal), "no sleep", ps1: false));
    }

    // ============================================================================ O8 Run 18 raw UPDATEs set updated_by

    internal static readonly string[] O8Files =
    [
        "backend/src/Wrenchwell.Modules.Identity/SignInService.cs",
        "backend/src/Wrenchwell.Modules.Platform/OperatorAuthService.cs",
        "backend/src/Wrenchwell.Modules.Work/IntakeLinkService.cs",
    ];

    /// <summary>Whether the migrations give the table an updated_by column (CREATE TABLE body or ALTER TABLE ... ADD COLUMN).</summary>
    internal static bool HasUpdatedBy(string migrations, string table)
    {
        var t = Regex.Escape(table);
        var create = Regex.Match(migrations, $@"CREATE TABLE (?:IF NOT EXISTS )?{t}\s*\((.*?)\n\);", RegexOptions.Singleline);
        return (create.Success && Regex.IsMatch(create.Groups[1].Value, @"\bupdated_by\b"))
            || Regex.IsMatch(migrations, $@"ALTER TABLE (?:ONLY )?{t}\s+ADD COLUMN (?:IF NOT EXISTS )?updated_by\b");
    }

    internal static List<string> UpdatedByProblems(string source, string name, Func<string, bool> hasUpdatedBy)
    {
        var problems = new List<string>();
        foreach (Match m in Regex.Matches(source, @"\bUPDATE\s+([a-z_]+\.[a-z_]+)(?:\s+(?!SET\b)[a-z_]+)?\s+SET\s+(.*?)(?=\bWHERE\b|\bFROM\b|\bRETURNING\b|""""""|$)", RegexOptions.Singleline))
        {
            var table = m.Groups[1].Value;
            if (!hasUpdatedBy(table)) continue;
            if (!Regex.IsMatch(m.Groups[2].Value, @"\bupdated_by\s*="))
                problems.Add($"{name}: UPDATE {table} SET does not set updated_by: {Cut(Regex.Replace(m.Value, @"\s+", " "))}");
        }

        return problems;
    }

    private const string PlantedO8Bad = """"
        var claimed = await db.Database.ExecuteSqlAsync($"""
            UPDATE app.mfa_factor SET last_used_at = {stepStart}, row_version = row_version + 1
            WHERE org_id = {f.OrgId} AND id = {f.Id}
            """, ct);
        await db.Database.ExecuteSqlAsync($"""
            UPDATE app.intake_link_qr_once q SET qr_token_sealed = NULL, taken_at = now(), row_version = q.row_version + 1
            FROM t WHERE q.org_id = t.org_id
            """, ct);
        await db.Database.ExecuteSqlAsync($"""
            UPDATE app.no_audit_columns SET x = 1 WHERE y = 2
            """, ct);
        """";

    private const string PlantedO8Good = """"
        var claimed = await db.Database.ExecuteSqlAsync($"""
            UPDATE app.mfa_factor SET last_used_at = {stepStart}, row_version = row_version + 1, updated_at = now(), updated_by = {userId}
            WHERE org_id = {f.OrgId} AND id = {f.Id}
            """, ct);
        await db.Database.ExecuteSqlAsync($"""
            UPDATE app.intake_link_qr_once q SET qr_token_sealed = NULL, taken_at = now(), row_version = q.row_version + 1, updated_by = {actor}
            FROM t WHERE q.org_id = t.org_id
            """, ct);
        await db.Database.ExecuteSqlAsync($"""
            UPDATE app.no_audit_columns SET x = 1 WHERE y = 2
            """, ct);
        """";

    [Fact] // O8: the Run 18 raw UPDATEs (TOTP step claims, QR take / forget / expire) set updated_by on every table that has the column
    public void O8_GivenRun18RawUpdates_WhenScanned_ThenUpdatedBySet()
    {
        var migrations = string.Join("\n", Directory.GetFiles(Path.Combine(RepoRoot, "backend", "src", "Wrenchwell.Data", "Migrations", "Sql"), "*.sql")
            .Order(StringComparer.Ordinal).Select(f => Run18RoundR4KitTests.N(File.ReadAllText(f))));
        var p = new List<string>();
        var seen = 0;
        foreach (var f in O8Files)
        {
            var src = Read(f.Split('/'));
            seen += Regex.Matches(src, @"\bUPDATE\s+[a-z_]+\.[a-z_]+").Count;
            p.AddRange(UpdatedByProblems(src, Path.GetFileName(f), t => HasUpdatedBy(migrations, t)));
        }

        Assert.True(seen >= 5, $"the five Run 18 raw UPDATEs are found ({seen})");
        Assert.True(p.Count == 0, Problems(p));
    }

    [Fact] // O8 controls (the column lookup included)
    public void O8_Control_GivenPlantedSql_WhenScanned_ThenBadReportedGoodPassed()
    {
        var migrations = "CREATE TABLE app.mfa_factor (\n  id uuid,\n  updated_by uuid NOT NULL\n);\nCREATE TABLE app.intake_link_qr_once (\n  id uuid\n);\nALTER TABLE app.intake_link_qr_once ADD COLUMN updated_by uuid;\nCREATE TABLE app.no_audit_columns (\n  x int\n);\n";
        Assert.True(HasUpdatedBy(migrations, "app.mfa_factor"));
        Assert.True(HasUpdatedBy(migrations, "app.intake_link_qr_once"));
        Assert.False(HasUpdatedBy(migrations, "app.no_audit_columns"));
        Assert.Equal(2, UpdatedByProblems(PlantedO8Bad, "bad", t => HasUpdatedBy(migrations, t)).Count);
        Assert.Empty(UpdatedByProblems(PlantedO8Good, "good", t => HasUpdatedBy(migrations, t)));
    }

    // ============================================================================ O9b .missing.txt through a temp file

    internal static List<string> MissingListWriteProblems(string maintenance)
    {
        var region = Run18Gate4KitTests.Member(maintenance, @"public static async Task<int> ArchiveFilesAsync\(");
        if (region.Length == 0) return ["StorageMaintenance.ArchiveFilesAsync not found"];
        region = Regex.Replace(Regex.Replace(region, @"(?m)^\s*//.*$", string.Empty), @"(?m)\s//\s.*$", string.Empty);
        string ValueOf(string expr)
        {
            expr = expr.Trim();
            if (!Regex.IsMatch(expr, @"^\w+$")) return expr;
            var a = Regex.Match(region, $@"\b{Regex.Escape(expr)}\s*=\s*([^;]+);");
            return a.Success ? a.Groups[1].Value : expr;
        }

        bool IsMissing(string expr) => ValueOf(expr).Contains(".missing.txt", StringComparison.Ordinal);
        bool IsTemp(string expr) => Regex.IsMatch(ValueOf(expr), @"Guid\.NewGuid|GetRandomFileName|\.partial|\.tmp|GetTempFileName");

        var problems = new List<string>();
        var writes = Regex.Matches(region, @"File\.(?:WriteAllLines|WriteAllText|WriteAllBytes|AppendAllLines|AppendAllText)(?:Async)?\(\s*([^,]+),").ToList();
        var temps = new List<string>();
        foreach (var w in writes)
        {
            var target = w.Groups[1].Value.Trim();
            if (IsMissing(target) && !IsTemp(target)) problems.Add($"the missing list is written straight to its final name (a failure leaves it half written): {Cut(w.Value)}");
            else if (IsMissing(target) || IsTemp(target)) temps.Add(target);
        }

        var moved = Regex.Matches(region, @"File\.Move\(\s*([^,]+),\s*([^,)]+)").Any(m => temps.Contains(m.Groups[1].Value.Trim()) && IsMissing(m.Groups[2].Value) && !IsTemp(m.Groups[2].Value));
        if (!moved) problems.Add("the missing list is not written to a temporary name and File.Move'd to {tar}.missing.txt");
        return problems;
    }

    private const string PlantedO9bBad = """
        public static class StorageMaintenance
        {
            public static async Task<int> ArchiveFilesAsync(IServiceProvider sp, string tarPath, CancellationToken ct = default)
            {
                await File.WriteAllLinesAsync(tarPath + ".missing.txt", missing, ct);
                return count;
            }
        }
        """;

    private const string PlantedO9bGood = """
        public static class StorageMaintenance
        {
            public static async Task<int> ArchiveFilesAsync(IServiceProvider sp, string tarPath, CancellationToken ct = default)
            {
                var missingPath = tarPath + ".missing.txt";
                var missingTemp = $"{missingPath}.{Guid.NewGuid():N}.partial";
                await File.WriteAllLinesAsync(missingTemp, missing, ct);
                File.Move(missingTemp, missingPath, overwrite: false);
                return count;
            }
        }
        """;

    [Fact] // O9b: ArchiveFilesAsync writes the .missing.txt to a temporary name and moves it into place (never half written under its final name)
    public void O9b_GivenStorageMaintenance_WhenScanned_ThenMissingListWrittenThroughTemp()
    {
        var p = MissingListWriteProblems(Read("backend", "src", "Wrenchwell.Hosting", "StorageMaintenance.cs"));
        Assert.True(p.Count == 0, Problems(p));
    }

    [Fact] // O9b controls
    public void O9b_Control_GivenPlantedArchive_WhenScanned_ThenBadReportedGoodPassed()
    {
        Assert.NotEmpty(MissingListWriteProblems(PlantedO9bBad));
        Assert.Equal("(none)", Problems(MissingListWriteProblems(PlantedO9bGood)));
    }
}
