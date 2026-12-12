import { MENU } from './menu';
import { WRQ_FORM_KEYS } from '../features/requests/form-keys';
import { WOM_FORM_KEYS } from '../features/work-orders/form-keys';

/**
 * Run 3 R2b (QA, red first; R2b contract "Frontend"): the menu and form-key definitions of the round. Only existing exports are
 * imported, so this file compiles before the round; it is red until the builder adds the entries.
 * - The Requests group gains "Requests" (the queue, /requests, requests.view) and keeps New request and My requests (the
 *   /requests/mine route may redirect to the queue's own view, so its menu entry may go; the queue entry must exist).
 * - Request categories (/admin/requests/categories) and Request routing (/admin/requests/routing) have menu entries.
 *   QA assumption: they sit in the Requests group or the Admin group, guarded by a requests.* permission.
 * - No menu label of the round contains Cancel, Hold, Delete or Save (R1 close: those words made page selectors ambiguous).
 * - The category form key is the mockup's data-ww-form "wrq-category-form"; request and work order keys stay unique.
 */
const requestsGroup = () => MENU.find((g) => g.id === 'requests')!;
const allItems = () => MENU.flatMap((g) => g.items);

describe('MENU definition, Run 3 R2b requests (contract Frontend)', () => {
  it('has the Requests queue at /requests (requests.view) in the Requests group, and keeps New request', () => {
    const items = requestsGroup().items;
    const queue = items.find((i) => i.route === '/requests');
    expect(queue).toBeTruthy();
    expect(queue!.label).toBe('Requests');
    expect(queue!.permission).toBe('requests.view');
    expect(items.some((i) => i.route === '/requests/new' && i.permission === 'requests.create')).toBe(true);
  });

  it('has entries for request categories and request routing, guarded by a requests permission', () => {
    for (const route of ['/admin/requests/categories', '/admin/requests/routing']) {
      const item = allItems().find((i) => i.route === route);
      expect(item, route).toBeTruthy();
      expect(item!.permission.startsWith('requests.')).toBe(true);
    }
    expect(allItems().find((i) => i.route === '/admin/requests/routing')!.permission).toBe('requests.administer');
  });

  it('uses no label containing Cancel, Hold, Delete or Save', () => {
    for (const item of allItems()) expect(item.label).not.toMatch(/\b(Cancel|Hold|Delete|Save)\b/);
  });
});

describe('form keys, Run 3 R2b', () => {
  it('adds the category form key from the mockup and keeps all keys unique', () => {
    expect(WRQ_FORM_KEYS).toContain('wrq-category-form');
    const all = [...WRQ_FORM_KEYS, ...WOM_FORM_KEYS];
    expect(new Set(all).size).toBe(all.length);
  });
});
