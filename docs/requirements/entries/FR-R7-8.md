---
id: FR-R7-8
title: "Bound the anonymous intake upload before the token check"
module: "Requests public intake API"
priority: Must
phase: run7
slice: S7
status: Resolved
source: "Instruction relayed by the overseer after the PR 15 review at d66f072 (fix round 3); CSE-R7-G4-09"
parent: "Run 7 fix round 3."
decisions: ["conservative option; forks listed in dev_status Fix round 3"]
owner-overlap: ""
screens: []
components: []
---

# FR-R7-8 - Bound the anonymous intake upload before the token check

## Requirement

The anonymous photo upload route refuses a body larger than the platform default intake.max_photo_mb plus 1 MB with 413 before the link or form token is read (Content-Length checked first; a body without a length is cut at the same bound while the form is read); nothing is buffered or stored. An organization's own smaller value still applies after the token. A normal photo still uploads.

## Acceptance

### FR-R7-8-AC1: Oversized body refused first
- **Given** an upload body above the bound
- **When** it is posted with an unknown link, a bad form token or a valid one
- **Then** 413 and nothing stored
- Red-first test: FixR4Tests.FR_R7_8_GivenBodyAboveMaxPhotoPlusOverhead_WhenUploaded_Then413BeforeTokenCheckAndNothingStored

### FR-R7-8-AC2: A normal photo works (sibling)
- **Given** a small photo with a valid form token
- **When** it is uploaded
- **Then** 201
- Red-first test: FixR4Tests.FR_R7_8_GivenSmallPhotoWithValidFormToken_WhenUploaded_Then201

## Test notes

Red first by a QA Engineer subagent (qa24 or qa25), then the targeted suites; the full regression at the end of fix round 3.

## Resolution (Run 7 Developer)

- Evidence: commit a783ab9..53e092f. Anonymous upload bounded by the link's organization photo size (rounded up, default when missing, at most 50 MB) plus 1 MB before the body is read; 413 states the limit; malformed 400: a783ab9, 48f63a6, 53e092f; tests FixR4Tests FR_R7_8_*, FixR5ReviewTests REV_3_*, FixR6LastTests LAST_B_*, AnonymousAttachmentTests WRQ03_AC2.
- Disposition: resolved, verified by targeted suites; full regression on the final committed head follows (dev_status Fix round 3)
