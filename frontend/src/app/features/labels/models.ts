/** Round R5b API shapes (Wrenchwell.Modules.Labels.Contracts, Identity BadgeContracts) and small pure helpers. */

export interface LabelFormat {
  id: string;
  name: string;
  kind: 'sheet' | 'label_printer';
  pageWidthMm: number;
  pageHeightMm: number;
  gridColumns: number | null;
  gridRows: number | null;
  codeKind: 'qr' | 'code128';
  fieldsPrinted: string[];
  labelWidthMm: number;
  labelHeightMm: number;
  qrErrorCorrection: string;
  quietZoneModules: number;
  active: boolean;
}

export interface LabelCandidate {
  assetId: string;
  shortCode: string;
  tag: string;
  name: string;
  locationPath: string;
  status: string;
  lastPrintedTag: string | null;
  lastPrintedAt: string | null;
  reprintRecommended: boolean;
}

export interface LabelCandidates {
  items: LabelCandidate[];
  total: number;
  truncated: boolean;
}

export interface RenderedLabel {
  assetId: string;
  shortCode: string;
  tag: string;
  name: string;
  locationPath: string;
  payload: string;
  codeSvg: string;
  reprintRecommended: boolean;
}

export interface LabelPreview {
  format: LabelFormat;
  branding: { licenseeName: string; logoDataUri: string | null };
  labels: RenderedLabel[];
}

export interface PrintResult {
  recordIds: string[];
  output: 'html' | 'zpl';
  contentType: string;
  fileName: string;
  content: string;
}

export interface LabelPrintRow {
  id: string;
  assetId: string;
  printedAt: string;
  printedBy: string;
  formatName: string;
  codePrinted: string;
  tagPrinted: string;
  copies: number;
  reprintReason: string | null;
  reprintRecommended: boolean;
}

export interface ScanResult {
  assetId: string;
  shortCode: string;
  tag: string;
  name: string;
  status: string;
  locationPath: string;
  matchedBy: 'short_code' | 'tag' | 'old_tag';
  reprintRecommended: boolean;
  /** Run 12 R4 (SAF-58-AC1): the reason and since of the open out-of-service episode (null or absent while in service). */
  outOfServiceReason?: string | null;
  outOfServiceSince?: string | null;
  /** Run 13 R2 (FLT-24): true when the asset is a Fleet vehicle with the pack on at its site (absent from a server that does not say). */
  fleetVehicle?: boolean | null;
  /** Run 15 R5 (FDA-05): the live pack flags of the asset (read-only; absent from an older server). */
  packFlags?: { code: string; label: string }[] | null;
  /** Run 15 R7 (FDA-31): current, due_soon, overdue or never for a measuring instrument where a calibration profile is on (null otherwise). */
  calibrationStatus?: string | null;
  /** Run 15 R7 (FDA-31): true while the asset's clean-and-release checklist is open (null where no pack ships one). */
  releasePending?: boolean | null;
}

export interface BadgeView {
  id: string | null;
  status: 'none' | 'issued' | 'revoked' | 'locked';
  issuedAt: string | null;
  revokedAt: string | null;
  revokeReason: string | null;
  lockedUntil: string | null;
  failedPinAttempts: number;
  pinSet: boolean;
  eligible: boolean;
  ineligibleReason: string | null;
}

export interface BadgeIssued {
  id: string;
  code: string;
  qrPayload: string;
  qrSvg: string;
  issuedAt: string;
  userName: string;
  organizationName: string;
}

/** The QR payload prefix of an operator badge (BadgeCodes.Prefix on the server). */
export const BADGE_PREFIX = 'WWB:';

/** True when a scanned text is an operator badge rather than an asset label. */
export function isBadgePayload(text: string): boolean {
  return text.trim().toUpperCase().startsWith(BADGE_PREFIX);
}

/**
 * The code part of an asset label payload (mirrors LabelService.ExtractCode): a label URL .../a/{code} gives {code};
 * any other text is the code itself. Null when nothing usable remains.
 */
export function labelCode(raw: string | null | undefined): string | null {
  const text = (raw ?? '').trim();
  if (!text) return null;
  if (/^https?:\/\//i.test(text)) {
    try {
      const segments = new URL(text).pathname.split('/').filter((s) => s);
      return segments.length >= 2 && segments[segments.length - 2] === 'a' ? decodeURIComponent(segments[segments.length - 1]) : null;
    } catch {
      return null;
    }
  }

  return text.length > 100 ? null : text;
}

/** A server-generated SVG as an image data URI (shown in an img, so nothing in it can run). */
export function svgDataUri(svg: string): string {
  let binary = '';
  for (const b of new TextEncoder().encode(svg)) binary += String.fromCharCode(b);
  return 'data:image/svg+xml;base64,' + btoa(binary);
}

/** The device id claimed for badge sign-in and label prints: random, stored on this browser only. */
export function deviceId(storage: Storage | null = typeof localStorage === 'undefined' ? null : localStorage): string {
  const key = 'ww.device';
  let id = storage?.getItem(key) ?? '';
  if (!id) {
    id = 'web-' + (globalThis.crypto?.randomUUID?.() ?? Math.random().toString(36).slice(2));
    storage?.setItem(key, id);
  }

  return id;
}

/** HTML-escapes text for the client-built badge print page. */
export function esc(text: string): string {
  return text.replace(/[&<>"']/g, (c) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' })[c]!);
}

/**
 * Prints a self-contained HTML document (decision D58: print-ready HTML, no PDF) through a hidden sandboxed iframe:
 * scripts in it never run (no allow-scripts); allow-modals lets the print dialog open.
 */
export function printHtml(html: string, doc: Document = document): void {
  const frame = doc.createElement('iframe');
  frame.setAttribute('sandbox', 'allow-same-origin allow-modals');
  frame.setAttribute('aria-hidden', 'true');
  frame.title = 'Print';
  frame.style.position = 'fixed';
  frame.style.width = '0';
  frame.style.height = '0';
  frame.style.border = '0';
  frame.onload = () => {
    try {
      frame.contentWindow?.focus();
      frame.contentWindow?.print();
    } finally {
      setTimeout(() => frame.remove(), 60_000);
    }
  };
  frame.srcdoc = html;
  doc.body.appendChild(frame);
}

/** Offers text as a file download (the ZPL output). */
export function download(name: string, content: string, type: string, doc: Document = document): void {
  const url = URL.createObjectURL(new Blob([content], { type }));
  const a = doc.createElement('a');
  a.href = url;
  a.download = name;
  doc.body.appendChild(a);
  a.click();
  a.remove();
  setTimeout(() => URL.revokeObjectURL(url), 10_000);
}

/** The badge card printed after issue: name, organization, the QR and the grouped code. */
export function badgeHtml(issued: BadgeIssued): string {
  return `<!doctype html><html lang="en"><head><meta charset="utf-8"><title>Badge - ${esc(issued.userName)}</title><style>`
    + '@page{size:86mm 54mm;margin:0}*{box-sizing:border-box}body{margin:0;font-family:Arial,Helvetica,sans-serif;color:#000;background:#fff}'
    + '.card{width:86mm;height:54mm;padding:4mm;display:flex;gap:4mm;align-items:center}.qr{width:40mm;height:40mm}.qr svg{width:100%;height:100%}'
    + '.n{font-size:13pt;font-weight:700}.o,.c{font-size:9pt}.c{font-family:Consolas,monospace;margin-top:2mm}</style></head><body><div class="card">'
    + `<div class="qr">${issued.qrSvg}</div><div><div class="n">${esc(issued.userName)}</div><div class="o">${esc(issued.organizationName)}</div>`
    + `<div class="o">Operator and driver badge</div><div class="c">${esc(issued.code)}</div></div></div></body></html>`;
}
