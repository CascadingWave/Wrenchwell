using System.Text.RegularExpressions;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 17 round R1 (workstream A, test reliability; rulings F1901, F1902, F1909) structural checks, red first (QA). Missing files make a test FAIL
/// with a message. Every scanner has a planted control.
/// S1. FX17-2 production proof (RS identity, F1901): the stored signed-in state removes the one-time-code wait WITHOUT a test-mode sign-in path.
///     The TOTP replay rule in SignInService.VerifyTotpFactorAsync (`last >= stepStart` returns null) exists, unconditional; nothing in the
///     Identity module (sources and contracts) reads an environment name, a test-mode or skip/bypass flag; no C# of backend/src and no
///     appsettings*.json names a configuration key or member that skips or bypasses the MFA, TOTP or replay check.
/// S2. FX17-6: no E2E source (frontend/e2e/*.ts) carries a literal calendar date between 2026-01-01 and 2028-12-31 (the window around today's
///     business dates, so the spec's outcome depends on the day it runs) unless the line carries `// r17-date-ok: &lt;reason&gt;`. Fixed history
///     before 2026 and far dates in 2029 or later are fine. Comment-only lines are not code and are skipped.
/// S3. FX17-4: no E2E source calls requireDemoChain( (the Run 12 specs create their own data); a definition of the helper is not a call.
/// </summary>
public sealed class Run17RoundR1Tests
{
    private static string Src => Path.Combine(RepoPaths.Backend, "src");

    private static string RepoRoot => Path.GetDirectoryName(RepoPaths.Backend)!;

    private static string E2E => Path.Combine(RepoRoot, "frontend", "e2e");

    private static readonly string[] Excluded = ["bin", "obj"];

    private static string StripComments(string cs) => Regex.Replace(cs, @"//[^\n]*|/\*.*?\*/", string.Empty, RegexOptions.Singleline);

    private static bool Included(string root, string f) =>
        !Path.GetRelativePath(root, f).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(s => Excluded.Contains(s, StringComparer.OrdinalIgnoreCase));

    private static List<(string File, string Text)> Files(string root, string pattern) =>
        [.. Directory.EnumerateFiles(root, pattern, SearchOption.AllDirectories).Where(f => Included(root, f)).Select(f => (Path.GetRelativePath(root, f), File.ReadAllText(f)))];

    // ============================================================================ S1 FX17-2: the TOTP replay rule has no switch

    /// <summary>The replay statement exactly as an unconditional guard (no extra condition joined to it).</summary>
    private static readonly Regex ReplayGuard = new(@"if\s*\(\s*f\.LastUsedAt\s+is\s*\{\s*\}\s*last\s*&&\s*last\s*>=\s*stepStart\s*\)\s*return\s+null\s*;", RegexOptions.Compiled);

    /// <summary>Names of a switch that could weaken the second factor (case-insensitive, comments stripped by the caller).</summary>
    private static readonly Regex BypassName = new(
        @"\w*(Skip|Bypass|Disable|Suppress|Ignore|NoCheck)\w*(Mfa|Totp|SecondFactor|TwoFactor|OneTimeCode|Otp|Replay)\w*"
        + @"|\w*(Mfa|Totp|Otp|SecondFactor|Replay)[_.:]?\w*(Skip|Bypass|Disabled|Optional|Off)\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>Test-mode names: none in Identity code (the E2E path is stored state, never a sign-in switch).</summary>
    private static readonly Regex TestSwitch = new(@"\bTest(ing)?Mode\b|\bE2E\w*|\bIsTest\w*", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>Environment checks: no Identity code may behave differently by environment name.</summary>
    private static readonly Regex EnvironmentCheck = new(
        @"\bIs(Development|Staging|Production|Environment)\s*\(|""(Testing|Development|Test|E2E)""|ASPNETCORE_ENVIRONMENT|DOTNET_ENVIRONMENT|Environment\.GetEnvironmentVariable|\bIHostEnvironment\b|\bIWebHostEnvironment\b|\bEnvironmentName\b",
        RegexOptions.Compiled);

    internal static List<string> BypassHits(string file, string text, bool identity)
    {
        var code = StripComments(text);
        var hits = BypassName.Matches(code).Select(m => $"{file}: '{m.Value}'").ToList();
        if (!identity) return hits;
        hits.AddRange(TestSwitch.Matches(code).Select(m => $"{file}: test-mode name '{m.Value}'"));
        hits.AddRange(EnvironmentCheck.Matches(code).Select(m => $"{file}: environment check '{m.Value}'"));
        return hits;
    }

    private static string VerifyTotpFactorBody()
    {
        var path = Path.Combine(Src, "Wrenchwell.Modules.Identity", "SignInService.cs");
        Assert.True(File.Exists(path), $"SignInService.cs is absent ({path})");
        var text = StripComments(File.ReadAllText(path));
        var at = text.IndexOf("Task<Guid?> VerifyTotpFactorAsync(", StringComparison.Ordinal);
        Assert.True(at >= 0, "SignInService.VerifyTotpFactorAsync (Task<Guid?>) exists");
        var open = text.IndexOf('{', at);
        var depth = 0;
        for (var i = open; i < text.Length; i++)
        {
            if (text[i] == '{') depth++;
            else if (text[i] == '}' && --depth == 0) return text[open..(i + 1)];
        }

        Assert.Fail("VerifyTotpFactorAsync body is not closed");
        return string.Empty;
    }

    [Fact] // FX17-2 / F1901: the replay rule is in VerifyTotpFactorAsync, unconditional, before LastUsedAt advances, and the method reads no switch
    public void Replay_rule_is_unconditional_in_VerifyTotpFactorAsync()
    {
        var body = VerifyTotpFactorBody();
        var guard = ReplayGuard.Match(body);
        Assert.True(guard.Success, "VerifyTotpFactorAsync keeps `if (f.LastUsedAt is { } last && last >= stepStart) return null;` with no other condition joined to it");
        // Run 18 R1 (disclosed amendment, F1983): the advance may be the one-statement claim (SET last_used_at = {stepStart} ... AND last_used_at
        // < {stepStart}, FX18-5) instead of the entity assignment; the rule (the replay check comes first) is unchanged
        var advance = body.IndexOf("f.LastUsedAt = stepStart", StringComparison.Ordinal);
        if (advance < 0) advance = body.IndexOf("SET last_used_at = {stepStart}", StringComparison.Ordinal);
        Assert.True(advance > guard.Index, "the replay check comes before LastUsedAt is advanced to the matched step");
        Assert.True(body.Contains("Totp.Verify(", StringComparison.Ordinal), "the code is verified by Totp.Verify");
        var reads = Regex.Matches(body, @"\b(IConfiguration|IOptions\w*|configuration|options|env|environment|settings|flags?)\b\s*[\.\[]", RegexOptions.IgnoreCase).Select(m => m.Value).ToList();
        Assert.True(reads.Count == 0, $"VerifyTotpFactorAsync reads no configuration, options, environment or flag: {string.Join(", ", reads)}");
    }

    [Fact] // FX17-2 / F1901: no environment check, test-mode, E2E or skip/bypass switch anywhere in the Identity module (sources and contracts)
    public void Identity_module_has_no_environment_or_bypass_switch()
    {
        var roots = Directory.GetDirectories(Src, "Wrenchwell.Modules.Identity*");
        Assert.True(roots.Length >= 1, "the Identity module folder exists");
        var hits = roots.SelectMany(r => Files(r, "*.cs").SelectMany(f => BypassHits($"{Path.GetFileName(r)}/{f.File}", f.Text, identity: true))).ToList();
        Assert.True(hits.Count == 0, $"Identity code that could switch the second factor or behave by environment:\n  {string.Join("\n  ", hits)}");
    }

    [Fact] // FX17-2 / F1901: no C# of backend/src and no appsettings*.json names a key or member that skips or bypasses MFA, TOTP or the replay check
    public void No_configuration_key_or_member_can_skip_the_second_factor()
    {
        var cs = Files(Src, "*.cs");
        Assert.True(cs.Count > 100, $"backend/src C# files found ({cs.Count})");
        var json = Files(Src, "appsettings*.json");
        var hits = cs.SelectMany(f => BypassHits(f.File, f.Text, identity: false))
            .Concat(json.SelectMany(f => BypassName.Matches(f.Text).Select(m => $"{f.File}: '{m.Value}'"))).ToList();
        // the operator console verifies its own TOTP the same way; the environment rule applies to it too (OperatorAuthService)
        var op = Path.Combine(Src, "Wrenchwell.Modules.Platform", "OperatorAuthService.cs");
        if (File.Exists(op)) hits.AddRange(BypassHits("Wrenchwell.Modules.Platform/OperatorAuthService.cs", File.ReadAllText(op), identity: true));
        Assert.True(hits.Count == 0, $"a switch that could skip the second factor:\n  {string.Join("\n  ", hits)}");
    }

    [Fact] // planted controls for S1: each bypass shape is detected; the unconditional guard matches and a conditioned guard does not
    public void S1_scanners_detect_planted_bypasses()
    {
        string[] planted =
        [
            "if (env.IsDevelopment()) return f.Id;",
            "if (options.Value.SkipMfa) return user;",
            "public bool BypassTotp { get; set; }",
            "var e2e = config[\"Identity:E2ESignIn\"];",
            "if (cfg.TestMode) ok = true;",
            "if (http.RequestServices.GetRequiredService<IHostEnvironment>().EnvironmentName == \"Testing\") ok = true;",
            "var off = settings.MfaReplayOff;",
            "if (Environment.GetEnvironmentVariable(\"ASPNETCORE_ENVIRONMENT\") == \"E2E\") return null;",
        ];
        foreach (var p in planted) Assert.True(BypassHits("planted.cs", p, identity: true).Count > 0, $"the scan detects: {p}");
        Assert.NotEmpty(BypassHits("planted.cs", "if (options.Value.SkipMfa) return user;", identity: false));
        Assert.Empty(BypassHits("seed.cs", "const string Reason = \"Development seed: Run 9 E2E fixtures\";", identity: false));
        Assert.True(BypassName.IsMatch("{ \"Identity\": { \"DisableTotpReplay\": true } }"), "the appsettings scan detects a DisableTotpReplay key");
        Assert.Empty(BypassHits("clean.cs", "var step = Totp.Verify(secret, code.Trim(), clock.UtcNow, window); // the E2E path skips nothing", identity: true));
        Assert.Empty(BypassHits("clean.cs", "await audit.WriteAsync(new AuditEntry(SecurityActions.MfaFailed, \"app_user\", user.Id), ct);", identity: true));
        Assert.Matches(ReplayGuard, "if (f.LastUsedAt is { } last && last >= stepStart) return null;");
        Assert.DoesNotMatch(ReplayGuard, "if (f.LastUsedAt is { } last && last >= stepStart && !testMode) return null;");
        Assert.DoesNotMatch(ReplayGuard, "if (!skip && f.LastUsedAt is { } last && last >= stepStart) return null;");
    }

    // ============================================================================ S2 FX17-6: no calendar date pins in the E2E window

    private static readonly Regex PinnedDate = new(@"(?<![\d-])(2026|2027|2028)-(0[1-9]|1[0-2])-(0[1-9]|[12]\d|3[01])(?!\d)", RegexOptions.Compiled);

    private static readonly Regex DateOk = new(@"//\s*r17-date-ok:\s*\S", RegexOptions.Compiled);

    internal static List<string> DateOffenders(string file, string text)
    {
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var hits = new List<string>();
        for (var i = 0; i < lines.Length; i++)
        {
            var t = lines[i].TrimStart();
            if (t.StartsWith("//", StringComparison.Ordinal) || t.StartsWith("*", StringComparison.Ordinal) || t.StartsWith("/*", StringComparison.Ordinal)) continue;
            if (DateOk.IsMatch(lines[i])) continue;
            var dates = PinnedDate.Matches(lines[i]).Select(m => m.Value).Distinct().ToList();
            if (dates.Count > 0) hits.Add($"{file}:{i + 1} {string.Join(", ", dates)}");
        }

        return hits;
    }

    private static List<(string File, string Text)> E2ESources()
    {
        Assert.True(Directory.Exists(E2E), $"frontend/e2e exists ({E2E})");
        var files = Directory.GetFiles(E2E, "*.ts", SearchOption.TopDirectoryOnly).OrderBy(f => f, StringComparer.Ordinal).Select(f => (Path.GetFileName(f), File.ReadAllText(f))).ToList();
        Assert.True(files.Count > 50, $"E2E sources found ({files.Count})");
        return files;
    }

    [Fact] // FX17-6 (red first): no E2E source depends on today's calendar date through a literal 2026 to 2028 date
    public void E2E_sources_pin_no_calendar_date_in_the_business_window()
    {
        var hits = E2ESources().SelectMany(f => DateOffenders(f.File, f.Text)).ToList();
        Assert.True(hits.Count == 0, $"{hits.Count} E2E line(s) carry a literal 2026-2028 date (compute it from the site date, use a fixed far date, or mark `// r17-date-ok: <reason>`):\n  {string.Join("\n  ", hits)}");
    }

    [Fact] // planted controls for S2
    public void S2_date_scanner_controls()
    {
        Assert.Single(DateOffenders("x.ts", "  await page.getByLabel(/^Date/).fill('2026-12-24');"));
        Assert.Single(DateOffenders("x.ts", "const T = `2027-11-06T23:00`;"));
        Assert.Single(DateOffenders("x.ts", "const INVOICE_DAY = '2026-11-20'; // a fixed calendar date"));
        Assert.Empty(DateOffenders("x.ts", "const INVOICE_DAY = '2026-11-20'; // r17-date-ok: the invoice date is history, the business date is always later"));
        Assert.Empty(DateOffenders("x.ts", "const OLD = '2019-03-01'; const FAR = '2031-01-01';"));
        Assert.Empty(DateOffenders("x.ts", "  // the notice effective 2026-11-16 is seeded"));
        Assert.Empty(DateOffenders("x.ts", "const v = 'X-2026-11-160';"));
        Assert.Empty(DateOffenders("x.ts", "const d = siteToday();"));
    }

    // ============================================================================ S3 FX17-4: the Run 12 specs create their own data

    private static readonly Regex DemoChainCall = new(@"(?<!function\s+)(?<![\w.])requireDemoChain\s*\(", RegexOptions.Compiled);

    internal static List<string> DemoChainCalls(string file, string text)
    {
        var lines = StripComments(text.Replace("\r\n", "\n", StringComparison.Ordinal)).Split('\n');
        var hits = new List<string>();
        for (var i = 0; i < lines.Length; i++) if (DemoChainCall.IsMatch(lines[i])) hits.Add($"{file}:{i + 1}");
        return hits;
    }

    [Fact] // FX17-4 (red first): no E2E source calls requireDemoChain( (each Run 12 spec passes alone on a fresh seed)
    public void No_E2E_source_calls_requireDemoChain()
    {
        var hits = E2ESources().SelectMany(f => DemoChainCalls(f.File, f.Text)).ToList();
        Assert.True(hits.Count == 0, $"{hits.Count} call(s) of requireDemoChain( in frontend/e2e (create the data in the spec):\n  {string.Join("\n  ", hits)}");
    }

    [Fact] // planted controls for S3: a call (awaited, assigned) is detected; the helper's definition and a comment are not calls
    public void S3_demo_chain_scanner_controls()
    {
        Assert.Single(DemoChainCalls("x.ts", "  const chain = await requireDemoChain(page);"));
        Assert.Single(DemoChainCalls("x.ts", "  requireDemoChain (page, 'x');"));
        Assert.Empty(DemoChainCalls("x.ts", "export async function requireDemoChain(page: Page) {"));
        Assert.Empty(DemoChainCalls("x.ts", "  // requireDemoChain(page) was removed in Run 17"));
        Assert.Empty(DemoChainCalls("x.ts", "  await support.notRequireDemoChain(page);"));
    }
}
