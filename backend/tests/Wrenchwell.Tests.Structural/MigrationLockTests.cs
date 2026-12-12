using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Wrenchwell.Data.Migrations;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Migrations are additive and never rewritten (Stack Rules section 2, obligation O10): the SHA-256 of every embedded
/// SQL resource is locked in migrations.lock.json. A changed or missing entry fails; a new resource fails until it is
/// added to the lock file explicitly.
/// </summary>
public sealed class MigrationLockTests
{
    private static readonly string LockPath = Path.Combine(RepoPaths.Backend, "tests", "Wrenchwell.Tests.Structural", "migrations.lock.json");

    public static Dictionary<string, string> ReadLock()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(LockPath));
        return doc.RootElement.GetProperty("migrations").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString()!, StringComparer.Ordinal);
    }

    /// <summary>SHA-256 of the resource text with CRLF normalised to LF (so a checkout's line endings do not matter).</summary>
    public static string Hash(string sql) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(sql.Replace("\r\n", "\n", StringComparison.Ordinal))));

    public static List<string> Violations(IReadOnlyDictionary<string, string> locked, IReadOnlyDictionary<string, string> actual)
    {
        var problems = new List<string>();
        foreach (var (name, hash) in locked)
        {
            if (!actual.TryGetValue(name, out var now)) problems.Add($"{name}: locked migration is missing");
            else if (now != hash) problems.Add($"{name}: locked migration changed (was {hash}, now {now}); add a new migration instead");
        }

        foreach (var name in actual.Keys.Where(n => !locked.ContainsKey(n))) problems.Add($"{name}: new migration is not in migrations.lock.json; add it explicitly");
        return problems;
    }

    private static Dictionary<string, string> Actual() =>
        MigrationSql.AllResourceNames().ToDictionary(n => n, n => Hash(MigrationSql.Read(n)), StringComparer.Ordinal);

    [Fact] // O10: Given the committed lock, When hashing the embedded migrations, Then nothing changed, disappeared or appeared unannounced
    public void O10_GivenCommittedLock_WhenHashingEmbeddedMigrations_ThenAllMatch()
    {
        var actual = Actual();
        Assert.True(actual.Count >= 19, $"expected the M001-M012 resources, found {actual.Count}");
        Assert.Empty(Violations(ReadLock(), actual));
    }

    [Fact] // control: the checker reports a changed, a missing and an unlisted resource
    public void O10_GivenTamperedSet_WhenChecking_ThenEveryKindOfDriftIsReported()
    {
        var locked = ReadLock();
        var actual = Actual();
        var first = actual.Keys.First();
        var last = actual.Keys.Last();
        actual[first] = Hash(MigrationSql.Read(first) + "\n-- edited");
        actual.Remove(last);
        actual["Wrenchwell.Data.Migrations.Sql.M999_Unlisted.sql"] = Hash("SELECT 1;");
        var problems = Violations(locked, actual);
        Assert.Equal(3, problems.Count);
        Assert.Contains(problems, p => p.StartsWith(first, StringComparison.Ordinal) && p.Contains("changed", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.StartsWith(last, StringComparison.Ordinal) && p.Contains("missing", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.Contains("M999_Unlisted", StringComparison.Ordinal) && p.Contains("not in", StringComparison.Ordinal));
    }

    [Fact] // R5 merge finding (D71): every SQL group has exactly one migration class that EF discovers (Migration and DbContext attributes)
    public void O10_GivenSqlGroups_WhenListingMigrationClasses_ThenEachGroupIsDiscoverable()
    {
        var classes = typeof(SqlGroupMigration).Assembly.GetTypes().Where(t => !t.IsAbstract && typeof(SqlGroupMigration).IsAssignableFrom(t)).ToList();
        var undiscoverable = classes
            .Where(t => t.GetCustomAttributes(typeof(Microsoft.EntityFrameworkCore.Migrations.MigrationAttribute), false).Length == 0
                        || t.GetCustomAttributes(typeof(Microsoft.EntityFrameworkCore.Infrastructure.DbContextAttribute), false).Length == 0)
            .Select(t => t.Name).ToList();
        Assert.Empty(undiscoverable);
        var groups = MigrationSql.AllResourceNames()
            .Select(n => System.Text.RegularExpressions.Regex.Match(n, @"\.Sql\.(M\d{3})_").Groups[1].Value)
            .Where(g => g.Length > 0).Distinct().OrderBy(g => g, StringComparer.Ordinal).ToList();
        var classGroups = classes.Select(t => t.Name[..4]).Distinct().OrderBy(g => g, StringComparer.Ordinal).ToList();
        Assert.Equal(groups, classGroups);
    }
}
