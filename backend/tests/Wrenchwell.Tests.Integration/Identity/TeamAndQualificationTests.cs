using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Modules.Identity.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Identity;

/// <summary>Qualification records and teams (PLT-18 AC1-AC6), round R6c.</summary>
public sealed class TeamAndQualificationTests(TestDatabase fx)
{
    private static async Task<Guid> TypeAsync(ApiClient admin, string name, bool requiresExpiry = true, bool requiresEvidence = false) =>
        Guid.Parse((string)(await R3.CreatedJsonAsync(await admin.PostAsync("/api/v1/qualification-types",
            new { name, issuerGuidance = "State licensing board", requiresExpiry, requiresEvidence })))["id"]!);

    private static async Task<Guid> AddAsync(ApiClient admin, Guid user, Guid type, DateOnly? expires, string? number = "CERT-1") =>
        Guid.Parse((string)(await R3.CreatedJsonAsync(await admin.PostAsync($"/api/v1/users/{user}/qualifications",
            new { qualificationTypeId = type, certificateNumber = number, issuer = "State board", issuedOn = (DateOnly?)null, expiresOn = expires, verified = true })))["id"]!);

    private async Task<(Guid Id, string Email)> NewUserAsync(ApprovalOrg o, string name, string role)
    {
        var email = $"{name.Replace(' ', '.').ToLowerInvariant()}.{Guid.NewGuid():N}"[..36] + $"@{o.Org.Code}.test";
        return (await fx.CreateUserAsync(o.Org.OrgId, name, email, role), email);
    }

    [Fact] // PLT-18 AC1: add a qualification with type, evidence reference, issuer and expiry, then edit the expiry: saved, earlier values kept in history, both audited
    public async Task PLT18_AC1_GivenAdministrator_WhenAddingThenEditingExpiry_ThenHistoryKeepsEarlierValues()
    {
        var o = await R2.OrgAsync(fx, "r6-qual");
        var admin = await fx.AdminAsync(o);
        var today = await fx.TodayAsync(o.Org.OrgId);
        var type = await TypeAsync(admin, "Forklift operator " + Guid.NewGuid().ToString("N")[..4], requiresEvidence: true);
        var (user, _) = await NewUserAsync(o, "Quinn Qualified", BaselineRoles.Technician);
        var id = await AddAsync(admin, user, type, today.AddDays(200), "FL-2041");
        var q = await R2.OkJsonAsync(await admin.GetAsync($"/api/v1/qualifications/{id}"));
        Assert.Equal("FL-2041", (string)q["certificateNumber"]!);
        Assert.Equal("State board", (string)q["issuer"]!);
        Assert.Equal("Ada Admin", (string)q["verifiedByName"]!);

        var newExpiry = today.AddDays(400);
        var updated = await R2.OkJsonAsync(await admin.PutAsync($"/api/v1/qualifications/{id}",
            new { qualificationTypeId = type, certificateNumber = "FL-2041", issuer = "State board", expiresOn = newExpiry, verified = true, rowVersion = (int)q["rowVersion"]! }));
        Assert.Equal(newExpiry.ToString("yyyy-MM-dd"), (string)updated["expiresOn"]!);
        var history = await R2.OkArrayAsync(await admin.GetAsync($"/api/v1/qualifications/{id}/history"));
        Assert.Equal(["qualification.added", "qualification.updated"], history.Select(h => (string)h!["action"]!).ToList());
        Assert.Contains(today.AddDays(200).ToString("yyyy-MM-dd"), (string)history[1]!["oldValue"]!, StringComparison.Ordinal);
        Assert.Contains(newExpiry.ToString("yyyy-MM-dd"), (string)history[1]!["newValue"]!, StringComparison.Ordinal);
        // stale row version, missing evidence reference for a type that needs it, expiry before issue: refused
        await R2.AssertStatusAsync(HttpStatusCode.PreconditionFailed, await admin.PutAsync($"/api/v1/qualifications/{id}",
            new { certificateNumber = "FL-2041", expiresOn = newExpiry, verified = true, rowVersion = (int)q["rowVersion"]! }));
        Assert.NotNull((await R4Assets.ProblemAsync(await admin.PostAsync($"/api/v1/users/{user}/qualifications",
            new { qualificationTypeId = type, certificateNumber = " ", expiresOn = newExpiry, verified = false }), (HttpStatusCode)422))["errors"]!["certificateNumber"]);
        Assert.NotNull((await R4Assets.ProblemAsync(await admin.PostAsync($"/api/v1/users/{user}/qualifications",
            new { qualificationTypeId = type, certificateNumber = "X", issuedOn = today, expiresOn = today.AddDays(-1), verified = false }), (HttpStatusCode)422))["errors"]!["expiresOn"]);
        Assert.NotNull((await R4Assets.ProblemAsync(await admin.PostAsync($"/api/v1/users/{user}/qualifications",
            new { qualificationTypeId = (Guid?)null, verified = false }), (HttpStatusCode)422))["errors"]!["qualificationTypeId"]);
        // a technician cannot add (403)
        var tech = await fx.TechAsync(o);
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await tech.PostAsync($"/api/v1/users/{user}/qualifications", new { qualificationTypeId = type, certificateNumber = "X", expiresOn = newExpiry }));
    }

    [Fact] // PLT-18 AC2: expiring in 20 days, expired yesterday, valid in a year: expiring, expired, valid; the expired one is never deleted automatically
    public async Task PLT18_AC2_GivenThreeExpiries_WhenStatusComputed_ThenExpiringExpiredValidAndNothingDeleted()
    {
        var o = await R2.OrgAsync(fx, "r6-qual");
        var admin = await fx.AdminAsync(o);
        var today = await fx.TodayAsync(o.Org.OrgId);
        var (user, _) = await NewUserAsync(o, "Sam Status", BaselineRoles.Technician);
        var t1 = await TypeAsync(admin, "Confined space " + Guid.NewGuid().ToString("N")[..4]);
        var t2 = await TypeAsync(admin, "Refrigerant handling " + Guid.NewGuid().ToString("N")[..4]);
        var t3 = await TypeAsync(admin, "First aid " + Guid.NewGuid().ToString("N")[..4]);
        var soon = await AddAsync(admin, user, t1, today.AddDays(20));
        // expired yesterday: the API refuses nothing about past expiry dates (records are entered after the fact)
        var gone = await AddAsync(admin, user, t2, today.AddDays(-1));
        var fine = await AddAsync(admin, user, t3, today.AddDays(365));
        var list = await R2.OkArrayAsync(await admin.GetAsync($"/api/v1/users/{user}/qualifications"));
        string StatusOf(Guid id) => (string)list.Single(x => (string)x!["id"]! == id.ToString())!["status"]!;
        Assert.Equal("expiring", StatusOf(soon));
        Assert.Equal("expired", StatusOf(gone));
        Assert.Equal("valid", StatusOf(fine));
        // stored status stays 'valid' (computed, never rewritten) and the expired row exists; there is no delete route
        Assert.Equal("valid", await fx.AsAppAsync(o.Org.OrgId, c => Sql.ScalarAsync<string>(c, "SELECT status FROM app.qualification WHERE id = @id", ("id", gone))));
        var del = await admin.SendAsync(HttpMethod.Delete, $"/api/v1/qualifications/{gone}", null);
        Assert.True(del.StatusCode is HttpStatusCode.MethodNotAllowed or HttpStatusCode.NotFound, $"DELETE answered {(int)del.StatusCode}");
        Assert.Equal(1L, await fx.CountAsync(o.Org.OrgId, "SELECT count(*) FROM app.qualification WHERE id = @id", ("id", gone)));
        // revoking keeps the record, with a reason, audited
        await R2.AssertStatusAsync(HttpStatusCode.NoContent, await admin.PostAsync($"/api/v1/qualifications/{gone}/revoke", new { reason = "Entered for the wrong person" }));
        Assert.Equal("revoked", (string)(await R2.OkJsonAsync(await admin.GetAsync($"/api/v1/qualifications/{gone}")))["status"]!);
        Assert.Equal(1L, await R6.AuditCountAsync(fx, o.Org.OrgId, "qualification.revoked", gone));
    }

    [Fact] // PLT-18 AC3: an expired qualification produces a warning at assignment (via the hook), never a block; a later override is logged with its reason
    public async Task PLT18_AC3_GivenExpiredQualification_WhenAssigned_ThenWarningNotBlockAndOverrideLogged()
    {
        var o = await R2.OrgAsync(fx, "r6-qual");
        var admin = await fx.AdminAsync(o);
        var today = await fx.TodayAsync(o.Org.OrgId);
        var (user, _) = await NewUserAsync(o, "Will Warning", BaselineRoles.Technician);
        var type = await TypeAsync(admin, "Lift truck " + Guid.NewGuid().ToString("N")[..4]);
        var missingType = await TypeAsync(admin, "Hot work " + Guid.NewGuid().ToString("N")[..4]);
        await AddAsync(admin, user, type, today.AddDays(-3));

        var viaApi = await R2.OkArrayAsync(await admin.GetAsync($"/api/v1/users/{user}/qualifications/assignment-check"));
        Assert.Single(viaApi);
        Assert.Equal("expired", (string)viaApi[0]!["status"]!);

        var subject = Ids.New();
        var outcome = await fx.RunAsync(o.Org.OrgId, async sp =>
        {
            var check = sp.GetRequiredService<IQualificationCheck>();
            var warnings = await check.CheckAssignmentAsync(user, [type, missingType]);
            // the hook never throws: the assignment proceeds; overriding records the reason
            await check.RecordOverrideAsync(user, "work_order", subject, warnings, "Only qualified person on shift; supervisor present");
            return warnings;
        });
        Assert.Equal(2, outcome.Count);
        Assert.Contains(outcome, w => w.Status == "expired");
        Assert.Contains(outcome, w => w.Status == "missing");
        Assert.Equal(1L, await fx.CountAsync(o.Org.OrgId,
            "SELECT count(*) FROM audit.audit_event WHERE action = 'qualification.warning_overridden' AND entity_id = @u AND new_value->>'subject_id' = @s AND reason LIKE 'Only qualified%'",
            ("u", user), ("s", subject.ToString())));
        // an override without a reason is refused
        await Assert.ThrowsAsync<ValidationException>(() => fx.RunAsync(o.Org.OrgId, async sp =>
        {
            await sp.GetRequiredService<IQualificationCheck>().RecordOverrideAsync(user, "work_order", subject, outcome, " ");
            return 0;
        }));
    }

    [Fact] // PLT-18 AC4: a team grants a role to its members only; removing a member removes it on the next request; both audited
    public async Task PLT18_AC4_GivenTeamWithRole_WhenMemberAddedThenRemoved_ThenPermissionsFollowOnNextRequest()
    {
        var o = await R2.OrgAsync(fx, "r6-team");
        var admin = await fx.AdminAsync(o);
        var (memberId, memberEmail) = await NewUserAsync(o, "Tess Teammate", BaselineRoles.Technician);
        var (otherId, otherEmail) = await NewUserAsync(o, "Olly Outsider", BaselineRoles.Technician);
        var member = await fx.SessionAsync(o.Org.Code, memberEmail);
        var outsider = await fx.SessionAsync(o.Org.Code, otherEmail);
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await member.GetAsync("/api/v1/teams")); // technicians lack teams.view

        var team = Guid.Parse((string)(await R3.CreatedJsonAsync(await admin.PostAsync("/api/v1/teams",
            new { name = "Riverside crew " + Guid.NewGuid().ToString("N")[..4], description = "Maintenance crew", siteId = o.Org.SiteId })))["id"]!);
        var memberRow = Guid.Parse((string)(await R2.OkJsonAsync(await admin.PostAsync($"/api/v1/teams/{team}/members", new { userId = memberId })))["id"]!);
        var planner = await fx.RoleIdAsync(o.Org.OrgId, BaselineRoles.Planner);
        await R2.OkJsonAsync(await admin.PostAsync($"/api/v1/teams/{team}/roles", new { roleId = planner, allSites = false, siteIds = new[] { o.Org.SiteId }, reason = "Crew plans its own work" }));

        // the member gains the team's role (planner holds teams.view); the outsider does not
        Assert.Equal(HttpStatusCode.OK, (await member.GetAsync("/api/v1/teams")).StatusCode);
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await outsider.GetAsync("/api/v1/teams"));
        var eff = await R2.OkJsonAsync(await admin.GetAsync($"/api/v1/users/{memberId}/effective-access"));
        Assert.Contains("teams.view", eff["permissions"]!.AsArray().Select(p => (string)p!));
        Assert.DoesNotContain("users.administer", eff["permissions"]!.AsArray().Select(p => (string)p!)); // only the team-granted permissions are added

        await R2.AssertStatusAsync(HttpStatusCode.NoContent, await admin.PostAsync($"/api/v1/teams/{team}/members/{memberRow}/remove", null));
        await R2.AssertStatusAsync(HttpStatusCode.Forbidden, await member.GetAsync("/api/v1/teams")); // the very next request
        Assert.Equal(1L, await R6.AuditCountAsync(fx, o.Org.OrgId, "team.member_added", team));
        Assert.Equal(1L, await R6.AuditCountAsync(fx, o.Org.OrgId, "team.member_removed", team));
        Assert.Equal(1L, await R6.AuditCountAsync(fx, o.Org.OrgId, "team.role_granted", team));
        var detail = await R2.OkJsonAsync(await admin.GetAsync($"/api/v1/teams/{team}"));
        Assert.NotNull((string?)detail["members"]![0]!["leftOn"]);
        _ = otherId;

        // validation: name and site required; duplicate name; adding a member twice
        var bad = await R4Assets.ProblemAsync(await admin.PostAsync("/api/v1/teams", new { name = "", siteId = (Guid?)null }), (HttpStatusCode)422);
        Assert.NotNull(bad["errors"]!["name"]);
        Assert.NotNull(bad["errors"]!["siteId"]);
        await R4Assets.ProblemAsync(await admin.PostAsync("/api/v1/teams", new { name = (string)detail["name"]!, siteId = o.Org.SiteId }), (HttpStatusCode)422);
        await R2.OkJsonAsync(await admin.PostAsync($"/api/v1/teams/{team}/members", new { userId = otherId }));
        await R4Assets.ProblemAsync(await admin.PostAsync($"/api/v1/teams/{team}/members", new { userId = otherId }), (HttpStatusCode)422);
        // retired: members and ranges locked
        await R2.AssertStatusAsync(HttpStatusCode.NoContent, await admin.PostAsync($"/api/v1/teams/{team}/retire", new { reason = "Crew merged" }));
        await R2.AssertStatusAsync(HttpStatusCode.Conflict, await admin.PostAsync($"/api/v1/teams/{team}/members", new { userId = memberId }));
    }

    [Fact] // PLT-18 AC5: a qualification, type or team id of organization B requested by A is a 404 identical to a never-existing id; B is unchanged
    public async Task PLT18_AC5_GivenOrgBQualificationOrTeam_WhenOrgARequests_Then404()
    {
        var a = await R2.OrgAsync(fx, "r6-qual");
        var b = await R2.OrgAsync(fx, "r6-qual-b");
        var adminA = await fx.AdminAsync(a);
        var adminB = await fx.AdminAsync(b);
        var todayB = await fx.TodayAsync(b.Org.OrgId);
        var typeB = await TypeAsync(adminB, "B only type " + Guid.NewGuid().ToString("N")[..4]);
        var userB = b.Org.TechId;
        var qualB = await AddAsync(adminB, userB, typeB, todayB.AddDays(90));
        var teamB = Guid.Parse((string)(await R3.CreatedJsonAsync(await adminB.PostAsync("/api/v1/teams", new { name = "B crew " + Guid.NewGuid().ToString("N")[..4], siteId = b.Org.SiteId })))["id"]!);
        var qRv = (int)(await R2.OkJsonAsync(await adminB.GetAsync($"/api/v1/qualifications/{qualB}")))["rowVersion"]!;
        var requests = new (HttpMethod M, string P, object? Body)[]
        {
            (HttpMethod.Get, "/api/v1/qualifications/{q}", null),
            (HttpMethod.Put, "/api/v1/qualifications/{q}", new { certificateNumber = "HIJACK", expiresOn = todayB.AddDays(5), verified = false, rowVersion = qRv }),
            (HttpMethod.Post, "/api/v1/qualifications/{q}/revoke", new { reason = "x" }),
            (HttpMethod.Get, "/api/v1/qualifications/{q}/history", null),
            (HttpMethod.Get, "/api/v1/users/{u}/qualifications", null),
            (HttpMethod.Post, "/api/v1/users/{u}/qualifications", new { qualificationTypeId = typeB, certificateNumber = "X", expiresOn = todayB.AddDays(5) }),
            (HttpMethod.Put, "/api/v1/qualification-types/{t}", new { name = "Hijack", requiresExpiry = false, requiresEvidence = false, rowVersion = 1 }),
            (HttpMethod.Post, "/api/v1/qualification-types/{t}/deactivate", null),
            (HttpMethod.Get, "/api/v1/teams/{team}", null),
            (HttpMethod.Put, "/api/v1/teams/{team}", new { name = "Hijack", siteId = a.Org.SiteId, rowVersion = 1 }),
            (HttpMethod.Post, "/api/v1/teams/{team}/members", new { userId = a.Org.TechId }),
            (HttpMethod.Post, "/api/v1/teams/{team}/retire", new { reason = "x" }),
            (HttpMethod.Post, "/api/v1/teams/{team}/ip-ranges", new { range = "203.0.113.0/24" }),
        };
        foreach (var (m, p, body) in requests)
        {
            string Fill(Guid q, Guid u, Guid t, Guid team) => p.Replace("{q}", q.ToString()).Replace("{u}", u.ToString()).Replace("{t}", t.ToString()).Replace("{team}", team.ToString());
            var cross = await adminA.SendAsync(m, Fill(qualB, userB, typeB, teamB), body);
            var never = await adminA.SendAsync(m, Fill(Ids.New(), Ids.New(), Ids.New(), Ids.New()), body);
            Assert.True(cross.StatusCode == HttpStatusCode.NotFound, $"{m} {p}: {(int)cross.StatusCode} {await cross.Content.ReadAsStringAsync()}");
            var x = (JsonNode.Parse(await cross.Content.ReadAsStringAsync()) as JsonObject)!;
            var y = (JsonNode.Parse(await never.Content.ReadAsStringAsync()) as JsonObject)!;
            x.Remove("traceId");
            y.Remove("traceId");
            Assert.Equal(y.ToJsonString(), x.ToJsonString());
        }

        var after = await R2.OkJsonAsync(await adminB.GetAsync($"/api/v1/qualifications/{qualB}"));
        Assert.Equal(qRv, (int)after["rowVersion"]!);
        Assert.Empty((await R2.OkJsonAsync(await adminB.GetAsync($"/api/v1/teams/{teamB}")))["members"]!.AsArray());
        Assert.DoesNotContain(await R2.OkArrayAsync(await adminA.GetAsync("/api/v1/qualification-types")), t => (string)t!["id"]! == typeB.ToString());
    }

    [Fact] // PLT-18 AC6: a type in use cannot be deleted, only made inactive; existing records keep the type; it is no longer offered for new records
    public async Task PLT18_AC6_GivenTypeInUse_WhenDeleteAttempted_ThenOnlyInactiveAndRecordsKeepIt()
    {
        var o = await R2.OrgAsync(fx, "r6-qual");
        var admin = await fx.AdminAsync(o);
        var today = await fx.TodayAsync(o.Org.OrgId);
        var name = "Boiler operator " + Guid.NewGuid().ToString("N")[..4];
        var type = await TypeAsync(admin, name);
        var (user, _) = await NewUserAsync(o, "Ty Typed", BaselineRoles.Technician);
        var q = await AddAsync(admin, user, type, today.AddDays(50));
        var del = await admin.SendAsync(HttpMethod.Delete, $"/api/v1/qualification-types/{type}", null);
        Assert.True(del.StatusCode is HttpStatusCode.MethodNotAllowed or HttpStatusCode.NotFound);
        await R2.AssertStatusAsync(HttpStatusCode.NoContent, await admin.PostAsync($"/api/v1/qualification-types/{type}/deactivate", null));
        var types = await R2.OkArrayAsync(await admin.GetAsync("/api/v1/qualification-types"));
        var row = types.Single(t => (string)t!["id"]! == type.ToString())!;
        Assert.Equal("retired", (string)row["status"]!);
        Assert.Equal(1, (int)row["inUse"]!);
        Assert.Equal(name, (string)(await R2.OkJsonAsync(await admin.GetAsync($"/api/v1/qualifications/{q}")))["typeName"]!);
        Assert.NotNull((await R4Assets.ProblemAsync(await admin.PostAsync($"/api/v1/users/{user}/qualifications",
            new { qualificationTypeId = type, certificateNumber = "N", expiresOn = today.AddDays(9), verified = false }), (HttpStatusCode)422))["errors"]!["qualificationTypeId"]);
        Assert.Equal(1L, await R6.AuditCountAsync(fx, o.Org.OrgId, "qualification_type.deactivated", type));
        // the database refuses a delete by the application too (no DELETE grant on qualification_type)
        var pg = await fx.AsAppAsync(o.Org.OrgId, c => Sql.RaisesAsync(c, "DELETE FROM app.qualification_type WHERE id = @id", ("id", type)));
        Assert.Equal("42501", pg.SqlState);
    }
}
