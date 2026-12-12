---
id: MOB-25
title: "Slow or intermittent connections: keep the draft, retry, restore the screen"
module: "Mobile (MOB)"
priority: Must
phase: run3
slice: S2
status: Closed
resolution: "R7 (R7a red f66cc0f; R7 code commit); full suite 4111 passed (r7_full) with the one stale count fixed and re-run 47/47, frontend 776/776, E2E 168 (e2e_r7_full2 158 plus r7a/r7b/shell-ux1 re-run in full), 0 failed requests on 41 Run 3 pages, initial bundle 599.96 of 600 kB; on the Developer stack; resolved, not yet live-verified by the orchestrator"
source: "Business_Requirements Module E line 55; grounding_B2 MOB-25; Architecture Addendum Run 3 D16"
parent: "MOB-04 (connection-drop message), MOB-07 (saved or failed with retry), MOB-08 (idempotent retries)"
decisions: ["D16", "R-5", "R-12"]
owner-overlap: "MOB-08 owns the client operation id; Run 2 C-04 owns the sessionStorage restore mechanism; each S2 screen opts in"
screens: ["scr-wrq-public-form", "scr-wrq-detail", "scr-wom-execute", "scr-wom-closeout", "scr-cmt-thread", "scr-wom-add", "scr-wom-time-add"]
components: []
---

# MOB-25 - Slow or intermittent connections: keep the draft, retry, restore the screen

## Requirement

The web app works on a poor connection and recovers without losing the screen: a failed save is shown as failed, never as saved; the typed text stays; Retry sends the same operation once; a reload returns the user to the same route with the unsaved text restored and a "draft restored" notice. 1a only; full offline is later (no service worker, no offline sync). This row is verified last in the run, across every S2 form: public intake form, request triage and decline forms, work order add, closeout, time entry, checklist step save, comment. REUSE: `X-Client-Operation-Id` idempotency (`backend/src/Wrenchwell.Api/Infrastructure/ClientOperations.cs`, MOB-08), the Run 2 form restore in `frontend/src/app/shell/restore-form.ts` (sessionStorage, per user and route, TTL 30 minutes, opt-in per `data-ww-form`), and `DirtyTracker`. NET-NEW: a shell connection banner, a save-failed state with Retry on S2 forms, per-step checklist save, and the opt-in of each S2 form. CO-B (radio restore) must be fixed before any radio form opts in. Drafts are session-scoped, cleared at sign-out and idle timeout; the public form stores no personal data on the device (R-5).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Rosalie Thibodeaux [SME]: the page reloads when the phone wakes in a mechanical room; checklist progress saves per step so a reload loses at most one step [V grounding_B2 MOB-25].
- Priya Nair [SME]: the draft store must not outlive sign-out or a shared-device session; clear on sign-out and idle timeout; passwords, codes and public-form personal data are never stored [V grounding_B2 MOB-25; R-5].
- Compression of phone photos before upload matters more than the limit on a 3G link [V grounding_B2 WRQ-03 edge case]; no image library exists (grounded by search), so a browser-side canvas resize is the lean, [U] until the Developer confirms.
- Verified by emulation and the Playwright phone project only; real devices and networks are human-owed (grounding_C).

## Acceptance

### MOB-25-AC1: Failed save keeps the text and says so (every S2 form)

- **Given** the connection drops while a user types on any S2 form (public intake, triage decline reason, work order add, closeout, time entry, comment)
- **When** they tap Save
- **Then** the screen shows "Not saved, no connection" with a Retry button, the entered text is kept, and no success message appears

### MOB-25-AC2: Retry stores exactly once

- **Given** the failed save above and the link returns
- **When** the user taps Retry (and, in a second case, taps Save again after a timeout that actually reached the server)
- **Then** exactly one record exists (same client operation id), the screen shows Saved, and one audit event exists

### MOB-25-AC3: Reload restores route and draft

- **Given** a technician on scr-wom-execute with unsaved note text, reloading on a poor link
- **When** the page returns
- **Then** the same work order route opens, the unsaved text is back with "draft restored", saved checklist steps are as saved, and nothing from another user or route is restored

### MOB-25-AC4: Drafts do not outlive the session (negative)

- **Given** drafts in session storage and a different user signing in on the same browser, then sign-out, then idle timeout
- **When** each happens
- **Then** the other user sees no draft, sign-out clears all drafts, and the public intake form leaves no name, email or phone in any browser storage

### MOB-25-AC5: Phone

- **Given** a 320 px viewport on the phone project with the network throttled
- **When** the above flows run
- **Then** the banner and Retry are visible without horizontal scroll, target size follows MOB-15, and a Saved confirmation is announced

### MOB-25-AC6: Radio form restore (guard, depends on CO-B)

- **Given** a form with radio options opted in to restore
- **When** the page reloads
- **Then** the chosen option is restored and only that radio fires change

## Out of scope here

Full offline, service worker, offline creation (1b, Run 8); conflict resolution of concurrent edits (existing 412 behaviour).

## Open questions

- Client-side photo compression method and size target: Developer decides and records.

## Test notes

e2e: phone project with network offline and throttle for each S2 form listed; idle-gap test (grounding_C lesson). Disclose any edit to existing tests. Last verified in R7 across all forms.
