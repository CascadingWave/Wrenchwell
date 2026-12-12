namespace Wrenchwell.Modules.Platform.Contracts;

/// <summary>
/// Run 7 CO-R7-1 (F8): the lifecycle event kinds of platform.tenant_lifecycle_event written by more than one service. The registry
/// offboarding (TenantRegistryService) and the sandbox reset (SandboxService) both write and read offboard_started; one constant, so the
/// two can never drift (structural test CO_R7_1_AC7: the literal appears in no other source file).
/// </summary>
public static class TenantLifecycleKinds
{
    public const string OffboardStarted = "offboard_started";
}
