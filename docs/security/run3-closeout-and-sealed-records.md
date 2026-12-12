# Run 3 - Closeout, verification and sealed work order records

**Applies to:** build at `344590d`. **Requirements:** WOM-03, 18, 20, 28 to 32, 47, 49, 64, MOB-24, PEN-13;
Functional Spec Closeout v1. **Forks:** F90 to F120 (`docs/requirements/run3-decision-register.md`). Code:
`backend/src/Wrenchwell.Modules.Work/CloseoutService.cs`, `CloseoutReopen.cs`, `CloseoutOutOfService.cs`,
`WorkOrderAddenda.cs`, `WorkOrderCorrectionRequests.cs`; contracts `CloseoutContracts.cs`, `AddendumContracts.cs`;
migrations `M041_Closeout.sql`, `M042_Addenda.sql`.

This page describes software controls only. It is not a statement that any record meets a regulation.

## 1. One way to complete

Completing an order runs only through `POST /work-orders/{id}/closeout` (F103). The older transition route answers 409
`use_closeout` for complete, so the closeout level's checks cannot be skipped. Completing needs `work_orders.execute`
and holding the order, or `work_orders.assign`. The completer signs at every closeout level (F104a); on the routine
3-tap path the Confirm tap is the simple signature.

## 2. Verification and separation of duties

- The verification mode is computed at completion (Closeout spec 6.2): separate verifier for safety-critical or
  safety-flagged work and where the type requires it; self-certification only for out-of-service work on low-risk assets;
  otherwise none (the completer's signature is the sign-off and `work_orders.close` closes).
- **Low-risk** = the asset is not safety-critical and its criticality rank is above `closeout.low_risk_excluded_rank_max`
  (default 1, so criticality A is excluded). Ranks, never labels (F98). On a multi-asset order every asset must be
  low-risk.
- **Doer set** (`SeparationRules` in `CloseoutContracts.cs`): the completer, anyone with a time entry or step result,
  any assignee. The creator is also refused unless `closeout.verifier_may_be_creator` is on; then the verification
  records `creator_may_verify` and is audited. A person holding a live delegation from anyone in the doer set is refused,
  whether or not the delegation is used (F92). Checks use the real person, not "on behalf of".
- A verifier lacking a qualification the order requires is refused (403 `wo_verifier_qualification`).
- A refusal answers 403 `wo_separation_of_duties` with the reason in words, and is audited
  `workorders.workorder.verification_refused` in its own unit of work so it survives the refused request.
- **Remote verification** (`work_orders.verify_remote`) is allowed only when no other eligible verifier exists at the
  site (409 `wo_verifier_available` otherwise); method and time are recorded; the screen lists who was considered and
  why each is ineligible (F95).
- The database also refuses a closeout round whose verifier equals its completer (M041 check).

## 3. Seal

- Close (WO14) writes in one transaction, in a fixed order: the signature, the closeout round with its whole cost
  snapshot, the return-to-service status events with the sign-off reference, then last the single update of the order
  to Closed with `sealed_regulated` (F102). After that the freeze triggers apply.
- **Seal triggers:** `tg_work_order_closed_freeze` on `work_order` (M030, redefined in M041 to read `sealed_regulated`;
  the R7a migration M043, in progress, replaces it again - re-check at R7 close); `tg_a_work_order_child_sealed` on the
  child tables (M041, redefined in M042 to allow exactly the after-seal writes of F106; named so it fires before
  `tg_immutable_keys`); `tg_signature_frozen` (signature content frozen, only signed to superseded);
  `tg_work_order_closeout_frozen`; `tg_work_order_addendum_frozen` and `tg_work_order_correction_request_frozen` (M042);
  `tg_comment_no_edit_after_seal` (M040). Gate 4 added: M044 (CSE-7) seals the signatures of a Closed order on UPDATE
  too, so even the supersede needs the reopen first; M045 (CSE-13) makes an imported order read-only at any status,
  Cancelled included, with its children (the import's own loading transaction keeps M043 exception e), and (CSE-14) adds
  `tg_a_custom_field_value_sealed`: the custom field values of a Closed or imported order take no insert, update or
  delete (until M045 they were not sealed). A write against a sealed record fails in the database (WW001/WW003) even if
  the service were bypassed.
- **Regulated snapshot (F91).** Whether a Closed order takes addenda only is decided at close: closeout level
  `regulated_inspection`, or the type is marked regulated. It is stored in `work_order.sealed_regulated`. It is never
  read from the retention catalog's `regulated` flag (every work order is registered regulated for retention).
  Orders closed before M041 fall back to the live rule.
- Sealed-order edits answer 409 `wo_sealed` with an addendum offer; R5a time and file routes answer 409 `use_addendum`
  (F117). No delete route exists for any work order record. `ww_app` has no DELETE grant on the work order tables of
  M030-M043, with two exceptions that reach work order data: `app.comment` (M035) and `app.custom_field_value` (M008)
  carry DELETE grants guarded by `rules.tg_guard_retention_delete` (WW002 outside an approved purge; work order records
  are never purgeable). On a Closed or imported order the M045 seal answers a custom value delete first (WW001). The
  grants were kept; revoking them is an Orchestrator ruling (I-1).

## 4. Addenda and correction requests

- An addendum (`POST /work-orders/{id}/addenda`) needs `work_orders.correct`, a reason, and a Closed order (409
  `wo_not_sealed` otherwise). It names its target (field, time entry, step, attachment, cost, other) and shows the
  recorded value, read on the server. The frozen cost is never changed; a cost impact note is information only.
- Addendum files are stored on the addendum, never on the sealed record.
- An addendum is signed only when the request carries a signature (policy default none; the policy is not exposed to the
  client yet - see section 7).
- A correction request (`POST .../correction-requests`) can be filed by anyone ever assigned or holding
  `work_orders.execute`; it stores the requested and the original value (F115). `correct` holders file it as an addendum
  or decline it with a reason; a decided request answers 409 `wo_correction_decided`.
- Addenda and correction requests are append-only (M042 triggers).

## 5. Reopen window

- Reopen (`POST /work-orders/{id}/reopen`) needs `work_orders.reopen` at the site, a person (not the system), a reason
  and the row version.
- Refused 409 `wo_sealed_regulated` "Regulated records take addenda only" for a sealed regulated record, with an
  addendum offer.
- Refused 409 `wo_reopen_window` after `closeout.reopen_window_days` (default **7**, range 1 to 365; F90; the spec's 30 is
  stale) counted inclusively from the last close. With no recorded close time it fails closed.
- Reopen moves the order to In progress, adds one to `reopen_count`, supersedes the live closeout round (its frozen cost
  stays on it) and its signatures (marked, never erased). The first and latest completed and closed times stay. The
  previous verifier of a safety-critical or safety-flagged order is told (`work_order_reopened`).

## 6. Legal hold check (F119)

- Holds are placed in the Records module (`POST /api/v1/records/holds`, `records.administer`); the work order shows a
  retention banner "Retention: held" or "Retention: kept" (`GET /work-orders/{id}/retention`, `records.view`;
  `WorkOrderRetention.cs`). Work order records have no delete action either way.
- **Finding fixed in R6b.** Before R6b, a record or asset hold accepted any id. An organization could create a hold row
  in its own organization pointing at another organization's id. No data crossed organizations (the row was under the
  caller's row-level security; the other organization saw nothing). Now `RetentionService.PlaceHoldAsync` answers 404
  unless the id is a row of a registered record type's table visible to the caller under row-level security
  (`RecordExistsAsync`), or an asset of the caller's organization. Shared-core change; proposed Tier 2; listed for the
  Compliance/Security Engineer.
- Release stays two-person: whoever placed a hold (or acts for them) cannot release it.

## 7. Out of service and return to service

- Taking an asset out of service from an order (`POST .../out-of-service`, `work_orders.execute` on that order) writes an
  `asset_status_event` with `source = out_of_service` and the order id; it is the one downtime record for the interval.
- While an episode is open, the asset status path and the R5a "Back in service" answer 409 `signoff_required`
  (F101); cancelling the order answers 409 `wo_out_of_service_open`.
- Return to service needs a sign-off signature whose id is stored in `signoff_ref`: at verification, by
  self-certification on a low-risk asset, or with "Return to service" on the detail by a `work_orders.verify` holder
  outside the doer set who holds the required qualifications (unless the asset is low-risk).

## 8. Known limits (Gate 5 list)

- `verifier_may_be_creator` can be switched on by one administrator, effective at once, with no second approver (F114).
- Return to service on the detail allows one verifier signature per person per order: a second asset by the same
  verifier on the same order fails.
- The addendum signature policy is not exposed to the client; the dialog opens only when the server asks.
- Comments after close appear twice on the Closed detail (read-only card and thread).
- The print audit event `workorders.workorder.printed` is not built at `344590d` (R7a, F125).
- The 3-tap closeout was measured by the Playwright harness at 320 x 640 (3 taps), not validated by a practitioner.
- Live checks owed: remote verification by phone or video; a printed sealed order; a positive PIN signature (PINs
  exist only for badge holders, who lack `work_orders.sign`).
