---
id: REC-24
title: "Unique, never-reused user identity"
module: "Pack D Regulated electronic records (REC)"
priority: Must
phase: run15
slice: "F3"
round: "R2"
status: Resolved
source: "F3 file row REC-24 (S11 11.100(a), 11.300(a)); PLT-15; grounding G2 (REC-24)"
tag: REUSE
decisions: ["PLT-15 AC5", "RS (identity)"]
owner-overlap: "REC-40 (R3 find by signer name and id), REC-25 (attestation), REC-36 (R3 inspection copy names signers)"
screens: ["users", "users/:id"]
components: ["UserService.InviteAsync", "UserService.DeactivateAsync", "UserService.ReactivateAsync", "uq_app_user_email_live", "tg_immutable_keys on app.app_user"]
---

# REC-24 - Unique, never-reused identity

## Requirement

**Unique, never-reused identity.** A user id is permanent and unique across the tenant. A deactivated user keeps the id and name, which still resolve in history and on signatures. An id is never reissued or reassigned; reusing an email for a new person never re-points history. No two users can hold the same id, so no two people can hold the same id and secret combination. Acceptance: creating a user with an email that belongs to a deactivated user creates a new id and leaves the old history on the old person; an attempt to rename a user into another's id is refused. Priority: Must (Pack-1). Source: 11.100(a), 11.300(a); PLT-15.

## Grounding

Tag: REUSE (tests only).

- User ids are uuid v7; deactivate never deletes (`Modules.Identity/UserAndRoleServices.cs:199-227`); reactivation keeps the permanent id and needs a reason (`:229-240`, PLT-15 AC5, per grounding, not re-read).
- The invite refuses an email of a live user only; a deactivated user's email may be reused, creating a new row and a new id (`UserAndRoleServices.cs:130`). Unique index `uq_app_user_email_live` on live users (M004:538, per grounding, not re-read); employee number unique across all statuses (M004:539, per grounding).
- Immutable keys trigger on `app.app_user` (M004:714, per grounding, not re-read). There is no user-chosen login id; the key is the email plus the employee number.
- Signatures store the signer id and the printed-name snapshot (`Modules.Retention/RecordSigning.cs:415-416`).

## Design

Tests only; no production change. Reactivating A while B holds A's email is refused. The pack settings screen shows no id editing.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Records lens (Walter Fontaine persona): a deactivated Monday leaver's May signature must still show his name and id on Friday's inspection [SME]. Platform lens (Priya Nair persona): reuse of an email must never inherit rights, history or attestations of the old person [SME].

## Acceptance

### REC-24-AC1: a reused email gets a new id and the old history stays
- **Given** Alpha, Lee Park deactivated with a signature on record R-500, and a new hire invited with Lee Park's old email
- **When** the invitation is accepted
- **Then** the new person has a new id, R-500 still shows Lee Park's id and printed name, the new person holds no signatures, no roles and no attestation of Lee Park, and the signature still verifies and exports

### REC-24-AC2: reactivation and rename are refused (negative)
- **Given** Lee Park deactivated and a new person holding the same email, and an administrator editing a user
- **When** an administrator reactivates the old Lee Park, and tries to change a user's `id` or to rename a user into another live user's email
- **Then** the reactivation is refused (email held by a live user), an `id` change is refused by the immutable-key trigger (WW003), and the email rename is refused by the unique index (422); nothing changes

### REC-24-AC3: concurrency on the same email
- **Given** two administrators inviting the same new email at the same instant, and a replay of one invitation with its operation id
- **When** both calls run
- **Then** exactly one user row exists for the live email (the second gets a field error or the same result), and no second id is created

### REC-24-AC4: tenant isolation with a control
- **Given** the same email in organization Alpha and organization Bravo
- **When** each organization invites it, and Bravo's administrator asks for Alpha's user id
- **Then** the two are independent users with different ids, Alpha's id answers 404 for Bravo, and a signature in Alpha never names the Bravo user; control: Alpha reads its own user, 200

## Resolution (Run 15 R2)
Resolved in the Run 15 R2 commit on feature/20261129-wrenchwell-run15 (sha in dev_status R2 STOP IDLE); evidence: tests REC24_* in backend/tests/*/Run15 green. Disposition: resolved, not yet live-verified (runtime validation at Gate 4).
