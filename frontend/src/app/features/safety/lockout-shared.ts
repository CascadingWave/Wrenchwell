import { ChangeDetectionStrategy, Component, OnInit, inject, input, output, signal } from '@angular/core';
import { RouterLink, RouterLinkActive } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { Session } from '../../core/session';
import { saf } from '../../core/strings/safety';
import { itemsOf } from '../pack-records/pack-models';
import { WoOption } from './lockout-models';

/**
 * Run 12 R5 (F514, F727): the links between the lockout screens (open records, skipped steps, procedure exchanges), inside the lazy safety
 * tree. The shell menu is unchanged; the Safety sub-nav carries the one "Lockout records" entry.
 */
@Component({
  selector: 'ww-lockout-tabs',
  imports: [RouterLink, RouterLinkActive],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`.lt{display:flex;flex-wrap:wrap;gap:var(--ww-s2) var(--ww-s4);list-style:none;margin:0 0 var(--ww-s3);padding:0}.lt a[aria-current=page]{font-weight:600}`],
  template: `
    <nav [attr.aria-label]="s.tabs"><ul class="lt">
      @for (l of links; track l.route) {
        <li><a [routerLink]="l.route" routerLinkActive #a="routerLinkActive" [routerLinkActiveOptions]="{ exact: true }" [attr.aria-current]="a.isActive ? 'page' : null">{{ l.label }}</a></li>
      }
    </ul></nav>
  `,
})
export class LockoutTabs {
  readonly s = saf.lockout;
  readonly links = [
    { route: '/safety/lockout', label: saf.lockout.tabOpen },
    { route: '/safety/lockout/skipped', label: saf.lockout.tabSkipped },
    { route: '/safety/lockout/exchange', label: saf.lockout.tabExchange },
  ];
}

/**
 * Run 12 R5: a work order chosen by number or title (GET /work-orders?q=, the switcher's site), as the automation test picker does. A combobox
 * input with a list of buttons; the chosen order is emitted (null when the text changes again).
 */
@Component({
  selector: 'ww-lockout-wo-picker',
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`.wp-list{list-style:none;margin:var(--ww-s1) 0 0;padding:0;border:1px solid var(--ww-border);border-radius:var(--ww-r1);max-height:14rem;overflow:auto}
    .wp-list button{display:block;width:100%;text-align:left;background:none;border:0;padding:var(--ww-s2);cursor:pointer;color:inherit;font:inherit}
    .wp-list button:hover,.wp-list button:focus-visible{background:var(--ww-tint)}`],
  template: `
    <div class="ww-field" [class.is-invalid]="error()"><label [for]="inputId()">{{ s.woSearch }} <span class="ww-req">{{ c.req }}</span></label>
      <input class="ww-input" [id]="inputId()" name="workOrder" autocomplete="off" role="combobox" [attr.aria-expanded]="options().length > 0" [attr.aria-controls]="inputId() + '-list'"
        [attr.aria-invalid]="error() ? 'true' : null" [attr.aria-describedby]="error() ? inputId() + '-e' : inputId() + '-h'" [value]="query()" (input)="search($any($event.target).value)" />
      <span class="ww-hint" [id]="inputId() + '-h'">{{ s.woSearchHint }}</span>
      @if (options().length) {
        <ul class="wp-list" [id]="inputId() + '-list'" role="listbox">
          @for (o of options(); track o.id) { <li role="option" [attr.aria-selected]="false"><button type="button" (click)="pick(o)">{{ o.number }} {{ o.title }}</button></li> }
        </ul>
      } @else if (searched() && !picked()) { <span class="ww-hint">{{ s.woNone }}</span> }
      @if (error()) { <span class="ww-error" [id]="inputId() + '-e'">{{ error() }}</span> }
    </div>
  `,
})
export class LockoutWoPicker implements OnInit {
  readonly inputId = input('wo-pick');
  readonly error = input<string | null>(null);
  /** A work order chosen before (from the work order safety panel link). */
  readonly initial = input<WoOption | null>(null);
  readonly chosen = output<WoOption | null>();
  readonly s = saf.lockout;
  readonly c = saf.common;
  private readonly api = inject(Api);
  private readonly session = inject(Session);
  readonly query = signal('');
  readonly options = signal<WoOption[]>([]);
  readonly searched = signal(false);
  readonly picked = signal<WoOption | null>(null);
  private seq = 0;

  ngOnInit(): void {
    const w = this.initial();
    if (w) {
      this.picked.set(w);
      this.query.set(`${w.number} ${w.title}`.trim());
    }
  }

  async search(text: string): Promise<void> {
    this.query.set(text);
    if (this.picked()) {
      this.picked.set(null);
      this.chosen.emit(null);
    }
    const q = text.trim();
    const n = ++this.seq;
    if (q.length < 2) {
      this.options.set([]);
      this.searched.set(false);
      return;
    }
    try {
      const body = await this.api.get<unknown>('/work-orders', { q, pageSize: 10, siteId: this.session.siteId() || null });
      if (n !== this.seq) return;
      this.options.set(itemsOf<WoOption>(body).map((w) => ({ id: w.id, number: w.number, title: w.title })));
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      if (n === this.seq) this.options.set([]);
    } finally {
      if (n === this.seq) this.searched.set(true);
    }
  }

  pick(o: WoOption): void {
    this.picked.set(o);
    this.query.set(`${o.number} ${o.title}`);
    this.options.set([]);
    this.chosen.emit(o);
  }
}
