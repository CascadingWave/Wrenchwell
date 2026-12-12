import { ChangeDetectionStrategy, Component, OnInit, inject, signal } from '@angular/core';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { rr3 } from '../../core/strings/regulated-records-r3';
import { DirtyTracker } from '../../shell/dirty';
import { exact } from '../../shell/when';
import { obj, pick, refusalText, str } from './rr-models';
import { CredentialCheck, normalizeCheck } from './rr-models-r3';

const A = rr3.account;
const C = rr3.checks;

/**
 * Run 15 R3 (REC-34, REC-33; E5, E4): the My account cards of the regulated records pack. "Authenticator check": the person's open check
 * (GET /account/credential-check: due, or not testable for a passkey-only person, or failed without an active factor) and "Test my
 * authenticator" (POST /account/credential-check {checkId, code}; a wrong code is refused with the server's sentence and counts against
 * neither the sign-in lockout nor the signing throttle). "Signing": whether signing is turned off after repeated failed attempts (GET
 * /account/signing-status). With the pack off the routes answer 404 and the cards are not shown. Nothing is signed here.
 */
@Component({
  selector: 'ww-rr-account-check',
  imports: [],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    @if (status(); as st) {
      <section class="ww-card" aria-labelledby="acc-sg-h" data-testid="signing-status">
        <h2 id="acc-sg-h">{{ a.signingTitle }}</h2>
        @if (st.disabled) { <div class="ww-banner ww-banner--warning" role="status"><p>{{ offLine(st.since) }}</p></div> } @else { <p>{{ a.signingOn }}</p> }
      </section>
    }
    @if (available()) {
      <section class="ww-card" aria-labelledby="acc-cc-h" data-testid="credential-check">
        <h2 id="acc-cc-h">{{ a.title }}</h2>
        <p class="ww-hint">{{ a.intro }}</p>
        @if (last(); as l) { <p role="status" data-testid="check-last">{{ a.lastResult }}: <strong>{{ resultText(l) }}</strong>@if (l === 'passed') { . {{ a.passed }} }</p> }
        @if (check(); as c) {
          <dl class="ww-kv">
            <dt>{{ c2.result }}</dt><dd>{{ resultText(c.result) }}</dd>
            @if (c.dueOn) { <dt>{{ c2.dueOn }}</dt><dd>{{ dueLine(c.dueOn) }}</dd> }
            @if (c.reasonCode) { <dt>{{ c2.reason }}</dt><dd>{{ c2.reasons[c.reasonCode] ?? c.reasonCode }}</dd> }
          </dl>
          @if (c.result === 'not_testable') { <p>{{ a.notTestable }}</p> }
          @if (c.result === 'pending' || c.result === 'lapsed') {
            <form class="ww-form" data-ww-form="credential-check" [attr.aria-label]="a.test" novalidate (submit)="$event.preventDefault(); test(c)">
              @if (failure(); as m) { <div class="ww-banner ww-banner--error" role="alert" data-testid="check-refused"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><p>{{ m }}</p></div> }
              <div class="ww-field" [class.is-invalid]="!!codeErr()"><label for="acc-cc-code">{{ a.code }} <span class="ww-req">{{ req }}</span></label>
                <input class="ww-input" id="acc-cc-code" name="code" type="text" inputmode="numeric" autocomplete="one-time-code" maxlength="6" [value]="code()"
                  [attr.aria-invalid]="codeErr() ? 'true' : null" [attr.aria-describedby]="codeErr() ? 'acc-cc-h acc-cc-e' : 'acc-cc-h'" (input)="code.set($any($event.target).value)" />
                <span class="ww-hint" id="acc-cc-h">{{ a.codeHint }}</span>
                @if (codeErr()) { <span class="ww-error" id="acc-cc-e">{{ codeErr() }}</span> }</div>
              <div class="ww-formfoot"><button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ a.test }}</button></div>
            </form>
          }
        } @else { <p>{{ a.none }}</p> }
      </section>
    }
  `,
})
export class RrAccountCheck implements OnInit {
  readonly a = A;
  readonly c2 = C;
  readonly req = A.req;
  private readonly api = inject(Api);
  private readonly dirty = inject(DirtyTracker);
  readonly available = signal(false);
  readonly check = signal<CredentialCheck | null>(null);
  readonly status = signal<{ disabled: boolean; since: string | null } | null>(null);
  readonly last = signal<string | null>(null);
  readonly code = signal('');
  readonly codeErr = signal<string | null>(null);
  readonly failure = signal<string | null>(null);
  readonly busy = signal(false);
  resultText = (r: string) => C.results[r] ?? r;
  dueLine = (d: string) => fmt(A.due, { date: d });
  offLine = (since: string | null) => fmt(A.signingOff, { since: since ? exact(since) : '-' });

  ngOnInit(): void {
    void this.load();
    void this.loadStatus();
  }

  async load(): Promise<void> {
    try {
      this.check.set(normalizeCheck(await this.api.get<unknown>('/account/credential-check')));
      this.available.set(true);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.check.set(null);
      this.available.set(false);
    }
  }

  async loadStatus(): Promise<void> {
    try {
      const b = obj(await this.api.get<unknown>('/account/signing-status'));
      this.status.set({ disabled: pick(b, 'disabled') === true, since: str(pick(b, 'since')) });
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.status.set(null);
    }
  }

  async test(c: CredentialCheck): Promise<void> {
    if (this.busy()) return;
    const code = this.code().trim();
    this.failure.set(null);
    if (!/^\d{6}$/.test(code)) {
      this.codeErr.set(A.codeRequired);
      setTimeout(() => document.getElementById('acc-cc-code')?.focus());
      return;
    }
    this.codeErr.set(null);
    this.busy.set(true);
    try {
      const r = obj(await this.api.post<unknown>('/account/credential-check', { checkId: c.id, code }));
      this.code.set('');
      this.dirty.clear('credential-check');
      this.last.set(str(pick(r, 'result')) ?? 'passed');
      await this.load();
    } catch (x) {
      this.code.set('');
      this.failure.set(refusalText(x, A.failed));
      setTimeout(() => document.getElementById('acc-cc-code')?.focus());
    } finally {
      this.busy.set(false);
    }
  }
}
