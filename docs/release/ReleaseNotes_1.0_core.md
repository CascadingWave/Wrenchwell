# Wrenchwell 1.0 core: release notes

**For:** the maintenance manager at a licensee site, and the IT person who installs the product.
**Version:** core 1.0.0. This is the installed version of the core pack, as set in the product's system seed.
**Status of this document:** written during Run 7, before the Run 7 merge. Run 7 items are marked Resolved, not yet Closed. Their final closure follows the merge.

## What it needs to run

- The installed edition runs on your own Linux server with Docker. The install guide is `docs/install/README.md`.
- Upgrades and rollback are in `docs/runbooks/upgrade.md`. Backup and restore are in `docs/runbooks/restore.md`.
- Supported browsers are listed in `docs/browser-support-matrix.md`.
- Label printers and phone scanning are covered in `docs/scanning-verification.md`.
- There is no cloud install kit in this release. Kits for Azure and AWS are planned for Run 18.
- Every installation needs the .NET 10.0.15 runtime or newer. See "Upgrade notes" below.

## Standing rules for this release

- **No PDF output.** Printing uses a print view in the browser. Exports are CSV, JSON or ZIP files.
- **No outbound push.** The product does not call out to other systems. It only talks to the mail server and the sign-in provider your administrator sets up. Webhook events can be pulled; they are never pushed.
- **English only, US dollars only.** Every amount is in USD.
- **No accessibility conformance is claimed.** WCAG conformance is not in scope. Basic usability checks are in place, such as a skip link and contrast tests.
- **No sign-off is claimed.** No legal, compliance or accessibility review has been done. Many default values come from AI personas, not from people. They are marked "to confirm" in the rule data.

Role names below are the starter roles: Administrator, Planner, Supervisor, Technician, Storeroom, Auditor (read only), Requester, the badge Operator or Driver, and the platform operator. Your administrator can change what each role may do.

---

## Part 1. Built

### Requests

- Signed-in staff submit maintenance requests and follow their status. They are told when the status changes.
- Anyone with a request link or QR code can report a problem without an account. Their email is confirmed before the request goes in.
- The public form has abuse limits per address, per link and per contact. A minimum fill time stops simple bots.
- A request carries its category fields and photos. Uploads have a malware-scan step, but no real scanner is connected yet (see Part 3).
- The requester picks the asset or location by browsing, searching or scanning a QR code.
- Administrators set up request categories, each with its own form. Requests are routed by category or location.
- Supervisors work a triage queue. They approve, merge, decline or ask for more information.
- Merged and duplicate requests stay linked. A merge can be reversed. Spam can be marked, and it is purged after its retention period.
- The system suggests likely duplicates when a request is submitted.
- A safety concern skips the normal hold, needs a second reviewer and escalates if nobody acknowledges it.
- If a requester withdraws an unacknowledged safety concern, the reviewers are now told, and escalation continues until someone acknowledges it.
- A supervisor converts a request into a work order. Everything on the request carries over.
- Staff and requesters exchange comments with photos. A comment is internal or visible to the requester. Comments on safety items are internal by default.
- The public form now refuses to work when the public address of the installation is not set. Each form can be sent once only. Photos uploaded to one link are capped.
- Text that a visitor types is cleaned before it goes into an email to the requester.

### Work orders

- Work orders come from requests, PMs, inspections, follow-ups, imports or direct entry. Each has a number, a header and one or more assets.
- Administrators set work order types, closeout levels, statuses and allowed moves between statuses. Hold and cancel need a reason.
- Each priority has a response clock. Planners see whether work was planned or broke into the week.
- A safety flag marks risky work. The safety panel pins the procedure revision, and the technician acknowledges it.
- Safety steps and permits can block the start of work.
- Supervisors assign work to people or groups, in batches, or leave it in an unassigned queue. A missing qualification gives a warning but does not block.
- One work order can cover several assets. Each asset gets its own tasks, outcome, failure data and downtime.
- Planners build reusable templates and checklists with several step types. A failed or flagged step creates a follow-up and sends a notice.
- Technicians have their own work order view. They record time with a timer or by hand.
- Cost is worked out per work order from labor, parts and other costs, in USD.
- Downtime is recorded apart from labor, one record per interval. Corrective closeout asks for failure data.
- Parts are reserved, issued, returned or scrapped against the work order. A part that is not in the catalogue is added once and flagged for review.
- Technicians attach photos and files, marked as before or after.
- People sign a work order or a checklist step. A stricter signature level is available for regulated records. No regulatory compliance is claimed.
- Completion, verification and closure are separate steps. Safety-critical work needs a separate verifier, who cannot be the person who did the work. Remote verification has a time limit.
- A closed work order is locked. Corrections are dated addenda, and every change is logged.
- A closed work order can be reopened within a window, with a reason. The window counts from the first close.
- A follow-up work order is created from closeout in one step.
- People get work order notices in the app and by email.
- Work can need approval before it starts, by type or by cost.
- The work order list has search, filters, sorting, saved views and bulk actions, including a bulk change of the due date.
- Work orders print to a print view with a QR code. Lists export to CSV, with protection against spreadsheet formulas.
- Each work order has a QR code that opens it in the web app.
- Administrators add custom fields to work orders.
- Each action has its own permission. Every record keeps both the time something happened and the time it was entered.
- Administrators import historical work orders from CSV.
- Taking an asset out of service needs a reason. Putting it back needs a sign-off.
- Technicians fill in standard inspection records. A tracker shows regulatory inspections that are due.
- Administrators set a retention period per record type and place legal holds. Users cannot delete inside retention.
- Comments and @mentions work on work orders. Edits are audited, and comments are hidden, never deleted. On a sealed regulated record a comment is appended and the record is not changed.
- Planners group work orders into projects, with roll-ups, progress and closing.
- A technician closes routine work on a phone in about three taps. On a slow connection the draft is kept and can be retried.
- Changes to closeout settings now take effect only after a second administrator approves them.
- Pending deadline extensions are withdrawn when an order closes, and the change is audited.

### Scheduling and PMs

- Planners define preventive maintenance (PM) with calendar triggers, fixed or floating. Meter triggers and event triggers are also available, and one PM can have several triggers.
- Regulated PMs have hard limits. An overdue rule decides what counts as late and what counts toward compliance.
- PMs can be combined or nested, and can cover several assets or a whole asset class.
- PM work orders are generated ahead of time, with a lead time, a look-ahead view and a generate-now button.
- Technicians complete PMs. The next due date follows from the completion. A PM can be skipped with a reason.
- Planners suspend, resume and retire PMs. A PM can be limited to a seasonal window.
- Changes to PM schedules go through change control. On an active regulated PM the end date, targets and season are now protected too.
- A technician records a finding when completing a PM.
- The parts forecast shows what PMs will need and whether it is in stock.
- Planners import and export PMs with CSV.
- Meter readings come in by screen, by API or by CSV, and drive meter-based PMs.
- Deadline clocks run on the rules an administrator sets up. An expiry and reminder service warns before due dates.
- Operators do pre-use checks and inspectors do periodic inspections. Inspections can follow a saved route.
- Planners use a schedule board by day, week or month. Every reschedule is recorded, and a hard maximum date cannot be passed.
- Planners record availability, leave and capacity, and the crafts and skills of each person.
- A frozen week protects the plan. Break-in work is recorded.
- Backlog views show work by age. A readiness check includes whether parts are available.
- Technicians see "My day" on a phone.
- Administrators set holidays, shutdown days and a time zone per site. Dates are worked out in each site's time zone.
- People get notices for upcoming, overdue and escalated work, and a planning digest.
- Schedules print and export to CSV.
- The schedule records the data the KPIs need.
- Planners without the configuration right now get the reschedule reasons and leave types they need. The schedule board is no longer offered to people who cannot open it.

### Assets and locations

- Administrators build the location tree: site, building, floor or area, and room. Assets form their own tree of systems, equipment and components.
- History rolls up from a component to its location.
- People browse assets by location first, with search, filters and QR scan.
- Each asset has a permanent system ID and a changeable tag, plus manufacturer, model and serial number.
- A naming rule per class warns about duplicates. Only an administrator can create a catch-all asset, and these are reported as a data-quality issue.
- Administrators import assets from CSV with a template, a dry run, checks and an error report.
- Asset classes carry defaults. The class library starts empty unless you add starter classes (see Onboarding).
- Each asset has a criticality with consequence text, a separate safety-critical flag and optional pack flags.
- Every status change is kept. Out of service needs a reason. Assets are retired, never deleted.
- Transfers between sites need approval and a reason. Retiring or moving a parent asset needs edit rights at every child asset's site.
- Each asset keeps install and purchase dates, purchase cost, replacement value and supplier.
- Each asset keeps documents with revisions, a bill of materials linked to parts, warranties with expiry alerts, and meters with units and history.
- Managers see the cost of ownership per asset and a downtime cost rate per asset or class.
- People print QR and barcode labels. Scanning a label opens the asset.
- Each asset has a timeline of everything that happened to it.
- Access follows site and role. Selected assets can have restricted editing.
- Portable assets and tools are checked out and checked in, so you always know who holds them.

### Inventory and purchasing

- The Storeroom role keeps the parts master, with alternates and substitutes that need approval.
- Parts can be marked as suitable for an asset class, or as hazardous with a linked safety data sheet.
- Parts link to assets through the bill of materials. Part criticality follows from that.
- Part and bin labels print and scan.
- Storerooms and bins hold stock. Each part shows on hand, reserved, available, on order and in transit.
- Every stock movement is a line in a ledger that is never edited.
- Negative stock is blocked. A permitted override is reported.
- Stock moves between bins, storerooms and sites, with an in-transit state.
- Parts are reserved at planning and issued at execution. They are returned if unused and released on cancel, skip or retire.
- Planners see parts availability on the work order and the schedule.
- A part that is not in the catalogue is added once and flagged for review. On critical assets it needs approval.
- A non-stock part can be bought directly for one work order.
- Parts kits attach to PM templates.
- Minimum, maximum and reorder points raise a low-stock alert and a draft requisition.
- Purchasing keeps vendors with contacts, terms, lead time, price history and insurance certificates.
- Requisitions go through approval, with separation of duties.
- Purchase orders support partial receipts, over-receipt checks, returns and price variance.
- Received goods that are held need approval. Approval now follows the category bands of each order line and counts all open held value on the order.
- The Storeroom role runs cycle counts by tier, with blind counts and variance approval.
- Measuring instruments keep calibration records.
- Parts, stock levels and vendors import and export with CSV.

### Reporting

- Managers use a catalogue of standard reports and a basic report builder.
- Reports can be sent on a schedule as CSV and a print link. Each recipient's access is checked, and every delivery is logged.
- KPI alerts fire when a value crosses a threshold. They are sent through your own mail server.
- Reports follow site and role permissions. Costs are hidden from people without the cost right, and API keys never see costs.
- There is no tier gating. Every organization gets unlimited saved reports, dashboards, history and exports.
- Operational lists are live. Analytics come from nightly snapshots and show an "as of" label.
- KPI definitions are versioned. A new version needs approval by a different person, and every result names its version.
- KPI sets cover work management, assets and reliability, cost and inventory.
- The overdue rule and the schedule-compliance basis are settings. They are drafted, approved by another person and given a start date.
- Managers set targets with start dates. Trends show the target line.
- Compliance reports cover PMs, inspections, calibration, clock breaches, expiries, permits, the out-of-service log and legal holds.
- An auditor or manager requests an audit packet: a ZIP with a readable HTML view, CSV and JSON data, and attachments.
- A data-quality dashboard and report show gaps in the data.
- Each role has an editable dashboard. There is a full operations leader page and custom dashboards.
- A monthly executive summary is available as a print view, and its sending is recorded.
- Any report or list exports to CSV or prints. Large exports are queued, and people pick them up under "My exports".
- Excel and BI tools read reports through the API. In the installed edition, read-only reporting views are also available.
- Managers set budgets per site, period and category, and compare them with actual cost. An "All sites" view is now available.
- Exports now come from one consistent snapshot, with a row cap and a time limit. The count and the file see the same moment, so the file always matches what was counted and recorded. An export that takes more than ten minutes to prepare is refused with a clear message instead of sending a different file.
- Large report exports are queued only by the Download CSV button (or the API with an operation id). A link from another site cannot queue one.
- The file of an expired queued export is removed from storage after a set number of days, once its retention period has passed. Its request and history stay. A file under a legal hold is kept.
- Cost columns in inventory exports now need the cost right on every site. Packet access is checked again when the packet is built and downloaded.

### Platform and API

- One codebase runs as an installed edition or a hosted edition.
- Upgrades have a rollback path. Backup and restore come with a restore test, and a release needs a passed restore test.
- The product makes no calls to the vendor or to any third party you have not set up.
- Any signed-in user can open an About page with the product version, build, licensee and edition. Administrators export a diagnostic bundle with sensitive data removed.
- Administrators watch background jobs on a job monitor.
- A security documentation pack is included under `docs/security/`.
- Each organization's data is kept apart at the database level. Isolation tests, with a check that must fail on purpose, prove it.
- Administrators manage the organization, its sites and site scoping. Packs are switched on or off per organization or site.
- Local accounts have MFA, a password policy and lockout. Single sign-on works with OpenID Connect and SAML 2.0. Passkeys work as a second factor.
- Users are deactivated, never deleted.
- Roles and permissions are set per action and per site. Delegation is supported. A delegated right counts only for the action it delegates, and only at named sites: an organization-wide action (releasing a legal hold, approving a purge or a retention proposal, publishing a checklist) needs the person's own right on all sites.
- The Background jobs page shows the .NET runtime version and warns when it is older than 10.0.15.
- A public request photo larger than the organization's photo limit (at most 50 MB) is refused before anything is read, and the form never offers more than that limit.
- Administrators keep qualification records, with evidence files, and teams.
- Sessions time out. An IP allow-list is available. A form's unsaved values come back after an idle sign-out.
- Service accounts use API keys.
- Secrets are encrypted. The encryption keys are encrypted at rest.
- The audit trail is append only. Failed sign-ins, denied actions and admin changes are recorded.
- A retention engine applies retention periods and legal holds. Exports leave an audit trail.
- Dependencies are scanned for known vulnerabilities each release. A CI pipeline is in the repository.
- Notices go out in the app and by email through your own mail server. Recipient addresses are never written to logs.
- The REST API is versioned and documented, with deprecation headers and an OpenAPI document.
- Webhook subscriptions, a signed event feed and a delivery log are built. Events are pulled, not pushed.
- The platform operator creates sandbox organizations with made-up data, a banner and suppressed notices. Sandbox files carry a watermark, and sandbox mail is suppressed.
- Settings are configuration, not code, with a change log. Pack content is data.
- Printed output carries your branding.
- A data dictionary documents the schema. A complete data export uses open formats.
- Licence terms are contractual. The product has no licence check.
- The platform operator has a console that shows no organization data by default. The operator provisions organizations from a template, per-organization settings, backup, restore and export, offboarding and limits. Hosted operations have runbooks.
- Operators and drivers sign in with a badge QR code and a PIN.
- Administrators write automation rules from starter templates. Rules have a run log, loop and rate safeguards, a dry run, permissions, site scope, audit, a change log and a kill switch.
- Request rate limits protect the system, with a clear message when a limit is hit.
- Invitation, reset and setup links keep their tokens out of the address path.
- The web app works on desktop and phone. Records get their IDs on the device, so a retried save never creates a second record. Field ownership rules settle conflicts, and corrections are logged.
- Hooks for the coming packs are in place: pack record types, retention anchors and an operator role scope.
- CSV exports now also skip hidden formatting characters that could trick a spreadsheet.
- Database and audit hardening: email fingerprints in the audit trail are keyed per organization. Request records can only be purged through a controlled path. Request attachment downloads are audited.
- A team role grant limited to named sites now needs at least one site. Records and audit lists for the whole organization need the right on all sites.
- The retention back-stamp dialog now matches what the engine does: it never deletes older records.

### Onboarding

- Administrators use a multi-kind import wizard with a progress checklist. One import and export service is behind it.
- Administrators import people as pending invitations, through the same wizard. Nobody gets an account until they accept.
- An administrator can add starter asset classes from a library of 43 entries in 8 groups. It is opt-in and editable, and it never overwrites a class you have.
- Administrators print location labels, from the location tree or the location labels page.
- The administrator sees a first-steps card on Home with live facts. Nothing is stored.
- The import wizard maps your column names to the expected ones. The mapping is kept with the batch.
- Assets, locations and asset classes export to CSV. These files carry no cost or price column.
- Imports and exports that are too large are refused with one clear message, giving the numbers. PM imports now give an error file you can download.

### Mobile technician app

This part was added by Run 8. It is not ready to release yet. Most features are now proven on the real screens of the app's test build in a browser. Checks that need a real phone are still owed, such as encryption of the stored data, the camera, push messages and fingerprint unlock. The performance check has run and met its three targets. A demo has been recorded as an internal draft; the release copy on fresh data is still to come. A security re-check of the last fixes and a final full test run on the combined code are also still to come. The server side and the web administration screens below are built and tested.

- Technicians can install a native app on a phone or tablet. It works through a day without a connection.
- Offline, a technician can open assigned work orders, run checklists, log time, readings, notes and parts, take photos and sign.
- Offline work is held on the device and sent when a connection returns. The store and its files are set up to be encrypted on the phone. A check on a real phone is still owed.
- A change that clashes with an office change becomes a conflict for a planner to resolve. Entries that cannot be accepted are held for an administrator.
- A new request or work order made offline shows a temporary label until it syncs and gets its real number.
- Signatures made offline need the person to confirm their identity on the device first.
- The offline sign-in pass is now signed by the server, and the phone refuses one that was changed. A phone that already has the app needs one online sign-in after this update before the PIN can unlock it offline again.
- Administrators see every registered device, can revoke one, and can wipe one remotely after a final sync.
- A shared device can run in workstation mode, with a separate store and sign-in for each person.
- Operators and drivers can sign in with a badge and a PIN, with limited access.
- Push notifications are built behind a switched-off provider setting. No message leaves the server until a provider is set up.
- An old app version is told to update, and its unsent work is kept.
- Location is read only when the person asks for it. It is never tracked in the background.

---

## Part 2. Deferred

Each line says what is missing, why, and which run or release takes it. "Release 1.1 backlog" means no run plan names the item yet.

### Items that were partial at the end of Run 6, with their Run 7 outcome

| What | Why | Run 7 outcome | Who takes it |
|---|---|---|---|
| Webhook push | The product makes no outbound calls. Events are pulled only. | Still deferred | Release 1.1 backlog (not yet scheduled to a run). It needs the outbound-call decision. |
| People import | Invitations had to be sent one by one. | Built: people import as pending invitations | Done in Run 7 |
| Sandbox created by the organization itself | Only the platform operator creates sandboxes, as the safer choice. | Shrunk: sandbox reset and watermark fixes built; self-service still deferred | Release 1.1 backlog (not yet scheduled to a run) |
| Onboarding package | Labels, class library and first-steps checklist were left for Run 7. | Built: labels, class library, first-steps card and column mapping | Done in Run 7. Reusing a saved mapping is still open (below). |
| Scheduled report delivery as PDF | No PDF engine is allowed. Email goes through your own mail server only. | Shrunk: delivery and packet correctness fixes built | Release 1.1 backlog (not yet scheduled to a run) |
| KPI alerts by SMS or webhook | Alerts go by email through your own mail server only. | Unchanged | Release 1.1 backlog (not yet scheduled to a run) |
| KPI targets by asset class, and clearing a target | Snapshots are kept per site, not per class. A new target ends the old one instead of clearing it. | Unchanged | Release 1.1 backlog (not yet scheduled to a run) |
| Pack items in compliance reports | The Safety pack permit log and pack items do not exist yet. They show "Not set up". | Unchanged | Run 9 (pack hooks) and Run 12 (Safety pack) |
| Audit packet as PDF, and pack records in the packet | No PDF engine. Only core records exist. | Shrunk: packet access and filters fixed | PDF: Release 1.1 backlog (not yet scheduled to a run). Pack records: with each pack, Run 12 and Run 13. |
| Three data-quality measures | They need placeholder checks that are not built. They show "Not set up". | Unchanged | Release 1.1 backlog (not yet scheduled to a run) |
| Executive summary as PDF, sent by the system | Print view and a recorded send only. | Unchanged | Release 1.1 backlog (not yet scheduled to a run) |
| PDF export of any report or list | No PDF engine. CSV and print view only. | Shrunk: large exports are now queued | Release 1.1 backlog (not yet scheduled to a run) |
| BI connectors, and BI views in the hosted edition | Views are for the installed edition only and cover the whole organization. No connector is built. | Unchanged | Release 1.1 backlog (not yet scheduled to a run) |

### Parts, inventory and purchasing (from Run 5 and Run 6)

| What | Why | Who takes it |
|---|---|---|
| Purchase order as PDF, and sending it to the vendor by email | No PDF engine. No vendor email is built. | Release 1.1 backlog (not yet scheduled to a run) |
| Purchase order increase approval, tax and freight lines, duplicate-receipt warning | Left out of the Run 5 scope. | Release 1.1 backlog (not yet scheduled to a run) |
| Custom fields on parts | Custom fields exist for work orders only. | Release 1.1 backlog (not yet scheduled to a run) |
| Safety data sheets offline | The web app works online only. | Run 8 (native mobile) |
| Camera reading of Code 128 barcodes, and offline scanning | No barcode library was added. Code 128 labels print but are typed in. QR codes scan. | Run 8 (native mobile) |
| Automatic top-up of a backordered reservation when goods arrive | Not built in Run 5. | Release 1.1 backlog (not yet scheduled to a run) |
| Blocking closeout when a critical part is not approved | Closeout is never blocked by this today. | Release 1.1 backlog (not yet scheduled to a run) |
| A direct-purchase mode in the receive wizard | Not built in Run 5. | Release 1.1 backlog (not yet scheduled to a run) |
| Reorder checks on each stock movement | The reorder check runs hourly only. | Release 1.1 backlog (not yet scheduled to a run) |
| A delegated approver for requisitions | Not built in Run 5. | Release 1.1 backlog (not yet scheduled to a run) |
| Calibration: picking the performer and uploading the certificate from the record screen; blocking check-out of an instrument that is out of calibration | Not built in Run 5. | Release 1.1 backlog (not yet scheduled to a run) |
| Food pack calibration rows | They belong to the Food pack. | Release 1.1 (Food pack) |
| A bill of materials per model, not just per asset | Only the asset-level bill of materials is built. | Release 1.1 backlog (not yet scheduled to a run) |
| First-expiry-first-out picking, bulk issue, count freeze, cost per storeroom | Left out of the Run 5 scope. | Release 1.1 backlog (not yet scheduled to a run) |
| A "stock low" trigger for automation rules, and a meter-crossing trigger | No event source is built yet. The automation catalogue item stays open. | Release 1.1 backlog (not yet scheduled to a run) |
| FIFO costing and light vendor invoices | Moved out of 1.0 by the scope decision. | Run 16, in release 1.1 |

### Requests, work orders, scheduling and reporting (from Runs 1 to 6)

| What | Why | Who takes it |
|---|---|---|
| Push notifications to phones | The web app has email and in-app notices only. | Run 8 (native mobile) |
| Working offline | The web app needs a connection. Drafts, retries and record IDs on the device are built. | Run 8 (native mobile) |
| Opening a work order QR code in a native app | The QR code opens the web app. | Run 8 (native mobile) |
| Offline asset documents and label scanning | Same reason. | Run 8 (native mobile) |
| Work order printed as PDF | No PDF engine. A print view is built. | Release 1.1 backlog (not yet scheduled to a run) |
| Lockout and tagout content, and the permit engine | They belong to the pack layer. A minimal safety panel and a permit check are built. | Run 9 (permit engine) and Run 12 (Safety pack) |
| Closing statuses for pack record types | Part of the pack hooks. | Run 9 (pack hooks) |
| Filling in qualifications from an order-level template | Run 3 moved it to Run 4. These notes found no record in a following run that it was built. | Release 1.1 backlog (not yet scheduled to a run) |
| Leaving imported historical orders out of KPIs | Run 3 waited for reports. These notes found no record that it was enforced. | Release 1.1 backlog (not yet scheduled to a run) |
| Comments on assets | Not in the Run 3 scope. | Release 1.1 backlog (not yet scheduled to a run) |
| A roster for remote verification | Not in the Run 3 scope. | Release 1.1 backlog (not yet scheduled to a run) |
| A real malware scanner for uploaded files | None is connected. Files keep a "not scanned" state. | Release 1.1 backlog (not yet scheduled to a run). It depends on the licensee's choice of scanner. |
| Capital classification of projects | Left open by a project ruling. | Release 1.1 backlog (not yet scheduled to a run) |
| The read-only Auditor sees an error loading lookups on the Requests page | A Run 3 walk finding, Low. The page still shows. No fix was found in the following runs. | Release 1.1 backlog (not yet scheduled to a run) |
| A chart library | Charts are simple built-in drawings. | Release 1.1 backlog (not yet scheduled to a run) |
| Cost columns per site, cycle time and some KPIs named in the requirements | Not built in Run 6. Each entry lists them. | Release 1.1 backlog (not yet scheduled to a run) |
| Sorting on every column, Undo for session sign-out and factor removal, and a few inputs outside the unsaved-changes guard | Left from the usability round. | Release 1.1 backlog (not yet scheduled to a run) |
| Restoring one organization in place, and a maintenance mode | Features that need their own entry. | Run 17 (1.0 acceptance). The Run 7 carry note also names Run 8. |

### Larger work outside this release

| What | Why | Who takes it |
|---|---|---|
| Native technician app with offline, push and device features | Its own phase. | Run 8 |
| Core hooks for packs | Needed before any pack. | Run 9 |
| Safety pack | Ships when its counsel and practitioner review is back. | Run 12 |
| Fleet pack | Ships when its review is back. | Run 13 |
| Healthcare facilities, HVAC and refrigerant, Food, and Regulated records packs | Moved out of 1.0 by the scope decision. The HVAC rows for assets and parts move with that pack. | Release 1.1 |
| AI features, including AI help with import column mapping | Moved out of 1.0 by the scope decision. | Release 1.1 (AI foundation and first AI features) |
| Cloud install kit for Azure and AWS | Planned for after 1.0 is final. | Run 18 |
| Full 1.0 acceptance: regression, security review, performance, counsel and practitioner results | The last step before 1.0 is final. | Run 17 |

### Run 7 carry list

| What | Why | Who takes it |
|---|---|---|
| Own retention rules for work-order approvals and assignments, team members, delegations, invitations and notifications | These rows are kept with their parent record and are never purged on their own. Giving them their own retention rules changes behaviour, which a hardening round does not do. | Release 1.1 backlog (not yet scheduled to a run) |
| Purging photos uploaded to a public form that was never sent | The retention guard picks one record type per table, so a safe purge needs a new design. The per-link photo cap is built. | Release 1.1 backlog (not yet scheduled to a run) |
| A separate database role for the public link lookups | A new database role changes setup, packaging and restore. It is larger than a fix. | Release 1.1 backlog (not yet scheduled to a run). The source lists it for the next database run. |
| Refusing out-of-range PM rule values when they are saved | Values are bounded when read, with a safe fallback and a warning. | Release 1.1 backlog (not yet scheduled to a run) |
| Asset and location CSV exports ignore the search, status and class filters on screen | Only the site and "include retired" filters are applied. | Release 1.1 backlog (not yet scheduled to a run) |
| Reusing a saved column mapping on the next import | A "should" item, not built. | Release 1.1 backlog (not yet scheduled to a run) |
| The "No history yet" state of the KPI trend screen can never appear | The trend always returns one point per closed period. It needs a ruling. | Release 1.1 backlog (not yet scheduled to a run) |
| A withdrawn safety concern tells nobody if the requester is the only reviewer | The escalation job is the safeguard. | Release 1.1 backlog (not yet scheduled to a run) |
| After sign-out the sign-in page loses the organization code | A small screen fault. | Release 1.1 backlog (not yet scheduled to a run) |
| A person with records rights at one site reaches the organization-wide records pages and sees a refusal on the page | The route lets them in; the page refuses. | Release 1.1 backlog (not yet scheduled to a run) |
| Organization-wide KPI targets use the organization's own date | Kept on purpose: a target is an organization figure. Listed for the product owner. | Release 1.1 backlog (not yet scheduled to a run) |
| Several slow spots: the PM export reads one PM at a time, held-value checks repeat a query, dashboard tiles check scope one by one, the work order export reads all columns, and PM rules reload in full | Performance only. | Run 7 performance pass (still open when this was written) |
| Small clean-ups: screen state on closeout settings, a shared view helper, a PM packet label, the PM import early stop, a duplicate time-limit helper, a repeated rule warning | Cosmetic or refactor only. No data effect. | Run 7 clean-up sweep (still open when this was written) |
| Some audit field names that contain "verifier" may still be hidden in the audit trail | The audit writer hides such names. Closeout was fixed. Other names need a review. | Run 7 audit and retention check (still open when this was written) |
| Public request limits: addresses in one network block share one sign-in window; one visitor can fill a link's photo cap; one message names the minimum date | Ruled trade-offs. A more generous default can be set in rule data. | Release 1.1 backlog (not yet scheduled to a run) |
| Custody check-in: people learn only after sending that a reason is required | Wording only. It needs a contract change. | Release 1.1 backlog (not yet scheduled to a run; next clean-up pass) |
| Two dialogs share a fixed form name | No effect was seen. A rename could break tests. | Release 1.1 backlog (not yet scheduled to a run; next clean-up pass) |
| The export list may show fewer than 200 of a person's own exports | Visibility is checked per row after the first 200 are read. | Release 1.1 backlog (not yet scheduled to a run; next clean-up pass) |
| Some early review leads were not re-read one by one | No evidence of change. | Release 1.1 backlog (not yet scheduled to a run; next clean-up pass) |
| An unknown site in a role grant answers "denied" or "invalid", depending on the order of checks | No data effect and no bypass. | Release 1.1 backlog (not yet scheduled to a run; next clean-up pass) |
| Adding a team member repeats a check per grant | Performance only. | Release 1.1 backlog (not yet scheduled to a run; next clean-up pass) |
| Duplicated checks in role and team code | A refactor, not a fault. Both copies are tested. | Release 1.1 backlog (not yet scheduled to a run; next clean-up pass) |
| The asset detail page reads permissions once per visit | A sign-in reloads them. | Release 1.1 backlog (not yet scheduled to a run; next clean-up pass) |
| The asset detail page keeps its own list of what each section needs | The API does not publish that list. | Release 1.1 backlog (not yet scheduled to a run; next clean-up pass) |
| A duplicated delivery channel helper | Cosmetic. | Release 1.1 backlog (not yet scheduled to a run; next clean-up pass) |
| Undo of "mark all as read" covers up to 500 notices | A deliberate cap. The screen does not say so yet. | Release 1.1 backlog (not yet scheduled to a run; next clean-up pass) |
| Quick find speed, the expired-draft job, focus after a page change, and the setup cookie after single sign-on or badge sign-in | No code location in the reports. The cookie item needs a live single sign-on test. | Release 1.1 backlog (not yet scheduled to a run; next clean-up pass) |
| Accepted compliance notes from Run 2: trusted forwarded headers, a key backup in plain form, sign-in state size, and evidence visibility | Accepted or waiting for counsel. Not engineering work. | Release 1.1 backlog (not yet scheduled to a run) |
| Install, upgrade and environment checks that were never run (see Part 3) | They need a clean host, a second release or a CI host, not code. | Run 17 (1.0 acceptance). The source also names Run 8. |
| A test fixture can reuse a sign-in past the idle timeout in long test runs | Test setup only, not the product. | Release 1.1 backlog (not yet scheduled to a run) |
| One cost check for queued report exports has no test | Test gap only. | Release 1.1 backlog (not yet scheduled to a run) |

---

## Module K (Run 9): core hooks for packs

Run 9 builds the hooks that let an industry pack add data, never code. No pack content ships in this release; the tests use a synthetic fixture pack only. Each hook below is built and tested on the server. Where a screen exists it is a lazy page.

| Hook | What a pack can add | Screen |
|---|---|---|
| Calculations | Registered calculations with versioned, approved parameter sets; append-only runs with supersede and recompute | Calculation runs and parameter sets |
| Deadline clocks | Hour clocks, minimum waits, pauses, version changes, subject clocks and review tasks | Clock panels, version changes, review tasks |
| Pack records | Record types with fields, statuses, signature levels, retention floors and anchors | Pack records list and detail |
| Attributes and transaction types | Asset attributes with corrections; pack stock transaction types | Asset attributes tab, pack stock actions |
| Signatures and identity | Signature slots with separation of duties, step-up rules, sign-only accounts, certifications and status clearance | Slot signing, certifications, signature verification |
| People and access | Qualifications scoped to a basis, requirements that warn or block, record and field visibility, read-only external accounts, protected pack flags | Qualified-on list, requirements, visibility rules, external accounts, location fields and flags |
| Permits, documents and holds | Permit template versions and slots, permits without a work order, controlled documents, holds with certification clearance, the mothballed status | Permit template versions, controlled register, holds |
| Coupling and checklists | Asset couplings, derived valid-through dates, checklists attached by pack flag, limit sets, measuring instruments, part checks, timed entries | Couplings, valid through, readings, limit sets, part checks, timed entries |
| Platform and export | Packet cover sheet, protected export, release evidence, clock health, pack switch-off blocks, hold status for devices | About (release, install checks, server clock), pack switch-off block |

Rules that hold for every hook: a regulated record is never changed or deleted, only superseded or amended; every change writes an audit row in the same transaction; the time of record of every signature is the database clock; a switch-off never hides or deletes retained records; another organization's or another site's record answers the same "not found" as an unknown id.

### Deferred screens (the server side is built and tested)

The initial page bundle has about 1 kB left of its 600 kB budget, and the budget is never raised. These screens are deferred for that reason only.

| What | Run |
|---|---|
| Permit detail, slot signing, cancel, links and the permit status screen; document pins on work orders; register retire and owner change; version retire; hold acknowledgment and the certification picker on clear (the clear dialog offers certifications) | Later UI pass |
| The asset-flag picker for checklist rules (no route lists flag definitions yet), limit fields in the template editor, instrument picking on the step screen | Later UI pass |
| The packet cover toggle and required-items view, a protected-download screen, a clock time-source picker | Later UI pass |
| The device halves of offline signing and of the hold status read | Run 8 |

### Open findings carried to the review

| Finding | Status |
|---|---|
| A plain certification can be stored twice after a client retry with a new operation key | Open (low); the client keeps the key on network errors and reloads on a reused key |
| A marked hold that overlaps planned out-of-service time is not netted against it | Open (low) |
| Times written inside a signing that still use the application clock: permit issue time, work order step recorded time, hold cleared time | Closed: these now use the database clock (see the security and integrity review below) |
| The part import does not set food grade (ruled; the flag is protected when the Food pack is on) | Closed by ruling |

### Security and integrity review before release

A compliance and security review of the whole module, two code review rounds and a full regression ran before release. What changed as a result:

| Area | Change |
|---|---|
| Permits | A permit is entered under its template's published version, with the version's fields; the server sets issue and expiry times. Pending permits block a pack switch-off, and the activating signature checks that the pack is on. A permit slot needs the slot's signer role and the qualifications the template asks for. Whether a permit is current, the minimum wait, the expiry sweep and reminders are judged on the database clock. A start recorded late is judged against the permits in force at that time. A linked permit counts only for the order's own asset, location or site. A start and a permit cancel cannot race. A legally required permit item cannot be removed or made optional. "Verified until" never runs past the permit's expiry. |
| Add permit dialog | The dialog shows one input for each field of the permit's published version, sends those values, and shows the server's message under the input it belongs to. The issued and expires inputs are gone, because the server sets both times. |
| Deadline clocks | A breached clock stays breached when a later version change lengthens its due date. |
| Signatures | A shared workstation device signs as a shared device. An offline device signature needs a first online signing in the session, stores the capture time and the device, and is never accepted on its own for a record that needs a full electronic signature. Step and closeout times of record use the database clock, and the database refuses a signature time far from its own clock. Signing refusals write one audit row each. The sign-only signer role cannot be edited. A permit slot signing must name the permit version it read. |
| Visibility and external accounts | Hidden record types and fields stay hidden on every secondary list (record types, signature levels, switch-off blockers, packet cover sheets, asset validity, pending anchors, holds, certification checks, the asset timeline, calculations, review tasks). External and sign-only accounts cannot gain rights through delegations or teams, and the signature policy checks the signing right at the order's own site. |
| Secrets | An external account invitation link is not kept for request replay. A protected export refuses a client operation id, so no hash of the passphrase is stored. |
| Cost fields | Hiding money fields from a caller without cost access no longer hides counts such as page totals. |

Carried after this review (known, accepted for this release):

| Item | Status |
|---|---|
| The hold timeline (start, age, downtime, restore time), the closeout round times, addendum and timed entry times and the audit time still use the application clock; the signature times themselves use the database clock | Accepted for this release; a later pass moves them together |
| Refusing to remove a legally required permit item does not write an audit row | Open (low) |
| A signing whose database write waits on a lock for more than two minutes fails as a server error instead of a handled refusal; signatures are never imported | Open (low) |
| Read-only external accounts cost one lookup per record in the record visibility check | Open (low, performance) |
| A start that happens as part of another step checks permits without the lock an explicit start takes | Open (low) |
| The mobile app's packages carry 21 low or moderate advisories from Run 8, none high or critical | Open (low) |

## Safety pack (Run 12, Pack A)

Run 12 ships the first industry pack on the Module K hooks: the Safety pack, as data files in `Wrenchwell.Packs.Content/safety` (one file per family: energy control, permits, equipment and operators, personal protective equipment, incidents). The content is **structure only**: empty templates, field layouts, statuses, signature slots, role templates, notification types, dashboard tiles, report definitions and retention lines. No standards text, no procedure text and no compliance or certification claim ships. Every starter item is labelled "starter, review by your safety person", every notice reads "notice text supplied by the licensee or counsel", and a source number appears only where the item cites its own reference; otherwise the retention line says "none stated in the sections read" and the record is kept until the licensee sets a period.

### Contents (structure only)

| Family file | What it holds |
|---|---|
| Energy control | Applicability notice placeholder, lockout asset flags, the procedure document kind and header layout, the exception claim, the periodic inspection record with its clock and review templates, the per-job lockout record, the procedure exchange, the lockout inspection register and its tiles, the Safety Coordinator, Entry Supervisor, Authorized Employee and evaluator role templates |
| Permits | Confined-space entry and hot work permit templates (empty fields with keys, kinds and roles), the permit program review record, the permit board tile and the permit register report |
| Equipment and operators | Powered truck and overhead crane asset classes, the pre-use starter, crane tier templates, PM definitions, operator and repairer requirements, the certification and refresher records |
| Personal protective equipment | The hazard assessment certification and the PPE training record (both lock on signing), the reassessment review (interval set by the customer, none shipped) and the retraining review |
| Incidents | The incident record (open, investigating, closed; approval signature before close; sealed on close; addenda after), the incident type and severity starter lists, the visibility rule (Safety Coordinator template and the site supervisor; the creator reads their own record), the follow-ups (permit program review, truck operator refresher), the incident notification types, the "Open incidents" tile and the safety and compliance dashboard page |

Every regulated record is written by a person only: an AI, a rule, an import, a sync, a system job or a service account is refused and the refusal is audited. Incident records are private by rule: everyone else, the Administrator included, gets the same answer as for an unknown record in lists, search, exports, packets, notifications, escalations, the audit viewer and dashboard drill-downs, and every full view by someone other than the creator is audited.

### Owed human checks before the Safety pack is used

| Check | Who |
|---|---|
| Counsel review of every shipped default: retention lines and floors, the acknowledgment of a shorter retention setting, the incident privacy rule and who may see an incident, the claim warning that discloses an incident's type and date, request text staying visible after a request becomes an incident, no anonymous incident reports | Counsel |
| Practitioner review of every default and refusal sentence: statuses, signature slots and meanings, required fields, follow-ups, review intervals, role template verbs, tile definitions | Safety practitioner |
| The notice wording of every applicability notice (the shipped text is a placeholder) | Counsel and the licensee |
| Offline permit behaviour and the offline procedure copy on a real device (the device halves are tested on the web target only) | Practitioner on a real device |
| The safety data sheet reaches the screen within two taps from the work order safety panel on a phone | Practitioner |
| The audit packet for one procedure is ready within 60 seconds on the licensee's data (the seeded test set records the time; it is not a CI gate) | Practitioner |

### Open questions for counsel (recorded, not asked)

The open questions of F1 section 7 (items 1 to 12) are recorded in the rulings register and not answered by this release. The ones the Safety pack depends on most: whether request text may stay visible to request reviewers after the request becomes an incident; whether the Administrator and the Auditor should be subject to the incident rule; whether the claim warning may disclose an incident's type and date to claim viewers; how long an exception claim stays valid (no expiry is built); who may acknowledge a retention setting shorter than the source floor; and whether anonymous incident reports should ever be allowed (they are not).

## Fleet pack (Run 13, Pack B)

The Fleet pack is switched off by default. An administrator switches it on per site, after an applicability notice. It ships as content version 1.0.5, effective 2026-11-21, marked **unverified** until its release gates close. Every screen shows that state. The pack records and reminds; it never says a vehicle or a carrier is compliant. Screens say "valid through" and "held".

### Contents (structure only)

| Area | What ships |
|---|---|
| Vehicle record | The `vehicle` asset class, with required and person-only fields. The five attributes (year, marked, company number, ownership, owner name) are dated, with as-of reads. The flags are bus and public road. The lists are disposal reasons, coupling kinds and out-of-service reasons. Couplings are dated. Disposal is refused while a hold, an out-of-service episode, a regulated clock or an official order is open. |
| Driver inspection reports (DVIR) | Starter item NAMES only (labelled "starter, review by your fleet manager"). The badge driver signs with a PIN, and a defect holds the vehicle and opens a work order. Repairs are certified on a completed work order ("repair unnecessary" is a separate outcome), with a second certifier and a small-fleet exception. The next driver reviews and signs. Late entries require a reason. A request can be converted to a report. There are seven site settings, and each change is approved by a second administrator. |
| Maintenance and periodic inspection | The periodic inspection report has components, is signed by the inspector only, locks on signing, takes addenda, and can be printed with a summary and a QR code. A failed component opens a work order and the report counts as not passed. Valid-through dates are derived from the record. The bus emergency-exit test and the State program inspection are recorded too. Two PM definitions are targeted by flag: periodic, with a lead time and a hard maximum, and bus exit. The inspection and brake templates are EMPTY. Closeout requires a "nature" field. Overdue regulated items appear on readiness, and a return to service with one requires a reason. |
| Retention | Two-clock retention lines for work orders, inspection records and instances, and the bus exit test, anchored on record fields. The holder of `retention.acknowledge_floor` acknowledges a setting shorter than the floor. No end date is shown until every clock is anchored. |
| Qualification | Requirements for signing the periodic report and for being assigned periodic or brake inspections. The product checks that the evidence exists, never whether it is adequate. The default response is a warning (signing needs a reason and notifies the supervisor); a block is an opt-in setting per requirement. "Ended" counts as current on the ended date. Deactivating a person ends their inspector roles. |
| Out of service and roadside | The official out-of-service order is a pack record that puts the vehicle out of service. The vehicle cannot return until each required repair is completed and signed back into service; there is no override. A roadside inspection record carries the 24-hour copy and certification clocks on review tasks. |
| Vehicle file and board | A `vehicle` packet over the existing record types. Its cover sheet gives the DVIR date range and lists missing or expired items, and quotes the latest audit chain check without running one. The fleet board and the "files in retention" report are registered sources; their tiles say "not set up" where there is no data yet. Site and role visibility apply to both. |
| Roles | Seven role templates: vehicle editor, disposer, fleet manager, shop lead, DVIR certifier, periodic inspector, and out-of-service recorder. Each can be given only at a site where Fleet is on. |

Every regulated record is written by a person only. A write from an AI, a rule, an import, a sync, a system job or a service account is refused, and the refusal is audited. The pack ships no standards text and no appendix tables. Each item names its own reference, or says none is stated.

### Owed human checks before the Fleet pack is used

| Check | Who |
|---|---|
| Review every shipped default and refusal sentence: retention lines, floors and anchors, DVIR settings and their defaults, certification outcomes and who may certify, qualification requirements and their warn/block default, signature slots and meanings, the hold and return-to-service rules, and role template verbs | Counsel and a fleet practitioner |
| Notice wording: the applicability notice and every notification text (the shipped text is a placeholder) | Counsel and the licensee |
| Read the four 2026 amendments (396.3 on 2026-07-21, 396.9 on 2026-06-22, 396.11 and 396.13 on 2026-02-19) before the content is marked verified | Counsel (release gate) |
| Appendix A to Part 396 and 49 CFR 390.32: whether a report held only in this system and signed electronically is accepted | Counsel (release gate; nothing from either is collected or shipped) |
| Fill in a DVIR offline on a real phone in a dead-zone yard, then sync it (the web target is tested; the device is not) | A driver on a real device |
| Time a vehicle file packet on real data: one minute is the target. It was measured only on the seeded set (730 reports); there is no CI gate. | Fleet practitioner on the licensee's data |

### Open questions for counsel (recorded, not asked)

The open questions of F4 section 7 (Business Requirements Module F4, items 1 to 14) are not answered by this release. The ones the Fleet pack depends on most:
- the 396.3(c) retention reading, and where electronic records are "retained";
- the 2026 amendments and the 30-day record period;
- appendix A and 390.32 for system-only signed reports;
- whether a simple electronic signature "certifies" under 396.21(a)(6);
- who may certify a repair or "repair unnecessary";
- whether the 12-month count for an own-shop inspection runs to the day or to the month end;
- qualification evidence for outside inspectors, and who counts as the brake inspector;
- re-inspection on the same report;
- the acceptable delay for a late DVIR;
- the minimum no-defect check;
- whether a lease return or a group transfer "leaves control";
- which State programs are equivalent;
- whether an early bus exit test restarts the 90 days;
- which customers are exempt.

## Healthcare facilities pack (Run 13b, Pack B2)

The Healthcare facilities pack is switched off by default. An administrator switches it on per site, after an applicability notice. It ships as content version 1.0.4, marked **unverified** until its release gates close (reading the current official text and confirming the editions). It records and reminds; it never certifies. It ships no standards text and no frequency: every interval, limit, range and source is the licensee's own, typed in with its source.

### What is new

| Area | What ships |
|---|---|
| Notice and assets | The applicability notice (six statements) at switch-on; a life-safety class group with six classes and the life-safety flag; empty test templates for the licensee's own steps; waivers and code editions on file; emergency supply markings per location. |
| Impairments | The fire protection impairment record with its limit clock (strict breach, warnings and escalation to the roles the licensee names), the response (evacuated or fire watch), the fire watch log, the restoration and its sign-off by a different person, the prompt at a shutdown, the board and history reports. |
| Doors and environment | The door class with its two person-only flags and the hardware value check (a finding derived on read, never stored), bulk flag setting with a reason, the door round, the door exceptions report; controlled-environment readings against the licensee's own range with a note required out of range. |
| Plans and agency evidence | The fire control plan register (the customer's file, approved by a second person, current from its effective date); the plan checklist of topics (signed, sealed); agency inspections with certificate replacement by addendum; agency findings that close only after the linked work order's closeout. |
| Surveyor packet | The site file packet for one site and date range: sections in a fixed order, the cover sheet with present, expired, missing and overdue facts, progress on the export status, a 250 MB cap refused before the build. |
| Auditor access | A time-limited external account that can view and never export, extended only by an audited action, with a printable access log. |

### What it records and what it does not do

It records what people enter and reminds them; it never decides compliance, never shows a verdict word, and never shows a score. AI never signs, and AI output never reaches a regulated record without a person. Rules, imports, sync, API keys and system jobs cannot create, sign, end or close a regulated record: each attempt is refused with one audit row, with no approval queue. No patient data is collected.

### Behaviour changes

- A retention period proposal for a Healthcare record type needs a typed source, whatever its basis.
- An auditor account cannot export (no packet, no report export).
- Closing an agency finding needs the linked work order's closeout and a closing note.
- The certification as-at read answers 404 for a site the caller cannot see.
- An API key's expiry cap uses the business date of the request clock.
- An external_read account always needs a second factor, and a person holding an external account is refused on the single sign-on paths.
- A plan revision approved with a later effective date is approved but not yet current: the earlier revision stays current and approved until that date, in the stored current revision and on every read; a Worker job (every cycle) makes the switch once the date has come at the site. A first revision takes effect at approval.
- An auditor or other external account sees nothing of the Healthcare area's own screens and reports; their scoped records are read through the record screens only.
- A breached impairment limit stays breached when the restoration is entered later with an earlier time; the record reads over the limit.
- When the roles named for an escalation are not set, a breached clock escalates to the clock's role, else the approvers, else the viewers at the site, and the fallback is recorded.

### Carried fixes

The twelve carried fixes are built and listed in the appendix, each with its closure note.

### Migrations

M257 to M263, sequential in build order (the spec's proposed M290 to M329 range was not used). M254 is an absent number. No migration changes a frozen one; every change to an existing table is additive or relaxing and disclosed (M260 relaxes the pack setting value CHECK to accept a list).

### Known limits

- The site file packet is capped at 250 MB of attachments per ZIP; a larger range is refused before the build.
- A door round is attributed to every door on its work order (one order per door, or a repeat-per-asset round, for per-door attribution).
- The door route cap of 100 stops applies; more doors take several routes.
- No PDF engine: the packet is readable HTML and electronic JSON and CSV.
- Auditors have no export by design.

### Owed human checks before the Healthcare pack is used

| Check | Who |
|---|---|
| Review the pack content and this section: the notice, every refusal sentence, every starter label | Counsel and a healthcare facilities practitioner |
| Release gates: read the current official 482.41 text and confirm the NFPA editions before the content is marked verified | Counsel (release gate) |
| Time the site file packet on real data: one minute is the target for three years at one 200-bed site | Practitioner on the licensee's data |

### Open questions for counsel (recorded, not asked)

The ten F6 open questions are carried, not answered here: applicability of 482.41 to each facility type; the frequencies and NFPA editions followed; the 10-hour clock (from what instant, per system or portion, whether short shutdowns add up); the fire watch interval, training and log form; whether "equipment" in 482.41(d)(2) reaches medical equipment; retention periods; what "regular" agency inspection means and whether an electronic record counts as written evidence; infection control and water management; what a surveyor asks on arrival and how records are accessed; who does what at 2 a.m.

## Part 3. Owed human checks

Nobody has done these. Each line says who should do it. No line is a sign-off.

| Check | Who should do it |
|---|---|
| Watch the one narrated Run 7 walkthrough video, which covers everything new since Run 1. Earlier narrated demos were dry-run by a script, not watched by a person. | The product owner, before the Run 7 merge |
| See a real email arrive from a configured mail server: mention notices, PM reminders and digests, and scheduled report emails | The licensee's IT administrator, with the maintenance manager |
| Commit a people import with mail configured. On the build machine it is refused because no mail server is set. | The licensee's administrator |
| Use a real phone: three-tap closeout, "My day", pre-use checks and QR scanning with the camera | A technician (maintenance practitioner) |
| Use the native mobile app through a full day offline on a real phone: sync, a conflict, a remote wipe and workstation mode. Push needs a provider first. | A technician, with the licensee's administrator |
| Check the browser list on real phones, and print on real label printers and scanners | The licensee's IT administrator |
| Open exported CSV files that contain edge characters in Excel or LibreOffice, and confirm nothing runs as a formula | The licensee's administrator or a reviewer with a spreadsheet |
| Send webhook push to a real address. Push is switched off by design, so the outbound-call decision comes first. | The product owner (decision), then an integration engineer |
| Review retention periods: work orders, PMs, inspections, projects, the run log, and erasure of evidence and passkey data | Counsel |
| Review the audit packet, the sandbox and the BI views | Counsel |
| Decide on personal-data erasure for deactivated users | Counsel |
| Clear the trademark and domain for the name Wrenchwell. Run 1 marked this a release blocker. | Counsel |
| Review the screens and defaults as a practitioner. Every screen was auto-reviewed, and many defaults came from AI personas. | Maintenance, reliability, storeroom, purchasing, compliance and operations practitioners |
| Confirm the defaults marked "to confirm": qualification warning 30 days, API key life 365 days, request limits, the public photo caps, and the people import limits | The product owner, with a practitioner |
| Decide whether an expired SAML signing certificate should still work at sign-in (today it does) | The product owner |
| Review accessibility. No accessibility review was done and no conformance is claimed. | An accessibility reviewer, if the licensee needs one |
| Sign with a badge PIN, live, on the success path. Only the refusal was shown live. | A supervisor with a badge holder |
| Verify as an independent supervisor with a signature, run a real approval flow, use the PIN and password signing dialogs, and have a second person receive a mention | A supervisor and a planner |
| Walk the planning actions by hand: board drag and bulk move, freeze and thaw, schedule dialog, rule enable, project moves, clock extension, PM import, skip and retire, meter forecast numbers, and a person from another site | A planner and an administrator |
| Test single sign-on with a real identity provider, and passkeys with a real security key or phone | The licensee's IT administrator |
| Connect a real malware scanner and check that infected files are held | The licensee's IT administrator |
| Run the CI workflow on GitHub for the first time. It is set to manual start only. | The product owner (vendor engineering) |
| Provide a certificate to protect the key ring, and check per-address counting through the packaged proxy | The licensee's IT administrator |
| Watch the system over real days: daylight saving changes, month ends and the worker running for days | The licensee's administrator, in the first weeks |
| Run on a host without time-zone data | The licensee's IT administrator, if such a host is used |
| Install from the document on a clean host, upgrade from one release to the next, run the no-outbound-call test with a DNS sinkhole, and restore on a clean host | The licensee's IT administrator, or Run 17 |
| Re-read the open audit and approval items for user deactivation, roles and scanning one by one | The build team, in Run 17 |
| Connect a real BI tool to the reporting views, with a login role created by a database administrator | The licensee's database administrator |
| Open the executive summary and audit packet files outside the browser | A compliance reviewer |
| Run the sandbox reset and retry paths in a browser, and look at the operator console sandbox pages | The platform operator |
| Check, live, the items so far proven only by tests and code reading: reservation purge, race fixes, receipt replay, export memory, database role ownership, transfer rollback, and passkey sign-in with the Home page | The build team, in Run 17 |
| Check that a purchasing person with view rights only sees vendor prices as intended | A purchasing practitioner |
| See the idle sign-out warning in a live session. Only automated tests cover it. | Any administrator |
| Run the one full regression at the final Run 7 head. Run 7 items were checked with targeted test runs only, and several have not run on a live stack yet. | The build team, before the Run 7 merge |
| Check the first-use branch of the KPI snapshot screen on a fresh database before the snapshot hour | The build team |
| Install the .NET 10.0.15 runtime on every machine that runs Wrenchwell | The licensee's IT administrator |
| Review every Module K default and refusal sentence with a practitioner before the first pack ships: signature levels, retention floors, qualification warnings and blocks, hold reasons, limit sets, timed entry windows | Maintenance, compliance and safety practitioners |
| Review the time-of-record rule (database clock on every signature) and the masked export trail rows that no longer match the stored audit row hash | Counsel |
| Walk the Module K screens by hand on a live stack with a real second person: slot signing with separation of duties, a sign-only account, an external read account that expires, a hold with a certification clearance, a pack switch-off that is blocked | A supervisor, an administrator and an auditor |
| Confirm the clock health time source for the install (none ships; an approved source is configuration only) | The licensee's IT administrator |

---

## Known limits

These numbers come from the rule data shipped in the system seed. Many are defaults marked "to confirm". An organization can approve its own version of most rule sets. The platform operator can set an organization's own limits.

| Limit | Value | Where it is set (rule set, key) |
|---|---|---|
| Rows in one parts, stock levels or vendors import | 5000 | inventory.import, max_rows |
| Rows in one PM import | 5000 | scheduling.pm (version 3), import_max_rows |
| Rows in one people import | 200 | imports.users, max_rows |
| Invitations made by import per organization in 24 hours | 2000 | imports.users, daily_max |
| Rows in any other import (assets, locations, work orders and others) | 50 000 | platform.operational_defaults, import.max_rows |
| Rows per import for an organization, unless the operator sets another limit | 50 000 | platform.operations_defaults, limit.import_rows |
| Rows in a work order, request, override, scheduling or automation log export | 50 000 | exports, max_rows |
| Rows in an inventory export | 50 000 | inventory.export, max_rows |
| Rows in a purchasing export | 50 000 | purchasing.export, max_rows |
| Rows in a report export | 50 000 | reporting.export, max_rows |
| Report exports above this many rows are queued | 10 000 | reporting.export, queue_rows |
| Days a queued export file is kept | 30 | reporting.export, export_retention_days |
| Days after expiry before a queued export file is removed | 0 | reporting.export, content_clear_days |
| Rows in a schedule CSV | 10 000 | scheduling.export, csv_max_rows |
| Rows a report shows on screen | 2000 | reporting.query, max_rows |
| Time limit for a report query, also used for streamed exports | 15 seconds | reporting.query, timeout_seconds |
| Rows in a report print view | 1000 | reporting.print, max_rows |
| Size of one uploaded file, including import files | 26 214 400 bytes (25 MB) | platform.operational_defaults, file.max_bytes |
| File types accepted for upload | PDF, PNG, JPEG, CSV, plain text | platform.operational_defaults, file.allowed_content_types |
| Size of a logo for printed output | 524 288 bytes (512 KB) | platform.operational_defaults, branding.logo_max_bytes |
| File storage per organization | 10 737 418 240 bytes (10 GB) | platform.operations_defaults, limit.file_storage_bytes |
| Photos on one public request | 5 | requests.intake, intake.max_photos |
| Size of one public request photo | 10 MB | requests.intake, intake.max_photo_mb |
| Total size of one public request | 25 MB | requests.intake, intake.max_request_mb |
| Photos on forms not yet sent, per public link | 40 | requests.intake, intake.max_unsubmitted_photos_per_link |
| Size of photos on forms not yet sent, per public link | 200 MB | requests.intake, intake.max_unsubmitted_mb_per_link |
| Size of one audit packet | 200 MB | reporting.packet, max_total_mb |
| Days an audit packet file is kept | 30 | reporting.packet, packet_retention_days |
| Rows per page in lists | 200 | platform.operational_defaults, page.max_size |
| Work orders in one bulk action | 100 | workorders.list, workorders.bulk_max_selection |
| Live tiles per dashboard | 12 | reporting.dashboard, max_tiles |
| Recipients per report schedule | 50 | reporting.schedule, max_recipients |
| Recipients per KPI alert | 25 | reporting.alert, max_recipients |
| Requests per organization in each 60-second window | 6000 | platform.request_limits, http.organization_requests_per_window and http.window_seconds |
| Requests per client in each 60-second window | 1200 | platform.request_limits, http.client_requests_per_window |

There is no separate rule set named "imports" or "files" or "attachments" in the seed. The general import and file limits sit in the platform defaults shown above.

---

## Upgrade notes

Read these before the upgrade window. The upgrade steps are in `docs/runbooks/upgrade.md`.

1. **Install the .NET 10.0.15 runtime everywhere.** A denial-of-service flaw in .NET (CVE-2026-118747) is fixed in version 10.0.15. The build pins the affected package, System.Formats.Cbor, to 10.0.15. But the running services load that part from the .NET runtime installed on the machine. So the fix only takes effect where the 10.0.15 runtime is installed. The build machine still ran 10.0.14 when this was written.
2. **Public request forms open during the upgrade may need a reload.** The check that each form is sent only once now reads the form's token in a stricter way. A visitor who opened a form before the upgrade may need to reload it before sending. Requests already stored are not affected. There is no fallback to the old check, because it would reopen the gap. Photos a visitor added to such a form before the upgrade are not attached to the request sent after it; the visitor adds them again.
3. **Set the public address before using public request links.** In production, the public request form now refuses to work when the installation's public address is not set. Visitors see "This installation is not ready to receive public reports." The setting is in the install guide.
4. **Email fingerprints in the audit trail change at the upgrade.** The upgrade adds a secret key for each organization, created automatically for every existing one. After the upgrade, the short email fingerprint written into new audit entries is keyed with it. Older audit entries keep their old fingerprint and are never rewritten. So the same email gives a different fingerprint before and after the upgrade, and in different organizations. The application cannot read the key directly, and the platform operator's account now reads the organization list column by column. The source names no manual step and no reissue of tokens for this change. Its requirement states that an organization export must not carry the key to another installation.
5. **Request records are purged only through a controlled path.** The application can no longer delete request records directly. Retention purges still work as before. There is nothing to do.
6. **A role grant limited to named sites needs at least one site.** Granting a role to a user, an invitation or a team with "named sites" and no site chosen is refused with "Choose at least one site". Adding a person to a team whose grant has no site is refused too. A team grant with a future start date above your own rights is also refused at join. This is intended.
7. **Some organization-wide pages need the right on all sites.** Seals, chain verification, legal holds, purge policies, retention policy proposals, stamps and purge records now need the records or audit right on every site. A person with the right at one site only is refused.
8. **Closeout settings need a second administrator.** A change to closeout settings becomes a draft. It takes effect only when a different administrator approves it.
9. **For API users: a site filter must be a real site.** Exports that are given a building, floor or room as the site now answer "not found", instead of an empty file. This is in `docs/api/CHANGELOG.md`.
10. **For API users: an API key cannot queue a report export.** A report export larger than the streamed limit is queued for a person. An API key asking for one gets "Only a person can queue a report export" instead. Smaller exports still stream to an API key.

---

## Appendix. Every Closed or Resolved requirement entry

Each requirement entry with status Closed or Resolved is listed once. "Partial" means part of it is in Part 2. The area is the Part 1 section that describes it. Some entries are internal fixes, such as test repairs and small hardening items; they are counted under the nearest area.

| Entry | Status | Outcome | Area |
|---|---|---|---|
| MOB-02 | Closed | Built | Platform and API |
| MOB-03 | Closed | Built | Requests |
| MOB-08 | Closed | Built | Platform and API |
| MOB-09 | Closed | Built | Platform and API |
| MOB-24 | Closed | Built | Work orders |
| MOB-25 | Closed | Built | Work orders |
| MOB-26 | Closed | Built | Work orders |
| AM-01 | Resolved | Built | Pack enablement (Run 9, Module K) |
| AM-02 | Resolved | Built | Pack enablement (Run 9, Module K) |
| AM-03 | Resolved | Built | Pack enablement (Run 9, Module K) |
| AM-04 | Resolved | Built | Pack enablement (Run 9, Module K) |
| AM-05 | Resolved | Built | Pack enablement (Run 9, Module K) |
| AM-06 | Resolved | Built | Pack enablement (Run 9, Module K) |
| AM-07 | Resolved | Built | Pack enablement (Run 9, Module K) |
| AM-08 | Resolved | Built | Pack enablement (Run 9, Module K) |
| AM-09 | Resolved | Built | Pack enablement (Run 9, Module K) |
| AM-10 | Resolved | Built | Pack enablement (Run 9, Module K) |
| AM-11 | Resolved | Built | Pack enablement (Run 9, Module K) |
| AM-12 | Resolved | Built | Pack enablement (Run 9, Module K) |
| AM-13 | Resolved | Built | Pack enablement (Run 9, Module K) |
| AM-14 | Resolved | Built | Pack enablement (Run 9, Module K) |
| AM-15 | Resolved | Built | Pack enablement (Run 9, Module K) |
| AM-16 | Resolved | Built | Pack enablement (Run 9, Module K) |
| AM-17 | Resolved | Built | Pack enablement (Run 9, Module K) |
| AM-18 | Resolved | Built | Pack enablement (Run 9, Module K) |
| AM-19 | Resolved | Built | Pack enablement (Run 9, Module K) |
| AM-20 | Resolved | Built | Pack enablement (Run 9, Module K) |
| AM-21 | Resolved | Built | Pack enablement (Run 9, Module K) |
| AM-22 | Resolved | Built | Pack enablement (Run 9, Module K) |
| AM-23 | Resolved | Built | Pack enablement (Run 9, Module K) |
| AM-24 | Resolved | Built | Pack enablement (Run 9, Module K) |
| AM-25 | Resolved | Built | Pack enablement (Run 9, Module K) |
| AST-01 | Closed | Built | Assets and locations |
| AST-02 | Closed | Built | Assets and locations |
| AST-03 | Closed | Built | Assets and locations |
| AST-04 | Closed | Built | Assets and locations |
| AST-05 | Closed | Built | Assets and locations |
| AST-06 | Closed | Built | Assets and locations |
| AST-07 | Closed | Built | Assets and locations |
| AST-08 | Closed | Built | Assets and locations |
| AST-09 | Closed | Built | Assets and locations |
| AST-10 | Closed | Built | Assets and locations |
| AST-11 | Closed | Built | Assets and locations |
| AST-12 | Closed | Built | Assets and locations |
| AST-15 | Closed | Built | Assets and locations |
| AST-16 | Closed | Built | Assets and locations |
| AST-17 | Closed | Built | Assets and locations |
| AST-18 | Closed | Built | Assets and locations |
| AST-19 | Closed | Partial (see Deferred) | Assets and locations |
| AST-20 | Closed | Built | Assets and locations |
| AST-21 | Closed | Built | Assets and locations |
| AST-22 | Closed | Built | Assets and locations |
| AST-23 | Closed | Built | Assets and locations |
| AST-24 | Closed | Partial (see Deferred) | Assets and locations |
| AST-25 | Closed | Built | Assets and locations |
| AST-26 | Closed | Built | Assets and locations |
| AST-29 | Closed | Built | Assets and locations |
| AST-30 | Closed | Built | Assets and locations |
| C-01 | Closed | Built | Platform and API |
| C-02 | Closed | Built | Platform and API |
| C-03 | Closed | Built | Platform and API |
| C-04 | Closed | Built | Platform and API |
| C-08 | Closed | Built | Platform and API |
| C-09 | Closed | Built | Platform and API |
| C-10 | Closed | Built | Platform and API |
| C-14 | Closed | Built | Platform and API |
| C-15 | Closed | Built | Platform and API |
| C-16 | Closed | Built | Platform and API |
| CO-1 | Closed | Built | Work orders |
| CO-2 | Closed | Built | Work orders |
| CO-3 | Closed | Built | Work orders |
| CO-4 | Closed | Built | Platform and API |
| CO-5 | Closed | Built | Work orders |
| CO-6 | Closed | Built | Platform and API |
| CO-A | Closed | Built | Platform and API |
| CO-B | Closed | Built | Platform and API |
| CO-C | Closed | Built | Platform and API |
| CO-I | Closed | Built | Platform and API |
| CO-R5-1 | Closed | Built | Inventory and purchasing |
| CO-R5-2 | Closed | Built | Inventory and purchasing |
| CO-R5-3 | Closed | Built | Inventory and purchasing |
| CO-R6-1 | Closed | Built | Inventory and purchasing |
| CO-R6-2 | Closed | Built | Inventory and purchasing |
| CO-R6-3 | Closed | Built | Scheduling and PMs |
| CO-R6-4 | Closed | Built | Work orders |
| CO-R6-5 | Closed | Built | Inventory and purchasing |
| CO-R6-6 | Closed | Built | Reporting |
| CO-R6-7 | Closed | Built | Inventory and purchasing |
| CO-R7-1 | Resolved | Built | Platform and API |
| CO-R7-10 | Resolved | Built | Platform and API |
| CO-R7-11 | Resolved | Built | Reporting |
| CO-R7-12 | Resolved | Built | Platform and API |
| CO-R7-13 | Resolved | Built | Reporting |
| CO-R7-14 | Resolved | Partial (see Deferred) | Requests |
| CO-R7-15 | Resolved | Partial (see Deferred) | Platform and API |
| CO-R7-16 | Resolved | Partial (see Deferred) | Scheduling and PMs |
| CO-R7-17 | Resolved | Built | Reporting |
| CO-R7-18 | Resolved | Partial (see Deferred) | Platform and API |
| CO-R7-19 | Resolved | Built | Platform and API |
| CO-R7-2 | Resolved | Built | Reporting |
| CO-R7-3 | Resolved | Built | Work orders |
| CO-R7-4 | Resolved | Built | Work orders |
| CO-R7-5 | Resolved | Built | Scheduling and PMs |
| CO-R7-6 | Resolved | Built | Platform and API |
| CO-R7-7 | Resolved | Built | Reporting |
| CO-R7-8 | Resolved | Built | Scheduling and PMs |
| CO-R7-9 | Resolved | Built | Inventory and purchasing |
| E4-COMMENTS | Closed | Built | Requests |
| INV-01 | Closed | Partial (see Deferred) | Inventory and purchasing |
| INV-02 | Closed | Built | Inventory and purchasing |
| INV-03 | Closed | Built | Inventory and purchasing |
| INV-04 | Closed | Partial (see Deferred) | Inventory and purchasing |
| INV-06 | Closed | Partial (see Deferred) | Inventory and purchasing |
| INV-07 | Closed | Built | Inventory and purchasing |
| INV-08 | Closed | Partial (see Deferred) | Inventory and purchasing |
| INV-09 | Closed | Built | Inventory and purchasing |
| INV-10 | Closed | Built | Inventory and purchasing |
| INV-11 | Closed | Built | Inventory and purchasing |
| INV-12 | Closed | Built | Inventory and purchasing |
| INV-13 | Closed | Built | Inventory and purchasing |
| INV-15 | Closed | Partial (see Deferred) | Inventory and purchasing |
| INV-16 | Closed | Built | Inventory and purchasing |
| INV-17 | Closed | Partial (see Deferred) | Inventory and purchasing |
| INV-18 | Closed | Partial (see Deferred) | Inventory and purchasing |
| INV-19 | Closed | Built | Inventory and purchasing |
| INV-20 | Closed | Partial (see Deferred) | Inventory and purchasing |
| INV-22 | Closed | Built | Inventory and purchasing |
| INV-23 | Closed | Partial (see Deferred) | Inventory and purchasing |
| INV-24 | Closed | Partial (see Deferred) | Inventory and purchasing |
| INV-28 | Closed | Built | Inventory and purchasing |
| INV-29 | Closed | Built | Inventory and purchasing |
| INV-30 | Closed | Partial (see Deferred) | Inventory and purchasing |
| INV-33 | Closed | Built | Inventory and purchasing |
| L-AST13-INV31 | Closed | Deferred (nothing built) | Assets and locations |
| L-DD1 | Closed | Built | Platform and API |
| L-R3 | Closed | Built | Assets and locations |
| L-UX1-CANCEL | Closed | Built | Platform and API |
| L-UX1-FORMSCAN | Closed | Built | Platform and API |
| L-UX1-L1 | Closed | Built | Platform and API |
| L-UX1-L4 | Closed | Built | Platform and API |
| ONB-R7-1 | Resolved | Built | Onboarding |
| ONB-R7-2 | Resolved | Built | Onboarding |
| ONB-R7-3 | Resolved | Built | Onboarding |
| ONB-R7-4 | Resolved | Built | Onboarding |
| ONB-R7-5 | Resolved | Partial (see Deferred) | Onboarding |
| ONB-R7-6 | Resolved | Built | Onboarding |
| ONB-R7-7 | Resolved | Built | Onboarding |
| ONB-R7-8 | Resolved | Built | Reporting |
| REL-R7-1 | Resolved | Built | Platform and API |
| REL-R7-2 | Resolved | Built | Platform and API |
| REL-R7-3 | Resolved | Built | Platform and API |
| REL-R7-4 | Resolved | Built | Platform and API |
| REL-R7-5 | Resolved | Built | Platform and API |
| REL-R7-6 | Resolved | Built | Onboarding |
| FR-R7-1 | Resolved | Built | Reporting |
| FR-R7-2 | Resolved | Built | Reporting |
| FR-R7-3 | Resolved | Built | Platform and API |
| FR-R7-4 | Resolved | Built | Platform and API |
| FR-R7-5 | Resolved | Built | Platform and API |
| FR-R7-6 | Resolved | Built | Platform and API |
| FR-R7-7 | Resolved | Built | Reporting |
| FR-R7-8 | Resolved | Built | Requests |
| PEN-01 | Resolved | Built (Run 9 R1 amendment) | Scheduling and PMs |
| PEN-02 | Resolved | Built | Pack enablement (Run 9, Module K) |
| PEN-03 | Resolved | Built | Pack enablement (Run 9, Module K) |
| PEN-04 | Resolved | Built | Pack enablement (Run 9, Module K) |
| PEN-05 | Resolved | Built | Pack enablement (Run 9, Module K) |
| PEN-06 | Resolved | Built | Pack enablement (Run 9, Module K) |
| PEN-07 | Resolved | Built | Pack enablement (Run 9, Module K) |
| PEN-08 | Resolved | Built | Pack enablement (Run 9, Module K) |
| PEN-09 | Resolved | Partial (see the entry: Deferred) | Pack enablement (Run 9, Module K) |
| PEN-10 | Resolved | Partial (see the entry: Deferred) | Pack enablement (Run 9, Module K) |
| PEN-11 | Resolved | Built | Pack enablement (Run 9, Module K) |
| PEN-12 | Resolved | Built | Pack enablement (Run 9, Module K) |
| PEN-14 | Resolved | Built | Pack enablement (Run 9, Module K) |
| PEN-15 | Resolved | Built | Pack enablement (Run 9, Module K) |
| PEN-17 | Resolved | Built | Pack enablement (Run 9, Module K) |
| PEN-18 | Resolved | Built | Pack enablement (Run 9, Module K) |
| PEN-19 | Resolved | Built | Pack enablement (Run 9, Module K) |
| PEN-20 | Resolved | Built | Pack enablement (Run 9, Module K) |
| PEN-21 | Resolved | Built | Pack enablement (Run 9, Module K) |
| PEN-22 | Resolved | Partial (client half Deferred to Run 8) | Pack enablement (Run 9, Module K) |
| PEN-23 | Resolved | Built | Pack enablement (Run 9, Module K) |
| PEN-24 | Resolved | Built | Pack enablement (Run 9, Module K) |
| PEN-25 | Resolved | Built | Pack enablement (Run 9, Module K) |
| PEN-26 | Resolved | Built | Pack enablement (Run 9, Module K) |
| PEN-27 | Resolved | Built | Pack enablement (Run 9, Module K) |
| PEN-28 | Resolved | Built | Pack enablement (Run 9, Module K) |
| PEN-29 | Resolved | Built | Pack enablement (Run 9, Module K) |
| PEN-30 | Resolved | Built | Pack enablement (Run 9, Module K) |
| PEN-32 | Resolved | Built | Pack enablement (Run 9, Module K) |
| PEN-33 | Resolved | Built | Pack enablement (Run 9, Module K) |
| PEN-31 | Resolved | Built | Pack enablement (Run 9, Module K) |
| PEN-34 | Resolved | Built | Pack enablement (Run 9, Module K) |
| PEN-35 | Resolved | Built | Pack enablement (Run 9, Module K) |
| PEN-36 | Resolved | Built | Pack enablement (Run 9, Module K) |
| PEN-37 | Resolved | Built | Pack enablement (Run 9, Module K) |
| PEN-38 | Resolved | Built | Pack enablement (Run 9, Module K) |
| PEN-41 | Resolved | Built | Pack enablement (Run 9, Module K) |
| PEN-42 | Resolved | Built | Pack enablement (Run 9, Module K) |
| PEN-43 | Resolved | Built | Pack enablement (Run 9, Module K) |
| PEN-44 | Resolved | Built | Pack enablement (Run 9, Module K) |
| PEN-45 | Resolved | Built | Pack enablement (Run 9, Module K) |
| PEN-46 | Resolved | Built | Pack enablement (Run 9, Module K) |
| PEN-47 | Resolved | Built | Pack enablement (Run 9, Module K) |
| PEN-48 | Resolved | Built | Pack enablement (Run 9, Module K) |
| PEN-49 | Resolved | Built | Pack enablement (Run 9, Module K) |
| PEN-50 | Resolved | Built | Pack enablement (Run 9, Module K) |
| PEN-51 | Resolved | Built | Pack enablement (Run 9, Module K) |
| PEN-52 | Resolved | Built | Pack enablement (Run 9, Module K) |
| PEN-53 | Resolved | Partial (client half Deferred to Run 8) | Pack enablement (Run 9, Module K) |
| PEN-39 | Resolved | Built | Pack enablement (Run 9, Module K) |
| PEN-40 | Resolved | Built | Pack enablement (Run 9, Module K) |
| PEN-13 | Resolved | Built (Run 9 R2 amendment; purge Deferred) | Pack enablement (Run 9, Module K) |
| PEN-16 | Resolved | Built (Run 9 R2 amendment) | Pack enablement (Run 9, Module K) |
| PEN-31 | Closed | Built | Platform and API |
| PLN-01 | Closed | Built | Scheduling and PMs |
| PLN-02 | Closed | Built | Scheduling and PMs |
| PLN-03 | Closed | Built | Scheduling and PMs |
| PLN-04 | Closed | Built | Scheduling and PMs |
| PLN-05 | Closed | Built | Scheduling and PMs |
| PLN-06 | Closed | Built | Scheduling and PMs |
| PLN-07 | Closed | Built | Scheduling and PMs |
| PLN-08 | Closed | Built | Scheduling and PMs |
| PLN-09 | Closed | Built | Scheduling and PMs |
| PLN-10 | Closed | Built | Scheduling and PMs |
| PLN-11 | Closed | Built | Scheduling and PMs |
| PLN-14 | Closed | Built | Scheduling and PMs |
| PLN-15 | Closed | Built | Scheduling and PMs |
| PLT-01 | Closed | Partial (see Deferred) | Platform and API |
| PLT-02 | Closed | Partial (see Deferred) | Platform and API |
| PLT-03 | Closed | Partial (see Deferred) | Platform and API |
| PLT-04 | Closed | Partial (see Deferred) | Platform and API |
| PLT-05 | Closed | Built | Platform and API |
| PLT-06 | Closed | Built | Platform and API |
| PLT-07 | Closed | Built | Platform and API |
| PLT-09 | Closed | Built | Platform and API |
| PLT-10 | Closed | Partial (see Deferred) | Platform and API |
| PLT-11 | Closed | Built | Platform and API |
| PLT-12 | Closed | Built | Platform and API |
| PLT-13 | Closed | Built | Platform and API |
| PLT-14 | Closed | Built | Platform and API |
| PLT-15 | Closed | Partial (see Deferred) | Platform and API |
| PLT-16 | Closed | Partial (see Deferred) | Platform and API |
| PLT-17 | Closed | Built | Platform and API |
| PLT-18 | Closed | Built | Platform and API |
| PLT-19 | Closed | Built | Platform and API |
| PLT-20 | Closed | Built | Platform and API |
| PLT-21 | Closed | Partial (see Deferred) | Platform and API |
| PLT-22 | Closed | Built | Platform and API |
| PLT-23 | Closed | Built | Platform and API |
| PLT-24 | Closed | Built | Platform and API |
| PLT-25 | Closed | Partial (see Deferred) | Platform and API |
| PLT-26 | Closed | Built | Platform and API |
| PLT-27 | Closed | Partial (see Deferred) | Platform and API |
| PLT-28 | Closed | Built | Platform and API |
| PLT-29 | Closed | Built | Platform and API |
| PLT-30 | Closed | Partial (see Deferred) | Platform and API |
| PLT-31 | Closed | Built | Onboarding |
| PLT-32 | Closed | Partial (see Deferred) | Platform and API |
| PLT-34 | Closed | Built | Platform and API |
| PLT-36 | Closed | Built | Platform and API |
| PLT-37 | Closed | Built | Platform and API |
| PLT-38 | Closed | Built | Platform and API |
| PLT-39 | Closed | Built | Platform and API |
| PLT-40 | Closed | Built | Platform and API |
| PLT-41 | Closed | Built | Platform and API |
| PLT-42 | Closed | Built | Platform and API |
| PLT-43 | Closed | Built | Platform and API |
| PLT-44 | Closed | Built | Platform and API |
| PLT-45 | Closed | Built | Platform and API |
| PLT-46 | Closed | Partial (see Deferred) | Platform and API |
| PLT-47 | Closed | Built | Platform and API |
| PLT-49 | Closed | Built | Platform and API |
| PLT-51 | Closed | Partial (see Deferred) | Platform and API |
| PLT-53 | Closed | Built | Platform and API |
| PLT-54 | Closed | Built | Onboarding |
| PLT-55 | Closed | Built | Platform and API |
| PLT-57 | Closed | Built | Platform and API |
| PLT-58 | Closed | Built | Platform and API |
| PLT-59 | Closed | Built | Platform and API |
| PLT-60 | Closed | Built | Platform and API |
| PLT-61 | Closed | Built | Platform and API |
| PMS-01 | Closed | Built | Scheduling and PMs |
| PMS-02 | Closed | Built | Scheduling and PMs |
| PMS-03 | Closed | Built | Scheduling and PMs |
| PMS-04 | Closed | Built | Scheduling and PMs |
| PMS-05 | Closed | Built | Scheduling and PMs |
| PMS-07 | Closed | Built | Scheduling and PMs |
| PMS-08 | Closed | Built | Scheduling and PMs |
| PMS-09 | Closed | Built | Scheduling and PMs |
| PMS-10 | Closed | Built | Scheduling and PMs |
| PMS-11 | Closed | Built | Scheduling and PMs |
| PMS-12 | Closed | Built | Scheduling and PMs |
| PMS-13 | Closed | Built | Scheduling and PMs |
| PMS-14 | Closed | Built | Scheduling and PMs |
| PMS-15 | Closed | Built | Scheduling and PMs |
| PMS-16 | Closed | Built | Scheduling and PMs |
| PMS-17 | Closed | Built | Scheduling and PMs |
| PMS-18 | Closed | Built | Scheduling and PMs |
| PMS-20 | Closed | Built | Scheduling and PMs |
| PMS-21 | Closed | Built | Scheduling and PMs |
| PMS-22 | Closed | Built | Scheduling and PMs |
| PMS-23 | Closed | Built | Scheduling and PMs |
| PMS-24 | Closed | Built | Scheduling and PMs |
| RPT-01 | Closed | Built | Reporting |
| RPT-02 | Closed | Built | Reporting |
| RPT-03 | Closed | Partial (see Deferred) | Reporting |
| RPT-04 | Closed | Partial (see Deferred) | Reporting |
| RPT-05 | Closed | Built | Reporting |
| RPT-06 | Closed | Built | Reporting |
| RPT-07 | Closed | Built | Reporting |
| RPT-08 | Closed | Built | Reporting |
| RPT-09 | Closed | Built | Reporting |
| RPT-10 | Closed | Built | Reporting |
| RPT-11 | Closed | Built | Reporting |
| RPT-12 | Closed | Built | Reporting |
| RPT-13 | Closed | Built | Reporting |
| RPT-14 | Closed | Partial (see Deferred) | Reporting |
| RPT-15 | Closed | Partial (see Deferred) | Reporting |
| RPT-17 | Closed | Partial (see Deferred) | Reporting |
| RPT-18 | Closed | Partial (see Deferred) | Reporting |
| RPT-19 | Closed | Built | Reporting |
| RPT-20 | Closed | Built | Reporting |
| RPT-21 | Closed | Partial (see Deferred) | Reporting |
| RPT-22 | Closed | Built | Reporting |
| RPT-23 | Closed | Partial (see Deferred) | Reporting |
| RPT-24 | Closed | Partial (see Deferred) | Reporting |
| RPT-27 | Closed | Built | Reporting |
| WOM-01 | Closed | Partial (see Deferred) | Work orders |
| WOM-02 | Closed | Built | Work orders |
| WOM-03 | Closed | Built | Work orders |
| WOM-04 | Closed | Built | Work orders |
| WOM-05 | Closed | Built | Work orders |
| WOM-06 | Closed | Built | Work orders |
| WOM-07 | Closed | Built | Work orders |
| WOM-08 | Closed | Built | Work orders |
| WOM-09 | Closed | Built | Work orders |
| WOM-11 | Closed | Built | Work orders |
| WOM-12 | Closed | Built | Work orders |
| WOM-13 | Closed | Built | Work orders |
| WOM-14 | Closed | Built | Work orders |
| WOM-16 | Closed | Built | Work orders |
| WOM-17 | Closed | Built | Work orders |
| WOM-18 | Closed | Built | Work orders |
| WOM-19 | Closed | Built | Work orders |
| WOM-20 | Closed | Built | Work orders |
| WOM-21 | Closed | Built | Work orders |
| WOM-22 | Closed | Built | Work orders |
| WOM-23 | Closed | Built | Work orders |
| WOM-25 | Closed | Built | Work orders |
| WOM-26 | Closed | Built | Work orders |
| WOM-27 | Closed | Built | Work orders |
| WOM-28 | Closed | Built | Work orders |
| WOM-29 | Closed | Built | Work orders |
| WOM-30 | Closed | Built | Work orders |
| WOM-31 | Closed | Built | Work orders |
| WOM-32 | Closed | Built | Work orders |
| WOM-33 | Closed | Partial (see Deferred) | Work orders |
| WOM-34 | Closed | Built | Work orders |
| WOM-37 | Closed | Built | Work orders |
| WOM-38 | Closed | Partial (see Deferred) | Work orders |
| WOM-39 | Closed | Partial (see Deferred) | Work orders |
| WOM-40 | Closed | Built | Work orders |
| WOM-41 | Closed | Built | Work orders |
| WOM-42 | Closed | Built | Work orders |
| WOM-44 | Closed | Partial (see Deferred) | Work orders |
| WOM-45 | Closed | Built | Work orders |
| WOM-47 | Closed | Built | Work orders |
| WOM-48 | Closed | Built | Work orders |
| WOM-49 | Closed | Built | Work orders |
| WOM-50 | Closed | Built | Work orders |
| WOM-51 | Closed | Built | Work orders |
| WOM-52 | Closed | Built | Work orders |
| WOM-57 | Closed | Built | Work orders |
| WOM-58 | Closed | Built | Work orders |
| WOM-59 | Closed | Built | Work orders |
| WOM-60 | Closed | Built | Work orders |
| WOM-61 | Closed | Built | Work orders |
| WOM-62 | Closed | Partial (see Deferred) | Work orders |
| WOM-63 | Closed | Built | Work orders |
| WOM-64 | Closed | Built | Work orders |
| WRQ-01 | Closed | Built | Requests |
| WRQ-02 | Closed | Built | Requests |
| WRQ-03 | Closed | Built | Requests |
| WRQ-04 | Closed | Built | Requests |
| WRQ-06 | Closed | Built | Requests |
| WRQ-07 | Closed | Built | Requests |
| WRQ-08 | Closed | Built | Requests |
| WRQ-09 | Closed | Built | Requests |
| WRQ-10 | Closed | Built | Requests |
| WRQ-11 | Closed | Built | Requests |
| WRQ-12 | Closed | Built | Requests |
| WRQ-13 | Closed | Built | Requests |
| WRQ-15 | Closed | Built | Requests |
| MOB-01 | Resolved | Built (Run 8; proven live, device checks owed) | Mobile technician app |
| MOB-04 | Resolved | Built (Run 8; proven live, device checks owed) | Mobile technician app |
| MOB-05 | Resolved | Built (Run 8; proven live, device checks owed) | Mobile technician app |
| MOB-06 | Resolved | Built (Run 8; proven live, device checks owed) | Mobile technician app |
| MOB-07 | Resolved | Built (Run 8; proven live, device checks owed) | Mobile technician app |
| MOB-08-R8 | Resolved | Built (Run 8; proven live, device checks owed) | Mobile technician app |
| MOB-09-R8 | Resolved | Built (Run 8; proven live, device checks owed) | Mobile technician app |
| MOB-10 | Resolved | Built (Run 8; proven live, device checks owed) | Mobile technician app |
| MOB-11 | Resolved | Built (Run 8; proven live, device checks owed) | Mobile technician app |
| MOB-12 | Resolved | Built (Run 8; proven live, device checks owed) | Mobile technician app |
| MOB-14 | Resolved | Built (Run 8; proven live, device checks owed) | Mobile technician app |
| MOB-15 | Resolved | Built (Run 8; proven live, device checks owed) | Mobile technician app |
| MOB-17 | Resolved | Built (Run 8; proven live, device checks owed) | Mobile technician app |
| MOB-18 | Resolved | Built (Run 8; proven live, device checks owed) | Mobile technician app |
| MOB-19 | Resolved | Built (Run 8; proven live, device checks owed) | Mobile technician app |
| MOB-20 | Resolved | Built (Run 8; proven live, device checks owed) | Mobile technician app |
| MOB-21 | Resolved | Built (Run 8; proven live, device checks owed) | Mobile technician app |
| MOB-22 | Resolved | Built (Run 8; proven live, device checks owed) | Mobile technician app |
| MOB-23 | Resolved | Built (Run 8; proven live, device checks owed) | Mobile technician app |
| MOB-24-R8 | Resolved | Built (Run 8; proven live, device checks owed) | Mobile technician app |
| MOB-25-R8 | Resolved | Built (Run 8; proven live, device checks owed) | Mobile technician app |
| MOB-27 | Resolved | Built (Run 8; proven live, device checks owed) | Mobile technician app |
| MOB-28 | Resolved | Built (Run 8; proven live, device checks owed) | Mobile technician app |
| MOB-29 | Resolved | Built (Run 8; proven live, device checks owed) | Mobile technician app |
| MR8-01 | Resolved | Built (Run 8; proven live, device checks owed) | Mobile technician app |
| MR8-02 | Resolved | Built (Run 8; proven live, device checks owed) | Mobile technician app |
| MR8-03 | Resolved | Built (Run 8; proven live, device checks owed) | Mobile technician app |
| MR8-04 | Resolved | Built (Run 8; proven live, device checks owed) | Mobile technician app |
| MR8-05 | Resolved | Built (Run 8; proven live, device checks owed) | Mobile technician app |
| MR8-06 | Resolved | Built (Run 8; proven live, device checks owed) | Mobile technician app |
| MR8-07 | Resolved | Built (Run 8; proven live, device checks owed) | Mobile technician app |
| MR8-08 | Resolved | Built (Run 8; proven live, device checks owed) | Mobile technician app |
| MR8-09 | Resolved | Built (Run 8; proven live, device checks owed) | Mobile technician app |
| MR8-10 | Resolved | Built (Run 8; proven live, device checks owed) | Mobile technician app |
| MR8-11 | Resolved | Built (Run 8; proven live, device checks owed) | Mobile technician app |
| MR8-12 | Resolved | Built (Run 8; proven live, device checks owed) | Mobile technician app |
| MR8-13 | Resolved | Built (Run 8; proven live, device checks owed) | Mobile technician app |
| MR8-14 | Resolved | Built (Run 8; proven live, device checks owed) | Mobile technician app |
| MR8-15 | Resolved | Built (Run 8; proven live, device checks owed) | Mobile technician app |
| MR8-16 | Resolved | Built (Run 8; proven live, device checks owed) | Mobile technician app |
| MR8-17 | Resolved | Built (Run 8; proven live, device checks owed) | Mobile technician app |
| MR8-18 | Resolved | Built (Run 8; proven live, device checks owed) | Mobile technician app |
| MR8-19 | Resolved | Built (Run 8; proven live, device checks owed) | Mobile technician app |
| MR8-20 | Resolved | Built (Run 8; proven live, device checks owed) | Mobile technician app |
| MR8-21 | Resolved | Built (Run 8; proven live, device checks owed) | Mobile technician app |
| MR8-22 | Resolved | Built (Run 8; proven live, device checks owed) | Mobile technician app |
| MR8-23 | Resolved | Built (Run 8; proven live, device checks owed) | Mobile technician app |
| MR8-24 | Resolved | Built (Run 8; proven live, device checks owed) | Mobile technician app |
| MR8-25 | Resolved | Built (Run 8; proven live, device checks owed) | Mobile technician app |
| MR8-26 | Resolved | Built (Run 8; security review covers the final head) | Mobile technician app |
| MR8-27 | Resolved | Built (Run 8; proven live, device checks owed) | Mobile technician app |
| MR8-28 | Resolved | Built (Run 8; proven live, device checks owed) | Mobile technician app |
| MR8-29 | Resolved | Built (Run 8; merged-tree regression green) | Mobile technician app |
| PLT-19-R8 | Resolved | Built (Run 8; proven live, device checks owed) | Mobile technician app |
| PLT-27-R8 | Resolved | Built (Run 8; proven live, device checks owed) | Mobile technician app |
| PLT-53-R8 | Resolved | Built (Run 8; proven live, device checks owed) | Mobile technician app |
| PLT-62 | Resolved | Built (Run 8; proven live, device checks owed) | Mobile technician app |
| WOM-33-R8 | Resolved | Built (Run 8; proven live, device checks owed) | Mobile technician app |
| WOM-36 | Resolved | Built (Run 8; proven live, device checks owed) | Mobile technician app |
| WOM-51-R8 | Resolved | Built (Run 8; proven live, device checks owed) | Mobile technician app |
| SAF-01 | Resolved | Built (Run 12 R2; on the Run 12 branch, not yet merged) | Safety pack (Run 12, Pack A) |
| SAF-12 | Resolved | Built (Run 12 R1; on the Run 12 branch, not yet merged) | Safety pack (Run 12, Pack A) |
| SAF-13 | Resolved | Built (Run 12 R1; on the Run 12 branch, not yet merged) | Safety pack (Run 12, Pack A) |
| SAF-14 | Resolved | Built (Run 12 R1; on the Run 12 branch, not yet merged) | Safety pack (Run 12, Pack A) |
| SAF-15 | Resolved | Built (Run 12 R1; on the Run 12 branch, not yet merged) | Safety pack (Run 12, Pack A) |
| SAF-16 | Resolved | Built (Run 12 R1; on the Run 12 branch, not yet merged) | Safety pack (Run 12, Pack A) |
| SAF-17 | Resolved | Built (Run 12 R1; on the Run 12 branch, not yet merged) | Safety pack (Run 12, Pack A) |
| SAF-18 | Resolved | Built (Run 12 R1; on the Run 12 branch, not yet merged) | Safety pack (Run 12, Pack A) |
| SAF-19 | Resolved | Built (Run 12 R1; on the Run 12 branch, not yet merged) | Safety pack (Run 12, Pack A) |
| SAF-20 | Resolved | Built (Run 12 R1; on the Run 12 branch, not yet merged) | Safety pack (Run 12, Pack A) |
| SAF-21 | Resolved | Built (Run 12 R1; on the Run 12 branch, not yet merged) | Safety pack (Run 12, Pack A) |
| SAF-22 | Resolved | Built (Run 12 R1; on the Run 12 branch, not yet merged) | Safety pack (Run 12, Pack A) |
| SAF-23 | Resolved | Built (Run 12 R1; on the Run 12 branch, not yet merged) | Safety pack (Run 12, Pack A) |
| SAF-24 | Resolved | Built (Run 12 R1; on the Run 12 branch, not yet merged) | Safety pack (Run 12, Pack A) |
| SAF-34 | Resolved | Built (Run 12 R1; on the Run 12 branch, not yet merged) | Safety pack (Run 12, Pack A) |
| SAF-35 | Resolved | Built (Run 12 R1; on the Run 12 branch, not yet merged) | Safety pack (Run 12, Pack A) |
| SAF-47 | Resolved | Built (Run 12 R2; on the Run 12 branch, not yet merged) | Safety pack (Run 12, Pack A) |
| SAF-48 | Resolved | Built (Run 12 R2; on the Run 12 branch, not yet merged) | Safety pack (Run 12, Pack A) |
| SAF-49 | Resolved | Built (Run 12 R2; on the Run 12 branch, not yet merged) | Safety pack (Run 12, Pack A) |
| SAF-50 | Resolved | Built (Run 12 R2; on the Run 12 branch, not yet merged) | Safety pack (Run 12, Pack A) |
| SAF-51 | Resolved | Built (Run 12 R2; on the Run 12 branch, not yet merged) | Safety pack (Run 12, Pack A) |
| SAF-52 | Resolved | Built (Run 12 R2; on the Run 12 branch, not yet merged) | Safety pack (Run 12, Pack A) |
| SAF-53 | Resolved | Built (Run 12 R2; on the Run 12 branch, not yet merged) | Safety pack (Run 12, Pack A) |
| SAF-25 | Resolved | Built (Run 12 R3; on the Run 12 branch, not yet merged) | Safety pack (Run 12, Pack A) |
| SAF-26 | Resolved | Built (Run 12 R3; on the Run 12 branch, not yet merged) | Safety pack (Run 12, Pack A) |
| SAF-27 | Resolved | Built (Run 12 R3; on the Run 12 branch, not yet merged) | Safety pack (Run 12, Pack A) |
| SAF-28 | Resolved | Built (Run 12 R3; on the Run 12 branch, not yet merged) | Safety pack (Run 12, Pack A) |
| SAF-29 | Resolved | Built (Run 12 R3; on the Run 12 branch, not yet merged) | Safety pack (Run 12, Pack A) |
| SAF-30 | Resolved | Built (Run 12 R3; on the Run 12 branch, not yet merged) | Safety pack (Run 12, Pack A) |
| SAF-31 | Resolved | Built (Run 12 R3; on the Run 12 branch, not yet merged) | Safety pack (Run 12, Pack A) |
| SAF-32 | Resolved | Built (Run 12 R3; on the Run 12 branch, not yet merged) | Safety pack (Run 12, Pack A) |
| SAF-33 | Resolved | Built (Run 12 R3; on the Run 12 branch, not yet merged) | Safety pack (Run 12, Pack A) |
| SAF-36 | Resolved | Built (Run 12 R4; on the Run 12 branch, not yet merged) | Safety pack (Run 12, Pack A) |
| SAF-09 | Resolved | Built (Run 12 R4; on the Run 12 branch, not yet merged) | Safety pack (Run 12, Pack A) |
| SAF-57 | Resolved | Built (Run 12 R4; on the Run 12 branch, not yet merged) | Safety pack (Run 12, Pack A) |
| SAF-58 | Resolved | Built (Run 12 R4; on the Run 12 branch, not yet merged) | Safety pack (Run 12, Pack A) |
| SAF-59 | Resolved | Built (Run 12 R4; on the Run 12 branch, not yet merged) | Safety pack (Run 12, Pack A) |
| SAF-60 | Resolved | Built (Run 12 R4; on the Run 12 branch, not yet merged) | Safety pack (Run 12, Pack A) |
| SAF-61 | Resolved | Built (Run 12 R4; on the Run 12 branch, not yet merged) | Safety pack (Run 12, Pack A) |
| SAF-05 | Resolved | Built (Run 12 R4; on the Run 12 branch, not yet merged) | Safety pack (Run 12, Pack A) |
| SAF-37 | Resolved | Built (Run 12 R5; on the Run 12 branch, not yet merged) | Safety pack (Run 12, Pack A) |
| SAF-38 | Resolved | Built (Run 12 R5; on the Run 12 branch, not yet merged) | Safety pack (Run 12, Pack A) |
| SAF-39 | Resolved | Built (Run 12 R5; on the Run 12 branch, not yet merged) | Safety pack (Run 12, Pack A) |
| SAF-40 | Resolved | Built (Run 12 R5; on the Run 12 branch, not yet merged) | Safety pack (Run 12, Pack A) |
| SAF-41 | Resolved | Built (Run 12 R5; on the Run 12 branch, not yet merged) | Safety pack (Run 12, Pack A) |
| SAF-42 | Resolved | Built (Run 12 R5; on the Run 12 branch, not yet merged) | Safety pack (Run 12, Pack A) |
| SAF-43 | Resolved | Built (Run 12 R5; on the Run 12 branch, not yet merged) | Safety pack (Run 12, Pack A) |
| SAF-44 | Resolved | Built (Run 12 R5; on the Run 12 branch, not yet merged) | Safety pack (Run 12, Pack A) |
| SAF-07 | Resolved | Built (Run 12 R6; on the Run 12 branch, not yet merged) | Safety pack (Run 12, Pack A) |
| SAF-62 | Resolved | Built (Run 12 R6; on the Run 12 branch, not yet merged) | Safety pack (Run 12, Pack A) |
| SAF-64 | Resolved | Built (Run 12 R6; on the Run 12 branch, not yet merged) | Safety pack (Run 12, Pack A) |
| SAF-11 | Resolved | Built (Run 12 R6; on the Run 12 branch, not yet merged) | Safety pack (Run 12, Pack A) |
| SAF-65 | Resolved | Built (Run 12 R6; on the Run 12 branch, not yet merged) | Safety pack (Run 12, Pack A) |
| SAF-66 | Resolved | Built (Run 12 R6; on the Run 12 branch, not yet merged) | Safety pack (Run 12, Pack A) |
| SAF-67 | Resolved | Built (Run 12 R6; on the Run 12 branch, not yet merged) | Safety pack (Run 12, Pack A) |
| SAF-68 | Resolved | Built (Run 12 R6; on the Run 12 branch, not yet merged) | Safety pack (Run 12, Pack A) |
| SAF-69 | Resolved | Built (Run 12 R6; on the Run 12 branch, not yet merged) | Safety pack (Run 12, Pack A) |
| SAF-70 | Resolved | Built (Run 12 R6; on the Run 12 branch, not yet merged) | Safety pack (Run 12, Pack A) |
| SAF-71 | Resolved | Built (Run 12 R6; on the Run 12 branch, not yet merged) | Safety pack (Run 12, Pack A) |
| FLT-08 | Resolved | Built (Run 13; on the Run 13 branch, not yet merged) | Fleet pack (Run 13, Pack B) |
| FLT-09 | Resolved | Built (Run 13; on the Run 13 branch, not yet merged) | Fleet pack (Run 13, Pack B) |
| FLT-10 | Resolved | Built (Run 13; on the Run 13 branch, not yet merged) | Fleet pack (Run 13, Pack B) |
| FLT-12 | Resolved | Built (Run 13; on the Run 13 branch, not yet merged) | Fleet pack (Run 13, Pack B) |
| FLT-13 | Resolved | Built (Run 13; on the Run 13 branch, not yet merged) | Fleet pack (Run 13, Pack B) |
| FLT-14 | Resolved | Built (Run 13; on the Run 13 branch, not yet merged) | Fleet pack (Run 13, Pack B) |
| FLT-15 | Resolved | Built (Run 13; on the Run 13 branch, not yet merged) | Fleet pack (Run 13, Pack B) |
| FLT-16 | Resolved | Built (Run 13; on the Run 13 branch, not yet merged) | Fleet pack (Run 13, Pack B) |
| FLT-17 | Resolved | Built (Run 13; on the Run 13 branch, not yet merged) | Fleet pack (Run 13, Pack B) |
| FLT-18 | Resolved | Built (Run 13; on the Run 13 branch, not yet merged) | Fleet pack (Run 13, Pack B) |
| FLT-19 | Resolved | Built (Run 13; on the Run 13 branch, not yet merged) | Fleet pack (Run 13, Pack B) |
| FLT-20 | Resolved | Built (Run 13; on the Run 13 branch, not yet merged) | Fleet pack (Run 13, Pack B) |
| FLT-21 | Resolved | Built (Run 13; on the Run 13 branch, not yet merged) | Fleet pack (Run 13, Pack B) |
| FLT-22 | Resolved | Built (Run 13; on the Run 13 branch, not yet merged) | Fleet pack (Run 13, Pack B) |
| FLT-23 | Resolved | Built (Run 13; on the Run 13 branch, not yet merged) | Fleet pack (Run 13, Pack B) |
| FLT-24 | Resolved | Built (Run 13; on the Run 13 branch, not yet merged) | Fleet pack (Run 13, Pack B) |
| FLT-25 | Resolved | Built (Run 13; on the Run 13 branch, not yet merged) | Fleet pack (Run 13, Pack B) |
| FLT-26 | Resolved | Built (Run 13; on the Run 13 branch, not yet merged) | Fleet pack (Run 13, Pack B) |
| FLT-27 | Resolved | Built (Run 13; on the Run 13 branch, not yet merged) | Fleet pack (Run 13, Pack B) |
| FLT-28 | Resolved | Built (Run 13; on the Run 13 branch, not yet merged) | Fleet pack (Run 13, Pack B) |
| FLT-29 | Resolved | Built (Run 13; on the Run 13 branch, not yet merged) | Fleet pack (Run 13, Pack B) |
| FLT-30 | Resolved | Built (Run 13; on the Run 13 branch, not yet merged) | Fleet pack (Run 13, Pack B) |
| FLT-31 | Resolved | Built (Run 13; on the Run 13 branch, not yet merged) | Fleet pack (Run 13, Pack B) |
| FLT-33 | Resolved | Built (Run 13; on the Run 13 branch, not yet merged) | Fleet pack (Run 13, Pack B) |
| FLT-34 | Resolved | Built (Run 13; on the Run 13 branch, not yet merged) | Fleet pack (Run 13, Pack B) |
| FLT-35 | Resolved | Built (Run 13; on the Run 13 branch, not yet merged) | Fleet pack (Run 13, Pack B) |
| FLT-36 | Resolved | Built (Run 13; on the Run 13 branch, not yet merged) | Fleet pack (Run 13, Pack B) |
| FLT-37 | Resolved | Built (Run 13; on the Run 13 branch, not yet merged) | Fleet pack (Run 13, Pack B) |
| FLT-38 | Resolved | Built (Run 13; on the Run 13 branch, not yet merged) | Fleet pack (Run 13, Pack B) |
| FLT-39 | Resolved | Built (Run 13; on the Run 13 branch, not yet merged) | Fleet pack (Run 13, Pack B) |
| FLT-40 | Resolved | Built (Run 13; on the Run 13 branch, not yet merged) | Fleet pack (Run 13, Pack B) |
| FLT-41 | Resolved | Built (Run 13; on the Run 13 branch, not yet merged) | Fleet pack (Run 13, Pack B) |
| FLT-42 | Resolved | Built (Run 13; on the Run 13 branch, not yet merged) | Fleet pack (Run 13, Pack B) |
| FLT-44 | Resolved | Built (Run 13; on the Run 13 branch, not yet merged) | Fleet pack (Run 13, Pack B) |
| FLT-45 | Resolved | Built (Run 13; on the Run 13 branch, not yet merged) | Fleet pack (Run 13, Pack B) |
| FLT-46 | Resolved | Built (Run 13; on the Run 13 branch, not yet merged) | Fleet pack (Run 13, Pack B) |
| FLT-47 | Resolved | Built (Run 13; on the Run 13 branch, not yet merged) | Fleet pack (Run 13, Pack B) |
| FLT-48 | Resolved | Built (Run 13; on the Run 13 branch, not yet merged) | Fleet pack (Run 13, Pack B) |
| FLT-49 | Resolved | Built (Run 13; on the Run 13 branch, not yet merged) | Fleet pack (Run 13, Pack B) |
| FLT-50 | Resolved | Built (Run 13; on the Run 13 branch, not yet merged) | Fleet pack (Run 13, Pack B) |
| FLT-51 | Resolved | Built (Run 13; on the Run 13 branch, not yet merged) | Fleet pack (Run 13, Pack B) |
| FLT-52 | Resolved | Built (Run 13; on the Run 13 branch, not yet merged) | Fleet pack (Run 13, Pack B) |
| FLT-54 | Resolved | Built (Run 13; on the Run 13 branch, not yet merged) | Fleet pack (Run 13, Pack B) |
| FLT-55 | Resolved | Built (Run 13; on the Run 13 branch, not yet merged) | Fleet pack (Run 13, Pack B) |
| FLT-56 | Resolved | Built (Run 13; on the Run 13 branch, not yet merged) | Fleet pack (Run 13, Pack B) |
| FLT-57 | Resolved | Built (Run 13; on the Run 13 branch, not yet merged) | Fleet pack (Run 13, Pack B) |
| FLT-58 | Resolved | Built (Run 13; on the Run 13 branch, not yet merged) | Fleet pack (Run 13, Pack B) |
| FLT-59 | Resolved | Built (Run 13; on the Run 13 branch, not yet merged) | Fleet pack (Run 13, Pack B) |
| FLT-60 | Resolved | Built (Run 13; on the Run 13 branch, not yet merged) | Fleet pack (Run 13, Pack B) |
| FLT-62 | Resolved | Built (Run 13; on the Run 13 branch, not yet merged) | Fleet pack (Run 13, Pack B) |
| FX13-1 | Resolved | Built (Run 13; on the Run 13 branch, not yet merged) | Carried fix (Run 13) |
| FX13-2 | Resolved | Built (Run 13; on the Run 13 branch, not yet merged) | Carried fix (Run 13) |
| FX13-3 | Resolved | Built (Run 13; on the Run 13 branch, not yet merged) | Carried fix (Run 13) |
| FX13-4 | Resolved | Built (Run 13; on the Run 13 branch, not yet merged) | Carried fix (Run 13) |
| FX13-5 | Resolved | Built (Run 13; on the Run 13 branch, not yet merged) | Carried fix (Run 13) |
| REF-01 | Resolved | Built (Run 14; on the Run 14 branch, not yet merged) | HVAC and refrigerant pack (Run 14, Pack C) |
| REF-02 | Resolved | Built (Run 14; on the Run 14 branch, not yet merged) | HVAC and refrigerant pack (Run 14, Pack C) |
| REF-03 | Resolved | Built (Run 14; on the Run 14 branch, not yet merged) | HVAC and refrigerant pack (Run 14, Pack C) |
| REF-04 | Resolved | Built (Run 14; on the Run 14 branch, not yet merged) | HVAC and refrigerant pack (Run 14, Pack C) |
| REF-05 | Resolved | Built (Run 14; on the Run 14 branch, not yet merged) | HVAC and refrigerant pack (Run 14, Pack C) |
| REF-06 | Resolved | Built (Run 14; on the Run 14 branch, not yet merged) | HVAC and refrigerant pack (Run 14, Pack C) |
| REF-07 | Resolved | Built (Run 14; on the Run 14 branch, not yet merged) | HVAC and refrigerant pack (Run 14, Pack C) |
| REF-08 | Resolved | Built (Run 14; on the Run 14 branch, not yet merged) | HVAC and refrigerant pack (Run 14, Pack C) |
| REF-09 | Resolved | Built (Run 14; on the Run 14 branch, not yet merged) | HVAC and refrigerant pack (Run 14, Pack C) |
| REF-10 | Resolved | Built (Run 14; on the Run 14 branch, not yet merged) | HVAC and refrigerant pack (Run 14, Pack C) |
| REF-11 | Resolved | Built (Run 14; on the Run 14 branch, not yet merged) | HVAC and refrigerant pack (Run 14, Pack C) |
| REF-12 | Resolved | Built (Run 14; on the Run 14 branch, not yet merged) | HVAC and refrigerant pack (Run 14, Pack C) |
| REF-13 | Resolved | Built (Run 14; on the Run 14 branch, not yet merged) | HVAC and refrigerant pack (Run 14, Pack C) |
| REF-14 | Resolved | Built (Run 14; on the Run 14 branch, not yet merged) | HVAC and refrigerant pack (Run 14, Pack C) |
| REF-15 | Resolved | Built (Run 14; on the Run 14 branch, not yet merged) | HVAC and refrigerant pack (Run 14, Pack C) |
| REF-16 | Resolved | Built (Run 14; on the Run 14 branch, not yet merged) | HVAC and refrigerant pack (Run 14, Pack C) |
| REF-18 | Resolved | Built (Run 14; on the Run 14 branch, not yet merged) | HVAC and refrigerant pack (Run 14, Pack C) |
| REF-19 | Resolved | Built (Run 14; on the Run 14 branch, not yet merged) | HVAC and refrigerant pack (Run 14, Pack C) |
| REF-20 | Resolved | Built (Run 14; on the Run 14 branch, not yet merged) | HVAC and refrigerant pack (Run 14, Pack C) |
| REF-21 | Resolved | Built (Run 14; on the Run 14 branch, not yet merged) | HVAC and refrigerant pack (Run 14, Pack C) |
| REF-23 | Resolved | Built (Run 14; on the Run 14 branch, not yet merged) | HVAC and refrigerant pack (Run 14, Pack C) |
| REF-24 | Resolved | Built (Run 14; on the Run 14 branch, not yet merged) | HVAC and refrigerant pack (Run 14, Pack C) |
| REF-25 | Resolved | Built (Run 14; on the Run 14 branch, not yet merged) | HVAC and refrigerant pack (Run 14, Pack C) |
| REF-26 | Resolved | Built (Run 14; on the Run 14 branch, not yet merged) | HVAC and refrigerant pack (Run 14, Pack C) |
| REF-29 | Resolved | Built (Run 14; on the Run 14 branch, not yet merged) | HVAC and refrigerant pack (Run 14, Pack C) |
| REF-30 | Resolved | Built (Run 14; on the Run 14 branch, not yet merged) | HVAC and refrigerant pack (Run 14, Pack C) |
| REF-31 | Resolved | Built (Run 14; on the Run 14 branch, not yet merged) | HVAC and refrigerant pack (Run 14, Pack C) |
| REF-32 | Resolved | Built (Run 14; on the Run 14 branch, not yet merged) | HVAC and refrigerant pack (Run 14, Pack C) |
| REF-33 | Resolved | Built (Run 14; on the Run 14 branch, not yet merged) | HVAC and refrigerant pack (Run 14, Pack C) |
| REF-34 | Resolved | Built (Run 14; on the Run 14 branch, not yet merged) | HVAC and refrigerant pack (Run 14, Pack C) |
| REF-35 | Resolved | Built (Run 14; on the Run 14 branch, not yet merged) | HVAC and refrigerant pack (Run 14, Pack C) |
| REF-36 | Resolved | Built (Run 14; on the Run 14 branch, not yet merged) | HVAC and refrigerant pack (Run 14, Pack C) |
| REF-37 | Resolved | Built (Run 14; on the Run 14 branch, not yet merged) | HVAC and refrigerant pack (Run 14, Pack C) |
| REF-38 | Resolved | Built (Run 14; on the Run 14 branch, not yet merged) | HVAC and refrigerant pack (Run 14, Pack C) |
| REF-39 | Resolved | Built (Run 14; on the Run 14 branch, not yet merged) | HVAC and refrigerant pack (Run 14, Pack C) |
| REF-40 | Resolved | Built (Run 14; on the Run 14 branch, not yet merged) | HVAC and refrigerant pack (Run 14, Pack C) |
| REF-41 | Resolved | Built (Run 14; on the Run 14 branch, not yet merged) | HVAC and refrigerant pack (Run 14, Pack C) |
| REF-42 | Resolved | Built (Run 14; on the Run 14 branch, not yet merged) | HVAC and refrigerant pack (Run 14, Pack C) |
| REF-43 | Resolved | Built (Run 14; on the Run 14 branch, not yet merged) | HVAC and refrigerant pack (Run 14, Pack C) |
| REF-44 | Resolved | Built (Run 14; on the Run 14 branch, not yet merged) | HVAC and refrigerant pack (Run 14, Pack C) |
| REF-45 | Resolved | Built (Run 14; on the Run 14 branch, not yet merged) | HVAC and refrigerant pack (Run 14, Pack C) |
| REF-46 | Resolved | Built (Run 14; on the Run 14 branch, not yet merged) | HVAC and refrigerant pack (Run 14, Pack C) |
| REF-47 | Resolved | Built (Run 14; on the Run 14 branch, not yet merged) | HVAC and refrigerant pack (Run 14, Pack C) |
| REF-48 | Resolved | Built (Run 14; on the Run 14 branch, not yet merged) | HVAC and refrigerant pack (Run 14, Pack C) |
| REF-49 | Resolved | Built (Run 14; on the Run 14 branch, not yet merged) | HVAC and refrigerant pack (Run 14, Pack C) |
| REF-50 | Resolved | Built (Run 14; on the Run 14 branch, not yet merged) | HVAC and refrigerant pack (Run 14, Pack C) |
| REF-51 | Resolved | Built (Run 14; on the Run 14 branch, not yet merged) | HVAC and refrigerant pack (Run 14, Pack C) |
| REF-52 | Resolved | Built (Run 14; on the Run 14 branch, not yet merged) | HVAC and refrigerant pack (Run 14, Pack C) |
| REF-53 | Resolved | Built (Run 14; on the Run 14 branch, not yet merged) | HVAC and refrigerant pack (Run 14, Pack C) |
| REF-54 | Resolved | Built (Run 14; on the Run 14 branch, not yet merged) | HVAC and refrigerant pack (Run 14, Pack C) |
| REF-55 | Resolved | Built (Run 14; on the Run 14 branch, not yet merged) | HVAC and refrigerant pack (Run 14, Pack C) |
| REF-56 | Resolved | Built (Run 14; on the Run 14 branch, not yet merged) | HVAC and refrigerant pack (Run 14, Pack C) |
| REF-57 | Resolved | Built (Run 14; on the Run 14 branch, not yet merged) | HVAC and refrigerant pack (Run 14, Pack C) |
| REF-58 | Resolved | Built (Run 14; on the Run 14 branch, not yet merged) | HVAC and refrigerant pack (Run 14, Pack C) |
| REF-59 | Resolved | Built (Run 14; on the Run 14 branch, not yet merged) | HVAC and refrigerant pack (Run 14, Pack C) |
| REF-60 | Resolved | Built (Run 14; on the Run 14 branch, not yet merged) | HVAC and refrigerant pack (Run 14, Pack C) |
| REF-61 | Resolved | Built (Run 14; on the Run 14 branch, not yet merged) | HVAC and refrigerant pack (Run 14, Pack C) |
| REF-62 | Resolved | Built (Run 14; on the Run 14 branch, not yet merged) | HVAC and refrigerant pack (Run 14, Pack C) |
| REF-63 | Resolved | Built (Run 14; on the Run 14 branch, not yet merged) | HVAC and refrigerant pack (Run 14, Pack C) |
| REF-64 | Resolved | Built (Run 14; on the Run 14 branch, not yet merged) | HVAC and refrigerant pack (Run 14, Pack C) |
| REF-65 | Resolved | Built (Run 14; on the Run 14 branch, not yet merged) | HVAC and refrigerant pack (Run 14, Pack C) |
| REF-66 | Resolved | Built (Run 14; on the Run 14 branch, not yet merged) | HVAC and refrigerant pack (Run 14, Pack C) |
| REF-67 | Resolved | Built (Run 14; on the Run 14 branch, not yet merged) | HVAC and refrigerant pack (Run 14, Pack C) |
| REF-68 | Resolved | Built (Run 14; on the Run 14 branch, not yet merged) | HVAC and refrigerant pack (Run 14, Pack C) |
| REF-69 | Resolved | Built (Run 14; on the Run 14 branch, not yet merged) | HVAC and refrigerant pack (Run 14, Pack C) |
| REF-70 | Resolved | Built (Run 14; on the Run 14 branch, not yet merged) | HVAC and refrigerant pack (Run 14, Pack C) |
| REF-71 | Resolved | Built (Run 14; on the Run 14 branch, not yet merged) | HVAC and refrigerant pack (Run 14, Pack C) |
| REF-72 | Resolved | Built (Run 14; on the Run 14 branch, not yet merged) | HVAC and refrigerant pack (Run 14, Pack C) |
| REF-73 | Resolved | Built (Run 14; on the Run 14 branch, not yet merged) | HVAC and refrigerant pack (Run 14, Pack C) |
| FX14-1 | Resolved | Built (Run 14 final round; merged in PR 20) | HVAC and refrigerant pack carried fixes (Run 14) |
| FX14-11 | Resolved | Built (Run 14 final round; merged in PR 20) | HVAC and refrigerant pack carried fixes (Run 14) |
| FX14-12 | Resolved | Built (Run 14 final round; merged in PR 20) | HVAC and refrigerant pack carried fixes (Run 14) |
| FX14-13 | Resolved | Built (Run 14 final round; merged in PR 20) | HVAC and refrigerant pack carried fixes (Run 14) |
| FX14-2 | Resolved | Built (Run 14 final round; merged in PR 20) | HVAC and refrigerant pack carried fixes (Run 14) |
| FX14-3 | Resolved | Built (Run 14 final round; merged in PR 20) | HVAC and refrigerant pack carried fixes (Run 14) |
| FX14-4 | Resolved | Built (Run 14 final round; merged in PR 20) | HVAC and refrigerant pack carried fixes (Run 14) |
| FX14-5 | Resolved | Built (Run 14 final round; merged in PR 20) | HVAC and refrigerant pack carried fixes (Run 14) |
| FX14-6 | Resolved | Built (Run 14 final round; merged in PR 20) | HVAC and refrigerant pack carried fixes (Run 14) |
| FX14-7 | Resolved | Built (Run 14 final round; merged in PR 20) | HVAC and refrigerant pack carried fixes (Run 14) |
| FX14-8 | Resolved | Built (Run 14 final round; merged in PR 20) | HVAC and refrigerant pack carried fixes (Run 14) |
| HCF-06 | Resolved | Built (Run 13b; on the Run 13b branch, not yet merged) | Healthcare facilities pack (Run 13b, Pack B2) |
| HCF-07 | Resolved | Built (Run 13b; on the Run 13b branch, not yet merged) | Healthcare facilities pack (Run 13b, Pack B2) |
| HCF-08 | Resolved | Built (Run 13b; on the Run 13b branch, not yet merged) | Healthcare facilities pack (Run 13b, Pack B2) |
| HCF-09 | Resolved | Built (Run 13b; on the Run 13b branch, not yet merged) | Healthcare facilities pack (Run 13b, Pack B2) |
| HCF-10 | Resolved | Built (Run 13b; on the Run 13b branch, not yet merged) | Healthcare facilities pack (Run 13b, Pack B2) |
| HCF-11 | Resolved | Built (Run 13b; on the Run 13b branch, not yet merged) | Healthcare facilities pack (Run 13b, Pack B2) |
| HCF-12 | Resolved | Built (Run 13b; on the Run 13b branch, not yet merged) | Healthcare facilities pack (Run 13b, Pack B2) |
| HCF-13 | Resolved | Built (Run 13b; on the Run 13b branch, not yet merged) | Healthcare facilities pack (Run 13b, Pack B2) |
| HCF-14 | Resolved | Built (Run 13b; on the Run 13b branch, not yet merged) | Healthcare facilities pack (Run 13b, Pack B2) |
| HCF-15 | Resolved | Built (Run 13b; on the Run 13b branch, not yet merged) | Healthcare facilities pack (Run 13b, Pack B2) |
| HCF-16 | Resolved | Built (Run 13b; on the Run 13b branch, not yet merged) | Healthcare facilities pack (Run 13b, Pack B2) |
| HCF-17 | Resolved | Built (Run 13b; on the Run 13b branch, not yet merged) | Healthcare facilities pack (Run 13b, Pack B2) |
| HCF-18 | Resolved | Built (Run 13b; on the Run 13b branch, not yet merged) | Healthcare facilities pack (Run 13b, Pack B2) |
| HCF-19 | Resolved | Built (Run 13b; on the Run 13b branch, not yet merged) | Healthcare facilities pack (Run 13b, Pack B2) |
| HCF-20 | Resolved | Built (Run 13b; on the Run 13b branch, not yet merged) | Healthcare facilities pack (Run 13b, Pack B2) |
| HCF-21 | Resolved | Built (Run 13b; on the Run 13b branch, not yet merged) | Healthcare facilities pack (Run 13b, Pack B2) |
| HCF-22 | Resolved | Built (Run 13b; on the Run 13b branch, not yet merged) | Healthcare facilities pack (Run 13b, Pack B2) |
| HCF-23 | Resolved | Built (Run 13b; on the Run 13b branch, not yet merged) | Healthcare facilities pack (Run 13b, Pack B2) |
| HCF-24 | Resolved | Built (Run 13b; on the Run 13b branch, not yet merged) | Healthcare facilities pack (Run 13b, Pack B2) |
| HCF-25 | Resolved | Built (Run 13b; on the Run 13b branch, not yet merged) | Healthcare facilities pack (Run 13b, Pack B2) |
| HCF-26 | Resolved | Built (Run 13b; on the Run 13b branch, not yet merged) | Healthcare facilities pack (Run 13b, Pack B2) |
| HCF-28 | Resolved | Built (Run 13b; on the Run 13b branch, not yet merged) | Healthcare facilities pack (Run 13b, Pack B2) |
| HCF-29 | Resolved | Built (Run 13b; on the Run 13b branch, not yet merged) | Healthcare facilities pack (Run 13b, Pack B2) |
| HCF-30 | Resolved | Built (Run 13b; on the Run 13b branch, not yet merged) | Healthcare facilities pack (Run 13b, Pack B2) |
| HCF-31 | Resolved | Built (Run 13b; on the Run 13b branch, not yet merged) | Healthcare facilities pack (Run 13b, Pack B2) |
| HCF-32 | Resolved | Built (Run 13b; on the Run 13b branch, not yet merged) | Healthcare facilities pack (Run 13b, Pack B2) |
| HCF-33 | Resolved | Built (Run 13b; on the Run 13b branch, not yet merged) | Healthcare facilities pack (Run 13b, Pack B2) |
| HCF-43 | Resolved | Built (Run 13b; on the Run 13b branch, not yet merged) | Healthcare facilities pack (Run 13b, Pack B2) |
| HCF-44 | Resolved | Built (Run 13b; on the Run 13b branch, not yet merged) | Healthcare facilities pack (Run 13b, Pack B2) |
| HCF-46 | Resolved | Built (Run 13b; on the Run 13b branch, not yet merged) | Healthcare facilities pack (Run 13b, Pack B2) |
| HCF-47 | Resolved | Built (Run 13b; on the Run 13b branch, not yet merged) | Healthcare facilities pack (Run 13b, Pack B2) |
| HCF-48 | Resolved | Built (Run 13b; on the Run 13b branch, not yet merged) | Healthcare facilities pack (Run 13b, Pack B2) |
| HCF-49 | Resolved | Built (Run 13b; on the Run 13b branch, not yet merged) | Healthcare facilities pack (Run 13b, Pack B2) |
| HCF-50 | Resolved | Built (Run 13b; on the Run 13b branch, not yet merged) | Healthcare facilities pack (Run 13b, Pack B2) |
| HCF-51 | Resolved | Built (Run 13b; on the Run 13b branch, not yet merged) | Healthcare facilities pack (Run 13b, Pack B2) |
| FX13b-1 | Resolved | Built (Run 13b; on the Run 13b branch, not yet merged) | Carried fixes (Run 13b) |
| FX13b-10 | Resolved | Built (Run 13b; on the Run 13b branch, not yet merged) | Carried fixes (Run 13b) |
| FX13b-11 | Resolved | Built (Run 13b; on the Run 13b branch, not yet merged) | Carried fixes (Run 13b) |
| FX13b-12 | Resolved | Built (Run 13b; on the Run 13b branch, not yet merged) | Carried fixes (Run 13b) |
| FX13b-2 | Resolved | Built (Run 13b; on the Run 13b branch, not yet merged) | Carried fixes (Run 13b) |
| FX13b-3 | Resolved | Built (Run 13b; on the Run 13b branch, not yet merged) | Carried fixes (Run 13b) |
| FX13b-4 | Resolved | Built (Run 13b; on the Run 13b branch, not yet merged) | Carried fixes (Run 13b) |
| FX13b-5 | Resolved | Built (Run 13b; on the Run 13b branch, not yet merged) | Carried fixes (Run 13b) |
| FX13b-6 | Resolved | Built (Run 13b; on the Run 13b branch, not yet merged) | Carried fixes (Run 13b) |
| FX13b-7 | Resolved | Built (Run 13b; on the Run 13b branch, not yet merged) | Carried fixes (Run 13b) |
| FX13b-8 | Resolved | Built (Run 13b; on the Run 13b branch, not yet merged) | Carried fixes (Run 13b) |
| FX13b-9 | Resolved | Built (Run 13b; on the Run 13b branch, not yet merged) | Carried fixes (Run 13b) |
| HCF-34 | Resolved | Built (Run 13b; on the Run 13b branch, not yet merged) | Healthcare facilities pack (Run 13b, Pack B2) |
| HCF-35 | Resolved | Built (Run 13b; on the Run 13b branch, not yet merged) | Healthcare facilities pack (Run 13b, Pack B2) |
| HCF-37 | Resolved | Built (Run 13b; on the Run 13b branch, not yet merged) | Healthcare facilities pack (Run 13b, Pack B2) |
| HCF-38 | Resolved | Built (Run 13b; on the Run 13b branch, not yet merged) | Healthcare facilities pack (Run 13b, Pack B2) |
| HCF-39 | Resolved | Built (Run 13b; on the Run 13b branch, not yet merged) | Healthcare facilities pack (Run 13b, Pack B2) |
| HCF-40 | Resolved | Built (Run 13b; on the Run 13b branch, not yet merged) | Healthcare facilities pack (Run 13b, Pack B2) |
| HCF-41 | Resolved | Built (Run 13b; on the Run 13b branch, not yet merged) | Healthcare facilities pack (Run 13b, Pack B2) |
| HCF-42 | Resolved | Built (Run 13b; on the Run 13b branch, not yet merged) | Healthcare facilities pack (Run 13b, Pack B2) |
| REC-01 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): Pack switch and scope notice | Regulated electronic records pack (Run 15, Pack D) |
| REC-02 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): Pack content is data, with version, citation and effective date; a signature records the content version | Regulated electronic records pack (Run 15, Pack D) |
| REC-03 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): Part 11 style record types, set by the customer | Regulated electronic records pack (Run 15, Pack D) |
| REC-04 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): Pack off and level change behaviour | Regulated electronic records pack (Run 15, Pack D) |
| REC-05 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): Manifestation content: printed name, date and time, meaning | Regulated electronic records pack (Run 15, Pack D) |
| REC-06 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): Same controls as the record | Regulated electronic records pack (Run 15, Pack D) |
| REC-07 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): Shown in every human-readable form | Regulated electronic records pack (Run 15, Pack D) |
| REC-08 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): Meaning list: slot-fixed meaning, no free text, retire not delete | Regulated electronic records pack (Run 15, Pack D) |
| REC-09 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): Signing screen: what is signed, one signature per record version | Regulated electronic records pack (Run 15, Pack D) |
| REC-10 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): Signature bound to a record version, with hash and algorithm identifier | Regulated electronic records pack (Run 15, Pack D) |
| REC-11 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): Change after signing: edit freeze (Option A), addenda, no silent change | Regulated electronic records pack (Run 15, Pack D) |
| REC-12 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): Verify action covers signatures (bulk run, nightly, restore) | Regulated electronic records pack (Run 15, Pack D) |
| REC-13 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): No transfer by ordinary means (only the signing service writes a signature) | Regulated electronic records pack (Run 15, Pack D) |
| REC-14 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): View as signed | Regulated electronic records pack (Run 15, Pack D) |
| REC-15 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): Two distinct components at a Part 11 style signing | Regulated electronic records pack (Run 15, Pack D) |
| REC-16 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): Continuous session rule for later signings | Regulated electronic records pack (Run 15, Pack D) |
| REC-17 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): Stricter option: all components at every signing | Regulated electronic records pack (Run 15, Pack D) |
| REC-18 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): Shared devices and badge sign-in at a Part 11 style signature | Regulated electronic records pack (Run 15, Pack D) |
| REC-19 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): Signatures used only by their owner (no delegate, administrator, support or break-glass signing) | Regulated electronic records pack (Run 15, Pack D) |
| REC-20 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): Credential reset for a signer needs two people; the new secret is set by the user | Regulated electronic records pack (Run 15, Pack D) |
| REC-21 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): Only people sign (every actor kind refused at the signing service) | Regulated electronic records pack (Run 15, Pack D) |
| REC-22 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): Separation of duties between signature slots | Regulated electronic records pack (Run 15, Pack D) |
| REC-24 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): Unique, never-reused user identity | Regulated electronic records pack (Run 15, Pack D) |
| REC-25 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): Identity verification recorded before a signing permission is granted | Regulated electronic records pack (Run 15, Pack D) |
| REC-26 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): Customer certification letter reference in the document register | Regulated electronic records pack (Run 15, Pack D) |
| REC-27 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): Signing permission per meaning (slot-level role templates) | Regulated electronic records pack (Run 15, Pack D) |
| REC-28 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): Authority checks on every operation, with a generated per-operation test | Regulated electronic records pack (Run 15, Pack D) |
| REC-29 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): Sequence checks on signature slots | Regulated electronic records pack (Run 15, Pack D) |
| REC-30 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): Device checks for Part 11 style signing (off by default) | Regulated electronic records pack (Run 15, Pack D) |
| REC-31 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): Periodic check, recall or revision of credentials | Regulated electronic records pack (Run 15, Pack D) |
| REC-32 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): Loss management and deauthorization | Regulated electronic records pack (Run 15, Pack D) |
| REC-33 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): Transaction safeguards and immediate report | Regulated electronic records pack (Run 15, Pack D) |
| REC-34 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): Periodic test of authenticators | Regulated electronic records pack (Run 15, Pack D) |
| REC-35 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): Access review | Regulated electronic records pack (Run 15, Pack D) |
| REC-36 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): Inspection copy (one record, a set, an audit packet) | Regulated electronic records pack (Run 15, Pack D) |
| REC-37 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): Completeness check, manifest and verify-copy | Regulated electronic records pack (Run 15, Pack D) |
| REC-38 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): Retrieval throughout retention and restore verification | Regulated electronic records pack (Run 15, Pack D) |
| REC-39 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): Audit trail retention and review | Regulated electronic records pack (Run 15, Pack D) |
| REC-40 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): Find signed records by signer, meaning, date, type and status | Regulated electronic records pack (Run 15, Pack D) |
| REC-41 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): Time of signature from the database clock | Regulated electronic records pack (Run 15, Pack D) |
| REC-43 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): Validation support package | Regulated electronic records pack (Run 15, Pack D) |
| REC-44 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): Install and upgrade self-check | Regulated electronic records pack (Run 15, Pack D) |
| REC-45 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): Release change records | Regulated electronic records pack (Run 15, Pack D) |
| REC-46 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): Documentation controls | Regulated electronic records pack (Run 15, Pack D) |
| REC-47 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): Training record for the e-record system (warning at grant and at signing) | Regulated electronic records pack (Run 15, Pack D) |
| REC-48 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): Written policy and acknowledgment (blocks Part 11 style signing by default) | Regulated electronic records pack (Run 15, Pack D) |
| REC-49 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): AI content in signed records (guard only: AI never signs, provenance reserved) | Regulated electronic records pack (Run 15, Pack D) |
| REC-50 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): Addenda only, no reopen, no automated close | Regulated electronic records pack (Run 15, Pack D) |
| REC-51 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): Imported and legacy records stay unsigned; review by a new signature | Regulated electronic records pack (Run 15, Pack D) |
| REC-52 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): No external signers on Part 11 style slots; outside signatures attach as labelled scans | Regulated electronic records pack (Run 15, Pack D) |
| REC-53 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): Classification note (closed or open system, recorded by the customer) | Regulated electronic records pack (Run 15, Pack D) |
| REC-57 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): Pack reports (awaiting, signers, failed signings, credential events, access reviews, verification runs, inspection copies; signatures by signer from R3) | Regulated electronic records pack (Run 15, Pack D) |
| FDA-01 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): Pack switch and scope notice (Food) | Food pack (Run 15, Pack D) |
| FDA-02 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): Pack content is data (version, citation, effective date) | Food pack (Run 15, Pack D) |
| FDA-03 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): Content change approval (diff of old and new values) | Food pack (Run 15, Pack D) |
| FDA-04 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): No compliance claims (banned words and Part 117 tripwire) | Food pack (Run 15, Pack D) |
| FDA-05 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): Food-contact classification (three values, default unset, reported) | Food pack (Run 15, Pack D) |
| FDA-06 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): Food-contact flag is a protected attribute | Food pack (Run 15, Pack D) |
| FDA-07 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): Hygiene-design review checklist and skip notice | Food pack (Run 15, Pack D) |
| FDA-08 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): Replacement part and material suitability (hard stop kept, approvals reported) | Food pack (Run 15, Pack D) |
| FDA-09 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): Lubricant and consumable record; food_grade as a protected attribute | Food pack (Run 15, Pack D) |
| FDA-10 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): Non-food-grade warning with notice to the food safety role | Food pack (Run 15, Pack D) |
| FDA-11 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): Foreign-material accounting and the broken-part flag | Food pack (Run 15, Pack D) |
| FDA-13 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): Clean-and-inspect checklist attached by the food-contact flag | Food pack (Run 15, Pack D) |
| FDA-14 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): Release rule: complete with every step done or skipped with a reason, skip noticed | Food pack (Run 15, Pack D) |
| FDA-15 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): Release verification by a second person (setting, default off) | Food pack (Run 15, Pack D) |
| FDA-16 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): Hold for release, return to service, sanitation PM keeps running | Food pack (Run 15, Pack D) |
| FDA-17 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): Sanitation tasks as PMs, no shipped frequency | Food pack (Run 15, Pack D) |
| FDA-18 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): Sanitation record contents | Food pack (Run 15, Pack D) |
| FDA-21 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): Food-safety relevance tag for facility repairs | Food pack (Run 15, Pack D) |
| FDA-24 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): Instrument register for monitoring and verification instruments | Food pack (Run 15, Pack D) |
| FDA-25 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): Calibration and accuracy-check schedule: a PM that completes from the approved record | Food pack (Run 15, Pack D) |
| FDA-26 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): Calibration record: occurred-at, procedure, reference standard, as-found and as-left | Food pack (Run 15, Pack D) |
| FDA-27 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): Tolerance comparison calculated by the system, formula shown | Food pack (Run 15, Pack D) |
| FDA-28 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): Out-of-tolerance handling: out of service, notice, return refused without a pass | Food pack (Run 15, Pack D) |
| FDA-31 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): Scan shows status | Food pack (Run 15, Pack D) |
| FDA-32 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): External calibration | Food pack (Run 15, Pack D) |
| FDA-33 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): Instrument used is recorded on reading steps | Food pack (Run 15, Pack D) |
| FDA-34 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): Control reference and type | Food pack (Run 15, Pack D) |
| FDA-35 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): Equipment that supports a preventive control gets stricter handling | Food pack (Run 15, Pack D) |
| FDA-36 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): Records review task (7 working days) | Food pack (Run 15, Pack D) |
| FDA-39 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): Corrective action record | Food pack (Run 15, Pack D) |
| FDA-40 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): Correction record (light), reclassification | Food pack (Run 15, Pack D) |
| FDA-41 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): Created from a failed step or finding, only after user confirmation | Food pack (Run 15, Pack D) |
| FDA-42 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): Closure and addenda | Food pack (Run 15, Pack D) |
| FDA-46 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): Record quality rules on pack records (late entry, indelible) | Food pack (Run 15, Pack D) |
| FDA-47 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): Performer identity and signature level | Food pack (Run 15, Pack D) |
| FDA-48 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): Facility and product identity | Food pack (Run 15, Pack D) |
| FDA-49 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): Retention defaults as pack data | Food pack (Run 15, Pack D) |
| FDA-50 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): Retention for equipment-adequacy records (use discontinued) | Food pack (Run 15, Pack D) |
| FDA-51 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): Availability for official review (auditor role, 24 hours) | Food pack (Run 15, Pack D) |
| FDA-52 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): Food audit packet | Food pack (Run 15, Pack D) |
| FDA-53 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): Existing records and outside records (link, import) | Food pack (Run 15, Pack D) |
| FDA-54 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): Pack reports (eight) | Food pack (Run 15, Pack D) |
| FDA-55 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): Floor view | Food pack (Run 15, Pack D) |
| FDA-56 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): Automation limits (rules, imports, AI cannot act on protected fields) | Food pack (Run 15, Pack D) |
| FDA-57 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): Pack-off behavior | Food pack (Run 15, Pack D) |
| FX15-1 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): Impairment response form clears its inputs after a successful write | Carried fixes (Run 15) |
| FX15-2 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): currentResponse picks the response with the greatest occurredAt | Carried fixes (Run 15) |
| FX15-3 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): No stale banner beside a field error on the impairment forms | Carried fixes (Run 15) |
| FX15-6 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): Shutdown-prompt read cannot abort the status change transaction | Carried fixes (Run 15) |
| FX15-12 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): notifications-r3 cleanup uses the project baseURL and asserts its save | Carried fixes (Run 15) |
| FX15-13 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): RFH3 decision counter matches table names with or without quotes | Carried fixes (Run 15) |
| FX15-14 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): run14-r6 chip filter matches the exact chip text | Carried fixes (Run 15) |
| FX15-15 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): support-r3a firstOption survives a re-render | Carried fixes (Run 15) |
| FX15-16 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): run14-walkthrough wording check ignores record data on /refrigerant/plans only | Carried fixes (Run 15) |
| FX15-17 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): Mobile jest runs with a 20 s timeout and bounded workers | Carried fixes (Run 15) |
| FX15-18 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): Badge specs read the current badge, not a seeded code another spec reissued | Carried fixes (Run 15) |
| FX15-19 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): Run 12 specs no longer depend on the demo project having run first | Carried fixes (Run 15) |
| FX15-20 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): run12-r1 route sweep allows the expected 404 on /packs/notices at /safety/lockout | Carried fixes (Run 15) |
| FX15-22 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): Chain script stops the stack before a database reset; chip order fixed with FX15-14 | Carried fixes (Run 15) |
| FX15-25 | Resolved | Built (Run 15; on the Run 15 branch, not yet merged): Person-only requeue of a Failed recompute request | Carried fixes (Run 15) |
| INV-14 | Resolved | Built (Run 16; on the Run 16 branch, not yet merged): Costing method as an organization setting (average default, FIFO selectable) with a recorded cut-over | Inventory costing and invoices (Run 16) |
| INV-14a | Resolved | Built (Run 16; on the Run 16 branch, not yet merged): FIFO layers from receipts; issue, return, adjustment, transfer, count and reversal costing | Inventory costing and invoices (Run 16) |
| INV-14b | Resolved | Built (Run 16; on the Run 16 branch, not yet merged): Closed work order cost never altered; consistency with INV-24 price variance | Inventory costing and invoices (Run 16) |
| INV-14c | Resolved | Built (Run 16; on the Run 16 branch, not yet merged): Valuation in reports, part detail, counts and the settings screen under the chosen method | Inventory costing and invoices (Run 16) |
| INV-25 | Resolved | Built (Run 16; on the Run 16 branch, not yet merged): Record a vendor invoice against a purchase order (header, lines or one amount, tax as a line) | Inventory costing and invoices (Run 16) |
| INV-25a | Resolved | Built (Run 16; on the Run 16 branch, not yet merged): Attach and download the vendor invoice document | Inventory costing and invoices (Run 16) |
| INV-25b | Resolved | Built (Run 16; on the Run 16 branch, not yet merged): Invoice status on the purchase order: recorded or differs from received value (information only) | Inventory costing and invoices (Run 16) |
| INV-25c | Resolved | Built (Run 16; on the Run 16 branch, not yet merged): Void a recorded vendor invoice (kept, never deleted) | Inventory costing and invoices (Run 16) |
| INV-25d | Resolved | Built (Run 16; on the Run 16 branch, not yet merged): Vendor invoice screens: PO section, record form and invoice list | Inventory costing and invoices (Run 16) |
| FX16-1 | Resolved | Built (Run 16; on the Run 16 branch, not yet merged): A requester may not reject their own credential request; they withdraw it | Carried fixes (Run 16) |
| FX16-10 | Resolved | Built (Run 16; on the Run 16 branch, not yet merged): One signer definition for the two-administrator credential reset rule | Carried fixes (Run 16) |
| FX16-11 | Resolved | Built (Run 16; on the Run 16 branch, not yet merged): Calibration send-out: expectedBack is checked only when an episode starts | Carried fixes (Run 16) |
| FX16-12 | Resolved | Built (Run 16; on the Run 16 branch, not yet merged): Audit packet completeness counted in SQL; reasons only for real exclusions | Carried fixes (Run 16) |
| FX16-13 | Resolved | Built (Run 16; on the Run 16 branch, not yet merged): Authenticator check records the factor that matched; throttle floor (C6 remainder) | Carried fixes (Run 16) |
| FX16-14 | Resolved | Built (Run 16; on the Run 16 branch, not yet merged): A skipped audit partition month is surfaced to the operator | Carried fixes (Run 16) |
| FX16-15 | Resolved | Built (Run 16; on the Run 16 branch, not yet merged): Asset attribute filter uses the site business date | Carried fixes (Run 16) |
| FX16-16 | Resolved | Built (Run 16; on the Run 16 branch, not yet merged): Delegate signing refusal row: the event follows the signing area | Carried fixes (Run 16) |
| FX16-17 | Resolved | Built (Run 16; on the Run 16 branch, not yet merged): Calibration writes: visibility (404) and permission (403) before the person-only guard | Carried fixes (Run 16) |
| FX16-18 | Resolved | Built (Run 16; on the Run 16 branch, not yet merged): Retention alternatives: a use-ended alternative dropped from the latest content stops taking part | Carried fixes (Run 16) |
| FX16-2 | Resolved | Built (Run 16; on the Run 16 branch, not yet merged): One meaning of the qualification-ended date (Holds and QualificationEndedRule) | Carried fixes (Run 16) |
| FX16-20 | Resolved | Built (Run 16; on the Run 16 branch, not yet merged): Procedure route: no signature-refused row for AlreadyApproved or Locked | Carried fixes (Run 16) |
| FX16-21 | Resolved | Built (Run 16; on the Run 16 branch, not yet merged): Retire then reactivate an out-of-service instrument keeps the episode checks | Carried fixes (Run 16) |
| FX16-22 | Resolved | Built (Run 16; on the Run 16 branch, not yet merged): Instrument packet: corrective-action read hides record types hidden from the requester | Carried fixes (Run 16) |
| FX16-23 | Resolved | Built (Run 16; on the Run 16 branch, not yet merged): Instrument packet: readings constrained to the request site | Carried fixes (Run 16) |
| FX16-24 | Resolved | Built (Run 16; on the Run 16 branch, not yet merged): Policy acknowledgment: pending, acknowledge and list apply the restricted-document filter | Carried fixes (Run 16) |
| FX16-25 | Resolved | Built (Run 16; on the Run 16 branch, not yet merged): Food draft from a record: the source record must be visible to the caller | Carried fixes (Run 16) |
| FX16-26 | Resolved | Built (Run 16; on the Run 16 branch, not yet merged): Credential reset: two-person floor guard at apply time and for signing_unlock (M267 gap) | Carried fixes (Run 16) |
| FX16-27 | Resolved | Built (Run 16; on the Run 16 branch, not yet merged): Policy acknowledgment: the database refuses a null session (M270 shared-device gap) | Carried fixes (Run 16) |
| FX16-3 | Resolved | Built (Run 16; on the Run 16 branch, not yet merged): Run 9 E2E fixtures exist in a committed, idempotent dev seed | Carried fixes (Run 16) |
| FX16-31 | Resolved | Built (Run 16; on the Run 16 branch, not yet merged): A mistyped reading unit on a unitless step can be corrected by revision | Carried fixes (Run 16) |
| FX16-32 | Resolved | Built (Run 16; on the Run 16 branch, not yet merged): regulated_records report definitions carry definition_version and formula text | Carried fixes (Run 16) |
| FX16-33 | Resolved | Built (Run 16; on the Run 16 branch, not yet merged): Work order start reads shutdown prompts under a savepoint | Carried fixes (Run 16) |
| FX16-34 | Resolved | Built (Run 16; on the Run 16 branch, not yet merged): db-reset.ps1 works for a run database that does not exist yet | Carried fixes (Run 16) |
| FX16-35 | Resolved | Built (Run 16; on the Run 16 branch, not yet merged): Rate limit on POST /audit/verify-signatures | Carried fixes (Run 16) |
| FX16-36 | Resolved | Built (Run 16; on the Run 16 branch, not yet merged): Work order retention banner shows the computed end date | Carried fixes (Run 16) |
| FX16-37 | Resolved | Built (Run 16; on the Run 16 branch, not yet merged): Approving a credential request that expired while waiting for the lock records it as expired | Carried fixes (Run 16) |
| FX16-38 | Resolved | Built (Run 16; on the Run 16 branch, not yet merged): Pack content JSON casts in FlagConfigFallback and its callers never throw | Carried fixes (Run 16) |
| FX16-39 | Resolved | Built (Run 16; on the Run 16 branch, not yet merged): Slot and addendum signing resolve the content version at the database clock | Carried fixes (Run 16) |
| FX16-4 | Resolved | Built (Run 16; on the Run 16 branch, not yet merged): E2E suite green on a fresh database: demo chain first, one enforced order | Carried fixes (Run 16) |
| FX16-40 | Resolved | Built (Run 16; on the Run 16 branch, not yet merged): Security contact is told when a signer's credential is recalled | Carried fixes (Run 16) |
| FX16-41 | Resolved | Built (Run 16; on the Run 16 branch, not yet merged): About page shows the release risk field | Carried fixes (Run 16) |
| FX16-42 | Resolved | Built (Run 16; on the Run 16 branch, not yet merged): Grant-time training warning on team role grants and team joins | Carried fixes (Run 16) |
| FX16-43 | Resolved | Built (Run 16; on the Run 16 branch, not yet merged): Grant-time training warning on invitations that attach a signing role | Carried fixes (Run 16) |
| FX16-44 | Resolved | Built (Run 16; on the Run 16 branch, not yet merged): Procedure document-revision picker on the calibration record, with a visibility check | Carried fixes (Run 16) |
| FX16-45 | Resolved | Built (Run 16; on the Run 16 branch, not yet merged): Record calibration button on the work order of a calibration PM | Carried fixes (Run 16) |
| FX16-46 | Resolved | Built (Run 16; on the Run 16 branch, not yet merged): Offers (draft a corrective action) on the calibration view | Carried fixes (Run 16) |
| FX16-47 | Resolved | Built (Run 16; on the Run 16 branch, not yet merged): Records opened from this calibration (by-source list) | Carried fixes (Run 16) |
| FX16-48 | Resolved | Built (Run 16; on the Run 16 branch, not yet merged): Add the 45 built Food rows to the release record change list | Carried fixes (Run 16) |
| FX16-49 | Resolved | Built (Run 16; on the Run 16 branch, not yet merged): Run 15 release notes: RS range names every RS fork | Carried fixes (Run 16) |
| FX16-5 | Resolved | Built (Run 16; on the Run 16 branch, not yet merged): Rotate the dev-seed demo password; a rotation script that prints nothing | Carried fixes (Run 16) |
| FX16-50 | Resolved | Built (Run 16; on the Run 16 branch, not yet merged): Demo narration header no longer says run13-r1 to run13-r4 | Carried fixes (Run 16) |
| FX16-52 | Resolved | Built (Run 16; on the Run 16 branch, not yet merged): Mobile: carry the 20 moderate minimatch and glob advisories with the reason (F1734 stage 2) | Carried fixes (Run 16) |
| FX17-1 | Resolved | Built (Run 17; on the Run 17 branch, not yet merged): Regression driver written once (g17reg.ps1) | Test reliability (Run 17) |
| FX17-2 | Resolved | Built (Run 17; on the Run 17 branch, not yet merged): One-time-code sign-in wait removed by stored signed-in state per role (RS identity) | Test reliability (Run 17) |
| FX17-3 | Resolved | Built (Run 17; on the Run 17 branch, not yet merged): Run 9 fixtures found by the right query parameter (F1731 root cause) and an E2E query-parameter check | Test reliability (Run 17) |
| FX17-4 | Resolved | Built (Run 17; on the Run 17 branch, not yet merged): Run 12 chain checks run after their own chain | Test reliability (Run 17) |
| FX17-5 | Resolved | Built (Run 17; on the Run 17 branch, not yet merged): Order effects fixed at the root (run4-r1, run7-r3, closedOrder site, others found by the shuffle) | Test reliability (Run 17) |
| FX17-6 | Resolved | Built (Run 17; on the Run 17 branch, not yet merged): Date-dependent E2E dates computed from the site date | Test reliability (Run 17) |
| FX17-7 | Resolved | Built (Run 17; on the Run 17 branch, not yet merged): Shuffled per-spec run and fresh-database project runs | Test reliability (Run 17) |
| FX17-8 | Resolved | Built (Run 17; on the Run 17 branch, not yet merged): Integration families ordered longest-first with shared-code families early; durations recorded | Test reliability (Run 17) |
| FX17-9 | Resolved | Recorded (Run 17; on the Run 17 branch, not yet merged): the seven efficiency measures, final values at Gate 4/5; the 6 h target not met | Test reliability (Run 17) |
| FX17-10 | Resolved | Built (Run 17; on the Run 17 branch, not yet merged): Count variance threshold never skipped under FIFO with unpriced layers (OR63) | Carried fixes (Run 17) |
| FX17-11 | Resolved | Built (Run 17; on the Run 17 branch, not yet merged): Scrap-mode return and receipt reversal restore the covered uncovered quantity (OR64) | Carried fixes (Run 17) |
| FX17-12 | Resolved | Built (Run 17; on the Run 17 branch, not yet merged): FIFO-derived costs only for all-sites cost holders on count review, ledger, transfer rows and post results (OR53, RS) | Carried fixes (Run 17) |
| FX17-13 | Resolved | Built (Run 17; on the Run 17 branch, not yet merged): Transit loss costed at the shipped row cost (OR55, F1904, RS) | Carried fixes (Run 17) |
| FX17-14 | Resolved | Built (Run 17; on the Run 17 branch, not yet merged): Stock value KPI definition text of existing organizations (OR56, F1905, RS) | Carried fixes (Run 17) |
| FX17-15 | Resolved | Built (Run 17; on the Run 17 branch, not yet merged): Current cut-over uncovered consumptions tied to the posting transaction (OR58) | Carried fixes (Run 17) |
| FX17-16 | Resolved | Built (Run 17; on the Run 17 branch, not yet merged): One shortfall price rule after an unpriced last layer (OR61) | Carried fixes (Run 17) |
| FX17-17 | Resolved | Built (Run 17; on the Run 17 branch, not yet merged): Shipping-row lookup falls back to the source id (OR62) | Carried fixes (Run 17) |
| FX17-18 | Resolved | Built (Run 17; on the Run 17 branch, not yet merged): Team-join warnings: every grant checked; training state only for qualifications viewers (OR59, OR66) | Carried fixes (Run 17) |
| FX17-19 | Resolved | Built (Run 17; on the Run 17 branch, not yet merged): Stock settings card keeps a pending method draft; history failure stays in the history section (OR60, OR65) | Carried fixes (Run 17) |
| FX17-20 | Resolved | Built (Run 17; on the Run 17 branch, not yet merged): Audit default-partition rows moved by a guard-preserving detach and attach command (F1704 follow-on, F1912, RS tamper resistance) | Carried fixes (Run 17) |
| FX17-21 | Resolved | Built (Run 17; on the Run 17 branch, not yet merged): Mobile server address per adopter build; release builds without the localhost fallback (F1910, F1926, RS identity) | Native mobile (Run 17) |
| FX17-22 | Resolved | Built (Run 17; on the Run 17 branch, not yet merged): Push: what it needs, the shipped server has only the fake provider, what works without it | Native mobile (Run 17) |
| FX17-23 | Resolved | Built (Run 17; on the Run 17 branch, not yet merged): MOB-17-AC4 reworded to the stepper (K8-135) | Native mobile (Run 17) |
| FX17-27 | Resolved | Built (Run 17; on the Run 17 branch, not yet merged): mobile/LICENSE names the product licence; the Expo MIT notice kept; root LICENSE owed (F1911, F1924, F1925, RS licence) | Native mobile (Run 17) |
| FX17-28 | Resolved | Built (Run 17; on the Run 17 branch, not yet merged): Human verification checklist for adopters; automated tests and simulators only | Native mobile (Run 17) |
| FX17-29 | Resolved | Listed, not built (Run 17; on the Run 17 branch, not yet merged): MOB-13 voice to text and MOB-16 location named in the 1.0 release notes 1.1 list (F1913) | Native mobile (Run 17) |
| FX17-24 | Resolved | Built (Run 17; on the Run 17 branch, not yet merged): MR8-24-AC3 real-server failed-attempt contract check on a fresh database | Native mobile (Run 17) |
| FX17-25 | Resolved | Built (Run 17; on the Run 17 branch, not yet merged): Mobile dependency upgrade with the online registry (F1734, FX16-51) or carried with the reason | Native mobile (Run 17) |
| FX17-26 | Resolved | Built (Run 17; on the Run 17 branch, not yet merged): Mobile generated API types regenerated (gen-api:check green) | Native mobile (Run 17) |
| FX16-6 | Resolved | Built (Run 16; on the Run 16 branch, not yet merged): Playwright failure artifacts never keep the password | Carried fixes (Run 16) |
| FX16-7 | Resolved | Built (Run 16; on the Run 16 branch, not yet merged): Notifications MailServer record does not print its Secret | Carried fixes (Run 16) |
| FX16-8 | Resolved | Built (Run 16; on the Run 16 branch, not yet merged): Food: late_reason only on a late draft or reclassified record | Carried fixes (Run 16) |
| FX16-9 | Resolved | Built (Run 16; on the Run 16 branch, not yet merged): Release gate validation-package check: traced row per change-list id, not all no-evidence, SHA256SUMS covers the folder | Carried fixes (Run 16) |
| FX18-1 | Resolved | Built (Run 18; on the Run 18 branch, not yet merged): Per-server state audit (E1c A1) | Cloud install kit (Run 18): no per-server state and managed bootstrap |
| FX18-2 | Resolved | Built (Run 18; on the Run 18 branch, not yet merged): Intake QR token served once by any API copy (M294) | Cloud install kit (Run 18): no per-server state and managed bootstrap |
| FX18-3 | Resolved | Built (Run 18; on the Run 18 branch, not yet merged): Mobile quarantine window shared by every API copy | Cloud install kit (Run 18): no per-server state and managed bootstrap |
| FX18-4 | Resolved | Built (Run 18; on the Run 18 branch, not yet merged): Nightly records job starts once per day across copies | Cloud install kit (Run 18): no per-server state and managed bootstrap |
| FX18-5 | Resolved | Built (Run 18; on the Run 18 branch, not yet merged): TOTP code accepted once across copies | Cloud install kit (Run 18): no per-server state and managed bootstrap |
| FX18-6 | Resolved | Built (Run 18; on the Run 18 branch, not yet merged): Request limits documented as per copy | Cloud install kit (Run 18): no per-server state and managed bootstrap |
| FX18-7 | Resolved | Built (Run 18; on the Run 18 branch, not yet merged): Two API hosts on one database | Cloud install kit (Run 18): no per-server state and managed bootstrap |
| FX18-8 | Resolved | Built (Run 18; on the Run 18 branch, not yet merged): bootstrap-managed (no superuser) | Cloud install kit (Run 18): no per-server state and managed bootstrap |
| FX18-9 | Resolved | Built (Run 18; on the Run 18 branch, not yet merged): bootstrap-verify PASS/FAIL | Cloud install kit (Run 18): no per-server state and managed bootstrap |
| FX18-10 | Resolved | Built (Run 18; on the Run 18 branch, not yet merged): Restricted-admin integration test | Cloud install kit (Run 18): no per-server state and managed bootstrap |
| FX18-11 | Resolved | Built (Run 18; on the Run 18 branch, not yet merged): Database TLS settings | Cloud install kit (Run 18): no per-server state and managed bootstrap |
| FX18-12 | Resolved | Built (Run 18; on the Run 18 branch, not yet merged): database-bootstrap.md | Cloud install kit (Run 18): no per-server state and managed bootstrap |
| FX18-13 | Resolved | Built (Run 18; on the Run 18 branch, not yet merged): Storage:Provider setting and one shared key rule | Cloud install kit (Run 18): storage providers |
| FX18-14 | Resolved | Built (Run 18; on the Run 18 branch, not yet merged): Azure Blob provider | Cloud install kit (Run 18): storage providers |
| FX18-15 | Resolved | Built (Run 18; on the Run 18 branch, not yet merged): S3-compatible provider | Cloud install kit (Run 18): storage providers |
| FX18-16 | Resolved | Built (Run 18; on the Run 18 branch, not yet merged): Backups to and from the provider | Cloud install kit (Run 18): storage providers |
| FX18-17 | Resolved | Built (Run 18; on the Run 18 branch, not yet merged): Tenant isolation of object keys and hash checks | Cloud install kit (Run 18): storage providers |
| FX18-18 | Resolved | Built (Run 18; on the Run 18 branch, not yet merged): Active provider on /about | Cloud install kit (Run 18): storage providers |
| FX18-19 | Resolved | Built (Run 18; on the Run 18 branch, not yet merged): TenantImport through IFileStore | Cloud install kit (Run 18): storage providers |
| FX18-20 | Resolved | Built (Run 18; on the Run 18 branch, not yet merged): docs/install/storage.md | Cloud install kit (Run 18): storage providers |
| FX18-21 | Resolved | Built (Run 18; on the Run 18 branch, not yet merged): Azure kit Bicep templates (deploy/azure) | Cloud install kit (Run 18): Azure |
| FX18-22 | Resolved | Built (Run 18; on the Run 18 branch, not yet merged): Azure install scripts (install.ps1, install.sh) | Cloud install kit (Run 18): Azure |
| FX18-23 | Resolved | Built (Run 18; on the Run 18 branch, not yet merged): docs/install/azure.md | Cloud install kit (Run 18): Azure |
| FX18-24 | Resolved | Built (Run 18; on the Run 18 branch, not yet merged): Kit verification record (Azure) | Cloud install kit (Run 18): Azure |
| FX18-25 | Resolved | Built (Run 18; on the Run 18 branch, not yet merged): Client address behind cloud load balancers (product) | Cloud install kit (Run 18): Azure |
| FX18-26 | Resolved | Built (Run 18; on the Run 18 branch, not yet merged): Web proxy edge mode (Caddy) | Cloud install kit (Run 18): Azure |
| FX18-27 | Resolved | Built (Run 18; on the Run 18 branch, not yet merged): AWS kit Terraform (deploy/aws) | Cloud install kit (Run 18): AWS |
| FX18-28 | Resolved | Built (Run 18; on the Run 18 branch, not yet merged): AWS install scripts (install.ps1, install.sh) | Cloud install kit (Run 18): AWS |
| FX18-29 | Resolved | Built (Run 18; on the Run 18 branch, not yet merged): docs/install/aws.md | Cloud install kit (Run 18): AWS |
| FX18-30 | Resolved | Built (Run 18; on the Run 18 branch, not yet merged): Kit verification record (AWS) | Cloud install kit (Run 18): AWS |
| FX18-31 | Resolved | Built (Run 18; on the Run 18 branch, not yet merged): E1d record: managed PostgreSQL 18.6 in Azure and AWS | Cloud install kit (Run 18): guides and release docs |
| FX18-32 | Resolved | Built (Run 18; on the Run 18 branch, not yet merged): Scaling guide (E3) | Cloud install kit (Run 18): guides and release docs |
| FX18-33 | Resolved | Built (Run 18; on the Run 18 branch, not yet merged): Mobile build guide for adopters | Cloud install kit (Run 18): guides and release docs |
| FX18-34 | Resolved | Built (Run 18; on the Run 18 branch, not yet merged): Release docs for the 1.0 install kit | Cloud install kit (Run 18): guides and release docs |

### Entries not counted above (not Closed or Resolved when this was written)

| Entry | Status | Note |
|---|---|---|
| C-05 | Open | Needs a person to confirm two defaults (see Part 3) |
| PLT-56 | Open | The automation event catalogue lacks a meter-crossing and stock-low source (see Part 2) |
| REL-R7-7 | Open | Run 7 whole-core security review fix round, in progress |
| WRQ-05 | Withdrawn | Merged into the duplicate suggestions entry |
| MOB-13 | Deferred | Run 8 mobile slice, deferred (reason in the entry) |
| MOB-16 | Deferred | Run 8 mobile slice, deferred (reason in the entry) |
| MR8-30 | Deferred | Run 8 mobile slice, deferred (reason in the entry) |
| MR8-31 | Deferred | Run 8 mobile slice, deferred (reason in the entry) |
| MR8-32 | Deferred | Run 8 mobile slice, deferred (reason in the entry) |
| MR8-33 | Deferred | Run 8 mobile slice, deferred (reason in the entry) |
