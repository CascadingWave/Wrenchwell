---
id: REC-21
title: "Only people sign (every actor kind refused at the signing service)"
module: "Pack D Regulated electronic records (REC)"
priority: Must
phase: run15
slice: "F3"
round: "R2"
status: Resolved
source: "F3 file row REC-21 (S11 11.200(a)(2)); PLT-58; AIF-03; grounding G2 (REC-21); Addendum PD10, PD21"
tag: REUSE
decisions: ["PD10", "PD21", "D9", "Run 12 S27"]
owner-overlap: "REC-19 (owner only), REC-49 (R4 AI guard), REC-51 (R4 imported), REC-50 (R4 addenda only)"
screens: ["none (service and database)"]
components: ["RecordSignatureService.RegulatedActorSignAsync", "RegulatedActorGuard", "HumanSigner", "RecordsSideEffects.AuditRequiredAsync", "ServiceAccountService"]
---

# REC-21 - Only people sign

## Requirement

**Only people sign.** The signing service accepts only the human actor type. Rules (PLT-58), AI, imports, API keys, service accounts and device sync cannot be the signer, and service accounts cannot be granted a signing permission. This is enforced at the signing service itself and at the database, not only by the rule engine. Acceptance: a request carrying a service-account key to the signing endpoint is refused; a rule action "sign" does not exist; the refusal is audited with the actor type. Priority: Must (Pack-1). Source: PLT-58; PLT-60; AIF-03; DI2; 11.200(a)(2).

## Grounding

Tag: REUSE (Run 9 PEN-24 built; CG7 refuted).

- `RegulatedActorSignAsync` (`Modules.Retention/RecordSigning.cs:197-213`) refuses non-person kinds and the sources `import_batch`, `rule`, `sync`, `ai`, `system` under a person's id, `signature_human_only`, with a `records.signature.refused` row; `RegulatedActorGuard.RefusedSources` (`SharedKernel/RegulatedActorGuard.cs:23`).
- `HumanSigner.Ensure` again at write (`RecordSigning.cs:412`) and at the ceremony (`Modules.Work/SignatureService.cs:217`); database CHECK `signer_actor_kind = 'person'` (M095, per grounding, not re-read).
- Service accounts cannot hold `sign` (`Modules.Identity/ServiceAccounts.cs:43-62`).
- `ActorKind` has seven values (`SharedKernel/Core.cs:37-49`).
- Gap: `RecordsSideEffects.AuditAsync` swallows a failed refusal audit write (`RecordSigning.cs:60-70`); PD10 requires a 500.

## Design

- Test: a structural/integration test over `Enum.GetValues<ActorKind>` asserts every non-User kind is refused at the pack record signing route (403, one refusal row with the actor kind); a new kind without a signing decision fails the build. Production code: none for the behaviour.
- `RecordsSideEffects.AuditRequiredAsync` (exception propagates) is used for `signature_human_only` and the other PD10 refusals of R2; a refusal whose audit row cannot be written answers 500, never a clean 403.
- A sync replay of a signature operation is refused and not applied; an import row carrying a signer name is stored as unsigned text only. AI never signs (PD21: no signed-content change; the allow-list scan is R4).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Governance lens (Imani Broussard persona): "AI never signs" must be a test that fails when a new actor kind appears, not a promise [SME]. Platform lens (Priya Nair persona): a refusal that cannot be recorded must fail loudly [SME].

## Acceptance

### REC-21-AC1: every non-person actor kind is refused and audited
- **Given** Alpha's record R-300 with a Part 11 slot and one actor each for ServiceAccount (API key), SystemJob, Operator, Ai, Contact and Rule
- **When** each posts a signing to the slot
- **Then** every call is refused (403 `signature_human_only` or the not-found for kinds with no route), no signature row exists, each refusal row carries its actor kind, and a seventh kind added to the enum without a decision fails the structural test

### REC-21-AC2: refused sources under a person's id (negative)
- **Given** Dana Ortiz acting through an import batch, a sync replay and an automation rule, and a service account asking for a `pack_records.sign` scope
- **When** each tries to sign, and the scope is requested
- **Then** the signing is refused `signature_human_only` with a row, the replay is quarantined and not applied, the import stores a signer name as unsigned text only, and the scope is refused at creation

### REC-21-AC3: a refusal whose audit row cannot be written is a 500
- **Given** the refusal audit unit forced to fail
- **When** a service-account key posts a signing
- **Then** the answer is 500 (not a clean 403), no signature row exists, and with the audit working the same request is 403 with its row

### REC-21-AC4: tenant isolation and repeat
- **Given** an Alpha API key and a Bravo record id, and the same refused request sent five times with one operation id
- **When** the key posts to the Bravo record, and to the Alpha record repeatedly
- **Then** the Bravo id answers 404 with no row; the Alpha repeats are refused each time, no signature row exists, and the rows count equals the attempts; control: Dana signs her own slot, 200

## Resolution (Run 15 R2)
Resolved in the Run 15 R2 commit on feature/20261129-wrenchwell-run15 (sha in dev_status R2 STOP IDLE); evidence: tests REC21_* in backend/tests/*/Run15 green. Disposition: resolved, not yet live-verified (runtime validation at Gate 4).
