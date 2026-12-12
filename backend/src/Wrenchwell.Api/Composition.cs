using Microsoft.EntityFrameworkCore;
using Wrenchwell.Api.Infrastructure;
using Wrenchwell.Data;
using Wrenchwell.Hosting;

namespace Wrenchwell.Api;

public static class Composition
{
    public static List<string> AddWrenchwellCore(this WebApplicationBuilder builder, string applicationName)
    {
        var problems = builder.Services.AddWrenchwell(builder.Configuration, applicationName);
        if (problems.Count > 0) return problems;
        builder.Services.AddScoped<Endpoints.AppData>();
        builder.Services.Configure<WebOptions>(builder.Configuration.GetSection(WebOptions.Section));
        builder.Services.AddAuthentication(SessionAuthenticationHandler.SchemeName)
            .AddScheme<Microsoft.AspNetCore.Authentication.AuthenticationSchemeOptions, SessionAuthenticationHandler>(SessionAuthenticationHandler.SchemeName, null);
        builder.AddOperatorConsole();
        builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase);
        builder.Services.AddWrenchwellRequestLimits(); // R6d PLT-49 AC1: global per-organization and per-client request limit
        // R6d (R6b observation 1): the framework's request lines print the raw path, which can carry an invitation or reset
        // token; RequestLogMiddleware logs the route template instead. Routing and Kestrel debug lines print the path too.
        builder.Logging.AddFilter("Microsoft.AspNetCore.Hosting.Diagnostics", LogLevel.Warning);
        builder.Logging.AddFilter("Microsoft.AspNetCore.Routing", LogLevel.Information);
        builder.Logging.AddFilter("Microsoft.AspNetCore.Server.Kestrel", LogLevel.Information);
        builder.Logging.AddFilter("Microsoft.AspNetCore.HttpLogging", LogLevel.None);
        return problems;
    }
}

public static class Health
{
    /// <summary>Liveness plus database reachability; no tenant data is read.</summary>
    public static async Task<IResult> CheckAsync(AppDbContext db, CancellationToken ct)
    {
        try
        {
            using var _ = db.UnscopedRegistryRead();
            await db.Database.ExecuteSqlRawAsync("SELECT 1", ct);
            return Results.Ok(new { status = "healthy", version = typeof(Health).Assembly.GetName().Version?.ToString() });
        }
        catch (Exception)
        {
            return Results.Json(new { status = "unhealthy" }, statusCode: 503);
        }
    }
}
