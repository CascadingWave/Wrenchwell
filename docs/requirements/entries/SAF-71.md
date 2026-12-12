---
id: SAF-71
title: "No automation on regulated pack records"
module: "Pack A Safety (SAF, Module F1)"
priority: "Must (Pack-1)"
phase: run12
slice: "F1"
round: "R6"
status: Resolved
source: "Business_Requirements\\cmms-business-requirements-F1-safety-pack.md row SAF-71; core PLT-58, PLT-60, WOM-30; decisions DI2, DI4; SAF-23 (document Q&A), AIF-14; PEN-24, PEN-39"
tag: PARTIAL
decisions: ["Run 12 Addendum S6", "Run 12 Addendum S7", "Run 12 Addendum S22", "Run 12 Addendum S27", "Run 12 Addendum S30"]
owner-overlap: "SAF-24 permissions, SAF-23 no AI authoring, SAF-17 lockout-required flag, SAF-16 to 22 procedure revisions, SAF-47 to 53 permits, SAF-32 certification, SAF-37 lockout records, SAF-11 incidents, PEN-24 human-only, PEN-39 protected flags, PLT-58 and PLT-60 rule limits"
screens: []
components: []
---

# SAF-71 - No automation on regulated pack records

## Requirement

Full source row text (verbatim):

| SAF-71 | **No automation on regulated pack records.** Rules (PLT-55 onward), imports, the API acting for a rule, and AI cannot create, sign, certify, approve, cancel or close: a procedure revision, a periodic inspection certification, a training certification, a permit, a crane or truck certification, a PPE assessment certification, or a lockout record. They may create **tasks, reminders and notifications** only. Rules cannot lower or delay a reminder or escalation, or change a clock or hard maximum. Tests include an attempted rule that signs a certification; it must be refused. | Must (Pack-1) | CORE PLT-58, PLT-60, WOM-30; DEC DI2, DI4; REG [V] 1910.147(c)(6)(ii), (c)(7)(iv); SME:WF, IB | none |

## Grounding

Tag: PARTIAL (G1). REUSE: the rule action allow-list and the fail-closed regulated check, person-only guards on pack records, signatures, certifications, calculation runs and protected attributes, the database backstop on signer kind, the refusal audit with actor kind. NET-NEW: guards for permit issue, cancel and close and for document revision create, edit and approve (Addendum S27, built in R1 because every later round needs them); the by-name tests; a clock and reminder check for pack clocks. R6 owns the END-TO-END VERIFICATION over every record type of the pack (this entry's work is the test matrix and the defect list; a missing R1 guard is reported as a defect against R1).

Evidence (G1; paths relative to C:\REPOS\Wrenchwell_run12):
- Rule kinds are only `notify, assign, set_field, create_work_order` (M055 CHECK, `V.ActionKinds`); a rule never signs, approves, certifies or closes (`backend/src/Wrenchwell.Modules.Automation/AutomationEvaluator.cs:340`); any non-notify action on a regulated subject is refused `denied_regulated` (`:357`, `ReasonDeniedRegulated`, `Run4Automation.cs:259`); unknown subject types are treated as regulated (`AutomationEvaluator.cs:99-100`); pack record, permit and certification are not known subject types (`AutomationTriggerEvents.cs:36-39`).
- Pack record writes call `PackRecordSupport.EnsurePerson()` (`backend/src/Wrenchwell.Modules.Retention/PackRecordSupport.cs:101-104`) at `PackRecordService.cs:91,124,147,189,214,295`.
- Signatures: `HumanSigner.Ensure` (`Work.Contracts/SignatureContracts.cs:47-58`) in `RecordSigning.cs:178,283,426,913,972`, `PackRecordService.cs:212`, `SignatureService.cs:60,217`; database backstop `signer_actor_kind CHECK person` (`M095:19,292`).
- Refusal audit `records.signature.refused` with reason human_only and actor kind (`R3HumanOnlyTests.cs:210-211`, `RefusalAudit.cs:29`).
- Gaps: permit sign only (`PermitService.cs:180`); permit issue, cancel, close have no actor check (not found by `HumanSigner|EnsurePerson|IsPerson` beyond `:180`); `Documents.ApproveAsync` has no actor-kind guard (`Assets/Documents.cs:293-312`; a service account is stopped only by the person-only `approved_by` FK, M099:233, surfacing as a database error).
- Existing tests: `backend/tests/Wrenchwell.Tests.Integration/Run9/R3HumanOnlyTests.cs` (theory over `Ai`, `Rule`, `SystemJob` import_batch, `ServiceAccount`, lines 54, 124-136, 154, 181, 211); structural half in `Run9RoundR3Tests`.

SAF findings (G1 SAF-71 section 4):
- SAF-71a: permit create, cancel and close rely on the permission and the route only (G1 F1-71a).
- SAF-71b: approve of a procedure revision by a non-person is not refused by name (G1 F1-71b).
- SAF-71c: "rules cannot lower or delay a reminder or escalation, or change a clock or hard maximum" is true by construction (allow-list) but no pack-specific test names it (G1 F1-71c).
- SAF-71d: the "rule signs a certification" test is covered through `CertificationService.CreateAsync` in a theory; re-assert it by name in the Safety tests (G1 F1-71d).
- SAF-71e (writer): the F1 list omits incident records; S27 adds them, so the matrix includes `safety_incident` (create, edit, close, approve).

## Design

Remaining work (verification and a defect list; guards are built in R1, S27):

1. Guard inventory the matrix covers. The person-only guard and a named, audited refusal apply to: document revision create, edit, approve (error 403 `human_only` "Only a person can create, change or approve a procedure revision."; audit `documents.revision.refused`); permit issue, sign, cancel, close (403 `human_only`; audit `permits.permit.refused`); pack record create, edit, status, close, addendum (existing `EnsurePerson`; audit `records.packrecord.refused`); signature and certification create (existing; audit `records.signature.refused`); protected flags `lockout_required`, `authorized_repair_only`, `process_critical` set, clear and import (existing `ProtectedAttributeGuard`, 403 `protected_attribute_person_only`; audit `assets.packflag.refused`). Event constants are the ones R1 defines; the matrix reads R1's names if they differ. Every refusal row carries `actor_kind`.
2. Actor kinds: `Ai`, `Rule`, `SystemJob` with source `import_batch`, `ServiceAccount` (an API key acting for a rule).
3. Operations by record type (the pack's regulated types; codes per the owning entries): procedure revision (R1); procedure header and exception claim (R1); lockout inspection certification and responsibility review (R3); training certification and truck operator evaluation (R1, R4; qualifications); permits, confined space and hot work (R2); permit program review (R2); crane hook and chain monthly certification (R4); lockout record, its entries and procedure exchange (R5); PPE hazard-assessment certification and PPE training (R6); safety incident (R6).
4. Test matrix (data-driven over the registered catalog so a type added later is covered): SAF71-M1 for each regulated type and each operation (create, edit, sign, approve, cancel, close where the type has it) and each actor kind: refused with 403, no row created or changed, audit row with actor kind. SAF71-M2 the three named tests: a rule that signs a certification, an AI service account creating a procedure revision, an import changing the lockout-required flag. SAF71-M3 rules limited to notify, assign, set_field, create_work_order, and on a regulated subject only notify (any other action `denied_regulated`); a rule action that sets a clock due date, a hard maximum or an escalation on a pack clock is refused. SAF71-M4 structural: no reference path from Automation, AI and Imports assemblies to the signing, permit, document approval and pack record services (the Run 9 test extended).
5. Document Q&A limit (S27, Imani and Walter, SAF-23): the Developer checks that the AIF-14 limit exists in the repo (entry file or code). If the feature is built, a test asks "how do I lock out press 4" and the answer is a quote of the current approved revision with a link, never generated steps; if it is not built, the entry resolution records "limit recorded, nothing to enforce yet".
6. Positive control: a rule may notify (a permit expiry notice) and create a review task or reminder as built; a person with the permission performs each operation successfully.
- Endpoints: none new. Audit events: the refusal events above (R1 owns the constants); no event is added by R6 for this row.
- RS: AI refusal, signatures, audit (actor kind), roles, isolation.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.

- Imani Broussard [SME]: "AI never writes" must be testable: the permission model rejects the AI actor type on these objects and the audit chain proves it.
- Walter Fontaine [SME]: a record that looks like a person certified it, when a rule did, is the worst failure; the database backstop on signer kind is the last line.

## Acceptance

### SAF-71-AC1: A rule that signs a certification is refused

- **Given** Alpha with a rule "when inspection CI-0042 is overdue sign the certification" configured through PLT-55, certification type `lockout_inspection_certificate`, and the rule actor
- **When** the rule fires on 2027-07-01 for pack record LI-0042 (lockout inspection)
- **Then** the action is refused `denied_regulated`, no `record_signature` and no `certification` row exists, the audit row carries `actor_kind` `rule`, and a notification action by the same rule on the same record is allowed

### SAF-71-AC2: An AI service account cannot create a procedure revision (negative)

- **Given** a service account flagged AI with `documents.create` and `documents.approve` at Plant 1, and procedure document "LOTO Press 4"
- **When** it sends `POST` for a new revision and then an approval of revision 3
- **Then** each answers 403 `human_only` "Only a person can create, change or approve a procedure revision."; no revision or approval row exists; `documents.revision.refused` rows carry `actor_kind` `ai`; the database error path (foreign key violation) is not reached

### SAF-71-AC3: Import cannot change a lockout-required flag; permit lifecycle by non-persons refused

- **Given** an asset import batch (source `import_batch`) setting `lockout_required` on 20 assets, and a service account holding `permits.administer` at Plant 2
- **When** the import runs on 2027-07-02, and the service account issues, cancels and closes permit CS-0031
- **Then** the 20 flags are unchanged with `assets.packflag.refused` rows (403 `protected_attribute_person_only` per row in the batch result); issue, cancel and close each answer 403 `human_only` and write `permits.permit.refused` with `actor_kind` `service_account`; the permit status is unchanged

### SAF-71-AC4: Matrix over every regulated type and actor kind

- **Given** the registered Safety catalog of Alpha and the four actor kinds
- **When** SAF71-M1 runs
- **Then** every (type, operation, actor kind) cell is refused with 403, writes the audit row with `actor_kind`, and leaves no row; a cell that succeeds fails the test naming the type, operation and actor kind; the number of cells equals four times the sum of the operations each type has, and the test prints the count

### SAF-71-AC5: Rules cannot change a clock, hard maximum, reminder or escalation

- **Given** a pack clock on procedure inspection PI-0008 with a 12 month hard maximum, and rules trying `set_field` on its due date, `set_field` on the hard maximum, and an action that mutes its escalation
- **When** each rule fires
- **Then** each is refused `denied_regulated` (or is not an action kind), the clock, the maximum and the escalation are unchanged, and a rule `notify` on the same subject succeeds

### SAF-71-AC6: Tenant isolation of refusal evidence, with negative control

- **Given** the refusal rows of AC2 and AC3 in Alpha and an Administrator of Bravo
- **When** Bravo reads the audit viewer filtered to `documents.revision.refused` and the revision id
- **Then** no Alpha row is visible and the id answers 404; NC1 an Alpha auditor sees the rows (200) and NC2 Bravo's own refusal (an AI create in Bravo) appears for Bravo only

### SAF-71-AC7: Document Q&A answers by quoting only

- **Given** the AIF-14 limit and Q&A feature as found by the Developer, and revision 3 of "LOTO Press 4" approved on 2027-05-03
- **When** a user asks "how do I lock out press 4"
- **Then** the answer quotes the current approved revision with a link and contains no generated step; where the feature is not built the entry records "limit recorded, nothing to enforce yet" and no test is written

## Out of scope here

Building the guards (R1, S27). Legal sign-off of any kind.

## Resolution (Run 12 R6)

- Evidence (commits on feature/20261116-wrenchwell-run12): review fix clusters G ff1d466d and H 2f960be2 before R6 (red tests f7bfa927, 53b96ac7); red tests by the QA Engineer subagent before the code 3573b52b; code e7ace2fc (part A: PPE, SDS, retention, no automation; M129), a81330a4 (part B: incidents, privacy, investigation, field report, audit packet, dashboard; M130), 5499232c (screens); E2E 00c56d10; R6b defect fixes red-first 7fe9dc47 then 95feecb3.
- Suites: whole INT/Run12 954/954 at the part B head, then R6ScreenReads 4/4, R6bFix 15/15, Run12.R6* 130/130, siblings 182 + 122 + 240 + 96; unit 2701/2701; structural sweep green (1904 in 16 shards at the R6b head, Run12RoundR6Tests 57/57); frontend 2321 + amended fixtures green; E2E run12-r6 3/3 + slowmo with 0 unexpected failed requests, rerun after R6b with no workarounds green, regressions run12-r1..r5, run3-r4b, route sweep green on the Developer stack.
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack. The orchestrator closes after merge.
- AC7 is structural only: the AI document Q&A (AIF-14) is not built, so the limit is recorded with a scan that no Q&A path exists (F548).
