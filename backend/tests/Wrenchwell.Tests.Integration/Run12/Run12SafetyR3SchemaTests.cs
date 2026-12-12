using Npgsql;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run12.R12Rec;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 R3 (periodic inspection, Functional Spec Safety R3 section 2; Addendum S11, S13, S36; SAF-26, SAF-27, SAF-29) database floor of the
/// M122 additive changes, written red first by the Database Engineer before M122 exists. No new table this round (so no isolation class):
/// trigger and CHECK probes as ww_app in the owner's context, each rolled back.
/// <list type="bullet">
/// <item>S36: app.signature_slot_rule.allow_after_lock (boolean, not null, default false, frozen with the rest of the rule except effective_to).
/// On a record locked by its final signature a signature of a slot whose rule allows it still writes (the database never refused a signature
/// after the lock: the refusal is the service's, RecordSigning), while every edit of the locked record stays refused (WW001
/// ck_pack_record_locked, M114) and a signature never changes (M089).</item>
/// <item>SAF-27: app.reminder_log item type no_eligible_inspector (the M120 list restated in full).</item>
/// <item>SAF-26: app.review_task.triggered_by_event and triggered_by_ref (nullable, a ref only with its event, write-once from insert), and the
/// existing open-task index ux_review_task_open_subject (M116, assignee_user_id NULLS NOT DISTINCT) still deduplicates role-assigned tasks per
/// (org, template, subject): two uses on the same day make one task.</item>
/// <item>The successor after a certified inspection: app.review_task_template.renews_on_complete (boolean, not null, default false); PEN-10
/// creates tasks only from events and the review task completion never starts a successor (ReviewTaskService.CompleteAsync).</item>
/// <item>Reused, not widened: the pack_record_link kind "inspection" (M113, resolved against app.inspection_record by PackRecordLinksEntries) is
/// the spec's inspection_record; the inspection clock hangs from the review task (subject kind review_task), so work_order_clock gains no
/// pack_record subject kind.</item>
/// </list>
/// Synthetic data; the locked record is the fixture exception claim of R12Rec (two required slots, locked at slot 2).
/// </summary>
public sealed class Run12SafetyR3SchemaTests(TestDatabase fx)
{
    private sealed record Seed(Ext E, Guid Locked, Guid Slot1Rule, Guid Slot1Signature, Guid Role, Guid Template);

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static Seed? _seed;

    // the column list of M095 only (allow_after_lock left to its default)
    private const string CopyRule = """
        INSERT INTO app.signature_slot_rule (org_id, id, record_type_id, pack_code, slot_no, slot_label, meaning_id, meaning_code, signer_role, required, signer_mode,
          effective_from, created_by, updated_by)
        SELECT r.org_id, @id, r.record_type_id, r.pack_code, @slot, r.slot_label, r.meaning_id, r.meaning_code, r.signer_role, false, r.signer_mode, r.effective_from,
          r.created_by, r.updated_by
        FROM app.signature_slot_rule r WHERE r.org_id = @o AND r.id = @src
        """;

    private const string CopyRuleWith = """
        INSERT INTO app.signature_slot_rule
        SELECT (jsonb_populate_record(NULL::app.signature_slot_rule, to_jsonb(r) || jsonb_build_object('id', @id, 'slot_no', @slot, 'required', false, 'allow_after_lock', @allow::boolean))).*
        FROM app.signature_slot_rule r WHERE r.org_id = @o AND r.id = @src
        """;

    private const string CopySignature = """
        INSERT INTO app.record_signature
        SELECT (jsonb_populate_record(NULL::app.record_signature, to_jsonb(s) || jsonb_build_object('id', @id, 'slot_no', @slot, 'slot_rule_id', @rule,
          'slot_group', false, 'signed_at', clock_timestamp()))).*
        FROM app.record_signature s WHERE s.org_id = @o AND s.id = @src
        """;

    private const string InsertTask = """
        INSERT INTO app.review_task (org_id, id, site_id, template_id, subject_kind, subject_id, assignee_role_id, created_by, updated_by)
        VALUES (@o, @id, @site, @t, 'pack_record', @subject, @role, @u, @u)
        """;

    private const string InsertTriggeredTask = """
        INSERT INTO app.review_task (org_id, id, site_id, template_id, subject_kind, subject_id, assignee_role_id, triggered_by_event, triggered_by_ref, created_by, updated_by)
        VALUES (@o, @id, @site, @t, 'pack_record', @subject, @role, @ev, @ref::uuid, @u, @u)
        """;

    private const string InsertReminder = """
        INSERT INTO app.reminder_log (org_id, id, item_type, item_id, threshold, due_local_date, recipient_user_id, site_id, local_day, channel, created_by, updated_by)
        VALUES (@o, @id, @kind, @item, '30', DATE '2027-03-31', @u, @site, DATE '2027-03-01', 'immediate', @u, @u)
        """;

    private const string InsertTemplate = """
        INSERT INTO app.review_task_template (org_id, id, code, name, assignee_role_id, clock_template_code, subject_kinds, created_by, updated_by)
        VALUES (@o, @id, @code, 'Procedure inspection (QA)', @role, 'safety.proc_inspection', '{pack_record}', @u, @u)
        """;

    private const string InsertTemplateRenews = """
        INSERT INTO app.review_task_template (org_id, id, code, name, assignee_role_id, clock_template_code, subject_kinds, renews_on_complete, created_by, updated_by)
        VALUES (@o, @id, @code, 'Procedure inspection (QA)', @role, 'safety.proc_inspection', '{pack_record}', @renews, @u, @u)
        """;

    private async Task<Seed> SeedAsync()
    {
        await Gate.WaitAsync();
        try
        {
            if (_seed is not null) return _seed;
            var e = await FixtureOrgAsync(fx, "r3schema");
            var locked = await ClaimAsync(e.Marcus.Client, e, "EXC-R3-0001");
            await SignBothAsync(fx, e, locked);
            Assert.Equal("locked", (await LockRowAsync(fx, e.X.Org, locked)).Status);
            var slot1 = await fx.AsAppAsync(e.X.Org, c => Sql.RowsAsync(c,
                "SELECT s.slot_rule_id::text, s.id::text FROM app.record_signature s WHERE s.org_id = @o AND s.pack_record_id = @r AND s.slot_no = 1",
                ("o", e.X.Org), ("r", locked)));
            var parts = Assert.Single(slot1).Split('|');
            var role = await fx.RoleIdAsync(e.X.Org, BaselineRoles.Administrator);
            var template = Guid.CreateVersion7();
            await fx.AsAppAsync(e.X.Org, c => Sql.ExecAsync(c, InsertTemplate,
                ("o", e.X.Org), ("id", template), ("code", "qa.proc_inspection_use"), ("role", role), ("u", e.X.AdminAId)), commit: true);
            _seed = new Seed(e, locked, Guid.Parse(parts[0]), Guid.Parse(parts[1]), role, template);
            return _seed;
        }
        finally
        {
            Gate.Release();
        }
    }

    private static (string, object?)[] P(Seed s, params (string, object?)[] more) => [("o", s.E.X.Org), ("u", s.E.X.AdminAId), ("site", s.E.X.South), .. more];

    private static void Is(PostgresException ex, string state, string? constraint = null)
    {
        Assert.True(ex.SqlState == state, $"expected SQLSTATE {state}, got {ex.SqlState} {ex.ConstraintName} {ex.MessageText}");
        if (constraint is not null) Assert.Equal(constraint, ex.ConstraintName);
    }

    // ============================================================================ S36 allow_after_lock

    [Fact] // S36: a slot rule written without allow_after_lock reads false (not null, default false); an explicit null is refused 23502
    public async Task S36_GivenNewSlotRule_WhenAllowAfterLockOmittedOrNull_ThenFalseOrRefused()
    {
        var s = await SeedAsync();
        var value = await fx.AsAppAsync(s.E.X.Org, async c =>
        {
            var id = Guid.CreateVersion7();
            await Sql.ExecAsync(c, CopyRule, P(s, ("id", id), ("slot", 4), ("src", s.Slot1Rule)));
            return await Sql.ScalarAsync<bool>(c, "SELECT allow_after_lock FROM app.signature_slot_rule WHERE org_id = @o AND id = @id", ("o", s.E.X.Org), ("id", id));
        });
        Assert.False(value);
        var nullInsert = await fx.AsAppAsync(s.E.X.Org, c => Sql.RaisesAsync(c, CopyRuleWith, P(s, ("id", Guid.CreateVersion7()), ("slot", 6), ("src", s.Slot1Rule), ("allow", null))));
        Is(nullInsert, "23502");
    }

    [Fact] // S36: allow_after_lock is part of the rule's frozen content (only effective_to changes: a new rule row is the change, M095 tg_a_signature_slot_rule_frozen)
    public async Task S36_GivenSlotRule_WhenAllowAfterLockUpdated_ThenFrozenWw001()
    {
        var s = await SeedAsync();
        var ex = await fx.AsAppAsync(s.E.X.Org, c => Sql.RaisesAsync(c,
            "UPDATE app.signature_slot_rule SET allow_after_lock = true WHERE org_id = @o AND id = @r", ("o", s.E.X.Org), ("r", s.Slot1Rule)));
        Is(ex, "WW001");
    }

    [Fact] // S36 / SAF-29 (S5f): on a locked record a signature of a slot whose rule has allow_after_lock true writes; the record stays locked
    public async Task S36_GivenLockedRecord_WhenAllowAfterLockSlotSigned_ThenSignatureWritesAndRecordUnchanged()
    {
        var s = await SeedAsync();
        var (rows, after) = await fx.AsAppAsync(s.E.X.Org, async c =>
        {
            var rule = Guid.CreateVersion7();
            await Sql.ExecAsync(c, CopyRuleWith, P(s, ("id", rule), ("slot", 3), ("src", s.Slot1Rule), ("allow", true)));
            var n = await Sql.ExecAsync(c, CopySignature, P(s, ("id", Guid.CreateVersion7()), ("slot", 3), ("rule", rule), ("src", s.Slot1Signature)));
            var state = await Sql.RowsAsync(c, """
                SELECT r.allow_after_lock::text, p.status, (p.locked_at IS NOT NULL)::text FROM app.signature_slot_rule r, app.pack_record p
                WHERE r.org_id = @o AND r.id = @rule AND p.org_id = @o AND p.id = @rec
                """, ("o", s.E.X.Org), ("rule", rule), ("rec", s.Locked));
            return (n, Assert.Single(state));
        });
        Assert.Equal(1, rows);
        Assert.Equal("True|locked|True", after, ignoreCase: true);
    }

    [Theory] // S36 never allows edits: after the lock the fields, the title and the lock columns stay refused (WW001 ck_pack_record_locked, M114), with an allow_after_lock slot present
    [InlineData("fields = fields || '{\"summary\": \"edited after the lock\"}'::jsonb")]
    [InlineData("title = 'EXC-R3-EDITED'")]
    [InlineData("locked_at = clock_timestamp()")]
    public async Task S36_GivenLockedRecordWithAllowAfterLockSlot_WhenEdited_ThenRefusedLocked(string set)
    {
        var s = await SeedAsync();
        var ex = await fx.AsAppAsync(s.E.X.Org, async c =>
        {
            await Sql.ExecAsync(c, CopyRuleWith, P(s, ("id", Guid.CreateVersion7()), ("slot", 3), ("src", s.Slot1Rule), ("allow", true)));
            return await Sql.RaisesAsync(c, $"UPDATE app.pack_record SET {set} WHERE org_id = @o AND id = @r", ("o", s.E.X.Org), ("r", s.Locked));
        });
        Assert.Equal("WW001", ex.SqlState);
        Assert.True(ex.ConstraintName is "ck_pack_record_locked" or "ck_pack_record_sealed", $"locked or sealed refusal, got {ex.ConstraintName} {ex.MessageText}");
    }

    [Fact] // S36: a signature written after the lock never changes (ww_app holds no UPDATE on app.record_signature; M089 tg_a_record_signature_frozen behind it)
    public async Task S36_GivenAfterLockSignature_WhenUpdated_ThenRefused()
    {
        var s = await SeedAsync();
        var ex = await fx.AsAppAsync(s.E.X.Org, async c =>
        {
            var rule = Guid.CreateVersion7();
            var sig = Guid.CreateVersion7();
            await Sql.ExecAsync(c, CopyRuleWith, P(s, ("id", rule), ("slot", 3), ("src", s.Slot1Rule), ("allow", true)));
            await Sql.ExecAsync(c, CopySignature, P(s, ("id", sig), ("slot", 3), ("rule", rule), ("src", s.Slot1Signature)));
            return await Sql.RaisesAsync(c, "UPDATE app.record_signature SET meaning = meaning WHERE org_id = @o AND id = @id", ("o", s.E.X.Org), ("id", sig));
        });
        Assert.True(ex.SqlState is "42501" or "WW001", $"no UPDATE grant (42501) or the frozen trigger (WW001), got {ex.SqlState} {ex.MessageText}");
    }

    // ============================================================================ SAF-27 reminder item type

    [Fact] // SAF-27: the reminder claim of the early warning (item type no_eligible_inspector) is accepted
    public async Task SAF27_GivenNoEligibleInspectorReminder_WhenClaimed_ThenAccepted()
    {
        var s = await SeedAsync();
        var n = await fx.AsAppAsync(s.E.X.Org, c => Sql.ExecAsync(c, InsertReminder, P(s, ("id", Guid.CreateVersion7()), ("kind", "no_eligible_inspector"), ("item", Guid.CreateVersion7()))));
        Assert.Equal(1, n);
    }

    [Fact] // SAF-27 NC: an unknown item type is still refused (reminder_log_item_type_check), and the restated list keeps every earlier value
    public async Task SAF27_GivenUnknownItemType_WhenClaimed_ThenRefusedAndListRestated()
    {
        var s = await SeedAsync();
        var ex = await fx.AsAppAsync(s.E.X.Org, c => Sql.RaisesAsync(c, InsertReminder, P(s, ("id", Guid.CreateVersion7()), ("kind", "no_eligible_inspectors"), ("item", Guid.CreateVersion7()))));
        Is(ex, "23514", "reminder_log_item_type_check");
        var def = await fx.AsAppAsync(s.E.X.Org, c => Sql.ScalarAsync<string>(c,
            "SELECT pg_get_constraintdef(oid) FROM pg_constraint WHERE conname = 'reminder_log_item_type_check' AND conrelid = 'app.reminder_log'::regclass"));
        foreach (var kind in new[]
                 {
                     "pm_instance", "pm_cycle", "clock", "inspection", "vendor_insurance_certificate", "stock_lot", "calibration_record", "clock_hours_warning",
                     "clock_escalation", "qualification", "work_order_permit", "controlled_document", "derived_validity", "timed_entry", "procedure_pin",
                     "permit_program_review", "no_eligible_inspector",
                 })
        {
            Assert.Contains($"'{kind}'", def);
        }
    }

    // ============================================================================ SAF-26 triggered_by and dedupe

    [Fact] // SAF-26: a use-triggered task records its triggering event code and record (stored as given)
    public async Task SAF26_GivenUseTriggeredTask_WhenInserted_ThenTriggeredByStored()
    {
        var s = await SeedAsync();
        var use = Guid.CreateVersion7();
        var row = await fx.AsAppAsync(s.E.X.Org, async c =>
        {
            var id = Guid.CreateVersion7();
            await Sql.ExecAsync(c, InsertTriggeredTask, P(s, ("id", id), ("t", s.Template), ("subject", s.Locked), ("role", s.Role), ("ev", "work_order.pinned"), ("ref", use)));
            return Assert.Single(await Sql.RowsAsync(c, "SELECT triggered_by_event, triggered_by_ref::text FROM app.review_task WHERE org_id = @o AND id = @id", ("o", s.E.X.Org), ("id", id)));
        });
        Assert.Equal($"work_order.pinned|{use}", row);
    }

    [Theory] // SAF-26: a triggering record without its event, or a blank event code, is refused (ck_review_task_triggered_by)
    [InlineData(null, true)]
    [InlineData("  ", false)]
    public async Task SAF26_GivenRefWithoutEventOrBlankEvent_WhenInserted_ThenRefused(string? ev, bool withRef)
    {
        var s = await SeedAsync();
        var ex = await fx.AsAppAsync(s.E.X.Org, c => Sql.RaisesAsync(c, InsertTriggeredTask,
            P(s, ("id", Guid.CreateVersion7()), ("t", s.Template), ("subject", s.Locked), ("role", s.Role), ("ev", ev), ("ref", withRef ? Guid.CreateVersion7() : null))));
        Is(ex, "23514");
        Assert.StartsWith("ck_review_task_triggered_by", ex.ConstraintName ?? string.Empty);
    }

    [Theory] // SAF-26: the trigger of a task is write-once from insert (WW003 immutable)
    [InlineData("triggered_by_event = 'lockout.record.opened'")]
    [InlineData("triggered_by_ref = '01900000-0000-7000-8000-0000000000aa'::uuid")]
    public async Task SAF26_GivenTriggeredTask_WhenTriggerChanged_ThenImmutable(string set)
    {
        var s = await SeedAsync();
        var ex = await fx.AsAppAsync(s.E.X.Org, async c =>
        {
            var id = Guid.CreateVersion7();
            await Sql.ExecAsync(c, InsertTriggeredTask, P(s, ("id", id), ("t", s.Template), ("subject", s.Locked), ("role", s.Role), ("ev", "work_order.pinned"), ("ref", Guid.CreateVersion7())));
            return await Sql.RaisesAsync(c, $"UPDATE app.review_task SET {set}, row_version = row_version + 1 WHERE org_id = @o AND id = @id", ("o", s.E.X.Org), ("id", id));
        });
        Is(ex, "WW003");
    }

    [Fact] // SAF-26 dedupe: two uses on the same day (two triggering records) make one open task per (org, template, subject): 23505 ux_review_task_open_subject (M116 NULLS NOT DISTINCT)
    public async Task SAF26_GivenOpenUseTask_WhenSecondUseInserted_ThenUniqueRefused()
    {
        var s = await SeedAsync();
        var ex = await fx.AsAppAsync(s.E.X.Org, async c =>
        {
            await Sql.ExecAsync(c, InsertTriggeredTask, P(s, ("id", Guid.CreateVersion7()), ("t", s.Template), ("subject", s.Locked), ("role", s.Role), ("ev", "work_order.pinned"), ("ref", Guid.CreateVersion7())));
            return await Sql.RaisesAsync(c, InsertTriggeredTask,
                P(s, ("id", Guid.CreateVersion7()), ("t", s.Template), ("subject", s.Locked), ("role", s.Role), ("ev", "lockout.record.opened"), ("ref", Guid.CreateVersion7())));
        });
        Is(ex, "23505", "ux_review_task_open_subject");
    }

    [Fact] // SAF-26 dedupe NC: another subject (another procedure) gets its own open task; a closed task does not block a new open one
    public async Task SAF26_GivenOtherSubjectOrDoneTask_WhenInserted_ThenAccepted()
    {
        var s = await SeedAsync();
        var n = await fx.AsAppAsync(s.E.X.Org, async c =>
        {
            var first = Guid.CreateVersion7();
            await Sql.ExecAsync(c, InsertTask, P(s, ("id", first), ("t", s.Template), ("subject", s.Locked), ("role", s.Role)));
            var other = await Sql.ExecAsync(c, InsertTask, P(s, ("id", Guid.CreateVersion7()), ("t", s.Template), ("subject", Guid.CreateVersion7()), ("role", s.Role)));
            await Sql.ExecAsync(c, "UPDATE app.review_task SET state = 'done', outcome = 'Inspected', completed_by = @u, completed_at = now(), row_version = row_version + 1 WHERE org_id = @o AND id = @id",
                ("o", s.E.X.Org), ("u", s.E.X.AdminAId), ("id", first));
            return other + await Sql.ExecAsync(c, InsertTask, P(s, ("id", Guid.CreateVersion7()), ("t", s.Template), ("subject", s.Locked), ("role", s.Role)));
        });
        Assert.Equal(2, n);
    }

    // ============================================================================ renews_on_complete

    [Fact] // successor after a certified inspection: renews_on_complete reads false when omitted, stores true when given, and an explicit null is refused 23502
    public async Task Renews_GivenTemplate_WhenRenewsOmittedGivenOrNull_ThenDefaultStoredOrRefused()
    {
        var s = await SeedAsync();
        var values = await fx.AsAppAsync(s.E.X.Org, async c =>
        {
            var plain = Guid.CreateVersion7();
            var renewing = Guid.CreateVersion7();
            await Sql.ExecAsync(c, InsertTemplate, P(s, ("id", plain), ("code", "qa.proc_inspection_plain"), ("role", s.Role)));
            await Sql.ExecAsync(c, InsertTemplateRenews, P(s, ("id", renewing), ("code", "qa.proc_inspection_first"), ("role", s.Role), ("renews", true)));
            return await Sql.RowsAsync(c, "SELECT code, renews_on_complete::text FROM app.review_task_template WHERE org_id = @o AND id = ANY(@ids) ORDER BY code",
                ("o", s.E.X.Org), ("ids", new[] { plain, renewing }));
        });
        Assert.Equal(["qa.proc_inspection_first|true", "qa.proc_inspection_plain|false"], values.Select(v => v.ToLowerInvariant()));
        var ex = await fx.AsAppAsync(s.E.X.Org, c => Sql.RaisesAsync(c, InsertTemplateRenews, P(s, ("id", Guid.CreateVersion7()), ("code", "qa.proc_inspection_null"), ("role", s.Role), ("renews", null))));
        Is(ex, "23502");
    }

    // ============================================================================ reused, not widened (catalog)

    [Fact] // S13: the spec's inspection_record link target is the existing kind "inspection" (M113); the inspection clock hangs from the review task (no pack_record clock subject)
    public async Task S13_GivenCatalog_WhenLinkAndClockKindsRead_ThenInspectionReusedAndNoPackRecordClock()
    {
        var s = await SeedAsync();
        var defs = await fx.AsAppAsync(s.E.X.Org, c => Sql.RowsAsync(c, """
            SELECT conname, pg_get_constraintdef(oid) FROM pg_constraint
            WHERE (conrelid = 'app.pack_record_link'::regclass AND conname = 'pack_record_link_link_kind_check')
               OR (conrelid = 'app.work_order_clock'::regclass AND conname = 'ck_work_order_clock_subject_kind')
            ORDER BY conname
            """));
        Assert.Equal(2, defs.Count);
        var clockKinds = defs.Single(d => d.StartsWith("ck_work_order_clock_subject_kind|", StringComparison.Ordinal));
        var linkKinds = defs.Single(d => d.StartsWith("pack_record_link_link_kind_check|", StringComparison.Ordinal));
        Assert.Contains("'review_task'", clockKinds);
        Assert.DoesNotContain("'pack_record'", clockKinds);
        Assert.Contains("'inspection'", linkKinds);
        Assert.Contains("'review_task'", linkKinds);
        Assert.DoesNotContain("'inspection_record'", linkKinds);
    }
}
