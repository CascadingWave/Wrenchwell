using Microsoft.Extensions.Configuration;
using Wrenchwell.Data;

namespace Wrenchwell.Tests.Integration.Infrastructure;

/// <summary>
/// Test settings come only from environment variables (WW_*), exactly like the product. The test database name is
/// derived from the run database name (WW_Db__Name + "_test"); there is no default database name anywhere. The run
/// database itself is never touched: before anything else the process-level WW_Db__Name is replaced by the test name,
/// so every host built in this process (service provider, WebApplicationFactory) connects to the test database.
/// </summary>
public static class TestEnvironment
{
    public const string TestSuffix = "_test";

    private static readonly Lazy<(string Run, string Test)> Names = new(Resolve, LazyThreadSafetyMode.ExecutionAndPublication);

    public static string RunDatabaseName => Names.Value.Run;

    public static string TestDatabaseName => Names.Value.Test;

    private static (string Run, string Test) Resolve()
    {
        var run = Environment.GetEnvironmentVariable("WW_Db__Name");
        if (string.IsNullOrWhiteSpace(run))
        {
            throw new InvalidOperationException(
                "WW_Db__Name is not set. Source the run's env.sh before running the tests; the test database name is derived from it " +
                "(WW_Db__Name + \"_test\") and there is no default database name.");
        }

        run = run.Trim();
        var test = run + TestSuffix;
        AssertDisposableTestDatabase(run, test);
        Environment.SetEnvironmentVariable("WW_Db__Name", test);
        RedirectScratchFolders();
        return (run, test);
    }

    /// <summary>dev_scratch\qa: the only place the suite writes files (file store root, pack folders, logs).</summary>
    public static string QaScratch { get; private set; } = null!;

    /// <summary>The file store root every host built in this process uses (WW_Files__Root, redirected under dev_scratch\qa).</summary>
    public static string FilesRoot { get; private set; } = null!;

    /// <summary>
    /// R2: Files:Root is a required host setting. The run's env.sh points it at dev_scratch\files (the run's store);
    /// the suite redirects it, and the pack folder, to dev_scratch\qa so tests never write into the run's folders.
    /// </summary>
    private static void RedirectScratchFolders()
    {
        var runFiles = Environment.GetEnvironmentVariable("WW_Files__Root");
        if (string.IsNullOrWhiteSpace(runFiles))
        {
            throw new InvalidOperationException("WW_Files__Root is not set. Source the run's env.sh before running the tests (Files:Root is a required setting).");
        }

        var scratch = Path.GetDirectoryName(Path.GetFullPath(runFiles.Trim().TrimEnd('/', '\\')))!;
        // a parallel builder's store lives one level deeper (dev_scratch/<builder>/files); its QA scratch stays inside that builder folder
        var underBuilder = string.Equals(Path.GetFileName(Path.GetDirectoryName(scratch)), "dev_scratch", StringComparison.OrdinalIgnoreCase);
        if (!string.Equals(Path.GetFileName(scratch), "dev_scratch", StringComparison.OrdinalIgnoreCase) && !underBuilder)
        {
            throw new InvalidOperationException("WW_Files__Root is expected to live under the run's dev_scratch folder (directly, or inside one builder folder).");
        }

        QaScratch = Path.Combine(scratch, "qa");
        FilesRoot = Path.Combine(QaScratch, "test-files");
        Directory.CreateDirectory(FilesRoot);
        Environment.SetEnvironmentVariable("WW_Files__Root", FilesRoot);
        Environment.SetEnvironmentVariable("WW_Packs__Folder", Path.Combine(QaScratch, "test-packs"));
        // R6d PLT-49 AC1: the in-process test server has no client address, so every anonymous request of the whole suite
        // shares one address partition; the per-address limit (an operational setting) is raised for the suite only
        Environment.SetEnvironmentVariable("WW_Web__AnonymousRequestsPerWindow", "1000000");
        // Run 2 C-14: the credential policy (sign-in, MFA, reset, invitation, operator auth) is per client address too, and the
        // suite signs in hundreds of times from one in-process client; raised for the suite only when not already set. The
        // policy's own tests build a host with the real values (Run2/CredentialRateLimitTests).
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("WW_Web__AuthRequestsPerWindow")))
        {
            Environment.SetEnvironmentVariable("WW_Web__AuthRequestsPerWindow", "100000");
        }
    }

    /// <summary>The only database the suite may drop: name = run name + "_test", lower-case identifier characters only.</summary>
    public static void AssertDisposableTestDatabase(string run, string test)
    {
        if (!test.EndsWith(TestSuffix, StringComparison.Ordinal) || !test.StartsWith(run, StringComparison.Ordinal) || test == run
            || test.Length > 63 || !test.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '_'))
        {
            throw new InvalidOperationException($"Refusing to use database '{test}': it must start with '{run}', end with '{TestSuffix}' and differ from the run database.");
        }
    }

    public static IConfiguration Configuration()
    {
        _ = Names.Value;
        return new ConfigurationBuilder().AddEnvironmentVariables("WW_").Build();
    }

    public static DatabaseOptions Database()
    {
        var db = Configuration().GetSection(DatabaseOptions.Section).Get<DatabaseOptions>() ?? throw new InvalidOperationException("Db settings missing.");
        if (db.Name != TestDatabaseName) throw new InvalidOperationException("The test configuration does not point at the test database.");
        if (db.Port != 5435) throw new InvalidOperationException("The Wrenchwell test suite only uses the reserved local Postgres port 5435 (WW_Db__Port).");
        return db;
    }
}
