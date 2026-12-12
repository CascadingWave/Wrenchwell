import { ChangeDetectionStrategy, Component, computed, inject, input, output, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { Api } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { rr2 } from '../../core/strings/regulated-records-r2';
import { DirtyTracker } from '../../shell/dirty';
import { Saved } from '../../shell/feedback';
import { rr3 } from '../../core/strings/regulated-records-r3';
import { rr4 } from '../../core/strings/regulated-records-r4';
import {
  ACK_KEYS, CLASS_KEYS, CLASSIFICATION_CHOICES, RrDraft, RrR2Settings, RrSettingRow, TEXT_MAX, dateIn, normalizeKeyedSettings, normalizePolicySettings, normalizeR2Settings, opId, parseSettingValue, refusalText, settingKindOf, settingValueText, codeOf,
} from './rr-models';
import { definitionsNotice } from './rr-models-r4';

interface DraftForm { value: string; reason: string; from: string; siteId: string; errs: Record<string, string> }

/**
 * Run 15 R2 (F1605, C4, C5; REC-17, REC-25, REC-26, REC-30): the R2 sections of /regulated-records/settings, drawn from the same settings
 * read as the page: the signing settings per key (the fleet settings pattern: value in force and where it comes from, the drafts waiting for
 * approval, a draft with a value, a reason and an effective date; a second administrator approves, a draft is withdrawn with a reason), the
 * step-up mode per record type (changed on the step-up screen), the signers without an identity check and the certification letter. The
 * device check is off by default. Changes need pack_records.administer (or configuration.edit); the server decides.
 * Run 15 R3 (F1649, E2): with section="policy" the same draft and approval controls show the four credential and access review policy
 * values (a bool and three whole numbers of days) and nothing else.
 */
@Component({
  selector: 'ww-rr-signing-settings',
  imports: [RouterLink],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`:host{display:block;min-width:0}.st-drafts{list-style:none;margin:0;padding:0;display:grid;gap:var(--ww-s2)}
    .st-form textarea,.st-form input[type=text]{width:100%;box-sizing:border-box}.st-draft{overflow-wrap:anywhere}`],
  template: `
    <section class="ww-card" [attr.aria-labelledby]="'rr-sg-h-' + section()" [attr.data-testid]="testId()">
      <h2 [id]="'rr-sg-h-' + section()">{{ heading() }}</h2>
      @if (intro(); as i) { <p>{{ i }}</p> }
      @if (section() === 'classification' && definitions(); as dn) {
        <!-- Run 15 R4 (REC-53, spec 4.7): the notice system_definitions: the cited sections only, no definition text -->
        <section aria-labelledby="rr-defs-h" data-testid="rr-definitions">
          <h3 id="rr-defs-h">{{ r4.definitions }}</h3><p>{{ r4.definitionsIntro }}</p>
          @if (dn.citations.length) { <ul>@for (c of dn.citations; track c) { <li>{{ c }}</li> }</ul> }
          @for (st of dn.statements; track $index) { @if (st.text) { <p>{{ st.text }} @if (st.counselToConfirm) { <span class="ww-chip ww-chip--neutral">{{ r4.counsel }}</span> }</p> } }
        </section>
      }
      @if (!canEdit) { <p><span class="ww-chip ww-chip--info">{{ s.readOnly }}</span></p> }
      @for (r of rows(); track r.key) {
        <section [attr.data-setting]="r.key" [attr.aria-labelledby]="'rr-st-h-' + slug(r.key)">
          <h3 [id]="'rr-st-h-' + slug(r.key)">{{ label(r.key) }}</h3>
          <dl class="ww-kv"><dt>{{ s.value }}</dt><dd data-testid="setting-value">{{ valueText(r.key, r.value) }}</dd>
            <dt>{{ s.source }}</dt><dd data-testid="setting-source">{{ source(r.source) }}</dd></dl>
          @if (kind(r.key) === 'device') { <p class="ww-hint">{{ s.deviceHint }}</p> }
          @if (p.hints[r.key] ?? r4.hints[r.key]; as hint) { <p class="ww-hint">{{ hint }}</p> }
          <h4>{{ s.drafts }}</h4>
          @if (r.drafts.length) {
            <ul class="st-drafts">@for (x of r.drafts; track x.id) {
              <li class="st-draft" [attr.data-draft]="x.id"><p>{{ draftLine(r.key, x) }}</p>
                @if (canEdit && (x.status ?? 'draft') === 'draft') {
                  <div class="ww-actions"><button class="ww-btn ww-btn--primary" type="button" [disabled]="busy()" (click)="approve(x)">{{ s.approve }}</button>
                    <button class="ww-btn" type="button" [disabled]="busy()" (click)="openWithdraw(x.id)">{{ s.withdraw }}</button></div>
                  @if (withdrawOpen() === x.id) {
                    <form class="ww-form st-form" [attr.data-ww-form]="'rr-setting-withdraw-' + x.id" [attr.aria-label]="s.withdraw" novalidate (submit)="$event.preventDefault(); withdraw(x)">
                      <div class="ww-field" [class.is-invalid]="!!withdrawErr()"><label [attr.for]="'rr-st-w-' + x.id">{{ s.withdrawReason }} <span class="ww-req">{{ s.req }}</span></label>
                        <input class="ww-input" type="text" maxlength="500" [id]="'rr-st-w-' + x.id" [attr.name]="'rr-st-w-' + x.id" [value]="withdrawReason()"
                          [attr.aria-invalid]="withdrawErr() ? 'true' : null" [attr.aria-describedby]="withdrawErr() ? 'rr-st-w-e-' + x.id : null"
                          (input)="withdrawReason.set($any($event.target).value)" />
                        @if (withdrawErr()) { <span class="ww-error" [id]="'rr-st-w-e-' + x.id">{{ withdrawErr() }}</span> }</div>
                      <div class="ww-actions"><button class="ww-btn" type="button" (click)="withdrawOpen.set(null)">{{ s.cancel }}</button>
                        <button class="ww-btn ww-btn--danger" type="submit" [disabled]="busy()">{{ s.withdraw }}</button></div>
                    </form>
                  }
                }
                @if (rowError()[x.id]) { <div class="ww-banner ww-banner--error" role="alert" data-testid="setting-refused"><div><p>{{ rowError()[x.id] }}</p></div></div> }
              </li>
            }</ul>
          } @else { <p>{{ s.noDrafts }}</p> }
          @if (canEdit) {
            <form class="ww-form st-form" [attr.data-ww-form]="'rr-setting-' + r.key" [attr.aria-label]="s.draft" novalidate (submit)="$event.preventDefault(); draft(r.key)">
              <h4>{{ s.draft }}</h4>
              <div class="ww-field"><label [attr.for]="'rr-st-s-' + slug(r.key)">{{ s.site }}</label>
                <select class="ww-select" [id]="'rr-st-s-' + slug(r.key)" [attr.name]="'rr-st-s-' + slug(r.key)" (change)="setForm(r.key, { siteId: $any($event.target).value })">
                  <option value="" [selected]="!form(r.key).siteId">{{ s.organization }}</option>
                  @for (x of sites(); track x.id) { <option [value]="x.id" [selected]="form(r.key).siteId === x.id">{{ x.name }}</option> }
                </select></div>
              <div class="ww-field" [class.is-invalid]="!!form(r.key).errs['value']"><label [attr.for]="'rr-st-v-' + slug(r.key)">{{ s.newValue }} <span class="ww-req">{{ s.req }}</span></label>
                @switch (kind(r.key)) {
                  @case ('device') {
                    <select class="ww-select" [id]="'rr-st-v-' + slug(r.key)" [attr.name]="'rr-st-v-' + slug(r.key)" [attr.aria-invalid]="form(r.key).errs['value'] ? 'true' : null"
                      (change)="setForm(r.key, { value: $any($event.target).value })">
                      <option value="" [selected]="!form(r.key).value"></option>
                      @for (m of deviceModes; track m) { <option [value]="m" [selected]="form(r.key).value === m">{{ s.deviceModes[m] }}</option> }
                    </select>
                  }
                  @case ('bool') {
                    <select class="ww-select" [id]="'rr-st-v-' + slug(r.key)" [attr.name]="'rr-st-v-' + slug(r.key)" [attr.aria-invalid]="form(r.key).errs['value'] ? 'true' : null"
                      (change)="setForm(r.key, { value: $any($event.target).value })">
                      <option value="" [selected]="!form(r.key).value"></option>
                      <option value="true" [selected]="form(r.key).value === 'true'">{{ p.yes }}</option>
                      <option value="false" [selected]="form(r.key).value === 'false'">{{ p.no }}</option>
                    </select>
                  }
                  @case ('choice') {
                    <select class="ww-select" [id]="'rr-st-v-' + slug(r.key)" [attr.name]="'rr-st-v-' + slug(r.key)" [attr.aria-invalid]="form(r.key).errs['value'] ? 'true' : null"
                      (change)="setForm(r.key, { value: $any($event.target).value })">
                      <option value="" [selected]="!form(r.key).value"></option>
                      @for (c of choices; track c) { <option [value]="c" [selected]="form(r.key).value === c">{{ r4.choices[c] }}</option> }
                    </select>
                  }
                  @case ('longtext') {
                    <textarea class="ww-input" rows="4" [attr.maxlength]="textMax[r.key]" [id]="'rr-st-v-' + slug(r.key)" [attr.name]="'rr-st-v-' + slug(r.key)" [value]="form(r.key).value"
                      [attr.aria-invalid]="form(r.key).errs['value'] ? 'true' : null" (input)="setForm(r.key, { value: $any($event.target).value })"></textarea>
                  }
                  @case ('list') {
                    <input class="ww-input" type="text" maxlength="500" [id]="'rr-st-v-' + slug(r.key)" [attr.name]="'rr-st-v-' + slug(r.key)" [value]="form(r.key).value"
                      [attr.aria-invalid]="form(r.key).errs['value'] ? 'true' : null" (input)="setForm(r.key, { value: $any($event.target).value })" />
                  }
                  @case ('days') {
                    <input class="ww-input" type="number" min="0" step="1" inputmode="numeric" [id]="'rr-st-v-' + slug(r.key)" [attr.name]="'rr-st-v-' + slug(r.key)" [value]="form(r.key).value"
                      [attr.aria-invalid]="form(r.key).errs['value'] ? 'true' : null" (input)="setForm(r.key, { value: $any($event.target).value })" />
                  }
                  @case ('ranges') {
                    <textarea class="ww-input" rows="3" maxlength="2000" [id]="'rr-st-v-' + slug(r.key)" [attr.name]="'rr-st-v-' + slug(r.key)" [value]="form(r.key).value"
                      [attr.aria-invalid]="form(r.key).errs['value'] ? 'true' : null" [attr.aria-describedby]="'rr-st-vh-' + slug(r.key)"
                      (input)="setForm(r.key, { value: $any($event.target).value })"></textarea>
                    <span class="ww-hint" [id]="'rr-st-vh-' + slug(r.key)">{{ s.rangesHint }}</span>
                  }
                  @default {
                    <input class="ww-input" type="text" maxlength="200" [id]="'rr-st-v-' + slug(r.key)" [attr.name]="'rr-st-v-' + slug(r.key)" [value]="form(r.key).value"
                      [attr.aria-invalid]="form(r.key).errs['value'] ? 'true' : null" (input)="setForm(r.key, { value: $any($event.target).value })" />
                  }
                }
                @if (form(r.key).errs['value']) { <span class="ww-error" role="alert">{{ form(r.key).errs['value'] }}</span> }</div>
              <div class="ww-field" [class.is-invalid]="!!form(r.key).errs['reason']"><label [attr.for]="'rr-st-r-' + slug(r.key)">{{ s.reason }} <span class="ww-req">{{ s.req }}</span></label>
                <textarea class="ww-input" rows="2" maxlength="500" [id]="'rr-st-r-' + slug(r.key)" [attr.name]="'rr-st-r-' + slug(r.key)" [value]="form(r.key).reason"
                  [attr.aria-invalid]="form(r.key).errs['reason'] ? 'true' : null" [attr.aria-describedby]="'rr-st-rh-' + slug(r.key)"
                  (input)="setForm(r.key, { reason: $any($event.target).value })"></textarea>
                <span class="ww-hint" [id]="'rr-st-rh-' + slug(r.key)">{{ s.reasonHint }}</span>
                @if (form(r.key).errs['reason']) { <span class="ww-error" role="alert">{{ form(r.key).errs['reason'] }}</span> }</div>
              <div class="ww-field" [class.is-invalid]="!!form(r.key).errs['from']"><label [attr.for]="'rr-st-f-' + slug(r.key)">{{ s.effectiveFrom }} <span class="ww-req">{{ s.req }}</span></label>
                <input class="ww-input" type="date" [id]="'rr-st-f-' + slug(r.key)" [attr.name]="'rr-st-f-' + slug(r.key)" [value]="form(r.key).from"
                  [attr.aria-invalid]="form(r.key).errs['from'] ? 'true' : null" (change)="setForm(r.key, { from: $any($event.target).value })" (input)="setForm(r.key, { from: $any($event.target).value })" />
                <span class="ww-hint">{{ s.effectiveHint }}</span>
                @if (form(r.key).errs['from']) { <span class="ww-error" role="alert">{{ form(r.key).errs['from'] }}</span> }</div>
              @if (form(r.key).errs['server']) { <div class="ww-banner ww-banner--error" role="alert" data-testid="setting-refused"><div><p>{{ form(r.key).errs['server'] }}</p></div></div> }
              <div class="ww-actions"><button class="ww-btn ww-btn--primary" type="submit" [disabled]="busy()">{{ s.saveDraft }}</button></div>
            </form>
          }
        </section>
      }
    </section>
    @if (section() === 'signing') {
    <section class="ww-card" aria-labelledby="rr-su-h" data-testid="rr-stepup">
      <h2 id="rr-su-h">{{ s.stepUp }}</h2>
      <p>{{ s.stepUpIntro }}</p>
      @if (v().modes.length) {
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ s.stepUp }}</caption>
          <thead><tr><th scope="col">{{ s.recordType }}</th><th scope="col">{{ s.mode }}</th><th scope="col">{{ s.since }}</th></tr></thead>
          <tbody>@for (m of v().modes; track m.recordTypeCode) {
            <tr [attr.data-type]="m.recordTypeCode"><td>{{ m.label }}</td><td>{{ s.stepUpModes[m.mode] ?? m.mode }}</td><td>{{ m.effectiveFrom ?? s.dash }}</td></tr>
          }</tbody></table></div>
      } @else { <p class="ww-muted">{{ s.noModes }}</p> }
      @if (canStepUp) { <p><a routerLink="/admin/signing/step-up">{{ s.stepUpLink }}</a></p> }
    </section>
    <section class="ww-card" aria-labelledby="rr-un-h" data-testid="rr-unattested">
      <h2 id="rr-un-h">{{ s.unattested }}</h2>
      @if (v().unattested.length) {
        <p>{{ s.unattestedIntro }}</p>
        <ul>@for (p of v().unattested; track p.id) {
          <li [attr.data-user]="p.id">@if (canUsers) { <a [routerLink]="['/admin/users', p.id]">{{ p.name }}</a> } @else { {{ p.name }} }</li>
        }</ul>
      } @else { <p class="ww-muted">{{ s.noUnattested }}</p> }
    </section>
    <section class="ww-card" aria-labelledby="rr-lt-h" data-testid="rr-letter">
      <h2 id="rr-lt-h">{{ s.letter }}</h2>
      @if (v().letter; as l) {
        <dl class="ww-kv">
          <dt>{{ s.letterDate }}</dt><dd>{{ l.effectiveDate ?? s.dash }}</dd>
          <dt>{{ s.letterNote }}</dt><dd>{{ l.holderNote ?? s.dash }}</dd>
          @if (l.documentId) { <dt>{{ s.letterDocument }}</dt><dd><a [routerLink]="['/documents', l.documentId]">{{ s.letterDocument }}</a></dd> }
        </dl>
      } @else { <p class="ww-muted">{{ s.noLetter }}</p> }
    </section>
    }
  `,
})
export class RrSigningSettings {
  readonly s = rr2.settings;
  readonly p = rr3.policy;
  readonly r4 = rr4.settings;
  readonly choices = CLASSIFICATION_CHOICES;
  readonly textMax = TEXT_MAX;
  readonly body = input<unknown>(null);
  /** Run 15 R3 (F1649): 'signing' (R2's keys and sections) or 'policy' (the four credential policy values only). */
  readonly section = input<'signing' | 'policy' | 'ack' | 'classification'>('signing');
  readonly policy = computed(() => this.section() === 'policy');
  /** Run 15 R4 (spec 3.2): 'ack' (the policy acknowledgment keys and the signing statement) and 'classification' (the two classification keys). */
  readonly testId = computed(() => ({ signing: 'rr-signing', policy: 'rr-policy', ack: 'rr-ack', classification: 'rr-classification' })[this.section()]);
  readonly heading = computed(() => ({ signing: this.s.signing, policy: this.p.title, ack: this.r4.ackTitle, classification: this.r4.classTitle })[this.section()]);
  readonly intro = computed(() => ({ signing: null, policy: this.p.intro, ack: this.r4.ackIntro, classification: this.r4.classIntro })[this.section()]);
  readonly definitions = computed(() => definitionsNotice(this.body()));
  readonly changed = output<void>();
  private readonly api = inject(Api);
  private readonly session = inject(Session);
  private readonly dirty = inject(DirtyTracker);
  private readonly saved = inject(Saved);
  readonly canEdit = this.session.can('pack_records.administer') || this.session.can('configuration.edit');
  readonly canStepUp = this.session.can('pack_records.administer');
  readonly canUsers = this.session.can('users.view');
  readonly deviceModes = Object.keys(rr2.settings.deviceModes);
  readonly v = computed<RrR2Settings>(() => normalizeR2Settings(this.body()));
  readonly rows = computed<RrSettingRow[]>(() => {
    switch (this.section()) {
      case 'policy': return normalizePolicySettings(this.body());
      case 'ack': return normalizeKeyedSettings(this.body(), ACK_KEYS);
      case 'classification': return normalizeKeyedSettings(this.body(), CLASS_KEYS);
      default: return this.v().rows;
    }
  });
  readonly sites = computed(() => this.session.me()?.sites ?? []);
  readonly forms = signal<Record<string, DraftForm>>({});
  readonly rowError = signal<Record<string, string>>({});
  readonly withdrawOpen = signal<string | null>(null);
  readonly withdrawReason = signal('');
  readonly withdrawErr = signal<string | null>(null);
  readonly busy = signal(false);
  slug = (key: string) => key.replace(/\./g, '-');
  label = (key: string) => this.s.labels[key] ?? this.p.labels[key] ?? this.r4.labels[key] ?? key;
  kind = settingKindOf;
  valueText = settingValueText;
  source = (src: string | null) => (src ? (this.s.sources[src] ?? src) : this.s.dash);
  draftLine = (key: string, x: RrDraft) => fmt(this.s.draftLine, { value: settingValueText(key, x.value), from: x.effectiveFrom ?? this.s.dash, who: x.draftedByName ?? this.s.dash, reason: x.reason ?? '' });
  private today = () => dateIn(this.session.me()?.organization?.defaultTimeZone);
  form = (key: string): DraftForm => this.forms()[key] ?? { value: '', reason: '', from: this.today(), siteId: '', errs: {} };

  setForm(key: string, patch: Partial<DraftForm>): void {
    this.forms.update((m) => ({ ...m, [key]: { ...this.form(key), ...patch } }));
  }

  openWithdraw(id: string): void {
    this.withdrawOpen.set(id);
    this.withdrawReason.set('');
    this.withdrawErr.set(null);
    setTimeout(() => document.getElementById('rr-st-w-' + id)?.focus());
  }

  async draft(key: string): Promise<void> {
    if (this.busy()) return;
    const f = this.form(key);
    const errs: Record<string, string> = {};
    const parsed = parseSettingValue(key, f.value);
    if ('error' in parsed) errs['value'] = parsed.error;
    const reason = f.reason.trim();
    if (reason.length < 3 || reason.length > 500) errs['reason'] = this.s.reasonRequired;
    if (!f.from) errs['from'] = this.s.effectiveRequired;
    this.setForm(key, { errs });
    if (Object.keys(errs).length) return;
    this.busy.set(true);
    try {
      await this.api.put(`/regulated-records/settings/${encodeURIComponent(key)}`,
        { siteId: f.siteId || null, value: 'value' in parsed ? parsed.value : null, reason, effectiveFrom: f.from }, { 'X-Client-Operation-Id': opId() });
      this.dirty.clear('rr-setting-' + key);
      this.forms.update((m) => {
        const rest = { ...m };
        delete rest[key];
        return rest;
      });
      this.saved.saved(this.s.drafted);
      this.changed.emit();
    } catch (x) {
      this.setForm(key, { errs: { server: refusalText(x, this.s.failed) } });
    } finally {
      this.busy.set(false);
    }
  }

  async approve(x: RrDraft): Promise<void> {
    await this.decide(x, `/regulated-records/settings/${encodeURIComponent(x.id)}/approve`, {}, this.s.approved);
  }

  async withdraw(x: RrDraft): Promise<void> {
    const reason = this.withdrawReason().trim();
    if (reason.length < 3 || reason.length > 500) {
      this.withdrawErr.set(this.s.reasonRequired);
      return;
    }
    this.withdrawErr.set(null);
    if (await this.decide(x, `/regulated-records/settings/${encodeURIComponent(x.id)}/withdraw`, { reason }, this.s.withdrawn)) {
      this.dirty.clear('rr-setting-withdraw-' + x.id);
      this.withdrawOpen.set(null);
      this.withdrawReason.set('');
    }
  }

  private async decide(x: RrDraft, path: string, body: Record<string, unknown>, done: string): Promise<boolean> {
    if (this.busy()) return false;
    this.busy.set(true);
    this.rowError.update((m) => ({ ...m, [x.id]: '' }));
    try {
      await this.api.post(path, body, { 'X-Client-Operation-Id': opId() });
      this.saved.saved(done);
      this.changed.emit();
      return true;
    } catch (e) {
      this.rowError.update((m) => ({ ...m, [x.id]: refusalText(e, this.s.failed) }));
      if (codeOf(e) === 'setting_not_draft') this.changed.emit();
      return false;
    } finally {
      this.busy.set(false);
    }
  }
}
