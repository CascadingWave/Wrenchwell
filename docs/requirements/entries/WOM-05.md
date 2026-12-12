---
id: WOM-05
title: "Hold and cancel reasons"
module: "Work orders (WOM)"
priority: Must
phase: run3
slice: S2
status: Closed
resolution: "R1 (head after this commit; tests 99fc579, d9637d9; code 79ca831, bf016d1, 78ee4e9); integration Run3 286/286 and E2E run3-r1, run3-r1b green on the Developer stack; resolved, not yet live-verified by the orchestrator"
source: "Runs/Run3/work/s2_rows.md row WOM-05; docs/requirements/modules/cmms-business-requirements.md line 51; elicitation Q3"
parent: "WOM-05 (Module A). Evidence SME:MD."
decisions: ["Addendum D1", "BR Q3"]
owner-overlap: "WOM-04 transitions, WOM-06 clock pause on hold, WOM-21 release of reservations on cancel (placeholder in Run 3)"
screens: ["scr-wom-status-reasons", "scr-wom-detail"]
components: []
---

# WOM-05 - Hold and cancel reasons

## Requirement

Full source text: "Putting a work order on hold, or cancelling it, requires a reason from an admin-managed list. Reasons are reportable."

Screens: scr-wom-status-reasons (admin: hold reason list and cancel reason list), scr-wom-detail (reason prompt on the hold and cancel actions). Permission area: work_orders (edit to hold or cancel, administer to manage the lists).

REUSE: `app.config_list` kind `reason` and `config_list_value` (Active, SystemDefined, history keeps retired values) from Modules.Config, seeded through Seed/baseline-config.json [V grounding_A section 1]; the Custody condition list is the precedent (a code stored on the record). NET-NEW: seed lists "Hold reason" and "Cancel reason", the reason columns on the status history, and a reportable query. Decline reasons are a separate list (WRQ-06).

Decision: seeded hold reasons are parts, access, approval, vendor, shutdown window, plus Other with capped free text; seeded cancel reasons are duplicate, no longer needed, entered in error, plus Other (free text capped at an admin length). Retiring a reason never alters history. Cancelling releases part reservations in the same transaction once WOM-21 exists; in Run 3 the parts line is a placeholder, so the release is a stub with a test seam (Addendum D15). Audit: workorders.workorder.held and workorders.workorder.cancelled carry the reason code; workorders.reason.retired for the list.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Marcus Delacroix [SME]: "Other" becomes the biggest reason and kills backlog reporting, so the list is seeded and free text is capped [V grounding_B1].
- Gwendolyn Hebert [SME]: cancel must release reservations in the same transaction, not a later job [V]; parts are a placeholder in Run 3.
- Rosalie Thibodeaux [SME]: one tap on a seeded reason beats typing on a phone [INF].
- Whether a reason may require a note per reason (for example Other) is [U]; lean: only Other requires text.

## Acceptance

### WOM-05-AC1: Hold with a reason

- **Given** an In progress order and a user with work_orders.edit
- **When** they choose On hold and pick "waiting for parts"
- **Then** the order is On hold with the reason code stored, the response clock pause is signalled (WOM-06), and `workorders.workorder.held` is audited with the reason

### WOM-05-AC2: Missing reason refused (negative)

- **Given** an In progress order
- **When** the user chooses On hold or Cancelled with no reason, or with a reason code that does not exist in their organization's list
- **Then** the transition is refused with an inline error on the reason field and the status does not change

### WOM-05-AC3: Retired reason keeps history

- **Given** an administrator retires "waiting for parts" and an old order used it
- **When** the old order's history is opened and a new hold is started
- **Then** history still shows the reason, the new hold list does not offer it, and `workorders.reason.retired` is audited

### WOM-05-AC4: Reports and tenant isolation

- **Given** holds in organizations A and B
- **When** an A user reports holds by reason and a B user requests an A reason id
- **Then** A sees only A's counts and B gets 404

### WOM-05-AC5: Phone prompt and capped text

- **Given** a technician on a 320 px phone choosing Other
- **When** they type a note longer than the admin cap
- **Then** the field stops at the cap with a counter, the reason list is large tap targets, and the text typed is kept if the save fails

## Out of scope here

Release of real stock reservations (Run 5, WOM-21); decline reasons for requests (WRQ-06).

## Open questions

- Per-reason required note: lean only for Other.

## Test notes

backend: reason required on hold and cancel, history immutability of retired values. api: 404 across organizations. e2e: hold flow, @phone.
