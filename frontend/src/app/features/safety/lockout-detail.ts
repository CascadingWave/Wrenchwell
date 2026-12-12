import { ChangeDetectionStrategy, Component, DestroyRef, OnInit, computed, inject, signal } from '@angular/core';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { saf } from '../../core/strings/safety';
import { DirtyTracker } from '../../shell/dirty';
import { Toast } from '../../shell/toast';
import { StateBanner } from '../../shell/ui';
import { StatusBadge } from '../../shell/table/status-badge';
import { WoDialog } from '../work-orders/dialog';
import { PackLayout, isoInstant, keepsOperation, messageOf, operationId, siteZone } from '../pack-records/pack-models';
import { PackNoticeComponent } from './pack-notice';
import { SafetyNav } from './safety-nav';
import { NOTICE_CODE, Person } from './safety-models';
import {
  CONTINUES, LOCKOUT_TYPE, LockoutDevice, LockoutParticipant, LockoutRecord, RELEASE_STEPS, VERIFICATION, closeItems, entryKind, kindField, labelFrom, lockoutFieldErrors,
  readLayout, readRecordPeople, zoned,
} from './lockout-models';
import { LockoutTabs } from './lockout-shared';

const F = {
  step: 'lockout-step', continues: 'lockout-continues', device: 'lockout-device', remove: 'lockout-remove', other: 'lockout-remove-other', notice: 'lockout-notice',
  join: 'lockout-join', leave: 'lockout-leave', responsible: 'lockout-responsible', handover: 'lockout-handover',
} as const;
type FormKey = (typeof F)[keyof typeof F];
type Dlg = { kind: 'remove'; d: LockoutDevice } | { kind: 'other'; d: LockoutDevice } | { kind: 'leave'; p: LockoutParticipant } | null;

const REASON_MIN = 3;
const REASON_MAX = 500;
const FALLBACK_METHODS = ['try_start', 'test_instrument', 'other'];

/**
 * Run 12 R5 (SAF-37 to SAF-42, SAF-44; spec R5 sections 3 and 6; F504, F514, F727): /safety/lockout/:id (pack_records.view; writes with
 * pack_records.edit while the record is open). The links (work order and its status, procedure revision, asset), the applicability notice of
 * the record's site, the warnings (never a block, D6), the steps panel (record or skip with a reason; out of order flagged; verification
 * continues and its end), the devices (apply your own device in one short form, remove your own, removal by another person only when the
 * pinned procedure offers it, with the three facts), the notices before and after, the participants and their exposure, the responsible
 * person and the handover, the release panel and Close (409 close_requirements_open lists each item). Every time is on the site's clock with
 * the zone named. Web only: the screen says a connection is needed and the paper record is the control while offline. A refused write keeps
 * what was typed and places the server's message under its field (A5); each form is its own dirty key.
 */
@Component({
  selector: 'ww-lockout-detail',
  imports: [RouterLink, StateBanner, StatusBadge, WoDialog, PackNoticeComponent, SafetyNav, LockoutTabs],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`
    :host{display:block;min-width:0}
    .lk-grid{display:flex;flex-wrap:wrap;gap:var(--ww-s3);align-items:flex-end}
    .lk-grid > .ww-field{flex:1 1 180px;min-width:0}
    .lk-cards{display:grid;grid-template-columns:minmax(0,1fr);gap:var(--ww-s4)}
    .lk-cards > *{min-width:0} /* Run 12 R5b (R5-D2, R5-D3): a card shrinks to the phone width; its tables scroll inside their .ww-tablewrap */
    .lk-dl{display:grid;grid-template-columns:max-content 1fr;gap:var(--ww-s1) var(--ww-s4);margin:0}
    .lk-dl dt{font-weight:600}.lk-dl dd{margin:0;overflow-wrap:anywhere}
    .lk-release{list-style:none;margin:0 0 var(--ww-s3);padding:0}.lk-release li{display:flex;flex-wrap:wrap;gap:var(--ww-s2);align-items:center;padding:var(--ww-s1) 0}
    .lk-people{max-height:12rem;overflow:auto}
    @media (max-width: 600px){
      .lk-grid > .ww-field{flex:1 1 100%}
      .lk-phone .ww-btn{width:100%;min-height:44px}
      .lk-phone .ww-input,.lk-phone .ww-select{min-height:44px}
      .lk-dl{grid-template-columns:1fr}
    }
  `],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li>{{ c.crumb }}</li><li><a routerLink="/safety/lockout">{{ s.crumb }}</a></li><li aria-current="page">{{ heading() }}</li></ol></nav>
    <ww-state [error]="loadError()" [what]="s.detailWhat" (retry)="load()" />
    @if (record(); as r) {
      <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ heading() }}</h1>
        <p class="ww-sub"><ww-status-badge [label]="statusLabel(r.status)" [tone]="r.status === 'open' ? 'warning' : 'success'" /> {{ zoneLine() }}</p></div>
        @if (editable()) { <button type="button" class="ww-btn ww-btn--primary" [disabled]="busy()" (click)="close(r)">{{ s.close }}</button> }</div>
      <ww-safety-nav />
      <ww-pack-notice [noticeCode]="noticeCode" [siteId]="r.siteId" />
      <ww-lockout-tabs />
      @if (done(); as m) { <div class="ww-banner ww-banner--success" role="status"><span class="ww-banner-ico" aria-hidden="true">&#10003;</span><p>{{ m }}</p></div> }
      @if (closeOpen().length) {
        <div class="ww-banner ww-banner--error" role="alert" data-testid="lk-close-items"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
          <div><h2>{{ s.closeTitle }}</h2><p>{{ s.closeIntro }}</p><ul>@for (x of closeOpen(); track $index) { <li>{{ x }}</li> }</ul></div></div>
      }
      @if (actionError(); as a) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><p>{{ a }}</p></div> }
      @if (r.sealedRegulated || r.status !== 'open') { <p class="ww-hint">{{ s.sealed }}</p> }
      @if (!online()) { <div class="ww-banner ww-banner--warning" role="status"><span class="ww-banner-ico" aria-hidden="true">!</span><p>{{ s.offline }}</p></div> }
      @else { <p class="ww-hint" data-testid="lk-connection">{{ s.connection }}</p> }

      <div class="lk-cards">
        <section class="ww-card" aria-labelledby="lk-links-h"><h2 id="lk-links-h">{{ s.links }}</h2>
          <dl class="lk-dl">
            <dt>{{ s.workOrder }}</dt><dd>@if (r.workOrderId) { <a [routerLink]="['/work-orders', r.workOrderId]">{{ r.workOrderNumber ?? c.dash }}</a> } @else { {{ c.dash }} }
              @if (r.workOrderStatus) { <span class="ww-muted"> ({{ woStatus(r.workOrderStatus) }})</span> }</dd>
            <dt>{{ s.procedure }}</dt><dd>@if (r.procedureDocumentId) { <a [routerLink]="['/safety/procedures', r.procedureDocumentId]">{{ procedureLine(r) }}</a> } @else { {{ s.noProcedure }} }
              @if (r.noProcedureReason) { <br /><span class="ww-muted">{{ r.noProcedureReason }}</span> }</dd>
            @if (r.assetId) { <dt>{{ s.asset }}</dt><dd><a [routerLink]="['/assets', r.assetId]">{{ s.openAsset }}</a></dd> }
            <dt>{{ s.mode }}</dt><dd>{{ r.groupMode ? s.group : s.single }}</dd>
            @if (r.workDescription) { <dt>{{ s.workDescription }}</dt><dd>{{ r.workDescription }}</dd> }
            <dt>{{ s.openedAt }}</dt><dd><time [attr.datetime]="r.openedAt">{{ at(r.openedAt) }}</time></dd>
            <dt>{{ s.shiftEnd }}</dt><dd>@if (r.shiftEndAt) { <time [attr.datetime]="r.shiftEndAt">{{ at(r.shiftEndAt) }}</time> } @else { {{ s.shiftEndNone }} }</dd>
          </dl>
        </section>

        @if (r.warnings.length) {
          <section class="ww-banner ww-banner--hold" role="region" aria-labelledby="lk-warn-h" data-testid="lk-warnings"><span class="ww-banner-ico" aria-hidden="true">&#9650;</span>
            <div><h2 id="lk-warn-h">{{ s.warnings }}</h2><ul>@for (w of r.warnings; track $index) { <li>{{ warning(w) }}</li> }</ul></div></section>
        }

        <!-- steps (SAF-38): record or skip with a reason; out of order is flagged, never refused -->
        <section class="ww-card" aria-labelledby="lk-steps-h"><h2 id="lk-steps-h">{{ s.steps }}</h2>
          @if (r.steps.length) {
            <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ s.stepsCaption }}</caption>
              <thead><tr><th scope="col">{{ s.step }}</th><th scope="col">{{ s.stepStatus }}</th><th scope="col">{{ s.by }}</th><th scope="col">{{ s.when }}</th>
                <th scope="col">{{ s.method }}</th><th scope="col">{{ s.reason }}</th></tr></thead>
              <tbody>@for (x of r.steps; track x.id) {
                <tr><td>{{ stepLabel(x.code) }}@if (x.outOfOrder) { <span class="ww-chip ww-chip--warning">{{ s.outOfOrder }}</span> }</td>
                  <td><ww-status-badge [label]="stepStatus(x.status)" [tone]="x.status === 'done' ? 'success' : x.status === 'skipped' ? 'warning' : 'info'" /></td>
                  <td>{{ x.actorName ?? c.dash }}</td><td><time [attr.datetime]="x.occurredAt">{{ at(x.occurredAt) }}</time></td>
                  <td>@if (x.method) { {{ methodLabel(x.method) }}@if (x.methodNote) { <br /><span class="ww-muted">{{ x.methodNote }}</span> }@if (x.verifiedAt) { <br /><span class="ww-muted">{{ s.verifiedAt }} {{ at(x.verifiedAt) }}</span> } } @else { {{ c.dash }} }</td>
                  <td>{{ x.reason ?? x.statusReason ?? c.dash }}</td></tr>
              }</tbody></table></div>
          } @else { <p class="ww-muted">{{ s.stepsNone }}</p> }
          @if (editable()) {
            @if (continuesOpen()) {
              <form [attr.data-ww-form]="f.continues" class="ww-form lk-grid lk-phone" [attr.aria-label]="s.endContinues" (submit)="$event.preventDefault(); endContinues(r)" novalidate>
                <p class="ww-hint">{{ s.continuesOpen }}</p>
                <div class="ww-field" [class.is-invalid]="e(f.continues)['continuesReason']"><label for="lc-reason">{{ s.continuesReason }} <span class="ww-req">{{ c.req }}</span></label>
                  <select class="ww-select" id="lc-reason" name="continuesReason" [attr.aria-invalid]="e(f.continues)['continuesReason'] ? 'true' : null" [attr.aria-describedby]="e(f.continues)['continuesReason'] ? 'lc-reason-e' : null" (change)="continuesReason.set($any($event.target).value)">
                    <option value="" [selected]="!continuesReason()">{{ c.choose }}</option>
                    @for (k of continuesReasons; track k) { <option [value]="k" [selected]="continuesReason() === k">{{ continuesLabel(k) }}</option> }
                  </select>@if (e(f.continues)['continuesReason']) { <span class="ww-error" id="lc-reason-e">{{ e(f.continues)['continuesReason'] }}</span> }</div>
                @if (fail(f.continues); as m) { <p class="ww-error" role="alert">{{ m }}</p> }
                <div><button type="submit" class="ww-btn" [disabled]="busy() || !online()">{{ s.endContinues }}</button></div>
              </form>
            }
            <form [attr.data-ww-form]="f.step" class="ww-form lk-grid lk-phone" [attr.aria-label]="s.recordStep" (submit)="$event.preventDefault(); recordStep(r)" novalidate data-testid="lk-step-form">
              <div class="ww-field" [class.is-invalid]="e(f.step)['code']"><label for="ls-code">{{ s.step }} <span class="ww-req">{{ c.req }}</span></label>
                <select class="ww-select" id="ls-code" name="code" [attr.aria-invalid]="e(f.step)['code'] ? 'true' : null" [attr.aria-describedby]="e(f.step)['code'] ? 'ls-code-e' : null" (change)="pickStep($any($event.target).value)">
                  <option value="" [selected]="!stepCode()">{{ c.choose }}</option>
                  @for (k of stepCodes(); track k) { <option [value]="k" [selected]="stepCode() === k">{{ stepLabel(k) }}</option> }
                </select>@if (e(f.step)['code']) { <span class="ww-error" id="ls-code-e">{{ e(f.step)['code'] }}</span> }</div>
              <div class="ww-field"><label for="ls-status">{{ s.stepStatus }}</label>
                <select class="ww-select" id="ls-status" name="status" (change)="stepStatusValue.set($any($event.target).value)">
                  @for (k of stepStatuses(); track k) { <option [value]="k" [selected]="stepStatusValue() === k">{{ stepStatus(k) }}</option> }
                </select></div>
              @if (stepCode() === verification && stepStatusValue() === 'done') {
                <div class="ww-field" [class.is-invalid]="e(f.step)['method']"><label for="ls-method">{{ s.method }} <span class="ww-req">{{ c.req }}</span></label>
                  <select class="ww-select" id="ls-method" name="method" [attr.aria-invalid]="e(f.step)['method'] ? 'true' : null" [attr.aria-describedby]="e(f.step)['method'] ? 'ls-method-e' : null" (change)="method.set($any($event.target).value)">
                    <option value="" [selected]="!method()">{{ c.choose }}</option>
                    @for (k of methods(); track k) { <option [value]="k" [selected]="method() === k">{{ methodLabel(k) }}</option> }
                  </select>@if (e(f.step)['method']) { <span class="ww-error" id="ls-method-e">{{ e(f.step)['method'] }}</span> }</div>
                <div class="ww-field" [class.is-invalid]="e(f.step)['methodNote']"><label for="ls-note">{{ s.methodNote }}@if (method() === 'other') { <span class="ww-req"> {{ c.req }}</span> }</label>
                  <input class="ww-input" id="ls-note" name="methodNote" maxlength="500" [value]="methodNote()" [attr.aria-invalid]="e(f.step)['methodNote'] ? 'true' : null" [attr.aria-describedby]="e(f.step)['methodNote'] ? 'ls-note-e' : null" (input)="methodNote.set($any($event.target).value)" />
                  @if (e(f.step)['methodNote']) { <span class="ww-error" id="ls-note-e">{{ e(f.step)['methodNote'] }}</span> }</div>
                <div class="ww-field" [class.is-invalid]="e(f.step)['verifiedAt']"><label for="ls-at">{{ s.verifiedAt }} ({{ zone() }}) <span class="ww-req">{{ c.req }}</span></label>
                  <input class="ww-input" id="ls-at" name="verifiedAt" type="datetime-local" [value]="verifiedAt()" [attr.aria-invalid]="e(f.step)['verifiedAt'] ? 'true' : null" [attr.aria-describedby]="e(f.step)['verifiedAt'] ? 'ls-at-e' : null" (input)="verifiedAt.set($any($event.target).value)" />
                  @if (e(f.step)['verifiedAt']) { <span class="ww-error" id="ls-at-e">{{ e(f.step)['verifiedAt'] }}</span> }</div>
              }
              @if (stepStatusValue() === 'skipped') {
                <div class="ww-field" [class.is-invalid]="e(f.step)['reason']"><label for="ls-reason">{{ s.skipReason }} <span class="ww-req">{{ c.req }}</span></label>
                  <textarea class="ww-textarea" id="ls-reason" name="reason" rows="2" maxlength="500" [value]="stepReason()" [attr.aria-invalid]="e(f.step)['reason'] ? 'true' : null" [attr.aria-describedby]="e(f.step)['reason'] ? 'ls-reason-e' : null" (input)="stepReason.set($any($event.target).value)"></textarea>
                  @if (e(f.step)['reason']) { <span class="ww-error" id="ls-reason-e">{{ e(f.step)['reason'] }}</span> }</div>
              }
              @if (fail(f.step); as m) { <p class="ww-error" role="alert">{{ m }}</p> }
              <p class="ww-hint">{{ s.outOfOrderHint }}</p>
              <div><button type="submit" class="ww-btn" [disabled]="busy() || !online()">{{ s.recordStep }}</button></div>
            </form>
          }
        </section>

        <!-- devices (SAF-37, SAF-39, SAF-40): one short form for your own device; removal by its applier, or by another only when offered -->
        <section class="ww-card" aria-labelledby="lk-dev-h" data-testid="lk-devices"><h2 id="lk-dev-h">{{ s.devices }}</h2>
          @if (r.devices.length) {
            <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ s.devicesCaption }}</caption>
              <thead><tr><th scope="col">{{ s.device }}</th><th scope="col">{{ s.deviceKind }}</th><th scope="col">{{ s.point }}</th><th scope="col">{{ s.energy }}</th>
                <th scope="col">{{ s.status }}</th><th scope="col">{{ s.appliedBy }}</th><th scope="col">{{ s.removedBy }}</th>@if (editable()) { <th scope="col">{{ s.action }}</th> }</tr></thead>
              <tbody>@for (d of r.devices; track d.id) {
                <tr><td>{{ d.deviceId }}@for (w of d.warnings; track $index) { <br /><span class="ww-chip ww-chip--warning">{{ warning(w) }}</span> }</td>
                  <td>{{ choiceLabel(d.deviceKind) }}</td><td>{{ d.pointLabel ?? c.dash }}</td><td>{{ choiceLabel(d.energyType) }}</td>
                  <td><ww-status-badge [label]="deviceStatus(d.status)" [tone]="d.status === 'applied' ? 'warning' : 'success'" /></td>
                  <td>{{ d.appliedByName ?? c.dash }}<br /><span class="ww-muted"><time [attr.datetime]="d.appliedAt">{{ at(d.appliedAt) }}</time></span></td>
                  <td>@if (d.removedAt) { {{ d.removedByName ?? c.dash }}<br /><span class="ww-muted"><time [attr.datetime]="d.removedAt">{{ at(d.removedAt) }}</time></span> } @else { {{ c.dash }} }</td>
                  @if (editable()) { <td>@if (d.status === 'applied') {
                    @if (d.appliedBy === me()) { <button type="button" class="ww-btn ww-btn-sm" [attr.aria-label]="name(s.removeName, d)" [disabled]="!online()" (click)="ask({ kind: 'remove', d })">{{ s.remove }}</button> }
                    @else if (offersRemovalByOther(d)) { <button type="button" class="ww-btn ww-btn-sm" data-testid="lk-remove-other" [attr.aria-label]="name(s.removeByOtherName, d)" [disabled]="!online()" (click)="ask({ kind: 'other', d })">{{ s.removeByOther }}</button> }
                  }</td> }</tr>
              }</tbody></table></div>
          } @else { <p class="ww-muted">{{ s.devicesNone }}</p> }
          @if (editable()) {
            <form [attr.data-ww-form]="f.device" class="ww-form lk-grid lk-phone" [attr.aria-label]="s.applyDevice" (submit)="$event.preventDefault(); applyDevice(r)" novalidate data-testid="lk-apply">
              <div class="ww-field" [class.is-invalid]="e(f.device)['deviceId']"><label for="ld-id">{{ fieldLabel('device', 'code', s.device) }} <span class="ww-req">{{ c.req }}</span></label>
                <input class="ww-input" id="ld-id" name="deviceId" autocomplete="off" [attr.maxlength]="maxOf('device', 'code')" [value]="deviceId()" [attr.aria-invalid]="e(f.device)['deviceId'] ? 'true' : null" [attr.aria-describedby]="e(f.device)['deviceId'] ? 'ld-id-e' : null" (input)="deviceId.set($any($event.target).value)" />
                @if (e(f.device)['deviceId']) { <span class="ww-error" id="ld-id-e">{{ e(f.device)['deviceId'] }}</span> }</div>
              <div class="ww-field" [class.is-invalid]="e(f.device)['deviceKind']"><label for="ld-kind">{{ fieldLabel('device', 'device_kind', s.deviceKind) }}</label>
                @if (choicesOf('device', 'device_kind').length) {
                  <select class="ww-select" id="ld-kind" name="deviceKind" (change)="deviceKind.set($any($event.target).value)">
                    <option value="" [selected]="!deviceKind()">{{ c.choose }}</option>
                    @for (k of choicesOf('device', 'device_kind'); track k) { <option [value]="k" [selected]="deviceKind() === k">{{ choiceLabel(k) }}</option> }
                  </select>
                } @else { <input class="ww-input" id="ld-kind" name="deviceKind" maxlength="40" [value]="deviceKind()" (input)="deviceKind.set($any($event.target).value)" /> }
                @if (e(f.device)['deviceKind']) { <span class="ww-error">{{ e(f.device)['deviceKind'] }}</span> }</div>
              <div class="ww-field" [class.is-invalid]="e(f.device)['pointLabel']"><label for="ld-point">{{ fieldLabel('device', 'point_label', s.point) }}</label>
                <input class="ww-input" id="ld-point" name="pointLabel" [attr.maxlength]="maxOf('device', 'point_label')" [value]="pointLabel()" (input)="pointLabel.set($any($event.target).value)" />
                @if (e(f.device)['pointLabel']) { <span class="ww-error">{{ e(f.device)['pointLabel'] }}</span> }</div>
              <div class="ww-field" [class.is-invalid]="e(f.device)['energyType']"><label for="ld-energy">{{ fieldLabel('device', 'energy_type', s.energy) }}</label>
                @if (choicesOf('device', 'energy_type').length) {
                  <select class="ww-select" id="ld-energy" name="energyType" (change)="energyType.set($any($event.target).value)">
                    <option value="" [selected]="!energyType()">{{ c.choose }}</option>
                    @for (k of choicesOf('device', 'energy_type'); track k) { <option [value]="k" [selected]="energyType() === k">{{ choiceLabel(k) }}</option> }
                  </select>
                } @else { <input class="ww-input" id="ld-energy" name="energyType" maxlength="40" [value]="energyType()" (input)="energyType.set($any($event.target).value)" /> }
                @if (e(f.device)['energyType']) { <span class="ww-error">{{ e(f.device)['energyType'] }}</span> }</div>
              @if (fail(f.device); as m) { <p class="ww-error" role="alert">{{ m }}</p> }
              <p class="ww-hint">{{ s.applyHint }}</p>
              <div><button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy() || !online()">{{ s.applyDevice }}</button></div>
            </form>
          }
        </section>

        <!-- notices to affected employees before application and after release (SAF-37 AC4, SAF-39 AC1) -->
        <section class="ww-card" aria-labelledby="lk-not-h"><h2 id="lk-not-h">{{ s.notices }}</h2>
          @if (r.notifications.length) {
            <ul>@for (n of r.notifications; track n.id) {
              <li><strong>{{ phaseLabel(n.phase) }}</strong>: {{ told(n.notifiedUserIds, n.notifiedNames) }}@if (n.how) { ({{ n.how }}) } <span class="ww-muted"><time [attr.datetime]="n.occurredAt">{{ at(n.occurredAt) }}</time></span></li>
            }</ul>
          } @else { <p class="ww-muted">{{ s.noticesNone }}</p> }
          @if (editable()) {
            <form [attr.data-ww-form]="f.notice" class="ww-form lk-phone" [attr.aria-label]="s.recordNotice" (submit)="$event.preventDefault(); recordNotice(r)" novalidate>
              <div class="lk-grid">
                <div class="ww-field" [class.is-invalid]="e(f.notice)['phase']"><label for="ln-phase">{{ s.phase }} <span class="ww-req">{{ c.req }}</span></label>
                  <select class="ww-select" id="ln-phase" name="phase" [attr.aria-invalid]="e(f.notice)['phase'] ? 'true' : null" (change)="phase.set($any($event.target).value)">
                    <option value="" [selected]="!phase()">{{ c.choose }}</option>
                    @for (k of phases; track k) { <option [value]="k" [selected]="phase() === k">{{ phaseLabel(k) }}</option> }
                  </select>@if (e(f.notice)['phase']) { <span class="ww-error">{{ e(f.notice)['phase'] }}</span> }</div>
                <div class="ww-field" [class.is-invalid]="e(f.notice)['how']"><label for="ln-how">{{ s.how }} <span class="ww-req">{{ c.req }}</span></label>
                  <input class="ww-input" id="ln-how" name="how" maxlength="200" [value]="how()" [attr.aria-invalid]="e(f.notice)['how'] ? 'true' : null" [attr.aria-describedby]="e(f.notice)['how'] ? 'ln-how-e' : null" (input)="how.set($any($event.target).value)" />
                  @if (e(f.notice)['how']) { <span class="ww-error" id="ln-how-e">{{ e(f.notice)['how'] }}</span> }</div>
              </div>
              <fieldset class="ww-fieldset lk-people" [class.is-invalid]="e(f.notice)['told']"><legend>{{ s.people }}</legend>
                @for (p of people(); track p.id) {
                  <div class="ww-check"><input type="checkbox" [id]="'ln-p-' + p.id" [checked]="toldIds().includes(p.id)" (change)="toggleTold(p.id, $any($event.target).checked)" /><label [for]="'ln-p-' + p.id">{{ p.name }}</label></div>
                }
              </fieldset>
              <div class="ww-field" [class.is-invalid]="e(f.notice)['told']"><label for="ln-names">{{ s.names }}</label>
                <input class="ww-input" id="ln-names" name="notifiedNames" maxlength="1000" [value]="toldNames()" [attr.aria-invalid]="e(f.notice)['told'] ? 'true' : null" [attr.aria-describedby]="e(f.notice)['told'] ? 'ln-names-e' : null" (input)="toldNames.set($any($event.target).value)" />
                @if (e(f.notice)['told']) { <span class="ww-error" id="ln-names-e">{{ e(f.notice)['told'] }}</span> }</div>
              @if (fail(f.notice); as m) { <p class="ww-error" role="alert">{{ m }}</p> }
              <div><button type="submit" class="ww-btn" [disabled]="busy() || !online()">{{ s.recordNotice }}</button></div>
            </form>
          }
        </section>

        <!-- participants and exposure (SAF-41) -->
        @if (r.groupMode || r.participants.length) {
          <section class="ww-card" aria-labelledby="lk-part-h"><h2 id="lk-part-h">{{ s.participants }}</h2>
            @if (r.participants.length) {
              <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table" [attr.aria-label]="s.participants">
                <thead><tr><th scope="col">{{ s.participant }}</th><th scope="col">{{ s.crew }}</th><th scope="col">{{ s.status }}</th><th scope="col">{{ s.exposed }}</th>@if (editable()) { <th scope="col">{{ s.action }}</th> }</tr></thead>
                <tbody>@for (p of r.participants; track p.entryId) {
                  <tr><td>{{ p.name ?? c.dash }}</td><td>{{ p.crew ?? c.dash }}</td><td>{{ participantStatus(p.status) }}</td>
                    <td>@if (p.exposed) { <span class="ww-chip ww-chip--warning">{{ s.exposedYes }}</span> } @else { {{ s.exposedNo }} }</td>
                    @if (editable()) { <td>@if (p.userId === me() && p.status === 'active') { <button type="button" class="ww-btn ww-btn-sm" [disabled]="!online()" (click)="ask({ kind: 'leave', p })">{{ s.leave }}</button> }</td> }</tr>
                }</tbody></table></div>
            } @else { <p class="ww-muted">{{ s.participantsNone }}</p> }
            @if (editable() && !joined()) {
              <form [attr.data-ww-form]="f.join" class="ww-form lk-grid lk-phone" [attr.aria-label]="s.join" (submit)="$event.preventDefault(); join(r)" novalidate>
                <div class="ww-field"><label for="lj-crew">{{ s.crew }} <span class="ww-hint">{{ c.opt }}</span></label>
                  <input class="ww-input" id="lj-crew" name="crew" maxlength="100" [value]="crew()" (input)="crew.set($any($event.target).value)" /></div>
                @if (fail(f.join); as m) { <p class="ww-error" role="alert">{{ m }}</p> }
                <div><button type="submit" class="ww-btn" [disabled]="busy() || !online()">{{ s.join }}</button></div>
              </form>
            }
          </section>
        }

        <!-- responsible and handover (SAF-41, SAF-42) -->
        <section class="ww-card" aria-labelledby="lk-resp-h" data-testid="lk-responsible"><h2 id="lk-resp-h">{{ s.responsibleTitle }}</h2>
          <dl class="lk-dl">
            @for (k of roles; track k) {
              <dt>{{ roleLabel(k) }}</dt><dd>@if (currentOf(k); as x) { {{ x.name ?? c.dash }} <span class="ww-muted">({{ basisLabel(x.basis) }})</span> } @else { {{ k === 'responsible' ? s.noResponsible : c.dash }} }</dd>
            }
          </dl>
          @if (r.pendingHandover; as ph) { <p class="ww-hint" role="status" data-testid="lk-pending">{{ pendingLine(ph.fromName, ph.toName, ph.acknowledgedAt) }}</p> }
          @if (editable()) {
            @if (r.pendingHandover; as ph) {
              @if (ph.toUserId === me()) {
                @if (fail(f.handover); as m) { <p class="ww-error" role="alert">{{ m }}</p> }
                <button type="button" class="ww-btn ww-btn--primary" [disabled]="busy() || !online()" (click)="accept(r)">{{ s.accept }}</button>
              }
            } @else if (currentOf('responsible')?.userId === me()) {
              <form [attr.data-ww-form]="f.handover" class="ww-form lk-grid lk-phone" [attr.aria-label]="s.handover" (submit)="$event.preventDefault(); handOver(r)" novalidate>
                <p class="ww-hint">{{ s.handoverHint }}</p>
                <div class="ww-field" [class.is-invalid]="e(f.handover)['toUserId']"><label for="lh-to">{{ s.handoverTo }} <span class="ww-req">{{ c.req }}</span></label>
                  <select class="ww-select" id="lh-to" name="toUserId" [attr.aria-invalid]="e(f.handover)['toUserId'] ? 'true' : null" [attr.aria-describedby]="e(f.handover)['toUserId'] ? 'lh-to-e' : null" (change)="handTo.set($any($event.target).value)">
                    <option value="" [selected]="!handTo()">{{ c.choose }}</option>
                    @for (p of others(); track p.id) { <option [value]="p.id" [selected]="handTo() === p.id">{{ p.name }}</option> }
                  </select>@if (e(f.handover)['toUserId']) { <span class="ww-error" id="lh-to-e">{{ e(f.handover)['toUserId'] }}</span> }</div>
                @if (fail(f.handover); as m) { <p class="ww-error" role="alert">{{ m }}</p> }
                <div><button type="submit" class="ww-btn" [disabled]="busy() || !online()">{{ s.handover }}</button></div>
              </form>
            }
            <form [attr.data-ww-form]="f.responsible" class="ww-form lk-grid lk-phone" [attr.aria-label]="s.nameResponsible" (submit)="$event.preventDefault(); nameResponsible(r)" novalidate>
              <div class="ww-field" [class.is-invalid]="e(f.responsible)['role']"><label for="lr-role">{{ s.role }} <span class="ww-req">{{ c.req }}</span></label>
                <select class="ww-select" id="lr-role" name="role" (change)="role.set($any($event.target).value)">
                  @for (k of roles; track k) { <option [value]="k" [selected]="role() === k">{{ roleLabel(k) }}</option> }
                </select></div>
              <div class="ww-field" [class.is-invalid]="e(f.responsible)['userId']"><label for="lr-user">{{ s.participant }} <span class="ww-req">{{ c.req }}</span></label>
                <select class="ww-select" id="lr-user" name="userId" [attr.aria-invalid]="e(f.responsible)['userId'] ? 'true' : null" [attr.aria-describedby]="e(f.responsible)['userId'] ? 'lr-user-e' : null" (change)="namedUser.set($any($event.target).value)">
                  <option value="" [selected]="!namedUser()">{{ c.choose }}</option>
                  @for (p of people(); track p.id) { <option [value]="p.id" [selected]="namedUser() === p.id">{{ p.name }}</option> }
                </select>@if (e(f.responsible)['userId']) { <span class="ww-error" id="lr-user-e">{{ e(f.responsible)['userId'] }}</span> }</div>
              @if (currentOf(role())) {
                <div class="ww-field" [class.is-invalid]="e(f.responsible)['reason']"><label for="lr-reason">{{ c.reasonLabel }} <span class="ww-req">{{ c.req }}</span></label>
                  <input class="ww-input" id="lr-reason" name="reason" maxlength="500" [value]="namedReason()" [attr.aria-invalid]="e(f.responsible)['reason'] ? 'true' : null" [attr.aria-describedby]="e(f.responsible)['reason'] ? 'lr-reason-e' : 'lr-reason-h'" (input)="namedReason.set($any($event.target).value)" />
                  <span class="ww-hint" id="lr-reason-h">{{ s.replaceHint }}</span>
                  @if (e(f.responsible)['reason']) { <span class="ww-error" id="lr-reason-e">{{ e(f.responsible)['reason'] }}</span> }</div>
              }
              @if (fail(f.responsible); as m) { <p class="ww-error" role="alert">{{ m }}</p> }
              <div><button type="submit" class="ww-btn" [disabled]="busy() || !online()">{{ s.nameResponsible }}</button></div>
            </form>
          }
        </section>

        <!-- release (SAF-39): the release steps and the notice after release -->
        <section class="ww-card" aria-labelledby="lk-rel-h"><h2 id="lk-rel-h">{{ s.release }}</h2>
          <p class="ww-hint">{{ s.releaseIntro }}</p>
          <ul class="lk-release">@for (k of releaseSteps; track k) {
            <li><span>{{ stepLabel(k) }}</span>
              @if (latestStep(k); as x) { <ww-status-badge [label]="stepStatus(x.status)" [tone]="x.status === 'done' ? 'success' : 'warning'" /> }
              @else { <ww-status-badge [label]="s.releaseMissing" tone="neutral" />
                @if (editable()) { <button type="button" class="ww-btn ww-btn-sm" [attr.aria-label]="recordThisName(k)" (click)="pickStep(k, true)">{{ s.recordThis }}</button> } }</li>
          }</ul>
        </section>
      </div>
    } @else if (!loadError()) { <div class="ww-loading" role="status">{{ c.loading }}</div> }

    @if (dialog(); as dl) {
      @if (dl.kind === 'remove') {
        <ww-wo-dialog [heading]="name(s.removeTitle, dl.d)" [intro]="s.removeIntro" (dismissed)="dismiss(f.remove)">
          <form [attr.data-ww-form]="f.remove" class="ww-form lk-phone" (submit)="$event.preventDefault(); remove(dl.d)" novalidate>
            @if (fail(f.remove); as m) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><p>{{ m }}</p></div> }
            <div class="ww-field" [class.is-invalid]="e(f.remove)['removedAt']"><label for="lx-at">{{ s.removedAtLabel }} ({{ zone() }})</label>
              <input class="ww-input" id="lx-at" name="removedAt" type="datetime-local" [value]="removedAt()" [attr.aria-invalid]="e(f.remove)['removedAt'] ? 'true' : null" [attr.aria-describedby]="e(f.remove)['removedAt'] ? 'lx-at-e' : null" (input)="removedAt.set($any($event.target).value)" />
              @if (e(f.remove)['removedAt']) { <span class="ww-error" id="lx-at-e">{{ e(f.remove)['removedAt'] }}</span> }</div>
            <div class="ww-formfoot"><button type="button" class="ww-btn" (click)="dismiss(f.remove)">{{ c.cancel }}</button>
              <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy() || !online()">{{ s.remove }}</button></div>
          </form>
        </ww-wo-dialog>
      } @else if (dl.kind === 'other') {
        <ww-wo-dialog [heading]="name(s.removeByOtherTitle, dl.d)" [intro]="s.removeByOtherIntro" (dismissed)="dismiss(f.other)">
          <form [attr.data-ww-form]="f.other" class="ww-form lk-phone" (submit)="$event.preventDefault(); removeByOther(dl.d)" novalidate data-testid="lk-other-form">
            @if (fail(f.other); as m) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><p>{{ m }}</p></div> }
            <fieldset class="ww-fieldset"><legend>{{ s.factNotAtFacility }}</legend>
              <div class="ww-field" [class.is-invalid]="e(f.other)['verifiedBy']"><label for="lo-by">{{ s.verifiedBy }} <span class="ww-req">{{ c.req }}</span></label>
                <input class="ww-input" id="lo-by" name="verifiedBy" maxlength="200" [value]="verifiedBy()" [attr.aria-invalid]="e(f.other)['verifiedBy'] ? 'true' : null" [attr.aria-describedby]="e(f.other)['verifiedBy'] ? 'lo-by-e' : null" (input)="verifiedBy.set($any($event.target).value)" />
                @if (e(f.other)['verifiedBy']) { <span class="ww-error" id="lo-by-e">{{ e(f.other)['verifiedBy'] }}</span> }</div>
              <div class="ww-field" [class.is-invalid]="e(f.other)['verifiedAt']"><label for="lo-at">{{ s.verifiedAtLabel }} ({{ zone() }}) <span class="ww-req">{{ c.req }}</span></label>
                <input class="ww-input" id="lo-at" name="verifiedAt" type="datetime-local" [value]="otherVerifiedAt()" [attr.aria-invalid]="e(f.other)['verifiedAt'] ? 'true' : null" [attr.aria-describedby]="e(f.other)['verifiedAt'] ? 'lo-at-e' : null" (input)="otherVerifiedAt.set($any($event.target).value)" />
                @if (e(f.other)['verifiedAt']) { <span class="ww-error" id="lo-at-e">{{ e(f.other)['verifiedAt'] }}</span> }</div>
            </fieldset>
            <fieldset class="ww-fieldset"><legend>{{ s.factContact }}</legend>
              <div class="ww-field" [class.is-invalid]="e(f.other)['contactEfforts']"><label for="lo-contact">{{ s.contactEfforts }} <span class="ww-req">{{ c.req }}</span></label>
                <textarea class="ww-textarea" id="lo-contact" name="contactEfforts" rows="3" maxlength="1000" [value]="contactEfforts()" [attr.aria-invalid]="e(f.other)['contactEfforts'] ? 'true' : null" [attr.aria-describedby]="e(f.other)['contactEfforts'] ? 'lo-contact-e' : null" (input)="contactEfforts.set($any($event.target).value)"></textarea>
                @if (e(f.other)['contactEfforts']) { <span class="ww-error" id="lo-contact-e">{{ e(f.other)['contactEfforts'] }}</span> }</div>
            </fieldset>
            <fieldset class="ww-fieldset" [class.is-invalid]="e(f.other)['applierInformed']"><legend>{{ s.factInformed }}</legend>
              @for (k of informedOptions; track k) {
                <div class="ww-check"><input type="radio" [id]="'lo-inf-' + k" name="applierInformed" [value]="k" [checked]="applierInformed() === k" (change)="applierInformed.set(k)" /><label [for]="'lo-inf-' + k">{{ informedLabel(k) }}</label></div>
              }
              @if (e(f.other)['applierInformed']) { <span class="ww-error">{{ e(f.other)['applierInformed'] }}</span> }
              @if (applierInformed() === 'informed') {
                <div class="ww-field" [class.is-invalid]="e(f.other)['informedAt']"><label for="lo-inf-at">{{ s.informedAt }} ({{ zone() }}) <span class="ww-req">{{ c.req }}</span></label>
                  <input class="ww-input" id="lo-inf-at" name="informedAt" type="datetime-local" [value]="informedAt()" [attr.aria-invalid]="e(f.other)['informedAt'] ? 'true' : null" [attr.aria-describedby]="e(f.other)['informedAt'] ? 'lo-inf-at-e' : null" (input)="informedAt.set($any($event.target).value)" />
                  @if (e(f.other)['informedAt']) { <span class="ww-error" id="lo-inf-at-e">{{ e(f.other)['informedAt'] }}</span> }</div>
              }
            </fieldset>
            <div class="ww-formfoot"><button type="button" class="ww-btn" (click)="dismiss(f.other)">{{ c.cancel }}</button>
              <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy() || !online()">{{ s.removeByOther }}</button></div>
          </form>
        </ww-wo-dialog>
      } @else {
        <ww-wo-dialog [heading]="s.leaveTitle" (dismissed)="dismiss(f.leave)">
          <form [attr.data-ww-form]="f.leave" class="ww-form lk-phone" (submit)="$event.preventDefault(); leave(dl.p)" novalidate>
            @if (fail(f.leave); as m) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><p>{{ m }}</p></div> }
            <div class="ww-field" [class.is-invalid]="e(f.leave)['reason']"><label for="ll-reason">{{ s.leaveReason }} <span class="ww-req">{{ c.req }}</span></label>
              <textarea class="ww-textarea" id="ll-reason" name="reason" rows="2" maxlength="500" [value]="leaveReason()" [attr.aria-invalid]="e(f.leave)['reason'] ? 'true' : null" [attr.aria-describedby]="e(f.leave)['reason'] ? 'll-reason-e' : null" (input)="leaveReason.set($any($event.target).value)"></textarea>
              @if (e(f.leave)['reason']) { <span class="ww-error" id="ll-reason-e">{{ e(f.leave)['reason'] }}</span> }</div>
            <div class="ww-formfoot"><button type="button" class="ww-btn" (click)="dismiss(f.leave)">{{ c.cancel }}</button>
              <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy() || !online()">{{ s.leave }}</button></div>
          </form>
        </ww-wo-dialog>
      }
    }
  `,
})
export class LockoutDetailPage implements OnInit {
  readonly s = saf.lockout;
  readonly c = saf.common;
  readonly f = F;
  readonly noticeCode = NOTICE_CODE;
  readonly verification = VERIFICATION;
  readonly releaseSteps = RELEASE_STEPS;
  readonly roles = ['responsible', 'coordinator'];
  readonly phases = ['before', 'after'];
  readonly continuesReasons = Object.keys(saf.lockout.continuesReasons);
  readonly informedOptions = Object.keys(saf.lockout.informedOptions);
  readonly session = inject(Session);
  private readonly api = inject(Api);
  private readonly route = inject(ActivatedRoute);
  private readonly dirty = inject(DirtyTracker);
  private readonly toast = inject(Toast);
  readonly canEdit = this.session.can('pack_records.edit');
  readonly canApprove = this.session.can('pack_records.approve');
  readonly id = this.route.snapshot.paramMap.get('id') ?? '';
  readonly record = signal<LockoutRecord | null>(null);
  readonly layout = signal<PackLayout | null>(null);
  readonly loadError = signal<ApiError | null>(null);
  readonly people = signal<Person[]>([]);
  readonly done = signal<string | null>(null);
  readonly actionError = signal<string | null>(null);
  readonly closeOpen = signal<string[]>([]);
  readonly busy = signal(false);
  readonly dialog = signal<Dlg>(null);
  readonly online = signal(typeof navigator === 'undefined' ? true : navigator.onLine !== false);
  private readonly errs = signal<Partial<Record<FormKey, Record<string, string>>>>({});
  private readonly fails = signal<Partial<Record<FormKey, string>>>({});
  private readonly ops: Partial<Record<FormKey, string>> = {};
  // step
  readonly stepCode = signal('');
  readonly stepStatusValue = signal('done');
  readonly method = signal('');
  readonly methodNote = signal('');
  readonly verifiedAt = signal('');
  readonly stepReason = signal('');
  readonly continuesReason = signal('');
  // device
  readonly deviceId = signal('');
  readonly deviceKind = signal('');
  readonly pointLabel = signal('');
  readonly energyType = signal('');
  readonly removedAt = signal('');
  readonly verifiedBy = signal('');
  readonly otherVerifiedAt = signal('');
  readonly contactEfforts = signal('');
  readonly applierInformed = signal('');
  readonly informedAt = signal('');
  // notice, group, responsible
  readonly phase = signal('');
  readonly how = signal('');
  readonly toldIds = signal<string[]>([]);
  readonly toldNames = signal('');
  readonly crew = signal('');
  readonly leaveReason = signal('');
  readonly role = signal('responsible');
  readonly namedUser = signal('');
  readonly namedReason = signal('');
  readonly handTo = signal('');

  readonly me = computed(() => this.session.me()?.user.id ?? '');
  readonly zone = computed(() => siteZone(this.session.me(), this.record()?.siteId));
  readonly editable = computed(() => this.canEdit && this.record()?.status === 'open');
  readonly heading = computed(() => fmt(this.s.detailTitle, { wo: this.record()?.workOrderNumber ?? '' }).trim());
  readonly continuesOpen = computed(() => this.latestStep(CONTINUES)?.status === 'open');
  readonly joined = computed(() => (this.record()?.participants ?? []).some((p) => p.userId === this.me() && p.status === 'active'));
  readonly others = computed(() => this.people().filter((p) => p.id !== this.me()));
  readonly stepCodes = computed(() => {
    const choices = kindField(entryKind(this.layout(), 'step'), 'code')?.choices;
    return choices?.length ? choices : Object.keys(saf.lockout.stepCodes);
  });
  readonly methods = computed(() => {
    const choices = kindField(entryKind(this.layout(), 'step'), 'method')?.choices;
    return choices?.length ? choices : FALLBACK_METHODS;
  });
  /** open is offered only for verification continues (the server answers fields_invalid otherwise). */
  readonly stepStatuses = computed(() => (this.stepCode() === CONTINUES ? ['open', 'done', 'skipped'] : ['done', 'skipped']));

  zoneLine = () => fmt(this.s.zoneNote, { zone: this.zone() });
  at = (iso: string | null | undefined) => zoned(iso, this.zone());
  statusLabel = (st: string) => labelFrom(this.s.statuses, st);
  woStatus = (st: string) => labelFrom(this.s.woStatuses, st);
  stepLabel = (code: string) => labelFrom(this.s.stepCodes, code);
  stepStatus = (st: string) => labelFrom(this.s.stepStatuses, st);
  methodLabel = (m: string) => labelFrom(this.s.methods, m);
  deviceStatus = (st: string) => labelFrom(this.s.deviceStatuses, st);
  choiceLabel = (v: string | null) => labelFrom({}, v);
  phaseLabel = (p: string) => labelFrom(this.s.phases, p);
  participantStatus = (st: string) => labelFrom(this.s.participantStatuses, st);
  roleLabel = (k: string) => labelFrom(this.s.roles, k);
  basisLabel = (b: string | null) => labelFrom(this.s.bases, b);
  continuesLabel = (k: string) => labelFrom(this.s.continuesReasons, k);
  informedLabel = (k: string) => labelFrom(this.s.informedOptions, k);
  warning = (w: string) => this.s.warningText[w] ?? w;
  name = (template: string, d: LockoutDevice) => fmt(template, { id: d.deviceId });
  recordThisName = (k: string) => fmt(this.s.recordThisName, { step: this.stepLabel(k) });
  procedureLine = (r: LockoutRecord) => fmt(this.s.procedureLine, { id: r.procedureIdentifier ?? '', n: r.procedureRevisionNo ?? '' });
  pendingLine = (from: string | null, to: string | null, at: string) => fmt(this.s.pending, { from: from ?? this.c.dash, to: to ?? this.c.dash, at: this.at(at) });
  e = (k: FormKey) => this.errs()[k] ?? {};
  fail = (k: FormKey) => this.fails()[k] ?? null;
  fieldLabel = (kind: string, code: string, fallback: string) => kindField(entryKind(this.layout(), kind), code)?.label || fallback;
  maxOf = (kind: string, code: string) => kindField(entryKind(this.layout(), kind), code)?.maxLength ?? 200;
  choicesOf = (kind: string, code: string): string[] => kindField(entryKind(this.layout(), kind), code)?.choices ?? [];

  constructor() {
    if (typeof window !== 'undefined') {
      const on = () => this.online.set(true);
      const off = () => this.online.set(false);
      window.addEventListener('online', on);
      window.addEventListener('offline', off);
      inject(DestroyRef).onDestroy(() => {
        window.removeEventListener('online', on);
        window.removeEventListener('offline', off);
      });
    }
  }

  ngOnInit(): void {
    void readLayout(this.api, LOCKOUT_TYPE).then((t) => this.layout.set(t?.layout ?? null));
    void readRecordPeople(this.api, this.id).then((p) => this.people.set(p)); // Run 12 R5b (R5-D1, F868): the record's people, never GET /users
    void this.load();
  }

  async load(): Promise<void> {
    this.loadError.set(null);
    try {
      this.record.set(await this.api.get<LockoutRecord>(`/lockout-records/${this.id}`));
    } catch (x) {
      this.loadError.set(x as ApiError);
    }
  }

  latestStep(code: string) {
    const rows = (this.record()?.steps ?? []).filter((x) => x.code === code);
    return rows.length ? rows.reduce((a, b) => (b.seq > a.seq ? b : a)) : null;
  }

  currentOf(role: string) {
    return (this.record()?.responsible ?? []).find((x) => x.role === role && x.status === 'current') ?? null;
  }

  /** Removal by another person is offered only when the pinned procedure defines the exception (removalByOtherAvailable) and to an approver. */
  offersRemovalByOther(d: LockoutDevice): boolean {
    return d.removalByOtherAvailable && d.status === 'applied' && d.appliedBy !== this.me() && this.canApprove;
  }

  told(ids: string[], names: string[]): string {
    const list = [...ids.map((id) => this.people().find((p) => p.id === id)?.name ?? id), ...names];
    return list.length ? list.join(', ') : this.c.dash;
  }

  pickStep(code: string, focus = false): void {
    this.stepCode.set(code);
    if (code !== CONTINUES && this.stepStatusValue() === 'open') this.stepStatusValue.set('done');
    if (focus && typeof document !== 'undefined') queueMicrotask(() => (document.getElementById('ls-code') as HTMLElement | null)?.focus());
  }

  toggleTold(id: string, on: boolean): void {
    this.toldIds.set(on ? [...this.toldIds().filter((x) => x !== id), id] : this.toldIds().filter((x) => x !== id));
  }

  ask(d: Dlg): void {
    this.setErr(d?.kind === 'remove' ? F.remove : d?.kind === 'other' ? F.other : F.leave, {});
    this.removedAt.set('');
    this.verifiedBy.set('');
    this.otherVerifiedAt.set('');
    this.contactEfforts.set('');
    this.applierInformed.set('');
    this.informedAt.set('');
    this.leaveReason.set('');
    this.dialog.set(d);
  }

  dismiss(key: FormKey): void {
    this.dirty.clear(key);
    this.dialog.set(null);
  }

  // -------------------------------------------------------------------------------------------- writes

  async recordStep(r: LockoutRecord): Promise<void> {
    const e: Record<string, string> = {};
    const code = this.stepCode();
    const status = this.stepStatusValue();
    const reason = this.stepReason().trim();
    if (!code) e['code'] = this.s.stepRequired;
    if (status === 'skipped' && (reason.length < REASON_MIN || reason.length > REASON_MAX)) e['reason'] = fmt(this.c.reasonLength, { min: REASON_MIN, max: REASON_MAX });
    const verifying = code === VERIFICATION && status === 'done';
    const at = verifying ? isoInstant(this.verifiedAt(), this.zone()) : null;
    if (verifying) {
      if (!this.method()) e['method'] = this.s.methodRequired;
      if (this.method() === 'other' && !this.methodNote().trim()) e['methodNote'] = this.s.methodNoteRequired;
      if (!at) e['verifiedAt'] = this.s.verifiedRequired;
    }
    if (this.check(F.step, e)) return;
    await this.write(F.step, `/lockout-records/${r.id}/steps`, {
      code, status, method: verifying ? this.method() : null, methodNote: verifying ? this.methodNote().trim() || null : null, verifiedAt: at,
      reason: status === 'skipped' ? reason : null, continuesReason: null,
    }, this.s.stepRecorded, { code: 'code', reason: 'reason', skip_reason_required: 'reason', method: 'method', methodNote: 'methodNote', verifiedAt: 'verifiedAt' }, () => {
      this.stepCode.set('');
      this.stepStatusValue.set('done');
      this.method.set('');
      this.methodNote.set('');
      this.verifiedAt.set('');
      this.stepReason.set('');
    });
  }

  async endContinues(r: LockoutRecord): Promise<void> {
    if (this.check(F.continues, this.continuesReason() ? {} : { continuesReason: this.s.continuesReasonRequired })) return;
    await this.write(F.continues, `/lockout-records/${r.id}/steps`, { code: CONTINUES, status: 'done', continuesReason: this.continuesReason() }, this.s.continuesEnded,
      { continuesReason: 'continuesReason' }, () => this.continuesReason.set(''));
  }

  async applyDevice(r: LockoutRecord): Promise<void> {
    const id = this.deviceId().trim();
    if (this.check(F.device, id ? {} : { deviceId: this.s.deviceIdRequired })) return;
    await this.write(F.device, `/lockout-records/${r.id}/devices`, {
      deviceId: id, deviceKind: this.deviceKind().trim() || null, pointLabel: this.pointLabel().trim() || null, energyType: this.energyType().trim() || null,
    }, fmt(this.s.applied, { id }), {
      deviceId: 'deviceId', code: 'deviceId', device_kind: 'deviceKind', deviceKind: 'deviceKind', point_label: 'pointLabel', pointLabel: 'pointLabel', energy_type: 'energyType',
      energyType: 'energyType', entry_duplicate: 'deviceId', entry_actor_is_caller: 'deviceId',
    }, () => {
      this.deviceId.set('');
      this.deviceKind.set('');
      this.pointLabel.set('');
      this.energyType.set('');
    });
  }

  async remove(d: LockoutDevice): Promise<void> {
    const r = this.record();
    if (!r) return;
    const local = this.removedAt().trim();
    const at = local ? isoInstant(local, this.zone()) : null;
    if (this.check(F.remove, local && !at ? { removedAt: this.s.verifiedRequired } : {})) return;
    await this.write(F.remove, `/lockout-records/${r.id}/devices/${d.id}/remove`, { removedAt: at }, fmt(this.s.removed, { id: d.deviceId }),
      { removedAt: 'removedAt', fields_invalid: 'removedAt' }, () => this.dialog.set(null));
  }

  async removeByOther(d: LockoutDevice): Promise<void> {
    const r = this.record();
    if (!r) return;
    const e: Record<string, string> = {};
    const by = this.verifiedBy().trim();
    const efforts = this.contactEfforts().trim();
    const verifiedAt = isoInstant(this.otherVerifiedAt(), this.zone());
    const informedAt = this.applierInformed() === 'informed' ? isoInstant(this.informedAt(), this.zone()) : null;
    if (by.length < 2 || by.length > 200) e['verifiedBy'] = this.s.verifiedByRequired;
    if (!verifiedAt) e['verifiedAt'] = this.s.verifiedAtRequired;
    if (efforts.length < 10 || efforts.length > 1000) e['contactEfforts'] = this.s.contactRequired;
    if (!this.applierInformed()) e['applierInformed'] = this.s.informedRequired;
    else if (this.applierInformed() === 'informed' && !informedAt) e['informedAt'] = this.s.informedAtRequired;
    if (this.check(F.other, e)) return;
    await this.write(F.other, `/lockout-records/${r.id}/devices/${d.id}/remove-by-other`, {
      applierNotAtFacility: { verifiedBy: by, verifiedAt }, contactEfforts: efforts, applierInformed: this.applierInformed(), informedAt,
    }, fmt(this.s.removedByOther, { id: d.deviceId }), {
      verifiedBy: 'verifiedBy', verifiedAt: 'verifiedAt', contactEfforts: 'contactEfforts', applierInformed: 'applierInformed', informedAt: 'informedAt',
    }, () => this.dialog.set(null));
  }

  async recordNotice(r: LockoutRecord): Promise<void> {
    const names = this.toldNames().split(';').map((x) => x.trim()).filter((x) => x);
    const e: Record<string, string> = {};
    if (!this.phase()) e['phase'] = this.s.phaseRequired;
    if (!this.toldIds().length && !names.length) e['told'] = this.s.toldRequired;
    if (!this.how().trim()) e['how'] = this.s.howRequired;
    if (this.check(F.notice, e)) return;
    await this.write(F.notice, `/lockout-records/${r.id}/notifications`, { phase: this.phase(), notifiedUserIds: this.toldIds(), notifiedNames: names, how: this.how().trim() },
      this.s.noticeRecorded, { phase: 'phase', how: 'how', notifiedUserIds: 'told', notifiedNames: 'told' }, () => {
        this.phase.set('');
        this.how.set('');
        this.toldIds.set([]);
        this.toldNames.set('');
      });
  }

  async join(r: LockoutRecord): Promise<void> {
    await this.write(F.join, `/lockout-records/${r.id}/participants`, { crew: this.crew().trim() || null }, this.s.joined, { crew: 'crew' }, () => this.crew.set(''));
  }

  async leave(p: LockoutParticipant): Promise<void> {
    const r = this.record();
    if (!r) return;
    const reason = this.leaveReason().trim();
    if (this.check(F.leave, reason.length < REASON_MIN || reason.length > REASON_MAX ? { reason: fmt(this.c.reasonLength, { min: REASON_MIN, max: REASON_MAX }) } : {})) return;
    await this.write(F.leave, `/lockout-records/${r.id}/participants/${p.entryId}/leave`, { reason }, this.s.left, { reason: 'reason' }, () => this.dialog.set(null));
  }

  async nameResponsible(r: LockoutRecord): Promise<void> {
    const e: Record<string, string> = {};
    const replacing = !!this.currentOf(this.role());
    const reason = this.namedReason().trim();
    if (!this.role()) e['role'] = this.s.roleRequired;
    if (!this.namedUser()) e['userId'] = this.s.personRequired;
    if (replacing && (reason.length < REASON_MIN || reason.length > REASON_MAX)) e['reason'] = fmt(this.c.reasonLength, { min: REASON_MIN, max: REASON_MAX });
    if (this.check(F.responsible, e)) return;
    await this.write(F.responsible, `/lockout-records/${r.id}/responsible`, { role: this.role(), userId: this.namedUser(), reason: reason || null }, this.s.named,
      { role: 'role', userId: 'userId', reason: 'reason' }, () => {
        this.namedUser.set('');
        this.namedReason.set('');
      });
  }

  async handOver(r: LockoutRecord): Promise<void> {
    if (this.check(F.handover, this.handTo() ? {} : { toUserId: this.s.personRequired })) return;
    await this.write(F.handover, `/lockout-records/${r.id}/handover`, { side: 'offgoing', toUserId: this.handTo() }, this.s.handoverSent,
      { toUserId: 'toUserId', handover_same_person: 'toUserId' }, () => this.handTo.set(''));
  }

  async accept(r: LockoutRecord): Promise<void> {
    await this.write(F.handover, `/lockout-records/${r.id}/handover`, { side: 'oncoming', toUserId: null }, this.s.accepted, {});
  }

  /** Close: the generic status route (close_requires); 409 close_requirements_open lists each open item. */
  async close(r: LockoutRecord): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.actionError.set(null);
    this.closeOpen.set([]);
    this.done.set(null);
    try {
      await this.api.post(`/pack-records/${r.id}/status`, { toStatus: 'closed', reason: null });
      this.done.set(this.s.closed);
      this.toast.show(this.s.closed);
      await this.load();
    } catch (x) {
      const items = closeItems(x);
      if (items.length) this.closeOpen.set(items);
      else this.actionError.set(messageOf(x, this.c.failed));
    } finally {
      this.busy.set(false);
    }
  }

  private setErr(k: FormKey, e: Record<string, string>): void {
    this.errs.set({ ...this.errs(), [k]: e });
  }

  private setFail(k: FormKey, m: string | null): void {
    const next = { ...this.fails() };
    if (m) next[k] = m;
    else delete next[k];
    this.fails.set(next);
  }

  /** The screen's own checks of a form; true when something is missing (nothing is sent). */
  private check(k: FormKey, e: Record<string, string>): boolean {
    this.setErr(k, e);
    if (Object.keys(e).length) this.setFail(k, null);
    return Object.keys(e).length > 0;
  }

  /**
   * One lockout write: the client operation id of the form (kept for a retry after an answer that was not definitive), the server's per-field
   * messages under their fields, the typed values kept on any refusal (A5); on success the form is cleared and the record read again.
   */
  private async write(k: FormKey, path: string, body: unknown, ok: string, names: Record<string, string>, reset?: () => void): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.setFail(k, null);
    this.done.set(null);
    this.closeOpen.set([]);
    const op = (this.ops[k] ??= operationId());
    try {
      await this.api.post(path, body, { 'X-Client-Operation-Id': op });
      delete this.ops[k];
      this.setErr(k, {});
      this.dirty.clear(k);
      reset?.();
      this.done.set(ok);
      this.toast.show(ok);
      await this.load();
    } catch (x) {
      if (!keepsOperation(x)) delete this.ops[k];
      this.setErr(k, lockoutFieldErrors(x, names));
      this.setFail(k, keepsOperation(x) ? this.c.notSaved : messageOf(x, this.c.failed));
    } finally {
      this.busy.set(false);
    }
  }
}
