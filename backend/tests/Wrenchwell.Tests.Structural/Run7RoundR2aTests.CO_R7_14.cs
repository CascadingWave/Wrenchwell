using System.Text.RegularExpressions;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 7 R2a structural checks, CO-R7-14 part (public intake Lows), read from source on disk so they compile today and fail red until the fix:
/// CSE-22 (AC7) RequestLimits.cs reads the client address only through RequestLimits.AddressKey: no raw <c>RemoteIpAddress?.ToString()</c>
///   (or any other text read of RemoteIpAddress) remains at any of the four sites (credentials policy AddressWindow, IntakePartition, and the
///   two reads of RequestLimitPartitionMiddleware).
/// CSE-18 (AC2) the anonymous public intake routes no longer build links from the request host: PublicIntakeEndpoints.cs makes no call of the
///   request-host fallback <c>PublicBase(http, ...)</c> (the admin routes in RequestEndpoints keep it).
/// </summary>
public partial class Run7RoundR2aTests
{
    private static string Co14ApiInfrastructure(string file) => Path.Combine(RepoPaths.Backend, "src", "Wrenchwell.Api", "Infrastructure", file);

    private static string Co14ApiEndpoints(string file) => Path.Combine(RepoPaths.Backend, "src", "Wrenchwell.Api", "Endpoints", file);

    [Fact] // CO-R7-14-AC7 (structural): no raw RemoteIpAddress text read remains in RequestLimits.cs; every line reading RemoteIpAddress passes it to AddressKey, which is declared there
    public void CO_R7_14_AC7_GivenRequestLimitsSource_WhenScanned_ThenEveryAddressReadGoesThroughAddressKey()
    {
        var src = File.ReadAllText(Co14ApiInfrastructure("RequestLimits.cs"));
        var raw = Regex.Matches(src, @"RemoteIpAddress\s*\??\s*\.\s*ToString\s*\(").Count;
        Assert.True(raw == 0, $"RequestLimits.cs still keys {raw} window(s) on the raw address text (RemoteIpAddress?.ToString())");
        Assert.Matches(new Regex(@"static\s+string\??\s+AddressKey\s*\(\s*(System\.Net\.)?IPAddress\??\s+\w+\s*\)"), src);
        var lines = src.Split('\n').Select((l, i) => (Line: l, No: i + 1)).Where(l => l.Line.Contains("RemoteIpAddress", StringComparison.Ordinal) && !l.Line.TrimStart().StartsWith("//", StringComparison.Ordinal)
            && !l.Line.TrimStart().StartsWith("///", StringComparison.Ordinal)).ToList();
        Assert.True(lines.Count >= 4, $"the four address reads (credentials policy, intake partition, middleware intake values, anonymous API partition) are still there: {lines.Count}");
        var bare = lines.Where(l => !l.Line.Contains("AddressKey(", StringComparison.Ordinal)).Select(l => $":{l.No} {l.Line.Trim()}").ToList();
        Assert.True(bare.Count == 0, "RemoteIpAddress read without AddressKey:\n" + string.Join("\n", bare));
    }

    [Fact] // CO-R7-14-AC2 (structural): the anonymous submit, confirm and status resend routes do not call the request-host fallback PublicBase(http, cfg)
    public void CO_R7_14_AC2_GivenPublicIntakeEndpoints_WhenScanned_ThenNoRequestHostFallbackOnAnonymousRoutes()
    {
        var src = File.ReadAllText(Co14ApiEndpoints("PublicIntakeEndpoints.cs"));
        var calls = Regex.Matches(src, @"(?<![A-Za-z])PublicBase\s*\(\s*http\b").Count;
        Assert.True(calls == 0, $"PublicIntakeEndpoints.cs still builds {calls} anonymous link base(s) from the request host (PublicBase(http, cfg))");
    }
}
