# UI Standard - Wrenchwell
**Template version:** 1.0 (Podium 2 baseline) | **Instance:** v2 (2026-11-01: adds section 9 "Usability standard (all screens)" and the dark-mode palette, decided by Owner on 2026-11-01 after reviewing the usability sample screen; v1 2026-10-30 at onboarding)
**Date:** 2026-11-01 (v2); 2026-10-30 (v1)
**Author:** Orchestrator (Claude-assisted, Podium 2 onboarding)
**Status:** Approved by the Orchestrator at onboarding on 2026-10-30: the pastel indigo palette below was shown on a rendered work-orders mockup and accepted. Structure follows LiftWell's UI Standard as a format reference (Orchestrator ruling); the palette is Wrenchwell's own. A change is a v2 of this file, never a silent restyle.
**Scope:** Product-level visual and interaction conventions for Wrenchwell: the staff web app (maintenance planner, supervisor, administrator), the requester portal, and the technician phone-browser views of Phase 1a. The native iOS and Android app (Phase 1b) re-expresses the same tokens.

---

## 1. Foundations

### Typography
- **Font family (web):** `'Segoe UI', 'Inter', system-ui, -apple-system, sans-serif` (`--ww-font`). Mobile uses the platform system font.
- **Scale - staff app (desktop-first, information-dense):** body and controls **16px**; page title about 22px | section about 18px | table and secondary about 14-15px | caption and chip about 13px. **12px is the floor** for any text. Table rows are 44px.
- **Scale - requester portal and technician phone views (shop floor, gloves, glare):** body 16px minimum | headings 20-24px | critical actions 18px. Text reflows and survives 200 percent zoom without clipping or horizontal scroll.
- **Weights:** 400 body, 500-600 labels and headings, 700 only for numbers that must be scanned (counts, due dates, overdue days).

### Colour palette (tokens - `--ww-*`)
Pastel indigo, light surfaces with dark lettering. Approved 2026-10-30.
- **Brand:** brand fill `#C7C4F0` | brand-dark `#2A2970` (top-bar text, focus ring, headings on pastel) | brand-strong `#3F3D9E` (links and record numbers) | tint `#F1F0FB` (table headers, hover) | active-nav fill `#D9D6F6`
- **Surfaces:** page `#FAFAFD` | surface `#FFFFFF` | sidebar `#E9E7F8` | border (decorative hairline) `#DCDCE4` | control-border `#6E6C9A`
- **Text:** ink `#1F1F2E` | mid `#4B4B60` | muted `#62627A`
- **Semantic solid (icons, borders, text on white or page or tint only; status is never colour alone):** success `#1E7A45` | warning `#9A4F00` | danger `#B3261E` | info `#1F5FA8`
- **Chip pairs (text on pastel tint):** success `#14532D` on `#DDF3E4` | warning `#6B3A00` on `#FFF0D1` | danger `#7A1712` on `#FBDDDA` | info `#17497F` on `#DCEAFB` | neutral `#3C3C52` on `#ECECF3`
- **Focus ring:** 2px brand-dark `#2A2970` with 2px offset on every interactive element, never removed and never hidden under a sticky header. In dark mode the ring is `#D4CFFF` (section 1b).

**Contrast check (computed 2026-10-30, WCAG relative-luminance ratio). WCAG conformance is N/A by decision P3; this product holds itself to 4.5:1 for text and 3:1 for large text and control boundaries as ordinary build quality.**

| Foreground | on `#FFFFFF` | on page `#FAFAFD` | on tint `#F1F0FB` | on sidebar `#E9E7F8` | on brand `#C7C4F0` |
|---|---|---|---|---|---|
| ink `#1F1F2E` | 16.23 | 15.58 | 14.38 | 13.33 | 9.73 |
| mid `#4B4B60` | 8.49 | 8.15 | 7.52 | 6.97 | 5.08 |
| muted `#62627A` | 5.92 | 5.68 | 5.24 | 4.86 | **3.55 (do not use)** |
| brand-strong `#3F3D9E` | 8.85 | 8.50 | 7.84 | 7.27 | 5.30 |
| brand-dark `#2A2970` | 12.73 | 12.22 | 11.27 | 10.46 | 7.63 |
| info `#1F5FA8` | 6.44 | 6.18 | 5.70 | 5.29 | **3.86 (do not use)** |
| success `#1E7A45` | 5.35 | 5.14 | 4.74 | **4.40 (do not use)** | **3.21 (do not use)** |
| warning `#9A4F00` | 6.01 | 5.77 | 5.33 | 4.94 | **3.60 (do not use)** |
| danger `#B3261E` | 6.54 | 6.27 | 5.79 | 5.37 | **3.92 (do not use)** |

Chips (text on tint): success 7.82 | warning 8.36 | danger 8.40 | info 7.49 | neutral 9.11. Active-nav fill `#D9D6F6` with brand-dark text 9.03, with ink 11.52. Control border `#6E6C9A` on white 4.91, on page 4.72, on tint 4.35 (needs 3.0). Focus ring `#2A2970` on white 12.73, on brand 7.63, on sidebar 10.46. Solid status icons on their own chip tint: success 4.59, danger 5.12, warning 5.34, info 5.28.

**Usage rules:**
- On the brand fill and on the sidebar, text is **ink, mid, brand-strong or brand-dark** only. Muted text and the solid status colours are for white, page and tint surfaces; the table marks every pairing that fails.
- Pairings not in the table must be computed before use.
- Status is conveyed by **label and icon plus colour**: work order status, overdue, out of service, permit expired, low stock. Indigo brand and info blue are close in hue, so info always carries its label and icon.
- A pastel primary button needs its visible control border (`#6E6C9A`) so it does not vanish on a white page; one primary action per view.
- Dark mode is in scope from v2 (Owner, 2026-11-01): a per-person view option; it uses only the dark tokens and the contrast table in section 1b.

### 1b. Dark mode palette (tokens - same `--ww-*` names, values swapped under `:root.ww-dark`)
- **Surfaces:** page `#141232` | surface `#1B1840` | tint (table headers, hover) `#241F52` | sidebar `#1E1A46` | brand fill (top bar) `#2C2766` | active-nav fill `#34306F` | border (decorative hairline) `#3A3578` | control-border `#8C86C9`
- **Text:** ink `#EDEBFF` | mid `#D2CEF5` | muted `#B6B0E6` | brand-strong (links, record numbers) `#B9B2FF` | brand-dark (headings, focus ring) `#D4CFFF`
- **Semantic solid:** success `#6FD39A` | warning `#F2B65C` | danger `#FF8A80` | info `#8DB8FF`
- **Chip pairs:** success `#C9F3D8` on `#1E4D33` | warning `#FFEDA8` on `#5A4A12` | danger `#FFD2CC` on `#5E2424` | info `#CFE2FF` on `#1F3C6E` | neutral `#E3E1F5` on `#3A3758`
- **Primary button:** text `#141232` on brand-strong `#B9B2FF`. **Unread count badge:** text `#141232` on danger `#FF8A80`. **Toast:** text `#141232` on `#D4CFFF`.
- **Menu tiles (dark):** t1 `#1F3C6E`, t2 `#5A3A1C`, t3 `#1E4D33`, t4 `#5A2450`, t5 `#5A4A12`, t6 `#3D3380`, icon in ink.

**Dark contrast check (computed 2026-11-01, same WCAG ratio formula as section 1; script kept in the Run 1 scratch folder). Every pair passes 4.5:1 for text and 3:1 for non-text.**

| Foreground | surface `#1B1840` | page `#141232` | tint `#241F52` | sidebar `#1E1A46` | brand `#2C2766` | active `#34306F` |
|---|---|---|---|---|---|---|
| ink `#EDEBFF` | 14.33 | 15.42 | 12.87 | 13.88 | 11.28 | 9.97 |
| mid `#D2CEF5` | 11.10 | 11.95 | 9.97 | 10.75 | 8.74 | 7.72 |
| muted `#B6B0E6` | 8.26 | 8.90 | 7.42 | 8.01 | 6.51 | 5.75 |
| brand-strong `#B9B2FF` | 8.69 | 9.36 | 7.81 | 8.42 | 6.84 | 6.05 |
| brand-dark / focus `#D4CFFF` | 11.32 | 12.19 | 10.17 | 10.97 | 8.92 | 7.88 |
| info `#8DB8FF` | 8.34 | 8.98 | 7.49 | 8.08 | 6.56 | 5.80 |
| success `#6FD39A` | 9.16 | 9.86 | 8.23 | 8.87 | 7.21 | 6.37 |
| warning `#F2B65C` | 9.29 | 10.00 | 8.34 | 9.00 | 7.31 | 6.46 |
| danger `#FF8A80` | 7.35 | 7.91 | 6.60 | 7.12 | 5.79 | 5.12 |
| control-border `#8C86C9` (non-text, needs 3.0) | 5.09 | 5.48 | 4.57 | 4.93 | 4.01 | 3.54 |

Chips (text on fill): success 7.99 | warning 7.40 | danger 8.75 | info 8.28 | neutral 8.76. Primary button text 9.36, button vs surface 8.69. Badge text on `#FF8A80` 7.9, badge vs top bar 5.79. Toast text 12.19. Dark tiles with ink icon: 9.29, 8.72, 8.28, 9.94, 7.40, 9.04. Light tiles (section 9.1) with ink icon: t1 `#D8E8FF` 13.07, t2 `#FFE3C8` 13.20, t3 `#D6F2E0` 13.63, t4 `#F6D9EE` 12.43, t5 `#FFF1B8` 14.32, t6 `#E3DCFF` 12.33. Light unread badge white on `#B3261E` 6.54, badge vs top bar 3.92. Light toast white on `#2A2970` 12.73, its Undo link `#D4CFFF` 8.59. Chip fills and tiles are not the only signal (they always carry a word or a label), so their fill-to-surface ratio is not a 3:1 requirement. A pair not listed here is computed before use, in both modes.

### Spacing and layout
- **Base unit:** 4px grid (4 / 8 / 12 / 16 / 24 / 32).
- **Target size:** interactive targets at least 24x24 CSS px; **44x44** for staff and requester primary actions; **48x48** for technician phone-view primary actions.
- **Radius:** 6 / 10px. **Elevation:** `0 1px 4px rgba(42,41,112,.12)`. **Border:** 1px `#DCDCE4`.
- **Layout:** staff app is desktop-first, information-dense, keyboard-complete, with a 240-264px sidebar; pages are fluid, filling the width right of the sidebar with normal side padding and no page or card max-width (long running text held to about 110ch). Requester portal and technician views are single-column, mobile-first. Every screen works at 320 CSS px wide without two-dimensional scrolling (data tables scroll inside their own container).

---

## 2. Component conventions

| Component | Library / pattern | Rules |
|---|---|---|
| Grid / table | `mat-table` | Server-side paging on unbounded lists; sortable headers are buttons; row actions reachable by keyboard; status cells use chip + icon + text |
| Form | `mat-form-field` | Visible label always (placeholder is not a label); inline validation at the field; required marked in text; no redundant entry of data already given in the same flow |
| Dialog / modal | `MatDialog` | Focus trapped and returned on close; destructive actions name the record; Esc closes |
| Buttons | `mat-button` family | One primary per view; disabled state explained in text, not just greyed |
| Navigation | Role-aware top-level modules (Requests, Work orders, Assets, Planned work, Parts, Reports, Admin) plus contextual sub-nav; consistent order across pages | Skip-to-content link |
| QR scan and labels | Phone-browser camera scan with a typed-code fallback | Scanning never blocks the task; a failed scan says what to do next |
| Session timeout | Shared component | Warns before sign-out, lets the user extend, preserves unsaved work |
| Notifications and printed output | Templates | Printed work orders, labels and the audit packet are readable in black and white; due dates and statuses are text, not colour only |

**Control-library decision:** **Angular Material** (web, one library only). **Mobile (Phase 1b):** React Native core components with `StyleSheet`, the tokens above re-expressed, status colours and labels identical to web.
**Stack constraints:** no second component library.

---

## 3. Interaction and state

- **Loading:** progress shown on the pane being loaded; never blank the shell; busy states announced.
- **Empty vs no-results:** "No work orders yet" is distinguished from "No work orders match these filters" (filters visible and clearable).
- **Error / unavailable:** inline at the point of action, named and actionable. **An unavailable data source renders as unavailable, never as zero, empty, on time or compliant.** Fail closed and say so. A legally required permit that is missing or expired is a visible hard stop, never hidden.
- **Freshness:** live operational lists are re-read after a write; cached analytics show an "as of" time (DG7) and a visible stale state.
- **KPI definitions:** every KPI shows its definition and the overdue-rule setting beside the figure (RPT-08, RPT-13); a figure never appears without the definition that produced it.
- **Rule provenance:** wherever a rule value drives a visible decision (an inspection interval, a deadline clock, a retention period), the UI can show which rule applied, its citation, version and effective dates (PLT-37).
- **Closed and locked records:** a closed work order is visibly locked; corrections are entered as dated addenda with a reason (WOM-30).
- **Offline (technician views, 1b native):** a persistent, text-labelled offline and sync state; queued actions are listed and never silently dropped.
- **AI output:** none in Phase 1a; when it arrives it is labelled as AI-generated and never reaches a regulated record without a person.

---

## 4. Accessibility

- **WCAG conformance target: N/A by decision (P3, 2026-10-30).** No formal target, no dedicated accessibility test suite, no cited-criterion audit. Recorded here as required; not an omission.
- **Baseline floor (always, ordinary build quality, never gated on the WCAG decision):** semantic HTML, keyboard operable, managed focus, labelled controls, accessible names on icon-only buttons, errors announced, no keyboard traps.
- **Contrast minimum:** 4.5:1 text, 3:1 large text and control boundaries, computed per section 1.
- **Per-screen exceptions:** none at onboarding. Any exception is recorded in that run's `patterns-applied.md` with a reason and an owner.

---

## 5. Localisation

- **English only, USD only (P3).** Strings are still kept in resource files rather than hard-coded in templates, so the decision can change without a rewrite.
- **Formatting:** dates, times and numbers use the site's locale and time zone; the zone is stated wherever a due time is shown.
- **RTL:** not in scope; use CSS logical properties so it is not a rewrite.
- **Layout tolerance:** labels and buttons grow with text size; no fixed-width text containers.

---

## 6. Conformance
Stage 3 designs to this standard; Developer builds to it; QA rendering assertions validate against it. A screen that contradicts it is a finding, not a variation. Where this file and `patterns-applied.md` disagree, this standard governs.

## 7. Versioning
Version as `_v[n]`; visual changes land as change runs, never silent restyles.

## 8. Sign-off

| Role | Name | Date | Status |
|---|---|---|---|
| Orchestrator | Owner Goodin | 2026-10-30 | **approved** (palette shown on a rendered mockup and accepted; structure follows LiftWell's standard) |
| Orchestrator | Owner Goodin | 2026-11-01 | **decided** all 11 usability enhancements and dark mode after reviewing `wrenchwell_usability_sample_screen.html` (relayed by the overseer); v2 text confirmed at the Gate 5 of the change that builds it |

---

## 9. Usability standard (all screens)

Decided by Owner on 2026-11-01 for the built app and **every later run**. These are rules: a screen that breaks one is a finding. The approved look and behaviour is `Claude outputs/wrenchwell_usability_sample_screen.html` and `wrenchwell_menu_icons_sample.html`; the shared shell mockup is `design/ui-spec/scr-shell-usability.html`. Where the sample's colours differ from section 1, section 1 and 1b govern (the sample shows behaviour, the tokens are this file's).

### 9.1 Menu
- Every top-level module has an icon on a **tinted tile** (30x30, radius 8, tiles t1 to t6 in section 1b order: Requests t1, Work orders t2, Assets t3, Planned work t4, Parts t5, Reports t6, Admin t1); every sub-item has a **line icon** (18 to 20px). The **text label is always shown** in the full menu; icons never replace words.
- Groups **collapse**. On load only the group holding the active page is open; a person's open and closed groups are remembered per person (preferences store, 9.12).
- An **icon-only narrow menu** (64px) is one click away (menu button top left, its state remembered per person); in it every item has a tooltip and an accessible name with its label. Below 760px the menu becomes a top panel.
- The **active item** is highlighted (active-nav fill plus a 4px brand-strong bar on the inline start) and carries `aria-current="page"`.
- Group headers are buttons with `aria-expanded`; the whole menu is keyboard operable (Tab, Enter, Space) with a visible focus ring.
- Later runs add modules and sub-items to the one menu definition (label, icon, route, permission); a module the person may not use is not shown.

### 9.2 Quick find
- A search box in the top bar and **Ctrl K** (Cmd K on Mac) open one quick-find dialog. Results are grouped (Pages, then entity groups such as Assets and Label codes), keyboard navigable (arrow keys, Enter, Esc), and say "Nothing found. Try a different word." when empty.
- Quick find reads a **search registry**: each module registers its searchable entities (group name, icon, the server search call, the route to open). Run 1 registers pages, assets and label codes; later runs register work orders, parts and so on, without changing the dialog.
- **Permissions are enforced on the server:** a result is returned only if the person may open that record (same tenant, same permission and site scope as the record's own page). Pages the person cannot open are not listed. Search never reveals a count or a name the person could not see on the record's own page.
- Typing waits about 250 ms before it asks the server; results are capped (for example 8 per group) with a "show all" link to the full list where one exists.

### 9.3 Tables
- Status cells are **badges with an icon plus a word**, never colour alone (chip pairs, section 1 and 1b).
- Sortable columns are header buttons; the header carries `aria-sort` (ascending, descending or none); the sort survives paging.
- The **header row is sticky** inside the table's own scroll container.
- A **row count** under every list ("Showing 20 of 134 assets", "(filtered)" when filters apply).
- **Friendly dates**: recent times as "5 min ago", "2 days ago", older ones as a date; the exact time in America/Chicago is in the cell's title and the footer says "Times shown in America/Chicago" (the site's zone when sites have their own, section 5).
- **Empty states with a next step**: "No assets yet" with the main action when allowed; "No assets match these filters" with Clear all filters.

### 9.4 Main action
- A page's main action sits in **one fixed place: top right of the page head**. One primary per view.
- When the person's role cannot use it, it is shown **disabled with the reason beside it** in text (lock icon plus a sentence such as "Read only for your role. Ask an administrator to start imports."), and the button is linked to the reason with `aria-describedby`. Hidden is allowed only when the person can never see the page's subject at all.

### 9.5 Session warning
- Before the idle timeout, a warning band shows a **live countdown** ("You will be signed out in 120 seconds because of inactivity") and **Stay signed in**. Stay signed in calls the keep-alive, which uses the race-safe session slide (PR 3, D92 and D93); a failed keep-alive says so and never signs out silently.
- The countdown is announced politely to assistive tech at start and at 60, 30 and 10 seconds, not every second. At zero the person goes to sign-in with the reason and the page to return to.

### 9.6 Filters
- Every applied filter shows as a **removable chip** ("Status: Failed ×", the × with an accessible name "Remove filter Status: Failed"); **Clear all** appears when any filter applies.
- **Saved filters** per person and per list: name a filter set, pick it later, delete it. Stored on the server (9.12).

### 9.7 Favorites and recent items
- A **star** on every menu item (shown on hover and focus, always shown when on) pins it; pinned items show in a **Favorites** list at the top of the menu, per person.
- **Recent items**: the last records the person opened (for example an asset), newest first, up to 8, shown under Favorites. A recent item the person can no longer open is dropped, not shown.

### 9.8 Notification bell
- The top bar has a bell with the **unread count** badge (hidden at zero; the accessible name says "Notifications, 3 unread"), a list of the latest notifications from the existing inbox data, **Mark all read**, a link to the full inbox, and an empty state ("No notifications") when there are none. Esc and a click outside close it; focus returns to the bell.

### 9.9 No design aids in the real app
- Mockup banners, "States shown" notes, sample role switchers and any other design aid **never** appear in the built app. A structural test fails the build if one does.

### 9.10 Feedback and safety
- After every save, a **toast** says what was saved ("Asset CWP-01 saved."); it is announced (`role="status"`) and lasts about 4 seconds (9 seconds when it carries Undo).
- **Undo** is offered in the toast for reversible actions (for example removing a favorite or a saved filter, marking notifications read, revoking a delegation where the domain allows reinstating it). An action that cannot be reversed is never offered Undo; it is confirmed first instead, naming the record.
- Leaving a page with **unsaved changes** (route change or sign-out) asks first in the app's own dialog ("Leave this page? Your changes will be lost." Keep editing / Leave and discard), never the browser `confirm`. Closing the tab uses the browser's standard unload prompt, which is the only browser prompt allowed.

### 9.11 View options per person
- **Row density** (comfortable 44px rows or compact 32px), **text size** (5 steps, 14 to 20px, default 16px), and **dark mode** (light, dark, or follow the device). They apply at once, are remembered per person (9.12) and are reachable from the top bar.
- Every colour pair used in dark mode is in the section 1b table; a new pair is computed before use.

### 9.12 Per-person preferences store (data rule)
- Favorites, recent items, saved filters, open menu groups, the narrow menu choice and view options are stored **per person on the server**, in a small preferences store keyed by tenant and person, under the tenant's row-level isolation, audited like other user data. A person can read and change only their own preferences; an administrator cannot read another person's preferences; nothing in it is shared across tenants.
- The browser may keep a copy to avoid a flash on load, but the server is the record.

### 9.13 Icons
- One consistent **line-icon set shipped with the app** (no external CDN, no font loaded from the internet), stroke icons on a 24px grid, `aria-hidden` when next to a text label; an icon-only button always has an accessible name.

### 9.14 Accessibility basics for the above
- Everything in 9.1 to 9.11 is keyboard operable with a visible focus ring; dialogs trap focus and return it; Esc closes popups and dialogs; live regions are polite; nothing relies on hover alone.

---

## 10. Wizard standard (multi-step flows)

Folded in on 2026-11-01 from `Pre-Build/Level2_Wizard_Candidates_Wrenchwell_v1.md` section 1 (rules W1 to W9), after Owner approved the Level 2 process flows. The step names of every built wizard match the Level 2 diagrams (`Pre-Build/Level2ProcessFlows_Wrenchwell_v1.html`). Rules for every run:

### 10.1 When to use a wizard (W1, W2, W9)
- A flow is a wizard only if **all** hold: it is linear; it has **3 to 7 steps**; each step asks for one decision or one small group of fields that belong together (about 5 fields at most); a later step depends on an earlier one; one record or action results at the end. More than 7 steps: split the flow or move fields to a record page.
- **Not a wizard:** free-form record pages, lists, boards, dashboards, scan and print tools, approval screens, single-section forms (the add and form kinds in the ui-spec: asset add, transfer add, user add, role form, delegation form, hold form, export add and the like), sign-in states, the daily vehicle report, routine closeout, and any flow where different people act at different times.

### 10.2 Step indicator (W3)
- At the top of every step: each step shows a **number, a label and a state word**: Done, Current, Upcoming, plus Needs attention (after a failed Next) and Not needed (a skipped conditional step); each state also has its own icon (check, filled dot, empty circle, warning triangle, dash). **State is never colour alone.**
- The current step carries `aria-current="step"`; when the step changes, focus moves to the step heading and "Step 2 of 5: Upload CSV" is announced. Done steps are buttons that return to that step; upcoming steps are not clickable. On a phone the indicator collapses to "Step 2 of 5: label" with an expandable list. Labels are short nouns or verb phrases.

### 10.3 Back, Next, Cancel (W4)
- **Next** checks only the current step; errors at the field and in a summary above the form that takes focus; a disabled Next is explained in text.
- **Back** on every step except the first, never discarding entries (except where a flow rule forbids going back, stated per flow).
- **Cancel** on every step; if anything was entered it opens the app dialog naming the record with Keep editing, Save draft and leave (flows with drafts) and Discard. Esc behaves as Cancel.
- One primary per view: Next on steps 1 to n-1; the last step's button is the specific verb (Commit batch, Send request), never Finish or Done. Order left to right: Cancel (secondary), Back, primary. Phone: a bottom action bar, 48px targets.

### 10.4 Save and resume (W5)
- **Record-building flows:** the draft is saved on the server at every Next; the record shows in its list as "Draft - step 3 of 5" with **Resume**, which opens the first step that is not Done. Only the owner sees their draft; an administrator may discard it; the draft lifetime is an administrator setting (default 30 days).
- **Procedure flows** (sign-in, MFA enrolment, safety records that must exist at once): no draft; each flow states its own resume rule.
- The session warning (9.5) keeps unsaved work; a browser copy is kept if the connection drops.

### 10.5 Conditional steps (W6)
- All steps are shown from the start; a step that does not apply shows **Not needed** and Next skips it; steps are never renumbered.

### 10.6 Summary and confirmation (W7)
- The last step is a read-only **summary** of every answer with a Change link per step, one plain sentence of what will happen, and the single commit button. After commit a **confirmation view** shows the record number, what happens next and a link to the record. Bulk writes have a dry-run or preview step before the summary. Exception: first-time account setup ends on the recovery-codes step, which is its confirmation.

### 10.7 Addressing and permission (W8)
- Each step has its own route (for example `/imports/new/step/2`) so refresh and browser Back keep the place. Exception: steps that live inside sign-in (MFA enrolment, recovery codes) keep their place in the server-side sign-in state instead of a route, so a refresh returns to the same step. Permission is checked at the first step and again at commit; a role that cannot commit never reaches the last step with an enabled button (it is disabled with the reason, 9.4).

### 10.8 Status tracker (records moved by different people)
- A record that moves through states handled by different people at different times (transfer: Requested, Approved, Completed; purge policy: Draft and preview, Approved, Executed; tenant offboarding) shows a read-only **status tracker** at the top of the record with the same visual as 10.2 (number, label, state word, icon; Rejected or Cancelled shown as a state word with its icon). It has no navigation; actions stay on the record. The current state carries `aria-current="step"`.

### 10.9 Wizards in the built app (Run 1) and later runs
| Flow (Level 2 process) | Form | Steps |
|---|---|---|
| Import (P4, wizard 4, built) | Wizard | 1 Choose template, 2 Upload CSV, 3 Choose mode, 4 Dry run, 5 Commit batch (diagram: "template, upload, mode", "Dry run: nothing written", "Commit batch"); an uncommitted batch resumes at the first step not Done |
| First-time account setup (P6, wizard 5, built screens grouped) | Wizard, procedure flow | 1 Set name and password, 2 Enrol MFA (scan the QR code, enter the 6-digit code), 3 Save recovery codes (diagram boxes 4 and 6; the diagram draws 2 and 3 in one box, the wizard file splits them); no Back from 3 once the factor is verified; Cancel is Sign out; leaving after 1 resumes at 2 on next sign-in |
| Transfer request and approval (P5) | Single form plus status tracker | Requested, Approved, Completed; Rejected and Cancelled shown as state words on the step where they happened, later steps Not needed |
| Asset add (P4) | Single form (W1: one short form) | no indicator |
| Role and delegation (P7) | Single forms | no indicator |
| Audit export and legal hold (P8) | Single forms; purge policy has a status tracker | Draft and preview, Approved (by someone other than the creator), Executed (diagram boxes 7 to 9); the stored statuses Suspended and Withdrawn show as state words; Executed is shown from the purge run record, not a stored status |
| Later runs (wizards 1 to 3 and 6 to 14) | Wizard, spec only | planned, run number in `design/ui-spec/ui-spec.md` |

## 11. Workflow convention (engine-shaped lifecycles)

Added 2026-11-01 so that Wrenchwell lifecycles can later be run by the workflow engine (a separate Podium project, see `Wrenchwell_Workflow_Engine_Scope_Handoff_v1.md`) without rework. No change to what is built now. Rules for every spec and run:

- **State table.** Every lifecycle (work order, transfer, import batch, setup, hold and the like) is declared in its spec as a state table: the states, the transitions between them, the roles allowed to make each transition, the guards (conditions that must hold) and the timers (time-based transitions).
- **Audit event names.** Audit events follow one naming pattern: `module.entity.transition` (for example `workorders.workorder.approved`).
- **Step indicator.** The wizard step indicator (section 10.2) takes its steps from the lifecycle definition, not from separately written screen code.

*Repo copy note (2026-11-04, Run 3 R7b docs):* the text above is copied unchanged from the product-folder copy, which the repo copy lacked (Run 3 Architecture Addendum section 1). Sections 11.1 to 11.4 record the Run 3 lifecycles and screen states **as built at `344590d`** (R6 close). The full state tables, with every guard, stay in the specs named in each row; the code tables are `RequestStateTable.Rows` and `WorkOrderStateTable.Rows` in `backend/src/Wrenchwell.Modules.Work.Contracts/`. Every Run 3 audit event is listed in `docs/audit/event-catalog.md`.

### 11.1 Run 3 lifecycle register

| Lifecycle | States | Audit prefix | State table (spec) | Code |
|---|---|---|---|---|
| Request | awaiting_confirmation, held, new, in_review, needs_information, pending_second_review; terminal converted, declined, duplicate, spam, withdrawn | `requests.request.*` | Requests spec 4.4 (T1 to T25) | `RequestStateTable.cs` |
| Public request link | disabled, enabled, expired, retired | `requests.intakelink.*` | Requests spec 5.3 (L1 to L6) | `IntakeLinkService.cs` |
| Work order | draft, pending_approval, approved, planned, scheduled, in_progress, on_hold, completed, closed; terminal cancelled, declined | `workorders.workorder.*` | WorkOrders spec 6.1 (WO1 to WO17) | `WorkOrderStateTable.cs` |
| Response clock | not_started, running, paused, stopped, breached (`ResponseClock.cs`; a breached clock still records when the response was met) | `workorders.clock.*` | WorkOrders spec 6.5 (CL1 to CL5) | `WorkOrderClocks.cs`, `WorkOrderClockBreach.cs` |
| Assignment | active, released, superseded | `workorders.assignment.*` | WorkOrders spec 6.2 (AS1 to AS5) | `WorkOrderAssignments.cs` |
| Approval round | pending, approved, declined, exempt_pending, exempt_approved, exempt_lapsed, superseded | `workorders.approval.*` | WorkOrders spec 6.3 (AP1 to AP7) | `WorkOrderApprovals.cs` |
| Checklist template version | draft, published, superseded, abandoned | `checklists.template.*` | Checklists spec | `ChecklistTemplateService.cs` |
| Inspection record | recorded, superseded | `checklists.inspection.*` | Checklists spec | `WorkOrderInspections.cs` |
| Signature | signed, superseded (system only) | `workorders.signature.*` | Checklists spec 10 | `SignatureService.cs` |
| Permit | current, cancelled, expired | `workorders.permit.*` | Checklists spec | `WorkOrderPermits.cs` |
| Closeout round | recorded, awaiting_verification, certified, verified, remote_verified, returned, superseded | `workorders.closeout.*` | Closeout spec 6.1 (V1 to V6) | `CloseoutService.cs` |
| Sealed record | open, sealed, sealed regulated | `workorders.workorder.sealed`, `workorders.addendum.*` | Closeout spec 6.3 (SL1 to SL5) | `CloseoutService.cs`, `CloseoutReopen.cs`, M041, M042 |
| Out-of-service episode | in_service or standby, out_of_service (awaiting sign-off flag), back in service | `workorders.closeout.*` | Closeout spec 10.1 (OS1 to OS3) | `CloseoutOutOfService.cs` |
| Correction request | requested, filed, declined | `workorders.correction.*` | Closeout spec 6.3 (SL3, SL4) | `WorkOrderCorrectionRequests.cs` |
| Comment | posted, hidden (visibility and edited are attributes) | `comments.comment.*` | Comments spec 5 (C1 to C7) | `CommentService.cs` |

Spec names win over requirement-entry names wherever they differ (fork F10; SF-7, SF-24, SF-29).

### 11.2 Requests and triage (as built)

| # | Transition | From | To | Who | Guards and timers |
|---|---|---|---|---|---|
| T1 | submit_public | - | awaiting_confirmation; new if safety-flagged | anyone with the link | form token, honeypot, minimum fill time, limits per address, link and contact |
| T2, T3 | submit_signed_in, submit_staff | - | new | `requests.create` | idempotent client id |
| T4 | confirm | awaiting_confirmation | new; held (unknown contact on a holding link) | the contact (emailed link) | single-use token, 48 h |
| T5, T6 | release_held, discard_held | held | new; spam | `requests.triage`; `requests.spam` | discard needs a reason; not on a safety concern |
| T7, T8, T9 | start_review, ask_information, provide_information | new / in_review / needs_information | in_review; needs_information; in_review | `requests.triage`; the requester answers | ask goes through a requester-visible comment |
| T10 | decline | new, in_review, needs_information | declined | `requests.triage` | reason required; refused on a safety concern (use T11) |
| T11 to T13 | propose, confirm, reject decline (safety) | triage states; pending_second_review | pending_second_review; declined; in_review | `requests.triage` | the confirmer is a different eligible reviewer (not the proposer, requester or linked-order assignee) |
| T14 | convert | triage states | converted | `requests.triage` and `work_orders.create` | one work order (row version, client id) |
| T15, T16 | merge, unmerge | triage states; duplicate | duplicate; new | `requests.triage` | reason |
| T17, T18 | mark_spam, restore_spam | triage states; spam | spam; new | `requests.spam`; `requests.administer` | reason; not on a safety concern; restore until purge |
| T19 | withdraw | awaiting_confirmation, new, in_review, needs_information | withdrawn | the requester | not after conversion |
| T20 | expire_unconfirmed | awaiting_confirmation | withdrawn | system | timer `intake.unconfirmed_expiry_days` |
| T21 | reopen | declined | in_review | `requests.administer` | reason |
| T22 to T24 | acknowledge, escalate, unflag safety | any open state | same | `requests.triage`; system (T23) | timer `requests.safety_ack_minutes` for T23; unflag needs a reason |
| T25 | purge | terminal | (removed) | retention engine | approved purge policy; audit row kept |

### 11.3 Work orders, closeout, verification and addenda (as built)

| # | Transition | From | To | Who | Guards and timers |
|---|---|---|---|---|---|
| WO1 | create | - | draft | `work_orders.create` | client id; template, request or follow-up origin |
| WO2 | submit | draft | pending_approval | the creator or `work_orders.edit` | only when approval applies |
| WO3, WO4 | approve | draft (no approval needed), pending_approval | approved | `work_orders.edit` from draft; `work_orders.approve` | the creator cannot approve their own order; clock starts if approval applied |
| WO5 | decline | pending_approval | declined | `work_orders.approve` | reason from the list |
| WO6 to WO8 | plan, schedule, unschedule | approved / planned / scheduled | planned; scheduled; planned | `work_orders.edit` | - |
| WO9 | start | approved, planned, scheduled | in_progress | `work_orders.execute` | start gate: legally required permit is a hard stop; internal permit and warn steps need a reason; assignee rules; implicit start on the 3-tap path |
| WO10, WO11 | hold, release | open states; on_hold | on_hold; prior status | `work_orders.execute` or `edit` | reason list; clock pauses and resumes |
| WO12 / V1 | complete (closeout) | in_progress | completed (round recorded, awaiting_verification or certified) | `work_orders.execute` and holding the order, or `assign` | only through the closeout route; level data, explicit finding, failure data when required, completer signature at every level |
| V2, V3 | verify, verify remotely | awaiting_verification | verified / remote_verified, order closed | `work_orders.verify`; `work_orders.verify_remote` | separation of duties; qualifications; remote only when no other eligible verifier |
| WO13 / V4 | return | completed (awaiting_verification) | in_progress | `work_orders.verify` | reason; round signatures superseded |
| WO14 / V5 / SL1 | close and seal | completed (recorded, certified) | closed (sealed or sealed regulated) | `work_orders.close`; system at verify or self-certification | cost snapshot; freeze triggers |
| SL2 | add addendum | closed | closed | `work_orders.correct` | reason; old value shown; frozen cost unchanged |
| SL3, SL4 | request, file or decline a correction | closed | closed | assignees or `work_orders.execute`; `work_orders.correct` | reason; decided once |
| WO15 / SL5 | reopen | closed (not regulated) | in_progress | `work_orders.reopen` | reason; window `closeout.reopen_window_days` (7); round and signatures superseded |
| WO16 | cancel | open states | cancelled | `work_orders.edit`, or the creator while draft | reason; refused with an open out-of-service episode |
| WO17 | import | - | closed | import (R7a, not built at `344590d`) | - |
| OS1 to OS3 | out of service, await sign-off, return to service | asset in service; out of service | out of service; in service | `work_orders.execute` on the order; verify signer or self-certifier | reason list; return needs a sign-off signature |
| C1 to C7 | post, edit, change visibility, hide, unhide, mention notice, post after seal | - / posted / hidden | posted; hidden | `comments.create`; author; `comments.administer` | edit window 15 min; one-way visibility; reason for hide and unhide; no delete |

### 11.4 Run 3 screen states

Each screen shows the states below. "As built" notes record where the build differs from the spec; everything else is as the spec says.

| Screen (route as built) | States | As built notes |
|---|---|---|
| scr-wrq-public-form (`/r/:token`) | loading; validation error (typed text kept); rate-limited (when to retry); unavailable (neutral, same for every bad link); error with Retry; photos not accepted | Photos section hidden unless a scanner is configured; no abuse link |
| scr-wrq-public-confirm (`/r/:token/sent`, `/r/confirm`) | received; confirmed; already confirmed; held; link not valid (generic) | values from navigation state only; token taken from the fragment |
| scr-wrq-public-status (`/r/status`) | loading; found; not found (one generic answer); reply sent; reply limit reached; withdrawn; resend accepted (always the same) | token from the fragment |
| scr-wrq-intake-admin (`/settings/requests/intake`) | list; not ready (missing items listed); enabled; off; expired; replaced (rotated, grace date); link shown once | reads need `requests.administer`; link limits are API-only |
| scr-wrq-queue (`/requests`, `/requests/mine`) | loading; empty; no results; denied; error; unavailable; safety pinned on every tab | no bulk actions; Spam tab only with `requests.spam` or `administer` |
| scr-wrq-detail, triage (`/requests/:id`) | loading; conflict (412 with the new state); not found; denied; unavailable; held photo ("Photo held: not yet scanned") | actions per permission; safety decline path shown |
| scr-wrq-convert (`/requests/:id/convert`) | ready; retired asset choice; already converted; conflict | prefilled work order title |
| scr-wom-list (`/work-orders`) | loading; empty; no results; error; unavailable; Awaiting verification view | search, saved views, bulk and CSV arrive in R7a |
| scr-wom-detail (`/work-orders/:id`) | loading; conflict (412 with server values); sealed (Closed panel with addenda, correction requests, follow-ups, retention banner, comments after closing); not found; denied; unavailable | comments after close appear twice (known) |
| scr-wom-my-work (`/work/my`) | loading; empty per tab; no results; error or unavailable; already taken (409, list refreshes); denied | tabs assigned, unassigned, recent |
| scr-wom-execute (`/work/:id`) | loading; not assigned to you (Take this job); on hold (Release); gate blocked (names what is missing); Closed (read-only with addenda); saving and failed with Retry, entry kept; denied; not found; unavailable | fits 320 px without sideways scroll (fixed in R4) |
| scr-wom-closeout complete mode (`/work/:id/closeout`, `/work-orders/:id/closeout`) | loading; ready; missing data (listed live); validation by field; conflict (412); saving and failed with Retry (body kept in memory only); denied; not found | bottom sheet at 480 px and below; Confirm is a button, never a form submit; 3 taps measured by the harness at 320 x 640 |
| scr-wom-closeout addendum mode (`/work-orders/:id/addendum`) | ready; not closed (refused); validation (reason, what, value); saved; file not attached (addendum kept) | a file-only addendum still needs a reason and a short description (F120) |
| scr-wom-closeout reopen mode (`/work-orders/:id/reopen`) | ready (days left); window expired (date shown, addendum offered); regulated (addenda only); denied | Reopen offered only from the sealed panel |
| scr-wom-verify (`/work-orders/:id/verify`) | loading; ready; not allowed (reason in words, who may); already decided (conflict); returned; denied; not found; unavailable | Verify button absent when the person may not verify; remote verify shown disabled with the reason |
| scr-sig-dialog (shared) | ready; wrong credential; throttled; session expired; not allowed; saved | shared device asks password or PIN; Part-11-style off by default |
| scr-cmt-thread (request detail, work order Details tab, execute) | loading; empty; error with Retry; unavailable; denied (no thread, no count); not found; posting; failed (text kept); draft restored; sealed (no edit); read-only; mention refused (generic) | no post rate limit, so no rate-limited state (F88); "Visible to requester" disabled with a hint on orders without a requester (F89) |
| scr-wom-print (`/work-orders/:id/print`) | loading; denied; unavailable | time entries, parts and QR added in R7a |

*Repo copy note (2026-11-06, Run 4 R8 docs, CO-6 AC6):* sections 11.5 to 11.8 add the Run 4 lifecycles and screen states **as built at `5c42baf`** (R7 close). Projects (R8, WOM-61 to 63) are marked "R8" and are to be confirmed against the code at R8 close. The section 11 text above the Run 3 note is unchanged and still matches the product-folder copy (`Wrenchwell_UI_Standard.md`, 2026-11-01). Every Run 4 audit name follows `module.entity.transition` and lives in one constants class per concern (fork K14): `SchedulingEvents` (`backend/src/Wrenchwell.Modules.Scheduling.Contracts/PmContracts.cs`), `ClockEvents` (`backend/src/Wrenchwell.Modules.Work.Contracts/ClockContracts.cs`) and `AutomationEvents` (`backend/src/Wrenchwell.Modules.Automation.Contracts/AutomationEvents.cs`). The structural tests `backend/tests/Wrenchwell.Tests.Structural/Run4RoundR*Tests.cs` check them against the stage 3 registry. The full state tables, with every guard, stay in the Run 4 functional specs (`docs/prebuild/FunctionalSpec_Wrenchwell_*_v1.md`) named in each row.

### 11.5 Run 4 lifecycle register

| Lifecycle | States | Audit prefix | State table (spec) | Code (constants; database guard) |
|---|---|---|---|---|
| PM schedule | draft, active, suspended; terminal retired | `scheduling.pmschedule.*` (created, edited, activated, suspended, resumed, retired) | PM spec 6 | `PmStates`; `PmScheduleService.cs`; M047 state trigger |
| PM change proposal (protected attributes, D6) | proposed; terminal approved, rejected, withdrawn | `scheduling.pmschedule.version_proposed`, `.version_approved`, `.version_rejected` | PM spec 6 | `PmProposalStates`; the approver is a different person with `scheduling.approve` |
| PM instance (one per target asset) | waiting, due_soon, generated, overdue, suspended, retired | `scheduling.pminstance.*` (created, completed, skipped, missed, rebased) | PM spec 6 | `PmInstanceStates`; `PmGenerator.cs`, `PmCompletion.cs` |
| PM cycle (one per instance and cycle key, D3) | open; completed, skipped, cancelled, consolidated, suppressed, missed, suspended_excluded. Frozen on its final outcome; completed goes back to open only when a non-regulated order is reopened (K47) | `scheduling.pmcycle.*` (generated, consolidated, suppressed, missed) | PM spec 7.2 | `PmCycleOutcomes`; unique (org, instance, cycle key); `tg_pm_cycle_frozen` |
| PM trigger | rows added, edited, removed (no state) | `scheduling.pmtrigger.*` | PM spec 5.2 | `PmTriggerKinds` calendar, meter, event |
| PM import batch | previewed; terminal committed, failed | `scheduling.pmschedule.created` / `.edited` (committing user as actor, source import_batch); the export is `scheduling.export.created` | PM spec 7.12 | M049 `pm_import_batch` state CHECK; a second commit answers 409 |
| Reminder (one row per item, threshold, due date, recipient) | claimed, sent, failed (re-claimed until `reminder_max_attempts`), suppressed | `scheduling.reminder.sent` (one per digest), `scheduling.inspection.reminded` | Inspections spec 5.2 | `ReminderService.cs`; M048 `uq_reminder_log_dedupe` |
| Clock template | active (each change publishes a new immutable version); terminal retired | `clocks.template.created`, `.versioned`, `.retired` | Clocks spec 6.1 (CT1 to CT4) | `ClockTemplateStates`; `ClockTemplateService.cs`; a published version is never edited (409) |
| Deadline clock on a work order | running, extended, breached; terminal satisfied, closed, transferred | `workorders.clock.*` (started, retargeted, breached, stopped; the Run 3 names reused, A2) | Clocks spec 6.2 | `DeadlineStatuses`; `DeadlineClocks.cs`; the clock keeps its template version and site zone for life |
| Clock extension request | requested; terminal approved, refused, withdrawn | `workorders.clock.retargeted` with a payload (CK-C2) | Clocks spec 6.3 | `ClockExtensionStatuses`; the requester never decides |
| Site time zone | one zone in force, history rows | `scheduling.sitetimezone.changed` | Clocks spec 7.1 | `site_timezone_history` (M046); stored due dates are never rewritten (K12) |
| Site calendar exception | live; retired | `scheduling.calendarexception.added`, `.removed` | Planning spec (PLN-08) | the M003 table reused; one live entry per date (K29) |
| Inspection instance (regulated, D21) | due, scheduled, performed, passed, failed; terminal sealed (Pass, then a DIFFERENT approver seals, K97) | `scheduling.inspection.*` (due, scheduled, performed, passed, failed, sealed, expired, reminded) | Inspections spec 6 | `InspectionStates`; `InspectionService.cs`; M051 and M052 state trigger; addenda only after the seal |
| Schedule change (append-only) | moved, refused | `scheduling.schedulechange.moved`, `.refused` | Planning spec 7 | M053 guard CHECKs (hard maximum, frozen week, not schedulable) |
| Schedule freeze (one week) | open, frozen, elapsed; break-in items | `scheduling.schedulefreeze.frozen`, `.thawed`, `.breakin` | Planning spec 7 | M053 `schedule_freeze` state trigger; `PlanningFreeze.cs` |
| Person availability | active, removed | `scheduling.availability.created`, `.edited`, `.removed` | Planning spec 7 | M053 no-overlap trigger |
| Automation rule | draft; enabled, disabled; terminal retired. Saves disabled; an edit of an enabled rule is a new version that runs only after it is enabled again (K136) | `automation.rule.*` (created, edited, enabled, disabled, retired, tested) | Automation spec 7 | M055 `tg_a_automation_rule_state`; `AutomationService.cs` |
| Automation rule version | inserted, never changed | part of `automation.rule.created` / `.edited` | Automation spec 4.2 | M055 insert-only |
| Automation run | pending, then executed or failed; inserted final: skipped, throttled, loop_blocked, dry_run | `automation.run.*` (executed, skipped, throttled, loopblocked, failed, dryrun); `automation.runlog.exported` | Automation spec 7 | M055 `tg_a_automation_run_state`; `AutomationEngine.cs` |
| Automation run action | pending, then done, failed or skipped | inside the run event | Automation spec 4.4 | unique (run, index) idempotency key |
| Automation engine (tenant kill switch) | running, paused | `automation.engine.paused`, `.resumed` | Automation spec 6.8 | M055 `automation_engine_state` |
| Project (R8) | draft, active, on_hold, closed, cancelled; closing a project closes no work order (K147, K149) | names per Projects spec 9 | Projects spec 6.1 | M056 (confirmed at R8 close: tg_a_project_state; routes /projects, /projects/new, /projects/:id) |

### 11.6 PM schedules and generation (as built, main transitions)

| # | Transition | From | To | Who | Guards and timers |
|---|---|---|---|---|---|
| PM1 | create | - | draft | `scheduling.create` | regulated PMs carry protected regulatory attributes |
| PM2 | activate | draft | active | `scheduling.edit` | instances created per target; next due computed in the site zone (`SiteDateMath`) |
| PM3 | edit (ordinary) | draft, active, suspended | same | `scheduling.edit` | audited with a version; assignees of open generated orders get one change notice (K55) |
| PM4 | propose, approve, reject, withdraw a protected change | active | same (new version on approve) | proposer `scheduling.edit`; approver `scheduling.approve`, a different person | reason required; a stale proposal is refused |
| PM5 | suspend, resume | active; suspended | suspended; active | `scheduling.suspend` | reason; resume re-bases and records the gap as `suspended_excluded` cycles (K54) |
| PM6 | retire | active, suspended | retired | `scheduling.administer` (regulated: only after an approved "Retire:" proposal, K33) | one decision per open order and clock: cancel, keep or convert |
| G1 | generate (sweep) | instance waiting or due_soon | generated (cycle open, order created) | system actor (Worker) | lead time; one order per cycle (INSERT ... ON CONFLICT DO NOTHING); at most `max_open_per_instance` open; per-organization advisory lock; `generation_cap_per_cycle` |
| G2 | generate now | as G1 | as G1 | `scheduling.generate` | same idempotency as G1 |
| G3 | catch-up after downtime | instance overdue | earlier cycles missed, one order for the latest | system actor | non-regulated only; a regulated PM generates its oldest due at once and is flagged overdue (K41) |
| G4 | complete | cycle open | completed; instance advances | order completion (listener) | fixed from the due date, floating from completion; a regulated early completion still counts from the previous due date (D11) |
| G5 | skip | cycle open | skipped | route `scheduling.edit`; regulated: requested by a `scheduling.suspend` holder, decided by a different `scheduling.approve` holder (K36) | reason; a regulated skip before generation is refused (K46) |

### 11.7 Automation rules and runs (as built)

| # | Transition | From | To | Who | Guards and timers |
|---|---|---|---|---|---|
| AR1 | create, edit | - ; draft, enabled, disabled | draft (saves disabled); a new version | `automation.create`, `automation.edit` | AND-only conditions over an allow-list; 1 to 3 actions (notify, assign to a team or queue, set an allow-listed field, create a Draft work order from a template); an unknown field, operator or value answers 422 |
| AR2 | enable, disable | draft, disabled; enabled | enabled; disabled | `automation.enable` | enable snapshots the enabler's verbs and sites (K137); an organization-wide rule needs the all-sites grant (K146) |
| AR3 | retire | draft, disabled | retired | `automation.administer` | terminal |
| AR4 | test (dry run) | any | same | `automation.edit` | writes only a dry_run run row plus `automation.rule.tested` and `automation.run.dryrun` |
| RN1 | run | event matched | executed, skipped, throttled, loop_blocked, failed | system actor, actor kind rule | guard order: engine paused, needs attention, scope, imports opt-in, loop chain and depth cap, conditions, regulated deny list, enabler permission, cooldown, duplicate, rate caps; retries then failed |
| EN1 | pause, resume | running; paused | paused; running | `automation.administer` | reason; events while paused are dropped, one note row per pause period |

### 11.8 Run 4 screen states

The states of each screen are the ones listed in `design/ui-spec/ui-spec.md` section 13 (the mockups). This table records the route as built and where the build differs. Every date carries its site zone label; every new route is lazy.

| Screen | Route as built | As built notes |
|---|---|---|
| scr-pm-list | `/scheduling/pm` | worker banner when the last sweep is older than `heartbeat_stale_minutes`; Export CSV with `scheduling.export` |
| scr-pm-form | `/scheduling/pm/new`, `/scheduling/pm/:id/edit` | regulated PM: protected fields locked, changes become a proposal; parent PM and exclusion roll fields (K52) |
| scr-pm-detail, scr-pm-meter-forecast | `/scheduling/pm/:id` (forecast panel `#meter-forecast`) | Cycles tab with outcomes; forecast labelled Forecast, "Not enough data" below 2 readings |
| scr-pm-change-review | `/scheduling/pm/changes`, `/scheduling/pm/changes/:id` | the spec route `/scheduling/pm/:id/changes/:proposalId` is not used; own proposal blocked |
| scr-pm-suspend | dialog on `/scheduling/pm/:id` | regulated guard; retire asks one decision per open order |
| scr-pm-lookahead | `/scheduling/pm/lookahead` | replaces the spec route `/scheduling/lookahead` (F35); the parts forecast tab says stock is not tracked |
| scr-pm-compliance | `/scheduling/pm/compliance` | replaces the spec route `/scheduling/compliance` (F35) |
| scr-pm-import | `/scheduling/pm/import` | the dry run preview writes only the batch row; commit is all or nothing |
| scr-pm-route-form | `/scheduling/routes/new`, `/scheduling/routes/:id` | stops reuse PM targets |
| scr-clk-template-list, scr-clk-template-form | `/clocks/templates`, `/clocks/templates/new`, `/clocks/templates/:id` | fields from Clocks spec 4.1, not the mockup's SLA-style fields (F30); a published version is read only, a change publishes a new version |
| scr-clk-wo-panel | panel on `/work-orders/:id` | extension request and decision inside the panel (CK-C2); no paused state for deadline clocks (CK-C1) |
| scr-ins-tracker-list, scr-ins-tracker-detail | `/scheduling/inspections`, `/scheduling/inspections/:id`; pre-use `/scheduling/inspections/preuse/:cycleId` | Passed, then Seal by another approver (K97); checks-due tab (IN-C7) |
| scr-pln-board | `/scheduling/board` | spec route `/planning/board`; drag through `@angular/cdk/drag-drop` in the lazy chunk; "Schedule to..." on every card; per-day list below 760 px |
| scr-pln-schedule-dialog | `/scheduling/schedule/:workOrderId` and embedded in the board and backlog | hard maximum refusal; break-in on a frozen week |
| scr-pln-availability | `/scheduling/availability` (crafts below it) | leave reason visible only to `scheduling.availability` holders |
| scr-pln-freeze | `/scheduling/freeze` | freeze and thaw need `scheduling.freeze` |
| scr-pln-backlog, scr-pln-readiness | `/scheduling/backlog`; readiness is a panel in the backlog and on the work order detail | parts show "not checked" until Run 5 |
| scr-pln-myday | `/scheduling/my-day`, a redirect to `/work/my` (K130) | phone first at 320 px; online only |
| scr-pln-print | `/scheduling/print` | CSV audited `scheduling.export.created` |
| scr-pln-calendar-exclusions | `/planning/calendar-exclusions` | one live entry per date (K29) |
| scr-pln-site-timezone | `/sites/:siteId/time-zone`, `/scheduling/time-zone` | confirm step; a change takes effect today only (K30) |
| scr-aut-rule-list, scr-aut-rule-form, scr-aut-rule-test, scr-aut-run-log | `/admin/automation`, `/admin/automation/rules/new`, `/admin/automation/rules/:id`, `/admin/automation/rules/:id/test`, `/admin/automation/runs` | one Administration menu item; kill switch banner on all four screens; run log CSV with `automation.view`, audited `automation.runlog.exported` |
| scr-prj-list, scr-prj-form, scr-prj-detail (R8) | `/projects` (one lazy parent, K151) | confirm at R8 close |

### 11.9 Run 5 parts, inventory and purchasing

**Menu.** One new group, **Parts** (id `parts`, `frontend/src/app/shell/menu.ts`), with these items in this order: **Parts**,
**Storerooms**, **Stock**, **Reorder**, **Parts to review**, **Vendors**, **Requisitions**, **Purchase orders**,
**Receiving**; and, when round R4 is verified (**R4 (contract; verify against code at Gate 4)**), **Counts** and
**Calibration**. Each item shows only with its permission (`inventory.view`, `inventory.edit` for Parts to review,
`purchasing.view` for the purchasing items). The word "inventory" is never a menu label or a screen heading; it is the
permission area and the module name only. A link is drawn only to a screen that is built.

**Screens and routes as built (R1 to R3).** Parts is one lazy parent `parts`; purchasing is one lazy parent `purchasing`.
Literal path segments come before `:id`.

| Screen | Route as built | As built notes |
|---|---|---|
| scr-prt-list, scr-prt-form, scr-prt-detail | `/parts`, `/parts/new`, `/parts/:id`, `/parts/:id/edit` | detail tabs Overview, Stock by bin, Ledger, Used on, Alternates and suitability, Attachments; cost columns only with `work_orders.view_costs`; hazard banner with a link to the safety data sheet or "No safety data sheet on file" |
| scr-stk-rooms | `/parts/storerooms` | "Storerooms and bins"; New storeroom creates bin MAIN; Close needs an empty location |
| scr-stk-ledger, scr-stk-adjust | `/parts/stock/ledger` | "Stock movements"; tabs All movements and Negative stock overrides; the dialog opened by "Post a movement" has modes Receive without PO, Adjust and Scrap; Reverse from a row; the Settings panel (Allow negative stock, a draft another administrator approves) |
| scr-stk-transfer-list, scr-stk-transfer-form | `/parts/stock/transfers`, `/parts/stock/transfers/new`, `/parts/stock/transfers/:id` | Save draft, Ship transfer, Receive at destination, Cancel transfer; an Aged chip on late transfers |
| scr-stk-reorder | `/parts/stock/reorder` | suggestions with reason chips and "Create requisition draft"; no cost columns |
| scr-prt-review | `/parts/review` | tabs Open and Decided; Link to part, Create part, Dismiss; "Critical asset" chip |
| scr-prt-label | `/parts/labels` | the print view of labels (QR and bar code) in a sandboxed frame, a Print button and a ZPL download |
| phone scan page (no mockup; part of scr-prt-detail) | `/parts/p/:code`, with a redirect from `/p/:code` | part with stock by bin, or bin contents; Retired and hazard banners; no sideways scroll at 320 px; an unknown or out-of-site code shows the same not-found page |
| scr-ven-list, scr-ven-form, scr-ven-detail | `/purchasing/vendors`, `/purchasing/vendors/new`, `/purchasing/vendors/:id`, `/purchasing/vendors/:id/edit` | contacts, insurance certificates with expiry, part links with one preferred, price history; the tax id field only for `purchasing.edit` |
| scr-req-list, scr-req-form, scr-req-approve | `/purchasing/requisitions`, `/purchasing/requisitions/new`, `/purchasing/requisitions/:id`, `/purchasing/requisitions/:id/approve` | Approve is disabled with the reason the server gives ("You raised this requisition"); "I have seen the related requisitions" before approving a possible split |
| scr-po-list, scr-po-form, scr-po-detail, scr-po-print | `/purchasing/orders`, `/purchasing/orders/:id`, `/purchasing/orders/:id/edit`, `/purchasing/orders/:id/print` | Record send, Print view, Download CSV, Revise, Short-close, Close order, Cancel order |
| scr-wiz-po-receive | `/purchasing/receiving/new/step/:n` (a redirect from `/purchasing/receiving/new`) | five steps: Find the order, Count what arrived, Check differences, Put away, Review and receive; 320 px; needs `purchasing.receive` |
| scr-rcv-list | `/purchasing/receiving` | filter Held; Approve, Decline, Return to vendor on the line |
| scr-cnt-list, scr-wiz-cycle-count, scr-cnt-review | `/parts/counts`, `/parts/counts/new/step/:n`, `/parts/counts/:id/review` | **R4 (contract; verify against code at Gate 4):** four steps, blind count copy "Blind count: the expected quantity is hidden." and "Enter 0 if the bin is empty."; 320 px |
| scr-cal-list, scr-cal-record | `/parts/calibration`, `/parts/calibration/new`, `/parts/calibration/:id` | **R4 (contract; verify against code at Gate 4):** Overdue banner; measuring instrument flag on the asset form; asset detail Calibration tab |

The work order parts panel (`features/work-orders/wo-parts.ts`) keeps its existing accessible names and gains the buttons
Reserve, Unreserve, Issue, Return, Substitute, Not used, Request purchase, and an availability pill per line
("Available 6", "Short 2", "Not checked"). The planning readiness panel shows the parts reason text.

**UI words.** Use exactly: **Part**, **Storeroom**, **Bin**, **On hand**, **Reserved**, **Available**, **On order**,
**In transit**, **Issue**, **Return**, **Scrap**, **Adjust**, **Transfer**, **Requisition**, **Purchase order**,
**Receipt**, **Backorder**, **Count**, **Variance**, **Calibration**. Quantities show their unit. Costs are in USD and shown
only with `work_orders.view_costs` (purchase prices with `purchasing.order`).

**Copy rules.**

- Wrenchwell sends nothing to a vendor. Never write "sent to the vendor", "emailed to the vendor" or "transmitted". The
  action is **Record send**, the state is shown as **Recorded as sent**, and the dialog says "This records that you sent
  it. Wrenchwell does not send anything to the vendor."
- The purchase order output is the **Print view** (HTML printed by the browser) and **Download CSV**. Never "print view" as
  "PDF", never the word "PDF" anywhere in Run 5 screens, cards or help; never "print" as a record that something was printed
  for a part label (no print record is kept).
- Never "compliant", "compliance" as a claim, or "certified" for a calibration record, a count, a substitution or a
  receipt. Calibration and substitution are record-keeping aids.
- A permission refusal gives the server's reason in plain words; the client does not re-derive the rule.
- Demo and viewer cards avoid the words offline, PDF, push, later release, and by pattern "prevent" and "safety".
- Dates carry the site's zone label. Phone screens (receive, issue, count, scan result) have no sideways scroll at 320 px.

**Form keys.** Every new `data-ww-form` name is held in one exported constant per feature (`INVENTORY_FORMS` in
`parts-models.ts`, `PURCHASING_FORMS` in `pur-models.ts`, and the `wo-part-issue`, `wo-part-return` and
`wo-part-substitute` keys in `work-orders/form-keys.ts`); Cancel clears its draft key.

### 11.10 Run 6 reporting conventions

*Added 2026-11-10 (Run 6 R4c docs, O4), as built at `60bad65` (R4b). Additive: no earlier text in this standard is changed.*
Sources: Addendum D23, D28, A11, A12; forks K293, K295, K309, K317, K320, K321, K331. The screen states of each screen are the
ones in `design/ui-spec/ui-spec.md`; the routes are in `frontend/src/app/features/reports/reports.routes.ts`.

**Menu.** One new group, **Reports** (id `reports`; the `MenuGroup.id` union was widened on purpose, K293), placed between
Parts and Administration, with these items in this order: **Dashboards**, **Report catalog**, **Report builder**, **Saved
reports**, **KPI library**, **Targets** (also highlighted on Budgets and KPI alerts), **Schedules**, **Data quality**,
**Compliance**, **Audit packets**, **API and webhooks**, **Imports and exports**. The group and each item show only with
the server's decision (below); a person with `reports.view` alone sees the group with **Dashboards** only. The labels Data
quality and Compliance are kept although Assets and Scheduling have items of the same name: the group tells them apart.

**One lazy parent.** Every Reports screen is a child of ONE lazy route `reports` (`loadChildren`, guard `reports.view`);
each child is itself lazy. The initial bundle is never raised for reporting. Home (`/`) is a small lazy switch: the role
dashboard for a person with `reports.view`, otherwise the card page, which stays reachable at `/home/links` titled **Home
(links)** (D28). The Home role dashboard keeps the organization-name heading (existing demo selector).

**Server-decided access flags.** The client asks `GET /api/v1/reports/access` once per sign-in and reads its flags
(`dashboards`, `catalog`, `draftKpi`, `approveKpi`, `editTargets`, `export`, `exportCsv`, `recompute`, `budgets`,
`operations`, `create`, `alerts`, and `viewCosts` as `all`, `some` or `none`). Menus, buttons and guards use these flags;
the client never re-derives a reports rule from permission keys. Per-record decisions come from the record's own answer
(for example `canSend` on the executive summary, `canRequestPacket` on a work order, asset or PM schedule,
`approveBlockedReason` on a requisition). Every link a tile, catalog row or delivery carries is a frontend route the server
sends (K320, K329). A refusal shows the server's reason in plain words.

**"As of" label.** Every figure read from a stored snapshot (KPI trend, dashboard tile, operations page, executive summary,
KPI library latest value) carries **As of <time>** in a `.ww-asof` line, with the definition version where shown. Live
figures say **Live as of <time>**. Operational lists and catalog report runs are live and carry no snapshot label (K320).

**"Not available for your role".** A figure the person may not see (a cost KPI without `work_orders.view_costs` at every
site in scope, a shared tile from a source they lack) shows **Not available for your role** in place of the number: never
0, never a blank chart. The other reason texts are fixed: **No data** (nothing in scope for the period), **Definition only,
not yet computed** (no calculator in this release), **No history yet** (before the first snapshot).

**"Not set up".** A report, tile or compliance report that depends on something the organization does not have (the
permit register, the hold workflow, a data-quality kind without its source, a budget never entered) shows **Not set up**
with one line of detail from the server; never a zero and never an empty table that reads as "all clear".

**Charts are hand-written SVG.** No chart library. Three small components in `features/reports/charts/` (`ww-sparkline`,
the bar chart and the trend line with its target line), loaded lazily with the screens that use them. Each chart has
`role="img"` and a name; the figure is always printed beside it and a **Values behind the chart** table carries the same
numbers, so a chart is never the only carrier of a value. A period without a value is a gap, never drawn as 0. The chart
draws exactly what the server returns (targets included, K296).

**Phone.** Dashboards, the operations page and the report viewer have no sideways scroll at 320 px.

**Form keys added in Run 6.** Held in one exported constant per feature; Cancel clears its draft key:
- `REPORTS_FORMS` (`features/reports/reports-models.ts`): `kpi-version-form`, `kpi-version-reason`, `kpi-settings-form`,
  `kpi-target-form`, `rpt-recompute-form`, `rpt-budget-form`, `rpt-budget-retire`, `rpt-dash-edit-form`,
  `rpt-dash-share-form`, `rpt-builder-form`, `rpt-share-form`, `kpi-alert-form`, `rpt-schedule-form`, `rpt-exec-send-form`,
  `rpt-packet-form`, `wh-subscription-form`;
- `ONBOARDING_FORMS` (same file): `onb-skip-form`, `onb-headers-form`;
- `SANDBOX_FORMS` (`features/operator/sandboxes.ts`, operator console): `sbx-create-form`, `sbx-reset-form`.

The measured form count in `shell/form-keys.spec.ts` (`MEASURED_FORMS`) moved from 305 to 334 over Run 6 (K295, K310, K321,
K331); the count also includes forms rendered with a key passed into shared components.

**Copy rules (in addition to 11.9).** Reports are record-keeping aids: never "compliant" or "certified" as a claim. The
scheduled email is a link: never "attached", never "PDF" (print view and CSV only). Webhooks are pulled: the screen says
"Events are available to pull; sending to your URL is not enabled", and the URL field is labelled "Address kept for your
tooling". A webhook secret is shown once ("It is not shown again"), with a Copy secret button.

---
*Podium 2 - Wrenchwell_UI_Standard.md v2 (2026-11-01, section 9 and 1b added) - v1 created at onboarding (2026-10-30) from Podium2_UI_Standard_Template.md v1.0*
