// Run 8 R4b PLT-53-R8 (r4Contract Q8): the badge code exactly as the server reads it (BadgeService.cs BadgeCodes):
// the QR payload "WWB:<20 Crockford characters>", the printed grouped form or a typed code - case, dashes and spaces
// ignored, O read as 0 and I/L as 1. Anything else (an asset label, a URL, a short code, the mockup's "B-20417"
// sample) is not a badge and is never sent.
const Prefix = 'WWB:';
const Alphabet = '0123456789ABCDEFGHJKMNPQRSTVWXYZ';
const Length = 20;

export function parseBadge(raw: string): string | null {
  if (typeof raw !== 'string') return null;
  let t = raw.trim().toUpperCase();
  if (t.length === 0) return null;
  if (t.startsWith(Prefix)) t = t.slice(Prefix.length);
  let out = '';
  for (const ch of t) {
    if (ch === '-' || ch === ' ') continue;
    const c = ch === 'O' ? '0' : ch === 'I' || ch === 'L' ? '1' : ch;
    if (!Alphabet.includes(c)) return null;
    out += c;
  }

  return out.length === Length ? out : null;
}
