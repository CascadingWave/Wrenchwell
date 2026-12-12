import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { Title } from '@angular/platform-browser';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { DirtyTracker } from '../../shell/dirty';
import { Toast } from '../../shell/toast';
import { StateBanner } from '../../shell/ui';
import { todayIn } from '../assets/models';
import { WoDialog } from '../work-orders/dialog';
import { ConfigListView } from '../work-orders/models';
import { PLN_AVAILABILITY_REMOVE_FORM, PLN_HOURS_FORM, PLN_LEAVE_FORM } from './form-keys';
import { AvailabilityEntry, Period, WEEKDAYS, WeeklyPattern, addDays, fieldErrorsOf, hoursText, listOf, periodHours, planningList } from './pln-models';
import { CraftCapacity, CraftItem, CraftsView, craftHours } from './pln-models-r6b';
import { pl7 } from './pln-strings-r6b';
import { pl6 } from './pln-strings';

interface Person { id: string; name: string }
interface LeaveDraft { from: string; to: string; type: string; fromTime: string; toTime: string; note: string }

/** The leave types of spec 4.3, used only when the "Leave type" configuration list cannot be read. */
const SPEC_LEAVE_TYPES = ['vacation', 'sick', 'training', 'other'];
const EMPTY_LEAVE: LeaveDraft = { from: '', to: '', type: '', fromTime: '', toTime: '', note: '' };

function blankPattern(): WeeklyPattern {
  const out: WeeklyPattern = {};
  for (const d of WEEKDAYS) out[d] = [{ start: '', end: '' }];
  return out;
}

/**
 * scr-pln-availability (/scheduling/availability; PLN-03, spec 4.3, 6.2, 7.6; K104, K108): per person, the working-hours template (a weekly
 * pattern with several periods per day and an effective-from date; pln-hours) and leave entries (type, from, to, optional times, private note;
 * pln-leave), and Remove with a reason (the entry stays readable). A template is never overlapped for one person; the server's overlap refusal
 * is shown at the field. Without scheduling.availability every save and remove is disabled with the reason.
 */
@Component({
  selector: 'ww-pln-availability',
  imports: [StateBanner, WoDialog],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`
    .av-periods{display:flex;flex-wrap:wrap;gap:var(--ww-s2);align-items:center}
    .av-period{display:inline-flex;gap:4px;align-items:center}
    .av-period input{width:auto;min-width:7rem}
    .pln-tz{font-size:12px;color:var(--ww-mid);border:1px solid var(--ww-border);border-radius:4px;padding:0 4px;margin-left:2px}
  `],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li>{{ c.crumb }}</li><li aria-current="page">{{ s.crumb }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div></div>
    @if (!canEdit) { <p id="av-ro"><span class="ww-chip ww-chip--info">{{ c.readOnly }}</span> {{ s.readOnlyBody }}</p> }
    <div class="ww-field"><label for="av-person">{{ c.person }} <span class="ww-req">{{ c.req }}</span></label>
      <select class="ww-select" id="av-person" (change)="pickPerson($any($event.target).value)">
        <option value="" [selected]="!userId()">{{ s.choosePerson }}</option>
        @for (p of people(); track p.id) { <option [value]="p.id" [selected]="p.id === userId()">{{ p.name }}</option> }
      </select></div>
    @if (!userId()) {
      <p class="ww-muted">{{ s.pickFirst }}</p>
    } @else if (loadError(); as e) {
      @if (e.kind === 'denied') {
        <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
          <div><h2>{{ s.deniedTitle }}</h2><p>{{ s.deniedBody }}</p></div></div>
      } @else { <ww-state [error]="e" [what]="s.what" (retry)="load()" /> }
    } @else if (entries(); as list) {
      @let he = hourErrors();
      <h2>{{ s.hours }}</h2>
      @if (!template()) { <p class="ww-muted">{{ s.noTemplate }}</p> }
      @if (hoursFailure(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ s.failed }}</h2><p>{{ f }}</p></div></div> }
      <form class="ww-form" [attr.data-ww-form]="hoursKey" [attr.aria-label]="s.hoursLabel" (submit)="$event.preventDefault(); saveHours()" novalidate>
        <div class="ww-field" [class.is-invalid]="!!he['effectiveFrom']"><label for="av-eff">{{ s.effectiveFrom }} <span class="ww-req">{{ c.req }}</span></label>
          <input class="ww-input" id="av-eff" type="date" [value]="effectiveFrom()" (input)="setEffective($any($event.target).value)" (change)="setEffective($any($event.target).value)"
            [disabled]="!canEdit" [attr.aria-invalid]="he['effectiveFrom'] ? 'true' : null" aria-describedby="av-eff-h av-eff-e" />
          <span class="ww-hint" id="av-eff-h">{{ s.effectiveHint }} {{ zoneHint() }}</span>
          @if (he['effectiveFrom']) { <span class="ww-error" id="av-eff-e">{{ he['effectiveFrom'] }}</span> }</div>
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ s.hours }}</caption>
          <thead><tr><th scope="col">{{ s.day }}</th><th scope="col">{{ s.periods }}</th><th scope="col">{{ s.available }}</th></tr></thead>
          <tbody>@for (d of days; track d) {
            <tr [class.is-invalid]="!!he[d]"><th scope="row">{{ s.days[d] }}</th>
              <td><div class="av-periods">
                @for (p of pattern()[d]; track $index; let i = $index) {
                  <span class="av-period">
                    <input class="ww-input" type="time" [value]="p.start" [attr.aria-label]="periodLabel('start', d, i)" [disabled]="!canEdit" (input)="setPeriod(d, i, 'start', $any($event.target).value)" (change)="setPeriod(d, i, 'start', $any($event.target).value)" />
                    <span aria-hidden="true">-</span>
                    <input class="ww-input" type="time" [value]="p.end" [attr.aria-label]="periodLabel('end', d, i)" [disabled]="!canEdit" (input)="setPeriod(d, i, 'end', $any($event.target).value)" (change)="setPeriod(d, i, 'end', $any($event.target).value)" />
                    @if (i > 0 && canEdit) { <button type="button" class="ww-btn ww-btn-sm" [attr.aria-label]="removePeriodLabel(d, i)" (click)="removePeriod(d, i)">{{ s.removePeriod }}</button> }
                  </span>
                }
                @if (canEdit) { <button type="button" class="ww-btn ww-btn-sm" [attr.aria-label]="addPeriodLabel(d)" (click)="addPeriod(d)">{{ s.addPeriod }}</button> }
              </div>
                @if (he[d]) { <span class="ww-error">{{ he[d] }}</span> }</td>
              <td> {{ dayHours(d) }}</td></tr>
          }</tbody></table>
          <div class="ww-listfoot"><span>{{ weeklyText() }}</span><span>{{ zoneFoot() }}</span></div></div>
        <div class="ww-formfoot">
          <button class="ww-btn" type="button" (click)="resetHours()">{{ c.cancel }}</button>
          <button class="ww-btn ww-btn--primary" type="submit" [disabled]="!canEdit || busy()" [attr.aria-describedby]="canEdit ? null : 'av-ro'">{{ s.saveHours }}</button>
        </div>
      </form>

      <h2>{{ s.leave }}</h2>
      @if (leaves().length) {
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ s.leaveCaption }}</caption>
          <thead><tr><th scope="col">{{ s.dates }}</th><th scope="col">{{ s.type }}</th><th scope="col">{{ s.note }}</th><th scope="col">{{ s.actions }}</th></tr></thead>
          <tbody>@for (x of leaves(); track x.id) {
            <tr><td> {{ leaveDates(x) }} <span class="pln-tz">{{ zone() }}</span></td><td> {{ typeLabel(x) }}</td><td> {{ x.reasonText ?? c.dash }}</td>
              <td><button type="button" class="ww-btn ww-btn-sm" [disabled]="!canEdit" [attr.aria-describedby]="canEdit ? null : 'av-ro'" (click)="openRemove(x)">{{ s.remove }}</button></td></tr>
          }</tbody></table>
          <div class="ww-listfoot"><span role="status">{{ leaveCount() }}</span><span>{{ zoneFoot() }}</span></div></div>
      } @else {
        <div class="ww-empty"><h3>{{ s.noLeave }}</h3><p>{{ s.noLeaveBody }}</p></div>
      }
      @if (canEdit) {
        @let le = leaveErrors();
        <h2>{{ s.addLeave }}</h2>
        @if (leaveFailure(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ s.failed }}</h2><p>{{ f }}</p></div></div> }
        <form class="ww-form" [attr.data-ww-form]="leaveKey" [attr.aria-label]="s.leaveLabel" (submit)="$event.preventDefault(); saveLeave()" novalidate>
          <div class="ww-field" [class.is-invalid]="!!le['from']"><label for="av-from">{{ s.from }} <span class="ww-req">{{ c.req }}</span></label>
            <input class="ww-input" id="av-from" type="date" [value]="leave().from" (input)="setLeave('from', $any($event.target).value)" (change)="setLeave('from', $any($event.target).value)"
              [attr.aria-invalid]="le['from'] ? 'true' : null" aria-describedby="av-from-h av-from-e" />
            <span class="ww-hint" id="av-from-h">{{ zoneHint() }}</span>
            @if (le['from']) { <span class="ww-error" id="av-from-e">{{ le['from'] }}</span> }</div>
          <div class="ww-field" [class.is-invalid]="!!le['to']"><label for="av-to">{{ s.to }} <span class="ww-req">{{ c.req }}</span></label>
            <input class="ww-input" id="av-to" type="date" [value]="leave().to" (input)="setLeave('to', $any($event.target).value)" (change)="setLeave('to', $any($event.target).value)"
              [attr.aria-invalid]="le['to'] ? 'true' : null" aria-describedby="av-to-e" />
            @if (le['to']) { <span class="ww-error" id="av-to-e">{{ le['to'] }}</span> }</div>
          <div class="ww-field" [class.is-invalid]="!!le['type']"><label for="av-kind">{{ s.type }} <span class="ww-req">{{ c.req }}</span></label>
            <select class="ww-select" id="av-kind" (change)="setLeave('type', $any($event.target).value)" [attr.aria-invalid]="le['type'] ? 'true' : null" aria-describedby="av-kind-e">
              <option value="" [selected]="!leave().type">{{ s.chooseType }}</option>
              @for (t of leaveTypes(); track t.code) { <option [value]="t.code" [selected]="t.code === leave().type">{{ t.label }}</option> }
            </select>
            @if (le['type']) { <span class="ww-error" id="av-kind-e">{{ le['type'] }}</span> }</div>
          <div class="ww-field"><label for="av-from-t">{{ s.fromTime }} <span class="ww-req">{{ c.opt }}</span></label>
            <input class="ww-input" id="av-from-t" type="time" [value]="leave().fromTime" (input)="setLeave('fromTime', $any($event.target).value)" aria-describedby="av-time-h" />
            <span class="ww-hint" id="av-time-h">{{ s.timeHint }}</span></div>
          <div class="ww-field"><label for="av-to-t">{{ s.toTime }} <span class="ww-req">{{ c.opt }}</span></label>
            <input class="ww-input" id="av-to-t" type="time" [value]="leave().toTime" (input)="setLeave('toTime', $any($event.target).value)" /></div>
          <div class="ww-field"><label for="av-note">{{ s.noteLabel }} <span class="ww-req">{{ c.opt }}</span></label>
            <input class="ww-input" id="av-note" type="text" maxlength="500" [value]="leave().note" (input)="setLeave('note', $any($event.target).value)" aria-describedby="av-note-h" />
            <span class="ww-hint" id="av-note-h">{{ s.noteHint }}</span></div>
          <div class="ww-formfoot">
            <button class="ww-btn" type="button" (click)="resetLeave()">{{ c.cancel }}</button>
            <button class="ww-btn ww-btn--primary" type="submit" [disabled]="busy()">{{ s.saveLeave }}</button>
          </div>
        </form>
      }
      @if (removing(); as r) {
        <ww-wo-dialog [heading]="s.removeTitle" [intro]="s.removeIntro" (dismissed)="closeRemove()">
          <form class="ww-form" [attr.data-ww-form]="removeKey" (submit)="$event.preventDefault(); remove()" novalidate>
            <div class="ww-field" [class.is-invalid]="!!removeError()"><label for="av-rm-why">{{ c.reason }} <span class="ww-req">{{ c.req }}</span></label>
              <textarea class="ww-textarea" id="av-rm-why" rows="3" maxlength="500" [value]="removeReason()" (input)="removeReason.set($any($event.target).value)"
                [attr.aria-invalid]="removeError() ? 'true' : null" aria-describedby="av-rm-e"></textarea>
              @if (removeError(); as re) { <span class="ww-error" id="av-rm-e">{{ re }}</span> }</div>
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
    <!-- Run 4 R6b (PLN-15, K126, K127): crafts per person with the primary marked, and the capacity by craft of the next 4 weeks -->
    <section class="av-crafts" aria-labelledby="av-crafts-h">
      <h2 id="av-crafts-h">{{ k.title }}</h2>
      <p class="ww-hint">{{ k.intro }}</p>
      @if (craftsError()) {
        <p class="ww-muted">{{ k.unavailable }}</p>
      } @else if (crafts(); as cv) {
        @if (cv.people.length) {
          <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ k.caption }}</caption>
            <thead><tr><th scope="col">{{ k.person }}</th><th scope="col">{{ k.crafts }}</th></tr></thead>
            <tbody>@for (p of cv.people; track p.userId) {
              <tr><th scope="row">{{ p.name ?? p.userName ?? '' }}</th><td> {{ craftList(p.crafts) }}</td></tr>
            }</tbody></table></div>
        } @else { <p class="ww-muted">{{ k.none }}</p> }
        <h3>{{ k.capacity }}</h3>
        @if (cv.capacityByCraft.length) {
          <ul class="av-craft-cap">@for (c of cv.capacityByCraft; track c.craft) { <li>{{ capacityLine(c) }}</li> }</ul>
        } @else { <p class="ww-muted">{{ k.noCapacity }}</p> }
        <p class="ww-hint">{{ zoneFoot() }}</p>
      } @else {
        <p class="ww-loading" role="status">{{ k.loading }}</p>
      }
    </section>
  `,
})
export class PlnAvailability implements OnInit {
  readonly s = pl6.av;
  readonly k = pl7.crafts;
  readonly c = pl6.common;
  readonly hoursKey = PLN_HOURS_FORM;
  readonly leaveKey = PLN_LEAVE_FORM;
  readonly removeKey = PLN_AVAILABILITY_REMOVE_FORM;
  readonly days = WEEKDAYS;
  private readonly api = inject(Api);
  private readonly session = inject(Session);
  private readonly dirty = inject(DirtyTracker);
  private readonly toast = inject(Toast);
  private readonly title = inject(Title);
  readonly canEdit = this.session.can('scheduling.availability');

  readonly people = signal<Person[]>([]);
  readonly userId = signal('');
  readonly entries = signal<AvailabilityEntry[] | null>(null);
  readonly loadError = signal<ApiError | null>(null);
  readonly leaveTypes = signal<{ code: string; label: string }[]>(SPEC_LEAVE_TYPES.map((code) => ({ code, label: pl6.av.leaveTypeNames[code] ?? code })));
  readonly pattern = signal<WeeklyPattern>(blankPattern());
  readonly effectiveFrom = signal('');
  readonly hourErrors = signal<Record<string, string>>({});
  readonly hoursFailure = signal<string | null>(null);
  readonly leave = signal<LeaveDraft>({ ...EMPTY_LEAVE });
  readonly leaveErrors = signal<Record<string, string>>({});
  readonly leaveFailure = signal<string | null>(null);
  readonly removing = signal<AvailabilityEntry | null>(null);
  readonly crafts = signal<CraftsView | null>(null);
  readonly craftsError = signal(false);
  readonly removeReason = signal('');
  readonly removeError = signal<string | null>(null);
  readonly busy = signal(false);
  private seq = 0;

  readonly zone = computed(() => {
    const me = this.session.me();
    const sites = me?.sites ?? [];
    return sites.find((x) => x.id === this.session.siteId())?.timeZone ?? sites[0]?.timeZone ?? me?.organization.defaultTimeZone ?? 'UTC';
  });
  readonly zoneHint = computed(() => fmt(this.c.zoneHint, { zone: this.zone() }));
  readonly zoneFoot = computed(() => fmt(this.c.zoneFoot, { zone: this.zone() }));
  /** The person's working-hours template in force: the active one with the latest effective-from date. */
  readonly template = computed(() => (this.entries() ?? []).filter((x) => x.kind === 'working_hours' && x.state === 'active')
    .sort((a, b) => (b.effectiveFrom ?? '').localeCompare(a.effectiveFrom ?? ''))[0] ?? null);
  readonly leaves = computed(() => (this.entries() ?? []).filter((x) => x.kind === 'leave' && x.state === 'active')
    .sort((a, b) => (a.startsLocal ?? a.effectiveFrom ?? '').localeCompare(b.startsLocal ?? b.effectiveFrom ?? '')));
  readonly weeklyText = computed(() => fmt(this.s.weekly, { n: hoursText(WEEKDAYS.reduce((t, d) => t + periodHours(this.filled(this.pattern()[d])), 0)) }));
  readonly leaveCount = computed(() => (this.leaves().length === 1 ? this.s.leaveOne : fmt(this.s.leaveCount, { n: this.leaves().length })));

  ngOnInit(): void {
    this.title.setTitle(this.s.pageTitle);
    void this.init();
  }

  /** Run 4 R6b (K127): GET /scheduling/availability/crafts for the next 4 weeks (site-local dates). */
  private async loadCrafts(): Promise<void> {
    const from = todayIn(this.zone());
    try {
      const siteId = this.session.siteId() || this.session.me()?.sites?.[0]?.id || null;
      const body = await this.api.get<Partial<CraftsView>>('/scheduling/availability/crafts', { siteId, from, to: addDays(from, 27) });
      this.crafts.set({ people: body.people ?? [], capacityByCraft: body.capacityByCraft ?? [] });
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.craftsError.set(true);
    }
  }

  craftList(list: CraftItem[]): string {
    const sorted = [...(list ?? [])].sort((a, b) => Number(!!(b.primary ?? b.isPrimary)) - Number(!!(a.primary ?? a.isPrimary)));
    return sorted.map((x) => [x.name, (x.primary ?? x.isPrimary) ? this.k.primary : '', x.retired ? this.k.retired : ''].filter(Boolean).join(' ')).join(', ') || this.c.dash;
  }

  capacityLine(c: CraftCapacity): string {
    const line = fmt(this.k.capacityLine, { craft: c.craft, hours: hoursText(craftHours(c)) });
    return c.scheduledHours === undefined || c.scheduledHours === null ? line : line + fmt(this.k.capacityScheduled, { scheduled: hoursText(c.scheduledHours) });
  }

  private async init(): Promise<void> {
    void this.loadCrafts();
    const [users, lists] = await Promise.all([
      this.api.get<unknown>('/users', { pageSize: 200, status: 'active' }).catch(() => ({ items: [] })),
      // Run 7 CO-R7-16 (D3): the two lists under scheduling.view (GET /config/lists needs configuration.view)
      this.api.get<ConfigListView[]>('/scheduling/lookups').catch(() => [] as ConfigListView[]),
    ]);
    this.people.set(listOf<{ id: string; fullName?: string; name?: string; status?: string }>(users).filter((u) => !u.status || u.status === 'active')
      .map((u) => ({ id: u.id, name: u.fullName ?? u.name ?? '' })).sort((a, b) => a.name.localeCompare(b.name)));
    const list = planningList<ConfigListView>(lists, 'leave_type', 'Leave type');
    const values = (list?.values ?? []).filter((x) => x.active).sort((a, b) => a.sortOrder - b.sortOrder);
    if (values.length) this.leaveTypes.set(values.map((x) => ({ code: x.code, label: x.label })));
  }

  pickPerson(id: string): void {
    if (id === this.userId()) return;
    this.userId.set(id);
    this.entries.set(null);
    this.dirty.clear(this.hoursKey);
    this.dirty.clear(this.leaveKey);
    this.resetLeave();
    if (id) void this.load();
  }

  async load(): Promise<void> {
    const id = this.userId();
    if (!id) return;
    const n = ++this.seq;
    this.loadError.set(null);
    try {
      const body = await this.api.get<unknown>('/scheduling/availability', { userId: id });
      if (n !== this.seq) return;
      this.entries.set(listOf<AvailabilityEntry>(body).filter((x) => !x.userId || x.userId === id));
      this.resetHours();
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      if (n === this.seq) this.loadError.set(x);
    }
  }

  // ------------------------------------------------------------------------------------------------ working hours (pln-hours)

  resetHours(): void {
    const t = this.template();
    const p = blankPattern();
    for (const d of WEEKDAYS) {
      const list = (t?.weeklyPattern?.[d] ?? []).map((x) => ({ start: (x.start ?? '').slice(0, 5), end: (x.end ?? '').slice(0, 5) }));
      if (list.length) p[d] = list;
    }
    this.pattern.set(p);
    this.effectiveFrom.set(t?.effectiveFrom ?? todayIn(this.zone()));
    this.hourErrors.set({});
    this.hoursFailure.set(null);
    this.dirty.clear(this.hoursKey);
  }

  setEffective(v: string): void {
    this.effectiveFrom.set(v);
  }

  setPeriod(day: string, i: number, part: 'start' | 'end', value: string): void {
    const p = { ...this.pattern() };
    p[day] = p[day].map((x, j) => (j === i ? { ...x, [part]: value } : x));
    this.pattern.set(p);
  }

  addPeriod(day: string): void {
    const p = { ...this.pattern() };
    p[day] = [...p[day], { start: '', end: '' }];
    this.pattern.set(p);
  }

  removePeriod(day: string, i: number): void {
    const p = { ...this.pattern() };
    p[day] = p[day].filter((_, j) => j !== i);
    if (!p[day].length) p[day] = [{ start: '', end: '' }];
    this.pattern.set(p);
  }

  private filled(list: Period[] | undefined): Period[] {
    return (list ?? []).filter((x) => x.start && x.end);
  }

  async saveHours(): Promise<void> {
    if (!this.canEdit || this.busy()) return;
    const e: Record<string, string> = {};
    if (!this.effectiveFrom()) e['effectiveFrom'] = this.s.effectiveRequired;
    const weeklyPattern: WeeklyPattern = {};
    for (const d of WEEKDAYS) {
      const list = this.pattern()[d] ?? [];
      if (list.some((x) => (x.start && !x.end) || (!x.start && x.end))) e[d] = fmt(this.s.periodIncomplete, { day: this.s.days[d] });
      weeklyPattern[d] = this.filled(list).map((x) => ({ start: x.start, end: x.end }));
    }
    this.hourErrors.set(e);
    this.hoursFailure.set(null);
    if (Object.keys(e).length) {
      if (e['effectiveFrom']) setTimeout(() => document.getElementById('av-eff')?.focus());
      return;
    }
    const t = this.template();
    this.busy.set(true);
    try {
      if (t && t.effectiveFrom === this.effectiveFrom()) {
        await this.api.put<unknown>(`/scheduling/availability/${t.id}`, {
          effectiveFrom: this.effectiveFrom(), effectiveTo: t.effectiveTo, weeklyPattern, leaveType: null, startsLocal: null, endsLocal: null, reasonText: null, rowVersion: t.rowVersion,
        });
      } else {
        await this.api.post<unknown>('/scheduling/availability', {
          kind: 'working_hours', userId: this.userId(), siteId: null, effectiveFrom: this.effectiveFrom(), effectiveTo: null, weeklyPattern,
          leaveType: null, startsLocal: null, endsLocal: null, reasonText: null,
        });
      }
      this.dirty.clear(this.hoursKey);
      this.toast.show(fmt(this.s.hoursSaved, { name: this.personName() }));
      await this.load();
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      const fe = fieldErrorsOf(x);
      const mapped: Record<string, string> = {};
      if (fe['effectiveFrom']) mapped['effectiveFrom'] = fe['effectiveFrom'];
      this.hourErrors.set(mapped);
      const rest = Object.entries(fe).filter(([k]) => k !== 'effectiveFrom').map(([, m]) => m);
      if (!mapped['effectiveFrom'] || rest.length) this.hoursFailure.set(rest.join(' ') || x.problem?.detail || this.s.failed);
      if (mapped['effectiveFrom']) setTimeout(() => document.getElementById('av-eff')?.focus());
    } finally {
      this.busy.set(false);
    }
  }

  // ------------------------------------------------------------------------------------------------ leave (pln-leave)

  setLeave<K extends keyof LeaveDraft>(key: K, value: LeaveDraft[K]): void {
    this.leave.set({ ...this.leave(), [key]: value });
  }

  resetLeave(): void {
    this.leave.set({ ...EMPTY_LEAVE });
    this.leaveErrors.set({});
    this.leaveFailure.set(null);
    this.dirty.clear(this.leaveKey);
  }

  async saveLeave(): Promise<void> {
    if (!this.canEdit || this.busy()) return;
    const d = this.leave();
    const e: Record<string, string> = {};
    if (!d.from) e['from'] = this.s.fromRequired;
    if (!d.to) e['to'] = this.s.toRequired;
    else if (d.from && d.to < d.from) e['to'] = this.s.toBeforeFrom;
    if (!d.type) e['type'] = this.s.typeRequired;
    this.leaveErrors.set(e);
    this.leaveFailure.set(null);
    if (Object.keys(e).length) {
      const first = ['from', 'to', 'type'].find((k) => e[k]);
      setTimeout(() => document.getElementById(first === 'type' ? 'av-kind' : `av-${first}`)?.focus());
      return;
    }
    this.busy.set(true);
    try {
      await this.api.post<unknown>('/scheduling/availability', {
        kind: 'leave', userId: this.userId(), siteId: null, effectiveFrom: d.from, effectiveTo: d.to, weeklyPattern: null, leaveType: d.type,
        startsLocal: `${d.from}T${d.fromTime || '00:00'}:00`, endsLocal: `${d.to}T${d.toTime || '23:59'}:00`, reasonText: d.note.trim() || null,
      });
      this.resetLeave();
      this.toast.show(fmt(this.s.leaveSaved, { name: this.personName() }));
      await this.load();
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      const fe = fieldErrorsOf(x);
      const mapped: Record<string, string> = {};
      if (fe['startsLocal'] || fe['effectiveFrom']) mapped['from'] = fe['startsLocal'] ?? fe['effectiveFrom'];
      if (fe['endsLocal'] || fe['effectiveTo']) mapped['to'] = fe['endsLocal'] ?? fe['effectiveTo'];
      if (fe['leaveType']) mapped['type'] = fe['leaveType'];
      this.leaveErrors.set(mapped);
      if (!Object.keys(mapped).length) this.leaveFailure.set(Object.values(fe)[0] || x.problem?.detail || this.s.failed);
    } finally {
      this.busy.set(false);
    }
  }

  // ------------------------------------------------------------------------------------------------ remove

  openRemove(x: AvailabilityEntry): void {
    if (!this.canEdit) return;
    this.removeReason.set('');
    this.removeError.set(null);
    this.removing.set(x);
  }

  closeRemove(): void {
    this.dirty.clear(this.removeKey);
    this.removing.set(null);
  }

  async remove(): Promise<void> {
    const x = this.removing();
    if (!x || this.busy()) return;
    const reason = this.removeReason().trim();
    if (!reason) {
      this.removeError.set(this.c.reasonRequired);
      setTimeout(() => document.getElementById('av-rm-why')?.focus());
      return;
    }
    this.busy.set(true);
    try {
      await this.api.post<unknown>(`/scheduling/availability/${x.id}/remove`, { reason, rowVersion: x.rowVersion });
      this.closeRemove();
      this.toast.show(this.s.removed);
      await this.load();
    } catch (y) {
      if (!(y instanceof ApiError)) throw y;
      const fe = fieldErrorsOf(y);
      this.removeError.set(fe['reason'] ?? y.problem?.detail ?? this.s.failed);
    } finally {
      this.busy.set(false);
    }
  }

  // ------------------------------------------------------------------------------------------------ display

  private personName(): string {
    return this.people().find((p) => p.id === this.userId())?.name ?? '';
  }

  periodLabel(part: 'start' | 'end', day: string, i: number): string {
    const name = this.s.days[day];
    if (i === 0) return fmt(part === 'start' ? this.s.start : this.s.end, { day: name });
    return fmt(part === 'start' ? this.s.startN : this.s.endN, { day: name, n: i + 1 });
  }

  addPeriodLabel = (day: string) => fmt(this.s.addPeriodName, { day: this.s.days[day] });
  removePeriodLabel = (day: string, i: number) => fmt(this.s.removePeriodName, { day: this.s.days[day], n: i + 1 });

  dayHours(day: string): string {
    const h = periodHours(this.filled(this.pattern()[day]));
    return h ? fmt(this.c.hours, { n: hoursText(h) }) : this.s.off;
  }

  leaveDates(x: AvailabilityEntry): string {
    const from = (x.startsLocal ?? x.effectiveFrom ?? '').slice(0, 10);
    const to = (x.endsLocal ?? x.effectiveTo ?? '').slice(0, 10);
    const ft = (x.startsLocal ?? '').slice(11, 16);
    const tt = (x.endsLocal ?? '').slice(11, 16);
    const part = ft && tt && !(ft === '00:00' && tt === '23:59') ? ` ${ft}-${tt}` : '';
    return (to && to !== from ? fmt(this.s.range, { from, to }) : from) + part;
  }

  typeLabel(x: AvailabilityEntry): string {
    return x.leaveTypeLabel ?? this.leaveTypes().find((t) => t.code === x.leaveType)?.label ?? x.leaveType ?? this.c.dash;
  }
}
