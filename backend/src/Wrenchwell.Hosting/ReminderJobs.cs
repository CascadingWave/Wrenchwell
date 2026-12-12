using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Wrenchwell.Modules.Scheduling.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Hosting;

/// <summary>
/// Run 4 R3 reminders (PMS-22, PLN-10, CO-4; Inspections spec 7.5) on the WorkOrderClockJobs pattern: per organization, in its tenant scope
/// as the system job; the claim in reminder_log makes a repeat run, a restart or a second worker send nothing twice. A failure is logged with
/// the organization id and the error type only (never an address or a transport reply, CSE-17). Mail leaves only through INotifier's outbox.
/// Run 4 R6b (K124): the same run then sends the planning digests (schedule_digest_planner / schedule_digest_technician, IPlanningService).
/// </summary>
public sealed class ReminderJobs(IUnitOfWork uow, ILogger<ReminderJobs> log)
{
    public const string Kind = "pm_reminders";

    public static async Task<ReminderRunResult?> RunInScopeAsync(IServiceScopeFactory scopes, Guid org, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ReminderJobs>().RunForOrganizationAsync(org, ct);
    }

    public async Task<ReminderRunResult?> RunForOrganizationAsync(Guid org, CancellationToken ct)
    {
        ReminderRunResult? result;
        try
        {
            result = await uow.RunAsync(org, async sp =>
            {
                AsSystem(sp);
                var r = await sp.GetRequiredService<IReminderService>().RunAsync(ct);
                await sp.GetRequiredService<IPlanningService>().RunDigestsAsync(ct); // Run 4 R6b (K124): the planning digests of the one reminder service
                return r;
            }, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogError("Reminder job failed for organization {OrgId} ({ErrorType})", org, ex.GetType().Name);
            result = null;
        }

        // Gate 4 CSE-R5-19: each Run 5 source runs in its OWN unit of work with its own catch, so one failing source never rolls back the PM,
        // inspection and deadline-clock reminders above (or the other source); its claims commit or roll back on their own
        await SourceAsync(org, "vendor_insurance", sp => sp.GetRequiredService<Wrenchwell.Modules.Purchasing.InsuranceReminders>().RunAsync(ct), ct); // Run 5 R3 (INV-22, D14)
        await SourceAsync(org, "inventory", sp => sp.GetRequiredService<Wrenchwell.Modules.Inventory.InventoryReminders>().RunAsync(ct), ct); // Run 5 R4 (K236): lots, calibrations
        await SourceAsync(org, "pack_follow_up", sp => sp.GetRequiredService<Wrenchwell.Modules.Retention.PackFollowUpReminders>().RunAsync(ct), ct); // Run 12 R6 (SAF-07 AC3)
        await SourceAsync(org, "pack_pm_due", sp => sp.GetRequiredService<Wrenchwell.Modules.Retention.PackPmDueNotices>().RunAsync(ct), ct); // Run 13 R5 (FLT-59-AC7)
        return result;
    }

    private async Task SourceAsync(Guid org, string source, Func<IServiceProvider, Task<int>> run, CancellationToken ct)
    {
        try
        {
            await uow.RunAsync(org, async sp =>
            {
                AsSystem(sp);
                return await run(sp);
            }, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogError("Reminder source {Source} failed for organization {OrgId} ({ErrorType})", source, org, ex.GetType().Name);
        }
    }

    private static void AsSystem(IServiceProvider sp)
    {
        var actor = sp.GetRequiredService<ActorContext>();
        actor.ActorId = SystemActor.Id;
        actor.ActorKind = ActorKind.SystemJob;
        actor.ActorName = $"{SystemActor.Name} ({Kind})";
        actor.Source = "job";
    }
}
