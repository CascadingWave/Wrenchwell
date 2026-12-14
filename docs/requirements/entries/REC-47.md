---
id: REC-47
title: "Training record for the e-record system (warning at grant and at signing)"
module: "Pack D Regulated electronic records (REC)"
priority: Should
phase: run15
slice: "F3"
round: "R4"
status: Resolved
source: "F3 file row REC-47; grounding G3 (REC-47); Addendum PD1, PD19, D6/RD5"
tag: PARTIAL
decisions: ["PD1", "PD19", "D6", "RD5", "PEN-30", "F505"]
owner-overlap: "REC-27 (qualification gating at signing, built), REC-57 (signers report lists the gap), REC-20/REC-21 (attestation, R2)"
screens: ["admin/users/:id role assignment answer", "admin/qualifications", "reports/regulated_records.signers"]
components: ["pack content qualification_requirements (ers_training)", "PackQualificationRequirementProvisioner (built)", "QualificationRequirements.CheckSigningAsync (built)", "SigningGrantTrainingCheck (new, in UserService.AssignAsync)", "audit identity.qualification.warning_at_grant"]
---

# REC-47 - Training record for the e-record system

## Requirement

A qualification type "electronic records and signature training" exists with date, content version and optional expiry (PLT-18, D6). The system warns at signing-permission grant and at the signing screen when it is missing or expired; the warning does not block unless the customer sets it (REC-27). A report lists signers and their training status. The training of developers and vendor staff is a vendor process outside the product. Acceptance (F3): a user with no training record sees a warning at grant; the report lists the gap. Priority: Should (Pack-1). Source: 21 CFR 11.10(i); PLT-18; D6; SME:WF.

## Grounding

Tag: PARTIAL. Re-read on main 6bc2978c.

- Qualification types are tenant data; a pack ships a type and a requirement row at switch-on (`Identity/PackQualificationRequirements.cs:28-145`; subject `record_type` takes a code, block only when checked at signing alone, F505).
- Signing already evaluates the requirement in the signing transaction: a gap on a warn row asks for a reason and writes `identity.qualification.signing_warning_overridden`; a block row refuses 409 `qualification_required` and audits `identity.qualification.signing_blocked` (`Retention/RecordSigning.cs:366-369`, `QualificationRequirements.CheckSigningAsync`).
- Role assignment is `UserService.AssignAsync` (`Identity/UserAndRoleServices.cs:292-336`), route `POST /users/{id}/role-assignments`; it answers the id only and has no qualification hook. The existing assignment warnings belong to work order assignment (`Identity/PackAssignmentWarningsSource.cs`).
- Not found: a grant-time warning; a signers and training report (REC-57).

## Design

- Pack data: type "Electronic records and signature training" (no validity number, no frequency shipped: SME, ruling for Owner); one requirement item per Part 11 style record type, `check_at ["signing"]`, `mode warn`, citation 21 CFR 11.10(i). The customer may edit the row to block at signing (F505 allows block at signing alone).
- Code: after `AssignAsync` saves the assignment, `SigningGrantTrainingCheck` runs when the pack is on at an assigned site and the role holds a verb `sign` now. If the person holds no valid training (`QualificationStatus.Holds`), the answer is `{ id, warnings:[{code ers_training_missing|expired|suspended|revoked, typeName, expiresOn?}] }` and `identity.qualification.warning_at_grant` is audited. The assignment is never blocked.
- The training's content version is stored in the qualification `basis` object key `content_version`; no new column, no migration.
- Not covered and listed: team role grants, invitation acceptance (not verified to call `AssignAsync`); the signers report covers every path.

## SME lens notes

AI persona lenses, not experts; no compliance sign-off. Workflow lens (WF): a quality lead wants to see the gap at the moment of the grant, not in an audit; a warning that cannot be dismissed into a block keeps a small plant working [SME]. Counsel question Q13 (which record types need a hard block) stays open; the product ships a warning only.

## Acceptance

### REC-47-AC1: warning at grant for a person with no training
- **Given** Lakeview Plant (organization Alpha, synthetic), the `regulated_records` pack on at site North Line, role "Maintenance Signer" holding `pack_records.sign`, Dana Ortiz with no qualification of the training type, and administrator Ravi Menon with `users.administer`
- **When** Ravi grants Dana the role at North Line with a reason
- **Then** the assignment is stored, the answer carries one warning `ers_training_missing` naming the type, `identity.qualification.warning_at_grant` is audited with Dana's id and the role, and the signers report lists Dana with `training_gap` true

### REC-47-AC2: expired training asks a reason at signing; the customer can make it block (negative control)
- **Given** Dana holds the training with an expiry date in the past, and a `part11` slot of a regulated record assigned to her
- **When** she signs without a reason, then with a reason of 10 or more characters, and later the customer sets the requirement row to block at signing and she signs again
- **Then** the first call is refused 409 `qualification_warning` and nothing is stored; the second stores the signature and one `identity.qualification.signing_warning_overridden` row; after the customer sets block, the third is refused 409 `qualification_required` and `identity.qualification.signing_blocked` is written in its own unit

### REC-47-AC3: replay and tenant isolation
- **Given** Dana's training lapse, a second role grant of the same role, and Nadia Cole, administrator of organization Bravo, with a qualification of a same-named type in Bravo
- **When** Ravi grants the same role twice, and Nadia reads the signers report and Dana's qualifications
- **Then** each grant warns and writes its own audit row (two rows); Bravo's qualification never satisfies Alpha's requirement; Nadia gets no Alpha row and a 404 for Dana's id; a role without a `sign` verb gives no warning

## Resolution (Run 15 R4)
Resolved in the Run 15 R4 commit on feature/20261129-wrenchwell-run15 (sha in dev_status R4 STOP IDLE); evidence: tests REC47_* in backend/tests/*/Run15 green. Disposition: resolved, not yet live-verified (runtime validation at Gate 4).
