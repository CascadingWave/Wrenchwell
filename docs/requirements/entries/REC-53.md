---
id: REC-53
title: "Classification note (closed or open system, recorded by the customer)"
module: "Pack D Regulated electronic records (REC)"
priority: Should
phase: run15
slice: "F3"
round: "R4"
status: Resolved
source: "F3 file row REC-53; grounding G3 (REC-53); Addendum PD6, PD12, PD16; RD7"
tag: REUSE
decisions: ["RD7", "PD6", "PD1", "RC2 (citation and pointer, no definition text)", "HR27 wording scan"]
owner-overlap: "REC-01 (pack setup and notice, R1)"
screens: ["admin/pack-settings (regulated_records)", "notice regulated_records.system_definitions"]
components: ["pack notice regulated_records.system_definitions", "pack_settings esystem_classification, esystem_classification_note", "PackSiteSettingService (built draft and approval)", "wording scan (Tests.Structural)"]
---

# REC-53 - Classification note

## Requirement

The settings screen quotes the definitions of closed and open systems (access controlled, or not controlled, by the persons responsible for the content of the records). It gives a field where the customer records its own classification, who decided and when. The product makes no determination. Acceptance (F3): the field is audited; the definitions match the source text. Priority: Should (Pack-1). Source: S11 11.3(b)(4), (9), 11.10, 11.30; SME:WF, PN. Open question Q6 (is a licensee-installed server closed, a hosted tenant open or closed) is counsel's.

## Grounding

Tag: REUSE (pack data). Re-read on main 6bc2978c.

- Pack settings items `{key, label, type, default, choices, max_length, verb, protected}` with a reasoned draft and a second administrator's approval; the drafter cannot approve (409 `setting_approver_must_differ`); who and when are the row's proposed_by, approved_by, approved_at (`Config/PackSiteSettingService.cs:67-150,242-290`; events `config.packsetting.*`).
- Pack notices with version, effective date, citations and statements marked `counsel_to_confirm` (`Packs.Contracts/PackManifestValidation.cs:776-824`; `Config/PackNotices.cs`).
- The Healthcare wording scan pattern (HR27: no "compliant", "complies") exists in `Tests.Structural` Run 13b suites.

## Design

- Data: settings `regulated_records.esystem_classification` (choice `not_decided`, `closed`, `open`; default `not_decided`; protected) and `regulated_records.esystem_classification_note` (text, max 1000; protected); notice `regulated_records.system_definitions`, text status `placeholder`, two statements with `counsel_to_confirm true`, citations 21 CFR 11.3(b)(4) and 11.3(b)(9).
- Difference from the row (RC2, ruling for Owner): the notice carries the citations and a pointer to the source, not the definition text, because the product ships no regulation text; the acceptance "definitions match the source text" becomes "each notice item names its citation and the statements are marked for counsel". Counsel may supply text in a later content version (`supplied`).
- The wording scan covers every string of the regulated_records content: forbidden `compliant`, `complies`, `certified`, `meets part 11`, `audit ready`, `fda approved`.

## SME lens notes

AI persona lenses, not experts; no compliance sign-off. Workflow lens (WF): a small plant needs one field and one sentence, not a legal memo [SME]. Counsel lens (PN): Q6 is open; the default `not_decided` keeps the product from implying an answer.

## Acceptance

### REC-53-AC1: classification is drafted, approved by a second administrator and audited
- **Given** Lakeview Plant (Alpha), administrators Ravi Menon and Priya Shah with `pack_records.administer`, the setting at `not_decided`
- **When** Ravi drafts `closed` with a reason and a start date, tries to approve it himself, then Priya approves it
- **Then** Ravi's approval is refused 409 `setting_approver_must_differ`; Priya's succeeds; the value in force is `closed`; the row shows proposed_by Ravi, approved_by Priya and approved_at; `config.packsetting.drafted` and `config.packsetting.approved` are audited; a non-administrator's draft is refused 403

### REC-53-AC2: notice and wording scan (negative control)
- **Given** the shipped notice and a planted content string "The pack is compliant"
- **When** the notice is read, and the wording scan runs over the content and over the planted string
- **Then** the notice lists both citations, carries no definition text and marks each statement `counsel_to_confirm`; the scan passes the content and fails the planted string

### REC-53-AC3: tenant isolation
- **Given** Alpha's approved classification and Nadia Cole (Bravo administrator)
- **When** Nadia reads and drafts the setting through her own settings route and lists Alpha's drafts
- **Then** her value reads `not_decided` for Bravo, Alpha's row is never visible to her, and a draft for Alpha's setting id is the unknown 404

## Resolution (Run 15 R4)
Resolved in the Run 15 R4 commit on feature/20261129-wrenchwell-run15 (sha in dev_status R4 STOP IDLE); evidence: tests REC53_* in backend/tests/*/Run15 green. Disposition: resolved, not yet live-verified (runtime validation at Gate 4).
