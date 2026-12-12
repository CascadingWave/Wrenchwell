---
id: REL-R7-5
title: "Release notes for 1.0 core in plain language: built, deferred (with the run that takes it), owed human checks"
module: "Release hardening; Documentation"
priority: Must
phase: run7
slice: S6
status: Resolved
source: "scope.md 1C and section 6 lean 6; item_list.md REL-R7-5; Runs/Run1 to Run6 Gate 5 reports (sections Built vs deferred, Not walked and owed human checks); docs/runbooks/release.md; Data/Seed/system-seed.json:3 (core installed_version 1.0.0); grounding_B.md section 2 (no in-app About found by about, version, release notes in shell and features)"
parent: "Workstream C, round R4. Written last, from the final state."
decisions: ["scope lean 6", "no new screen (no in-app About exists; none is added)", "English only (P3)"]
owner-overlap: "Gate 5 package (the same content, layered), REL-R7-6 (demo), carry-over reports of Runs 1 to 6"
screens: []
components: ["docs/release/ReleaseNotes_1.0_core.md (new)", "docs/runbooks/release.md (link added)", "a structural check that every requirement entry is accounted for"]
---

# REL-R7-5 - Release notes 1.0 core

## Requirement

A plain-language document for the licensee (a maintenance manager, not a developer) at `docs/release/ReleaseNotes_1.0_core.md`, with three parts and a short intro that states the version (core 1.0.0, `system-seed.json`), what it needs to run (the existing install docs, no cloud kit: Run 18) and the standing rules (no PDF, no outbound push, English and USD only, WCAG not claimed).

1. **Built:** by area (Requests, Work orders, Scheduling and PMs, Assets and locations, Inventory and purchasing, Reporting, Platform and API, Onboarding), one or two sentences per capability a user can name, mentioning the role that uses it. Drawn from requirement entries marked Closed (`docs/requirements/entries/*.md`), not from memory.
2. **Deferred, with the run that takes it:** every PARTIAL or deferred item from the Gate 5 reports of Runs 1 to 7 and the Run 7 carry list, each with a one-line reason and the run or release that takes it (for example PDF output, webhook push, sandbox self-service, BI connectors, packs, native mobile, FIFO costing, AI mapping).
3. **Owed human checks:** every "not walked" item from the Gate 5 reports (a real email arriving, a phone camera, a spreadsheet opening edge characters, webhook push to a real URL, practitioner and counsel review of retention and audit packet, the narrated walkthrough), each with who should do it.

A short "Known limits" section lists numbers the licensee can hit: import row limits (parts, stock, vendors 5000; users 200; others 50 000), export `max_rows` and `queue_rows`, file size, report timeouts, all read from rule data (the document states where each is set). No in-app About page is added.

## SME lens notes

AI persona lenses, not experts. Tags: [V] [SME] [INF] [U].
- Priya Nair [SME]: release notes are where a buyer finds out what is not there; say so plainly [INF].
- Walter Fontaine [SME]: owed human checks are an honest list, not a hidden one [INF].

## Acceptance

### REL-R7-5-AC1: Red test, every Closed entry is accounted for
- **Given** the requirement entries in `docs/requirements/entries`
- **When** a structural test lists entries with `status: Closed` or `Resolved`, and reads the release notes
- **Then** each id appears in the notes' appendix table (built, partial or deferred) and the test fails when an entry is missing (negative control: a fixture entry absent from the notes)

### REL-R7-5-AC2: Deferred items name their run
- **Given** the Deferred section
- **When** it is read by the test and by a reviewer
- **Then** every row has a reason and a named run or release, none says "later", and each PARTIAL item of the Run 6 Gate 5 report section 5 (PLT-30, PLT-31, PLT-32, PLT-54, RPT-03, RPT-04, RPT-14, RPT-15, RPT-17, RPT-18, RPT-21, RPT-23, RPT-24) appears with its Run 7 outcome (built, shrunk, deferred)

### REL-R7-5-AC3: Owed human checks are complete
- **Given** the Gate 5 reports of Runs 1 to 7, section "Not walked and owed human checks"
- **When** the section is compared to the notes
- **Then** every item appears once with who should do it and the notes add no claim of sign-off (no legal, compliance or accessibility certification is claimed)

### REL-R7-5-AC4: Plain language
- **Given** the notes
- **When** they are read
- **Then** they contain no internal ids in the body text (ids only in the appendix), no table or class names, sentences under 30 words on average, and the numbers in Known limits equal the seeded rule data (a test reads the seed and compares)

### REL-R7-5-AC5: Docs wiring
- **Given** `docs/runbooks/release.md` and the repository README
- **When** they are read
- **Then** both link to the release notes and the notes name the Run 7 walkthrough as an owed check until Scott has seen it

## Permissions

None.

## Blast radius

Documentation and one structural test. Risk Low.

## Screens

None (no in-app About; the notes are a document).

## Out of scope here

Marketing copy, a changelog per commit, translation, legal terms, an in-app About page.

## Open questions

- Whether an in-app About is wanted for 1.1 (lean: later).

## Test notes

structural (entry coverage, rule-data numbers); review by the orchestrator for plain language.

## Resolution (Run 7 Developer)

- Evidence: commit 225a2dd (harness, scale-up, baseline doc), with af16efb..0af6ee4 and d218a13 for the REL tests. docs/release/ReleaseNotes_1.0_core.md (built by area, deferred with the run or release that takes it, owed human checks, known limits read from rule data, upgrade notes incl. FND-R7-0 runtime 10.0.15, the token hash change and the empty named-site refusal), linked from README.md and docs/runbooks/release.md; structural test Run7RoundR4ReleaseNotesTests (QA qa15) checks the appendix of every Closed or Resolved entry, the deferred rows, plain language and the limits against the seed.
- Disposition: resolved; full regression at the Gate 4 head owed; the measured stack ran a Debug API (stated in the doc)
