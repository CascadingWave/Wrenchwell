---
id: REF-21
title: "One method per operating facility, locked after the first calculation"
module: "Pack C Refrigerant (REF)"
priority: Must
phase: run14
slice: "F5"
round: "R2"
status: Resolved
source: "F5 file row REF-21; grounding G2 (REF-21)"
tag: PARTIAL
decisions: ["RR8", "RR7", "RR2", "RR27", "Run 13 pack_site_setting (FL10, FL33)"]
owner-overlap: "REF-19, REF-20 (the two methods), REF-22 (method change workflow, Could, deferred), REF-25 (shadow of the other method, R3), REF-73 (permissions, R7), REF-05 (site is the operating facility, Q7)"
screens: ["Refrigerant settings (method row)", "Add refrigerant (result strip: method not chosen)"]
components: ["pack setting refrigerant.leak_rate_method (protected, lock_when_calculation_exists)", "IPackSettingLock and CalculationSettingLock", "PackSiteSettingService (seam call)", "/refrigerant/settings routes", "RefrigerantAdvisoryLocks (site)", "refrigerant.method.locked"]
---

# REF-21 - One method per operating facility, locked after the first calculation

## Requirement

The method (annualizing or rolling average) is set per site and applies to all covered appliances there. After the first calculation under a method the setting is locked.

Priority (F5 file): Must (Pack-1)

Source (F5 file): S84 84.102 "Leak rate" (the same method must be used for all appliances at an operating facility)

Open question (F5 file): What counts as an operating facility (Q7)

## Grounding

Tag: PARTIAL (the setting store is REUSE; the lock is new and small).

- Protected pack settings exist (Run 13): `app.pack_site_setting` (M213) with organization or site scope, a reasoned draft, approval by a second person (`ck_pack_site_setting_second_admin`, `PackSiteSettingService.cs`: draft, approve with the row locked FOR UPDATE, withdraw), the value in force by date (`PackSettingReads.ResolveAsync`), declared by the manifest key `pack_settings` (`PackSettingsPackHandler.cs:14`; item `{key, label, type, default, choices, protected, verb}`; the default is required by the validator, `PackManifestValidation.cs:417-439`). The service is generic; the Fleet routes are `/fleet/settings`.
- F5-REF-21-1: the lock "after the first calculation" is not in the generic table. A guard in the settings service refuses a change when any `calc_run` of the named calculations exists at the scope (`calc_run (site_id, calculation_name)`, `ix_calc_run_site_id` M084:151) with a code pointing to REF-22.
- F5-REF-21-2: the calculation name selects the method: the transaction service chooses `leak_rate_annualized` or `leak_rate_rolling` from the setting when it calls `ICalculationRunner.RunAsync`; the shadow run (R3) calls the other under a different name. No branch on the pack id in core code: the lock list is pack data on the setting item.
- F5-REF-21-3: Q7 (what is an operating facility) is mapped to "site"; recorded, not asked.

## Design

- Setting `refrigerant.leak_rate_method`, type choice (`not_chosen`, `annualizing`, `rolling_average`), default `not_chosen` (the pack never elects a method for the customer), `protected: true`, verb `refrigerant.administer`, and the new additive item key `lock_when_calculation_exists: ["leak_rate_annualized", "leak_rate_rolling"]` (validated by the manifest validator as a list of calculation names; shadow names are not listed).
- Seam: `PackSiteSettingService.DraftAsync` and `ApproveAsync` call `IPackSettingLock.CheckAsync(def, siteId, ct)` when the item carries the key; `CalculationSettingLock` (Calculations module) answers locked when any `calc_run` with a listed name exists at the site (site scope) or at any site of the organization (organization scope). Refusal: 409 `setting_locked` with a message that a method change after an acquisition is a separate workflow (REF-22, not built); own-transaction audit row `refrigerant.method.locked` (setting key, scope, the blocking run count, actor).
- Race: the approval takes the site advisory lock exclusive and re-checks; posting takes it shared before it stores the first run, so a first calculation and an approval at the same moment are serialized: exactly one of "the run is stored under the old method" or "the approval is refused".
- Resolution at posting: the method in force on the site-local today (site row, else organization row, else default). `not_chosen` stores the transaction with no run and `refrigerant.rate.not_run` (`method_not_chosen`); once a method is approved a person refreshes the appliance (spec 3.6) to store the missing runs in occurred-at order. Because the method is locked after the first run, a later change cannot mix methods in one series.
- Routes `/refrigerant/settings` over the existing service: list (`refrigerant.view`), draft (`refrigerant.administer`), approve and withdraw (a different person with `refrigerant.administer`). A non-person actor is refused with `records.regulatedaction.refused`.
- Scope rule: a site row wins over an organization row; an organization row cannot be drafted or approved once any run exists anywhere in the organization.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Colette Landry [SME]: the facility uses one method for every appliance in it; a screen that lets a tech pick the method per entry would corrupt every later rate [INF].
- Walter Fontaine [SME]: choosing the method is the owner's election, so it is a protected setting with a reason and a second person, and the lock must be visible with the reason it is locked [INF].
- Priya Nair [SME]: two people approving at once must not produce two methods; one winner, one refusal [INF].

## Acceptance

### REF-21-AC1: a second method on a site with calculated appliances is refused and points to REF-22 (source acceptance)
- **Given** Alpha, site Depot North with the approved setting `annualizing` from 2027-01-01 and a stored `leak_rate_annualized` run for appliance RTU-12 circuit A, Leo Marchetti and Imani Brooks (both `refrigerant.administer`)
- **When** Leo drafts `rolling_average` for Depot North from 2027-06-01 with the reason "Corporate standard"
- **Then** the draft is 409 `setting_locked` naming REF-22, no `pack_site_setting` row is written, one `refrigerant.method.locked` row is written in its own transaction, and the settings screen shows "locked: calculations exist at this site"

### REF-21-AC2: the method is chosen once, by two people, before any calculation
- **Given** Depot South with the default `not_chosen` and no run
- **When** Leo drafts `rolling_average` from 2027-02-01 with the reason "Site standard", Leo tries to approve his own draft, Imani approves it, and Dana Okafor then posts an addition on 2027-02-03
- **Then** Leo's own approval is 409 `approver_must_differ`, Imani's succeeds (`config.packsetting.approved`), Dana's post stores a `leak_rate_rolling` run; before the approval a post stored the row with no run and a `refrigerant.rate.not_run` row (`method_not_chosen`), and a refresh after the approval stores that run in occurred-at order

### REF-21-AC3: a draft made before the first calculation is refused at approval after it
- **Given** an unlocked site with a drafted `annualizing` method (by Leo) and no run
- **When** Dana posts the first addition (no method in force, so no run) and Imani approves the draft, and then Dana refreshes the appliance
- **Then** the approval succeeds (no run exists yet), the refresh stores `leak_rate_annualized` runs, and a second draft of `rolling_average` at the site is 409 `setting_locked`; where a run already existed when Imani approved, the approval is 409 `setting_locked` and the draft stays a draft (withdrawable)

### REF-21-AC4: a first calculation and an approval at the same moment (concurrency)
- **Given** a site with a drafted method change that would be valid only while no run exists, and a first leak-rate run about to be stored
- **When** the approval and the posting are sent concurrently
- **Then** exactly one of them wins: either the run is stored (and the approval is refused 409) or the approval is stored first (and the run uses the new method); never a run under one method with the other method also approved, and never a deadlock

### REF-21-AC5: scope rules
- **Given** an organization-scope value `annualizing` and a site-scope value `rolling_average` for Depot South (no runs at Depot South), runs existing at Depot North
- **When** Leo drafts an organization-scope change at the organization level and a site-scope change for Depot South
- **Then** the organization-scope draft is refused (runs exist at Depot North); the Depot South draft is allowed while no run exists there; the method in force at Depot South is its site row, at Depot North the organization row

### REF-21-AC6: setting, permission and non-person guards (negative)
- **Given** Dana (technician, no `refrigerant.administer`), an AI actor, an API-key actor and an import-source actor
- **When** each drafts or approves the method
- **Then** Dana is 403, the three non-person actors are 403 `regulated_action_person_only` with one `records.regulatedaction.refused` row each; no setting row changes; the shadow run names (R3) are not in the lock list, so a shadow run alone does not lock the setting (vector test of `CalculationSettingLock`)

### REF-21-AC7: replay and isolation with negative controls
- **Given** a draft request with `Idempotency-Key` K10, Tess Whitfield (Bravo) and Omar Haddad (Alpha, `refrigerant.administer` only at Depot South)
- **When** K10 is sent five times, and Tess and Omar call the list, draft and approve for Depot North's setting ids
- **Then** the five sends give one draft row and one `config.packsetting.drafted` row; Tess and Omar get 404 with the same body as an unknown id; negative controls NC1 (Leo drafts at Depot North, 201 or the lock 409 depending on the fixture) and NC2 (Leo lists settings, 200)

### REF-21-AC8: audit completeness
- **Given** the draft, approve, withdraw and lock refusal above with a failing audit writer injected one at a time
- **When** each write is attempted
- **Then** the draft, approve and withdraw writes are rolled back with their audit row; the lock refusal row is written in its own transaction even though the request is refused

## Deferred

The method change after an acquisition (REF-22, Could): the workflow that records the acquisition date, both methods' rates per appliance and the new start date is not built; the lock message names it. What counts as an operating facility beyond "site" (Q7) is a practitioner question. A database backstop for the lock is not built (the lock list is pack data); the structural test pins the only callers of the two calculation names.
