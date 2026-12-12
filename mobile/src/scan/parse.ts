// Run 8 R3a MOB-12 (R8-36): scan payloads are UNTRUSTED TEXT. The parser caps, normalises and matches the known
// label grammars - it never opens a URL, never executes content, never navigates from payload text. The ONE
// exception to "a URL is unknown" mirrors the server's own LabelService.ExtractCode (Developer ruling at round
// time, recorded in the register): a printed Wrenchwell label encodes "{base}/a/<code>" (assets) or "/p/<code>"
// (parts), so those two path shapes yield their CODE - extracted as text, nothing fetched or followed - and every
// other URL answers unknown. Codes match case-insensitively (the server compares upper-cased).
export type ScanParse = { kind: 'asset' | 'part' | 'location' | 'work_order'; code: string } | { kind: 'unknown' };

const MaxPayload = 2048;

// disk-grounded grammars (QA finding, r3Contract P2): explicit prefixes first, then the asset short-code shape
const PartCode = /^P-\d{1,10}$/;
const LocationCode = /^B-\d{1,10}$/;
const WorkOrderCode = /^WO-(?:\d{4}-)?\d{1,10}$/;
const AssetCode = /^[A-Z][A-Z0-9]{0,19}(?:-[A-Z0-9]{1,20})?\d*$/;

export function parseScanPayload(raw: string): ScanParse {
  const capped = raw.slice(0, MaxPayload); // the cap comes FIRST: nothing beyond it is ever looked at
  let text = capped.trim();
  if (text.length === 0) return { kind: 'unknown' };

  // the one printed-label URL form: extract the code segment as TEXT (never navigate); anything else is unknown
  if (/^[a-z][a-z0-9+.-]*:/i.test(text)) {
    const labelPath = /^https?:\/\/[^\s]*\/(a|p)\/([^/?#\s]+)$/i.exec(text);
    if (labelPath === null) return { kind: 'unknown' };
    try {
      text = decodeURIComponent(labelPath[2]).trim();
    } catch {
      return { kind: 'unknown' };
    }
  }

  if (text.length === 0 || text.length > 100 || [...text].some(c => c.charCodeAt(0) < 0x20)) return { kind: 'unknown' };
  const code = text.toUpperCase();
  if (PartCode.test(code)) return { kind: 'part', code };
  if (LocationCode.test(code)) return { kind: 'location', code };
  if (WorkOrderCode.test(code)) return { kind: 'work_order', code };
  if (AssetCode.test(code) && /\d/.test(code)) return { kind: 'asset', code };
  return { kind: 'unknown' };
}

export type ScanRecord = { kind: string; code: string; id: string };

/** The offline code index, rebuilt at each download (MOB-12-AC1): plain data in, plain lookups out. */
export function createCodeIndex(records: ScanRecord[]): Map<string, ScanRecord> {
  const index = new Map<string, ScanRecord>();
  for (const record of records) index.set(record.code.toUpperCase(), record);
  return index;
}

export function resolveOffline(code: string, index: unknown): { kind: 'hit'; record: ScanRecord } | { kind: 'not_downloaded' } {
  const hit = (index as Map<string, ScanRecord>).get(code.toUpperCase());
  return hit !== undefined ? { kind: 'hit', record: hit } : { kind: 'not_downloaded' };
}

/** R8-36: repeated reads of the SAME code within the window are one scan; a different code always passes. */
export function debounceScan(windowMs = 1_500): (code: string, nowMs: number) => boolean {
  let lastCode: string | null = null;
  let lastAtMs = 0;
  return (code, nowMs) => {
    if (code === lastCode && nowMs - lastAtMs < windowMs) return false;
    lastCode = code;
    lastAtMs = nowMs;
    return true;
  };
}
