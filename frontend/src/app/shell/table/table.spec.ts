import { Component, signal } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { setDisplayZone } from '../../features/records/common';
import { Preferences } from '../preferences';
import { Toast } from '../toast';
// contract assumption: one file per kit piece in shell/table/ (only sort.ts is named by the contract); if the Developer
// groups them differently, only these import lines change.
import { SortHeader, SortState } from './sort';
import { StatusBadge } from './status-badge';
import { ListFoot } from './list-foot';
import { EmptyState } from './empty-state';
import { FilterChips } from './filter-chips';
import { SavedFilters } from './saved-filters';
import { MainAction } from './main-action';

/**
 * UX1 Round B, contract E (UI Standard v2 rules 9.3, 9.4, 9.6): the shared table kit in shell/table/ - SortState (toggle,
 * aria-sort, query, stable client sort), SortHeader (th[wwSort] with a button and host aria-sort), StatusBadge (word +
 * aria-hidden icon + tone class), ListFoot ("Showing {shown} of {total} {noun}", "(filtered)", "Times shown in {zone}",
 * projected pager), EmptyState, FilterChips ("Remove filter <label>", Clear all only with chips), SavedFilters (the
 * filters.<listId> preference; name 1-60, unique ignoring case, errors at the field; delete with Undo at the same
 * position) and MainAction (enabled, or disabled with the reason referenced by aria-describedby).
 *
 * contract assumptions: SortState.key()/dir() are signals; apply(rows, accessors) returns a new array (input untouched)
 * with ties kept in their original order in both directions, numbers compared as numbers; SortHeader's `sorted` output
 * fires once per click; the saved filters preference value is [{ name, filters }]; Save filter opens a text field (the
 * only text input of the component) confirmed by a button named "Save" (or "Save filter"); a field error sets
 * aria-invalid="true" on the field and the message is referenced by its aria-describedby; the name is trimmed before
 * the 1-60 check (whitespace only = empty); Delete saved filter acts on the option chosen in the select.
 */

class FakePreferences {
  readonly store = signal<Record<string, unknown>>({});
  readonly set = vi.fn((key: string, value: unknown) => this.store.update((s) => ({ ...s, [key]: value })));
  readonly load = vi.fn(async () => undefined);
  get<T>(key: string, fallback: T): T {
    const v = this.store()[key];
    return v === undefined ? fallback : (v as T);
  }
}

const btn = (root: Element, name: string) =>
  [...root.querySelectorAll('button')].find((b) => (b.getAttribute('aria-label') ?? b.textContent ?? '').trim() === name) as HTMLButtonElement | undefined;

// ------------------------------------------------------------------------------------------------ SortState

describe('SortState (Standard 9.3)', () => {
  it('starts at the default key and direction; ariaSort names the sorted column only', () => {
    const s = new SortState('tag', 'asc');
    expect(s.key()).toBe('tag');
    expect(s.dir()).toBe('asc');
    expect(s.ariaSort('tag')).toBe('ascending');
    expect(s.ariaSort('name')).toBe('none');
    expect(s.query()).toEqual({ sort: 'tag', dir: 'asc' });
    const d = new SortState('uploadedAt', 'desc');
    expect(d.ariaSort('uploadedAt')).toBe('descending');
  });

  it('toggle: the same key flips asc/desc; a new key starts ascending', () => {
    const s = new SortState('tag', 'asc');
    s.toggle('tag');
    expect(s.dir()).toBe('desc');
    expect(s.ariaSort('tag')).toBe('descending');
    s.toggle('tag');
    expect(s.dir()).toBe('asc');
    s.toggle('tag');
    s.toggle('name');
    expect(s.key()).toBe('name');
    expect(s.dir()).toBe('asc');
    expect(s.ariaSort('name')).toBe('ascending');
    expect(s.ariaSort('tag')).toBe('none');
    expect(s.query()).toEqual({ sort: 'name', dir: 'asc' });
  });

  it('apply sorts a copy, stably, both ways; numbers compare as numbers', () => {
    type Row = { id: number; name: string; qty: number };
    const rows: Row[] = [
      { id: 0, name: 'b', qty: 10 }, { id: 1, name: 'a', qty: 9 }, { id: 2, name: 'b', qty: 9 }, { id: 3, name: 'a', qty: 10 },
    ];
    const accessors = { name: (r: Row) => r.name, qty: (r: Row) => r.qty };
    const s = new SortState('name', 'asc');
    expect(s.apply(rows, accessors).map((r) => r.id)).toEqual([1, 3, 0, 2]);
    s.toggle('name');
    expect(s.apply(rows, accessors).map((r) => r.id)).toEqual([0, 2, 1, 3]);
    s.toggle('qty');
    expect(s.apply(rows, accessors).map((r) => r.id)).toEqual([1, 2, 0, 3]);
    expect(rows.map((r) => r.id)).toEqual([0, 1, 2, 3]);
  });
});

// ------------------------------------------------------------------------------------------------ SortHeader

@Component({
  imports: [SortHeader],
  template: `<table><thead><tr>
    <th wwSort="tag" [state]="state" label="Asset tag" (sorted)="sorted($event)"></th>
    <th wwSort="name" [state]="state" label="Name" (sorted)="sorted($event)"></th>
  </tr></thead></table>`,
})
class SortHost {
  readonly state = new SortState('tag', 'asc');
  readonly sorted = vi.fn();
}

describe('SortHeader th[wwSort] (Standard 9.3)', () => {
  let f: ComponentFixture<SortHost>;
  let el: HTMLElement;
  const th = (i: number) => el.querySelectorAll('th')[i] as HTMLTableCellElement;

  beforeEach(() => {
    f = TestBed.createComponent(SortHost);
    el = f.nativeElement;
    f.detectChanges();
  });

  it('renders one type="button" per header with the label and an aria-hidden icon; host aria-sort follows the state', () => {
    for (const [i, label] of [[0, 'Asset tag'], [1, 'Name']] as const) {
      const b = th(i).querySelectorAll('button');
      expect(b.length).toBe(1);
      expect(b[0].getAttribute('type')).toBe('button');
      expect(b[0].textContent?.trim()).toBe(label);
      expect(b[0].querySelector('[aria-hidden="true"]')).not.toBeNull();
    }
    expect(th(0).getAttribute('aria-sort')).toBe('ascending');
    expect(th(1).getAttribute('aria-sort')).toBe('none');
  });

  it('a click toggles the state, moves aria-sort and emits sorted once', () => {
    th(1).querySelector('button')!.click();
    f.detectChanges();
    expect(f.componentInstance.state.key()).toBe('name');
    expect(th(1).getAttribute('aria-sort')).toBe('ascending');
    expect(th(0).getAttribute('aria-sort')).toBe('none');
    expect(f.componentInstance.sorted).toHaveBeenCalledTimes(1);

    th(1).querySelector('button')!.click();
    f.detectChanges();
    expect(th(1).getAttribute('aria-sort')).toBe('descending');
    expect(f.componentInstance.sorted).toHaveBeenCalledTimes(2);
  });
});

// ------------------------------------------------------------------------------------------------ StatusBadge

@Component({ imports: [StatusBadge], template: `<ww-status-badge [label]="label()" [tone]="tone()" />` })
class BadgeHost {
  readonly label = signal('Done');
  readonly tone = signal<'success' | 'warning' | 'danger' | 'info' | 'neutral'>('success');
}

describe('StatusBadge (Standard 9.4: never colour alone)', () => {
  it.each([
    ['success', 'check', 'Committed'],
    ['warning', 'alert', 'Draft'],
    ['danger', 'x', 'Failed'],
    ['info', 'info', 'Running'],
    ['neutral', 'dash', 'Discarded'],
  ] as const)('tone %s: span.ww-status--<tone>, the aria-hidden %s icon and the word %s', (tone, icon, word) => {
    const f = TestBed.createComponent(BadgeHost);
    f.componentInstance.tone.set(tone);
    f.componentInstance.label.set(word);
    f.detectChanges();
    const span = (f.nativeElement as HTMLElement).querySelector(`span.ww-status.ww-status--${tone}`) as HTMLElement;
    expect(span).not.toBeNull();
    expect(span.textContent?.trim()).toBe(word);
    const use = span.querySelector('use');
    expect(use?.getAttribute('href')).toBe(`#i-${icon}`);
    expect(use!.closest('[aria-hidden="true"]')).not.toBeNull();
  });
});

// ------------------------------------------------------------------------------------------------ ListFoot

@Component({
  imports: [ListFoot],
  template: `<ww-list-foot [shown]="shown()" [total]="total()" noun="assets" [filtered]="filtered()"><nav class="qa-pager">Page 1 of 3</nav></ww-list-foot>`,
})
class FootHost {
  readonly shown = signal(4);
  readonly total = signal(10);
  readonly filtered = signal(false);
}

describe('ListFoot (Standard 9.3)', () => {
  beforeEach(() => setDisplayZone('America/Chicago'));
  afterEach(() => setDisplayZone('UTC'));

  it('without filters: "Showing 4 of 10 assets", the zone line and the projected pager', () => {
    const f = TestBed.createComponent(FootHost);
    f.detectChanges();
    const text = (f.nativeElement as HTMLElement).textContent!.replace(/\s+/g, ' ');
    expect(text).toContain('Showing 4 of 10 assets');
    expect(text).not.toContain('(filtered)');
    expect(text).toContain('Times shown in America/Chicago');
    expect((f.nativeElement as HTMLElement).querySelector('.qa-pager')?.textContent).toBe('Page 1 of 3');
  });

  it('filtered: "Showing 4 of 4 assets (filtered)"', () => {
    const f = TestBed.createComponent(FootHost);
    f.componentInstance.total.set(4);
    f.componentInstance.filtered.set(true);
    f.detectChanges();
    expect((f.nativeElement as HTMLElement).textContent!.replace(/\s+/g, ' ')).toContain('Showing 4 of 4 assets (filtered)');
  });
});

// ------------------------------------------------------------------------------------------------ EmptyState

@Component({
  imports: [EmptyState],
  template: `<ww-empty-state title="No assets match these filters" body="Try fewer filters or a different search."><button type="button">Clear all filters</button></ww-empty-state>`,
})
class EmptyHost {}

describe('EmptyState (Standard 9.3)', () => {
  it('shows the title, the body and the projected actions', () => {
    const f = TestBed.createComponent(EmptyHost);
    f.detectChanges();
    const el = f.nativeElement as HTMLElement;
    expect(el.textContent).toContain('No assets match these filters');
    expect(el.textContent).toContain('Try fewer filters or a different search.');
    expect(btn(el, 'Clear all filters')).toBeDefined();
  });
});

// ------------------------------------------------------------------------------------------------ FilterChips

@Component({
  imports: [FilterChips],
  template: `<ww-filter-chips [chips]="chips()" (remove)="removed($event)" (clearAll)="cleared()" />`,
})
class ChipsHost {
  readonly chips = signal<{ key: string; label: string }[]>([]);
  readonly removed = vi.fn();
  readonly cleared = vi.fn();
}

describe('FilterChips (Standard 9.3)', () => {
  it('renders nothing without chips (no Clear all)', () => {
    const f = TestBed.createComponent(ChipsHost);
    f.detectChanges();
    const el = f.nativeElement as HTMLElement;
    expect(el.querySelectorAll('button').length).toBe(0);
    expect(el.textContent?.trim()).toBe('');
  });

  it('each chip has a remove button named "Remove filter <label>"; Clear all appears; outputs carry the key', () => {
    const f = TestBed.createComponent(ChipsHost);
    f.componentInstance.chips.set([{ key: 'status', label: 'Status: Failed' }, { key: 'search', label: 'Search: pump' }]);
    f.detectChanges();
    const el = f.nativeElement as HTMLElement;
    expect(el.textContent).toContain('Status: Failed');
    expect(el.textContent).toContain('Search: pump');
    const remove = btn(el, 'Remove filter Status: Failed');
    expect(remove).toBeDefined();
    expect(btn(el, 'Remove filter Search: pump')).toBeDefined();
    const clear = [...el.querySelectorAll('button')].find((b) => b.textContent?.trim() === 'Clear all');
    expect(clear).toBeDefined();

    remove!.click();
    expect(f.componentInstance.removed).toHaveBeenCalledWith('status');
    clear!.click();
    expect(f.componentInstance.cleared).toHaveBeenCalledTimes(1);
  });
});

// ------------------------------------------------------------------------------------------------ SavedFilters

@Component({
  imports: [SavedFilters],
  template: `<ww-saved-filters listId="assets" [current]="current()" (apply)="applied($event)" />`,
})
class SavedHost {
  readonly current = signal<Record<string, string>>({ status: 'in_service', search: 'pump' });
  readonly applied = vi.fn();
}

type Saved = { name: string; filters: Record<string, string> };

describe('SavedFilters (Standard 9.3)', () => {
  let prefs: FakePreferences;
  let toast: { show: ReturnType<typeof vi.fn> };
  let f: ComponentFixture<SavedHost>;
  let el: HTMLElement;

  function open(stored: Saved[] | undefined): void {
    prefs = new FakePreferences();
    if (stored) prefs.store.set({ 'filters.assets': stored });
    toast = { show: vi.fn() };
    TestBed.configureTestingModule({ providers: [{ provide: Preferences, useValue: prefs }, { provide: Toast, useValue: toast }] });
    f = TestBed.createComponent(SavedHost);
    el = f.nativeElement;
    document.body.appendChild(el);
    f.detectChanges();
  }

  afterEach(() => el?.remove());

  const select = () => {
    const label = [...el.querySelectorAll('label')].find((l) => l.textContent?.trim().startsWith('Saved filters'));
    return (label?.htmlFor ? el.querySelector(`[id="${label.htmlFor}"]`) : el.querySelector('select')) as HTMLSelectElement;
  };
  const options = () => [...select().options].map((o) => o.text.trim());
  const nameField = () => el.querySelector('input[type="text"], input:not([type])') as HTMLInputElement | null;
  const savedWrites = () => prefs.set.mock.calls.filter((c) => c[0] === 'filters.assets');

  function startSave(name: string): void {
    [...el.querySelectorAll('button')].find((b) => b.textContent?.trim() === 'Save filter')!.click();
    f.detectChanges();
    const input = nameField()!;
    expect(input).not.toBeNull();
    input.value = name;
    input.dispatchEvent(new Event('input', { bubbles: true }));
    f.detectChanges();
    const confirm = [...el.querySelectorAll('button')].filter((b) => ['Save', 'Save filter'].includes(b.textContent?.trim() ?? '')).at(-1)!;
    confirm.click();
    f.detectChanges();
  }

  function expectFieldError(): void {
    const input = nameField()!;
    expect(input.getAttribute('aria-invalid')).toBe('true');
    const ids = (input.getAttribute('aria-describedby') ?? '').split(/\s+/).filter((x) => x);
    const messages = ids.map((id) => document.getElementById(id)?.textContent?.trim() ?? '').filter((t) => t.length > 0);
    expect(messages.length).toBeGreaterThan(0);
  }

  it('the select lists None and the saved names in order', () => {
    open([{ name: 'Pumps', filters: { search: 'pump' } }, { name: 'Failed', filters: { status: 'failed' } }]);
    expect(options()).toEqual(['None', 'Pumps', 'Failed']);
  });

  it('Save filter with a valid name stores { name, filters: current } under filters.<listId>', () => {
    open([{ name: 'Pumps', filters: { search: 'pump' } }]);
    startSave('In service pumps');
    const writes = savedWrites();
    expect(writes.length).toBe(1);
    expect(writes[0][1]).toEqual([{ name: 'Pumps', filters: { search: 'pump' } }, { name: 'In service pumps', filters: { status: 'in_service', search: 'pump' } }]);
    expect(options()).toContain('In service pumps');
  });

  it.each([
    ['empty', ''],
    ['whitespace only', '   '],
    ['61 characters', 'x'.repeat(61)],
    ['a duplicate ignoring case', 'pUMPS'],
  ])('refuses a name that is %s: error at the field, nothing saved', (_what, name) => {
    open([{ name: 'Pumps', filters: { search: 'pump' } }]);
    startSave(name);
    expectFieldError();
    expect(savedWrites().length).toBe(0);
  });

  it('accepts a name of exactly 60 characters', () => {
    open([]);
    startSave('y'.repeat(60));
    expect(savedWrites().length).toBe(1);
  });

  it('choosing a saved filter emits apply with its stored filters', () => {
    open([{ name: 'Pumps', filters: { search: 'pump' } }, { name: 'Failed', filters: { status: 'failed' } }]);
    const s = select();
    s.value = [...s.options].find((o) => o.text.trim() === 'Failed')!.value;
    s.dispatchEvent(new Event('change', { bubbles: true }));
    f.detectChanges();
    expect(f.componentInstance.applied).toHaveBeenCalledWith({ status: 'failed' });
  });

  it('Delete saved filter removes the chosen one, offers Undo through the toast, and Undo restores it at the same position', async () => {
    const a = { name: 'Alpha', filters: { search: 'a' } };
    const b = { name: 'Bravo', filters: { search: 'b' } };
    const c = { name: 'Charlie', filters: { search: 'c' } };
    open([a, b, c]);
    const s = select();
    s.value = [...s.options].find((o) => o.text.trim() === 'Bravo')!.value;
    s.dispatchEvent(new Event('change', { bubbles: true }));
    f.detectChanges();
    [...el.querySelectorAll('button')].find((x) => (x.getAttribute('aria-label') ?? x.textContent ?? '').trim() === 'Delete saved filter')!.click();
    f.detectChanges();
    expect(savedWrites().at(-1)![1]).toEqual([a, c]);
    expect(toast.show).toHaveBeenCalledTimes(1);
    const undo = toast.show.mock.calls[0][1] as (() => void | Promise<void>) | undefined;
    expect(typeof undo).toBe('function');
    await undo!();
    f.detectChanges();
    expect(savedWrites().at(-1)![1]).toEqual([a, b, c]);
    expect(options()).toEqual(['None', 'Alpha', 'Bravo', 'Charlie']);
  });
});

// ------------------------------------------------------------------------------------------------ MainAction

@Component({
  imports: [MainAction],
  template: `
    <ww-main-action class="qa-act" label="Add asset" [disabledReason]="reason()" (act)="acted()" />
    <ww-main-action class="qa-link" label="Start import" link="/imports/new" />`,
})
class ActionHost {
  readonly reason = signal('');
  readonly acted = vi.fn();
}

describe('MainAction (Standard 9.6)', () => {
  let f: ComponentFixture<ActionHost>;
  let el: HTMLElement;

  beforeEach(() => {
    TestBed.configureTestingModule({ providers: [provideRouter([])] });
    f = TestBed.createComponent(ActionHost);
    el = f.nativeElement;
    document.body.appendChild(el);
    f.detectChanges();
  });

  afterEach(() => el.remove());

  it('enabled: a primary button that emits act; no reason shown', () => {
    const b = el.querySelector('.qa-act button') as HTMLButtonElement;
    expect(b.textContent?.trim()).toBe('Add asset');
    expect(b.disabled).toBe(false);
    expect(b.classList.contains('ww-btn--primary')).toBe(true);
    expect(el.querySelector('.qa-act .ww-mainaction-why')).toBeNull();
    b.click();
    expect(f.componentInstance.acted).toHaveBeenCalledTimes(1);
  });

  it('with a link: a primary link to the route', () => {
    const a = el.querySelector('.qa-link a') as HTMLAnchorElement;
    expect(a).not.toBeNull();
    expect(a.getAttribute('href')).toBe('/imports/new');
    expect(a.textContent?.trim()).toBe('Start import');
    expect(a.classList.contains('ww-btn--primary')).toBe(true);
  });

  it('disabled: button[disabled] with aria-describedby pointing at .ww-mainaction-why (lock icon + the reason); no act', () => {
    f.componentInstance.reason.set('You need permission to add assets.');
    f.detectChanges();
    const b = el.querySelector('.qa-act button') as HTMLButtonElement;
    expect(b.disabled).toBe(true);
    const id = b.getAttribute('aria-describedby');
    expect(id).toBeTruthy();
    const why = document.getElementById(id!)!;
    expect(why).not.toBeNull();
    expect(why.classList.contains('ww-mainaction-why')).toBe(true);
    expect(why.textContent).toContain('You need permission to add assets.');
    expect(why.querySelector('use')?.getAttribute('href')).toBe('#i-lock');
    b.click();
    expect(f.componentInstance.acted).not.toHaveBeenCalled();
  });
});
