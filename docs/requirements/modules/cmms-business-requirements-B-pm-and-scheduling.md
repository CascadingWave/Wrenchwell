# Wrenchwell: Business Requirements (Draft v0.1) - Module B: Preventive Maintenance and Scheduling

**Companion to** `cmms-business-requirements.md` (Module A). Decisions in force: handoff v2, D1 to D12 (approved). Source tags as in Module A: **CMP n/4** (vendor pages, `cmms-competitor-landscape.md`), **RES n** (user-feedback research), **REG** (a collected regulation), **SME:xx** (AI persona opinion, session 03), **INF** (inferred), **DEC** (Orchestrator decision). All priorities are proposals.
**Not legal advice.** Regulatory references point to the analysis files in `Regulations\analysis\`.

## B1. Preventive maintenance (PMS)

| ID | Requirement | Priority | Source | Open question |
|---|---|---|---|---|
| PMS-01 | A PM defines: name; one or more assets, or an asset class; trigger or triggers; checklist or template; work order type and priority; estimated hours; parts; assignee or group; lead time; active dates or seasonal window; pinned procedure revision | Must | CMP 4/4; SME:MD | none |
| PMS-02 | **Calendar trigger** with an interval in days, weeks, months or years, set per PM as **fixed schedule** (due on set dates) or **floating** (next due counted from the last completion) | Must | CMP 4/4; SME:MD, WF | DB1 |
| PMS-03 | **Hard limits for regulated PMs:** a latest-allowed interval ("complete no later than") and an earliest-allowed window, with early warning before the limit and escalation after it. Applies to rules such as "at least annually" and "at least once during the preceding 12 months" | Must | REG 1910.147(c)(6)(i), 396.17(c), 1910.179(j); SME:WF | none |
| PMS-04 | **Meter trigger:** due when a reading reaches the last value plus the interval; forecast of the next due date from average usage | Must | CMP 4/4; SME:AR | none |
| PMS-05 | **Event trigger:** an admin-defined event (for example a failure or a stored calculation result) starts a PM or a deadline clock. An event can be emitted by a registered calculation (PEN-07). (Amended by AM-03, Run 9.) | Should | CMP 2/4 (Fiix events); SME:WF | none |
| PMS-06 | **Condition trigger** from imported readings and thresholds, with de-duplication so one open condition creates one work order | Could (later) | CMP 4/4 stated, live sensors later; SME:AR | DB5 |
| PMS-07 | A PM may carry several triggers; the first one reached creates the work order | Should | CMP 2/4; SME:MD | none |
| PMS-08 | **Combined or nested PMs:** tasks at different frequencies stack into one work order per asset visit | Should | CMP 2/4 (Fiix, MaintainX); SME:MD, RT | none |
| PMS-09 | A PM can apply to several assets or to every asset in a class, each generating its own work order | Should | CMP 2/4 (multi-asset); SME:MD | none |
| PMS-10 | **Generation:** work orders are created a set number of days before due (lead time per PM, default 14 days), with generate-now and a look-ahead list of upcoming PMs (30, 60, 90 days) | Must | CMP stated by Fiix (upcoming list); SME:MD, RT, GH | DB2 |
| PMS-11 | **Overdue rule:** an overdue PM stays visible and is counted under one stated rule (completed by due date divided by due). Optional consolidation if the next PM comes due while one is open. A regulated PM is never auto-cancelled and escalates when overdue | Must | RES 10; SME:MD, AR, WF; SMRP definition (secondary) | DB3 |
| PMS-12 | Completing a PM updates the next due date; floating PMs recalculate from the actual completion. A PM can be skipped only with a reason and permission | Must | SME:MD | none |
| PMS-13 | **Change control:** edits apply to future work orders; open ones receive a change notice; regulated PMs are versioned and need approval to change | Should | SME:MD, WF | none |
| PMS-14 | A PM can be suspended, resumed or retired with a reason. An asset set to out of service (WOM-47) or retired suspends its PMs automatically and records it. Regulated clocks are exempt from the automatic suspend; a pack-defined pause (PEN-04) is not an automatic suspend. A non-regulated PM can opt in to keep running (PEN-12). | Must | SME:MD, WF; WOM-47 | none |
| PMS-15 | **Seasonal window:** a PM is active only in set months | Should | SME:MD | none |
| PMS-16 | A **PM finding** is captured at completion (nothing found, minor, major); major creates a follow-up work order | Should | SME:AR, RT; CMP stated for failed inspections 3/4 | none |
| PMS-17 | **Parts forecast:** parts needed by upcoming PMs over 30, 60 and 90 days against stock | Should | CMP 1/4 (Fiix); SME:GH | Needs Module D |
| PMS-18 | CSV **import and export** of PMs with validation and an error report | Should | CMP 1/4 (Limble); RES 6; SME:MD | none |
| PMS-19 | Starter PM and checklist templates by asset class supplied by the licensee (the product does not ship standards text) | Could | INF | none |
| PMS-20 | **Meter readings:** entry by mobile, manual form, CSV or API; units; source; history; rollover handling; outlier flag | Must | CMP 4/4 (meters); SME:AR | none |
| PMS-21 | **Deadline clocks:** a deadline equals a start event plus a length in days, hours or months, a fixed date, or a capped two-input rule, counted by stored parameters (PEN-01, 02, 03); a pack-defined pause is allowed (PEN-04); the version used is the one in force on the start-event date (PEN-05), with extension requests tracked (reason, request date, new deadline, cap). Used for refrigerant leak repair (30 or 120 days) and verification tests (10 days), and available for any rule | Must | REG 82.157(d), (e); 84.106(d), (e); SME:WF, MD | none |
| PMS-22 | The **regulatory inspection tracker** (WOM-50) runs on this engine: its items are PMs with a hard maximum interval, a certificate and an expiry | Must | WOM-50; SME:MD | none |
| PMS-23 | Two inspection tiers per asset class: a frequent or pre-use check (daily or per shift) and a deeper periodic check (monthly to annual) | Must | REG 1910.178(q)(7), 1910.179(j); SAF-03 | none |
| PMS-24 | **Inspection routes (rounds)**: an ordered list of assets or locations inspected in one round, with a checklist per stop, skip with reason, and results stored per asset | Should | Panel review 1; SME:AR, MD, WF (not verified in the competitor research) | none |

## B2. Scheduling and planning (PLN)

| ID | Requirement | Priority | Source | Open question |
|---|---|---|---|---|
| PLN-01 | **Schedule board:** day and week views by technician, crew or location. Every drag-and-drop action has a menu or keyboard action ("Schedule to...") | Must | CMP 4/4 stated (higher tiers at two vendors); SME:MD, WF | DB4 |
| PLN-02 | A work order has a due date, a scheduled date and time, and an estimate. Rescheduling requires a reason and keeps history | Must | SME:MD | none |
| PLN-03 | **Technician availability:** shifts, work schedules and absences; capacity against estimated hours; an overload warning, not a block | Should | CMP 2/4 (MaintainX, Limble); SME:MD, RT | DB4 |
| PLN-04 | **Frozen week:** the schedule locks at an admin-set time; work added afterwards is flagged as a break-in, so reactive work percentage is computed from data | Should | SME:MD; SMRP definition of reactive work (secondary); RES 10 | none |
| PLN-05 | **Backlog views:** ready backlog (planned, parts available, permits cleared) and planned backlog, with aging | Should | SMRP metric names (secondary); SME:MD | Definitions in Module G |
| PLN-06 | **Readiness check** on each work order: parts available, permit status, qualification warning, access or shutdown window. Shows a ready flag | Should | CMP 1/4 (MaintainX part availability); SME:MD, GH, WF | none |
| PLN-07 | Mobile **"My day"** list in location or time order, available offline | Must | SME:RT | none |
| PLN-08 | **Calendar exclusions:** holidays and plant shutdown days affect PM generation and capacity | Should | SME:MD | none |
| PLN-09 | Site **time zones** stored with each site; schedules and due times respect them The time zone is effective-dated (PEN-17): the zone in force on a date is the one recorded for that date. (Amended by AM-16, Run 9.) | Should | CMP 1/4 (Fiix) | none |
| PLN-10 | Notifications for upcoming due, overdue, escalation and schedule changes | Must | CMP 2/4; SME:RT | Channels per WOM-33 |
| PLN-11 | Printable and exportable schedules (PDF, CSV) | Should | INF | none |
| PLN-12 | Outage and shutdown planning with dependencies between crafts | Could (Phase 2) | SME:MD | DB6 |
| PLN-13 | Auto-scheduling and optimization | Could (later) | CMP 2/4 (AI scheduling at Limble; smart assignment at Fiix and UpKeep); DEC AI deferred | D5 |
| PLN-14 | KPI data capture: due date, completion date, planned flag, frozen-schedule flag, and the overdue rule, so PM compliance, schedule compliance, planned work and backlog can be computed and each shown with its formula | Must | RES 10; SME:MD | Module G |
| PLN-15 | **Crafts and skills**: a list of crafts and skills on each person, used for capacity by craft (PLN-03), qualification warnings (WOM-11) and later auto-assignment (D5) | Should | Panel review 1; SME:MD | none |

## Decisions needed from the Orchestrator

| # | Decision | Recommended (persona opinion) |
|---|---|---|
| DB1 | Fixed or floating schedule by default | Per PM. Ordinary PMs default to fixed. Regulated PMs always carry a hard maximum interval |
| DB2 | How early work orders are created | Per PM; default 14 days |
| DB3 | Overdue PMs | Keep all and show them; consolidation optional; never for regulated PMs |
| DB4 | Phase 1 scheduling scope | Board with drag-drop and menu action, basic capacity warning; optimization later |
| DB5 | Live sensor triggers in Phase 1 | No; imported readings and thresholds only |
| DB6 | Outage planning | Phase 2 |

## Counts
23 PM requirements (PMS-01 to 23) and 14 scheduling requirements (PLN-01 to 14). Items with only SME or INF tags need a real practitioner's confirmation before they are built.

## Not yet covered
Reporting design (Module G), parts and inventory (Module D), asset model (Module C), mobile and offline detail (Module E), platform (Module H), AI (deferred).
