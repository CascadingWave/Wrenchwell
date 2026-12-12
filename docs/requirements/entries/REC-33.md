---
id: REC-33
title: "Transaction safeguards and immediate report"
module: "Pack D Regulated electronic records (REC)"
priority: Must
phase: run15
slice: "F3"
round: "R3"
status: Resolved
source: "F3 file row REC-33; grounding G2 (REC-33); Addendum PD1, PD10, PD12; Run 9 PEN-23"
tag: PARTIAL
decisions: ["PD1", "PD10", "PD12", "D8", "RC1 (emergency flags not flipped)"]
owner-overlap: "REC-20 (R2, controlled unlock), REC-32 (signing_unlock request), REC-35 (flagged events), REC-57 (R4 failed signings report)"
screens: ["admin/signing-locks", "account/signing-status", "sign dialog (refusal text)"]
components: ["rule key signature.failure_disable_count (workorders.signature)", "signing_lock (M281)", "SigningLockGuard.EnsureNotLockedAsync", "SignatureService.VerifyOrRecordFailureAsync", "notification type signature.disabled (emergency)", "records.signature.refused and workorders.signature.refused rows for throttled and disabled attempts"]
---

# REC-33 - Transaction safeguards and immediate report

## Requirement

**Transaction safeguards and immediate report.** Failed attempts at the signing prompt are counted apart from sign-in failures. At an administrator-set count, signing is disabled for that user until a controlled reset (REC-20). Every failed attempt is logged with user, record, device and time. The alert goes to the security contact role and, if set, to management, through in-app and email notice at the time of the event, not batched in a digest. No SMS (D8). Acceptance (F3): with the threshold at N, the Nth failed attempt disables signing and sends the alert to the named roles within the notification service's delivery path; the alert text names user, record and time. Priority: Must (Pack-1). Source: 21 CFR 11.300(d); PLT-13; PLT-27; D8. Open question: Q14.

## Grounding

Tag: PARTIAL. Source: G2 REC-33, re-verified on main 6bc2978c.

- Counting, logging and the 30 s throttle are built: failures are audit rows `workorders.signature.attempt_failed` and `records.signature.attempt_failed`, written under a per-user advisory lock (`Modules.Work/SignatureService.cs:446-461`); at 3 failures in 10 minutes the person waits 30 s (`:121,225,277`); at 5 one notice goes to administrators plus the security contact (`:482-490`; seed `system-seed.json:648-650`).
- Gaps: no disable-until-reset; the three security notice types are `emergency: false` (`system-seed.json:67,110,112`) so quiet hours apply (`Notifications/Notifier.cs:97-103`); the text names user, count and since, not record or time (`:809`); a throttled attempt writes no audit row (`Retention/RecordSigning.cs:254,1185` exclude `Throttled` and `CredentialInvalid`; the wait path throws before any row, `SignatureService.cs:225-229`).
- The security contact role exists (`Notifications/Policies.cs:161`, `Identity/IdentityR3.cs:94-115`); no "management" role exists.

## Design

- New rule `signature.failure_disable_count` (0 = off, default; behaviour unchanged when unset). At the Nth failure inside the window and after the person's last cleared lock, one `app.signing_lock` row is inserted (partial unique index, one open lock per person) and the emergency notice `signature.disabled` (new type, in-app and email, not digest, no SMS) goes to administrators and the security contact in the same transaction, naming the person, count, record (work order number or record type and title) and the time of the Nth attempt from the DB clock.
- While a lock is open every signature ceremony of that person is refused 403 `signature_disabled_pending_reset` at any level; refusals are not failures. Only an applied `signing_unlock` request (REC-32 workflow) clears it; break-glass does not (structural scan).
- Throttled, disabled and credential-reset-pending attempts each write one refusal row (ids, codes, actor kind only). A refusal whose row cannot be written is a 500, never a clean 403.
- The three existing notice types are not flipped to emergency; sign-in failure counters are untouched.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Records lens (Walter Fontaine persona): the report must be immediate and name the record; log every attempt [SME]. Field lens (Rosalie Thibodeaux persona): a typo with wet gloves is not an attack, so the threshold is the customer's and unset by default; she asks for a self-service unlock, which the source (controlled reset) does not allow [SME]. Platform lens (Priya Nair persona): count and alert at a threshold, log all [SME].

## Acceptance

### REC-33-AC1: the Nth failed attempt disables signing and alerts at once
- **Given** Alpha (synthetic) with the pack on, `signature.failure_disable_count` 5, Rosalie Vance holding a signing permission, Priya Raman as administrator with quiet hours set and a daily-digest preference, Hana Ito as security contact
- **When** Rosalie enters a wrong authenticator code five times within 10 minutes on record "Cooler 2 sanitation check" at 06:58 UTC
- **Then** the fifth failure inserts one `signing_lock`, `identity.signinglock.set` is audited, Priya and Hana each get an in-app and email `signature.disabled` notice immediately (quiet hours and digest do not apply) whose text names Rosalie, 5, "Cooler 2 sanitation check" and the time, and a sixth attempt with the right code is refused 403 `signature_disabled_pending_reset` with an audited refusal row

### REC-33-AC2: below the count nothing changes (negative control)
- **Given** the same setting
- **When** Rosalie fails four times, then signs correctly
- **Then** no lock and no `signature.disabled` notice exist, the signature is stored, and her sign-in lockout counter is untouched; with the setting unset (0) twenty failures create no lock

### REC-33-AC3: the lock survives restart and break-glass, and a request clears it
- **Given** Rosalie's open lock, the API restarted, and a new session for her
- **When** she tries to sign, the operator runs `break-glass-unlock` for her, and then Walter Boyd and Priya apply a `signing_unlock` request
- **Then** signing is refused until the request is applied, break-glass leaves the lock open, the request clears it (`cleared_by_request_id` set, `identity.signinglock.cleared` audited), and her next four wrong codes do not re-lock her (failures before the clear are not counted)

### REC-33-AC4: tenant isolation of counts and locks
- **Given** Rosalie's failures in Alpha and Nadia Cole, administrator of organization Bravo, with a user of her own
- **When** Bravo's user fails five times, and Nadia reads Alpha's lock id
- **Then** Alpha's count is unaffected and Bravo's lock concerns Bravo's user only, Nadia gets 404 for Alpha's lock id, and the audit scan under each organization's context returns only that organization's rows

### REC-33-AC5: concurrent failures lock once and the throttled path is audited
- **Given** threshold 5 and 20 wrong passwords sent in parallel over two sessions of Rosalie
- **When** all complete
- **Then** exactly one open lock and one `signature.disabled` notice per recipient exist, the attempts refused for waiting (`signature_throttled`, 429) and for the lock each wrote a refusal row, and a forced audit-write failure on a refusal returns 500 and signs nothing

## Resolution (Run 15 R3)
Resolved in the Run 15 R3 commit on feature/20261129-wrenchwell-run15 (sha in dev_status R3 STOP IDLE); evidence: tests REC33_* in backend/tests/*/Run15 green. Disposition: resolved, not yet live-verified (runtime validation at Gate 4).
