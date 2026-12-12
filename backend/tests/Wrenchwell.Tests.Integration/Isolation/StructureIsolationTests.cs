using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Isolation;

/// <summary>
/// R4 organization isolation (PLT-09; AST-01 AC6, AST-09 AC6, AST-10 AC6, AST-29 AC5): organization A cannot read, change or
/// move B's location nodes, node types, classes, criticality levels or downtime rates by id (404, no existence hint), never
/// sees them in lists or search, and row-level security refuses a direct cross-organization write. Each RLS case has a
/// negative control: the same statement in B's own context does change B's rows.
/// </summary>
public sealed class StructureIsolationTests(TestDatabase fx)
{
    private sealed record BData(Guid Node, Guid Child, Guid Type, Guid Class, Guid Level, Guid Field);

    private static async Task<BData> SeedBAsync(TestDatabase fx, ApprovalOrg b)
    {
        var admin = await fx.AdminAsync(b);
        var (building, _, room) = await fx.StandardTypesAsync(b);
        var node = await R4.NodeAsync(admin, "Bravo secret hall", building, b.Org.SiteId, "BSH");
        var child = await R4.NodeAsync(admin, "Bravo secret room", room, node, "BSR");
        var other = await R4.NodeAsync(admin, "Bravo annex", building, b.Org.SiteId, "BAX");
        await R2.OkJsonAsync(await R4.MoveAsync(admin, child, other, "Bravo move")); // a location_move row for B
        var field = R4.Id(await R2.OkJsonAsync(await admin.PostAsync("/api/v1/config/custom-fields", new { appliesTo = "asset", label = "Bravo maker", dataKind = "text", required = false })));
        var cls = await R4.ClassAsync(admin, "Bravo secret class", new
        {
            downtimeRatePerHour = 99m, defaultFields = new[] { new { customFieldDefinitionId = field, defaultValue = "x", required = false } },
        });
        var level = R4.Id((await R2.OkJsonAsync(await admin.GetAsync("/api/v1/criticality")))["levels"]![0]);
        // M028 (SA21): one open custody record of a synthetic asset for B, so the custody_record row below has a row to reach
        var asset = await fx.AssetAsync(b.Org.OrgId, cls, node, "BCUS-1");
        await fx.AsAppAsync(b.Org.OrgId, c => Sql.ExecAsync(c, """
            INSERT INTO app.custody_record (org_id, id, asset_id, holder_user_id, checked_out_by, site_id, location_out_id, checked_out_at, due_back_at,
                                            condition_out, created_by, updated_by)
            VALUES (@o, uuidv7(), @asset, @tech, @admin, @site, @loc, now(), now() + interval '1 day', 'good', @tech, @tech)
            """, ("o", b.Org.OrgId), ("asset", asset), ("tech", b.Org.TechId), ("admin", b.Org.AdminId), ("site", b.Org.SiteId), ("loc", node)), commit: true);
        // M030 (Run 3 R1a): one work order of B with an asset line, a status event and a clock, so the work order rows below have
        // rows to reach (the type, priority and status settings come from B's provisioning)
        await fx.AsAppAsync(b.Org.OrgId, c => Sql.ExecAsync(c, """
            WITH v AS (
              SELECT (SELECT v.id FROM app.config_list_value v JOIN app.config_list l ON l.id = v.list_id
                      WHERE l.owning_area = 'work_orders' AND l.name_normalized = 'work order type' AND v.code = 'corrective') AS type_id,
                     (SELECT v.id FROM app.config_list_value v JOIN app.config_list l ON l.id = v.list_id
                      WHERE l.owning_area = 'work_orders' AND l.name_normalized = 'work order priority' AND v.code = 'routine') AS priority_id),
            wo AS (
              INSERT INTO app.work_order (org_id, id, number, title, site_id, location_id, type_id, closeout_level, priority_id, qr_code, created_by, updated_by)
              SELECT @o, uuidv7(), 'BWO-000001', 'Bravo secret order', @site, @loc, v.type_id, 'breakdown', v.priority_id, 'BravoQr00001', @admin, @admin FROM v
              RETURNING id, priority_id),
            line AS (
              INSERT INTO app.work_order_asset (org_id, id, work_order_id, asset_id, sequence, created_by, updated_by)
              SELECT @o, uuidv7(), wo.id, @asset, 1, @admin, @admin FROM wo RETURNING id),
            ev AS (
              INSERT INTO app.work_order_status_event (org_id, id, work_order_id, to_status, transition, occurred_at, actor_user_id, created_by, updated_by)
              SELECT @o, uuidv7(), wo.id, 'draft', 'create', now(), @admin, @admin, @admin FROM wo RETURNING id)
            INSERT INTO app.work_order_clock (org_id, id, work_order_id, priority_value_id, created_by, updated_by)
            SELECT @o, uuidv7(), wo.id, wo.priority_id, @admin, @admin FROM wo
            """, ("o", b.Org.OrgId), ("asset", asset), ("admin", b.Org.AdminId), ("site", b.Org.SiteId), ("loc", node)), commit: true);
        // M033 (Run 3 R2a): one intake link of B with a reviewer, one anonymous request with its contact, an attachment (a
        // stored file) and a status history row, so the request rows below have rows to reach
        await fx.AsAppAsync(b.Org.OrgId, c => Sql.ExecAsync(c, """
            WITH l AS (
              INSERT INTO app.intake_link (org_id, id, site_id, label, token_hash, scope_location_id, created_by, updated_by)
              VALUES (@o, uuidv7(), @site, 'Bravo poster', sha256(convert_to(gen_random_uuid()::text, 'UTF8')), @loc, @admin, @admin) RETURNING id),
            rv AS (
              INSERT INTO app.intake_reviewer (org_id, id, link_id, user_id, kind, created_by, updated_by)
              SELECT @o, uuidv7(), l.id, @admin, 'designated', @admin, @admin FROM l RETURNING id),
            r AS (
              INSERT INTO app.work_request (org_id, id, reference_code, status, source, site_id, location_id, description, submitted_description,
                                            requester_kind, contact_id, intake_link_id, submitted_at, created_by, updated_by)
              SELECT @o, @rid, 'BRAVO001', 'awaiting_confirmation', 'link', @site, @loc, 'Bravo secret leak', 'Bravo secret leak',
                     'contact', @cid, l.id, now(), @admin, @admin FROM l RETURNING id),
            rc AS (
              INSERT INTO app.request_contact (org_id, id, request_id, contact_name, contact_email, created_by, updated_by)
              SELECT @o, @cid, r.id, 'Bravo caller', 'bravo.caller@example.test', @admin, @admin FROM r RETURNING id),
            f AS (
              INSERT INTO app.file_object (org_id, id, original_name, content_type, size_bytes, sha256, storage_key, scan_status, created_by, updated_by)
              VALUES (@o, uuidv7(), 'bravo.jpg', 'image/jpeg', 10, repeat('a', 64), @o::text || '/bravo-request.jpg', 'pending_scan', @admin, @admin) RETURNING id),
            att AS (
              INSERT INTO app.request_attachment (org_id, id, request_id, file_id, sniffed_type, size_bytes, ordinal, added_by_kind, created_by, updated_by)
              SELECT @o, uuidv7(), r.id, f.id, 'image/jpeg', 10, 1, 'contact', @admin, @admin FROM r, f RETURNING id)
            INSERT INTO app.request_status_history (org_id, id, request_id, to_status, transition, actor_kind, occurred_at, created_by, updated_by)
            SELECT @o, uuidv7(), r.id, 'awaiting_confirmation', 'submit_public', 'contact', now(), @admin, @admin FROM r
            """, ("o", b.Org.OrgId), ("rid", Guid.CreateVersion7()), ("cid", Guid.CreateVersion7()), ("admin", b.Org.AdminId), ("site", b.Org.SiteId), ("loc", node)), commit: true);
        // M034 (Run 3 R2b): a team of B, a request category with its form version 1 (one statement: the deferred current-version
        // key is met at commit), a routing rule, the site queue and a work order custom field requirement, so the M034 rows below
        // have rows to reach
        await fx.AsAppAsync(b.Org.OrgId, c => Sql.ExecAsync(c, """
            WITH t AS (
              INSERT INTO app.team (org_id, id, name, site_id, created_by, updated_by)
              VALUES (@o, uuidv7(), 'Bravo secret crew', @site, @admin, @admin) RETURNING id),
            cat AS (
              INSERT INTO app.request_category (org_id, id, name, default_team_id, created_by, updated_by)
              SELECT @o, uuidv7(), 'Bravo secret category', t.id, @admin, @admin FROM t RETURNING id),
            ver AS (
              INSERT INTO app.request_category_version (org_id, id, category_id, version, fields, created_by, updated_by)
              SELECT @o, uuidv7(), cat.id, 1, '[]'::jsonb, @admin, @admin FROM cat RETURNING id),
            rr AS (
              INSERT INTO app.request_routing_rule (org_id, id, site_id, category_id, location_id, team_id, created_by, updated_by)
              SELECT @o, uuidv7(), @site, cat.id, @loc, t.id, @admin, @admin FROM cat, t RETURNING id),
            sq AS (
              INSERT INTO app.request_site_queue (org_id, id, site_id, team_id, created_by, updated_by)
              SELECT @o, uuidv7(), @site, t.id, @admin, @admin FROM t RETURNING id),
            def AS (
              INSERT INTO app.custom_field_definition (org_id, id, applies_to, label, data_kind, created_by, updated_by)
              VALUES (@o, uuidv7(), 'work_order', 'Bravo secret meter reading', 'text', @admin, @admin) RETURNING id)
            INSERT INTO app.custom_field_type_requirement (org_id, id, definition_id, type_value_id, required_at, created_by, updated_by)
            SELECT @o, uuidv7(), def.id, v.id, 'start', @admin, @admin
            FROM def, app.config_list_value v JOIN app.config_list l ON l.id = v.list_id
            WHERE l.owning_area = 'work_orders' AND l.name_normalized = 'work order type' AND v.code = 'corrective'
            """, ("o", b.Org.OrgId), ("admin", b.Org.AdminId), ("site", b.Org.SiteId), ("loc", node)), commit: true);
        // M035 (Run 3 R3a; disclosed Database Engineer edit): an internal comment on B's request, a queued requester email of
        // that request (no address, ids only) and an attachment link on B's work order, so the M035 rows below have rows to reach
        await fx.AsAppAsync(b.Org.OrgId, c => Sql.ExecAsync(c, """
            WITH r AS (SELECT id, site_id, contact_id FROM app.work_request WHERE org_id = @o AND reference_code = 'BRAVO001'),
            cm AS (
              INSERT INTO app.comment (org_id, id, subject_type, subject_id, site_id, author_kind, author_user_id, body, occurred_at, created_by, updated_by)
              SELECT @o, uuidv7(), 'request', r.id, r.site_id, 'user', @admin, 'Bravo secret note', now(), @admin, @admin FROM r RETURNING id),
            mo AS (
              INSERT INTO app.contact_mail_outbox (org_id, id, request_id, contact_id, kind, payload, created_by, updated_by)
              SELECT @o, uuidv7(), r.id, r.contact_id, 'confirm', '{"reference":"BRAVO001"}'::jsonb, @admin, @admin FROM r RETURNING id),
            f AS (
              INSERT INTO app.file_object (org_id, id, original_name, content_type, size_bytes, sha256, storage_key, scan_status, created_by, updated_by)
              VALUES (@o, uuidv7(), 'bravo-wo.jpg', 'image/jpeg', 10, repeat('b', 64), @o::text || '/bravo-wo.jpg', 'not_scanned', @admin, @admin) RETURNING id)
            INSERT INTO app.work_order_attachment (org_id, id, work_order_id, file_id, label, created_by, updated_by)
            SELECT @o, uuidv7(), (SELECT w.id FROM app.work_order w WHERE w.org_id = @o ORDER BY w.id LIMIT 1), f.id, 'before', @admin, @admin FROM f
            """, ("o", b.Org.OrgId), ("admin", b.Org.AdminId)), commit: true);
        // M036 (Run 3 R3b; disclosed Database Engineer edit): an assignment of B's technician and a pending approval round on
        // B's work order, so the M036 rows below have rows to reach
        await fx.AsAppAsync(b.Org.OrgId, c => Sql.ExecAsync(c, """
            WITH w AS (SELECT id FROM app.work_order WHERE org_id = @o ORDER BY id LIMIT 1),
            asg AS (
              INSERT INTO app.work_order_assignment (org_id, id, work_order_id, assignee_user_id, assigned_by, created_by, updated_by)
              SELECT @o, uuidv7(), w.id, @tech, @admin, @admin, @admin FROM w RETURNING id)
            INSERT INTO app.work_order_approval (org_id, id, work_order_id, type_required, estimate_snapshot, created_by, updated_by)
            SELECT @o, uuidv7(), w.id, true, 1200.00, @admin, @admin FROM w
            """, ("o", b.Org.OrgId), ("tech", b.Org.TechId), ("admin", b.Org.AdminId)), commit: true);
        // M037 (Run 3 R4a; disclosed Database Engineer edit): a checklist template with a draft version, a step, a safety item and
        // an attachment rule, a permit template, a work order template, a copied step and a safety item on B's work order, a
        // follow-up order with its origin step, and an inspection record with one reading, so the M037 rows below have rows to reach
        await fx.AsAppAsync(b.Org.OrgId, async c =>
        {
            (string, object?) O = ("o", b.Org.OrgId), Admin = ("admin", b.Org.AdminId);
            Guid t = Guid.CreateVersion7(), v = Guid.CreateVersion7(), st = Guid.CreateVersion7(), pt = Guid.CreateVersion7(), ws = Guid.CreateVersion7(),
                fu = Guid.CreateVersion7(), rec = Guid.CreateVersion7();
            var w = await Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.work_order WHERE org_id = @o ORDER BY id LIMIT 1", O);
            await Sql.ExecAsync(c, """
                INSERT INTO app.checklist_template (org_id, id, name, kind, produces_inspection_record, created_by, updated_by)
                VALUES (@o, @t, 'Bravo secret checklist', 'inspection', true, @admin, @admin)
                """, O, ("t", t), Admin);
            await Sql.ExecAsync(c, "INSERT INTO app.checklist_template_version (org_id, id, template_id, version_no, created_by, updated_by) VALUES (@o, @v, @t, 1, @admin, @admin)",
                O, ("v", v), ("t", t), Admin);
            await Sql.ExecAsync(c, """
                INSERT INTO app.checklist_template_step (org_id, id, version_id, sequence, step_type, label, created_by, updated_by)
                VALUES (@o, @st, @v, 1, 'check', 'Bravo secret step', @admin, @admin)
                """, O, ("st", st), ("v", v), Admin);
            await Sql.ExecAsync(c, """
                INSERT INTO app.checklist_template_safety_item (org_id, id, version_id, sequence, kind, text, created_by, updated_by)
                VALUES (@o, uuidv7(), @v, 1, 'hazard', 'Bravo secret hazard', @admin, @admin)
                """, O, ("v", v), Admin);
            await Sql.ExecAsync(c, """
                INSERT INTO app.checklist_template_attachment (org_id, id, template_id, target_kind, asset_class_id, created_by, updated_by)
                VALUES (@o, uuidv7(), @t, 'asset_class', @cls, @admin, @admin)
                """, O, ("t", t), ("cls", cls), Admin);
            await Sql.ExecAsync(c, "INSERT INTO app.permit_template (org_id, id, name, created_by, updated_by) VALUES (@o, @p, 'Bravo secret permit', @admin, @admin)",
                O, ("p", pt), Admin);
            await Sql.ExecAsync(c, """
                INSERT INTO app.work_order_template (org_id, id, name, title, checklist_template_id, created_by, updated_by)
                VALUES (@o, uuidv7(), 'Bravo secret template', 'Bravo secret order', @t, @admin, @admin)
                """, O, ("t", t), Admin);
            await Sql.ExecAsync(c, """
                INSERT INTO app.work_order_step (org_id, id, work_order_id, sequence, source_template_id, source_version_id, source_step_id, step_type, label, created_by, updated_by)
                VALUES (@o, @ws, @w, 1, @t, @v, @st, 'check', 'Bravo secret step', @admin, @admin)
                """, O, ("ws", ws), ("w", w), ("t", t), ("v", v), ("st", st), Admin);
            await Sql.ExecAsync(c, """
                INSERT INTO app.work_order_safety_item (org_id, id, work_order_id, sequence, origin, kind, permit_template_id, legally_required, created_by, updated_by)
                VALUES (@o, uuidv7(), @w, 1, 'planner', 'permit', @p, false, @admin, @admin)
                """, O, ("w", w), ("p", pt), Admin);
            await Sql.ExecAsync(c, """
                INSERT INTO app.work_order (org_id, id, number, title, site_id, location_id, type_id, closeout_level, priority_id, qr_code, source, parent_work_order_id, parent_step_id, created_by, updated_by)
                SELECT @o, @fu, 'BWO-000002', 'Bravo secret follow-up', p.site_id, p.location_id, p.type_id, p.closeout_level, p.priority_id, 'BravoQr00002', 'failed_step', p.id, @ws, @admin, @admin
                FROM app.work_order p WHERE p.org_id = @o AND p.id = @w
                """, O, ("fu", fu), ("w", w), ("ws", ws), Admin);
            await Sql.ExecAsync(c, """
                INSERT INTO app.work_order_origin_step (org_id, id, work_order_id, parent_work_order_id, parent_step_id, created_by, updated_by)
                VALUES (@o, uuidv7(), @fu, @w, @ws, @admin, @admin)
                """, O, ("fu", fu), ("w", w), ("ws", ws), Admin);
            await Sql.ExecAsync(c, """
                INSERT INTO app.inspection_record (org_id, id, work_order_id, checklist_template_id, checklist_version_id, occurred_at, inspector_user_id, inspector_name, result, created_by, updated_by)
                VALUES (@o, @rec, @w, @t, @v, now(), @admin, 'Bravo inspector', 'pass', @admin, @admin)
                """, O, ("rec", rec), ("w", w), ("t", t), ("v", v), Admin);
            return await Sql.ExecAsync(c, """
                INSERT INTO app.inspection_reading (org_id, id, record_id, step_id, sequence, step_type, result, label, created_by, updated_by)
                VALUES (@o, uuidv7(), @rec, @ws, 1, 'check', 'passed', 'Bravo secret step', @admin, @admin)
                """, O, ("rec", rec), ("ws", ws), Admin);
        }, commit: true);
        // M038 (Run 3 R4b; disclosed Database Engineer edit): a signature of B's work order, a safety acknowledgement and a
        // permit on it, so the M038 rows below have rows to reach
        await fx.AsAppAsync(b.Org.OrgId, async c =>
        {
            (string, object?) O = ("o", b.Org.OrgId), Admin = ("admin", b.Org.AdminId);
            var w = await Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.work_order WHERE org_id = @o ORDER BY id LIMIT 1", O);
            var pt = await Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.permit_template WHERE org_id = @o ORDER BY id LIMIT 1", O);
            var meaning = await Sql.ScalarAsync<Guid>(c, """
                SELECT v.id FROM app.config_list_value v JOIN app.config_list l ON l.id = v.list_id
                WHERE l.owning_area = 'checklists' AND l.name_normalized = 'signature meaning' AND v.code = 'completed'
                """);
            await Sql.ExecAsync(c, """
                INSERT INTO app.signature (org_id, id, work_order_id, subject_type, subject_id, signer_user_id, signer_name, signer_role, meaning_id, meaning_label,
                                           auth_method, device_class, occurred_at, record_hash, created_by, updated_by)
                VALUES (@o, uuidv7(), @w, 'work_order', @w, @admin, 'Bravo signer', 'completer', @m, 'Completed', 'session', 'personal', now(), sha256('Bravo'::bytea), @admin, @admin)
                """, O, ("w", w), ("m", meaning), Admin);
            await Sql.ExecAsync(c, """
                INSERT INTO app.work_order_safety_ack (org_id, id, work_order_id, user_id, occurred_at, snapshot, created_by, updated_by)
                VALUES (@o, uuidv7(), @w, @admin, now(), '[{"kind":"hazard","text":"Bravo secret hazard"}]'::jsonb, @admin, @admin)
                """, O, ("w", w), Admin);
            return await Sql.ExecAsync(c, """
                INSERT INTO app.work_order_permit (org_id, id, work_order_id, permit_template_id, permit_number, issued_at, expires_at, entered_by, created_by, updated_by)
                VALUES (@o, uuidv7(), @w, @p, 'BRAVO-1', now(), now() + interval '8 hours', @admin, @admin, @admin)
                """, O, ("w", w), ("p", pt), Admin);
        }, commit: true);
        // M039 (Run 3 R5a; disclosed Database Engineer edit): a labor rate of B's Technician role, a running timer and a stopped
        // manual time entry with a fix request on B's first work order, a part line on its asset line and an other cost, so the
        // M039 rows below have rows to reach
        await fx.AsAppAsync(b.Org.OrgId, async c =>
        {
            (string, object?) O = ("o", b.Org.OrgId), Admin = ("admin", b.Org.AdminId), Tech = ("tech", b.Org.TechId);
            var w = await Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.work_order WHERE org_id = @o ORDER BY id LIMIT 1", O);
            var line = await Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.work_order_asset WHERE org_id = @o AND work_order_id = @w ORDER BY id LIMIT 1", O, ("w", w));
            var role = await Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.role WHERE org_id = @o AND name = 'Technician'", O);
            var category = await Sql.ScalarAsync<Guid>(c, """
                SELECT v.id FROM app.config_list_value v JOIN app.config_list l ON l.id = v.list_id
                WHERE l.owning_area = 'work_orders' AND l.name_normalized = 'other cost category' AND v.code = 'contractor'
                """);
            Guid rate = Guid.CreateVersion7(), entry = Guid.CreateVersion7();
            await Sql.ExecAsync(c, """
                INSERT INTO app.labor_rate (org_id, id, role_id, rate_per_hour_usd, effective_from, created_by, updated_by)
                VALUES (@o, @r, @role, 40, DATE '2026-01-01', @admin, @admin)
                """, O, ("r", rate), ("role", role), Admin);
            await Sql.ExecAsync(c, """
                INSERT INTO app.time_entry (org_id, id, work_order_id, user_id, role_id, entry_kind, state, started_at, occurred_at, labor_rate_id, rate_snapshot_usd, entered_by, created_by, updated_by)
                VALUES (@o, uuidv7(), @w, @tech, @role, 'timer', 'running', now(), now(), @r, 40, @tech, @tech, @tech)
                """, O, ("w", w), Tech, ("role", role), ("r", rate));
            await Sql.ExecAsync(c, """
                INSERT INTO app.time_entry (org_id, id, work_order_id, user_id, entry_kind, state, duration_minutes, occurred_at, entered_by, created_by, updated_by)
                VALUES (@o, @e, @w, @admin, 'manual', 'stopped', 45, now(), @admin, @admin, @admin)
                """, O, ("e", entry), ("w", w), Admin);
            await Sql.ExecAsync(c, """
                INSERT INTO app.time_entry_correction (org_id, id, work_order_id, time_entry_id, kind, reason, actor_user_id, created_by, updated_by)
                VALUES (@o, uuidv7(), @w, @e, 'request', 'Bravo secret fix', @admin, @admin, @admin)
                """, O, ("w", w), ("e", entry), Admin);
            await Sql.ExecAsync(c, """
                INSERT INTO app.work_order_part_line (org_id, id, work_order_id, work_order_asset_id, description, quantity, entered_by, created_by, updated_by)
                VALUES (@o, uuidv7(), @w, @line, 'Bravo secret part', 1, @admin, @admin, @admin)
                """, O, ("w", w), ("line", line), Admin);
            return await Sql.ExecAsync(c, """
                INSERT INTO app.work_order_other_cost (org_id, id, work_order_id, description, category_id, amount_usd, occurred_at, entered_by, created_by, updated_by)
                VALUES (@o, uuidv7(), @w, 'Bravo secret contractor', @cat, 100, now(), @admin, @admin, @admin)
                """, O, ("w", w), ("cat", category), Admin);
        }, commit: true);
        // M040 (Run 3 R5b; disclosed Database Engineer edit): an edit of B's M035 request comment with its revision, a mention
        // of B's technician and an attachment on that comment, so the M040 rows below have rows to reach
        await fx.AsAppAsync(b.Org.OrgId, async c =>
        {
            (string, object?) O = ("o", b.Org.OrgId), Admin = ("admin", b.Org.AdminId), Tech = ("tech", b.Org.TechId);
            var cm = await Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.comment WHERE org_id = @o AND body = 'Bravo secret note'", O);
            await Sql.ExecAsync(c, """
                INSERT INTO app.comment_revision (org_id, id, comment_id, version, prior_body, edited_by, edited_at, created_by, updated_by)
                VALUES (@o, uuidv7(), @c, 1, 'Bravo secret note', @admin, now(), @admin, @admin)
                """, O, ("c", cm), Admin);
            await Sql.ExecAsync(c, """
                UPDATE app.comment SET body = 'Bravo secret note, edited', edit_count = 1, edited_at = now(), row_version = row_version + 1 WHERE id = @c
                """, ("c", cm));
            await Sql.ExecAsync(c, """
                INSERT INTO app.comment_mention (org_id, id, comment_id, kind, user_id, created_by, updated_by)
                VALUES (@o, uuidv7(), @c, 'user', @tech, @admin, @admin)
                """, O, ("c", cm), Tech, Admin);
            return await Sql.ExecAsync(c, """
                WITH f AS (
                  INSERT INTO app.file_object (org_id, id, original_name, content_type, size_bytes, sha256, storage_key, scan_status, created_by, updated_by)
                  VALUES (@o, uuidv7(), 'bravo-comment.jpg', 'image/jpeg', 10, repeat('c', 64), @o::text || '/bravo-comment.jpg', 'not_scanned', @admin, @admin) RETURNING id)
                INSERT INTO app.comment_attachment (org_id, id, comment_id, file_id, label, created_by, updated_by)
                SELECT @o, uuidv7(), @c, f.id, 'Bravo secret photo', @admin, @admin FROM f
                """, O, ("c", cm), Admin);
        }, commit: true);
        // M041 (Run 3 R6a; disclosed Database Engineer edit): a closeout round on B's first work order (recorded, no
        // verification) and a failure code scoped to B's class, so the M041 rows below have rows to reach (B's starter failure
        // codes come from provisioning)
        await fx.AsAppAsync(b.Org.OrgId, async c =>
        {
            (string, object?) O = ("o", b.Org.OrgId), Admin = ("admin", b.Org.AdminId), Tech = ("tech", b.Org.TechId);
            var w = await Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.work_order WHERE org_id = @o ORDER BY id LIMIT 1", O);
            await Sql.ExecAsync(c, """
                INSERT INTO app.failure_code (org_id, id, kind, code, label, asset_class_id, created_by, updated_by)
                VALUES (@o, uuidv7(), 'cause', 'bravo_secret_cause', 'Bravo secret cause', @cls, @admin, @admin)
                """, O, ("cls", cls), Admin);
            return await Sql.ExecAsync(c, """
                INSERT INTO app.work_order_closeout (org_id, id, work_order_id, round_no, level, completed_by, completed_at, finding, what_was_done, verification_mode, state,
                                                     created_by, updated_by)
                VALUES (@o, uuidv7(), @w, 1, 'breakdown', @tech, now(), 'found', 'Bravo secret repair', 'none', 'recorded', @tech, @tech)
                """, O, ("w", w), Tech);
        }, commit: true);
        // M042 (Run 3 R6b; disclosed Database Engineer edit): a correction request and an addendum on B's first work order, so
        // the M042 rows below have rows to reach
        await fx.AsAppAsync(b.Org.OrgId, async c =>
        {
            (string, object?) O = ("o", b.Org.OrgId), Admin = ("admin", b.Org.AdminId), Tech = ("tech", b.Org.TechId);
            var w = await Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.work_order WHERE org_id = @o ORDER BY id LIMIT 1", O);
            await Sql.ExecAsync(c, """
                INSERT INTO app.work_order_correction_request (org_id, id, work_order_id, target_kind, requested_by, reason, created_by, updated_by)
                VALUES (@o, uuidv7(), @w, 'other', @tech, 'Bravo secret fix request', @tech, @tech)
                """, O, ("w", w), Tech);
            return await Sql.ExecAsync(c, """
                INSERT INTO app.work_order_addendum (org_id, id, work_order_id, seq, reason, target_kind, field_name, old_value, new_value, occurred_at, created_by, updated_by)
                VALUES (@o, uuidv7(), @w, 1, 'Bravo secret correction', 'field', 'title', 'Bravo secret order', 'Bravo secret order (corrected)', now(), @admin, @admin)
                """, O, ("w", w), Admin);
        }, commit: true);
        return new BData(node, child, building, cls, level, field);
    }

    [Fact] // AST-01 AC6, AST-09 AC6, AST-10 AC6, AST-29 AC5: B's ids are 404 for A's administrator on every read and write route; lists and search never include them
    public async Task PLT09_GivenOrganizationB_WhenAUsesItsIdsThroughApi_Then404AndNoWrite()
    {
        var a = await R2.OrgAsync(fx, "iso4-a");
        var b = await R2.OrgAsync(fx, "iso4-b");
        var bd = await SeedOnceAsync(b);
        var admin = await fx.AdminAsync(a);
        var (aBuilding, _, _) = await fx.StandardTypesAsync(a);
        var own = await R4.NodeAsync(admin, "Alpha hall", aBuilding, a.Org.SiteId, "AH");
        var ownClass = await R4.ClassAsync(admin, "Alpha class");
        var bState = await fx.ClosureAsync(b.Org.OrgId);

        async Task NotFound(HttpResponseMessage res)
        {
            await R2.AssertStatusAsync(HttpStatusCode.NotFound, res);
            Assert.Equal("The record was not found.", (string?)(await ApiClient.JsonAsync(res))["detail"]);
        }

        // locations
        await NotFound(await admin.GetAsync($"/api/v1/locations/{bd.Node}"));
        await NotFound(await admin.GetAsync($"/api/v1/locations/{bd.Node}/moves"));
        await NotFound(await admin.GetAsync($"/api/v1/locations/tree?parentId={bd.Node}"));
        await NotFound(await admin.PutAsync($"/api/v1/locations/{bd.Node}", new { name = "Hijack", nodeTypeId = aBuilding, shortCode = "HJ", rowVersion = 1 }));
        await NotFound(await admin.PostAsync($"/api/v1/locations/{bd.Node}/move", new { newParentId = a.Org.SiteId, reason = "Hijack", rowVersion = 1 }));
        await NotFound(await admin.PostAsync($"/api/v1/locations/{bd.Node}/close", new { reason = "Hijack", rowVersion = 1 }));
        await NotFound(await admin.PostAsync($"/api/v1/locations/{own}/move", new { newParentId = bd.Node, reason = "Into B", rowVersion = 1 }));
        await NotFound(await R4.AddNodeAsync(admin, "Into B", aBuilding, bd.Node, "IB"));
        // location types
        await NotFound(await admin.PutAsync($"/api/v1/location-types/{bd.Type}", new { name = "Hijack", rowVersion = 1 }));
        await NotFound(await admin.PostAsync($"/api/v1/location-types/{bd.Type}/deactivate", new { reason = "Hijack" }));
        await R4.AssertProblemFieldAsync(await admin.PostAsync("/api/v1/location-types", new { name = "Alpha uses B type", allowedParentTypeIds = new[] { bd.Type } }), "allowedParentTypeIds");
        await R4.AssertProblemFieldAsync(await R4.AddNodeAsync(admin, "With B type", bd.Type, a.Org.SiteId, "WB"), "nodeTypeId");
        // classes and rates
        await NotFound(await admin.GetAsync($"/api/v1/asset-classes/{bd.Class}"));
        await NotFound(await admin.GetAsync($"/api/v1/asset-classes/{bd.Class}/rates"));
        await NotFound(await admin.PostAsync($"/api/v1/asset-classes/{bd.Class}/naming-check", new { name = "x" }));
        await NotFound(await admin.PutAsync($"/api/v1/asset-classes/{bd.Class}", new { name = "Hijack", downtimeRatePerHour = 1m, rowVersion = 1 }));
        await NotFound(await admin.PostAsync($"/api/v1/asset-classes/{bd.Class}/retire", new { reason = "Hijack", rowVersion = 1 }));
        await R4.AssertProblemFieldAsync(await admin.PostAsync("/api/v1/asset-classes", new { name = "Child of B", parentClassId = bd.Class }), "parentClassId");
        await R4.AssertProblemFieldAsync(await admin.PostAsync("/api/v1/asset-classes", new { name = "B level", defaultCriticalityLevelId = bd.Level }), "defaultCriticalityLevelId");
        await R4.AssertProblemFieldAsync(await admin.PostAsync("/api/v1/asset-classes", new
        {
            name = "B field", defaultFields = new[] { new { customFieldDefinitionId = bd.Field, defaultValue = (string?)null, required = false } },
        }), "defaultFields[0]");
        // criticality
        await NotFound(await admin.PutAsync($"/api/v1/criticality/levels/{bd.Level}", new { label = "Z", consequenceText = "Hijack", rowVersion = 1 }));
        await NotFound(await admin.PostAsync($"/api/v1/criticality/levels/{bd.Level}/deactivate", new { reason = "Hijack" }));

        // lists and search never include B's rows
        Assert.Equal(0, (int)(await R2.OkJsonAsync(await admin.GetAsync("/api/v1/locations?q=bravo&includeClosed=true")))["total"]!);
        Assert.DoesNotContain((await R2.OkJsonAsync(await admin.GetAsync("/api/v1/locations/tree?includeClosed=true")))["items"]!.AsArray(), i => (string?)i!["id"] == b.Org.SiteId.ToString());
        Assert.Equal(0, (int)(await R2.OkJsonAsync(await admin.GetAsync("/api/v1/asset-classes?q=bravo")))["total"]!);
        Assert.DoesNotContain(await R2.OkArrayAsync(await admin.GetAsync("/api/v1/location-types")), t => (string?)t!["id"] == bd.Type.ToString());
        Assert.DoesNotContain((await R2.OkJsonAsync(await admin.GetAsync("/api/v1/criticality")))["levels"]!.AsArray(), l => (string?)l!["id"] == bd.Level.ToString());
        Assert.DoesNotContain(await R2.OkArrayAsync(await admin.GetAsync("/api/v1/asset-classes/selectable")), c => (string?)c!["id"] == bd.Class.ToString());

        // nothing of B changed (control: A's own class is listed)
        Assert.Equal(bState, await fx.ClosureAsync(b.Org.OrgId));
        var bAdmin = await fx.AdminAsync(b);
        Assert.Equal("Bravo secret hall", (string?)(await R4.GetNodeAsync(bAdmin, bd.Node))["name"]);
        Assert.Equal("Bravo secret class", (string?)(await R2.OkJsonAsync(await bAdmin.GetAsync($"/api/v1/asset-classes/{bd.Class}")))["name"]);
        Assert.Contains((await R2.OkJsonAsync(await admin.GetAsync("/api/v1/asset-classes")))["items"]!.AsArray(), c => (string?)c!["id"] == ownClass.ToString());
    }

    public static TheoryData<string, string> Tables => new()
    {
        { "location_node", "UPDATE app.location_node SET description = 'x', row_version = row_version + 1 WHERE org_id = @t" },
        { "location_node_type", "UPDATE app.location_node_type SET level_guidance = 'x', row_version = row_version + 1 WHERE org_id = @t" },
        { "location_node_type_allowed_parent", "UPDATE app.location_node_type_allowed_parent SET updated_at = now(), row_version = row_version + 1 WHERE org_id = @t" },
        { "location_closure", "UPDATE app.location_closure SET depth = depth WHERE org_id = @t" },
        { "location_move", "SELECT count(*) FROM app.location_move WHERE org_id = @t" },
        { "asset_class", "UPDATE app.asset_class SET description = 'x', row_version = row_version + 1 WHERE org_id = @t" },
        { "class_default_field", "UPDATE app.class_default_field SET required_for_class = true, row_version = row_version + 1 WHERE org_id = @t" },
        { "criticality_scale", "UPDATE app.criticality_scale SET name = name, row_version = row_version + 1 WHERE org_id = @t" },
        { "criticality_level", "UPDATE app.criticality_level SET consequence_text = 'x', row_version = row_version + 1 WHERE org_id = @t" },
        { "downtime_cost_rate", "UPDATE app.downtime_cost_rate SET note = 'x', row_version = row_version + 1 WHERE org_id = @t" },
        { "custody_record", "UPDATE app.custody_record SET due_back_at = due_back_at + interval '1 hour', row_version = row_version + 1 WHERE org_id = @t" }, // M028, SA21
        { "work_order", "UPDATE app.work_order SET description = 'x', row_version = row_version + 1 WHERE org_id = @t" }, // M030, Run 3 R1a
        { "work_order_asset", "UPDATE app.work_order_asset SET notes = 'x', row_version = row_version + 1 WHERE org_id = @t" }, // M030
        { "work_order_status_event", "SELECT count(*) FROM app.work_order_status_event WHERE org_id = @t" }, // M030, append-only (no UPDATE grant)
        { "work_order_type_setting", "UPDATE app.work_order_type_setting SET planned_default = NOT planned_default, row_version = row_version + 1 WHERE org_id = @t" }, // M030
        { "work_order_priority_setting", "UPDATE app.work_order_priority_setting SET rank = rank, row_version = row_version + 1 WHERE org_id = @t" }, // M030
        { "work_order_status_setting", "UPDATE app.work_order_status_setting SET label = label, row_version = row_version + 1 WHERE org_id = @t" }, // M030
        { "work_order_clock", "UPDATE app.work_order_clock SET counted_minutes = counted_minutes, row_version = row_version + 1 WHERE org_id = @t" }, // M030
        { "intake_link", "UPDATE app.intake_link SET label = label || '.', row_version = row_version + 1 WHERE org_id = @t" }, // M033, Run 3 R2a
        { "intake_reviewer", "UPDATE app.intake_reviewer SET active = active, row_version = row_version + 1 WHERE org_id = @t" }, // M033
        { "work_request", "UPDATE app.work_request SET description = 'x', row_version = row_version + 1 WHERE org_id = @t" }, // M033
        { "request_contact", "UPDATE app.request_contact SET contact_phone = '555', row_version = row_version + 1 WHERE org_id = @t" }, // M033
        { "request_attachment", "UPDATE app.request_attachment SET exif_stripped = true, row_version = row_version + 1 WHERE org_id = @t" }, // M033
        { "request_status_history", "SELECT count(*) FROM app.request_status_history WHERE org_id = @t" }, // M033, append-only (no UPDATE grant)
        { "request_category", "UPDATE app.request_category SET sort_order = sort_order, row_version = row_version + 1 WHERE org_id = @t" }, // M034, Run 3 R2b
        { "request_category_version", "SELECT count(*) FROM app.request_category_version WHERE org_id = @t" }, // M034, append-only (no UPDATE grant)
        { "request_routing_rule", "UPDATE app.request_routing_rule SET team_id = team_id, row_version = row_version + 1 WHERE org_id = @t" }, // M034
        { "request_site_queue", "UPDATE app.request_site_queue SET team_id = team_id, row_version = row_version + 1 WHERE org_id = @t" }, // M034
        { "custom_field_type_requirement", "UPDATE app.custom_field_type_requirement SET required_at = required_at, row_version = row_version + 1 WHERE org_id = @t" }, // M034
        { "comment", "UPDATE app.comment SET edited_at = edited_at, row_version = row_version + 1 WHERE org_id = @t" }, // M035, Run 3 R3a
        { "contact_mail_outbox", "UPDATE app.contact_mail_outbox SET attempts = attempts, row_version = row_version + 1 WHERE org_id = @t" }, // M035
        { "work_order_attachment", "UPDATE app.work_order_attachment SET label = label, row_version = row_version + 1 WHERE org_id = @t" }, // M035
        { "work_order_assignment", "UPDATE app.work_order_assignment SET device_id = device_id, row_version = row_version + 1 WHERE org_id = @t" }, // M036, Run 3 R3b
        { "work_order_approval", "UPDATE app.work_order_approval SET device_id = device_id, row_version = row_version + 1 WHERE org_id = @t" }, // M036
        { "checklist_template", "UPDATE app.checklist_template SET description = description, row_version = row_version + 1 WHERE org_id = @t" }, // M037, Run 3 R4a
        { "checklist_template_version", "UPDATE app.checklist_template_version SET change_note = change_note, row_version = row_version + 1 WHERE org_id = @t AND state = 'draft'" }, // M037
        { "checklist_template_step", "UPDATE app.checklist_template_step SET label = label, row_version = row_version + 1 WHERE org_id = @t" }, // M037 (draft version)
        { "checklist_template_safety_item", "UPDATE app.checklist_template_safety_item SET text = text, row_version = row_version + 1 WHERE org_id = @t" }, // M037 (draft version)
        { "checklist_template_attachment", "UPDATE app.checklist_template_attachment SET auto_attach = auto_attach, row_version = row_version + 1 WHERE org_id = @t" }, // M037
        { "permit_template", "UPDATE app.permit_template SET name = name, row_version = row_version + 1 WHERE org_id = @t" }, // M037
        { "work_order_template", "UPDATE app.work_order_template SET name = name, row_version = row_version + 1 WHERE org_id = @t" }, // M037
        { "work_order_step", "UPDATE app.work_order_step SET note = note, row_version = row_version + 1 WHERE org_id = @t" }, // M037
        { "work_order_safety_item", "UPDATE app.work_order_safety_item SET text = text, row_version = row_version + 1 WHERE org_id = @t" }, // M037
        { "work_order_origin_step", "SELECT count(*) FROM app.work_order_origin_step WHERE org_id = @t" }, // M037, insert-only (no UPDATE grant)
        { "inspection_record", "UPDATE app.inspection_record SET row_version = row_version + 1 WHERE org_id = @t AND state = 'recorded'" }, // M037, content frozen
        { "inspection_reading", "SELECT count(*) FROM app.inspection_reading WHERE org_id = @t" }, // M037, insert-only (no UPDATE grant)
        { "signature", "UPDATE app.signature SET row_version = row_version + 1 WHERE org_id = @t AND state = 'signed'" }, // M038, Run 3 R4b, content frozen
        { "work_order_safety_ack", "SELECT count(*) FROM app.work_order_safety_ack WHERE org_id = @t" }, // M038, append-only (no UPDATE grant)
        { "work_order_permit", "UPDATE app.work_order_permit SET row_version = row_version + 1 WHERE org_id = @t AND status = 'current'" }, // M038
        { "labor_rate", "UPDATE app.labor_rate SET note = note, row_version = row_version + 1 WHERE org_id = @t" }, // M039, Run 3 R5a
        { "time_entry", "UPDATE app.time_entry SET row_version = row_version + 1 WHERE org_id = @t AND state = 'running'" }, // M039, frozen once stopped
        { "time_entry_correction", "SELECT count(*) FROM app.time_entry_correction WHERE org_id = @t" }, // M039, append-only (no UPDATE grant)
        { "work_order_part_line", "UPDATE app.work_order_part_line SET unit = unit, row_version = row_version + 1 WHERE org_id = @t" }, // M039
        { "work_order_other_cost", "UPDATE app.work_order_other_cost SET description = description, row_version = row_version + 1 WHERE org_id = @t" }, // M039
        { "comment_revision", "SELECT count(*) FROM app.comment_revision WHERE org_id = @t" }, // M040, Run 3 R5b, append-only (no UPDATE grant)
        { "comment_mention", "UPDATE app.comment_mention SET updated_by = updated_by, row_version = row_version + 1 WHERE org_id = @t" }, // M040
        { "comment_attachment", "UPDATE app.comment_attachment SET label = label, row_version = row_version + 1 WHERE org_id = @t" }, // M040
        { "failure_code", "UPDATE app.failure_code SET label = label, row_version = row_version + 1 WHERE org_id = @t" }, // M041, Run 3 R6a
        { "work_order_closeout", "UPDATE app.work_order_closeout SET updated_by = updated_by, row_version = row_version + 1 WHERE org_id = @t AND state <> 'superseded'" }, // M041
        { "work_order_addendum", "SELECT count(*) FROM app.work_order_addendum WHERE org_id = @t" }, // M042, Run 3 R6b, append-only (every UPDATE refused)
        { "work_order_correction_request", "UPDATE app.work_order_correction_request SET status = 'declined', decline_reason = 'x', decided_by = requested_by, decided_at = now(), row_version = row_version + 1 WHERE org_id = @t AND status = 'requested'" }, // M042, the decision is the only UPDATE
    };

    [Theory] // PLT-09 floor: in A's context the statement reaches none of B's rows (and an INSERT carrying B's org_id is refused); in B's own context the same statement reaches B's rows (negative control)
    [MemberData(nameof(Tables))]
    public async Task PLT09_GivenRls_WhenAWritesBRowsDirectly_ThenNothingReachedAndInsertRefused(string table, string statement)
    {
        var a = await R2.OrgAsync(fx, "iso4-a");
        var b = await R2.OrgAsync(fx, "iso4-b");
        await SeedOnceAsync(b);
        var isRead = statement.StartsWith("SELECT", StringComparison.Ordinal);

        async Task<long> Run(Guid context) => await fx.AsAppAsync(context, async c =>
            isRead ? await Sql.ScalarAsync<long>(c, statement, ("t", b.Org.OrgId)) : await Sql.ExecAsync(c, statement, ("t", b.Org.OrgId)));

        Assert.Equal(0L, await Run(a.Org.OrgId));
        Assert.True(await Run(b.Org.OrgId) > 0, $"negative control: in B's context the statement must reach B's {table} rows");

        // a copy of one of B's rows (B's org_id, a fresh id), inserted in A's context: refused by the policy's WITH CHECK (42501)
        var cols = await fx.AsAppAsync(b.Org.OrgId, c => Sql.RowsAsync(c,
            "SELECT column_name FROM information_schema.columns WHERE table_schema = 'app' AND table_name = @t AND is_generated = 'NEVER' ORDER BY ordinal_position", ("t", table)));
        var json = await fx.AsAppAsync(b.Org.OrgId, c => Sql.ScalarAsync<string>(c, $"SELECT row_to_json(t)::text FROM app.{table} t LIMIT 1"));
        Assert.False(string.IsNullOrEmpty(json), $"B must have a {table} row to copy");
        var select = string.Join(", ", cols.Select(cn => cn == "id" ? "uuidv7()" : cn));
        var err = await fx.AsAppAsync(a.Org.OrgId, c => Sql.RaisesAsync(c,
            $"INSERT INTO app.{table} ({string.Join(", ", cols)}) SELECT {select} FROM json_populate_record(NULL::app.{table}, @j::json)", ("j", json)));
        Assert.Equal("42501", err.SqlState);
    }

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static BData? _seeded;

    private async Task<BData> SeedOnceAsync(ApprovalOrg b)
    {
        await Gate.WaitAsync();
        try
        {
            return _seeded ??= await SeedBAsync(fx, b);
        }
        finally
        {
            Gate.Release();
        }
    }
}
