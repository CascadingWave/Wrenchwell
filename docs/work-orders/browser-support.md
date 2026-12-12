# Browser support matrix (MOB-02)

**Status:** Run 3 R1b, published with the release. Sources: Functional Spec Work Orders v1 section 11 (MOB-02), Addendum D16, `docs/scanning-verification.md` (R5b, how scanning works and what was verified on this machine).

**How this matrix was verified.** All verification was on the Windows build machine, by **emulation only**: Chromium desktop, and the Playwright **phone** project (a Pixel 7 device profile: phone viewport, touch and user agent, running on Chromium). Planner screens were also checked at a 768 px width. No real phone, tablet, Mac or iPhone was used. Safari, iOS and Android rows are the stated support policy. They are not tested results, and the real-device checks they need are listed under "Owed" below.

## Supported browsers

The policy is **current major version minus 2** (the current release and the two before it), except iOS Safari, which has a fixed floor.

| Platform | Browser | Minimum supported | Verified here |
|---|---|---|---|
| Desktop (Windows, macOS, Linux) | Chrome | current minus 2 majors | Yes: Chromium through Playwright (desktop project) |
| Desktop | Edge | current minus 2 majors | Chromium engine. Covered by the Chromium runs, not run in Edge itself |
| Desktop | Firefox | current minus 2 majors | No. Owed |
| Desktop (macOS) | Safari | current minus 2 majors | No. Owed (Safari does not run on Windows) |
| iOS / iPadOS | Safari (every iOS browser uses the Safari engine) | **iOS Safari 17+** | No. Owed. The phone layout was checked by emulation only |
| Android | Chrome | current minus 2 majors | Emulated only (Playwright phone project, Pixel 7 profile on Chromium). Real device owed |

Layout rules: technician and public screens work in a single column at 320 CSS px with tap targets of at least 44 px. Key flows have no sideways scroll at 360 px. Planner tables are legible at 768 px, with the status and the primary action visible. Every screen is online only in this release (decision A12).

## Unsupported browsers

`frontend/src/index.html` contains a small inline feature check. It uses feature detection (not the user agent), makes no network call and loads no third-party script. If the browser lacks what the app needs, the page shows a plain notice that lists the minimum versions above and does not start the app, so no data request is made. The page is never left blank.

## Camera scanning per browser

Scanning needs a secure context (https or localhost) and camera permission. A **typed code entry is always on screen**, so every flow works without a camera. On scr-wom-add, the asset picker takes a typed asset code (`GET /work-orders/asset-search`, MOB-02-AC4).

| Browser | Decoder used | QR | Code 128 |
|---|---|---|---|
| Chrome / Edge on Android | `BarcodeDetector` where the browser provides it, otherwise jsQR | camera | camera where `BarcodeDetector` exists, otherwise typed |
| Chrome / Edge on Windows desktop | jsQR (`BarcodeDetector` is absent on Windows, verified in R5b) | camera | typed |
| Chrome on macOS | `BarcodeDetector` where present, otherwise jsQR | camera | as available |
| Safari (macOS, iOS 17+) | jsQR (bundled, no CDN) | camera | typed |
| Firefox | jsQR | camera | typed |
| No camera, camera blocked, or not https | none | typed | typed |

jsQR 1.4.0 (Apache-2.0) is bundled in the app as a lazy chunk and is never loaded from a CDN. It reads QR only.

## Owed real-device checks (not done, stated so nothing is silent)

- Camera scanning on **iOS Safari** (17 and the current version) on a real iPhone: permission prompt, rear camera, QR decode through jsQR, and the typed fallback.
- Camera scanning on **Android Chrome** on a real phone: `BarcodeDetector` presence, QR and Code 128, and the typed fallback.
- **Label printers**: printing the asset labels and badges on the target label printers (sizes, scale, quiet zone) and scanning the printed result with a phone.
- Desktop **Firefox** and **Safari**: one pass of the work order list, detail and add screens.
- The S2 screens at 360 px on a real iOS Safari and a real Android Chrome: no sideways scroll and thumb-reachable primary actions.
