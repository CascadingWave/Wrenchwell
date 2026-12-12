# Scanning verification (AST-24, AST-04 S5, PLT-53 badge scan)

Round R5b, 2026-10-31. States exactly what was verified on this Windows build machine and what was not. No phone camera
or physical device was available; nothing below is a claim about a real device.

## How scanning works

- Camera: `navigator.mediaDevices.getUserMedia` (rear camera preferred), only in a secure context (https or localhost).
- Decoder: the browser's own `BarcodeDetector` (QR and Code 128) where present; otherwise **jsQR 1.4.0** (Apache-2.0)
  bundled in the app as a lazy chunk (`jsQR`, about 27 kB transferred), never loaded from a CDN. jsQR reads QR only, so
  Code 128 labels are read by camera only where `BarcodeDetector` exists; everywhere else the printed human-readable code
  is typed.
- The typed-code field is always on screen (scan and badge screens). Camera denied, no camera, or a page not on https
  shows the reason and the typed field opens the same asset (AST-24 S4, PLT-53 AC9).
- A label QR encodes the asset's permanent short code, as `{Labels:PublicBaseUrl or Notifications:PublicBaseUrl}/a/{code}`
  when the installation's own address is configured (so a phone camera app opens the asset), otherwise the bare short
  code. A badge QR encodes `WWB:` plus the 20-character opaque badge code.

## Verified (automated, repeatable)

| What | How | Result |
|---|---|---|
| Server QR generation (QRCoder) | Unit tests `LabelAndBadgeRulesTests`: symbol size 21+4k, finder patterns, quiet zone per format | pass |
| Code 128 encoder (own code) | Unit tests: 107-symbol table well-formed (11 modules, even bar sum), start B, modulo-103 check, stop, unencodable text refused | pass |
| jsQR decode path with fixture images | Vitest `labels.spec.ts`: three QR module matrices produced by the server's `CodeRenderer.QrModules` (`A00042` at Q; `https://cmms.example.test/a/A00042` at M; a badge payload at Q) rendered to RGBA frames and decoded by the bundled jsQR; a blank frame decodes to nothing | 3 of 3 decoded exactly; blank frame null |
| Camera to canvas to jsQR in a real browser engine | Headless Chromium 156.0.8078.4 (Playwright 1.64.1) on Windows 11 with Chromium's fake camera (`--use-fake-device-for-media-stream --use-file-for-fake-video-capture`) fed a Y4M video of each fixture QR; page on an intercepted https origin (no network); getUserMedia, draw to canvas, jsQR | 3 of 3 decoded exactly (`dev_scratch/r5b/logs/scan_probes.log`) |
| BarcodeDetector availability | Same headless Chromium, https origin | **absent** on Windows (`'BarcodeDetector' in window` = false); secure context true, getUserMedia present. So on Windows desktop Chromium the jsQR fallback is the path. |
| BarcodeDetector selection logic | Vitest: with a stub `BarcodeDetector` reporting qr_code, code_128 and ean_13 the app asks for qr_code and code_128 only; without one it returns null (fallback) | pass |
| Camera-state mapping | Vitest: http page gives "insecure", no camera API gives "no-api"; NotAllowedError maps to the "camera blocked" state, other errors to "not available" | pass |
| Typed-code fallback and resolve | Vitest (scan and badge screens, jsdom is not a secure context so the reason banner shows) and API integration tests (short code, label URL, current tag, old tag, other organization 404) | pass |

## Not verified (owed; manual gate)

- **Any physical device**: no iPhone, iPad, Android phone or tablet camera was used. Real-device scanning of printed
  labels (focus, glare, label size, distance, low light, torch) is not verified.
- **Safari / WebKit on iOS and iPadOS**, **Chrome on Android**, **Samsung Internet**, **Firefox for Android**: not run.
  Whether `BarcodeDetector` is present on those platforms is not verified here (it was only probed in Windows headless Chromium).
- **Torch control**: the `torch` constraint is only offered when the camera track reports it; not exercised (fake camera has no torch).
- **Code 128 by camera**: only possible where `BarcodeDetector` exists; not verified on any platform.
- **Printed output**: no label was printed on paper or on a label printer; sheet alignment against real stock (A4 2 x 7,
  Letter 2 x 5) and ZPL on a real printer are not verified. The alignment test page exists for that check.
- **Phone camera app opening a label URL** (scan before sign-in returns to the asset, AST-24 S6): covered by the route
  guard and its unit behaviour, not by a real phone.
- **Installation over TLS**: camera access needs https; the licensee's TLS setup (open question in AST-24) is not verified.

The real-device scan matrix (AST-24 and AST-04 test notes, "manual: real-device scan matrix") remains a manual gate for
the Orchestrator.
