---
id: INV-08
title: "Part and bin labels, scan to open"
module: "Parts, inventory and purchasing (INV)"
priority: Must
phase: run5
slice: S4
status: Closed
resolved: 2026-11-07
source: "Runs/Run5/work/grounding_B.md section 1 row INV-08, ambiguity A1 and section 5; grounding_A.md sections 2.11, 2.12 and finding 12; docs/requirements/modules/cmms-business-requirements-D-parts-inventory-purchasing.md (INV-08); Addendum Run 5 D21, D27"
parent: "INV-08 (Module D). Round R1 (labels, resolve, print, open part); the issue action is added in R2 with INV-15. Evidence CMP 3/4, SME:RT; PR03 1.1; MOB-12."
decisions: ["Addendum D21", "Addendum D26", "Addendum D27", "Addendum D28", "A1 (online only, offline is Run 8)", "MOB-12"]
owner-overlap: "INV-15 scan to issue (R2), INV-28 count scan (R4), INV-01 part, INV-09 bin, AST label and scan (Run 1/2), INV-12 offline (Run 8)"
screens: ["scr-prt-label", "scr-prt-detail"]
components: ["part and bin label print view", "scan resolve for part and bin codes", "phone route /p/:code", "typed code entry fallback"]
---

# INV-08 - Part and bin labels, scan to open

## Requirement

Full source text: "Part QR and barcode labels; scanning opens the part or issues it. **1a:** scanning in the phone's web browser, online. **1b:** scanning and issue work offline (see INV-12)."

Run 5 scope: labels and scan lookup in R1 (open the part with stock by bin); the issue action from the scanned part to a work order is wired in R2 (INV-15, WOM-21). Offline is Run 8 and not built. Typed entry is always available as the fallback (MOB-12).

Screens: scr-prt-label (print view of part and bin labels), scr-prt-detail (Labels tab and the phone landing for a scan). Permission area: inventory (view to resolve and open; create or edit not needed to print; printing is recorded). The phone route `/p/:code` is a scan top route like `/a/:code`, lazy loaded.

REUSE (confirmed paths, grounding_A): `ICodeRenderer` with `QrSvg` and `Code128Svg` and `CodeRenderer.cs` (own Code 128 encoder) in `backend/src/Wrenchwell.Modules.Labels/` and `Labels.Contracts/LabelContracts.cs:69-76`; `LabelDocuments.Html` print-ready HTML (`Labels/LabelDocuments.cs:9`, no PDF engine, D58); `label_format` (M008:247, geometry M021) and `label_print_record` (M008:265); `GET /scan/resolve?code=` (`Api/Endpoints/LabelEndpoints.cs:38`) and the phone route `/a/:code` (`frontend/src/app/features/labels/labels.routes.ts`, `labelTopRoutes`); client QR decode `jsqr 1.4.0` in `frontend/package.json`. NET-NEW: part and bin short codes with prefixes P- and B-, unique per organisation, opaque (never the part number); the resolver extended to resolve part and bin codes; a label target kind (asset, part, bin) on label print records (exact column is the Developer's, migration M060 "label kinds"); the part and bin label layouts; the part landing view for `/p/:code`; a code entry box. The short code is generated with the same technique as asset short codes or new numbering kinds (the choice is the Developer's; if numbering kinds are used they join the CO-1 CHECK) [INF].

Decision (D21): the resolver answers a code by prefix, scoped to the caller's organisation; an unknown code, a code of another organisation, and a code the caller may not view all answer the same 404 body (no existence leak). A bin code opens the storeroom's bin with its parts and quantities. A scanned Retired part opens with a Retired banner and no issue action. Printing produces a self-contained HTML print view (QR plus Code 128 SVG, sheet or label-printer geometry from the existing formats) and records a print record. Camera decode reads QR through `jsqr`; Code 128 CAMERA decode is NOT built (no library, no new licence): the Code 128 bars are printed for hand scanners that type the code, and typed entry is the fallback. The not-walked list names a real phone camera (needs a device).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Storeroom defaults are "orchestrator default, to confirm with a practitioner". Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Rosalie Thibodeaux [SME]: a label that will not scan means a technician types the number with gloves on; the code must be short and the typed box large [V Module D SME:RT; INF for the length].
- Gwendolyn Hebert [SME]: a label must carry the human-readable part number and bin so a damaged code can still be read aloud [INF].
- Failure modes [V grounding_B1]: unreadable or damaged label (typed fallback); label collision across tenants (tenant-scoped opaque id, not the part number); scan of a retired part; scan opens the issue with no work order selected (R2); duplicate scan double issue (idempotency key, tested in R2); label printing without a PDF engine (print view).
- Spec-accuracy [V grounding_A finding 12]: `/scan/resolve` and `/a/:code` resolve only assets and badges today and need assets.view; scan resolve for parts is net-new logic over reused rendering.
- A1 [V grounding_B]: phase-assignment text says "offline"; Module D controls: online only in 1a.
- Resolver permission [U]: a user holding assets.view but not inventory.view who scans a part code gets the same 404 (no leak); a user with both may scan either.
- Camera decode of Code 128 [V grounding_A finding 12]: absent; feasible only for QR; recorded as partial.

## Acceptance

### INV-08-AC1: Print part and bin labels

- **Given** a part with a short code and a bin with a short code
- **When** a user with inventory.view opens scr-prt-label, picks a format and prints three labels for the part and one for the bin
- **Then** a print view renders each with QR, Code 128, human-readable part number, description (part) or storeroom and bin code (bin), a print record is stored with who, when, count and format, and the HTML is self-contained with no external call

### INV-08-AC2: Scan a part code opens the part

- **Given** a part label code "P-..." and a signed-in user with inventory.view
- **When** the code is resolved (camera QR decode or typed) on `/p/:code`
- **Then** the part opens with stock by bin and the five quantities (INV-10), reached from a 320 px phone browser, and the resolve is read-only and repeatable

### INV-08-AC3: Scan a bin code

- **Given** a bin label code "B-..."
- **When** it is resolved
- **Then** the bin opens with its storeroom, site and the parts it holds with quantities

### INV-08-AC4: Unknown, other-tenant and no-permission codes answer 404 (negative)

- **Given** a made-up code, a code printed by organisation B resolved by an A user, and a valid A part code resolved by an A user without inventory.view
- **When** each is resolved
- **Then** all three answer 404 with the identical body, and no timing or message difference reveals existence; asset codes still resolve as before for asset users

### INV-08-AC5: Retired part scanned

- **Given** a Retired part and its old label
- **When** the label is scanned
- **Then** the part opens with a Retired banner and its history, and no issue action or receive action is offered

### INV-08-AC6: Label carries no guessable id

- **Given** the QR and Code 128 payloads of a part and a bin
- **When** they are decoded
- **Then** they contain only the opaque short code (or a URL carrying it), never the part number, the UUID or the organisation id, and two organisations can hold parts with the same part number and different codes

### INV-08-AC7: Typed fallback

- **Given** a damaged label or a device without camera permission
- **When** the user types the code or the part number into the entry box
- **Then** a code resolves as in AC2; a part number resolves through the normal part search (not the resolver), and a typo shows "No match" without revealing other organisations' data

### INV-08-AC8: Permission to print

- **Given** a user without inventory.view
- **When** they request the label print view or a print record
- **Then** 403 and the menu does not offer it

### INV-08-AC9: Reprint is recorded, label does not break edits

- **Given** a printed label
- **When** the part description is edited or the bin code is renamed, and the label is reprinted
- **Then** the old label still resolves (the code is stable), the reprint adds a print record, and `inventory.part.updated` or `inventory.location.updated` is audited as usual

### INV-08-AC10: Idempotent retry of print record

- **Given** a print request with `X-Client-Operation-Id` K
- **When** it is retried
- **Then** one print record exists

### INV-08-AC11: Phone landing at 320 px

- **Given** a 320 px viewport
- **When** a scanned part opens
- **Then** the page has no horizontal scroll, quantities and bins are readable without zoom, the code entry box is large, and the route is lazy so the initial bundle is unchanged

## Out of scope here

Issue from a scanned part to a work order (INV-15, WOM-21, R2); count by scan (INV-28, R4); Code 128 camera decode; offline scan and issue (Run 8); PDF label sheets; label printer drivers beyond existing ZPL text.

## Open questions

- Short code generation: reuse the asset technique or add numbering kinds (CO-1 CHECK if so).
- Resolver answer for a user with assets.view only: lean 404 same body.

## Test notes

unit: code generation uniqueness per organisation, payload contains no part number. structural: resolver has no cross-organisation path, no new package (`NoEgressAndNoLicenceTests`), route lazy under the labels top routes. integration (`Run5/`): resolve part, bin, unknown, other-tenant, no-permission, retired; print record; idempotent retry. isolation: label and code tables join the ledger isolation class with negative control. frontend vitest: entry box, resolve result. E2E `run5-r1.spec.ts` desktop (print, resolve by typed code) and `@phone` (landing). Not walked: a real phone camera scan (needs a device; automated suites cannot prove it).

## Closure

Resolved in Run 5 R1 (PARTIAL by design, change set section 6): P- and B- label codes (numbering kinds part_code, bin_code), GET /inventory/scan/resolve (same 404 for unknown, other-org and out-of-site codes), label print view (QR of /p/<code> + Code 128 via ICodeRenderer, ZPL text; no PDF, no print record, K192), phone page /parts/p/:code. NOT built: Code 128 camera decode (no library; typed entry is the fallback, listed as not walked), offline scan (Run 8). Evidence: R1ScanLabelTests, run5-r1 E2E (desktop label view, @phone 320 px scan page). Disposition: resolved, live-verified on the Developer stack by E2E.
