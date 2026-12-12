using Wrenchwell.Data;
using Wrenchwell.Modules.Healthcare.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Healthcare;

/// <summary>
/// Run 13b R3 (HR21, HCF-46-AC1): a safety-flagged request in the pack's life-safety concern category also tells the holders at the site of
/// the roles the licensee names (hcf.life_safety_request.notify_roles); nobody when the setting is unset (the built path is kept).
/// </summary>
public sealed class HealthcareSafetyAlertRecipients(AppDbContext db, HealthcarePackIdentity pack, IClock clock,
    Wrenchwell.Modules.Access.Contracts.IAccessEvaluator evaluator) : ISafetyAlertRecipients
{
    public async Task<IReadOnlyList<Guid>> RecipientsAsync(Guid siteId, Guid? categoryId, string? categoryPackItemCode, CancellationToken ct = default) =>
        categoryPackItemCode == HcfCodes.LifeSafetyConcern
            ? await NamedRoleRecipients.HoldersAsync(db, pack.PackCode, siteId, HcfCodes.LifeSafetyRequestRoles, clock.UtcNow, ct, evaluator,
                Wrenchwell.Modules.Access.Contracts.Areas.Requests) // the alert is about a request: holders who may view requests at the site
            : [];
}
