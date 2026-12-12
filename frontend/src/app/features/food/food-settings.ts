import { ChangeDetectionStrategy, Component, computed, effect, inject, signal, untracked } from '@angular/core';
import { RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { food } from '../../core/strings/food';
import { Saved } from '../../shell/feedback';
import { DirtyTracker } from '../../shell/dirty';
import { StateBanner } from '../../shell/ui';
import { todayIn, uuidv7 } from '../assets/models';
import { FoodSettingDraft, FoodSettingItem, foodSettingText, foodSettingsOf } from './food-models';
import { FoodNav } from './food-pages';

const s = food.settings;

/** The refusal of a settings write: the second-person rule, a closed draft, the lock, else the server's sentence. */
export function foodSettingRefusal(x: unknown): { code: string | null; text: string } {
  const e = x as ApiError;
  const code = (e?.body as { code?: string } | null)?.code ?? null;
  const text = code === 'approver_must_differ' ? s.approverMustDiffer : code === 'setting_not_draft' ? s.notDraft : code === 'setting_locked' ? s.locked
    : e instanceof ApiError && e.status === 0 ? s.notSaved : e?.problem?.detail ?? s.failed;
  return { code, text };
}

interface DraftForm { value: string; reason: string; from: string; errs: Record<string, string> }

/**
 * Run 15 R6 (FDA-15, FDA-26; spec Pack D R6 3.1, 4.2, 4.3; the Fleet and Refrigerant settings pattern): /food/settings (food.view). The protected
 * Food settings (release verification, calibration environment; default off) at the chosen site or for the organization: the value in force and
 * where it comes from, the open drafts with Approve (a different administrator; 409 approver_must_differ shown at the draft) and Withdraw (with a
 * reason), and a draft form (configuration.edit: on or off, a reason of 3 to 500 characters, the effective date). Every write carries
 * X-Client-Operation-Id; the list is read again after each change.
 */
@Component({
  selector: 'ww-food-settings',
  imports: [RouterLink, StateBanner, FoodNav],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`:host{display:block;min-width:0}.st-drafts{list-style:none;margin:0;padding:0;display:grid;gap:var(--ww-s2)}.st-draft{overflow-wrap:anywhere}
    .st-form{margin-top:var(--ww-s3)}.st-form textarea,.st-form input[type=text]{width:100%;box-sizing:border-box}`],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/food">{{ c.crumb }}</a></li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div></div>
    <ww-food-nav />
    <form role="search" class="ww-form" [attr.aria-label]="s.site" (submit)="$event.preventDefault()" novalidate>
      <div class="ww-field"><label for="fs-site">{{ s.site }}</label>
        <select class="ww-select" id="fs-site" name="siteId" (change)="siteId.set($any($event.target).value)">
          <option value="" [selected]="!siteId()">{{ s.organization }}</option>
          @for (x of sites(); track x.id) { <option [value]="x.id" [selected]="siteId() === x.id">{{ x.name }}</option> }
        </select></div>
    </form>
    @if (!canEdit) { <p><span class="ww-chip ww-chip--info">{{ s.readOnly }}</span></p> }
    <p class="ww-hint">{{ s.holdHelp }}</p>
    <ww-state [error]="error()" [what]="s.what" (retry)="load()" />
    @if (rows(); as list) {
      @for (r of list; track r.key) {
        <section class="ww-card" [attr.data-setting]="r.key" [attr.aria-labelledby]="'fs-h-' + slug(r.key)">
          <h2 [id]="'fs-h-' + slug(r.key)">{{ label(r) }}</h2>
          @if (help(r.key); as hp) { <p class="ww-hint">{{ hp }}</p> }
          <dl class="ww-kv"><dt>{{ s.value }}</dt><dd data-testid="setting-value">{{ text(r.value) }}</dd>
            <dt>{{ s.source }}</dt><dd data-testid="setting-source">{{ s.sources[r.source] ?? r.source }}</dd></dl>
          <h3>{{ s.drafts }}</h3>
          @if (r.drafts.length) {
            <ul class="st-drafts">@for (x of r.drafts; track x.id) {
              <li class="st-draft" [attr.data-draft]="x.id"><p>{{ draftLine(x) }}</p>
                @if (canEdit && (x.status ?? 'draft') === 'draft') {
                  <div class="ww-actions"><button class="ww-btn ww-btn--primary" type="button" [disabled]="busy()" (click)="approve(x)">{{ s.approve }}</button>
                    <button class="ww-btn" type="button" [disabled]="busy()" (click)="openWithdraw(x.id)">{{ s.withdraw }}</button></div>
                  @if (withdrawOpen() === x.id) {
                    <form class="ww-form st-form" [attr.data-ww-form]="'food-setting-withdraw-' + x.id" [attr.aria-label]="s.withdraw" novalidate (submit)="$event.preventDefault(); withdraw(x)">
                      <div class="ww-field" [class.is-invalid]="!!withdrawErr()"><label [attr.for]="'fs-w-' + x.id">{{ s.withdrawReason }} <span class="ww-req">{{ c.req }}</span></label>
                        <input class="ww-input" type="text" maxlength="500" [id]="'fs-w-' + x.id" [attr.name]="'fs-w-' + x.id" [value]="withdrawReason()" (input)="withdrawReason.set($any($event.target).value)"
                          [attr.aria-invalid]="withdrawErr() ? 'true' : null" [attr.aria-describedby]="withdrawErr() ? 'fs-w-e-' + x.id : null" />
                        @if (withdrawErr()) { <span class="ww-error" [id]="'fs-w-e-' + x.id">{{ withdrawErr() }}</span> }</div>
                      <div class="ww-actions"><button class="ww-btn" type="button" (click)="withdrawOpen.set(null)">{{ s.cancel }}</button>
                        <button class="ww-btn ww-btn--danger" type="submit" [disabled]="busy()">{{ s.withdraw }}</button></div>
                    </form>
                  }
                }
                @if (rowError()[x.id]) { <div class="ww-banner ww-banner--error" role="alert"><div><p data-testid="setting-refused">{{ rowError()[x.id] }}</p></div></div> }
              </li>
            }</ul>
          } @else { <p>{{ s.noDrafts }}</p> }
          @if (canEdit) {
            @let fm = form(r.key);
            <form class="ww-form st-form" [attr.data-ww-form]="'food-setting-' + r.key" [attr.aria-label]="s.draft" novalidate (submit)="$event.preventDefault(); draft(r)">
              <h3>{{ s.draft }}</h3>
              <div class="ww-field" [class.is-invalid]="!!fm.errs['value']"><label [attr.for]="'fs-v-' + slug(r.key)">{{ s.newValue }} <span class="ww-req">{{ c.req }}</span></label>
                <select class="ww-select" [id]="'fs-v-' + slug(r.key)" [attr.name]="'fs-v-' + slug(r.key)" (change)="setForm(r.key, { value: $any($event.target).value })"
                  [attr.aria-invalid]="fm.errs['value'] ? 'true' : null" [attr.aria-describedby]="fm.errs['value'] ? 'fs-v-e-' + slug(r.key) : null">
                  <option value="" [selected]="!fm.value"></option>
                  <option value="true" [selected]="fm.value === 'true'">{{ s.on }}</option><option value="false" [selected]="fm.value === 'false'">{{ s.off }}</option>
                </select>
                @if (fm.errs['value']) { <span class="ww-error" [id]="'fs-v-e-' + slug(r.key)">{{ fm.errs['value'] }}</span> }</div>
              <div class="ww-field" [class.is-invalid]="!!fm.errs['reason']"><label [attr.for]="'fs-r-' + slug(r.key)">{{ s.reason }} <span class="ww-req">{{ c.req }}</span></label>
                <textarea class="ww-textarea" rows="2" maxlength="500" [id]="'fs-r-' + slug(r.key)" [attr.name]="'fs-r-' + slug(r.key)" [value]="fm.reason"
                  (input)="setForm(r.key, { reason: $any($event.target).value })" [attr.aria-invalid]="fm.errs['reason'] ? 'true' : null"
                  [attr.aria-describedby]="'fs-r-h-' + slug(r.key) + (fm.errs['reason'] ? ' fs-r-e-' + slug(r.key) : '')"></textarea>
                <span class="ww-hint" [id]="'fs-r-h-' + slug(r.key)">{{ s.reasonHint }}</span>
                @if (fm.errs['reason']) { <span class="ww-error" [id]="'fs-r-e-' + slug(r.key)">{{ fm.errs['reason'] }}</span> }</div>
              <div class="ww-field" [class.is-invalid]="!!fm.errs['from']"><label [attr.for]="'fs-f-' + slug(r.key)">{{ s.effectiveFrom }} <span class="ww-req">{{ c.req }}</span></label>
                <input class="ww-input" type="date" [id]="'fs-f-' + slug(r.key)" [attr.name]="'fs-f-' + slug(r.key)" [value]="fm.from" (change)="setForm(r.key, { from: $any($event.target).value })"
                  [attr.aria-invalid]="fm.errs['from'] ? 'true' : null" [attr.aria-describedby]="'fs-f-h-' + slug(r.key) + (fm.errs['from'] ? ' fs-f-e-' + slug(r.key) : '')" />
                <span class="ww-hint" [id]="'fs-f-h-' + slug(r.key)">{{ s.effectiveHint }}</span>
                @if (fm.errs['from']) { <span class="ww-error" [id]="'fs-f-e-' + slug(r.key)">{{ fm.errs['from'] }}</span> }</div>
              @if (fm.errs['server']) { <div class="ww-banner ww-banner--error" role="alert"><div><p data-testid="setting-refused">{{ fm.errs['server'] }}</p></div></div> }
              <div class="ww-actions"><button class="ww-btn ww-btn--primary" type="submit" [disabled]="busy()">{{ s.saveDraft }}</button></div>
            </form>
          }
        </section>
      }
    } @else if (!error()) { <div class="ww-loading" role="status">{{ c.loading }}</div> }
  `,
})
export class FoodSettingsPage {
  readonly s = s;
  readonly c = food.common;
  private readonly api = inject(Api);
  private readonly session = inject(Session);
  private readonly dirty = inject(DirtyTracker);
  private readonly saved = inject(Saved);
  readonly canEdit = this.session.can('configuration.edit');
  readonly sites = computed(() => this.session.me()?.sites ?? []);
  readonly siteId = signal(this.session.siteId() || this.session.me()?.sites?.[0]?.id || '');
  readonly rows = signal<FoodSettingItem[] | null>(null);
  readonly error = signal<ApiError | null>(null);
  readonly forms = signal<Record<string, DraftForm>>({});
  readonly rowError = signal<Record<string, string>>({});
  readonly withdrawOpen = signal<string | null>(null);
  readonly withdrawReason = signal('');
  readonly withdrawErr = signal<string | null>(null);
  readonly busy = signal(false);
  readonly today = computed(() => {
    const zone = this.session.me()?.sites?.find((x) => x.id === this.siteId())?.timeZone ?? this.session.me()?.organization?.defaultTimeZone ?? 'UTC';
    return todayIn(zone);
  });
  slug = (key: string) => key.replace(/\./g, '-');
  label = (r: FoodSettingItem) => s.labels[r.key] ?? r.label ?? r.key;
  help = (key: string) => s.help[key] ?? null;
  text = foodSettingText;
  draftLine = (x: FoodSettingDraft) => fmt(s.draftLine, { value: foodSettingText(x.value), from: x.effectiveFrom ?? food.common.dash, who: x.draftedByName || food.common.dash, reason: x.reason ?? '' });
  form = (key: string): DraftForm => this.forms()[key] ?? { value: '', reason: '', from: this.today(), errs: {} };

  constructor() {
    effect(() => {
      this.siteId();
      untracked(() => void this.load());
    });
  }

  async load(): Promise<void> {
    this.error.set(null);
    try {
      this.rows.set(foodSettingsOf(await this.api.get<unknown>('/food/settings', { siteId: this.siteId() || null })));
    } catch (x) {
      this.rows.set(null);
      this.error.set(x as ApiError);
    }
  }

  setForm(key: string, patch: Partial<DraftForm>): void {
    this.forms.update((m) => ({ ...m, [key]: { ...this.form(key), ...patch } }));
  }

  openWithdraw(id: string): void {
    this.withdrawReason.set('');
    this.withdrawErr.set(null);
    this.withdrawOpen.set(id);
    setTimeout(() => document.getElementById('fs-w-' + id)?.focus());
  }

  async draft(r: FoodSettingItem): Promise<void> {
    if (this.busy()) return;
    const f = this.form(r.key);
    const errs: Record<string, string> = {};
    if (f.value !== 'true' && f.value !== 'false') errs['value'] = s.valueRequired;
    const reason = f.reason.trim();
    if (reason.length < 3 || reason.length > 500) errs['reason'] = s.reasonRequired;
    if (!f.from) errs['from'] = s.effectiveRequired;
    this.setForm(r.key, { errs });
    if (Object.keys(errs).length) {
      setTimeout(() => (document.querySelector(`form[data-ww-form="food-setting-${r.key}"] [aria-invalid="true"]`) as HTMLElement | null)?.focus());
      return;
    }
    this.busy.set(true);
    try {
      await this.api.put(`/food/settings/${encodeURIComponent(r.key)}`, { siteId: this.siteId() || null, value: f.value === 'true', reason, effectiveFrom: f.from },
        { 'X-Client-Operation-Id': uuidv7() });
      this.dirty.clear('food-setting-' + r.key);
      this.forms.update((m) => { const rest = { ...m }; delete rest[r.key]; return rest; });
      this.saved.saved(s.drafted);
      await this.load();
    } catch (x) {
      const ref = foodSettingRefusal(x);
      const fe = x instanceof ApiError ? x.fieldErrors() : {};
      const valueErr = Object.entries(fe).find(([k]) => k.toLowerCase().includes('value'))?.[1];
      const fromErr = Object.entries(fe).find(([k]) => k.toLowerCase().includes('effective'))?.[1];
      const reasonErr = Object.entries(fe).find(([k]) => k.toLowerCase().includes('reason'))?.[1];
      const known = { ...(valueErr ? { value: valueErr } : {}), ...(fromErr ? { from: fromErr } : {}), ...(reasonErr ? { reason: reasonErr } : {}) };
      this.setForm(r.key, { errs: Object.keys(known).length ? known : { server: ref.text } });
    } finally {
      this.busy.set(false);
    }
  }

  async approve(x: FoodSettingDraft): Promise<void> {
    await this.decide(x, `/food/settings/${encodeURIComponent(x.id)}/approve`, {}, s.approved);
  }

  async withdraw(x: FoodSettingDraft): Promise<void> {
    const reason = this.withdrawReason().trim();
    if (reason.length < 3 || reason.length > 500) {
      this.withdrawErr.set(s.reasonRequired);
      setTimeout(() => document.getElementById('fs-w-' + x.id)?.focus());
      return;
    }
    this.withdrawErr.set(null);
    if (await this.decide(x, `/food/settings/${encodeURIComponent(x.id)}/withdraw`, { reason }, s.withdrawn)) {
      this.dirty.clear('food-setting-withdraw-' + x.id);
      this.withdrawOpen.set(null);
      this.withdrawReason.set('');
    }
  }

  private async decide(x: FoodSettingDraft, path: string, body: Record<string, unknown>, done: string): Promise<boolean> {
    if (this.busy()) return false;
    this.busy.set(true);
    this.rowError.update((m) => ({ ...m, [x.id]: '' }));
    try {
      await this.api.post(path, body, { 'X-Client-Operation-Id': uuidv7() });
      this.saved.saved(done);
      await this.load();
      return true;
    } catch (e) {
      const r = foodSettingRefusal(e);
      this.rowError.update((m) => ({ ...m, [x.id]: r.text }));
      if (r.code === 'setting_not_draft') void this.load();
      return false;
    } finally {
      this.busy.set(false);
    }
  }
}
