import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { ntf } from '../../core/strings/notifications';
import { ntf3 } from '../../core/strings/notifications-r3b';
import { StateBanner } from '../../shell/ui';
import { StatusBadge } from '../../shell/table/status-badge';
import { Saved } from '../../shell/feedback';
import { PreferenceRow, PreferencesView, validateQuiet } from './models';

/** One editable row of the preferences table. */
interface Draft {
  typeCode: string;
  typeName: string;
  emergency: boolean;
  inApp: boolean;
  email: boolean;
  push: boolean;
}

/**
 * Run 8 WOM-33-R8 (R8-46, K8-61(6)): push is offered for exactly these five work order types (the server's PushTypes.Allowed); the
 * emergency one is always on. A push choice on any other type would be refused (422), so no switch is drawn for it.
 */
const PUSH_TYPES = ['work_order_assigned', 'work_order_status_changed', 'work_order_approval_needed', 'work_order_overdue', 'work_order_emergency'];

/** Run 8 R4b: the channel sentence while the organization has push on (the R3b sentence says push is not available). */
const CHANNELS_WITH_PUSH = 'Wrenchwell sends email, in-app and phone push notices. Push goes to the phones you have signed in on with the app.';

/** Summary text of the quiet-hours window shown per row ("Every day 22:00-06:00", "Mon, Tue 22:00-06:00", "None"). */
export function quietText(start: string, end: string, days: number[]): string {
  if (!start || !end) return ntf.prefs.none;
  const which = days.length === 0 ? ntf.prefs.everyDay : [...days].sort().map((d) => ntf.prefs.days[d]).join(', ');
  return `${which} ${start}-${end}`;
}

/**
 * scr-ntf-preferences (SCR-NTF-002): the user's own channels per type, one quiet-hours window and digest. Emergency
 * types are always on and override quiet hours; push is stated as not available (PLT-27 AC2, AC6); no SMS channel.
 */
@Component({
  selector: 'ww-ntf-preferences',
  imports: [FormsModule, RouterLink, StateBanner, StatusBadge],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/account">{{ s.prefs.crumbAccount }}</a></li><li aria-current="page">{{ s.prefs.title }}</li></ol></nav>
    <div class="ww-pagehead">
      <div><h1>{{ s.prefs.title }}</h1><p class="ww-sub">{{ s.prefs.intro }}</p></div>
      <div class="ww-mainaction"><button type="button" class="ww-btn ww-btn--primary" [disabled]="!view() || locked() || saving()" (click)="save()">{{ s.prefs.save }}</button></div>
    </div>
    @if (conflict()) {
      <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
        <div><h2>{{ s.prefs.conflictTitle }}</h2><p>{{ s.prefs.conflictBody }}</p><div class="ww-actions"><button type="button" class="ww-btn" (click)="load()">{{ s.prefs.reload }}</button></div></div></div>
    }
    @if (summary()) { <div class="ww-banner ww-banner--error" role="alert" id="pref-summary"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><p>{{ summary() }}</p></div> }
    <ww-state [error]="saveError()" [what]="s.prefs.what" [retryable]="false" />
    <ww-state [error]="error()" [what]="s.prefs.what" [unavailableTitle]="s.prefs.unavailableTitle" [unavailableBody]="s.prefs.unavailableBody" (retry)="load()" />
    @if (loading()) {
      <div class="ww-card" role="status" aria-live="polite"><div class="ww-progress"><i></i></div><div class="ww-loading">{{ s.prefs.loading }}</div></div>
    } @else if (view(); as v) {
      @if (locked()) {
        <div class="ww-banner ww-banner--locked" role="status"><span class="ww-banner-ico" aria-hidden="true">&#128274;</span><div><h2>{{ s.prefs.lockedTitle }}</h2><p>{{ s.prefs.lockedBody }}</p></div></div>
      }
      <form data-ww-form="preferences-save" class="ww-form ww-form--wide" (ngSubmit)="save()" novalidate>
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table">
          <caption class="ww-sr">{{ s.prefs.caption }}</caption>
          <thead><tr><th scope="col">{{ s.prefs.type }}</th><th scope="col">{{ s.prefs.inApp }}</th><th scope="col">{{ s.prefs.email }}</th>@if (pushOn()) { <th scope="col">Push</th> }<th scope="col">{{ s.prefs.quiet }}</th></tr></thead>
          <tbody>@for (r of rows(); track r.typeCode; let i = $index) {
            <tr>
              <td>{{ r.typeName }}</td>
              @if (r.emergency) {
                <td><ww-status-badge [label]="s.prefs.alwaysOn" tone="danger" /></td>
                <td><ww-status-badge [label]="s.prefs.alwaysOn" tone="danger" /></td>
                @if (pushOn()) { <td>@if (offered(r.typeCode)) { <ww-status-badge [label]="s.prefs.alwaysOn" tone="danger" /> } @else { - }</td> }
                <td>{{ s.prefs.overrides }}</td>
              } @else {
                <td><div class="ww-check"><input type="checkbox" [id]="'ia' + i" [name]="'ia' + i" [(ngModel)]="r.inApp" [disabled]="locked()" /><label [for]="'ia' + i">{{ s.prefs.inApp }}<span class="ww-sr">: {{ r.typeName }}</span></label></div></td>
                <td><div class="ww-check"><input type="checkbox" [id]="'em' + i" [name]="'em' + i" [(ngModel)]="r.email" [disabled]="locked()" /><label [for]="'em' + i">{{ s.prefs.email }}<span class="ww-sr">: {{ r.typeName }}</span></label></div></td>
                @if (pushOn()) {
                  <td>@if (offered(r.typeCode)) { <div class="ww-check"><input type="checkbox" [id]="'pu' + i" [name]="'pu' + i" [(ngModel)]="r.push" [disabled]="locked()" /><label [for]="'pu' + i">Push<span class="ww-sr">: {{ r.typeName }}</span></label></div> } @else { - }</td>
                }
                <td>{{ quiet() }}</td>
              }
            </tr>
          }</tbody>
        </table></div>
        <div class="ww-grid2">
          <div class="ww-field" [class.is-invalid]="errors()['quietStart'] || errors()['quietHours']">
            <label for="qs">{{ s.prefs.quietStart }} <span class="ww-req">{{ s.prefs.optional }}</span></label>
            <input class="ww-input" id="qs" name="qs" type="time" [(ngModel)]="quietStart" [disabled]="locked()" aria-describedby="qh-hint qh-err" />
          </div>
          <div class="ww-field" [class.is-invalid]="errors()['quietEnd'] || errors()['quietHours']">
            <label for="qe">{{ s.prefs.quietEnd }} <span class="ww-req">{{ s.prefs.optional }}</span></label>
            <input class="ww-input" id="qe" name="qe" type="time" [(ngModel)]="quietEnd" [disabled]="locked()" aria-describedby="qh-hint qh-err" />
          </div>
        </div>
        <span class="ww-hint" id="qh-hint">{{ zoneHint() }}</span>
        @if (errors()['quietHours'] || errors()['quietEnd'] || errors()['quietStart']) { <span class="ww-error" id="qh-err">{{ errors()['quietHours'] || errors()['quietEnd'] || errors()['quietStart'] }}</span> }
        <fieldset class="ww-field">
          <legend>{{ s.prefs.quietDays }} <span class="ww-req">{{ s.prefs.optional }}</span></legend>
          <div class="ww-chip-set">@for (d of dayIndexes; track d) {
            <div class="ww-check"><input type="checkbox" [id]="'qd' + d" [name]="'qd' + d" [checked]="days().includes(d)" (change)="toggleDay(d)" [disabled]="locked()" /><label [for]="'qd' + d"><span aria-hidden="true">{{ s.prefs.days[d] }}</span><span class="ww-sr">{{ s.prefs.dayNames[d] }}</span></label></div>
          }</div>
        </fieldset>
        <div class="ww-field">
          <label for="dg">{{ s.prefs.digest }} <span class="ww-req">{{ s.prefs.optional }}</span></label>
          <select class="ww-select" id="dg" name="dg" [(ngModel)]="digest" [disabled]="locked()"><option value="none">{{ s.prefs.immediate }}</option><option value="daily">{{ s.prefs.daily }}</option></select>
        </div>
        @if (pushOn()) { <p>{{ v.pushNote }} {{ s.prefs.note }}</p><p id="pref-channels">{{ channelsWithPush }}</p> }
        @else { <p><ww-status-badge [label]="s.prefs.push" tone="neutral" /> {{ s.prefs.note }}</p><p id="pref-channels">{{ channels }}</p> }
        <div class="ww-formfoot"><button class="ww-btn ww-btn--primary" type="submit" [disabled]="locked() || saving()">{{ s.prefs.save }}</button><a class="ww-btn" routerLink="/notifications">{{ s.prefs.cancel }}</a></div>
      </form>
    }
  `,
})
export class PreferencesPage implements OnInit {
  readonly s = ntf;
  /** R3b WOM-33a (F50): email and in-app only; push is not built, so emergencies need a phone call. */
  readonly channels = ntf3.channels;
  readonly channelsWithPush = CHANNELS_WITH_PUSH;
  private readonly api = inject(Api);
  private readonly feedback = inject(Saved);
  readonly view = signal<PreferencesView | null>(null);
  readonly rows = signal<Draft[]>([]);
  readonly days = signal<number[]>([]);
  readonly loading = signal(true);
  readonly saving = signal(false);
  readonly saved = signal(false);
  readonly conflict = signal(false);
  readonly error = signal<ApiError | null>(null);
  readonly saveError = signal<ApiError | null>(null);
  readonly errors = signal<Record<string, string>>({});
  readonly summary = signal<string | null>(null);
  readonly locked = computed(() => this.view()?.locked ?? false);
  /** K8-62(7): the organization has push enabled - the boolean decides, never the pushNote sentence. */
  readonly pushOn = computed(() => this.view()?.pushEnabled === true);
  readonly offered = (code: string) => PUSH_TYPES.includes(code);
  readonly zoneHint = computed(() => fmt(ntf.prefs.quietHint, { zone: this.view()?.timeZone }));
  readonly dayIndexes = [1, 2, 3, 4, 5, 6, 0];
  quietStart = '';
  quietEnd = '';
  digest = 'none';

  quiet(): string {
    return quietText(this.quietStart, this.quietEnd, this.days());
  }

  ngOnInit(): void {
    void this.load();
  }

  async load(): Promise<void> {
    this.loading.set(true);
    this.error.set(null);
    this.conflict.set(false);
    try {
      this.apply(await this.api.get<PreferencesView>('/notifications/preferences'));
    } catch (e) {
      this.error.set(e as ApiError);
      this.view.set(null);
    } finally {
      this.loading.set(false);
    }
  }

  toggleDay(d: number): void {
    this.days.set(this.days().includes(d) ? this.days().filter((x) => x !== d) : [...this.days(), d]);
  }

  async save(): Promise<void> {
    const v = this.view();
    if (!v || this.locked()) return;
    this.saved.set(false);
    this.saveError.set(null);
    this.conflict.set(false);
    const local = validateQuiet(this.quietStart, this.quietEnd);
    const msgs: Record<string, string> = {};
    if (local['quietHours']) msgs['quietHours'] = ntf.prefs.bothTimes;
    if (local['quietEnd']) msgs['quietEnd'] = ntf.prefs.sameTimes;
    this.errors.set(msgs);
    if (Object.keys(msgs).length) {
      this.summary.set(fmt(ntf.prefs.fix, { count: Object.keys(msgs).length }));
      document.getElementById('qs')?.focus();
      return;
    }

    this.summary.set(null);
    this.saving.set(true);
    try {
      const body = {
        // push is sent only while the organization has it on and only for an offered type (absent keeps the stored choice; K8-61(6),(8))
        types: this.rows().filter((r) => !r.emergency).map((r) => (this.pushOn() && this.offered(r.typeCode)
          ? { typeCode: r.typeCode, inApp: r.inApp, email: r.email, push: r.push }
          : { typeCode: r.typeCode, inApp: r.inApp, email: r.email })),
        quietStart: this.quietStart || null, quietEnd: this.quietEnd || null, quietDays: [...this.days()].sort(), digest: this.digest, version: v.version,
      };
      this.apply(await this.api.put<PreferencesView>('/notifications/preferences', body));
      this.saved.set(true);
      // rule 9.10: the toast confirms the save (it replaces the Run 1 banner, same sentence)
      this.feedback.saved(ntf.prefs.saved);
    } catch (e) {
      const err = e as ApiError;
      if (err.kind === 'conflict') this.conflict.set(true);
      else if (err.kind === 'validation') {
        this.errors.set(err.fieldErrors());
        this.summary.set(fmt(ntf.prefs.fix, { count: Object.keys(err.fieldErrors()).length || 1 }));
      } else this.saveError.set(err);
    } finally {
      this.saving.set(false);
    }
  }

  private apply(v: PreferencesView): void {
    this.view.set(v);
    this.rows.set(v.types.map((t: PreferenceRow) => ({ typeCode: t.typeCode, typeName: t.typeName, emergency: t.emergency, inApp: t.inApp, email: t.email, push: t.push === true })));
    this.quietStart = v.quietHours.start ?? '';
    this.quietEnd = v.quietHours.end ?? '';
    this.days.set([...v.quietHours.days]);
    this.digest = v.digest || 'none';
  }
}
