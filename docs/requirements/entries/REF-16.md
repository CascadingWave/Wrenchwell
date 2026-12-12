---
id: REF-16
title: "Recovered refrigerant disposition"
module: "Pack C Refrigerant (REF)"
priority: Should
phase: run14
slice: "F5"
round: "R2"
status: Resolved
source: "F5 file row REF-16; grounding G2 (REF-16)"
tag: NET-NEW
decisions: ["RR4", "RR5", "RR27"]
owner-overlap: "REF-15 (cylinder events, this round), REF-02/REF-10 (tripwire and notices, R1), REF-53 (retrofit or retirement plan records the recovered-refrigerant plan, R5), REF-64 (retention, R6)"
screens: ["Cylinder detail (disposition dialog and notice panel)"]
components: ["refrigerant_cylinder_event (disposition columns)", "config_list refrigerant_disposition", "notice refrigerant_disposition_notice", "ww-pack-notice (inline)", "refrigerant.cylinder.event_recorded"]
---

# REF-16 - Recovered refrigerant disposition

## Requirement

A recovery into a cylinder has a disposition: held, returned to supplier, sent to a reclaimer, destroyed, other, with recipient and date. A retrofit or retirement plan records the plan for recovered refrigerant. A notice shows when the disposition is "sold or transferred" with no recipient recorded as a reclaimer, quoting S84 84.104(a). The pack makes no claim about legality.

Priority (F5 file): Should (Pack-2)

Source (F5 file): S84 84.104(a); S84 84.106(h)(2)(v); SME:CL

Open question (F5 file): 84.112 (reclamation) not read (Q13)

## Grounding

Tag: NET-NEW (small): a field set on the cylinder event plus a content notice.

- Notices are pack content with a citation and an effective date (`PackNotices.cs:22`); a notice shows at switch-on and on a screen with a `noticeCode` (`features/safety/pack-notice.ts`, `ww-pack-notice`); a field-level conditional notice is not a notice feature, so the screen reads the notice by code and shows it when the condition holds.
- Conditional requirement ("recipient required when disposition = sold") is a plain CHECK plus a service rule here (the cylinder event is a pack-own table, so the layout `required_when` of pack records is not used).
- The tripwire matches standards numbers outside a `citation` property (`PackManifestValidation.cs:37-47`); R1 adds `\b8[24]\.\d{3}`. F5-REF-16-1: the section number lives in the notice `citation` property only; statements carry no section number.
- The retrofit or retirement plan field (S84 84.106(h)(2)(v)) belongs to the plan record (REF-53, R5); R2 supplies the shared disposition vocabulary (`refrigerant_disposition`).

## Design

- `refrigerant_cylinder_event` kind `disposition` with `disposition_code` (`held`, `returned_to_supplier`, `sent_to_reclaimer`, `destroyed`, `sold`, `other`), `quantity_lb` (> 0 unless `held`), `disposed_on`, `recipient_name`, `recipient_is_reclaimer`, `notice_acknowledged`, optional `recovery_transaction_id` (the recovery this concerns), `note` (required for `other`). Rules by CHECK and service: `sold`, `returned_to_supplier` and `sent_to_reclaimer` need a recipient name; `sold` needs `recipient_is_reclaimer` answered; `sold` with the recipient not a reclaimer needs `notice_acknowledged` true (the screen shows the notice first). `held` takes no pounds and no date.
- The disposition lowers the cylinder's expected balance (REF-15) except `held`.
- Notice `refrigerant_disposition_notice` in the pack file: statements that selling or transferring recovered refrigerant to a recipient that is not recorded as a reclaimer is described in the source as limited and that whether it applies is for the customer's counsel; each `counsel_to_confirm: true`; the section reference only in `citation` (rendered by the screen as the citation line); no "compliant", no legal conclusion. It is confirmed with the other notices at switch-on.
- The audit row `refrigerant.cylinder.event_recorded` carries `notice_code` and `notice_acknowledged`; the product claims nothing about legality either way.
- Permissions as REF-15 (create); reversal by edit.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Colette Landry [SME]: recovered gas goes back to the supplier, to a reclaimer or into the next job; the record is a trail, not a verdict [INF].
- Walter Fontaine [SME]: a notice that quotes the citation helps the owner ask the right question; the pack must not say whether the sale was lawful [INF].
- Priya Nair [SME]: the notice text is data with a version and an effective date, so a change is a content release, not a code release [INF].

## Acceptance

### REF-16-AC1: sold shows the notice and requires a recipient (source acceptance)
- **Given** Alpha, cylinder CYL-0042 holding recovered R-404A with expected on hand 14.0000 lb, Dana Okafor
- **When** Dana records a disposition `sold` of 14.0000 lb with no recipient, then with recipient "Gulf Refrigerants", `recipient_is_reclaimer` false and no acknowledgement, then with the acknowledgement
- **Then** the first is 422 on `recipientName`, the second is 422 on `noticeAcknowledged`, the third is stored; the screen showed the notice with its citation line; the expected balance drops by 14.0000 lb; the audit row carries `notice_code` and `notice_acknowledged` true

### REF-16-AC2: a reclaimer recipient needs no acknowledgement
- **Given** the same cylinder
- **When** Dana records `sent_to_reclaimer` of 6.0000 lb to "Delta Reclaim" on 2027-05-02 and `held` with no pounds
- **Then** both are stored, the `sent_to_reclaimer` row requires the recipient and the date, `held` stores no pounds and no date, and only the first changes the expected balance

### REF-16-AC3: field rules (negative)
- **Given** the same cylinder
- **When** Dana records `other` with no note, `destroyed` with 0 pounds, and `sold` with `recipient_is_reclaimer` missing
- **Then** each is 422 on the named field and no row is written; a direct insert of a `disposition` with no code is refused by the CHECK

### REF-16-AC4: the pack makes no legal claim and ships no standards text
- **Given** the shipped pack file and `core/strings/refrigerant.ts`
- **When** the structural tripwire scans both
- **Then** no section number appears outside a `citation` property, none of "compliant", "certified" or "lawful" appears in the notice or the strings, and every statement of `refrigerant_disposition_notice` is `counsel_to_confirm`

### REF-16-AC5: reversal, replay and concurrency
- **Given** a stored `sold` disposition and a request with `Idempotency-Key` K6
- **When** K6 is sent five times, and two persons reverse the disposition at the same moment
- **Then** the five sends give one event row and one audit row; one reversal succeeds, the other is 409; the balance returns by 14.0000 lb once

### REF-16-AC6: isolation with negative controls
- **Given** the disposition of AC1 at Alpha Depot North, Tess Whitfield (Bravo) and Omar Haddad (Alpha, Depot South only)
- **When** each calls `POST /refrigerant/cylinders/{id}/events` with a disposition and reads the event list
- **Then** both get 404 with the same body as an unknown id and nothing is written; negative controls NC1 (Dana reads, 200) and NC2 (Dana records a `held` event, 201)

## Deferred

The plan field "what happens to the recovered refrigerant" is REF-53 (R5) and reuses the `refrigerant_disposition` list. Reclaimer duties and reclamation (84.112) are out of scope (not read). A deadline for a `held` disposition is not built.
