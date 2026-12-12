import { ChangeDetectionStrategy, Component, OnInit, inject, output, signal } from '@angular/core';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { DirtyTracker } from '../../shell/dirty';
import { WoDialog } from '../work-orders/dialog';
import { INS_EXISTING_FORM } from './form-keys';
import { InspectionView } from './ins-models';
import { ins } from './ins-strings';
import { problemErrors, refusalOf } from './pm-models';

interface Option { id: string; label: string }

/** The form field id of each server field (422 messages are shown at their field). */
const IDS: Record<string, string> = {
  assetId: 'ie-asset-q', locationId: 'ie-loc', requirementName: 'ie-req', authority: 'ie-auth', performedLocalDate: 'ie-perf', inspectorName: 'ie-insp',
  inspectorCompany: 'ie-co', certificateNumber: 'ie-num', certificateExpiryLocalDate: 'ie-exp', note: 'ie-note',
};

/**
 * "Add existing certificate" of scr-ins-tracker-list (dialog ins-existing; spec 4.3, PMS-22 AC5, K79, K89): a certificate issued before
 * Wrenchwell is recorded Passed with source entered and no PM link (G4-A4, K97: a DIFFERENT person with scheduling.approve then seals it
 * on the inspection detail), so it is tracked and reminded before expiry. An asset (through the
 * asset search) or a location is required, checked here before anything is posted (the server checks again). There is no free-standing
 * file route, so an entered certificate carries no file here (K89); a file can follow as an addendum where the item has a work order.
 */
@Component({
  selector: 'ww-ins-existing-dialog',
  imports: [WoDialog],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <ww-wo-dialog [heading]="s.title" [intro]="s.intro" (dismissed)="close()">
      @if (failure(); as f) { <div class="ww-banner ww-banner--error" role="alert" id="ie-fail" tabindex="-1"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
        <div><h2>{{ s.failed }}</h2><p>{{ f }}</p></div></div> }
      @let e = errors();
      <form class="ww-form" [attr.data-ww-form]="key" [attr.aria-label]="s.label" (submit)="$event.preventDefault(); submit()" novalidate>
        <div class="ww-field" [class.is-invalid]="!!e['assetId']"><label for="ie-asset-q">{{ s.asset }} <span class="ww-req">{{ c.opt }}</span></label>
          <input class="ww-input" id="ie-asset-q" type="search" maxlength="100" [value]="query()" (input)="query.set($any($event.target).value)"
            (keydown.enter)="$event.preventDefault(); search()" aria-describedby="ie-asset-h ie-asset-e" [attr.aria-invalid]="e['assetId'] ? 'true' : null" />
          <span class="ww-hint" id="ie-asset-h">{{ s.assetHint }}</span>
          <label class="ww-sr" for="ie-asset-sel">{{ s.results }}</label>
          <select class="ww-select" id="ie-asset-sel" (change)="pick($any($event.target).value); $any($event.target).value = ''">
            <option value="">{{ s.chooseAsset }}</option>
            @for (r of results(); track r.id) { <option [value]="r.id">{{ r.label }}</option> }
          </select>
          <span class="ww-hint" role="status" aria-live="polite">{{ message() }}</span>
          @if (asset(); as a) { <p>{{ selectedText(a.label) }} <button type="button" class="ww-btn ww-btn-sm" (click)="asset.set(null)">{{ s.clearAsset }}</button></p> }
          @if (e['assetId']) { <span class="ww-error" id="ie-asset-e">{{ e['assetId'] }}</span> }</div>
        @if (locations().length) {
          <div class="ww-field" [class.is-invalid]="!!e['locationId']"><label for="ie-loc">{{ s.location }} <span class="ww-req">{{ c.opt }}</span></label>
            <select class="ww-select" id="ie-loc" (change)="location.set($any($event.target).value)">
              <option value="" [selected]="!location()">{{ s.noLocation }}</option>
              @for (l of locations(); track l.id) { <option [value]="l.id" [selected]="l.id === location()">{{ l.label }}</option> }
            </select>
            @if (e['locationId']) { <span class="ww-error">{{ e['locationId'] }}</span> }</div>
        }
        <div class="ww-field" [class.is-invalid]="!!e['requirementName']"><label for="ie-req">{{ s.requirement }} <span class="ww-req">{{ c.req }}</span></label>
          <input class="ww-input" id="ie-req" type="text" maxlength="200" [value]="requirement()" (input)="requirement.set($any($event.target).value)"
            aria-describedby="ie-req-e" [attr.aria-invalid]="e['requirementName'] ? 'true' : null" />
          @if (e['requirementName']) { <span class="ww-error" id="ie-req-e">{{ e['requirementName'] }}</span> }</div>
        <div class="ww-field" [class.is-invalid]="!!e['authority']"><label for="ie-auth">{{ s.authority }} <span class="ww-req">{{ c.opt }}</span></label>
          <input class="ww-input" id="ie-auth" type="text" maxlength="200" [value]="authority()" (input)="authority.set($any($event.target).value)" />
          @if (e['authority']) { <span class="ww-error">{{ e['authority'] }}</span> }</div>
        <div class="ww-field" [class.is-invalid]="!!e['performedLocalDate']"><label for="ie-perf">{{ s.performed }} <span class="ww-req">{{ c.opt }}</span></label>
          <input class="ww-input" id="ie-perf" type="date" [value]="performed()" (input)="performed.set($any($event.target).value)" />
          @if (e['performedLocalDate']) { <span class="ww-error">{{ e['performedLocalDate'] }}</span> }</div>
        <div class="ww-field" [class.is-invalid]="!!e['inspectorName']"><label for="ie-insp">{{ s.inspector }} <span class="ww-req">{{ c.opt }}</span></label>
          <input class="ww-input" id="ie-insp" type="text" maxlength="200" [value]="inspector()" (input)="inspector.set($any($event.target).value)" />
          @if (e['inspectorName']) { <span class="ww-error">{{ e['inspectorName'] }}</span> }</div>
        <div class="ww-field" [class.is-invalid]="!!e['inspectorCompany']"><label for="ie-co">{{ s.company }} <span class="ww-req">{{ c.opt }}</span></label>
          <input class="ww-input" id="ie-co" type="text" maxlength="200" [value]="company()" (input)="company.set($any($event.target).value)" />
          @if (e['inspectorCompany']) { <span class="ww-error">{{ e['inspectorCompany'] }}</span> }</div>
        <div class="ww-field" [class.is-invalid]="!!e['certificateNumber']"><label for="ie-num">{{ s.number }} <span class="ww-req">{{ c.req }}</span></label>
          <input class="ww-input" id="ie-num" type="text" maxlength="100" [value]="number()" (input)="number.set($any($event.target).value)"
            aria-describedby="ie-num-e" [attr.aria-invalid]="e['certificateNumber'] ? 'true' : null" />
          @if (e['certificateNumber']) { <span class="ww-error" id="ie-num-e">{{ e['certificateNumber'] }}</span> }</div>
        <div class="ww-field" [class.is-invalid]="!!e['certificateExpiryLocalDate']"><label for="ie-exp">{{ s.expiry }} <span class="ww-req">{{ c.req }}</span></label>
          <input class="ww-input" id="ie-exp" type="date" [value]="expiry()" (input)="expiry.set($any($event.target).value)"
            aria-describedby="ie-exp-e" [attr.aria-invalid]="e['certificateExpiryLocalDate'] ? 'true' : null" />
          @if (e['certificateExpiryLocalDate']) { <span class="ww-error" id="ie-exp-e">{{ e['certificateExpiryLocalDate'] }}</span> }</div>
        <div class="ww-field"><label for="ie-note">{{ s.note }} <span class="ww-req">{{ c.opt }}</span></label>
          <textarea class="ww-textarea" id="ie-note" rows="2" maxlength="1000" [value]="note()" (input)="note.set($any($event.target).value)"></textarea>
          <span class="ww-hint">{{ s.noFile }}</span></div>
        <div class="ww-formfoot">
          <button class="ww-btn ww-btn--primary" type="submit" [disabled]="busy()">{{ s.submit }}</button>
          <button class="ww-btn" type="button" (click)="close()">{{ c.cancel }}</button>
        </div>
      </form>
    </ww-wo-dialog>
  `,
})
export class InsExistingDialog implements OnInit {
  readonly s = ins.existing;
  readonly c = ins.common;
  readonly key = INS_EXISTING_FORM;
  readonly done = output<InspectionView>();
  readonly closed = output<void>();
  private readonly api = inject(Api);
  private readonly dirty = inject(DirtyTracker);

  readonly query = signal('');
  readonly results = signal<Option[]>([]);
  readonly message = signal('');
  readonly asset = signal<Option | null>(null);
  readonly locations = signal<Option[]>([]);
  readonly location = signal('');
  readonly requirement = signal('');
  readonly authority = signal('');
  readonly performed = signal('');
  readonly inspector = signal('');
  readonly company = signal('');
  readonly number = signal('');
  readonly expiry = signal('');
  readonly note = signal('');
  readonly errors = signal<Record<string, string>>({});
  readonly failure = signal<string | null>(null);
  readonly busy = signal(false);

  selectedText = (name: string) => fmt(this.s.selected, { name });

  ngOnInit(): void {
    this.api.get<{ locations?: { id: string; name: string; path?: string }[] }>('/work-orders/lookups')
      .then((l) => this.locations.set((l.locations ?? []).map((x) => ({ id: x.id, label: x.path || x.name }))), () => undefined);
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

  pick(id: string): void {
    const a = this.results().find((x) => x.id === id);
    if (!a) return;
    this.asset.set(a);
    if (this.errors()['assetId']) this.errors.set({ ...this.errors(), assetId: '' });
  }

  async submit(): Promise<void> {
    if (this.busy()) return;
    const e: Record<string, string> = {};
    if (!this.asset() && !this.location()) e['assetId'] = this.s.subjectRequired;
    if (!this.requirement().trim()) e['requirementName'] = this.s.requirementRequired;
    if (!this.number().trim()) e['certificateNumber'] = this.s.numberRequired;
    if (!this.expiry()) e['certificateExpiryLocalDate'] = this.s.expiryRequired;
    this.errors.set(e);
    this.failure.set(null);
    if (Object.keys(e).length) {
      setTimeout(() => document.getElementById(IDS[Object.keys(e)[0]] ?? 'ie-asset-q')?.focus());
      return;
    }
    const t = (v: string) => v.trim() || null;
    this.busy.set(true);
    try {
      const v = await this.api.post<InspectionView>('/scheduling/inspections/existing', {
        assetId: this.asset()?.id ?? null, locationId: this.asset() ? null : this.location() || null, requirementName: t(this.requirement()),
        authority: t(this.authority()), performedLocalDate: this.performed() || null, inspectorName: t(this.inspector()), inspectorCompany: t(this.company()),
        certificateNumber: t(this.number()), certificateExpiryLocalDate: this.expiry() || null, certificateFileId: null, note: t(this.note()),
      });
      this.dirty.clear(INS_EXISTING_FORM);
      this.done.emit(v);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      const fe = problemErrors(x);
      const mapped: Record<string, string> = {};
      const other: string[] = [];
      for (const [k, m] of Object.entries(fe)) {
        if (IDS[k]) mapped[k] = m;
        else other.push(m);
      }
      this.errors.set(mapped);
      if (other.length || !Object.keys(mapped).length) this.failure.set(other.join(' ') || refusalOf(x).detail || this.s.failed);
    } finally {
      this.busy.set(false);
    }
  }

  close(): void {
    this.dirty.clear(INS_EXISTING_FORM);
    this.closed.emit();
  }
}
