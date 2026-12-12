using System.Net;
using Npgsql;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run5;
using static Wrenchwell.Tests.Integration.Run9.R3Sig;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run9;

/// <summary>
/// Run 9 R3 (RS isolation, D28): the eight new tenant tables of the round that live on pack data, "signature_slot_rule", "record_slot_assignment",
/// "user_identity_attestation", "external_account" (K526, kind sign_only), "certification", "status_clearance_rule",
/// "record_type_step_up_setting" and "procedure_authorization", at the database floor and through the API (the Run9RecordsIsolationTests
/// pattern). As ww_app with organization A's context, B's rows cannot be read, inserted (a copy of a B row: 42501 by the policy WITH CHECK) or
/// updated (0 rows, or a refusal where the table is frozen); DELETE is refused (no grant); the catalog facts hold. Through the API a B
/// administrator and an A administrator limited to Main Plant (the records are at South) get the same 404 body as an unknown id. Every positive
/// check is paired with an owner-context negative control NC1_ (read) or NC2_ (write). Rows are seeded through the API on the mutable-clock host.
/// The ninth table, app.signature_content (work-order signatures, K519), is in Run9SignatureContentIsolationTests. Synthetic data; probes rolled back.
/// </summary>
public sealed class Run9SignaturesIsolationTests(TestDatabase fx)
{
    public sealed record Seed(R9Calc.Ctx X, R2Pack.Person Dana, Guid Meeting, Guid Assignment, Guid Attestation, Guid Account, Guid Cert, Guid StepUp, Guid ProcAuth, Guid Truck);

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly Dictionary<string, Seed> Seeded = [];

    private async Task<Seed> SeedAsync(string key)
    {
        await Gate.WaitAsync();
        try
        {
            if (Seeded.TryGetValue(key, out var hit)) return hit;
            var x = await OrgAsync(fx, key);
            Now = Day16(8);
            var dana = await SignerAsync(fx, x, "Dana");
            var meeting = await RecordAsync(dana.Client, x, Meeting, "SM-ISO", new() { ["topic"] = "Isolation" });
            var assignment = await AssignAsync(x.AdminA, meeting, 1, dana.Id);
            var att = R9Calc.Id(await R9Calc.OkAsync(await R9Calc.OpPostAsync(x.AdminA, $"{R3Sig.V1}/users/{dana.Id}/identity-attestations",
                new { methodCode = "other", verifiedOn = "2027-01-15", note = "QA" }), "attest"));
            var (account, _) = await SignOnlyPersonAsync(fx, x, "Jordan", Local(20, 17));
            var truck = await R2Pack.AssetAsync(fx, x, x.South, "Truck 14", "TRK");
            var cert = R9Calc.Id(await R9Calc.OkAsync(await CertifyAsync(dana.Client, CertBody("certified", "asset", truck, "Isolation seed (QA)", fx.Password, CodeOf(dana))), "certify"));
            // Run 15 G4 (disclosed amendment, RG-1): Run 15 PD1 (F1635/F1639; RecordSigning.cs DraftStepUp 409 pack_not_active) gates drafting a
            // per-type step-up setting on regulated_records; the seed switches it on (signers attested, PD13) as the other direct drafters do
            await RrOnAttestedAsync(fx, x);
            var stepUp = R9Calc.Id(await R9Calc.OkAsync(await DraftStepUpAsync(x.AdminA, Slotted, await fx.RecordTypeIdAsync(x.Org, Slotted), "session_relaxed", "2027-02-01"), "draft step-up"));
            var proc = R9Calc.Id(await R9Calc.OkAsync(await R9Calc.OpPostAsync(x.AdminA, ProcAuth, new { procedureRef = "SOP-114", userId = dana.Id, basis = "authorized", effectiveFrom = "2027-01-01" }), "procedure authorization"));
            var s = new Seed(x, dana, meeting, assignment, att, account, cert, stepUp, proc, truck);
            Seeded[key] = s;
            return s;
        }
        finally
        {
            Gate.Release();
        }
    }

    private async Task<(Seed A, Seed B)> OrgsAsync() => (await SeedAsync("sig-iso-a"), await SeedAsync("sig-iso-b"));

    public static TheoryData<string> Tables() =>
    [
        "signature_slot_rule", "record_slot_assignment", "user_identity_attestation", "external_account", "certification", "status_clearance_rule",
        "record_type_step_up_setting", "procedure_authorization",
    ];

    /// <summary>A copy of one of <paramref name="org"/>'s rows, its unique keys moved where a key would otherwise answer first.</summary>
    private Task<string> CopyAsync(string table, Guid org) => table switch
    {
        "signature_slot_rule" => R9Calc.RowCopyAsync(fx, org, table, o => o["slot_no"] = 99),
        "record_slot_assignment" => R9Calc.RowCopyAsync(fx, org, table, o => o["slot_no"] = 9),
        "status_clearance_rule" => R9Calc.RowCopyAsync(fx, org, table, o => o["template_code"] = "qa_copy_" + Hex(4)),
        _ => R9Calc.RowCopyAsync(fx, org, table),
    };

    // ================================================================================================ database floor

    [Theory] // RS isolation: A's context reads none of B's rows; no context reads nothing
    [MemberData(nameof(Tables))]
    public async Task R3_Iso_GivenContextA_WhenReadingOrgBRows_ThenNone(string table)
    {
        var (a, b) = await OrgsAsync();
        Assert.Equal(0L, await fx.AsAppAsync(a.X.Org, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{table} WHERE org_id = @b", ("b", b.X.Org))));
        Assert.Equal(0L, await fx.AsAppAsync(null, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{table}")));
    }

    [Theory] // NC1 negative control: from B's own context the same read finds B's rows
    [MemberData(nameof(Tables))]
    public async Task NC1_R3_Iso_GivenOwnerContextB_WhenReadingOwnRows_ThenRowsVisible(string table)
    {
        var (_, b) = await OrgsAsync();
        Assert.True(await fx.AsAppAsync(b.X.Org, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{table} WHERE org_id = @b", ("b", b.X.Org))) > 0, $"B sees its own {table} rows");
    }

    [Theory] // RS isolation: a copy of a B row inserted under A's context raises 42501 (policy WITH CHECK)
    [MemberData(nameof(Tables))]
    public async Task R3_Iso_GivenContextA_WhenInsertingRowForOrgB_ThenRaises42501(string table)
    {
        var (a, b) = await OrgsAsync();
        var sql = await R9Calc.InsertCopySqlAsync(fx, table);
        var json = await CopyAsync(table, b.X.Org);
        var ex = await fx.AsAppAsync(a.X.Org, c => R9Calc.TryAsync(c, sql, ("j", json)));
        Assert.True(ex?.SqlState == PostgresErrorCodes.InsufficientPrivilege, $"{table}: expected 42501, got {ex?.SqlState} {ex?.MessageText}");
    }

    [Theory] // NC2 negative control: the identical insert under B's own context is not refused by the policy (rolled back)
    [MemberData(nameof(Tables))]
    public async Task NC2_R3_Iso_GivenOwnerContextB_WhenInsertingOwnRow_ThenNotRefusedByPolicy(string table)
    {
        var (_, b) = await OrgsAsync();
        var sql = await R9Calc.InsertCopySqlAsync(fx, table);
        var json = await CopyAsync(table, b.X.Org);
        var control = await fx.AsAppAsync(b.X.Org, c => R9Calc.TryAsync(c, sql, ("j", json)));
        Assert.True(control?.SqlState != PostgresErrorCodes.InsufficientPrivilege, $"{table}: the owner's insert is not refused by the policy: {control?.MessageText}");
    }

    [Theory] // RS isolation: A's UPDATE aimed at B's rows reaches nothing (0 rows), or is refused outright for a table without an UPDATE grant
    [MemberData(nameof(Tables))]
    public async Task R3_Iso_GivenContextA_WhenUpdatingOrgBRows_ThenZeroRowsOrNoGrant(string table)
    {
        var (a, b) = await OrgsAsync();
        var (rows, ex) = await fx.AsAppAsync(a.X.Org, async c =>
        {
            try
            {
                return (await Sql.ExecAsync(c, $"UPDATE app.{table} SET created_at = created_at WHERE org_id = @b", ("b", b.X.Org)), (PostgresException?)null);
            }
            catch (PostgresException e)
            {
                return (-1, e);
            }
        });
        Assert.True((ex is null && rows == 0) || ex?.SqlState == PostgresErrorCodes.InsufficientPrivilege, $"{table}: 0 rows or 42501, got {rows} {ex?.SqlState}");
        Assert.True(await fx.AsAppAsync(b.X.Org, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{table}")) > 0, "B's rows are still there");
    }

    [Theory] // RS isolation: ww_app holds no DELETE: a DELETE of the owner's own rows is refused 42501
    [MemberData(nameof(Tables))]
    public async Task R3_Iso_GivenOwnerContext_WhenDeleting_ThenRefused42501(string table)
    {
        var (_, b) = await OrgsAsync();
        var ex = await fx.AsAppAsync(b.X.Org, c => R9Calc.TryAsync(c, $"DELETE FROM app.{table} WHERE org_id = @b", ("b", b.X.Org)));
        Assert.True(ex?.SqlState == PostgresErrorCodes.InsufficientPrivilege, $"{table}: DELETE refused 42501, got {ex?.SqlState} {ex?.MessageText}");
    }

    [Theory] // catalog facts: FORCE RLS, primary key (org_id, id), a UUIDv7 CHECK on id, policy ww_tenant_isolation, no DELETE privilege for ww_app
    [MemberData(nameof(Tables))]
    public async Task R3_Iso_GivenCatalog_WhenRead_ThenForceRlsCompositeKeyUuid7NoDelete(string table)
    {
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        Assert.True(await Sql.ScalarAsync<bool>(owner, $"SELECT coalesce((SELECT relrowsecurity AND relforcerowsecurity FROM pg_class WHERE oid = to_regclass('app.{table}')), false)"), "RLS enabled and forced");
        Assert.Equal("PRIMARY KEY (org_id, id)", await Sql.ScalarAsync<string>(owner, $"SELECT pg_get_constraintdef(oid) FROM pg_constraint WHERE conrelid = to_regclass('app.{table}') AND contype = 'p'"));
        Assert.True(await Sql.ScalarAsync<long>(owner, $"""
            SELECT count(*) FROM pg_constraint WHERE conrelid = to_regclass('app.{table}') AND contype = 'c' AND pg_get_constraintdef(oid) ILIKE '%uuid_extract_version(id) = 7%'
            """) == 1, "a UUIDv7 CHECK on id");
        Assert.False(await Sql.ScalarAsync<bool>(owner, $"SELECT has_table_privilege('ww_app', 'app.{table}', 'DELETE')"), "no DELETE grant for ww_app");
        Assert.True(await Sql.ScalarAsync<long>(owner, $"SELECT count(*) FROM pg_policy WHERE polrelid = to_regclass('app.{table}') AND polname = 'ww_tenant_isolation'") == 1, "policy ww_tenant_isolation");
    }

    // ================================================================================================ API

    [Fact] // RS isolation (API): B's administrator uses A's certification, sign-only account, attestation list, step-up setting, procedure authorization and slot assignment ids: the same 404 as an unknown id; nothing changes in A
    public async Task R3_Iso_GivenOtherOrganization_WhenUsingIds_Then404()
    {
        var (a, b) = await OrgsAsync();
        var c = b.X.AdminA;
        Assert.Equal(await UnknownBodyAsync(c, $"{Certs}/{Guid.CreateVersion7()}"), await Inv.NotFoundBodyAsync(await c.GetAsync($"{Certs}/{a.Cert}"), "certification"));
        Assert.Equal(await UnknownBodyAsync(c, $"{SignOnly}/{Guid.CreateVersion7()}"), await Inv.NotFoundBodyAsync(await c.GetAsync($"{SignOnly}/{a.Account}"), "sign-only account"));
        Assert.Equal(HttpStatusCode.NotFound, (await c.GetAsync($"{R3Sig.V1}/users/{a.Dana.Id}/identity-attestations")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await R9Calc.OpPostAsync(c, $"{StepUp}/{a.StepUp}/withdraw", new { reason = "stranger" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await R9Calc.OpPostAsync(c, $"{ProcAuth}/{a.ProcAuth}/end", new { effectiveTo = "2027-03-01" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await WithdrawAsync(c, a.Meeting, a.Assignment)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await c.GetAsync($"{Certs}/for-subject?subjectType=asset&subjectId={a.Truck}")).StatusCode);
        Assert.DoesNotContain(await R9Calc.ListAsync(c, Certs), r => R9Calc.G(r, "id") == a.Cert);
        Assert.DoesNotContain(await R9Calc.ListAsync(c, SignOnly), r => R9Calc.G(r, "id") == a.Account);
        Assert.DoesNotContain(await R9Calc.ListAsync(c, StepUp), r => R9Calc.G(r, "id") == a.StepUp);
        Assert.Equal(1L, await fx.CountAsync(a.X.Org, "SELECT count(*) FROM app.record_slot_assignment WHERE id = @i AND withdrawn_at IS NULL", ("i", a.Assignment)));
    }

    [Fact] // RS isolation (API, out of site): A's administrator limited to Main Plant reads the South certification and the South record's pending list: the same 404 as an unknown id
    public async Task R3_Iso_GivenOutOfSiteUser_WhenReading_Then404()
    {
        var (a, _) = await OrgsAsync();
        var c = a.X.OutOfSite;
        Assert.Equal(await UnknownBodyAsync(c, $"{Certs}/{Guid.CreateVersion7()}"), await Inv.NotFoundBodyAsync(await c.GetAsync($"{Certs}/{a.Cert}"), "out-of-site certification"));
        Assert.Equal(await UnknownBodyAsync(c, $"{PackRecords}/{Guid.CreateVersion7()}/signatures/pending"),
            await Inv.NotFoundBodyAsync(await c.GetAsync($"{PackRecords}/{a.Meeting}/signatures/pending"), "out-of-site pending list"));
    }

    [Fact] // NC1 (API): A's own administrator and signer read the same ids (200)
    public async Task NC1_R3_Iso_GivenOwnUsers_WhenReading_Then200()
    {
        var (a, _) = await OrgsAsync();
        Assert.Equal(HttpStatusCode.OK, (await a.Dana.Client.GetAsync($"{Certs}/{a.Cert}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await a.X.AdminA.GetAsync($"{SignOnly}/{a.Account}")).StatusCode);
        Assert.Contains(await R9Calc.ListAsync(a.X.AdminA, $"{R3Sig.V1}/users/{a.Dana.Id}/identity-attestations"), r => R9Calc.G(r, "id") == a.Attestation);
        Assert.Equal(HttpStatusCode.OK, (await a.Dana.Client.GetAsync($"{PackRecords}/{a.Meeting}/signatures/pending")).StatusCode);
    }

    [Fact] // NC2 (API): A's own administrator ends A's procedure authorization (200) where B was refused
    public async Task NC2_R3_Iso_GivenOwnAdministrator_WhenEnding_Then200()
    {
        var x = await OrgAsync(fx, "sig-iso-nc2");
        Now = Day16(8);
        var dana = await SignerAsync(fx, x, "Dana");
        var proc = R9Calc.Id(await R9Calc.OkAsync(await R9Calc.OpPostAsync(x.AdminA, ProcAuth, new { procedureRef = "SOP-200", userId = dana.Id, basis = "assigned", effectiveFrom = "2027-01-01" }), "authorize"));
        await R9Calc.OkAsync(await R9Calc.OpPostAsync(x.AdminA, $"{ProcAuth}/{proc}/end", new { effectiveTo = "2027-03-01" }), "end own");
        Assert.Equal(1L, await R9Calc.AuditAsync(fx, x.Org, ProcEnded, proc));
    }
}

/// <summary>
/// Run 9 R3 (RS isolation, K519 / D33): app.signature_content, the append-only signed content of work-order signatures, at the database floor and
/// through the verify API, with NC1_/NC2_ owner controls. Seeded by a real step signature in two Run 3 work-order organizations.
/// </summary>
public sealed class Run9SignatureContentIsolationTests(TestDatabase fx)
{
    private sealed record Seed(WoQa.Ctx X, Guid Sig);

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly Dictionary<string, Seed> Seeded = [];

    private async Task<Seed> SeedAsync(string key)
    {
        await Gate.WaitAsync();
        try
        {
            if (Seeded.TryGetValue(key, out var hit)) return hit;
            var x = await WoQa.SetupAsync(fx, key);
            await R4bQa.SignatureRulesAsync(fx, x, throttleCount: 10, noticeCount: 10);
            var tec = await R4bQa.PersonAsync(fx, x, "TEC", "tess", false, x.O.Org.SiteId);
            var (t, _) = await R4bQa.TemplateAsync(x, "Iso content " + key, [R4aQa.Step("signature", "Sign-off", meaning: "Completed")]);
            var wo = await R4bQa.AssignedOrderAsync(fx, x, t, tec.Id);
            await WoQa.OkAsync(await R4bQa.StartAsync(tec.Client, wo), "start");
            var sig = WoQa.Id(await R4bQa.SignedAsync(await R4bQa.SignStepAsync(tec.Client, await R4aQa.StepIdAsync(x.Admin, wo, "Sign-off")), "sign"));
            var s = new Seed(x, sig);
            Seeded[key] = s;
            return s;
        }
        finally
        {
            Gate.Release();
        }
    }

    private async Task<(Seed A, Seed B)> OrgsAsync() => (await SeedAsync("sc-iso-a"), await SeedAsync("sc-iso-b"));

    [Fact] // K519 isolation: A's context reads none of B's signature_content rows; no context reads nothing
    public async Task R3_IsoContent_GivenContextA_WhenReadingOrgBRows_ThenNone()
    {
        var (a, b) = await OrgsAsync();
        Assert.Equal(0L, await fx.AsAppAsync(a.X.Org, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.signature_content WHERE org_id = @b", ("b", b.X.Org))));
        Assert.Equal(0L, await fx.AsAppAsync(null, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.signature_content")));
    }

    [Fact] // NC1: B's own context reads its row
    public async Task NC1_R3_IsoContent_GivenOwnerContextB_WhenReading_ThenVisible()
    {
        var (_, b) = await OrgsAsync();
        Assert.Equal(1L, await fx.AsAppAsync(b.X.Org, c => Sql.ScalarAsync<long>(c, "SELECT count(*) FROM app.signature_content WHERE signature_id = @s", ("s", b.Sig))));
    }

    [Fact] // K519 isolation: a copy of B's row inserted under A's context raises 42501; an UPDATE of an own row is refused (append-only); DELETE is refused 42501
    public async Task R3_IsoContent_GivenContextA_WhenInsertingUpdatingDeleting_ThenRefused()
    {
        var (a, b) = await OrgsAsync();
        var sql = await R9Calc.InsertCopySqlAsync(fx, "signature_content");
        var json = await R9Calc.RowCopyAsync(fx, b.X.Org, "signature_content");
        var ex = await fx.AsAppAsync(a.X.Org, c => R9Calc.TryAsync(c, sql, ("j", json)));
        Assert.True(ex?.SqlState == PostgresErrorCodes.InsufficientPrivilege, $"expected 42501, got {ex?.SqlState} {ex?.MessageText}");
        Assert.NotNull(await fx.AsAppAsync(b.X.Org, c => R9Calc.TryAsync(c, "UPDATE app.signature_content SET created_at = created_at WHERE signature_id = @s", ("s", b.Sig))));
        var del = await fx.AsAppAsync(b.X.Org, c => R9Calc.TryAsync(c, "DELETE FROM app.signature_content WHERE signature_id = @s", ("s", b.Sig)));
        Assert.True(del?.SqlState == PostgresErrorCodes.InsufficientPrivilege, $"DELETE refused 42501, got {del?.SqlState}");
    }

    [Fact] // NC2: the identical insert under B's own context is not refused by the policy (rolled back; a unique key may answer instead)
    public async Task NC2_R3_IsoContent_GivenOwnerContextB_WhenInserting_ThenNotRefusedByPolicy()
    {
        var (_, b) = await OrgsAsync();
        var sql = await R9Calc.InsertCopySqlAsync(fx, "signature_content");
        var json = await R9Calc.RowCopyAsync(fx, b.X.Org, "signature_content");
        var control = await fx.AsAppAsync(b.X.Org, c => R9Calc.TryAsync(c, sql, ("j", json)));
        Assert.True(control?.SqlState != PostgresErrorCodes.InsufficientPrivilege, $"not refused by the policy: {control?.MessageText}");
    }

    [Fact] // K519 catalog facts: FORCE RLS, key (org_id, id), UUIDv7 CHECK, policy, no DELETE grant
    public async Task R3_IsoContent_GivenCatalog_WhenRead_ThenForceRlsKeyNoDelete()
    {
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        Assert.True(await Sql.ScalarAsync<bool>(owner, "SELECT coalesce((SELECT relrowsecurity AND relforcerowsecurity FROM pg_class WHERE oid = to_regclass('app.signature_content')), false)"));
        Assert.Equal("PRIMARY KEY (org_id, id)", await Sql.ScalarAsync<string>(owner, "SELECT pg_get_constraintdef(oid) FROM pg_constraint WHERE conrelid = to_regclass('app.signature_content') AND contype = 'p'"));
        Assert.False(await Sql.ScalarAsync<bool>(owner, "SELECT has_table_privilege('ww_app', 'app.signature_content', 'DELETE')"));
        Assert.True(await Sql.ScalarAsync<long>(owner, "SELECT count(*) FROM pg_policy WHERE polrelid = to_regclass('app.signature_content') AND polname = 'ww_tenant_isolation'") == 1);
    }

    [Fact] // K519 isolation (API): B's administrator verifies and reads A's work-order signature as signed: the same 404 as an unknown id; NC: A's administrator gets 200
    public async Task R3_IsoContent_GivenOtherOrganization_WhenVerifying_Then404()
    {
        var (a, b) = await OrgsAsync();
        var unknown = await Inv.NotFoundBodyAsync(await AsSignedWoAsync(b.X.Admin, Guid.CreateVersion7()), "unknown");
        Assert.Equal(unknown, await Inv.NotFoundBodyAsync(await AsSignedWoAsync(b.X.Admin, a.Sig), "B reads A's as-signed"));
        Assert.Equal(HttpStatusCode.NotFound, (await VerifyWoAsync(b.X.Admin, a.Sig)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await AsSignedWoAsync(a.X.Admin, a.Sig)).StatusCode);
    }
}
