---
id: FLT-59
title: "Notices and escalation"
module: "Pack B Fleet (FLT)"
priority: Should
phase: run13
slice: "F4"
round: "R5"
status: Resolved
source: "F4 file row FLT-59 (no FG id); grounding G4 (FLT-59)"
tag: PARTIAL
decisions: ["FL1", "FL12", "FL23", "FLD7", "Run 12 Addendum S22"]
owner-overlap: "PLT-27 (notifications), WOM-33, PMS-22 (reminders and escalation), PEN-10 (review task clock), FLT-28 and FLT-30 (what triggers), FLT-20 and FLT-35 (expiry notices), FLT-55"
screens: ["Notification escalation rules (existing admin screen)"]
components: []
---

# FLT-59 - Notices and escalation

## Requirement

**Notices and escalation.** A DVIR with a defect notifies the shop lead and fleet manager; no certification within an admin-set time escalates; an annual inspection or bus test coming due notifies through the expiry service. In 1a delivery is in-app and email only (push is 1b, no SMS); the licensee is told not to rely on a phone being checked. Extension point: PLT-27, WOM-33, PMS-22.

Priority (F4 file): Should (Pack-1)

Source (F4 file): CORE PLT-27, WOM-33, PMS-22, D8, PD6

Open question (F4 file): none

## Grounding

Tag: PARTIAL. REUSE: notification types by manifest, `INotifier`, the escalation service, the reminder jobs, push and email channels. NET-NEW (additive): the manifest handler honors `audience_role`; a role-holder resolver used by the Fleet services; a notice acknowledged by the certification so that "no certification" is what escalates.

- Manifest notification types: `Notifications/PackNotificationTypes.cs:15` (key `notification_types`; item `{code, label, audience_role, template_key, citation}`; validator `Packs.Contracts/PackManifestValidation.cs:519-520`). The handler inserts `platform.notification_type` with default channel `in_app` only and IGNORES `audience_role` and `template_key` (class comment). `audience_role` appears in `.cs` only in the validator.
- Sending is code per type in the owning service: `Work/WorkOrderProcedures.cs:80`, `Ret/InspectionEarlyWarnings.cs:31`. No generic "pack record of type X reaches status Y notify role R" exists; `PackFollowUps` target kinds are review_task only (`Ret/PackFollowUps.cs:81`).
- Escalation: `Notifications/TemplateAndEscalationServices.cs:109` (`EscalationService`): an unacknowledged notification of a type with an active administrator rule (wait in minutes `:147`, target role, team or user, repeat limit) escalates; `RecordAreas` includes `"pack_record" => Areas.PackRecords` (`:122`, Run 12 R5 F532). Rules are tenant admin data, not a manifest key.
- Expiry notices: `Hosting/OrganizationJobs.cs:52-69` (`PermitReminderJobs`, `ControlledDocumentReminderJobs`, `ReminderJobs`); `ReminderService` (PMS-22) covers PM, `inspection_instance` and clocks; `qualification_expiring` (`system-seed.json:71`).
- Channels: in_app, email and push (Run 8 M203: `app.push_registration`); no SMS (`Notifications/InboxService.cs:126`).
- Role resolution pattern: `Identity/QualificationRequirements.cs:422-440` (`QualificationScopeRevisions` notifies Supervisor and Approver by role and site).

Spec-accuracy findings:
- F4-FLT-59 "in 1a delivery is in-app and email only (push is 1b)": stale. Push exists since Run 8 (M203). The licensee text still says "do not rely on a phone being checked".
- F4-FLT-59 "no certification within an admin-set time escalates": the built escalation is on unacknowledged notices, not on a missing certification. Ruling FL23 uses it through PMS-22: the pending-certification notice is acknowledged by the certification record itself.
- F4-FLT-59 "notifies the shop lead and fleet manager": `audience_role` is not honored by the handler; the sender must resolve role holders (see pattern above).

## Design

- Data: additive nullable columns `audience_role` and `template_key` on the platform notification type catalog row (new migration, number assigned at build; catalog table, no org_id, no RLS change). The handler stores them; the resolver reads `audience_role` (a role template code such as `fleet_manager`, `shop_lead`).
- Resolver `PackAudienceResolver.ForRecord(typeCode, assetId, siteId)` returns users holding the role at the record's site (site-scoped, active users only, minus users who cannot see the record: PEN-32 visibility), the same shape as `QualificationScopeRevisions`. Services in R2 to R4 call it when they raise the notice; this round adds it and verifies each call site with a test (a call site that sends without the resolver fails a structural scan).
- Notice types (manifest data, names): `fleet_dvir_defect` (audience shop lead and fleet manager), `fleet_certification_pending`, `fleet_late_entry_open_hold`, `fleet_inspection_due`, `fleet_bus_test_due`, `fleet_offline_unverified`. Text names no hidden field and no free-text defect detail beyond the vehicle company number and the group label; includes the sentence "Do not rely on a phone being checked; confirm in person for a held vehicle."
- Pending certification and escalation: when a DVIR with a defect is signed, `fleet_certification_pending` is sent to the certifier role at the site; the notice is acknowledged automatically when the certification record that lifts the hold is signed (acknowledge-by-event, additive call into the existing acknowledgment path with actor "system", source `certification`). An administrator sets the wait (minutes), target role and repeat limit in the EXISTING escalation rule screen, per notice type. The pack ships NO escalation time: until set, the board tile shows "not set up" (FL22 pattern) and the notice says "no escalation time set".
- Expiry: annual inspection and bus test come due through the existing PM reminder path (regulated PM from FL7 and FL15) with `reminder_days` data; no new job.
- Channels: in-app always; email and push per the user's existing preferences; no SMS (D8).
- Permission: no new verbs; escalation rules admin by existing area (`configuration.edit`). Audit events (new, three segments): `records.packnotice.sent` (record type, notice code, audience count, no recipient names in payload), `records.packnotice.acknowledged` (by certification). Existing escalation event is reused. Retention: notices follow the existing notification retention. RS: roles (audience by role at site), audit; no ruling touched beyond FL23.
- Thin screen: existing notification escalation rules admin screen lists the six Fleet types with a "not set up" badge.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Terrence Boudreaux [SME]: the shop lead must hear about a brake defect before the truck rolls; the notice is useless if it goes to a role nobody holds.
- Priya Nair [SME]: a notice must not leak a restricted record to someone who cannot open it; send by site and visibility.

## Acceptance

### FLT-59-AC1: DVIR with a defect notifies shop lead and fleet manager (source acceptance)
- **Given** Plant "Yard 1" with Shop lead Dana Whitfield and Fleet manager Luis Ortega (both active, role at Yard 1), and the pack `fleet` on
- **When** driver Aaron Pitre signs DVIR "DVIR-2027-03-02-T14" on TRK-14 at 2027-03-02 18:12 America/Chicago with a `brakes` defect
- **Then** Dana and Luis each get one in-app notification of type `fleet_dvir_defect` (and email or push per their settings), the text names "TRK-14" and group "brakes" but not the defect free text, and one `records.packnotice.sent` row is written in the transaction that signed the report

### FLT-59-AC2: no certification within the admin-set time escalates (source)
- **Given** the administrator set the `fleet_certification_pending` rule: wait 120 minutes, target role Fleet manager, repeat limit 2, and the DVIR above uncertified
- **When** 120 minutes pass without a certification (clock to 2027-03-02 20:12) and the Worker runs
- **Then** the Fleet manager receives the escalation notice; when Dana then signs the certification at 20:30 the pending notice is acknowledged by the certification and no further escalation fires

### FLT-59-AC3: no escalation time set is visible, not silent (negative)
- **Given** a fresh organization that switched Fleet on and set no escalation rule
- **When** a DVIR defect is signed and 4 hours pass
- **Then** no escalation is sent, the escalation rules screen shows `fleet_certification_pending` as "not set up", and the notice text says "no escalation time set"; the rule save with wait 0 minutes is refused ("wait must be 5 to 10080 minutes")

### FLT-59-AC4: audience_role honored by the handler (data)
- **Given** the Fleet pack manifest with `audience_role: "fleet_manager"` on `fleet_inspection_due`
- **When** the pack loader runs for organization Alpha
- **Then** the catalog row stores audience role `fleet_manager`; a manifest naming an unknown role template code is refused at load naming the type; a notice with no holder of the role at the site is not lost: it falls to the site's Administrators and a `records.packnotice.sent` row records "fallback"

### FLT-59-AC5: tenant and site isolation with negative control
- **Given** Alpha's Fleet manager at Yard 1 only, Alpha's Fleet manager at Yard 2, and Bravo's Fleet manager
- **When** the defect notice for a Yard 1 vehicle is raised
- **Then** only the Yard 1 holder is notified; the Yard 2 and Bravo holders get no notification row and opening the notice id answers `404`; control NC1 (the Yard 1 holder opens it, 200) and NC2 (a defect at Yard 2 notifies the Yard 2 holder)

### FLT-59-AC6: audit and idempotency
- **Given** the signing in AC1 replayed with the same `X-Client-Operation-Id`
- **When** the second request arrives
- **Then** the original result is returned and exactly one notice per recipient and one `records.packnotice.sent` row exist; the audit row is committed in the same transaction as the signing, and a forced failure of the notice insert rolls the signing back

### FLT-59-AC7: expiry notice through the expiry service
- **Given** the regulated periodic PM on TRK-14 with due date 2027-09-30 and `reminder_days` 30
- **When** the reminder job runs on 2027-08-31
- **Then** the Fleet manager gets `fleet_inspection_due` once, a second run the same day sends nothing, and the text says "valid through 2027-09-30" with no word "compliant"

## Deferred

None. Delivery by push already exists; real-device push behaviour is an owed human check.
