---
id: PLT-62
title: "Device registry and revoke (native devices and browser sessions)"
module: "Platform (PLT) - devices"
priority: Should
phase: run8
slice: "WS-E"
status: Resolved
source: "Business_Requirements/cmms-business-requirements-H-platform.md line 116 (PLT-62); Runs/Run8/scope.md sections 1, 2, 4; Wrenchwell_Run8_Architecture_Addendum_v1.md"
parent: "PLT-62 (Module H). 1a lists and revokes browser sessions (REUSE `/users/{id}/sessions`); 1b adds native devices. MOB-23 is the app side."
decisions: ["Addendum D14", "Addendum D15", "Addendum D35", "R8-07"]
owner-overlap: "MOB-23 (app reports details), MOB-20 (wipe), MOB-09 (quarantine), MR8-21 (admin screens)"
screens: ["scr-dev-list", "scr-dev-detail"]
components: ["DeviceRegistryService", "GET /devices", "GET /devices/{id}", "POST /devices/{id}/revoke", "mobile.device.* events"]
---

# PLT-62 - Device registry and revoke (native devices and browser sessions)

## Requirement

Full source text (PLT-62, cmms-business-requirements-H-platform.md line 116): "**Device registry and revoke:** an admin sees every registered device and browser session (user, device name, platform, app version, last sign-in, last sync, from MOB-23) and can **revoke** one: the session and tokens end at once, the revoke is logged, and the wipe option in MOB-20 is offered. Writes queued on a revoked device are quarantined, not applied, until an admin accepts or rejects them (MOB-09). 1a lists and revokes **browser sessions**; 1b adds the native app devices"

NET-NEW registry service and endpoints; REUSE the browser-session list and revoke (`IdentityEndpoints.cs:212-213`) so the registry screen lists both kinds. Columns: user, device name (at most 100 characters), platform, app version, mode, last sign-in, last sync, last unsynced count, status (active, revoked, wipe_requested, wipe_acknowledged, wiped). Revoke ends every session and refresh family of that device in the SAME transaction (tokens end at once), is audited with a reason, and offers wipe (MOB-20); revoking never deletes server data and a device row is retired, never deleted (D35). Permissions: devices.view and devices.administer (Administrator). Ruling R8-07: a device with no sync for 14 days shows the text flag "Stale" (rule data `mobile.device.stale_days`).

Screens: scr-dev-list, scr-dev-detail. Round R1, workstream E.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Priya Nair [SME]: when a phone is lost the admin needs one button that kills access now and tells her how much work is still on it.
- Walter Fontaine [SME]: every revoke needs who, when and why in the audit trail.

## Acceptance

### PLT-62-AC1: Registry lists devices and browser sessions

- **Given** one native device and one browser session for user A and a device for user B
- **When** an Administrator opens GET /devices
- **Then** each row shows user, device name, platform, app version, last sign-in, last sync and status, and no secret_hash or token value appears in the response

### PLT-62-AC2: Revoke is immediate and logged

- **Given** a device with a live access token
- **When** the Administrator revokes it with reason "Phone lost on site 4"
- **Then** the next request with that token is 401 within the same second, the refresh family is revoked, `mobile.device.revoked` is audited with the reason, and rows on the server are untouched

### PLT-62-AC3: Access (negative)

- **Given** a Technician, a Planner, and an Administrator of another organization
- **When** each calls GET /devices and POST revoke
- **Then** the first two get 403 and the other organization gets 404 for a device id of the first

### PLT-62-AC4: Stale flag

- **Given** a device last synced 15 days ago
- **When** the list is read
- **Then** the row shows the text "Stale" beside the last sync date

## Out of scope here

Wipe command (MOB-20), quarantine review (MR8-15), admin screens (MR8-21).

## Test notes

integration: registry, revoke transaction. api: 403/404. isolation: MR8-23. e2e: MR8-21.
