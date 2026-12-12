using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Imports;

/// <summary>First-steps states (Functional Spec Onboarding 5.2).</summary>
public static class FirstStepStates
{
    public const string Done = "done";
    public const string Todo = "todo";
    public const string Blocked = "blocked";
}

/// <summary>One first step: its state, the count of the organization's own records behind it, the screen it links to (none when blocked) and the verb it needs.</summary>
public sealed record FirstStepView(string Id, string State, long Count, string? Link, string? Needs);

public sealed record FirstStepsView(DateTimeOffset AsOf, IReadOnlyList<FirstStepView> Steps);

/// <summary>
/// Run 7 R3 ONB-R7-4 (RB-14, BR-20, BR-21): the administrator's first-steps checklist on Home, computed from LIVE facts on every read and
/// never stored (no dismissal row; the card hides itself when every step is done). Only a person holding imports.administer on ALL sites
/// gets it (others 403: organization-wide counts would leak other sites). Counts are of the caller's own organization (tenant scope), as
/// numbers only: no names, emails or ids. Nine steps in order: site, classes, locations (below a site), assets, labels (asset label print
/// records plus location label print events), people (invited or active users besides the first administrator), schedules (active PM
/// schedules), mail (the organization's mail server set) and import_sequence (the Run 6 onboarding sequence done). A step not done whose
/// verb the caller lacks is blocked, names the verb and carries no link. A read writes nothing (no audit row).
/// </summary>
public sealed class FirstStepsService(AppDbContext db, IActorContext actor, IAccessEvaluator access, IClock clock)
{
    private sealed record Step(string Id, string Area, string Action, string Link);

    /// <summary>The steps, their verbs and their screens (the frontend routes).</summary>
    private static readonly Step[] Steps =
    [
        new("site", Areas.Sites, Actions.Create, "/admin/sites"),
        new("classes", Areas.AssetClasses, Actions.Create, "/assets/classes"),
        new("locations", Areas.Locations, Actions.Create, "/locations"),
        new("assets", Areas.Assets, Actions.Create, "/assets"),
        new("labels", Areas.Labels, Actions.Create, "/assets/labels"),
        new("people", Areas.Users, Actions.Create, "/admin/users"),
        new("schedules", Areas.Scheduling, Actions.Create, "/scheduling/pm"),
        new("mail", Areas.Organization, Actions.Edit, "/admin/settings"),
        new("import_sequence", Areas.Imports, Actions.Create, "/imports-exports/onboarding"),
    ];

    public async Task<FirstStepsView> GetAsync(CancellationToken ct = default)
    {
        EffectiveAccess? granted = null;
        if (ActorKinds.IsEvaluated(actor.ActorKind))
        {
            granted = await access.ForUserAsync(actor.ActorId, null, ct);
            // fix round 3 ruling RS (CSE-FR3-5): an all-sites requirement, own grants only (EffectiveAccess.OwnSitesFor), as AllSitesFilter
            if (granted.OwnSitesFor($"{Areas.Imports}.{Actions.Administer}") is not { AllSites: true })
                throw new ForbiddenException("The first steps are shown to an administrator of imports on all sites.");
        }

        var counts = await CountsAsync(ct);
        var steps = Steps.Select(s =>
        {
            var count = counts[s.Id];
            if (count > 0) return new FirstStepView(s.Id, FirstStepStates.Done, count, s.Link, null);
            if (granted is not null && !granted.Has(s.Area, s.Action))
                return new FirstStepView(s.Id, FirstStepStates.Blocked, count, null, $"Needs {s.Area.Replace('_', ' ')} {s.Action}");
            return new FirstStepView(s.Id, FirstStepStates.Todo, count, s.Link, null);
        }).ToList();
        return new FirstStepsView(clock.UtcNow, steps);
    }

    /// <summary>One count query per step, read-only (AsNoTracking), in the caller's organization only (RLS plus the tenant filter).</summary>
    private async Task<Dictionary<string, long>> CountsAsync(CancellationToken ct)
    {
        var users = await db.Set<AppUser>().AsNoTracking().LongCountAsync(u => u.Status == "invited" || u.Status == "active", ct);
        var labelRecords = await db.Set<LabelPrintRecord>().AsNoTracking().LongCountAsync(ct);
        var locationPrints = await db.Set<AuditEvent>().AsNoTracking().LongCountAsync(e => e.Action == Run7OnboardingValues.LocationLabelPrinted, ct);
        var sequenceDone = await db.Set<OnboardingProgress>().AsNoTracking().AnyAsync(p => p.State == Run6ReportingValues.OnboardingDoneState, ct);
        return new Dictionary<string, long>(StringComparer.Ordinal)
        {
            ["site"] = await db.Set<LocationNode>().AsNoTracking().LongCountAsync(n => n.IsRoot, ct),
            ["classes"] = await db.Set<AssetClass>().AsNoTracking().LongCountAsync(c => c.Status == "active", ct),
            ["locations"] = await db.Set<LocationNode>().AsNoTracking().LongCountAsync(n => !n.IsRoot, ct),
            ["assets"] = await db.Set<Asset>().AsNoTracking().LongCountAsync(ct),
            ["labels"] = labelRecords + locationPrints,
            ["people"] = Math.Max(0, users - 1), // besides the first administrator
            ["schedules"] = await db.Set<PmSchedule>().AsNoTracking().LongCountAsync(p => p.State == "active", ct),
            ["mail"] = await db.Set<TenantConfiguration>().AsNoTracking().AnyAsync(c => c.MailHost != null, ct) ? 1 : 0,
            ["import_sequence"] = sequenceDone ? 1 : 0,
        };
    }
}
