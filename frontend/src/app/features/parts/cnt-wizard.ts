import { ChangeDetectionStrategy, Component, DestroyRef, OnInit, computed, inject, signal } from '@angular/core';
import { Title } from '@angular/platform-browser';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { DirtyTracker } from '../../shell/dirty';
import { Toast } from '../../shell/toast';
import { OpApi } from '../work-orders/op-api';
import { INVENTORY_FORMS, LocationView, OpAttempt, fieldErrors, itemsOf, messageOf, qtyIn, unitScales } from './parts-models';
import { PartPick } from './part-pick';
import { PickedPart } from './parts-r2-models';
import { CountLineView, CountListRow, CountSheetView, counterLine, countProgress, lineForCode, parseCount } from './parts-r4-models';
import { p4 } from './parts-r4-strings';

const stepOf = (v: string | null) => {
  const n = Number(v);
  return Number.isInteger(n) && n >= 1 && n <= 4 ? n : 1;
};

/**
 * scr-wiz-cycle-count (/parts/counts/new/step/:n, resumed with ?sheet=<id>; INV-28, INV-11): 4 steps, one route each. 1 "Choose the count"
 * (an open sheet, or plan one: Storeroom, Count tier A/B/C or Ad hoc with Parts, Blind for ad hoc; a Planned sheet is started on Next), 2 "Count by scan" (scan or type the bin or part code, or go down the line
 * cards; "Blind count: the expected quantity is hidden." and "Enter 0 if the bin is empty."; Save progress writes each changed line),
 * 3 "Review variances" (for the counter: ONLY the counted quantities, never a system quantity, K230), 4 "Submit for approval" ("Submit
 * counts"). Counts are saved as entered, so the sheet can be resumed. Phone first: line cards, one column, no sideways scroll at 320 px.
 */
@Component({
  selector: 'ww-cnt-wizard',
  imports: [RouterLink, PartPick],
  changeDetection: ChangeDetectionStrategy.OnPush,
  preserveWhitespaces: true,
  styles: [`
    :host{display:block;min-width:0;max-width:100%;overflow-wrap:anywhere}
    .cw-steps{list-style:none;margin:0 0 var(--ww-s4);padding:0;display:flex;flex-wrap:wrap;gap:var(--ww-s1) var(--ww-s3)}
    .cw-steps li{font-size:14px;color:var(--ww-mid);min-width:0}.cw-steps li[aria-current="step"]{color:var(--ww-ink);font-weight:600}
    .cw-form{min-width:0;max-width:640px}.cw-form .ww-input,.cw-form .ww-select{width:100%;max-width:100%;box-sizing:border-box}
    .cw-cards{list-style:none;margin:0 0 var(--ww-s3);padding:0;display:grid;gap:var(--ww-s2)}
    .cw-cards > li{border:1px solid var(--ww-border);border-radius:8px;padding:var(--ww-s3);min-width:0}
    .cw-cards > li.is-target{border-color:var(--ww-brand-dark);border-width:2px}
    .cw-row{display:flex;flex-wrap:wrap;gap:var(--ww-s2);align-items:flex-end}.cw-row > .ww-field{flex:1 1 180px;min-width:0;margin:0}
    .cw-acts{display:flex;flex-wrap:wrap;gap:var(--ww-s2);margin-top:var(--ww-s3)}
    @media (max-width:480px){.cw-acts .ww-btn{flex:1 1 100%;min-height:48px}}
  `],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/parts/counts">{{ cs.title }}</a></li><li aria-current="page">{{ w.title }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ w.title }}</h1><p class="ww-sub">{{ w.intro }}</p></div></div>
    @if (done(); as d) {
      <div class="ww-banner ww-banner--success" role="status"><span class="ww-banner-ico" aria-hidden="true">&#10003;</span><p>{{ d }}</p></div>
      <p><a class="ww-btn" routerLink="/parts/counts">{{ w.openList }}</a></p>
    } @else {
      <ol class="cw-steps" [attr.aria-label]="w.formLabel">
        @for (name of w.steps; track name; let i = $index) { <li [attr.aria-current]="step() === i + 1 ? 'step' : null">{{ i + 1 }} {{ name }}: {{ stateOf(i + 1) }}</li> }
      </ol>
      <form class="ww-form cw-form" [attr.data-ww-form]="key" [attr.aria-label]="w.formLabel" (submit)="$event.preventDefault(); next()" novalidate>
        <h2 id="cw-h" tabindex="-1">{{ heading() }}</h2>
        @if (failure(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h3>{{ w.failed }}</h3><p>{{ f }}</p></div></div> }
        @if (info(); as i) { <p class="ww-hint" role="status">{{ i }}</p> }
        @let e = errs();
        @switch (step()) {
          @case (1) {
            @if (open().length) {
              <div class="ww-field"><label for="cw-sheet">{{ w.sheet }} <span class="ww-req">{{ c.opt }}</span></label>
                <select class="ww-select" id="cw-sheet" name="sheetId" (change)="sheetId.set($any($event.target).value)">
                  <option value="" [selected]="!sheetId()">{{ w.newCount }}</option>
                  @for (x of open(); track x.id) { <option [value]="x.id" [selected]="sheetId() === x.id">{{ sheetLabel(x) }}</option> }
                </select></div>
            }
            @if (!sheetId()) {
              <div class="ww-field" [class.is-invalid]="!!e['storeroomId']"><label for="cw-room">{{ cs.roomField }} <span class="ww-req">{{ c.req }}</span></label>
                <select class="ww-select" id="cw-room" name="storeroomId" (change)="setPlan('storeroomId', $any($event.target).value)"
                  [attr.aria-invalid]="e['storeroomId'] ? 'true' : null" [attr.aria-describedby]="e['storeroomId'] ? 'cw-room-e' : null">
                  <option value="" [selected]="!plan()['storeroomId']">{{ cs.chooseRoom }}</option>
                  @for (r of rooms(); track r.id) { <option [value]="r.id" [selected]="plan()['storeroomId'] === r.id">{{ r.code }}{{ r.name ? ' ' + r.name : '' }}</option> }
                </select>
                @if (e['storeroomId']) { <span class="ww-error" id="cw-room-e">{{ e['storeroomId'] }}</span> }</div>
              <div class="ww-field" [class.is-invalid]="!!e['tier']"><label for="cw-tier">{{ cs.tierField }} <span class="ww-req">{{ c.req }}</span></label>
                <select class="ww-select" id="cw-tier" name="tier" (change)="setPlan('tier', $any($event.target).value)"
                  [attr.aria-invalid]="e['tier'] ? 'true' : null" [attr.aria-describedby]="e['tier'] ? 'cw-tier-e' : null">
                  <option value="" [selected]="!plan()['tier']">{{ cs.chooseTier }}</option>
                  @for (k of tierKeys; track k) { <option [value]="k" [selected]="plan()['tier'] === k">{{ tierWord(k) }}</option> }
                </select>
                @if (e['tier']) { <span class="ww-error" id="cw-tier-e">{{ e['tier'] }}</span> }</div>
              <div class="ww-field" [class.is-invalid]="!!e['scheduledDate']"><label for="cw-due">{{ cs.due }} <span class="ww-req">{{ c.req }}</span></label>
                <input class="ww-input" id="cw-due" name="scheduledDate" type="date" [value]="plan()['scheduledDate'] ?? ''" (input)="setPlan('scheduledDate', $any($event.target).value)"
                  (change)="setPlan('scheduledDate', $any($event.target).value)" [attr.aria-invalid]="e['scheduledDate'] ? 'true' : null" [attr.aria-describedby]="e['scheduledDate'] ? 'cw-due-e' : null">
                @if (e['scheduledDate']) { <span class="ww-error" id="cw-due-e">{{ e['scheduledDate'] }}</span> }</div>
              @if (plan()['tier'] === 'adhoc') {
                @if (e['partIds']) { <p class="ww-error" role="alert">{{ e['partIds'] }}</p> }
                @if (adhoc().length) {
                  <ul class="cw-cards">@for (p of adhoc(); track p.id) { <li><span class="ww-mono">{{ p.partNumber }}</span> {{ p.description }}
                    <button type="button" class="ww-btn ww-btn-sm" [attr.aria-label]="fmtText(cs.removePart, { part: p.partNumber })" (click)="removeAdhoc(p.id)">{{ cs.remove }}</button></li> }</ul>
                }
                <p class="ww-hint">{{ cs.adhocHint }}</p>
                @if (pickerOn()) { <ww-part-pick inputId="cw-part" [label]="cs.adhocParts" [required]="true" [exclude]="adhocIds()" (chosen)="addAdhoc($event)" /> }
                <label class="ww-check" for="cw-blind"><input type="checkbox" id="cw-blind" name="blind" [checked]="blind()" (change)="blind.set($any($event.target).checked)"> {{ cs.blindField }}</label>
              } @else if (plan()['tier']) { <p class="ww-hint">{{ cs.tierBlind }}</p> }
              <p class="ww-hint">{{ planBlind() ? w.blindCopy : w.openCopy }}</p>
            }
          }
          @case (2) {
            <p class="ww-hint">{{ sheet()?.blind ? w.blindCopy : w.openCopy }}</p>
            <p class="ww-hint">{{ w.emptyBin }}</p>
            <p role="status">{{ fmtText(w.progress, progress()) }}</p>
            <div class="cw-row">
              <div class="ww-field" [class.is-invalid]="!!e['scan']"><label for="cw-scan">{{ w.scan }} <span class="ww-req">{{ c.opt }}</span></label>
                <input class="ww-input" id="cw-scan" name="scan" autocomplete="off" [value]="code()" (input)="code.set($any($event.target).value)"
                  (keydown.enter)="$event.preventDefault(); scan()" [attr.aria-invalid]="e['scan'] ? 'true' : null" [attr.aria-describedby]="e['scan'] ? 'cw-scan-h cw-scan-e' : 'cw-scan-h'">
                <span class="ww-hint" id="cw-scan-h">{{ w.scanHint }}</span>
                @if (e['scan']) { <span class="ww-error" id="cw-scan-e">{{ e['scan'] }}</span> }</div>
              <button type="button" class="ww-btn" (click)="scan()">{{ w.find }}</button>
            </div>
            <ul class="cw-cards">
              @for (l of lines(); track l.id) {
                <li [class.is-target]="target() === l.id"><strong class="ww-mono">{{ l.binCode }}</strong> <span class="ww-mono">{{ l.partNumber }}</span> {{ l.description }}
                  @if (l.recountRequested) { <span class="ww-chip ww-chip--warning">{{ w.recount }}</span> }
                  <div class="ww-field" [class.is-invalid]="!!e[l.id]"><label [for]="'cw-q-' + l.id">{{ fmtText(w.counted, { bin: l.binCode, part: l.partNumber }) }} <span class="ww-req">{{ c.req }}</span></label>
                    <input class="ww-input ww-num" [id]="'cw-q-' + l.id" name="countedQuantity" inputmode="decimal" autocomplete="off" [value]="entered()[l.id] ?? ''" (input)="enter(l.id, $any($event.target).value)"
                      [attr.aria-invalid]="e[l.id] ? 'true' : null" [attr.aria-describedby]="e[l.id] ? 'cw-q-e-' + l.id : null">
                    @if (e[l.id]) { <span class="ww-error" [id]="'cw-q-e-' + l.id">{{ e[l.id] }}</span> }</div></li>
              }
            </ul>
            <button type="button" class="ww-btn" [disabled]="busy()" (click)="save()">{{ w.saveProgress }}</button>
          }
          @case (3) {
            <p class="ww-hint">{{ w.reviewIntro }}</p>
            <ul class="cw-cards" [attr.aria-label]="w.reviewCaption">
              @for (l of counterView(); track l.id) {
                <li><strong class="ww-mono">{{ l.binCode }}</strong> <span class="ww-mono">{{ l.partNumber }}</span>:
                  {{ w.countedCol }} {{ l.countedQuantity === null ? w.notCounted : num(l.countedQuantity, l.id) }}</li>
              }
            </ul>
            <p role="status">{{ progress().done === progress().total ? w.allCounted : fmtText(w.uncounted, { n: progress().total - progress().done }) }}</p>
          }
          @case (4) {
            <p>{{ w.submitIntro }}</p>
            <p role="status">{{ fmtText(w.progress, progress()) }}</p>
          }
        }
        <div class="cw-acts">
          <a class="ww-btn" routerLink="/parts/counts">{{ w.cancel }}</a>
          @if (step() > 1) { <button type="button" class="ww-btn" (click)="go(step() - 1)">{{ c.back }}</button> }
          @if (step() < 4) { <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ c.next }}</button> }
          @else { <button type="button" class="ww-btn ww-btn--primary" [disabled]="busy()" (click)="submit()">{{ w.submit }}</button> }
        </div>
      </form>
    }
  `,
})
export class CntWizard implements OnInit {
  readonly w = p4.wizard;
  readonly cs = p4.counts;
  readonly c = p4.common;
  readonly key = INVENTORY_FORMS.countWizard;
  private readonly api = inject(Api);
  private readonly op = inject(OpApi);
  private readonly router = inject(Router);
  private readonly route = inject(ActivatedRoute);
  private readonly dirty = inject(DirtyTracker);
  private readonly toast = inject(Toast);
  private readonly title = inject(Title);
  private readonly destroy = inject(DestroyRef);
  private readonly attempt = new OpAttempt();

  readonly step = signal(1);
  readonly open = signal<CountListRow[]>([]);
  readonly openLoaded = signal(false);
  readonly sheetId = signal('');
  readonly sheet = signal<CountSheetView | null>(null);
  /** The typed quantities per line (the saved value until changed). */
  readonly entered = signal<Record<string, string>>({});
  readonly code = signal('');
  readonly target = signal<string | null>(null);
  readonly errs = signal<Record<string, string>>({});
  readonly failure = signal<string | null>(null);
  readonly info = signal<string | null>(null);
  readonly busy = signal(false);
  readonly done = signal<string | null>(null);
  // step 1 plans a new sheet when no open sheet is chosen
  readonly tierKeys = ['A', 'B', 'C', 'adhoc'];
  readonly rooms = signal<LocationView[]>([]);
  readonly plan = signal<Record<string, string>>({ scheduledDate: new Date().toISOString().slice(0, 10) });
  readonly adhoc = signal<PickedPart[]>([]);
  readonly blind = signal(true);
  /** The picker is redrawn after each pick so the next part can be typed. */
  readonly pickerOn = signal(true);
  /** The unit scales by code (quantities show in their unit's precision). */
  readonly scales = signal<Record<string, number>>({});
  readonly planBlind = computed(() => (this.plan()['tier'] === 'adhoc' ? this.blind() : true));
  adhocIds = () => this.adhoc().map((p) => p.id);
  tierWord = (k: string) => p4.tiers[k] ?? k;

  /** The lines to count now: the current round (a recount adds a round; earlier rounds stay for the record). */
  readonly lines = computed(() => (this.sheet()?.lines ?? []).filter((l) => l.current));
  /** K230: the counter's step 3 shows counted quantities only (the typed value when not yet saved). */
  readonly counterView = computed(() => this.lines().map((l) => {
    const typed = parseCount(this.entered()[l.id] ?? '');
    return { ...counterLine(l), countedQuantity: typeof typed === 'number' ? typed : l.countedQuantity };
  }));
  readonly progress = computed(() => countProgress(this.counterView()));
  readonly heading = computed(() => fmt(this.w.heading, { n: this.step(), name: this.w.steps[this.step() - 1] }));

  ngOnInit(): void {
    this.title.setTitle(this.w.pageTitle);
    const sub = this.route.paramMap.subscribe((p) => void this.enterStep(stepOf(p.get('n'))));
    this.destroy.onDestroy(() => sub.unsubscribe());
    const id = this.route.snapshot.queryParamMap.get('sheet');
    if (id) {
      this.sheetId.set(id);
      void this.loadSheet(id);
    }
    void this.loadOpen();
    void unitScales(this.api).then((m) => this.scales.set(m));
    void this.api.get<unknown>('/inventory/locations', { kind: 'storeroom' }).then((b) => this.rooms.set(itemsOf<LocationView>(b).filter((r) => r.kind === 'storeroom' && r.status === 'active')), () => undefined);
  }

  setPlan(k: string, value: string): void {
    this.plan.set({ ...this.plan(), [k]: value });
  }

  addAdhoc(p: PickedPart | null): void {
    if (!p || this.adhoc().some((x) => x.id === p.id)) return;
    this.adhoc.set([...this.adhoc(), p]);
    this.pickerOn.set(false);
    setTimeout(() => this.pickerOn.set(true));
  }

  removeAdhoc(id: string): void {
    this.adhoc.set(this.adhoc().filter((p) => p.id !== id));
  }

  /** Step 1 without a chosen sheet: plan one (tier sheets are always blind; ad hoc names its parts). */
  private async planSheet(): Promise<boolean> {
    const v = this.plan();
    const e: Record<string, string> = {};
    if (!v['storeroomId']) e['storeroomId'] = this.cs.roomRequired;
    if (!v['tier']) e['tier'] = this.cs.tierRequired;
    if (!v['scheduledDate']) e['scheduledDate'] = this.cs.dueRequired;
    if (v['tier'] === 'adhoc' && !this.adhoc().length) e['partIds'] = this.cs.partsRequired;
    this.errs.set(e);
    if (Object.keys(e).length) return false;
    const adhoc = v['tier'] === 'adhoc';
    const body = { storeroomId: v['storeroomId'], tier: v['tier'], partIds: adhoc ? this.adhocIds() : null, blind: this.planBlind(), scheduledDate: v['scheduledDate'], note: null };
    this.busy.set(true);
    try {
      const s = await this.op.post<CountSheetView>('/inventory/counts', body, this.attempt.op(body));
      this.attempt.done();
      this.sheetId.set(s.id);
      this.show(s);
      return true;
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.attempt.done(x);
      const fe = fieldErrors(x);
      if (Object.keys(fe).length) this.errs.set(fe);
      this.failure.set(messageOf(x, this.w.failed));
      return false;
    } finally {
      this.busy.set(false);
    }
  }

  private async loadOpen(): Promise<void> {
    try {
      const [a, b] = await Promise.all([this.api.get<unknown>('/inventory/counts', { state: 'planned' }), this.api.get<unknown>('/inventory/counts', { state: 'in_progress' })]);
      this.open.set([...itemsOf<CountListRow>(a), ...itemsOf<CountListRow>(b)]);
    } catch {
      this.open.set([]);
    }
    this.openLoaded.set(true);
  }

  private async loadSheet(id: string): Promise<boolean> {
    try {
      this.show(await this.api.get<CountSheetView>(`/inventory/counts/${id}`));
      return true;
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.failure.set(messageOf(x, this.w.failed));
      return false;
    }
  }

  private show(s: CountSheetView): void {
    this.sheet.set(s);
    this.sheetId.set(s.id);
    const cur = { ...this.entered() };
    for (const l of s.lines ?? []) if (cur[l.id] === undefined && l.countedQuantity !== null && l.countedQuantity !== undefined) cur[l.id] = String(l.countedQuantity);
    this.entered.set(cur);
  }

  private enterStep(n: number): void {
    this.errs.set({});
    this.failure.set(null);
    if (n > 1 && !this.route.snapshot.queryParamMap.get('sheet') && !this.sheet()) {
      void this.router.navigate(['/parts/counts/new/step/1'], { replaceUrl: true });
      return;
    }
    this.step.set(n);
    setTimeout(() => document.getElementById('cw-h')?.focus());
  }

  stateOf = (n: number) => (n < this.step() ? this.w.done : n === this.step() ? this.w.current : this.w.upcoming);
  sheetLabel = (x: CountListRow) => fmt(this.w.sheetOption, { number: x.number, tier: p4.tiers[x.tier] ?? x.tier, room: x.storeroomCode, n: x.lineCount, due: x.scheduledDate });

  enter(id: string, value: string): void {
    this.entered.set({ ...this.entered(), [id]: value });
  }

  scan(): void {
    const l = lineForCode(this.lines(), this.code());
    if (!l) {
      this.errs.set({ scan: fmt(this.w.scanNoMatch, { code: this.code().trim() }) });
      return;
    }
    this.errs.set({});
    this.target.set(l.id);
    this.code.set('');
    setTimeout(() => document.getElementById(`cw-q-${l.id}`)?.focus());
  }

  /** The changed lines (typed value differs from the saved one), or the field errors. */
  private changes(): { line: CountLineView; value: number }[] | null {
    const e: Record<string, string> = {};
    const out: { line: CountLineView; value: number }[] = [];
    for (const l of this.lines()) {
      const v = parseCount(this.entered()[l.id] ?? '');
      if (v === 'bad') e[l.id] = this.w.countBad;
      else if (v !== null && v !== l.countedQuantity) out.push({ line: l, value: v });
    }
    this.errs.set(e);
    if (Object.keys(e).length) {
      setTimeout(() => (document.querySelector(`form[data-ww-form="${this.key}"] [aria-invalid="true"]`) as HTMLElement | null)?.focus());
      return null;
    }
    return out;
  }

  /** Save progress: one PUT per changed line, each with its own X-Client-Operation-Id (a retry of the same value reuses it). */
  async save(): Promise<boolean> {
    const s = this.sheet();
    const list = this.changes();
    if (!s || list === null || this.busy()) return false;
    this.busy.set(true);
    this.failure.set(null);
    try {
      for (const { line, value } of list) {
        const body = { countedQuantity: value };
        const res = await this.op.put<CountSheetView>(`/inventory/counts/${s.id}/lines/${line.id}`, body, this.attempt.op({ line: line.id, ...body }));
        this.attempt.done();
        this.show(res); // the PUT answers the counter's sheet view (CountSheetView)
      }
      this.dirty.clear(this.key);
      if (list.length) this.info.set(fmt(this.w.saved, { n: list.length }));
      return true;
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.attempt.done(x);
      this.failure.set(x.status === 0 || x.status >= 500 ? `${messageOf(x, this.w.failed)} ${this.c.retryLost}` : messageOf(x, this.w.failed));
      return false;
    } finally {
      this.busy.set(false);
    }
  }

  async next(): Promise<void> {
    const n = this.step();
    if (n === 1) {
      if (!this.sheetId() && !(await this.planSheet())) return;
      const id = this.sheetId();
      if (!(await this.loadSheet(id))) return;
      const s = this.sheet()!;
      if (s.state === 'planned') {
        this.busy.set(true);
        try {
          const res = await this.op.post<CountSheetView>(`/inventory/counts/${s.id}/start`, {}, this.attempt.op({ start: s.id }));
          this.attempt.done();
          this.show(res);
        } catch (x) {
          if (!(x instanceof ApiError)) throw x;
          this.attempt.done(x);
          this.failure.set(messageOf(x, this.w.failed));
          return;
        } finally {
          this.busy.set(false);
        }
      } else if (s.state !== 'in_progress') {
        this.failure.set(fmt(this.w.notInProgress, { state: p4.countStates[s.state] ?? s.state }));
        return;
      }
    }
    if (n === 2 && !(await this.save())) return;
    this.go(n + 1);
  }

  go(n: number): void {
    this.dirty.clear(this.key);
    this.info.set(null);
    const sheet = this.sheetId();
    void this.router.navigate(['/parts/counts/new/step', n], { queryParams: sheet ? { sheet } : {} });
  }

  async submit(): Promise<void> {
    const s = this.sheet();
    if (!s || this.busy()) return;
    if (!(await this.save())) return;
    this.busy.set(true);
    this.failure.set(null);
    try {
      await this.op.post(`/inventory/counts/${s.id}/submit`, {}, this.attempt.op({ submit: s.id }));
      this.attempt.done();
      this.dirty.clear(this.key);
      const t = fmt(this.w.submitted, { number: s.number });
      this.toast.show(t);
      this.done.set(t);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.attempt.done(x);
      this.failure.set(messageOf(x, this.w.failed));
    } finally {
      this.busy.set(false);
    }
  }

  num = (n: number, lineId: string) => {
    const unit = this.lines().find((l) => l.id === lineId)?.unitCode;
    return qtyIn(n, unit ? this.scales()[unit] : null);
  };
  fmtText = (t: string, v: Record<string, string | number | null | undefined>) => fmt(t, v);
}
