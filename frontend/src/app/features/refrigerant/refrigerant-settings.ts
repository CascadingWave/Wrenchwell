import { ChangeDetectionStrategy, Component, computed, effect, inject, signal, untracked } from '@angular/core';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { ref, refR2 } from '../../core/strings/refrigerant';
import { Saved } from '../../shell/feedback';
import { DirtyTracker } from '../../shell/dirty';
import { StateBanner } from '../../shell/ui';
import { todayIn, uuidv7 } from '../assets/models';
import { SettingDraft, SettingItem, itemsOf } from './refrigerant-models';
import { RefrigerantNav } from './refrigerant-pages';

const s = refR2.settings;
/** The settings in their fixed order (spec R2 2.8 and the R1 settings); a key the server does not list yet is left out. */
export const SETTING_ORDER = ['refrigerant.leak_rate_method', 'refrigerant.cylinder_tolerance_oz', 'refrigerant.contractor_documentation_days',
  'refrigerant.late_margin_minutes', 'refrigerant.future_tolerance_minutes'];
/** The choice values of the leak-rate method (the setting's closed list). */
export const METHODS = ['not_chosen', 'annualizing', 'rolling_average'];
const METHOD_KEY = 'refrigerant.leak_rate_method';

/** The value of a setting as text (a method in words, a number as is). */
export function settingValueText(key: string, value: unknown): string {
  if (value === null || value === undefined || value === '') return ref.common.dash;
  return key === METHOD_KEY ? (s.methods[String(value)] ?? String(value)) : String(value);
}

/** The typed value of a draft (a whole number for an int setting, the method code), or the field error. */
export function parseSettingValue(item: { key: string; type: string }, raw: string): { value: unknown } | { error: string } {
  const v = raw.trim();
  if (item.key === METHOD_KEY || item.type === 'choice') return METHODS.includes(v) || (item.type === 'choice' && v) ? { value: v } : { error: s.valueRequired };
  if (item.type === 'int') return /^\d{1,6}$/.test(v) ? { value: Number(v) } : { error: s.valueInvalid };
  return v ? { value: v } : { error: s.valueRequired };
}

/** The refusal of a settings write: the lock (409 setting_locked), the second-person rule, a closed draft, else the server's sentence. */
export function settingRefusal(x: unknown): { code: string | null; text: string } {
  const e = x as ApiError;
  const code = (e?.body as { code?: string } | null)?.code ?? null;
  const text = code === 'setting_locked' ? s.locked : code === 'approver_must_differ' ? s.approverMustDiffer : code === 'setting_not_draft' ? s.notDraft
    : e?.problem?.detail ?? (e instanceof ApiError && e.status === 0 ? ref.common.notSaved : refR2.tx.failed);
  return { code, text };
}

interface DraftForm { value: string; reason: string; from: string; errs: Record<string, string> }

/**
 * Run 14 R2 (REF-21; spec R2 sections 2.8, 3.5 and 8): /refrigerant/settings (refrigerant.view). The refrigerant settings per site in the
 * Fleet settings pattern: the value in force and its source, the open drafts with Approve (another person) and Withdraw, and a draft form
 * (refrigerant.administer; reason 3 to 500, start date). The leak-rate method shows "locked: calculations exist" when the server refuses
 * with 409 setting_locked.
 */
@Component({
  selector: 'ww-ref-settings',
  imports: [StateBanner, RefrigerantNav],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`.st-form{margin-top:var(--ww-s3)}.st-drafts{list-style:none;padding:0;margin:0}.st-draft{margin-bottom:var(--ww-s3)}`],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li>{{ c.crumb }}</li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div></div>
    <ww-ref-nav />
    <form role="search" class="ww-filters" [attr.aria-label]="c.site" (submit)="$event.preventDefault()" novalidate>
      <div class="ww-field"><label for="rs-site">{{ c.site }}</label>
        <select class="ww-select" id="rs-site" name="siteId" (change)="siteId.set($any($event.target).value)">
          @for (x of sites(); track x.id) { <option [value]="x.id" [selected]="siteId() === x.id">{{ x.name }}</option> }
        </select></div>
    </form>
    @if (!canEdit) { <p class="ww-hint">{{ s.viewOnly }}</p> }
    <ww-state [error]="error()" [what]="s.what" (retry)="load()" />
    @if (rows(); as list) {
      @for (r of list; track r.key) {
        <section class="ww-card" [attr.aria-labelledby]="'rs-h-' + slug(r.key)" [attr.data-setting]="r.key">
          <h2 [id]="'rs-h-' + slug(r.key)">{{ label(r) }}</h2>
          @if (locked()[r.key]) { <p class="ww-banner ww-banner--locked" role="status" data-testid="setting-locked">{{ s.locked }}</p> }
          <dl class="ww-kv"><dt>{{ s.value }}</dt><dd data-testid="setting-value">{{ text(r.key, r.value) }}</dd>
            <dt>{{ s.source }}</dt><dd>{{ s.sources[r.source] ?? r.source }}</dd></dl>
          <h3>{{ s.drafts }}</h3>
          @if (r.drafts.length) {
            <ul class="st-drafts">@for (x of r.drafts; track x.id) {
              <li class="st-draft" [attr.data-draft]="x.id"><p>{{ draftLine(r.key, x) }}</p>
                @if (canEdit && (x.status ?? 'draft') === 'draft') {
                  <div class="ww-actions"><button class="ww-btn ww-btn--primary" type="button" [disabled]="busy()" (click)="approve(r.key, x)">{{ s.approve }}</button>
                    <button class="ww-btn" type="button" [disabled]="busy()" (click)="withdrawOpen.set(x.id)">{{ s.withdraw }}</button></div>
                  @if (withdrawOpen() === x.id) {
                    <form class="ww-form st-form" [attr.data-ww-form]="'ref-setting-withdraw-' + x.id" [attr.aria-label]="s.withdraw" novalidate (submit)="$event.preventDefault(); withdraw(r.key, x)">
                      <div class="ww-field"><label [attr.for]="'rs-w-' + x.id">{{ s.withdrawReason }} {{ c.req }}</label>
                        <input class="ww-input" type="text" maxlength="500" [id]="'rs-w-' + x.id" [attr.name]="'rs-w-' + x.id" [value]="withdrawReason()" (input)="withdrawReason.set($any($event.target).value)" />
                        @if (withdrawErr()) { <span class="ww-error">{{ withdrawErr() }}</span> }</div>
                      <div class="ww-actions"><button class="ww-btn" type="button" (click)="withdrawOpen.set(null)">{{ c.cancel }}</button>
                        <button class="ww-btn ww-btn--danger" type="submit" [disabled]="busy()">{{ s.withdraw }}</button></div>
                    </form>
                  }
                }
                @if (rowError()[x.id]) { <div class="ww-banner ww-banner--error" role="alert" data-testid="setting-refused"><div><p>{{ rowError()[x.id] }}</p></div></div> }
              </li>
            }</ul>
          } @else { <p>{{ s.noDrafts }}</p> }
          @if (canEdit) {
            <form class="ww-form st-form" [attr.data-ww-form]="'ref-setting-' + r.key" [attr.aria-label]="s.draft" novalidate (submit)="$event.preventDefault(); draft(r)">
              <h3>{{ s.draft }}</h3>
              <div class="ww-field"><label [attr.for]="'rs-v-' + slug(r.key)">{{ s.newValue }} {{ c.req }}</label>
                @if (isMethod(r)) {
                  <select class="ww-select" [id]="'rs-v-' + slug(r.key)" [attr.name]="'rs-v-' + slug(r.key)" (change)="setForm(r.key, { value: $any($event.target).value })">
                    <option value="" [selected]="!form(r.key).value"></option>
                    @for (m of methods; track m) { <option [value]="m" [selected]="form(r.key).value === m">{{ s.methods[m] }}</option> }
                  </select>
                } @else {
                  <input class="ww-input" type="text" [attr.inputmode]="r.type === 'int' ? 'numeric' : null" maxlength="200" [id]="'rs-v-' + slug(r.key)" [attr.name]="'rs-v-' + slug(r.key)"
                    [value]="form(r.key).value" (input)="setForm(r.key, { value: $any($event.target).value })" />
                }
                @if (form(r.key).errs['value']) { <span class="ww-error">{{ form(r.key).errs['value'] }}</span> }</div>
              <div class="ww-field"><label [attr.for]="'rs-r-' + slug(r.key)">{{ s.reason }} {{ c.req }}</label>
                <textarea class="ww-textarea" rows="2" maxlength="500" [id]="'rs-r-' + slug(r.key)" [attr.name]="'rs-r-' + slug(r.key)" [value]="form(r.key).reason"
                  (input)="setForm(r.key, { reason: $any($event.target).value })"></textarea>
                @if (form(r.key).errs['reason']) { <span class="ww-error">{{ form(r.key).errs['reason'] }}</span> }</div>
              <div class="ww-field"><label [attr.for]="'rs-f-' + slug(r.key)">{{ s.effectiveFrom }} {{ c.req }}</label>
                <input class="ww-input" type="date" [id]="'rs-f-' + slug(r.key)" [attr.name]="'rs-f-' + slug(r.key)" [value]="form(r.key).from" (change)="setForm(r.key, { from: $any($event.target).value })" />
                @if (form(r.key).errs['from']) { <span class="ww-error">{{ form(r.key).errs['from'] }}</span> }</div>
              @if (form(r.key).errs['server']) { <div class="ww-banner ww-banner--error" role="alert" data-testid="setting-refused"><div><p>{{ form(r.key).errs['server'] }}</p></div></div> }
              <div class="ww-actions"><button class="ww-btn ww-btn--primary" type="submit" [disabled]="busy()">{{ s.saveDraft }}</button></div>
            </form>
          }
        </section>
      }
    } @else if (!error()) { <div class="ww-loading" role="status">{{ c.loading }}</div> }
  `,
})
export class RefrigerantSettingsPage {
  readonly s = s;
  readonly c = ref.common;
  readonly methods = METHODS;
  private readonly api = inject(Api);
  private readonly session = inject(Session);
  private readonly dirty = inject(DirtyTracker);
  private readonly saved = inject(Saved);
  readonly canEdit = this.session.can('refrigerant.administer');
  readonly sites = computed(() => this.session.me()?.sites ?? []);
  readonly siteId = signal(this.session.siteId() || this.session.me()?.sites?.[0]?.id || '');
  readonly rows = signal<SettingItem[] | null>(null);
  readonly error = signal<ApiError | null>(null);
  readonly forms = signal<Record<string, DraftForm>>({});
  readonly rowError = signal<Record<string, string>>({});
  /** Keys the server refused with 409 setting_locked at this site (shown as "locked: calculations exist"). */
  readonly locked = signal<Record<string, boolean>>({});
  readonly withdrawOpen = signal<string | null>(null);
  readonly withdrawReason = signal('');
  readonly withdrawErr = signal<string | null>(null);
  readonly busy = signal(false);
  readonly today = computed(() => todayIn(this.session.me()?.sites?.find((x) => x.id === this.siteId())?.timeZone ?? 'UTC'));
  slug = (key: string) => key.replace(/\./g, '-');
  label = (r: SettingItem) => s.labels[r.key] ?? r.label ?? r.key;
  text = settingValueText;
  isMethod = (r: SettingItem) => r.key === METHOD_KEY;
  draftLine = (key: string, x: SettingDraft) => fmt(s.draftLine, { value: settingValueText(key, x.value), from: x.effectiveFrom ?? ref.common.dash, who: x.draftedByName || ref.common.dash, reason: x.reason ?? '' });
  form = (key: string): DraftForm => this.forms()[key] ?? { value: '', reason: '', from: this.today(), errs: {} };

  constructor() {
    effect(() => {
      this.siteId();
      untracked(() => {
        this.locked.set({});
        void this.load();
      });
    });
  }

  async load(): Promise<void> {
    this.error.set(null);
    try {
      const list = itemsOf<SettingItem>(await this.api.get<unknown>('/refrigerant/settings', { siteId: this.siteId() || null })).map((r) => ({ ...r, drafts: r.drafts ?? [] }));
      const rank = (k: string) => { const i = SETTING_ORDER.indexOf(k); return i < 0 ? SETTING_ORDER.length : i; };
      this.rows.set([...list].sort((a, b) => rank(a.key) - rank(b.key)));
    } catch (x) {
      this.rows.set(null);
      this.error.set(x as ApiError);
    }
  }

  setForm(key: string, patch: Partial<DraftForm>): void {
    this.forms.update((m) => ({ ...m, [key]: { ...this.form(key), ...patch } }));
  }

  private markLocked(key: string, code: string | null): void {
    if (code === 'setting_locked') this.locked.update((m) => ({ ...m, [key]: true }));
  }

  async draft(r: SettingItem): Promise<void> {
    if (this.busy()) return;
    const f = this.form(r.key);
    const errs: Record<string, string> = {};
    const parsed = parseSettingValue(r, f.value);
    if ('error' in parsed) errs['value'] = parsed.error;
    const reason = f.reason.trim();
    if (reason.length < 3 || reason.length > 500) errs['reason'] = s.reasonRequired;
    if (!f.from) errs['from'] = s.effectiveRequired;
    this.setForm(r.key, { errs });
    if (Object.keys(errs).length) return;
    this.busy.set(true);
    try {
      await this.api.put(`/refrigerant/settings/${encodeURIComponent(r.key)}`, { siteId: this.siteId() || null, value: 'value' in parsed ? parsed.value : null, reason, effectiveFrom: f.from },
        { 'X-Client-Operation-Id': uuidv7() });
      this.dirty.clear('ref-setting-' + r.key);
      this.forms.update((m) => { const rest = { ...m }; delete rest[r.key]; return rest; });
      this.saved.saved(s.drafted);
      await this.load();
    } catch (x) {
      const ref2 = settingRefusal(x);
      this.markLocked(r.key, ref2.code);
      const fe = x instanceof ApiError ? x.fieldErrors() : {};
      const valueErr = Object.entries(fe).find(([k]) => k.toLowerCase().includes('value'))?.[1];
      const fromErr = Object.entries(fe).find(([k]) => k.toLowerCase().includes('effective'))?.[1];
      this.setForm(r.key, { errs: { ...(valueErr ? { value: valueErr } : {}), ...(fromErr ? { from: fromErr } : {}), ...(!valueErr && !fromErr ? { server: ref2.text } : {}) } });
    } finally {
      this.busy.set(false);
    }
  }

  async approve(key: string, x: SettingDraft): Promise<void> {
    await this.decide(key, x, `/refrigerant/settings/${encodeURIComponent(x.id)}/approve`, {}, s.approved);
  }

  async withdraw(key: string, x: SettingDraft): Promise<void> {
    const reason = this.withdrawReason().trim();
    if (reason.length < 3 || reason.length > 500) {
      this.withdrawErr.set(s.reasonRequired);
      return;
    }
    this.withdrawErr.set(null);
    if (await this.decide(key, x, `/refrigerant/settings/${encodeURIComponent(x.id)}/withdraw`, { reason }, s.withdrawn)) {
      this.dirty.clear('ref-setting-withdraw-' + x.id);
      this.withdrawOpen.set(null);
      this.withdrawReason.set('');
    }
  }

  private async decide(key: string, x: SettingDraft, path: string, body: Record<string, unknown>, done: string): Promise<boolean> {
    if (this.busy()) return false;
    this.busy.set(true);
    this.rowError.update((m) => ({ ...m, [x.id]: '' }));
    try {
      await this.api.post(path, body, { 'X-Client-Operation-Id': uuidv7() });
      this.saved.saved(done);
      await this.load();
      return true;
    } catch (e) {
      const r = settingRefusal(e);
      this.markLocked(key, r.code);
      this.rowError.update((m) => ({ ...m, [x.id]: r.text }));
      if (r.code === 'setting_not_draft') void this.load();
      return false;
    } finally {
      this.busy.set(false);
    }
  }
}
