using System.Runtime.Loader;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Config.Contracts;
using Wrenchwell.Modules.Rules.Contracts;
using Wrenchwell.Packs.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Rules;

/// <summary>
/// Rules as data (PLT-37): versioned rule sets with cited, dated values; approved versions are immutable
/// (tg_rule_set_freeze); an organization version is a draft until a different person approves it (AC6); approving
/// supersedes the organization's previous version from the new effective date. Lookups are as-of a date.
/// </summary>
public sealed class RulesService(AppDbContext db, ActorContext actor, IAuditWriter audit, IClock clock, RuleLookup lookup, IApprovalPolicy approvals)
{
    // R6f finding 5 (D84), R6g items 3 and 4 (D87): platform rule sets that hold security settings or limits are the
    // operator's, never an organization's to override (the list and its reasons: RuleSets.PlatformOnly)
    private const string PlatformOnlyMessage = "This rule set holds security settings or limits; it cannot be overridden by an organization.";
    private const string CloseoutRuleSet = "workorders.closeout";
    private const string CloseoutMessage = "Change the closeout settings on the Closeout settings screen.";

    public async Task<IReadOnlyList<RuleSetSummary>> SetsAsync(CancellationToken ct = default)
    {
        var sets = await db.Set<RuleSet>().ToListAsync(ct);
        var packs = await db.Set<Pack>().ToDictionaryAsync(p => p.Id, p => p.Code, ct);
        var today = await BusinessDate.TodayAsync(db, ct);
        return sets.GroupBy(s => s.Name).OrderBy(g => g.Key).Select(g =>
        {
            var current = g.Where(s => s.Status == "approved" && s.EffectiveFrom <= today && (s.EffectiveTo == null || s.EffectiveTo > today))
                .Where(s => s.OrgId == null || !RuleSets.IgnoresOrganizationVersions(s.Name)) // the lookup ignores these (R6g item 4)
                .OrderBy(s => s.OrgId == null).ThenByDescending(s => s.Version).FirstOrDefault();
            var pack = g.Select(s => s.OwnerPackId).FirstOrDefault(p => p != null);
            return new RuleSetSummary(g.Key, pack is { } p ? packs.GetValueOrDefault(p) : null, g.Count(), current?.Version,
                current is null ? null : current.OrgId is null ? "platform" : "organization", current?.EffectiveFrom, current?.SourceCitation);
        }).ToList();
    }

    public async Task<IReadOnlyList<RuleSetVersionView>> VersionsAsync(string name, CancellationToken ct = default)
    {
        var sets = await db.Set<RuleSet>().Where(s => s.Name == name).OrderByDescending(s => s.OrgId != null).ThenByDescending(s => s.Version).ToListAsync(ct);
        if (sets.Count == 0) throw new NotFoundException("Rule set");
        var ids = sets.Select(s => s.Id).ToList();
        var values = await db.Set<RuleValue>().Where(v => ids.Contains(v.RuleSetId)).OrderBy(v => v.RuleKey).ThenBy(v => v.EffectiveFrom).ToListAsync(ct);
        var users = sets.SelectMany(s => new[] { s.CreatedBy, s.ApprovedBy ?? Guid.Empty }).Distinct().ToList();
        var names = await db.Set<AppUser>().Where(u => users.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        var packs = await db.Set<Pack>().ToDictionaryAsync(p => p.Id, p => p.Code, ct);
        return sets.Select(s => new RuleSetVersionView(s.Id, s.Name, s.Version, s.OrgId is null ? (s.OwnerPackId is null ? "platform" : "pack") : "organization",
            s.OwnerPackId is { } p ? packs.GetValueOrDefault(p) : null, s.Status, s.SourceCitation, s.EffectiveFrom, s.EffectiveTo, s.CreatedBy,
            s.OrgId is null ? "System" : names.GetValueOrDefault(s.CreatedBy), s.ApprovedBy, s.ApprovedBy is { } a ? names.GetValueOrDefault(a) : null, s.ApprovedAt,
            values.Where(v => v.RuleSetId == s.Id).Select(View).ToList())).ToList();
    }

    public async Task<Guid> DraftAsync(DraftRuleSetRequest req, CancellationToken ct = default)
    {
        var orgId = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var errors = new Dictionary<string, string[]>();
        if (!await db.Set<RuleSet>().AnyAsync(s => s.Name == req.Name && s.OrgId == null, ct)) errors["name"] = ["Only platform or pack rule sets can be overridden."];
        else if (RuleSets.IsPlatformOnly(req.Name)) errors["name"] = [PlatformOnlyMessage];
        // Review fix round 2 (28): the closeout settings are drafted and approved on their own screen (range checks); no generic draft
        else if (req.Name == CloseoutRuleSet) errors["name"] = [CloseoutMessage];
        // R6f finding 5 (D84): no back-dating; an organization version starts on its business date or later
        if (req.EffectiveFrom < await BusinessDate.TodayAsync(db, ct)) errors["effectiveFrom"] = ["An organization version cannot start before today."];
        if (string.IsNullOrWhiteSpace(req.SourceCitation)) errors["sourceCitation"] = ["A source citation is required."];
        if (req.Values is null || req.Values.Count == 0) errors["values"] = ["Give at least one value."];
        foreach (var v in req.Values ?? [])
        {
            var kinds = new object?[] { v.Number, v.Bool, v.Text, v.Date, v.Json }.Count(x => x is not null);
            if (string.IsNullOrWhiteSpace(v.Key) || kinds != 1) errors[$"values.{v.Key}"] = ["Each value needs a key and exactly one value."];
            else if (RuleValueFloors.ErrorFor(req.Name, v.Key.Trim(), v.Number) is { } floor) errors[$"values.{v.Key.Trim()}"] = [floor]; // Run 16 R4 (FX16-13)
        }

        if (errors.Count > 0) throw new ValidationException(errors);
        var version = (await db.Set<RuleSet>().Where(s => s.Name == req.Name && s.OrgId == orgId).MaxAsync(s => (int?)s.Version, ct) ?? 0) + 1;
        var set = new RuleSet
        {
            OrgId = orgId, Id = Ids.New(), Name = req.Name, Version = version, SourceCitation = req.SourceCitation.Trim(), EffectiveFrom = req.EffectiveFrom, Status = "draft",
        };
        db.Add(set);
        foreach (var v in req.Values!)
        {
            db.Add(new RuleValue
            {
                OrgId = orgId, Id = Ids.New(), RuleSetId = set.Id, RuleKey = v.Key.Trim(), ValueKind = v.Number is not null ? "number" : v.Bool is not null ? "bool" : v.Text is not null ? "text" : v.Date is not null ? "date" : "json",
                ValueNumber = v.Number, ValueBool = v.Bool, ValueText = v.Text, ValueDate = v.Date, ValueJson = v.Json, Unit = v.Unit, Citation = v.Citation ?? req.SourceCitation.Trim(),
                EffectiveFrom = req.EffectiveFrom,
            });
        }

        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("rule_set.drafted", "rule_set", set.Id, null, new { set.Name, set.Version, set.EffectiveFrom, values = req.Values.Select(v => v.Key).ToList() }), ct);
        return set.Id;
    }

    public async Task ApproveAsync(Guid id, CancellationToken ct = default)
    {
        var set = await db.Set<RuleSet>().SingleOrDefaultAsync(s => s.Id == id && s.OrgId != null, ct) ?? throw new NotFoundException("Rule set version");
        if (set.Status != "draft") throw new ConflictException("Only a draft can be approved; approved versions are immutable.");
        // R6g item 4 (D87): a draft of a platform-only set (drafted before R6f closed the draft path) can never be approved
        if (RuleSets.IsPlatformOnly(set.Name)) throw new ConflictException(PlatformOnlyMessage);
        // Review fix round 1 (4, ruling RS): the closeout settings have their own approval (lock, range checks, settings_updated audit)
        if (set.Name == CloseoutRuleSet) // the Work module owns this rule set (Rules cannot reference it)
            throw new ConflictException("Approve closeout settings changes on the Closeout settings screen (POST /work-orders/settings/closeout/{draftId}/approve).");
        // R6f observation 7 (D84): rule data is regulated content, so its separation of duties is fixed, not a setting
        approvals.EnsureSeparateApprover(set.CreatedBy, actor.ActorId, "You created this draft; another person must approve it.");
        var previous = await db.Set<RuleSet>().Where(s => s.Name == set.Name && s.OrgId == set.OrgId && s.Status == "approved" && s.Id != set.Id).ToListAsync(ct);
        foreach (var p in previous)
        {
            p.Status = "superseded";
            if (p.EffectiveTo is null || p.EffectiveTo > set.EffectiveFrom) p.EffectiveTo = set.EffectiveFrom > p.EffectiveFrom ? set.EffectiveFrom : null;
        }

        set.Status = "approved";
        set.ApprovedBy = actor.ActorId;
        set.ApprovedAt = clock.UtcNow;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("rule_set.approved", "rule_set", set.Id, new { status = "draft" }, new { status = "approved", set.Name, set.Version }), ct);
    }

    public async Task<AsOfValue> LookupAsync(string set, string key, DateOnly? asOf, CancellationToken ct = default)
    {
        var date = asOf ?? await BusinessDate.TodayAsync(db, ct);
        try
        {
            var v = await lookup.GetAsync(set, key, date, ct);
            return new AsOfValue(v.SetName, v.SetVersion, v.Key, v.Number, v.Bool, v.Text, v.Json, v.Unit, v.Citation, date, v.EffectiveFrom, v.EffectiveTo);
        }
        catch (InvalidOperationException)
        {
            throw new NotFoundException("Rule value");
        }
    }

    public async Task<IReadOnlyList<PackView>> PacksAsync(CancellationToken ct = default)
    {
        var packs = await db.Set<Pack>().OrderBy(p => p.Code).ToListAsync(ct);
        var content = await db.Set<PackContentVersion>().OrderByDescending(c => c.ReleasedOn).ToListAsync(ct);
        return packs.Select(p => new PackView(p.Id, p.Code, p.Name, p.InstalledVersion, p.Status,
            content.Where(c => c.PackId == p.Id).Select(c => new PackContentView(c.Id, c.Version, c.SourceCitation, c.EffectiveFrom, c.EffectiveTo, c.ReleasedOn, c.Status, c.ContentsSummary)).ToList())).ToList();
    }

    private static RuleValueView View(RuleValue v) => new(v.RuleKey, v.ValueKind, v.ValueNumber, v.ValueText, v.ValueBool, v.ValueDate, v.ValueJson, v.Unit, v.Citation, v.EffectiveFrom, v.EffectiveTo);
}

/// <summary>A pack content file failed validation; the message names the field. Existing content stays active.</summary>
public sealed class PackContentException(string file, string field, string message) : Exception($"{file}: {field}: {message}")
{
    public string File { get; } = file;

    public string Field { get; } = field;
}

/// <summary>
/// Loads pack content files (*.pack.json) from the configured pack folder as ww_owner, one transaction per file
/// (PLT-37 AC3/AC4): new content is available with version, citation and effective dates without a code release;
/// a file missing a citation or effective date is refused with the field named and nothing it contains is written.
/// Extension assemblies named by a pack are loaded in their own AssemblyLoadContext and registered by interface.
/// </summary>
public static class PackLoader
{
    public sealed record LoadResult(IReadOnlyList<string> Loaded, IReadOnlyList<PackContentException> Refused, IReadOnlyList<IPackExtension> Extensions);

    public static async Task<LoadResult> LoadFolderAsync(DatabaseOptions db, string folder, CancellationToken ct = default)
    {
        var loaded = new List<string>();
        var refused = new List<PackContentException>();
        var extensions = new List<IPackExtension>();
        if (!Directory.Exists(folder)) return new LoadResult(loaded, refused, extensions);
        foreach (var file in Directory.GetFiles(folder, "*.pack.json").Order(StringComparer.Ordinal))
        {
            try
            {
                var pack = Parse(file);
                await WriteAsync(db, pack, ct);
                if (pack.ExtensionAssembly is { } asm) extensions.AddRange(LoadExtensions(Path.Combine(folder, asm), pack.Code));
                loaded.Add($"{pack.Code} {pack.Content.Version}");
            }
            catch (PackContentException e)
            {
                refused.Add(e);
            }
        }

        return new LoadResult(loaded, refused, extensions);
    }

    internal sealed record PackFile(string Code, string Name, string InstalledVersion, string? ExtensionAssembly, Content Content);

    internal sealed record Content(string Version, string Citation, DateOnly EffectiveFrom, DateOnly? EffectiveTo, DateOnly ReleasedOn, string Summary, IReadOnlyList<SetFile> RuleSets);

    internal sealed record SetFile(string Name, int Version, string Citation, DateOnly EffectiveFrom, DateOnly? EffectiveTo, IReadOnlyList<ValueFile> Values);

    internal sealed record ValueFile(string Key, string Kind, JsonElement Value, string? Unit, string Citation);

    internal static PackFile Parse(string file) => ParseText(Path.GetFileName(file), System.IO.File.ReadAllText(file));

    /// <summary>Run 12 R1b (F523): the rule sets of a file the one manifest reader (PackManifestValidator) already accepted, from its text.</summary>
    internal static PackFile ParseText(string name, string text)
    {
        JsonElement root;
        try
        {
            root = JsonDocument.Parse(text).RootElement;
        }
        catch (JsonException e)
        {
            throw new PackContentException(name, "file", "not valid JSON: " + e.Message);
        }

        string Str(JsonElement e, string field, string path)
        {
            if (!e.TryGetProperty(field, out var v) || v.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(v.GetString()))
            {
                throw new PackContentException(name, path + field, "is required");
            }

            return v.GetString()!;
        }

        DateOnly Date(JsonElement e, string field, string path) =>
            DateOnly.TryParseExact(Str(e, field, path), "yyyy-MM-dd", out var d) ? d : throw new PackContentException(name, path + field, "must be a date (yyyy-MM-dd)");

        DateOnly? OptDate(JsonElement e, string field, string path) => e.TryGetProperty(field, out var v) && v.ValueKind == JsonValueKind.String ? Date(e, field, path) : null;

        var pack = root.TryGetProperty("pack", out var p) ? p : throw new PackContentException(name, "pack", "is required");
        var content = root.TryGetProperty("content", out var c) ? c : throw new PackContentException(name, "content", "is required");
        var sets = new List<SetFile>();
        if (content.TryGetProperty("ruleSets", out var rs))
        {
            var i = 0;
            foreach (var s in rs.EnumerateArray())
            {
                var path = $"content.ruleSets[{i++}].";
                var values = new List<ValueFile>();
                var j = 0;
                foreach (var v in s.GetProperty("values").EnumerateArray())
                {
                    var vp = $"{path}values[{j++}].";
                    var kind = Str(v, "kind", vp);
                    if (kind is not ("number" or "text" or "bool" or "date" or "json")) throw new PackContentException(name, vp + "kind", "must be number, text, bool, date or json");
                    values.Add(new ValueFile(Str(v, "key", vp), kind, v.GetProperty("value"), v.TryGetProperty("unit", out var u) ? u.GetString() : null, Str(v, "citation", vp)));
                }

                sets.Add(new SetFile(Str(s, "name", path), s.TryGetProperty("version", out var ver) ? ver.GetInt32() : throw new PackContentException(name, path + "version", "is required"),
                    Str(s, "citation", path), Date(s, "effectiveFrom", path), OptDate(s, "effectiveTo", path), values));
            }
        }

        var code = Str(pack, "code", "pack.");
        if (!System.Text.RegularExpressions.Regex.IsMatch(code, "^[a-z][a-z0-9_]*$")) throw new PackContentException(name, "pack.code", "must be lower case letters, digits and underscores");
        return new PackFile(code, Str(pack, "name", "pack."), Str(pack, "version", "pack."), pack.TryGetProperty("extensionAssembly", out var ea) ? ea.GetString() : null,
            new Content(Str(content, "version", "content."), Str(content, "citation", "content."), Date(content, "effectiveFrom", "content."), OptDate(content, "effectiveTo", "content."),
                Date(content, "releasedOn", "content."), Str(content, "summary", "content."), sets));
    }

    private static async Task WriteAsync(DatabaseOptions options, PackFile pack, CancellationToken ct)
    {
        await using var conn = new NpgsqlConnection(options.OwnerConnectionString("wrenchwell-packs"));
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var actor = SystemActor.Id;
        var packId = (Guid)(await Scalar(conn, """
            INSERT INTO platform.pack (id, code, name, installed_version, status, created_by, updated_by)
            VALUES (uuidv7(), @code, @name, @ver, 'installed', @a, @a)
            ON CONFLICT (code) DO UPDATE SET installed_version = EXCLUDED.installed_version, name = EXCLUDED.name, updated_by = EXCLUDED.updated_by,
              row_version = platform.pack.row_version + 1
            RETURNING id
            """, ct, ("code", pack.Code), ("name", pack.Name), ("ver", pack.InstalledVersion), ("a", actor)))!;
        var exists = (bool)(await Scalar(conn, "SELECT EXISTS (SELECT 1 FROM platform.pack_content_version WHERE pack_id = @p AND version = @v)", ct, ("p", packId), ("v", pack.Content.Version)))!;
        if (exists)
        {
            await tx.CommitAsync(ct);
            return; // already loaded: idempotent
        }

        await Exec(conn, """
            INSERT INTO platform.pack_content_version (id, pack_id, version, source_citation, effective_from, effective_to, released_on, status, contents_summary, created_by, updated_by)
            VALUES (uuidv7(), @p, @v, @c, @f, @t, @r, 'active', @s, @a, @a)
            """, ct, ("p", packId), ("v", pack.Content.Version), ("c", pack.Content.Citation), ("f", pack.Content.EffectiveFrom), ("t", (object?)pack.Content.EffectiveTo ?? DBNull.Value),
            ("r", pack.Content.ReleasedOn), ("s", pack.Content.Summary), ("a", actor));
        await WriteRuleSetsAsync(conn, packId, pack.Content.RuleSets, actor, ct);
        await tx.CommitAsync(ct);
    }

    /// <summary>The approved platform rule sets of a pack content version and their values (the old folder loader and the Run 12 loader, F523).</summary>
    internal static async Task WriteRuleSetsAsync(NpgsqlConnection conn, Guid packId, IReadOnlyList<SetFile> sets, Guid actor, CancellationToken ct)
    {
        foreach (var s in sets)
        {
            // Run 14 R1 (F1305, RS rules integrity; Rulings for Owner): a cumulative content file re-ships the rule sets of earlier versions. A
            // (name, version) already loaded for the pack with the same values is skipped; the same (name, version) with other values is refused
            // (registration_failed, the whole load rolls back): a changed value needs a new rule-set version, never a silent overwrite
            if (await Scalar(conn, "SELECT id FROM rules.rule_set WHERE org_id IS NULL AND name = @n AND version = @v", ct, ("n", s.Name), ("v", s.Version)) is Guid existingId)
            {
                if (await SameValuesAsync(conn, existingId, s, ct)) continue;
                throw new InvalidOperationException($"Rule set {s.Name} version {s.Version} is already loaded with other values; give the changed rule set a new version.");
            }

            var setId = (Guid)(await Scalar(conn, """
                INSERT INTO rules.rule_set (org_id, id, name, owner_pack_id, version, source_citation, effective_from, effective_to, status, created_by, updated_by)
                VALUES (NULL, uuidv7(), @n, @p, @v, @c, @f, @t, 'approved', @a, @a) RETURNING id
                """, ct, ("n", s.Name), ("p", packId), ("v", s.Version), ("c", s.Citation), ("f", s.EffectiveFrom), ("t", (object?)s.EffectiveTo ?? DBNull.Value), ("a", actor)))!;
            foreach (var v in s.Values)
            {
                await using var cmd = new NpgsqlCommand("""
                    INSERT INTO rules.rule_value (org_id, id, rule_set_id, rule_key, value_kind, value_number, value_text, value_bool, value_date, value_json, unit, citation, effective_from, effective_to, created_by, updated_by)
                    VALUES (NULL, uuidv7(), @s, @k, @kind, @num, @txt, @b, @d, @j, @u, @c, @f, @t, @a, @a)
                    """, conn);
                cmd.Parameters.AddWithValue("s", setId);
                cmd.Parameters.AddWithValue("k", v.Key);
                cmd.Parameters.AddWithValue("kind", v.Kind);
                cmd.Parameters.Add(new NpgsqlParameter("num", NpgsqlDbType.Numeric) { Value = v.Kind == "number" ? v.Value.GetDecimal() : DBNull.Value });
                cmd.Parameters.Add(new NpgsqlParameter("txt", NpgsqlDbType.Text) { Value = v.Kind == "text" ? v.Value.GetString()! : DBNull.Value });
                cmd.Parameters.Add(new NpgsqlParameter("b", NpgsqlDbType.Boolean) { Value = v.Kind == "bool" ? v.Value.GetBoolean() : DBNull.Value });
                cmd.Parameters.Add(new NpgsqlParameter("d", NpgsqlDbType.Date) { Value = v.Kind == "date" ? DateOnly.Parse(v.Value.GetString()!, System.Globalization.CultureInfo.InvariantCulture) : DBNull.Value });
                cmd.Parameters.Add(new NpgsqlParameter("j", NpgsqlDbType.Jsonb) { Value = v.Kind == "json" ? v.Value.GetRawText() : DBNull.Value });
                cmd.Parameters.Add(new NpgsqlParameter("u", NpgsqlDbType.Text) { Value = (object?)v.Unit ?? DBNull.Value });
                cmd.Parameters.AddWithValue("c", v.Citation);
                cmd.Parameters.AddWithValue("f", s.EffectiveFrom);
                cmd.Parameters.Add(new NpgsqlParameter("t", NpgsqlDbType.Date) { Value = (object?)s.EffectiveTo ?? DBNull.Value });
                cmd.Parameters.AddWithValue("a", actor);
                await cmd.ExecuteNonQueryAsync(ct);
            }
        }
    }

    /// <summary>
    /// Run 14 R1 (F1305): whether a loaded platform rule-set version holds exactly the file's keys, kinds and values. Run 14 review fix R1-2:
    /// and the same set-level effective_from, effective_to and source_citation, and per value the same citation and dates (a moved date or a
    /// changed citation under the same version is a changed rule set, refused like a changed value).
    /// </summary>
    private static async Task<bool> SameValuesAsync(NpgsqlConnection conn, Guid setId, SetFile s, CancellationToken ct)
    {
        await using (var head = new NpgsqlCommand("SELECT effective_from, effective_to, source_citation FROM rules.rule_set WHERE id = @s", conn))
        {
            head.Parameters.AddWithValue("s", setId);
            await using var r = await head.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct)) return false;
            var from = r.GetFieldValue<DateOnly>(0);
            DateOnly? to = r.IsDBNull(1) ? null : r.GetFieldValue<DateOnly>(1);
            var citation = r.IsDBNull(2) ? null : r.GetString(2);
            if (from != s.EffectiveFrom || to != s.EffectiveTo || !string.Equals(citation, s.Citation, StringComparison.Ordinal)) return false;
        }

        var stored = new Dictionary<string, string>(StringComparer.Ordinal);
        var meta = new Dictionary<string, (string? Citation, DateOnly? From, DateOnly? To)>(StringComparer.Ordinal);
        await using (var cmd = new NpgsqlCommand("""
            SELECT rule_key, value_kind, coalesce(value_number::text, value_text, value_bool::text, value_date::text, value_json::text, ''), citation, effective_from, effective_to
            FROM rules.rule_value WHERE rule_set_id = @s
            """, conn))
        {
            cmd.Parameters.AddWithValue("s", setId);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                stored[r.GetString(0)] = r.GetString(1) + ":" + r.GetString(2);
                meta[r.GetString(0)] = (r.IsDBNull(3) ? null : r.GetString(3), r.IsDBNull(4) ? null : r.GetFieldValue<DateOnly>(4), r.IsDBNull(5) ? null : r.GetFieldValue<DateOnly>(5));
            }
        }

        if (stored.Count != s.Values.Count) return false;
        foreach (var v in s.Values)
        {
            if (!stored.TryGetValue(v.Key, out var got)) return false;
            var m = meta[v.Key];
            if (!string.Equals(m.Citation, v.Citation, StringComparison.Ordinal) || m.From != s.EffectiveFrom || m.To != s.EffectiveTo) return false;
            var want = v.Kind switch
            {
                "number" => v.Value.GetDecimal().ToString(System.Globalization.CultureInfo.InvariantCulture),
                "text" => v.Value.GetString() ?? string.Empty,
                "bool" => v.Value.GetBoolean() ? "true" : "false",
                "date" => v.Value.GetString() ?? string.Empty,
                _ => System.Text.Json.JsonDocument.Parse(v.Value.GetRawText()).RootElement.GetRawText(),
            };
            var parts = got.Split(':', 2);
            if (parts[0] != v.Kind) return false;
            if (v.Kind == "number" ? decimal.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture) != v.Value.GetDecimal()
                : v.Kind == "json" ? !System.Text.Json.Nodes.JsonNode.DeepEquals(System.Text.Json.Nodes.JsonNode.Parse(parts[1]), System.Text.Json.Nodes.JsonNode.Parse(want))
                : parts[1] != want) return false;
        }

        return true;
    }

    private static IEnumerable<IPackExtension> LoadExtensions(string assemblyPath, string packCode)
    {
        if (!System.IO.File.Exists(assemblyPath)) throw new PackContentException(Path.GetFileName(assemblyPath), "pack.extensionAssembly", "file not found in the pack folder");
        var context = new AssemblyLoadContext($"pack:{packCode}", isCollectible: false);
        var asm = context.LoadFromAssemblyPath(Path.GetFullPath(assemblyPath));
        foreach (var type in asm.GetExportedTypes().Where(t => !t.IsAbstract && typeof(IPackExtension).IsAssignableFrom(t)))
        {
            if (Activator.CreateInstance(type) is IPackExtension ext && ext.PackCode == packCode) yield return ext;
        }
    }

    private static async Task<object?> Scalar(NpgsqlConnection conn, string sql, CancellationToken ct, params (string, object)[] p)
    {
        await using var cmd = new NpgsqlCommand(sql, conn);
        foreach (var (k, v) in p) cmd.Parameters.AddWithValue(k, v);
        return await cmd.ExecuteScalarAsync(ct);
    }

    private static async Task Exec(NpgsqlConnection conn, string sql, CancellationToken ct, params (string, object)[] p)
    {
        await using var cmd = new NpgsqlCommand(sql, conn);
        foreach (var (k, v) in p) cmd.Parameters.AddWithValue(k, v);
        await cmd.ExecuteNonQueryAsync(ct);
    }
}

/// <summary>Extensions loaded from packs at start, by interface (the registry modules ask for an extension point).</summary>
public sealed class PackRegistry
{
    private readonly List<IPackExtension> _extensions = [];

    public void Register(IEnumerable<IPackExtension> extensions) => _extensions.AddRange(extensions);

    public IReadOnlyList<T> All<T>() where T : IPackExtension => _extensions.OfType<T>().ToList();
}

/// <summary>
/// Run 16 R4 (FX16-13, C6): lower bounds of rule values that a draft may not cross. The signature throttle count has a floor of 1: the way to
/// switch the lock off is the disable-count rule, so a stored 0 (read as off since the Run 15 final review) is never written again.
/// </summary>
public static class RuleValueFloors
{
    public const string ThrottleFloorText = "Use 1 or more; to switch the lock off use the disable-count rule";

    public static string? ErrorFor(string setName, string key, decimal? number) =>
        setName == RuleSets.WorkOrderSignature && key == RuleSets.SignatureFailureThrottleCount && number is { } n && n < 1 ? ThrottleFloorText : null;
}
