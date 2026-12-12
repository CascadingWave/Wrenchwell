using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run2;

/// <summary>
/// Run 2 Round E (AST-30 / INV-29, custody) helpers shared by <see cref="CustodyTests"/> and <see cref="CustodyJobTests"/>.
/// Everything new is reached through HTTP or SQL text, so the test project compiles before the custody code exists and the
/// tests fail at run time (red). Data setup: the portable flag of a class is set with one SQL statement as ww_app under the
/// tenant scope (app.asset_class.is_portable, M028); every custody record is created through the API.
/// </summary>
public static class CustodyQa
{
    public const string Base = "/api/v1/custody";

    public static string Suffix() => " " + Guid.NewGuid().ToString("N")[..4];

    public static string Tag(string prefix) => $"{prefix}-{Guid.NewGuid():N}"[..14].ToUpperInvariant();

    /// <summary>Organization, structure (S1 rooms + S2 garage), administrator, a portable "Hand tools" class and one asset in it at S1 Room 1.</summary>
    public sealed record Ctx(ApprovalOrg O, R4Assets.Structure S, ApiClient Admin, Guid ToolClass, Guid Asset, string ShortCode);

    public static async Task<Ctx> SetupAsync(TestDatabase fx, string key, string assetName = "Torque wrench")
    {
        var o = await R2.OrgAsync(fx, key);
        var suffix = Suffix();
        var s = await fx.StructureAsync(o, suffix);
        var admin = await fx.AdminAsync(o);
        var tools = await fx.ClassAsync(o.Org.OrgId, "Hand tools" + suffix);
        await fx.MakePortableAsync(o.Org.OrgId, tools);
        var asset = await R4Assets.CreateAssetAsync(admin, R4Assets.NewAsset(tools, s.Room1, assetName, Tag("T")));
        var shortCode = (string)(await R4Assets.DetailAsync(admin, asset))["shortCode"]!;
        return new Ctx(o, s, admin, tools, asset, shortCode);
    }

    /// <summary>Marks a class portable (M028 column). Red until M028 adds app.asset_class.is_portable.</summary>
    public static Task<int> MakePortableAsync(this TestDatabase fx, Guid org, Guid classId) =>
        fx.AsAppAsync(org, c => Sql.ExecAsync(c, "UPDATE app.asset_class SET is_portable = true, row_version = row_version + 1 WHERE id = @id", ("id", classId)), commit: true);

    public static async Task<Guid> AssetInAsync(ApiClient admin, Guid classId, Guid location, string name, Guid? parent = null, string[]? ack = null) =>
        await R4Assets.CreateAssetAsync(admin, R4Assets.NewAsset(classId, location, name, Tag("A"), parent: parent, ack: ack));

    /// <summary>A user of a baseline role (optionally limited to sites) with a signed-in client.</summary>
    public static async Task<(Guid Id, ApiClient Client, string Name)> UserAsync(this TestDatabase fx, ApprovalOrg o, string role, string who, params Guid[] sites)
    {
        var email = $"{who}.{Guid.NewGuid():N}"[..24] + $"@{o.Org.Code}.test";
        var name = $"{who} {Guid.NewGuid().ToString("N")[..4]}";
        var id = await fx.CreateUserAsync(o.Org.OrgId, name, email, role, sites.Length == 0 ? null : sites);
        return (id, await fx.SessionAsync(o.Org.Code, email), name);
    }

    public static object CheckOut(Guid assetId, Guid? holder = null, DateTimeOffset? due = null, string? condition = null, string? note = null) =>
        new { assetId, holderUserId = holder, dueBackAt = due, conditionOut = condition, conditionOutNote = note };

    public static object CheckIn(string? condition, int rowVersion, bool? setOutOfService = null, string? reason = null, string? note = null) =>
        new { conditionIn = condition, conditionInNote = note, setOutOfService, returnReason = reason, rowVersion };

    public static object Due(DateTimeOffset? due, int rowVersion, string? reason = null) => new { dueBackAt = due, reason, rowVersion };

    /// <summary>POST /custody/check-out answered 201 with the record view.</summary>
    public static async Task<JsonObject> CheckOutOkAsync(ApiClient c, object body)
    {
        var res = await c.PostAsync($"{Base}/check-out", body);
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.Created, $"check-out: expected 201, got {(int)res.StatusCode}: {text}");
        return (JsonNode.Parse(text) as JsonObject)!;
    }

    public static async Task<JsonObject> OkAsync(HttpResponseMessage res, string what)
    {
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"{what}: expected 200, got {(int)res.StatusCode}: {text}");
        return (JsonNode.Parse(text) as JsonObject)!;
    }

    /// <summary>A refusal with the stable top-level "code" of the problem body (as the C-01/C-02 tests read it).</summary>
    public static async Task<JsonObject?> RefusedAsync(HttpResponseMessage res, HttpStatusCode status, string? code, string what)
    {
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == status, $"{what}: expected {(int)status} {code}, got {(int)res.StatusCode}: {text}");
        var json = string.IsNullOrWhiteSpace(text) ? null : JsonNode.Parse(text) as JsonObject;
        if (code is not null) Assert.True((string?)json?["code"] == code, $"{what}: expected code {code}: {text}");
        return json;
    }

    public static Guid Id(JsonObject o) => Guid.Parse((string)o["id"]!);

    public static int Rv(JsonObject o) => (int)o["rowVersion"]!;

    public static async Task<JsonObject> RecordAsync(ApiClient c, Guid id) => await OkAsync(await c.GetAsync($"{Base}/{id}"), "GET record");

    public static Task<long> OpenRowsAsync(this TestDatabase fx, Guid org, Guid asset) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.custody_record WHERE asset_id = @a AND status = 'out'", ("a", asset));

    public static Task<long> AllRowsAsync(this TestDatabase fx, Guid org, Guid asset) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.custody_record WHERE asset_id = @a", ("a", asset));

    /// <summary>
    /// Notifications of a type to a recipient (the rows the existing notification mechanism writes, as the transfer tests read
    /// them). The count is scoped to notifications about one custody record (subject_record_id) so that tests sharing an
    /// organization do not see each other's notices.
    /// </summary>
    public static Task<long> NotesAsync(this TestDatabase fx, Guid org, string type, Guid recipient, Guid record) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.notification n JOIN platform.notification_type t ON t.id = n.notification_type_id WHERE t.code = @t AND n.recipient_user_id = @u AND n.subject_record_id = @r",
            ("t", type), ("u", recipient), ("r", record));

    /// <summary>All notifications of a type about one custody record (any recipient).</summary>
    public static Task<long> NotesAboutAsync(this TestDatabase fx, Guid org, string type, Guid record) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.notification n JOIN platform.notification_type t ON t.id = n.notification_type_id WHERE t.code = @t AND n.subject_record_id = @r",
            ("t", type), ("r", record));

    public static Task<long> AuditAsync(this TestDatabase fx, Guid org, string action, Guid entity) =>
        fx.CountAsync(org, "SELECT count(*) FROM audit.audit_event WHERE action = @a AND entity_id = @e", ("a", action), ("e", entity));

    /// <summary>The new_value payload of the only audit event of an action on an entity, as text (for value checks that do not fix id key names).</summary>
    public static Task<string> AuditPayloadAsync(this TestDatabase fx, Guid org, string action, Guid entity) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT coalesce(new_value::text, '') FROM audit.audit_event WHERE action = @a AND entity_id = @e ORDER BY seq DESC LIMIT 1",
            ("a", action), ("e", entity)));

    /// <summary>True when the latest audit event of the action on the entity has the jsonb key (new_value ? key).</summary>
    public static async Task<bool> AuditHasKeyAsync(this TestDatabase fx, Guid org, string action, Guid entity, string key) =>
        await fx.CountAsync(org, "SELECT count(*) FROM audit.audit_event WHERE action = @a AND entity_id = @e AND new_value ? @k", ("a", action), ("e", entity), ("k", key)) > 0;

    public static Task<string> AssetStatusAsync(this TestDatabase fx, Guid org, Guid asset) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT status FROM app.asset WHERE id = @id", ("id", asset)));

    public static Task<Guid> OosReasonAsync(this TestDatabase fx, Guid org) => fx.ListValueAsync(org, "Out-of-service reason", "breakdown");

    public static async Task SetStatusAsync(TestDatabase fx, ApiClient admin, Guid org, Guid asset, string status)
    {
        Guid? reason = status == "out_of_service" ? await fx.OosReasonAsync(org) : null;
        await OkAsync(await admin.PostAsync($"/api/v1/assets/{asset}/status", new { status, reasonValueId = reason, rowVersion = await R4Assets.RowVersionAsync(admin, asset) }), $"status {status}");
    }

    /// <summary>A custom role holding exactly these permissions (the roles API, as IdentityApiTests does).</summary>
    public static async Task<Guid> CustomRoleAsync(ApiClient admin, string name, params string[] permissions)
    {
        var res = await admin.PostAsync("/api/v1/roles", new { name = $"{name} {Guid.NewGuid():N}"[..30], description = "QA custody role", sessionTimeoutOverrideMinutes = (int?)null, permissions, rowVersion = (int?)null });
        return Id(await OkAsync(res, "create role"));
    }
}
