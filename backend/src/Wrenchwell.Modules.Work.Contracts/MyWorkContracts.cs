namespace Wrenchwell.Modules.Work.Contracts;

// ---------- the technician's My work list (Run 3 R4b: WOM-16, MOB-26; WorkOrders spec 9.1 scr-wom-my-work; contract F66) ----------

/// <summary>The tabs of GET /work/my (D11).</summary>
public static class MyWorkTabs
{
    public const string Assigned = "assigned";
    public const string Unassigned = "unassigned";
    public const string Recent = "recent";

    public static readonly string[] All = [Assigned, Unassigned, Recent];
}

/// <summary>
/// One large row of My work: what the technician needs to pick the next job (number, title, status, priority, the first asset,
/// the location, due and safety flag). No cost, rate or total field exists on it (WOM-16-AC3, MOB-26-AC2: omitted, not hidden).
/// </summary>
public sealed record MyWorkItem(Guid Id, string Number, string Title, string Status, string StatusLabel, Guid PriorityId, string PriorityLabel, bool Emergency,
    Guid SiteId, string SiteName, string LocationName, string? AssetName, DateOnly? DueDate, DateTimeOffset? ScheduledStart, bool SafetyFlag, DateTimeOffset? CompletedAt,
    int RowVersion);

public sealed record MyWorkPage(string Tab, IReadOnlyList<MyWorkItem> Items, int Total);
