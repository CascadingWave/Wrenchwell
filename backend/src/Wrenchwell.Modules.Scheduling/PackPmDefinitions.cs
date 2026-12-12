using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Config.Contracts;
using Wrenchwell.Modules.Scheduling.Contracts;
using Wrenchwell.Packs.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Scheduling;

/// <summary>
/// Run 12 R4 (S19, F552; spec 2): the pm_definitions handler. Items {code, name, kind, asset_class, checklist_template, active, regulated,
/// interval_value?, interval_unit?, hard_max_value?, hard_max_unit?, hard_max_action?, event_codes?, citation} are content data of the pack
/// version; the organization's PMs are written at switch-on (<see cref="PackPmDefinitionProvisioner"/>). A regulated definition carries its
/// hard maximum as data with a citation (never a number in code).
/// </summary>
public sealed class PmDefinitionsPackHandler : IPackContentHandler
{
    public string Key => "pm_definitions";

    public int Order => 98;

    public IEnumerable<PackProblem> Validate(string fileName, string path, JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Array)
        {
            yield return new PackProblem(fileName, path, "must be a list of PM definitions");
            yield break;
        }

        var i = 0;
        foreach (var item in value.EnumerateArray())
        {
            var at = $"{path}[{i++}]";
            if (Str(item, "code") is not { Length: >= 3 and <= 120 }) yield return new PackProblem(fileName, at + ".code", "is required");
            if (Str(item, "name") is not { Length: >= 3 and <= 200 }) yield return new PackProblem(fileName, at + ".name", "is required (3 to 200 characters)");
            if (Str(item, "kind") is not { } kind || !PmKinds.All.Contains(kind)) yield return new PackProblem(fileName, at + ".kind", "must be a PM kind");
            foreach (var code in Strings(item, "event_codes").Where(c => !PmEventCodes.IsAllowed(c)))
                yield return new PackProblem(fileName, at + ".event_codes", $"{code} is not a registered event code");
            if (Bool(item, "regulated") && (Int(item, "hard_max_value") is not > 0 || Str(item, "hard_max_unit") is null || string.IsNullOrWhiteSpace(Str(item, "citation"))))
                yield return new PackProblem(fileName, at + ".hard_max_value", "a regulated PM definition carries its hard maximum and a citation");
            // Run 13 R3 (FLT-20, FLT-35): a flag target names a flag code; each completion source names its record type and a known guard
            if (item.TryGetProperty("target_flag", out var tf) && (tf.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(tf.GetString())))
                yield return new PackProblem(fileName, at + ".target_flag", "must name a flag code");
            if (item.TryGetProperty("completion_sources", out var cs))
            {
                if (cs.ValueKind != JsonValueKind.Array) yield return new PackProblem(fileName, at + ".completion_sources", "must be a list");
                else
                {
                    var k = 0;
                    foreach (var s in cs.EnumerateArray())
                    {
                        var sp = $"{at}.completion_sources[{k++}]";
                        if (Str(s, "record_type") is not { Length: > 0 }) yield return new PackProblem(fileName, sp + ".record_type", "is required");
                        if (Str(s, "guard") is { } g && g != PmCompletionGuards.AllComponentsPass) yield return new PackProblem(fileName, sp + ".guard", $"{g} is not a completion guard");
                    }
                }
            }
        }
    }

    public Task ApplyAsync(PackApplyContext context, JsonElement value, CancellationToken ct) => Task.CompletedTask;

    internal static string? Str(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    internal static int? Int(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) ? n : null;

    internal static bool Bool(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    internal static string[] Strings(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array ? [.. v.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!)] : [];
}

/// <summary>
/// Run 12 R4 (S19, S38; spec 2, 4): at a site switch-on each active PM definition of the pack's latest content becomes one active PM of the
/// organization targeting the class at that site (found by name, else created through the PM service as the system actor and activated by
/// the person switching the pack on, so a regulated definition keeps the two-person rule). An inactive definition (the per-shift variant) is
/// not materialized: a site enables it by its own PM. Event definitions listen to their codes; calendar definitions count from the switch-on date.
/// </summary>
public sealed class PackPmDefinitionProvisioner(AppDbContext db, IServiceProvider services, IActorContext actor) : IPackSwitchObserver
{
    private const string WorkOrderTypeList = "work order type";
    private const string PriorityList = "work order priority";
    private const string RoutinePmType = "routine_pm";
    private const string RoutinePriority = "routine";

    public async Task OnSwitchedOnAsync(Guid packId, string packCode, Guid? siteId, DateTimeOffset at, CancellationToken ct = default)
    {
        if (siteId is not { } site) return; // a class target names its site
        var content = await PackContentPins.SwitchedOn(db, packId, siteId) // Run 12 Gate 4 (CSE-17): the version pinned at the switch-on
            .Select(v => v.Content).FirstOrDefaultAsync(ct);
        if (content is null || JsonNode.Parse(content) is not JsonObject manifest || manifest["pm_definitions"] is not JsonArray items) return;
        var today = await R5Reads.LocalDateAsync(db, site, at, ct);
        // resolved here, not in the constructor: the PM service depends (through the pack switches) on the switch service that holds the observers
        var pms = (IPmScheduleService)services.GetService(typeof(IPmScheduleService))!;
        foreach (var item in items.OfType<JsonObject>().Where(i => (bool?)i["active"] == true))
        {
            var name = ((string?)item["name"])?.Trim();
            if (string.IsNullOrEmpty(name) || await db.Set<PmSchedule>().AnyAsync(p => p.Name == name, ct)) continue;
            var classId = await ByNameAsync(manifest, "asset_classes", (string?)item["asset_class"], n => db.Set<AssetClass>().AsNoTracking()
                .Where(c => c.NameNormalized == n).Select(c => (Guid?)c.Id).FirstOrDefaultAsync(ct));
            var templateId = await ByNameAsync(manifest, "checklist_templates", (string?)item["checklist_template"], n => db.Set<ChecklistTemplate>().AsNoTracking()
                .Where(t => t.Name.Trim().ToLower() == n).Select(t => (Guid?)t.Id).FirstOrDefaultAsync(ct));
            if (classId is null && (string?)item["target_flag"] is null) continue;
            var regulated = (bool?)item["regulated"] == true;
            var triggers = new List<PmTriggerInput>();
            foreach (var code in (item["event_codes"] as JsonArray ?? []).Select(c => (string?)c).OfType<string>())
                triggers.Add(new PmTriggerInput(null, PmTriggerKinds.Event, null, new JsonObject { [PmEventParams.EventCode] = code }, true));
            if ((int?)item["interval_value"] is { } every && (string?)item["interval_unit"] is { } unit)
                triggers.Add(new PmTriggerInput(null, PmTriggerKinds.Calendar, new CalendarTrigger(every, unit, "fixed", today), null, true));
            if (triggers.Count == 0) continue;
            // Run 13 R3 (FLT-20, FLT-35; FL15): a definition may target the assets carrying a pack flag (target_flag), carry its lead time and early
            // completion rule, be a regulatory inspection, and name the record types whose signed record completes a cycle (completion_sources)
            var flag = (string?)item["target_flag"];
            var target = flag is not null ? new PmTargetInput(PmTargetTypes.PackFlag, null, null, null, site, flag) : new PmTargetInput(PmTargetTypes.AssetClass, null, classId, null, site);
            var sources = item["completion_sources"] is JsonArray cs && cs.Count > 0 ? cs.ToJsonString() : null;
            var input = new PmScheduleInput(
                name, PackStarterText(item), (string?)item["kind"], await ListValueAsync(WorkOrderTypeList, RoutinePmType, ct), await ListValueAsync(PriorityList, RoutinePriority, ct),
                templateId, null, null, null, null, (int?)item["lead_time_days"] ?? default(int), null, null, null, null, null,
                regulated, regulated ? (int?)item["hard_max_value"] : null, regulated ? (string?)item["hard_max_unit"] : null, null, null, (string?)item["citation"],
                regulated ? today : null, regulated ? (string?)item["hard_max_action"] : null, (string?)item["early_completion_rule"],
                [target], triggers, CertificateRequired: (bool?)item["certificate_required"], Regulatory: (bool?)item["regulatory"])
            {
                CompletionSources = sources,
            };
            var id = Ids.New();
            var view = await AsSystemAsync(() => pms.CreateAsync(new CreatePmSchedule(id, input), ct));
            await pms.ActivateAsync(id, new ActivatePmSchedule(view.RowVersion), ct);
        }
    }

    private static string? PackStarterText(JsonObject item) => (bool?)item["starter"] == true ? (string?)item["starter_label"] : null;

    private static async Task<Guid?> ByNameAsync(JsonObject manifest, string key, string? code, Func<string, Task<Guid?>> find)
    {
        if (code is null || manifest[key] is not JsonArray list) return null;
        var name = list.OfType<JsonObject>().FirstOrDefault(i => (string?)i["code"] == code)?["name"]?.GetValue<string>()?.Trim().ToLowerInvariant();
        return name is null ? null : await find(name);
    }

    private async Task<Guid?> ListValueAsync(string list, string code, CancellationToken ct) =>
        await (from v in db.Set<ConfigListValue>().AsNoTracking()
               join l in db.Set<ConfigList>().AsNoTracking() on v.ListId equals l.Id
               where l.NameNormalized == list && v.Code == code
               select (Guid?)v.Id).FirstOrDefaultAsync(ct);

    /// <summary>The PM is created as the system actor so the person switching the pack on may activate a regulated one (never the creator, PMS separation).</summary>
    private async Task<T> AsSystemAsync<T>(Func<Task<T>> work)
    {
        if (actor is not ActorContext ctx || ctx.ActorKind != ActorKind.User) return await work();
        var (id, kind, name) = (ctx.ActorId, ctx.ActorKind, ctx.ActorName);
        ctx.ActorId = SystemActor.Id;
        ctx.ActorKind = ActorKind.SystemJob;
        ctx.ActorName = SystemActor.Name;
        try
        {
            return await work();
        }
        finally
        {
            ctx.ActorId = id;
            ctx.ActorKind = kind;
            ctx.ActorName = name;
        }
    }
}
