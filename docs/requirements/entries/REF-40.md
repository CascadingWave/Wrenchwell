---
id: REF-40
title: "Industrial process shutdown variant on the clock chain"
module: "Pack C Refrigerant (REF)"
priority: Must
phase: run14
slice: "F5"
round: "R4"
status: Resolved
source: "F5 file row REF-40 (F5-REF-40-1..3); grounding G3 (REF-40, REF-29-3)"
tag: NET-NEW
decisions: ["RR12", "RR13", "RR27", "RR29"]
owner-overlap: "REF-29 (R3: clock templates as content, `variants` key added here), REF-36 (recompute and correction path), REF-46 (cap 180 and 270), REF-54 (R5 second request), REF-73 (R7 who may decide)"
screens: ["refrigerant/exceedances/:id (summary and clocks panel: decision form)"]
components: ["work_order_clock.variant (M251)", "clock_template_version.variant_cap_days (M252; variant_length is R3 M241)", "ClockVariantService.ChangeVariantAsync", "POST /clocks/instances/{id}/variant", "POST /refrigerant/exceedances/{id}/decisions", "clock_templates manifest key variants"]
---

# REF-40 - Industrial process shutdown variant

## Requirement

**Industrial process shutdown variant.** Each clock chain stores whether an industrial process shutdown is required, who decided it, when and why. The default is **no**. Changing it later is an audited addendum that recomputes the due dates (REF-36). The source does not say who decides or limit it by category [S84 84.106(d)]. Acceptance (F5): a chain with "shutdown required" shows 120-day due dates; changing it back recomputes and keeps both; the reason is mandatory.

Priority: Must (Pack-1). Source (F5): S84 84.106(d), (e)(1), (f); S82 82.157(d), (e), (f). Open question: who decides; any category limit (Q6). The product records the decision and does not answer Q6.

## Grounding

Tag: NET-NEW (engine), PARTIAL (recording). Source: G3 REF-40 and REF-29-3.

- No variant concept exists in template, version or clock (nothing found for variant or shutdown in Work, Work.Contracts, `Data/HandWritten/Run4Clocks.cs`, `Run9Clocks.cs`).
- Reusable: recompute with kept pauses (`DueWithPausesAsync`); a correction row keeps old and new (`work_order_clock_correction`).
- G3 option 1 (chosen, RR12): per-version `variant_length` (R3 adds it, M241) and `variant_cap_days` (R4), clock column `variant` (null or shutdown), computed in clock creation, changed by an audited `ChangeVariantAsync`. Option 2 (two templates and a retarget) is rejected: the start key contains the template id, so a replay after the swap could duplicate.
- The decision (who, when, why) lives on the exceedance record as a `decision` entry (regulated record, human actor); the clock holds the variant and the audit.

## Design

- M252: `variant_cap_days int null` on `clock_template_version` (`variant_length` is added by R3 in M241); M251: `work_order_clock.variant` with CHECK; M255: correction `kind` `variant`.
- Manifest: the `clock_templates` item may carry `variants: [{code: "industrial_process_shutdown", value, cap_days?}]`; the handler (R3 owns the other keys) validates and the provisioner writes the version columns; values (120, cap 270) are content with citation, not code. Templates without a variant (follow-up 10 days) have none: a chain with shutdown shows variant lengths only where content has one.
- Record field `shutdown_required` (default false) is the chain flag and changes only by a `decision` entry `shutdown_required` or `shutdown_not_required` with `reason` 10 to 500, approver `refrigerant.approve`, person only (`POST /refrigerant/exceedances/{id}/decisions`). The service then calls `ChangeVariantAsync` for every OPEN clock of the chain (running, extended, paused, breached) in the same transaction; satisfied and closed clocks are untouched; clocks started later read the flag at start.
- `ChangeVariantAsync(clockId, variant, reason, actor)`: recompute the due with the variant length and the variant cap, keep pauses, write a correction row with old and new due, audit `clocks.clock.variant_changed`; a breached clock whose new due is in the future returns to running only through this audited path; a due moved earlier can breach at the next job; nothing closes. The generic route `POST /clocks/instances/{id}/variant` does the same for a person with `clocks.administer` plus the verb from `clock_governance`.
- Cap interplay: the request cap of REF-46 reads the variant (180 or 270).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Compliance lead lens: shutdown is a business and safety judgment; the app records who made it and why, it must not guess [INF].
- Counsel lens: no category limit is collected (Q6); the pack imposes none [U].
- Operations lead lens: switching to 120 days must be visible on every list, never only on the clock page [INF].

## Acceptance

### REF-40-AC1: shutdown required shows the variant due dates (source acceptance)
- **Given** an exceedance at RK-1A with start 2027-03-01, a repair clock due 2027-03-31, shutdown default no
- **When** Elena Marsh posts a decision `shutdown_required` with reason "Rack feeds the blast freezer; shutting it for repair is required per plant manager"
- **Then** the repair clock shows variant "industrial process shutdown" and due 2027-06-29 (1 March plus 120 days from content), the old due 2027-03-31 is kept in a `variant` correction row and shown, the follow-up clock (no variant in content) is unchanged, `clocks.clock.variant_changed` and `refrigerant.exceedance.decision_recorded` are written with her id and reason

### REF-40-AC2: changing it back recomputes and keeps both; reason mandatory
- **Given** the chain of AC1 on 2027-04-10
- **When** Elena posts `shutdown_not_required` with an empty reason, then with reason "Plant manager confirmed the freezer can run on the standby rack"
- **Then** the first is 422 and nothing changes; the second recomputes the due to 2027-03-31, the clock is `breached` at the next job (not closed), the chain now holds two variant rows (to 2027-06-29 and back to 2027-03-31) both visible, and each decision entry is kept

### REF-40-AC3: default is no
- **Given** a new exceeding addition on appliance RK-4
- **When** the chain is created
- **Then** `shutdown_required` is false, every clock has variant null, and no decision entry exists

### REF-40-AC4: a pause is kept when the variant changes
- **Given** a repair clock with 12 days left that was paused by a mothball and resumed with `paused_total_days` 92
- **When** the variant is changed to shutdown
- **Then** the new due equals the variant due plus the kept pause days, the pause rows are unchanged, and the correction row shows both dates

### REF-40-AC5: who may decide, and who may not (negative)
- **Given** Tom Becker (planner, no `refrigerant.approve`), an automation rule and an API key
- **When** each posts a decision `shutdown_required`
- **Then** Tom gets 403, the rule and the API key are refused with `refrigerant.exceedance.action_refused`, the flag, clocks and due dates are unchanged

### REF-40-AC6: replay and concurrency
- **Given** Elena's decision sent twice with the same operation id, and Elena and a second approver posting opposite decisions at the same time
- **When** the calls arrive
- **Then** the first pair writes one decision entry and one variant correction (the replay returns the stored result); in the race one wins and the other gets 409 `already_decided` with the winner shown, and the due dates match the winning decision

### REF-40-AC7: a template with no variant refuses
- **Given** a clock whose template version has no `variant_length`
- **When** the generic variant route is called for it
- **Then** the response is 422 `no_variant_on_version`, nothing changes

### REF-40-AC8: isolation with negative control
- **Given** Alpha's clock and Nadia Cole of organization Bravo, and Ravi Shah with `refrigerant.approve` only at Depot South
- **When** each posts the variant decision on Alpha's Harbor chain
- **Then** both get 404 with the same body and no data changes; negative control NC1: Elena at Harbor decides, 200; NC2: Bravo's approver changes Bravo's own clock, 200

## Deferred

Any category limit on who may use the variant (Q6) and the practitioner wording of the decision form are not built. The 82.157 set variants are content in the same key.
