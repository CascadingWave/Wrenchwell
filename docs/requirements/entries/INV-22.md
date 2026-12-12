---
id: INV-22
title: "Vendors: contacts, terms, preferred vendor, lead time, price history, insurance certificate"
module: "Parts, inventory and purchasing (INV) - Vendors"
priority: Must
phase: run5
slice: S4
status: Closed
resolved: 2026-11-08
source: "Business_Requirements/cmms-business-requirements-D-parts-inventory-purchasing.md INV-22; Runs/Run5/work/grounding_B.md section 1 INV-22 and A8; grounding_A.md sections 2.7, 2.8, 2.15; Addendum Run 5 D14"
parent: "INV-22 (Module D). Round R3."
decisions: ["Addendum D14", "Addendum D23", "Addendum D24", "Addendum D25", "Addendum D26", "RS7", "RS8", "A8 (grounding_B)"]
owner-overlap: "PMS-22 (single expiry and reminder service), INV-01 (supplier part numbers), INV-09 (per-storeroom preferred vendor), INV-20 (lead time), INV-23 and INV-24 (warn on expired insurance), WOM-35 outside vendor (Later, separate), INV-33 (vendor import and export)"
screens: ["scr-ven-list", "scr-ven-form", "scr-ven-detail"]
components: ["VendorService", "VendorInsuranceExpiryJob (rides the PMS-22 reminder service)", "PartPriceHistory", "PurchasingEvents constants class"]
---

# INV-22 - Vendors

## Requirement

Full source text (Module D, controlling): "**Vendors**: contacts, terms, preferred vendor per part, lead time, price history, insurance certificate with expiry and an alert (through the expiry service owned by PMS-22)."

Screens: scr-ven-list (search, status filter, insurance status chip), scr-ven-form (name, terms, tax id text, contacts, insurance certificate upload and expiry, parts and prices), scr-ven-detail (contacts, certificates, parts supplied with price history, open orders). Permission area: purchasing (view, create, edit, administer; the block setting needs administer). Menu: Parts group, item Vendors.

REUSE (confirmed paths): `IFileService` and `app.file_object` for the certificate file, pattern of `work_order_attachment` (`backend/src/Wrenchwell.Modules.Files.Contracts/FilesContracts.cs`; grounding_A 2.8); the PMS-22 reminder service and `app.reminder_log` (`backend/src/Wrenchwell.Hosting/ReminderJobs.cs`; grounding_A 2.9); `INotifier` users-only notices (`backend/src/Wrenchwell.Modules.Notifications.Contracts/NotificationContracts.cs`); rule data and tenant setting mechanism (`RuleLookup`, `app.tenant_configuration`; grounding_A 2.7); the S1 pattern that org-wide objects need an all-sites grant (grounding_C S1). NET-NEW: tables `vendor`, `vendor_contact`, `part_vendor`, `part_price` (append-only), `vendor_insurance_certificate` (migration M062); the `purchasing` permission area (registered in R1); the vendor screens; the setting `purchasing.block_expired_insurance`. Grounded by search: vendor, supplier, contacts (no vendor table exists; `request_contact` is requester-only and not reusable; `asset.supplier_name` stays free text).

Decisions (Addendum D14): `vendor` (name, status Active > Inactive, payment terms, notes, tax id text); one `part_vendor` row per (part, vendor) with lead time days, minimum order quantity and a preferred flag, ONE preferred vendor per part per storeroom scope (partial unique index among live rows); `part_price` is append-only price history (part, vendor, unit price numeric(14,4) USD, effective date, source receipt line or manual); an expired certificate WARNS on requisitions and POs with a required reason plus a notification, and the setting `purchasing.block_expired_insurance` (default off) turns the warning into a block (RS7). Vendor contact addresses and phone numbers are never written to logs or audit payloads (CSE-17).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified. The only storeroom and purchasing persona is Gwendolyn Hebert (AI); every storeroom default here is "orchestrator default, to confirm with a practitioner".

- Gwendolyn Hebert [SME]: price history must come from receipts as well as manual entry, so the last paid price is the real one, not a catalogue guess [V grounding_B INV-22 failure modes].
- Gwendolyn Hebert [SME]: a vendor with open orders is deactivated, never deleted; the open orders stay receivable [INF].
- Walter Fontaine [SME]: an expired certificate of insurance is a warning with a recorded reason by default; blocking is a tenant choice, and nothing here certifies a vendor [INF].
- One expiry service [V PR03 2.4]: no second reminder engine is built; the certificate registers with PMS-22.
- Duplicate vendors (name differing by case or whitespace, same tax id) are detected at save [INF].
- Which user group may see payment terms and tax id is [U]; lean: purchasing.view sees them, no bank details are stored at all.
- Roles, audit, tenant isolation, retention, export: RS. Vendors are retained, never purged, with no user delete action (D25, RS8).

## Acceptance

### INV-22-AC1: Create a vendor with contacts and terms

- **Given** a Storeroom user with purchasing.create
- **When** they save a vendor with a name, payment terms, two contacts and a tax id
- **Then** the vendor is Active, shows in scr-ven-list, `purchasing.vendor.created` is audited with the actor kind human and no contact address in the payload, and a second vendor whose name differs only by case or spacing is refused with an inline message naming the existing vendor

### INV-22-AC2: Preferred vendor is one per part

- **Given** a part supplied by vendors V1 and V2, V1 preferred
- **When** a user marks V2 preferred
- **Then** V2 becomes the only preferred vendor for that part, V1 is unmarked in the same transaction, the change is audited with old and new values, and a direct write that would leave two preferred rows is refused by the database constraint

### INV-22-AC3: Lead time and minimum order quantity feed reorder

- **Given** a part-vendor row with lead time 14 days and minimum order quantity 12
- **When** the reorder suggestion for the part is computed (INV-20)
- **Then** the lead time used is 14 days unless a per-part override exists, and a lead time of zero or a missing preferred vendor is shown as a visible gap, not as zero

### INV-22-AC4: Price history is append-only

- **Given** a part-vendor price of 4.5000 USD
- **When** a user records 4.7500 USD with an effective date, and later a receipt line posts 4.8000 USD
- **Then** three price rows exist in order with their sources (manual, manual, receipt line), no row can be updated or deleted by the application role, and the vendor detail shows the latest price with the history beneath it

### INV-22-AC5: Insurance certificate expiry warns on a requisition and a PO

- **Given** a vendor whose certificate expired yesterday and the block setting off
- **When** a user submits a requisition or approves a purchase order naming that vendor
- **Then** the screen shows a warning, the action needs a reason of at least 5 characters, the reason is stored, `purchasing.vendor.insurance_expired` is audited once per vendor per expiry date, and storeroom and purchasing users get one in-app notification

### INV-22-AC6: Block setting refuses (negative)

- **Given** the administrator set `purchasing.block_expired_insurance` on
- **When** a user submits a requisition or approves a PO for a vendor with an expired certificate
- **Then** the action is refused with a stable error code and no state change, and turning the setting on or off is audited with the actor

### INV-22-AC7: Expiry alert rides the PMS-22 service

- **Given** a certificate expiring in 30 days
- **When** the reminder service sweep runs twice
- **Then** exactly one reminder is created per recipient per threshold (dedupe key vendor, threshold, expiry date), no second scheduler exists for vendors, and the sweep makes no outside call

### INV-22-AC8: Deactivate a vendor with open orders

- **Given** a vendor with an open PO and an open requisition
- **When** an administrator deactivates the vendor
- **Then** the vendor becomes Inactive with `purchasing.vendor.deactivated` audited, new requisitions and POs naming it are refused, the open PO can still be received, and no delete action exists

### INV-22-AC9: Isolation, site rules and roles (negative)

- **Given** a user of organization B, a user without purchasing.view, and a vendor of organization A
- **When** each requests vendor A by id or lists vendors
- **Then** the B user gets 404 with the same body as a missing vendor, the user without the verb gets 403, and listing returns only the caller's own organization

### INV-22-AC10: Idempotent create and edit

- **Given** a vendor create sent twice with the same X-Client-Operation-Id
- **When** the second request arrives
- **Then** the first result is returned, only one vendor exists, and one audit event is written

## Out of scope here

Vendor portal, vendor email and any outside call (RS4, D27); bank details and tax calculation; vendor performance reporting (RPT-12, Run 6); outside-vendor work orders (WOM-35, Later); vendor invoices (INV-25, 1.1); a second expiry service.

## Open questions

- Whether insurance expiry should block by default for hazardous or regulated work (lean: warn, setting to block, RS7).
- Whether preferred vendor is per part or per part and storeroom (lean: per part and storeroom with a part-level default, per INV-09).

## Test notes

unit: preferred-vendor uniqueness rule, price-history ordering, duplicate-name normalisation. structural: no DELETE grant on the new tables, audit event names are three segments and registered, no literal thresholds, no outbound mail call in the vendor module, migration lock entry for M062. integration: single preferred under concurrent calls, expiry warn and block paths, reminder dedupe, deactivate with open orders, cross-tenant 404, idempotent retry, isolation class with an owner-context negative control (name contains "Isolation"). e2e (desktop): create a vendor, upload a certificate, see the warning on a requisition. frontend unit: form validation and the insurance chip states.

## Closure

Resolved in Run 5 R3: vendors with contacts, payment terms, tax id (shown only with purchasing.edit), insurance certificates reminded through the PMS-22 reminder job (K220), append-only price history, one preferred vendor per part; supplier numbers stay in part_supplier_number with the vendor FK.

Evidence: Run 5 round R3 on branch feature/20261107-wrenchwell-run5 (R3 commit; red against e00159b, green R3 integration 173/173, structural 88/88, E2E run5-r3 on the Developer stack). Disposition: resolved, verified by automated tests; not yet live-verified in an orchestrator walk (Gate 5).
