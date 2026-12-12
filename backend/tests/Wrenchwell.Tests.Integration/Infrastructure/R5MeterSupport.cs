using System.Text.Json.Nodes;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Tests.Integration.Infrastructure;

/// <summary>Round R5 meter helpers: one organization with a structure and an asset per test, meters and readings through the API.</summary>
public static class R5Meters
{
    public sealed record Ctx(ApprovalOrg Org, ApiClient Admin, Guid Asset, Guid Hours, Guid Miles, R4Assets.Structure Structure);

    private static readonly string[] AckAll =
    [
        Wrenchwell.Modules.Assets.Contracts.AssetWarningCodes.SimilarName, Wrenchwell.Modules.Assets.Contracts.AssetWarningCodes.DuplicateSerial,
        Wrenchwell.Modules.Assets.Contracts.AssetWarningCodes.NamingConvention, Wrenchwell.Modules.Assets.Contracts.AssetWarningCodes.ParentInOtherLocation,
    ];

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly Dictionary<string, (ApprovalOrg Org, R4Assets.Structure Structure)> Orgs = [];

    /// <summary>A fresh asset in a per-key organization (provisioned once per run); each test gets its own asset and meters.</summary>
    public static async Task<Ctx> NewAssetAsync(this TestDatabase fx, string key = "mtr")
    {
        (ApprovalOrg Org, R4Assets.Structure Structure) o;
        await Gate.WaitAsync();
        try
        {
            if (!Orgs.TryGetValue(key, out o))
            {
                var org = await R2.OrgAsync(fx, key);
                o = (org, await fx.StructureAsync(org));
                Orgs[key] = o;
            }
        }
        finally
        {
            Gate.Release();
        }

        var admin = await fx.AdminAsync(o.Org);
        var tag = "MTR-" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        var asset = await R4Assets.CreateAssetAsync(admin, R4Assets.NewAsset(o.Structure.PumpClass, o.Structure.Room1, "Metered pump " + tag, tag, ack: AckAll));
        var hours = await fx.ListValueAsync(o.Org.Org.OrgId, "Meter unit", "hours");
        var miles = await fx.ListValueAsync(o.Org.Org.OrgId, "Meter unit", "miles");
        return new Ctx(o.Org, admin, asset, hours, miles, o.Structure);
    }

    public static async Task<string> TagAsync(ApiClient client, Guid asset) => (string)(await R4Assets.DetailAsync(client, asset))["tag"]!;

    public static object Meter(string name, Guid unit, string kind = "cumulative", decimal? rollover = null, string source = "manual") =>
        new { name, kind, unitValueId = unit, source, rolloverValue = rollover, plausibleMin = (decimal?)null, plausibleMax = (decimal?)null };

    public static async Task<Guid> CreateMeterAsync(ApiClient client, Guid asset, object body) =>
        Guid.Parse((string)(await R3.CreatedJsonAsync(await client.PostAsync($"/api/v1/assets/{asset}/meters", body)))["id"]!);

    public static object Reading(decimal value, DateTimeOffset observedAt, string? key = null, string? note = null) =>
        new { value, observedAt, sourceRef = key ?? "qa-" + Ids.New(), note, clientTime = (DateTimeOffset?)null, deviceId = (string?)null };

    public static Task<HttpResponseMessage> PostReadingAsync(ApiClient client, Guid meter, decimal value, DateTimeOffset at, string? key = null) =>
        client.PostAsync($"/api/v1/meters/{meter}/readings", Reading(value, at, key));

    /// <summary>Records a reading that must be accepted; returns the result body.</summary>
    public static async Task<JsonObject> ReadAsync(ApiClient client, Guid meter, decimal value, DateTimeOffset at, string? key = null) =>
        await R3.CreatedJsonAsync(await PostReadingAsync(client, meter, value, at, key));

    public static async Task<JsonObject> DetailAsync(ApiClient client, Guid meter) => await R2.OkJsonAsync(await client.GetAsync($"/api/v1/meters/{meter}"));

    public static async Task<JsonObject> SummaryAsync(ApiClient client, Guid meter) => (await DetailAsync(client, meter))["meter"]!.AsObject();

    public static async Task<JsonArray> ReadingsAsync(ApiClient client, Guid meter, string query = "") =>
        (await R2.OkJsonAsync(await client.GetAsync($"/api/v1/meters/{meter}/readings?pageSize=200{query}")))["items"]!.AsArray();

    public static decimal? Num(JsonNode? n) => n is null ? null : (decimal)n;

    public static Task<long> AuditCountAsync(this TestDatabase fx, Guid org, string action, Guid entity) =>
        fx.CountAsync(org, "SELECT count(*) FROM audit.audit_event WHERE action = @a AND entity_id = @e", ("a", action), ("e", entity));
}
