/**
 * Run 17 R1 (FX17-6, A5): dates relative to the SITE date, so no E2E spec depends on today's calendar date. The seeded sites run on
 * America/Chicago (North Plant, South Depot); the site date is read in that zone (a UTC "today" differs near midnight).
 */
export const SITE_ZONE = 'America/Chicago';

/** Today's date at the site as YYYY-MM-DD. */
export function siteToday(now = new Date()): string {
  return new Intl.DateTimeFormat('en-CA', { timeZone: SITE_ZONE, year: 'numeric', month: '2-digit', day: '2-digit' }).format(now);
}

/** The site date plus n calendar days (n may be negative) as YYYY-MM-DD. */
export function daysFromSiteToday(n: number, now = new Date()): string {
  const [y, m, d] = siteToday(now).split('-').map(Number);
  const t = new Date(Date.UTC(y, m - 1, d + n));
  return t.toISOString().slice(0, 10);
}
