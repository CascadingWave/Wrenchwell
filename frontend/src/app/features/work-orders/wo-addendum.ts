import { ChangeDetectionStrategy, ChangeDetectorRef, Component, OnInit, computed, inject, signal } from '@angular/core';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { tec } from '../../core/strings/technician';
import { wo } from '../../core/strings/work-orders';
import { w6 } from '../../core/strings/work-orders-r6a';
import { w6b } from '../../core/strings/work-orders-r6b';
import { DirtyTracker } from '../../shell/dirty';
import { Toast } from '../../shell/toast';
import { StateBanner } from '../../shell/ui';
import { OrderSteps } from '../checklists/models';
import { CreateAttempt, isRetryableFailure } from './client-id';
import { WoDialog } from './dialog';
import { WOM_ADDENDUM_FORM, WOM_CORRECTION_DECLINE_FORM, WOM_REOPEN_FORM } from './form-keys';
import { WorkOrderView, problemCode, problemDetail, siteTime, statusText } from './models';
import { TimeEntryView, hoursText, itemsOf, timeViewOf } from './models-r5a';
import {
  ADDENDA_HEADING, ADDENDUM_FIELDS, AddendumView, CorrectionRequestView, REGULATED_ADDENDA_ONLY, ReopenContext, TARGET_KINDS, addendumBody, addendumLine, reopenBody,
  reopenContext, reopenNow, targetKindText, windowText,
} from './models-r6b';
import { OpApi } from './op-api';
import { SigDialog, SignatureFactors } from './sig-dialog';

type Mode = 'addendum' | 'reopen';
/** Kinds whose correction is a value (shown beside the recorded one); the others are corrected in words, a file, or both. */
const VALUE_KINDS = ['field', 'time_entry', 'step', 'cost'];
/** Kinds that name one record of the order. */
const TARGETED = ['time_entry', 'step', 'attachment'];

interface Target { id: string; label: string; value: string | null }

/**
 * scr-wom-closeout, addendum and reopen modes (Closeout spec 6.3 SL2-SL5, 9.2 and 13; contract F105-F108, F112; rulings F115, F117).
 * One lazy component at /work-orders/:id/addendum and /work-orders/:id/reopen (the mode is the last segment of the path).
 * Addendum mode (work_orders.correct): the existing addenda list; Reason (required); What is corrected; which record or field; the
 * recorded value read-only (shown only - the server reads the old value from the record, H1); the new value or the correction in
 * words; a photo or file (stored as the addendum's attachment after the addendum is saved, WOM-23 AC3); a cost impact note (the frozen
 * cost is never changed); the signature when the server's policy asks for one (the signature dialog collects it and the save is sent
 * again); Save addendum. With ?request=<id> the addendum files that correction request (SL4) and starts from its values. The open
 * correction requests are listed with File addendum and Decline. Reopen mode (work_orders.reopen): the days left in the window, the
 * notice that signatures become superseded and posted cost stays, Reason and Reopen; a sealed regulated record shows "Regulated
 * records take addenda only" with Reopen disabled and Add addendum offered. Cancel clears the form's unsaved key and goes back.
 */
@Component({
  selector: 'ww-wo-addendum',
  imports: [RouterLink, StateBanner, WoDialog, SigDialog],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`
    :host{display:block;min-width:0;max-width:760px}
    h1,p,li,dd,dt{overflow-wrap:anywhere}
    .ww-ad-list{list-style:none;margin:0;padding:0}
    .ww-ad-list>li{border-top:1px solid var(--ww-border);padding:var(--ww-s2) 0;min-width:0}
    .ww-ad-list>li:first-child{border-top:0}
    .ww-ad-list p{margin:var(--ww-s1) 0 0}
    .ww-ad-pair{display:grid;grid-template-columns:repeat(auto-fit,minmax(120px,1fr));gap:var(--ww-s2);margin:var(--ww-s1) 0 0}
    .ww-ad-pair dt{font-weight:600}
    .ww-ad-pair dd{margin:0}
    .ww-actions{flex-wrap:wrap}
    input[readonly]{background:var(--ww-surface-2, transparent)}
  `],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/work-orders">{{ wl }}</a></li>
      <li>@if (w(); as v) { <a [routerLink]="['/work-orders', v.id]">{{ v.number }}</a> }</li><li aria-current="page">{{ mode() === 'reopen' ? r.crumb : a.crumb }}</li></ol></nav>
    @if (loadError(); as e) {
      <h1 id="page-h" tabindex="-1">{{ mode() === 'reopen' ? r.loadTitle : a.loadTitle }}</h1>
      <ww-state [error]="e" [what]="a.what2" (retry)="load()" />
    } @else if (w(); as v) {
      @if (mode() === 'addendum') {
        <h1 id="page-h" tabindex="-1">{{ title(a.title, v) }}</h1>
        <p class="ww-sub">{{ a.intro }}</p>
        @if (v.status !== 'closed') {
          <div class="ww-banner ww-banner--hold" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9432;</span>
            <div><h2>{{ a.notClosed }}</h2><p>{{ statusLine(a.notClosedBody, v) }}</p>
              <div class="ww-actions"><a class="ww-btn" [routerLink]="['/work-orders', v.id]">{{ a.back }}</a></div></div></div>
        } @else {
          <section class="ww-card" aria-labelledby="ad-list-h">
            <h2 id="ad-list-h">{{ addendaHeading }}</h2>
            @if (addenda().length) {
              <ol class="ww-ad-list">@for (x of addenda(); track x.id) { <li><p>{{ line(x) }}</p></li> }</ol>
            } @else { <p class="ww-muted">{{ s.addenda.none }}</p> }
          </section>

          @if (!canCorrect) {
            <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
              <div><h2>{{ a.denied }}</h2><p>{{ a.deniedBody }}</p></div></div>
          } @else {
            <form class="ww-form ww-card" [attr.data-ww-form]="addKey" [attr.aria-label]="a.form" (submit)="$event.preventDefault(); save()" novalidate>
              @if (filing(); as cr) {
                <div class="ww-banner ww-banner--info" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9432;</span>
                  <div><h2>{{ filingTitle(cr) }}</h2><p>{{ filingBody(cr) }}</p>
                    @if (cr.valuesHidden) { <p class="ww-muted">{{ s.requests.hidden }}</p> }
                    @else if (cr.requestedValue || cr.originalValue) {
                      <dl class="ww-ad-pair"><div><dt>{{ s.requests.requested }}</dt><dd>{{ cr.requestedValue || c.dash }}</dd></div>
                        <div><dt>{{ s.requests.original }}</dt><dd>{{ cr.originalValue || c.dash }}</dd></div></dl>
                    }</div></div>
              }
              @if (banner(); as b) {
                <div class="ww-banner ww-banner--error" role="alert" id="ad-banner" tabindex="-1"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
                  <div><h2>{{ b.title }}</h2><p>{{ b.body }}</p>
                    @if (b.retry) { <div class="ww-actions"><button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ w6retry }}</button></div> }</div></div>
              }
              @let e = errors();
              <div class="ww-field" [class.is-invalid]="!!e['reason']"><label for="ad-reason">{{ a.reason }} <span class="ww-req">{{ c.req }}</span></label>
                <textarea class="ww-input ww-textarea" id="ad-reason" name="ad-reason" rows="3" maxlength="1000" [value]="reason()" (input)="reason.set($any($event.target).value); edited()"
                  [attr.aria-invalid]="!!e['reason']" [attr.aria-describedby]="e['reason'] ? 'ad-reason-e' : null"></textarea>
                @if (e['reason']) { <span class="ww-error" id="ad-reason-e">{{ e['reason'] }}</span> }</div>
              <div class="ww-field" [class.is-invalid]="!!e['targetKind']"><label for="ad-kind">{{ a.what }} <span class="ww-req">{{ c.req }}</span></label>
                <select class="ww-select" id="ad-kind" name="ad-kind" (change)="setKind($any($event.target).value)" [attr.aria-invalid]="!!e['targetKind']"
                  [attr.aria-describedby]="e['targetKind'] ? 'ad-kind-e' : null">
                  <option value="" [selected]="!kind()">{{ a.chooseWhat }}</option>
                  @for (k of kinds; track k) { <option [value]="k" [selected]="k === kind()">{{ kindText(k) }}</option> }
                </select>
                @if (e['targetKind']) { <span class="ww-error" id="ad-kind-e">{{ e['targetKind'] }}</span> }</div>
              @if (kind() === 'field') {
                <div class="ww-field" [class.is-invalid]="!!e['fieldName']"><label for="ad-field">{{ a.field }} <span class="ww-req">{{ c.req }}</span></label>
                  <select class="ww-select" id="ad-field" name="ad-field" (change)="fieldName.set($any($event.target).value); edited()" [attr.aria-invalid]="!!e['fieldName']"
                    [attr.aria-describedby]="e['fieldName'] ? 'ad-field-e' : null">
                    <option value="" [selected]="!fieldName()">{{ a.chooseField }}</option>
                    @for (f of fields; track f) { <option [value]="f" [selected]="f === fieldName()">{{ fieldText(f) }}</option> }
                  </select>
                  @if (e['fieldName']) { <span class="ww-error" id="ad-field-e">{{ e['fieldName'] }}</span> }</div>
              }
              @if (targeted()) {
                <div class="ww-field" [class.is-invalid]="!!e['targetId']"><label for="ad-target">{{ a.target }} <span class="ww-req">{{ kind() === 'attachment' ? c.opt : c.req }}</span></label>
                  <select class="ww-select" id="ad-target" name="ad-target" (change)="targetId.set($any($event.target).value); edited()" [attr.aria-invalid]="!!e['targetId']"
                    [attr.aria-describedby]="e['targetId'] ? 'ad-target-e' : null">
                    <option value="" [selected]="!targetId()">{{ a.chooseTarget }}</option>
                    @for (t of targets(); track t.id) { <option [value]="t.id" [selected]="t.id === targetId()">{{ t.label }}</option> }
                  </select>
                  @if (e['targetId']) { <span class="ww-error" id="ad-target-e">{{ e['targetId'] }}</span> }</div>
              }
              @if (oldValue() !== null) {
                <div class="ww-field"><label for="ad-old">{{ a.oldValue }}</label>
                  <input class="ww-input" id="ad-old" name="ad-old" type="text" readonly [value]="oldValue() || a.oldNone" /></div>
              }
              @if (valueKind()) {
                <div class="ww-field" [class.is-invalid]="!!e['newValue']"><label for="ad-new">{{ a.newValue }} <span class="ww-req">{{ c.opt }}</span></label>
                  <input class="ww-input" id="ad-new" name="ad-new" type="text" maxlength="1000" [value]="newValue()" (input)="newValue.set($any($event.target).value); edited()"
                    [attr.aria-invalid]="!!e['newValue']" [attr.aria-describedby]="e['newValue'] ? 'ad-new-e' : null" />
                  @if (e['newValue']) { <span class="ww-error" id="ad-new-e">{{ e['newValue'] }}</span> }</div>
              }
              <div class="ww-field" [class.is-invalid]="!!e['body']"><label for="ad-text">{{ a.text }} <span class="ww-req">{{ c.opt }}</span></label>
                <textarea class="ww-input ww-textarea" id="ad-text" name="ad-text" rows="3" maxlength="4000" [value]="text()" (input)="text.set($any($event.target).value); edited()"
                  [attr.aria-invalid]="!!e['body']" [attr.aria-describedby]="e['body'] ? 'ad-text-h ad-text-e' : 'ad-text-h'"></textarea>
                <span class="ww-hint" id="ad-text-h">{{ a.textHint }}</span>
                @if (e['body']) { <span class="ww-error" id="ad-text-e">{{ e['body'] }}</span> }</div>
              <div class="ww-field" [class.is-invalid]="!!e['file']"><label for="ad-file">{{ a.file }} <span class="ww-req">{{ c.opt }}</span></label>
                <input class="ww-input" id="ad-file" name="ad-file" type="file" (change)="pickFile($event)" aria-describedby="ad-file-h" />
                <span class="ww-hint" id="ad-file-h">{{ a.fileHint }}</span>
                @if (e['file']) { <span class="ww-error" role="alert">{{ e['file'] }}</span> }</div>
              <div class="ww-field" [class.is-invalid]="!!e['costImpactNote']"><label for="ad-cost">{{ a.costNote }} <span class="ww-req">{{ c.opt }}</span></label>
                <textarea class="ww-input ww-textarea" id="ad-cost" name="ad-cost" rows="2" maxlength="1000" [value]="costNote()" (input)="costNote.set($any($event.target).value); edited()"
                  aria-describedby="ad-cost-h"></textarea>
                <span class="ww-hint" id="ad-cost-h">{{ a.costHint }}</span></div>
              @if (signNeeded()) { <p class="ww-hint">{{ a.signNeeded }}</p> }
              <div class="ww-formfoot">
                <button class="ww-btn ww-btn--primary" type="submit" [disabled]="busy()">{{ a.save }}</button>
                <button class="ww-btn" type="button" (click)="cancel()">{{ a.cancel }}</button>
              </div>
            </form>

            @if (openRequests().length) {
              <section class="ww-card" aria-labelledby="ad-cr-h">
                <h2 id="ad-cr-h">{{ a.openRequests }}</h2>
                <ul class="ww-ad-list">
                  @for (cr of openRequests(); track cr.id) {
                    <li><p>{{ askedLine(cr) }}</p><p [id]="'ad-cr-' + cr.id">{{ reasonLine(cr) }}</p>
                      @if (cr.valuesHidden) { <p class="ww-muted">{{ s.requests.hidden }}</p> }
                      @else if (cr.requestedValue || cr.originalValue) {
                        <dl class="ww-ad-pair"><div><dt>{{ s.requests.requested }}</dt><dd>{{ cr.requestedValue || c.dash }}</dd></div>
                          <div><dt>{{ s.requests.original }}</dt><dd>{{ cr.originalValue || c.dash }}</dd></div></dl>
                      }
                      <div class="ww-actions">
                        <button type="button" class="ww-btn" [attr.aria-describedby]="'ad-cr-' + cr.id" (click)="startFiling(cr)">{{ s.requests.file }}</button>
                        <button type="button" class="ww-btn" [attr.aria-describedby]="'ad-cr-' + cr.id" (click)="openDecline(cr)">{{ s.requests.decline }}</button>
                      </div></li>
                  }
                </ul>
              </section>
            }
          }
        }
      } @else {
        <h1 id="page-h" tabindex="-1">{{ title(r.title, v) }}</h1>
        @let st = reopen();
        @if (st.mode === 'regulated') {
          <div class="ww-banner ww-banner--locked" role="status"><span class="ww-banner-ico" aria-hidden="true">&#128274;</span>
            <div><h2>{{ regulatedText }}</h2><p>{{ r.regulatedBody }}</p>
              @if (canCorrect) { <div class="ww-actions"><a class="ww-btn ww-btn--primary" [routerLink]="['/work-orders', v.id, 'addendum']">{{ r.addAddendum }}</a></div> }</div></div>
        } @else if (st.mode === 'expired') {
          <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
            <div><h2>{{ r.expiredTitle }}</h2><p>{{ dateLine(r.expiredBody, st.lastAllowed) }}</p>
              @if (canCorrect) { <div class="ww-actions"><a class="ww-btn" [routerLink]="['/work-orders', v.id, 'addendum']">{{ r.addAddendum }}</a></div> }</div></div>
        } @else if (st.mode === 'denied') {
          <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
            <div><h2>{{ r.deniedTitle }}</h2><p>{{ r.deniedBody }}</p></div></div>
        } @else if (st.mode === 'not_closed') {
          <div class="ww-banner ww-banner--hold" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9432;</span>
            <div><h2>{{ r.notClosedTitle }}</h2><p>{{ statusLine(r.notClosedBody, v) }}</p></div></div>
        } @else {
          <div class="ww-banner ww-banner--locked" role="status"><span class="ww-banner-ico" aria-hidden="true">&#128274;</span>
            <div><h2>{{ closedLine() }}</h2><p>{{ windowLine(st.daysLeft, st.lastAllowed) || r.windowUnknown }}</p></div></div>
        }
        <form class="ww-form ww-card" [attr.data-ww-form]="reopenKey" [attr.aria-label]="r.form" (submit)="$event.preventDefault(); doReopen()" novalidate>
          @if (banner(); as b) {
            <div class="ww-banner ww-banner--error" role="alert" id="ad-banner" tabindex="-1"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
              <div><h2>{{ b.title }}</h2><p>{{ b.body }}</p></div></div>
          }
          <p>{{ r.notice }}</p>
          @let e = errors();
          <div class="ww-field" [class.is-invalid]="!!e['reason']"><label for="ro-reason">{{ r.reason }} <span class="ww-req">{{ c.req }}</span></label>
            <textarea class="ww-input ww-textarea" id="ro-reason" name="ro-reason" rows="3" maxlength="1000" [value]="reason()" (input)="reason.set($any($event.target).value)"
              [disabled]="st.mode !== 'allowed'" [attr.aria-invalid]="!!e['reason']" [attr.aria-describedby]="e['reason'] ? 'ro-reason-e' : null"></textarea>
            @if (e['reason']) { <span class="ww-error" id="ro-reason-e">{{ e['reason'] }}</span> }</div>
          <div class="ww-formfoot">
            <button class="ww-btn ww-btn--primary" type="submit" [disabled]="busy() || st.mode !== 'allowed'">{{ r.save }}</button>
            <button class="ww-btn" type="button" (click)="cancel()">{{ r.cancel }}</button>
          </div>
        </form>
      }

      @if (declining(); as cr) {
        <ww-wo-dialog [heading]="s.requests.declineTitle" [intro]="s.requests.declineIntro" (dismissed)="closeDecline()">
          <form class="ww-form" [attr.data-ww-form]="declineKey" (submit)="$event.preventDefault(); decline(cr)" novalidate>
            @if (dlgFailure(); as f) { <p class="ww-error" role="alert">{{ f }}</p> }
            <div class="ww-field" [class.is-invalid]="!!dlgError()"><label for="ad-dr">{{ s.requests.declineReason }} <span class="ww-req">{{ c.req }}</span></label>
              <textarea class="ww-input ww-textarea" id="ad-dr" name="ad-dr" rows="3" maxlength="1000" [value]="declineReason()" (input)="declineReason.set($any($event.target).value)"
                [attr.aria-invalid]="!!dlgError()" aria-describedby="ad-dr-e"></textarea>
              @if (dlgError(); as de) { <span class="ww-error" id="ad-dr-e">{{ de }}</span> }</div>
            <div class="ww-dialog-actions"><button type="button" class="ww-btn" (click)="closeDecline()">{{ c.cancel }}</button>
              <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ s.requests.declineSave }}</button></div>
          </form>
        </ww-wo-dialog>
      }
      @if (sigOpen()) {
        <ww-sig-dialog subjectType="work_order_addendum" [subjectId]="v.id" [what]="v.number" [zone]="v.siteTimeZone" [collect]="true"
          (collected)="signed($event)" (closed)="sigOpen.set(false)" />
      }
    } @else {
      <div class="ww-card" role="status" aria-live="polite"><div class="ww-progress"><i></i></div><div class="ww-loading">{{ c.loading }}</div></div>
    }
  `,
})
export class WorkOrderAddendumPage implements OnInit {
  readonly s = w6b;
  readonly a = w6b.addendum;
  readonly r = w6b.reopen;
  readonly c = tec.common;
  readonly wl = wo.list.title;
  readonly w6retry = w6.retry;
  readonly addKey = WOM_ADDENDUM_FORM;
  readonly reopenKey = WOM_REOPEN_FORM;
  readonly declineKey = WOM_CORRECTION_DECLINE_FORM;
  readonly addendaHeading = ADDENDA_HEADING;
  readonly regulatedText = REGULATED_ADDENDA_ONLY;
  readonly kinds = TARGET_KINDS;
  readonly fields = ADDENDUM_FIELDS;
  private readonly api = inject(Api);
  private readonly op = inject(OpApi);
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly session = inject(Session);
  private readonly dirty = inject(DirtyTracker);
  private readonly toast = inject(Toast);
  private readonly cdr = inject(ChangeDetectorRef);
  readonly canCorrect = this.session.can('work_orders.correct');

  private id = '';
  readonly mode = signal<Mode>('addendum');
  readonly w = signal<WorkOrderView | null>(null);
  readonly loadError = signal<ApiError | null>(null);
  readonly addenda = signal<AddendumView[]>([]);
  readonly requests = signal<CorrectionRequestView[]>([]);
  readonly filing = signal<CorrectionRequestView | null>(null);
  private readonly ctx = signal<ReopenContext | null>(null);
  private readonly refusedRegulated = signal(false);
  private readonly refusedUntil = signal<string | null>(null);

  readonly reason = signal('');
  readonly kind = signal('');
  readonly fieldName = signal('');
  readonly targetId = signal('');
  readonly newValue = signal('');
  readonly text = signal('');
  readonly costNote = signal('');
  readonly file = signal<File | null>(null);
  readonly targets = signal<Target[]>([]);
  readonly errors = signal<Record<string, string>>({});
  readonly banner = signal<{ title: string; body: string; retry: boolean } | null>(null);
  readonly busy = signal(false);
  readonly signNeeded = signal(false);
  readonly sigOpen = signal(false);
  private readonly attempt = new CreateAttempt();
  private readonly fileAttempt = new CreateAttempt();
  /** An addendum saved whose file is still to attach (a retry attaches the file only, never a second addendum). */
  private savedAddendum: string | null = null;

  readonly declining = signal<CorrectionRequestView | null>(null);
  readonly declineReason = signal('');
  readonly dlgError = signal<string | null>(null);
  readonly dlgFailure = signal<string | null>(null);

  readonly targeted = computed(() => TARGETED.includes(this.kind()));
  readonly valueKind = computed(() => VALUE_KINDS.includes(this.kind()));
  readonly openRequests = computed(() => this.requests().filter((x) => x.status === 'requested' && x.id !== this.filing()?.id));
  /** The recorded value, shown read-only (the server stores its own reading of it). */
  readonly oldValue = computed<string | null>(() => {
    const v = this.w();
    if (!v) return null;
    if (this.kind() === 'field' && this.fieldName()) return this.fieldValue(v, this.fieldName());
    if (this.kind() === 'time_entry' || this.kind() === 'step') {
      const t = this.targets().find((x) => x.id === this.targetId());
      return t ? (t.value ?? '') : null;
    }
    return null;
  });
  readonly reopen = computed(() => {
    const v = this.w();
    const x = this.ctx();
    if (!v) return { mode: 'not_closed' as const, daysLeft: 0, lastAllowed: null, reason: null };
    if (this.refusedRegulated()) return { mode: 'regulated' as const, daysLeft: 0, lastAllowed: null, reason: REGULATED_ADDENDA_ONLY };
    if (this.refusedUntil() !== null) return { mode: 'expired' as const, daysLeft: 0, lastAllowed: this.refusedUntil() || null, reason: null };
    return reopenNow(v.status, x, this.session.can('work_orders.reopen'), new Date());
  });

  title = (t: string, v: WorkOrderView) => fmt(t, { number: v.number });
  statusLine = (t: string, v: WorkOrderView) => fmt(t, { status: statusText(v.status, v.statusLabel) });
  line = (x: AddendumView) => addendumLine(x);
  kindText = (k: string) => targetKindText(k);
  fieldText = (f: string) => this.a.fields[f] ?? f;
  when = (iso: string | null | undefined) => siteTime(iso ?? null, this.w()?.siteTimeZone ?? 'UTC');
  askedLine = (x: CorrectionRequestView) => fmt(this.s.requests.requestedBy, { who: x.requestedByName ?? '', date: this.when(x.recordedAt ?? x.createdAt) });
  reasonLine = (x: CorrectionRequestView) => fmt(this.s.requests.reason, { reason: x.reason });
  filingTitle = (x: CorrectionRequestView) => fmt(this.a.filing, { who: x.requestedByName ?? '' });
  filingBody = (x: CorrectionRequestView) => fmt(this.a.filingBody, { reason: x.reason });
  dateLine = (t: string, date: string | null) => fmt(t, { date: date ?? '' });
  windowLine = (days: number, last: string | null) => windowText(days, last, this.r);
  closedLine = () => {
    const at = this.ctx()?.lastClosedAt;
    return at ? fmt(this.r.closedOn, { date: this.when(at).slice(0, 10) }) : this.s.sealed.title.replace('{number}', this.w()?.number ?? '');
  };

  ngOnInit(): void {
    this.route.paramMap.subscribe((p) => {
      this.id = p.get('id') ?? '';
      const last = this.route.snapshot.url[this.route.snapshot.url.length - 1]?.path;
      this.mode.set(last === 'reopen' ? 'reopen' : 'addendum');
      void this.load(true);
    });
  }

  async load(focus = false): Promise<void> {
    this.loadError.set(null);
    try {
      const v = await this.api.get<WorkOrderView>(`/work-orders/${this.id}`);
      if (this.mode() === 'reopen') {
        this.ctx.set(v.status === 'closed' ? await reopenContext(this.api, v, this.session.can('work_orders.administer')) : null);
      } else {
        await this.loadLists(v);
      }
      this.w.set(v);
      if (focus) setTimeout(() => document.getElementById('page-h')?.focus());
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.loadError.set(x);
    }
  }

  private async loadLists(v: WorkOrderView): Promise<void> {
    const base = `/work-orders/${v.id}`;
    const [ad, cr] = await Promise.all([
      this.api.get<unknown>(`${base}/addenda`).catch(() => []),
      this.api.get<unknown>(`${base}/correction-requests`).catch(() => []),
    ]);
    this.addenda.set(itemsOf<AddendumView>(ad).sort((x, y) => x.seq - y.seq));
    this.requests.set(itemsOf<CorrectionRequestView>(cr));
    const want = this.route.snapshot.queryParamMap.get('request');
    const req = want ? this.requests().find((x) => x.id === want && x.status === 'requested') ?? null : null;
    if (req && this.filing()?.id !== req.id) this.applyRequest(req);
  }

  // ------------------------------------------------------------------------------------------ the form

  edited(): void {
    this.attempt.reset();
  }

  setKind(k: string): void {
    this.kind.set(k);
    this.targetId.set('');
    this.fieldName.set('');
    this.edited();
    void this.loadTargets(k);
  }

  pickFile(e: Event): void {
    const f = (e.target as HTMLInputElement).files?.[0] ?? null;
    this.file.set(f);
    this.fileAttempt.reset();
  }

  private fieldValue(v: WorkOrderView, f: string): string {
    const x = v as unknown as Record<string, unknown>;
    if (f === 'priority') return v.priorityLabel ?? '';
    if (f === 'location') return v.locationPath || v.locationName || '';
    const val = x[f];
    return val === null || val === undefined ? '' : String(val);
  }

  /** The records a targeted kind may name (time entries, steps, files of the order). */
  private async loadTargets(k: string): Promise<void> {
    this.targets.set([]);
    const base = `/work-orders/${this.id}`;
    try {
      if (k === 'time_entry') {
        const t = timeViewOf(await this.api.get<unknown>(`${base}/time`));
        this.targets.set((t.entries ?? []).filter((e: TimeEntryView) => e.state !== 'running').map((e: TimeEntryView) => ({
          id: e.id, label: `${e.userName ?? ''} ${this.when(e.occurredAt ?? e.startedAt ?? null).slice(0, 10)} ${hoursText(e.hours)}`.trim(),
          value: e.hours === null || e.hours === undefined ? null : String(e.hours),
        })));
      } else if (k === 'step') {
        const st = await this.api.get<OrderSteps>(`${base}/steps`);
        this.targets.set((st.groups ?? []).flatMap((g) => g.steps ?? []).map((x) => ({
          id: x.id, label: `${x.sequence}. ${x.label}`,
          value: x.valueText ?? (x.valueNumber !== null && x.valueNumber !== undefined ? `${x.valueNumber}${x.unit ? ' ' + x.unit : ''}` : x.choiceValue ?? x.result ?? null),
        })));
      } else if (k === 'attachment') {
        const files = itemsOf<{ id: string; fileName?: string | null; label?: string | null; addendumId?: string | null }>(await this.api.get<unknown>(`${base}/attachments`))
          .filter((f) => !f.addendumId); // an addendum's file belongs to its addendum, not the sealed record
        this.targets.set(files.map((f) => ({ id: f.id, label: f.fileName || f.label || f.id, value: f.fileName ?? null })));
      }
    } catch {
      this.targets.set([]);
    }
    const want = this.filing()?.targetId;
    if (want && this.targets().some((t) => t.id === want)) this.targetId.set(want);
  }

  private applyRequest(req: CorrectionRequestView): void {
    this.filing.set(req);
    this.kind.set(req.targetKind && (TARGET_KINDS as readonly string[]).includes(req.targetKind) ? req.targetKind : 'other');
    this.targetId.set(req.targetId ?? '');
    this.newValue.set(req.requestedValue ?? '');
    this.text.set(req.requestedValue ? '' : req.reason);
    this.errors.set({});
    this.edited();
    void this.loadTargets(this.kind());
  }

  startFiling(req: CorrectionRequestView): void {
    void this.router.navigate([], { relativeTo: this.route, queryParams: { request: req.id }, replaceUrl: true });
    this.applyRequest(req);
    setTimeout(() => document.getElementById('ad-reason')?.focus());
  }

  private check(): Record<string, string> {
    const e: Record<string, string> = {};
    if (!this.reason().trim()) e['reason'] = this.a.reasonRequired;
    if (!this.kind()) e['targetKind'] = this.a.whatRequired;
    if (this.kind() === 'field' && !this.fieldName()) e['fieldName'] = this.a.fieldRequired;
    if ((this.kind() === 'time_entry' || this.kind() === 'step') && !this.targetId()) e['targetId'] = this.a.targetRequired;
    // the server needs the value or the words with the addendum itself (its file is attached after the addendum is saved)
    if (this.kind() && !(this.valueKind() && this.newValue().trim()) && !this.text().trim()) e['body'] = this.a.changeRequired;
    return e;
  }

  save(signature: Record<string, unknown> | null = null): void {
    if (this.busy()) return;
    this.banner.set(null);
    if (this.savedAddendum) {
      void this.attach(this.savedAddendum);
      return;
    }
    const e = this.check();
    this.errors.set(e);
    if (Object.keys(e).length) {
      const first = ['reason', 'targetKind', 'fieldName', 'targetId', 'body'].find((k) => e[k]);
      const ids: Record<string, string> = { reason: 'ad-reason', targetKind: 'ad-kind', fieldName: 'ad-field', targetId: 'ad-target', body: 'ad-text' };
      setTimeout(() => document.getElementById(ids[first ?? 'reason'])?.focus());
      return;
    }
    void this.post(signature);
  }

  signed(f: SignatureFactors): void {
    this.sigOpen.set(false);
    this.save({ ...f, meaning: f.meaning });
  }

  private async post(signature: Record<string, unknown> | null): Promise<void> {
    const v = this.w();
    if (!v) return;
    this.busy.set(true);
    const req = this.filing();
    const body = addendumBody({ reason: this.reason(), targetKind: this.kind(), targetId: this.targetId() || null, fieldName: this.kind() === 'field' ? this.fieldName() : '',
      newValue: this.valueKind() ? this.newValue() : '', body: this.text(), costImpactNote: this.costNote() }, req?.id ?? null);
    body.signature = signature;
    try {
      let saved: Partial<AddendumView> & { addendumId?: string | null };
      if (req) {
        const { correctionRequestId: _ignored, ...rest } = body;
        void _ignored;
        saved = await this.op.post(`/work-orders/${v.id}/correction-requests/${req.id}/file`, rest, this.attempt.current());
      } else {
        saved = await this.op.post(`/work-orders/${v.id}/addenda`, body, this.attempt.current());
      }
      this.attempt.reset();
      const addendumId = saved?.addendumId ?? (req ? null : saved?.id) ?? saved?.id ?? null;
      if (this.file() && addendumId) {
        this.savedAddendum = addendumId;
        if (!(await this.attach(addendumId))) return;
      }
      this.done(v, saved?.seq ?? null);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.refused(x);
    } finally {
      this.busy.set(false);
    }
  }

  /** The addendum's file (WOM-23 AC3): POST .../addenda/{addendumId}/attachments; a failure keeps the saved addendum and offers Retry. */
  private async attach(addendumId: string): Promise<boolean> {
    const v = this.w();
    const f = this.file();
    if (!v || !f) return true;
    try {
      await this.op.uploadWith(`/work-orders/${v.id}/addenda/${addendumId}/attachments`, f, { label: f.type.startsWith('image/') ? 'after' : 'none' }, this.fileAttempt.current());
      this.fileAttempt.reset();
      this.savedAddendum = null;
      return true;
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      if (!isRetryableFailure(x)) this.fileAttempt.reset();
      this.banner.set({ title: this.a.refused, body: fmt(this.a.fileFailed, { detail: isRetryableFailure(x) ? this.s.notSent : problemDetail(x) || this.c.refused }), retry: true });
      setTimeout(() => document.getElementById('ad-banner')?.focus());
      return false;
    }
  }

  private done(v: WorkOrderView, seq: number | null): void {
    this.clearForm();
    this.toast.show(seq ? fmt(this.a.saved, { seq, number: v.number }) : fmt(this.a.savedNoSeq, { number: v.number }));
    void this.router.navigate(['/work-orders', v.id]);
  }

  private refused(x: ApiError): void {
    if (isRetryableFailure(x)) {
      this.banner.set({ title: this.s.notSent, body: this.c.notSavedBody, retry: true });
      setTimeout(() => document.getElementById('ad-banner')?.focus());
      return;
    }
    this.attempt.reset();
    const code = problemCode(x);
    if (code === 'signature_required' || x.fieldErrors()['signature']) {
      this.signNeeded.set(true);
      this.sigOpen.set(true);
      this.cdr.detectChanges();
      return;
    }
    const fe = x.fieldErrors();
    if (Object.keys(fe).length) {
      const e: Record<string, string> = {};
      for (const [k, m] of Object.entries(fe)) e[k.charAt(0).toLowerCase() + k.slice(1)] = m;
      this.errors.set(e);
    }
    this.banner.set({ title: x.status === 403 ? this.a.denied : this.a.refused, body: problemDetail(x) || Object.values(fe)[0] || this.c.refused, retry: false });
    setTimeout(() => document.getElementById('ad-banner')?.focus());
    if (x.status === 409 || x.status === 412) void this.load();
  }

  private clearForm(): void {
    this.dirty.clear(this.mode() === 'reopen' ? this.reopenKey : this.addKey);
    this.reason.set('');
    this.kind.set('');
    this.fieldName.set('');
    this.targetId.set('');
    this.newValue.set('');
    this.text.set('');
    this.costNote.set('');
    this.file.set(null);
    this.filing.set(null);
    this.errors.set({});
    this.banner.set(null);
    this.savedAddendum = null;
    this.attempt.reset();
    this.fileAttempt.reset();
  }

  cancel(): void {
    this.clearForm();
    void this.router.navigate(['/work-orders', this.id]);
  }

  // ------------------------------------------------------------------------------------------ Decline (SL4)

  openDecline(cr: CorrectionRequestView): void {
    this.declineReason.set('');
    this.dlgError.set(null);
    this.dlgFailure.set(null);
    this.declining.set(cr);
    this.cdr.detectChanges();
  }

  closeDecline(): void {
    this.dirty.clear(this.declineKey);
    this.declineReason.set('');
    this.declining.set(null);
  }

  async decline(cr: CorrectionRequestView): Promise<void> {
    if (this.busy()) return;
    const reason = this.declineReason().trim();
    if (!reason) {
      this.dlgError.set(this.s.requests.reasonRequired);
      return;
    }
    this.busy.set(true);
    try {
      await this.api.post(`/work-orders/${this.id}/correction-requests/${cr.id}/decline`, { reason });
      this.closeDecline();
      this.toast.show(this.s.requests.declinedDone);
      const v = this.w();
      if (v) await this.loadLists(v);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      const fe = x.fieldErrors();
      if (fe['reason']) this.dlgError.set(fe['reason']);
      else this.dlgFailure.set(isRetryableFailure(x) ? this.s.notSent : problemDetail(x) || this.c.refused);
    } finally {
      this.busy.set(false);
    }
  }

  // ------------------------------------------------------------------------------------------ Reopen (SL5, WO15)

  async doReopen(): Promise<void> {
    const v = this.w();
    if (!v || this.busy() || this.reopen().mode !== 'allowed') return;
    this.banner.set(null);
    if (!this.reason().trim()) {
      this.errors.set({ reason: this.r.reasonRequired });
      setTimeout(() => document.getElementById('ro-reason')?.focus());
      return;
    }
    this.errors.set({});
    this.busy.set(true);
    try {
      await this.api.post(`/work-orders/${v.id}/reopen`, reopenBody(this.reason(), v.rowVersion));
      this.clearForm();
      this.toast.show(fmt(this.r.done, { number: v.number }));
      await this.router.navigate(['/work-orders', v.id]);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      const code = problemCode(x);
      const detail = problemDetail(x);
      if (code === 'wo_sealed_regulated') {
        this.refusedRegulated.set(true);
      } else if (code === 'wo_reopen_window') {
        this.refusedUntil.set(/\d{4}-\d{2}-\d{2}/.exec(JSON.stringify(x.body ?? detail ?? ''))?.[0] ?? '');
      } else if (x.fieldErrors()['reason']) {
        this.errors.set({ reason: x.fieldErrors()['reason'] });
      } else {
        this.banner.set({ title: this.r.refused, body: isRetryableFailure(x) ? this.c.notSavedBody : detail || this.c.refused, retry: false });
        setTimeout(() => document.getElementById('ad-banner')?.focus());
        if (x.status === 412) void this.load();
      }
    } finally {
      this.busy.set(false);
    }
  }
}
