// Run 16 fix round (OR17, after FX16-9, C2, F1813): the ONE expansion of grouped change-list ids, shared by the release gate
// (scripts/ops/lib/validation-package-check.mjs) and the validation package builder (tools/validation-package/build.mjs), so the two can never
// disagree. Ids may be grouped ("FDA-01..11", "FDA-01..02, 04"); each expands to its single ids, zero padding kept. An id that does not parse
// as a group stays as written; a range larger than 500 or reversed stays as written.
export function expandIds(raw) {
  const s = String(raw ?? '').trim();
  const m = s.match(/^([A-Z]{2,6})-(.+)$/);
  if (!m) return s ? [s] : [];
  const out = [];
  for (const part of m[2].split(',').map((p) => p.trim()).filter(Boolean)) {
    const r = part.match(/^(\d{1,4})(?:\s*\.\.\s*(?:[A-Z]{2,6}-)?(\d{1,4}))?$/);
    if (!r) return [s];
    const width = r[1].length, a = Number(r[1]), b = r[2] === undefined ? a : Number(r[2]);
    if (b < a || b - a > 500) return [s];
    for (let n = a; n <= b; n++) out.push(`${m[1]}-${String(n).padStart(width, '0')}`);
  }
  return out;
}
