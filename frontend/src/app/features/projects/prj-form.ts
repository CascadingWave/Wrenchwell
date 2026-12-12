import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { Title } from '@angular/platform-browser';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { DirtyTracker } from '../../shell/dirty';
import { Toast } from '../../shell/toast';
import { StateBanner } from '../../shell/ui';
import { uuidv7 } from '../work-orders/client-id';
import { Project, detailOf, fieldErrors, itemsOf } from './prj-models';
import { prj } from './prj-strings';

type Errors = Partial<Record<'name' | 'description' | 'ownerUserId' | 'siteIds' | 'plannedStart' | 'plannedEnd' | 'plannedBudgetCost' | 'plannedHours' | 'budgetRef', string>>;

/**
 * scr-prj-form (/projects/new, /projects/:id/edit; WOM-61, spec 5.1 and 10; data-ww-form prj-form): name, description, owner, sites (at least
 * one), planned start and end (local dates, end not before start), planned budget (only with work_orders.view_costs: money needs the cost
 * permission), planned hours, a free reference. A new project is saved as a Draft with a client UUIDv7 (idempotent create, spec 3.6); an edit
 * sends the row version (412: someone else changed it). Errors are shown at their fields.
 */
@Component({
  selector: 'ww-prj-form',
  imports: [RouterLink, StateBanner],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`.prj-sites{border:0;padding:0;margin:0}.prj-sites legend{font-weight:600;margin-bottom:var(--ww-s1)}.prj-row{display:flex;flex-wrap:wrap;gap:var(--ww-s3)}.prj-row > .ww-field{flex:1 1 180px}`],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li>{{ c.workOrders }}</li><li><a routerLink="/projects">{{ c.projects }}</a></li><li aria-current="page">{{ heading() }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ heading() }}</h1><p class="ww-sub">{{ s.intro }}</p></div></div>
    @if (loadError(); as e) { <ww-state [error]="e" [what]="d.what" (retry)="load()" /> }
    @else if (ready()) {
      @let e = errors();
      <form class="ww-form ww-card" [attr.data-ww-form]="formKey" [attr.aria-label]="s.formLabel" (submit)="$event.preventDefault(); save()" novalidate>
        @if (failure(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ s.saveFailed }}</h2><p>{{ f }}</p></div></div> }
        <div class="ww-field" [class.is-invalid]="!!e.name"><label for="prj-name">{{ s.name }} <span class="ww-req">{{ c.req }}</span></label>
          <input class="ww-input" id="prj-name" maxlength="200" [value]="name()" (input)="name.set($any($event.target).value)"
            [attr.aria-invalid]="e.name ? 'true' : null" [attr.aria-describedby]="e.name ? 'prj-name-h prj-name-e' : 'prj-name-h'">
          <span class="ww-hint" id="prj-name-h">{{ s.nameHint }}</span>
          @if (e.name) { <span class="ww-error" id="prj-name-e">{{ e.name }}</span> }</div>
        <div class="ww-field" [class.is-invalid]="!!e.description"><label for="prj-desc">{{ s.description }} <span class="ww-req">{{ c.opt }}</span></label>
          <textarea class="ww-textarea" id="prj-desc" rows="3" maxlength="2100" [value]="description()" (input)="description.set($any($event.target).value)"
            [attr.aria-invalid]="e.description ? 'true' : null" [attr.aria-describedby]="e.description ? 'prj-desc-e' : null"></textarea>
          @if (e.description) { <span class="ww-error" id="prj-desc-e">{{ e.description }}</span> }</div>
        <div class="ww-field" [class.is-invalid]="!!e.ownerUserId"><label for="prj-owner">{{ s.owner }} <span class="ww-req">{{ c.req }}</span></label>
          <select class="ww-select" id="prj-owner" (change)="owner.set($any($event.target).value)"
            [attr.aria-invalid]="e.ownerUserId ? 'true' : null" [attr.aria-describedby]="e.ownerUserId ? 'prj-owner-e' : null">
            <option value="" [selected]="!owner()">{{ s.chooseOwner }}</option>
            @for (u of users(); track u.id) { <option [value]="u.id" [selected]="owner() === u.id">{{ u.name }}</option> }
          </select>
          @if (e.ownerUserId) { <span class="ww-error" id="prj-owner-e">{{ e.ownerUserId }}</span> }</div>
        <fieldset class="ww-field prj-sites" [class.is-invalid]="!!e.siteIds" aria-describedby="prj-sites-h">
          <legend>{{ s.sites }} <span class="ww-req">{{ c.req }}</span></legend>
          @for (site of siteOptions(); track site.id) {
            <label class="ww-check" [for]="'prj-site-' + site.id"><input type="checkbox" [id]="'prj-site-' + site.id" [checked]="sites().includes(site.id)"
              (change)="toggleSite(site.id, $any($event.target).checked)"> {{ site.name }}</label>
          }
          <span class="ww-hint" id="prj-sites-h">{{ s.sitesHint }}</span>
          @if (e.siteIds) { <span class="ww-error" role="alert">{{ e.siteIds }}</span> }
        </fieldset>
        <div class="prj-row">
          <div class="ww-field" [class.is-invalid]="!!e.plannedStart"><label for="prj-start">{{ s.start }} <span class="ww-req">{{ c.opt }}</span></label>
            <input class="ww-input" id="prj-start" type="date" [value]="start()" (input)="start.set($any($event.target).value)" (change)="start.set($any($event.target).value)"
              [attr.aria-invalid]="e.plannedStart ? 'true' : null" [attr.aria-describedby]="e.plannedStart ? 'prj-start-e' : null">
            @if (e.plannedStart) { <span class="ww-error" id="prj-start-e">{{ e.plannedStart }}</span> }</div>
          <div class="ww-field" [class.is-invalid]="!!e.plannedEnd"><label for="prj-end">{{ s.end }} <span class="ww-req">{{ c.opt }}</span></label>
            <input class="ww-input" id="prj-end" type="date" [value]="end()" (input)="end.set($any($event.target).value)" (change)="end.set($any($event.target).value)"
              [attr.aria-invalid]="e.plannedEnd ? 'true' : null" [attr.aria-describedby]="e.plannedEnd ? 'prj-end-e' : null">
            @if (e.plannedEnd) { <span class="ww-error" id="prj-end-e">{{ e.plannedEnd }}</span> }</div>
        </div>
        <div class="prj-row">
          @if (canSeeCosts) {
            <div class="ww-field" [class.is-invalid]="!!e.plannedBudgetCost"><label for="prj-budget">{{ s.budget }} <span class="ww-req">{{ c.opt }}</span></label>
              <input class="ww-input" id="prj-budget" inputmode="decimal" [value]="budget()" (input)="budget.set($any($event.target).value)"
                [attr.aria-invalid]="e.plannedBudgetCost ? 'true' : null" [attr.aria-describedby]="e.plannedBudgetCost ? 'prj-budget-e' : null">
              @if (e.plannedBudgetCost) { <span class="ww-error" id="prj-budget-e">{{ e.plannedBudgetCost }}</span> }</div>
          }
          <div class="ww-field" [class.is-invalid]="!!e.plannedHours"><label for="prj-hours">{{ s.hours }} <span class="ww-req">{{ c.opt }}</span></label>
            <input class="ww-input" id="prj-hours" inputmode="decimal" [value]="hours()" (input)="hours.set($any($event.target).value)"
              [attr.aria-invalid]="e.plannedHours ? 'true' : null" [attr.aria-describedby]="e.plannedHours ? 'prj-hours-e' : null">
            @if (e.plannedHours) { <span class="ww-error" id="prj-hours-e">{{ e.plannedHours }}</span> }</div>
        </div>
        <div class="ww-field" [class.is-invalid]="!!e.budgetRef"><label for="prj-ref">{{ s.reference }} <span class="ww-req">{{ c.opt }}</span></label>
          <input class="ww-input" id="prj-ref" maxlength="80" [value]="ref()" (input)="ref.set($any($event.target).value)"
            [attr.aria-invalid]="e.budgetRef ? 'true' : null" [attr.aria-describedby]="e.budgetRef ? 'prj-ref-h prj-ref-e' : 'prj-ref-h'">
          <span class="ww-hint" id="prj-ref-h">{{ s.referenceHint }}</span>
          @if (e.budgetRef) { <span class="ww-error" id="prj-ref-e">{{ e.budgetRef }}</span> }</div>
        <div class="ww-formfoot">
          <a class="ww-btn" [routerLink]="editId ? ['/projects', editId] : ['/projects']">{{ c.cancel }}</a>
          <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ editId ? s.saveEdit : s.save }}</button>
        </div>
      </form>
    } @else { <div class="ww-card" role="status" aria-live="polite"><div class="ww-loading">{{ c.loading }}</div></div> }
  `,
})
export class PrjForm implements OnInit {
  readonly s = prj.form;
  readonly c = prj.common;
  readonly d = prj.detail;
  readonly formKey = 'prj-form';
  private readonly api = inject(Api);
  private readonly session = inject(Session);
  private readonly router = inject(Router);
  private readonly toast = inject(Toast);
  private readonly dirty = inject(DirtyTracker);
  private readonly title = inject(Title);
  readonly editId = inject(ActivatedRoute).snapshot.paramMap.get('id');
  readonly canSeeCosts = this.session.can('work_orders.view_costs');
  private readonly clientId = uuidv7();

  readonly ready = signal(false);
  readonly loadError = signal<ApiError | null>(null);
  readonly failure = signal<string | null>(null);
  readonly busy = signal(false);
  readonly errors = signal<Errors>({});
  readonly project = signal<Project | null>(null);
  readonly users = signal<{ id: string; name: string }[]>([]);
  readonly name = signal('');
  readonly description = signal('');
  readonly owner = signal('');
  readonly sites = signal<string[]>([]);
  readonly start = signal('');
  readonly end = signal('');
  readonly budget = signal('');
  readonly hours = signal('');
  readonly ref = signal('');

  readonly heading = computed(() => (this.editId ? fmt(this.s.titleEdit, { code: this.project()?.code ?? '' }) : this.s.titleNew));
  readonly siteOptions = computed(() => {
    const mine = (this.session.me()?.sites ?? []).map((x) => ({ id: x.id, name: x.name }));
    const p = this.project();
    for (const [i, id] of (p?.siteIds ?? []).entries()) if (!mine.some((m) => m.id === id)) mine.push({ id, name: p?.siteNames?.[i] ?? id });
    return mine;
  });

  ngOnInit(): void {
    this.title.setTitle(this.s.pageTitle);
    void this.load();
  }

  async load(): Promise<void> {
    this.loadError.set(null);
    const me = this.session.me();
    const people = this.api.get<unknown>('/users', { pageSize: 200, status: 'active' }).catch(() => ({ items: [] }));
    try {
      if (this.editId) {
        const p = await this.api.get<Project>(`/projects/${this.editId}`);
        this.project.set(p);
        this.name.set(p.name);
        this.description.set(p.description ?? '');
        this.owner.set(p.ownerUserId);
        this.sites.set([...p.siteIds]);
        this.start.set(p.plannedStart ?? '');
        this.end.set(p.plannedEnd ?? '');
        this.budget.set(p.plannedBudgetCost === null || p.plannedBudgetCost === undefined ? '' : String(p.plannedBudgetCost));
        this.hours.set(p.plannedHours === null ? '' : String(p.plannedHours));
        this.ref.set(p.budgetRef ?? '');
      } else {
        const site = this.session.siteId();
        if (site) this.sites.set([site]);
      }
      const list = itemsOf<{ id: string; fullName?: string; name?: string }>(await people).map((u) => ({ id: u.id, name: u.fullName ?? u.name ?? u.id }));
      if (me && !list.some((u) => u.id === me.user.id)) list.push({ id: me.user.id, name: me.user.name });
      const p = this.project();
      if (p && !list.some((u) => u.id === p.ownerUserId)) list.push({ id: p.ownerUserId, name: p.ownerName });
      this.users.set(list);
      this.ready.set(true);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.loadError.set(x);
    }
  }

  toggleSite(id: string, on: boolean): void {
    this.sites.set(on ? [...new Set([...this.sites(), id])] : this.sites().filter((s) => s !== id));
  }

  private amount(v: string): number | null | 'bad' {
    const t = v.trim().replace(/,/g, '');
    if (!t) return null;
    const n = Number(t);
    return Number.isFinite(n) && n >= 0 ? n : 'bad';
  }

  private validate(): Errors {
    const e: Errors = {};
    const name = this.name().trim();
    if (!name) e.name = this.s.nameRequired;
    else if (name.length < 3 || name.length > 120) e.name = this.s.nameLength;
    if (this.description().trim().length > 2000) e.description = this.s.descriptionLong;
    if (!this.owner()) e.ownerUserId = this.s.ownerRequired;
    if (!this.sites().length) e.siteIds = this.s.sitesRequired;
    if (this.start() && this.end() && this.end() < this.start()) e.plannedEnd = this.s.endBefore;
    if (this.canSeeCosts && this.amount(this.budget()) === 'bad') e.plannedBudgetCost = this.s.negative;
    if (this.amount(this.hours()) === 'bad') e.plannedHours = this.s.negative;
    if (this.ref().trim().length > 60) e.budgetRef = this.s.referenceLong;
    return e;
  }

  async save(): Promise<void> {
    if (this.busy()) return;
    this.failure.set(null);
    const e = this.validate();
    this.errors.set(e);
    if (Object.keys(e).length) {
      setTimeout(() => (document.querySelector('form[data-ww-form="prj-form"] [aria-invalid="true"]') as HTMLElement | null)?.focus());
      return;
    }
    const body = {
      id: this.editId ? undefined : this.clientId, name: this.name().trim(), description: this.description().trim() || null, ownerUserId: this.owner(),
      siteIds: this.sites(), plannedStart: this.start() || null, plannedEnd: this.end() || null,
      plannedBudgetCost: this.canSeeCosts ? this.amount(this.budget()) : null, plannedHours: this.amount(this.hours()), budgetRef: this.ref().trim() || null,
    };
    this.busy.set(true);
    try {
      const saved = this.editId
        ? await this.api.put<Project>(`/projects/${this.editId}`, { ...body, rowVersion: this.project()?.rowVersion })
        : await this.api.post<Project>('/projects', body);
      this.dirty.clear(this.formKey);
      this.toast.show(fmt(this.editId ? this.s.saved : this.s.created, { code: saved.code, name: saved.name }));
      await this.router.navigate(['/projects', saved.id]);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      const fe = fieldErrors(x) as Errors;
      if (Object.keys(fe).length) this.errors.set(fe);
      else this.failure.set(x.status === 412 ? this.s.conflict : detailOf(x, this.s.saveFailed));
    } finally {
      this.busy.set(false);
    }
  }
}
