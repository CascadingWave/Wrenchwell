import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { rq2 } from '../../core/strings/requests-r2b';
import { rq3 } from '../../core/strings/requests-r3a';
import { DirtyTracker } from '../../shell/dirty';
import { RestoreForm } from '../../shell/restore-form';
import { Saved } from '../../shell/feedback';
import { StateBanner } from '../../shell/ui';
import { StatusBadge, Tone } from '../../shell/table/status-badge';
import { rq } from '../../core/strings/requests';
import { tec } from '../../core/strings/technician';
import { drf } from '../../core/strings/drafts-r7b';
import { WoDialog } from '../work-orders/dialog';
import { CommentThread } from '../comments/thread';
import {
  WRQ_ASK_FORM, WRQ_DECLINE_FORM, WRQ_DISCARD_FORM, WRQ_DUPLICATE_FORM, WRQ_REJECT_DECLINE_FORM, WRQ_REOPEN_FORM, WRQ_RESTORE_FORM, WRQ_SPAM_FORM,
  WRQ_UNFLAG_FORM, WRQ_UNMERGE_FORM,
} from './form-keys';
import { RequestLookups, displayReference, shortDateTime } from './models';
import { s6 } from '../../core/strings/safety-r6';
import { flt } from '../../core/strings/fleet'; // Run 13 R2 (FLT-34): lazy strings
import { DVIR_GROUPS } from '../fleet/dvir-models';
import { ListValue, PackType, isoInstant, itemsOf, layoutFields, listChoices, refusal as codedRefusal } from '../pack-records/pack-models';
import { isRetryableFailure, uuidv7 } from '../work-orders/client-id';
import { CategoryField, HistoryEntry, answerText } from './models-r2b';
import {
  COMMENT_MAX, DeclineReason, ackedAt, DuplicateItem, LinkedWorkOrder, OPEN_STATUSES, REASON_MAX, RequestDetailR3, allowedOf, codeOfProblem, derivedActions, reasonIdOf,
  workOrderIdOfProblem, workOrderOf,
} from './models-r3a';

/** The dialogs of the detail: the four the UI spec draws, and the reason dialogs it does not. */
type DialogKind = 'ask' | 'decline' | 'merge' | 'spam' | 'restore' | 'discard' | 'reopen' | 'unmerge' | 'reject' | 'unflag' | 'withdraw' | 'incident' | 'dvir';

/** Run 12 R6 (SAF-67): the record type a safety concern request converts to (the incidents pack's), and the form key of its dialog. */
const INCIDENT_TYPE = 'safety_incident';
const WRQ_INCIDENT_FORM = 'request-convert-incident';
/** Run 13 R2 (FLT-34, FL11): the pack record type a defect report request converts to (the Fleet DVIR), and the form key of its dialog. */
const DVIR_TARGET = 'dvir';
const WRQ_DVIR_FORM = 'request-convert-dvir';

/** A reason-only dialog: its action route, form key, title, form name, button and result text. */
interface ReasonDialog {
  action: string;
  key: string;
  title: string;
  label: string;
  button: string;
  intro: string;
  done: string;
  danger: boolean;
}

const D = rq3.dialog;
const A = rq3.actions;
const REASON_DIALOGS: Partial<Record<DialogKind, ReasonDialog>> = {
  spam: { action: 'spam', key: WRQ_SPAM_FORM, title: D.spamTitle, label: D.spamLabel, button: D.spamButton, intro: D.spamIntro, done: A.spammed, danger: true },
  restore: { action: 'restore', key: WRQ_RESTORE_FORM, title: D.restoreTitle, label: D.restoreLabel, button: D.restoreButton, intro: '', done: A.restored, danger: false },
  discard: { action: 'discard', key: WRQ_DISCARD_FORM, title: D.discardTitle, label: D.discardLabel, button: D.discardButton, intro: D.discardIntro, done: A.discarded, danger: true },
  reopen: { action: 'reopen', key: WRQ_REOPEN_FORM, title: D.reopenTitle, label: D.reopenLabel, button: D.reopenButton, intro: '', done: A.reopened, danger: false },
  unmerge: { action: 'unmerge', key: WRQ_UNMERGE_FORM, title: D.unmergeTitle, label: D.unmergeLabel, button: D.unmergeButton, intro: '', done: A.unmerged, danger: false },
  reject: { action: 'reject-decline', key: WRQ_REJECT_DECLINE_FORM, title: D.rejectTitle, label: D.rejectLabel, button: D.rejectButton, intro: '', done: A.rejectedDecline, danger: false },
  unflag: { action: 'unflag-safety', key: WRQ_UNFLAG_FORM, title: D.unflagTitle, label: D.unflagLabel, button: D.unflagButton, intro: D.unflagIntro, done: A.unflagged, danger: false },
};

/**
 * scr-wrq-detail (/requests/:id; F36 read view, R3a triage). Header with the reference, the staff status label, the word
 * "Safety" and the age. R3a adds, by what the server allows (allowedActions; derived from the status and the caller's
 * permissions when the server sends none): the safety acknowledge banner at the top with a large Acknowledge (T22), the
 * held banner with Release to queue (T5) and Discard (T6), the action bar (Start review T7, Approve and convert T14 on
 * its own page, Ask for information T8, Decline T10 or, on a safety concern, the proposed decline T11 that a different
 * reviewer confirms or rejects T12/T13, Mark duplicate T15 and Undo merge T16, Mark spam T17 and Restore from spam T18,
 * Reopen, Remove safety flag T24), the similar open items (WRQ-15, rule based), the comment panel (F39 subset) and, once
 * converted, the work order's number and status with a link. A 409/412 shows that someone else acted and reloads.
 * The signed-in requester (no requests.triage) sees the requester view: the status, the comments visible to them, a
 * reply and Withdraw (T19). One column at 320 px.
 */
@Component({
  selector: 'ww-request-detail',
  imports: [RouterLink, StateBanner, StatusBadge, WoDialog, CommentThread, RestoreForm],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`
    :host { display: block; min-width: 0; }
    .ww-rq-tabs { display: flex; flex-wrap: wrap; border-bottom: 1px solid var(--ww-border); margin: var(--ww-s4) 0; }
    .ww-rq-tabs button { all: unset; box-sizing: border-box; display: inline-flex; align-items: center; min-height: 44px; padding: 0 var(--ww-s4); color: var(--ww-ink); cursor: pointer; border-bottom: 3px solid transparent; }
    .ww-rq-tabs button[aria-selected="true"] { color: var(--ww-brand-dark); font-weight: 600; border-bottom-color: var(--ww-brand-dark); }
    .ww-rq-tabs button:focus-visible { outline: 2px solid var(--ww-focus); outline-offset: -2px; }
    .ww-rq-head { display: inline-flex; flex-wrap: wrap; gap: var(--ww-s2); align-items: center; }
    .ww-kv dd { overflow-wrap: anywhere; }
    .ww-rq-actions { display: flex; flex-wrap: wrap; gap: var(--ww-s2); margin: var(--ww-s3) 0; }
    .ww-rq-actions .ww-btn, .ww-rq-big { min-height: 44px; }
    .ww-rq-big { min-width: 44px; font-size: 1.05rem; }
    .ww-rq-similar { list-style: none; padding: 0; margin: 0; display: grid; gap: var(--ww-s2); }
    .ww-rq-similar a { display: inline-flex; align-items: center; min-height: 44px; overflow-wrap: anywhere; }
    .ww-rq-dlg textarea, .ww-rq-dlg input, .ww-rq-dlg select { width: 100%; box-sizing: border-box; }
    @media (max-width: 480px) { .ww-rq-actions .ww-btn { flex: 1 1 100%; min-height: 48px; } }
  `],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/requests">{{ c.crumbRequests }}</a></li><li aria-current="page">{{ crumb() }}</li></ol></nav>
    @if (loadError(); as e) {
      <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ crumb() }}</h1></div></div>
      @if (e.kind === 'not-found' || e.kind === 'denied') {
        <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
          <div><h2>{{ s.notFoundTitle }}</h2><p>{{ s.notFoundBody }}</p>
            <div class="ww-actions"><a class="ww-btn" routerLink="/requests">{{ s.back }}</a></div></div></div>
      } @else {
        <ww-state [error]="e" [what]="s.what" [unavailableTitle]="s.unavailableTitle" [unavailableBody]="s.unavailableBody" (retry)="load()" />
      }
    } @else if (loading()) {
      <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ crumb() }}</h1></div></div>
      <div class="ww-card" role="status" aria-live="polite"><div class="ww-progress"><i></i></div><div class="ww-loading">{{ s.loading }}</div></div>
    } @else if (r(); as v) {
      <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ title() }}</h1>
        <p class="ww-sub"><span class="ww-rq-head">@if (v.safetyFlag) { <ww-status-badge [label]="c.safety" tone="warning" /> }
          <ww-status-badge [label]="statusText(v.status, v.statusLabel)" [tone]="tone(v.status)" /><span>{{ reportedLine() }}</span></span></p></div></div>

      @if (refusal(); as f) {
        <div class="ww-banner ww-banner--error" role="alert" id="rq-refusal" tabindex="-1"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
          <div><h2>{{ f.title }}</h2><p>{{ f.body }}</p>
            @if (f.orderId) { <div class="ww-actions"><a class="ww-btn" [routerLink]="['/work-orders', f.orderId]">{{ f.orderLink }}</a></div> }</div></div>
      }

      @if (needsAck()) {
        <div class="ww-banner ww-banner--hold" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9650;</span>
          <div><h2>{{ b.ackTitle }}</h2><p>{{ b.ackBody }}</p>
            @if (has('ack-safety')) { <div class="ww-actions"><button class="ww-btn ww-btn--primary ww-rq-big" type="button" [disabled]="busy()" (click)="act('ack-safety', {}, a.acked)">{{ a.ack }}</button></div> }</div></div>
      } @else if (v.safetyFlag) {
        <div class="ww-banner ww-banner--hold" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9650;</span>
          <div><h2>{{ s.safetyTitle }}</h2><p>{{ s.safetyBody }}</p>@if (ackedLine(); as l) { <p>{{ l }}</p> }</div></div>
      }

      @if (v.status === 'held') {
        <div class="ww-banner ww-banner--hold" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9650;</span>
          <div><h2>{{ b.heldTitle }}</h2><p>{{ b.heldBody }}</p></div></div>
      } @else if (v.status === 'pending_second_review') {
        <div class="ww-banner ww-banner--hold" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9650;</span>
          <div><h2>{{ b.pendingTitle }}</h2><p>{{ b.pendingBody }}</p></div></div>
      } @else if (v.status === 'converted') {
        <div class="ww-banner ww-banner--success" role="status"><span class="ww-banner-ico" aria-hidden="true">&#10003;</span>
          <div><h2>{{ b.convertedTitle }}</h2><p>{{ convertedLine() }}</p>
            @if (order(); as o) { @if (canSeeOrders) { <div class="ww-actions"><a class="ww-btn" [routerLink]="['/work-orders', o.id]">{{ openOrderText() }}</a></div> } }</div></div>
      } @else if (v.status === 'converted_to_incident') {
        <!-- Run 12 R6 (SAF-67, S21): the request kept; the incident is linked only for a person who sees it (the server names it to them alone) -->
        <div class="ww-banner ww-banner--success" role="status" data-testid="rq-incident"><span class="ww-banner-ico" aria-hidden="true">&#10003;</span>
          <div><h2>{{ x6.bannerTitle }}</h2><p>{{ x6.bannerBody }}</p>
            @if (incidentId(); as inc) { <div class="ww-actions"><a class="ww-btn" [routerLink]="['/records/pack', incidentType, inc]">{{ x6.open }}</a></div> }</div></div>
      } @else if (v.status === 'converted_to_record') {
        <!-- Run 13 R2 (FLT-34): the request kept; the defect report is linked for a person who reads the shop's reports -->
        <div class="ww-banner ww-banner--success" role="status" data-testid="rq-dvir"><span class="ww-banner-ico" aria-hidden="true">&#10003;</span>
          <div><h2>{{ xd.bannerTitle }}</h2><p>{{ xd.bannerBody }}</p>
            @if (dvirId(); as rec) { @if (canSeeIncidents) { <div class="ww-actions"><a class="ww-btn" [routerLink]="['/fleet/dvir', rec, 'certify']">{{ xd.open }}</a></div> } }</div></div>
      } @else if (v.status === 'declined') {
        <div class="ww-banner ww-banner--info" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9432;</span>
          <div><h2>{{ b.declinedTitle }}</h2>@if (declineLine(); as l) { <p>{{ l }}</p> }</div></div>
      } @else if (v.status === 'duplicate') {
        <div class="ww-banner ww-banner--info" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9432;</span>
          <div><h2>{{ b.duplicateTitle }}</h2>@if (mergedLine(); as l) { <p>{{ l }}</p> }</div></div>
      } @else if (v.status === 'spam') {
        <div class="ww-banner ww-banner--info" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9432;</span>
          <div><h2>{{ b.spamTitle }}</h2><p>{{ b.spamBody }}</p></div></div>
      } @else if (v.status === 'withdrawn') {
        <div class="ww-banner ww-banner--info" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9432;</span>
          <div><h2>{{ b.withdrawnTitle }}</h2></div></div>
      }

      @if (buttons().length) {
        <div class="ww-rq-actions" role="group" [attr.aria-label]="a.groupLabel">
          @for (x of buttons(); track x.id) {
            <button type="button" class="ww-btn" [class.ww-btn--primary]="x.primary" [class.ww-btn--danger]="x.danger" [disabled]="busy()" (click)="press(x.id)">{{ x.label }}</button>
          }
        </div>
      } @else if (!requesterView && !triage) {
        <p><span class="ww-chip ww-chip--info">{{ a.readOnly }}</span> {{ a.readOnlyBody }}</p>
      }

      @if (requesterView) {
        <div class="ww-card"><h2>{{ rs.statusTitle }}</h2>
          <p><span class="ww-chip ww-chip--info">{{ statusText(v.status, v.statusLabel) }}</span></p>
          @if (v.status === 'declined' && declineText()) { <p>{{ ownerDeclineLine() }}</p> }
          <p class="ww-hint">{{ rs.noNames }}</p></div>
      }

      <div class="ww-rq-tabs" role="tablist" [attr.aria-label]="s.tabsLabel">
        <button type="button" role="tab" id="rqd-tab-details" aria-controls="rqd-panel" [attr.aria-selected]="tab() === 'details'" [attr.tabindex]="tab() === 'details' ? 0 : -1"
          (click)="tab.set('details')" (keydown)="tabKey($event)">{{ s.tabDetails }}</button>
        <button type="button" role="tab" id="rqd-tab-history" aria-controls="rqd-panel" [attr.aria-selected]="tab() === 'history'" [attr.tabindex]="tab() === 'history' ? 0 : -1"
          (click)="tab.set('history')" (keydown)="tabKey($event)">{{ s.tabHistory }}</button>
      </div>
      <div id="rqd-panel" role="tabpanel" [attr.aria-labelledby]="tab() === 'details' ? 'rqd-tab-details' : 'rqd-tab-history'">
        @if (tab() === 'details') {
          <div class="ww-card"><h2>{{ s.request }}</h2>
            <dl class="ww-kv">
              <dt>{{ s.reference }}</dt><dd class="ww-mono">{{ ref() }}</dd>
              <dt>{{ s.reported }}</dt><dd>{{ reportedBy() }}</dd>
              <dt>{{ s.problem }}</dt><dd>{{ v.description }}</dd>
              <dt>{{ s.site }}</dt><dd>{{ v.siteName }}</dd>
              <dt>{{ s.location }}</dt><dd>{{ v.locationLabel }}</dd>
              <dt>{{ s.asset }}</dt><dd>{{ v.assetName || s.noAsset }}</dd>
              <dt>{{ s.category }}</dt><dd>{{ categoryLine() }}</dd>
              <dt>{{ s.routed }}</dt><dd>{{ teamName() || s.notRouted }}</dd>
              <dt>{{ s.urgency }}</dt><dd>{{ urgencyLine() }}</dd>
            </dl></div>
          @if (v.category?.fields?.length) {
            <div class="ww-card"><h2>{{ s.answers }}</h2><p class="ww-hint">{{ versionLine() }}</p>
              <dl class="ww-kv">
                @for (f of v.category!.fields; track f.key) { <dt>{{ f.label }}</dt><dd>{{ answer(f) }}</dd> }
              </dl></div>
          }
          <div class="ww-card"><h2>{{ s.requester }}</h2>
            <dl class="ww-kv">
              <dt>{{ s.name }}</dt><dd>{{ v.requesterName || v.contactName || s.noName }}</dd>
              @if (v.contactEmail) { <dt>{{ s.email }}</dt><dd>{{ v.contactEmail }}</dd> }
              @if (v.contactVerified !== null && v.contactVerified !== undefined) { <dt>{{ s.verified }}</dt><dd>{{ v.contactVerified ? c.yes : c.no }}</dd> }
            </dl></div>
          <div class="ww-card"><h2>{{ photosTitle() }}</h2>
            @if (photos().length) {
              <ul class="ww-chip-set">
                @for (ph of photos(); track ph.id; let i = $index) {
                  @if (ph.held) { <li class="ww-chip ww-chip--warning">{{ s.photoHeld }}</li> }
                  @else { <li class="ww-chip ww-chip--success">{{ photoLine(i, ph.sniffedType) }}</li> }
                }
              </ul>
            } @else { <p>{{ s.noPhotos }}</p> }
          </div>
          @if (showSimilar()) {
            <section class="ww-card" aria-labelledby="rq-sim-h"><h2 id="rq-sim-h">{{ sm.title }}</h2>
              @if (similarError()) { <p>{{ sm.unavailable }}</p> }
              @else if (similar() === null) { <p role="status">{{ sm.loading }}</p> }
              @else if (!similar()!.length) { <p>{{ sm.none }}</p> }
              @else {
                <p>{{ similarCount() }}</p>
                <ul class="ww-rq-similar">
                  @for (d of similar()!; track d.kind + d.id) {
                    <li><a [routerLink]="d.kind === 'work_order' ? ['/work-orders', d.id] : ['/requests', d.id]">{{ dupLabel(d) }}</a> ({{ d.kind === 'work_order' ? sm.workOrder : sm.request }})</li>
                  }
                </ul>
              }
              <p class="ww-hint">{{ sm.hint }}</p>
            </section>
          }
          <!-- R5b: the shared scr-cmt-thread (mentions, photos, edit, hide; the R3a accessible names kept) -->
          <ww-cmt-thread subjectType="request" [subjectId]="v.id" [initial]="v.comments ?? null" [canPost]="canComment()" [canReply]="ownerCanReply()"
            [requesterView]="requesterView" [safetyFlagged]="!!v.safetyFlag" [hasRequester]="true" (posted)="refresh()" />
        } @else {
          @if (history().length) {
            <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table">
              <caption class="ww-sr">{{ s.historyCaption }}</caption>
              <thead><tr><th scope="col">{{ s.colWhen }}</th><th scope="col">{{ s.colFrom }}</th><th scope="col">{{ s.colTo }}</th><th scope="col">{{ s.colBy }}</th><th scope="col">{{ s.colReason }}</th></tr></thead>
              <tbody>@for (h of history(); track $index) {
                <tr><td><time [attr.datetime]="h.at">{{ when(h.at) }}</time></td><td>{{ h.from ? statusText(h.from) : c.dash }}</td><td>{{ statusText(h.to) }}</td>
                  <td>{{ h.actorName || c.dash }}</td><td>{{ h.reason || c.dash }}</td></tr>
              }</tbody>
            </table></div>
            <p class="ww-hint">{{ s.zone }}</p>
          } @else { <p>{{ s.noHistory }}</p> }
        }
      </div>
    }

    @if (dlg(); as k) {
      @switch (k) {
        @case ('ask') {
          <ww-wo-dialog [heading]="d.askTitle" (dismissed)="close()">
            <form class="ww-form ww-rq-dlg" [attr.data-ww-form]="askKey" [attr.aria-label]="d.askLabel" novalidate (submit)="$event.preventDefault(); ask()">
              @if (dlgError()) { <div class="ww-banner ww-banner--error" role="alert"><div><h3>{{ a.notChangedTitle }}</h3><p>{{ dlgError() }}</p></div></div> }
              <div class="ww-field" [class.is-invalid]="!!errs()['text']"><label for="rq-ask-t">{{ d.question }} <span class="ww-req">{{ c3.req }}</span></label>
                <textarea class="ww-input" id="rq-ask-t" name="rq-ask-t" rows="3" [attr.maxlength]="commentMax" [value]="text()" (input)="text.set($any($event.target).value)"
                  [attr.aria-invalid]="!!errs()['text']" aria-describedby="rq-ask-h rq-ask-e"></textarea>
                <span class="ww-hint" id="rq-ask-h">{{ d.questionHint }}</span>
                @if (errs()['text']) { <span class="ww-error" id="rq-ask-e">{{ errs()['text'] }}</span> }</div>
              <div class="ww-dialog-actions"><button class="ww-btn" type="button" (click)="close()">{{ c3.cancel }}</button>
                <button class="ww-btn ww-btn--primary" type="submit" [disabled]="busy()">{{ d.sendQuestion }}</button></div>
            </form>
          </ww-wo-dialog>
        }
        @case ('decline') {
          <ww-wo-dialog [heading]="d.declineTitle" [intro]="r()?.safetyFlag ? d.declineSafetyNote : ''" (dismissed)="close()">
            <form class="ww-form ww-rq-dlg" wwRestore [attr.data-ww-form]="declineKey" [attr.aria-label]="d.declineLabel" novalidate (input)="lost.set(null)" (change)="lost.set(null)" (submit)="$event.preventDefault(); decline()">
              @if (lost()) {
                <div class="ww-banner ww-banner--error" role="alert"><div><h3>{{ tc.notSaved }}</h3><p>{{ tc.notSavedBody }}</p>
                  <div class="ww-actions"><button type="button" class="ww-btn ww-btn--primary" [disabled]="busy()" (click)="retryLost()">{{ retryText }}</button></div></div></div>
              } @else if (dlgError()) { <div class="ww-banner ww-banner--error" role="alert"><div><h3>{{ a.notChangedTitle }}</h3><p>{{ dlgError() }}</p></div></div> }
              <div class="ww-field" [class.is-invalid]="!!errs()['reason']"><label for="rq-dc-r">{{ d.reason }} <span class="ww-req">{{ c3.req }}</span></label>
                <select class="ww-select" id="rq-dc-r" name="rq-dc-r" (change)="reasonId.set($any($event.target).value)" [attr.aria-invalid]="!!errs()['reason']" aria-describedby="rq-dc-r-h rq-dc-r-e">
                  <option value="" [selected]="!reasonId()">{{ d.chooseReason }}</option>
                  @for (x of reasons(); track reasonIdOf(x)) { <option [value]="reasonIdOf(x)" [selected]="reasonIdOf(x) === reasonId()">{{ x.label }}</option> }
                </select>
                <span class="ww-hint" id="rq-dc-r-h">{{ reasonsLoaded() && !reasons().length ? d.noReasons : d.reasonHint }}</span>
                @if (errs()['reason']) { <span class="ww-error" id="rq-dc-r-e">{{ errs()['reason'] }}</span> }</div>
              <div class="ww-field" [class.is-invalid]="!!errs()['text']"><label for="rq-dc-t">{{ d.message }} <span class="ww-req">{{ c3.req }}</span></label>
                <textarea class="ww-input" id="rq-dc-t" name="rq-dc-t" rows="3" [attr.maxlength]="reasonMax" [value]="text()" (input)="text.set($any($event.target).value)"
                  [attr.aria-invalid]="!!errs()['text']" aria-describedby="rq-dc-t-h rq-dc-t-e"></textarea>
                <span class="ww-hint" id="rq-dc-t-h">{{ d.messageHint }}</span>
                @if (errs()['text']) { <span class="ww-error" id="rq-dc-t-e">{{ errs()['text'] }}</span> }</div>
              <div class="ww-dialog-actions"><button class="ww-btn" type="button" (click)="close()">{{ c3.cancel }}</button>
                <button class="ww-btn ww-btn--danger" type="submit" [disabled]="busy()">{{ d.declineButton }}</button></div>
            </form>
          </ww-wo-dialog>
        }
        @case ('merge') {
          <ww-wo-dialog [heading]="d.mergeTitle" (dismissed)="close()">
            <form class="ww-form ww-rq-dlg" [attr.data-ww-form]="mergeKey" [attr.aria-label]="d.mergeLabel" novalidate (submit)="$event.preventDefault(); merge()">
              @if (dlgError()) { <div class="ww-banner ww-banner--error" role="alert"><div><h3>{{ a.notChangedTitle }}</h3><p>{{ dlgError() }}</p></div></div> }
              <div class="ww-field" [class.is-invalid]="!!errs()['target']"><label for="rq-du-t">{{ d.survivor }} <span class="ww-req">{{ c3.req }}</span></label>
                <select class="ww-select" id="rq-du-t" name="rq-du-t" (change)="target.set($any($event.target).value)" [attr.aria-invalid]="!!errs()['target']" aria-describedby="rq-du-t-h rq-du-t-e">
                  <option value="" [selected]="!target()">{{ d.chooseSurvivor }}</option>
                  @for (x of similar() ?? []; track x.kind + x.id) { <option [value]="x.kind + ':' + x.id" [selected]="x.kind + ':' + x.id === target()">{{ dupLabel(x) }}</option> }
                </select>
                <span class="ww-hint" id="rq-du-t-h">{{ (similar() ?? []).length ? d.survivorHint : d.noSurvivors }}</span>
                @if (errs()['target']) { <span class="ww-error" id="rq-du-t-e">{{ errs()['target'] }}</span> }</div>
              <div class="ww-field" [class.is-invalid]="!!errs()['text']"><label for="rq-du-r">{{ d.reasonText }} <span class="ww-req">{{ c3.req }}</span></label>
                <input class="ww-input" id="rq-du-r" name="rq-du-r" type="text" [attr.maxlength]="reasonMax" [value]="text()" (input)="text.set($any($event.target).value)"
                  [attr.aria-invalid]="!!errs()['text']" aria-describedby="rq-du-r-e" />
                @if (errs()['text']) { <span class="ww-error" id="rq-du-r-e">{{ errs()['text'] }}</span> }</div>
              <div class="ww-dialog-actions"><button class="ww-btn" type="button" (click)="close()">{{ c3.cancel }}</button>
                <button class="ww-btn ww-btn--primary" type="submit" [disabled]="busy()">{{ d.mergeButton }}</button></div>
            </form>
          </ww-wo-dialog>
        }
        @case ('incident') {
          <ww-wo-dialog [heading]="x6.title" [intro]="x6.intro" (dismissed)="close()">
            <form class="ww-form ww-rq-dlg" [attr.data-ww-form]="incidentKey" [attr.aria-label]="x6.title" novalidate (submit)="$event.preventDefault(); toIncident()">
              @if (!incidentTypes().length && incidentRead()) { <p class="ww-hint">{{ x6.typesUnavailable }}</p> }
              <div class="ww-field" [class.is-invalid]="!!errs()['incidentType']"><label for="rq-in-t">{{ x6.type }} <span class="ww-req">{{ c3.req }}</span></label>
                <select class="ww-select" id="rq-in-t" name="rq-in-t" (change)="incType.set($any($event.target).value)" [attr.aria-invalid]="!!errs()['incidentType']"
                  [attr.aria-describedby]="errs()['incidentType'] ? 'rq-in-t-e' : null">
                  <option value="" [selected]="!incType()">{{ x6.chooseType }}</option>
                  @for (o of incidentTypes(); track o.code) { <option [value]="o.code" [selected]="o.code === incType()">{{ o.label }}</option> }
                </select>
                @if (errs()['incidentType']) { <span class="ww-error" id="rq-in-t-e">{{ errs()['incidentType'] }}</span> }</div>
              <div class="ww-field" [class.is-invalid]="!!errs()['severity']"><label for="rq-in-s">{{ x6.severity }} <span class="ww-req">{{ c3.opt }}</span></label>
                <select class="ww-select" id="rq-in-s" name="rq-in-s" (change)="incSeverity.set($any($event.target).value)" [attr.aria-invalid]="!!errs()['severity']"
                  [attr.aria-describedby]="errs()['severity'] ? 'rq-in-s-e' : null">
                  <option value="" [selected]="!incSeverity()">{{ x6.chooseSeverity }}</option>
                  @for (o of severities(); track o.code) { <option [value]="o.code" [selected]="o.code === incSeverity()">{{ o.label }}</option> }
                </select>
                @if (errs()['severity']) { <span class="ww-error" id="rq-in-s-e">{{ errs()['severity'] }}</span> }</div>
              <div class="ww-field" [class.is-invalid]="!!errs()['occurredAt']"><label for="rq-in-o">{{ x6.occurredAt }} <span class="ww-req">{{ c3.opt }}</span></label>
                <input class="ww-input" id="rq-in-o" name="rq-in-o" type="datetime-local" [value]="incOccurred()" (input)="incOccurred.set($any($event.target).value)"
                  [attr.aria-invalid]="!!errs()['occurredAt']" [attr.aria-describedby]="'rq-in-o-h' + (errs()['occurredAt'] ? ' rq-in-o-e' : '')" />
                <span class="ww-hint" id="rq-in-o-h">{{ occurredHint() }}</span>
                @if (errs()['occurredAt']) { <span class="ww-error" id="rq-in-o-e">{{ errs()['occurredAt'] }}</span> }</div>
              <div class="ww-dialog-actions"><button class="ww-btn" type="button" (click)="close()">{{ c3.cancel }}</button>
                <button class="ww-btn ww-btn--primary" type="submit" [disabled]="busy()">{{ x6.submit }}</button></div>
              <!-- Run 12 R6 (SAF-67 AC2): a refusal (already converted, not a safety concern, person only) is shown under the action; the entries stay -->
              @if (dlgError()) { <div class="ww-banner ww-banner--error" role="alert" data-testid="rq-incident-refused"><div><h3>{{ a.notChangedTitle }}</h3><p>{{ dlgError() }}</p></div></div> }
            </form>
          </ww-wo-dialog>
        }
        @case ('dvir') {
          <ww-wo-dialog [heading]="xd.title" [intro]="xd.intro" (dismissed)="close()">
            <form class="ww-form ww-rq-dlg" [attr.data-ww-form]="dvirKey" [attr.aria-label]="xd.title" novalidate (submit)="$event.preventDefault(); toDvir()">
              @if (!r()?.assetId) { <p class="ww-hint">{{ xd.noAsset }}</p> }
              <div class="ww-field" [class.is-invalid]="!!errs()['group']"><label for="rq-dv-g">{{ xd.group }} <span class="ww-req">{{ c3.req }}</span></label>
                <select class="ww-select" id="rq-dv-g" name="rq-dv-g" (change)="dvGroup.set($any($event.target).value)" [attr.aria-invalid]="!!errs()['group']"
                  [attr.aria-describedby]="errs()['group'] ? 'rq-dv-g-e' : null">
                  <option value="" [selected]="!dvGroup()">{{ xd.chooseGroup }}</option>
                  @for (g of dvirGroups; track g) { <option [value]="g" [selected]="g === dvGroup()">{{ groupText(g) }}</option> }
                </select>
                @if (errs()['group']) { <span class="ww-error" id="rq-dv-g-e">{{ errs()['group'] }}</span> }</div>
              <div class="ww-field"><label for="rq-dv-i">{{ xd.item }}</label>
                <input class="ww-input" id="rq-dv-i" name="rq-dv-i" type="text" maxlength="200" [value]="dvItem()" (input)="dvItem.set($any($event.target).value)" /></div>
              <div class="ww-field" [class.is-invalid]="!!errs()['description']"><label for="rq-dv-d">{{ xd.description }} <span class="ww-req">{{ c3.req }}</span></label>
                <textarea class="ww-input" id="rq-dv-d" name="rq-dv-d" rows="3" maxlength="2000" [value]="dvDescription()" (input)="dvDescription.set($any($event.target).value)"
                  [attr.aria-invalid]="!!errs()['description']" [attr.aria-describedby]="errs()['description'] ? 'rq-dv-d-e' : null"></textarea>
                @if (errs()['description']) { <span class="ww-error" id="rq-dv-d-e">{{ errs()['description'] }}</span> }</div>
              <div class="ww-dialog-actions"><button class="ww-btn" type="button" (click)="close()">{{ c3.cancel }}</button>
                <button class="ww-btn ww-btn--primary" type="submit" [disabled]="busy() || !r()?.assetId">{{ xd.submit }}</button></div>
              @if (dlgError()) { <div class="ww-banner ww-banner--error" role="alert" data-testid="rq-dvir-refused"><div><h3>{{ a.notChangedTitle }}</h3><p>{{ dlgError() }}</p></div></div> }
            </form>
          </ww-wo-dialog>
        }
        @case ('withdraw') {
          <ww-wo-dialog [heading]="d.withdrawTitle" [intro]="d.withdrawIntro" (dismissed)="close()">
            @if (dlgError()) { <div class="ww-banner ww-banner--error" role="alert"><div><h3>{{ a.notChangedTitle }}</h3><p>{{ dlgError() }}</p></div></div> }
            <div class="ww-dialog-actions"><button class="ww-btn" type="button" (click)="close()">{{ d.keep }}</button>
              <button class="ww-btn ww-btn--danger" type="button" [disabled]="busy()" (click)="withdraw()">{{ d.withdrawButton }}</button></div>
          </ww-wo-dialog>
        }
        @default {
          @if (reasonDialog(); as rd) {
            <ww-wo-dialog [heading]="rd.title" [intro]="rd.intro" (dismissed)="close()">
              <form class="ww-form ww-rq-dlg" [attr.data-ww-form]="rd.key" [attr.aria-label]="rd.label" novalidate (submit)="$event.preventDefault(); reasonAct(rd)">
                @if (dlgError()) { <div class="ww-banner ww-banner--error" role="alert"><div><h3>{{ a.notChangedTitle }}</h3><p>{{ dlgError() }}</p></div></div> }
                <div class="ww-field" [class.is-invalid]="!!errs()['text']"><label for="rq-rs-t">{{ d.reasonText }} <span class="ww-req">{{ c3.req }}</span></label>
                  <input class="ww-input" id="rq-rs-t" name="rq-rs-t" type="text" [attr.maxlength]="reasonMax" [value]="text()" (input)="text.set($any($event.target).value)"
                    [attr.aria-invalid]="!!errs()['text']" aria-describedby="rq-rs-e" />
                  @if (errs()['text']) { <span class="ww-error" id="rq-rs-e">{{ errs()['text'] }}</span> }</div>
                <div class="ww-dialog-actions"><button class="ww-btn" type="button" (click)="close()">{{ c3.cancel }}</button>
                  <button class="ww-btn" [class.ww-btn--danger]="rd.danger" [class.ww-btn--primary]="!rd.danger" type="submit" [disabled]="busy()">{{ rd.button }}</button></div>
              </form>
            </ww-wo-dialog>
          }
        }
      }
    }
  `,
})
export class RequestDetailPage implements OnInit {
  readonly s = rq2.detail;
  readonly c = rq2.common;
  readonly c3 = rq3.common;
  readonly a = rq3.actions;
  readonly b = rq3.banner;
  readonly d = rq3.dialog;
  readonly sm = rq3.similar;
  readonly rs = rq3.requester;
  readonly askKey = WRQ_ASK_FORM;
  readonly declineKey = WRQ_DECLINE_FORM;
  readonly mergeKey = WRQ_DUPLICATE_FORM;
  readonly commentMax = COMMENT_MAX;
  readonly reasonMax = REASON_MAX;
  readonly reasonIdOf = reasonIdOf;
  private readonly api = inject(Api);
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly session = inject(Session);
  private readonly dirty = inject(DirtyTracker);
  private readonly savedFb = inject(Saved);
  private id = '';

  /** Reviewers triage; a person with requests.view only (the requester, PEN-31) sees the requester view. */
  readonly triage = this.session.can('requests.triage');
  readonly requesterView = !this.triage && !this.session.can('audit.view') && !this.session.can('requests.administer');
  readonly canSeeOrders = this.session.can('work_orders.view');

  readonly r = signal<RequestDetailR3 | null>(null);
  readonly loading = signal(true);
  readonly loadError = signal<ApiError | null>(null);
  readonly tab = signal<'details' | 'history'>('details');
  readonly busy = signal(false);
  readonly refusal = signal<{ title: string; body: string; orderId: string | null; orderLink: string } | null>(null);
  readonly orderInfo = signal<LinkedWorkOrder | null>(null);
  readonly similar = signal<DuplicateItem[] | null>(null);
  readonly similarError = signal(false);
  private similarFor = '';

  // dialog state
  readonly dlg = signal<DialogKind | null>(null);
  readonly text = signal('');
  readonly reasonId = signal('');
  readonly target = signal('');
  readonly errs = signal<Record<string, string>>({});
  readonly dlgError = signal('');
  /**
   * MOB-25-AC1 (Run 3 R7b): the decline whose answer never arrived (status 0). The dialog stays open with its text, says "Not saved,
   * no connection" and Retry posts exactly the same body (same reason, message and row version) once more.
   */
  readonly lost = signal<{ action: string; fields: Record<string, unknown>; done: string; key?: string; rowVersion: number } | null>(null);
  readonly tc = tec.common;
  readonly retryText = drf.retry;
  readonly reasons = signal<DeclineReason[]>([]);
  readonly reasonsLoaded = signal(false);

  // Run 12 R6 (SAF-67, F530): Convert to incident (requests.triage and pack_records.create at the request's site; the server decides)
  readonly x6 = s6.convert;
  readonly incidentKey = WRQ_INCIDENT_FORM;
  readonly incidentType = INCIDENT_TYPE;
  readonly canIncident = this.triage && this.session.can('pack_records.create');
  readonly canSeeIncidents = this.session.can('pack_records.view');
  /** The incident type's list fields (incident_type, severity) as its layout in force answers them (read when the dialog opens). */
  readonly incidentFields = signal<{ types: ListValue[]; severities: ListValue[] } | null>(null);
  readonly incidentRead = signal(false);
  readonly incidentTypes = computed(() => this.incidentFields()?.types ?? []);
  readonly severities = computed(() => this.incidentFields()?.severities ?? []);
  readonly incType = signal('');
  readonly incSeverity = signal('');
  readonly incOccurred = signal('');
  /** The incident just made from this request (the answer of the conversion), before the next read names it. */
  readonly madeIncident = signal<string | null>(null);
  /** One operation per opening of the dialog; kept for the retry after an answer that was not definitive (no answer, timeout, 5xx). */
  private incidentOp = uuidv7();
  /** The site's zone: the occurred-at is typed on the site's wall clock, the zone named. */
  readonly siteZone = computed(() => this.session.me()?.sites?.find((x) => x.id === this.r()?.siteId)?.timeZone || this.session.me()?.organization?.defaultTimeZone || 'UTC');
  readonly occurredHint = computed(() => fmt(this.x6.occurredHint, { zone: this.siteZone() }));
  /** The incident to link: the server names it only to a reader who sees it; the conversion's own answer for the person who just made it. */
  readonly incidentId = computed(() => (this.canSeeIncidents ? (this.r()?.convertedIncidentId ?? this.madeIncident()) : null));

  // Run 13 R2 (FLT-34, FL11): Convert to defect report (requests.triage at the request's site; a person only; the server decides)
  readonly xd = flt.request;
  readonly dvirKey = WRQ_DVIR_FORM;
  readonly dvirGroups = DVIR_GROUPS;
  readonly dvGroup = signal('');
  readonly dvItem = signal('');
  readonly dvDescription = signal('');
  private dvirOp = uuidv7();
  /** The defect report just made from this request, before the next read names it. */
  readonly madeDvir = signal<string | null>(null);
  readonly dvirId = computed(() => {
    const v = this.r();
    return v?.convertedRecordId ?? v?.convertedPackRecordId ?? v?.convertedIncidentId ?? this.madeDvir();
  });
  readonly isDefectReport = computed(() => !!this.r()?.defectReport || !!this.r()?.defectGroupCode);
  groupText = (code: string) => flt.groups[code] ?? code;

  readonly ref = computed(() => displayReference(this.r()?.referenceCode ?? ''));
  readonly crumb = computed(() => (this.r() ? this.ref() : rq2.queue.crumb));
  readonly title = computed(() => fmt(this.s.title, { ref: this.ref() }));
  readonly history = computed<HistoryEntry[]>(() => [...(this.r()?.history ?? [])].sort((a, b) => (a.at ?? '').localeCompare(b.at ?? '')));
  readonly photos = computed(() => [...(this.r()?.attachments ?? [])].sort((a, b) => (a.ordinal ?? 0) - (b.ordinal ?? 0)));
  readonly photosTitle = computed(() => fmt(this.s.photos, { count: this.photos().length }));
  readonly teamName = computed(() => {
    const v = this.r();
    const t = v?.routedTeam;
    return (typeof t === 'string' ? t : t?.name) || v?.routedTeamName || '';
  });
  readonly categoryLine = computed(() => {
    const k = this.r()?.category;
    return k ? fmt(this.s.categoryVersion, { name: k.name, version: k.version }) : this.s.noCategory;
  });
  readonly versionLine = computed(() => fmt(this.s.answersVersion, { version: this.r()?.category?.version ?? 1 }));
  readonly urgencyLine = computed(() => {
    const u = this.r()?.suggestedUrgency ?? '';
    return fmt(this.s.urgencyNote, { urgency: rq.urgency[u] ?? u });
  });
  readonly reportedBy = computed(() => {
    const v = this.r();
    if (!v) return '';
    const who = v.requesterName || v.contactName;
    const source = rq2.source[v.source] ?? v.source;
    return who ? fmt(this.s.reportedBy, { when: shortDateTime(v.submittedAt), who, source }) : fmt(this.s.reportedAt, { when: shortDateTime(v.submittedAt), source });
  });
  readonly reportedLine = computed(() => fmt(this.s.sub, { age: shortDateTime(this.r()?.submittedAt) }));

  /** What the caller may do now: the server's list, else derived from the status and permissions. */
  readonly allowed = computed<Set<string>>(() => {
    const v = this.r();
    if (!v) return new Set();
    const fromServer = allowedOf(v);
    if (fromServer) return fromServer;
    if (this.requesterView) {
      const own = new Set<string>();
      if (OPEN_STATUSES.includes(v.status)) own.add('withdraw');
      if (OPEN_STATUSES.includes(v.status) && v.status !== 'held') own.add('reply');
      return own;
    }
    return derivedActions(v, (p) => this.session.can(p));
  });
  readonly isOpen = computed(() => OPEN_STATUSES.includes(this.r()?.status ?? ''));
  readonly needsAck = computed(() => {
    const v = this.r();
    if (!v?.safetyFlag || !this.isOpen()) return false;
    if (this.has('ack-safety')) return true;
    return !ackedAt(v) && v.safetyAcknowledged !== true && allowedOf(v) === null && this.triage;
  });
  readonly ackedLine = computed(() => {
    const v = this.r();
    const at = ackedAt(v);
    if (!v || !at) return '';
    const who = v.triage?.safetyAcknowledgedByName ?? v.safetyAcknowledgedByName;
    return fmt(this.b.ackedBody, { when: shortDateTime(at), who: who ? fmt(this.b.ackedWho, { who }) : '' });
  });
  readonly order = computed<LinkedWorkOrder | null>(() => {
    const base = workOrderOf(this.r());
    if (!base) return null;
    const extra = this.orderInfo();
    return extra && extra.id === base.id ? { ...base, ...Object.fromEntries(Object.entries(extra).filter(([, x]) => x !== null && x !== undefined)) } : base;
  });
  readonly convertedLine = computed(() => {
    const o = this.order();
    if (!o?.number) return this.b.convertedNoNumber;
    return fmt(this.b.convertedBody, { number: o.number, status: o.statusLabel || o.status || this.c.dash });
  });
  readonly openOrderText = computed(() => fmt(this.b.openOrder, { number: this.order()?.number ?? '' }).trim());
  readonly declineText = computed(() => this.r()?.declineReasonText || '');
  readonly declineLine = computed(() => {
    const v = this.r();
    const parts = [v?.declineReason, this.declineText() ? fmt(this.b.declinedBody, { text: this.declineText() }) : ''].filter(Boolean);
    return parts.join('. ');
  });
  readonly ownerDeclineLine = computed(() => fmt(this.rs.declinedReason, { text: this.declineText() }));
  readonly mergedLine = computed(() => {
    const v = this.r();
    const m = v?.mergedInto;
    const target = v?.mergedIntoReference || m?.reference || m?.number || (m?.referenceCode ? displayReference(m.referenceCode) : '');
    return target ? fmt(this.b.duplicateBody, { target }) : '';
  });
  readonly showSimilar = computed(() => this.triage && this.isOpen() && this.r()?.status !== 'held');
  readonly similarCount = computed(() => {
    const n = this.similar()?.length ?? 0;
    return n === 1 ? this.sm.countOne : fmt(this.sm.count, { count: n });
  });
  /** Reviewers post comments (the server's action list names transitions only, so this follows the permission). */
  readonly canComment = computed(() => this.triage && !this.requesterView && !!this.r());
  /** The signed-in requester replies while the request is open and past holding (T9 when it needs information). */
  readonly ownerCanReply = computed(() => this.requesterView && this.isOpen() && !['held', 'awaiting_confirmation'].includes(this.r()?.status ?? ''));
  readonly reasonDialog = computed(() => {
    const k = this.dlg();
    return k ? (REASON_DIALOGS[k] ?? null) : null;
  });

  /** The action bar in the UI spec's order; the acknowledge button lives in the safety banner. */
  readonly buttons = computed(() => {
    const has = (x: string) => this.allowed().has(x);
    const out: { id: string; label: string; primary?: boolean; danger?: boolean }[] = [];
    if (has('release')) out.push({ id: 'release', label: this.a.release, primary: true });
    if (has('start-review')) out.push({ id: 'start-review', label: this.a.startReview });
    if (has('convert')) out.push({ id: 'convert', label: this.a.convert, primary: !has('release') });
    // Run 12 R6 (SAF-67): a safety concern that can be converted can also become an incident (a person only; the server decides the site rights)
    if (has('convert') && this.r()?.safetyFlag && this.canIncident) out.push({ id: 'incident', label: s6.convert.action });
    // Run 13 R2 (FLT-34): a defect report request that can be converted can also become a Fleet defect report (requests.triage)
    if (has('convert') && this.isDefectReport() && this.triage) out.push({ id: 'dvir', label: flt.request.action });
    if (has('ask')) out.push({ id: 'ask', label: this.a.ask });
    if (has('decline') || has('propose-decline')) out.push({ id: 'decline', label: this.a.decline, danger: true });
    if (has('confirm-decline')) out.push({ id: 'confirm-decline', label: this.a.confirmDecline, danger: true });
    if (has('reject-decline')) out.push({ id: 'reject', label: this.a.rejectDecline });
    if (has('merge')) out.push({ id: 'merge', label: this.a.merge });
    if (has('unmerge')) out.push({ id: 'unmerge', label: this.a.unmerge });
    if (has('spam')) out.push({ id: 'spam', label: this.a.spam });
    if (has('restore')) out.push({ id: 'restore', label: this.a.restore, primary: true });
    if (has('discard')) out.push({ id: 'discard', label: this.a.discard });
    if (has('reopen')) out.push({ id: 'reopen', label: this.a.reopen });
    if (has('unflag-safety')) out.push({ id: 'unflag', label: this.a.unflag });
    if (has('withdraw')) out.push({ id: 'withdraw', label: this.a.withdraw, danger: true });
    return out;
  });

  has = (x: string) => this.allowed().has(x);
  statusText = (code: string, label?: string | null) => rq2.status[code] ?? (code === 'converted_to_record' ? flt.request.status : null) ?? label ?? code;
  tone = (code: string): Tone => (code === 'converted' ? 'success' : code === 'declined' || code === 'spam' ? 'danger' : code === 'held' || code === 'pending_second_review' || code === 'needs_information' ? 'warning' : 'info');
  when = (iso: string) => shortDateTime(iso);
  photoLine = (i: number, type?: string | null) => fmt(this.s.photoChecked, { n: i + 1, type: type || this.c.dash });
  answer = (f: CategoryField) => answerText(f, this.r()?.category?.values?.[f.key]);
  dupLabel = (x: DuplicateItem) => {
    const ref = x.kind === 'work_order' ? (x.reference || x.number || '') : displayReference(x.reference || x.referenceCode || '');
    const what = x.title || x.summary || x.description || '';
    return [ref, what].filter(Boolean).join(' ');
  };

  ngOnInit(): void {
    this.route.paramMap.subscribe((p) => {
      this.id = p.get('id') ?? '';
      this.r.set(null);
      this.similar.set(null);
      this.similarFor = '';
      this.refusal.set(null);
      void this.load();
    });
  }

  async load(): Promise<void> {
    this.loading.set(true);
    this.loadError.set(null);
    try {
      this.show(await this.api.get<RequestDetailR3>(`/requests/${encodeURIComponent(this.id)}`));
    } catch (x) {
      this.loadError.set(x as ApiError);
    } finally {
      this.loading.set(false);
    }
  }

  /** A fresh copy without the loading state (after an action or a comment). */
  async refresh(): Promise<void> {
    try {
      this.show(await this.api.get<RequestDetailR3>(`/requests/${encodeURIComponent(this.id)}`));
    } catch (x) {
      this.loadError.set(x as ApiError);
    }
  }

  private show(v: RequestDetailR3): void {
    this.r.set(v);
    const o = workOrderOf(v);
    if (o && !o.number && this.canSeeOrders && this.orderInfo()?.id !== o.id) void this.loadOrder(o.id);
    if (this.showSimilar() && this.similarFor !== v.id) void this.loadSimilar(v.id);
  }

  /** The order's number and status when the request names only its id. */
  private async loadOrder(id: string): Promise<void> {
    try {
      const w = await this.api.get<{ id: string; number: string; status: string; statusLabel?: string }>(`/work-orders/${encodeURIComponent(id)}`);
      this.orderInfo.set({ id: w.id, number: w.number, status: w.status, statusLabel: w.statusLabel ?? null });
    } catch {
      // the banner still names the conversion without the number
    }
  }

  private async loadSimilar(id: string): Promise<void> {
    this.similarFor = id;
    this.similarError.set(false);
    try {
      const res = await this.api.get<DuplicateItem[] | { items?: DuplicateItem[] }>(`/requests/${encodeURIComponent(id)}/duplicates`);
      this.similar.set((Array.isArray(res) ? res : (res.items ?? [])).filter((x) => !(x.kind === 'request' && x.id === id)));
    } catch {
      this.similar.set([]);
      this.similarError.set(true);
    }
  }

  private async loadReasons(): Promise<void> {
    if (this.reasonsLoaded()) return;
    try {
      const lk = await this.api.get<RequestLookups & { declineReasons?: DeclineReason[] | null }>('/requests/lookups');
      this.reasons.set(lk.declineReasons ?? []);
    } catch {
      this.reasons.set([]);
    } finally {
      this.reasonsLoaded.set(true);
    }
  }

  // ------------------------------------------------------------------ dialogs

  press(id: string): void {
    this.refusal.set(null);
    switch (id) {
      case 'release': void this.act('release', {}, this.a.released); return;
      case 'start-review': void this.act('start-review', {}, this.a.started); return;
      case 'confirm-decline': void this.act('confirm-decline', {}, this.a.confirmedDecline); return;
      case 'convert': void this.router.navigate(['/requests', this.id, 'convert']); return;
      case 'decline': void this.loadReasons(); break;
      case 'merge': if (this.similarFor !== this.id) void this.loadSimilar(this.id); break;
      case 'incident': this.openIncident(); break;
      case 'dvir': this.openDvir(); break;
    }
    this.text.set('');
    this.reasonId.set('');
    this.target.set('');
    this.errs.set({});
    this.dlgError.set('');
    this.lost.set(null);
    this.dlg.set(id as DialogKind);
  }

  /** Cancel or Esc: the dialog closes and its form's unsaved state is forgotten. */
  close(): void {
    const k = this.dlg();
    const key = k === 'ask' ? this.askKey : k === 'decline' ? this.declineKey : k === 'merge' ? this.mergeKey : k === 'incident' ? this.incidentKey : k === 'dvir' ? this.dvirKey : k ? REASON_DIALOGS[k]?.key : undefined;
    if (key) this.dirty.clear(key);
    this.dlg.set(null);
  }

  /** Run 12 R6 (SAF-67): a new conversion attempt; the incident type's layout is read once (its list fields' values, F1006). */
  private openIncident(): void {
    this.incType.set('');
    this.incSeverity.set('');
    this.incOccurred.set('');
    this.incidentOp = uuidv7();
    if (this.incidentFields()) return;
    void this.api.get<unknown>('/pack-records/types').then((b) => {
      const t = itemsOf<PackType>(b).find((x) => x.code === INCIDENT_TYPE);
      const fields = layoutFields(t?.layout, t);
      const values = (code: string) => {
        const f = fields.find((x) => x.code === code);
        return f ? listChoices(f, null) : [];
      };
      this.incidentFields.set({ types: values('incident_type'), severities: values('severity') });
      this.incidentRead.set(true);
    }, () => this.incidentRead.set(true));
  }

  /**
   * Run 12 R6 (SAF-67, F530, F921): POST /requests/{id}/convert-to-incident {incidentType, severity?, occurredAt?} with X-Client-Operation-Id.
   * 201: the dialog closes, the request is read again (converted_to_incident) and the incident is linked for its viewer. A refusal stays in
   * the dialog under the action with the entries kept: 409 request_already_converted, 422 request_not_safety_concern, 403 person only or
   * rights, 422 fields_invalid at the field it names; a refusal that changes the request's state (already converted) reads it again.
   */
  async toIncident(): Promise<void> {
    const v = this.r();
    if (!v || this.busy()) return;
    const e: Record<string, string> = {};
    if (!this.incType()) e['incidentType'] = this.x6.typeRequired;
    if (this.invalid(e, 'rq-in-t')) return;
    const occurredAt = this.incOccurred() ? isoInstant(this.incOccurred(), this.siteZone()) : null;
    this.busy.set(true);
    this.dlgError.set('');
    try {
      const made = await this.api.post<{ requestId: string; incidentId: string }>(`/requests/${encodeURIComponent(v.id)}/convert-to-incident`,
        { incidentType: this.incType(), severity: this.incSeverity() || null, occurredAt }, { 'X-Client-Operation-Id': this.incidentOp });
      this.incidentOp = uuidv7();
      this.dirty.clear(this.incidentKey);
      this.dlg.set(null);
      this.madeIncident.set(made?.incidentId ?? null);
      this.savedFb.saved(this.x6.done);
      await this.refresh();
      setTimeout(() => document.getElementById('page-h')?.focus());
    } catch (x) {
      const status = x instanceof ApiError ? x.status : 0;
      if (!(status === 0 || status === 408 || isRetryableFailure({ status }))) this.incidentOp = uuidv7(); // a definitive refusal ends the operation
      const err = x instanceof ApiError ? x : null;
      if (err?.kind === 'validation') {
        const fe = err.fieldErrors();
        const out: Record<string, string> = {};
        for (const [k, m] of Object.entries(fe)) {
          const n = k.toLowerCase();
          if (n.includes('incident_type') || n.includes('incidenttype')) out['incidentType'] = m;
          else if (n.includes('severity')) out['severity'] = m;
          else if (n.includes('occurred')) out['occurredAt'] = m;
        }
        this.errs.set(out);
      }
      this.dlgError.set(codedRefusal(x).detail ?? (err?.message || this.a.notChangedTitle));
      if (codedRefusal(x).code === 'request_already_converted') void this.refresh();
    } finally {
      this.busy.set(false);
    }
  }

  /** Run 13 R2 (FLT-34): a new conversion attempt, the group and description prefilled from the request. */
  private openDvir(): void {
    const v = this.r();
    this.dvGroup.set(v?.defectGroupCode && (DVIR_GROUPS as readonly string[]).includes(v.defectGroupCode) ? v.defectGroupCode : '');
    this.dvItem.set('');
    this.dvDescription.set(v?.description ?? '');
    this.dvirOp = uuidv7();
  }

  /**
   * Run 13 R2 (FLT-34, FL11; D7): POST /requests/{id}/convert-to-record {targetCode "dvir", defects [{groupCode, item, description}]} with
   * X-Client-Operation-Id. 201: the dialog closes and the request is read again (converted_to_record). A refusal stays in the dialog with
   * the entries kept (409 request_already_converted reads the request again).
   */
  async toDvir(): Promise<void> {
    const v = this.r();
    if (!v || this.busy()) return;
    const e: Record<string, string> = {};
    if (!this.dvGroup()) e['group'] = this.xd.groupRequired;
    if (!this.dvDescription().trim()) e['description'] = this.xd.descriptionRequired;
    if (this.invalid(e, e['group'] ? 'rq-dv-g' : 'rq-dv-d')) return;
    this.busy.set(true);
    this.dlgError.set('');
    try {
      const made = await this.api.post<{ id?: string; recordId?: string; packRecordId?: string }>(`/requests/${encodeURIComponent(v.id)}/convert-to-record`,
        { targetCode: DVIR_TARGET, defects: [{ groupCode: this.dvGroup(), item: this.dvItem().trim() || null, description: this.dvDescription().trim() }] },
        { 'X-Client-Operation-Id': this.dvirOp });
      this.dvirOp = uuidv7();
      this.dirty.clear(this.dvirKey);
      this.dlg.set(null);
      this.madeDvir.set(made?.recordId ?? made?.packRecordId ?? made?.id ?? null);
      this.savedFb.saved(this.xd.done);
      await this.refresh();
      setTimeout(() => document.getElementById('page-h')?.focus());
    } catch (x) {
      const status = x instanceof ApiError ? x.status : 0;
      if (!(status === 0 || status === 408 || isRetryableFailure({ status }))) this.dvirOp = uuidv7();
      const code = codedRefusal(x).code;
      this.dlgError.set((code && flt.codes[code]) || codedRefusal(x).detail || (x instanceof ApiError ? x.message : '') || this.a.notChangedTitle);
      if (code === 'request_already_converted') void this.refresh();
    } finally {
      this.busy.set(false);
    }
  }

  private reasonCheck(): string | null {
    const t = this.text().trim();
    if (!t) return this.d.reasonTextRequired;
    if (t.length > REASON_MAX) return this.d.reasonTextLong;
    return null;
  }

  ask(): void {
    const t = this.text().trim();
    const e: Record<string, string> = {};
    if (!t) e['text'] = this.d.questionRequired;
    else if (t.length > COMMENT_MAX) e['text'] = this.d.textLong;
    if (this.invalid(e, 'rq-ask-t')) return;
    void this.act('ask', { question: t }, this.a.asked, this.askKey);
  }

  decline(): void {
    const e: Record<string, string> = {};
    if (!this.reasonId()) e['reason'] = this.d.reasonRequired;
    const t = this.text().trim();
    if (!t) e['text'] = this.d.messageRequired;
    else if (t.length > REASON_MAX) e['text'] = this.d.reasonTextLong;
    if (this.invalid(e, e['reason'] ? 'rq-dc-r' : 'rq-dc-t')) return;
    const propose = this.has('propose-decline') && !this.has('decline');
    void this.act(propose ? 'propose-decline' : 'decline', { reasonId: this.reasonId(), text: t }, propose ? this.a.proposed : this.a.declined, this.declineKey);
  }

  merge(): void {
    const e: Record<string, string> = {};
    if (!this.target()) e['target'] = this.d.survivorRequired;
    const re = this.reasonCheck();
    if (re) e['text'] = re;
    if (this.invalid(e, e['target'] ? 'rq-du-t' : 'rq-du-r')) return;
    const [targetKind, targetId] = this.target().split(':');
    void this.act('merge', { targetKind, targetId, reason: this.text().trim() }, this.a.merged, this.mergeKey);
  }

  reasonAct(rd: ReasonDialog): void {
    const re = this.reasonCheck();
    if (this.invalid(re ? { text: re } : {}, 'rq-rs-t')) return;
    void this.act(rd.action, { reason: this.text().trim() }, rd.done, rd.key);
  }

  withdraw(): void {
    void this.act('withdraw', {}, this.a.withdrawn);
  }

  private invalid(e: Record<string, string>, focusId: string): boolean {
    this.errs.set(e);
    if (!Object.keys(e).length) return false;
    setTimeout(() => document.getElementById(focusId)?.focus());
    return true;
  }

  /**
   * POST /requests/{id}/{action} with the fields and the rowVersion read with the page. 200: a fresh copy, the dialog
   * closes, its key is forgotten and the toast names the result. 409/412: someone else acted; the page reloads and says
   * so (and links the order when the request was already converted). A field error stays in the dialog.
   */
  async act(action: string, fields: Record<string, unknown>, done: string, key?: string, rowVersion?: number): Promise<void> {
    const v = this.r();
    if (!v || this.busy()) return;
    this.busy.set(true);
    this.dlgError.set('');
    this.lost.set(null);
    const sent = { action, fields, done, key, rowVersion: rowVersion ?? v.rowVersion };
    try {
      await this.api.post(`/requests/${encodeURIComponent(v.id)}/${action}`, { ...fields, rowVersion: sent.rowVersion });
      if (key) this.dirty.clear(key);
      this.dlg.set(null);
      this.savedFb.saved(fmt(done, { ref: this.ref() }));
      await this.refresh();
      setTimeout(() => document.getElementById('page-h')?.focus());
    } catch (x) {
      // MOB-25-AC1: the decline's answer never arrived; nothing is shown as done and Retry sends the same call
      if (x instanceof ApiError && x.status === 0 && key === this.declineKey && this.dlg()) this.lost.set(sent);
      else this.refused(x);
    } finally {
      this.busy.set(false);
    }
  }

  /** MOB-25-AC1: the lost decline once more, the same body (and row version) as the first send. */
  retryLost(): void {
    const l = this.lost();
    if (l) void this.act(l.action, l.fields, l.done, l.key, l.rowVersion);
  }

  private refused(x: unknown): void {
    const code = codeOfProblem(x);
    const err = x instanceof ApiError ? x : null;
    if (err && err.kind === 'validation') {
      const fe = err.fieldErrors();
      const mapped: Record<string, string> = {};
      for (const [k, m] of Object.entries(fe)) {
        const n = k.toLowerCase();
        if (n.includes('reasonid')) mapped['reason'] = m;
        else if (n.includes('target')) mapped['target'] = m;
        else mapped['text'] = m;
      }
      if (Object.keys(mapped).length && this.dlg()) {
        this.errs.set(mapped);
        return;
      }
    }
    if (this.dlg() && err && (err.kind === 'validation' || err.kind === 'error' || err.kind === 'unavailable')) {
      this.dlgError.set(err.problem?.detail || this.a.notChangedBody);
      return;
    }
    this.dlg.set(null);
    let title: string = this.a.notChangedTitle;
    let body: string = err?.problem?.detail || this.a.notChangedBody;
    let orderId: string | null = null;
    let orderLink = '';
    if (code.includes('second_reviewer')) {
      title = this.a.secondReviewerTitle;
      body = this.a.secondReviewerBody;
    } else if (code.includes('spam_not_allowed')) {
      title = this.a.spamSafetyTitle;
      body = this.a.spamSafetyBody;
    } else if (code.includes('already_converted')) {
      const o = workOrderIdOfProblem(x);
      title = this.a.convertedTitle;
      body = fmt(this.a.convertedBody, { number: o?.number ?? '' });
      orderId = this.canSeeOrders ? (o?.id ?? null) : null;
      orderLink = fmt(this.a.openOrder, { number: o?.number ?? '' }).trim();
    } else if (err?.kind === 'conflict') {
      title = this.a.conflictTitle;
      body = this.a.conflictBody;
    } else if (err?.kind === 'not-found' || err?.kind === 'denied') {
      void this.load();
      return;
    }
    this.refusal.set({ title, body, orderId, orderLink });
    void this.refresh();
    setTimeout(() => document.getElementById('rq-refusal')?.focus());
  }

  tabKey(e: KeyboardEvent): void {
    if (!['ArrowLeft', 'ArrowRight', 'Home', 'End'].includes(e.key)) return;
    e.preventDefault();
    const next = e.key === 'Home' ? 'details' : e.key === 'End' ? 'history' : this.tab() === 'details' ? 'history' : 'details';
    this.tab.set(next);
    setTimeout(() => document.getElementById(next === 'details' ? 'rqd-tab-details' : 'rqd-tab-history')?.focus());
  }
}
