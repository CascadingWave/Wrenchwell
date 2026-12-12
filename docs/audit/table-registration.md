# Table registration: retention and audit exemptions (REL-R7-3)

**Status:** Proposed by QA qa15, reviewed by the Developer. Written 2026-11-11 (Run 7 round R4) against the migration SQL
up to M080 and the data dictionary (`docs/data-dictionary/`). The exemption reasons are reviewed at Gate 5.

**What this file is.** Every table of the schemas `app`, `platform`, `audit`, `rules` and `reporting` must be accounted for
in one of two ways, and the structural test `Run7RoundR4RegistrationTests` (REL-R7-3) reads the live migrated test database
and fails when one is neither:

1. a retention record type in `backend/src/Wrenchwell.Data/Seed/system-seed.json` (`record_types`, key `table`); a child
   whose retention follows its parent is a record type with `follows` and `follows_column` (a follower entry); or
2. a row in the table below, with one of the five reason classes: `reference data`, `derived or cache`,
   `append-only ledger kept forever`, `join row of a registered parent`, `operational scratch`.

A table with both a record type and an exemption row fails too (keep one). An exemption row naming a table that no longer
exists fails, and so does a record type naming a missing table. Partitions of `audit.audit_event` are counted once, under
their parent (which has the record type `audit_event`).

**Conservative rule (REL-R7-3).** A table holding person, request, work, stock, audit, file or financial records is not
exempted without a written reason, and stays `purge: false` unless an existing retention policy purges it. Tables of that
kind that QA proposed for a record type were decided by the Developer in R4 (ruling RS, conservative: no retention
behaviour changes in a hardening round, nothing becomes purgeable): each is exempted below with a written reason and stays
`purge: false` (no policy can name a table without a record type): `app.work_order_approval`, `app.work_order_assignment`,
`app.team_member`, `app.team_role_assignment`, `app.delegation`, `app.invitation`, `app.notification`, `platform.organization`.
Domain rule 3 (docs/podium/domain-rules.md) names the same eight tables (fix round 3, FR-R7-3; a structural test keeps the two lists equal). A follower record type for the work-order rows is the cleaner long-term registration and is listed in the release notes'
deferred part.

## Table exemptions

| Table | Reason class | Reason |
|---|---|---|
| `app.asset_bom_line` | join row of a registered parent | A spare part expected for one asset; it lives and is retained with the asset (record type `asset`). |
| `app.asset_class` | reference data | The organization's equipment categories (configuration). Retired, not deleted; assets keep the class id. |
| `app.asset_closure` | derived or cache | Closure table of the equipment tree, rebuilt in the same transaction as every parent change from `app.asset`. |
| `app.asset_edit_restriction` | reference data | Configuration: which assets only named roles may edit. Holds no record of work. |
| `app.asset_edit_restriction_role` | reference data | The roles of one edit restriction (the repeating attribute of the restriction); configuration only. |
| `app.attribute_definition` | reference data | Run 9 R2 (PEN-17): the attribute definitions a pack registers, materialized for the organization when it switches the pack on (code, subject kind, value type, scale, choices, protected). Configuration; deactivated, never deleted. The values are `app.attribute_value_history` (record type `attribute_value_history`). |
| `app.automation_cursor` | operational scratch | The automation engine's read position over the event stream; positions only, no business content. |
| `app.automation_engine_state` | operational scratch | The engine's per-organization run state (kill switch, counters); the runs themselves are `automation_run`. |
| `app.business_calendar` | reference data | Working calendar header of one site (configuration). |
| `app.business_calendar_day` | reference data | Weekly working pattern of a site calendar (configuration). |
| `app.business_calendar_exception` | reference data | Dated calendar exceptions; a change inserts a new row and supersedes the old one, so clocks that used a row can still be explained. |
| `app.checklist_template` | reference data | Checklist definitions (configuration). Work orders copy the published version into their own steps. |
| `app.checklist_template_attachment` | join row of a registered parent | Links a checklist template to a stored file; the file itself is `app.file_object` (record type `file`). |
| `app.checklist_template_safety_item` | reference data | Safety items of a checklist template version; copied into `work_order_safety_item` when used. |
| `app.checklist_template_step` | reference data | Steps of a checklist template version; copied into `work_order_step` when used. |
| `app.checklist_template_version` | reference data | Versions of a checklist template (draft, published, superseded); superseded versions stay. |
| `app.class_default_field` | reference data | Default or required fields of an asset class, applied at creation only. |
| `app.config_list` | reference data | Admin-editable choice lists (statuses, reasons, units). |
| `app.config_list_value` | reference data | One choice of a list; made inactive, never deleted, while any record uses it. |
| `app.configuration_change` | append-only ledger kept forever | Audit-kind row: an admin-visible change-log entry pointing to the field-level audit event. Update and delete are refused by trigger; the audit event is the record of truth (record type `audit_event`). |
| `app.credential` | join row of a registered parent | Person data: a user's password verifier and lockout state. It belongs to the user (record type `user`) and is never exported; erasure for deactivated users is an owed counsel decision. |
| `app.criticality_level` | reference data | One level of the organization's criticality scale; assets store the level id. |
| `app.criticality_scale` | reference data | The organization's criticality scale (configuration). |
| `app.custom_field_definition` | reference data | Admin-defined extra fields; the values are `custom_field_value` (registered). |
| `app.custom_field_type_requirement` | reference data | Which custom field a work order type requires at create (configuration). |
| `app.dashboard_tile` | join row of a registered parent | A tile of one dashboard (record type `dashboard`). |
| `app.data_quality_item` | derived or cache | A recorded data-quality signal computed from other records; recomputed, never a record of its own. |
| `app.downtime_cost_rate` | reference data | Financial configuration: the customer's own downtime cost per hour. A change inserts a new effective row, so older figures can be recomputed; the costs themselves sit on the work order records. |
| `app.escalation_rule` | reference data | What happens when a notification is not acknowledged (configuration). |
| `app.external_identity_link` | join row of a registered parent | Person data: ties a user (record type `user`) to their identity at the sign-in provider. |
| `app.idempotency_key` | operational scratch | Replay store for API writes; a row only answers replays inside its window. No cleanup job exists in core 1.0 (rows are kept; Gate 4 CSE-R7-G4-10 correction). A failed request removes its own row before the response (the only delete). |
| `app.identity_provider` | reference data | The organization's single-sign-on provider settings. |
| `app.intake_link` | reference data | Request configuration: a public reporting link of one site. The requests it receives are `work_request` (registered); link changes are audited (`requests.intakelink.*`). |
| `app.intake_reviewer` | reference data | Designated and fallback reviewers of an intake link; deactivated, never deleted. |
| `app.ip_allow_entry` | reference data | Address ranges from which a user or team may sign in (security configuration). |
| `app.kpi_alert_firing` | join row of a registered parent | One firing of a KPI alert rule (record type `kpi_alert_rule`). |
| `app.kpi_alert_recipient` | join row of a registered parent | A recipient of a KPI alert rule (record type `kpi_alert_rule`). |
| `app.kpi_definition` | reference data | The KPI library; the approved versions are `kpi_definition_version` (registered). |
| `app.label_format` | reference data | Label layouts (sheet grids and printer sizes). |
| `app.labor_rate` | append-only ledger kept forever | Financial: a rate per role in USD per hour from a start date. Append-only for its meaning and named by `time_entry.labor_rate_id`, so it must outlive every time entry that used it. |
| `app.location_closure` | derived or cache | Closure table of the location tree, rebuilt in the same transaction as every parent change. |
| `app.location_node_type` | reference data | The licensee's own labels for tree levels. |
| `app.location_node_type_allowed_parent` | reference data | Allowed parent types of a node type (configuration). |
| `app.mfa_factor` | join row of a registered parent | Person data: a user's second factor (record type `user`). |
| `app.notification_preference` | join row of a registered parent | A user's channels and quiet hours (record type `user`). |
| `app.notification_template` | reference data | Wording of a message per type and channel; shipped defaults and organization overrides. |
| `app.numbering_sequence` | reference data | Numbering configuration and its next number. |
| `app.onboarding_progress` | operational scratch | Progress of the onboarding sequence of one organization; its changes are audited (`imports.onboarding.*`). |
| `app.outbox_message` | operational scratch | Mail waiting to be sent with retry state; sent rows stay with their final state (no cleanup job in core 1.0; Gate 4 CSE-R7-G4-10 correction). The record of sending is `delivery_log_entry` (registered). |
| `app.pack_switch` | reference data | Industry pack on or off per organization or site; a change closes the old row and inserts a new one. |
| `app.pack_transaction_type` | reference data | Run 9 R2 (PEN-18): the stock transaction types a pack registers (base kind, target, reason and reversal rules), materialized for the organization when it switches the pack on. Configuration; deactivated, never deleted. The ledger rows that name a type are `app.stock_transaction`. |
| `app.packet_required_item` | reference data | Run 9 R7 (PEN-48, D1, D23): the items a pack lists for the cover sheet of a record packet (record type, item code, label, kind, source, whether a valid-through date is needed), materialized for the organization when it switches the pack on (`reporting.packet_item.registered` per row) and retired by `effective_to` (`reporting.packet_item.retired`). Configuration; never deleted, never a record of work. |
| `app.passkey` | join row of a registered parent | Person data: a registered WebAuthn credential of a user (record type `user`). |
| `app.password_reset_request` | operational scratch | Single-use, short-lived reset request; an expired or used row is never valid again and is kept (no cleanup job in core 1.0; Gate 4 CSE-R7-G4-10 correction); use is audited. |
| `app.permit_template` | reference data | Permit definitions; work orders hold their own permit records (`work_order_permit`, registered). |
| `app.person_preference` | join row of a registered parent | A person's saved shell settings (record type `user`). |
| `app.pm_instance_meter` | join row of a registered parent | Meter state of one meter trigger of one PM instance (record type `pm_instance`). |
| `app.pm_source_cursor` | operational scratch | The PM sweep's read position per source (meter, event); positions only. |
| `app.pm_worker_heartbeat` | operational scratch | One row per organization: when the PM sweep last ran. |
| `app.qualification_type` | reference data | The configurable list of certifications; the person's qualifications are `qualification` (registered). |
| `app.record_slot_assignment` | join row of a registered parent | Run 9 R3 (PEN-25, PEN-27): a person expected to sign a slot of one pack record (the roster of a group slot, or the assignee of a single slot); lives and is retained with its pack record (record type `pack_record`). Withdrawn with a reason, never deleted. |
| `app.record_type_step_up_setting` | reference data | Run 9 R3 (PEN-21, K523): the session step-up mode of a record type from a date (strict or session_relaxed), drafted by one administrator and approved by another. Configuration; withdrawn or superseded, never deleted; every change is audited (`records.stepupsetting.*`). |
| `app.record_tombstone` | append-only ledger kept forever | Marker that a row was removed, so an offline device learns of it. Update and delete are refused by trigger; the purge itself is `rules.purge_record` (registered). |
| `app.recovery_code` | join row of a registered parent | Person data: single-use recovery codes of a user (record type `user`). |
| `app.report_schedule_recipient` | join row of a registered parent | A recipient of a report schedule (record type `report_schedule`). |
| `app.report_schedule_run` | join row of a registered parent | One run of a report schedule (record type `report_schedule`); the deliveries are `report_delivery` (registered). |
| `app.report_share` | join row of a registered parent | A share of a saved report (record type `saved_report`). |
| `app.request_category` | reference data | Request categories (configuration); requests keep the category version they used. |
| `app.request_category_version` | reference data | Form versions of a request category; old requests keep theirs. |
| `app.request_routing_rule` | reference data | Routing rules of requests to teams (configuration). |
| `app.request_site_queue` | reference data | The default queue (team) of one site. |
| `app.saml_assertion_seen` | operational scratch | SAML replay and request tracking; short-lived. |
| `app.intake_link_qr_once` | operational scratch | Run 18 (M294, FX18-2): the key-ring-sealed intake link token kept 10 minutes for its one QR take by any API copy; the sealed value is cleared at the take or the expiry; no personal data. |
| `app.sync_quarantine_rate` | operational scratch | Run 18 Gate 4 (M295, review fix O3, F2024): one counter row per mobile device for the quarantine intake's per-minute limit, shared by every API copy; a device id, a minute and a count; no personal data. |
| `app.session` | operational scratch | One period of authenticated use; idle and absolute expiry; sign-ins are audited. |
| `app.site_freeze_rule` | reference data | A site's opt-in to the frozen planning week (configuration). |
| `app.team` | reference data | Groups of users for assignment and permissions (configuration); deactivated, not deleted. |
| `app.tenant_configuration` | reference data | Per-organization settings, one row per organization. |
| `app.user_grid_preference` | join row of a registered parent | A user's saved grid state (record type `user`). |
| `app.webhook_cursor` | operational scratch | A webhook consumer's pull position; positions only. |
| `app.webhook_subscription` | reference data | Webhook subscription settings (configuration); the events are `webhook_event` (registered). |
| `app.work_order_priority_setting` | reference data | Work order priorities of the organization (configuration). |
| `app.work_order_status_setting` | reference data | Work order status labels of the organization (configuration). |
| `app.work_order_template` | reference data | Work order templates; orders copy what they use. |
| `app.work_order_type_setting` | reference data | Work order types of the organization (configuration). |
| `audit.audit_chain_head` | derived or cache | Audit kind: the current head (last sequence and hash) of each organization's chain, derived from `audit.audit_event` (registered) and checked by `tg_audit_chain_check`. |
| `platform.__ef_migrations_history` | append-only ledger kept forever | One row per applied migration; the upgrade path reads it. Never purged. |
| `platform.backup_restore_record` | append-only ledger kept forever | Operator register of backups, restores and restore tests; no application grant. |
| `platform.import_template` | reference data | System-defined CSV layouts per import kind. |
| `platform.installation_profile` | reference data | Facts about this installation. |
| `platform.notification_type` | reference data | Catalog of events that can notify. |
| `platform.operator_credential` | join row of a registered parent | Operator password verifier (record type `operator`). |
| `platform.operator_mfa_factor` | join row of a registered parent | Operator second factor (record type `operator`). |
| `platform.operator_password_reset_request` | operational scratch | Single-use, short-lived operator password reset; an expired or used row is kept (no cleanup job). |
| `platform.operator_recovery_code` | join row of a registered parent | Operator recovery codes (record type `operator`). |
| `platform.operator_session` | operational scratch | Operator console session; short-lived. |
| `platform.pack` | reference data | Installed packs and the core. |
| `platform.pack_content_version` | reference data | Versions of a pack's data content; additive. |
| `platform.pack_flag_definition` | reference data | Flags an asset can carry, owned by a pack. |
| `platform.permission` | reference data | System-defined permission catalog. |
| `platform.platform_job_record` | operational scratch | Platform-wide job monitor (pack load, partition maintenance, record type registrations); no organization data. |
| `platform.provisioning_template` | reference data | Reusable starting configuration for a new organization; never copies tenant data. |
| `platform.tenant_limit` | reference data | Per-organization limits set by the operator. |
| `platform.tenant_usage_counter` | derived or cache | Usage counters only, recomputed by the worker; never content. |
| `platform.upgrade_record` | append-only ledger kept forever | History of version upgrades and rollbacks; no application grant. |
| `reporting.bi_login` | reference data | Registered BI login roles of the installed edition (security configuration). |
| `rules.record_type` | reference data | Catalog of record kinds retention can govern (filled from `system-seed.json`). |
| `rules.rule_set` | reference data | Named, versioned groups of rule values. |
| `rules.rule_value` | reference data | Typed values of a rule set with their own effective dates; versions are added, not edited. |
| `app.work_order_approval` | join row of a registered parent | Developer R4 (RS): an approval decision on one work order; kept with the work order (record type `work_order`), never purged on its own; every decision is also an audit event. |
| `app.work_order_assignment` | join row of a registered parent | Developer R4 (RS): who is assigned to one work order; kept with the work order (record type `work_order`), never purged on its own; assignments are audited. |
| `app.team_member` | join row of a registered parent | Developer R4 (RS): a person's membership of a team; ends by an end date (soft), kept while the team and the user exist (record type `user`); changes are audited. |
| `app.team_role_assignment` | join row of a registered parent | Developer R4 (RS): a role granted through a team; ends by an end date (soft), kept like `role_assignment`; changes are audited. |
| `app.delegation` | join row of a registered parent | Developer R4 (RS): an approval right held for a period on behalf of another user; ends by its period, never deleted, kept with the user (record type `user`); audited. |
| `app.invitation` | join row of a registered parent | Developer R4 (RS): an invitation of a person (pending, accepted, withdrawn or expired); kept with the user it made or the inviting organization, never purged in core 1.0; audited. |
| `app.notification` | operational scratch | Developer R4 (RS): an in-app message to a person derived from an event already audited; it holds no record of its own beyond read state and is kept (no purge in core 1.0). |
| `platform.organization` | reference data | Developer R4 (RS): the tenant registry row itself; its life (creation, suspension, offboarding) follows the operator runbooks, not a retention record type; changes are in the operator action log. |
| `app.calc_recompute_request` | operational scratch | Run 9 R1 (PEN-09): the recompute queue of late calculation series entries (pending, done or failed); the runs it writes are the record (`calc_run`); never deleted, its changes are audited (`calculations.recompute.*`). |
| `app.clock_event_cursor` | operational scratch | Run 9 R1b (PEN-07): the clock event starter's read position in the audit log (one row per organization and source); the clocks it starts, pauses and resumes are the record (`work_order_clock`, `work_order_clock_pause`) and are audited (`workorders.clock.*`); never deleted. |
| `app.procedure_authorization` | reference data | Run 9 R3 (PEN-26, D11): who is authorized on (or assigned to) a procedure from a date; the procedure_user set of a slot rule reads it. Configuration; ended (effective_to), never deleted; recorded and ended with an audit row. |
| `app.signature_content` | join row of a registered parent | Run 9 R3 (D33, K519): the canonical content a work-order signature hashed, one append-only row per signature; lives and is retained with its signature (record type `signature`, which follows the work order). |
| `app.signature_slot_rule` | reference data | Run 9 R3 (PEN-20, PEN-26, PEN-27): the ordered signature slots of a record type a pack registers, materialized for the organization when it switches the pack on. Configuration; frozen in force, ended (effective_to), never deleted. |
| `app.status_clearance_rule` | reference data | Run 9 R3 (PEN-28, D12): a status of a record type that needs an effective certification (per template, override allowed or not), materialized from pack content at switch-on. Configuration; frozen in force, ended, never deleted. |
| `app.permit_link` | join row of a registered parent | Run 9 R5 (D15): a permit counted for a work order or another permit while the link is open; it lives and is retained with its permit (record type `work_order_permit`); link and end are audited on the permit (`workorders.permit.linked`, `workorders.permit.link_ended`). Ended, never deleted. |
| `app.document_link` | join row of a registered parent | Run 9 R5 (D16, PEN-35-AC4): a document shown on another asset, location node or asset class; it lives and is retained with its document (record type `document`); add and end are audited on the document (`assets.documentlink.added`, `assets.documentlink.ended`). Ended, never deleted. |
| `app.document_pin` | join row of a registered parent | Run 9 R5 (D16, PEN-35-AC1): the revision of a document a work order pinned; it lives and is retained with its work order (record type `work_order`); created and released are audited (`assets.documentpin.created`, `assets.documentpin.released`). Released with a reason, never deleted. |
| `app.hold_acknowledgment` | join row of a registered parent | Run 9 R5 (PEN-31-AC9): a person's acknowledgment of the review of a hold, one per person and hold; it lives and is retained with its hold (record type `hold`); audited on the hold (`assets.hold.review_acknowledged`). Append-only, never deleted. |
| `rules.retention_anchor_stamp` | derived or cache | Run 13 R3 (M217; FLT-21, FLT-22; FL6, FL36): the anchor of one retention clock slot (1 or 2) of one record (the closed date of a work order, the disposal date of its vehicle, a field date of a pack record), derived by the retention pass from records that are themselves registered and audited; the effective end it leads to is carried by `rules.retention_stamp` (record type `retention_stamp`). The stamp is written with `records.retentionstamp.anchored` on the record (same transaction), never deleted (no DELETE grant, `tg_reject_delete`), its identity immutable and its anchor date only moves later. |

## Audit coverage exemptions

REL-R7-3-AC4: each table with a record type is written by at least one event of `docs/audit/event-catalog.md`. A follower
counts as covered when its parent is covered (its changes are audited against the parent). These tables are business
records but are not written through an audit event, for the reason given.

| Table | Reason |
|---|---|
| `audit.audit_event` | The audit rows themselves. |
| `audit.audit_chain_seal` | Written by the chain sealing job as part of the audit trail itself. |
| `audit.audit_chain_verification` | Written by the chain verification as part of the audit trail itself. |
| `audit.export_manifest` | The manifest of an audit export; it is itself the audit record of that export. |
| `platform.operator_action_log` | The operator's own audit log (platform realm, no tenant chain). |
| `rules.retention_stamp` | Written by the retention stamping as a derived stamp of a record that is itself audited. |
| `rules.purge_record` | The record of a purge; it is itself the log of what the purge removed. |
| `platform.operator` | An operator account of the platform realm (no tenant audit chain); every change is written to `platform.operator_action_log` (`operator.created`, `operator.updated`, `operator.deactivated`, `operator.reactivated`, `operator.mfa_reset`; `OperatorAccountService`). |
| `platform.tenant_lifecycle_event` | It is itself the log of an organization's lifecycle (for example created, or offboard_started), written by the platform beside the operator action log entry (`tenant.*`, `TenantRegistryService`, `SandboxService`). |
| `platform.support_grant` | A platform-realm row; no code writes it at this head (it is only read by `TenantRegistryService.GrantsAsync`). A writer must log to `platform.operator_action_log`. |
| `app.site_scope` | Made only inside a role grant or a team role grant; the grant's event (`role_assignment.granted`, entity `app_user`, or `team.role_granted`, entity `team`) carries the site ids. Its rows in `app.site_scope_site` follow it. |
| `app.file_object` | The stored file of an attachment or evidence; it is audited by the owning record's event (for example `identity.qualification.evidence_attached`, the work order, request and part attachment events). `FileService` writes no event of its own. |
| `app.location_pack_flag` | Run 9 R4 (PEN-40, K530): a pack flag row of a location or a storeroom (exactly one target, so it has no single follows parent); set and clear are audited on the target (`locations.packflag.set`, `locations.packflag.cleared`, entity `location_node` or `stock_location`; refusals `locations.packflag.refused`; `LocationFields`), never on the flag row. |
| `app.custom_field_value` | A value row of its owning record; changes are audited on that record (`asset.class_fields_changed`, entity `asset`; `workorders.workorder.field_changed` on the work order), never on the value row. |
| `app.pm_import_batch` | The preview and commit state of a PM import file; the commit writes `scheduling.pmschedule.created` and `edited` per PM with audit source `import_batch` and the batch id. The batch row has no event of its own. |
| `app.webhook_event` | The pull feed of a webhook subscription, built by the feed job from audit events that already exist; it is a copy of audited changes. |
| `app.webhook_delivery_log` | Written by the webhook feed job per pull (outcome and event count); an operational log. Subscription changes are audited (`reporting.webhook.*`). |
| `app.mobile_refresh_token` | A device-bound sign-in credential (stored as a hash only), the mobile form of a session. Its changes are audited on the device: `mobile.session.issued`, `mobile.session.refreshed`, `mobile.session.refresh_reuse_detected`, `mobile.session.ended` and the device revoke and wipe events (entity `mobile_device`). |
| `app.mobile_sync_state` | The download cursor of one device per collection, rewritten on every sync; an operational bookmark, not a business record. The entries it carries are audited by their own events, and each finished sync is counted in `app.mobile_sync_run`. |
| `app.offline_document_mark` | The "keep offline" mark of a document; it is audited on the document it marks (`mobile.document.marked`, `mobile.document.unmarked`, entity `document`, `OfflineDocumentMarkService`), never on the mark row. |

## Run 14: tables registered by a retention record type (listed here for the per-round scans)

These tables are registered by a record type in `system-seed.json` (not an exemption row, so they appear in neither table above):

- `app.refrigerant_transaction`: record type `refrigerant_transaction` (follows `asset` through `appliance_asset_id`), append-only (M226, RR5).
- `app.refrigerant_transaction_addendum`: record type `refrigerant_transaction_addendum` (follows `refrigerant_transaction` through `transaction_id`), append-only (M228).
- `app.refrigerant_cylinder`: record type `refrigerant_cylinder` (M229).
- `app.refrigerant_cylinder_event`: record type `refrigerant_cylinder_event` (follows `refrigerant_cylinder` through `cylinder_id`), append-only (M230).
- `app.calc_selftest_run`: record type `calc_selftest_run` (module calculations, not regulated), append-only (M233, REF-26).
- `app.refrigerant_restatement`: record type `refrigerant_restatement` (follows `asset` through `appliance_asset_id`, not regulated), append-only (M234, REF-24).
- `app.qualification_status_history`: record type `qualification_status_history` (module identity, follows `qualification` through `qualification_id`, not regulated), append-only (M248, REF-59, REF-60); M249 backfills reconstructed rows.
- `app.imported_history_row`: record type `refrigerant_imported_history` (module refrigerant, follows `asset` through `appliance_asset_id`, not regulated, purge false), staged content immutable, decided once by a person, never deleted (M255, REF-69, F1468).

## Run 15: tables registered by a retention record type (listed here for the per-round scans)

- `app.signature_verification_run`: record type `signature_verification_run` (module records, not regulated, purge false: kept with the audit trail, no retention stamp, PD17), append-only (M265, REC-12); written with `records.signature.verifiedall`.
- `app.credential_reset_request`: record type `credential_reset_request` (module identity, regulated, purge false; the `user_identity_attestation` convention), mutable with status moving once from pending to applied, rejected, withdrawn or expired, a terminal row never changes, never deleted (M266, REC-20, REC-32, F1602); written with the `identity.credentialreset.*` events. M291 (FX16-26, RS-R16-26) adds `ck_credential_reset_request_unlock_signer` CHECK (kind <> 'signing_unlock' OR target_is_signer) NOT VALID (23514; existing rows not re-checked; the service owns the signer derivation and re-derives it at apply).
- `app.signing_lock`: record type `signing_lock` (module identity, regulated, purge false; the `credential_reset_request` convention), inserted open on the DB clock, cleared once by an applied `signing_unlock` credential reset request about this lock and person (decided by the clearer), then frozen; one open lock per person; never deleted (M268, REC-33, PD12); M268 also adds `fk_credential_reset_request_signing_lock_id`. Event names are the backend builder's (spec 6: `identity.signinglock.set`, `identity.signinglock.cleared`).
- `app.credential_check`: record type `credential_check` (module identity, regulated, purge false), one row per person, kind and due date; inserted pending, failed or not_testable; pending moves once to passed, failed or lapsed; never deleted (M269, REC-34, PD12). Event names are the backend builder's (spec 6: `identity.credentialcheck.*`).
- `app.policy_acknowledgment`: record type `policy_acknowledgment` (module identity, regulated, purge false, follows nothing; the `user_identity_attestation` / `signing_lock` convention for a person's accountability evidence, raised from the spec's "regulated false", conservative), append-only, one acknowledgment per person and policy revision, written by the person only for themself, `acknowledged_at` on the DB clock, an approved revision of the document with the file hash as stored, never on a shared-device session (M270, REC-48, PD19, F1614). M291 (FX16-27, RS-R16-27) replaces `app.tg_policy_acknowledgment_stamp()`: a null `session_id` is refused (WW001 `ck_policy_acknowledgment_session`); the column stays nullable, no row changed. Event names are the backend builder's (spec 6: `identity.policyack.acknowledged`, `identity.policyack.refused`).
- `app.record_signature.pack_record_addendum_id` (M271, REC-50, RC11): a signature can name a pack record addendum (subject kind `pack_record_addendum`, one per addendum, no slot, signed by the addendum's author); no new table, record type `record_signature` unchanged. Event name is the backend builder's (spec 6: `records.packaddendum.signed`).
- `app.checklist_template_step.notify_on_skip` and `app.work_order_step.notify_on_skip` (M272, FDA-07, FDA-11, RC1, RC3): a skip of the step notifies its notify roles once; default false; the work order copy is part of the immutable snapshot (`tg_immutable_keys` re-created with the full M128 list plus `notify_on_skip`); no new table, record types unchanged. Event name is the backend builder's (spec 6: `workorders.checklist.skip_noticed`).
- `app.part_flag_check.notice_type_code` and `.pack_item_code` (M273, FDA-10): the notification type of a stored warning and the pack `part_checks` item a check was provisioned from (`ux_part_flag_check_pack_item` per organization, pack and item); no new table; triggers, grants and RLS unchanged. Event names are the backend builder's (spec 6: `inventory.partcheck.noticed`, `inventory.partcheck.provisioned`).
- `app.calibration_record` extension (M275, FDA-25, FDA-26, FDA-28, PD26): `record_kind`, `occurred_at`, `late_entry`/`late_reason`, `procedure_document_revision_id`/`procedure_text`, `standard_asset_id`/`standard_cert_expiry`, `environment_text`, `adjustment_made`, `correction_reason`, `source_work_order_id`, `pm_cycle_id` (once from null, `ux_calibration_record_pm_cycle`), `profile_code`/`profile_version`; the M065 standard, certificate, next due and `corrects_record_id` columns are reused (SA32); the seal keeps `pm_cycle_id`, `tg_immutable_keys` gains four columns; no new table, record type `calibration_record` unchanged (regulated, never purged). Event names are the backend builder's (spec 6: `inventory.calibration.out_of_service_set`; extended `inventory.calibration.recorded`, `.approved`).
- `app.calibration_point` tolerance mode and runs (M276, FDA-26, FDA-27): `tolerance_mode`, `tolerance_input`, `span_value`, `found_limit`/`left_limit` (numeric(24,12)), `found_run_id`/`left_run_id` (to `app.calc_run`); M065 flag checks restated for null-mode rows; no new table, sealed with its record as before.
- `app.asset_status_event.reason_key` and source `calibration` (M277, FDA-28): the machine reason of an out-of-service episode (`out_of_calibration`, R7 `at_vendor`); the live source list restated plus `calibration`; no new table, append-only as before. Event names unchanged (`assets.outofservice.set_by_check` with source `calibration`).
- `app.pm_schedule.completes_calibration_kind` (M278, FDA-25, R6-RC3): `calibration` or `accuracy_check`, null completes as today; no new table. Event name reused (`scheduling.pmcycle.completed_by_record`, record type `calibration_record`).
- `app.pack_record_link` link kinds `calibration_record` and `work_order_step` (M279, FDA-39, FDA-41, R7-RC11): the live M219 list restated plus two (relaxing); no new table, no new column; triggers, grants and RLS unchanged. Record type of the link unchanged (it follows its pack record).
- `app.review_task_template.subject_kinds` and `app.review_task.subject_kind` gain `calibration_record` (M280, FDA-36, PD27): the M086 lists restated plus one (relaxing); no new table; triggers, grants and RLS unchanged.
- `app.review_task_template.complete_by_record` and `app.calibration_record.certificate_date` / `.certificate_expiry` (M281, FDA-32, FDA-36, R7-RC13, R7-RC15, SA32): a template whose tasks complete from the signed review record (default false); the external vendor certificate date and expiry (nullable, expiry not before date, sealed at approval by the unchanged seal trigger); no new table, record type `calibration_record` unchanged.
- `platform.import_template.target_kind` gains `food_outside_records` (M283, FDA-53, PD29): the live M255 list restated plus one (relaxing); platform reference data (no org_id, no RLS by design, M002); no new table, no new column; grants unchanged. The imported rows are pack records of the non-regulated types `fda_outside_record` and `fda_imported_record` (their record types and retention come from Food pack content), keyed by `app.pack_record.source_ref` (M236). Event names are the backend builder's (spec 6: `food.import.row_refused`).

## Run 16: tables registered by a retention record type (listed here for the per-round scans)

- `app.costing_cutover`: record type `costing_cutover` (module inventory, not regulated, purge false, follows nothing), append-only, one row per change of the organization's inventory costing method written in the second administrator's approval transaction; the latest row (effective_at DESC, id DESC) names the method in force, none = average; `effective_at` on the DB clock; one cut-over per approved draft (M285, INV-14, RE1, RE2). Event names are the backend builder's (spec 6).
- `app.part_cost_layer`: record type `part_cost_layer` (module inventory, follows `part` through `part_id`, purge false), FIFO cost layers per part; only `remaining_qty` and `state` change (WW001), a retired layer never changes, never deleted (M286, INV-14a, RE2-RE4). Not separately audited (rc_R1 RC3): the ledger event of the post that wrote it carries `costingMethod` and `layersConsumed`.
- `app.part_cost_layer_consumption`: record type `part_cost_layer_consumption` (module inventory, follows `part` through `part_id`, purge false), append-only split of a ledger row over layers; a null layer is an uncovered shortfall (M287, INV-14a, RE3). Not separately audited (rc_R1 RC3).
- `app.part_cost` columns `fifo_cutover_id`, `next_layer_seq`, `uncovered_qty`, `last_layer_unit_cost_usd` and `app.stock_transaction.costing_method` (M284, INV-14, RE4, F1801): no new table; record types `part_cost` and `stock_transaction` unchanged; the ledger stays append-only.
- `app.part_valuation` (M288, INV-14c): a view (security_invoker), not a table; nothing to register.
- `app.vendor_invoice`: record type `vendor_invoice` (module purchasing, follows `purchase_order` through `purchase_order_id`, purge false; rc_R2 RS3), a vendor invoice recorded against a purchase order, information only (no matching, payment, posting, stock or cost change; RE5, RE6); never edited: only the void (recorded -> voided, once, final) and the document (`file_object_id` null -> value, once) are written (WW001 `ck_vendor_invoice_voided_final`, `ck_vendor_invoice_file_once`, `ck_vendor_invoice_frozen`); `vendor_id` equals the purchase order's vendor at insert (WW001 `ck_vendor_invoice_vendor`, F1811); number unique per vendor among recorded invoices (`uq_vendor_invoice_number`, a voided number is free again); `created_at` and `voided_at` on the DB clock; never deleted (M289, INV-25, INV-25a, INV-25c). Audited by the purchasing events `purchasing.invoice.recorded`, `.document_attached`, `.voided` (event names are the backend builder's, spec 6).
- `app.vendor_invoice_line`: record type `vendor_invoice_line` (module purchasing, follows `vendor_invoice` through `vendor_invoice_id`, purge false), immutable lines of an invoice (kind goods, freight, tax or other); a purchase order line must belong to the invoice's purchase order (WW001 `ck_vendor_invoice_line_order_line`, F1811); never added to a voided invoice (WW001 `ck_vendor_invoice_line_invoice_voided`) (M290, INV-25). Not separately audited: the `purchasing.invoice.recorded` event carries the line count.
- `app.file_object` (INV-25a): unchanged; `attached_to_type` has no value CHECK (M003, SA-R16-4), so the invoice document needs no migration (the spec's M292 is void).
- `app.intake_link_qr_once` (M294, Run 18 R1, FX18-2; F1955/F1974): exemption row above (operational scratch); tenant-owned, FORCE RLS, never deleted (the sealed value is cleared), excluded from the tenant export (a credential). The QR take is audited by the existing `requests.intakelink.qr_printed` event.
- `app.sync_quarantine_rate` (M295, Run 18 Gate 4 review fix O3; F2024, RS identity): exemption row above (operational scratch); tenant-owned, FORCE RLS, never deleted (one row per device, updated in place under a per-device advisory lock); exported with the tenant's data like other operational rows. A refused intake is the existing 429 rate_limited answer (not audited, as before).
