using System.Net;
using Wrenchwell.Modules.Access;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Identity;

namespace Wrenchwell.Tests.Unit;

/// <summary>Pure rules of round R6c: qualification status (PLT-18 AC2), address ranges (PLT-19), delegated grants (PLT-17), delegation scope parsing.</summary>
public sealed class IdentityAccessRulesTests
{
    private static readonly DateOnly Today = new(2026, 10, 31);

    [Theory] // PLT-18 AC2: expiring within the window (boundary days included), expired before today, valid beyond the window or without expiry, revoked wins
    [InlineData("valid", 20, 30, "expiring")]
    [InlineData("valid", -1, 30, "expired")]
    [InlineData("valid", 365, 30, "valid")]
    [InlineData("valid", 0, 30, "expiring")]
    [InlineData("valid", 30, 30, "expiring")]
    [InlineData("valid", 31, 30, "valid")]
    [InlineData("revoked", 365, 30, "revoked")]
    [InlineData("revoked", -10, 30, "revoked")]
    [InlineData("valid", 5, 0, "valid")]
    public void PLT18_AC2_GivenExpiry_WhenComputed_ThenStatus(string stored, int days, int window, string expected) =>
        Assert.Equal(expected, QualificationStatus.Compute(stored, Today.AddDays(days), Today, window));

    [Fact] // PLT-18 AC2: no expiry date is valid
    public void PLT18_AC2_GivenNoExpiry_WhenComputed_ThenValid() => Assert.Equal("valid", QualificationStatus.Compute("valid", null, Today, 30));

    [Theory] // PLT-19: ranges in CIDR or as one address; host bits, bad prefixes and text refused
    [InlineData("203.0.113.0/24", true)]
    [InlineData("203.0.113.7", true)]
    [InlineData("2001:db8::/32", true)]
    [InlineData("10.0.0.5/24", false)]
    [InlineData("10.0.0.0/33", false)]
    [InlineData("", false)]
    [InlineData("   ", false)]
    [InlineData("not an address", false)]
    [InlineData(null, false)]
    public void PLT19_GivenRangeText_WhenParsed_ThenAcceptedOrRefused(string? text, bool ok) => Assert.Equal(ok, IpAllowListService.TryParseRange(text, out _));

    [Fact] // PLT-19: an IPv4 client seen as an IPv4-mapped IPv6 address matches an IPv4 range
    public void PLT19_GivenMappedAddress_WhenNormalized_ThenMatchesIpv4Range()
    {
        Assert.True(IpAllowListService.TryParseRange("203.0.113.0/24", out var range));
        Assert.True(range.Contains(IpAllowListService.Normalize(IPAddress.Parse("::ffff:203.0.113.9"))));
        Assert.False(range.Contains(IpAllowListService.Normalize(IPAddress.Parse("::ffff:198.51.100.9"))));
    }

    [Fact] // PLT-17: a delegated grant satisfies a check only inside its sites and reports the delegator; an own grant never reports one
    public void PLT17_GivenDelegatedGrant_WhenChecked_ThenSiteLimitedAndDelegatorReported()
    {
        var site1 = Guid.CreateVersion7();
        var site2 = Guid.CreateVersion7();
        var delegator = Guid.CreateVersion7();
        string? reported = null;
        var access = new EffectiveAccess(
            new Dictionary<string, SiteSet> { ["transfers.view"] = SiteSet.All },
            [new DelegatedGrant("transfers.approve", new SiteSet(false, new HashSet<Guid> { site1 }), Guid.CreateVersion7(), delegator, "Bea Approver")],
            d => reported = d.DelegatorName);
        Assert.True(access.HasForSite("transfers", "view", site2));
        Assert.Null(reported);
        Assert.False(access.HasForSite("transfers", "approve", site2));
        Assert.Null(reported);
        Assert.True(access.HasForSite("transfers", "approve", site1));
        Assert.Equal("Bea Approver", reported);
        Assert.Contains("transfers.approve", access.PermissionKeys);
        Assert.False(access.OwnGrants.ContainsKey("transfers.approve")); // never re-delegable: not an own grant
    }

    [Fact] // PLT-17: the stored scope reads back; an unreadable scope grants nothing
    public void PLT17_GivenStoredScope_WhenParsed_ThenAreasAndSites()
    {
        var site = Guid.CreateVersion7();
        var parsed = AccessEvaluator.ParseScope($$"""{"areas":["transfers","records"],"allSites":false,"siteIds":["{{site}}"]}""");
        Assert.NotNull(parsed);
        Assert.Equal(["transfers", "records"], parsed.Value.Areas);
        Assert.False(parsed.Value.AllSites);
        Assert.Equal([site], parsed.Value.SiteIds);
        Assert.Null(AccessEvaluator.ParseScope("not json"));
        Assert.Null(AccessEvaluator.ParseScope("""{"siteIds":["not-a-guid"]}"""));
    }

    [Fact] // PLT-20: a machine never holds approve, sign or administer
    public void PLT20_GivenMachineActions_WhenListed_ThenNoApproveSignOrAdminister()
    {
        Assert.DoesNotContain(Actions.Approve, ServiceAccountService.MachineActions);
        Assert.DoesNotContain(Actions.Sign, ServiceAccountService.MachineActions);
        Assert.DoesNotContain(Actions.Administer, ServiceAccountService.MachineActions);
        Assert.Equal(["a", "b"], ServiceAccountService.ParsePermissions("""["a","b"]"""));
        Assert.Empty(ServiceAccountService.ParsePermissions("oops"));
    }
}
