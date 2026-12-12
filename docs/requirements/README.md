# Requirements index - Run 1 (slice S1 Foundation)

Generated 2026-10-30. 68 entries in `entries/` (status Open at delivery, Resolved by Developer, Closed after the merge on 2026-10-31). Source module files are in `modules/`; the full 308-requirement index, phase assignment and decision register are alongside this file (`cmms-requirements-index.md`, `cmms-phase-assignment.md`, `cmms-decision-register.md`); the overlap owner table is in `cmms-panel-review-01.md` section 3. Run decisions: `run1-decision-register.md`.

| ID | Title | Priority | Phase | Status |
|---|---|---|---|---|
| [AST-01](entries/AST-01.md) | Location tree: site, building, floor or area, room | Must | 1a | Closed |
| [AST-02](entries/AST-02.md) | Equipment tree: parent asset (system, equipment, component) | Must | 1a | Closed |
| [AST-03](entries/AST-03.md) | Roll-up of history from component to location | Must | 1a | Closed |
| [AST-04](entries/AST-04.md) | Asset browser by location first, with search, filters and QR scan | Must | 1a | Closed |
| [AST-05](entries/AST-05.md) | Permanent system ID, changeable tag, separate manufacturer, model, serial | Must | 1a | Closed |
| [AST-06](entries/AST-06.md) | Naming convention per class and duplicate warnings | Should | 1a-S | Closed |
| [AST-07](entries/AST-07.md) | Catch-all assets only by an admin, reported as data-quality | Should | 1a-S | Closed |
| [AST-08](entries/AST-08.md) | CSV import with template, dry run, validation, duplicates, error report | Must | 1a | Closed |
| [AST-09](entries/AST-09.md) | Asset class with defaults; empty class library | Must | 1a | Closed |
| [AST-10](entries/AST-10.md) | Criticality scale with consequence text | Should | 1a-S | Closed |
| [AST-11](entries/AST-11.md) | Safety-critical flag independent of criticality | Should | 1a-S | Closed |
| [AST-12](entries/AST-12.md) | Optional pack flags on an asset | Should | 1a-S | Closed |
| [AST-15](entries/AST-15.md) | Asset statuses and status history; out of service needs a reason | Must | 1a | Closed |
| [AST-16](entries/AST-16.md) | Retire, never delete | Must | 1a | Closed |
| [AST-17](entries/AST-17.md) | Transfer with approval, reason and history | Should | 1a-S | Closed |
| [AST-18](entries/AST-18.md) | Install, purchase dates, purchase cost, replacement value, supplier | Should | 1a-S | Closed |
| [AST-19](entries/AST-19.md) | Documents with revision history | Must | 1a | Closed |
| [AST-20](entries/AST-20.md) | Bill of materials on an asset | Should | 1a-S | Closed |
| [AST-21](entries/AST-21.md) | Warranty records with expiry alert | Should | 1a-S | Closed |
| [AST-22](entries/AST-22.md) | Meters with units, source, history | Must | 1a | Closed |
| [AST-23](entries/AST-23.md) | Cost of ownership per asset | Should | 1a-S | Closed |
| [AST-24](entries/AST-24.md) | QR and barcode labels; scan opens the asset | Must | 1a | Closed |
| [AST-25](entries/AST-25.md) | Asset timeline | Must | 1a | Closed |
| [AST-26](entries/AST-26.md) | Access by site and role; restricted editing for selected assets | Should | 1a-S | Closed |
| [AST-29](entries/AST-29.md) | Downtime cost rate per asset or class | Should | 1a-S | Closed |
| [PLT-01](entries/PLT-01.md) | Two deployment modes from one codebase | Must | 1a | Closed |
| [PLT-02](entries/PLT-02.md) | Upgrade path with rollback | Must | 1a | Closed |
| [PLT-03](entries/PLT-03.md) | Backup and restore with a restore test | Must | 1a | Closed |
| [PLT-04](entries/PLT-04.md) | No calls to CascadingWave or unconfigured third parties | Must | 1a | Closed |
| [PLT-05](entries/PLT-05.md) | About screen and diagnostic bundle | Should | 1a-S | Closed |
| [PLT-06](entries/PLT-06.md) | Background job monitor | Should | 1a-S | Closed |
| [PLT-07](entries/PLT-07.md) | Security documentation pack | Should | 1a-S | Closed |
| [PLT-09](entries/PLT-09.md) | Multi-tenant platform with database-level isolation | Must | 1a | Closed |
| [PLT-10](entries/PLT-10.md) | Isolation tests with a failing negative control | Must | 1a | Closed |
| [PLT-11](entries/PLT-11.md) | Organization, sites and site scoping | Must | 1a | Closed |
| [PLT-12](entries/PLT-12.md) | Pack switches per organization or site | Must | 1a | Closed |
| [PLT-13](entries/PLT-13.md) | Local accounts with MFA, password policy and lockout | Must | 1a | Closed |
| [PLT-14](entries/PLT-14.md) | Single sign-on (OpenID Connect built, SAML 2.0 deferred) | Should | 1a-S | Closed |
| [PLT-15](entries/PLT-15.md) | Users deactivated, never deleted | Must | 1a | Closed |
| [PLT-16](entries/PLT-16.md) | Roles and permissions per action and site | Must | 1a | Closed |
| [PLT-17](entries/PLT-17.md) | Delegation | Should | 1a-S | Closed |
| [PLT-18](entries/PLT-18.md) | Qualification records and teams | Must | 1a | Closed |
| [PLT-19](entries/PLT-19.md) | Session timeout and IP allow-list | Should | 1a-S | Closed |
| [PLT-20](entries/PLT-20.md) | Service accounts and API keys | Must | 1a | Closed |
| [PLT-21](entries/PLT-21.md) | Encryption and secrets handling | Must | 1a | Closed |
| [PLT-22](entries/PLT-22.md) | Append-only audit service | Must | 1a | Closed |
| [PLT-23](entries/PLT-23.md) | Retention engine with legal hold | Must | 1a | Closed |
| [PLT-24](entries/PLT-24.md) | Export with audit trail | Must | 1a | Closed |
| [PLT-25](entries/PLT-25.md) | Dependency and vulnerability scanning each release | Must | 1a | Closed |
| [PLT-26](entries/PLT-26.md) | Failed-login, permission-denied and admin-change events | Should | 1a-S | Closed |
| [PLT-27](entries/PLT-27.md) | Notification service (in-app and email; push deferred) | Must | 1a | Closed |
| [PLT-28](entries/PLT-28.md) | Email through the licensee's own mail server | Must | 1a | Closed |
| [PLT-34](entries/PLT-34.md) | Meter and sensor readings through the API and CSV | Must | 1a | Closed |
| [PLT-36](entries/PLT-36.md) | Configuration, not code, with a change log | Must | 1a | Closed |
| [PLT-37](entries/PLT-37.md) | Pack content as data | Must | 1a | Closed |
| [PLT-38](entries/PLT-38.md) | Branding on printed output | Should | 1a-S | Closed |
| [PLT-39](entries/PLT-39.md) | Time zones and business calendars per site | Should | 1a-S | Closed |
| [PLT-40](entries/PLT-40.md) | Data dictionary and schema documentation | Should | 1a-S | Closed |
| [PLT-41](entries/PLT-41.md) | Complete data export in open formats | Must | 1a | Closed |
| [PLT-42](entries/PLT-42.md) | Licence terms contractual; no enforcement | Must | 1a | Closed |
| [PLT-43](entries/PLT-43.md) | Operator console, no tenant data by default | Must | 1a | Closed |
| [PLT-44](entries/PLT-44.md) | Scripted tenant provisioning from a template | Should | 1a-S | Closed |
| [PLT-45](entries/PLT-45.md) | Per-tenant configuration | Must | 1a | Closed |
| [PLT-46](entries/PLT-46.md) | Per-tenant backup, restore and export | Must | 1a | Closed |
| [PLT-47](entries/PLT-47.md) | Offboarding: export, then keep or purge | Should | 1a-S | Closed |
| [PLT-49](entries/PLT-49.md) | Per-tenant limits and fairness | Should | 1a-S | Closed |
| [PLT-51](entries/PLT-51.md) | Hosted operations runbooks | Should | 1a-S | Closed |
| [PLT-53](entries/PLT-53.md) | Operator and driver role (badge QR plus PIN) | Must | 1a | Closed |

Counts (recounted from the entry files): total 68; Must 42; Should 26; AST 25; PLT 43.

# Requirements index - Run 2 (change run R2: hardening and carry-overs)

Written 2026-11-01. 20 entries in `entries/` (status Open at delivery, Resolved by the Developer at task complete, Closed after the merge on 2026-11-02 (merge e3c5722); C-05 stays Open: human confirmation; the entry front matter is the source of truth and this table is synced from it), slice R2, phase run2 (closed at merge). Decisions D1 to D13: `run2-decision-register.md`. Entries that implement an existing requirement name it in the `parent` front matter field and quote its acceptance text; PLT-13, PLT-14, PLT-18 and the other closed Run 1 entries are not edited.

| ID | Title | Priority | Phase | Status |
|---|---|---|---|---|
| [C-01](entries/C-01.md) | SAML 2.0 single sign-on (service-provider initiated) | Should | run2 | Closed |
| [C-02](entries/C-02.md) | Passkeys as a second factor (WebAuthn) | Should | run2 | Closed |
| [C-03](entries/C-03.md) | Evidence file upload for qualifications | Must | run2 | Closed |
| [C-04](entries/C-04.md) | Restore unsaved form values after an idle timeout | Should | run2 | Closed |
| [C-05](entries/C-05.md) | [HUMAN] Confirm defaults: qualification warning 30 days, API key lifetime 365 days (do not build) | Should | run2 | Open |
| [C-08](entries/C-08.md) | Release gate that requires a passed restore test | Must | run2 | Closed |
| [C-09](entries/C-09.md) | Upgrade to a second release and refusal of a newer-version backup, tested | Must | run2 | Closed |
| [C-10](entries/C-10.md) | CI pipeline in the repository (no spend) | Must | run2 | Closed |
| [C-14](entries/C-14.md) | Request rate limiting: close the gaps (limiter already built) | Should | run2 | Closed |
| [C-15](entries/C-15.md) | Encrypt Data Protection keys at rest | Must | run2 | Closed |
| [C-16](entries/C-16.md) | Keep invitation, reset and setup tokens out of URL paths | Should | run2 | Closed |
| [AST-30](entries/AST-30.md) | Check-in and check-out for portable assets and tools (custody) | Could | run2 | Closed |
| [INV-29](entries/INV-29.md) | Tool check-out and check-in (built once with AST-30) | Could | run2 | Closed |
| [L-R3](entries/L-R3.md) | Retire and transfer must not reach child assets the caller cannot edit | Should | run2 | Closed |
| [L-UX1-L1](entries/L-UX1-L1.md) | Racing first preference insert | Should | run2 | Closed |
| [L-UX1-L4](entries/L-UX1-L4.md) | Recents written on read | Should | run2 | Closed |
| [L-UX1-CANCEL](entries/L-UX1-CANCEL.md) | Cancel leaves a false "Leave this page?" prompt | Should | run2 | Closed |
| [L-UX1-FORMSCAN](entries/L-UX1-FORMSCAN.md) | Form-name check scans features only | Should | run2 | Closed |
| [L-DD1](entries/L-DD1.md) | Verify chain now must never seal a business day that has not closed | Must | run2 | Closed |
| [L-AST13-INV31](entries/L-AST13-INV31.md) | Ruling: AST-13 and INV-31 move to 1.1; nothing built | Should | run2 | Closed |

Counts: total 19; Must 5 (C-03, C-08, C-09, C-10, C-15); Should 12; Could 2 (AST-30, INV-29). Not built by design: C-05 (human confirmation), L-AST13-INV31 (ruling only).
