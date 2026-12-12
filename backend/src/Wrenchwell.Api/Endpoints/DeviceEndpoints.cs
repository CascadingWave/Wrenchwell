using Wrenchwell.Api.Infrastructure;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Mobile;
using Wrenchwell.Modules.Mobile.Contracts;
using Wrenchwell.Modules.Rules;
using Wrenchwell.Modules.Rules.Contracts;

namespace Wrenchwell.Api.Endpoints;

/// <summary>
/// Run 8 R1a (PLT-62, D14): the device registry for Administrators. devices.view lists; devices.administer revokes.
/// Another organization's device id answers not found (RLS). Run 8 R4a adds remote wipe (MOB-20, DR-4, DR-5), the
/// administrator's mode flag (DR-7, K8-57) and the device settings (MR8-21, K8-49: saved as organization RULE DRAFTS through
/// the rules module, approved through the existing POST /rules/versions/{id}/approve by a different person, DS3).
/// </summary>
public static class DeviceEndpoints
{
    public static void MapDevices(this RouteGroupBuilder api)
    {
        var devices = api.MapGroup("/devices");

        devices.MapGet("", async (string? kind, string? status, int? page, int? pageSize, DeviceRegistryService svc, CancellationToken ct) =>
        {
            var (items, total) = await svc.ListAsync(kind, status, page ?? 1, pageSize ?? 50, ct);
            return Results.Ok(new { items, total });
        }).Requires(Areas.Devices, Actions.View);

        devices.MapGet("/{id:guid}", async (Guid id, DeviceRegistryService svc, CancellationToken ct) =>
            Results.Ok(await svc.GetAsync(id, ct))).Requires(Areas.Devices, Actions.View);

        devices.MapPost("/{id:guid}/revoke", async (Guid id, RevokeDeviceRequest req, DeviceRegistryService svc, CancellationToken ct) =>
        {
            await svc.RevokeAsync(id, req.Reason, ct);
            return Results.Ok(new { status = "revoked" });
        }).Requires(Areas.Devices, Actions.Administer);

        // ---------- Run 8 R4a: settings (MR8-21, PLT-19-R8-AC3, K8-49) ----------
        devices.MapGet("/settings", async (MobileConfigService config, CancellationToken ct) =>
            Results.Ok(await config.SettingsAsync(ct))).Requires(Areas.Devices, Actions.Administer);

        // save-time bound refusal in the mobile module (422 stating the bound, nothing drafted); each touched mobile.* set
        // becomes one organization rule draft in this request's transaction - the drafter can never approve it (DS3)
        devices.MapPut("/settings", async (DeviceSettingsUpdate req, MobileConfigService config, RulesService rules, CancellationToken ct) =>
        {
            var ids = new List<Guid>();
            foreach (var plan in await config.PlanSettingsDraftAsync(req, ct))
            {
                ids.Add(await rules.DraftAsync(new DraftRuleSetRequest(plan.SetName, plan.EffectiveFrom, SettingsCitation,
                    [.. plan.Values.Select(v => new NewRuleValue(v.Key, v.Number, v.Bool, v.Text, v.Date, v.Json, v.Unit, null))]), ct));
            }

            return Results.Ok(new { status = "pending_approval", versionId = ids[0], versionIds = ids });
        }).Requires(Areas.Devices, Actions.Administer);

        // ---------- Run 8 R4a: remote wipe (MOB-20) and the mode flag (DR-7, K8-57) ----------
        devices.MapPost("/{id:guid}/wipe", async (Guid id, WipeDeviceRequest req, DeviceRegistryService svc, CancellationToken ct) =>
        {
            await svc.RequestWipeAsync(id, req, ct);
            return Results.Ok(new { status = "wipe_requested" });
        }).Requires(Areas.Devices, Actions.Administer);

        devices.MapPost("/{id:guid}/cancel-wipe", async (Guid id, CancelWipeRequest? req, DeviceRegistryService svc, CancellationToken ct) =>
            Results.Ok(new { status = await svc.CancelWipeAsync(id, req ?? new CancelWipeRequest(null), ct) })).Requires(Areas.Devices, Actions.Administer);

        devices.MapPut("/{id:guid}/mode", async (Guid id, SetDeviceModeRequest req, DeviceRegistryService svc, CancellationToken ct) =>
            Results.Ok(new { mode = await svc.SetModeAsync(id, req, ct) })).Requires(Areas.Devices, Actions.Administer);
    }

    private const string SettingsCitation = "Device settings set by an Administrator on the device settings screen (MR8-21; bounds K8-10, PLT-19-R8)";
}
