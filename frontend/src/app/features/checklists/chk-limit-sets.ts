import { ChangeDetectionStrategy, Component, OnInit, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { Api } from '../../core/api';
import { Session } from '../../core/session';
import { Saved } from '../../shell/feedback';
import { OperationIds, sentence, todayIso } from '../identity/r4-models';

/** Run 9 R6 (PEN-44) words of the Limit sets page (lazy chunk only; the initial bundle has no room). */
const LS = {
  title: 'Limit sets', intro: 'Minimum and maximum values for number steps, by asset class or by pack. A template step names its limit key.', crumb: 'Checklists',
  templates: 'Checklist templates', add: 'Add limit set', change: 'Change', changeName: 'Change limit set {key}', retire: 'Retire', retireName: 'Retire limit set {key}',
  source: 'Source', sources: { asset_class: 'Asset class', pack: 'Pack' } as Record<string, string>, assetClass: 'Asset class', chooseClass: 'Choose an asset class',
  pack: 'Pack code', key: 'Limit key', keyHint: 'The key a template step names, for example cooler_temp_c.', min: 'Minimum', max: 'Maximum', unit: 'Unit', noUnit: 'No unit',
  effective: 'Effective from', citation: 'Citation', reason: 'Reason', appliesTo: 'Applies to', retired: 'Retired', current: 'Current', save: 'Save', cancel: 'Cancel',
  req: 'Required', opt: 'Optional', keyRequired: 'Give the limit key.', effectiveRequired: 'Give the effective date.', reasonRequired: 'Give a reason of at least 3 characters.',
  none: 'No limit sets yet.', loading: 'Loading limit sets...', loadFailed: 'The limit sets could not be loaded.', failed: 'The change was not saved. Try again.',
  saved: 'Limit set saved.', retiredDone: 'Limit set retired.', showRetired: 'Show retired',
};
const fill = (t: string, v: Record<string, string>) => t.replace(/\{(\w+)\}/g, (_, k) => v[k] ?? '');

export interface LimitSet {
  id: string; sourceKind: string; assetClassId: string | null; assetClassName?: string | null; packCode: string | null; limitKey: string; minValue: number | string | null;
  maxValue: number | string | null; unitValueId: string | null; unitLabel?: string | null; effectiveFrom: string; retiredAt: string | null; citation: string | null;
  replacesId?: string | null; rowVersion: number;
}
interface Ref { id: string; name: string }

const num = (v: string): number | null => (v.trim() === '' ? null : Number(v.trim()));
const shown = (v: number | string | null | undefined) => (v === null || v === undefined ? '' : String(v));

/**
 * scr-chk-limit-sets (/checklists/limit-sets; PEN-44, T5; checklists.administer, organization-wide): the limit sets with their minimum,
 * maximum, unit and effective date, and the server's note that a change applies to work orders created after it. "Add limit set" opens form
 * limit-set (POST); Change sends the new values (PUT answers the NEW row, the old one retired); Retire asks a reason. The server's refusal
 * (422 limit_range_invalid, limit_unit_mismatch) is shown in the form, which stays open.
 */
@Component({
  selector: 'ww-chk-limit-sets',
  imports: [RouterLink],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/checklists/templates">{{ s.templates }}</a></li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div>
      <div class="ww-actions"><button type="button" class="ww-btn ww-btn--primary" (click)="openAdd()">{{ s.add }}</button></div></div>
    @if (note()) { <div class="ww-banner ww-banner--info" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9432;</span><p>{{ note() }}</p></div> }
    @if (failure()) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><p>{{ failure() }}</p></div> }
    @if (editing()) {
      @let e = errors();
      <form class="ww-form ww-card" data-ww-form="limit-set" [attr.aria-label]="editTitle()" (submit)="$event.preventDefault(); save()" novalidate>
        <h2>{{ editTitle() }}</h2>
        <div class="ww-grid2">
          <div class="ww-field"><label for="ls-src">{{ s.source }} <span class="ww-req">{{ s.req }}</span></label>
            <select class="ww-select" id="ls-src" name="ls-src" [disabled]="!!changing()" (change)="source.set($any($event.target).value)">
              @for (k of sourceKinds; track k) { <option [value]="k" [selected]="source() === k">{{ s.sources[k] }}</option> }
            </select></div>
          @if (source() === 'asset_class') {
            <div class="ww-field"><label for="ls-cls">{{ s.assetClass }} <span class="ww-req">{{ s.req }}</span></label>
              <select class="ww-select" id="ls-cls" name="ls-cls" [disabled]="!!changing()" (change)="classId.set($any($event.target).value)">
                <option value="" [selected]="!classId()">{{ s.chooseClass }}</option>
                @for (c of classes(); track c.id) { <option [value]="c.id" [selected]="classId() === c.id">{{ c.name }}</option> }
              </select></div>
          } @else {
            <div class="ww-field"><label for="ls-pack">{{ s.pack }} <span class="ww-req">{{ s.req }}</span></label>
              <input class="ww-input ww-mono" id="ls-pack" name="ls-pack" maxlength="80" [readOnly]="!!changing()" [value]="packCode()" (input)="packCode.set($any($event.target).value)" /></div>
          }
          <div class="ww-field" [class.is-invalid]="!!e['limitKey']"><label for="ls-key">{{ s.key }} <span class="ww-req">{{ s.req }}</span></label>
            <input class="ww-input ww-mono" id="ls-key" name="ls-key" maxlength="80" [readOnly]="!!changing()" [value]="limitKey()" (input)="limitKey.set($any($event.target).value)"
              [attr.aria-invalid]="!!e['limitKey']" aria-describedby="ls-key-h ls-key-e" />
            <span class="ww-hint" id="ls-key-h">{{ s.keyHint }}</span>
            @if (e['limitKey']) { <span class="ww-error" id="ls-key-e">{{ e['limitKey'] }}</span> }</div>
          <div class="ww-field"><label for="ls-unit">{{ s.unit }} <span class="ww-req">{{ s.opt }}</span></label>
            <select class="ww-select" id="ls-unit" name="ls-unit" (change)="unitId.set($any($event.target).value)">
              <option value="" [selected]="!unitId()">{{ s.noUnit }}</option>
              @for (u of units(); track u.id) { <option [value]="u.id" [selected]="unitId() === u.id">{{ u.name }}</option> }
            </select></div>
          <div class="ww-field"><label for="ls-min">{{ s.min }} <span class="ww-req">{{ s.opt }}</span></label>
            <input class="ww-input" id="ls-min" name="ls-min" inputmode="decimal" [value]="minValue()" (input)="minValue.set($any($event.target).value)" /></div>
          <div class="ww-field"><label for="ls-max">{{ s.max }} <span class="ww-req">{{ s.opt }}</span></label>
            <input class="ww-input" id="ls-max" name="ls-max" inputmode="decimal" [value]="maxValue()" (input)="maxValue.set($any($event.target).value)" /></div>
          <div class="ww-field" [class.is-invalid]="!!e['effectiveFrom']"><label for="ls-eff">{{ s.effective }} <span class="ww-req">{{ s.req }}</span></label>
            <input class="ww-input" id="ls-eff" name="ls-eff" type="date" [value]="effectiveFrom()" (input)="effectiveFrom.set($any($event.target).value)" (change)="effectiveFrom.set($any($event.target).value)"
              [attr.aria-invalid]="!!e['effectiveFrom']" aria-describedby="ls-eff-e" />
            @if (e['effectiveFrom']) { <span class="ww-error" id="ls-eff-e">{{ e['effectiveFrom'] }}</span> }</div>
          <div class="ww-field"><label for="ls-cit">{{ s.citation }} <span class="ww-req">{{ s.opt }}</span></label>
            <input class="ww-input" id="ls-cit" name="ls-cit" maxlength="500" [value]="citation()" (input)="citation.set($any($event.target).value)" /></div>
        </div>
        @if (formFailure()) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><p>{{ formFailure() }}</p></div> }
        <div class="ww-formfoot"><button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ s.save }}</button>
          <button type="button" class="ww-btn" (click)="editing.set(false)">{{ s.cancel }}</button></div>
      </form>
    }
    <div class="ww-card">
      <div class="ww-check"><input type="checkbox" id="ls-ret" [checked]="showRetired()" (change)="showRetired.set($any($event.target).checked)" /><label for="ls-ret">{{ s.showRetired }}</label></div>
      @if (items(); as list) {
        @if (visible().length) {
          <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ s.title }}</caption>
            <thead><tr><th scope="col">{{ s.key }}</th><th scope="col">{{ s.appliesTo }}</th><th scope="col">{{ s.min }}</th><th scope="col">{{ s.max }}</th><th scope="col">{{ s.unit }}</th>
              <th scope="col">{{ s.effective }}</th><th scope="col">{{ s.citation }}</th><th scope="col"><span class="ww-sr">{{ s.change }}</span></th></tr></thead>
            <tbody>@for (r of visible(); track r.id) {
              <tr><td class="ww-mono">{{ r.limitKey }}</td><td>{{ appliesTo(r) }}</td><td class="ww-num">{{ shown(r.minValue) }}</td><td class="ww-num">{{ shown(r.maxValue) }}</td>
                <td>{{ r.unitLabel ?? '' }}</td><td>{{ r.effectiveFrom }}@if (r.retiredAt) { <span class="ww-chip ww-chip--neutral">{{ s.retired }}</span> }</td><td>{{ r.citation ?? '' }}</td>
                <td>@if (!r.retiredAt) {
                  <button type="button" class="ww-btn ww-btn-sm" [attr.aria-label]="named(s.changeName, r)" (click)="openChange(r)">{{ s.change }}</button>
                  <button type="button" class="ww-btn ww-btn-sm" [attr.aria-label]="named(s.retireName, r)" (click)="startRetire(r)">{{ s.retire }}</button>
                }
                @if (retiring() === r.id) {
                  <form class="ww-form" data-ww-form="limit-set-retire" [attr.aria-label]="named(s.retireName, r)" (submit)="$event.preventDefault(); retire(r)" novalidate>
                    <div class="ww-field" [class.is-invalid]="!!errors()['reason']"><label for="ls-rr">{{ s.reason }} <span class="ww-req">{{ s.req }}</span></label>
                      <input class="ww-input" id="ls-rr" name="ls-rr" maxlength="500" [value]="reason()" (input)="reason.set($any($event.target).value)" aria-describedby="ls-rr-e" />
                      @if (errors()['reason']) { <span class="ww-error" id="ls-rr-e">{{ errors()['reason'] }}</span> }</div>
                    <div class="ww-formfoot"><button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ s.retire }}</button>
                      <button type="button" class="ww-btn" (click)="retiring.set(null)">{{ s.cancel }}</button></div>
                  </form>
                }</td></tr>
            }</tbody></table></div>
        } @else { <p class="ww-muted">{{ s.none }}</p> }
      } @else { <div class="ww-loading" role="status">{{ s.loading }}</div> }
    </div>
  `,
})
export class LimitSetsPage implements OnInit {
  readonly s = LS;
  readonly sourceKinds = ['asset_class', 'pack'];
  private readonly api = inject(Api);
  private readonly session = inject(Session);
  private readonly saved = inject(Saved);
  private readonly ops = new OperationIds();
  readonly items = signal<LimitSet[] | null>(null);
  readonly note = signal<string | null>(null);
  readonly failure = signal<string | null>(null);
  readonly formFailure = signal<string | null>(null);
  readonly classes = signal<Ref[]>([]);
  readonly units = signal<Ref[]>([]);
  readonly editing = signal(false);
  readonly changing = signal<LimitSet | null>(null);
  readonly retiring = signal<string | null>(null);
  readonly showRetired = signal(false);
  readonly busy = signal(false);
  readonly errors = signal<Record<string, string>>({});
  readonly source = signal('asset_class');
  readonly classId = signal('');
  readonly packCode = signal('');
  readonly limitKey = signal('');
  readonly minValue = signal('');
  readonly maxValue = signal('');
  readonly unitId = signal('');
  readonly effectiveFrom = signal('');
  readonly citation = signal('');
  readonly reason = signal('');

  shown = shown;
  visible = () => (this.items() ?? []).filter((r) => this.showRetired() || !r.retiredAt);
  named = (t: string, r: LimitSet) => fill(t, { key: r.limitKey });
  appliesTo = (r: LimitSet) => (r.sourceKind === 'pack' ? `${LS.sources['pack']}: ${r.packCode ?? ''}` : `${LS.sources['asset_class']}: ${r.assetClassName ?? this.classes().find((c) => c.id === r.assetClassId)?.name ?? ''}`);
  editTitle = () => (this.changing() ? fill(LS.changeName, { key: this.changing()!.limitKey }) : LS.add);

  ngOnInit(): void {
    void this.load();
    if (this.session.can('asset_classes.view')) {
      void this.api.get<Ref[]>('/asset-classes/selectable').then((l) => this.classes.set(Array.isArray(l) ? l : []), () => undefined);
    }
    if (this.session.can('meters.view')) {
      void this.api.get<{ units?: { id: string; label: string; active?: boolean }[] }>('/meters/lookups').then(
        (l) => this.units.set((l?.units ?? []).filter((u) => u.active !== false).map((u) => ({ id: u.id, name: u.label }))),
        () => undefined,
      );
    }
  }

  async load(): Promise<void> {
    try {
      const r = await this.api.get<{ items?: LimitSet[]; note?: string }>('/checklists/limit-sets');
      this.items.set(r?.items ?? []);
      this.note.set(r?.note ?? null);
      this.failure.set(null);
    } catch (x) {
      this.items.set(this.items() ?? []);
      this.failure.set(sentence(x, LS.loadFailed));
    }
  }

  openAdd(): void {
    this.changing.set(null);
    this.source.set('asset_class');
    this.classId.set('');
    this.packCode.set('');
    this.limitKey.set('');
    this.minValue.set('');
    this.maxValue.set('');
    this.unitId.set('');
    this.effectiveFrom.set(todayIso());
    this.citation.set('');
    this.errors.set({});
    this.formFailure.set(null);
    this.editing.set(true);
  }

  openChange(r: LimitSet): void {
    this.changing.set(r);
    this.source.set(r.sourceKind);
    this.classId.set(r.assetClassId ?? '');
    this.packCode.set(r.packCode ?? '');
    this.limitKey.set(r.limitKey);
    this.minValue.set(shown(r.minValue));
    this.maxValue.set(shown(r.maxValue));
    this.unitId.set(r.unitValueId ?? '');
    this.effectiveFrom.set(todayIso());
    this.citation.set(r.citation ?? '');
    this.errors.set({});
    this.formFailure.set(null);
    this.editing.set(true);
  }

  async save(): Promise<void> {
    if (this.busy()) return;
    this.formFailure.set(null);
    const e: Record<string, string> = {};
    if (!this.limitKey().trim()) e['limitKey'] = LS.keyRequired;
    if (!this.effectiveFrom()) e['effectiveFrom'] = LS.effectiveRequired;
    this.errors.set(e);
    if (Object.keys(e).length) return;
    const changing = this.changing();
    this.busy.set(true);
    try {
      if (changing) {
        await this.api.put(`/checklists/limit-sets/${changing.id}`, {
          minValue: num(this.minValue()), maxValue: num(this.maxValue()), unitValueId: this.unitId() || null, effectiveFrom: this.effectiveFrom(),
          citation: this.citation().trim() || null, rowVersion: changing.rowVersion,
        });
      } else {
        const body = {
          sourceKind: this.source(), assetClassId: this.source() === 'asset_class' ? this.classId() || null : null, packCode: this.source() === 'pack' ? this.packCode().trim() || null : null,
          limitKey: this.limitKey().trim(), minValue: num(this.minValue()), maxValue: num(this.maxValue()), unitValueId: this.unitId() || null, effectiveFrom: this.effectiveFrom(),
          citation: this.citation().trim() || null,
        };
        await this.ops.run('limit-set', (h) => this.api.post('/checklists/limit-sets', body, h));
      }
      this.editing.set(false);
      this.changing.set(null);
      this.saved.saved(LS.saved);
      await this.load();
    } catch (x) {
      this.formFailure.set(sentence(x, LS.failed));
    } finally {
      this.busy.set(false);
    }
  }

  startRetire(r: LimitSet): void {
    this.reason.set('');
    this.errors.set({});
    this.retiring.set(r.id);
  }

  async retire(r: LimitSet): Promise<void> {
    if (this.busy()) return;
    if (this.reason().trim().length < 3) {
      this.errors.set({ reason: LS.reasonRequired });
      return;
    }
    this.busy.set(true);
    this.failure.set(null);
    try {
      await this.api.post(`/checklists/limit-sets/${r.id}/retire`, { reason: this.reason().trim() });
      this.retiring.set(null);
      this.saved.saved(LS.retiredDone);
      await this.load();
    } catch (x) {
      this.failure.set(sentence(x, LS.failed));
    } finally {
      this.busy.set(false);
    }
  }
}
