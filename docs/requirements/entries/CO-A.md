---
id: CO-A
title: "Carry-over: PersonPreferences unique violation swallowed inside the request transaction"
module: "Platform (PLT) - Identity preferences"
priority: Should
phase: run3
slice: S2
status: Closed
resolution: "R7 (R7a red f66cc0f; R7 code commit); full suite 4111 passed (r7_full) with the one stale count fixed and re-run 47/47, frontend 776/776, E2E 168 (e2e_r7_full2 158 plus r7a/r7b/shell-ux1 re-run in full), 0 failed requests on 41 Run 3 pages, initial bundle 599.96 of 600 kB; on the Developer stack; resolved, not yet live-verified by the orchestrator"
source: "grounding_C lead (a) R1-3 / UX-L1; Architecture Addendum Run 3 D20; Run 2 decision register D13"
parent: "L-UX1-L1 (Run 2)"
decisions: ["D20", "D13"]
owner-overlap: "Identity owns person_preference; Run 3 saved views (WOM-37) and recents write through the same service"
screens: ["scr-wom-list"]
components: []
---

# CO-A - PersonPreferences unique violation swallowed inside the request transaction

## Requirement

In `backend/src/Wrenchwell.Modules.Identity/PersonPreferences.cs` (verified in the worktree this session), `SaveAsync` catches a unique violation (SQLSTATE 23505) from `SaveChangesAsync` at line 75-77 and detaches the row, and `StoreRecentsAsync` does the same at lines 145-147 (the helper `IsUniqueViolation` is at line 161). The request runs inside one transaction. In PostgreSQL a failed statement aborts the whole transaction (25P02 for later statements) unless the failing statement ran inside a savepoint, so the swallowed error can leave the request transaction unusable, and the later commit or audit write fails. Fix: wrap the insert in a savepoint (EF Core `CreateSavepointAsync` / `RollbackToSavepointAsync`) or use a single `INSERT ... ON CONFLICT DO NOTHING` followed by a read, so the request transaction survives. After the savepoint rollback, the loser keeps the existing outcomes: preferences answer the normal 412 path, recents are dropped silently. Local change in this one class. Fixed in Run 3 because saved list views (WOM-37) and new recents record types raise first-insert races.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Priya Nair [SME]: a swallowed database error must not leave a half-aborted transaction that fails a later audit write; audit and data stay together [INF].
- [V] The catch blocks exist at the cited lines in the worktree; the Run 2 fix (D13 / R2-04) mapped the race to 412 and a silent drop but did not add a savepoint.
- Keep the fix local to the defect (grounding_C lesson on fix rounds); do not touch shell code.
- Whether EF's savepoint API is usable under the Npgsql transaction the request opens is [U]; the Developer proves it with the race test.

## Acceptance

### CO-A-AC1: Racing first saves leave one row and a usable transaction

- **Given** two parallel first saves of the same preference key for one user
- **When** both complete
- **Then** exactly one row exists, the loser gets the existing 412 answer, and the winner and loser requests both finish without a transaction-aborted error

### CO-A-AC2: Request continues after the swallowed violation

- **Given** a request that saves a preference after another request has inserted the same key, followed in the same request by an audit write
- **When** the unique violation occurs
- **Then** the later statements in that request succeed (the audit event is stored), proving the transaction survived

### CO-A-AC3: Recents race is dropped silently and the next read prunes

- **Given** two parallel first writes of the recents list
- **When** both run
- **Then** one list is stored, the other is dropped without an error response and without an audit event, and the next read returns a consistent list

### CO-A-AC4: Tenant and user scope unchanged (negative)

- **Given** the same key for two users and for organization B
- **When** each saves
- **Then** rows are separate, no violation is raised across users or organizations, and the existing isolation tests pass

## Out of scope here

Recents written on read (L4), other carried leads.

## Open questions

- None.

## Test notes

integration: parallel save test with a barrier; a test that writes an audit event after the swallowed violation in the same request scope. Run before and after to show red then green.
