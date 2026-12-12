using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 7 R4, REL-R7-2 (dead code and stray literal sweep; no check is deleted). QA Engineer qa18. Structural only.
/// <list type="bullet">
/// <item>AC1: the literal scan of RuleGovernedLiteralTests (reused: its source-file set) gains one rule the sweep needs: a hard-coded
/// limit in service code, i.e. a numeric literal (other than 0 and 1) in a relational comparison (&lt; &lt;= &gt; &gt;=, or a relational
/// pattern such as <c>is &lt; 0 or &gt; 730</c>) whose other side names a limit-like quantity (a camelCase word max, limit, cap, rows,
/// bytes, days or size). Literals in const or static readonly declarations, enum members, attributes and types named *Constants,
/// *Limits or *Defaults are where limits belong, so they are not hits. Migrations (frozen), Seed and Generated are not scanned.</item>
/// <item>AC3: per-file counts of <c>.Requires(</c> and <c>.Public(</c> (backend/src/Wrenchwell.Api), <c>WriteAsync(new AuditEntry</c> and
/// the tenant guards (<c>ScopeOrgId</c>, <c>OrgId ==</c>, <c>BeginTenantScopeAsync</c>, <c>OnAllSites(</c>) (backend/src) never drop below
/// Run7R4SweepBaseline.json, written by qa18 from git HEAD 4232f8e before the sweep started; the only way past is a named, justified entry
/// in <see cref="AllowedDrops"/> (empty now).</item>
/// <item>AC4: every frontend route (app.routes.ts and every *.routes.ts, expanded through spreads, children and loadChildren) is reachable
/// from a menu item, a link or navigation target in the frontend source (routerLink, navigate, data objects), a redirect, or is on the
/// short written <see cref="RouteAllowList"/> (outside entry points: emailed links, QR codes, sign-in pages).</item>
/// </list>
/// </summary>
public sealed class Run7RoundR4SweepTests(ITestOutputHelper output)
{
    private static string Repo => Path.GetFullPath(Path.Combine(RepoPaths.Backend, ".."));
    private static string Src => Path.Combine(RepoPaths.Backend, "src");
    private static string App => Path.Combine(Repo, "frontend", "src", "app");

    // ============================================================================ AC1: hard-coded limits

    public sealed record LimitHit(string File, int Line, string Operand, string Literal);

    private static readonly HashSet<string> LimitWords = new(StringComparer.Ordinal) { "max", "limit", "cap", "rows", "bytes", "days", "size" };
    private static readonly string[] ScanExcludedSegments = ["Generated", "Seed", "Migrations", "bin", "obj"];

    /// <summary>The words of an identifier (camelCase, PascalCase, snake_case), lower case.</summary>
    public static IEnumerable<string> Words(string identifier) =>
        Regex.Matches(identifier, "[A-Z]?[a-z]+|[A-Z]+(?![a-z])|[0-9]+").Select(m => m.Value.ToLowerInvariant());

    private static bool NamesALimit(SyntaxNode operand) =>
        operand.DescendantNodesAndSelf().OfType<SimpleNameSyntax>().Any(n => Words(n.Identifier.ValueText).Any(LimitWords.Contains));

    private static bool InConstantHome(SyntaxNode node) =>
        node.Ancestors().Any(a => a switch
        {
            AttributeListSyntax => true,
            EnumMemberDeclarationSyntax => true,
            FieldDeclarationSyntax f => f.Modifiers.Any(SyntaxKind.ConstKeyword) || (f.Modifiers.Any(SyntaxKind.StaticKeyword) && f.Modifiers.Any(SyntaxKind.ReadOnlyKeyword)),
            LocalDeclarationStatementSyntax l => l.IsConst,
            BaseTypeDeclarationSyntax t => Regex.IsMatch(t.Identifier.ValueText, "(Constants|Limits|Defaults)$"),
            _ => false,
        });

    private static bool IsRelational(SyntaxKind k) => k is SyntaxKind.LessThanExpression or SyntaxKind.LessThanOrEqualExpression
        or SyntaxKind.GreaterThanExpression or SyntaxKind.GreaterThanOrEqualExpression;

    /// <summary>The expression a literal is compared against, when the literal sits in a relational comparison or relational pattern.</summary>
    private static SyntaxNode? ComparedAgainst(LiteralExpressionSyntax lit)
    {
        SyntaxNode node = lit;
        while (node.Parent is PrefixUnaryExpressionSyntax or ParenthesizedExpressionSyntax or CastExpressionSyntax or CheckedExpressionSyntax) node = node.Parent;
        if (node.Parent is BinaryExpressionSyntax b && IsRelational(b.Kind())) return b.Left == node ? b.Right : b.Left;
        if (node.Parent is not RelationalPatternSyntax rel) return null;

        // the governing expression of the pattern, plus the property names of any enclosing property pattern ({ Count: > 3 })
        var names = rel.Ancestors().OfType<SubpatternSyntax>().Select(s => (SyntaxNode?)s.ExpressionColon?.Expression ?? s.NameColon?.Name).OfType<SyntaxNode>().ToList();
        foreach (var a in rel.Ancestors())
        {
            SyntaxNode? governing = a switch
            {
                IsPatternExpressionSyntax ip => ip.Expression,
                SwitchExpressionSyntax se => se.GoverningExpression,
                SwitchStatementSyntax ss => ss.Expression,
                _ => null,
            };
            if (governing is not null) return SyntaxFactory.ParenthesizedExpression(SyntaxFactory.ParseExpression(string.Join(" + ", names.Select(n => n.ToString()).Append(governing.ToString()))));
        }

        return null;
    }

    /// <summary>Hard-coded limits: numeric literals other than 0 and 1 compared against a limit-like quantity, outside constant homes.</summary>
    public static List<LimitHit> ScanLimits(string source, string file)
    {
        var root = CSharpSyntaxTree.ParseText(source, path: file).GetRoot();
        var hits = new List<LimitHit>();
        foreach (var lit in root.DescendantNodes().OfType<LiteralExpressionSyntax>().Where(l => l.IsKind(SyntaxKind.NumericLiteralExpression)))
        {
            var value = Convert.ToDecimal(lit.Token.Value, System.Globalization.CultureInfo.InvariantCulture);
            if (value is 0m or 1m || InConstantHome(lit)) continue;
            var operand = ComparedAgainst(lit);
            if (operand is null || !NamesALimit(operand)) continue;
            hits.Add(new LimitHit(file, lit.GetLocation().GetLineSpan().StartLinePosition.Line + 1, Squash(operand.ToString()), lit.Token.Text));
        }

        return hits;
    }

    private static string Squash(string s) => Regex.Replace(s, @"\s+", " ").Trim();

    public static IEnumerable<string> LimitScanFiles() =>
        RuleGovernedLiteralTests.SourceFiles()
            .Where(f => !Path.GetRelativePath(Src, f).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(s => ScanExcludedSegments.Contains(s, StringComparer.OrdinalIgnoreCase)));

    [Fact] // REL-R7-2-AC1 negative control: the extended scan flags the seeded hard-coded limits and nothing else in the fixture
    public void REL_R7_2_AC1_GivenFixtureWithHardCodedLimits_WhenScanned_ThenFlagged()
    {
        const string source = """
            using System.ComponentModel.DataAnnotations;
            public static class ImportLimits { public static bool Big(int rows) => rows > 99; }
            public class ExportService
            {
                private const int MaxRows = 10000;
                private static readonly int CapBytes = 5_000_000;
                [MaxLength(200)] public string Name { get; set; } = "";
                public void Export(List<int> rows, long fileBytes, int index, Body body, TimeSpan age)
                {
                    if (rows.Count > 10000) throw new InvalidOperationException("too many rows");
                    if (fileBytes >= 5_000_000) throw new InvalidOperationException("too big");
                    if (body.LeadTimeDays is < 0 or > 730) throw new InvalidOperationException("lead time");
                    if (rows.Count > MaxRows) return;
                    if (index > 5) return;
                    if (body.PageSize < 1) return;
                    if (age.TotalDays > 30) return;
                    var x = body switch { { RetentionDays: > 365 } => 1, _ => 0 };
                }
            }
            public enum Sizes { Small = 10 }
            """;
        var hits = ScanLimits(source, "fixture.cs");
        Assert.Equal(
            ["10000 @10", "30 @16", "365 @17", "5_000_000 @11", "730 @12"],
            hits.Select(h => $"{h.Literal} @{h.Line}").Order(StringComparer.Ordinal).ToArray());
        Assert.Equal("rows.Count", hits.Single(h => h.Literal == "10000").Operand);
    }

    [Fact] // REL-R7-2-AC1: zero hard-coded limits in backend/src service code after the sweep (RED until the sweep reads them from rule data or constants)
    public void REL_R7_2_AC1_GivenBackendSource_WhenScannedForHardCodedLimits_ThenNoHits()
    {
        var files = LimitScanFiles().ToList();
        Assert.True(files.Count >= 40, $"expected the backend source tree, found {files.Count} files");
        var hits = files.SelectMany(f => ScanLimits(File.ReadAllText(f), Path.GetRelativePath(RepoPaths.Backend, f).Replace('\\', '/'))).ToList();
        foreach (var h in hits) output.WriteLine($"HIT {h.File}:{h.Line} '{h.Literal}' vs {h.Operand}");
        Assert.True(hits.Count == 0, $"{hits.Count} hard-coded limit(s) in backend/src (move them to rule data or a named constant): " +
            string.Join("; ", hits.Select(h => $"{h.File}:{h.Line} '{h.Literal}' vs {h.Operand}")));
    }

    // ============================================================================ AC3: no check lost

    private static readonly (string Kind, Regex Pattern, bool ApiOnly)[] Checks =
    [
        ("requires", new Regex(@"\.Requires\(", RegexOptions.Compiled), true),
        ("public", new Regex(@"\.Public\(", RegexOptions.Compiled), true),
        ("audit", new Regex(@"WriteAsync\(new AuditEntry", RegexOptions.Compiled), false),
        ("tenant", new Regex(@"ScopeOrgId|OrgId ==|BeginTenantScopeAsync|OnAllSites\(", RegexOptions.Compiled), false),
    ];

    /// <summary>
    /// A drop below the baseline that the sweep may make: (repo-relative file, kind) -> justification naming the removed dead endpoint and
    /// its commit. Empty: no removal is justified yet. Each entry allows that file's count of that kind to drop (only that pair).
    /// </summary>
    private static readonly Dictionary<(string File, string Kind), string> AllowedDrops = new()
    {
        // Run 9 R1-FIX (disclosed amendment, register K578): the request/decide/close/satisfy cores were extracted (K558, CR4) and one audit write
        // moved into DeadlineClocksRun9.cs (same event, same transaction); no check was removed
        // Run 9 R3-FIX (disclosed amendment, register K622): GET /signature-policy serves two areas (work orders and pack records), so the route marker
        // is SignedIn and the handler checks work_orders.sign on the work-order branch and pack_records.view + sign at the record's site on the pack branch (item B)
        [("backend/src/Wrenchwell.Api/Endpoints/SignatureEndpoints.cs", "requires")] = "signature-policy route checks its permission per branch in the handler (two areas; review item B); the work-order branch still needs work_orders.sign",
        [("backend/src/Wrenchwell.Modules.Work/DeadlineClocks.cs", "audit")] = "audit write moved to DeadlineClocksRun9.cs by the shared clock cores (K558, CR4); the event is still written",
    };

    private static Dictionary<string, Dictionary<string, int>> ReadBaseline(out string head)
    {
        var path = Path.Combine(RepoPaths.Backend, "tests", "Wrenchwell.Tests.Structural", "Run7R4SweepBaseline.json");
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        head = doc.RootElement.GetProperty("head").GetString()!;
        return doc.RootElement.GetProperty("files").EnumerateObject()
            .ToDictionary(f => f.Name, f => f.Value.EnumerateObject().ToDictionary(k => k.Name, k => k.Value.GetInt32()), StringComparer.Ordinal);
    }

    /// <summary>The counts of one file's text, the same rule the baseline was written with (non-overlapping regex matches).</summary>
    public static Dictionary<string, int> CountChecks(string text, string repoRelative)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (kind, pattern, apiOnly) in Checks)
        {
            if (apiOnly && !repoRelative.StartsWith("backend/src/Wrenchwell.Api/", StringComparison.Ordinal)) continue;
            var n = pattern.Matches(text).Count;
            if (n > 0) counts[kind] = n;
        }

        return counts;
    }

    /// <summary>Drops below the baseline that the allow-list does not cover; a file missing from the tree counts as zero.</summary>
    public static List<string> Drops(
        Dictionary<string, Dictionary<string, int>> baseline, Func<string, string?> readFile, IReadOnlyDictionary<(string, string), string> allowed)
    {
        var drops = new List<string>();
        foreach (var (file, kinds) in baseline.OrderBy(k => k.Key, StringComparer.Ordinal))
        {
            var text = readFile(file);
            var now = text is null ? new Dictionary<string, int>() : CountChecks(text, file);
            foreach (var (kind, before) in kinds)
            {
                var after = now.GetValueOrDefault(kind);
                if (after < before && !allowed.ContainsKey((file, kind))) drops.Add($"{file} {kind} {before} -> {after}");
            }
        }

        return drops;
    }

    private static string? ReadRepoFile(string repoRelative)
    {
        var path = Path.Combine(Repo, repoRelative.Replace('/', Path.DirectorySeparatorChar));
        return File.Exists(path) ? File.ReadAllText(path) : null;
    }

    [Fact] // REL-R7-2-AC3: no per-file count of Requires(, Public(, audit writes or tenant guards dropped below the pre-sweep baseline
    public void REL_R7_2_AC3_GivenSweepBaseline_WhenCountsRecomputed_ThenNoneDecreased()
    {
        var baseline = ReadBaseline(out var head);
        Assert.Equal("4232f8e", head);
        var totals = Checks.ToDictionary(c => c.Kind, c => baseline.Values.Sum(v => v.GetValueOrDefault(c.Kind)));
        output.WriteLine($"baseline {head}: {baseline.Count} files; " + string.Join(", ", totals.Select(t => $"{t.Key} {t.Value}")));
        // control: the baseline is the real one (a truncated or empty file must not pass vacuously)
        Assert.True(totals["requires"] >= 700 && totals["public"] >= 30 && totals["audit"] >= 600 && totals["tenant"] >= 300, "baseline totals too small: " + string.Join(", ", totals));
        Assert.All(AllowedDrops, a => Assert.False(string.IsNullOrWhiteSpace(a.Value), $"allow-list entry {a.Key} has no justification"));

        var drops = Drops(baseline, ReadRepoFile, AllowedDrops);
        Assert.True(drops.Count == 0, "Checks lost since the pre-sweep baseline (a removal needs a named, justified allow-list entry): " + string.Join("; ", drops));
    }

    [Fact] // REL-R7-2-AC3 negative control: a removed Requires(, a removed audit write and a deleted file are each reported; an allowed drop is not
    public void REL_R7_2_AC3_GivenAFileThatLostChecks_WhenCompared_ThenDropReported()
    {
        var baseline = new Dictionary<string, Dictionary<string, int>>
        {
            ["backend/src/Wrenchwell.Api/Endpoints/X.cs"] = new() { ["requires"] = 2, ["tenant"] = 1 },
            ["backend/src/Wrenchwell.Modules.Y/Y.cs"] = new() { ["audit"] = 2 },
            ["backend/src/Wrenchwell.Modules.Z/Z.cs"] = new() { ["tenant"] = 1 },
        };
        var files = new Dictionary<string, string>
        {
            ["backend/src/Wrenchwell.Api/Endpoints/X.cs"] = "g.MapGet(\"/a\", A).Requires(\"a.view\"); if (row.OrgId == org) {}",
            ["backend/src/Wrenchwell.Modules.Y/Y.cs"] = "await audit.WriteAsync(new AuditEntry(1)); await audit.WriteAsync(new AuditEntry(2));",
        };
        var drops = Drops(baseline, f => files.GetValueOrDefault(f), new Dictionary<(string, string), string>());
        Assert.Equal(["backend/src/Wrenchwell.Api/Endpoints/X.cs requires 2 -> 1", "backend/src/Wrenchwell.Modules.Z/Z.cs tenant 1 -> 0"], drops);

        var allowed = new Dictionary<(string, string), string> { [("backend/src/Wrenchwell.Modules.Z/Z.cs", "tenant")] = "whole dead endpoint removed (fixture)" };
        Assert.Equal(["backend/src/Wrenchwell.Api/Endpoints/X.cs requires 2 -> 1"], Drops(baseline, f => files.GetValueOrDefault(f), allowed));
        // Requires( outside the Api project is not counted (the baseline rule)
        Assert.Empty(CountChecks("x.Requires(\"a\")", "backend/src/Wrenchwell.Modules.Y/Y.cs"));
    }

    // ============================================================================ AC4: every route reachable

    /// <summary>
    /// Routes reachable only from outside the app (no in-app link is expected): full route path -> reason. Keep it short; an internal page
    /// with no menu item, link or redirect is the sweep's to-do, not an entry here.
    /// </summary>
    private static readonly Dictionary<string, string> RouteAllowList = new(StringComparer.Ordinal)
    {
        ["invitation"] = "emailed invitation link (/invitation#<token>, C-16)",
        // Developer R4 (disclosed edit, from the sweep sw1 investigation):
        ["admin/settings/changes"] = "old bookmark alias redirecting to /admin/config-changes (kept so a saved link still lands)",
        ["assets/custody/check-in"] = "by-asset check-in entry (?asset=<id>) kept as a working deep link; the UI uses /assets/custody/:id/check-in",
        ["work-orders/:id/reopen"] = "reached by wo-sealed.ts go('reopen') with a variable segment (the scan cannot see it; E2E run3-r6b asserts the URL)",
        ["purchasing/receiving/new"] = "documented redirect to receiving/new/step/1 (UI Standard v2)",
        ["invitation/:token"] = "emailed invitation link issued before Run 2 (C-16, kept for old links)",
        ["a/:code"] = "the URL an asset QR label encodes (AST-24)",
        ["p/:code"] = "the URL a part or bin QR label encodes (Run 5 R1b), a redirect",
        ["r/:token"] = "the public request link a QR poster encodes (Run 3 R2a)",
        ["badge"] = "badge sign-in page opened on a kiosk (R5b)",
        ["operator/sign-in"] = "the operator console entry point (A19/A20), never linked from the staff app",
        ["password-reset/:token"] = "emailed reset link issued before C-16 (path form kept for old links, Identity Addendum v2)",
        ["reports/schedules/deliveries/:id"] = "the link the server emits in delivery emails and in-app rows (ReportingR4DeliveryContracts.Delivery, K329)",
        ["w/:code"] = "the URL a work order QR code encodes ({PublicBaseUrl}/w/{qr_code}, WOM-39, ListContracts.cs)",
    };

    /// <summary>A page or redirect at its full path. <c>IsDefault</c>: the <c>path: ''</c> redirect of a parent (it makes the bare parent URL
    /// work; it is not a page), not itself checked for a link.</summary>
    public sealed record RouteLeaf(string Path, string? RedirectTo, string File, bool IsDefault = false);

    // ---- a small tokenizer and parser for Angular route tables (strings, identifiers, punctuation; comments skipped)

    private readonly record struct Tok(char Kind, string Text); // 's' string, 'i' identifier, 'p' punctuation, 'n' other

    private static List<Tok> Tokenize(string s)
    {
        var toks = new List<Tok>();
        var i = 0;
        while (i < s.Length)
        {
            var c = s[i];
            if (char.IsWhiteSpace(c)) { i++; continue; }
            if (c == '/' && i + 1 < s.Length && s[i + 1] == '/') { while (i < s.Length && s[i] != '\n') i++; continue; }
            if (c == '/' && i + 1 < s.Length && s[i + 1] == '*') { var e = s.IndexOf("*/", i + 2, StringComparison.Ordinal); i = e < 0 ? s.Length : e + 2; continue; }
            if (c is '\'' or '"' or '`')
            {
                var sb = new StringBuilder();
                i++;
                var depth = 0;
                while (i < s.Length && !(s[i] == c && depth == 0))
                {
                    if (s[i] == '\\' && i + 1 < s.Length) { sb.Append(s[i + 1]); i += 2; continue; }
                    if (c == '`' && s[i] == '$' && i + 1 < s.Length && s[i + 1] == '{') { depth++; sb.Append("${"); i += 2; continue; }
                    if (c == '`' && depth > 0 && s[i] == '}') depth--;
                    sb.Append(s[i]);
                    i++;
                }

                i++;
                toks.Add(new Tok('s', sb.ToString()));
                continue;
            }

            if (char.IsLetter(c) || c is '_' or '$')
            {
                var st = i;
                while (i < s.Length && (char.IsLetterOrDigit(s[i]) || s[i] is '_' or '$')) i++;
                toks.Add(new Tok('i', s[st..i]));
                continue;
            }

            toks.Add(new Tok(char.IsDigit(c) ? 'n' : 'p', c.ToString()));
            i++;
        }

        return toks;
    }

    private abstract record Element;
    private sealed record Spread(string Name, List<Element>? Inline) : Element;
    private sealed record RouteObj(string Path, string? RedirectTo, bool HasComponent, List<Element>? Children, string? ChildRef) : Element;

    private sealed class Parser(List<Tok> t)
    {
        private int _i;
        public int Pos { get => _i; set => _i = value; }
        private Tok Peek(int o = 0) => _i + o < t.Count ? t[_i + o] : new Tok('n', "");
        private bool IsP(string p, int o = 0) => Peek(o).Kind == 'p' && Peek(o).Text == p;

        /// <summary>Skips one balanced value up to (not including) a ',' ']' '}' or ')' at depth 0; returns its tokens.</summary>
        private List<Tok> SkipValue()
        {
            var got = new List<Tok>();
            var depth = 0;
            while (_i < t.Count)
            {
                var k = t[_i];
                if (k.Kind == 'p' && k.Text is "(" or "[" or "{") depth++;
                else if (k.Kind == 'p' && k.Text is ")" or "]" or "}")
                {
                    if (depth == 0) break;
                    depth--;
                }
                else if (k.Kind == 'p' && k.Text == "," && depth == 0) break;

                got.Add(k);
                _i++;
            }

            return got;
        }

        public List<Element> ParseArray()
        {
            var list = new List<Element>();
            _i++; // '['
            while (_i < t.Count && !IsP("]"))
            {
                var start = _i;
                if (IsP(".") && IsP(".", 1) && IsP(".", 2))
                {
                    _i += 3;
                    if (Peek().Kind == 'i') { list.Add(new Spread(Peek().Text, null)); _i++; SkipValue(); }
                    else if (IsP("(") && IsP("[", 1)) { _i++; list.Add(new Spread("", ParseArray())); SkipValue(); }
                    else SkipValue();
                }
                else if (IsP("{")) { list.Add(ParseObject()); SkipValue(); }
                else SkipValue();

                if (IsP(",")) _i++;
                if (_i == start) _i++; // a stray ')' (the end of a '([ ... ] as Routes).map(f)' spread): step over it
            }

            _i++; // ']'
            return list;
        }

        private RouteObj ParseObject()
        {
            _i++; // '{'
            string? path = null, redirect = null, childRef = null;
            List<Element>? children = null;
            var hasComponent = false;
            while (_i < t.Count && !IsP("}"))
            {
                var start = _i;
                var key = Peek();
                if ((key.Kind is 'i' or 's') && IsP(":", 1))
                {
                    _i += 2;
                    switch (key.Text)
                    {
                        case "path" when Peek().Kind == 's': path = Peek().Text; _i++; SkipValue(); break;
                        case "redirectTo" when Peek().Kind == 's': redirect = Peek().Text; _i++; SkipValue(); break;
                        case "children" when IsP("[") || (IsP("(") && IsP("[", 1)):
                            if (IsP("(")) _i++;
                            children = ParseArray();
                            SkipValue();
                            break;
                        case "children" when Peek().Kind == 'i': childRef = Peek().Text; _i++; SkipValue(); break;
                        case "loadChildren":
                            var v = SkipValue();
                            // () => import('./x.routes').then((m) => m.NAME): the identifier after the last '.'
                            for (var k = v.Count - 1; k > 0; k--)
                            {
                                if (v[k].Kind == 'i' && v[k - 1].Kind == 'p' && v[k - 1].Text == ".") { childRef = v[k].Text; break; }
                            }

                            break;
                        case "loadComponent" or "component": hasComponent = true; SkipValue(); break;
                        default: SkipValue(); break;
                    }
                }
                else SkipValue();

                if (IsP(",")) _i++;
                if (_i == start) _i++; // a stray ')' (the end of 'children: ([ ... ] as Routes).map(f)'): step over it
            }

            _i++; // '}'
            return new RouteObj(path ?? "", redirect, hasComponent, children, childRef);
        }
    }

    /// <summary>Every <c>const NAME = [</c> / <c>const NAME: Routes = ([</c> array in a routes file, by name.</summary>
    private static Dictionary<string, (string File, List<Element> Items)> RouteArrays()
    {
        var files = Directory.EnumerateFiles(App, "*.routes.ts", SearchOption.AllDirectories).Order(StringComparer.Ordinal).ToList();
        var arrays = new Dictionary<string, (string, List<Element>)>(StringComparer.Ordinal);
        foreach (var f in files)
        {
            var toks = Tokenize(File.ReadAllText(f));
            var p = new Parser(toks);
            for (var i = 0; i + 1 < toks.Count; i++)
            {
                if (toks[i] is not { Kind: 'i', Text: "const" } || toks[i + 1].Kind != 'i') continue;
                var name = toks[i + 1].Text;
                var j = i + 2;
                if (j < toks.Count && toks[j].Text == ":") j += 2; // ': Routes'
                if (j >= toks.Count || toks[j].Text != "=") continue;
                j++;
                if (j < toks.Count && toks[j].Text == "(") j++;
                if (j >= toks.Count || toks[j].Text != "[") continue;
                p.Pos = j;
                var items = p.ParseArray();
                Assert.False(arrays.ContainsKey(name) && items.OfType<RouteObj>().Any(), $"route array name {name} is declared twice ({f})");
                if (!arrays.ContainsKey(name) || items.OfType<RouteObj>().Any()) arrays[name] = (Path.GetRelativePath(App, f).Replace('\\', '/'), items);
            }
        }

        return arrays;
    }

    private static string Join(string a, string b) => a.Length == 0 ? b : b.Length == 0 ? a : a + "/" + b;

    /// <summary>The route table from app.routes.ts' <c>routes</c>, expanded to full paths (leaves: pages and redirects).</summary>
    public static List<RouteLeaf> RouteLeaves()
    {
        var arrays = RouteArrays();
        Assert.True(arrays.ContainsKey("routes"), "app.routes.ts 'routes' array not parsed");
        var leaves = new List<RouteLeaf>();
        void Expand(List<Element> items, string prefix, string file, int depth)
        {
            Assert.True(depth < 10, "route expansion too deep at " + prefix);
            foreach (var e in items)
            {
                switch (e)
                {
                    case Spread { Inline: { } inline }: Expand(inline, prefix, file, depth + 1); break;
                    case Spread s:
                        Assert.True(arrays.TryGetValue(s.Name, out var a), $"spread ...{s.Name} in {file} not found in any routes file");
                        Expand(a.Items, prefix, a.File, depth + 1);
                        break;
                    case RouteObj o:
                        var full = Join(prefix, o.Path);
                        if (o.Path == "**") break;
                        if (o.RedirectTo is not null) leaves.Add(new RouteLeaf(full, o.RedirectTo.StartsWith('/') ? o.RedirectTo[1..] : Join(prefix, o.RedirectTo), file, o.Path.Length == 0));
                        else if (o.Children is not null) Expand(o.Children, full, file, depth + 1);
                        else if (o.ChildRef is not null)
                        {
                            Assert.True(arrays.TryGetValue(o.ChildRef, out var c), $"children/loadChildren {o.ChildRef} in {file} not found");
                            Expand(c.Items, full, c.File, depth + 1);
                        }
                        else if (o.HasComponent) leaves.Add(new RouteLeaf(full, null, file));
                        break;
                }
            }
        }

        Expand(arrays["routes"].Items, "", arrays["routes"].File, 0);
        return leaves;
    }

    // ---- link targets in the frontend source

    private static readonly Regex QuotedPath = new(@"(?<q>['""`])(?<v>/(?!/)[^'""`\s<>]*)\k<q>(?<rest>\s*\+)?", RegexOptions.Compiled);
    private static readonly Regex ArrayPath = new(@"\[\s*'(?<first>/[^']*)'(?<rest>(?:[ \t]*,[ \t]*[^,\]\[\n]+)*)[ \t]*\]", RegexOptions.Compiled);
    private static readonly Regex ApiCallBefore = new(@"(?:\b(?:api|http|this\.api|this\.http)\s*\.\s*\w+\s*(?:<[^()]*>)?\(\s*|fetch\(\s*)$", RegexOptions.Compiled);

    private static string[] Segments(string path)
    {
        var p = path;
        var cut = p.IndexOfAny(['?', '#']);
        if (cut >= 0) p = p[..cut];
        return Regex.Replace(p, @"\$\{[^}]*\}", "*").Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
    }

    /// <summary>
    /// Absolute in-app path targets (segments; '*' = a dynamic part) from frontend .ts and .html files (specs excluded): every '/...' string
    /// or template literal and every ['/...', x, 'y'] array, except an argument of an api/http/fetch call and '/api/...'.
    /// </summary>
    public static List<string[]> LinkTargets(IEnumerable<(string File, string Text)> sources)
    {
        var targets = new List<string[]>();
        foreach (var (_, text) in sources)
        {
            foreach (Match m in ArrayPath.Matches(text))
            {
                var segs = Segments(m.Groups["first"].Value).ToList();
                foreach (var part in m.Groups["rest"].Value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    var lit = Regex.Match(part, @"^'([^']*)'$");
                    segs.AddRange(lit.Success ? Segments(lit.Groups[1].Value) : ["*"]);
                }

                targets.Add([.. segs]);
            }

            foreach (Match m in QuotedPath.Matches(text))
            {
                var v = m.Groups["v"].Value;
                if (v.StartsWith("/api/", StringComparison.Ordinal) || v == "/api") continue;
                var lineStart = text.LastIndexOf('\n', m.Index) + 1;
                if (ApiCallBefore.IsMatch(text[lineStart..m.Index])) continue;
                var segs = Segments(v).ToList();
                if (m.Groups["rest"].Success && v.EndsWith('/')) segs.Add("*");
                targets.Add([.. segs]);
            }
        }

        return targets;
    }

    public static bool Matches(string routePath, string[] target)
    {
        var r = routePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (r.Length != target.Length) return false;
        for (var i = 0; i < r.Length; i++)
        {
            // a dynamic part ('*', from an id or a ${...}) fills a parameter segment only, never a literal one ('/parts/' + id is not /parts/orphan)
            if (r[i].StartsWith(':')) continue;
            if (!string.Equals(r[i], target[i], StringComparison.Ordinal)) return false;
        }

        return true;
    }

    private static IEnumerable<(string File, string Text)> FrontendSources() =>
        Directory.EnumerateFiles(App, "*.*", SearchOption.AllDirectories)
            .Where(f => (f.EndsWith(".ts", StringComparison.Ordinal) || f.EndsWith(".html", StringComparison.Ordinal)) && !f.EndsWith(".spec.ts", StringComparison.Ordinal))
            .Select(f => (Path.GetRelativePath(App, f).Replace('\\', '/'), File.ReadAllText(f)));

    /// <summary>Routes with no menu item, link or redirect pointing at them and not on the allow-list.</summary>
    public static List<RouteLeaf> Unreached(List<RouteLeaf> leaves, List<string[]> targets, IReadOnlyDictionary<string, string> allow)
    {
        var all = targets.Concat(leaves.Where(l => l.RedirectTo is not null).Select(l => Segments(l.RedirectTo!))).ToList();
        return leaves.Where(l => l.Path.Length > 0 && !l.IsDefault && !allow.ContainsKey(l.Path) && !all.Any(t => Matches(l.Path, t))).ToList();
    }

    [Fact] // REL-R7-2-AC4: every frontend route is reachable from a menu item, a link, a redirect, or the written allow-list
    public void REL_R7_2_AC4_GivenRouteTablesAndMenu_WhenCompared_ThenEveryRouteReachable()
    {
        var leaves = RouteLeaves();
        output.WriteLine($"{leaves.Count} routes");
        Assert.True(leaves.Count >= 150, $"control: expected the full route table, parsed {leaves.Count}");
        // control: the parser expanded spreads, children and loadChildren (one of each)
        Assert.Contains(leaves, l => l.Path == "assets/labels"); // ...labelStaffRoutes
        Assert.Contains(leaves, l => l.Path == "r/:token"); // children: [...]
        Assert.Contains(leaves, l => l.Path == "work/:id/closeout"); // loadChildren technicianRoutes
        Assert.Contains(leaves, l => l.Path == "reports/kpi/targets"); // loadChildren REPORTS_ROUTES with ...([ ]).map()
        Assert.Contains(leaves, l => l.Path == "password-reset" || l.Path.StartsWith("password-reset/", StringComparison.Ordinal)); // children: identityPublicRoutes

        // the allow-list holds real routes only (no stale entries)
        Assert.All(RouteAllowList.Keys, k => Assert.Contains(leaves, l => l.Path == k));

        var unreached = Unreached(leaves, LinkTargets(FrontendSources()), RouteAllowList);
        foreach (var u in unreached) output.WriteLine($"UNREACHED /{u.Path} ({u.File})");
        Assert.True(unreached.Count == 0, $"{unreached.Count} route(s) without a menu item, link or redirect (link it, remove it as dead, or allow-list it with a reason): " +
            string.Join("; ", unreached.Select(u => $"/{u.Path} ({u.File})")));
    }

    [Fact] // REL-R7-2-AC4 negative control: a route nobody links is reported (an id link does not reach a literal sibling; an api call is not a link);
    // a menu route, an id link, a template link, a redirect target and a parent's default redirect are not
    public void REL_R7_2_AC4_GivenARouteWithoutLink_WhenChecked_ThenReported()
    {
        var leaves = new List<RouteLeaf>
        {
            new("parts", null, "f"), new("parts/:id", null, "f"), new("parts/:id/edit", null, "f"), new("parts/orphan", null, "f"),
            new("my-day", "work/my", "f"), new("work/my", null, "f"), new("reports/hidden", null, "f"),
            new("clocks", "clocks/templates", "f", IsDefault: true), new("clocks/templates", null, "f"),
        };
        var src = new[]
        {
            ("menu.ts", "{ label: 'Parts', route: '/parts', icon: 'box', permission: 'inventory.view' }, { label: 'My day', route: '/scheduling/my-day' }"),
            ("a.html", "<a [routerLink]=\"['/parts', p.id]\">x</a> <a [routerLink]=\"`/parts/${p.id}/edit`\">e</a>"),
            ("b.ts", "this.api.get('/reports/hidden'); this.http.get<X>(`/parts/orphan`)"),
        };
        var unreached = Unreached(leaves, LinkTargets(src), new Dictionary<string, string>()).Select(u => u.Path).ToArray();
        Assert.Equal(["my-day", "parts/orphan", "reports/hidden"], unreached.Order(StringComparer.Ordinal).ToArray());
    }
}
