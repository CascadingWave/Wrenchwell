using System.Net;
using System.Text.Json.Nodes;
using Npgsql;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run2;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run15.R15b;
using static Wrenchwell.Tests.Integration.Run9.R3Sig;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run15;

/// <summary>
/// Run 15 R2 identity (QA): REC-24 (unique, never-reused identity; tests only, expected green), REC-25 (identity verification before signing
/// rights: grant-time 422 identity_attestation_required on the direct and team role assignments while regulated_records is on, audited
/// identity.roleassignment.refused; the signing backstop signature_identity_unverified at Part 11 whether or not the slot sets the flag;
/// identityAttestation on the user detail; signers without an attestation on the settings read), REC-26 (the "e-signature certification"
/// list value after switch-on; certificationLetter on the settings read, Should). Contracts C1, C5 and C8 of R15b. Not tested here (reason):
/// the user export half of REC-25-AC2 (O6: no user export route on disk; the tenant export carries the table automatically), the role edit
/// that adds pack_records.sign (the same guard; one entry point per test budget, Gate 4 review), a register document of the certification type
/// with its revision date (REC-26-AC1 second half: the controlled document flow is Run 9 R5's; the read is asserted null without one).
/// </summary>
public sealed class Run15R2IdentityTests(TestDatabase fx)
{
    private static async Task<JsonObject> UserAsync(ApiClient c, Guid id) => await R9Calc.OkAsync(await c.GetAsync($"/api/v1/users/{id}"), "GET user");

    private Task<long> AttestationsOfAsync(Guid org, Guid user, bool liveOnly = true) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.user_identity_attestation WHERE user_id = @u AND (NOT @l OR revoked_at IS NULL)", ("u", user), ("l", liveOnly));

    private async Task<(R9Calc.Ctx X, Guid Role)> PackOnWithRoleAsync(string key)
    {
        var x = await OrgAsync(fx, key);
        Now = Day16(7);
        var role = await CustodyQa.CustomRoleAsync(x.AdminA, "E-record approver", "pack_records.view", "pack_records.sign");
        await R15.RrOnAsync(fx, x);
        Now = Day16(8);
        return (x, role);
    }

    // ============================================================================ REC-24 (tests only)

    [Fact] // REC-24-AC1: Lee (attested, a signature on R-500) is deactivated; a new hire invited with Lee's email gets a new id, no attestation of Lee's; R-500 still names Lee's id and verifies
    public async Task REC24_AC1_GivenReusedEmail_WhenInvited_ThenNewIdAndOldHistoryKept()
    {
        var x = await OrgAsync(fx, "r15-24a1");
        Now = Day16(8);
        var lee = await SignerAsync(fx, x, "Lee");
        await AttestAsync(x.AdminB, lee.Id);
        var rec = await SlottedAsync(lee.Client, x, "R-500");
        Now = Day16(9);
        await SignOkAsync(fx, lee, rec, 1);
        var rv = (int)(await UserAsync(x.AdminA, lee.Id))["rowVersion"]!;
        Assert.True((await x.AdminA.PostAsync($"/api/v1/users/{lee.Id}/deactivate", new { reason = "Left the company (QA)", rowVersion = rv })).IsSuccessStatusCode, "deactivate Lee");
        var role = await fx.RoleIdAsync(x.Org, Wrenchwell.Modules.Tenancy.Contracts.BaselineRoles.Technician);
        var invited = await R9Calc.OkAsync(await x.AdminA.PostAsync("/api/v1/users", new { fullName = "New Hire " + Hex(4), email = lee.Email, roleId = role, allSites = true, reason = "New hire (QA)" }), "invite with Lee's email");
        var newId = R9Calc.G(invited, "userId")!.Value;
        Assert.NotEqual(lee.Id, newId);
        Assert.Equal(lee.Id.ToString(), (await SigRowsAsync(fx, x.Org, rec)).Single().Split('|')[1]);
        Assert.Equal(0L, await AttestationsOfAsync(x.Org, newId, liveOnly: false));
        Assert.Equal(0L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.record_signature WHERE signer_user_id = @u", ("u", newId)));
        Assert.Equal("verified", await ResultAsync(await VerifyRecAsync(x.AdminA, await SigIdAsync(fx, x.Org, rec, 1)), "verify R-500"));
    }

    [Fact] // REC-24-AC2 (negative): reactivating the old Lee while a live user holds the email is refused (409); an id change is refused by the immutable-key trigger; renaming a user into another live user's email is refused by the unique index
    public async Task REC24_AC2_GivenLiveHolderOfEmail_WhenReactivatingOrRenaming_ThenRefused()
    {
        var x = await OrgAsync(fx, "r15-24a2");
        Now = Day16(8);
        var lee = await SignerAsync(fx, x, "Lee");
        var other = await SignerAsync(fx, x, "Omar");
        var rv = (int)(await UserAsync(x.AdminA, lee.Id))["rowVersion"]!;
        await R9Calc.OkAsync(await x.AdminA.PostAsync($"/api/v1/users/{lee.Id}/deactivate", new { reason = "Left the company (QA)", rowVersion = rv }), "deactivate");
        var role = await fx.RoleIdAsync(x.Org, Wrenchwell.Modules.Tenancy.Contracts.BaselineRoles.Technician);
        await R9Calc.OkAsync(await x.AdminA.PostAsync("/api/v1/users", new { fullName = "New Hire " + Hex(4), email = lee.Email, roleId = role, allSites = true, reason = "New hire (QA)" }), "invite");
        rv = (int)(await UserAsync(x.AdminA, lee.Id))["rowVersion"]!;
        Assert.Equal(HttpStatusCode.Conflict, (await x.AdminA.PostAsync($"/api/v1/users/{lee.Id}/reactivate", new { reason = "Rehired (QA)", rowVersion = rv })).StatusCode);
        var idChange = await fx.AsAppAsync(x.Org, c => R9Calc.TryAsync(c, "UPDATE app.app_user SET id = uuidv7() WHERE id = @u", ("u", other.Id)));
        Assert.True(idChange is not null, "an id change is refused");
        var rename = await fx.AsAppAsync(x.Org, c => R9Calc.TryAsync(c, "UPDATE app.app_user SET email = @e, row_version = row_version + 1 WHERE id = @u", ("e", lee.Email), ("u", other.Id)));
        Assert.True(rename?.SqlState == PostgresErrorCodes.UniqueViolation, $"rename into a live user's email: {rename?.SqlState} {rename?.MessageText}");
    }

    [Fact] // REC-24-AC3 (concurrency): two administrators invite the same new email at the same instant: exactly one live user row holds it
    public async Task REC24_AC3_GivenTwoInvitesAtOnce_WhenRun_ThenOneLiveUser()
    {
        var x = await OrgAsync(fx, "r15-24a3");
        Now = Day16(8);
        var role = await fx.RoleIdAsync(x.Org, Wrenchwell.Modules.Tenancy.Contracts.BaselineRoles.Technician);
        var email = $"twice.{Hex(8)}@{x.O.Org.Code}.test";
        object Body() => new { fullName = "Twice Invited", email, roleId = role, allSites = true, reason = "New hire (QA)" };
        await Task.WhenAll(x.AdminA.PostAsync("/api/v1/users", Body()), x.AdminB.PostAsync("/api/v1/users", Body()));
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.app_user WHERE email_normalized = lower(@e) AND status <> 'deactivated'", ("e", email)));
    }

    [Fact] // REC-24-AC4: the same email invited in Alpha and Bravo gives two independent users; Bravo's administrator reading Alpha's user id gets the random-id 404; control: Alpha reads its own user, 200
    public async Task REC24_AC4_GivenSameEmailInTwoOrganizations_WhenInvited_ThenIndependentAnd404()
    {
        var a = await OrgAsync(fx, "r15-24a4");
        var b = await OrgAsync(fx, "r15-24a4b");
        Now = Day16(8);
        var email = $"shared.{Hex(8)}@example.test";
        var ra = await fx.RoleIdAsync(a.Org, Wrenchwell.Modules.Tenancy.Contracts.BaselineRoles.Technician);
        var rb = await fx.RoleIdAsync(b.Org, Wrenchwell.Modules.Tenancy.Contracts.BaselineRoles.Technician);
        var ida = R9Calc.G(await R9Calc.OkAsync(await a.AdminA.PostAsync("/api/v1/users", new { fullName = "Shared A", email, roleId = ra, allSites = true, reason = "QA" }), "Alpha"), "userId")!.Value;
        var idb = R9Calc.G(await R9Calc.OkAsync(await b.AdminA.PostAsync("/api/v1/users", new { fullName = "Shared B", email, roleId = rb, allSites = true, reason = "QA" }), "Bravo"), "userId")!.Value;
        Assert.NotEqual(ida, idb);
        Assert.Equal(await R15.NotFoundAsync(await b.AdminA.GetAsync($"/api/v1/users/{Guid.CreateVersion7()}"), "random"), await R15.NotFoundAsync(await b.AdminA.GetAsync($"/api/v1/users/{ida}"), "Bravo reads Alpha"));
        Assert.Equal(HttpStatusCode.OK, (await a.AdminA.GetAsync($"/api/v1/users/{ida}")).StatusCode);
    }

    // ============================================================================ REC-25

    [Fact] // REC-25-AC1 (red first): pack on, Marcus without an attestation: Imani assigns "E-record approver" (pack_records.sign) directly and through a team role: both 422 identity_attestation_required, no assignment, one identity.roleassignment.refused row each
    public async Task REC25_AC1_GivenNoAttestation_WhenSigningRoleGranted_Then422AndAudited()
    {
        var (x, role) = await PackOnWithRoleAsync("r15-25a1");
        var marcus = await PlainUserAsync(fx, x, "Marcus");
        var before = await RowsAsync(fx, x.Org, AssignmentRefused);
        await R9Calc.RefusedAsync(await AssignRawAsync(x.AdminA, marcus, role, x.South), 422, AttestationRequired, null, "direct assignment");
        Assert.Equal(0L, await AssignmentsAsync(fx, x.Org, marcus, role));

        // Run 15 R2 (disclosed amendment, F1643): POST /teams with siteId null answers 422 siteId (a team belongs to a site); the team is at South
        var team = R9Calc.Id(await R9Calc.OkAsync(await x.AdminA.PostAsync("/api/v1/teams", new { name = "Quality signers " + Hex(4), description = "QA team", siteId = (Guid?)x.South, rowVersion = (int?)null }), "team"));
        await R9Calc.OkAsync(await x.AdminA.PostAsync($"/api/v1/teams/{team}/members", new { userId = marcus }), "member");
        await R9Calc.RefusedAsync(await R9Calc.OpPostAsync(x.AdminA, $"/api/v1/teams/{team}/roles", new { roleId = role, allSites = false, siteIds = new[] { x.South }, reason = "Team signers (QA)" }), 422,
            AttestationRequired, null, "team role");
        Assert.Equal(0L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.team_role_assignment WHERE team_id = @t", ("t", team)));
        Assert.Equal(before + 2, await RowsAsync(fx, x.Org, AssignmentRefused));
    }

    [Fact] // REC-25-AC2 (red first): Lee records an attestation for Marcus; Imani's assignment succeeds and the user detail shows identityAttestation {methodCode, verifiedOn, verifiedByName}; attestation.recorded is written
    public async Task REC25_AC2_GivenAttestation_WhenRoleGranted_ThenOkAndDetailShowsIt()
    {
        var (x, role) = await PackOnWithRoleAsync("r15-25a2");
        var marcus = await PlainUserAsync(fx, x, "Marcus");
        await AttestAsync(x.AdminB, marcus);
        await R9Calc.OkAsync(await AssignRawAsync(x.AdminA, marcus, role, x.South), "assignment with an attestation");
        Assert.Equal(1L, await AssignmentsAsync(fx, x.Org, marcus, role));
        var att = (await UserAsync(x.AdminA, marcus))["identityAttestation"] as JsonObject;
        Assert.True(att is not null, "the user detail carries identityAttestation");
        Assert.Equal(Method, R9Calc.S(att, "methodCode"));
        Assert.Equal("2027-01-11", R9Calc.S(att, "verifiedOn"));
        Assert.Contains(x.O.Admin2Name, R9Calc.S(att, "verifiedByName") ?? string.Empty, StringComparison.Ordinal);
        Assert.False(string.IsNullOrEmpty(R9Calc.S(att, "status")), "the attestation status is shown");
        Assert.True(await R15.AuditCountAsync(fx, x.Org, AttRecorded) >= 1);
    }

    [Fact] // REC-25-AC3 (red first): Marcus's attestation revoked: his Part 11 signing of an unflagged slot (and of the flagged attested slot) is 403 signature_identity_unverified, nothing stored; a self-attestation is refused and stores nothing
    public async Task REC25_AC3_GivenRevokedAttestation_WhenPart11Signing_ThenIdentityUnverified()
    {
        var w = await Part11Async(fx, "r15-25a3");
        var rec = await SlottedAsync(w.Marcus.Client, w.X, "R-300");
        var flagged = await RecordAsync(w.Marcus.Client, w.X, Attested, "AT-1", new() { ["root_cause"] = "worn seal" });
        var att = await fx.AsAppAsync(w.X.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.user_identity_attestation WHERE user_id = @u AND revoked_at IS NULL", ("u", w.Marcus.Id)));
        await R9Calc.OkAsync(await RevokeAttestationAsync(w.X.AdminB, w.Marcus.Id, att), "Lee revokes");
        Now = Day16(9);
        await R9Calc.RefusedAsync(await SignAsync(fx, w.Marcus, rec, 1, F.Both), 403, IdentityUnverified, null, "unflagged Part 11 slot");
        await R9Calc.RefusedAsync(await SignAsync(fx, w.Marcus, flagged, 1, F.Both), 403, IdentityUnverified, null, "flagged slot");
        Assert.Equal(0L, await SigCountAsync(fx, w.X.Org, rec) + await SigCountAsync(fx, w.X.Org, flagged));
        var self = await AttestRawAsync(w.X.AdminA, w.X.AdminAId);
        Assert.True((int)self.StatusCode is 403 or 409 or 422, $"self-attestation: {(int)self.StatusCode}");
        Assert.Equal(0L, await AttestationsOfAsync(w.X.Org, w.X.AdminAId, liveOnly: false));
    }

    [Fact] // REC-25-AC4 (red first): a signer granted before the pack was switched on (no attestation) is refused at Part 11 and listed on the regulated records settings read; after an attestation she signs
    public async Task REC25_AC4_GivenExistingSignerWithoutAttestation_WhenSigning_ThenRefusedListedThenSigns()
    {
        var w = await Part11Async(fx, "r15-25a4", attest: false);
        var rec = await SlottedAsync(w.Dana.Client, w.X, "R-301");
        Now = Day16(9);
        await R9Calc.RefusedAsync(await SignAsync(fx, w.Dana, rec, 1, F.Both), 403, IdentityUnverified, null, "existing signer, no attestation");
        Assert.Contains(w.Dana.Id.ToString(), (await R9Calc.OkAsync(await w.X.AdminA.GetAsync(R15.Settings), "settings read")).ToJsonString(), StringComparison.Ordinal);
        await AttestAsync(w.X.AdminB, w.Dana.Id);
        Now = Day16(9, 10);
        await SignOkAsync(fx, w.Dana, rec, 1, F.Both);
    }

    [Fact] // REC-25-AC4 (concurrency): a revoke of Marcus's attestation and a grant of the signing role at the same instant never leave a grant made after the committed revoke; a double revoke gives one 409
    public async Task REC25_AC4_GivenRevokeAndGrantAtOnce_WhenRun_ThenNoGrantAfterRevoke()
    {
        var (x, role) = await PackOnWithRoleAsync("r15-25a4c");
        var marcus = await PlainUserAsync(fx, x, "Marcus");
        var att = await AttestAsync(x.AdminB, marcus);
        var results = await Task.WhenAll(RevokeAttestationAsync(x.AdminB, marcus, att), AssignRawAsync(x.AdminA, marcus, role, x.South));
        Assert.True(results[0].IsSuccessStatusCode, $"the revoke: {(int)results[0].StatusCode}");
        Assert.Equal(0L, await fx.CountAsync(x.Org, """
            SELECT count(*) FROM app.role_assignment ra JOIN app.user_identity_attestation a ON a.user_id = ra.user_id
            WHERE ra.user_id = @u AND ra.role_id = @r AND a.id = @a AND a.revoked_at IS NOT NULL AND ra.created_at > a.revoked_at
            """, ("u", marcus), ("r", role), ("a", att)));
        Assert.Equal(HttpStatusCode.Conflict, (await RevokeAttestationAsync(x.AdminB, marcus, att)).StatusCode);
    }

    [Fact] // REC-25-AC5: Nadia (Bravo administrator) reads, records, revokes and lists attestations with Alpha's user and attestation ids: every call the random-id 404, nothing changes; control: Alpha's administrator reads, 200
    public async Task REC25_AC5_GivenBravoAdministrator_WhenUsingAlphaIds_Then404AndControl()
    {
        var (x, _) = await PackOnWithRoleAsync("r15-25a5");
        var (b, _) = await PackOnWithRoleAsync("r15-25a5b");
        var marcus = await PlainUserAsync(fx, x, "Marcus");
        var att = await AttestAsync(x.AdminB, marcus);
        var random = Guid.CreateVersion7();
        var body = await R15.NotFoundAsync(await b.AdminA.GetAsync($"/api/v1/users/{random}/identity-attestations"), "random");
        Assert.Equal(body, await R15.NotFoundAsync(await b.AdminA.GetAsync($"/api/v1/users/{marcus}/identity-attestations"), "Nadia lists"));
        Assert.Equal(body, await R15.NotFoundAsync(await AttestRawAsync(b.AdminB, marcus), "Nadia records"));
        Assert.Equal(body, await R15.NotFoundAsync(await RevokeAttestationAsync(b.AdminB, marcus, att), "Nadia revokes"));
        Assert.Equal(1L, await AttestationsOfAsync(x.Org, marcus));
        Assert.Equal(HttpStatusCode.OK, (await x.AdminA.GetAsync($"/api/v1/users/{marcus}/identity-attestations")).StatusCode);
    }

    // ============================================================================ REC-26 (Should)

    [Fact] // REC-26-AC1 (red first): after switch-on the "Controlled document type" list holds e_signature_certification ("e-signature certification"); the settings read carries certificationLetter, null while no register document of the type exists; no outbound call
    public async Task REC26_AC1_GivenPackOn_WhenRead_ThenTypeExistsAndLetterNull()
    {
        var (x, _) = await PackOnWithRoleAsync("r15-26a1");
        Assert.Equal(1L, await fx.CountAsync(x.Org, """
            SELECT count(*) FROM app.config_list_value v JOIN app.config_list l ON l.id = v.list_id WHERE l.name = 'Controlled document type' AND v.code = 'e_signature_certification'
            """));
        var read = await R9Calc.OkAsync(await x.AdminA.GetAsync(R15.Settings), "settings read");
        Assert.True(read.ToJsonString().Contains("\"certificationLetter\":null", StringComparison.Ordinal) || FindNull(read, "certificationLetter"), "certificationLetter is null: " + read.ToJsonString());
    }

    [Fact] // REC-26-AC2 (isolation): Bravo with the pack off has no e-signature certification value; Alpha's switch-on never adds it to Bravo
    public async Task REC26_AC2_GivenAlphaOnBravoOff_WhenListsRead_ThenBravoHasNone()
    {
        var (x, _) = await PackOnWithRoleAsync("r15-26a2");
        var b = await OrgAsync(fx, "r15-26a2b");
        const string Sql0 = "SELECT count(*) FROM app.config_list_value v JOIN app.config_list l ON l.id = v.list_id WHERE l.name = 'Controlled document type' AND v.code = 'e_signature_certification'";
        Assert.Equal(1L, await fx.CountAsync(x.Org, Sql0));
        Assert.Equal(0L, await fx.CountAsync(b.Org, Sql0));
    }

    private static bool FindNull(JsonNode? n, string key) => n switch
    {
        JsonObject o => (o.ContainsKey(key) && o[key] is null) || o.Any(kv => FindNull(kv.Value, key)),
        JsonArray a => a.Any(i => FindNull(i, key)),
        _ => false,
    };
}
