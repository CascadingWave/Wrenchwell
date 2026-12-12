using Npgsql;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 R4 (equipment and operators, Functional Spec Safety R4 section 2; Addendum S14, S19, S38; SAF-36, SAF-05, SAF-57, SAF-59, SAF-60,
/// SAF-61) database floor of the M124 additive changes, written red first by the Database Engineer before M124 exists. No new table this round
/// (so no isolation class): CHECK and column probes as ww_app in the owner's context, each rolled back.
/// <list type="bullet">
/// <item>S19 / SAF-57, SAF-61, SAF-05: on_fail (checklist_template_step and the work_order_step snapshot, M037) and on_out_of_range (both, M100)
/// accept out_of_service; the full earlier lists stay (the CHECKs are restated under the same names).</item>
/// <item>SAF-36 / F512: qualification_requirement.check_at already holds checkout (M116, cardinality 4): verified, not widened again.</item>
/// <item>SAF-36 / S38: qualification_type.max_validity_months (int, &gt; 0) with max_validity_citation (required when months is set; the 36 is
/// pack data with a citation, never a literal) and qualification.evaluated_on (date). "Required when the type has a maximum" crosses two tables:
/// it is the qualification service's rule (422), not a database CHECK, so the database accepts a null evaluated_on under a capped type.</item>
/// <item>SAF-59, SAF-60: checklist_template.inspection_tier in initial, frequent, periodic.</item>
/// <item>SAF-60: asset_status_event.idle_since only on a move to standby or mothballed; "not in the future" is the service's rule.</item>
/// <item>SAF-05: pm_schedule.basis_kind in manufacturer_recommendation, recognized_good_practice, operating_experience and basis_note 3 to 1000
/// characters (the PM definition columns live on app.pm_schedule; app.pm_schedule_version holds a jsonb snapshot of them).</item>
/// <item>SAF-05: inspection_record.description already exists (M037, 1 to 2000): verified, not added.</item>
/// </list>
/// Synthetic data; one organization with one asset.
/// </summary>
public sealed class Run12SafetyR4SchemaTests(TestDatabase fx)
{
    private sealed record Seed(R9Calc.Ctx X, Guid Asset, Guid Location);

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static Seed? _seed;

    private const string InsertQualificationType = """
        INSERT INTO app.qualification_type (org_id, id, name, requires_expiry, requires_evidence, max_validity_months, max_validity_citation, created_by, updated_by)
        VALUES (@o, @id, @name, false, false, @months, @citation, @u, @u)
        """;

    private const string InsertQualification = """
        INSERT INTO app.qualification (org_id, id, user_id, qualification_type_id, issued_on, evaluated_on, created_by, updated_by)
        VALUES (@o, @id, @u, @type, DATE '2027-03-01', @evaluated, @u, @u)
        """;

    private const string InsertChecklistTemplate = """
        INSERT INTO app.checklist_template (org_id, id, name, kind, inspection_tier, created_by, updated_by)
        VALUES (@o, @id, @name, 'checklist', @tier, @u, @u)
        """;

    private const string InsertStatusEvent = """
        INSERT INTO app.asset_status_event (org_id, id, asset_id, from_status, to_status, reason_text, effective_at, location_id_at_time, source,
          mothball_interval_days, idle_since, created_by, updated_by)
        VALUES (@o, @id, @a, 'in_service', @to, 'Idle (QA)', now(), @l, 'manual', @mothball, @idle, @u, @u)
        """;

    private const string InsertPm = """
        INSERT INTO app.pm_schedule (org_id, id, number, name, state, kind, work_order_type_id, priority_id, lead_time_days, early_completion_rule,
          basis_kind, basis_note, created_by, updated_by)
        SELECT @o, @id, 'PM-R4' || substr(replace(@id::text, '-', ''), 21, 12), 'Pump seal inspection (QA)', 'draft', 'inspection_periodic', v.id, v.id, 14,
          'reset_from_completion', @kind, @note, @u, @u
        FROM (SELECT id FROM app.config_list_value WHERE org_id = @o ORDER BY id LIMIT 1) v
        """;

    private async Task<Seed> SeedAsync()
    {
        await Gate.WaitAsync();
        try
        {
            if (_seed is not null) return _seed;
            var x = await R9Calc.CtxAsync(fx, "r12r4schema");
            var asset = await R2Pack.AssetAsync(fx, x, x.South, "Reactor feed pump PMP-301", "PMP");
            var location = await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT location_id FROM app.asset WHERE org_id = @o AND id = @a", ("o", x.Org), ("a", asset)));
            _seed = new Seed(x, asset, location);
            return _seed;
        }
        finally
        {
            Gate.Release();
        }
    }

    private static (string, object?)[] P(Seed s, params (string, object?)[] more) => [("o", s.X.Org), ("u", s.X.AdminAId), .. more];

    private static void Is(PostgresException ex, string state, string? constraint = null)
    {
        Assert.True(ex.SqlState == state, $"expected SQLSTATE {state}, got {ex.SqlState} {ex.ConstraintName} {ex.MessageText}");
        if (constraint is not null) Assert.Equal(constraint, ex.ConstraintName);
    }

    private async Task<string> DefAsync(Seed s, string table, string constraint)
    {
        var rows = await fx.AsAppAsync(s.X.Org, c => Sql.RowsAsync(c,
            "SELECT pg_get_constraintdef(oid) FROM pg_constraint WHERE conrelid = @t::regclass AND conname = @n", ("t", "app." + table), ("n", constraint)));
        return Assert.Single(rows);
    }

    private async Task<string> ColumnAsync(Seed s, string table, string column)
    {
        var rows = await fx.AsAppAsync(s.X.Org, c => Sql.RowsAsync(c,
            "SELECT data_type, is_nullable, coalesce(column_default, '') FROM information_schema.columns WHERE table_schema = 'app' AND table_name = @t AND column_name = @c",
            ("t", table), ("c", column)));
        Assert.True(rows.Count == 1, $"app.{table}.{column} exists");
        return rows[0];
    }

    // ============================================================================ S19 on_fail and on_out_of_range

    public static TheoryData<string, string> StepActionChecks => new()
    {
        { "checklist_template_step", "checklist_template_step_on_fail_check" },
        { "work_order_step", "work_order_step_on_fail_check" },
        { "checklist_template_step", "ck_checklist_template_step_on_out_of_range" },
        { "work_order_step", "ck_work_order_step_on_out_of_range" },
    };

    [Theory] // S19 / SAF-57, SAF-61, SAF-05: the step action CHECKs accept out_of_service and keep the full earlier list (restated under the same name)
    [MemberData(nameof(StepActionChecks))]
    public async Task S19_GivenStepActionCheck_WhenRead_ThenOutOfServiceAndEarlierValues(string table, string constraint)
    {
        var s = await SeedAsync();
        var def = await DefAsync(s, table, constraint);
        foreach (var v in new[] { "none", "follow_up", "notify", "follow_up_and_notify", "out_of_service" })
            Assert.Contains($"'{v}'", def);
        Assert.DoesNotContain("NOT VALID", def);
    }

    // ============================================================================ F512 check_at (verified, M116)

    [Fact] // SAF-36 / SAF-09 / F512: check_at already holds checkout (M116, cardinality 1 to 4); R4 does not widen it again
    public async Task F512_GivenCheckAt_WhenRead_ThenCheckoutPresentCapFour()
    {
        var s = await SeedAsync();
        var def = await DefAsync(s, "qualification_requirement", "qualification_requirement_check_at_check");
        foreach (var v in new[] { "assignment", "signing", "start", "checkout" })
            Assert.Contains($"'{v}'", def);
        Assert.Contains("4", def);
    }

    // ============================================================================ SAF-36 qualification_type cap and qualification.evaluated_on

    [Fact] // S38: a type with a 36-month cap and its citation saves; a type with neither saves (both nullable)
    public async Task SAF36_GivenCappedOrUncappedType_WhenInserted_ThenStored()
    {
        var s = await SeedAsync();
        var rows = await fx.AsAppAsync(s.X.Org, async c =>
        {
            var capped = Guid.CreateVersion7();
            var plain = Guid.CreateVersion7();
            await Sql.ExecAsync(c, InsertQualificationType, P(s, ("id", capped), ("name", "Truck operator (QA)"), ("months", 36), ("citation", "Pack data: evaluation interval (QA citation)")));
            await Sql.ExecAsync(c, InsertQualificationType, P(s, ("id", plain), ("name", "Authorized repairer (QA)"), ("months", null), ("citation", null)));
            return await Sql.RowsAsync(c, "SELECT name, coalesce(max_validity_months::text, '-'), coalesce(max_validity_citation, '-') FROM app.qualification_type WHERE org_id = @o AND id = ANY(@ids) ORDER BY name",
                ("o", s.X.Org), ("ids", new[] { capped, plain }));
        });
        Assert.Equal(["Authorized repairer (QA)|-|-", "Truck operator (QA)|36|Pack data: evaluation interval (QA citation)"], rows);
    }

    [Theory] // S38: the cap is a positive whole number of months (ck_qualification_type_max_validity_months)
    [InlineData(0)]
    [InlineData(-36)]
    public async Task SAF36_GivenNonPositiveCap_WhenInserted_ThenRefused(int months)
    {
        var s = await SeedAsync();
        var ex = await fx.AsAppAsync(s.X.Org, c => Sql.RaisesAsync(c, InsertQualificationType,
            P(s, ("id", Guid.CreateVersion7()), ("name", "Truck operator bad cap (QA)"), ("months", months), ("citation", "Pack data (QA)"))));
        Is(ex, "23514", "ck_qualification_type_max_validity_months");
    }

    [Theory] // S38: a cap needs its citation (no regulatory number without its source); a blank citation is refused (ck_qualification_type_max_validity_citation)
    [InlineData(null)]
    [InlineData("   ")]
    public async Task SAF36_GivenCapWithoutCitation_WhenInserted_ThenRefused(string? citation)
    {
        var s = await SeedAsync();
        var ex = await fx.AsAppAsync(s.X.Org, c => Sql.RaisesAsync(c, InsertQualificationType,
            P(s, ("id", Guid.CreateVersion7()), ("name", "Truck operator no citation (QA)"), ("months", 36), ("citation", citation))));
        Is(ex, "23514", "ck_qualification_type_max_validity_citation");
    }

    [Fact] // SAF-36: qualification.evaluated_on is a nullable date; it stores the evaluation date; under a capped type a null still saves at the database (the cross-table "required when the type has a maximum" is the service's 422)
    public async Task SAF36_GivenQualification_WhenEvaluatedOnGivenOrNull_ThenStoredServiceOwnsRequired()
    {
        var s = await SeedAsync();
        Assert.Equal("date|YES|", await ColumnAsync(s, "qualification", "evaluated_on"));
        var rows = await fx.AsAppAsync(s.X.Org, async c =>
        {
            var type = Guid.CreateVersion7();
            await Sql.ExecAsync(c, InsertQualificationType, P(s, ("id", type), ("name", "Truck operator evaluated (QA)"), ("months", 36), ("citation", "Pack data (QA)")));
            var withDate = Guid.CreateVersion7();
            var withoutDate = Guid.CreateVersion7();
            await Sql.ExecAsync(c, InsertQualification, P(s, ("id", withDate), ("type", type), ("evaluated", new DateOnly(2027, 2, 15))));
            await Sql.ExecAsync(c, InsertQualification, P(s, ("id", withoutDate), ("type", type), ("evaluated", null)));
            return await Sql.RowsAsync(c, "SELECT coalesce(evaluated_on::text, '-') FROM app.qualification WHERE org_id = @o AND id = ANY(@ids) ORDER BY 1",
                ("o", s.X.Org), ("ids", new[] { withDate, withoutDate }));
        });
        Assert.Equal(["-", "2027-02-15"], rows);
    }

    // ============================================================================ SAF-59, SAF-60 checklist_template.inspection_tier

    [Theory] // SAF-59 / SAF-60: a template's inspection tier is initial, frequent or periodic, or null
    [InlineData("initial")]
    [InlineData("frequent")]
    [InlineData("periodic")]
    [InlineData(null)]
    public async Task SAF59_GivenKnownTierOrNull_WhenTemplateInserted_ThenStored(string? tier)
    {
        var s = await SeedAsync();
        var stored = await fx.AsAppAsync(s.X.Org, async c =>
        {
            var id = Guid.CreateVersion7();
            await Sql.ExecAsync(c, InsertChecklistTemplate, P(s, ("id", id), ("name", "Crane inspection " + (tier ?? "none") + " (QA)"), ("tier", tier)));
            return await Sql.ScalarAsync<string>(c, "SELECT coalesce(inspection_tier, '-') FROM app.checklist_template WHERE org_id = @o AND id = @id", ("o", s.X.Org), ("id", id));
        });
        Assert.Equal(tier ?? "-", stored);
    }

    [Theory] // SAF-59 NC: an unknown tier is refused (ck_checklist_template_inspection_tier)
    [InlineData("annual")]
    [InlineData("Periodic")]
    public async Task SAF59_GivenUnknownTier_WhenTemplateInserted_ThenRefused(string tier)
    {
        var s = await SeedAsync();
        var ex = await fx.AsAppAsync(s.X.Org, c => Sql.RaisesAsync(c, InsertChecklistTemplate, P(s, ("id", Guid.CreateVersion7()), ("name", "Crane inspection bad tier (QA)"), ("tier", tier))));
        Is(ex, "23514", "ck_checklist_template_inspection_tier");
    }

    // ============================================================================ SAF-60 asset_status_event.idle_since

    [Theory] // SAF-60: a move to standby or mothballed stores its idle date (a future date is the service's 422, not the database's)
    [InlineData("standby", null)]
    [InlineData("mothballed", 180)]
    public async Task SAF60_GivenIdleMove_WhenIdleSinceGiven_ThenStored(string to, int? mothball)
    {
        var s = await SeedAsync();
        var stored = await fx.AsAppAsync(s.X.Org, async c =>
        {
            var id = Guid.CreateVersion7();
            await Sql.ExecAsync(c, InsertStatusEvent, P(s, ("id", id), ("a", s.Asset), ("l", s.Location), ("to", to), ("mothball", mothball), ("idle", new DateOnly(2027, 1, 10))));
            return await Sql.ScalarAsync<string>(c, "SELECT idle_since::text FROM app.asset_status_event WHERE org_id = @o AND id = @id", ("o", s.X.Org), ("id", id));
        });
        Assert.Equal("2027-01-10", stored);
    }

    [Theory] // SAF-60 NC: an idle date on any other move is refused (ck_asset_status_event_idle_since); the same move without it still saves
    [InlineData("out_of_service")]
    [InlineData("retired")]
    public async Task SAF60_GivenNonIdleMove_WhenIdleSinceGiven_ThenRefused(string to)
    {
        var s = await SeedAsync();
        var ex = await fx.AsAppAsync(s.X.Org, c => Sql.RaisesAsync(c, InsertStatusEvent,
            P(s, ("id", Guid.CreateVersion7()), ("a", s.Asset), ("l", s.Location), ("to", to), ("mothball", null), ("idle", new DateOnly(2027, 1, 10)))));
        Is(ex, "23514", "ck_asset_status_event_idle_since");
        var n = await fx.AsAppAsync(s.X.Org, c => Sql.ExecAsync(c, InsertStatusEvent,
            P(s, ("id", Guid.CreateVersion7()), ("a", s.Asset), ("l", s.Location), ("to", to), ("mothball", null), ("idle", null))));
        Assert.Equal(1, n);
    }

    // ============================================================================ SAF-05 pm_schedule basis

    [Theory] // SAF-05: the three basis codes save; a note of 3 to 1000 characters saves with operating experience; both may be null
    [InlineData("manufacturer_recommendation", null)]
    [InlineData("recognized_good_practice", null)]
    [InlineData("operating_experience", "Seal wear found at 8 months in 2026 audit")]
    [InlineData(null, null)]
    public async Task SAF05_GivenKnownBasis_WhenPmInserted_ThenStored(string? kind, string? note)
    {
        var s = await SeedAsync();
        var row = await fx.AsAppAsync(s.X.Org, async c =>
        {
            var id = Guid.CreateVersion7();
            Assert.Equal(1, await Sql.ExecAsync(c, InsertPm, P(s, ("id", id), ("kind", kind), ("note", note))));
            return Assert.Single(await Sql.RowsAsync(c, "SELECT coalesce(basis_kind, '-'), coalesce(basis_note, '-') FROM app.pm_schedule WHERE org_id = @o AND id = @id", ("o", s.X.Org), ("id", id)));
        });
        Assert.Equal($"{kind ?? "-"}|{note ?? "-"}", row);
    }

    [Theory] // SAF-05 NC: an unknown basis code is refused (ck_pm_schedule_basis_kind)
    [InlineData("manufacturer")]
    [InlineData("regulation")]
    public async Task SAF05_GivenUnknownBasis_WhenPmInserted_ThenRefused(string kind)
    {
        var s = await SeedAsync();
        var ex = await fx.AsAppAsync(s.X.Org, c => Sql.RaisesAsync(c, InsertPm, P(s, ("id", Guid.CreateVersion7()), ("kind", kind), ("note", null))));
        Is(ex, "23514", "ck_pm_schedule_basis_kind");
    }

    [Theory] // SAF-05 NC: a note shorter than 3 or longer than 1000 characters (trimmed) is refused (ck_pm_schedule_basis_note)
    [InlineData("ab")]
    [InlineData("   x   ")]
    [InlineData(null)]
    public async Task SAF05_GivenNoteOutOfRange_WhenPmInserted_ThenRefused(string? note)
    {
        var s = await SeedAsync();
        var text = note ?? new string('n', 1001);
        var ex = await fx.AsAppAsync(s.X.Org, c => Sql.RaisesAsync(c, InsertPm, P(s, ("id", Guid.CreateVersion7()), ("kind", "operating_experience"), ("note", text))));
        Is(ex, "23514", "ck_pm_schedule_basis_note");
    }

    // ============================================================================ SAF-05 inspection_record.description (verified, M037)

    [Fact] // SAF-05: the WOM-48 record already carries description (M037, nullable, 1 to 2000): no column added in R4
    public async Task SAF05_GivenInspectionRecord_WhenDescriptionRead_ThenExistsFromM037()
    {
        var s = await SeedAsync();
        Assert.Equal("text|YES|", await ColumnAsync(s, "inspection_record", "description"));
        var defs = await fx.AsAppAsync(s.X.Org, c => Sql.RowsAsync(c,
            "SELECT pg_get_constraintdef(oid) FROM pg_constraint WHERE conrelid = 'app.inspection_record'::regclass AND contype = 'c' AND pg_get_constraintdef(oid) LIKE '%description%'"));
        Assert.Contains(defs, d => d.Contains("2000", StringComparison.Ordinal));
    }
}
