---
id: CO-R6-7
title: "Run 5 leftovers: negative_override CHECK, held-value approval level, route verb declaration, event literal, FK validation, receipt-line expiry trigger, requisition approve guard"
module: "Carry-overs (CO) - Inventory ledger, Purchasing, Work routes"
priority: Must
phase: run6
slice: S5
status: Closed
resolved: 2026-11-09
resolution: "Run 6 R4, commits 6baaf00 (backend) and the R4b commit (K323-K334): built and verified red then green (R4 integration, structural, vitest, E2E run6-r4 4/4 with 0 failed requests on 16 page checks; affected chains run6-r1/r2/r3 and Run 5 green). Partial items as written in the change set section 6 and the register (no PDF; webhook push disabled by design (RS6); BI views installed mode only and organization-wide (RS8); sandbox created by the operator only (RS7); people not imported (invitations manual)). Disposition: resolved, integration and E2E verified; owed manual check: the webhook create in a real browser (K334)."
source: "Runs/Run6/work/grounding_C.md sections 2.7 (D3), 2.14, 3.6 (CSE-R5-25), 3.7 (CSE-R5-27), 3.8 (CSE-R5-33), 3.9 (CSE-R5-47), 3.10 (CSE-R5-49); Runs/Run6/scope.md (MUST CARRY IN); Addendum Run 6 D24, D22, section 4 (M073), RS11"
parent: "CO-R6-7 (carry-over). Round R4. Seven sub-items; D7 (typed price-less projection) is NOT here, it is in CO-R6-3."
decisions: ["D24", "D22", "RS1", "RS11", "Addendum Run 5 D5 (ledger), D29 (operation id)"]
owner-overlap: "CO-R6-1 (scrap-return cost, same StockLedger.cs), CO-R6-4 (audit and clocks), PLT-29 (API changelog and the tightening rule), INV-24 and INV-23 (receiving and requisition approval), RPT-12 (override and held-value reporting)"
screens: []
components: ["M073 (additive migration)", "StockLedger.cs", "ReceivingService.cs", "RequisitionApprovals.cs", "ExecutionEndpoints.cs + a RequireAnyPermission marker", "PurchasingEventKinds", "app.tg_po_receipt_line_rules", "frontend req-approve.ts"]
---

# CO-R6-7 - Run 5 leftovers (round R4)

## Requirement

Seven open items carried from Run 5 (grounding_C.md). Every file and line below was RE-READ on 2026-11-09 at main 04482a9 (clean). All new SQL goes into ONE additive migration, M073 (addendum section 4; applied migrations M001 to M068 are FROZEN; M063 and M068 are not edited); its SHA-256 goes into `migrations.lock.json` in the same change, the data dictionary is regenerated (`node tools/schema-doc/gen.mjs`, README counts and migrations.md), and each new column or table is named in `SchemaCatalogExtras`. Every sub-item is test-first: the red test is written and shown failing against main, then the fix. Tags RS mark the stricter choice.

### 1. CSE-R5-25 - `negative_override` can be forged by `ww_app` (ledger integrity, RS)

- Where (re-read): column `Wrenchwell.Data/Migrations/Sql/M059_InventoryCore.sql:532` (`negative_override boolean DEFAULT false NOT NULL`); current trigger `M067_InventoryGate4.sql:32` (`IF NEW.quantity_base < 0 AND new_on_hand < 0 AND NOT NEW.negative_override THEN RAISE EXCEPTION 'insufficient_stock' USING ERRCODE = 'WW010'`); app side `Modules.Inventory/StockLedger.cs:64` (`var negativeOverride = false;`), `:88-113` (rule `AllowNegativeStock`, permission `Actions.Override`, reason 3 to 500 characters, then `negativeOverride = true`), `:173` (`ReasonText = ... reason` is the MOVEMENT reason from `post.ReasonText`), `:194-196` (the override reason `post.OverrideReason` goes ONLY to the audit event).
- Defect: `ww_app` can INSERT a ledger row with `negative_override = true` and no reason; the trigger exempts it without reading the rule. No API path does this today.
- **Spec-accuracy finding.** D24 and grounding_C propose a CHECK on `reason_text`. On disk `reason_text` holds the movement reason, not the override reason (`StockLedger.cs:173` versus `:196`), so a CHECK on it would pass an override with an unrelated reason and fail a legitimate override that has none. Conservative fix adopted (stricter, additive): M073 adds `app.stock_transaction.override_reason text` and `ck_stock_transaction_override_reason CHECK (NOT negative_override OR char_length(btrim(override_reason)) BETWEEN 3 AND 500) NOT VALID` (new rows are checked; historic override rows have no stored reason, only the audit event, and are not validated, so no data is rewritten); `StockLedger` stores `post.OverrideReason.Trim()` there. Residual risk stated: `ww_app` could still supply a bogus reason; only the alternative (a trigger that reads rule `inventory.allow_negative_stock`) closes that and is kept as the listed option (a plpgsql rule lookup, heavier). D24 is followed in spirit (a CHECK requiring a reason); orchestrator to confirm the column.
- Red test: `backend/tests/Wrenchwell.Tests.Integration/Run5/R1NegativeStockTests.cs` (exists), new `CSE25_GivenAppRoleInsertsOverrideWithoutReason_WhenExecuted_ThenCheckViolation`: as `ww_app` through `fx.AsAppAsync(org, ...)` (used in `Infrastructure/R2Support.cs:89`), raw INSERT with `negative_override = true` and `override_reason` null raises 23514 `ck_stock_transaction_override_reason`; sibling: the legitimate API override still posts, stores the reason in `override_reason` and keeps `reason_text` untouched; the override report (`StockService.OverrideReportAsync`) still lists it.

### 2. CSE-R5-27 (amount half) - held receipt value has no approval level (RS11)

- Where (re-read): `Modules.Purchasing/ReceivingService.cs:235-249` `HeldForDecisionAsync`: `:239` `access.EnsureAsync(Actions.Approve, receipt.SiteId, ...)`, `:241-242` receiver conflict (`PurchasingErrors.ReceiverConflict`), `:244-247` requester conflict (`RequesterCannotDecide`); callers `:184` (`ApproveHeldAsync`) and `:225` (`DeclineHeldAsync`); the decision view `:503` (`ReceiptLineDecision`). The requisition levels exist: `RequisitionApprovals.cs:122` (`level == ApprovalLevels.Administer` needs `Actions.Administer`), `:177-198` `RequiredLevelAsync` over rule rows `purchasing.approval` (`over_amount_usd`, `required_level`, `category`), `Purchasing.Contracts/PurchasingContracts.cs:70-76` `ApprovalLevels.Rank`.
- Defect: any holder of `purchasing.approve` at the site decides a held line of any value (duty separation exists, no value band).
- Fix (D24, RS11): held value = `line.Quantity * (line.ReceivedUnitPriceUsd ?? line.OrderedUnitPriceUsd ?? 0)` for the WHOLE held line (conservative: not only the excess or the variance). The required level is the highest matching `purchasing.approval` row with category `any` for that value (the same rule data as requisitions; no new number is invented; a dedicated key is a Developer option only with an orchestrator rule). A deciding person below the level is refused 403 `needs_administer` (the existing code, `PurchasingContracts.cs:61`, same as the requisition path; grounding_C suggested 409 `approval_level_required`, the existing code is reused instead). The default stays: a second person other than the receiver and requester decides (already true). `ReceiptLineDecision` (`:503`) reports the level so the held screen disables Approve with the reason in text. Decline and return are not level-gated (less risk, conservative: unchanged). The check runs in the same transaction as the decision.
- Red tests: `Run5/R3ReceivingTests.cs` (exists): a held line of value above the Approve-level threshold cannot be approved by a user holding only purchasing.approve (403), can by a holder of purchasing.administer, and a line below the threshold still approves; the decision view shows the required level; sibling: receiver and requester conflicts unchanged; a held line approved by the same holder before the change stays Accepted (no rewrite).

### 3. CSE-R5-33 - `inventory.issue` and the execute verb are not declared at the route

- Where (re-read): `Wrenchwell.Api/Endpoints/ExecutionEndpoints.cs:76-87` (six POST routes: reserve :76, unreserve :78, issue :80, return :82, substitute :84, not-used :86), each `.Requires(Areas.WorkOrders, Actions.View).RequiresOperationId()`; the comment at `:72-73` says the service checks execute or edit; the service does `orders.EnsureExecuteOrEditAsync(...)` (`Modules.Work/WorkOrderPartLinesR2.cs:208`; read side `:303` `HasForSiteAsync(Execute) || HasForSiteAsync(Edit)`); verb `inventory.issue` is defined (`Access.Contracts/AccessContracts.cs:43`, seed `system-seed.json:31`) and enforced nowhere on these routes.
- **Spec-accuracy finding (conflict resolved).** The Run 6 registry says "declare execute at the route"; grounding_C 3.8 shows that `.Requires(WorkOrders, Execute)` alone is WRONG because edit alone is accepted today (`:208`, `:303`). Resolution adopted: declare the real rule at the route with a new marker `RequireAnyPermission` ("work_orders.execute OR work_orders.edit"; implemented in `Pipeline.cs` beside `Requires`, honoured by `PermissionFilter`, accepted by `EndpointMetadataTests.HasAccessMarker`, listed as `x-ww-permission` in the OpenAPI document of PLT-29). Effective access is unchanged for every person who could act; a view-only person now gets 403 at the route instead of at the service. `inventory.issue` stays RESERVED and unenforced by design (conservative: no new path to move stock; granting it alone gives nothing): a comment at `AccessContracts.cs:43`, a role catalog note and a test pin it. No code path starts honouring it.
- Red tests: `Run5/R2IsolationTests.cs` (exists): a user with `inventory.issue` only is refused 403; execute only passes; edit only passes (pins today's behaviour); a view-only user is refused at the ROUTE (the response is produced before the service loads the order: a nonexistent id answers 403, not 404); structural: the six routes carry the any-of marker.

### 4. CSE-R5-47 (part) - stray event literals in Purchasing

- Where (re-read): `Modules.Purchasing/VendorService.cs:111` `new { kind = "fields", changed }` and `:306` `change = "preferred"` (the other kinds use `PurchasingEventKinds.*`, `Purchasing.Contracts/PurchasingEvents.cs:70-78`); `VendorImport.cs:28` `Kind = "vendors"` is a template kind constant and stays.
- Fix: add `PurchasingEventKinds.Fields = "fields"` and a constant for the `preferred` change value; use both. Payload shape and event names unchanged.
- Red test: structural, in `Wrenchwell.Tests.Structural` (grep style like the Run 3 event literal tests): no `kind = "` or `change = "` literal in `Wrenchwell.Modules.Purchasing/*.cs`; it fails on main at the two lines above; a seeded probe literal makes it fail (negative control).

### 5. CSE-R5-49 - `fk_asset_bom_line_part` may stay NOT VALID

- Where (re-read): `M060_InventoryLinks.sql:68-76` (`ADD CONSTRAINT fk_asset_bom_line_part ... NOT VALID;` then a `DO $$ ... VALIDATE CONSTRAINT ... EXCEPTION WHEN foreign_key_violation THEN RAISE NOTICE ... stays NOT VALID`); `Data/HandWritten/Run5Inventory.cs:400` `BomLinePartKey`.
- Defect: an environment with legacy orphan `part_id` values keeps the key NOT VALID (still enforced for new rows).
- Fix (data-dependent, Info): M073 repeats the guarded VALIDATE in the same DO-block form (no data rewrite; NOTICE with the orphan count when it stays NOT VALID); `docs/runbooks/bom-orphans.md` (NET-NEW; `docs/runbooks/` exists) gives the read-only per-organization orphan query and the clean-up path for an administrator; the ops check lists `convalidated` for the key. Nothing is deleted or changed automatically.
- Red test: `Run5/R1UpgradeTests.cs` (exists): fixture with an orphan row keeps the key NOT VALID after the migration and the migration does not fail; after the test removes the orphan, `VALIDATE CONSTRAINT` succeeds and `convalidated` is true.

### 6. D3 - receipt-line `expires_on` is not DB-immutable on a held line

- Where (re-read): `M068_ReceiptLineExpiry.sql` (adds `expires_on date`, comment says "the column never changes after the insert"); trigger function `M063_Purchasing.sql:608-625` `app.tg_po_receipt_line_rules` with `keep_cols = ['row_version','updated_at','updated_by','ledger_transaction_id']` (`:609`): an ACCEPTED or RETURNED line is already frozen for `expires_on` (not in keep_cols); a HELD line may be updated in any column. Writers: `ReceivingService.cs:140` and `:156` (insert), `:215` (read for approval).
- Fix: M073 `CREATE OR REPLACE FUNCTION app.tg_po_receipt_line_rules()` adding, in the UPDATE branch, `IF NEW.expires_on IS DISTINCT FROM OLD.expires_on THEN RAISE EXCEPTION ... USING ERRCODE = 'WW001', CONSTRAINT = 'ck_po_receipt_line_expires_on'` (the function's own error code is WW001; grounding_C said WW003, which this file does not use). The held-to-accepted update by `ApproveHeldAsync` does not write `expires_on` and must still pass; the one-time `ledger_transaction_id` set stays allowed.
- Red test: `Run5/G4ReviewTests.cs` (exists): as `ww_app`, `UPDATE app.po_receipt_line SET expires_on = ...` on a HELD line raises WW001; `ApproveHeldAsync` on a held line still succeeds and the ledger row carries the same date; the stock-lot expiry reminder still fires.

### 7. Requisition approve: stale amount and row version mandatory

- Where (re-read): `Modules.Purchasing/RequisitionApprovals.cs:21-28`: `:24` idempotent replay returns first, `:25` `if (body.RowVersion is { } rv && rv != r.RowVersion) throw new ConcurrencyException(...)`, `:27` `if (body.AmountUsd is { } shown && shown != r.TotalUsd)` throws 409 `stale_amount`; contract `Purchasing.Contracts/PurchasingViews.cs:50` `ApproveBody(bool? SplitAcknowledged, int? RowVersion, decimal? AmountUsd, string? InsuranceOverrideReason)`; endpoint `Api/Endpoints/PurchasingEndpoints.cs:107`; the UI already sends both, `frontend/src/app/features/purchasing/req-approve.ts:216` (`rowVersion: rv.rowVersion, amountUsd: rv.totalUsd ?? null`).
- Defect: an API client that omits both approves whatever the requisition now says. Not a privilege bypass (duty separation runs in `EnsureCanDecideAsync`), a stale-approval guard gap.
- Fix (RS, integrity): after the replay line, a null `RowVersion` or `AmountUsd` is refused 422 (`ValidationException` with field `rowVersion` / `amountUsd`, message "Send the row version and the amount you reviewed."). Reject takes `ReasonBody` and is left; Change (`:68`) keeps its optional row version (unchanged here, listed). The frontend never sends a null amount: when the amount is unavailable the Approve button is disabled with the reason (the approver sees amounts, K250). **Versioning note:** this tightens request validation, which PLT-29's policy calls breaking; it is an integrity fix and is entered in `docs/api/CHANGELOG.md` as `integrity` with the release number (PLT-29 carries the matching exception clause); demo scripts and E2E that approve through the API must send both fields (`Runs/Run1/demo`, Playwright specs; seeding by services is unaffected).
- Red tests: `Run5/R3RequisitionTests.cs` (exists): approve without `amountUsd` is 422; without `rowVersion` is 422; a stale amount is 409 `stale_amount` (existing); an idempotent replay by the same approver without the fields is still 200; frontend vitest: Approve is disabled and explained when the amount is missing.

## SME lens notes

AI persona lenses, not experts; no certification claim. Tags: [V] [SME] [INF] [U].

- Gwendolyn Hebert [SME]: an override row with no reason is a stock figure nobody can explain; the reason must live with the ledger row, not only in the audit [V grounding_C 3.6, StockLedger.cs:194-196].
- Walter Fontaine [SME]: a held receipt is the record that someone looked; a high-value hold decided by the lowest approval level defeats it; reuse the requisition bands rather than invent a second set [INF].
- Priya Nair [SME]: declare the access rule where the route is declared so the OpenAPI document and the structural test can see it; do not let an unused verb look enforced [INF].
- Roles, ledger, approval, retention: RS; the stricter option is taken in every sub-item (RS1, RS11). Default thresholds reuse existing rule data; no new regulatory number appears in code.

## Acceptance

### CO-R6-7-AC1: Override without a reason is refused by the database (item 1)

- **Given** the ledger and a raw INSERT as `ww_app` with `negative_override = true`, `quantity_base = -1` and no `override_reason`
- **When** it is executed
- **Then** it fails 23514 `ck_stock_transaction_override_reason`, no row is stored, and the legitimate API override (rule on, `inventory.override` held, reason "count error, recount pending") posts one row with `override_reason` stored, `reason_text` unchanged and the audit event as before

### CO-R6-7-AC2: Historic override rows are untouched (item 1, sibling)

- **Given** an existing override row created before M073 with no `override_reason`
- **When** M073 is applied and the override report is opened
- **Then** the migration succeeds (the CHECK is NOT VALID), the row is still listed, no value is rewritten, and a new override without reason through the service is refused 422 `reason_required`

### CO-R6-7-AC3: Held value above the level needs the higher level (item 2, negative)

- **Given** `purchasing.approval` rows with `over_amount_usd 5000` requiring `administer`, and a held line of 100 units at 60.0000 USD (6000.00 USD) received by user R
- **When** user A holding only purchasing.approve at the site tries to approve, then user B holding purchasing.administer
- **Then** A is refused 403 `needs_administer`, B approves and posts the receive row, the decision view for A shows the required level and a disabled Approve with the reason, and R and the requisition's requester are still refused 409 as before

### CO-R6-7-AC4: Held value under the level still approves, decline is not gated (item 2)

- **Given** a held line of value 400.00 USD and a held line of value 6000.00 USD
- **When** A (approve only) approves the first and declines the second with a reason
- **Then** the first is Accepted with `purchasing.receipt.accepted`, the second is Returned with `purchasing.receipt.returned` (decline is not level-gated), and no ledger row is posted for the declined line

### CO-R6-7-AC5: The route declares the real rule (item 3)

- **Given** users with `inventory.issue` only, `work_orders.execute` only, `work_orders.edit` only, and `work_orders.view` only, each at the order's site
- **When** each calls the issue route
- **Then** the first and the view-only user get 403, the execute-only and edit-only users pass, a nonexistent order id for the view-only user answers 403 before the service runs, and the structural test finds the any-of marker on all six routes and the OpenAPI document lists `work_orders.execute or work_orders.edit`

### CO-R6-7-AC6: No stray event literals (item 4)

- **Given** the Purchasing source
- **When** the structural test greps `kind = "` and `change = "`
- **Then** none remains, `PurchasingEventKinds.Fields` and the preferred-change constant exist, the vendor update and preferred-link events carry the same payloads as before, and a seeded probe literal fails the test

### CO-R6-7-AC7: FK validation is safe and reversible (item 5)

- **Given** an organization with an orphan `asset_bom_line.part_id`
- **When** M073 runs, then an administrator removes the orphan following `docs/runbooks/bom-orphans.md`, then `VALIDATE CONSTRAINT` is run
- **Then** the migration does not fail and the key stays NOT VALID with a NOTICE, no row is changed by the migration, and after the clean-up the key is valid; a fresh database validates at once

### CO-R6-7-AC8: A held line's expiry date cannot change (item 6, negative)

- **Given** a held receipt line with `expires_on = 2027-03-31`
- **When** `ww_app` updates `expires_on`, and separately a second approver approves the held line through the service
- **Then** the update raises WW001 (`ck_po_receipt_line_expires_on`) and the date is unchanged, the approval succeeds, the ledger receive row carries 2027-03-31, and an accepted line stays frozen as before

### CO-R6-7-AC9: Approve needs the stale guard fields (item 7, negative)

- **Given** a Submitted requisition of 2400.00 USD and an approver who is not the requester or an editor
- **When** the approver posts approve without `amountUsd`, then without `rowVersion`, then with `amountUsd 2000.00`, then with both correct
- **Then** the first two are 422 with the field named and nothing changes, the third is 409 `stale_amount`, the fourth approves and audits `purchasing.requisition.approved`, a replay by the same approver without fields returns the first answer, and the UI approve button is disabled when the amount is missing

### CO-R6-7-AC10: Migration hygiene and sibling regression

- **Given** M073 added and the Run 5 suites
- **When** the structural, isolation and integration suites run
- **Then** M001 to M068 are unchanged (`migrations.lock.json` hashes), the M073 hash is present, the data dictionary check passes, the Run 5 receiving, requisition, ledger and export tests stay green, no new DELETE grant exists, and CO-R6-1 (scrap-return cost in the same `StockLedger.cs`) is not affected by the new column

## Out of scope here

D7 typed price-less projection (CO-R6-3); K244 streaming and CSE-R5-48 (CO-R6-6); CSE-27 audit events and O3/RV-a (CO-R6-4); the trigger-reads-rule alternative for item 1 (listed, not built); making Change's row version mandatory; value bands for held-receipt decline; Run 2 Lows.

## Open questions

- Confirm the `override_reason` column (versus reusing `reason_text`) and the whole-line held value rule; confirm that the requisition bands may be reused for held lines.
- Whether the API tightening of item 7 should wait one release with a warning header (lean: no, integrity fix, changelog entry).

## Test notes

unit: held-value arithmetic and level selection with exact decimals. structural: M073 lock entry, no edit of M063 or M068, data dictionary check, event literal scan, any-of marker on the six routes, no DELETE grant. integration: every AC above (raw `ww_app` SQL for AC1, AC2, AC8; role matrix for AC3 to AC5), migration run twice (idempotent DO block), orphan fixture for AC7. frontend unit: disabled Approve on a missing amount. e2e: existing requisition approval flow still passes with both fields sent.
