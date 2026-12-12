using System.Text.RegularExpressions;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// PLT-42 AC2 (no licence code path) and PLT-04 AC3 (no external references in the build): source and build-output
/// scans, each with a negative control proving the scanner flags what it is meant to flag.
/// </summary>
public sealed partial class NoEgressAndNoLicenceTests
{
    private static string RepoRoot => Path.GetDirectoryName(RepoPaths.Backend)!;

    private static readonly string[] SkippedDirs = ["bin", "obj", "node_modules", "Generated", ".angular", "dist"];

    private static IEnumerable<string> Files(string root, params string[] extensions) =>
        Directory.Exists(root)
            ? Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
                .Where(f => extensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase))
                .Where(f => !Path.GetRelativePath(root, f).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(s => SkippedDirs.Contains(s, StringComparer.OrdinalIgnoreCase)))
            : [];

    // ---------- PLT-42: no licence enforcement, no phone-home ----------

    /// <summary>Licence-check code: identifiers such as LicenseKey, validateLicence, licence_expiry, ActivationCode, CheckLicense.</summary>
    [GeneratedRegex(@"(?i)\b\w*(licen[cs]e_?(key|check|valid\w*|verif\w*|activ\w*|expir\w*|server|token)|(check|validate|verify|activate)_?licen[cs]e|activation_?(code|key|server))\w*\b")]
    private static partial Regex LicenceCode();

    /// <summary>Phone-home and telemetry code: outbound HTTP clients in the backend, telemetry SDKs, beacons.</summary>
    [GeneratedRegex(@"(?i)(new\s+HttpClient\s*\(|IHttpClientFactory|AddHttpClient|WebRequest\.Create|HttpWebRequest|ApplicationInsights|OpenTelemetry\.Exporter|Sentry(SDK|Sdk)?\.|navigator\.sendBeacon|PhoneHome|UpdateCheck|CheckForUpdates)")]
    private static partial Regex PhoneHome();

    public static List<string> LicenceFindings(string text, string file) =>
        Lines(text).Where(l => LicenceCode().IsMatch(l.Text)).Select(l => $"{file}:{l.No}: {LicenceCode().Match(l.Text).Value}").ToList();

    public static List<string> PhoneHomeFindings(string text, string file) =>
        Lines(text).Where(l => PhoneHome().IsMatch(l.Text)).Select(l => $"{file}:{l.No}: {PhoneHome().Match(l.Text).Value}").ToList();

    /// <summary>
    /// The only source files allowed an outbound HTTP client: the OIDC federation provider (PLT-14), which calls only
    /// the token endpoint the organization itself configured and enabled (docs/security/egress.md; tested to make no call
    /// when no provider is enabled), and its registration. Adding a file here needs an entry in egress.md.
    /// </summary>
    private static readonly HashSet<string> OutboundAllowedFiles =
    [
        "backend/src/Wrenchwell.Modules.Identity/Federation.cs",
        "backend/src/Wrenchwell.Hosting/ConfigRegistration.cs",
    ];

    private static IEnumerable<(int No, string Text)> Lines(string text) => text.Split('\n').Select((t, i) => (i + 1, t));

    [Fact] // PLT-42 AC2: no licence check, expiry logic or activation call exists in backend or frontend source; nothing phones home
    public void PLT42_AC2_GivenSource_WhenScanned_ThenNoLicenceCodePathAndNoPhoneHome()
    {
        var backend = Files(Path.Combine(RepoPaths.Backend, "src"), ".cs", ".csproj", ".json").ToList();
        var frontend = Files(Path.Combine(RepoRoot, "frontend", "src"), ".ts", ".html").ToList();
        Assert.True(backend.Count >= 40 && frontend.Count >= 10, $"expected the source trees, found {backend.Count} backend and {frontend.Count} frontend files");
        var findings = new List<string>();
        foreach (var f in backend.Concat(frontend))
        {
            var text = File.ReadAllText(f);
            var rel = Path.GetRelativePath(RepoRoot, f);
            findings.AddRange(LicenceFindings(text, rel));
            if (!OutboundAllowedFiles.Contains(rel.Replace(Path.DirectorySeparatorChar, '/'))) findings.AddRange(PhoneHomeFindings(text, rel));
        }

        Assert.True(findings.Count == 0, "Licence-enforcement or phone-home code found: " + string.Join("; ", findings));
    }

    [Fact] // control: the scanners flag a licence check and an outbound client; plain wording about the absence of a licence key does not count
    public void PLT42_AC2_GivenLicenceCheckAndPhoneHome_WhenScanned_ThenFlagged()
    {
        const string bad = """
            public bool ValidateLicenseKey(string key) => key.Length == 25;
            var expiry = licence_expiry;
            using var http = new HttpClient();
            navigator.sendBeacon('/x');
            """;
        Assert.Equal(2, LicenceFindings(bad, "probe.cs").Count);
        Assert.Equal(2, PhoneHomeFindings(bad, "probe.cs").Count);
        Assert.Empty(LicenceFindings("There is no licence key, expiry or activation field; licence terms are contractual.", "about.ts"));
    }

    // ---------- PLT-04: no absolute external addresses in source or build output ----------

    [GeneratedRegex(@"(?i)\b(https?|wss?|ftp)://[^\s""'`<>)\]\\]+")]
    private static partial Regex AbsoluteUrl();

    /// <summary>
    /// Allowed absolute addresses: loopback, and documented namespace or documentation strings that are identifiers and
    /// are never fetched (XML/SVG namespaces, the JSON-schema and Angular error-reference strings in the framework
    /// bundles). Anything else fails the build.
    /// </summary>
    private static readonly Regex[] Allowed =
    [
        new(@"^(?i)https?://(localhost|127\.0\.0\.1|\[::1\])([:/]|$)"),
        new(@"^(?i)https?://www\.w3\.org/"),
        new(@"^(?i)https?://json-schema\.org/"),
        new(@"^(?i)https?://angular\.dev/(errors|best-practices|guide|api|tools|reference)"),
        new(@"^(?i)https?://g\.co/ng/"),
        // Angular's URL parser resolves relative paths against this placeholder base; it is never requested
        new(@"^http://fake$"),
        // RFC 2606 reserved names (.test, example.*) used as form placeholders; they never resolve
        new(@"^(?i)https?://([a-z0-9-]+\.)*(example\.(com|org|net)|[a-z0-9-]+\.test)([:/]|$)"),
    ];

    public static List<string> UrlFindings(string text, string file) =>
        AbsoluteUrl().Matches(text).Select(m => m.Value).Where(u => !Allowed.Any(a => a.IsMatch(u))).Distinct().Select(u => $"{file}: {u}").ToList();

    [Fact] // PLT-04 AC3: backend source and the production web build contain no absolute external address outside the allow-list
    public void PLT04_AC3_GivenSourceAndBuildOutput_WhenScanned_ThenNoExternalReferences()
    {
        var backend = Files(Path.Combine(RepoPaths.Backend, "src"), ".cs", ".csproj", ".json", ".sql").ToList();
        Assert.True(backend.Count >= 40, $"expected the backend source tree, found {backend.Count} files");
        var findings = backend.SelectMany(f => UrlFindings(File.ReadAllText(f), Path.GetRelativePath(RepoRoot, f))).ToList();

        var dist = Path.Combine(RepoRoot, "frontend", "dist");
        if (!Directory.Exists(dist))
        {
            Assert.True(findings.Count == 0, "External references found: " + string.Join("; ", findings));
            Assert.Skip("frontend/dist does not exist: run `npx ng build` in frontend/ first; the backend half of the scan passed.");
        }

        // the build's third-party licence notices file lists project home pages as text; it is never fetched by the browser
        var built = Directory.EnumerateFiles(dist, "*", SearchOption.AllDirectories)
            .Where(f => Path.GetExtension(f) is ".js" or ".mjs" or ".html" or ".css" or ".json" or ".webmanifest")
            .ToList();
        Assert.True(built.Count >= 3, $"expected the production web build in frontend/dist, found {built.Count} files");
        findings.AddRange(built.SelectMany(f => UrlFindings(File.ReadAllText(f), Path.GetRelativePath(RepoRoot, f))));
        Assert.True(findings.Count == 0, "External references found: " + string.Join("; ", findings));
    }

    [Fact] // control: an external font, script or API address is flagged; loopback and namespace strings are not
    public void PLT04_AC3_GivenExternalAddresses_WhenScanned_ThenFlagged()
    {
        const string sample = """
            <link href="https://fonts.googleapis.com/css2?family=Roboto" rel="stylesheet">
            <script src="https://cdn.jsdelivr.net/lib.js"></script>
            fetch("http://telemetry.cascadingwave.com/ping")
            <svg xmlns="http://www.w3.org/2000/svg"></svg>
            const api = "http://127.0.0.1:5400/api";
            """;
        var f = UrlFindings(sample, "probe.html");
        Assert.Equal(3, f.Count);
        Assert.Contains(f, x => x.Contains("fonts.googleapis.com", StringComparison.Ordinal));
        Assert.DoesNotContain(f, x => x.Contains("w3.org", StringComparison.Ordinal) || x.Contains("127.0.0.1", StringComparison.Ordinal));
    }
}
