namespace Wrenchwell.Modules.Retention;

/// <summary>
/// Run 13 Gate 4 code review round 2 (CR2-5; keeps CS13-15, ruling F1293): one record type a module creates through its own route, registered
/// beside its <see cref="IPackRecordIntakeHandler"/> (the type code and the route the generic create names in its 422).
/// </summary>
public sealed record PackRecordIntakeRoute(string RecordTypeCode, string CreateRoute);

/// <summary>
/// Run 13 Gate 4 code review round 2 (CR2-5): the lightweight registry the generic POST /pack-records reads (a singleton: type code to create
/// route), filled at registration. Resolving the intake handlers themselves built the whole driver service graph on every generic create; this
/// holds two strings per registered type and has no dependency. No type code is named here.
/// </summary>
public sealed class PackRecordIntakeRoutes
{
    private readonly Dictionary<string, string> routes = new(StringComparer.Ordinal);

    public PackRecordIntakeRoutes(IEnumerable<PackRecordIntakeRoute> registered)
    {
        ArgumentNullException.ThrowIfNull(registered);
        foreach (var r in registered)
        {
            if (routes.TryGetValue(r.RecordTypeCode, out var other) && other != r.CreateRoute)
                throw new InvalidOperationException($"Two create routes are registered for one record type: {other} and {r.CreateRoute}.");
            routes[r.RecordTypeCode] = r.CreateRoute;
        }
    }

    /// <summary>The create route of a type created through its own route, or null for a type the generic create makes.</summary>
    public string? RouteOf(string recordTypeCode) => routes.GetValueOrDefault(recordTypeCode);
}
