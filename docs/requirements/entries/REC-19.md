---
id: REC-19
title: "Signatures used only by their owner (no delegate, administrator, support or break-glass signing)"
module: "Pack D Regulated electronic records (REC)"
priority: Must
phase: run15
slice: "F3"
round: "R2"
status: Resolved
source: "F3 file row REC-19 (S11 11.200(a)(2)); PLT-17; PLT-43; PLT-14; grounding G2 (REC-19); Addendum PD10"
tag: REUSE
decisions: ["PD10", "D9", "Run 9 R3 K-series"]
owner-overlap: "REC-21 (only people), REC-20 (reset), REC-18 (badge), REC-28 (authority theory)"
screens: ["pack records/:id signing dialog", "delegations"]
components: ["RecordSignatureService.SignCoreAsync", "IAccessEvaluator.HasActiveDelegationAsync", "RecordsSideEffects.AuditRequiredAsync", "OperatorBoundaryTests"]
---

# REC-19 - Signatures used only by their owner

## Requirement

**Signatures used only by their owner.** There is no "sign on behalf" action. Delegation (PLT-17) cannot cover a Part 11 style signature. An administrator cannot sign as another user. In hosted mode the platform operator and support access (PLT-43) cannot sign or edit signed records. A break-glass administrator account (PLT-14) cannot sign. Acceptance: a delegate acting for an approver is refused at a Part 11 style slot; a support session cannot reach the signing service; each attempt is logged. Priority: Must (Pack-1). Source: 11.200(a)(2); PLT-17; PLT-43; PLT-14.

## Grounding

Tag: REUSE (structure holds; named refusal and pinning tests owed).

- The signer is always the session owner (`Modules.Retention/RecordSigning.cs:84-89`; `SignerUserId = checkedBy.Result.SignerUserId` `:415`); no on-behalf action exists.
- Delegation passes only `{area}.approve` (`Modules.Access/AccessEvaluator.cs:126-133`); the signing route needs the sign verb (`RecordSigning.cs:239`), so a delegate is refused with the generic 403 and a `security.access_denied` row (`Api/Infrastructure/Pipeline.cs:339-375`). An external account is never a delegate (`AccessEvaluator.cs:117`).
- `OnBehalfOfId` is set only when a delegated grant is USED (`AccessEvaluator.cs:35-40`), and no delegated grant exists for `sign`, so a refusal keyed on `OnBehalfOfId` (the grounding option) would never fire (RC5).
- Operator and support: `Modules.Platform` may not name `AppDbContext` (`tests/Wrenchwell.Tests.Structural/OperatorBoundaryTests.cs`, per grounding, not re-read lines); break-glass runs as `SystemJob` and `HumanSigner.Ensure` refuses it (`Hosting/BreakGlass.cs:20-80`, per grounding).

## Design

- In `SignCoreAsync`, when `records.EnsureAsync(Actions.Sign, ...)` throws `ForbiddenException` and the caller is an active delegate of any person for area `pack_records` (new `IAccessEvaluator.HasActiveDelegationAsync(userId, area)` over the same query as `DelegatedAsync`), answer 403 `signature_delegate_not_allowed` ("A delegation never covers a signature."), audited `records.signature.refused` with the required audit unit (PD10). The pipeline's denial row still exists. Same lookup at the work order sign route. A delegate who also holds the verb in their own right signs as themselves.
- A body field naming another signer (`signerUserId`, `signer`, `onBehalfOf`) is rejected 422.
- New structural test: no route under `/operator` and no `Modules.Platform` type references `RecordSignatureService`, `SignatureService` or `ISigningCeremony`.
- Break-glass leaves signing counters alone (a test; the lock itself is R3).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Platform lens (Priya Nair persona): an administrator must not be able to impersonate; the named refusal lets a manager see why the delegation did not help [SME]. Records lens (Walter Fontaine persona): the refusal row is the evidence that the attempt was made and stopped [SME].

## Acceptance

### REC-19-AC1: a delegate at a Part 11 slot is refused by name
- **Given** Alpha, Marcus Lee (approver) delegates `pack_records` approval to Dana Ortiz for the week, and Dana holds no sign verb
- **When** Dana posts a signing to Marcus's approval slot on record R-200
- **Then** 403 `signature_delegate_not_allowed`, nothing stored, a `records.signature.refused` row and a `security.access_denied` row exist, and the work order sign route answers the same way

### REC-19-AC2: an administrator cannot sign as another (negative)
- **Given** Imani Okafor with `users.administer`, and Marcus Lee's slot
- **When** Imani posts a signing for Marcus's slot with a body carrying `signerUserId` = Marcus
- **Then** 422 for the field; without the field the signature, if it passes the ceremony, stores Imani's own id and name, never Marcus's

### REC-19-AC3: support, break-glass and the operator realm cannot reach signing
- **Given** the hosted operator realm, the break-glass command and an operator token
- **When** each tries to reach a signing route or the signing services
- **Then** no `/operator` route reaches the signing services (structural test), the break-glass run as `SystemJob` is refused by `HumanSigner`, and no signature row exists; break-glass leaves the signing counters unchanged

### REC-19-AC4: a revoked delegation and a double submit
- **Given** the delegation of AC1 revoked at 09:00 and the delegate's request replayed five times at once
- **When** Dana posts at 09:05 and replays the same operation id
- **Then** every call is refused the same way with one refusal row per distinct attempt, and no signature appears

### REC-19-AC5: tenant isolation with a control
- **Given** a delegation row in organization Bravo naming a Bravo user and an Alpha record id
- **When** that Bravo user posts a signing to the Alpha record
- **Then** 404 with the unknown-id body, no row, and the Bravo delegation never grants anything in Alpha; control: Alpha's own signer signs, 200

## Resolution (Run 15 R2)
Resolved in the Run 15 R2 commit on feature/20261129-wrenchwell-run15 (sha in dev_status R2 STOP IDLE); evidence: tests REC19_* in backend/tests/*/Run15 green. Disposition: resolved, not yet live-verified (runtime validation at Gate 4).
