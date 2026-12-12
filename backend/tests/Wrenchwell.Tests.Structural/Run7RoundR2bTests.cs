using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 7 round R2b structural tests. This file holds CO-R7-15 (I-3 secret-record ToString enumeration, AC9; registry, catalog,
/// seed and migration hygiene, AC12). Partial: CO-R7-16/17 and CO-R7-18/19 add their own files (Run7RoundR2bTests.Co16_17.cs,
/// Run7RoundR2bTests.Co18_19.cs). Helpers here are prefixed Co15 so the parts never collide.
/// </summary>
public sealed partial class Run7RoundR2bTests
{
    private static readonly string Co15Src = Path.Combine(RepoPaths.Backend, "src");
    private static readonly string Co15Repo = Directory.GetParent(RepoPaths.Backend)!.FullName;

    // ================================================================================================ CO-R7-15 AC9 (I-3)

    private static readonly string[] Co15SecretWords = ["Password", "Pin", "Credential", "Secret"];

    private static bool Co15IsRecord(Type t) =>
        t.IsClass && t.GetMethod("<Clone>$", BindingFlags.Public | BindingFlags.Instance) is not null;

    private static string[] Co15Words(string name) => Regex.Matches(name, "[A-Z][a-z0-9]*|[a-z0-9]+").Select(m => m.Value).ToArray();

    private static bool Co15IsSecretName(string name)
    {
        var words = Co15Words(name);
        // metadata about a secret (its last four characters, a hint, whether one is set) is not the secret itself
        if (words.Length > 1 && words[^1] is "Last4" or "Hint" or "Prefix" or "Set" or "Configured" or "Present") return false;
        if (words.Any(w => Co15SecretWords.Contains(w, StringComparer.Ordinal))) return true;
        for (var i = 0; i + 1 < words.Length; i++)
        {
            if (words[i] == "Second" && words[i + 1] == "Factor") return true;
        }

        return false;
    }

    /// <summary>The secret-named string (or byte[]) members of a record type, empty when it has none.</summary>
    private static string[] Co15SecretMembers(Type t) =>
        [.. t.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => (p.PropertyType == typeof(string) || p.PropertyType == typeof(byte[])) && Co15IsSecretName(p.Name))
            .Select(p => p.Name)];

    /// <summary>True when the type declares its own ToString (not the one the compiler synthesises for a record).</summary>
    private static bool Co15OwnToString(Type t)
    {
        var m = t.GetMethod("ToString", BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly, Type.EmptyTypes);
        return m is not null && m.GetCustomAttribute<CompilerGeneratedAttribute>() is null;
    }

    private static IEnumerable<Assembly> Co15RequestAssemblies()
    {
        var dir = AppContext.BaseDirectory;
        var files = Directory.EnumerateFiles(dir, "Wrenchwell.*.Contracts.dll").Append(Path.Combine(dir, "Wrenchwell.Api.dll")).Distinct();
        foreach (var f in files) yield return Assembly.LoadFrom(f);
    }

    private static IEnumerable<Type> Co15Types(Assembly a)
    {
        try
        {
            return a.GetTypes();
        }
        catch (ReflectionTypeLoadException ex)
        {
            return ex.Types.Where(t => t is not null)!;
        }
    }

    private static List<string> Co15Offenders(IEnumerable<Type> types) =>
        [.. types.Where(t => Co15IsRecord(t) && Co15SecretMembers(t).Length > 0 && !Co15OwnToString(t))
            .Select(t => $"{t.FullName} ({string.Join(", ", Co15SecretMembers(t))})").Order(StringComparer.Ordinal)];

    private sealed record Co15ProbeLeaky(string? Name, string? Password, string? SecondFactor);

    private sealed record Co15ProbeRedacted(string? Name, string? Pin)
    {
        public override string ToString() => nameof(Co15ProbeRedacted);
    }

    private sealed record Co15ProbeHarmless(string? Name, Guid CredentialId, string? Pinned, string? SecretLast4);

    [Fact] // CO-R7-15-AC9 (I-3 sibling, red): every request record of the Wrenchwell.*.Contracts and Api assemblies with a string member named Password, Pin, Credential, Secret or SecondFactor declares its own ToString (RED today: CloseoutSignatureInput, SignInRequest, AcceptInvitationRequest, ... print every member); the enumeration is the test's own, not a hand list
    public void CO_R7_15_AC9_GivenRequestRecordsWithSecretMembers_WhenEnumerated_ThenEachDeclaresItsOwnToString()
    {
        var types = Co15RequestAssemblies().SelectMany(Co15Types).ToList();
        var withSecrets = types.Where(t => Co15IsRecord(t) && Co15SecretMembers(t).Length > 0).Select(t => t.Name).ToHashSet(StringComparer.Ordinal);
        Assert.Contains("CloseoutSignatureInput", withSecrets); // control: the enumeration is not blind
        Assert.Contains("SignRequest", withSecrets);
        var offenders = Co15Offenders(types);
        Assert.True(offenders.Count == 0, "request records printing secret members through the generated ToString: " + string.Join("; ", offenders));
    }

    [Fact] // CO-R7-15-AC9 negative control: the detector flags a record with a Password and a SecondFactor and no ToString, accepts one with its own ToString, and ignores non-secret names (CredentialId as a Guid, Pinned)
    public void CO_R7_15_AC9_GivenProbeRecords_WhenDetectorRuns_ThenOnlyTheLeakyOneFlagged()
    {
        var offenders = Co15Offenders([typeof(Co15ProbeLeaky), typeof(Co15ProbeRedacted), typeof(Co15ProbeHarmless)]);
        Assert.Single(offenders);
        Assert.Contains(nameof(Co15ProbeLeaky), offenders[0], StringComparison.Ordinal);
        Assert.Contains("Password, SecondFactor", offenders[0], StringComparison.Ordinal);
        Assert.Contains("hunter2", new Co15ProbeLeaky("n", "hunter2", "x").ToString(), StringComparison.Ordinal); // the generated form prints it
    }

    // ================================================================================================ CO-R7-15 AC12

    private static Type Co15Type(string assembly, string name) =>
        Assembly.LoadFrom(Path.Combine(AppContext.BaseDirectory, assembly + ".dll")).GetTypes().Single(t => t.Name == name);

    private static string[] Co15ConstValues(Type t) =>
        [.. t.GetFields(BindingFlags.Public | BindingFlags.Static).Where(f => f.IsLiteral && f.FieldType == typeof(string)).Select(f => (string)f.GetRawConstantValue()!)];

    [Fact] // CO-R7-15-AC12 (red): RequestEvents carries requests.attachment.downloaded (three segments) and docs/audit/event-catalog.md lists it
    public void CO_R7_15_AC12_GivenNewDownloadEvent_WhenRegistryAndCatalogRead_ThenListed()
    {
        const string Name = "requests.attachment.downloaded";
        Assert.Contains(Name, Co15ConstValues(Co15Type("Wrenchwell.Modules.Work.Contracts", "RequestEvents")));
        Assert.Equal(3, Name.Split('.').Length);
        var catalog = File.ReadAllText(Path.Combine(Co15Repo, "docs", "audit", "event-catalog.md"));
        Assert.Contains($"`{Name}`", catalog, StringComparison.Ordinal);
    }

    [Fact] // CO-R7-15-AC12 (red): system-seed.json has notification type request_safety_withdrawn (channels in_app and email, emergency true) and its template whose subject and body name the reference, site and link only (no description)
    public void CO_R7_15_AC12_GivenWithdrawNoticeType_WhenSeedRead_ThenTypeAndTemplateSeeded()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(Co15Src, "Wrenchwell.Data", "Seed", "system-seed.json")));
        var root = doc.RootElement;
        var type = root.GetProperty("notification_types").EnumerateArray().SingleOrDefault(e => e.GetProperty("code").GetString() == "request_safety_withdrawn");
        Assert.True(type.ValueKind == JsonValueKind.Object, "notification type request_safety_withdrawn is seeded");
        Assert.Equal(new[] { "email", "in_app" }, type.GetProperty("channels").EnumerateArray().Select(c => c.GetString()!).Order(StringComparer.Ordinal));
        Assert.True(type.GetProperty("emergency").GetBoolean());

        var template = root.GetProperty("notification_templates").EnumerateArray().SingleOrDefault(e => e.GetProperty("type").GetString() == "request_safety_withdrawn");
        Assert.True(template.ValueKind == JsonValueKind.Object, "a template exists for request_safety_withdrawn");
        var text = template.GetProperty("subject").GetString() + " " + template.GetProperty("body").GetString();
        foreach (var token in new[] { "{{reference}}", "{{site}}", "{{link}}" }) Assert.Contains(token, text, StringComparison.Ordinal);
        Assert.DoesNotContain("{{description}}", text, StringComparison.Ordinal);
    }

    [Fact] // CO-R7-15-AC12 (red): the hand-written migrations define rules.purge_request_family, platform.org_identifier_hash_key and the identifier_hash_key column, replace app.tg_request_snapshot_freeze after M033, add no table, and are in migrations.lock.json
    public void CO_R7_15_AC12_GivenCo15Migrations_WhenRead_ThenFunctionsDefinedNoTableAndLocked()
    {
        var sqlDir = Path.Combine(Co15Src, "Wrenchwell.Data", "Migrations", "Sql");
        var files = Directory.EnumerateFiles(sqlDir, "M*.sql").Select(f => (Name: Path.GetFileName(f), Text: File.ReadAllText(f))).ToList();
        static bool Defines(string text, string fn) => Regex.IsMatch(text, @"CREATE\s+(OR\s+REPLACE\s+)?FUNCTION\s+" + Regex.Escape(fn) + @"\s*\(", RegexOptions.IgnoreCase);

        var purge = files.Where(f => Defines(f.Text, "rules.purge_request_family")).ToList();
        var key = files.Where(f => Defines(f.Text, "platform.org_identifier_hash_key")).ToList();
        var column = files.Where(f => Regex.IsMatch(f.Text, @"ADD\s+COLUMN\s+(IF\s+NOT\s+EXISTS\s+)?identifier_hash_key\s+bytea", RegexOptions.IgnoreCase)).ToList();
        var freeze = files.Where(f => string.CompareOrdinal(f.Name, "M034") > 0 && Defines(f.Text, "app.tg_request_snapshot_freeze")).ToList();
        Assert.True(purge.Count == 1, "one migration defines rules.purge_request_family");
        Assert.True(key.Count == 1, "one migration defines platform.org_identifier_hash_key");
        Assert.True(column.Count == 1, "one migration adds platform.organization.identifier_hash_key");
        Assert.True(freeze.Count == 1, "one migration after M033 replaces app.tg_request_snapshot_freeze");

        var lockText = File.ReadAllText(Path.Combine(RepoPaths.Backend, "tests", "Wrenchwell.Tests.Structural", "migrations.lock.json"));
        foreach (var f in purge.Concat(key).Concat(column).Concat(freeze).DistinctBy(f => f.Name))
        {
            Assert.DoesNotMatch(new Regex(@"CREATE\s+TABLE", RegexOptions.IgnoreCase), f.Text);
            Assert.Contains($"Wrenchwell.Data.Migrations.Sql.{f.Name}", lockText, StringComparison.Ordinal);
        }
    }
}
