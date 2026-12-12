using System.Text.RegularExpressions;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 18 Gate 4 code review round 1 (CR1), structural layer. QA, red first; the Developer fixes afterwards.
/// CR1-2  bootstrap-managed: when a step fails AND the REVOKE of ww_owner in the cleanup fails, BOTH errors are reported (the in-flight
///        exception is captured in a catch and the AggregateException is built from it and the revoke error).
/// CR1-3  Azure install scripts (RE-SPECIFIED after the Developer's azure-cli source research: `az containerapp job start` with any
///        override flag builds a NEW container from the flags alone, replacing env and naming it after the job, not 'tools'; --args is
///        nargs='*', so a bare "--create-database" is parsed as an az option). Each tools step is TWO commands: `az containerapp job update
///        --container-name tools --args <ONE value>` (patches only args of the stored job), then `az containerapp job start` with NO
///        override flags; the printed bootstrap-admin hint does the same and resets with --args bootstrap-verify. The tools job command is
///        [ 'sh', '-c', '... exec dotnet /app/tools/Wrenchwell.Tools.dll $1 ...', 'tools' ] with args [ 'bootstrap-verify' ]: the whole
///        command line is one value split by the shell. An earlier CR1-3 draft (--env-vars WW_TOOLS_ARGS on start) is withdrawn; its form
///        is now a negative control. CR1-3 SUPERSEDES Run18Gate4KitTests.G4_D9 (separate --args values), which is left as is; the
///        Developer discloses that amendment.
/// CR1-4  containerapps.bicep: no container has two env entries with the same name (the shared appEnv expanded through concat); the tools
///        job has exactly one WW_Storage__AzureBlob__ManagedIdentityClientId, the tools identity's client id.
/// CR1-5  scripts/ops/lib/common.sh missing_files: the stored-file query skips rows whose content retention cleared (content_cleared_at IS NULL).
/// Every scanner is a static method answering its problems (empty = fine) with planted controls: a "bad" text it must report (today's form)
/// and a "good" text it must pass. Helpers are reused from Run18Gate4KitTests (ManagedRegion, CodeLines, BicepResources) and
/// Run18RoundR3KitTests / Run18RoundR4KitTests (Blocks, N, NoComments), never copied.
/// </summary>
public sealed class Run18Gate4ReviewTests
{
    private static string RepoRoot => Path.GetDirectoryName(RepoPaths.Backend)!;

    private static string Read(params string[] parts)
    {
        var path = Path.Combine([RepoRoot, .. parts]);
        Assert.True(File.Exists(path), $"{string.Join('/', parts)} exists");
        return Run18RoundR4KitTests.N(File.ReadAllText(path));
    }

    private static string Problems(List<string> p) => p.Count == 0 ? "(none)" : string.Join("; ", p);

    // ============================================================================ shared text helpers

    /// <summary>The text from <paramref name="open"/> (an opening bracket) to its matching close, inclusive; quotes '...' and "..." skipped.</summary>
    internal static string Balanced(string s, int open)
    {
        var close = s[open] switch { '(' => ')', '[' => ']', '{' => '}', _ => throw new ArgumentException("not a bracket") };
        var opener = s[open];
        var depth = 0;
        for (var i = open; i < s.Length; i++)
        {
            var c = s[i];
            if (c is '\'' or '"')
            {
                var end = s.IndexOf(c, i + 1);
                if (end < 0) return s[open..];
                i = end;
                continue;
            }

            if (c == opener) depth++;
            else if (c == close && --depth == 0) return s[open..(i + 1)];
        }

        return s[open..];
    }

    /// <summary>Top-level comma-separated parts of a bracket's inner text (quotes and nested brackets respected).</summary>
    internal static List<string> SplitTop(string inner)
    {
        var parts = new List<string>();
        var depth = 0;
        var start = 0;
        for (var i = 0; i < inner.Length; i++)
        {
            var c = inner[i];
            if (c is '\'' or '"')
            {
                var end = inner.IndexOf(c, i + 1);
                if (end < 0) break;
                i = end;
                continue;
            }

            if (c is '(' or '[' or '{') depth++;
            else if (c is ')' or ']' or '}') depth--;
            else if (c == ',' && depth == 0)
            {
                parts.Add(inner[start..i].Trim());
                start = i + 1;
            }
        }

        parts.Add(inner[start..].Trim());
        return [.. parts.Where(p => p.Length > 0)];
    }

    // ============================================================================ CR1-2 both errors reported

    internal static List<string> BothErrorsProblems(string setup)
    {
        var region = Run18Gate4KitTests.ManagedRegion(setup);
        if (region.Length == 0) return ["DatabaseSetup.BootstrapManagedAsync not found"];
        // line comments out (an apostrophe in a comment would confuse the bracket matching)
        region = Regex.Replace(Regex.Replace(region, @"(?m)^\s*//.*$", string.Empty), @"(?m)\s//\s.*$", string.Empty);
        var problems = new List<string>();

        // a catch that captures the in-flight exception: catch (Exception ex) [when (...)] { failure = ex; ... } (or ExceptionDispatchInfo.Capture(ex))
        var captured = new List<string>();
        foreach (Match m in Regex.Matches(region, @"catch\s*\(\s*(?:System\.)?Exception\s+(\w+)\s*\)(?:\s*when\s*\([^{]*\))?\s*\{"))
        {
            var body = Balanced(region, m.Index + m.Length - 1);
            var v = Regex.Escape(m.Groups[1].Value);
            foreach (Match a in Regex.Matches(body, $@"\b(\w+)\s*=\s*(?:(?:System\.Runtime\.ExceptionServices\.)?ExceptionDispatchInfo\.Capture\(\s*)?{v}\b"))
                captured.Add(a.Groups[1].Value);
        }

        if (captured.Count == 0) problems.Add("BootstrapManagedAsync has no catch (Exception x) that keeps the in-flight exception (failure = x); the finally cannot report it");

        var revoke = region.IndexOf("REVOKE ww_owner", StringComparison.Ordinal);
        if (revoke < 0) return [.. problems, "BootstrapManagedAsync does not revoke ww_owner"];
        var revokeVars = Regex.Matches(region[revoke..], @"catch\s*\(\s*[\w.]+\s+(\w+)\s*\)").Select(m => m.Groups[1].Value).Except(captured).ToList();
        if (revokeVars.Count == 0) problems.Add("the REVOKE of ww_owner has no catch naming its error");

        var aggregates = Regex.Matches(region, @"new\s+(?:System\.)?AggregateException\s*\(").Select(m => Balanced(region, m.Index + m.Length - 1)).ToList();
        if (aggregates.Count == 0) problems.Add("no AggregateException is built");
        else if (!aggregates.Any(args =>
                     captured.Any(c => Regex.IsMatch(args, $@"\b{Regex.Escape(c)}\b")) && revokeVars.Any(r => Regex.IsMatch(args, $@"\b{Regex.Escape(r)}\b"))))
        {
            problems.Add("no AggregateException is built from BOTH the captured failure and the revoke error (the in-flight exception is discarded when the revoke fails): "
                + string.Join(" | ", aggregates.Select(a => Regex.Replace(a, @"\s+", " ")[..Math.Min(120, Regex.Replace(a, @"\s+", " ").Length)])));
        }

        return problems;
    }

    private const string PlantedBothBad = """
        public static class DatabaseSetup
        {
            public static async Task BootstrapManagedAsync(DatabaseOptions db, bool createDatabase, CancellationToken ct = default)
            {
                await ExecAsync(conn, $"GRANT ww_owner TO {Ident(self)} WITH SET TRUE, INHERIT FALSE", ct);
                try
                {
                    await ExecAsync(conn, "SET ROLE ww_owner", ct);
                }
                finally
                {
                    try { await ExecAsync(conn, "RESET ROLE", CancellationToken.None); } catch (NpgsqlException) { }
                    try
                    {
                        await ExecAsync(conn, $"REVOKE ww_owner FROM {Ident(self)}", CancellationToken.None);
                    }
                    catch (Exception revokeError) when (revokeError is NpgsqlException or InvalidOperationException)
                    {
                        throw new AggregateException(
                            $"The administrator's ww_owner membership may remain (the revoke failed); run bootstrap-managed again or REVOKE ww_owner FROM {self}.",
                            revokeError);
                    }
                }
            }
        }
        """;

    // captured, but the aggregate still carries only the revoke error
    private const string PlantedBothBadCapturedUnused = """
        public static class DatabaseSetup
        {
            public static async Task BootstrapManagedAsync(DatabaseOptions db, bool createDatabase, CancellationToken ct = default)
            {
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
                    try
                    {
                        await ExecAsync(conn, $"REVOKE ww_owner FROM {Ident(self)}", CancellationToken.None);
                    }
                    catch (NpgsqlException revokeError)
                    {
                        throw new AggregateException("the ww_owner membership may remain", revokeError);
                    }
                }
            }
        }
        """;

    private const string PlantedBothGood = """
        public static class DatabaseSetup
        {
            public static async Task BootstrapManagedAsync(DatabaseOptions db, bool createDatabase, CancellationToken ct = default)
            {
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
                    catch (Exception revokeError) when (revokeError is NpgsqlException or InvalidOperationException)
                    {
                        const string what = "The administrator's ww_owner membership may remain (the revoke failed)";
                        throw failure is null ? new AggregateException(what, revokeError) : new AggregateException(what, failure, revokeError);
                    }
                }
            }
        }
        """;

    private const string PlantedBothGoodDispatch = """
        public static class DatabaseSetup
        {
            public static async Task BootstrapManagedAsync(DatabaseOptions db, bool createDatabase, CancellationToken ct = default)
            {
                ExceptionDispatchInfo? failure = null;
                try
                {
                    await ExecAsync(conn, "SET ROLE ww_owner", ct);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    failure = ExceptionDispatchInfo.Capture(ex);
                    throw;
                }
                finally
                {
                    try
                    {
                        await ExecAsync(conn, $"REVOKE ww_owner FROM {Ident(self)}", CancellationToken.None);
                    }
                    catch (NpgsqlException revokeFailed)
                    {
                        throw new AggregateException("the ww_owner membership may remain", new[] { failure!.SourceException, revokeFailed });
                    }
                }
            }
        }
        """;

    [Fact] // CR1-2: bootstrap-managed keeps the in-flight exception and reports it TOGETHER with a failed REVOKE (AggregateException of both)
    public void CR1_2_GivenDatabaseSetup_WhenScanned_ThenFailedRevokeReportsBothErrors()
    {
        var p = BothErrorsProblems(Read("backend", "src", "Wrenchwell.Data", "Setup", "DatabaseSetup.cs"));
        Assert.True(p.Count == 0, Problems(p));
    }

    [Fact] // CR1-2 controls
    public void CR1_2_Control_GivenPlantedRegions_WhenScanned_ThenBadReportedGoodPassed()
    {
        Assert.NotEmpty(BothErrorsProblems(PlantedBothBad));
        Assert.NotEmpty(BothErrorsProblems(PlantedBothBadCapturedUnused));
        Assert.Equal("(none)", Problems(BothErrorsProblems(PlantedBothGood)));
        Assert.Equal("(none)", Problems(BothErrorsProblems(PlantedBothGoodDispatch)));
    }

    // ============================================================================ CR1-3 tools arguments: job update --args ONE value, then a plain job start

    private static readonly Regex AzJob = new(@"containerapp\s+job\s+(start|update)\b|'containerapp'\s*,\s*'job'\s*,\s*'(start|update)'");

    private static readonly HashSet<string> KnownUpdateOptions = new(StringComparer.Ordinal)
    {
        "-o", "--output", "-n", "--name", "-g", "--resource-group", "--container-name", "--only-show-errors", "--subscription",
    };

    /// <summary>Each `containerapp job start|update` occurrence (CLI or ps1 array form) as (verb, text up to the next occurrence, code line?, plan line?).</summary>
    internal static List<(string Verb, string Text, bool Code, bool Plan)> JobSegments(string script)
    {
        var segments = new List<(string, string, bool, bool)>();
        foreach (var line in script.Split('\n'))
        {
            var code = Run18Gate4KitTests.CodeLines(line).Count == 1;
            var plan = Regex.IsMatch(line, @"^\s*(Plan|plan)\s");
            var ms = AzJob.Matches(line);
            for (var k = 0; k < ms.Count; k++)
            {
                var end = k + 1 < ms.Count ? ms[k + 1].Index : line.Length;
                var verb = ms[k].Groups[1].Success ? ms[k].Groups[1].Value : ms[k].Groups[2].Value;
                segments.Add((verb, line[ms[k].Index..end], code, plan));
            }
        }

        return segments;
    }

    /// <summary>The single --args value of a job update segment (quotes removed), or a problem when it is not exactly one value.</summary>
    internal static (string? Value, string? Problem) ArgsValue(string seg, bool code)
    {
        var arr = Regex.Match(seg, @"'--args'\s*(.*)$");
        if (arr.Success)
        {
            var a = Regex.Match(arr.Groups[1].Value, @"^,\s*(?<v>'[^']*'|""[^""]*""|\$\w+(?:\.\w+)*)\s*(?<after>.*)$");
            if (!a.Success) return (null, "the --args value is not one literal or one variable");
            if (!Regex.IsMatch(a.Groups["after"].Value, @"^(\)|,\s*'-|$)")) return (null, "more than one value follows --args");
            return (a.Groups["v"].Value.Trim('\'', '"'), null);
        }

        var cli = Regex.Match(seg, @"--args\s+(.*)$");
        if (!cli.Success) return (null, "--args has no value");
        var m = Regex.Match(cli.Groups[1].Value, @"^(?:`""(?<v>.*?)`""|\\""(?<v>.*?)\\""|""(?<v>[^""]*)""|'(?<v>[^']*)'|(?<v>[^\s'""`]+))(?<after>.*)$");
        if (!m.Success) return (null, "the --args value is not one token");
        var next = m.Groups["after"].Value.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? string.Empty;
        if (!code && next is "\"" or "'") next = string.Empty; // a printed hint: the closing quote of the echo / Write-Output string
        if (next.StartsWith('-') && !KnownUpdateOptions.Contains(next)) return (null, $"a second argument {next} follows the --args value (az takes it as its own option)");
        if (next.StartsWith('"') || next.StartsWith('\'') || next.StartsWith("\\\"", StringComparison.Ordinal) || next.StartsWith("`\"", StringComparison.Ordinal))
            return (null, "a second quoted value follows the --args value");
        if (code && next.Length > 0 && !next.StartsWith('-') && !Regex.IsMatch(next, @"^(\|\||&&|;|\)|\|)"))
            return (null, $"a second value {next} follows the --args value");
        return (m.Groups["v"].Value, null);
    }

    internal static List<string> ToolsArgsProblems(string script, string name)
    {
        var problems = new List<string>();
        static string Cut(string l) => l.Trim()[..Math.Min(90, l.Trim().Length)];
        var segs = JobSegments(script);

        // a job start never overrides the template (az builds a NEW container from the override flags: env REPLACED, wrong container name)
        foreach (var s in segs.Where(s => s.Verb == "start"))
        {
            var o = Regex.Match(s.Text, @"--(args|env-vars|command|image|container-name)\b");
            if (o.Success) problems.Add($"{name}: a job start carries the override flag {o.Value} (start must have no --args/--env-vars/--command/--image/--container-name): {Cut(s.Text)}");
        }

        // every job update with --args names the container tools and passes ONE value that does not start with "-"
        var updates = new List<(string Value, bool Code)>();
        foreach (var s in segs.Where(s => s.Verb == "update" && Regex.IsMatch(s.Text, @"--args\b")))
        {
            if (!Regex.IsMatch(s.Text, @"--container-name['""]?\s*,?\s*['""]?tools\b")) problems.Add($"{name}: a job update --args does not name --container-name tools: {Cut(s.Text)}");
            var (value, problem) = ArgsValue(s.Text, s.Code);
            if (problem is not null) problems.Add($"{name}: {problem}: {Cut(s.Text)}");
            else if (value!.StartsWith('-')) problems.Add($"{name}: the --args value starts with \"-\": {Cut(s.Text)}");
            else updates.Add((value, s.Code));
        }

        if (!segs.Any(s => s.Code && s.Verb == "update" && Regex.IsMatch(s.Text, @"--args\b"))) problems.Add($"{name}: no az containerapp job update --container-name tools --args <step> for the tools steps");
        if (!segs.Any(s => s.Code && s.Verb == "start")) problems.Add($"{name}: no az containerapp job start for the tools steps");

        var codeText = string.Join("\n", Run18Gate4KitTests.CodeLines(script));
        if (!Regex.IsMatch(codeText, @"['""]bootstrap-managed\s+--create-database['""]")) problems.Add($"{name}: no tools step 'bootstrap-managed --create-database' as ONE value");
        if (!Regex.IsMatch(codeText, @"\bmigrate\b")) problems.Add($"{name}: no tools step migrate");
        if (!Regex.IsMatch(codeText, @"\bbootstrap-verify\b")) problems.Add($"{name}: no tools step bootstrap-verify");

        // the printed first-administrator hint: update --args "bootstrap-admin ...", a plain start, then reset --args bootstrap-verify
        if (!updates.Any(u => !u.Code && u.Value.StartsWith("bootstrap-admin", StringComparison.Ordinal)))
            problems.Add($"{name}: the printed hint has no job update --container-name tools --args \"bootstrap-admin ...\"");
        if (!segs.Any(s => !s.Code && !s.Plan && s.Verb == "start")) problems.Add($"{name}: the printed hint has no job start");
        if (!updates.Any(u => !u.Code && u.Value == "bootstrap-verify")) problems.Add($"{name}: the printed hint does not reset the job with --args bootstrap-verify");
        return problems;
    }

    internal static List<string> ToolsCommandProblems(string containerapps)
    {
        var job = Run18Gate4KitTests.BicepResources(containerapps).FirstOrDefault(r => r.Type == "Microsoft.App/jobs");
        if (job is null) return ["containerapps.bicep: no tools job (Microsoft.App/jobs)"];
        var body = Run18RoundR4KitTests.NoComments(job.Body);
        var cmd = Regex.Match(body, @"\bcommand:\s*\[");
        if (!cmd.Success) return ["containerapps.bicep: the tools job container has no command"];
        var text = Balanced(body, cmd.Index + cmd.Length - 1);
        var flat = Regex.Replace(text, @"\s+", " ");
        var problems = new List<string>();
        if (!Regex.IsMatch(text, @"\[\s*'sh'\s*,\s*'-c'\s*,")) problems.Add($"containerapps.bicep: the tools job command is not [ 'sh', '-c', ... ]: {flat}");
        if (!text.Contains("exec dotnet /app/tools/Wrenchwell.Tools.dll", StringComparison.Ordinal)) problems.Add($"containerapps.bicep: the tools job command does not exec dotnet /app/tools/Wrenchwell.Tools.dll: {flat}");
        if (!Regex.IsMatch(text, @"\$1\b|\$\{1\}")) problems.Add($"containerapps.bicep: the tools job command does not read the one args value ($1): {flat}");
        var args = Regex.Match(body, @"\bargs:\s*\[\s*'([^']*)'\s*\]");
        if (!args.Success || args.Groups[1].Value.StartsWith('-')) problems.Add("containerapps.bicep: the tools job has no single default args value (e.g. [ 'bootstrap-verify' ])");
        return problems;
    }

    // today's forms
    private const string PlantedPs1Bad = """
            foreach ($step in @(@('bootstrap-managed', '--create-database'), @('migrate'), @('bootstrap-verify'))) {
                Write-Output "tools: $($step -join ' ')"
                Az (@('containerapp', 'job', 'start', '--name', $apps.toolsJobName.value, '--resource-group', $ResourceGroup, '--args') + $step + @('-o', 'none'))
            }
            Write-Output "  First administrator: az containerapp job start --name $($apps.toolsJobName.value) --resource-group $ResourceGroup --args bootstrap-admin --org <code> --org-name <name>"
        """;

    private const string PlantedShBad = """
        run_tools() {
          echo "tools: $*"
          az containerapp job start --name "$JOB" --resource-group "$RG" --args "$@" -o none || fail "tools $1"
        }
        run_tools bootstrap-managed --create-database
        run_tools migrate
        run_tools bootstrap-verify
        echo "  First administrator: az containerapp job start --name $JOB --resource-group $RG --args bootstrap-admin --org <code> --org-name <name>"
        """;

    // the superseded env-var design: an override on start (az replaces the container's env)
    private const string PlantedShEnvVarsOnStart = """
        run_tools() {
          echo "tools: $1"
          az containerapp job start --name "$JOB" --resource-group "$RG" --env-vars "WW_TOOLS_ARGS=$1" -o none || fail "tools $1"
        }
        run_tools "bootstrap-managed --create-database"
        run_tools migrate
        run_tools bootstrap-verify
        """;

    // a start with a plain --args literal (still an override on start)
    private const string PlantedShArgsOnStart = """
        az containerapp job update --name "$JOB" --resource-group "$RG" --container-name tools --args "bootstrap-managed --create-database" -o none || fail x
        az containerapp job start --name "$JOB" --resource-group "$RG" --args migrate -o none || fail x
        az containerapp job start --name "$JOB" --resource-group "$RG" -o none || fail x
        run_tools bootstrap-verify
        """;

    // update forms that are still wrong: no --container-name; two values; a ps1 array concatenation
    private const string PlantedUpdateBad = """
        az containerapp job update --name "$JOB" --resource-group "$RG" --args "$1" -o none || fail x
        az containerapp job update --name "$JOB" --resource-group "$RG" --container-name tools --args bootstrap-managed --create-database -o none || fail x
            Az (@('containerapp', 'job', 'update', '--name', $job, '--resource-group', $ResourceGroup, '--container-name', 'tools', '--args') + $step + @('-o', 'none'))
        az containerapp job start --name "$JOB" --resource-group "$RG" -o none || fail x
        """;

    private const string PlantedPs1Good = """
            foreach ($step in @('bootstrap-managed --create-database', 'migrate', 'bootstrap-verify')) {
                Write-Output "tools: $step"
                Az @('containerapp', 'job', 'update', '--name', $job, '--resource-group', $ResourceGroup, '--container-name', 'tools', '--args', $step, '-o', 'none')
                Az @('containerapp', 'job', 'start', '--name', $job, '--resource-group', $ResourceGroup, '-o', 'none')
            }
            Write-Output "  First administrator: az containerapp job update --name $job --resource-group $ResourceGroup --container-name tools --args `"bootstrap-admin --org <code> --org-name '<name>' --time-zone <zone> --email <you> --link-file /data/keys/first-admin-link.txt`""
            Write-Output "    then: az containerapp job start --name $job --resource-group $ResourceGroup"
            Write-Output "    then reset: az containerapp job update --name $job --resource-group $ResourceGroup --container-name tools --args bootstrap-verify"
        """;

    private const string PlantedShGood = """
        run_tools() {
          echo "tools: $1"
          az containerapp job update --name "$JOB" --resource-group "$RG" --container-name tools --args "$1" -o none || fail "tools $1"
          az containerapp job start --name "$JOB" --resource-group "$RG" -o none || fail "tools $1"
        }
        run_tools "bootstrap-managed --create-database"
        run_tools migrate
        run_tools bootstrap-verify
        echo "  First administrator: az containerapp job update --name $JOB --resource-group $RG --container-name tools --args \"bootstrap-admin --org <code> --org-name '<name>' --time-zone <zone> --email <you> --link-file /data/keys/first-admin-link.txt\""
        echo "    then: az containerapp job start --name $JOB --resource-group $RG"
        echo "    then reset: az containerapp job update --name $JOB --resource-group $RG --container-name tools --args bootstrap-verify"
        """;

    private const string PlantedJobBad = """
        resource tools 'Microsoft.App/jobs@2024-03-01' = {
          name: '${namePrefix}-tools'
          properties: {
            template: {
              containers: [ {
                name: 'tools'
                command: [ 'dotnet', '/app/tools/Wrenchwell.Tools.dll' ]
                args: [ 'bootstrap-verify' ]
              } ]
            }
          }
        }
        """;

    // the superseded env-var design: sh -c but reading WW_TOOLS_ARGS, not $1
    private const string PlantedJobBadEnvVar = """
        resource tools 'Microsoft.App/jobs@2024-03-01' = {
          name: '${namePrefix}-tools'
          properties: {
            template: {
              containers: [ {
                name: 'tools'
                command: [ 'sh', '-c', 'exec dotnet /app/tools/Wrenchwell.Tools.dll $WW_TOOLS_ARGS' ]
                args: [ 'bootstrap-verify' ]
              } ]
            }
          }
        }
        """;

    private const string PlantedJobGood = """
        resource tools 'Microsoft.App/jobs@2024-03-01' = {
          name: '${namePrefix}-tools'
          properties: {
            template: {
              containers: [ {
                name: 'tools'
                command: [ 'sh', '-c', 'set -f; eval "exec dotnet /app/tools/Wrenchwell.Tools.dll $1"', 'tools' ]
                args: [ 'bootstrap-verify' ]
              } ]
            }
          }
        }
        """;

    [Fact] // CR1-3 (re-specified): each tools step is job update --container-name tools --args <ONE value> then a job start with no override flags; same for the printed bootstrap-admin hint (supersedes G4_D9)
    public void CR1_3_GivenAzureInstallScripts_WhenScanned_ThenToolsStepIsUpdateOneArgsThenPlainStart()
    {
        var p = ToolsArgsProblems(Read("deploy", "azure", "install.ps1"), "install.ps1")
            .Concat(ToolsArgsProblems(Read("deploy", "azure", "install.sh"), "install.sh")).ToList();
        Assert.True(p.Count == 0, Problems(p));
    }

    [Fact] // CR1-3 (re-specified): the tools job command is [ 'sh', '-c', '... exec dotnet /app/tools/Wrenchwell.Tools.dll $1 ...', ... ] with one default args value
    public void CR1_3_GivenContainerAppsBicep_WhenScanned_ThenToolsCommandSplitsOneArgsValue()
    {
        var p = ToolsCommandProblems(Read("deploy", "azure", "modules", "containerapps.bicep"));
        Assert.True(p.Count == 0, Problems(p));
    }

    [Fact] // CR1-3 controls
    public void CR1_3_Control_GivenPlantedScriptsAndJob_WhenScanned_ThenBadReportedGoodPassed()
    {
        var ps1Bad = ToolsArgsProblems(PlantedPs1Bad, "bad ps1");
        Assert.Contains(ps1Bad, p => p.Contains("override flag --args", StringComparison.Ordinal));
        Assert.Contains(ps1Bad, p => p.Contains("no az containerapp job update", StringComparison.Ordinal));
        var shBad = ToolsArgsProblems(PlantedShBad, "bad sh");
        Assert.Contains(shBad, p => p.Contains("override flag --args", StringComparison.Ordinal));
        Assert.Contains(shBad, p => p.Contains("as ONE value", StringComparison.Ordinal));
        Assert.Contains(ToolsArgsProblems(PlantedShEnvVarsOnStart, "env-vars on start"), p => p.Contains("override flag --env-vars", StringComparison.Ordinal));
        Assert.Contains(ToolsArgsProblems(PlantedShArgsOnStart, "args on start"), p => p.Contains("override flag --args", StringComparison.Ordinal));
        var upd = ToolsArgsProblems(PlantedUpdateBad, "bad update");
        Assert.Contains(upd, p => p.Contains("--container-name tools", StringComparison.Ordinal) && p.Contains("\"$1\"", StringComparison.Ordinal));
        Assert.Contains(upd, p => p.Contains("second argument --create-database", StringComparison.Ordinal));
        Assert.Contains(upd, p => p.Contains("not one literal or one variable", StringComparison.Ordinal));
        Assert.Equal("(none)", Problems(ToolsArgsProblems(PlantedPs1Good, "good ps1")));
        Assert.Equal("(none)", Problems(ToolsArgsProblems(PlantedShGood, "good sh")));
        Assert.NotEmpty(ToolsCommandProblems(PlantedJobBad));
        Assert.Contains(ToolsCommandProblems(PlantedJobBadEnvVar), p => p.Contains("($1)", StringComparison.Ordinal));
        Assert.Equal("(none)", Problems(ToolsCommandProblems(PlantedJobGood)));
    }

    // ============================================================================ CR1-4 no duplicate env names per container

    /// <summary>The (name, value) env entries of a Bicep env expression: array literals, concat/union of parts, and top-level vars (recursively).</summary>
    internal static List<(string Name, string Value)> EnvEntries(string bicep, string expr, List<string> problems, int depth = 0)
    {
        expr = expr.Trim();
        if (depth > 8)
        {
            problems.Add("env expression nests too deeply");
            return [];
        }

        var fn = Regex.Match(expr, @"^(concat|union)\s*\(");
        if (fn.Success)
        {
            var call = Balanced(expr, fn.Length - 1);
            return [.. SplitTop(call[1..^1]).SelectMany(a => EnvEntries(bicep, a, problems, depth + 1))];
        }

        if (expr.StartsWith('['))
        {
            var arr = Balanced(expr, 0);
            var entries = new List<(string, string)>();
            for (var i = 0; i < arr.Length; i++)
            {
                if (arr[i] != '{') continue;
                var obj = Balanced(arr, i);
                i += obj.Length - 1;
                var n = Regex.Match(obj, @"\bname:\s*'([^']*)'");
                var v = Regex.Match(obj, @"\b(value|secretRef):\s*([^,}\n]+)");
                if (n.Success) entries.Add((n.Groups[1].Value, v.Success ? v.Groups[2].Value.Trim() : string.Empty));
            }

            return entries;
        }

        var id = Regex.Match(expr, @"^(\w+)\b(?!\s*\()");
        if (id.Success)
        {
            var block = Run18RoundR3KitTests.Blocks(bicep).FirstOrDefault(b => Regex.IsMatch(b.Header, $@"^var\s+{Regex.Escape(id.Groups[1].Value)}\s*="));
            if (block.Body is null)
            {
                problems.Add($"env var {id.Groups[1].Value} not found");
                return [];
            }

            var body = Run18RoundR4KitTests.NoComments(block.Body);
            return EnvEntries(bicep, body[(body.IndexOf('=') + 1)..], problems, depth + 1);
        }

        problems.Add($"env expression not understood (read it by hand): {Regex.Replace(expr, @"\s+", " ")[..Math.Min(80, Regex.Replace(expr, @"\s+", " ").Length)]}");
        return [];
    }

    /// <summary>Per container of every container app and job: (resource, container name, env entries).</summary>
    internal static List<(string Resource, string Container, List<(string Name, string Value)> Env)> ContainerEnvs(string bicep, List<string> problems)
    {
        var found = new List<(string, string, List<(string, string)>)>();
        foreach (var r in Run18Gate4KitTests.BicepResources(bicep).Where(r => r.Type is "Microsoft.App/containerApps" or "Microsoft.App/jobs"))
        {
            var body = Run18RoundR4KitTests.NoComments(r.Body);
            var containers = Regex.Match(body, @"\bcontainers:\s*\[");
            if (!containers.Success)
            {
                problems.Add($"{r.Symbol}: no containers");
                continue;
            }

            var list = Balanced(body, containers.Index + containers.Length - 1);
            for (var i = 1; i < list.Length; i++)
            {
                if (list[i] != '{') continue;
                var container = Balanced(list, i);
                i += container.Length - 1;
                var name = Regex.Match(container, @"\bname:\s*'([^']*)'") is { Success: true } nm ? nm.Groups[1].Value : "?";
                var env = Regex.Match(container, @"(?<![\w.])env:\s*");
                found.Add((r.Symbol, name, env.Success ? EnvEntries(bicep, container[(env.Index + env.Length)..], problems) : []));
            }
        }

        return found;
    }

    internal static List<string> DuplicateEnvProblems(string bicep)
    {
        var problems = new List<string>();
        var envs = ContainerEnvs(bicep, problems);
        foreach (var (resource, container, env) in envs)
        {
            foreach (var dup in env.GroupBy(e => e.Name, StringComparer.Ordinal).Where(g => g.Count() > 1))
                problems.Add($"{resource}/{container}: env {dup.Key} appears {dup.Count()} times ({string.Join(", ", dup.Select(d => d.Value))})");
        }

        const string Mi = "WW_Storage__AzureBlob__ManagedIdentityClientId";
        void Expect(string symbol, string value)
        {
            var c = envs.Where(e => e.Resource == symbol).ToList();
            if (c.Count == 0)
            {
                problems.Add($"no {symbol} container");
                return;
            }

            foreach (var (_, container, env) in c)
            {
                var mi = env.Where(e => e.Name == Mi).ToList();
                if (mi.Count != 1 || mi[0].Value != value)
                    problems.Add($"{symbol}/{container}: expected exactly one {Mi} = {value}, found [{string.Join(", ", mi.Select(m => m.Value))}]");
            }
        }

        Expect("tools", "toolsIdentityClientId");
        // guard: moving the setting out of the shared list must not lose it for the API and Worker (their own identity)
        Expect("api", "identityClientId");
        Expect("worker", "identityClientId");
        return problems;
    }

    private const string PlantedEnvBad = """
        param identityClientId string
        param toolsIdentityClientId string
        var appEnv = [
          { name: 'WW_Db__Host', value: dbHost }
          { name: 'WW_Storage__AzureBlob__ManagedIdentityClientId', value: identityClientId }
          { name: 'WW_Notifications__PublicBaseUrl', value: publicUrl }
        ]

        resource api 'Microsoft.App/containerApps@2024-03-01' = {
          name: '${namePrefix}-api'
          properties: {
            template: {
              containers: [ {
                name: 'api'
                env: concat(appEnv, [
                  { name: 'WW_Web__SecureCookies', value: 'true' }
                ])
              } ]
            }
          }
        }

        resource worker 'Microsoft.App/containerApps@2024-03-01' = {
          name: '${namePrefix}-worker'
          properties: {
            template: {
              containers: [ {
                name: 'worker'
                env: concat(appEnv, [ { name: 'WW_Jobs__IntervalSeconds', value: '30' } ])
              } ]
            }
          }
        }

        resource tools 'Microsoft.App/jobs@2024-03-01' = {
          name: '${namePrefix}-tools'
          properties: {
            template: {
              containers: [ {
                name: 'tools'
                env: concat(appEnv, [
                  { name: 'WW_Storage__AzureBlob__ManagedIdentityClientId', value: toolsIdentityClientId }
                  { name: 'WW_Db__OwnerPasswordFile', value: '/run/secrets/ww-owner-password' }
                ])
              } ]
            }
          }
        }
        """;

    private const string PlantedEnvGood = """
        param identityClientId string
        param toolsIdentityClientId string
        // shared settings (no identity)
        var sharedEnv = [
          { name: 'WW_Db__Host', value: dbHost }
          { name: 'WW_Notifications__PublicBaseUrl', value: publicUrl }
        ]
        var appEnv = concat(sharedEnv, [ { name: 'WW_Storage__AzureBlob__ManagedIdentityClientId', value: identityClientId } ])

        resource api 'Microsoft.App/containerApps@2024-03-01' = {
          name: '${namePrefix}-api'
          properties: {
            template: {
              containers: [ {
                name: 'api'
                env: concat(appEnv, [
                  { name: 'WW_Web__SecureCookies', value: 'true' }
                ])
              } ]
            }
          }
        }

        resource worker 'Microsoft.App/containerApps@2024-03-01' = {
          name: '${namePrefix}-worker'
          properties: {
            template: {
              containers: [ {
                name: 'worker'
                env: concat(appEnv, [ { name: 'WW_Jobs__IntervalSeconds', value: '30' } ])
              } ]
            }
          }
        }

        resource web 'Microsoft.App/containerApps@2024-03-01' = {
          name: '${namePrefix}-web'
          properties: {
            template: {
              containers: [ {
                name: 'web'
                env: [
                  { name: 'WW_TLS_MODE', value: 'edge' }
                  { name: 'WW_EDGE_KEY', secretRef: 'edge-key' }
                ]
              } ]
            }
          }
        }

        resource tools 'Microsoft.App/jobs@2024-03-01' = {
          name: '${namePrefix}-tools'
          properties: {
            template: {
              containers: [ {
                name: 'tools'
                env: concat(sharedEnv, [
                  { name: 'WW_Storage__AzureBlob__ManagedIdentityClientId', value: toolsIdentityClientId }
                  { name: 'WW_Db__OwnerPasswordFile', value: '/run/secrets/ww-owner-password' }
                ])
              } ]
            }
          }
        }
        """;

    [Fact] // CR1-4: no container in containerapps.bicep has two env entries with one name; the tools job has exactly one managed identity client id, the tools identity's
    public void CR1_4_GivenContainerAppsBicep_WhenEnvExpanded_ThenNoDuplicateNamesAndToolsIdentityOnce()
    {
        var p = DuplicateEnvProblems(Read("deploy", "azure", "modules", "containerapps.bicep"));
        Assert.True(p.Count == 0, Problems(p));
    }

    [Fact] // CR1-4 controls
    public void CR1_4_Control_GivenPlantedBicep_WhenScanned_ThenBadReportedGoodPassed()
    {
        var bad = DuplicateEnvProblems(PlantedEnvBad);
        Assert.Contains(bad, p => p.StartsWith("tools/tools: env WW_Storage__AzureBlob__ManagedIdentityClientId appears 2 times", StringComparison.Ordinal));
        Assert.DoesNotContain(bad, p => p.StartsWith("api/", StringComparison.Ordinal) || p.StartsWith("worker/", StringComparison.Ordinal));
        Assert.Equal("(none)", Problems(DuplicateEnvProblems(PlantedEnvGood)));

        // a duplicate inside one literal list is found too
        var problems = new List<string>();
        Assert.Equal(2, EnvEntries(PlantedEnvGood, "[\n  { name: 'A', value: 'x' }\n  { name: 'A', value: 'y' }\n]", problems).Count(e => e.Name == "A"));
        Assert.Empty(problems);
    }

    // ============================================================================ CR1-5 missing_files skips retention-cleared rows

    internal static List<string> MissingFilesProblems(string commonSh)
    {
        var fn = Regex.Match(commonSh, @"(?ms)^missing_files\(\)\s*\{\n(.*?)^\}");
        if (!fn.Success) return ["common.sh: no missing_files() function"];
        var sql = Run18RoundR4KitTests.NoComments(fn.Groups[1].Value).Split('\n').Where(l => l.Contains("app.file_object", StringComparison.Ordinal)).ToList();
        if (sql.Count == 0) return ["common.sh missing_files: no query on app.file_object"];
        return [.. sql.Where(l => !Regex.IsMatch(l, @"\bWHERE\b[^""]*\bcontent_cleared_at\s+IS\s+NULL\b", RegexOptions.IgnoreCase))
            .Select(l => $"common.sh missing_files: the stored-file query does not skip retention-cleared rows (content_cleared_at IS NULL): {l.Trim()[..Math.Min(110, l.Trim().Length)]}")];
    }

    private const string PlantedMissingBad = """
        # missing_files <database> <files.tar>
        missing_files() {
          _tmp_keys=$(mktemp); _tmp_tar=$(mktemp)
          psql_at "$1" "SELECT storage_key FROM app.file_object WHERE status = 'stored' ORDER BY 1" | tr -d '\r' | sort > "$_tmp_keys"
          tar_list "$2" | sort > "$_tmp_tar"
          comm -23 "$_tmp_keys" "$_tmp_tar"
        }
        """;

    private const string PlantedMissingGood = """
        # missing_files <database> <files.tar>: rows whose content retention cleared (content_cleared_at IS NULL) are not expected
        missing_files() {
          _tmp_keys=$(mktemp); _tmp_tar=$(mktemp)
          psql_at "$1" "SELECT storage_key FROM app.file_object WHERE status = 'stored' AND content_cleared_at IS NULL ORDER BY 1" | tr -d '\r' | sort > "$_tmp_keys"
          tar_list "$2" | sort > "$_tmp_tar"
          comm -23 "$_tmp_keys" "$_tmp_tar"
        }
        """;

    [Fact] // CR1-5: common.sh missing_files lists only rows whose content was not cleared by retention (content_cleared_at IS NULL)
    public void CR1_5_GivenCommonSh_WhenScanned_ThenMissingFilesSkipsRetentionClearedRows()
    {
        var p = MissingFilesProblems(Read("scripts", "ops", "lib", "common.sh"));
        Assert.True(p.Count == 0, Problems(p));
    }

    [Fact] // CR1-5 controls (the comment mentioning content_cleared_at IS NULL does not count)
    public void CR1_5_Control_GivenPlantedFunction_WhenScanned_ThenBadReportedGoodPassed()
    {
        Assert.NotEmpty(MissingFilesProblems(PlantedMissingBad));
        Assert.NotEmpty(MissingFilesProblems(PlantedMissingBad.Replace("  _tmp_keys=", "  # app.file_object WHERE content_cleared_at IS NULL (a comment)\n  _tmp_keys=", StringComparison.Ordinal)));
        Assert.Empty(MissingFilesProblems(PlantedMissingGood));
    }
}
