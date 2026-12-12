// Run 8 WIRING ROUND W3 (QA Engineer, tests first, RED): helpers for the w3-photos*.spec.ts files (K8-85 item 3, MOB-11,
// MR8-19-AC1, MOB-24-R8-AC3). Every hop after sign-in is a TAP on the real screens (W2 shell, K8-89); the administrator's
// API (web 4430 cookie session) is used only for set-up and for the server truth.
//
// The PHOTOS contract (design/ui-spec/scr-mob-camera.html + scr-mob-markup.html are the sole UI source; labels exact):
//   scr-mob-camera "Photos on the job": h1 "Photos" + <small> order number (mm-head) -> heading /^Photos\b.*WO-nnnnnn/;
//     one thumbnail per photo (mockup <span class="mm-photo">) -> testID ww-photo-thumb, tappable (opens Mark up, K8-89 (5));
//     summary card "N photos" with chips "N uploaded" / "N waiting"; button "Upload queue"; bottom bar "Take photo" and
//     "From library" (mm-bar). The 11th photo is refused with "Up to 10 photos per record" (MOB-11-AC1).
//   scr-mob-camera "Upload queue": h1 "Upload queue"; per item "uploading NN%", "Waiting for connection",
//     "Failed: tap to retry" + button "Retry"; hint "Photos upload in the background and never block Close out."
//   scr-mob-camera "Capture": h1 "Take photo"; camera view; bar "Done" and "Take photo" (the shutter).
//   scr-mob-markup: h1 "Mark up" + order number; the photo area testID ww-markup-canvas; tools "Pen", "Arrow", "Text",
//     "Undo"; the label field testID ww-markup-label (accessible name "Label", <= 80 characters); bar "Cancel", "Save".
//   Server: POST /api/v1/work-orders/{id}/attachments multipart: part "file" (JPEG/PNG) + field "clientFileId" (UUID v7);
//     a repeat with the same clientFileId answers 200 + "Idempotent-Replayed: true" and the SAME attachment (MR8-10).
//     GET /api/v1/work-orders/{id}/attachments -> {items:[{id,fileName,contentType,sizeBytes,photo,held,previewable}]}
//     (clientFileId is NOT in the view); GET .../attachments/{aid}/content -> the stored bytes (metadata stripped, never
//     re-encoded by the server, so the pixel size is the device's).
import { expect, type Browser, type BrowserContext, type Page } from '@playwright/test';
import { WebBase, items, type Api } from './support-w1';
import { heading, openOrderFromMyDayAsync, tapAsync, vis } from './support-w2';

export type Attachment = { id: string; fileName: string; contentType: string; sizeBytes: number; photo: boolean; held: boolean; previewable: boolean };

// ------------------------------------------------------------------------------------------------ synthetic images

/**
 * A synthetic image made by a canvas in a scratch page (never a real person's photo). `noise` fills it with random
 * pixels so a JPEG stays large (the 4032x3024 / ~6 MB case of MOB-11-AC1); otherwise a flat `fill` colour.
 */
export async function syntheticImageAsync(browser: Browser, o: { width: number; height: number; type?: 'image/jpeg' | 'image/png'; quality?: number; noise?: boolean; fill?: string }): Promise<Buffer> {
  const ctx = await browser.newContext();
  try {
    const p = await ctx.newPage();
    const b64 = await p.evaluate(async ({ width, height, type, quality, noise, fill }) => {
      const c = document.createElement('canvas');
      c.width = width; c.height = height;
      const g = c.getContext('2d')!;
      g.fillStyle = fill; g.fillRect(0, 0, width, height);
      if (noise) {
        const rows = 64;
        for (let y = 0; y < height; y += rows) {
          const h = Math.min(rows, height - y);
          const img = g.createImageData(width, h);
          const d = img.data;
          for (let i = 0; i < d.length; i += 4) { d[i] = Math.random() * 255; d[i + 1] = Math.random() * 255; d[i + 2] = Math.random() * 255; d[i + 3] = 255; }
          g.putImageData(img, 0, y);
        }
      }
      const blob: Blob = await new Promise(r => c.toBlob(b => r(b!), type, quality));
      const bytes = new Uint8Array(await blob.arrayBuffer());
      let s = '';
      for (let i = 0; i < bytes.length; i += 0x8000) s += String.fromCharCode(...bytes.subarray(i, i + 0x8000));
      return btoa(s);
    }, { width: o.width, height: o.height, type: o.type ?? 'image/jpeg', quality: o.quality ?? 0.95, noise: o.noise ?? false, fill: o.fill ?? '#808080' });
    return Buffer.from(b64, 'base64');
  } finally {
    await ctx.close();
  }
}

/** Width and height from a JPEG's SOF marker (or a PNG's IHDR); null when neither parses. */
export function imageSize(buf: Buffer): { width: number; height: number } | null {
  if (buf.length > 24 && buf.readUInt32BE(0) === 0x89504e47) return { width: buf.readUInt32BE(16), height: buf.readUInt32BE(20) };
  if (buf[0] !== 0xff || buf[1] !== 0xd8) return null;
  let i = 2;
  while (i + 9 < buf.length) {
    if (buf[i] !== 0xff) { i += 1; continue; }
    const marker = buf[i + 1];
    if (marker === 0xd8 || (marker >= 0xd0 && marker <= 0xd7) || marker === 0x01 || marker === 0xff) { i += 2; continue; }
    const len = buf.readUInt16BE(i + 2);
    if (marker >= 0xc0 && marker <= 0xcf && marker !== 0xc4 && marker !== 0xc8 && marker !== 0xcc) {
      return { height: buf.readUInt16BE(i + 5), width: buf.readUInt16BE(i + 7) };
    }
    i += 2 + len;
  }
  return null;
}

/** Decodes the image in a scratch page and counts the pixels near the markup red #D11A2A (media/markup MarkupColours[0]). */
export async function markupRedPixelsAsync(browser: Browser, buf: Buffer, contentType: string): Promise<{ red: number; total: number }> {
  const ctx = await browser.newContext();
  try {
    const p = await ctx.newPage();
    return await p.evaluate(async ({ b64, type }) => {
      const img = new Image();
      img.src = `data:${type};base64,${b64}`;
      await img.decode();
      const c = document.createElement('canvas');
      c.width = img.naturalWidth; c.height = img.naturalHeight;
      const g = c.getContext('2d')!;
      g.drawImage(img, 0, 0);
      const d = g.getImageData(0, 0, c.width, c.height).data;
      let red = 0;
      for (let i = 0; i < d.length; i += 4) if (d[i] > 150 && d[i + 1] < 90 && d[i + 2] < 100) red += 1;
      return { red, total: d.length / 4 };
    }, { b64: buf.toString('base64'), type: contentType });
  } finally {
    await ctx.close();
  }
}

// ------------------------------------------------------------------------------------------------ the phone (taps only)

/** From My day: the order's row -> detail -> "Photos" -> scr-mob-camera "Photos on the job" for THIS order. */
export async function openPhotosFromMyDayAsync(page: Page, orderNumber: string): Promise<void> {
  await openOrderFromMyDayAsync(page, orderNumber);
  await tapAsync(page, 'Photos', 'scr-mob-wo-detail row "Photos"');
  await expectPhotosAsync(page, orderNumber);
}

export async function expectPhotosAsync(page: Page, orderNumber: string): Promise<void> {
  // mockup mm-head: <h1>Photos<small>WO-001284</small></h1> - the screen names the ORDER it holds photos for
  // (audit: wo/[id].tsx pushes ?recordId= while camera.tsx reads id -> "Photos for undefined")
  await expect(heading(page, new RegExp(`^Photos\\b.*\\b${orderNumber}\\b`)),
    `scr-mob-camera heading "Photos" with the order number ${orderNumber}`).toBeVisible({ timeout: 20_000 });
}

export function thumbs(page: Page) {
  return page.getByTestId('ww-photo-thumb').filter({ visible: true });
}

/** Taps "From library" (mockup mm-bar) and answers the browser's file chooser with one synthetic image. */
export async function addFromLibraryAsync(page: Page, file: { name: string; mimeType: string; buffer: Buffer }): Promise<void> {
  const button = vis(page.getByRole('button', { name: 'From library', exact: true }));
  await expect(button, 'scr-mob-camera bottom bar "From library" (the web target picks a file)').toBeVisible({ timeout: 10_000 });
  const chooser = page.waitForEvent('filechooser', { timeout: 10_000 });
  await button.click();
  await (await chooser).setFiles(file);
}

/** The summary card text of scr-mob-camera ("N photos", chips "N uploaded" / "N waiting"). */
export function photosSummary(page: Page, text: string) {
  return vis(page.getByText(text, { exact: true }));
}

// ------------------------------------------------------------------------------------------------ the server truth

export async function attachmentsAsync(api: Api, orderId: string): Promise<Attachment[]> {
  const r = await api<unknown>('GET', `/api/v1/work-orders/${orderId}/attachments`);
  expect(r.status, JSON.stringify(r.body)).toBe(200);
  return items<Attachment>(r.body);
}

export async function attachmentBytesAsync(admin: BrowserContext, orderId: string, attachmentId: string): Promise<Buffer> {
  const r = await admin.request.get(`${WebBase}/api/v1/work-orders/${orderId}/attachments/${attachmentId}/content`);
  expect(r.status(), `download attachment ${attachmentId}`).toBe(200);
  return Buffer.from(await r.body());
}

/** Every attachment POST the PHONE made for the order: status + the clientFileId field read from the multipart body. */
export type UploadSeen = { status: number; clientFileId: string | null; attachmentId?: string };
export function watchUploads(page: Page, orderId: string): UploadSeen[] {
  const seen: UploadSeen[] = [];
  page.on('response', async r => {
    const req = r.request();
    if (req.method() !== 'POST' || !new URL(r.url()).pathname.endsWith(`/work-orders/${orderId}/attachments`)) return;
    const raw = req.postDataBuffer()?.toString('latin1') ?? '';
    const m = /name="clientFileId"\r\n(?:[^\r\n]+\r\n)*\r\n([0-9a-fA-F-]{36})/.exec(raw);
    const body = await r.json().catch(() => ({})) as { id?: string };
    seen.push({ status: r.status(), clientFileId: m ? m[1].toLowerCase() : null, attachmentId: body.id });
  });
  return seen;
}

/** MR8-10 (MOB-11-AC3): the administrator re-sends `clientFileId`; the server must answer the SAME attachment as a replay. */
export async function replayAsync(admin: BrowserContext, orderId: string, clientFileId: string, file: Buffer): Promise<{ status: number; replayed: string | undefined; id?: string }> {
  const xsrf = (await admin.cookies()).find(c => c.name === 'XSRF-TOKEN')?.value ?? '';
  const r = await admin.request.post(`${WebBase}/api/v1/work-orders/${orderId}/attachments`, {
    headers: { 'X-XSRF-TOKEN': xsrf },
    multipart: { file: { name: 'replay.jpg', mimeType: 'image/jpeg', buffer: file }, clientFileId },
  });
  const body = await r.json().catch(() => ({})) as { id?: string };
  return { status: r.status(), replayed: r.headers()['idempotent-replayed'], id: body.id };
}

/** The supervisor starts the order (a closeout on an order not started is refused 409 wo_invalid_transition). */
export async function supervisorStartsAsync(api: Api, id: string): Promise<void> {
  const v = await api<{ status: string; rowVersion: number }>('GET', `/api/v1/work-orders/${id}`);
  if (v.body.status === 'in_progress') return;
  const r = await api('POST', `/api/v1/work-orders/${id}/transitions`, { transition: 'start', rowVersion: v.body.rowVersion, gateReason: null });
  expect(r.status, `supervisor start: ${JSON.stringify(r.body)}`).toBe(200);
}
