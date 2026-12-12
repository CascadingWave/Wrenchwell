import { ChangeDetectionStrategy, Component, OnDestroy, computed, inject, signal } from '@angular/core';
import { MatDialogRef } from '@angular/material/dialog';
import { Router } from '@angular/router';
import { Api } from '../core/api';
import { fmt } from '../core/i18n';
import { Session } from '../core/session';
import { shl } from '../core/strings/shell';
import { Icon, IconName } from './icons';
import { ActivePacks, MENU, itemAllowed } from './menu';
import { ReportsAccess, reportsGroupShown, reportsItemShown } from '../core/reports-access';

/**
 * The client half of the quick-find search registry (UX1; UI Standard v2 rule 9.2): one entry per server search group
 * (the server's ISearchProvider key), with its heading, icon, the route of a result and the full list for "Show all".
 * Later runs add an entry (work orders, parts, ...) and a server provider; the dialog does not change.
 */
export interface SearchEntry {
  key: string;
  label: string;
  icon: IconName;
  route: (hit: SearchHit) => string;
  showAll?: (q: string) => string;
}

export interface SearchHit {
  kind: string;
  id: string;
  title: string;
  meta: string | null;
}

export const SEARCH_REGISTRY: SearchEntry[] = [
  { key: 'assets', label: shl.find.groups['assets'], icon: 'box', route: (h) => `/assets/${h.id}`, showAll: (q) => `/assets?q=${encodeURIComponent(q)}` },
  { key: 'labels', label: shl.find.groups['labels'], icon: 'label', route: (h) => `/assets/${h.id}` },
];

/** Pages that are not menu items but are open to every signed-in person (top bar destinations). */
const EXTRA_PAGES: { label: string; route: string; icon: IconName; meta: string }[] = [
  { label: shl.pages.account, route: '/account', icon: 'user', meta: shl.find.accountMeta },
  { label: shl.pages.inbox, route: '/notifications', icon: 'bell', meta: shl.find.accountMeta },
  { label: shl.pages.preferences, route: '/account/notifications', icon: 'sliders', meta: shl.find.accountMeta },
  { label: shl.pages.about, route: '/about', icon: 'info', meta: shl.find.helpMeta },
];

interface Option {
  id: string;
  title: string;
  meta: string | null;
  icon: IconName;
  route: string;
}

interface Group {
  key: string;
  label: string;
  options: Option[];
  more?: string;
}

let findSeq = 0;

/**
 * The quick-find dialog: a combobox over a grouped listbox (Pages, then the server groups in registry order). Typing waits
 * 250 ms before asking the server; fewer than 2 characters lists pages only. Arrow keys move the active option, Enter
 * opens it, Esc closes (MatDialog returns focus to the trigger). Pages are filtered by the same permission keys as the
 * route guards; records come only from the server, which returns what the person may open.
 */
@Component({
  selector: 'ww-quick-find',
  imports: [Icon],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div class="ww-qf" role="search">
      <div class="ww-qf-head">
        <ww-icon name="search" />
        <input [id]="id + '-in'" class="ww-qf-input" type="text" role="combobox" autocomplete="off" spellcheck="false" maxlength="100"
          [attr.aria-label]="s.label" aria-autocomplete="list" [attr.aria-expanded]="groups().length > 0" [attr.aria-controls]="id + '-list'"
          [attr.aria-activedescendant]="activeId()" [placeholder]="s.placeholder" (input)="onInput($event)" (keydown)="onKey($event)" cdkFocusInitial />
        <button type="button" class="ww-iconbtn" [attr.aria-label]="s.close" (click)="ref.close()"><ww-icon name="close" /></button>
      </div>
      <div class="ww-qf-body">
        <div [id]="id + '-list'" role="listbox" [attr.aria-label]="s.title" class="ww-qf-list">
          @for (g of groups(); track g.key) {
            <div role="group" [attr.aria-labelledby]="id + '-g-' + g.key">
              <div class="ww-qf-group" [id]="id + '-g-' + g.key" role="presentation">{{ g.label }}</div>
              @for (o of g.options; track o.id) {
                <div role="option" class="ww-qf-opt" [id]="o.id" [attr.aria-selected]="o.id === activeId()" [class.is-active]="o.id === activeId()"
                  (click)="go(o)" (mousemove)="hover(o)">
                  <ww-icon [name]="o.icon" /><span class="ww-qf-t">{{ o.title }}</span>
                  @if (o.meta) { <span class="ww-qf-m">{{ o.meta }}</span> }
                </div>
              }
              @if (g.more) { <a class="ww-qf-more" [href]="g.more" (click)="showAll($event, g.more)">{{ showAllText(g.label) }}</a> }
            </div>
          }
        </div>
        @if (searching()) { <p class="ww-qf-note" role="status">{{ s.searching }}</p> }
        @if (failed()) { <p class="ww-qf-note" role="status">{{ s.unavailable }}</p> }
        @if (nothing()) { <p class="ww-qf-none" role="status">{{ s.nothing }}</p> }
        <p class="ww-qf-hint">{{ s.hint }}</p>
      </div>
    </div>
  `,
})
export class QuickFind implements OnDestroy {
  static readonly Wait = 250;
  readonly s = shl.find;
  readonly ref = inject(MatDialogRef<QuickFind>);
  private readonly api = inject(Api);
  private readonly router = inject(Router);
  private readonly session = inject(Session);
  private readonly reportsAccess = inject(ReportsAccess);
  private readonly packs = inject(ActivePacks); // Run 14 R1 (F1313): a pack's menu item is found only where the pack is on
  readonly id = `ww-qf-${++findSeq}`;

  readonly text = signal('');
  readonly server = signal<{ key: string; items: SearchHit[]; more: boolean }[]>([]);
  readonly searching = signal(false);
  readonly failed = signal(false);
  readonly active = signal(-1);
  private timer: ReturnType<typeof setTimeout> | null = null;
  private seq = 0;

  private readonly pages = computed(() => {
    const can = this.session.permissions();
    // Run 6 R1b: the reports pages follow the same server decision as the menu (A11)
    const fromMenu = MENU.filter((g) => reportsGroupShown(g.id, this.reportsAccess)).flatMap((g) => g.items.filter((i) => itemAllowed(i, can, this.packs.codes()) && reportsItemShown(i.route, this.reportsAccess)).map((i) => ({ label: i.label, route: i.route, icon: i.icon, meta: g.label })));
    return [...fromMenu, ...EXTRA_PAGES];
  });

  readonly groups = computed<Group[]>(() => {
    const q = this.text().trim().toLowerCase();
    if (!q) return [];
    const out: Group[] = [];
    const pages = this.pages().filter((p) => p.label.toLowerCase().includes(q)).slice(0, 8);
    if (pages.length) out.push({ key: 'pages', label: this.s.groups['pages'], options: pages.map((p, i) => ({ id: `${this.id}-p-${i}`, title: p.label, meta: p.meta, icon: p.icon, route: p.route })) });
    for (const entry of SEARCH_REGISTRY) {
      const g = this.server().find((x) => x.key === entry.key);
      if (!g || !g.items.length) continue;
      out.push({
        key: entry.key, label: entry.label,
        options: g.items.map((h, i) => ({ id: `${this.id}-${entry.key}-${i}`, title: h.title, meta: h.meta, icon: entry.icon, route: entry.route(h) })),
        more: g.more && entry.showAll ? entry.showAll(this.text().trim()) : undefined,
      });
    }
    return out;
  });

  readonly flat = computed(() => this.groups().flatMap((g) => g.options));
  readonly activeId = computed(() => this.flat()[this.active()]?.id ?? null);
  readonly nothing = computed(() => this.text().trim().length >= 2 && !this.searching() && !this.failed() && this.flat().length === 0);

  onInput(e: Event): void {
    const value = (e.target as HTMLInputElement).value;
    this.text.set(value);
    this.active.set(-1);
    if (this.timer) clearTimeout(this.timer);
    const q = value.trim();
    if (q.length < 2) {
      this.seq++; // a response still in flight for an older text is ignored
      this.server.set([]);
      this.searching.set(false);
      return;
    }
    this.searching.set(true);
    this.timer = setTimeout(() => void this.search(q), QuickFind.Wait);
  }

  private async search(q: string): Promise<void> {
    const mine = ++this.seq;
    try {
      const r = await this.api.get<{ groups: { key: string; items: SearchHit[]; more: boolean }[] }>('/search', { q });
      if (mine !== this.seq) return;
      this.server.set(r.groups);
      this.failed.set(false);
    } catch {
      if (mine !== this.seq) return;
      this.server.set([]);
      this.failed.set(true);
    } finally {
      if (mine === this.seq) this.searching.set(false);
    }
  }

  onKey(e: KeyboardEvent): void {
    const n = this.flat().length;
    if (e.key === 'ArrowDown') {
      e.preventDefault();
      if (n) this.active.set((this.active() + 1) % n);
    } else if (e.key === 'ArrowUp') {
      e.preventDefault();
      if (n) this.active.set(this.active() <= 0 ? n - 1 : this.active() - 1);
    } else if (e.key === 'Enter') {
      e.preventDefault();
      const o = this.flat()[this.active() < 0 ? 0 : this.active()];
      if (o) this.go(o);
    } else if (e.key === 'Escape') {
      e.preventDefault();
      this.ref.close();
    }
  }

  hover(o: Option): void {
    const i = this.flat().indexOf(o);
    if (i !== this.active()) this.active.set(i);
  }

  go(o: Option): void {
    this.ref.close();
    void this.router.navigateByUrl(o.route);
  }

  showAll(e: Event, url: string): void {
    e.preventDefault();
    this.ref.close();
    void this.router.navigateByUrl(url);
  }

  showAllText(label: string): string {
    return fmt(this.s.showAll, { group: label });
  }

  ngOnDestroy(): void {
    if (this.timer) clearTimeout(this.timer);
  }
}
