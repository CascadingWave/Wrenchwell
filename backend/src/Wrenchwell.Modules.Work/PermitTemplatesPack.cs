using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Config.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.Packs.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// Run 12 R2 (SAF-01, S1, S17a, F508): the permit_templates handler. The templates are content data of the pack version (the handler checks the
/// item shapes and nothing is written at load time: the catalog has no organization); an organization's templates are written when the pack is
/// switched on (<see cref="PermitTemplatePackProvisioner"/>). Item: {code, name, legally_required, citation?, starter?, starter_label?,
/// selector? {group, flag_code, when_flag}, version {max_duration_minutes, duration_required?, cancel_signer_role?, cancel_requires_signature?,
/// retention_months | retention_days, program_review_months?, offline_start_allowed?, offline_staleness_minutes?, offline_reason?,
/// reminder_lead_minutes?, min_wait_minutes?, early_close?, anchor_field?, min_wait_condition?, fields[], signer_slots[]}}.
/// </summary>
public sealed class PermitTemplatesPackHandler : IPackContentHandler
{
    public string Key => "permit_templates";

    private const int HandlerOrder = 90;   // Run 12 R2e (WOM25): fixed key order of the pack loader
    private const int ColUnit = 2, ColFloorValue = 3, ColFloorUnit = 4;
    public int Order => HandlerOrder;

    public IEnumerable<PackProblem> Validate(string fileName, string path, JsonElement value)
    {
        var problems = new List<PackProblem>();
        if (value.ValueKind != JsonValueKind.Array)
        {
            problems.Add(new PackProblem(fileName, path, "must be a list of permit templates"));
            return problems;
        }

        var codes = new HashSet<string>(StringComparer.Ordinal);
        var i = 0;
        foreach (var item in value.EnumerateArray())
        {
            var at = $"{path}[{i++}]";
            JsonNode? node;
            try
            {
                node = JsonNode.Parse(item.GetRawText());
            }
            catch (JsonException)
            {
                node = null;
            }

            if (node is not JsonObject o)
            {
                problems.Add(new PackProblem(fileName, at, "must be an object"));
                continue;
            }

            if (PermitTemplatePackItem.Read(o, out var error) is not { } parsed)
            {
                problems.Add(new PackProblem(fileName, at, error ?? "is not a permit template"));
                continue;
            }

            if (!codes.Add(parsed.Code)) problems.Add(new PackProblem(fileName, at + ".code", $"permit template {parsed.Code} is given twice"));
            try
            {
                PermitRules.Apply(new PermitTemplateVersion(), parsed.Version);
            }
            catch (ValidationException ex)
            {
                foreach (var (field, messages) in ex.Errors) problems.Add(new PackProblem(fileName, $"{at}.version.{field}", string.Join(" ", messages)));
            }
        }

        return problems;
    }

    /// <summary>
    /// Run 12 R2c (F683, RS retention): the templates themselves are written at switch-on (the catalog has no organization), but each template
    /// with a retention period registers its OWN retention record type here, in the catalog: code <see cref="PermitRetentionTypes.Code"/>
    /// (table app.work_order_permit, trigger event cancelled, regulated, purge false, the pack's code) through the shared registration call, with a
    /// pack_default policy (org_id null) of the version period whose source floor is that period. A later content version with another period
    /// adds pack_default version n+1 when the floor is kept or raised and refuses the whole file retention_floor_lowered otherwise (the
    /// record_types rule, F523). The system never writes an organization override (the rejected F674).
    /// </summary>
    public async Task ApplyAsync(PackApplyContext context, JsonElement value, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (value.ValueKind != JsonValueKind.Array) return;
        var conn = (Npgsql.NpgsqlConnection)context.Connection;
        var i = -1;
        foreach (var element in value.EnumerateArray())
        {
            i++;
            if (JsonNode.Parse(element.GetRawText()) is not JsonObject o || PermitTemplatePackItem.Read(o, out _) is not { } item) continue;
            var period = item.Version.RetentionMonths is { } m ? (Value: m, Unit: "month") : item.Version.RetentionDays is { } d ? (Value: d, Unit: "day") : ((int Value, string Unit)?)null;
            if (period is not { } p) continue; // no period stated: no record type, nothing is stamped (D32: no period is invented)
            var code = PermitRetentionTypes.Code(context.PackCode, item.Code);
            var citation = o["citation"] is JsonValue cv && cv.TryGetValue<string>(out var c) && !string.IsNullOrWhiteSpace(c) ? c.Trim() : PermitRetentionTypes.NoCitation;
            var latest = await LatestPolicyAsync(conn, code, ct);
            if (latest is null)
            {
                var entry = new JsonArray(new JsonObject
                {
                    ["code"] = code, ["name"] = $"{item.Name} (permit retention)", ["module"] = "work", ["table"] = PermitRetentionTypes.Table, ["event"] = PermitRetentionTypes.TriggerEvent,
                    ["purge"] = false, ["regulated"] = true, ["pack_code"] = context.PackCode,
                    ["retention"] = new JsonObject
                    {
                        ["period_value"] = p.Value, ["period_unit"] = p.Unit, ["basis"] = PermitRetentionTypes.Basis, ["citation"] = citation, ["floor_value"] = p.Value,
                        ["floor_unit"] = p.Unit,
                    },
                });
                using var doc = JsonDocument.Parse(entry.ToJsonString());
                await Wrenchwell.Data.Setup.SystemSeeder.RegisterPackRecordTypesAsync(conn, doc.RootElement, context.Actor, context.PackCode, context.ContentVersionId, ct);
                continue;
            }

            if (latest.Value.PeriodValue == p.Value && latest.Value.PeriodUnit == p.Unit) continue; // the same period again: nothing to version
            var current = latest.Value.FloorValue is { } fv && latest.Value.FloorUnit is { } fu ? new RetentionFloor(fv, fu) : null;
            var verdict = RetentionFloorRule.Check(current, new RetentionFloor(p.Value, p.Unit));
            if (!verdict.Allowed)
            {
                // Run 12 R6 (SAF-68 AC5, F542): the refusal names the permit template whose floor would fall (its code, for example cse_entry)
                var named = $"Permit template {item.Code}: {verdict.Message}";
                throw new PackContentRefusedException(RetentionFloorRule.Lowered, named,
                    [new PackProblem(context.FileName, $"permit_templates[{i}].version.{(p.Unit == "day" ? "retention_days" : "retention_months")}", named)]);
            }

            await using var cmd = new Npgsql.NpgsqlCommand("""
                INSERT INTO rules.retention_policy (org_id, id, record_type_id, period_value, period_unit, trigger_event, basis, source_citation, version, effective_from, scope,
                  pack_content_version_id, anchor_kind, source_floor_value, source_floor_unit, created_by, updated_by)
                SELECT NULL, uuidv7(), t.id, @period, @unit, t.trigger_event, @basis, @cite, @version, @from, 'pack_default', @cv, 'own_event', @period, @unit, @a, @a
                FROM rules.record_type t WHERE t.code = @code
                """, conn);
            cmd.Parameters.AddWithValue("period", p.Value);
            cmd.Parameters.AddWithValue("unit", p.Unit);
            cmd.Parameters.AddWithValue("basis", PermitRetentionTypes.Basis);
            cmd.Parameters.AddWithValue("cite", citation);
            cmd.Parameters.AddWithValue("version", latest.Value.Version + 1);
            cmd.Parameters.AddWithValue("from", context.EffectiveFrom);
            cmd.Parameters.AddWithValue("cv", context.ContentVersionId);
            cmd.Parameters.AddWithValue("a", context.Actor);
            cmd.Parameters.AddWithValue("code", code);
            await cmd.ExecuteNonQueryAsync(ct);
        }
    }

    private static async Task<(int Version, int PeriodValue, string PeriodUnit, int? FloorValue, string? FloorUnit)?> LatestPolicyAsync(Npgsql.NpgsqlConnection conn, string code,
        CancellationToken ct)
    {
        await using var cmd = new Npgsql.NpgsqlCommand("""
            SELECT p.version, p.period_value, p.period_unit, p.source_floor_value, p.source_floor_unit
            FROM rules.retention_policy p JOIN rules.record_type t ON t.id = p.record_type_id
            WHERE t.code = @c AND p.org_id IS NULL AND p.scope = 'pack_default' ORDER BY p.version DESC LIMIT 1
            """, conn);
        cmd.Parameters.AddWithValue("c", code);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        if (!await r.ReadAsync(ct)) return null;
        return (r.GetInt32(0), r.GetInt32(1), r.GetString(ColUnit), r.IsDBNull(ColFloorValue) ? null : r.GetInt32(ColFloorValue), r.IsDBNull(ColFloorUnit) ? null : r.GetString(ColFloorUnit));
    }
}

/// <summary>
/// Run 12 R2c (F683, RS retention): the retention record type of a pack permit template. Its code names the pack and the template
/// ("&lt;pack&gt;_permit_&lt;template&gt;"); its policy is the pack_default the permit_templates handler registers; the cancel stamp names it.
/// </summary>
public static class PermitRetentionTypes
{
    public const string Table = "app.work_order_permit";
    public const string TriggerEvent = "cancelled";
    public const string Basis = "company_policy";
    public const string NoCitation = "none stated";

    public static string Code(string packCode, string templateCode) => $"{packCode}_permit_{templateCode}";
}

/// <summary>One permit_templates item read into the template's identity, selector and the version body (snake_case content to the API shapes).</summary>
internal sealed record PermitTemplatePackItem(string Code, string Name, bool LegallyRequired, string? SelectorGroup, string? SelectorFlagCode, bool? SelectorWhenFlag,
    SavePermitTemplateVersion Version)
{
    private static string? Str(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) && !string.IsNullOrWhiteSpace(s) ? s.Trim() : null;

    private static bool? Bool(JsonNode? n) => n is JsonValue v && v.TryGetValue<bool>(out var b) ? b : null;

    private static int? Int(JsonNode? n) => n is JsonValue v && v.TryGetValue<int>(out var i) ? i : null;

    public static PermitTemplatePackItem? Read(JsonObject o, out string? error)
    {
        error = null;
        var code = Str(o["code"]);
        var name = Str(o["name"]);
        if (code is null || name is null)
        {
            error = "names its code and name";
            return null;
        }

        if (o["version"] is not JsonObject v)
        {
            error = "carries its version body";
            return null;
        }

        string? group = null, flag = null;
        bool? when = null;
        if (o["selector"] is JsonObject sel)
        {
            group = Str(sel["group"]);
            flag = Str(sel["flag_code"]);
            when = Bool(sel["when_flag"]);
            if (group is null || flag is null || when is null)
            {
                error = "a selector names its group, flag_code and when_flag";
                return null;
            }
        }

        var fields = (v["fields"] as JsonArray ?? []).OfType<JsonObject>().Select(f => new PermitFieldDef(Str(f["key"]), Str(f["label"]), Str(f["type"]), Bool(f["required"]) ?? false,
            f["choices"] is JsonArray ch ? [.. ch.Select(Str).OfType<string>()] : null, Bool(f["post_sign"]) == true ? true : null, Bool(f["locked"]) == true ? true : null,
            f["required_when"] is JsonObject rw ? JsonNode.Parse(rw.ToJsonString()) as JsonObject : null, Str(f["role_code"]), Bool(f["counts_entrants"]) == true ? true : null,
            Str(f["starter_label"]))).ToList();
        var slots = (v["signer_slots"] as JsonArray ?? []).OfType<JsonObject>().Select(s => new PermitSlotDef(Int(s["slot_no"]), Str(s["meaning"]), Str(s["signer_role"]),
            Bool(s["required"]) ?? true, Str(s["role_code"]), Str(s["signer_field"]))).ToList();
        int[] leads = v["reminder_lead_minutes"] is JsonArray l ? [.. l.Select(Int).OfType<int>()] : [];
        var body = new SavePermitTemplateVersion(fields, slots, Int(v["max_duration_minutes"]), Int(v["min_wait_minutes"]), Str(v["early_close"]),
            Bool(v["cancel_requires_signature"]) ?? false, leads, Int(v["retention_months"]), null, Str(v["anchor_field"]),
            v["min_wait_condition"] is JsonObject c ? JsonNode.Parse(c.ToJsonString()) as JsonObject : null, Str(v["cancel_signer_role"]), Bool(v["duration_required"]) ?? false,
            Bool(v["offline_start_allowed"]) ?? false, Int(v["offline_staleness_minutes"]), Str(v["offline_reason"]), Int(v["retention_days"]), Int(v["program_review_months"]));
        return new PermitTemplatePackItem(code, name, Bool(o["legally_required"]) ?? true, group, flag, when, body);
    }
}

/// <summary>
/// Run 12 R2 (SAF-01 AC1, S17a; QA seam M2): at switch-on, each permit_templates item of the pack's latest content whose code the organization
/// does not have becomes an app.permit_template (pack_id, pack_template_code, legally_required, selector; written once, immutable pack identity)
/// with version 1 as a DRAFT carrying the body (a person publishes it), audited checklists.permittemplate.pack_loaded naming the code. A code the
/// organization already has is never changed (name, legally required, selector and published versions stay): when the content's body differs
/// from every version of that template, one new DRAFT version is added (pack_loaded names it); the same content again adds nothing.
/// </summary>
public sealed class PermitTemplatePackProvisioner(AppDbContext db, IAuditWriter audit) : IPackSwitchObserver
{
    public async Task OnSwitchedOnAsync(Guid packId, string packCode, Guid? siteId, DateTimeOffset at, CancellationToken ct = default)
    {
        var content = await PackContentPins.SwitchedOn(db, packId, siteId) // Run 12 Gate 4 (CSE-17): the version pinned at the switch-on
            .Select(v => new { v.Id, v.Content }).FirstOrDefaultAsync(ct);
        if (content?.Content is null || JsonNode.Parse(content.Content) is not JsonObject manifest || manifest["permit_templates"] is not JsonArray items) return;
        foreach (var o in items.OfType<JsonObject>())
        {
            if (PermitTemplatePackItem.Read(o, out _) is not { } item) continue;
            var candidate = new PermitTemplateVersion { Id = Ids.New(), State = R5Values.VersionDraft };
            PermitRules.Apply(candidate, item.Version);
            var template = await db.Set<PermitTemplate>().SingleOrDefaultAsync(t => t.PackTemplateCode == item.Code, ct);
            if (template is null)
            {
                var name = item.Name;
                var lower = name.ToLowerInvariant();
                if (await db.Set<PermitTemplate>().AnyAsync(t => t.Active && t.Name.ToLower() == lower, ct)) name = $"{name} ({packCode})";
                template = new PermitTemplate
                {
                    Id = Ids.New(), Name = name, LegallyRequired = item.LegallyRequired, Active = true, PackId = packId, PackTemplateCode = item.Code,
                    SelectorGroup = item.SelectorGroup, SelectorFlagCode = item.SelectorFlagCode, SelectorWhenFlag = item.SelectorWhenFlag,
                };
                db.Add(template);
                await db.SaveChangesAsync(ct);
                await AddVersionAsync(template, candidate, 1, packCode, content.Id, true, siteId, ct);
                continue;
            }

            var versions = await db.Set<PermitTemplateVersion>().AsNoTracking().Where(v => v.PermitTemplateId == template.Id).ToListAsync(ct);
            if (versions.Any(v => PermitRules.SameContent(v, candidate))) continue; // the same content again: nothing is added
            await AddVersionAsync(template, candidate, versions.Select(v => v.VersionNo).DefaultIfEmpty(0).Max() + 1, packCode, content.Id, false, siteId, ct);
        }
    }

    private async Task AddVersionAsync(PermitTemplate t, PermitTemplateVersion v, int versionNo, string packCode, Guid contentVersionId, bool newTemplate, Guid? siteId,
        CancellationToken ct)
    {
        v.PermitTemplateId = t.Id;
        v.VersionNo = versionNo;
        db.Add(v);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(PermitTemplateR12Events.PackLoaded, ChecklistEntityTypes.PermitTemplate, t.Id, null,
            new
            {
                code = t.PackTemplateCode, pack = packCode, pack_content_version_id = contentVersionId, permit_template_version_id = v.Id, version_no = versionNo,
                state = v.State, new_template = newTemplate, legally_required = t.LegallyRequired, selector_group = t.SelectorGroup,
            }, null, SiteId: siteId), ct);
    }
}
