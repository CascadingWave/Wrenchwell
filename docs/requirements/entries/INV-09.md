---
id: INV-09
title: "Storerooms and bins"
module: "Parts, inventory and purchasing (INV)"
priority: Must
phase: run5
slice: S4
status: Closed
resolved: 2026-11-07
source: "Runs/Run5/work/grounding_B.md section 1 row INV-09; grounding_A.md sections 2.1, 2.2, 2.14; docs/requirements/modules/cmms-business-requirements-D-parts-inventory-purchasing.md (INV-09); Addendum Run 5 D4, D23, D26"
parent: "INV-09 (Module D). Round R1. Evidence CMP 3/4, SME:GH, PR03 5.3."
decisions: ["Addendum D1", "Addendum D4", "Addendum D6", "Addendum D15", "Addendum D23", "Addendum D26", "RS (site scope, out-of-site 404)"]
owner-overlap: "INV-01 master scope split, INV-10 quantities per bin, INV-11 ledger, INV-13 transfers (R2), INV-20 min/max and reorder (R3), INV-22 preferred vendor (R3), site hierarchy (S1 locations)"
screens: ["scr-stk-rooms"]
components: ["storeroom and bin list with tree", "storeroom form", "bin form", "per-storeroom part settings table"]
---

# INV-09 - Storerooms and bins

## Requirement

Full source text: "Multiple **storerooms** per site, **bins** within a storeroom, quantity per bin. **Per-storeroom attributes:** min and max, cost, lead time and preferred vendor (PR03 5.3)."

Screens: scr-stk-rooms (storerooms and bins list with an in-page form for each; per-storeroom settings table for min, max, lead time and preferred vendor). Permission area: inventory (view; create and edit for storerooms, bins and settings; administer is not required). Site scope: a storeroom belongs to one site; every storeroom, bin and balance is visible only to users with inventory.view at that site; an out-of-site record answers 404 (D4, RS).

REUSE (confirmed paths, grounding_A): site model `app.site` over `app.location_node` (`M003`, site is a root node), site scoping `app.site_scope` and `HasForSite(area, action, siteId)` in `EffectiveAccess`; the status idiom `active|closed` of `location_node`; FORCE RLS, composite keys and grant idiom (`M039`); the list and form conventions (`frontend/src/app/features/projects/`). NET-NEW: table stock_location (kind storeroom or bin; own table, NOT a location_node subtype, so the asset tree stays untouched, D4), a per-part-per-storeroom settings row (logical name part_storeroom_setting; holds min, max, lead time days override, preferred vendor reference (nullable until INV-22, R3); the Addendum lists the attributes in D2, D6, D15 but does not name this table [INF]), the screen, migration M059.

State table, stock location (Active > Closed): Active to Closed (inventory.edit; guard: no balance other than zero in this location or in any bin under a storeroom being closed). There is no reopen in the registry (open question). Events: `inventory.location.created`, `inventory.location.updated`, `inventory.location.closed`.

Decision (D4): kind storeroom belongs to a SITE; kind bin belongs to a storeroom with a code unique per storeroom (case-insensitive, trimmed). A part may sit in several bins and in several storerooms. Quantity per bin is the ledger-derived balance (INV-10, INV-11). A closed location refuses receipts, issues, reservations and incoming transfers; a closed location holding stock is refused (cannot close). Per-storeroom min and max satisfy min <= max (both optional; max below min refused). Cost is NOT per storeroom: it stays one organisation-wide moving average (Addendum D6; the Module D wording differs and the difference is listed in INV-01).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Storeroom defaults are "orchestrator default, to confirm with a practitioner". Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Gwendolyn Hebert [SME]: the parts list must say which bin and which site holds the part [V persona communication style]; a bin with stock is retired only after it is emptied, never deleted [V grounding_B1 failure modes].
- Gwendolyn Hebert [SME]: min and max are per storeroom, not per tenant: a part at a plant storeroom and a satellite store has different levels [V Module D PR03 5.3].
- Rosalie Thibodeaux [SME]: bin codes must be typeable and scannable on a phone: short, no spaces [INF].
- Emptying a bin before closing in R1 has no transfer (INV-13 is R2). Lean: the closing guard lists balances and the user empties by adjust or scrap with a reason; the transfer path arrives in R2 [INF].
- Whether a closed location can be reopened [U]: lean no, create a new bin with the same code only after closing (the unique code is among Active locations).
- Org-wide versus site-wide objects (grounding_C lesson S1): a storeroom is a site object and needs the grant at its own site; the part master stays organisation-wide [INF].
- Roles and tenant isolation: RS.

## Acceptance

### INV-09-AC1: Create storerooms and bins

- **Given** a user with inventory.create at site S
- **When** they create storeroom "Main store" under S and bins "A-01" and "A-02" under it
- **Then** both bins are listed under the storeroom with a quantity column per part, each creation audits `inventory.location.created`, and the storeroom's site is S

### INV-09-AC2: Several storerooms per site, several bins per part

- **Given** site S with storerooms "Main store" and "Tool crib", and a part with stock in two bins of "Main store" and one bin of "Tool crib"
- **When** the user opens scr-prt-detail for the part
- **Then** stock by bin shows three rows grouped by storeroom with a total, and nothing is summed across sites the caller cannot see

### INV-09-AC3: Bin code unique per storeroom (negative)

- **Given** a bin "A-01" in "Main store"
- **When** a user creates "a-01 " in the same storeroom, and then "A-01" in "Tool crib"
- **Then** the first is refused with an inline error on the code field; the second succeeds (unique per storeroom only)

### INV-09-AC4: Close a bin with stock refused (negative)

- **Given** a bin holding 5 of a part
- **When** a user closes the bin, or closes the storeroom above it
- **Then** the server answers 409 `location_has_stock` with the part numbers and quantities, nothing is closed, and no event is written

### INV-09-AC5: Close an empty location

- **Given** a bin whose every balance is zero
- **When** a user with inventory.edit closes it
- **Then** its state is Closed, receipts and issues against it are refused (409 `location_closed`), its ledger history remains visible, and `inventory.location.closed` is audited with the actor; closing a storeroom closes its empty bins in the same transaction

### INV-09-AC6: Per-storeroom min, max, lead time, preferred vendor

- **Given** a part and a storeroom
- **When** the user sets min 5, max 20, lead time 7 days, and then tries max 3
- **Then** the first save is stored per part and storeroom (`inventory.part.updated` audited with the storeroom), the second is refused with an inline error (max below min), the settings differ between storerooms, and the preferred vendor field is present but stays empty until vendors exist (INV-22)

### INV-09-AC7: Site scope and out-of-site 404 (negative)

- **Given** a user with inventory.view at site S1 only, and a storeroom at site S2
- **When** the user requests the S2 storeroom, one of its bins, or its balances by id, or opens a link to it
- **Then** every answer is 404 with the same body as a missing record, the lists omit it, and the Parts menu items offered match the grants (no item whose API answers 403)

### INV-09-AC8: Cross-tenant isolation (negative)

- **Given** a storeroom in organisation A and a user of organisation B
- **When** B requests it, posts a bin under it, or sets a setting on it
- **Then** 404 with the same body as a missing record, B's lists never contain it, and an owner-context negative control proves the isolation test is not blind

### INV-09-AC9: Permission denied (negative)

- **Given** a user with inventory.view and no create or edit
- **When** they post a storeroom, a bin or a setting
- **Then** the answer is 403 and nothing changes

### INV-09-AC10: Idempotent retry

- **Given** a bin create with `X-Client-Operation-Id` K
- **When** it is retried
- **Then** one bin and one audit event exist

### INV-09-AC11: Rename and update audited

- **Given** a storeroom
- **When** its name or description is edited
- **Then** `inventory.location.updated` records old and new values; a bin code that carries stock is edited only if no printed label depends on it, otherwise the edit is refused with `code_in_use_on_label` [INF, INV-08 labels carry an opaque short code, so a bin code edit does not break a label; lean: allow, audit]

### INV-09-AC12: Phone layout at 320 px

- **Given** a 320 px viewport
- **When** a storeroom user opens scr-stk-rooms
- **Then** the tree collapses to a list of cards, bin codes are large tap targets, and the forms scroll without horizontal overflow

## Out of scope here

Transfers between bins and storerooms (INV-13, R2); min/max reorder computation and drafts (INV-20, R3); preferred vendor values (INV-22, R3); reopening a closed location; tool crib (INV-21..INV-29 not in the 24 rows).

## Open questions

- Reopen of a closed location: lean none; create a new bin.
- Bin code edit while stock exists: lean allow, audited (labels use an opaque code).
- Default storeroom of a site for issue (D11): a flag on the storeroom versus first created; decided with INV-15 in R2.

## Test notes

unit: bin code normalisation, min <= max. structural: stock_location carries org_id, FORCE RLS, no DELETE grant, kind CHECK, unique index among Active, composite FK from bin to storeroom, catalog entry in `SchemaCatalogExtras`. integration (`Run5/`): create, duplicate code, close guard, closed-location refusal, per-storeroom settings, 403, 404 (out-of-site and cross-tenant), idempotent retry. isolation: class with "Isolation" in its name and negative control (NC1, NC2). frontend vitest: tree and form specs. E2E `run5-r1.spec.ts` desktop and `@phone`.

## Closure

Resolved in Run 5 R1: storerooms (per site) and bins (per storeroom) in app.stock_location, MAIN bin on create, site-scoped create/edit/close (404 outside the caller sites), close refused with stock or open reservations, never reopened (A6); Storeroom baseline gains sites.view (K203). Evidence: R1LocationTests, R1IsolationTests, run5-r1 E2E (Storeroom user creates a storeroom through the UI). Disposition: resolved, live-verified on the Developer stack by E2E.
