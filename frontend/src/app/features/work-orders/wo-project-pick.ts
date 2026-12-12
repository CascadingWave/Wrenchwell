/**
 * Run 4 Gate 4 cheap gap (WOM-61, M056): the Project filter of the work order list and the Project field of Add work order. Both read
 * GET /projects (projects.view; the API scopes the list). The filter offers every project the caller sees; the add form offers only
 * projects that take new orders (Draft or Active) at the chosen site. The server decides membership: a refusal (another site, On hold,
 * projects.edit) is shown in its own words and creates nothing.
 */
export interface ProjectPick { id: string; label: string; state: string; siteIds: string[] }

export const PROJECT_LABEL = 'Project';
export const PROJECT_ANY = 'Any project';
export const PROJECT_NONE = 'No project';
export const PROJECT_CHIP = 'Project: {value}';

const OPEN_FOR_MEMBERS = ['draft', 'active'];

/** The GET /projects body (an array or { items }) as choices "CODE Name", sorted by label. */
export function projectPicks(body: unknown): ProjectPick[] {
  const raw = Array.isArray(body) ? body : (body as { items?: unknown } | null)?.items;
  if (!Array.isArray(raw)) return [];
  return raw
    .filter((p): p is { id: string; code?: string; name?: string; state?: string; siteIds?: string[] } => !!p && typeof (p as { id?: unknown }).id === 'string')
    .map((p) => ({ id: p.id, label: [p.code, p.name].filter(Boolean).join(' '), state: p.state ?? '', siteIds: Array.isArray(p.siteIds) ? p.siteIds : [] }))
    .sort((a, b) => a.label.localeCompare(b.label));
}

/** The add form's choices: Draft or Active projects, at the site when one is known. */
export function projectsForCreate(picks: readonly ProjectPick[], siteId: string | null | undefined): ProjectPick[] {
  return picks.filter((p) => OPEN_FOR_MEMBERS.includes(p.state) && (!siteId || p.siteIds.includes(siteId)));
}
