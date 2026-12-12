# Building the Wrenchwell technician app for your installation (adopter guide)

**For:** an adopter who runs Wrenchwell on their own server (compose, Azure or AWS kit) and wants the technician app on their own phones. **Run 18 (workstream F; Run 17 plan section 2b items 1 to 8).** This page is the path through the existing mobile pages; it does not repeat them: the build reference is [mobile-build.md](mobile-build.md), the network and push rules are [mobile-reachability.md](mobile-reachability.md), and the human checks are [mobile-verification-checklist.md](mobile-verification-checklist.md).

**What the project verified, plainly:** the app was verified by **automated tests and simulators only** (unit tests, a real-server contract check against a fresh database, the web target in a browser). **There were no real-device tests and there is no app store publishing**: no build was installed on a real phone by the project, nothing was submitted to Apple or Google, and the repository holds no Apple, Google or Expo account, project id, certificate or key. Those are yours.

## 1. Prerequisites
- Your Wrenchwell server reachable by the phones over **https** with a certificate the phones trust (a release build refuses plain http; mobile-reachability.md section 2).
- Node.js and npm, then `npm ci` in `mobile/` (Expo SDK, React Native; versions in `mobile/package.json`).
- For **EAS** (Expo's cloud build): your own Expo account and the EAS CLI (`npm install -g eas-cli`).
- For **iOS**: your own Apple Developer Program membership; iOS builds need EAS or a Mac (not Windows).
- For a **local Android** build: the Android SDK and a JDK.

## 2. Building (EAS or local)
Three profiles live in `mobile/eas.json`: `development` (debug, local developer stack), `preview` (release build for test phones, needs an https server) and `production` (store or device-management build, needs your production app id). There is deliberately no `submit` profile.
- **EAS cloud:** from `mobile/`: `eas login` (your account), `eas init` (once per build machine; the project id stays on that machine, never committed), set the server address (section 4), then `eas build --platform android --profile preview` or `--platform ios --profile preview`.
- **Local Android:** `npx expo prebuild --platform android`, set the server address in the shell, then `./gradlew assembleRelease` (APK) or `bundleRelease` (AAB) in `android/`, with your own signing key in your Gradle properties; or `eas build --platform android --profile preview --local`.
Details and the exact commands: [mobile-build.md](mobile-build.md) sections 3 to 5.

## 3. Install on a test device
- Android `preview`: install the APK from the EAS link or copy it to the phone (allow installs from that source).
- iOS `preview`: register the test iPhones first (`eas device:create`), then open the EAS link on the registered phone.
- Sign in with a technician account of your organization; MFA works as on the web.

## 4. The server address (build time, no runtime field)
The app talks to the server address baked in at build time (there is no runtime field): **`EXPO_PUBLIC_API_BASE`**, for example `https://cmms.example.com` (your `WW_PUBLIC_URL`). Set it in the shell that runs the build or as an EAS environment variable of the profile. A release build without it shows "server address not set"; there is **no field in the app to type another address** (ruling F1910: a user cannot be led to point the app at another server). Build once per installation. It is not a secret and must never hold one.

## 5. Your app id, name and icon
- The **development id `com.wrenchwell.technician.dev` stays** for every non-production build (so a test build never replaces a store app).
- For `production`, set **your own** application id: `ios.bundleIdentifier` and `android.package` (mobile/app.config.ts applies the production id only for the production profile; change it to yours).
- Name and icon: `expo.name` ("Wrenchwell Technician") and the images under `mobile/assets/images` referenced by `mobile/app.json`; replace them with yours (keep the sizes).
- Keep `android.allowBackup` false (the app config enforces it).

## 6. Accounts, signing and store submission are yours
They are the adopter's, not the project's.
Your Expo account, Apple Developer membership and Google Play developer account; your signing certificates, provisioning profiles and Android upload keystore (EAS can keep them in your EAS account); your store listings or your device management (MDM) delivery. None of it is in the repository and the project never submitted anything. Decide your distribution (store listing, a private store, or MDM) before the first production build.

## 7. Push notifications
- **What push needs:** an administrator proposes a push provider and a **second** administrator approves it (Admin, Mobile settings, Push settings); you hold the provider credential; the phone gets its token from its own operating system. The shipped server has only the fake provider wired (Run 17 FX17-22): a live provider is configuration you complete and verify.
- **What works without push:** everything: work orders, steps, readings, photos, signatures and sync all work; the technician simply sees new assignments when the app syncs or is opened instead of a notification. See [mobile-reachability.md](mobile-reachability.md) section 4.

## 8. Human verification checklist
Before you roll the app out, a person walks [mobile-verification-checklist.md](mobile-verification-checklist.md) on real phones built from the `preview` profile against your https server: install and sign-in (with MFA), biometric unlock and PIN, background sync after the system kills the app, push with your provider (if you turned it on), label scanning with the camera, glove use. These are owed to you as the adopter; the project could not do them (no real-device tests).
