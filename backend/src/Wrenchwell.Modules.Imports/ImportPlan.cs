using Wrenchwell.Modules.Imports.Contracts;

namespace Wrenchwell.Modules.Imports;

/// <summary>Result of the header check (step 2): errors refuse the file; warnings (unknown columns) are shown and the column ignored.</summary>
public sealed record HeaderCheck(IReadOnlyList<string> Errors, IReadOnlyList<string> Warnings, IReadOnlyDictionary<string, int> ColumnIndex);

/// <summary>One row ready to apply: its template values, its external key and the errors the framework found before the template runs.</summary>
public sealed record PlannedRow(int RowNumber, IReadOnlyDictionary<string, string?> Values, string? ExternalKey, IReadOnlyList<ImportMessage> PreErrors);

/// <summary>
/// The framework's own checks, independent of any template and free of I/O (unit-tested): header against the template
/// version, value count per row, duplicate external keys inside the file (every occurrence is an error), parent
/// cycles inside the file and the apply order (parents before children, otherwise file order).
/// </summary>
public static class ImportPlan
{
    public const string ExternalKeyColumn = "external_key";

    /// <summary>Columns of the error file; ignored without a warning when an error file is uploaded again after fixing it.</summary>
    public const string RowNumberColumn = "row_number";
    public const string ErrorColumn = "error";

    /// <summary>Run 7 ONB-R7-5 (spec 3.1): at most this many pairs in a column mapping; each header name and column name 1 to 100 characters.</summary>
    public const int MaxMapPairs = 100;

    public const int MaxMapName = 100;

    /// <summary>
    /// Run 7 ONB-R7-5 (RB-13): THE one mapping function, used by upload, dry run, commit, redaction and the error file. Answers the
    /// effective header: each source header (trimmed) named in <paramref name="map"/> is replaced by its template column, in the same
    /// position; every other header keeps its position and text. No map (null or empty) leaves the header as it is. The stored file is never
    /// changed: the mapping is applied to the header each time the file is read.
    /// </summary>
    public static IReadOnlyList<string> ApplyMap(IReadOnlyList<string> header, IReadOnlyDictionary<string, string>? map)
    {
        if (map is null || map.Count == 0) return header;
        return header.Select(h => map.TryGetValue(h.Trim(), out var target) ? target : h).ToList();
    }

    /// <summary>
    /// Run 7 ONB-R7-5: checks a column mapping against the file header and the template (pure). Returns the problem in plain words, or
    /// null when the map is acceptable: at most <see cref="MaxMapPairs"/> pairs, names 1 to <see cref="MaxMapName"/> characters, every
    /// source a header of the file, every target a column of the template, no two sources to one target. A required column left uncovered
    /// is found afterwards by the header check on the mapped header.
    /// </summary>
    public static string? CheckMap(IReadOnlyList<string> header, IReadOnlyDictionary<string, string> map, IReadOnlyList<ImportColumn> columns)
    {
        if (map.Count > MaxMapPairs) return $"The column mapping has {map.Count} pairs; at most {MaxMapPairs} are allowed.";
        var sources = header.Select(h => h.Trim()).ToHashSet(StringComparer.Ordinal);
        var known = columns.Select(c => c.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var (source, target) in map)
        {
            if (source.Trim().Length is 0 or > MaxMapName || (target ?? string.Empty).Trim().Length is 0 or > MaxMapName)
            {
                return $"Each mapped header and column name must have 1 to {MaxMapName} characters.";
            }

            if (!sources.Contains(source.Trim())) return $"The column mapping names \"{source.Trim()}\", which is not a column of the file.";
            if (!known.Contains(target!.Trim())) return $"The column mapping names \"{target.Trim()}\", which is not a column of this template.";
        }

        if (map.Values.GroupBy(v => v.Trim(), StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1) is { } twice)
        {
            return $"Two file columns are mapped to the template column \"{twice.Key}\". Map each template column from one file column only.";
        }

        return null;
    }

    public static HeaderCheck CheckHeader(IReadOnlyList<string> header, IReadOnlyList<ImportColumn> columns) => CheckHeader(header, columns, null);

    /// <summary>R7a (F130): as above, with the template's header aliases (alias to column name) read as their column.</summary>
    public static HeaderCheck CheckHeader(IReadOnlyList<string> header, IReadOnlyList<ImportColumn> columns, IReadOnlyDictionary<string, string>? aliases) =>
        CheckHeader(header, columns, aliases, false);

    /// <summary>
    /// Run 7 ONB-R7-5: as above; with <paramref name="quietUnknown"/> (a mapped file) a column that is not a template column is ignored
    /// without the "Unknown column" warning, because the person chose to leave it out of the mapping.
    /// </summary>
    public static HeaderCheck CheckHeader(IReadOnlyList<string> header, IReadOnlyList<ImportColumn> columns, IReadOnlyDictionary<string, string>? aliases, bool quietUnknown)
    {
        var errors = new List<string>();
        var warnings = new List<string>();
        var index = new Dictionary<string, int>(StringComparer.Ordinal);
        var known = columns.Select(c => c.Name).ToHashSet(StringComparer.Ordinal);
        for (var i = 0; i < header.Count; i++)
        {
            var name = header[i].Trim().ToLowerInvariant();
            if (aliases is not null && aliases.TryGetValue(name, out var canonical)) name = canonical;
            if (name.Length == 0)
            {
                errors.Add($"Column {i + 1} has no name in the header.");
                continue;
            }

            if (index.ContainsKey(name))
            {
                errors.Add($"Column \"{name}\" appears more than once in the header.");
                continue;
            }

            if (name is RowNumberColumn or ErrorColumn) continue;
            if (!known.Contains(name))
            {
                if (!quietUnknown) warnings.Add($"Unknown column \"{header[i].Trim()}\" is ignored.");
                continue;
            }

            index[name] = i;
        }

        foreach (var c in columns.Where(c => c.Required && !index.ContainsKey(c.Name))) errors.Add($"Required column \"{c.Name}\" is missing.");
        return new HeaderCheck(errors, warnings, index);
    }

    public static List<PlannedRow> Plan(CsvDocument doc, HeaderCheck header, IReadOnlyList<ImportColumn> columns, string? parentColumn)
    {
        var rows = new List<(CsvRow Row, Dictionary<string, string?> Values, string? Key, List<ImportMessage> Errors)>();
        foreach (var r in doc.Rows)
        {
            var errors = new List<ImportMessage>();
            var extra = r.Cells.Skip(doc.Header.Count).Any(c => !string.IsNullOrWhiteSpace(c));
            if (r.Cells.Count < doc.Header.Count || extra)
            {
                errors.Add(new ImportMessage(null, $"The row has {r.Cells.Count} values; the header has {doc.Header.Count}. Check for a missing or extra comma."));
            }

            var values = new Dictionary<string, string?>(StringComparer.Ordinal);
            foreach (var c in columns)
            {
                values[c.Name] = header.ColumnIndex.TryGetValue(c.Name, out var i) && i < r.Cells.Count && !string.IsNullOrWhiteSpace(r.Cells[i]) ? r.Cells[i].Trim() : null;
            }

            var key = values.GetValueOrDefault(ExternalKeyColumn);
            rows.Add((r, values, key, errors));
        }

        // duplicate external keys inside one file: every occurrence is an error (AST-08)
        foreach (var g in rows.Where(x => x.Key is not null).GroupBy(x => x.Key!, StringComparer.Ordinal).Where(g => g.Count() > 1))
        {
            var numbers = string.Join(", ", g.Select(x => x.Row.RowNumber));
            foreach (var x in g) x.Errors.Add(new ImportMessage(ExternalKeyColumn, $"The external key {g.Key} appears more than once in this file (rows {numbers})."));
        }

        if (parentColumn is null) return rows.Select(x => new PlannedRow(x.Row.RowNumber, x.Values, x.Key, x.Errors)).ToList();

        // parent links inside the file: key -> parent key, only for keys that occur exactly once
        var byKey = rows.Where(x => x.Key is not null).GroupBy(x => x.Key!, StringComparer.Ordinal).Where(g => g.Count() == 1)
            .ToDictionary(g => g.Key, g => g.Single(), StringComparer.Ordinal);
        string? ParentInFile(string key)
        {
            var p = byKey[key].Values.GetValueOrDefault(parentColumn);
            return p is not null && byKey.ContainsKey(p) ? p : null;
        }

        var onCycle = new HashSet<string>(StringComparer.Ordinal);
        var done = new HashSet<string>(StringComparer.Ordinal);
        foreach (var start in byKey.Keys)
        {
            if (done.Contains(start)) continue;
            var path = new List<string>();
            var position = new Dictionary<string, int>(StringComparer.Ordinal);
            var k = start;
            while (k is not null && !done.Contains(k))
            {
                if (position.TryGetValue(k, out var at))
                {
                    var cycle = path.Skip(at).ToList();
                    var numbers = string.Join(", ", cycle.Select(c => byKey[c].Row.RowNumber).Order());
                    foreach (var c in cycle)
                    {
                        onCycle.Add(c);
                        byKey[c].Errors.Add(new ImportMessage(parentColumn, $"The parent links of rows {numbers} form a cycle in this file."));
                    }

                    break;
                }

                position[k] = path.Count;
                path.Add(k);
                k = ParentInFile(k);
            }

            foreach (var p in path) done.Add(p);
        }

        // depth inside the file: parents (depth 0) before their children; a cycle member keeps its file position
        var depth = new Dictionary<string, int>(StringComparer.Ordinal);
        int Depth(string key)
        {
            if (depth.TryGetValue(key, out var d)) return d;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var n = 0;
            var p = onCycle.Contains(key) ? null : ParentInFile(key);
            while (p is not null && !onCycle.Contains(p) && seen.Add(p))
            {
                n++;
                p = ParentInFile(p);
            }

            depth[key] = n;
            return n;
        }

        return rows
            .Select(x => (x, Depth: x.Key is not null && byKey.ContainsKey(x.Key) ? Depth(x.Key) : 0))
            .OrderBy(t => t.Depth).ThenBy(t => t.x.Row.RowNumber)
            .Select(t => new PlannedRow(t.x.Row.RowNumber, t.x.Values, t.x.Key, t.x.Errors))
            .ToList();
    }
}
