using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Assets.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Config.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Assets;

/// <summary>
/// Run 9 R7 (PEN-52, T7): the open holds under a pack (hold.pack_code, M099; any state but cleared, so a hold restored and awaiting its
/// sign-off still blocks). Reads only.
/// </summary>
public sealed class HoldPackBlocker(AppDbContext db) : IPackSwitchBlocker
{
    private sealed class Row
    {
        public Guid Id { get; set; }
        public Guid SiteId { get; set; }
        public string? Label { get; set; }
        public DateTimeOffset Since { get; set; }
    }

    public async Task<IReadOnlyList<PackSwitchBlockItem>> FindAsync(string packCode, Guid? siteId, CancellationToken ct = default)
    {
        var rows = await db.Database.SqlQuery<Row>($"""
            SELECT h.id AS "Id", h.site_id AS "SiteId", coalesce(a.tag || ' ' || a.name, n.name, h.reason_code) AS "Label", h.started_at AS "Since"
            FROM app.hold h
            LEFT JOIN app.asset a ON a.org_id = h.org_id AND a.id = h.target_id AND h.target_kind = 'asset'
            LEFT JOIN app.location_node n ON n.org_id = h.org_id AND n.id = h.target_id AND h.target_kind = 'location_node'
            WHERE h.pack_code = {packCode} AND h.state <> 'cleared'
            """).ToListAsync(ct);
        return [.. rows.Where(r => siteId is null || r.SiteId == siteId)
            .Select(r => new PackSwitchBlockItem(PackBlockKinds.OpenHold, AssetR5EntityTypes.Hold, r.Id, r.Label ?? "Hold", r.SiteId, r.Since))];
    }
}

/// <summary>
/// Run 9 R7 (PEN-53, D26 server half, D14; contract R7Support T8): the hold status read contract. A subject is held while one of its holds is
/// not cleared (active, or restored and awaiting its sign-off: conservative, a device must not see a green light before the sign-off). The
/// list answers every asset of the site and every location node with a hold; with changed_since only the subjects whose hold started, was
/// restored or was cleared after the instant (a released subject answers status none so a device can clear its cache). as_of is the database
/// clock at the start of the read. Site scoped by assets.view (another site, organization or an unknown id: the same 404); an external account
/// reads nothing; holds hidden from the person by a visibility rule (record type hold, K717) are absent, so the subject looks like one without a
/// hold. Reads are not audited.
/// </summary>
public sealed class HoldStatusReader(AppDbContext db, AssetAccess access, IActorContext actor, IRecordVisibility visibility, IClock clock)
{
    private const string Entity = "Hold status";

    private sealed class HoldRow
    {
        public Guid Id { get; set; }
        public string TargetKind { get; set; } = "";
        public Guid TargetId { get; set; }
        public string ReasonCode { get; set; } = "";
        public string? Impairment { get; set; }
        public string State { get; set; } = "";
        public DateTimeOffset StartedAt { get; set; }
        public DateTimeOffset? RestoredAt { get; set; }
        public DateTimeOffset? ClearedAt { get; set; }

        public Guid SiteId { get; set; }

        public string? Snapshot { get; set; }

        public string? ContactText { get; set; }
    }

    public async Task<HoldStatusView> SiteAsync(Guid? siteId, DateTimeOffset? changedSince, CancellationToken ct = default)
    {
        var asOf = await DbNowAsync(ct);
        await EnsureNotExternalAsync(ct);
        List<Guid> sites;
        if (siteId is { } s)
        {
            if (!await access.HasForSiteAsync(Areas.Assets, Actions.View, s, ct) || !await db.Set<Site>().AsNoTracking().AnyAsync(x => x.Id == s, ct)) throw new NotFoundException(Entity);
            sites = [s];
        }
        else
        {
            var visible = await access.SitesAsync(Areas.Assets, Actions.View, ct);
            sites = visible is null ? await db.Set<Site>().AsNoTracking().Select(x => x.Id).ToListAsync(ct) : [.. visible];
        }

        var hidden = await HoldsHiddenAsync(ct);
        var holds = hidden || sites.Count == 0 ? [] : await HoldsAsync(sites, ct);
        var subjects = new List<HoldStatusSubject>();
        if (changedSince is { } since)
        {
            var changed = holds.Where(h => h.StartedAt > since || h.RestoredAt > since || h.ClearedAt > since).Select(h => (h.TargetKind, h.TargetId)).Distinct().ToList();
            subjects.AddRange(changed.Select(t => Subject(t.TargetKind, t.TargetId, holds)));
        }
        else
        {
            var assets = sites.Count == 0 ? [] : await AssetsAtAsync(sites, ct);
            subjects.AddRange(assets.Select(a => Subject(R5Values.SubjectAsset, a, holds)));
            subjects.AddRange(holds.Where(h => h.TargetKind == R5Values.SubjectLocation && h.State != R5Values.HoldCleared).Select(h => h.TargetId).Distinct()
                .Select(l => Subject(R5Values.SubjectLocation, l, holds)));
        }

        return new HoldStatusView(asOf, await StalenessAsync(ct), subjects);
    }

    /// <summary>GET /assets/{id}/hold-status and /locations/{id}/hold-status: the same object for one subject (subjects[0]).</summary>
    public async Task<HoldStatusView> SubjectAsync(string kind, Guid id, CancellationToken ct = default)
    {
        var asOf = await DbNowAsync(ct);
        await EnsureNotExternalAsync(ct);
        var site = kind == R5Values.SubjectAsset ? await R5Reads.SiteOfAssetAsync(db, id, ct) : await R5Reads.SiteOfLocationAsync(db, id, ct);
        var area = kind == R5Values.SubjectAsset ? Areas.Assets : Areas.Locations;
        if (site is not { } s || !await access.HasForSiteAsync(Areas.Assets, Actions.View, s, ct) || !await access.HasForSiteAsync(area, Actions.View, s, ct))
            throw new NotFoundException(Entity);
        var holds = await HoldsHiddenAsync(ct) ? [] : await WithContactAsync((await HoldsAsync([s], ct)).Where(h => h.TargetId == id).ToList(), ct);
        return new HoldStatusView(asOf, await StalenessAsync(ct), [Subject(kind, id, holds)]);
    }

    /// <summary>The asset detail's additive fields (hold_status, hold_status_as_of) for a caller who already sees the asset.</summary>
    public async Task<(string Status, DateTimeOffset AsOf)> ForAssetDetailAsync(Guid assetId, CancellationToken ct = default)
    {
        var asOf = await DbNowAsync(ct);
        if (await HoldsHiddenAsync(ct)) return (HoldStatusValues.None, asOf);
        var held = await db.Set<Hold>().AsNoTracking().AnyAsync(h => h.TargetKind == R5Values.SubjectAsset && h.TargetId == assetId && h.State != R5Values.HoldCleared, ct);
        return (held ? HoldStatusValues.Held : HoldStatusValues.None, asOf);
    }

    public async Task<int> StalenessAsync(CancellationToken ct = default) =>
        (int)((await OrgRuleSettings.CurrentAsync(db, HoldStatusValues.RuleSet, HoldStatusValues.StalenessKey, ct))?.ValueNumber
              ?? throw new InvalidOperationException($"Rule {HoldStatusValues.RuleSet}/{HoldStatusValues.StalenessKey} has no value (system seed missing?)."));

    private static HoldStatusSubject Subject(string kind, Guid id, IEnumerable<HoldRow> holds)
    {
        var open = holds.Where(h => h.TargetKind == kind && h.TargetId == id && h.State != R5Values.HoldCleared).OrderBy(h => h.StartedAt).ThenBy(h => h.Id)
            .Select(h => new HoldStatusHold(h.Id, h.ReasonCode, h.StartedAt, h.Impairment, h.State, h.ContactText)).ToList();
        return new HoldStatusSubject(kind, id, open.Count > 0 ? HoldStatusValues.Held : HoldStatusValues.None, open);
    }

    private async Task<bool> HoldsHiddenAsync(CancellationToken ct) => (await visibility.HiddenTypesAsync(ct)).Contains(AssetR5EntityTypes.Hold);

    private async Task EnsureNotExternalAsync(CancellationToken ct)
    {
        if (actor.ActorKind == ActorKind.User && await db.Set<ExternalAccount>().AsNoTracking().AnyAsync(a => a.UserId == actor.ActorId, ct)) throw new NotFoundException(Entity);
    }

    private async Task<DateTimeOffset> DbNowAsync(CancellationToken ct) =>
        await db.Database.SqlQuery<DateTimeOffset>($"SELECT clock_timestamp() AS \"Value\"").SingleAsync(ct);

    private async Task<List<HoldRow>> HoldsAsync(List<Guid> sites, CancellationToken ct) =>
        await db.Database.SqlQuery<HoldRow>($"""
            SELECT h.id AS "Id", h.target_kind AS "TargetKind", h.target_id AS "TargetId", h.reason_code AS "ReasonCode", v.label AS "Impairment", h.state AS "State",
                   h.started_at AS "StartedAt", h.restored_at AS "RestoredAt", h.cleared_at AS "ClearedAt", h.site_id AS "SiteId",
                   h.clearance_rule_snapshot::text AS "Snapshot", NULL::text AS "ContactText"
            FROM app.hold h LEFT JOIN app.config_list_value v ON v.org_id = h.org_id AND v.id = h.reason_value_id
            WHERE h.site_id = ANY({sites.ToArray()})
            """).ToListAsync(ct);

    /// <summary>Run 13 R2 (FLT-30 AC4): the who-to-call text of each open hold whose clearance rule names a pack setting (in force at its site today).</summary>
    private async Task<List<HoldRow>> WithContactAsync(List<HoldRow> holds, CancellationToken ct)
    {
        foreach (var h in holds.Where(h => h.State != R5Values.HoldCleared && h.Snapshot is { Length: > 0 }))
        {
            if (System.Text.Json.Nodes.JsonNode.Parse(h.Snapshot!) is not System.Text.Json.Nodes.JsonObject snap
                || (string?)snap["contact_setting_key"] is not { Length: > 0 } key || (string?)snap["pack_code"] is not { Length: > 0 } pack) continue;
            var text = (await PackSettingReads.NowAsync(db, pack, h.SiteId, key, clock.UtcNow, ct)).Text;
            h.ContactText = string.IsNullOrWhiteSpace(text) ? null : text;
        }

        return holds;
    }

    private async Task<List<Guid>> AssetsAtAsync(List<Guid> sites, CancellationToken ct) =>
        await db.Database.SqlQuery<Guid>($"""
            SELECT a.id AS "Value" FROM app.asset a JOIN app.location_closure c ON c.org_id = a.org_id AND c.descendant_id = a.location_id
            WHERE c.ancestor_id = ANY({sites.ToArray()}) ORDER BY a.tag, a.id
            """).ToListAsync(ct);
}

/// <summary>
/// Run 9 R7 (PEN-53-AC3, AC6): PUT /hold-status/settings: offline.status_staleness_minutes (5 to 1440, else 422 staleness_limit_invalid),
/// a new organization version of mobile.offline with the rule-value change audit row (old and new value, actor) in the same transaction.
/// </summary>
public sealed class HoldStatusSettingsService(AppDbContext db, IAuditWriter audit, IActorContext actor, IClock clock, HoldStatusReader reader)
{
    public const int MinMinutes = 5;
    public const int MaxMinutes = 1440;

    public async Task<HoldStatusSettingsView> SetAsync(SetHoldStatusSettings req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        if (req.StalenessLimitMinutes is not { } minutes || minutes < MinMinutes || minutes > MaxMinutes)
            throw new CodedException(422, HoldStatusValues.StalenessInvalid, $"The staleness limit is a whole number of minutes from {MinMinutes} to {MaxMinutes}.");
        var old = await reader.StalenessAsync(ct);
        if (old == minutes) return new HoldStatusSettingsView(minutes);
        var set = await OrgRuleSettings.WriteAsync(db, HoldStatusValues.RuleSet, [(HoldStatusValues.StalenessKey, minutes, null, "minutes")],
            "Organization setting changed in the hold status settings (PEN-53)", actor.ActorId, clock.UtcNow, ct);
        await audit.WriteAsync(new AuditEntry("configuration.updated", "rule_set", set.Id,
            new Dictionary<string, object?> { [HoldStatusValues.StalenessKey] = old },
            new Dictionary<string, object?> { [HoldStatusValues.StalenessKey] = minutes, ["rule_set"] = HoldStatusValues.RuleSet, ["rule_set_version"] = set.Version }), ct);
        return new HoldStatusSettingsView(minutes);
    }
}
