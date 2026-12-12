import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { Title } from '@angular/platform-browser';
import { Router, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { calc } from '../../core/strings/calculations';
import { DirtyTracker } from '../../shell/dirty';
import { StatusBadge } from '../../shell/table/status-badge';
import { Toast } from '../../shell/toast';
import { StateBanner } from '../../shell/ui';
import { uuidv7 } from '../work-orders/client-id';
import { siteInstant } from '../work-orders/models';
import { CalcFields, checkFields } from './calc-fields';
import { CALC_RUN_FORM } from './form-keys';
import { CalcDescriptor, CalcParameterSet, CalcRun, calcKey, calcLabel, eventName, fieldErrorsOf, fieldOf, itemsOf } from './models';

/** The badge tone of a parameter set status. */
export function setTone(status: string): 'success' | 'warning' | 'neutral' | 'info' {
  return status === 'approved' ? 'success' : status === 'draft' ? 'info' : 'neutral';
}

/**
 * scr-calc-list (/admin/calculations; PEN-06, PEN-08; calculations.view): the calculations registered in the product (name, version, what
 * it calculates, the citation, its inputs, results and events) and the parameter sets of the organization (code, set version, status,
 * effective dates; the code opens the set). "New parameter set" needs calculations.edit; "New run" needs calculations.create and opens the
 * run form (calc-run) on this page: the calculation, an optional parameter set (else the approved set in force on the run date), the
 * declared inputs typed as text, the time it occurred and the site. A stored run opens its detail.
 */
@Component({
  selector: 'ww-calc-list',
  imports: [RouterLink, StatusBadge, StateBanner, CalcFields],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`.calc-names{margin:0;padding:0;list-style:none} .calc-run{margin:var(--ww-s4) 0}`],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li>{{ c.crumb }}</li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead">
      <div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div>
      <div class="ww-actions">
        <button type="button" class="ww-btn" [disabled]="!canEdit" [attr.aria-describedby]="canEdit ? null : 'calc-why-set'" (click)="newSet()">{{ s.newSet }}</button>
        <button type="button" class="ww-btn ww-btn--primary" [disabled]="!canCreate" [attr.aria-describedby]="canCreate ? null : 'calc-why-run'" (click)="openRun()">{{ s.newRun }}</button>
      </div>
    </div>
    @if (!canEdit) { <span class="ww-btn-why" id="calc-why-set">{{ s.newSetWhy }}</span> }
    @if (!canCreate) { <span class="ww-btn-why" id="calc-why-run">{{ s.newRunWhy }}</span> }

    @if (error(); as e) {
      @if (e.kind === 'denied') {
        <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
          <div><h2>{{ s.deniedTitle }}</h2><p>{{ s.deniedBody }}</p></div></div>
      } @else { <ww-state [error]="e" [what]="s.what" (retry)="load()" /> }
    } @else if (calcs(); as list) {
      @if (runOpen()) {
        <section class="ww-card calc-run" aria-labelledby="calc-run-h">
          <h2 id="calc-run-h">{{ r.formTitle }}</h2>
          <p class="ww-hint">{{ r.formIntro }}</p>
          @let e = runErrors();
          @if (runFailure(); as f) { <div class="ww-banner ww-banner--error" role="alert" id="calc-run-fail" tabindex="-1"><div><p>{{ f }}</p></div></div> }
          <form class="ww-form" [attr.data-ww-form]="k.CALC_RUN_FORM" [attr.aria-label]="r.formLabel" (submit)="$event.preventDefault(); run()" novalidate>
            <div class="ww-field" [class.is-invalid]="e['calculation']"><label for="cr-calc">{{ r.calculation }} <span class="ww-req">{{ c.req }}</span></label>
              <select class="ww-select" id="cr-calc" (change)="chooseCalc($any($event.target).value)" [attr.aria-invalid]="e['calculation'] ? 'true' : null" aria-describedby="cr-calc-e">
                <option value="" [selected]="!calcId()">{{ r.choose }}</option>
                @for (x of list; track key(x)) { <option [value]="key(x)" [selected]="key(x) === calcId()">{{ label(x) }}</option> }
              </select>
              @if (e['calculation']) { <span class="ww-error" id="cr-calc-e">{{ e['calculation'] }}</span> }</div>
            @if (chosen(); as ch) {
              <div class="ww-field" [class.is-invalid]="e['parameterSetCode']"><label for="cr-set">{{ r.parameterSet }} <span class="ww-req">{{ c.opt }}</span></label>
                <select class="ww-select" id="cr-set" (change)="setCode.set($any($event.target).value)" [attr.aria-invalid]="e['parameterSetCode'] ? 'true' : null" aria-describedby="cr-set-e">
                  <option value="" [selected]="!setCode()">{{ r.setAuto }}</option>
                  @for (code of setCodes(); track code) { <option [value]="code" [selected]="code === setCode()">{{ code }}</option> }
                </select>
                @if (e['parameterSetCode']) { <span class="ww-error" id="cr-set-e">{{ e['parameterSetCode'] }}</span> }</div>
              <ww-calc-fields prefix="cr-in" [fields]="inputFields()" [values]="inputs()" [errors]="e" (changed)="setInput($event.name, $event.value)" />
            }
            <div class="ww-field" [class.is-invalid]="e['occurredAt']"><label for="cr-at">{{ r.occurredAt }} <span class="ww-req">{{ c.opt }}</span></label>
              <input class="ww-input" id="cr-at" type="datetime-local" [value]="occurredAt()" (input)="occurredAt.set($any($event.target).value)"
                [attr.aria-invalid]="e['occurredAt'] ? 'true' : null" aria-describedby="cr-at-h cr-at-e" />
              <span class="ww-hint" id="cr-at-h">{{ r.occurredHint }}</span>
              @if (e['occurredAt']) { <span class="ww-error" id="cr-at-e">{{ e['occurredAt'] }}</span> }</div>
            <div class="ww-field" [class.is-invalid]="e['siteId']"><label for="cr-site">{{ r.site }} <span class="ww-req">{{ c.opt }}</span></label>
              <select class="ww-select" id="cr-site" (change)="siteId.set($any($event.target).value)" [attr.aria-invalid]="e['siteId'] ? 'true' : null" aria-describedby="cr-site-e">
                <option value="" [selected]="!siteId()">{{ r.noSite }}</option>
                @for (x of sites(); track x.id) { <option [value]="x.id" [selected]="x.id === siteId()">{{ x.name }}</option> }
              </select>
              @if (e['siteId']) { <span class="ww-error" id="cr-site-e">{{ e['siteId'] }}</span> }</div>
            <div class="ww-formfoot">
              <button class="ww-btn ww-btn--primary" type="submit" [disabled]="busy()">{{ r.run }}</button>
              <button class="ww-btn" type="button" (click)="closeRun()">{{ c.cancel }}</button>
              @if (busy()) { <span role="status" class="ww-loading">{{ r.running }}</span> }
            </div>
          </form>
        </section>
      }

      <h2>{{ s.registered }}</h2>
      @if (!list.length) { <div class="ww-empty"><h2>{{ s.noCalcs }}</h2></div> }
      @else {
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ s.registered }}</caption>
          <thead><tr><th scope="col">{{ s.name }}</th><th scope="col">{{ s.version }}</th><th scope="col">{{ s.citation }}</th><th scope="col">{{ s.inputs }}</th>
            <th scope="col">{{ s.results }}</th><th scope="col">{{ s.events }}</th></tr></thead>
          <tbody>@for (x of list; track key(x)) {
            <tr><td><b>{{ x.name }}</b>@if (x.title) { <br><span class="ww-muted">{{ x.title }}</span> }</td><td> v{{ x.version }}</td><td> {{ x.citation }}</td>
              <td> {{ names(x.inputs) }}</td><td> {{ names(x.results) }}</td><td> {{ events(x) }}</td></tr>
          }</tbody></table></div>
      }

      <h2>{{ s.sets }}</h2>
      @if (sets(); as all) {
        @if (!all.length) { <div class="ww-empty"><h2>{{ s.noSets }}</h2><p>{{ s.noSetsBody }}</p></div> }
        @else {
          <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ s.sets }}</caption>
            <thead><tr><th scope="col">{{ s.code }}</th><th scope="col">{{ s.name }}</th><th scope="col">{{ s.setVersion }}</th><th scope="col">{{ s.status }}</th>
              <th scope="col">{{ s.from }}</th><th scope="col">{{ s.to }}</th></tr></thead>
            <tbody>@for (p of all; track p.id) {
              <tr><td><a [routerLink]="['/admin/calculations/sets', p.id]">{{ p.code }}</a></td><td> {{ calcTitle(p) }}</td><td> v{{ p.setVersion }}</td>
                <td><ww-status-badge [label]="status(p.status)" [tone]="tone(p.status)" /></td><td> {{ p.effectiveFrom }}</td><td> {{ p.effectiveTo ?? c.dash }}</td></tr>
            }</tbody></table></div>
        }
      }
    } @else {
      <div class="ww-card" role="status" aria-live="polite"><div class="ww-loading">{{ s.loading }}</div></div>
    }
  `,
})
export class CalcList implements OnInit {
  readonly s = calc.list;
  readonly r = calc.run;
  readonly c = calc.common;
  readonly k = { CALC_RUN_FORM };
  private readonly api = inject(Api);
  private readonly router = inject(Router);
  private readonly title = inject(Title);
  private readonly dirty = inject(DirtyTracker);
  private readonly toast = inject(Toast);
  private readonly session = inject(Session);
  readonly canCreate = this.session.can('calculations.create');
  readonly canEdit = this.session.can('calculations.edit');

  readonly calcs = signal<CalcDescriptor[] | null>(null);
  readonly sets = signal<CalcParameterSet[] | null>(null);
  readonly error = signal<ApiError | null>(null);
  readonly sites = computed(() => (this.session.me()?.sites ?? []).filter((x) => !x.status || x.status === 'active'));

  readonly runOpen = signal(false);
  readonly calcId = signal('');
  readonly setCode = signal('');
  readonly inputs = signal<Record<string, string>>({});
  readonly occurredAt = signal('');
  readonly siteId = signal('');
  readonly runErrors = signal<Record<string, string>>({});
  readonly runFailure = signal<string | null>(null);
  readonly busy = signal(false);
  /** One operation id per run attempt: a retry of the same submit stores one run (X-Client-Operation-Id). */
  private operationId = uuidv7();

  readonly chosen = computed(() => (this.calcs() ?? []).find((x) => calcKey(x) === this.calcId()));
  readonly inputFields = computed(() => (this.chosen()?.inputs ?? []).map(fieldOf));
  readonly setCodes = computed(() => {
    const ch = this.chosen();
    if (!ch) return [];
    const codes = (this.sets() ?? []).filter((p) => p.calculation === ch.name && p.status === 'approved').map((p) => p.code);
    return [...new Set(codes)];
  });

  key = calcKey;
  label = calcLabel;
  names = (list: ({ name: string } | string)[]) => list.map((f) => fieldOf(f).name).join(', ') || this.s.none;
  events = (x: CalcDescriptor) => (x.events ?? []).map(eventName).join(', ') || this.s.none;
  status = (v: string) => calc.statuses[v] ?? v;
  tone = setTone;
  calcTitle = (p: CalcParameterSet) => {
    const d = (this.calcs() ?? []).find((x) => x.name === p.calculation && x.version === p.calculationVersion) ?? (this.calcs() ?? []).find((x) => x.name === p.calculation);
    return `${d?.title || p.calculation} (v${p.calculationVersion})`;
  };

  ngOnInit(): void {
    this.title.setTitle(this.s.pageTitle);
    void this.load();
  }

  async load(): Promise<void> {
    this.error.set(null);
    try {
      const [list, sets] = await Promise.all([
        this.api.get<CalcDescriptor[] | { items: CalcDescriptor[] }>('/calculations'),
        this.api.get<CalcParameterSet[] | { items: CalcParameterSet[] }>('/calculations/parameter-sets'),
      ]);
      this.sets.set(itemsOf(sets));
      this.calcs.set(itemsOf(list));
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.error.set(x);
    }
  }

  newSet(): void {
    if (this.canEdit) void this.router.navigate(['/admin/calculations/sets/new']);
  }

  openRun(): void {
    if (!this.canCreate) return;
    this.runErrors.set({});
    this.runFailure.set(null);
    this.runOpen.set(true);
    setTimeout(() => document.getElementById('cr-calc')?.focus());
  }

  closeRun(): void {
    this.dirty.clear(CALC_RUN_FORM);
    this.runOpen.set(false);
    this.calcId.set('');
    this.setCode.set('');
    this.inputs.set({});
    this.occurredAt.set('');
    this.siteId.set('');
  }

  chooseCalc(id: string): void {
    this.calcId.set(id);
    this.setCode.set('');
    this.inputs.set({});
    this.runErrors.set({});
  }

  setInput(name: string, value: string): void {
    this.inputs.set({ ...this.inputs(), [name]: value });
  }

  /** PEN-08: every input is checked at its field before anything is sent; the decimal text is sent exactly as typed. */
  async run(): Promise<void> {
    if (this.busy()) return;
    const ch = this.chosen();
    const e: Record<string, string> = ch ? checkFields(this.inputFields(), this.inputs(), this.r.required) : { calculation: this.r.calcRequired };
    this.runErrors.set(e);
    this.runFailure.set(null);
    const n = Object.keys(e).length;
    if (n || !ch) {
      this.runFailure.set(n === 1 ? this.r.fixOne : fmt(this.r.fix, { count: n }));
      const first = Object.keys(e)[0];
      setTimeout(() => document.getElementById(first === 'calculation' ? 'cr-calc' : `cr-in-${first}`)?.focus());
      return;
    }
    const zone = this.sites().find((x) => x.id === this.siteId())?.timeZone ?? this.session.me()?.organization.defaultTimeZone ?? 'UTC';
    const values: Record<string, string> = {};
    for (const f of this.inputFields()) {
      const v = this.inputs()[f.name];
      if (v !== undefined && v !== '') values[f.name] = v;
    }
    this.busy.set(true);
    try {
      const res = await this.api.post<CalcRun>('/calculations/runs', {
        calculation: ch.name, version: ch.version, inputs: values,
        // an empty "Occurred at" means now (the hint says so); the server needs the business time to pick the parameter set in force
        occurredAt: siteInstant(this.occurredAt(), zone) ?? new Date().toISOString(), siteId: this.siteId() || null,
        subjectKind: null, subjectId: null, seriesKey: null, parameterSetCode: this.setCode() || null,
      }, { 'X-Client-Operation-Id': this.operationId });
      this.operationId = uuidv7();
      this.dirty.clear(CALC_RUN_FORM);
      this.toast.show(this.r.stored);
      void this.router.navigate(['/admin/calculations/runs', res.id]);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      const fe = fieldErrorsOf(x);
      const known = new Set([...this.inputFields().map((f) => f.name), 'calculation', 'parameterSetCode', 'occurredAt', 'siteId']);
      const mapped: Record<string, string> = {};
      for (const [key, v] of Object.entries(fe)) if (known.has(key)) mapped[key] = v;
      this.runErrors.set(mapped);
      const other = Object.entries(fe).filter(([key]) => !known.has(key)).map(([, v]) => v);
      this.runFailure.set(`${this.r.notRun}. ${[x.problem?.detail, ...other].filter(Boolean).join(' ')}`.trim());
      setTimeout(() => document.getElementById('calc-run-fail')?.focus());
    } finally {
      this.busy.set(false);
    }
  }
}
