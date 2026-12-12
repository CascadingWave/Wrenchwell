using System.Text.RegularExpressions;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 18 Gate 4 code review round 2 (CR2, head 95806457), structural layer. QA, red first; the Developer fixes afterwards.
/// CR2-1  deploy/aws/db_ec2_user_data.sh: the data volume is attached after the instance runs (aws_volume_attachment), so the boot script
///        waits for the device in a bounded loop (sleep + counter) and fails loudly (exit non-zero) when it never comes; mkfs runs only on a
///        variable checked with [ -b ... ] || ... exit (never a fallback assignment such as `[ -b "$DEV" ] || DEV=/dev/sdf`) and only when
///        blkid finds no filesystem.
/// CR2-2  deploy/azure/install.sh / install.ps1: reading the existing Key Vault never falls back silently to a new password. The vault
///        lookup, the secret listing (`az keyvault secret list --query [].name`, or an explicit SecretNotFound check) and every secret show
///        stop the script when they fail; no `|| true`; in sh the reading function is never called in a command substitution whose status is
///        ignored (an argument of printf). docs/install/azure.md says a rerun needs Key Vault Secrets Officer.
/// CR2-3  DatabaseSetup.BootstrapManagedAsync: the RESET ROLE in the finally also catches InvalidOperationException (broken connection).
/// CR2-4  scripts/ops/backup.sh (provider mode): files.tar.missing.txt is never deleted unread: it is kept (moved/copied, counted with wc -l
///        and logged) or merged into missing-files.txt after (or appended by) the missing_files line.
/// CR2-5  deploy/azure/modules/postgres-vm.bicep: the VM identity's role assignment is scoped to the pg-admin-password secret, not the vault.
/// CR2-7  install.sh / install.ps1 PLAN lines say `job update` then `job start` (no "job start ... with bootstrap-managed"); kit-verification.md
///        no longer mentions an "--args override"; azure.md no longer says "one user-assigned managed identity".
/// CR2-8  deploy/azure/modules/storage.bicep: a lifecycle rule using daysAfterCreationGreaterThan is described as counted from creation, not
///        "after they stop being current".
/// CR2-9  StorageMaintenance.ArchiveFilesAsync: the partial file name has a random part (Guid / GetRandomFileName), every FileStream is
///        FileMode.CreateNew, and each File.Delete is inside its own try (the original error propagates).
/// Every scanner answers its problems (empty = fine) and has planted controls: a "bad" text (today's form) it must report and a "good" one
/// it must pass. Helpers are reused from Run18Gate4KitTests / Run18Gate4ReviewTests / Run18RoundR3KitTests / Run18RoundR4KitTests.
/// </summary>
public sealed class Run18Gate4Review2Tests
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

    private static List<string> ShLines(string sh) => [.. Run18RoundR4KitTests.NoComments(sh).Split('\n')];

    // ============================================================================ CR2-1 EC2 boot script waits for the data volume

    internal static List<string> DataVolumeProblems(string sh)
    {
        var problems = new List<string>();
        var lines = ShLines(sh);
        var mkfs = lines.FindIndex(l => Regex.IsMatch(l, @"\bmkfs(\.\w+)?\b"));
        if (mkfs < 0) return ["db_ec2_user_data.sh: no mkfs"];
        var before = string.Join("\n", lines.Take(mkfs));

        // a bounded wait loop for the device: while/until/for ... sleep ... with a counter, polling -b or /dev/disk/by-id
        var loopOk = false;
        for (var i = 0; i < mkfs; i++)
        {
            if (!Regex.IsMatch(lines[i], @"^\s*(while|until|for)\b")) continue;
            var loop = string.Join("\n", lines.Skip(i).Take(Math.Min(12, mkfs - i)));
            var polls = Regex.IsMatch(loop, @"-b\s|/dev/disk/by-id|lsblk|nvme");
            var sleeps = Regex.IsMatch(loop, @"\bsleep\s+\d");
            var bounded = Regex.IsMatch(loop, @"\$\(\(\s*\w+\s*\+\s*1\s*\)\)|\bseq\s+\d|\{1\.\.\d+\}|-(lt|le|ge|gt)\s+\d|\b(timeout|TIMEOUT|tries|TRIES|deadline)\b");
            if (polls && sleeps && bounded) loopOk = true;
        }

        if (!loopOk) problems.Add("db_ec2_user_data.sh: no bounded wait loop (while/until/for with sleep and a counter) polling for the data device before mkfs");

        // no fallback assignment of the device
        foreach (var l in lines.Take(mkfs).Where(l => Regex.IsMatch(l, @"\[\s*-b\s[^\]]*\]\s*\|\|\s*\w+=")))
            problems.Add($"db_ec2_user_data.sh: falls back to another device instead of failing: {Cut(l)}");

        // the variable given to mkfs is checked with -b and the script exits when it is not a block device
        var v = Regex.Match(lines[mkfs], @"mkfs\S*[^\n]*""?\$\{?(\w+)\}?""?\s*;?\s*(fi)?\s*$");
        var dev = v.Success ? v.Groups[1].Value : null;
        if (dev is null) problems.Add($"db_ec2_user_data.sh: cannot read the device mkfs formats: {Cut(lines[mkfs])}");
        else
        {
            var d = Regex.Escape(dev);
            var guarded = Regex.IsMatch(before, $@"\[\s*-b\s+""?\$\{{?{d}\}}?""?\s*\]\s*\|\|[^\n]*\bexit\s+[1-9]")
                || Regex.IsMatch(before, $@"if\s+(!\s*\[\s*-b|\[\s*!\s*-b)\s+""?\$\{{?{d}\}}?""?\s*\][^\n]*(\n[^\n]*){{0,3}}?\bexit\s+[1-9]");
            if (!guarded) problems.Add($"db_ec2_user_data.sh: ${dev} is not checked with [ -b \"${dev}\" ] || ... exit before mkfs (the script must fail, not format another path)");
        }

        // mkfs only when blkid finds no filesystem
        var ctx = string.Join("\n", lines.Skip(Math.Max(0, mkfs - 2)).Take(mkfs - Math.Max(0, mkfs - 2) + 1));
        if (!Regex.IsMatch(ctx, @"\bblkid\b")) problems.Add("db_ec2_user_data.sh: mkfs is not guarded by blkid (an existing filesystem would be formatted)");
        return problems;
    }

    private const string PlantedUserDataBad = """
        #!/bin/sh
        set -eu
        dnf install -y docker
        DEV=/dev/nvme1n1
        [ -b "$DEV" ] || DEV=/dev/sdf
        if ! blkid "$DEV" >/dev/null 2>&1; then mkfs.ext4 -L wwpg "$DEV"; fi
        mkdir -p /var/lib/wwpg
        """;

    // waits, but never fails: after the loop it formats whatever $DEV is
    private const string PlantedUserDataBadNoFail = """
        #!/bin/sh
        set -eu
        DEV=/dev/nvme1n1
        i=0
        while [ ! -b "$DEV" ] && [ $i -lt 60 ]; do i=$((i + 1)); sleep 5; done
        if ! blkid "$DEV" >/dev/null 2>&1; then mkfs.ext4 -L wwpg "$DEV"; fi
        """;

    private const string PlantedUserDataGood = """
        #!/bin/sh
        set -eu
        dnf install -y docker
        # the data volume is attached by aws_volume_attachment after the instance runs: wait for it (5 minutes at most)
        VOL=$(printf '%s' "${volume_id}" | tr -d -)
        DEV=""
        i=0
        while [ $i -lt 60 ]; do
          for d in /dev/disk/by-id/nvme-Amazon_Elastic_Block_Store_$VOL /dev/sdf; do
            if [ -b "$d" ]; then DEV=$(readlink -f "$d"); break; fi
          done
          [ -n "$DEV" ] && break
          i=$((i + 1)); sleep 5
        done
        [ -n "$DEV" ] && [ -b "$DEV" ] || { echo "FAILED: the data volume did not appear within 5 minutes" >&2; exit 1; }
        if ! blkid "$DEV" >/dev/null 2>&1; then mkfs.ext4 -L wwpg "$DEV"; fi
        mkdir -p /var/lib/wwpg
        """;

    [Fact] // CR2-1: the EC2 boot script waits (bounded) for the attached data volume, fails loudly when it never comes, never formats a fallback path, mkfs only without a filesystem
    public void CR2_1_GivenEc2UserData_WhenScanned_ThenWaitsForDataVolumeAndFailsLoudly()
    {
        var p = DataVolumeProblems(Read("deploy", "aws", "db_ec2_user_data.sh"));
        Assert.True(p.Count == 0, Problems(p));
    }

    [Fact] // CR2-1 controls
    public void CR2_1_Control_GivenPlantedScripts_WhenScanned_ThenBadReportedGoodPassed()
    {
        var bad = DataVolumeProblems(PlantedUserDataBad);
        Assert.Contains(bad, p => p.Contains("no bounded wait loop", StringComparison.Ordinal));
        Assert.Contains(bad, p => p.Contains("falls back", StringComparison.Ordinal));
        Assert.Contains(DataVolumeProblems(PlantedUserDataBadNoFail), p => p.Contains("|| ... exit", StringComparison.Ordinal));
        Assert.DoesNotContain(DataVolumeProblems(PlantedUserDataBadNoFail), p => p.Contains("no bounded wait loop", StringComparison.Ordinal));
        Assert.Contains(DataVolumeProblems(PlantedUserDataGood.Replace("if ! blkid \"$DEV\" >/dev/null 2>&1; then mkfs.ext4 -L wwpg \"$DEV\"; fi", "mkfs.ext4 -L wwpg \"$DEV\"", StringComparison.Ordinal)),
            p => p.Contains("blkid", StringComparison.Ordinal));
        Assert.Equal("(none)", Problems(DataVolumeProblems(PlantedUserDataGood)));
    }

    // ============================================================================ CR2-2 Key Vault reads never fall back silently

    private static bool ShHandled(string line) =>
        !Regex.IsMatch(line, @"\|\|\s*(true|:)\b|\|\|\s*:\s*$") && Regex.IsMatch(line, @"\|\|\s*(fail|die)\b|\|\|\s*\{[^}]*\bexit\s+[1-9]|\|\|\s*exit\s+[1-9]");

    private static bool Ps1Handled(List<string> code, int i) =>
        Regex.IsMatch(code[i], @"(^|[=\s(])Az\s*[@(]") // the throwing wrapper
        || code.Skip(i + 1).Take(3).Any(l => Regex.IsMatch(l, @"\$LASTEXITCODE\s+-ne\s+0[^\n]*\b(throw|exit\s+[1-9])"));

    internal static List<string> VaultReadProblems(string script, string name, bool ps1)
    {
        var problems = new List<string>();
        var code = ps1 ? Run18Gate4KitTests.CodeLines(script) : Run18Gate4KitTests.CodeLines(Run18RoundR4KitTests.NoComments(script));
        bool Handled(int i) => ps1 ? Ps1Handled(code, i) : ShHandled(code[i]);

        var shows = code.Select((l, i) => (l, i)).Where(x => Regex.IsMatch(x.l, @"keyvault\s+secret\s+show\b|'keyvault'\s*,\s*'secret'\s*,\s*'show'")).ToList();
        if (shows.Count == 0) problems.Add($"{name}: no keyvault secret show (a rerun must reuse the vault's secrets)");
        foreach (var (l, i) in shows.Where(x => !Handled(x.i)))
            problems.Add($"{name}: a failed keyvault secret show does not stop the script (it falls back to a new password): {Cut(l)}");

        var lists = code.Select((l, i) => (l, i)).Where(x => Regex.IsMatch(x.l, @"keyvault\s+secret\s+list\b|'keyvault'\s*,\s*'secret'\s*,\s*'list'")).ToList();
        var codeText = string.Join("\n", code);
        if (lists.Count == 0 && !codeText.Contains("SecretNotFound", StringComparison.Ordinal))
            problems.Add($"{name}: a missing secret is not told apart from a failed read (list the names with az keyvault secret list --query [].name first, or check SecretNotFound)");
        foreach (var (l, i) in lists)
        {
            if (!Regex.IsMatch(l, @"\[\*?\]\.name")) problems.Add($"{name}: the secret list does not read the names ([].name): {Cut(l)}");
            if (!Handled(i)) problems.Add($"{name}: a failed keyvault secret list does not stop the script: {Cut(l)}");
        }

        if (!ps1)
        {
            // the reading function must not run where its failure is ignored: as an argument "$(f ...)" of another command
            var sh = Run18RoundR4KitTests.NoComments(script);
            foreach (Match f in Regex.Matches(sh, @"(?ms)^(\w+)\(\)\s*\{\n(.*?)^\}"))
            {
                if (!Regex.IsMatch(f.Groups[2].Value, @"keyvault\s+secret\s+show")) continue;
                var fn = Regex.Escape(f.Groups[1].Value);
                foreach (var l in code.Where(l => Regex.IsMatch(l, $@"\$\({fn}\b")
                             && !Regex.IsMatch(l, $@"^\s*(export\s+)?\w+=""?\$\({fn}\b[^)]*\)""?\s*(\|\|[^\n]*)?$")))
                    problems.Add($"{name}: {f.Groups[1].Value} runs in a command substitution whose failure is ignored (only NAME=$({f.Groups[1].Value} ...) stops under set -e): {Cut(l)}");
            }
        }

        return problems;
    }

    internal static List<string> VaultLookupProblems(string script, string name, bool ps1)
    {
        var code = ps1 ? Run18Gate4KitTests.CodeLines(script) : Run18Gate4KitTests.CodeLines(Run18RoundR4KitTests.NoComments(script));
        var looks = code.Select((l, i) => (l, i)).Where(x => Regex.IsMatch(x.l, @"keyvault\s+list\b|'keyvault'\s*,\s*'list'")).ToList();
        if (looks.Count == 0) return [$"{name}: no keyvault list (the existing vault is never looked up)"];
        return [.. looks.Where(x => ps1 ? !Ps1Handled(code, x.i) : !ShHandled(x.l))
            .Select(x => $"{name}: a failed keyvault list is taken as \"no vault\" (a first install: every password regenerated): {Cut(x.l)}")];
    }

    internal static List<string> OfficerDocProblems(string md) =>
        md.Split("\n\n").Any(p => p.Contains("Key Vault Secrets Officer", StringComparison.Ordinal) && Regex.IsMatch(p, @"(?i)\b(rerun|re-run|upgrade|run (it )?again)\b"))
            ? []
            : ["docs/install/azure.md: does not say that a rerun (or upgrade) needs Key Vault Secrets Officer (data plane) on the vault"];

    private const string PlantedVaultShBad = """
        set -euo pipefail
        VAULT=$(az keyvault list --resource-group "$RG" --subscription "$SUB" --query '[0].name' -o tsv 2>/dev/null || true)
        secret_or_new() {
          local v=""
          if [ -n "$VAULT" ]; then v=$(az keyvault secret show --vault-name "$VAULT" --name "$1" --query value -o tsv 2>/dev/null || true); fi
          if [ -n "$v" ]; then printf '%s' "$v"; else new_password; fi
        }
        printf '{"a":"%s","b":"%s"}' \
          "$(secret_or_new pg-admin-password)" "$(secret_or_new ww-owner-password)" > "$SECURE"
        """;

    // handles show failures, but still calls the reader inside printf arguments (the subshell's exit is ignored)
    private const string PlantedVaultShBadSubstitution = """
        set -euo pipefail
        VAULT=$(az keyvault list --resource-group "$RG" --subscription "$SUB" --query '[0].name' -o tsv) || fail "az keyvault list"
        NAMES=""
        if [ -n "$VAULT" ]; then NAMES=$(az keyvault secret list --vault-name "$VAULT" --query '[].name' -o tsv) || fail "listing the secrets of $VAULT"; fi
        secret_or_new() {
          if printf '%s\n' "$NAMES" | grep -qx "$1"; then
            az keyvault secret show --vault-name "$VAULT" --name "$1" --query value -o tsv || fail "reading secret $1"
          else new_password; fi
        }
        printf '{"a":"%s"}' "$(secret_or_new pg-admin-password)" > "$SECURE"
        """;

    private const string PlantedVaultShGood = """
        set -euo pipefail
        VAULT=$(az keyvault list --resource-group "$RG" --subscription "$SUB" --query '[0].name' -o tsv) || fail "az keyvault list (cannot tell whether a Key Vault exists)"
        NAMES=""
        if [ -n "$VAULT" ]; then NAMES=$(az keyvault secret list --vault-name "$VAULT" --query '[].name' -o tsv) || fail "listing the secrets of $VAULT (a rerun needs Key Vault Secrets Officer)"; fi
        # a listed secret is read (a failed read stops the script); only an unlisted one is generated (first install)
        secret_or_new() {
          if printf '%s\n' "$NAMES" | grep -qx "$1"; then
            az keyvault secret show --vault-name "$VAULT" --name "$1" --query value -o tsv || fail "reading secret $1"
          else new_password; fi
        }
        PG=$(secret_or_new pg-admin-password)
        OWNER=$(secret_or_new ww-owner-password)
        printf '{"a":"%s","b":"%s"}' "$PG" "$OWNER" > "$SECURE"
        """;

    private const string PlantedVaultPs1Bad = """
            $existing = @{}
            $vault = & az keyvault list --resource-group $ResourceGroup --subscription $SubscriptionId --query '[0].name' -o tsv 2>$null
            if ($LASTEXITCODE -eq 0 -and $vault) {
                foreach ($pair in @(@('pgAdminPassword', 'pg-admin-password'), @('edgeKey', 'edge-key'))) {
                    $value = & az keyvault secret show --vault-name $vault --name $pair[1] --query value -o tsv 2>$null
                    if ($LASTEXITCODE -eq 0 -and $value) { $existing[$pair[0]] = $value }
                }
            }
        """;

    private const string PlantedVaultPs1Good = """
            $existing = @{}
            $vault = & az keyvault list --resource-group $ResourceGroup --subscription $SubscriptionId --query '[0].name' -o tsv
            if ($LASTEXITCODE -ne 0) { throw 'az keyvault list failed (cannot tell whether a Key Vault exists)' }
            if ($vault) {
                $names = & az keyvault secret list --vault-name $vault --query '[].name' -o tsv
                if ($LASTEXITCODE -ne 0) { throw "listing the secrets of $vault failed (a rerun needs Key Vault Secrets Officer)" }
                foreach ($pair in @(@('pgAdminPassword', 'pg-admin-password'), @('edgeKey', 'edge-key'))) {
                    if ($names -contains $pair[1]) {
                        $value = & az keyvault secret show --vault-name $vault --name $pair[1] --query value -o tsv
                        if ($LASTEXITCODE -ne 0 -or -not $value) { throw "reading secret $($pair[1]) failed" }
                        $existing[$pair[0]] = $value
                    }
                }
            }
        """;

    [Fact] // CR2-2: a failed secret show or secret list stops install.sh / install.ps1 (no silent new password); a missing secret is told apart by listing the names first
    public void CR2_2_GivenAzureInstallScripts_WhenScanned_ThenVaultReadFailureStopsScript()
    {
        var p = VaultReadProblems(Read("deploy", "azure", "install.sh"), "install.sh", ps1: false)
            .Concat(VaultReadProblems(Read("deploy", "azure", "install.ps1"), "install.ps1", ps1: true)).ToList();
        Assert.True(p.Count == 0, Problems(p));
    }

    [Fact] // CR2-2 (same rule, the vault lookup): a failed az keyvault list stops the script instead of meaning "no vault, first install"
    public void CR2_2_GivenAzureInstallScripts_WhenScanned_ThenVaultLookupFailureStopsScript()
    {
        var p = VaultLookupProblems(Read("deploy", "azure", "install.sh"), "install.sh", ps1: false)
            .Concat(VaultLookupProblems(Read("deploy", "azure", "install.ps1"), "install.ps1", ps1: true)).ToList();
        Assert.True(p.Count == 0, Problems(p));
    }

    [Fact] // CR2-2: docs/install/azure.md says the installer needs Key Vault Secrets Officer (data plane) on a rerun
    public void CR2_2_GivenAzureGuide_WhenRead_ThenRerunNeedsSecretsOfficer()
    {
        var p = OfficerDocProblems(Read("docs", "install", "azure.md"));
        Assert.True(p.Count == 0, Problems(p));
    }

    [Fact] // CR2-2 controls
    public void CR2_2_Control_GivenPlantedScripts_WhenScanned_ThenBadReportedGoodPassed()
    {
        var shBad = VaultReadProblems(PlantedVaultShBad, "bad sh", ps1: false);
        Assert.Contains(shBad, p => p.Contains("secret show does not stop", StringComparison.Ordinal));
        Assert.Contains(shBad, p => p.Contains("not told apart", StringComparison.Ordinal));
        Assert.Contains(shBad, p => p.Contains("command substitution", StringComparison.Ordinal));
        var sub = VaultReadProblems(PlantedVaultShBadSubstitution, "substitution", ps1: false);
        Assert.Single(sub);
        Assert.Contains("command substitution", sub[0], StringComparison.Ordinal);
        Assert.Equal("(none)", Problems(VaultReadProblems(PlantedVaultShGood, "good sh", ps1: false)));
        var ps1Bad = VaultReadProblems(PlantedVaultPs1Bad, "bad ps1", ps1: true);
        Assert.Contains(ps1Bad, p => p.Contains("secret show does not stop", StringComparison.Ordinal));
        Assert.Contains(ps1Bad, p => p.Contains("not told apart", StringComparison.Ordinal));
        Assert.Equal("(none)", Problems(VaultReadProblems(PlantedVaultPs1Good, "good ps1", ps1: true)));

        Assert.NotEmpty(VaultLookupProblems(PlantedVaultShBad, "bad sh", ps1: false));
        Assert.NotEmpty(VaultLookupProblems(PlantedVaultPs1Bad, "bad ps1", ps1: true));
        Assert.Empty(VaultLookupProblems(PlantedVaultShGood, "good sh", ps1: false));
        Assert.Empty(VaultLookupProblems(PlantedVaultPs1Good, "good ps1", ps1: true));

        Assert.NotEmpty(OfficerDocProblems("## Prerequisites\n\n- An Azure subscription (Owner, or Contributor plus User Access Administrator).\n"));
        Assert.NotEmpty(OfficerDocProblems("Key Vault Secrets Officer is a role.\n\nA rerun reuses the secrets.\n"));
        Assert.Empty(OfficerDocProblems("- On a rerun or upgrade the installer reads the existing secrets: your account needs Key Vault Secrets Officer (data plane) on the vault.\n"));
    }

    // ============================================================================ CR2-3 RESET ROLE catch includes InvalidOperationException

    internal static List<string> ResetRoleCatchProblems(string setup)
    {
        var region = Run18Gate4KitTests.ManagedRegion(setup);
        if (region.Length == 0) return ["DatabaseSetup.BootstrapManagedAsync not found"];
        var fin = Regex.Match(region, @"\bfinally\b");
        if (!fin.Success) return ["BootstrapManagedAsync has no finally block"];
        var tail = region[fin.Index..];
        var reset = tail.IndexOf("\"RESET ROLE\"", StringComparison.Ordinal);
        if (reset < 0) return ["the finally block does not RESET ROLE"];
        var after = tail[reset..];
        var stop = Regex.Match(after, @"\btry\b|REVOKE ww_owner");
        var catches = stop.Success ? after[..stop.Index] : after;
        return Regex.IsMatch(catches, @"catch\s*\(\s*(?:System\.)?(InvalidOperationException|Exception)\b|catch\s*\{|when\s*\([^)]*InvalidOperationException")
            ? []
            : [$"the RESET ROLE in finally does not catch InvalidOperationException (a broken connection skips the revoke and hides the original error): {Cut(catches)}"];
    }

    private const string PlantedResetBad = """
        public static class DatabaseSetup
        {
            public static async Task BootstrapManagedAsync(DatabaseOptions db, bool createDatabase, CancellationToken ct = default)
            {
                try { await ExecAsync(conn, "SET ROLE ww_owner", ct); }
                finally
                {
                    try { await ExecAsync(conn, "RESET ROLE", CancellationToken.None); } catch (NpgsqlException) { /* connection broken: the revoke below reports it */ }
                    try { await ExecAsync(conn, $"REVOKE ww_owner FROM {Ident(self)}", CancellationToken.None); } catch (NpgsqlException e) { throw; }
                }
            }
        }
        """;

    private const string PlantedResetGood = """
        public static class DatabaseSetup
        {
            public static async Task BootstrapManagedAsync(DatabaseOptions db, bool createDatabase, CancellationToken ct = default)
            {
                try { await ExecAsync(conn, "SET ROLE ww_owner", ct); }
                finally
                {
                    try { await ExecAsync(conn, "RESET ROLE", CancellationToken.None); } catch (Exception e) when (e is NpgsqlException or InvalidOperationException) { }
                    try { await ExecAsync(conn, $"REVOKE ww_owner FROM {Ident(self)}", CancellationToken.None); } catch (NpgsqlException e) { throw; }
                }
            }
        }
        """;

    [Fact] // CR2-3: bootstrap-managed's finally RESET ROLE also catches InvalidOperationException, so the revoke still runs and both errors are reported
    public void CR2_3_GivenDatabaseSetup_WhenScanned_ThenResetRoleCatchesInvalidOperation()
    {
        var p = ResetRoleCatchProblems(Read("backend", "src", "Wrenchwell.Data", "Setup", "DatabaseSetup.cs"));
        Assert.True(p.Count == 0, Problems(p));
    }

    [Fact] // CR2-3 controls
    public void CR2_3_Control_GivenPlantedFinally_WhenScanned_ThenBadReportedGoodPassed()
    {
        Assert.NotEmpty(ResetRoleCatchProblems(PlantedResetBad));
        Assert.Empty(ResetRoleCatchProblems(PlantedResetGood));
        Assert.Empty(ResetRoleCatchProblems(PlantedResetBad.Replace("catch (NpgsqlException) {", "catch (NpgsqlException) { } catch (InvalidOperationException) {", StringComparison.Ordinal)));
    }

    // ============================================================================ CR2-4 backup.sh keeps the provider missing list

    internal static List<string> ProviderMissingProblems(string backup)
    {
        var lines = ShLines(backup);
        const string Side = "files.tar.missing.txt";
        var refs = lines.Select((l, i) => (l, i)).Where(x => x.l.Contains(Side, StringComparison.Ordinal)).ToList();
        if (refs.Count == 0) return ["backup.sh: files.tar.missing.txt (the provider missing list) is never read, counted or reported"];
        var problems = new List<string>();
        static bool IsRm(string l) => Regex.IsMatch(l, @"^\s*rm\b");
        var firstRead = refs.FirstOrDefault(x => !IsRm(x.l));
        foreach (var r in refs.Where(x => IsRm(x.l) && (firstRead.l is null || x.i < firstRead.i)))
            problems.Add($"backup.sh: the provider missing list is deleted unread: {Cut(r.l)}");
        if (firstRead.l is null) return problems.Count > 0 ? problems : ["backup.sh: the provider missing list is never read"];

        var mf = lines.FindIndex(l => Regex.IsMatch(l, @"^\s*missing_files\b"));
        var mfAppends = mf >= 0 && Regex.IsMatch(lines[mf], @">>\s*""?\$DIR/missing-files\.txt");
        var merged = refs.Any(x => !IsRm(x.l) && Regex.IsMatch(x.l, @">>?\s*""?\$DIR/missing-files\.txt") && (x.i > mf || mfAppends));
        var kept = false;
        foreach (var (l, _) in refs.Where(x => Regex.IsMatch(x.l, @"^\s*(mv|cp)\b")))
        {
            var dest = Regex.Match(l, @"(?:""?\$DIR/)?([\w.-]+)""?\s*(\|\||;|&&|$)");
            var name = dest.Success ? dest.Groups[1].Value : null;
            if (name is null || name == Side) continue;
            var n = Regex.Escape(name);
            var counted = lines.Any(x => Regex.IsMatch(x, $@"wc\s+-l[^\n]*{n}"));
            var logged = lines.Any(x => Regex.IsMatch(x, @"(^|\|\||&&|;|\bthen)\s*log\s") && x.Contains(name, StringComparison.Ordinal));
            if (counted && logged) kept = true;
        }

        if (!merged && !kept)
            problems.Add("backup.sh: the provider missing list is neither merged into missing-files.txt (after the missing_files line, or appended) nor kept under its own name, counted (wc -l) and logged");
        return problems;
    }

    private const string PlantedBackupBad = """
        else
          tools "$DATABASE" files-archive --out "$(tools_path "$DIR")/files.tar" || die "files-archive failed"
          FILES_COUNT=$(tar_count "$DIR/files.tar") || die "files.tar cannot be read back"
          # missing-files.txt below lists the same rows; this side file is not part of the backup
          rm -f -- "$DIR/files.tar.missing.txt"
        fi
        missing_files "$DATABASE" "$DIR/files.tar" > "$DIR/missing-files.txt"
        MISSING=$(wc -l < "$DIR/missing-files.txt" | tr -d ' ')
        [ "$MISSING" -eq 0 ] || log "WARNING: $MISSING stored-file row(s) have no file in the archive; listed in missing-files.txt"
        """;

    // read, but only into a variable nobody reports, then deleted
    private const string PlantedBackupBadUnreported = """
          tools "$DATABASE" files-archive --out "$(tools_path "$DIR")/files.tar" || die "files-archive failed"
          PROVIDER_MISSING=$(wc -l < "$DIR/files.tar.missing.txt")
          rm -f -- "$DIR/files.tar.missing.txt"
        missing_files "$DATABASE" "$DIR/files.tar" > "$DIR/missing-files.txt"
        """;

    private const string PlantedBackupGoodKeep = """
          tools "$DATABASE" files-archive --out "$(tools_path "$DIR")/files.tar" || die "files-archive failed"
          mv -- "$DIR/files.tar.missing.txt" "$DIR/provider-missing-files.txt"
          PROVIDER_MISSING=$(wc -l < "$DIR/provider-missing-files.txt" | tr -d ' ')
          [ "$PROVIDER_MISSING" -eq 0 ] || log "WARNING: $PROVIDER_MISSING stored file(s) the provider does not hold; listed in provider-missing-files.txt"
        fi
        missing_files "$DATABASE" "$DIR/files.tar" > "$DIR/missing-files.txt"
        """;

    private const string PlantedBackupGoodMerge = """
          tools "$DATABASE" files-archive --out "$(tools_path "$DIR")/files.tar" || die "files-archive failed"
        fi
        missing_files "$DATABASE" "$DIR/files.tar" > "$DIR/missing-files.txt"
        if [ -f "$DIR/files.tar.missing.txt" ]; then
          sort -u "$DIR/missing-files.txt" "$DIR/files.tar.missing.txt" > "$DIR/missing.tmp" && cat "$DIR/missing.tmp" > "$DIR/missing-files.txt"
          rm -f -- "$DIR/files.tar.missing.txt" "$DIR/missing.tmp"
        fi
        MISSING=$(wc -l < "$DIR/missing-files.txt" | tr -d ' ')
        """;

    [Fact] // CR2-4: backup.sh (provider mode) keeps files.tar.missing.txt (kept + counted + logged, or merged into missing-files.txt), never deletes it unread
    public void CR2_4_GivenBackupSh_WhenScanned_ThenProviderMissingListKeptOrMerged()
    {
        var p = ProviderMissingProblems(Read("scripts", "ops", "backup.sh"));
        Assert.True(p.Count == 0, Problems(p));
    }

    [Fact] // CR2-4 controls
    public void CR2_4_Control_GivenPlantedBackups_WhenScanned_ThenBadReportedGoodPassed()
    {
        Assert.Contains(ProviderMissingProblems(PlantedBackupBad), p => p.Contains("deleted unread", StringComparison.Ordinal));
        Assert.Contains(ProviderMissingProblems(PlantedBackupBadUnreported), p => p.Contains("neither merged", StringComparison.Ordinal));
        Assert.Equal("(none)", Problems(ProviderMissingProblems(PlantedBackupGoodKeep)));
        Assert.Equal("(none)", Problems(ProviderMissingProblems(PlantedBackupGoodMerge)));
    }

    // ============================================================================ CR2-5 VM identity scoped to the pg-admin-password secret

    internal static List<string> VmScopeProblems(string bicep)
    {
        var resources = Run18Gate4KitTests.BicepResources(bicep);
        var mine = resources.Where(r => r.Type == "Microsoft.Authorization/roleAssignments" && (Run18Gate4KitTests.PrincipalOf(r) ?? string.Empty).StartsWith("vm.", StringComparison.Ordinal)).ToList();
        if (mine.Count == 0) return ["postgres-vm.bicep: no role assignment for the VM identity (it reads pg-admin-password)"];
        var problems = new List<string>();
        foreach (var r in mine)
        {
            var scope = Run18Gate4KitTests.ScopeOf(r);
            var target = resources.FirstOrDefault(x => x.Symbol == scope);
            if (target is null || target.Type != "Microsoft.KeyVault/vaults/secrets" || target.Name != "pg-admin-password")
                problems.Add($"postgres-vm.bicep: the VM identity's role assignment {r.Symbol} is scoped to {scope ?? "(none)"} ({target?.Type ?? "unknown"}), not the pg-admin-password secret");
        }

        return problems;
    }

    private const string PlantedVmBad = """
        resource kv 'Microsoft.KeyVault/vaults@2023-07-01' existing = { name: keyVaultName }

        resource vm 'Microsoft.Compute/virtualMachines@2024-07-01' = {
          name: '${namePrefix}-pgvm'
          identity: { type: 'SystemAssigned' }
        }

        resource read 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
          name: guid(kv.id, vm.id, secretsUser)
          scope: kv
          properties: { roleDefinitionId: secretsUser, principalId: vm.identity.principalId, principalType: 'ServicePrincipal' }
        }
        """;

    private const string PlantedVmGood = """
        resource kv 'Microsoft.KeyVault/vaults@2023-07-01' existing = { name: keyVaultName }
        resource pgSecret 'Microsoft.KeyVault/vaults/secrets@2023-07-01' existing = { parent: kv, name: 'pg-admin-password' }

        resource vm 'Microsoft.Compute/virtualMachines@2024-07-01' = {
          name: '${namePrefix}-pgvm'
          identity: { type: 'SystemAssigned' }
        }

        resource read 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
          name: guid(pgSecret.id, vm.id, secretsUser)
          scope: pgSecret
          properties: { roleDefinitionId: secretsUser, principalId: vm.identity.principalId, principalType: 'ServicePrincipal' }
        }
        """;

    [Fact] // CR2-5: the PostgreSQL VM identity's Key Vault Secrets User role is scoped to the pg-admin-password secret, not the vault
    public void CR2_5_GivenPostgresVmBicep_WhenScanned_ThenVmRoleScopedToPgAdminSecret()
    {
        var p = VmScopeProblems(Read("deploy", "azure", "modules", "postgres-vm.bicep"));
        Assert.True(p.Count == 0, Problems(p));
    }

    [Fact] // CR2-5 controls
    public void CR2_5_Control_GivenPlantedBicep_WhenScanned_ThenBadReportedGoodPassed()
    {
        Assert.NotEmpty(VmScopeProblems(PlantedVmBad));
        Assert.NotEmpty(VmScopeProblems(PlantedVmGood.Replace("name: 'pg-admin-password'", "name: 'ww-owner-password'", StringComparison.Ordinal)));
        Assert.Equal("(none)", Problems(VmScopeProblems(PlantedVmGood)));
    }

    // ============================================================================ CR2-7 plan lines and docs say update-then-start

    internal static List<string> PlanLineProblems(string script, string name)
    {
        var plans = script.Split('\n').Where(l => Regex.IsMatch(l, @"^\s*(Plan|plan)\s") && Regex.IsMatch(l, @"containerapp\s+job\s+(start|update)")).ToList();
        if (plans.Count == 0) return [$"{name}: no PLAN line for the tools steps"];
        var problems = new List<string>();
        foreach (var l in plans)
        {
            var upd = l.IndexOf("job update", StringComparison.Ordinal);
            var start = l.IndexOf("job start", StringComparison.Ordinal);
            if (Regex.IsMatch(l, @"job\s+start\b[^,;]*\bwith\b")) problems.Add($"{name}: the PLAN line says job start ... with (the override form): {Cut(l)}");
            if (upd < 0 || start < 0 || start < upd) problems.Add($"{name}: the PLAN line does not say job update, then job start: {Cut(l)}");
        }

        return problems;
    }

    internal static List<string> StaleDocProblems(string kitVerification, string azure)
    {
        var problems = new List<string>();
        foreach (var l in kitVerification.Split('\n').Where(l => Regex.IsMatch(l, @"(?i)--args`?\s+override")))
            problems.Add($"kit-verification.md still mentions the --args override: {Cut(l)}");
        foreach (var l in azure.Split('\n').Where(l => Regex.IsMatch(l, @"(?i)\bone user-assigned managed identity\b")))
            problems.Add($"azure.md still says one user-assigned managed identity (there are two since CSE-D-1): {Cut(l)}");
        return problems;
    }

    [Fact] // CR2-7: install.sh / install.ps1 PLAN lines for the tools steps say job update, then job start (no "job start ... with")
    public void CR2_7_GivenAzureInstallScripts_WhenPlanLinesRead_ThenUpdateThenStart()
    {
        var p = PlanLineProblems(Read("deploy", "azure", "install.sh"), "install.sh").Concat(PlanLineProblems(Read("deploy", "azure", "install.ps1"), "install.ps1")).ToList();
        Assert.True(p.Count == 0, Problems(p));
    }

    [Fact] // CR2-7: kit-verification.md no longer mentions the "--args override"; azure.md no longer says "one user-assigned managed identity"
    public void CR2_7_GivenInstallDocs_WhenRead_ThenNoStaleOverrideOrSingleIdentity()
    {
        var p = StaleDocProblems(Read("docs", "install", "kit-verification.md"), Read("docs", "install", "azure.md"));
        Assert.True(p.Count == 0, Problems(p));
    }

    [Fact] // CR2-7 controls
    public void CR2_7_Control_GivenPlantedLines_WhenScanned_ThenBadReportedGoodPassed()
    {
        Assert.NotEmpty(PlanLineProblems("  plan \"az containerapp job start --name <prefix>-tools with bootstrap-managed --create-database, then migrate, then bootstrap-verify (each waited for)\"\n", "bad sh"));
        Assert.NotEmpty(PlanLineProblems("    Plan 'az containerapp job start --name <prefix>-tools with bootstrap-managed --create-database, then migrate'\n", "bad ps1"));
        Assert.Empty(PlanLineProblems("  plan \"for bootstrap-managed --create-database, then migrate, then bootstrap-verify: az containerapp job update --container-name tools --args <step>, then az containerapp job start (each waited for)\"\n", "good sh"));
        Assert.Equal(2, StaleDocProblems("3. Container Apps: ... the tools job `--args` override; probes.\n", "| Identity | one user-assigned managed identity | reads Key Vault |\n").Count);
        Assert.Empty(StaleDocProblems("3. Container Apps: ... the tools job update --args then start; probes.\n", "| Identity | two user-assigned managed identities (apps, tools) | ... |\n"));
    }

    // ============================================================================ CR2-8 storage lifecycle comment matches the rule

    internal static List<string> LifecycleCommentProblems(string bicep)
    {
        var lines = bicep.Split('\n');
        var problems = new List<string>();
        for (var i = 0; i < lines.Length; i++)
        {
            if (!Regex.IsMatch(lines[i], @"^resource\s+\w+\s+'Microsoft\.Storage/storageAccounts/managementPolicies@")) continue;
            var c = i - 1;
            while (c >= 0 && Regex.IsMatch(lines[c], @"^\s*//")) c--;
            var end = Array.FindIndex(lines, i + 1, l => l == "}");
            var body = string.Join("\n", lines[(i + 1)..(end < 0 ? lines.Length : end)]);
            var comments = string.Join("\n", lines[(c + 1)..i].Concat(body.Split('\n').Where(l => Regex.IsMatch(l, @"^\s*//"))));
            if (!body.Contains("daysAfterCreationGreaterThan", StringComparison.Ordinal)) continue;
            if (Regex.IsMatch(comments, @"(?i)stop(s)? being current|noncurrent|non-current"))
                problems.Add("storage.bicep: the lifecycle comment counts from when versions stop being current, but the rule uses daysAfterCreationGreaterThan (counted from the version's creation)");
            if (!Regex.IsMatch(comments, @"(?i)\bcreat(ed|ion)\b"))
                problems.Add("storage.bicep: the lifecycle comment does not say the days count from the version's creation (daysAfterCreationGreaterThan)");
        }

        return problems;
    }

    private const string PlantedLifecycleBad = """
        // Gate 4 (CSE-C-3, retention): previous versions in the files container are
        // deleted 30 days after they stop being current; the backups container keeps its versions
        resource lifecycle 'Microsoft.Storage/storageAccounts/managementPolicies@2023-05-01' = {
          parent: sa
          properties: {
            policy: { rules: [ { definition: { actions: { version: { delete: { daysAfterCreationGreaterThan: 30 } } } } } ] }
          }
        }
        """;

    private const string PlantedLifecycleGood = """
        // Gate 4 (CSE-C-3, retention): previous versions in the files container are deleted 30 days after the version was created
        // (daysAfterCreationGreaterThan); the backups container keeps its versions
        resource lifecycle 'Microsoft.Storage/storageAccounts/managementPolicies@2023-05-01' = {
          parent: sa
          properties: {
            policy: { rules: [ { definition: { actions: { version: { delete: { daysAfterCreationGreaterThan: 30 } } } } } ] }
          }
        }
        """;

    [Fact] // CR2-8: storage.bicep's version-delete comment matches daysAfterCreationGreaterThan (counted from creation, not "after they stop being current")
    public void CR2_8_GivenStorageBicep_WhenScanned_ThenLifecycleCommentMatchesRule()
    {
        var p = LifecycleCommentProblems(Read("deploy", "azure", "modules", "storage.bicep"));
        Assert.True(p.Count == 0, Problems(p));
    }

    [Fact] // CR2-8 controls
    public void CR2_8_Control_GivenPlantedBicep_WhenScanned_ThenBadReportedGoodPassed()
    {
        Assert.NotEmpty(LifecycleCommentProblems(PlantedLifecycleBad));
        Assert.Empty(LifecycleCommentProblems(PlantedLifecycleGood));
    }

    // ============================================================================ CR2-9 ArchiveFilesAsync partial file

    internal static List<string> PartialFileProblems(string maintenance)
    {
        var region = Run18Gate4KitTests.Member(maintenance, @"public static async Task<int> ArchiveFilesAsync\(");
        if (region.Length == 0) return ["StorageMaintenance.ArchiveFilesAsync not found"];
        region = Regex.Replace(Regex.Replace(region, @"(?m)^\s*//.*$", string.Empty), @"(?m)\s//\s.*$", string.Empty);
        var problems = new List<string>();

        var move = Regex.Match(region, @"File\.Move\(\s*(\w+)\s*,");
        if (!move.Success) problems.Add("ArchiveFilesAsync does not File.Move a partial file into place");
        else
        {
            var v = Regex.Escape(move.Groups[1].Value);
            var assign = Regex.Match(region, $@"\b{v}\s*=\s*([^;]+);");
            if (!assign.Success || !Regex.IsMatch(assign.Groups[1].Value, @"Guid\.NewGuid|GetRandomFileName|RandomNumberGenerator|Random\.Shared"))
                problems.Add($"the partial file name is not unique per run (no Guid / random part): {(assign.Success ? Cut(assign.Value) : move.Groups[1].Value)}");
        }

        var streams = Regex.Matches(region, @"new\s+FileStream\s*\([^;]*").Select(m => m.Value).ToList();
        if (streams.Count == 0) problems.Add("ArchiveFilesAsync opens no FileStream");
        foreach (var s in streams.Where(s => !s.Contains("FileMode.CreateNew", StringComparison.Ordinal)))
            problems.Add($"a FileStream is not opened with FileMode.CreateNew: {Cut(s)}");

        var deletes = Regex.Matches(region, @"File\.Delete\(").ToList();
        if (deletes.Count == 0) problems.Add("ArchiveFilesAsync never deletes the partial file on failure");
        foreach (var d in deletes)
        {
            var pre = region[Math.Max(0, d.Index - 80)..d.Index];
            if (!Regex.IsMatch(pre, @"\btry\s*\{\s*(if\s*\([^{}]*\)\s*)?$"))
                problems.Add("a File.Delete in ArchiveFilesAsync is not inside its own try (a failing delete would replace the original error)");
        }

        return problems;
    }

    private const string PlantedPartialBad = """
        public static class StorageMaintenance
        {
            public static async Task<int> ArchiveFilesAsync(IServiceProvider sp, string tarPath, CancellationToken ct = default)
            {
                var partial = tarPath + ".partial";
                try
                {
                    await WriteArchiveAsync(partial);
                    File.Move(partial, tarPath, overwrite: false);
                }
                catch
                {
                    File.Delete(partial);
                    throw;
                }

                return 0;

                async Task WriteArchiveAsync(string path)
                {
                    await using var file = new FileStream(path, FileMode.Create, FileAccess.Write);
                }
            }

            public static async Task<(int Written, int Skipped)> RestoreFilesAsync(IServiceProvider sp, string tarPath, CancellationToken ct = default) => (0, 0);
        }
        """;

    private const string PlantedPartialGood = """
        public static class StorageMaintenance
        {
            public static async Task<int> ArchiveFilesAsync(IServiceProvider sp, string tarPath, CancellationToken ct = default)
            {
                var partial = $"{tarPath}.{Guid.NewGuid():N}.partial";
                try
                {
                    await WriteArchiveAsync(partial);
                    File.Move(partial, tarPath, overwrite: false);
                }
                catch
                {
                    try { File.Delete(partial); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                    throw;
                }

                return 0;

                async Task WriteArchiveAsync(string path)
                {
                    await using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
                }
            }

            public static async Task<(int Written, int Skipped)> RestoreFilesAsync(IServiceProvider sp, string tarPath, CancellationToken ct = default) => (0, 0);
        }
        """;

    [Fact] // CR2-9: ArchiveFilesAsync's partial file has a unique (random) name, is opened CreateNew, and its cleanup delete cannot replace the original error
    public void CR2_9_GivenStorageMaintenance_WhenScanned_ThenPartialUniqueCreateNewAndGuardedDelete()
    {
        var p = PartialFileProblems(Read("backend", "src", "Wrenchwell.Hosting", "StorageMaintenance.cs"));
        Assert.True(p.Count == 0, Problems(p));
    }

    [Fact] // CR2-9 controls
    public void CR2_9_Control_GivenPlantedArchive_WhenScanned_ThenBadReportedGoodPassed()
    {
        var bad = PartialFileProblems(PlantedPartialBad);
        Assert.Contains(bad, p => p.Contains("not unique", StringComparison.Ordinal));
        Assert.Contains(bad, p => p.Contains("CreateNew", StringComparison.Ordinal));
        Assert.Contains(bad, p => p.Contains("own try", StringComparison.Ordinal));
        Assert.Equal("(none)", Problems(PartialFileProblems(PlantedPartialGood)));
    }
}
