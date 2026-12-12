---
id: REC-13
title: "No transfer by ordinary means (only the signing service writes a signature)"
module: "Pack D Regulated electronic records (REC)"
priority: Must
phase: run15
slice: "F3"
round: "R1"
status: Resolved
source: "F3 file row REC-13; grounding G1 (REC-13); Addendum PD10"
tag: REUSE
decisions: ["PD10 (RS: no administrator, support, break-glass, service account, API key, rule, import, sync or AI signs; a refusal whose audit row cannot be written is a 500)", "PD21 (AI never signs)", "Run 9 R3 (three layers)", "RS-21 (sync stays a refused source)"]
owner-overlap: "REC-12 (restore passes the run), REC-17/18/21 (R2 ceremony and owner-only), REC-51 (imported records carry no signatures, R4), REC-49 (AI guard, R4)"
screens: []
components: ["HumanSigner.Ensure", "RegulatedActorGuard.IsRefusedSource", "SignatureService.SignAsync and PreVerifyAsync (source refusal added)", "structural test T6 (Run9RoundR3Tests.cs:385-409)", "actor kind x signing path matrix"]
---

# REC-13 - No transfer by ordinary means

## Requirement

**No transfer by ordinary means.** A signature row can be created only by the signing service after a successful ceremony (REC-15, REC-16). The API, CSV import, rules, AI and database roles used by the application cannot write signature fields. Imported records carry no signatures (REC-51). Backup and restore bring signatures back verifiable. Priority: Must (Pack-1). Source: S11 11.70; PLT-22 (imports unsigned); PLT-03; SME:PN, WF. Acceptance (F3): an API call, an import row and a rule action that each try to create or copy a signature are refused and audited with the actor type; a restore into a clean environment passes REC-12.

## Grounding

Tag: REUSE for the creation guards. Re-verified on main 6bc2978c.

- Structural test T6: every C# file that inserts into `app.signature`, `app.record_signature` or `app.certification` calls `HumanSigner.Ensure`, and Automation and Imports name no signing service (`tests/Wrenchwell.Tests.Structural/Run9RoundR3Tests.cs:385-432`).
- Person only in three layers: `HumanSigner.Ensure`, the regulated-actor guard refusing sources `import_batch`, `rule`, `sync`, `ai`, `system` even under a person's id (`SharedKernel/RegulatedActorGuard.cs:17-37`; used by `PackRecordService.cs:620-623` and the slot route), and the database (`actor_kind = 'human'` CHECK and the K520 insert trigger: signer is the creating person, an active user, never the system actor, `M089:166,192-208`).
- Service accounts hold no signing permission (machine scopes exclude `sign`; `Identity/ServiceAccounts.cs:42-70`, per grounding).
- GAP: the work-order step route calls `HumanSigner.Ensure` (`Work/SignatureService.cs:60`) but not the source refusal that the pack routes use; the closeout path signs through `PreVerifyAsync` (`:266`). A person's session acting through a refused source reaches it. Low risk, a difference from the pack path.
- G1: the application role `ww_app` holds INSERT on the signature tables (`M089:187`); the structural scan is the control, a separate role is not proposed.

## Design

- Add `RegulatedActorGuard.IsRefusedSource(actor.Source)` after `HumanSigner.Ensure` in `SignatureService.SignAsync` and `PreVerifyAsync`: 403 `signature_human_only`, audited `workorders.signature.refused` in its own unit of work with actor kind and source (never a credential); no row. A refusal whose audit row cannot be written is a 500 (PD10).
- Extend the T6 matrix test: actor kind (service account, rule, import, sync, AI, system job) x path (work-order step, closeout, slot, record-level, certification, permit slot); each refused 403 with the actor kind audited and no row.
- Restore: covered by REC-12 (`Tools audit-verify` exit code); nothing to add here.

## SME lens notes

AI persona lenses, not experts; no compliance sign-off. Identity lens (Priya Nair persona): the matrix of who cannot sign is a test over every ActorKind, so a new actor kind fails the build until it is classified [SME]. Records lens (Walter Fontaine persona): "an import row cannot carry a signature" must hold for a copy as well as a create.

## Acceptance

### REC-13-AC1: every non-person actor is refused on every signing path
- **Given** Alpha, a service-account key, an automation rule, an import batch, a sync caller, an AI call and a system job, each with a request to sign
- **When** each tries the work-order step, the closeout, a slot, the record-level and the certification routes
- **Then** every attempt is refused 403 (`signature_human_only` or `regulated_action_person_only`), the audit row names the actor kind and, for a person under a refused source, the source, and no signature row exists; a key asking for the scope `pack_records.sign` is refused at scope creation

### REC-13-AC2: the work-order route refuses a refused source (red first)
- **Given** Dana Ortiz's person session carrying source `rule` (planted in the harness) and the order's step signature
- **When** Dana signs the step and then the closeout
- **Then** both are refused 403 `signature_human_only` with `workorders.signature.refused` audited in its own transaction and no row; today the step signing proceeds

### REC-13-AC3: the database refuses a transferred or forged row (negative control)
- **Given** the owner-less application role and the harness
- **When** it inserts a signature with a different `created_by`, with the system actor, with an inactive user, and with another organization's pack record id
- **Then** the first three are refused WW001 and the fourth by the composite foreign key and the row policy

### REC-13-AC4: replay returns the first result
- **Given** a slot signing with operation id OP-13 and an audit sink that fails once
- **When** the signing is sent twice and, separately, a refusal is attempted while the audit write fails
- **Then** the second signing returns the first result with no second row; the refusal whose audit row cannot be written answers 500, never a clean 403

### REC-13-AC5: restore keeps signatures verifiable, and another organization cannot sign into Alpha
- **Given** a restore into a clean environment and Nadia Cole of Bravo
- **When** the bulk verify runs on the restored data, and Nadia tries to sign Alpha's slot by id
- **Then** the run reports zero mismatches and Nadia gets the same 404 as for a random id with no signature and no audit row in Alpha

## Resolution (Run 15 R1)
Resolved in the Run 15 R1 commit on feature/20261129-wrenchwell-run15 (see Podium-ModuleStatus.md / dev_status R1 STOP IDLE for the sha); evidence: tests REC13_* in backend/tests/*/Run15 green. Disposition: resolved, not yet live-verified (runtime validation at Gate 4).
