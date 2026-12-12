# Wrenchwell mobile app: human verification checklist for adopters

Run 17 R3 (FX17-28; FX17-21, FX17-22, F1910). **Statement: the Wrenchwell mobile app was verified by automated tests and simulators only.**
The project runs no real-device tests and publishes nothing to an app store. Before an organization gives the app to its technicians, a person
at that organization runs this checklist on the organization's own build (its own app id, name and icon, and its own server address; see
[mobile-build.md](mobile-build.md)) on the phones the technicians will use. Record the phone model, OS version, app version and the date for
each line; a line that fails is a stop for the rollout until it is fixed or ruled.

The automated evidence behind each line is the mobile jest suite (`cd mobile; npx jest --ci`) and the web target walked by the E2E suite; the
lines below are what those cannot show.

| # | Area | What to do on the phone | What must happen | Automated today | Owed on a real device |
|---|---|---|---|---|---|
| 1 | Server address | Install the organization's release build | The app opens at sign-in against the organization's https server; a build made without `EXPO_PUBLIC_API_BASE` shows "This build has no server address..." and sends nothing | jest (serverAddress.r17, session-r4) | the real build profile |
| 2 | Sign-in | Sign in with password and the authenticator code | Signed in; a wrong code is refused; repeated failures lock as the server rules say (MR8-24) | jest; server contract test | a real server round trip |
| 3 | Offline work | Turn on flight mode; open My day, a work order, record notes, readings, parts with the stepper, a closeout | Everything saves on the phone; the queue counter grows; nothing is lost when the app is closed and reopened | jest (queue, drafts) | flight mode on hardware, app kill |
| 4 | Sync | Turn the network back on | The queue sends in order; refused items go to quarantine with the reason; conflicts show on the Sync screen; nothing is applied twice | jest (engine, quarantine, conflicts) | a real network drop mid-sync |
| 5 | Photo capture | Take a photo on a work order, mark it up, send it | The photo is stored encrypted on the phone and uploaded once when online | jest (photoService, files) | the camera, the encrypted file unreadable outside the app |
| 6 | PIN unlock | Set a PIN; let the app lock; unlock with the PIN | The app locks after the idle time; wrong PINs are counted and lock out | jest (appLock) | the OS app switcher shows a blank screen |
| 7 | Biometric unlock | Turn on biometric unlock; unlock with a fingerprint or face | Unlocks; a newly enrolled fingerprint is treated as the server and the setting say (K8-84 accepts any enrolled finger) | jest (mocked) | fingerprint re-enrolment, face unlock |
| 8 | Push | Ask an administrator to configure a push provider on the server (second administrator approves); trigger an assignment | The phone shows the notification; a tap opens the work order | jest (registration, router; noProvider.r17) | a real push delivery and tap |
| 9 | Without push | With no push provider configured | The app asks for no notification permission and registers nothing; notices appear in the in-app inbox, by email and on the next sync | jest (noProvider.r17) | none beyond line 8 |
| 10 | Scan | Scan an asset label QR code with the camera | The asset opens; an unknown code says so | jest (scan) | the camera on the labels you print |
| 11 | Storage limits | Fill the phone storage close to full; download documents | The app warns and keeps working; nothing half-saved | jest (download branches) | real storage pressure |

**Push, what it needs.** The server that ships with Wrenchwell registers only a fake push provider (no network call), so no real push
is delivered until the organization configures one: an Expo push access or FCM and APNs credentials of the organization's own app id,
approved by a second administrator. Everything else works without push (line 9).

**Encryption.** The local database uses SQLCipher and stored files are encrypted; that the data is unreadable outside the app on a
real phone is owed (line 5 and the device-owed items of the Run 8 audit K8-85).
