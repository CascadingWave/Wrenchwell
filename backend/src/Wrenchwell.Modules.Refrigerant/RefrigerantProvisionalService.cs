using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Refrigerant.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Refrigerant;

/// <summary>
/// Run 14 R1 (REF-03, RR14; spec R1 3.3, 4.2): the refrigerant view of provisional clocks: the daily admin list at the caller's refrigerant.view
/// sites where the pack is on, and the person's decision (refrigerant.approve at the clock's site). A clock outside the sites, of another
/// organization or at a site where the pack is off answers the unknown-id 404. The start is the Work port (called by R4's exceedance flow).
/// </summary>
public sealed class RefrigerantProvisionalService(IProvisionalClockPort port, RefrigerantAccess access, ApplianceReads appliances)
{
    public const string EntityName = "Provisional clock";

    public async Task<IReadOnlyList<ProvisionalClockView>> ListAsync(CancellationToken ct = default)
    {
        var sites = await access.SitesAsync(Actions.View, ct);
        await access.EnsurePackOnSomewhereAsync(sites, ct);
        // R1-nit: the pack-on filter is applied before the port's page (Take 500), so pack-off sites never crowd out pack-on clocks
        return await port.ListOpenAsync(await access.ActiveSitesAsync(sites, ct), ct);
    }

    public const string AdvisoryNotLikelyCovered = "advisory_not_likely_covered";

    /// <summary>
    /// Run 14 R1 (REF-03-AC2, spec R1 4.3; F1359, F1385): the refrigerant start of a provisional clock, the one caller of the Work port. The port is
    /// pack-neutral, so the advisory check is here: an appliance whose advisory on the start date names no likely rule set (likely not covered or
    /// not enough data) is refused 422 advisory_not_likely_covered and nothing opens; otherwise the port starts the clock for the likely set.
    /// R4's exceedance flow calls this, never the port directly.
    /// </summary>
    public async Task<ProvisionalClockStart> StartAsync(Guid applianceId, DateOnly on, string source, CancellationToken ct = default)
    {
        var a = await appliances.FindAsync(applianceId, ct) ?? throw new NotFoundException("Appliance");
        var adv = await appliances.AdvisoryCoreAsync(await appliances.ValuesAsync(a.Id, on, ct), on, ct);
        if (adv.LikelyRuleSet is not { } likely)
            throw new CodedException(422, AdvisoryNotLikelyCovered, "The applicability advisory does not show this appliance as likely covered, so no provisional clock starts.");
        return await port.StartAsync(new ProvisionalClockStartRequest(a.Id, on, likely, source), ct);
    }

    /// <summary>The daily list with the appliance, the age and the advisory verdict now (spec R1 4.2; F1366).</summary>
    public async Task<IReadOnlyList<ProvisionalClockRow>> RowsAsync(CancellationToken ct = default)
    {
        var rows = new List<ProvisionalClockRow>();
        foreach (var c in await ListAsync(ct))
        {
            var a = c.SubjectKind == "asset" && c.SubjectId is { } id ? await appliances.FindAsync(id, ct) : null;
            int? age = null;
            string? text = null, likely = null;
            if (a is not null)
            {
                var today = appliances.LocalToday(a.SiteTimeZone);
                if (c.StartedOn is { } s) age = today.DayNumber - s.DayNumber;
                var adv = await appliances.AdvisoryCoreAsync(await appliances.ValuesAsync(a.Id, today, ct), today, ct);
                text = ApplianceReads.AdvisoryText(adv.TextCode);
                likely = adv.LikelyRuleSet;
            }

            rows.Add(new ProvisionalClockRow(c.ClockId, c.ReviewTaskId, c.SiteId, c.SubjectKind, c.SubjectId, a?.Id, a?.Tag, a?.Name, c.State, c.TemplateCode, c.StartedOn, c.DueLocalDate, c.DeadlineStatus, age,
                text, likely));
        }

        return rows;
    }

    public async Task<ProvisionalClockView> DecideAsync(Guid clockId, ProvisionalDecisionRequest req, CancellationToken ct = default)
    {
        await access.EnsurePersonAsync("POST /refrigerant/provisional-clocks/{id}/decision", "work_order_clock", clockId, ct);
        var c = await port.GetAsync(clockId, ct) ?? throw new NotFoundException(EntityName);
        await access.EnsureVisibleAsync(c.SiteId, EntityName, ct);
        await access.EnsureVerbAsync(Actions.Approve, c.SiteId, ct);
        return await port.DecideAsync(clockId, req, ct);
    }
}
