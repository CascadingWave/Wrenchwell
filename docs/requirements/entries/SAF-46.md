---
id: SAF-46
title: "Temporary removal for testing or positioning (deferred: Could, release 1.1)"
module: "Pack A Safety (SAF, Module F1)"
priority: Could
pack_tag: "Pack-2"
phase: run12
slice: "F1"
round: "none"
status: Deferred
reason: "Not built in Run 12: the F1 plan ranks this row Could (Pack-2); Run 12 builds the 59 Must and Should rows only (Run 12 decision register DR-1, Architecture Addendum S29, change set 'Deferred'). It stays in release 1.1. The per-job lockout record (R5) records removal and re-application as entries; the five-step test sequence is not built."
source: "Business_Requirements/cmms-business-requirements-F1-safety-pack.md row SAF-46; Run 12 Addendum S29; run12-decision-register.md DR-1"
decisions: ["Run 12 Addendum S29", "Run 12 DR-1", "Run 12 F547"]
screens: []
components: []
---

# SAF-46 - Temporary removal for testing or positioning (deferred)

## Requirement

See the F1 source row SAF-46 (cmms-business-requirements-F1-safety-pack.md). Priority in the F1 plan: Could (Pack-2).

## Reason deferred

Not built in Run 12: the F1 plan ranks this row Could (Pack-2); Run 12 builds the 59 Must and Should rows only (DR-1, Addendum S29, change set). It stays in release 1.1. The per-job lockout record (R5) records removal and re-application as entries; the five-step test sequence is not built.

Nothing is stubbed for this row and no screen, table or pack content refers to it. The Run 12 foundation (pack manifest keys, pack record types with entries and links, lock on signing) is the place a later run adds it as data.

## Acceptance

None in Run 12 (deferred). Written by the Run 12 Developer (fork F547, Run 8 MOB-13 precedent, obligation O5).
