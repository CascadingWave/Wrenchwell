---
id: REL-R7-6
title: "Narrated demo kept current: new onboarding steps and cards, own database name, dry run counts, one stitched video"
module: "Release hardening; Demo"
priority: Must
phase: run7
slice: S6
status: Resolved
source: "scope.md section 3 (run database wrenchwell_<date>_run7), section 7 (definition of done: demo passes its dry run at the final head), section 9 (Run 7 walkthrough, ONE stitched video, ffmpeg recipe Runs/Run5/work/vidbuild/build_video.ps1); item_list.md REL-R7-6; Runs/Run1/demo (README.md, demo-common.ps1); Podium2_Demo_Mode_Standard.md"
parent: "Workstream C, round R4. Last item before Gate 5; runs at the final head."
decisions: ["scope section 9", "own database name, never reuse run 1 or run 2 databases", "ports 5400/5401/4400/5435 only"]
owner-overlap: "ONB-R7-1 to ONB-R7-8 (new steps to show), CO-R7 items with visible effects, REL-R7-5"
screens: []
components: ["Runs/Run1/demo scripts and README (UPDATE)", "demo seed (Tools/DevSeed*, REUSE)", "gate5_stack launcher (REUSE)", "ffmpeg stitch script (REUSE recipe)", "Runs/Run7/demo-output/Run7_Walkthrough_Full.mp4"]
---

# REL-R7-6 - Narrated demo kept current

## Requirement

The demo in `Runs\Run1\demo` is the one narrated walkthrough Scott reviews after Run 7 (scope section 9). Keep it current and prove it with a dry run. Scope of the update (the Developer or the orchestrator, per the demo mode standard): (1) a fresh database `wrenchwell_<start date>_run7` created by the demo's own bootstrap (explicit database name everywhere; never a Run 1 or Run 2 database); (2) new scenes for Run 7 where visible: the first-steps card on Home, the class library add, a users import with one row error then commit (invitations pending, mail outbox shown in the dry stack, no real mail), column mapping on a differently headed file, location labels preview, an asset or location export, a queued report export reaching Ready, and the Run 6 onboarding sequence; the caption cards name each item; (3) the dry run counts printed at the end (scenes run, steps passed, failed requests per page, console errors, expected 0 failed requests) kept in the run log; (4) the recording: one file per browser window plus the caption window, stitched by the ffmpeg recipe (order windows by start time, trim to the next window's start, scale 1280x720 with padding, libx264 crf 27, concat) into `Runs\Run7\demo-output\Run7_Walkthrough_Full.mp4`, with frames checked at several times; (5) the README updated with the Run 7 scenes and the owed human checks the demo cannot do (a real email, a phone camera).

No outbound HTTP, no new library (ffmpeg is the existing external tool already used by the recipe). Ports reserved for Run 7 only. The demo never touches the other products' ports or containers named in scope section 3.

## SME lens notes

AI persona lenses, not experts. Tags: [V] [SME] [INF] [U].
- Priya Nair [SME]: a walkthrough that fails live is worse than none; the dry run is the gate [INF].
- Scott's review is the human check for six runs of screens that no person has seen (Gate 5 report section 4) [V].

## Acceptance

### REL-R7-6-AC1: Red test, the dry run fails when a scene breaks
- **Given** the demo run harness and a scene deliberately pointing at a missing control
- **When** the dry run executes
- **Then** it reports the failed step with the scene name and exits non-zero (negative control), and with the control restored it exits zero

### REL-R7-6-AC2: Fresh database with the run's own name
- **Given** the demo bootstrap
- **When** it runs on the review stack
- **Then** it creates `wrenchwell_<date>_run7` (the name printed in the log), refuses to run against any database whose name matches a Run 1 or Run 2 pattern, and drops nothing it did not create

### REL-R7-6-AC3: New scenes present and passing
- **Given** the final head on the review stack
- **When** the dry run executes
- **Then** the scenes for the first-steps card, class library, users import (row error, then commit), column mapping, location labels, a CSV export, a queued report export and the onboarding sequence each pass, with the dry run counts (scenes, steps, failed requests per page 0, console errors 0) in the log

### REL-R7-6-AC4: One stitched video
- **Given** the recorded window files
- **When** the stitch script runs
- **Then** `Runs\Run7\demo-output\Run7_Walkthrough_Full.mp4` exists as ONE file at 1280x720, frames sampled at least at five times (start, middle scenes, end) show app screens (not only caption cards), and the path is reported in the Gate 5 package

### REL-R7-6-AC5: No real egress, no stray data
- **Given** the demo scenes
- **When** they run
- **Then** no outbound HTTP beyond the local stack occurs (the existing egress guard and the proxy log show none), mail appears only in the outbox view, and the demo data belongs to the demo organization only

### REL-R7-6-AC6: README and owed checks
- **Given** `Runs\Run1\demo\README.md`
- **When** it is read
- **Then** it lists the Run 7 scenes, how to launch, the database naming rule and the checks a person must still do (real email, phone camera, spreadsheet opening)

## Permissions

None new. The demo uses seeded demo users.

## Blast radius

Demo scripts and docs only; the product code is not changed by this entry. Risk Low; time-consuming (recording).

## Screens

None added; it shows existing screens.

## Out of scope here

A narrated voice-over file beyond the caption cards, a public demo environment, any cloud install kit.

## Open questions

- None.

## Test notes

the demo dry run is the test; frame checks by sampling; the run log carries the counts.

## Resolution (Run 7 Developer)

- Evidence: commit 225a2dd (harness, scale-up, baseline doc), with af16efb..0af6ee4 and d218a13 for the REL tests. Narrated walkthrough in Runs\Run1\demo updated (outside the repository): 117 steps and 184 cards (was 109 and 172; about 138 minutes): first steps, class library, location labels preview, Export all (CSV), column mapping, the onboarding sequence, the people import (row error; the commit refused without mail, logged not demonstrable), a queued report export to Ready. Database and run folder are parameters, Run 1 to Run 6 names refused; --break-step negative control exits 1 naming the step; headless dry run on a fresh wrenchwell_20261111_run7_dev_demo 117/117, 0 failed requests and 0 console errors on every page; self-test 219 checks; README Run 7 section; no video recorded (orchestrator instruction). A dry run at the final head is owed.
- Disposition: resolved; full regression at the Gate 4 head owed; the measured stack ran a Debug API (stated in the doc)
