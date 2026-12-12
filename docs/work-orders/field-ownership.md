# Work order field ownership (MOB-09)

**Status:** Run 3 R1b. Server-side map for `app.work_order` (M030). Sources: Functional Spec Work Orders v1 sections 2.5, 2.6, 4.1 and 11 ("MOB-08/09 supporting rules"); requirement entry MOB-09; Addendum D16.

**Scope in this release.** The conflict rule for office-owned fields (412 with the server values) is built and tested (MOB-09-AC2). Technician-owned values (time entries, step results, notes, photos, readings, completion data, signatures) arrive with their own tables in later rounds (R5 and the closeout rounds). That is also when the logged correction record is built (MOB-09 AC1, AC3, AC4, AC5). Quarantine of queued work from a deactivated user or a revoked device is documented here and not built: there is no device queue in 1a.

## Owners

| Owner | Meaning | How a conflicting change resolves |
|---|---|---|
| **office** | Set by planners, supervisors and administrators (work_orders.edit, or the named permission) | Optimistic concurrency on `row_version`. A save from a stale row version is refused with **412** and the response carries the current record under `current` (the server values). Nothing is overwritten silently, and the user resolves the conflict by saving again from the current row version. |
| **technician** | Recorded by the person doing the work | Never overwritten by an office edit. A wrong value is fixed by a logged **correction**: the original value is kept, a reason is recorded and the correction is shown to the technician. After close, a correction is a dated addendum (WOM-30). A correction that would remove a safety acknowledgement is refused. The correction record is built in R5. |
| **system** | Derived or stamped by the server (numbering, transitions, jobs, rollups) | Not writable through the API. Changes only by the transition or job that owns it, inside the same transaction as its audit event. |

## Map of every `app.work_order` field

| Field (column / API name) | Owner | Notes |
|---|---|---|
| `number` / number | system | From numbering sequence `work_order` at the first save. Never reused (a cancelled draft keeps its number). |
| `provisional_alias` / provisionalAlias | system | Stays null in 1a. A client-supplied UUIDv7 `id` is kept as the record id, so the id itself is the alias (MOB-08). |
| `title` / title | office | PATCH, 412 on a stale row version. |
| `description` / description | office | PATCH, 412 on a stale row version. |
| `site_id` / siteId | system | Derived from the location at creation (snapshot). |
| `location_id` / locationId | office | Chosen at creation. |
| `type_id` / typeId | office | Chosen at creation. |
| `closeout_level` / closeoutLevel | system | Snapshot of the type's closeout level at creation. Lowering it after start needs `work_orders.override` and a reason (Closeout spec). |
| `priority_id` / priorityId | office | PATCH. Two planners from the same row version: the first save wins and the second gets 412 with the server priority in `current` (MOB-09-AC2, tested). |
| `status` / status | system | Changed only by transitions (spec 6.1), each with a status event and an audit event. |
| `prior_status` / priorStatus | system | Stored by hold and cleared by release. |
| `safety_flag` / safetyFlag | system | Derived at creation. Changed only by the audited override (`work_orders.override`, a reason, never by the subject of the report). |
| `safety_flag_overridden_by` / safetyFlagOverriddenBy | system | Stamped by the override. |
| `safety_flag_override_reason` / safetyFlagOverrideReason | system | Stamped by the override. |
| `planned_work` / plannedWork | office | PATCH. Defaults from the type. |
| `broke_into_schedule` / brokeIntoSchedule | system | Derived (seam; null until the schedule freeze point exists). |
| `source` / source | system | How the order was created. |
| `request_id` / requestId | system | Link set by request conversion (R2). |
| `parent_work_order_id` / parentWorkOrderId | system | Follow-up origin. |
| `parent_step_id` / parentStepId | system | Follow-up origin (failed step). |
| `pm_schedule_id` / pmScheduleId | system | PM link (seam). |
| `generated` / generated | system | Set by PM generation. |
| `imported` / imported | system | Set by historical import. |
| `kpi_excluded` / kpiExcluded | system | Set by import (default true for imported orders). |
| `requester_user_id` / requesterUserId | system | The creating user or the request's requester. |
| `requester_contact_id` / requesterContactId | system | The anonymous request contact (R2). |
| `contact_user_id` / contactUserId | office | PATCH. |
| `due_date` / dueDate | office | PATCH. |
| `scheduled_start` / scheduledStart | office | Set by the schedule transition and cleared by unschedule. |
| `scheduled_end` / scheduledEnd | office | Cleared by unschedule. Set by scheduling in a later round. |
| `estimated_hours` / estimatedHours | office | PATCH. |
| `estimated_cost` / estimatedCost | office | PATCH, only with `work_orders.view_costs`. It is omitted from responses for callers without that permission. |
| `qr_code` / qrCode | system | Opaque and immutable. |
| `first_completed_at` / firstCompletedAt | technician | Completion data, stamped by the technician's complete step from its occurred-at. Corrections are records (R5 and the closeout rounds). |
| `last_completed_at` / lastCompletedAt | technician | Completion data, as above. |
| `first_closed_at` / firstClosedAt | system | Stamped by close (closeout rounds). |
| `last_closed_at` / lastClosedAt | system | Stamped by close. |
| `reopen_count` / reopenCount | system | Incremented by reopen. |
| `labor_cost` / laborCost | system | Rollup, frozen at close. Omitted without `view_costs`. |
| `parts_cost` / partsCost | system | Rollup, as above. |
| `other_cost` / otherCost | system | Rollup, as above. |
| `total_cost` / totalCost | system | Rollup, as above. |
| `cost_frozen_at` / costFrozenAt | system | Stamped at close. |
| `org_id`, `id`, `created_at`, `created_by`, `updated_at`, `updated_by`, `row_version`, `client_time`, `device_id` | system | Technical and audit columns. `id` may be supplied by the client (UUIDv7, MOB-08). `client_time` and `device_id` are kept alongside server time (DE3, DE4). |

## Technician-owned values in other tables (later rounds)

Time entries (WOM-17), step results and readings (checklists), notes and photos (WOM-23), completion data and signatures (WOM-25, WOM-51) are technician-owned. An office edit never overwrites them. The office files a logged correction instead (`workorders.correction.filed`, with the original kept, a reason and the correction shown to the technician), or a dated addendum after close. These records arrive with their tables. This map gains their rows then.
