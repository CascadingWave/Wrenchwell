using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Imports.Contracts;
using Wrenchwell.SharedKernel;
using K = Wrenchwell.Modules.Imports.Contracts.OnboardingStepKinds;
using V = Wrenchwell.Data.Entities.Run6ReportingValues;

namespace Wrenchwell.Modules.Imports;

/// <summary>
/// The onboarding sequence (PLT-54, D20 revised by A10, C-11; digest R4.8): ONE app.onboarding_progress row per organization
/// (uq_onboarding_progress_org: a second start is 409 onboarding_sequence_exists) over the existing import wizard. Seven steps:
/// locations, asset classes, assets (after both), people (a link to invitations: people are never imported, invitations stay manual),
/// parts, vendors, review and finish. An import step is committed when a batch of its template kind was committed through the existing
/// ImportService since the sequence started; any step but review can be skipped with a reason; completion is refused while a step is
/// open (409 onboarding_steps_open). Start and skips audit imports.onboarding.updated; completion imports.onboarding.done. The header
/// mapping is done in the browser only (A10, PARTIAL): no server mapping screen.
/// </summary>
public sealed class OnboardingService(AppDbContext db, ActorContext actor, IAuditWriter audit, IClock clock, ImportService imports)
{
    private const string EntityType = "onboarding_progress";

    /// <summary>The seven steps in their order (positions 1 to 7; ImportOrder: locations and classes before assets).</summary>
    public static readonly IReadOnlyList<string> Steps = [K.Locations, K.AssetClasses, K.Assets, K.People, K.Parts, K.Vendors, K.Review];

    private static readonly IReadOnlyDictionary<string, string[]> Prerequisites = new Dictionary<string, string[]>
    {
        [K.Assets] = [K.Locations, K.AssetClasses],
    };

    private const string PeopleLink = "/admin/users";

    public async Task<OnboardingView> GetAsync(CancellationToken ct = default)
    {
        var p = await db.Set<OnboardingProgress>().AsNoTracking().SingleOrDefaultAsync(ct);
        return p is null ? new OnboardingView(null, [], null, clock.UtcNow) : await ViewAsync(p, ct);
    }

    public async Task<OnboardingView> StartAsync(OnboardingStartBody body, CancellationToken ct = default)
    {
        var orgId = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var kinds = (body.Kinds is { Count: > 0 } k ? k : V.OnboardingKinds).Select(x => x?.Trim() ?? string.Empty).Distinct(StringComparer.Ordinal).ToList();
        if (kinds.FirstOrDefault(x => !V.OnboardingKinds.Contains(x)) is { } bad)
        {
            throw new CodedException(422, OnboardingErrors.KindNotSupported, $"\"{bad}\" is not an onboarding kind. Choose from: {string.Join(", ", V.OnboardingKinds)}.");
        }

        if (await db.Set<OnboardingProgress>().AnyAsync(ct)) throw Exists();
        var p = new OnboardingProgress
        {
            OrgId = orgId, Id = Ids.New(), State = V.OnboardingDraft, ChosenKinds = [.. kinds], Skips = "{}", CurrentStep = 1, StartedBy = actor.ActorId,
        };
        db.Add(p);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { ConstraintName: V.OnboardingOrgUnique })
        {
            throw Exists();
        }

        await audit.WriteAsync(new AuditEntry(OnboardingEvents.Updated, EntityType, p.Id, null, new { change = "started", kinds }), ct);
        return await ViewAsync(p, ct);
    }

    public async Task<OnboardingView> SkipAsync(string stepId, OnboardingSkipBody body, CancellationToken ct = default)
    {
        var p = await db.Set<OnboardingProgress>().SingleOrDefaultAsync(ct) ?? throw new NotFoundException("Onboarding");
        var kind = Steps.FirstOrDefault(s => s == stepId) ?? throw new NotFoundException("Onboarding step");
        if (kind == K.Review) throw new CodedException(422, OnboardingErrors.StepNotSkippable, "The review step finishes the sequence; it cannot be skipped.");
        if (p.State != V.OnboardingDraft) throw new CodedException(409, OnboardingErrors.NotInProgress, "This onboarding is finished.");
        var reason = body.Reason?.Trim() ?? string.Empty;
        if (reason.Length is 0 or > 300) throw new ValidationException("reason", "Give a reason of 1 to 300 characters.");
        if (body.RowVersion is not { } rv || rv != p.RowVersion) throw new ConcurrencyException();
        var state = (await ViewAsync(p, ct)).Steps.Single(s => s.Kind == kind).State;
        if (state is "committed" or "skipped") throw new CodedException(409, OnboardingErrors.StepState, $"This step is already {state}.");

        var skips = JsonNode.Parse(p.Skips) as JsonObject ?? [];
        skips[kind] = new JsonObject { ["reason"] = reason, ["at"] = clock.UtcNow.ToString("O"), ["by"] = actor.ActorId.ToString() };
        p.Skips = skips.ToJsonString();
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(OnboardingEvents.Updated, EntityType, p.Id, new { step = kind, state }, new { change = "skipped", step = kind }, reason), ct);
        var view = await ViewAsync(p, ct);
        await MoveCurrentAsync(p, view, ct);
        return await ViewAsync(p, ct);
    }

    public async Task<OnboardingView> CompleteAsync(CancellationToken ct = default)
    {
        var p = await db.Set<OnboardingProgress>().SingleOrDefaultAsync(ct) ?? throw new NotFoundException("Onboarding");
        if (p.State != V.OnboardingDraft) throw new CodedException(409, OnboardingErrors.NotInProgress, "This onboarding is already finished.");
        var view = await ViewAsync(p, ct);
        var open = view.Steps.Where(s => s.Kind != K.Review && s.State is not ("committed" or "skipped")).Select(s => s.Kind).ToList();
        if (open.Count > 0) throw new CodedException(409, OnboardingErrors.StepsOpen, $"Finish or skip these steps first: {string.Join(", ", open)}.");
        p.State = V.OnboardingDoneState;
        p.CompletedAt = clock.UtcNow;
        p.CompletedBy = actor.ActorId;
        p.CurrentStep = (short)Steps.Count;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(OnboardingEvents.Done, EntityType, p.Id, new { state = V.OnboardingDraft },
            new { state = p.State, steps = view.Steps.Where(s => s.Kind != K.Review).Select(s => new { step = s.Kind, s.State }) }), ct);
        return await ViewAsync(p, ct);
    }

    private static CodedException Exists() => new(409, OnboardingErrors.SequenceExists, "This organization already has an onboarding sequence. Open it to continue.");

    private async Task MoveCurrentAsync(OnboardingProgress p, OnboardingView view, CancellationToken ct)
    {
        var next = view.Steps.FirstOrDefault(s => s.Kind != K.Review && s.State is not ("committed" or "skipped"))?.Position ?? Steps.Count;
        if (next == p.CurrentStep) return;
        p.CurrentStep = (short)next;
        await db.SaveChangesAsync(ct);
    }

    private async Task<OnboardingView> ViewAsync(OnboardingProgress p, CancellationToken ct)
    {
        var skips = new Dictionary<string, string?>(StringComparer.Ordinal);
        if (JsonNode.Parse(p.Skips) is JsonObject o)
        {
            foreach (var (kind, value) in o) skips[kind] = value?["reason"]?.GetValue<string>();
        }

        var templates = (await imports.TemplatesAsync(ct)).ToDictionary(t => t.Kind, StringComparer.Ordinal);
        var since = p.CreatedAt;
        var batches = await (from b in db.Set<ImportBatch>().AsNoTracking()
                             join t in db.Set<ImportTemplate>().AsNoTracking() on b.ImportTemplateId equals t.Id
                             where b.Status == ImportBatchStatuses.Committed && b.CreatedAt >= since && V.OnboardingKinds.Contains(t.TargetKind)
                             orderby b.CommittedAt descending
                             select new { t.TargetKind, b.Id, b.RowsTotal, b.RowsAccepted, b.RowsError }).ToListAsync(ct);
        var latest = batches.GroupBy(b => b.TargetKind).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

        var states = new Dictionary<string, string>(StringComparer.Ordinal);
        var steps = new List<OnboardingStepView>();
        for (var i = 0; i < Steps.Count; i++)
        {
            var kind = Steps[i];
            var skipped = skips.TryGetValue(kind, out var reason);
            string state;
            List<string> blockedBy = [];
            if (kind == K.Review)
            {
                state = p.State == V.OnboardingDoneState ? "done" : states.Values.All(s => s is "committed" or "skipped") ? "ready" : "blocked";
            }
            else if (V.OnboardingKinds.Contains(kind) && !p.ChosenKinds.Contains(kind))
            {
                state = "skipped";
                reason = "Not chosen for this onboarding.";
            }
            else if (skipped) state = "skipped";
            else if (latest.ContainsKey(kind)) state = "committed";
            else
            {
                blockedBy = [.. Prerequisites.GetValueOrDefault(kind, []).Where(k => states.GetValueOrDefault(k) is not ("committed" or "skipped"))];
                state = blockedBy.Count > 0 ? "blocked" : "ready";
            }

            if (kind != K.Review) states[kind] = state;
            var batch = latest.GetValueOrDefault(kind);
            var needs = templates.TryGetValue(kind, out var t) && !t.CanImport ? new OnboardingNeeds($"{t.PermissionArea}.{t.PermissionAction}") : null;
            steps.Add(new OnboardingStepView(kind, kind, i + 1, state, kind == K.People ? null : batch?.Id, batch?.RowsTotal, batch?.RowsAccepted, batch?.RowsError,
                state == "skipped" ? reason : null, needs, blockedBy, kind == K.People ? PeopleLink : null, p.RowVersion));
        }

        return new OnboardingView(new OnboardingSequenceView(p.Id, p.State, p.CurrentStep, p.CreatedAt, p.CompletedAt, p.RowVersion), steps, p.RowVersion, clock.UtcNow);
    }
}
