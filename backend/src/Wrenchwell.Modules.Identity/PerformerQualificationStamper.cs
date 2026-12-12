using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Identity.Contracts;
using Wrenchwell.SharedKernel;
using S = Wrenchwell.Modules.Identity.Contracts.CertificationStampValues;

namespace Wrenchwell.Modules.Identity;

/// <summary>
/// Run 14 R6 (REF-60, REF-62, REF-63; Functional Spec Refrigerant R6 section 2.6): THE one certification stamper (<see cref="ICertificationStamper"/>)
/// of pack records and pack-own tables. The as-at date is the record's site-local date; each qualification of the person (type level, no scope)
/// is read as the latest status history row with effective_on on or before it (ties by seq), then <see cref="QualificationStatus.Holds"/> applies
/// the expiry and the end. Number and issuer come from that row, never the live record. The history read runs inside a savepoint: any database
/// failure rolls back to it and answers basis unavailable with flag stamp_unavailable, so the caller saves the record anyway. A person unknown to
/// the organization is the unknown 404. Generic: "certified" types are the types a live requirement row names, an apprentice type is the one
/// the switched-on pack content marks stamp_role apprentice, the type match reads the asset's live flags' asset_flag requirement groups. No
/// pack code, type name or number in code.
/// </summary>
public sealed class PerformerQualificationStamper(AppDbContext db, IClock clock) : ICertificationStamper, IPersonCertificationReader
{
    /// <summary>
    /// Run 14 R6 (REF-59-AC3): the badge of each person today (organization business date), by the stamp's rules: certified when a certified type
    /// is held, else apprentice, else the precedence suspended, expired, revoked, else none. Types are the names held today; never a number.
    /// </summary>
    public async Task<IReadOnlyDictionary<Guid, PersonCertification>> ForUsersAsync(IReadOnlyCollection<Guid> userIds, Guid? siteId, CancellationToken ct = default)
    {
        var result = new Dictionary<Guid, PersonCertification>();
        if (userIds.Count == 0) return result;
        var today = siteId is { } s ? await R5Reads.LocalDateAsync(db, s, clock.UtcNow, ct) : await BusinessDate.DateOfAsync(db, clock.UtcNow, ct);
        var (apprentice, stamps) = await StampContentAsync(siteId, null, ct);
        // Run 14 R6 (REF-59 spec line 52; R6B_D3 sibling finding): the badge shows only where a pack that ships certification roles (stamp_role
        // types, today the refrigerant pack) is switched on for the site or the organization; elsewhere people reads carry no certification.
        // Run 14 R7 (FXR6-2): the gate is that the switched-on content SHIPS certification stamping (a qualification type carrying the stamp_role
        // key or person_only true, or a record layout naming stamp_as_of_field), not that it ships an apprentice type: a pack shipping only certified types (stamp_role
        // absent, as the loader admits) still gives the badge; a pack with neither (Fleet, Safety) still gives none
        if (!stamps) return result;
        var required = await db.Set<QualificationRequirement>().AsNoTracking().Where(x => x.RetiredAt == null).Select(x => x.QualificationTypeId).Distinct().ToListAsync(ct);
        var certified = required.Where(t => !apprentice.Contains(t)).ToHashSet();
        var ids = userIds.Distinct().ToList();
        var quals = await (from q in db.Set<Qualification>().AsNoTracking()
                           join t in db.Set<QualificationType>().AsNoTracking() on q.QualificationTypeId equals t.Id
                           where ids.Contains(q.UserId) && q.ScopeKind == null
                           select new { q.UserId, q.QualificationTypeId, t.Name, q.Status, q.EndedOn, q.ExpiresOn, q.IssuedOn }).ToListAsync(ct);
        foreach (var u in ids)
        {
            var mine = quals.Where(q => q.UserId == u && (q.IssuedOn is null || q.IssuedOn <= today)).ToList();
            bool Held(string status, DateOnly? ended, DateOnly? expires) => QualificationStatus.Holds(status == QualificationStatus.Valid ? QualificationStatus.Valid : status, ended, expires, today);
            bool IsCertified(Guid type) => certified.Count == 0 ? !apprentice.Contains(type) : certified.Contains(type);
            var held = mine.Where(q => Held(q.Status, q.EndedOn, q.ExpiresOn)).ToList();
            var others = mine.Where(q => IsCertified(q.QualificationTypeId)).ToList();
            var state = held.Any(q => IsCertified(q.QualificationTypeId)) ? PersonCertificationStates.Certified
                : held.Any(q => apprentice.Contains(q.QualificationTypeId)) ? PersonCertificationStates.Apprentice
                : others.Any(q => q.Status == QualificationStatus.Suspended) ? PersonCertificationStates.Suspended
                : others.Any(q => QualificationStatus.NotWithdrawn.Contains(q.Status)) ? PersonCertificationStates.Expired
                : others.Any(q => q.Status == QualificationStatus.Revoked) ? PersonCertificationStates.Revoked
                : PersonCertificationStates.None;
            result[u] = new PersonCertification(state, [.. held.Select(q => q.Name).Distinct().OrderBy(n => n, StringComparer.OrdinalIgnoreCase)], today);
        }

        return result;
    }

    private const string Savepoint = "ww_certification_stamp";
    private const int MaxBytes = 4096;

    /// <summary>The apprentice type names of a content version (immutable content: cached by version id).</summary>
    private static readonly ConcurrentDictionary<Guid, (HashSet<string> Names, bool Stamps)> ApprenticeNames = new();

    private sealed record Cert(Guid TypeId, string Type, string? Number, string? Issuer, string Status, DateOnly EffectiveOn, DateOnly? ExpiresOn);

    public async Task<CertificationStamp> StampAsync(CertificationStampRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var performerName = request.PerformerUserId is { } p ? await NameAsync(p, ct) : null;
        var supervisorName = request.SupervisorUserId is { } sv ? await NameAsync(sv, ct) : null;
        var asOf = request.AsOfDate ?? await R5Reads.LocalDateAsync(db, request.SiteId, request.OccurredAt, ct);
        var stampedAt = await db.Database.SqlQuery<DateTimeOffset>($"SELECT now() AS \"Value\"").SingleAsync(ct);
        var tx = db.Database.CurrentTransaction;
        if (tx is not null) await tx.CreateSavepointAsync(Savepoint, ct);
        try
        {
            var stamp = await BuildAsync(request, performerName, supervisorName, asOf, stampedAt, ct);
            if (tx is not null) await tx.ReleaseSavepointAsync(Savepoint, ct);
            return stamp;
        }
        catch (Exception e) when (IsDatabase(e))
        {
            if (tx is not null) await tx.RollbackToSavepointAsync(Savepoint, CancellationToken.None);
            var flags = new List<string> { S.FlagUnavailable };
            if (request.PerformerUserId is null) flags.Insert(0, S.FlagExternal);
            var role = request.PerformerUserId is null ? S.RoleExternal : S.RoleNone;
            return Finish(request, performerName, supervisorName, asOf, stampedAt, S.BasisUnavailable, role, [], [], flags);
        }
    }

    private async Task<string> NameAsync(Guid userId, CancellationToken ct) =>
        await db.Set<AppUser>().AsNoTracking().Where(u => u.Id == userId && u.Id != SystemActor.Id).Select(u => u.FullName).SingleOrDefaultAsync(ct)
        ?? throw new NotFoundException("User");

    private async Task<CertificationStamp> BuildAsync(CertificationStampRequest r, string? performerName, string? supervisorName, DateOnly asOf, DateTimeOffset stampedAt,
        CancellationToken ct)
    {
        // Run 14 R6 (review R6-2, conservative): the certified types are the types the requirements of the record's own PACK name (record type,
        // work order template, asset class or flag rows provisioned by that pack), its apprentice types that pack's content; no pack or no such
        // requirement: the certification scope is unknown (role none, flag certification_scope_unknown), never "any type counts"
        var packCode = await PackOfAsync(r, ct);
        var apprentice = packCode is null ? [] : await ApprenticeTypesAsync(r.SiteId, ct, packCode);
        var certified = packCode is null ? [] : (await RequiredTypesOfPackAsync(packCode, ct)).Where(t => !apprentice.Contains(t)).ToHashSet();
        var perf = r.PerformerUserId is { } p ? await CertsAsOfAsync(p, asOf, ct) : [];
        var sup = r.SupervisorUserId is { } s ? await CertsAsOfAsync(s, asOf, ct) : [];
        bool Certified(Cert c) => certified.Contains(c.TypeId);
        bool Active(Cert c) => c.Status == S.CertActive;

        var flags = new List<string>();
        string role;
        if (r.PerformerUserId is null)
        {
            role = S.RoleExternal;
            flags.Add(S.FlagExternal);
        }
        else if (certified.Count > 0 && perf.Any(c => Active(c) && Certified(c)))
        {
            role = S.RoleCertified;
            if (r.AssetId is { } asset && await MismatchAsync(asset, perf.Where(c => Active(c)).Select(c => c.TypeId).ToHashSet(), ct)) flags.Add(S.FlagTypeMismatch);
        }
        else if (perf.Any(c => Active(c) && apprentice.Contains(c.TypeId)))
        {
            role = S.RoleApprentice;
            if (r.SupervisorUserId is null) flags.Add(S.FlagApprenticeNoSupervisor);
        }
        else if (certified.Count == 0)
        {
            // R6 fix-delta finding 2: a pack with no requirement rows (or only apprentice types) cannot say who is certified: role none and
            // certification_scope_unknown, never certified by an unrelated type; an active apprentice type of the pack still stamps apprentice (above)
            role = S.RoleNone;
            flags.Add(S.FlagScopeUnknown);
        }
        else
        {
            role = S.RoleNone;
            var mine = perf.Where(Certified).ToList();
            flags.Add(mine.Any(c => c.Status == S.CertSuspended) ? S.FlagSuspended
                : mine.Any(c => c.Status == S.CertExpired) ? S.FlagExpired
                : mine.Any(c => c.Status == S.CertRevoked) ? S.FlagRevoked
                : S.FlagNoCertification);
        }

        if (r.SupervisorUserId is { } supervisor)
        {
            if (supervisor == r.PerformerUserId) flags.Add(S.FlagSupervisorIsPerformer);
            else if (certified.Count > 0 && !sup.Any(c => Active(c) && Certified(c))) flags.Add(S.FlagSupervisorNotCertified);
        }

        return Finish(r, performerName, supervisorName, asOf, stampedAt, S.BasisHistory, role, perf, sup, flags);
    }

    /// <summary>
    /// Spec 2.6 type match (REF-62): the asset's live pack flags with asset_flag requirement rows in an any-of group; a certified performer who
    /// holds none of a group's types on the day is a type_mismatch. No flag with rows (the shipped empty list): no type match.
    /// </summary>
    private async Task<bool> MismatchAsync(Guid assetId, HashSet<Guid> held, CancellationToken ct)
    {
        var flags = await db.Set<AssetPackFlag>().AsNoTracking().Where(f => f.AssetId == assetId && f.ClearedAt == null).Select(f => f.PackFlagDefinitionId).ToListAsync(ct);
        if (flags.Count == 0) return false;
        var rows = await db.Set<QualificationRequirement>().AsNoTracking()
            .Where(x => x.RetiredAt == null && x.SubjectKind == "asset_flag" && x.SubjectId != null && flags.Contains(x.SubjectId!.Value) && x.RoleCode == null)
            .Select(x => new { x.SubjectId, Group = x.AnyOfGroup ?? x.Id.ToString(), x.QualificationTypeId }).ToListAsync(ct);
        // review nit: a group is per subject (flag) and group code, so two flags sharing a group code stay two requirements
        return rows.GroupBy(x => (x.SubjectId, x.Group)).Any(g => !g.Any(x => held.Contains(x.QualificationTypeId)));
    }

    /// <summary>The pack of the record being stamped: its record type's pack, else the pack of its asset's class; null when neither names one.</summary>
    private async Task<string?> PackOfAsync(CertificationStampRequest r, CancellationToken ct)
    {
        // R6 fix-delta: the pack the owning module names (switched on for the organization or the record's site) comes first
        if (r.PackCode is { Length: > 0 } named
            && await db.Set<Pack>().AsNoTracking().AnyAsync(k => k.Code == named && db.Set<PackSwitch>().Any(w => w.PackId == k.Id && w.State == "on" && w.EffectiveTo == null && (w.SiteId == null || w.SiteId == r.SiteId)), ct))
            return named;
        // R6 fix-delta nit: a record type code resolves only to a pack switched on for the organization or the record's site
        if (r.RecordTypeCode is { Length: > 0 } code
            && await (from t in db.Set<RecordType>().AsNoTracking()
                      join k in db.Set<Pack>().AsNoTracking() on t.PackCode equals k.Code
                      where t.Code == code && db.Set<PackSwitch>().Any(w => w.PackId == k.Id && w.State == "on" && w.EffectiveTo == null && (w.SiteId == null || w.SiteId == r.SiteId))
                      select t.PackCode).FirstOrDefaultAsync(ct) is { Length: > 0 } typePack)
            return typePack;
        if (r.AssetId is not { } asset) return null;
        return await (from a in db.Set<Asset>().AsNoTracking()
                      join c in db.Set<AssetClass>().AsNoTracking() on a.AssetClassId equals c.Id
                      join k in db.Set<Pack>().AsNoTracking() on c.PackId equals k.Id
                      where a.Id == asset
                      select k.Code).FirstOrDefaultAsync(ct);
    }

    /// <summary>The qualification types named by live requirement rows provisioned from the pack (by their subject's pack).</summary>
    private async Task<HashSet<Guid>> RequiredTypesOfPackAsync(string packCode, CancellationToken ct)
    {
        var packId = await db.Set<Pack>().AsNoTracking().Where(x => x.Code == packCode).Select(x => (Guid?)x.Id).FirstOrDefaultAsync(ct);
        var templates = (await db.Set<WorkOrderTemplate>().AsNoTracking().Where(t => t.PackCode == packCode).Select(t => t.Id).ToListAsync(ct)).ToHashSet();
        var types = (await db.Set<RecordType>().AsNoTracking().Where(t => t.PackCode == packCode).Select(t => t.Code).ToListAsync(ct)).ToHashSet(StringComparer.Ordinal);
        var classes = packId is null ? [] : (await db.Set<AssetClass>().AsNoTracking().Where(c => c.PackId == packId).Select(c => c.Id).ToListAsync(ct)).ToHashSet();
        var flags = packId is null ? [] : (await db.Set<PackFlagDefinition>().AsNoTracking().Where(f => f.PackId == packId).Select(f => f.Id).ToListAsync(ct)).ToHashSet();
        // R6 fix-delta nit: only the pack's subjects are loaded (the filter runs in the query, not over every requirement row of the organization)
        var subjectIds = templates.Concat(classes).Concat(flags).ToList();
        var typeCodes = types.ToList();
        var rows = await db.Set<QualificationRequirement>().AsNoTracking()
            .Where(x => x.RetiredAt == null && ((x.SubjectId != null && subjectIds.Contains(x.SubjectId.Value)) || (x.SubjectCode != null && typeCodes.Contains(x.SubjectCode))))
            .Select(x => new { x.SubjectKind, x.SubjectId, x.SubjectCode, x.QualificationTypeId }).ToListAsync(ct);
        return [.. rows.Where(x => x.SubjectKind switch
        {
            QualificationScopes.SubjectWorkOrderTemplate => x.SubjectId is { } t && templates.Contains(t),
            QualificationScopes.SubjectRecordType => x.SubjectCode is { } c && types.Contains(c),
            QualificationScopes.SubjectAssetClass => x.SubjectId is { } k && classes.Contains(k),
            "asset_flag" => x.SubjectId is { } f && flags.Contains(f),
            _ => false,
        }).Select(x => x.QualificationTypeId)];
    }

    /// <summary>Each type-level qualification of the person as at <paramref name="asOf"/> (from the history row in force); none yet: absent.</summary>
    private async Task<List<Cert>> CertsAsOfAsync(Guid userId, DateOnly asOf, CancellationToken ct)
    {
        var quals = await (from q in db.Set<Qualification>().AsNoTracking()
                           join t in db.Set<QualificationType>().AsNoTracking() on q.QualificationTypeId equals t.Id
                           where q.UserId == userId && q.ScopeKind == null
                           select new { q.Id, q.QualificationTypeId, t.Name, q.EndedOn }).ToListAsync(ct);
        if (quals.Count == 0) return [];
        var ids = quals.Select(q => q.Id).ToList();
        var rows = await db.Set<QualificationStatusHistory>().AsNoTracking().Where(h => h.UserId == userId && ids.Contains(h.QualificationId) && h.EffectiveOn <= asOf)
            .OrderBy(h => h.EffectiveOn).ThenBy(h => h.Seq).ToListAsync(ct);
        var certs = new List<Cert>();
        foreach (var q in quals.OrderBy(q => q.Name, StringComparer.OrdinalIgnoreCase).ThenBy(q => q.Id))
        {
            var h = rows.LastOrDefault(x => x.QualificationId == q.Id);
            if (h is null) continue; // not yet on record that day
            var status = h.Status switch
            {
                Run14RefrigerantR6Values.HistorySuspended => S.CertSuspended,
                Run14RefrigerantR6Values.HistoryRevoked => S.CertRevoked,
                _ => QualificationStatus.Holds(QualificationStatus.Valid, q.EndedOn, h.ExpiresOn, asOf) ? S.CertActive : S.CertExpired,
            };
            certs.Add(new Cert(q.QualificationTypeId, q.Name, h.CertificateNumber, h.Issuer, status, h.EffectiveOn, h.ExpiresOn));
        }

        return certs;
    }

    /// <summary>The types the switched-on pack content of the site (or the organization) marks stamp_role apprentice.</summary>
    private async Task<HashSet<Guid>> ApprenticeTypesAsync(Guid? siteId, CancellationToken ct, string? packCode = null) => (await StampContentAsync(siteId, packCode, ct)).Apprentice;

    /// <summary>The apprentice types of the switched-on content and whether any of it ships certification stamping (Run 14 R7, FXR6-2).</summary>
    private async Task<(HashSet<Guid> Apprentice, bool Stamps)> StampContentAsync(Guid? siteId, string? packCode, CancellationToken ct)
    {
        var packId = packCode is null ? null : await db.Set<Pack>().AsNoTracking().Where(x => x.Code == packCode).Select(x => (Guid?)x.Id).FirstOrDefaultAsync(ct);
        var switches = await db.Set<PackSwitch>().AsNoTracking().Where(s => s.State == "on" && s.EffectiveTo == null && (siteId == null || s.SiteId == siteId || s.SiteId == null)
                                                                       && (packId == null || s.PackId == packId))
            .Select(s => new { s.PackId, s.SiteId }).Distinct().ToListAsync(ct);
        var names = new HashSet<string>(StringComparer.Ordinal);
        var stamps = false;
        foreach (var sw in switches)
        {
            var version = await PackContentPins.SwitchedOn(db, sw.PackId, sw.SiteId).Select(v => new { v.Id }).FirstOrDefaultAsync(ct);
            if (version is null) continue;
            if (!ApprenticeNames.TryGetValue(version.Id, out var parsed))
            {
                var content = await db.Set<PackContentVersion>().AsNoTracking().Where(v => v.Id == version.Id).Select(v => v.Content).SingleOrDefaultAsync(ct);
                parsed = ParseApprentice(content);
                ApprenticeNames[version.Id] = parsed;
            }

            names.UnionWith(parsed.Names);
            stamps |= parsed.Stamps;
        }

        if (names.Count == 0) return ([], stamps);
        return ([.. await db.Set<QualificationType>().AsNoTracking().Where(t => names.Contains(t.NameNormalized)).Select(t => t.Id).ToListAsync(ct)], stamps);
    }

    private const string StampAsOfFieldKey = "stamp_as_of_field";
    private const string PersonOnlyKey = "person_only";

    private static (HashSet<string> Names, bool Stamps) ParseApprentice(string? content)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        var stamps = false;
        if (string.IsNullOrEmpty(content)) return (set, stamps);
        using var doc = JsonDocument.Parse(content);
        if (doc.RootElement.TryGetProperty("qualification_requirements", out var items) && items.ValueKind == JsonValueKind.Array)
        {
            foreach (var i in items.EnumerateArray())
            {
                if (!i.TryGetProperty("qualification_type", out var t) || t.ValueKind != JsonValueKind.Object) continue;
                // FXR6-2: a certification type of the content: one carrying the stamp_role key, or a person_only type (M247: the certifications only a
                // person holds and records); Fleet and Safety types carry neither
                if (t.TryGetProperty(PersonOnlyKey, out var po) && po.ValueKind == JsonValueKind.True) stamps = true;
                if (!t.TryGetProperty(S.StampRoleKey, out var role)) continue;
                stamps = true;
                if (role.ValueKind == JsonValueKind.String && role.GetString() == S.RoleApprentice && t.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String)
                    set.Add(n.GetString()!.Trim().ToLowerInvariant());
            }
        }

        // FXR6-2: a record layout that names the stamp as-of field stamps certification on its records
        if (doc.RootElement.TryGetProperty("record_layouts", out var layouts) && layouts.ValueKind == JsonValueKind.Array)
            stamps |= layouts.EnumerateArray().Any(l => l.ValueKind == JsonValueKind.Object && l.TryGetProperty(StampAsOfFieldKey, out var f) && f.ValueKind == JsonValueKind.String);
        return (set, stamps);
    }

    private static CertificationStamp Finish(CertificationStampRequest r, string? performerName, string? supervisorName, DateOnly asOf, DateTimeOffset stampedAt, string basis,
        string role, List<Cert> perf, List<Cert> sup, List<string> flags)
    {
        var ordered = S.Flags.Where(flags.Contains).ToList(); // the closed list's order
        var supervisorJson = r.SupervisorUserId is { } s ? PersonJson(s, supervisorName, sup) : null;
        var json = Canonical(asOf, basis, role, r.PerformerUserId is { } p ? PersonJson(p, performerName, perf) : null, supervisorJson, ordered, stampedAt);
        if (Encoding.UTF8.GetByteCount(json) > MaxBytes)
        {
            // spec 2.6 (at most 4 kB): a person with very many qualifications keeps the certified and apprentice entries that decide the role first
            perf = [.. perf.Take(8)];
            sup = [.. sup.Take(8)];
            supervisorJson = r.SupervisorUserId is { } s2 ? PersonJson(s2, supervisorName, sup) : null;
            json = Canonical(asOf, basis, role, r.PerformerUserId is { } p2 ? PersonJson(p2, performerName, perf) : null, supervisorJson, ordered, stampedAt);
        }

        var warnings = ordered.Select(f => new CertificationStampWarning(f, Message(f), f.StartsWith("supervisor_", StringComparison.Ordinal) ? r.SupervisorUserId : r.PerformerUserId)).ToList();
        return new CertificationStamp(S.Version, asOf, basis, role, r.PerformerUserId, performerName, r.SupervisorUserId, ordered, warnings, json, supervisorJson);
    }

    /// <summary>User text for the save answer: facts for review, never a claim ("compliant", "certified").</summary>
    private static string Message(string flag) => flag switch
    {
        S.FlagNoCertification => "Saved. No active qualification on record for this person on that day; listed for review.",
        S.FlagSuspended => "Saved. The person's qualification was suspended on that day; listed for review.",
        S.FlagRevoked => "Saved. The person's qualification was revoked on that day; listed for review.",
        S.FlagExpired => "Saved. The person's qualification had expired on that day; listed for review.",
        S.FlagTypeMismatch => "Saved. The person's qualification type does not match the appliance's class; listed for review.",
        S.FlagApprenticeNoSupervisor => "Saved. An apprentice recorded the work and no supervising technician is named; listed for review.",
        S.FlagSupervisorNotCertified => "Saved. The named supervisor held no active qualification on that day; listed for review.",
        S.FlagSupervisorIsPerformer => "Saved. The supervisor named is the person who did the work; listed for review.",
        S.FlagExternal => "Saved. The work was done by an outside performer; their stated details stay on the record.",
        S.FlagUnavailable => "Saved. The qualification history could not be read; the record is listed for review.",
        _ => "Saved; listed for review.",
    };

    private static string PersonJson(Guid userId, string? name, List<Cert> certs)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            WritePerson(w, userId, name, certs);
        }

        return Encoding.UTF8.GetString(ms.ToArray());
    }

    private static void WritePerson(Utf8JsonWriter w, Guid userId, string? name, List<Cert> certs)
    {
        w.WriteStartObject();
        w.WriteString("user_id", userId.ToString());
        w.WriteString("name", name);
        w.WriteStartArray("certs");
        foreach (var c in certs)
        {
            w.WriteStartObject();
            w.WriteString("type", c.Type);
            w.WriteString("number", c.Number);
            w.WriteString("issuer", c.Issuer);
            w.WriteString("status", c.Status);
            w.WriteString("effective_on", c.EffectiveOn.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
            if (c.ExpiresOn is { } e) w.WriteString("expires_on", e.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
            else w.WriteNull("expires_on");
            w.WriteEndObject();
        }

        w.WriteEndArray();
        w.WriteEndObject();
    }

    /// <summary>The canonical stamp: fixed key order, UTF-8.</summary>
    private static string Canonical(DateOnly asOf, string basis, string role, string? performer, string? supervisor, List<string> flags, DateTimeOffset stampedAt)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            w.WriteNumber("v", S.Version);
            w.WriteString("as_of", asOf.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
            w.WriteString("basis", basis);
            w.WriteString("role", role);
            w.WritePropertyName("performer");
            if (performer is null) w.WriteNullValue();
            else w.WriteRawValue(performer);
            w.WritePropertyName("supervisor");
            if (supervisor is null) w.WriteNullValue();
            else w.WriteRawValue(supervisor);
            w.WriteStartArray("flags");
            foreach (var f in flags) w.WriteStringValue(f);
            w.WriteEndArray();
            w.WriteString("stamped_at", stampedAt.ToUniversalTime().ToString("O", System.Globalization.CultureInfo.InvariantCulture));
            w.WriteEndObject();
        }

        return Encoding.UTF8.GetString(ms.ToArray());
    }

    private static bool IsDatabase(Exception? e)
    {
        for (; e is not null; e = e.InnerException)
        {
            if (e is PostgresException or NpgsqlException) return true;
        }

        return false;
    }
}
