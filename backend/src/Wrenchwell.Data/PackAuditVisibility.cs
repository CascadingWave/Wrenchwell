using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data.Entities;

namespace Wrenchwell.Data;

/// <summary>
/// Run 9 R4 (PEN-32-AC4, D14) and R4-FIX2 R4-3: the audit events of a pack record whose type is hidden from the viewer, and of its child rows
/// (its addenda and its record signatures, whose events carry the child id as the entity id and the record id only in the payload), are left
/// out of the audit viewer, its neighbour ids and the audit packet. One query: the hidden records and their children are NOT EXISTS subqueries,
/// never a read per event. The organization-wide complete export (PLT-03) does not use this and stays complete.
/// </summary>
public static class PackAuditVisibility
{
    /// <summary>The entity type of a pack record addendum event (PackRecordEntityTypes.Addendum, as written by the pack record code).</summary>
    public const string AddendumEntityType = "pack_record_addendum";

    /// <summary>The entity type of a record signature event (PackRecordEntityTypes.Signature, as written by the pack record and signing code).</summary>
    public const string SignatureEntityType = "record_signature";

    /// <summary>The events without those of the pack records of <paramref name="hiddenTypeCodes"/> and their addenda and signatures; unchanged when none is hidden.</summary>
    public static IQueryable<AuditEvent> WithoutHiddenPackRecords(this IQueryable<AuditEvent> query, AppDbContext db, IReadOnlyCollection<string> hiddenTypeCodes)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(hiddenTypeCodes);
        if (hiddenTypeCodes.Count == 0) return query;
        return query.WithoutPackRecords(db, HiddenPackRecordIds(db, hiddenTypeCodes));
    }

    /// <summary>
    /// Run 12 R6 (SAF-65 AC4, F538): the events without those of the pack records of the rule-governed types <paramref name="governedTypeCodes"/>
    /// (a visible_only rule the viewer passes) at a site outside <paramref name="viewSites"/> (the viewer's pack_records.view sites; null =
    /// every site, unchanged), and of their children: passing the rule never opens another site's record.
    /// </summary>
    public static IQueryable<AuditEvent> WithoutGovernedPackRecordsOutside(this IQueryable<AuditEvent> query, AppDbContext db, IReadOnlyCollection<string> governedTypeCodes,
        IReadOnlySet<Guid>? viewSites)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(governedTypeCodes);
        if (governedTypeCodes.Count == 0 || viewSites is null) return query;
        var governed = governedTypeCodes.ToList();
        var sites = viewSites.ToList();
        var records = from p in db.Set<PackRecord>()
                      join t in db.Set<RecordType>() on p.RecordTypeId equals t.Id
                      where governed.Contains(t.Code) && !sites.Contains(p.SiteId)
                      select p.Id;
        return query.WithoutPackRecords(db, records);
    }

    /// <summary>The events without those of <paramref name="records"/> (a subquery) and of their addenda, signatures, certifications, links and entries.</summary>
    public static IQueryable<AuditEvent> WithoutPackRecords(this IQueryable<AuditEvent> query, AppDbContext db, IQueryable<Guid> records)
    {
        ArgumentNullException.ThrowIfNull(db);
        var addenda = db.Set<PackRecordAddendum>().Where(a => records.Contains(a.PackRecordId)).Select(a => a.Id);
        // Run 9 R4-FIX3 (sweep c): the certifications of a hidden record, and the record signature of each (subject_kind certification), too
        var certifications = HiddenCertificationIds(db, records);
        var signatures = db.Set<RecordSignature>()
            .Where(s => (s.PackRecordId != null && records.Contains(s.PackRecordId.Value)) || (s.CertificationId != null && certifications.Contains(s.CertificationId.Value)))
            .Select(s => s.Id);
        // Run 12 R1c (S5b, S5c, S42): the links and repeating entries of a hidden record are its children too (records.packlink.*, records.packentry.*)
        var links = db.Set<PackRecordLink>().Where(l => records.Contains(l.PackRecordId)).Select(l => l.Id);
        var entries = db.Set<PackRecordEntry>().Where(x => records.Contains(x.PackRecordId)).Select(x => x.Id);
        // Run 13 R5 FX13-3 D3: the review tasks about a hidden record (a refresher task on a hidden incident) are its children too (reviews.task.*)
        var tasks = db.Set<ReviewTask>().Where(t => t.SubjectId != null && records.Contains(t.SubjectId.Value)).Select(t => t.Id);
        return query.Where(e => !records.Contains(e.EntityId)
                                && !(e.EntityType == ReviewTaskEntityType && tasks.Contains(e.EntityId))
                                && !(e.EntityType == Run12SafetyValues.LinkEntityType && links.Contains(e.EntityId))
                                && !(e.EntityType == Run12SafetyValues.EntryEntityType && entries.Contains(e.EntityId))
                                && !(e.EntityType == AddendumEntityType && addenda.Contains(e.EntityId))
                                && !(e.EntityType == CertificationEntityType && certifications.Contains(e.EntityId))
                                && !(e.EntityType == SignatureEntityType && signatures.Contains(e.EntityId)));
    }

    /// <summary>The entity type of a certification event (RecordSigningEntityTypes.Certification, as written by the certification code).</summary>
    public const string CertificationEntityType = "certification";

    /// <summary>Run 13 R5 FX13-3 D3: the entity type of a review task event (reviews.task.*, as written by the review task engine).</summary>
    public const string ReviewTaskEntityType = "review_task";

    /// <summary>The subject type of a certification of a pack record (CertificationValues.SubjectTypes).</summary>
    public const string PackRecordSubject = "pack_record";

    /// <summary>Run 9 R4-FIX3: the ids of the pack records of <paramref name="hiddenTypeCodes"/> (a subquery, composed into the caller's query).</summary>
    public static IQueryable<Guid> HiddenPackRecordIds(AppDbContext db, IReadOnlyCollection<string> hiddenTypeCodes)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(hiddenTypeCodes);
        var hidden = hiddenTypeCodes.ToList();
        return from p in db.Set<PackRecord>()
               join t in db.Set<RecordType>() on p.RecordTypeId equals t.Id
               where hidden.Contains(t.Code)
               select p.Id;
    }

    /// <summary>Run 9 R4-FIX3 (sweep b): the ids of the certifications whose subject is one of <paramref name="hiddenRecords"/> (a subquery).</summary>
    public static IQueryable<Guid> HiddenCertificationIds(AppDbContext db, IQueryable<Guid> hiddenRecords)
    {
        ArgumentNullException.ThrowIfNull(db);
        return db.Set<Certification>().Where(c => c.SubjectType == PackRecordSubject && hiddenRecords.Contains(c.SubjectId)).Select(c => c.Id);
    }

    /// <summary>Run 9 R4-FIX3 (sweep b): the certifications without those of the pack records of <paramref name="hiddenTypeCodes"/>; unchanged when none is hidden.</summary>
    public static IQueryable<Certification> WithoutHiddenSubjects(this IQueryable<Certification> query, AppDbContext db, IReadOnlyCollection<string> hiddenTypeCodes)
    {
        ArgumentNullException.ThrowIfNull(hiddenTypeCodes);
        if (hiddenTypeCodes.Count == 0) return query;
        var records = HiddenPackRecordIds(db, hiddenTypeCodes);
        return query.Where(c => !(c.SubjectType == PackRecordSubject && records.Contains(c.SubjectId)));
    }
}

/// <summary>
/// Run 9 R4-FIX3 (V1, V2, sweep a; PEN-32-AC3, D14): the fields hidden from a viewer are taken out of pack record JSON shown to them: every
/// "fields" object loses the hidden keys (a record row, its signed content, a created or updated audit payload), and an object naming a hidden
/// field in "field_code" (a field-change addendum row or its audit payload) has field_code, old_value and new_value set to null. Applied to a
/// copy for the response only: stored rows, signed content and hashes are never changed.
/// </summary>
public static class PackFieldMask
{
    private static readonly string[] FieldChangeKeys = ["field_code", "old_value", "new_value"];

    /// <summary>
    /// Run 9 R4-FIX3 (sweep a): for audit events of pack records, of their addenda and of field visibility rules, the fields hidden from the
    /// viewer per event entity id (only the ids with a hidden field). At most three queries for the whole page (the record types of the records,
    /// of the addenda's records and of the rules), then one <paramref name="hiddenFieldsOf"/> call per distinct record type.
    /// </summary>
    public static async Task<Dictionary<Guid, IReadOnlySet<string>>> HiddenByEntityAsync(AppDbContext db, IEnumerable<(string EntityType, Guid EntityId)> events,
        Func<string, Task<IReadOnlySet<string>>> hiddenFieldsOf, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(events);
        ArgumentNullException.ThrowIfNull(hiddenFieldsOf);
        var list = events.ToList();
        var recordIds = list.Where(e => e.EntityType == PackRecordEntityType).Select(e => e.EntityId).Distinct().ToList();
        var addendumIds = list.Where(e => e.EntityType == PackAuditVisibility.AddendumEntityType).Select(e => e.EntityId).Distinct().ToList();
        var codes = new Dictionary<Guid, string>();
        // R5-FIX L5: the id lists are read in chunks of IdChunk ids per query (a bounded parameter array per statement)
        foreach (var chunk in recordIds.Chunk(IdChunk))
        {
            foreach (var r in await (from p in db.Set<PackRecord>().AsNoTracking()
                                     join t in db.Set<RecordType>().AsNoTracking() on p.RecordTypeId equals t.Id
                                     where chunk.Contains(p.Id)
                                     select new { p.Id, t.Code }).ToListAsync(ct))
                codes[r.Id] = r.Code;
        }

        foreach (var chunk in addendumIds.Chunk(IdChunk))
        {
            foreach (var r in await (from a in db.Set<PackRecordAddendum>().AsNoTracking()
                                     join p in db.Set<PackRecord>().AsNoTracking() on a.PackRecordId equals p.Id
                                     join t in db.Set<RecordType>().AsNoTracking() on p.RecordTypeId equals t.Id
                                     where chunk.Contains(a.Id)
                                     select new { a.Id, t.Code }).ToListAsync(ct))
                codes[r.Id] = r.Code;
        }

        // Run 12 Gate 4 (CSE-13): the events of a pack record entry carry its fields (records.packentry.added): masked by the entry's record type
        var entryIds = list.Where(e => e.EntityType == PackEntryEntityType).Select(e => e.EntityId).Distinct().ToList();
        foreach (var chunk in entryIds.Chunk(IdChunk))
        {
            foreach (var r in await (from x in db.Set<PackRecordEntry>().AsNoTracking()
                                     join p in db.Set<PackRecord>().AsNoTracking() on x.PackRecordId equals p.Id
                                     join t in db.Set<RecordType>().AsNoTracking() on p.RecordTypeId equals t.Id
                                     where chunk.Contains(x.Id)
                                     select new { x.Id, t.Code }).ToListAsync(ct))
                codes[r.Id] = r.Code;
        }

        // the events of a field visibility rule name the field: masked for a viewer the field is hidden from (the rule's own record type)
        var ruleIds = list.Where(e => e.EntityType == VisibilityRuleEntityType).Select(e => e.EntityId).Distinct().ToList();
        foreach (var chunk in ruleIds.Chunk(IdChunk))
        {
            foreach (var r in await db.Set<VisibilityRule>().AsNoTracking().Where(v => chunk.Contains(v.Id) && v.SubjectKind == "field")
                         .Select(v => new { v.Id, v.SubjectCode }).ToListAsync(ct))
                codes[r.Id] = r.SubjectCode;
        }

        var byCode = new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal);
        foreach (var code in codes.Values.Distinct(StringComparer.Ordinal)) byCode[code] = await hiddenFieldsOf(code);
        return codes.Where(c => byCode[c.Value].Count > 0).ToDictionary(c => c.Key, c => byCode[c.Value]);
    }

    /// <summary>The most ids of one Contains query in <see cref="HiddenByEntityAsync"/> (R5-FIX L5).</summary>
    public const int IdChunk = 1000;

    /// <summary>The entity type of a visibility rule event (VisibilityValues.EntityType).</summary>
    public const string VisibilityRuleEntityType = "visibility_rule";

    /// <summary>The entity type of a pack record event (PackRecordEntityTypes.Record, as written by the pack record code).</summary>
    public const string PackRecordEntityType = "pack_record";

    /// <summary>Run 12 Gate 4 (CSE-13): the entity type of a pack record entry event (PackRecordR12EntityTypes.Entry).</summary>
    public const string PackEntryEntityType = "pack_record_entry";

    /// <summary>The JSON text without the hidden fields (the text unchanged when nothing is hidden or it is not JSON).</summary>
    public static string? Mask(string? json, IReadOnlySet<string> hidden)
    {
        ArgumentNullException.ThrowIfNull(hidden);
        if (json is null || hidden.Count == 0) return json;
        JsonNode? node;
        try
        {
            node = JsonNode.Parse(json);
        }
        catch (JsonException)
        {
            return json;
        }

        return Strip(node, hidden) ? node!.ToJsonString() : json;
    }

    /// <summary>Run 12 Gate 4 (Developer ruling F1060): the words that stand in the audit viewer for a detail_only value of an audit_reads type.</summary>
    public const string RecordedMarker = "recorded, view on the record";

    /// <summary>
    /// Run 12 Gate 4 (CSE-14, Developer ruling F1060; S21 incident privacy): for audit events of pack records and of their addenda whose record
    /// type audits its reads (audit_reads), the detail_only fields of the type (every layout) per event entity id. The audit viewer shows such a
    /// value as <see cref="RecordedMarker"/> for every reader; the full text is read only on the record detail, with its viewed row.
    /// </summary>
    public static async Task<Dictionary<Guid, IReadOnlySet<string>>> DetailOnlyByEntityAsync(AppDbContext db, IEnumerable<(string EntityType, Guid EntityId)> events,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(events);
        var list = events.ToList();
        var recordIds = list.Where(e => e.EntityType == PackRecordEntityType).Select(e => e.EntityId).Distinct().ToList();
        var addendumIds = list.Where(e => e.EntityType == PackAuditVisibility.AddendumEntityType).Select(e => e.EntityId).Distinct().ToList();
        var typeOf = new Dictionary<Guid, Guid>();
        foreach (var chunk in recordIds.Chunk(IdChunk))
        {
            foreach (var r in await db.Set<PackRecord>().AsNoTracking().Where(p => chunk.Contains(p.Id)).Select(p => new { p.Id, p.RecordTypeId }).ToListAsync(ct))
                typeOf[r.Id] = r.RecordTypeId;
        }

        foreach (var chunk in addendumIds.Chunk(IdChunk))
        {
            foreach (var r in await (from a in db.Set<PackRecordAddendum>().AsNoTracking()
                                     join p in db.Set<PackRecord>().AsNoTracking() on a.PackRecordId equals p.Id
                                     where chunk.Contains(a.Id)
                                     select new { a.Id, p.RecordTypeId }).ToListAsync(ct))
                typeOf[r.Id] = r.RecordTypeId;
        }

        if (typeOf.Count == 0) return [];
        var typeIds = typeOf.Values.Distinct().ToList();
        var types = await db.Set<RecordType>().AsNoTracking().Where(t => typeIds.Contains(t.Id) && t.AuditReads).Select(t => new { t.Id, t.Layouts }).ToListAsync(ct);
        var detail = types.ToDictionary(t => t.Id, t => DetailOnlyOfLayouts(t.Layouts));
        return typeOf.Where(kv => detail.TryGetValue(kv.Value, out var d) && d.Count > 0).ToDictionary(kv => kv.Key, kv => detail[kv.Value]);
    }

    /// <summary>The detail_only field codes of every layout of a type (layouts JSON: an array of layouts with fields[].detail_only).</summary>
    private static IReadOnlySet<string> DetailOnlyOfLayouts(string? layouts)
    {
        var codes = new HashSet<string>(StringComparer.Ordinal);
        if (layouts is null) return codes;
        JsonNode? node;
        try
        {
            node = JsonNode.Parse(layouts);
        }
        catch (JsonException)
        {
            return codes;
        }

        foreach (var layout in (node as JsonArray ?? []).OfType<JsonObject>())
        {
            foreach (var f in (layout["fields"] as JsonArray ?? []).OfType<JsonObject>())
            {
                if (f["detail_only"] is JsonValue d && d.TryGetValue<bool>(out var only) && only && f["code"] is JsonValue c && c.TryGetValue<string>(out var code)) codes.Add(code);
            }
        }

        return codes;
    }

    /// <summary>
    /// Run 12 Gate 4 (F1060): the JSON text with the values of <paramref name="fields"/> replaced by <see cref="RecordedMarker"/> (the key kept,
    /// so the event still says the field was recorded): in every "fields" object, and the old and new values of a field-change object naming one.
    /// </summary>
    public static string? Redact(string? json, IReadOnlySet<string> fields)
    {
        ArgumentNullException.ThrowIfNull(fields);
        if (json is null || fields.Count == 0) return json;
        JsonNode? node;
        try
        {
            node = JsonNode.Parse(json);
        }
        catch (JsonException)
        {
            return json;
        }

        return RedactNode(node, fields) ? node!.ToJsonString() : json;
    }

    private static bool RedactNode(JsonNode? node, IReadOnlySet<string> fields)
    {
        var changed = false;
        switch (node)
        {
            case JsonObject o:
                if (o["fields"] is JsonObject values)
                {
                    foreach (var key in values.Where(p => fields.Contains(p.Key) && p.Value is not null).Select(p => p.Key).ToList())
                    {
                        values[key] = RecordedMarker;
                        changed = true;
                    }
                }

                if (o["field_code"] is JsonValue code && code.TryGetValue<string>(out var fieldCode) && fields.Contains(fieldCode))
                {
                    foreach (var key in new[] { "old_value", "new_value" }.Where(k => o[k] is not null))
                    {
                        o[key] = RecordedMarker;
                        changed = true;
                    }
                }

                foreach (var child in o.Where(p => p.Key != "fields").Select(p => p.Value).ToList()) changed |= RedactNode(child, fields);
                break;
            case JsonArray a:
                foreach (var child in a.ToList()) changed |= RedactNode(child, fields);
                break;
        }

        return changed;
    }

    /// <summary>Takes the hidden fields out of <paramref name="node"/> in place (the caller owns the copy); true when something was removed.</summary>
    public static bool Strip(JsonNode? node, IReadOnlySet<string> hidden)
    {
        ArgumentNullException.ThrowIfNull(hidden);
        if (hidden.Count == 0) return false;
        var changed = false;
        switch (node)
        {
            case JsonObject o:
                if (o["fields"] is JsonObject fields)
                {
                    foreach (var key in fields.Select(p => p.Key).Where(hidden.Contains).ToList())
                    {
                        fields.Remove(key);
                        changed = true;
                    }
                }

                if (o["field_code"] is JsonValue code && code.TryGetValue<string>(out var fieldCode) && hidden.Contains(fieldCode))
                {
                    foreach (var key in FieldChangeKeys.Where(o.ContainsKey)) o[key] = null;
                    changed = true;
                }

                foreach (var child in o.Select(p => p.Value).ToList()) changed |= Strip(child, hidden);
                break;
            case JsonArray a:
                foreach (var child in a.ToList()) changed |= Strip(child, hidden);
                break;
        }

        return changed;
    }
}

/// <summary>
/// Run 12 Gate 4 (CSE-25) and Run 13 R5 FX13-3 D1 (Developer ruling): the follow-up link role "incident" says an incident exists. A reader an
/// incident type is hidden from reads such a link with no role wherever it goes: GET /pack-records/{id}/links, the single-record export (its
/// related rows and audit trail), the record packet (its links part and trail), the audit viewer and the audit packet. One rule, applied to
/// untracked copies (the stored rows and events never change).
/// </summary>
public static class PackLinkRoleMask
{
    /// <summary>The role of a follow-up link written because of an incident (PackR6Values.IncidentLinkRole).</summary>
    public const string IncidentRole = "incident";

    /// <summary>The core incident type code (PackR6Values.Incident) and the suffix of a pack's incident types.</summary>
    public const string IncidentType = "safety_incident";

    private const string IncidentSuffix = "_incident";

    public static bool IsIncidentType(string code) => code == IncidentType || code.EndsWith(IncidentSuffix, StringComparison.Ordinal);

    /// <summary>True when the reader's hidden types include an incident type (the role must be neutralized for them).</summary>
    public static bool Hides(IEnumerable<string> hiddenTypeCodes) => hiddenTypeCodes.Any(IsIncidentType);

    /// <summary>A link row (JSON of app.pack_record_link) without its incident role; true when changed.</summary>
    public static bool Row(JsonObject row)
    {
        ArgumentNullException.ThrowIfNull(row);
        if ((string?)row["role"] != IncidentRole) return false;
        row["role"] = null;
        return true;
    }

    /// <summary>An event payload (old or new value JSON text) with an incident role set to null; the same text when it has none.</summary>
    public static string? Payload(string? json)
    {
        if (json is null || !json.Contains(IncidentRole, StringComparison.Ordinal)) return json;
        if (JsonNode.Parse(json) is not JsonObject o || (string?)o["role"] != IncidentRole) return json;
        o["role"] = null;
        return o.ToJsonString();
    }

    /// <summary>
    /// Run 13 R5 FX13-4 CSE-25: the pack records among <paramref name="targets"/> whose type is hidden from the reader (a link to them is left
    /// out of a packet or an export: not even a count says that such a record exists).
    /// </summary>
    public static async Task<HashSet<Guid>> HiddenTargetsAsync(AppDbContext db, IEnumerable<Guid> targets, IReadOnlySet<string> hiddenTypeCodes, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(hiddenTypeCodes);
        var ids = targets.Distinct().ToList();
        if (ids.Count == 0 || hiddenTypeCodes.Count == 0) return [];
        var types = hiddenTypeCodes.ToList();
        return [.. await (from p in db.Set<PackRecord>().AsNoTracking() join t in db.Set<RecordType>().AsNoTracking() on p.RecordTypeId equals t.Id
                          where ids.Contains(p.Id) && types.Contains(t.Code) select p.Id).ToListAsync(ct)];
    }

    /// <summary>The target id of a link row or a link event payload, when it has one.</summary>
    public static Guid? TargetOf(JsonObject? o) => Guid.TryParse((string?)o?["target_id"], out var g) ? g : null;

    /// <summary>The target id named by a link event (its new or old value).</summary>
    public static Guid? TargetOf(AuditEvent e)
    {
        ArgumentNullException.ThrowIfNull(e);
        if (e.EntityType != Run12SafetyValues.LinkEntityType) return null;
        return TargetOf(e.NewValue is null ? null : JsonNode.Parse(e.NewValue) as JsonObject) ?? TargetOf(e.OldValue is null ? null : JsonNode.Parse(e.OldValue) as JsonObject);
    }

    /// <summary>Run 13 Gate 4 (relay item 2, CS13-24): the action of a request converted into an incident (its new value names the record).</summary>
    public const string ConvertedToIncident = "requests.request.converted_to_incident";

    /// <summary>
    /// Run 13 R5 FX13-3 D3 and Gate 4 (relay item 2, CS13-24): the incident records named by converted_to_incident values (new_value
    /// pack_record_id) that are of a type hidden from the reader. One rule for the audit list, the audit event detail and the audit packet.
    /// </summary>
    public static async Task<HashSet<Guid>> HiddenConvertedIncidentsAsync(AppDbContext db, IEnumerable<(string Action, string? NewValue)> events, IReadOnlySet<string> hiddenTypeCodes,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(hiddenTypeCodes);
        if (!Hides(hiddenTypeCodes)) return [];
        var named = events.Where(e => e.Action == ConvertedToIncident).Select(e => RecordIdOf(e.NewValue)).OfType<Guid>().Distinct().ToList();
        if (named.Count == 0) return [];
        var types = hiddenTypeCodes.ToList();
        return [.. await (from p in db.Set<PackRecord>().AsNoTracking() join t in db.Set<RecordType>().AsNoTracking() on p.RecordTypeId equals t.Id
                          where named.Contains(p.Id) && types.Contains(t.Code) select p.Id).ToListAsync(ct)];
    }

    /// <summary>The value with pack_record_id set to null when it names one of <paramref name="hiddenRecords"/>; else the same text.</summary>
    public static string? WithoutRecordId(string? json, IReadOnlySet<Guid> hiddenRecords)
    {
        ArgumentNullException.ThrowIfNull(hiddenRecords);
        if (hiddenRecords.Count == 0 || RecordIdOf(json) is not { } id || !hiddenRecords.Contains(id)) return json;
        var o = (JsonObject)JsonNode.Parse(json!)!;
        o["pack_record_id"] = null;
        return o.ToJsonString();
    }

    private static Guid? RecordIdOf(string? json) =>
        json is not null && JsonNode.Parse(json) is JsonObject o && Guid.TryParse((string?)o["pack_record_id"], out var g) ? g : null;

    /// <summary>An audit event (an untracked copy) without the incident role in its values; true when changed.</summary>
    public static bool Event(AuditEvent e)
    {
        ArgumentNullException.ThrowIfNull(e);
        var (o, n) = (Payload(e.OldValue), Payload(e.NewValue));
        if (ReferenceEquals(o, e.OldValue) && ReferenceEquals(n, e.NewValue)) return false;
        (e.OldValue, e.NewValue) = (o, n);
        return true;
    }
}
