---
id: REC-27
title: "Signing permission per meaning (slot-level role templates)"
module: "Pack D Regulated electronic records (REC)"
priority: Must
phase: run15
slice: "F3"
round: "R2"
status: Resolved
source: "F3 file row REC-27 (S11 11.10(g)); PLT-16; D6; grounding G2 (REC-27); Addendum PD1, PD10, PD11"
tag: PARTIAL
decisions: ["PD1", "PD10", "D6", "RD5", "RR20"]
owner-overlap: "REC-22 (separation), REC-29 (sequence), REC-47 (R4 training warning), REC-02/08 (R1 meanings and content)"
screens: ["pack records/:id signing dialog (slot list)", "role templates"]
components: ["layout key slot_templates", "PackRecordService.EnsureSlotTemplateAsync", "SlotStateView.callerMaySign", "PackRoleTemplates (E-record reviewer, E-record approver)", "qualification gate (warning)"]
---

# REC-27 - Signing permission per meaning

## Requirement

**Signing permission per meaning.** "Sign" is a separate permission per meaning (for example "sign as approver") and per record type and site. It is a block, not a warning. Qualification gating stays a warning (D6), and the warning shows at assignment and at the signing screen. Acceptance: a user with review permission but not approval permission sees the review slot and not the approval slot; the signing service refuses the approval even if the screen is bypassed. Priority: Must (Pack-1). Source: 11.10(g); PLT-16; D6.

## Grounding

Tag: PARTIAL. The verb is per area (`pack_records.sign`, `Modules.Access.Contracts/AccessContracts.cs:256`), not per meaning.

- A layout may carry `restrict_signing_to_templates` (one list for every slot of the type): a person holding a template by ASSIGNMENT at the record's site; delegation never counts; 403 `template_required` with `templates` (`Modules.Retention/PackRecordService.cs:822-834`; called at `RecordSigning.cs:315`). Refusal rows name the template codes (`:257-259`).
- `SlotsAsync` returns slot states and is not caller specific (`RecordSigning.cs:643-664`); qualification gating is a warning with an acknowledgement (`:367-369`, D6).
- A new permission verb needs four places and a `permission_action_check` migration (G2 conventions); not recommended.

## Design

- Additive layout key `slot_templates` (slot number to template codes), validated where `restrict_signing_to_templates` is validated (O1 of the spec). `SignLockedAsync` calls `records.EnsureSlotTemplateAsync(layout, row.SiteId, slotNo, signOnly)` after `EnsureSigningTemplateAsync`: 403 `template_required` naming the codes, audited with the required unit (PD10). Delegation never counts. A sign-only account issued for the type and slot keeps its own scope check.
- `SlotStateView` gains `callerMaySign` and `requiredTemplates` for the caller; the screen shows only the slots the caller may sign. `SlotsAsync` stays readable while the pack is off.
- Content: two role templates per meaning set R1 ships ("E-record reviewer", "E-record approver"; names are data) and `slot_templates` per record type. Per site: a template held at site A does not sign at site B.
- Qualification: stays a warning at the signing screen (existing acknowledgement); the warning at assignment is shown through `SlotAssignmentView.warnings` (added if absent, O3 of the spec); a block variant refuses when the record type sets block (R4 REC-47).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Records lens (Walter Fontaine persona): reviewer and approver are different authorities, and a missing training record may need a hard block for some meanings (counsel Q13; D6 stays a warning) [SME]. Field lens (Rosalie Thibodeaux persona): hide what the person cannot sign so the screen does not tempt a bypass [SME].

## Acceptance

### REC-27-AC1: reviewer sees one slot, the approval is refused when bypassed
- **Given** Alpha's type `calibration_review` (synthetic) with `slot_templates` {1: reviewer, 2: approver}, Dana Ortiz holding only "E-record reviewer" at Mobile Plant, record R-600 at slot 1 signed by someone else
- **When** Dana reads the slots, then posts a signing directly to slot 2
- **Then** the list shows `callerMaySign` true for slot 1 and false for slot 2 (with the required template), and the direct post is 403 `template_required` naming "E-record approver", nothing stored, one `records.signature.refused` row with the template codes

### REC-27-AC2: a template at another site, and a revoked template mid-session (negative)
- **Given** Marcus Lee holding the approver template at Mobile Plant only, and Marcus's assignment revoked during an open signing dialog
- **When** Marcus signs a record at the second site Eastside Terminal, and signs again at Mobile Plant after the revoke
- **Then** both are refused `template_required` (the check runs per request at the record's site), nothing stored, a refusal row each

### REC-27-AC3: a delegate never counts
- **Given** Marcus delegates approval to Dana for the week
- **When** Dana posts to the approval slot
- **Then** 403 (`signature_delegate_not_allowed` or `template_required`), nothing stored, and the delegation never satisfies the template (REC-19)

### REC-27-AC4: qualification stays a warning (control) and a replayed signing
- **Given** a signer holding the template without the required qualification, and a duplicate submit of the same signing with one operation id
- **When** the signer signs with the acknowledgement reason, and the call is replayed
- **Then** the first signing is stored with a warning row (D6), the replay answers `already_signed` with one signature row only; the block variant (type sets block) refuses

### REC-27-AC5: tenant isolation with a control
- **Given** Alpha's slot templates and Nadia Cole of organization Bravo holding a template with the same code in Bravo
- **When** Nadia posts a signing and reads the slot list of an Alpha record
- **Then** both answer 404 with the same body and nothing changes; control: Alpha's Marcus signs, 200

## Resolution (Run 15 R2)
Resolved in the Run 15 R2 commit on feature/20261129-wrenchwell-run15 (sha in dev_status R2 STOP IDLE); evidence: tests REC27_* in backend/tests/*/Run15 green. Disposition: resolved, not yet live-verified (runtime validation at Gate 4).
