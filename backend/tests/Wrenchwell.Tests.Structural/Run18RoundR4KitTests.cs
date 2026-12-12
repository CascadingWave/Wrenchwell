using System.Text.Json;
using System.Text.RegularExpressions;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 18 round R4 (workstream E, the AWS install kit, dry run only; rulings F1953, F1954, F1969, F1997, F1998, F2000) structural checks,
/// red first (QA). Missing files make a test FAIL with a message naming the file. Every scanner has a planted negative control that runs on
/// inline text (green before the kit exists, and proof the scanner can fail). No lint tool (terraform, tflint, shellcheck, PSScriptAnalyzer)
/// is needed: those are the Developer's kit-verification evidence (F2004). Helpers shared with R3 (SecretFindings, StringValues, LatestTags,
/// GuideSections, WithoutCode) are reused from Run18RoundR3KitTests, never copied.
/// A1. deploy/aws layout: the 16 Terraform files, terraform.tfvars.example.json, .tflint.hcl, install.ps1, install.sh.
/// A2. variables.tf: postgres_mode validated to rds | ec2 (E1d fallback flag); postgres_engine_version validated to 18.x; enable_apps bool
///     default false; no password/secret/token/credential/key variable unless sensitive (expected none: F2000). outputs.tf: no secret output.
/// A3. terraform.tfvars.example.json: a JSON object; no secret-like name; every string FAKE, RFC 2606, a small enum, a region, an instance
///     class, a version or a 10.0.0.0/8 CIDR; an account id only as 000000000000.
/// A4. rds.tf: postgres, encrypted, private, manage_master_user_password (no password in state), deletion protection, backup retention from a
///     variable, parameter group rds.force_ssl 1. secrets.tf: owner, app, operator and the CA bundle secrets; no secret version with a value
///     and no random_password anywhere (values are put by the script, F2000).
/// A5. s3.tf: files and backups buckets, versioning Enabled, server-side encryption, public access block all four true, TLS-only policy.
/// A6. ecs.tf: Fargate task definitions api/worker/web/tools; passwords only through secrets valueFrom; the entrypoint wrapper writes each
///     secret to a 0400 file under /run/ww and unsets the variable (F1969); WW_Db__AppPasswordFile under /run/ww; S3 storage; VerifyFull with
///     a root certificate file; key ring on EFS /data/keys with transit encryption (F1953); Worker desired_count 1; per-copy limit divided by
///     var.api_max_count (F1954); TrustedProxies = the VPC CIDR (F1997); web WW_TLS_MODE edge (F1998).
/// A7. alb.tf / acm.tf: HTTPS listener with an ACM certificate and a TLS 1.2+ policy, HTTP 301 to HTTPS, /api/* rule to the api target group,
///     /healthz health checks, drop_invalid_header_fields.
/// A8. ecr.tf IMMUTABLE tags with scan on push; no "latest" tag anywhere under deploy/aws.
/// A9. Secrets scan of deploy/aws and docs/install/aws.md (the R3 rules plus AWS secret access keys, ASIA ids and real account ids).
/// A10. docs/install/aws.md sections, no prices, the PostgreSQL 18.6 statement, postgres_mode ec2; kit-verification.md AWS section.
/// </summary>
public sealed class Run18RoundR4KitTests
{
    private static string RepoRoot => Path.GetDirectoryName(RepoPaths.Backend)!;

    private static string Aws => Path.Combine(RepoRoot, "deploy", "aws");

    /// <summary>LF line endings (the .cs and .tf files may be checked out with CRLF; planted texts and kit files are compared with \n).</summary>
    internal static string N(string text) => text.Replace("\r", string.Empty, StringComparison.Ordinal);

    private static string ReadOrFail(string path)
    {
        Assert.True(File.Exists(path), $"{Path.GetRelativePath(RepoRoot, path)} exists (Run 18 R4 AWS kit not written yet?)");
        return N(File.ReadAllText(path));
    }

    private static string Kit(string file) => ReadOrFail(Path.Combine(Aws, file));

    private static string KitOrEmpty(string file) => File.Exists(Path.Combine(Aws, file)) ? N(File.ReadAllText(Path.Combine(Aws, file))) : string.Empty;

    /// <summary>Every .tf file of the kit concatenated (empty when the folder does not exist).</summary>
    private static string AllTf() => Directory.Exists(Aws) ? string.Join("\n", Directory.EnumerateFiles(Aws, "*.tf", SearchOption.AllDirectories).Order().Select(p => N(File.ReadAllText(p)))) : string.Empty;

    /// <summary>Every file of the kit concatenated (templates, wrapper scripts, installers).</summary>
    private static string AllKitText() => Directory.Exists(Aws) ? string.Join("\n", Directory.EnumerateFiles(Aws, "*", SearchOption.AllDirectories).Order().Select(p => N(File.ReadAllText(p)))) : string.Empty;

    internal static readonly string[] TfFiles = ["versions", "variables", "network", "security", "alb", "acm", "ecs", "ecr", "rds", "db_ec2", "efs", "s3", "secrets", "iam", "logs", "outputs"];

    // ============================================================================ HCL helpers (line based, terraform fmt layout)

    internal sealed record HclBlock(string Kind, string[] Labels, string Body);

    private static readonly Regex TopHeader = new(@"^(resource|data|variable|output|locals|module|provider|terraform|moved|import|check|removed)\b(.*)$", RegexOptions.Compiled);

    internal static string NoComments(string text) => string.Join("\n", text.Replace("\r", string.Empty).Split('\n').Where(l => !Regex.IsMatch(l, @"^\s*(#|//)")));

    /// <summary>Top-level blocks: each header line at column 0 up to the next one; full-line comments removed from the body.</summary>
    internal static List<HclBlock> HclBlocks(string tf)
    {
        var lines = tf.Replace("\r", string.Empty).Split('\n');
        var blocks = new List<HclBlock>();
        var start = -1;
        for (var i = 0; i <= lines.Length; i++)
        {
            if (i < lines.Length && !TopHeader.IsMatch(lines[i])) continue;
            if (start >= 0)
            {
                var m = TopHeader.Match(lines[start]);
                var labels = Regex.Matches(m.Groups[2].Value, "\"([^\"]*)\"").Select(x => x.Groups[1].Value).ToArray();
                blocks.Add(new HclBlock(m.Groups[1].Value, labels, NoComments(string.Join("\n", lines[start..i]))));
            }

            start = i;
        }

        return blocks;
    }

    internal static List<HclBlock> Resources(string tf, string type) =>
        [.. HclBlocks(tf).Where(b => b.Kind == "resource" && b.Labels.Length >= 2 && b.Labels[0] == type)];

    internal static string Label(HclBlock b) => b.Labels.Length >= 2 ? b.Labels[1] : b.Labels.FirstOrDefault() ?? string.Empty;

    internal static bool HasAttr(string body, string name, string valuePattern) =>
        Regex.IsMatch(body, $@"(?m)^\s*{Regex.Escape(name)}\s*=\s*(?:{valuePattern})\s*(#.*|//.*)?$");

    internal static bool ForEach(HclBlock b) => Regex.IsMatch(b.Body, @"(?m)^\s*for_each\s*=");

    internal static string? VarBody(string tf, string name) => HclBlocks(tf).FirstOrDefault(b => b.Kind == "variable" && b.Labels.FirstOrDefault() == name)?.Body;

    /// <summary>The default of a variable, unquoted, or null.</summary>
    internal static string? VariableDefault(string tf, string name)
    {
        var body = VarBody(tf, name);
        if (body is null) return null;
        var m = Regex.Match(body, @"(?m)^\s*default\s*=\s*(.+?)\s*$");
        return m.Success ? m.Groups[1].Value.Trim('"') : null;
    }

    internal static string? Condition(string body)
    {
        var m = Regex.Match(body, @"condition\s*=\s*([\s\S]*?)\n\s*error_message");
        if (m.Success) return m.Groups[1].Value;
        m = Regex.Match(body, @"(?m)condition\s*=\s*(.+)$");
        return m.Success ? m.Groups[1].Value : null;
    }

    // ============================================================================ A1 layout

    [Fact] // A1: the kit's Terraform files, example variables, tflint config and both installers exist
    public void A1_GivenAwsKit_WhenListed_ThenTerraformFilesExampleAndScriptsExist()
    {
        var expected = TfFiles.Select(f => f + ".tf").Concat(["terraform.tfvars.example.json", ".tflint.hcl", "install.ps1", "install.sh"]);
        var missing = expected.Where(f => !File.Exists(Path.Combine(Aws, f))).Select(f => "deploy/aws/" + f).ToList();
        Assert.True(missing.Count == 0, "missing: " + string.Join(", ", missing));
    }

    // ============================================================================ A2 variables.tf / outputs.tf

    /// <summary>A variable or output name that is, or looks like, a secret. Names ending in arn/name/id/alias are identifiers of a secret,
    /// not a secret; an SSH public key and a key vault are not secrets.</summary>
    internal static bool IsSecretLikeName(string name)
    {
        var words = Regex.Matches(name, @"[A-Z]?[a-z0-9]+|[A-Z]+(?![a-z])").Select(m => m.Value.ToLowerInvariant()).ToList();
        if (words.Count == 0) return false;
        if (words[^1] is "arn" or "arns" or "name" or "names" or "id" or "ids" or "alias") return false;
        if (Regex.IsMatch(name, "password|passwd|pwd|secret|token|credential|connection_?string", RegexOptions.IgnoreCase)) return true;
        for (var i = 0; i < words.Count; i++)
        {
            if (words[i] is "key" or "keys" && !(i + 1 < words.Count && words[i + 1] == "vault") && !(i > 0 && words[i - 1] == "public")) return true;
            if (words[i].EndsWith("key", StringComparison.Ordinal) && words[i] != "key" && words[i] is not "monkey" and not "turkey") return true;
        }

        return false;
    }

    internal static List<string> VariableProblems(string tf)
    {
        var problems = new List<string>();
        var mode = VarBody(tf, "postgres_mode");
        if (mode is null) problems.Add("no variable postgres_mode (the PostgreSQL-on-EC2 fallback flag)");
        else if (Condition(mode) is not { } mc) problems.Add("postgres_mode has no validation");
        else
        {
            var values = Regex.Matches(mc, "\"([^\"]*)\"").Select(m => m.Groups[1].Value).Distinct().Order().ToList();
            if (!values.SequenceEqual(["ec2", "rds"])) problems.Add($"postgres_mode validation allows exactly rds and ec2 (found: {string.Join(",", values)})");
        }

        var ver = VarBody(tf, "postgres_engine_version");
        if (ver is null) problems.Add("no variable postgres_engine_version");
        else
        {
            if (Condition(ver) is not { } vc || !Regex.IsMatch(vc, @"""\^?18(\\\\)?\.")) problems.Add("postgres_engine_version validation requires a value starting with 18.");
            if (VariableDefault(tf, "postgres_engine_version") is { } d && !d.StartsWith("18.", StringComparison.Ordinal)) problems.Add($"postgres_engine_version default starts with 18. (found {d})");
        }

        var apps = VarBody(tf, "enable_apps");
        if (apps is null) problems.Add("no variable enable_apps");
        else
        {
            if (!HasAttr(apps, "type", "bool")) problems.Add("enable_apps is type = bool");
            if (VariableDefault(tf, "enable_apps") != "false") problems.Add("enable_apps default = false (infrastructure first)");
        }

        foreach (var v in HclBlocks(tf).Where(b => b.Kind == "variable" && b.Labels.Length > 0))
        {
            if (IsSecretLikeName(v.Labels[0]) && !HasAttr(v.Body, "sensitive", "true")) problems.Add($"variable {v.Labels[0]} looks like a secret and is not sensitive = true (passwords go to Secrets Manager through the script, F2000)");
        }

        return problems;
    }

    internal static List<string> OutputProblems(string tf) =>
        [.. HclBlocks(tf).Where(b => b.Kind == "output" && b.Labels.Length > 0 && IsSecretLikeName(b.Labels[0]) && !HasAttr(b.Body, "sensitive", "true")).Select(b => $"output {b.Labels[0]} looks like a secret")];

    [Fact] // A2: postgres_mode rds|ec2, engine 18.x, enable_apps bool false, no secret variable
    public void A2_GivenVariablesTf_WhenRead_ThenModeFlagVersion18EnableAppsAndNoSecretVariables()
    {
        var problems = VariableProblems(Kit("variables.tf"));
        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    [Fact] // A2: no output named like a secret
    public void A2_GivenOutputsTf_WhenRead_ThenNoSecretOutput()
    {
        var problems = OutputProblems(Kit("outputs.tf"));
        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    internal static readonly string PlantedVariables = N("""
        variable "name_prefix" {
          type = string
        }

        variable "postgres_mode" {
          type    = string
          default = "rds"
          validation {
            condition     = contains(["rds", "ec2"], var.postgres_mode)
            error_message = "postgres_mode is rds or ec2."
          }
        }

        variable "postgres_engine_version" {
          type    = string
          default = "18.6"
          validation {
            condition     = startswith(var.postgres_engine_version, "18.")
            error_message = "PostgreSQL 18 only."
          }
        }

        variable "enable_apps" {
          type    = bool
          default = false
        }

        variable "kms_key_arn" {
          type    = string
          default = ""
        }

        variable "deletion_protection" {
          type    = bool
          default = true
        }
        """);

    [Fact] // A2 planted controls
    public void A2_Control_GivenPlantedVariables_WhenChecked_ThenScannersFire()
    {
        Assert.Empty(VariableProblems(PlantedVariables));
        Assert.Empty(VariableProblems(PlantedVariables.Replace("startswith(var.postgres_engine_version, \"18.\")", "can(regex(\"^18\\\\.\", var.postgres_engine_version))", StringComparison.Ordinal)));
        Assert.Contains(VariableProblems(PlantedVariables.Replace("[\"rds\", \"ec2\"]", "[\"rds\", \"ec2\", \"aurora\"]", StringComparison.Ordinal)), p => p.Contains("postgres_mode", StringComparison.Ordinal));
        Assert.Contains(VariableProblems(PlantedVariables.Replace("\"18.\")", "\"17.\")", StringComparison.Ordinal)), p => p.Contains("postgres_engine_version", StringComparison.Ordinal));
        Assert.Contains(VariableProblems(PlantedVariables.Replace("default = \"18.6\"", "default = \"17.2\"", StringComparison.Ordinal)), p => p.Contains("default", StringComparison.Ordinal));
        Assert.Contains(VariableProblems(PlantedVariables.Replace("type    = bool\n  default = false", "type    = bool\n  default = true", StringComparison.Ordinal)), p => p.Contains("enable_apps", StringComparison.Ordinal));
        Assert.Contains(VariableProblems(PlantedVariables.Replace("variable \"postgres_mode\"", "variable \"db_mode\"", StringComparison.Ordinal)), p => p.Contains("no variable postgres_mode", StringComparison.Ordinal));

        const string pw = "\nvariable \"db_master_password\" {\n  type = string\n}\n";
        Assert.Contains(VariableProblems(PlantedVariables + pw), p => p.Contains("db_master_password", StringComparison.Ordinal));
        Assert.Contains(VariableProblems(PlantedVariables + "\nvariable \"access_key\" {\n  type = string\n}\n"), p => p.Contains("access_key", StringComparison.Ordinal));
        Assert.Empty(VariableProblems(PlantedVariables + pw.Replace("type = string", "type      = string\n  sensitive = true", StringComparison.Ordinal)));
        Assert.Empty(VariableProblems(PlantedVariables + "\nvariable \"ssh_public_key\" {\n  type = string\n}\n"));

        Assert.Equal(["output db_password looks like a secret"], OutputProblems("output \"db_password\" {\n  value = x\n}\noutput \"db_password_secret_arn\" {\n  value = y\n}\n"));
        Assert.Empty(OutputProblems("output \"api_token\" {\n  value     = x\n  sensitive = true\n}\n"));
    }

    // ============================================================================ A3 terraform.tfvars.example.json

    internal static readonly HashSet<string> AwsEnums = new(StringComparer.OrdinalIgnoreCase)
    {
        "rds", "ec2", "true", "false", "gp2", "gp3", "io2", "FARGATE", "FARGATE_SPOT", "X86_64", "ARM64", "LINUX",
    };

    internal static bool IsAcceptableAwsExampleString(string v)
    {
        if (v.Length == 0) return true;
        if (v.Contains("fake", StringComparison.OrdinalIgnoreCase)) return true;
        if (AwsEnums.Contains(v)) return true;
        if (v == "000000000000") return true; // the one account id the example may carry
        if (Regex.IsMatch(v, @"^\d{1,6}(\.\d+){0,3}$")) return true; // a version or a size ('18.6', '512')
        if (Regex.IsMatch(v, @"^(us|eu|ap|ca|sa|me|af|il|mx)(-gov)?-(east|west|north|south|central|northeast|southeast|southwest|northwest)-\d$")) return true; // region names
        if (Regex.IsMatch(v, @"^(db\.)?[a-z][a-z0-9]*\.(nano|micro|small|medium|large|xlarge|\d{1,2}xlarge|metal)$")) return true; // instance classes
        if (Regex.IsMatch(v, @"^ELBSecurityPolicy-[A-Za-z0-9-]+$")) return true;
        var cidr = Regex.Match(v, @"^10\.(\d{1,3})\.(\d{1,3})\.(\d{1,3})/(\d{1,2})$");
        if (cidr.Success) return cidr.Groups.Values.Skip(1).Take(3).All(g => int.Parse(g.Value, System.Globalization.CultureInfo.InvariantCulture) <= 255) && int.Parse(cidr.Groups[4].Value, System.Globalization.CultureInfo.InvariantCulture) is >= 8 and <= 28;
        // RFC 2606 names: example.com/.org/.net and *.test, *.example, *.invalid (host names, e-mail addresses, URLs)
        return Regex.IsMatch(v, @"^(https?://)?([A-Za-z0-9._%+-]+@)?([A-Za-z0-9-]+\.)*(example\.(com|org|net)|[A-Za-z0-9-]+\.(test|example|invalid))(:\d+)?(/\S*)?$", RegexOptions.IgnoreCase);
    }

    internal static readonly Regex AccountId = new(@"(?<![\d.])\d{12}(?![\d.])", RegexOptions.Compiled);

    internal static List<string> TfvarsProblems(string json)
    {
        var problems = new List<string>();
        JsonDocument doc;
        try { doc = JsonDocument.Parse(json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Disallow }); }
        catch (JsonException ex) { return [$"not valid JSON: {ex.Message}"]; }

        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return ["the root is not an object of variable values"];
            if (!doc.RootElement.EnumerateObject().Any()) problems.Add("no variable values");
            foreach (var p in doc.RootElement.EnumerateObject())
            {
                if (IsSecretLikeName(p.Name)) problems.Add($"secret-like variable {p.Name} (passwords are generated by the script, never in a file)");
                foreach (var s in Run18RoundR3KitTests.StringValues(p.Value).Where(s => !IsAcceptableAwsExampleString(s))) problems.Add($"{p.Name} = '{s}' is not FAKE-marked, an RFC 2606 name or an allowed value");
            }
        }

        foreach (var a in AccountId.Matches(json).Select(m => m.Value).Where(a => a != "000000000000")) problems.Add($"account id {a[..2]}... (only 000000000000 is allowed)");
        return problems;
    }

    [Fact] // A3: the example variable file is a JSON object, has no secret variable, and every value is FAKE, RFC 2606 or an allowed value
    public void A3_GivenExampleVariables_WhenParsed_ThenObjectNoSecretsAndFakeValues()
    {
        var problems = TfvarsProblems(Kit("terraform.tfvars.example.json"));
        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    [Fact] // A3 planted controls
    public void A3_Control_GivenPlantedVarFiles_WhenChecked_ThenProblemsFound()
    {
        const string good = """
            { "name_prefix": "wwfake", "region": "us-east-1", "postgres_mode": "rds", "postgres_engine_version": "18.6",
              "db_instance_class": "db.t4g.medium", "db_ec2_instance_type": "m7g.large", "public_hostname": "cmms.example.com",
              "vpc_cidr": "10.42.0.0/16", "api_min_count": 1, "api_max_count": 3, "enable_apps": false, "account_hint": "000000000000",
              "admin_email": "admin@example.org", "kms_key_arn": "", "tags": { "Owner": "FAKE-owner" } }
            """;
        Assert.Empty(TfvarsProblems(good));
        Assert.Contains(TfvarsProblems(good.Replace("\"name_prefix\"", "\"db_master_password\"", StringComparison.Ordinal)), p => p.Contains("db_master_password", StringComparison.Ordinal));
        Assert.Contains(TfvarsProblems(good.Replace("\"name_prefix\"", "\"github_token\"", StringComparison.Ordinal)), p => p.Contains("github_token", StringComparison.Ordinal));
        Assert.Contains(TfvarsProblems(good.Replace("\"name_prefix\"", "\"access_key\"", StringComparison.Ordinal)), p => p.Contains("access_key", StringComparison.Ordinal));
        Assert.Contains(TfvarsProblems(good.Replace("cmms.example.com", "cmms.contoso.com", StringComparison.Ordinal)), p => p.Contains("contoso", StringComparison.Ordinal));
        Assert.Contains(TfvarsProblems(good.Replace("000000000000", "1234" + "56789012", StringComparison.Ordinal)), p => p.StartsWith("account id", StringComparison.Ordinal));
        Assert.Contains(TfvarsProblems(good.Replace("10.42.0.0/16", "172.16.0.0/16", StringComparison.Ordinal)), p => p.Contains("172.16", StringComparison.Ordinal));
        Assert.Contains(TfvarsProblems(good.Replace("FAKE-owner", "Owner", StringComparison.Ordinal)), p => p.Contains("tags", StringComparison.Ordinal));
        Assert.NotEmpty(TfvarsProblems("{ not json"));
        Assert.NotEmpty(TfvarsProblems("[]"));
    }

    // ============================================================================ A4 rds.tf / secrets.tf

    internal static List<string> RdsProblems(string rds, string variables)
    {
        var problems = new List<string>();
        var dbs = Resources(rds, "aws_db_instance");
        if (dbs.Count == 0) problems.Add("no aws_db_instance");
        foreach (var db in dbs)
        {
            var n = "aws_db_instance." + Label(db);
            if (!HasAttr(db.Body, "engine", "\"postgres\"")) problems.Add($"{n}: engine = \"postgres\"");
            if (!HasAttr(db.Body, "storage_encrypted", "true")) problems.Add($"{n}: storage_encrypted = true");
            if (!HasAttr(db.Body, "publicly_accessible", "false")) problems.Add($"{n}: publicly_accessible = false");
            if (!HasAttr(db.Body, "manage_master_user_password", "true")) problems.Add($"{n}: manage_master_user_password = true (RDS keeps the admin password in Secrets Manager)");
            if (Regex.IsMatch(db.Body, @"(?m)^\s*password\s*=")) problems.Add($"{n}: a password attribute (it would enter the state)");
            var dp = Regex.Match(db.Body, @"(?m)^\s*deletion_protection\s*=\s*(true|var\.(\w+))\s*$");
            if (!dp.Success || (dp.Groups[2].Success && VariableDefault(variables, dp.Groups[2].Value) != "true")) problems.Add($"{n}: deletion_protection = true (or a variable defaulting to true)");
            if (!HasAttr(db.Body, "backup_retention_period", @"var\.\w+")) problems.Add($"{n}: backup_retention_period = var.<name>");
            if (!Regex.IsMatch(db.Body, @"(?m)^\s*parameter_group_name\s*=\s*aws_db_parameter_group\.")) problems.Add($"{n}: parameter_group_name refers to an aws_db_parameter_group");
        }

        if (!Resources(rds, "aws_db_parameter_group").Any(pg => Regex.IsMatch(pg.Body, @"""rds\.force_ssl""[\s\S]{0,80}?value\s*=\s*""?1""?(?!\d)")))
        {
            problems.Add("no aws_db_parameter_group setting rds.force_ssl to 1");
        }

        return problems;
    }

    internal static List<string> SecretsProblems(string secrets, string allTf)
    {
        var problems = new List<string>();
        var list = Resources(secrets, "aws_secretsmanager_secret");
        var text = string.Join("\n", list.Select(s => Label(s) + "\n" + s.Body)).ToLowerInvariant();
        foreach (var (what, pattern) in new[] { ("ww-owner", "owner"), ("ww-app", "(?<![a-z])app(?![a-z])"), ("ww-operator", "operator"), ("the RDS CA bundle", "(?<![a-z])ca(?![a-z])|ca[-_]?bundle") })
        {
            if (!Regex.IsMatch(text, pattern)) problems.Add($"no aws_secretsmanager_secret for {what}");
        }

        foreach (var v in Resources(allTf, "aws_secretsmanager_secret_version").Where(v => Regex.IsMatch(v.Body, @"(?m)^\s*secret_(string|binary)\s*=")))
        {
            problems.Add($"aws_secretsmanager_secret_version.{Label(v)} carries a value (values are put by the script, never in the state)");
        }

        foreach (var r in Resources(allTf, "random_password")) problems.Add($"random_password.{Label(r)} (a generated password would enter the state)");
        return problems;
    }

    [Fact] // A4: RDS PostgreSQL encrypted, private, managed admin password, deletion protection, retention variable, force_ssl
    public void A4_GivenRdsTf_WhenRead_ThenEncryptedPrivateManagedPasswordAndForceSsl()
    {
        var problems = RdsProblems(Kit("rds.tf"), KitOrEmpty("variables.tf"));
        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    [Fact] // A4: the four secrets exist as containers only; no value and no generated password in Terraform
    public void A4_GivenSecretsTf_WhenRead_ThenSecretsWithoutValues()
    {
        var problems = SecretsProblems(Kit("secrets.tf"), AllTf());
        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    internal static readonly string PlantedRds = N("""
        resource "aws_db_parameter_group" "pg" {
          family = "postgres18"
          parameter {
            name  = "rds.force_ssl"
            value = "1"
          }
        }

        resource "aws_db_instance" "db" {
          count                       = var.postgres_mode == "rds" ? 1 : 0
          engine                      = "postgres"
          engine_version              = var.postgres_engine_version
          storage_encrypted           = true
          publicly_accessible         = false
          manage_master_user_password = true
          deletion_protection         = true
          backup_retention_period     = var.backup_retention_days
          parameter_group_name        = aws_db_parameter_group.pg.name
        }
        """);

    internal static readonly string PlantedSecrets = N("""
        resource "aws_secretsmanager_secret" "owner" {
          name = "${var.name_prefix}-ww-owner-password"
        }

        resource "aws_secretsmanager_secret" "app" {
          name = "${var.name_prefix}-ww-app-password"
        }

        resource "aws_secretsmanager_secret" "operator" {
          name = "${var.name_prefix}-ww-operator-password"
        }

        resource "aws_secretsmanager_secret" "rds_ca" {
          name = "${var.name_prefix}-rds-ca-bundle"
        }
        """);

    [Fact] // A4 planted controls
    public void A4_Control_GivenPlantedRdsAndSecrets_WhenChecked_ThenScannersFire()
    {
        Assert.Empty(RdsProblems(PlantedRds, PlantedVariables));
        Assert.Empty(RdsProblems(PlantedRds.Replace("deletion_protection         = true", "deletion_protection         = var.deletion_protection", StringComparison.Ordinal), PlantedVariables));
        Assert.Contains(RdsProblems(PlantedRds.Replace("deletion_protection         = true", "deletion_protection         = var.deletion_protection", StringComparison.Ordinal), PlantedVariables.Replace("default = true", "default = false", StringComparison.Ordinal)), p => p.Contains("deletion_protection", StringComparison.Ordinal));
        Assert.Contains(RdsProblems(PlantedRds.Replace("publicly_accessible         = false", "publicly_accessible         = true", StringComparison.Ordinal), string.Empty), p => p.Contains("publicly_accessible", StringComparison.Ordinal));
        Assert.Contains(RdsProblems(PlantedRds.Replace("storage_encrypted           = true", "storage_encrypted           = false", StringComparison.Ordinal), string.Empty), p => p.Contains("storage_encrypted", StringComparison.Ordinal));
        var withPassword = RdsProblems(PlantedRds.Replace("manage_master_user_password = true", "password                    = var.db_password", StringComparison.Ordinal), string.Empty);
        Assert.Contains(withPassword, p => p.Contains("manage_master_user_password", StringComparison.Ordinal));
        Assert.Contains(withPassword, p => p.Contains("password attribute", StringComparison.Ordinal));
        Assert.Contains(RdsProblems(PlantedRds.Replace("value = \"1\"", "value = \"0\"", StringComparison.Ordinal), string.Empty), p => p.Contains("rds.force_ssl", StringComparison.Ordinal));
        Assert.Contains(RdsProblems(PlantedRds.Replace("var.backup_retention_days", "7", StringComparison.Ordinal), string.Empty), p => p.Contains("backup_retention_period", StringComparison.Ordinal));
        Assert.Contains(RdsProblems(PlantedRds.Replace("engine                      = \"postgres\"", "# engine = \"postgres\"", StringComparison.Ordinal), string.Empty), p => p.Contains("engine", StringComparison.Ordinal));
        Assert.NotEmpty(RdsProblems(string.Empty, string.Empty));

        Assert.Empty(SecretsProblems(PlantedSecrets, PlantedSecrets));
        var noOperator = PlantedSecrets.Replace("resource \"aws_secretsmanager_secret\" \"operator\" {\n  name = \"${var.name_prefix}-ww-operator-password\"\n}\n", string.Empty, StringComparison.Ordinal);
        Assert.Contains(SecretsProblems(noOperator, noOperator), p => p.Contains("ww-operator", StringComparison.Ordinal));
        const string version = "\nresource \"aws_secretsmanager_secret_version\" \"app\" {\n  secret_id     = aws_secretsmanager_secret.app.id\n  secret_string = random_password.app.result\n}\n\nresource \"random_password\" \"app\" {\n  length = 32\n}\n";
        var withVersion = SecretsProblems(PlantedSecrets, PlantedSecrets + version);
        Assert.Contains(withVersion, p => p.StartsWith("aws_secretsmanager_secret_version.app", StringComparison.Ordinal));
        Assert.Contains(withVersion, p => p.StartsWith("random_password.app", StringComparison.Ordinal));
        Assert.Empty(SecretsProblems(PlantedSecrets, PlantedSecrets + "\nresource \"aws_secretsmanager_secret_version\" \"marker\" {\n  secret_id = x\n}\n"));
    }

    // ============================================================================ A5 s3.tf

    internal static List<string> S3Problems(string s3)
    {
        var problems = new List<string>();
        var buckets = Resources(s3, "aws_s3_bucket");
        if (buckets.Count == 0) problems.Add("no aws_s3_bucket");
        if (!Regex.IsMatch(s3, "files", RegexOptions.IgnoreCase) || !Regex.IsMatch(s3, "backups", RegexOptions.IgnoreCase)) problems.Add("no files and backups buckets");
        if (buckets.Count < 2 && !buckets.Any(ForEach)) problems.Add("fewer than two buckets (files and backups)");

        foreach (var type in new[] { "aws_s3_bucket_versioning", "aws_s3_bucket_server_side_encryption_configuration", "aws_s3_bucket_public_access_block", "aws_s3_bucket_policy" })
        {
            var rs = Resources(s3, type);
            if (rs.Count == 0 || (rs.Count < buckets.Count && !rs.Any(ForEach))) problems.Add($"not every bucket has an {type}");
        }

        foreach (var v in Resources(s3, "aws_s3_bucket_versioning").Where(v => !HasAttr(v.Body, "status", "\"Enabled\""))) problems.Add($"aws_s3_bucket_versioning.{Label(v)}: status = \"Enabled\"");
        foreach (var e in Resources(s3, "aws_s3_bucket_server_side_encryption_configuration").Where(e => !HasAttr(e.Body, "sse_algorithm", "\"(AES256|aws:kms|aws:kms:dsse)\""))) problems.Add($"aws_s3_bucket_server_side_encryption_configuration.{Label(e)}: sse_algorithm");
        foreach (var b in Resources(s3, "aws_s3_bucket_public_access_block"))
        {
            foreach (var a in new[] { "block_public_acls", "block_public_policy", "ignore_public_acls", "restrict_public_buckets" }.Where(a => !HasAttr(b.Body, a, "true"))) problems.Add($"aws_s3_bucket_public_access_block.{Label(b)}: {a} = true");
        }

        var text = NoComments(s3);
        if (!Regex.IsMatch(text, @"aws:SecureTransport[\s\S]{0,160}?""false""") || !text.Contains("Deny", StringComparison.Ordinal)) problems.Add("no bucket policy denying requests without TLS (aws:SecureTransport false)");
        return problems;
    }

    [Fact] // A5: both buckets versioned, encrypted, private, TLS only
    public void A5_GivenS3Tf_WhenRead_ThenVersionedEncryptedPrivateTlsOnly()
    {
        var problems = S3Problems(Kit("s3.tf"));
        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    internal static readonly string PlantedS3 = N("""
        resource "aws_s3_bucket" "this" {
          for_each = toset(["files", "backups"])
          bucket   = "${var.name_prefix}-${each.key}"
        }

        resource "aws_s3_bucket_versioning" "this" {
          for_each = aws_s3_bucket.this
          bucket   = each.value.id
          versioning_configuration {
            status = "Enabled"
          }
        }

        resource "aws_s3_bucket_server_side_encryption_configuration" "this" {
          for_each = aws_s3_bucket.this
          bucket   = each.value.id
          rule {
            apply_server_side_encryption_by_default {
              sse_algorithm = "aws:kms"
            }
          }
        }

        resource "aws_s3_bucket_public_access_block" "this" {
          for_each                = aws_s3_bucket.this
          bucket                  = each.value.id
          block_public_acls       = true
          block_public_policy     = true
          ignore_public_acls      = true
          restrict_public_buckets = true
        }

        resource "aws_s3_bucket_policy" "this" {
          for_each = aws_s3_bucket.this
          bucket   = each.value.id
          policy   = data.aws_iam_policy_document.tls_only[each.key].json
        }

        data "aws_iam_policy_document" "tls_only" {
          for_each = aws_s3_bucket.this
          statement {
            effect = "Deny"
            condition {
              test     = "Bool"
              variable = "aws:SecureTransport"
              values   = ["false"]
            }
          }
        }
        """);

    [Fact] // A5 planted controls
    public void A5_Control_GivenPlantedS3_WhenChecked_ThenScannersFire()
    {
        Assert.Empty(S3Problems(PlantedS3));
        Assert.Contains(S3Problems(PlantedS3.Replace("status = \"Enabled\"", "status = \"Suspended\"", StringComparison.Ordinal)), p => p.Contains("Enabled", StringComparison.Ordinal));
        Assert.Contains(S3Problems(PlantedS3.Replace("restrict_public_buckets = true", "restrict_public_buckets = false", StringComparison.Ordinal)), p => p.Contains("restrict_public_buckets", StringComparison.Ordinal));
        Assert.Contains(S3Problems(PlantedS3.Replace("aws:SecureTransport", "aws:SourceIp", StringComparison.Ordinal)), p => p.Contains("SecureTransport", StringComparison.Ordinal));
        Assert.Contains(S3Problems(PlantedS3.Replace("sse_algorithm = \"aws:kms\"", "sse_algorithm = \"NONE\"", StringComparison.Ordinal)), p => p.Contains("sse_algorithm", StringComparison.Ordinal));

        // count form: two buckets, only one encryption configuration
        var counted = N("""
            resource "aws_s3_bucket" "files" {
              bucket = "x-files"
            }

            resource "aws_s3_bucket" "backups" {
              bucket = "x-backups"
            }

            """) + PlantedS3[PlantedS3.IndexOf("resource \"aws_s3_bucket_versioning\"", StringComparison.Ordinal)..].Replace("for_each = aws_s3_bucket.this\n  bucket   = each.value.id\n  rule", "bucket = aws_s3_bucket.files.id\n  rule", StringComparison.Ordinal);
        Assert.Contains(S3Problems(counted), p => p.Contains("aws_s3_bucket_server_side_encryption_configuration", StringComparison.Ordinal));
    }

    // ============================================================================ A6 ecs.tf

    /// <summary>The value expression of an env entry: `name = "X", value = ...` (container definition) or `X = ...` (a map); quotes removed.</summary>
    internal static string? EnvExpr(string text, string name)
    {
        var n = Regex.Escape(name);
        var m = Regex.Match(text, $@"name""?\s*[=:]\s*""{n}""\s*,?\s*""?value""?\s*[=:]\s*(?:""([^""]*)""|([^\n,}}]+))");
        if (!m.Success) m = Regex.Match(text, $@"(?<![\w""])""?{n}""?\s*[=:]\s*(?:""([^""]*)""|([^\n,}}]+))");
        if (!m.Success) return null;
        return m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value.Trim();
    }

    /// <summary>Env names given a VALUE (not valueFrom) that would carry a secret instead of a *File path.</summary>
    internal static List<string> SecretValueEnvNames(string text) =>
        [.. Regex.Matches(text, @"name""?\s*[=:]\s*""(WW_\w+)""\s*,?\s*""?value""?\s*[=:]").Select(m => m.Groups[1].Value).Distinct()
            .Where(n => Regex.IsMatch(n, "password|secret|connectionstring|accountkey|accesskey|token", RegexOptions.IgnoreCase) && !n.EndsWith("File", StringComparison.Ordinal))];

    internal static List<string> EcsProblems(string ecs, string allTf, string kitText)
    {
        var problems = new List<string>();
        var tds = Resources(ecs, "aws_ecs_task_definition");
        if (tds.Count == 0) problems.Add("no aws_ecs_task_definition");
        foreach (var role in new[] { "api", "worker", "web", "tools" })
        {
            if (!tds.Any(t => Label(t).Contains(role, StringComparison.OrdinalIgnoreCase)) && !(tds.Any(ForEach) && Regex.IsMatch(ecs, $@"\b{role}\b"))) problems.Add($"no task definition for {role}");
        }

        foreach (var t in tds.Where(t => !Regex.IsMatch(t.Body, @"requires_compatibilities\s*=\s*\[\s*""FARGATE"""))) problems.Add($"aws_ecs_task_definition.{Label(t)}: requires_compatibilities [\"FARGATE\"]");

        if (!Regex.IsMatch(ecs, @"valueFrom""?\s*[=:]\s*[^\n]*(secret|arn)", RegexOptions.IgnoreCase)) problems.Add("no container secret given through valueFrom (Secrets Manager ARN)");
        var bad = SecretValueEnvNames(ecs);
        if (bad.Count > 0) problems.Add("environment values that would carry a secret: " + string.Join(", ", bad));
        if (Regex.IsMatch(ecs, @"value""?\s*[=:]\s*[^\n]*(random_password|secret_string)")) problems.Add("a generated password or secret string passed as an environment value");

        var appPw = EnvExpr(ecs, "WW_Db__AppPasswordFile");
        if (appPw is null || !appPw.StartsWith("/run/ww/", StringComparison.Ordinal)) problems.Add($"WW_Db__AppPasswordFile is a file under /run/ww (found {appPw ?? "none"})");
        if (!Regex.IsMatch(ecs, "entry_?point", RegexOptions.IgnoreCase)) problems.Add("no entryPoint (the secret-to-file wrapper, F1969)");
        if (!kitText.Contains("/run/ww", StringComparison.Ordinal) || !Regex.IsMatch(kitText, @"\bunset\b") || !Regex.IsMatch(kitText, @"\bexec\b")) problems.Add("the entrypoint wrapper writes secrets under /run/ww, unsets the variable and execs the app (F1969)");
        if (!Regex.IsMatch(kitText, @"chmod\s+0?400\b|umask\s+0?277\b|\b0400\b")) problems.Add("the wrapper's secret files are mode 0400 (F1969)");

        if (EnvExpr(ecs, "WW_Storage__Provider") != "S3") problems.Add("WW_Storage__Provider = S3");
        if (!Regex.IsMatch(ecs, @"""WW_Db__SslMode""[\s\S]{0,200}?""VerifyFull""")) problems.Add("WW_Db__SslMode VerifyFull (rds mode)");
        if (!ecs.Contains("\"WW_Db__RootCertificateFile\"", StringComparison.Ordinal)) problems.Add("WW_Db__RootCertificateFile is set (the RDS CA bundle)");

        var keyPath = EnvExpr(ecs, "WW_DataProtection__KeyPath");
        var mounts = Regex.Matches(ecs, @"containerPath""?\s*[=:]\s*""([^""]+)""").Select(m => m.Groups[1].Value.TrimEnd('/')).ToList();
        if (keyPath is null || !keyPath.StartsWith("/data/keys", StringComparison.Ordinal)) problems.Add($"WW_DataProtection__KeyPath is under /data/keys (found {keyPath ?? "none"})");
        else if (!mounts.Any(mp => keyPath.TrimEnd('/') == mp || keyPath.StartsWith(mp + "/", StringComparison.Ordinal))) problems.Add($"WW_DataProtection__KeyPath '{keyPath}' is not under a mounted volume ({string.Join(", ", mounts)})");
        if (!ecs.Contains("efs_volume_configuration", StringComparison.Ordinal) || !HasAttr(NoComments(ecs), "transit_encryption", "\"ENABLED\"")) problems.Add("the key ring EFS volume has transit_encryption = \"ENABLED\" (F1953)");

        var workers = Resources(ecs, "aws_ecs_service").Where(s => Label(s).Contains("worker", StringComparison.OrdinalIgnoreCase)).ToList();
        if (workers.Count != 1) problems.Add($"one aws_ecs_service for the worker (found {workers.Count})");
        else if (!HasAttr(workers[0].Body, "desired_count", "1")) problems.Add("the worker service desired_count = 1");

        if (!Regex.IsMatch(NoComments(allTf), @"/\s*\(?\s*var\.api_max_count\b")) problems.Add("no per-copy limit divided by var.api_max_count (F1954)");
        if (!ecs.Contains("\"WW_Web__AuthRequestsPerWindow\"", StringComparison.Ordinal)) problems.Add("WW_Web__AuthRequestsPerWindow is set (per copy, F1954)");
        var proxies = EnvExpr(ecs, "WW_Web__TrustedProxies");
        if (proxies is null || !proxies.Contains("cidr", StringComparison.OrdinalIgnoreCase)) problems.Add($"WW_Web__TrustedProxies is the VPC CIDR (found {proxies ?? "none"})");
        if (EnvExpr(ecs, "WW_TLS_MODE") != "edge") problems.Add("the web container WW_TLS_MODE = edge (F1998)");
        return problems;
    }

    [Fact] // A6: Fargate tasks, secrets as files through the wrapper, S3, VerifyFull, EFS key ring, one worker, per-copy limit, proxies, edge
    public void A6_GivenEcsTf_WhenRead_ThenTaskDefinitionsMatchTheContract()
    {
        var problems = EcsProblems(Kit("ecs.tf"), AllTf(), AllKitText());
        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    internal static readonly string PlantedEcs = N("""
        locals {
          auth_per_copy = ceil(var.auth_requests_total / var.api_max_count)
        }

        resource "aws_ecs_task_definition" "api" {
          family                   = "${var.name_prefix}-api"
          requires_compatibilities = ["FARGATE"]
          volume {
            name = "keys"
            efs_volume_configuration {
              file_system_id     = aws_efs_file_system.keys.id
              transit_encryption = "ENABLED"
            }
          }
          container_definitions = jsonencode([{
            name        = "api"
            entryPoint  = ["/bin/sh", "-c", "umask 0277; mkdir -p /run/ww; printf '%s' \"$WW_SECRET_APP\" > /run/ww/app-password; unset WW_SECRET_APP; exec dotnet Wrenchwell.Api.dll"]
            mountPoints = [{ sourceVolume = "keys", containerPath = "/data/keys" }]
            secrets     = [{ name = "WW_SECRET_APP", valueFrom = aws_secretsmanager_secret.app.arn }]
            environment = [
              { name = "WW_Db__AppPasswordFile", value = "/run/ww/app-password" },
              { name = "WW_Storage__Provider", value = "S3" },
              { name = "WW_Db__SslMode", value = var.postgres_mode == "rds" ? "VerifyFull" : "Prefer" },
              { name = "WW_Db__RootCertificateFile", value = "/run/ww/rds-ca.pem" },
              { name = "WW_DataProtection__KeyPath", value = "/data/keys" },
              { name = "WW_Web__TrustedProxies", value = var.vpc_cidr },
              { name = "WW_Web__AuthRequestsPerWindow", value = tostring(local.auth_per_copy) },
            ]
          }])
        }

        resource "aws_ecs_task_definition" "worker" {
          requires_compatibilities = ["FARGATE"]
        }

        resource "aws_ecs_task_definition" "web" {
          requires_compatibilities = ["FARGATE"]
          container_definitions    = jsonencode([{ environment = [{ name = "WW_TLS_MODE", value = "edge" }] }])
        }

        resource "aws_ecs_task_definition" "tools" {
          requires_compatibilities = ["FARGATE"]
        }

        resource "aws_ecs_service" "worker" {
          desired_count = 1
        }
        """);

    private static List<string> PlantedEcsProblems(string ecs) => EcsProblems(ecs, ecs, ecs);

    [Fact] // A6 planted controls
    public void A6_Control_GivenPlantedEcs_WhenChecked_ThenScannersFire()
    {
        Assert.Empty(PlantedEcsProblems(PlantedEcs));
        Assert.Equal("/data/keys", EnvExpr(PlantedEcs, "WW_DataProtection__KeyPath"));
        Assert.Equal("var.vpc_cidr", EnvExpr(PlantedEcs, "WW_Web__TrustedProxies"));
        Assert.Equal("edge", EnvExpr("environment = { WW_TLS_MODE = \"edge\" }", "WW_TLS_MODE"));
        Assert.Contains(PlantedEcsProblems(PlantedEcs.Replace("value = \"S3\"", "value = \"Local\"", StringComparison.Ordinal)), p => p.Contains("S3", StringComparison.Ordinal));
        Assert.Contains(PlantedEcsProblems(PlantedEcs.Replace("environment = [\n", "environment = [\n      { name = \"WW_Db__AppPassword\", value = var.app_pw },\n", StringComparison.Ordinal)), p => p.Contains("WW_Db__AppPassword", StringComparison.Ordinal) && p.StartsWith("environment", StringComparison.Ordinal));
        Assert.Contains(PlantedEcsProblems(PlantedEcs.Replace("transit_encryption = \"ENABLED\"", "transit_encryption = \"DISABLED\"", StringComparison.Ordinal)), p => p.Contains("transit_encryption", StringComparison.Ordinal));
        Assert.Contains(PlantedEcsProblems(PlantedEcs.Replace("desired_count = 1", "desired_count = 2", StringComparison.Ordinal)), p => p.Contains("desired_count", StringComparison.Ordinal));
        Assert.Contains(PlantedEcsProblems(PlantedEcs.Replace(" / var.api_max_count", string.Empty, StringComparison.Ordinal)), p => p.Contains("api_max_count", StringComparison.Ordinal));
        Assert.Contains(PlantedEcsProblems(PlantedEcs.Replace("unset WW_SECRET_APP; ", string.Empty, StringComparison.Ordinal)), p => p.Contains("unsets", StringComparison.Ordinal));
        Assert.Contains(PlantedEcsProblems(PlantedEcs.Replace("umask 0277; ", string.Empty, StringComparison.Ordinal)), p => p.Contains("0400", StringComparison.Ordinal));
        Assert.Contains(PlantedEcsProblems(PlantedEcs.Replace("containerPath = \"/data/keys\"", "containerPath = \"/mnt/other\"", StringComparison.Ordinal)), p => p.Contains("not under a mounted volume", StringComparison.Ordinal));
        Assert.Contains(PlantedEcsProblems(PlantedEcs.Replace("value = \"edge\"", "value = \"internal\"", StringComparison.Ordinal)), p => p.Contains("WW_TLS_MODE", StringComparison.Ordinal));
        Assert.Contains(PlantedEcsProblems(PlantedEcs.Replace("value = var.vpc_cidr", "value = \"0.0.0.0/0\"", StringComparison.Ordinal)), p => p.Contains("TrustedProxies", StringComparison.Ordinal));
        Assert.Contains(PlantedEcsProblems(PlantedEcs.Replace("\"/run/ww/app-password\" }", "\"/tmp/app-password\" }", StringComparison.Ordinal)), p => p.Contains("WW_Db__AppPasswordFile", StringComparison.Ordinal));
        Assert.Contains(PlantedEcsProblems(PlantedEcs.Replace("resource \"aws_ecs_task_definition\" \"tools\"", "resource \"aws_ecs_task_definition\" \"jobs\"", StringComparison.Ordinal)), p => p.Contains("tools", StringComparison.Ordinal));
        Assert.Contains(PlantedEcsProblems(PlantedEcs.Replace("requires_compatibilities = [\"FARGATE\"]\n}\n\nresource \"aws_ecs_task_definition\" \"web\"", "requires_compatibilities = [\"EC2\"]\n}\n\nresource \"aws_ecs_task_definition\" \"web\"", StringComparison.Ordinal)), p => p.Contains("FARGATE", StringComparison.Ordinal));
        Assert.Contains(PlantedEcsProblems(PlantedEcs.Replace("? \"VerifyFull\" : \"Prefer\"", "? \"Require\" : \"Prefer\"", StringComparison.Ordinal)), p => p.Contains("VerifyFull", StringComparison.Ordinal));
    }

    // ============================================================================ A7 alb.tf / acm.tf

    internal static readonly Regex TlsPolicy = new(@"^ELBSecurityPolicy-(TLS13-|TLS-1-2-)[A-Za-z0-9-]+$", RegexOptions.Compiled);

    internal static List<string> AlbProblems(string alb, string acm, string variables)
    {
        var problems = new List<string>();
        var lbs = Resources(alb, "aws_lb");
        if (lbs.Count == 0) problems.Add("no aws_lb");
        foreach (var lb in lbs.Where(lb => !HasAttr(lb.Body, "drop_invalid_header_fields", "true"))) problems.Add($"aws_lb.{Label(lb)}: drop_invalid_header_fields = true");

        var listeners = Resources(alb, "aws_lb_listener");
        var http = listeners.Where(l => Regex.IsMatch(l.Body, @"(?m)^\s*protocol\s*=\s*""HTTP""")).ToList();
        var https = listeners.Where(l => !http.Contains(l) && Regex.IsMatch(l.Body, @"(?m)^\s*protocol\s*=\s*""HTTPS""")).ToList();
        if (https.Count == 0) problems.Add("no HTTPS listener");
        foreach (var l in https)
        {
            if (!Regex.IsMatch(l.Body, @"(?m)^\s*certificate_arn\s*=\s*aws_acm_certificate")) problems.Add($"aws_lb_listener.{Label(l)}: certificate_arn from the ACM certificate");
            var p = Regex.Match(l.Body, @"(?m)^\s*ssl_policy\s*=\s*(?:""([^""]+)""|var\.(\w+))");
            var policy = !p.Success ? null : p.Groups[1].Success ? p.Groups[1].Value : VariableDefault(variables, p.Groups[2].Value);
            if (policy is null || !TlsPolicy.IsMatch(policy)) problems.Add($"aws_lb_listener.{Label(l)}: ssl_policy TLS 1.2+ (ELBSecurityPolicy-TLS13-* or -TLS-1-2-*; found {policy ?? "none"})");
        }

        if (http.Count == 0) problems.Add("no HTTP listener redirecting to HTTPS");
        foreach (var l in http.Where(l => !HasAttr(l.Body, "type", "\"redirect\"") || !HasAttr(l.Body, "status_code", "\"HTTP_301\"") || !HasAttr(l.Body, "protocol", "\"HTTPS\"")))
        {
            problems.Add($"aws_lb_listener.{Label(l)}: redirect to HTTPS with HTTP_301");
        }

        if (!Resources(alb, "aws_lb_listener_rule").Any(r => r.Body.Contains("\"/api/*\"", StringComparison.Ordinal) && Regex.IsMatch(r.Body, @"aws_lb_target_group\.\w*api\w*")))
        {
            problems.Add("no listener rule sending /api/* to the api target group");
        }

        var tgs = Resources(alb, "aws_lb_target_group");
        if (!tgs.Any(t => Label(t).Contains("api", StringComparison.OrdinalIgnoreCase))) problems.Add("no api target group");
        foreach (var t in tgs.Where(t => !t.Body.Contains("health_check", StringComparison.Ordinal) || !HasAttr(t.Body, "path", "\"/healthz\""))) problems.Add($"aws_lb_target_group.{Label(t)}: health_check path = \"/healthz\"");

        if (Resources(acm, "aws_acm_certificate").Count == 0) problems.Add("no aws_acm_certificate in acm.tf");
        return problems;
    }

    [Fact] // A7: HTTPS with ACM and a TLS 1.2+ policy, HTTP 301 to HTTPS, /api/* rule, /healthz checks, invalid headers dropped
    public void A7_GivenAlbAndAcm_WhenRead_ThenTlsRedirectApiRuleAndHealthChecks()
    {
        var problems = AlbProblems(Kit("alb.tf"), Kit("acm.tf"), KitOrEmpty("variables.tf"));
        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    internal static readonly string PlantedAlb = N("""
        resource "aws_lb" "main" {
          load_balancer_type         = "application"
          drop_invalid_header_fields = true
        }

        resource "aws_lb_target_group" "api" {
          port = 5400
          health_check {
            path = "/healthz"
          }
        }

        resource "aws_lb_target_group" "web" {
          port = 8081
          health_check {
            path = "/healthz"
          }
        }

        resource "aws_lb_listener" "https" {
          port            = 443
          protocol        = "HTTPS"
          ssl_policy      = "ELBSecurityPolicy-TLS13-1-2-2021-06"
          certificate_arn = aws_acm_certificate_validation.main.certificate_arn
          default_action {
            type             = "forward"
            target_group_arn = aws_lb_target_group.web.arn
          }
        }

        resource "aws_lb_listener" "http" {
          port     = 80
          protocol = "HTTP"
          default_action {
            type = "redirect"
            redirect {
              port        = "443"
              protocol    = "HTTPS"
              status_code = "HTTP_301"
            }
          }
        }

        resource "aws_lb_listener_rule" "api" {
          listener_arn = aws_lb_listener.https.arn
          action {
            type             = "forward"
            target_group_arn = aws_lb_target_group.api.arn
          }
          condition {
            path_pattern {
              values = ["/api/*"]
            }
          }
        }
        """);

    [Fact] // A7 planted controls
    public void A7_Control_GivenPlantedAlb_WhenChecked_ThenScannersFire()
    {
        const string acm = "resource \"aws_acm_certificate\" \"main\" {\n  domain_name = var.public_hostname\n}\n";
        Assert.Empty(AlbProblems(PlantedAlb, acm, string.Empty));
        Assert.Contains(AlbProblems(PlantedAlb, string.Empty, string.Empty), p => p.Contains("aws_acm_certificate", StringComparison.Ordinal));
        Assert.Contains(AlbProblems(PlantedAlb.Replace("ELBSecurityPolicy-TLS13-1-2-2021-06", "ELBSecurityPolicy-2016-08", StringComparison.Ordinal), acm, string.Empty), p => p.Contains("ssl_policy", StringComparison.Ordinal));
        var viaVar = PlantedAlb.Replace("\"ELBSecurityPolicy-TLS13-1-2-2021-06\"", "var.alb_ssl_policy", StringComparison.Ordinal);
        Assert.Empty(AlbProblems(viaVar, acm, "variable \"alb_ssl_policy\" {\n  default = \"ELBSecurityPolicy-TLS-1-2-2017-01\"\n}\n"));
        Assert.Contains(AlbProblems(viaVar, acm, "variable \"alb_ssl_policy\" {\n  default = \"ELBSecurityPolicy-2016-08\"\n}\n"), p => p.Contains("ssl_policy", StringComparison.Ordinal));
        Assert.Contains(AlbProblems(PlantedAlb.Replace("HTTP_301", "HTTP_302", StringComparison.Ordinal), acm, string.Empty), p => p.Contains("HTTP_301", StringComparison.Ordinal));
        Assert.Contains(AlbProblems(PlantedAlb.Replace("drop_invalid_header_fields = true", "drop_invalid_header_fields = false", StringComparison.Ordinal), acm, string.Empty), p => p.Contains("drop_invalid_header_fields", StringComparison.Ordinal));
        Assert.Contains(AlbProblems(PlantedAlb.Replace("port = 8081\n  health_check {\n    path = \"/healthz\"", "port = 8081\n  health_check {\n    path = \"/\"", StringComparison.Ordinal), acm, string.Empty), p => p.Contains("aws_lb_target_group.web", StringComparison.Ordinal));
        Assert.Contains(AlbProblems(PlantedAlb.Replace("\"/api/*\"", "\"/v1/*\"", StringComparison.Ordinal), acm, string.Empty), p => p.Contains("/api/*", StringComparison.Ordinal));
        Assert.Contains(AlbProblems(PlantedAlb.Replace("aws_acm_certificate_validation.main.certificate_arn", "var.certificate_arn", StringComparison.Ordinal), acm, string.Empty), p => p.Contains("certificate_arn", StringComparison.Ordinal));
    }

    // ============================================================================ A8 ecr.tf, no latest tag

    internal static List<string> EcrProblems(string ecr)
    {
        var repos = Resources(ecr, "aws_ecr_repository");
        if (repos.Count == 0) return ["no aws_ecr_repository"];
        var problems = new List<string>();
        foreach (var r in repos)
        {
            if (!HasAttr(r.Body, "image_tag_mutability", "\"IMMUTABLE\"")) problems.Add($"aws_ecr_repository.{Label(r)}: image_tag_mutability = \"IMMUTABLE\"");
            if (!HasAttr(r.Body, "scan_on_push", "true")) problems.Add($"aws_ecr_repository.{Label(r)}: scan_on_push = true");
        }

        return problems;
    }

    /// <summary>A 'latest' image tag in any form: repo:latest (also after an interpolation) or a quoted "latest" value.</summary>
    internal static List<string> LatestTags(string text) =>
        [.. Run18RoundR3KitTests.LatestTags(text), .. Regex.Matches(text, @"(?<![\w./-]):latest\b|[""']latest[""']", RegexOptions.IgnoreCase).Select(m => m.Value)];

    [Fact] // A8: every ECR repository is IMMUTABLE with scan on push
    public void A8_GivenEcrTf_WhenRead_ThenImmutableAndScanOnPush()
    {
        var problems = EcrProblems(Kit("ecr.tf"));
        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    [Fact] // A8: no 'latest' image tag anywhere under deploy/aws
    public void A8_GivenAwsKit_WhenScanned_ThenNoLatestTag()
    {
        Assert.True(Directory.Exists(Aws), "deploy/aws exists (Run 18 R4 AWS kit not written yet?)");
        var hits = Directory.EnumerateFiles(Aws, "*", SearchOption.AllDirectories)
            .SelectMany(f => LatestTags(File.ReadAllText(f)).Select(t => $"{Path.GetRelativePath(RepoRoot, f)}: {t}")).ToList();
        Assert.True(hits.Count == 0, "'latest' tags: " + string.Join("; ", hits));
    }

    [Fact] // A8 planted controls
    public void A8_Control_GivenPlantedEcrAndTags_WhenChecked_ThenScannersFire()
    {
        const string ecr = "resource \"aws_ecr_repository\" \"api\" {\n  name                 = \"${var.name_prefix}/api\"\n  image_tag_mutability = \"IMMUTABLE\"\n  image_scanning_configuration {\n    scan_on_push = true\n  }\n}\n";
        Assert.Empty(EcrProblems(ecr));
        Assert.Contains(EcrProblems(ecr.Replace("\"IMMUTABLE\"", "\"MUTABLE\"", StringComparison.Ordinal)), p => p.Contains("IMMUTABLE", StringComparison.Ordinal));
        Assert.Contains(EcrProblems(ecr.Replace("scan_on_push = true", "scan_on_push = false", StringComparison.Ordinal)), p => p.Contains("scan_on_push", StringComparison.Ordinal));
        Assert.NotEmpty(EcrProblems(string.Empty));
        Assert.NotEmpty(LatestTags("image = \"${aws_ecr_repository.api.repository_url}:latest\""));
        Assert.NotEmpty(LatestTags("variable \"image_tag\" {\n  default = \"latest\"\n}"));
        Assert.NotEmpty(LatestTags("docker push fake/ww-api:latest"));
        Assert.Empty(LatestTags("image = \"${aws_ecr_repository.api.repository_url}:${var.image_tag}\"\n# use the most recent release tag"));
    }

    // ============================================================================ A9 secrets scan

    /// <summary>The R3 rules (key strings, PEM blocks, AKIA ids, password literals, GUIDs) plus AWS secret access keys, ASIA ids and any
    /// 12-digit account id other than 000000000000.</summary>
    internal static List<string> AwsSecretFindings(string text)
    {
        var findings = Run18RoundR3KitTests.SecretFindings(text);
        findings.AddRange(Regex.Matches(text, @"\bASIA[0-9A-Z]{16}\b").Select(m => "AWS temporary key id ASIA..."));
        foreach (Match m in Regex.Matches(text, @"(?i)aws_secret_access_key[""']?\s*[:=]\s*[""']?([A-Za-z0-9/+=]{16,})"))
        {
            if (!m.Groups[1].Value.Contains("fake", StringComparison.OrdinalIgnoreCase)) findings.Add("aws_secret_access_key value");
        }

        findings.AddRange(AccountId.Matches(text).Where(m => m.Value != "000000000000").Select(m => $"account id {m.Value[..2]}..."));
        return findings;
    }

    [Fact] // A9: no secret, key or real account id anywhere in deploy/aws or docs/install/aws.md
    public void A9_GivenAwsKitAndGuide_WhenScanned_ThenNoSecretsOrRealIdentifiers()
    {
        Assert.True(Directory.Exists(Aws), "deploy/aws exists (Run 18 R4 AWS kit not written yet?)");
        var guide = Path.Combine(RepoRoot, "docs", "install", "aws.md");
        Assert.True(File.Exists(guide), "docs/install/aws.md exists");
        var files = Directory.EnumerateFiles(Aws, "*", SearchOption.AllDirectories).Append(guide).ToList();
        var hits = files.SelectMany(f => AwsSecretFindings(File.ReadAllText(f)).Select(h => $"{Path.GetRelativePath(RepoRoot, f)}: {h}")).ToList();
        Assert.True(hits.Count == 0, string.Join("\n", hits));
    }

    [Fact] // A9 planted controls (planted values are built at run time so this file itself stays clean)
    public void A9_Control_GivenPlantedSecrets_WhenScanned_ThenEachIsFound()
    {
        Assert.NotEmpty(AwsSecretFindings("aws_access_key_id = AK" + "IA" + "ABCDEFGHIJKLMNOP"));
        Assert.NotEmpty(AwsSecretFindings("token AS" + "IA" + "ABCDEFGHIJKLMNOP"));
        Assert.NotEmpty(AwsSecretFindings("aws_secret_access_key = " + "Zx9Qw8Er7Ty6" + "Ui5Op4As3Df2Gh1Jk0Lz"));
        Assert.NotEmpty(AwsSecretFindings("-----" + "BEGIN RSA PRIVATE KEY-----"));
        Assert.NotEmpty(AwsSecretFindings("secret_string = \"Tr0ub4dor" + "Horse9\""));
        Assert.NotEmpty(AwsSecretFindings("password = \"Hunter2" + "Hunter2\""));
        Assert.NotEmpty(AwsSecretFindings("role_arn = \"arn:aws:iam::" + "1234" + "56789012:role/x\""));
        // clean shapes: secret names, generated values, FAKE markers, the zero account id, ARNs of secrets
        Assert.Empty(AwsSecretFindings("name = \"${var.name_prefix}-ww-app-password\"\nsecret_name = \"ww-owner-password\"\nPLAN: put ww-app <generated, not shown>"));
        Assert.Empty(AwsSecretFindings("aws_secret_access_key = FAKE-not-a-key-r18\narn:aws:iam::000000000000:role/FAKE\npassword=\"$(openssl rand -base64 24)\""));
        Assert.Empty(AwsSecretFindings("valueFrom = aws_secretsmanager_secret.app.arn\nmanage_master_user_password = true"));
    }

    // ============================================================================ A10 docs

    internal static List<string> AwsGuideProblems(string md)
    {
        var headings = Regex.Matches(md, @"(?m)^#{1,6}\s+(.+)$").Select(m => m.Groups[1].Value.ToLowerInvariant()).ToList();
        var problems = Run18RoundR3KitTests.GuideSections.Where(s => !headings.Any(h => h.Contains(s, StringComparison.Ordinal))).Select(s => "no section heading: " + s).ToList();
        var prose = Run18RoundR3KitTests.WithoutCode(md);
        problems.AddRange(Regex.Matches(prose, @"[$€£]\s?\d|\b(USD|EUR|GBP)\s?\d", RegexOptions.IgnoreCase).Select(m => "currency amount: " + m.Value));
        if (!md.Contains("documentation read on 2026-12-08, not verified by deployment", StringComparison.Ordinal)) problems.Add("no statement \"documentation read on 2026-12-08, not verified by deployment\"");
        if (!md.Contains("18.6", StringComparison.Ordinal)) problems.Add("PostgreSQL 18.6 not named");
        if (!Regex.IsMatch(md, @"postgres_mode[^\n]{0,40}\bec2\b")) problems.Add("the fallback flag postgres_mode ec2 is not named");
        return problems;
    }

    [Fact] // A10: docs/install/aws.md has the azure.md sections, no invented prices, the E1d statement and the fallback flag
    public void A10_GivenAwsGuide_WhenRead_ThenSectionsNoPricesAndPostgresStatement()
    {
        var problems = AwsGuideProblems(ReadOrFail(Path.Combine(RepoRoot, "docs", "install", "aws.md")));
        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    internal static List<string> AwsVerificationProblems(string md)
    {
        var m = Regex.Match(md, @"(?ms)^(#{1,6})\s+[^\n]*\baws\b[^\n]*\n(.*?)(?=^\1\s|\z)", RegexOptions.IgnoreCase);
        if (!m.Success) return ["no AWS section heading"];
        var section = m.Groups[2].Value;
        var problems = new List<string>();
        foreach (var (what, pattern) in new[] { ("terraform validate", @"terraform\s+validate"), ("terraform fmt -check", @"terraform\s+fmt\s+-check"), ("tflint", "tflint"), ("dry run", @"dry[- ]run|-WhatIf") })
        {
            if (!Regex.IsMatch(section, pattern, RegexOptions.IgnoreCase)) problems.Add("the AWS section does not list " + what);
        }

        if (!Regex.IsMatch(section, "not provable without a live account", RegexOptions.IgnoreCase)) problems.Add("the AWS section has no \"Not provable without a live account\" list");
        return problems;
    }

    [Fact] // A10: docs/install/kit-verification.md has an AWS section with the commands and its own not-provable list
    public void A10_GivenKitVerification_WhenRead_ThenAwsSectionCommandsAndNotProvableList()
    {
        var problems = AwsVerificationProblems(ReadOrFail(Path.Combine(RepoRoot, "docs", "install", "kit-verification.md")));
        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    [Fact] // A10 planted controls
    public void A10_Control_GivenPlantedDocs_WhenChecked_ThenProblems()
    {
        const string guide = "# AWS\n## Prerequisites\n## Install\n## First administrator\n## Backup and restore\n## Upgrade and rollback\n## Troubleshooting\n## Cost drivers\nSee the AWS pricing calculator.\n`$1` in code is fine.\nPostgreSQL 18.6: documentation read on 2026-12-08, not verified by deployment. Fallback: set postgres_mode to ec2.\n";
        Assert.Empty(AwsGuideProblems(guide));
        Assert.Contains(AwsGuideProblems(guide + "About $40 a month.\n"), p => p.StartsWith("currency", StringComparison.Ordinal));
        Assert.Contains(AwsGuideProblems(guide + "About USD 40.\n"), p => p.StartsWith("currency", StringComparison.Ordinal));
        Assert.Contains(AwsGuideProblems(guide.Replace("## Backup and restore\n", string.Empty, StringComparison.Ordinal)), p => p.Contains("backup and restore", StringComparison.Ordinal));
        Assert.Contains(AwsGuideProblems(guide.Replace("postgres_mode to ec2", "postgresMode to vm", StringComparison.Ordinal)), p => p.Contains("postgres_mode", StringComparison.Ordinal));
        Assert.Contains(AwsGuideProblems(guide.Replace("documentation read on 2026-12-08", "documentation read", StringComparison.Ordinal)), p => p.Contains("documentation read", StringComparison.Ordinal));

        const string kv = "# Kit verification\n## Azure kit\nbicep build\n### Azure: not provable without a live account\n- deploy\n## AWS kit (`deploy/aws`)\nterraform validate -backend=false; terraform fmt -check -recursive; tflint; install.ps1 -WhatIf dry run\n### AWS: not provable without a live account\n- apply\n## Next\n";
        Assert.Empty(AwsVerificationProblems(kv));
        Assert.Contains(AwsVerificationProblems(kv.Replace("tflint; ", string.Empty, StringComparison.Ordinal)), p => p.Contains("tflint", StringComparison.Ordinal));
        Assert.Contains(AwsVerificationProblems(kv.Replace("terraform fmt -check -recursive; ", string.Empty, StringComparison.Ordinal)), p => p.Contains("fmt", StringComparison.Ordinal));
        Assert.Contains(AwsVerificationProblems(kv.Replace("### AWS: not provable without a live account\n", "### AWS notes\n", StringComparison.Ordinal)), p => p.Contains("not provable", StringComparison.OrdinalIgnoreCase));
        Assert.NotEmpty(AwsVerificationProblems(kv.Replace("## AWS kit (`deploy/aws`)", "## Cloud kit", StringComparison.Ordinal)));
        Assert.NotEmpty(AwsVerificationProblems("# Kit verification\n## AWS kit (`deploy/aws`)\n(Run 18 R4.)\n"));
    }
}
