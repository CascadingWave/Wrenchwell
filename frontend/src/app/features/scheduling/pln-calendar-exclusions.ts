import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { Title } from '@angular/platform-browser';
import { RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { DirtyTracker } from '../../shell/dirty';
import { MainAction } from '../../shell/table/main-action';
import { Toast } from '../../shell/toast';
import { StateBanner } from '../../shell/ui';
import { WoDialog } from '../work-orders/dialog';
import { PLN_CALENDAR_EXCEPTION_FORM, PLN_CALENDAR_EXCEPTION_REMOVE_FORM } from './form-keys';
import { AffectedOrder, SiteExclusion, SiteExclusionAdded, SiteExclusionList, SiteOption, errorsOf, sitesOf } from './models';
import { pln } from './strings';

interface Draft { from: string; to: string; name: string; affects: string; kind: string }

const EMPTY: Draft = { from: '', to: '', name: '', affects: 'generation_and_capacity', kind: 'holiday' };
const FIELDS: Record<string, string> = { fromDate: 'ce-date', toDate: 'ce-to', name: 'ce-name', affects: 'ce-eff', exclusionKind: 'ce-type' };

/**
 * scr-pln-calendar-exclusions (/planning/calendar-exclusions; PLN-08, Developer ruling R1c-3): the chosen site's exceptions with the
 * mockup's columns Date / Name / Effect / Site / Actions; Date is the from date, or "from to to", with the site zone label; Effect reads
 * "No work scheduled" (generation_and_capacity) or "Reduced hours" (capacity_only). The add form (pln-calendar-exception: Date, To date,
 * Name, Effect, Type) posts the range; the answer lists the generated orders on those dates, which are never moved (AC4), or says "No
 * generated orders on these dates". Remove asks for a reason (pln-calendar-exception-remove). Without scheduling.administer the main
 * action is disabled with the reason and nothing can be changed (AC6).
 */
@Component({
  selector: 'ww-pln-calendar-exclusions',
  imports: [RouterLink, MainAction, StateBanner, WoDialog],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`.pln-affected ul{margin:var(--ww-s2) 0;padding-left:1.25rem}`],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li>{{ s.crumb }}</li><li aria-current="page">{{ s.crumbHere }}</li></ol></nav>
    <div class="ww-pagehead">
      <div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div>
      <ww-main-action [label]="s.add" [disabledReason]="canAdminister ? '' : s.addWhy" (act)="focusAdd()" />
    </div>
    @if (sites().length > 1) {
      <div class="ww-field"><label for="ce-site">{{ c.site }}</label>
        <select class="ww-select" id="ce-site" (change)="pickSite($any($event.target).value)">
          @for (x of sites(); track x.id) { <option [value]="x.id" [selected]="x.id === siteId()">{{ x.name }}</option> }
        </select></div>
    }
    @if (loadError(); as e) {
      @if (e.kind === 'denied') {
        <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
          <div><h2>{{ s.deniedTitle }}</h2><p>{{ s.deniedBody }}</p></div></div>
      } @else { <ww-state [error]="e" [what]="s.what" (retry)="load()" /> }
    } @else if (noSites()) {
      <div class="ww-empty"><h2>{{ c.noSites }}</h2></div>
    } @else if (list(); as l) {
      @if (!l.items.length) {
        <div class="ww-empty"><h2>{{ s.empty }}</h2><p>{{ s.emptyBody }}</p></div>
      } @else {
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ s.caption }}</caption>
          <thead><tr><th scope="col">{{ s.date }}</th><th scope="col">{{ s.name }}</th><th scope="col">{{ s.effect }}</th><th scope="col">{{ s.site }}</th><th scope="col">{{ s.actions }}</th></tr></thead>
          <tbody>@for (x of l.items; track x.id) {
            <tr><td> {{ dateText(x) }} <span class="ww-muted">{{ l.timeZone }}</span></td><td> {{ x.name ?? c.dash }}</td><td> {{ effect(x) }}</td><td> {{ siteName() }}</td>
              <td>@if (canAdminister) { <button type="button" class="ww-btn ww-btn-sm" (click)="openRemove(x)">{{ s.remove }}</button> } @else { {{ c.dash }} }</td></tr>
          }</tbody></table>
          <div class="ww-listfoot"><span role="status">{{ countText(l.items.length) }}</span><span>{{ zoneFoot(l.timeZone) }}</span></div></div>
      }
      @if (affected(); as a) {
        <div class="ww-card pln-affected" role="status" aria-live="polite">
          @if (a.length) {
            <h2>{{ s.affected }}</h2><p class="ww-hint">{{ s.affectedHint }}</p>
            <ul>@for (o of a; track o.id) { <li><a [routerLink]="['/work-orders', o.id]">{{ dueLine(o, l.timeZone) }}</a></li> }</ul>
          } @else { <p>{{ s.noAffected }}</p> }
        </div>
      }
      @if (canAdminister) {
        @let e = errors();
        <h2>{{ s.add }}</h2>
        @if (failure(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ s.failed }}</h2><p>{{ f }}</p></div></div> }
        <form class="ww-form" [attr.data-ww-form]="addKey" [attr.aria-label]="s.formLabel" (submit)="$event.preventDefault(); add()" novalidate>
          <div class="ww-field" [class.is-invalid]="e['fromDate']"><label for="ce-date">{{ s.date }} <span class="ww-req">{{ c.req }}</span></label>
            <input class="ww-input" id="ce-date" type="date" [value]="draft().from" (input)="set('from', $any($event.target).value)"
              [attr.aria-invalid]="e['fromDate'] ? 'true' : null" aria-describedby="ce-date-h ce-date-e" />
            <span class="ww-hint" id="ce-date-h">{{ dateHint(l.timeZone) }}</span>
            @if (e['fromDate']) { <span class="ww-error" id="ce-date-e">{{ e['fromDate'] }}</span> }</div>
          <div class="ww-field" [class.is-invalid]="e['toDate']"><label for="ce-to">{{ s.toDate }} <span class="ww-req">{{ c.opt }}</span></label>
            <input class="ww-input" id="ce-to" type="date" [value]="draft().to" (input)="set('to', $any($event.target).value)"
              [attr.aria-invalid]="e['toDate'] ? 'true' : null" aria-describedby="ce-to-h ce-to-e" />
            <span class="ww-hint" id="ce-to-h">{{ s.toHint }}</span>
            @if (e['toDate']) { <span class="ww-error" id="ce-to-e">{{ e['toDate'] }}</span> }</div>
          <div class="ww-field" [class.is-invalid]="e['name']"><label for="ce-name">{{ s.name }} <span class="ww-req">{{ c.req }}</span></label>
            <input class="ww-input" id="ce-name" type="text" maxlength="200" [value]="draft().name" (input)="set('name', $any($event.target).value)"
              [attr.aria-invalid]="e['name'] ? 'true' : null" aria-describedby="ce-name-e" />
            @if (e['name']) { <span class="ww-error" id="ce-name-e">{{ e['name'] }}</span> }</div>
          <div class="ww-field" [class.is-invalid]="e['affects']"><label for="ce-eff">{{ s.effect }} <span class="ww-req">{{ c.req }}</span></label>
            <select class="ww-select" id="ce-eff" (change)="set('affects', $any($event.target).value)" [attr.aria-invalid]="e['affects'] ? 'true' : null" aria-describedby="ce-eff-e">
              @for (k of effectKeys; track k) { <option [value]="k" [selected]="k === draft().affects">{{ s.effects[k] }}</option> }
            </select>
            @if (e['affects']) { <span class="ww-error" id="ce-eff-e">{{ e['affects'] }}</span> }</div>
          <div class="ww-field" [class.is-invalid]="e['exclusionKind']"><label for="ce-type">{{ s.type }} <span class="ww-req">{{ c.req }}</span></label>
            <select class="ww-select" id="ce-type" (change)="set('kind', $any($event.target).value)" [attr.aria-invalid]="e['exclusionKind'] ? 'true' : null" aria-describedby="ce-type-e">
              @for (k of kindKeys; track k) { <option [value]="k" [selected]="k === draft().kind">{{ s.kinds[k] }}</option> }
            </select>
            @if (e['exclusionKind']) { <span class="ww-error" id="ce-type-e">{{ e['exclusionKind'] }}</span> }</div>
          @if (busy()) { <div role="status" class="ww-loading">{{ c.saving }}</div> }
          <div class="ww-formfoot">
            <button class="ww-btn" type="button" (click)="cancel()">{{ c.cancel }}</button>
            <button class="ww-btn ww-btn--primary" type="submit" [disabled]="busy()">{{ s.add }}</button>
          </div>
        </form>
      }
      @if (removing(); as r) {
        <ww-wo-dialog [heading]="removeTitle(r)" [intro]="s.removeIntro" (dismissed)="closeRemove()">
          <form class="ww-form" [attr.data-ww-form]="removeKey" (submit)="$event.preventDefault(); remove()" novalidate>
            <div class="ww-field" [class.is-invalid]="reasonError()"><label for="ce-reason">{{ c.reason }} <span class="ww-req">{{ c.req }}</span></label>
              <textarea class="ww-textarea" id="ce-reason" rows="3" maxlength="500" [value]="reason()" (input)="reason.set($any($event.target).value)"
                [attr.aria-invalid]="reasonError() ? 'true' : null" aria-describedby="ce-reason-e"></textarea>
              @if (reasonError(); as re) { <span class="ww-error" id="ce-reason-e">{{ re }}</span> }</div>
            <div class="ww-formfoot">
              <button class="ww-btn ww-btn--danger" type="submit" [disabled]="busy()">{{ s.remove }}</button>
              <button class="ww-btn" type="button" (click)="closeRemove()">{{ c.cancel }}</button>
            </div>
          </form>
        </ww-wo-dialog>
      }
    } @else {
      <div class="ww-card" role="status" aria-live="polite"><div class="ww-loading">{{ s.loading }}</div></div>
    }
  `,
})
export class PlnCalendarExclusions implements OnInit {
  readonly s = pln.ex;
  readonly c = pln.common;
  readonly addKey = PLN_CALENDAR_EXCEPTION_FORM;
  readonly removeKey = PLN_CALENDAR_EXCEPTION_REMOVE_FORM;
  readonly effectKeys = ['generation_and_capacity', 'capacity_only'];
  readonly kindKeys = ['holiday', 'shutdown'];
  private readonly api = inject(Api);
  private readonly session = inject(Session);
  private readonly dirty = inject(DirtyTracker);
  private readonly toast = inject(Toast);
  private readonly title = inject(Title);
  readonly canAdminister = this.session.can('scheduling.administer');

  readonly sites = signal<SiteOption[]>([]);
  readonly siteId = signal('');
  readonly noSites = signal(false);
  readonly list = signal<SiteExclusionList | null>(null);
  readonly loadError = signal<ApiError | null>(null);
  readonly draft = signal<Draft>({ ...EMPTY });
  readonly errors = signal<Record<string, string>>({});
  readonly failure = signal<string | null>(null);
  readonly busy = signal(false);
  readonly affected = signal<AffectedOrder[] | null>(null);
  readonly removing = signal<SiteExclusion | null>(null);
  readonly reason = signal('');
  readonly reasonError = signal<string | null>(null);

  readonly siteName = computed(() => this.sites().find((x) => x.id === this.siteId())?.name ?? '');
  dateText = (x: SiteExclusion) => (x.toDate && x.toDate !== x.fromDate ? fmt(this.s.range, { from: x.fromDate, to: x.toDate }) : x.fromDate);
  effect = (x: SiteExclusion) => this.s.effects[x.affects] ?? x.affects;
  countText = (n: number) => (n === 1 ? this.s.countOne : fmt(this.s.count, { count: n }));
  zoneFoot = (zone: string) => fmt(this.s.zoneFoot, { zone });
  dateHint = (zone: string) => fmt(this.s.dateHint, { zone });
  dueLine = (o: AffectedOrder, zone: string) => fmt(this.s.dueLine, { number: o.number, date: o.dueDate ?? this.c.dash, zone });
  removeTitle = (x: SiteExclusion) => fmt(this.s.removeTitle, { name: x.name ?? this.dateText(x) });

  ngOnInit(): void {
    this.title.setTitle(this.s.pageTitle);
    void this.init();
  }

  private async init(): Promise<void> {
    const body = await this.api.get<unknown>('/sites').catch(() => []);
    const list = sitesOf(body, this.session.me()?.sites ?? []);
    this.sites.set(list);
    const pick = list.some((x) => x.id === this.session.siteId()) ? this.session.siteId() : (list[0]?.id ?? '');
    this.siteId.set(pick);
    if (!pick) {
      this.noSites.set(true);
      return;
    }
    await this.load();
  }

  async load(): Promise<void> {
    this.loadError.set(null);
    try {
      this.list.set(await this.api.get<SiteExclusionList>(`/scheduling/sites/${this.siteId()}/exclusions`));
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.loadError.set(x);
    }
  }

  pickSite(id: string): void {
    this.siteId.set(id);
    this.affected.set(null);
    this.list.set(null);
    void this.load();
  }

  set<K extends keyof Draft>(key: K, value: Draft[K]): void {
    this.draft.set({ ...this.draft(), [key]: value });
  }

  focusAdd(): void {
    document.getElementById('ce-date')?.focus();
  }

  async add(): Promise<void> {
    if (!this.canAdminister || this.busy()) return;
    const d = this.draft();
    const e: Record<string, string> = {};
    if (!d.from) e['fromDate'] = this.s.dateRequired;
    if (!d.name.trim()) e['name'] = this.s.nameRequired;
    this.errors.set(e);
    this.failure.set(null);
    this.affected.set(null);
    if (Object.keys(e).length) {
      this.focus(e);
      return;
    }
    this.busy.set(true);
    try {
      const res = await this.api.post<SiteExclusionAdded>(`/scheduling/sites/${this.siteId()}/exclusions`, {
        name: d.name.trim(), exclusionKind: d.kind, affects: d.affects, fromDate: d.from, toDate: d.to || null, repeatsYearly: false, note: null,
      });
      this.dirty.clear(this.addKey);
      this.draft.set({ ...EMPTY });
      this.affected.set(res.affectedOrders ?? []);
      this.toast.show(fmt(this.s.added, { name: res.exclusion?.name ?? d.name.trim() }));
      await this.load();
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      const fe = errorsOf(x);
      const mapped: Record<string, string> = {};
      for (const [k, v] of Object.entries(fe)) if (FIELDS[k]) mapped[k] = v;
      this.errors.set(mapped);
      if (Object.keys(mapped).length) this.focus(mapped);
      else this.failure.set(x.problem?.detail ?? Object.values(fe)[0] ?? x.message);
    } finally {
      this.busy.set(false);
    }
  }

  private focus(e: Record<string, string>): void {
    const k = Object.keys(FIELDS).find((x) => e[x]);
    if (k) setTimeout(() => document.getElementById(FIELDS[k])?.focus());
  }

  cancel(): void {
    this.dirty.clear(this.addKey);
    this.draft.set({ ...EMPTY });
    this.errors.set({});
    this.failure.set(null);
  }

  openRemove(x: SiteExclusion): void {
    if (!this.canAdminister) return;
    this.reason.set('');
    this.reasonError.set(null);
    this.removing.set(x);
  }

  closeRemove(): void {
    this.dirty.clear(this.removeKey);
    this.removing.set(null);
  }

  async remove(): Promise<void> {
    const x = this.removing();
    if (!x || this.busy()) return;
    const reason = this.reason().trim();
    if (!reason) {
      this.reasonError.set(this.c.reasonRequired);
      return;
    }
    this.busy.set(true);
    try {
      const res = await this.api.post<SiteExclusionList>(`/scheduling/sites/${this.siteId()}/exclusions/${x.id}/retire`, { reason });
      this.closeRemove();
      this.toast.show(fmt(this.s.removed, { name: x.name ?? this.dateText(x) }));
      if (res && Array.isArray(res.items)) this.list.set(res);
      else await this.load();
    } catch (y) {
      if (!(y instanceof ApiError)) throw y;
      const fe = errorsOf(y);
      this.reasonError.set(fe['reason'] ?? y.problem?.detail ?? y.message);
    } finally {
      this.busy.set(false);
    }
  }
}
