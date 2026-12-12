---
id: REC-25
title: "Identity verification recorded before a signing permission is granted"
module: "Pack D Regulated electronic records (REC)"
priority: Must
phase: run15
slice: "F3"
round: "R2"
status: Resolved
source: "F3 file row REC-25 (S11 11.100(b)); FDA-02 map; grounding G2 (REC-25); Addendum PD1, PD13"
tag: PARTIAL
decisions: ["PD1", "PD10", "PD13", "RS (identity)"]
owner-overlap: "REC-35 (R3 access review shows the date), REC-20 (reset), REC-27 (permission per meaning), REC-52 (R4 external signers)"
screens: ["users/:id (identity attestation)", "role assignment dialog", "pack settings (signers without attestation)"]
components: ["IdentityAttestationService", "UserService.AssignAsync", "TeamService.AssignRoleAsync", "RoleService (permission edit)", "RecordSignatureService.SignLockedAsync", "UserDetail"]
---

# REC-25 - Identity verification before signing rights

## Requirement

**Identity verification before signing rights.** A user cannot be given a Part 11 style signing permission until an administrator records an attestation: how the person's identity was verified (method list set by the customer), who verified and when. The attestation is audited and shown on the user record. Removing or changing it removes the permission until redone. Acceptance: granting the permission without an attestation is refused; the attestation date, verifier and method appear in the user export. Priority: Must (Pack-1). Source: 11.100(b). The method list is the customer's and ids are never reused (PD13).

## Grounding

Tag: PARTIAL.

- Attestation service: person only, never self (database CHECK), revoke once with reason, audited `identity.attestation.recorded|revoked` (`Modules.Identity/IdentityR3.cs:17-88`); method list "Identity verification method" is customer set (`Modules.Config/Seed/baseline-config.json:167`, per grounding, not re-read).
- Enforced only per slot with `require_identity_attestation` (`Modules.Retention/RecordSigning.cs:363-365`, `signature_identity_unverified`).
- Gap: `UserService.AssignAsync` (`Modules.Identity/UserAndRoleServices.cs:292-336`) has no attestation check; `UserDetail` carries no attestation (`Identity.Contracts/IdentityContracts.cs:59-62`).
- The baseline Operator and Driver role holds `work_orders.sign` (`Modules.Tenancy/TenantProvisioning.cs:64`), so the guard is scoped to `pack_records.sign` (RC2).

## Design

- With the `regulated_records` pack switched on for the organization: `UserService.AssignAsync`, `TeamService.AssignRoleAsync` and a role edit that adds `pack_records.sign` refuse 422 `identity_attestation_required` when the person (every current holder, for a role edit) has no unrevoked attestation; audited `identity.roleassignment.refused` in a required own unit; pack off = no new refusal (PD1).
- Signing: at Part 11, with the pack on at the record's site, `SignLockedAsync` also refuses `signature_identity_unverified` for a signer with no unrevoked attestation whether or not the slot sets the flag; this catches people granted before the pack was switched on. The pack settings screen lists "signers without an attestation".
- `UserDetail` gains `identityAttestation { methodCode, methodLabel, verifiedOn, verifiedByName, status }` (the latest row); the user export carries the same four values (a user export route is not verified, O6 of the spec; the tenant export already includes the table).
- A person cannot attest themselves, so an organization with ONE administrator needs a second user with `users.administer` before anyone can give a Part 11 signature (ruling for Scott). Content: every `regulated_records` Part 11 slot sets `require_identity_attestation: true`.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Records lens (Walter Fontaine persona): the attestation date is the first thing an inspector asks for after the name [SME]. Platform lens (Priya Nair persona): the grant-time block is the control; the check at signing is the backstop for people who were granted earlier [SME].

## Acceptance

### REC-25-AC1: granting a signing role without an attestation is refused
- **Given** Alpha with the pack on, role "E-record approver" holding `pack_records.sign`, Marcus Lee with no attestation, administrator Imani Okafor
- **When** Imani assigns the role to Marcus, directly and again through a team role
- **Then** both are 422 `identity_attestation_required`, no role assignment exists, and one `identity.roleassignment.refused` row each exists in its own unit

### REC-25-AC2: with an attestation the grant works and the user record shows it
- **Given** Lee Park (administrator) records an attestation for Marcus (method "government photo id", verified 2027-03-01)
- **When** Imani assigns the role, and the user detail and export are read
- **Then** the assignment succeeds, the detail and the export show method, date and verifier name, and `identity.attestation.recorded` and `role_assignment.granted` rows exist

### REC-25-AC3: revoking the attestation stops the next signing (negative)
- **Given** Marcus holds the role and a Part 11 slot whose rule sets the flag, and a second slot of a type that does not
- **When** Lee revokes the attestation, and Marcus then posts a signing to each slot
- **Then** both are refused `signature_identity_unverified` (the pack-on backstop covers the unflagged slot), nothing stored, and a refusal row each; a self-attestation attempt by Marcus is refused 422 (database CHECK)

### REC-25-AC4: a pack-on switch with existing holders, and a concurrent revoke
- **Given** an existing signer granted before the pack was switched on, and a revoke and a grant of the same person submitted at the same instant
- **When** the existing signer posts a signing, and both requests run
- **Then** the existing signer is refused until attested and is listed on the pack settings screen; the grant never commits after the revoke committed (the later request sees the revoke), and a double revoke gives one 409

### REC-25-AC5: tenant isolation with a control
- **Given** Alpha's attestation of Marcus and Nadia Cole, administrator of organization Bravo
- **When** Nadia reads, records, revokes or lists attestations using Alpha user and attestation ids, and assigns an Alpha role id
- **Then** every call answers 404 with the same body and nothing changes; control: Alpha's administrators read and record, 200

## Resolution (Run 15 R2)
Resolved in the Run 15 R2 commit on feature/20261129-wrenchwell-run15 (sha in dev_status R2 STOP IDLE); evidence: tests REC25_* in backend/tests/*/Run15 green. Disposition: resolved, not yet live-verified (runtime validation at Gate 4).
