# Wrenchwell: Business Requirements (Draft v0.1) - Module A: Work Requests and Work Orders

**Scope of this draft:** Module A only. Later modules: B Preventive maintenance and scheduling; C Assets and locations; D Parts, inventory and purchasing; E Mobile and offline; F Safety, compliance and records; G Reporting and KPIs; H Platform (tenancy, roles, security, integrations, import); I AI (deferred by decision).
**Product decisions in force (handoff v2):** licensed product (no per-seat limits); English only; USD only; WCAG N/A (baseline usability still applies); built fresh; mobile technician app offline-capable; build on the same stack as LiftWell and ASIM at current versions.
**Status:** every requirement is a **proposal**. Priorities (Must, Should, Could) are proposed, not decided. Nothing here is a legal or compliance claim.

## How to read the source tags

| Tag | Meaning | Strength |
|---|---|---|
| **CMP n/4** | The feature is stated on the vendor's own pages for n of the four competitors (see `cmms-competitor-landscape.md`). "Stated" means marketed, not tested | Medium; shows market parity |
| **RES n** | Supported by user-feedback theme n in `cmms-user-feedback-and-practice-research.md` | Medium to weak (secondary sources) |
| **REG** | Traced to a primary regulation read this session | Strong, but applicability to a customer is a counsel question |
| **SME:MD / RT / AR / GH / WF** | Position of an AI SME persona in elicitation session 01 | **Opinion only**; needs a real practitioner to confirm |
| **INF** | Inferred industry practice; no source found | Weakest; do not build without confirming |
| **DEC** | Recorded Orchestrator decision | Binding |

Where a requirement has no CMP or REG tag, treat it as a persona proposal or inference.

---

## A1. Work requests

| ID | Requirement | Priority | Source | Open question |
|---|---|---|---|---|
| WRQ-01 | Authenticated requesters can submit and track requests. There is no per-requester licence limit. | Must | CMP 4/4 (free requesters); DEC licensed product | none |
| WRQ-02 | Anyone with a link or QR code can submit a request without an account by giving a name and a contact method. | Must | CMP 4/4 (portal or guest access); SME:MD, RT, WF | D3: is name plus contact enough traceability? |
| WRQ-03 | A request captures: description, location or asset, requester identity and contact, requester-suggested urgency, multiple photos, and admin-defined custom fields. | Must | CMP 4/4; RES 3; SME:RT | none |
| WRQ-04 | The requester can choose the asset or location by browsing the hierarchy, by search, or by scanning the asset's QR code to pre-fill it. | Must | CMP 3/4 (asset QR); SME:RT, AR | none |
| WRQ-05 | Before submit, the requester sees open requests and work orders for the same asset or location and can add information to one instead of creating a duplicate. | Should | RES 4; CMP 1/4 (Limble duplicate check, Enterprise); SME all | Display limits for privacy? |
| WRQ-06 | A triage queue lets a planner approve a request (creating a work order), merge it into an existing work order, decline it with a required reason, or ask the requester for more information. | Must | CMP 2/4 (review and approve requests); SME:MD | none |
| WRQ-07 | Merged and duplicate requests stay linked to the surviving work order and appear in the asset's history. | Should | SME:AR | none |
| WRQ-08 | The requester can see request status and is notified when it changes (received, approved, declined with reason, in progress, completed). | Must | CMP 2/4 stated; RES 4; SME:RT, MD | Channels: see WOM-33 |
| WRQ-09 | A request marked as a safety concern goes immediately to designated reviewers, cannot be declined without a second reviewer, and escalates if no one acknowledges it within an admin-set time. | Should | SME:WF; INF | Does Phase 1 include escalation timers? |
| WRQ-10 | Requests can be routed by category or location to specific teams or people. | Should | CMP 2/4 (custom request routing, custom request portal processes) | none |
| WRQ-11 | Admins can define request categories with their own forms and required fields. | Should | CMP 3/4; RES 2 | none |
| WRQ-12 | Link or QR submissions have abuse controls: rate limiting, bot protection, no disclosure of internal data, a per-site on/off switch, link rotation and expiry, abuse reporting, and an option to hold submissions from unknown contacts for approval. | Must | INF; panel review 1 (raised from Should); DEC D3; SME:PN, WF | none |
| WRQ-13 | Converting a request into a work order carries over all data, photos and the requester link. | Must | INF | none |
| WRQ-14 | An optional satisfaction survey can be sent to the requester when a request's work order closes. | Could | CMP 1/4 (Limble) | none |
| WRQ-15 | **Duplicate suggestions at submission** (rule-based, not AI): when a request names an asset or location that already has an open request or work order, or similar text, the requester and the reviewer are shown the existing one and can link instead of creating another | Should | CMP 1/4 (Limble AI duplicate prevention); competitive review CR-05; DEC DS3; builds on WRQ-07 | AI version in Module I |

## A2. Work orders: creation, fields, types and lifecycle

| ID | Requirement | Priority | Source | Open question |
|---|---|---|---|---|
| WOM-01 | A work order can be created from an approved request, from scratch, from a template, from a failed checklist step, or by the preventive-maintenance module. | Must | CMP 4/4; SME:MD | none |
| WOM-02 | A work order has: a unique human-readable number, title, description, one or more assets, location, type, priority, status, requester, assignees, due date, scheduled date, estimated hours, and custom fields. | Must | CMP 4/4 | Numbering format per licensee? |
| WOM-03 | Work order types are admin-defined. Starting set: routine PM, corrective, inspection, project, safety-critical. The type decides which fields are required at start and at closeout. **Four closeout levels (D1, approved):** routine (minimal); breakdown (what failed, what was done); safety-critical (adds checklist and signature); regulated inspection (adds date, inspector signature, equipment identifier, description, and actual readings as numbers with units, driven by the checklist step types). | Must | SME:MD, RT, AR, WF (D1, sessions 01 and 02); RES 9; REG pattern in 1910.119(j)(4)(iv), 1910.179(j)(2)(iii), 396.21, 117.305 | Approved 2026-10-30 |
| WOM-04 | Statuses default to: Draft, Pending approval, Approved, Planned, Scheduled, In progress, On hold, Completed, Closed, Cancelled, Rejected. Admins may hide statuses they do not use. Each transition is permission-controlled, timestamped and logged. | Must | SME:MD; CMP | none |
| WOM-05 | Putting a work order on hold, or cancelling it, requires a reason from an admin-managed list. Reasons are reportable. | Must | SME:MD | none |
| WOM-06 | Priority levels are admin-defined with a response target for each (default four: Emergency, Urgent, Routine, Low). | Must | SME:MD; CMP | none |
| WOM-07 | Each work order records whether it was planned or unplanned and whether it broke into the scheduled week, so reactive and planned work percentages can be computed without guessing from priority. | Must | SME:MD; RES 10 | none |
| WOM-08 | A safety flag is independent of priority and affects routing, notifications and closeout rules. | Should | SME:WF; INF | none |
| WOM-09 | Work can be assigned to one or more people or to a group, in batches, or left in an unassigned queue that permitted technicians can pick from. | Must | CMP 2/4; SME:MD, RT | none |
| WOM-10 | Auto-assignment by skill, location and workload. | Could | CMP 2/4; SME:MD (D5, defer) | Phase 2? |
| WOM-11 | A qualification record on each person (type, number or evidence, expiry). At assignment, warn if the assignee lacks a qualification the work requires. The warning does not block assignment in version one. Technicians can see their own qualifications and get expiry reminders. | Should | CMP 1/4 (Fiix); SME:WF, MD, RT (D6, approved as changed) | Approved 2026-10-30 |
| WOM-12 | A work order can cover several assets, with tasks, outcomes, failures and downtime recorded per asset. | Should | CMP 2/4; SME:AR | none |
| WOM-45 | Recurring work orders belong to the PM module; each generated work order carries a link to its PM and a "generated" flag. | Must | SME:MD; INF | Detailed in Module B |

## A3. Checklists, procedures and templates

| ID | Requirement | Priority | Source | Open question |
|---|---|---|---|---|
| WOM-13 | Reusable templates and checklists with step types (pass/fail, number, text, photo, signature, pick-list), attachable to a work order, an asset, or an asset class, **or attached automatically to any work order on an asset with a given pack flag (PEN-43)**. A required step must be completed or skipped with a reason before Completed; closing is not blocked by it. A step can be a calculated step with a read-only result and a pass or fail against stored limits (PEN-07). A reading step can name the instrument used (PEN-45). (AM-24) | Must | CMP 4/4 | none |
| WOM-14 | A failed step, or a reading outside its stored limits (limits from pack data or the asset class), creates a flag and, by an explicit setting per step, notifies designated people and can create a follow-up work order (PEN-44). (AM-24; before: "A failed or flagged step can create a follow-up work order and/or notify designated people.") | Should | CMP 3/4; SME:RT | none |
| WOM-15 | If-then logic in checklists. | Could | CMP 2/4 (one labelled beta) | none |

## A4. Technician execution

| ID | Requirement | Priority | Source | Open question |
|---|---|---|---|---|
| WOM-16 | The technician's work order view shows asset, location, problem, asset history, steps, safety notes, parts and their availability, attachments and a contact. | Must | SME:RT; RES 9 | none |
| WOM-17 | Time is recorded per user per work order by timer or manual entry, with estimate versus actual. | Must | CMP 4/4; SME:RT | none |
| WOM-18 | Cost is computed per work order from labor (rate times time), parts and other costs, in USD. Rates are admin-defined. | Must | CMP 4/4; DEC USD | none |
| WOM-19 | Downtime is captured separately from labor: asset down yes or no, start, end, reason from a list. | Must | CMP 4/4 (downtime tracking); SME:AR | none |
| WOM-20 | On corrective closeout, failure data is captured: observed failure, cause, mechanism where used, failed component, how detected, remedy. Lists are admin-managed and scoped by asset class. Free text is length-capped. | Should (candidate Must for unplanned types) | RES 11; CMP 1/4 explicit (Fiix); SME:AR | **D1** |
| WOM-21 | Parts on a work order are a structured list: reserved at planning, issued at execution, returned or scrapped as separate transactions, with scan to issue. Cancelling a work order releases reservations. | Must | CMP 4/4; SME:GH | Depends on Module D |
| WOM-22 | A part not in the catalogue can be added once and is flagged for review. | Should | SME:GH | none |
| WOM-23 | Multiple photos, PDFs and other files can be attached from camera or gallery, including offline, with an optional before/after label. | Must | CMP 3/4; RES 3; SME:RT | Size and retention limits |
| WOM-24 | Video attachments. | Could | CMP 1/4 | Storage cost |
| WOM-25 | Signatures are captured at the work order or a checklist step, stored with signer identity and time. Signature level is set per record type (PEN-14); the stored content is kept with a record version and a named hash algorithm and can be verified (PEN-19); the session rule is the per-session first-signing rule of PEN-21; the signer must be a human (PEN-24); non-work-order documents can be signed (PEN-25). By default Part 11 style signing asks for password and second factor at every signing; the relaxed form (full ceremony at the first signing in a session, one re-entered component afterwards) is a per-record-type setting that is off until an administrator and a second administrator set it (PEN-21, D8). (Amended by AM-13, Run 9.) | Should | CMP 3/4; SME:WF | none |

## A5. Safety content and closeout

| ID | Requirement | Priority | Source | Open question |
|---|---|---|---|---|
| WOM-26 | A safety panel holds hazards, required PPE, permits required and a lockout/tagout procedure reference pinned to a specific procedure revision. The technician's acknowledgment at start is logged with who and when. The system records; it does not claim compliance. | Should | SME:WF; REG 29 CFR 1910.147 (records concept); INF | Resolved by D7: common safety blocks in core, lockout/tagout content in the Safety pack |
| WOM-27 | Safety steps and required permits may block **starting** work (a permit must exist and be current: not expired or canceled); they never block **closing** finished work. Skipped steps are recorded. Each permit template is set to hard stop or warn-and-require-reason (D4a approved: a legally required permit is a hard stop with no override; an internal permit warns and requires a reason). | Should | SME:WF, RT, MD (D4, sessions 01 and 02); REG 1910.146(e)(1) | D4 and D4a approved |
| WOM-28 | Technician marks Completed. A verification step by another user, configurable per type, precedes Closed (locked). Verification is **required** for safety-critical types and for any work that took equipment out of service (return-to-service sign-off); optional otherwise. | Must | SME:MD, WF, RT (D2, approved as changed); REG 396.11(a)(3) | D2 and D2a approved |
| WOM-29 | For safety-critical types, the verifier cannot be the person who completed the work. | Should | SME:WF | none |
| WOM-30 | A Closed work order is locked. Corrections are dated addenda with a reason. Every status and field change is logged with user, time, old and new value. **Closed work orders at a regulated closeout level (and any record type registered under PEN-13 and marked regulated) accept addenda only and cannot be reopened.** (Amended by AM-21, Run 9.) | Must | CMP 2/4 (audit trail); SME:WF, AR | Resolved by WOM-49 (retention) |
| WOM-31 | A Closed work order can be reopened within an admin-set window with a reason, and reopening is reportable. | Should | SME:MD | none |
| WOM-32 | A follow-up work order can be created from closeout in one step, linked to its parent. | Must | SME:MD, RT | none |
| WOM-46 | Optional data-quality guardrails: flag placeholder closing notes and empty required reasons on unplanned work. | Could | RES 8; INF | none |

## A6. Notifications, approvals, outside parties

| ID | Requirement | Priority | Source | Open question |
|---|---|---|---|---|
| WOM-33 | Push, email and in-app notifications for assignment, status change, approval needed, overdue and emergency. Users set preferences and quiet hours; emergencies override quiet hours. **No SMS in Phase 1 unless the Orchestrator decides otherwise** (consent rules). | Must | CMP 2/4 (push stated); SME:RT, MD | SMS decision |
| WOM-34 | Approval before work, by type or cost threshold. | Should | CMP 2/4 | Default thresholds |
| WOM-35 | Work assigned to an outside vendor or contractor, shared by link or limited access. | Could in the core; **Should when the Safety pack is on** (AM-20; SAF-43) | CMP 2/4 | Module D vendors |

## A7. Offline, data quality, usability

| ID | Requirement | Priority | Source | Open question |
|---|---|---|---|---|
| WOM-36 | Technicians can view assigned work, change status, log time, take photos, add notes, scan parts and complete work offline. Sync is automatic, sync state is visible, and no entry is lost. Conflicts are surfaced, and rules are set in the architecture. | Must | CMP 4/4; SME:RT, MD; RES 3 | Conflict rules |
| WOM-37 | Work order lists support search, filters, sort, saved views and bulk actions (assign, reprioritize, change status). | Must | CMP stated by Fiix batch; INF | none |
| WOM-38 | A work order prints to PDF; lists export to CSV. | Must | CMP 2/4 | none |
| WOM-39 | Each work order has a QR code that opens it in the mobile app. | Should | CMP 1/4 (Fiix) | none |
| WOM-40 | Admins define custom fields on work orders (text, number, date, pick-list, checkbox) and can make them required by type. | Must | CMP 3/4; RES 2 | Field-count limits |
| WOM-41 | Baseline roles: Requester, **Operator** (runs equipment; scope as stated in PEN-31: submits requests, completes operator-level checks and driver vehicle inspection reports, sees the out-of-service or hold status of the assets it runs, acknowledges a review of a hold; cannot execute work orders or see costs; still to be confirmed with a practitioner), Technician, Planner/Scheduler, Supervisor/Approver, Storeroom, Administrator, Read-only/Auditor, with permission per action. Custom roles are a later extension. | Must | INF; CMP 2/4 (custom roles in higher tiers) | Detailed in Module H |
| WOM-42 | Timestamps are captured for every lifecycle step (requested, approved, planned, scheduled, started, completed, verified, closed, cancelled) for KPI derivation. | Must | SME:MD, AR; RES 10 | none |
| WOM-44 | Historical work orders can be imported from CSV with validation and an error report. | Should | CMP 2/4; RES 6, 8 | none |

---

## A8. Added after the regulations review (approved decisions D1 to D12)

| ID | Requirement | Priority | Source | Open question |
|---|---|---|---|---|
| WOM-47 | Asset status **out of service**, set by a failed inspection or a defect report, with a required reason. Use resumes only after a recorded return-to-service sign-off by a permitted role. Out-of-service start and end are recorded automatically as downtime. A light hold (PEN-37) is a separate record and creates no downtime; out of service keeps its current meaning (Amended by AM-06, Run 9.) | Must | REG 1910.178(q)(1), 1910.119(j)(5), 396.11(a)(3); SME:WF, AR, RT | D2a: who may sign |
| WOM-48 | A standard **inspection record** type used by any checklist: date and time, inspector identity or signature, equipment identifier, description, result, and actual readings as numbers with units. | Must | REG 1910.119(j)(4)(iv), 1910.179(j)(2)(iii), 396.21(a), 117.305; SME:AR | none |
| WOM-49 | **Retention setting per record type** with legal hold. No user delete action on records inside their retention period. Default after retention expires is keep; purge only by an explicit customer policy (D10, D10a). Defaults seen in the sources: canceled confined-space permit 1 year; driver vehicle inspection report 3 months; periodic vehicle inspection report 14 months; vehicle maintenance records 1 year plus 6 months after the vehicle leaves control; food safety records 2 years; refrigerant leak repair records 3 years. **Retention anchors:** the retention period can start from a named event on the same or a linked record (signed, closed, disposal date, end of a role, use discontinued, or the later of two) (PEN-16). **Source floor:** pack content can carry a minimum retention from its source; a shorter customer setting needs a recorded acknowledgment (who, why, when) and applies only to records stamped after it, never lowering a stamp already written (PEN-15). **Audit rows are kept at least as long as the longest-retained record they cover.** (Amended by AM-11, Run 9.) | Must | REG 1910.146(e)(6), 396.11(a)(4), 396.21(b)(1), 396.3(c), 117.315(a), 82.166(m); CMP (unlimited history stated by Fiix and MaintainX) | D10a approved as default keep |
| WOM-50 | **Regulatory inspection tracker** in the core: requirement, authority, frequency, due date, performed date, inspector, result, certificate document, expiry, next due. Items generate work orders through the preventive maintenance engine. | Must | SME:MD, WF (D11); REG 482.41(b)(6); see HCF-01 | none |
| WOM-51 | **Signature levels** (D12): simple (logged-in user; name, time and meaning recorded) and Part 11 style (full credentials at the first signing in a session, at least one component afterwards, per 11.200(a)(1)(i)). Core also has password aging, failed-login alerts and signature-to-record linking. Full validation support is a later regulated pack. Signature level is set per record type (PEN-14); the stored content is kept with a record version and a named hash algorithm and can be verified (PEN-19); the session rule is the per-session first-signing rule of PEN-21; the signer must be a human (PEN-24); non-work-order documents can be signed (PEN-25). By default Part 11 style signing asks for password and second factor at every signing; the relaxed form (full ceremony at the first signing in a session, one re-entered component afterwards) is a per-record-type setting that is off until an administrator and a second administrator set it (PEN-21, D8). (Amended by AM-13, Run 9.) | Must (core part) | REG 21 CFR 11.50, 11.70, 11.200, 11.300; SME:WF, RT | none |
| WOM-52 | Core building blocks used by optional packs: permits (PEN-34), certifications (PEN-28), document register (PEN-35, 36), record types (PEN-13), holds (PEN-37), inspection records (WOM-48). Out of service is WOM-47 (the parent of this row). Industry content (lockout/tagout, food, fleet, HVAC and refrigerant, healthcare, regulated records) ships as optional packs and is switched per customer (D7, D9). (Amended by AM-07, Run 9.) | Must | SME:WF; REG analysis files | Pack contents decided in Module F |
| WOM-53 | **Shift handover log**: a per-site and per-area log of notes, open issues and acknowledgments between shifts, linked to assets and work orders | Could in the core; **Should when the Safety pack is on** (AM-20; SAF-42) | Panel review 1; SME:MD, RT (not in the competitor research; needs practitioner confirmation) | none |
| WOM-54 | **Comments and mentions** on requests, work orders and assets: threaded comments with @mentions and photos, notifications to mentioned people, kept with the record and in its history | Should | CMP 2/4 (MaintainX messaging, Limble real-time communication); competitive review CR-01; DEC DS3 | none |
| WOM-55 | **Workflow automation rules**: admin-defined trigger (event, status change, time), condition and action (create a work order, notify, assign, change a field) with an enable switch and a run log. Rules never sign, certify, close or approve regulated records | Should | CMP 3/4 (UpKeep Enterprise, MaintainX, Limble Standard); competitive review CR-02; DEC DS3; SME:WF | none |
| WOM-56 | **Projects**: group work orders and PMs under a project with a schedule and a cost and hours rollup | Could | CMP 1/4 (Fiix); competitive review CR-03; DEC DS3 | none |

## Decisions (status 2026-10-30)
**Approved by the Orchestrator:** D1 to D12 as recommended in `cmms-decisions-D1-D12-after-regulations.md`. Sub-points still open: D2a (who may certify return to service), D4a (hard stop or warn-and-reason by permit template). D10a is settled as default keep. The table below shows the original v0.1 wording.

## Decisions needed from the Orchestrator (original v0.1 wording)

| # | Decision | Options | Recommendation (from persona analysis only) |
|---|---|---|---|
| D1 | Default required fields per work order type | Minimal routine; fuller corrective; fullest safety-critical | Tiered, admin-configurable |
| D2 | Verification step | Always, never, or per type | Per type; mandatory for safety-critical |
| D3 | Requester identity for link/QR | Anonymous, name plus contact, or account only | Name plus contact |
| D4 | Do safety steps block work | Block start only, or block both | Block start only |
| D5 | Auto-assignment | Phase 1 or later | Later |
| D6 | Technician certification tracking | Phase 1, later, or never | Later; hold a field only |
| D7 | Lockout/tagout and safety records | In Module A, in Module F, or Phase 2 | Module F, referenced from here |
| D8 | SMS notifications | None, or with a consent mechanism | None in Phase 1 |

## Counts
Requirements drafted: 14 request items (WRQ-01 to 14) and **51** work order items (WOM-01 to 42 and 44 to 52). WOM-43 was reserved for KPI display and is now covered by RPT-08 in Module G (an earlier version of this line said 52; the correct count is 51, verified by a script on 2026-10-30). Evidence mix: items with a CMP tag are market-parity items; items with REG tags trace to a collected regulation; items with only SME or INF tags need confirmation by a real maintenance practitioner before they are built.

## Not yet covered in Module A
Scheduling and calendar views (Module B), request portal branding, costing rules beyond labor and parts, reporting, vendor management depth, integration with other systems.
