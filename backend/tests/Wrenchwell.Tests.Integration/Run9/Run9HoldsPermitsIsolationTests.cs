using System.Net;
using Npgsql;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run5;
using static Wrenchwell.Tests.Integration.Run9.R5;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run9;

/// <summary>
/// Run 9 R5 (RS isolation, D28; PEN-34-AC8, PEN-35-AC7, PEN-36-AC4, PEN-37-AC7, PEN-38-AC7, PEN-31-AC9 organization B): the seven new tenant
/// tables of M099, "permit_template_version", "permit_link", "document_link", "document_pin", "controlled_document", "hold" and
/// "hold_acknowledgment", at the database floor and through the API, plus the polymorphic targets (hold.target_id, document_link.target_id,
/// work_order_permit.subject_id) which must refuse another organization's ids. As ww_app with organization A's context, B's rows cannot be read,
/// inserted (a copy of a B row: 42501 by the policy WITH CHECK, enforced before other constraints) or updated (0 rows); DELETE is refused (no
/// grant); the catalog facts hold. Through the API a B administrator and an A administrator limited to Main Plant (the rows are at South) get
/// the same 404 body as an unknown id and lists never include the rows. Every positive check is paired with an owner-context negative control
/// NC1_ (read) or NC2_ (write). Rows are seeded through the API on the mutable-clock host (test_pack on, 2027-01 Chicago). Synthetic data.
/// </summary>
public sealed class Run9HoldsPermitsIsolationTests(TestDatabase fx)
{
    public sealed record Seed(R9Calc.Ctx X, Guid Template, Guid Version, Guid Permit, Guid Pump, Guid Order, Guid Doc, Guid Pin, Guid Register, Guid Hold, Guid Idle, string PumpCode);

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly Dictionary<string, Seed> Seeded = [];

    private async Task<Seed> SeedAsync(string key)
    {
        await Gate.WaitAsync();
        try
        {
            if (Seeded.TryGetValue(key, out var hit)) return hit;
            var x = await R2Pack.OrgAsync(fx, key);
            Now = R4P.Jan(11, 9);
            var (template, _) = await TemplateAsync(x.AdminA, "Hot work");
            var version = await PublishedVersionAsync(x.AdminA, template, VersionBody(480));
            var pump = await R2Pack.AssetAsync(fx, x, x.South, "PUMP-12", "PUMP");
            var wo = await OrderAsync(fx, x);
            var permit = R9Calc.Id(await R9Calc.OkAsync(await SubjectPermitAsync(x.AdminA, version, "asset", pump, "P-77"), "permit P-77"));
            await R9Calc.OkAsync(await R9Calc.OpPostAsync(x.AdminA, $"{Permits}/{permit}/links", new { targetKind = "work_order", targetId = wo, linkKind = "covers" }), "permit link");
            var doc = await DocumentAsync(fx, x, pump, "Pump P-12 lockout procedure");
            var loc = await fx.LocationAsync(x.Org, x.South, "Boiler room " + Hex(4));
            await R9Calc.OkAsync(await LinkAsync(x.AdminA, doc, "location_node", loc), "document link");
            var pin = R9Calc.Id(await R9Calc.OkAsync(await PinAsync(x.AdminA, wo, doc), "pin"));
            var plan = await ListValueAsync(fx, x, "Controlled document type", "plan", "Plan");
            var cd = R9Calc.Id(await R9Calc.OkAsync(await RegisterAsync(x.AdminA, RegisterForm("Emergency evacuation plan", plan, x.South, x.AdminAId, 12, "2027-06-30")), "register"));
            var reason = await ListValueAsync(fx, x, "Hold reason", Sprinkler, "Sprinkler impairment");
            var hold = await HoldAsync(x.AdminA, HoldBody("asset", pump, reason, "Isolation fixture hold"));
            await R9Calc.OkAsync(await R9Calc.OpPostAsync(x.AdminA, $"{Holds}/{hold}/acknowledge", new { }), "acknowledge");
            var idle = await R2Pack.AssetAsync(fx, x, x.South, "RTU-07", "RTU");
            await R9Calc.OkAsync(await StatusAsync(x.AdminA, idle, new() { ["status"] = "mothballed", ["reasonText"] = "Seasonal shutdown", ["mothballIntervalDays"] = 90 }), "mothball");
            var s = new Seed(x, template, version, permit, pump, wo, doc, pin, cd, hold, idle, await ShortCodeAsync(x.AdminA, pump));
            Seeded[key] = s;
            return s;
        }
        finally
        {
            Gate.Release();
        }
    }

    private async Task<(Seed A, Seed B)> OrgsAsync() => (await SeedAsync("ph-iso-a"), await SeedAsync("ph-iso-b"));

    public static TheoryData<string> Tables() =>
        ["permit_template_version", "permit_link", "document_link", "document_pin", "controlled_document", "hold", "hold_acknowledgment"];

    // ================================================================================================ database floor

    [Theory] // RS isolation: A's context reads none of B's rows; no context reads nothing
    [MemberData(nameof(Tables))]
    public async Task R5_Iso_GivenContextA_WhenReadingOrgBRows_ThenNone(string table)
    {
        var (a, b) = await OrgsAsync();
        Assert.Equal(0L, await fx.AsAppAsync(a.X.Org, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{table} WHERE org_id = @b", ("b", b.X.Org))));
        Assert.Equal(0L, await fx.AsAppAsync(null, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{table}")));
    }

    [Theory] // NC1 negative control: from B's own context the same read finds B's rows
    [MemberData(nameof(Tables))]
    public async Task NC1_R5_Iso_GivenOwnerContextB_WhenReadingOwnRows_ThenRowsVisible(string table)
    {
        var (_, b) = await OrgsAsync();
        Assert.True(await fx.AsAppAsync(b.X.Org, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{table} WHERE org_id = @b", ("b", b.X.Org))) > 0, $"B sees its own {table} rows");
    }

    [Theory] // RS isolation: a copy of a B row inserted under A's context raises 42501 (policy WITH CHECK)
    [MemberData(nameof(Tables))]
    public async Task R5_Iso_GivenContextA_WhenInsertingRowForOrgB_ThenRaises42501(string table)
    {
        var (a, b) = await OrgsAsync();
        var sql = await R9Calc.InsertCopySqlAsync(fx, table);
        var json = await R9Calc.RowCopyAsync(fx, b.X.Org, table);
        var ex = await fx.AsAppAsync(a.X.Org, c => R9Calc.TryAsync(c, sql, ("j", json)));
        Assert.True(ex?.SqlState == PostgresErrorCodes.InsufficientPrivilege, $"{table}: expected 42501, got {ex?.SqlState} {ex?.MessageText}");
    }

    [Theory] // NC2 negative control: the identical insert under B's own context is not refused by the policy (rolled back)
    [MemberData(nameof(Tables))]
    public async Task NC2_R5_Iso_GivenOwnerContextB_WhenInsertingOwnRow_ThenNotRefusedByPolicy(string table)
    {
        var (_, b) = await OrgsAsync();
        var sql = await R9Calc.InsertCopySqlAsync(fx, table);
        var json = await R9Calc.RowCopyAsync(fx, b.X.Org, table);
        var control = await fx.AsAppAsync(b.X.Org, c => R9Calc.TryAsync(c, sql, ("j", json)));
        Assert.True(control?.SqlState != PostgresErrorCodes.InsufficientPrivilege, $"{table}: the owner's insert is not refused by the policy: {control?.MessageText}");
    }

    [Theory] // RS isolation: A's UPDATE aimed at B's rows reaches nothing (0 rows)
    [MemberData(nameof(Tables))]
    public async Task R5_Iso_GivenContextA_WhenUpdatingOrgBRows_ThenZeroRows(string table)
    {
        var (a, b) = await OrgsAsync();
        Assert.Equal(0, await fx.AsAppAsync(a.X.Org, c => Sql.ExecAsync(c, $"UPDATE app.{table} SET updated_at = updated_at WHERE org_id = @b", ("b", b.X.Org))));
        Assert.True(await fx.AsAppAsync(b.X.Org, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{table}")) > 0, "B's rows are still there");
    }

    [Theory] // RS never deleted: ww_app holds no DELETE: a DELETE of the owner's own rows is refused 42501
    [MemberData(nameof(Tables))]
    public async Task R5_Iso_GivenOwnerContext_WhenDeleting_ThenRefused42501(string table)
    {
        var (_, b) = await OrgsAsync();
        var ex = await fx.AsAppAsync(b.X.Org, c => R9Calc.TryAsync(c, $"DELETE FROM app.{table} WHERE org_id = @b", ("b", b.X.Org)));
        Assert.True(ex?.SqlState == PostgresErrorCodes.InsufficientPrivilege, $"{table}: DELETE refused 42501, got {ex?.SqlState} {ex?.MessageText}");
    }

    [Theory] // catalog facts: FORCE RLS, primary key (org_id, id), a UUIDv7 CHECK on id, policy ww_tenant_isolation, no DELETE privilege, tg_reject_delete and tg_bump_row_version
    [MemberData(nameof(Tables))]
    public async Task R5_Iso_GivenCatalog_WhenRead_ThenForceRlsCompositeKeyUuid7NoDelete(string table)
    {
        await using var owner = await fx.OpenAsync(DbRole.Owner);
        Assert.True(await Sql.ScalarAsync<bool>(owner, $"SELECT coalesce((SELECT relrowsecurity AND relforcerowsecurity FROM pg_class WHERE oid = to_regclass('app.{table}')), false)"), "RLS enabled and forced");
        Assert.Equal("PRIMARY KEY (org_id, id)", await Sql.ScalarAsync<string>(owner, $"SELECT pg_get_constraintdef(oid) FROM pg_constraint WHERE conrelid = to_regclass('app.{table}') AND contype = 'p'"));
        Assert.True(await Sql.ScalarAsync<long>(owner, $"""
            SELECT count(*) FROM pg_constraint WHERE conrelid = to_regclass('app.{table}') AND contype = 'c' AND pg_get_constraintdef(oid) ILIKE '%uuid_extract_version(id) = 7%'
            """) == 1, "a UUIDv7 CHECK on id");
        Assert.False(await Sql.ScalarAsync<bool>(owner, $"SELECT has_table_privilege('ww_app', 'app.{table}', 'DELETE')"), "no DELETE grant for ww_app");
        Assert.True(await Sql.ScalarAsync<long>(owner, $"SELECT count(*) FROM pg_policy WHERE polrelid = to_regclass('app.{table}') AND polname = 'ww_tenant_isolation'") == 1, "policy ww_tenant_isolation");
        Assert.Equal(2L, await Sql.ScalarAsync<long>(owner, $"SELECT count(*) FROM pg_trigger WHERE tgrelid = to_regclass('app.{table}') AND tgname IN ('tg_reject_delete', 'tg_bump_row_version')"));
    }

    // ================================================================================================ polymorphic targets

    public static TheoryData<string, string, string> Targets() => new()
    {
        { "hold", "target_id", "true" }, { "document_link", "target_id", "target_kind = 'location_node'" }, { "work_order_permit", "subject_id", "subject_id IS NOT NULL" },
    };

    [Theory] // RS isolation (polymorphic keys, D17/D16/D15): a copy of A's own row naming B's asset or location is refused (check trigger or composite key)
    [MemberData(nameof(Targets))]
    public async Task R5_Iso_GivenOwnRowNamingOrgBTarget_WhenInserted_ThenRefused(string table, string column, string where)
    {
        var (a, b) = await OrgsAsync();
        var foreign = table == "document_link" ? await fx.AsAppAsync(b.X.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT target_id FROM app.document_link LIMIT 1")) : b.Pump;
        var sql = await R9Calc.InsertCopySqlAsync(fx, table);
        var json = await R9Calc.RowCopyAsync(fx, a.X.Org, table, o =>
        {
            o[column] = foreign.ToString();
            if (table == "document_link") o["ended_at"] = "2027-01-12T00:00:00+00:00";
        }, where);
        var ex = await fx.AsAppAsync(a.X.Org, c => R9Calc.TryAsync(c, sql, ("j", json)));
        Assert.True(ex is not null && ex.SqlState != PostgresErrorCodes.InsufficientPrivilege, $"{table}.{column} naming B's id: expected a key or trigger refusal, got {ex?.SqlState} {ex?.MessageText}");
    }

    [Theory] // NC2 control: the same copy naming A's own target is accepted (rolled back)
    [MemberData(nameof(Targets))]
    public async Task NC2_R5_Iso_GivenOwnRowNamingOwnTarget_WhenInserted_ThenAccepted(string table, string column, string where)
    {
        var (a, _) = await OrgsAsync();
        var sql = await R9Calc.InsertCopySqlAsync(fx, table);
        var json = await R9Calc.RowCopyAsync(fx, a.X.Org, table, o =>
        {
            if (table == "document_link") o["ended_at"] = "2027-01-12T00:00:00+00:00";
            if (table == "work_order_permit") o["permit_number"] = "P-COPY";
        }, where);
        var ex = await fx.AsAppAsync(a.X.Org, c => R9Calc.TryAsync(c, sql, ("j", json)));
        Assert.True(ex is null, $"{table}.{column} own target: {ex?.SqlState} {ex?.MessageText}");
    }

    // ================================================================================================ API

    private static async Task SameAsUnknownAsync(ApiClient c, string pathWithId, string unknownPath, string what) =>
        Assert.Equal(await Inv.NotFoundBodyAsync(await c.GetAsync(unknownPath), "unknown " + what), await Inv.NotFoundBodyAsync(await c.GetAsync(pathWithId), what));

    private static async Task AssertHiddenAsync(ApiClient c, Seed a, bool sameOrganization)
    {
        var u = Guid.CreateVersion7();
        await SameAsUnknownAsync(c, $"{Permits}/{a.Permit}", $"{Permits}/{u}", "permit");
        await SameAsUnknownAsync(c, $"{PermitStatus}?subjectKind=asset&subjectId={a.Pump}", $"{PermitStatus}?subjectKind=asset&subjectId={u}", "permit status");
        await SameAsUnknownAsync(c, $"{Documents}/{a.Doc}", $"{Documents}/{u}", "document");
        await SameAsUnknownAsync(c, $"{Controlled}/{a.Register}", $"{Controlled}/{u}", "register row");
        await SameAsUnknownAsync(c, $"{Holds}/{a.Hold}", $"{Holds}/{u}", "hold");
        await SameAsUnknownAsync(c, $"{ApiV1}/work-orders/{a.Order}/documents", $"{ApiV1}/work-orders/{u}/documents", "pins of the order");
        await SameAsUnknownAsync(c, $"{ApiV1}/assets/{a.Idle}", $"{ApiV1}/assets/{u}", "mothballed asset");
        // short codes are per organization (uq_asset_short_code per org_id): another organization may hold its own asset with the same code, so the
        // scan never resolves to A's asset and never carries A's hold (any status); within A's organization the out-of-site caller gets 404
        var scan = await ScanAsync(c, a.PumpCode);
        var scanned = await scan.Content.ReadAsStringAsync();
        Assert.True(scan.StatusCode == HttpStatusCode.NotFound || !scanned.Contains(a.Pump.ToString(), StringComparison.OrdinalIgnoreCase),
            $"the scan of {a.PumpCode} resolves to A's asset: {(int)scan.StatusCode} {scanned}");
        Assert.DoesNotContain(a.Hold.ToString(), scanned, StringComparison.OrdinalIgnoreCase);
        if (sameOrganization) Assert.Equal(HttpStatusCode.NotFound, scan.StatusCode);
        foreach (var (list, id) in new[] { (Holds, a.Hold), (Controlled, a.Register), ($"{ApiV1}/assets/idle", a.Idle), ($"{Holds}?state=active", a.Hold) })
        {
            var res = await c.GetAsync(list);
            Assert.DoesNotContain(id.ToString(), await res.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact] // PEN-34-AC8 / PEN-35-AC7 / PEN-36-AC4 / PEN-37-AC7 / PEN-38-AC7: B's administrator uses A's permit, status, document, register, hold, pins, idle asset and QR ids: the unknown-id 404 each time; lists never include them
    public async Task R5_Iso_GivenOtherOrganization_WhenUsingIds_Then404()
    {
        var (a, b) = await OrgsAsync();
        await AssertHiddenAsync(b.X.AdminA, a, sameOrganization: false);
        await SameAsUnknownAsync(b.X.AdminA, $"{PermitVersions}/{a.Version}", $"{PermitVersions}/{Guid.CreateVersion7()}", "template version");
    }

    [Fact] // the same for A's administrator limited to Main Plant (the rows are at South): 404 and absent from lists
    public async Task R5_Iso_GivenOutOfSiteUser_WhenUsingSouthIds_Then404()
    {
        var (a, _) = await OrgsAsync();
        await AssertHiddenAsync(a.X.OutOfSite, a, sameOrganization: true);
    }

    [Fact] // PEN-31-AC9 / PEN-37: B's administrator restoring or acknowledging A's hold gets the unknown-id 404 and nothing changes
    public async Task R5_Iso_GivenOtherOrganization_WhenWritingHold_Then404NothingChanges()
    {
        var (a, b) = await OrgsAsync();
        var u = Guid.CreateVersion7();
        Assert.Equal(await Inv.NotFoundBodyAsync(await RestoreAsync(b.X.AdminA, u), "unknown"), await Inv.NotFoundBodyAsync(await RestoreAsync(b.X.AdminA, a.Hold), "restore A's hold"));
        Assert.Equal(await Inv.NotFoundBodyAsync(await R9Calc.OpPostAsync(b.X.AdminA, $"{Holds}/{u}/acknowledge", new { }), "unknown"),
            await Inv.NotFoundBodyAsync(await R9Calc.OpPostAsync(b.X.AdminA, $"{Holds}/{a.Hold}/acknowledge", new { }), "acknowledge A's hold"));
        Assert.Equal("active", await HoldStateAsync(fx, a.X.Org, a.Hold));
        Assert.Equal(1L, await fx.CountAsync(a.X.Org, "SELECT count(*) FROM app.hold_acknowledgment WHERE hold_id = @h", ("h", a.Hold)));
    }

    [Fact] // NC1 (API): A's own administrator reads the same ids (200) and sees them in the lists
    public async Task NC1_R5_Iso_GivenOwnAdministrator_WhenReading_Then200()
    {
        var (a, _) = await OrgsAsync();
        var c = a.X.AdminA;
        foreach (var path in new[] { $"{Permits}/{a.Permit}", $"{PermitVersions}/{a.Version}", $"{PermitStatus}?subjectKind=asset&subjectId={a.Pump}", $"{Documents}/{a.Doc}", $"{Controlled}/{a.Register}", $"{Holds}/{a.Hold}", $"{ApiV1}/work-orders/{a.Order}/documents" })
            Assert.True((await c.GetAsync(path)).StatusCode == HttpStatusCode.OK, $"own administrator reads {path}");
        Assert.Contains(a.Hold.ToString(), await (await c.GetAsync(Holds)).Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
        Assert.Contains(a.Idle.ToString(), await (await c.GetAsync($"{ApiV1}/assets/idle")).Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(HttpStatusCode.OK, (await ScanAsync(c, a.PumpCode)).StatusCode);
    }

    [Fact] // NC2 (API): an own administrator's write succeeds where B was refused (restore a hold of its own organization)
    public async Task NC2_R5_Iso_GivenOwnAdministrator_WhenRestoring_Then200()
    {
        var x = await R2Pack.OrgAsync(fx, "ph-iso-nc2");
        Now = R4P.Jan(11, 9);
        var pump = await R2Pack.AssetAsync(fx, x, x.South, "PUMP-12", "PUMP");
        var reason = await ListValueAsync(fx, x, "Hold reason", Sprinkler, "Sprinkler impairment");
        var hold = await HoldAsync(x.AdminA, HoldBody("asset", pump, reason, "own write"));
        await R9Calc.OkAsync(await RestoreAsync(x.AdminA, hold), "restore own hold");
        Assert.Equal(1L, await AuditAsync(fx, x.Org, HoldRestored, hold));
    }
}
