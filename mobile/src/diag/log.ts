// Run 8 MR8-22 / R8-51 / D42: ONE logger with an allow-list of fields. Event names and ids only - never tokens,
// credentials, request bodies, names, emails or work order text. Release builds emit nothing to the console; a
// bounded local ring buffer (200 entries AND 1 MB) is shared only by explicit user action. Nothing leaves the device.
// R5a (K8-67 5): the 1 MB bound is enforced (the newest entry is always kept), and an allowed field whose VALUE is
// shaped like a secret (an email, a JWT, a bearer string, a credential in a query string) is scrubbed before storage.
const AllowedFields = new Set(['path', 'status', 'code', 'count', 'state', 'collection', 'seed', 'attempts', 'opKind', 'reason']);

export type DiagEntry = { at: string; event: string; fields?: Record<string, string | number> };

const MaxEntries = 200;
const MaxBytes = 1_048_576;
const MaxValueLength = 120;

const buffer: DiagEntry[] = [];
const sizes: number[] = []; // the serialized size of each entry, kept beside it
let totalBytes = 2; // the enclosing "[]"

const Email = /[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}/g;
const Jwt = /eyJ[A-Za-z0-9_-]+\.[A-Za-z0-9_-]+\.[A-Za-z0-9_-]+/g;
const Bearer = /\b(bearer|basic)\s+\S+/gi;
const QueryCredential = /([?&](?:access_token|refresh_token|token|key|secret|password|pin|code|sig|signature)=)[^&#\s]*/gi;

/** Anything shaped like a secret is replaced, never stored as such. */
function scrub(value: string): string {
  return value
    .replace(Jwt, '[jwt]')
    .replace(Bearer, '[credential]')
    .replace(Email, '[email]')
    .replace(QueryCredential, '$1[redacted]');
}

/** UTF-8 byte length of the entry as it sits in the JSON of diagnostics() (plus its separating comma). */
function entryBytes(entry: DiagEntry): number {
  const json = JSON.stringify(entry);
  let n = 0;
  for (let i = 0; i < json.length; i++) {
    const c = json.charCodeAt(i);
    n += c < 0x80 ? 1 : c < 0x800 ? 2 : c >= 0xd800 && c <= 0xdbff ? 2 : 3;
  }

  return n + 1;
}

export function log(event: string, fields?: Record<string, unknown>): void {
  const safe: Record<string, string | number> = {};
  for (const [k, v] of Object.entries(fields ?? {})) {
    if (!AllowedFields.has(k)) continue; // an unknown field never reaches the buffer or the console
    if (typeof v === 'number') safe[k] = v;
    else if (typeof v === 'string') {
      const clean = scrub(k === 'path' ? v.split('?')[0] : v); // a path's query string is never kept
      safe[k] = clean.length > MaxValueLength ? clean.slice(0, MaxValueLength) : clean;
    }
  }

  const entry: DiagEntry = { at: new Date().toISOString(), event: scrub(event), fields: Object.keys(safe).length > 0 ? safe : undefined };
  const size = entryBytes(entry);
  buffer.push(entry);
  sizes.push(size);
  totalBytes += size;
  // both bounds: at most 200 entries AND at most 1 MB; the newest entry always stays
  while (buffer.length > 1 && (buffer.length > MaxEntries || totalBytes > MaxBytes)) {
    buffer.shift();
    totalBytes -= sizes.shift() ?? 0;
  }

  if (__DEV__) console.log(`[ww] ${entry.event}`, safe); // development only; release builds have no console output
}

/** The ring buffer copy for the explicit "share diagnostics" action (R8-51); never sent automatically. */
export function diagnostics(): DiagEntry[] {
  return [...buffer];
}
