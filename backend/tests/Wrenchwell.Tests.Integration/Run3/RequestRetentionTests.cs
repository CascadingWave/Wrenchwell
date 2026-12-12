using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run3.WoQa;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 R2a, PEN-13 AC1 request half (spec 12, contract F30): the request record type is registered in rules.record_type
/// through the system-seed registration call (no hard-coded list), not regulated, and its children (request_contact,
/// request_attachment, request_status_history) follow it rather than being separate types on the Record types screen.
/// Assumption encoded: the type is found by its table app.work_request (the contract names it work_request; the spec's code is
/// "request" - either code is accepted). The follow relation of the children is checked in the seed (structural Run3RoundR2aTests).
/// </summary>
public sealed class RequestRetentionTests(TestDatabase fx)
{
    [Fact] // PEN-13-AC1 (request half): the Record types API lists the request type (app.work_request) once, not regulated, with a name; the child tables are not listed as types
    public async Task PEN13_AC1_GivenRun3Seed_WhenAdministratorListsRecordTypes_ThenRequestTypeListedNotRegulated()
    {
        var x = await SetupAsync(fx, "r2a-ret-ac1");
        var types = await OkArrayAsync(await x.Admin.GetAsync("/api/v1/records/record-types"), "record types");

        var request = types.Select(t => t!.AsObject()).Where(t => (string?)t["tableName"] == "app.work_request").ToList();
        Assert.Single(request);
        Assert.Contains((string?)request[0]["code"], new[] { "work_request", "request" });
        Assert.False((bool?)request[0]["regulated"] ?? true, "requests are not regulated by default (spec 12)");
        Assert.False(string.IsNullOrWhiteSpace((string?)request[0]["name"]));
        Assert.DoesNotContain(types, t => (string?)t!["tableName"] is "app.request_contact" or "app.request_attachment" or "app.request_status_history");
    }

    [Fact] // PEN-13-AC1: the request type and its three children are in the platform catalog (registered by the seed's registration call)
    public async Task PEN13_AC1_GivenCatalog_WhenRead_ThenRequestTypeAndChildrenRegistered()
    {
        await using var c = await fx.OpenAsync(DbRole.Super);
        Assert.Equal(1L, await Sql.ScalarAsync<long>(c, "SELECT count(*) FROM rules.record_type WHERE table_name = 'app.work_request'"));
        Assert.False(await Sql.ScalarAsync<bool>(c, "SELECT regulated FROM rules.record_type WHERE table_name = 'app.work_request'"));
        foreach (var child in new[] { "app.request_contact", "app.request_attachment", "app.request_status_history" })
        {
            Assert.True(await Sql.ScalarAsync<long>(c, "SELECT count(*) FROM rules.record_type WHERE table_name = @t", ("t", child)) == 1, $"{child} registered (following the request)");
        }
    }
}
