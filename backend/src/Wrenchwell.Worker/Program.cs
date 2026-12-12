using Wrenchwell.Data;
using Wrenchwell.Hosting;

// Worker host (port 5401). Background jobs iterate organizations explicitly, one unit of work per organization
// (PDM Decision 2 "Workers"): queued jobs and the nightly records set (seal, verify, retention eligibility).
var builder = WebApplication.CreateBuilder(args);
builder.Configuration.AddEnvironmentVariables("WW_");
var problems = builder.Services.AddWrenchwell(builder.Configuration, "wrenchwell-worker");
if (problems.Count > 0)
{
    Console.Error.WriteLine("Wrenchwell Worker cannot start; missing or invalid settings: " + string.Join(", ", problems));
    return 2;
}

builder.Services.AddHostedService<JobLoop>();
var app = builder.Build();
app.MapGet("/healthz", async (AppDbContext db, CancellationToken ct) =>
{
    try
    {
        using var _ = db.UnscopedRegistryRead();
        await Microsoft.EntityFrameworkCore.RelationalDatabaseFacadeExtensions.ExecuteSqlRawAsync(db.Database, "SELECT 1", ct);
        return Results.Ok(new { status = "healthy" });
    }
    catch (Exception)
    {
        return Results.Json(new { status = "unhealthy" }, statusCode: 503);
    }
});
Wrenchwell.Hosting.RuntimeCheck.LogAtStartup(app.Logger); // Run 7 fix round 3 FR-R7-5: warn only, never blocks start
app.Run();
return 0;

/// <summary>Runs one job cycle every Jobs:IntervalSeconds (an operational setting, not a rule value).</summary>
internal sealed class JobLoop(IServiceScopeFactory scopes, IConfiguration cfg, ILogger<JobLoop> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = TimeSpan.FromSeconds(cfg.GetValue("Jobs:IntervalSeconds", 30));
        // Run 2 F16 (M028 custody): once per start, existing organizations receive baseline grants and lists added by a release
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            await TenantBaselineUpgrades.RunAsync(scope.ServiceProvider, stoppingToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogError(ex, "Baseline upgrade failed");
        }

        // Run 4 R3 (PM spec 7.2 item 1): one forced PM sweep per organization at worker start (catch-up after downtime)
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            foreach (var org in await scope.ServiceProvider.GetRequiredService<OrganizationJobs>().ActiveOrganizationsAsync(stoppingToken))
            {
                await PmGenerationJobs.RunInScopeAsync(scopes, org, stoppingToken, force: true);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogError("Start-up PM sweep failed ({ErrorType})", ex.GetType().Name);
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<OrganizationJobs>().RunCycleAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.LogError(ex, "Job cycle failed");
            }

            await Task.Delay(interval, stoppingToken);
        }
    }
}
