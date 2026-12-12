using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Tests.Integration.Infrastructure;

/// <summary>
/// Round R4 asset helpers. Locations, classes, criticality levels and class rates belong to the Locations and Catalog
/// modules built in parallel; the asset tests create the rows they need with direct inserts through AppDbContext under
/// the tenant scope (Database Engineer data setup), never through those modules' screens or APIs.
/// </summary>
public static class R4Assets
{
    /// <summary>A child location node under <paramref name="parentId"/> with its closure rows (self plus the parent's ancestors).</summary>
    public static Task<Guid> LocationAsync(this TestDatabase fx, Guid org, Guid parentId, string name, string status = "active") =>
        fx.RunAsync(org, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            var type = await db.Set<LocationNodeType>().SingleOrDefaultAsync(t => t.NameNormalized == "area");
            if (type is null)
            {
                type = new LocationNodeType { OrgId = org, Id = Ids.New(), Name = "Area", IsRootType = false, LevelGuidance = "Building, floor, room or area" };
                db.Add(type);
                await db.SaveChangesAsync();
            }

            var node = new LocationNode { OrgId = org, Id = Ids.New(), Name = name, NodeTypeId = type.Id, ParentId = parentId, IsRoot = false, Status = status };
            db.Add(node);
            await db.SaveChangesAsync();
            var ancestors = await db.Set<LocationClosure>().Where(c => c.DescendantId == parentId).ToListAsync();
            db.Add(new LocationClosure { OrgId = org, AncestorId = node.Id, DescendantId = node.Id, Depth = 0 });
            foreach (var a in ancestors) db.Add(new LocationClosure { OrgId = org, AncestorId = a.AncestorId, DescendantId = node.Id, Depth = a.Depth + 1 });
            await db.SaveChangesAsync();
            return node.Id;
        });

    public static Task<Guid> ClassAsync(this TestDatabase fx, Guid org, string name, string? namingConvention = null, string status = "active") =>
        fx.RunAsync(org, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            var c = new AssetClass { OrgId = org, Id = Ids.New(), Name = name, NamingConvention = namingConvention, Status = status };
            db.Add(c);
            await db.SaveChangesAsync();
            return c.Id;
        });

    public static Task<Guid> CriticalityAsync(this TestDatabase fx, Guid org, string label, short rank, string consequence) =>
        fx.RunAsync(org, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            var scale = await db.Set<CriticalityScale>().SingleOrDefaultAsync(s => s.IsDefault);
            if (scale is null)
            {
                scale = new CriticalityScale { OrgId = org, Id = Ids.New(), Name = "Default", IsDefault = true, Status = "active" };
                db.Add(scale);
                await db.SaveChangesAsync();
            }

            // provisioning seeds the default A/B/C scale (ITenantBaselineStep); reuse a seeded level of the same rank
            var existing = await db.Set<CriticalityLevel>().SingleOrDefaultAsync(l => l.ScaleId == scale.Id && l.Rank == rank);
            if (existing is not null)
            {
                existing.Label = label;
                existing.ConsequenceText = consequence;
                await db.SaveChangesAsync();
                return existing.Id;
            }

            var level = new CriticalityLevel { OrgId = org, Id = Ids.New(), ScaleId = scale.Id, Label = label, Rank = rank, ConsequenceText = consequence };
            db.Add(level);
            await db.SaveChangesAsync();
            return level.Id;
        });

    public static Task<Guid> ClassRateAsync(this TestDatabase fx, Guid org, Guid classId, decimal rate) =>
        fx.RunAsync(org, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            var r = new DowntimeCostRate
            {
                OrgId = org, Id = Ids.New(), AppliesTo = "asset_class", AssetClassId = classId, RatePerHour = rate,
                EffectiveFrom = await BusinessDate.TodayAsync(db, default),
            };
            db.Add(r);
            await db.SaveChangesAsync();
            return r.Id;
        });

    /// <summary>A pack flag definition for an installed pack (pack content; superuser setup, ww_app may only read it). Idempotent by code.</summary>
    public static async Task EnsurePackFlagAsync(this TestDatabase fx, string packCode, string flagCode, string name)
    {
        await using var c = await fx.OpenAsync(DbRole.Super);
        await Sql.ExecAsync(c, """
            INSERT INTO platform.pack_flag_definition (id, pack_id, code, name, meaning, source_citation, active, created_by, updated_by)
            SELECT uuidv7(), p.id, @code, @name, 'QA flag meaning', NULL, true, @sys, @sys FROM platform.pack p WHERE p.code = @pack
            AND NOT EXISTS (SELECT 1 FROM platform.pack_flag_definition f WHERE f.code = @code)
            """, ("code", flagCode), ("name", name), ("pack", packCode), ("sys", SystemActor.Id));
    }

    public static async Task SwitchPackAsync(ApiClient admin, string packCode, string state)
    {
        var packs = await R2.OkArrayAsync(await admin.GetAsync("/api/v1/packs/switches"));
        var id = (string)packs.Select(p => p!.AsObject()).Single(p => (string?)p["code"] == packCode)["packId"]!;
        await R2.OkJsonAsync(await admin.PostAsync($"/api/v1/packs/{id}/switch", new { scope = "organization", siteId = (Guid?)null, state, reason = "QA pack switch" }));
    }

    /// <summary>One configuration list value id by list name and code (seeded baseline lists).</summary>
    public static Task<Guid> ListValueAsync(this TestDatabase fx, Guid org, string listName, string code) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<Guid>(c, """
            SELECT v.id FROM app.config_list_value v JOIN app.config_list l ON l.org_id = v.org_id AND l.id = v.list_id
            WHERE l.name_normalized = @n AND v.code = @c
            """, ("n", listName.ToLowerInvariant()), ("c", code)));

    public static object NewAsset(Guid classId, Guid locationId, string name, string tag, string? serial = null, Guid? parent = null, Guid? id = null,
        string[]? ack = null, bool catchAll = false, bool quick = false, string? manufacturer = null, decimal? purchaseCost = null,
        DateOnly? install = null, DateOnly? purchase = null, bool safety = false, Guid? criticality = null) => new
    {
        id, name, classId, locationId, parentAssetId = parent, tag, description = (string?)null, manufacturer, model = (string?)null, serialNumber = serial,
        criticalityLevelId = criticality, safetyCritical = safety, installDate = install, purchaseDate = purchase, purchaseCost, replacementValue = (decimal?)null,
        supplierName = (string?)null, catchAll, quickCreate = quick, acknowledgedWarnings = ack, clientTime = (DateTimeOffset?)null, deviceId = (string?)null,
    };

    public static async Task<Guid> CreateAssetAsync(ApiClient client, object body)
    {
        var res = await client.PostAsync("/api/v1/assets", body);
        var json = await R3.CreatedJsonAsync(res);
        return Guid.Parse((string)json["id"]!);
    }

    public static async Task<JsonObject> DetailAsync(ApiClient client, Guid id) => await R2.OkJsonAsync(await client.GetAsync($"/api/v1/assets/{id}"));

    public static async Task<int> RowVersionAsync(ApiClient client, Guid id) => (int)(await DetailAsync(client, id))["rowVersion"]!;

    public static async Task<JsonObject> ProblemAsync(HttpResponseMessage res, HttpStatusCode expected)
    {
        await R2.AssertStatusAsync(expected, res);
        return (JsonNode.Parse(await res.Content.ReadAsStringAsync()) as JsonObject)!;
    }

    public static Task<long> CountAsync(this TestDatabase fx, Guid org, string sql, params (string Name, object? Value)[] p) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<long>(c, sql, p));

    /// <summary>A small structure for one organization: two rooms under the main site, a Pump class, a second site with a room.</summary>
    public sealed record Structure(Guid Room1, Guid Room2, Guid PumpClass, Guid MotorClass, Guid Site2, Guid Site2Room);

    public static async Task<Structure> StructureAsync(this TestDatabase fx, ApprovalOrg o, string? suffix = null)
    {
        var s = suffix ?? string.Empty;
        var room1 = await fx.LocationAsync(o.Org.OrgId, o.Org.SiteId, "Room 1" + s);
        var room2 = await fx.LocationAsync(o.Org.OrgId, o.Org.SiteId, "Room 2" + s);
        var pump = await fx.ClassAsync(o.Org.OrgId, "Pump" + s);
        var motor = await fx.ClassAsync(o.Org.OrgId, "Motor" + s);
        var site2 = await fx.CreateSiteAsync(o.Org.OrgId, "Second Depot" + s, "D2" + s.Replace(" ", string.Empty, StringComparison.Ordinal));
        var site2Room = await fx.LocationAsync(o.Org.OrgId, site2, "Garage" + s);
        return new Structure(room1, room2, pump, motor, site2, site2Room);
    }
}
