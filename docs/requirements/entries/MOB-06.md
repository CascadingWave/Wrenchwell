---
id: MOB-06
title: "Offline data layer: horizon, storage limit, \"download more\" and missing data shown as missing"
module: "Mobile and offline (MOB) - downloads (app side)"
priority: Must
phase: run8
slice: "WS-B"
status: Resolved
source: "Business_Requirements/cmms-business-requirements-E-mobile-and-offline.md line 21 (MOB-06); Addendum D27, 7.1; scope section 1 workstream B; Runs/Run8/scope.md sections 1, 2, 4; Wrenchwell_Run8_Architecture_Addendum_v1.md"
parent: "MOB-06 (Module E). Server side is MR8-13. 1a loads on demand and says when a document cannot load."
decisions: ["Addendum D27", "Addendum D28", "R8-22"]
owner-overlap: "MR8-13, MR8-14, MOB-04, MOB-11 (storage), MR8-17 (F5)"
screens: ["scr-mob-download", "scr-mob-wo-detail", "scr-mob-asset", "scr-mob-docs"]
components: ["src/domain downloads", "cache with LRU eviction", "storage meter"]
---

# MOB-06 - Offline data layer: horizon, storage limit, "download more" and missing data shown as missing

## Requirement

Full source text (MOB-06, cmms-business-requirements-E-mobile-and-offline.md line 21): "**What is downloaded:** assigned work for an admin-set horizon, related assets and parents, checklists, documents marked "offline", safety data sheets for the jobs, the parts catalogue for the user's storerooms. A storage limit and a "download more" action. Missing offline data is shown as missing, never as a silent failure. **1a behavior:** nothing is downloaded in advance; the browser loads data on demand and says when a document or sheet cannot be loaded"

NET-NEW app side. Downloads assigned work inside the admin-set horizon (default 7 days, 1 to 30), related assets and parents, checklists, marked documents, SDS for the jobs and the catalogue for the user's storerooms. Storage limit for cached downloads defaults to 500 MB (admin 100 MB to 4 GB), shown as "Used 212 of 500 MB". "Download more" extends the horizon by 7 days up to the admin maximum if the limit allows. Missing data is shown as missing ("Not downloaded: connect to load"), never blank, zero or a silent failure (UI Standard: unavailable renders as unavailable). Eviction applies to cached downloads only (least recently used); the queue, ledger and unsynced photos are NEVER evicted. Ruling R8-22: when the limit is reached the app stops downloading, says so, and keeps working with what it has.

Screens: scr-mob-download, scr-mob-wo-detail, scr-mob-asset, scr-mob-docs. Round R2, workstream B.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Rosalie Thibodeaux [SME]: show me clearly when the manual is not on my phone, before I am in the basement.
- Gwendolyn Hebert [SME]: the parts list is for my storerooms and has to say how old it is.
- Walter Fontaine [SME]: the safety data sheet for a hazardous job must be on the device or the screen must say it is not.

## Acceptance

### MOB-06-AC1: Horizon and age shown

- **Given** a downloaded day with 11 work orders
- **When** my day is opened offline
- **Then** it shows the 11 with "Downloaded through 18 Nov, last updated 07:12" and the catalogue shows its own "as of" time

### MOB-06-AC2: Missing is missing (negative)

- **Given** a work order whose attached manual was not downloaded
- **When** the user opens the manual offline
- **Then** the screen reads "Not downloaded: connect to load this document" with the file name, not an empty page

### MOB-06-AC3: Download more within the limit

- **Given** used 480 of 500 MB and a request to download 7 more days that needs 60 MB
- **When** the user taps Download more
- **Then** the app downloads what fits, states "Limit reached: 4 of 7 days added", and never evicts the queue or an unsynced photo

### MOB-06-AC4: Eviction spares entries

- **Given** storage pressure with 3 unsent photos and old cached documents
- **When** eviction runs
- **Then** only cached downloads are removed least recently used first; the 3 photos and the queue remain

## Out of scope here

Server scope (MR8-13).

## Test notes

R2 note (Developer): AC1 proven (my-day renders the downloaded horizon offline with its as-of time and the real waiting count; my-day-offline tests), AC3/AC4 proven (planDownloadMore, evictionPlan, scr-mob-download). OPEN for AC2 only: the document viewer with the 'Not downloaded' state lands with the asset/document screens (R4).

R5 grounding (Developer, 2026-11-13, head 413ba3c): STILL OPEN for AC2. There is no document viewer and no scr-mob-docs or scr-mob-asset screen in mobile/src/app (only wo/[id] has a missing state, "Not downloaded. Connect to load this work order.", and scan.tsx a scan one); nothing renders "Not downloaded: connect to load this document" with the file name, and no test covers it. Missing: the document/manual viewer with that state and its RNTL test.

unit (mobile): horizon math, LRU, storage meter. RNTL: missing-data states. e2e web: offline open.

## Resolution (Run 8 R5b, 2026-11-13)

- **Built:** The work order detail now carries its attached documents (server feed Documents = exactly the GET attachments view of the same caller, K8-71 stamp covers attachments); wo/[id] Documents section; viewer wo/[id]/doc/[docId] showing "Not downloaded: connect to load this document" with the file name when the file is not on the device, and handing a downloaded file to the phone's own viewer.
- **Evidence:** R5b red-first: r5b-docs.test.tsx (4), r5b-detail-feed.test.tsx (5), R5bDetailFeedTests (6: red 5/5 on the pre-fix build, the 6th added after that build; green 6/6; with R5a feed, R5 isolation, time-entry and attachment suites 81/81). Register K8-78, K8-81.
- **Amended or owed by ruling:** No in-app PDF rendering (it would need a new dependency); the file opens in the phone's viewer. A real-device check of opening a downloaded manual is owed.
- **Disposition:** Resolved - built red-first and verified by the automated suites (backend integration against the real API, mobile Jest/RNTL); NOT yet live-verified: the Gate-4 runtime validation on the live stack and the live Playwright runs are owed.

REOPENED (Developer, 2026-11-13, R5b review d0850a7 + grounding): the R5b resolution above covered the AC2 screen only. No document file is ever downloaded (nothing writes a document record; no file-storage module), storage use is hard-coded to 0 in settings/download.tsx, and "Download more work" only shows a message - AC3 and AC4 are not met on real data. Being built in the R5 review fix round (K8-83).

## Gate 4 evidence check (2026-11-13)

Status stays **Open** (Gate 4 rule: every AC proven live through the real screens; Jest only where a browser cannot reach; device checks owed).
- Proven: AC4 PROVEN-JEST - eviction under storage pressure (uploaded photos and cached downloads only, LRU; unsent photos and the queue kept): w5b-evict-caller.test.tsx, w5b-photo-evict.test.tsx, r5fix-mob06.test.tsx in w5cdev/jest_full.log (126/126 suites); a browser run cannot create hundreds of MB of storage pressure against the admin limit (register K8-105, K8-106 (2)).
- NOT-PROVEN AC1: the "Downloaded ..." line shows offline live (w4b-myday-strip.spec.ts W4b-2, w5bdev/regress-w4b.log), but the catalogue "as of" time is not asserted live (the device has no catalogue caller, audit MR8-13-AC3) and the full "Downloaded through <date>, last updated <time>" wording is not asserted.
- NOT-PROVEN AC2: no live spec opens a not-downloaded document offline and checks "Not downloaded: connect to load this document" with the file name.
- NOT-PROVEN AC3: no live spec taps Download more (server half W5aServerTests MOB-06-AC3, K8-103; device Jest only); "Limit reached: 4 of 7 days added" is not shown live.

## Resolution (Gate 4, 2026-11-14)

Status Open -> **Resolved** (register K8-129). Every acceptance criterion has the evidence below. Rule: Scott's Gate 4 rule (K8-87; gate4_evidence.md header) - every AC proved live or end to end through the real screens, Jest only where a browser cannot reach, backend integration only for a server-only AC, device-only checks marked owed, never faked. Disposition markers: "verified live"; "verified (integration, server-only AC)"; "verified (test deliverable)" for a harness/suite AC whose deliverable is the test; "resolved, device-owed: <reason>" for a half only a real phone build can show.

Paths are under Runs/Run8/work/. Live: regression/20261114-0357/10-e2e-mobile.log is the Gate 4 full regression on the phone web export (head 242e3a9; 90 passed, 3 failed, 3 skipped - the three failures and the offline-time skip were fixed or set up and rerun green, one spec at a time, in dev_scratch/k8127/, register K8-127). "[n/96]" is the test's line in that log. Jest: dev_scratch/k8127/jest_full.log (156 suites, 846 passed + 8 skipped).

- MOB-06-AC1: w6e1-downloads.spec.ts "E1-20..22 MOB-06-AC1/AC2/AC3 ..." passed [64/96] (log evidence: "Downloaded through 28 Nov, last updated 09:51" on My day offline); the catalogue's own as-of time in w6e1-parts.spec.ts E1-23/24 [67/96] (log evidence: "On hand 8 in A-02 - as of 09:55") - **verified live**.
- MOB-06-AC2: w6e1-downloads.spec.ts E1-21 (in the same test, [64/96]): a document not downloaded opened offline reads "Not downloaded: connect to load this document" with the file name - **verified live**.
- MOB-06-AC3: w6e1-downloads.spec.ts E1-22 (same test, [64/96]): Download more within the limit answers (log evidence: "7 more days will download at the next sync") - **verified live**; the "Limit reached: 4 of 7 days added" branch needs a device store within a day of the limit and is Jest only (r5fix-mob06.test.tsx in dev_scratch/k8127/jest_full.log (156 suites, 846 passed + 8 skipped); spec header E1-22) - **resolved, device-owed: limit-reached branch on a phone build near the storage limit**.
- MOB-06-AC4: w5b-evict-caller.test.tsx, w5b-photo-evict.test.tsx, r5fix-mob06.test.tsx in dev_scratch/k8127/jest_full.log (156 suites, 846 passed + 8 skipped) - hundreds of MB of storage pressure cannot be made on the web target (K8-105, K8-106 (2)) - **resolved, device-owed: eviction under real storage pressure on a phone**.
