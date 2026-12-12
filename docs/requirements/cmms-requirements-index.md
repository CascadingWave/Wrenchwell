# Wrenchwell: Requirements Index and SME Review Coverage

**Updated:** 2026-10-30 (after the competitive review and Module I). **Total defined requirements: 308** (counted by script; no duplicate IDs; Must 161, Should 110, Could 37; WOM-43 was reserved and is covered by RPT-08).

**Run 2 (change run R2, 2026-11-01):** 19 further entries (C-01 to C-16 carry-overs, AST-30, INV-29, lead fixes) are listed in `README.md` section "Run 2"; decisions D1 to D13 in `run2-decision-register.md`. The phase file is not changed by this authoring step (the AST-13 and INV-31 ruling waits for Owner).
**All files are in** `<WW_PRIVATE_WORK_DIR>\Business_Requirements\` (moved there from `Documents\CMMS\` on 2026-10-30). The handoff (`CW_CMMS_Handoff_v2.md`), `Wrenchwell_SME_Agent_Prompt.md` and `Personas\` sit one level up, in `<WW_PRIVATE_WORK_DIR>\`. The repo `CascadingWave/Wrenchwell` gets a requirements folder at onboarding.

## 1. Where each module's requirements are stored

| Module | Requirements file | IDs | Count | SME session record | Decision IDs |
|---|---|---|---|---|---|
| A. Work requests and orders | `cmms-business-requirements.md` | WRQ-01 to 15; WOM-01 to 42, 44 to 56 | 15 + 55 = 70 | `cmms-elicitation-01-work-requests-and-orders.md`, `cmms-elicitation-02-regulation-driven-decisions.md` | D1 to D12, D2a, D4a |
| B. Preventive maintenance and scheduling | `cmms-business-requirements-B-pm-and-scheduling.md` | PMS-01 to 24; PLN-01 to 15 | 39 | `cmms-elicitation-03-pm-and-scheduling.md` | DB1 to DB6 |
| C. Assets and locations | `cmms-business-requirements-C-assets-and-locations.md` | AST-01 to 30 | 30 | `cmms-elicitation-04-assets-and-locations.md` | DC1 to DC6 |
| D. Parts, inventory and purchasing | `cmms-business-requirements-D-parts-inventory-purchasing.md` | INV-01 to 34 | 34 | `cmms-elicitation-05-parts-inventory-purchasing.md` | DD1 to DD7 |
| E. Mobile and offline | `cmms-business-requirements-E-mobile-and-offline.md` | MOB-01 to 28 | 28 | `cmms-elicitation-06-mobile-and-offline.md` | DE1 to DE8 |
| G. Reporting and KPIs | `cmms-business-requirements-G-reporting-and-kpis.md` | RPT-01 to 27 | 27 | `cmms-elicitation-08-reporting-and-kpis.md` | DG1 to DG7 |
| H. Platform | `cmms-business-requirements-H-platform.md` | PLT-01 to 54 | 54 | `cmms-elicitation-07-platform.md` | DH1 to DH10 |
| I. AI features | `cmms-business-requirements-I-ai-features.md` | AIF-01 to 26 | 26 | in the same file (session 09 notes) | DI1 to DI6 |
| F. Optional packs | **Not drafted yet.** Candidates are in `Regulations\analysis\` | L1 to L7 (the lockout candidates, now SAF- in the Safety pack); P1 to P6 and FDA-01 to FDA-06 (the regulated electronic records candidates, now REC- in the Regulated records pack, F3); SAF-01 to 10; FDA-01 to 10; FLT-01 to 07; REF-01 to 10 (now the pack rows listed in F5); HCF-01 to 05 | 49 candidates | (after Phase 1a starts) | DF (later) |

**Supporting files:** `cmms-decision-register.md` (every decision and status); `cmms-competitor-landscape.md`; `cmms-user-feedback-and-practice-research.md`; `Regulations\` (22 source files, 6 mapping files); `Personas\` (10 personas); `cmms-panel-review-01.md`; `cmms-product-competitive-review.md`; `cmms-customer-discovery-plan.md`; `Wrenchwell_SME_Agent_Prompt.md`; `CW_CMMS_Handoff_v2.md` (handoff and follow-ups).

## 2. SME review coverage

**Update 2026-10-30: Panel review 01 (`cmms-panel-review-01.md`) had all nine personas review all modules together, which closes the per-module gaps in the matrix below. The matrix shows the original module sessions. No real practitioner has reviewed anything (follow-up F4).**

### Original module sessions

R = reviewed in that module's session. L = led that session. A = reviewed through a short addendum. Blank = **not reviewed**.

| Module | Marcus (planning) | Rosalie (field) | Anil (reliability) | Gwendolyn (storeroom) | Walter (safety, records) | Colette (HVAC) | Terrence (fleet) | Priya (platform) | Raymond (operations) |
|---|---|---|---|---|---|---|---|---|---|
| A work requests and orders | R | R | R | R | R | | | | |
| Decisions D1 to D12 (session 02) | R | R | R | R | R | | | | |
| B preventive maintenance and scheduling | L | R | R | R | R | | | | |
| C assets and locations | R | R | L | R | R | R | R | | |
| D parts and purchasing | R | R | R | L | R | R | R | | |
| E mobile and offline | R | L | R | R | R | R | R | | |
| H platform | R | R | R | R | R | | | L | |
| G reporting and KPIs | L | | L | R | R | | | R | A |

**Gaps:**
- Priya and Raymond were created after Modules A to E, so neither has reviewed them. Colette and Terrence have not reviewed A, B, G or H.
- Rosalie did not review G.
- **No full-panel, cross-module consistency review has been done yet.** Each session reviewed one module.
- No food-safety or healthcare-facilities persona exists yet (created when those packs are designed).
- **No real practitioner has reviewed anything** (follow-up F4).

## 3. Checks run on 2026-10-30
- A script counted 269 defined requirement IDs, found no duplicate IDs, and found one reference to an undefined ID (WOM-43, reserved on purpose and now covered by RPT-08).
- One count error was found and corrected: Module A said 52 work order requirements; the correct number is 51.

## 4. Recommended next review
A **full-panel review pass** over all 269 requirements with all nine personas, producing: conflicts between modules, requirements that overlap or contradict, missing requirements per persona, and a priority view for Phase 1a. Then the kickoff brief is written from the result.

## 5. Run 8 (native mobile, Phase 1b), added 2026-11-11

Run 8 adds 66 entries in `entries/` (phase run8, status Open except 5 Deferred): 24 for Module E and PLT-62 rows with no earlier entry, 9 `-R8` entries for rows whose earlier entry is Closed and untouched (MOB-08, 09, 24, 25, PLT-19, 27, 53, WOM-33, WOM-51), and 33 `MR8-nn` slices for server, test, hardening and deferred items with no BR row. Rounds: `run8-rounds.md`. Rulings: `run8-decision-register.md` (D1 to D43 and R8-01 to R8-70). MOB-01 to MOB-29 are now each covered: MOB-02, 03, 26 (1a) stay with their Run 3 entries; MOB-13 is Deferred.

## Pack-to-core crosswalk notes (Run 9 AM-25)

The old label L1 to L7 in the earlier index row for Module F was wrong. L1 to L7 are the lockout candidates, now SAF- in the Safety pack. The
regulated electronic records candidates are P1 to P6 and FDA-01 to FDA-06 in the mapping file, now REC- in the Regulated records pack (F3).
REF-01 to REF-10 are now the pack rows listed in F5. (Amended 2026-11-15 by AM-25, Run 9 round R7; wording only; the OneDrive
Business_Requirements files are not edited, PK12.)

## Run 17 (1.0 acceptance run, no new features), added 2026-12-06

Run 17 adds `FX17-n` entries in `entries/` (phase run17, tag REUSE): R1 FX17-1..9 (test reliability), R2 FX17-10..20 (Run 16 carried findings), R3 FX17-21..29 (native mobile), R4 and R5 rows appended when those rounds start. Rounds: `run17-rounds.md`; notes: `run17-requirement-notes.md`; forks: `run17-decision-register.md` (F1900 and up). The status of each requirement lives in its entry only.

## Run 18 (cloud install kit: Azure and AWS, dry run only), added 2026-12-08

Run 18 adds `FX18-n` entries in `entries/` (phase run18): R1 FX18-1..12 (A no per-server state, B bootstrap without superuser), R2 FX18-13..20 (C storage providers), R3 FX18-21..26 (D Azure kit), R4 FX18-27..30 (E AWS kit), R5 FX18-31..34 (F facts, scaling, mobile guide; G release docs). Rounds: `run18-rounds.md`; notes: `run18-requirement-notes.md`; forks: `run18-decision-register.md` (F1952 and up; F1950 and F1951 were used by Run 17). The status of each requirement lives in its entry only.
