---
id: INV-12
title: "Negative stock blocked, permitted override reported"
module: "Parts, inventory and purchasing (INV)"
priority: Must
phase: run5
slice: S4
status: Closed
resolved: 2026-11-07
source: "Runs/Run5/work/grounding_B.md section 1 row INV-12, global constraint DD1/PD5, ambiguity A11; grounding_A.md sections 2.4, 2.7, 2.10; docs/requirements/modules/cmms-business-requirements-D-parts-inventory-purchasing.md (INV-12); Addendum Run 5 D5, D11, D23, D29, RS1"
parent: "INV-12 (Module D). Round R1. Evidence CMP, SME:GH, RT; PR03 5.1; DD1 approved; PD5 accepted."
decisions: ["Addendum D5", "Addendum D11", "Addendum D23", "Addendum D29", "DD1", "PD5", "A11", "RS1", "RS9"]
owner-overlap: "INV-11 ledger (the block sits on the ledger append), INV-15 issue at execution (R2), INV-28 count posting, INV-33 stock import, Run 8 offline accept-at-sync (design now, not built)"
screens: ["scr-stk-adjust", "scr-stk-ledger"]
components: ["insufficient-stock refusal message", "override section in the adjust and issue dialogs (permission-gated)", "negative stock override report tab", "negative_stock_override view and CSV export"]
---

# INV-12 - Negative stock blocked, permitted override reported

## Requirement

Full source text: "**Negative stock is blocked** by default online; a permitted override needs a reason and is reported. **Offline issue (1b):** an issue made offline is **accepted at sync** even if it drives stock below zero; the transaction is flagged, the negative balance is reported for cleanup, and the block applies to online entry only (PR03 5.1) *(accepted by the Orchestrator 2026-10-31, PD5: Gwendolyn wants a hard block at zero; Rosalie wants take now, record later)*."

Run 5 scope (grounding_B1): the online block, the permitted override with reason, and the report. Offline accept-at-sync is Run 8; the flag and cleanup-report fields are designed now so Run 8 needs no schema rewrite.

Screens: scr-stk-adjust (refusal message; an override section visible only to holders of inventory.override when the tenant rule allows it), scr-stk-ledger (a tab "Negative stock overrides"). Permission area: inventory (override is a sensitive action, D23; export for the report CSV).

REUSE (confirmed paths, grounding_A): rule data `RuleLookup` and the seeded rule sets in `backend/src/Wrenchwell.Data/Seed/system-seed.json` for the tenant setting (the mechanism for "allow negative stock", grounding_A 2.7 item 2); the verb `override`, which already exists in the permission CHECK (M046); the list export idiom `CsvText` in `Work/WorkExports.cs` (formula-neutral, UTF-8 BOM, site-filtered, one audit event with filter and row count, never rows); `IAuditWriter`. NET-NEW: rule `inventory.allow_negative_stock` (default false) seeded in rule data, the guard in the ledger append, the override fields on `stock_transaction` (override flag, override reason; the negative-balance flag reserved for Run 8 shares the column set), the view `negative_stock_override`, the report tab and its export, the audit event `inventory.stock.override`.

Decision (D11, RS1): a stock-reducing transaction (issue, scrap, adjust down, transfer_out, a reversal that reduces) that would take a bin's on hand below zero is REFUSED with 409 `insufficient_stock` by default. An override needs ALL of: the tenant rule `inventory.allow_negative_stock` is true, the caller holds inventory.override at the site, a non-empty reason is supplied, and the transaction is flagged as an override. A successful override writes the row with the override flag and reason, audits `inventory.stock.override` (in addition to the kind event), and appears in the report. The block tests the bin's on hand only; whether stock reserved for another order may be issued is decided by INV-15 in R2 [INF]. The override report lists the balance, the part, bin, actor, reason, time and work order and is read by supervisors and auditors (inventory.view) and exported with inventory.export. Concurrency: the check and the insert happen under the balance row lock, so two concurrent issues of the last unit cannot both pass (D5, D29).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Storeroom defaults are "orchestrator default, to confirm with a practitioner". Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Gwendolyn Hebert [SME]: wants a hard block at zero [V grounding_B1, PD5]; override abuse is the failure mode, so the override is a separate permission with a reason and a report [V grounding_B1].
- Rosalie Thibodeaux [SME]: take now, record later; the online block must therefore say plainly what to do (ask the storeroom, or get a supervisor to override) rather than just fail [V PD5; INF for the wording].
- Ruling RS1 (conservative, Ruling for Owner): refuse by default; override needs its own permission, a reason and a report row [V Addendum section 7].
- Bulk issue of consumables [V grounding_B A17, persona]: not built; no loophole through this override. The persona accepts it only as an explicit rule, listed as a future part flag.
- The setting may be changed only by an administrator and a change is audited (existing `SettingsService` or rule-data version pattern); who may change it [U]: lean inventory.administer.
- Supervisor baseline holds inventory.override; Storeroom does not (registry) [V registry].
- Offline cleanup report (Run 8) [INF]: the override view already selects rows with the negative-balance flag, so a later accept-at-sync only sets the flag with actor kind sync.

## Acceptance

### INV-12-AC1: Issue below zero refused by default

- **Given** 2 on hand and the default rule (`inventory.allow_negative_stock` false)
- **When** an issue of 3 is posted by a user who holds inventory.issue
- **Then** the answer is 409 `insufficient_stock` with a message stating On hand 2 and the shortfall 1, no row is written, the balance stays 2, and the dialog tells the user to ask the storeroom or a supervisor

### INV-12-AC2: Every reducing kind is guarded

- **Given** the same default
- **When** a scrap of 3, an adjust of -3, a transfer_out of 3 (service level) and a reversal of a receive that would go negative are posted against 2 on hand
- **Then** each is refused with 409 `insufficient_stock` and no row is written

### INV-12-AC3: Override with all conditions

- **Given** the tenant rule set to true, a user with inventory.override, 2 on hand
- **When** they post an issue of 3 with the override flag and the reason "emergency repair, count follows"
- **Then** the row is written with the override flag and reason, on hand is -1, `inventory.stock.issued` and `inventory.stock.override` are audited with the reason, and the row appears in the override report

### INV-12-AC4: Override each missing condition (negative)

- **Given** the rule false with an override-holder; the rule true with a user lacking inventory.override; the rule true and permission held with no reason
- **When** each posts the same below-zero issue with the override flag
- **Then** the first answers 409 `override_not_allowed`, the second 403, the third 422 on the reason; nothing is written in any case

### INV-12-AC5: Override on a plain request is not implied

- **Given** the rule true and a user holding inventory.override
- **When** they post a below-zero issue WITHOUT the override flag
- **Then** the answer is still 409 `insufficient_stock`; the override is always an explicit, separate choice

### INV-12-AC6: Double issue of the last unit (negative)

- **Given** 1 on hand and two parallel issue requests for 1 with different `X-Client-Operation-Id` keys, the rule false
- **When** both execute together
- **Then** exactly one succeeds, the other is 409 with the same clear message, on hand is 0

### INV-12-AC7: Idempotent retry of a refused or accepted request

- **Given** an override issue with key K, and a timed-out client
- **When** the request is retried
- **Then** the first result is returned and one row, one override event and one report line exist; a retried refusal returns the same refusal

### INV-12-AC8: Override report

- **Given** three override rows over two sites and a supervisor with inventory.view at one site
- **When** they open the "Negative stock overrides" tab and filter by date, part and actor
- **Then** only that site's rows show with balance, part, bin, actor, reason, time and work order; rows are never editable; a user without inventory.view gets 403; out-of-site rows are absent

### INV-12-AC9: Report export

- **Given** the report and a user with inventory.export
- **When** they export it
- **Then** the CSV is formula-neutral, UTF-8 with BOM, filtered to their sites, has no cost columns without work_orders.view_costs, and writes one `inventory.export.created` event with the filter and row count and no rows; a user without inventory.export gets 403

### INV-12-AC10: Cross-tenant isolation (negative)

- **Given** override rows in organisation A and a user of organisation B
- **When** B requests the report, an A override row by id, or posts against an A bin
- **Then** B sees only its own rows, the A row and bin answer 404 with the same body as a missing record, and an owner-context negative control proves the isolation test is not blind

### INV-12-AC11: Setting change is audited and administrative

- **Given** the rule `inventory.allow_negative_stock`
- **When** an administrator turns it on, and a non-administrator tries to
- **Then** the change is versioned and audited (actor, old, new), the non-administrator gets 403, and the default for a new organisation is false

### INV-12-AC12: Reserved fields for Run 8

- **Given** the ledger schema
- **When** a structural test reads it
- **Then** a negative-balance flag and the override reason exist, the `sync` actor kind is accepted by the CHECK but no online endpoint can write it, and the override view selects flagged rows

### INV-12-AC13: Phone message at 320 px

- **Given** a technician on a 320 px phone whose issue is refused
- **When** the message shows
- **Then** it fits without horizontal scroll, shows On hand and the shortfall, offers "Ask storeroom" text (no action beyond the message in R1), and the override section is not shown to a user without inventory.override

## Out of scope here

Offline issue accepted at sync and the negative-balance cleanup workflow (Run 8); bulk issue of consumables (future part flag, A17); automation rule event `stock.low` (deferred, D30); reserved-stock issue rules (INV-15, R2); AI never changes a stock figure (no AI actor kind exists, see INV-11).

## Open questions

- Who may change the tenant rule: lean inventory.administer.
- Whether stock reserved for another work order may be issued without an override: decided with INV-15.

## Test notes

unit: guard function (on hand, quantity, rule, permission, reason) truth table. structural: rule `inventory.allow_negative_stock` seeded with default false and no literal threshold in code (`RuleGovernedLiteralTests`), override view exists, sync reserved. integration (`Run5/`): each refusal and the override path, parallel last-unit issue, idempotent retry, report filters and site scope, export, 403 and 404 cases, audit written. isolation: part of the ledger isolation class with negative control. frontend vitest: dialog override section gating. E2E `run5-r1.spec.ts` desktop (refuse, override, report) and `@phone`.

## Closure

Resolved in Run 5 R1 and R2: negative stock refused by default (409 insufficient_stock with the bin quantity), the override needs the rule (two administrators, K190), inventory.override at the site and a reason, on the stock screens and on the work order Issue; override report and CSV. Evidence: R1NegativeStockTests, R2PartLineTests, run5-r1 E2E. Disposition: resolved, live-verified.
