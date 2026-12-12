using System.Text.Json.Nodes;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Reporting.Contracts;
using Wrenchwell.Modules.Work.Contracts;

namespace Wrenchwell.Modules.Refrigerant;

/// <summary>
/// Run 14 R1 (REF-07, RC12; spec R1 4.7): report source pack_refrigerant_appliances: one row per live appliance in the sites asked, with its
/// equipment, class, missing items, rule set and the late rule (true, false, or "no content date"). The same evaluator as the screen (R7's
/// pack_data_quality reads it too). Read only.
/// </summary>
public sealed class ApplianceRegisterRows(ApplianceReads appliances) : IPackRowSource
{
    public string Source => "pack_refrigerant_appliances";

    public IReadOnlyList<PackRowColumn> Columns { get; } =
    [
        new("appliance", "Appliance", "text"), new("equipment", "Equipment", "text"), new("rule_set", "Rule set", "text"), new("category", "Category", "text"),
        new("full_charge", "Full charge (lb)", "text"), new("missing", "Missing", "text"), new("late", "Late", "text"), new("incomplete", "Incomplete", "bool"),
    ];

    public (string Area, string Action) Permission => (Areas.Refrigerant, Actions.View);

    public async Task<IReadOnlyList<JsonObject>> RowsAsync(IReadOnlySet<Guid>? sites, CancellationToken ct = default)
    {
        var rows = new List<JsonObject>();
        foreach (var a in await appliances.ListAsync(null, null, null, null, 500, ct))
        {
            if (sites is not null && !sites.Contains(a.SiteId)) continue;
            rows.Add(new JsonObject
            {
                ["appliance"] = a.Tag + " " + a.Name, ["equipment"] = a.ParentTag ?? "none", ["rule_set"] = a.RuleSet, ["category"] = a.Category ?? "unknown",
                ["full_charge"] = a.FullCharge.State == "set" ? a.FullCharge.Value : "unknown", ["missing"] = string.Join(", ", a.Missing),
                ["late"] = a.Late is { } l ? (l ? "late" : "not late") : "no content date", ["incomplete"] = a.NeedsCompletion,
            });
        }

        return rows;
    }
}

/// <summary>Run 14 R1 (REF-03, RC12): report source pack_provisional_clocks: the open provisional clocks in the sites asked (the daily admin list).</summary>
public sealed class ProvisionalClockRows(RefrigerantProvisionalService provisional) : IPackRowSource
{
    public string Source => "pack_provisional_clocks";

    public IReadOnlyList<PackRowColumn> Columns { get; } =
    [
        new("clock", "Clock", "text"), new("subject", "Appliance", "text"), new("started_on", "Started on", "date"), new("due", "Due", "date"), new("status", "Status", "text"),
        new("open", "Open", "bool"),
    ];

    public (string Area, string Action) Permission => (Areas.Refrigerant, Actions.View);

    public async Task<IReadOnlyList<JsonObject>> RowsAsync(IReadOnlySet<Guid>? sites, CancellationToken ct = default)
    {
        var rows = new List<JsonObject>();
        foreach (ProvisionalClockView c in await provisional.ListAsync(ct))
        {
            if (sites is not null && !sites.Contains(c.SiteId)) continue;
            rows.Add(new JsonObject
            {
                ["clock"] = c.ClockId.ToString("D"), ["subject"] = c.SubjectId?.ToString("D"), ["started_on"] = c.StartedOn?.ToString("yyyy-MM-dd"),
                ["due"] = c.DueLocalDate?.ToString("yyyy-MM-dd"), ["status"] = c.DeadlineStatus, ["open"] = true,
            });
        }

        return rows;
    }
}
