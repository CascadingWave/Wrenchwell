#!/usr/bin/env node
// Wrenchwell data dictionary generator (PLT-40). Node built-ins only.
//
// Reads the same single structured schema source as tools/pdm-gen (decision D01):
//   docs/architecture/Wrenchwell_PDM_v1.html                      (114 tables of the Gate 1 Physical Data Model)
// and overlays every hand-written additive migration that changed the schema after the PDM:
//   backend/src/Wrenchwell.Data/Migrations/Sql/M0nn_*.sql           (files that are not *.generated.sql / *.controls.sql)
// It writes docs/data-dictionary/ (README.md index, one page per schema, views.md, migrations.md).
//
// Usage (from the repository root):
//   node tools/schema-doc/gen.mjs                       regenerate docs/data-dictionary/
//   node tools/schema-doc/gen.mjs --check-only          exit 1 if docs/data-dictionary/ differs from a fresh generation
//   node tools/schema-doc/gen.mjs --drift <columns.csv> exit 1 if the migrated database (exported column list, see
//                                                       docs/data-dictionary/README.md) and the dictionary differ
// The output is deterministic (no timestamps), so the --check-only mode can run in CI.
import { readFileSync, writeFileSync, mkdirSync, readdirSync, existsSync } from 'node:fs';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

const root = resolve(dirname(fileURLToPath(import.meta.url)), '..', '..');
const pdmPath = join(root, 'docs', 'architecture', 'Wrenchwell_PDM_v1.html');
const sqlDir = join(root, 'backend', 'src', 'Wrenchwell.Data', 'Migrations', 'Sql');
const outDir = join(root, 'docs', 'data-dictionary');
const SCHEMAS = ['platform', 'app', 'audit', 'rules', 'reporting'];

// Hand-written notes the generator keeps: decisions about a table that no migration file expresses. Keyed by schema.table.
const TABLE_NOTES = {
  'app.person_preference': 'Not in the complete tenant export: per-person interface settings, not tenant records (Orchestrator ruling 2026-11-01, change run UX1). The export leaves the table out by name (`ExportExclusions.PersonalTables` in `backend/src/Wrenchwell.Modules.Exports/ExportExclusions.cs`): no data file and no `schema.json` entry.',
  'app.saml_assertion_seen': 'DELETE by design (M027, C-01): a technical replay and request tracking table holding no personal data, with no retention class and no audit entry. The organization job cycle purges rows after `expires_at`, so `ww_app` holds SELECT, INSERT and DELETE; it holds no UPDATE and `tg_reject_update` stops any change, the owner included. `tg_reject_truncate` stands. One row per consumed assertion ID or AuthnRequest ID; `uq_saml_assertion_seen` makes a second use a unique violation (replay refused, RelayState single-use).',
  'app.custody_record': 'Retention-governed, never deleted (M028, AST-30 / INV-29, decision D12): record type `custody_record` follows the asset (purge not supported). `ww_app` holds SELECT, INSERT and UPDATE only; `tg_reject_delete` (WW002) and `tg_reject_truncate` stop every role, the owner included. `ux_custody_open_asset` allows one open (`out`) record per asset (23505 on a second check-out, mapped to 409 `custody_already_out`). `tg_custody_returned_freeze`: a returned record cannot change (WW001); while out only `due_back_at`, the overdue bookkeeping (`overdue_flagged_at`, `last_overdue_notice_on`, `escalated_at`) and the transition to returned may change (WW003). `condition_out` and `condition_in` hold codes of the organization list Custody condition (owning area `custody`).',
  'app.work_order': 'Never deleted, sealed when closed (M030, Run 3 R1a; Functional Spec Work Orders v1 sections 4.1 and 6.1). `ww_app` holds SELECT, INSERT and UPDATE only; `tg_reject_delete` (WW002) and `tg_reject_truncate` stop every role. `number` (numbering sequence `work_order`, default `WO-` and 6 digits) and `qr_code` are unique per organization and immutable (`tg_immutable_keys`, WW003). `status` holds the 11 codes of spec 6.1 (the transition rules live in the service; the database holds the codes); `prior_status` is required while `on_hold`. `closeout_level` is a snapshot of the type setting at creation. `tg_work_order_closed_freeze`: once closed the row is sealed (WW001); the only permitted change is the reopen (`status` to `in_progress` with `reopen_count` + 1), and none when the closeout level is `regulated_inspection` or the type is marked regulated (addenda only). `request_id`, `parent_work_order_id`, `parent_step_id`, `pm_schedule_id` and `requester_contact_id` have no foreign key yet (their tables arrive in later rounds). M034 (R2b, F37) re-creates `tg_immutable_keys` with `source` added: the creation source never changes (WW003). M037 (Run 3 R4a): `work_order_template_id` (F60, the work order template an order was started from; immutable, `tg_immutable_keys` re-created with it) and the deferred keys `fk_work_order_parent_work_order_id` and `fk_work_order_parent_step_id` (the first failed step of a follow-up is a step of its parent order). M041 (Run 3 R6a, F91): `sealed_regulated` (null until a close writes it) is the "sealed regulated" snapshot written at WO14 in the closing UPDATE (closeout level `regulated_inspection` or the type setting regulated, at close); `tg_work_order_closed_freeze` is redefined to judge a closed order by the snapshot when it is not null and by the live rule only when it is null (orders closed before M041). The snapshot is not a reopen column, so it never changes while the order is closed.',
  'app.work_order_asset': 'Never deleted (M030, spec 4.2): one line per asset of a work order, unique by asset and by sequence within the order. `tg_work_order_child_sealed`: no insert or update while the parent order is closed (WW001); the parent row is read FOR SHARE so a concurrent close is serialized with the child write. The same function guards later child tables. M041 (Run 3 R6a, F97; Closeout spec 4 and 8.2): the failure data of the line, `observed_failure_id`, `cause_id`, `mechanism_id`, `failed_component_id`, `how_detected_id` and `remedy_id` (each an `app.failure_code` of the organization and of the matching kind: `tg_work_order_asset_failure_kind`, 23514 `ck_work_order_asset_failure_kind`), and the "Other" text of each (`*_other_text`, 1 to 200 characters).',
  'app.work_order_status_event': 'Append-only (M030, spec 4.2; WOM-04, WOM-42): one row per transition with the occurred and recorded time, the late-entry flag and reason, the hold, cancel or decline reason (a configuration list value) and the actor. `ww_app` holds SELECT and INSERT only; `tg_reject_update` (WW001), `tg_reject_delete` (WW002) and `tg_reject_truncate` stop every role. Not sealed by a closed order (the reopen records its event). M041 (Run 3 R6a, F99): `implicit_start` (default false) is true on the started event performed implicitly by the first result or Mark complete, and only on a `start` transition (`ck_work_order_status_event_implicit_start`).',
  'app.work_order_type_setting': 'Never deleted (M030, spec 5; WOM-03): the settings of one value of the organization list Work order type (owning area `work_orders`), unique per value: closeout level, verification, approval, planned-work default, regulated. Seeded per organization by `ConfigBaseline.EnsureWorkOrderSettingsAsync` from the configuration baseline (new organizations at provisioning, existing ones by the release upgrade). Since M036 (Run 3 R3b, F48; WOM-11): `required_qualification_type_ids` (uuid[], default empty, no null element, at most 50; no foreign key on array elements, the service checks each id against the organization qualification types; the assign and pick check only warns, D6).',
  'app.work_order_priority_setting': 'Never deleted (M030, spec 5): the settings of one value of the organization list Work order priority, unique per value: response target in minutes (null = none), clock basis, breach action, emergency, rank. Seeded per organization from the configuration baseline (working defaults Emergency 60, Urgent 240, Routine 2880, Low none).',
  'app.work_order_status_setting': 'Never deleted (M030, spec 5; WOM-04): label and visibility of each of the 11 work order statuses, unique per status. Hiding never deletes, so a hidden prior status still resolves. Seeded per organization from the configuration baseline.',
  'app.work_order_clock': 'Never deleted (M030, spec 6.5; WOM-06): the response clock of a work order, one per order. `rule_type` is `minutes` with `parameters` (jsonb object: basis, target_minutes), the shape the later clock engine uses. Behaviour (start, pause, resume, stop, breach) arrives in round R1b.',
  'app.intake_link': 'Never deleted (M033, Run 3 R2a; Functional Spec Requests v1 section 5.1). A public reporting link of one site. `token_hash` is the SHA-256 of the 192-bit link token (the plain token is never stored), unique across organizations. `site_id`, `token_hash` and `rotated_from_id` are immutable (WW003); a link has at most one successor (`ux_intake_link_rotated_from_id`). `tg_intake_link_retired_freeze`: a retired link is terminal, only `grace_until` and `grace_reason` may change (WW001). Rate columns are per-link overrides; null means the value of rule set `requests.intake`. Anonymous callers never read this table: `platform.resolve_intake_link(bytea)` (SECURITY DEFINER, owner `ww_owner`, `search_path` pinned, EXECUTE to `ww_app` only, decision F21) returns `(org_id, link_id)` for an enabled unexpired link, or a retired link inside its grace whose successor is enabled, and nothing otherwise. The owner reads through the SELECT-only policy `ww_owner_resolve` (enabled and retired rows), since FORCE row-level security applies to the owner.',
  'app.intake_reviewer': 'Never deleted (M033, spec 4.3 and 5.2): designated and fallback reviewers of an intake link (`kind`), unique per link, user and kind; replaced reviewers are deactivated (`active` false). The enable guard needs one active reviewer of each kind, different people.',
  'app.work_request': 'Never deleted (M033, spec 4.1 and 4.2). `status` holds every state of spec 4.4 (codes: awaiting_confirmation, held, new, in_review, needs_information, pending_second_review, converted, declined, duplicate, spam, withdrawn); the transitions live in the service. `reference_code` (8 characters, stored without the display hyphen) and `submission_token_hash` (anonymous idempotency) are unique per organization; `converted_work_order_id` is unique (a request converts once). `tg_request_snapshot_freeze` (WW001): `submitted_description`, `submitted_at`, `reference_code`, `source`, `contact_id` and `intake_link_id` never change; a terminal request changes only by unmerge (duplicate to new), restore (spam to new) or reopen (declined to in_review), or in its duplicate link columns. `contact_id` references the request\'s own contact through the deferred key `fk_work_request_contact_id` (checked at commit). M034 (R2b) adds the category keys: `fk_work_request_category_id` to `request_category` and the deferred `fk_work_request_category_version` (`category_id`, `category_form_version`) to `request_category_version` (the version the request was captured under, of that category); `ck_work_request_category_version`: both set or both null. `routed_team_id` and `routing_reason` record the routing at submit (F34; rule changes never re-route). Record type `work_request` (purge supported for the spam path). M035 (R3a, F44) swaps `tg_reject_delete` for `rules.tg_guard_retention_delete` and grants DELETE to `ww_app` (the `app.file_object` pattern): a DELETE is refused (WW002) unless the session names a purge record of an approved purge policy of the type, the stamp is eligible and expired and no legal hold covers it; `tg_request_purge_terminal` (WW002) never purges an open request (only converted, declined, duplicate, withdrawn or spam), so a restored spam request stays. Platform default retention policy (seeded by SystemSeeder from `retention_defaults`): 30 days from the spam marking (`trigger_event` `spam_marked`, rule `requests.spam_retention_days`); the service stamps a request only when it is marked spam. M077 (Run 7, CO-R7-15 I-1) revokes the M035 DELETE grant on this table and its five purge children (`request_contact`, `request_attachment`, `request_status_history`, `comment`, `contact_mail_outbox`): a spam request family is purged only through `rules.purge_request_family(uuid[])` (SECURITY DEFINER, owner `ww_owner`, EXECUTE to `ww_app` only) under the owner policy `ww_owner_purge` (current organization and the requests the function nominated), with the delete guard still firing on every row. M077 also lets a withdrawn, safety-flagged, unacknowledged request change `safety_ack_at`, `safety_ack_by` and `safety_escalated_level` (CSE-24); every other column of a terminal request stays frozen (WW001).',
  'app.request_contact': 'Deleted only by a retention purge of its request since M035 (`rules.tg_guard_retention_delete`, DELETE granted to `ww_app`, WW002 outside a purge; before M035 never deleted) (M033, spec 4.3): the anonymous requester of one request (unique per request); personal data whose retention follows the request (record type `request_contact`). Email stored lower-case; phone alone is never enough. Confirmation and status tokens are stored only as SHA-256 hashes, unique per organization. The confirmation link and the status page carry no tenant: `platform.resolve_request_confirm_token(bytea)` (an unexpired confirmation token; a used one still resolves) and `platform.resolve_request_status(text, bytea)` (the reference code AND the status token of the same request, unexpired; otherwise no row, never saying which part failed) return `(org_id, request_id)` only (decision F32; SECURITY DEFINER, owner `ww_owner`, EXECUTE to `ww_app` only). The owner reads through the SELECT-only policy `ww_owner_resolve` (rows holding a token); on `app.work_request` the same-named policy covers anonymous requests (`contact_id` set). Since M036 (R3a carry-in): `platform.resolve_request_resend(text, text)` (the reference code AND the trimmed, lower-cased contact email of the same request, the contact verified and the request not spam; otherwise no row; same SECURITY DEFINER pattern) and `ww_owner_resolve` on this table also covers verified contacts (`email_verified_at` set).',
  'app.request_attachment': 'Deleted only by a retention purge of its request since M035 (`rules.tg_guard_retention_delete`, DELETE granted to `ww_app`, WW002 outside a purge; before M035 never deleted) (M033, spec 4.3): a stored file linked to a request. The scan verdict is `app.file_object.scan_status` (Files owns it; M033 adds `pending_scan`), not copied here. `linked_work_order_id` marks the second link row a conversion adds for the same file.',
  'app.request_status_history': 'Append-only; deleted only by a retention purge of its request since M035 (`rules.tg_guard_retention_delete`, DELETE granted to `ww_app`, WW002 outside a purge) (M033, spec 4.3 and 4.4): one row per request transition with the actor kind (user, contact, system). `ww_app` holds SELECT and INSERT (and DELETE for the purge since M035) and no UPDATE; `tg_reject_update` (WW001) and `tg_reject_truncate` stop every role (`tg_reject_delete` until M035).',
  'app.request_category': 'Never deleted (M034, Run 3 R2b; fork F33; Functional Spec Requests v1 section 14): a request category of the organization, retired by `active` false. `system_code` `other` marks the locked starter "Other": unique per organization (`ux_request_category_system_code`), immutable (WW003) and never inactive (`ck_request_category_system_active`). Active names are unique per organization, case and outer spaces ignored (`ux_request_category_name_active`). `current_version` names one of the versions of the same category through the DEFERRABLE key `fk_request_category_current_version` (checked at commit), so the category and its version 1 are inserted in one transaction. Starters (Electrical, Plumbing or leak, Heating and cooling, Equipment fault, Building or structure, Other) are seeded per organization by `ConfigBaseline.EnsureRequestCategoriesAsync` from the configuration baseline (new organizations at provisioning, existing ones by the release upgrade; an organization that already has categories only gets a missing system category back).',
  'app.request_category_version': 'Append-only (M034, F33, WRQ-11 AC4): one form version of a category, unique per category and version. `fields` is a jsonb array of {key, label, type (text, number, date, pick, checkbox, yesno), required, options, visibleToAnonymous}. Editing the fields of a category writes the next version and moves `request_category.current_version`; a request keeps the version it was captured under. `ww_app` holds SELECT and INSERT only; `tg_reject_update` (WW001), `tg_reject_delete` (WW002) and `tg_reject_truncate` stop every role.',
  'app.request_routing_rule': 'Never deleted (M034, F34, WRQ-10): a routing rule of one site, matching a category and/or a location subtree (`ck_request_routing_rule_match`: at least one; the site-wide route is `request_site_queue`) and naming a team. One active rule per (site, category, location) with nulls equal (`ux_request_routing_rule_active`, NULLS NOT DISTINCT). Retired by `active` false with `retired_at` set (`ck_request_routing_rule_retired`). `site_id` is immutable (WW003). Resolution at submit: the most specific active rule wins (category and deepest location, then deepest location, then category, then the site queue); rule changes never re-route existing requests (service rules).',
  'app.request_site_queue': 'Never deleted (M034, F34): the default queue (team) of one site, unique per site (`uq_request_site_queue_site`); changed by updating `team_id`. `site_id` is immutable (WW003). An intake link can be enabled only when its site has a queue (precondition routing_queue).',
  'app.custom_field_type_requirement': 'Never deleted (M034, F38, WOM-40): a work order custom field (`custom_field_definition` with `applies_to` work_order; the service checks it) required for one value of the list Work order type at `create`, `start` or `closeout` (default). One active row per field and type (`ux_custom_field_type_requirement_active`); a replaced row is deactivated. `definition_id` and `type_value_id` are immutable (WW003). The number of work order custom fields is limited by rule `workorders.custom_fields_max` (rule set `workorders.custom_fields`).',
  'app.comment': 'Comments on a request or a work order (M035, Run 3 R3a fork F39; Functional Spec Comments v1 sections 3 to 5; R5 adds revisions, mentions and attachments as child tables). `visibility` internal (default, R-11) or requester, one-way (`tg_comment_visibility_one_way`, WW001; `first_shown_to_requester_at` never changes once set); `kind` info_request (Ask for information) and requester_reply are always requester (`ck_comment_requester_kind`); a `contact` author only replies (`ck_comment_author`). `tg_comment_body_guard` (WW001): the body changes only with `edit_count` + 1 and never when hidden. `tg_comment_subject_check` (AFTER insert or update, so row-level security decides first): the subject is a request or work order of the same organization (23503) and a requester comment needs a subject with a requester (23514). `origin_comment_id` marks the conversion copy (one per subject, `ux_comment_origin`; visibility never widened). Record type `comment` follows `work_request` on `subject_id`: DELETE (granted to `ww_app`) only inside a retention purge of the request (`rules.tg_guard_retention_delete`, WW002 otherwise); a work order comment has no request stamp and is never purged. Since M040 (R5b): a body change needs its `comment_revision` by commit (`tg_comment_revision_kept`, deferred, WW001); an `after_seal` comment is never edited (`tg_comment_no_edit_after_seal`, WW001); `after_seal` is true exactly when the subject is a closed work order (`tg_comment_after_seal_marked`, AFTER INSERT, WW001).',
  'app.contact_mail_outbox': 'Email to the anonymous requester of a request (M035, fork F40): enqueued in the request transaction, sent by the Worker with retry and backoff (rule set `requests.triage`: `requests.contact_mail_max_attempts`, `requests.contact_mail_backoff_minutes`). Holds no address and no message text: the address is read from `request_contact` at send time; `ck_contact_mail_outbox_payload` refuses the top-level payload keys description, submitted_description, email, contact_email, address, recipient, internal_text and internal_note; `last_error_class` is a lower-case code. `kind` digest (one row per request and day, `ux_contact_mail_outbox_digest`) collapses status notices over the daily cap. The contact is the request own contact (DEFERRABLE key on (org_id, contact_id, request_id)). Record type `contact_mail_outbox` follows `work_request`: DELETE only inside a retention purge (WW002 otherwise).',
  'app.work_order_attachment': 'Never deleted (M035, fork F41; Functional Spec Work Orders v1 section 4.2): a stored file linked to a work order, one link per order and file (`uq_work_order_attachment_file`). `label` before, after or none. `step_id` has its foreign key since M037 (`fk_work_order_attachment_step_id`: a step of the same order); `addendum_id` has its foreign key since M042 (`fk_work_order_attachment_addendum_id`: an addendum of the same order; immutable, `tg_immutable_keys` re-created with it). `request_attachment_id` names the request attachment a conversion linked (the same stored file, never a copy). `ww_app` holds SELECT, INSERT and UPDATE; `tg_reject_delete` (WW002); `tg_work_order_child_sealed` (WW001) refuses an insert or update while the order is closed; since M042 (R6b, F106) the one exception is the insert of an attachment with `addendum_id` set (a file or photo added to a Closed order is an addendum, WOM-23 AC3). Record type `work_order_attachment` follows `work_order` (purge not supported).',
  'app.work_order_assignment': 'Never deleted (M036, Run 3 R3b fork F47; Functional Spec Work Orders v1 section 6.2; WOM-09, WOM-11): one assignee of a work order, a person (`assignee_user_id`) or a team (`assignee_team_id`), exactly one (`ck_work_order_assignment_assignee`). `state` active, released or superseded; the spec state "inactive assignee" is stored active with `assignee_inactive_at` set by the job (AS5, persons only). `origin` assign (AS1, AS4), pick (AS2) or start (WO9), pick and start always a person. The pick race: `ux_work_order_assignment_pick` allows one active picked row per order (a row flagged inactive no longer counts), so the second simultaneous pick fails with 23505 (409 `wo_already_taken`); one active row per order and person and per order and team. `warning_codes` (qualification warnings shown at assign or pick, at most 20) and `warning_override_reason` are immutable. `tg_work_order_assignment_history` (WW001): a released or superseded row never changes again. `ww_app` holds SELECT, INSERT and UPDATE; `tg_reject_delete` (WW002); `tg_work_order_child_sealed` (WW001) while the order is closed.',
  'app.work_order_approval': 'Never deleted (M036, Run 3 R3b fork F49; Functional Spec Work Orders v1 section 6.3; WOM-34): one approval round of a work order, `round` unique per order; AP7 opens round n + 1 naming `previous_approval_id`. `state` pending, approved, declined, exempt_pending, exempt_approved, exempt_lapsed or superseded; one open round per order (`ux_work_order_approval_open`: pending, exempt_pending, exempt_lapsed). The snapshots `type_required`, `threshold_snapshot` and `estimate_snapshot` (USD, null = none), `requested_at` and `due_by` (the after-the-fact window, exempt states only) are immutable. `tg_work_order_approval_decided` (WW001): a decided row (approved, declined, exempt_approved, superseded) never changes again; the state moves only along AP2, AP3, AP5, AP6. `decided_by` is the real person, `decided_for_user_id` the delegator whose right was used. A decline needs `reason` or `decline_reason_id`. Not sealed by a closed order (an after-the-fact approval may follow the close). `ww_app` holds SELECT, INSERT and UPDATE; `tg_reject_delete` (WW002). Thresholds and the exemption window are rule data (`workorders.approval`, no value seeded = none).',
  'app.checklist_template': 'Never deleted (M037, Run 3 R4a fork F54; Functional Spec Checklists v1 section 4.1; WOM-13): a versioned checklist or inspection template. `name` unique per organization among active templates (`ux_checklist_template_name`); `kind` immutable (WW003); an inspection template always `produces_inspection_record` (`ck_checklist_template_inspection`). `current_version_id` is the published version a new order copies (null until the first publish) and is a version of this template (`fk_checklist_template_current_version_id` on (org_id, id, current_version_id)). Withdrawn as a whole (TV5: `status` withdrawn with time and actor), never deleted (WW002).',
  'app.checklist_template_version': 'Never deleted (M037, spec 4.2 TV1-TV5): `version_no` unique per template; `state` draft, published, superseded or abandoned. One open draft per template (`ux_checklist_template_version_draft`) and one published version per template (`ux_checklist_template_version_published`: supersede the previous published version before publishing the draft). `tg_checklist_version_frozen` (WW001): a published version is frozen, its only change is published to superseded; superseded and abandoned versions never change; a draft moves only to published or abandoned.',
  'app.checklist_template_step': 'Never deleted (M037, spec 4.1, F55): one step definition of a version. `step_type` check, number, text, photo, signature or pick_list; the type fields are allowed only on their type (number: `unit_id` from the Meter unit list, `min_value` <= `max_value`, `meter_id`; text: `max_length`; photo: `min_count`, `allow_before_after`; signature: `meaning_id` from the Signature meaning list, `signer_role_id`; pick_list: `choices`, a jsonb array of {value, label, fails}, at most 50); `block_mode` only on `before_start` steps; `on_fail` none, follow_up, notify or follow_up_and_notify. Publish validation (TV3) is the service\'s. `tg_checklist_version_child_frozen` (WW001): no insert or update unless the version is a draft; a removed draft step carries `removed_at` and `removed_by`.',
  'app.checklist_template_safety_item': 'Never deleted (M037, spec 4.1 and 8, definitions only): hazard (text required), ppe (`ppe_value_id` from the PPE item list), permit (`permit_template_id`) or loto (`document_revision_id`, the pinned procedure revision, REUSE `app.document_revision`); each reference only on its kind. `tg_checklist_version_child_frozen` (WW001) as for steps.',
  'app.checklist_template_attachment': 'Never deleted (M037, spec 4.1 and 6): the template is offered, or attached when `auto_attach`, for a work order type value, an asset class or an asset: exactly one typed target column (`type_value_id`, `asset_class_id`, `asset_id`) matching `target_kind` (`ck_checklist_template_attachment_target`); one active rule per template and target (`ux_checklist_template_attachment_target`); the target is immutable (WW003), a rule is switched off with `active`.',
  'app.work_order_template': 'Never deleted (M037, F60; WorkOrders spec 7.1, WOM-01 template path): the prefill of Start from template (title, description, type, priority, asset class, estimated hours, checklist template, required qualification types, planned work). `name` unique per organization among active templates; retired with time and actor. An order started from it records `work_order.work_order_template_id`.',
  'app.permit_template': 'Never deleted (M037, spec 4.1 and 8, definition only; `work_order_permit` is R4b): `legally_required` true is a hard stop at start, false an internal permit (warn and reason). `validity_hours` default validity, `requires_number`. `pack_id` null for the organization\'s own templates (immutable). Retired with `active` false and the retire time and actor; `name` unique among active.',
  'app.work_order_step': 'Never deleted (M037, spec 5 and 5.1; WOM-13, WOM-14): a full snapshot of a template step copied at creation (`source_template_id`, `source_version_id`, `source_step_id` belong together by composite keys; the asset line is a line of the same order) and its result. The snapshot columns are immutable (`tg_immutable_keys`, WW003): a later template edit never changes an open order. One copy per order, asset line and source step (`uq_work_order_step_copy`, NULLS NOT DISTINCT). `result` pending, passed, failed, done, skipped, not_applicable or nothing_found: passed and nothing_found only on check steps, done never on a check step; a non-pending result carries `completed_by`, `occurred_at` and `recorded_at`; a skip carries `skip_reason`; a done number step carries `value_number` (numeric without scale, unrounded) and `unit`; `out_of_tolerance` only on number steps (flags, never blocks). `tg_work_order_step_guard` (WW001): a result never returns to pending; `follow_up_work_order_id` is set once. `signature_id` has its foreign key since M038 (`fk_work_order_step_signature_id`, deferred to commit: a signature of this step on this order). `tg_work_order_child_sealed` (WW001) while the order is closed. Record type `work_order_step` follows `work_order`.',
  'app.work_order_safety_item': 'Never deleted (M037, spec 5 and 8): the snapshot of a template safety item (`origin` template, with its source ids) or a later addition (asset_class, planner; R4b). `legally_required` is the permit template\'s flag at the copy (permit items only, immutable). One copy of a template item per order (`ux_work_order_safety_item_copy`). `tg_work_order_child_sealed` (WW001) while the order is closed. Record type `work_order_safety_item` follows `work_order`.',
  'app.work_order_origin_step': 'Insert-only (M037, spec 7.4, ST6; WOM-14): the parent order and failed step (a step of that parent, composite key) a follow-up order came from. One follow-up per parent step (`uq_work_order_origin_step_parent_step`, the idempotency of the follow-up call); `work_order.parent_step_id` holds the first. `ww_app` holds SELECT and INSERT only; `tg_reject_update` (WW001), `tg_reject_delete` (WW002); `tg_work_order_child_sealed` (WW001) while the follow-up order is closed. Record type `work_order_origin_step` follows `work_order`.',
  'app.inspection_record': 'Regulated, never deleted (M037, F58; spec 9 and 9.1; WOM-48, PEN-13): the stored result of a checklist run whose template produces inspection records, one recorded record per order asset line (none for an order without lines) and version (`ux_inspection_record_recorded`, NULLS NOT DISTINCT). `occurred_at` is the inspection date (entered or now, late-entry rule), `equipment_identifier` and `inspector_name` are snapshots (a later tag change never alters them). `tg_inspection_record_frozen` (WW001): the content never changes; the only change is the supersede link IN2 (`state` recorded to superseded with `superseded_by` and `superseded_at`); a superseded record never changes. `fk_inspection_record_superseded_by` is DEFERRABLE INITIALLY DEFERRED: IN2 marks the old record naming the new id, then inserts the new record with `supersedes_id` (unique). `inspector_signature_id` has its foreign key since M038 (`fk_inspection_record_inspector_signature_id`, deferred to commit: a signature of this record on this order). `tg_work_order_child_sealed` (WW001) while the order is closed. Record type `inspection_record` (regulated, never purged).',
  'app.inspection_reading': 'Insert-only (M037, spec 9): one line of an inspection record per step (snapshot of the step type, result, label, the value as typed, the unrounded number, the unit and the tolerance; a number always carries its unit). `ww_app` holds SELECT and INSERT only; `tg_reject_update` (WW001) and `tg_reject_delete` (WW002) stop every role. Record type `inspection_reading` follows `inspection_record` on `record_id`.',
  'app.signature': 'Regulated, never deleted (M038, Run 3 R4b fork F61; Functional Spec Checklists v1 sections 10 and 10.1; D9; WOM-25, WOM-51): one table for every signing use. `subject_type` work_order, work_order_step, inspection_record, work_order_closeout, work_order_approval or (since M042) work_order_addendum with `subject_id` (no key on the subject itself); `work_order_id` is the order every subject belongs to (equal to `subject_id` for a work order signature, `ck_signature_work_order_subject`) and carries the seal and the retention follow. `signer_name` and `meaning_label` are snapshots at signing. `level` simple or part11, `auth_method` session, credential, pin or credential_and_second_factor, `device_class` personal or shared: a part11 signature is always credential_and_second_factor (`ck_signature_part11_method`), a shared-device signature never rests on the session (`ck_signature_shared_method`). `record_hash` is the SHA-256 (32 bytes) of the RFC 8785 canonical JSON of the subject. `tg_signature_frozen` (WW001): the content never changes for any role; the only change is SG2 signed to superseded with `superseded_at` and `supersede_reason` (`ck_signature_superseded`), made by the work order service on reopen or return; a superseded signature never changes. One signed signature per subject, signer role and signer (`ux_signature_signed`). `tg_work_order_child_sealed` on INSERT only: no signature is added to a closed order, the supersede stays possible. Steps and inspection records name a signature of themselves through deferred keys on (`org_id`, `work_order_id`, `subject_id`, `id`) (`uq_signature_subject`). Record type `signature` (regulated, following work_order, never purged).',
  'app.work_order_safety_ack': 'Append-only (M038, F61; spec 8; WOM-26): the acknowledgement of a work order\'s safety panel by `user_id`, with `occurred_at` and `recorded_at` (late-entry flag and reason) and `snapshot`, a jsonb array of at most 200 elements holding the items and pinned document revisions acknowledged (`ck_work_order_safety_ack_snapshot`). `ww_app` holds SELECT and INSERT only; `tg_reject_update` (WW001), `tg_reject_delete` (WW002) and `tg_reject_truncate` stop every role. Sealed with the order (`tg_work_order_child_sealed`). Record type `work_order_safety_ack` following work_order.',
  'app.work_order_permit': 'Regulated, never deleted (M038, F61; spec 8; WOM-27): a permit entered on a work order: `permit_template_id`, `permit_number`, `issued_at`, `expires_at` (later than `issued_at`), `status` current, expired or cancelled, `entered_by`. Current when the status is current and `expires_at` is later than now. The order, template, `permit_number` and `entered_by` are immutable (`tg_immutable_keys`, WW003: a wrong permit is cancelled and entered again); `issued_at` and `expires_at` may be corrected while current; a cancel carries `cancelled_at`, `cancelled_by` and `cancel_reason`, an expiry `expired_at` (PermitExpiryJobs, `ix_work_order_permit_current_expiry`); `tg_work_order_permit_terminal` (WW001): expired and cancelled permits never change. Sealed with the order. Record type `work_order_permit` (regulated, following work_order, never purged).',
  'app.comment_revision': 'Append-only (M040, Run 3 R5b fork F76; Functional Spec Comments v1 sections 3.2 item 7, C2 and 7): the text of a comment before each edit (`prior_body`), `version` 1 for the first edit (equal to the comment\'s `edit_count` after it; one per comment, `uq_comment_revision_version`), `edited_by`, `edited_at`. `ww_app` holds SELECT and INSERT only; `tg_reject_update` (WW001) stops every role. Record type `comment_revision` following comment; the key to the comment is ON DELETE CASCADE and `tg_comment_child_delete` (WW002) lets a row go only with its comment inside a retention purge.',
  'app.comment_mention': 'One row per person a comment notifies through a mention (M040, F77; spec 6, C2, C6): `kind` user (named directly, `source_role_id` null) or role (`source_role_id` named, `user_id` a member resolved at post time: the snapshot; `ck_comment_mention_kind`). One row per comment and person (`ux_comment_mention_user`). `added_in_edit` 0 = at post; `removed_at` with `removed_in_edit` marks a mention an edit took out (the row stays). `notified_at` never changes once set (`tg_comment_mention_notified_once`, WW001); identity columns immutable (WW003). Record type `comment_mention` following comment; deleted only with its comment in a retention purge.',
  'app.comment_attachment': 'A stored file attached to a comment (M040, F81; WOM-57) with an optional `label`; one link per comment and file (`uq_comment_attachment_file`). A contact\'s reply takes no attachment (`tg_comment_attachment_author`, D5, WW001). Not sealed with a closed order (comments are allowed after the seal). Record type `comment_attachment` following comment; deleted only with its comment in a retention purge.',
  'app.failure_code': 'Never deleted (M041, Run 3 R6a fork F97; Functional Spec Closeout v1 sections 4 and 8.3; WOM-20): one code of a failure list. `kind` observed_failure, cause, mechanism, failed_component, how_detected or remedy; `code` lower-case; `asset_class_id` null for the generic list, else the class the code is scoped to. One code per organization, kind, class and code (`uq_failure_code_code`, NULLS NOT DISTINCT). `kind`, `code`, `asset_class_id` and `system` never change (WW003); the `label` may. Retired with `active` false (a retired code stays on old orders); a `system` code (the starter "other" of each kind) is never retired (`ck_failure_code_system`). Configuration, not sealed. The starter generic lists (eight values per kind plus "other") are seeded per organization by `ConfigBaseline.EnsureFailureCodesAsync` (new organizations at provisioning, existing ones by the release upgrade). Record type `failure_code` (event retired, not purgeable).',
  'app.work_order_closeout': 'Never deleted, sealed with its order (M041, Run 3 R6a forks F92, F93, F96, F102; Functional Spec Closeout v1 sections 4, 6.1, 6.2 and 9.1; WOM-28, WOM-29, WOM-18): one completion round of a work order (`round_no` unique per order; one live round per order, `ux_work_order_closeout_live`, a returned or superseded round does not count). The completion content (order, round, level, completer, times, late reason, finding, texts, verification and self-certification reasons) is immutable (WW003). `tg_work_order_closeout_frozen`: `state` moves only along spec 6.1 (awaiting_verification to verified, remote_verified, returned or superseded; recorded, certified, verified, remote_verified and returned to superseded; superseded is terminal) (WW001); the signature, verifier, remote, return and exception columns are written once (WW003); `verification_mode` changes only from separate_verifier to remote_on_call (WW003); the cost snapshot changes only while `cost_frozen_at` is null (WW003). Checks: the state agrees with the mode; a self-certification carries its reason; the verifier is never the completer (`ck_work_order_closeout_verifier`); a verification names its verifier, time and signature; a remote verification its method (config list Remote verification method) and time; a return its reason, who and when; the snapshot is whole (`labor_cost`, `other_cost`, `total_cost` = labor + other + parts when parts carry a cost, `rate_missing_count`, `incomplete_cost` when a rate is missing; `parts_cost` null = "Not available", never 0). The two signature keys name signatures of this round on its order (deferred to commit). `tg_a_work_order_child_sealed` (the shared seal function, INSERT and UPDATE, named to fire before the other BEFORE triggers so a closed order reports WW001 first): at WO14 the round, its signature and the snapshot are written BEFORE the UPDATE that closes the order, in the same transaction. Record type `work_order_closeout` following work_order.',
  'app.work_order_addendum': 'Regulated, append-only, never deleted (M042, Run 3 R6b fork F105; Functional Spec Closeout v1 sections 4, 6.3 SL2 and 9.2; WOM-30): a dated correction of a sealed work order. `seq` is 1, 2, ... per order (`uq_work_order_addendum_seq`); `reason` is required (1 to 1000); `target_kind` field, time_entry, step, attachment, cost or other, with `target_id` required for time_entry, step and attachment and `field_name` required for field (`ck_work_order_addendum_target`); `old_value` (read from the record by the service), `new_value` and `body` up to 4000; `cost_impact_note` is informational (the frozen cost is never changed); `correction_request_id` names the request this addendum files (one addendum per request, `ux_work_order_addendum_correction_request`); `created_by` is the author; `occurred_at` (user) and `recorded_at` (server). `signature_id` (null unless the signature policy asks) names a signature whose subject is this addendum on the same order (`fk_work_order_addendum_signature_id`, deferred to commit). Attachments link through `work_order_attachment.addendum_id`. `tg_a_work_order_addendum_frozen` rejects every UPDATE and DELETE for every role (WW001) and fires first; `ww_app` holds SELECT, INSERT and UPDATE (the trigger, not a missing grant, refuses the update), no DELETE. Insertable on a Closed order (`tg_a_work_order_child_sealed` exception). Write order on a Closed order: the addendum (with its signature id), then its attachments, then its signature, then the decision of the request it files. Record type `work_order_addendum` (regulated) follows `work_order` (purge not supported).',
  'app.work_order_correction_request': 'Regulated, never deleted (M042, Run 3 R6b fork F107; Functional Spec Closeout v1 sections 4 and 6.3 SL3/SL4): "Ask for a fix" on a sealed order. `target_kind` and `target_id` as the addendum (`ck_work_order_correction_request_target`), `requested_by`, `reason` (1 to 1000), `original_value` (the target value when the request is made, read from the record by the service) and `requested_value` (the value asked for), each up to 4000 (F115; WOM-30 AC5 shows them side by side), `occurred_at` and `recorded_at`; `status` requested, filed or declined, with `addendum_id` exactly when filed, `decline_reason` exactly when declined and `decided_by` with `decided_at` on both decisions (`ck_work_order_correction_request_decision`). `tg_work_order_correction_request_frozen`: the only UPDATE is the decision, requested to filed or declined, once (WW001); nothing but the decision columns may change (WW003); a filed request names an addendum of the same order whose `correction_request_id` is this request (23514 `ck_work_order_correction_request_filed`). Insertable and decidable on a Closed order (`tg_a_work_order_child_sealed` exception); `tg_reject_delete` (WW002). Record type `work_order_correction_request` (regulated) follows `work_order` (purge not supported).',
};

const decode = (s) => s
  .replace(/<[^>]+>/g, '')
  .replace(/&lt;/g, '<').replace(/&gt;/g, '>').replace(/&quot;/g, '"').replace(/&#39;/g, "'").replace(/&amp;/g, '&')
  .trim();
const md = (s) => String(s ?? '').replace(/\|/g, '\\|').replace(/\r?\n/g, ' ').trim();

// ---------- 1. the PDM ----------
function readPdm() {
  const html = readFileSync(pdmPath, 'utf8');
  const tables = [];
  for (const m of html.matchAll(/<section class="tbl" id="t-([^"]+)">([\s\S]*?)<\/section>/g)) {
    const body = m[2];
    const full = decode(body.match(/<h4>([\s\S]*?)<\/h4>/)[1]);
    const [schema, table] = full.split('.');
    const badges = [...body.matchAll(/<span class="badge[^"]*">([\s\S]*?)<\/span>/g)].map((b) => decode(b[1]));
    const group = badges.find((b) => /^M\d{3}$/.test(b)) || '';
    const ldm = badges.filter((b) => b.startsWith('LDM ')).map((b) => b.slice(4)).join(', ');
    const flags = badges.filter((b) => !/^M\d{3}$/.test(b) && !b.startsWith('LDM '));
    const afterBadges = body.split('</p>').slice(1).join('</p>');
    const descM = afterBadges.match(/^\s*<p>([\s\S]*?)<\/p>/);
    const description = descM ? decode(descM[1]) : '';
    const columns = [];
    for (const r of body.matchAll(/<tr(?: class="std")?><td><b>([^<]+)<\/b><\/td><td>([^<]*)<\/td><td>([^<]*)<\/td><td class='cons'>([\s\S]*?)<\/td><td>([\s\S]*?)<\/td><\/tr>/g)) {
      const note = decode(r[5]);
      const added = note.match(/\(added by (M\d{3})\)/);
      columns.push({ name: r[1], type: decode(r[2]), notNull: decode(r[3]) === 'NOT NULL', cons: decode(r[4]), note, source: added ? added[1] : group });
    }
    const pre = decode((body.match(/<pre>([\s\S]*?)<\/pre>/) || [, ''])[1]);
    const statements = pre.split('\n').map((l) => l.trim()).filter((l) => l && !l.startsWith('--'));
    const keys = [], checks = [], indexes = [];
    for (const st of statements) {
      if (/^CREATE (UNIQUE )?INDEX/i.test(st)) indexes.push({ sql: st, source: group });
      else if (/ADD CONSTRAINT \S+ CHECK/i.test(st)) checks.push({ sql: st.replace(/^ALTER TABLE \S+ ADD CONSTRAINT /i, ''), source: group });
      else if (/ADD CONSTRAINT/i.test(st)) keys.push({ sql: st.replace(/^ALTER TABLE \S+ ADD CONSTRAINT /i, ''), source: group });
    }
    const ctlM = body.match(/<p class='ctl'>([\s\S]*?)<\/p>/);
    const ctl = {};
    if (ctlM) {
      for (const part of decode(ctlM[1]).replace(/^Controls\.\s*/, '').split(' | ')) {
        const i = part.indexOf(':');
        if (i > 0) ctl[part.slice(0, i).trim()] = part.slice(i + 1).trim();
      }
    }
    tables.push({ schema, table, full, group, ldm, flags, description, columns, keys, checks, indexes, ctl, changes: [] });
  }
  if (tables.length !== 114) throw new Error(`expected 114 tables in the PDM, found ${tables.length}`);
  return tables;
}

// ---------- 2. the additive migrations ----------
const TYPE_STOP = /^(DEFAULT|CHECK|NOT|NULL|REFERENCES|UNIQUE|PRIMARY|GENERATED|CONSTRAINT|COLLATE)$/i;
function splitStatements(sql) {
  // strip line comments, keep dollar-quoted bodies together
  const out = []; let cur = ''; let inDollar = false;
  for (const rawLine of sql.split(/\r?\n/)) {
    const line = inDollar ? rawLine : rawLine.replace(/--.*$/, '');
    const dollars = (line.match(/\$\$/g) || []).length;
    cur += line + '\n';
    if (dollars % 2 === 1) inDollar = !inDollar;
    if (!inDollar && /;\s*$/.test(line)) { out.push(cur.trim()); cur = ''; }
  }
  if (cur.trim()) out.push(cur.trim());
  return out.map((s) => s.replace(/\s+/g, ' ').replace(/;$/, '').trim()).filter(Boolean);
}
function headerComment(sql) {
  const lines = [];
  for (const l of sql.split(/\r?\n/)) { if (/^\s*--/.test(l)) lines.push(l.replace(/^\s*--\s?/, '')); else if (l.trim()) break; }
  return lines.join(' ').replace(/\s+/g, ' ').trim();
}
function readOverlays() {
  return readdirSync(sqlDir)
    .filter((f) => /^M\d{3}_.*\.sql$/.test(f) && !/\.(generated|controls)\.sql$/.test(f) && !/^M001_/.test(f))
    .sort()
    .map((f) => { const sql = readFileSync(join(sqlDir, f), 'utf8'); return { file: f, id: f.slice(0, 4), header: headerComment(sql), statements: splitStatements(sql) }; });
}
function applyOverlays(tables, overlays) {
  const byName = new Map(tables.map((t) => [t.full, t]));
  const views = [];
  const other = [];
  for (const o of overlays) {
    for (const st of o.statements) {
      let m;
      if ((m = st.match(/^CREATE TABLE (\w+)\.(\w+) \((.*)\)$/i))) {
        // a table added by an additive migration (M024 app.team_role_assignment): columns from its definition
        const [, schema, table, body] = m;
        const full = `${schema}.${table}`;
        if (byName.has(full)) throw new Error(`${o.file}: table ${full} already exists`);
        const defs = []; let depth = 0; let cur = '';
        for (const ch of body) {
          if (ch === '(') depth++;
          if (ch === ')') depth--;
          if (ch === ',' && depth === 0) { defs.push(cur.trim()); cur = ''; } else cur += ch;
        }
        if (cur.trim()) defs.push(cur.trim());
        const columns = [];
        for (const d of defs) {
          const toks = d.split(' '); const name = toks.shift(); const typeToks = [];
          while (toks.length && !TYPE_STOP.test(toks[0])) typeToks.push(toks.shift());
          const rest = toks.join(' ');
          columns.push({ name, type: typeToks.join(' '), notNull: /NOT NULL/i.test(rest), cons: rest.replace(/\s*NOT NULL\s*/i, ' ').trim(), note: `(table added by ${o.id})`, source: o.id });
        }
        const t = { schema, table, full, group: o.id, ldm: '', flags: [], description: o.header, columns, keys: [], checks: [], indexes: [], ctl: {}, changes: [`${o.id}: table created`] };
        tables.push(t); byName.set(full, t);
      } else if ((m = st.match(/^ALTER TABLE (\w+\.\w+) ADD CONSTRAINT (\w+) ((PRIMARY KEY|FOREIGN KEY|UNIQUE) .*)$/i))) {
        const t = byName.get(m[1]); if (!t) throw new Error(`${o.file}: unknown table ${m[1]}`);
        t.keys.push({ sql: `${m[2]} ${m[3]}`, source: o.id });
      } else if ((m = st.match(/^ALTER TABLE (\w+\.\w+) (ENABLE|FORCE) ROW LEVEL SECURITY$/i))) {
        const t = byName.get(m[1]); if (!t) throw new Error(`${o.file}: unknown table ${m[1]}`);
        t.ctl.RLS = m[2].toUpperCase() === 'FORCE' ? 'FORCE' : (t.ctl.RLS || 'ENABLE');
      } else if ((m = st.match(/^ALTER TABLE (\w+\.\w+) ADD COLUMN (?:IF NOT EXISTS )?(\w+) (.*)$/i))) {
        const t = byName.get(m[1]); if (!t) throw new Error(`${o.file}: unknown table ${m[1]}`);
        const toks = m[3].split(' '); const typeToks = [];
        while (toks.length && !TYPE_STOP.test(toks[0])) typeToks.push(toks.shift());
        const rest = toks.join(' ');
        const notNull = /NOT NULL/i.test(rest);
        t.columns.push({ name: m[2], type: typeToks.join(' '), notNull, cons: rest.replace(/\s*NOT NULL\s*/i, ' ').trim(), note: `(added by ${o.id})`, source: o.id });
        t.changes.push(`${o.id}: column ${m[2]} added`);
      } else if ((m = st.match(/^ALTER TABLE (\w+\.\w+) ALTER COLUMN (\w+) DROP NOT NULL$/i))) {
        // M035 audit.audit_event.actor_id: a column made nullable
        const t = byName.get(m[1]); if (!t) throw new Error(`${o.file}: unknown table ${m[1]}`);
        const col = t.columns.find((c) => c.name === m[2]); if (!col) throw new Error(`${o.file}: unknown column ${m[1]}.${m[2]}`);
        col.notNull = false;
        col.note = `${col.note ? col.note + ' ' : ''}(NOT NULL dropped by ${o.id})`.trim();
        t.changes.push(`${o.id}: column ${m[2]} made nullable`);
      } else if ((m = st.match(/^ALTER TABLE (\w+\.\w+) ALTER COLUMN (\w+) SET DEFAULT (.+)$/i))) {
        // M126 (Run 12 R4 fix, SAF-58-AC5): a column default changed (created_at now() -> clock_timestamp())
        const t = byName.get(m[1]); if (!t) throw new Error(`${o.file}: unknown table ${m[1]}`);
        const col = t.columns.find((c) => c.name === m[2]); if (!col) throw new Error(`${o.file}: unknown column ${m[1]}.${m[2]}`);
        col.cons = /DEFAULT\s+\S+/i.test(col.cons) ? col.cons.replace(/DEFAULT\s+\S+/i, `DEFAULT ${m[3]}`) : `DEFAULT ${m[3]} ${col.cons}`.trim();
        col.note = `${col.note ? col.note + ' ' : ''}(default set by ${o.id})`.trim();
        t.changes.push(`${o.id}: column ${m[2]} default changed`);
      } else if ((m = st.match(/^ALTER TABLE (\w+\.\w+) DROP CONSTRAINT (\w+)$/i))) {
        const t = byName.get(m[1]); if (!t) throw new Error(`${o.file}: unknown table ${m[1]}`);
        // M046: a dropped key (UNIQUE / FOREIGN KEY) is removed from the table's keys and recorded as a change (its
        // replacement, if any, is a later statement of its own); a dropped CHECK must be re-added (pendingDrop)
        const k = t.keys.findIndex((x) => x.sql.startsWith(`${m[2]} `));
        if (k >= 0) { t.keys.splice(k, 1); t.changes.push(`${o.id}: constraint ${m[2]} dropped`); }
        else t.pendingDrop = m[2];
      } else if ((m = st.match(/^ALTER TABLE (\w+\.\w+) ADD CONSTRAINT (\w+) (CHECK .*)$/i))) {
        const t = byName.get(m[1]); if (!t) throw new Error(`${o.file}: unknown table ${m[1]}`);
        const name = m[2]; const check = m[3];
        const col = t.columns.find((c) => name === `${t.table}_${c.name}_check`);
        if (col) {
          col.cons = col.cons.replace(/CHECK [\s\S]*$/, '').replace(/;\s*$/, '').trim();
          col.cons = (col.cons ? col.cons + '; ' : '') + check + ` (replaced by ${o.id})`;
          t.changes.push(`${o.id}: check on ${col.name} widened`);
        } else if (t.pendingDrop === name && t.checks.some((x) => x.sql.startsWith(`${name} `))) {
          // M075: a named table CHECK dropped and re-added under its own name replaces the earlier definition
          const i = t.checks.findIndex((x) => x.sql.startsWith(`${name} `));
          t.checks[i] = { sql: `${name} ${check}`, source: o.id };
          t.changes.push(`${o.id}: check ${name} replaced`);
        } else {
          t.checks.push({ sql: `${name} ${check}`, source: o.id });
          t.changes.push(`${o.id}: check ${name} added`);
        }
        delete t.pendingDrop;
      } else if ((m = st.match(/^CREATE (UNIQUE )?INDEX (\w+) ON (\w+\.\w+) (.*)$/i))) {
        const t = byName.get(m[3]); if (!t) throw new Error(`${o.file}: unknown table ${m[3]}`);
        t.indexes.push({ sql: st, source: o.id });
        t.changes.push(`${o.id}: index ${m[2]} added`);
      } else if ((m = st.match(/^CREATE VIEW (\w+\.\w+)/i))) {
        views.push({ name: m[1], source: o.id, sql: st });
      } else if ((m = st.match(/^CREATE OR REPLACE VIEW (\w+\.\w+)/i))) {
        // M292: a view replaced in place (same columns) keeps its creating migration and shows the current definition
        const v = views.find((x) => x.name === m[1]);
        if (v) { v.sql = st; v.source = `${v.source.split(' ')[0]} (replaced by ${o.id})`; } else views.push({ name: m[1], source: o.id, sql: st });
      } else {
        other.push({ source: o.id, kind: (st.match(/^(CREATE OR REPLACE FUNCTION|CREATE POLICY|REVOKE|GRANT|DO|CREATE FUNCTION)/i) || ['statement'])[0].toUpperCase(), text: st.slice(0, 120) });
      }
    }
  }
  for (const t of tables) if (t.pendingDrop) throw new Error(`${t.full}: constraint ${t.pendingDrop} dropped and not replaced; extend the generator`);
  return { views, other };
}

// ---------- 3. rendering ----------
function render(tables, overlays, views, other) {
  const files = new Map();
  const rlsOf = (t) => t.ctl.RLS || 'none';
  const forced = (t) => /FORCE/.test(rlsOf(t));
  const retention = (t) => t.flags.includes('retention-governed');
  const count = { tables: tables.length, columns: tables.reduce((n, t) => n + t.columns.length, 0) };

  for (const schema of SCHEMAS) {
    const ts = tables.filter((t) => t.schema === schema).sort((a, b) => a.table.localeCompare(b.table));
    if (!ts.length) continue;
    const L = [];
    L.push(`# Data dictionary - schema \`${schema}\``, '');
    L.push('Generated by `node tools/schema-doc/gen.mjs`. Do not edit by hand; see [README](README.md).', '');
    L.push(`${ts.length} tables. Columns: name, type, nullability, default and column constraint, description, and the migration that created the column.`, '');
    L.push('| Table | Group | RLS | Retention-governed | Properties |', '|---|---|---|---|---|');
    for (const t of ts) L.push(`| [${t.full}](#${t.full.replace(/[^a-z0-9_-]/g, '').toLowerCase()}) | ${t.group} | ${md(rlsOf(t))} | ${retention(t) ? 'yes' : 'no'} | ${md(t.flags.join(', '))} |`);
    L.push('');
    for (const t of ts) {
      L.push(`## ${t.full}`, '');
      if (t.description) L.push(t.description, '');
      if (TABLE_NOTES[t.full]) L.push(`Note: ${TABLE_NOTES[t.full]}`, '');
      L.push(`- Migration group: ${t.group}${t.changes.length ? '; later changes: ' + t.changes.join('; ') : ''}`);
      L.push(`- Logical model reference: ${t.ldm || 'none'}`);
      L.push(`- Properties: ${t.flags.join(', ') || 'none'}`);
      L.push(`- Row-level security: ${rlsOf(t)}${forced(t) ? ' (FORCE: applies to the table owner as well)' : ''}`);
      L.push(`- Retention-governed: ${retention(t) ? 'yes (rows carry a retention stamp; no user delete inside the retention period)' : 'no'}`);
      for (const k of ['ww_app', 'ww_operator', 'triggers']) if (t.ctl[k]) L.push(`- ${k === 'triggers' ? 'Triggers' : 'Grants to ' + k}: ${t.ctl[k]}`);
      L.push('', '| Column | Type | Null | Default / constraint | Description | Source |', '|---|---|---|---|---|---|');
      for (const c of t.columns) L.push(`| ${c.name} | ${md(c.type)} | ${c.notNull ? 'NOT NULL' : 'NULL'} | ${md(c.cons)} | ${md(c.note)} | ${c.source} |`);
      L.push('');
      if (t.keys.length) { L.push('Keys and foreign keys:', ''); for (const k of t.keys) L.push(`- \`${k.sql}\``); L.push(''); }
      if (t.checks.length) { L.push('Table checks:', ''); for (const k of t.checks) L.push(`- \`${k.sql}\`${k.source !== t.group ? ` (${k.source})` : ''}`); L.push(''); }
      if (t.indexes.length) { L.push('Indexes:', ''); for (const k of t.indexes) L.push(`- \`${k.sql}\`${k.source !== t.group ? ` (${k.source})` : ''}`); L.push(''); }
    }
    files.set(`${schema}.md`, L.join('\n'));
  }

  const V = ['# Data dictionary - views', '', 'Generated by `node tools/schema-doc/gen.mjs`. Every view is created `WITH (security_invoker = true)`, so the row-level security of the caller applies.', ''];
  for (const v of views.sort((a, b) => a.name.localeCompare(b.name))) V.push(`## ${v.name}`, '', `Created by ${v.source}.`, '', '```sql', v.sql, '```', '');
  files.set('views.md', V.join('\n'));

  const M = ['# Schema migrations', '', 'Generated by `node tools/schema-doc/gen.mjs`.', '',
    'Groups M002-M010 are generated from the Physical Data Model by `tools/pdm-gen/gen.mjs` (`*.generated.sql`) with hand-written controls next to them (`*.controls.sql`). M001 creates the schemas, roles grants and shared trigger functions. Later numbers are hand-written additive migrations; applied migrations are frozen by the checksum test (`backend/tests/Wrenchwell.Tests.Structural/migrations.lock.json`).', '',
    'Numbers not listed (M014-M017, M019, M022) were reserved for rounds that did not need a schema change (M019 was written and withdrawn before commit, decision D50); they do not exist in the database.', '',
    '| Migration | File | Purpose (from the file header) |', '|---|---|---|'];
  // groups generated from the PDM only: a table created by an additive migration (M024, M025) is listed with its overlay
  const pdmGroups = [...new Set(tables.filter((t) => !t.changes.includes(`${t.group}: table created`)).map((t) => t.group))].sort();
  M.push('| M001 | M001_Foundations.sql | Schemas, roles grants, shared trigger functions |');
  for (const g of pdmGroups) M.push(`| ${g} | ${readdirSync(sqlDir).filter((f) => f.startsWith(g + '_')).join(', ')} | ${tables.filter((t) => t.group === g).length} tables from the PDM |`);
  for (const o of overlays) M.push(`| ${o.id} | ${o.file} | ${md(o.header)} |`);
  M.push('', '## Non-table statements in the additive migrations', '', '| Migration | Kind | Statement (first 120 characters) |', '|---|---|---|');
  for (const s of other) M.push(`| ${s.source} | ${s.kind} | \`${md(s.text)}\` |`);
  M.push('');
  files.set('migrations.md', M.join('\n'));

  const R = ['# Wrenchwell data dictionary', '',
    'This folder documents every table and column of the Wrenchwell database. It is generated from the model, so it cannot drift by hand: the source is the Gate 1 Physical Data Model (`docs/architecture/Wrenchwell_PDM_v1.html`, the same source `tools/pdm-gen` turns into the migration SQL) plus every later additive migration in `backend/src/Wrenchwell.Data/Migrations/Sql/`.', '',
    `Totals: ${count.tables} tables, ${count.columns} columns, ${views.length} views, ${overlays.length + 1 + pdmGroups.length} migrations.`, '',
    '## Pages', '',
    ...SCHEMAS.filter((s) => tables.some((t) => t.schema === s)).map((s) => `- [${s}](${s}.md) - ${tables.filter((t) => t.schema === s).length} tables`),
    '- [views](views.md) - reporting and rules views',
    '- [migrations](migrations.md) - every migration and what it changed', '',
    '## Conventions that apply to every tenant table', '',
    '- `org_id` (uuid, NOT NULL) is the tenant key; the primary key is `(org_id, id)` and foreign keys between tenant tables include `org_id`, so a row can only reference rows of its own organization.',
    '- `id` is a UUIDv7 generated by the application (`CHECK uuid_extract_version(id) = 7`).',
    '- Row-level security is enabled and forced; the policy compares `org_id` with the session setting `app.org_id`. No setting means no rows.',
    '- Standard columns `created_at`, `created_by`, `updated_at`, `updated_by`, `row_version` (and `client_time`, `device_id` on offline-ready tables) are marked as such in the column notes.',
    '- There is no generic soft-delete column: users and assets are deactivated or retired, retention-governed rows cannot be deleted by a user inside their retention period.',
    '- Audit tables (`audit.*`) are append-only; the application role cannot update or delete them.', '',
    '## How to regenerate', '',
    'From the repository root, with Node 20 or later (no packages needed):', '',
    '```', 'node tools/schema-doc/gen.mjs', '```', '',
    'Run it after any schema change (a new migration SQL file or a change to the PDM source) and commit the result. `node tools/schema-doc/gen.mjs --check-only` exits with code 1 if the committed pages differ from a fresh generation (use it in the release step, PLT-40 AC1).', '',
    'A new additive migration is picked up automatically when it uses the statement forms the generator understands: `ALTER TABLE s.t ADD COLUMN [IF NOT EXISTS]`, `ALTER TABLE s.t DROP CONSTRAINT` followed by `ADD CONSTRAINT ... CHECK` (a dropped UNIQUE or FOREIGN KEY constraint is removed from the table and listed as a change), `CREATE [UNIQUE] INDEX`, `CREATE VIEW`, `CREATE OR REPLACE VIEW` (replaces the definition shown). Any other statement is listed on the migrations page; a dropped constraint that is not replaced stops the generator so the gap cannot pass silently.', '',
    '## Drift check against a migrated database (PLT-40 AC2)', '',
    'Export the column list of the migrated database (partitions of `audit.audit_event` are excluded, they share the parent\'s columns) and compare it with the dictionary:', '',
    '```',
    'psql -At -F, -d <database name> -c "SELECT n.nspname, c.relname, a.attname FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace JOIN pg_attribute a ON a.attrelid = c.oid WHERE n.nspname IN (\'platform\',\'app\',\'audit\',\'rules\',\'reporting\') AND c.relkind IN (\'r\',\'p\') AND NOT c.relispartition AND a.attnum > 0 AND NOT a.attisdropped ORDER BY 1, 2, a.attnum" > columns.csv',
    'node tools/schema-doc/gen.mjs --drift columns.csv',
    '```', '',
    'The database name is always given explicitly (there is no default). The check prints every table or column found on one side only and exits with code 1 if there is any difference. It is not yet wired into the release build: see the integrator note in `docs/traceability/obligations.md` (O11).', '',
    '## Export schema (PLT-40 AC3)', '',
    'The complete tenant export (`backend/src/Wrenchwell.Modules.Exports/ExportService.cs`) writes one file per tenant table, `data/<schema>.<table>.jsonl`, one JSON object per row produced by PostgreSQL `row_to_json`, so the field names are exactly the column names in this dictionary. Types follow the PostgreSQL JSON mapping: uuid, text, date and timestamptz as JSON strings (timestamps in ISO 8601 with offset), numeric and integer as JSON numbers, boolean as true/false, jsonb as nested JSON. The export file `schema.json` lists the tables, their migration group and flags, but not the columns: a reader uses this dictionary for column names and types.', '',
    'Named exclusions: `app.person_preference` (per-person interface settings, not tenant records; `ExportExclusions.PersonalTables`) has no data file and no `schema.json` entry. Tables added after the PDM (M024 `app.team_role_assignment`, M025 `app.person_preference`, M027 `app.saml_assertion_seen`) are known to the export through the hand-written `SchemaCatalogExtras` next to the generated catalog.', '', 'Open point (PLT-40 AC3): no automated comparison of a real export with the dictionary exists yet; the integrator adds it at release or records a deviation.', ''];
  files.set('README.md', R.join('\n'));
  return files;
}

// ---------- 4. main ----------
const args = process.argv.slice(2);
const tables = readPdm();
const overlays = readOverlays();
const { views, other } = applyOverlays(tables, overlays);
const files = render(tables, overlays, views, other);

if (args[0] === '--drift') {
  if (!args[1]) { console.error('usage: --drift <columns.csv>'); process.exit(2); }
  const db = new Set(readFileSync(args[1], 'utf8').split(/\r?\n/).map((l) => l.trim()).filter(Boolean).map((l) => l.split(',').slice(0, 3).join('.'))
    .filter((x) => !x.startsWith('platform.__ef_migrations_history.'))); // migration tooling's own table, not product schema
  const doc = new Set(tables.flatMap((t) => t.columns.map((c) => `${t.full}.${c.name}`)));
  const onlyDb = [...db].filter((x) => !doc.has(x)).sort();
  const onlyDoc = [...doc].filter((x) => !db.has(x)).sort();
  for (const x of onlyDb) console.log(`in database, not in dictionary: ${x}`);
  for (const x of onlyDoc) console.log(`in dictionary, not in database: ${x}`);
  console.log(`drift check: ${db.size} database columns, ${doc.size} dictionary columns, ${onlyDb.length + onlyDoc.length} differences`);
  process.exit(onlyDb.length + onlyDoc.length ? 1 : 0);
}

if (args[0] === '--check-only') {
  let diff = 0;
  for (const [name, text] of files) {
    const p = join(outDir, name);
    if (!existsSync(p) || readFileSync(p, 'utf8') !== text) { console.log(`out of date: docs/data-dictionary/${name}`); diff++; }
  }
  process.exit(diff ? 1 : 0);
}

mkdirSync(outDir, { recursive: true });
for (const [name, text] of files) writeFileSync(join(outDir, name), text, 'utf8');
console.log(`wrote ${files.size} files to docs/data-dictionary (${tables.length} tables, ${tables.reduce((n, t) => n + t.columns.length, 0)} columns, ${views.length} views, ${overlays.length} additive migrations)`);
