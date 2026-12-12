using System.Text.RegularExpressions;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 12 review fix cluster I, structural half (QA29, red first; head 0f57d467): work\fixitems_r6b.txt items 6 and 7 where the behaviour is not
/// deterministically drivable over HTTP. QA decisions (each lives here once; the Developer honours them or raises them):
/// I6s. ExportService's records.packrecord.viewed write (PackViewedAsync) skips a system-job actor and fails closed with audit_write_failed,
///      either by reusing PackRecordPrivacy.ViewedAsync (via export) or by carrying both rules itself (red: neither today). The integration
///      twin (fail closed, one row, cross-org) is RFI6ExportViewedTests.
/// I7c. PackWhenFollowUps.ProgramReviewLinkAsync treats a concurrent 409 link_exists from PackRecordLinkService.InsertAsync as "already linked"
///      (the idempotent follow-up), so an incident create or link add never fails because a second incident linked the same permit at the same
///      moment (red: no handling today). A race is not a deterministic integration test (role file), hence the source check; the sequential
///      idempotence is the existing SAF66_AC3 re-evaluation.
/// </summary>
public sealed class Run12RoundRFITests
{
    private static string Src(params string[] parts) => File.ReadAllText(Path.Combine(new[] { RepoPaths.Backend, "src" }.Concat(parts).ToArray()));

    /// <summary>The text of the first method named <paramref name="name"/> (from its signature to the matching closing brace).</summary>
    private static string Method(string text, string name)
    {
        var m = Regex.Match(text, @"\b(Task|Task<[^>]+>|void)\s+" + Regex.Escape(name) + @"\s*\(");
        Assert.True(m.Success, $"the method {name} exists");
        var open = text.IndexOf('{', m.Index);
        var arrow = text.IndexOf("=>", m.Index, StringComparison.Ordinal);
        if (arrow >= 0 && arrow < open) return text[m.Index..(text.IndexOf(";\n", arrow, StringComparison.Ordinal) + 1)];
        var depth = 0;
        for (var i = open; i < text.Length; i++)
        {
            if (text[i] == '{') depth++;
            else if (text[i] == '}' && --depth == 0) return text[m.Index..(i + 1)];
        }

        return text[m.Index..];
    }

    [Fact] // I6s (red): ExportService's viewed-row write skips system jobs and fails closed (audit_write_failed), or reuses PackRecordPrivacy.ViewedAsync
    public void I6_GivenExportViewedWrite_WhenRead_ThenSystemJobSkippedAndFailClosed()
    {
        var body = Method(Src("Wrenchwell.Modules.Exports", "ExportService.cs"), "PackViewedAsync");
        var reuses = body.Contains("ViewedAsync(", StringComparison.Ordinal) && Regex.IsMatch(body, @"privacy|PackRecordPrivacy|ViaExport", RegexOptions.IgnoreCase);
        var own = body.Contains("SystemJob", StringComparison.Ordinal) && (body.Contains("audit_write_failed", StringComparison.Ordinal) || body.Contains("AuditWriteFailed", StringComparison.Ordinal));
        Assert.True(reuses || own, "I6s: ExportService.PackViewedAsync skips a system job and fails closed with audit_write_failed (or reuses PackRecordPrivacy.ViewedAsync):\n" + body);
    }

    [Fact] // I7c (red): ProgramReviewLinkAsync handles the 409 link_exists of a concurrent insert as already linked (idempotent follow-up)
    public void I7_GivenProgramReviewFollowUp_WhenRead_ThenLinkExistsHandled()
    {
        var body = Method(Src("Wrenchwell.Modules.Retention", "PackIncidents.cs"), "ProgramReviewLinkAsync");
        Assert.True(body.Contains("LinkExists", StringComparison.Ordinal) || body.Contains("link_exists", StringComparison.Ordinal),
            "I7c: ProgramReviewLinkAsync catches the 409 link_exists of InsertAsync (a concurrent incident linked the permit first):\n" + body);
    }

    [Fact] // I7a (guard): the intake's cut stays the layout field's own cap (data), never a literal number in code
    public void I7_GivenIntakeCut_WhenRead_ThenCapFromLayout()
    {
        var body = Method(Src("Wrenchwell.Modules.Retention", "PackIncidents.cs"), "CreateAsync");
        Assert.Contains("Cap(", body, StringComparison.Ordinal);
        Assert.DoesNotMatch(new Regex(@"\b2000\b"), body);
    }
}
