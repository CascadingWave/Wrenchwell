using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Modules.Identity;
using Wrenchwell.Modules.Retention;

namespace Wrenchwell.Hosting;

/// <summary>
/// Run 15 R4 (REC-47 to REC-52; spec Pack D R4 4.1 to 4.6): the training warning at the grant of a signing permission, the policy
/// acknowledgment service and its signing gate, and the signed pack addendum. The report row sources (REC-57) are in RegulatedRecordsRegistration.
/// </summary>
public static class Run15R4Registration
{
    public static IServiceCollection AddWrenchwellRun15R4(this IServiceCollection services)
    {
        services.AddScoped<SigningGrantTrainingCheck>();
        services.AddScoped<PolicyAcknowledgmentService>();
        services.AddScoped<Wrenchwell.Modules.Retention.Contracts.IPolicyAckGate, PolicyAckGate>();
        services.AddScoped<PackAddendumSigning>();
        return services;
    }
}
