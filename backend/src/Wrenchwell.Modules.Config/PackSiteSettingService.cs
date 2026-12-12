using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Config.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Config;

/// <summary>
/// Run 13 R2 (FL10, FL33; F1217, FLT-25, FLT-56 AC4; contract 3): the protected settings of a pack (pack data pack_settings) per site or for the
/// organization, in app.pack_site_setting. A person drafts a value with a reason (3 to 500) from a date not in the past (the site-local date of
/// the application clock); another person holding the setting's verb at the site approves it (the drafter: 409 approver_must_differ) or the
/// draft is withdrawn (config.packsetting.rejected). Approving supersedes the approved row of the same scope and key (moved to superseded first,
/// so the partial unique index holds). Two approvals at once: the draft row is locked, the second answers 409 setting_not_draft. A person only
/// (403 regulated_action_person_only with one records.regulatedaction.refused row). Every change is audited in its transaction. Another
/// organization's or an out-of-site row or site answers the unknown 404. This is the one writer of app.pack_site_setting.
/// </summary>
/// <remarks>
/// Run 14 R2 (REF-21, RR8; spec R2 2.8, 3.5): a setting whose pack data names lock_when_calculation_exists is refused 409 setting_locked at the
/// draft and at the approval once a stored run of a listed calculation exists at the scope (IPackSettingLock, implemented by the Calculations
/// module; pack-neutral, no pack id here). The approval re-checks under the scope's exclusive advisory lock, so it and a first run at the same
/// moment are serialized. The refusal is audited in its own unit under the item's lock_audit_event (else config.packsetting.locked).
/// </remarks>
public sealed class PackSiteSettingService(AppDbContext db, IAuditWriter audit, IActorContext actor, IAccessEvaluator access, IClock clock, IRefusalAudit refusals,
    IPackSettingLock? settingLock = null)
{
    public const string Entity = "Pack setting";
    public const string SiteEntity = "Site";

    private EffectiveAccess? _access;

    // ------------------------------------------------------------------------------------------------ reads

    /// <summary>GET /fleet/settings?siteId=: every setting of the pack with the value in force today, its source and the drafts of the scope.</summary>
    public async Task<PackSettingList> ListAsync(string packCode, string viewArea, Guid? siteId, CancellationToken ct = default)
    {
        if (siteId is { } site) await EnsureSiteAsync(site, viewArea, Actions.View, ct);
        var content = await PackSettingReads.ContentAsync(db, packCode, siteId, ct);
        var day = await DayAsync(siteId, ct);
        var drafts = await db.Set<PackSiteSetting>().AsNoTracking().Where(r => r.PackCode == packCode && r.SiteId == siteId && r.Status == Run13FleetR2Values.SettingDraft)
            .OrderBy(r => r.DraftedAt).ToListAsync(ct);
        var items = new List<PackSettingItem>();
        foreach (var def in (content?["pack_settings"] as JsonArray ?? []).OfType<JsonObject>())
        {
            if ((string?)def["key"] is not { } key) continue;
            var now = await PackSettingReads.ResolveAsync(db, packCode, siteId, key, day, ct, content);
            var locking = LockList(def);
            var locked = locking.Count > 0 && settingLock is not null && await settingLock.IsLockedAsync(locking, siteId, exclusive: false, ct);
            items.Add(new PackSettingItem(key, (string?)def["label"] ?? key, (string?)def["type"] ?? "text", ToElement(now.Value), now.Source, now.RowId, ToElement(def["default"]),
                [.. drafts.Where(d => d.SettingKey == key).Select(View)], locked));
        }

        var drafters = drafts.Select(d => d.DraftedBy).Distinct().ToList();
        var names = await db.Set<AppUser>().AsNoTracking().Where(u => drafters.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        items = [.. items.Select(i => i with { Drafts = [.. i.Drafts.Select(d => d with { DraftedByName = names.GetValueOrDefault(d.DraftedBy) })] })];
        return new PackSettingList(packCode, siteId, day, items);
    }

    // ------------------------------------------------------------------------------------------------ draft, approve, withdraw

    /// <summary>PUT /fleet/settings/{key}: a draft of <paramref name="key"/> (422 for an invalid value, reason or date; 404 for an unknown key or site).</summary>
    public async Task<PackSettingView> DraftAsync(string packCode, string key, DraftPackSetting req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        await PersonOnlyAsync("draft", req.SiteId, null, ct);
        var content = await PackSettingReads.ContentAsync(db, packCode, req.SiteId, ct);
        var def = PackSettingReads.Definition(content, key?.Trim() ?? string.Empty);
        var verb = def is null ? null : Verb(def);
        if (req.SiteId is { } site) await EnsureSiteAsync(site, verb?.Area ?? Areas.Configuration, verb?.Action ?? Actions.Edit, ct);
        else if (verb is { } v && (await AccessAsync(ct)).SitesFor($"{v.Area}.{v.Action}") is not { AllSites: true }) throw new ForbiddenException("An organization value needs the setting's right at every site.");
        if (def is null) throw new NotFoundException(Entity);
        var errors = new Dictionary<string, string[]>();
        var reason = Clean(req.Reason);
        if (reason is null || reason.Length < Run13FleetR2Values.SettingReasonMin || reason.Length > Run13FleetR2Values.SettingReasonMax)
            errors["reason"] = [$"Say why, in {Run13FleetR2Values.SettingReasonMin} to {Run13FleetR2Values.SettingReasonMax} characters."];
        var today = await DayAsync(req.SiteId, ct);
        if (req.EffectiveFrom is not { } from) errors["effectiveFrom"] = ["Give the date the value starts."];
        else if (from < today) errors["effectiveFrom"] = ["The start date cannot be in the past."];
        var value = CheckValue(def, req.Value, errors);
        if (errors.Count > 0) throw new ValidationException(errors);
        await EnsureUnlockedAsync(def, packCode, req.SiteId, null, "draft", exclusive: false, ct);

        var now = await DbClock.NowAsync(db, ct);
        var row = new PackSiteSetting
        {
            Id = Ids.New(), SiteId = req.SiteId, PackCode = packCode, SettingKey = (string)def["key"]!, Value = value!.ToJsonString(), Reason = reason!, EffectiveFrom = req.EffectiveFrom!.Value,
            Status = Run13FleetR2Values.SettingDraft, DraftedBy = actor.ActorId, DraftedAt = now,
        };
        db.Add(row);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(PackSettingEvents.Drafted, Run13FleetR2Values.SettingEntityType, row.Id, null,
            new { pack_code = packCode, setting_key = row.SettingKey, site_id = row.SiteId, value = value, effective_from = row.EffectiveFrom, status = row.Status, drafted_by = row.DraftedBy },
            reason, SiteId: row.SiteId), ct);
        return View(row);
    }

    /// <summary>POST /fleet/settings/{id}/approve: another person with the setting's verb approves the draft; the approved row of the scope is superseded.</summary>
    public async Task<PackSettingView> ApproveAsync(Guid id, CancellationToken ct = default)
    {
        var row = await LockedAsync(id, ct);
        await PersonOnlyAsync("approve", row.SiteId, row.Id, ct);
        await EnsureRowAsync(row, ct);
        if (row.Status != Run13FleetR2Values.SettingDraft) throw NotDraft();
        if (row.DraftedBy == actor.ActorId)
            throw new CodedException(409, PackSettingCodes.ApproverMustDiffer, "The person who drafted a setting cannot approve it. Ask another administrator.");
        // Run 13 Gate 4 (CS13-21): the value is checked again against the content in force at the approval (its bounds may have changed since the draft)
        var def = PackSettingReads.Definition(await PackSettingReads.ContentAsync(db, row.PackCode, row.SiteId, ct), row.SettingKey) ?? throw new NotFoundException(Entity);
        var recheck = new Dictionary<string, string[]>();
        using (var drafted = System.Text.Json.JsonDocument.Parse(row.Value)) CheckValue(def, drafted.RootElement.Clone(), recheck);
        if (recheck.Count > 0) throw new ValidationException(recheck);
        await EnsureUnlockedAsync(def, row.PackCode, row.SiteId, row.Id, "approve", exclusive: true, ct);
        var now = await DbClock.NowAsync(db, ct);
        var replaced = await db.Set<PackSiteSetting>()
            .Where(r => r.PackCode == row.PackCode && r.SettingKey == row.SettingKey && r.SiteId == row.SiteId && r.Status == Run13FleetR2Values.SettingApproved && r.Id != row.Id)
            .ToListAsync(ct);
        foreach (var old in replaced)
        {
            old.Status = Run13FleetR2Values.SettingSuperseded;
            old.UpdatedBy = actor.ActorId;
        }

        if (replaced.Count > 0) await db.SaveChangesAsync(ct);
        var tracked = await db.Set<PackSiteSetting>().SingleAsync(r => r.Id == row.Id, ct);
        tracked.Status = Run13FleetR2Values.SettingApproved;
        tracked.ApprovedBy = actor.ActorId;
        tracked.ApprovedAt = now;
        tracked.UpdatedBy = actor.ActorId;
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException e) when (e.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            throw NotDraft();
        }

        await audit.WriteAsync(new AuditEntry(PackSettingEvents.Approved, Run13FleetR2Values.SettingEntityType, row.Id, new { status = Run13FleetR2Values.SettingDraft },
            new
            {
                pack_code = row.PackCode, setting_key = row.SettingKey, site_id = row.SiteId, value = JsonNode.Parse(row.Value), effective_from = row.EffectiveFrom,
                status = tracked.Status, drafted_by = row.DraftedBy, approved_by = actor.ActorId, approved_at = now, superseded_ids = replaced.Select(r => r.Id).ToArray(),
            }, row.Reason, SiteId: row.SiteId), ct);
        return View(tracked);
    }

    /// <summary>POST /fleet/settings/{id}/withdraw: the draft is withdrawn with a reason (config.packsetting.rejected); a non-draft answers 409 setting_not_draft.</summary>
    public async Task<PackSettingView> WithdrawAsync(Guid id, WithdrawPackSetting? req, CancellationToken ct = default)
    {
        var row = await LockedAsync(id, ct);
        await PersonOnlyAsync("withdraw", row.SiteId, row.Id, ct);
        await EnsureRowAsync(row, ct);
        if (row.Status != Run13FleetR2Values.SettingDraft) throw NotDraft();
        var reason = Clean(req?.Reason);
        if (reason is { Length: > Run13FleetR2Values.SettingReasonMax }) throw new ValidationException("reason", $"Keep the reason to {Run13FleetR2Values.SettingReasonMax} characters.");
        var tracked = await db.Set<PackSiteSetting>().SingleAsync(r => r.Id == row.Id, ct);
        tracked.Status = Run13FleetR2Values.SettingWithdrawn;
        tracked.UpdatedBy = actor.ActorId;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(PackSettingEvents.Rejected, Run13FleetR2Values.SettingEntityType, row.Id, new { status = Run13FleetR2Values.SettingDraft },
            new { pack_code = row.PackCode, setting_key = row.SettingKey, site_id = row.SiteId, status = tracked.Status, withdrawn_by = actor.ActorId, drafted_by = row.DraftedBy },
            reason, SiteId: row.SiteId), ct);
        return View(tracked);
    }

    // ------------------------------------------------------------------------------------------------ helpers

    /// <summary>The calculation names of the item's lock_when_calculation_exists list (empty when it names none).</summary>
    private static List<string> LockList(JsonObject def) =>
        def[PackSettingLocks.LockWhenCalculationExists] is JsonArray a ? [.. a.Select(n => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null).OfType<string>()] : [];

    /// <summary>
    /// Run 14 R2 (REF-21, spec R2 2.8): refuses 409 setting_locked when the item names lock_when_calculation_exists and a run of a listed
    /// calculation exists at the scope; the refusal row is written in its own unit (it stays although the request is refused). The approval
    /// passes <paramref name="exclusive"/> so the check runs under the scope's exclusive advisory lock.
    /// </summary>
    private async Task EnsureUnlockedAsync(JsonObject def, string packCode, Guid? siteId, Guid? rowId, string attempted, bool exclusive, CancellationToken ct)
    {
        var calculations = LockList(def);
        if (calculations.Count == 0 || settingLock is null || !await settingLock.IsLockedAsync(calculations, siteId, exclusive, ct)) return;
        var action = (string?)def[PackSettingLocks.LockAuditEvent] is { Length: > 0 } named ? named : PackSettingLocks.DefaultLockedEvent;
        var key = (string)def["key"]!;
        await refusals.WriteRequiredAsync(new AuditEntry(action, Run13FleetR2Values.SettingEntityType, rowId ?? Guid.Empty, null,
            new { pack_code = packCode, setting_key = key, site_id = siteId, attempted, calculations, code = PackSettingCodes.Locked }, null, SiteId: siteId), ct);
        var message = (string?)def["lock_message"] is { Length: > 0 } text
            ? text
            : "This setting is locked: a calculation that depends on it is already stored at this scope. Changing it now is a separate workflow.";
        throw new CodedException(409, PackSettingCodes.Locked, message);
    }

    private static CodedException NotDraft() => new(409, PackSettingCodes.NotDraft, "This setting is no longer a draft (it was approved or withdrawn already).");

    /// <summary>The verb a setting is changed under (pack data "verb", area.action); null for a setting that names none (configuration.edit then).</summary>
    private static (string Area, string Action)? Verb(JsonObject def) =>
        (string?)def["verb"] is { } v && v.Split('.') is [var area, var action] ? (area, action) : null;

    /// <summary>The row, locked FOR UPDATE (two approvals at once are decided one after the other); an unknown id (or another organization's) is 404.</summary>
    private async Task<PackSiteSetting> LockedAsync(Guid id, CancellationToken ct)
    {
        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM app.pack_site_setting WHERE id = {id} FOR UPDATE", ct);
        return await db.Set<PackSiteSetting>().AsNoTracking().SingleOrDefaultAsync(r => r.Id == id, ct) ?? throw new NotFoundException(Entity);
    }

    /// <summary>The caller holds the setting's verb at the row's site (or every site for an organization row); else the unknown-id 404.</summary>
    private async Task EnsureRowAsync(PackSiteSetting row, CancellationToken ct)
    {
        var content = await PackSettingReads.ContentAsync(db, row.PackCode, row.SiteId, ct);
        var verb = PackSettingReads.Definition(content, row.SettingKey) is { } def ? Verb(def) : null;
        var (area, action) = verb ?? (Areas.Configuration, Actions.Edit);
        var a = await AccessAsync(ct);
        var allowed = row.SiteId is { } s ? a.HasForSite(area, action, s) : a.SitesFor($"{area}.{action}") is { AllSites: true };
        if (!allowed) throw new NotFoundException(Entity);
    }

    /// <summary>The site exists for the caller's organization and the caller holds <paramref name="area"/>.<paramref name="action"/> there; else the unknown-site 404.</summary>
    private async Task EnsureSiteAsync(Guid siteId, string area, string action, CancellationToken ct)
    {
        if (!await db.Set<Site>().AsNoTracking().AnyAsync(s => s.Id == siteId, ct) || !(await AccessAsync(ct)).HasForSite(area, action, siteId)) throw new NotFoundException(SiteEntity);
    }

    private async Task<EffectiveAccess> AccessAsync(CancellationToken ct) => _access ??= await access.ForUserAsync(actor.ActorId, null, ct);

    /// <summary>S27: a person acting directly; any other caller is refused 403 with one records.regulatedaction.refused row in its own unit.</summary>
    private async Task PersonOnlyAsync(string action, Guid? siteId, Guid? rowId, CancellationToken ct)
    {
        if (RegulatedActorGuard.IsAllowed(actor.ActorKind, actor.Source)) return;
        await refusals.WriteAsync(new AuditEntry(RegulatedActorGuard.RefusedEvent, Run13FleetR2Values.SettingEntityType, rowId ?? Guid.Empty, null,
            new { actor_kind = ActorKinds.ToDb(actor.ActorKind), source = actor.Source, action, subject_kind = Run13FleetR2Values.SettingEntityType, reason = "human_only", code = RegulatedActorGuard.Code },
            null, SiteId: siteId), ct);
        RegulatedActorGuard.Ensure(actor.ActorKind, actor.Source);
    }

    /// <summary>The site-local date of the application clock at the site (the organization's business date for an organization value).</summary>
    private async Task<DateOnly> DayAsync(Guid? siteId, CancellationToken ct) =>
        siteId is { } s ? await R5Reads.LocalDateAsync(db, s, clock.UtcNow, ct) : await BusinessDate.DateOfAsync(db, clock.UtcNow, ct);

    /// <summary>The value checked against the setting's type (bool, int with min and max, choice, text with max_length); null with an error otherwise.</summary>
    private static JsonNode? CheckValue(JsonObject def, JsonElement? value, Dictionary<string, string[]> errors)
    {
        if (value is not { } v || v.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            errors["value"] = ["Give the value."];
            return null;
        }

        var type = (string?)def["type"] ?? "text";
        switch (type)
        {
            case "bool" when v.ValueKind is JsonValueKind.True or JsonValueKind.False:
                return JsonValue.Create(v.GetBoolean());
            case "int" when v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n):
                if ((int?)def["min"] is { } min && n < min || (int?)def["max"] is { } max && n > max)
                {
                    errors["value"] = [$"Give a whole number from {(int?)def["min"] ?? 0} to {(int?)def["max"] ?? int.MaxValue}."];
                    return null;
                }

                return JsonValue.Create(n);
            case "choice" when v.ValueKind == JsonValueKind.String && (def["choices"] as JsonArray ?? []).Any(c => (string?)c == v.GetString()):
                return JsonValue.Create(v.GetString());
            // Run 13b R2 (F1539): a list of codes or whole numbers (at most max_items, default 20; each code at most 60 characters, each number from min)
            case "list" when v.ValueKind == JsonValueKind.Array:
            {
                var items = new JsonArray();
                foreach (var x in v.EnumerateArray())
                {
                    if (x.ValueKind == JsonValueKind.String && x.GetString()!.Trim() is { Length: >= 1 and <= 60 } code) items.Add(code);
                    else if (x.ValueKind == JsonValueKind.Number && x.TryGetInt32(out var whole) && whole >= ((int?)def["min"] ?? 1)) items.Add(whole);
                    else
                    {
                        errors["value"] = ["Give a list of codes (1 to 60 characters) or whole numbers."];
                        return null;
                    }
                }

                if (items.Count > ((int?)def["max_items"] ?? 20))
                {
                    errors["value"] = [$"Give at most {(int?)def["max_items"] ?? 20} items."];
                    return null;
                }

                return items;
            }
            case "text" when v.ValueKind == JsonValueKind.String:
                var text = v.GetString()!.Trim();
                if (text.Length > ((int?)def["max_length"] ?? 200))
                {
                    errors["value"] = [$"Keep the value to {(int?)def["max_length"] ?? 200} characters."];
                    return null;
                }

                return JsonValue.Create(text);
            default:
                errors["value"] = [$"Give a value of type {type}."];
                return null;
        }
    }

    private static JsonElement? ToElement(JsonNode? node) => node is null ? null : JsonSerializer.SerializeToElement(node);

    private static PackSettingView View(PackSiteSetting r) =>
        new(r.Id, r.PackCode, r.SettingKey, r.SiteId, JsonSerializer.SerializeToElement(JsonNode.Parse(r.Value)), r.Reason, r.EffectiveFrom, r.Status, r.DraftedBy, r.DraftedAt,
            r.ApprovedBy, r.ApprovedAt);

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}
