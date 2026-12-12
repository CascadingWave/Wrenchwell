---
id: SAF-20
title: "Revision pinning at safety panel acknowledgment"
module: "Pack A Safety (SAF, Module F1)"
priority: Must
pack_tag: "Pack-1"
phase: run12
slice: "F1"
round: "R1"
status: Resolved
source: "F1 file row SAF-20 (F1-B); grounding G2 (SAF-20)"
tag: PARTIAL
decisions: ["Run 12 Addendum S1", "Run 12 Addendum S8", "Run 12 Addendum S26", "F1 D4", "PEN-35", "WOM-26"]
owner-overlap: "WOM-26 (safety panel, Closed), PEN-35 (document_pin), SAF-17 (links), SAF-19 (approval), SAF-22 (access), SAF-26 and SAF-37 (R3 and R5 events)"
screens: ["Work order safety panel (existing, banner and pin display)"]
components: []
---

# SAF-20 - Revision pinning at safety panel acknowledgment

## Requirement

**Revision pinning.** A work order that uses a procedure stores the **revision number in force** when the technician acknowledged the safety panel (WOM-26). Later revisions never change that stored reference. A superseded revision cannot be chosen for a new work order. If a newer revision is approved while the work order is open and not yet started, the technician sees a banner and the pin moves to the new revision on acknowledgment; if work has started, the pin stays and the supervisor is notified. **Acceptance:** Given a work order pinned to revision 2, when revision 3 is approved, then a report on that work order still shows revision 2.

Priority (F1 file): Must (Pack-1)

Source (F1 file): CORE WOM-26; REG [V] 1910.147(c)(4)(i); SME:WF, RT

Open question (F1 file): What should happen to a lockout already applied when a new revision is approved mid-job? (counsel or safety person)

## Grounding

Tag: PARTIAL. Pins exist twice (safety item and `document_pin`). NET-NEW: pin in force at acknowledgment, refusal of a superseded revision for a new pin, banner then move, supervisor notice after start.

- Safety item pin: `work_order_safety_item.document_revision_id` copied from the template item (`SQL/M037:299`, FK `:318`; `WorkOrderChecklists.cs:200-205`); planner edit requires a revision for kind `loto` `Modules.Work/WorkOrderSafetyPanel.cs:301-304`; the acknowledgment snapshot carries `document_revision_id` `:385-389`, stored by `AcknowledgeSafetyAsync` `:398` (M038:123, append-only).
- Pin is chosen at plan time, not at acknowledgment; the check at `:290,301` tests existence, not state (superseded accepted).
- Bug: `NewerRevisionExists` uses `Max(RevisionNo)` over all revisions including drafts `WorkOrderSafetyPanel.cs:75-77`, so a draft N+1 flags the pin as superseded before approval.
- `app.document_pin` (`M099:304-344`), `WorkOrderDocumentPins.PinAsync` / `ReleaseAsync`, `GET /work-orders/{id}/documents` `:56-80`; immutable keys `M099:342-343`; no frontend for pins.
- Banner chip: `frontend/src/app/features/work-orders/wo-safety.ts:59`; no supervisor notice for a mid-job approval (only `qualification_retraining_needed`, `NotificationContracts.cs:64`).

SAF findings:
- SAF-20a: the snapshot stores the revision id but no revision number; F1 wants the number.
- SAF-20b: WOM-26 pins by id at plan time (Closed); pin-at-acknowledgment is a change to when the id is resolved.
- SAF-20c: `ListAsync` of pins reads `document_pin` only, not the safety-item pins (PEN-35 text says one view).

## Design

- Resolver (Work module, like `FlagAttachmentsAsync`): at work order creation and at planner edit, for each live `document_link` of the order's assets whose document kind is marked `procedure`, a `loto` safety item is added, pointing at the document, with the pinned revision left unset until acknowledgment (display shows the current approved revision with "will be pinned when you acknowledge").
- At `AcknowledgeSafetyAsync`, for each unstarted `loto` item, re-resolve the current APPROVED revision, set `document_revision_id`, and store `revision_no`, `effective_date` and `resolved_at` in the snapshot. A draft is never "newer": the `NewerRevisionExists` query is fixed to `State = approved`. If the pin moves because a newer approved revision exists before start, the response shows the banner "Revision 3 was approved on 2027-04-12; you acknowledged revision 3." and an `assets.documentpin.moved` row records old and new.
- Saving a superseded revision on a new item or a new pin is refused: 422 `revision_superseded` "Revision 2 is no longer in force. Use revision 3."
- After the work order has started: the pin stays; when a newer revision is approved, the revision approval event is read by a Worker sweep (`ProcedureRevisionNoticeJob`, claim-then-send with a dedupe key of work order and revision, idempotent) that notifies the site supervisor role with notification type `procedure_newer_revision` (manifest `notification_types`, SAF-14; delivery by the existing notifier, no egress); one `assets.documentpin.supervisor_notified` row per work order and revision. The sweep reads audit rows after a cursor, the pattern of `ClockEventStarter`.
- The pin is the same two stores (`document_pin` and the safety item), now consistent: the pins list reads both.
- A report on the work order shows revision number and effective date as stored; later approvals never change it (existing immutable keys).
- Audit (same transaction for the pin; the notice is a job): `assets.documentpin.moved`, `assets.documentpin.supervisor_notified`, existing `workorders.*` acknowledgment event. Retention: the existing pin and safety acknowledgment types. D4 holds: nothing here blocks closing; a missing procedure pin blocks only the start through the existing safety gate. RS: audit.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Walter Fontaine [SME]: the record must say which revision the technician acknowledged, by number and date, and it must never change after.
- Rosalie Thibodeaux [SME]: one banner line, not a modal; the technician is standing at the machine.

## Acceptance

### SAF-20-AC1: pin follows the revision in force at acknowledgment (source acceptance)
- **Given** procedure "LOTO-PRESS-3" with revision 2 approved 2027-03-01, work order WO-1042 on Press 3 created 2027-04-01 (item shows "will be pinned when you acknowledge"), and revision 3 approved 2027-04-12 before the technician starts
- **When** technician Luis Ortega acknowledges the safety panel on 2027-04-13 08:05 (America/Chicago)
- **Then** the pin is revision 3 with effective date 2027-04-12 in the snapshot, the banner reads "Revision 3 was approved on 2027-04-12; you acknowledged revision 3.", and `assets.documentpin.moved` records the change from the unpinned item

### SAF-20-AC2: later revisions never change a stored pin
- **Given** WO-1043 acknowledged on 2027-04-13 pinned to revision 3, started 08:30
- **When** revision 4 is approved on 2027-04-20
- **Then** a report on WO-1043 still shows revision 3; the pin row and the snapshot are unchanged; the next sweep notifies the Press room supervisor with type `procedure_newer_revision` once, and a second sweep sends nothing

### SAF-20-AC3: superseded revision refused; a draft is not newer (negative)
- **Given** revisions 3 (approved) and 4 (draft, not approved)
- **When** a planner pins revision 2 on a new work order, and a technician opens a work order pinned to revision 3
- **Then** the pin is refused 422 `revision_superseded` "Revision 2 is no longer in force. Use revision 3."; the panel does not show "newer revision" for the draft 4

### SAF-20-AC4: audit in the same transaction
- **Given** an acknowledgment that moves a pin, with a forced audit failure
- **When** it runs
- **Then** the acknowledgment, the pin and the snapshot are not written; on success `assets.documentpin.moved` exists with old and new revision numbers

### SAF-20-AC5: isolation with negative control
- **Given** WO-1042 of Alpha and a Bravo technician
- **When** Bravo's technician reads `GET /work-orders/{id}/documents` and acknowledges Alpha's safety panel
- **Then** both 404 with the unknown-id body; NC1 (Alpha technician reads, 200) and NC2 (Alpha technician acknowledges, 200)

### SAF-20-AC6: concurrency and idempotency
- **Given** the same acknowledgment sent twice with one `X-Client-Operation-Id`, and a revision approval landing in the same second as an acknowledgment
- **When** both run
- **Then** the repeat returns the first result with one snapshot row; the acknowledgment pins exactly one revision (the one approved before the acknowledgment transaction began) and never a half state

## Deferred

- The event codes `work_order.pinned` and `lockout.record.opened` for the periodic-inspection clock (SAF-26): R3 adds them to the allow-list; this round writes the pin audit row they read.
- What happens to a lockout already applied when a revision is approved mid-job: counsel or safety person (S30); the pin stays and the supervisor is notified.

## Resolution (Run 12 R1)

- Evidence (commits on feature/20261116-wrenchwell-run12): schema 4ec39949 (M113-M117), red tests by the QA Engineer subagent before the code 7eff7288 (R1b), 0fc6d563 (R1c), 51a0d8e8 (R1d), 035c8ec8 (R1f), 3b52f37b and d2afaa4d (R1g, R1h); code 6a675bf9 (R1b loader and notices), 9df0a2a2 (R1c guard, links, entries, lock, role templates), fcb3c16a (R1d procedures, M118), d850c5ec (R1e screens), 4b5a61ee (R1f layout views), 86a5a7b2 and the R1h fix (R1g, R1h); E2E 8ef8c6b7.
- Suites: backend unit 2381/2381; integration INT/Run12 191/191 plus siblings (records, signing, documents, qualifications, review tasks, permissions, packs, visibility) green; structural Run12 R1b-R1f and the guarded shards green; frontend 2135/2135; mobile 901 passed; E2E run12-r1 green on the Developer stack (counts in dev_status.md R1).
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack. The orchestrator closes after merge.
