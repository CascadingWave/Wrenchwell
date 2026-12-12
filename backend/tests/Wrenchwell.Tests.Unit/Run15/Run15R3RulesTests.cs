using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Wrenchwell.Modules.Audit;

namespace Wrenchwell.Tests.Unit.Run15;

/// <summary>
/// Run 15 R3 (QA, red first; spec 3.2, 4.1, 4.2, 4.3, 4.6, 11 unit list; REC-31, REC-33, REC-34, REC-38): the pure decision functions, found by
/// name through reflection (the round's types do not exist yet, so this project compiles today). QA seams (the Developer honours them or raises
/// them at Gate 4):
/// U1. SigningLockRules.ShouldDisable(int failureCount, int disableCount): bool, [RuleGoverned]; 0 (or less) = off, never disables.
/// U2. CredentialCheckRules.IsDue(DateOnly? lastRequestedOn, DateOnly today, int intervalDays): bool (interval 0 = off: never due; no earlier
///     row: due; due again once today - last >= interval), DueOn(DateOnly today, int graceDays): DateOnly (today + grace), IsLapsed(DateOnly dueOn,
///     DateOnly today): bool (today after dueOn); [RuleGoverned].
/// U3. CredentialState.Decide(bool mustChange, bool aged, bool periodicReview): string? - null (may sign in and sign), "must_change" or
///     "expired"; must_change wins over aging; periodic review mode ignores aging but never must_change (REC-31, spec 4.1 BlockAsync's pure core).
/// U4. HashAlgorithms.Verify(string hashAlg, content, byte[] storedHash): the result code "verified", "mismatch" (or another non-verified code)
///     or "algorithm_unsupported" for an identifier not in the table; content is the stored JSON (string, JsonElement or UTF-8 bytes, whichever
///     the parameter takes); HashAlgorithms.Known lists exactly sha256-jcs (PD17: dispatch by the stored identifier, the CHECK not widened).
/// Fixed dates only; synthetic content.
/// </summary>
public sealed class Run15R3RulesTests
{
    private static readonly string[] Assemblies =
        ["Wrenchwell.Modules.Work", "Wrenchwell.Modules.Work.Contracts", "Wrenchwell.Modules.Identity", "Wrenchwell.Modules.Identity.Contracts", "Wrenchwell.Modules.Retention",
         "Wrenchwell.Modules.Retention.Contracts", "Wrenchwell.Data", "Wrenchwell.SharedKernel", "Wrenchwell.Hosting"];

    private static Type Find(string name)
    {
        foreach (var a in Assemblies)
        {
            try
            {
                var t = Assembly.Load(a).GetTypes().FirstOrDefault(x => x.Name == name);
                if (t is not null) return t;
            }
            catch (FileNotFoundException)
            {
            }
        }

        Assert.Fail($"the type {name} exists (R3 seam)");
        return null!;
    }

    private static MethodInfo Method(string type, string method, int parameters)
    {
        var m = Find(type).GetMethods(BindingFlags.Public | BindingFlags.Static).FirstOrDefault(x => x.Name == method && x.GetParameters().Length == parameters);
        Assert.True(m is not null, $"{type}.{method} with {parameters} parameters is public static (R3 seam)");
        return m!;
    }

    private static object? Call(string type, string method, params object?[] args) => Method(type, method, args.Length).Invoke(null, args);

    private static string? Code(object? result) => result switch
    {
        null => null,
        string s => s,
        _ => System.Text.RegularExpressions.Regex.Replace(result.ToString()!, "(?<=[a-z])([A-Z])", "_$1").ToLowerInvariant(),
    };

    private static readonly DateOnly Today = new(2027, 1, 18);

    // ============================================================================ U1 SigningLockRules (REC-33)

    [Theory] // REC-33 (spec 4.2): the Nth failure disables when the count is set; unset (0) never disables
    [InlineData(5, 5, true)]
    [InlineData(6, 5, true)]
    [InlineData(4, 5, false)]
    [InlineData(20, 0, false)]
    [InlineData(1, 1, true)]
    public void REC33_U1_GivenCounts_WhenShouldDisable_ThenOnlyAtOrAboveSetCount(int count, int disableCount, bool expected) =>
        Assert.Equal(expected, (bool)Call("SigningLockRules", "ShouldDisable", count, disableCount)!);

    [Fact] // REC-33 / PLT-37: the decision function carries [RuleGoverned] (the structural no-literal scan reads it)
    public void REC33_U1_GivenShouldDisable_WhenInspected_ThenRuleGoverned() =>
        Assert.Contains(Method("SigningLockRules", "ShouldDisable", 2).GetCustomAttributes(), a => a.GetType().Name == "RuleGovernedAttribute");

    // ============================================================================ U2 CredentialCheckRules (REC-34)

    [Fact] // REC-34 (spec 4.3): no earlier row: due; 30 days after the last with interval 90: not due; 90 days after: due; interval 0: never due
    public void REC34_U2_GivenIntervals_WhenIsDue_ThenDueOnlyWhenIntervalSetAndElapsed()
    {
        Assert.True((bool)Call("CredentialCheckRules", "IsDue", (DateOnly?)null, Today, 90)!);
        Assert.False((bool)Call("CredentialCheckRules", "IsDue", (DateOnly?)Today.AddDays(-30), Today, 90)!);
        Assert.True((bool)Call("CredentialCheckRules", "IsDue", (DateOnly?)Today.AddDays(-90), Today, 90)!);
        Assert.False((bool)Call("CredentialCheckRules", "IsDue", (DateOnly?)null, Today, 0)!);
    }

    [Fact] // REC-34 (spec 4.3): due_on = business today + grace (2027-01-18 + 14 = 2027-02-01); lapsed only after the due date
    public void REC34_U2_GivenGrace_WhenDueOnAndLapsed_ThenDatesFromRuleValues()
    {
        Assert.Equal(new DateOnly(2027, 2, 1), (DateOnly)Call("CredentialCheckRules", "DueOn", Today, 14)!);
        Assert.False((bool)Call("CredentialCheckRules", "IsLapsed", new DateOnly(2027, 2, 1), new DateOnly(2027, 2, 1))!);
        Assert.True((bool)Call("CredentialCheckRules", "IsLapsed", new DateOnly(2027, 2, 1), new DateOnly(2027, 2, 2))!);
        Assert.False((bool)Call("CredentialCheckRules", "IsLapsed", new DateOnly(2027, 2, 1), new DateOnly(2027, 1, 31))!);
    }

    // ============================================================================ U3 CredentialState (REC-31)

    [Theory] // REC-31 (spec 4.1): must_change blocks in every mode; aging blocks unless the periodic review mode is on; nothing set: null
    [InlineData(false, false, false, null)]
    [InlineData(true, false, false, "must_change")]
    [InlineData(false, true, false, "expired")]
    [InlineData(false, true, true, null)]
    [InlineData(true, true, true, "must_change")]
    [InlineData(true, true, false, "must_change")]
    public void REC31_U3_GivenStates_WhenDecided_ThenMustChangeWinsAndPeriodicIgnoresAging(bool mustChange, bool aged, bool periodic, string? expected) =>
        Assert.Equal(expected, Code(Call("CredentialState", "Decide", mustChange, aged, periodic)));

    // ============================================================================ U4 HashAlgorithms (REC-38)

    private const string Content = """{"id":"01938a4e-0000-7000-8000-000000000001","fields":{"defect":"Brake lamp out"},"record_version":1}""";

    private static byte[] JcsHash(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return SHA256.HashData(Encoding.UTF8.GetBytes(CanonicalJson.Serialize(doc.RootElement)));
    }

    private static string? Verify(string alg, string content, byte[] hash)
    {
        var m = Method("HashAlgorithms", "Verify", 3);
        var p = m.GetParameters()[1].ParameterType;
        object arg = p == typeof(string) ? content : p == typeof(byte[]) ? Encoding.UTF8.GetBytes(content) : JsonDocument.Parse(content).RootElement.Clone();
        return Code(m.Invoke(null, [alg, arg, hash]));
    }

    [Fact] // REC-38-AC3 (red first): the known identifier verifies honest content, a changed content is not verified (and never unsupported), an unknown identifier is algorithm_unsupported, never a mismatch and never re-hashed
    public void REC38_U4_GivenIdentifiers_WhenVerified_ThenDispatchByStoredIdentifier()
    {
        var hash = JcsHash(Content);
        Assert.Equal("verified", Verify("sha256-jcs", Content, hash));
        var changed = Verify("sha256-jcs", Content.Replace("Brake lamp out", "Brake lamp fixed", StringComparison.Ordinal), hash);
        Assert.NotEqual("verified", changed);
        Assert.NotEqual("algorithm_unsupported", changed);
        Assert.Equal("algorithm_unsupported", Verify("future-alg", Content, hash));
        Assert.Equal("algorithm_unsupported", Verify("future-alg", Content, new byte[32]));
    }

    [Fact] // REC-38 / PD17: the dispatch table lists exactly sha256-jcs (the column CHECK is not widened)
    public void REC38_U4_GivenTable_WhenRead_ThenOnlySha256Jcs()
    {
        var t = Find("HashAlgorithms");
        var member = (object?)t.GetField("Known", BindingFlags.Public | BindingFlags.Static)?.GetValue(null) ?? t.GetProperty("Known", BindingFlags.Public | BindingFlags.Static)?.GetValue(null);
        Assert.True(member is System.Collections.IEnumerable, "HashAlgorithms.Known is a list of identifiers");
        Assert.Equal(["sha256-jcs"], ((System.Collections.IEnumerable)member!).Cast<object>().Select(o => o.ToString()!).ToArray());
    }
}
