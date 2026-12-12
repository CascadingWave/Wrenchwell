# Building the Wrenchwell technician app (iOS and Android)

**For:** whoever builds the app for a licensee (CascadingWave on request, or the licensee's own mobile team).
**Requirement:** MOB-27 (PARTIAL by ruling D24 and R8-62): this page and `mobile/eas.json` are the deliverable.
Store submission and a live iOS build are not part of Run 8 (MR8-31, Deferred). Nothing in the repository submits to
a store or calls an Apple or Google account.

The app lives in `mobile/` (Expo SDK 58, React Native 0.88, its own `package.json`). It is built with EAS Build, the
Expo cloud build service, or locally with the platform tools. iOS cannot be built on a Windows machine; the cloud path
below is the documented route.

## 1. What the repository holds and what it never holds

| In the repository | Never in the repository |
|---|---|
| `mobile/eas.json`: the three build profiles below | an Expo account name, EAS project id or access token |
| `mobile/app.json`: name, `wrenchwell` link scheme, default identifiers | an Apple ID, team id, App Store Connect key or certificate |
| this page | a Google Play service account key or upload keystore |

The EAS project id (written by `eas init` as `expo.extra.eas.projectId`), the Apple and Google credentials and the
signing keys belong to whoever builds the app. Keep them in the EAS account (EAS manages signing credentials) or in
the builder's own secret store, and do not commit them. If `eas init` adds a project id to `app.json` on a build
machine, keep that change on the build machine.

## 2. Build-time configuration

The app reads its configuration when it is built. Expo puts any `EXPO_PUBLIC_*` value into the app bundle at build
time, so these values are not secret and must never hold a secret.

| Key | Where it is read | What it does | If unset |
|---|---|---|---|
| `EXPO_PUBLIC_API_BASE` | `mobile/src/auth/session.ts` (`resolveApiBase`) | the licensee's server address, for example `https://cmms.example.com` (the address in `WW_PUBLIC_URL`, see [mobile-reachability.md](mobile-reachability.md)) | A development build falls back to `http://127.0.0.1:5422`, the developer stack. A release build has NO fallback (Run 17 R3, FX17-21, F1910): without the key it shows only "This build has no server address. The organization that installs the app sets it when it builds the app." and sends nothing; with an address that is not `https://` it shows only "This build needs an https server address" (MOB-29, R8-49). There is no server address field in the app (a person cannot be led to point it at another server). |
| `EXPO_PUBLIC_APP_VERSION` | `mobile/src/auth/session.ts` (request context) | the version sent in `X-App-Version`, which the server's minimum-version gate compares (MOB-29) | `0.1.0` |
| `EXPO_PUBLIC_APP_BUILD` | `mobile/src/device/report.ts` | the build label the app reports to the device registry (MOB-23) | the app version |
| `ios.bundleIdentifier`, `android.package` in `mobile/app.json` | Expo config | the app identifier on the phone and in the stores | `com.wrenchwell.technician.dev` (ruling R8-55). The production identifier is licensee configuration (DE8c): change it in `app.json` on the build machine before a production build. |
| `expo.version` in `mobile/app.json` | Expo config (`appVersionSource: local` in `eas.json`) | the store version string | `1.0.0` |

The push provider is not a build-time setting: it comes from the organization's server configuration after a second
administrator approves it (`EXPO_PUBLIC_PUSH_PROVIDER` is ignored, K8-63). The web export of the app needs no
`EXPO_PUBLIC_API_BASE`; it is served from the same address as the API.

Set the keys either in the shell that runs `eas build` (`EXPO_PUBLIC_API_BASE=https://cmms.example.com eas build ...`)
or as EAS environment variables for the profile (`eas env:create --environment preview --name EXPO_PUBLIC_API_BASE
--value https://cmms.example.com --visibility plaintext`). Each licensee's app is built against that licensee's own
https endpoint.

## 3. The build profiles (`mobile/eas.json`)

| Profile | Use | Distribution | Android output | iOS configuration |
|---|---|---|---|---|
| `development` | a debug build for the developer stack; plain `http://` to a local API is allowed | internal | APK (`assembleDebug`) | Debug |
| `preview` | a release build for testing on real phones before any store; needs an `https://` API base | internal (ad hoc for iOS, APK for Android) | APK | Release |
| `production` | the build a store or the licensee's device management receives; needs an `https://` API base and the production identifier | store | app bundle (AAB) | Release |

`eas.json` has no `submit` section on purpose (MOB-27-AC3).

## 4. iOS: cloud build

Prerequisites:

- An Apple Developer Program membership. One exists (DE8a); the owner signs in during the build, the repository holds
  nothing of it.
- An Expo account and the EAS CLI on the build machine (`npm install -g eas-cli`), with `npm ci` run in `mobile/`.
- For `preview` (ad hoc) builds, the test iPhones' device ids registered with Apple (`eas device:create` walks the
  tester through it).

Steps, from `mobile/`:

1. `eas login` (the builder's own account).
2. `eas init` once per build machine, to link the project (the project id stays on the build machine, section 1).
3. For `preview` and `production`, set `EXPO_PUBLIC_API_BASE` to the licensee's https address (section 2); for
   `production`, set the licensee's bundle identifier in `app.json`.
4. `eas build --platform ios --profile preview` (or `development`, or `production`). EAS asks for the Apple account
   and creates or reuses the signing certificate and provisioning profile in the EAS account.
5. Install the result: for `preview`, open the link EAS prints on a registered iPhone; for `development`, the same;
   a `production` build is only for store or device-management delivery, which is not done in Run 8.

## 5. Android

Either path produces an installable app.

**EAS cloud:** from `mobile/`, after steps 1 to 3 above, run `eas build --platform android --profile preview` (APK, to
install directly) or `--profile production` (AAB, for a store or the licensee's device management). EAS generates and
keeps the upload keystore in the EAS account unless the builder supplies one.

**Local Gradle build** on a machine with the Android SDK and a JDK: from `mobile/`, run `npx expo prebuild --platform
android` (generates `android/`, which is not committed), set `EXPO_PUBLIC_API_BASE` in the shell, then
`cd android` and `./gradlew assembleRelease` (APK) or `./gradlew bundleRelease` (AAB). The release signing key is the
builder's own and is configured in the builder's Gradle properties, never in the repository. Alternatively
`eas build --platform android --profile preview --local` runs the EAS build steps on that machine.

## 6. Before the first store submission: DE8b

The store seller identity (DE8b) is decided before the FIRST store submission, not now: an organization account if
CascadingWave has a legal entity by then, otherwise an individual account, with the app moved later by app transfer.
How a licensee distributes the app (store listing, the licensee registering the app, or its own device management,
DE8c) is decided with that licensee. Until both are settled no `submit` profile is added and nothing is submitted
(R8-62, MR8-31 Deferred).

## 7. Owed manual device checks

These cannot be proven on the Windows build machine and are listed for the Gate 5 package. Each is done on a real
phone built from the `preview` profile against a licensee-like https endpoint.

1. Install and sign-in on a real iPhone and a real Android phone (MFA included).
2. Biometric unlock (the PIN is always offered; see MOB-19 for what is built).
3. Background sync after the operating system kills the app.
4. Push receipt with a real licensee relay (the live provider is a disabled seam in Run 8, D16).
5. QR scan of printed labels with the camera (the typed fallback is proven).
6. Glove use on the main technician screens.
7. Photo capture on the device, including EXIF removed from the stored file.
8. Cellular reach through the licensee endpoint (mobile data, not Wi-Fi; [mobile-reachability.md](mobile-reachability.md)).
9. An airplane-mode day: a full day's work offline, then one sync.
10. Voice notes on a real device (MOB-13 is Deferred; recorded as owed).
11. A real remote wipe, including a workstation-mode wipe and a two-user workstation switch (MOB-20, MOB-22).
12. Encryption at rest: the local store and photo files cannot be read off the device without the key.
13. The operating system's "when in use" location prompt appears only after the user's tap (MOB-16).
