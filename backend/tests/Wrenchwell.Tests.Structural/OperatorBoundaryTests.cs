using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Data;
using Wrenchwell.Modules.Platform;
using Wrenchwell.Modules.Platform.Contracts;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// PLT-43 (operator isolation is a security boundary, PDM Decision 2): operator code uses only the platform context
/// (ww_operator). No operator service, operator endpoint or operator authentication file names the tenant data context,
/// no operator service constructor takes it, no operator route handler takes it, and every /api/v1/operator route is
/// operator-realm only. Each checker has a control that proves it can fail.
/// </summary>
public sealed partial class OperatorBoundaryTests
{
    [GeneratedRegex(@"\bAppDbContext\b")]
    private static partial Regex TenantContextToken();

    /// <summary>Lines naming the tenant data context, ignoring // and /// comment text.</summary>
    public static List<string> SourceViolations(string file, string source) =>
        source.Split('\n').Select((line, i) => (Line: line, No: i + 1))
            .Where(l => TenantContextToken().IsMatch(l.Line.Split("//")[0]))
            .Select(l => $"{file}:{l.No}").ToList();

    private static IEnumerable<string> OperatorSourceFiles()
    {
        var src = Path.Combine(RepoPaths.Backend, "src");
        foreach (var dir in new[] { "Wrenchwell.Modules.Platform", "Wrenchwell.Modules.Platform.Contracts" })
        {
            foreach (var f in Directory.GetFiles(Path.Combine(src, dir), "*.cs", SearchOption.AllDirectories)
                         .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")))
            {
                yield return f;
            }
        }

        yield return Path.Combine(src, "Wrenchwell.Api", "Endpoints", "OperatorEndpoints.cs");
        yield return Path.Combine(src, "Wrenchwell.Api", "Infrastructure", "OperatorAuth.cs");
    }

    [Fact] // PLT-43 AC3/AC4: no operator source file names AppDbContext
    public void PLT43_GivenOperatorSources_WhenScanned_ThenNoneNamesTheTenantDataContext()
    {
        var files = OperatorSourceFiles().ToList();
        Assert.True(files.Count >= 8, $"expected the operator module and endpoint files, found {files.Count}");
        Assert.All(files, f => Assert.True(File.Exists(f), f));
        Assert.Empty(files.SelectMany(f => SourceViolations(Path.GetFileName(f), File.ReadAllText(f))));
    }

    [Fact] // control: the source checker flags a use and ignores a comment
    public void PLT43_GivenSourceUsingTenantContext_WhenChecking_ThenFlagged()
    {
        Assert.Single(SourceViolations("probe.cs", "public sealed class X(AppDbContext db) { }"));
        Assert.Empty(SourceViolations("probe.cs", "// the tenant AppDbContext is never used here\npublic sealed class X(PlatformDbContext db) { }"));
    }

    [Fact] // Run 6 K326 (PLT-32-AC3, A8): the sandbox files are operator code: SandboxService and the sandbox contracts are scanned, take only the platform context and name no tenant data context
    public void PLT32_GivenSandboxFiles_WhenScanned_ThenOperatorBoundaryHolds()
    {
        var src = Path.Combine(RepoPaths.Backend, "src");
        var files = new[] { Path.Combine(src, "Wrenchwell.Modules.Platform", "SandboxService.cs"), Path.Combine(src, "Wrenchwell.Modules.Platform.Contracts", "SandboxContracts.cs") };
        var scanned = OperatorSourceFiles().ToList();
        Assert.All(files, f => Assert.Contains(f, scanned));
        Assert.Empty(files.SelectMany(f => SourceViolations(Path.GetFileName(f), File.ReadAllText(f))));
        Assert.Contains(typeof(SandboxService).GetConstructors().Single().GetParameters(), p => p.ParameterType == typeof(PlatformDbContext));
        Assert.Empty(ConstructorViolations([typeof(SandboxService)]));

        // control: a sandbox service written against the tenant data context is flagged
        Assert.Single(SourceViolations("SandboxService.cs", "public sealed class SandboxService(AppDbContext db, ITenantSideEffects tenant) { }"));
    }

    public static List<string> ConstructorViolations(IEnumerable<Type> types) =>
        types.SelectMany(t => t.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
                .SelectMany(c => c.GetParameters()).Where(p => p.ParameterType == typeof(AppDbContext)).Select(p => $"{t.FullName}({p.Name})"))
            .ToList();

    [Fact] // PLT-43: no type in the operator module takes the tenant data context; the services take PlatformDbContext
    public void PLT43_GivenOperatorModule_WhenReadingConstructors_ThenOnlyThePlatformContext()
    {
        var types = typeof(TenantRegistryService).Assembly.GetTypes();
        Assert.Empty(ConstructorViolations(types));
        foreach (var service in new[] { typeof(TenantRegistryService), typeof(OperatorAuthService), typeof(OperatorAccountService), typeof(TemplateService), typeof(OpsRegisterService) })
        {
            Assert.Contains(service.GetConstructors().Single().GetParameters(), p => p.ParameterType == typeof(PlatformDbContext));
        }

        // control: a type taking AppDbContext is flagged
        Assert.Single(ConstructorViolations([typeof(Wrenchwell.Modules.Identity.SignInService)]));
    }

    [Fact] // PLT-43: every /api/v1/operator route is operator realm; no handler takes AppDbContext; no staff route carries an operator marker
    public async Task PLT43_GivenTheApiHost_WhenEnumeratingOperatorRoutes_ThenOperatorRealmOnlyAndNoTenantContext()
    {
        var run = Environment.GetEnvironmentVariable("WW_Db__Name") ?? throw new InvalidOperationException("WW_Db__Name is not set. Source the run's env.sh first.");
        if (!run.EndsWith("_test", StringComparison.Ordinal)) Environment.SetEnvironmentVariable("WW_Db__Name", run.Trim() + "_test");
        await using var factory = new WebApplicationFactory<Program>();
        var endpoints = factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().ToList();
        var operatorRoutes = endpoints.Where(e => e.RoutePattern.RawText!.StartsWith("/api/v1/operator", StringComparison.Ordinal)).ToList();
        Assert.True(operatorRoutes.Count >= 35, $"expected the operator console API, found {operatorRoutes.Count} routes");

        foreach (var e in operatorRoutes)
        {
            var isOperator = e.Metadata.GetMetadata<RequireOperatorAttribute>() is not null;
            var isPublic = e.Metadata.GetMetadata<OperatorPublicAttribute>() is not null;
            Assert.True(isOperator ^ isPublic, $"{e.RoutePattern.RawText} must be exactly one of operator / operator-public");
            Assert.Null(e.Metadata.GetMetadata<Wrenchwell.Modules.Access.Contracts.RequirePermissionAttribute>());
            Assert.Null(e.Metadata.GetMetadata<Wrenchwell.Modules.Access.Contracts.RequireSignedInAttribute>());
            Assert.Null(e.Metadata.GetMetadata<Wrenchwell.Api.Infrastructure.PublicEndpointAttribute>());
            var method = e.Metadata.GetMetadata<MethodInfo>();
            Assert.NotNull(method);
            Assert.DoesNotContain(method!.GetParameters(), p => p.ParameterType == typeof(AppDbContext));
        }

        var operatorPublic = operatorRoutes.Where(e => e.Metadata.GetMetadata<OperatorPublicAttribute>() is not null).Select(e => e.RoutePattern.RawText!).Order(StringComparer.Ordinal).ToList();
        Assert.Equal(
        [
            "/api/v1/operator/auth/mfa/enrol/confirm",
            "/api/v1/operator/auth/mfa/enrol/start",
            "/api/v1/operator/auth/mfa/verify",
            "/api/v1/operator/auth/setup", // Run 2 C-16: the setup token in the POST body
            "/api/v1/operator/auth/setup/{token}",
            "/api/v1/operator/auth/sign-in",
        ], operatorPublic);

        var misplaced = endpoints.Where(e => !e.RoutePattern.RawText!.StartsWith("/api/v1/operator", StringComparison.Ordinal)
            && (e.Metadata.GetMetadata<RequireOperatorAttribute>() is not null || e.Metadata.GetMetadata<OperatorPublicAttribute>() is not null)).ToList();
        Assert.Empty(misplaced);
    }
}
