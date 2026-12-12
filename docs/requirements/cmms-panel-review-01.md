# Wrenchwell: Full-Panel Review 01 (all nine personas, all modules)

**Date:** 2026-10-30. **Scope:** every requirement file (A to E, G, H) plus the regulation mappings. **Method:** Claude played all nine personas (`Personas\`) over the whole set, and ran scripts to count requirements, check IDs and priorities, and search for gaps. **AI lenses, not real experts; findings are [SME] opinion** until a real practitioner confirms them (follow-up F4).
**Result:** 276 requirements after this review (269 before, 7 added; one existing requirement raised in priority). No duplicate IDs. Priority mix: **Must 151, Should 100, Could 25.**

## 1. Verdict by persona

| Persona | Verdict | Top asks |
|---|---|---|
| Marcus (planning) | Approve with changes | Phase tags on every requirement; crafts and skills (added as PLN-15); a shift handover log (added as WOM-53, Could); for the first web release, a schedule board with dates and frozen week, with the capacity warning as a stretch |
| Rosalie (field) | Approve with changes | Web first means **no offline in plant dead zones in the first release**; disclose it to pilot customers. Fast closeout stays. Operators who are not technicians sign in by QR plus PIN (added as PLT-53) |
| Anil (reliability) | Approve with changes | Inspection routes (added as PMS-24); a downtime cost rate (added as AST-29); failure-code lists per asset class in the first release; fix KPI definitions at architecture time |
| Gwendolyn (storeroom) | Approve with changes | Repairable spares (added as INV-34); align the safety data sheet items; a USB or Bluetooth barcode scanner acts as keyboard input, so it should work with the web app in the first release (to confirm at architecture) |
| Walter (safety, records) | Approve with changes | A safety incident log in the Safety pack (added as SAF-11); permit engine, inspection record and out-of-service must be in the **core** as D7 promised, with permit content in the pack; hard-stop behavior specified at architecture |
| Colette (HVAC) | Approve with changes | The packs come later, but the core needs **extension points** so a pack can add calculations (leak rate) and deadline clocks, not just data; custom fields per asset class in the first release |
| Terrence (fleet) | Approve with changes | Daily vehicle reports are done by drivers, not technicians (PLT-53 covers it); odometer meters are in the core; the Fleet pack arriving after the first release means fleet customers cannot be first, which is acceptable |
| Priya (platform) | Approve with changes | Outbound-call wording fixed (PLT-04); keep the first-release platform minimal: tenancy, sign-in with MFA, roles, audit, retention engine, API, import, backup and restore, upgrade; hosted-operations features follow the build; a restore test on the release checklist |
| Raymond (operations) | Approve with changes | Budgets (added as RPT-27); a downtime cost rate (AST-29); the leadership page needs a fallback for safety events until the incident log exists |

## 2. Findings

| # | Type | Finding | Severity | Resolution |
|---|---|---|---|---|
| R-01 | Gap | **189 of 269 requirements had no phase tag.** Modules A to D and most of E carry none; only G and H are tagged | High | Phase assigned per requirement when the kickoff brief is written, using the rule in section 4 |
| R-02 | Overlap | 13 concepts are defined in more than one module | Medium | Designate one **owner** per concept (section 3); other requirements reference it |
| R-03 | Conflict | PLT-04 ("no outbound calls") conflicts with email, push and SSO, which are outbound by nature | Medium | **Fixed**: PLT-04 now says no calls to CascadingWave or to a third party the licensee has not configured |
| R-04 | Conflict | P8 (web first) vs. scanning and offline: cycle counts (INV-28), QR labels (AST-24) and scanning (MOB-12) assume a phone app; offline is native-only | High | Decision DR1: in the first release scanning uses the phone browser camera (support on phones to be verified at architecture); offline arrives with the native app; consider an installable web app with limited offline at architecture time |
| R-05 | Gap | RPT-11 and RPT-20 needed **budgets** and a **downtime cost rate**, with no requirement to capture them | Medium | **Added** RPT-27 and AST-29 |
| R-06 | Gap | RPT-20 listed "safety events" but nothing captures incidents | Medium | **Added** SAF-11 (Safety pack, later); until then the page shows safety-flagged work orders (DR3); RPT-20 updated |
| R-07 | Gap | Pre-use checks and daily vehicle reports are done by **operators and drivers**, who are not maintenance staff, and no role covers them | High | **Added** PLT-53 (limited role, sign-in by QR plus PIN, no seat limits); DR2 |
| R-08 | Gap | No crafts and skills list, so capacity by craft and qualification warnings had no data | Medium | **Added** PLN-15 |
| R-09 | Gap | Inspection routes (rounds), shift handover, repairable spares | Low | **Added** PMS-24, WOM-53, INV-34; none verified in the competitor research, so they need practitioner confirmation |
| R-10 | Quality | Public request link and QR needed stronger protection | Medium | **Raised** WRQ-12 from Should to Must and extended it. (A duplicate WRQ-15 was drafted and removed during this review) |
| R-11 | Quality | Four open-question cells were stale after decisions were approved (WOM-26, WOM-27, WOM-28, WOM-30) | Low | **Fixed** |
| R-12 | Risk | **151 Must items** of 276 (55 percent) is a lot for a first release | High | The phase rule in section 4 sorts them; expect the first release to be a subset of the Musts |
| R-13 | Open | WRQ-09 asks if the first release includes escalation timers | Low | Yes: PLT-27 already includes escalation rules; confirm at kickoff |
| R-14 | Architecture | Packs need **code extension points** (calculations, clocks), not only data (PLT-37) | Medium | Carry into the architecture stage; name the extension points there |
| R-15 | Checked, no issue | Labor rates exist (WOM-18, admin-defined); downtime is separate from labor (WOM-19); reopen vs. locked closeout is consistent; hosted offboarding purge is consistent with the retention default | none | none |

## 3. Overlaps: one owner per concept (applied when the kickoff brief is written)

| Concept | Owner | Others reference it |
|---|---|---|
| Notifications | PLT-27 (service, escalation, preferences) | WOM-33, PLN-10, WRQ-08 define events only |
| CSV import and export | PLT-31 (framework) | WOM-44, AST-08, INV-33, PMS-18, RPT-23 supply templates |
| Retention | PLT-23 (engine) | WOM-49 holds the defaults list as data |
| Audit trail | PLT-22 | WOM-30 uses it |
| Roles and permissions | PLT-16 | WOM-41 lists the baseline roles |
| Qualifications | PLT-18 (data) | WOM-11 (assignment warning) |
| Meters | PMS-20 | AST-22, PLT-34 |
| Bill of materials | INV-06 | AST-20 |
| Regulatory inspection tracker | PMS-22 (engine) | WOM-50 is the user-facing record; merge at kickoff |
| Data quality | RPT-18 | WOM-46, AST-06, AST-07 supply signals |
| Signatures | WOM-51 (levels) | PLT-13 (credentials), MOB-18 (offline) |
| Out of service | WOM-47 | AST-15, PMS-14 |
| Documents and safety data sheets | AST-19 | INV-04; SAF-08 merges into INV-04 |

## 4. Proposed phase rule for the first web release (1a)
- **1a core loop:** requests (WRQ) to work orders (WOM) to assets and locations (AST) to the PM engine (PMS: calendar, meter, hard limits, deadline clocks, tracker) to basic parts (INV: issue, receive, reserve, reorder points) to standard reports and dashboards (RPT 1a) on the platform baseline (PLT 1a, including PLT-53).
- **1a stretch:** Should items that depend on the core loop (capacity warning, parts forecast, SSO, scheduled reports).
- **1b (native app):** MOB offline, push, biometric, voice, workstation mode, distribution.
- **Later (L) and packs (F):** ERP connectors, BI connectors, hosted-operations tooling, AI, and every pack.
- Every requirement gets a phase tag in the kickoff brief; Must items that do not fit 1a are re-tagged 1b or later with a reason.

## 5. New decisions (working defaults)

| # | Decision | Recommended |
|---|---|---|
| DR1 | Web first without offline | First release scans through the phone browser camera; offline arrives with the native app; decide at architecture whether an installable web app with limited offline is worth it |
| DR2 | Operator and driver role | A limited role, signing in by QR scan plus PIN, with no seat limits (PLT-53) |
| DR3 | Safety events on the leadership page | Show safety-flagged work orders until the Safety pack's incident log exists |
| DR4 | Overlap owners | Use the owner table in section 3 when assigning phases at kickoff |

## 6. What this review did not do
It did not involve a real practitioner. It did not review the 49 pack candidates in depth (Module F is not drafted). It did not validate any KPI formula against the paid SMRP standard.
