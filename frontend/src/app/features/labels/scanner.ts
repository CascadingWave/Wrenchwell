/**
 * Camera scanning for the phone browser (AST-24, AST-04 S5, PLT-53 badge): the camera through
 * navigator.mediaDevices.getUserMedia, the browser's own BarcodeDetector where present (QR and Code 128), otherwise
 * jsQR (Apache-2.0, bundled from the app's own build, loaded on demand; QR only). No CDN and no network call: frames
 * never leave the device. The typed-code fallback on each screen is always available.
 */

export type CameraState = 'idle' | 'starting' | 'running' | 'denied' | 'unavailable';

/** Why the camera cannot be offered before trying: not a secure context (http), or no camera API at all. */
export function cameraBlocker(win: Window = window): 'insecure' | 'no-api' | null {
  if (!win.isSecureContext) return 'insecure';
  if (!win.navigator?.mediaDevices?.getUserMedia) return 'no-api';
  return null;
}

/** Maps a getUserMedia failure to the screen state: a refusal is 'denied', anything else 'unavailable'. */
export function cameraErrorState(e: unknown): 'denied' | 'unavailable' {
  const name = (e as { name?: string } | null)?.name ?? '';
  return name === 'NotAllowedError' || name === 'SecurityError' || name === 'PermissionDeniedError' ? 'denied' : 'unavailable';
}

type JsQr = (data: Uint8ClampedArray, width: number, height: number, options?: { inversionAttempts?: 'dontInvert' | 'onlyInvert' | 'attemptBoth' | 'invertFirst' }) =>
  { data: string } | null;

let jsQrModule: Promise<JsQr> | null = null;

/** The bundled jsQR decoder (lazy chunk of this app; never fetched from elsewhere). */
export function loadJsQr(): Promise<JsQr> {
  jsQrModule ??= import('jsqr').then((m) => ((m as unknown as { default?: JsQr }).default ?? (m as unknown as JsQr)));
  return jsQrModule;
}

/** Decodes one RGBA frame with jsQR (the fallback decode path; unit-tested with fixture images). */
export async function decodeFrame(data: Uint8ClampedArray, width: number, height: number): Promise<string | null> {
  const jsQR = await loadJsQr();
  return jsQR(data, width, height, { inversionAttempts: 'attemptBoth' })?.data ?? null;
}

interface DetectorLike {
  detect(source: CanvasImageSource): Promise<{ rawValue: string }[]>;
}

interface DetectorCtor {
  new (options?: { formats: string[] }): DetectorLike;
  getSupportedFormats?: () => Promise<string[]>;
}

/** The native BarcodeDetector for QR and Code 128 where the browser has one, else null (then jsQR reads QR). */
export async function nativeDetector(win: Window = window): Promise<DetectorLike | null> {
  const ctor = (win as unknown as { BarcodeDetector?: DetectorCtor }).BarcodeDetector;
  if (!ctor) return null;
  try {
    const supported = (await ctor.getSupportedFormats?.()) ?? ['qr_code'];
    const formats = ['qr_code', 'code_128'].filter((f) => supported.includes(f));
    return formats.length ? new ctor({ formats }) : null;
  } catch {
    return null;
  }
}

/** One camera session on a video element: start, decode until a code is read, torch where supported, stop. */
export class CodeScanner {
  private stream: MediaStream | null = null;
  private timer: ReturnType<typeof setInterval> | null = null;
  private busy = false;
  torchSupported = false;

  async start(video: HTMLVideoElement, onCode: (text: string) => void): Promise<void> {
    this.stop();
    this.stream = await navigator.mediaDevices.getUserMedia({ video: { facingMode: { ideal: 'environment' } }, audio: false });
    video.srcObject = this.stream;
    video.setAttribute('playsinline', 'true');
    video.muted = true;
    await video.play();
    const track = this.stream.getVideoTracks()[0];
    const caps = (track?.getCapabilities?.() ?? {}) as { torch?: boolean };
    this.torchSupported = !!caps.torch;
    const detector = await nativeDetector();
    const canvas = document.createElement('canvas');
    this.timer = setInterval(async () => {
      if (this.busy || !this.stream || video.readyState < 2) return;
      this.busy = true;
      try {
        let text: string | null = null;
        if (detector) {
          text = (await detector.detect(video))[0]?.rawValue ?? null;
        } else {
          const w = video.videoWidth;
          const h = video.videoHeight;
          if (w && h) {
            canvas.width = w;
            canvas.height = h;
            const ctx = canvas.getContext('2d', { willReadFrequently: true });
            ctx?.drawImage(video, 0, 0, w, h);
            const frame = ctx?.getImageData(0, 0, w, h);
            if (frame) text = await decodeFrame(frame.data, w, h);
          }
        }

        if (text) {
          this.stop();
          onCode(text);
        }
      } catch {
        // a frame that cannot be read is skipped; the next one is tried
      } finally {
        this.busy = false;
      }
    }, 250);
  }

  async torch(on: boolean): Promise<void> {
    const track = this.stream?.getVideoTracks()[0];
    if (!track || !this.torchSupported) return;
    await track.applyConstraints({ advanced: [{ torch: on } as MediaTrackConstraintSet] });
  }

  stop(): void {
    if (this.timer) clearInterval(this.timer);
    this.timer = null;
    this.stream?.getTracks().forEach((t) => t.stop());
    this.stream = null;
  }
}
