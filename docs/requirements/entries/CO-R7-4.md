---
id: CO-R7-4
title: "Flaky QrLinkTests.WOM39_AC1_AC2: assert opacity structurally, prove deterministic (carry-over, test defect)"
module: "Work orders (QR deep link); test suite"
priority: Should
phase: run7
slice: S6
status: Resolved
source: "Run 3 (known), Run 4 Gate 5 s2.2 (about 17 percent of runs), Run 5 s6, Run 6 s3 and s6; Runs/Run7/work/carryover_candidates.md A4; code Work.Contracts/ListContracts.cs:188 (NewQrCode), Work/WorkOrderService.cs:737; test backend/tests/Wrenchwell.Tests.Integration/Run3/QrLinkTests.cs:17-32"
parent: "Run 3 test WOM39_AC1_AC2, a known flake carried through Runs 4, 5 and 6. Round R1 (flakiness)."
decisions: ["Run 3 R7a WOM-39 (opaque code, F127)", "Assumption H11 (R7aQa)"]
owner-overlap: "WOM-39 (QR deep link), R7aQa test helpers"
screens: []
components: ["QrLinkTests.WOM39_AC1_AC2", "WorkOrderLinks.NewQrCode (not changed)", "WorkOrderLinks.IsQrCode"]
---

# CO-R7-4 - Flaky QrLinkTests.WOM39_AC1_AC2

## Requirement

Re-read on main aa4bbb2 (2026-11-11). Still present. This is a TEST defect, not a product defect.

### Defect (OPEN)

- `WorkOrderLinks.NewQrCode()` (`Wrenchwell.Modules.Work.Contracts/ListContracts.cs:188`) is `Convert.ToBase64String(RandomNumberGenerator.GetBytes(9))` with `+` and `/` replaced: 12 random base64url characters, by design opaque and unrelated to the order.
- `QrLinkTests.cs:26` asserts `Assert.DoesNotContain(new string(number.Where(char.IsDigit).ToArray()).TrimStart('0'), code, StringComparison.Ordinal)`. The order number is like `WO-000001` (`WorkOrders.cs:51`), so the stripped digit string can be as short as one digit (for example "7" for `WO-000007`, or "1"); a random 12-character code over 64 symbols contains any given digit with probability about 1 - (63/64)^12, i.e. 17 percent, which matches the observed 17 percent failure rate. `:25` (`DoesNotContain(number, code)`) and `:27` (the organization code, a slug of 3+ characters with hyphens) are astronomically unlikely to collide and are not the flake.
- Product behaviour is correct: the code is random and never derived from the number.

### Fix

- Remove the single-digit assertion at `:26`. Replace it by a STRUCTURAL opacity check that cannot flake: (1) shape `^[A-Za-z0-9_-]{12}$` (kept, `:23`); (2) a second order created in the same organization gets a DIFFERENT code and no code is a function of its order number: create three orders with consecutive numbers and assert the three codes are pairwise distinct and share no common 6-character prefix across all three (collision probability about 2^-36); (3) keep the full-number and organization-code assertions (`:25`, `:27`), which are effectively deterministic. Optionally pin the generator itself in a unit test: `NewQrCode()` called 1000 times yields 12-character base64url strings, 1000 distinct values, and the digits of no input are used (the generator takes no input).
- Do not weaken the product: `NewQrCode` stays unchanged.
- Prove deterministic by a looped run: run the test 200 times in one process (a `[Theory]` over `Enumerable.Range(0, 200)` temporary, or a shell loop of `dotnet test --filter`), zero failures; record the count in the change note. Then run the whole `QrLinkTests` class once.

**REUSE (confirmed paths):** `QrLinkTests` (`Run3/QrLinkTests.cs`), `R7aQa`/`WoQa` helpers (`SetupAsync`, `OrderInAsync`, `NewWo`), `WorkOrderLinks.IsQrCode`. **NET-NEW:** the replacement assertions; an optional unit test of `NewQrCode`. No product change, no migration, no permission.

**Blast radius.** One test method. Risk Low.

**Permissions.** None.

## Acceptance

### CO-R7-4-AC1: the old assertion is shown to be the flake (RED-FIRST)
- **Given** the unchanged assertion at `QrLinkTests.cs:26` and an order whose number has a short digit string
- **When** the code generator is exercised until a code contains that digit (a unit-level loop of `NewQrCode()` against the string "1", 200 draws)
- **Then** the old assertion fails on at least one draw (probability about 1 - 0.83^200 of at least one failure), demonstrating the defect before the fix

### CO-R7-4-AC2: the replaced test is deterministic
- **Given** the fixed `WOM39_AC1_AC2`
- **When** run 200 times in a loop
- **Then** 200 of 200 pass, and each run still proves the code resolves to that order (`by-code` returns it, status `approved`)

### CO-R7-4-AC3: opacity is still asserted, structurally
- **Given** three orders created back to back in one organization
- **When** their codes are compared
- **Then** codes are pairwise distinct, match the 12-character base64url shape, do not contain the full order number or the organization code, and share no common long prefix; a deliberately broken generator (number embedded in the code) makes the test fail (mutation check, not committed)

### CO-R7-4-AC4: sibling tests untouched
- **Given** `WOM39_AC3` (same-404 for other org, out-of-site, unknown, malformed) and the other QR tests
- **When** the class runs
- **Then** all pass with no edits

## Out of scope here

Changing the code generator, its length or alphabet; the E2E QR flows.

## Open questions

- Spec-accuracy notes: the candidate list cites `QrLinkTests.cs:17-32`; the offending assertion is `:26` (digit-string `DoesNotContain`), the shape check `:23`, number `:25`, org code `:27`. The candidate says "e.g. '1'"; the number format is not asserted in the test, so the digit string length depends on the sequence value; the 17 percent figure matches a one-digit string.

## Test notes

integration (T-I): `Run3/QrLinkTests` (edit); optional unit (T-U) `WorkOrderLinks.NewQrCode` shape and distinctness. Looped proof recorded in the change note, then the full class.

## Resolution (Run 7 Developer)

- Evidence: commit f41d5fa. Run7 QrCodeOpacityTests (1000-code checker, 200-iteration loop) and Run3 QrLinkTests amended (old assertion shown failing over generated codes).
- Disposition: resolved, verified by the targeted integration suites (not yet live-verified on a running stack; the Gate 4 full regression is owed)
