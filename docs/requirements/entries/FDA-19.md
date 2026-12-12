---
id: FDA-19
title: "Cleaning and sanitizing agents: supplier assurance document with expiry and SDS link"
module: "Pack D Food (FDA)"
priority: Should
phase: run16
slice: "F2"
round: "R6"
status: Deferred
reason: "Needs a new tenant table keyed to a part (isolation class, FORCE RLS), a nightly reminder job and a notice type, a screen and tests: effort L. Part attachments have no expiry and a controlled document cannot link to a part, so the Run 15 glue cannot hold a part-keyed expiry. Stays deferred."
source: "F2 file row FDA-19 (REG 117.35(b)(1); INV-04; PMS-22; SME:GH, WF); Run 15 entry FDA-19; grounding Run 16 G4 section 7; Addendum PD30; Run 16 scope section 1 L"
tag: NET-NEW
decisions: ["PD30", "PMS-22", "INV-04", "RS-R6-3"]
owner-overlap: "FDA-20 (deferred toxic storage flag), FDA-18 (sanitation records), INV-04 (SDS attachment)"
screens: ["inventory/parts/:id (assurance documents)"]
components: ["not built"]
---

# FDA-19 - Cleaning and sanitizing agents: supplier assurance (DEFERRED)

Status: Deferred in Run 16 (optional round R6, verdict STAY DEFERRED). No code, no migration, no acceptance cases in this run.

## Requirement
A chemical item (a part with a chemical category) can hold a supplier assurance document (for example a letter of guarantee or certification) with an expiry reminder, and the SDS link (INV-04). Acceptance (F2): an expiring document raises a reminder through PMS-22; the sanitation record lists the item used. Should (Pack-2).

## What is already built (do not rebuild)
Part attachments of kind `photo`, `sds`, `other` (`Inventory/CatalogueService.cs:50, 209, 334`), the hazardous flag on a part, controlled-document review dates and reminders (`Assets/ControlledDocuments.cs`, `Hosting/ReminderJobs.cs`).

## Evidence for the deferral (re-read, G4 section 7)
- Part attachments carry no expiry; no `assurance` identifier exists in the code, SQL or content.
- A document links only to an asset, a location node or an asset class (`Assets/Documents.cs:621`, `document_link.target_kind`), never a part; its reminder is the register's own review rule, not a per-part lead time.
- The sanitation record "lists the item used" is a further link not present today.

## What would be needed (for a later run)
`app.part_assurance_document` (composite key (org_id, id), UUIDv7, FORCE RLS, no DELETE grant, isolation class with negative controls, row-version trigger) with kind, supplier, `expires_on` (the customer's own review date; the product ships no lead time), the attachment link; a nightly job with a customer-set lead and a deduplicated notice; the sanitation record link; a part screen section. Migration from the next free number.

## SME lens notes
AI persona lenses, not experts; no compliance sign-off. Sanitation lens: a letter of guarantee often has no expiry on paper, so the date is the customer's own review date [SME]. The product records and reminds; it does not verify the supplier.

The orchestrator lists the row at Gate 5 under deferred items with the reason above.
