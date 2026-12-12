import { ChangeDetectionStrategy, Component, computed, inject, output, signal } from '@angular/core';
import { Api, ApiError } from '../../core/api';
import { Session } from '../../core/session';
import { rr3 } from '../../core/strings/regulated-records-r3';
import { DirtyTracker } from '../../shell/dirty';
import { OpApi } from '../work-orders/op-api';
import { list, obj, opId, pick, refusalText, str } from './rr-models';
import { SIGNATURE_STATUSES, UUID, inspectionSetBody } from './rr-models-r3';

const S = rr3.copy;

/**
 * Run 15 R3 (REC-36, REC-37; E7): the inspection copy request of the packets screen (records.export, shown by the page only to holders). A
 * set of regulated pack records chosen by record type, date range and optionally signer, meaning, signature status and site: POST /exports
 * {kind record_packet, entityType inspection_set, entityId null, formats, from, to, filter} with an operation id (202). The server includes
 * only the records the requester may read and states how many were left out and why (codes only); the page shows those counts.
 * The form is a disclosure: the record types (GET /pack-records/types) are read only when it is opened, so the packets page reads nothing
 * of the pack records on load (Run 12 R6 rule of that page).
 */
@Component({
  selector: 'ww-rr-inspection-copy',
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`:host{display:block;min-width:0}.ic-form{max-width:640px;min-width:0}.ic-form .ww-input,.ic-form .ww-select{width:100%;max-width:100%;box-sizing:border-box}
    fieldset{border:0;padding:0;margin:0 0 var(--ww-s3);min-width:0}.ic-types{display:flex;flex-wrap:wrap;gap:var(--ww-s2) var(--ww-s4)}`],
  template: `
    <section class="ww-card" aria-labelledby="ic-h" data-testid="inspection-copy">
      <h2 id="ic-h">{{ s.title }}</h2>
      <p>{{ s.intro }}</p>
      <details (toggle)="opened($any($event.target).open)">
      <summary>{{ s.request }}</summary>
      <form class="ww-form ic-form" data-ww-form="inspection-copy" [attr.aria-label]="s.title" novalidate (submit)="$event.preventDefault(); request()">
        @if (failure(); as m) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><p>{{ m }}</p></div> }
        @let e = errs();
        <fieldset [attr.aria-describedby]="e['types'] ? 'ic-types-e' : null">
          <legend>{{ s.recordTypes }} <span class="ww-req">{{ req }}</span></legend>
          <div class="ic-types">@for (t of types(); track t.code) {
            <label><input type="checkbox" name="recordTypeCodes" [value]="t.code" [checked]="chosen().includes(t.code)" (change)="toggle(t.code, $any($event.target).checked)"> {{ t.name }}</label>
          }</div>
          @if (e['types']) { <span class="ww-error" id="ic-types-e">{{ e['types'] }}</span> }
        </fieldset>
        <div class="ww-field" [class.is-invalid]="!!e['from']"><label for="ic-from">{{ s.from }} <span class="ww-req">{{ req }}</span></label>
          <input class="ww-input" id="ic-from" name="from" type="date" [value]="from()" [attr.aria-invalid]="e['from'] ? 'true' : null"
            [attr.aria-describedby]="e['from'] ? 'ic-from-e' : null" (input)="from.set($any($event.target).value)" (change)="from.set($any($event.target).value)" />
          @if (e['from']) { <span class="ww-error" id="ic-from-e">{{ e['from'] }}</span> }</div>
        <div class="ww-field" [class.is-invalid]="!!e['to']"><label for="ic-to">{{ s.to }} <span class="ww-req">{{ req }}</span></label>
          <input class="ww-input" id="ic-to" name="to" type="date" [value]="to()" [attr.aria-invalid]="e['to'] ? 'true' : null"
            [attr.aria-describedby]="e['to'] ? 'ic-to-e' : null" (input)="to.set($any($event.target).value)" (change)="to.set($any($event.target).value)" />
          @if (e['to']) { <span class="ww-error" id="ic-to-e">{{ e['to'] }}</span> }</div>
        <div class="ww-field" [class.is-invalid]="!!e['signer']"><label for="ic-signer">{{ s.signer }}</label>
          <input class="ww-input" id="ic-signer" name="signerUserId" type="text" maxlength="36" [value]="signer()" [attr.aria-invalid]="e['signer'] ? 'true' : null"
            [attr.aria-describedby]="e['signer'] ? 'ic-signer-h ic-signer-e' : 'ic-signer-h'" (input)="signer.set($any($event.target).value)" />
          <span class="ww-hint" id="ic-signer-h">{{ s.signerHint }}</span>
          @if (e['signer']) { <span class="ww-error" id="ic-signer-e">{{ e['signer'] }}</span> }</div>
        <div class="ww-field"><label for="ic-meaning">{{ s.meaning }}</label>
          <input class="ww-input" id="ic-meaning" name="meaning" type="text" maxlength="100" [value]="meaning()" (input)="meaning.set($any($event.target).value)" /></div>
        <div class="ww-field"><label for="ic-status">{{ s.status }}</label>
          <select class="ww-select" id="ic-status" name="status" (change)="status.set($any($event.target).value)">
            <option value="" [selected]="!status()">{{ s.any }}</option>
            @for (k of statuses; track k) { <option [value]="k" [selected]="status() === k">{{ st[k] }}</option> }
          </select></div>
        <div class="ww-field"><label for="ic-site">{{ s.site }}</label>
          <select class="ww-select" id="ic-site" name="siteId" (change)="site.set($any($event.target).value)">
            <option value="" [selected]="!site()">{{ s.allSites }}</option>
            @for (x of sites(); track x.id) { <option [value]="x.id" [selected]="site() === x.id">{{ x.name }}</option> }
          </select></div>
        <div class="ww-formfoot"><button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ s.request }}</button></div>
      </form>
      </details>
    </section>
  `,
})
export class RrInspectionCopy {
  readonly s = S;
  readonly st = rr3.statuses;
  readonly statuses = SIGNATURE_STATUSES;
  readonly req = rr3.account.req;
  /** The queued packet ({id, status}) for the page's list. */
  readonly queued = output<{ id: string; status: string }>();
  private readonly api = inject(Api);
  private readonly op = inject(OpApi);
  private readonly session = inject(Session);
  private readonly dirty = inject(DirtyTracker);
  readonly sites = computed(() => this.session.me()?.sites ?? []);
  readonly types = signal<{ code: string; name: string }[]>([]);
  readonly chosen = signal<string[]>([]);
  readonly from = signal('');
  readonly to = signal('');
  readonly signer = signal('');
  readonly meaning = signal('');
  readonly status = signal('');
  readonly site = signal('');
  readonly errs = signal<Record<string, string>>({});
  readonly failure = signal<string | null>(null);
  readonly busy = signal(false);
  private attempt = { op: opId(), body: '' };

  private typesRead = false;

  /** The disclosure opened: the record types are read once. */
  opened(open: boolean): void {
    if (!open || this.typesRead) return;
    this.typesRead = true;
    this.api.get<unknown>('/pack-records/types').then(
      (b) => this.types.set(list(b).map((x) => {
        const t = obj(x) ?? {};
        return { code: str(pick(t, 'code')) ?? '', name: str(pick(t, 'name')) ?? str(pick(t, 'code')) ?? '', regulated: pick(t, 'regulated') !== false };
      }).filter((t) => t.code !== '' && t.regulated)),
      () => this.types.set([]),
    );
  }

  toggle(code: string, on: boolean): void {
    this.chosen.update((l) => (on ? [...l.filter((c) => c !== code), code] : l.filter((c) => c !== code)));
  }

  async request(): Promise<void> {
    if (this.busy()) return;
    const e: Record<string, string> = {};
    if (!this.chosen().length) e['types'] = S.recordTypesRequired;
    if (!this.from()) e['from'] = S.dateRequired;
    if (!this.to()) e['to'] = S.dateRequired;
    else if (this.from() && this.to() < this.from()) e['to'] = S.dateOrder;
    if (this.signer().trim() && !UUID.test(this.signer().trim())) e['signer'] = S.idInvalid;
    this.errs.set(e);
    this.failure.set(null);
    if (Object.keys(e).length) return;
    const body = inspectionSetBody({ recordTypeCodes: this.chosen(), from: this.from(), to: this.to(), signerUserId: this.signer(), meaning: this.meaning(), status: this.status(), siteId: this.site() },
      ['readable', 'electronic']);
    const key = JSON.stringify(body);
    if (key !== this.attempt.body) this.attempt = { op: opId(), body: key };
    this.busy.set(true);
    try {
      const r = obj(await this.op.post<unknown>('/exports', body, this.attempt.op));
      this.attempt = { op: opId(), body: '' };
      this.dirty.clear('inspection-copy');
      const id = str(pick(r, 'id'));
      if (id) this.queued.emit({ id, status: str(pick(r, 'status', 'state')) ?? 'queued' });
    } catch (x) {
      // a lost answer keeps the operation id for the retry; a definite refusal ends the attempt
      if (!(x instanceof ApiError) || x.status !== 0) this.attempt = { op: opId(), body: '' };
      this.failure.set(refusalText(x, S.failed));
    } finally {
      this.busy.set(false);
    }
  }
}
