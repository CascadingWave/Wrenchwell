---
id: PEN-24
title: "Only people sign (shared guard, database backstop, refusal tests)"
module: "Pack enablement (PEN, Module K)"
priority: Should
phase: run9
slice: "K"
round: "R3"
status: Resolved
source: "Business_Requirements/cmms-business-requirements-K-pack-enablement.md PEN-24 (CG-18; F3 CG7; REC-21; HCF-49); grounding K3.md PEN-24"
tag: REUSE
decisions: ["Addendum D9", "Addendum D30", "Addendum D28", "Addendum D31"]
owner-overlap: "WOM-25 and WOM-51 (human-only decision already recorded), PLT-20, PLT-58, PLT-60, AIF-03, PEN-25, PEN-27, PEN-28 (every new signing path calls the same guard)"
screens: []
components: ["HumanSigner.Ensure (extracted shared guard)", "SignatureService", "RecordSignatureService", "CertificationService", "signer_actor_kind CHECK"]
---

# PEN-24 - Only people sign

## Requirement

Full source text: "**Only people sign.** The signing action accepts only a human actor. A service account, rule, import, sync job or AI cannot sign, whatever permission it holds (PLT-20, PLT-60, AIF-03). A rule cannot sign, approve, certify or close a regulated record, **even when the rule safeguards (PLT-58) are not yet built**. Workaround if late: permission configuration only"

Priority: Should (Run 2). Open question in source: none.

## Grounding

Tag: REUSE. The rule is built for every existing signing path; the K workaround line is out of date. Remaining work: one shared guard, a database backstop, and an automated refusal test for each actor kind and each path.

Evidence:
- Human-only checks at `SignatureService.cs:56` (`SignAsync`), `:163` (`PreVerifyAsync`), `:191` (`SignForCloseoutAsync`, also `v.UserId != actor.ActorId`), `:421` (`PolicyAsync`); code `signature_human_only` (`SignatureContracts.cs:162`).
- `ActorKind { User, ServiceAccount, SystemJob, Operator, Ai, Contact, Rule }` (`Wrenchwell.SharedKernel/Core.cs:37-50`); an API key always becomes a service account (`Pipeline.cs:133-136`); rules run as `ActorKind.Rule` (PLT-60, M046).
- Machine scopes never include sign: `MachineActions = [View, Create, Edit, Export]` and `HumanOnlyAreas` (`ServiceAccounts.cs:42-72`); `sign` is a sensitive action (`system-seed.json:36`).
- Automation action kinds restricted in the database to `notify, assign, set_field, create_work_order` (M055 comment item 3); PLT-58 entry Closed (`docs/requirements/entries/PLT-58.md` line 8).
- Test `WOM25_AC3_GivenNoSignRightMachineOrgBOrAnonymous_WhenSigning_ThenRefusedAndNothingStored` (`SignatureTests.cs:192`). No import path creates signatures.

SAF findings for this row:
- SAF-24a: the K clause "even when the rule safeguards (PLT-58) are not yet built. Workaround if late: permission configuration only" is stale: PLT-58 is Closed (Run 4 R7, M055, Gate 4 M057). This entry removes the workaround note from the requirement text of record (the amendment is in AM-13's change log).
- SAF-24b: the check is in services only; `app.signature.created_by` is a plain uuid (`M038:73`); there is no database backstop.
- SAF-24c: `ActorKind.Ai` is refused by the same check, but no AI test exists on the signing route.

## Design

- Shared guard: extract the four duplicated lines into one `HumanSigner.Ensure(ActorContext)` (Work contracts); every signing entry point calls it first: the four existing methods, `RecordSignatureService.SignAsync` (PEN-25), group acknowledgments (PEN-27), `CertificationService.CreateAsync` (PEN-28) and sign-only signings. A structural test scans for code that inserts into `app.signature`, `app.record_signature` or `app.certification` and requires the file to call `HumanSigner.Ensure`. A second structural test proves the Automation, AI and Imports modules have no reference path to the signature entities or services (same pattern as the D2 calculation isolation test).
- Database backstop (new migration, number assigned at build): add `signer_actor_kind text NOT NULL DEFAULT 'user' CHECK (signer_actor_kind = 'user')` to `app.signature` (a constant default, so no row is updated and the sealed-table trigger does not fire) and the same column with the same CHECK on `app.record_signature` and `app.certification` at creation. The services write the actor kind from `ActorContext.ActorKind`; a path that forgets the guard fails at the database with 23514, `ck_signature_signer_actor_kind`. The signer id also keeps its composite FK to `app.app_user`, which holds people only (service accounts are a separate table), so a service account id cannot be a signer. Disclosed: one additive column on a sealed S2 table, required by D9.
- Refusals are audited: `workorders.signature.refused` (work order paths) and `records.signature.refused` (record paths) with reason `human_only` and the actor kind, written in the refusal's own transaction; nothing is stored.
- Endpoints: no new route; the existing refusals keep 403 `signature_human_only`. Permission verbs unchanged (`sign` stays a human-only area verb; machine scopes unchanged). Retention: none new. RS: signatures, roles, audit. Protected attribute: signer identity is taken from the session, never from the request body.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Walter Fontaine [SME]: a signature means a person took responsibility; any path where a process can produce one defeats the record, so the backstop belongs in the database [INF].
- Priya Nair [SME]: a test that names every actor kind and every path is what an auditor can be shown; a comment in code is not [INF].

## Acceptance

### PEN-24-AC1: every non-person actor kind is refused on every signing path (table-driven)
- **Given** the actor kinds ServiceAccount, SystemJob, Operator, Ai, Contact and Rule, and the paths: step signing, pre-verify, closeout, return to service, addendum, record signing, group acknowledgment and certification
- **When** each combination submits a signature holding every permission the fixture can grant
- **Then** each is refused 403 `signature_human_only`, no row is stored in `app.signature`, `app.record_signature` or `app.certification`, and an import-source actor (`source import_batch` kind SystemJob) and a sync job are refused the same way

### PEN-24-AC2: the database refuses what a buggy service would allow
- **Given** a test that bypasses the service and inserts into `app.record_signature` as `ww_app` with `signer_actor_kind = 'ai'`, then 'rule', then 'service_account'
- **When** the insert runs
- **Then** each is refused with 23514 naming `ck_record_signature_signer_actor_kind`; the same for `app.signature` and `app.certification`; an insert with a service account id as `signer_user_id` is refused by the composite FK

### PEN-24-AC3: a rule cannot be given a signing action
- **Given** an automation rule whose action kind is `sign`, `approve`, `certify` or `close`
- **When** the rule is saved
- **Then** it is refused (the M055 CHECK, 23514) with no rule stored; the structural test shows no reference from the Automation or AI modules to the signature services

### PEN-24-AC4: tenant isolation with a negative control
- **Given** a record of organization A and a user of organization B holding `records.sign`
- **When** B signs A's record id
- **Then** 404 (the same answer as for a random id), nothing stored, and a refused attempt by a B service account on its own record is refused 403 `signature_human_only`; the A user signs normally (negative control)

### PEN-24-AC5: audit of the refusal
- **Given** an AI actor attempting a record signature
- **When** the refusal happens
- **Then** `records.signature.refused` is written in the refusal transaction with reason `human_only` and `actorKind = ai`, and the audit row carries ids, not text of any person

## Out of scope here

Changing the machine scope lists. The removal of the K workaround text is an amendment recorded under AM-13.

## Open questions

- None.

## Resolution (Run 9 R3)

- Evidence (commits on feature/20261112-wrenchwell-run9): red tests 586a0d9 (QA, before the code; K524 amendment) and 66849da (slot view); code eddc744 (M095 and the R3 services), 317c26b (test repairs, K604), 66849da (screens, K616, K617), ebc8a6c (slot view, pack-record signing policy), the spec-fix commit after it (K618).
- Suites: unit 2211/2211; structural full 1312/1312; integration Run9 602/602, signature/closeout/addenda/verification/records/notification 432/433 (the red is the pre-existing time-of-day dependent Run 7 test CO_R7_3_AC2, finding R9-F10), identity/session/federation/isolation/grants/provisioning 1676/1677 (R9-F1); frontend unit 1895/1895; E2E run9-r3 3/3 three times (first pass 2/3 on a spec defect), run9-r2 4/4, run9-r1 3/3, config-r3 3/3, route sweep 2/2, sign and closeout chains 16/16; 0 failed requests on the new pages.
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack. Signature and identity behaviour is RS for Scott (Gate 5). The orchestrator closes after merge.
