# Patterns Applied - Wrenchwell Run 1
Version v1, 2026-10-30. Restates, never re-decides, the decisions in `Wrenchwell_UI_Standard.md` v1 (which governs on any disagreement). Pattern numbers refer to `Podium2_UI_Patterns.html` (21 patterns).

## 1. Decision A - UI control library (stated once)
**The control library is Angular Material** (web, one library; Angular 22 standalone components per the Technical Architecture client tier). The mockups are **plain HTML styled by `assets/mockups.css` to mirror Angular Material** (mat-table, mat-form-field, MatDialog, mat-button family, mat-tab-nav-bar, chips). The mockup is the visual and structural contract; Developer builds the same screen with the real Angular Material components and the `--ww-*` tokens as the theme. No second component library is introduced. Mobile (Phase 1b native) is React Native core components with the same tokens and is out of scope for these mockups.

## 2. Decision B - WCAG
**WCAG conformance target: N/A by decision P3 (2026-10-30).** No formal target, no dedicated accessibility test suite, no cited-criterion audit. Recorded as required, not an omission. **Baseline usability floor (always applies, never gated on the WCAG decision):** semantic HTML, keyboard operable, managed focus (dialogs trap and return focus), labelled controls, accessible names on icon-only buttons, errors announced (`role="alert"` / `aria-live`), no keyboard traps, visible focus ring, status never by colour alone, text contrast 4.5:1 (3:1 for large text and control boundaries) computed from the Standard's table, 24px minimum targets (44px for staff and requester primary actions, 48px technician phone views), 320px reflow without page-level two-dimensional scroll.
**Per-screen exceptions: none.** Any exception added later is recorded here with a reason and an owner.

## 3. Contrast table reference
The authoritative contrast table is Standard section 1 ("Contrast check, computed 2026-10-30"). `assets/mockups.css` ends with the list of pairs it uses; every one is in that table:
ink, mid, muted (not on sidebar or brand), brand-strong, brand-dark on white, page, tint, sidebar and brand as the table allows; chip text on its tint (success 7.82, warning 8.36, danger 8.40, info 7.49, neutral 9.11); brand-dark and ink on active-nav `#D9D6F6` (9.03, 11.52); control border `#6E6C9A` on white, page and tint (4.91, 4.72, 4.35, needs 3.0); focus ring `#2A2970` on white, brand and sidebar (12.73, 7.63, 10.46); solid status icons on their own chip tint (4.59, 5.12, 5.34, 5.28). Two uses are not rows in the table and are noted: white on brand-dark for the count badge (the inverse of brand-dark on white, 12.73), and black on white for label tiles and print output (21:1). Muted text and solid status colours are never placed on the sidebar or the brand fill. Dark mode is out of scope.

## 4. Selection logic (shape to pattern)
| Entity or flow shape | Pattern | Driver |
|---|---|---|
| Searchable, pageable collection of an aggregate | 01 Master list + 08 Simple flat grid (server-side paging, sortable headers, filters visible and clearable) | `list-search` kind |
| Collection with parent-child nesting (locations) | 09 Hierarchical tree grid | location hierarchy |
| Create form for one aggregate | 04 Single record form | `add` kind |
| Single-section form used for add and edit | 04 Single record form (one file, two states) | `add (single-section form)` kind |
| Aggregate with several facets (asset, user, site, tenant, retention policy) | 02 Master-detail + 05 Tabbed record, with 12 One-to-many list inside tabs | `edit-detail` kind |
| Read-only record or audit entry | 07 Read-only record view | audit event, locked records |
| History of changes or events | 14 Timeline / history view | asset timeline, audit, config changes |
| Many-to-many assignment (role to permission, user to team) | 13 Many-to-many association, rendered as the permission matrix | roles and teams |
| Approve, transfer, purge, delegation lifecycles | 15 Approval / status workflow | transfers, purge approval, holds |
| Row selection with a batch operation (label print, retry) | 16 Bulk action grid | label printing, delivery retry |
| File import with review before commit | 06 Wizard + 17 Import / staging review | asset import |
| Code and description administration (asset classes, templates) | 18 Simple code / description lookup table (inline-editable grid, pattern 11) | class and template lists |
| Dashboard or summary cards (about, operations register, security events) | 03 Dashboard / summary | `report`, `viewer` kinds |
| Phone-browser one-record-at-a-time (scan, badge sign-in) | 21 Sequential single-record mobile entry | technician and driver views |
| Public flows (sign-in, reset, invitation, MFA enrolment) | 06 Wizard / stepped form, single column, no sidebar | `flow` kind |

Patterns 10 (grouped grid), 19 (cascading filter), 20 (payment) are not used in Run 1.

## 5. Screen to pattern map (by module)
The screen index with ids, routes and roles is in `ui-spec.md` section 2. Pattern use per screen type:
- **Assets (ast):** list screens (location, class, asset, transfer, data quality, import lists) = 01+08; location list also 09; add and add-form screens = 04; detail screens (location, asset, transfer, import) = 02+05 with 12 and 14 tabs; `scr-ast-timeline` = 14; `scr-ast-label-print` = 16 with the label sheet preview and print stylesheet; `scr-ast-scan` = 21 with the scan panel and typed-code fallback; `scr-ast-import-wizard` = 06+17.
- **Audit and Records (aud):** event, seal, stamp, hold, purge and export lists = 01+08; `scr-aud-event-detail` = 07; `scr-aud-security-events` = 03; policy detail = 05; hold form and purge add = 04; purge detail = 15; legal hold uses `ww-banner--hold`; exports state the packet is readable in black and white.
- **Identity and Access (idn):** user, role, team, service account and delegation lists = 01+08; role form = 04 with the permission matrix (13); user detail = 05 (profile, roles, teams, sessions, MFA); sign-in, reset, invitation and MFA enrolment = 06 bare shell; badge sign-in = 21; account = 05.
- **Notifications and Intake (ntf):** inbox = 01+08 (unread chip plus text); preferences = 04; delivery list = 01+08 with retry (16).
- **Platform and Tenancy (plt):** site, tenant, operator and template lists = 01+08; add and form screens = 04; detail = 02+05; org settings = 05 with rule provenance; jobs list = 01+08 with retry and cancel; about = 03/07; operator screens use the operator shell variant.

## 6. Approved deviations
None.

## 7. Mockup conventions
- **Naming:** `<screen-id>.html`, flat in `design/ui-spec/`, one file per registry id (67). Shared assets only in `assets/`.
- **Shared shell snippet:** `assets/mockup-template.html` between SHELL START and SHELL END; pasted unchanged.
- **Attributes and comments:** `data-screen`, `data-screen-no`, `data-module`, `data-route`, `data-kind` on `<body>`; first comments `ROUTE` and `SCREEN`.
- **States:** visible state-toggle links (`ww-statebar`) and `ww-state` sections (CSS `:target`, no JavaScript), one per registry key state plus default.
- **Sample data:** synthetic only, invented names and `example.test` addresses, sites Northgate Plant and Riverside Depot, 2026-10-30 as today, no real people, companies, phone numbers or addresses; no value that contradicts the Functional Spec; missing spec values become `[ORCHESTRATOR RULING: ...]` markers, not inventions.
- **Colour use:** status always icon plus label plus colour; chips and banners use the Standard's pairs only.
- **Print:** `ww-sheet` and `ww-label-tile` print in black and white at 2 columns; chrome is hidden under `@media print`.
- **ui_reviewed:** `auto` for all 67 screens (autonomous Gate 2).
- **Authoring contract:** `ui-spec.md` section 6.

## 8. Usability standard v2 and Wizard standard (2026-11-01)
Restates, never re-decides, `Wrenchwell_UI_Standard_v2.md` sections 9 and 10 (the standard governs on any disagreement). Dark mode is now in scope (standard section 1b: same `--ww-*` token names, values swapped under `:root.ww-dark`; view options, rule 9.11, switch it). Rule 9.9 forbids design aids in the built app: every design aid in a mockup sits inside an element of class `mock-aid` (mockups.css draws its label; wizard.css adds none), and none ships.

### 8.1 Usability enhancements 1 to 11 (standard section 9)
| # | Enhancement | Rule | Shared component | Mockup that shows it |
|---|---|---|---|---|
| 1 | Menu (grouped, collapsible rail, active item) | 9.1 | `assets/shell.js` (menu definition, `data-active`, `data-group`) | `scr-shell-usability` |
| 2 | Quick find (Ctrl+K, pages, assets, label codes, nothing-found state) | 9.2 | `assets/shell.js` (`data-ww-shell-part="quickfind"`); `.ww-find` | `scr-shell-usability` |
| 3 | Tables (icon+word badges, sortable headers with `aria-sort`, sticky header, row count, friendly dates with exact Chicago time, empty state with next step) | 9.3 | `mockups.css`: `.ww-badge`, `.ww-count`, `.ww-empty`, sortable header buttons | `assets/mockup-template.html`, `scr-shell-usability`, list screens |
| 4 | Main action (one, top right of the page head; disabled with the reason beside it) | 9.4 | `mockups.css`: `.ww-pagehead` | `assets/mockup-template.html`, `scr-shell-usability` |
| 5 | Session warning (band, keep-alive, failure state) | 9.5 | `shell.js`: `WWShell.startSession`, `WWShell.failKeepAlive`; `.ww-sessionband` | `scr-shell-usability` |
| 6 | Filters (chips, Clear all, saved filters) | 9.6 | `mockups.css`: `.ww-filters`, `.ww-fchip`, `.ww-filter-chip`, `.ww-chipbar`, `.ww-savedfilters` | `assets/mockup-template.html`, `scr-shell-usability` |
| 7 | Favorites and recent | 9.7 | `shell.js` (stars, Favorites and Recent menu sections); `.ww-star` | `scr-shell-usability` |
| 8 | Notification bell | 9.8 | `shell.js` (`data-ww-shell-part="bell"`) | `scr-shell-usability` |
| 9 | No design aids in the built app | 9.9 | `mockups.css`: `.mock-aid` (labelled "Design aid (mockup only)", hidden in print) | every mockup; wizard mockups keep their notes only inside `.mock-aid` |
| 10 | Feedback and safety (toast with Undo only where reversible, unsaved-changes dialog) | 9.10 | `shell.js`: `WWShell.toast`, `WWShell.saved`, `WWShell.setDirty`; `.ww-toast`, `.ww-dialog` | `scr-shell-usability`, form screens |
| 11 | View options per person (rail, density, text size, colours incl. dark) | 9.11 | `shell.js` (`data-ww-shell-part="viewoptions"`); `.ww-viewfinder` | `scr-shell-usability` |

Per-person preferences are stored on the server in the built app (9.12); the mockup keeps them in the browser only.

### 8.2 Wizard rules (standard section 10)
| Rule | What it requires | Component | Mockups |
|---|---|---|---|
| 10.2 Step indicator (W3) | Numbered steps, icon plus word per state (Done, Current, Upcoming, Needs attention), collapses on a phone | `wizard.css`: `.wz-steps`, `.wz-steplist` | `scr-wiz-import`, `scr-wiz-first-time-setup`, and the planned wizards |
| 10.3 to 10.6 Wizard frame, Back/Next/Cancel, save and resume, conditional steps, summary and confirmation | One step per route, Back/Next/Cancel bar, summary step with Change links | `wizard.css`: `.wz-frame`, `.wz-bar`, `.wz-summary` | `scr-wiz-import` (draft, resume, review, summary); `scr-wiz-first-time-setup` (procedure flow, no draft) |
| 10.8 Status tracker | Read-only tracker for records moved by different people at different times; no navigation | `wizard.css`: `.wz-tracker`, `.wz-steplist` | `scr-wiz-transfer-tracker` (Requested, Approved, Completed; Rejected and Cancelled as state words, later steps Not needed), `scr-wiz-purge-tracker` (Draft and preview, Approved, Executed; Suspended and Withdrawn as state words) |
| 10.9 Run 1 step labels | Import: 1 Choose template, 2 Upload CSV, 3 Choose mode, 4 Dry run, 5 Commit batch. First-time setup: 1 Set name and password, 2 Enrol MFA, 3 Save recovery codes | `wizard.css` | `scr-wiz-import`, `scr-wiz-first-time-setup` |

Planned wizards for later runs (marked Planned, run N): request submit, return to service and work order closeout (run 3), asset retire and PM create (run 4), cycle count and PO receive (run 5), hot work permit, lockout apply, lockout release and procedure inspection (run 12), vehicle inspection (run 13).

W1 (a short form is not a wizard): asset add, role form, delegation form, export add and hold form stay single forms with no step indicator. The transfer request is also one form; only its record carries the tracker.

## 9. Run 2 (2026-11-01, change run)
All 13 Run 2 mockups are `ui_reviewed: auto`. They restate Standard v2 and the Run 2 Architecture Addendum; they decide nothing new.

| Screen | Pattern | Standard sections used |
|---|---|---|
| scr-idn-saml-config | 04 Single record form | 9.4 main action, 9.10 feedback (toast, validation), 3 states; D1 (signed assertions, no JIT, no URL fetch) |
| scr-idn-signin-saml | flow (sign-in states) | 3 states; 9.14 basics; error states in words |
| scr-idn-passkey-enrol | flow (not a wizard: 2 decisions, 10.1) | 9.10 (recovery codes shown once, Done disabled with reason, 9.4), 3 states |
| scr-idn-mfa-passkey | flow | 3 states, 4 accessibility (fieldset and legend radio choice) |
| scr-idn-account-passkeys | 12 One-to-many list in a section | 9.3 tables, 9.10 confirm for irreversible action (no Undo), last-factor warning |
| scr-ast-custody-list | 01 Master list + 08 flat grid | 9.3 tables, 9.6 filters (visible, clearable), state words not colour |
| scr-ast-custody-checkout | 04 Single record form; also shown as dialog | 10.1 (single-section form, not a wizard), 11 state table and audit names |
| scr-ast-custody-checkin | 04 Single record form | 10.1, 11, 9.10 (no Undo on check-in) |
| scr-ast-asset-detail-custody | 05 Tabbed record, 12 One-to-many | 9.4 disabled action with reason, 11, blocked retire and transfer states |
| scr-idn-qualification-evidence | 04 Single record form with file control | 9.10 confirm on remove, 3 states, allowed types and size in the hint |
| scr-plt-limit-notice | shared notice banner | 9.10 feedback, 9.5 session behaviour (restore after sign-in), D5 |
| scr-idn-invitation-link | flow (one clean state) | 3 states (single state by decision) |

**Standard conflicts found: none that block.** Notes: (1) Standard 11 names `module.entity.transition`; the new custody events follow it while Run 1 events keep their names (Addendum). (2) The passkey enrolment is a flow of two decisions, so it is not a wizard under 10.1 (needs 3 to 7 steps). (3) Mockups show a disabled Done with a reason (9.4) rather than hiding it.

## 10. Run 3 (S2 Requests and work orders)
All 31 Run 3 mockups are `ui_reviewed: auto`. They restate the UI Standard and the Run 3 Architecture Addendum; they decide nothing new. Decision A (control library) is unchanged. Decision B: WCAG remains N/A. The contrast table (section 3) applies to the new screens.

| Pattern | Run 3 screens |
|---|---|
| 01 List and search (filters visible and clearable, state words not colour, safety rows pinned) | scr-wrq-queue, scr-wrq-category-list, scr-wom-list, scr-wom-my-work (phone cards), scr-wom-type-list, scr-wom-priority-list, scr-wom-status-reasons, scr-chk-template-list, scr-wom-approval |
| 04 Single record form / detail | scr-wrq-staff-add, scr-wrq-category-form, scr-wrq-convert, scr-wom-add, scr-wom-assign, scr-wom-time-add, scr-wom-bulk, scr-wrq-intake-admin, scr-chk-template-editor |
| 05 Tabbed detail record | scr-wrq-detail, scr-wom-detail |
| Wizard (Standard section 10) | scr-wom-import-wizard (stepper: upload, map, check, confirm) |
| State banner (status in words, blocked or sealed reasons) | scr-wom-detail, scr-wrq-detail, scr-wom-verify, scr-wom-closeout |
| Comment thread (mention picker limited to people who can see the record, internal by default) | scr-cmt-thread (embedded in scr-wrq-detail and scr-wom-detail) |
| Signature dialog (simple and full levels, inside .ww-scrim) | scr-sig-dialog (used by scr-wom-closeout, scr-wom-verify, scr-chk-inspection-record) |
| Phone-first layouts at 320 px (large targets, one column) | scr-wom-my-work, scr-wom-execute, scr-chk-inspection-record, scr-wrq-public-form, scr-wrq-public-confirm, scr-wrq-public-status |
| Print sheet | scr-wom-print |

**Standard conflicts found: none that block.** Public screens use the bare header and load no shell.js (no tenant data before submit). Dialogs sit in the .ww-scrim wrapper as in the precedents.

## 11. Run 4 (S3 PM, scheduling, clocks, inspections, automation, projects)
All 31 Run 4 mockups are `ui_reviewed: auto`. They restate the UI Standard and the Run 4 Architecture Addendum; they decide nothing new. Decision A (control library) is unchanged. Decision B: WCAG remains N/A (rescinded 2026-11-04: no accessibility work is added; existing basics are kept). The contrast table (section 3) applies to the new screens. The mockups are plain HTML on `assets/mockups.css` with no library; the built board is one standalone Signals component on CSS grid (Addendum D15).

| Pattern | Run 4 screens |
|---|---|
| 01 List and search (filters visible and clearable, state words not colour, row counts, one main action disabled with reason) | scr-pm-list, scr-pm-lookahead, scr-pm-compliance, scr-ins-tracker-list, scr-clk-template-list, scr-pln-backlog, scr-aut-rule-list, scr-aut-run-log, scr-prj-list |
| 04 Single record form / detail (stable `data-ww-form` names, unsaved-changes dialog) | scr-pm-form, scr-pm-change-review, scr-pm-route-form, scr-clk-template-form, scr-pln-freeze, scr-pln-availability, scr-pln-calendar-exclusions, scr-pln-site-timezone, scr-aut-rule-form, scr-prj-form |
| 05 Tabbed detail record | scr-pm-detail (instances, cycles, versions, meter forecast panel), scr-ins-tracker-detail, scr-prj-detail |
| CSS grid board (rows = people, crews or locations; columns = hours or days; per-day list below 760 px; every card has a Schedule to button as the keyboard path) | scr-pln-board |
| Schedule dialog (inside .ww-scrim; hard-max refusal, readiness list, reason, Schedule as break-in) | scr-pln-schedule-dialog (used by scr-pln-board, scr-pln-backlog, scr-wom-detail) |
| State tracker (Standard 10.8: read-only progress of a record moved by different people) | scr-ins-tracker-detail (Due, Scheduled, Performed, Passed or Failed, Sealed), scr-pm-change-review (Proposed, Approved or Rejected), scr-prj-detail (project state) |
| Dialog for a guarded state change (reason required, guard text) | scr-pm-suspend, scr-aut-rule-test (dry run result card) |
| Wizard (Standard section 10: upload, preview, commit with a dry run before writing) | scr-pm-import |
| Readiness panel (ok / not ok / unknown per component; unknown is never Ready) | scr-pln-readiness (panel on work order detail, board card, backlog column) |
| Digest notices (in-app and email; one digest per recipient per day; no flooding; quiet hours none) | notices from PM due, inspection expiry, clock warnings and schedule changes (no screen of their own; bell and email) |
| Phone-first layouts at 320 px (large targets, one column, online only) | scr-pln-myday, scr-clk-wo-panel |
| Print sheet and CSV (no PDF engine) | scr-pln-print, CSV download on scr-pm-lookahead and scr-pm-compliance |
| Panel inside a detail screen | scr-pm-detail meter forecast (`#meter-forecast`), scr-clk-wo-panel (on work order detail), scr-pln-readiness |

Menu (Standard 9.1): a Scheduling group (tile t4) holds the planning and PM screens; Automation and Clocks sit under Admin; Projects sits under Work orders. `data-group` values: scheduling, admin, workorders.

**Standard conflicts found: none that block.** Notes: (1) the `MenuGroup.id` union in the built frontend is closed, so the `scheduling` id is added deliberately (Addendum A5); (2) the bundle is at budget, so every new route is lazy; (3) the Schedule to dialog gives drag-and-drop a keyboard path at no extra cost; (4) times show the site zone label next to every date.

## 12. Run 5 (S4 parts, inventory and purchasing)
All 31 Run 5 mockups (29 new, 2 updated wizards) are `ui_reviewed: auto`. They restate the UI Standard and the Run 5 Architecture Addendum; they decide nothing new. Decision A (control library) is unchanged. Decision B: WCAG remains N/A (rescinded 2026-11-04: no accessibility work is added; existing basics are kept). The mockups are plain HTML on `assets/mockups.css` with no library.

| Pattern | Run 5 screens |
|---|---|
| 01 List and search (filters visible and clearable, state words not colour, row counts, one main action disabled with reason) | scr-prt-list, scr-stk-ledger, scr-stk-transfer-list, scr-stk-reorder, scr-stk-rooms, scr-cnt-list, scr-prt-review, scr-ven-list, scr-req-list, scr-po-list, scr-rcv-list, scr-cal-list |
| 04 Single record form / detail (stable `data-ww-form` names, unsaved-changes dialog) | scr-prt-form, scr-stk-transfer-form, scr-ven-form, scr-req-form, scr-po-form, scr-cal-record |
| 05 Tabbed detail record | scr-prt-detail (stock by bin, history, used on, vendors, labels), scr-ven-detail, scr-po-detail (receipts, revisions) |
| Dialog for a guarded state change (reason required, guard text) | scr-stk-adjust (adjust, scrap, reverse, negative-stock override), scr-req-approve |
| Wizard (Standard section 10, existing shell) | scr-wiz-cycle-count, scr-wiz-po-receive, scr-imp-parts-vendors-stock |
| Review and approve (state tracker, duty separation shown as a refusal) | scr-cnt-review, scr-req-approve |
| Panel inside a detail screen | scr-wo-parts-panel (work order execute), scr-stk-availability (work order, PM look-ahead, board) |
| Phone-first layouts at 320 px (large targets, one column, online only) | issue (scr-wo-parts-panel), receive (scr-wiz-po-receive), count (scr-wiz-cycle-count) |
| Print view and CSV (no PDF engine, no vendor email) | scr-po-print, scr-prt-label |

Menu (Standard 9.1): the Parts group (tile t5) is live and holds Parts, Storerooms, Stock, Counts, Calibration, Vendors, Requisitions, Purchase orders, Receiving and Parts to review. `data-group` values: parts, workorders (parts panel), assets (calibration record, import).

**Standard conflicts found: none that block.** Notes: (1) the `MenuGroup.id` union in the built frontend is closed, so the `parts` id is added deliberately (Addendum D28); (2) the bundle is at budget, so every new route is lazy under one parent per top level; (3) mockup routes are proposals, the lazy parent decides the built routes; (4) copy avoids the words offline, PDF, push, later release, prevent and safety.


## 13. Run 6 (S5 reporting and KPIs, platform API, webhooks, sandbox, onboarding)

All 27 Run 6 mockups are `ui_reviewed: auto`. They restate the UI Standard and the Run 6 Architecture Addendum; they decide nothing new. Decision A (control library) is unchanged. Decision B: WCAG remains N/A (rescinded 2026-11-04: no accessibility work is added; existing basics are kept).

| Pattern | Run 6 screens |
|---|---|
| Charts are hand-drawn inline SVG (sparkline, bar, line with a dashed target line); NO chart library; every chart has a table of the same values beneath it and a text status (icon plus word, never colour alone) | scr-rpt-home, scr-rpt-ops-leader, scr-kpi-trend, scr-rpt-dash-edit, scr-rpt-viewer, scr-rpt-exec-summary, scr-rpt-dq |
| As-of label on every analytic: "As of <time>" for a nightly snapshot, "Live as of <time>" for an operational list (class `.ww-asof`) | scr-rpt-home, scr-rpt-ops-leader, scr-kpi-library, scr-kpi-trend, scr-kpi-targets, scr-rpt-viewer, scr-rpt-dq, scr-rpt-budgets, scr-rpt-exec-summary |
| Refusal states written as plain text with the reason and the next step: denied (no verb), not available for your role (cost omitted, never zero), not set up, no data (never 0 or 100 percent), unavailable, over the export cap (narrow the filter), different approver required | scr-kpi-version, scr-kpi-settings, scr-rpt-viewer, scr-rpt-builder, scr-rpt-packet, scr-rpt-deliveries, scr-api-docs, scr-sbx-operator |
| 01 List and search (filters visible and clearable, state words not colour, row counts, one main action disabled with reason) | scr-rpt-catalog, scr-rpt-saved, scr-rpt-dash-list, scr-kpi-library, scr-kpi-targets, scr-kpi-alerts, scr-rpt-schedules, scr-rpt-deliveries, scr-wh-subscriptions, scr-imp-catalog, scr-sbx-operator |
| 04 Single record form / detail (stable `data-ww-form` names, unsaved-changes dialog) | scr-rpt-builder, scr-rpt-schedule-form, scr-kpi-settings, scr-kpi-version, scr-rpt-dash-edit, scr-rpt-budgets |
| Review and approve (draft, then a different person approves; shown as a refusal when it is the same person) | scr-kpi-version, scr-kpi-settings |
| Wizard (Standard section 10, existing shell) | scr-wiz-onboarding |
| Print view and CSV (no PDF engine, no outbound mail): buttons say "Download CSV" and "Print view" | scr-rpt-viewer, scr-rpt-exec-summary, scr-rpt-saved, scr-rpt-deliveries, scr-rpt-packet |
| Phone-first layouts at 320 px (dashboards and the report viewer: one column, tables scroll in their own container) | scr-rpt-home, scr-rpt-viewer, scr-kpi-trend |

Menu (Standard 9.1): the Reports group (tile t6) is live and holds Dashboards, Report catalog, Report builder, Saved reports, KPI library, Targets, Schedules, Data quality, Compliance, Audit packets, API and webhooks and Imports and exports; the operator console menu gains Sandboxes. `data-group` values: reports (all report, KPI, API, webhook and import screens, also the onboarding wizard), console (the sandbox screen). Screens without an item of their own highlight the nearest item: alerts under Targets, report settings under KPI library, the operations leader page under Dashboards.

**Standard conflicts found: none that block.** Notes: (1) the `MenuGroup.id` union in the built frontend is closed, so the `reports` id is added deliberately (Addendum D23, D28) and the menu specs are amended with a register entry; (2) the bundle is at budget (599.96 of 600 kB), so the report routes are lazy under ONE parent `reports` and the SVG components are lazy; (3) mockup routes are proposals, the lazy parent decides the built routes; (4) copy avoids the words offline, PDF, push and later release; (5) packet files are kept 30 days in the mockup (rule data, to confirm; the first draft said 7).


## 14. Run 8 (native mobile app on the Expo web target, device administration)

All 47 Run 8 mockups (41 mobile `scr-mob-*`, 6 admin `scr-dev-*`) are `ui_reviewed: auto`. They restate the UI Standard and the Run 8 Architecture Addendum; they decide nothing new. Screen ids follow the Run 8 functional specs (Mobile, OfflineSync, DeviceRegistry); `scr-mob-lock` (lock screen) is the one addition.

**Control library decision (unchanged):** the mockups are plain HTML styled by `assets/mockups.css` (all screens) plus `assets/mobile.css` (phone frames). The built mobile app uses React Native core components with `StyleSheet`, the `--ww-*` tokens re-expressed, status colours and labels identical to web (UI Standard control-library decision). Admin screens are Angular Material in the built app, drawn with the existing shell.

**WCAG: N/A (decision P3, cancelled 2026-11-04).** No conformance target. The MOB-15 usability baseline applies instead: large touch targets, high contrast (4.5:1 text and 3:1 large text and controls held as build quality), one-handed use, glove-friendly.

| Rule | Value in the mockups |
|---|---|
| Phone frame | 390 x 844 CSS px, one column, no two-dimensional scroll; works at 320 px |
| Touch target minimum | 48 x 48 px for every tappable control (buttons, rows, tabs 56 px high, form fields) |
| Glove mode | 56 x 56 px targets (`.mm-glove`, shown on scr-mob-settings; PIN keys and the quantity stepper are always 56 px) |
| Text | 16 px body minimum, 18 px critical actions, 20 px headings, 12 px floor (13 px captions) |
| Sync state | Persistent text-labelled strip on every signed-in screen: All synced / N waiting to send / No connection: N saved on this device / N needs attention / On hold; icon plus words, never colour alone; link to scr-mob-sync |
| Saved feedback | "Saved on this device" then a Waiting to send chip until the server confirms; failed or rejected entries stay listed, never dropped |
| Fail closed | Expired permit, ended offline sign-in period, missing document or asset history, stale stock all say so in words; unavailable is never shown as zero or compliant |
| Typed fallback | Scan, part issue and badge sign-in always show a typed entry; failed scan says what to do next |
| Dangerous actions | Revoke, wipe and Remove data use a confirm dialog with a required reason; wipe with unsynced entries offers Wait or Wipe now (loss accepted, logged); Remove data disabled with a reason while entries are waiting (D32) |
| Admin layout | Standard shell, breadcrumbs, state bar, tables scroll inside their own container; Admin menu adds Devices, Mobile settings, Held entries |

Pattern mapping: sign-in and unlock (public flow, no shell); my day, work, documents, sync ledger, notifications (01 List and search); work order, asset, device (04 Detail); status, time, reading, notes, step, part issue (04 form, one task per screen, bottom action bar); wo-new, request-new, closeout (wizard, "Step n of m" label, bottom bar, save and resume); sync, conflict, rejected, quarantine (state tracker with plain refusal text); dev-settings and dev-push-settings (04 form; version policy is rule data, different approver); dev-list and dev-quarantine (01 list).

**Standard conflicts found: none that block.** Notes: (1) native verification is the Expo web target plus unit tests; real iOS and Android visuals are not rendered here; (2) values shown (download window 3 days, storage 500 MB, offline sign-in 72 h, auto-lock 5 min, late-entry margin 15 min, final-sync window 120 s, workstation idle 3 min, closeout 3 taps) are conservative admin-set defaults to confirm with the practitioner, none in code (PLT-37); (3) voice notes show the on-device decision and a not-available state (MOB-13 is a Should and may defer); (4) push is shown behind the provider interface with enable by a second person and the hosted-relay exception acknowledgement (MOB-29); (5) mockup routes mirror the functional specs; the Expo router decides the built paths.
