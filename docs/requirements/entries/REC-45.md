---
id: REC-45
title: "Release change records"
module: "Pack D Regulated electronic records (REC)"
priority: Should
phase: run15
slice: "F3"
round: "R3"
status: Resolved
source: "F3 file row REC-45; grounding G3 (REC-45); Addendum PD18; R6 of G3"
tag: PARTIAL
decisions: ["PD18", "R6 of G3", "RC17 (bump at the first R3 commit)"]
owner-overlap: "REC-43 (the gate reads the change list), REC-44 (a new version triggers the upgrade check), all Run 15 rounds (append their ids)"
screens: ["about (releases)"]
components: ["backend/Directory.Build.props Version", "backend/src/Wrenchwell.Api/release-record.json (change_list items with risk)", "ReleaseRecordService.RecordCurrentAsync (existing)", "structural pins Run9RoundR7Tests and a new risk pin"]
---

# REC-45 - Release change records

## Requirement

**Release change records.** Each release has a version, date and change list with the requirement IDs touched and a risk note. In installed mode the product keeps an upgrade log (who, when, from and to version) as a retained record. Acceptance (F3): the About screen lists the upgrade log; each entry links to its change list. Priority: Should (Pack-1). Source: 21 CFR 11.10(k)(2); PLT-05.

## Grounding

Tag: PARTIAL. Source: G3 REC-45, re-verified on main 6bc2978c.

- The release record is built: `app.release_record` stores version, date, build, change list, migration list, previous version, upgrade outcome and source; `RecordCurrentAsync` inserts once per (org, version) (`Modules.Operations/ReleaseAndClockHealth.cs:94-115`); the version is `0.1.0` in `backend/Directory.Build.props:10` and `Api/release-record.json`, frozen across Runs 9 to 14, so a rebuild creates no new record and the upgrade self-check never fires. Change items hold `id` and `summary` only; no `risk` field exists. A test pins version equals the assembly informational version and migration list equals the `[Migration]` ids (`tests/Wrenchwell.Tests.Structural/Run9RoundR7Tests.cs:456-470`).

## Design

- Bump `Version` and `release-record.json` to `0.2.0`, build `run15`, once at the first R3 commit touching the release record; every Run 15 round appends its ids to the same file.
- Each change item is `{ id, summary, risk }`; `risk` is text up to 300 characters starting `low`, `medium` or `high`. The 0.2.0 list starts fresh with Run 15 ids (earlier versions keep their stored rows).
- New structural pin: the current version's change list is non-empty and every item has `id`, `summary`, `risk`. The two existing pins stay. No About change.
- Process rule in the release runbook: a release cut lists every requirement id touched with a risk note.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Platform lens (Priya Nair persona): a frozen version hides every upgrade from the upgrade log, so the version must move with the release [SME]. Records lens (Walter Fontaine persona): the risk note is the author's judgement and is recorded, not computed [SME]. The 0.2.0 number is a Ruling for Owner.

## Acceptance

### REC-45-AC1: a version bump creates a second release record and fires the upgrade check
- **Given** Alpha (synthetic) with a stored release 0.1.0 and a build now at 0.2.0
- **When** the Worker cycle runs
- **Then** a second `release_record` exists with `previous_version` 0.1.0 and source `upgrade`, the upgrade-trigger self-check runs once, and the About list shows both versions with their change lists; negative control: the same version again creates nothing

### REC-45-AC2: every change item carries a risk note
- **Given** the embedded `release-record.json` of the build
- **When** the structural pin runs, and again with a planted item lacking `risk`
- **Then** the real file passes, the planted item is reported by id, and the version equals the informational version and the migration list equals the `[Migration]` ids

## Resolution (Run 15 R3)
Resolved in the Run 15 R3 commit on feature/20261129-wrenchwell-run15 (sha in dev_status R3 STOP IDLE); evidence: tests REC45_* in backend/tests/*/Run15 green. Disposition: resolved, not yet live-verified (runtime validation at Gate 4).
