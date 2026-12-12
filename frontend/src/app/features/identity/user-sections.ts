import { ChangeDetectionStrategy, Component, OnInit, computed, inject, input, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { MatDialog } from '@angular/material/dialog';
import { Router, RouterLink } from '@angular/router';
import { saf } from '../../core/strings/safety'; // Run 12 R1e (SAF-34): the training record page link
import { Api, ApiError } from '../../core/api';
import { Session } from '../../core/session';
import { en, fmt } from '../../core/i18n';
import { idn } from '../../core/strings/identity';
import { StateBanner } from '../../shell/ui';
import { ExactPipe, FriendlyPipe } from '../../shell/when';
import { Saved } from '../../shell/feedback';
import { DirtyTracker } from '../../shell/dirty';
import { RestoreForm } from '../../shell/restore-form'; // C-04
import { Drafts } from '../../core/drafts'; // C-04

/** Stable unsaved-changes key of the qualification form (UX1; one constant, never repeated as a string). */
export const QUALIFICATION_FORM_KEY = 'qualification-form';
import { day, when } from '../records/common';
import { ConflictBanner, ErrorSummary, IdnChip, IpRangesPanel, confirmWith } from './common';
import { IpRange, Qualification, QualificationHistoryRow, QualificationType, focusSoon } from './models';
import { OperationIds, Ref, refs, scopeTargets, sentence } from './r4-models'; // Run 9 R4 (PEN-29): scope, role, assessor, end
import { r4 } from './r4-strings';
import { QualStatusDialog, QualStatusHistory } from './qual-status-r6'; // Run 14 R6 (REF-59): suspend, reinstate, status history
import { idnR6 } from '../../core/strings/identity-r6';

/**
 * Qualifications section of scr-idn-user-detail (PLT-18): status computed by the server (valid, expiring, expired,
 * revoked) shown as text plus chip; add, edit with row version, revoke with a reason, and an expandable history.
 */
@Component({
  selector: 'ww-user-qualifications',
  imports: [FormsModule, RouterLink, StateBanner, IdnChip, ErrorSummary, ConflictBanner, FriendlyPipe, ExactPipe, RestoreForm, QualStatusDialog, QualStatusHistory],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <section class="ww-card" id="t-qual" aria-labelledby="t-qual-h" data-testid="qual-panel">
      <h2 id="t-qual-h">{{ t.title }}</h2>
      <ww-state [error]="error()" [what]="t.what" [whatData]="t.title" (retry)="load()" />
      <ww-state [error]="actionError()" what="change" [retryable]="false" />
      @if (notice()) { <div class="ww-banner ww-banner--success" role="status"><span class="ww-banner-ico" aria-hidden="true">&#10003;</span><p>{{ notice() }}</p></div> }
      @if (loading()) {
        <div class="ww-loading" role="status">{{ t.loading }}</div>
      } @else if (!error()) {
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table">
          <caption class="ww-sr">{{ t.caption }}</caption>
          <thead><tr><th scope="col">{{ t.type }}</th><th scope="col">{{ q4.scope }}</th><th scope="col">{{ q4.role }}</th><th scope="col">{{ t.certificate }}</th><th scope="col">{{ t.issuer }}</th><th scope="col">{{ t.issued }}</th>
            <th scope="col">{{ t.expires }}</th><th scope="col">{{ t.verified }}</th><th scope="col">{{ q4.assessor }}</th><th scope="col">{{ t.status }}</th><th scope="col">{{ s.common.actions }}</th></tr></thead>
          <tbody>
            @for (q of items(); track q.id) {
              <tr data-testid="qual-row">
                <td>{{ q.typeName }}</td><td>{{ scopeText(q) }}@if (q.retrainingForRevision) { <br /><span class="ww-hint">{{ retrainingText(q) }}</span> }</td>
                <td>{{ roleText(q) }}</td><td>{{ q.certificateNumber ?? c.dash }}</td><td>{{ q.issuer ?? c.dash }}</td><td>{{ day(q.issuedOn) }}</td>
                <td>{{ day(q.expiresOn) }}@if (q.status === 'expiring' && q.daysToExpiry !== null) { <br /><span class="ww-hint">{{ daysLeft(q) }}</span> }</td>
                <td>{{ verifiedText(q) }}</td><td>{{ q.assessorName ?? c.dash }}</td>
                <td><ww-idn-chip [status]="q.status" [label]="statusLabel(q)" />@if (q.endedOn) { <br /><span class="ww-hint">{{ endedText(q) }}</span> }</td>
                <td><div class="ww-rowact">
                  @if (q.status !== 'revoked' && q.status !== 'ended' && canEdit()) {
                    <button type="button" class="ww-btn ww-btn-sm" (click)="startEdit(q)" [attr.aria-label]="t.edit + ': ' + q.typeName">{{ t.edit }}</button>
                    <button type="button" class="ww-btn ww-btn-sm" (click)="startEnd(q)" [attr.aria-label]="endLabel(q)">{{ q4.end }}</button>
                    <button type="button" class="ww-btn ww-btn-sm ww-btn--danger" (click)="revoke(q)" [attr.aria-label]="t.revoke + ': ' + q.typeName">{{ t.revoke }}</button>
                  }
                  @if (canAdminister() && (q.status === 'valid' || q.status === 'expiring')) {
                    <button type="button" class="ww-btn ww-btn-sm" (click)="statusAction.set({ q, action: 'suspend' })" [attr.aria-label]="r6.suspend + ': ' + q.typeName">{{ r6.suspend }}</button>
                  }
                  @if (canAdminister() && q.status === 'suspended') {
                    <button type="button" class="ww-btn ww-btn-sm" (click)="statusAction.set({ q, action: 'reinstate' })" [attr.aria-label]="r6.reinstate + ': ' + q.typeName">{{ r6.reinstate }}</button>
                  }
                  <button type="button" class="ww-btn ww-btn-sm" [attr.aria-pressed]="statusHistoryOf()?.id === q.id" (click)="statusHistoryOf.set(statusHistoryOf()?.id === q.id ? null : q)">{{ r6.statusHistory }}</button>
                  <a class="ww-btn ww-btn-sm" [routerLink]="['/admin/identity/qualifications', q.id, 'print']" [attr.aria-label]="trainingRecordLabel + ': ' + q.typeName">{{ trainingRecordLabel }}</a>
                  <button type="button" class="ww-btn ww-btn-sm" [attr.aria-expanded]="openHistory() === q.id" [attr.aria-controls]="'qh-' + q.id" (click)="toggleHistory(q)">
                    {{ openHistory() === q.id ? hideText(q) : showText(q) }}</button>
                </div></td>
              </tr>
              @if (openHistory() === q.id) {
                <tr><td colspan="11" [id]="'qh-' + q.id">
                  <ww-state [error]="historyError()" [what]="t.history" [retryable]="false" />
                  @if (history(); as rows) {
                    <table class="ww-table"><caption>{{ historyCaption(q) }}</caption>
                      <thead><tr><th scope="col">{{ t.at }}</th><th scope="col">{{ t.action }}</th><th scope="col">{{ t.actor }}</th><th scope="col">{{ t.oldValue }}</th><th scope="col">{{ t.newValue }}</th><th scope="col">{{ c.reason }}</th></tr></thead>
                      <tbody>
                        @for (h of rows; track $index) {
                          <tr><td><time [attr.datetime]="h.at" [title]="h.at | exact">{{ h.at | friendly }}</time></td><td>{{ h.action }}</td><td>{{ h.actorName }}</td><td>{{ h.oldValue ?? c.dash }}</td><td>{{ h.newValue ?? c.dash }}</td><td>{{ h.reason ?? c.dash }}</td></tr>
                        } @empty { <tr><td colspan="6">{{ t.noHistory }}</td></tr> }
                      </tbody>
                    </table>
                  } @else if (!historyError()) { <div class="ww-loading" role="status">{{ s.common.loading }}</div> }
                </td></tr>
              }
            } @empty { <tr><td colspan="11">{{ t.none }}</td></tr> }
          </tbody>
        </table></div>
        @if (statusAction(); as a) {
          <ww-qual-status-dialog [qualificationId]="a.q.id" [typeName]="a.q.typeName" [action]="a.action" (done)="statusDone(a.q, $event)" />
        }
        @if (statusHistoryOf(); as q) { <ww-qual-status-history [qualificationId]="q.id" [typeName]="q.typeName" [version]="historyVersion()" /> }
        @if (ending(); as q) {
          <form data-ww-form="qualification-end" class="ww-form" (submit)="$event.preventDefault(); end(q)" novalidate>
            <h3 id="q-end-h" tabindex="-1">{{ endTitle(q) }}</h3>
            <p class="ww-hint">{{ q4.endIntro }}</p>
            @if (endError(); as m) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><p>{{ m }}</p></div> }
            <div class="ww-field" [class.is-invalid]="endErr()['endedOn']"><label for="q-end-on">{{ q4.endedOn }} <span class="ww-req">{{ s.common.required }}</span></label>
              <input id="q-end-on" name="endedOn" class="ww-input" type="date" [value]="endOn()" (input)="endOn.set($any($event.target).value)" />
              @if (endErr()['endedOn']) { <span class="ww-error">{{ endErr()['endedOn'] }}</span> }</div>
            <div class="ww-field" [class.is-invalid]="endErr()['reason']"><label for="q-end-reason">{{ c.reason }} <span class="ww-req">{{ s.common.required }}</span></label>
              <textarea id="q-end-reason" name="reason" class="ww-textarea" rows="3" maxlength="1000" [value]="endReason()" (input)="endReason.set($any($event.target).value)"></textarea>
              @if (endErr()['reason']) { <span class="ww-error">{{ endErr()['reason'] }}</span> }</div>
            <div class="ww-formfoot">
              <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ q4.endSubmit }}</button>
              <button type="button" class="ww-btn" (click)="closeEnd()">{{ s.common.cancel }}</button>
            </div>
          </form>
        }
        @if (canAdd() && !formOpen()) { <div class="ww-actions"><button type="button" class="ww-btn" (click)="startAdd()">{{ t.add }}</button></div> }
        @if (formOpen()) {
          <form [attr.data-ww-form]="qualFormKey" wwRestore [attr.data-ww-restore-context]="editing()?.id ?? 'new'" class="ww-form" (ngSubmit)="save(false)" novalidate>
            <h3 id="q-form-h" tabindex="-1">{{ editing() ? editTitle() : t.formAdd }}</h3>
            @if (conflict()) { <ww-idn-conflict [what]="t.whatOne" (reload)="reloadEditing()" (overwrite)="save(true)" /> }
            <ww-idn-summary [errors]="err()" summaryId="q-summary" />
            @if (formError(); as m) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><p>{{ m }}</p></div> }
            <div class="ww-field" [class.is-invalid]="err()['qualificationTypeId']">
              <label for="q-type">{{ t.type }} <span class="ww-req">{{ s.common.required }}</span></label>
              <select id="q-type" name="type" class="ww-select" [(ngModel)]="typeId" [attr.aria-invalid]="!!err()['qualificationTypeId']"
                [attr.aria-describedby]="(guidance() ? 'q-type-h' : '') + (err()['qualificationTypeId'] ? ' q-type-e' : '') || null">
                <option value="">{{ t.chooseType }}</option>
                @for (ty of typeChoices(); track ty.id) { <option [value]="ty.id">{{ ty.name }}</option> }
              </select>
              @if (guidance()) { <span class="ww-hint" id="q-type-h">{{ guidance() }}</span> }
              @if (err()['qualificationTypeId']) { <span class="ww-error" id="q-type-e">{{ err()['qualificationTypeId'] }}</span> }
            </div>
            <div class="ww-field" [class.is-invalid]="err()['certificateNumber']">
              <label for="q-cert">{{ t.certificate }} <span class="ww-req">{{ selectedType()?.requiresEvidence ? s.common.required : s.common.optional }}</span></label>
              <input id="q-cert" name="cert" class="ww-input" maxlength="100" [(ngModel)]="certificateNumber" [attr.aria-invalid]="!!err()['certificateNumber']" [attr.aria-describedby]="err()['certificateNumber'] ? 'q-cert-e' : null" />
              @if (err()['certificateNumber']) { <span class="ww-error" id="q-cert-e">{{ err()['certificateNumber'] }}</span> }
            </div>
            <div class="ww-field" [class.is-invalid]="err()['file']">
              <label for="q-evidence">{{ t.evidenceFile }} <span class="ww-req">{{ s.common.optional }}</span></label>
              <input id="q-evidence" name="evidence" class="ww-input" type="file" accept=".pdf,.png,.jpg,.jpeg,application/pdf,image/png,image/jpeg"
                (change)="pickEvidence($event)" aria-describedby="q-evidence-h" [attr.aria-invalid]="!!err()['file']" />
              <span class="ww-hint" id="q-evidence-h">{{ t.evidenceHint }}</span>
              @if (err()['file']) { <span class="ww-error" id="q-evidence-e">{{ err()['file'] }}</span> }
              @if (editing()?.evidenceFile; as ev) {
                <p class="ww-hint">{{ evidenceText(ev) }}
                  <a [href]="evidenceUrl(editing()!)" download>{{ t.evidenceDownload }}</a>
                  <button type="button" class="ww-btn ww-btn-sm" [disabled]="busy()" (click)="removeEvidence()">{{ t.evidenceRemove }}</button></p>
              }
            </div>
            <div class="ww-field" [class.is-invalid]="err()['issuer']">
              <label for="q-issuer">{{ t.issuer }} <span class="ww-req">{{ s.common.optional }}</span></label>
              <input id="q-issuer" name="issuer" class="ww-input" maxlength="200" [(ngModel)]="issuer" [attr.aria-invalid]="!!err()['issuer']" [attr.aria-describedby]="err()['issuer'] ? 'q-issuer-e' : null" />
              @if (err()['issuer']) { <span class="ww-error" id="q-issuer-e">{{ err()['issuer'] }}</span> }
            </div>
            <div class="ww-field" [class.is-invalid]="err()['issuedOn']">
              <label for="q-issued">{{ t.issuedOn }} <span class="ww-req">{{ s.common.optional }}</span></label>
              <input id="q-issued" name="issued" class="ww-input" type="date" [(ngModel)]="issuedOn" [attr.aria-invalid]="!!err()['issuedOn']" [attr.aria-describedby]="err()['issuedOn'] ? 'q-issued-e' : null" />
              @if (err()['issuedOn']) { <span class="ww-error" id="q-issued-e">{{ err()['issuedOn'] }}</span> }
            </div>
            <!-- Run 12 R4 (SAF-36): the evaluation date; the server answers evaluated_on_required (here) and qualification_validity_exceeds_maximum (at the expiry) -->
            <div class="ww-field" [class.is-invalid]="err()['evaluatedOn']">
              <label for="q-evaluated">{{ q4.evaluatedOn }} <span class="ww-req">{{ s.common.optional }}</span></label>
              <input id="q-evaluated" name="evaluatedOn" class="ww-input" type="date" [value]="evaluatedOn()" (input)="evaluatedOn.set($any($event.target).value)" (change)="evaluatedOn.set($any($event.target).value)"
                [attr.aria-invalid]="!!err()['evaluatedOn']" [attr.aria-describedby]="'q-evaluated-h' + (evaluatedCap() ? ' q-evaluated-cap' : '') + (err()['evaluatedOn'] ? ' q-evaluated-e' : '')" />
              <span class="ww-hint" id="q-evaluated-h">{{ q4.evaluatedOnHint }}</span>
              @if (evaluatedCap()) { <span class="ww-hint" id="q-evaluated-cap">{{ evaluatedCap() }}</span> }
              @if (err()['evaluatedOn']) { <span class="ww-error" id="q-evaluated-e">{{ err()['evaluatedOn'] }}</span> }
            </div>
            <div class="ww-field" [class.is-invalid]="err()['expiresOn']">
              <label for="q-expires">{{ t.expiresOn }} <span class="ww-req">{{ selectedType()?.requiresExpiry ? s.common.required : s.common.optional }}</span></label>
              <input id="q-expires" name="expires" class="ww-input" type="date" [(ngModel)]="expiresOn" [attr.aria-invalid]="!!err()['expiresOn']" [attr.aria-describedby]="err()['expiresOn'] ? 'q-expires-e' : null" />
              @if (err()['expiresOn']) { <span class="ww-error" id="q-expires-e">{{ err()['expiresOn'] }}</span> }
            </div>
            <div class="ww-field"><label for="q-scope-kind">{{ q4.scopeKind }} <span class="ww-req">{{ s.common.optional }}</span></label>
              <select id="q-scope-kind" name="scopeKind" class="ww-select" aria-describedby="q-scope-h" (change)="setScopeKind($any($event.target).value)">
                <option value="" [selected]="!scopeKind()">{{ q4.noScope }}</option>
                @for (k of scopeKinds; track k) { <option [value]="k" [selected]="scopeKind() === k">{{ scopeKindText(k) }}</option> }
              </select><span class="ww-hint" id="q-scope-h">{{ q4.scopeHint }}</span></div>
            @if (scopeKind()) {
              <div class="ww-field" [class.is-invalid]="err()['scopeRefId']"><label for="q-scope-target">{{ q4.target }} <span class="ww-req">{{ s.common.required }}</span></label>
                <select id="q-scope-target" name="scopeRefId" class="ww-select" (change)="scopeRefId.set($any($event.target).value)">
                  <option value="" [selected]="!scopeRefId()">{{ q4.chooseTarget }}</option>
                  @for (x of targetChoices(); track x.id) { <option [value]="x.id" [selected]="scopeRefId() === x.id">{{ x.name }}</option> }
                </select>@if (err()['scopeRefId']) { <span class="ww-error">{{ err()['scopeRefId'] }}</span> }</div>
              <div class="ww-field" [class.is-invalid]="err()['scopeRevision']"><label for="q-scope-rev">{{ q4.revision }} <span class="ww-req">{{ s.common.optional }}</span></label>
                <input id="q-scope-rev" name="scopeRevision" class="ww-input" type="number" min="1" step="1" inputmode="numeric" [value]="scopeRevision()" (input)="scopeRevision.set($any($event.target).value)" />
                @if (err()['scopeRevision']) { <span class="ww-error">{{ err()['scopeRevision'] }}</span> }</div>
            }
            <div class="ww-field"><label for="q-role">{{ q4.role }} <span class="ww-req">{{ s.common.optional }}</span></label>
              <select id="q-role" name="roleCode" class="ww-select" (change)="roleCode.set($any($event.target).value)">
                <option value="" [selected]="!roleCode()">{{ q4.chooseRole }}</option>
                @for (r of roleCodes; track r) { <option [value]="r" [selected]="roleCode() === r">{{ roleName(r) }}</option> }
              </select></div>
            <div class="ww-field"><label for="q-assessor">{{ q4.assessor }} <span class="ww-req">{{ s.common.optional }}</span></label>
              <select id="q-assessor" name="assessorUserId" class="ww-select" (change)="assessorId.set($any($event.target).value)">
                <option value="" [selected]="!assessorId()">{{ q4.chooseAssessor }}</option>
                @for (u of assessorChoices(); track u.id) { <option [value]="u.id" [selected]="assessorId() === u.id">{{ u.name }}</option> }
              </select></div>
            <div class="ww-field"><label for="q-ended">{{ q4.endedOn }} <span class="ww-req">{{ s.common.optional }}</span></label>
              <input id="q-ended" name="endedOn" class="ww-input" type="date" [value]="endedOn()" (input)="endedOn.set($any($event.target).value)" /></div>
            <div class="ww-check"><input type="checkbox" id="q-verified" name="verified" [(ngModel)]="verified" /><label for="q-verified">{{ t.verifiedCheck }}</label></div>
            <div class="ww-formfoot">
              <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ busy() ? c.saving : t.save }}</button>
              <button type="button" class="ww-btn" (click)="closeForm()">{{ s.common.cancel }}</button>
            </div>
          </form>
        }
        <p class="ww-hint">{{ t.hint }}</p>
      }
    </section>
  `,
})
export class UserQualificationsSection implements OnInit {
  readonly s = en;
  readonly t = idn.quals;
  readonly c = idn.common;
  readonly session = inject(Session);
  private readonly api = inject(Api);
  private readonly ops = new OperationIds(); // Run 9 R4: X-Client-Operation-Id per submit
  private readonly dialog = inject(MatDialog);
  private readonly saved = inject(Saved);
  private readonly dirty = inject(DirtyTracker);
  private readonly drafts = inject(Drafts);
  private readonly router = inject(Router);
  readonly qualFormKey = QUALIFICATION_FORM_KEY;
  /** Run 14 R6 (REF-59): the open suspend or reinstate dialog, the status history shown and its reload counter. */
  readonly r6 = idnR6.status;
  readonly statusAction = signal<{ q: Qualification; action: 'suspend' | 'reinstate' } | null>(null);
  readonly statusHistoryOf = signal<Qualification | null>(null);
  readonly historyVersion = signal(0);
  /** C-03: the evidence file chosen for the next save (held in memory, never stored). */
  private evidence: File | null = null;
  readonly userId = input.required<string>();
  readonly userName = input('');
  /** A deactivated user is read only here too. */
  readonly locked = input(false);
  readonly items = signal<Qualification[]>([]);
  readonly types = signal<QualificationType[]>([]);
  readonly loading = signal(true);
  readonly error = signal<ApiError | null>(null);
  readonly actionError = signal<ApiError | null>(null);
  readonly notice = signal<string | null>(null);
  readonly formOpen = signal(false);
  readonly editing = signal<Qualification | null>(null);
  readonly err = signal<Record<string, string>>({});
  readonly conflict = signal(false);
  readonly busy = signal(false);
  readonly openHistory = signal<string | null>(null);
  readonly history = signal<QualificationHistoryRow[] | null>(null);
  readonly historyError = signal<ApiError | null>(null);
  readonly typeIdSig = signal('');
  // Run 9 R4 (PEN-29, AM-04): scope, role, assessor, ended date; the End form
  readonly q4 = r4.quals;
  readonly scopeKinds = ['document', 'pack_record', 'asset_class'];
  readonly roleCodes = ['authorized', 'affected', 'other'];
  readonly scopeKind = signal('');
  readonly scopeRefId = signal('');
  readonly scopeRevision = signal('');
  readonly roleCode = signal('');
  readonly assessorId = signal('');
  readonly endedOn = signal('');
  readonly evaluatedOn = signal(''); // Run 12 R4 (SAF-36)
  readonly targets = signal<Ref[]>([]);
  readonly people = signal<Ref[]>([]);
  readonly formError = signal<string | null>(null);
  readonly ending = signal<Qualification | null>(null);
  readonly endOn = signal('');
  readonly endReason = signal('');
  readonly endErr = signal<Record<string, string>>({});
  readonly endError = signal<string | null>(null);
  /** The scope target and the assessor of the qualification being edited stay choices even when the lookup does not list them. */
  readonly targetChoices = computed(() => {
    const q = this.editing();
    const list = this.targets();
    if (!q?.scopeRefId || q.scopeKind !== this.scopeKind() || list.some((x) => x.id === q.scopeRefId)) return list;
    return [...list, { id: q.scopeRefId, name: q.scopeRefName ?? q.scopeRefId }];
  });
  readonly assessorChoices = computed(() => {
    const q = this.editing();
    const list = this.people();
    if (!q?.assessorUserId || list.some((x) => x.id === q.assessorUserId)) return list;
    return [...list, { id: q.assessorUserId, name: q.assessorName ?? q.assessorUserId }];
  });
  readonly day = day;
  readonly when = when;
  certificateNumber = '';
  issuer = '';
  issuedOn = '';
  expiresOn = '';
  verified = false;

  get typeId(): string {
    return this.typeIdSig();
  }
  set typeId(v: string) {
    this.typeIdSig.set(v);
  }

  readonly canAdd = computed(() => !this.locked() && this.session.can('qualifications.create'));
  /** Run 12 R1e (SAF-34): the printable training record of a qualification (/admin/identity/qualifications/:id/print). */
  readonly trainingRecordLabel = saf.trainingRecord.heading;
  readonly canEdit = computed(() => !this.locked() && this.session.can('qualifications.edit'));
  /** Run 14 R6 (REF-59, spec 6): suspend and reinstate need qualifications.administer (the server decides; person-only types refuse a non-person). */
  readonly canAdminister = computed(() => !this.locked() && this.session.can('qualifications.administer'));
  readonly selectedType = computed(() => this.types().find((ty) => ty.id === this.typeIdSig()) ?? null);
  /** Run 12 R4b (F808, SAF-36): the cap hint of the chosen type, its months from QualificationTypeView (pack data); empty for an uncapped type. */
  readonly evaluatedCap = computed(() => {
    const months = this.selectedType()?.maxValidityMonths;
    return months === null || months === undefined ? '' : fmt(this.q4.evaluatedCap, { months: String(months) });
  });
  readonly guidance = computed(() => (this.selectedType()?.issuerGuidance ? fmt(idn.quals.guidance, { text: this.selectedType()!.issuerGuidance }) : ''));
  /** Active types, plus the current type of the qualification being edited even if it has since been made inactive. */
  readonly typeChoices = computed(() => this.types().filter((ty) => ty.status === 'active' || ty.id === this.editing()?.qualificationTypeId));

  daysLeft = (q: Qualification) => fmt(idn.quals.daysLeft, { days: q.daysToExpiry });
  verifiedText = (q: Qualification) => (q.verifiedByName ? fmt(idn.quals.verifiedBy, { name: q.verifiedByName, date: day(q.verifiedOn) }) : idn.quals.notVerified);
  showText = (q: Qualification) => fmt(idn.quals.showHistory, { type: q.typeName });
  hideText = (q: Qualification) => fmt(idn.quals.hideHistory, { type: q.typeName });
  historyCaption = (q: Qualification) => fmt(idn.quals.historyCaption, { type: q.typeName });
  editTitle = () => fmt(idn.quals.formEdit, { type: this.editing()?.typeName ?? '' });
  scopeKindText = (k: string) => r4.scopeKinds[k] ?? k;
  roleName = (r: string) => r4.roles[r] ?? r;
  roleText = (q: Qualification) => (q.roleCode ? this.roleName(q.roleCode) : idn.common.dash);
  statusLabel = (q: Qualification) => r4.statuses[q.status] ?? idn.quals.statuses[q.status] ?? q.status;
  endedText = (q: Qualification) => `${r4.quals.endedOn} ${day(q.endedOn)}`;
  retrainingText = (q: Qualification) => fmt(r4.quals.retraining, { rev: q.retrainingForRevision });
  endLabel = (q: Qualification) => fmt(r4.quals.endLabel, { type: q.typeName });
  endTitle = (q: Qualification) => fmt(r4.quals.endTitle, { type: q.typeName });
  scopeText(q: Qualification): string {
    if (!q.scopeKind) return idn.common.dash;
    const name = q.scopeRefName ?? q.scopeRefId ?? r4.scopeKinds[q.scopeKind] ?? q.scopeKind;
    return q.scopeRevision ? fmt(r4.quals.scopeText, { name, rev: q.scopeRevision }) : name;
  }

  setScopeKind(k: string): void {
    this.scopeKind.set(k);
    this.scopeRefId.set('');
    this.targets.set([]);
    if (k) void scopeTargets(this.api, k).then((l) => this.scopeKind() === k && this.targets.set(l));
  }

  startEnd(q: Qualification): void {
    this.closeForm();
    this.endOn.set('');
    this.endReason.set('');
    this.endErr.set({});
    this.endError.set(null);
    this.ending.set(q);
    focusSoon('q-end-h');
  }

  closeEnd(): void {
    this.ending.set(null);
    this.dirty.clear('qualification-end');
  }

  /** PEN-29-AC4: ending a qualification records the date and a reason (the server refuses an end before the issue date). */
  async end(q: Qualification): Promise<void> {
    const e: Record<string, string> = {};
    if (!this.endOn()) e['endedOn'] = r4.quals.endedOnRequired;
    if (this.endReason().trim().length < 3) e['reason'] = r4.common.reasonRequired;
    this.endErr.set(e);
    if (Object.keys(e).length || this.busy()) return;
    this.busy.set(true);
    this.endError.set(null);
    try {
      await this.ops.run('qualification-end', (h) => this.api.post(`/qualifications/${q.id}/end`, { endedOn: this.endOn(), reason: this.endReason().trim() }, h));
      this.closeEnd();
      this.notice.set(r4.quals.endedNotice);
      await this.load();
    } catch (x) {
      this.endError.set(sentence(x, r4.common.failed));
    } finally {
      this.busy.set(false);
    }
  }

  ngOnInit(): void {
    void this.load().then(() => this.resumeDraft());
  }

  /** C-04: values typed before an idle timeout open the form again (for the same qualification, or a new one). */
  private async resumeDraft(): Promise<void> {
    const me = this.session.me();
    if (!me || this.formOpen()) return;
    const draft = this.drafts.peek(me.organization.id, me.user.id, this.router.url, QUALIFICATION_FORM_KEY);
    if (!draft) return;
    const q = draft.context && draft.context !== 'new' ? this.items().find((x) => x.id === draft.context) ?? null : null;
    if (draft.context && draft.context !== 'new' && !q) return;
    await this.open(q);
  }

  /** C-03: the chosen evidence file (one file; types and size are checked by the server). */
  pickEvidence(e: Event): void {
    this.evidence = (e.target as HTMLInputElement).files?.[0] ?? null;
  }

  evidenceUrl(q: Qualification): string {
    return `/api/v1/users/${this.userId()}/qualifications/${q.id}/evidence`;
  }

  evidenceText(ev: { name: string; sizeBytes: number; uploadedAt: string }): string {
    const size = ev.sizeBytes >= 1024 * 1024 ? `${(ev.sizeBytes / (1024 * 1024)).toFixed(1)} MB` : `${(ev.sizeBytes / 1024).toFixed(1)} KB`;
    return fmt(idn.quals.evidenceAttached, { name: ev.name, size, date: day(ev.uploadedAt) });
  }

  /** C-03: clear the evidence link (the stored file is kept); refused by the server when nothing else satisfies the type. */
  async removeEvidence(): Promise<void> {
    const q = this.editing();
    if (!q) return;
    this.busy.set(true);
    try {
      const updated = await this.api.post<Qualification>(`/users/${this.userId()}/qualifications/${q.id}/evidence/remove`, { rowVersion: q.rowVersion });
      this.editing.set(updated);
      this.err.set({});
      await this.load();
    } catch (x) {
      const ex = x as ApiError;
      if (ex.kind === 'validation') this.err.set(ex.fieldErrors());
      else if (ex.status === 412) this.conflict.set(true);
      else this.actionError.set(ex);
    } finally {
      this.busy.set(false);
    }
  }

  async load(): Promise<void> {
    this.loading.set(true);
    this.error.set(null);
    try {
      this.items.set(await this.api.get<Qualification[]>(`/users/${this.userId()}/qualifications`));
    } catch (e) {
      this.error.set(e as ApiError);
    } finally {
      this.loading.set(false);
    }
  }

  private async loadTypes(): Promise<void> {
    if (!this.types().length) this.types.set(await this.api.get<QualificationType[]>('/qualification-types'));
  }

  async startAdd(): Promise<void> {
    await this.open(null);
  }

  async startEdit(q: Qualification): Promise<void> {
    await this.open(q);
  }

  private async open(q: Qualification | null): Promise<void> {
    this.actionError.set(null);
    try {
      await this.loadTypes();
    } catch (e) {
      this.actionError.set(e as ApiError);
      return;
    }
    this.editing.set(q);
    this.typeId = q?.qualificationTypeId ?? '';
    this.certificateNumber = q?.certificateNumber ?? '';
    this.issuer = q?.issuer ?? '';
    this.issuedOn = q?.issuedOn ?? '';
    this.expiresOn = q?.expiresOn ?? '';
    this.verified = !!q?.verifiedByName;
    this.ending.set(null);
    this.formError.set(null);
    this.scopeKind.set(q?.scopeKind ?? '');
    this.scopeRefId.set(q?.scopeRefId ?? '');
    this.scopeRevision.set(q?.scopeRevision !== null && q?.scopeRevision !== undefined ? String(q.scopeRevision) : '');
    this.roleCode.set(q?.roleCode ?? '');
    this.assessorId.set(q?.assessorUserId ?? '');
    this.endedOn.set(q?.endedOn ?? '');
    this.evaluatedOn.set(q?.evaluatedOn ?? ''); // Run 12 R4 (SAF-36): empty when the server does not send it
    this.targets.set([]);
    const kind = this.scopeKind();
    if (kind) void scopeTargets(this.api, kind).then((l) => this.scopeKind() === kind && this.targets.set(l));
    if (!this.people().length) void refs(this.api, '/users', { status: 'active', pageSize: 100 }).then((l) => this.people.set(l));
    this.err.set({});
    this.conflict.set(false);
    this.notice.set(null);
    this.formOpen.set(true);
    focusSoon('q-form-h');
  }

  closeForm(): void {
    this.formOpen.set(false);
    this.editing.set(null);
    // UX1 Cancel lead: a closed form can lose nothing, so its unsaved key goes too (local fix; no app-wide listener)
    this.dirty.clear(QUALIFICATION_FORM_KEY);
    this.drafts.drop(QUALIFICATION_FORM_KEY); // C-04 and UX1 Cancel AC4: nothing typed here is restored later
    this.evidence = null;
  }

  async reloadEditing(): Promise<void> {
    const id = this.editing()?.id;
    await this.load();
    await this.open(this.items().find((q) => q.id === id) ?? null);
  }

  async save(overwrite: boolean): Promise<void> {
    const e: Record<string, string> = {};
    const type = this.selectedType();
    if (!type) e['qualificationTypeId'] = idn.quals.typeRequired;
    if (type?.requiresEvidence && !this.certificateNumber.trim() && !this.evidence && !this.editing()?.evidenceFile) e['certificateNumber'] = idn.quals.evidenceRequired;
    if (type?.requiresExpiry && !this.expiresOn) e['expiresOn'] = idn.quals.expiryRequired;
    else if (this.issuedOn && this.expiresOn && this.expiresOn < this.issuedOn) e['expiresOn'] = idn.quals.expiryBeforeIssue;
    if (this.scopeKind() && !this.scopeRefId()) e['scopeRefId'] = r4.quals.targetRequired;
    const rev = this.scopeRevision().trim();
    if (this.scopeKind() && rev && !(/^\d+$/.test(rev) && Number(rev) >= 1)) e['scopeRevision'] = r4.quals.revisionInvalid;
    this.err.set(e);
    if (Object.keys(e).length) {
      focusSoon('q-summary');
      return;
    }
    this.busy.set(true);
    this.actionError.set(null);
    this.formError.set(null);
    try {
      const q = this.editing();
      let rowVersion = q?.rowVersion ?? null;
      if (overwrite && q) rowVersion = (await this.api.get<Qualification>(`/qualifications/${q.id}`)).rowVersion;
      const body = {
        qualificationTypeId: this.typeId, certificateNumber: this.certificateNumber.trim() || null, issuer: this.issuer.trim() || null,
        issuedOn: this.issuedOn || null, expiresOn: this.expiresOn || null, verified: this.verified, rowVersion,
        // Run 9 R4 (PEN-29): sent only when set, so a type-level qualification keeps its Run 1 body
        ...this.scopeFields(q),
      };
      this.conflict.set(false);
      // C-03: with a chosen file the same fields travel as multipart ("data" plus "file"); without one, JSON as before
      let payload: unknown = body;
      if (this.evidence) {
        const fd = new FormData();
        fd.append('data', JSON.stringify(body));
        fd.append('file', this.evidence, this.evidence.name);
        payload = fd;
      }
      if (q) await this.api.put(`/qualifications/${q.id}`, payload);
      else await this.api.post(`/users/${this.userId()}/qualifications`, payload);
      this.closeForm();
      this.notice.set(idn.quals.savedNotice);
      this.saved.saved(fmt(idn.ux.qualSaved, { type: this.selectedType()?.name ?? q?.typeName ?? '', person: this.userName() }));
      await this.load();
    } catch (x) {
      const ex = x as ApiError;
      if (ex.status === 412) {
        this.conflict.set(true);
        focusSoon('ww-conflict');
      } else if (ex.kind === 'validation') {
        const fe = ex.fieldErrors();
        this.err.set(fe);
        // a coded refusal (an unknown scope revision, an end before the issue date) names no field: its sentence is shown in the form
        if (!Object.keys(fe).length) this.formError.set(sentence(ex, r4.common.failed));
        focusSoon('q-summary');
      } else this.actionError.set(ex);
    } finally {
      this.busy.set(false);
    }
  }

  /** The R4 fields of the save body: present only when set (or when the qualification being edited already had them). */
  private scopeFields(q: Qualification | null): Record<string, unknown> {
    const out: Record<string, unknown> = {};
    const kind = this.scopeKind();
    if (kind || q?.scopeKind) {
      out['scopeKind'] = kind || null;
      out['scopeRefId'] = kind ? this.scopeRefId() || null : null;
      const rev = this.scopeRevision().trim();
      out['scopeRevision'] = kind && rev ? Number(rev) : null;
    }
    if (this.roleCode() || q?.roleCode) out['roleCode'] = this.roleCode() || null;
    if (this.assessorId() || q?.assessorUserId) out['assessorUserId'] = this.assessorId() || null;
    if (this.endedOn() || q?.endedOn) out['endedOn'] = this.endedOn() || null;
    if (this.evaluatedOn() || q?.evaluatedOn) out['evaluatedOn'] = this.evaluatedOn() || null; // Run 12 R4 (SAF-36)
    if (q?.basis !== undefined && q?.basis !== null) out['basis'] = q.basis;
    if (q?.attestations !== undefined && q?.attestations !== null) out['attestations'] = q.attestations;
    return out;
  }

  /** Run 14 R6: a stored suspend or reinstate reloads the list and shows the qualification's status history. */
  async statusDone(q: Qualification, stored: boolean): Promise<void> {
    this.statusAction.set(null);
    if (!stored) return;
    await this.load();
    this.statusHistoryOf.set(this.items().find((x) => x.id === q.id) ?? q);
    this.historyVersion.update((v) => v + 1);
  }

  async revoke(q: Qualification): Promise<void> {
    const reason = await confirmWith(this.dialog, {
      title: fmt(idn.quals.revokeTitle, { type: q.typeName, person: this.userName() }), body: idn.quals.revokeBody,
      records: [`${q.typeName}${q.certificateNumber ? ' (' + q.certificateNumber + ')' : ''}`], confirmLabel: idn.quals.revoke, danger: true, reasonLabel: en.common.reason,
    });
    if (typeof reason !== 'string') return;
    this.actionError.set(null);
    try {
      await this.api.post(`/qualifications/${q.id}/revoke`, { reason });
      await this.load();
    } catch (e) {
      this.actionError.set(e as ApiError);
    }
  }

  async toggleHistory(q: Qualification): Promise<void> {
    if (this.openHistory() === q.id) {
      this.openHistory.set(null);
      return;
    }
    this.openHistory.set(q.id);
    this.history.set(null);
    this.historyError.set(null);
    try {
      this.history.set(await this.api.get<QualificationHistoryRow[]>(`/qualifications/${q.id}/history`));
    } catch (e) {
      this.historyError.set(e as ApiError);
    }
  }
}

/** IP allow-list section of scr-idn-user-detail (PLT-19): the person's own ranges, added and deactivated by an administrator. */
@Component({
  selector: 'ww-user-ip-ranges',
  imports: [StateBanner, IpRangesPanel],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <section class="ww-card" id="t-ip" aria-labelledby="t-ip-h">
      <h2 id="t-ip-h">{{ t.title }}</h2>
      <ww-state [error]="error()" [what]="t.title" [whatData]="t.title" (retry)="load()" />
      @if (ranges(); as r) {
        <ww-idn-ip-ranges [ranges]="r" [addPath]="'/users/' + userId() + '/ip-ranges'" [canEdit]="session.can('users.administer')" [locked]="locked()"
          [showSource]="true" [hint]="t.userHint" idPrefix="u-ip" (changed)="load()" />
      } @else if (!error()) {
        <div class="ww-loading" role="status">{{ s.common.loading }}</div>
      }
    </section>
  `,
})
export class UserIpRangesSection implements OnInit {
  readonly s = en;
  readonly t = idn.ip;
  readonly session = inject(Session);
  private readonly api = inject(Api);
  readonly userId = input.required<string>();
  readonly locked = input(false);
  readonly ranges = signal<IpRange[] | null>(null);
  readonly error = signal<ApiError | null>(null);

  ngOnInit(): void {
    void this.load();
  }

  async load(): Promise<void> {
    this.error.set(null);
    try {
      this.ranges.set(await this.api.get<IpRange[]>(`/users/${this.userId()}/ip-ranges`));
    } catch (e) {
      this.error.set(e as ApiError);
    }
  }
}
