namespace Wrenchwell.Modules.Identity.Contracts;

/// <summary>
/// Told when a user is deactivated, in the same tenant transaction as the deactivation (Run 3 R2a: an intake link whose
/// reviewers fall below the minimum is disabled by the system, Functional Spec Requests v1 section 5.2). A listener that
/// throws rolls the deactivation back.
/// </summary>
public interface IUserDeactivationListener
{
    Task UserDeactivatedAsync(Guid userId, CancellationToken ct = default);
}
