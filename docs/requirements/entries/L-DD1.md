---
id: L-DD1
title: "Verify chain now must never seal a business day that has not closed"
module: "Platform (PLT)"
priority: Must
phase: run2
slice: R2
status: Closed
closed: "2026-11-02, merged in e3c5722 (Run 2, PR 5)"
source: "Run 2 Round C finding DD-1 (Developer); Orchestrator ruling of 2026-11-02 (Round D): fix now as a small separate item"
parent: "PLT-22 (Audit trail, hash chain and daily seals), closed in Run 1"
decisions: ["L-DD1 ruling", "R2-20"]
owner-overlap: "PLT-22 owns the audit chain; the change is local to AuditChainService"
screens: []
components: []
listed-for-scott: "Audit-trail ruling: a verify run before the first business day closes now writes no seal and no verification row (see Closure)."
---

# L-DD1 - Verify chain now must never seal a business day that has not closed

## Defect

AuditChainService.VerifyAsync sealed "today" when an organization had no seal yet. When that happened before the business day closed, the nightly SealAsync later tried to seal the rest of that day under the same date and the unique key uq_audit_chain_seal_day refused it: POST /api/v1/audit/verify answered 409 and the daily seal job failed every night after. A stuck seal is an audit-trail defect (the domain amplification criteria: an audit trail left unsealed).

## Acceptance

### L-DD1-AC1: verify before the day closes, then the daily seal succeeds the same day and the next day

- **Given** a new organization with events only today (business date in its time zone, injected clock)
- **When** "Verify chain now" runs, then the daily seal the same day, then the daily seal the next day, then verify again
- **Then** verify answers 200 and no seal dated today exists; the same-day seal succeeds and seals nothing; the next-day seal seals yesterday once; the last verify records a row against that seal

### L-DD1-AC2: an installation stuck by an early seal recovers (negative)

- **Given** an organization that already has a seal for day D written while D was open, and more events later on D
- **When** the daily seal runs on D+1
- **Then** it succeeds (no 23505), writes no second row for D, leaves the existing seal row byte for byte unchanged (seals are immutable), seals the later days, and verify answers 200 intact

### L-DD1-AC3: verifying twice on the open day

- **Given** an organization on its first business day
- **When** verify runs twice
- **Then** both answer 200, no seal for today, no 409

## Closure (Run 2, Round D)

Resolved by the Developer at task complete (the Orchestrator closes after merge). Code: commit 9a16f19 on feature/20261101-wrenchwell-run2, local to backend/src/Wrenchwell.Modules.Audit/AuditServices.cs. Tests first by the QA Engineer, shown red (3 of 3, the AC2 run threw the reported 23505).

- Fix (fork R2-20): VerifyAsync seals the closed days through SealAsync and anchors on the latest seal. SealAsync takes "today" from the injected clock and skips every day that already has a seal, so it never touches or duplicates an existing seal.
- With no closed day yet, verify recomputes the chain and answers (intact or break, with the first bad position) WITHOUT writing a verification row: audit_chain_verification.seal_id is NOT NULL, so "record against the chain head" would need a schema change.
- **For Scott (audit-trail ruling):** a break found on an organization's first business day is answered to the person who pressed verify, and it is recorded by the failed nightly job (error log with organization id and sequence), not by a verification row; from the first closed day on, every verify writes its row as before. The existing PLT22_AC4 test was updated to this contract.
- Tests: Run2/AuditSealingTests LDD1_AC1, LDD1_AC2, LDD1_AC3 green; the existing Audit.* tests green (16 of 16).
