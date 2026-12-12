---
id: REC-49
title: "AI content in signed records (guard only: AI never signs, provenance reserved)"
module: "Pack D Regulated electronic records (REC)"
priority: Should
phase: run15
slice: "F3"
round: "R4"
status: Resolved
source: "F3 file row REC-49; grounding G3 (REC-49, ruling R8); Addendum PD21, PD4, PD10"
tag: NET-NEW
decisions: ["PD21", "PD4", "PD10", "AIF-03", "AIF-06", "DI2", "Run 12 S27"]
owner-overlap: "REC-21 (only people sign, R2), REC-50 (no automated close), Module I (not built)"
screens: []
components: ["structural scan PackDRecordGuardTests (allow-list of signature writers)", "RegulatedActorGuard / HumanSigner (built)", "SignedContent builder (unchanged)"]
---

# REC-49 - AI content in signed records

## Requirement

AI never signs, certifies or approves (DI2, AIF-03). Text or values a person accepted from an AI suggestion show their AI provenance (AIF-04) inside the signed record, and the signing screen says "includes AI-suggested content accepted by (name)". Signatures, credentials and signing statements are never sent to a model (AIF-06). Acceptance (F3): a closeout note accepted from a suggestion shows the AI marker on the screen, the signing screen and the inspection copy. Priority: Should (Pack-1). Source: AIF-03; AIF-04; AIF-06; DI2; DI6; SME:IB, WF. In this build only the guard half is buildable: no AI module exists (PD21).

## Grounding

Tag: NET-NEW, guard only. Re-read on main 6bc2978c.

- No AI module; `ActorKind.Ai` is set nowhere except guards; audit columns `ai_origin` and `ai_suggestion_ref` exist and nothing sets them (`Data/Generated/Entities.g.cs:1992`, `Modules.Audit/AuditWriter.cs:203`).
- Person-only signing is enforced three ways: `HumanSigner.Ensure` (`Retention/RecordSigning.cs:208-212,412`), `RegulatedActorGuard` refusing sources import_batch, rule, sync, ai, system (`SharedKernel/RegulatedActorGuard.cs:23`), and database triggers (signer is the creator).
- Seven files construct a signature row: `Retention/FleetDriverService.cs`, `PackRecordService.cs`, `PermitSigning.cs`, `ProcedureHeaders.cs`, `RecordSigning.cs`, `Work/SignatureContentStore.cs`, `Work/SignatureService.cs` (G3 listed six).
- `SignedContent` has no provenance key (`Retention/PackRecordService.cs:1108-1112`); verify rebuilds with the same builder and compares the hash, so an always-present new key would turn every earlier signature into `changed_after_signing`.

## Design

- No change to any signed-content builder. Reserved rule for the day Module I ships: provenance enters signed content only as a conditional key `ai_provenance`, present when at least one field carries an `ai_origin` marker, under content shape v2 (PD4); the field marker, the signing screen line and the copy marker land together.
- Structural allow-list scan of signature writers with a planted-violation control (the Run 12 S27 pattern); the guard-call coverage list is extended to the Pack D record types; no file outside the guards sets `ActorKind.Ai`.
- Integration: AI-kind and `ai`-source actors, and rule, import, sync, API key and service account, are refused at the slot sign route; one refusal row each; nothing stored.

## SME lens notes

AI persona lenses, not experts; no compliance sign-off. Workflow lens (WF): the real risk is a person signing without reading an AI suggestion; that is Module I's measure (acceptance rate), not a Pack D control [SME]. Inspector lens (IB): an inspection copy that hides AI origin would be a defect; the reserved conditional key keeps every earlier signature verifiable.

## Acceptance

### REC-49-AC1: no non-person actor signs a Pack D record (negative control)
- **Given** Lakeview Plant (Alpha), a `part11` slot of a regulated record assigned to Dana Ortiz, an AI-kind actor, a person acting through source `ai`, an API key, a service account, a rule, an import batch and a sync caller
- **When** each calls the slot sign route for Dana's slot
- **Then** each is refused 403 (`signature_human_only` or `regulated_action_person_only`), one refusal row names the actor kind and source, no signature or content row is stored, and no approval queue entry exists

### REC-49-AC2: the signature writer list is closed (structural, with control)
- **Given** the scan over `backend/src` and an in-memory planted file that constructs a signature outside the allow-list
- **When** the scanner runs on the repository and on the planted text
- **Then** the repository reports exactly the 7 allowed files, each creating signatures only behind the guard calls; the planted text is reported (detector control); a new writer file fails the test until it is added with a reason

### REC-49-AC3: earlier signatures still verify; tenant isolation of the refusal rows
- **Given** a signature stored before the round (golden vector) and an AI attempt against Alpha's record by an actor of organization Bravo
- **When** the record is verified after the round, and Nadia Cole (Bravo administrator) reads Alpha's refusal rows
- **Then** verify returns `verified` with the same hash (no `ai_provenance` literal exists in code); Nadia sees no Alpha refusal row and the attempt against Alpha's record id is the unknown 404

## Resolution (Run 15 R4)
Resolved in the Run 15 R4 commit on feature/20261129-wrenchwell-run15 (sha in dev_status R4 STOP IDLE); evidence: tests REC49_* in backend/tests/*/Run15 green. Disposition: resolved, not yet live-verified (runtime validation at Gate 4).
