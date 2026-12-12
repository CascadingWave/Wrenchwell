import { ChangeDetectionStrategy, ChangeDetectorRef, Component, OnInit, computed, inject, signal } from '@angular/core';
import { Title } from '@angular/platform-browser';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { DirtyTracker } from '../../shell/dirty';
import { Icon } from '../../shell/icons';
import { StatusBadge } from '../../shell/table/status-badge';
import { Toast } from '../../shell/toast';
import { StateBanner } from '../../shell/ui';
import { localInZone, zonedToMs } from '../assets/models';
import { uuidv7 } from '../work-orders/client-id';
import { WoDialog } from '../work-orders/dialog';
import { OpApi } from '../work-orders/op-api';
import { INS_ADDENDUM_FORM, INS_RESULT_FORM, INS_SCHEDULE_FORM } from './form-keys';
import { INS_ACTIONS, InspectionView, addendumKindText, insStateText, insStateTone, resultText } from './ins-models';
import { ins } from './ins-strings';
import { problemErrors, refusalOf } from './pm-models';

/** Result form draft (ins-result). Result and "performed by" have no default (spec 7.2). */
interface ResultDraft {
  result: string; performedOn: string; byKind: string; inspectorName: string; company: string; qualification: string; certNumber: string; certExpiry: string;
  findingNote: string; severity: string; outOfService: boolean; note: string; reason: string;
}
const EMPTY_RESULT: ResultDraft = {
  result: '', performedOn: '', byKind: '', inspectorName: '', company: '', qualification: '', certNumber: '', certExpiry: '', findingNote: '', severity: '',
  outOfService: false, note: '', reason: '',
};
/** The field id of each server field of the result (422 messages at their field). */
const RESULT_IDS: Record<string, string> = {
  result: 'ir-result', performedLocalDate: 'ir-perf', performedByKind: 'ir-by', inspectorName: 'ir-name', inspectorCompany: 'ir-co', inspectorUserId: 'ir-by',
  inspectorQualificationRef: 'ir-qual', certificateNumber: 'ir-num', certificateExpiryLocalDate: 'ir-exp', certificateFileId: 'ir-file', findingNote: 'ir-find',
  findingLevel: 'ir-sev', note: 'ir-note', reason: 'ir-reason',
};
const ADDENDUM_IDS: Record<string, string> = { kind: 'ia-kind', effectiveLocalDate: 'ia-eff', reason: 'ia-reason', fileId: 'ia-file' };

/**
 * scr-ins-tracker-detail (/scheduling/inspections/:id; WOM-50, PMS-21, PMS-22; forks K79, K80, K88, K89). Rulings F30-F35: the mockup's
 * layout (state banner, the summary chip bar and key/value list, Documents as the certificate section, Reminders, the result form keyed
 * ins-result) with the binding spec fields in the nearest section: requirement version, citation, hard maximum, "Valid through (derived)" and
 * "Next due (derived)" from the server (the browser computes no date), performed by (internal / contractor with company), qualification,
 * severity and finding note for a fail, "ask to take the asset out of service", and a reason for a result recorded before the work order is
 * completed (K79 IS4). Result has no preselected value (spec 7.2). The certificate file is uploaded through the existing order file route
 * (POST /work-orders/{workOrderId}/attachments; its fileId is the certificateFileId) before the result is posted. A Sealed or Failed item is
 * read only: addenda only (dialog ins-addendum: certificate attached, note, or a correction that a different person with scheduling.approve
 * makes; the recorder is shown it disabled with the reason, K88). Nobody can cancel an inspection: there is no such control. The Reminders
 * section shows the count sent; a fail shows the follow-up work order and the retest.
 * R5c (K97): a pass is Passed until a DIFFERENT person with scheduling.approve presses "Seal" (allowed action seal; POST .../seal with the
 * row version); the recorder, or a user without the allowed action, sees Seal disabled with the reason. "Schedule" (allowed action schedule)
 * opens the dialog ins-schedule (start and end in the site zone, end after start, optional reason; POST .../schedule).
 */
@Component({
  selector: 'ww-ins-detail',
  imports: [RouterLink, StatusBadge, StateBanner, Icon, WoDialog],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`
    .id-grid{display:grid;gap:var(--ww-s3)}
    .id-flags{display:inline-flex;flex-wrap:wrap;gap:var(--ww-s1)}
    dd,td,p{overflow-wrap:anywhere}
    @media (max-width:480px){.ww-formfoot{flex-direction:column;align-items:stretch}}
  `],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li>{{ c.crumb }}</li><li><a routerLink="/scheduling/inspections">{{ c.inspections }}</a></li>
      <li aria-current="page">{{ view()?.number ?? '' }}</li></ol></nav>
    @if (loadError(); as e) {
      <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ c.inspections }}</h1></div></div>
      @if (e.kind === 'denied') {
        <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
          <div><h2>{{ d.deniedTitle }}</h2><p>{{ d.deniedBody }}</p></div></div>
      } @else if (e.kind === 'not-found') { <div class="ww-empty"><h2>{{ d.notFound }}</h2></div> }
      @else { <ww-state [error]="e" [what]="d.what" (retry)="load()" /> }
    } @else if (view(); as v) {
      <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ v.number }} {{ v.requirementName ?? '' }}</h1><p class="ww-sub">{{ d.intro }}</p></div></div>
      @if (v.state === 'sealed') {
        <div class="ww-banner ww-banner--locked" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9888;</span>
          <div><h2>{{ fmtDate(d.sealedTitle, sealedDate(v)) }}</h2><p>{{ d.sealedBody }}</p></div></div>
      } @else if (v.state === 'passed') {
        <div class="ww-banner ww-banner--info" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9432;</span>
          <div><h2>{{ fmtDate(d.passedTitle, v.performedLocalDate ?? '') }}</h2><p>{{ d.passedBody }}</p></div></div>
      } @else if (v.state === 'failed') {
        <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
          <div><h2>{{ fmtDate(d.failedTitle, v.performedLocalDate ?? '') }}</h2><p>{{ d.failedBody }}</p></div></div>
      } @else if (v.overdue) {
        <div class="ww-banner ww-banner--hold" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9650;</span>
          <div><h2>{{ fmtDate(d.overdueTitle, v.dueLocalDate ?? '') }}</h2><p>{{ d.overdueBody }}</p></div></div>
      }
      @if (v.expired) {
        <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
          <div><h2>{{ fmtDate(d.expiredTitle, v.certificateExpiryLocalDate ?? '') }}</h2><p>{{ d.expiredBody }}</p></div></div>
      }
      @if (banner(); as b) {
        <div class="ww-banner ww-banner--error" role="alert" id="id-fail" tabindex="-1"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
          <div><h2>{{ b.title }}</h2>@for (m of b.lines; track $index) { <p>{{ m }}</p> }</div></div>
      }

      <section class="ww-card" aria-labelledby="id-sum-h">
        <h2 id="id-sum-h">{{ d.summary }}</h2>
        <div class="ww-chipbar"><span class="ww-chipbar-lbl">{{ v.number }}</span>{{ ' ' }}<ww-status-badge [label]="stateWord(v.state)" [tone]="tone(v.state)" />
          @if (v.overdue || v.expired) {
            <span class="id-flags">{{ ' ' }}
              @if (v.overdue) { <span class="ww-chip ww-chip--danger"><ww-icon name="clock" cls="ww-ico--sm" />{{ f.overdue }}</span> }
              @if (v.expired) { <span class="ww-chip ww-chip--danger"><ww-icon name="x" cls="ww-ico--sm" />{{ f.expired }}</span> }
            </span>
          }
          @if (v.pmScheduleId) { {{ ' ' }}<span class="ww-chip ww-chip--warning">{{ d.regulatedChip }}</span> }</div>
        <dl class="ww-kv">
          <dt>{{ d.requirement }}</dt><dd>{{ v.requirementName || c.dash }}@if (v.requirementVersion) { {{ ' (' + versionText(v.requirementVersion) + ')' }} }</dd>
          <dt>{{ d.authority }}</dt><dd>{{ v.authority || c.dash }}</dd>
          @if (v.citation) { <dt>{{ d.citation }}</dt><dd>{{ v.citation }}</dd> }
          @if (v.requirementText) { <dt>{{ d.requirementText }}</dt><dd>{{ v.requirementText }}</dd> }
          @if (v.assetId) { <dt>{{ d.asset }}</dt><dd><a class="ww-rec" [routerLink]="['/assets', v.assetId]">{{ v.assetLabel || v.assetId }}</a></dd> }
          @if (v.locationName) { <dt>{{ d.location }}</dt><dd>{{ v.locationName }}</dd> }
          @if (v.pmScheduleId) { <dt>{{ d.pm }}</dt><dd><a class="ww-rec" [routerLink]="['/scheduling/pm', v.pmScheduleId]">{{ v.pmNumber || v.pmScheduleId }}</a></dd> }
          @if (v.workOrderId) { <dt>{{ d.workOrder }}</dt><dd><a class="ww-rec" [routerLink]="['/work-orders', v.workOrderId]">{{ v.workOrderNumber || v.workOrderId }}</a></dd> }
          <dt>{{ d.due }}</dt><dd>{{ zoned(v, v.dueLocalDate) }}</dd>
          @if (v.hardMaxLocalDate) { <dt>{{ d.hardMax }}</dt><dd>{{ zoned(v, v.hardMaxLocalDate) }}</dd> }
          @if (v.scheduledStart) { <dt>{{ d.scheduled }}</dt><dd>{{ v.scheduledStart }}</dd> }
          <dt>{{ d.state }}</dt><dd>{{ stateWord(v.state) }}</dd>
          <dt>{{ d.source }}</dt><dd>{{ sourceText(v.source) }}</dd>
          <dt>{{ d.certificateRequired }}</dt><dd>{{ v.certificateRequired ? c.yes : c.no }}</dd>
        </dl>
        @if (canSchedule()) {
          <div class="ww-actions"><button type="button" class="ww-btn" id="id-sched" (click)="openSchedule()">{{ sc.open }}</button></div>
        }
        @if (v.state === 'passed') {
          <div class="ww-actions">
            @if (canSeal()) {
              <button type="button" class="ww-btn ww-btn--primary" id="id-seal" [disabled]="sealBusy()" (click)="seal()">{{ d.seal }}</button>
              @if (sealBusy()) { <span class="ww-loading" role="status">{{ d.sealing }}</span> }
            } @else {
              <button type="button" class="ww-btn ww-btn--primary" id="id-seal" disabled aria-describedby="id-seal-why">{{ d.seal }}</button>
              <span class="ww-btn-why" id="id-seal-why">{{ sealWhy() }}</span>
            }
          </div>
        }
      </section>

      @if (v.result || v.certificateNumber || v.validThroughLocalDate) {
        <section class="ww-card" aria-labelledby="id-cert-h">
          <h2 id="id-cert-h">{{ d.certificate }}</h2>
          <dl class="ww-kv">
            @if (v.result) { <dt>{{ d.result }}</dt><dd>{{ resultWord(v.result) }}</dd> }
            @if (v.performedLocalDate) { <dt>{{ d.performedOn }}</dt><dd>{{ zoned(v, v.performedLocalDate) }}</dd> }
            @if (v.performedByKind || v.inspectorName) { <dt>{{ d.performedBy }}</dt><dd>{{ performedByText(v) }}</dd> }
            @if (v.recordedByName) { <dt>{{ d.recordedBy }}</dt><dd>{{ v.recordedByName }}</dd> }
            @if (v.certificateNumber) { <dt>{{ d.certNumber }}</dt><dd>{{ v.certificateNumber }}</dd> }
            @if (v.certificateExpiryLocalDate) { <dt>{{ d.expires }}</dt><dd>{{ zoned(v, v.certificateExpiryLocalDate) }}</dd> }
            @if (v.validThroughLocalDate) { <dt>{{ d.validThrough }}</dt><dd>{{ zoned(v, v.validThroughLocalDate) }}</dd> }
            @if (v.nextDueLocalDate) { <dt>{{ d.nextDue }}</dt><dd>{{ zoned(v, v.nextDueLocalDate) }}</dd> }
            @if (v.certificateFileName) { <dt>{{ d.file }}</dt><dd>{{ v.certificateFileName }}</dd> }
            @if (v.findingLevel) { <dt>{{ d.severity }}</dt><dd>{{ severityText(v.findingLevel) }}</dd> }
            @if (v.failFinding) { <dt>{{ d.finding }}</dt><dd>{{ v.failFinding }}</dd> }
            @if (v.outOfServiceRequested) { <dt>{{ d.outOfService }}</dt><dd>{{ c.yes }}</dd> }
          </dl>
          @if (v.expiresBeforeNextDue) { <p class="ww-hint"><ww-icon name="alert" cls="ww-ico--sm" />{{ d.expiresBeforeNextDue }}</p> }
          @if (v.followUpWorkOrderId) {
            <p>{{ d.followUp }}: <a class="ww-rec" [routerLink]="['/work-orders', v.followUpWorkOrderId]">{{ v.followUpWorkOrderNumber || v.followUpWorkOrderId }}</a></p>
          }
          @if (v.retestInstanceId) { <p>{{ d.retest }}: <a class="ww-rec" [routerLink]="['/scheduling/inspections', v.retestInstanceId]">{{ d.openRetest }}</a></p> }
        </section>
      }

      @if (canRecord()) {
        @let rd = draft();
        @let e = errors();
        <section class="ww-card" aria-labelledby="id-res-h">
          <h2 id="id-res-h">{{ r.title }}</h2>
          <form class="ww-form" [attr.data-ww-form]="resultKey" [attr.aria-label]="r.label" (submit)="$event.preventDefault(); saveResult()" novalidate>
            <div class="id-grid">
              <div class="ww-field" [class.is-invalid]="!!e['result']"><label for="ir-result">{{ r.result }} <span class="ww-req">{{ c.req }}</span></label>
                <select class="ww-select" id="ir-result" (change)="set('result', $any($event.target).value)" aria-describedby="ir-result-e" [attr.aria-invalid]="e['result'] ? 'true' : null">
                  <option value="" [selected]="!rd.result">{{ r.chooseResult }}</option>
                  <option value="pass" [selected]="rd.result === 'pass'">{{ resultWord('pass') }}</option>
                  <option value="fail" [selected]="rd.result === 'fail'">{{ resultWord('fail') }}</option>
                </select>
                @if (e['result']) { <span class="ww-error" id="ir-result-e">{{ e['result'] }}</span> }</div>
              <div class="ww-field" [class.is-invalid]="!!e['performedLocalDate']"><label for="ir-perf">{{ performedLabel(v) }} <span class="ww-req">{{ c.req }}</span></label>
                <input class="ww-input" id="ir-perf" type="date" [value]="rd.performedOn" (input)="set('performedOn', $any($event.target).value)" (change)="set('performedOn', $any($event.target).value)"
                  aria-describedby="ir-perf-e" [attr.aria-invalid]="e['performedLocalDate'] ? 'true' : null" />
                @if (e['performedLocalDate']) { <span class="ww-error" id="ir-perf-e">{{ e['performedLocalDate'] }}</span> }</div>
              <div class="ww-field" [class.is-invalid]="!!e['performedByKind']"><label for="ir-by">{{ r.performedBy }} <span class="ww-req">{{ c.req }}</span></label>
                <select class="ww-select" id="ir-by" (change)="set('byKind', $any($event.target).value)" aria-describedby="ir-by-h ir-by-e" [attr.aria-invalid]="e['performedByKind'] ? 'true' : null">
                  <option value="" [selected]="!rd.byKind">{{ r.chooseBy }}</option>
                  <option value="internal" [selected]="rd.byKind === 'internal'">{{ byText('internal') }}</option>
                  <option value="contractor" [selected]="rd.byKind === 'contractor'">{{ byText('contractor') }}</option>
                </select>
                @if (rd.byKind === 'internal') { <span class="ww-hint" id="ir-by-h">{{ internalText() }}</span> }
                @if (e['performedByKind']) { <span class="ww-error" id="ir-by-e">{{ e['performedByKind'] }}</span> }</div>
              @if (rd.byKind === 'contractor') {
                <div class="ww-field" [class.is-invalid]="!!e['inspectorName']"><label for="ir-name">{{ r.inspectorName }} <span class="ww-req">{{ c.req }}</span></label>
                  <input class="ww-input" id="ir-name" type="text" maxlength="200" [value]="rd.inspectorName" (input)="set('inspectorName', $any($event.target).value)"
                    aria-describedby="ir-name-e" [attr.aria-invalid]="e['inspectorName'] ? 'true' : null" />
                  @if (e['inspectorName']) { <span class="ww-error" id="ir-name-e">{{ e['inspectorName'] }}</span> }</div>
                <div class="ww-field" [class.is-invalid]="!!e['inspectorCompany']"><label for="ir-co">{{ r.company }} <span class="ww-req">{{ c.req }}</span></label>
                  <input class="ww-input" id="ir-co" type="text" maxlength="200" [value]="rd.company" (input)="set('company', $any($event.target).value)"
                    aria-describedby="ir-co-e" [attr.aria-invalid]="e['inspectorCompany'] ? 'true' : null" />
                  @if (e['inspectorCompany']) { <span class="ww-error" id="ir-co-e">{{ e['inspectorCompany'] }}</span> }</div>
              }
              <div class="ww-field" [class.is-invalid]="!!e['inspectorQualificationRef']"><label for="ir-qual">{{ r.qualification }} <span class="ww-req">{{ c.opt }}</span></label>
                <input class="ww-input" id="ir-qual" type="text" maxlength="200" [value]="rd.qualification" (input)="set('qualification', $any($event.target).value)" />
                @if (e['inspectorQualificationRef']) { <span class="ww-error">{{ e['inspectorQualificationRef'] }}</span> }</div>
              <div class="ww-field" [class.is-invalid]="!!e['certificateNumber']"><label for="ir-num">{{ r.certNumber }} <span class="ww-req">{{ certReq(v) }}</span></label>
                <input class="ww-input" id="ir-num" type="text" maxlength="100" [value]="rd.certNumber" (input)="set('certNumber', $any($event.target).value)"
                  aria-describedby="ir-num-h ir-num-e" [attr.aria-invalid]="e['certificateNumber'] ? 'true' : null" />
                <span class="ww-hint" id="ir-num-h">{{ r.certHint }}</span>
                @if (e['certificateNumber']) { <span class="ww-error" id="ir-num-e">{{ e['certificateNumber'] }}</span> }</div>
              <div class="ww-field" [class.is-invalid]="!!e['certificateExpiryLocalDate']"><label for="ir-exp">{{ r.certExpiry }} <span class="ww-req">{{ certReq(v) }}</span></label>
                <input class="ww-input" id="ir-exp" type="date" [value]="rd.certExpiry" (input)="set('certExpiry', $any($event.target).value)" (change)="set('certExpiry', $any($event.target).value)"
                  aria-describedby="ir-exp-e" [attr.aria-invalid]="e['certificateExpiryLocalDate'] ? 'true' : null" />
                @if (e['certificateExpiryLocalDate']) { <span class="ww-error" id="ir-exp-e">{{ e['certificateExpiryLocalDate'] }}</span> }</div>
              <div class="ww-field" [class.is-invalid]="!!e['certificateFileId']"><label for="ir-file">{{ r.certFile }} <span class="ww-req">{{ certReq(v) }}</span></label>
                <input class="ww-input" id="ir-file" type="file" accept="application/pdf,image/*" [disabled]="!v.workOrderId" (change)="pickFile($event)"
                  aria-describedby="ir-file-h ir-file-e" [attr.aria-invalid]="e['certificateFileId'] ? 'true' : null" />
                <span class="ww-hint" id="ir-file-h">{{ v.workOrderId ? fileHint(v) : r.noOrderFile }}</span>
                @if (e['certificateFileId']) { <span class="ww-error" id="ir-file-e">{{ e['certificateFileId'] }}</span> }</div>
              @if (rd.result === 'fail') {
                <p class="ww-hint" role="status">{{ r.failWarn }}</p>
                <div class="ww-field" [class.is-invalid]="!!e['findingNote']"><label for="ir-find">{{ r.findingNote }} <span class="ww-req">{{ c.req }}</span></label>
                  <textarea class="ww-textarea" id="ir-find" rows="3" maxlength="2000" [value]="rd.findingNote" (input)="set('findingNote', $any($event.target).value)"
                    aria-describedby="ir-find-h ir-find-e" [attr.aria-invalid]="e['findingNote'] ? 'true' : null"></textarea>
                  <span class="ww-hint" id="ir-find-h">{{ r.findingHint }}</span>
                  @if (e['findingNote']) { <span class="ww-error" id="ir-find-e">{{ e['findingNote'] }}</span> }</div>
                <div class="ww-field" [class.is-invalid]="!!e['findingLevel']"><label for="ir-sev">{{ r.severity }} <span class="ww-req">{{ c.req }}</span></label>
                  <select class="ww-select" id="ir-sev" (change)="set('severity', $any($event.target).value)" aria-describedby="ir-sev-e" [attr.aria-invalid]="e['findingLevel'] ? 'true' : null">
                    <option value="" [selected]="!rd.severity">{{ r.chooseSeverity }}</option>
                    <option value="minor" [selected]="rd.severity === 'minor'">{{ severityText('minor') }}</option>
                    <option value="major" [selected]="rd.severity === 'major'">{{ severityText('major') }}</option>
                  </select>
                  @if (e['findingLevel']) { <span class="ww-error" id="ir-sev-e">{{ e['findingLevel'] }}</span> }</div>
                <div class="ww-check"><input type="checkbox" id="ir-oos" [checked]="rd.outOfService" (change)="set('outOfService', $any($event.target).checked)" />
                  <label for="ir-oos">{{ r.outOfService }}</label></div>
              }
              <div class="ww-field" [class.is-invalid]="!!e['note']"><label for="ir-note">{{ r.note }} <span class="ww-req">{{ c.opt }}</span></label>
                <textarea class="ww-textarea" id="ir-note" rows="2" maxlength="2000" [value]="rd.note" (input)="set('note', $any($event.target).value)"></textarea>
                @if (e['note']) { <span class="ww-error">{{ e['note'] }}</span> }</div>
              <div class="ww-field" [class.is-invalid]="!!e['reason']"><label for="ir-reason">{{ r.reason }} <span class="ww-req">{{ c.opt }}</span></label>
                <textarea class="ww-textarea" id="ir-reason" rows="2" maxlength="1000" [value]="rd.reason" (input)="set('reason', $any($event.target).value)"
                  aria-describedby="ir-reason-h ir-reason-e" [attr.aria-invalid]="e['reason'] ? 'true' : null"></textarea>
                <span class="ww-hint" id="ir-reason-h">{{ r.reasonHint }}</span>
                @if (e['reason']) { <span class="ww-error" id="ir-reason-e">{{ e['reason'] }}</span> }</div>
            </div>
            @if (busy()) { <p class="ww-loading" role="status">{{ uploading() ? r.uploading : c.saving }}</p> }
            <div class="ww-formfoot"><button class="ww-btn ww-btn--primary" type="submit" [disabled]="busy()">{{ r.save }}</button></div>
          </form>
        </section>
      } @else if (open(v) && !session.can('scheduling.edit')) {
        <p class="ww-hint">{{ r.why }}</p>
      }

      <section class="ww-card" aria-labelledby="id-add-h">
        <h2 id="id-add-h">{{ a.title }}</h2>
        @if (v.addenda.length) {
          <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ a.caption }}</caption>
            <thead><tr><th scope="col">{{ a.kind }}</th><th scope="col">{{ a.effective }}</th><th scope="col">{{ a.reason }}</th><th scope="col">{{ a.file }}</th>
              <th scope="col">{{ a.by }}</th><th scope="col">{{ a.recorded }}</th></tr></thead>
            <tbody>@for (x of v.addenda; track x.id) {
              <tr><td>{{ kindText(x.kind) }}</td><td>{{ x.effectiveLocalDate || c.dash }}</td><td>{{ x.reason || c.dash }}</td><td>{{ x.fileName || c.dash }}</td>
                <td>{{ x.actorName || x.actorId }}</td><td>{{ utc(x.recordedAt) }}</td></tr>
            }</tbody></table></div>
        } @else { <p class="ww-muted">{{ a.none }}</p> }
        @if (canAddendum()) {
          <div class="ww-actions"><button type="button" class="ww-btn" id="id-add" (click)="openAddendum()">{{ a.add }}</button></div>
        } @else if (!open(v)) {
          <div class="ww-actions"><button type="button" class="ww-btn" disabled aria-describedby="id-add-why">{{ a.add }}</button>
            <span class="ww-btn-why" id="id-add-why">{{ a.why }}</span></div>
        }
      </section>

      <section class="ww-card" aria-labelledby="id-rem-h">
        <h2 id="id-rem-h">{{ d.reminders }}</h2>
        <p>{{ ' ' + remindersText(v.remindersSent) }}</p>
        <p class="ww-hint">{{ d.remindersHint }}</p>
      </section>

      @if (scheduleOpen()) {
        @let se = schedErrors();
        <ww-wo-dialog [heading]="fmtNumber(sc.title, v)" [intro]="zoneText(sc.intro, v)" (dismissed)="closeSchedule()">
          @if (schedFailure(); as sf) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
            <div><h2>{{ sc.failed }}</h2><p>{{ sf }}</p></div></div> }
          <form class="ww-form" [attr.data-ww-form]="scheduleKey" [attr.aria-label]="sc.label" (submit)="$event.preventDefault(); saveSchedule()" novalidate>
            <div class="ww-field" [class.is-invalid]="!!se['scheduledStart']"><label for="is-start">{{ zoneText(sc.start, v) }} <span class="ww-req">{{ c.req }}</span></label>
              <input class="ww-input" id="is-start" type="datetime-local" [value]="schedStart()" (input)="schedStart.set($any($event.target).value)" (change)="schedStart.set($any($event.target).value)"
                aria-describedby="is-start-e" [attr.aria-invalid]="se['scheduledStart'] ? 'true' : null" />
              @if (se['scheduledStart']) { <span class="ww-error" id="is-start-e">{{ se['scheduledStart'] }}</span> }</div>
            <div class="ww-field" [class.is-invalid]="!!se['scheduledEnd']"><label for="is-end">{{ zoneText(sc.end, v) }} <span class="ww-req">{{ c.opt }}</span></label>
              <input class="ww-input" id="is-end" type="datetime-local" [value]="schedEnd()" (input)="schedEnd.set($any($event.target).value)" (change)="schedEnd.set($any($event.target).value)"
                aria-describedby="is-end-e" [attr.aria-invalid]="se['scheduledEnd'] ? 'true' : null" />
              @if (se['scheduledEnd']) { <span class="ww-error" id="is-end-e">{{ se['scheduledEnd'] }}</span> }</div>
            <div class="ww-field" [class.is-invalid]="!!se['reason']"><label for="is-reason">{{ sc.reason }} <span class="ww-req">{{ c.opt }}</span></label>
              <textarea class="ww-textarea" id="is-reason" rows="2" maxlength="1000" [value]="schedReason()" (input)="schedReason.set($any($event.target).value)"
                aria-describedby="is-reason-h is-reason-e" [attr.aria-invalid]="se['reason'] ? 'true' : null"></textarea>
              <span class="ww-hint" id="is-reason-h">{{ sc.reasonHint }}</span>
              @if (se['reason']) { <span class="ww-error" id="is-reason-e">{{ se['reason'] }}</span> }</div>
            <div class="ww-formfoot">
              <button class="ww-btn ww-btn--primary" type="submit" [disabled]="schedBusy()">{{ sc.submit }}</button>
              <button class="ww-btn" type="button" (click)="closeSchedule()">{{ c.cancel }}</button>
            </div>
          </form>
        </ww-wo-dialog>
      }

      @if (addendumOpen()) {
        @let ae = addErrors();
        <ww-wo-dialog [heading]="addTitle(v)" [intro]="ad.intro" (dismissed)="closeAddendum()">
          @if (addFailure(); as af) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
            <div><h2>{{ ad.failed }}</h2><p>{{ af }}</p></div></div> }
          <form class="ww-form" [attr.data-ww-form]="addendumKey" [attr.aria-label]="ad.label" (submit)="$event.preventDefault(); saveAddendum()" novalidate>
            <div class="ww-field" [class.is-invalid]="!!ae['kind']"><label for="ia-kind">{{ ad.kind }} <span class="ww-req">{{ c.req }}</span></label>
              <select class="ww-select" id="ia-kind" (change)="addKind.set($any($event.target).value)" aria-describedby="ia-kind-h ia-kind-e" [attr.aria-invalid]="ae['kind'] ? 'true' : null">
                <option value="" [selected]="!addKind()">{{ ad.chooseKind }}</option>
                <option value="certificate_attached" [selected]="addKind() === 'certificate_attached'" [disabled]="!v.workOrderId">{{ kindText('certificate_attached') }}</option>
                <option value="note" [selected]="addKind() === 'note'">{{ kindText('note') }}</option>
                <option value="correction" [selected]="addKind() === 'correction'" [disabled]="!!correctionWhy()">{{ kindText('correction') }}</option>
              </select>
              <span class="ww-hint" id="ia-kind-h">@if (correctionWhy(); as why) { {{ why }} } @if (!v.workOrderId) { {{ ' ' + ad.noOrder }} }</span>
              @if (ae['kind']) { <span class="ww-error" id="ia-kind-e">{{ ae['kind'] }}</span> }</div>
            <div class="ww-field" [class.is-invalid]="!!ae['effectiveLocalDate']"><label for="ia-eff">{{ ad.effective }} <span class="ww-req">{{ c.opt }}</span></label>
              <input class="ww-input" id="ia-eff" type="date" [value]="addEffective()" (input)="addEffective.set($any($event.target).value)" />
              @if (ae['effectiveLocalDate']) { <span class="ww-error">{{ ae['effectiveLocalDate'] }}</span> }</div>
            @if (addKind() === 'correction') {
              <div class="ww-field"><label for="ia-cnum">{{ ad.correctedNumber }} <span class="ww-req">{{ c.opt }}</span></label>
                <input class="ww-input" id="ia-cnum" type="text" maxlength="100" [value]="corrNumber()" (input)="corrNumber.set($any($event.target).value)" aria-describedby="ia-corr-h" /></div>
              <div class="ww-field"><label for="ia-cexp">{{ ad.correctedExpiry }} <span class="ww-req">{{ c.opt }}</span></label>
                <input class="ww-input" id="ia-cexp" type="date" [value]="corrExpiry()" (input)="corrExpiry.set($any($event.target).value)" aria-describedby="ia-corr-h" />
                <span class="ww-hint" id="ia-corr-h">{{ ad.correctedHint }}</span></div>
            }
            @if (addKind() === 'certificate_attached') {
              <div class="ww-field" [class.is-invalid]="!!ae['fileId']"><label for="ia-file">{{ ad.file }} <span class="ww-req">{{ c.req }}</span></label>
                <input class="ww-input" id="ia-file" type="file" accept="application/pdf,image/*" (change)="pickAddFile($event)" aria-describedby="ia-file-h ia-file-e" />
                <span class="ww-hint" id="ia-file-h">{{ addFileHint(v) }}</span>
                @if (ae['fileId']) { <span class="ww-error" id="ia-file-e">{{ ae['fileId'] }}</span> }</div>
            }
            <div class="ww-field" [class.is-invalid]="!!ae['reason']"><label for="ia-reason">{{ ad.reason }} <span class="ww-req">{{ c.req }}</span></label>
              <textarea class="ww-textarea" id="ia-reason" rows="3" maxlength="1000" [value]="addReason()" (input)="addReason.set($any($event.target).value)"
                aria-describedby="ia-reason-e" [attr.aria-invalid]="ae['reason'] ? 'true' : null"></textarea>
              @if (ae['reason']) { <span class="ww-error" id="ia-reason-e">{{ ae['reason'] }}</span> }</div>
            <div class="ww-formfoot">
              <button class="ww-btn ww-btn--primary" type="submit" [disabled]="addBusy()">{{ ad.submit }}</button>
              <button class="ww-btn" type="button" (click)="closeAddendum()">{{ c.cancel }}</button>
            </div>
          </form>
        </ww-wo-dialog>
      }
    } @else {
      <div class="ww-card" role="status" aria-live="polite"><div class="ww-loading">{{ d.loading }}</div></div>
    }
  `,
})
export class InsDetail implements OnInit {
  readonly d = ins.detail;
  readonly r = ins.result;
  readonly a = ins.addenda;
  readonly ad = ins.addendum;
  readonly sc = ins.schedule;
  readonly c = ins.common;
  readonly f = ins.flags;
  readonly resultKey = INS_RESULT_FORM;
  readonly addendumKey = INS_ADDENDUM_FORM;
  readonly scheduleKey = INS_SCHEDULE_FORM;
  private readonly api = inject(Api);
  private readonly op = inject(OpApi);
  private readonly route = inject(ActivatedRoute);
  private readonly title = inject(Title);
  readonly session = inject(Session);
  private readonly dirty = inject(DirtyTracker);
  private readonly toast = inject(Toast);
  private readonly cdr = inject(ChangeDetectorRef);

  readonly id = signal('');
  readonly view = signal<InspectionView | null>(null);
  readonly loadError = signal<ApiError | null>(null);
  readonly banner = signal<{ title: string; lines: string[] } | null>(null);
  readonly draft = signal<ResultDraft>({ ...EMPTY_RESULT });
  readonly errors = signal<Record<string, string>>({});
  readonly file = signal<File | null>(null);
  readonly busy = signal(false);
  readonly uploading = signal(false);
  /** A file uploaded on an earlier attempt whose result was refused (a retry posts it again, never a second upload). */
  private uploaded: { file: File; fileId: string } | null = null;

  readonly addendumOpen = signal(false);
  readonly addKind = signal('');
  readonly addEffective = signal('');
  readonly addReason = signal('');
  readonly addFile = signal<File | null>(null);
  readonly corrNumber = signal('');
  readonly corrExpiry = signal('');
  readonly addErrors = signal<Record<string, string>>({});
  readonly addFailure = signal<string | null>(null);
  readonly addBusy = signal(false);

  readonly sealBusy = signal(false);
  readonly scheduleOpen = signal(false);
  readonly schedStart = signal('');
  readonly schedEnd = signal('');
  readonly schedReason = signal('');
  readonly schedErrors = signal<Record<string, string>>({});
  readonly schedFailure = signal<string | null>(null);
  readonly schedBusy = signal(false);

  private readonly allowed = computed(() => this.view()?.allowedActions ?? []);
  /** The result form shows where the server offers it (record_result; the QA fixtures also say "result") on an item without a result. */
  readonly canRecord = computed(() => {
    const v = this.view();
    return !!v && this.open(v) && (this.allowed().includes(INS_ACTIONS.recordResult) || this.allowed().includes('result'));
  });
  readonly canAddendum = computed(() => {
    const al = this.allowed();
    return al.includes(INS_ACTIONS.addendum) || al.includes('add_addendum') || al.includes(INS_ACTIONS.correction);
  });
  /** K97: the server offers the seal (allowed action seal) to a different person holding scheduling.approve on a Passed item. */
  readonly canSeal = computed(() => this.view()?.state === 'passed' && this.allowed().includes(INS_ACTIONS.seal));
  /** Why Seal is disabled: the recorder may not seal their own result; otherwise the permission. */
  readonly sealWhy = computed(() => {
    const v = this.view();
    const me = this.session.me()?.user.id;
    return v?.recordedBy && me && v.recordedBy === me ? this.d.sealWhyRecorder : this.d.sealWhyPerm;
  });
  readonly canSchedule = computed(() => {
    const v = this.view();
    return !!v && (v.state === 'due' || v.state === 'scheduled') && this.allowed().includes(INS_ACTIONS.schedule);
  });
  /** Why "Correction" is not offered: the recorder may not correct their own record (K88); a correction needs scheduling.approve. */
  readonly correctionWhy = computed(() => {
    const v = this.view();
    if (!v) return '';
    const recorder = v.recordedBy ?? v.sealedBy;
    const me = this.session.me()?.user.id;
    if (recorder && me && recorder === me) return this.ad.correctionWhy;
    if (!this.allowed().includes(INS_ACTIONS.correction) || !this.session.can('scheduling.approve')) return this.ad.correctionPerm;
    return '';
  });

  stateWord = insStateText;
  tone = insStateTone;
  resultWord = resultText;
  kindText = addendumKindText;
  severityText = (s: string) => ins.severities[s] ?? s;
  byText = (k: string) => ins.byKinds[k] ?? k;
  sourceText = (s: string) => ins.sources[s] ?? s;
  versionText = (n: number) => fmt(this.d.version, { version: n });
  fmtDate = (pattern: string, date: string) => fmt(pattern, { date });
  zoned = (v: InspectionView, date: string | null) => (date ? fmt(this.c.dated, { date, zone: v.siteTzId }) : this.c.dash);
  performedLabel = (v: InspectionView) => fmt(this.r.performedOn, { zone: v.siteTzId });
  certReq = (v: InspectionView) => (v.certificateRequired ? this.c.req : this.c.opt);
  fileHint = (v: InspectionView) => fmt(this.r.certFileHint, { number: v.workOrderNumber ?? '' });
  addFileHint = (v: InspectionView) => fmt(this.ad.fileHint, { number: v.workOrderNumber ?? '' });
  addTitle = (v: InspectionView) => fmt(this.ad.title, { number: v.number });
  fmtNumber = (pattern: string, v: InspectionView) => fmt(pattern, { number: v.number });
  zoneText = (pattern: string, v: InspectionView) => fmt(pattern, { zone: v.siteTzId });
  internalText = () => fmt(this.r.internalYou, { name: this.session.me()?.user.name ?? '' });
  remindersText = (n: number) => (!n ? this.d.remindersNone : n === 1 ? this.d.remindersOne : fmt(this.d.remindersSent, { count: n }));
  sealedDate = (v: InspectionView) => (v.sealedAt ? v.sealedAt.slice(0, 10) : (v.performedLocalDate ?? ''));
  utc = (iso: string) => (iso ? `${new Date(iso).toISOString().slice(0, 16).replace('T', ' ')}` : this.c.dash);
  /** An item still waiting for its result (Due, Scheduled, Performed). */
  open = (v: InspectionView) => v.state === 'due' || v.state === 'scheduled' || v.state === 'performed';

  performedByText(v: InspectionView): string {
    const who = [v.inspectorName, v.inspectorCompany].filter(Boolean).join(', ');
    const kind = v.performedByKind ? this.byText(v.performedByKind) : '';
    const q = v.inspectorQualificationRef ? ` (${v.inspectorQualificationRef})` : '';
    return [kind, who].filter(Boolean).join(': ') + q || this.c.dash;
  }

  ngOnInit(): void {
    this.title.setTitle(this.d.pageTitle);
    this.id.set(this.route.snapshot.paramMap.get('id') ?? '');
    void this.load();
  }

  async load(): Promise<void> {
    this.loadError.set(null);
    try {
      this.view.set(await this.api.get<InspectionView>(`/scheduling/inspections/${this.id()}`));
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.loadError.set(x);
    }
  }

  // ------------------------------------------------------------------------------------------------ result (ins-result)

  set<K extends keyof ResultDraft>(key: K, value: ResultDraft[K]): void {
    this.draft.set({ ...this.draft(), [key]: value });
  }

  pickFile(e: Event): void {
    this.file.set((e.target as HTMLInputElement).files?.[0] ?? null);
  }

  /** The form's own checks before anything is sent (the server checks everything again). */
  private resultProblems(v: InspectionView): Record<string, string> {
    const d = this.draft();
    const e: Record<string, string> = {};
    if (!d.result) e['result'] = this.r.resultRequired;
    if (!d.performedOn) e['performedLocalDate'] = this.r.performedRequired;
    if (!d.byKind) e['performedByKind'] = this.r.byRequired;
    if (d.byKind === 'contractor') {
      if (!d.inspectorName.trim()) e['inspectorName'] = this.r.nameRequired;
      if (!d.company.trim()) e['inspectorCompany'] = this.r.companyRequired;
    }
    if (d.result === 'pass' && v.certificateRequired) {
      const missing = !d.certNumber.trim() || !d.certExpiry || (!this.file() && !v.certificateFileId);
      if (missing) this.banner.set({ title: this.r.notSaved, lines: [this.r.certRequired] });
      if (!d.certNumber.trim()) e['certificateNumber'] = this.r.certNumberRequired;
      if (!d.certExpiry) e['certificateExpiryLocalDate'] = this.r.certExpiryRequired;
      if (!this.file() && !v.certificateFileId) e['certificateFileId'] = this.r.certFileRequired;
    }
    if (d.result === 'fail') {
      if (!d.findingNote.trim()) e['findingNote'] = this.r.findingRequired;
      if (!d.severity) e['findingLevel'] = this.r.severityRequired;
    }
    if (this.file() && !v.workOrderId) e['certificateFileId'] = this.r.noOrderFile;
    return e;
  }

  async saveResult(): Promise<void> {
    const v = this.view();
    if (!v || this.busy()) return;
    this.banner.set(null);
    const e = this.resultProblems(v);
    this.errors.set(e);
    if (Object.keys(e).length) {
      const first = Object.keys(RESULT_IDS).find((k) => e[k]);
      setTimeout(() => document.getElementById(first ? RESULT_IDS[first] : 'id-fail')?.focus());
      return;
    }
    this.busy.set(true);
    try {
      let fileId: string | null = null;
      const f = this.file();
      if (f && v.workOrderId) {
        if (this.uploaded?.file === f) fileId = this.uploaded.fileId;
        else {
          this.uploading.set(true);
          try {
            const att = await this.op.uploadWith<{ id: string; fileId?: string | null }>(`/work-orders/${v.workOrderId}/attachments`, f, { label: 'none' }, uuidv7());
            fileId = att.fileId ?? att.id;
            this.uploaded = { file: f, fileId };
          } catch (x) {
            if (!(x instanceof ApiError)) throw x;
            const detail = Object.values(problemErrors(x))[0] || refusalOf(x).detail || '';
            this.errors.set({ certificateFileId: fmt(this.r.uploadFailed, { detail }).trim() });
            setTimeout(() => document.getElementById('ir-file')?.focus());
            return;
          } finally {
            this.uploading.set(false);
          }
        }
      }
      const d = this.draft();
      const t = (s: string) => s.trim() || null;
      const contractor = d.byKind === 'contractor';
      const me = this.session.me()?.user;
      const res = await this.api.post<InspectionView>(`/scheduling/inspections/${v.id}/result`, {
        performedLocalDate: d.performedOn || null, performedByKind: d.byKind || null, inspectorUserId: contractor ? null : (me?.id ?? null),
        inspectorName: contractor ? t(d.inspectorName) : (me?.name ?? null), inspectorCompany: contractor ? t(d.company) : null,
        inspectorQualificationRef: t(d.qualification), result: d.result || null, certificateNumber: t(d.certNumber), certificateExpiryLocalDate: d.certExpiry || null,
        certificateFileId: fileId ?? v.certificateFileId ?? null, findingLevel: d.result === 'fail' ? d.severity || null : null,
        findingNote: d.result === 'fail' ? t(d.findingNote) : null, outOfServiceRequested: d.result === 'fail' ? d.outOfService : false, note: t(d.note),
        reason: t(d.reason), rowVersion: v.rowVersion,
      });
      this.dirty.clear(INS_RESULT_FORM);
      this.draft.set({ ...EMPTY_RESULT });
      this.file.set(null);
      this.uploaded = null;
      this.view.set(res);
      this.toast.show(fmt(this.r.saved, { number: res.number }));
      setTimeout(() => document.getElementById('page-h')?.focus());
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.refusedResult(x);
    } finally {
      this.busy.set(false);
    }
  }

  private refusedResult(x: ApiError): void {
    const r = refusalOf(x);
    if (x.status === 409 && r.code === 'ins_invalid_transition') {
      this.banner.set({ title: this.r.notSaved, lines: [this.r.invalid] });
      void this.load();
      return;
    }
    const fe = problemErrors(x);
    const mapped: Record<string, string> = {};
    const other: string[] = [];
    for (const [k, m] of Object.entries(fe)) {
      if (RESULT_IDS[k]) mapped[k] = m;
      else other.push(m);
    }
    this.errors.set(mapped);
    const n = Object.keys(mapped).length + other.length;
    this.banner.set({ title: n ? (n === 1 ? this.c.fixOne : fmt(this.c.fix, { count: n })) : this.r.notSaved, lines: n ? other : [r.detail || this.r.notSaved] });
    const first = Object.keys(RESULT_IDS).find((k) => mapped[k]);
    setTimeout(() => document.getElementById(first ? RESULT_IDS[first] : 'id-fail')?.focus());
  }

  // ------------------------------------------------------------------------------------------------ seal (K97)

  async seal(): Promise<void> {
    const v = this.view();
    if (!v || this.sealBusy() || !this.canSeal()) return;
    this.banner.set(null);
    this.sealBusy.set(true);
    try {
      const res = await this.api.post<InspectionView>(`/scheduling/inspections/${v.id}/seal`, { rowVersion: v.rowVersion });
      this.view.set(res);
      this.toast.show(fmt(this.d.sealedToast, { number: res.number }));
      setTimeout(() => document.getElementById('page-h')?.focus());
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      const r = refusalOf(x);
      const line = r.code === 'ins_invalid_transition' ? this.d.sealInvalid : r.code === 'ins_separation_of_duties' ? this.d.sealWhyRecorder : r.detail || this.d.sealFailed;
      this.banner.set({ title: this.d.sealFailed, lines: [line] });
      if (x.status === 409) void this.load();
      setTimeout(() => document.getElementById('id-fail')?.focus());
    } finally {
      this.sealBusy.set(false);
    }
  }

  // ------------------------------------------------------------------------------------------------ schedule (ins-schedule)

  openSchedule(): void {
    const v = this.view();
    if (!v) return;
    const local = (iso: string | null) => (iso ? localInZone(new Date(iso).getTime(), v.siteTzId) : '');
    this.schedStart.set(local(v.scheduledStart));
    this.schedEnd.set(local(v.scheduledEnd));
    this.schedReason.set('');
    this.schedErrors.set({});
    this.schedFailure.set(null);
    this.scheduleOpen.set(true);
    this.cdr.detectChanges();
  }

  closeSchedule(): void {
    this.dirty.clear(INS_SCHEDULE_FORM);
    this.scheduleOpen.set(false);
  }

  async saveSchedule(): Promise<void> {
    const v = this.view();
    if (!v || this.schedBusy()) return;
    const instant = (local: string): number | null => {
      if (!local) return null;
      const ms = zonedToMs(local.length === 10 ? `${local}T00:00` : local, v.siteTzId || 'UTC');
      return Number.isNaN(ms) ? null : ms;
    };
    const start = instant(this.schedStart());
    const end = instant(this.schedEnd());
    const e: Record<string, string> = {};
    if (start === null && v.state === 'due') e['scheduledStart'] = this.sc.startRequired;
    if (start === null && end !== null) e['scheduledStart'] = this.sc.endNeedsStart;
    if (start !== null && end !== null && end <= start) e['scheduledEnd'] = this.sc.endAfterStart;
    this.schedErrors.set(e);
    this.schedFailure.set(null);
    if (Object.keys(e).length) {
      setTimeout(() => document.getElementById(e['scheduledStart'] ? 'is-start' : 'is-end')?.focus());
      return;
    }
    this.schedBusy.set(true);
    try {
      const res = await this.api.post<InspectionView>(`/scheduling/inspections/${v.id}/schedule`, {
        scheduledStart: start === null ? null : new Date(start).toISOString(), scheduledEnd: end === null ? null : new Date(end).toISOString(),
        reason: this.schedReason().trim() || null,
      });
      this.dirty.clear(INS_SCHEDULE_FORM);
      this.scheduleOpen.set(false);
      this.view.set(res);
      this.toast.show(fmt(this.sc.saved, { number: res.number }));
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      const fe = problemErrors(x);
      const ids = ['scheduledStart', 'scheduledEnd', 'reason'];
      const mapped: Record<string, string> = {};
      const other: string[] = [];
      for (const [k, m] of Object.entries(fe)) {
        if (ids.includes(k)) mapped[k] = m;
        else other.push(m);
      }
      this.schedErrors.set(mapped);
      if (other.length || !Object.keys(mapped).length) this.schedFailure.set(other.join(' ') || refusalOf(x).detail || this.sc.failed);
    } finally {
      this.schedBusy.set(false);
    }
  }

  // ------------------------------------------------------------------------------------------------ addenda (ins-addendum)

  openAddendum(): void {
    this.addKind.set('');
    this.addEffective.set('');
    this.addReason.set('');
    this.addFile.set(null);
    this.corrNumber.set('');
    this.corrExpiry.set('');
    this.addErrors.set({});
    this.addFailure.set(null);
    this.addendumOpen.set(true);
    this.cdr.detectChanges();
  }

  closeAddendum(): void {
    this.dirty.clear(INS_ADDENDUM_FORM);
    this.addendumOpen.set(false);
  }

  pickAddFile(e: Event): void {
    this.addFile.set((e.target as HTMLInputElement).files?.[0] ?? null);
  }

  async saveAddendum(): Promise<void> {
    const v = this.view();
    if (!v || this.addBusy()) return;
    const kind = this.addKind();
    const e: Record<string, string> = {};
    if (!kind) e['kind'] = this.ad.kindRequired;
    if (kind === 'correction' && this.correctionWhy()) e['kind'] = this.correctionWhy();
    if (!this.addReason().trim()) e['reason'] = this.ad.reasonRequired;
    if (kind === 'certificate_attached' && !this.addFile()) e['fileId'] = this.ad.fileRequired;
    if (kind === 'certificate_attached' && !v.workOrderId) e['fileId'] = this.ad.noOrder;
    this.addErrors.set(e);
    this.addFailure.set(null);
    if (Object.keys(e).length) {
      const first = Object.keys(ADDENDUM_IDS).find((k) => e[k]);
      setTimeout(() => document.getElementById(first ? ADDENDUM_IDS[first] : 'ia-kind')?.focus());
      return;
    }
    this.addBusy.set(true);
    try {
      let fileId: string | null = null;
      const f = this.addFile();
      if (kind === 'certificate_attached' && f && v.workOrderId) {
        const att = await this.op.uploadWith<{ id: string; fileId?: string | null }>(`/work-orders/${v.workOrderId}/attachments`, f, { label: 'none' }, uuidv7());
        fileId = att.fileId ?? att.id;
      }
      const after: Record<string, string> = {};
      if (kind === 'correction') {
        if (this.corrNumber().trim()) after['certificateNumber'] = this.corrNumber().trim();
        if (this.corrExpiry()) after['certificateExpiryLocalDate'] = this.corrExpiry();
      }
      const res = await this.api.post<InspectionView>(`/scheduling/inspections/${v.id}/addenda`, {
        kind, effectiveLocalDate: this.addEffective() || null, reason: this.addReason().trim(), fileId, after: Object.keys(after).length ? after : null,
      });
      this.dirty.clear(INS_ADDENDUM_FORM);
      this.addendumOpen.set(false);
      this.view.set(res);
      this.toast.show(fmt(this.ad.added, { number: res.number }));
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      const fe = problemErrors(x);
      const mapped: Record<string, string> = {};
      const other: string[] = [];
      for (const [k, m] of Object.entries(fe)) {
        if (ADDENDUM_IDS[k]) mapped[k] = m;
        else other.push(m);
      }
      this.addErrors.set(mapped);
      if (other.length || !Object.keys(mapped).length) {
        const r = refusalOf(x);
        this.addFailure.set(other.join(' ') || (r.code === 'ins_separation_of_duties' ? this.ad.correctionWhy : r.detail) || this.ad.failed);
      }
    } finally {
      this.addBusy.set(false);
    }
  }
}
