using Npgsql;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;

namespace Wrenchwell.Tests.Integration.Run7;

/// <summary>
/// Run 7 round R2b, CO-R7-15 I-1 (Run 3 ruling 1), CSE-26c guards and I-2.
/// I-1 seams assumed (entry, Gate 3): REVOKE DELETE FROM ww_app on app.work_request, request_contact, request_attachment,
/// request_status_history, comment and contact_mail_outbox; function rules.purge_request_family(p_record_ids uuid[]) RETURNS
/// integer, SECURITY DEFINER, owner ww_owner, search_path ending pg_temp, EXECUTE for ww_app only (PUBLIC revoked), deleting
/// the children then the work_request rows of the CURRENT organization (count returned), the delete-guard triggers still firing
/// inside it (WW002); owner policies ww_owner_purge (FOR DELETE, the six tables) and ww_owner_purge_read (FOR SELECT on
/// rules.purge_record, purge_policy, retention_stamp, legal_hold), each limited to app.org_id.
/// CSE-26c guards (test only): the exact set of tables on which ww_app holds DELETE (an allow-list with reasons), and the
/// ww_owner policy guard (every ww_owner policy either names app.org_id or is a documented non-tenant predicate).
/// I-2: every SECURITY DEFINER function in platform, app, rules, reporting ends its search_path with pg_temp.
/// </summary>
public sealed class R2bDeleteGrantTests(TestDatabase fx)
{
    private const string Fn = "rules.purge_request_family";

    private static readonly string[] SixTables =
        ["app.comment", "app.contact_mail_outbox", "app.request_attachment", "app.request_contact", "app.request_status_history", "app.work_request"];

    // ---------------------------------------------------------------------------------------------------------------- AC5 allow-lists

    /// <summary>
    /// CSE-26c (i): the tables on which ww_app holds DELETE after I-1, with the reason. A new DELETE grant fails the guard until it
    /// is listed here (a reviewed change). The six M035 request tables are NOT on the list (purged through rules.purge_request_family).
    /// </summary>
    public static readonly (string Table, string Reason)[] DeleteAllowList =
    [
        ("app.api_key", "M004 generated: key rows replaced on rotation"),
        ("app.asset_bom_line", "M008 generated: BOM line edit"),
        ("app.asset_closure", "M008 generated: closure table maintenance on move"),
        ("app.asset_edit_restriction_role", "M008 generated: restriction role list edit"),
        ("app.asset_pack_flag", "M008 generated: pack flag toggle"),
        ("app.asset_status_event", "M008 generated (retention-guarded)"),
        ("app.asset_tag_history", "M008 generated"),
        ("app.asset_transfer", "M008 generated"),
        ("app.automation_run", "M055: run log purge (retention-guarded; out of scope of CO-R7-15)"),
        ("app.automation_run_action", "M055: run log purge (retention-guarded; out of scope of CO-R7-15)"),
        ("app.badge_token", "M004 generated: badge replaced"),
        ("app.business_calendar_day", "M003 generated: calendar edit"),
        ("app.class_default_field", "M008 generated"),
        ("app.custom_field_value", "M008 generated"),
        ("app.delivery_log_entry", "M007 generated (retention-guarded)"),
        ("app.document", "M009 generated (retention-guarded)"),
        ("app.document_revision", "M009 generated (retention-guarded)"),
        ("app.file_object", "M003 generated: file purge (retention-guarded; out of scope of CO-R7-15)"),
        ("app.idempotency_key", "M007 generated: expiry sweep"),
        ("app.import_batch", "M010 generated: staging cleanup"),
        ("app.import_row_result", "M010 generated: staging cleanup"),
        ("app.label_print_record", "M008 generated"),
        ("app.location_closure", "M003 generated: closure table maintenance on move"),
        ("app.location_move", "M003 generated (retention-guarded; out of scope of CO-R7-15)"),
        ("app.location_node_type_allowed_parent", "M003 generated: configuration edit"),
        ("app.meter", "M009 generated"),
        ("app.meter_epoch", "M009 generated"),
        ("app.meter_reading", "M009 generated"),
        ("app.notification_preference", "M007 generated: preference reset"),
        ("app.outbox_message", "M007 generated: delivered outbox cleanup"),
        ("app.password_reset_request", "M004 generated: expiry sweep"),
        ("app.qualification", "M004 generated"),
        ("app.role_assignment", "M004 generated"),
        ("app.role_permission", "M004 generated: role edit"),
        ("app.saml_assertion_seen", "M027: replay cache expiry"),
        ("app.session", "M004 generated: sign-out and expiry"),
        ("app.site_scope", "M004 generated"),
        ("app.site_scope_site", "M004 generated"),
        ("app.stock_reservation", "M067: reservation release (retention-guarded; out of scope of CO-R7-15)"),
        ("app.user_grid_preference", "M007 generated: preference reset"),
        ("app.warranty", "M009 generated"),
        ("app.warranty_document", "M009 generated"),
        ("audit.export_manifest", "M005 generated (retention-guarded)"),
        ("rules.legal_hold", "M006 generated (retention-guarded)"),
        ("rules.purge_policy", "M006 generated"),
        ("rules.retention_stamp", "M006 generated"),
    ];

    private const string DeleteGrants = """
        SELECT table_schema || '.' || table_name FROM information_schema.role_table_grants
        WHERE grantee = 'ww_app' AND privilege_type = 'DELETE' AND table_schema IN ('platform','app','audit','rules','reporting')
        ORDER BY 1
        """;

    /// <summary>(table, policy) of every ww_owner policy allowed to use a predicate that does not name app.org_id (documented, non-tenant).</summary>
    private static readonly string[] NonTenantOwnerPolicies =
    [
        "rules.retention_policy:ww_owner_system", "rules.rule_set:ww_owner_system", "rules.rule_value:ww_owner_system",
        "app.notification_template:ww_owner_system",
        "app.intake_link:ww_owner_resolve", "app.request_contact:ww_owner_resolve", "app.work_request:ww_owner_resolve",
        "reporting.bi_login:ww_owner_registry", "app.kpi_definition:ww_owner_bi_lookup",
        // Run 14 M242 (disclosed alignment, H31): the definer read platform.latest_restore_at needs its owner SELECT policy on the platform register
        // (FOR SELECT TO ww_owner USING (kind = 'restore'), restore rows only), the M033 ww_owner_resolve precedent; it names no organization
        // because the function itself filters on app.org_id
        "platform.backup_restore_record:ww_owner_restore_read",
    ];

    /// <summary>(table, policy) of every ww_owner policy limited to the current organization (its expression names app.org_id).</summary>
    private static readonly string[] TenantOwnerPolicies =
    [
        "app.stock_balance:ww_owner_balance",
        .. SixTables.Select(t => $"{t}:ww_owner_purge"),
        "rules.purge_record:ww_owner_purge_read", "rules.purge_policy:ww_owner_purge_read", "rules.retention_stamp:ww_owner_purge_read", "rules.legal_hold:ww_owner_purge_read",
        // Run 8 K8-74: reviewed - each names app.org_id
        "app.mobile_device:ww_owner_retired_device_read", "app.mobile_refresh_token:ww_owner_token_purge", "app.mobile_sync_run:ww_owner_run_purge", "app.mobile_sync_state:ww_owner_state_purge", "app.push_registration:ww_owner_registration_purge",
    ];

    private const string OwnerPolicies = """
        SELECT n.nspname || '.' || c.relname || ':' || p.polname || '|' || p.polcmd::text || '|' || coalesce(pg_get_expr(p.polqual, p.polrelid), '')
        FROM pg_policy p JOIN pg_class c ON c.oid = p.polrelid JOIN pg_namespace n ON n.oid = c.relnamespace
        WHERE (SELECT oid FROM pg_roles WHERE rolname = 'ww_owner') = ANY(p.polroles)
        ORDER BY 1
        """;

    private static List<string> OwnerPolicyFindings(IEnumerable<string> rows)
    {
        var findings = new List<string>();
        foreach (var row in rows)
        {
            var parts = row.Split('|', 3);
            var key = parts[0];
            var expr = parts[2];
            var auditGuard = key.StartsWith("audit.", StringComparison.Ordinal) && key.EndsWith(":ww_owner_guard", StringComparison.Ordinal);
            if (auditGuard || NonTenantOwnerPolicies.Contains(key)) continue;
            if (TenantOwnerPolicies.Contains(key) && expr.Contains("app.org_id", StringComparison.Ordinal)) continue;
            findings.Add(row);
        }

        return findings;
    }

    [Fact] // CO-R7-15-AC5 (CSE-26c i, red until I-1): the tables on which ww_app holds DELETE equal the written allow-list exactly; the six M035 request tables are not on it
    public async Task CO_R7_15_AC5_GivenRealSchema_WhenDeleteGrantGuardRuns_ThenExactlyTheAllowList()
    {
        Assert.Empty(DeleteAllowList.Select(e => e.Table).Intersect(SixTables));
        await using var super = await fx.OpenAsync(DbRole.Super);
        var actual = await Sql.RowsAsync(super, DeleteGrants);
        var expected = DeleteAllowList.Select(e => e.Table).Order(StringComparer.Ordinal).ToList();
        var extra = actual.Except(expected).ToList();
        var missing = expected.Except(actual).ToList();
        Assert.True(extra.Count == 0 && missing.Count == 0,
            $"ww_app DELETE grants differ from the allow-list. Not listed: [{string.Join(", ", extra)}]; listed but not granted: [{string.Join(", ", missing)}]");
    }

    [Fact] // CO-R7-15-AC5 negative control: a scratch DELETE grant to ww_app on an unlisted table (inside a rolled-back transaction) is reported by the guard
    public async Task CO_R7_15_AC5_GivenScratchDeleteGrant_WhenGuardRuns_ThenReported()
    {
        await using var super = await fx.OpenAsync(DbRole.Super);
        await using var tx = await super.BeginTransactionAsync();
        await Sql.ExecAsync(super, "GRANT DELETE ON app.intake_link TO ww_app");
        var actual = await Sql.RowsAsync(super, DeleteGrants);
        await tx.RollbackAsync();
        Assert.Contains("app.intake_link", actual);
        Assert.DoesNotContain("app.intake_link", DeleteAllowList.Select(e => e.Table));
    }

    [Fact] // CO-R7-15-AC5 (CSE-26c ii, red until I-1): every ww_owner policy is either a documented non-tenant predicate or a listed policy whose expression names app.org_id; the I-1 owner policies exist (ww_owner_purge FOR DELETE on the six tables, ww_owner_purge_read FOR SELECT on the four rules tables)
    public async Task CO_R7_15_AC5_GivenRealSchema_WhenOwnerPolicyGuardRuns_ThenOnlyListedExpressions()
    {
        await using var super = await fx.OpenAsync(DbRole.Super);
        var rows = await Sql.RowsAsync(super, OwnerPolicies);
        var findings = OwnerPolicyFindings(rows);
        Assert.True(findings.Count == 0, "ww_owner policies outside the documented list: " + string.Join(" ;; ", findings));

        var keys = rows.Select(r => r.Split('|', 3)).ToDictionary(p => p[0], p => (Cmd: p[1], Expr: p[2]));
        foreach (var t in SixTables)
        {
            Assert.True(keys.TryGetValue($"{t}:ww_owner_purge", out var p), $"{t}: no ww_owner_purge policy");
            Assert.Equal("d", p.Cmd);
            Assert.Contains("app.org_id", p.Expr, StringComparison.Ordinal);
        }

        foreach (var t in new[] { "rules.purge_record", "rules.purge_policy", "rules.retention_stamp", "rules.legal_hold" })
        {
            Assert.True(keys.TryGetValue($"{t}:ww_owner_purge_read", out var p), $"{t}: no ww_owner_purge_read policy");
            Assert.Equal("r", p.Cmd);
        }
    }

    [Fact] // CO-R7-15-AC5 negative control: a scratch ww_owner policy USING (true) on a tenant table (rolled back) is reported by the owner-policy guard
    public async Task CO_R7_15_AC5_GivenScratchOwnerPolicy_WhenGuardRuns_ThenReported()
    {
        await using var super = await fx.OpenAsync(DbRole.Super);
        await using var tx = await super.BeginTransactionAsync();
        await Sql.ExecAsync(super, "CREATE POLICY ww_owner_scratch ON app.intake_reviewer AS PERMISSIVE FOR SELECT TO ww_owner USING (true)");
        var rows = await Sql.RowsAsync(super, OwnerPolicies);
        await tx.RollbackAsync();
        Assert.Contains(OwnerPolicyFindings(rows), r => r.StartsWith("app.intake_reviewer:ww_owner_scratch|", StringComparison.Ordinal));
    }

    // ---------------------------------------------------------------------------------------------------------------- AC6 helpers

    /// <summary>A spam request of the Tq organization with a contact, a photo attachment, status history, a comment and contact mail (API-built).</summary>
    private async Task<(Tq.Ctx X, Guid Request)> SpamRequestAsync(string key)
    {
        var x = await Tq.SetupAsync(fx, key);
        await using var sink = new SmtpSink();
        var link = await Tq.OpenLinkAsync(x, sink);
        var (k, _) = await Tq.PublicRequestWithPhotosAsync(fx, x, sink, link, 1);
        await Tq.CommentOkAsync(x.Admin, k.Id, "Internal: spam check");
        await Tq.ActOkAsync(x.Admin, k.Id, "spam", new { reason = "Bot text" });
        foreach (var t in SixTables) Assert.True(await RowsOfAsync(x.Org, t, k.Id) >= 1, $"fixture: {t} has a row of the request");
        return (x, k.Id);
    }

    private static string KeyColumn(string table) => table switch
    {
        "app.work_request" => "id",
        "app.comment" => "subject_id",
        _ => "request_id",
    };

    private Task<long> RowsOfAsync(Guid org, string table, Guid request) =>
        fx.CountAsync(org, $"SELECT count(*) FROM {table} WHERE {KeyColumn(table)} = @r", ("r", request));

    /// <summary>Inside the caller's transaction: an approved purge policy of work_request and a purge record; sets app.purge_record_id.</summary>
    private static async Task PurgeContextAsync(NpgsqlConnection c, Guid org, Guid admin)
    {
        Guid policy = Guid.CreateVersion7(), pr = Guid.CreateVersion7();
        var type = await Sql.ScalarAsync<Guid>(c, "SELECT id FROM rules.record_type WHERE code = 'work_request'");
        await Sql.ExecAsync(c, """
            INSERT INTO rules.purge_policy (org_id, id, record_type_id, criteria, approved_by, approved_at, status, preview_result, created_by, updated_by)
            VALUES (@o, @id, @t, '{"status":"eligible_kept","held":false}', @u, now(), 'approved', '{}'::jsonb, @a, @a)
            """, ("o", org), ("id", policy), ("t", type), ("u", admin), ("a", SystemActor.Id));
        await Sql.ExecAsync(c, """
            INSERT INTO rules.purge_record (org_id, id, purge_policy_id, record_type_id, records_purged, rule_version, approved_by, executed_by, executed_at, manifest_hash, dry_run_ref, created_by, updated_by)
            VALUES (@o, @id, @p, @t, 1, 1, @u, @u, now(), repeat('0', 64), uuidv7(), @a, @a)
            """, ("o", org), ("id", pr), ("p", policy), ("t", type), ("u", admin), ("a", SystemActor.Id));
        await Sql.ExecAsync(c, "SELECT set_config('app.purge_record_id', @p, true)", ("p", pr.ToString()));
    }

    private static Task<int> PurgeAsync(NpgsqlConnection c, params Guid[] ids) =>
        Sql.ScalarAsync<int>(c, $"SELECT {Fn}(@ids)", ("ids", ids));

    // ================================================================================================================ AC6

    [Fact] // CO-R7-15-AC6 (I-1, red): ww_app gets 42501 permission denied on a direct DELETE of each of the six tables (RED today: the grant exists and the guard answers WW002); the rows stay
    public async Task CO_R7_15_AC6_GivenSpamRequestFamily_WhenDeletedDirectlyAsApp_Then42501OnEachTable()
    {
        var (x, id) = await SpamRequestAsync("r7-2b-del-direct");
        var states = new List<string>();
        foreach (var t in SixTables)
        {
            var ex = await fx.AsAppAsync(x.Org, c => Sql.RaisesAsync(c, $"DELETE FROM {t} WHERE {KeyColumn(t)} = @r", ("r", id)));
            states.Add($"{t}:{ex.SqlState}");
        }

        Assert.Equal(SixTables.Select(t => $"{t}:42501"), states);
        foreach (var t in SixTables) Assert.True(await RowsOfAsync(x.Org, t, id) >= 1, $"{t}: the row stays");
    }

    [Fact] // CO-R7-15-AC6 (I-1, red): inside an approved purge context of an eligible, expired, unheld spam request, rules.purge_request_family deletes the request and its children (returns 1); called from organization B's context with A's id it deletes nothing (0)
    public async Task CO_R7_15_AC6_GivenEligibleSpamRequest_WhenPurgedThroughFunction_ThenFamilyGoneAndOtherOrgUntouched()
    {
        var (x, id) = await SpamRequestAsync("r7-2b-del-fn");
        await fx.BackdateStampAsync(x.Org, id, new DateOnly(2020, 1, 1));
        await R2.OkJsonAsync(await x.Admin.PostAsync("/api/v1/records/eligibility/run", null));

        var crossOrg = await Tq.SetupAsync(fx, "r7-2b-del-fn-b");
        var other = await fx.AsAppAsync(crossOrg.Org, async c =>
        {
            await PurgeContextAsync(c, crossOrg.Org, crossOrg.R.O.Org.AdminId);
            return await PurgeAsync(c, id);
        });
        Assert.Equal(0, other);
        Assert.Equal(1L, await RowsOfAsync(x.Org, "app.work_request", id));

        var result = await fx.AsAppAsync(x.Org, async c =>
        {
            await PurgeContextAsync(c, x.Org, x.R.O.Org.AdminId);
            var n = await PurgeAsync(c, id);
            var left = new List<string>();
            foreach (var t in SixTables) left.Add($"{t}:{await Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM {t} WHERE {KeyColumn(t)} = @r", ("r", id))}");
            return (n, left);
        }); // rolled back: the fixture is not committed
        Assert.Equal(1, result.n);
        Assert.Equal(SixTables.Select(t => $"{t}:0"), result.left);
    }

    [Theory] // CO-R7-15-AC6 (I-1, red): passed to the function inside a purge context, an open (non-terminal) request, an unexpired spam request and a held spam request are refused by the delete guard (WW002); nothing is deleted
    [InlineData("open")]
    [InlineData("unexpired")]
    [InlineData("held")]
    public async Task CO_R7_15_AC6_GivenNotPurgeableRequest_WhenPassedToFunction_ThenGuardRefusesWW002(string kind)
    {
        var x = await Tq.SetupAsync(fx, $"r7-2b-del-g-{kind}");
        var id = await Tq.StaffRequestAsync(x);
        if (kind != "open") await Tq.ActOkAsync(x.Admin, id, "spam", new { reason = "Junk" });
        if (kind == "held")
        {
            await fx.BackdateStampAsync(x.Org, id, new DateOnly(2020, 1, 1));
            await R2.OkJsonAsync(await x.Admin.PostAsync("/api/v1/records/eligibility/run", null));
        }

        var ex = await fx.AsAppAsync(x.Org, async c =>
        {
            if (kind == "held")
            {
                await Sql.ExecAsync(c, """
                    INSERT INTO rules.legal_hold (org_id, id, scope_kind, scope_record_id, reason, placed_by, created_by, updated_by)
                    VALUES (@o, uuidv7(), 'record', @r, 'Claim pending', @u, @a, @a)
                    """, ("o", x.Org), ("r", id), ("u", x.R.O.Org.AdminId), ("a", SystemActor.Id));
            }

            await PurgeContextAsync(c, x.Org, x.R.O.Org.AdminId);
            return await Sql.RaisesAsync(c, $"SELECT {Fn}(@ids)", ("ids", new[] { id }));
        });
        Assert.True(ex.SqlState == "WW002", $"{kind}: expected WW002 from the delete guard, got {ex.SqlState} {ex.MessageText}");
        Assert.Equal(1L, await RowsOfAsync(x.Org, "app.work_request", id));
    }

    [Fact] // CO-R7-15-AC6 (I-1 definer, red): rules.purge_request_family(uuid[]) returns integer, is SECURITY DEFINER owned by ww_owner with search_path ending pg_temp, EXECUTE for ww_app, not for ww_operator (PUBLIC revoked)
    public async Task CO_R7_15_AC6_GivenPurgeFunction_WhenCatalogRead_ThenDefinerAsDesigned()
    {
        await using var super = await fx.OpenAsync(DbRole.Super);
        var meta = Assert.Single(await Sql.RowsAsync(super, """
            SELECT pg_get_function_identity_arguments(p.oid) || '|' || format_type(p.prorettype, NULL) || '|' || p.prosecdef || '|' || pg_get_userbyid(p.proowner)
                   || '|' || array_to_string(p.proconfig, ';') || '|' || has_function_privilege('ww_app', p.oid, 'EXECUTE') || '|' || has_function_privilege('ww_operator', p.oid, 'EXECUTE')
            FROM pg_proc p JOIN pg_namespace n ON n.oid = p.pronamespace
            WHERE n.nspname = 'rules' AND p.proname = 'purge_request_family'
            """)).Split('|');
        Assert.Equal("p_record_ids uuid[]", meta[0]);
        Assert.Equal("integer", meta[1]);
        Assert.Equal("true", meta[2], ignoreCase: true); // Developer (disclosed): Postgres ::text gives "true"
        Assert.Equal("ww_owner", meta[3]);
        Assert.Matches(@"search_path=.*pg_temp\s*$", meta[4]);
        Assert.Equal("true", meta[5], ignoreCase: true); // Developer (disclosed): Postgres ::text gives "true"
        Assert.Equal("false", meta[6], ignoreCase: true); // Developer (disclosed): Postgres ::text gives "false"
    }

    // ================================================================================================================ AC8 (I-2)

    private const string DefinersWithoutPgTemp = """
        SELECT n.nspname || '.' || p.proname || '(' || pg_get_function_identity_arguments(p.oid) || ')'
        FROM pg_proc p JOIN pg_namespace n ON n.oid = p.pronamespace
        WHERE p.prosecdef AND n.nspname IN ('platform','app','rules','reporting')
          AND NOT EXISTS (SELECT 1 FROM unnest(coalesce(p.proconfig, '{}'::text[])) cfg WHERE cfg ~ '^search_path=.*pg_temp\s*$')
        ORDER BY 1
        """;

    [Fact] // CO-R7-15-AC8 (I-2, red): every SECURITY DEFINER function in platform, app, rules and reporting ends its search_path with pg_temp (RED today: resolve_intake_link, resolve_request_confirm_token, resolve_request_status, resolve_request_resend)
    public async Task CO_R7_15_AC8_GivenRealSchema_WhenDefinerSearchPathGuardRuns_ThenEveryOneEndsWithPgTemp()
    {
        await using var super = await fx.OpenAsync(DbRole.Super);
        var offenders = await Sql.RowsAsync(super, DefinersWithoutPgTemp);
        Assert.True(offenders.Count == 0, "SECURITY DEFINER functions whose search_path does not end with pg_temp: " + string.Join(", ", offenders));
        Assert.Equal(4L, await Sql.ScalarAsync<long>(super, """
            SELECT count(*) FROM pg_proc p JOIN pg_namespace n ON n.oid = p.pronamespace
            WHERE n.nspname = 'platform' AND p.prosecdef
              AND p.proname IN ('resolve_intake_link','resolve_request_confirm_token','resolve_request_status','resolve_request_resend')
            """)); // control: the four functions are still there (ALTER FUNCTION, not dropped)
    }

    [Fact] // CO-R7-15-AC8 negative control: a scratch SECURITY DEFINER function pinned to "pg_catalog, app" (rolled back) is reported by the guard
    public async Task CO_R7_15_AC8_GivenScratchDefinerWithoutPgTemp_WhenGuardRuns_ThenReported()
    {
        await using var super = await fx.OpenAsync(DbRole.Super);
        await using var tx = await super.BeginTransactionAsync();
        await Sql.ExecAsync(super, "CREATE FUNCTION app.qa_scratch_definer() RETURNS integer LANGUAGE sql SECURITY DEFINER SET search_path = pg_catalog, app AS $$ SELECT 1 $$");
        var offenders = await Sql.RowsAsync(super, DefinersWithoutPgTemp);
        await tx.RollbackAsync();
        Assert.Contains("app.qa_scratch_definer()", offenders);
    }
}
