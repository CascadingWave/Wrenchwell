using System.Text;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Catalog.Contracts;
using Wrenchwell.Modules.Locations.Contracts;

namespace Wrenchwell.Modules.Catalog;

/// <summary>
/// Naming convention of an asset class (AST-06 part, scr-ast-class-form): literal text plus placeholders in braces.
/// Placeholders: {site}, {location}, {class}, {manufacturer}, {model}, a sequence {n} to {nnnnnn} (zero-padded to that
/// many digits), and the organization's own location node types by name in lower case with spaces as underscores
/// (for example {building}, {area}, {floor_or_area}: the short code of the nearest location of that type). Validated on
/// save; used to suggest a name and to warn (never block) when a name does not fit.
/// </summary>
public static partial class NamingPattern
{
    public static readonly string[] Fixed = ["site", "location", "class", "manufacturer", "model"];

    public sealed record Token(bool IsPlaceholder, string Text);

    /// <summary>The placeholder key of a location node type name: "Floor or area" -> "floor_or_area".</summary>
    public static string TypeKey(string typeName) => NonWord().Replace(typeName.Trim().ToLowerInvariant(), "_").Trim('_');

    public static bool IsSequence(string key) => key.Length is >= 1 and <= 6 && key.All(c => c == 'n');

    /// <summary>Splits a pattern into literal and placeholder tokens, or returns the error to show at the field.</summary>
    public static (IReadOnlyList<Token>? Tokens, string? Error) Parse(string pattern, IEnumerable<string> nodeTypeKeys)
    {
        var allowed = new HashSet<string>(Fixed.Concat(nodeTypeKeys), StringComparer.Ordinal);
        var tokens = new List<Token>();
        var literal = new StringBuilder();
        for (var i = 0; i < pattern.Length; i++)
        {
            var c = pattern[i];
            if (c == '}') return (null, "A closing brace } has no opening brace {.");
            if (c != '{')
            {
                literal.Append(c);
                continue;
            }

            var end = pattern.IndexOf('}', i + 1);
            if (end < 0) return (null, "A placeholder is not closed with }.");
            var key = pattern[(i + 1)..end].Trim().ToLowerInvariant();
            if (key.Contains('{', StringComparison.Ordinal)) return (null, "Placeholders cannot be nested.");
            if (key.Length == 0) return (null, "A placeholder {} is empty.");
            if (!allowed.Contains(key) && !IsSequence(key))
            {
                return (null, $"Unknown placeholder {{{key}}}. Use {string.Join(", ", Fixed.Select(f => "{" + f + "}"))}, {{nn}} for a number, or a location type such as {{building}}.");
            }

            if (literal.Length > 0) tokens.Add(new Token(false, literal.ToString()));
            literal.Clear();
            tokens.Add(new Token(true, key));
            i = end;
        }

        if (literal.Length > 0) tokens.Add(new Token(false, literal.ToString()));
        if (tokens.Count == 0) return (null, "Enter a naming convention or leave it blank.");
        return (tokens, null);
    }

    /// <summary>The suggestion: known values filled in, a sequence padded (or '#' per digit when no number is known), unknown values left as the placeholder.</summary>
    public static string Suggest(IReadOnlyList<Token> tokens, IReadOnlyDictionary<string, string> values, long? sequence) =>
        string.Concat(tokens.Select(t => !t.IsPlaceholder ? t.Text
            : IsSequence(t.Text) ? (sequence is { } s ? s.ToString(System.Globalization.CultureInfo.InvariantCulture).PadLeft(t.Text.Length, '0') : new string('#', t.Text.Length))
            : values.TryGetValue(t.Text, out var v) ? v : "{" + t.Text + "}"));

    /// <summary>Whether a name fits: literals and known values must match (case-insensitive), a sequence is digits, unknown values are any text.</summary>
    public static bool Matches(IReadOnlyList<Token> tokens, IReadOnlyDictionary<string, string> values, string name)
    {
        var rx = new StringBuilder("^");
        foreach (var t in tokens)
        {
            if (!t.IsPlaceholder) rx.Append(Regex.Escape(t.Text));
            else if (IsSequence(t.Text)) rx.Append(@"\d{").Append(t.Text.Length).Append(",}");
            else if (values.TryGetValue(t.Text, out var v)) rx.Append(Regex.Escape(v));
            else rx.Append(".+?");
        }

        rx.Append('$');
        return Regex.IsMatch(name.Trim(), rx.ToString(), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(250));
    }

    [GeneratedRegex(@"[^a-z0-9]+")]
    private static partial Regex NonWord();
}

/// <summary>INamingConvention for the asset builder: suggestion and fit check from the class convention (AST-06).</summary>
public sealed class NamingConventionService(AppDbContext db, ILocationDirectory locations) : INamingConvention
{
    public async Task<IReadOnlyList<string>> NodeTypeKeysAsync(CancellationToken ct = default) =>
        (await db.Set<LocationNodeType>().Select(t => t.Name).ToListAsync(ct)).Select(NamingPattern.TypeKey).Where(k => k.Length > 0).Distinct().ToList();

    public async Task<NamingCheck> SuggestOrCheckAsync(Guid classId, NamingAttributes attributes, string? proposedName = null, CancellationToken ct = default)
    {
        var cls = await db.Set<AssetClass>().Where(c => c.Id == classId).Select(c => new { c.Name, c.NamingConvention }).SingleOrDefaultAsync(ct);
        if (cls?.NamingConvention is not { } pattern) return new NamingCheck(null, null, null, null);
        var (tokens, error) = NamingPattern.Parse(pattern, await NodeTypeKeysAsync(ct));
        if (tokens is null) return new NamingCheck(pattern, null, null, error);

        var values = new Dictionary<string, string>(StringComparer.Ordinal) { ["class"] = cls.Name };
        if (!string.IsNullOrWhiteSpace(attributes.Manufacturer)) values["manufacturer"] = attributes.Manufacturer.Trim();
        if (!string.IsNullOrWhiteSpace(attributes.Model)) values["model"] = attributes.Model.Trim();
        if (attributes.LocationId is { } loc)
        {
            var path = await locations.AncestorPathAsync(loc, ct);
            if (path.Count > 0)
            {
                values["site"] = path[0].ShortCode ?? path[0].Name;
                values["location"] = path[^1].ShortCode ?? path[^1].Name;
                foreach (var p in path) values[NamingPattern.TypeKey(p.NodeTypeName)] = p.ShortCode ?? p.Name; // nearest of each type wins (path is site first)
            }
        }

        var suggestion = NamingPattern.Suggest(tokens, values, attributes.Sequence);
        if (string.IsNullOrWhiteSpace(proposedName)) return new NamingCheck(pattern, suggestion, null, null);
        var fits = NamingPattern.Matches(tokens, values, proposedName);
        return new NamingCheck(pattern, suggestion, fits, fits ? null : $"The name does not follow the class naming convention {pattern} (for example {suggestion}).");
    }
}
