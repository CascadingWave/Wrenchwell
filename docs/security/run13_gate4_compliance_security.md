# Run 13 Gate 4: Compliance/Security Engineer pass (head 6bf2429a, base 5c8abd22, 2026-11-23)

**Scope.** The whole Run 13 diff: 14 commits, 460 files, +48,144 / -614 lines.

**Method.** The read builds on the FX13-3 read (`docs/security/run13_complete_security_read.md`, head 38f536c8); its safe rows are not redone. The Compliance/Security Engineer did the read with six read-only reading passes:
1. schema M211 to M221;
2. Meters, Calculations, SharedKernel, attributes, role templates and badge PIN;
3. the Fleet layout reference fields (the A2 class);
4. exports, packets, reports, the board and notices;
5. Assets, Work and Scheduling;
6. routes, Config and Retention.

The DecideOverdueAsync callers and the query-key waiver were read directly. Every defect below was re-read on disk at head before it was accepted.

**What was not used.** No build, test run, server, database or git write. The only commands run were the read-only dependency scans.

**Verdicts:**
- **Safe:** the cited lines make it safe.
- **Safe, residual:** safe today, with a named weakness.
- **DEFECT:** reachable now (or latent, where marked).

**Tiers.** Severities are proposals. The domain amplification column says whether a finding meets a criterion of `docs/podium/domain-rules.md`. The Orchestrator tiers every finding.

**Staged tests.** Red-first tests for every finding of Medium or higher are staged outside the repo, in `Runs\Run13\work\dev_scratch\files\g4_cs_staged\`. They are not compiled and not run, and their README lists each one with its proposed fix.

## 1. Coverage

| Area | Files (main) | Verdict |
|---|---|---|
| Owed 1: every caller of DecideOverdueAsync | AssetService.Status.cs:137-139; CloseoutOutOfService.cs:98; EquipmentR12.cs:260-296 | Both callers scope to the site: ChangeStatusAsync after EnsureEditableAsync at the asset's site (:62), and ReturnToServiceAsync after work_orders.verify at the order's site (:76). **DEFECT CS13-2:** three other return-to-service paths never call it. |
| Owed 2: site-bearing layout fields in fleet.pack.json 1.0.6 | 10 layouts: 9 asset_ref, 14 user_ref, 6 document_ref; entry ids unit_asset_id, photo_file_id, work_order_ref; slot_signers, signer_name_fields, value_kind user_ref, custom field responsible_brake_inspector; consumers in Retention, Scheduling, Reporting, Work | The A2 fix holds at create (FleetR4RecordRules.cs:63-67, :77). **DEFECTS CS13-13, CS13-11, CS13-14, CS13-15, CS13-6.** The remaining fields are safe, with residuals (section 3). |
| Owed 3: query-key waivers | Pipeline.cs:505-507 (the only waiver: AllSitesWaivedByQueryAttribute on GET /records/stamps); RetentionService.StampsAsync:680-713 | Safe. Fix round two A1 holds: only one non-empty Guid waives, and the service fails closed with no assetId (:685). Residual CS13-22. |
| Owed 4a: Meters | ClassMeters.cs, MeterReadingService.cs, MeterAccess.cs | Safe, residual. These are the FX13-3 residuals: the class-meter audit has no SiteId, the route needs assets.edit, and a reading taken at a record's back-dated occurred-at is accepted. |
| Owed 4b: Calculations | CalculationServices.cs | Safe. **FX13-3-C1 is fixed:** :488 uses the server's event date and :491-492 refuses a different client date with 422. The FX13-3 residuals stand: window_days has no upper bound, and an overflow gives a 500. |
| Owed 4c: SharedKernel | RegulatedActorGuard.cs, ProtectedAttributeGuard.cs, QualificationEndedRule.cs | Safe. Residual: ProcedureTraining.cs:44 still compares the ended date exclusively. |
| Owed 4d: VehicleAttributeBatch | VehicleAttributeBatch.cs:31-32; AttributeValues.cs:270-281; ClassPackRules.cs:217-236 | **FX13-3-A1 is fixed.** **FX13-3-A2 is fixed for "changed" only. DEFECT CS13-3** (the correction path) and **CS13-9** (the same class through PUT /assets/{id}). |
| Owed 4e: ClassMeters | ClassMeters.cs:18-90 | Safe, residual (as in FX13-3) |
| Owed 4f: RoleTemplates, PackRoleTemplates, GrantCeiling | RoleTemplates.cs:41-125; GrantCeiling.cs:46-79; PackRoleTemplates.cs:21-41 | Safe for the ceiling: person only, no self-assignment, the keys must be held at the site, plus roles.administer and users.administer. **DEFECT CS13-20 (Low):** the pack-on test ignores a site "off" override. |
| Tenancy and RLS, M211 to M221 | 11 migrations; Run13FleetR1-R5.cs; AppDbContext.cs | Safe. The 3 new tables have org_id NOT NULL, composite FKs, ENABLE and FORCE RLS, the standard policy, no DELETE grant, and reject triggers. New columns inherit RLS. No SECURITY DEFINER, no cascade, no permissive policy. **DEFECT CS13-19 (Low, latent).** Residuals in section 3. |
| Person-only regulated writes, signatures, certification | FleetDriverService, RecordSigning, PackPinSigning, BadgePinCheck, AssetDisposal, PackSiteSettingService, RequestRecordConversion | Safe. Every new regulated write refuses a non-person, including F1285, F1289 and FX13-3-R3. The PIN is checked against the actor's own badge only. **DEFECTS CS13-4 (PIN throttle under concurrency) and CS13-14 (signature attribution by addendum).** |
| Audit in the same transaction, refusals audited | all new services | Safe, residual. Refusals use their own unit (RefusalAudit). Residuals with no refusal row: the definition-only protected attribute 403 (AttributeValues.cs:276), the convert-to-record person 403, the deactivation refusal, and the LegallyRequired 409. |
| Retention and soft delete | M211-M221; RetentionSlots.cs; RetentionPoliciesPackHandler.cs; RetentionService.cs | No hard delete. Every Fleet type is purge:false. Legal hold is respected. **DEFECTS CS13-17, CS13-18, CS13-23.** |
| Secrets and PII in logs (badge PIN paths included) | diff-wide grep; BadgeContracts, DvirContracts and SigningContracts ToString | Safe. One new log line, carrying ids and a count. No PIN, password, token or secret appears in logs, audit payloads or exception text. Every record that holds a PIN has a redacted ToString (fixed in 9072eaf8). No secret is committed in the diff. |
| Export and packet privacy | ExportService.cs; PacketSafetyKinds.cs; FleetR4VehiclePacket.cs; FleetR4CoverFinders.cs; AuditServices.cs; PackAuditVisibility.cs | FX13-3 D1 (role), D2 and R2 are fixed. D3 is partly fixed. **DEFECTS CS13-8, CS13-7, CS13-24.** Vehicle packet sections are filtered by each record's own site and type (PacketSafetyKinds.cs:362-372). |
| Compliance figures (board, tiles, cover) | FleetR4BoardSources.cs; PackDashboardPage.cs; FleetR4CoverFinders.cs | **DEFECTS CS13-5, CS13-6, CS13-7.** |
| Offline flags (M221) | M221; FleetDriverService.cs:141-157 | Safe in code: the server's own verdict, written once at create. **CS13-19:** there is no DB immutability. |
| Notification audience and the Administrators fallback | AudienceNotifier.cs:37-86; PackPmDueNotices.cs; QualificationRequirements.cs:445-454 | Safe, residual. The fallback is site-scoped (:47), not org-wide. Recipients are not filtered by record-type visibility (no Fleet type is hidden today). The override notice body carries a raw field value. |
| Second-person rules: RS-20 and pack site settings | WorkOrderTemplateService.cs:219-223; PackSiteSettingService.cs:93-133; M213 CHECK | **DEFECT CS13-12** (RS-20 has no approve verb, and "not the last editor" is not a second person). **DEFECTS CS13-16 and CS13-21** (settings). The settings second person is enforced in the service and in the DB, and delegations cannot carry fleet.administer. |
| Routes (31 Map calls added or changed) | Api/Endpoints diff; Pipeline.cs | Safe, apart from the findings above. No route is anonymous. Every write behind a view guard checks a write verb in the service. Every service checks the record's site. |
| Frontend (55 files) and mobile (unchanged) | frontend diff sweep | Safe. No new innerHTML or bypassSecurityTrust*. The PIN is never stored: the field is type=password, cleared after every attempt, and absent from storage. WCAG is N/A (P3). Baseline usability: every PIN input has a label, aria-describedby and focus management. |
| Dependency scan | `dotnet list backend\Wrenchwell.sln package --vulnerable --include-transitive`; `npm audit --omit=dev` (frontend, mobile) | .NET: 62 projects, no vulnerable package. frontend: 0. mobile: 20 moderate, 0 high and 0 critical (glob GHSA-3g3m-2fjr-6pw4 and minimatch GHSA-g3hv-75wg-m249, both transitive through jest and @expo/fingerprint tooling). Run 13 changed no dependency: the only csproj change is a project reference. |
| Secrets-in-code scan | diff-wide grep | Safe. The only hits are test fixture PINs and test-scenario keys created at run time. |
| SonarQube | not started (optional; Stage 2 decision) | No tool metrics. All findings are agent judgment. |

**Counts:**
- 21 areas.
- 31 routes enumerated.
- 11 migrations and 3 new tables read.
- 10 layouts and 29 reference fields enumerated.
- 25 findings: 6 High, 12 Medium, 7 Low.

## 2. Findings

### CS13-1. An open official out-of-service order does not block three return-to-service paths (High)
- **Where:**
  - P1, work order downtime "back up": AssetService.WorkOrderDowntime.cs:20-35, reached from WorkOrderDowntime.cs:62.
  - P2, verify, remote verify and self-certify: CloseoutService.cs:293, :541, :596, then CloseoutOutOfService.cs:134-153 (DecideWorkOrderReturnAsync), then ReturnEpisodesAsync at CloseoutService.cs:843-853.
  - P3, retire then reactivate: AssetService.Status.cs:166-172 and :258-292.
- **What is wrong:** EnsureNoOpenOrderAsync runs only on the status route (AssetService.Status.cs:134) and inside EnsureWorkOrderReturnAsync (EquipmentR12.cs:328). Its comment there says "an open order blocks every return path". DecideWorkOrderReturnAsync does not call it. P1 only checks for an open episode. An order that finds the vehicle already out of service reuses that status and writes no event (FleetR4OrderGate.cs:24-27, the FLT-48-AC6 case).
- **Scenario:**
  - P1: T-114 was put out of service from the asset page. The patrol's order is recorded, so the status is reused. Gina (work_orders.edit) marks T-114 "back up" on one of the order's repair work orders and it is in service with both repairs open.
  - P2: the same, but the vehicle went out of service on a work order (an episode), and the work order is verified and closed.
  - P3: a user with assets.edit retires the vehicle and reactivates it.
- **Fix:** run EnsureNoOpenOrderAsync for every asset in DecideWorkOrderReturnAsync (EquipmentR12.cs:331), in RecordAsync when `!change.Down` (AssetService.WorkOrderDowntime.cs:31), and in ReactivateAsync (AssetService.Status.cs:262). Alternatively refuse RetireAsync from out_of_service while an order or episode is open (:169).
- **Domain amplification:** **Yes.** It weakens a legal hard stop (the 49 CFR 396.9(c) order, FLT-48-AC2 "no override"; D4a).

### CS13-2. The FLT-42 overdue regulated block and warning are skipped on the same three paths (High)
- **Where:** the same paths as CS13-1. DecideOverdueAsync has only two callers (AssetService.Status.cs:138, CloseoutOutOfService.cs:98).
- **Scenario:** TRK-205, which carries fleet_public_road and an overdue bus test, is out of service. A downtime "back up", a verify-and-close or a reactivate returns it to service with no 409 return_blocked_overdue_regulated. In warn mode it returns with no reason, no supervisor notice and no assets.returntoservice.warned row.
- **Fix:** call DecideOverdueAsync and AnswerOverdueAsync per asset in EnsureEpisodeReturnGatesAsync (CloseoutOutOfService.cs:140-152; the request needs an overdueRegulatedReason per asset), in AssetService.WorkOrderDowntime.cs:31 and in ReactivateAsync.
- **Domain amplification:** **Yes.** It weakens the maximum-inspection-interval hard stop (396.17(c) source; FLT-42-AC2 "no override for any role").

### CS13-3. Attribute batch "correction" back-dates a value with no checks (Medium)
- **Where:** ClassPackRules.cs:227-236 (`else row.EditKind = Changed`), and AttributeValues.cs:278 (EnsureBatchAsync returns early for a correction).
- **What is wrong:** a correction on a date where no value starts becomes a back-dated "changed" row. The R-FIX2 R2-5 refusal never runs and no recompute is queued. The single route refuses this case (AttributeValues.cs:108-109). F1249 meant "a first value" for an attribute with no value at all, but the code does not check for that.
- **Scenario:** owner Delta from 1 March, Echo from 1 April. A batch correction dated 15 March rewrites who owned the vehicle in March.
- **Fix:** at :236 convert only when the code has no row with EffectiveFrom ≤ at, else 422. Or apply RefuseBackdatedChangeAsync to such items in EnsureBatchAsync.
- **Domain amplification:** likely. Vehicle record data is back-dated outside the correction flow. It is the same class as FX13-3-A2.

### CS13-4. Concurrent wrong signature PINs are not counted (Medium)
- **Where:** BadgePinCheck.cs:25, which loads the badge tracked with no row or advisory lock; the increment is at :47-53.
- **What is wrong:** the badge row_version makes a concurrent loser throw DbUpdateConcurrencyException, which answers 409, before its failed attempt and its security.sign_in_failed row are written. POST /fleet/dvir verifies before any record exists, so nothing serializes the guesses.
- **Scenario:** someone holding a badge session on a shared tablet sends waves of parallel PIN guesses. Each wave counts about one attempt, so the lockout allows roughly N times the threshold. Once the PIN is found, they sign DVIRs as the driver.
- **Fix:** `SELECT … FROM app.badge_token … FOR UPDATE` (or pg_advisory_xact_lock on org, user and "badge-pin") at :25, and count a concurrency loser as a failure.
- **Domain amplification:** possible. It weakens the control that stops a signature being given under someone else's identity.

### CS13-5. Fleet dashboard tiles sum only the first 200 vehicles (Medium)
- **Where:** PackDashboardPage.cs:178 asks for a page of 500. ReportRunner.cs:25 and :132 cap a page at 200, and the loop at :181-189 sums that one page.
- **Scenario:** a viewer with 260 vehicles sees "Open out-of-service orders", "Holds awaiting certification" and "Late-entry DVIRs this month" computed over 200 of them, with no truncation note.
- **Fix:** page through to Total, as ComplianceReports.cs:341-349 does, or sum from BoardRowsAsync. Mark the tile truncated when max_rows is hit.
- **Domain amplification:** **Yes.** A compliance figure is computed differently from the definition displayed.

### CS13-6. The board counts records by asset_id, not the effective vehicle (Medium)
- **Where:** FleetR4BoardSources.cs:171 (open orders), :179 (roadside due), :188 (outside copy), :207 (late DVIRs). The rule is Data/PackRecordVehicles.cs:8-11 ("every vehicle read ... the fleet board"), and FLT-58 R5 spec :58.
- **Scenario:** an open out-of-service order filed on T-114 is corrected by addendum to T-115. The board, and the tiles built on it, show 1 open order on T-114 and 0 on T-115.
- **Fix:** resolve candidates through PackRecordVehicles.EffectiveAsync and CorrectedToAsync at the four lines, as PacketSafetyKinds.cs:413-421 does.
- **Domain amplification:** **Yes** (a compliance figure).

### CS13-7. The vehicle-file cover sheet's figures disagree with the sections and the board (Medium)
- **Where:**
  - FleetR4CoverFinders.cs:111-119 (late_entries, files_on_hold): no site filter, and no hidden-type filter for files_on_hold.
  - :145-150 (outside_copy): reads the raw locked fields.
  - FleetR4VehiclePacket.cs:37-41 and :53-57: asset_id only. The sections include corrected-to records.
- **Scenario 1:** a copy on file added by addendum shows "missing" on the cover, but "on file" on the board.
- **Scenario 2:** "Files on legal hold: 3" in the items against "1" in the facts reveals two hidden or other-site records.
- **Fix:** pass the requester's view sites and hidden types into PacketItemQuery (ReportingR7Contracts.cs:28) and filter at :111-119. Apply addenda at :147 (PackSourceReports.cs:110 EffectiveAsync). Add CorrectedToAsync at FleetR4VehiclePacket.cs:39 and :55.
- **Domain amplification:** partly. The figure on a regulated packet differs from its label. The privacy part is a same-org count only.

### CS13-8. The single-record export keeps the target of a link to a hidden incident, and the re-check for another reader ignores the incident rule (Medium)
- **Where:** ExportService.cs:119 and :868-872 null the role only. Unlike PacketSafetyKinds.cs:219-220, there is no PackLinkRoleMask.HiddenTargetsAsync. The other-reader re-check is at ExportService.cs:323-333.
- **Scenario:** Quinn, who fails the incident rule, exports a review that has a link of kind incident. related.json and the records.packlink.added trail row carry the incident id.
- **Fix:** apply HiddenTargetsAsync at :119 and :435, and add the PackLinkRoleMask.Hides test at :333.
- **Domain amplification:** no (incident privacy, same org).

### CS13-9. PUT /assets/{id} back-dates attribute items and lets a non-person through (Medium)
- **Where:** AssetService.cs:288-290 (the protected change is compared with today's value) and :347, then ClassPackRules.cs:217 (`item.EffectiveFrom ?? from`).
- **Scenario:** an API key with assets.edit sends fleet_ownership with today's value, dated 20 January. It is not treated as a protected change, so there is no person check and no reason, and a back-dated "changed" row is written with actor kind system. A person can also future-date a value.
- **Fix:** strip EffectiveFrom from UpdateAsset attributes, or refuse any item not dated today with 422 (AssetService.cs:280).
- **Domain amplification:** likely (the FX13-3-A1/A2 class on a second route).

### CS13-10. A regulated PM completes as of a future inspection date (High)
- **Where:** PmRecordCompletion.cs:60-73 has no check against the site's today. The periodic_inspection_report inspection_date is checked for format only (PackRecordSupport.cs:316-317). InspectionService refuses a future date (:248, :655). ValidityDeriver.cs:77 and :109 have the same gap.
- **Scenario:** a report dated 20 December (a typo) is signed on 1 February. The 12-month PM's latest allowed date moves to 20 December of the next year, about 23 months after the last real inspection. The tracker inspection record is sealed with that future date.
- **Fix:** refuse a future date field at signing, or skip and audit in CompleteAsync after :73 when `local > SiteDateMath.Today(...)`. Apply the same at ValidityDeriver.cs:77 and :109.
- **Domain amplification:** **Yes.** It weakens the maximum inspection interval, and a regulated record carries a date after it was recorded.

### CS13-11. A vehicle correction (FLT-58) leaves the PM completion and the order on the wrong vehicle (High)
- **Where:**
  - PmRecordCompletion.cs:32: FieldAmendedAsync is a no-op, and :37/:43 complete on row.AssetId.
  - OpenOrderRecords at FleetR4RecordRules.cs:91-94 keys on asset_id.
  - ValidityDeriver follows the effective vehicle (:64, :107, :122-145), so the two sources disagree.
- **Scenario 1:** a periodic report filed on TRK-14 but really for TRK-41 is corrected. TRK-14 keeps a completed cycle, with its latest allowed date a year out, and TRK-41's PM is never completed.
- **Scenario 2:** an open order corrected from V1 to V2 never blocks V2.
- **Fix:** in FieldAmendedAsync, for the vehicle field (and the performed or date field), reverse the cycle this record completed and re-run CompleteAsync on the effective vehicle. Make OpenOrderRecords use EffectiveAsync and CorrectedToAsync. Move or refuse the out-of-service episode on an order correction.
- **Domain amplification:** **Yes** (the maximum-interval and out-of-service hard stops).

### CS13-12. One person removes a permit's LegallyRequired flag (RS-20 / FX13-4 CSE-21) (High)
- **Where:** WorkOrderTemplateService.cs:219-223. The only test is `p.UpdatedBy == actor`, and no work_orders.approve is checked. Compare FX13-4.md:43 and AC4, "a user without the verb gets 403". The route is ChecklistEndpoints.cs:60-61 (checklists.administer on all sites).
- **Scenario:** any template administrator other than the last editor turns off the hard stop in one call. No second person and no approve right are involved. The audit row then names this one person as the "approver".
- **Fix:** require work_orders.approve on all sites at :221 (403 otherwise). For real four-eyes control, draft and approve as in PackSiteSettingService. Audit the 409 refusal.
- **Domain amplification:** **Yes.** It weakens a legal hard stop (permit, domain rule 4).

### CS13-13. The out-of-service order acts on fields.vehicle while every clearance gate reads asset_id (High)
- **Where:** FleetR4RecordRules.cs:74-82 puts `fields.vehicle ?? row.AssetId` out of service. OpenOrderRecords (:91-94), the return gates, the disposal guard (FleetR4OrderGate.cs:83, :112) and the board (:171) use asset_id. assetId is optional, nothing ties the two values, and `vehicle` is not immutable on the order layout (fleet.pack.json:2422-2426).
- **Scenario:** an order is created from Records > New with no assetId (the asset_ref field is a text input, pack-pages.ts:417-419), or with assetId T-114 and vehicle T-115. The named vehicle goes out of service. Its return finds no open order, so there is no 409 official_order_open.
- **Fix:** in CreateCoreAsync after PackRecordService.cs:153, require fields.vehicle to equal req.AssetId, or set it from asset_id. Mark `vehicle` immutable on the order layout. Have CreatedAsync use row.AssetId only and require it.
- **Domain amplification:** **Yes** (the legal hard stop of the order).

### CS13-14. A field_change addendum on user_ref or document_ref fields is checked for UUID format only (Medium)
- **Where:** PackRecordService.cs:909-936. Only `vehicle` is checked (:921). PackRecordSupport.cs:332 checks only that the value parses as a Guid. There is no CheckLayoutValuesAsync: no org existence and no site.
- **Scenario:** a person with pack_records.edit adds an addendum to a signed periodic report setting inspector_user to another person, or to any uuid. The effective record now names an inspector who never signed, next to X's slot signature. The same works for tester, recorded_by, driver, employee and every document_ref.
- **Fix:** run CheckLayoutValuesAsync for reference kinds after :931. Refuse addenda on slot_signers fields once that slot is signed (no_addendum, or a rule next to :913).
- **Domain amplification:** likely. It alters the signature attribution of a signed regulated record.

### CS13-15. The generic POST /pack-records creates and signs DVIRs (Medium, ruling needed)
- **Where:** PackRecordEndpoints.cs:21-25 and CreateCoreAsync (:134-207) have no dedicated-create restriction for `dvir`. driver and reported_by are checked for org membership only.
- **Scenario:** a shop person with pack_records.create and sign posts a dvir naming driver Jamal with check_kind no_defect, then signs slot 1. That skips the held-vehicle no-defect refusal (FleetDriverService.cs:117-121) and the occurrence and coupling logic. The record becomes the vehicle's "last report".
- **Fix:** refuse generic create and status moves for a type with an IPackRecordIntakeHandler or a `dedicated_create` layout key, and bind driver to the actor. If shop-side DVIR entry is intended, the Orchestrator rules on it.
- **Domain amplification:** partial. A regulated record names a person who did not sign it.

### CS13-16. A superseded future-dated pack setting comes back into force (Medium)
- **Where:** PackSiteSettingService.cs:102-111 supersedes every approved row, whatever its date. PackSettingReads.cs:48-53 reads superseded rows and picks the latest effective_from ≤ day.
- **Scenario:** X is approved from 15 December. Y is approved from 1 December, so X is superseded. From 15 December X is in force again, with no approval in force.
- **Fix:** count a superseded row only until the effective_from of the row that replaced it. That needs supersedes_id set at insert, or an effective_to. Alternatively, at approve, also supersede later-dated approved rows and give them an end.
- **Domain amplification:** possible. A protected compliance setting changes without an approved decision.

### CS13-17. The retention_policies pack key bypasses the period-below-floor rule, and the shipped regulation-basis items have no floor (Medium, latent)
- **Where:** RetentionPoliciesPackHandler.cs:26-54 (Validate) and :118-124 (apply). Only a lowered floor is refused; the CSE-16 PeriodBelowFloor check (PackContentHandlers.cs:99-131) is not applied. The 7 Fleet items at fleet.pack.json:3249 ff. have basis regulation and no floor.
- **Scenario:** a later content version lowers 12 months to 1 month for the same group, and it loads with no refusal and no acknowledgment.
- **Fix:** apply PeriodBelowFloor and floor validation in Validate and apply. Require floors on regulation-basis items.
- **Domain amplification:** **Yes.** Retention of a regulated record can be shortened by data. Mitigation: every affected type is purge:false today.

### CS13-18. Clock-slot retention anchors from a field date ignore field-change addenda (Medium)
- **Where:** RetentionSlots.cs:97-99 (raw `Fields(r.Fields)`) and :318-322. RetentionAnchors' qualification.ended path does apply addenda.
- **Scenario:** inspection_date 10 January is corrected by addendum to 10 June. The slot anchor stays at 10 January, so the 14-month retention ends five months early and the record turns eligible_kept early.
- **Fix:** build Target.Fields from the effective fields at :97-99.
- **Domain amplification:** borderline. A retention figure is computed differently from the record's own data. It is not purgeable today.

### CS13-19. The M221 offline flags are not write-once in the DB (Low, latent)
- **Where:** M221_FleetOfflineFlagColumns.sql:13 and :16. There is no tg_immutable (M215:31 is the precedent), and ww_app holds UPDATE on app.pack_record (M089:73). The DVIR stays open until certification.
- **Scenario:** a future code path, or SQL in the tenant context, clears offline_unverified, and the DVIR shows as verified. Today the only writer is the create path (FleetDriverService.cs:142), and the dvir.offline_flagged audit row remains.
- **Fix:** an additive migration adding `platform.tg_immutable('offline_unverified','client_hold_as_of')`.
- **Domain amplification:** yes, latent. The server's integrity verdict on a regulated record could be altered.

### CS13-20. Role templates count a pack as on at a site switched off by an override (Low)
- **Where:** RoleTemplates.cs:124-125 (an org "on" row matches). The product rule is PackSwitchService.Effective (:307).
- **Fix:** resolve the effective state per pack.
- **Domain amplification:** no. The grant ceiling still holds.

### CS13-21. Approving a pack setting does not re-check the value against the content in force (Low)
- **Where:** PackSiteSettingService.cs:93-133. CheckValue runs only at draft (:75).
- **Scenario:** a draft made under an older minimum is approved after the content raises the minimum, so a value below the floor is in force.
- **Fix:** run CheckValue against ContentAsync at approve.
- **Domain amplification:** possible. Low today: the shipped bounds are 0 to 1440.

### CS13-22. GET /records/stamps?assetId= ignores each record's own site and hidden types (Low)
- **Where:** RetentionService.cs:690-702. Access is decided at the asset's current site. Records are selected by asset only.
- **Scenario:** after an asset moves, a Plant 2 user lists retention stamps of Plant 1 records and of hidden types. The leak is ids, type codes and dates only.
- **Fix:** filter by r.SiteId within the caller's records.view sites and by HiddenTypes; filter work orders by their site.
- **Domain amplification:** no.

### CS13-23. A close-time stamp can make a vehicle work order eligible before its disposal slot (Low, conditional)
- **Where:** RetentionStamper (:24-49, :63-82) and RetentionSlots.cs:207-242. The earlier stamp is never removed while a slot is unanchored.
- **Condition:** it needs an org-scope work_order policy.
- **Fix:** stamp NeverEligible while an applicable slot policy is unanchored.
- **Domain amplification:** possible (FLT-21-AC1 "no end date"). No deletion: purge is unsupported.

### CS13-24. FX13-3-D3 is fixed on the audit viewer list only (Low)
- **Where:** AuditServices.cs:157-173. GET /audit/events/{id} returns the pack_record_id of converted_to_incident rows. The audit packet (ExportService.cs:410-441) has no such mask.
- **Fix:** apply HiddenConvertedIncidentsAsync and WithoutRecordId in GetAsync and in AuditPacketAsync.
- **Domain amplification:** no (it reveals that an incident exists, never its fields).

### CS13-25. The ended date on deactivation uses the org's time zone, not the user's home site (Low)
- **Where:** UserAndRoleServices.cs:223 (BusinessDate.DateOfAsync). FLT-47 Design :51 says the home site zone.
- **Effect:** the ended date, and its retention anchor, can be one day early.
- **Domain amplification:** marginal.

## 3. Residuals (not defects; Tier 2 unless ruled otherwise)

**Schema**
- M213:72-76: a draft's value can change in the same UPDATE that approves it. The M095 precedent freezes that, and the service does not exploit it.
- M216:44-48: the certification reason was relaxed for every subject type, not just the DVIR repair certification. The Orchestrator should confirm the global scope.
- M217: an inserted anchor_date is not validated against its source.
- Two policies of one slot can now coexist, one class-filtered and one unfiltered.
- jsonb and text columns with no size bound: pack_config, completion_sources, basis_schema, and setting string values.
- M212: no DB check that blocker_id belongs to asset_id.

**Layout fields**
- fields.vehicle on periodic, bus and roadside records may name another site's vehicle while asset_id earns the credit (same fix as CS13-13).
- A document_ref can name any org document, at any site, to satisfy "copy on file" or evidence. Its content is reached only through the documents API.
- unit_asset_id is checked for org membership only.
- photo_file_id is never validated.
- responsible_brake_inspector accepts any active user and shows their qualification status.
- slot_signers values give an in-org user-id probe.

**Signing and PIN**
- R-SIG2 is still unreachable; hardening at RecordSigning.cs:380 is still advised.
- The convert-to-record person refusal writes no refusal row.
- Settings approve and withdraw give an in-org existence oracle (404 or 403).

**Reports**
- Board cell aggregates are gated by assets.view only.
- The outside-copies report has no hidden-type filter.
- The print shows raw fields, not the effective ones.
- The DVIR shop list comment promises a hidden-field mask that the code does not apply.
- Holds awaiting certification counts holds that are still active.
- The PM due notice uses EffectiveDueLocalDate while the board uses coalesce(effective, next).

**Assets and Work**
- ICheckHolds methods rely on their caller for the site check.
- A regulated clock on a multi-asset work order closes when any one of its assets is disposed.
- OverdueRegulatedReader lists asset-subject clocks only.
- WorkOrderTimelineSource shows the order title with assets.view.
- A service account with users.administer can deactivate a user and so end qualifications.
- The qualification end date can be back-dated, which anchors evidence retention early.

**Carried from FX13-3 (still open)**
- The bootstrap role password appears in statement text.
- The Fleet queries filter by tenant through RLS only.
- Extreme inputs give 500s (calculations window_days, meter supersede over 1e14, MeterHistory paging).
- `$` versus `\z` in the identifier checks.
- The F522/F893 ruling text needs correcting.

**Tripwire**
- The `\b396\.\d+|\bappendix\s+A\b` pattern is easy to word around. It is a tripwire, not a control.
- The pack-settings validator does not check a setting's verb, min, max or default.

## 4. What I did not read

- **Files and routes:**
  - FleetDriverService.cs in full (read: 60-130, 296-460, 480-570, 636-760, 825-1080).
  - BadgeService.cs outside 255-360.
  - RecordPacketService.cs outside the diff.
  - PacketSafetyKinds.cs 1-200 and 450-628 outside the diff.
  - The CoverSheet.cs tail.
  - The documents read and download routes.
  - Files and photo serving.
  - DeadlineClocks.CloseCoreAsync.
  - PmCompletionListener.
  - InspectionShared.CreateInstanceAsync.
  - The pack-flag clear path.
  - ReviewTaskService beyond the cited lines.
  - The frontend detail and print rendering of reference ids.
  - mobile/ (unchanged in Run 13).
- **Tests:** the test projects, except the Run 13 support classes used for staging.
- **Not verified:**
  - Whether the audit writes share the request's transaction (assumed from the existing pattern).
  - POST /users/{id}/deactivate route guard (only its return shape changed).
  - docs/audit/table-registration.md.
  - Migrations M090 and M094, for the slot-2 interaction.
- **Not run:** SonarQube and every live check (RLS denial, trigger firing).

## Supplement: R5 SharedKernel, Identity, Retention (head 6bf2429a)

**Why.** The R5 security runs could not read the diff of these areas. This supplement reads every R5 change (range 38f536c8..6bf2429a; commits 8c282fbb, 47f7aea4, 6bf2429a) under SharedKernel, Identity, Retention and the R5 Data files.

**Method.**
- The code was read at commit 6bf2429a through `git show` and `git diff` only; the working tree was not read.
- The checklist was: tenancy and site scope, person-only regulated writes, audit in the same transaction, privacy of hidden types and incidents, retention, secrets and PII in logs, concurrency, and input bounds.
- No build, test, server, database or git write was used.
- Findings CS13-1 to CS13-25 and the items already being fixed are not repeated. Those items are: the converted_to_incident mask on audit detail, the exports contract, the two-certifier acknowledgement, the notifier fallback after exclusion, the LegallyRequired author, the FleetDriverService occurred/verdict instant, the shop list cut before visibility, the CorrectedToAsync case, and the PackPmDueNotices loop lookups.

**Staged tests.** Every new finding of Medium or higher has a red-first test staged in `Runs\Run13\work\dev_scratch\files\g4_cs_supp_staged\`, with a README.

### S.1 Coverage (23 files)

| File | Verdict | Reason (file:line at 6bf2429a) |
|---|---|---|
| SharedKernel/RegulatedActorGuard.cs | Safe | Comment only (F1066, RS-21). RefusedSources is unchanged (:23). |
| Identity/ProcedureTraining.cs | Safe | The document pick is now deterministic: first active link by creation time, then id (:264). The warning key always includes the requirement id (:349). This is read-only and has no write path. |
| Identity/QualificationRequirements.cs | Safe | The dedupe key gains the requirement id (:453), so one notice and one audit row are written per requirement, in the signing's unit. The residual "the notice body carries a raw reason" is already listed. |
| Data/AppDbContext.cs, HandWritten/Run13FleetR3.cs, HandWritten/Run13FleetR5.cs, Migrations.cs | Safe | Mapping, comments and registration only. |
| Data/Migrations/Sql/M221_FleetOfflineFlagColumns.sql | Safe, residual | Two additive columns on an RLS table, with no data change. The DB has no write-once guard (already CS13-19). |
| Data/PackAuditVisibility.cs | Safe | Review-task events about a hidden record are masked (:65-67). PackLinkRoleMask has a single incident rule (:385), and only untracked copies are changed (:391-407, :435-442). HiddenTargetsAsync binds ids and codes through LINQ (:412-421). |
| Data/PackRecordVehicles.cs | Safe, residual | Pick takes the latest addendum by time, then by sequence (:29). The reads are tenanted by RLS only (carried). Residual R-S1. The case issue in CorrectedToAsync (:61) is a known item. |
| Data/PackComponentSets.cs | Safe | Fails closed: an undated result sorts first and fails the set (:106, :110). |
| Retention/FleetR5Rules.cs | **DEFECT CS13-26** | Unverified (:34-36) has no bound on holdCheckAsOf. NoAddendumFields (:49) is a pure read of the layout. |
| Retention/FleetDriverService.cs, offline verdict | **DEFECT CS13-26** | :249-261 never compares holdCheckAsOf with the capture or the receipt. The hold history is read under the asset row lock (:100), so it is consistent with any hold placed at the same moment. |
| Retention/FleetDriverService.cs, notices | Safe | The defect notice names the group codes, not the free text (:190). The pending and offline notices name only the vehicle tag and name. One records.packnotice.sent row is written per report (:232). The escalation rule check is organization-wide, which matches the rule's own scope (:203; EscalationRule has no site). |
| Retention/FleetDriverService.cs, CertifyAsync | Safe | The person-only gate runs first and its refusal row is required (:426, then PackRecordR12Support.cs:309). The record is locked (:347). The pending-notice acknowledgement is tracked and audited on the report (:588-606). The acknowledgement for two certifiers is a known item. |
| Retention/FleetDriverService.cs, ReportAsync and ShopListAsync | Safe | The shop read goes through VisibleAsync (:313). A hidden report returns the unknown-id 404, with no fallback to the driver view. The cut before visibility (:396-399) is a known item. |
| Retention/FleetDriverService.cs, held refusal text | Safe | The text is built from pack data (the banner). No user text is added. |
| Retention/PackRecordService.cs | Safe, residual | `prepare` is reachable only from CreateInternalAsync (:120, :181), so the generic create cannot set the offline columns. no_addendum is applied before the value is parsed (:913). A vehicle correction needs edit and sign at the vehicle's site and sign at the record's site, and an unknown vehicle returns 404 (:921-927). Residual R-S2. |
| Retention/PackRecordLinksEntries.cs | Safe | A controlled document resolves to its register site (:211). ControlledDocument.SiteId is `Guid?` (Run9R5.cs:138), so no Guid.Empty passes. A document with no site is linked only by a caller who views records at all sites (:212). |
| Retention/PackRecordR12Support.cs | Safe | WriteRequiredAsync (:309): a failed refusal row now fails the call. |
| Retention/PackPmDueNotices.cs | **DEFECT CS13-27 (Low)** | :41-44 gate on content that falls back to the organization's pin when the pack is off at the site. The org scope is required (:25). lead_time_days is bounded 0 to 365 by the DB (M047:106), so AddDays cannot overflow. The loop lookups (:39-49) are a known item. |
| Retention/FleetR4RecordRules.cs (fix round 2) | Safe | The order's asset_field vehicle must be at the record's site, at prepare (:53) and again at create (:77). The status verb is checked again at the record's site. CS13-13 (asset_id against fields.vehicle) stands. |
| Retention/FleetR4CoverFinders.cs (fix round 2) | Safe | The LIKE pattern was replaced by jsonb_path_exists with a bound parameter (:31, :40). No injection is possible. |
| Retention/PackRecordPrintService.cs (fix round 2) | Safe | "Signed" now means locked (:33). The set and its validity are read from the root record (:39). Hidden fields are still removed. |
| Retention/RetentionService.cs (fix round 2) | Safe | A stamps read with no asset needs an own records.view grant on all sites, and fails closed (:685). |
| Retention/RetentionSlots.cs, RetentionPoliciesPackHandler.cs (fix round 2) | Safe, residual | The `only` read is narrowed by id (:97, :357). The handler change is a comment that records a known limit: anchor_event_b is not stored, and anchor_kind is checked only by the DB CHECK. |

**Counts.**
- 23 files read: 1 SharedKernel, 2 Identity, 8 Data, 12 Retention. FleetDriverService is split into 4 rows, so the table has 27 rows.
- Verdicts: 15 Safe, 5 Safe with a residual, and 2 new findings (CS13-26 Medium, CS13-27 Low).

### S.2 New findings

#### CS13-26. The offline verdict accepts a hold check made after the capture, so a report made against an unknown hold is stored as verified (Medium)

**Where:**
- FleetDriverService.cs:251-253 takes holdCheckAsOf and clientCapturedAt with a format check only (DvirContracts.cs:59).
- PackOfflineHoldRule.Unverified, FleetR5Rules.cs:34-36: when asOf is later than the capture, `capturedAt - asOf` is negative, so the report is never stale. When asOf is later than the receipt, the window (asOf, receivedAt] is empty, so no hold is ever found.
- The device's instant is then stored as fact in client_hold_as_of (FleetDriverService.cs:142).

**Scenario:**
1. T-114 is held at 13:50 for a brake defect, and the hold is lifted at 13:55.
2. A driver's tablet last refreshed its hold cache at 07:00, but its clock runs about 9 hours fast (or a modified client sends a later instant).
3. A report captured at 14:10 is replayed at 14:30 with holdCheckAsOf 23:00.
4. The server stores the report with offline_unverified false and client_hold_as_of 23:00, which is after the record existed. No records.packrecord.offline_flagged row is written, and the shop lead is not asked to confirm the vehicle in person.

The same report sent with holdCheckAsOf 13:40 is flagged (FLT60_AC6). The flag is meant to be the server's own verdict (FL24, "a client claim is ignored"), but it becomes the client's choice.

**Second gap (ruling needed):** a replay that carries clientCapturedAt but no holdCheckAsOf is never flagged (FleetR5Rules.cs:34; "a web entry needs none"). The server cannot tell such a replay from a web entry. The Orchestrator should rule whether a capture older than the late margin with no holdCheckAsOf is flagged.

**Mitigation today:** neither frontend/ nor mobile/ sends these fields at 6bf2429a. The gap is reachable through the API only, until the 1b offline client ships.

**Fix:**
- Refuse 422 on holdCheckAsOf when it is later than clientCapturedAt or than the server's now, allowing the layout's FutureToleranceMinutes. Refuse clientCapturedAt later than now plus the same tolerance.
- Or keep the request and flag it, with reason `hold_check_after_capture`, by returning true in Unverified when `asOf > capturedAt`.

**Domain amplification:** possible. The server's integrity verdict on a regulated DVIR can be steered by the client, and the record stores a device instant later than its own receipt. It is the same class as CS13-19 (that flag can be altered) and FX13-3-C1 (a client date taken as fact).

**Staged tests:**
- Unit/Run13/G4CsSuppOfflineRuleTests.cs: 2 red tests and 1 control.
- Integration/Run13/G4CsSuppOfflineTests.cs: 1 red test and 1 control. It accepts either fix.

**Overlap note:** if the known item "FleetDriverService occurred/verdict instant" already covers bounding holdCheckAsOf, merge this finding into it. As written here, this finding covers holdCheckAsOf against the capture and the receipt. It does not cover occurredAt against clientCapturedAt.

#### CS13-27. Pack PM due notices go out at a site where the pack is switched off (Low)

**Where:**
- PackPmDueNotices.cs:41-44 sends only when the content in force names a due_notice.
- PackSettingReads.ContentAsync (PackSettingReads.cs:30-38) falls back to the organization's switch-on pin, then to the newest pin, when the site's own switch is not on. So the notice is sent for PM instances at a site that has switched the pack off.

**Scenario:** the Fleet pack is on for the organization but off at Plant 2, and a pack PM instance remains active there. The fleet_inspection_due audience at Plant 2 is told "TRK-9: Periodic inspection is due on ...", or the site's Administrators are told if the type has no holders.

**Fix:** skip an instance whose site does not have the pack on, using PackSwitchService.Effective, the same rule as CS13-20.

**Domain amplification:** no. It is a notice only and states no compliance status.

### S.3 Residuals (Tier 2 unless ruled otherwise)

- **R-S1.** PackRecordVehicles.Pick (:21-36) takes any uuid in a field_change on `vehicle`, whatever the field's kind. The R5 site check runs only when the kind is asset_ref (PackRecordService.cs:921). Every shipped `vehicle` field is asset_ref, so this is latent. Addenda stored before R5 (any text, per r5_contract item 3) become effective vehicles with no new check.
- **R-S2.** The corrected-to vehicle can be any asset of the organization, including one that is not a vehicle class or is retired or disposed (PackRecordService.cs:922-924).
- **R-S3.** The staleness limit is the organization's rule setting (FleetDriverService.cs:254-256), but FleetR5Rules.cs:26 says "the site's staleness limit". When the setting has no value, the call fails with a 500 after the PIN has been verified.
- **R-S4.** clientCapturedAt or holdCheckAsOf at the edge of the DateTimeOffset range (for example 0001-01-01T00:00:00+14:00) makes ToUniversalTime throw, giving a 500 (FleetDriverService.cs:127, :252-253). This is the carried "extreme inputs give 500s" class.
- **R-S5.** PackPmDueNotices.cs:42-43 takes the first pm_definitions item that matches any record type of the schedule, not the definition that made the schedule. The shipped content has one record type per definition, so this is latent.

### S.4 What I did not read

- AudienceNotifier.SendAsync and LogSentAsync (Notifications module; their payloads were not checked).
- IRefusalAudit.WriteRequiredAsync and its unit.
- R5Reads.SiteOfAssetAsync, PackComponentSets.RootOfAsync and PackRecordService.VisibleIdsAsync beyond their call sites.
- The DvirContracts change, outside line 59.
- The tests, the frontend and mobile, except a grep for holdCheckAsOf.
- Not verified: whether the audit writes share the request's transaction. This is assumed from the existing pattern, as in section 4.

## Resolution (Developer fix loop, 2026-11-23; commit pending on feature/20261121-wrenchwell-run13)

**Markers:**
- **fixed:** the code is changed and the named test was shown red, then green.
- **live-auth-owed:** the proof is static, or a service-level test only, not a live signed-in walk.

Every fix is local and no route is added. Schema: M222, additive. Pack content: Fleet 1.0.7.

| Finding | Disposition | Where | Test (red, then green) |
|---|---|---|---|
| CS13-1 P1 | fixed | AssetService.WorkOrderDowntime.cs, RecordAsync: a back up without a sign-off runs EnsureNoOpenOrderAsync first. | G4CsReturnPathTests.CS13_1_GivenOpenOrderOnReusedStatus_WhenDowntimeBackUp_Then409OrderOpen. The control CS13_1_NC was green both times. |
| CS13-1 P2 | fixed | CloseoutOutOfService.cs, EnsureEpisodeReturnGatesAsync: the order stop runs per asset before any write (verify, remote verify, self-certify). | G4CsReturnPathTests.CS13_1_GivenOpenOrderOnReusedEpisode_WhenVerifiedAndClosed_Then409OrderOpen. Copy-in fix: the set-up gives the self-certification its reason. |
| CS13-1 P3 | fixed | AssetService.Status.cs, ReactivateAsync: the order stop and the overdue decision. | G4CsRecordTests.CS13_1_P3_GivenOpenOrder_WhenRetiredThenReactivated_ThenNeverInService |
| CS13-2 | fixed | The same three paths call DecideOverdueAsync and AnswerOverdueAsync. The downtime and reactivate requests gain an optional overdueRegulatedReason. The verify routes take no reason, so in warn mode they answer 409 reason required. | G4CsReturnPathTests.CS13_2_GivenPublicRoadOverdue_WhenDowntimeBackUp_Then409Blocked and CS13_2_GivenWarnModeOverdue_WhenDowntimeBackUp_Then409ReasonRequired |
| CS13-3 | fixed | ClassPackRules.cs: a batch correction with no chain head becomes a first value only when the attribute has no value at all. Otherwise it answers 422 on effectiveFrom. | G4CsIntegrityTests.CS13_3_GivenNoChainHead_WhenBatchCorrectionBackdated_Then422AndHistoryKept. The control CS13_3_NC was green. |
| CS13-4 | fixed, live-auth-owed | BadgePinCheck.cs: the badge row is read FOR UPDATE. | G4CsIntegrityTests.CS13_4_GivenParallelWrongPins_WhenPosted_ThenEveryGuessCounted was already green before the fix, because the race did not reproduce on this machine. The lock is static proof. |
| CS13-5 | fixed | PackDashboardPage.cs, DatasetFlagCountAsync: pages through to Total, up to the report's row cap. | G4CsIntegrityTests.CS13_5_GivenMoreThanOnePage_WhenTileRead_ThenAllVehiclesSummed |
| CS13-6 | fixed | FleetR4BoardSources.cs: OnVehicleAsync (the effective vehicle) in the four columns. | G4CsIntegrityTests.CS13_6_GivenOrderCorrectedToAnotherVehicle_WhenBoardRead_ThenCountedOnEffectiveVehicle |
| CS13-7 | fixed | FleetR4CoverFinders.cs: the flag item reads the effective vehicle and the effective fields; the count item reads the effective vehicle, the requester's hidden types and the requester's view sites. FleetR4VehiclePacket.cs: the facts use the effective vehicle. | G4CsIntegrityTests.CS13_7_GivenCopyAddedByAddendum_WhenPacketBuilt_ThenCoverMatchesBoard |
| CS13-8 | fixed | ExportService.cs, DropHiddenLinkTargetsAsync, in the single-record export and the audit packet. The other-reader check applies the incident rule to the record's links. | G4CsIntegrityTests.CS13_8_GivenIncidentKindLink_WhenNonIncidentViewerExports_ThenTargetNotInFile |
| CS13-9 | fixed | AssetService.cs, UpdateAsync: an attribute item dated other than the site's today answers 422. | G4CsRecordTests.CS13_9_GivenKey_WhenPutBackdatesProtectedAttribute_ThenRefusedNothingWritten. Copy-in fix: the premise of the last assertion is corrected. |
| CS13-10 | fixed (choice: refuse) | PmRecordCompletion.cs, CompleteAsync: a performed date after the site's today refuses the final signature with 422 pm_performed_date_in_future. The signature rolls back, and the date is corrected first. Refusal was chosen over "complete as of today" because that would record a date the inspection did not have. | G4CsRecordTests.CS13_10_GivenFutureInspectionDate_WhenSigned_ThenPmNotAdvanced |
| CS13-11 | fixed | PmRecordCompletion.cs, FieldAmendedAsync, moves the completion: it restores the wrong vehicle's instance from the cycle's advance snapshot, adds one correction element to the frozen regulated cycle, writes scheduling.pmcycle.completion_moved, then completes the PM of the effective vehicle. ClosedAsync reads the effective vehicle. OpenOrderRecords reads the effective vehicle. An open order corrected to another vehicle puts that vehicle out of service (FleetR4RecordRules.FieldAmendedAsync). | G4CsRecordTests.CS13_11_GivenVehicleCorrection_WhenPmRead_ThenCompletionFollowsEffectiveVehicle |
| CS13-12 | fixed | WorkOrderTemplateService.cs, UpdatePermitAsync: needs work_orders.approve on every site (403 otherwise) and a person other than the author of the value in force (409 otherwise). Both refusals are audited (workorders.legalflag.refused). | G4CsRecordTests.CS13_12_GivenNoApproveVerb_WhenLegalFlagCleared_Then403 |
| CS13-13 | fixed | PackRecordService.cs, CreateCoreAsync: the sets_out_of_service vehicle sets assetId when none is sent, and a different assetId answers 422. FleetR4RecordRules.CreatedAsync acts on asset_id only. | G4CsRecordTests.CS13_13_GivenOrderWithoutAssetId_WhenVehicleReturned_ThenStillBlocked and CS13_13_GivenVehicleDiffersFromAsset_WhenOrderCreated_Then422 |
| CS13-14 | fixed | PackRecordService.cs, AddAddendumAsync: reference fields are checked by CheckLayoutValuesAsync. A slot_signers field of a signed slot answers 422 addendum_field_locked. | G4CsRecordTests.CS13_14_GivenSignedReport_WhenInspectorAddendumNamesUnknownUser_Then422 |
| CS13-15 (F1293) | fixed | PackRecordService.cs, CreateCoreAsync: a type with a registered IPackRecordIntakeHandler is refused with 422 on recordTypeCode, naming its route (the handler's CreateRoute). No type code is named in PackRecord*.cs. | G4CsRecordTests.CS13_15_GivenGenericCreate_WhenDvirNamesAnotherDriver_ThenRefused |
| CS13-16 | fixed | PackSettingReads.cs, ResolveAsync: a superseded row counts only until the start date of a later approval. | G4CsSettingsRetentionTests.CS13_16_GivenSupersededFutureSetting_WhenItsDateArrives_ThenNotBackInForce |
| CS13-17 | fixed | RetentionPoliciesPackHandler.cs, Validate and ApplyAsync: the floor's shape is checked, a regulation-basis item states a floor, and PeriodBelowFloor applies. fleet.pack.json 1.0.7: the seven regulation items state a floor equal to their cited period. This follows the record_types retention items, so no new value is invented. | Structural G4CsRetentionFloorTests, parts 1 and 2 |
| CS13-18 | fixed | RetentionSlots.cs, TargetsCoreAsync: field anchors read the effective fields. | G4CsSettingsRetentionTests.CS13_18_GivenInspectionDateCorrected_WhenSlotsRun_ThenAnchorFollowsAddendum |
| CS13-19 | fixed, live-auth-owed | M222_FleetOfflineFlagImmutable.sql: tg_immutable on offline_unverified and client_hold_as_of. | G4CsSettingsRetentionTests.CS13_19_GivenOfflineFlag_WhenAppRoleUpdates_ThenRefused was already green before M222, because another trigger on the signed DVIR refused the update first. The trigger is static proof. |
| CS13-20 | fixed, live-auth-owed | RoleTemplates.cs, PacksOnAtAsync: the effective switch (the site override, else the organization's state). | No new test (static). |
| CS13-21 | fixed, live-auth-owed | PackSiteSettingService.cs, ApproveAsync: CheckValue runs against the content in force. | No new test (static). |
| CS13-22 | fixed, live-auth-owed | RetentionService.cs, StampsAsync(assetId): records are filtered by their own site (records.view) and by hidden types. | No new test (static). |
| CS13-23 | left | It arises only with an org-scope work_order policy, and the fix changes the retention stamper, a shared core file (stack-rules section 5). For the Orchestrator. | n/a |
| CS13-24 | fixed | AuditServices.cs, GetAsync, uses the list's MaskAsync. The ExportService audit packet applies the same mask. One helper in Data: PackLinkRoleMask.HiddenConvertedIncidentsAsync and WithoutRecordId. | G4CsRelayTests.Relay2_GivenRequestConvertedToHiddenIncident_WhenAuditDetailRead_ThenRecordIdMasked |
| CS13-25 | fixed, live-auth-owed | UserAndRoleServices.cs, DeactivateAsync: the ended date is the date at the user's primary site, else the organization's date. | No new test (static). |
| CS13-26 (F1294) | fixed | FleetDriverService.cs, PostAsync, answers 422 when: holdCheckAsOf is after the capture; holdCheckAsOf is after now plus the layout's future tolerance; or clientCapturedAt is after now plus that tolerance. A request with clientCapturedAt and no holdCheckAsOf is flagged hold_check_missing and audited. One instant serves occurred and the verdict (relay nit 7). FleetR5Rules.PackOfflineHoldRule treats a later check as unverified. | Integration: G4CsSuppOfflineTests.CS13_26_GivenAsOfAfterReceipt_WhenPosted_ThenRefusedOrFlagged; the control was green. Unit: G4CsSuppOfflineRuleTests, 2 red tests; the control was green. |
| CS13-27 | fixed | PackPmDueNotices.cs: decides by the pack's effective switch at the instance's site. The loop lookups are hoisted (relay nit 7). | G4CsRelayTests.CS13_27_GivenPackOffAtSite_WhenReminderRuns_ThenNoDueNotice |
| Relay 1 (F1292) | fixed (test side) | Run9 R5PermitTests.PEN34_AC4 and R5FixTests.R5_7 place the expiries from the database's seconds to site midnight (F1292Placement), so every placement shares the claim's site date. | Not reproducible red on demand: it needs a run within about a minute of site midnight. |
| Relay 2 | fixed | As CS13-24. | As CS13-24. |
| Relay 3 | fixed | GET /exports is a bare array, with the X-Truncated and X-Truncated-At headers. exports.ts reads the headers. The R5 edit of ExportSiteScopeTests is reverted. | G4CsRelayTests.Relay3_GivenApiKey_WhenExportsListed_ThenBareArray; FleetR5Fx134Tests AC6, edited to read the headers. |
| Relay 4 | fixed | FleetDriverService.cs, CertifyAsync: no acknowledgement while a defect awaits its second certifier. | G4CsRelayTests.Relay4_GivenTwoRequiredCertifications_WhenFirstGiven_ThenPendingNoticeStaysOpen |
| Relay 5 | fixed, live-auth-owed (service-level test) | AudienceNotifier.cs: falls back only when the audience has no holder before the exclusion. | G4CsRelayTests.Relay5_GivenOnlyHolderIsExcluded_WhenNotified_ThenNoFallback. The control Relay5_NC was green. |
| Relay 6 | fixed | WorkOrderTemplateService.cs: the author is the actor of the template's latest hard-stop change row, else its creator. | G4CsRelayTests.Relay6_GivenAuthorFlippedThenOtherRenamed_WhenAuthorFlipsAgain_Then409 |
| Relay 7 (nits) | 4 fixed, 1 left | Fixed: one instant (FleetDriverService); the shop list filters for visibility before the cut; CorrectedToAsync compares as a uuid; the PackPmDueNotices lookups are hoisted. Left: ExportService already decides truncation after the visibility filter, except the page-cap probe, which reads unfiltered rows; filtering it would mean an unbounded scan. | Covered by the chains. |
| Relay 8 | fixed (test side) | FX13_3_C1 asserts exactly 422. Two cases are added: a matching asOfDate is accepted, and a differing asOfDate sent without occurredAt is refused. | FX13_3CalcSupersedeTests. The fix was already in, so these are hardening tests, green on arrival. |

**Residuals for the Orchestrator (no change, per ruling):**
- M216: the certification reason is relaxed for every subject type.
- M213: a draft's value can change in the UPDATE that approves it.
- The qualification end date can be back-dated.

**New residual from CS13-11:**
- The moved-off vehicle's regulated cycle stays completed, because M049 freezes it. Its instance is restored.
- The next completion by a record on that due takes a numbered cycle key (PmRecordCompletion.OpenCycleAsync).
- The PM generator's own insert at that due still meets the old key (ON CONFLICT DO NOTHING), so no generated work order appears for that one due.
- The due dates and the overdue state still carry the stop.

**Code review round 1 (Developer self-review of 4c78dc0c, 2026-11-23; commit pending on feature/20261121-wrenchwell-run13).** Five findings, each
fixed locally, red first (ruling F1295 applied to CR1-2). No schema (M001 to M222 untouched), no pack content change, no route added. Event added: records.oosorder.vehicle_moved.

| Item | Disposition | Where | Test (red, then green) |
|---|---|---|---|
| CR1-1 (follows CS13-26, F1294) | fixed | FleetDriverService.cs, PostAsync: one instant, `captured = clientCapturedAt ?? occurredAt`, serves the bounds checks and OfflineVerdictAsync (its parameter is now the capture). A request with no clientCapturedAt and no holdCheckAsOf is a web entry, not flagged (F1294 as ruled). | G4Cr1Tests.CR1_1_GivenCaptureAfterOccurred_WhenReplayed_ThenVerdictJudgesCapture (red: offline_flagged captured_at was the occurredAt three days earlier) and CR1_1_GivenStaleAtCaptureOnly_WhenReplayed_ThenFlaggedStale (red: not flagged). The control CR1_1_NC (web entry) was green both times. |
| CR1-2 (follows CS13-11; ruling F1295) | fixed, fail safe (Tier 1 candidate) | FleetR4RecordRules.cs, FieldAmendedAsync: V1 is never returned automatically; when no other open order of the type holds V1, records.oosorder.vehicle_moved is written on the order (both vehicles, V1's status). Audit only: no Fleet notification type fits (a new one would be content 1.0.8). F1295: the WOM-47 sign-off is not loosened (a first status-route release was reverted). OutOfServiceEpisodes.cs, OpenByOrderOfAsync, matches the order's repair work order on the order's EFFECTIVE vehicle, as the CS13-11 rule does, so V2 returns through the repair work order's return to service with its sign-off. | G4Cr1Tests.CR1_2_GivenOrderCorrectedToAnotherVehicle_WhenMoved_ThenFirstStaysOutAuditedAndSignoffStillRequired (red at first: no vehicle_moved row). Now: V1 stays out of service, the row exists, V1's plain status return is 409 signoff_required (not official_order_open, so no order holds it) and V2 is 409 official_order_open. CR1_2_GivenCorrectedOrderCleared_WhenRepairWorkOrderReturnsSecondVehicle_ThenInService: red (409 wo_asset_not_out_of_service), then green. |
| CR1-3 (follows CS13-2) | fixed | CloseoutContracts.cs: an optional OverdueRegulatedReason on VerifyCloseoutRequest, VerifyRemoteRequest and CompleteCloseoutRequest (self-certification). CloseoutOutOfService.cs, EnsureEpisodeReturnGatesAsync: passes it to DecideOverdueAsync and returns the decisions. CloseoutService.cs: the three routes answer them with AnswerOverdueAsync after their writes, in the same unit. Frontend: wo-verify.ts (verify and remote verify) and wo-closeout.ts (self-certification) show the reason field only after the 409; strings-cr1.ts is lazy. | G4Cr1Tests.CR1_3_GivenWarnModeOverdue_WhenVerifiedAndClosedWithReason_ThenReturnedAndNoticeSent (red: 409 even with the reason. TRK-101 is low risk, so the completion self-certifies and carries the reason). CR1_3_GivenSeparateVerifier_... (TRK-101 safety-critical by set-up SQL, so verify-and-close itself is exercised; written after the fix, green). Angular: wo-verify-cr1.spec.ts, 2 of 3 red, then 3 green. Test edit: Run12 RFH3CloseoutGateOnceTests invokes the gate method by reflection, so it now passes a null reason (commented). |
| CR1-4 (nit, relay nit 7) | fixed | PackRecordVehicles.cs, CorrectedToAsync: filters in SQL on lower(translate(new_value #>> '{}', '-{}()', '')) against the vehicle's 32 hex digits, with no in-memory parse. | Structural Run13G4CodeReviewR1Tests.CR1_4 (red on the HEAD source). Integration G4Cr1Tests.CR1_4_GivenUpperCaseVehicleCorrection_WhenReturned_ThenOrderCountsOnCorrectedVehicle (an upper-case stored uuid; green both times, because the old in-memory parse handled case). |
| CR1-5 (nit, follows CS13-4) | fixed; live-auth-owed marker on CS13-4 cleared for the service level | BadgePinCheck.cs, CheckAsync: refuses to run outside an open tenant-scope transaction (InvalidOperationException). The refusal path already commits in its own unit: PackPinSigning runs the check through RecordsSideEffects, which commits before the caller answers 403. | G4Cr1Tests.CR1_5_GivenNoOpenUnitOfWork_WhenPinChecked_ThenRefusesToRun (red: TenantContextRequiredException, which already failed closed). CR1_5_GivenParallelWrongPinsWithUnitsHeldOpen_WhenChecked_ThenCountedAndLocked: green with FOR UPDATE; red with FOR UPDATE removed for the demonstration (DbUpdateConcurrencyException); then restored. |

**Discovered while fixing CR1-2, fixed by ruling F1295:** OutOfServiceEpisodes.OpenByOrderOfAsync matched the order's repair work order on
`pack_record.asset_id`, so after a V1 to V2 correction, V2 could not be returned from the order's repair work order. It now matches the effective vehicle (row CR1-2).

**Open limitation for the Orchestrator (F1295 item 4; read only, no route built):** once a correction moves an order off V1, no route lets a person give
the WOM-47 sign-off for V1's episode that the order opened:
- The status route and the downtime back up answer 409 signoff_required: OpenOrderAsync is Guid.Empty for an order-opened episode, and the downtime route never sends a sign-off.
- The work order return to service and verify-and-close need an episode of that work order, or an order whose effective vehicle is V1.
V1 fails safe: it stays out of service until an administrator acts. A side door exists that is not specific to V1: retire, then reactivate. RetireAsync
has no guard for out of service or an open episode, and ReactivateAsync runs only the open-order stop and the overdue decision. So this path returns any
episode-held asset to service with no sign-off. This is the CS13-1 P3 path; the alternative fix named there, refusing RetireAsync from out of service
while an episode is open, was not taken. It predates this round; it is for the Orchestrator's disposition.

**Code review round 2 (Developer self-review of b8f1df4a, 2026-11-23; commit pending on feature/20261121-wrenchwell-run13).** Six findings, each
fixed locally, red first, by Developer decision (ruling F1296 applied to CR2-1). No schema (M001 to M222 untouched), no pack content change, no
route added, no event added. Tests: integration G4Cr2Tests, structural Run13G4CodeReviewR2Tests.

| Item | Disposition | Where | Test (red, then green) |
|---|---|---|---|
| CR2-1 (follows CS13-26 and CR1-1; ruling F1296 refining F1294) | fixed | FleetDriverService.cs, OfflineVerdictAsync: a request with clientCapturedAt and no holdCheckAsOf is flagged hold_check_missing only when the receipt (now) minus the capture is more than the organization's hold status staleness limit, the limit the offline rule already applies. Otherwise it is not flagged and no offline_flagged row is written. | G4Cr2Tests.CR2_1_GivenCaptureNowWithoutHoldCheck_WhenPosted_ThenNotFlagged (red: offline_unverified true). The control CR2_1_NC (capture 65 minutes before the receipt, limit 60: flagged hold_check_missing, one row) was green both times. |
| CR2-2 (follows CS13-27) | fixed (refactor; the no-row behaviour was already Effective's) | PackPmDueNotices.cs: "pack on at the site" is IPackSwitches.IsActiveAsync (PackSwitchService.ActiveAsync, which applies PackSwitchService.Effective), once per site. The job no longer reads app.pack_switch itself. With no switch row, Effective says off, so no notice is sent. | Structural Run13G4CodeReviewR2Tests.CR2_2 (red on the HEAD source). Integration G4Cr2Tests.CR2_2_GivenNoSwitchRow_WhenReminderRuns_ThenAsEffectiveSays (every live Fleet switch row closed: the notice count equals what Effective(null, null) says, 0). Green both times, because the HEAD comparison already matched Effective. CS13_27 (pack off at the site: no notice) stays green. |
| CR2-3 (follows CS13-12 and relay 6) | fixed | WorkOrderTemplateService.cs, LegalFlagAuthorAsync: with no hard-stop change row the author is the creator only when the template was created LegallyRequired true (the value in force; every change writes that row). Otherwise the author is null. Turning the default flag on needs the approve verb on every site and no prior-author check. Turning it off still needs a person other than the author. | G4Cr2Tests.CR2_3_GivenCreatorWithDefaultFlag_WhenTurnedOnAlone_ThenApplied (red: 409 legal_flag_second_person_required). The control CR2_3_NC (created true: the creator clears it alone, 409; B clears it, applied, author A) was green both times. Test edit: FleetR5Fx134Tests.FX134_AC4_CSE21 now starts from a template created true and clears it (commented; every check kept). |
| CR2-4 (follows CS13-10 and CS13-11) | fixed | PmRecordCompletion.cs, FieldAmendedAsync and RefuseFuturePerformedAsync: an addendum to the performed field that an active PM's completion source names for the record's type is refused with 422 pm_performed_date_in_future when it moves the date after the site's today. The addendum's transaction rolls back, so nothing is written. A signed record's effective performed date therefore never lies in the future, and a vehicle correction is never refused for a date reason. | G4Cr2Tests.CR2_4_GivenSignedReport_WhenPerformedDateAddendumInFuture_Then422NothingWritten (red: 200). The control CR2_4_NC (vehicle correction on a record performed 1 March: accepted, the completion moves) was green both times. |
| CR2-5 (follows CS13-15, F1293) | fixed | PackRecordIntakeRoutes.cs (new): a singleton registry from record type code to create route, filled by PackRecordIntakeRoute registrations (FleetR2Registration, beside the FleetDriverService intake handler; FleetDriverService.CreateRouteText). PackRecordService.CreateCoreAsync reads it and no longer resolves IPackRecordIntakeHandler. The 422 is unchanged. | Structural Run13G4CodeReviewR2Tests.CR2_5 (2 tests, red on the HEAD source). Integration G4CsRecordTests.CS13_15 green after the change. |
| CR2-6 (follows CR1-2) | fixed | FleetR4RecordRules.cs, FieldAmendedAsync: records.oosorder.vehicle_moved drops the constant from_held_by_other_order. It is still audit only, with no notice (decided in round 1). The event-catalog row is updated. | G4Cr2Tests.CR2_6_GivenOrderCorrectedToAnotherVehicle_WhenMoved_ThenAuditHasNoConstantField (red: the field was present). |
