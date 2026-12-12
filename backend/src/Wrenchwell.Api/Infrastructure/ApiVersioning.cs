using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Identity;
using Wrenchwell.Modules.Platform.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Api.Infrastructure;

/// <summary>
/// Run 6 R4a PLT-29 (D16, D25; docs/api/versioning.md): the one API version (v1), the reserved prefixes and the deprecation life cycle.
/// </summary>
public static class ApiVersions
{
    public const string Current = "v1";
    public const string Supported = "v1";
    public const string VersionHeader = "X-Api-Version";
    public const string SupportedHeader = "X-Api-Supported-Versions";
    public const string VersionNotAvailable = "version_not_available";
    public const string EndpointSunset = "endpoint_sunset";

    /// <summary>The written policy (relative reference; the policy is shipped as docs/api/versioning.md and summarised on scr-api-docs).</summary>
    public const string PolicyLink = "<docs/api/versioning.md>; rel=\"deprecation\"; type=\"text/markdown\"";

    /// <summary>Minimum notice between Deprecation and Sunset (orchestrator default, versioning.md section 3).</summary>
    public const int MinimumNoticeDays = 180;
}

/// <summary>
/// PLT-29 section 1: every /api/v1 answer (success, refusal or error) carries <c>X-Api-Version: v1</c>; any other /api/vN prefix (v2 is
/// reserved) answers 404 <c>version_not_available</c> with <c>X-Api-Supported-Versions: v1</c> before authentication runs.
/// </summary>
public sealed partial class ApiVersionMiddleware(RequestDelegate next)
{
    [GeneratedRegex(@"^/api/v\d+(/|$)", RegexOptions.CultureInvariant)]
    private static partial Regex VersionPrefix();

    public async Task InvokeAsync(HttpContext ctx)
    {
        var path = ctx.Request.Path;
        if (path.StartsWithSegments("/api/" + ApiVersions.Current))
        {
            ctx.Response.OnStarting(() =>
            {
                ctx.Response.Headers[ApiVersions.VersionHeader] = ApiVersions.Current;
                return Task.CompletedTask;
            });
        }
        else if (path.HasValue && VersionPrefix().IsMatch(path.Value!))
        {
            ctx.Response.Headers[ApiVersions.SupportedHeader] = ApiVersions.Supported;
            await Problems.WriteAsync(ctx, new CodedException(404, ApiVersions.VersionNotAvailable,
                $"This API version is not available. Supported versions: {ApiVersions.Supported}."));
            return;
        }

        await next(ctx);
    }
}

/// <summary>
/// PLT-29 endpoint metadata: the endpoint is deprecated since <paramref name="Since"/> and answers 410 <c>endpoint_sunset</c> on and after
/// <paramref name="Sunset"/> (at least <see cref="ApiVersions.MinimumNoticeDays"/> later). Set with <see cref="ApiVersioningExtensions.Deprecated"/>.
/// </summary>
public sealed record DeprecatedEndpointAttribute(DateOnly Since, DateOnly Sunset);

/// <summary>
/// The one deprecation filter (PLT-29 section 1): before the Sunset date the normal answer carries <c>Deprecation</c> (RFC 9745, <c>@epoch</c>),
/// <c>Sunset</c> (RFC 8594 HTTP-date) and <c>Link: ...; rel="deprecation"</c>; on and after it the endpoint answers 410 endpoint_sunset.
/// </summary>
public sealed class DeprecationFilter(IClock clock) : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        var meta = http.GetEndpoint()?.Metadata.GetMetadata<DeprecatedEndpointAttribute>();
        if (meta is null) return await next(context);
        var headers = http.Response.Headers;
        headers["Sunset"] = Midnight(meta.Sunset).ToString("r", CultureInfo.InvariantCulture);
        headers.Append("Link", ApiVersions.PolicyLink);
        if (DateOnly.FromDateTime(clock.UtcNow.UtcDateTime) >= meta.Sunset)
        {
            throw new CodedException(410, ApiVersions.EndpointSunset,
                $"This endpoint was retired on {meta.Sunset:yyyy-MM-dd}. See the API changelog for its replacement.");
        }

        headers["Deprecation"] = "@" + Midnight(meta.Since).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        return await next(context);
    }

    private static DateTimeOffset Midnight(DateOnly d) => new(d.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
}

/// <summary>Endpoint metadata: a SignedIn route that an API key may also call (the OpenAPI document; PLT-29 section 2).</summary>
public sealed record AllowsApiKeysAttribute;

public static class ApiVersioningExtensions
{
    /// <summary>
    /// Marks the route deprecated (ISO dates). Refused at start-up when the notice is shorter than <see cref="ApiVersions.MinimumNoticeDays"/>,
    /// so a too-short sunset can never ship.
    /// </summary>
    public static RouteHandlerBuilder Deprecated(this RouteHandlerBuilder b, string since, string sunset)
    {
        var meta = new DeprecatedEndpointAttribute(DateOnly.ParseExact(since, "yyyy-MM-dd", CultureInfo.InvariantCulture),
            DateOnly.ParseExact(sunset, "yyyy-MM-dd", CultureInfo.InvariantCulture));
        if (meta.Sunset.DayNumber - meta.Since.DayNumber < ApiVersions.MinimumNoticeDays)
            throw new InvalidOperationException($"A deprecated endpoint keeps at least {ApiVersions.MinimumNoticeDays} days before its Sunset ({since} -> {sunset}).");
        return b.WithMetadata(meta).AddEndpointFilter<DeprecationFilter>();
    }

    /// <summary>A <see cref="EndpointExtensions.SignedIn"/> route that a valid API key may also call (no permission is needed: no tenant data).</summary>
    public static RouteHandlerBuilder AllowsApiKeys(this RouteHandlerBuilder b) => b.WithMetadata(new AllowsApiKeysAttribute());
}

/// <summary>
/// PLT-29 section 2 (D16, D25): the OpenAPI 3 document of /api/v1, generated by the first-party Microsoft.AspNetCore.OpenApi package from the
/// minimal API metadata (MIT; docs/licence-register.md). Each operation carries x-ww-permission (area.verb; an any-of rule as
/// "a or b"), x-ww-key-allowed (true only for a machine verb on an area that is not human-only) and x-ww-idempotency (X-Client-Operation-Id
/// when the route requires it). Operator routes are not documented. Served by GET /api/v1/openapi.json (a session or a key) and committed as
/// docs/api/openapi.v1.json (<c>--openapi-out</c> writes it, <c>--openapi-check</c> fails when the committed file differs).
/// </summary>
public static class ApiDocument
{
    public const string Name = "v1";
    public const string OutArg = "--openapi-out";
    public const string CheckArg = "--openapi-check";

    public static IServiceCollection AddWrenchwellApiDocument(this IServiceCollection services) =>
        services.AddOpenApi(Name, o =>
        {
            o.OpenApiVersion = OpenApiSpecVersion.OpenApi3_1;
            o.ShouldInclude = d => Documented(d) && !UnsupportedBody(d);
            o.AddDocumentTransformer((doc, ctx, _) =>
            {
                // the few routes whose body type the schema generator cannot describe (a struct parameter with a default, for example
                // UpdatePolicy.ImportDraftDays) are documented by hand from the same metadata, body schema named but not expanded
                foreach (var d in ctx.DescriptionGroups.SelectMany(g => g.Items).Where(d => Documented(d) && UnsupportedBody(d)))
                {
                    doc.Paths ??= new OpenApiPaths();
                    var key = "/" + Regex.Replace(d.RelativePath!, @"\{([^}:=?]+)[^}]*\}", "{$1}");
                    if (!doc.Paths.TryGetValue(key, out var item) || item is not OpenApiPathItem pathItem) doc.Paths[key] = pathItem = new OpenApiPathItem();
                    var body = d.ParameterDescriptions.First(x => x.Source == Microsoft.AspNetCore.Mvc.ModelBinding.BindingSource.Body).Type;
                    var op = new OpenApiOperation
                    {
                        Summary = $"{d.HttpMethod} {key}",
                        RequestBody = new OpenApiRequestBody
                        {
                            Required = true,
                            Content = new Dictionary<string, OpenApiMediaType>
                            {
                                ["application/json"] = new() { Schema = new OpenApiSchema { Type = JsonSchemaType.Object, Description = body.Name + " (not expanded)" } },
                            },
                        },
                        Responses = new OpenApiResponses { ["200"] = new OpenApiResponse { Description = "OK" } },
                    };
                    Annotate(op, d.ActionDescriptor.EndpointMetadata);
                    pathItem.AddOperation(new HttpMethod(d.HttpMethod ?? "GET"), op);
                }

                doc.Info = new OpenApiInfo
                {
                    Title = "Wrenchwell API", Version = ApiVersions.Current,
                    Description = "Versioned REST API (docs/api/versioning.md). Send an API key in the X-Api-Key header or use a signed-in session. "
                                  + "x-ww-permission names the permission each operation checks; x-ww-key-allowed says whether an API key may hold it.",
                };
                doc.Servers = [];
                return Task.CompletedTask;
            });
            o.AddOperationTransformer((op, ctx, _) =>
            {
                Annotate(op, ctx.Description.ActionDescriptor.EndpointMetadata);
                return Task.CompletedTask;
            });
        });

    /// <summary>A documented route: under /api/v1, not the operator realm.</summary>
    private static bool Documented(Microsoft.AspNetCore.Mvc.ApiExplorer.ApiDescription d) =>
        d.RelativePath is { } p && p.StartsWith("api/" + ApiVersions.Current + "/", StringComparison.Ordinal)
        && !p.StartsWith("api/" + ApiVersions.Current + "/operator", StringComparison.Ordinal)
        && !d.ActionDescriptor.EndpointMetadata.Any(m => m is RequireOperatorAttribute or OperatorPublicAttribute);

    /// <summary>
    /// True when the JSON body type (or a type it holds) has a struct constructor parameter with a default value: the schema exporter cannot
    /// write that default and the package would fail the whole document.
    /// </summary>
    private static bool UnsupportedBody(Microsoft.AspNetCore.Mvc.ApiExplorer.ApiDescription d) =>
        d.ParameterDescriptions.FirstOrDefault(x => x.Source == Microsoft.AspNetCore.Mvc.ModelBinding.BindingSource.Body)?.Type is { } t && HasStructDefault(t, []);

    private static bool HasStructDefault(Type t, HashSet<Type> seen)
    {
        t = Nullable.GetUnderlyingType(t) ?? t;
        if (t.IsPrimitive || t == typeof(string) || t.Namespace?.StartsWith("System", StringComparison.Ordinal) == true || !seen.Add(t)) return false;
        if (t.GetConstructors().SelectMany(c => c.GetParameters())
            .Any(p => p.HasDefaultValue && p.DefaultValue is null && p.ParameterType.IsValueType && Nullable.GetUnderlyingType(p.ParameterType) is null)) return true;
        return t.GetProperties().Any(p => HasStructDefault(p.PropertyType.IsGenericType ? p.PropertyType.GetGenericArguments()[0] : p.PropertyType, seen));
    }

    private static void Annotate(OpenApiOperation op, IList<object> meta)
    {
        op.Extensions ??= new Dictionary<string, IOpenApiExtension>();
        op.Extensions["x-ww-permission"] = new JsonNodeExtension(JsonValue.Create(Permission(meta)));
        op.Extensions["x-ww-key-allowed"] = new JsonNodeExtension(JsonValue.Create(KeyAllowed(meta)));
        if (meta.OfType<RequiresOperationIdAttribute>().Any())
            op.Extensions["x-ww-idempotency"] = new JsonNodeExtension(JsonValue.Create("X-Client-Operation-Id required"));
        if (meta.OfType<DeprecatedEndpointAttribute>().FirstOrDefault() is { } dep)
        {
            op.Deprecated = true;
            op.Extensions["x-ww-sunset"] = new JsonNodeExtension(JsonValue.Create(dep.Sunset.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));
        }
    }

    /// <summary>The access rule as text: "area.verb", "area.a or area.b", both joined by "and", "signed_in" or "public".</summary>
    public static string Permission(IEnumerable<object> metadata)
    {
        var meta = metadata.ToList();
        var parts = new List<string>();
        if (meta.OfType<RequirePermissionAttribute>().LastOrDefault() is { } p) parts.Add($"{p.Area}.{p.Action}");
        if (meta.OfType<RequireAnyPermissionAttribute>().LastOrDefault() is { } any) parts.Add(parts.Count == 0 ? any.Describe() : $"({any.Describe()})");
        if (parts.Count > 0) return string.Join(" and ", parts);
        if (meta.OfType<RequireSignedInAttribute>().Any()) return "signed_in";
        return meta.OfType<PublicEndpointAttribute>().Any() ? "public" : "none";
    }

    /// <summary>True when an API key may call the route: a machine verb on an area that is not human-only (an any-of rule: when one of its verbs is a machine scope).</summary>
    public static bool KeyAllowed(IEnumerable<object> metadata)
    {
        var meta = metadata.ToList();
        // R2_05: the one machine-scope rule (area verbs such as reports.view and reports.export only), so reports.create is never key-allowed
        static bool Machine(string area, string action) => ServiceAccountService.IsMachineScope($"{area}.{action}");
        var p = meta.OfType<RequirePermissionAttribute>().LastOrDefault();
        var any = meta.OfType<RequireAnyPermissionAttribute>().LastOrDefault();
        if (p is null && any is null) return meta.OfType<AllowsApiKeysAttribute>().Any();
        return (p is null || Machine(p.Area, p.Action)) && (any is null || any.Actions.Any(a => Machine(any.Area, a))); // R3_01: any-of, as AnyPermissionFilter: one machine verb lets a key through
    }

    /// <summary>The document as JSON text (served and committed; OpenAPI 3.1).</summary>
    public static async Task<string> JsonAsync(IServiceProvider services, CancellationToken ct)
    {
        var provider = services.GetRequiredKeyedService<IOpenApiDocumentProvider>(Name);
        var doc = await provider.GetOpenApiDocumentAsync(ct);
        return (await doc.SerializeAsJsonAsync(OpenApiSpecVersion.OpenApi3_1, ct)).ReplaceLineEndings("\n").TrimEnd('\n') + "\n";
    }

    /// <summary>
    /// The build step: <c>--openapi-out &lt;file&gt;</c> writes the document, <c>--openapi-check &lt;file&gt;</c> exits 1 when the committed file
    /// differs (the data-dictionary pattern). Returns null when neither argument is given (the API starts normally).
    /// </summary>
    public static async Task<int?> RunCliAsync(WebApplication app, string[] args)
    {
        var i = Array.FindIndex(args, a => a is OutArg or CheckArg);
        if (i < 0) return null;
        if (i + 1 >= args.Length) throw new ArgumentException($"{args[i]} needs a file path.");
        var file = Path.GetFullPath(args[i + 1]);
        await using var scope = app.Services.CreateAsyncScope();
        // the host is not started in this mode: wire the mapped routes into the routing data source as start-up would (the pipeline never runs)
        app.UseRouting();
        app.UseEndpoints(_ => { });
        var json = await JsonAsync(scope.ServiceProvider, CancellationToken.None);
        if (args[i] == OutArg)
        {
            await File.WriteAllTextAsync(file, json);
            Console.WriteLine($"OpenAPI document written: {file}");
            return 0;
        }

        var committed = File.Exists(file) ? (await File.ReadAllTextAsync(file)).ReplaceLineEndings("\n") : null;
        if (committed == json)
        {
            Console.WriteLine("OpenAPI document is current.");
            return 0;
        }

        Console.Error.WriteLine($"OpenAPI document differs from the routes: regenerate it with {OutArg} {args[i + 1]} and commit the result.");
        return 1;
    }
}
