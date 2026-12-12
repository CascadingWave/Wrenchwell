using System.Text.RegularExpressions;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 12 Gate 4 security fix loop, structural half of area signing (QA30 writer A, red first; head 3b26a0b9): CSE report CSE-8 (Medium, a race;
/// role file: deterministic only, so the race is pinned at the source and its observable contract lives in CSESigningTests G8a to G8d).
/// G8s1. PackRecordService's record-level sign takes the record row FOR UPDATE and reloads it before it signs (as the slot path does,
///       RecordSigning.cs), so a concurrent edit is decided before or after the signature, never beside it (red: an untracked read today).
/// G8s2. PackRecordService.LockAsync's UPDATE is conditioned on the signed record version ("record_version =" in its WHERE), so the lock never
///       seals a version other than the one the signature hashed (red: "locked_at IS NULL" only today).
/// </summary>
public sealed class Run12RoundCSEATests
{
    private static string Src(params string[] parts) => File.ReadAllText(Path.Combine(new[] { RepoPaths.Backend, "src" }.Concat(parts).ToArray()));

    /// <summary>The text of the first method named <paramref name="name"/> (from its signature to the matching closing brace).</summary>
    private static string Method(string text, string name)
    {
        var m = Regex.Match(text, @"\b(Task|Task<[^>]+>|void)\s+" + Regex.Escape(name) + @"\s*\(");
        Assert.True(m.Success, $"the method {name} exists");
        var open = text.IndexOf('{', m.Index);
        var depth = 0;
        for (var i = open; i < text.Length; i++)
        {
            if (text[i] == '{') depth++;
            else if (text[i] == '}' && --depth == 0) return text[m.Index..(i + 1)];
        }

        return text[m.Index..];
    }

    private static string Service() => Src("Wrenchwell.Modules.Retention", "PackRecordService.cs");

    [Fact] // G8s1 (red, CSE-8): the record-level sign (SignAsync or SignVisibleAsync) locks the record row FOR UPDATE before signing
    public void CSE8_GivenRecordLevelSign_WhenRead_ThenRowLockedForUpdate()
    {
        var text = Service();
        var body = Method(text, "SignAsync") + Method(text, "SignVisibleAsync");
        Assert.True(Regex.IsMatch(body, @"FROM\s+app\.pack_record\s+WHERE\s+id\s*=\s*\{[^}]+\}\s+FOR\s+UPDATE", RegexOptions.IgnoreCase),
            "G8s1: PackRecordService's record-level sign takes the pack_record row FOR UPDATE (and reloads it) before it signs:\n" + body);
    }

    [Fact] // G8s2 (red, CSE-8): LockAsync's UPDATE carries "record_version =" in its WHERE (the signed version only)
    public void CSE8_GivenLockUpdate_WhenRead_ThenConditionedOnSignedRecordVersion()
    {
        var body = Method(Service(), "LockAsync");
        var where = Regex.Match(body, @"UPDATE\s+app\.pack_record\s+SET[\s\S]*?WHERE([\s\S]*?)""""""", RegexOptions.IgnoreCase);
        Assert.True(where.Success, "G8s2: LockAsync has its UPDATE app.pack_record statement:\n" + body);
        Assert.True(Regex.IsMatch(where.Groups[1].Value, @"record_version\s*=", RegexOptions.IgnoreCase),
            "G8s2: the lock UPDATE is conditioned on the signed record version (AND record_version = {signed}):\n" + where.Value);
    }
}
