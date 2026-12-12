using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Config.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Config;

/// <summary>
/// Run 15 R1 (REC-01, PD1; spec Pack D R1 4.1): GET /regulated-records/settings, the pack settings read of the regulated records pack: the
/// notice in force for the organization (statements and the behaviours the switch turns on), the content version the switch pinned, the
/// confirmed notice versions and the effective switch with its change reason. The pack off at the organization and at every site answers the
/// unknown-resource 404 (the one gate, <see cref="RegulatedRecordsPack"/>). Read only: nothing is written. Per caller organization (RLS).
/// </summary>
public sealed class RegulatedRecordsSettingsService(AppDbContext db, IClock clock, RegulatedRecordsPack gate, PackSiteSettingService packSettings)
{
    public const string Entity = "Regulated records settings";

    public async Task<RegulatedRecordsSettingsView> GetAsync(CancellationToken ct = default)
    {
        var pack = await db.Set<Pack>().AsNoTracking().SingleOrDefaultAsync(p => p.Code == RegulatedRecordsPack.Code, ct) ?? throw new NotFoundException(Entity);
        var sites = await db.Set<Site>().AsNoTracking().Select(s => s.Id).ToListAsync(ct);
        var orgOn = await gate.IsOnAsync(null, ct);
        var sitesOn = new List<Guid>();
        foreach (var site in sites)
        {
            if (await gate.IsOnAsync(site, ct)) sitesOn.Add(site);
        }

        if (!orgOn && sitesOn.Count == 0) throw new NotFoundException(Entity);

        var open = await db.Set<PackSwitch>().AsNoTracking().Where(s => s.PackId == pack.Id && s.EffectiveTo == null).ToListAsync(ct);
        var scope = open.FirstOrDefault(s => s.SiteId == null && s.State == "on") ?? open.Where(s => s.State == "on").OrderBy(s => s.EffectiveFrom).FirstOrDefault();
        Guid? siteId = orgOn ? null : sitesOn[0];
        var today = await PackNoticeService.LocalTodayAsync(db, clock, siteId, ct);
        var notices = PackNoticeService.InForce(await PackNoticeService.VersionsAsync(db, [pack.Id], ct), today).OrderBy(n => n.Code, StringComparer.Ordinal).ToList();
        var notice = notices.FirstOrDefault();

        RegulatedRecordsContentVersionView? version = null;
        if (await PackContentPins.InForceVersionAsync(db, pack.Id, siteId, ct, clock.UtcNow) is { } pinned
            && await db.Set<PackContentVersion>().AsNoTracking().SingleOrDefaultAsync(v => v.Id == pinned.Id, ct) is { } v)
        {
            string? status = null;
            if (pinned.Content is { } text)
            {
                using var doc = JsonDocument.Parse(text);
                if (doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("contentStatus", out var cs) && cs.ValueKind == JsonValueKind.String)
                    status = cs.GetString();
            }

            version = new RegulatedRecordsContentVersionView(v.Id, v.Version, v.SourceCitation, v.EffectiveFrom, status);
        }

        var confirmed = await db.Database.SqlQuery<ConfirmationRow>($"""
            SELECT DISTINCT x ->> 'code' AS "Code", (x ->> 'version')::int AS "Version"
            FROM audit.audit_event e
            CROSS JOIN LATERAL jsonb_array_elements(CASE WHEN jsonb_typeof(e.new_value -> 'notice_confirmations') = 'array' THEN e.new_value -> 'notice_confirmations' ELSE '[]'::jsonb END) x
            WHERE e.entity_id = {pack.Id} AND e.action = {ConfigEvents.PackSwitchChanged}
            UNION
            SELECT e.new_value ->> 'code', (e.new_value ->> 'version')::int
            FROM audit.audit_event e
            WHERE e.entity_id = {pack.Id} AND e.action = {PackNoticeEvents.Confirmed} AND e.new_value ->> 'code' IS NOT NULL
            """).ToListAsync(ct);
        return await R2Async(new RegulatedRecordsSettingsView(pack.Id, pack.Code, pack.Name, notice is null ? null : PackNoticeService.View(notice, pack, true), version,
            [.. confirmed.Where(c => c.Code is not null).OrderBy(c => c.Code, StringComparer.Ordinal).ThenBy(c => c.Version).Select(c => new RegulatedRecordsNoticeConfirmationView(c.Code!, c.Version))],
            new RegulatedRecordsSwitchView(orgOn ? "on" : "off", scope?.ChangeReason, scope?.EffectiveFrom, sitesOn))
        {
            Notices = [.. notices.Select(n => PackNoticeService.View(n, pack, true))], // Run 15 R4 (REC-53, RC2)
        }, ct);
    }

    /// <summary>Run 15 R2 (REC-17, REC-25-AC4, REC-26, F1605): the additive parts of the settings read.</summary>
    private async Task<RegulatedRecordsSettingsView> R2Async(RegulatedRecordsSettingsView view, CancellationToken ct)
    {
        var now = clock.UtcNow;
        var today = await BusinessDate.DateOfAsync(db, now, ct);
        var settings = (await packSettings.ListAsync(RegulatedRecordsPack.Code, Wrenchwell.Modules.Access.Contracts.Areas.PackRecords, null, ct)).Items;

        // REC-17: every pack record type of a pack in force for the organization; strict unless an approved row is in force today
        var activePacks = await (from s in db.Set<PackSwitch>().AsNoTracking()
                                 join p in db.Set<Pack>().AsNoTracking() on s.PackId equals p.Id
                                 where s.State == "on" && s.EffectiveTo == null
                                 select p.Code).Distinct().ToListAsync(ct);
        var types = await db.Set<RecordType>().AsNoTracking().Where(t => t.PackCode != null && activePacks.Contains(t.PackCode) && t.TableName == PackRecordTable)
            .OrderBy(t => t.Code).Select(t => new { t.Id, t.Code, t.Name }).ToListAsync(ct);
        var typeIds = types.Select(t => t.Id).ToList();
        var approved = await db.Set<RecordTypeStepUpSetting>().AsNoTracking().Where(r => typeIds.Contains(r.RecordTypeId) && r.Status == R3Values.StepUpApproved).ToListAsync(ct);
        var modes = types.Select(t =>
        {
            var rows = approved.Where(r => r.RecordTypeId == t.Id).ToList();
            var inForce = rows.Where(r => r.EffectiveFrom <= today).OrderByDescending(r => r.EffectiveFrom).ThenByDescending(r => r.ApprovedAt).FirstOrDefault();
            var next = rows.Where(r => r.EffectiveFrom > today).OrderBy(r => r.EffectiveFrom).FirstOrDefault();
            return new RegulatedRecordsStepUpModeView(t.Code, t.Name, inForce?.StepUpMode ?? R3Values.StepUpStrict, inForce?.EffectiveFrom, next?.StepUpMode, next?.EffectiveFrom);
        }).ToList();

        // REC-25-AC4: holders of pack_records.sign (own role or a live team) without an unrevoked attestation. R1+R2 review fix (item 6): the one
        // holders query (SigningHoldersQuery, behind SigningHolders.HoldersAsync): an active role, a live (active) team, an active non-external person
        var holders = (await SigningHoldersQuery.HoldersAsync(db, "pack_records", "sign", now, ct)).ToList();
        var attested = await db.Set<UserIdentityAttestation>().AsNoTracking().Where(a => holders.Contains(a.UserId) && a.RevokedAt == null).Select(a => a.UserId).Distinct().ToListAsync(ct);
        var signers = await db.Set<AppUser>().AsNoTracking().Where(u => holders.Contains(u.Id) && !attested.Contains(u.Id) && u.Status == "active" && u.Id != SystemActor.Id)
            .OrderBy(u => u.FullName).Select(u => new RegulatedRecordsSignerView(u.Id, u.FullName)).ToListAsync(ct);

        // REC-26: the active register entry of the e-signature certification type (the later of its review and creation dates)
        var letter = await (from d in db.Set<ControlledDocument>().AsNoTracking()
                            join v in db.Set<ConfigListValue>().AsNoTracking() on d.DocumentTypeValueId equals v.Id
                            where v.Code == CertificationLetterType && d.Status == R5Values.RegisterActive
                            orderby d.CreatedAt descending
                            select new { d.DocumentId, d.LastReviewedOn, d.CreatedAt }).FirstOrDefaultAsync(ct);
        return view with
        {
            Settings = settings, StepUpModes = modes, SignersWithoutAttestation = signers,
            CertificationLetter = letter is null ? null : new RegulatedRecordsCertificationLetterView(letter.DocumentId, letter.LastReviewedOn ?? DateOnly.FromDateTime(letter.CreatedAt.UtcDateTime), null),
        };
    }

    private const string PackRecordTable = "app.pack_record";
    private const string CertificationLetterType = "e_signature_certification";

    private sealed class ConfirmationRow
    {
        public string? Code { get; set; }

        public int Version { get; set; }
    }
}
