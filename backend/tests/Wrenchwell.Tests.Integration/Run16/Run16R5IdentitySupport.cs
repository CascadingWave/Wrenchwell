using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run15;
using Wrenchwell.Tests.Integration.Run9;

namespace Wrenchwell.Tests.Integration.Run16;

/// <summary>
/// Run 16 R5 identity slice support (FX16-37, FX16-40, FX16-42, FX16-43): teams, the e-record training type and qualifications, the security
/// contact and notice counts. QA contract (what the Developer builds to):
/// - POST /teams/{id}/roles answers { id, warnings: [{ userId, name, code, typeName, expiresOn }], more } (more = the count of warned people
///   beyond the first 50; 0 when none). POST /teams/{id}/members answers { id, warnings: [same shape] }. POST /users (invite) answers the
///   InviteUserResult plus warnings: [{ code, typeName, expiresOn }] (userId and name optional there). Warning codes are SigningGrantTrainingCheck's
///   (ers_training_missing, ers_training_expired, ...). One identity.qualification.warning_at_grant row (entity app_user, the person) per warned
///   person; team.role_granted's payload gains warned_count.
/// - credential.recalled: the person's notice as today, plus (target_is_signer) one copy to each active holder of the security contact role who
///   is not the target, dedupe credential.recalled.sc:{requestId}; administrators who are not contacts get nothing.
/// Synthetic data only; the clock is R9Clk's mutable clock (2027-01-18).
/// </summary>
public static class R5Id
{
    public const string V1 = "/api/v1";
    public const string Teams = V1 + "/teams";
    public const string Users = V1 + "/users";
    public const string WarningAtGrant = "identity.qualification.warning_at_grant";
    public const string TeamRoleGranted = "team.role_granted";
    public const string NoticeRecalled = "credential.recalled";
    public const string TrainingMissing = "ers_training_missing";
    public const string TrainingExpired = "ers_training_expired";
    public const string TrainingType = "Electronic records and signature training";

    // ------------------------------------------------------------------------------------------- training

    /// <summary>The e-record training qualification type provisioned at switch-on (by its shipped name).</summary>
    public static async Task<Guid> TrainingTypeAsync(TestDatabase fx, Guid org)
    {
        var rows = await fx.AsAppAsync(org, c => Sql.RowsAsync(c, "SELECT id::text FROM app.qualification_type WHERE lower(name) = lower(@n)", ("n", TrainingType)));
        Assert.True(rows.Count == 1, $"the qualification type \"{TrainingType}\" is provisioned at switch-on: {rows.Count}");
        return Guid.Parse(rows[0]);
    }

    /// <summary>A valid training (issued 2027-01-11, no expiry) recorded for <paramref name="user"/>.</summary>
    public static Task<Guid> TrainedAsync(R9Calc.Ctx x, Guid type, Guid user) =>
        R4P.AddQualOkAsync(x.AdminA, user, R4P.QualBody(type, "2027-01-11", null, basis: new() { ["content_version"] = "ERS-2027.1" }), "a valid training");

    /// <summary>A training that expired on 2027-01-11 recorded for <paramref name="user"/>.</summary>
    public static Task<Guid> LapsedAsync(R9Calc.Ctx x, Guid type, Guid user) =>
        R4P.AddQualOkAsync(x.AdminA, user, R4P.QualBody(type, "2026-01-11", "2027-01-11", basis: new() { ["content_version"] = "ERS-2026.1" }), "an expired training");

    /// <summary>A plain person (baseline Technician at South) attested by administrator B (the grant-time attestation guard is not under test).</summary>
    public static async Task<Guid> AttestedAsync(TestDatabase fx, R9Calc.Ctx x, string who, bool attest = true)
    {
        var id = await R15b.PlainUserAsync(fx, x, who);
        if (attest) await R15b.AttestAsync(x.AdminB, id);
        return id;
    }

    // ------------------------------------------------------------------------------------------- teams

    public static async Task<Guid> TeamAsync(ApiClient admin, R9Calc.Ctx x, string name = "Night shift") =>
        R9Calc.Id(await R9Calc.OkAsync(await admin.PostAsync(Teams, new { name = name + " " + R9Calc.Hex(4), description = "QA team", siteId = (Guid?)x.South, rowVersion = (int?)null }), "team"));

    public static Task<HttpResponseMessage> AddMemberAsync(ApiClient admin, Guid team, Guid user, string? op = null) =>
        R9Calc.OpPostAsync(admin, $"{Teams}/{team}/members", new { userId = user }, op);

    public static Task<HttpResponseMessage> GrantTeamRoleAsync(ApiClient admin, Guid team, Guid role, Guid site, string? op = null) =>
        R9Calc.OpPostAsync(admin, $"{Teams}/{team}/roles", new { roleId = role, allSites = false, siteIds = new[] { site }, reason = "Night shift signers (QA)" }, op);

    public static Task<long> TeamGrantsAsync(TestDatabase fx, Guid org, Guid team, Guid role) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.team_role_assignment WHERE team_id = @t AND role_id = @r", ("t", team), ("r", role));

    public static Task<long> LiveMembersAsync(TestDatabase fx, Guid org, Guid team, Guid user) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.team_member WHERE team_id = @t AND user_id = @u AND left_on IS NULL", ("t", team), ("u", user));

    public static JsonObject[] Warnings(JsonObject answer) => R15.Arr(answer, "warnings");

    /// <summary>The warning naming <paramref name="user"/> (userId), or null.</summary>
    public static JsonObject? WarningOf(JsonObject answer, Guid user) => Warnings(answer).FirstOrDefault(w => R9Calc.G(w, "userId") == user);

    public static Task<long> WarnRowsAsync(TestDatabase fx, Guid org, Guid user) => R9Calc.AuditAsync(fx, org, WarningAtGrant, user);

    // ------------------------------------------------------------------------------------------- security contact and notices

    /// <summary>A custom security-contact role (users.view) named as the organization's security contact; returns the role id.</summary>
    public static async Task<Guid> ContactRoleAsync(R9Calc.Ctx x)
    {
        var role = await Run2.CustodyQa.CustomRoleAsync(x.AdminA, "Security contact " + R9Calc.Hex(4), "users.view");
        await R9Calc.OkAsync(await x.AdminA.PutAsync(R3Sig.SecurityContact, new { roleId = role }), "name the security contact role");
        return role;
    }

    /// <summary>A new person holding only the security contact role (Sam).</summary>
    public static Task<Guid> ContactPersonAsync(TestDatabase fx, R9Calc.Ctx x, Guid role, string who = "Sam") =>
        fx.CreateUserWithRoleAsync(x.Org, $"{who} Contact {R9Calc.Hex(4)}", $"{who.ToLowerInvariant()}.{R9Calc.Hex(8)}@{x.O.Org.Code}.test", role);

    /// <summary>credential.recalled notices to <paramref name="recipient"/>.</summary>
    public static Task<long> RecalledToAsync(TestDatabase fx, Guid org, Guid recipient) => R3Sig.NoticesAsync(fx, org, NoticeRecalled, recipient);

    /// <summary>All credential.recalled notices of the organization.</summary>
    public static Task<long> RecalledAllAsync(TestDatabase fx, Guid org) => R15c.NoticesOfTypeAsync(fx, org, NoticeRecalled);

    /// <summary>The credential.recalled notices (row JSON) to <paramref name="recipient"/>, joined with ' | '.</summary>
    public static Task<string> RecalledTextAsync(TestDatabase fx, Guid org, Guid recipient) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, """
            SELECT coalesce(string_agg(to_jsonb(n)::text, ' | '), '') FROM app.notification n JOIN platform.notification_type t ON t.id = n.notification_type_id
            WHERE t.code = @t AND n.recipient_user_id = @u
            """, ("t", NoticeRecalled), ("u", recipient)));
}
