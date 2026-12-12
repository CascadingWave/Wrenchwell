---
id: REC-30
title: "Device checks for Part 11 style signing (off by default)"
module: "Pack D Regulated electronic records (REC)"
priority: Should
phase: run15
slice: "F3"
round: "R2"
status: Resolved
source: "F3 file row REC-30 (S11 11.10(h)); PLT-19; PLT-62; grounding G2 (REC-30); Addendum PD10, PD15"
tag: NET-NEW
decisions: ["PD1", "PD10", "PD15", "RS (device check ships off)"]
owner-overlap: "REC-18 (badge), REC-33 (R3 failed attempts; a device refusal is not one), PLT-62 device registry, PLT-19 IP allow-list"
screens: ["pack settings (signing device check)"]
components: ["pack settings signing_device_check and signing_ranges", "SigningDeviceCheck service", "RecordSigningCore.VerifyAsync", "SigningSession.MobileDeviceId", "PackSiteSettingService (draft and approve)"]
---

# REC-30 - Device checks

## Requirement

**Device checks.** An administrator can limit Part 11 style signing to browsers and devices in the device registry (PLT-62) or to network ranges the customer lists (PLT-19). An unregistered source is refused and logged. The screen warns that an IP allow-list breaks sign-in for phones on cellular. Acceptance: a signing request from an unregistered source is refused when the option is on; off by default. Priority: Should (Pack-1; ships OFF, second-administrator approved, PD15; deferred with a reason if it threatens the schedule). Source: 11.10(h) ("as appropriate"); counsel Q15 whether customers want it.

## Grounding

Tag: NET-NEW.

- The IP allow-list is checked only when a session is issued, never at signing (`Modules.Identity/TeamsAndIpAllow.cs:327-340`; sign-in `SignInService.cs:109`). `IpAllowService.TryParseRange` and `Normalize` exist (`TeamsAndIpAllow.cs:380-397`).
- `MobileDevice` has `Status` (active, revoked, wipe...) and `Platform` (ios, android, web) (`Data/HandWritten/MobileDevices.cs:19-30`); sessions carry `MobileDeviceId` (`Modules.Identity/SignatureStepUp.cs:30`); `SigningSession` does not expose it.
- Protected pack settings: draft by one person, approval by another holding the item's `verb`, types `bool/int/choice/list/text` (`Modules.Config/PackSiteSettingService.cs:15-27,198-199,250-290`); read with `PackSettingReads.ResolveAsync` (`Data/PackSettingReads.cs`).

## Design

- Pack settings: `regulated_records.signing_device_check` (choice `off`, `ranges`, `registered_devices`; default `off`; verb `pack_records.administer`; protected) and `regulated_records.signing_ranges` (list of address ranges; no default). No new table (RC9).
- `SigningDeviceCheck` runs first in `RecordSigningCore.VerifyAsync` at Part 11 when the pack is on at the record's site. `ranges`: `actor.SourceAddress` (IPv4-mapped normalized) must be inside a listed range (`IPNetwork.TryParse`); none or outside = 403 `signature_device_not_allowed`. `registered_devices`: the session carries a `MobileDeviceId` of an active device (`SigningSession` gains `MobileDeviceId`); a browser session is refused with reason `no_registered_device` (whether a `web` registry device can attach to a browser session is not verified, O4 of the spec).
- The refusal row carries mode, reason (`outside_ranges`, `no_address`, `no_registered_device`, `device_not_active`), user, session and record; it is not a failed attempt (it runs before the ceremony) and uses the required audit unit (PD10). The screen warns that an address list stops phones on cellular networks from signing. Setting changes are audited through `config.packsetting.*`.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Platform lens (Priya Nair persona): off by default; a locked-out plant on a cellular tablet is the real risk, so the warning and the second approver matter [SME]. Field lens (Rosalie Thibodeaux persona): tablets move between a plant network and a phone hotspot [SME].

## Acceptance

### REC-30-AC1: ranges mode refuses an outside source and allows an inside one (negative and control)
- **Given** an approved setting `ranges` with `203.0.113.0/24` at Mobile Plant (drafted by Imani Okafor, approved by Lee Park)
- **When** Dana signs from 198.51.100.7, then from 203.0.113.20
- **Then** the first is 403 `signature_device_not_allowed` with a refusal row (mode, reason `outside_ranges`, user, session, record) and no failed attempt counted; the second signs

### REC-30-AC2: registered devices mode and a draft that is not yet in force
- **Given** mode `registered_devices`, a mobile session on an active registry device, one on a revoked device, a browser session, and a draft by one administrator not yet approved
- **When** each signs
- **Then** the active device signs, the revoked device and the browser are refused with their reasons, and the draft has no effect until a second administrator approves

### REC-30-AC3: tenant isolation with a control
- **Given** Alpha's `ranges` setting and Bravo with the setting off, and Nadia Cole of Bravo
- **When** Bravo's signer signs from 198.51.100.7, and Nadia reads or drafts Alpha's setting
- **Then** Bravo's signing is unaffected, and Alpha's setting answers 404 for Nadia; control: with no value set (off, the default) any signing from any address succeeds and no device refusal row exists, and Alpha's signer outside the range is still refused

## Resolution (Run 15 R2)
Resolved in the Run 15 R2 commit on feature/20261129-wrenchwell-run15 (sha in dev_status R2 STOP IDLE); evidence: tests REC30_* in backend/tests/*/Run15 green. Disposition: resolved, not yet live-verified (runtime validation at Gate 4).
