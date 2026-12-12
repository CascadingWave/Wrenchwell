using System.Net;
using Npgsql;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run5;
using static Wrenchwell.Tests.Integration.Run9.R6Q;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run9;

/// <summary>
/// Run 9 R6 (RS isolation, D28; PEN-41-AC4, PEN-42-AC5, PEN-43-AC5, PEN-44-AC6, PEN-45-AC4, PEN-46-AC5, PEN-47-AC5): the seven new tenant tables of
/// M100 to M109, "asset_coupling", "derived_validity", "checklist_limit_set", "part_flag_check", "part_check_warning", "timed_entry_plan" and
/// "record_timed_entry", at the database floor and through the API, plus the polymorphic parent of timed_entry_plan (parent_id) which must refuse
/// another organization's id. As ww_app with organization A's context, B's rows cannot be read, inserted (a copy of a B row: 42501 by the policy
/// WITH CHECK) or updated (0 rows); DELETE is refused (no grant); the catalog facts hold. Through the API a B administrator and an A administrator
/// limited to Main Plant (the rows are at South) get the same 404 body as an unknown id and lists never include the rows; B's Worker cycles never
/// claim A's rows. Every positive check is paired with an owner-context negative control NC1_ (read) or NC2_ (write). Rows are seeded through the
/// API on the mutable-clock host (test_pack on, March 2027 Chicago). Synthetic data. Contract: R6Support.cs T2 to T8.
/// </summary>
public sealed class Run9R6IsolationTests(TestDatabase fx)
{
    public sealed record Seed(R9Calc.Ctx X, AssetRef Tractor, AssetRef Trailer, Guid Coupling, AssetRef V17, Guid Limit, Guid Template, AssetRef Th07, Guid Order, Guid Step,
        Guid Check, Guid Oil, Guid Plan, AssetRef Flagged, Guid FlagTemplate);

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly Dictionary<string, Seed> Seeded = [];

    private async Task<Seed> SeedAsync(string key)
    {
        await Gate.WaitAsync();
        try
        {
            if (Seeded.TryGetValue(key, out var hit)) return hit;
            await EnsureFoodContactAsync(fx);
            var x = await R2Pack.OrgAsync(fx, key);
            await ValiditySetupAsync(fx, x);
            Now = Mar(10, 9);
            var tractor = await AssetAsync(fx, x, x.South, "Tractor T-114", "T-114");
            var trailer = await AssetAsync(fx, x, x.South, "Trailer TR-208", "TR-208");
            var coupling = await CoupleOkAsync(x.AdminA, tractor.Id, trailer.Id, "2027-03-10");
            var v17 = await AssetAsync(fx, x, x.South, "Van V-17", "V-17");
            Now = Mar(10, 10);
            await ClosedInspectionAsync(x, v17.Id, x.South, "2027-03-10");
            var (degc, _) = await UnitsAsync(fx, x);
            var cooler = await fx.ClassAsync(x.Org, "Walk-in cooler");
            var limit = await LimitOkAsync(x.AdminA, LimitBody(cooler, "cooler_temp_c", 2.0m, 8.0m, degc));
            var (template, _) = await R4aQa.PublishedAsync(x.AdminA, R4aQa.Unique("Cooler check"), [NumberStep("Cooler temperature", degc, "cooler_temp_c", "none")],
                attachments: [R4aQa.Attach("asset_class", cooler, true)]);
            var c04 = await AssetAsync(fx, x, x.South, "Cooler C-04", "C-04", cooler);
            var th07 = await InstrumentAsync(fx, x, x.South, "TH-07", new DateOnly(2027, 1, 10), new DateOnly(2027, 9, 30));
            var wo = await OrderOnAsync(fx, x, [c04], title: "HW-2231 isolation fixture");
            await StartAsync(x.AdminA, wo);
            var step = await R4aQa.StepIdAsync(x.AdminA, wo, "Cooler temperature");
            Now = Mar(12, 9, 40);
            await R9Calc.OkAsync(await RecordStepAsync(x.AdminA, wo, step, "done", value: "4.2", instrument: th07.Id), "reading with TH-07");
            var flagged = await AssetAsync(fx, x, x.South, "Filler F-3", "F-3");
            await FlagAssetAsync(x.AdminA, flagged.Id);
            var (flagTemplate, _) = await R4aQa.PublishedAsync(x.AdminA, R4aQa.Unique("Hygiene release " + key), [R4aQa.Step("check", "Verify allergen wash " + key)],
                attachments: [R4aQa.Attach("pack_flag", await FlagDefinitionIdAsync(fx), true)]);
            var inv = await InvAsync(x);
            var oil = await PartAsync(x.AdminA, inv.Lb, "Gear oil 220", false);
            var (room, bin) = await Inv.StoreroomAsync(fx, inv, x.South);
            await Inv.ReceiveOkAsync(x.AdminA, oil, bin, 10m, inv.Lb, 4.5m);
            var check = await CheckOkAsync(x.AdminA, CheckBody("asset", ["issue"]));
            var issueWo = await OrderOnAsync(fx, x, [flagged]);
            await StartAsync(x.AdminA, issueWo);
            var line = await Inv.CatalogueLineAsync(x.AdminA, issueWo, oil, 2m, room);
            await R9Calc.OkAsync(await IssueAsync(x.AdminA, issueWo, line, bin, 2m, "food-grade oil out of stock, line down"), "issue with a warning");
            Now = Mar(10, 12, 50);
            var plan = R9Calc.Id(await PlanOkAsync(x.AdminA, "work_order", wo, PlanBody(Mar(10, 13), 30, 4)));
            Now = Mar(10, 13, 31);
            await R9Calc.OkAsync(await EntryAsync(x.AdminA, "work_order", wo, plan, null), "a timed entry");
            var s = new Seed(x, tractor, trailer, coupling, v17, limit, template, th07, wo, step, check, oil, plan, flagged, flagTemplate);
            Seeded[key] = s;
            return s;
        }
        finally
        {
            Gate.Release();
        }
    }

    private async Task<(Seed A, Seed B)> OrgsAsync() => (await SeedAsync("r6-iso-a"), await SeedAsync("r6-iso-b"));

    public static TheoryData<string> Tables() =>
        ["asset_coupling", "derived_validity", "checklist_limit_set", "part_flag_check", "part_check_warning", "timed_entry_plan", "record_timed_entry"];

    // ================================================================================================ database floor

    [Theory] // RS isolation: A's context reads none of B's rows; no context reads nothing
    [MemberData(nameof(Tables))]
    public async Task R6_Iso_GivenContextA_WhenReadingOrgBRows_ThenNone(string table)
    {
        var (a, b) = await OrgsAsync();
        Assert.Equal(0L, await fx.AsAppAsync(a.X.Org, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{table} WHERE org_id = @b", ("b", b.X.Org))));
        Assert.Equal(0L, await fx.AsAppAsync(null, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{table}")));
    }

    [Theory] // NC1 negative control: from B's own context the same read finds B's rows
    [MemberData(nameof(Tables))]
    public async Task NC1_R6_Iso_GivenOwnerContextB_WhenReadingOwnRows_ThenRowsVisible(string table)
    {
        var (_, b) = await OrgsAsync();
        Assert.True(await fx.AsAppAsync(b.X.Org, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{table} WHERE org_id = @b", ("b", b.X.Org))) > 0, $"B sees its own {table} rows");
    }

    [Theory] // RS isolation: a copy of a B row inserted under A's context raises 42501 (policy WITH CHECK)
    [MemberData(nameof(Tables))]
    public async Task R6_Iso_GivenContextA_WhenInsertingRowForOrgB_ThenRaises42501(string table)
    {
        var (a, b) = await OrgsAsync();
        var sql = await R9Calc.InsertCopySqlAsync(fx, table);
        var json = await R9Calc.RowCopyAsync(fx, b.X.Org, table);
        var ex = await fx.AsAppAsync(a.X.Org, c => R9Calc.TryAsync(c, sql, ("j", json)));
        Assert.True(ex?.SqlState == PostgresErrorCodes.InsufficientPrivilege, $"{table}: expected 42501, got {ex?.SqlState} {ex?.MessageText}");
    }

    [Theory] // NC2 negative control: the identical insert under B's own context is not refused by the policy (rolled back)
    [MemberData(nameof(Tables))]
    public async Task NC2_R6_Iso_GivenOwnerContextB_WhenInsertingOwnRow_ThenNotRefusedByPolicy(string table)
    {
        var (_, b) = await OrgsAsync();
        var sql = await R9Calc.InsertCopySqlAsync(fx, table);
        var json = await R9Calc.RowCopyAsync(fx, b.X.Org, table);
        var control = await fx.AsAppAsync(b.X.Org, c => R9Calc.TryAsync(c, sql, ("j", json)));
        Assert.True(control?.SqlState != PostgresErrorCodes.InsufficientPrivilege, $"{table}: the owner's insert is not refused by the policy: {control?.MessageText}");
    }

    [Theory] // RS isolation: A's UPDATE aimed at B's rows reaches nothing (0 rows)
    [MemberData(nameof(Tables))]
    public async Task R6_Iso_GivenContextA_WhenUpdatingOrgBRows_ThenZeroRows(string table)
    {
        var (a, b) = await OrgsAsync();
        Assert.Equal(0, await fx.AsAppAsync(a.X.Org, c => Sql.ExecAsync(c, $"UPDATE app.{table} SET updated_at = updated_at WHERE org_id = @b", ("b", b.X.Org))));
        Assert.True(await fx.AsAppAsync(b.X.Org, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{table}")) > 0, "B's rows are still there");
    }

    [Theory] // RS never deleted: ww_app holds no DELETE: a DELETE of the owner's own rows is refused 42501
    [MemberData(nameof(Tables))]
    public async Task R6_Iso_GivenOwnerContext_WhenDeleting_ThenRefused42501(string table)
    {
        var (_, b) = await OrgsAsync();
        var ex = await fx.AsAppAsync(b.X.Org, c => R9Calc.TryAsync(c, $"DELETE FROM app.{table} WHERE org_id = @b", ("b", b.X.Org)));
        Assert.True(ex?.SqlState == PostgresErrorCodes.InsufficientPrivilege, $"{table}: DELETE refused 42501, got {ex?.SqlState} {ex?.MessageText}");
    }

    [Theory] // catalog facts: FORCE RLS, primary key (org_id, id), a UUIDv7 CHECK on id, policy ww_tenant_isolation, no DELETE privilege, tg_reject_delete and tg_bump_row_version
    [MemberData(nameof(Tables))]
    public async Task R6_Iso_GivenCatalog_WhenRead_ThenForceRlsCompositeKeyUuid7NoDelete(string table)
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

    // ================================================================================================ foreign keys carry org_id

    public static TheoryData<string, string> ForeignRefs() => new()
    {
        { "asset_coupling", "asset_hi_id" }, { "derived_validity", "asset_id" }, { "part_check_warning", "part_id" }, { "timed_entry_plan", "parent_id" },
    };

    [Theory] // RS isolation (composite keys and the polymorphic parent): a copy of A's own row naming B's asset, part or order is refused (key or trigger, not the policy)
    [MemberData(nameof(ForeignRefs))]
    public async Task R6_Iso_GivenOwnRowNamingOrgBTarget_WhenInserted_ThenRefused(string table, string column)
    {
        var (a, b) = await OrgsAsync();
        var foreign = column switch { "part_id" => b.Oil, "parent_id" => b.Order, "asset_hi_id" => b.Trailer.Id, _ => b.V17.Id };
        var sql = await R9Calc.InsertCopySqlAsync(fx, table);
        var json = await R9Calc.RowCopyAsync(fx, a.X.Org, table, o =>
        {
            o[column] = foreign.ToString();
            if (table == "asset_coupling") { o["asset_lo_id"] = "00000000-0000-7000-8000-000000000000"; o["started_on"] = "2027-05-01"; }
            if (table == "derived_validity") o["state"] = "superseded";
            if (table == "timed_entry_plan") o["plan_key"] = "copy_" + Hex(4);
            if (table == "part_check_warning") o["client_operation_id"] = Guid.CreateVersion7().ToString();
        });
        var ex = await fx.AsAppAsync(a.X.Org, c => R9Calc.TryAsync(c, sql, ("j", json)));
        Assert.True(ex is not null && ex.SqlState != PostgresErrorCodes.InsufficientPrivilege, $"{table}.{column} naming B's id: expected a key or trigger refusal, got {ex?.SqlState} {ex?.MessageText}");
    }

    [Fact] // NC2 control: the same copy of timed_entry_plan naming A's own order with a new key is accepted (rolled back)
    public async Task NC2_R6_Iso_GivenOwnPlanNamingOwnParent_WhenInserted_ThenAccepted()
    {
        var (a, _) = await OrgsAsync();
        var sql = await R9Calc.InsertCopySqlAsync(fx, "timed_entry_plan");
        var json = await R9Calc.RowCopyAsync(fx, a.X.Org, "timed_entry_plan", o => o["plan_key"] = "copy_" + Hex(4));
        var ex = await fx.AsAppAsync(a.X.Org, c => R9Calc.TryAsync(c, sql, ("j", json)));
        Assert.True(ex is null, $"own parent: {ex?.SqlState} {ex?.MessageText}");
    }

    // ================================================================================================ API

    private static async Task AssertHiddenAsync(ApiClient c, Seed a)
    {
        var u = Guid.CreateVersion7();
        await SameAsUnknownAsync(c, $"{AssetsApi}/{a.Tractor.Id}/couplings", $"{AssetsApi}/{u}/couplings", "couplings of the tractor");
        await SameAsUnknownAsync(c, $"{AssetsApi}/{a.V17.Id}/validity", $"{AssetsApi}/{u}/validity", "validity of V-17");
        await SameAsUnknownAsync(c, $"{Instruments}/{a.Th07.Id}/readings?from=2027-03-01&to=2027-03-31", $"{Instruments}/{u}/readings?from=2027-03-01&to=2027-03-31", "readings of TH-07");
        await SameAsUnknownAsync(c, $"{RecordsApi}/work_order/{a.Order}/timed-entries", $"{RecordsApi}/work_order/{u}/timed-entries", "timed entries of HW-2231");
        await SameAsUnknownAsync(c, $"{Timeline}/{a.Tractor.Id}?includeCoupled=true", $"{Timeline}/{u}?includeCoupled=true", "coupled timeline");
    }

    [Fact] // PEN-41-AC4 / PEN-42-AC5 / PEN-45-AC4 / PEN-47-AC5: B's administrator reads A's couplings, validity, instrument readings, timed entries and coupled timeline: the unknown-id 404 each time
    public async Task R6_Iso_GivenOtherOrganization_WhenReadingIds_Then404()
    {
        var (a, b) = await OrgsAsync();
        await AssertHiddenAsync(b.X.AdminA, a);
        await SameAsUnknownAsync(b.X.AdminA, $"{LimitSets}/{a.Limit}", $"{LimitSets}/{Guid.CreateVersion7()}", "limit set");
        await SameAsUnknownAsync(b.X.AdminA, $"{PartChecks}/{a.Check}", $"{PartChecks}/{Guid.CreateVersion7()}", "part check");
        await SameAsUnknownAsync(b.X.AdminA, $"{R4aQa.Templates}/{a.FlagTemplate}", $"{R4aQa.Templates}/{Guid.CreateVersion7()}", "flag template");
        foreach (var (list, id) in new[] { (LimitSets, a.Limit), (PartChecks, a.Check) })
            Assert.DoesNotContain(id.ToString(), await TextAsync(await b.X.AdminA.GetAsync(list)), StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // the same for A's administrator limited to Main Plant (the rows are at South): 404 like an unknown id
    public async Task R6_Iso_GivenOutOfSiteUser_WhenReadingSouthIds_Then404()
    {
        var (a, _) = await OrgsAsync();
        await AssertHiddenAsync(a.X.OutOfSite, a);
    }

    [Fact] // PEN-41-AC4 / PEN-45-AC4 / PEN-47-AC5: B ends A's coupling, couples its asset to A's asset, names A's TH-07 on its own reading and posts to A's plan: the unknown-id 404 each time; nothing stored
    public async Task R6_Iso_GivenOtherOrganization_WhenWriting_Then404NothingStored()
    {
        var (a, b) = await OrgsAsync();
        var u = Guid.CreateVersion7();
        Assert.Equal(await NotFoundAsync(await b.X.AdminA.PutAsync($"{AssetsApi}/{u}/couplings/{u}/end", new { endedOn = "2027-03-15", reason = "QA", rowVersion = 1 }), "unknown"),
            await NotFoundAsync(await b.X.AdminA.PutAsync($"{AssetsApi}/{a.Tractor.Id}/couplings/{a.Coupling}/end", new { endedOn = "2027-03-15", reason = "QA", rowVersion = 1 }), "end A's coupling"));
        Assert.Equal(await NotFoundAsync(await CoupleAsync(b.X.AdminA, b.Tractor.Id, CouplingBody(u, "2027-03-10")), "unknown partner"),
            await NotFoundAsync(await CoupleAsync(b.X.AdminA, b.Tractor.Id, CouplingBody(a.Trailer.Id, "2027-03-10")), "A's trailer as partner"));
        Assert.Null(await fx.AsAppAsync(a.X.Org, c => Sql.ScalarAsync<DateOnly?>(c, "SELECT ended_on FROM app.asset_coupling WHERE id = @i", ("i", a.Coupling))));
        Assert.Equal(1L, await fx.CountAsync(b.X.Org, "SELECT count(*) FROM app.asset_coupling"));

        var step = b.Step;
        var res = await RecordStepAsync(b.X.AdminA, b.Order, step, "done", value: "4.4", instrument: a.Th07.Id);
        Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
        Assert.Equal(await NotFoundAsync(await RecordStepAsync(b.X.AdminA, b.Order, step, "done", value: "4.4", instrument: u), "unknown instrument"), await NotFoundAsync(res, "A's TH-07"));

        Assert.Equal(await NotFoundAsync(await EntryAsync(b.X.AdminA, "work_order", b.Order, u, null), "unknown plan"),
            await NotFoundAsync(await EntryAsync(b.X.AdminA, "work_order", b.Order, a.Plan, null), "A's plan"));
        Assert.Equal(1L, await fx.CountAsync(a.X.Org, "SELECT count(*) FROM app.record_timed_entry WHERE plan_id = @p", ("p", a.Plan)));
    }

    [Fact] // PEN-43-AC5 / PEN-44-AC6 / PEN-46-AC5: B's own flagged asset never receives A's template; B's cooler class of the same name resolves no limit from A; B's issue is not warned by A's check
    public async Task R6_Iso_GivenOtherOrganizationOwnWork_WhenCreated_ThenNothingOfAApplies()
    {
        var (a, b) = await OrgsAsync();
        var wo = await OrderOnAsync(fx, b.X, [b.Flagged]);
        Assert.Equal(0L, await fx.CountAsync(b.X.Org, "SELECT count(*) FROM app.work_order_step WHERE work_order_id = @w AND label = 'Verify allergen wash r6-iso-a'", ("w", wo)));
        Assert.Equal(1L, await fx.CountAsync(b.X.Org, "SELECT count(*) FROM app.work_order_step WHERE work_order_id = @w AND label = 'Verify allergen wash r6-iso-b'", ("w", wo)));
        var otherClass = await fx.ClassAsync(b.X.Org, "Walk-in cooler " + Hex(4));
        var (degc, _) = await UnitsAsync(fx, b.X);
        await R4aQa.PublishedAsync(b.X.AdminA, R4aQa.Unique("B cooler check"), [NumberStep("B cooler temperature", degc, "cooler_temp_c", "none")],
            attachments: [R4aQa.Attach("asset_class", otherClass, true)]);
        var bc = await AssetAsync(fx, b.X, b.X.South, "Cooler C-04", "C-04", otherClass);
        var bwo = await OrderOnAsync(fx, b.X, [bc]);
        var row = await StepDbRowAsync(fx, b.X.Org, await R4aQa.StepIdAsync(b.X.AdminA, bwo, "B cooler temperature"));
        Assert.True(row["max_value"] is null, $"no limit from A (B's class has no set): {row.ToJsonString()}");
        Assert.Equal(1L, await fx.CountAsync(b.X.Org, "SELECT count(*) FROM app.part_check_warning")); // only B's own seeded warning
        Assert.Equal(1L, await fx.CountAsync(a.X.Org, "SELECT count(*) FROM app.part_check_warning"));
    }

    [Fact] // PEN-42-AC5 / PEN-47-AC5: B's Worker cycles (validity and missed entries) at instants where A's rows are due claim nothing of A
    public async Task R6_Iso_GivenOtherOrganizationJobs_WhenRun_ThenNeverClaimA()
    {
        var (a, b) = await OrgsAsync();
        var before = await fx.CountAsync(a.X.Org, "SELECT count(*) FROM app.reminder_log WHERE item_type IN ('derived_validity', 'timed_entry')");
        await DerivedValidityJobAsync(b.X.Org, Chi(2028, 3, 1, 8));
        await TimedEntryJobAsync(b.X.Org, Mar(10, 16));
        Assert.Equal(before, await fx.CountAsync(a.X.Org, "SELECT count(*) FROM app.reminder_log WHERE item_type IN ('derived_validity', 'timed_entry')"));
    }

    [Fact] // NC1 (API): A's own administrator reads the same ids (200) and sees them in the lists
    public async Task NC1_R6_Iso_GivenOwnAdministrator_WhenReading_Then200()
    {
        var (a, _) = await OrgsAsync();
        var c = a.X.AdminA;
        foreach (var path in new[]
                 {
                     $"{AssetsApi}/{a.Tractor.Id}/couplings", $"{AssetsApi}/{a.V17.Id}/validity", $"{Instruments}/{a.Th07.Id}/readings?from=2027-03-01&to=2027-03-31",
                     $"{RecordsApi}/work_order/{a.Order}/timed-entries", $"{LimitSets}/{a.Limit}", $"{PartChecks}/{a.Check}",
                 })
            Assert.True((await c.GetAsync(path)).StatusCode == HttpStatusCode.OK, $"own administrator reads {path}");
        Assert.Contains(a.Coupling.ToString(), await TextAsync(await c.GetAsync($"{AssetsApi}/{a.Tractor.Id}/couplings")), StringComparison.OrdinalIgnoreCase);
        Assert.Contains(a.Limit.ToString(), await TextAsync(await c.GetAsync(LimitSets)), StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // NC2 (API): an own administrator's write succeeds where B was refused (end its own coupling)
    public async Task NC2_R6_Iso_GivenOwnAdministrator_WhenEndingOwnCoupling_Then200()
    {
        var x = await R2Pack.OrgAsync(fx, "r6-iso-nc2");
        Now = Mar(12, 9);
        var t = await AssetAsync(fx, x, x.South, "Tractor T-114", "T-114");
        var tr = await AssetAsync(fx, x, x.South, "Trailer TR-208", "TR-208");
        var coupling = await CoupleOkAsync(x.AdminA, t.Id, tr.Id, "2027-03-10");
        await R9Calc.OkAsync(await EndCouplingAsync(fx, x, x.AdminA, t.Id, coupling, "2027-03-12"), "end own coupling");
        Assert.Equal(1L, await AuditNamingAsync(fx, x.Org, CouplingEnded, coupling));
    }
}
