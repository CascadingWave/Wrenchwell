import { ChangeDetectionStrategy, Component, OnInit, inject, signal } from '@angular/core';
import { Title } from '@angular/platform-browser';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { DirtyTracker } from '../../shell/dirty';
import { Toast } from '../../shell/toast';
import { StateBanner } from '../../shell/ui';
import { OpApi } from '../work-orders/op-api';
import { OpAttempt, codeOf, fieldErrors, messageOf } from '../parts/parts-models';
import { PURCHASING_FORMS, VendorView } from './pur-models';
import { pur } from './pur-strings';

/**
 * scr-ven-form (/purchasing/vendors/new and /:id/edit; INV-22, PUR s.4): name, payment terms, tax id (shown and sent only with purchasing.edit;
 * the server omits it otherwise), notes. A similar name is a warning: the server answers vendor_name_similar with the names and the person may
 * save anyway. Contacts, certificates and parts are added on the vendor page. Save vendor carries X-Client-Operation-Id on create.
 */
@Component({
  selector: 'ww-ven-form',
  imports: [RouterLink, StateBanner],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`.pur-form{max-width:640px;min-width:0}.pur-form .ww-input,.pur-form .ww-textarea{width:100%;max-width:100%;box-sizing:border-box}`],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/purchasing/vendors">{{ vs.title }}</a></li><li aria-current="page">{{ id ? s.titleEdit : s.titleNew }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ id ? s.titleEdit : s.titleNew }}</h1></div></div>
    @if (loadError(); as e) { <ww-state [error]="e" [what]="s.what" (retry)="load()" /> }
    @else if (ready()) {
      <form class="ww-form pur-form" [attr.data-ww-form]="key" [attr.aria-label]="s.formLabel" (submit)="$event.preventDefault(); save()" novalidate>
        @if (failure(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><p>{{ f }}</p></div></div> }
        @if (similar().length) {
          <div class="ww-banner ww-banner--hold" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9888;</span><div><p>{{ similarText() }}</p>
            <label class="ww-check" for="ven-ack"><input type="checkbox" id="ven-ack" name="ack" [checked]="ack()" (change)="ack.set($any($event.target).checked)"> {{ s.similarAck }}</label></div></div>
        }
        @let e = errs();
        <div class="ww-field" [class.is-invalid]="!!e['name']"><label for="ven-name">{{ s.name }} <span class="ww-req">{{ c.req }}</span></label>
          <input class="ww-input" id="ven-name" name="name" maxlength="120" [value]="name()" (input)="name.set($any($event.target).value)"
            [attr.aria-invalid]="e['name'] ? 'true' : null" [attr.aria-describedby]="e['name'] ? 'ven-name-h ven-name-e' : 'ven-name-h'">
          <span class="ww-hint" id="ven-name-h">{{ s.nameHint }}</span>
          @if (e['name']) { <span class="ww-error" id="ven-name-e">{{ e['name'] }}</span> }</div>
        <div class="ww-field"><label for="ven-terms">{{ s.terms }} <span class="ww-req">{{ c.opt }}</span></label>
          <input class="ww-input" id="ven-terms" name="paymentTerms" maxlength="120" [value]="terms()" (input)="terms.set($any($event.target).value)"></div>
        @if (canEdit) {
          <div class="ww-field" [class.is-invalid]="!!e['taxId']"><label for="ven-tax">{{ s.taxId }} <span class="ww-req">{{ c.opt }}</span></label>
            <input class="ww-input" id="ven-tax" name="taxId" maxlength="40" autocomplete="off" [value]="taxId()" (input)="taxId.set($any($event.target).value)"
              [attr.aria-invalid]="e['taxId'] ? 'true' : null" [attr.aria-describedby]="e['taxId'] ? 'ven-tax-e' : null">
            @if (e['taxId']) { <span class="ww-error" id="ven-tax-e">{{ e['taxId'] }}</span> }</div>
        }
        <div class="ww-field"><label for="ven-notes">{{ s.notes }} <span class="ww-req">{{ c.opt }}</span></label>
          <textarea class="ww-textarea" id="ven-notes" name="notes" rows="3" maxlength="2000" [value]="notes()" (input)="notes.set($any($event.target).value)"></textarea></div>
        <div class="ww-formfoot">
          <a class="ww-btn" [routerLink]="id ? ['/purchasing/vendors', id] : ['/purchasing/vendors']">{{ c.cancel }}</a>
          <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ s.save }}</button>
        </div>
      </form>
    } @else { <div class="ww-loading" role="status">{{ c.loading }}</div> }
  `,
})
export class VenForm implements OnInit {
  readonly s = pur.vendor;
  readonly vs = pur.vendors;
  readonly c = pur.common;
  readonly key = PURCHASING_FORMS.vendor;
  private readonly api = inject(Api);
  private readonly op = inject(OpApi);
  private readonly router = inject(Router);
  private readonly toast = inject(Toast);
  private readonly dirty = inject(DirtyTracker);
  private readonly title = inject(Title);
  readonly id = inject(ActivatedRoute).snapshot.paramMap.get('id');
  /** The tax id is sent only by a holder of purchasing.edit at every site (the vendor writes are OnAllSites). */
  readonly canEdit = inject(Session).canOnAllSites('purchasing.edit');
  private readonly attempt = new OpAttempt();
  private rowVersion: number | null = null;

  readonly ready = signal(false);
  readonly loadError = signal<ApiError | null>(null);
  readonly failure = signal<string | null>(null);
  readonly errs = signal<Record<string, string>>({});
  readonly busy = signal(false);
  readonly name = signal('');
  readonly terms = signal('');
  readonly taxId = signal('');
  readonly notes = signal('');
  readonly similar = signal<string[]>([]);
  readonly ack = signal(false);

  ngOnInit(): void {
    this.title.setTitle(this.s.pageTitle);
    void this.load();
  }

  async load(): Promise<void> {
    if (!this.id) {
      this.ready.set(true);
      return;
    }
    this.loadError.set(null);
    try {
      const v = await this.api.get<VendorView>(`/purchasing/vendors/${this.id}`);
      this.name.set(v.name);
      this.terms.set(v.paymentTerms ?? '');
      this.taxId.set(v.taxId ?? '');
      this.notes.set(v.notes ?? '');
      this.rowVersion = v.rowVersion;
      this.ready.set(true);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.loadError.set(x);
    }
  }

  similarText = () => fmt(this.s.similar, { names: this.similar().join(', ') });

  async save(): Promise<void> {
    if (this.busy()) return;
    const name = this.name().trim().replace(/\s+/g, ' ');
    if (name.length < 2 || name.length > 120) {
      this.errs.set({ name: this.s.nameRequired });
      setTimeout(() => document.getElementById('ven-name')?.focus());
      return;
    }
    this.errs.set({});
    const body: Record<string, unknown> = { name, paymentTerms: this.terms().trim() || null, notes: this.notes().trim() || null, acknowledgeSimilarName: this.ack(), rowVersion: this.rowVersion };
    if (this.canEdit) body['taxId'] = this.taxId().trim() || null;
    this.busy.set(true);
    this.failure.set(null);
    try {
      const v = this.id ? await this.api.put<VendorView>(`/purchasing/vendors/${this.id}`, body) : await this.op.post<VendorView>('/purchasing/vendors', body, this.attempt.op(body));
      this.attempt.done();
      this.dirty.clear(this.key);
      this.toast.show(fmt(this.s.saved, { name: v.name }));
      void this.router.navigate(['/purchasing/vendors', v.id]);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.attempt.done(x);
      const b = (x.body && typeof x.body === 'object' ? x.body : {}) as Record<string, unknown>;
      if (codeOf(x) === 'vendor_name_similar') {
        const list = b['similar'];
        this.similar.set(Array.isArray(list) ? (list as { name?: string }[]).map((s) => s.name ?? '').filter((s) => !!s) : [name]);
        this.failure.set(null);
        return;
      }
      const fe = fieldErrors(x);
      if (Object.keys(fe).length) this.errs.set(fe);
      this.failure.set(x.status === 412 ? this.c.conflict : messageOf(x, this.c.failed));
    } finally {
      this.busy.set(false);
    }
  }
}
