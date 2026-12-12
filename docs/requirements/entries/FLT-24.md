---
id: FLT-24
title: "Driver sign-in, vehicle QR and PIN re-authentication on a shared device"
module: "Pack B Fleet (FLT)"
priority: Must
phase: run13
slice: "F4"
round: "R2"
status: Resolved
source: "F4 file row FLT-24 (F4-D); grounding G2 (FLT-24, P2, P3, P4); FG8"
tag: PARTIAL
decisions: ["FLD7", "Addendum FL8", "Addendum FL13", "PEN-31", "PLT-53", "Run 12 S27"]
owner-overlap: "FLT-23, FLT-30, FLT-31, FLT-57 (R1, role templates and verbs), PLT-53 (badge, PIN), PEN-31 (Operator matrix), PEN-53 (hold status), MOB-12"
screens: ["Vehicle start landing (new thin web screen, driver)"]
components: []
---

# FLT-24 - Driver sign-in, vehicle QR and PIN re-authentication

## Requirement

**Driver sign-in and vehicle QR.** A driver signs in with the operator and driver role (PLT-53: QR plus PIN, limited actions) on a personal or shared device in the web app (1a; no dependency on the native app). Scanning the vehicle's QR label (AST-24) opens a new DVIR with the vehicle filled in. The role can start a DVIR, view the vehicle's hold status, view the last DVIR and its certification, and acknowledge it (FLT-31); nothing more. On a shared device each signature re-authenticates with the driver's own PIN (WOM-25). Tap and field targets are to be set with a real driver; Rosalie's lens: as few as the routine closeout target (PD16).

Priority (F4 file): Must (Pack-1)

Source (F4 file): REG [V] 396.11(a)(2)(ii); CORE PLT-53, AST-24, WOM-25, MOB-12, MOB-24; PR03 1.5; SME:RT, TB

Open question (F4 file): Tap target to be set with a driver

## Grounding

Tag: PARTIAL. REUSE: badge sign-in, PIN, lockout, idle timeout, QR scan, `/scan/resolve`, hold status reader (PEN-53), the own-PIN verifier. NET-NEW: the web start landing, the Operator's access to DVIR through guarded fleet routes, PIN re-authentication on the pack-record signature path, the "who to call" text.

- Badge: eligibility Operator role only (`BadgeService.cs:335,342-344`); idle `badge.idle_minutes` (`BadgeService.cs:234`, seed 5, `system-seed.json:465`); lockout `badge.lockout_minutes` (`BadgeService.cs:298`, seed 1440, `system-seed.json:466`); web `/badge` (`labels.routes.ts:24`); device sign-in `MobileEndpoints.cs:31`.
- QR: `/a/:code` and `/assets/scan` (`labels.routes.ts:12-21`); `GET /scan/resolve` returns status, `holds[]`, `outOfServiceReason`, `asOf` (`LabelService.cs:224-230`; `LabelContracts.cs:66-68`).
- Own-PIN verifier `ISignatureStepUp.VerifyPinAsync` (`SignatureStepUpContracts.cs`); shared-device rule `SignaturePolicy` (`SignatureContracts.cs:80-96`, `DeviceClass` `:98`); policy view advertises PIN (`RecordSigning.cs:522`).
- Operator baseline: `assets.view`, `meters.view/create`, `requests.view/create`, `comments.view`, `checklists.execute` (`TenantProvisioning.cs:76-78`); `pack_records.create/sign` are Administrator only (`TenantProvisioning.cs:38,57`).
- Pre-use is the pattern for a `checklists.execute` route with an internal service path (`InspectionEndpoints.cs:49`; `IOutOfServiceService.SetByCheckAsync`, `EquipmentR12Contracts.cs:44`).

Findings:
- F4-FLT-24-a: "supervisor reset (PLT-53)" and Rosalie edge case 5: the PIN reset route is `Requires(Areas.Users, Actions.Administer)` (`LabelEndpoints.cs:54-55`), Administrator only; the baseline Supervisor holds `users.view` (`TenantProvisioning.cs:40`). Default lock is 24 h (`system-seed.json:466`), not short. Ruling FL8: reset stays Administrator (ruling for Owner).
- F4-FLT-24-b: "web app, no dependency on the native app": the Operator has no usable web pre-use or DVIR screen (`scheduling.routes.ts:49` needs `scheduling.view`); the web screen is net-new.
- F4-FLT-24-c: "start DVIR, view hold status, view last DVIR and certification, acknowledge" are verbs the Operator lacks (`pack_records.view/create`, no acknowledge path for a report).
- F4-FLT-24-d: "each signature re-authenticates with the driver's own PIN (WOM-25)": true for WOM-25 only; pack records take no PIN (G2 P3), so FL8 adds it to the pack-record sign path.

## Design

- Ruling FL8 (RS: identity, roles): the Operator and Driver role stays the baseline and badge sign-in keeps working; NO grant of `pack_records.create` or `pack_records.sign` to the Operator, and no role template goes to a driver. Instead, these routes are guarded `checklists.execute` at the vehicle's site and call internal service paths (as pre-use does):
  - `GET /fleet/dvir/start/{assetId}` returns vehicle display name, class, site, hold list (reason, started, who to call), last DVIR summary and its certification state, `reviewRequired` for the caller, the no-defect setting, the late margin and the group list (data). It is the data source of the QR landing: `/a/:code` shows a "Start a report" action when the asset class has a Fleet DVIR layout (data, `asset_classes`/layout `applies_to_class`).
  - `POST /fleet/dvir` (FLT-23), `GET /fleet/dvir/mine` (FLT-33), `GET /fleet/dvir/{id}` limited view (own report, or the vehicle's last report), `POST /fleet/dvir/{id}/reviews` (FLT-31).
  - Existing `GET /assets/{id}/hold-status` (`assets.view`, PEN-53) stays the cached status read.
  - The internal path is the only caller of the create-without-`pack_records.create` entry; a structural test proves `FleetDriverService` is its sole caller, that every `/fleet/dvir` driver route is marked `checklists.execute`, and that no route accepts a user id from the body.
- PIN re-authentication ceremony (additive, generic): `SignPackRecord.Pin` (optional) and `RecordSigning.cs:115` passes it to `SigningCeremonyRequest`; the verifier is `ISignatureStepUp.VerifyPinAsync` (the signer's own badge PIN, never a role PIN). On a shared device (`SignaturePolicy.DeviceClass`) every signature requires the signer's own PIN again: the PIN is never cached between signatures. PIN accepted only for slots whose data says `allow_pin`, only for a badge session user, only at simple level. Wrong PIN counts toward the badge lockout; the lockout message is the badge one. PIN reset stays Administrator (`users.administer`); the screen text says "Ask an administrator to reset your PIN" (a supervisor reset is NOT granted; ruling for Owner, counsel and fleet person to confirm).
- Scope of the role through these routes: start a report, read hold status, read the last report with its certification, acknowledge it (FLT-31), list own reports of the day (FLT-33); nothing else. The vehicle must be visible to the driver at the site and the pack in force there (`IPackActivityGuard`); otherwise 404 with the unknown-id body.
- Tap and field targets: not set here (owed with a real driver); the form has one confirm action; no tap counts are asserted.
- Audit: existing `records.signature.signed` (method pin), `records.signature.refused`, badge events as built; no new event. RS: identity, roles, signatures.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Rosalie Thibodeaux [SME]: eight drivers on one yard tablet: each signature asks for that driver's own PIN, and a Monday 5 a.m. lockout must have a named person who can reset it; the screen must say who [INF].
- Walter Fontaine [SME]: do not widen the Operator role to fit one screen; a narrow route is easier to defend than a broad grant [INF].

## Acceptance

### FLT-24-AC1: scan opens a report for that vehicle (source acceptance)
- **Given** Jamal Reyes signed in by badge (Operator and Driver only) on his own phone, vehicle T-114 at Depot North with a Fleet DVIR layout
- **When** on 2027-03-08 at 06:10 America/Chicago he scans T-114's QR label and taps "Start a report"
- **Then** `GET /fleet/dvir/start/{T-114}` answers 200 with the vehicle name, the group list, no hold and the last report summary, and the form opens with T-114 filled in

### FLT-24-AC2: shared device re-authenticates every signature
- **Given** a shared tablet signed in by badge as Jamal, and a second driver Amara Okafor on the same tablet after Jamal's idle timeout
- **When** Jamal signs report 1 with PIN 4821 and then, without leaving, signs report 2 for another vehicle with no PIN
- **Then** report 1 is signed, report 2 is refused 403 `pin_required` and writes nothing, and Amara's signature on a report requires Amara's own PIN (Jamal's PIN for her report is refused)

### FLT-24-AC3: the role cannot do more than the listed actions (negative)
- **Given** Jamal as Operator and Driver
- **When** he calls `POST /pack-records` for type `fleet_dvir`, `POST /pack-records/{id}/sign`, `POST /holds/{id}/clear` and `POST /fleet/dvir/{id}/certifications`
- **Then** each answers 403 and writes no row; the same calls through `/fleet/dvir` for the actions of the role succeed

### FLT-24-AC4: PIN lockout and reset by administrator only
- **Given** `badge.lockout_minutes` 1440 and Jamal entering a wrong PIN on a report until the badge lockout triggers
- **When** the shift supervisor Sofia Lindqvist (baseline Supervisor) calls the PIN reset route and then administrator Harriet Boyd calls it
- **Then** Sofia gets 403 and the lock stays, Harriet's reset succeeds and is audited as built, and the start screen text for a locked driver says to ask an administrator

### FLT-24-AC5: tenant and site isolation with negative control
- **Given** a vehicle T-114 of Alpha at Depot North and a badge driver of organization Bravo, and an Alpha driver whose `checklists.execute` is at Depot South only
- **When** each calls `GET /fleet/dvir/start/{T-114}`
- **Then** both get 404 with the unknown-id body and no row or vehicle name; negative control NC1 (Jamal at Depot North, 200) and NC2 (Jamal scans T-114 and posts, 201)

### FLT-24-AC6: pack off means no entry point
- **Given** the Fleet pack switched off at Depot North with an existing signed report kept
- **When** Jamal calls `GET /fleet/dvir/start/{T-114}` and `POST /fleet/dvir`
- **Then** both answer 404 (same body as an unknown type), and the existing report stays readable by a person with `pack_records.view`

## Deferred

- Native (phone app) screens: the client half is a later run (S28 limits; no new native screen in Run 13). The tap-count target and real-device behaviour (gloves, bright light, shared tablet idle length) are owed human checks with a real driver.
