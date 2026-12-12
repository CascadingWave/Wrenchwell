import { ChangeDetectionStrategy, Component, OnInit, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { DirtyTracker } from '../../shell/dirty';
import { Saved } from '../../shell/feedback';
import { StateBanner } from '../../shell/ui';
import { DEV_FORMS, DeviceSettings, refusal } from './dev-models';

/** One field of the Offline use card: the server field it edits, its label, hint, and (auto-lock only) the minutes shown for seconds. */
interface FieldDef {
  key: keyof DeviceSettings & string;
  id: string;
  label: string;
  hint: string;
  minutes?: boolean;
}

/**
 * The fields in the mockup's order (scr-dev-settings "Offline use"), plus, in the same field pattern, the values the entries and the server
 * require that the mockup lacks (K8-62(4): idle and absolute session limits, PLT-19-R8; the daily upload quota, MR8-21). Auto-lock is shown in
 * minutes as the mockup does and sent in the server's seconds. The late-entry margin is not a /devices/settings value and is not shown.
 */
const FIELDS: FieldDef[] = [
  { key: 'horizonDays', id: 'dev-s-h', label: 'Download window (days of work)', hint: 'How far ahead assigned work is downloaded.' },
  { key: 'storageLimitMb', id: 'dev-s-sl', label: 'Storage limit on device (MB)', hint: 'The app shows this limit and a Download more action.' },
  { key: 'offlineSignInHours', id: 'dev-s-osp', label: 'Offline sign-in period (hours)', hint: 'How long cached credentials work with no connection. After this the user must connect.' },
  { key: 'autoLockSeconds', id: 'dev-s-al', label: 'Auto-lock after (minutes)', hint: 'Biometric or PIN is asked again.', minutes: true },
  { key: 'finalSyncWindowSeconds', id: 'dev-s-fs', label: 'Final-sync window before wipe (seconds)', hint: 'The app tries one last send in this time.' },
  { key: 'workstationIdleMinutes', id: 'dev-s-wi', label: 'Workstation idle sign-out (minutes)', hint: 'Shared devices (PLT-19).' },
  { key: 'refreshIdleDays', id: 'dev-s-ri', label: 'Idle session limit (days)', hint: 'A phone not used for this long must sign in again.' },
  { key: 'refreshAbsoluteDays', id: 'dev-s-ra', label: 'Absolute session limit (days)', hint: 'Every phone signs in again after this, used or not.' },
  { key: 'uploadQuotaMbPerDay', id: 'dev-s-uq', label: 'Daily upload quota per device (MB)', hint: 'Photos and files a device may send in one day.' },
];

const UNIT: Record<string, string> = { megabytes: 'MB' };

/**
 * scr-dev-settings (/admin/devices/settings; MR8-21, PLT-19-R8-AC3, K8-49, K8-52, K8-61(1), K8-62(4)): the administrator-set mobile values.
 * The helper text states each field's bound as the SERVER sends it (bounds in GET /devices/settings, from MobileSettingBounds); an out-of-range
 * value is refused by the server (422) with its bound shown at the field and the typed value kept. A save writes a rule DRAFT that a different
 * administrator approves (K8-49), so the screen says it is waiting for approval; a second waiting draft is refused (409, the server's words).
 * The IP allow-list's effect on phones is stated read-only (K8-52). Push is on its own page (Push settings).
 */
@Component({
  selector: 'ww-dev-settings',
  imports: [RouterLink, StateBanner],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/admin/devices">Devices</a></li><li aria-current="page">Mobile settings</li></ol></nav>
    <div class="ww-pagehead"><div><h1>Mobile settings</h1><p class="ww-sub">Offline window, offline sign-in period, session limits and the push provider.</p></div></div>
    @if (pending()) {
      <div class="ww-banner ww-banner--success" role="status"><span class="ww-banner-ico" aria-hidden="true">&#10003;</span>
        <div><h2>Saved as a change waiting for approval</h2><p>A different administrator approves it; devices use the values in force until then. Logged.</p></div></div>
    }
    @if (failure(); as f) {
      <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>Mobile settings could not be saved</h2><p>{{ f }}</p></div></div>
    }
    @if (error(); as e) {
      <ww-state [error]="e" what="mobile settings" whatData="Mobile settings" (retry)="load()" />
    } @else if (view(); as v) {
      <form [attr.data-ww-form]="forms.settings" (submit)="$event.preventDefault(); save()" novalidate>
        <div class="ww-card"><h2>Offline use</h2><div class="ww-form ww-form--wide">
          @for (f of fields; track f.key) {
            <div class="ww-field" [class.is-invalid]="!!errors()[f.key]"><label [for]="f.id">{{ f.label }}</label>
              <input class="ww-input" type="number" inputmode="decimal" [id]="f.id" [value]="values()[f.key]" (input)="set(f.key, $any($event.target).value)"
                [attr.aria-invalid]="errors()[f.key] ? 'true' : null" [attr.aria-describedby]="f.id + '-h' + (errors()[f.key] ? ' ' + f.id + '-e' : '')">
              <span class="ww-hint" [id]="f.id + '-h'">{{ f.hint }} {{ boundText(f) }}</span>
              @if (errors()[f.key]; as fe) { <span class="ww-error" [id]="f.id + '-e'">{{ fe }}</span> }</div>
          }
          <div class="ww-field"><span class="ww-label">Sign-in token life</span><p>{{ v.accessMinutes }} minutes (fixed)</p></div>
        </div></div>
        <div class="ww-actions"><button class="ww-btn ww-btn--primary" type="submit" [disabled]="busy()">Save settings</button>
          <button class="ww-btn" type="button" (click)="reset()">Cancel</button></div>
      </form>
      <div class="ww-card"><h2>Reachability</h2>
        <dl class="ww-kv"><dt>IP allow-list</dt><dd>Phones on mobile data (cellular) are refused when an IP allow-list is set for their team or for them. Set allow-lists per group,
          for example office roles only; the warning is shown where the list is set.</dd>
          <dt>Connection</dt><dd>Field phones reach this server over its HTTPS endpoint or VPN.</dd></dl></div>
      <div class="ww-card"><h2>Push notifications</h2><p>The push provider, its credential and the enable step that needs a second administrator.</p>
        <div class="ww-actions"><a class="ww-btn" routerLink="/admin/devices/push-settings">Push settings</a></div></div>
    } @else {
      <div class="ww-card" role="status" aria-live="polite"><div class="ww-loading">Loading mobile settings</div></div>
    }
  `,
})
export class DevSettings implements OnInit {
  readonly forms = DEV_FORMS;
  readonly fields = FIELDS;
  private readonly api = inject(Api);
  private readonly saved = inject(Saved);
  private readonly dirty = inject(DirtyTracker);
  readonly view = signal<DeviceSettings | null>(null);
  /** What the form shows, as typed (auto-lock in minutes). */
  readonly values = signal<Record<string, string>>({});
  readonly errors = signal<Record<string, string>>({});
  readonly error = signal<ApiError | null>(null);
  readonly failure = signal<string | null>(null);
  readonly pending = signal(false);
  readonly busy = signal(false);

  ngOnInit(): void {
    void this.load();
  }

  async load(): Promise<void> {
    this.error.set(null);
    try {
      const v = await this.api.get<DeviceSettings>('/devices/settings');
      this.view.set(v);
      this.reset();
    } catch (e) {
      this.view.set(null);
      this.error.set(e as ApiError);
    }
  }

  /** The bound as the server states it, in the field's own unit (auto-lock: the server's seconds, also in minutes). */
  boundText(f: FieldDef): string {
    const b = this.view()?.bounds?.[f.key];
    if (!b) return '';
    if (f.minutes) return `Between ${b.min} and ${b.max} ${b.unit} (${b.min / 60} to ${b.max / 60} minutes).`;
    return `Between ${b.min} and ${b.max} ${UNIT[b.unit] ?? b.unit}.`;
  }

  set(key: string, value: string): void {
    this.values.update((v) => ({ ...v, [key]: value }));
  }

  reset(): void {
    const v = this.view();
    if (!v) return;
    const out: Record<string, string> = {};
    for (const f of FIELDS) out[f.key] = this.shown(f, v[f.key] as number);
    this.values.set(out);
    this.errors.set({});
    this.failure.set(null);
    this.dirty.clear(DEV_FORMS.settings);
  }

  async save(): Promise<void> {
    const v = this.view();
    if (!v || this.busy()) return;
    this.pending.set(false);
    this.failure.set(null);
    const body: Record<string, number> = {};
    const errs: Record<string, string> = {};
    for (const f of FIELDS) {
      const raw = (this.values()[f.key] ?? '').trim();
      if (raw === this.shown(f, v[f.key] as number)) continue;
      const n = Number(raw);
      if (raw === '' || !Number.isFinite(n)) {
        errs[f.key] = 'Enter a number.';
        continue;
      }
      body[f.key] = f.minutes ? Math.round(n * 60) : Math.round(n);
    }
    this.errors.set(errs);
    if (Object.keys(errs).length) return;
    if (!Object.keys(body).length) {
      this.failure.set('Nothing was changed.');
      return;
    }
    this.busy.set(true);
    try {
      await this.api.put('/devices/settings', body);
      this.saved.saved('Mobile settings saved as a change waiting for approval.');
      this.pending.set(true);
      await this.load();
    } catch (e) {
      const err = e as ApiError;
      const fe = err?.fieldErrors?.() ?? {};
      if (err?.kind === 'validation' && Object.keys(fe).length) {
        this.errors.set(fe);
        const first = FIELDS.find((f) => fe[f.key]);
        if (first) setTimeout(() => document.getElementById(first.id)?.focus());
      } else this.failure.set(refusal(e));
    } finally {
      this.busy.set(false);
    }
  }

  private shown(f: FieldDef, value: number): string {
    return String(f.minutes ? value / 60 : value);
  }
}
