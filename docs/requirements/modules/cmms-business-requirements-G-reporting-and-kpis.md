# Wrenchwell: Business Requirements (Draft v0.1) - Module G: Reporting and KPIs

**Companion to** Modules A to E and H. Source tags: **CMP n/4** (vendor pages), **RES n** (research), **REG** (collected regulation), **SMRP** (metric definitions as seen in secondary sources; the paid standard was not read), **SME:xx** (AI persona opinion, session 08), **INF** (inferred), **DEC** (decision register). All priorities are proposals. **Phase tags:** 1a web app first, 1b native mobile, L later.
**KPI rule (DG2):** every KPI shows its formula, its inclusion rules and its time basis on screen. Targets are set by the customer. The product ships no "world-class" benchmark claims.

## G1. Reporting platform (RPT)

| ID | Requirement | Priority | Source | Open question |
|---|---|---|---|---|
| RPT-01 | A **catalog of standard reports** by area (work, PM, assets, parts, purchasing, cost, compliance, data quality), each documented | Must (1a) | CMP 4/4 (Fiix over 100 templated reports); SME:MD | none |
| RPT-02 | **Basic report builder**: choose a record type, fields, filters, grouping and chart; save, share by role or site; drill from any chart to the records | Must (1a) | CMP 3/4; SME:MD, AR | DG1 |
| RPT-03 | **Scheduled delivery** by email as PDF or CSV; delivery log | Should (1a) | CMP stated by Fiix, MaintainX; SME:MD, RG | none |
| RPT-04 | **Threshold alerts on KPIs** (for example overdue regulated inspections, stockout of a critical spare, PM compliance below target) | Should (1a) | CMP 1/4 (Fiix); SME:MD, WF | none |
| RPT-05 | Reports respect **site and role permissions**; a hosted operator never sees tenant report data (PLT-43) | Must (1a) | PLT-16, PLT-43; SME:PN | none |
| RPT-06 | **No tier gating**: unlimited saved reports, dashboards, history and exports | Must (1a) | DEC P2; CMP (gated at all four) | none |
| RPT-07 | Operational lists are live; heavy analytics may be cached and show an **"as of" time** | Must (1a) | SME:AR, PN | DG7 |

## G2. KPI definitions

| ID | Requirement | Priority | Source | Open question |
|---|---|---|---|---|
| RPT-08 | A **KPI definition library**: name, formula, inclusion and exclusion rules, time basis, version and source note; shown on every KPI card and report; changes are logged | Must (1a) | RES 10; SME:MD, AR; DEC DG2 | none |
| RPT-09 | **Work-management KPIs**: PM compliance (PM work orders completed by due date divided by PM work orders due); schedule compliance (count and hours versions); planned, reactive and proactive work percentage; ready and planned backlog; work order aging; cycle time by priority; overdue work orders; response against priority target; request volume, approval time and decline reasons; labor utilization | Must (1a) | SMRP (secondary); RES 10; SME:MD; PLN-14 | Definitions fixed at architecture with SME review |
| RPT-10 | **Asset and reliability KPIs**: downtime and availability; MTBF; MTTR; failures by mode and cause; bad actors (top assets by downtime, cost or frequency); total cost per asset; PM effectiveness from PM findings; out-of-service duration; PM coverage on critical assets. MTBF and MTTR use failure time and downtime start and end, **not** work order close dates | Must (1a) | CMP 4/4 stated (downtime, MTBF, MTTR); SME:AR; WOM-19, WOM-47, PMS-16 | none |
| RPT-11 | **Cost KPIs**: cost by labor, parts and external; cost per work order; planned versus reactive cost; budget versus actual; maintenance cost as a percent of replacement asset value (USD only) | Should (1a) | CMP 4/4 stated (cost reporting); SMRP metric names (secondary); AST-18; SME:MD | none |
| RPT-12 | **Inventory KPIs**: turns; stockout rate; parts available at work order start; stocked value as a percent of replacement asset value; slow movers; cycle-count accuracy; purchase order cycle time; vendor lead-time performance | Should (1a) | SMRP metric names (secondary); INV-16, INV-21, INV-28; SME:GH | none |
| RPT-13 | The **overdue rule** and the schedule-compliance basis are settings; the setting in force is shown beside the KPI | Must (1a) | RES 10; SME:MD; PMS-11 | none |
| RPT-14 | **Targets** are entered by the customer per KPI, site and asset class; the product shows trend and target but no benchmark claims | Must (1a) | SME:RG, MD; DEC DG2 | DG2 |

## G3. Compliance, audit and data quality

| ID | Requirement | Priority | Source | Open question |
|---|---|---|---|---|
| RPT-15 | **Compliance reports**: regulatory inspections due and overdue (WOM-50); certificate and qualification expiries; permit log; out-of-service log with return-to-service sign-offs; records on legal hold | Must (1a) | REG 482.41(b)(6), 1910.146(e)(6), 396.21; SME:WF | none |
| RPT-16 | **Pack reports** appear with their packs: lockout inspection certificates (Safety), calibration and Part 117 records (Food), leak-rate history, clocks and verification tests per appliance (HVAC and refrigerant), the vehicle file, driver reports and inspection reports (Fleet), life-safety impairments (Healthcare) | Should (with each pack) | REG (mappings); SME:WF, CL, TB | Module F |
| RPT-17 | **Audit packet**: one action bundles an asset, vehicle, permit or work order with its history, audit trail, certificates and attachments in readable and electronic form. The packet can start with a **cover sheet** built from a pack-defined list of required items, showing present, missing and expired items with dates; the cover is a list of facts and makes no compliance claim (PEN-48) | Should (1a core records; packs follow) | REG 21 CFR 11.10(b), 117.315(c); SME:WF, TB, PN | DG4 |
| RPT-18 | **Data-quality dashboard and report**: closed work orders with placeholder notes, unplanned jobs with no failure code, catch-all assets, duplicate-asset warnings, missing times, parts not issued; **percent of closed work orders meeting their level's required fields** as an adoption measure | Must (1a) | RES 8, 9; WOM-46, AST-07; SME:AR, MD | DG6 |

## G4. Dashboards, export, access

| ID | Requirement | Priority | Source | Open question |
|---|---|---|---|---|
| RPT-19 | **Role dashboards**, editable: maintenance manager, planner, technician (my day, my work, my qualifications), storeroom, safety and compliance, multi-site rollup, operations leader | Must (1a) | CMP 4/4; SME:all | DG5 |
| RPT-20 | **Operations leader page**: downtime and its cost (uses the customer's downtime cost rate, AST-29); maintenance cost against budget (uses budgets, RPT-27); compliance posture (overdue items, expiring certificates); safety events (until the Safety pack's incident log exists, this shows work orders carrying the safety flag, WOM-08); backlog trend; top bad actors; everything else is drill-down | Should (1a) | SME:RG; panel review 1 (dependencies made explicit) | DR3 |
| RPT-21 | **Monthly executive summary** generated and emailed on a schedule as PDF, with the same numbers as the dashboard | Should (1a) | SME:RG | none |
| RPT-22 | Unlimited **custom dashboards** per user, shareable by role or site | Must (1a) | CMP 3/4 (MaintainX tiers 1, 3, unlimited; Limble; Fiix); SME:MD | DG5 |
| RPT-23 | **Export** of any report or list to CSV with **all columns in one file**, and to PDF; large exports run in the background | Must (1a) | RES 1; CMP 2/4 (MaintainX, Limble CSV and PDF); SME:AR | none |
| RPT-24 | **Read-only reporting views** and the API give licensees direct access for Excel or a BI tool; BI connectors later | Must (1a views and API); L (connectors) | CMP 1/4 BI integrations (MaintainX); SME:PN; PLT-29, PLT-40 | DG3 |
| RPT-25 | **Platform operator page** in hosted mode: health, usage and storage per tenant; no tenant data (PLT-43, PLT-50) | Must (hosted) | SME:PN | DH10 |
| RPT-26 | Natural-language and AI-assisted reporting | Could (L) | CMP 1/4 (MaintainX report builder); DEC P6 | AI deferred |
| RPT-27 | **Budgets** per site, period and category (optionally per asset class) entered by the customer; budget versus actual (RPT-11) | Should (1a) | Panel review 1; SME:RG | none |

## Decisions (working defaults from the SME personas; not yet ruled)

| # | Decision | Recommended |
|---|---|---|
| DG1 | Reporting in Phase 1a | Curated standard reports plus a basic builder; advanced and natural-language later |
| DG2 | KPI governance | Every KPI shows its formula and rules; customer-set targets; no built-in benchmark claims |
| DG3 | BI access | Read-only views and the API in 1a; connectors later |
| DG4 | Audit packet | Core records in 1a; pack records with the packs |
| DG5 | Dashboards | Role defaults, editable; unlimited custom, no tiers |
| DG6 | Data-quality dashboard | In 1a |
| DG7 | Freshness | Live operational lists; cached analytics with an "as of" time |

## Counts
26 requirements (RPT-01 to 26). New SME created: Raymond Guidry (operations leader).
