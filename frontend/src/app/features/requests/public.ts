import { ChangeDetectionStrategy, Component, ElementRef, OnDestroy, OnInit, computed, inject, signal, viewChild } from '@angular/core';
import { Location } from '@angular/common';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { Drafts } from '../../core/drafts';
import { fmt } from '../../core/i18n';
import { cleanAddress, currentHash, primeXsrf, takeLinkToken } from '../../core/link-token';
import { rq } from '../../core/strings/requests';
import { tec } from '../../core/strings/technician';
import { drf } from '../../core/strings/drafts-r7b';
import { rq2 } from '../../core/strings/requests-r2b';
import { DirtyTracker } from '../../shell/dirty';
import { RestoreForm } from '../../shell/restore-form';
import { labelCode } from '../labels/models';
import { CameraState, CodeScanner, cameraBlocker, cameraErrorState } from '../labels/scanner';
import { isRetryableFailure } from '../work-orders/client-id';
import { CategoryFields } from './category-fields';
import { WRQ_PUBLIC_FORM, WRQ_PUBLIC_REPLY_FORM, WRQ_PUBLIC_RESEND_FORM } from './form-keys';
import { COMMENT_MAX, OPEN_STATUSES } from './models-r3a';
import { WoDialog } from '../work-orders/dialog';
import { rq3 } from '../../core/strings/requests-r3a';
import { AnswerDraft, answerErrorsOf, customValuesOf, validateAnswers } from './models-r2b';
import {
  ConfirmResult, PublicAsset, PublicForm, PublicStatusView, SentState, URGENCIES, Urgency, codeOf, displayReference, looksLikeEmail, messageOf, orNull,
  shortDateTime, waitMinutes,
} from './models';

/**
 * Shared look of the public request pages (MOB-02-AC2, MOB-03): phone first, one column at 320 px, no sideways scroll,
 * tap targets of at least 44 px (48 px buttons through ww-phone), long words wrap. Tokens only; no colours of its own.
 */
const PUBLIC_STYLES = `
  :host { display: block; }
  .ww-pub { overflow-wrap: anywhere; }
  .ww-pub .ww-form { max-width: 100%; }
  .ww-pub .ww-radio label, .ww-pub .ww-check label { flex: 1; min-height: 44px; display: flex; align-items: center; }
  .ww-pub .ww-actions { flex-wrap: wrap; }
  .ww-pub video { width: 100%; max-width: 100%; }
  .ww-pub-ref { font-family: Consolas, 'Courier New', monospace; font-size: 32px; line-height: 1.3; font-weight: 700; letter-spacing: 2px; margin: 8px 0; }
  .ww-pub-notice { white-space: pre-line; }
  .ww-hp { position: absolute; left: -10000px; top: auto; width: 1px; height: 1px; overflow: hidden; }
  .ww-hp input { width: 0; height: 0; padding: 0; margin: 0; border: 0; }
  .ww-pub-photos { list-style: none; padding: 0; margin: 0; }
  .ww-pub-photos li { display: flex; align-items: center; gap: 8px; flex-wrap: wrap; }
`;

type FormState = 'loading' | 'ready' | 'inactive' | 'rate' | 'unavailable';

interface Photo {
  name: string;
  id: string;
}

/** The server's field names mapped to the public form's field keys. */
const FIELD_OF: Record<string, string> = {
  description: 'what', locationId: 'where', assetCode: 'asset', suggestedUrgency: 'urgency', contactName: 'name', contactEmail: 'email', contactPhone: 'phone',
  attachmentIds: 'photos',
};

/**
 * scr-wrq-public-form (/r/:token; WRQ-02, WRQ-03, WRQ-04, WRQ-12, MOB-03): the anonymous report form outside the staff
 * shell. GET /public/intake/{token}/form gives the emergency notice, the places in the link's scope, whether photos are
 * accepted and the one-time form token (held in the page only); an unknown, off, replaced or expired link shows the one
 * neutral answer. Before sending, nothing about the organization is shown (only the site name when the link says so).
 * The machine is found by its typed code or a QR read in the browser (SF-19; GET .../assets/{code}; a miss answers "We
 * could not find that item here."). Send posts once; when the answer is lost (no answer or 5xx) "Send again" repeats
 * the SAME body and form token, which the server answers with the original reference (never a second report). The form
 * opts into restore after a timeout (CO-B fixed) but nothing personal is ever written to browser storage here: the
 * restore needs a signed-in person, and the stored draft of this form is dropped on send.
 */
@Component({
  selector: 'ww-public-form',
  imports: [RestoreForm, CategoryFields],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: PUBLIC_STYLES,
  template: `
    <div class="ww-pub ww-phone">
      <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ p.title }}</h1>
        @if (form()?.siteName; as site) { <p class="ww-sub">{{ siteLine(site) }}</p> }</div></div>
      @switch (state()) {
        @case ('loading') { <div class="ww-card" role="status" aria-live="polite"><div class="ww-loading">{{ p.loading }}</div></div> }
        @case ('inactive') {
          <div class="ww-empty" id="state-h" tabindex="-1"><h2>{{ p.inactiveTitle }}</h2><p>{{ neutral() || p.inactiveBody }}</p></div>
        }
        @case ('unavailable') {
          <div class="ww-banner ww-banner--unavailable" role="alert" id="state-h" tabindex="-1"><span class="ww-banner-ico" aria-hidden="true">&#9888;</span>
            <div><h2>{{ p.unavailableTitle }}</h2><p>{{ p.unavailableBody }}</p>
              <div class="ww-actions"><button type="button" class="ww-btn" (click)="load()">{{ c.tryAgain }}</button></div></div></div>
        }
        @case ('rate') {
          <div class="ww-banner ww-banner--hold" role="status" id="state-h" tabindex="-1"><span class="ww-banner-ico" aria-hidden="true">&#9650;</span>
            <div><h2>{{ p.rateTitle }}</h2><p>{{ rateText() }}</p></div></div>
        }
        @case ('ready') {
          @if (form()?.emergencyNotice; as notice) {
            <div class="ww-banner ww-banner--hold" role="note"><span class="ww-banner-ico" aria-hidden="true">&#9650;</span>
              <div><p class="ww-pub-notice">{{ notice }}</p></div></div>
          }
          @if (summary()) {
            <div class="ww-banner ww-banner--error" role="alert" id="sum-h" tabindex="-1"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
              <div><h2>{{ summary() }}</h2><p>{{ summaryText() }}</p></div></div>
          }
          @if (pending()) {
            <div class="ww-banner ww-banner--error" role="alert" id="fail-h" tabindex="-1"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
              <div><h2>{{ noAnswer() ? tc.notSaved : p.notSentTitle }}</h2><p>{{ noAnswer() ? tc.notSavedBody : p.notSentRetry }}</p>
                <div class="ww-actions"><button type="button" class="ww-btn ww-btn--primary" [disabled]="busy()" (click)="retry()">{{ noAnswer() ? retryText : p.retry }}</button></div></div></div>
          } @else if (failure(); as f) {
            <div class="ww-banner ww-banner--error" role="alert" id="fail-h" tabindex="-1"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
              <div><h2>{{ p.notSentTitle }}</h2><p>{{ f }}</p></div></div>
          }
          @if (rateLimited()) {
            <div class="ww-banner ww-banner--hold" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9650;</span>
              <div><h2>{{ p.rateTitle }}</h2><p>{{ rateText() }}</p></div></div>
          }
          @let e = errors();
          <form class="ww-form" wwRestore [attr.data-ww-form]="formKey" [attr.aria-label]="p.formLabel" novalidate (submit)="$event.preventDefault(); send()" (input)="changed()" (change)="changed()">
            <p class="ww-hint">{{ p.intro }}</p>
            <div class="ww-field" [class.is-invalid]="e['what']"><label for="pf-what">{{ p.what }} <span class="ww-req">{{ c.req }}</span></label>
              <textarea class="ww-input ww-textarea" id="pf-what" name="description" rows="4" maxlength="2000" autocomplete="off" [value]="what()" (input)="what.set($any($event.target).value)"
                [attr.aria-invalid]="e['what'] ? 'true' : null" [attr.aria-describedby]="e['what'] ? 'pf-what-h pf-what-e' : 'pf-what-h'"></textarea>
              <span class="ww-hint" id="pf-what-h">{{ p.whatHint }}</span>
              @if (e['what']) { <span class="ww-error" id="pf-what-e">{{ e['what'] }}</span> }</div>
            <div class="ww-field" [class.is-invalid]="e['where']"><label for="pf-where">{{ p.where }} <span class="ww-req">{{ c.req }}</span></label>
              <select class="ww-select" id="pf-where" name="locationId" (change)="where.set($any($event.target).value)"
                [attr.aria-invalid]="e['where'] ? 'true' : null" [attr.aria-describedby]="e['where'] ? 'pf-where-h pf-where-e' : 'pf-where-h'">
                <option value="" [selected]="!where()">{{ p.chooseWhere }}</option>
                @for (l of form()?.locations ?? []; track l.id) { <option [value]="l.id" [selected]="l.id === where()">{{ l.label }}</option> }
              </select>
              <span class="ww-hint" id="pf-where-h">{{ p.whereHint }}</span>
              @if (e['where']) { <span class="ww-error" id="pf-where-e">{{ e['where'] }}</span> }</div>
            @if (form()?.categories?.length) {
              <div class="ww-field" [class.is-invalid]="e['category']"><label for="pf-cat">{{ f.category }} <span class="ww-req">{{ c.opt }}</span></label>
                <select class="ww-select" id="pf-cat" name="categoryId" (change)="chooseCategory($any($event.target).value)"
                  [attr.aria-invalid]="e['category'] ? 'true' : null" [attr.aria-describedby]="e['category'] ? 'pf-cat-h pf-cat-e' : 'pf-cat-h'">
                  <option value="" [selected]="!categoryId()">{{ f.chooseCategory }}</option>
                  @for (k of form()?.categories ?? []; track k.id) { <option [value]="k.id" [selected]="k.id === categoryId()">{{ k.name }}</option> }
                </select>
                <span class="ww-hint" id="pf-cat-h">{{ f.categoryHint }}</span>
                @if (e['category']) { <span class="ww-error" id="pf-cat-e">{{ e['category'] }}</span> }</div>
              @if (category(); as k) {
                <ww-rq-category-fields [fields]="k.fields" [answers]="answers()" [errors]="answerErrors()" prefix="pf-cf" (answer)="setAnswer($event.key, $event.value)" />
              }
            }
            <div class="ww-field" [class.is-invalid]="e['asset']"><label for="pf-asset">{{ p.asset }} <span class="ww-req">{{ c.opt }}</span></label>
              <input class="ww-input" id="pf-asset" name="assetCode" type="text" autocomplete="off" autocapitalize="characters" maxlength="100" [value]="assetCode()"
                (input)="typedCode($any($event.target).value)" (keydown.enter)="$event.preventDefault(); checkCode()"
                [attr.aria-invalid]="e['asset'] ? 'true' : null" [attr.aria-describedby]="e['asset'] ? 'pf-asset-h pf-asset-s pf-asset-e' : 'pf-asset-h pf-asset-s'" />
              <span class="ww-hint" id="pf-asset-h">{{ p.assetHint }}</span>
              <span class="ww-hint" id="pf-asset-s" role="status" aria-live="polite">{{ assetMessage() }}</span>
              @if (e['asset']) { <span class="ww-error" id="pf-asset-e">{{ e['asset'] }}</span> }
              <div class="ww-actions">
                <button type="button" class="ww-btn" [disabled]="!assetCode().trim() || checking()" (click)="checkCode()">{{ p.assetCheck }}</button>
                @if (asset()) { <button type="button" class="ww-btn" (click)="clearAsset()">{{ p.assetRemove }}</button> }
              </div></div>
            <div class="ww-field">
              @if (camera() === 'running') {
                <button class="ww-btn" type="button" (click)="stopScan()">{{ p.scanStop }}</button>
              } @else {
                <button class="ww-btn" type="button" [disabled]="camera() === 'starting'" (click)="startScan()">{{ p.scan }}</button>
              }
              <video #video [hidden]="camera() !== 'running'" [attr.aria-label]="p.videoLabel" playsinline muted></video>
              @if (camera() === 'denied') { <span class="ww-hint" role="status">{{ p.camDenied }}</span> }
              @else if (camera() === 'unavailable') { <span class="ww-hint" role="status">{{ p.camUnavailable }}</span> }
              <span class="ww-hint">{{ p.scanHint }}</span></div>
            <fieldset class="ww-field" [class.is-invalid]="e['urgency']" aria-describedby="pf-urg-h"><legend>{{ p.urgency }} <span class="ww-req">{{ c.req }}</span></legend>
              @for (u of urgencies; track u) {
                <div class="ww-radio"><input type="radio" [id]="'pf-urg-' + u" name="suggestedUrgency" [value]="u" [checked]="urgency() === u" (change)="urgency.set(u)" /><label [for]="'pf-urg-' + u">{{ urgencyLabel(u) }}</label></div>
              }
              <span class="ww-hint" id="pf-urg-h">{{ p.urgencyHint }}</span>
              @if (e['urgency']) { <span class="ww-error">{{ e['urgency'] }}</span> }</fieldset>
            @if (form()?.photosAccepted) {
              <div class="ww-field" [class.is-invalid]="e['photos']"><label for="pf-photos">{{ p.photos }} <span class="ww-req">{{ c.opt }}</span></label>
                <input class="ww-input" id="pf-photos" type="file" accept="image/jpeg,image/png" multiple capture="environment" aria-describedby="pf-photos-h pf-photos-s"
                  (change)="addPhotos($event)" [disabled]="uploading()" />
                <span class="ww-hint" id="pf-photos-h">{{ photosHint() }}</span>
                <span class="ww-hint" id="pf-photos-s" role="status" aria-live="polite">{{ photoMessage() }}</span>
                @if (photos().length) {
                  <ul class="ww-pub-photos">
                    @for (ph of photos(); track ph.id) {
                      <li>{{ photoAdded(ph) }} <button type="button" class="ww-btn" [attr.aria-label]="photoRemove(ph)" (click)="removePhoto(ph.id)">&#10005;</button></li>
                    }
                  </ul>
                }
                @if (e['photos']) { <span class="ww-error">{{ e['photos'] }}</span> }</div>
            } @else {
              <p class="ww-hint">{{ p.noPhotos }}</p>
            }
            <div class="ww-field" [class.is-invalid]="e['name']"><label for="pf-name">{{ p.name }} <span class="ww-req">{{ c.req }}</span></label>
              <input class="ww-input" id="pf-name" name="contactName" type="text" autocomplete="name" maxlength="200" [value]="name()" (input)="name.set($any($event.target).value)"
                [attr.aria-invalid]="e['name'] ? 'true' : null" [attr.aria-describedby]="e['name'] ? 'pf-name-e' : null" />
              @if (e['name']) { <span class="ww-error" id="pf-name-e">{{ e['name'] }}</span> }</div>
            <div class="ww-field" [class.is-invalid]="e['email']"><label for="pf-mail">{{ p.email }} <span class="ww-req">{{ c.req }}</span></label>
              <input class="ww-input" id="pf-mail" name="contactEmail" type="email" autocomplete="email" inputmode="email" maxlength="254" [value]="email()" (input)="email.set($any($event.target).value)"
                [attr.aria-invalid]="e['email'] ? 'true' : null" [attr.aria-describedby]="e['email'] ? 'pf-mail-h pf-mail-e' : 'pf-mail-h'" />
              <span class="ww-hint" id="pf-mail-h">{{ p.emailHint }}</span>
              @if (e['email']) { <span class="ww-error" id="pf-mail-e">{{ e['email'] }}</span> }</div>
            <div class="ww-field" [class.is-invalid]="e['phone']"><label for="pf-phone">{{ p.phone }} <span class="ww-req">{{ c.opt }}</span></label>
              <input class="ww-input" id="pf-phone" name="contactPhone" type="tel" autocomplete="tel" inputmode="tel" maxlength="40" [value]="phone()" (input)="phone.set($any($event.target).value)"
                [attr.aria-invalid]="e['phone'] ? 'true' : null" [attr.aria-describedby]="e['phone'] ? 'pf-phone-h pf-phone-e' : 'pf-phone-h'" />
              <span class="ww-hint" id="pf-phone-h">{{ p.phoneHint }}</span>
              @if (e['phone']) { <span class="ww-error" id="pf-phone-e">{{ e['phone'] }}</span> }</div>
            <div class="ww-field"><div class="ww-check"><input type="checkbox" id="pf-safe" name="safetyConcern" aria-describedby="pf-safe-h" [checked]="safety()" (change)="safety.set($any($event.target).checked)" />
              <label for="pf-safe">{{ p.safety }}</label></div>
              <span class="ww-hint" id="pf-safe-h">{{ p.safetyHint }}</span></div>
            @if (safety()) {
              <div class="ww-banner ww-banner--hold" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9650;</span>
                <div><h2>{{ p.dangerTitle }}</h2><p>{{ p.dangerBody }}</p></div></div>
            }
            <div class="ww-hp" aria-hidden="true"><label for="pf-hp">{{ p.honeypot }}</label>
              <input type="text" id="pf-hp" name="website" tabindex="-1" autocomplete="off" [value]="website()" (input)="website.set($any($event.target).value)" /></div>
            @if (busy()) { <div role="status" class="ww-loading">{{ p.sending }}</div> }
            <div class="ww-formfoot"><button class="ww-btn ww-btn--primary" type="submit" [disabled]="busy() || uploading()">{{ p.send }}</button></div>
          </form>
        }
      }
    </div>
  `,
})
export class PublicFormPage implements OnInit, OnDestroy {
  readonly p = rq.pub;
  /** MOB-25-AC1 (Run 3 R7b): no answer at all (status 0) says "Not saved, no connection" with Retry; a 5xx keeps "Send again". */
  readonly noAnswer = signal(false);
  readonly tc = tec.common;
  readonly retryText = drf.retry;
  readonly c = rq.common;
  readonly f = rq2.fields;
  readonly formKey = WRQ_PUBLIC_FORM;
  readonly urgencies = URGENCIES;
  private readonly api = inject(Api);
  private readonly router = inject(Router);
  private readonly route = inject(ActivatedRoute);
  private readonly dirty = inject(DirtyTracker);
  private readonly drafts = inject(Drafts);
  private readonly scanner = new CodeScanner();
  readonly video = viewChild<ElementRef<HTMLVideoElement>>('video');
  private token = '';

  readonly state = signal<FormState>('loading');
  readonly form = signal<PublicForm | null>(null);
  readonly neutral = signal('');
  readonly waitFor = signal(10);
  readonly what = signal('');
  readonly where = signal('');
  readonly assetCode = signal('');
  readonly asset = signal<PublicAsset | null>(null);
  readonly assetMessage = signal('');
  readonly checking = signal(false);
  readonly urgency = signal<Urgency>('normal');
  readonly photos = signal<Photo[]>([]);
  readonly photoMessage = signal('');
  readonly uploading = signal(false);
  readonly name = signal('');
  readonly email = signal('');
  readonly phone = signal('');
  readonly safety = signal(false);
  readonly website = signal('');
  readonly camera = signal<CameraState>('idle');
  readonly errors = signal<Record<string, string>>({});
  /** R2b: the chosen category (only its questions visible to anonymous reporters are served) and the answers. */
  readonly categoryId = signal('');
  readonly answers = signal<AnswerDraft>({});
  readonly answerErrors = signal<Record<string, string>>({});
  readonly category = computed(() => (this.form()?.categories ?? []).find((k) => k.id === this.categoryId()) ?? null);
  readonly summary = signal<string | null>(null);
  readonly summaryText = signal('');
  readonly failure = signal<string | null>(null);
  readonly rateLimited = signal(false);
  /** The submit whose answer was lost (no answer or 5xx): Send again repeats exactly this body and form token. */
  readonly pending = signal<Record<string, unknown> | null>(null);
  readonly busy = signal(false);

  readonly rateText = computed(() => fmt(this.p.rateBody, { minutes: this.waitFor() }));
  readonly photosHint = computed(() => fmt(this.p.photosHint, { max: this.form()?.maxPhotos ?? 0, mb: this.form()?.maxPhotoMb ?? 10 }));
  siteLine = (site: string) => fmt(this.p.site, { site });
  urgencyLabel = (u: string) => rq.urgency[u] ?? u;
  photoAdded = (ph: Photo) => fmt(this.p.photoAdded, { name: ph.name });
  photoRemove = (ph: Photo) => fmt(this.p.photoRemove, { name: ph.name });

  ngOnInit(): void {
    this.token = this.route.snapshot.paramMap.get('token') ?? '';
    void this.load();
  }

  ngOnDestroy(): void {
    this.scanner.stop();
  }

  /** The form data and a fresh form token; the XSRF cookie the send must echo is primed after it. */
  async load(): Promise<void> {
    this.state.set('loading');
    try {
      const f = await this.api.get<PublicForm>(`/public/intake/${encodeURIComponent(this.token)}/form`);
      this.form.set(f);
      if (this.where() && !f.locations.some((l) => l.id === this.where())) this.where.set('');
      if (!this.where() && f.locations.length === 1) this.where.set(f.locations[0].id);
      if (this.categoryId() && !this.category()) this.chooseCategory('');
      await primeXsrf(this.api);
      this.state.set('ready');
    } catch (x) {
      this.showLoadFailure(x);
    }
  }

  private showLoadFailure(x: unknown): void {
    const kind = x instanceof ApiError ? x.kind : 'error';
    if (kind === 'not-found') {
      this.neutral.set(messageOf(x));
      this.state.set('inactive');
    } else if (kind === 'rate-limited') {
      this.waitFor.set(waitMinutes(x));
      this.state.set('rate');
    } else {
      this.state.set('unavailable');
    }
    this.focus('state-h');
  }

  /** An edit after a lost answer starts over: the kept body is dropped (Send then posts the edited entries). */
  changed(): void {
    if (this.busy()) return;
    this.pending.set(null);
  }

  typedCode(v: string): void {
    this.assetCode.set(v);
    if (this.asset()) this.asset.set(null);
    this.assetMessage.set('');
  }

  clearAsset(): void {
    this.asset.set(null);
    this.assetCode.set('');
    this.assetMessage.set('');
  }

  /** SF-19: the typed or scanned code is looked up inside the link's scope; a miss shows the one neutral sentence. */
  async checkCode(): Promise<void> {
    const code = labelCode(this.assetCode());
    if (!code || this.checking()) return;
    this.assetCode.set(code);
    this.checking.set(true);
    this.assetMessage.set(this.p.assetChecking);
    this.errors.update((e) => ({ ...e, asset: '' }));
    try {
      const a = await this.api.get<PublicAsset>(`/public/intake/${encodeURIComponent(this.token)}/assets/${encodeURIComponent(code)}`);
      this.asset.set(a);
      this.assetMessage.set(fmt(this.p.assetFound, { label: a.label }));
      if ((this.form()?.locations ?? []).some((l) => l.id === a.locationId)) this.where.set(a.locationId);
    } catch (x) {
      this.asset.set(null);
      if (x instanceof ApiError && x.kind === 'rate-limited') {
        this.waitFor.set(waitMinutes(x));
        this.rateLimited.set(true);
        this.assetMessage.set('');
      } else {
        this.assetMessage.set(x instanceof ApiError && x.kind === 'not-found' ? this.p.assetNotFound : this.p.unavailableBody);
      }
    } finally {
      this.checking.set(false);
    }
  }

  async startScan(): Promise<void> {
    if (cameraBlocker()) {
      this.camera.set('unavailable');
      return;
    }
    const video = this.video()?.nativeElement;
    if (!video) return;
    this.camera.set('starting');
    try {
      await this.scanner.start(video, (text) => {
        this.camera.set('idle');
        const code = labelCode(text);
        if (!code) {
          this.assetMessage.set(this.p.assetNotFound);
          return;
        }
        this.typedCode(code);
        void this.checkCode();
      });
      this.camera.set('running');
    } catch (e) {
      this.camera.set(cameraErrorState(e));
    }
  }

  stopScan(): void {
    this.scanner.stop();
    this.camera.set('idle');
  }

  /** Photos go up one by one with the form token (JPEG or PNG; the server sniffs the content and refuses others). */
  async addPhotos(ev: Event): Promise<void> {
    const input = ev.target as HTMLInputElement;
    const files = [...(input.files ?? [])];
    input.value = '';
    const f = this.form();
    if (!f || !files.length) return;
    const room = f.maxPhotos - this.photos().length;
    if (files.length > room) this.photoMessage.set(fmt(this.p.photoTooMany, { max: f.maxPhotos }));
    const take = files.slice(0, Math.max(0, room));
    this.uploading.set(true);
    try {
      for (let i = 0; i < take.length; i++) {
        const file = take[i];
        this.photoMessage.set(fmt(this.p.photoUploading, { n: i + 1, total: take.length }));
        if (f.maxPhotoMb && file.size > f.maxPhotoMb * 1024 * 1024) {
          this.photoMessage.set(fmt(this.p.photoRefused, { name: file.name, why: this.p.photoTooLarge }));
          continue;
        }
        const body = new FormData();
        body.append('formToken', f.formToken);
        body.append('file', file, file.name);
        try {
          const r = await this.api.post<{ attachmentId: string }>(`/public/intake/${encodeURIComponent(this.token)}/attachments`, body);
          this.photos.update((list) => [...list, { name: file.name, id: r.attachmentId }]);
          this.photoMessage.set('');
        } catch (x) {
          const code = codeOf(x);
          const why = code === 'attachment_type_refused' ? this.p.photoType : code === 'attachment_too_large' ? this.p.photoTooLarge : messageOf(x) || this.p.unavailableBody;
          this.photoMessage.set(fmt(this.p.photoRefused, { name: file.name, why }));
        }
      }
    } finally {
      this.uploading.set(false);
    }
  }

  removePhoto(id: string): void {
    this.photos.update((list) => list.filter((p) => p.id !== id));
  }

  /** A different category shows its questions; answers to the previous category's questions are dropped. */
  chooseCategory(id: string): void {
    this.categoryId.set(id);
    this.answers.set({});
    this.answerErrors.set({});
  }

  setAnswer(key: string, value: string): void {
    this.answers.update((a) => ({ ...a, [key]: value }));
  }

  /** Client checks before any call (the server repeats every one). */
  private validate(): Record<string, string> {
    const e: Record<string, string> = {};
    const what = this.what().trim();
    if (!what) e['what'] = this.p.whatRequired;
    else if (what.length > 2000) e['what'] = this.p.whatLong;
    if (!this.where()) e['where'] = this.p.whereRequired;
    if (!this.name().trim()) e['name'] = this.p.nameRequired;
    const mail = this.email().trim();
    if (!mail) e['email'] = this.p.emailRequired;
    else if (!looksLikeEmail(mail)) e['email'] = this.p.emailInvalid;
    return e;
  }

  async send(): Promise<void> {
    if (this.busy() || this.uploading()) return;
    this.failure.set(null);
    this.rateLimited.set(false);
    const k = this.category();
    if (this.showErrors(this.validate(), k ? validateAnswers(k.fields, this.answers()) : {})) return;
    const f = this.form();
    if (!f) return;
    const body: Record<string, unknown> = {
      formToken: f.formToken, website: this.website(), locationId: this.where(), assetCode: orNull(this.assetCode()), description: this.what().trim(),
      suggestedUrgency: this.urgency(), safetyConcern: this.safety(), contactName: this.name().trim(), contactEmail: this.email().trim(),
      contactPhone: orNull(this.phone()), attachmentIds: this.photos().map((p) => p.id),
      categoryId: k?.id ?? null, customValues: k ? customValuesOf(k.fields, this.answers()) : null,
    };
    await this.post(body);
  }

  /** The lost submit again: the same body with the same form token (the server answers the original reference). */
  async retry(): Promise<void> {
    const body = this.pending();
    if (body) await this.post(body);
  }

  private async post(body: Record<string, unknown>): Promise<void> {
    this.busy.set(true);
    try {
      const r = await this.api.post<{ referenceCode: string }>(`/public/intake/${encodeURIComponent(this.token)}/requests`, body);
      this.pending.set(null);
      this.drafts.drop(this.formKey); // a restored draft of this form never outlives the send
      this.dirty.clear(this.formKey);
      const state: SentState = { referenceCode: displayReference(r.referenceCode), notice: this.form()?.emergencyNotice ?? null, safety: body['safetyConcern'] === true };
      await this.router.navigate(['/r', this.token, 'sent'], { state });
    } catch (x) {
      await this.fail(x, body);
    } finally {
      this.busy.set(false);
    }
  }

  private async fail(x: unknown, body: Record<string, unknown>): Promise<void> {
    if (!(x instanceof ApiError)) throw x;
    if (isRetryableFailure(x)) {
      this.noAnswer.set(x.status === 0);
      this.pending.set(body);
      this.focus('fail-h');
      return;
    }
    this.pending.set(null);
    if (x.kind === 'rate-limited') {
      this.waitFor.set(waitMinutes(x));
      this.rateLimited.set(true);
      return;
    }
    const code = codeOf(x);
    if (x.kind === 'not-found') {
      this.showLoadFailure(x);
      return;
    }
    if (code === 'contact_email_required') {
      this.showErrors({ email: this.p.emailRequired });
      return;
    }
    if (code === 'form_token_invalid') {
      // expired, reused or sent too fast: a fresh form token; the entries stay
      await this.load();
      this.failure.set(this.p.staleForm);
      this.focus('fail-h');
      return;
    }
    if (code === 'category_retired') {
      this.chooseCategory('');
      await this.load();
      this.showErrors({ category: rq2.fields.categoryRetired });
      return;
    }
    const chosen = this.category();
    const answerErrs = chosen ? answerErrorsOf(x, chosen.fields) : {};
    if (Object.keys(answerErrs).length && this.showErrors({}, answerErrs)) return;
    const errs: Record<string, string> = {};
    for (const [k, msg] of Object.entries(x.fieldErrors())) errs[FIELD_OF[k] ?? k] = msg;
    const known = Object.keys(errs).filter((k) => Object.values(FIELD_OF).includes(k));
    if (known.length && this.showErrors(Object.fromEntries(known.map((k) => [k, errs[k]])))) return;
    this.failure.set(messageOf(x) || this.p.notSentBody);
    this.focus('fail-h');
  }

  private showErrors(errs: Record<string, string>, answerErrs: Record<string, string> = {}): boolean {
    this.errors.set(errs);
    this.answerErrors.set(answerErrs);
    const n = Object.keys(errs).length + Object.keys(answerErrs).length;
    this.summary.set(n === 0 ? null : n === 1 ? this.c.fixField : fmt(this.c.fixFields, { count: n }));
    this.summaryText.set([...Object.values(errs), ...Object.values(answerErrs)].join(' '));
    if (n) this.focus('sum-h');
    return n > 0;
  }

  private focus(id: string): void {
    setTimeout(() => document.getElementById(id)?.focus());
  }
}

/**
 * scr-wrq-public-confirm after sending (/r/:token/sent): the reference code (large, XXXX-XXXX), the link's emergency
 * notice and "confirm your email". The values come in the navigation state only (never browser storage); opened without
 * them (a bookmark), the page points to the email instead.
 */
@Component({
  selector: 'ww-public-sent',
  imports: [RouterLink],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: PUBLIC_STYLES,
  template: `
    <div class="ww-pub ww-phone">
      <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1></div></div>
      @if (sent(); as v) {
        <div class="ww-banner ww-banner--success" role="status"><span class="ww-banner-ico" aria-hidden="true">&#10003;</span>
          <div><h2>{{ s.haveTitle }}</h2><p>{{ s.refIntro }}</p><p class="ww-pub-ref">{{ v.referenceCode }}</p>
            @if (v.safety) { <p>{{ s.safetyBody }}</p> }</div></div>
        @if (v.notice) {
          <div class="ww-banner ww-banner--hold" role="note"><span class="ww-banner-ico" aria-hidden="true">&#9650;</span>
            <div><p class="ww-pub-notice">{{ v.notice }}</p></div></div>
        }
        <div class="ww-card"><h2>{{ s.confirmTitle }}</h2><p>{{ s.confirmBody }}</p><p class="ww-hint">{{ s.anyBrowser }}</p></div>
      } @else {
        <div class="ww-card"><p>{{ s.noState }}</p></div>
      }
      <div class="ww-actions"><a class="ww-btn" [routerLink]="['/r', token]">{{ s.another }}</a></div>
    </div>
  `,
})
export class PublicSentPage implements OnInit {
  readonly s = rq.sent;
  private readonly route = inject(ActivatedRoute);
  readonly sent = signal<SentState | null>(null);
  token = '';

  ngOnInit(): void {
    this.token = this.route.snapshot.paramMap.get('token') ?? '';
    const st = (typeof history !== 'undefined' ? history.state : null) as Partial<SentState> | null;
    if (st && typeof st.referenceCode === 'string' && st.referenceCode) {
      this.sent.set({ referenceCode: displayReference(st.referenceCode), notice: typeof st.notice === 'string' ? st.notice : null, safety: st.safety === true });
    }
  }
}

type LookupState = 'idle' | 'working' | 'done' | 'miss' | 'rate' | 'unavailable' | 'no-token';

/**
 * The emailed confirmation link (/r/confirm#t=<token>; WRQ-02, T4): the token is taken from the fragment, the address is
 * cleaned before any call, and the token is posted once. Received, held (unknown contact) and already confirmed each have
 * their own wording. A second link opened in the same tab (only the fragment changes) is handled too.
 */
@Component({
  selector: 'ww-public-confirm',
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: PUBLIC_STYLES,
  host: { '(window:hashchange)': 'start()' },
  template: `
    <div class="ww-pub ww-phone">
      <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1></div></div>
      @switch (state()) {
        @case ('working') { <div class="ww-card" role="status" aria-live="polite"><div class="ww-loading">{{ s.working }}</div></div> }
        @case ('no-token') { <div class="ww-card"><p>{{ s.noToken }}</p></div> }
        @case ('done') {
          @if (result(); as r) {
            <div class="ww-banner" [class.ww-banner--success]="r.status !== 'held' || r.alreadyConfirmed" [class.ww-banner--info]="r.status === 'held' && !r.alreadyConfirmed" role="status" id="state-h" tabindex="-1">
              <span class="ww-banner-ico" aria-hidden="true">&#10003;</span>
              <div><h2>{{ heading(r) }}</h2><p>{{ body(r) }}</p>
                <p>{{ s.reference }} <b class="ww-mono">{{ ref(r) }}</b></p></div></div>
          }
        }
        @case ('miss') {
          <div class="ww-empty" id="state-h" tabindex="-1"><h2>{{ s.missTitle }}</h2><p>{{ missText() || s.missBody }}</p></div>
        }
        @case ('rate') {
          <div class="ww-banner ww-banner--hold" role="status" id="state-h" tabindex="-1"><span class="ww-banner-ico" aria-hidden="true">&#9650;</span>
            <div><h2>{{ s.rateTitle }}</h2><p>{{ rateText() }}</p></div></div>
        }
        @case ('unavailable') {
          <div class="ww-banner ww-banner--unavailable" role="alert" id="state-h" tabindex="-1"><span class="ww-banner-ico" aria-hidden="true">&#9888;</span>
            <div><h2>{{ s.unavailableTitle }}</h2><p>{{ s.unavailableBody }}</p>
              @if (token) { <div class="ww-actions"><button type="button" class="ww-btn" (click)="post()">{{ c.tryAgain }}</button></div> }</div></div>
        }
      }
    </div>
  `,
})
export class PublicConfirmPage implements OnInit {
  readonly s = rq.confirm;
  readonly c = rq.common;
  private readonly api = inject(Api);
  private readonly location = inject(Location);
  readonly state = signal<LookupState>('idle');
  readonly result = signal<ConfirmResult | null>(null);
  readonly missText = signal('');
  readonly waitFor = signal(10);
  readonly rateText = computed(() => fmt(this.s.rateBody, { minutes: this.waitFor() }));
  /** The token of the link, in component memory only. */
  token: string | null = null;

  heading = (r: ConfirmResult) => (r.alreadyConfirmed ? this.s.againTitle : r.status === 'held' ? this.s.heldTitle : this.s.confirmedTitle);
  body = (r: ConfirmResult) => (r.alreadyConfirmed ? this.s.againBody : r.status === 'held' ? this.s.heldBody : this.s.confirmedBody);
  ref = (r: ConfirmResult) => displayReference(r.referenceCode);

  ngOnInit(): void {
    this.start();
  }

  /** Reads the fragment token (first load, or a later link opened in this tab), cleans the address and posts it. */
  start(): void {
    const hash = currentHash();
    if (!hash && this.state() !== 'idle') return; // the address clean-up itself
    this.token = takeLinkToken({ hash, pathToken: null, prefix: 't=' });
    cleanAddress(this.location, '/r/confirm');
    if (!this.token) {
      this.state.set('no-token');
      return;
    }
    void this.post();
  }

  async post(): Promise<void> {
    if (!this.token) return;
    this.state.set('working');
    this.result.set(null);
    try {
      await primeXsrf(this.api);
      this.result.set(await this.api.post<ConfirmResult>('/public/requests/confirm', { token: this.token }));
      this.state.set('done');
    } catch (x) {
      const kind = x instanceof ApiError ? x.kind : 'error';
      if (kind === 'rate-limited') {
        this.waitFor.set(waitMinutes(x));
        this.state.set('rate');
      } else if (kind === 'not-found' || kind === 'validation' || kind === 'conflict') {
        this.missText.set(messageOf(x));
        this.state.set('miss');
      } else {
        this.state.set('unavailable');
      }
    }
    setTimeout(() => document.getElementById('state-h')?.focus());
  }
}

/**
 * scr-wrq-public-status (/r/status?c=<code>#t=<token>; F29, R2a read view; R3a F45 actions, WRQ-08): the code from the
 * query and the token from the fragment are posted together; the answer holds only requester-visible fields and the page
 * shows only what the server sends: the status label, the requester-visible messages (author "You" or "Maintenance team",
 * never a staff name), the decline reason when declined, and the actions the server offers. Add information (T9 when the
 * request needs information, else a visible message) posts {code, token, body}; Withdraw asks first (T19); "Send me the
 * link again" asks for the email on the report and posts {code, email} (R3b carry-in); it always shows the same answer (a new link is emailed when the report is open; the
 * old one then stops working). Any miss shows the server's one generic sentence and never the code from the address.
 * Opened without both parts, the page asks for the emailed link and makes no call. One column at 320 px.
 */
@Component({
  selector: 'ww-public-status',
  imports: [WoDialog],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: PUBLIC_STYLES + `
    .ww-pub-msgs { list-style: none; padding: 0; margin: 0; display: grid; gap: 8px; }
    .ww-pub-msgs li { border: 1px solid var(--ww-border); border-radius: 4px; padding: 8px; min-width: 0; }
    .ww-pub-msgs p { margin: 0; white-space: pre-wrap; overflow-wrap: anywhere; }
    .ww-pub textarea { width: 100%; box-sizing: border-box; }
    .ww-pub .ww-btn { min-height: 48px; }
  `,
  host: { '(window:hashchange)': 'start()' },
  template: `
    <div class="ww-pub ww-phone">
      <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div></div>
      @switch (state()) {
        @case ('working') { <div class="ww-card" role="status" aria-live="polite"><div class="ww-loading">{{ s.working }}</div></div> }
        @case ('no-token') { <div class="ww-card"><p>{{ s.noToken }}</p></div> }
        @case ('done') {
          @if (view(); as v) {
            <div class="ww-card" id="state-h" tabindex="-1"><h2>{{ s.reference }} <span class="ww-mono">{{ ref(v) }}</span></h2>
              <p><span class="ww-chip ww-chip--info">{{ v.statusLabel }}</span></p>
              @if (v.declineReason) { <p>{{ declineLine(v) }}</p> }
              <dl class="ww-kv">
                <dt>{{ s.reported }}</dt><dd>{{ when(v.submittedAt) }}</dd>
                <dt>{{ s.where }}</dt><dd>{{ v.locationLabel }}</dd>
                <dt>{{ s.problem }}</dt><dd>{{ v.description }}</dd>
                <dt>{{ s.updated }}</dt><dd>{{ when(v.lastUpdate) }}</dd>
              </dl>
              <p class="ww-hint">{{ s.noNames }}</p></div>
            @if (messages().length) {
              <section class="ww-card" aria-labelledby="pub-msg-h"><h2 id="pub-msg-h">{{ messagesTitle() }}</h2>
                <ol class="ww-pub-msgs">
                  @for (m of messages(); track $index) {
                    <li><p><b>{{ m.author || t.reviewer }}</b> <time [attr.datetime]="m.postedAt">{{ when(m.postedAt) }}</time></p><p>{{ m.body }}</p></li>
                  }
                </ol></section>
            }
            @if (note()) { <div class="ww-banner ww-banner--success" role="status" id="pub-note" tabindex="-1"><span class="ww-banner-ico" aria-hidden="true">&#10003;</span><div><p>{{ note() }}</p></div></div> }
            @if (canReply()) {
              <form class="ww-form ww-card" [attr.data-ww-form]="replyKey" [attr.aria-label]="r3.replyLabel" novalidate (submit)="$event.preventDefault(); reply()">
                <div class="ww-field" [class.is-invalid]="!!replyError()"><label for="pub-rp">{{ r3.reply }} <span class="ww-req">{{ c3.req }}</span></label>
                  <textarea class="ww-input" id="pub-rp" name="pub-rp" rows="3" [attr.maxlength]="commentMax" [value]="replyText()" (input)="replyText.set($any($event.target).value)"
                    [attr.aria-invalid]="!!replyError()" aria-describedby="pub-rp-h pub-rp-e"></textarea>
                  <span class="ww-hint" id="pub-rp-h">{{ r3.replyHint }}</span>
                  @if (replyError()) { <span class="ww-error" id="pub-rp-e" role="alert">{{ replyError() }}</span> }</div>
                <div class="ww-formfoot"><button class="ww-btn ww-btn--primary" type="submit" [disabled]="busy()">{{ r3.send }}</button></div>
              </form>
            }
            @if (canWithdraw()) {
              <div class="ww-actions"><button type="button" class="ww-btn ww-btn--danger" [disabled]="busy()" (click)="askWithdraw()">{{ r3.withdraw }}</button></div>
            }
          }
        }
        @case ('miss') {
          <div class="ww-empty" id="state-h" tabindex="-1"><h2>{{ s.missTitle }}</h2><p>{{ missText() }}</p></div>
        }
        @case ('rate') {
          <div class="ww-banner ww-banner--hold" role="status" id="state-h" tabindex="-1"><span class="ww-banner-ico" aria-hidden="true">&#9650;</span>
            <div><h2>{{ s.rateTitle }}</h2><p>{{ rateText() }}</p></div></div>
        }
        @case ('unavailable') {
          <div class="ww-banner ww-banner--unavailable" role="alert" id="state-h" tabindex="-1"><span class="ww-banner-ico" aria-hidden="true">&#9888;</span>
            <div><h2>{{ s.unavailableTitle }}</h2><p>{{ s.unavailableBody }}</p>
              <div class="ww-actions"><button type="button" class="ww-btn" (click)="post()">{{ c.tryAgain }}</button></div></div></div>
        }
      }
      @if (state() === 'done' || (state() === 'miss' && code)) {
        <form class="ww-form ww-card" [attr.data-ww-form]="resendKey" [attr.aria-label]="r3.resend" novalidate (submit)="$event.preventDefault(); resend()">
          <p class="ww-hint" id="pub-rs-h">{{ r3.resendHint }}</p>
          <div class="ww-field" [class.is-invalid]="!!resendError()"><label for="pub-rs-mail">{{ r3.resendEmail }} <span class="ww-req">{{ c3.req }}</span></label>
            <input class="ww-input" id="pub-rs-mail" name="pub-rs-mail" type="email" autocomplete="email" inputmode="email" maxlength="254" [value]="resendEmail()"
              (input)="resendEmail.set($any($event.target).value)" [attr.aria-invalid]="resendError() ? 'true' : null"
              [attr.aria-describedby]="resendError() ? 'pub-rs-h pub-rs-e' : 'pub-rs-h'" />
            @if (resendError()) { <span class="ww-error" id="pub-rs-e" role="alert">{{ resendError() }}</span> }</div>
          <div class="ww-actions"><button type="submit" class="ww-btn" [disabled]="busy()">{{ r3.resend }}</button></div>
          @if (resendNote()) { <p role="status">{{ resendNote() }}</p> }
        </form>
      }
      @if (withdrawing()) {
        <ww-wo-dialog [heading]="r3.withdrawTitle" [intro]="r3.withdrawBody" (dismissed)="withdrawing.set(false)">
          @if (withdrawError()) { <p class="ww-error" role="alert">{{ withdrawError() }}</p> }
          <div class="ww-dialog-actions"><button class="ww-btn" type="button" (click)="withdrawing.set(false)">{{ r3.keep }}</button>
            <button class="ww-btn ww-btn--danger" type="button" [disabled]="busy()" (click)="withdraw()">{{ r3.withdrawConfirm }}</button></div>
        </ww-wo-dialog>
      }
    </div>
  `,
})
export class PublicStatusPage implements OnInit {
  readonly s = rq.status;
  readonly c = rq.common;
  readonly r3 = rq3.status;
  readonly c3 = rq3.common;
  readonly t = rq3.comments;
  readonly replyKey = WRQ_PUBLIC_REPLY_FORM;
  readonly resendKey = WRQ_PUBLIC_RESEND_FORM;
  readonly commentMax = COMMENT_MAX;
  private readonly api = inject(Api);
  private readonly location = inject(Location);
  private readonly route = inject(ActivatedRoute);
  readonly state = signal<LookupState>('idle');
  readonly view = signal<PublicStatusView | null>(null);
  readonly missText = signal('');
  readonly waitFor = signal(10);
  readonly rateText = computed(() => fmt(this.s.rateBody, { minutes: this.waitFor() }));
  readonly busy = signal(false);
  readonly replyText = signal('');
  readonly replyError = signal('');
  readonly note = signal('');
  readonly resendNote = signal('');
  /** R3b carry-in: the resend asks for the email on the report (the server matches code AND email). */
  readonly resendEmail = signal('');
  readonly resendError = signal('');
  readonly withdrawing = signal(false);
  readonly withdrawError = signal('');
  readonly messages = computed(() => [...(this.view()?.comments ?? [])].sort((a, b) => (a.postedAt ?? '').localeCompare(b.postedAt ?? '')));
  readonly messagesTitle = computed(() => fmt(this.r3.commentsTitle, { count: this.messages().length }));
  /** The server's actions decide; without a list, a report that is still open takes a reply and a withdraw. */
  readonly actions = computed(() => {
    const v = this.view();
    if (!v) return new Set<string>();
    if (Array.isArray(v.actions)) return new Set(v.actions);
    return new Set(OPEN_STATUSES.includes(v.status) && v.status !== 'held' ? ['reply', 'withdraw'] : []);
  });
  readonly canReply = computed(() => this.actions().has('reply'));
  readonly canWithdraw = computed(() => this.actions().has('withdraw'));
  code: string | null = null;
  private token: string | null = null;

  ref = (v: PublicStatusView) => displayReference(v.referenceCode);
  when = (iso: string) => shortDateTime(iso);
  declineLine = (v: PublicStatusView) => fmt(this.r3.declinedReason, { text: v.declineReason ?? '' });

  ngOnInit(): void {
    this.start();
  }

  start(): void {
    const hash = currentHash();
    if (!hash && this.state() !== 'idle') return; // the address clean-up itself
    const query = typeof window === 'undefined' ? '' : window.location.search;
    this.code = new URLSearchParams(query).get('c') ?? this.route.snapshot.queryParamMap.get('c');
    this.token = takeLinkToken({ hash, pathToken: null, prefix: 't=' });
    cleanAddress(this.location, this.code ? `/r/status?c=${encodeURIComponent(this.code)}` : '/r/status');
    if (!this.code || !this.token) {
      this.view.set(null);
      this.state.set('no-token');
      return;
    }
    void this.post();
  }

  async post(): Promise<void> {
    if (!this.code || !this.token) return;
    this.state.set('working');
    this.view.set(null);
    try {
      await primeXsrf(this.api);
      this.view.set(await this.api.post<PublicStatusView>('/public/requests/status', { code: this.code, token: this.token }));
      this.state.set('done');
    } catch (x) {
      this.missed(x);
    }
    setTimeout(() => document.getElementById('state-h')?.focus());
  }

  /** A fresh copy after a reply or a withdraw, without the working state (focus stays near the action). */
  private async refresh(): Promise<void> {
    try {
      this.view.set(await this.api.post<PublicStatusView>('/public/requests/status', { code: this.code, token: this.token }));
    } catch (x) {
      this.missed(x);
    }
  }

  private missed(x: unknown): void {
    const kind = x instanceof ApiError ? x.kind : 'error';
    if (kind === 'rate-limited') {
      this.waitFor.set(waitMinutes(x));
      this.state.set('rate');
    } else if (kind === 'not-found' || kind === 'validation') {
      // the one generic sentence, as the server words it (identical for every kind of miss)
      this.missText.set(messageOf(x));
      this.state.set('miss');
    } else {
      this.state.set('unavailable');
    }
  }

  async reply(): Promise<void> {
    const body = this.replyText().trim();
    this.note.set('');
    if (!body) {
      this.replyError.set(this.r3.replyRequired);
      setTimeout(() => document.getElementById('pub-rp')?.focus());
      return;
    }
    if (body.length > COMMENT_MAX) {
      this.replyError.set(this.r3.replyLong);
      return;
    }
    if (this.busy()) return;
    this.busy.set(true);
    this.replyError.set('');
    try {
      await this.api.post('/public/requests/status/reply', { code: this.code, token: this.token, body });
      this.replyText.set('');
      this.note.set(this.r3.replied);
      await this.refresh();
      setTimeout(() => document.getElementById('pub-note')?.focus());
    } catch (x) {
      const kind = x instanceof ApiError ? x.kind : 'error';
      if (kind === 'rate-limited') this.replyError.set(this.r3.replyRate);
      else if (kind === 'not-found') this.missed(x);
      else this.replyError.set((x instanceof ApiError && Object.values(x.fieldErrors())[0]) || this.r3.notSent);
    } finally {
      this.busy.set(false);
    }
  }

  askWithdraw(): void {
    this.withdrawError.set('');
    this.withdrawing.set(true);
  }

  async withdraw(): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    try {
      await this.api.post('/public/requests/status/withdraw', { code: this.code, token: this.token });
      this.withdrawing.set(false);
      this.note.set(this.r3.withdrawn);
      await this.refresh();
      setTimeout(() => document.getElementById('pub-note')?.focus());
    } catch (x) {
      if (x instanceof ApiError && x.kind === 'not-found') {
        this.withdrawing.set(false);
        this.missed(x);
      } else {
        this.withdrawError.set(messageOf(x) || this.r3.notSent);
      }
    } finally {
      this.busy.set(false);
    }
  }

  /** Always the same answer (F40: 202 for every input); a 429 says to wait. */
  async resend(): Promise<void> {
    if (!this.code || this.busy()) return;
    const email = this.resendEmail().trim();
    this.resendError.set(!email ? this.r3.resendEmailRequired : !looksLikeEmail(email) ? this.r3.resendEmailInvalid : '');
    if (this.resendError()) {
      this.resendNote.set('');
      setTimeout(() => document.getElementById('pub-rs-mail')?.focus());
      return;
    }
    this.busy.set(true);
    try {
      await primeXsrf(this.api);
      await this.api.post('/public/requests/status/resend', { code: this.code, email });
      this.resendNote.set(this.r3.resent);
    } catch (x) {
      this.resendNote.set(x instanceof ApiError && x.kind === 'rate-limited' ? this.r3.resendRate : this.r3.resent);
    } finally {
      this.busy.set(false);
    }
  }
}
