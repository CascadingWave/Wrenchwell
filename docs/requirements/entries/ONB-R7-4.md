---
id: ONB-R7-4
title: "Guided first-steps checklist on Home for the administrator (live facts, nothing stored)"
module: "Platform onboarding; Reporting (Home)"
priority: Should
phase: run7
slice: S6
status: Resolved
source: "Business_Requirements PLT-54 ('a guided checklist of first steps'); CR-06; Run 6 PLT-54 deferral; grounding_B.md ONB-R7-4; code frontend features/reports/home-switch.ts, Modules.Reporting/DashboardService.cs:132, Modules.Imports/OnboardingService.cs:34-170, Api/Endpoints/PlatformR4Endpoints.cs:55"
parent: "PLT-54 (Run 6 partial; the import sequence exists). Round R3 (onboarding)."
decisions: ["RB-14", "RB-15", "A10"]
owner-overlap: "PLT-54 onboarding sequence (Run 6), RPT-19 Home dashboards, ONB-R7-1, -2, -3 (steps link to them)"
screens: ["scr-rpt-home"]
components: ["FirstStepsService (new read model, Modules.Imports)", "GET /onboarding/first-steps (new)", "HomeDashboard card (REUSE page, new section)", "OnboardingService (REUSE, state of import_sequence)"]
---

# ONB-R7-4 - First-steps checklist on Home

## Requirement

The Run 6 onboarding sequence tracks IMPORT batches. A new administrator also needs the whole first-week list: a site, classes, locations, assets, labels, people, a PM schedule, mail, and the import sequence. Nothing like it exists (not found by first steps, getting started, checklist on Home; `features/checklists/` is work-order checklists). Progress comes from LIVE FACTS computed on read, plus the Run 6 sequence state; nothing new is stored (no dismissal, RB-14).

**REUSE (confirmed):** Home page `home-switch.ts` and `HomeDashboard`, onboarding state (`OnboardingService.GetAsync`), the entity sets (`LocationNode`, `AssetClass`, `Asset`, `AppUser`, `PmSchedule`, `Notifier.MailConfiguredAsync`, audit rows for label events), the onboarding page as a link target, existing `imports.administer`.
**NET-NEW:** `FirstStepsService`, route `GET /onboarding/first-steps` returning the model of spec 5.2 (nine steps with `state` done, todo or blocked, a count, a link, `needs`), a "First steps" card in `HomeDashboard`. No table, no migration.

Steps and their facts (done when): `site` a site exists; `classes` at least one class; `locations` at least one location below a site; `assets` at least one asset; `labels` at least one asset or part or location label printed (audit event or print record); `people` at least one invited or active user besides the first administrator; `schedules` one active PM schedule; `mail` mail configured; `import_sequence` the Run 6 sequence is Done. A step is `blocked` with `needs` when the caller lacks the verb to act on it (for example no `assets.create`). The card shows "n of 9 done", each row links to its screen (Users or users import, class list with the library, onboarding page, label pages), hides itself when all are done and when the caller is not an all-sites `imports.administer`.

## SME lens notes

AI persona lenses, not experts. Tags: [V] [SME] [INF] [U].
- Priya Nair [SME]: the first administrator should see what to do next without reading the manual; facts, not ticks, so it cannot be gamed or fall out of date [INF].
- Raymond Guidry [SME]: no time-to-first-value promise (target set with practitioners); the card shows what is done [V PLT-54].
- The nine steps and their thresholds are an orchestrator default [U].

## Acceptance

### ONB-R7-4-AC1: Red test, facts decide the state
- **Given** an organization with one site, no classes, ten assets, no label printed, one invited user, mail configured and no sequence
- **When** the all-sites administrator calls `GET /onboarding/first-steps`
- **Then** `site`, `assets`, `people`, `mail` are done, `classes`, `locations`, `labels`, `schedules`, `import_sequence` are todo, each carries its link and count, "4 of 9" is the card text, and the response stores nothing (row counts of every table unchanged) (`R7FirstStepsTests`)

### ONB-R7-4-AC2: State follows the data, not a click
- **Given** the response above
- **When** a class is added from the library (ONB-R7-2), a label is printed (ONB-R7-3) and the Run 6 sequence is completed
- **Then** `classes`, `labels` and `import_sequence` turn done on the next read and the card shows 7 of 9; deleting nothing is needed and no row records the change

### ONB-R7-4-AC3: Only the all-sites administrator (negative)
- **Given** a Planner, a Site A administrator holding `imports.administer` on Site A only, and an all-sites administrator
- **When** each opens Home and the route is called directly
- **Then** the all-sites administrator sees the card; the other two get 403 from the route, the card is absent, no counts appear anywhere in their Home, and the Home dashboard tiles are unchanged for all three

### ONB-R7-4-AC4: Blocked step names the missing verb
- **Given** an administrator without `schedules`' verb `scheduling.create` (a customised role)
- **When** the card loads
- **Then** the `schedules` step is blocked with the text "Needs scheduling create" and no link, other steps are unaffected

### ONB-R7-4-AC5: Card disappears when complete and never blocks Home
- **Given** all nine steps done, then a failing first-steps route
- **When** Home loads
- **Then** the card is absent when complete, and a 500 or timeout from the route leaves Home tiles working with no error banner for the card (the card fails quietly with a retry link inside the card only)

### ONB-R7-4-AC6: Isolation (negative)
- **Given** organization A with 10 assets and organization B with none, a user of B
- **When** B's administrator calls the route
- **Then** B sees `assets` todo with count 0, no A count or id appears, and the isolation test lists the route's read sets with a failing negative control

### ONB-R7-4-AC7: Bundle and structure
- **Given** the production build
- **When** the build budget check and the structural test run
- **Then** the initial bundle stays at or under 600 kB (card inside the already lazy Home chunk), no new package, strings in the strings file, and the card is one `data-ww-form`-free read-only section

## Permissions

`imports.administer` on all sites. No new verb. Each link needs its own verb at the destination.

## Blast radius

Home page (one section), a read-only service reading several sets (performance: nine count queries with `AsNoTracking`, measured in REL-R7-1). Risk Low.

## Screens

`scr-rpt-home` (card; flagged at Gate 2 as a small novel section built from `ww-card`, `ww-status` chips, links, `<details>`).

## Out of scope here

Dismissing or hiding by choice (lean for Scott), per-person progress, emailing reminders, time-to-first-value, changing the Run 6 sequence.

## Open questions

- Persist a "hide this card" choice per person (the preferences store exists, UI Standard 9.12)? Lean: later.

## Test notes

integration: AC1 to AC6. frontend: card states (done, todo, blocked, absent, quiet failure). structural: AC7. e2e: chain `run7-b1` part 4.

## Resolution (Run 7 Developer)

- Evidence: commit e8d2e3a (backend) and c84c183 (frontend). Run7 R3FirstStepsTests red first then green (imports.administer on all sites only, live counts of the org's own records, nothing stored); vitest home-first-steps spec; Playwright run7-r3 first-steps card (desktop and 320 px).
- Disposition: resolved, verified by targeted integration, structural, unit and E2E runs on the developer stack (Gate 4 full regression owed)
