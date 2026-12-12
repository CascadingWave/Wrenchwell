using System.Text.RegularExpressions;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 18 Gate 4 fix loop (Compliance/Security findings), structural layer: product source shapes that a behaviour test cannot reach cheaply,
/// and the Azure/AWS install kits, the ops scripts and the install docs. QA, red first; the Developer fixes afterwards.
/// Every scanner is a static method answering its problems (empty = fine) and has planted controls on inline text: a "bad" text it must
/// report (proof it can fail; today's form where there is one) and a "good" text it must pass (proof it can pass). Helpers are reused from
/// Run18RoundR3KitTests (Blocks, Params, HasSecure) and Run18RoundR4KitTests (HclBlocks, Resources, Label, N, NoComments), never copied.
/// Product source: G4-C4 (stream, no whole-object buffer), G4-C10 (per-key compensation, original rethrown), G4-B2 (success message),
/// G4-B3 (the finally REVOKE cannot replace the original exception), G4-B4 (no plain password interpolated in bootstrap-managed).
/// Kits: G4-E1, E6, E3, E4, C3, D1, D2, D3/E2, D4, D6, D8, D9, A1, C8, C9, F2, A5 (see each test).
/// </summary>
public sealed class Run18Gate4KitTests
{
    private static string RepoRoot => Path.GetDirectoryName(RepoPaths.Backend)!;

    private static string Read(params string[] parts)
    {
        var path = Path.Combine([RepoRoot, .. parts]);
        Assert.True(File.Exists(path), $"{string.Join('/', parts)} exists");
        return Run18RoundR4KitTests.N(File.ReadAllText(path));
    }

    private static string Src(params string[] parts) => Read(["backend", "src", .. parts]);

    private static string Problems(List<string> p) => p.Count == 0 ? "(none)" : string.Join("; ", p);

    // ============================================================================ C# region helpers

    /// <summary>The text of a member from the line matching <paramref name="signature"/> (after <paramref name="after"/>, when given) up to
    /// the next member declaration at the same 4-space indent (or the end of the type). Empty when not found.</summary>
    internal static string Member(string src, string signature, string? after = null)
    {
        var from = 0;
        if (after is not null)
        {
            var a = Regex.Match(src, after);
            if (!a.Success) return string.Empty;
            from = a.Index;
        }

        var m = new Regex(signature).Match(src, from);
        if (!m.Success) return string.Empty;
        var lineStart = src.LastIndexOf('\n', m.Index) + 1;
        var next = Regex.Match(src[(m.Index + m.Length)..], @"\n    (public|private|internal|protected)\s|\n\}");
        return next.Success ? src[lineStart..(m.Index + m.Length + next.Index)] : src[lineStart..];
    }

    // ============================================================================ G4-C4 streaming backup-get / backup-put

    internal static List<string> StreamProblems(string maintenance, string storage)
    {
        var problems = new List<string>();
        var get = Member(maintenance, @"public static async Task<int> GetBackupAsync\(");
        if (get.Length == 0) problems.Add("StorageMaintenance.GetBackupAsync not found");
        else if (get.Contains("ReadAllBytes", StringComparison.Ordinal)) problems.Add("GetBackupAsync hashes a copied file with File.ReadAllBytes(Async) (a whole backup in memory); hash a stream");
        var open = Member(storage, @"public async Task<Stream\?> OpenBackupAsync\(", @"class S3FileStore\b");
        if (open.Length == 0) problems.Add("S3FileStore.OpenBackupAsync not found");
        else if (Regex.IsMatch(open, @"new\s+MemoryStream\s*\(")) problems.Add("S3FileStore.OpenBackupAsync copies the whole object into a MemoryStream; return the response stream (wrapped so the response is disposed with it)");
        return problems;
    }

    private const string PlantedMaintenanceBad = """
        public static class StorageMaintenance
        {
            public static async Task<int> GetBackupAsync(IServiceProvider sp, string name, string toParent, CancellationToken ct = default)
            {
                if (!File.Exists(path) || !string.Equals(Hex(await File.ReadAllBytesAsync(path, ct)), parts[0].Trim(), StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("x");
                return 0;
            }

            private static string Hex(byte[] bytes) => "";
        }
        """;

    private const string PlantedMaintenanceGood = """
        public static class StorageMaintenance
        {
            public static async Task<int> GetBackupAsync(IServiceProvider sp, string name, string toParent, CancellationToken ct = default)
            {
                await using var f = File.OpenRead(path);
                var hash = Convert.ToHexStringLower(await SHA256.HashDataAsync(f, ct));
                return 0;
            }
        }
        """;

    private const string PlantedStorageBad = """
        public sealed class AzureBlobFileStore
        {
            public async Task<Stream?> OpenBackupAsync(string key, CancellationToken ct = default) => await Task.FromResult<Stream?>(null);
        }

        public sealed class S3FileStore(IAmazonS3 client, string bucket, string? backupBucket) : IFileStore, IBackupObjectStore
        {
            public async Task<Stream?> OpenBackupAsync(string key, CancellationToken ct = default)
            {
                using var res = await client.GetObjectAsync(Backups, key, ct);
                var ms = new MemoryStream();
                await res.ResponseStream.CopyToAsync(ms, ct);
                return ms;
            }

            public async Task<IReadOnlyList<string>> ListBackupKeysAsync(string prefix, CancellationToken ct = default) => [];
        }
        """;

    private const string PlantedStorageGood = """
        public sealed class S3FileStore(IAmazonS3 client, string bucket, string? backupBucket) : IFileStore, IBackupObjectStore
        {
            public async Task<Stream?> OpenBackupAsync(string key, CancellationToken ct = default)
            {
                var res = await client.GetObjectAsync(Backups, key, ct);
                return new ResponseStream(res);
            }

            public async Task<IReadOnlyList<string>> ListBackupKeysAsync(string prefix, CancellationToken ct = default) => [];
        }
        """;

    [Fact] // G4-C4: backup-get hashes each copied file from a stream (no File.ReadAllBytesAsync) and S3 OpenBackupAsync does not buffer the whole object in a MemoryStream
    public void G4_C4_GivenStorageMaintenanceAndS3Store_WhenScanned_ThenBackupsAreStreamed()
    {
        var p = StreamProblems(Src("Wrenchwell.Hosting", "StorageMaintenance.cs"), Src("Wrenchwell.Modules.Files", "Storage.cs"));
        Assert.True(p.Count == 0, Problems(p));
    }

    [Fact] // G4-C4 controls: today's buffering forms are reported; streaming forms pass
    public void G4_C4_Control_GivenPlantedSources_WhenScanned_ThenBadReportedGoodPassed()
    {
        Assert.Equal(2, StreamProblems(PlantedMaintenanceBad, PlantedStorageBad).Count);
        Assert.Empty(StreamProblems(PlantedMaintenanceGood, PlantedStorageGood));
    }

    // ============================================================================ G4-C10 tenant-import compensation

    internal static List<string> CompensationProblems(string import)
    {
        var m = Regex.Match(import, @"foreach\s*\(\s*var\s+(\w+)\s+in\s+written\s*\)");
        if (!m.Success) return ["no compensation loop 'foreach (var key in written)' in TenantImport"];
        var tail = import[m.Index..Math.Min(import.Length, m.Index + 900)];
        var problems = new List<string>();
        var del = tail.IndexOf("DeleteAsync", StringComparison.Ordinal);
        var tryAt = Regex.Match(tail, @"\btry\b");
        if (del < 0) problems.Add("the compensation loop does not delete");
        else if (!tryAt.Success || tryAt.Index > del) problems.Add("the per-key delete is not inside a try (one failed delete stops the compensation and replaces the original exception)");
        else if (!Regex.IsMatch(tail[del..], @"\bcatch\b")) problems.Add("the per-key delete has no catch");
        if (!Regex.IsMatch(tail, @"\bthrow\s*;")) problems.Add("the original exception is not rethrown (throw;) after the compensation");
        return problems;
    }

    [Fact] // G4-C10: tenant-import's compensation deletes each written key in its own try/catch and then rethrows the original exception
    public void G4_C10_GivenTenantImport_WhenScanned_ThenPerKeyCatchAndOriginalRethrown()
    {
        var p = CompensationProblems(Src("Wrenchwell.Tools", "TenantImport.cs"));
        Assert.True(p.Count == 0, Problems(p));
    }

    [Fact] // G4-C10 controls: today's form is reported; a per-key try/catch with throw; passes
    public void G4_C10_Control_GivenPlantedLoops_WhenScanned_ThenBadReportedGoodPassed()
    {
        Assert.NotEmpty(CompensationProblems("""
            catch
            {
                foreach (var key in written) await store.DeleteAsync(key, CancellationToken.None);
                throw;
            }
            """));
        Assert.Empty(CompensationProblems("""
            catch
            {
                foreach (var key in written)
                {
                    try { await store.DeleteAsync(key, CancellationToken.None); }
                    catch (Exception ex) { Console.Error.WriteLine($"tenant-import: {key} could not be removed ({ex.GetType().Name})"); }
                }

                throw;
            }
            """));
    }

    // ============================================================================ G4-B2 / G4-B3 / G4-B4 bootstrap-managed

    internal static List<string> SuccessMessageProblems(string program)
    {
        var line = program.Split('\n').FirstOrDefault(l => l.Contains("bootstrap-managed ok", StringComparison.Ordinal));
        if (line is null) return ["no 'bootstrap-managed ok' message in Tools Program.cs"];
        var problems = new List<string>();
        if (line.Contains("holds no ww_owner membership", StringComparison.Ordinal)) problems.Add("the message claims the administrator holds no ww_owner membership (it keeps its ADMIN membership)");
        if (!Regex.IsMatch(line, @"no (SET or INHERIT|INHERIT or SET)\b", RegexOptions.IgnoreCase)) problems.Add("the message does not say the administrator holds no SET or INHERIT membership in ww_owner");
        return problems;
    }

    [Fact] // G4-B2: the bootstrap-managed success line says the administrator holds no SET or INHERIT membership, not "no ww_owner membership"
    public void G4_B2_GivenToolsProgram_WhenScanned_ThenSuccessMessageIsAccurate()
    {
        var p = SuccessMessageProblems(Src("Wrenchwell.Tools", "Program.cs"));
        Assert.True(p.Count == 0, Problems(p));
    }

    [Fact] // G4-B2 controls
    public void G4_B2_Control_GivenPlantedMessages_WhenScanned_ThenBadReportedGoodPassed()
    {
        Assert.Equal(2, SuccessMessageProblems("""Console.WriteLine($"bootstrap-managed ok: roles ...; administrator {db.AdminLogin} holds no ww_owner membership");""").Count);
        Assert.Empty(SuccessMessageProblems("""Console.WriteLine($"bootstrap-managed ok: roles ...; administrator {db.AdminLogin} keeps ADMIN on ww_owner and holds no SET or INHERIT membership");"""));
    }

    internal static string ManagedRegion(string setup) => Member(setup, @"public static async Task BootstrapManagedAsync\(");

    internal static List<string> FinallyRevokeProblems(string setup)
    {
        var region = ManagedRegion(setup);
        if (region.Length == 0) return ["DatabaseSetup.BootstrapManagedAsync not found"];
        var fin = Regex.Match(region, @"\bfinally\b");
        if (!fin.Success) return ["BootstrapManagedAsync has no finally block"];
        var tail = region[fin.Index..];
        var problems = new List<string>();
        var revoke = tail.IndexOf("REVOKE ww_owner", StringComparison.Ordinal);
        if (revoke < 0) return ["the finally block does not revoke ww_owner"];
        if (!Regex.IsMatch(tail, @"\btry\s*\{(?:(?!\bcatch\b)[\s\S])*REVOKE ww_owner")) problems.Add("the REVOKE in finally is not inside its own try (a failing REVOKE replaces the original exception)");
        if (!Regex.IsMatch(tail[revoke..], @"\bcatch\b")) problems.Add("the REVOKE in finally has no catch");
        if (!Regex.IsMatch(tail, @"AggregateException|membership may remain", RegexOptions.IgnoreCase)) problems.Add("a failed REVOKE is not reported with the original exception (AggregateException, or a message 'membership may remain')");
        return problems;
    }

    internal static List<string> PlainPasswordProblems(string setup)
    {
        var region = ManagedRegion(setup);
        if (region.Length == 0) return ["DatabaseSetup.BootstrapManagedAsync not found"];
        return [.. Regex.Matches(region, @"PASSWORD\s+'\{passwords\[[^\n]*").Select(m => "plain password interpolated into SQL: " + m.Value.Trim()[..Math.Min(60, m.Value.Trim().Length)])];
    }

    private const string PlantedManagedBad = """
        public static class DatabaseSetup
        {
            public static async Task BootstrapManagedAsync(DatabaseOptions db, bool createDatabase, CancellationToken ct = default)
            {
                await ExecAsync(conn, $"ALTER ROLE {role} LOGIN NOCREATEDB NOCREATEROLE PASSWORD '{passwords[role]}'", ct);
                await ExecAsync(conn, $"GRANT ww_owner TO {Ident(self)} WITH SET TRUE, INHERIT FALSE", ct);
                try
                {
                    await ExecAsync(conn, "SET ROLE ww_owner", ct);
                }
                finally
                {
                    try { await ExecAsync(conn, "RESET ROLE", CancellationToken.None); } catch (NpgsqlException) { }
                    await ExecAsync(conn, $"REVOKE ww_owner FROM {Ident(self)}", CancellationToken.None);
                }
            }

            private static Dictionary<string, string> ReadRolePasswords(DatabaseOptions db) => [];
        }
        """;

    private const string PlantedManagedGood = """
        public static class DatabaseSetup
        {
            public static async Task BootstrapManagedAsync(DatabaseOptions db, bool createDatabase, CancellationToken ct = default)
            {
                await ExecAsync(conn, $"ALTER ROLE {role} LOGIN NOCREATEDB NOCREATEROLE PASSWORD '{ScramVerifier(passwords[role])}'", ct);
                Exception? failure = null;
                try
                {
                    await ExecAsync(conn, "SET ROLE ww_owner", ct);
                }
                catch (Exception ex)
                {
                    failure = ex;
                    throw;
                }
                finally
                {
                    try { await ExecAsync(conn, "RESET ROLE", CancellationToken.None); } catch (NpgsqlException) { }
                    try
                    {
                        await ExecAsync(conn, $"REVOKE ww_owner FROM {Ident(self)}", CancellationToken.None);
                    }
                    catch (NpgsqlException revokeFailed) when (failure is not null)
                    {
                        throw new AggregateException("bootstrap-managed failed and the ww_owner membership may remain", failure, revokeFailed);
                    }
                }
            }
        }
        """;

    [Fact] // G4-B3: the REVOKE of ww_owner in bootstrap-managed's finally is in its own try/catch that keeps the original exception (AggregateException or "membership may remain")
    public void G4_B3_GivenDatabaseSetup_WhenScanned_ThenFinallyRevokeKeepsOriginalException()
    {
        var p = FinallyRevokeProblems(Src("Wrenchwell.Data", "Setup", "DatabaseSetup.cs"));
        Assert.True(p.Count == 0, Problems(p));
    }

    [Fact] // G4-B3 controls
    public void G4_B3_Control_GivenPlantedFinally_WhenScanned_ThenBadReportedGoodPassed()
    {
        Assert.NotEmpty(FinallyRevokeProblems(PlantedManagedBad));
        Assert.Empty(FinallyRevokeProblems(PlantedManagedGood));
    }

    [Fact] // G4-B4: bootstrap-managed never interpolates a plain password (PASSWORD '{passwords[...]}'); it sends the SCRAM-SHA-256 verifier
    public void G4_B4_GivenDatabaseSetup_WhenScanned_ThenNoPlainPasswordInBootstrapManaged()
    {
        var p = PlainPasswordProblems(Src("Wrenchwell.Data", "Setup", "DatabaseSetup.cs"));
        Assert.True(p.Count == 0, Problems(p));
    }

    [Fact] // G4-B4 controls
    public void G4_B4_Control_GivenPlantedSql_WhenScanned_ThenBadReportedGoodPassed()
    {
        Assert.Single(PlainPasswordProblems(PlantedManagedBad));
        Assert.Empty(PlainPasswordProblems(PlantedManagedGood));
    }

    // ============================================================================ Terraform helpers

    private static Run18RoundR4KitTests.HclBlock? Res(string tf, string type, string? name = null) =>
        Run18RoundR4KitTests.Resources(tf, type).FirstOrDefault(b => name is null || Run18RoundR4KitTests.Label(b) == name);

    /// <summary>The body of the first nested block "name {" ... matching "}" inside a Terraform block body (brace counting); empty when absent.</summary>
    internal static string Nested(string body, string name)
    {
        var m = Regex.Match(body, $@"(?m)^\s*{Regex.Escape(name)}\s*\{{");
        if (!m.Success) return string.Empty;
        var depth = 0;
        for (var i = m.Index + m.Length - 1; i < body.Length; i++)
        {
            if (body[i] == '{') depth++;
            else if (body[i] == '}' && --depth == 0) return body[m.Index..(i + 1)];
        }

        return body[m.Index..];
    }

    internal static List<string> IgnoreChanges(string lifecycle)
    {
        var m = Regex.Match(lifecycle, @"ignore_changes\s*=\s*\[([^\]]*)\]");
        return m.Success ? [.. m.Groups[1].Value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)] : [];
    }

    // ============================================================================ G4-E1 EC2 fallback instance and data volume

    internal static List<string> Ec2Problems(string tf)
    {
        var problems = new List<string>();
        var db = Res(tf, "aws_instance", "db");
        if (db is null) return ["no resource aws_instance.db"];
        var life = Nested(db.Body, "lifecycle");
        if (life.Length == 0) problems.Add("aws_instance.db has no lifecycle block");
        var ignored = IgnoreChanges(life);
        foreach (var a in new[] { "ami", "user_data" }) if (!ignored.Contains(a)) problems.Add($"aws_instance.db lifecycle ignore_changes lacks {a} (a new AMI or user data would replace the database instance)");
        if (!Run18RoundR4KitTests.HasAttr(life, "prevent_destroy", "true")) problems.Add("aws_instance.db lifecycle prevent_destroy = true missing");
        if (!Run18RoundR4KitTests.HasAttr(db.Body, "disable_api_termination", "true")) problems.Add("aws_instance.db disable_api_termination = true missing");
        if (Regex.IsMatch(db.Body, @"(?m)^\s*ebs_block_device\s*\{")) problems.Add("the data disk is an inline ebs_block_device of aws_instance.db (it goes with the instance); use a separate aws_ebs_volume");
        var vols = Run18RoundR4KitTests.Resources(tf, "aws_ebs_volume");
        if (vols.Count == 0) problems.Add("no separate aws_ebs_volume for the database data");
        else if (!vols.Any(v => Run18RoundR4KitTests.HasAttr(Nested(v.Body, "lifecycle"), "prevent_destroy", "true"))) problems.Add("the aws_ebs_volume has no lifecycle prevent_destroy = true");
        if (Run18RoundR4KitTests.Resources(tf, "aws_volume_attachment").Count == 0) problems.Add("no aws_volume_attachment for the data volume");
        return problems;
    }

    private const string PlantedEc2Bad = """
        resource "aws_instance" "db" {
          count = 1
          ami   = data.aws_ssm_parameter.al2023[0].value
          ebs_block_device {
            device_name = "/dev/sdf"
            volume_size = 64
          }
          user_data = templatefile("x.sh", {})
        }
        """;

    private const string PlantedEc2Good = """
        resource "aws_instance" "db" {
          count                   = 1
          ami                     = data.aws_ssm_parameter.al2023[0].value
          disable_api_termination = true
          user_data               = templatefile("x.sh", {})
          lifecycle {
            ignore_changes  = [ami, user_data]
            prevent_destroy = true
          }
        }

        resource "aws_ebs_volume" "pgdata" {
          count     = 1
          size      = 64
          encrypted = true
          lifecycle {
            prevent_destroy = true
          }
        }

        resource "aws_volume_attachment" "pgdata" {
          count       = 1
          device_name = "/dev/sdf"
          volume_id   = aws_ebs_volume.pgdata[0].id
          instance_id = aws_instance.db[0].id
        }
        """;

    [Fact] // G4-E1: db_ec2.tf: the instance ignores ami and user_data, prevent_destroy and disable_api_termination; the data volume is a separate protected aws_ebs_volume with an aws_volume_attachment
    public void G4_E1_GivenDbEc2_WhenScanned_ThenInstanceAndDataVolumeProtected()
    {
        var p = Ec2Problems(Read("deploy", "aws", "db_ec2.tf"));
        Assert.True(p.Count == 0, Problems(p));
    }

    [Fact] // G4-E1 controls
    public void G4_E1_Control_GivenPlantedTerraform_WhenScanned_ThenBadReportedGoodPassed()
    {
        Assert.True(Ec2Problems(PlantedEc2Bad).Count >= 5, Problems(Ec2Problems(PlantedEc2Bad)));
        Assert.Empty(Ec2Problems(PlantedEc2Good));
    }

    // ============================================================================ G4-E6 RDS engine_version ignored

    internal static List<string> RdsProblems(string tf)
    {
        var rds = Res(tf, "aws_db_instance");
        if (rds is null) return ["no aws_db_instance"];
        return IgnoreChanges(Nested(rds.Body, "lifecycle")).Contains("engine_version")
            ? []
            : ["aws_db_instance lifecycle ignore_changes lacks engine_version (auto minor upgrades would be reverted or fail on the next apply)"];
    }

    [Fact] // G4-E6: rds.tf aws_db_instance lifecycle ignore_changes includes engine_version
    public void G4_E6_GivenRds_WhenScanned_ThenEngineVersionIgnored()
    {
        var p = RdsProblems(Read("deploy", "aws", "rds.tf"));
        Assert.True(p.Count == 0, Problems(p));
    }

    [Fact] // G4-E6 controls
    public void G4_E6_Control_GivenPlantedRds_WhenScanned_ThenBadReportedGoodPassed()
    {
        Assert.NotEmpty(RdsProblems("resource \"aws_db_instance\" \"main\" {\n  engine_version = var.v\n}\n"));
        Assert.Empty(RdsProblems("resource \"aws_db_instance\" \"main\" {\n  engine_version = var.v\n  lifecycle {\n    ignore_changes = [engine_version]\n  }\n}\n"));
    }

    // ============================================================================ script helpers

    /// <summary>Lines that run something: not comments, not PLAN lines, not lines that only print (echo / Write-Output / Write-Host).</summary>
    internal static List<string> CodeLines(string script) =>
        [.. script.Split('\n').Where(l =>
        {
            var t = l.TrimStart();
            return t.Length > 0 && !t.StartsWith('#') && !Regex.IsMatch(t, @"^(Plan|plan)\s|^echo\b|^Write-(Output|Host)\b");
        })];

    // ============================================================================ G4-E3 the EC2 fallback image

    internal static List<string> FallbackImageProblems(string script, string name)
    {
        var code = CodeLines(script);
        var problems = new List<string>();
        if (!code.Any(l => Regex.IsMatch(l, @"\bpull\b.*--platform.*linux/arm64"))) problems.Add($"{name}: the postgres fallback image is not pulled with --platform linux/arm64 (the instance is Graviton/arm64)");
        if (!code.Any(l => Regex.IsMatch(l, @"describe-images|list-images|batch-get-image"))) problems.Add($"{name}: no check that the postgres tag already exists in ECR before the push (an IMMUTABLE tag cannot be pushed twice: a rerun fails)");
        return problems;
    }

    [Fact] // G4-E3: both AWS install scripts pull postgres:18.6 for linux/arm64 and skip the push when the tag already exists (describe-images)
    public void G4_E3_GivenAwsInstallScripts_WhenScanned_ThenArm64PullAndExistingTagSkipped()
    {
        var p = FallbackImageProblems(Read("deploy", "aws", "install.ps1"), "install.ps1").Concat(FallbackImageProblems(Read("deploy", "aws", "install.sh"), "install.sh")).ToList();
        Assert.True(p.Count == 0, Problems(p));
    }

    [Fact] // G4-E3 controls
    public void G4_E3_Control_GivenPlantedScripts_WhenScanned_ThenBadReportedGoodPassed()
    {
        Assert.Equal(2, FallbackImageProblems("    if ($mode -eq 'ec2') { Invoke-Checked docker @('pull', 'postgres:18.6'); Invoke-Checked docker @('push', \"$repo:18.6\") }\n", "bad").Count);
        Assert.Equal(2, FallbackImageProblems("plan \"docker pull --platform linux/arm64 postgres:18.6; aws ecr describe-images\"\n", "plan only").Count);
        Assert.Empty(FallbackImageProblems("""
            if ! aws ecr describe-images --repository-name "$REPO" --image-ids imageTag=18.6 >/dev/null 2>&1; then
              docker pull --platform linux/arm64 postgres:18.6 || fail "docker pull"
            fi
            """, "good"));
    }

    // ============================================================================ G4-E4 EFS file system policy

    internal static List<string> EfsProblems(string tf)
    {
        var pol = Res(tf, "aws_efs_file_system_policy");
        if (pol is null) return ["no aws_efs_file_system_policy on the key ring file system"];
        var b = pol.Body;
        var problems = new List<string>();
        if (!(b.Contains("\"Deny\"", StringComparison.Ordinal) && b.Contains("aws:SecureTransport", StringComparison.Ordinal) && Regex.IsMatch(b, @"aws:SecureTransport""?\s*[=:]\s*""?false")))
            problems.Add("no Deny statement for aws:SecureTransport false");
        if (!(b.Contains("\"Allow\"", StringComparison.Ordinal) && b.Contains("elasticfilesystem:AccessPointArn", StringComparison.Ordinal)))
            problems.Add("no Allow statement restricted to the access point (condition elasticfilesystem:AccessPointArn)");
        if (!Regex.IsMatch(b, @"aws_iam_role\.\w+")) problems.Add("the Allow names no task role principal");
        return problems;
    }

    [Fact] // G4-E4: efs.tf has a file system policy: Deny without TLS, Allow only through the access point for the task role
    public void G4_E4_GivenEfs_WhenScanned_ThenFileSystemPolicyEnforcesTlsAndAccessPoint()
    {
        var p = EfsProblems(Read("deploy", "aws", "efs.tf"));
        Assert.True(p.Count == 0, Problems(p));
    }

    [Fact] // G4-E4 controls
    public void G4_E4_Control_GivenPlantedEfs_WhenScanned_ThenBadReportedGoodPassed()
    {
        Assert.NotEmpty(EfsProblems("resource \"aws_efs_file_system\" \"keys\" {\n  encrypted = true\n}\n"));
        Assert.Empty(EfsProblems("""
            resource "aws_efs_file_system_policy" "keys" {
              file_system_id = aws_efs_file_system.keys.id
              policy = jsonencode({
                Version = "2012-10-17"
                Statement = [
                  { Sid = "DenyNoTls", Effect = "Deny", Principal = { AWS = "*" }, Action = "*", Resource = aws_efs_file_system.keys.arn, Condition = { Bool = { "aws:SecureTransport" = "false" } } },
                  { Sid = "TaskRoleThroughAccessPoint", Effect = "Allow", Principal = { AWS = aws_iam_role.task.arn }, Action = ["elasticfilesystem:ClientMount", "elasticfilesystem:ClientWrite"], Resource = aws_efs_file_system.keys.arn, Condition = { StringEquals = { "elasticfilesystem:AccessPointArn" = aws_efs_access_point.keys.arn } } },
                ]
              })
            }
            """));
    }

    // ============================================================================ G4-C3 noncurrent versions expire

    internal static List<string> S3LifecycleProblems(string tf)
    {
        var lc = Run18RoundR4KitTests.Resources(tf, "aws_s3_bucket_lifecycle_configuration");
        if (lc.Count == 0) return ["no aws_s3_bucket_lifecycle_configuration (old versions of stored files are kept forever, defeating retention clears)"];
        return lc.Any(b => b.Body.Contains("noncurrent_version_expiration", StringComparison.Ordinal) && (b.Body.Contains("\"files\"", StringComparison.Ordinal) || Run18RoundR4KitTests.ForEach(b)))
            ? []
            : ["the lifecycle configuration of the files bucket has no noncurrent_version_expiration"];
    }

    internal static List<string> BlobPolicyProblems(string bicep)
    {
        var mp = Run18RoundR3KitTests.Blocks(bicep).Where(b => b.Header.Contains("Microsoft.Storage/storageAccounts/managementPolicies", StringComparison.Ordinal)).ToList();
        if (mp.Count == 0) return ["no Microsoft.Storage/storageAccounts/managementPolicies (old blob versions are kept forever, defeating retention clears)"];
        var problems = new List<string>();
        if (!mp.Any(b => Regex.IsMatch(b.Body, @"version\s*:\s*\{[\s\S]{0,120}?delete", RegexOptions.IgnoreCase))) problems.Add("the management policy has no version delete action");
        if (!mp.Any(b => Regex.IsMatch(b.Body, @"prefixMatch\s*:\s*\[[^\]]*(wrenchwell-files|files\.name)"))) problems.Add("the management policy is not limited to the files container prefix");
        return problems;
    }

    [Fact] // G4-C3: AWS files bucket expires noncurrent versions; Azure storage has a management policy deleting versions under the files container prefix
    public void G4_C3_GivenStorageKits_WhenScanned_ThenOldVersionsExpire()
    {
        var p = S3LifecycleProblems(Read("deploy", "aws", "s3.tf")).Concat(BlobPolicyProblems(Read("deploy", "azure", "modules", "storage.bicep"))).ToList();
        Assert.True(p.Count == 0, Problems(p));
    }

    [Fact] // G4-C3 controls
    public void G4_C3_Control_GivenPlantedStorage_WhenScanned_ThenBadReportedGoodPassed()
    {
        Assert.NotEmpty(S3LifecycleProblems("resource \"aws_s3_bucket_versioning\" \"store\" {\n  bucket = x\n}\n"));
        Assert.Empty(S3LifecycleProblems("resource \"aws_s3_bucket_lifecycle_configuration\" \"files\" {\n  bucket = aws_s3_bucket.store[\"files\"].id\n  rule {\n    id     = \"old-versions\"\n    status = \"Enabled\"\n    filter {}\n    noncurrent_version_expiration {\n      noncurrent_days = 30\n    }\n  }\n}\n"));
        Assert.NotEmpty(BlobPolicyProblems("resource blob 'Microsoft.Storage/storageAccounts/blobServices@2023-05-01' = {\n  name: 'default'\n}\n"));
        Assert.Empty(BlobPolicyProblems("""
            resource policy 'Microsoft.Storage/storageAccounts/managementPolicies@2023-05-01' = {
              parent: sa
              name: 'default'
              properties: { policy: { rules: [ { enabled: true, name: 'old-versions', type: 'Lifecycle', definition: {
                filters: { blobTypes: [ 'blockBlob' ], prefixMatch: [ '${files.name}/' ] }
                actions: { version: { delete: { daysAfterCreationGreaterThan: 30 } } }
              } } ] } }
            }
            """));
    }

    // ============================================================================ Bicep helpers

    internal sealed record BicepResource(string Symbol, string Type, string? Name, string Body);

    internal static List<BicepResource> BicepResources(string bicep) =>
        [.. Run18RoundR3KitTests.Blocks(bicep).Select(b => (b, m: Regex.Match(b.Header, @"^resource\s+(\w+)\s+'([^@']+)@")))
            .Where(x => x.m.Success)
            .Select(x => new BicepResource(x.m.Groups[1].Value, x.m.Groups[2].Value, Regex.Match(x.b.Body, @"\bname:\s*'([^']*)'") is { Success: true } n ? n.Groups[1].Value : null, x.b.Body))];

    internal static string? ScopeOf(BicepResource r) => Regex.Match(r.Body, @"\bscope:\s*(\w+)") is { Success: true } m ? m.Groups[1].Value : null;

    internal static string? PrincipalOf(BicepResource r) => Regex.Match(r.Body, @"\bprincipalId:\s*([\w.!\[\]']+)") is { Success: true } m ? m.Groups[1].Value : null;

    /// <summary>A block's text plus the text of every top-level var it references (transitively).</summary>
    internal static string Expand(string bicep, string text)
    {
        var vars = Run18RoundR3KitTests.Blocks(bicep).Select(b => (Name: Regex.Match(b.Header, @"^var\s+(\w+)") is { Success: true } m ? m.Groups[1].Value : null, b.Body))
            .Where(v => v.Name is not null).ToList();
        var used = new HashSet<string>(StringComparer.Ordinal);
        var acc = text;
        for (var changed = true; changed;)
        {
            changed = false;
            foreach (var (name, body) in vars)
            {
                if (used.Contains(name!) || !Regex.IsMatch(acc, $@"\b{Regex.Escape(name!)}\b")) continue;
                used.Add(name!);
                acc += "\n" + body;
                changed = true;
            }
        }

        return acc;
    }

    // ============================================================================ G4-D1 two identities, secret-scoped Key Vault access

    internal static List<string> IdentityProblems(IReadOnlyList<string> allBicep, string keyvault, string containerapps)
    {
        var problems = new List<string>();
        var identities = allBicep.Sum(b => BicepResources(b).Count(r => r.Type == "Microsoft.ManagedIdentity/userAssignedIdentities"));
        if (identities < 2) problems.Add($"{identities} user-assigned identity resource(s); expected two (app and tools)");

        var res = BicepResources(keyvault);
        var bySymbol = res.ToDictionary(r => r.Symbol, StringComparer.Ordinal);
        var assignments = res.Where(r => r.Type == "Microsoft.Authorization/roleAssignments")
            .Select(r => (Principal: PrincipalOf(r), Scope: ScopeOf(r) is { } s && bySymbol.TryGetValue(s, out var t) ? t : null)).ToList();
        string? Secret(BicepResource? r) => r is { Type: "Microsoft.KeyVault/vaults/secrets" } ? r.Name : null;
        var app = assignments.Where(a => Secret(a.Scope) == "ww-app-password").Select(a => a.Principal).ToHashSet();
        var op = assignments.Where(a => Secret(a.Scope) == "ww-operator-password").Select(a => a.Principal).ToHashSet();
        // F2014 (Developer, disclosed edit of this Gate 4 test): the tools identity must read the app and operator passwords too (bootstrap-managed
        // sets them), so the app principals are those holding app and operator but NOT owner or admin; the rule is unchanged otherwise
        var ownerOrAdmin = assignments.Where(a => Secret(a.Scope) is "ww-owner-password" or "pg-admin-password").Select(a => a.Principal).ToHashSet();
        var appPrincipals = app.Intersect(op).Where(p => !ownerOrAdmin.Contains(p)).ToList();
        if (appPrincipals.Count == 0) problems.Add("no principal holds a Key Vault role scoped to the ww-app-password AND ww-operator-password secrets");
        foreach (var p in appPrincipals)
        {
            if (assignments.Any(a => a.Principal == p && (a.Scope is null || a.Scope.Type == "Microsoft.KeyVault/vaults" || Secret(a.Scope) is "ww-owner-password" or "pg-admin-password")))
                problems.Add($"the app principal ({p}) also reads the whole vault or the owner/admin secrets");
        }

        var owner = assignments.Where(a => Secret(a.Scope) == "ww-owner-password").Select(a => a.Principal).ToHashSet();
        var admin = assignments.Where(a => Secret(a.Scope) == "pg-admin-password").Select(a => a.Principal).ToHashSet();
        if (!owner.Intersect(admin).Any(p => !appPrincipals.Contains(p))) problems.Add("no separate (tools) principal holds a role scoped to the ww-owner-password and pg-admin-password secrets");

        var toolsParams = Run18RoundR3KitTests.Params(containerapps).Select(p => p.Name).Where(n => Regex.IsMatch(n, "tools", RegexOptions.IgnoreCase) && Regex.IsMatch(n, "identity", RegexOptions.IgnoreCase)).ToList();
        if (toolsParams.Count == 0) problems.Add("containerapps.bicep has no tools identity parameter (a name with 'tools' and 'identity')");
        else
        {
            var ca = BicepResources(containerapps);
            bool Uses(BicepResource r) => toolsParams.Any(p => Regex.IsMatch(Expand(containerapps, r.Body), $@"\b{Regex.Escape(p)}\b"));
            var jobs = ca.Where(r => r.Type == "Microsoft.App/jobs").ToList();
            if (jobs.Count == 0 || !jobs.All(Uses)) problems.Add("the tools job does not use the tools identity");
            foreach (var app2 in ca.Where(r => r.Type == "Microsoft.App/containerApps" && Uses(r))) problems.Add($"container app '{app2.Symbol}' references the tools identity");
        }

        return problems;
    }

    private const string PlantedKvBad = """
        resource kv 'Microsoft.KeyVault/vaults@2023-07-01' = {
          name: 'x'
        }
        resource sOwner 'Microsoft.KeyVault/vaults/secrets@2023-07-01' = { parent: kv, name: 'ww-owner-password', properties: { value: ownerPassword } }
        resource sApp 'Microsoft.KeyVault/vaults/secrets@2023-07-01' = { parent: kv, name: 'ww-app-password', properties: { value: appPassword } }
        resource read 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
          name: guid(kv.id, principalId, secretsUser)
          scope: kv
          properties: { roleDefinitionId: secretsUser, principalId: principalId, principalType: 'ServicePrincipal' }
        }
        """;

    private const string PlantedKvGood = """
        resource kv 'Microsoft.KeyVault/vaults@2023-07-01' = {
          name: 'x'
        }
        resource sPg 'Microsoft.KeyVault/vaults/secrets@2023-07-01' = { parent: kv, name: 'pg-admin-password', properties: { value: pgAdminPassword } }
        resource sOwner 'Microsoft.KeyVault/vaults/secrets@2023-07-01' = { parent: kv, name: 'ww-owner-password', properties: { value: ownerPassword } }
        resource sApp 'Microsoft.KeyVault/vaults/secrets@2023-07-01' = { parent: kv, name: 'ww-app-password', properties: { value: appPassword } }
        resource sOp 'Microsoft.KeyVault/vaults/secrets@2023-07-01' = { parent: kv, name: 'ww-operator-password', properties: { value: operatorPassword } }
        resource appReadApp 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
          name: guid(sApp.id, appPrincipalId, secretsUser)
          scope: sApp
          properties: { roleDefinitionId: secretsUser, principalId: appPrincipalId, principalType: 'ServicePrincipal' }
        }
        resource appReadOp 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
          name: guid(sOp.id, appPrincipalId, secretsUser)
          scope: sOp
          properties: { roleDefinitionId: secretsUser, principalId: appPrincipalId, principalType: 'ServicePrincipal' }
        }
        resource toolsReadOwner 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
          name: guid(sOwner.id, toolsPrincipalId, secretsUser)
          scope: sOwner
          properties: { roleDefinitionId: secretsUser, principalId: toolsPrincipalId, principalType: 'ServicePrincipal' }
        }
        resource toolsReadPg 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
          name: guid(sPg.id, toolsPrincipalId, secretsUser)
          scope: sPg
          properties: { roleDefinitionId: secretsUser, principalId: toolsPrincipalId, principalType: 'ServicePrincipal' }
        }
        """;

    private const string PlantedIdentitiesGood = """
        resource appId 'Microsoft.ManagedIdentity/userAssignedIdentities@2023-01-31' = {
          name: '${namePrefix}-app-id'
        }
        resource toolsId 'Microsoft.ManagedIdentity/userAssignedIdentities@2023-01-31' = {
          name: '${namePrefix}-tools-id'
        }
        """;

    private const string PlantedAppsBad = """
        param identityId string
        var identity = { type: 'UserAssigned', userAssignedIdentities: { '${identityId}': {} } }
        resource api 'Microsoft.App/containerApps@2024-03-01' = {
          name: 'api'
          identity: identity
        }
        resource tools 'Microsoft.App/jobs@2024-03-01' = {
          name: 'tools'
          identity: identity
        }
        """;

    private const string PlantedAppsGood = """
        param identityId string
        param toolsIdentityId string
        var identity = { type: 'UserAssigned', userAssignedIdentities: { '${identityId}': {} } }
        var toolsIdentity = { type: 'UserAssigned', userAssignedIdentities: { '${toolsIdentityId}': {} } }
        resource api 'Microsoft.App/containerApps@2024-03-01' = {
          name: 'api'
          identity: identity
        }
        resource web 'Microsoft.App/containerApps@2024-03-01' = {
          name: 'web'
          identity: identity
        }
        resource tools 'Microsoft.App/jobs@2024-03-01' = {
          name: 'tools'
          identity: toolsIdentity
        }
        """;

    private static List<string> AllAzureBicep() =>
        [.. Directory.EnumerateFiles(Path.Combine(RepoRoot, "deploy", "azure"), "*.bicep", SearchOption.AllDirectories).Order().Select(p => Run18RoundR4KitTests.N(File.ReadAllText(p)))];

    [Fact] // G4-D1: an app identity and a tools identity; the app identity reads only ww-app-password and ww-operator-password (secret-scoped), the tools identity the owner and admin secrets; only the tools job uses the tools identity
    public void G4_D1_GivenAzureKit_WhenScanned_ThenIdentitiesSplitAndSecretScoped()
    {
        var p = IdentityProblems(AllAzureBicep(), Read("deploy", "azure", "modules", "keyvault.bicep"), Read("deploy", "azure", "modules", "containerapps.bicep"));
        Assert.True(p.Count == 0, Problems(p));
    }

    [Fact] // G4-D1 controls: one identity with a vault-wide role and a shared job identity is reported (every part); the split form passes
    public void G4_D1_Control_GivenPlantedBicep_WhenScanned_ThenBadReportedGoodPassed()
    {
        var bad = IdentityProblems(["resource id 'Microsoft.ManagedIdentity/userAssignedIdentities@2023-01-31' = {\n  name: 'x'\n}\n"], PlantedKvBad, PlantedAppsBad);
        Assert.True(bad.Count >= 4, Problems(bad));
        Assert.Empty(IdentityProblems([PlantedIdentitiesGood], PlantedKvGood, PlantedAppsGood));
    }

    // ============================================================================ G4-D2 VM cloud-init fails closed

    internal static string CloudInit(string bicep)
    {
        var m = Regex.Match(bicep, @"var cloudInit = '''([\s\S]*?)'''");
        return m.Success ? m.Groups[1].Value : string.Empty;
    }

    internal static List<string> CloudInitProblems(string cloudInit)
    {
        if (cloudInit.Length == 0) return ["no cloudInit"];
        var problems = new List<string>();
        var curls = cloudInit.Split('\n').Where(l => Regex.IsMatch(l, @"\bcurl\s+[-'""]")).ToList(); // invocations only (the packages list also names curl)
        if (curls.Count == 0) problems.Add("no curl call");
        foreach (var c in curls.Where(c => !Regex.IsMatch(c, @"curl\s[^\n]*(-[a-zA-Z]*f[a-zA-Z]*S|-[a-zA-Z]*S[a-zA-Z]*f|--fail\b[^\n]*--show-error|--show-error[^\n]*--fail\b)")))
            problems.Add("curl without -fsS (an HTTP error body would be taken as the token or password): " + c.Trim()[..Math.Min(50, c.Trim().Length)]);
        if (!Regex.IsMatch(cloudInit, @"--retry\s+\d|\buntil\b|\bfor\s+\w+\s+in\b")) problems.Add("no retry (the identity endpoint is not ready at first boot)");
        var lines = cloudInit.Split('\n');
        if (!lines.Any(l => l.Contains("TOKEN", StringComparison.Ordinal) && l.Contains("null", StringComparison.Ordinal))) problems.Add("an empty or \"null\" token is not refused");
        if (!lines.Any(l => Regex.IsMatch(l, @"pg\.pw|\bPW\b|PASS|SECRET", RegexOptions.IgnoreCase) && l.Contains("null", StringComparison.Ordinal) && !l.Contains("TOKEN", StringComparison.Ordinal)))
            problems.Add("an empty or \"null\" password is not refused before PostgreSQL starts");
        return problems;
    }

    [Fact] // G4-D2: the PostgreSQL VM's cloud-init uses curl -fsS with retries and refuses an empty or "null" token or secret
    public void G4_D2_GivenPostgresVm_WhenScanned_ThenCloudInitFailsClosed()
    {
        var p = CloudInitProblems(CloudInit(Read("deploy", "azure", "modules", "postgres-vm.bicep")));
        Assert.True(p.Count == 0, Problems(p));
    }

    [Fact] // G4-D2 controls
    public void G4_D2_Control_GivenPlantedCloudInit_WhenScanned_ThenBadReportedGoodPassed()
    {
        Assert.True(CloudInitProblems("""
                  TOKEN=$(curl -s -H Metadata:true 'http://169.254.169.254/metadata/identity/oauth2/token?api-version=2018-02-01&resource=x' | jq -r .access_token)
                  curl -s -H "Authorization: Bearer $TOKEN" "https://v/secrets/pg-admin-password?api-version=7.4" | jq -r .value > /etc/wrenchwell/pg.pw
            """).Count >= 5);
        Assert.Empty(CloudInitProblems("""
                  TOKEN=$(curl -fsS --retry 10 --retry-delay 5 -H Metadata:true 'http://169.254.169.254/metadata/identity/oauth2/token?api-version=2018-02-01&resource=x' | jq -r .access_token)
                  case "$TOKEN" in ""|null) echo "no token" >&2; exit 1 ;; esac
                  PW=$(curl -fsS --retry 10 -H "Authorization: Bearer $TOKEN" "https://v/secrets/pg-admin-password?api-version=7.4" | jq -r .value)
                  case "$PW" in ""|null) echo "no password" >&2; exit 1 ;; esac
            """));
    }

    // ============================================================================ G4-D3 / G4-E2 passwords kept on a rerun

    internal static List<string> RerunProblems(string script, string name, bool azure)
    {
        var code = CodeLines(script);
        var check = azure ? @"keyvault\s+secret\s+(show|list)" : @"secretsmanager\s+(describe-secret|get-secret-value|list-secret-version-ids)|'(describe-secret|get-secret-value|list-secret-version-ids)'";
        return code.Any(l => Regex.IsMatch(l, check))
            ? []
            : [$"{name}: the real path does not look for existing secret values before generating passwords (a rerun rotates every database password while the roles keep the old ones)"];
    }

    internal static string Section(string md, string number)
    {
        var m = Regex.Match(md, $@"(?m)^## {Regex.Escape(number)}\.[^\n]*\n([\s\S]*?)(?=^## |\z)");
        return m.Success ? m.Groups[1].Value : string.Empty;
    }

    internal static List<string> UpgradeDocProblems(string md, string name)
    {
        var s = Section(md, "6");
        if (s.Length == 0) return [$"{name}: no section 6"];
        var problems = new List<string>();
        if (Regex.IsMatch(s, @"what-if shows only the image", RegexOptions.IgnoreCase)) problems.Add($"{name} section 6 still says the what-if shows only the image change");
        if (!Regex.IsMatch(s, @"password[^\n]*(kept|reused|not regenerated|not changed|unchanged|keeps)|(kept|reused|keeps)[^\n]*password", RegexOptions.IgnoreCase)) problems.Add($"{name} section 6 does not say the passwords are kept on a rerun");
        return problems;
    }

    [Fact] // G4-D3 / G4-E2: all four install scripts look for existing secret values before generating (no rotation on a rerun); azure.md and aws.md section 6 say the passwords are kept
    public void G4_D3_E2_GivenInstallScriptsAndGuides_WhenScanned_ThenPasswordsKeptOnRerun()
    {
        var p = RerunProblems(Read("deploy", "azure", "install.ps1"), "azure/install.ps1", azure: true)
            .Concat(RerunProblems(Read("deploy", "azure", "install.sh"), "azure/install.sh", azure: true))
            .Concat(RerunProblems(Read("deploy", "aws", "install.ps1"), "aws/install.ps1", azure: false))
            .Concat(RerunProblems(Read("deploy", "aws", "install.sh"), "aws/install.sh", azure: false))
            .Concat(UpgradeDocProblems(Read("docs", "install", "azure.md"), "azure.md"))
            .Concat(UpgradeDocProblems(Read("docs", "install", "aws.md"), "aws.md")).ToList();
        Assert.True(p.Count == 0, Problems(p));
    }

    [Fact] // G4-D3 / G4-E2 controls
    public void G4_D3_E2_Control_GivenPlantedTexts_WhenScanned_ThenBadReportedGoodPassed()
    {
        Assert.NotEmpty(RerunProblems("printf '{...}' \"$(new_password)\" > \"$SECURE\"\n", "bad", azure: true));
        Assert.NotEmpty(RerunProblems("plan \"az keyvault secret show (dry run text only)\"\n", "plan only", azure: true));
        Assert.Empty(RerunProblems("EXISTING=$(az keyvault secret show --vault-name \"$KV\" --name ww-app-password --query value -o tsv 2>/dev/null || true)\n", "good", azure: true));
        Assert.Empty(RerunProblems("$has = & aws secretsmanager list-secret-version-ids --secret-id $id --query 'Versions[0].VersionId' --output text\n", "good", azure: false));
        Assert.Equal(2, UpgradeDocProblems("## 6. Upgrade and rollback\n- **Upgrade:** run the install script again; the what-if shows only the image change.\n## 7. Scaling\n", "bad").Count);
        Assert.Empty(UpgradeDocProblems("## 6. Upgrade and rollback\n- **Upgrade:** run the install script again; the database passwords are kept (the script reuses the values in Key Vault).\n## 7. Scaling\n", "good"));
    }

    // ============================================================================ G4-D4 first administrator link file

    [Fact] // G4-D4: azure/install.ps1 prints the bootstrap-admin link file under the shared key volume (/data/keys/first-admin-link.txt), not /tmp/link
    public void G4_D4_GivenAzureInstallPs1_WhenScanned_ThenLinkFileOnSharedVolume()
    {
        var ps1 = Read("deploy", "azure", "install.ps1");
        Assert.True(ps1.Contains("/data/keys/first-admin-link.txt", StringComparison.Ordinal) && !ps1.Contains("/tmp/link", StringComparison.Ordinal),
            "install.ps1 names --link-file /data/keys/first-admin-link.txt (the job's /tmp is gone when the execution ends) and never /tmp/link");
    }

    // ============================================================================ G4-D6 blob data role scoped to the containers

    internal static List<string> BlobRoleProblems(string bicep)
    {
        var res = BicepResources(bicep);
        var bySymbol = res.ToDictionary(r => r.Symbol, StringComparer.Ordinal);
        var blobRoles = res.Where(r => r.Type == "Microsoft.Authorization/roleAssignments" && Regex.IsMatch(r.Body, "blob", RegexOptions.IgnoreCase)).ToList();
        if (blobRoles.Count == 0) return ["no blob data role assignment"];
        var problems = new List<string>();
        var scoped = new HashSet<string>(StringComparer.Ordinal);
        foreach (var r in blobRoles)
        {
            var scope = ScopeOf(r) is { } s && bySymbol.TryGetValue(s, out var t) ? t : null;
            if (scope?.Type == "Microsoft.Storage/storageAccounts/blobServices/containers") scoped.Add(scope.Name ?? scope.Symbol);
            else problems.Add($"blob role assignment '{r.Symbol}' is scoped to {(scope is null ? ScopeOf(r) ?? "the resource group" : scope.Type)}, not a container");
        }

        foreach (var c in new[] { "wrenchwell-files", "wrenchwell-backups" }) if (!scoped.Contains(c)) problems.Add($"no blob role assignment scoped to the {c} container");
        return problems;
    }

    [Fact] // G4-D6: the blob data role is assigned on the files and backups containers, not on the storage account
    public void G4_D6_GivenStorageBicep_WhenScanned_ThenBlobRoleScopedToContainers()
    {
        var p = BlobRoleProblems(Read("deploy", "azure", "modules", "storage.bicep"));
        Assert.True(p.Count == 0, Problems(p));
    }

    [Fact] // G4-D6 controls
    public void G4_D6_Control_GivenPlantedStorage_WhenScanned_ThenBadReportedGoodPassed()
    {
        const string Head = """
            resource sa 'Microsoft.Storage/storageAccounts@2023-05-01' = {
              name: 'x'
            }
            resource files 'Microsoft.Storage/storageAccounts/blobServices/containers@2023-05-01' = { parent: blob, name: 'wrenchwell-files', properties: { publicAccess: 'None' } }
            resource backups 'Microsoft.Storage/storageAccounts/blobServices/containers@2023-05-01' = { parent: blob, name: 'wrenchwell-backups', properties: { publicAccess: 'None' } }

            """;
        Assert.True(BlobRoleProblems(Head + "resource contrib 'Microsoft.Authorization/roleAssignments@2022-04-01' = {\n  name: guid(sa.id, principalId, blobContributor)\n  scope: sa\n  properties: { roleDefinitionId: blobContributor, principalId: principalId }\n}\n").Count >= 3);
        Assert.Empty(BlobRoleProblems(Head
            + "resource filesRole 'Microsoft.Authorization/roleAssignments@2022-04-01' = {\n  name: guid(files.id, principalId, blobContributor)\n  scope: files\n  properties: { roleDefinitionId: blobContributor, principalId: principalId }\n}\n"
            + "resource backupsRole 'Microsoft.Authorization/roleAssignments@2022-04-01' = {\n  name: guid(backups.id, principalId, blobContributor)\n  scope: backups\n  properties: { roleDefinitionId: blobContributor, principalId: principalId }\n}\n"));
    }

    // ============================================================================ G4-D8 delete locks

    internal static List<string> LockProblems(IReadOnlyList<string> allBicep)
    {
        var locked = new HashSet<string>(StringComparer.Ordinal);
        foreach (var b in allBicep)
        {
            var res = BicepResources(b);
            var bySymbol = res.GroupBy(r => r.Symbol).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
            foreach (var l in res.Where(r => r.Type == "Microsoft.Authorization/locks" && Regex.IsMatch(r.Body, @"level:\s*'CanNotDelete'")))
            {
                if (ScopeOf(l) is { } s && bySymbol.TryGetValue(s, out var t)) locked.Add(t.Type);
            }
        }

        var problems = new List<string>();
        foreach (var t in new[] { "Microsoft.DBforPostgreSQL/flexibleServers", "Microsoft.Storage/storageAccounts" })
            if (!locked.Contains(t)) problems.Add($"no CanNotDelete lock (Microsoft.Authorization/locks) scoped to the {t} resource");
        return problems;
    }

    [Fact] // G4-D8: CanNotDelete locks on the PostgreSQL flexible server and the storage account
    public void G4_D8_GivenAzureKit_WhenScanned_ThenDatabaseAndStorageLocked()
    {
        var p = LockProblems(AllAzureBicep());
        Assert.True(p.Count == 0, Problems(p));
    }

    [Fact] // G4-D8 controls
    public void G4_D8_Control_GivenPlantedLocks_WhenScanned_ThenBadReportedGoodPassed()
    {
        Assert.Equal(2, LockProblems(["resource pg 'Microsoft.DBforPostgreSQL/flexibleServers@2024-08-01' = {\n  name: 'x'\n}\n"]).Count);
        Assert.Equal(2, LockProblems(["resource pg 'Microsoft.DBforPostgreSQL/flexibleServers@2024-08-01' = {\n  name: 'x'\n}\nresource l 'Microsoft.Authorization/locks@2020-05-01' = {\n  name: 'x'\n  scope: pg\n  properties: { level: 'ReadOnly' }\n}\n"]).Count);
        Assert.Empty(LockProblems([
            "resource pg 'Microsoft.DBforPostgreSQL/flexibleServers@2024-08-01' = {\n  name: 'x'\n}\nresource pgLock 'Microsoft.Authorization/locks@2020-05-01' = {\n  name: 'no-delete'\n  scope: pg\n  properties: { level: 'CanNotDelete', notes: 'x' }\n}\n",
            "resource sa 'Microsoft.Storage/storageAccounts@2023-05-01' = {\n  name: 'x'\n}\nresource saLock 'Microsoft.Authorization/locks@2020-05-01' = {\n  name: 'no-delete'\n  scope: sa\n  properties: { level: 'CanNotDelete' }\n}\n"]));
    }

    // ============================================================================ G4-D9 tools job arguments as separate values

    internal static List<string> JobArgsProblems(string script, string name) =>
        [.. CodeLines(script).Where(l => Regex.IsMatch(l, @"['""]bootstrap-managed --create-database['""]") || Regex.IsMatch(l, @"--args['""]?\s*,?\s*""\$step""|--args\s+""\$step"""))
            .Select(l => $"{name}: the tools job verb and its arguments are passed as ONE --args value: {l.Trim()[..Math.Min(80, l.Trim().Length)]}")];

    // F2017 (disclosed amendment, code review CR1-3): az takes a separate "--flag" --args value as its own option and a job start with
    // overrides replaces the container's settings (azure-cli start_containerappsjob), so the contract is now ONE --args value set with
    // job update --container-name tools, then a start without overrides. G4-D9 asserts that contract through the CR1-3 scanner.
    [Fact] // G4-D9 (amended F2017): the Azure install scripts set the tools command line as one --args value on the stored job
    public void G4_D9_GivenAzureInstallScripts_WhenScanned_ThenJobArgsSeparate()
    {
        var p = Run18Gate4ReviewTests.ToolsArgsProblems(Read("deploy", "azure", "install.ps1"), "install.ps1")
            .Concat(Run18Gate4ReviewTests.ToolsArgsProblems(Read("deploy", "azure", "install.sh"), "install.sh")).ToList();
        Assert.True(p.Count == 0, Problems(p));
    }

    [Fact] // G4-D9 controls (amended F2017): the superseded separate-values form on job start is now reported
    public void G4_D9_Control_GivenPlantedScripts_WhenScanned_ThenBadReportedGoodPassed()
    {
        Assert.NotEmpty(Run18Gate4ReviewTests.ToolsArgsProblems("""
                foreach ($step in @(@('bootstrap-managed', '--create-database'), @('migrate'), @('bootstrap-verify'))) {
                    Az (@('containerapp', 'job', 'start', '--name', $job, '--resource-group', $ResourceGroup, '--args') + $step + @('-o', 'none'))
                }
            """, "bad ps1"));
        Assert.NotEmpty(JobArgsProblems("    foreach ($step in @('bootstrap-managed --create-database', 'migrate', 'bootstrap-verify')) {" + "\n", "old rule still reports one value"));
    }

    // ============================================================================ G4-A1 edge shared secret

    internal static List<string> EdgeKeyProblems(string frontdoor, string main, string caddy, string containerapps, string installPs1, string installSh)
    {
        var problems = new List<string>();
        var secureFd = Run18RoundR3KitTests.Params(frontdoor).Where(p => Run18RoundR3KitTests.HasSecure(p.Decorators)).Select(p => p.Name).ToList();
        var fd = BicepResources(frontdoor);
        if (!fd.Any(r => r.Type == "Microsoft.Cdn/profiles/ruleSets")) problems.Add("frontdoor.bicep: no rule set");
        if (!fd.Any(r => r.Type == "Microsoft.Cdn/profiles/ruleSets/rules" && r.Body.Contains("X-WW-Edge-Key", StringComparison.Ordinal)
                && secureFd.Any(p => Regex.IsMatch(r.Body, $@"value:\s*{Regex.Escape(p)}\b"))))
            problems.Add("frontdoor.bicep: no rule adding request header X-WW-Edge-Key from a @secure parameter");
        if (!fd.Any(r => r.Type == "Microsoft.Cdn/profiles/afdEndpoints/routes" && r.Body.Contains("ruleSets", StringComparison.Ordinal))) problems.Add("frontdoor.bicep: the route does not use the rule set");
        if (!Run18RoundR3KitTests.Params(main).Any(p => p.Name == "edgeKey" && Run18RoundR3KitTests.HasSecure(p.Decorators))) problems.Add("main.bicep: no @secure() param edgeKey");

        var edge = Regex.Match(caddy, @"(?m)^\(http-edge\)\s*\{\n([\s\S]*?)^\}");
        var body = edge.Success ? edge.Groups[1].Value : string.Empty;
        var matchers = Regex.Matches(body, @"(?m)^\s*@(\w+)\s+expression\s+(.+)$")
            .Where(m => m.Groups[2].Value.Contains("X-WW-Edge-Key", StringComparison.Ordinal) && m.Groups[2].Value.Contains("{env.WW_EDGE_KEY}", StringComparison.Ordinal)
                && Regex.IsMatch(m.Groups[2].Value, @"\{env\.WW_EDGE_KEY\}\s*!=\s*""""") && Regex.IsMatch(m.Groups[2].Value, @"X-WW-Edge-Key\}\s*!=\s*\{env\.WW_EDGE_KEY\}|\{env\.WW_EDGE_KEY\}\s*!=\s*\{http\.request\.header\.X-WW-Edge-Key\}"))
            .Select(m => m.Groups[1].Value).ToList();
        if (!matchers.Any(n => Regex.IsMatch(body, $@"handle\s+@{Regex.Escape(n)}\s*\{{\s*\n\s*respond\s+403"))) problems.Add("Caddyfile (http-edge): no 403 for a request whose X-WW-Edge-Key differs from {env.WW_EDGE_KEY} when that is set");

        var web = BicepResources(containerapps).FirstOrDefault(r => r.Type == "Microsoft.App/containerApps" && Regex.IsMatch(r.Body, @"name:\s*'\$\{namePrefix\}-web'|name:\s*'web'"));
        if (web is null) problems.Add("containerapps.bicep: no web app");
        else
        {
            var text = Expand(containerapps, web.Body);
            var refm = Regex.Match(text, @"name:\s*'WW_EDGE_KEY'\s*,\s*secretRef:\s*'([^']+)'");
            if (!refm.Success) problems.Add("containerapps.bicep: the web app does not get WW_EDGE_KEY through secretRef");
            else if (!Regex.IsMatch(text, $@"name:\s*'{Regex.Escape(refm.Groups[1].Value)}'\s*,\s*keyVaultUrl:")) problems.Add($"containerapps.bicep: the web secret {refm.Groups[1].Value} is not a Key Vault reference");
            if (Regex.IsMatch(text, @"name:\s*'WW_EDGE_KEY'\s*,\s*value:")) problems.Add("containerapps.bicep: WW_EDGE_KEY is a plain value");
        }

        if (!CodeLines(installPs1).Any(l => l.Contains("edgeKey", StringComparison.Ordinal))) problems.Add("azure/install.ps1 does not generate edgeKey into the secure parameter file");
        if (!CodeLines(installSh).Any(l => l.Contains("edgeKey", StringComparison.Ordinal))) problems.Add("azure/install.sh does not generate edgeKey into the secure parameter file");
        return problems;
    }

    private const string PlantedCaddyBad = "(http-edge) {\n\t@foreign expression `{env.WW_EDGE_FDID} != \"\" && {http.request.header.X-Azure-FDID} != {env.WW_EDGE_FDID}`\n\thandle @foreign {\n\t\trespond 403\n\t}\n}\n";

    private const string PlantedCaddyGood = "(http-edge) {\n\t@foreign expression `{env.WW_EDGE_FDID} != \"\" && {http.request.header.X-Azure-FDID} != {env.WW_EDGE_FDID}`\n\thandle @foreign {\n\t\trespond 403\n\t}\n"
        + "\t@nokey expression `{env.WW_EDGE_KEY} != \"\" && {http.request.header.X-WW-Edge-Key} != {env.WW_EDGE_KEY}`\n\thandle @nokey {\n\t\trespond 403\n\t}\n}\n";

    private const string PlantedFrontDoorGood = """
        param namePrefix string
        @secure()
        param edgeKey string

        resource rules 'Microsoft.Cdn/profiles/ruleSets@2024-09-01' = {
          parent: profile
          name: 'edgekey'
        }

        resource addKey 'Microsoft.Cdn/profiles/ruleSets/rules@2024-09-01' = {
          parent: rules
          name: 'addkey'
          properties: { order: 1, actions: [ { name: 'ModifyRequestHeader', parameters: { typeName: 'DeliveryRuleHeaderActionParameters', headerAction: 'Overwrite', headerName: 'X-WW-Edge-Key', value: edgeKey } } ] }
        }

        resource route 'Microsoft.Cdn/profiles/afdEndpoints/routes@2024-09-01' = {
          parent: endpoint
          name: 'all'
          properties: { ruleSets: [ { id: rules.id } ] }
        }
        """;

    private const string PlantedWebGood = """
        resource web 'Microsoft.App/containerApps@2024-03-01' = {
          name: '${namePrefix}-web'
          properties: {
            configuration: {
              secrets: [ { name: 'ww-edge-key', keyVaultUrl: '${keyVaultUri}secrets/ww-edge-key', identity: identityId } ]
            }
            template: { containers: [ { name: 'web', env: [ { name: 'WW_EDGE_KEY', secretRef: 'ww-edge-key' } ] } ] }
          }
        }
        """;

    private const string PlantedWebBad = """
        resource web 'Microsoft.App/containerApps@2024-03-01' = {
          name: '${namePrefix}-web'
          properties: { template: { containers: [ { name: 'web', env: [ { name: 'WW_EDGE_KEY', value: edgeKey } ] } ] } }
        }
        """;

    [Fact] // G4-A1: Front Door adds X-WW-Edge-Key from a @secure parameter (main.bicep @secure edgeKey); Caddy edge mode refuses a different key when WW_EDGE_KEY is set; the web app gets WW_EDGE_KEY by Key Vault secretRef; the install scripts generate it
    public void G4_A1_GivenAzureKitAndCaddy_WhenScanned_ThenEdgeSharedSecretEnforced()
    {
        var p = EdgeKeyProblems(Read("deploy", "azure", "modules", "frontdoor.bicep"), Read("deploy", "azure", "main.bicep"), Read("deploy", "Caddyfile"),
            Read("deploy", "azure", "modules", "containerapps.bicep"), Read("deploy", "azure", "install.ps1"), Read("deploy", "azure", "install.sh"));
        Assert.True(p.Count == 0, Problems(p));
    }

    [Fact] // G4-A1 controls: today's forms report every part; the planted complete form passes
    public void G4_A1_Control_GivenPlantedKit_WhenScanned_ThenBadReportedGoodPassed()
    {
        var bad = EdgeKeyProblems("param namePrefix string\n", "param namePrefix string\n", PlantedCaddyBad, PlantedWebBad, "$secure = @{ appPassword = @{ value = (NewPassword) } }\n", "printf '{}' > \"$SECURE\"\n");
        Assert.True(bad.Count >= 8, Problems(bad));
        Assert.Empty(EdgeKeyProblems(PlantedFrontDoorGood, "@secure()\nparam edgeKey string\n", PlantedCaddyGood, PlantedWebGood,
            "        edgeKey = @{ value = (NewPassword) }\n", "printf '{\"edgeKey\":{\"value\":\"%s\"}}' \"$(new_password)\" > \"$SECURE\"\n"));
    }

    // ============================================================================ G4-C8 provider compared case-insensitively

    internal static List<string> ProviderCaseProblems(string script, string name)
    {
        var problems = new List<string>();
        var code = CodeLines(script);
        foreach (var l in code.Where(l => Regex.IsMatch(l, @"""\$\{?\w*PROVIDER\w*\}?""\s*!?=\s*""(Local|AzureBlob|S3)""")))
            problems.Add($"{name}: a case-sensitive provider comparison: {l.Trim()[..Math.Min(70, l.Trim().Length)]}");
        if (!code.Any(l => Regex.IsMatch(l, "PROVIDER", RegexOptions.IgnoreCase) && Regex.IsMatch(l, @",,\}|tr\s+['""]?(\[:upper:\]|A-Z)['""]?\s+['""]?(\[:lower:\]|a-z)|tolower")))
            problems.Add($"{name}: WW_Storage__Provider is not lower-cased before it is compared (the product accepts any letter case)");
        return problems;
    }

    [Fact] // G4-C8: backup.sh and restore.sh compare WW_Storage__Provider case-insensitively (lower-cased first), as the product does
    public void G4_C8_GivenBackupAndRestoreScripts_WhenScanned_ThenProviderComparedCaseInsensitively()
    {
        var p = ProviderCaseProblems(Read("scripts", "ops", "backup.sh"), "backup.sh").Concat(ProviderCaseProblems(Read("scripts", "ops", "restore.sh"), "restore.sh")).ToList();
        Assert.True(p.Count == 0, Problems(p));
    }

    [Fact] // G4-C8 controls
    public void G4_C8_Control_GivenPlantedScripts_WhenScanned_ThenBadReportedGoodPassed()
    {
        Assert.Equal(2, ProviderCaseProblems("STORAGE_PROVIDER=$(env_get WW_Storage__Provider); [ -n \"$STORAGE_PROVIDER\" ] || STORAGE_PROVIDER=Local\nif [ \"$STORAGE_PROVIDER\" = \"Local\" ]; then\n", "bad").Count);
        Assert.Empty(ProviderCaseProblems("STORAGE_PROVIDER=$(env_get WW_Storage__Provider | tr '[:upper:]' '[:lower:]'); [ -n \"$STORAGE_PROVIDER\" ] || STORAGE_PROVIDER=local\nif [ \"$STORAGE_PROVIDER\" = \"local\" ]; then\n", "good"));
    }

    // ============================================================================ G4-C9 instance metadata entries anchored to credential paths

    /// <summary>Top-level alternatives of a regular expression (split on | outside groups and classes).</summary>
    internal static List<string> Alternatives(string regex)
    {
        var parts = new List<string>();
        int depth = 0, start = 0;
        var inClass = false;
        for (var i = 0; i < regex.Length; i++)
        {
            var c = regex[i];
            if (c == '\\') { i++; continue; }
            if (inClass) { if (c == ']') inClass = false; continue; }
            if (c == '[') inClass = true;
            else if (c == '(') depth++;
            else if (c == ')') depth--;
            else if (c == '|' && depth == 0) { parts.Add(regex[start..i]); start = i + 1; }
        }

        parts.Add(regex[start..]);
        return parts;
    }

    internal static List<string> MetadataEntryProblems(string allowlist)
    {
        var problems = new List<string>();
        foreach (var line in allowlist.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith('#')))
        {
            var pattern = line.Split("  # ", 2)[0];
            if (pattern.StartsWith("third-party:", StringComparison.Ordinal)) pattern = pattern["third-party:".Length..];
            foreach (var alt in Alternatives(pattern).Where(a => a.Contains(@"169\.254", StringComparison.Ordinal) || a.Contains("fd00:ec2", StringComparison.Ordinal)))
            {
                var anchored = Regex.IsMatch(alt, @"169\\\.254\\\.\d{1,3}\\\.\d{1,3}(:\d+)?/[A-Za-z]") || Regex.IsMatch(alt, @"fd00:ec2::254\\?\](:\d+)?/[A-Za-z]");
                // F2015 (Developer, disclosed edit of this Gate 4 test): the exact base address, end-anchored, allows no path either (the SDK
                // assemblies hold the bare base and append the credential path at run time); the rule against an open path is unchanged
                anchored = anchored || Regex.IsMatch(alt, @"254(\\])?\??\$$");
                if (!anchored) problems.Add("an instance-metadata entry without a credential path: " + alt);
            }
        }

        return problems;
    }

    [Fact] // G4-C9: egress-allowlist instance-metadata entries are anchored to the credential paths; docs/security/egress.md names the ECS task-role credential endpoint 169.254.170.2
    public void G4_C9_GivenEgressAllowlistAndDoc_WhenScanned_ThenMetadataEntriesAnchored()
    {
        var p = MetadataEntryProblems(Read("scripts", "ops", "egress-allowlist.txt"));
        if (!Read("docs", "security", "egress.md").Contains("169.254.170.2", StringComparison.Ordinal)) p.Add("docs/security/egress.md does not name 169.254.170.2 (the ECS task-role credential endpoint)");
        Assert.True(p.Count == 0, Problems(p));
    }

    [Fact] // G4-C9 controls
    public void G4_C9_Control_GivenPlantedAllowlist_WhenScanned_ThenBadReportedGoodPassed()
    {
        Assert.Equal(2, MetadataEntryProblems(@"third-party:^http://169\.254\.169\.254|^http://\[fd00:ec2::254  # instance metadata endpoints").Count);
        Assert.Empty(MetadataEntryProblems(@"third-party:^http://169\.254\.169\.254/latest/(api/token|meta-data/iam/security-credentials)|^http://169\.254\.169\.254/metadata/identity/oauth2/token|^http://169\.254\.170\.2/v2/credentials|^http://\[fd00:ec2::254\]/latest/api/token  # credential paths only" + "\nthird-party:^https://storage\\.azure\\.com  # unrelated"));
    }

    // ============================================================================ G4-F2 scaling.md key ring caveat

    internal static List<string> ScalingProblems(string md) =>
        [.. md.Split('\n').Where(l => Regex.IsMatch(l, "same certificate", RegexOptions.IgnoreCase) && !l.Contains("F2002", StringComparison.Ordinal))
            .Select(l => "scaling.md says the cloud key ring is protected with the same certificate without the F2002 caveat (not wired in the cloud kits): " + l.Trim()[..Math.Min(80, l.Trim().Length)])];

    [Fact] // G4-F2: docs/install/scaling.md no longer says the cloud key-ring shares are protected with the certificate without the F2002 caveat
    public void G4_F2_GivenScalingGuide_WhenScanned_ThenKeyRingCertificateCaveated()
    {
        var p = ScalingProblems(Read("docs", "install", "scaling.md"));
        Assert.True(p.Count == 0, Problems(p));
    }

    [Fact] // G4-F2 controls
    public void G4_F2_Control_GivenPlantedLines_WhenScanned_ThenBadReportedGoodPassed()
    {
        Assert.Single(ScalingProblems("| 12 | key ring | ... | **condition**: one folder shared (Azure: an Azure Files share; AWS: an EFS access point), protected with the same certificate (C-15). |\n"));
        Assert.Empty(ScalingProblems("| 12 | key ring | ... | compose: protected with the same certificate (C-15); the cloud kits do not wire it yet (F2002, known issue) |\n"));
    }

    // ============================================================================ G4-A5 env.example ForwardLimit note

    internal static List<string> ForwardLimitNoteProblems(string env, string compose)
    {
        var lines = env.Split('\n');
        var at = Array.FindIndex(lines, l => l.StartsWith("WW_Web__ForwardLimit", StringComparison.Ordinal));
        if (at < 0) return ["env.example has no WW_Web__ForwardLimit line"];
        var near = lines[Math.Max(0, at - 4)..Math.Min(lines.Length, at + 3)];
        var noted = near.Any(l => Regex.IsMatch(l, "compose", RegexOptions.IgnoreCase) && Regex.IsMatch(l, @"\bpass(es|ed)?\b", RegexOptions.IgnoreCase));
        return noted ? [] : [$"env.example has no note near WW_Web__ForwardLimit saying whether compose passes it (compose.yaml {(compose.Contains("WW_Web__ForwardLimit", StringComparison.Ordinal) ? "passes" : "does not pass")} it)"];
    }

    [Fact] // G4-A5: deploy/env.example says, next to WW_Web__ForwardLimit, whether compose passes it (it is one hop either way)
    public void G4_A5_GivenEnvExample_WhenScanned_ThenForwardLimitNoteExists()
    {
        var p = ForwardLimitNoteProblems(Read("deploy", "env.example"), Read("deploy", "compose.yaml"));
        Assert.True(p.Count == 0, Problems(p));
    }

    [Fact] // G4-A5 controls
    public void G4_A5_Control_GivenPlantedEnv_WhenScanned_ThenBadReportedGoodPassed()
    {
        Assert.NotEmpty(ForwardLimitNoteProblems("# WW_Web__ForwardLimit (1 to 5, default 1) is how many proxy hops are read. Compose: one hop.\n#\nWW_Web__ForwardLimit=1\n", string.Empty));
        Assert.Empty(ForwardLimitNoteProblems("# WW_Web__ForwardLimit: compose does not pass it to the API (one hop, the default); it is for the cloud kits.\nWW_Web__ForwardLimit=1\n", string.Empty));
    }
}
