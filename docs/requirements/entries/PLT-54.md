---
id: PLT-54
title: "Onboarding package (multi-kind import wizard with progress checklist; labels, class library and checklist deferred to Run 7)"
module: "Platform (PLT) - Onboarding"
priority: Should
phase: run6
slice: S5
status: Closed
resolved: 2026-11-09
resolution: "Run 6 R4, commits 6baaf00 (backend) and the R4b commit (K323-K334): built and verified red then green (R4 integration, structural, vitest, E2E run6-r4 4/4 with 0 failed requests on 16 page checks; affected chains run6-r1/r2/r3 and Run 5 green). Partial items as written in the change set section 6 and the register (no PDF; webhook push disabled by design (RS6); BI views installed mode only and organization-wide (RS8); sandbox created by the operator only (RS7); people not imported (invitations manual)). Disposition: resolved, integration and E2E verified; owed manual check: the webhook create in a real browser (K334)."
source: "Business_Requirements/cmms-business-requirements-H-platform.md:110 (PLT-54); Runs/Run6/work/grounding_B.md section 2 (RP:51), section 3 PLT-54, section 4; grounding_A.md 2.8; Addendum Run 6 D20, D18, D22; Runs/Run6/scope.md"
parent: "PLT-54 (Module H). Round R4. PARTIAL: the import wizard part only. QR and barcode label printing, the starter class library and the guided checklist of first steps are DEFERRED to Run 7 (S6 Onboarding and release hardening) by the row's own text (RP:51; scope.md)."
decisions: ["D20", "D18", "D22", "RS1"]
owner-overlap: "PLT-31 (the import side: framework, dry run, error report; the catalog page scr-imp-catalog), PLT-22 (imported flag), PLT-44 (templates), Run 5 import wizard (scr-imp-wizard, UI Standard 10.9), Run 7 onboarding polish, AIF-11 (AI import mapper, 1.1: not built)"
screens: ["scr-wiz-onboarding"]
components: ["OnboardingProgressService", "onboarding_progress (one row per organization)", "ImportService (REUSE)", "ImportOrder ordering", "wizard shell (shell/wizard)", "features/imports (import-wizard.ts REUSE)"]
---

# PLT-54 - Onboarding package

## Requirement

Source text (Module H, controlling): "**Onboarding package**: an import wizard with column mapping, dry run and error report (it uses the import side of the export and import service, PLT-31); QR and barcode label printing; a starter class library the licensee fills; a guided checklist of first steps. A time-to-first-value target is set with practitioners (vendors state 2 to 6 weeks, UpKeep, and about 3 weeks per site, MaintainX)."

**PARTIAL by the row's own phasing (D20).** Built in Run 6: a multi-kind import sequence (a wizard of seven steps) over the existing import framework and wizard shell, with a progress checklist per kind. **DEFERRED to Run 7** (the requirements plan puts "Onboarding package (CR-06), CSV import polish" in Run 7, RP:51; scope.md limits this run to the onboarding import wizard): QR/barcode label printing as an onboarding step, the starter class library, and the guided checklist of first steps. They are listed in the Gate 5 package as deferred with the reason, not as failed. The time-to-first-value target is "set in discovery" (none exists): no target is built or claimed; the screen shows progress counts only.

Differences found on disk (spec-accuracy): (1) "column mapping": the import framework matches CSV headers to the template's column names plus the template's header aliases (`Modules.Imports/ImportPlan.cs:26-27` `CheckHeader` with aliases) and the single-kind wizard has five steps (Choose template, Upload CSV, Choose mode, Dry run, Commit batch; `frontend/src/app/features/imports/import-wizard.ts:32`), with no interactive mapping screen; an interactive mapper is not built here (AIF-11 is 1.1) and is listed as PARTIAL. (2) The framework has ten templates (asset_classes, locations, assets, asset_hierarchy, meters, meter_readings, work_orders, parts, stock_levels, vendors; `system-seed.json:264-275`); there is NO users import template. D20 keeps it so: people are not imported (invitations stay manual, conservative), although PLT-31 lists "users".

Screen: scr-wiz-onboarding (route under the staff shell, proposal `/onboarding/step/:n`, lazy; menu entry under Imports and exports; UI Standard 10 rules: step indicator with Done, Current, Upcoming, Needs attention, Not needed; Back, Next, Cancel; server draft at every Next; each step has its own route; the last step is a read-only summary with Change links and one specific commit verb "Mark onboarding done"; bottom action bar at 320 px). Not a new import engine: each kind step launches the EXISTING import wizard (`imports/new?kind=...`, `imports.routes.ts`) with a return link, so one batch pipeline exists.

### Steps (7, the W1 maximum), ordered by the templates' `ImportOrder` (`AssetClassImportTemplate.cs:27` = 1, locations 2 (`LocationImportTemplate.cs:29`), assets 3 (`AssetImportTemplates.cs:28`), parts 80 (`PartImport.cs:33`), vendors 85 (`VendorImport.cs:39`))

1. Choose what you will bring (a checkbox per kind: asset classes, locations, assets, parts, vendors; an info row "People: invite users from the Users page; people are not imported" with a link). A kind left unticked makes its step "Not needed" (UI Standard 10.5; steps are not renumbered).
2. Asset classes. 3. Locations. 4. Assets (needs the class and location steps Done or Not needed). 5. Parts. 6. Vendors. Each kind step shows the template download, the required columns, the batch status and the existing wizard link; it is Done when a batch of that kind is Committed, and shows rows created and rows rejected from the batch record (never the rows).
7. Review: per-kind status and counts, what is deferred to Run 7 (labels, class library, checklist) as plain text, and the commit button "Mark onboarding done".

Order rule: step 4 (assets) warns when classes or locations are neither Done nor Not needed (the framework already refuses an unresolved class or location per row; the warning avoids a wasted dry run). Steps 2 to 6 are otherwise independent of order except the stated dependency; "Back" never discards.

### State tables

Kind step: Not started > In progress (a batch exists, not committed) > Done (batch committed) | Not needed (unticked, or "Skip this kind" with confirmation) | Needs attention (the last dry run or commit failed). Derived from `import_batch` rows of that kind (REUSE, Run 5 import tables) plus the stored skip choice.

Onboarding record: Draft > Done. One row per organization (`onboarding_progress`: organization, chosen kinds, per-kind skip, current step, state, completed_at, completed_by; mutable with row version, no DELETE grant, retained). An administrator may reset it to Draft with a reason. Only people holding `imports.view` see it, and the owner of the draft is the person who started it (UI Standard 10.4).

REUSE (confirmed paths): wizard shell `frontend/src/app/shell/wizard/` (`wizard-frame.ts`, `step-indicator.ts`, `status-tracker.ts`), `ImportService` and `IImportTemplate` (`Modules.Imports.Contracts/ImportContracts.cs:5-45`, `ImportOrder` :22, `Permission` :28), endpoints `Api/Endpoints/ImportEndpoints.cs:20-57`, `features/imports/*`, row limits from rule data (`limit.import_rows` 50000, `inventory.import` 5000, grounding_A 2.8), the Labels module `Modules.Labels` and `features/labels/label-print.ts` (asset QR labels exist from Run 1 and stay reachable from the asset screens; only the onboarding label step is deferred). NET-NEW: the seven-step hub, `onboarding_progress` (M069 or M072; Developer decides), the `kind` preselect and return link on the existing wizard, strings and the screen. Grounded by search: onboarding, "getting started", "checklist of imports": no multi-kind sequence on disk (`ImportOrder` exists on each template).

Permissions: opening needs `imports.view`; each kind step needs the template's own permission (`asset_classes.create`, `locations.create`, `assets.create`, `inventory.import`, `purchasing.import`; `PartImport.cs:55`, `VendorImport.cs:61`, `LocationImportTemplate.cs:33`, `AssetClassImportTemplate.cs:31`, `AssetImportTemplates.cs:32`) plus `imports.create`; a step the person cannot act on is shown disabled with the reason in text (UI Standard 9.4). Site scope is the framework's (a user imports only into sites they hold). Imported records are flagged imported and excluded from KPIs by default (PLT-22, RPT-08). Audit: the framework's existing import and commit events (unchanged); no onboarding event is named in D21: recommend adding `imports.onboarding.updated` and `imports.onboarding.done` (three segments, registered) before build.

## SME lens notes

AI persona lenses, not experts; no certification claim. Tags: [V] [SME] [INF] [U].

- Priya Nair [SME]: onboarding is the first time the customer's data meets the product; dry run before commit and an error file per kind are what make week one survivable [V Module H PLT-54, PLT-31].
- Marcus Delacroix [SME]: load classes and locations before assets, parts before stock; the order is the dependency order, and the product should say so [INF].
- Anil Raman [SME]: asset class and location loads decide the data quality for years; the review step should show rejected rows by kind, not hide them [INF].
- Gwendolyn Hebert [SME]: parts then vendors; opening stock levels are a separate template (`stock_levels`) left to the parts screens and not forced into the sequence [INF].
- Raymond Guidry [SME]: no time-to-first-value promise is made; the screen shows what is done [V Module H: target set in discovery].
- Roles, tenant, imports: the stricter existing rules stand (RS1).

## Acceptance

### PLT-54-AC1: Pick kinds and see the dependency order

- **Given** an administrator on step 1 of the onboarding wizard
- **When** the administrator ticks asset classes, locations, assets, parts and leaves vendors unticked
- **Then** steps 2 to 5 show Upcoming in `ImportOrder` order (classes, locations, assets, parts), step 6 shows Not needed, steps are not renumbered, the draft is saved on the server, and a refresh returns to the same step

### PLT-54-AC2: A kind step uses the existing import pipeline

- **Given** step 3 (locations) with a valid CSV
- **When** the administrator downloads the template, starts the import, runs the dry run and commits
- **Then** the batch is the framework's own `import_batch` (dry run writes nothing, commit writes in one transaction), the step becomes Done with rows created and rejected shown from the batch record, rows are flagged imported, and the framework's audit events are written

### PLT-54-AC3: Rejected rows are visible, not hidden (negative)

- **Given** an assets CSV with 3 rows naming an unknown location
- **When** the dry run reports them
- **Then** the step is Needs attention with the error file link and the rejected count 3, Next stays disabled with the reason in text until a batch is committed or the kind is marked Not needed with confirmation, and the review step later shows the rejected count per kind

### PLT-54-AC4: Dependency warning for assets

- **Given** locations and classes neither Done nor Not needed
- **When** the administrator opens step 4 (assets)
- **Then** a warning names the missing steps and offers links to them, the start button remains available (the framework rejects unresolved rows per row), and when both are Done the warning is gone

### PLT-54-AC5: People are not imported

- **Given** step 1
- **When** the administrator looks for a people or users import
- **Then** none is offered, an info row links to the Users page for invitations, and the template catalog has no users template

### PLT-54-AC6: Permission per step (negative)

- **Given** a Planner with assets.create and imports.create but without inventory.import, and a user without imports.view
- **When** the Planner opens step 5 (parts) and the other user opens the wizard
- **Then** step 5 shows its action disabled with the reason "Read only for your role. Ask an administrator to import parts", the other user is redirected with 403 from the route guard, no batch is created, and a user limited to Site A cannot import locations of Site B (the framework refuses the rows)

### PLT-54-AC7: Review and the deferred items

- **Given** all chosen kinds Done
- **When** the administrator reaches step 7
- **Then** the summary lists per kind the status, rows created and rows rejected with a Change link per step, states in plain text that label printing, the class library and the guided checklist arrive in Run 7, and the single button "Mark onboarding done" sets the record to Done with who and when

### PLT-54-AC8: Resume and cancel

- **Given** a draft at step 4 with step 2 and 3 Done
- **When** the administrator cancels, signs out and returns the next day
- **Then** the dialog offered Save draft and leave, the wizard resumes at the first step not Done, committed batches are untouched, only the owner sees the draft, and an administrator may discard it with a reason

### PLT-54-AC9: Tenant isolation and sibling regression

- **Given** organization A's onboarding record and batches, a user of organization B, and the existing `/imports/new` route
- **When** B opens A's onboarding step URL and A's user opens `/imports/new` directly
- **Then** B gets 404 and sees none of A's counts (the isolation class for `onboarding_progress` has NC1_ and NC2_ methods), the direct import wizard works exactly as in Run 5 (five steps, same routes), and the ten templates and their `ImportOrder` values are unchanged

## Out of scope here (deferred to Run 7 unless stated)

QR and barcode label printing as an onboarding step; the starter class library; the guided checklist of first steps; an interactive column-mapping screen and the AI mapper (AIF-11, 1.1); a users import; import of PM schedules (its own path, `PmScheduleImport.cs`, listed in PLT-31's catalog); time-to-first-value targets.

## Open questions

- Whether `stock_levels` should be an optional step 7 (lean: no, the sequence is at the W1 limit).
- Whether an interactive mapping step is wanted before Run 7 (lean: Run 7 polish).

## Test notes

unit: step and state derivation from batches, dependency warning. structural: no new import engine (the wizard calls `ImportService`), seven steps at most, strings in the strings file, form keys registered (MEASURED_FORMS count updated), no DELETE grant on `onboarding_progress`, migration lock entry. integration: every AC above, draft resume, batch derivation, cross-org negative control. frontend unit: step indicator states including Not needed. e2e: complete classes and locations at desktop, resume at 320 px.
