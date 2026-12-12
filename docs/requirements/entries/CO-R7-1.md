---
id: CO-R7-1
title: "Sandbox reset: concurrency loser must not rewrite the winner (SB-F1), F6, F159, F167, F7/F8, F3 ruling, real concurrency test (carry-over)"
module: "Platform (operator console, sandbox organizations); Audit (operator action log)"
priority: Must
phase: run7
slice: S6
status: Resolved
source: "Runs/Run6/Gate5_Report_Run6.md s1.0-1, s2, s3; Runs/Run6/work/dev_status.md 'Not fixed'; Runs/Run2/Overseer_Rulings_For_Scott.md (Run 6 ruling 9, 'Carry to Run 7'); K344; Runs/Run7/work/carryover_candidates.md A1 (SB-F1), A2 (F6, F7/F8, F159, F160/F118, F167, F3, two weak tests); code Wrenchwell.Modules.Platform/SandboxService.cs:90-184, :186; TenantRegistryService.cs:261, :362; Wrenchwell.Data/Generated/GeneratedModel.g.cs (row_version IsConcurrencyToken); Platform/PlatformCore.cs:73-90; tests Run6/G4CseTests.cs:1242-1380, Structural/Run6G4CseTests.cs:65-78"
parent: "Run 6 Gate 5 carry-overs SB-F1 and Lows; Run 7 round R1 (flakiness and tenant-scope-adjacent Mediums)."
decisions: ["Addendum D19 (revised by A8: reset is a replacement)", "K344", "Overseer Run 6 ruling 9", "RS (audit; reset gate F3)", "RS7 (operator creates sandboxes)"]
owner-overlap: "PLT-32 (sandbox organizations), PLT-46/PLT-47 (offboarding), operator action log"
screens: ["Operator console: Sandboxes list and Reset dialog"]
components: ["SandboxService.ResetAsync", "SandboxService (claim step, recovery step, ready-replacement retirement)", "TenantLifecycleKinds constant (new)", "TenantRegistryService (offboard_started literal)", "PlatformStore.SaveAsync", "SandboxErrors.Resetting"]
---

# CO-R7-1 - Sandbox reset hardening (SB-F1 and companions)

## Requirement

Re-read on main aa4bbb2 (2026-11-11). The defects are all still present; this is a regression of the Run 6 review fix (c06a325) found by the verifier and carried by Overseer ruling ("Carry to Run 7"; K344: before Run 7 touches the sandbox). Operator-only, synthetic data, but the operator audit and the sandbox registry are evidence, so the row of a sandbox that is mid-reset must never be rewritten by a different request.

### SB-F1 - a concurrency loser rewrites the winner's in-flight row (OPEN, Medium)

- `SandboxService.cs:118` sets `old.SandboxSeedState = Resetting` on the tracked row BEFORE the `try`; the first save of that change is inside the `try` (`:128` retry branch, `:144` first-time branch, through `PlatformStore.SaveAsync`, `PlatformCore.cs:73-90`, which writes `row_version = original + 1`). `Organization.RowVersion` is a concurrency token (`GeneratedModel.g.cs`), so a request that loaded the same row version as a winner gets `DbUpdateConcurrencyException` at that first save.
- `:163` is `catch (Exception)`; it has no `DbUpdateConcurrencyException` handler (grep over `Wrenchwell.Modules.Platform`: no match). The recovery at `:166-181` clears the tracker, reloads the row and writes `reset_failed` over the WINNER's in-flight state (`:167-168`), then `:181` saves. The winner then finds its row changed (its own next save fails) or, worse, a retry is enabled while the winner's replacement is being built: a duplicate replacement.
- Fix: split the method into a CLAIM step outside the guarded section and the guarded section. The claim is the one save that moves the old row to `resetting` (first-time and retry paths both). `DbUpdateConcurrencyException` at the claim is caught and answered as `CodedException(409, SandboxErrors.Resetting, ...)` (the same code and wording the precondition at `:101-104` already uses); nothing is written to the winner's row, no recovery runs, no operator log row is written by the loser (the `PlatformStore.Log` rows are added to the context and discarded with it). The guarded `try` begins only after the claim has been committed by THIS request.
- A concurrency exception at any LATER save in the guarded section is a genuine conflict with a third writer (for example the registry operator offboarding the same sandbox). Rule: the recovery still runs, but the recovery save itself is guarded (see F167) and re-reads the row version.

### F6 - an untouched sandbox shown as reset_failed (OPEN, Low; verify c06a325 F6)

- Because `old.SandboxSeedState = Resetting` is assigned at `:118` and saved inside the `try`, any failure of that very first save (database error, concurrency) is handled by the catch-all, which writes `reset_failed` to a sandbox that was never touched (Active and ready). With the claim step above, a failure of the claim save leaves the row exactly as it was: nothing is "reset_failed" unless a reset actually started. Closed by the SB-F1 split; the acceptance test pins it.

### F159 - a ready replacement is not retired if the final save fails (OPEN, Low; verify c06a325 F2)

- `:155` `CompleteAsync` returns with the replacement Active and `ready`. If `:157-160` (the old record's own final save) or the cancellation token then fails, the catch at `:163` marks the OLD record `reset_failed` and retires only a half-built replacement (`:171-173` tests `Provisioning` or `Seeding`). A ready, active replacement is left standing and a retry (`:98-100`) builds a second one: two live replacements.
- Fix (ruling RS, conservative, reversible): the recovery also retires a replacement that completed (`Status Active`, seed state `ready`) when the old record could not be finalised: `Status = Offboarded`, seed state `reset_failed`, operator log `tenant.offboarded` with `{ reason, sandbox_reset = true, replacement_failed = true, replaces = old.Id }` (the shape already written at `:177-178`). It is retired, not reused, because its first-administrator invitation has been issued and a retry must start from a clean pair. No tenant data is deleted. The old record stays `reset_failed`, retry stays possible.

### F167 - recovery can mask the original exception (OPEN, Low; verify c06a325 F5)

- `:167` (`SingleAsync` of the old row), `:172` (half lookup) and `:181` (`SaveAsync`) all run inside the `catch`; if any throws, the new exception replaces the original and the operator sees an unrelated error. Fix: wrap the recovery in its own `try/catch (Exception recoveryEx)`; on a recovery failure write nothing more, log the recovery exception type name only (never the exception object, the same rule as CSE-R6-20) and `throw;` so the ORIGINAL exception propagates. The recovery keeps `CancellationToken.None`.

### F7 / F8 - duplicated steps and the event literal (OPEN, Low)

- The retry branch (`:123-137`) and the first-time branch (`:138-149`) duplicate the offboard steps. The literal `"offboard_started"` appears as the private const at `SandboxService.cs:186` AND as bare literals at `TenantRegistryService.cs:261` and `:362`. Fix: one constant `TenantLifecycleKinds.OffboardStarted` (and `SandboxReset` already is `Run6ReportingValues.LifecycleSandboxReset`) in `Wrenchwell.Modules.Platform.Contracts`; both services use it. One private helper `OffboardOldAsync(old, reason, retry, ct)` holds the shared offboarding steps. No behaviour change; the existing G4 tests are the net.

### F3 - reset of a sandbox offboarded through the registry (RULING, conservative)

- Re-read `:98-100`: `retry` is true when the seed state is `reset_failed`, the status is `Offboarded` or `Offboarding`, and an `offboard_started` event exists. A sandbox that an operator offboarded through the registry (`TenantRegistryService.StartOffboardingAsync` `:261` writes `offboard_started`; `MarkOffboardedAsync` `:339-347` requires `CanMarkOffboarded`: export delivered and keep-or-purge decided) and that already carried `reset_failed` therefore qualifies as "a failed reset to be retried", and the reset finishes it WITHOUT the export and keep-or-purge gate. Ruling RS: `retry` additionally requires a `sandbox_reset` lifecycle event on the record (`Run6ReportingValues.LifecycleSandboxReset`, written at `:125` and `:142` only by this service). A record without it answers the normal 409 `sandbox_resetting`. Existing reset_failed originals carry the event (written in the same save as the status change), so retries of genuine failures keep working. Recorded in `rulings_A_part1.md` as CO-R7-1/F3. Consequence for existing tests: R4_03 plants a failed original with only an `offboard_started` event (`Run6/G4CseTests.cs:1048-1049`, `PlantOffboardStartedAsync`); the ruling makes that plant a registry-offboarded record, so the plant helper must also write `sandbox_reset` (a deliberate, named test amendment, not a loosened assertion).

### F160 / F118 audit wording (carried: needs a ruling, not built here)

- The retry still logs `organization.offboarding_started` through `tenant.RecordLifecycleAsync` for an already-offboarded org (`:132`, flagged `retry = true`); the retired half-built replacement has an operator-log entry but no tenant lifecycle event. Out of scope; recommended default for the human: leave as is. Listed in Open questions.

### Tests that replace the weak ones

- `RF1_F2` (`Structural/Run6G4CseTests.cs:65-78`) asserts by string match on the `catch` block. Replace it with a behavioural test (RF2_F2, `Integration/Run6/G4CseTests.cs:1374`, already exists as the sibling) plus the new concurrency tests below, then DELETE ONLY the string-matching structural test once the behavioural ones are green (a finding is closed by a red-first test; the check itself is replaced by a stronger one, never removed without one).
- Fault injection today (`G4CseTests.cs:1245-1288` `FaultySideEffects`) fails only before the call; add after-success faults (fail AFTER `inner.SeedSandboxAsync` returned, and fail the old record's final save) for F159.

**REUSE (confirmed paths):** `SandboxService`, `PlatformStore.SaveAsync` and `.Log`, `SandboxErrors.Resetting`, `TenantLifecycleEvent` rows, `OperatorActions.Offboarded`, the test seams `FaultySideEffects` and `FaultyResetAsync` (`Integration/Run6/G4CseTests.cs:1245-1313`), `R4Fix.SuperScalarAsync`. **NET-NEW:** the claim step, the recovery guard, the ready-replacement retirement, the `TenantLifecycleKinds` constant, the `sandbox_reset` retry condition, the concurrency tests (SavingChanges interceptor in the test project only). No migration (M075 stays free), no new permission, no new table.

**Blast radius.** Operator console reset only (`OperatorEndpoints.cs:143`); `TenantRegistryService` changes by a constant only. Tenant data and tenant audit chains are untouched. Risk Low-Medium (error path rewrite).

**Permissions.** No change: the route stays operator-only (`.Operator()`); a tenant user never reaches it.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Walter Fontaine [SME]: a registry record that two requests both changed is an evidence problem even for synthetic data; the loser must leave no mark [INF].
- Priya Nair [SME]: the F3 gate exists because an offboarding is the moment export and retention decisions are recorded; a shortcut around it needs an explicit event [INF].

## Acceptance

### CO-R7-1-AC1: SB-F1 red test, a loser with a stale row version leaves the winner untouched
- **Given** an active sandbox S (ready) and a loser request whose `PlatformDbContext` loaded S at row version v, and a winner that commits the claim (`resetting`, v+1) between the loser's load and its first save (a one-shot `SaveChangesInterceptor` in the test project runs a real committed `UPDATE platform.organization ... row_version = row_version + 1` on the loser's first save)
- **When** the loser's `ResetAsync` runs
- **Then** it answers 409 `sandbox_resetting`, the row of S reads exactly what the winner wrote (seed state `resetting`, status unchanged by the loser), no `reset_failed` is written, no operator log row of the loser exists, no replacement is created by the loser, and the test fails on main aa4bbb2 for the right reason (the row reads `reset_failed`)

### CO-R7-1-AC2: REAL concurrency test (not string matching, not injected before the call)
- **Given** one active sandbox and two operators' requests started together with a barrier (`Task.WhenAll`, each with its own DI scope and `PlatformDbContext`), repeated for 10 sandboxes
- **When** both reset it
- **Then** per sandbox exactly one request succeeds with a ready replacement (code `-r1`), the other answers 409 `sandbox_resetting`, the old record ends `offboarded` with seed state `ready` and `sandbox_last_reset_at` set, there is exactly one active ready replacement and never two, and no record is left `resetting` or `reset_failed`

### CO-R7-1-AC3: F6, a failed claim leaves an untouched sandbox as it was
- **Given** an active ready sandbox and the claim save forced to fail with a database error (interceptor throws on the first save)
- **When** reset is called
- **Then** the original error propagates (not masked), the sandbox row is unchanged (`active`, `ready`, same row version), no `tenant.offboarding_started` log row and no lifecycle event exist

### CO-R7-1-AC4: F159, a ready replacement is retired when the final save fails
- **Given** a reset where `CompleteAsync` succeeded (replacement active and ready) and the old record's final save is then forced to fail (and, second case, the token is cancelled after `SeedSandboxAsync` returned: an after-success fault)
- **When** the reset ends
- **Then** the old record is `offboarded` with `reset_failed`, the replacement is `offboarded` with `reset_failed` and a `tenant.offboarded` operator row with `replacement_failed = true` and `replaces = old id`, no active ready replacement remains, and a later reset with the real side effects succeeds with exactly one new ready replacement

### CO-R7-1-AC5: F167, the original exception survives a failing recovery
- **Given** a fault in `RecordLifecycleAsync` and a second fault injected into the recovery save
- **When** reset runs
- **Then** the exception the caller sees is the original (`InvalidOperationException` "QA fault injected at RecordLifecycleAsync"), never the recovery's

### CO-R7-1-AC6: F3 ruling, a registry-offboarded sandbox is not finished by reset
- **Given** a sandbox with seed state `reset_failed` that was offboarded through the registry (events `offboard_started` but no `sandbox_reset`), and a normal failed-reset original (events `offboard_started` and `sandbox_reset`)
- **When** reset is called on each
- **Then** the first answers 409 `sandbox_resetting` and builds nothing; the second still retries and completes (sibling path, existing RF2_C and G4 R4_03 behaviour)

### CO-R7-1-AC7: F7/F8, one constant and one helper, behaviour unchanged
- **Given** the whole G4 sandbox test group (R4_03, RF2_A, RF2_B, RF2_C, RF2_F2)
- **When** run after the refactor
- **Then** all pass unchanged, and a structural check finds `"offboard_started"` as a string literal in no source file except the one constant declaration

## Out of scope here

F160/F118 audit wording and a tenant lifecycle event for a retired half replacement; R4-3 Low part (a distinct `replaced` seed state needs a CHECK widening migration and a UI label); a sandbox count limit; the registry offboarding flow itself.

## Open questions

- F160/F118 for Scott: should a retry write `organization.offboarding_started` again for an already-offboarded sandbox (kept as is, flagged retry=true), and should a retired half-built replacement get a tenant lifecycle event (not built)?
- F159 retire-versus-reuse is an orchestrator default (retire; reversible); confirm.
- Spec-accuracy notes: the candidate list gives the catch-all at ~:163-182 and the first save at ~:120; on main the catch is `:163-183`, the claim-equivalent first saves are `:128` and `:144` (the state assignment is `:118`). Finding numbers F4/F5/F6/F7/F8 are verify_c06a325 numbers; F159, F160, F118 and F167 exist only in the Gate 5 report and were mapped by description (F159 = c06a325 F2, F167 = c06a325 F5). The candidate list's A1 row quotes "Operator-only, synthetic data"; that holds.

## Test notes

integration (T-I): Run7 `SandboxResetConcurrencyTests` (AC1 to AC5) beside Run6 `G4CseTests` FaultySideEffects (extend with an after-success gate and a final-save fault); F3 test (AC6) plants the registry-offboarded record by SQL like `PlantOffboardStartedAsync`; amend that helper to also plant `sandbox_reset` for the genuine-original cases. structural (T-S): AC7 literal check; replace RF1_F2 by the behavioural tests. Each of AC1, AC3, AC4, AC5, AC6 is red on main before the fix. Run the whole Run6 sandbox group and `OperatorBoundaryTests` as the regression net.

## Resolution (Run 7 Developer)

- Evidence: commit f41d5fa. Run7 SandboxResetConcurrencyTests AC1-AC6 red first then green, looped 5x (50 race rounds); Structural Run7RoundR1Tests AC7; RF1_F2 replaced (K355).
- Disposition: resolved, verified by the targeted integration suites (not yet live-verified on a running stack; the Gate 4 full regression is owed)
