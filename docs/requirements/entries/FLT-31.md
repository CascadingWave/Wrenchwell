---
id: FLT-31
title: "Driver review of the last report before driving, signed with PIN"
module: "Pack B Fleet (FLT)"
priority: Must
phase: run13
slice: "F4"
round: "R2"
status: Resolved
source: "F4 file row FLT-31 (F4-D); grounding G2 (FLT-31, P3); FG8, FG11 (stale: PEN-27)"
tag: PARTIAL
decisions: ["FLD1", "Addendum FL8", "Addendum FL13", "Addendum FL24", "PEN-27", "PEN-31", "Run 12 S27"]
owner-overlap: "FLT-23, FLT-24 (PIN ceremony), FLT-30, FLT-14 (combination, R1), FLT-60 (offline acknowledgments, R5), PLT-53, WOM-25"
screens: ["Report and certification view with review confirm (new thin driver screen)"]
components: []
---

# FLT-31 - Driver review before driving

## Requirement

**Driver review before driving.** Before a driver starts a vehicle whose last DVIR listed defects, the driver sees that report and its certification and acknowledges it with a signature (one confirm plus PIN). The acknowledgment is a "certification of the driver's review" and is kept with the report. A defect listed on a towed unit that is no longer part of the combination does not need the acknowledgment; the driver marks "unit not in this combination". Extension point: WOM-25, PLT-53, FLT-14.

Priority (F4 file): Must (Pack-1)

Source (F4 file): REG [V] 396.13(a) to (c); 396.11(a)(4) (certification of the driver's review is a retained record)

Open question (F4 file): 396.13 was amended 2026-02-19 [U]; confirm at the release gate

## Grounding

Tag: PARTIAL. REUSE: pack record entries (own actor, post_lock), record signatures, the PIN verifier, the hold review acknowledgment as a precedent. NET-NEW: a PIN signature on a pack record entry, the "unit not in this combination" mark, many drivers over time on one report, retention with the report.

- `app.hold_acknowledgment` (M099:491-518): one row per (hold, user), append-only; `HoldService.AcknowledgeAsync` (`Holds.cs:212-240`), route `Requires(Areas.Assets, Actions.View)` (`PermitsDocumentsHoldsR5Endpoints.cs:174`), audit `assets.hold.review_acknowledged`; the Operator can call it (PEN-31-AC9). No signature, no PIN, no meaning, no combination mark, and it exists only while a hold exists.
- Group acknowledgments of a pack record (PEN-27): slot `signer_mode: "group"`, signers must be on the slot roster (`RecordSigning.cs:~288` `mustBeAssigned`); the next drivers are not known in advance.
- Pack record entries are append-only and survive lock when `post_lock` (M113).
- PIN on a pack record: not available (G2 P3); FL8 adds it (FLT-24).

Findings:
- F4-FLT-31-a: "acknowledges with a signature (one confirm plus PIN)": the built acknowledgment is a click (`Holds.cs:212-240`); a PIN signature on a pack record does not exist (`PackRecordContracts.cs:180`).
- F4-FLT-31-b: "kept with the report": the built acknowledgment keys on the hold, which is cleared by the time the next driver starts (`tg_hold_frozen`, M099); the review is therefore an entry of the DVIR record.
- F4-FLT-31-c: "a defect on a towed unit no longer in the combination": the combination model is FLT-14 (PEN-41 coupling, R1), outside this row.
- F4-FLT-31-d: the review is not blocked by the product: FLT-31 says the driver acknowledges before starting; the product cannot know when a truck is started (see Design).

## Design

- Data: entry kind `driver_review` on the `fleet_dvir` record (post_lock, own actor and time, status `acknowledged` or `unit_not_in_combination`, `defect_entry_id` null for the whole report or a defect, `note` optional). It is written after lock; addenda are not needed because entries marked `post_lock` are append-only by design (M113).
- Route `POST /fleet/dvir/{id}/reviews` (permission `checklists.execute` at the vehicle's site; FL8): body `{ defectEntryIds[] or all, status, pin }`; the signature is the driver's own record signature (meaning `driver_review`, slot rule `allow_pin`, FLT-24) stored with the entry (additive nullable `entry_id` column on `app.record_signature` if the existing key does not fit; build verifies; no change if it does). One confirm plus the driver's own PIN; the PIN is checked again on a shared device every time.
- `GET /fleet/dvir/start/{assetId}` computes `reviewRequired` for the caller: the vehicle's last report (by occurred_at) that listed any defect, with its certifications, and no `driver_review` entry by this driver. The screen shows the report and each defect's certification state, then one confirm. The vehicle's current coupling (FLT-14 reader) decides which towed units are in the combination; the driver may mark a defect's unit "unit not in this combination" only when the defect's unit is a unit other than the vehicle and is not in the current combination as read; marking a unit that is in the combination is refused 422 `fleet_unit_in_combination`.
- No blocking: the product records and reminds; `reviewRequired` is a prompt, and a driver who posts a new report is not refused for a missing review. A report listing reviews outstanding per vehicle is shown to the shop lead on the held-vehicles screen (derived, no new table). Working default; counsel owed (396.13 amendments are an unread release gate, FL26, "unverified" marker).
- Held and uncertified: a driver may also acknowledge a report whose defects are still held (sees "Held" status); the review is kept either way.
- Audit (same transaction): `fleet.dvir.driver_reviewed` (report, driver, status, defect ids), plus existing `records.signature.signed` (method pin). Retention: the entries follow the `fleet_dvir` record type (FLT-22, R3). Offline: acknowledgments queue with device time in the later client half (FLT-60 server half R5, FL24). RS: signatures, identity, roles.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Rosalie Thibodeaux [SME]: one confirm plus PIN is the most she will accept; a screen that asks the driver to tick every defect gets skipped [INF].
- Terrence Boudreaux [SME]: a trailer left at a drop yard drags old defects around; "unit not in this combination" must be one tap [INF].

## Acceptance

### FLT-31-AC1: driver sees the report and certification and signs the review (source acceptance)
- **Given** T-114's last report of 2027-03-08 with one defect certified `repaired` by Sofia Lindqvist on 2027-03-09 at 14:40, driver Amara Okafor signed in by badge
- **When** on 2027-03-10 at 05:55 America/Chicago Amara opens the start screen and confirms the review with her own PIN
- **Then** `reviewRequired` was true and shows the report with the certification, one `driver_review` entry (status `acknowledged`, Amara, server time) is added to the report, a signature with method pin is stored, and `fleet.dvir.driver_reviewed` is audited in the same transaction

### FLT-31-AC2: unit not in this combination
- **Given** a defect on trailer TR-27 reported on 2027-03-08 when TR-27 was coupled to T-114; on 2027-03-09 TR-27 was uncoupled (PEN-41) and T-114 now pulls TR-31
- **When** Amara reviews the report for T-114 and marks the TR-27 defect `unit_not_in_combination`, and then tries the same mark on a defect on TR-31
- **Then** the first is stored with that status, the second is refused 422 `fleet_unit_in_combination` and nothing is stored

### FLT-31-AC3: wrong PIN and a PIN that is not the signer's (negative)
- **Given** Amara and Jamal Reyes on the same shared tablet
- **When** Amara confirms with a wrong PIN, and then with Jamal's PIN
- **Then** both are refused 403, no entry and no signature are stored, the badge lockout counts the wrong attempts, and `records.signature.refused` is audited

### FLT-31-AC4: many drivers over time on one report
- **Given** the report of AC1 reviewed by Amara on 2027-03-10
- **When** Jamal Reyes reviews it on 2027-03-11 and Amara posts a second review of the same report
- **Then** two entries exist (Amara, Jamal), the second Amara review is refused 409 `fleet_review_already_recorded` (one per driver and scope), and the report lists both drivers with times

### FLT-31-AC5: isolation with negative control
- **Given** Alpha's report and a badge driver of organization Bravo, and an Alpha driver at Depot South only
- **When** each posts a review for Alpha's report
- **Then** both get 404 with the unknown-id body, nothing is stored; negative control NC1 (Amara at Depot North, 201) and NC2 (Amara reads the report and sees her entry)

### FLT-31-AC6: the entry is part of the record and cannot be edited
- **Given** Amara's review entry
- **When** anyone calls the entry PATCH or DELETE route
- **Then** the answer is 405 or 409 `entry_append_only`, the entry is unchanged, and the vehicle packet (FLT-50) lists the review with the report

## Deferred

- Offline acknowledgments (device queue with device time, client half) and real-device behaviour: later run; the server accepts the acknowledgment with the client operation id (FLT-60, R5, FL24). Counsel confirmation of the 396.13 wording is an owed check (release gate).
