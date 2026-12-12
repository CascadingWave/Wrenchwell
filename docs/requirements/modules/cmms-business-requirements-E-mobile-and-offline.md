# Wrenchwell: Business Requirements (Draft v0.1) - Module E: Mobile and Offline

**Companion to** Modules A to D. Source tags: **CMP n/4** (vendor pages), **RES n** (research file), **REG** (collected regulation), **SME:xx** (AI persona opinion, session 06), **STK** (LiftWell stack rules, read earlier, used as a lesson, not as code to lift), **INF** (inferred), **DEC** (decision register). All priorities are proposals.
**Decisions in force:** native technician app on the same stack as LiftWell, built fresh (P4); offline-capable; English only. **Delivery order (P8, approved 2026-10-30): web app first, then native mobile. iOS and Android are both in scope (P9).** Until the native app ships, technicians use the responsive web app on a phone browser. The data model, API and record IDs are built offline-ready from day one (client-generated IDs, idempotent writes, field-level history), because adding them later is costly. Phase tags below: **1a** = web app, **1b** = native app. MOB-01, MOB-04 to MOB-09 offline behavior in the native app, MOB-13, MOB-19 to MOB-23 and MOB-27 are **1b**; MOB-02, MOB-03, MOB-24, MOB-25 and the offline-ready data design (MOB-08, MOB-09 server side) are **1a**.

## E1. Platforms and users (MOB)

| ID | Requirement | Priority | Source | Open question |
|---|---|---|---|---|
| MOB-01 | A **native technician app** for phones and tablets (iOS and Android) | Must | CMP 4/4; DEC P4 | DE1, DE7 |
| MOB-02 | **Web app** for planners, supervisors, storeroom and administrators; the same web app works on a phone | Must | SME:MD, RT | DE1 |
| MOB-03 | **Requesters need no app**: a link or QR code opens a web form (WRQ-02) | Must | CMP 4/4; SME:RT | none |

## E2. Offline

| ID | Requirement | Priority | Source | Open question |
|---|---|---|---|---|
| MOB-04 | Offline, a technician can: view assigned work and asset history; run checklists; log time; take photos; add notes; record readings; scan and issue parts; sign; complete work; create a request or work order | Must | CMP 4/4; SME:RT; RES 3, 9 | none |
| MOB-05 | The same offline set covers: driver vehicle inspection report (pack), refrigerant transaction (pack), cycle count, safety-step acknowledgment, permit viewing | Must (core items), Should (pack items) | REG 396.11, 82.157(b); SME:TB, CL, GH, WF | none |
| MOB-06 | **What is downloaded:** assigned work for an admin-set horizon, related assets and parents, checklists, documents marked "offline", safety data sheets for the jobs, the parts catalogue for the user's storerooms. A storage limit and a "download more" action. Missing offline data is shown as missing, never as a silent failure | Must | SME:RT, AR | DE2 |
| MOB-07 | **Automatic sync** with a visible indicator of what has and has not synced; background retry; no entry is lost | Must | CMP 4/4; SME:RT; RES 3 | none |
| MOB-08 | Every record created offline has a **client-generated unique ID** so a retry never creates a duplicate | Must | STK (idempotency keys on offline-written records); SME:AR | none |
| MOB-09 | **Field ownership for conflicts:** technician-owned fields (time, notes, photos, readings, completion data, signatures) are never overwritten by office edits; office-owned fields (assignment, priority, schedule) take the server value with a notice to the technician; if both change the same field, the planner sees a conflict to resolve | Must | SME:MD, RT; STK (conflict rules are an architecture decision) | DE3 |
| MOB-10 | **Time integrity:** records store both device time and server receipt time; permit expiry that passes while offline is flagged at sync; server time is the time of record for regulated records, with device time shown as captured | Must | REG 1910.146(e)(4), 396.11; SME:WF, AR | DE4 |

## E3. Device capabilities

| ID | Requirement | Priority | Source | Open question |
|---|---|---|---|---|
| MOB-11 | Camera: several photos per record, simple markup, compression on the device, background upload with progress and retry; an upload never blocks closing a work order | Must | CMP 3/4; RES 3; SME:RT | none |
| MOB-12 | QR and barcode scanning for assets, parts, work orders and labels, working offline | Must | CMP 3/4; SME:RT | none |
| MOB-13 | **Voice notes converted to text** | Should | CMP 1/4 (Fiix); SME:RT | none |
| MOB-14 | **Push notifications** for assignment and emergency, with quiet hours (emergencies override) | Must | CMP 2/4 stated; SME:RT; WOM-33 | none |
| MOB-15 | Large touch targets, high contrast, one-handed use and glove-friendly controls (usability baseline; no formal accessibility target per decision P3) | Should | SME:RT; DEC P3 | none |
| MOB-16 | Location used only when needed (for example to find nearby work), never tracked in the background without a customer setting | Should | SME:WF, RT | Privacy decision in Module H |
| MOB-17 | Barcode, QR and meter entry validates units and ranges on the device | Should | SME:AR | none |

## E4. Signing, security, devices

| ID | Requirement | Priority | Source | Open question |
|---|---|---|---|---|
| MOB-18 | **Signatures work offline** and store signer, time and meaning (WOM-51); later signings in a session use a PIN or phone unlock where Part 11 style signing is on. The first signing in a session must be made online; later signings made offline use the device component (PIN or phone unlock) on a personal device only; the server receipt time is the time of record (PEN-22). (Amended by AM-22, Run 9; server rule built by PEN-22 in Run 9 R3, the device component and offline queue are Run 8, D26.) | Must | REG 21 CFR 11.50, 11.200(a)(1)(i); SME:WF, RT | none |
| MOB-19 | **Biometric or PIN unlock**, automatic lock, encrypted local storage | Must | SME:WF | DE5 |
| MOB-20 | **Remote wipe** through the customer's device management; an admin can revoke a device | Should | SME:WF | DE5; Module H |
| MOB-21 | **Offline sign-in** using cached credentials for an admin-set period; session timeout configurable | Must | SME:WF, RT | DE5 |
| MOB-22 | **Workstation mode:** several users sign in on one shared device, and every action is tied to the signed-in user | Should | CMP 1/4 (MaintainX); SME:RT, WF | DE6 |
| MOB-23 | Each device is registered; an admin sees device, last sync and app version | Should | SME:WF | none |

## E5. Quality and distribution

| ID | Requirement | Priority | Source | Open question |
|---|---|---|---|---|
| MOB-24 | **Fast routine closeout:** a routine PM completes in a few taps; heavy detail only where D1 requires it | Must | SME:RT; RES 9; D1 | none |
| MOB-25 | The app works on slow or intermittent connections and recovers without losing the screen the user was on | Must | RES 3; SME:RT | none |
| MOB-26 | A **web target** of the technician app for browser checks and demos where a device is not available (a lesson from LiftWell's build) | Should | STK | none |
| MOB-27 | **Distribution:** the app reaches phones through the Apple and Google stores or the customer's device management. An Apple Developer subscription exists (P9); who owns it and who publishes the app is open (DE8) | Must (1b) | STK (iOS cannot be built on this Windows machine; a cloud build path is needed); DEC P9 | DE8 |
| MOB-28 | App version compatibility: the server tells an out-of-date app to update before sync; old queued records are never discarded | Must | SME:AR | none |

## Decisions (approved 2026-10-30 unless marked open; see the decision register)

| # | Decision | Recommended |
|---|---|---|
| DE1 | App versus web | Native app for technicians; web for office roles; link or QR for requesters |
| DE2 | Offline scope | Assigned work for an admin-set horizon plus related data; storage limit shown |
| DE3 | Conflict rules | Field ownership as in MOB-09; real conflicts shown to the planner |
| DE4 | Time source | Store both; server time is of record for regulated records |
| DE5 | Device security | Biometric or PIN, encrypted storage, remote wipe via device management, offline sign-in window set by admin |
| DE6 | Shared devices | Workstation mode as Should |
| DE7 | How iOS is built and distributed | **Resolved by P9:** iOS and Android both in scope; an Apple Developer subscription exists. Cloud build path still to be chosen at architecture time (iOS cannot be built on this Windows machine) |
| **DE8** | **Who owns the Apple account and who publishes the app** | **Open, needs you.** See `cmms-decision-register.md` |

## Counts
28 requirements (MOB-01 to 28). New SME needed: none now.
