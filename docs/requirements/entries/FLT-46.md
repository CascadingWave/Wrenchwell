---
id: FLT-46
title: "Qualification check at assignment and at signing"
module: "Pack B Fleet (FLT)"
priority: Should
phase: run13
slice: "F4"
round: "R4"
status: Resolved
source: "F4 file row FLT-46 (F4-F), section 6 item 4; FLD3; grounding G4 (FLT-46)"
tag: PARTIAL
decisions: ["FL15", "FL20", "FL23", "FLD3"]
owner-overlap: "WOM-11 (assignment check), PLT-18, PLT-16, PEN-30 (requirement rows, warn or block), FLT-37 (signing of the periodic report), FLT-44, FLT-45, FLT-59 (notice channels, audience_role)"
screens: ["Qualification requirements (existing admin screen)"]
components: []
---

# FLT-46 - Qualification check at assignment and at signing

## Requirement

**Qualification check at assignment and at signing.** At assignment of a periodic inspection or a brake work order (WOM-11, D6) the product warns when the assignee has no current qualification record of the matching type; the warning does not block. At signing of a periodic inspection report (FLT-37) it shows the same warning, requires a reason and notifies the supervisor. A pack setting (per organization) can turn the signing warning into a block; default is the warning, which follows D6. The source text of 396.25(c) says a carrier may not permit an unqualified person to be responsible for brake work; the tension with D6 is recorded in section 6, item 4. Extension point: WOM-11, PLT-18, PLT-16.

Priority (F4 file): Should (Pack-1)

Source (F4 file): REG [V] 396.19(a); 396.25(c); CORE D6, WOM-11

Open question (F4 file): Orchestrator to rule whether the signing step blocks (FLD3) (ruled: warn with reason and supervisor notice; block is an optional setting; accepted 2026-10-31)

## Grounding

Tag: PARTIAL. REUSE: assignment warning, signing warning with reason, per-requirement warn or block, the override audit. NET-NEW (additive): the supervisor notice, the pack provisioner subject kind `checklist_template` (shared with FLT-45), and the qualification gate at core inspection seal for pack-linked inspections.

- Assignment warns only: Identity/Qualifications.cs:374 `CheckAssignmentAsync` (expired, expiring, `missing`); callers Work/WorkOrderAssignments.cs:312, :387, WorkOrderSchedulePort.cs:118, :141, WorkOrderReadinessPort.cs:26; override recorded by `RecordOverrideAsync`.
- At signing: Retention/RecordSigning.cs:292-293 `ForRecordTypeAsync` then `CheckSigningAsync` (Identity/QualificationRequirements.cs:318 on); warn needs a reason (409 `qualification_warning`); a `block` row refuses 409 `qualification_required` with `IdentityR4Events.SigningBlocked`; override audits `IdentityR4Events.SigningWarningOverridden`.
- Warn or block per requirement row: QualificationRequirements.cs:50-58, :83-92; a block is valid only for `check_at = signing` (PackQualificationRequirements.cs:96-100, F505).
- No supervisor notice: `OverriddenAsync` (QualificationRequirements.cs:407-411) audits only; no `INotifier` call in `RecordOverrideAsync`.
- Core inspection signing is not gated: Scheduling/InspectionService.cs:229 `RecordResultAsync` and :376 `SealAsync` never call `IQualificationGate`; gate users are RecordSigning, PermitService, SignatureService, WorkOrderService only.
- The manifest notification handler ignores `audience_role` (Notifications/PackNotificationTypes.cs, class comment).

Findings:
- F4-FLT-46a: "notifies the supervisor" does not exist today; the override writes an audit row only.
- F4-FLT-46b: "a pack setting per organization can turn the warning into a block" is already built per requirement row (PEN-30); it is an admin action on the requirement, not a pack-data key. FLD3 needs no new setting code.
- F4-FLT-46c: the signing check is true only if the periodic inspection report is a pack record (FL15 makes it one); the WOM-50 inspection seal path needs the gate added (done here for pack-linked inspections).
- F4-FLT-46d: a requirement of subject asset_class also fires for unrelated work orders of the class; pin it to the checklist template (shared fix with FLT-45).

## Design

- Pack data (manifest `qualification_requirements`): requirement 1, subject `record_type` `periodic_inspection_report` (the R3 record type, FLT-37), check_at signing, type `periodic_vehicle_inspector`, mode `warn`, signature slot of the inspector; requirement 2, subject `checklist_template` (the periodic inspection checklist), check_at assignment, mode `warn`; requirement 3, subject `checklist_template` (brake checklist), check_at assignment, type `brake_inspector`, warn (FLT-45). Block stays the existing per-requirement admin setting (`qualification_requirements` update, `qualifications.administer`), valid at signing only; default warn (FLD3).
- Supervisor notice (additive, Identity, generic, not Fleet specific): `CheckSigningAsync`/`OverriddenAsync` call `INotifier` once per override with the manifest notification type `qualification_signing_override` (audience_role `supervisor`; `template_key` in the pack content). Recipients: holders of the Supervisor or Approver role at the record's site, resolved as `QualificationScopeRevisions` does (Identity/QualificationRequirements.cs:422-440), because the manifest handler does not yet honor `audience_role` (FLT-59, R5, makes that generic; this entry does not wait for it). The text names the signer, the record number and the vehicle company number and the reason; it names no field hidden from a recipient (PEN-32). Channels as built: in-app, email, push. Idempotent: the notice key is the override audit row id, so a retry sends one notice.
- Core seal gate (additive): `InspectionService.SealAsync` calls `IQualificationGate.CheckSigningAsync` for an inspection linked to a pack-defined regulated PM (those with the pack `regulatory` key), with the request field `qualification_ack_reason` (additive, optional). Same refusals: 409 `qualification_warning`, 409 `qualification_required` on a block row. The separation of duties on seal (`InspectionCodes.SeparationOfDuties`) is untouched.
- Endpoints: no new route; `POST /pack-records/{id}/sign` (`pack_records.sign`), seal route (`scheduling.approve`) gain the reason field, `GET /users/{id}/qualifications/assignment-check` (`qualifications.view`) unchanged.
- Audit: existing `IdentityR4Events.SigningWarningOverridden` and `SigningBlocked`; new `identity.qualification.override_notice_sent` (recipient count, notification type, override audit id), same transaction as the override. Retention: audit rows by the platform policy; no new record type. RS: roles (the notice recipients come from role holders), audit.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Rosalie Thibodeaux [SME]: a block on a record pushes people to borrow another person's login; the warning with a one-line reason and a notice is the right default, and the block is the customer's choice.
- Walter Fontaine [SME]: the supervisor notice is what makes the warning mean something; an override nobody is told about is a quiet override.

## Acceptance

### FLT-46-AC1: assignment warns, never blocks (source acceptance)
- **Given** a periodic inspection work order PI-2027-0031 on vehicle 114 at Depot North and technician Paul Arceneaux with no `periodic_vehicle_inspector` qualification
- **When** a planner assigns Paul on 2027-04-12 without an acknowledgment, then with the reason "Marcel signs the report"
- **Then** the first call answers 409 `qualification_warning` naming the missing type, the second succeeds and stores the reason, and no assignment call answers `qualification_required`

### FLT-46-AC2: signing warns, needs a reason and notifies the supervisor (source acceptance)
- **Given** the R3 periodic inspection report PIR-0007 on vehicle 114, requirement 1 in `warn` mode, signer Paul Arceneaux unqualified, and supervisor Gina Broussard holding the Supervisor role at Depot North
- **When** Paul signs on 2027-04-14 without a reason, then with the reason "Marcel was out; report reviewed by Gina on return"
- **Then** the first call answers 409 `qualification_warning` and writes no signature; the second signs, writes `SigningWarningOverridden` and one `identity.qualification.override_notice_sent` row, and Gina receives one in-app notice (and email and push as her settings say) naming Paul, PIR-0007, vehicle 114 and the reason

### FLT-46-AC3: the per-organization block setting refuses with the exact code
- **Given** an administrator who sets requirement 1 to `block` (reason "Board decision 2027-04-20"), and Paul still unqualified
- **When** Paul signs PIR-0008 on 2027-04-22 with any reason
- **Then** the call answers 409 `qualification_required`, `IdentityR4Events.SigningBlocked` is audited, no signature is written, and no notice is sent; a `block` on a requirement with check_at assignment is refused when saving the requirement (F505)

### FLT-46-AC4: the core inspection seal calls the gate for pack-linked inspections
- **Given** a generated inspection instance linked to the Fleet periodic PM for vehicle 207, sealed by planner Hector Fontenot (a different person from the recorder) who holds no inspector qualification
- **When** Hector seals on 2027-05-03 without `qualification_ack_reason`, then with "Recorder is the qualified inspector"
- **Then** the first call answers 409 `qualification_warning`, the second seals and notifies the supervisor once; an inspection not linked to a pack PM seals as before with no gate call (negative control)

### FLT-46-AC5: retry sends one notice (idempotency)
- **Given** the signing of FLT-46-AC2 sent with client operation id 91ad-02
- **When** the request is retried after a timeout with the same operation id
- **Then** the retry replays the first response, `identity.qualification.override_notice_sent` has one row, and Gina has one notice

### FLT-46-AC6: isolation with a negative control
- **Given** Alpha's override, a supervisor of organization Bravo and an Alpha supervisor at Depot South only
- **When** each lists notifications and calls `GET /pack-records/{id}` for PIR-0007
- **Then** neither sees the notice or the record (404 on the record, empty list); negative control NC1 (Gina reads her notice) and NC2 (Gina acknowledges it, 200)

## Deferred

None. Escalation when a notice is not acknowledged uses the admin escalation rules as built (PMS-22, FLT-59).
