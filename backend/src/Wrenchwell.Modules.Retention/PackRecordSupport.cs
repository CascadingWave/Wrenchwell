using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Config.Contracts;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.Packs.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Retention;

/// <summary>
/// Run 9 R2 (PEN-13, RS isolation): the site scope of the pack_records area (K525). A record belongs to a site; a record outside the caller's
/// pack_records.view sites, or of a pack switched off for its site, answers 404 with the body of an unknown id (oracle-free). A system job has
/// every site. A service account is evaluated (PLT-20) and is refused every change (D9, D30: a person only).
/// </summary>
public sealed class PackRecordAccess(IActorContext actor, IAccessEvaluator access, AppDbContext db)
{
    private EffectiveAccess? _access;
    private bool? _signOnly;

    /// <summary>Run 9 R3 (K526, D10): whether the person holds a sign-only external account (any status: an ended one sees nothing more).</summary>
    public async Task<bool> SignOnlyAsync(CancellationToken ct)
    {
        if (!IsPerson) return false;
        return _signOnly ??= await db.Set<ExternalAccount>().AsNoTracking().AnyAsync(a => a.UserId == actor.ActorId && a.Kind == R3Values.SignOnlyKind, ct);
    }

    private bool? _external;
    private ExternalAccount? _externalRead;
    private bool _externalReadLoaded;

    /// <summary>
    /// Run 9 R4 (orchestrator: the R3-FIX S1 scoping applies to external_read too): whether the person holds an external account of any kind
    /// (sign-only or external read); such a person reads none of the organization's signing configuration, staff authorizations or certifications.
    /// </summary>
    public async Task<bool> ExternalAsync(CancellationToken ct)
    {
        if (!IsPerson) return false;
        return _external ??= await db.Set<ExternalAccount>().AsNoTracking().AnyAsync(a => a.UserId == actor.ActorId, ct);
    }

    /// <summary>Run 9 R4 (PEN-33, K526): the person's external_read account (its sites, record types and record dates narrow pack records), or null.</summary>
    public async Task<ExternalAccount?> ExternalReadAccountAsync(CancellationToken ct)
    {
        if (!IsPerson) return null;
        if (!_externalReadLoaded)
        {
            _externalRead = await db.Set<ExternalAccount>().AsNoTracking().SingleOrDefaultAsync(a => a.UserId == actor.ActorId && a.Kind == R3Values.ExternalReadKind, ct);
            _externalReadLoaded = true;
        }

        return _externalRead;
    }

    /// <summary>Run 9 R3 (PEN-25-AC3): the sign-only account is active and its expiry has not passed (a person without one: true).</summary>
    public async Task<bool> SignOnlyActiveAsync(DateTimeOffset now, CancellationToken ct) =>
        await SignOnlyAccountAsync(ct) is not { } a || (a.Status == R3Values.AccountActive && a.ExpiresAt > now);

    /// <summary>The actor's sign-only account, or null.</summary>
    public async Task<ExternalAccount?> SignOnlyAccountAsync(CancellationToken ct) =>
        !IsPerson ? null : await db.Set<ExternalAccount>().AsNoTracking().SingleOrDefaultAsync(a => a.UserId == actor.ActorId && a.Kind == R3Values.SignOnlyKind, ct);

    public Guid ActorId => actor.ActorId;

    public ActorKind Kind => actor.ActorKind;

    // Run 13 R4 (FLT-52-AC6, RS records): a person's id under an import, rule, sync, AI or system source is not a person acting (any pack
    // record type; the regulated types are refused earlier by RegulatedActorGate with their own code)
    public bool IsPerson => actor.ActorKind == ActorKind.User && !RegulatedActorGuard.IsRefusedSource(actor.Source);

    /// <summary>Run 12 R1c (F522): the request source (ui, api, import_batch, rule, sync, ai, system, ...).</summary>
    public string Source => actor.Source;

    /// <summary>
    /// Run 12 R1c (S22, SAF-24 AC4): whether the person holds, at <paramref name="siteId"/> now, a live assignment of a role instantiated from one
    /// of <paramref name="templates"/> (app.role.template_code). A system job passes (it is not a person; regulated types refuse it elsewhere).
    /// </summary>
    public async Task<bool> HoldsTemplateAsync(IReadOnlyCollection<string> templates, Guid siteId, DateTimeOffset now, CancellationToken ct)
    {
        if (!ActorKinds.IsEvaluated(actor.ActorKind)) return true;
        var me = actor.ActorId;
        var codes = templates.ToList();
        return await (from a in db.Set<RoleAssignment>().AsNoTracking()
                      join r in db.Set<Role>().AsNoTracking() on a.RoleId equals r.Id
                      join s in db.Set<SiteScope>().AsNoTracking() on a.SiteScopeId equals s.Id
                      where a.UserId == me && r.TemplateCode != null && codes.Contains(r.TemplateCode) && r.Status == "active"
                            && a.EffectiveFrom <= now && (a.EffectiveTo == null || a.EffectiveTo > now)
                            && (s.AppliesToAll || db.Set<SiteScopeSite>().Any(x => x.SiteScopeId == s.Id && x.SiteId == siteId))
                      select a.Id).AnyAsync(ct);
    }

    private async Task<EffectiveAccess?> AccessAsync(CancellationToken ct)
    {
        if (!ActorKinds.IsEvaluated(actor.ActorKind)) return null;
        return _access ??= await access.ForUserAsync(actor.ActorId, null, ct);
    }

    /// <summary>The sites the actor holds <paramref name="action"/> at in the pack_records area; null means every site.</summary>
    public async Task<IReadOnlySet<Guid>?> SitesAsync(string action, CancellationToken ct)
    {
        var a = await AccessAsync(ct);
        if (a is null) return null;
        if (!a.Grants.TryGetValue($"{Areas.PackRecords}.{action}", out var set)) return new HashSet<Guid>();
        return set.AllSites ? null : set.SiteIds;
    }

    /// <summary>Run 9 R3 (PEN-28-AC3, K514 precedent): a verb of another area at the site (the clearance override needs records.approve).</summary>
    public async Task<bool> HasInAreaAsync(string area, string action, Guid siteId, CancellationToken ct)
    {
        var a = await AccessAsync(ct);
        return a is null || a.HasForSite(area, action, siteId);
    }

    /// <summary>
    /// Run 12 R3b (SAF-26, S22): whether another person of the organization (<paramref name="userId"/>, already proven visible under RLS)
    /// holds the pack_records <paramref name="action"/> at <paramref name="siteId"/> now (own or delegated grants, as their own requests see them).
    /// </summary>
    public async Task<bool> UserHasAsync(Guid userId, string action, Guid siteId, CancellationToken ct) =>
        (await access.ForUserAsync(userId, null, ct)).HasForSite(Areas.PackRecords, action, siteId);

    public async Task<bool> HasAsync(string action, Guid siteId, CancellationToken ct)
    {
        var a = await AccessAsync(ct);
        return a is null || a.HasForSite(Areas.PackRecords, action, siteId);
    }

    /// <summary>D9 / D30: AI, imports, rules and service accounts never create, change, sign or close a pack record.</summary>
    public void EnsurePerson()
    {
        if (!IsPerson) throw new CodedException(403, PackRecordCodes.ActorNotAllowed, "Only a person can change or sign a pack record.");
    }
}

/// <summary>
/// Run 9 Gate 4 V13: the <see cref="IPackRecordSubjectGate"/> over <see cref="PackRecordService"/>'s detail rule (readable while the pack is
/// off, AM-09). The service is resolved at call time, so a module that depends on the gate never forms a constructor cycle with it.
/// Review R1-4: one set-based check for the whole set (PackRecordService.VisibleIdsAsync); a hidden, out-of-scope or unknown id is absent
/// alike and never fails the caller's list.
/// </summary>
public sealed class PackRecordSubjectGate(IServiceProvider services) : IPackRecordSubjectGate
{
    public async Task<IReadOnlySet<Guid>> VisibleAsync(IReadOnlyCollection<Guid> packRecordIds, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(packRecordIds);
        if (packRecordIds.Count == 0) return new HashSet<Guid>();
        var records = (PackRecordService)services.GetService(typeof(PackRecordService))!;
        try
        {
            return await records.VisibleIdsAsync(packRecordIds, ct);
        }
        catch (DomainException ex) when (ex is ForbiddenException or NotFoundException || ex.Status is 403 or 404)
        {
            return new HashSet<Guid>(); // a refusal of the detail rule reads as hidden (fail closed), never a failure of the caller's whole list
        }
    }
}

/// <summary>PEN-13 / AM-21: the catalog's regulated flag decides addenda-only (never a literal type code).</summary>
public sealed class RecordSeal(AppDbContext db) : IRecordSeal
{
    public async Task<bool> AddendaOnlyAsync(Guid recordTypeId, CancellationToken ct = default) =>
        await db.Set<RecordType>().AsNoTracking().Where(t => t.Id == recordTypeId).Select(t => t.Regulated).SingleOrDefaultAsync(ct);
}

/// <summary>The registered shape of a pack record type (fields_schema, status_list) read from the catalog row.</summary>
public sealed record PackTypeShape(RecordType Type, IReadOnlyList<PackFieldView> Fields, IReadOnlyList<PackStatusView> Statuses)
{
    public PackStatusView? Status(string code) => Statuses.FirstOrDefault(s => string.Equals(s.Code, code, StringComparison.Ordinal));

    /// <summary>The first status of the list (a new record's status) and the first non-closing one (a reopened record's status).</summary>
    public string FirstStatus => Statuses[0].Code;

    public string FirstOpenStatus => Statuses.FirstOrDefault(s => !s.Closing)?.Code ?? Statuses[0].Code;
}

/// <summary>Field and status handling of pack records (D3: every value is a JSON string; decimals keep their declared scale).</summary>
public static class PackRecordFields
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// Run 12 R1b (S5d; spec 2.2, 2.3.5; SAF-14 AC1): the shape of a record made under <paramref name="layoutVersion"/>: the fields of that
    /// layout of the type (each record keeps the layout it was made under); no layout version (a record made before layouts) is the type's
    /// fields_schema. The statuses always come from the type's status list.
    /// </summary>
    public static PackTypeShape Shape(RecordType t, int? layoutVersion)
    {
        ArgumentNullException.ThrowIfNull(t);
        if (layoutVersion is not { } v || Layout(t, v) is not { } layout) return Shape(t);
        var basic = Shape(t);
        var fields = new List<PackFieldView>();
        if (layout["fields"] is JsonArray fa) fields.AddRange(fa.OfType<JsonObject>().Select(FieldOf));
        return basic with { Fields = fields };
    }

    /// <summary>The stored layout of <paramref name="version"/> (rules.record_type.layouts), or null.</summary>
    public static JsonObject? Layout(RecordType t, int version) =>
        t.Layouts is { } l && JsonNode.Parse(l) is JsonArray a ? a.OfType<JsonObject>().FirstOrDefault(x => (int?)x["layout_version"] == version) : null;

    /// <summary>
    /// Run 12 R1f (F629; LV1 to LV4): the answered layout of <paramref name="version"/> (<see cref="PackLayoutJson.Answer"/>) without the fields
    /// hidden from the caller (PEN-32); null when the type has no such layout.
    /// </summary>
    public static JsonObject? LayoutView(RecordType t, int? version, IReadOnlySet<string> hidden)
    {
        ArgumentNullException.ThrowIfNull(t);
        return version is { } v && Layout(t, v) is { } stored ? PackLayoutJson.WithoutFields(PackLayoutJson.Answer(stored), hidden) : null;
    }

    /// <summary>Run 12 R1f (LV4, PEN-32): a copy of an answered layout without the fields named in <paramref name="hidden"/>.</summary>
    public static JsonObject? WithoutFields(JsonObject? layout, IReadOnlySet<string> hidden) => PackLayoutJson.WithoutFields(layout, hidden);

    /// <summary>Run 12 R1b (spec 2.3.5): the layout versions of a type with their effective dates (empty when the type has no layouts).</summary>
    public static IReadOnlyList<PackDatedVersion> LayoutVersions(RecordType t) =>
        t.Layouts is { } l && JsonNode.Parse(l) is JsonArray a
            ? [.. a.OfType<JsonObject>().Where(x => x["layout_version"] is not null && x["effective_from"] is not null)
                .Select(x => new PackDatedVersion((int)x["layout_version"]!, DateOnly.ParseExact((string)x["effective_from"]!, "yyyy-MM-dd", CultureInfo.InvariantCulture)))]
            : [];

    /// <summary>A layout or entry kind field; Run 12 R1c (S5e): required_at "create" is required at create like required; "certify" is checked at the final signature.</summary>
    internal static PackFieldView FieldOf(JsonObject f)
    {
        var choices = f["choices"] is JsonArray ca ? ca.Select(c => c?.GetValue<string>() ?? string.Empty).ToList() : null;
        var required = ((bool?)f["required"] ?? false) || (string?)f["required_at"] == "create";
        return new PackFieldView((string)f["code"]!, (string?)f["label"] ?? (string)f["code"]!, (string?)f["kind"] ?? "text", required,
            (int?)f["max_length"], (int?)f["scale"], choices);
    }

    /// <summary>Run 12 R1c (S5a): the reference kinds whose value must name a record of the caller's organization (checked by the service).</summary>
    public static readonly string[] ReferenceKinds = ["user_ref", "document_ref", "asset_ref"];

    public static PackTypeShape Shape(RecordType t)
    {
        var fields = new List<PackFieldView>();
        if (t.FieldsSchema is { } fs && JsonNode.Parse(fs) is JsonArray fa)
        {
            foreach (var f in fa.OfType<JsonObject>())
            {
                var choices = f["choices"] is JsonArray ca ? ca.Select(c => c?.GetValue<string>() ?? string.Empty).ToList() : null;
                fields.Add(new PackFieldView((string)f["code"]!, (string?)f["label"] ?? (string)f["code"]!, (string?)f["kind"] ?? "text", (bool?)f["required"] ?? false,
                    (int?)f["max_length"], (int?)f["scale"], choices));
            }
        }

        var statuses = new List<PackStatusView>();
        if (t.StatusList is { } sl && JsonNode.Parse(sl) is JsonArray sa)
        {
            foreach (var s in sa.OfType<JsonObject>()) statuses.Add(new PackStatusView((string)s["code"]!, (string?)s["label"] ?? (string)s["code"]!, (bool?)s["closing"] ?? false));
        }

        return new PackTypeShape(t, fields, statuses);
    }

    public static Dictionary<string, string?> Read(string json)
    {
        var result = new Dictionary<string, string?>(StringComparer.Ordinal);
        if (JsonNode.Parse(json) is not JsonObject o) return result;
        foreach (var (k, v) in o) result[k] = v is JsonValue jv && jv.TryGetValue<string>(out var s) ? s : null;
        return result;
    }

    public static string Write(IReadOnlyDictionary<string, string?> fields)
    {
        var o = new JsonObject();
        foreach (var (k, v) in fields.OrderBy(x => x.Key, StringComparer.Ordinal)) o[k] = v is null ? null : JsonValue.Create(v);
        return o.ToJsonString(Json);
    }

    /// <summary>Merges <paramref name="incoming"/> over <paramref name="current"/> and checks every field of the type (422 fields_invalid with the field's message).</summary>
    public static Dictionary<string, string?> Merge(PackTypeShape shape, IReadOnlyDictionary<string, string?> current, IReadOnlyDictionary<string, JsonElement>? incoming)
    {
        var result = new Dictionary<string, string?>(current, StringComparer.Ordinal);
        foreach (var (k, v) in incoming ?? new Dictionary<string, JsonElement>())
        {
            var field = shape.Fields.FirstOrDefault(f => f.Code == k) ?? throw Invalid($"{k} is not a field of this record type.");
            result[field.Code] = v.ValueKind switch
            {
                JsonValueKind.Null or JsonValueKind.Undefined => null,
                JsonValueKind.String => v.GetString(),
                // Run 14 R4 (REF-42, REF-44; disclosed): a JSON true or false is the bool text, a JSON number its own text (the field kind still checks it)
                JsonValueKind.True => "true",
                JsonValueKind.False => "false",
                JsonValueKind.Number => v.GetRawText(),
                _ => throw Invalid($"Send {field.Code} as text."),
            };
        }

        foreach (var f in shape.Fields) Check(f, result.GetValueOrDefault(f.Code));
        return result;
    }

    /// <summary>One value of a field: required, length, decimal scale, date, integer, bool or choice (422 fields_invalid).</summary>
    public static void Check(PackFieldView f, string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            if (f.Required) throw Invalid($"{f.Code} is required.");
            return;
        }

        switch (f.Kind)
        {
            case "text":
                if (f.MaxLength is { } max && value.Length > max) throw Invalid($"{f.Code} allows at most {max} characters.");
                break;
            case "decimal":
                if (!decimal.TryParse(value, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out _))
                    throw Invalid($"{f.Code} is not a number.");
                var dot = value.IndexOf('.', StringComparison.Ordinal);
                var places = dot < 0 ? 0 : value.Length - dot - 1;
                if (f.Scale is { } scale && places > scale) throw Invalid($"{f.Code} allows {scale} decimal places");
                break;
            case "integer":
                if (!long.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _)) throw Invalid($"{f.Code} is not a whole number.");
                break;
            case "date":
                if (!DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)) throw Invalid($"{f.Code} is not a date (yyyy-MM-dd).");
                break;
            case "bool":
                if (value is not ("true" or "false")) throw Invalid($"{f.Code} is true or false.");
                break;
            case "choice":
                if (f.Choices is null || !f.Choices.Contains(value)) throw Invalid($"{f.Code} is not one of the choices.");
                break;
            // Run 12 R1b (spec 2.2): the new kinds; a reference is the id of a record of the organization (its existence is the round's check)
            case "datetime":
                // Run 12 R1c (S5a): the offset is required (Z or +hh:mm / -hh:mm), never a local time read in the server's zone
                if (!DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out _) || !value.Contains('T', StringComparison.Ordinal)
                    || !System.Text.RegularExpressions.Regex.IsMatch(value, @"(Z|[+-]\d{2}:\d{2})$"))
                    throw Invalid($"{f.Code} is not a date and time (ISO 8601 with an offset).");
                break;
            case "user_ref" or "document_ref" or "asset_ref":
                if (!Guid.TryParse(value, out _)) throw Invalid($"{f.Code} is not an id.");
                break;
            default:
                break;
        }
    }

    public static CodedException Invalid(string message) => new(422, PackRecordCodes.FieldsInvalid, message);
}

/// <summary>
/// The pack-type catalog of the caller's organization (K517): a pack record type (table app.pack_record, pack_code set) is offered only when its
/// pack is on for the organization or for the requested site; otherwise it answers 404 with the body of an unknown type code.
/// </summary>
public sealed class PackTypeCatalog(AppDbContext db, IPackSwitches packs)
{
    public const string PackRecordTable = "app.pack_record";
    public const string TypeEntity = "Pack record type";

    private readonly Dictionary<(string Pack, Guid? Site), bool> _on = [];

    public async Task<bool> PackOnAsync(string packCode, Guid? siteId, CancellationToken ct)
    {
        if (_on.TryGetValue((packCode, siteId), out var hit)) return hit;
        var on = await packs.IsActiveAsync(packCode, siteId, ct);
        _on[(packCode, siteId)] = on;
        return on;
    }

    /// <summary>Run 12 review fix J4: the codes of <paramref name="packCodes"/> in force at the site (null: the organization), in one lookup.</summary>
    public Task<IReadOnlySet<string>> ActiveAsync(IReadOnlyCollection<string> packCodes, Guid? siteId, CancellationToken ct) => packs.ActiveAsync(packCodes, siteId, ct);

    /// <summary>Every registered pack record type (on or off).</summary>
    public async Task<List<RecordType>> AllAsync(CancellationToken ct) =>
        await db.Set<RecordType>().AsNoTracking().Where(t => t.PackCode != null && t.TableName == PackRecordTable).OrderBy(t => t.Name).ToListAsync(ct);

    /// <summary>The types on for the organization, or for one of <paramref name="sites"/> (null: the organization switch only).</summary>
    public async Task<List<RecordType>> OnAsync(IEnumerable<Guid>? sites, CancellationToken ct)
    {
        var result = new List<RecordType>();
        var siteList = sites?.ToList() ?? [];
        foreach (var t in await AllAsync(ct))
        {
            var on = await PackOnAsync(t.PackCode!, null, ct);
            foreach (var s in siteList)
            {
                if (on) break;
                on = await PackOnAsync(t.PackCode!, s, ct);
            }

            if (on) result.Add(t);
        }

        return result;
    }

    /// <summary>A type by code, on for the site (or the organization when <paramref name="siteId"/> is null); else 404 like an unknown code.</summary>
    public async Task<RecordType> ByCodeAsync(string? code, Guid? siteId, CancellationToken ct)
    {
        var c = code?.Trim();
        var t = string.IsNullOrEmpty(c) ? null
            : await db.Set<RecordType>().AsNoTracking().SingleOrDefaultAsync(x => x.Code == c && x.PackCode != null && x.TableName == PackRecordTable, ct);
        if (t is null || !await PackOnAsync(t.PackCode!, siteId, ct)) throw new NotFoundException(TypeEntity);
        return t;
    }

    /// <summary>
    /// Run 12 R6b (R6-D4, F1018): a pack-coded type of ANY table (a pack permit type of app.work_order_permit too, as GET /records/record-types
    /// offers it while its pack is on) by code, on for the organization or one of its sites; else 404 like an unknown code. Used by the signature
    /// level READ only; the level writes keep <see cref="OnForOrganizationAsync"/> (only pack records resolve a level when signed).
    /// </summary>
    public async Task<RecordType> AnyPackTypeOnForOrganizationAsync(string? code, CancellationToken ct)
    {
        var c = code?.Trim();
        if (c == CertificationValues.RecordTypeCode) return await OnForOrganizationAsync(c, ct);
        if (c is not null && CoreSignedKinds.IsCoreKind(c)) return await CoreKindAsync(c, ct); // Run 15 R1 (REC-03, PD5)
        var t = string.IsNullOrEmpty(c) ? null : await db.Set<RecordType>().AsNoTracking().SingleOrDefaultAsync(x => x.Code == c && x.PackCode != null, ct);
        if (t is null) throw new NotFoundException(TypeEntity);
        if (await PackOnAsync(t.PackCode!, null, ct)) return t;
        foreach (var site in await db.Set<Site>().AsNoTracking().Select(s => s.Id).ToListAsync(ct))
            if (await PackOnAsync(t.PackCode!, site, ct)) return t;
        throw new NotFoundException(TypeEntity);
    }

    /// <summary>
    /// Run 15 R1 (REC-03, PD1, PD5; spec Pack D R1 4.3): a core signed record kind (<see cref="CoreSignedKinds"/>: work_order, work_order_step,
    /// inspection_record) is offered to the level routes only while the regulated records pack is on at the organization or one of its sites;
    /// otherwise the unknown-type 404 (the one gate of what the pack adds).
    /// </summary>
    private async Task<RecordType> CoreKindAsync(string code, CancellationToken ct)
    {
        var t = await db.Set<RecordType>().AsNoTracking().FirstOrDefaultAsync(x => x.Code == code && x.PackCode == null, ct) ?? throw new NotFoundException(TypeEntity);
        if (await PackOnAsync(Wrenchwell.Modules.Config.Contracts.RegulatedRecordsPack.Code, null, ct)) return t;
        foreach (var site in await db.Set<Site>().AsNoTracking().Select(s => s.Id).ToListAsync(ct))
            if (await PackOnAsync(Wrenchwell.Modules.Config.Contracts.RegulatedRecordsPack.Code, site, ct)) return t;
        throw new NotFoundException(TypeEntity);
    }

    /// <summary>A type by code for the organization (any of its sites); else 404 like an unknown code (used by the level routes).</summary>
    public async Task<RecordType> OnForOrganizationAsync(string? code, CancellationToken ct)
    {
        var c = code?.Trim();
        // Run 9 R3 (PEN-28-AC5, PEN-14): certifications are signed in app.record_signature, so their level is set per type like a pack type's
        if (c == CertificationValues.RecordTypeCode)
            return await db.Set<RecordType>().AsNoTracking().SingleOrDefaultAsync(x => x.Code == c && x.TableName == "app.certification", ct) ?? throw new NotFoundException(TypeEntity);
        if (c is not null && CoreSignedKinds.IsCoreKind(c)) return await CoreKindAsync(c, ct); // Run 15 R1 (REC-03, PD5)
        var t = string.IsNullOrEmpty(c) ? null
            : await db.Set<RecordType>().AsNoTracking().SingleOrDefaultAsync(x => x.Code == c && x.PackCode != null && x.TableName == PackRecordTable, ct);
        if (t is null) throw new NotFoundException(TypeEntity);
        var sites = await db.Set<Site>().AsNoTracking().Select(s => s.Id).ToListAsync(ct);
        if (!(await OnAsync(sites, ct)).Any(x => x.Id == t.Id)) throw new NotFoundException(TypeEntity);
        return t;
    }
}
