using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Tenancy.Contracts;

namespace Wrenchwell.Tests.Integration.Infrastructure;

/// <summary>R4 helpers: location types, nodes and classes through the API, synthetic assets through SQL (the asset module is built in parallel).</summary>
public static class R4
{
    public static Guid Id(JsonNode? o) => Guid.Parse((string)o!["id"]!);

    public static async Task<Guid> RootTypeAsync(this TestDatabase fx, Guid org) =>
        await fx.AsAppAsync(org, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.location_node_type WHERE is_root_type"));

    public static async Task<Guid> TypeAsync(ApiClient admin, string name, params Guid[] parents) =>
        Id(await R2.OkJsonAsync(await admin.PostAsync("/api/v1/location-types", new { name, allowedParentTypeIds = parents })));

    /// <summary>Building (under the site type), Floor (under Building), Room (under Floor or Building) for an organization; created once per key.</summary>
    public static async Task<(Guid Building, Guid Floor, Guid Room)> StandardTypesAsync(this TestDatabase fx, ApprovalOrg o)
    {
        var admin = await fx.AdminAsync(o);
        var existing = await R2.OkArrayAsync(await admin.GetAsync("/api/v1/location-types"));
        Guid? Find(string n) => existing.FirstOrDefault(t => (string?)t!["name"] == n) is { } t ? Id(t) : null;
        var root = await fx.RootTypeAsync(o.Org.OrgId);
        var building = Find("Building") ?? await TypeAsync(admin, "Building", root);
        var floor = Find("Floor") ?? await TypeAsync(admin, "Floor", building);
        var room = Find("Room") ?? await TypeAsync(admin, "Room", floor, building);
        return (building, floor, room);
    }

    public static Task<HttpResponseMessage> AddNodeAsync(ApiClient c, string name, Guid type, Guid parent, string code, string? description = null) =>
        c.PostAsync("/api/v1/locations", new { name, nodeTypeId = type, parentId = parent, shortCode = code, description });

    public static async Task<Guid> NodeAsync(ApiClient c, string name, Guid type, Guid parent, string code) =>
        Id(await R2.OkJsonAsync(await AddNodeAsync(c, name, type, parent, code)));

    public static async Task<JsonObject> GetNodeAsync(ApiClient c, Guid id) => await R2.OkJsonAsync(await c.GetAsync($"/api/v1/locations/{id}"));

    public static async Task<HttpResponseMessage> MoveAsync(ApiClient c, Guid id, Guid newParent, string reason = "Plant layout change")
    {
        var node = await GetNodeAsync(c, id);
        return await c.PostAsync($"/api/v1/locations/{id}/move", new { newParentId = newParent, reason, rowVersion = (int)node["rowVersion"]! });
    }

    /// <summary>Every closure row of the organization as "ancestor|descendant|depth", sorted.</summary>
    public static Task<List<string>> ClosureAsync(this TestDatabase fx, Guid org) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, "SELECT ancestor_id::text || '|' || descendant_id::text || '|' || depth FROM app.location_closure ORDER BY 1"));

    /// <summary>The closure the adjacency list implies (recursive walk), in the same format: the two must always be equal.</summary>
    public static Task<List<string>> ClosureFromParentsAsync(this TestDatabase fx, Guid org) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            WITH RECURSIVE up(descendant_id, ancestor_id, depth) AS (
              SELECT id, id, 0 FROM app.location_node
              UNION ALL
              SELECT up.descendant_id, n.parent_id, up.depth + 1 FROM up JOIN app.location_node n ON n.id = up.ancestor_id WHERE n.parent_id IS NOT NULL)
            SELECT ancestor_id::text || '|' || descendant_id::text || '|' || depth FROM up ORDER BY 1
            """));

    public static async Task<Guid> PlannerAsync(this TestDatabase fx, ApprovalOrg o, string email, IReadOnlyList<Guid>? sites = null) =>
        await fx.CreateUserAsync(o.Org.OrgId, "Pat Planner", email, BaselineRoles.Planner, sites);

    public static async Task<Guid> ClassAsync(ApiClient admin, string name, object? extra = null)
    {
        var body = new JsonObject { ["name"] = name, ["defaultFields"] = new JsonArray() };
        if (extra is not null)
        {
            foreach (var kv in JsonNode.Parse(System.Text.Json.JsonSerializer.Serialize(extra))!.AsObject()) body[kv.Key] = kv.Value?.DeepClone();
        }

        return Id(await R2.OkJsonAsync(await admin.PostAsync("/api/v1/asset-classes", body)));
    }

    /// <summary>
    /// A synthetic asset row (and its closure self row) inserted as ww_app, optionally with one status event recording
    /// the location at the time. Test data setup only: the asset module and its API are built in parallel.
    /// </summary>
    public static async Task<Guid> AssetAsync(this TestDatabase fx, Guid org, Guid classId, Guid locationId, string tag, Guid? criticalityLevelId = null, bool withEvent = false)
    {
        var id = Guid.CreateVersion7();
        await fx.AsAppAsync(org, async c =>
        {
            await Sql.ExecAsync(c, """
                INSERT INTO app.asset (org_id, id, short_code, tag, name, asset_class_id, location_id, criticality_level_id, created_by, updated_by)
                VALUES (@o, @id, @code, @tag, @name, @cls, @loc, @lvl, '01900000-0000-7000-8000-000000000001', '01900000-0000-7000-8000-000000000001')
                """, ("o", org), ("id", id), ("code", "S" + id.ToString("N")[^10..]), ("tag", tag), ("name", "Test asset " + tag), ("cls", classId), ("loc", locationId),
                ("lvl", (object?)criticalityLevelId ?? DBNull.Value));
            await Sql.ExecAsync(c, "INSERT INTO app.asset_closure (org_id, ancestor_id, descendant_id, depth) VALUES (@o, @id, @id, 0)", ("o", org), ("id", id));
            if (withEvent)
            {
                await Sql.ExecAsync(c, """
                    INSERT INTO app.asset_status_event (org_id, id, asset_id, from_status, to_status, reason_text, effective_at, location_id_at_time, created_by, updated_by)
                    VALUES (@o, uuidv7(), @id, 'in_service', 'out_of_service', 'Seal leak', now(), @loc, '01900000-0000-7000-8000-000000000001', '01900000-0000-7000-8000-000000000001')
                    """, ("o", org), ("id", id), ("loc", locationId));
            }

            return true;
        }, commit: true);
        return id;
    }

    public static async Task AssertProblemFieldAsync(HttpResponseMessage res, string field)
    {
        await R2.AssertStatusAsync((HttpStatusCode)422, res);
        var body = await ApiClient.JsonAsync(res);
        Assert.True(body["errors"]?[field] is not null, $"expected a field error on {field}: {body.ToJsonString()}");
    }
}
