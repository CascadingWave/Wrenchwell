using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Identity.Contracts;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Retention;

/// <summary>
/// Run 13 R3 (FLT-38; spec 5, 3.3; seam P10): the generic print and summary of a pack record (GET /pack-records/{id}/print and /summary). Read
/// under the record's own visibility and pack_records.view at its site (an unknown, other organization's or out-of-site record answers the
/// unknown-id 404 and nothing is audited). The page model reads the layout's print_template (data: the statement, the note, the entity, address
/// and identification fields), the record's component set (the original and its signed follow-ups: their dates and the latest result of each
/// component) and the derived valid-through date of the set. The summary needs the final signature (409 summary_requires_signed_report) and a
/// set whose every component passes (409 summary_requires_all_pass, the failing labels listed). records.packrecord.printed (kind report or
/// summary) is written before the page is answered: an unaudited print is never served.
/// </summary>
public sealed class PackRecordPrintService(AppDbContext db, IAuditWriter audit, PackRecordService records, IOneTimeCodes codes, IRecordVisibility visibility, IClock clock)
{
    /// <summary>Run 15 R8 (FDA-48): the layout key asking for the identity block (facility, site times, performer); layout data, never a pack name here.</summary>
    public const string IdentityKey = "print_identity";

    /// <summary>Run 15 R8 (FDA-47-AC4, RC7): the layout key naming the pack setting (bool) that shows the derived initials beside the printed name.</summary>
    public const string InitialsSettingKey = "initials_setting";

    public async Task<PackRecordPrintView> PrintAsync(Guid id, string kind, CancellationToken ct = default)
    {
        var (row, type) = await records.VisibleAsync(id, track: false, ct, requirePackOn: false);
        await records.EnsureAsync(Actions.View, row.SiteId, ct);
        var layout = PackLayout.Of(type, row.LayoutVersion);
        var template = layout?.Json["print_template"] as JsonObject;
        var cfg = PackComponentSets.ConfigOf(type, row.LayoutVersion);
        // Run 13 fix round 2 (B1): signed means the final signature's lock (a closed record without it is not a signed report)
        var signed = row.LockedAt is not null;
        var fields = PackRecordFields.Read(row.Fields);
        // Run 13 R4 (Run 9 R4Fix3 SW sweep, PEN-32): a field hidden from the caller is absent from the page (value and key), as on every read
        foreach (var hidden in await visibility.HiddenFieldsAsync(type.Code, ct)) fields.Remove(hidden);
        PackComponentSet? set = null;
        // Run 13 fix round 2 (B1): the set is the one of the record's ORIGINAL (a follow-up prints the whole set), and its validity is stored on the original
        var root = cfg is null ? row.Id : await PackComponentSets.RootOfAsync(db, row.Id, cfg, ct);
        if (cfg is not null) set = await PackComponentSets.SetAsync(db, root, cfg, ct, serialize: false);
        if (kind == PackPrintKinds.Summary)
        {
            if (!signed) throw new CodedException(409, FleetMaintenanceCodes.SummaryRequiresSigned, "The summary is printed from a signed report. Sign the report first.");
            if (set is not null && !set.AllPass)
                throw new CodedException(409, FleetMaintenanceCodes.SummaryRequiresAllPass, "Every component must pass before the summary prints. Failed: " + string.Join(", ", set.Failing) + ".",
                    new Dictionary<string, object?> { ["failing"] = set.Failing });
        }

        var validThrough = await db.Set<DerivedValidity>().AsNoTracking().Where(v => v.RecordId == root && v.State == R6Values.ValidityCurrent)
            .Select(v => (DateOnly?)v.ValidThrough).FirstOrDefaultAsync(ct);
        var orgName = await db.Set<Organization>().AsNoTracking().Where(o => o.Id == row.OrgId).Select(o => o.Name).SingleOrDefaultAsync(ct);
        var entity = Field(fields, template, "entity_field") ?? Field(fields, template, "kept_by_field") ?? orgName;
        // Run 15 R1 (REC-07, spec Pack D R1 4.11): every signature in slot order (record-level signatures last), each with its printed name, time,
        // meaning and the label stored at signing (the live label of the slot rule for a row signed before M264), level and version
        var all = await db.Set<RecordSignature>().AsNoTracking().Where(s => s.PackRecordId == row.Id).ToListAsync(ct);
        var signature = all.OrderByDescending(s => s.SignedAt).FirstOrDefault();
        var ruleIds = all.Where(s => s.SlotRuleId != null).Select(s => s.SlotRuleId!.Value).Distinct().ToList();
        var liveLabels = await (from r in db.Set<SignatureSlotRule>().AsNoTracking()
                                join v in db.Set<ConfigListValue>().AsNoTracking() on r.MeaningId equals v.Id
                                where ruleIds.Contains(r.Id)
                                select new { r.Id, v.Label }).ToDictionaryAsync(x => x.Id, x => x.Label, ct);
        var blocks = all.OrderBy(s => s.SlotNo is null).ThenBy(s => s.SlotNo).ThenBy(s => s.SignedAt).ThenBy(s => s.Id)
            .Select(s => new PackPrintSignature(s.SlotNo, s.SignerNamePrinted, s.MeaningLabel ?? (s.SlotRuleId is { } rid ? liveLabels.GetValueOrDefault(rid) : null) ?? s.Meaning, s.Meaning,
                s.SignedAt, s.Level, s.RecordVersion, s.RecordVersion == row.RecordVersion)).ToList();
        var date = cfg is not null && fields.GetValueOrDefault(cfg.DateField) is { } d
                   && DateOnly.TryParseExact(d, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ? day : (DateOnly?)null;
        var page = new PackRecordPrintView(kind, row.Id, type.Code, row.Title, date, set?.FollowUpDates ?? [], entity, Field(fields, template, "address_field"),
            Field(fields, template, "company_number_field"), Field(fields, template, "serial_number_field"), kind == PackPrintKinds.Summary ? Text(template, "statement") : null,
            validThrough, signed, codes.QrSvg($"/pack-records/{type.Code}/{row.Id}"), Text(template, "note"),
            [.. (set?.Latest ?? []).Select(c => new PackPrintComponent(c.Key, c.Label, c.Result, c.Date))], fields, signature?.SignerNamePrinted, signature?.SignedAt)
        {
            Signatures = blocks,
            OutsideSignatures = await records.OutsideSignaturesAsync(row, type, ct), // Run 15 R4 (REC-52, RC4): labelled attachments, never signatures
        };
        if (layout?.Json[IdentityKey] is JsonValue iv && iv.TryGetValue<bool>(out var identity) && identity)
            page = await IdentityAsync(page, row, type, layout, blocks, ct);
        await audit.WriteAsync(new AuditEntry(FleetMaintenanceEvents.PackRecordPrinted, PackRecordEntityTypes.Record, row.Id, null,
            new { pack_record_id = row.Id, record_type = type.Code, kind, signed, valid_through = validThrough }, null, SiteId: row.SiteId), ct);
        return page;
    }

    /// <summary>
    /// Run 15 R8 (FDA-47, FDA-48; spec 3.3, 4.1): the identity block: the facility (the record's site: its name and address, read under RLS), the
    /// occurred-at and recorded-at (the record's stored created_at, the DB clock) as site-local text with the zone named, the performer by the
    /// printed name stored at signing (the first signature in slot order, else the creator's name) and, while the layout's initials setting is
    /// on at the site, the initials derived from that printed name (never stored).
    /// </summary>
    private async Task<PackRecordPrintView> IdentityAsync(PackRecordPrintView page, PackRecord row, RecordType type, PackLayout layout, IReadOnlyList<PackPrintSignature> blocks,
        CancellationToken ct)
    {
        var site = await db.Set<Site>().AsNoTracking().Where(s => s.Id == row.SiteId)
            .Select(s => new { s.TimeZone, s.AddressLine1, s.AddressLine2, s.City, s.Region, s.PostalCode }).SingleOrDefaultAsync(ct);
        var name = await db.Set<LocationNode>().AsNoTracking().Where(n => n.Id == row.SiteId).Select(n => n.Name).SingleOrDefaultAsync(ct);
        var address = site is null ? null
            : string.Join(", ", new[] { site.AddressLine1, site.AddressLine2, site.City, site.Region, site.PostalCode }.Where(p => !string.IsNullOrWhiteSpace(p)));
        string? Local(DateTimeOffset? at) => at is { } a && site?.TimeZone is { Length: > 0 } zone ? Tenancy.Contracts.SiteDateMath.ToSiteLocalText(a, zone) : null;
        var performer = blocks.FirstOrDefault()?.SignerName
                        ?? await db.Set<AppUser>().AsNoTracking().Where(u => u.Id == row.CreatedBy).Select(u => u.FullName).SingleOrDefaultAsync(ct);
        string? initials = null;
        if (layout.Json[InitialsSettingKey] is JsonValue sv && sv.TryGetValue<string>(out var settingKey) && type.PackCode is { } pack
            && (await PackSettingReads.NowAsync(db, pack, row.SiteId, settingKey, clock.UtcNow, ct)).Bool)
            initials = PrintedNames.Initials(performer);
        return page with
        {
            FacilityName = name, FacilityAddress = string.IsNullOrEmpty(address) ? null : address, OccurredAtSite = Local(row.OccurredAt ?? row.CreatedAt),
            RecordedAtSite = Local(row.CreatedAt), PerformerNamePrinted = performer, PerformerInitials = initials,
        };
    }

    private static string? Text(JsonObject? template, string key) => template?[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    private static string? Field(IReadOnlyDictionary<string, string?> fields, JsonObject? template, string key) =>
        Text(template, key) is { } code && fields.GetValueOrDefault(code) is { Length: > 0 } value ? value : null;
}
