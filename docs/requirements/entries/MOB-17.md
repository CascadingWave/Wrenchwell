---
id: MOB-17
title: "Meter, barcode and quantity entry validates units and ranges on the device"
module: "Mobile and offline (MOB) - device features"
priority: Should
phase: run8
slice: "WS-D"
status: Resolved
source: "Business_Requirements/cmms-business-requirements-E-mobile-and-offline.md line 37 (MOB-17); Addendum M12; grounding section 5 (RecordReading, meter DTOs REUSE); Runs/Run8/scope.md sections 1, 2, 4; Wrenchwell_Run8_Architecture_Addendum_v1.md"
parent: "MOB-17 (Module E). 1a validates in the browser."
decisions: ["Addendum D38", "R8-37"]
owner-overlap: "MOB-04, MOB-12"
screens: ["scr-mob-readings", "scr-mob-parts", "scr-mob-part-issue"]
components: ["src/domain validation"]
---

# MOB-17 - Meter, barcode and quantity entry validates units and ranges on the device

## Requirement

Full source text (MOB-17, cmms-business-requirements-E-mobile-and-offline.md line 37): "Barcode, QR and meter entry validates units and ranges on the device (in the browser in 1a)"

REUSE: meter definitions (unit, limits) from the downloaded assets and server validation at apply. NET-NEW on-device validation: numeric entry with the unit shown, range from the meter definition when present, quantity must be a positive number within the unit's decimals, inline messages. A decrease on a cumulative meter needs a confirmation and a note. Ruling R8-37: values are stored as typed with the unit and never auto-converted.

Screens: scr-mob-readings, scr-mob-parts, scr-mob-part-issue. Round R3, workstream D.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Anil Raman [SME]: a transposed digit on a hour meter ruins the history; catch it at entry.
- Rosalie Thibodeaux [SME]: a message that says what range is expected.

## Acceptance

### MOB-17-AC1: Out of range

- **Given** a meter limited to 0 to 100 psi
- **When** the technician enters 710
- **Then** inline text reads "Expected 0 to 100 psi" and Save is not offered until corrected or a note confirms

### MOB-17-AC2: Decrease on a cumulative meter

- **Given** last reading 18 450 hours
- **When** the technician enters 1 845
- **Then** a confirmation "Lower than the last reading (18 450 h)" with a required note appears

### MOB-17-AC3: Unit shown and kept

- **Given** a reading of 71.5 with unit psi
- **When** it is saved
- **Then** the op carries 71.5 and psi unchanged

### MOB-17-AC4: Quantity (negative)

- **Given** a part quantity on the Parts screen for a unit that allows whole numbers only
- **When** the technician sets it with the stepper (the only control: no typed field)
- **Then** the stepper offers only whole numbers of 1 or more, so -2 and 1.5 cannot be entered (met by construction; ruling K8-135; reworded in Run 17 R3, FX17-23; validateQuantity keeps refusing such values where a typed value reaches it, mobile/src/wo tests)

## Out of scope here

Server-side validation (exists).

## Test notes

unit (mobile): validation tables. RNTL: inline messages.

## Resolution (Run 8 R3, recorded 2026-11-13)

- **Built:** Device-side validation of meter, barcode and quantity entry: exact range wording, one-sided bounds, cumulative-decrease confirm, whole-only quantities, values never converted.
- **Evidence:** Commits fc874c3 (R3a modules), 779a03b (R3b screens), 8072a7f (R3 review fix: op bodies on the real server contracts; backend `Run8/R3ContractTests.cs` 18/18 against the real API, dev_status R4 close). Tests: `mobile/src/domain/__tests__/measure.test.ts`, `mobile/src/screens-tests/readings-notes.test.tsx`, `parts-issue.test.tsx`.
- **Amended or owed by ruling:** Review fix A5/#5/#6: empty-input guard, cumulative-decrease confirm control, one-sided bound and scientific-notation decimals.
- **Disposition:** Resolved - built red-first and verified by the automated suites (mobile Jest/RNTL, backend integration against the real API); NOT yet live-verified: the Gate-4 runtime validation on the live stack and the live Playwright phone runs (e2e-mobile, port 8082) are owed.

REOPENED (Developer, 2026-11-13, end-to-end wiring audit K8-85, Runs/Run8/work/audit_e2e_wiring.md): one or more acceptance criteria are LOGIC-ONLY - the rule is built and tested against mocks, but a hop of the real path (screen reachability, native capture, file I/O, network call or server route) is missing. The audit names each AC and the missing hop. The earlier Resolution block stays as history; this entry is Open until the wiring round closes it.

## Gate 4 evidence check (2026-11-13)

Stays Open. No acceptance criterion has a live run through the real screens (Readings and Parts are reachable on the web target - W2-2 opens them - so Jest alone does not count):
- MOB-17-AC1 (out-of-range "Expected 0 to 100 psi", Save withheld): NOT-PROVEN - Jest readings-notes.test.tsx / measure.test.ts only; no live spec enters a reading.
- MOB-17-AC2 (cumulative decrease confirm with a required note): NOT-PROVEN - Jest only.
- MOB-17-AC3 (the op carries 71.5 and psi): NOT-PROVEN - and the op body carries no unit (audit slice B; the server uses the meter's unit) - needs a ruling or an AC amendment.
- MOB-17-AC4 (negative / fractional quantity refused inline): NOT-PROVEN - Jest w4b-quantity.test.tsx only; the whole-only half is owed until a count line carries its unit (K8-98 (7)).

## Gate 4 status (2026-11-14)

Stays **Open** (register K8-129): at least one acceptance criterion lacks the evidence Scott's Gate 4 rule needs (K8-87). Paths are under Runs/Run8/work/; "[n/96]" is the test's line in regression/20261114-0357/10-e2e-mobile.log (Gate 4 full regression, head 242e3a9).

- MOB-17-AC1: w6e1-readings.spec.ts "E1-18 MOB-17-AC1 + MOB-04-AC4 + MOB-17-AC3: out of range refused; ..." passed [68/96] and 2/2 in dev_scratch/k8127/readings1.log - **verified live**.
- MOB-17-AC2: w6e1-readings.spec.ts "E1-19 MOB-17-AC2: a decrease on a cumulative meter asks \"Lower than the last reading (18 450 h)\" with a required note" FAILED in the regression [69/96] on a data precondition (the run database ran out of meter-less seeded assets; harness edit 47b49f3, disclosed, K8-127 (1)) and passed in dev_scratch/k8127/readings1.log - **verified live** (single-spec rerun).
- MOB-17-AC3: the same E1-18 [68/96] (the reading op carries 71.5 and psi, ruling K8-107 (2)) - **verified live**.
- MOB-17-AC4: **MISSING** - no live spec enters -2 or 1.5 as a part quantity (the Parts screen is reachable on the web target, W2-2 [26/96]); proof is Jest w4b-quantity.test.tsx only, and the whole-numbers-only half waits until a part or count line carries its unit (K8-98 (7)). Owed: a live spec on Parts refusing both inline, or an Orchestrator ruling on the whole-only half.

## Resolution (Gate 5 prep, 2026-11-15)

Status Open -> **Resolved** (register K8-138). Every acceptance criterion has the evidence below. Rule: Scott's rule (K8-87) - every AC proved live or end to end through the real screens, Jest only where a browser cannot reach, backend integration only for a server-only AC, device-only checks marked owed, never faked. Paths are under Runs/Run8/work/ unless named. Final code head 267b81c (K8-136); the later commits up to 074d95ae change only the decision register and scripts/perf/run8-measure.mjs (git diff 267b81c..074d95ae). Each log line cited was read on disk for this block.
MOB-17 is a Should entry held to the same bar.

- MOB-17-AC1: w6e1-readings.spec.ts "E1-18 MOB-17-AC1 + MOB-04-AC4 + MOB-17-AC3: out of range refused; ..." passed [68/96] in regression/20261114-0357/10-e2e-mobile.log and 2/2 in dev_scratch/k8127/readings1.log - **verified live** (unchanged from K8-129).
- MOB-17-AC2: w6e1-readings.spec.ts "E1-19 MOB-17-AC2: a decrease on a cumulative meter asks \"Lower than the last reading (18 450 h)\" with a required note" passed in dev_scratch/k8127/readings1.log (single-spec rerun after the K8-127 (1) data-precondition harness fix) - **verified live** (unchanged from K8-129).
- MOB-17-AC3: the same E1-18 [68/96] (the reading op carries 71.5 and psi, ruling K8-107 (2)) - **verified live** (unchanged from K8-129).
- MOB-17-AC4: met BY CONSTRUCTION on the real screen under the Developer decision **K8-135** (standing ruling: decide, least invention): the Parts screen (scr-mob-parts mockup, mobile/src/app/wo/[id]/parts.tsx) has no quantity text field, only a stepper, so -2 and 1.5 cannot be entered; no entry field was invented. Live: e2e-mobile/k8134-parts-quantity.spec.ts "Q-1 MOB-17-AC4 (reachable half): the Parts stepper never goes below 1 or off whole numbers, offers no text entry, and sends nothing" - "1 passed" in dev_scratch/k8127/parts1.log and in the per-file run dev_scratch/k8127/pf-k8134-parts-quantity.log (f86b3f3; parts.tsx and the quantity rule are unchanged since - git diff f86b3f3..074d95ae). The -2 / 1.5 inline refusal rule itself, for any other entry path: Jest src/screens-tests/w4b-quantity.test.tsx, green in the final-head full Jest dev_scratch/k8137/04-jest.log (162 suites, 891 passed + 8 skipped) - **verified live (by construction on the stepper, K8-135); refusal rule verified (Jest)**.

**For Scott** (K8-135): the AC's literal "-2 and 1.5 entered and refused inline" cannot happen on the signed screen; the AC wording amendment, or a future typed quantity field, is the Orchestrator's choice. Also noted: issueAsync calls validateQuantity(qty, { wholeOnly: false }), so a fractional quantity would pass that check if a future entry path allowed one (harmless on the stepper today); the whole-numbers-only half still waits for a part or count line that carries its unit (K8-98 (7)).
