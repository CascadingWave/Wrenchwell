import { ChangeDetectionStrategy, ChangeDetectorRef, Component, OnInit, computed, inject, signal } from '@angular/core';
import { Title } from '@angular/platform-browser';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { DirtyTracker } from '../../shell/dirty';
import { Toast } from '../../shell/toast';
import { StateBanner } from '../../shell/ui';
import { uuidv7 } from '../work-orders/client-id';
import { PM_ROUTE_FORM, PM_TRIGGER_FORM } from './form-keys';
import { PmRouteStopInput, PmRouteStopView } from './ins-models';
import { ins } from './ins-strings';
import { PM_UNITS, PmScheduleInput, PmScheduleView, inputOf, numOrNull, problemErrors, refusalOf } from './pm-models';
import { pm } from './strings';

interface Option { id: string; label: string }
interface StopRow { key: string; assetId: string | null; locationId: string | null; label: string; checklistTemplateId: string; retired: boolean }
interface LookupsAnswer {
  types?: { valueId: string; label: string }[];
  priorities?: { valueId: string; label: string }[];
  locations?: { id: string; name: string; path?: string }[];
}
type RouteView = PmScheduleView & { stops?: PmRouteStopView[] | null; certificateRequired?: boolean };

/** The form field id of each server field (422 messages at their field). */
const IDS: Record<string, string> = {
  name: 'rt-name', description: 'rt-desc', workOrderTypeId: 'rt-type', priorityId: 'rt-pri', leadTimeDays: 'rt-lead', stops: 'rt-add', triggers: 'rt-every',
};

let keySeq = 0;
const nextKey = () => `s${++keySeq}`;

/**
 * scr-pm-route-form (/scheduling/routes/new and /scheduling/routes/:id; PMS-24; spec 6.3; forks K82, K87, K88). Rulings F30-F35: the
 * mockup's form (route name, the ordered stops table with Up / Down / Remove per stop, "Add stop", "Save route") with the binding spec
 * fields in the nearest place: each stop is an asset (asset search) or a location with its checklist template; the work order type,
 * priority and lead time of the generated order; the route's schedule (one calendar trigger, the PM trigger form pm-trigger: every N
 * units from a first due date; the server previews and generates, the browser computes no date). A route needs at least two stops
 * (checked before anything is posted). Saving posts a PM of kind route with Stops in order (sequence 1..n) and an empty target list:
 * POST /scheduling/pm (a UUIDv7 id) for a new route, PUT /scheduling/pm/{id} with the row version for an existing one. The mockup's
 * Location, Default crew and per-stop Expected / Minutes have no contract field and are not drawn.
 */
@Component({
  selector: 'ww-pm-route-form',
  imports: [RouterLink, StateBanner],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`
    .rt-grid{display:grid;gap:var(--ww-s3)}
    .rt-editor{border:1px dashed var(--ww-control-border);border-radius:var(--ww-r1);padding:var(--ww-s3);display:grid;gap:var(--ww-s3)}
    .rt-move{display:flex;flex-wrap:wrap;gap:var(--ww-s1)}
    td{overflow-wrap:anywhere}
    @media (max-width:600px){
      .rt-table thead{position:absolute;width:1px;height:1px;overflow:hidden;clip:rect(0 0 0 0)}
      .rt-table,.rt-table tbody,.rt-table tr,.rt-table td{display:block;width:100%}
      .rt-table tr{border:1px solid var(--ww-border);border-radius:var(--ww-r1);padding:var(--ww-s2) var(--ww-s3);margin-bottom:var(--ww-s2)}
      .rt-table td{border:0;padding:2px 0}
    }
    @media (max-width:480px){.ww-formfoot{flex-direction:column;align-items:stretch}}
  `],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li>{{ c.crumb }}</li><li><a routerLink="/scheduling/inspections">{{ c.inspections }}</a></li>
      @if (view(); as v) { <li><a [routerLink]="['/scheduling/pm', v.id]">{{ v.number }}</a></li> }
      <li aria-current="page">{{ isNew() ? s.newTitle : s.title }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ view() ? s.title + ' ' + view()!.number : s.newTitle }}</h1><p class="ww-sub">{{ s.intro }}</p></div></div>
    @if (loadError(); as e) {
      @if (e.kind === 'not-found') { <div class="ww-empty"><h2>{{ s.notFound }}</h2></div> }
      @else { <ww-state [error]="e" [what]="s.what" (retry)="load()" /> }
    } @else if (notRoute(); as v) {
      <div class="ww-banner ww-banner--hold" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9650;</span>
        <div><h2>{{ s.notRoute }}</h2><div class="ww-actions"><a class="ww-btn" [routerLink]="['/scheduling/pm', v.id]">{{ s.openPm }}</a></div></div></div>
    } @else if (ready()) {
      @let e = errors();
      @if (failure(); as f) {
        <div class="ww-banner ww-banner--error" role="alert" id="rt-fail" tabindex="-1"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
          <div><h2>{{ f }}</h2>@for (m of otherErrors(); track $index) { <p>{{ m }}</p> }</div></div>
      }
      <form class="ww-form" [attr.data-ww-form]="k.route" [attr.aria-label]="s.label" (submit)="$event.preventDefault(); save()" novalidate>
        <fieldset class="ww-fieldset" [disabled]="!!lockReason()"><legend>{{ s.definition }}</legend><div class="rt-grid">
          <div class="ww-field" [class.is-invalid]="!!e['name']"><label for="rt-name">{{ s.name }} <span class="ww-req">{{ c.req }}</span></label>
            <input class="ww-input" id="rt-name" type="text" maxlength="200" [value]="name()" (input)="name.set($any($event.target).value)"
              aria-describedby="rt-name-e" [attr.aria-invalid]="e['name'] ? 'true' : null" />
            @if (e['name']) { <span class="ww-error" id="rt-name-e">{{ e['name'] }}</span> }</div>
          <div class="ww-field" [class.is-invalid]="!!e['description']"><label for="rt-desc">{{ s.description }} <span class="ww-req">{{ c.opt }}</span></label>
            <textarea class="ww-textarea" id="rt-desc" rows="2" maxlength="2000" [value]="description()" (input)="description.set($any($event.target).value)"></textarea>
            @if (e['description']) { <span class="ww-error">{{ e['description'] }}</span> }</div>
          <div class="ww-field" [class.is-invalid]="!!e['workOrderTypeId']"><label for="rt-type">{{ s.type }} <span class="ww-req">{{ c.req }}</span></label>
            <select class="ww-select" id="rt-type" (change)="typeId.set($any($event.target).value)" aria-describedby="rt-type-e" [attr.aria-invalid]="e['workOrderTypeId'] ? 'true' : null">
              <option value="" [selected]="!typeId()">{{ c.choose }}</option>
              @for (x of types(); track x.id) { <option [value]="x.id" [selected]="x.id === typeId()">{{ x.label }}</option> }
            </select>
            @if (e['workOrderTypeId']) { <span class="ww-error" id="rt-type-e">{{ e['workOrderTypeId'] }}</span> }</div>
          <div class="ww-field" [class.is-invalid]="!!e['priorityId']"><label for="rt-pri">{{ s.priority }} <span class="ww-req">{{ c.req }}</span></label>
            <select class="ww-select" id="rt-pri" (change)="priorityId.set($any($event.target).value)" aria-describedby="rt-pri-e" [attr.aria-invalid]="e['priorityId'] ? 'true' : null">
              <option value="" [selected]="!priorityId()">{{ c.choose }}</option>
              @for (x of priorities(); track x.id) { <option [value]="x.id" [selected]="x.id === priorityId()">{{ x.label }}</option> }
            </select>
            @if (e['priorityId']) { <span class="ww-error" id="rt-pri-e">{{ e['priorityId'] }}</span> }</div>
          <div class="ww-field" [class.is-invalid]="!!e['leadTimeDays']"><label for="rt-lead">{{ s.lead }} <span class="ww-req">{{ c.opt }}</span></label>
            <input class="ww-input" id="rt-lead" type="number" min="0" step="1" [value]="lead()" (input)="lead.set($any($event.target).value)" aria-describedby="rt-lead-h rt-lead-e" />
            <span class="ww-hint" id="rt-lead-h">{{ s.leadHint }}</span>
            @if (e['leadTimeDays']) { <span class="ww-error" id="rt-lead-e">{{ e['leadTimeDays'] }}</span> }</div>
        </div></fieldset>

        <fieldset class="ww-fieldset" [disabled]="!!lockReason()"><legend>{{ s.stops }}</legend><div class="rt-grid">
          @if (stops().length) {
            <div class="ww-tablewrap"><table class="ww-table rt-table"><caption class="ww-sr">{{ s.caption }}</caption>
              <thead><tr><th scope="col">{{ s.order }}</th><th scope="col">{{ s.stop }}</th><th scope="col">{{ s.checklist }}</th><th scope="col">{{ s.actions }}</th></tr></thead>
              <tbody>@for (st of stops(); track st.key; let i = $index; let isFirst = $first; let isLast = $last) {
                <tr><td>{{ i + 1 }}</td>
                  <td>@if (st.assetId) { <a class="ww-rec" [routerLink]="['/assets', st.assetId]">{{ st.label }}</a> } @else { {{ st.label }} }
                    @if (st.retired) { <br /><span class="ww-hint">{{ s.retired }}</span> }</td>
                  <td><label class="ww-sr" [for]="'rt-ck-' + st.key">{{ checklistFor(i) }}</label>
                    <select class="ww-select" [id]="'rt-ck-' + st.key" (change)="setChecklist(st.key, $any($event.target).value)">
                      <option value="" [selected]="!st.checklistTemplateId">{{ s.noChecklist }}</option>
                      @for (x of plans(); track x.id) { <option [value]="x.id" [selected]="x.id === st.checklistTemplateId">{{ x.label }}</option> }
                    </select></td>
                  <td><div class="rt-move">
                    <button type="button" class="ww-btn ww-btn-sm" [attr.aria-label]="nameFor(s.upName, st)" [disabled]="isFirst" (click)="move(i, -1)">{{ s.up }}</button>
                    <button type="button" class="ww-btn ww-btn-sm" [attr.aria-label]="nameFor(s.downName, st)" [disabled]="isLast" (click)="move(i, 1)">{{ s.down }}</button>
                    <button type="button" class="ww-btn ww-btn-sm" [attr.aria-label]="nameFor(s.removeName, st)" (click)="remove(st.key)">{{ s.remove }}</button>
                  </div></td></tr>
              }</tbody></table></div>
            <p class="ww-hint">{{ stopCountText() }}</p>
          } @else { <p class="ww-muted">{{ s.noStops }}</p> }
          @if (e['stops']) { <span class="ww-error" id="rt-stops-e" role="alert">{{ e['stops'] }}</span> }
          @if (adding()) {
            <div class="rt-editor">
              <div class="ww-field"><label for="rt-q">{{ s.stopAsset }} <span class="ww-req">{{ c.opt }}</span></label>
                <input class="ww-input" id="rt-q" type="search" maxlength="100" [value]="query()" (input)="query.set($any($event.target).value)"
                  (keydown.enter)="$event.preventDefault(); search()" aria-describedby="rt-q-h" />
                <span class="ww-hint" id="rt-q-h">{{ s.stopAssetHint }}</span>
                <label class="ww-sr" for="rt-sel">{{ s.results }}</label>
                <select class="ww-select" id="rt-sel" (change)="pickAsset($any($event.target).value); $any($event.target).value = ''">
                  <option value="">{{ s.chooseAsset }}</option>
                  @for (r of results(); track r.id) { <option [value]="r.id">{{ r.label }}</option> }
                </select>
                <span class="ww-hint" role="status" aria-live="polite">{{ message() }}</span></div>
              @if (locations().length) {
                <div class="ww-field"><label for="rt-loc">{{ s.stopLocation }} <span class="ww-req">{{ c.opt }}</span></label>
                  <select class="ww-select" id="rt-loc" (change)="pickLocation($any($event.target).value); $any($event.target).value = ''">
                    <option value="">{{ s.chooseLocation }}</option>
                    @for (l of locations(); track l.id) { <option [value]="l.id">{{ l.label }}</option> }
                  </select></div>
              }
            </div>
          }
          <div class="ww-actions"><button type="button" class="ww-btn" id="rt-add" (click)="addStop()">{{ s.addStop }}</button></div>
        </div></fieldset>

        <fieldset class="ww-fieldset" [disabled]="!!lockReason()"><legend>{{ s.schedule }}</legend>
          @let te = triggerErrors();
          <form class="rt-editor" [attr.data-ww-form]="k.trigger" [attr.aria-label]="s.triggerLabel" (submit)="$event.preventDefault(); $event.stopPropagation()" novalidate>
            <div class="ww-field" [class.is-invalid]="!!te['intervalN']"><label for="rt-every">{{ s.every }} <span class="ww-req">{{ c.opt }}</span></label>
              <input class="ww-input" id="rt-every" type="number" min="1" step="1" [value]="every()" (input)="every.set($any($event.target).value)"
                aria-describedby="rt-every-h rt-every-e" [attr.aria-invalid]="te['intervalN'] ? 'true' : null" />
              <span class="ww-hint" id="rt-every-h">{{ s.triggerHint }}</span>
              @if (te['intervalN']) { <span class="ww-error" id="rt-every-e">{{ te['intervalN'] }}</span> }</div>
            <div class="ww-field"><label for="rt-unit">{{ s.unit }} <span class="ww-req">{{ c.opt }}</span></label>
              <select class="ww-select" id="rt-unit" (change)="unit.set($any($event.target).value)">
                @for (u of units; track u) { <option [value]="u" [selected]="u === unit()">{{ unitName(u) }}</option> }
              </select></div>
            <div class="ww-field" [class.is-invalid]="!!te['anchorDate']"><label for="rt-first">{{ s.first }} <span class="ww-req">{{ c.opt }}</span></label>
              <input class="ww-input" id="rt-first" type="date" [value]="first()" (input)="first.set($any($event.target).value)" (change)="first.set($any($event.target).value)"
                aria-describedby="rt-first-e" [attr.aria-invalid]="te['anchorDate'] ? 'true' : null" />
              @if (te['anchorDate']) { <span class="ww-error" id="rt-first-e">{{ te['anchorDate'] }}</span> }</div>
          </form>
        </fieldset>

        @if (busy()) { <div role="status" class="ww-loading">{{ c.saving }}</div> }
        <div class="ww-formfoot">
          <button class="ww-btn ww-btn--primary" type="submit" [disabled]="busy() || !!lockReason()" [attr.aria-describedby]="lockReason() ? 'rt-why' : null">{{ s.save }}</button>
          <button class="ww-btn" type="button" (click)="cancel()">{{ c.cancel }}</button>
          @if (lockReason(); as why) { <span class="ww-btn-why" id="rt-why">{{ why }}</span> }
        </div>
      </form>
    } @else {
      <div class="ww-card" role="status" aria-live="polite"><div class="ww-loading">{{ s.loading }}</div></div>
    }
  `,
})
export class PmRouteForm implements OnInit {
  readonly s = ins.route;
  readonly c = ins.common;
  readonly k = { route: PM_ROUTE_FORM, trigger: PM_TRIGGER_FORM };
  readonly units = PM_UNITS;
  private readonly api = inject(Api);
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly title = inject(Title);
  private readonly session = inject(Session);
  private readonly dirty = inject(DirtyTracker);
  private readonly toast = inject(Toast);
  private readonly cdr = inject(ChangeDetectorRef);
  /** One id per create attempt on this page (a UUIDv7, as the server requires). */
  private readonly newId = uuidv7();

  readonly id = signal<string | null>(null);
  readonly isNew = computed(() => !this.id());
  readonly ready = signal(false);
  readonly view = signal<RouteView | null>(null);
  readonly notRoute = signal<RouteView | null>(null);
  readonly loadError = signal<ApiError | null>(null);
  readonly name = signal('');
  readonly description = signal('');
  readonly typeId = signal('');
  readonly priorityId = signal('');
  readonly lead = signal('');
  readonly stops = signal<StopRow[]>([]);
  readonly every = signal('');
  readonly unit = signal('days');
  readonly first = signal('');
  private triggerId: string | null = null;
  readonly types = signal<Option[]>([]);
  readonly priorities = signal<Option[]>([]);
  readonly plans = signal<Option[]>([]);
  readonly locations = signal<Option[]>([]);
  readonly adding = signal(false);
  readonly query = signal('');
  readonly results = signal<Option[]>([]);
  readonly message = signal('');
  readonly errors = signal<Record<string, string>>({});
  readonly triggerErrors = signal<Record<string, string>>({});
  readonly otherErrors = signal<string[]>([]);
  readonly failure = signal<string | null>(null);
  readonly busy = signal(false);

  readonly lockReason = computed(() => {
    const v = this.view();
    if (!v) return this.session.can('scheduling.create') ? '' : this.s.addWhy;
    return v.state === 'retired' || (!v.allowedTransitions.includes('edit') && !v.allowedTransitions.includes('propose')) ? this.s.readOnly : '';
  });

  unitName = (u: string) => pm.unitNames[u] ?? u;
  checklistFor = (i: number) => fmt(this.s.checklistFor, { n: i + 1 });
  nameFor = (pattern: string, st: StopRow) => fmt(pattern, { name: st.label });
  stopCountText = () => fmt(this.s.stopCount, { count: this.stops().length });

  ngOnInit(): void {
    this.title.setTitle(this.s.pageTitle);
    this.id.set(this.route.snapshot.paramMap.get('id'));
    void this.load();
  }

  async load(): Promise<void> {
    this.loadError.set(null);
    const id = this.id();
    try {
      const [v, lookups] = await Promise.all([
        id ? this.api.get<RouteView>(`/scheduling/pm/${id}`) : Promise.resolve(null),
        this.api.get<LookupsAnswer>('/work-orders/lookups').catch(() => ({}) as LookupsAnswer),
      ]);
      this.types.set((lookups.types ?? []).map((x) => ({ id: x.valueId, label: x.label })));
      this.priorities.set((lookups.priorities ?? []).map((x) => ({ id: x.valueId, label: x.label })));
      this.locations.set((lookups.locations ?? []).map((x) => ({ id: x.id, label: x.path || x.name })));
      if (v && v.kind !== 'route') {
        this.notRoute.set(v);
        return;
      }
      if (v) this.fill(v);
      this.ready.set(true);
      void this.loadPlans();
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.loadError.set(x);
    }
  }

  private fill(v: RouteView): void {
    this.view.set(v);
    this.name.set(v.name);
    this.description.set(v.description ?? '');
    this.typeId.set(v.workOrderTypeId ?? '');
    this.priorityId.set(v.priorityId ?? '');
    this.lead.set(v.leadTimeDays === null || v.leadTimeDays === undefined ? '' : String(v.leadTimeDays));
    const stops = [...(v.stops ?? [])].sort((a, b) => a.sequence - b.sequence);
    this.stops.set(stops.map((x) => ({
      key: nextKey(), assetId: x.assetId, locationId: x.locationId, label: x.assetLabel ?? x.locationName ?? '', checklistTemplateId: x.checklistTemplateId ?? '',
      retired: x.assetRetired,
    })));
    // the stops' own checklists stay choosable even before (or without) the template list
    const own = new Map<string, string>();
    for (const x of stops) if (x.checklistTemplateId) own.set(x.checklistTemplateId, x.checklistTemplateName ?? x.checklistTemplateId);
    this.plans.set([...own].map(([id, label]) => ({ id, label })));
    const t = v.triggers.find((x) => x.active && x.kind === 'calendar');
    if (t?.calendar) {
      this.triggerId = t.id;
      this.every.set(String(t.calendar.intervalN ?? ''));
      this.unit.set(t.calendar.intervalUnit || 'days');
      this.first.set(t.calendar.anchorDate ?? '');
    }
  }

  /** The checklist templates (checklists.view); the stops' own templates are kept. */
  private async loadPlans(): Promise<void> {
    if (!this.session.can('checklists.view')) return;
    try {
      const r = await this.api.get<{ items: { id: string; name: string; status: string }[] }>('/checklists/templates', { pageSize: 100 });
      const list = (r.items ?? []).filter((x) => x.status !== 'retired').map((x) => ({ id: x.id, label: x.name }));
      const keep = this.plans().filter((p) => !list.some((x) => x.id === p.id));
      this.plans.set([...keep, ...list]);
    } catch {
      // the stops keep their own checklists; the list is a picker aid only
    }
  }

  // ------------------------------------------------------------------------------------------------ stops

  addStop(): void {
    this.adding.set(true);
    this.cdr.detectChanges();
    setTimeout(() => document.getElementById('rt-q')?.focus());
  }

  async search(): Promise<void> {
    const q = this.query().trim();
    if (!q) return;
    this.message.set(this.c.searching);
    try {
      const list = await this.api.get<{ id: string; name: string; tag: string }[]>('/work-orders/asset-search', { q });
      this.results.set((list ?? []).map((a) => ({ id: a.id, label: `${a.tag} ${a.name}`.trim() })));
      this.message.set(list?.length ? '' : this.c.noMatch);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.results.set([]);
      this.message.set(x.problem?.detail ?? this.c.noMatch);
    }
  }

  pickAsset(id: string): void {
    const a = this.results().find((x) => x.id === id);
    if (!a) return;
    if (this.stops().some((s) => s.assetId === id)) {
      this.message.set(this.s.duplicate);
      return;
    }
    this.push({ key: nextKey(), assetId: id, locationId: null, label: a.label, checklistTemplateId: '', retired: false });
  }

  pickLocation(id: string): void {
    const l = this.locations().find((x) => x.id === id);
    if (!l) return;
    if (this.stops().some((s) => s.locationId === id)) {
      this.message.set(this.s.duplicate);
      return;
    }
    this.push({ key: nextKey(), assetId: null, locationId: id, label: l.label, checklistTemplateId: '', retired: false });
  }

  private push(row: StopRow): void {
    this.stops.set([...this.stops(), row]);
    this.message.set('');
    this.query.set('');
    this.results.set([]);
    if (this.errors()['stops']) this.errors.set({ ...this.errors(), stops: '' });
    this.cdr.detectChanges();
    setTimeout(() => document.getElementById(`rt-ck-${row.key}`)?.focus());
  }

  setChecklist(key: string, id: string): void {
    this.stops.set(this.stops().map((s) => (s.key === key ? { ...s, checklistTemplateId: id } : s)));
  }

  move(i: number, by: number): void {
    const list = [...this.stops()];
    const j = i + by;
    if (j < 0 || j >= list.length) return;
    [list[i], list[j]] = [list[j], list[i]];
    this.stops.set(list);
  }

  remove(key: string): void {
    this.stops.set(this.stops().filter((s) => s.key !== key));
    setTimeout(() => document.getElementById('rt-add')?.focus());
  }

  // ------------------------------------------------------------------------------------------------ save

  private stopInputs(): PmRouteStopInput[] {
    return this.stops().map((s, i) => ({ assetId: s.assetId, locationId: s.locationId, checklistTemplateId: s.checklistTemplateId || null, sequence: i + 1 }));
  }

  /** The schedule as the API takes it: the existing PM's attributes kept, the route's own fields from the form, an empty target list. */
  private input(): PmScheduleInput & { stops: PmRouteStopInput[]; certificateRequired: boolean } {
    const v = this.view();
    const base: Partial<PmScheduleInput> = v ? inputOf(v) : {
      checklistTemplateId: null, workOrderTemplateId: null, procedureRevision: null, estimatedHours: null, assigneeTeamId: null, autoApprove: 'follow_type',
      openOrderPolicy: 'create_new', seasonMonths: null, activeFrom: null, activeTo: null, regulated: false, hardMaxValue: null, hardMaxUnit: null,
      earliestAllowedValue: null, earliestAllowedUnit: null, sourceCitation: null, intervalEffectiveDate: null, hardMaxAction: null, earlyCompletionRule: null,
    };
    const n = numOrNull(this.every());
    const triggers = n === null && !this.first()
      ? (v?.triggers ?? []).filter((t) => t.kind === 'calendar').map((t) => ({ id: t.id, kind: t.kind, calendar: t.calendar, params: t.params, active: false }))
      : [{ id: this.triggerId, kind: 'calendar', calendar: { intervalN: n ?? 0, intervalUnit: this.unit(), mode: 'fixed', anchorDate: this.first() || null }, params: null, active: true }];
    // a saved trigger that is not the one edited here stays as it is
    const others = (v?.triggers ?? []).filter((t) => t.id !== this.triggerId && !(n === null && !this.first() && t.kind === 'calendar'))
      .map((t) => ({ id: t.id, kind: t.kind, calendar: t.calendar, params: t.params, active: t.active }));
    return {
      ...(base as PmScheduleInput), name: this.name().trim() || null, description: this.description().trim() || null, kind: 'route',
      workOrderTypeId: this.typeId() || null, priorityId: this.priorityId() || null, leadTimeDays: numOrNull(this.lead()),
      targets: [], triggers: [...triggers, ...others], stops: this.stopInputs(), certificateRequired: v?.certificateRequired ?? false,
    };
  }

  private problems(): { e: Record<string, string>; te: Record<string, string> } {
    const e: Record<string, string> = {};
    const te: Record<string, string> = {};
    if (!this.name().trim()) e['name'] = this.s.nameRequired;
    if (this.stops().length < 2) e['stops'] = this.s.stopsRequired;
    const n = numOrNull(this.every());
    if (this.every().trim() && (n === null || n < 1 || !Number.isInteger(n))) te['intervalN'] = this.s.everyInvalid;
    if (this.every().trim() && !this.first()) te['anchorDate'] = this.s.firstRequired;
    return { e, te };
  }

  async save(): Promise<void> {
    if (this.busy() || this.lockReason()) return;
    const { e, te } = this.problems();
    this.errors.set(e);
    this.triggerErrors.set(te);
    this.otherErrors.set([]);
    const count = Object.keys(e).length + Object.keys(te).length;
    if (count) {
      this.failure.set(count === 1 ? this.c.fixOne : fmt(this.c.fix, { count }));
      const firstKey = Object.keys(IDS).find((k) => e[k]);
      setTimeout(() => document.getElementById(firstKey ? IDS[firstKey] : te['intervalN'] ? 'rt-every' : 'rt-first')?.focus());
      return;
    }
    this.failure.set(null);
    const v = this.view();
    this.busy.set(true);
    try {
      const res = v
        ? await this.api.put<RouteView>(`/scheduling/pm/${v.id}`, { schedule: this.input(), rowVersion: v.rowVersion, reason: null })
        : await this.api.post<RouteView>('/scheduling/pm', { id: this.newId, schedule: this.input() });
      this.dirty.clear(PM_ROUTE_FORM);
      this.dirty.clear(PM_TRIGGER_FORM);
      this.toast.show(fmt(v ? this.s.saved : this.s.created, { number: res.number }));
      void this.router.navigate(['/scheduling/pm', res.id]);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.refused(x);
    } finally {
      this.busy.set(false);
    }
  }

  private refused(x: ApiError): void {
    const fe = problemErrors(x);
    const mapped: Record<string, string> = {};
    const tmapped: Record<string, string> = {};
    const other: string[] = [];
    for (const [k, m] of Object.entries(fe)) {
      const t = /^triggers\[\d+\]\.(\w+)$/.exec(k);
      if (t && (t[1] === 'intervalN' || t[1] === 'anchorDate')) tmapped[t[1]] ??= m;
      else if (IDS[k] && k !== 'triggers') mapped[k] = m;
      else if (/^stops(\[\d+\])?/.test(k)) mapped['stops'] ??= m;
      else other.push(m);
    }
    this.errors.set(mapped);
    this.triggerErrors.set(tmapped);
    this.otherErrors.set(other);
    const n = Object.keys(mapped).length + Object.keys(tmapped).length + other.length;
    this.failure.set(n ? (n === 1 ? this.c.fixOne : fmt(this.c.fix, { count: n })) : `${this.s.notSaved}. ${refusalOf(x).detail}`.trim());
    setTimeout(() => document.getElementById('rt-fail')?.focus());
  }

  cancel(): void {
    this.dirty.clear(PM_ROUTE_FORM);
    this.dirty.clear(PM_TRIGGER_FORM);
    const v = this.view();
    void this.router.navigate(v ? ['/scheduling/pm', v.id] : ['/scheduling/inspections']);
  }
}
