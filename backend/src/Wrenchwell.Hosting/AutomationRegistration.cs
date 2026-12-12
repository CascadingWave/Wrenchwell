using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Modules.Automation;
using Wrenchwell.Modules.Automation.Contracts;

namespace Wrenchwell.Hosting;

/// <summary>Run 4 R7 registrations: the Automation module (rules, engine, run log, kill switch; K131) and its job (the per-organization loop).</summary>
public static class AutomationRegistration
{
    public static IServiceCollection AddWrenchwellAutomation(this IServiceCollection services)
    {
        services.AddScoped<AutomationAccess>();
        services.AddScoped<AutomationEvaluator>();
        services.AddScoped<AutomationActionExecutor>();
        services.AddScoped<AutomationEngine>();
        services.AddScoped<IAutomationEngine>(sp => sp.GetRequiredService<AutomationEngine>());
        services.AddScoped<AutomationService>();
        services.AddScoped<IAutomationService>(sp => sp.GetRequiredService<AutomationService>());
        services.AddScoped<AutomationJobs>();
        return services;
    }
}
