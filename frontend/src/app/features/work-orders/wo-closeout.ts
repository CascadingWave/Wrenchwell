import { ChangeDetectionStrategy, ChangeDetectorRef, Component, OnDestroy, OnInit, computed, inject, signal } from '@angular/core';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { tec } from '../../core/strings/technician';
import { w6 } from '../../core/strings/work-orders-r6a';
import { w6b } from '../../core/strings/work-orders-r6b';
import { DirtyTracker } from '../../shell/dirty';
import { RestoreForm } from '../../shell/restore-form';
import { Toast } from '../../shell/toast';
import { StateBanner } from '../../shell/ui';
import { OrderSteps } from '../checklists/models';
import { CreateAttempt, isRetryableFailure } from './client-id';
import { WOM_CLOSEOUT_FORM } from './form-keys';
import { WorkOrderAssetLine, levelText, problemCode, problemDetail, problemField, siteInstant, statusText } from './models';
import { ExecuteView, SignaturePolicy, sigFields } from './models-r4b';
import { itemsOf, timeViewOf } from './models-r5a';
import {
  CloseoutView, FAILURE_KINDS, FailureCode, LineFailureDraft, MissingItem, OTHER_FAILURE_CODE, OTHER_TEXT_MAX, REQUIRED_FAILURE_KINDS, closeoutBody,
  emptyCloseoutForm, emptyLineDraft, episodesOf, failureBody, formHandled, implicitStartEligible, infoOnly, kindStem, missingWords, modeText, otherTextValid, saveState, shownKinds,
} from './models-r6a';
import { followUpBody } from './models-r6b';
import { OpApi } from './op-api';
import { SigDialog, SignatureFactors } from './sig-dialog';
import { WoFiles } from './wo-files';
import { w4 } from './strings-run4';
import { OVERDUE_REASON_REQUIRED, wcr1 } from './strings-cr1';
import { WoOutOfService } from './wo-out-of-service';

/** Run 4 R1c CO-2: work started = in progress, on hold or completed (the server rule). */
const STARTED_STATUSES = ['in_progress', 'on_hold', 'completed'];

const BREAKDOWN_AND_ABOVE = ['breakdown', 'safety_critical', 'regulated_inspection'];
type Finding = 'nothing_found' | 'found' | null;
/** Run 4 R3b PMS-16: the PM finding of an order from a PM cycle (spec 7.9); null until chosen (no default). */
type PmFinding = 'nothing' | 'minor' | 'major' | null;
interface Summary { steps: OrderSteps | null; stepsFailed: number; hours: number | null; files: number | null }

/**
 * scr-wom-closeout, complete mode (WOM-28, WOM-20, WOM-47, MOB-24; Closeout spec 11 and 13; contract F99-F101, F103): one component
 * at /work/:id/closeout (technician tree) and /work-orders/:id/closeout (staff). At phone width the summary and the form are a
 * bottom sheet. In order: summary, the finding (nothing pre-selected, except "Nothing found" carried from tap 1 of the 3-tap path),
 * what was done, failure data per asset where the level requires it (selects with no pre-selection, Other with text capped at 200,
 * failure time or Unknown), photos (the R5a files section), the self-certify reason on that path, the late-entry reason when the
 * server asks for it, the "What is missing" list in words, and the primary action. Confirm is the simple signature at the routine
 * level on a personal device (3-tap path); otherwise the signature dialog collects the factors and they ride in the closeout body
 * (R6aQa H2). Nothing completes without that deliberate press; Enter in a field does not complete. A lost answer shows "Not saved,
 * no connection" with Retry, which sends the same client operation id. R6b WOM-32 (F109, ruling F116): "Needs more work" asks for a
 * follow-up work order, created with the completion (the body's followUp, same client id); if the answer does not name it, the same
 * client id is sent to POST /follow-ups, which answers the first follow-up and never makes a second.
 * Take asset out of service sits below the form.
 * Run 4 R3b PMS-16 (PM spec 7.9): an order generated from a PM cycle (pmScheduleNumber) also asks the PM finding, three radios Nothing
 * found / Minor / Major with nothing pre-selected, required; Minor and Major add a finding note; Major says a follow-up corrective order
 * will be created (the server creates exactly one). The body carries pmFinding and pmFindingNote; the server's 422 pm_finding_required
 * is shown at the field. The existing finding (Nothing found / Found something) and every existing name stay as they were.
 */
@Component({
  selector: 'ww-wo-closeout',
  imports: [RouterLink, StateBanner, SigDialog, WoFiles, WoOutOfService, RestoreForm],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`
    :host{display:block;min-width:0;max-width:760px}
    h1{overflow-wrap:anywhere}
    p,li,dd{overflow-wrap:anywhere}
    .ww-co-sheet{min-width:0}
    .ww-co-fs{border:1px solid var(--ww-border);border-radius:var(--ww-r1);padding:var(--ww-s3);margin:0 0 var(--ww-s3);min-width:0}
    .ww-co-fs legend{font-weight:600;padding:0 var(--ww-s1)}
    .ww-co-radios{display:flex;flex-wrap:wrap;gap:var(--ww-s2)}
    .ww-co-radios .ww-radio{min-height:44px;display:flex;align-items:center}
    .ww-co-missing ul{margin:var(--ww-s1) 0 0;padding-left:var(--ww-s4)}
    .ww-co-foot{display:flex;flex-wrap:wrap;gap:var(--ww-s2);justify-content:flex-end}
    .ww-co-foot .ww-btn{min-height:48px}
    .ww-co-backdrop{display:none}
    @media (max-width:480px){
      .ww-co-backdrop{display:block;position:fixed;inset:0;background:rgba(0,0,0,.35);z-index:30}
      .ww-co-sheet{position:fixed;left:0;right:0;bottom:0;z-index:31;max-height:90vh;overflow-y:auto;overflow-x:hidden;background:var(--ww-surface);
        border-radius:12px 12px 0 0;padding:var(--ww-s3);box-shadow:0 -4px 16px rgba(0,0,0,.2)}
      .ww-co-foot{position:sticky;bottom:calc(-1 * var(--ww-s3));background:var(--ww-surface);padding:var(--ww-s2) 0;margin:0}
      .ww-co-foot .ww-btn{flex:1 1 40%}
    }
  `],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a [routerLink]="backLink()">{{ w()?.number ?? '' }}</a></li><li aria-current="page">{{ s.crumb }}</li></ol></nav>
    @if (loadError(); as e) {
      <h1 id="page-h" tabindex="-1">{{ s.loadTitle }}</h1>
      <ww-state [error]="e" [what]="s.loadWhat" (retry)="load()" />
    } @else if (w(); as v) {
      <h1 id="page-h" tabindex="-1">{{ title(v) }}</h1>
      <p class="ww-sub">{{ s.intro }}</p>
      @if (blocker(v); as b) {
        <div class="ww-banner ww-banner--hold" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9432;</span>
          <div><h2>{{ b.title }}</h2><p>{{ b.body }}</p>
            @if (modeLine(); as m) { <dl class="ww-kv"><dt>{{ s.verification }}</dt><dd>{{ m }}</dd></dl> }
            <div class="ww-actions"><a class="ww-btn" [routerLink]="backLink()">{{ s.openDetail }}</a></div></div></div>
      } @else {
        <div class="ww-co-backdrop" aria-hidden="true"></div>
        <div class="ww-co-sheet">
          <section class="ww-card" aria-labelledby="co-sum-h">
            <h2 id="co-sum-h">{{ s.summary }}</h2>
            <dl class="ww-kv">
              <dt>{{ s.steps }}</dt><dd>{{ stepsText() }}</dd>
              <dt>{{ s.time }}</dt><dd>{{ timeText() }}</dd>
              <dt>{{ s.photos }}</dt><dd>{{ summary()?.files ?? c.dash }}</dd>
              <dt>{{ s.safety }}</dt><dd>{{ safetyText(v) }}</dd>
              <dt>{{ s.permits }}</dt><dd>{{ permitText(v) }}</dd>
              <dt>{{ s.level }}</dt><dd>{{ levelName() }}</dd>
              @if (modeLine(); as m) { <dt>{{ s.verification }}</dt><dd>{{ m }}</dd> }
            </dl>
            @if (prefilled()) { <p class="ww-hint">{{ s.threeTap }}</p> }
          </section>

          <form class="ww-form" wwRestore [attr.data-ww-form]="formKey" [attr.aria-label]="s.form" (submit)="$event.preventDefault()" novalidate>
            @if (missingLines().length || infoLines().length) {
              <section class="ww-banner ww-banner--hold ww-co-missing" role="region" aria-labelledby="co-miss-h">
                <span class="ww-banner-ico" aria-hidden="true">&#9650;</span>
                <div><h2 id="co-miss-h" tabindex="-1">{{ s.missingTitle }}</h2>
                  @if (missingLines().length) { <ul>@for (l of missingLines(); track $index) { <li>{{ l }}</li> }</ul> }
                  @if (infoLines().length) { <p>{{ s.missingInfo }}</p><ul>@for (l of infoLines(); track $index) { <li>{{ l }}</li> }</ul> }
                  @if (tried() && missingLines().length) { <p class="ww-sr" role="alert">{{ s.missingTitle }}: {{ missingLines().length }}</p> }
                </div>
              </section>
            }

            <fieldset class="ww-co-fs" [class.is-invalid]="!!errors()['finding']" [attr.aria-describedby]="errors()['finding'] ? 'co-fd-e' : 'co-fd-h'">
              <legend>{{ s.finding }} <span class="ww-req">{{ c.req }}</span></legend>
              <p class="ww-hint" id="co-fd-h">{{ s.findingHint }}</p>
              <div class="ww-co-radios">
                <div class="ww-radio"><input type="radio" id="co-fd-n" name="co-fd" value="nothing_found" [checked]="finding() === 'nothing_found'" (input)="syncFinding()" (change)="setFinding('nothing_found')" />
                  <label for="co-fd-n">{{ s.nothingFound }}</label></div>
                <div class="ww-radio"><input type="radio" id="co-fd-f" name="co-fd" value="found" [checked]="finding() === 'found'" (input)="syncFinding()" (change)="setFinding('found')" />
                  <label for="co-fd-f">{{ s.found }}</label></div>
              </div>
              @if (errors()['finding']) { <span class="ww-error" id="co-fd-e">{{ errors()['finding'] }}</span> }
            </fieldset>

            @if (isPm()) {
              <fieldset class="ww-co-fs" [class.is-invalid]="!!errors()['pmFinding']" [attr.aria-describedby]="errors()['pmFinding'] ? 'co-pf-h co-pf-e' : 'co-pf-h'">
                <legend>{{ pf.legend }} <span class="ww-req">{{ c.req }}</span></legend>
                <p class="ww-hint" id="co-pf-h">{{ pf.hint }}</p>
                <div class="ww-co-radios">
                  <div class="ww-radio"><input type="radio" id="co-pf-n" name="co-pf" value="nothing" [checked]="pmFinding() === 'nothing'" (input)="syncPmFinding()" (change)="setPmFinding('nothing')"
                    [attr.aria-invalid]="errors()['pmFinding'] ? 'true' : null" /><label for="co-pf-n">{{ pf.nothing }}</label></div>
                  <div class="ww-radio"><input type="radio" id="co-pf-mi" name="co-pf" value="minor" [checked]="pmFinding() === 'minor'" (input)="syncPmFinding()" (change)="setPmFinding('minor')"
                    [attr.aria-invalid]="errors()['pmFinding'] ? 'true' : null" /><label for="co-pf-mi">{{ pf.minor }}</label></div>
                  <div class="ww-radio"><input type="radio" id="co-pf-ma" name="co-pf" value="major" [checked]="pmFinding() === 'major'" (input)="syncPmFinding()" (change)="setPmFinding('major')"
                    [attr.aria-invalid]="errors()['pmFinding'] ? 'true' : null" /><label for="co-pf-ma">{{ pf.major }}</label></div>
                </div>
                @if (errors()['pmFinding']) { <span class="ww-error" id="co-pf-e">{{ errors()['pmFinding'] }}</span> }
                @if (pmFinding() === 'minor' || pmFinding() === 'major') {
                  <div class="ww-field" [class.is-invalid]="!!errors()['pmFindingNote']"><label for="co-pf-note">{{ pf.note }} <span class="ww-req">{{ c.opt }}</span></label>
                    <textarea class="ww-input ww-textarea" id="co-pf-note" name="co-pf-note" rows="2" maxlength="4000" [value]="pmNote()" (input)="pmNote.set($any($event.target).value); edited()"
                      [attr.aria-invalid]="!!errors()['pmFindingNote']" [attr.aria-describedby]="errors()['pmFindingNote'] ? 'co-pf-note-h co-pf-note-e' : 'co-pf-note-h'"></textarea>
                    <span class="ww-hint" id="co-pf-note-h">{{ pf.noteHint }}</span>
                    @if (errors()['pmFindingNote']) { <span class="ww-error" id="co-pf-note-e">{{ errors()['pmFindingNote'] }}</span> }</div>
                }
                @if (pmFinding() === 'major') { <p class="ww-banner ww-banner--info" role="status">{{ pf.followUp }}</p> }
              </fieldset>
            }

            @if (whatRequired() || finding() === 'found') {
              <div class="ww-field" [class.is-invalid]="!!errors()['whatWasDone']"><label for="co-what">{{ s.whatWasDone }} <span class="ww-req">{{ whatRequired() ? c.req : c.opt }}</span></label>
                <textarea class="ww-input ww-textarea" id="co-what" name="co-what" rows="3" maxlength="4000" [value]="whatWasDone()" (input)="whatWasDone.set($any($event.target).value); edited()"
                  [attr.aria-invalid]="!!errors()['whatWasDone']" [attr.aria-describedby]="errors()['whatWasDone'] ? 'co-what-e' : null"></textarea>
                @if (errors()['whatWasDone']) { <span class="ww-error" id="co-what-e">{{ errors()['whatWasDone'] }}</span> }</div>
            }

            @for (a of failureLines(); track a.lineId) {
              @let d = draft(a.lineId);
              <fieldset class="ww-co-fs">
                <legend>{{ failureLegend(a) }}</legend>
                <p class="ww-hint">{{ s.failureIntro }}</p>
                @for (k of kinds(); track k) {
                  @let id = 'co-f-' + a.lineId + '-' + k;
                  @let err = errors()[a.lineId + ':' + k];
                  <div class="ww-field" [class.is-invalid]="!!err"><label [for]="id">{{ kindName(k) }} <span class="ww-req">{{ isRequiredKind(k) ? c.req : c.opt }}</span></label>
                    <select class="ww-select" [id]="id" [name]="id" (change)="pick(a.lineId, k, $any($event.target).value)" [attr.aria-invalid]="!!err" [attr.aria-describedby]="err ? id + '-e' : null">
                      <option value="" [selected]="!d.picks[k]">{{ isRequiredKind(k) ? s.choose : s.notRecorded }}</option>
                      @for (o of options(a, k); track o.id) { <option [value]="o.id" [selected]="o.id === d.picks[k]">{{ o.code === other ? s.other : o.label }}</option> }
                    </select>
                    @if (err) { <span class="ww-error" [id]="id + '-e'">{{ err }}</span> }</div>
                  @if (isOther(a, k)) {
                    @let oid = id + '-o';
                    @let oerr = errors()[a.lineId + ':' + k + ':other'];
                    <div class="ww-field" [class.is-invalid]="!!oerr"><label [for]="oid">{{ otherLabel(k) }} <span class="ww-req">{{ c.req }}</span></label>
                      <input class="ww-input" type="text" [id]="oid" [name]="oid" [attr.maxlength]="otherMax" [value]="d.other[k] ?? ''" (input)="otherText(a.lineId, k, $any($event.target).value)"
                        [attr.aria-invalid]="!!oerr" [attr.aria-describedby]="oerr ? oid + '-h ' + oid + '-e' : oid + '-h'" />
                      <span class="ww-hint" [id]="oid + '-h'">{{ otherHint }}</span>
                      @if (oerr) { <span class="ww-error" [id]="oid + '-e'">{{ oerr }}</span> }</div>
                  }
                }
                @let terr = errors()[a.lineId + ':time'];
                <div class="ww-field" [class.is-invalid]="!!terr"><label [for]="'co-ft-' + a.lineId">{{ s.failureAt }} <span class="ww-req">{{ c.req }}</span></label>
                  <input class="ww-input" type="datetime-local" [id]="'co-ft-' + a.lineId" [name]="'co-ft-' + a.lineId" [value]="d.occurredAt" [disabled]="d.unknownTime"
                    (input)="setLine(a.lineId, { occurredAt: $any($event.target).value })" (change)="setLine(a.lineId, { occurredAt: $any($event.target).value })"
                    [attr.aria-invalid]="!!terr" [attr.aria-describedby]="terr ? 'co-ft-h-' + a.lineId + ' co-ft-e-' + a.lineId : 'co-ft-h-' + a.lineId" />
                  <span class="ww-hint" [id]="'co-ft-h-' + a.lineId">{{ s.failureAtHint }}</span>
                  @if (terr) { <span class="ww-error" [id]="'co-ft-e-' + a.lineId">{{ terr }}</span> }</div>
                <div class="ww-check"><input type="checkbox" [id]="'co-fu-' + a.lineId" [name]="'co-fu-' + a.lineId" [checked]="d.unknownTime"
                  (change)="setLine(a.lineId, { unknownTime: $any($event.target).checked })" /><label [for]="'co-fu-' + a.lineId">{{ s.unknown }}</label></div>
              </fieldset>
            }

            <ww-wo-files [view]="v" mode="execute" />

            @if (selfCert()) {
              <fieldset class="ww-co-fs">
                <legend>{{ s.certTitle }}</legend>
                <p class="ww-hint">{{ s.certIntro }}</p>
                <div class="ww-field" [class.is-invalid]="!!errors()['selfCertReason']"><label for="co-cert">{{ s.certReason }} <span class="ww-req">{{ c.req }}</span></label>
                  <textarea class="ww-input ww-textarea" id="co-cert" name="co-cert" rows="2" maxlength="1000" [value]="selfCertReason()" (input)="selfCertReason.set($any($event.target).value); edited()"
                    [attr.aria-invalid]="!!errors()['selfCertReason']" [attr.aria-describedby]="errors()['selfCertReason'] ? 'co-cert-e' : null"></textarea>
                  @if (errors()['selfCertReason']) { <span class="ww-error" id="co-cert-e">{{ errors()['selfCertReason'] }}</span> }</div>
              </fieldset>
            }

            @if (overdueAsked(); as od) {
              <!-- Run 13 Gate 4 CR1-3 (FLT-42 warn mode): a self-certification returns the vehicle; shown only after the server asked -->
              <fieldset class="ww-co-fs">
                <legend>{{ od1.legend }}</legend>
                <div class="ww-field" [class.is-invalid]="!!errors()['overdueRegulatedReason']"><label for="co-od">{{ od1.label }} <span class="ww-req">{{ c.req }}</span></label>
                  <span class="ww-hint" id="co-od-h">{{ od }}</span>
                  <textarea class="ww-input ww-textarea" id="co-od" name="co-od" rows="2" maxlength="1000" [value]="overdueReason()" (input)="overdueReason.set($any($event.target).value); edited()"
                    [attr.aria-invalid]="!!errors()['overdueRegulatedReason']" [attr.aria-describedby]="errors()['overdueRegulatedReason'] ? 'co-od-h co-od-e' : 'co-od-h'"></textarea>
                  @if (errors()['overdueRegulatedReason']) { <span class="ww-error" id="co-od-e">{{ errors()['overdueRegulatedReason'] }}</span> }</div>
              </fieldset>
            }

            @if (lateNeeded()) {
              <fieldset class="ww-co-fs">
                <legend>{{ s.lateTitle }}</legend>
                <div class="ww-field"><label for="co-occ">{{ s.completedAt }} <span class="ww-req">{{ c.opt }}</span></label>
                  <input class="ww-input" id="co-occ" name="co-occ" type="datetime-local" [value]="occurredAt()" (input)="occurredAt.set($any($event.target).value); edited()"
                    (change)="occurredAt.set($any($event.target).value); edited()" aria-describedby="co-occ-h" />
                  <span class="ww-hint" id="co-occ-h">{{ zoneHint(v) }}</span></div>
                <div class="ww-field" [class.is-invalid]="!!errors()['lateReason']"><label for="co-late">{{ s.lateReason }} <span class="ww-req">{{ c.req }}</span></label>
                  <textarea class="ww-input ww-textarea" id="co-late" name="co-late" rows="2" maxlength="1000" [value]="lateReason()" (input)="lateReason.set($any($event.target).value); edited()"
                    [attr.aria-invalid]="!!errors()['lateReason']" [attr.aria-describedby]="errors()['lateReason'] ? 'co-late-h co-late-e' : 'co-late-h'"></textarea>
                  <span class="ww-hint" id="co-late-h">{{ s.lateHint }}</span>
                  @if (errors()['lateReason']) { <span class="ww-error" id="co-late-e">{{ errors()['lateReason'] }}</span> }</div>
              </fieldset>
            }

            @if (!threeTapShort()) {
              <div class="ww-field"><label for="co-note">{{ s.note }} <span class="ww-req">{{ c.opt }}</span></label>
                <textarea class="ww-input ww-textarea" id="co-note" name="co-note" rows="2" maxlength="4000" [value]="note()" (input)="note.set($any($event.target).value); edited()"></textarea></div>
            }

            <!-- R6b WOM-32 (F109, F116): Needs more work creates the linked follow-up when the completion is confirmed -->
            <fieldset class="ww-co-fs">
              <legend>{{ nm.legend }} <span class="ww-req">{{ c.opt }}</span></legend>
              <div class="ww-check"><input type="checkbox" id="co-fu" name="co-fu" [checked]="needsMore()" (change)="needsMore.set($any($event.target).checked); edited()" aria-describedby="co-fu-h" />
                <label for="co-fu">{{ nm.check }}</label></div>
              <p class="ww-hint" id="co-fu-h">{{ nm.hint }}</p>
            </fieldset>

            @if (banner(); as b) {
              <div class="ww-banner ww-banner--error" role="alert" id="co-banner" tabindex="-1"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
                <div><h2>{{ b.title }}</h2>@for (l of b.lines; track $index) { <p>{{ l }}</p> }
                  @if (b.retry) { <div class="ww-actions"><button type="button" class="ww-btn ww-btn--primary" [disabled]="busy()" (click)="retry()">{{ w6.retry }}</button></div> }</div></div>
            }

            <p class="ww-hint">{{ signLine() }}</p>
            <div class="ww-co-foot">
              <button type="button" class="ww-btn" (click)="cancel()">{{ s.cancel }}</button>
              <button type="button" class="ww-btn ww-btn--primary" [disabled]="busy()" (click)="confirm()">{{ confirmIsSignature() ? s.confirm : s.markComplete }}</button>
            </div>
          </form>

          <ww-wo-out-of-service [view]="v" [episodes]="episodes()" (changed)="reloadCloseout()" />
        </div>
      }

      @if (sigOpen()) {
        <ww-sig-dialog subjectType="work_order_closeout" [subjectId]="v.id" meaning="Completed" [what]="v.number" [zone]="v.siteTimeZone" [collect]="true"
          (collected)="signed($event)" (closed)="sigOpen.set(false)" />
      }
    } @else {
      <div class="ww-card" role="status" aria-live="polite"><div class="ww-progress"><i></i></div><div class="ww-loading">{{ c.loading }}</div></div>
    }
  `,
})
export class WorkOrderCloseoutPage implements OnInit, OnDestroy {
  readonly s = w6.closeout;
  readonly w6 = w6;
  readonly c = tec.common;
  readonly formKey = WOM_CLOSEOUT_FORM;
  readonly other = OTHER_FAILURE_CODE;
  readonly otherMax = OTHER_TEXT_MAX;
  readonly otherHint = fmt(w6.closeout.otherHint, { max: OTHER_TEXT_MAX });
  private readonly api = inject(Api);
  private readonly op = inject(OpApi);
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly dirty = inject(DirtyTracker);
  private readonly toast = inject(Toast);
  private readonly cdr = inject(ChangeDetectorRef);
  private readonly attempt = new CreateAttempt();
  /** The body of the attempt in flight, kept only for Retry of a lost answer (same client operation id); dropped on any definite answer. */
  private pending: Record<string, unknown> | null = null;
  /** R6b F116: Needs more work (a follow-up created with the completion; its client id is kept until the completion is saved). */
  readonly nm = w6b.needsMore;
  readonly needsMore = signal(false);
  private readonly followUpAttempt = new CreateAttempt();

  readonly w = signal<ExecuteView | null>(null);
  readonly co = signal<CloseoutView | null>(null);
  readonly loadError = signal<ApiError | null>(null);
  readonly policy = signal<SignaturePolicy | null>(null);
  readonly summary = signal<Summary | null>(null);
  readonly codes = signal<FailureCode[]>([]);
  readonly finding = signal<Finding>(emptyCloseoutForm().finding);
  readonly pf = w4.pmFinding;
  readonly pmFinding = signal<PmFinding>(null);
  readonly pmNote = signal('');
  /** An order generated from a PM cycle asks the PM finding (PMS-16). */
  readonly isPm = computed(() => !!this.w()?.pmScheduleNumber);
  readonly whatWasDone = signal('');
  readonly note = signal('');
  readonly selfCertReason = signal('');
  readonly lateReason = signal('');
  readonly occurredAt = signal('');
  readonly lateAsked = signal(false);
  readonly od1 = wcr1.overdue;
  /** CR1-3: the server's sentence once it asked for the overdue regulated reason of the self-certification's return (null: not asked). */
  readonly overdueAsked = signal<string | null>(null);
  readonly overdueReason = signal('');
  readonly lines = signal<Record<string, LineFailureDraft>>({});
  readonly serverMissing = signal<MissingItem[]>([]);
  readonly errors = signal<Record<string, string>>({});
  readonly banner = signal<{ title: string; lines: string[]; retry: boolean } | null>(null);
  readonly busy = signal(false);
  readonly tried = signal(false);
  readonly sigOpen = signal(false);
  readonly prefilled = signal(false);

  private readonly technician = computed(() => this.router.url.startsWith('/work/'));
  readonly backLink = computed(() => (this.technician() ? ['/work', this.id()] : ['/work-orders', this.id()]));
  readonly id = signal('');

  readonly level = computed(() => this.co()?.level ?? this.w()?.closeoutLevel ?? null);
  readonly levelName = computed(() => levelText(this.level()));
  readonly whatRequired = computed(() => BREAKDOWN_AND_ABOVE.includes(this.level() ?? ''));
  readonly kinds = computed<string[]>(() => {
    const fromServer = (this.co()?.failureKinds ?? []).filter((k) => (FAILURE_KINDS as readonly string[]).includes(k));
    return fromServer.length ? fromServer : shownKinds(this.co()?.failureFieldsMax);
  });
  readonly requiredKinds = computed<string[]>(() => {
    const fromServer = this.co()?.requiredFailureKinds ?? [];
    return fromServer.length ? fromServer : [...REQUIRED_FAILURE_KINDS];
  });
  readonly episodes = computed(() => episodesOf(this.co()));
  readonly selfCert = computed(() => this.co()?.verificationMode === 'self_certify' || this.co()?.selfCertify === true);
  readonly lateNeeded = computed(() => this.co()?.lateEntryRequired === true || this.lateAsked());
  /** The lines whose failure data is asked: those the server names, else every line when the level requires it, plus lines a server item names. */
  readonly failureLines = computed<WorkOrderAssetLine[]>(() => {
    const v = this.w();
    const co = this.co();
    if (!v || !co) return [];
    const named = new Set<string>(co.failureLineIds ?? []);
    let unnamed = false;
    for (const m of [...(co.missing ?? []), ...this.serverMissing()]) {
      const code = (m.field ?? m.code ?? '').replace(/Id$/, '');
      const isFailure = m.code === 'failure_required' || (FAILURE_KINDS as readonly string[]).some((k) => k === code || kindStem(k) === code);
      if (!isFailure) continue;
      if (m.lineId) named.add(m.lineId);
      else unnamed = true;
    }
    if ((co.failureRequired || unnamed) && !(co.failureLineIds ?? []).length && !named.size) return v.assets;
    return v.assets.filter((a) => named.has(a.lineId));
  });
  readonly confirmIsSignature = computed(() => this.co()?.signatureRequired !== false && this.level() === 'routine' && !!this.policy() && sigFields(this.policy()) === 'confirm');
  readonly needsDialog = computed(() => this.co()?.signatureRequired !== false && !this.confirmIsSignature());
  /** The 3-tap sheet stays short: no notes field when the path is the prefilled routine one. */
  readonly threeTapShort = computed(() => this.prefilled() && this.level() === 'routine');
  readonly modeLine = computed(() => {
    const m = this.co()?.verificationMode;
    if (!m) return '';
    const word = { none: this.s.modeNone, self_certify: this.s.modeSelf, separate_verifier: this.s.modeSeparate, remote_on_call: this.s.modeRemote }[m] ?? modeText(m);
    // Run 4 R1c CO-2-AC3 (Developer ruling R1c-6): once work started the mode was fixed at start and says so
    const status = this.w()?.status ?? this.co()?.status ?? '';
    return STARTED_STATUSES.includes(status) ? fmt(w4.closeout.setAtStart, { mode: word }) : word;
  });

  /** The form's own check, live (the words the list shows; the same keys mark the fields after Confirm). */
  readonly localMissing = computed<Record<string, string>>(() => {
    const e: Record<string, string> = {};
    if (!this.finding()) e['finding'] = this.s.findingRequired;
    if (this.isPm() && !this.pmFinding()) e['pmFinding'] = this.pf.required;
    if (this.whatRequired() && !this.whatWasDone().trim()) e['whatWasDone'] = this.s.whatRequired;
    for (const a of this.failureLines()) {
      const d = this.draft(a.lineId);
      const asset = this.assetName(a);
      for (const k of this.kinds()) {
        const pickId = d.picks[k];
        if (!pickId && this.isRequiredKind(k)) e[`${a.lineId}:${k}`] = fmt(this.s.choiceRequired, { kind: this.kindName(k), asset });
        if (pickId && this.isOther(a, k)) {
          const t = (d.other[k] ?? '').trim();
          if (!t) e[`${a.lineId}:${k}:other`] = fmt(this.s.otherRequired, { kind: this.kindName(k), asset });
          else if (!otherTextValid(t)) e[`${a.lineId}:${k}:other`] = fmt(this.s.otherTooLong, { max: OTHER_TEXT_MAX });
        }
      }
      if (!d.unknownTime && !d.occurredAt) e[`${a.lineId}:time`] = `${this.s.failureAtRequired} (${asset})`;
    }
    if (this.selfCert() && !this.selfCertReason().trim()) e['selfCertReason'] = this.s.certRequired;
    if (this.lateNeeded() && !this.lateReason().trim()) e['lateReason'] = this.s.lateRequired;
    if (this.overdueAsked() !== null && !this.overdueReason().trim()) e['overdueRegulatedReason'] = this.od1.required; // CR1-3
    return e;
  });
  /** Server items the form cannot answer (steps, permits, ...), in the server's words. */
  private readonly serverOnly = computed(() => {
    const all = this.serverMissing().length ? this.serverMissing() : (this.co()?.missing ?? []);
    return all.filter((m) => !infoOnly(m) && !formHandled(m));
  });
  readonly missingLines = computed(() => [...Object.values(this.localMissing()), ...missingWords(this.serverOnly())]);
  readonly infoLines = computed(() => {
    const all = this.co()?.missing ?? [];
    const info = missingWords(all.filter(infoOnly).filter((m) => !(this.confirmIsSignature() && (m.code ?? m.field) === 'signature')));
    return info;
  });

  ngOnInit(): void {
    this.id.set(this.route.snapshot.paramMap.get('id') ?? '');
    void this.load();
  }

  ngOnDestroy(): void {
    this.pending = null;
  }

  async load(): Promise<void> {
    const id = this.id();
    try {
      const [v, co] = await Promise.all([this.api.get<ExecuteView>(`/work-orders/${id}`), this.api.get<CloseoutView>(`/work-orders/${id}/closeout`)]);
      this.w.set(v);
      this.co.set(co);
      this.loadError.set(null);
      // tap 1 of the 3-tap path carries "Nothing found" (MOB-24); otherwise nothing is chosen
      if (this.route.snapshot.queryParamMap.get('finding') === 'nothing_found' && !this.finding()) {
        this.finding.set('nothing_found');
        this.prefilled.set(true);
      }
      void this.loadSide(v);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.loadError.set(x);
    }
  }

  async reloadCloseout(): Promise<void> {
    try {
      this.co.set(await this.api.get<CloseoutView>(`/work-orders/${this.id()}/closeout`));
    } catch {
      // the form keeps the view it has
    }
  }

  /** The policy (does Confirm sign?), the summary counts and the failure lists; each may fail without blocking the form. */
  private async loadSide(v: ExecuteView): Promise<void> {
    const pol = this.api.get<SignaturePolicy>('/signature-policy').then((p) => this.policy.set(p), () => this.policy.set(null));
    const steps = this.api.get<OrderSteps>(`/work-orders/${v.id}/steps`).catch(() => null);
    const time = this.api.get<unknown>(`/work-orders/${v.id}/time`).catch(() => null);
    const files = this.api.get<unknown>(`/work-orders/${v.id}/attachments`).catch(() => null);
    void this.loadCodes(v);
    const [st, tm, fl] = await Promise.all([steps, time, files]);
    const all = st?.groups ? st.groups.flatMap((g) => g.steps) : [];
    this.summary.set({
      steps: st, stepsFailed: all.filter((x) => x.result === 'failed').length,
      hours: tm ? (timeViewOf(tm).actualHours ?? null) : null, files: fl ? itemsOf(fl).length : null,
    });
    await pol;
  }

  private async loadCodes(v: ExecuteView): Promise<void> {
    const classes = [...new Set(v.assets.map((a) => (a as WorkOrderAssetLine & { assetClassId?: string | null }).assetClassId ?? null))];
    const out: FailureCode[] = [];
    for (const cls of classes.length ? classes : [null]) {
      try {
        const got = itemsOf<FailureCode>(await this.api.get<unknown>('/work-orders/failure-codes', cls ? { assetClassId: cls } : {}));
        for (const f of got) if (!out.some((o) => o.id === f.id)) out.push(f);
      } catch {
        // an empty list: the selects show only their placeholder and the server repeats the check
      }
    }
    this.codes.set(out);
  }

  // ------------------------------------------------------------------------------------------ view helpers

  title = (v: ExecuteView) => fmt(this.s.title, { number: v.number });
  kindName = (k: string) => w6.kinds[k] ?? k;
  otherLabel = (k: string) => fmt(this.s.otherText, { kind: this.kindName(k) });
  isRequiredKind = (k: string) => this.requiredKinds().includes(k);
  failureLegend = (a: WorkOrderAssetLine) => fmt(this.s.failureFor, { asset: this.assetName(a) });
  assetName = (a: { tag?: string | null; shortCode?: string | null; name?: string | null }) => `${a.tag || a.shortCode || ''} ${a.name ?? ''}`.trim();
  zoneHint = (v: ExecuteView) => fmt(this.s.zone, { zone: v.siteTimeZone });

  stepsText(): string {
    const sm = this.summary();
    if (!sm?.steps) return this.c.dash;
    if (!sm.steps.progress.total) return this.s.stepsNone;
    return fmt(this.s.stepsText, { done: sm.steps.progress.done, total: sm.steps.progress.total, failed: sm.stepsFailed });
  }

  timeText(): string {
    const h = this.summary()?.hours;
    return typeof h === 'number' ? fmt(this.s.timeText, { hours: h }) : this.c.dash;
  }

  safetyText(v: ExecuteView): string {
    if (!v.safety?.items?.length) return this.s.safetyNone;
    return v.safety.acknowledged ? this.s.safetyRead : this.s.safetyNotRead;
  }

  permitText(v: ExecuteView): string {
    const p = v.safety?.permits ?? [];
    if (!p.length) return this.s.permitsNone;
    return p.map((x) => `${x.name ?? x.permitNumber ?? ''} ${x.status}`.trim()).join(', ');
  }

  signLine(): string {
    if (this.co()?.signatureRequired === false) return this.s.noSignature;
    return this.confirmIsSignature() ? this.s.confirmIsSignature : this.s.signHint;
  }

  blocker(v: ExecuteView): { title: string; body: string } | null {
    if (v.status === 'closed') return { title: this.s.closed, body: this.s.closedBody };
    if (v.status === 'completed') return { title: this.s.completed, body: this.s.completedBody };
    if (v.status === 'in_progress' || implicitStartEligible(v)) return null;
    return { title: this.s.notReady, body: fmt(this.s.notReadyBody, { status: statusText(v.status, v.statusLabel) }) };
  }

  draft(lineId: string): LineFailureDraft {
    return this.lines()[lineId] ?? emptyLineDraft();
  }

  options(a: WorkOrderAssetLine, kind: string): FailureCode[] {
    const cls = (a as WorkOrderAssetLine & { assetClassId?: string | null }).assetClassId ?? null;
    const of = this.codes().filter((f) => f.kind === kind && f.active !== false && (!f.assetClassId || f.assetClassId === cls));
    const classSpecific = of.some((f) => !!f.assetClassId);
    const list = classSpecific ? of.filter((f) => !!f.assetClassId || f.code === OTHER_FAILURE_CODE) : of;
    return [...list.filter((f) => f.code !== OTHER_FAILURE_CODE), ...list.filter((f) => f.code === OTHER_FAILURE_CODE)];
  }

  isOther(a: WorkOrderAssetLine, kind: string): boolean {
    const id = this.draft(a.lineId).picks[kind];
    return !!id && this.codes().some((f) => f.id === id && f.code === OTHER_FAILURE_CODE);
  }

  // ------------------------------------------------------------------------------------------ edits

  edited(): void {
    this.attempt.reset();
    this.pending = null;
    if (this.tried()) this.errors.set(this.localMissing());
  }

  /**
   * MOB-25 (Run 3 R7b, F134): a restored draft, or its Discard, sets the radios directly (input on each, change only on the one
   * left checked); the finding follows what is checked, so none checked is no finding rather than a hidden earlier choice.
   */
  syncFinding(): void {
    const on = (id: string) => (document.getElementById(id) as HTMLInputElement | null)?.checked === true;
    this.finding.set(on('co-fd-n') ? 'nothing_found' : on('co-fd-f') ? 'found' : null);
  }

  setFinding(f: Finding): void {
    this.finding.set(f);
    this.edited();
  }

  /** The PM finding follows what is checked (a restored draft or its Discard sets the radios directly, as syncFinding). */
  syncPmFinding(): void {
    const on = (id: string) => (document.getElementById(id) as HTMLInputElement | null)?.checked === true;
    this.pmFinding.set(on('co-pf-n') ? 'nothing' : on('co-pf-mi') ? 'minor' : on('co-pf-ma') ? 'major' : null);
  }

  setPmFinding(f: PmFinding): void {
    this.pmFinding.set(f);
    this.edited();
    // drawn in this same turn, so the finding note (Minor, Major) is on screen as soon as the click returns (the wo-detail precedent)
    this.cdr.detectChanges();
  }

  setLine(lineId: string, patch: Partial<LineFailureDraft>): void {
    this.lines.update((m) => ({ ...m, [lineId]: { ...this.draft(lineId), ...patch } }));
    this.edited();
  }

  pick(lineId: string, kind: string, value: string): void {
    const d = this.draft(lineId);
    this.setLine(lineId, { picks: { ...d.picks, [kind]: value || null } });
  }

  otherText(lineId: string, kind: string, value: string): void {
    const d = this.draft(lineId);
    this.setLine(lineId, { other: { ...d.other, [kind]: value } });
  }

  // ------------------------------------------------------------------------------------------ confirm

  /** The deliberate press (tap 3 of the 3-tap path): the form's own check, then the signature (dialog or Confirm itself), then the write. */
  confirm(): void {
    if (this.busy()) return;
    this.tried.set(true);
    this.banner.set(null);
    const e = this.localMissing();
    this.errors.set(e);
    if (Object.keys(e).length) {
      setTimeout(() => document.getElementById('co-miss-h')?.focus());
      return;
    }
    if (this.needsDialog()) {
      this.sigOpen.set(true);
      this.cdr.detectChanges();
      return;
    }
    void this.send(this.co()?.signatureRequired === false ? null : { meaning: 'Completed', credential: null, pin: null, secondFactor: null });
  }

  signed(f: SignatureFactors): void {
    this.sigOpen.set(false);
    void this.send({ ...f, meaning: f.meaning || 'Completed' });
  }

  retry(): void {
    if (this.pending) void this.post(this.pending);
  }

  private async send(signature: (SignatureFactors & Record<string, unknown>) | null): Promise<void> {
    const v = this.w();
    if (!v) return;
    const failures = this.failureLines().map((a) => {
      const d = this.draft(a.lineId);
      const picks: Record<string, string | null> = {};
      const other: Record<string, string> = {};
      for (const k of FAILURE_KINDS) {
        picks[k] = d.picks[k] ?? null;
        if (d.picks[k] && this.isOther(a, k)) other[k] = d.other[k] ?? '';
      }
      return failureBody(a.lineId, picks, other, d.unknownTime, d.occurredAt ? siteInstant(d.occurredAt, v.siteTimeZone) : null);
    });
    const form = { finding: this.finding(), whatWasDone: this.whatWasDone(), completionNote: this.note(), selfCertReason: this.selfCert() ? this.selfCertReason() : '' };
    const late = { occurredAt: this.occurredAt() ? siteInstant(this.occurredAt(), v.siteTimeZone) : null, lateReason: this.lateNeeded() ? this.lateReason() : null };
    const body: Record<string, unknown> = closeoutBody(form, failures, signature as ({ meaning: string } & Record<string, unknown>) | null, late);
    if (this.overdueAsked() !== null) body['overdueRegulatedReason'] = this.overdueReason().trim() || null; // CR1-3: the FLT-42 warn-mode reason
    body['followUp'] = this.needsMore() ? followUpBody(this.followUpAttempt.current(), '', this.note() || this.whatWasDone(), null) : null;
    if (this.isPm()) {
      const pf = this.pmFinding();
      body['pmFinding'] = pf;
      body['pmFindingNote'] = pf === 'minor' || pf === 'major' ? this.pmNote().trim() || null : null;
    }
    await this.post(body);
  }

  private async post(body: Record<string, unknown>): Promise<void> {
    const v = this.w();
    if (!v || this.busy()) return;
    this.busy.set(true);
    this.banner.set(null);
    this.pending = body;
    try {
      const r = await this.op.post<{ order?: { status?: string; number?: string } | null; closeout?: { state?: string | null } | null;
        followUp?: { id?: string; number?: string | null } | null; followUpWorkOrderId?: string | null }>(
        `/work-orders/${v.id}/closeout`, body, this.attempt.current());
      this.attempt.reset();
      this.pending = null;
      this.dirty.clear(this.formKey);
      const status = r?.order?.status;
      const state = r?.closeout?.state;
      const msg = status === 'closed' ? this.s.doneClosed : state === 'awaiting_verification' ? this.s.doneVerify : this.s.done;
      this.toast.show(fmt(msg, { number: v.number }));
      const fu = body['followUp'] as { clientId: string } | null | undefined;
      if (fu) await this.ensureFollowUp(v.id, fu, r?.followUp?.number ?? null, !!(r?.followUp?.id || r?.followUpWorkOrderId));
      await this.router.navigate(this.backLink());
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.failed(x);
    } finally {
      this.busy.set(false);
    }
  }

  private failed(x: ApiError): void {
    const state = saveState(x.status);
    if (state === 'not_saved' || isRetryableFailure(x)) {
      // a lost answer: the same attempt (same client operation id) is offered again; nothing is shown as Completed
      this.banner.set({ title: w6.notSavedOffline, lines: [this.s.notSaved], retry: true });
      setTimeout(() => document.getElementById('co-banner')?.focus());
      return;
    }
    this.attempt.reset();
    this.pending = null;
    const missing = problemField<MissingItem[]>(x, 'missing');
    const f = x.fieldErrors();
    const code = problemCode(x);
    if (code === 'late_reason_required' || f['lateReason'] || f['occurredAt']) this.lateAsked.set(true);
    if (code === OVERDUE_REASON_REQUIRED) this.overdueAsked.set(problemDetail(x) || this.od1.asked); // CR1-3: the reason field is shown from now on
    // PMS-16: the server's "choose a finding" is shown at the PM finding as well as in the banner
    if (code === 'pm_finding_required') this.errors.set({ ...this.errors(), pmFinding: problemDetail(x) || this.pf.required });
    if (Array.isArray(missing) && missing.length) {
      this.serverMissing.set(missing);
      this.errors.set(this.localMissing());
      setTimeout(() => document.getElementById('co-miss-h')?.focus());
      return;
    }
    if (Object.keys(f).length) {
      const e: Record<string, string> = {};
      for (const [k, msg] of Object.entries(f)) {
        const m = /^assetFailures\[(\d+)\]\.(\w+?)(OtherText|Id)?$/.exec(k);
        if (m) {
          const line = this.failureLines()[Number(m[1])];
          const kind = FAILURE_KINDS.find((kk) => kindStem(kk) === m[2]);
          if (line && kind) e[`${line.lineId}:${kind}${m[3] === 'OtherText' ? ':other' : ''}`] = msg;
          else e[k] = msg;
        } else e[k] = msg;
      }
      this.errors.set(e);
      this.banner.set({ title: this.s.refused, lines: Object.values(e), retry: false });
      setTimeout(() => document.getElementById('co-banner')?.focus());
      return;
    }
    if (x.status === 412) void this.load();
    this.banner.set({ title: x.status === 403 ? this.s.denied : this.s.refused, lines: [problemDetail(x) || tec.common.refused], retry: false });
    setTimeout(() => document.getElementById('co-banner')?.focus());
  }

  /**
   * F116: the follow-up rides in the completion; when the answer does not name it, POST /follow-ups with the same client id (H8: the
   * same id answers the first follow-up, so nothing is created twice). A failure here never undoes the completion: it is said once.
   */
  private async ensureFollowUp(id: string, fu: { clientId: string }, number: string | null, created: boolean): Promise<void> {
    try {
      if (!created) {
        const child = await this.op.post<{ number?: string | null }>(`/work-orders/${id}/follow-ups`, { ...fu }, fu.clientId);
        number = child?.number ?? number;
      }
      this.toast.show(fmt(this.nm.created, { number: number ?? '' }));
    } catch {
      this.toast.show(this.nm.failed);
    } finally {
      this.followUpAttempt.reset();
      this.needsMore.set(false);
    }
  }

  cancel(): void {
    this.dirty.clear(this.formKey);
    this.pending = null;
    this.needsMore.set(false);
    this.followUpAttempt.reset();
    this.finding.set(null);
    this.pmFinding.set(null);
    this.pmNote.set('');
    this.whatWasDone.set('');
    this.note.set('');
    this.selfCertReason.set('');
    this.lateReason.set('');
    this.overdueAsked.set(null);
    this.overdueReason.set('');
    this.lines.set({});
    void this.router.navigate(this.backLink());
  }
}
