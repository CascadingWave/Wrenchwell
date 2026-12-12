# Wrenchwell API changelog (/api/v1)

Policy: [versioning.md](versioning.md). Entries are additive unless marked `integrity`, `deprecation` or `new enumeration value`.

## Run 18 R2 (file and backup storage providers, E1b)

- `GET /api/v1/about` adds `storageProvider` (`Local`, `AzureBlob` or `S3`): the active file and backup storage provider. Additive;
  no account, container, bucket, endpoint or key is ever returned. No route added or changed.

## Run 15 Gate 4 (review fixes)

- behaviour fix (CR1-4): `POST /assets/{id}/pack-flags/{code}/clear` and the bulk clear check that the flag is set (409 unchanged) before the reason note.
- behaviour change (CR1-6, F1722): the bulk flag clear's per-item outcome for a clear is `cleared` (was `set`); `counts.set` still counts every change.
- behaviour fix (CR1-5, CR2-4): rejecting a credential request that is past its expiry answers 409 `request_expired` and records the request as expired.
- behaviour fix (CR1-2, CR2-3): the mobile offline-mark list, mark/unmark and the sync manifest apply the restricted-document rule (REC-46); a person may still retire their own mark.
- behaviour fix (OR37-2): `POST` calibration send-out on an instrument whose open out-of-service episode is not at a vendor answers 409 `instrument_not_at_vendor`; on one already at a vendor the answer gives that episode's own vendor and expected date (started false).
- validation (OR37-3): send-out `expectedBack` must be from today at the site to two years ahead (422 on `expectedBack`).
- behaviour fix (OR37-6): `GET /pack-records/by-source` filters to the caller's visible sites and hidden record types before its 200 cap.
- behaviour fix (OR37-7): `tolerance_compare` input overflow answers a field error (422), not 500.
- behaviour fix (OR37-8): a signing attempt whose throttle has cleared under the lock continues (no refusal row, not counted).

## Run 15 K (carried items FX15-6, FX15-25)

- additive: `POST /calculations/recompute-requests/{id}/requeue` (calculations.administer, X-Client-Operation-Id; no body): a failed recompute request goes back to pending (attempts 0, last error cleared) and the recompute job takes it on its next pass; 200 the request view {id, triggerRunId, seriesKey, state pending, attempts 0, createdAt, doneAt, sourceKind, sourceId}; 409 `not_failed` for a request that is not failed; an unknown, foreign or out-of-view id the one 404; a non-person caller (API key, rule, job, AI) or a person through an import, sync, rule or AI source 403 `regulated_action_person_only` with one required `calculations.recompute.action_refused` row; audit `calculations.recompute.requeued`. Route only (no screen).
- behaviour fix (FX15-6): `POST /assets/{id}/status` into out of service: a database error in the advisory shutdown-prompt read no longer fails the call; the status change stands and the answer carries no prompts.

## Run 15 R8 (Pack D Food: record quality, identity, retention, instrument packet, outside records, reports, floor, automation limits, pack-off, FDA-46 to FDA-57)

- additive: `GET /food/floor?siteId=` (route: assets.view; the service needs food.view AT the site and the Food pack on there, else the unknown-site 404 for an unknown, foreign, out-of-scope or pack-off site): {siteId, asOf, items[{kind calibration_draft|review_task|work_order, title, id, assetId?, assetTag?, dueAt?, state (words), overdue, link}]}, overdue first then by due; reads only.
- additive: `GET /pack-records/{id}/print` carries `facilityName`, `facilityAddress`, `occurredAtSite`, `recordedAtSite` (site-local "yyyy-MM-dd HH:mm (zone)"), `performerNamePrinted` (the first signature's stored printed name, else the creator) and `performerInitials` (derived at render, never stored; only while the layout's `initials_setting`, food.show_initials, is on at the site) for records whose layout sets `print_identity`; null otherwise (other packs unchanged).
- additive: `GET /inventory/calibration/export.csv?siteId=` appends `facility_name`, `facility_address`, `occurred_at_site`, `recorded_at_site`, `performer` AFTER the eleven existing columns, only where the Food pack is on at the filtered site (other exports unchanged).
- behaviour change (Food sites only, RC6): `POST /inventory/calibration`, `PUT /inventory/calibration/{id}` and `PUT /assets/{id}/measuring-instrument` refuse a non-person caller (API key, rule, job, AI) or a person through an import, sync, rule or AI source with 403 `regulated_action_person_only` (record, edit) or 403 `protected_attribute_person_only` (the flag), one required `food.action.refused` row per attempt; sites where Food is off keep today's behaviour.
- new enumeration value: packet kind `instrument` (`POST /exports` {kind record_packet, entityType instrument, entityId asset}): a measuring instrument whose class declares `instrument_file`; sections instrument, calibrations, points, certificates, readings_by_instrument, impact_lists, corrective_actions, review_tasks, retention, audit_trail; records.export at the site and reports.export (403), unknown, foreign or out-of-view instrument the one 404; `reporting.packet.created` kind instrument. Site file sections `food_calibration`, `food_sanitation`, `food_corrective_actions`, `food_lubricants`, `food_reviews` appended to the closed list.
- new enumeration value: import kind `food_outside_records` (columns external_key, site_code, record_kind outside|imported, location, owner, reference, source_system, original_record_date, description; pack_records.create): creates `fda_outside_record` or `fda_imported_record` (non-regulated, source_ref batch:<batch>:<row>); a row naming a regulated type or another kind is a row error `regulated_type_not_importable` (one `food.import.row_refused` row per committed batch); a re-imported key is unchanged.
- new enumeration value: pack switch block kind `open_review_task` (an open review task of the pack's templates) in the 409 `pack_switch_blocked` items.
- behaviour fix (F1713, food content 1.0.6): `open_review_task` counts only the open tasks of review templates whose pack content marks `blocks_switch_off` true (the three Food review templates do; Healthcare, Fleet, Refrigerant and Safety review tasks never block their pack's switch-off, as before R8); the refusal sentence names "open review task(s)".
- additive: `GET /reports/compliance` items and report runs carry `definitionVersion` (the pack definition's `definition_version`); `cmp_calibration` rows gain `latestResult` (pass, fail, adjusted) and the `result` filter; Food report codes `food.sanitation_vs_due`, `food.corrective_actions`, `food.review_tasks` (sources pack_food_*).
- additive: retention relation `calibration_record.asset`; a slot's linked anchors are alternatives (the earliest event that happened anchors the slot); layout keys `print_identity`, `initials_setting`, `create_by_import` (a person's import may create a record of a NOT regulated type that opts in); class pack_config key `instrument_file`.
- integrity: food content 1.0.5: occurrence blocks bound to the protected setting `food.late_margin_minutes` (60, data) with future tolerance 5 minutes and reason field `late_reason` on every Food work-record layout (layout version 2; 422 `occurrence_late_reason_required` with `lateMarginMinutes`, 422 `occurrence_future_time`); `signature_level` simple and `blocks_switch_off` on the four regulated types; settings `food.show_initials`, `food.floor_tap_target`, `food.import_max_rows`, `food.report_age_bands`; attribute `use_discontinued_on` (protected date); retention_policies slot 1 (2 years from created, floor 2 years, labelled unverified) on the Food types and on `calibration_record` for the Food monitoring instrument class, slot 2 (retired, disposed or use_discontinued_on, through calibration_record.asset); the clock `food.review_calibration` regulated; record types `fda_outside_record` and `fda_imported_record`; three report definitions and `definition_version` on every Food definition; the site_file block and the instrument packet's required item; `ai_draft` false on every Food layout, review template and checklist template.

## Run 15 R7 (Pack D Food: scan status, instrument use, control equipment, review tasks, corrective actions, FDA-31 to FDA-36, FDA-39 to FDA-42)

- additive: `GET /scan/resolve` answers `calibrationStatus` (current|due_soon|overdue|never for a measuring instrument where a pack carrying a calibration profile is on at its site; null otherwise) and `releasePending` (bool where a pack shipping a release-gated checklist is on at the site; null otherwise) beside `packFlags`.
- additive: `POST /inventory/calibration/instruments/{assetId}/send-out` (inventory.edit at the site, X-Client-Operation-Id; {vendor 2 to 200, expectedBack?, note? up to 500}; 200 {assetId, status out_of_service, reasonKey at_vendor, vendor, expectedBack, statusEventId, started}); idempotent (an instrument already out of service: 200, started false, nothing new); 422 `not_an_instrument`; a non-person 403 `regulated_action_person_only` (one required row); another organization's or an invisible asset: the unknown-id 404. The out-of-service reason reads "At vendor: <vendor>".
- additive: `POST /inventory/calibration` and `PUT /inventory/calibration/{id}` take `certificateDate` and `certificateExpiry` (yyyy-MM-dd; 422 `certificate_dates_invalid` when the expiry is before the date); the view carries both. At a profile site the approval of a vendor record (provider set) needs the certificate file (422 `certificate_required`) and both dates (422 `certificate_dates_required`).
- behaviour change: the return to service of an instrument sent to a vendor (reason key at_vendor) answers 409 `return_requires_calibration` until an approved vendor record with its certificate file, approved after the send-out, passed or adjusted.
- additive: `GET /assets?attr=<code>:<value>[,<code>:<value>]` (at most 2; the value in force today; text ignoring case, choice exact; an unknown code, an empty value or more than 2 filters 422); list items carry `attributes` {code: value} when filtered.
- additive: `GET /work-orders/{id}/steps` step views carry `offers[{recordTypeCode, label, draftFromUrl}]` for a failed or skipped step whose pack step lists `on_fail_record_types` (empty otherwise); nothing is created until a person confirms.
- additive: `POST /pack-records/draft-from` (pack_records.create, X-Client-Operation-Id; {sourceKind step|calibration|pack_record, sourceId, recordTypeCode, clientRecordKey?}; 201 a new draft, 200 the draft already made for the source and type: {id, recordTypeCode, status, siteId, sourceRef draft:<kind>:<id>:<type>, sourceKind, sourceId, created}); 422 `draft_not_offered`; a non-person 403 (one `food.action.draft_refused` row); another organization's or an invisible source: the unknown-id 404. `GET /pack-records/by-source?kind=&id=` (pack_records.view) answers {items[{id, recordTypeCode, recordTypeName, title, status, siteId, linkKind, role, createdAt}]}.
- additive: `POST /pack-records/{id}/reclassify` (pack_records.view on the route; food.reclassify at the record's site in the service, 403 otherwise; X-Client-Operation-Id; {toRecordType, reason 10 to 1000, clientOperationKey}; 200 {id of the target, ..., sourceRef reclassify:<id>}); 422 `reclassify_not_allowed` (only fda_correction to fda_corrective_action and back); 409 `record_sealed_regulated` on a reclassified record; a non-person 403 with one `food.action.reclassify_refused` row.
- additive: `POST /food/review-tasks/{taskId}/record` (pack_records.create and the review role at the task's site, else the unknown-id 404; X-Client-Operation-Id; 201 the `fda_record_review` draft, 200 the record already made for the task); its slot 1 signature completes the task (outcome reviewed or finding recorded).
- behaviour change: `POST /reviews/tasks/{id}/complete` on a template with `complete_by_record` answers 409 `review_completed_by_record` ("This review is completed by its signed review record, not by hand.").
- additive: `POST /pack-records/{id}/signatures` answers `warnings[]` when a warn-only layout's signer lacked a required qualification (the signature went on; the override row records it).
- behaviour change: a locking signature needs the fields its locked status requires (422 `required_fields_missing`); a status move to a locking layout's locked status names those fields first (422 `required_fields_missing`, else the 422 `status_invalid` as before); the 409 `record_sealed_regulated` answers (status move, reopen, and the edit of a closed record of a layout with `sealed_edit_answer`) carry `addendumPath`.
- additive: pack record link kinds `calibration_record` and `work_order_step` (target in the organization and at the record's site); review subject kind `calibration_record`; clock and PM event code `calibration_approved`; review template key `complete_by_record`; checklist step key `on_fail_record_types` (1 to 3 record types of the file); layout keys `sealed_edit_answer`, `qualification_warning_only`, `draft_offers`.
- additive: permission area `food` granted to the Administrator baseline (view, create, reclassify; F1698) and view to the Auditor; existing organizations get it through the baseline upgrade.
- integrity: food content 1.0.4 (1.0.3 was loaded into the test database with an earlier hash during the round, F1656 precedent): record types and layouts `fda_corrective_action`, `fda_correction`, `fda_record_review` (regulated, lock on signing, addenda only once closed, ai_draft false), their signature meanings and slot rules (the corrective action's verification excludes the earlier signer), review templates `food.review_corrective_action`, `food.review_correction`, `food.review_calibration` (complete by record), clocks `food.review_7wd` (7 working days) and `food.review_calibration` (placeholder 30 days), both labelled unverified, the qualification requirement (warn), the flag `food.supports_preventive_control`, the attribute `control_type`, the notices `food_instrument_overdue_used` and `food_control_equipment_failure`, and `on_fail_record_types` on the hygiene review's first step; the role template `food_record_reviewer` also grants reviews.view and reviews.approve (the queue, claim and extension routes).

## Run 15 R6 (Pack D Food: release, sanitation, instruments and calibration, FDA-13 to FDA-18, FDA-21, FDA-24 to FDA-28)

- additive: `GET /inventory/calibration/profile?assetId=` (inventory.view at the instrument's site; another organization's or an invisible asset: the unknown-id 404): {applies, profileCode, version, kinds[], requiredFields{kind: [occurred_at|procedure|reference_standard|adjustment_choice|as_left|environment]}, environmentRequired, toleranceModes[], roundingSet{code, status, effectiveFrom, compareRounding, roundingScale}, returnRequiresPass}; applies false where no switched-on pack carries a calibration profile.
- additive: `POST /inventory/calibration` and `PUT /inventory/calibration/{id}` take `extension` {recordKind calibration|accuracy_check, occurredAt, lateReason, procedureDocumentRevisionId, procedureText, standardAssetId, standardCertExpiry, environmentText, adjustmentMade, correctionReason, sourceWorkOrderId} and per point `toleranceMode` (absolute|percent_of_reading|percent_of_span), `toleranceValue` (TEXT, at most 6 decimals; a percentage at most 100 and 4 decimals) and `span`; at a profile site the comparison is run by the calculation `tolerance_compare` v1 (exact compare; the stored flags are the runs') and the refusals are 422 `tolerance_mode_required` (also for the legacy plus and minus fields there), `tolerance_input_invalid`, `late_reason_required` (judged against the server clock at save), `occurred_at_in_future`, `performed_on_mismatch`, `correction_reason_required`, `adjustment_mismatch`, `standard_not_an_instrument`, `record_kind_not_in_profile`, `pm_cycle_not_for_instrument`, `calc_no_parameter_set` (the tolerance rule not yet approved). The view (`GET /inventory/calibration/{id}`) gains `extension` {...,lateEntry, standardAssetTag, pmCycleId, profileCode, profileVersion}, `correctedByRecordIds[]`, `pmCycleId`, and per point `toleranceMode`, `toleranceInput`, `span`, `foundLimit`, `leftLimit`, `foundRunId`, `leftRunId`, `foundFormulaText`, `leftFormulaText`; the list rows gain `recordKind`.
- additive: `POST /inventory/calibration/{id}/approve` answers `outOfTolerance` and `statusEventId` (and `pmCycleId`); at a profile site it refuses 422 naming the first missing field (`occurred_at_required`, `procedure_required`, `standard_required`, `adjustment_choice_required`, `as_left_required`, `environment_required`; the list in `missing`). An out-of-tolerance approval sets the instrument out of service (source `calibration`, reason key `out_of_calibration`) and raises the profile's notice in the same transaction; a non-person approval of one is refused by the out-of-service step and nothing is sealed.
- additive (Developer F1690): `PUT /work-orders/{id}/steps/{stepId}` (`RecordStepRequest`) takes an optional `unit` (1 to 20 characters, trimmed; 422 `unit` field error when longer). On a number step with no unit (an empty_allowed starter shell such as the food sanitation record, F1687) the unit given with the reading is stored on that work order step; a `done` reading with neither is 422 `number_unit_required` ("Enter the unit for this reading; the checklist step has none."), never the generic 409. On a step that has a unit, an equal unit is accepted and a different one is 422 `number_unit_mismatch`; other step types ignore it.
- integrity (FDA-28-AC5, F1620): `POST /inventory/calibration/{id}/approve` is a person-only action (regulated subject `calibration_record`): an API key, rule, import, sync, AI or system caller is refused 403 `regulated_action_person_only` before anything is read or changed, with exactly one required `records.regulatedaction.refused` row (actor kind, source, action approve; a row that cannot be written is a 500), instead of the generic 409 from the approver foreign key.
- additive: `PmScheduleInput.completesCalibrationKind` (calibration|accuracy_check|null) on `POST /scheduling/pm` and `PUT /scheduling/pm/{id}` (absent keeps the stored value; protected on a regulated PM: 409 `pm_proposal_required`); the PM view carries it; 422 `completes_record_requires_instrument` (with `count`) when a target asset is not a measuring instrument.
- additive: `GET /food/settings?siteId=`, `PUT /food/settings/{key}` {siteId, value, reason, effectiveFrom}, `POST /food/settings/{id}/approve` and `/withdraw` (configuration.edit at the site; X-Client-Operation-Id; a second administrator approves) for `food.release_verification_required` and `food.calibration_environment_required` (booleans, default false).
- additive: reports `food.skipped_release_steps` (row source `pack_food_release_skips`, work_orders.view), `food.facility_repairs` (`pack_food_facility_repairs`, work_orders.view), `food.instruments_no_schedule` (`pack_food_instruments_no_schedule`, inventory.view).
- behaviour change: a return to service of a measuring instrument whose calibration profile says a return needs a pass answers 409 `return_requires_calibration` (one `assets.returntoservice.refused` row, no override) on every return path (the status route, reactivate, the downtime back up, the work order's return to service and the verify-and-close returns) while its latest approved record failed, or its out-of-calibration episode has no later passing or adjusted approval; a flag whose content names `class_config_fallback.return_confirmation_template` adds that checklist's steps to a work order return's confirmations; a flag naming `release_verification` with its setting true asks the closeout for a second person.
- integrity: food content 1.0.2 (the clean-and-release and sanitation shells, the food_sanitation and food_facility_repair types, the food-safety relevance field, the instrument class and attributes, the calibration profile, the tolerance parameter set and its 13 draft test vectors); the manifest key `calibration_profile` is declared; a pick_list step may ship an empty choice list; the calculation `tolerance_compare` v1 is registered; `custom_fields` is applied by a content adopt (additions only); a closeout of an order carrying a release_gate checklist completed without a second person sends the notice type the flag names (food: `food_release_self_certified`), audited `workorders.closeout.release_self_certified_noticed` (RC4).
- integrity (R6 regression P1, F1693, caused by F1620): a signing refused AFTER its own audit rows were written (the final signature's PM completion: 422 `pm_performed_date_in_future`) answers its own refusal again (it was a 500 after about 30 seconds: the required `records.signature.refused` row waited on the audit chain head the signature's rows held). The signing's writes are rolled back to a savepoint taken when they start, then the refusal row is written once in its own unit; a row that cannot be written is still the 500 of F1620. Applies to `POST /pack-records/{id}/signatures` (slot), `POST /pack-records/{id}/sign` and the DVIR intake's slot signature (its report writes are rolled back with it).
- integrity (Developer ruling F1695, pre-existing): an acknowledged qualification warning (`qualificationAckReason`) is recorded (`identity.qualification.signing_warning_overridden` and its supervisor notice) only after the signature lands, in its transaction, on the slot route, the signed pack addendum, the permit slot and the work order step signature. A wrong password after an override now answers the ordinary 422 `signature_credential_invalid` at once with its failed attempt recorded once (it was a 500 after about 30 seconds with the attempt unrecorded: the override row held the audit chain head), and a refused signing leaves no override row or notice.
- integrity (R6 regression P2, F1694, pre-existing): `GET` of a record's retention slots chooses each stamped slot's end among the policies of the record's class only (the same class filter as the stamping pass): a class-filtered policy of another class (an HVAC `refrigerant_appliance` policy) no longer changes a vehicle work order's displayed slot end.

## Run 15 R5 (Pack D Food: setup, flags, parts and lubricants, FDA-01 to FDA-11)

- additive: `POST /food/broken-parts` (pack_records.create, X-Client-Operation-Id; {siteId, assetId, part 3 to 200, kind broken|missing, workOrderId?, note? up to 500, occurredAt?, clientRecordKey?}; 201 a new record, 200 the record already made for the key: {id, recordTypeCode food_broken_part, siteId, assetId, assetTag, part, kind, status, workOrderId, note, occurredAt, sourceRef, createdAt, createdBy, offers[{kind corrective_action_draft, requiresConfirm true, available}]}); refusals 403 `regulated_action_person_only` (non-person), 422 `food_flag_required` (no food-contact or food-area flag), the pack off at the site or another organization's or invisible asset: the unknown-id 404. `GET /food/broken-parts?siteId=` ({items}) and `GET /food/broken-parts/{id}` (pack_records.view). The record is a pack record (GET /pack-records/{id}).
- additive: `POST /parts/{id}/food-grade` (inventory.edit at a site, X-Client-Operation-Id; {value true|false|null, reason 3 to 500, rowVersion}; 200 the part); a non-person 403 `protected_attribute_person_only`, a stale rowVersion 409.
- additive: `POST /assets/{id}/flags/{code}/clear` takes an optional body {note}; `GET /scan/resolve` and the work order asset lines (`GET /work-orders/{id}` assets[]) carry `packFlags[{code, label}]` (live flags, read-only); `GET /packs/notices` items carry `contentVersion`; the adopt preview items carry `changedDetail[{code, oldValue, newValue, oldCitation, newCitation, oldEffectiveFrom, newEffectiveFrom}]` and the preview and the adopt answer carry `kept[]` (checklist_templates and flag_definitions: additions applied, a changed existing item kept as it is).
- additive: reports `food.unclassified_assets`, `food.part_warnings`, `food.part_approvals` (row sources `pack_food_unclassified` assets.view, `pack_food_part_warnings` and `pack_food_part_approvals` inventory.view); the permission area `food` (view, create, reclassify).
- behaviour change: `PUT /parts/{id}` with a CHANGED `foodGrade` answers 422 `food_grade_protected` (the same value or an omitted key is no change); a flag whose content says reason_required (the three Food values) needs a note of 3 to 500 characters on set and clear (422 `flag_reason_required`); a pack signature step whose pack item says skippable true can be skipped with a reason through the step route; a skipped step whose pack item names a notice type raises it once; a part warning of a check naming a notice type raises it once; the not-recorded part check wording names the asset for an asset target.
- integrity: food content 1.0.0 (`food/food.pack.json`); the loader refuses a Part 117 section number outside a property named citation; `part_checks` is a declared, cited manifest key.
## Run 15 R4 (Pack D regulated electronic records: training, written policy, guards and reports, REC-47 to REC-53, REC-57)
- Run 15 R4 (F1670): permit slot signing (POST on the permit slot signing route) also answers 409 `policy_ack_required` with `documents[]` when regulated_records is on at the permit's site and the policy block setting is on.

- additive: `POST /regulated-records/policy-acknowledgments` (a signed-in person, for themself; X-Client-Operation-Id; {documentId, revisionNo, fileSha256, confirm}; 201 {id, userId, documentId, revisionNo, acknowledgedAt, fileSha256, sessionId, documentTitle, signerNamePrinted}); refusals 409 `already_acknowledged` {id, acknowledgedAt of the first row}, 409 `policy_ack_revision_not_current` {currentRevisionNo}, 422 `policy_ack_confirm_required`, 422 `policy_ack_file_changed`, 403 `policy_ack_shared_device`, 403 `regulated_action_person_only`; another organization's document or the pack off is the unknown-id 404. `GET /regulated-records/policy-acknowledgments/pending` ({items[{documentId, title, revisionNo, effectiveOn, blocking, state in_force|upcoming, readLine, fileSha256}]}); `GET /regulated-records/policy-acknowledgments?userId=&documentId=` ({items}; audit.view at every site reads any person's rows, anyone else their own).
- additive: `POST /users/{id}/role-assignments` answers {id, warnings[{code ers_training_missing|ers_training_expired|ers_training_suspended|ers_training_revoked, typeName, expiresOn}]} (advisory; the grant is stored).
- additive: `POST /pack-records/{id}/addenda` takes `password`, `secondFactorCode` (aliases `credential`, `secondFactor`) and `qualificationAckReason`; the answer carries `signatureId` (null for an unsigned addendum); a layout with `addendum_signature` {required, meaning} answers 422 `addendum_signature_required` without the ceremony. Record signature views carry `subjectKind` and `packRecordAddendumId`; `GET /pack-records/{id}/signatures` lists the signatures of the record's signed addenda; `GET /pack-records/{id}` and `/print` carry `outsideSignatures[{linkId, documentId, documentTitle, label, linkedAt}]` (links with role `outside_signature_scan`; never a signature).
- additive: `GET /regulated-records/settings` carries `notices[]` (every notice in force, including `regulated_records.system_definitions`) and the six protected keys `regulated_records.policy_ack_block`, `.policy_ack_document_kinds`, `.signing_statement_text`, `.allow_external_signers_part11`, `.esystem_classification` (not_decided|closed|open), `.esystem_classification_note` on the settings routes; `GET /pack-records/{id}/signature-policy` `statement` is the customer's own approved text (code `customer`) ahead of the content item.
- additive: reports `regulated_records.awaiting_signature`, `.signers`, `.failed_signings`, `.credential_events`, `.access_reviews`, `.verification_runs`, `.inspection_copies` (row sources `pack_awaiting_signature`, `pack_signers`, `pack_failed_signings`, `pack_credential_events`, `pack_access_reviews`, `pack_verification_runs`, `pack_inspection_copies`; pack_records.view for the awaiting report, audit.view for the others) and tiles `regulated_records.training_gap`, `.policy_ack_gap`, `.last_verification_mismatches`.
- behaviour change: with the regulated records pack on, a Part 11 style signature (slot, record-level, signed addendum, work order closeout) answers 409 `policy_ack_required` {documents[{documentId, title, revisionNo}]} until the person acknowledged the revision in force of each policy document (policy_ack_block, default on); a sign-only account is refused 403 `external_signer_part11_refused` at a part11 signing and 422 at slot assignment and account creation (allow_external_signers_part11, default off); a person's edit of a locked record (409 `record_locked`) and a non-person's signature level change or approval (403 `pack_record_actor_not_allowed`) now write one `records.regulatedaction.refused` row each.
- integrity: signature content schema `addendum_v1` (subject `pack_record_addendum`, M271) verifies in the single and bulk verify; regulated_records content 1.0.4 (the final R4 version: `qualification_requirements`, `dashboard_tiles`, the meaning `import_review`, the controlled document type `esign_policy`, the notice `regulated_records.system_definitions`; the scope notice statement `not_compliance_claim` reworded, notice version 1).

## Run 15 R3 (Pack D regulated electronic records: credentials, copies, retention and validation, REC-31 to REC-41, REC-43 to REC-46)

- additive: `POST /credential-requests` kinds `factor_deauthorize` (body `targetFactorId`, an active factor of the target; another person's factor 422 `credential_factor_not_of_target`), `recovery_codes_void` and `signing_unlock` (the target's open signing lock is resolved server-side; none: 409 `signing_lock_not_open`); every applied request notifies the person (`credential.recalled`). A non-person caller is refused 403 `regulated_action_person_only` with its refusal row.
- additive: `GET /signing-locks?open=` ({items}) and `GET /signing-locks/{id}` (users.administer; {id, userId, userName, lockedAt, failures, windowMinutes, recordType, recordId, siteId, clearedAt, clearedBy, clearedByRequestId, recordLabel}); `GET /account/signing-status` ({disabled, since, lockId}).
- additive: `GET /account/credential-check` ({id, dueOn, result, ...}; id null when none), `POST /account/credential-check` ({checkId?, code}; 404 for another person's check, 409 `credential_check_not_open`, 429 `credential_check_throttled`); `GET /credential-checks?result=` ({items}) and `GET /credential-checks/{id}` (users.administer).
- additive: `GET /access-reviews/due` ({dueOn, state not_set|upcoming|due|overdue, lastClosedAt, openReviewId}) and `POST /access-reviews` ({} ; X-Client-Operation-Id; 200 {id, dueOn, created, holdersCount}; 409 `access_review_not_set`, 422 `review_too_large`); the record is a pack record of type `access_review` read through the existing pack record routes.
- additive: packet kind `inspection_set` on `POST /exports` (`entityType: inspection_set`, `filter` {recordTypeCodes[], from, to, signerUserId?, meaning?, status?, siteId?}); `POST /packets/{id}/verify` (records.export; {passed, filesChecked, mismatches[]}; 410 `packet_expired`); `GET /audit/events?relatedToRecordId=`; report `regulated_records.signatures_by_signer` (row source `pack_signatures`); `GET /users/{id}` carries `factors[{id, label, kind}]`; `GET /exports/{id}` of an inspection set carries `counts`, `partial`, `excludedReasons`.
- behaviour change: an open signing lock (after `signature.failure_disable_count` failed attempts, rule data, 0 = off) refuses every signature of the person 403 `signature_disabled_pending_reset`; a password that aged during a live session refuses signing 403 `signature_credential_reset_pending` while the regulated records pack is on; a throttled signing attempt (429 `signature_throttled`) now writes a refusal row; removing an own factor ends the person's other sessions; with the pack on, restricted register document types answer the unknown-id 404 to callers without the named roles and every register document download writes `assets.documentrevision.downloaded` before the bytes.
- integrity: the single-record export manifest is schema_version 1.1 with `verify.json`, `signatures.csv`, `counts`, `partial` and `excluded_reasons`; release 0.2.0 (build run15); regulated_records content 1.0.2.

## Run 15 R2 (Pack D regulated electronic records: ceremony, identity and authority, REC-15 to REC-22, REC-24 to REC-30)

- additive: `POST /credential-requests` (users.administer, X-Client-Operation-Id; {targetUserId, kind password_recall|second_factor_reset, reason 10 to 1000}; 200 {id, targetUserId, targetName, kind, status pending|applied, reason, requestedBy, requestedByName, requestedAt, targetIsSigner, singleAdministrator, decidedBy, decidedByName, decidedAt, decisionReason, appliedAt, expiresAt}); `GET /credential-requests?status=&flagged=` ({items}); `GET /credential-requests/{id}`; `POST /credential-requests/{id}/approve` ({}), `/reject` ({reason}), `/withdraw` ({reason}, the requester only). Refusals: 422 `credential_self_target`, 409 `request_already_pending`, `request_not_pending`, `request_expired`, `second_administrator_required`, 403 `credential_target_cannot_decide`, 422 `credential_request_kind_not_available` (R3 kinds). Another organization's id is the unknown-id 404.
- additive: `PUT /regulated-records/settings/{key}` ({siteId?, value, reason, effectiveFrom}; pack_records.administer), `POST /regulated-records/settings/{id}/approve` and `/withdraw` (the fleet settings pattern: 409 `approver_must_differ`, `setting_not_draft`); keys `regulated_records.signing_device_check` (off|ranges|registered_devices, default off) and `regulated_records.signing_ranges` (list).
- additive: `GET /regulated-records/settings` carries `settings[]` (the fleet settings row shape), `stepUpModes[{recordTypeCode, recordTypeName, mode, effectiveFrom, nextMode, nextEffectiveFrom}]`, `signersWithoutAttestation[{userId, name}]` and `certificationLetter` ({documentId, effectiveDate, holderNote} or null).
- additive: `GET /pack-records/{id}/signature-slots` items carry `callerMaySign` and `requiredTemplates`; `GET /users/{id}` carries `identityAttestation` {methodCode, methodLabel, verifiedOn, verifiedByName, status} (null when none); a sign-in answer `password_expired` caused by a recalled credential carries `reason: "must_change"`; pack layout key `slot_templates` ({"slot_no": [role template codes]}, validated at load).
- behaviour change: Part 11 style signing (records and work orders) answers 403 `signature_second_factor_unavailable` (no authenticator app), `signature_badge_session_not_allowed` (badge session), `signature_credential_reset_pending` (must_change, every level and tenant), `signature_device_not_allowed` (device check, off by default), `signature_identity_unverified` (no attestation while the regulated records pack is on), `template_required` (slot_templates); a delegate refused a sign verb answers 403 `signature_delegate_not_allowed`; a slot signing body naming `signerUserId`, `signer` or `onBehalfOf` answers 422 naming the field; drafting a step-up setting needs the regulated records pack on (409 `pack_not_active`); a role granting `pack_records.sign` (direct or team) to a person without an identity attestation answers 422 `identity_attestation_required` while the pack is on; `POST /users/{id}/mfa-reset` answers 409 `credential_request_required` while the pack is on; sign-in treats `must_change` like an aged password (`password_expired` with a change ticket) for every tenant.
- integrity: every signing refusal row is written through the required refusal audit (an unwritable row answers 500); regulated_records content 1.0.1 (config_lists extends "Controlled document type" with `e_signature_certification`; pack_settings).

## Run 15 R1 (Pack D regulated electronic records: signature foundation, REC-01 to REC-14)

- additive: `GET /regulated-records/settings` (configuration.view; the notice in force with its statements and turnsOn, the pinned content version, the confirmed notices and the switch; the unknown-resource 404 while the regulated_records pack is off for the organization).
- additive: `POST /audit/verify-signatures` (audit.view, X-Client-Operation-Id; {runId, trigger, checked, verified, mismatchCount, counts{result: n}, countsByStore, hashAlgCounts, firstMismatch, mismatches[{store, kind, signatureId, recordId, signerUserId, signedAt, result}], hiddenMismatchCount, hiddenNote}); the ids of a mismatch at a site the caller cannot see are left out ("at sites you cannot see").
- additive: `GET /packs/{id}/switch-blockers` carries `offStatements` (the notice statements of group switch_off in force); notice statement group `switch_off`.
- additive: `GET /pack-records/{id}/signature-policy` carries `signerName`, `recordVersion`, `recordTitle`, `contentSummary` {recordType, recordTypeLabel, status, fieldCount, entryCount}, `statement` (null unless a supplied statement is in force) and `meanings` [{code, label}]; `GET /signature-policy` carries `signerName` and `statement`.
- additive: record signature views carry `meaningLabelSnapshot` and `contentVersionId`; slot signatures `meaningLabel`; the record-level signature view `meaningLabel`; `GET /pack-records/{id}/print` carries `signatures[{slotNo, signerName, meaningLabel, meaning, signedAt, level, recordVersion, versionCurrent}]`; the impairment board row `signedMeaning`; the packet signature section column `meaning_label`.
- additive: `GET|POST /records/record-types/{code}/signature-levels` accept the core signed kinds work_order, work_order_step and inspection_record while the regulated_records pack is on (else the unknown-type 404); the per-type level decides the work-order signing level over the organization rule.
- new enumeration value: verify results `signature_subject_mismatch` and `content_schema_unsupported` (and, in the bulk verify only, `superseded_by_later_version`); signed content of an entry-bearing pack record layout carries `content_schema` "v2" and its entries.
- behaviour change: `POST /pack-records/{id}/sign` takes the code of an active Signature meaning value (422 `signature_meaning_not_allowed`, case-insensitive, the code is stored) unless the layout names its own meanings; slot signing of a retired meaning answers 422 `signature_meaning_retired`; a person acting through a refused source (import, rule, sync, AI, system) is refused 403 `signature_human_only` on the slot, step and closeout signing paths; an edit or entry after a signature at the current version of a record type without a layout answers 409 `record_partially_signed`; verify and as-signed of a record signature are served after the owning pack is switched off; a locked record at the signed version verifies.

## Run 13b R4 (Pack B2 Healthcare: HCF-34, 35, 37 to 42; FX13b-1 to 12)

- additive: `POST /exports` kind record_packet, entityType `site_file`, entityId a site, with `from` and `to` (records.export at the site; 202; 404 for an unseen site; 422 `packet_too_large`); `GET /exports/{id}` carries `sectionsDone` and `sectionsTotal` (M263 progress); the cover sheet gains the status `overdue` and `counts.overdue`.
- additive: `GET /external-accounts/{id}/access-log` ({items[{recordType, recordId, at, kind}]}; users.administer; audited).
- additive: `GET /procedures/{id}?on=yyyy-MM-dd` answers the revision current on that date; a header field may mark the revision's later effective date and a reason required from revision 2 (layout data).
- additive: layout key `close_preconditions` (linked_order_closed_with_closeout, note_present): a failed item answers 422 `close_precondition_failed` naming it; record type `retention.require_source`: a period proposal needs a typed source (422 errors.sourceCitation).
- behaviour change: an external_read account always needs a second factor; a person holding an external account is refused on the single sign-on paths; a pack code on a calculation parameter set draft must be a pack that declares the code (422 errors.packCode); the certification as-at read answers 404 for a site the caller cannot see; the API key cap uses the business date of the request clock.

## Run 13b R3 (Pack B2 Healthcare: HCF-30 to HCF-33, HCF-43, HCF-44, HCF-46 to HCF-51, doors, environment readings and guardrails)

- additive: asset create, edit and detail answers carry `valueCheckFindings` [{code, label, attribute, value, flagCodes, offer}] (derived on read, never stored); class pack_config key `value_checks`.
- additive: `POST /assets/pack-flags/bulk` (X-Client-Operation-Id; person only; {flagCode, set, assetIds?, filter?, reason}; 200 {items[{assetId, outcome set|unchanged|refused|not_found, code?}], counts}).
- additive: checklist step `noteRequiredOnRange` (M261); the step recorder answers 422 `note_required_on_range` (errors.note) for a reading outside its limit without a note; a number step with a limit key may publish without a unit (the limit set names it).
- additive: request categories carry `setsSafetyFlag`, `urgencyFloor` (low, normal, urgent; 422 urgencyFloor otherwise) and `packItemCode` (M262); pack content key `request_categories`.
- additive: pack switch blocker kind `open_regulated_record` (record types marked `blocks_switch_off`); return-readiness `overdueRegulated[].state` (overdue or open); report source `pack_door_exceptions`.
- behaviour change: a non-person publishing a version of a regulated clock template is refused 403 `regulated_action_person_only` before the pack-owned rule; a non-person setting a pack flag on another organization's asset gets the unknown-id 404 first.
- behaviour change (review fixes on R2): the impairment open refuses a future `startAt` (422) and asks the late reason for a back-dated one; `sign-remote` requires `recordVersion` (422 errors.recordVersion); the impairment board, history and dismissal reads filter by site before their bound.

## Run 13b R2 (Pack B2 Healthcare: HCF-19 to HCF-26, HCF-28, HCF-29, fire protection impairments)

- additive: `POST /healthcare/impairments` (X-Client-Operation-Id; person only; 201, a replay 200 with the same record), `GET /healthcare/impairments/{id}`, `/elapsed`, `/board`, `/history` (filters siteId, buildingId, systemAssetId, from, to, overLimit, noResponse), `POST /healthcare/impairments/{id}/responses`, `/restoration`, `/sign-remote` (healthcare.verify_remote; 409 `verifier_available`, 403 `separation_of_duties`), `/fire-watch`, `/fire-watch/entries`, `/fire-watch/addendum`, `/fire-watch/end`, `/fire-watch/renew`, `POST /healthcare/prompts/accept` and `/dismiss`, `GET /healthcare/prompt-dismissals`, `GET|PUT /healthcare/settings`, `POST /healthcare/settings/{id}/approve|withdraw`.
- additive: work order view `prompts[]` on a start and asset detail `prompts[]` on a move to out of service (non-blocking: code, recordType, packCode, assetId, event, text); timed entry `area` (at most 120 characters); pack setting type `list`.
- additive: permission area `healthcare` (view, create, edit, sign, verify_remote, approve, export, administer).
- additive: `POST /healthcare/impairments/{id}/responses` answers 201 (a replay 200); the impairment view carries `earlyWarningSet`, `warningRolesNamed`, `escalationRolesNamed`; `POST .../sign-remote` takes an optional `recordVersion` and signs slot 1 through the slot signing service; the CSV export of the impairment board and history reports also needs `healthcare.export` (403 otherwise); a pack setting of type `list` stores a JSON array (M260).
- behaviour change: the board and history refuse a malformed `from`/`to` or an inverted range (422); a second fire watch start while one runs answers 409 (renew ends it and starts the next); a fire watch entry takes an addendum while the impairment is open (layout `addenda_while_open`).
- behaviour change: publishing a new version of a REGULATED pack-owned clock template answers 409 `pack_owned_template` (the rule changes with pack content only); the generic status route refuses a status a layout names in `module_statuses` (422).

## Run 13b R1 (Pack B2 Healthcare: HCF-06 to HCF-18)

- additive: `GET /reports/{code}/rows` takes `asOf` (yyyy-MM-dd) and passes the other query parameters to a filtered pack row source; new pack row sources pack_code_editions, pack_waivers, pack_emergency_supply, pack_life_safety_unflagged.

## Run 14 R5 (Pack C refrigerant: REF-48 to REF-58, inspections, ALD, plans, EPA data packages)

- additive (core, H24): `GET /assets/{id}/retire-blockers` (`{blockers[{kind clock|pm_cycle, id, label, decided, acceptsDecision, assetId, decisionId}]}`), `GET /pack-record-types/{code}/eligible-signers?siteId` (`{slot, templateCodes, people[{userId, name, since}], text}`).
- additive: `POST /assets/{id}/disposal-decisions` takes `forAction` (`retire` or `dispose`, default dispose), blocker kind `pm_cycle` and decision `kept_open` (retire only); a second retire decision for the same blocker is 409 `decision_exists`. The route now admits an asset viewer and the service decides the class verbs at the asset's site (the class dispose verb as before, plus the class retire verb for a retire decision).
- behaviour change: `POST /assets/{id}/retire` of a class with `retire_guards` or `action_verbs.retire` is person-only, needs the class retire verb and answers 409 `retire_blocked` with the blockers (the children loop included, all or none); open regulated clocks of review tasks on a pack record of the asset now block a disposal too (spec risk 8).
- behaviour change: the pack record create and signing honour the layout keys `requires_verb` (403), `restrict_signing_to_templates` (403 `template_required`), `sign_preconditions` (422), `on_create`/`on_lock`/`on_addendum` effects and `warning_rules` scope self; the final signature lists every missing certify item in one 422 `required_fields_missing` with `must_be_true`.
- additive (pack routes, H25): `GET /assets/{id}/inspection-schedule` (state, band, suggestedBand, follow-up date, instance, nextDue, overdue, lastInspection, mothballed, window periods, releaseBlockers), `POST /ald-alerts/{recordId}/resolve` (person only, refrigerant.approve; 422 `run_not_for_appliance`, `run_before_alert`, `note_required`; 409 `already_resolved`), `GET /refrigerant/chronic-leakers?siteId&year`, `POST /refrigerant/chronic-leakers/runs` (`{siteId, year, mode record|shadow}`; 403 `calculation_actor_not_allowed`; 422 `year_not_closed`; record mode needs refrigerant.approve, F1420), `GET /refrigerant/r5-options?siteId` (the content lists of the R5 forms), `POST /exports` packet kind `data_package` (index.html, package.json, package.csv; 422 `no_epa_package_layout`; 403 without records.export at the record site).

## Run 14 R4 (Pack C refrigerant: REF-36 to REF-47, exceedance, repair and verification)

- additive: `POST /refrigerant/exceedances` (X-Client-Operation-Id; person only; 201, or 200 with replayed true for an existing key; 422 `run_not_exceeds`, `run_not_found`), `GET /refrigerant/exceedances`, `GET /refrigerant/exceedances/{id}`, `POST /refrigerant/exceedances/{id}/decisions` (409 `already_decided`), `POST /refrigerant/exceedances/{id}/work-orders` (409 `open_duplicate`), `POST /refrigerant/exceedances/{id}/extension-requests`, `GET /refrigerant/confirm-tasks`, `POST /refrigerant/confirm-tasks/{taskId}/dismiss`, `GET /refrigerant/extension-requests/{id}`, `POST /refrigerant/extension-requests/{id}/delivery`, `POST /refrigerant/extension-requests/{id}/estimate-changes`, `POST /refrigerant/extension-requests/{id}/submissions` (422 `beyond_cap`, 409 `duplicate_submission`).
- additive: the generic pack record entry routes take an initial `status` for a kind with initial statuses, a status change carries the layout's status fields, an entry answer may carry `hook` {warningCode, ids, message} (for example `leaks_unresolved`); a JSON true, false or number is accepted for an entry or record field (its text).
- additive: the entry routes also admit the layout's own area verb (OrRequires), decided by the service at the record's site.
- new enumeration value: work order template and type rows provisioned from pack content (`work_order_types`, `work_order_templates`).

## Run 14 R1 (Pack C refrigerant: REF-01 to REF-10)

- additive: `GET /refrigerant/content-summary`, `GET /refrigerant/appliances`, `GET /refrigerant/appliances/{id}/summary?on=`,
  `GET /refrigerant/appliances/{id}/advisory?on=`, `POST /refrigerant/transactions` (X-Client-Operation-Id; person only), `GET /refrigerant/transactions`,
  `GET /refrigerant/transactions/{id}`, `GET /refrigerant/provisional-clocks`, `POST /refrigerant/provisional-clocks/{clockId}/decision`.
- additive: `GET /packs/{id}/content/adopt-preview?siteId&toVersionId`, `POST /packs/{id}/content/adopt` (person only; 409 `preview_stale`,
  `already_on_version`, `pack_not_active`; 422 `version_not_newer`, `version_not_effective`).
- additive: the pack notice view carries `turnsOn[{code,label}]` and each statement a `group` (`statement` or `not_read`).
- behaviour change (F1303): a class that names `action_verbs.create` checks it on asset create instead of `edit_identification`; a protected
  value of a class with `action_verbs.edit_protected` also needs that verb; a decimal of a class's `positive_attributes` must be greater than zero
  (422 `value_invalid`). Classes without these keys (Fleet, Safety) behave as before.
- new enumeration value: permission verb `accept_history` (area `refrigerant`).

## Run 13 Gate 4 code-review round 2 (Developer self-review of b8f1df4a; docs/security/run13_gate4_compliance_security.md, CR2-1 to CR2-6)

- integrity (CR2-1, ruling F1296 refining F1294): `POST /fleet/dvir` with `clientCapturedAt` and no `holdCheckAsOf` is flagged
  `offline_unverified` (reason `hold_check_missing`, with its `records.packrecord.offline_flagged` row) only when the server received it more than
  the organization's hold status staleness limit after the capture. An online submit whose capture is close to now is not flagged.
- behaviour change (CR2-2): the pack PM due notice decides whether the pack is on at the instance's site with the effective switch itself
  (`IPackSwitches`, `PackSwitchService.Effective`). With no switch row the pack is off, so no notice is sent. This is what the job already
  did; it no longer reads the switch rows itself.
- integrity (CR2-3): `PUT /checklists/permit-templates/{id}`: when the template has no hard-stop change row, the author of its LegallyRequired
  value is the creator only if it was created LegallyRequired true. A template created with the default false has no author: turning the flag
  on needs `work_orders.approve` on every site (403 otherwise) but no second person. Turning it off still needs a person other than the author
  (409 `legal_flag_second_person_required`). `workorders.legalflag.changed` and `workorders.legalflag.refused` may carry a null
  `author_user_id`.
- integrity (CR2-4): `POST /pack-records/{id}/addenda` on a signed record answers 422 `pm_performed_date_in_future` (field: the corrected
  field) when the addendum moves the performed date that an active PM's completion source names after the site's today. Nothing is written.
  A vehicle correction is therefore never refused for a date reason.
- behaviour change (CR2-5): the generic `POST /pack-records` reads a registry of the types created through their own route (type code to
  route), not the intake handlers themselves. The answer is unchanged: 422 on `recordTypeCode` naming the route (F1293).
- behaviour change (CR2-6): `records.oosorder.vehicle_moved` no longer carries the constant `from_held_by_other_order`. It is still audit only.

## Run 13 Gate 4 code-review round 1 (Developer self-review of 4c78dc0c; docs/security/run13_gate4_compliance_security.md, CR1-1 to CR1-5)

- integrity (CR1-1): `POST /fleet/dvir` judges the offline verdict at the same instant it bounds: the capture (`clientCapturedAt`, else
  `occurredAt`). A replay whose `occurredAt` is earlier than its `clientCapturedAt` is no longer judged at `occurredAt`; the
  `records.packrecord.offline_flagged` row's `captured_at` is the capture. A request with neither `clientCapturedAt` nor `holdCheckAsOf` is a web
  entry and is not flagged (ruling F1294 unchanged).
- additive (CR1-3): `POST /work-orders/{id}/verify`, `POST /work-orders/{id}/verify-remote` and `POST /work-orders/{id}/closeout` (a
  self-certification) take an optional `overdueRegulatedReason`: in FLT-42 warn mode an overdue regulated item no longer answers a 409 these
  routes cannot satisfy; with the reason the vehicle returns, `assets.returntoservice.warned` is written and the class's notice is sent. Without
  it the answer is still 409 `overdue_regulated_reason_required` (or `return_blocked_overdue_regulated`, no reason accepted). The verify and
  closeout screens show the reason field only after that 409.
- integrity (CR1-2, ruling F1295): an open out-of-service order whose vehicle is corrected by addendum from V1 to V2 never returns V1 to
  service by itself. When no other open order holds V1, `records.oosorder.vehicle_moved` (new event) is written on the order naming both
  vehicles. V1 keeps its WOM-47 sign-off: `POST /assets/{id}/status` still answers 409 `signoff_required`. No route signs V1's order-opened
  episode once the order no longer names it, so V1 stays out of service (an open limitation, docs/security). The order's repair work order
  now signs the return of the order's effective vehicle (`POST /work-orders/{id}/return-to-service` for V2). No notification is sent (no
  Fleet notification type fits; a new one would be pack content 1.0.8).
- behaviour change (CR1-4): the vehicle-correction lookup behind the open-order gates, the board, the tiles and the cover finders filters in
  SQL (any letter case and the uuid forms with or without hyphens, braces or parentheses), instead of reading every correction.
- behaviour change (CR1-5): the badge PIN check refuses to run outside an open unit of work of its own (an internal invariant; no route change).
  Parallel wrong PINs are each counted toward the lockout and audited (`security.sign_in_failed`).

## Run 13 Gate 4 security fixes (docs/security/run13_gate4_compliance_security.md, CS13-1 to CS13-27, orchestrator relay items 1 to 8)

- integrity (CS13-1, CS13-2): every return to service passes the official order stop (409 `official_order_open`, no override) and the FLT-42
  overdue regulated decision (409 `return_blocked_overdue_regulated` or `overdue_regulated_reason_required`): `POST /work-orders/{id}/downtime`
  with `down` false (the request gains an optional `overdueRegulatedReason`), the verify-and-close, remote verify and self-certification returns,
  and `POST /assets/{id}/reactivate` (the request gains an optional `overdueRegulatedReason`). The verify routes take no reason, so a vehicle with
  an overdue item in warn mode is returned from the work order detail first.
- integrity (CS13-13): `POST /pack-records` of a layout with `sets_out_of_service` takes the named vehicle as the record's `assetId` when none is
  sent, and refuses a different `assetId` with 422 on the vehicle field.
- integrity (CS13-11, CS13-6, CS13-7): a vehicle correction moves the open-order checks, the board columns, the vehicle-file cover and the PM
  completion to the effective vehicle; an open order corrected to another vehicle puts that vehicle out of service (the create's verb).
- integrity (CS13-10): the final signature of a record whose PM performed date is after the site's today is refused 422
  `pm_performed_date_in_future`; nothing is completed or written.
- integrity (CS13-12, relay item 6): `PUT /checklists/permit-templates/{id}` changing `legallyRequired` needs work_orders.approve on every site
  (403 otherwise) and a person other than the one who set the value in force (409 `legal_flag_second_person_required`); both refusals are audited
  (`workorders.legalflag.refused`).
- integrity (CS13-14): a field_change addendum on a user_ref or document_ref field is checked as at create (422 `fields_invalid`, refusal
  `field_ref_invalid`); a field naming the signer of a signed slot is refused 422 `addendum_field_locked`.
- integrity (CS13-15, ruling F1293): `POST /pack-records` refuses a type created through its own route (the DVIR: `POST /fleet/dvir`) with 422
  on `recordTypeCode`.
- integrity (CS13-3, CS13-9): the attribute batch refuses a correction dated where no value starts when the attribute has a value (422 on
  `effectiveFrom`); `PUT /assets/{id}` refuses an attribute item dated other than the site's today (422 on `attributes`).
- integrity (CS13-26, ruling F1294): `POST /fleet/dvir` refuses `holdCheckAsOf` after `clientCapturedAt` (or the occurred-at) or after the
  server's time plus the layout's future tolerance, and `clientCapturedAt` after that time (422); a request with `clientCapturedAt` and no
  `holdCheckAsOf` is stored flagged `offlineUnverified` (reason `hold_check_missing`).
- integrity (CS13-8, CS13-24, relay item 2): the single-record export and the audit packet leave out a link to a record of a type hidden from the
  exporter; another reader of an export must pass the same rule; `GET /audit/events/{id}` and the audit packet mask the record id of a request
  converted to a hidden incident, as the list does.
- breaking shape reverted (relay item 3): `GET /exports` is a bare JSON array again (the Run 13 R5 `{items, truncated, truncatedAt}` shape is
  withdrawn); the cut is told by the headers `X-Truncated` (true or false) and `X-Truncated-At` (the cap, when cut).
- behaviour change (CS13-5, CS13-16, CS13-17, CS13-18, CS13-20, CS13-21, CS13-22, CS13-25, CS13-27, relay items 4 and 5): the dashboard tiles
  sum every report page; a superseded pack setting is in force only until the start of the approval that replaced it; approving a pack setting
  checks the value against the content in force; the retention_policies pack key refuses a period below its floor and requires a floor on a
  regulation-basis policy; clock-slot anchors read the corrected field date; role templates follow a site's pack switch override; `GET
  /records/stamps?assetId=` lists only records of the caller's sites and visible types; a deactivation ends qualifications on the date at the
  person's primary site; PM due notices skip a site where the pack is off; the first of two required certifications leaves the
  pending-certification notices open; the Administrators fallback runs only for an audience with no holder at all.
- integrity (CS13-4, CS13-19): parallel wrong signature PINs are counted one after another (the badge row is locked); M222 makes the offline
  verdict columns of `app.pack_record` write-once.
- Fleet content 1.0.7 (pack data): the seven regulation-basis retention_policies items state their floor (equal to their cited period, as the
  record_types retention items do).

## Run 13 R5 (Pack B Fleet guardrails and carried fixes; FLT-54, 55, 58, 59, 60, 62, FX13-2 to FX13-5, F1288)

- additive (FLT-60): `POST /fleet/dvir` takes `clientCapturedAt` and `holdCheckAsOf` (ISO UTC); the answer gains `offlineUnverified` (the
  server's own verdict: the hold check older than the staleness limit at capture, or a hold started after it); a client's own flag is ignored.
  `GET /fleet/dvir?siteId=` rows gain `recordedAt` and `offlineUnverified` and list the newest reports in event order (occurred-at, then
  recorded-at). The no-defect refusal on a held vehicle (409 `fleet_dvir_vehicle_held`) opens with "This vehicle is held: defect awaiting
  certification." (built from the hold's banner).
- integrity (FX13-3 R2): `GET /fleet/dvir/{id}` and the shop list go through the records' visibility: a report of a type hidden from the caller
  is the unknown 404 and is not listed.
- integrity (FLT-58): `POST /pack-records/{id}/addenda` on the `vehicle` field names a vehicle of the organization at a site where the corrector
  edits and signs pack records (the unknown-vehicle 404 otherwise) and needs pack_records.sign at the record's site; a layout field marked
  `no_addendum` is refused 422 `addendum_field_locked` naming the field. The record's vehicle reads (effective view, `GET /assets/{id}/validity`,
  the vehicle packet, the fleet board) follow the latest vehicle addendum; the wrong vehicle's derived validity row is superseded.
- integrity (FLT-54): `POST /fleet/dvir/{id}/certifications` by a non-person answers 403 `regulated_action_person_only` with its refusal row.
- integrity (FLT-55): a rule dry run on a pack record sample answers `denied_regulated`; `POST /holds/{id}/restore` by a non-person is 403.
- behaviour change (FLT-59): `POST /notifications/escalation-rules` for a role-audience notice type takes a wait of 5 to 10080 minutes (422 on
  `waitMinutes`); every other type keeps at least 1 minute and now at most 10080. A notice type whose audience has no holder at the site falls to
  the site's Administrators. A DVIR certification acknowledges the report's pending-certification notices.
- integrity (FX13-2, RS-22): `GET /assets/{id}/cost` answers 403 without work_orders.view_costs or work_orders.view at the asset's site (after the
  site check, which stays the unknown-id 404).
- integrity (FX13-3): `POST /calculations/runs/{id}/supersede` refuses an `asOfDate` other than the event's site date (422 on `asOfDate`); the
  attribute batch `POST /assets/{id}/attributes/batch` refuses a protected attribute written by a non-person (403 `attribute_protected_actor`)
  and a back-dated `changed` value where a value is already recorded (422 on `effectiveFrom`, as the single route); `POST
  /requests/{id}/convert-to-record` needs pack_records.create at the request's site (F1289), and the auto conversion at submit likewise.
- integrity (FX13-3 D1 to D3, F1290): the follow-up link role `incident` reads null in the single-record export, the record packet, the audit
  viewer and the audit packet for a reader an incident type is hidden from; the audit packet redacts detail_only free text like the viewer; the
  audit viewer leaves out review task events about a hidden record and the hidden record id of a converted-to-incident row.
- integrity (FX13-4): `PUT /checklists/permit-templates/{id}` answers 409 `legal_flag_second_person_required` when the template's last editor
  changes LegallyRequired (RS-20); a link to an organization-wide document needs pack_records.view at every site (CSE-23); a packet leaves out a
  link to a record of a type hidden from the requester (CSE-25).
- breaking shape (FX13-4 F1112): `GET /exports` answers `{items, truncated, truncatedAt}` (at most 200 items; truncatedAt is the cap when cut)
  instead of a bare array.
- integrity (F1288): `PATCH /assets/{id}/disposal` checks "not in the future" against the database business date.
- Fleet content 1.0.6 (pack data): four notice types (fleet_certification_pending, fleet_inspection_due, fleet_bus_test_due,
  fleet_offline_unverified), the defect notice to the shop lead and the fleet manager, DVIR layout 2 (check_kind no_addendum) and bus exit test
  layout 2 (a vehicle field). A manifest's audience role written as a code must be a role template of the file.

## Run 13 fix round 2 (review fixes of R3 and R4; fix2_brief.md B1 to B5, fix2r_brief.md A1 to A7)

- integrity (A1, site isolation): `GET /records/stamps` waives its all-sites requirement only when `assetId` is one non-empty id; an empty or
  unreadable value keeps the requirement (403 for a caller limited to named sites; the binder answers 422 for an empty or malformed id, as
  before). Without `assetId` the service also refuses 403 unless records.view is held on all sites.
- integrity (A2, site isolation): `POST /pack-records` for a type whose layout sets the vehicle out of service (`out_of_service_order`) answers
  422 naming the asset field ("Choose an asset of this site.") when the named vehicle is not an asset of the record's site; nothing is written.
- integrity (A3): the vehicle packet cover's `dvir_range.count` and `files_in_retention` count only the records the requester may see (types
  hidden from them and sites without the view are left out, as in the sections).
- behaviour change (A4): the vehicle cover's `latest_passing` item and the fleet board's due date match a record type as an element of the PM's
  completion sources (no more LIKE wildcard matches between similar codes).
- behaviour change (A5): a signing override that misses two requirements naming one notice type sends one supervisor notice per requirement.
- integrity (B1): `GET /pack-records/{id}/summary` and `/print` of a follow-up read the component set and the valid-through of its original;
  `signed` (and the summary's 409 `summary_requires_signed_report`) follow the final signature's lock only, not `closedAt`.
- behaviour change (B3): `GET /reports/compliance/{code}` of the pack sources run without `siteId` lists rows only at the caller's sites where
  the declaring pack is on.
- behaviour change (B4): the asset timeline lists a completed work order only on the assets of its current (not removed) lines.
- behaviour change (B5): a component set whose latest result for a component is undated does not pass (an undated result never outranks a
  dated one); the summary lists that component as failing.
- `openapi.v1.json` unchanged (no route, parameter or schema changed); no audit payload shape changed (records.packrecord.printed carries the
  corrected `signed` and `valid_through` values).

## Run 13 R4 (Pack B Fleet: inspector qualification, official out-of-service order, roadside inspection, vehicle file and board; FLT-44 to FLT-52)

- additive: `POST /users/{id}/qualifications` and `PUT /qualifications/{id}` check the type's basis schema (pack data): 422
  `qualification_basis_incomplete` naming the first missing item (basis, attestation tick, assessor, evidence file); `PUT` answers 409
  `retention_period_shortened` when a correction would move an ended date earlier under a written retention stamp.
- additive: `POST /users/{id}/deactivate` answers 200 `{endedQualifications[{qualificationId, typeName, endedOn}]}` when it ended qualifications of
  types flagged ends_on_deactivation (204 otherwise, as before); an AI actor or an import, rule or sync source is refused 403.
- additive: `POST /pack-records/{id}/links` accepts linkKind `qualification` (new enumeration value).
- additive: `POST /pack-records/{id}/corrective-work-orders` takes `entryId` (the repair entry the order is for); `PATCH /pack-records/{id}/entries/{entryId}/status`
  of an entry kind with a completion block takes `fields {completion_note}` and answers 409 `repair_work_order_not_completed`.
- additive: the slot route `POST /pack-records/{id}/signatures` answers 409 `status_clearance_required` while an entry of the layout's
  entry_clearance kinds is open; `POST /pack-records/{id}/status` answers 422 `required_fields_missing` for a field required_for_status.
- additive: asset status and return-to-service paths answer 409 `official_order_open` while an order record of a return-blocking type is open;
  new out-of-service source `official_order` (new enumeration value).
- additive: `PATCH /assets/{id}/disposal` {disposalDate, reason, rowVersion}: the person correction of a disposed vehicle's disposal date.
- additive: `GET /records/stamps?assetId=` (scoped to the asset's site; empty page out of scope); `GET /fleet/vehicles?status=disposed`.
- additive: `GET /work-orders/{id}/qualification-requirements` items add `holderUserIds`; `PATCH /work-orders/{id}` warns 409
  `qualification_warning` for a responsible inspector field naming a person without the type (acknowledgeWarnings and reason proceed).
- additive: `POST /exports` kind record_packet takes entityType `vehicle` (new enumeration value) and `includeTamperCheck`; the vehicle cover adds
  `dvir_range`, `disposal`, `files_in_retention` and `tamper_check`.
- additive: pack report sources `pack_fleet_board` and `pack_files_in_retention` (`GET /reports/compliance/{code}`), and the dashboard tile measure
  `dataset_flag_count`.

## Run 13 R3 close (Developer decisions F1280 to F1282; E2E findings R3-Q1 to R3-Q3)
- Fleet pack content raised to 1.0.4 for the R3 close data (the inspector template grants pack_records.edit; class pack_config asset_record_types); content 1.0.3 is never changed in place.

- behaviour change (roles, F1280): the Fleet role template `fleet_periodic_inspector` (content 1.0.4) grants `pack_records.edit` besides
  view, create and sign, so its holder adds components (`POST /pack-records/{id}/entries`); instances created from now carry the new grant.
- additive (pack data, F1281): a class `pack_config` may name `asset_record_types` (record type codes); `GET /asset-classes/{id}/pack-config` answers
  it inside `packConfig` (no schema change; the Fleet class `vehicle` names `periodic_inspection_report`). The asset page offers "New <type>" for
  each, linking to the new-record form with `?assetId=` (and `siteId=`). Any other value is refused at load (`.pack_config.asset_record_types`).
- no API change (F1282): the asset page's Valid through card now draws `notPassed` of `GET /assets/{id}/validity`.
- `openapi.v1.json` unchanged (no route, parameter or schema changed).

## Run 13 fix round 1 (review fixes of R1 and R2; fix1_brief.md, rulings F1274, F1275, F1278, F1279, F1265-M)

- behaviour change: `GET /fleet/vehicles` applies the caller's sites and `siteId` before the page cap (2a); attributes and couplings are read on the
  site-local date of each vehicle's site at the application clock (2c).
- integrity: a new hold stamps the pack content version pinned at the pack's switch-on and that version's clearance rule, never a later version
  loaded without a re-switch (2b, F1278).
- additive: the `records.packrecord.created` snapshot rows carry `source_basis` (`as_of`; `current_at_entry` for make, model and serial number) (2d, F1274).
- behaviour change: `POST /assets/{id}/disposal-decisions` refuses blocker kind `out_of_service_order` with 422 on `blockerKind` until a guard emits it (2e).
- behaviour change: two `POST /assets/{id}/class-meters/{code}` at the same moment both succeed and provision one meter (was: the second 409).
- integrity (roles, F1279): `POST /requests` with `defectReport` converts at submit only for a caller holding `requests.triage` at the site (a staff
  entry, `enteredFor` included); any other defect request stays `new` (3a).
- integrity (signatures): a converted request's `reported_by` is the requester (3b); `POST /fleet/dvir/{id}/certifications` refuses a `workOrderId`
  that is not a work order of the chosen defects (422 on `workOrderId`) and links the defect's own order; an outcome needing a completed work order
  with defects that name none is 409 `certification_work_order_not_completed` (3c); a chosen defect with no hold is 409 (was 500) (3f).
- behaviour change (records): `POST /fleet/dvir` refuses a group result `defect` with no defect entry of that group (422 on `groups[i].result`) (3d).
- behaviour change: a wrong badge PIN after an expired lockout starts the counter again (403 `pin_invalid`, not locked) (3e).
- new code (F1275): 422 `signature_confirm_required` on `POST /fleet/dvir` and `POST /fleet/dvir/{id}/reviews` when a password (personal) session sends
  no `signature.confirm` true; a badge session signs with its PIN.
- behaviour change (F1265-M): `certified_at` of a DVIR policy certification is the database clock of its transaction (was the application clock); the
  audit payload reports the same value.

## Run 13 R3 (Pack B Fleet: maintenance program, retention and periodic inspection; FLT-18 to FLT-22, FLT-35 to FLT-42)

- additive: `GET /pack-records/{id}/print` and `GET /pack-records/{id}/summary` (pack_records.view): the page model {kind, recordId, inspectionDate,
  followUpDates, entityName, entityAddress, companyNumber, serialNumber, statement, validThrough, signed, qrSvg, note, components}; every print is
  audited `records.packrecord.printed` before it is answered.
- additive: `GET /work-orders/{id}/retention` adds `slots[{clockSlot, anchorEvent, anchorDate, endDate}]` and `text`; `GET /pack-records/{id}/retention`
  adds `slots[]` (retainUntil stays null while an anchor of an applicable slot is missing: "no end date").
- additive: `GET /assets/{id}/validity` adds `notPassed[{recordType, recordTypeLabel, state not_passed, recordId, inspectionDate, failing[]}]`; items add
  `detail` and `state`.
- additive: `GET /assets/{id}/return-readiness` and `GET /work-orders/{id}/closeout` add `overdueRegulated[{kind, name, dueLocalDate, hardMaxLocalDate,
  daysOverdue, refId, pastHardMax}]`; `overdueRegulatedPm` is the items in words (null when none; the "Not available yet" placeholder is gone).
- additive: `POST /assets/{id}/status` and `POST /work-orders/{id}/return-to-service` accept `overdueRegulatedReason`.
- additive: the compliance list and runner serve pack report definitions by source (`pack_pm_coverage`, `pack_outside_copies`; codes such as
  `fleet.pm_coverage` are pack data), through `/reports/compliance/{code}`, `/reports/{code}/rows` and `/reports/{code}/export.csv`.
- additive: PM target type `pack_flag` (new enumeration value; pack-provisioned PMs only); asset timeline event type `work_order` is now available.
- new codes: 409 `pm_completion_by_record`, 422 `component_not_in_original`, 409 `summary_requires_signed_report`, 409 `summary_requires_all_pass`,
  409 `overdue_regulated_reason_required`, 409 `return_blocked_overdue_regulated`; 422 `fields_invalid` at a closing status naming the fields a layout
  requires at close; 409 `wo_closeout_missing` lists items of code `custom_field`.
- behaviour change (FG13, disclosed): a custom field the work order type requires at closeout is enforced at completion (before this build it was
  listed but not enforced).

## Run 13 R2 (Pack B Fleet: DVIR; FLT-23 to FLT-31, FLT-33, FLT-34, FLT-56 AC4)

- additive: driver routes (checklists.execute) `GET /fleet/dvir/start/{assetId}`, `POST /fleet/dvir` (X-Client-Operation-Id), `GET /fleet/dvir/mine?siteId=&date=`,
  `GET /fleet/dvir/{id}` (limited view; a pack_records.view holder at the site reads the full report), `POST /fleet/dvir/{id}/reviews`.
- additive: shop routes `GET /fleet/dvir?siteId=&lateEntry=` (pack_records.view), `POST /fleet/dvir/{id}/certifications` (pack_records.sign plus the
  certifier role template of the certification type).
- additive: settings `GET /fleet/settings?siteId=` (fleet.view), `PUT /fleet/settings/{key}`, `POST /fleet/settings/{id}/approve`, `/withdraw` (fleet.administer).
- additive: `POST /requests/{id}/convert-to-record`; `POST /requests` accepts `defectReport` and `defectGroupCode`; request status `converted_to_record`
  (new enumeration value).
- additive: `POST /pack-records/{id}/signatures` accepts `pin`; `GET /assets/{id}/hold-status` holds add `state` and `contactText`; `GET /scan/resolve`
  holds add `contactText`; `GET /reports/{code}/rows` and `export.csv` take `from` and `to` for a compliance report (report
  `fleet_repair_unnecessary_by_certifier`).
- new codes: 403 `pin_required`, 403 `pin_invalid`, 422 `pin_not_allowed`, 422 `fleet_dvir_late_reason_required`, 422 `fleet_dvir_future_time`,
  422 `fleet_dvir_other_description_required`, 409 `fleet_dvir_no_defect_check_off`, 409 `fleet_dvir_vehicle_held`, 503 `fleet_dvir_hold_unverified`,
  403/409 `certification_separation`, 409 `certification_work_order_not_completed`, 409 `certification_irreversible`, 422 `reason_required`,
  422 `fleet_unit_in_combination`, 409 `fleet_review_already_recorded`, 409 `approver_must_differ`, 409 `setting_not_draft`, 409 `entry_append_only`.
- integrity: a certification of an irreversible type (pack data) is never superseded through `POST /certifications` either (409 `certification_irreversible`).

## Run 13 R1 (Pack B Fleet: vehicle record and foundations; FLT-08 to FLT-17, FLT-56, FLT-57)

- additive: permission area `fleet` (view, create, edit, approve, administer).
- additive: `GET /fleet/vehicles?siteId=` (fleet.view), `GET /asset-classes/{id}/pack-config` (assets.view; packConfig and disposalReasons),
  `POST /assets/{id}/attributes/batch` (assets.edit plus the class verb), `POST /assets/{id}/class-meters/{code}` (assets.edit),
  `GET|POST /assets/{id}/disposal-decisions` (fleet.view | fleet.approve).
- additive: `POST /assets` and `PUT /assets/{id}` accept optional `attributes[{code, value, effectiveFrom?}]`; `PUT` also `reason`.
- additive: `GET /assets/{id}/couplings?on=yyyy-MM-dd` adds `asOf` and `units[]` (items unchanged); `GET /packs/content` versions add
  `contentStatus`, `unverifiedReason`; `GET /role-templates?siteId=` filters to packs on at the site; pack record create adds `snapshotGaps[]`.
- new codes: 409 `disposal_blocked` (with `blockers[]`), 422 `decision_not_allowed`, 422 `class_requires_full_record`, 422 `template_empty`,
  422 `pack_not_active` (role template at a site whose pack is off), 409 `template_instance_exists` (code on the existing 409),
  422 `snapshot_field_immutable`, 422 `protected_field_reason_required`, 409 `pack_attribute_code_taken`.
- integrity: an asset of a class with pack rules refuses a non-person change of a protected field (403 `protected_attribute_person_only`)
  and a non-person dispose (403 `regulated_action_person_only`); the hold placement refuses a disposed asset (409).

## Run 12 (Pack A Safety) - final-head review fixes (FR-1 to FR-4; rulings F1125, F1126)

- integrity (FR-1): `GET /retraining-tasks[?documentId=]` applies the caller's `qualifications.view` sites and the `documentId` filter in
  the database before the 1,000-row limit, so a site-limited reader or a procedure filter gets its tasks however many older tasks the
  organization holds at other sites or about other procedures.
- integrity (FR-2, F1126): the authorized-employee warning (409 `qualification_warning` at assignment or start) lists one warning per
  failing requirement of a procedure (another qualification type or another role on the same procedure is no longer dropped); the
  override and acknowledgment audit rows name each of them. The same requirement reached through two assets still warns once.
- message (FR-3): `work_ended_at_invalid` says the end may be no more than 2 minutes before the permit was issued (and no more than
  2 minutes in the future); `training_revision_mismatch` names the revision supplied as well as the task's revision.
- integrity (FR-4, F1125): an asset status change takes its row lock only after the asset is loaded under site visibility and then reads
  the row again, so a caller who cannot see the asset never holds the lock; answers unchanged. No new route, field or code.

## Run 12 (Pack A Safety) - Gate 4 regression triage (ruling F1114)

- integrity (F1114, F1058 refined): a person-supplied end of work (the permit version's anchor field, such as `work_ended_at`) may lie up to
  2 minutes before the permit's issue - the same device tolerance as after the database clock now - so an end entered at minute
  resolution in the issue minute is recorded; an end more than 2 minutes before the issue still answers 422 `work_ended_at_invalid`. The
  minimum wait counts from the recorded end. No new route, field or code.

## Run 12 (Pack A Safety) - Gate 4 self-close review round 2 (CR2-1 to CR2-6; rulings F1105, F1106)

- integrity (CR2-1, F1063 extended, F1106): for a legally required permit template of the pack's previous version the loader also refuses
  (`pack_legal_stop_weakened`, naming the setting) a version that adds a `min_wait_condition` where none was, moves it to another field
  or drops a value of its list (dropping the condition or adding values loads), changes `anchor_field` in any way, turns
  `offline_start_allowed` on or turns `duration_required` off.
- integrity (CR2-2): `GET /exports` for a caller without `records.export` on all sites filters in the database (own exports, own audit
  packets, single-record exports of a site-bound record at one of the caller's export sites) before the per-row visibility re-check, and
  reads at most 5 pages of 200 manifests per request; the 200-row limit stays.
- integrity (CR2-3): a retention floor acknowledgment (`POST` acknowledge and a proposal that writes its own) stamps `acknowledged_at` on
  the database clock, the clock the 30-day lapse reads.
- integrity (CR2-5, F1105): a person acting through an import or sync replay who signs, assigns or withdraws a slot of a pack record, or adds
  a permit to a work order, at a site they cannot see gets the unknown-id 404 with no refusal row; a visible record or order keeps the
  403 `regulated_action_person_only` with one refusal row. AI, rule, job and service-account actors keep the 403 before any load.
- message (CR2-6): the permit field type error lists all six kinds (text, number, date, choice, datetime, person).
- CR2-4 not reproduced (the past-end alert already leaves out the system actor); no change. No new route, field or code.

## Run 12 (Pack A Safety) - Gate 4 self-close review round 1 (CR1-1 to CR1-8; rulings F1097, F1098)

- integrity (CR1-1): a `POST /pack-records/{id}/links` target of kind `inspection` that is an inspection record (not an instance) takes
  its site from the record's work order (else its asset); without `pack_records.view` at that site it answers like an unknown target
  (404 `Link target`), nothing stored.
- integrity (CR1-2, F1063 extended): the pack loader refuses (`pack_legal_stop_weakened`) a content version that drops, or renames the
  code of, a legally required permit template or a regulated clock template of the pack's previous version; the refusal names the code.
- integrity (CR1-3, CR1-7): a holder floor acknowledgment not joined within 30 days (database clock) lapses in a unit of its own, so its
  withdrawal and `records.retentionfloor.lapsed` row persist even when the same proposal then answers 409
  `retention_acknowledgment_required`.
- integrity (CR1-5): `procedure_route_required` on the generic close and sign applies only when the content version in force (pinned at
  the switch-on) names the record type as a procedure header; a superseded version no longer decides.
- integrity (CR1-6, Tier 2): `GET /exports` lists another person's audit packet to no one (all-sites exporters included) and applies the
  visibility rule before its 200-row limit.
- integrity (CR1-8, F1097): moving an entry's status alone no longer makes a person an author of a procedure draft; the header's creator
  and editor and an entry's writer still cannot approve it (409 `document_approver_must_differ`).
- No contract change (no new route, field or code); CR1-4 ruled not a defect (F1098): post_lock link kinds on a closed record stay allowed.

## Run 12 (Pack A Safety) - Gate 4 Compliance/Security fix loop (CSE-1 to CSE-31, CSE-33, CSE-34; rulings F1056 to F1076)

- integrity (CSE-1, F1056, SECURITY): `POST /pack-records/{id}/links` and `POST .../links/{linkId}/end` on a record locked by its final
  signature answer 409 `record_locked`, on a closed record 409 `record_sealed` (a link kind the layout lists in `post_lock_link_kinds` is
  still allowed); exactly one `records.regulatedaction.refused` row per refused attempt, nothing else written.
- integrity (CSE-23, F1056): a link target of any kind at a site the caller cannot view (`pack_records.view`), a pack record the caller
  cannot read, and an `incident` link to a record that is not an incident answer like an unknown target (404 `Link target`).
- new enumeration value (CSE-7, F1067): once a slot of a record is signed, `PATCH /pack-records/{id}` changing a field and
  `POST /pack-records/{id}/entries` of a kind not kept after the lock answer 409 `record_partially_signed` (one refusal row); a field marked
  `allow_after_lock` in the layout and a slot marked `allow_after_lock` (an acknowledgment roster) do not freeze the record.
- additive (CSE-8, F1068): `POST /pack-records/{id}/sign` takes an optional `recordVersion`; when sent and the record changed since, 409
  `record_version_changed`. The record row is locked for the signature and the lock seals only the signed version.
- new enumeration value (CSE-9): the generic status route to a closing status and the generic record sign of a procedure header answer 409
  `procedure_route_required`; a header is approved through `POST /documents/{id}/revisions/{n}/approve`.
- integrity (CSE-31): `POST /pack-records/{id}/slot-assignments` and the assignment withdraw on a locked record answer 409 `record_locked`
  (closed: `record_sealed`), one refusal row; a non-person is refused 403 `regulated_action_person_only` with one refusal row.
- integrity (CSE-33, F1064): `PATCH /pack-records/{id}/status` by a non-person answers a record the caller cannot see like an unknown id
  (404, no row) and only then the person-only 403.
- integrity (CSE-10): a lockout inspection's deviation entries are written only through the deviation routes; the generic entry add and
  status routes answer 409 `entry_dedicated_route`.
- integrity (CSE-19, F1062, F1069): the approver of a procedure revision differs from its uploader, the draft header's creator and editor
  and the writer of its entries: 409 `document_approver_must_differ` (also before the route's permission check).
- integrity (CSE-33, F1064): `POST /retraining-tasks/{id}/complete` (a training record), `POST /documents/{id}/links` and
  `POST /documents/{id}/links/{linkId}/end` of a regulated document kind are person-only (403 `regulated_action_person_only`, one row).
  `GET /documents/{id}/revisions/{n}/print?workOrderId=` answers a work order the caller cannot view like an unknown one.
- new enumeration value (CSE-3, F1058, SECURITY): a person-supplied `work_ended_at` (the anchor of the hot-work minimum wait) outside the
  permit's issue and the database clock now (2 minutes device tolerance) answers 422 `work_ended_at_invalid`, on `POST /permits/{id}/entries`
  and in the cancel body; nothing is written.
- new enumeration value (CSE-4, F1059, SECURITY): the version-less `POST /work-orders/{id}/permits` refuses every pack permit template;
  with draft versions only it answers 409 `permit_template_not_published`.
- integrity (CSE-5): the start gate reads a panel permit item of a selector group as the group's template the order's asset flag selects
  (an internal item on a covered-process asset is the covered permit's hard stop; a covered item on an unflagged asset is met by the
  internal permit).
- integrity (CSE-6): cancelling an EXPIRED permit whose anchored minimum wait applies needs the anchor (409 `permit_anchor_missing`) and
  the wait from it (409 `permit_minimum_wait_not_reached`); on a closed order the wait runs from `expired_at`.
- integrity (CSE-15): the expiry sweep also marks a permit of a cancelled or declined work order expired past its end (it is then
  cancelled with its retention stamp) instead of leaving it current for ever.
- integrity (CSE-20): a cascaded child cancel verifies the child version's `cancel_requires_signature` with the caller's factors.
- integrity (CSE-22, F1064): `PUT /permits/{id}`, `POST /permits/{id}/links` and `POST .../links/{linkId}/end` are person-only (visibility
  first); linking a permit to a work order needs `work_orders.execute` or `edit` at the order's site (403 otherwise).
- integrity (CSE-33): a depends_on child at a site the caller cannot see is not shown in `GET /permits/{id}` `children`, the cancel preview
  or the `permit_children_open` refusal (counted as `hiddenChildren` only); the mobile permit closure carries only permits of sites the
  caller can see. The permit cancel loads the permit under visibility before the person-only guard (F1064, F1076).
- integrity (CSE-2, CSE-12, F1057, SECURITY): a single-record export of a pack record is listed, read, downloaded and verified by anyone but
  its requester only when the reader may read the record (type visibility, `pack_records.view` at its site, no field of the type hidden from
  them), all-sites exporters included; otherwise the unknown-export 404. A download by anyone but the requester writes
  `records.packrecord.viewed` (via `export`). `POST /exports` of a pack record needs `pack_records.view` at its site. An audit packet is
  served to its requester only.
- integrity (CSE-11, F1057): the audit packet leaves out the events of a rule-governed record type at a site outside the requester's
  `pack_records.view` sites (the audit viewer's F949 rule).
- integrity (CSE-13): entry fields hidden by a field rule are masked in `GET /pack-records/{id}/entries`, the audit viewer and the audit
  packet (`records.packentry.*` events).
- integrity (CSE-14, F1060): the audit viewer shows a `detail_only` field value of an audit_reads type as "recorded, view on the record"
  for every reader; the full text is on the record detail with its viewed row.
- integrity (CSE-24, CSE-25): an escalated copy of a pack record notice to someone who cannot see the record reads "a record needs
  attention"; the `incident` role of a program review link is answered as null to a reader an incident type is hidden from; a review task
  on a pack record notifies only holders who may open the record.
- integrity (CSE-33): `GET /pack-records/{id}/people` and `GET /lockout-records/{id}/people` do not list a person named only in a field
  hidden from the caller.
- integrity (CSE-16, F1071): a pack retention period below its own floor is refused at load (`retention_period_below_floor`; the manifest
  validator names `period_value`).
- integrity (CSE-18, CSE-33, F1061, F1070): a retention floor acknowledgment (a holder's, or a proposer's own) needs
  `retention.acknowledge_floor` on ALL sites (403 `retention_acknowledge_forbidden` / 409 `retention_acknowledgment_required`); a holder
  acknowledgment not joined within 30 days lapses (withdrawn, `records.retentionfloor.lapsed`) and a proposal joins only an acknowledgment
  whose holder still holds the verb on all sites.
- integrity (CSE-26, F1027): a record type hidden from the caller answers like an unknown type or id on `POST /records/proposals`,
  `POST /records/retention/acknowledgments`, `GET /records/policies`, `GET /records/proposals`, `GET /records/retention/acknowledgments`
  (and by id) and `POST /records/holds` (a record of the type, or a record_type_range of it).
- integrity (CSE-17): a pack switch-on materializes the content version it pins (in force at its scope), never a later version.
- new enumeration value (CSE-21, F1063): the loader refuses a later content version that weakens a legal stop of the previous one
  (`pack_legal_stop_weakened`: a legally required permit's `min_wait_minutes`, `max_duration_minutes`, `early_close`, `cancel_signer_role`;
  a regulated clock's `hard_max_months`, `hard_max_action`), naming each setting.
- new enumeration value (CSE-27, CSE-28): a later layout dropping `lock_on_signing` is refused `layout_lock_removed`; content naming another
  pack's record type is refused `record_type_other_pack`.
- integrity (CSE-29): a signed pack import key must be on the P-256 curve by its OID (not only 256 bits).
- integrity (CSE-30, F1065, F1072): `load-packs` loads the configured `Packs:Folder` unsigned only with `Packs:AllowUnsignedFolder=true`
  (development and tooling); otherwise the folder is refused and a licensee file is loaded signed with `import-pack`.
- additive (CSE-34): a registration failure is logged with the file, pack, exception type and SqlState only; a duplicate content key is
  refused with a refusal row.

## Run 12 (Pack A Safety) - Gate 4 review fix clusters I to L (fixitems_r6b, r6a, r5c, r5b; rulings DR-11, F1033 to F1040)

- integrity (I, fixitems_r6b 1, SECURITY): the Safety audit packets (`pack_record`, `certification`) mask the fields hidden from the
  requester in the audit trail (`records/audit_trail.json`, `.csv` and the HTML section: the old and new values of the record, addendum,
  entry and related-record events) and in `records/entries.*`, as the audit viewer and the single-record export do.
- integrity (I, fixitems_r6b 2): the `asset_safety` packet lists a procedure only for a requester holding `documents.view` at the
  procedure's site (its header record's site; a document without one: the asset's site); otherwise the procedure is absent from every file.
- integrity (I, fixitems_r6b 3): `GET /pack-records?type=&field=&value=` refuses a `detail_only` field of the type's layouts with the
  unknown-field 422 (`unknown_field`, the same body as a field that does not exist).
- integrity (I, fixitems_r6b 4): the layout's `notify_on_assign` notice goes to the named person only when they could open the record
  (`pack_records.view` at the record's site and the type's visibility rules); otherwise the edit succeeds and nobody is told.
- additive (I, fixitems_r6b 5, F1034): `GET /pack-records/{id}/entries`, `/links`, `/signatures` and `/signature-slots` write one
  `records.packrecord.viewed` (via `ui`) for a record of an audit_reads type read by anyone but its creator, exactly as the detail read;
  when the row cannot be written the read answers 500 `audit_write_failed` with no record content.
- integrity (I, fixitems_r6b 6): the single-record export of a pack record answers 500 `audit_write_failed` (no file, no manifest) when its
  `records.packrecord.viewed` cannot be written; a system job's export writes no viewed row.
- additive (I, fixitems_r6b 7): `POST /requests/{id}/convert-to-incident`: a description cut to the incident field's cap never splits a
  surrogate pair, and `requests.request.converted_to_incident` then carries `what_happened_shortened: true`; a non-person caller's
  `records.regulatedaction.refused` row carries the request's site.
- integrity (J, F1033): `PUT /parts/{id}/sds-use-areas` and `PATCH /parts/{id}/attachments/{attId}/sds-details` need `inventory.edit` on
  ALL sites (as the attachment add and remove routes); a one-site editor gets 403.
- additive (J, fixitems_r6a 3, F1039): `PATCH .../sds-details` keeps `receivedOn` when the key is absent (null or "" clears it) and
  measures the 40-character revision label after trimming.
- integrity (J, fixitems_r6a 4): `PUT /parts/{id}/sds-use-areas` refuses a location node that is not active with the 422 `fields_invalid`
  of an unknown node (a node the part already names stays valid); `GET /parts/{id}/attachments/{attId}/content` records the surface
  `parts_panel` (or `area_list` when asked), never `safety_panel` (the work order route's own).
- integrity (J, fixitems_r6a 2): withdrawing a retention proposal that joined a holder's floor acknowledgment withdraws that acknowledgment
  too, unless another pending proposal still names it.
- new enumeration value (J, fixitems_r6a 5): a pack switch-on answers 409 `pack_review_template_code_taken` (`templateCode`, `packCode`)
  when one of the pack's review template codes is held by another template of the organization (the switch is not applied).
- additive (K, fixitems_r5c 4): `GET /lockout-records/skipped-steps` applies each site's local date range in the query (no step in range is
  pushed out of the cap by steps just outside it).
- integrity (L, DR-11, F1040): `GET /lockout-records/{id}/people` and `GET /pack-records/{id}/people` need a write right on the record type
  at the record's site (`pack_records.edit`, `create` or `sign`); a view-only reader or an external account gets the unknown-id 404.
- additive (L, F1036): the three people reads (`/lockout-records/{id}/people`, `/pack-records/{id}/people`, `/pack-records/people`) list
  people whose role at the site comes through a live team membership, answer `truncated` (true when the cap of 1000 cut the list), and the
  two record reads always list the active people already named on the record.
- additive (L, fixitems_r5b 4): a close requirement's `message` replaces `{label}` and `{code}` (and `{slot}`) in one pass; the 409
  `close_requirements_open` `codes` array is not only entry codes: a `slots_signed` item's code is `slot:n`.
- integrity (L, fixitems_r5b 5): a review task's `recordLabel` is the pack record's title only for a caller who may open the record
  (type visibility and `pack_records.view` at its site); otherwise null.

## Run 12 (Pack A Safety) - R6b fixes from the R6 runtime validation (R6-D1 to R6-D5, O-1, O-2; rulings F1016 to F1019)

- additive (R6-D1): a `slots_signed` close requirement that carries a `message` names its open slot by that message (`{slot}` and `{label}`
  replaced) in the 409 `close_requirements_open` `items` and `detail`; without a message the item stays "Slot {n} ({label}) is not signed."
  The shipped incident's close now reads "The incident needs its approval signature before it closes."
- additive (R6-D2, F1016): `GET /pack-records/{id}` and `GET /pack-records/{id}/effective` carry `ownerView` (true only when the caller reads
  the record as its creator through the owner-visible exception alone; the type is hidden from them) and `statusLabel` (the label of the
  record's status in its type's status list). Nothing is widened: an owner view's answer carries an empty `signatures` list, and its slot,
  signature, pending signer, entry, link, retention and people reads stay the unknown-id 404.
- additive (R6-D3, F1017): `GET /pack-records/people?siteId=&recordType=` answers `{ items: [{ id, name }] }`, the active people at the site
  (a live role assignment covering it), to a caller holding `pack_records.create` or `pack_records.edit` at that site; any other caller,
  site or organization gets the unknown-site 404, an unknown or hidden type the unknown-type 404. `GET /pack-records/{id}/people` answers the
  same shape for the record's site to a caller its detail rule lets read the record (the unknown-id 404 otherwise). Id and name only, no
  users.view needed, no audit row. The generic pack record screens read their person fields from these, never from `GET /users`.
- additive (R6-D4, F1018): `GET /records/record-types/{code}/signature-levels` answers 200 `{ items }` (the levels, or an empty list) for a
  pack-coded record type of any table while its pack is on (the pack permit types of `app.work_order_permit` included); the level writes
  (`POST .../signature-levels`, `.../approve`) are unchanged. A type hidden from the caller still answers the unknown-type 404, and
  `GET /records/record-types` now leaves a pack type hidden from the caller out (as `GET /pack-records/types` does), so every pack-coded
  type it lists answers its levels.
- additive (O-1): the incident a request converts to is titled "Incident from " and the reference as the request screens print it, an
  8-character code grouped XXXX-XXXX (with the dash), so the incident list search by the printed reference finds it.

## Run 12 (Pack A Safety) - R6 screens: reads the screens need (Developer fork F1006)

- additive: a layout field of kind `list` on `GET /pack-records/types` and on a single-record answer (`GET /pack-records/{id}` and the write
  answers) carries `values` `[{code, label, active}]`: the organization's values of the config list the field names, in the list's order. A
  person who writes the record needs no configuration.view to choose a value; a deactivated value stays named (active false) so a record
  that holds it shows its label.
- additive: `GET /parts/{id}/context` carries `sdsUseAreas` `[{id, name}]` (SAF-64), the areas the chemical is recorded as used in, so a
  change through `PUT /parts/{id}/sds-use-areas` starts from the recorded set.
- additive (SAF-67, S21): `GET /requests/{id}` carries `convertedIncidentId` only for a staff reader who sees that incident by the pack
  record detail rule (site view and the incident visibility rule); the requester and every other reader get no such field (absent, not null).

## Run 12 (Pack A Safety) - R6 part B foundation (incidents and their privacy: SAF-11, SAF-65; M130)

- additive: shipped Safety content `safety_incidents` (content version 2): record type `safety_incident` on the generic `/pack-records`
  routes (regulated; statuses open, investigating, closed; closes only after its slot 1 approval, `close_requirements_open` otherwise; seals
  on close), the config lists `safety_incident_type` and `safety_incident_severity`, the notification types `safety_incident_reported` and
  `safety_incident_assigned`, the visibility rule and the Safety and compliance page tiles. Structure only. `safety_energy_control` content
  version 9: the Safety Coordinator template carries `default_page` `safety_compliance` and gains `reports.view` only (Developer ruling
  F1004: the dashboard tile of expiring certifications and training is a count at the viewer's reports.view sites; its list keeps requiring
  qualifications.view). Content versions 8 (energy) and 1 (incidents) were never released; they were replaced because an unreleased
  version cannot change in place.
- additive: a layout field of kind `list` takes a code of an active value of the organization's config list named by the field (`GET
  /config/lists` items carry the list's values; the list is created at the pack switch-on); another value answers 422 `fields_invalid`
  "{field} must be one of the active values"; a record that already holds a value that is later deactivated keeps it. A `detail_only` text
  field over its cap answers 422 `fields_invalid` "{field} allows up to {max} characters".
- integrity (SAF-65, F538, F907): a record type restricted by a visibility rule (the incident: the Safety Coordinator template and the
  Supervisor/Approver role) answers the unknown-id 404 on `GET /pack-records/{id}`, lists, search and exports to everyone else, the
  Administrator included; the creator of a record of an owner-visible type reads, lists and searches their own records only. A visibility
  rule may name a role template (every instance of it) as well as a role.
- integrity (SAF-65 K-PRV2): `GET /pack-records` rows never carry a layout's `detail_only` fields (for every viewer); the detail read does.
- integrity (SAF-65 AC3, AC5): `GET /pack-records/{id}` and `/effective` of a record of a type with read auditing (`safety_incident`) by
  anyone but its creator write `records.packrecord.viewed` (via ui) in the read; when that row cannot be written the read answers 500
  `audit_write_failed` with no record body. The single-record export of such a record writes it too (via export).
- integrity (SAF-65 AC4): the audit viewer leaves out the events of a rule-restricted record at a site outside the viewer's
  pack_records.view sites, even for a viewer who passes the rule.
- additive (SAF-11 AC3): `GET /reports/operations` shows a viewer of the incident type the tile "Open incidents" (the count of open incidents
  the viewer may see) in place of the stopgap list tile, which everyone else keeps under its new title "Safety concerns open".
- new enumeration value (SAF-67, F530): request status `converted_to_incident` (staff label "Converted to incident", requester label
  "Under review"); written only by the conversion to an incident.

## Run 12 (Pack A Safety) - R6 part B: investigation and the field report (SAF-66, SAF-67)

- additive (SAF-66 AC1, F920): `POST /pack-records/{id}/corrective-work-orders` `{title, description?, priorityId, assetId?, dueOn?,
  locationId?}` (X-Client-Operation-Id required) answers 201 `{workOrderId, workOrderNumber, linkId}` (a replay 200 with the same ids): a
  corrective work order (type Corrective, source `follow_up`, Draft, due on dueOn) and the record's link (kind `work_order`) in one
  transaction. A person only (403 `regulated_action_person_only`, one `records.regulatedaction.refused`); needs pack_records.edit at the
  record's site and work_orders.create at the order's location; a hidden, out-of-site, unknown or other organization's record answers the
  unknown-id 404.
- additive (SAF-67, F530, F921): `POST /requests/{id}/convert-to-incident` `{incidentType, severity?, occurredAt?}` (X-Client-Operation-Id
  required) answers 201 `{requestId, incidentId}` (a replay 200): a `safety_incident` at the request's site, location and asset
  (occurred_at the submission time unless given, what_happened the request description), the request `converted_to_incident` with its text,
  history and attachments kept, `requests.request.converted_to_incident` in the same transaction. Refusals: 422
  `request_not_safety_concern`, 409 `request_already_converted` "This request has already been converted.", 403 without requests.triage and
  pack_records.create at the request's site, 403 `regulated_action_person_only` for any non-person caller.
- integrity (SAF-67 AC6): `POST /requests/{id}/convert` locks the request row before deciding; a request converted to an incident answers
  the existing 409 `already_converted` there (F921).
- additive (SAF-66 AC3, F544): an incident's layout follow-ups run at create, link add and status change, once each: an unauthorized
  permit-space entry linked to a permit links that permit (role `incident`) to the site's open permit program review record; a near miss,
  property damage or injury on a powered industrial truck opens one truck operator refresher review task on the incident. `GET
  /permits/review-list` rows gain `listedForIncidents` and `listedBecause` `incident` for a caller who may see the incident (everyone else
  reads the row as before).
- integrity (F543): the exception claim warning dates an incident by the site-local date of its `occurred_at`.
- integrity (Developer ruling F980): `POST /pack-records/{id}/corrective-work-orders` on a CLOSED (sealed) record answers 409
  `record_sealed` (a closed incident takes addenda only) with one `records.regulatedaction.refused` row (reason `record_sealed`); no work
  order and no link are written. The generic R1 pack record link route is unchanged.

## Run 12 (Pack A Safety) - R6 part B: audit packets for pack records (SAF-69)

- additive (SAF-69, S24, F531): `POST /exports {kind: "record_packet"}` `entityType` takes five more kinds: `procedure` (entityId the
  procedure document), `pack_record`, `permit` (the work order permit), `certification` (the certifying pack record, F918) and
  `asset_safety` (the asset). They need records.export AT THE RECORD'S SITE and reports.export; a record outside the requester's sites, an
  unknown id and another organization's id answer the same 404 and queue nothing. The ZIP keeps the RPT-17 layout with the parts:
  procedure `revisions` (approver, approved_at), `inspections`, `certificates`, `training`, `pinning_work_orders`, `lockout_records`,
  `incidents`, `audit_trail`; pack_record `entries`, `addenda`, `signatures`, `links`; permit `permit`, `post_sign_entries`, `signatures`,
  `linked_permits`, `work_orders`; certification `inspection_records`, `asset`, `signatures`; asset_safety `procedures`, `exception_claims`,
  `inspections`, `certifications`, `incidents`. `GET /reports/packets` labels them (title, permit number, asset tag).
- integrity (SAF-69 AC2, SAF-65): a requester without the incident view gets no `incidents` part and no incident in any part or in the
  audit trail (pack records of types hidden from them, and their children, are left out); a record of a read-audited type the requester did
  not create writes `records.packrecord.viewed` (via `packet`, `packet_id`) with the request.
- integrity (SAF-69 AC6, F916): for the five kinds `reporting.packet.created` (record_type, record_id) is written with the request in the
  job's transaction (a refused row answers 500 `audit_write_failed` and queues nothing) and not again at assembly. The work order, asset and
  PM schedule kinds are unchanged (records.export on all sites, 403 `packet_needs_all_sites`).
- changed message: any other `entityType` answers 422 `packet_record_unsupported` "A record packet covers only these kinds: work_order,
  asset, pm_schedule, procedure, pack_record, permit, certification, asset_safety."
- integrity (Developer ruling F991): the assembly of a packet of the five kinds writes `reporting.packet.assembled` (entity the job;
  record_type, record_id, file_count, bytes, packet_sha256) with the job's completion (a refused row fails the job and stores no file);
  `reporting.packet.created` stays the one written at the request.

## Run 12 (Pack A Safety) - R6 part B: the safety and compliance dashboard page (SAF-70)

- additive (SAF-70, S22, D12): `GET /reports/dashboards/home` answers the pack page `safety_compliance` (DashboardView gains `pageCode`;
  kind `pack_page`, no id, no actions) for a person holding a live Safety Coordinator template assignment and no personal home copy; every
  other person keeps their baseline role default, and ending the assignment restores it. Tiles in order: Procedure inspections due
  (`safety.inspections_overdue`), Machines without an approved procedure, Permits open or expired (`permit_board`, `settings.expired` the
  expired count), Open lockouts, Trucks and cranes out of service, Crane certifications overdue, Certifications and training expiring, Open
  incidents, then Procedure inspections due soon, Open inspection deviations, Responsibility reviews pending. Each figure is computed live
  over the viewer's sites from its own source (the lockout inspection register, the no-procedure list, the permits, the records of a type
  by status, the assets of a class by status, the current derived valid-through dates, the qualifications expiring within the window). A
  tile whose source no pack on registers reads `notice` "Not set up" with no `value` (never 0); a tile whose source verb the viewer lacks,
  or over a record type hidden from them (the incidents for a non-viewer), is left out. Every tile has a `link`.
- additive (SAF-70 AC6): shipped `dashboard_tiles` items carry `measure` (the generic figure: kind and its parameters) and `link`
  (energy control content version 8, incidents content version 1). The Safety Coordinator template (energy control content version 8)
  also grants reports.view and qualifications.view (its page and the safety training screens).
- additive (SAF-70 AC6, K-RPT9): switching a pack on writes `reporting.dashboardtile.registered` and
  `reporting.reportdefinition.registered` once per code, organization and content version, in the switch's transaction (a refused row
  answers the switch's error and switches nothing on).
- additive (SAF-70 AC6, F917): RPT-16 `cmp_lockout_inspections` gains the column `machine` "Machine" (the names of the assets the procedure
  covers). `GET /reports/{code}/rows` and `GET /reports/{code}/export.csv` serve the compliance report codes (`cmp_*`) with the same gate as
  `GET /reports/compliance/{code}`; the CSV writes `reporting.export.created` (report code, row count, format csv).
- changed (SAF-70 AC4, F996): the role-default tile `my_qualifications_expiring` (the viewer's own qualifications) needs reports.view only, so
  the Technician default shows it (a person reads their own qualifications without qualifications.view).

## Run 12 (Pack A Safety) - R6 part A (PPE, SDS, retention, no automation: SAF-07, SAF-62, SAF-64, SAF-68, SAF-71)

- additive: shipped Safety content `safety_ppe` (content version 1): record types `ppe_hazard_assessment` and `ppe_training` on the generic
  `/pack-records` routes (regulated, lock on the final signature, slot 1), the review templates `ppe_reassessment` and `ppe_retraining` and
  the organization rule set `safety.ppe` (no value shipped: `ppe_reassess_months` is customer policy). Structure only.
- additive: a layout field marked `must_be_true` answered other than "true" at the final signature answers 422 `required_fields_missing`
  naming it; a layout `title_default` names a record created without a title.
- additive: `GET /pack-records/{id}` of a record whose layout has an interval follow-up shows the follow-up's due date in its result field
  (`reassess_by`) or, when the organization value is not set, `followUpNotes` with the layout's text; the follow-up task is opened when the
  record locks (`records.packfollowup.created`) and reminded at its lead days.
- additive: `GET /pack-records/{id}/retention` (pack_records.view) answers `{ recordId, recordTypeCode, retainUntil, status, text }`; a type
  without a stated period answers `retainUntil` null and "No period stated by the source; kept until you set one" (F912).
- additive: `POST /reviews/tasks` takes `templateCode`, `triggerCode` and `reason`; a template whose pack item lists trigger codes needs one
  of them and a reason of 10 to 500 characters; the task view carries `triggerCode` and `triggerReason`; a replay of the operation id answers
  200 with the same task. A site outside every reviews right of the caller answers the unknown-site 422 (F914). Completing a review whose
  pack item names `complete_requires` (PPE retraining) without the newer record answers 409 `retraining_record_required`.
- additive: a review task without a due clock shows its due date (`dueLocalDate` from `due_on`).
- additive (SAF-64): `PATCH /parts/{id}/attachments/{attId}/sds-details` (inventory.edit; `{ revisionLabel, receivedOn }`, 422
  `fields_invalid`), `PUT /parts/{id}/sds-use-areas` (inventory.edit; an unknown or other-organization node answers the same 422
  `fields_invalid`; the same set writes nothing), `GET /work-orders/{id}/safety/sds` and `GET /work-orders/{id}/safety/sds/{attId}/content`
  (work_orders.view at the order's site; the current sheet only; "No safety data sheet on file for this chemical" when none),
  `GET /inventory/sds/areas/{id}` and `POST /inventory/sds/areas/{id}/print` (inventory.view). Every sheet read, also through
  `GET /parts/{id}/attachments/{attId}/content` (optional `surface`), writes `inventory.sds.opened` before the bytes are served. The part
  context's attachments carry `revisionLabel` and `receivedOn`. New report `rw_sds_access` through `/reports/{code}/rows` and `export.csv`.
- integrity (SAF-68, F913): `POST /records/retention/acknowledgments` (a holder of retention.acknowledge_floor; otherwise 403
  `retention_acknowledge_forbidden`) records a holder's acknowledgment of a shorter period; for a Safety pack type a proposal below the floor
  with a reason by a proposer without the verb answers 409 `retention_acknowledgment_required` unless a pending holder acknowledgment of the
  same type and period exists (it is joined). Other packs keep the proposer's acknowledgment (PEN-15). Pack permit record types are offered
  by `GET /records/record-types` and the proposal route while their pack is on.

## Run 12 (Pack A Safety) - R6 review fix clusters G and H (fixitems_r5 1-5, fixitems_r4b)

- integrity: `POST /pack-records` checks a layout field marked `requires_verb` at create too: a caller without that verb at the record's
  site who sends the field non-empty (the procedure header's `removal_exception_defined`) is refused 403 and nothing is created (F881). A
  new procedure revision's header still copies the approved header's values.
- integrity: `POST /pack-records/{id}/status` on a closed regulated record of any regulated type answers 409 `record_sealed_regulated`
  (the closed regulated record is sealed); a closed record of a type that is not regulated answers 409 `record_sealed` (F882). Both codes
  are named in the API document.
- integrity: `GET /lockout-records/open` and `GET /lockout-records/skipped-steps` keep the newest records when more than 1000 exist; the
  skipped-steps date range is applied before the cap. The lists still read oldest first.
- integrity: `POST /assets/{id}/status`: an asset at a site the caller cannot see answers the unknown-id 404 for every actor, with no
  audit row (F880); the person-only refusal (403 `regulated_action_person_only`) applies to visible assets only.
- integrity: `POST /packs/{id}/notices/confirm` without `siteId` (organization-wide) and `POST /packs/{id}/switch` at organization scope
  need `configuration.edit` at all sites; a one-site administrator is refused 403 (F883).
- integrity: a lockout device removal by another person succeeds when the follow-up review template is missing, retired or without the
  pack record subject kind; no review task is created then.

## Run 12 (Pack A Safety) - R5b fix slice (R5 runtime validation defects R5-D1, R5-D4, observation O-1)

- additive: `GET /lockout-records/{id}/people` (pack_records.view) answers `{ items: [{ id, name }] }`, the active people holding a role at
  the record's site, for the record's person lists (responsible, handover, notices). The record's detail rule applies (another
  organization, another site, another record type or an unknown id: 404 with the unknown-id body). Nothing else about a user is returned
  and no `users.view` is needed (F868).
- integrity: 409 `close_requirements_open` names each open item in words (`items`, and the `detail` sentence) from the layout's code labels
  and messages (for example "Work area inspected is not recorded."); the codes the items concern are listed apart in `codes` (for example
  `area_inspected`, a device identifier). Shipped Safety content version 5 (energy control): the lockout step entry kind gains
  `code_labels`, its step close requirements gain `message`.
- additive: review tasks (`GET /reviews/tasks`, `GET /reviews/tasks/{id}`) carry `recordLabel`, the title of a pack record subject (null
  for other subjects).

## Run 12 (Pack A Safety) - R5 per-job lockout record (SAF-37 to SAF-44)

- additive: `POST /lockout-records` (pack_records.create; X-Client-Operation-Id) opens a lockout record on a work order (the revision is the
  order's loto pin, else `procedureRevisionId`, else `noProcedureReason` of 10 to 500 characters): 404 for a work order outside the caller's
  sites, 409 `work_order_closed`, 422 `revision_superseded`, `revision_not_approved`, `procedure_required`. `GET /lockout-records/{id}`,
  `GET /lockout-records/open?siteId=` and `GET /lockout-records/skipped-steps?siteId=&from=&to=` (pack_records.view; a siteId outside the
  caller's sites is 404).
- additive: the entry routes of a lockout record (pack_records.edit; X-Client-Operation-Id): `POST .../devices` (422 `entry_actor_is_caller`),
  `.../devices/{entryId}/remove` (403 `removal_by_applier_only`, 409 `entry_already_removed`), `.../devices/{entryId}/remove-by-other`
  (pack_records.approve, 409 `removal_exception_not_defined`, 422 `fields_invalid` naming the fact), `.../steps` (422 `skip_reason_required`,
  `fields_invalid`), `.../notifications`, `.../participants`, `.../participants/{entryId}/leave` (409 `participant_has_applied_device`),
  `.../responsible`, `.../handover` (403 `not_the_current_responsible`, `not_the_incoming_employee`; 409 `handover_same_person`,
  `no_handover_pending`). Each answers the entry with `warnings[]` (never a block). A closed record answers 409 `record_sealed`.
- additive: `POST /procedure-exchanges` (pack_records.create; 422 `fields_invalid`) and `GET /procedure-exchanges/{id}` (with its signatures).
- integrity: `POST /pack-records/{id}/status` to a closing status runs the layout's close requirements (data): 409 `close_requirements_open`
  with `items` (for example "Device T-044 is still applied.", "Slot 2 (contractor acknowledged) is not signed."). A closed regulated record
  moved out of its closing status answers 409 `record_sealed_regulated` (was `record_sealed`).
- integrity: the generic entry routes (`POST /pack-records/{id}/entries`, `PATCH .../entries/{entryId}/status`) refuse an entry kind kept by
  its own routes (layout `dedicated_route`): 409 `entry_dedicated_route`.
- integrity: a pack record field marked `requires_verb` in its layout (the procedure header's `removal_exception_defined`, approve) is changed
  only by a holder of that verb at the record's site (403).
- additive: escalated copies of a notice about a pack record show the record only to a target who views pack records at the record's site
  and whose visibility rules do not hide its type.
- integrity: the person-only guard also covers a manual return to service (`POST /assets/{id}/status` to `in_service`) from an out-of-service
  episode that began idle (403 `regulated_action_person_only`, F836).
- additive: shipped Safety content version 4 (energy control): record types `lockout_record` and `procedure_exchange` with their layouts,
  slots, the notification types `lockout_open_at_completion`, `lockout_no_responsible`, `lockout_removed_by_other`, the review template
  `lockout_removed_by_other_review`, the use listener `safety.proc_inspection_use_lockout` (lockout_record_opened) and the header layout 4
  with `removal_exception_defined`.

## Run 12 (Pack A Safety) - review fix clusters E (fixitems_r4) and F (fixitems_r3b)

- integrity: an asset that was standby or mothballed and then put out of service keeps its idle period: its return to service by any path
  (`POST /assets/{id}/status` to `in_service`, `POST /work-orders/{id}/return-to-service`, the verify-and-close, the remote verify and the
  self-certification) runs the idle tiers counted from the original idle date (409 `return_to_service_inspection_required` with
  `missingTiers`); `GET /assets/{id}/return-readiness` answers the idle date and the required tiers for such an asset too.
- integrity: `POST /assets/{id}/status` between standby and mothballed (or from an episode that began idle) without `idleSince` keeps the
  stored idle date (was reset to today); an earlier date is taken as entered, a later one is refused 422 `idle_since_after_current`.
- additive: completing a review whose training record is class scoped when the record names no asset (or an asset that is not there) is
  refused 422 `training_scope_missing` (no unscoped training record; the task stays open).
- additive: recording `skipped` on a work order step whose pack step says `skippable` false is refused 422 `step_not_skippable`.
- additive (schema M127): materialized pack asset classes and checklist templates carry their pack item code; a renamed pack class keeps its
  return-to-service gate and a licensee class later given the pack class's name carries none. A half-created pack template (no published
  version) is completed at the next switch-on.
- integrity: the compliance catalog's declared reports of a switch without a pinned content version read the latest version in force at the
  switch's site (never a future-dated one).
- additive: creating a `procedure_inspection_marker` at another site than its procedure's is refused 422 `marker_site_mismatch`; the
  inspection's 422 `inspection_site_mismatch` also applies to a procedure without a header (the document's register site).
- integrity: `GET /pack-records/{id}` `eligibleInspectorsApplicable` is true exactly for the record type the eligible-inspectors read serves
  (the lockout inspection), false for every other type.

## Run 12 (Pack A Safety) - R4 equipment and operators (SAF-36, SAF-09, SAF-57 to SAF-61, SAF-05)

- additive: the shipped Safety content gains the family file `safety_equipment` (structure only, starter marked): asset classes (powered
  industrial truck, overhead crane, crane hook, crane hoist chain), checklist templates (the three-item truck pre-use starter with on_fail
  out_of_service, crane initial, frequent and periodic tier templates, hook and chain monthly, the crane return confirmation auto-attached to
  crane orders), PM definitions (the per-shift pre-use variant shipped inactive, the event-driven crane initial inspection on `asset_created`
  and `asset_altered`, the regulated crane standby PM with its hard maximum as data), the Truck operator (evaluation cap and reminder lead as
  data with a source), Authorized repairer (on the flag `safety.authorized_repair_only`, warn at assignment) and Designated person (on the crane
  class, block at signing) requirements, the rule sets `assets.idle_inspection` and `scheduling.pm_basis`, the record types
  `crane_component_certification` (regulated, locks on signing, the item identifier prefilled from the asset's serial number and required at
  certify) and `truck_operator_refresher_trigger`, and the refresher review template. The manifest keys `asset_classes`,
  `checklist_templates` and `pm_definitions` have handlers; their organization rows are written at switch-on.
- new enumeration value: checklist step `onFail` and `onOutOfRange` accept `out_of_service`: the failed item or the reading out of range makes
  the follow-up order and sets the asset out of service in the same transaction (status event source `inspection` or `step_limit`; the pre-use
  check: `preuse`), audited `assets.outofservice.set_by_check`.
- additive: `POST /scheduling/inspections/preuse/{cycleId}/submit` refuses a pass on an out-of-service asset 409 `asset_out_of_service`
  ("OUT OF SERVICE: <reason>. ..."); a second, different check of the same use day keeps 409 `ins_invalid_transition` with the text "A check
  was already submitted for this use day". `GET /scan/resolve` adds `outOfServiceReason` and `outOfServiceSince`.
- additive: `POST /assets/{id}/status` takes `idleSince` (site-local date) on a move to standby or mothballed (default today; 422
  `idle_since_in_future`); a return out of standby or mothballed passes the return-to-service gate (409 `return_to_service_inspection_required`
  with `missingTiers`); the idle date and the return out of idle are a person's (403 `regulated_action_person_only`).
- additive: `GET /assets/{id}/return-readiness` (assets.view) answers `{assetId, status, idleSince, requiredTiers, presentTiers[{tier,
  inspectionId, performedOn}], missingTiers, confirmations[{label, passed}], missingConfirmations, ready}`.
- additive: `POST /assets/{id}/altered` (assets.edit) `{alteredOn, note}` records an alteration (`assets.asset.altered_recorded`); the asset
  detail adds `initialInspectionPending`.
- additive: `POST /work-orders/{id}/return-to-service` runs the gate: 409 `return_confirmation_incomplete` (`missingConfirmations`) and 409
  `qualification_required` (`unqualified`: a doer or the signer without a block-at-signing qualification of the asset's class or flags); a
  non-person caller is 403 `regulated_action_person_only` (was a plain 403).
- additive: `POST /custody/check-out` takes `acknowledgmentReason`; a holder without a current qualification a requirement of the class names
  at check-out gets 409 `qualification_warning` (`warnings`), never a block.
- additive: qualifications take `evaluatedOn`; under a type with a maximum validity the save needs it (422 `evaluated_on_required`), the
  expiry defaults to the evaluation plus the cap and a later one is refused 422 `qualification_validity_exceeds_maximum`.
- additive: PM schedules take `basisKind` (`manufacturer_recommendation`, `recognized_good_practice`, `operating_experience`) and `basisNote`;
  422 `basis_required`, `basis_note_required`, `basis_invalid`. A PM asset target that is unknown or outside the caller's sites answers the
  unknown-asset 404 (was a 422 field error).
- additive: the clock and PM event allow-lists gain `asset_created`, `asset_altered`, `pack_record_created`.
- integrity (R4b, F808): `GET /scheduling/pm/{id}` returns `basisKind` and `basisNote`; `PUT /scheduling/pm/{id}` and
  `POST /scheduling/pm/{id}/proposals` keep the stored basis when the schedule leaves a basis key out (an explicit null clears it, or is
  refused 422 `basis_required` where the basis is required). `GET /qualifications/{id}` and `GET /users/{id}/qualifications` return
  `evaluatedOn`; `GET /qualification-types` returns `maxValidityMonths` and `maxValidityCitation`; `PUT /qualifications/{id}` keeps the
  stored `evaluatedOn` when the key is left out (an explicit null under a capped type stays 422 `evaluated_on_required`).

## Run 12 (Pack A Safety) - R3 periodic inspection of energy control procedures (SAF-25 to SAF-33; F739)

- additive: the energy control pack content version 3 ships the record types `lockout_inspection` (regulated, locks on signing, closing
  status `locked` labelled Certified) and `procedure_inspection_marker`, the clock template `safety.proc_inspection`, the review task
  templates `safety.proc_inspection_first`, `safety.proc_inspection_use`, `safety.deviation_retraining`, the inspector qualification
  requirement (slot 2, block), layout 3 of `energy_control_procedure` (isolation point field `method` lock or tag), the compliance report
  `cmp_lockout_inspections` "Lockout inspection certificates" (source pack_review_register), four tiles and three notification types
  (`inspection_due`, `inspection_overdue`, `no_eligible_inspector`). The manifest keys `clock_templates` and `review_task_templates` have
  handlers: a regulated clock template without a hard maximum, citation or effective date is refused (`clock_template_invalid`); a report
  definition naming an unregistered source is refused (`report_definition_invalid`).
- additive: `POST /pack-records` of a lockout_inspection stamps the revision in force on the inspection date (link document_revision), seeds the
  slot 1 roster and derives `uses_tagout` and `full_protection_prompt`; an inspection dated after the site's today answers 422 `fields_invalid`
  "Date of inspection cannot be in the future."; a `performed_by` of the procedure-user set or without the inspector qualification answers 409
  `inspector_not_eligible` (`reason_set`).
- additive: `POST /pack-records/{id}/signatures` separation refusals name `reason_set` (`authorized_employee`, `work_order_assignee_12m`,
  `lockout_applicant`); a slot rule with `allow_after_lock` takes its roster's acknowledgment after the lock; the final signature also checks
  the layout's `required_when` fields and entry kinds (422 `required_fields_missing`); the excluded set `record_creator` refuses the
  record's creator (marker approval).
- additive: `GET /pack-records/{id}/eligible-inspectors` (pack_records.view) answers `{items[{userId, name}], count, excluded}`; excluded
  (`{userId, name, reasonSet}`) only for pack_records.edit holders.
- additive: `POST /pack-records/{id}/deviations` `{description, category, employee}`, `POST .../deviations/{entryId}/follow-up`
  `{kind work_order | retraining, assigneeUserId}` answering `{entryId, kind, workOrderId, reviewTaskId, linkId}`, `POST
  .../deviations/{entryId}/resolve` `{outcome closed | accepted, reason}` (accepted needs pack_records.approve; 409
  `deviation_already_resolved`; 422 `reason_required`). The events are the generic entry and link events (F504).
- additive: `GET /pack-records/{id}/certificate` (pack_records.view) answers the certificate of a certified inspection (409
  `record_not_certified` before) and writes `records.inspection.certificate_printed`.
- additive: review task views add `assigneeRoleTemplate`, `assigneeUserId`, `triggeredByEvent`, `triggeredByRef`; review template views
  add `assigneeRoleTemplate` and `renewsOnComplete` (`assigneeRoleId` may be null for a pack template). A task assigned to a role template is
  listed and completed by the holders of a role made from it at the task's site; a per-person task by its assignee. Completing a renewing
  review by hand answers 409 (the certified inspection completes it).
- additive: the clock and PM event allow-lists gain `document_revision_approved`, `lockout_record_opened`, `work_order_pinned`.
- integrity (F535, S11): `cmp_clock_breaches`, the dataset `ds_clock_breaches` and the KPI `cmp.clock_breaches` read review-task clocks on
  pack records too (left join, site `coalesce(work order site, pack record site)`); rows add `subjectKind` and `subjectLabel`.
- additive (R3b, SAF-26, spec R3 3.3): `POST /pack-records` and `PATCH /pack-records/{id}` of a record whose layout names
  `user_ref_requires_verb` (`field`, `verb`, `code`, `message`; pack data, validated by the loader) refuse a named person without that
  pack_records verb at the record's site with 422 and the layout's code: a `procedure_inspection_marker` whose `approver` lacks
  `pack_records.approve` at the site answers 422 `marker_approver_not_permitted`; nothing is saved. An edit re-judges the field only when
  its value changes. A person of another organization still answers the unknown-reference body (422 `fields_invalid`).
- integrity (R3b, F741, F743, RPT-08): `cmp.clock_breaches` gains the nullable parameter `clock_subjects` (`work_order`, `review_task`;
  `work_order` always included). The calculator counts what the version in force names: absent (every version stored before R3) = work
  order clocks only with the pre-R3 text; `[work_order, review_task]` also counts review task clocks on pack records, and its text names
  the clocks counted (a permit's minimum-wait clock is not counted). A new organization's version 1 carries the new definition. An
  organization provisioned earlier gets version 2 at the release upgrade as a DRAFT (created by the system actor, effective the start of
  the next month) that a person approves, rejects or withdraws through the existing KPI version routes; version 1 stays in force until
  then. Values keep the version in force at their period end.

## Run 12 (Pack A Safety) - review fixes (fixitems r1c, r1b, r2)

- integrity (r1c item 1): `POST /role-templates/{code}/instances` runs the grant ceiling for the template's permissions at the target site
  (users.administer and roles.administer there, and every non-template-only permission granted); otherwise 403, nothing written.
- additive (r1c item 3): approving a headerless (legacy) procedure revision through `POST /documents/{id}/revisions/{n}/approve` answers 409
  `procedure_revision_no_header` (was `procedure_use_procedure_routes`).
- additive (r1b item (a), F736): a field hide rule (`POST /visibility-rules`, subjectKind field) may name a field of the record type's entry kinds;
  the procedure read, print answer and PDF export mask the entries' fields by the same hidden set.
- additive (r2 item 5): a start whose `permitCachedAt` is after its `occurredAt` or after the server clock answers 422 `permit_cached_at_invalid`.
- additive (r2 item 6): a cancel whose at-cancel entries carry the anchor field when it is recorded, or twice, answers 409 `anchor_already_set`.
- additive (r2 item 7): a cancel naming the same child permit in two `childDecisions` answers 422 `child_decision_duplicate` (`childPermitId`).
- integrity (r2 item 4): `GET /permits` orders and pages every open permit (no read cap); the review list and reminder sweep read every permit.
- additive (r2b item 1, F757): the `permit_cached_at_invalid` bound against the start's `occurredAt` allows the device clock-skew tolerance of
  `occurredAt` (refused only when `permitCachedAt` is more than that tolerance after `occurredAt`); the bound against the server clock is strict.
- additive (R2 delta): `GET /signature-policy?subjectType=work_order_permit&subjectId=..&slotNo=n` with n not a signer slot of the permit's
  version answers 422 `slot_no_invalid` (another organization's permit is the unknown-id 404 first).

## Run 12 (Pack A Safety) - review fixes cluster D (fixitems r3; F759; O-1)

- integrity (r3 item 1): `cmp_clock_breaches` and the `ds_clock_breaches` dataset (RW-CM-03) list a review-task clock on a pack record, and
  count it in the summary, only for a caller with pack_records.view at the record's site whose record type is not hidden from them.
- integrity (r3 item 2): `cmp_lockout_inspections` reads inspections, markers and open deviations only at the caller's sites and the requested
  site; a row takes them only from its own site.
- additive (r3 item 3): a second follow-up of the same kind on one deviation answers 409 `deviation_followup_exists` and creates nothing; the
  corrective work order's id is the deviation entry's id.
- integrity (r3 items 4, 5): the procedure-user set counts a pin only at the inspection's site inside the 12-month window; the early-warning
  coordinators are the role assignments in force (effective from now or earlier, not ended).
- integrity (r3 item 6): a pack tile or report definition code with any character other than a dot after the family is refused.
- additive (r3 item 7): the procedure of an inspection cannot be set or changed after it is opened (422 `fields_invalid`); an `occurred_at` edit
  that moves the inspection under another procedure revision answers 409 `inspection_revision_changed`; only the slot 1 approval activates a
  marker.
- additive (F759): creating a lockout inspection at a site other than its procedure's site answers 422 `inspection_site_mismatch`; nothing is
  written.
- additive (O-1): `GET /pack-records/{id}` carries `eligibleInspectorsApplicable` (true when a slot of the type excludes the procedure-user set
  or the type has a qualification requirement); the web detail asks `GET /pack-records/{id}/eligible-inspectors` only when it is true.

## Run 12 (Pack A Safety) - R2c permit board, program review, offline start (SAF-49, SAF-52, SAF-53; F683, F684)

- additive: `GET /permits?siteId&status&templateId&subjectKind&cursor` (work_orders.view) answers `{items, nextCursor}`, one board row per
  open permit (pending, current, expired-not-cancelled) of the caller's sites: `id, permitNumber, permitTemplateId, templateName,
  templateCode, versionNo, subjectKind, subjectId, subjectName, workOrderId, siteId, supervisorUserId, supervisorName, status, boardState
  (pending, current, expiring, past_end_not_cancelled, parent_cancelled_child_open), issuedAt, expiresAt, expiresAtLocal, minutesLeft,
  entrantsCount, openChildren`; past the end first, then the least time left. A siteId outside the caller's sites answers the unknown-permit 404.
- additive: `GET /permits/review-list?siteId&templateId&from&to&needsReview` (reports.view, the same 404 rule) answers `{items}` of
  `PermitReviewListRow` (listedBecause problems or by_date, reviewedIn*, reviewDue).
- additive: `GET /permits/status` items add `offlineAllowed` and `stalenessMinutes` (the version's limit, else the organization rule).
- additive: `POST /work-orders/{id}/transitions` takes `permitCachedAt` and `offlineReason` (a start judged offline on the device's cached
  permit list: audited per permit, flagged and told to the site supervisors when a permit was cancelled or expired meanwhile or the cache was
  older than the version's limit; the start is applied, never discarded).
- additive: saving a permit template version (draft or update) that allows offline starts on a legally required template without its
  reason answers 422 `offline_reason_required`.
- additive: a record-level signature of a pack record whose layout names `signing_requires_links` without such an open link answers 422 with
  the layout's code (`review_needs_permits` for permit_program_review); a layout naming `signature_meanings` refuses another meaning 422
  `fields_invalid`.
- additive: the compliance report `cmp_permit_register` is available (rows) while a pack declaring it is on; otherwise "Not set up" as before.
- additive: the dashboard list tile `permit_board` (link `/permits`); new notification variants `permit_expiry`, `permit_program_review_due`,
  `permit_offline_start`, `permit_offline_start_invalid` (manifest of safety_permits).
- integrity (F683): a pack permit template's permit is stamped at its cancel by the template's own retention record type
  (`<pack>_permit_<template>`, pack_default policy of the version period); no organization override row is created by the system.

## Run 12 (Pack A Safety) - R2b permit engine (SAF-01, SAF-47, SAF-48, SAF-50, SAF-51)

- additive: permit template versions carry `effectiveFrom`, `anchorField`, `minWaitCondition`, `cancelSignerRole`, `durationRequired`,
  `offlineStartAllowed`, `offlineStalenessMinutes`, `offlineReason`, `retentionDays`, `programReviewMonths`; `fieldsSchema[]` items gain
  `postSign`, `locked`, `requiredWhen`, `roleCode`, `countsEntrants`, `starterLabel` (kinds `datetime` and `person` added) and `signerSlots[]`
  items `roleCode`, `signerField` (omitted when not set). `POST /checklists/permit-template-versions/{id}/publish` takes an optional body
  `{effectiveFrom}` (null: the publish day): a day before it 422 `effective_from_past`; dropping, retyping or un-requiring a locked field of
  the latest published version 422 `permit_locked_field_missing`. `GET /checklists/permit-template-versions/{id}` of a pack template answers
  the unknown-id 404 to a caller who sees no site where the pack is on. `PUT /checklists/permit-templates/{id}` takes the selector trio
  `selectorGroup`, `selectorFlagCode`, `selectorWhenFlag` (all three or none).
- additive: `POST /permits` and `POST /work-orders/{id}/permits` take `templateGroup` (the asset's pack flag picks the template; a version id
  of the other template 422 `permit_mode_selected_by_asset`) and `requestedDurationMinutes` (422 `permit_duration_exceeds_template`; required
  when the version says so); a draft saves with empty required fields (checked at signing: 422 `permit_field_required` naming every empty
  field); a person field names a user holding its role at the site (422 `permit_person_role_missing`). An unknown version id answers 404.
  `PUT /permits/{id}` takes `requestedDurationMinutes` while pending (409 `permit_duration_fixed` after activation).
- additive: slot signing refuses 403 `permit_signer_role_missing` (the slot's role at the site) and 403 `permit_signer_not_named`.
- additive: `POST /permits/{id}/entries` (X-Client-Operation-Id required; a replay answers 200 with the first entry) `{fieldKey, value,
  testerLabel, occurredAt, supersedesEntryId}` answers 201 `{id, fieldKey, entrySeq, value, testerLabel, enteredBy, enteredByName, enteredAt,
  occurredAt, supersedesEntryId}`; 409 `permit_not_current`, 422 `permit_field_invalid`, 409 `anchor_already_set`.
- additive: `POST /permits/{id}/cancel` now requires X-Client-Operation-Id and takes `entries[]`, `childDecisions[{childPermitId, action
  cancel|keep, reason}]` and `overrideReason`; new refusals 403 `permit_cancel_not_authorized`, 422 `override_reason_required`, 422
  `permit_field_required_at_cancel`, 409 `permit_anchor_missing`, 409 `permit_children_open`, 422 `child_decision_invalid`, 409
  `permit_already_closed`; an expired permit is cancelled too (also on a closed work order). `PUT /work-orders/{id}/permits/{permitId}`
  (status cancelled) takes the same `overrideReason`, `childDecisions` and `entries` and gives the same codes.
- additive: `GET /permits/{id}/cancel-preview`, `GET /permits/{id}/print` (audited per print) and `GET /labels/permits/{id}` (QR label SVG,
  target `/permits/{id}`), work_orders.view, the same 404 outside the caller's sites.
- additive: `POST /permits/{id}/links` with `linkKind` `depends_on` refuses a cycle 422 `permit_link_cycle`. `GET /permits/{id}` gains
  `requestedDurationMinutes`, `durationSetBy`, `entries[]`, `children[]`, `cancelAuthorityBasis`, `templateCode`.
- The OpenAPI document is regenerated.

## Run 12 (Pack A Safety) - R1b pack loader, notices and families (SAF-12 to SAF-15)

- additive: `GET /api/v1/packs/notices?siteId=` (signed in): the applicability notices in force at the site for the packs on there
  (`packId, packCode, packName, code, version, effectiveFrom, citation, textStatus, body, statements[{code, text, counselToConfirm}], confirmed`);
  an unknown site, a site outside the caller's sites and a site with no notice in force answer the same unknown-site 404.
- additive: `POST /api/v1/packs/{id}/notices/confirm` (configuration.edit) `{code, version, siteId}`: confirms the notice version in force
  (audited `config.packnotice.confirmed` once; the same confirmation again writes nothing); another version answers 422
  `notice_version_stale`; an unknown pack, a pack off there or a notice code the pack does not have answer the unknown-pack 404.
- additive: `GET /api/v1/packs/active?siteId=` (signed in): `{siteId, items[]}`, the pack codes in force at the site.
- additive: `POST /api/v1/packs/{id}/switch` takes `noticeConfirmations [{code, version}]`. A switch-on of a pack with a notice in force
  without the confirmation answers 422 `notice_confirmation_required` ("Confirm the applicability notice (version N) before turning this
  pack on."), with another version 422 `notice_version_stale`; both bodies carry `notice` (the notice to read). The notice check comes
  before the reason check. A site switch needs configuration.edit at that site (403 otherwise). The 409 `pack_switch_blocked` body keeps
  its message and gains `records_kept`.
- additive: `GET /api/v1/packs/content` versions gain `hashPrefix` (start of the file's SHA-256) and `signedKeyId` (signed import);
  `GET /api/v1/packs/switches` site rows gain `reason` and `changedAt`; `GET /api/v1/pack-records/{id}` gains `layoutVersion`.
- The OpenAPI document is regenerated (three new operations, `ConfirmPackNotice`, `NoticeConfirmation`).

## Run 8 (release 8, native mobile Phase 1b) - K8-136 CSE final review fixes (F1, F2)

- `POST /api/v1/mobile/auth/refresh` (additive): a refusal stays 401. When the caller presented a refresh token that matches a
  stored token of the same device, the problem body now names the two cases where the person or the device is gone:
  `code: "user_deactivated"` or `code: "device_revoked"` (type `urn:wrenchwell:problem:user-deactivated` /
  `...:device-revoked`). Every other refusal (expired or ended session, IP allow-list, an unknown token) is unchanged: type
  `urn:wrenchwell:problem:unauthenticated`, no code. The app hands its unsent entries to the quarantine intake only for
  `user_deactivated`; any other refusal keeps them on the device until the person signs in again.
- `GET /api/v1/mobile/sync/quarantine` (additive): each item gains `replayed` (boolean) - true only for an accepted envelope
  the server replayed through its owning service; an accept of a never-replayed kind (signature, closeout, transition, stock
  issue: re-entered at the office) and every held or rejected item answer false. Stored in `app.sync_quarantine_item.replayed`
  (M210); an item accepted before M210 answers false.
- The OpenAPI document does not change: neither answer is typed in it (regenerated from the scratch build, no diff).

## Run 8 (release 8, native mobile Phase 1b) - K8-130 offline grant signature (MOB-21-AC3)

### integrity - the offline grant is signed with a public key the device verifies

- `tokens.offlineGrant` (every mobile session answer: `POST /api/v1/mobile/auth/sign-in`, `.../mfa/verify`, `.../badge`,
  `.../refresh`) keeps its shape `<seg>.<sig>`, but `seg` is now base64url(JSON `{u, d, o, iat, exp, ph, kid}`) - user id,
  server device row id (`tokens.deviceId`), organization id, issue and expiry (unix seconds), offline period in hours and the
  key id - and `sig` is base64url of an ES256 signature (ECDSA P-256 / SHA-256, IEEE P1363 r||s, 64 bytes) over the ASCII
  bytes of `seg`. Before K8-130 the second part was a server-only Data Protection blob the device could not check.
- `GET /api/v1/mobile/config` (mobile bearer only) gains `grantKey` `{kty: "EC", crv: "P-256", alg: "ES256", kid, x, y}` - the
  installation's grant PUBLIC key (one key per installation, stable `kid`; a later rotation adds a new `kid`). It never
  carries a private member. The app pins it at an online sign-in and reads a grant that does not verify as expired.
- The OpenAPI document does not change: the config response and the session tokens are not typed in it (regenerated, no diff).

## Run 8 (release 8, native mobile Phase 1b) - Gate 4 regression fix K8-124 (PLT-23 AC2)

### integrity - no DELETE verb on /api/v1: two Run 8 routes become POST

PLT-23 AC2 (no API route deletes anything) holds for the Run 8 routes too. Same permission, same answer, same service behaviour:

- `DELETE /api/v1/documents/{id}/offline-mark` is replaced by `POST /api/v1/documents/{id}/offline-mark/retire` (documents.edit;
  answers 200 `{status: "unmarked"}`; the mark is retired, never deleted).
- `DELETE /api/v1/mobile/push/registrations/{id}` is replaced by `POST /api/v1/mobile/push/registrations/{id}/unregister` (mobile
  bearer only; answers 204; the registration is invalidated, never deleted).

Both DELETE routes are removed (they shipped in no release before 8).

## Run 8 (release 8, native mobile Phase 1b) - final W6 pass W6-E backend (K8-116 (3)/(4))

### additive - the quarantine intake records a refusal at apply

`POST /api/v1/mobile/sync/quarantine`: each envelope may carry `applyStatus` (the HTTP status the op was refused with when the
app applied it). `403` is held with `reasonCode` `forbidden` while the device's user and the device are still active; a
deactivated user (`user_deactivated`) and a revoked or wiped device (`device_revoked`) are checked by the server and keep
precedence; any other value, or none, stays `auth_lost`. Envelopes without the field behave as before.

### additive - the device reads its own held entries

NEW `GET /api/v1/mobile/sync/quarantine` (mobile bearer only; 401 without one, and for a web session): `{ items: [ { id, opId,
kind, status, reasonCode, decisionReason, decidedAt, createdAt } ] }` - ONLY the calling device's own items in its organization,
newest first, metadata only (never the body or the path). Every held item (at most 500) plus the items decided in the last 30
days (at most 200); `status` is `held | accepted | rejected`, and the administrator's reason and time appear once decided.

## Run 8 (release 8, native mobile Phase 1b) - Gate 4 mobile pass B backend (K8-114 (4))

### additive - the sync feed carries what the mobile screens sort and send by

- `work_order` rows of `GET /api/v1/mobile/sync/changes`, `POST /api/v1/mobile/sync/fetch` and `GET /api/v1/mobile/sync/manifest`
  gain `scheduledStart` (the order's scheduled start; `null` when the order is unscheduled).
- `detail.meters[]` gains `unitCode` (the unit's code from the Meter unit list) beside `unit` (its label).
- `detail.partLines[].code` is the line's own item reference when no catalogue part is linked (it was `null`); a catalogue line
  still carries the part number.

`GET /api/v1/requests?mine=1` is unchanged: the Operator and Driver role holds `requests.view`, so a badge session already lists
only the operator's own requests (now pinned by an integration test).

## Run 8 (release 8, native mobile Phase 1b) - Gate 4 fix round W6-F (K8-108, K8-109, rulings K8-110)

### integrity - a pre-use check is never recorded before the day it was due

`POST /api/v1/scheduling/inspections/preuse/{cycleId}/submit`: an `occurredAt` earlier than the start of the cycle's own local
due day (the site's time zone) is refused 422 on `occurredAt`, even with a `lateReason`, and nothing is stored (it would back-date
an inspection record). Inside the day the late-entry margin rule is unchanged.

### integrity - a conflict can be raised only on a record the caller can see

`POST /api/v1/mobile/sync/conflicts` on a record at a site where the caller cannot view work orders answers 404, the same answer
as a record that does not exist, and writes nothing (no cross-site existence check, no row against another site's record).

### integrity - a push provider with no sender cannot be enabled, and never reports "sent"

`PUT /api/v1/devices/push-settings` enabling a provider that has no sender set up on this server (`expo`, `fcm_apns`, `cw_relay`
while only the in-process fake is wired) is refused 422 on `provider` with the reason; nothing is proposed. Approving such a proposal
made earlier (`POST .../approve`) is refused the same way. A setting already in force for such a provider sends nothing: each push
ends `dead` and the delivery log says `failed` (`provider_not_configured: ...`), never `sent`; the notice still goes by its other
channels. Disabling push is unchanged. (The in-process fake provider now keeps only the newest 1000 messages it was given.)

### behavior - the device conflict list holds every open conflict

`GET /api/v1/mobile/sync/conflicts` answers EVERY open conflict of the calling device plus those resolved in the last 30 days (at
most 200 of them), newest first; it no longer stops at the newest 200 of any status, so an open conflict is never cut off. Each row
still carries `workOrderNumber`. The response shape is unchanged.

## Run 8 (release 8, native mobile Phase 1b) - wiring round W5b (K8-102)

### additive - a pre-use check carries the time it was done and a late-entry reason

`POST /api/v1/scheduling/inspections/preuse/{cycleId}/submit` gains the optional body fields `occurredAt` (date-time) and
`lateReason` (string, up to 500 characters). `occurredAt` beyond the 2-minute clock-skew tolerance in the future is refused (422
`occurredAt`); earlier than now by more than the late-entry margin (rule `workorders.timestamps` / `workorders.late_margin_minutes`,
as every other `occurredAt`) is a late entry and needs `lateReason` (422 `lateReason` without one; nothing is stored). Without
`occurredAt` the check is on time, as before. The submission stores them (M209 `inspection_preuse_check.occurred_at`,
`late_entry`, `late_reason`); the audit event `scheduling.inspection.performed` (action `preuse_submitted`) adds `occurred_at` and
`late_entry` and carries the reason. `PreuseCheckView` (`GET /api/v1/scheduling/inspections/preuse/{cycleId}` and the submit
answer) gains `lateEntry` (boolean), `lateReason` and `occurredAt` (null when not late / not given).

### additive - the downloaded work order detail carries the failure-code picker and the asset lines

On the `work_order` collection of `GET /api/v1/mobile/sync/changes` and `POST /api/v1/mobile/sync/fetch`, `detail.closeoutRules`
gains `requiredFailureKinds` (the closeout view's list, empty or null when none is required) and `detail` gains `failureCodes`
(one entry per required kind, same order: `{kind, label, codes:[{id, code, label}]}`, the codes `GET /api/v1/work-orders/failure-codes`
offers for the order's first asset's class), `assetLines` (`[{lineId, assetId, code, name, tag}]`, the order's asset lines),
`assetId` and `assetCode` (the first asset line's; null without one).

### additive - the downloaded asset row carries the Asset screen's details and short history

On the `asset` collection of `GET /api/v1/mobile/sync/changes` and `POST /api/v1/mobile/sync/fetch`, each row gains `detail`
`{name, location, className, status, siteTimeZone, safetyCritical, manufacturer, model, serialNumber, historyAsOf,
history:[{occurredAt, eventType, summary, actorName}]}` (the newest 10 timeline events), read as the caller from the asset detail
and timeline services. The field is absent when the caller may not read the asset's detail; the row itself is unchanged.

## Run 8 (release 8, native mobile Phase 1b) - wiring round W5a (K8-101)

### additive - the device report counts a damaged local store; the device list shows the count

`PUT /api/v1/mobile/devices/{id}` (the device report) gains the optional body field `storeDamaged` (boolean). `true` adds one to the
device's damaged-store count and records the time (M208 `mobile_device.store_damaged_count`, `last_store_damaged_at`); absent or
`false` adds nothing. Audited `mobile.device.updated` (payload adds `store_damaged` and `store_damaged_count` on such a report).
Each row of `GET /api/v1/devices` (and the `row` of `GET /api/v1/devices/{id}`) gains `storeDamagedCount` (integer for a native
device, null for a browser session).

### additive - Download more: horizonDays widens the download scope up to 30 days

`GET /api/v1/mobile/sync/manifest?horizonDays=N` now takes N as the horizon (clamped to 1..30) instead of only narrowing the
organization rule: above the rule it widens the scope, never beyond 30; `horizonDays` in the answer is the effective horizon.
Without the parameter the organization rule applies, as before. `GET /api/v1/mobile/sync/changes` gains the same optional query
parameter `horizonDays` for the `work_order` collection (it was ignored before). A device that widens its horizon restarts the
`work_order` feed without a cursor (or fetches the manifest's new ids), since rows already behind its cursor are not re-sent.

### integrity - offline-marked documents are listed only at sites the caller may view

`GET /api/v1/documents/offline-marked` and `manifest.documents` list a live mark on an asset's document only when the caller holds
`work_orders.view` at that asset's site (the download-scope site test, D28); a document of an asset class needs
`work_orders.view` at some site. Part attachment marks are unchanged. Before, both lists were organization-wide.

### additive - workorders.permit.expired_offline

A closeout replayed from a device (`X-Client-Operation-Id` and `occurredAt`) for an order whose permit had expired before
`occurredAt` is applied as before (never blocked, D25) and writes one audit event `workorders.permit.expired_offline` on the
permit (`permit_id`, `work_order_id`, `expires_at`, `occurred_at`). No response shape changes.

### fix - My day lists an order due today

`GET /api/v1/scheduling/my-day` now lists an open non-PM order assigned to the caller that is due today (site-local) with no
scheduled start; before, it was missing on its due day and appeared the next day as overdue (spec 7.9, K8-89).

## Run 8 (release 8, native mobile Phase 1b) - wiring round W4a (K8-96)

### additive - the Keep mine reason and the Keep theirs decision on a raised conflict; the planner list shows the reason

`POST /api/v1/mobile/sync/conflicts` gains two optional body fields. `reason` (string): the technician's words for "Keep mine",
trimmed, at most 500 characters (**422** field `reason` when longer; blank means none); stored with the conflict and never changed
afterwards (M207 `sync_conflict.device_reason`). `decision` (string): `keep_mine` (default - the conflict stays `open` for the
planner, exactly as before) or `keep_theirs` (the technician accepted the office value: the conflict is recorded already
`resolved_server`, decided by the technician, the device value kept in the row; a planner resolve on it answers **409**);
anything else **422** field `decision`. Each row of `GET /api/v1/sync-conflicts` gains `deviceReason` (string or null).
Audited `mobile.conflict.raised` (payload adds `decision` and `has_reason`, never the reason text) and, for `keep_theirs`, also
`mobile.conflict.resolved` (`choice` server, `decided_on` device).

### additive - the device reads its own conflicts: GET /api/v1/mobile/sync/conflicts

`GET /api/v1/mobile/sync/conflicts` (mobile bearer only; **401** without one) answers `{items: [{id, recordType, recordId, field,
deviceValue, serverValue, status, decision, deviceReason, raisedAt, resolvedAt, resolutionReason, workOrderNumber}]}`: ONLY the
conflicts raised from the calling device, inside the caller's organization, newest first (at most 200). `status` is `open`,
`resolved_server`, `resolved_device` or `resolved_merged`; `decision` is `server`, `device` or `merged` (null while open);
`resolutionReason` is the planner's reason (or the fixed Keep theirs text). The app reads it after each sync.

## Run 8 (release 8, native mobile Phase 1b) - wiring round W3b (K8-91 item 6, K8-92)

### additive - staff photos on a request: POST and GET /api/v1/requests/{id}/attachments

`POST /api/v1/requests/{id}/attachments` (multipart: `file` required, `clientFileId` optional UUIDv7 form field) adds a photo to a
request. **201** with the attachment view `{id, fileId, ordinal, sniffedType, sizeBytes, scanStatus, held}` (the same shape as the
`attachments` of `GET /api/v1/requests/{id}`). The same `clientFileId` on the same request answers **200** with
`Idempotent-Replayed: true` and the original attachment (nothing stored twice); on another request **422** `client_id_conflict`;
a non-v7 id **422** `invalid_id`; not a UUID **422** (field `clientFileId`). JPEG or PNG only: HEIC/WebP **422**
`photo_type_refused`, any other content (a PDF, bytes that are not an image) **422** (field `file`); at most the file service's
`file.max_bytes` (**422** "too large"); an empty or missing file **422**. Metadata (EXIF) is stripped and the sender's file name is
not kept. Allowed to the request's author (creator or requesting user) or a holder of `requests.edit` at its site (**403**
otherwise); a request outside the caller's `requests.view` sites or another organization's answers **404**; anonymous **401**. A
request that is closed, converted or declined answers **409** `request_closed` (new code; a replay of a photo stored earlier still
answers the original). Audited `requests.attachment.added` (`added_by_kind` user).
`GET /api/v1/requests/{id}/attachments` answers `{items: [attachment view]}` for a request the caller may see (`requests.view`, the
scope of `GET /api/v1/requests/{id}`). The response schemas are untyped in the OpenAPI document, like the work-order file routes.

## Run 8 (release 8, native mobile Phase 1b) - R5 fix round (K8-82)

### additive - the sync manifest lists the asset and count ids; marked documents carry their current revision; detail carries priorStatus

`GET /api/v1/mobile/sync/manifest` gains `assets` and `counts`: arrays of the ids of every record the caller's `asset` and
`count` collections serve (the full collection scope; `counts` is empty without `inventory.count`). The device fetches every id
it lacks through `POST /api/v1/mobile/sync/fetch` (now answering `asset` and `count` by id, filtered to the asked ids) and removes
every id no longer listed. Each `documents` item gains `currentRevision` (int; 0 = the document has no revision yet), so the device
downloads `GET /api/v1/documents/{id}/revisions/{currentRevision}/file`. A work order row's `detail` gains `priorStatus` (the status
a release returns the order to; null when not on hold).

### integrity - sync row versions move with every detail source; a detail-less work order row is never sent

The work order row's top-level `rowVersion` (the K8-71 stamp) now also moves on a new meter reading of the order's assets, a change
of the order site's time zone and a change of the name of a person who entered time on it. The `auth_me` and `wo_lookups` lookup
rows' `rowVersion` moves on team-derived grants (team membership, team role assignment, team and role status) and `wo_lookups`'
no longer goes down when a site leaves the caller's scope. A work order whose detail cannot be assembled is left out of the
`changes`/`fetch` page instead of being sent without (or with partial) detail; a component the caller may not read (for example
meters without `meters.view`) is still an empty list.

### integrity - a hand time entry may not end in the future; a comment client id after an edit compares with the posted text

`POST /api/v1/work-orders/{id}/time` answers **422** (validation, field `hours`) when `occurredAt + hours` ends later than now plus
the clock-skew tolerance (rule `platform.security_defaults` `clock.skew_tolerance_seconds`, served as `futureToleranceSeconds` by
`GET /api/v1/meters/lookups`); nothing is stored. A comment post re-using the client id of an EDITED comment now replays only with
the originally posted text; any other text answers **422** `client_id_conflict`. The response schemas of these routes are untyped
in the OpenAPI document, so the document is unchanged.

## Run 8 (release 8, native mobile Phase 1b) - R5b

### additive - the work order sync row's detail carries the order's files, time entries and site time zone (MOB-06-AC2, MOB-10-AC4)

`GET /api/v1/mobile/sync/changes?collection=work_order` (and `POST /api/v1/mobile/sync/fetch`): each row's `detail` gains
`documents` `[{id, name}]` - the order's files exactly as `GET /api/v1/work-orders/{id}/attachments` shows the same caller
(`id` = the attachment id the content route takes, `name` = its file name) - `timeEntries`
`[{id, occurredAt, recordedAt, enteredBy, hours, late, lateReason}]` - the order's entries as `GET /api/v1/work-orders/{id}/time`
shows them, with `recordedAt` the SERVER time of record, `hours` the entry as recorded and `enteredBy` the display name of the
person who typed it (never an id or email) - and `siteTimeZone`, the IANA time zone of the order's site. The row's top-level
`rowVersion` (the K8-71 detail stamp) now also moves when a time entry or a file is added to the order, so an idle device
re-downloads it. The feed's item schema is untyped (`object`), so the OpenAPI document is unchanged.

## Run 8 (release 8, native mobile Phase 1b) - R4a

### integrity - an expired or invalid bearer on an unsafe request answers 401, not 403 (K8-59, K8-60)

A `POST`/`PUT`/`PATCH`/`DELETE` carrying `Authorization: Bearer ...` and NO session or operator cookie (and no foreign
`Origin`) is no longer put through the cookie double-submit CSRF check: it has no ambient authority to forge. If the
bearer does not authenticate (expired, revoked or invalid) the route's own authorization answers **401**, so the app
refreshes and retries instead of quarantining valid work (previously **403**). A request that also carries a session
or operator cookie is still CSRF-checked; a cross-site browser POST is still refused **403**. Correction to the R3a
entry below: a signature replay from a REVOKED device carries a dead bearer and therefore answers **401** (the
attestation-level **403** still applies to a live bearer naming another user's device).

### additive - push channel, push registrations and push settings (PLT-27-R8, WOM-33-R8, MR8-20)

`push` is a notification channel (preferences gain `push`; new people default ON for assignment and emergency, OFF for
status change and overdue; nothing is sent until the organization enables push AND the person registers a device).
Mobile bearer only: `POST /api/v1/mobile/push/registrations` `{deviceId, provider, token, platform}` (re-registering the
same device and provider replaces the live registration; the token is stored encrypted) and
`DELETE /api/v1/mobile/push/registrations/{id}` (POST `.../{id}/unregister` since K8-124). devices.administer: `GET|PUT /api/v1/devices/push-settings` and
`POST /api/v1/devices/push-settings/{id}/approve` - a change that ENABLES push is a proposal another administrator must
approve; turning push off applies at once; the hosted relay needs the hosted-exception acknowledgement. Payloads are
generic (`text`, `notificationId`, `type`; plus `number` only when the licensee allows it); detail is fetched after
unlock. Quiet hours defer push (emergency overrides); an accepted push is never re-sent.

### additive - device administration and the device status channel (MR8-21, MOB-20, MOB-22, MOB-23, PLT-19-R8)

devices.administer: `GET|PUT /api/v1/devices/settings` (writes a rule draft for approval; out-of-range values answer
**422** with the bound), `POST /api/v1/devices/{id}/wipe` `{finalSync, reason}`, `POST /api/v1/devices/{id}/cancel-wipe`,
`PUT /api/v1/devices/{id}/mode` `{mode: personal|workstation}` (the only way the mode changes; a mode sent by the app is
ignored). Device secret only (no bearer, no cookie; works after a revoke; version-gate exempt):
`GET /api/v1/mobile/devices/{id}/status` and `POST /api/v1/mobile/devices/{id}/status`
`{state: wipe_acknowledged|wiped, unsyncedCount}` - at `wiped` the device secret retires.

### additive - badge sign-in on the device and the operator pre-use list (PLT-53-R8)

Public: `POST /api/v1/mobile/auth/badge` `{organization, code, pin, device}` - mobile tokens for an Operator/Driver
with that role's limited action set; every refusal is the web badge's generic **401** (a locked badge **423**); the IP
allow-list applies. Mobile bearer: `GET /api/v1/mobile/preuse` (checklists.execute) - the caller's due pre-use checks.
The web list `GET /api/v1/scheduling/inspections/preuse` is unchanged (scheduling.view).

## Run 8 (release 8, native mobile Phase 1b) - R3a

### additive - device-attested offline signatures, simple level only (WOM-51-R8, MOB-18)

`POST /api/v1/signatures` (`SignRequest`) gains an optional `deviceAttestation {method, deviceId, verifiedAt}`
(additive within v1). The server accepts it ONLY for a mobile-bearer session of the SAME user on the registered,
active device the attestation names, at the simple signature level - the stored signature then carries
`auth_method = device_pin_offline` (M204 widens the CHECK and couples the method to the simple level). A Part 11
tenant answers **422** `offline_signature_not_allowed`; any identity mismatch (another user's device, a revoked
device, a cookie session) answers **403** and the client holds the op in quarantine. No credential ever travels in
the offline path; the existing throttle and the late-reason rule apply unchanged. Cookie callers are unaffected.

## Run 8 (release 8, native mobile Phase 1b) - R2

### additive - offline sync read side, quarantine, conflicts and offline marks (MR8-12..15, MOB-09-R8)

New route families, all additive. Mobile bearer only: `GET /api/v1/mobile/sync/manifest` (the caller's download scope;
`siteId`/`horizonDays` only NARROW it), `GET /api/v1/mobile/sync/changes?collection=&cursor=` (keyset pages with a
2-minute overlap; idempotent apply by `rowVersion`), `POST /api/v1/mobile/sync/fetch` (out-of-scope ids answer exactly
like unknown ones), `GET /api/v1/mobile/sync/catalogue?storeroomId=` (inventory.view at the storeroom's site; unit cost
only with work_orders.view_costs), `POST /api/v1/mobile/sync/reconcile` (at most 500 op ids; own ops only),
`POST /api/v1/mobile/sync/runs` (counts only), `POST /api/v1/mobile/sync/conflicts` (raise with both values).
Device-secret only (no bearer, no cookie): `POST /api/v1/mobile/sync/quarantine` (held envelopes; 20 per minute per
device, 256 KB per envelope, **413** `envelope_too_large`, **429** beyond the rate; wrong credentials answer a generic
**401**). Web session: `GET /api/v1/sync-conflicts` and `POST /api/v1/sync-conflicts/{id}/resolve` (work_orders.edit at
the record's site), `GET /api/v1/devices/quarantine` (devices.view) and `POST /api/v1/devices/quarantine/{id}/accept|reject`
(devices.administer; the item's author may not decide it), `POST|DELETE /api/v1/documents/{id}/offline-mark` (the retire is POST `.../offline-mark/retire` since K8-124)
(documents.edit; retire, never delete) and `GET /api/v1/documents/offline-marked` (signed in). `GET /api/v1/mobile/config`
adds `fieldOwnership` (the D11 ownership map as rule data). Every /api/v1 answer now explicitly carries the `Date`
header (the app learns its clock offset from it). Cookie callers are otherwise unaffected.

## Run 8 (release 8, native mobile Phase 1b) - R1

### additive - mobile token sign-in, device registry and version policy (MR8-05, PLT-62, MOB-28)

New route families, all additive: `POST /api/v1/mobile/auth/{sign-in,mfa/verify,refresh,sign-out}` (opaque bearer pair for
the native app; the cookie session path is unchanged), `GET /api/v1/mobile/version-policy` (pre-auth status only, rate
limited), `GET /api/v1/mobile/config`, `POST /api/v1/mobile/devices` and `PUT /api/v1/mobile/devices/{id}` (own install),
`GET /api/v1/devices`, `GET /api/v1/devices/{id}`, `POST /api/v1/devices/{id}/revoke` (new permission area `devices`,
Administrator baseline). Authenticated mobile-bearer requests carry `X-App-Version` and `X-Client-Platform`; a version
below the organization's minimum answers **426** `urn:wrenchwell:problem:app_update_required` before processing; a
missing version on a bearer request answers **400** `app_version_required`. Cookie callers are unaffected.

### additive - optional client id on execution create routes (MR8-10, D10)

`POST .../time/start`, `POST .../time`, `POST .../part-lines`, `POST .../other-costs`, `POST .../downtime`,
`POST /meters/{id}/readings` and `POST /signatures` accept an optional UUIDv7 `id`; the attachment upload accepts an
optional `clientFileId` form field. The same id with the same payload replays the original (**200** with
`Idempotent-Replayed: true`); the same id with a different payload is **422** `client_id_conflict`; a non-v7 id is
**422** `invalid_id`; an omitted id behaves exactly as before. Request-context headers `X-Device-Id`, `X-Client-Time`,
`X-Client-Clock-Offset-Ms` are recorded into audit rows when valid and ignored (noted) when malformed; they never fail
a request.

## Run 9 (Module K core hooks)

### additive - calculation registry (R1, PEN-06 to PEN-09)

New area `calculations` (view, create, edit, approve, administer). `GET /api/v1/calculations` (registered calculations and versions);
`GET|POST /api/v1/calculations/parameter-sets`, `GET .../{id}`, `POST .../{id}/approve` (another person than the drafter, 403 otherwise),
`POST .../{id}/withdraw`; `POST /api/v1/calculations/runs` (requires `X-Client-Operation-Id`; inputs are JSON strings with the declared
scale, a JSON number is 422), `GET /api/v1/calculations/runs?seriesKey=`, `GET .../{id}`, `POST .../{id}/supersede` (requires
`X-Client-Operation-Id`; 409 `calc_run_already_superseded`), `POST .../{id}/replay` (stores nothing); `GET /api/v1/calculations/recompute-requests`.
Problem codes: 403 `calculation_actor_not_allowed`, 409 `calc_parameter_overlap`, 422 `calc_no_parameter_set`.

### additive - clock engine hooks (R1b, PEN-02 to PEN-05, PEN-07, PEN-09)

Clock template versions add `warnLeadHours`, `escalationHours` and unit `hours` (duration only, 1 to clocks.engine `max_length_hours`),
`pauseAllowed`, `pauseReasonRequired`, `pauseEventCode`, `resumeEventCode`, `pauseExtendsCap`, and the minimum wait `minWaitLength`,
`minWaitUnit` (`hours` or `days`), `earlyClose` (`block` or `reason`; all three or none); templates add `startEventFilter` (object) and
`repeatEventPolicy` (`earliest_wins` or `each_event`); `startEventCode` must be a registered event (422 "Choose a registered event").
`POST /api/v1/clocks/templates/try` takes `startAt` and answers `dueAt` and `dueLocal` for an hour rule. The deadline clock view (work-order
panel and instances) adds `dueAt`, `dueLocal`, `remainingSeconds`, `earliestCloseAt`, `earlyCloseMode`, `subjectKind`, `subjectId`, `siteId`,
`sourceRunId`, `lateEntry`, `pausedTotalDays`, `pauses`, `workOrderId`, `createdAt`; status adds `paused`. An hour clock's extension request
sends `newDueAt`. New routes: `POST /api/v1/work-orders/{id}/clocks/{clockId}/pause` and `/resume` (work_orders.approve; require
`X-Client-Operation-Id`); `GET /api/v1/clocks/instances?sourceRunId=&state=&subjectKind=`, `GET .../{clockId}` (clocks.view; 404 outside the
caller's sites), `POST .../{clockId}/pause` and `/resume` (clocks.administer; require `X-Client-Operation-Id`), `POST .../{clockId}/version-changes`
`{ toVersionId, reason }` (clocks.administer); `GET /api/v1/clocks/version-changes?state=` (clocks.view), `POST .../{id}/approve`
`{ note, acceptShortening }` and `POST .../{id}/reject` `{ note }` (clocks.administer; the proposer is refused 403). Problem codes: 409
`clk_pause_not_allowed`, 409 `clk_minwait_not_elapsed` (a clock close, or an order cancel, decline or close, inside a block-mode wait).

### additive - review tasks (R1b, PEN-10, K509)

New area `reviews` (view, create, approve, administer). `GET|POST /api/v1/reviews/templates` (view; administer) with `{ code, name,
assigneeRoleId, clockTemplateCode, subjectKinds[], batchAllowed, signatureRequired, justificationMinLength, createOnEventCode }`
(`signatureRequired` true is 422 "Signed review tasks need the record signature service" until R2), `POST .../{id}/retire` `{ reason }`
(administer); `POST /api/v1/reviews/tasks` `{ templateId, siteId, subjectKind, subjectId, batchRef, batchItems[] }` (create; a record or a
batch, not both, 422), `GET /api/v1/reviews/tasks?state=open|late|done|cancelled` (view; another value is 422), `GET .../{id}` (view; listed
and readable only by holders of the assignee role at the task's site, administrators and auditors, 404 otherwise), `POST .../{id}/claim` and
`/complete` `{ outcome }` (approve; a person holding the role), `POST .../{id}/cancel` `{ reason }` (administer), `POST .../{id}/extensions`
`{ newDueLocalDate, reason }` (approve; the cap counts from the original due), `POST .../{id}/extensions/{extId}/decide` `{ approve, reason }`
(administer; the requester is refused 403). The task view carries `state`, `late`, `clockId`, `dueLocalDate`, `claimedBy`, `outcome`.
Problem code: 409 `rvw_invalid_transition`.

### additive - calculated checklist step and PM hooks (R1b, PEN-07, PEN-11, PEN-12, AM-03)

Checklist template steps accept `stepType` `calculated` with `calculationName`, `calculationVersion`, `parameterSetCode`, `inputMap`
(input name to `step:<sequence>` of a number step of the same version, or a constant), `resultName` and `passResultName` (new draft
versions only); the step view adds `calculationRunId` and a calculated step reads `result` `pass` or `fail`. Recording a value on a
calculated step is 422 `step_value_read_only`. PM schedules add `keepRunningWhenOutOfService` (input and view; 422 on a regulated PM); PM event
triggers accept `asset_checked_out` and `calculation_event` (params `eventName` optional), and an unregistered code is 422 "Choose a
registered event".

### additive - records, retention and corrections (R2, PEN-13 to PEN-18, AM-11/12/15/16/17/21)

New area `pack_records` (view, create, edit, sign, administer; never the retention area `records`). `GET /api/v1/pack-records/types`
(the pack record types on for the caller, with statuses, fields, regulated flag and level now); `POST /api/v1/pack-records`
`{ recordTypeCode, siteId, assetId?, locationNodeId?, title, fields }` (requires `X-Client-Operation-Id`; a replay answers 200 with the first
body); `GET /api/v1/pack-records?type=&status=&siteId=`; `GET .../{id}`, `GET .../{id}/effective` (fields overlaid with addenda);
`PATCH .../{id}` `{ fields, rowVersion }`; `POST .../{id}/status` `{ toStatus, reason? }`; `POST .../{id}/sign`
`{ meaning, password, secondFactorCode }` (also `credential`, `secondFactor`); `POST .../{id}/reopen` `{ reason }` (pack_records.administer);
`POST .../{id}/addenda` `{ fieldCode, newValue, reason }`. Field values are JSON strings with their declared scale. A record type of a pack
that is off, an unknown code and a site outside the caller's create sites answer the same 404; a record outside the caller's view sites or
of a pack that is off answers the unknown-id 404 (urn:wrenchwell:problem:not-found). Problem codes: 422 `fields_invalid`,
422 `status_invalid`, 409 `record_sealed`, 409 `record_sealed_regulated`, 409 `addendum_requires_closed`, 403 `pack_record_actor_not_allowed`,
403 `signature_credentials_required`.
Signature levels: `GET|POST /api/v1/records/record-types/{code}/signature-levels` (records.view; records.administer `{ level, effectiveFrom,
reason }`, 409 `signature_level_exists`, 422 for a past date) and `POST .../{id}/approve` (records.approve; the proposer 403, 422
`effective_date_passed`). Retention: the propose route (`POST /api/v1/records/proposals`) adds `acknowledgment { reason }`, `anchorEventB`,
`anchorLinkRelation`, `anchorLinkRelationB` (422 `retention_below_floor`, 422 `anchor_source_unavailable`, 422 `anchor_relation_required`;
409 for a second pending acknowledged proposal of a type); `GET /api/v1/records/retention/acknowledgments?recordType=&from=&to=`,
`GET .../{id}`; `GET /api/v1/records/retention/pending-anchors?recordId=` (records.view). `GET /api/v1/records/record-types` adds `packCode`,
`floorValue`, `floorUnit`, `floorCitation`, `signatureLevel`, `floorBanner`; the policy view adds `anchorEventB`, `anchorLinkRelation`,
`sourceFloorValue`, `sourceFloorUnit`. Attributes: `GET /api/v1/assets/{id}/attributes?asOf=`, `GET .../attributes/{code}/history`
(assets.view), `POST .../attributes/{code}` `{ value, effectiveFrom, editKind, reason? }` (assets.edit; 403 `attribute_protected_actor`,
409 `attribute_effective_date_taken`, 409 `attribute_already_corrected`, 422 `reason_required`, 422 `value_invalid`). The site zone
route (`PUT /api/v1/scheduling/sites/{siteId}/time-zone`) adds `editKind` (`changed` from a site-local `effectiveDate` today or later, or
`correction` with a reason of 10 or more characters); without `editKind` the Run 4 rules are unchanged; the history items add `editKind`.
Inventory: `POST /api/v1/inventory/stock/issue` (inventory.issue; requires `X-Client-Operation-Id`; the quantity is negative);
`GET /api/v1/inventory/transaction-types` (inventory.view); the receive, adjust, scrap and issue bodies add `packTypeCode` and `assetId`
(404 `transaction_type_unknown`, 422 `transaction_type_mismatch`, 403 `transaction_type_person_only`); a reversal of a type that does not
allow it is 409 `reversal_not_allowed`; ledger rows add `assetId`, `packTypeCode`, `packTypeLabel`. Calculation runs add `inputSources`
(an input taken from an asset attribute) and accept a `pack_record` subject of the run's site. The single-record export accepts
`entityType` `pack_record` (its addenda and signatures in `related.json`).

### additive - review fix round 2 (R-FIX2)

`POST /api/v1/calculations/runs/{id}/supersede` accepts optional `occurredAt` and `asOfDate` (the correction moves to that event time and
takes the parameter set in force on the new as-of date; 422 `calc_no_parameter_set` when none). Pack record signatures add
`signedVersionCurrent` (false once the record changed after signing). The reversal of a pack-typed posting is 403 `transaction_type_person_only`
for a non-person and needs the type's reversal verb. A retention anchor relation pairs only with `asset.retired` or `asset.disposed`, and an
anchored kind needs a pack record type (422). A changed attribute value dated before the site-local today is 422 (use `correction`) when a
row from that date on exists or a calculation run used the attribute.

### additive - signatures, identity and sign-off (R3, PEN-19 to PEN-28, AM-05, AM-13, AM-22; K519 to K526)

Record signatures by slot in the `pack_records` area (K525): `POST /api/v1/pack-records/{id}/signatures` (requires `X-Client-Operation-Id`; body
`slotNo`, `recordVersion`, `meaning`, `password`/`credential`, `secondFactorCode`/`secondFactor`, `capturedOffline`, `clientTime`, `deviceId`,
`overrideReason`; answers the signature with `recordVersion`, `hashAlg`, `hashPrefix`, `sessionId`), `GET .../{id}/signatures`,
`GET .../{id}/signature-slots`, `GET .../{id}/signatures/pending`, `POST .../{id}/slot-assignments`, `POST .../{id}/slot-assignments/{aid}/withdraw`;
`GET /api/v1/signing/slot-rules?recordType=`; `GET|POST /api/v1/signing/step-up-settings`, `POST .../{id}/approve` (another administrator),
`POST .../{id}/withdraw`; `GET|POST /api/v1/procedure-authorizations`, `POST .../{id}/end`; `POST /api/v1/certifications` (requires
`X-Client-Operation-Id`), `GET /api/v1/certifications`, `GET .../{id}`, `GET .../for-subject?subjectType=&subjectId=`;
`GET /api/v1/status-clearance-rules`. Verify and as-signed (audit.view, D38): `POST /api/v1/signatures/{id}/verify`, `GET .../{id}/as-signed`,
`POST /api/v1/record-signatures/{id}/verify`, `GET .../{id}/as-signed` (results `verified`, `changed_after_signing`, `stored_content_altered`,
`superseded_stored_only`, `content_not_stored`; K521: a signature without stored content is never reported verified). Identity:
`GET|POST /api/v1/users/{id}/identity-attestations`, `POST .../{attId}/revoke`; `GET|PUT /api/v1/settings/security-contact`; sign-only accounts
`GET|POST /api/v1/sign-only-accounts`, `GET .../{id}`, `POST .../{id}/extend`, `POST .../{id}/deactivate` (users area; K526 one table
`app.external_account`). `POST /api/v1/pack-records/{id}/status` accepts `clearanceOverrideReason`; `POST /api/v1/signatures` accepts
`capturedOffline`, `clientTime`, `deviceId`; the work-order signature view gains `hashAlg` and `recordVersion`.
Problem codes: 409 `signature_slot_out_of_order`, 422 `signature_meaning_not_allowed`, 403 `signature_separation_of_duties`,
403 `signature_override_not_allowed`, 422 `signature_override_reason_required`, 403 `signature_identity_unverified`, 403 `signature_account_expired`,
409 `signature_first_online_required`, 403 `signature_offline_shared_device`, 409 `record_version_changed`, 422 `slot_rule_invalid`,
409 `status_clearance_required`, 403 `status_clearance_override_not_allowed`, 422 `step_up_mode_not_supported`, 409 `step_up_setting_draft_open`,
403 `signature_sso_password_unavailable` (K522), 422 `sign_only_expiry_too_long`, 422 `sign_only_expired`, 422 `sign_only_not_allowed_for_slot`,
422 `attestation_verifier_must_differ`, 422 `attestation_method_unknown`, 422 `certification_type_unknown`.
Behaviour changes (disclosed): password aging applies whenever an aging value is set, pack on or off (AM-05, K524); the Part 11 signing of a
record type through a ceremony asks password and code with 403 (was 422) when the R3 rules require both; `POST /pack-records/{id}/sign` on a
record type with signature slots answers 409 `signature_not_expected` (sign the slot instead); a `security.access_denied` row of a refused route
permission carries `permission`; app.signature gains the K520 insert backstop (the signer is the person recording the row, never the
system actor, an active user) and the signer_actor_kind CHECK; a status clearance override needs `records.approve` (K514 precedent; pack_records
has no approve verb); the Part 11 `auth_method` of a record signature also accepts `credential_in_session` (K523, record types only).

### additive - pack record slot view and slot signing policy (R3 close-out)

`GET /api/v1/pack-records/{id}/signature-slots` items gain `allowOverride` (true only when the slot rule allows an override), `meaningLabel`
and `signatures` (`signerName`, `signedAt`). New `GET /api/v1/pack-records/{id}/signature-policy?slotNo=` under `pack_records.sign` (no
`work_orders.sign` needed) answers the record signing policy (`level`, `requires`, `stepUpMode`, `firstInSession`, `componentsRequired`,
`signOnly`, `slotNo`, `slotMeaning`); a record outside the caller's sites answers the unknown-id 404.

### integrity - R3 review fixes: operation ids on pack sign and addenda, sign-only reads, signing policy by branch (R3-FIX)

`POST /api/v1/pack-records/{id}/sign` and `POST /api/v1/pack-records/{id}/addenda` now require `X-Client-Operation-Id` (400
`operation_id_required` without it; a retry replays). `GET /api/v1/signature-policy` checks by branch (route marker `signed_in`): the pack branch
(`recordId`, or `subjectType=pack_record`) needs `pack_records.view` and `pack_records.sign` at the record's site, the work-order branch
`work_orders.sign`; `firstInSession` and the relaxed step-up count only a signing with both components. A sign-only account reads empty lists
on `GET /api/v1/procedure-authorizations`, `/certifications/for-subject`, `/signing/step-up-settings`, `/signing/slot-rules` and
`/status-clearance-rules`. A slot signing without `recordVersion` is 422; a sign-only person is assigned and signs only the account's type and
slot (422 / 403 `signature_not_expected`); a certification supersedes only the effective row, once (409); a pack slot rule outside the database
checks is 422 `slot_rule_invalid`; a calculation input source names an asset of the run's site (422); attribute history and set answer 404 when
the definition's pack is off at the asset's site; ledger rows carry `reversalAllowed` on typed movements; `POST
/api/v1/inventory/transactions/{id}/reverse` documents its 403.

### integrity - R3 second review fixes: one correction per certification, signing policy denials, slot rule kinds (R3-FIX2)

Older clients: a slotted record type (one with signature slot rules) requires `recordVersion` on `POST /api/v1/pack-records/{id}/signatures`
(422 without it, as since R3-FIX); a client built before Run 9 R3 must send the record version it shows. `POST /api/v1/certifications` with
`supersedesId`: of two concurrent corrections of the same certification exactly one is recorded (201) and the other answers 409 (the
certification is no longer the effective one; retry against the effective certification); a certification has at most one successor. A
`GET /api/v1/signature-policy` refusal (403) now names the refused permission on the access-denied audit row (`work_orders.sign`,
`pack_records.view`, or `pack_records.sign` with the record's site), so repeated refusals raise the unauthorized-use alert. A pack slot rule
whose text values (`record_type`, `signer_role`, `signer_mode`, `meaning`, `label`, excluded sets) are not JSON strings, or whose flags are not
true or false, is 422 `slot_rule_invalid` at the switch-on (never 500). An attribute value change dated in the past is checked against the
calculation runs whose stored `asOf` is a valid date only (a malformed stored source no longer answers 500).

### additive - people, access and pack flags (R4, PEN-29 to PEN-33, PEN-39, PEN-40, AM-04, AM-10, AM-14; K526 to K531, K625)

Qualifications (`POST /api/v1/users/{id}/qualifications`, `PUT /api/v1/qualifications/{id}`) take `scopeKind` (`document`, `pack_record`,
`asset_class`), `scopeRefId`, `scopeRevision`, `roleCode` (`authorized`, `affected`, `other`), `basis` (at most 20 named values),
`attestations` (`[{code, text, ticked}]`, at most 20), `assessorUserId` and `endedOn`; the view adds them with `assessorName` and
`retrainingForRevision`, and the computed status `ended` (from the day after `endedOn`). New `POST /api/v1/qualifications/{id}/end`
`{ endedOn, reason }` (qualifications.edit; requires `X-Client-Operation-Id`) and `GET /api/v1/qualifications/by-scope?scopeKind&scopeRefId
&revision&asOf&state=qualified|retraining` (qualifications.view; a target outside the caller's sites or of another organization is the
unknown-id 404). A pack record edit that raises `recordVersion` flags the qualifications of earlier revisions (`qualification_retraining_needed`
to the person and their Supervisor/Approver). Problem codes: 422 `qualification_scope_revision_unknown`, 422 `qualification_ended_before_issued`,
422 `qualification_invalid`.

New `GET|POST /api/v1/qualification-requirements`, `GET|PUT /api/v1/qualification-requirements/{id}`, `POST .../{id}/retire`
(qualifications.view / administer; POSTs require `X-Client-Operation-Id`) with `{ subjectKind, subjectId | subjectCode, qualificationTypeId,
scopeKind, scopeRefId, scopeRevision, roleCode, slotCode, checkAt, enforcement (warn default | block), reason, rowVersion }`, and
`GET /api/v1/work-orders/{id}/qualification-requirements` (work_orders.view; the merged set). A work order template's required qualification
types are now read at assignment and by the planning readiness (disclosed behaviour change, K527). `POST /api/v1/signatures` and `POST
/api/v1/pack-records/{id}/signatures` take `qualificationAckReason`. Problem codes: 409 `qualification_warning`, 409 `qualification_required`,
409 `qualification_unconfirmed`, 409 `concurrent_update`, 422 `requirement_subject_invalid`, 422 `requirement_invalid`, 422 `reason_required`.

New `GET|POST /api/v1/visibility-rules`, `PUT /api/v1/visibility-rules/{id}`, `POST .../{id}/retire` (roles.view / administer) with
`{ subjectKind (record_type|field), subjectCode, fieldCode, roleId, effect (visible_only|hide), note }`. A pack record of a hidden type answers
the unknown-id 404 on every read and is never listed, counted, filtered or searched; a hidden field is absent. `GET /api/v1/pack-records` adds
`q` (or `search`, the title) and `field` with `value` (422 `unknown_field` for an unknown or hidden field, the same body). Problem codes: 422
`visibility_rule_needs_role`, 422 `visibility_rule_invalid`, 422 `unknown_field`.

New `GET|POST /api/v1/external-accounts`, `GET /api/v1/external-accounts/{id}`, `POST .../{id}/extend` `{ newExpiresOn, reason, rowVersion }`
(users.view / administer; POSTs require `X-Client-Operation-Id`): external read accounts (`kind` `external_read`) with `{ name, email, roleId,
siteIds, recordTypeCodes, dateFrom, dateTo, expiresOn }`; the answer carries `acceptPath`. A role assignment for a user with an external
account is refused (422). Problem codes: 422 `external_account_lifetime_exceeded`, 422 `external_role_not_read_only`, 422
`external_account_role_fixed`, 422 `external_account_invalid`, 409 `external_account_ended`; a view-only external account takes no slot (422
`external_read_no_slot`).

New `GET|PUT /api/v1/locations/{id}/fields`, `POST /api/v1/locations/{id}/flags` `{ code, note }`, `POST .../flags/{code}/clear`
(locations.view / edit) and the same under `/api/v1/stock-locations/{id}` for storerooms (inventory.view / edit); `GET /api/v1/locations/{id}`
adds `fields`, `packFlags` and `availableFlags`. Custom fields accept `appliesTo` `stock_location`. A pack flag is set or cleared by a person
only: 403 `protected_attribute_person_only` for an API key or any other actor (also on `POST /api/v1/assets/{id}/flags` and its clear).
Problem codes: 422 `flag_not_for_location`, 422 `flag_not_for_asset`, 422 `custom_field_invalid`.

New `GET /api/v1/documents?q=` (documents.view): the document pick list of the qualification scope `{ items: [{ id, title, currentRevisionNo,
ownerKind, assetId, assetClassId }] }`, current documents only, asset documents at the caller's documents.view sites and asset class documents,
`q` a case-insensitive title substring, at most 500 ordered by title.

### new enumeration value - the assets import template no longer offers safety_critical (R4, D40, K528)

`GET /api/v1/imports/templates/assets/csv` no longer has the `safety_critical` column; a file that still carries it (or a pack flag column)
gets the header warning naming it and the column is ignored: an import never sets or clears `safety_critical` or a pack flag.

### integrity - R4 review fix: masked status change and reopen answers (R4-FIX, PEN-32-AC3)

`POST /api/v1/pack-records/{id}/status` and `POST /api/v1/pack-records/{id}/reopen` answer the record masked by the caller's visibility rules,
as every read does: a field hidden from the caller's role, and its field-change addenda, are not in the answer.

### integrity - R4 second review fixes: masked create, assignment block, audit visibility, extension scope, record dates (R4-FIX2)

`POST /api/v1/pack-records` follows the edit rule for hidden fields: a field hidden from the creator's role is refused like an unknown field
(422 `fields_invalid`, nothing created), and the created record is answered masked as every read is. `POST /api/v1/work-orders/{id}/assignments`,
`POST /api/v1/work-orders/{id}/assignments/{assignmentId}/reassign` and `POST /api/v1/work-orders/{id}/pick` check a block requirement row (409
`qualification_required`) for every person, also one already warned and overridden on the order (before, a person in the order's warned list
skipped the block); an acknowledgement still never lifts a block. `GET /api/v1/work-orders/{id}/assignment-check` answers two additive fields:
`blocked` (true when a block row refuses the person) and `blockedMessage` (the refusal's text, else null). `GET /api/v1/audit/events` and
`GET /api/v1/audit/events/{id}` leave out the events of the addenda and record signatures of a pack record whose type is hidden from the
caller (a hidden event by id is the unknown-id 404), and `previousId` / `nextId` name the nearest event the caller may see (never a hidden
one); the audit packet export (`kind` `audit_packet`) leaves out the hidden records' events and their addenda and signatures. The
organization's complete export is unchanged (complete). `POST /api/v1/external-accounts/{id}/extend` (and the invitation) moves only the
assignment of the account's role; another role the person holds keeps its end. `GET /api/v1/pack-records` for an external read account dates
a record by the site's zone at its creation (as `GET /api/v1/pack-records/{id}` does), so the list and the detail agree after a site's zone
change.

### integrity - R4 third review fixes: scheduling block, masked export and as-signed content, masking sweep, M098 pre-check (R4-FIX3)

`POST /api/v1/scheduling/work-orders/{id}/schedule` with an `assigneeUserId` who lacks a qualification a block requirement row of the order
requires answers 409 `qualification_required`, as the assignment path does; nothing is written (the order keeps its status and window, no
assignment row). A person already assigned and live on the order is not checked again; warn rows still only warn. `POST /api/v1/exports`
(`kind` `single_record`, `entityType` `pack_record`) of a record whose type is hidden from the exporter answers the unknown-id 404 and records
no export; for a field hidden from the exporter, `record.json` and the signatures' `signed_content` in `related.json` leave out the field, the
field-change addenda of that field are left out of `related.json`, and `audit-trail.json` (and the readable file) answers null for the field's
code and old and new values in its events. A masked audit-trail row no longer matches the row hash stored in the audit chain; the export manifest hashes the files as exported and says so (K664). `GET /api/v1/record-signatures/{id}/as-signed` leaves the fields hidden from the reader out of
`signedContent` (the stored content and its hash are unchanged; `POST /api/v1/record-signatures/{id}/verify` still checks the stored content).
`GET /api/v1/audit/events`, `GET /api/v1/audit/events/{id}` and the audit packet export answer the old and new values of a pack record's and its
addenda's events without the fields hidden from the caller, and the events of a field visibility rule with a null `field_code` when that
field is hidden from the caller. `GET /api/v1/certifications` leaves out, and `GET /api/v1/certifications/{id}` answers the unknown-id 404 for,
a certification of a pack record whose type is hidden from the caller; so does `GET /api/v1/record-signatures/{id}/as-signed` (and verify) for
that certification's signature, and the audit viewer and packet leave out the events of those certifications and their signatures.
`GET /api/v1/reviews/tasks` leaves out, and `GET /api/v1/reviews/tasks/{id}` (and the task's actions) answer the unknown-id 404 for, a review
task whose subject is a pack record of a type hidden from the caller. Migration M098 (not yet released) stops with an error naming each
certification and its duplicate successors when an organization holds two successors of one certification, instead of failing on the unique
index; signed rows are never deduplicated by the migration.

### additive - permits, documents and holds (R5, PEN-34 to PEN-38, PEN-31-AC8/AC9, AM-06 to AM-08, AM-15; D15 to D17; K532 to K537, K545; M099)

Permit template versions: `POST /api/v1/checklists/permit-templates/{id}/versions`, `GET|PUT /api/v1/checklists/permit-template-versions/{id}`,
`POST .../{id}/publish`, `POST .../{id}/retire` `{ reason }` (checklists.view / administer) with `{ fieldsSchema: [{ key, label, type
text|number|date|choice, required, choices }], signerSlots: [{ slotNo, meaning, signerRole, required }], maxDurationMinutes, minWaitMinutes,
earlyClose block|reason, cancelRequiresSignature, reminderLeadMinutes, retentionMonths, rowVersion }`; a published or retired version is frozen
(409 `permit_template_version_frozen`; the database refuses with WW001). `GET /api/v1/checklists/permit-templates/{id}` adds `versions`. The
template's `legallyRequired` (hard stop) is set by a person only (403 `protected_attribute_person_only` for an AI, automation, import or service
actor). Permits: `POST /api/v1/work-orders/{id}/permits` takes `permitTemplateVersionId` and `fieldValues`; a version with a required signer slot
makes the permit `pending` (`issuedAt` and `expiresAt` null, status value added), otherwise it is current for the version's maximum duration.
New `POST /api/v1/permits` `{ permitTemplateVersionId, subjectKind asset|location_node, subjectId, permitNumber, fieldValues }` (a permit
without a work order), `GET|PUT /api/v1/permits/{id}`, `POST .../{id}/slots/{n}/sign` `{ password, secondFactorCode }` (work_orders.sign;
requires `X-Client-Operation-Id`; the R3 record signature path), `POST .../{id}/cancel` `{ reason }`, `POST .../{id}/links` `{ targetKind
work_order|permit, targetId, linkKind }`, `POST .../{id}/links/{linkId}/end`, and `GET /api/v1/permits/status?workOrderId=|subjectKind=&subjectId=`
`{ asOf, verifiedUntil, stalenessMinutes, items: [{ permitId, name, permitNumber, status, expiresAt, hardStop, current }] }` (rule set
`platform.offline_status`, default 60 minutes). A permit linked to a work order counts for its start gate and view. The work order view's permit
`issuedAt` and `expiresAt` are nullable. Problem codes: 409 `permit_slot_order`, 409 `permit_slot_already_signed`, 409 `permit_slot_same_signer`,
409 `permit_minimum_wait_not_reached` (with `earliestCloseLocal`), 409 `permit_not_signable`, 409 `permit_link_exists`, 404
`permit_subject_not_found`, 422 `permit_slot_unknown`. New notification type `work_order_permit_expiring`.

Documents: `GET /api/v1/documents/{id}` `{ id, title, ownerKind, approvalRequired, currentRevisionNo, revisions: [{ revisionNo, state
draft|approved|superseded, approvedByUserId, approvedByName, approvedAt, effectiveDate, supersededAt, fileObjectId }], links, rowVersion }`;
`PUT /api/v1/documents/{id}/approval` `{ approvalRequired, reason, rowVersion }`; with approval required `POST /api/v1/documents/{id}/revisions`
stores a draft that `POST .../revisions/{n}/approve` (documents.approve; never the uploader) makes current; `GET|POST /api/v1/documents/{id}/links`
`{ targetKind asset|location_node|asset_class, targetId }`, `POST .../links/{linkId}/end`; `GET /api/v1/assets/{id}/documents` lists linked
documents too (`linked` true); new `GET /api/v1/locations/{id}/documents`. Pins: `GET|POST /api/v1/work-orders/{id}/documents` `{ documentId }`
`{ items: [{ pinId, documentId, revisionNo, fileObjectId, approverName, effectiveDate, latestApprovedRevisionNo, newerRevisionExists }] }`,
`POST /api/v1/document-pins/{id}/release` `{ reason }`. Problem codes: 409 `document_approver_must_differ`, 409
`document_revision_already_approved`, 409 `document_link_exists`, 404 `document_link_target_not_found`, 409 `document_pin_exists`.
Controlled register: `GET /api/v1/controlled-documents[?overdue=true]`, `GET .../{id}`, `POST /api/v1/controlled-documents` (multipart: title,
documentTypeValueId, siteId, ownerUserId, reviewIntervalMonths, reviewDueOn, file), `POST .../{id}/review` `{ reviewedOn }`, `POST .../{id}/retire`
`{ reason }`, `PUT .../{id}/owner` `{ ownerUserId, rowVersion }`; 422 `controlled_document_owner_required`. New config list "Controlled document
type", notification type `controlled_document_review_due`, rule set `documents.review_reminder_days` (lead_days [30, 7]).

Holds: `POST /api/v1/holds` `{ targetKind asset|location_node, targetId, reasonValueId, reasonNote, source, sourceRefId, expectedEndOn,
countsAsDowntime }` (requires `X-Client-Operation-Id`), `GET /api/v1/holds?state=&siteId=`, `GET|PUT /api/v1/holds/{id}`, `POST .../{id}/restore`,
`POST .../{id}/clear` `{ certificationId, overrideReason }` (assets.approve), `POST .../{id}/acknowledge` (a person only). The reason list is the
config list "Hold reason"; a certification takes `subjectType` `hold`. The asset detail, `GET /api/v1/locations/{id}` (also `childHolds`) and
`GET /api/v1/scan/resolve` add `holds` and `asOf`; `GET /api/v1/assets/lookups` adds `holdReasons`. A hold never changes the asset status; a hold
marked as downtime is merged into the detail's `downtime` and `totalDowntimeHours`. Problem codes: 404 `hold_target_not_found`, 409
`hold_clearance_certification_required`, 409 `hold_clearance_override_not_allowed`, 409 `hold_already_cleared`, 409 `hold_not_restored`, 403
`person_only`. A caller without any work order access at the asset's site (the Operator and Driver) reads `GET /api/v1/assets/{id}` without its
cost, rate, value and total fields (omitted, K673).

Mothballed (new asset status value `mothballed`): `POST /api/v1/assets/{id}/status` takes `mothballIntervalDays` (required above 0 for
mothballed: 422 `mothball_interval_required`); mothballed to out of service (and back) is 409 `asset_status_transition_not_allowed`; the detail
adds `mothballReviewOn`, `idleSince`, `idleDays`; new `GET /api/v1/assets/idle?siteId=&status=` `{ items: [{ assetId, shortCode, tag, name,
status, siteId, idleSince, idleDays, mothballReviewOn }] }`.

### integrity - R5 review fixes: signed permits frozen, document approval and site isolation, holds, reminders, register review (R5-FIX)

`PUT /api/v1/permits/{id}` answers 409 `permit_signed_fields_frozen` once any signer slot of the permit is signed (a changed permit needs a new
permit); the stored field values are unchanged and no `workorders.permit.updated` row is written; the permit row is locked as for a slot
signing. `PUT /api/v1/documents/{id}/approval` with `approvalRequired: false` (turning approval off) needs documents.approve at the
document's site (403 otherwise); turning it on still needs documents.edit. `GET /api/v1/assets/{id}/documents` (linked documents),
`GET /api/v1/locations/{id}/documents` and the document picker `GET /api/v1/documents?q=` list a linked or registered document only when its
own site (the owner asset's site, or the register row's site; organization-wide register rows to every documents.view holder) is visible to
the caller. `GET /api/v1/permits/status?workOrderId=` and the work order view's `safety.permits` leave out a linked permit whose own site the
caller cannot see; the start gate still counts it (a current permit at a hidden site satisfies the gate). `PUT /api/v1/holds/{id}` changes
only the members present: an absent or null `expectedEndOn`, `reasonNote` or `countsAsDowntime` keeps the stored value (an empty `reasonNote`
clears the note). `POST /api/v1/permits/{id}/cancel` accepts `credential` and `secondFactor` as aliases of `password` and
`secondFactorCode`, as the slot signing does. The permit expiry reminder and the controlled document review reminder send one notice per
item per sweep, for the smallest lead time due; larger lead times due at the same sweep are claimed without a notice (reminder state
`suppressed`) and never notify later. `POST /api/v1/controlled-documents/{id}/review` takes `{ reviewedOn, rowVersion }`: a missing
`rowVersion` or a date before the last review answers 422, a stale `rowVersion` 409 `concurrent_update`; nothing is stored. `GET
/api/v1/assets/idle?siteId=` filters by the caller's sites and the asked site before its 2000-row cap. `POST /api/v1/reviews/tasks` naming a
pack record of a type hidden from the caller answers exactly as for an unknown record. The single-record and audit packet export manifests
(`manifest.json`) add `audit_trail_masked_rows` and, when it is above 0, `audit_trail_note` stating that the masked audit-trail rows no
longer match the row hash stored in the audit chain (K664).

### behavior and additive - downtime KPI definition and hold clearance (K684)

The downtime KPIs (`asset.downtime_hours`, `asset.availability_pct`, `asset.mtbf_hours` through operating hours, and `cost.downtime`) count a
hold marked `countsAsDowntime` as downtime from its start to its restore (its clear when no restore is recorded; open while active), merged
with the out-of-service intervals of the asset so an overlap counts once, clipped to the period and to the time the asset was in service or
out of service; an unmarked hold adds nothing and mothballed (and standby or retired) time is neither downtime nor scheduled time. The asset
detail's `totalDowntimeHours` and the KPI agree on the same data. Additive: each `holds[]` row of `GET /api/v1/assets/{id}` carries
`clearanceRequired` (true when a status clearance rule for the hold's reason is in force, so the hold is cleared with a certification of the
hold through `POST /api/v1/holds/{id}/clear` `{ certificationId }`). The Holds card sends `X-Client-Operation-Id` on restore.

### additive - couplings, derived validity, checklists by flag and limits, instruments, part checks, timed entries (R6, PEN-41 to PEN-47, AM-18 to AM-20, AM-24, RS-19; D18, D19, D28 to D30; K704 to K716; M100)

Couplings: `POST /api/v1/assets/{id}/couplings` `{ partnerAssetId, startedOn, endedOn, couplingKindValueId, note }` (assets.edit at both assets'
sites) answers 201 `{ id, assetId, partnerAssetId, partnerTag, partnerName, startedOn, endedOn, couplingKindValueId, note, endReason, open, rowVersion }`;
`GET .../couplings` `{ items }` (either asset of the pair); `PUT .../couplings/{couplingId}/end` `{ endedOn, reason, rowVersion }` (reason optional);
`PUT .../couplings/{couplingId}` `{ startedOn, endedOn, note, reason, rowVersion }` (reason required, 422 `coupling_reason_required`). Refusals 409
`coupling_overlap` (the date named; the database is the arbiter, 23P01), 422 `coupling_self`, `asset_not_couplable`, `coupling_range_invalid`,
`coupling_start_in_future`; a partner the caller cannot edit is the unknown-asset 404. `GET /api/v1/timeline/assets/{id}` takes `includeCoupled`
(the partners' items of each coupling period, each with `viaCoupling` = the partner's tag; own items `viaCoupling: null`).
Derived validity (read only): `GET /api/v1/assets/{id}/validity` `{ items: [{ id, recordType, recordTypeLabel, validThrough, daysLeft, sourceRecordId,
sourceKind, derivationCode, performedOn }] }` (current rows; no write route). Notification type `derived_validity_due`; reminder item type
`derived_validity`.
Checklists: a template attachment rule `{ targetKind "pack_flag", targetId (pack flag definition id), autoAttach }` (422 `flag_definition_not_found`);
a template step gains `limitKey` and `onOutOfRange` none|notify|follow_up|follow_up_and_notify; the work order step view gains `limitKey`,
`onOutOfRange`, `instrumentAssetId`, `instrumentReason`. Limit sets (checklists.administer; changes on all sites): `GET /api/v1/checklists/limit-sets`
`{ items, note }`, `GET .../{id}`, `POST` `{ sourceKind asset_class|pack, assetClassId, packCode, limitKey, minValue, maxValue, unitValueId,
effectiveFrom, citation }`, `PUT .../{id}` `{ minValue, maxValue, unitValueId, effectiveFrom, citation, rowVersion }` (answers the NEW row),
`POST .../{id}/retire` `{ reason }`; 422 `limit_range_invalid`, `limit_unit_mismatch`, 404 `limit_set_not_found`.
Instruments: `PUT /api/v1/work-orders/{id}/steps/{stepId}` takes `instrumentAssetId`, `instrumentReason` (422 `not_a_measuring_instrument`,
`instrument_reason_required`, `step_not_a_reading`; unknown or hidden instrument 404); `GET /api/v1/instruments/{assetId}/readings?from=&to=&page=`
`{ instrumentAssetId, items: [{ readingId, source work_order_step|inspection_reading, workOrderId, workOrderNumber, stepName, value, unit,
occurredAtLocal, inTolerance, performerName, instrumentReason, amended }], page, hasMore }` (422 `range_invalid`, `range_too_long` over 366 days);
the addendum route takes `targetKind work_order_step, fieldName instrument_asset_id`; the calibration view lists orders whose readings named the
instrument in `impactedWorkOrders`.
Part checks (inventory.administer; changes on all sites): `GET|POST /api/v1/inventory/part-checks`, `GET|PUT .../{id}`, `POST .../{id}/retire`
`{ packCode, partAttribute food_grade, requiredValue, targetFlagCode, appliesTo asset|storeroom, onEvents [issue|receipt], message, rowVersion }`
(422 `check_attribute_unknown`, 404 `part_check_not_found`). The part body and view gain `foodGrade` (true, false or null). The issue, stock receive,
purchase receipt and transfer receive bodies gain `warningReason`; a warning without a reason of 3+ characters answers 422 `warning_reason_required`
with `warnings: [{ checkId, message, partId, targetKind, targetId }]` and nothing moved.
Timed entries: `GET /api/v1/records/{kind}/{id}/timed-entries` (kind work_order|pack_record) `{ parentKind, parentId, parentClosed, plans: [{ id,
planKey, state, startedAt, intervalMinutes, slotCount, graceMinutes, remindUserId, endedAt, endReason, slots: [{ slotNo, dueAt, dueLocal, status
open|on_time|late|missed }], entries: [{ id, planId, slotNo, dueAt, occurredAt, recordedAt, timeliness, isAddendum, addendumReason, note, recordedBy,
recordedByName }], rowVersion }] }`; `POST .../timed-plans` `{ planKey, startedAt, intervalMinutes, slotCount, graceMinutes, remindUserId }` 201;
`POST .../timed-plans/{planId}/entries` `{ slotNo, occurredAt, note }` 201; `POST .../entries/addendum` `{ slotNo, occurredAt, note, reason }` 201;
`POST .../timed-plans/{planId}/end` `{ reason }`. Refusals 409 `timed_plan_running`, `timed_entry_slot_taken` (`entryId`), `timed_plan_not_running`,
422 `record_closed_addendum_only`, `addendum_reason_required`, `record_open_no_addendum`, 404 `timed_plan_not_found`. Notification type
`timed_entry_missed`; reminder item type `timed_entry`. External accounts (sign-only, external read) read none of these surfaces.

### integrity - R6 create routes need an operation id (R7 first item, orchestrator ruling at the R6 STOP IDLE)

2026-11-15. `POST /assets/{id}/couplings`, `POST /checklists/limit-sets`, `POST /inventory/part-checks`, `POST /records/{kind}/{id}/timed-plans`,
`POST .../timed-plans/{planId}/entries` and `POST .../entries/addendum` now require `X-Client-Operation-Id` (400 `operation_id_required`
without it, nothing stored) and answer a replay with the same key with the first body (200, the same id; the R2 to R5 create pattern).

### additive - platform and export (R7, PEN-48 to PEN-53, AM-09, AM-23, AM-25; K719 and up)

2026-11-15. Schema M110 (five tables, `app.clock_template.pack_id`, `app.background_job_record.packet_cover`). Every route names a permission;
another organization's or site's id answers the unknown-id 404; external accounts (sign-only, external read) read none of the R7 data (K718).

- Packet cover (PEN-48): `POST /exports` `{ kind: "record_packet", ..., cover }` (optional; `false` = no cover; default a cover when the
  organization's pack list applies and its pack is on at the record's site). The packet ZIP gains `cover.json` `{ as_of_utc, as_of_local_date,
  time_zone, pack_codes, counts { present, missing, expired }, items [{ item_code, label, item_kind, status, found_on, valid_through,
  source_record_ref, pack_code }], footer }`, the first section of `index.html` ("Cover sheet") and `manifest.json` `cover` (null without a
  cover). `GET /packet-required-items?recordType=` (reports.view; `record_type` also read) `{ items: [{ itemCode, label, itemKind,
  needsValidThrough, packCode, recordType, sortOrder }] }`. Switch-on refuses an unknown item kind with 422 `packet_item_kind_unknown`.
- Export protection (PEN-49): `POST /exports/{id}/protected-file` `{ keyB64 | passphrase }` (records.export) answers 200
  `application/octet-stream` (a `.wwenc` file) with header `X-Manifest-Signature` (lowercase hex HMAC-SHA-256). Refusals 422
  `protection_key_invalid`, `passphrase_too_short` (under 16), `protection_key_ambiguous`, `export_not_protectable` (a report export), 409
  `export_not_ready` (`packet_not_ready` for a packet), 404 like an unknown id. The key is never stored.
- Release evidence (PEN-50): `GET /about/releases` (signed in) `{ releases: [{ version, releasedOn, build, changeList, migrationList,
  previousVersion, upgradeOutcome, upgradePerformedAt, source, recordedAt, lastCheck { outcome, runAt } }] }` newest first;
  `GET /about/install-checks?limit=` (configuration.view) `{ results: [{ id, releaseRecordId, version, runAt, trigger, outcome, checks:
  [{ code, outcome, detail }] }] }`; `GET /about/install-checks/{id}`; `POST /about/install-check` (configuration.administer) answers the new
  result, 429 `run_too_soon` within a minute, 409 `release_not_recorded` before the Worker recorded a release.
- Clock health (PEN-51): `GET /platform/clock-health` (configuration.view) `{ latest, openEpisode { episodeId, since, latestOffsetMs },
  checks: [{ id, checkedAt, outcome, checkBasis, hostOffsetMs, roundTripMs, providerName, providerOffsetMs, toleranceMs, episodeId, notified }]
  (50 newest), settings { toleranceSeconds, checkIntervalMinutes, provider } }`; `GET /platform/clock-health/checks/{id}`;
  `POST /platform/clock-health/check` (configuration.administer; 429 `run_too_soon`); `PUT /platform/clock-health/settings`
  `{ toleranceSeconds, checkIntervalMinutes, provider }` (422 `clock_tolerance_invalid` 1..3600, `clock_interval_invalid` 15..1440,
  `clock_provider_unknown`; providers `none` and `fake` only, no network source). Notification type `clock_drift`.
- Pack switch-off (PEN-52, AM-09): `POST /packs/{id}/switch` `state: "off"` answers 409 `pack_switch_blocked` `{ message, counts
  { open_permit, open_regulated_clock, pending_signature, open_hold }, items [{ kind, recordType, recordId, label, siteId, since }],
  truncated }` while items under the pack are open (items at sites the caller cannot see are counted, never listed); `GET
  /packs/{id}/switch-blockers?siteId=` (configuration.view) answers the same body with 200 (`message`, `counts`, `items`, `truncated`,
  `hiddenCount`). Pack-owned creation (`POST /permits`, work order permits on a template of the pack) answers 409 `pack_not_active` when the pack is
  off at the site.
- Hold status (PEN-53, server half; the device cache is Run 8): `GET /hold-status?siteId=&changedSince=` (assets.view; `site_id`,
  `changed_since` also read) `{ asOf, stalenessLimitMinutes, subjects: [{ subjectKind, subjectId, status (held|none), holds: [{ holdId,
  holdKind, since, impairment }] }] }`; `GET /assets/{id}/hold-status` and `GET /locations/{id}/hold-status` answer the same object with one
  subject; `PUT /hold-status/settings` `{ stalenessLimitMinutes }` (configuration.administer; 422 `staleness_limit_invalid` outside 5..1440).
  `GET /assets/{id}` gains `holdStatus` and `holdStatusAsOf`.
- Visibility rules (K717): `POST /visibility-rules` accepts `{ subjectKind: "record_type", subjectCode: "hold", effect: "hide", roleId }`
  (holds hidden from a role); other core record types stay refused.

### integrity - R6 and R7 review fixes: limit updates, derived validity, tri-state edits, timed entries, database clock (R6-FIX, K742)

2026-11-15. No schema change.

- `PUT /checklists/limit-sets/{id}` with an `effectiveFrom` after today (the site date furthest behind) answers 422 `limit_effective_future`
  and changes nothing: the live set stays in force (an update applies from today or an earlier date).
- A closed record performed earlier than the asset's current derived valid-through row (a different record) derives nothing: the later
  performance stays current; audited `assets.validity.skipped`. The valid-through rule lookup uses the site-local date, not the UTC date.
- `PUT /parts/{id}` without the `foodGrade` key keeps the stored value; an explicit `null` clears it.
- `PUT /assets/{id}/couplings/{couplingId}` without `endedOn` keeps an ended coupling ended (end date and reason); the new field
  `clearEnd: true` reopens it (`clearEnd` with an `endedOn` is 422).
- Timed entries and addenda (`POST .../timed-plans/{planId}/entries`, `.../entries/addendum`): an `occurredAt` more than 5 minutes ahead of
  the server, or before the plan's `startedAt`, answers 422 `timed_entry_time_invalid` and stores nothing.
- `GET /instruments/{assetId}/readings`: rows of sites the caller cannot see never take a page slot (filter and paging in the query).
- A part-check warning already stored for the same operation id, check, part and target is kept; the movement succeeds (never a 500).
- K742: a permit's `issuedAt` (current at once, or activated by the last required slot) and the `expiresAt` computed from it, a work order
  signature step's `recordedAt`, and a hold's `clearedAt` (every clear, including the clear at restore) carry the database clock.
- Clock health: a host-versus-database drift is reported as `drift` even while the configured provider fails (`provider_unavailable` only
  when the host and database agree). The `fake` provider exists only where the configuration sets `Clock:Fake:Enabled` (tests,
  development); elsewhere `PUT /platform/clock-health/settings` with `provider: "fake"` answers 422 `clock_provider_unknown`.
- Pack content: a packet required item with an empty `record_type` or `item_code` is refused at registration (`packet_item_invalid`) or at
  switch-on (422 `packet_item_invalid`), nothing stored. A pack switch-off counts a record whose required slot was signed on an older
  record version as a `pending_signature` blocker.

### integrity - Gate 4 hard-stop fixes: permits and deadline clocks (G4 fix loop A; K749, K760, K762 to K765)

2026-11-15. No schema change.

- `POST /work-orders/{id}/permits` without `permitTemplateVersionId` on a template that has a published version answers 422
  `permit_version_required` (`field: permitTemplateVersionId`) and stores nothing. On a template without a published version the client
  `issuedAt` and `expiresAt` are ignored: the permit is issued at the database clock and expires after the template's validity hours (a
  template without validity hours takes the client expiry, later than the issue, at most one leap year).
- Every permit timing decision reads one database-clock instant per request: `current` in the permit detail, `GET /permits/status`
  (`asOf`), the safety panel and the start gate, the minimum wait of a cancel, `cancelledAt`, the expiry sweep (`expiredAt`) and reminders.
- `GET /permits/status` `verifiedUntil` is never later than the earliest `expiresAt` of a current permit.
- The start gate is judged at the start's `occurredAt` when one is given (a permit counts when issued at or before it and expiring after
  it); a linked permit counts only at the order's site and, when it has a subject, on one of the order's assets or locations (or above
  them); the gate reads the counted permit rows `FOR SHARE`.
- `PUT /work-orders/{id}/safety-items` that removes a legally required permit item or makes it optional answers 409
  `permit_item_legally_required` and changes nothing.
- `POST /permits/{id}/slots/{n}/sign`: a slot whose signer role is one of the signer roles (completer, verifier, inspector, approver,
  acknowledger) needs a person who may hold it at the site (403 `signature_role_not_held`, as the step signature route); the permit
  template's qualification requirements at signing apply (409 `qualification_required` / `qualification_warning`, new optional body field
  `qualificationAckReason`); the activating signature of a pack permit needs the pack in force at the site (409 `pack_not_active`).
- A pack switch-off counts a pending permit of the pack as an `open_permit` blocker.
- An approved deadline-clock version change no longer returns a breached clock to running; `breachedAt` is kept.

### integrity - Gate 4 signing fixes: devices, offline capture, roles, permit slots, time of record (G4 fix loop B; K757, K760, K761, K766)

2026-11-16. Migration M111 (additive: one trigger function, two BEFORE INSERT triggers).

- A mobile session on a device set to workstation mode signs as a shared device on every signing path (work order steps, pack record
  slots, certifications, permit slots): an offline capture from it answers 403 `signature_offline_shared_device`.
- A signing body carrying a device attestation is an offline capture: the first signing of a session must be online (409
  `signature_first_online_required`), a device-PIN offline signing never counts as the session's first online signing, and the stored
  signature keeps the client time and the attested device id.
- `POST /pack-records/{id}/sign` by an external account (sign-only or external read) answers 403 `signature_not_expected` (an external
  account signs only its assigned slot); the step, certification and permit slot signing routes re-check external accounts the same way.
- The organization's "Sign-only signer" role is system managed: `PUT /roles/{id}` on it (any field, a rename included), and
  `POST /roles` creating a role of that name with other permissions, answer 409 `role_system_managed`.
- `POST /permits/{id}/slots/{n}/sign` takes an optional `rowVersion` (the permit row version the signer read; `SignPermitSlot.rowVersion`):
  a stale one answers 409 `record_version_changed` and nothing is signed. The signature stores that version as its `recordVersion`.
  `POST /record-signatures/{id}/verify` and `GET /record-signatures/{id}/as-signed` of a permit slot signature now answer (verified against
  the live permit; outside the caller's work order view sites, or for an external account, the unknown-id 404) instead of 404.
- A refused signing once the caller is known writes `records.signature.refused` (ids and the code only, in a unit of its own) for an
  unslotted pack record sign, a certification signing and a permit slot signing, as the slot signing already did.
- Times of record on the database clock (K760): step `recordedAt`, closeout completed, verified, returned, last closed and cost frozen
  times, addendum `recordedAt`, superseded times, permit activation, and the hold acknowledgment. A hold's `restoredAt` stays on the host
  clock with the hold timeline (age, downtime; K767).
- M111 (K761): an INSERT into `app.signature` or `app.record_signature` whose `signed_at` is missing or more than 120 seconds from the
  database clock is refused by the database (SQLSTATE 23514); the API never sends such a row.

### integrity - Gate 4 visibility, external account, export and secret fixes (G4 fix loop C; K717, K718, K759)

2026-11-16. Migration M112 (additive: `REVOKE EXECUTE ON FUNCTION app.record_is_closed(text, uuid) FROM PUBLIC`; `ww_app` keeps its grant).
A hidden record type or record answers exactly as an unknown one (the same 404 body); an external account (sign-only or external read)
sees only its own scope.

- `GET /pack-records/types` leaves out a type hidden from the caller and the hidden fields of each type; an external read account lists
  only its record types (none once ended or expired), a sign-only account only the types of the records with a slot assigned to it.
  `GET|POST /records/record-types/{code}/signature-levels` (and `.../{id}/approve`) of a hidden type, and of any type for an external
  account, answer the unknown-type 404.
- `GET /packs/{id}/switch-blockers` answers an external account the unknown-pack 404. In the preview and in the 409 `pack_switch_blocked`
  body, an item of a record type hidden from the caller (a pack record type's `visible_only` rule; holds under the `hold` rule, K717) is
  counted, never listed: `message` adds "{n} more you cannot see." (items at sites the caller cannot see keep "{n} more at sites you
  cannot see."), `hiddenCount` covers both.
- The record packet cover sheet (`cover.json`, the first section of `index.html`) reads with the requester's visibility: a required item
  whose source record type is hidden from the requester reads `missing` and names no source record; a date field hidden from the
  requester is not read.
- `GET /assets/{id}/validity` leaves out a validity derived from a record type hidden from the caller; the validity reminders skip a
  recipient the record type is hidden from.
- `GET /records/retention/pending-anchors` leaves out the records of a type hidden from the caller; `?recordId=` of such a record answers
  the unknown-id 404. An external account lists none, and every `recordId` answers it the same 404.
- `GET /holds` lists none and `GET /holds/{id}` (and every hold action) answers the unknown-id 404 for a person whose roles all hide the
  record type `hold` (K717, as `/hold-status` already did).
- `POST /record-signatures/{id}/verify` and `GET /record-signatures/{id}/as-signed` of a certification signature answer an external
  account the unknown-id 404; `GET /timeline/assets/{id}` shows an external account no certification entry.
- `GET /delegations/options` answers an external account `{areas: [], people: [], forOthers: false}`; the people offered as delegates
  leave out external accounts. `POST /delegations` naming an external account as the delegate (or the delegator), and
  `POST /teams/{id}/members` adding an external account, answer 422 `external_account_role_fixed` and store nothing; the access
  evaluator ignores delegated and team grants for an external account.
- `POST /external-accounts` is a shown-once secret route: its answer (the invitation link) is never stored with the operation id, and a
  replay of the same `X-Client-Operation-Id` answers 409 without it (it answered 200 with the stored body before).
- `POST /exports/{id}/protected-file` refuses the `X-Client-Operation-Id` header (400 `operation_id_not_accepted`; the body holds the key or
  the passphrase, so no hash of it is stored). Send the request without the header.
- `POST /calculations/runs` naming a `pack_record` subject the caller cannot see (a hidden type, outside an external account's scope)
  answers exactly as an unknown subject (404) and stores nothing; `GET /calculations/runs` leaves out such runs and
  `GET /calculations/runs/{id}` answers the unknown-id 404.
- `GET /reviews/tasks` and `GET /reviews/tasks/{id}`: for an external account, a task whose subject is a pack record outside the account's
  scope is left out (the unknown-id 404).
- OpenAPI: `SignPermitSlot` gains `rowVersion`; no route is added or removed.

### integrity - Gate 4 self-close review, round 1 (K769)

2026-11-16. No migration.

- `POST /permits/{id}/slots/{n}/sign` now REQUIRES `rowVersion` (the permit row version the signer read, from `GET /permits/{id}`): a
  body without it answers 422 (validation problem, field `rowVersion`) and nothing is signed; a stale one still answers 409
  `record_version_changed`. No web or mobile client signs permit slots today. OpenAPI: `SignPermitSlot.rowVersion` is required.
- A work order step signature's `occurredAt` (signature and step) is never after its `signedAt`: a signing that is not back-dated stores
  the signing's database instant for both; a back-dated `occurredAt` is stored as given; a given time later than the database instant (a
  host or device clock ahead) is stored as `signedAt`. The closeout signatures already followed this rule.
- The record packet cover sheet's record finder reads only with a requester (fail closed); nothing changes for packets, which always
  carry one.

### integrity - Gate 4 self-close review, round 2 (K770)

2026-11-16. No migration; OpenAPI unchanged.

- `GET /assets/{id}` for a caller without work order access at the asset's site: the omitted money fields are matched by whole words of
  the key (cost or costs anywhere; the whole key rate(s), total(s) or amount(s); a last word rate, total or amount; a first word total(s) or
  amount(s); `replacementValue`, `disposalValue`). A key that only ends in the letters "rate" or "total" (for example `generate`,
  `separate`) and the counts `totalCount`, `totalPages`, `totalItems`, `totalResults` are no longer removed. Every field removed before for
  the asset detail is still removed.
- `GET /signature-policy?subjectType=work_order_step&subjectId=` now also needs `work_orders.sign` at the step's work order site: an order
  the caller cannot see stays the unknown-id 404, one seen without the sign right at its site answers 403 (as `POST /signatures` does).
- `POST /permits/{id}/slots/{n}/sign`: a refusal for `signature_role_not_held` or `qualification_required` writes one audit row
  (`workorders.signature.attempt_failed` or `identity.qualification.signing_blocked`), no longer also `records.signature.refused`. Other
  refusal codes are audited as before.
- A work order step signature whose given `occurredAt` is stored as `signedAt` (a time later than the database instant) is stored with
  `lateEntry` false and no late reason.

## Run 7 (release 7, 1.0 core)

### integrity - report exports above queue_rows are queued only through POST /reports/exports (fix round 3, FR-R7-7, CSE-R7-G4-06)

`GET /api/v1/reports/catalog/{code}/export` and `GET /api/v1/reports/saved/{id}/export` no longer queue: at or under `reporting.export`
`queue_rows` they stream as before; above it they answer **422** `export_queue_required` (detail names `POST /reports/exports`) and store
nothing. Queue with `POST /api/v1/reports/exports` `{ reportCode | savedReportId, siteId, filter }` and an `X-Client-Operation-Id` header
(400 `operation_id_required` without it; a repeat with the same id answers the same request). The screens do this after the 422.

### integrity - the anonymous intake photo upload is bounded before the token is read (fix round 3, FR-R7-8, CSE-R7-G4-09)

`POST /api/v1/public/intake/{token}/attachments` answers **413** `attachment_too_large` when the body is larger than the platform default
`requests.intake` `intake.max_photo_mb` plus 1 MB, before the link or form token is checked; nothing is stored.

### additive - the Background jobs answer carries the runtime status (fix round 3, FR-R7-5)

`GET /api/v1/jobs` adds `runtime { version, minimum, status }` (`status` is `ok` or `warn`; minimum 10.0.15). `/healthz` is unchanged.

### integrity - closeout settings take effect only after a second administrator approves (CO-R7-3, F114)

`PUT /api/v1/work-orders/settings/closeout` now stores the change as a **draft** and answers 200 with the settings in force plus
`pendingDraft` (id, version, the proposed values, start date, drafter, `draftedByYou`); nothing changes until a DIFFERENT holder of
`work_orders.administer` (all sites) calls `POST /api/v1/work-orders/settings/closeout/{draftId}/approve` (the drafter gets 403). One
open draft per organization: a second `PUT` answers **409** `closeout_settings_draft_open` with the open draft. The drafter withdraws, or
another administrator rejects, with `POST /api/v1/work-orders/settings/closeout/{draftId}/reject` `{ reason }`. Approving a draft whose
start date has passed answers 422 (the draft stays open). This tightens the contract under the integrity exception: regulated
behaviour (who may verify an order, the reopen window) must never change on one person's word.

### additive

- Exports: the CSV exports that stream (work orders, requests, automation run log, inventory, purchasing, count sheets, negative-stock
  overrides) are read as one statement limited to the export cap and under the report engine's statement timeout (CO-R7-2).
- Inventory exports carry cost columns only when `work_orders.view_costs` covers every export site (CO-R7-7).
- Record packets: `canRequestPacket` (asset, PM schedule and work order views) is true only with `reports.view` as well; `GET
  /api/v1/reports/packets` labels asset packets (tag, else short code) and PM packets (number), null when the record is no longer
  visible; the packet manifest gains `files_withheld`; packet CSV numbers are written exactly (CO-R7-11, CO-R7-13).
- `GET /api/v1/scheduling/pm/export` over the cap answers 422 `export_too_large` with `rowCount` = `maxRows` + 1 (the count stops
  at the cap, CO-R7-13).

### integrity - an export `siteId` must be a site (CO-R7-13, CSE-R6-51)

The work order, request, automation run log, calibration and purchasing exports answer **404** "Site" for a `siteId` that is a
building, floor, room or other non-root location (before: an empty file), the same answer as an unknown id.

## Run 6 (release 6)

### integrity - requisition approve requires the row version and the reviewed amount (CO-R6-7 item 7)

`POST /api/v1/purchasing/requisitions/{id}/approve` now requires `rowVersion` and `amountUsd` (the amount the approver reviewed).
A request without either is refused **422** naming the missing field ("Send the row version and the amount you reviewed.");
a stale amount is **409** `stale_amount` (unchanged); an idempotent replay by the same approver is answered as before. This
tightens validation within v1 under the integrity exception of the policy: an approval must never apply to an amount the
approver did not see. The application UI already sends both; API clients and scripts that approve must send both. The
requisition view adds `approveBlockedReason` (`amount_unavailable` when the caller may decide but is not shown the amount).

### additive

- `X-Api-Version: v1` on every `/api/v1` answer; `/api/v2/...` answers 404 `version_not_available` with `X-Api-Supported-Versions: v1`.
- `GET /api/v1/openapi.json`: the OpenAPI 3 document (session or API key) with `x-ww-permission`, `x-ww-key-allowed`, `x-ww-idempotency`.
- RPT-24 key reads: `GET /api/v1/reports/{code}/rows`, `GET /api/v1/reports/{code}/export.csv`, `GET /api/v1/kpis`,
  `GET /api/v1/kpis/{code}/values`, `GET /api/v1/kpis/{code}/definition` (reports.view; the CSV needs reports.export; cost absent for keys).
- Held receipt lines (CO-R6-7 item 2): the receipt line `decision` adds `requiredLevel`; approving a held line whose whole value passes a
  `purchasing.approval` row that requires administer answers 403 `needs_administer` for an approve-only person (decline unchanged).
- Part-line routes (CO-R6-7 item 3): reserve, unreserve, issue, return, substitute and not-used declare `work_orders.execute or
  work_orders.edit` at the route; a person who could never act now gets 403 at the route (before the order is read) instead of from
  the service. Who may act is unchanged.
- Other new v1 endpoints (all in `openapi.v1.json` with their permission): the event pull feed for a webhook subscription's own
  service account, `GET /api/v1/events?after=&limit=&subscriptionId=` (signed events, `limit` 1 to 200; reports.view; machine only)
  and `POST /api/v1/events/ack`; webhook subscription management under `/api/v1/webhooks` (people only: a key gets 403); the
  report screens' routes under `/api/v1/reports/...` (KPI library, targets, budgets, catalog, builder, saved reports, dashboards,
  alerts, schedules, deliveries, executive summary, packets); onboarding under `/api/v1/onboarding`.

### deprecation

- `GET`/`POST /api/v1/auth/invitations/{token}` and `GET`/`POST /api/v1/auth/password-reset/{token}` (the Run 2 C-16 path-token
  forms; use the body-token routes `.../peek`, `.../accept`, `.../complete`): deprecated since 2026-11-01, **sunset 2027-05-01**
  (then 410 `endpoint_sunset`). Their answers carry `Sunset: Sat, 01 May 2027 00:00:00 GMT`, `Link: <docs/api/versioning.md>;
  rel="deprecation"; type="text/markdown"` and keep the Run 2 value `Deprecation: true` (not the `@<unix seconds>` form other
  deprecated endpoints will use); the OpenAPI document marks them `deprecated: true` with `x-ww-sunset`.
