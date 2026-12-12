---
id: FLT-57
title: "Fleet permissions per site: verbs, role templates, and a driver who keeps badge sign-in"
module: "Pack B Fleet (FLT)"
priority: Must
phase: run13
slice: "F4"
round: "R1"
status: Resolved
source: "F4 file row FLT-57 (F4-I, FG8); grounding G1 (FLT-57); CORE PLT-16, WOM-41, PLT-53"
tag: PARTIAL
decisions: ["FLD6", "FLD7", "Run 13 Addendum FL3", "Run 13 Addendum FL8", "Run 13 Addendum FL12", "Run 13 Addendum FL1", "SAF-24 (Run 12 S22)", "RS (roles, identity)"]
owner-overlap: "PLT-16 (permission per site), WOM-41 (Operator scope), PLT-53, PEN-31 (baseline role limits), SAF-24 (role templates), FLT-24 and FLT-28 and FLT-29 (DVIR submit, certify; R2), FLT-35 (periodic sign, R3), FLT-44 and FLT-48 and FLT-50 (R4)"
screens: ["Role templates (existing admin screen)", "Roles (existing, new area fleet listed)"]
components: ["AccessContracts (area fleet)", "RoleTemplatesPackHandler", "RoleTemplateService", "TenantProvisioning", "TenantBaselineUpgrades", "class pack_config.action_verbs", "BadgeService (unchanged)"]
---

# FLT-57 - Fleet permissions per site: verbs, role templates, and a driver who keeps badge sign-in

## Requirement

**Permissions.** Separate permissions per site: submit a DVIR (the operator and driver role); certify a DVIR; sign a periodic inspection report; record and clear an out-of-service order; edit vehicle identification and ownership; dispose a vehicle; manage qualification records; produce the vehicle file packet. Extension point: PLT-16, WOM-41 (**CORE GAP FG8**: operator role scope still "to be confirmed").

Priority (F4 file): Must (Pack-1)

Source (F4 file): CORE PLT-16, WOM-41, PLT-53

Open question (F4 file): Operator scope to be confirmed with a practitioner

## Grounding

Tag: PARTIAL. REUSE: per-site role assignment, manifest role templates instantiated per person and site, `restrict_to_templates` per record type, `pack_records` verbs, existing verbs for qualification and packet export. NET-NEW (Round 1 glue): a `fleet` area with existing verb words for the actions that today share `assets.edit`, the class action-verb mapping, the Fleet role templates, and tests that the baseline driver is unchanged.

- Verbs by area: `pack_records` view, create, edit, sign, administer, approve (`AccessContracts.cs:214`); `retention` acknowledge_floor (`:215-216`); `assets` has the eight classic verbs (`AreaActions.Of` falls back, `:222`).
- Per record type restriction: `restrict_to_templates` checked at create (`PackRecordService.cs:118-119`, `EnsureTemplateAsync`); per status `requires_verb` only `approve` (`PackManifestValidation.cs:408`).
- Role templates: `RoleTemplateService.InstantiateAsync` `Access/RoleTemplates.cs:45-80` (grants must exist in the catalog; one instance per template, person and site; `IGrantCeiling`; reason 3 to 500 characters); `app.role.template_code` (M117:34).
- Operator and Driver baseline grants: `TenantProvisioning.cs:76-78` assets.view, meters.view and create, requests.view and create, comments.view, checklists.execute; no `pack_records.*`; PEN-31 AC4 forbids administer or export on it (`UserAndRoleServices.cs:452-458`).
- Badge sign-in only for users whose every role is the baseline role (`BadgeService.cs:335-345`); a template instance is another role, so a driver given a template loses badge sign-in.
- Dispose, retire, flags, status (out of service), couplings all `assets.edit` (`AssetEndpoints.cs:64-65,72-77`, `R6Endpoints.cs:27-37`). Not found by a `fleet` area or verb.

F4- findings:
- F4-FLT-57-1: eight "separate permissions" map to existing verbs unless a new area is added: DVIR submit and driver review use `checklists.execute` through Fleet routes (FL8, built in R2); certify = `pack_records.approve`; periodic sign = `pack_records.sign`; out-of-service record and clear, identification and ownership edit, dispose all share `assets.edit` today; qualifications use the classic verbs; packet uses the export verb.
- F4-FLT-57-2: FG8 "operator scope to be confirmed": the code answer today is five grants and no DVIR submit. FL8 keeps the baseline and gives submit through `checklists.execute` routes, so badge sign-in keeps working.
- F4-FLT-57-3: FLT-24 (badge login) and this row conflict through `BadgeService.cs:342` unless the DVIR right stays on the baseline role itself; FL8 resolves it that way.
- F4-FLT-57-4: a supervisor PIN reset is not granted (FL8, ruling for Scott); PIN reset stays `users.administer`.

## Design

- New permission area `fleet` with existing verb words only (no CHECK widening; the five places of the conventions: `Areas` and `AreaActions.Own`, seed `permission_areas`, `area_actions`, `sensitive_actions`, `TenantProvisioning` areas and grants, frontend `needs('fleet.verb')`, and `TenantBaselineUpgrades` for existing organizations): `fleet.view`, `fleet.edit` (edit vehicle identification and ownership), `fleet.create` (record an out-of-service order, R4), `fleet.approve` (dispose a vehicle; clear an out-of-service order, R4), `fleet.administer` (pack settings and role template instances for fleet), `fleet.export` is NOT added (the packet uses the existing export verb of its area, R4). `approve`, `administer` and `export` are already sensitive words.
- Class mapping: `pack_config.action_verbs` = `{edit_identification: "fleet.edit", dispose: "fleet.approve"}`; `AssetService` requires the mapped verb at the asset's site in addition to `assets.edit` for assets of a class that carries the mapping. Other classes are unchanged. Not done by branching on the pack id.
- Role templates (manifest `role_templates`, each grants existing verbs only; instantiated per person and site by `roles.administer`; one instance per template, person and site): `fleet_vehicle_editor` (assets.view, assets.edit, fleet.view, fleet.edit), `fleet_disposer` (assets.view, assets.edit, fleet.view, fleet.approve), `fleet_dvir_certifier` (pack_records.view, pack_records.approve, fleet.view; restricted to the certification record type in R2), `fleet_periodic_inspector` (pack_records.view, create, sign; restricted to the periodic report type in R3), `fleet_oos_recorder` (fleet.view, fleet.create, fleet.approve; R4), `fleet_qualification_manager` (qualification verbs as built), `fleet_packet_producer` (export verb of the packet area, R4). R1 ships the catalog and the first two fully; the others carry their grants and their record-type restriction arrives with the record type.
- The baseline Operator and Driver role is not changed: no `fleet.*` and no `pack_records.*`; a structural test pins the baseline grant list. Badge sign-in is unchanged.
- Audit: existing `access.roletemplate.instantiated` (payload: template code, person, site, reason, granted verbs); permission denials as built. Retention: none new. RS: roles (per-site verbs, grant ceiling, no new verb word), identity (badge unchanged, PIN reset unchanged).
- Screens: Role templates (existing) lists the Fleet templates only where the pack is on at the site; Roles screen lists area `fleet`.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Rosalie Thibodeaux [SME]: the driver on a shared tablet must stay a one-tap badge sign-in; any role change that breaks it will be reversed in the field within a week [INF, U].
- Priya Nair [SME]: separating dispose from edit is a real control, but only if the check is on the service and per site; a route-level check alone leaves the API open [INF].

## Acceptance

### FLT-57-AC1: separate verbs per site (source acceptance)
- **Given** organization Alpha, sites Depot North and Depot South, pack on at both, Dana Whitfield with `roles.administer`, and Hannah Pruitt
- **When** on 2027-02-01 Dana instantiates `fleet_vehicle_editor` for Hannah at Depot North only with reason "Fleet clerk at North", and Hannah edits the serial number of T-101 (Depot North), then of T-301 (Depot South), then disposes T-101
- **Then** the first edit is 200 (and writes `assets.vehicle.identification_changed`), the Depot South edit is 404 (no role there), the dispose is 403 (`fleet.approve` not held); `access.roletemplate.instantiated` carries template, person, site, reason and the granted verbs

### FLT-57-AC2: the baseline driver is unchanged and keeps badge sign-in
- **Given** Omar Haddad on the baseline Operator and Driver role at Depot North and the same baseline grants as before this run
- **When** he signs in with his badge, reads vehicle T-101, tries to edit its serial number, to dispose it and to create a pack record directly
- **Then** badge sign-in succeeds, the read is 200, the three attempts are 403, the baseline grant list holds no `fleet.*` and no `pack_records.*` (structural test), and PIN reset still needs `users.administer`

### FLT-57-AC3: grant ceiling and one instance per person, site and template (negative, concurrency)
- **Given** Dana holds `fleet.edit` but not `fleet.approve`, and `fleet_disposer` exists
- **When** Dana instantiates `fleet_disposer` for Luis Ortega, and two administrators instantiate `fleet_vehicle_editor` for Hannah at Depot North at the same time
- **Then** the first is refused by the grant ceiling (403, names the verb she cannot grant); of the two instantiations one succeeds and the other is 409 `template_instance_exists`

### FLT-57-AC4: templates are data and only where the pack is on
- **Given** the pack on at Depot North and off at Depot South
- **When** Dana lists templates for each site and instantiates `fleet_vehicle_editor` at Depot South
- **Then** the Fleet templates list at Depot North only, the Depot South instantiation is 422 `pack_not_active`, and every template's grants name only existing verbs (a template naming a missing verb fails the load with file and path)

### FLT-57-AC5: isolation with negative control
- **Given** Alpha's role template instance for Hannah and an administrator of organization Bravo
- **When** Bravo's administrator lists Alpha's instances and instantiates a template for Alpha's user id
- **Then** the list shows only Bravo rows and the instantiation answers 404 with the unknown-user body; an Alpha user at Depot South gets the same 404 for Depot North's instance; negative control NC1 (Dana lists, sees her instances) and NC2 (Dana instantiates, 201)

### FLT-57-AC6: existing organizations get the area, audit in the same transaction
- **Given** an organization created before this run and a failing audit writer
- **When** `TenantBaselineUpgrades` runs, and then Dana instantiates a template with the failing writer
- **Then** its Administrator role gains the `fleet.*` verbs, the Operator and Driver role gains nothing (negative control), the upgrade is idempotent on a second run, and with the failing writer no role instance remains

## Deferred

DVIR submit, view hold, view last and acknowledge by the driver, with PIN re-authentication, are FLT-24 and FLT-31 (R2) through `checklists.execute` Fleet routes; certification verbs and separation are FLT-28 and FLT-29 (R2); periodic sign FLT-35 (R3); out-of-service record and clear, qualification management and packet production FLT-44, FLT-48 and FLT-50 (R4). A supervisor PIN reset is not granted (FL8, recorded as a ruling for Scott). Practitioner confirmation of the driver scope (FG8) is an owed human check.
