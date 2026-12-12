# Wrenchwell: Business Requirements (Draft v0.1) - Module D: Parts, Inventory and Purchasing

**Companion to** Modules A to C. Source tags: **CMP n/4** (vendor pages, `cmms-competitor-landscape.md`), **RES n** (research file), **REG** (a collected regulation; `Regulations\analysis\`), **SME:xx** (AI persona opinion, session 05), **INF** (inferred), **DEC** (decision register). All priorities are proposals. Not legal advice. USD only; no general-ledger posting in version one.

## D1. Parts master (INV)

| ID | Requirement | Priority | Source | Open question |
|---|---|---|---|---|
| INV-01 | A **parts master**: part number, description, manufacturer, supplier part numbers, category, unit of measure with conversions, cost, photo, documents, shelf life or expiry, custom fields Quantities are exact decimals with a declared scale, never binary floating point; unit conversions use exact factors held as data (PEN-08). (Amended by AM-17, Run 9.) | Must | CMP 4/4; SME:GH | none |
| INV-02 | **Alternates and substitutes** per part, with an approval flag | Should | SME:GH | DD6 |
| INV-03 | **Suitability flag by asset class**: a part may be used only on classes it is approved for; substituting an unapproved part on process-critical equipment needs a recorded approval | Should | REG 1910.119(j)(6)(iii); SME:WF | DD6; pack |
| INV-04 | **Hazardous flag with a linked safety data sheet**, viewable offline at the point of work | Should | REG 1910.1200(g)(8); SAF-08; SME:WF | none |
| INV-05 | **Food-grade flag** for lubricants and food-contact materials | Could in the core; **Should when the Food pack is on** (AM-18; the attribute and its check are built by PEN-46) | REG 117.40(a)(2); INF | Food pack |
| INV-06 | Parts link to the equipment model or asset through a **bill of materials**; the work order shows the parts | Should | CMP 2/4; AST-20; SME:AR | none |
| INV-07 | Part criticality (A, B, C) that drives stocking and cycle-count frequency | Should | SME:GH, AR | none |
| INV-08 | Part QR and barcode labels; scanning opens the part or issues it, offline | Must | CMP 3/4; SME:RT | none |

## D2. Storerooms, quantities, transactions

| ID | Requirement | Priority | Source | Open question |
|---|---|---|---|---|
| INV-09 | Multiple **storerooms** per site, **bins** within a storeroom, quantity per bin | Must | CMP 3/4 (multi-location); SME:GH | none |
| INV-10 | Quantities: **on hand, reserved, available, on order, in transit** | Must | CMP stated by UpKeep; SME:GH | none |
| INV-11 | Quantity changes only through **transactions**: receive, reserve, issue, return, scrap, adjust, transfer, count. Each records who, when, work order and asset; adjustments need a reason; no direct quantity edit A pack can add transaction types beyond this list (for example add to appliance, recover from appliance), each with a reversal rule; a reversal is a new linked transaction, never an edit; the core rules above stay (PEN-18). (Amended by AM-17, Run 9.) | Must | SME:GH, WF, AR; D10 | none |
| INV-12 | **Negative stock is blocked** by default; a permitted override needs a reason and is reported | Must | SME:GH, RT | DD1 |
| INV-13 | **Transfers** between bins, storerooms and sites, with an in-transit state | Should | CMP 3/4; SME:GH | none |
| INV-14 | Costing: **average cost** by default, FIFO as a setting; cost taken at issue and posted to the work order; no accounting entries | Should | CMP 1/4 FIFO (Fiix); SME:GH | DD2 |

## D3. Using parts on work orders

| ID | Requirement | Priority | Source | Open question |
|---|---|---|---|---|
| INV-15 | Parts are **reserved at planning**, issued at execution by scan, returned if unused; cancelling the work order releases reservations | Must | CMP 4/4; SME:GH, RT; WOM-21 | none |
| INV-16 | **Availability check** on the work order and on the schedule: parts available now, on order with date, or missing (feeds the readiness flag PLN-06) | Should | CMP 1/4 (MaintainX); SME:GH, MD | none |
| INV-17 | A part not in the catalogue can be added once to a work order and is flagged for review (WOM-22) | Should | SME:GH | none |
| INV-18 | **Direct purchase** of a non-stock part for one work order; cost goes straight to the work order | Should | SME:GH | DD7 |
| INV-19 | **Parts kits** attached to PM templates; a parts forecast for upcoming PMs (PMS-17) | Should | CMP 1/4 (Fiix); SME:MD, GH | none |

## D4. Reorder and purchasing

| ID | Requirement | Priority | Source | Open question |
|---|---|---|---|---|
| INV-20 | **Minimum and maximum**, reorder point from lead time and usage, low-stock alert, and an automatic **draft purchase request** | Must | CMP 4/4 (reorder points or alerts); SME:GH | none |
| INV-21 | **Stale-part threshold**: flag parts with no movement for a set period | Could | CMP 1/4 (Limble) | none |
| INV-22 | **Vendors**: contacts, terms, preferred vendor per part, lead time, price history, insurance certificate with expiry and an alert | Must | CMP 2/4 (Fiix, Limble) | none |
| INV-23 | **Requisition and approval**: rule-based approval by amount or category; approver can change or reject; history kept | Should | CMP 3/4 (Fiix, MaintainX, Limble); SME:GH | DD3 |
| INV-24 | **Purchase orders**: created from requisitions, sent as PDF and email, linked to work orders, with partial receipts and receipt records. USD only; tax as a line amount | Must | CMP 4/4 | DD3 |
| INV-25 | **Vendor invoices** recorded against a purchase order (light); three-way matching and payment stay in the customer's accounting or ERP system | Should | CMP 1/4 (Limble bills); SME:GH | DD3; ERP in Module H |
| INV-26 | RFQ (request for quotation) to several vendors | Could | CMP 1/4 (Fiix) | later |
| INV-27 | **Bulk reorder** of low-stock parts to a preferred vendor | Could | CMP 1/4 (Limble) | none |

## D5. Counts, tools, instruments, regulated stock

| ID | Requirement | Priority | Source | Open question |
|---|---|---|---|---|
| INV-28 | **Cycle counts** by class (A, B, C) on a schedule, by scan on the phone, with blind counts and a variance report that needs approval before adjustment | Should | CMP 3/4; SME:GH | DD4 |
| INV-29 | **Tool check-out and check-in** with due-back date and condition | Could | CMP 1/4 (Fiix); SME:GH | DD5 |
| INV-30 | **Measuring instruments** carry a calibration due date and calibration records with actual values (FDA-24 to FDA-33, Food pack) | Should | REG Part 117 verification and records; SME:GH, AR | none |
| INV-31 | **Refrigerant cylinders** are stock; every addition or removal is a transaction tied to an appliance (REF-09, REF-15) | Should (HVAC pack) | REG 82.157(b), 82.166(k); SME:CL | HVAC pack |
| INV-32 | **Lockout devices and safety-critical spares** can be a separate stock type with tighter control | Could (Safety pack) | REG 1910.147(c)(5); SME:GH, WF | Safety pack |
| INV-33 | CSV import and export of parts, stock levels and vendors with validation | Must | CMP 4/4 (data import); RES 6 | none |
| INV-34 | **Repairable and rotable spares**: statuses such as sent for repair, at vendor and returned, with cost and turnaround recorded; ties to rotating asset transfers (AST-17) | Could | Panel review 1; SME:GH | none |

## Decisions (working defaults from the SME personas; not yet ruled)

| # | Decision | Recommended |
|---|---|---|
| DD1 | Negative stock | Blocked by default; permitted override with a reason, reported |
| DD2 | Costing method | Average by default; FIFO as a setting |
| DD3 | Purchasing depth in Phase 1 | Requisition, approval, purchase order, receipt, light vendor invoices; three-way match and payment through ERP later |
| DD4 | Cycle counts in Phase 1 | Yes, on mobile |
| DD5 | Tool crib | Could; instrument calibration dates in the core |
| DD6 | Part suitability and substitution | Suitability flag by asset class; substitution needs an approved alternate or a recorded approval |
| DD7 | Direct purchase of non-stock parts | Yes |

## Counts
33 requirements (INV-01 to 33). New SME needed: none (Gwendolyn covers this module).
