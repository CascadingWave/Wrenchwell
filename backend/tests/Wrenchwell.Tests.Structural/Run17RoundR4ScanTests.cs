using System.Text.RegularExpressions;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 17 R4, S17-19 (security review, Low, Plausible; QA red first, tests only, grounded at 89d6c1fd): the Worker job wrappers log the FULL
/// exception (log.LogError(ex, ...)): its message and stack can carry mail text and addresses (PII; CLAUDE.md Logging: never log secrets or PII,
/// including exception messages). Found at 89d6c1fd: AssetRecordsRegistration.cs:85, ConfigRegistration.cs:90, ContactMailJobs.cs:42,
/// CustodyRegistration.cs:53, NotificationsRegistration.cs:76, :94 and :117, RequestJobs.cs:46, AssetService.cs:568 (the static
/// LoggerExtensions.LogError(log, e, ...) form).
/// CONTRACT: in backend/src/**/*Registration.cs, ContactMailJobs.cs, RequestJobs.cs and AssetService.cs, no LogError or LogWarning call passes an
/// exception object in the exception position (the first argument of the extension call, the second of the static LoggerExtensions form); they log
/// the error type instead (ex.GetType().Name, the ImportsRegistration.cs:90 pattern). The scanner has a planted control.
/// </summary>
public sealed class Run17RoundR4ScanTests
{
    private static readonly Regex Comments = new(@"//[^\n]*|/\*.*?\*/", RegexOptions.Singleline | RegexOptions.Compiled);

    // log.LogError(ex, ...) / _log.LogWarning(e, ...) : the first argument is a bare identifier or member access followed by a comma
    private static readonly Regex Extension = new(@"(?<!LoggerExtensions)\.Log(?:Error|Warning)\s*\(\s*(?<arg>[A-Za-z_][\w.]*)\s*,", RegexOptions.Compiled);

    // LoggerExtensions.LogError(log, ex, ...) : the second argument
    private static readonly Regex Static = new(@"LoggerExtensions\.Log(?:Error|Warning)\s*\(\s*[A-Za-z_][\w.]*\s*,\s*(?<arg>[A-Za-z_][\w.]*)\s*,", RegexOptions.Compiled);

    /// <summary>The exception-position arguments of LogError/LogWarning calls in <paramref name="source"/> that name an exception object (line: call).</summary>
    public static IReadOnlyList<string> ExceptionLogs(string source)
    {
        var text = Comments.Replace(source, m => new string('\n', m.Value.Count(c => c == '\n')));
        var hits = new List<string>();
        foreach (var re in new[] { Extension, Static })
        {
            foreach (Match m in re.Matches(text))
            {
                var arg = m.Groups["arg"].Value;
                if (arg is "null" || arg.StartsWith("EventId", StringComparison.Ordinal) || arg.EndsWith("EventId", StringComparison.Ordinal)) continue; // an event id is not an exception
                var line = text[..m.Index].Count(c => c == '\n') + 1;
                hits.Add($"{line}: {m.Value.Trim()}");
            }
        }

        return hits;
    }

    private static IEnumerable<string> Targets()
    {
        var src = Path.Combine(RepoPaths.Backend, "src");
        return Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories)
            .Where(f => !Path.GetRelativePath(src, f).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(s => s is "bin" or "obj"))
            .Where(f => Path.GetFileName(f) is var n && (n.EndsWith("Registration.cs", StringComparison.Ordinal) || n is "ContactMailJobs.cs" or "RequestJobs.cs" or "AssetService.cs"));
    }

    // Expected red (89d6c1fd): nine calls (listed in the header) pass the exception object.
    [Fact] // S17-19 (red first): no LogError/LogWarning call in *Registration.cs, ContactMailJobs.cs, RequestJobs.cs or AssetService.cs passes an exception object
    public void S17_19_GivenJobAndRegistrationSources_WhenScanned_ThenNoExceptionObjectLogged()
    {
        var files = Targets().ToList();
        Assert.Contains(files, f => Path.GetFileName(f) == "ContactMailJobs.cs"); // the scan reaches the named files
        Assert.Contains(files, f => Path.GetFileName(f) == "RequestJobs.cs");
        Assert.Contains(files, f => Path.GetFileName(f) == "AssetService.cs");
        Assert.True(files.Count(f => f.EndsWith("Registration.cs", StringComparison.Ordinal)) >= 5, "the scan reaches the registrations");
        var bad = files.SelectMany(f => ExceptionLogs(File.ReadAllText(f)).Select(h => $"{Path.GetRelativePath(RepoPaths.Backend, f)}:{h}")).ToList();
        Assert.True(bad.Count == 0, "exception objects logged (log ex.GetType().Name instead):\n" + string.Join("\n", bad));
    }

    [Fact] // S17-19 control: planted calls are found (extension and static forms, LogWarning, a member access); the error-type form, a message-only call, a commented call and an EventId are not
    public void S17_19_Control_GivenPlanted_WhenScanned_ThenDetected()
    {
        Assert.Single(ExceptionLogs("""log.LogError(ex, "Job failed for organization {OrgId}", org);"""));
        Assert.Single(ExceptionLogs("""_logger.LogWarning(e, "Mail to {To} failed", to);"""));
        Assert.Single(ExceptionLogs("""log.LogError(x.InnerException, "inner");"""));
        Assert.Single(ExceptionLogs("""Microsoft.Extensions.Logging.LoggerExtensions.LogError(log, e, "The flag observer {Observer} failed", o);"""));
        Assert.Single(ExceptionLogs("log.LogError(\n    ex,\n    \"multi-line\");"));
        Assert.Empty(ExceptionLogs("""log.LogError("Import draft expiry failed for organization {OrgId}: {ErrorType}", org, ex.GetType().Name);"""));
        Assert.Empty(ExceptionLogs("""Microsoft.Extensions.Logging.LoggerExtensions.LogError(log, "failed: {Type}", e.GetType().Name);"""));
        Assert.Empty(ExceptionLogs("""log.LogInformation(ex, "not a warning or error");"""));
        Assert.Empty(ExceptionLogs("""// log.LogError(ex, "commented out");"""));
        Assert.Empty(ExceptionLogs("""log.LogWarning(EventIds.Retry, "retry {N}", n);"""));
    }
}
