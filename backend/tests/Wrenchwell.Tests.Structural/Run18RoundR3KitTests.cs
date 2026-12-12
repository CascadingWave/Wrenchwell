using System.Text.Json;
using System.Text.RegularExpressions;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 18 round R3 (workstream D, the Azure install kit, dry run only; rulings F1953, F1954, F1961, F1963, F1968, F1969, F1970) structural
/// checks, red first (QA). Missing files make a test FAIL with a message naming the file. Every scanner has a planted negative control that
/// runs on inline text (so the controls are green before the kit exists and prove the scanners can fail). No lint tool (bicep, shellcheck,
/// caddy, PSScriptAnalyzer) is needed: those are the Developer's kit-verification evidence.
/// K1. deploy/azure layout: main.bicep, main.parameters.example.json, install.ps1, install.sh, modules/{network, identity, monitoring, registry,
///     keyvault, storage, postgres-flexible, postgres-vm, containerapps, frontdoor}.bicep.
/// K2. main.bicep: every parameter named *password* / *secret* is @secure(); postgresMode @allowed(['flexible','vm']) (E1d fallback flag);
///     postgresVersion allows '18' only; no ':latest' image tag anywhere under deploy/azure; no output named *password* / *secret* /
///     *connectionString*.
/// K3. main.parameters.example.json: ARM parameter-file shape; no parameter named like password / secret / key (keyVault* is a resource name,
///     not a key); every string value FAKE-marked, an RFC 2606 name, a version number or a small allowed enum; no GUID except all-zero.
/// K4. modules/containerapps.bicep: WW_Storage__Provider AzureBlob, WW_Db__SslMode VerifyFull, WW_DataProtection__KeyPath on an Azure Files
///     mount, WW_Db__AppPasswordFile on a secret volume and no password/secret/connection-string VALUE env var, Worker min = max = 1, API
///     min 1 at first install, WW_Web__AuthRequestsPerWindow divided by apiMaxReplicas (F1954).
/// K5. Secrets scan of deploy/azure and docs/install/azure.md: no AccountKey=, no PEM block, no AKIA key id, no password literal, no
///     real-looking GUID.
/// K6. deploy/Caddyfile: WW_TLS_MODE edge keeps the security headers and checks X-Azure-FDID; the files and internal modes unchanged.
/// K7. docs/install/azure.md sections, no currency amounts, the PostgreSQL 18.6 statement and the postgresMode vm fallback;
///     docs/install/kit-verification.md Azure section with the commands and the "Not provable without a live account" list.
/// </summary>
public sealed class Run18RoundR3KitTests
{
    private static string RepoRoot => Path.GetDirectoryName(RepoPaths.Backend)!;

    private static string Azure => Path.Combine(RepoRoot, "deploy", "azure");

    private static string ReadOrFail(string path)
    {
        Assert.True(File.Exists(path), $"{Path.GetRelativePath(RepoRoot, path)} exists (Run 18 R3 Azure kit not written yet?)");
        return File.ReadAllText(path);
    }

    internal static readonly string[] Modules = ["network", "identity", "monitoring", "registry", "keyvault", "storage", "postgres-flexible", "postgres-vm", "containerapps", "frontdoor"];

    // ============================================================================ K1 layout

    [Fact] // K1: the kit's files and the ten modules exist
    public void K1_GivenAzureKit_WhenListed_ThenMainParametersScriptsAndModulesExist()
    {
        var missing = new List<string>();
        foreach (var f in new[] { "main.bicep", "main.parameters.example.json", "install.ps1", "install.sh" })
        {
            if (!File.Exists(Path.Combine(Azure, f))) missing.Add("deploy/azure/" + f);
        }

        foreach (var m in Modules)
        {
            if (!File.Exists(Path.Combine(Azure, "modules", m + ".bicep"))) missing.Add($"deploy/azure/modules/{m}.bicep");
        }

        Assert.True(missing.Count == 0, "missing: " + string.Join(", ", missing));
    }

    // ============================================================================ K2 main.bicep

    internal sealed record BicepParam(string Name, string Type, string Decorators, string? Default);

    private static readonly Regex StatementStart = new(@"^(param|var|resource|module|output|targetScope|type|func|import|metadata|extension)\b|^\}", RegexOptions.Compiled);

    /// <summary>Every top-level `param` with the decorator lines directly above it (multi-line @allowed included).</summary>
    internal static List<BicepParam> Params(string bicep)
    {
        var lines = bicep.Replace("\r", string.Empty).Split('\n');
        var result = new List<BicepParam>();
        for (var i = 0; i < lines.Length; i++)
        {
            var m = Regex.Match(lines[i], @"^param\s+(\w+)\s+([\w.]+)(?:\s*=\s*(.+))?$");
            if (!m.Success) continue;
            var deco = new List<string>();
            for (var j = i - 1; j >= 0; j--)
            {
                var l = lines[j];
                if (l.Trim().Length == 0 || StatementStart.IsMatch(l)) break;
                deco.Insert(0, l);
            }

            result.Add(new BicepParam(m.Groups[1].Value, m.Groups[2].Value, string.Join("\n", deco), m.Groups[3].Success ? m.Groups[3].Value.Trim() : null));
        }

        return result;
    }

    internal static bool IsSecretName(string name) => Regex.IsMatch(name, "password|secret", RegexOptions.IgnoreCase);

    internal static bool HasSecure(string decorators) => Regex.IsMatch(decorators, @"@(sys\.)?secure\(\)");

    /// <summary>Values listed in the parameter's @allowed([...]) decorator (quoted strings or bare numbers); null when there is none.</summary>
    internal static List<string>? Allowed(string decorators)
    {
        var m = Regex.Match(decorators, @"@(sys\.)?allowed\(\s*\[(.*?)\]\s*\)", RegexOptions.Singleline);
        if (!m.Success) return null;
        var body = Regex.Replace(m.Groups[2].Value, @"//[^\n]*", string.Empty);
        return [.. Regex.Matches(body, @"'([^']*)'|(?<![\w.])(\d+)(?![\w.])").Select(x => x.Groups[1].Success ? x.Groups[1].Value : x.Groups[2].Value)];
    }

    internal static List<string> UnsecuredSecretParams(string bicep) =>
        [.. Params(bicep).Where(p => IsSecretName(p.Name) && !HasSecure(p.Decorators)).Select(p => p.Name)];

    internal static List<string> SecretOutputs(string bicep) =>
        [.. Regex.Matches(bicep, @"(?m)^output\s+(\w+)\s").Select(m => m.Groups[1].Value).Where(n => Regex.IsMatch(n, "password|secret|connectionstring", RegexOptions.IgnoreCase))];

    internal static List<string> LatestTags(string text) =>
        [.. Regex.Matches(text, @"[\w./-]+:latest\b", RegexOptions.IgnoreCase).Select(m => m.Value)];

    [Fact] // K2: every password/secret parameter of main.bicep is @secure()
    public void K2_GivenMainBicep_WhenParamsRead_ThenEverySecretParamIsSecure()
    {
        var bicep = ReadOrFail(Path.Combine(Azure, "main.bicep"));
        Assert.NotEmpty(Params(bicep));
        var bad = UnsecuredSecretParams(bicep);
        Assert.True(bad.Count == 0, "parameters named like a password/secret without @secure(): " + string.Join(", ", bad));
    }

    [Fact] // K2: postgresMode is the E1d fallback flag, allowed 'flexible' and 'vm' only; postgresVersion allows '18' only
    public void K2_GivenMainBicep_WhenParamsRead_ThenPostgresModeFlagAndVersion18()
    {
        var ps = Params(ReadOrFail(Path.Combine(Azure, "main.bicep")));
        var mode = ps.SingleOrDefault(p => p.Name == "postgresMode");
        Assert.True(mode is not null, "main.bicep declares param postgresMode (the PostgreSQL-in-container fallback flag)");
        var modes = Allowed(mode!.Decorators);
        Assert.True(modes is not null && modes.Order().SequenceEqual(["flexible", "vm"]), $"postgresMode is @allowed(['flexible','vm']) (found: {(modes is null ? "no @allowed" : string.Join(",", modes))})");

        var ver = ps.SingleOrDefault(p => p.Name == "postgresVersion");
        Assert.True(ver is not null, "main.bicep declares param postgresVersion");
        var versions = Allowed(ver!.Decorators);
        Assert.True(versions is not null && versions.SequenceEqual(["18"]), $"postgresVersion is @allowed(['18']) only (found: {(versions is null ? "no @allowed" : string.Join(",", versions))})");
        if (ver.Default is { } d) Assert.True(d.Trim('\'') == "18", $"postgresVersion default is '18' (found {d})");
    }

    [Fact] // K2: no ':latest' image tag anywhere under deploy/azure
    public void K2_GivenAzureKit_WhenScanned_ThenNoLatestTag()
    {
        Assert.True(Directory.Exists(Azure), "deploy/azure exists");
        var hits = Directory.EnumerateFiles(Azure, "*", SearchOption.AllDirectories)
            .SelectMany(f => LatestTags(File.ReadAllText(f)).Select(t => $"{Path.GetRelativePath(RepoRoot, f)}: {t}")).ToList();
        Assert.True(hits.Count == 0, "':latest' tags: " + string.Join("; ", hits));
    }

    [Fact] // K2: main.bicep has no output named like a password, secret or connection string
    public void K2_GivenMainBicep_WhenOutputsRead_ThenNoSecretOutput()
    {
        var bad = SecretOutputs(ReadOrFail(Path.Combine(Azure, "main.bicep")));
        Assert.True(bad.Count == 0, "secret-named outputs: " + string.Join(", ", bad));
    }

    [Fact] // K2 planted controls: an unsecured password param, a secured one, @allowed lists, a :latest tag and a secret output are all seen
    public void K2_Control_GivenPlantedBicep_WhenScanned_ThenEachScannerFires()
    {
        const string planted = """
            targetScope = 'resourceGroup'

            @description('the admin password')
            param postgresAdminPassword string

            @secure()
            param appSecret string
            @allowed([
              'flexible'
              'vm'
            ])
            param postgresMode string = 'flexible'
            @allowed(['17', '18'])
            param postgresVersion string = '18'
            param apiImage string = 'ghcr.io/fake/wrenchwell-api:latest'
            output dbConnectionString string = 'x'
            output vaultName string = 'y'
            """;
        Assert.Equal(["postgresAdminPassword"], UnsecuredSecretParams(planted));
        var ps = Params(planted);
        Assert.Equal(["flexible", "vm"], Allowed(ps.Single(p => p.Name == "postgresMode").Decorators));
        Assert.Equal(["17", "18"], Allowed(ps.Single(p => p.Name == "postgresVersion").Decorators));
        Assert.Null(Allowed(ps.Single(p => p.Name == "apiImage").Decorators));
        Assert.Single(LatestTags(planted));
        Assert.Equal(["dbConnectionString"], SecretOutputs(planted));
        Assert.Empty(LatestTags("image: 'ghcr.io/fake/wrenchwell-api:1.0.0'"));
    }

    // ============================================================================ K3 main.parameters.example.json

    internal static readonly HashSet<string> AllowedEnums = new(StringComparer.OrdinalIgnoreCase)
    {
        "flexible", "vm", "true", "false",
        // Azure region names (public, not identifiers)
        "eastus", "eastus2", "westus", "westus2", "westus3", "centralus", "northcentralus", "southcentralus", "westcentralus", "canadacentral",
        "canadaeast", "brazilsouth", "northeurope", "westeurope", "uksouth", "ukwest", "francecentral", "germanywestcentral", "swedencentral",
        "switzerlandnorth", "norwayeast", "australiaeast", "australiasoutheast", "japaneast", "japanwest", "koreacentral", "southeastasia",
        "eastasia", "centralindia", "southafricanorth", "uaenorth",
        // service tiers (public SKU names, not identifiers)
        "Burstable", "GeneralPurpose", "MemoryOptimized", "Basic", "Standard", "Premium", "Consumption",
    };

    /// <summary>Parameter names that are, or look like, a secret: camel-case words password/secret/key (keyVault... is a vault name).</summary>
    internal static bool IsSecretLikeParamName(string name)
    {
        if (Regex.IsMatch(name, "password|secret|passwd|pwd|token|credential|connectionstring", RegexOptions.IgnoreCase)) return true;
        var words = Regex.Matches(name, @"[A-Z]?[a-z0-9]+|[A-Z]+(?![a-z])").Select(m => m.Value.ToLowerInvariant()).ToList();
        for (var i = 0; i < words.Count; i++)
        {
            if (words[i] is "key" or "keys" && !(i + 1 < words.Count && words[i + 1] == "vault")) return true;
            if (words[i].EndsWith("key", StringComparison.Ordinal) && words[i] != "key" && words[i] is not "monkey" and not "turkey") return true; // apikey, accesskey
        }

        return false;
    }

    internal static bool IsAcceptableExampleString(string v)
    {
        if (v.Length == 0) return true;
        if (v.Contains("fake", StringComparison.OrdinalIgnoreCase)) return true;
        if (AllowedEnums.Contains(v)) return true;
        if (v == "00000000-0000-0000-0000-000000000000") return true; // the one GUID the example may carry
        if (Regex.IsMatch(v, @"^\d+(\.\d+){0,3}$")) return true; // a version number ('18', '1.0.0')
        if (Regex.IsMatch(v, @"^Standard_[A-Za-z0-9_]+$|^(Premium|Standard)_(LRS|ZRS|GRS|RAGRS)$")) return true; // VM / storage SKU names
        // RFC 2606 names: example.com/.org/.net and *.test, *.example, *.invalid (host names, e-mail addresses, URLs)
        return Regex.IsMatch(v, @"^(https?://)?([A-Za-z0-9._%+-]+@)?([A-Za-z0-9-]+\.)*(example\.(com|org|net)|[A-Za-z0-9-]+\.(test|example|invalid))(:\d+)?(/\S*)?$", RegexOptions.IgnoreCase)
            || Regex.IsMatch(v, @"^(example\.(com|org|net))$", RegexOptions.IgnoreCase);
    }

    internal static IEnumerable<string> StringValues(JsonElement e)
    {
        switch (e.ValueKind)
        {
            case JsonValueKind.String:
                yield return e.GetString()!;
                break;
            case JsonValueKind.Array:
                foreach (var x in e.EnumerateArray().SelectMany(StringValues)) yield return x;
                break;
            case JsonValueKind.Object:
                foreach (var x in e.EnumerateObject().SelectMany(p => StringValues(p.Value))) yield return x;
                break;
        }
    }

    internal static readonly Regex GuidPattern = new(@"\b[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\b", RegexOptions.Compiled);

    /// <summary>Every problem of an example parameter file (empty = acceptable).</summary>
    internal static List<string> ExampleProblems(string json)
    {
        var problems = new List<string>();
        JsonDocument doc;
        try { doc = JsonDocument.Parse(json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Disallow }); }
        catch (JsonException ex) { return [$"not valid JSON: {ex.Message}"]; }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return ["the root is not an object"];
            if (!root.TryGetProperty("$schema", out var schema) || !(schema.GetString() ?? string.Empty).Contains("deploymentParameters.json", StringComparison.OrdinalIgnoreCase)) problems.Add("$schema is not an ARM deploymentParameters schema");
            if (!root.TryGetProperty("contentVersion", out _)) problems.Add("no contentVersion");
            if (!root.TryGetProperty("parameters", out var ps) || ps.ValueKind != JsonValueKind.Object) return [.. problems, "no parameters object"];
            foreach (var p in ps.EnumerateObject())
            {
                if (IsSecretLikeParamName(p.Name)) problems.Add($"secret-like parameter {p.Name} (secrets are generated by the script, never in a file)");
                if (p.Value.ValueKind != JsonValueKind.Object || !p.Value.TryGetProperty("value", out var value)) { problems.Add($"{p.Name} has no value (Key Vault references are not used in the example)"); continue; }
                foreach (var s in StringValues(value).Where(s => !IsAcceptableExampleString(s))) problems.Add($"{p.Name} = '{s}' is not FAKE-marked, an RFC 2606 name or an allowed value");
            }
        }

        foreach (var g in GuidPattern.Matches(json).Select(m => m.Value).Where(g => g != "00000000-0000-0000-0000-000000000000")) problems.Add($"GUID {g} (only the all-zero GUID is allowed)");
        return problems;
    }

    [Fact] // K3: the example parameter file is ARM-shaped, carries no secret parameter, and every value is FAKE, RFC 2606 or an allowed enum
    public void K3_GivenExampleParameters_WhenParsed_ThenShapeNoSecretsAndFakeValues()
    {
        var problems = ExampleProblems(ReadOrFail(Path.Combine(Azure, "main.parameters.example.json")));
        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    [Fact] // K3 planted controls
    public void K3_Control_GivenPlantedParameterFiles_WhenChecked_ThenProblemsFound()
    {
        const string good = """
            { "$schema": "https://schema.management.azure.com/schemas/2019-04-01/deploymentParameters.json#", "contentVersion": "1.0.0.0",
              "parameters": { "namePrefix": { "value": "wwfake" }, "location": { "value": "eastus" }, "postgresMode": { "value": "flexible" },
                "publicHostname": { "value": "cmms.example.com" }, "adminEmail": { "value": "admin@example.org" }, "keyVaultName": { "value": "kv-fake-r18" },
                "apiMaxReplicas": { "value": 3 }, "subscriptionHint": { "value": "00000000-0000-0000-0000-000000000000" } } }
            """;
        Assert.Empty(ExampleProblems(good));
        Assert.Contains(ExampleProblems(good.Replace("\"namePrefix\"", "\"postgresAdminPassword\"", StringComparison.Ordinal)), p => p.Contains("postgresAdminPassword", StringComparison.Ordinal));
        Assert.Contains(ExampleProblems(good.Replace("\"namePrefix\"", "\"storageAccountKey\"", StringComparison.Ordinal)), p => p.Contains("storageAccountKey", StringComparison.Ordinal));
        Assert.Contains(ExampleProblems(good.Replace("\"namePrefix\"", "\"apiKey\"", StringComparison.Ordinal)), p => p.Contains("apiKey", StringComparison.Ordinal));
        Assert.Contains(ExampleProblems(good.Replace("cmms.example.com", "cmms.contoso.com", StringComparison.Ordinal)), p => p.Contains("contoso", StringComparison.Ordinal));
        Assert.Contains(ExampleProblems(good.Replace("00000000-0000-0000-0000-000000000000", "1b2c3d4e-1111-4222-8333-123456789abc", StringComparison.Ordinal)), p => p.StartsWith("GUID", StringComparison.Ordinal));
        Assert.NotEmpty(ExampleProblems("{ not json"));
        Assert.NotEmpty(ExampleProblems("""{ "parameters": {} }"""));
    }

    // ============================================================================ K4 containerapps.bicep

    /// <summary>Top-level blocks of a Bicep file: (header line, text) for each resource/module/var/param/output statement.</summary>
    internal static List<(string Header, string Body)> Blocks(string bicep)
    {
        var lines = bicep.Replace("\r", string.Empty).Split('\n');
        var blocks = new List<(string, string)>();
        var start = -1;
        for (var i = 0; i <= lines.Length; i++)
        {
            if (i == lines.Length || Regex.IsMatch(lines[i], @"^(resource|module|var|param|output|type|func)\b"))
            {
                if (start >= 0) blocks.Add((lines[start], string.Join("\n", lines[start..i])));
                start = i;
            }
        }

        return blocks;
    }

    /// <summary>The literal value of an env entry `{ name: 'X' ... value: '...' }` (within 200 characters), or null.</summary>
    internal static string? EnvValue(string text, string name)
    {
        var m = Regex.Match(text, $@"name:\s*'{Regex.Escape(name)}'[\s,]*value:\s*'([^']*)'");
        return m.Success ? m.Groups[1].Value : null;
    }

    /// <summary>Env names that would carry a secret VALUE (password, secret, connection string, account key) instead of a *File path.</summary>
    internal static List<string> SecretValueEnvNames(string text) =>
        [.. Regex.Matches(text, @"name:\s*'(WW_[A-Za-z0-9_]+)'").Select(m => m.Groups[1].Value).Distinct()
            .Where(n => Regex.IsMatch(n, "password|secret|connectionstring|accountkey|accesskey", RegexOptions.IgnoreCase) && !n.EndsWith("File", StringComparison.Ordinal))];

    internal static bool MinReplicasIsOne(string block, string module, string main, string example, out string found)
    {
        var m = Regex.Match(block, @"minReplicas:\s*([\w.]+)");
        found = m.Success ? m.Groups[1].Value : "(none)";
        if (!m.Success) return false;
        var v = m.Groups[1].Value;
        if (v == "1") return true;
        var id = v.Split('.').Last();
        return Regex.IsMatch(module + "\n" + main, $@"(?m)^param\s+{Regex.Escape(id)}\s+int\s*=\s*1\s*$")
            || Regex.IsMatch(example, $@"""{Regex.Escape(id)}""\s*:\s*\{{\s*""value""\s*:\s*1\s*\}}");
    }

    private static string ContainerApps() => ReadOrFail(Path.Combine(Azure, "modules", "containerapps.bicep"));

    [Fact] // K4: AzureBlob storage, VerifyFull database TLS, and the per-copy credential limit divided by the API maximum replicas (F1954)
    public void K4_GivenContainerApps_WhenRead_ThenStorageSslAndPerCopyLimit()
    {
        var ca = ContainerApps();
        Assert.True(Regex.IsMatch(ca, @"'WW_Storage__Provider'[\s\S]{0,120}?'AzureBlob'"), "WW_Storage__Provider is set to AzureBlob");
        Assert.True(Regex.IsMatch(ca, @"'WW_Db__SslMode'[\s\S]{0,200}?'VerifyFull'"), "WW_Db__SslMode is VerifyFull (flexible mode)");
        Assert.True(ca.Contains("'WW_Web__AuthRequestsPerWindow'", StringComparison.Ordinal), "WW_Web__AuthRequestsPerWindow is set");
        Assert.True(Regex.IsMatch(ca, @"/\s*\(?\s*apiMaxReplicas\b"), "the per-copy limit is computed from a total divided by apiMaxReplicas (F1954: ceil(intended / maximum replicas))");
    }

    [Fact] // K4: the key ring is on the Azure Files mount; database password FILE settings point into a secret volume; no secret VALUE env var
    public void K4_GivenContainerApps_WhenRead_ThenKeyRingOnAzureFilesAndPasswordsAsFiles()
    {
        var ca = ContainerApps();
        var mounts = Regex.Matches(ca, @"mountPath:\s*'([^']+)'").Select(m => m.Groups[1].Value.TrimEnd('/')).ToList();
        Assert.True(Regex.IsMatch(ca, @"storageType:\s*'AzureFile'"), "a volume with storageType 'AzureFile' (the shared key ring, F1953)");
        Assert.True(Regex.IsMatch(ca, @"storageType:\s*'Secret'"), "a volume with storageType 'Secret' (Key Vault secrets mounted as files, F1969)");

        var keyPath = EnvValue(ca, "WW_DataProtection__KeyPath");
        Assert.True(keyPath is not null, "WW_DataProtection__KeyPath has a literal value");
        Assert.True(mounts.Any(mp => keyPath!.TrimEnd('/') == mp || keyPath!.StartsWith(mp + "/", StringComparison.Ordinal)), $"WW_DataProtection__KeyPath '{keyPath}' is under a mounted volume ({string.Join(", ", mounts)})");

        var appPw = EnvValue(ca, "WW_Db__AppPasswordFile");
        Assert.True(appPw is not null, "WW_Db__AppPasswordFile has a literal value (a file path)");
        Assert.True(mounts.Any(mp => appPw!.StartsWith(mp + "/", StringComparison.Ordinal)), $"WW_Db__AppPasswordFile '{appPw}' is a file under a mounted volume ({string.Join(", ", mounts)})");

        var bad = SecretValueEnvNames(ca);
        Assert.True(bad.Count == 0, "env vars that would carry a secret value (use a *File setting on the secrets volume): " + string.Join(", ", bad));
    }

    [Fact] // K4: Worker min and max replicas 1; API min replicas 1 at first install (F1953: one copy first, scale out when healthy)
    public void K4_GivenContainerApps_WhenRead_ThenWorkerSingleAndApiStartsWithOne()
    {
        var ca = ContainerApps();
        var main = File.Exists(Path.Combine(Azure, "main.bicep")) ? File.ReadAllText(Path.Combine(Azure, "main.bicep")) : string.Empty;
        var example = File.Exists(Path.Combine(Azure, "main.parameters.example.json")) ? File.ReadAllText(Path.Combine(Azure, "main.parameters.example.json")) : string.Empty;
        var apps = Blocks(ca).Where(b => b.Header.StartsWith("resource", StringComparison.Ordinal) && b.Header.Contains("Microsoft.App/containerApps@", StringComparison.Ordinal)).ToList();
        var worker = apps.Where(b => b.Header.Contains("worker", StringComparison.OrdinalIgnoreCase)).ToList();
        var api = apps.Where(b => Regex.IsMatch(b.Header, @"^resource\s+\w*api\w*\s", RegexOptions.IgnoreCase)).ToList();
        Assert.True(worker.Count == 1, $"one Microsoft.App/containerApps resource named *worker* (found {worker.Count})");
        Assert.True(api.Count == 1, $"one Microsoft.App/containerApps resource named *api* (found {api.Count})");
        Assert.True(Regex.IsMatch(worker[0].Body, @"minReplicas:\s*1\b") && Regex.IsMatch(worker[0].Body, @"maxReplicas:\s*1\b"), "the Worker runs exactly one copy (minReplicas: 1, maxReplicas: 1)");
        Assert.True(MinReplicasIsOne(api[0].Body, ca, main, example, out var found), $"the API minReplicas is 1 at first install (found {found})");
    }

    [Fact] // K4 planted controls
    public void K4_Control_GivenPlantedModule_WhenScanned_ThenScannersFire()
    {
        const string planted = """
            param apiMinReplicas int = 1
            resource apiApp 'Microsoft.App/containerApps@2024-03-01' = {
              properties: { template: {
                scale: { minReplicas: apiMinReplicas, maxReplicas: apiMaxReplicas }
                containers: [ { env: [
                  { name: 'WW_DataProtection__KeyPath', value: '/mnt/keys/ring' }
                  { name: 'WW_Db__AppPasswordFile', value: '/run/secrets/db-app-password' }
                  { name: 'WW_Db__AppPassword', secretRef: 'db-app-password' }
                  { name: 'WW_Web__AuthRequestsPerWindow', value: string((authTotal + apiMaxReplicas - 1) / apiMaxReplicas) }
                ] } ]
              } }
            }
            resource workerApp 'Microsoft.App/containerApps@2024-03-01' = {
              properties: { template: { scale: { minReplicas: 1, maxReplicas: 2 } } }
            }
            """;
        Assert.Equal("/mnt/keys/ring", EnvValue(planted, "WW_DataProtection__KeyPath"));
        Assert.Equal(["WW_Db__AppPassword"], SecretValueEnvNames(planted));
        var apps = Blocks(planted).Where(b => b.Header.StartsWith("resource", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, apps.Count);
        Assert.True(MinReplicasIsOne(apps[0].Body, planted, string.Empty, string.Empty, out _));
        Assert.False(MinReplicasIsOne(apps[0].Body, planted.Replace("int = 1", "int = 2", StringComparison.Ordinal), string.Empty, string.Empty, out _));
        Assert.DoesNotMatch(@"maxReplicas:\s*1\b", apps[1].Body);
    }

    // ============================================================================ K5 secrets scan

    private static readonly Regex RoleWord = new("role", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>Secret-looking content in one text: key strings, PEM blocks, AWS key ids, password literals, real-looking GUIDs.</summary>
    internal static List<string> SecretFindings(string text)
    {
        var findings = new List<string>();
        if (text.Contains("AccountKey=", StringComparison.OrdinalIgnoreCase)) findings.Add("AccountKey=");
        if (text.Contains("-----BEGIN", StringComparison.Ordinal)) findings.Add("-----BEGIN");
        findings.AddRange(Regex.Matches(text, @"\bAKIA[0-9A-Z]{16}\b").Select(m => "AWS key id " + m.Value[..4] + "..."));

        // a placeholder (FAKE, xxxx, ****) or a lowercase-hyphen name ('db-app-password' is a Key Vault secret NAME, not a value)
        static bool Placeholder(string v) => v.Contains("fake", StringComparison.OrdinalIgnoreCase) || Regex.IsMatch(v, @"^[xX*.\-_]+$") || Regex.IsMatch(v, @"^[a-z][a-z-]*$");
        foreach (Match m in Regex.Matches(text, @"(?i)(password|passwd|pwd|secret)([A-Za-z_]*)[""']?\s*[:=]\s*[""']([^""'\s$<{(%]{8,})[""']"))
        {
            // secretName, secretRef, passwordFile, keyVaultSecretUri, ...: a reference to a secret, not a secret
            if (Regex.IsMatch(m.Groups[2].Value, "(name|names|ref|refs|uri|url|file|path|id|volume|mount|kind|type)$", RegexOptions.IgnoreCase)) continue;
            if (!Placeholder(m.Groups[3].Value)) findings.Add($"password literal for {m.Groups[1].Value}{m.Groups[2].Value}");
        }

        foreach (Match m in Regex.Matches(text, @"(?i)\bpassword=([^;\s'""$<{(%]{8,})"))
        {
            if (!Placeholder(m.Groups[1].Value)) findings.Add("Password= literal");
        }

        var lines = text.Replace("\r", string.Empty).Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            foreach (Match g in GuidPattern.Matches(lines[i]))
            {
                if (g.Value == "00000000-0000-0000-0000-000000000000") continue;
                // built-in Azure role definition ids are public constants; they sit on (or just under) a line that says "role"
                var context = string.Join("\n", lines[Math.Max(0, i - 2)..(i + 1)]);
                var isRole = RoleWord.IsMatch(context) && !Regex.IsMatch(lines[i], "subscription|tenant", RegexOptions.IgnoreCase);
                if (!isRole) findings.Add($"GUID on line {i + 1}");
            }
        }

        return findings;
    }

    [Fact] // K5: no secret, key or real-looking identifier anywhere in deploy/azure or docs/install/azure.md
    public void K5_GivenAzureKitAndGuide_WhenScanned_ThenNoSecretsOrRealIdentifiers()
    {
        Assert.True(Directory.Exists(Azure), "deploy/azure exists");
        var guide = Path.Combine(RepoRoot, "docs", "install", "azure.md");
        Assert.True(File.Exists(guide), "docs/install/azure.md exists");
        var files = Directory.EnumerateFiles(Azure, "*", SearchOption.AllDirectories).Append(guide).ToList();
        var hits = files.SelectMany(f => SecretFindings(File.ReadAllText(f)).Select(h => $"{Path.GetRelativePath(RepoRoot, f)}: {h}")).ToList();
        Assert.True(hits.Count == 0, string.Join("\n", hits));
    }

    [Fact] // K5 planted controls (the planted values are FAKE-shaped strings built at run time so this file itself stays clean)
    public void K5_Control_GivenPlantedSecrets_WhenScanned_ThenEachIsFound()
    {
        Assert.NotEmpty(SecretFindings("DefaultEndpointsProtocol=https;Account" + "Key=abc"));
        Assert.NotEmpty(SecretFindings("-----" + "BEGIN PRIVATE KEY-----"));
        Assert.NotEmpty(SecretFindings("aws_access_key_id = AK" + "IA" + "ABCDEFGHIJKLMNOP"));
        Assert.NotEmpty(SecretFindings("administratorLoginPassword: 'Tr0ub4dor" + "Horse9'"));
        Assert.NotEmpty(SecretFindings("Host=db;Username=ww_app;Password=" + "Hunter2Hunter2;"));
        Assert.NotEmpty(SecretFindings("subscriptionId: '1b2c3d4e-1111-4222-8333-123456789abc'"));
        // clean shapes: generated or referenced secrets, FAKE markers, the zero GUID, a built-in role id under a role comment
        Assert.Empty(SecretFindings("$adminPassword = New-RandomPassword\nADMIN_PASSWORD=\"$(openssl rand -base64 24)\"\nPassword=<generated, not shown>"));
        Assert.Empty(SecretFindings("postgresAdminPassword: 'FAKE-not-a-password'\nsubscription: 00000000-0000-0000-0000-000000000000"));
        Assert.Empty(SecretFindings("secrets: [ { secretRef: 'db-app-password', path: 'db-app-password' } ]\nsecretName:'db-owner-password'"));
        Assert.Empty(SecretFindings("// built-in role: AcrPull\nvar acrPullRoleId = '7f951dda-4ed5-4fb5-9e8a-4f2f4c8b2d2d'"));
    }

    // ============================================================================ K6 Caddyfile edge mode

    internal static readonly string[] UnchangedCaddyLines =
    [
        "(tls-files) {",
        "\ttls /certs/{$WW_TLS_CERT_FILE} /certs/{$WW_TLS_KEY_FILE} {",
        "(tls-internal) {",
        "\ttls internal {",
        "(security-headers) {",
        "\t\tStrict-Transport-Security \"max-age=31536000\"",
        "\t\tX-Frame-Options \"DENY\"",
        "https://{$WW_PUBLIC_HOSTNAME}:8443 {",
        "\timport tls-{$WW_TLS_MODE}",
        "\t\treverse_proxy api:5400 {",
        "\tlocal_certs",
        "\tadmin off",
    ];

    internal static List<string> CaddyProblems(string caddy)
    {
        var lines = caddy.Replace("\r", string.Empty).Split('\n');
        var problems = UnchangedCaddyLines.Where(l => !lines.Contains(l)).Select(l => "missing unchanged line: " + l.Trim()).ToList();
        if (!Regex.IsMatch(caddy, @"WW_TLS_MODE[^\n]*\n?[^\n]*edge|edge\s*=", RegexOptions.IgnoreCase)) problems.Add("WW_TLS_MODE edge is not documented");
        if (!caddy.Contains("X-Azure-FDID", StringComparison.Ordinal)) problems.Add("no X-Azure-FDID check");
        if (Regex.Matches(caddy, @"(?m)^\s*import security-headers\s*$").Count < 2) problems.Add("the edge site does not import security-headers (expected the HTTPS site and the edge site)");
        return problems;
    }

    [Fact] // K6: WW_TLS_MODE edge keeps the security headers and checks X-Azure-FDID; the files and internal modes are unchanged (F1968)
    public void K6_GivenCaddyfile_WhenRead_ThenEdgeModeAddedAndOtherModesUnchanged()
    {
        var problems = CaddyProblems(ReadOrFail(Path.Combine(RepoRoot, "deploy", "Caddyfile")));
        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    [Fact] // K6 planted control: a Caddyfile missing an unchanged line, the edge mode and the header check fails
    public void K6_Control_GivenPlantedCaddyfile_WhenChecked_ThenProblems()
    {
        var full = string.Join("\n", UnchangedCaddyLines) + "\n# WW_TLS_MODE  edge = plain HTTP behind Front Door\nhttp://:8081 {\n\timport security-headers\n\t@notfd not header X-Azure-FDID {$WW_FRONTDOOR_ID}\n}\nhttps://x {\n\timport security-headers\n}\n";
        Assert.Empty(CaddyProblems(full));
        Assert.Contains(CaddyProblems(full.Replace("\ttls internal {", "\ttls internal on {", StringComparison.Ordinal)), p => p.Contains("tls internal", StringComparison.Ordinal));
        Assert.Contains(CaddyProblems(full.Replace("X-Azure-FDID", "X-Other", StringComparison.Ordinal)), p => p.Contains("X-Azure-FDID", StringComparison.Ordinal));
        Assert.NotEmpty(CaddyProblems(full.Replace("http://:8081 {\n\timport security-headers", "http://:8081 {", StringComparison.Ordinal)));
    }

    // ============================================================================ K7 docs

    internal static readonly string[] GuideSections = ["prerequisites", "install", "first administrator", "backup and restore", "upgrade and rollback", "troubleshooting", "cost"];

    internal static string WithoutCode(string md) => Regex.Replace(Regex.Replace(md, "```.*?```", string.Empty, RegexOptions.Singleline), "`[^`\n]*`", string.Empty);

    internal static List<string> GuideProblems(string md)
    {
        var headings = Regex.Matches(md, @"(?m)^#{1,6}\s+(.+)$").Select(m => m.Groups[1].Value.ToLowerInvariant()).ToList();
        var problems = GuideSections.Where(s => !headings.Any(h => h.Contains(s, StringComparison.Ordinal))).Select(s => "no section heading: " + s).ToList();
        var prose = WithoutCode(md);
        problems.AddRange(Regex.Matches(prose, @"[$€£]\s?\d|\b(USD|EUR|GBP)\s?\d", RegexOptions.IgnoreCase).Select(m => "currency amount: " + m.Value));
        if (!md.Contains("documentation read on 2026-12-08, not verified by deployment", StringComparison.Ordinal)) problems.Add("no statement \"documentation read on 2026-12-08, not verified by deployment\"");
        if (!md.Contains("18.6", StringComparison.Ordinal)) problems.Add("PostgreSQL 18.6 not named");
        if (!Regex.IsMatch(md, @"postgresMode[^\n]{0,40}\bvm\b")) problems.Add("the fallback flag postgresMode vm is not named");
        return problems;
    }

    [Fact] // K7: docs/install/azure.md has the sections, no invented prices, the E1d statement and the fallback flag
    public void K7_GivenAzureGuide_WhenRead_ThenSectionsNoPricesAndPostgresStatement()
    {
        var problems = GuideProblems(ReadOrFail(Path.Combine(RepoRoot, "docs", "install", "azure.md")));
        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    internal static List<string> VerificationProblems(string md)
    {
        var m = Regex.Match(md, @"(?ms)^(#{1,6})\s+[^\n]*azure[^\n]*\n(.*?)(?=^\1\s|\z)", RegexOptions.IgnoreCase);
        if (!m.Success) return ["no Azure section heading"];
        var section = m.Groups[2].Value;
        var problems = new List<string>();
        foreach (var (what, pattern) in new[] { ("bicep build", @"bicep\s+build"), ("PSScriptAnalyzer", "PSScriptAnalyzer"), ("shellcheck", "shellcheck"), ("caddy validate", @"caddy\s+validate"), ("dry run", @"dry[- ]run|-WhatIf") })
        {
            if (!Regex.IsMatch(section, pattern, RegexOptions.IgnoreCase)) problems.Add("the Azure section does not list " + what);
        }

        if (!Regex.IsMatch(md, "not provable without a live account", RegexOptions.IgnoreCase)) problems.Add("no \"Not provable without a live account\" list");
        return problems;
    }

    [Fact] // K7: docs/install/kit-verification.md has an Azure section with the commands and the not-provable list
    public void K7_GivenKitVerification_WhenRead_ThenAzureSectionCommandsAndNotProvableList()
    {
        var problems = VerificationProblems(ReadOrFail(Path.Combine(RepoRoot, "docs", "install", "kit-verification.md")));
        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    [Fact] // K7 planted controls
    public void K7_Control_GivenPlantedDocs_WhenChecked_ThenProblems()
    {
        const string guide = "# Azure\n## Prerequisites\n## Install\n## First administrator\n## Backup and restore\n## Upgrade and rollback\n## Troubleshooting\n## Cost drivers\nSee the pricing calculator.\n`$1` in code is fine.\nPostgreSQL 18.6: documentation read on 2026-12-08, not verified by deployment. Fallback: set postgresMode to vm.\n";
        Assert.Empty(GuideProblems(guide));
        Assert.Contains(GuideProblems(guide + "About $40 a month.\n"), p => p.StartsWith("currency", StringComparison.Ordinal));
        Assert.Contains(GuideProblems(guide + "About USD 40.\n"), p => p.StartsWith("currency", StringComparison.Ordinal));
        Assert.Contains(GuideProblems(guide.Replace("## Troubleshooting\n", string.Empty, StringComparison.Ordinal)), p => p.Contains("troubleshooting", StringComparison.Ordinal));
        Assert.NotEmpty(GuideProblems(guide.Replace("postgresMode to vm", "the fallback", StringComparison.Ordinal)));

        const string kv = "# Kit verification\n## Azure\nbicep build main.bicep; Invoke-ScriptAnalyzer (PSScriptAnalyzer 1.x); shellcheck install.sh; caddy validate; install.ps1 -WhatIf dry run\n### Not provable without a live account\n- deploy\n## AWS\nterraform validate\n";
        Assert.Empty(VerificationProblems(kv));
        Assert.Contains(VerificationProblems(kv.Replace("shellcheck install.sh; ", string.Empty, StringComparison.Ordinal)), p => p.Contains("shellcheck", StringComparison.Ordinal));
        Assert.NotEmpty(VerificationProblems(kv.Replace("## Azure", "## Cloud", StringComparison.Ordinal)));
    }
}
