import { ChangeDetectionStrategy, Component, OnDestroy, OnInit, computed, inject, input, output, signal } from '@angular/core';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { prm } from '../../core/strings/prm';
import { DirtyTracker } from '../../shell/dirty';
import { keepsOperation, messageOf, operationId, refusal } from '../pack-records/pack-models';
import { WoDialog } from '../work-orders/dialog';
import { PermitFields } from './permit-fields';
import { PermitCancelPreview, PermitChild, REASON_MAX, namedFields, wireValue } from './permit-models';

type Decision = 'cancel' | 'keep' | '';

/**
 * Run 12 R2d (SAF-48, SAF-50, SAF-51; spec 3.3; S17 c d f g; F525 one permit core): the one Cancel permit dialog of the permit detail and of
 * the work order safety panel. It reads GET /permits/{id}/cancel-preview and asks for the reason, the entries at cancel (the post-sign
 * fields: problems noted, the anchor, tests), a decision per open linked child (cancel it too or keep it), the override reason when the
 * person cancels as a permit administrator (permits.administer without the role the template names), and the password and code when the
 * version cancels with a signature. The minimum-wait state is shown before sending (the server's refusal text names the earliest site time).
 * From a work order the cancel goes through PUT /work-orders/{wo}/permits/{id} (the server delegates to the same PermitService core); a
 * permit without an order through POST /permits/{id}/cancel with a client operation id. Refusals keep every entry; each named field shows
 * its own message.
 */
@Component({
  selector: 'ww-permit-cancel',
  imports: [WoDialog, PermitFields],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <ww-wo-dialog [heading]="heading()" [intro]="x.intro" (dismissed)="close()">
      <form class="ww-form" [attr.data-ww-form]="formKey()" (submit)="$event.preventDefault(); submit()" novalidate autocomplete="off">
        @if (failure(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h3>{{ x.failed }}</h3><p>{{ f }}</p></div></div> }
        @if (preview(); as pv) {
          @if (waitText(); as w) { <div class="ww-banner ww-banner--warning" role="status" data-testid="prm-wait"><span class="ww-banner-ico" aria-hidden="true">!</span><p>{{ w }}</p></div> }
          <div class="ww-field" [class.is-invalid]="!!err()['reason']"><label for="pc-reason">{{ x.reason }} <span class="ww-req">{{ c.req }}</span></label>
            <textarea class="ww-input ww-textarea" id="pc-reason" name="reason" rows="3" [attr.maxlength]="reasonMax" [value]="reason()" (input)="reason.set($any($event.target).value)"
              [attr.aria-invalid]="err()['reason'] ? 'true' : 'false'" [attr.aria-describedby]="err()['reason'] ? 'pc-reason-e' : null"></textarea>
            @if (err()['reason']) { <span class="ww-error" id="pc-reason-e">{{ err()['reason'] }}</span> }</div>
          @if (pv.atCancelFields.length) {
            <fieldset class="ww-fieldset"><legend>{{ x.atCancel }}</legend>
              <ww-permit-fields prefix="pc-f-" [fields]="pv.atCancelFields" [values]="values()" [errors]="fieldErr()" [people]="people()" (changed)="setValue($event)" />
            </fieldset>
          }
          @if (pv.children.length) {
            <fieldset class="ww-fieldset" data-testid="prm-children"><legend>{{ x.children }}</legend>
              <p class="ww-hint">{{ x.childrenIntro }}</p>
              @for (ch of pv.children; track ch.permitId) {
                <div class="ww-field" [class.is-invalid]="!!err()['child.' + ch.permitId]" role="radiogroup" [attr.aria-label]="childLabel(ch)">
                  <span class="ww-label">{{ childName(ch) }}</span>
                  <div class="ww-check"><input type="radio" [id]="'pc-c-' + ch.permitId" [name]="'pc-c-' + ch.permitId" value="cancel" [checked]="decision(ch) === 'cancel'" (change)="decide(ch, 'cancel')" />
                    <label [for]="'pc-c-' + ch.permitId">{{ x.childCancel }}</label></div>
                  <div class="ww-check"><input type="radio" [id]="'pc-k-' + ch.permitId" [name]="'pc-c-' + ch.permitId" value="keep" [checked]="decision(ch) === 'keep'" (change)="decide(ch, 'keep')" />
                    <label [for]="'pc-k-' + ch.permitId">{{ x.childKeep }}</label></div>
                  @if (err()['child.' + ch.permitId]) { <span class="ww-error">{{ err()['child.' + ch.permitId] }}</span> }
                </div>
              }
            </fieldset>
          }
          @if (overrideShown()) {
            <p class="ww-hint">{{ x.overrideIntro }}</p>
            <div class="ww-field" [class.is-invalid]="!!err()['override']"><label for="pc-override">{{ x.override }} <span class="ww-req">{{ c.req }}</span></label>
              <textarea class="ww-input ww-textarea" id="pc-override" name="overrideReason" rows="2" [attr.maxlength]="reasonMax" [value]="override()" (input)="override.set($any($event.target).value)"
                [attr.aria-invalid]="err()['override'] ? 'true' : 'false'" [attr.aria-describedby]="err()['override'] ? 'pc-override-e' : null"></textarea>
              @if (err()['override']) { <span class="ww-error" id="pc-override-e">{{ err()['override'] }}</span> }</div>
          } @else if (pv.overrideNeeded) { <p class="ww-hint" data-testid="prm-not-allowed">{{ x.notAllowed }}</p> }
          @if (signs()) {
            <p class="ww-hint">{{ x.signNote }}</p>
            <div class="ww-field" [class.is-invalid]="!!err()['password']"><label for="pc-pw">{{ x.password }} <span class="ww-req">{{ c.req }}</span></label>
              <input class="ww-input" id="pc-pw" name="pc-pw" type="password" autocomplete="current-password" [value]="password()" (input)="password.set($any($event.target).value)"
                [attr.aria-invalid]="err()['password'] ? 'true' : 'false'" [attr.aria-describedby]="err()['password'] ? 'pc-pw-e' : null" />
              @if (err()['password']) { <span class="ww-error" id="pc-pw-e">{{ err()['password'] }}</span> }</div>
            <div class="ww-field" [class.is-invalid]="!!err()['code']"><label for="pc-code">{{ x.code }} <span class="ww-req">{{ c.req }}</span></label>
              <input class="ww-input" id="pc-code" name="pc-code" inputmode="numeric" autocomplete="one-time-code" maxlength="6" [value]="code()" (input)="code.set($any($event.target).value)"
                [attr.aria-invalid]="err()['code'] ? 'true' : 'false'" [attr.aria-describedby]="err()['code'] ? 'pc-code-e' : null" />
              @if (err()['code']) { <span class="ww-error" id="pc-code-e">{{ err()['code'] }}</span> }</div>
          }
        } @else if (!failure()) { <div class="ww-loading" role="status">{{ x.loading }}</div> }
        <div class="ww-dialog-actions"><button type="button" class="ww-btn" (click)="close()">{{ x.keep }}</button>
          <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy() || !preview()">{{ x.submit }}</button></div>
      </form>
    </ww-wo-dialog>
  `,
})
export class PermitCancelDialog implements OnInit, OnDestroy {
  readonly x = prm.cancel;
  readonly c = prm.common;
  readonly reasonMax = REASON_MAX;
  readonly permitId = input.required<string>();
  readonly number = input<string | null | undefined>('');
  /** A permit on a work order is cancelled through the order's permit route (F525: the same server core). */
  readonly workOrderId = input<string | null | undefined>(null);
  readonly rowVersion = input<number | null | undefined>(null);
  /** The permit's version, read for cancel_requires_signature (the dialog then asks for the password). */
  readonly versionId = input<string | null | undefined>(null);
  readonly zone = input('UTC');
  readonly people = input<{ id: string; name: string }[]>([]);
  readonly formKey = input('prm-cancel');
  readonly cancelled = output<void>();
  readonly closed = output<void>();

  private readonly api = inject(Api);
  private readonly session = inject(Session);
  private readonly dirty = inject(DirtyTracker);
  readonly preview = signal<PermitCancelPreview | null>(null);
  readonly reason = signal('');
  readonly override = signal('');
  readonly password = signal('');
  readonly code = signal('');
  readonly values = signal<Record<string, string>>({});
  readonly decisions = signal<Record<string, Decision>>({});
  readonly err = signal<Record<string, string>>({});
  readonly failure = signal<string | null>(null);
  readonly busy = signal(false);
  readonly signs = signal(false);
  private op = operationId();

  readonly canAdminister = this.session.can('permits.administer');
  readonly overrideShown = computed(() => !!this.preview()?.overrideNeeded && this.canAdminister);
  /** The entry field errors (keys of the at-cancel fields). */
  readonly fieldErr = computed(() => {
    const out: Record<string, string> = {};
    for (const [k, v] of Object.entries(this.err())) if (k.startsWith('f.')) out[k.slice(2)] = v;
    return out;
  });
  heading = () => fmt(this.x.title, { number: this.number() || '' });
  childName = (ch: PermitChild) => `${ch.permitNumber || ch.name} (${prm.statuses[ch.status] ?? ch.status})`;
  childLabel = (ch: PermitChild) => fmt(this.x.childDecision, { number: ch.permitNumber || ch.name });
  decision = (ch: PermitChild): Decision => this.decisions()[ch.permitId] ?? '';
  setValue = (e: { key: string; value: string }) => this.values.set({ ...this.values(), [e.key]: e.value });
  decide = (ch: PermitChild, d: Decision) => this.decisions.set({ ...this.decisions(), [ch.permitId]: d });

  waitText(): string | null {
    const w = this.preview()?.minimumWait;
    if (!w) return null;
    if (w.outcome === 'not_reached') return fmt(this.x.waitNotReached, { time: w.earliestCloseLocal ?? '' });
    if (w.outcome === 'anchor_missing') {
      const label = this.preview()?.atCancelFields.find((f) => f.key === w.anchorField)?.label ?? w.anchorField ?? '';
      return fmt(this.x.waitAnchorMissing, { field: label });
    }
    return null;
  }

  ngOnInit(): void {
    void this.load();
    const v = this.versionId();
    if (v) {
      this.api.get<{ cancelRequiresSignature?: boolean }>(`/checklists/permit-template-versions/${v}`).then((r) => this.signs.set(!!r?.cancelRequiresSignature)).catch(() => undefined);
    }
  }

  ngOnDestroy(): void {
    this.password.set('');
    this.code.set('');
  }

  async load(): Promise<void> {
    this.failure.set(null);
    try {
      this.preview.set(await this.api.get<PermitCancelPreview>(`/permits/${this.permitId()}/cancel-preview`));
    } catch (e) {
      this.failure.set(messageOf(e, this.x.failed));
    }
  }

  close(): void {
    this.password.set('');
    this.code.set('');
    this.dirty.clear(this.formKey());
    this.closed.emit();
  }

  async submit(): Promise<void> {
    const pv = this.preview();
    if (this.busy() || !pv) return;
    const e: Record<string, string> = {};
    const reason = this.reason().trim();
    if (!reason) e['reason'] = this.x.reasonRequired;
    else if (reason.length > REASON_MAX) e['reason'] = this.x.reasonMax;
    for (const ch of pv.children) if (!this.decision(ch)) e['child.' + ch.permitId] = fmt(this.x.childRequired, { number: ch.permitNumber || ch.name });
    const over = this.override().trim();
    if (this.overrideShown() && !over) e['override'] = this.x.overrideRequired;
    else if (over.length > REASON_MAX) e['override'] = this.x.reasonMax;
    if (this.signs() && !this.password()) e['password'] = this.x.passwordRequired;
    // Run 12 R2e (D-R2-3): a cancel signature is the Part 11 ceremony of a slot (password AND code, K667): the code is required like the password
    if (this.signs() && !/^\d{6}$/.test(this.code().trim())) e['code'] = this.x.codeInvalid;
    this.err.set(e);
    if (Object.keys(e).length) return;
    const entries = pv.atCancelFields
      .map((f) => ({ fieldKey: f.key, value: wireValue(f, this.values()[f.key] ?? '', this.zone()) }))
      .filter((x) => x.value !== null);
    const childDecisions = pv.children.map((ch) => ({ childPermitId: ch.permitId, action: this.decision(ch), reason: this.decision(ch) === 'cancel' ? reason : null }));
    const overrideReason = this.overrideShown() ? over : null;
    this.busy.set(true);
    this.failure.set(null);
    try {
      const wo = this.workOrderId();
      if (wo && !this.signs()) {
        await this.api.put(`/work-orders/${wo}/permits/${this.permitId()}`, { status: 'cancelled', reason, rowVersion: this.rowVersion() ?? null, overrideReason, childDecisions, entries });
      } else {
        await this.api.post(`/permits/${this.permitId()}/cancel`, {
          reason, entries, childDecisions, overrideReason, password: this.signs() ? this.password() : null, secondFactorCode: this.signs() ? this.code().trim() : null,
        }, { 'X-Client-Operation-Id': this.op });
      }
      this.op = operationId();
      this.password.set('');
      this.code.set('');
      this.dirty.clear(this.formKey());
      this.cancelled.emit();
    } catch (x) {
      if (!keepsOperation(x)) this.op = operationId();
      this.password.set('');
      this.err.set(this.refusedFields(x));
      this.failure.set(keepsOperation(x) ? this.c.notSaved : messageOf(x, this.x.failed));
      // a child opened since the preview: read the children again (the decisions already made are kept)
      if (refusal(x).code === 'permit_children_open') void this.load();
    } finally {
      this.busy.set(false);
    }
  }

  /** The per-field messages of a refusal: the named at-cancel fields, the override reason, the reason and each refused child. */
  private refusedFields(x: unknown): Record<string, string> {
    const out: Record<string, string> = {};
    for (const f of namedFields(x, ['permit_field_required_at_cancel'])) out['f.' + f.key] = prm.detail.neededToCancel;
    const r = refusal(x);
    if (r.code === 'override_reason_required') out['override'] = r.detail ?? this.x.overrideRequired;
    if (r.code === 'child_decision_invalid') {
      const id = ((x as ApiError).body as { childPermitId?: unknown } | null)?.childPermitId;
      if (typeof id === 'string') out['child.' + id] = r.detail ?? '';
    }
    if (x instanceof ApiError) {
      const fe = x.fieldErrors();
      if (fe['reason']) out['reason'] = fe['reason'];
      if (fe['overrideReason']) out['override'] = fe['overrideReason'];
      if (fe['password'] || fe['credential']) out['password'] = fe['password'] ?? fe['credential'];
    }
    return out;
  }
}
