---
id: REF-10
title: "No appliance, no addition: a minimal appliance may be created inline"
module: "Pack C Refrigerant (REF)"
priority: Must
phase: run14
slice: "F5"
round: "R1"
status: Resolved
source: "F5 file row REF-10 (S84 84.106(b); SME:CL); grounding G1 (REF-10); Run 14 Addendum RR1, RR6"
tag: PARTIAL
decisions: ["RR1", "RR6", "RR27", "RR28", "FL2"]
owner-overlap: "REF-04 (the class has no required fields), REF-07 (incomplete flag and list), REF-09 (the transaction), REF-15 (R2: issue from a cylinder with no appliance), REF-71 (R7: phone quick add), AST-07 (needs_completion, built)"
screens: ["Post a transaction (refrigerant/post, New appliance panel)", "Appliances (incomplete chip)"]
components: ["POST /refrigerant/transactions with newAppliance", "AssetService.CreateAsync quickCreate (as built)", "pack_config.action_verbs.create", "refrigerant.appliance.inline_created", "ApplianceCompletenessService"]
---

# REF-10 - No appliance, no addition: a minimal appliance may be created inline

## Requirement

**No appliance, no addition.** Posting a refrigerant addition needs an appliance record. From a cylinder issue or work order without one, the screen offers to pick or create it. A minimal appliance record (name, location, type) may be created inline in the field, flagged incomplete (REF-07), so that **recording is never blocked**: a blocked entry becomes an unrecorded addition and breaks every later rate.

Priority (F5 file): Must (Pack-1)

Source (F5 file): S84 84.106(b); SME:CL

Open question (F5 file): Tap target needs a real technician (Q14)

Acceptance (F5 file): a technician with no appliance record creates a minimal one in under three taps beyond the quantity entry (the tap target to be set with a practitioner); the incomplete flag shows on the dashboard.

## Grounding

Tag: REUSE (quick create) plus PARTIAL (entry flow).
- Asset `QuickCreate`: `tag` optional (falls back to the short code, `AssetService.cs:109-110, 173`), class and location required (`:100-101`), `needs_completion` set (`:171-174`), a `missing_field` data-quality item written (`:201`), a technician create is a quick create by default (`canEdit` check `:171`), completion later by `MarkComplete` (`:348-349, 373`). A pack class with `required_fields` refuses quick create (`:141-143`): the class ships none (REF-04).
- The parent equipment asset must exist and be live (`:127-128`); the inline record is minimal: name, location, class, parent. The Technician baseline holds `assets.create` (`TenantProvisioning.cs:59-62`).
- On create `AssetService` requires the class verb `edit_identification` for every pack class (`:154-157`); a technician must create without holding the protected-value verb: class verbs `create` and `edit_protected` (spec 2.6, REF-04).
- `AssetService.WarningsAsync` returns possible-duplicate warnings that must be acknowledged before a create (`EnsureAcknowledged`, `:~190`).
- Inline pack-record creation from an asset page is the class `asset_record_types` link; a thin composite endpoint for the field flow (create the appliance and post the record) is glue (G1 REF-10 core gap: none).

F5-REF-10-1: "under three taps" is a UI target (Q14), web first, online only in Pack-1 (P8); the offline queue contract exists (Run 8) but native screens are out of S28 limits. F5-REF-10-2: the class must declare no `required_fields`, and a test asserts quick create works. F5-REF-10-3: "posting an addition needs an appliance record" is the service rule that exactly one of `applianceId` or `newAppliance` is present (the table has a NOT NULL `appliance_asset_id`).

## Design

- `POST /refrigerant/transactions` accepts `applianceId` XOR `newAppliance {name, locationId, parentAssetId?, tag?}` (spec 4.5). `newAppliance` calls `AssetService.CreateAsync` with `quickCreate: true`, class = the class whose `PackItemCode` is `refrigerant_appliance`, in the same unit of work as the transaction; no protected attribute and no required field is sent or needed. Needs `assets.create` at the location's site and `refrigerant.create` at that site. A possible-duplicate warning stops the call before anything is written and is returned with the similar appliance so the person can pick it (or acknowledge and continue).
- The created asset is flagged `needsCompletion`, writes the existing `missing_field` data-quality item, appears on the REF-07 list with its missing items and the "Incomplete" chip, and the response says `applianceCreated: true`.
- A post with neither field: 422 `applianceId` ("Pick an appliance or add a new one"). Recording is not blocked by a missing charge, category or rule set: the transaction stores NULL charge, warning `full_charge_unknown`.
- UI: the post form has "New appliance" with three inputs (name, location, optional parent equipment); the location defaults from the work order or the scan context (R7); the form counts the fields for the human check.
- Audit: `refrigerant.appliance.inline_created` (asset id, name, location, parent, the transaction id) in the same transaction as `asset.created` and `refrigerant.transaction.posted`. Retention: the asset and the transaction as built.
- Permission: none new; the class verb `create` maps to `refrigerant.create`.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Colette Landry [SME]: a blocked entry becomes an unrecorded addition and breaks every later rate; a tech on a roof will not stop to build a record [INF].
- Walter Fontaine [SME]: the minimal record must be visibly incomplete the same day so someone owns it [INF].

## Acceptance

### REF-10-AC1: a technician with no appliance record posts and creates a minimal one in one request (source acceptance)
- **Given** equipment asset "WC-2" of class HVAC-REFRIGERATION at Plant 1 with no appliance under it, and Tomas Reyes (Technician baseline with `assets.create` and `refrigerant.create` at Plant 1)
- **When** he posts `{newAppliance: {name: "WC-2 circuit 1", locationId: Plant 1 cooler, parentAssetId: WC-2}, direction: add, enteredPounds: 4, enteredOunces: 8, refrigerantType: R-404A, performedByUserId: Tomas}`
- **Then** one asset of class `refrigerant_appliance` exists under WC-2 with `needsCompletion` true, one transaction of 4.5 lb is stored, `applianceCreated` is true, `refrigerant.appliance.inline_created`, `asset.created` and `refrigerant.transaction.posted` are written in one transaction, and the full charge is unknown with warning `full_charge_unknown`

### REF-10-AC2: the incomplete flag shows on the list and the dashboard
- **Given** the appliance of AC1
- **When** Dana Whitfield reads `GET /refrigerant/appliances?incomplete=true` and the tile `refrigerant.incomplete_appliances`
- **Then** the row lists the missing items (full charge, charge method, category, install date, rule set), `needsCompletion` is true, a `missing_field` data-quality item exists, and the tile count includes it; after Dana completes the record the row leaves the list

### REF-10-AC3: recording is never blocked, but a technician cannot set protected values inline (negative)
- **Given** Tomas and a request that also carries `newAppliance.attributes [ref_full_charge 30]`
- **When** he posts it, then posts the same request without the attribute
- **Then** the first is 403 naming `refrigerant.administer`, nothing is created (no asset, no transaction); the second is 201; an appliance post with an unknown charge, no category and no rule set is never refused for those gaps

### REF-10-AC4: all or nothing, and the duplicate warning
- **Given** an existing appliance "WC-2 circuit 1" and Tomas
- **When** he posts a `newAppliance` named "WC-2 circuit 1" again, then a `newAppliance` named "WC-2 circuit 2" with `enteredPounds` 0, then with a valid quantity
- **Then** the first is stopped with the possible-duplicate warning naming the existing appliance and nothing is written; the second is 422 `quantity_invalid` and NO asset is created (the inline create rolls back with the transaction); the third creates both

### REF-10-AC5: foreign parent, foreign location and permission (negative)
- **Given** a Bravo equipment asset, a location of Plant 2 where Tomas holds no `assets.create`, and Omar Haddad (Operator and Driver)
- **When** Tomas posts a `newAppliance` with the Bravo parent id, then with the Plant 2 location; Omar posts any `newAppliance`
- **Then** the Bravo parent answers "Choose a parent asset." with no write; the Plant 2 location answers "Choose a location in your sites."; Omar is 403 (`refrigerant.create` missing); negative controls NC1 (Tomas at Plant 1 succeeds, 201) and NC2 (a Bravo technician with a Bravo parent succeeds, 201)

### REF-10-AC6: replay five times and concurrent inline creates
- **Given** one operation id and two technicians creating a minimal appliance with the same name at the same time
- **When** the same request is sent five times; the two creates run
- **Then** the five answers give ONE asset, ONE transaction and the first body (200 after the first); of the two concurrent creates one proceeds and the other receives the possible-duplicate warning with the first appliance (no second asset unless the warning is acknowledged); with a failing audit writer neither the asset nor the transaction is written

## Deferred

The tap and field count is an owed human check with a real technician (Q14). The issue from a cylinder with no appliance (REF-15) is R2; the phone quick add that scans the appliance QR (REF-71) and the offline queue replay (REF-72) are R7 and reuse this service.
