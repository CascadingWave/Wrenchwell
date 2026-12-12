# Runbook: closed work orders - legal hold, reopen, addenda and correction requests, out of service and return to service

**Applies to:** installed and hosted editions, from Run 3 (build `344590d`). **Who:** organization staff with the
permissions named in each section (administrators, supervisors, planners). The installation's IT person is not needed.
**Walk record:** not yet walked; add a row to [walk-records.md](walk-records.md) when it is. Background:
[closeout and sealed records](../security/run3-closeout-and-sealed-records.md).

Rules that apply throughout:
- A Closed work order is locked. Fields are never edited; corrections are dated addenda with a reason.
- Nothing is deleted. Signatures that stop applying are marked superseded and stay visible.
- Every step below is audited (see [the event catalog](../audit/event-catalog.md)).

## 1. Place and release a legal hold on a work order

Who: `records.administer` (place); a **different** person with `records.administer` (release).

**Place.**
1. Open the work order and copy its id from the address bar (`/work-orders/<id>`).
2. Records, **Legal holds** (`/records/holds`), **Place hold**.
3. Scope **record**, paste the id, give the reason (required), optional dates. Save.
4. A hold on an id that is not a record of your organization answers "not found" (F119); nothing is created.
5. Check: on the work order, the retention banner now reads **Retention: held** ("A legal hold applies: nothing is
   purged"). An asset hold (scope **asset**) covers the asset's records as well.

Audit: `legal_hold.placed`. Work order records are not purge-supported in Run 3 and have no delete action, so a hold
mainly documents that the record is under hold and protects any purge-supported record it covers.

**Release.**
1. Records, Legal holds, open the hold, **Release**, give the reason.
2. The person who placed the hold, or someone acting for them by delegation, is refused: another person must release.
3. The banner returns to **Retention: kept**. Audit: `legal_hold.released`.

## 2. Reopen a closed work order

Who: `work_orders.reopen` at the order's site (Supervisor/Approver and Administrator by default).

1. Open the Closed work order. The sealed panel says until which date reopening is allowed.
2. Choose **Reopen** (`/work-orders/<id>/reopen`), give the reason, confirm.
3. The order returns to **In progress**. The live closeout round and its signatures become superseded (kept, marked).
   Cost already posted stays; time and cost added afterwards are counted at the next close. The previous verifier of a
   safety-critical or safety-flagged order is notified.

**Refusals.**
- **Window passed:** "The reopen window ended on <date>. Corrections are made as addenda." The window is
  `closeout.reopen_window_days` (default 7 days from the last close; set on Work order types, tab Closeout settings, by
  `work_orders.administer`). Use an addendum (section 3).
- **Regulated record:** "Regulated records take addenda only" (409 `wo_sealed_regulated`). An order closed at closeout
  level regulated inspection, or of a type marked regulated, can never be reopened. Use an addendum.
- Do not create a new work order to "replace" a regulated record; file an addendum, and if more work is needed create a
  follow-up (**Create follow-up** on the detail).

## 3. File an addendum, and handle a correction request

**Addendum.** Who: `work_orders.correct` (Closeout spec 12: planners file addenda by default).
1. Open the Closed work order, sealed panel, **Add addendum** (`/work-orders/<id>/addendum`).
2. Reason (required). **What is corrected:** field, time entry, step, attachment, cost or other; pick which one. The
   recorded value is shown and kept.
3. Enter the new value or the correction in words. Optionally attach a photo or file (stored with the addendum, never on
   the sealed record) and a cost impact note (information only: the frozen cost is never changed).
4. **Save addendum.** It is numbered and shown and printed beside the sealed record. Audit `workorders.addendum.added`.

**Correction request (from a technician).**
1. Anyone ever assigned to the order, or holding `work_orders.execute`, asks for a fix: on a Closed order's time row,
   **Ask for a fix** with a reason and the requested value. People who file addenda are notified
   (`work_order_correction_requested`). Audit `workorders.correction.requested`.
2. A `work_orders.correct` holder opens the sealed panel, **Correction requests**: requested and original value side
   by side.
3. **File addendum** (files an addendum for the request; audit `workorders.correction.filed`) or **Decline** with a
   reason (the requester is told; audit `workorders.correction.declined`). A decided request cannot be decided again.

## 4. Take an asset out of service, and return it to service

**Out of service.** Who: the technician on the order (`work_orders.execute`), a supervisor, or a holder of `assets.edit`.
1. On the order's work screen (`/work/<id>`), **Take asset out of service**, choose the asset and a reason from the
   out-of-service reason list. If the list is empty, an administrator adds reasons first.
2. Downtime starts now. The asset cannot be put back through the asset status page or "Back in service" until a sign-off
   is recorded (409 `signoff_required`), and the order cannot be cancelled while the episode is open
   (409 `wo_out_of_service_open`).
Audit `workorders.closeout.out_of_service`, plus the asset status change.

**Return to service.** One of:
- **At verification.** On **Verify and close** (`/work-orders/<id>/verify`) the verifier's signature also signs the
  return to service (meaning "Returned to service"); downtime ends when they sign.
- **Self-certification.** On a low-risk asset (not safety-critical, criticality rank above the excluded rank), the
  technician certifies with a recorded reason at completion; no second person is asked.
- **From the detail** (defect report case, no repair order closing): a `work_orders.verify` holder chooses
  **Return to service: <asset>** and signs. Unless the asset is low-risk, that person must be outside the order's doer
  set and hold the required qualifications.

Audit `workorders.closeout.returned_to_service`. Known limit: on the detail, the same verifier can sign the return of only
one asset per order; ask a second qualified person for the next asset.

## 5. Check

- The Closed detail shows the sealed panel, addenda, correction requests, follow-ups and the retention banner.
- Audit trail, entity `work_order`, shows the reopen, addenda, out-of-service and return events in order.
