using System.Net;
using Npgsql;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run2;
using Wrenchwell.Tests.Integration.Run5;
using static Wrenchwell.Tests.Integration.Run9.R4P;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run9;

/// <summary>
/// Run 9 R4, PEN-33 time-limited external read accounts (AC1 to AC7), red first. K526/D36: ONE table app.external_account, R4 adds kind
/// external_read (the spec's external_auditor is replaced); mandatory expiry, at most external_account.max_lifetime_days (14, rule data) after
/// the grant date; view-only role; access ends at role_assignment.effective_to (the end of expires_on in the organization zone), by a sign-in
/// check and by the existing ExternalAccountExpiryJobs; deactivated, never deleted; extension audited with a reason. Scope (sites, record types,
/// record dates) narrows pack records only (core lists follow the role and site rule, PEN-33 Deferred). The entries' 2026-12-01 runs on
/// 2027-02-01 (R4P S1); the record date range 2026-01-01..2026-11-30 and the record dates 2026-06-10 / 2026-12-05 keep the entries' values.
/// "Dana Whitfield (State surveyor)" carries a random suffix. Routes: R4P S5.
/// </summary>
public sealed class R4ExternalAccountTests(TestDatabase fx)
{
    private sealed record Setup(R9Calc.Ctx X, Guid Role, Guid Raceland);

    private async Task<Setup> SetupAsync(string key)
    {
        var x = await OrgAsync(fx, key);
        Now = Feb(1, 9);
        var raceland = await SiteAsync(fx, x, "Raceland", "RC");
        var role = await CustodyQa.CustomRoleAsync(x.AdminA, "External Auditor (view only)", "pack_records.view");
        return new Setup(x, role, raceland);
    }

    private static Dictionary<string, object?> Dana(Setup s, string expiresOn, Guid? role = null, string? email = null) =>
        ExternalBody("Dana Whitfield (State surveyor) " + Hex(4), email ?? $"dana.{Hex(8)}@surveyor.test", role ?? s.Role, [s.X.South], [R2Pack.CorrectiveAction], "2026-01-01", "2026-11-30",
            expiresOn);

    private Task<(Guid Account, R2Pack.Person P)> DanaPersonAsync(Setup s, string expiresOn = "2027-02-12") =>
        ExternalPersonAsync(fx, s.X, "Dana", s.Role, [s.X.South], [R2Pack.CorrectiveAction], "2026-01-01", "2026-11-30", expiresOn);

    private Task<long> UsersByEmailAsync(Guid org, string email) => fx.CountAsync(org, "SELECT count(*) FROM app.app_user WHERE lower(email) = lower(@e)", ("e", email));

    private Task<string> AssignmentEndAsync(Guid org, Guid user) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, """
            SELECT coalesce(string_agg(coalesce(to_char(effective_to AT TIME ZONE 'UTC', 'YYYY-MM-DD"T"HH24:MI"Z"'), 'open'), ','), '') FROM app.role_assignment
            WHERE user_id = @u AND revoked_by IS NULL
            """, ("u", user)));

    private async Task<Guid> InScopeRecordAsync(Setup s, Guid site, string type, string title, int year, int month, int day)
    {
        var fields = type == R2Pack.CorrectiveAction ? R2Pack.CaFields() : new Dictionary<string, object?> { ["injured_party_name"] = "Pat Lemaire", ["severity"] = "minor" };
        var id = R9Calc.Id(await R2Pack.CreateOkAsync(s.X.AdminA, R2Pack.RecordBody(type, site, title, fields), $"record {title}"));
        await RecordDateAsync(fx, id, year, month, day);
        return id;
    }

    // ============================================================================ AC1

    [Fact] // PEN-33-AC1: on 2027-02-01 the administrator creates Dana (Houma, corrective_action, 2026-01-01..2026-11-30, expires 2027-02-12): the user is invited, one external_read row and one role assignment ending 2027-02-13 00:00 Chicago (06:00 UTC); identity.externalaccount.created, user.invited and role_assignment.granted written
    public async Task PEN33_AC1_GivenViewOnlyRole_WhenCreated_ThenInvitedOneRowAssignmentEndsNextMidnight()
    {
        var s = await SetupAsync("p33-ac1");
        var created = await R9Calc.OkAsync(await CreateExternalAsync(s.X.AdminA, Dana(s, "2027-02-12")), "create Dana");
        var account = R9Calc.Id(created);
        var user = R9Calc.G(created, "userId") ?? Guid.Empty;
        Assert.Equal("invited", await UserStatusAsync(fx, s.X.Org, user));
        Assert.Equal("external_read|active|0", await AccountRowAsync(fx, s.X.Org, account));
        Assert.Equal(1L, await fx.CountAsync(s.X.Org, "SELECT count(*) FROM app.external_account WHERE user_id = @u", ("u", user)));
        Assert.Equal("2027-02-13T06:00Z", await AssignmentEndAsync(s.X.Org, user));
        Assert.Equal(1L, await AuditAsync(fx, s.X.Org, ExtCreated, account));
        Assert.Equal(1L, await AuditAsync(fx, s.X.Org, "user.invited", user));
        Assert.True(await AuditNamingAsync(fx, s.X.Org, "role_assignment.granted", user) >= 1, "role_assignment.granted");

        var view = await ExternalAsync(s.X.AdminA, account);
        Assert.Equal(("external_read", "2027-02-12", "2026-01-01", "2026-11-30"), (R9Calc.S(view, "kind"), R9Calc.S(view, "expiresOn"), R9Calc.S(view, "dateFrom"), R9Calc.S(view, "dateTo")));
        Assert.Contains(R2Pack.CorrectiveAction, view["recordTypeCodes"]!.ToJsonString(), StringComparison.Ordinal);
        Assert.Contains(s.X.South.ToString(), view["siteIds"]!.ToJsonString(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // PEN-33-AC1 (same transaction): with identity.externalaccount.created refused by the database nothing is created (no user, no account, no assignment)
    public async Task PEN33_AC1_GivenAuditRefused_WhenCreated_ThenNothingCreated()
    {
        var s = await SetupAsync("p33-ac1tx");
        var email = $"dana.{Hex(8)}@surveyor.test";
        var res = await R9Calc.WithAuditRefusedAsync(fx, s.X.Org, ExtCreated, () => CreateExternalAsync(s.X.AdminA, Dana(s, "2027-02-12", email: email)));
        Assert.False(res.IsSuccessStatusCode, $"create with its audit refused: {(int)res.StatusCode}");
        Assert.Equal(0L, await UsersByEmailAsync(s.X.Org, email));
        Assert.Equal(0L, await fx.CountAsync(s.X.Org, "SELECT count(*) FROM app.external_account"));
    }

    // ============================================================================ AC2

    [Fact] // PEN-33-AC2: on 2027-02-01 expires 2027-02-16 answers 422 external_account_lifetime_exceeded "... The latest allowed date is 2027-02-15." and 2027-02-15 is accepted; nothing created by the refusal
    public async Task PEN33_AC2_GivenFifteenDays_WhenCreated_Then422AndFourteenAccepted()
    {
        var s = await SetupAsync("p33-ac2");
        var email = $"dana.{Hex(8)}@surveyor.test";
        await R9Calc.RefusedAsync(await CreateExternalAsync(s.X.AdminA, Dana(s, "2027-02-16", email: email)), 422, LifetimeExceeded,
            "An external account can last at most 14 days. The latest allowed date is 2027-02-15.", "15 days");
        Assert.Equal(0L, await UsersByEmailAsync(s.X.Org, email));
        Assert.Equal(0L, await fx.CountAsync(s.X.Org, "SELECT count(*) FROM app.external_account"));
        await R9Calc.OkAsync(await CreateExternalAsync(s.X.AdminA, Dana(s, "2027-02-15")), "14 days accepted");
    }

    [Theory] // PEN-33-AC2 (read-only): a role holding a verb other than view (edit, export, view_costs, view_internal) answers 422 external_role_not_read_only naming the verb; no user, account or assignment
    [InlineData("work_orders.edit")]
    [InlineData("assets.export")]
    [InlineData("work_orders.view_costs")]
    [InlineData("comments.view_internal")]
    public async Task PEN33_AC2_GivenRoleWithMoreThanView_WhenCreated_Then422Named(string verb)
    {
        var s = await SetupAsync("p33-ac2r-" + verb.Replace('.', '-')[..12]);
        var area = verb.Split('.')[0];
        var role = await CustodyQa.CustomRoleAsync(s.X.AdminA, "Wide external", area + ".view", verb);
        var email = $"dana.{Hex(8)}@surveyor.test";
        await R9Calc.RefusedAsync(await CreateExternalAsync(s.X.AdminA, Dana(s, "2027-02-12", role, email)), 422, RoleNotReadOnly,
            $"An external account can only hold view access. Remove: {verb}.", verb);
        Assert.Equal(0L, await UsersByEmailAsync(s.X.Org, email));
        Assert.Equal(0L, await fx.CountAsync(s.X.Org, "SELECT count(*) FROM app.external_account"));
    }

    [Fact] // PEN-33 design (boundary): no site, an expiry on the grant date, a date range ending before it starts, a missing expiry and no record type answer 422; a planner (users.view, no administer) gets 403; nothing created
    public async Task PEN33_GivenMalformedBodies_WhenCreated_Then422Or403()
    {
        var s = await SetupAsync("p33-bad");
        var noSite = Dana(s, "2027-02-12");
        noSite["siteIds"] = Array.Empty<Guid>();
        var sameDay = Dana(s, "2027-02-01");
        var backwards = Dana(s, "2027-02-12");
        backwards["dateFrom"] = "2026-11-30";
        backwards["dateTo"] = "2026-01-01";
        var noExpiry = Dana(s, "2027-02-12");
        noExpiry["expiresOn"] = null;
        var noTypes = Dana(s, "2027-02-12");
        noTypes["recordTypeCodes"] = Array.Empty<string>();
        foreach (var (name, body) in new[] { ("no site", noSite), ("expiry on the grant date", sameDay), ("dates backwards", backwards), ("no expiry", noExpiry), ("no record type", noTypes) })
            Assert.True((int)(await CreateExternalAsync(s.X.AdminA, body)).StatusCode == 422, name);
        var viewer = await PersonAsync(fx, s.X, "Uma", [], "users.view");
        Assert.Equal(HttpStatusCode.Forbidden, (await CreateExternalAsync(viewer.Client, Dana(s, "2027-02-12"))).StatusCode);
        Assert.Equal(0L, await fx.CountAsync(s.X.Org, "SELECT count(*) FROM app.external_account"));
    }

    // ============================================================================ AC3

    [Fact] // PEN-33-AC3: Dana expires 2027-02-12; before the job, at 06:01 UTC on 02-13 her reads and her sign-in are already refused (at 05:59 UTC still allowed); the job at 06:05 UTC run twice deactivates her once with reason "Account expired on 2027-02-12", ends sessions, writes identity.externalaccount.expired and user.deactivated once; the user row stays
    public async Task PEN33_AC3_GivenExpiry_WhenRoleEndsAndJobRunsTwice_ThenRefusedDeactivatedOnceNeverDeleted()
    {
        var s = await SetupAsync("p33-ac3");
        var rec = await InScopeRecordAsync(s, s.X.South, R2Pack.CorrectiveAction, "CA-0610", 2026, 6, 10);
        var (account, dana) = await DanaPersonAsync(s);

        Now = Utc(2027, 2, 13, 5, 59);
        Assert.Equal(HttpStatusCode.OK, (await dana.Client.GetAsync($"{R2Pack.PackRecords}/{rec}")).StatusCode); // control: still 02-12 in Chicago
        Now = Utc(2027, 2, 13, 6, 1);
        var refused = await dana.Client.GetAsync($"{R2Pack.PackRecords}/{rec}");
        Assert.True(IsRefused(refused.StatusCode), $"after 06:00 UTC the role end date refuses the read: {(int)refused.StatusCode}");
        Assert.False(await CanSignInAsync(fx, s.X, dana), "the sign-in check refuses an account past its expiry");

        await R3Sig.ExpiryJobAsync(s.X.Org, Utc(2027, 2, 13, 6, 5));
        await R3Sig.ExpiryJobAsync(s.X.Org, Utc(2027, 2, 13, 6, 10));
        Assert.Equal("external_read|expired|0", await AccountRowAsync(fx, s.X.Org, account));
        Assert.Equal("deactivated", await UserStatusAsync(fx, s.X.Org, dana.Id));
        Assert.Equal(0L, await fx.CountAsync(s.X.Org, "SELECT count(*) FROM app.session WHERE user_id = @u AND ended_at IS NULL", ("u", dana.Id)));
        Assert.Equal(1L, await AuditAsync(fx, s.X.Org, ExtExpired, account));
        Assert.Equal(1L, await AuditAsync(fx, s.X.Org, UserDeactivated, dana.Id));
        Assert.Contains("Account expired on 2027-02-12", await AuditTextAsync(fx, s.X.Org, UserDeactivated, dana.Id), StringComparison.Ordinal);
        Assert.Equal(1L, await fx.CountAsync(s.X.Org, "SELECT count(*) FROM app.app_user WHERE id = @u", ("u", dana.Id)));
        Assert.False(await CanSignInAsync(fx, s.X, dana));
    }

    [Fact] // PEN-33-AC3 control: before the expiry the job changes nothing
    public async Task PEN33_AC3_Control_GivenActiveAccount_WhenJobRunsBeforeExpiry_ThenUnchanged()
    {
        var s = await SetupAsync("p33-ac3c");
        var (account, dana) = await DanaPersonAsync(s);
        await R3Sig.ExpiryJobAsync(s.X.Org, Utc(2027, 2, 13, 5, 55));
        Assert.Equal("external_read|active|0", await AccountRowAsync(fx, s.X.Org, account));
        Assert.Equal("active", await UserStatusAsync(fx, s.X.Org, dana.Id));
    }

    // ============================================================================ AC4

    [Fact] // PEN-33-AC4: on 2027-02-10 the extension to 2027-02-20 with "Surveyor visit moved" is stored on the same account and user (old 02-12, new 02-20, reason) and the assignment end moves to 02-21 06:00 UTC; 2027-03-02 answers 422 (latest 2027-02-24) and a blank reason 422 reason_required; after expiry an extension reactivates the same user
    public async Task PEN33_AC4_GivenActiveAccount_WhenExtended_ThenAuditedSameUserAndLimits()
    {
        var s = await SetupAsync("p33-ac4");
        var (account, dana) = await DanaPersonAsync(s);
        Now = Feb(10, 9);
        await R9Calc.OkAsync(await ExtendAsync(s.X.AdminA, account, "2027-02-20", "Surveyor visit moved"), "extend to 02-20");
        Assert.Equal("external_read|active|1", await AccountRowAsync(fx, s.X.Org, account));
        Assert.Equal(dana.Id, R9Calc.G(await ExternalAsync(s.X.AdminA, account), "userId"));
        var text = await AuditTextAsync(fx, s.X.Org, ExtExtended, account);
        Assert.Contains("2027-02-12", text, StringComparison.Ordinal);
        Assert.Contains("2027-02-20", text, StringComparison.Ordinal);
        Assert.Contains("Surveyor visit moved", text, StringComparison.Ordinal);
        Assert.Equal("2027-02-21T06:00Z", await AssignmentEndAsync(s.X.Org, dana.Id));

        await R9Calc.RefusedAsync(await ExtendAsync(s.X.AdminA, account, "2027-03-02", "Surveyor visit moved again"), 422, LifetimeExceeded, "The latest allowed date is 2027-02-24.", "20 days");
        await R9Calc.RefusedAsync(await ExtendAsync(s.X.AdminA, account, "2027-02-22", "  "), 422, ReasonRequired, null, "blank reason");
        Assert.Equal(422, (int)(await ExtendAsync(s.X.AdminA, account, "2027-02-18", "Earlier date (QA)")).StatusCode); // the new date must be later
        Assert.Equal("external_read|active|1", await AccountRowAsync(fx, s.X.Org, account));

        await R3Sig.ExpiryJobAsync(s.X.Org, Utc(2027, 2, 21, 6, 5));
        Assert.Equal("deactivated", await UserStatusAsync(fx, s.X.Org, dana.Id));
        Now = Feb(21, 10);
        await R9Calc.OkAsync(await ExtendAsync(s.X.AdminA, account, "2027-03-01", "Second visit booked"), "extend after expiry");
        Assert.Equal("active", await UserStatusAsync(fx, s.X.Org, dana.Id));
        Assert.Equal(1L, await AuditAsync(fx, s.X.Org, UserReactivated, dana.Id));
        Assert.Equal(1L, await fx.CountAsync(s.X.Org, "SELECT count(*) FROM app.external_account WHERE user_id = @u", ("u", dana.Id)));
        Assert.Equal("2027-03-02T06:00Z", await AssignmentEndAsync(s.X.Org, dana.Id));
    }

    [Fact] // PEN-33 design: the grant API refuses a further role assignment for a user with an external account (422); no assignment row is added
    public async Task PEN33_GivenExternalUser_WhenAnotherRoleGranted_Then422()
    {
        var s = await SetupAsync("p33-grant");
        var (_, dana) = await DanaPersonAsync(s);
        var other = await CustodyQa.CustomRoleAsync(s.X.AdminA, "Assets viewer", "assets.view");
        var res = await s.X.AdminA.PostAsync($"{V1}/users/{dana.Id}/role-assignments", new { roleId = other, allSites = false, siteIds = new[] { s.X.South }, reason = "Wider access (QA)" });
        Assert.True((int)res.StatusCode == 422, $"a further grant: {(int)res.StatusCode} {await TextAsync(res)}");
        Assert.Equal(1L, await fx.CountAsync(s.X.Org, "SELECT count(*) FROM app.role_assignment WHERE user_id = @u AND revoked_by IS NULL", ("u", dana.Id)));
    }

    // ============================================================================ AC5

    [Fact] // PEN-33-AC5: the job and an extension to 2027-02-14 start in the same second: either the extension wins (the job skips) or the job wins and the extension reactivates (or loses with 409 concurrent_update); always one user row, one account row and a consistent audit sequence
    public async Task PEN33_AC5_GivenJobAndExtensionTogether_WhenEitherWins_ThenConsistent()
    {
        var s = await SetupAsync("p33-ac5");
        var (account, dana) = await DanaPersonAsync(s);
        var at = Utc(2027, 2, 13, 6, 5);
        Now = at;
        var rv = (int)(await ExternalAsync(s.X.AdminA, account))["rowVersion"]!;
        var job = R3Sig.ExpiryJobAsync(s.X.Org, at);
        var extend = ExtendAsync(s.X.AdminA, account, "2027-02-14", "Surveyor delayed by weather", rv);
        await Task.WhenAll(job, extend);
        var res = await extend;

        Assert.Equal(1L, await fx.CountAsync(s.X.Org, "SELECT count(*) FROM app.app_user WHERE id = @u", ("u", dana.Id)));
        Assert.Equal(1L, await fx.CountAsync(s.X.Org, "SELECT count(*) FROM app.external_account WHERE user_id = @u", ("u", dana.Id)));
        var expired = await AuditAsync(fx, s.X.Org, ExtExpired, account);
        var extended = await AuditAsync(fx, s.X.Org, ExtExtended, account);
        if (res.IsSuccessStatusCode)
        {
            Assert.Equal(1L, extended);
            Assert.Equal("active", await UserStatusAsync(fx, s.X.Org, dana.Id));
            Assert.Equal("2027-02-14", R9Calc.S(await ExternalAsync(s.X.AdminA, account), "expiresOn"));
            Assert.Equal(expired, await AuditAsync(fx, s.X.Org, UserReactivated, dana.Id)); // the job went first only if a reactivation followed
        }
        else
        {
            await R9Calc.RefusedAsync(res, 409, ConcurrentUpdate, null, "the extension lost the row version");
            Assert.Equal((0L, 1L), (extended, expired));
            Assert.Equal("deactivated", await UserStatusAsync(fx, s.X.Org, dana.Id));
        }
    }

    // ============================================================================ AC6

    [Fact] // PEN-33-AC6: Dana (Houma, corrective_action, 2026-01-01..2026-11-30) reads a Raceland record, a safety incident, a corrective action of 2026-12-05 and one of 2026-06-10: only the last answers 200, the others the unknown-id 404; her list holds only it; any write is 403; B's administrator gets 404 for Dana's account
    public async Task PEN33_AC6_GivenScopedAccount_WhenReading_ThenOnlyInScopeRecord()
    {
        var s = await SetupAsync("p33-ac6");
        var inScope = await InScopeRecordAsync(s, s.X.South, R2Pack.CorrectiveAction, "CA-0610", 2026, 6, 10);
        var raceland = await InScopeRecordAsync(s, s.Raceland, R2Pack.CorrectiveAction, "CA-RC-0610", 2026, 6, 10);
        var incident = await InScopeRecordAsync(s, s.X.South, SafetyIncident, "SI-0610", 2026, 6, 10);
        var late = await InScopeRecordAsync(s, s.X.South, R2Pack.CorrectiveAction, "CA-1205", 2026, 12, 5);
        var (account, dana) = await DanaPersonAsync(s);

        Assert.Equal(HttpStatusCode.OK, (await dana.Client.GetAsync($"{R2Pack.PackRecords}/{inScope}")).StatusCode); // negative control
        var unknown = await R2Pack.UnknownRecordBodyAsync(dana.Client);
        foreach (var (what, id) in new[] { ("Raceland", raceland), ("safety incident", incident), ("2026-12-05", late) })
            Assert.Equal(unknown, await Inv.NotFoundBodyAsync(await dana.Client.GetAsync($"{R2Pack.PackRecords}/{id}"), what));
        Assert.Equal([inScope], (await R9Calc.ListAsync(dana.Client, R2Pack.PackRecords)).Select(R9Calc.Id).ToArray());

        var seen = await R2Pack.GetAsync(dana.Client, inScope);
        Assert.Equal(HttpStatusCode.Forbidden, (await R2Pack.PatchAsync(dana.Client, inScope, new() { ["cause"] = "edited by a surveyor" }, R2Pack.RowVersion(seen))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await R2Pack.CreateAsync(dana.Client, R2Pack.RecordBody(R2Pack.CorrectiveAction, s.X.South, "CA-EXT", R2Pack.CaFields()))).StatusCode);

        var b = await SetupAsync("p33-ac6b");
        Assert.Equal(await Inv.NotFoundBodyAsync(await b.X.AdminA.GetAsync($"{External}/{Guid.CreateVersion7()}"), "unknown"),
            await Inv.NotFoundBodyAsync(await b.X.AdminA.GetAsync($"{External}/{account}"), "B reads Dana's account"));
        Assert.DoesNotContain(await R9Calc.ListAsync(b.X.AdminA, External), r => R9Calc.Id(r) == account);
        Assert.Equal(HttpStatusCode.NotFound, (await ExtendAsync(b.X.AdminA, account, "2027-02-14", "stranger", 1)).StatusCode);
    }

    // ============================================================================ AC7

    [Fact] // PEN-33-AC7: an expired and deactivated account cannot be deleted by the application role (42501) nor by the superuser (tg_reject_delete); it stays listed with status expired and its user stays
    public async Task PEN33_AC7_GivenExpiredAccount_WhenDeleted_ThenRefusedAndListed()
    {
        var s = await SetupAsync("p33-ac7");
        var (account, dana) = await DanaPersonAsync(s);
        await R3Sig.ExpiryJobAsync(s.X.Org, Utc(2027, 2, 13, 6, 5));
        var appDelete = await fx.AsAppAsync(s.X.Org, c => R9Calc.TryAsync(c, "DELETE FROM app.external_account WHERE id = @a", ("a", account)));
        Assert.True(appDelete?.SqlState == PostgresErrorCodes.InsufficientPrivilege, $"ww_app DELETE: {appDelete?.SqlState}");
        await using (var super = await fx.OpenAsync(DbRole.Super))
        {
            await using var tx = await super.BeginTransactionAsync();
            var ex = await R9Calc.TryAsync(super, "DELETE FROM app.external_account WHERE id = @a", ("a", account));
            Assert.True(ex is not null, "a DELETE past the grants is refused by tg_reject_delete");
            await tx.RollbackAsync();
        }

        var listed = (await R9Calc.ListAsync(s.X.AdminA, External)).SingleOrDefault(r => R9Calc.Id(r) == account);
        Assert.True(listed is not null, "the expired account is listed");
        Assert.Equal("expired", R9Calc.S(listed, "status"));
        Assert.Equal("deactivated", await UserStatusAsync(fx, s.X.Org, dana.Id));
    }
}
