using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Modules.Reporting;
using Wrenchwell.Modules.Reporting.Contracts;

namespace Wrenchwell.Hosting;

/// <summary>
/// Run 15 R4 (REC-57, spec Pack D R4 4.8): the seven regulated_records report row sources (R3's pack_signatures is registered in
/// ReportingRegistration). Each is served by its source code, named in the pack's report_definitions.
/// </summary>
public static class RegulatedRecordsRegistration
{
    public static IServiceCollection AddWrenchwellRegulatedRecordsReports(this IServiceCollection services)
    {
        services.AddScoped<PackAwaitingSignatureRows>();
        services.AddScoped<IPackRowSource>(sp => sp.GetRequiredService<PackAwaitingSignatureRows>()); // pack_awaiting_signature
        services.AddScoped<PackSignersRows>();
        services.AddScoped<IPackRowSource>(sp => sp.GetRequiredService<PackSignersRows>()); // pack_signers
        services.AddScoped<PackFailedSigningsRows>();
        services.AddScoped<IPackRowSource>(sp => sp.GetRequiredService<PackFailedSigningsRows>()); // pack_failed_signings
        services.AddScoped<PackCredentialEventsRows>();
        services.AddScoped<IPackRowSource>(sp => sp.GetRequiredService<PackCredentialEventsRows>()); // pack_credential_events
        services.AddScoped<PackAccessReviewsRows>();
        services.AddScoped<IPackRowSource>(sp => sp.GetRequiredService<PackAccessReviewsRows>()); // pack_access_reviews
        services.AddScoped<PackVerificationRunsRows>();
        services.AddScoped<IPackRowSource>(sp => sp.GetRequiredService<PackVerificationRunsRows>()); // pack_verification_runs
        services.AddScoped<PackInspectionCopiesRows>();
        services.AddScoped<IPackRowSource>(sp => sp.GetRequiredService<PackInspectionCopiesRows>()); // pack_inspection_copies
        return services;
    }
}
