import { ChangeDetectionStrategy, ChangeDetectorRef, Component, DestroyRef, OnInit, computed, inject, signal } from '@angular/core';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { wo } from '../../core/strings/work-orders';
import { rq3 } from '../../core/strings/requests-r3a';
import { displayReference } from '../requests/models';
import { DirtyTracker } from '../../shell/dirty';
import { Saved } from '../../shell/feedback';
import { Toast } from '../../shell/toast';
import { StateBanner } from '../../shell/ui';
import { StatusTracker } from '../../shell/wizard/status-tracker';
import { StatusBadge } from '../../shell/table/status-badge';
import { WoDialog } from './dialog';
import { WoSafety } from './wo-safety';
import { WOM_EDIT_FORM, WOM_OCCURRED_FORM, WOM_PICK_FORM, WOM_SAFETY_FORM, WOM_TRANSITION_FORM } from './form-keys';
import { wo3 } from '../../core/strings/work-orders-r3b';
import { PICKABLE_STATUSES, QualificationWarning, UNASSIGNABLE_STATUSES, WorkOrderAssignee, warningText, warningsOf } from './models-r3b';
import {
  LookupCustomField, LookupValue, REASON_TEXT_MAX, REASON_TRANSITIONS, ReasonKind, TransitionButton, WorkOrderHistoryEntry, WorkOrderLookups, WorkOrderView, clockText, clockTone,
  levelText, orNull, problemCode, problemDetail, problemField, reasonErrors, siteInstant, siteTime, statusText, transitionButtons, transitionDoneText,
  workOrderTracker,
} from './models';
import { wo2 } from '../../core/strings/work-orders-r2b';
import { CustomDraft, WoCustomFields, customErrorsOf, customValuesOf, draftOf, validateCustom, valueText } from './wo-custom-fields';
import { WoSteps } from './wo-steps';
import { w5 } from '../../core/strings/work-orders-r5a';
import { WoAssetLines } from './wo-asset-lines';
import { WoDowntime } from './wo-downtime';
import { WoFiles } from './wo-files';
import { WoParts } from './wo-parts';
import { WoTime } from './wo-time';
import { CommentThread } from '../comments/thread';
import { w6 } from '../../core/strings/work-orders-r6a';
import { WoCloseoutRounds } from './wo-closeout-rounds';
import { WoCost } from './wo-cost';
import { WoSealed } from './wo-sealed';
import { WoSeams } from './wo-seams';
import { GENERATED_BADGE, IMPORTED_LABEL } from './models-r7a';
import { pm } from '../scheduling/strings';
import { pl6 } from '../scheduling/pln-strings';
import { w4 } from './strings-run4';
import { packetLink } from '../reports/packet-link';
import { AssetLineR5a } from './models-r5a';
import { USE_PLANNING_CODE, planningScheduleRoute, usePlanningText } from './schedule-route';
import { ClkWoPanel } from '../clocks/clk-wo-panel';
import { PlnReadiness } from '../scheduling/pln-readiness';
import { WoTimedEntries } from './wo-timed-entries'; // Run 9 R6 (PEN-47)

/** The tabs of the detail (R5a adds time, parts and files between Details and History). */
type DetailTab = 'details' | 'time' | 'parts' | 'files' | 'cost' | 'history';

type Dialog = { kind: 'transition'; button: TransitionButton } | { kind: 'safety' } | { kind: 'pick'; warnings: QualificationWarning[] };

interface EditDraft {
  title: string;
  description: string;
  priorityId: string;
  dueDate: string;
}

const SEALED = ['closed', 'cancelled', 'declined'];
const NOT_SCHEDULABLE = ['draft', 'pending_approval', 'in_progress', 'completed', 'closed', 'cancelled', 'declined'];

/**
 * scr-wom-detail (/work-orders/:id; WOM-02, WOM-04, WOM-05, WOM-08, WOM-42): heading number and title, the status as a
 * banner heading ("Status: On hold - Parts"), the status tracker, and the transition buttons drawn ONLY from the
 * server's allowedTransitions. Hold, cancel and decline ask for a reason from the list ("other" needs a text, at most 200
 * characters) and schedule asks for the scheduled start, in a dialog. A past time is optional; when the server answers
 * late_reason_required its message is shown and the late reason asked (the margin is never re-derived here). 409
 * wo_invalid_transition shows the steps still allowed; 412 shows the shared conflict banner with Reload. Details (with the
 * office-field edit, PATCH with rowVersion) and History are tabs. The safety flag shows as a banner; the override control
 * only for holders of work_orders.override.
 * R1b WOM-06: under the heading, the priority and the response clock ("Response: 1 h 12 min left", Paused, Stopped,
 * Breached; nothing when the order has no clock), in the first screen at 320 px. The edit and reason dialogs read their
 * values from GET /work-orders/lookups (no configuration.view needed).
 * R5a (contract F75): the execute screen's read views for planners as tabs (Time and downtime with estimate against actual,
 * Correct time for work_orders.correct and Ask for a fix on one's own entries; Parts and other costs; Photos and files), and
 * the asset lines with their outcome and Remove with a reason (WOM-08 AC3).
 * R6a (contract F96, F100-F103): Complete opens scr-wom-closeout (the complete transition answers use_closeout); Close work order is
 * POST /close (V5); the closeout rounds with Verify, Close and Return to service follow the details; a Cost tab for view_costs holders.
 * R6b (contract F105-F112): the after-the-seal panel (ww-wo-sealed) under the status; Reopen goes through the reopen mode, never the
 * transition list; on a Closed order the time rows show on Details with Ask for a fix (a correction request, F107).
 */
@Component({
  selector: 'ww-wo-detail',
  imports: [RouterLink, StateBanner, StatusTracker, StatusBadge, WoDialog, WoCustomFields, WoSteps, WoSafety, WoTime, WoDowntime, WoParts, WoFiles, WoAssetLines, CommentThread, WoCloseoutRounds, WoCost, WoSealed, WoSeams, ClkWoPanel, PlnReadiness, WoTimedEntries],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'ww-wo' },
  styles: [`
    :host{display:block;min-width:0}
    h1{overflow-wrap:anywhere}
    .ww-wo-clockline{display:flex;flex-wrap:wrap;align-items:center;gap:var(--ww-s2);margin:var(--ww-s2) 0 0}
    .ww-wo-clockline .ww-hint{flex-basis:100%;margin:0}
    /* Run 5 R2b (D1 walk defect): at 320 px a PM-generated order's origin chip (nowrap, PM number, name and cycle date) set the header's
       min-content width and the header and clock line scrolled sideways; the header column may shrink and its chips wrap */
    .ww-pagehead > div{min-width:0;max-width:100%}
    .ww-wo-clockline > *{min-width:0;max-width:100%}
    .ww-pagehead .ww-sub{overflow-wrap:anywhere}
    .ww-pagehead .ww-sub .ww-chip{white-space:normal;max-width:100%;overflow-wrap:anywhere;flex-wrap:wrap}
    ww-status-tracker{display:block;max-width:100%}
    .ww-wo-tabs{display:flex;flex-wrap:wrap;border-bottom:1px solid var(--ww-border);margin:var(--ww-s4) 0}
    .ww-wo-tabs button{all:unset;box-sizing:border-box;display:inline-flex;align-items:center;min-height:44px;padding:0 var(--ww-s4);color:var(--ww-ink);cursor:pointer;border-bottom:3px solid transparent}
    .ww-wo-tabs button[aria-selected="true"]{color:var(--ww-brand-dark);font-weight:600;border-bottom-color:var(--ww-brand-dark)}
    .ww-wo-tabs button:focus-visible{outline:2px solid var(--ww-focus);outline-offset:-2px}
    .ww-wo-past summary{min-height:44px;display:flex;align-items:center;cursor:pointer;color:var(--ww-brand-dark);font-weight:500}
    .ww-wo-steps{margin:var(--ww-s3) 0}
    .ww-wo-assignees{display:flex;flex-wrap:wrap;align-items:center;gap:var(--ww-s2);min-width:0}
    .ww-wo-assignee{overflow-wrap:anywhere}
    @media (max-width:480px){.ww-wo-steps .ww-btn{flex:1 1 100%;min-height:48px}}
  `],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/work-orders">{{ d.crumb }}</a></li><li aria-current="page">{{ w()?.number ?? '' }}</li></ol></nav>
    @if (loadError(); as e) {
      @if (e.kind === 'not-found') {
        <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ d.notFoundTitle }}</h1></div></div>
        <div class="ww-empty"><p>{{ d.notFoundBody }}</p></div>
      } @else {
        <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ d.errorTitle }}</h1></div></div>
        <ww-state [error]="e" [what]="d.what" (retry)="load()" />
      }
    } @else if (w(); as v) {
      <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ v.number }} {{ v.title }}</h1>
        <p class="ww-wo-clockline">
          <ww-status-badge [label]="priorityText(v)" tone="neutral" />
          @if (clockLabel(); as t) { <ww-status-badge [label]="t" [tone]="clockToneOf(v)" /> }
          @if (clockLabel() && clockNote(v); as n) { <span class="ww-hint">{{ n }}</span> }
          <!-- R7a F128 / WOM-45, F130 / WOM-44 AC2: a generated order's badge; an imported order is labelled as such (unsigned) -->
          @if (v.generated) { <ww-status-badge [label]="generatedBadge" tone="info" /> }
          @if (v.imported) { <ww-status-badge [label]="importedLabel" tone="neutral" /> }
        </p>
        <p class="ww-sub">{{ subtitle(v) }}</p>
        <!-- Run 4 R2b (PM spec 10.1): the PM origin chip, linking to the PM schedule; the cycle due date with the site zone -->
        @if (v.pmScheduleNumber && v.pmScheduleId) {
          <p class="ww-sub">{{ pmOrigin.label }} <span class="ww-chip ww-chip--info"><a [routerLink]="['/scheduling/pm', v.pmScheduleId]">{{ v.pmScheduleNumber }} {{ v.pmScheduleName ?? '' }}</a>
            @if (v.pmCycleDueDate) { {{ pmCycleText(v) }} }</span></p>
        }
        <!-- Run 4 R5b (PMS-24, K88): a route order with skipped stops says how many -->
        @if (skippedStops(v); as n) { <p class="ww-sub"><span class="ww-chip ww-chip--warning">{{ ' ' + skippedText(n) }}</span></p> }
        <!-- Run 4 R8 (WOM-61-AC1, spec 7.1, R-J5): the project chip; the link needs projects.view, anyone else sees the name only -->
        @if (v.projectId && (v.projectName || v.projectCode)) {
          <p class="ww-sub">{{ projectLabel }} <span class="ww-chip ww-chip--info">@if (canOpenProject) { <a [routerLink]="['/projects', v.projectId]">{{ v.projectCode }} {{ v.projectName }}</a> }
            @else { {{ v.projectName }} }</span></p>
        }
        @if (fromRequest(); as fr) {
          <p class="ww-sub">{{ r3w.fromRequest }} @if (fr.link) { <a class="ww-mono" [routerLink]="['/requests', fr.id]" [attr.aria-label]="fromRequestName(fr.ref)">{{ fr.ref }}</a> } @else { <span class="ww-mono">{{ fr.ref }}</span> }</p>
        }</div>
        <!-- Run 6 R4b (RPT-17 shortcut, K330): only on the server's decision -->
        @if (v.canRequestPacket === true) { <div class="ww-actions"><a class="ww-btn" [routerLink]="packet.route" [queryParams]="packet.query('work_order', v.id)">{{ packet.label }}</a></div> }</div>
      <ww-state [error]="actionError()" [what]="d.what" (retry)="load()" />
      @if (refusal(); as r) {
        <div class="ww-banner ww-banner--error" role="alert" id="refusal-h" tabindex="-1"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
          <div><h2>{{ r.title }}</h2><p>{{ r.body }}</p></div></div>
      }
      @if (v.safetyFlag) {
        <div class="ww-banner ww-banner--hold" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9650;</span>
          <div><h2>{{ d.safetyTitle }}</h2><p>{{ d.safetyBody }}</p>
            @if (v.safetyFlagOverridden && v.safetyFlagOverrideReason) { <p>{{ overriddenText(v) }}</p> }</div></div>
      }
      <div [class]="'ww-banner ' + statusBannerClass(v)" role="status">@if (v.status === 'on_hold') { <span class="ww-banner-ico" aria-hidden="true">&#9650;</span> } @else { <span class="ww-banner-ico" aria-hidden="true">&#9432;</span> }
        <div><h2 id="status-h" tabindex="-1">{{ statusHeading(v) }}</h2><p>{{ statusLine(v) }}</p></div></div>
      <ww-status-tracker [steps]="tracker()" [caption]="d.tracker" />
      <!-- R6b (F105-F112): Closed and locked with Add addendum and Reopen, retention, Addenda, correction requests, Follow-ups, comments after closing -->
      <ww-wo-sealed [view]="v" [tick]="sealedTick()" />

      <section class="ww-wo-steps" aria-labelledby="steps-h">
        <h2 id="steps-h" class="ww-sr">{{ d.nextSteps }}</h2>
        <!-- Run 4 R6a (spec 7.5, K107): the single schedule command; a link, so the planning chunk loads only when it is used -->
        @if (canScheduleTo(v)) { <div class="ww-actions"><a class="ww-btn" [routerLink]="['/scheduling/schedule', v.id]">{{ pl6wo.scheduleTo }}</a></div> }
        @if (buttons().length) {
          <div class="ww-actions">
            @for (b of buttons(); track b.code) {
              <button type="button" class="ww-btn" [class.ww-btn--primary]="$first && !b.danger" [class.ww-btn--danger]="b.danger" [disabled]="busy()" (click)="take(b)">{{ b.label }}</button>
            }
          </div>
          <details class="ww-wo-past" [open]="pastOpen()" (toggle)="pastOpen.set($any($event.target).open)">
            <summary>{{ d.pastTime }}</summary>
            <form class="ww-form" [attr.data-ww-form]="occurredKey" (submit)="$event.preventDefault()" novalidate>
              <p class="ww-hint">{{ d.pastIntro }}</p>
              <div class="ww-field" [class.is-invalid]="pastErrors()['occurred']"><label for="wo-occ">{{ d.occurredAt }} <span class="ww-req">{{ c.opt }}</span></label>
                <input class="ww-input" id="wo-occ" name="wo-occ" type="datetime-local" [value]="occurredAt()" (input)="occurredAt.set($any($event.target).value)"
                  (change)="occurredAt.set($any($event.target).value)" [attr.aria-invalid]="!!pastErrors()['occurred']" aria-describedby="wo-occ-h wo-occ-e" />
                <span class="ww-hint" id="wo-occ-h">{{ zoneHint(v) }}</span>
                @if (pastErrors()['occurred']) { <span class="ww-error" id="wo-occ-e">{{ pastErrors()['occurred'] }}</span> }</div>
              @if (lateNeeded() || lateReason()) {
                <div class="ww-field" [class.is-invalid]="pastErrors()['late']"><label for="wo-late">{{ d.lateReason }} <span class="ww-req">{{ lateNeeded() ? c.req : c.opt }}</span></label>
                  <textarea class="ww-textarea" id="wo-late" name="wo-late" rows="2" maxlength="1000" [value]="lateReason()" (input)="lateReason.set($any($event.target).value)"
                    [attr.aria-invalid]="!!pastErrors()['late']" aria-describedby="wo-late-e"></textarea>
                  @if (pastErrors()['late']) { <span class="ww-error" id="wo-late-e">{{ pastErrors()['late'] }}</span> }</div>
              }
            </form>
          </details>
        } @else {
          <p class="ww-muted">{{ d.noSteps }}</p>
        }
      </section>
      <!-- Run 4 R6b (PLN-06, K121): the readiness panel of an order that can still be scheduled (scheduling.view); Force ready needs scheduling.edit -->
      @if (showReadiness(v)) { <ww-pln-readiness [workOrderId]="v.id" [number]="v.number" /> }

      <div class="ww-wo-tabs" role="tablist" [attr.aria-label]="d.tabs">
        <button type="button" role="tab" id="tab-details" aria-controls="panel" [attr.aria-selected]="tab() === 'details'" [attr.tabindex]="tab() === 'details' ? 0 : -1"
          (click)="tab.set('details')" (keydown)="tabKey($event)">{{ d.tabDetails }}</button>
        <!-- R5a (contract F75): the execute screen's read views for planners -->
        @for (t of r5Tabs; track t.id) {
          <button type="button" role="tab" [id]="'tab-' + t.id" aria-controls="panel" [attr.aria-selected]="tab() === t.id" [attr.tabindex]="tab() === t.id ? 0 : -1"
            (click)="tab.set(t.id)" (keydown)="tabKey($event)">{{ t.label }}</button>
        }
        <button type="button" role="tab" id="tab-history" aria-controls="panel" [attr.aria-selected]="tab() === 'history'" [attr.tabindex]="tab() === 'history' ? 0 : -1"
          (click)="openHistory()" (keydown)="tabKey($event)">{{ d.tabHistory }}</button>
      </div>
      <div id="panel" role="tabpanel" [attr.aria-labelledby]="'tab-' + tab()">
        @if (tab() === 'details') {
          @if (editing()) {
            @let e = editErrors();
            <form class="ww-form ww-card" [attr.data-ww-form]="editKey" [attr.aria-label]="d.editTitle" (submit)="$event.preventDefault(); saveEdit(v)" novalidate>
              <h2>{{ d.editTitle }}</h2>
              <div class="ww-field" [class.is-invalid]="e['title']"><label for="we-t">{{ wo.add.titleLabel }} <span class="ww-req">{{ c.req }}</span></label>
                <input class="ww-input" id="we-t" name="we-t" type="text" maxlength="200" [value]="edit().title" (input)="setEdit('title', $any($event.target).value)"
                  [attr.aria-invalid]="!!e['title']" aria-describedby="we-t-e" />
                @if (e['title']) { <span class="ww-error" id="we-t-e">{{ e['title'] }}</span> }</div>
              <div class="ww-field" [class.is-invalid]="e['description']"><label for="we-d">{{ wo.add.description }} <span class="ww-req">{{ c.opt }}</span></label>
                <textarea class="ww-textarea" id="we-d" name="we-d" rows="4" maxlength="4000" [value]="edit().description" (input)="setEdit('description', $any($event.target).value)"
                  [attr.aria-invalid]="!!e['description']" aria-describedby="we-d-e"></textarea>
                @if (e['description']) { <span class="ww-error" id="we-d-e">{{ e['description'] }}</span> }</div>
              <div class="ww-field" [class.is-invalid]="e['priority']"><label for="we-p">{{ wo.add.priority }} <span class="ww-req">{{ c.req }}</span></label>
                <select class="ww-select" id="we-p" name="we-p" (change)="setEdit('priorityId', $any($event.target).value)" [attr.aria-invalid]="!!e['priority']" aria-describedby="we-p-e">
                  @if (!editPriorities().length) { <option [value]="v.priorityId" selected>{{ v.priorityLabel }}</option> }
                  @for (p of editPriorities(); track p.id) { <option [value]="p.id" [selected]="p.id === edit().priorityId">{{ p.label }}</option> }
                </select>
                @if (e['priority']) { <span class="ww-error" id="we-p-e">{{ e['priority'] }}</span> }</div>
              <div class="ww-field" [class.is-invalid]="e['due']"><label for="we-due">{{ wo.add.due }} <span class="ww-req">{{ c.opt }}</span></label>
                <input class="ww-input" id="we-due" name="we-due" type="date" [value]="edit().dueDate" (input)="setEdit('dueDate', $any($event.target).value)"
                  (change)="setEdit('dueDate', $any($event.target).value)" [attr.aria-invalid]="!!e['due']" aria-describedby="we-due-e" />
                @if (e['due']) { <span class="ww-error" id="we-due-e">{{ e['due'] }}</span> }</div>
              <ww-wo-custom-fields [fields]="editFields()" [values]="editCustom()" [errors]="editCustomErrors()" prefix="we-cf" (value)="setEditCustom($event.id, $event.value)" />
              <div class="ww-formfoot">
                <button class="ww-btn ww-btn--primary" type="submit" [disabled]="busy()">{{ d.saveChanges }}</button>
                <button class="ww-btn" type="button" (click)="cancelEdit()">{{ c.cancel }}</button>
              </div>
            </form>
          }
          <div class="ww-card">
            <h2>{{ d.details }}</h2>
            @if (canEdit(v) && !editing()) { <div class="ww-actions"><button type="button" class="ww-btn" (click)="startEdit(v)">{{ d.edit }}</button></div> }
            <dl class="ww-kv">
              <dt>{{ d.kvStatus }}</dt><dd>{{ statusName(v) }}</dd>
              <dt>{{ p3.assigned }}</dt><dd class="ww-wo-assignees">
                @for (a of assignees(); track a.assignmentId) {
                  <span class="ww-wo-assignee">{{ assigneeName(a) }}@if (a.warningCodes?.length) { <span class="ww-chip ww-chip--warning">{{ p3.warning }}</span> }</span>
                } @empty { <span>{{ p3.unassigned }}</span> }
                @if (canAssign(v)) {
                  @if (assignees().length) { <a class="ww-btn ww-btn-sm" [routerLink]="['/work-orders', v.id, 'assign']" [attr.aria-label]="p3.changeName">{{ p3.change }}</a> }
                  @else { <a class="ww-btn ww-btn-sm" [routerLink]="['/work-orders', v.id, 'assign']">{{ p3.assign }}</a> }
                }
                @if (canPick(v)) { <button type="button" class="ww-btn ww-btn-sm" [disabled]="busy()" (click)="pick(v)">{{ p3.pick }}</button> }</dd>
              @if (v.approval; as ap) { <dt>{{ p3.approval }}</dt><dd>{{ approvalText(ap, v) }}</dd> }
              <dt>{{ d.kvType }}</dt><dd>{{ v.typeLabel }}</dd>
              <dt>{{ d.kvLevel }}</dt><dd>{{ level(v.closeoutLevel) }}</dd>
              <dt>{{ d.kvPriority }}</dt><dd>{{ v.priorityLabel }}</dd>
              <dt>{{ d.kvSite }}</dt><dd>{{ v.siteName }}</dd>
              <dt>{{ d.kvLocation }}</dt><dd>{{ v.locationPath || v.locationName }}</dd>
              <dt>{{ d.kvDue }}</dt><dd>{{ v.dueDate ?? c.dash }}</dd>
              <dt>{{ d.kvScheduled }}</dt><dd>{{ time(v.scheduledStart, v) }}</dd>
              <dt>{{ d.kvPlanned }}</dt><dd>{{ v.plannedWork ? d.planned : d.unplanned }}</dd>
              <dt>{{ d.kvHours }}</dt><dd>{{ v.estimatedHours ?? c.dash }}</dd>
              @if (v.estimatedCost !== undefined) { <dt>{{ d.kvCost }}</dt><dd>{{ v.estimatedCost ?? c.dash }}</dd> }
              <dt>{{ d.kvContact }}</dt><dd>{{ v.contactUserName ?? c.dash }}</dd>
              <dt>{{ d.kvCreated }}</dt><dd>{{ createdText(v) }}</dd>
              <dt>{{ d.kvSafety }}</dt><dd>{{ v.safetyFlag ? d.safetyOn : d.safetyOff }}
                @if (canOverride(v)) { <button type="button" class="ww-btn ww-btn-sm" (click)="openSafety(v)">{{ d.safetyChange }}</button> }</dd>
            </dl>
          </div>
          @if (v.customFields?.length) {
            <div class="ww-card">
              <h2>{{ cf.title }}</h2>
              <dl class="ww-kv">
                @for (x of v.customFields; track x.definitionId) { <dt>{{ customLabel(x) }}</dt><dd>{{ customValue(x) }}</dd> }
              </dl>
            </div>
          }
          <!-- Run 4 R1c PMS-21 (scr-clk-wo-panel): the clock panel (in the lazy detail chunk; @defer would pull its runtime into the initial bundle) -->
          <ww-clk-wo-panel [workOrderId]="v.id" [zone]="v.siteTimeZone" />
          <!-- R7a F127/F128: planning seams (PM line, broke into the schedule with its override) and the order's QR code -->
          <ww-wo-seams [view]="v" (changed)="seamChanged($event)" />
          <!-- R6b F107: on a Closed order the time rows (with Ask for a fix, a correction request) are part of the record shown first -->
          @if (v.status === 'closed') { <ww-wo-time [view]="v" mode="detail" (asked)="sealedTick.set(sealedTick() + 1)" /> }
          <!-- R6a WOM-28/29/47: the closeout rounds, Verify, Close, Return to service -->
          @if (ROUND_STATUSES.includes(v.status)) { <ww-wo-closeout-rounds [view]="v" (changed)="load()" /> }
          <!-- R5a WOM-12 / WOM-08 AC3: the asset lines with their outcome, and Remove with a reason -->
          <ww-wo-asset-lines [view]="v" mode="detail" (changed)="load()" />
          <!-- Run 16 R5 (FX16-45): Record calibration of each instrument of the order's calibration job (open orders, inventory.create) -->
          @if (calibrationLinks(v); as cal) {
            @if (cal.length) {
              <div class="ww-actions" role="group" [attr.aria-label]="calText.group">
                @for (x of cal; track x.assetId) {
                  <a class="ww-btn" data-testid="wo-record-calibration" [attr.data-asset-id]="x.assetId" routerLink="/parts/calibration/new" [queryParams]="x.query"
                    [attr.aria-label]="x.tag ? calText.record + ' ' + x.tag : calText.record">{{ calText.record }}@if (x.tag) { {{ ' ' + x.tag }} }</a>
                }
              </div>
            }
          }
          <!-- R4a WOM-13: the order's checklist steps, read only (recording is scr-wom-execute, R4b) -->
          <!-- R4b WOM-26/27: the safety panel and permits for planners (edit before start; scr-wom-execute acknowledges) -->
          <ww-wo-safety [view]="v" [editable]="canEdit(v)" (changed)="reloadSafety()" />
          <ww-wo-steps [workOrderId]="v.id" [status]="v.status" [assets]="v.assets" [zone]="v.siteTimeZone" [rowVersion]="v.rowVersion" />
          <!-- Run 9 R6 (PEN-47): timed entries (Record while open; a dated addendum with a reason once closed) -->
          <ww-wo-timed-entries [workOrderId]="v.id" [status]="v.status" [zone]="v.siteTimeZone" />
          <!-- R5b WOM-57..60, WOM-64: the shared comment thread (scr-cmt-thread) -->
          <ww-cmt-thread subjectType="work_order" [subjectId]="v.id" [canPost]="canComment" [safetyFlagged]="v.safetyFlag" [hasRequester]="!!(v.requestId || v.requesterUserId)"
            [sealed]="v.status === 'closed'" />
        } @else if (tab() === 'time') {
          <ww-wo-time [view]="v" mode="detail" (asked)="sealedTick.set(sealedTick() + 1)" />
          <ww-wo-downtime [view]="v" mode="detail" />
        } @else if (tab() === 'parts') {
          <ww-wo-parts [view]="v" mode="detail" />
        } @else if (tab() === 'files') {
          <ww-wo-files [view]="v" mode="detail" />
        } @else if (tab() === 'cost') {
          <ww-wo-cost [workOrderId]="v.id" [zone]="v.siteTimeZone" [rowVersion]="v.rowVersion" />
        } @else {
          <div class="ww-card">
            @if (historyError()) {
              <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
                <div><h2>{{ d.historyError }}</h2><div class="ww-actions"><button type="button" class="ww-btn" (click)="loadHistory()">{{ c.tryAgain }}</button></div></div></div>
            } @else if (history(); as h) {
              @if (h.length) {
                <ol class="ww-timeline" [attr.aria-label]="d.historyCaption">
                  @for (x of h; track x.id) {
                    <li><time [attr.datetime]="x.occurredAt">{{ time(x.occurredAt, v) }}</time> <span class="ww-ev">{{ done(x.transition) }}</span>
                      @if (x.actorName) { {{ by(x.actorName) }} }
                      @if (x.reasonLabel || x.reasonText) { <br />{{ reasonLine(x) }} }
                      @if (x.lateEntry) { <br />{{ lateLine(x, v) }} }</li>
                  }
                </ol>
              } @else { <p class="ww-muted">{{ d.historyEmpty }}</p> }
              <p class="ww-hint">{{ zoneNote(v) }}</p>
            } @else {
              <div class="ww-loading" role="status">{{ c.loading }}</div>
            }
          </div>
        }
      </div>

      @if (dialog(); as dlg) {
        @if (dlg.kind === 'transition') {
          <ww-wo-dialog [heading]="dialogTitle(dlg.button, v)" [intro]="dialogIntro(dlg.button)" (dismissed)="closeDialog()">
            @let de = dlgErrors();
            <form class="ww-form" [attr.data-ww-form]="transitionKey" (submit)="$event.preventDefault(); confirm(dlg.button, v)" novalidate>
              @if (dlg.button.dialog === 'reason') {
                <div class="ww-field" [class.is-invalid]="de['reason']"><label for="wr-r">{{ d.reason }} <span class="ww-req">{{ c.req }}</span></label>
                  <select class="ww-select" id="wr-r" name="wr-r" (change)="reasonId.set($any($event.target).value)" [attr.aria-invalid]="!!de['reason']" aria-describedby="wr-r-h wr-r-e">
                    <option value="" [selected]="!reasonId()">{{ d.chooseReason }}</option>
                    @for (r of reasons(); track r.valueId) { <option [value]="r.valueId" [selected]="r.valueId === reasonId()">{{ r.label }}</option> }
                  </select>
                  @if (reasonsLoaded() && !reasons().length) { <span class="ww-hint" id="wr-r-h">{{ d.noReasons }}</span> }
                  @if (de['reason']) { <span class="ww-error" id="wr-r-e">{{ de['reason'] }}</span> }</div>
                <div class="ww-field" [class.is-invalid]="de['text']"><label for="wr-t">{{ d.otherText }} <span class="ww-req">{{ otherChosen() ? c.req : c.opt }}</span></label>
                  <textarea class="ww-textarea" id="wr-t" name="wr-t" rows="2" [attr.maxlength]="textMax" [value]="reasonText()" (input)="reasonText.set($any($event.target).value)"
                    [attr.aria-invalid]="!!de['text']" aria-describedby="wr-t-h wr-t-e"></textarea>
                  <span class="ww-hint" id="wr-t-h">{{ d.otherHint }}</span>
                  @if (de['text']) { <span class="ww-error" id="wr-t-e">{{ de['text'] }}</span> }</div>
              } @else {
                <div class="ww-field" [class.is-invalid]="de['start']"><label for="ws-s">{{ d.scheduledStart }} <span class="ww-req">{{ c.req }}</span></label>
                  <input class="ww-input" id="ws-s" name="ws-s" type="datetime-local" [value]="scheduledStart()" (input)="scheduledStart.set($any($event.target).value)"
                    (change)="scheduledStart.set($any($event.target).value)" [attr.aria-invalid]="!!de['start']" aria-describedby="ws-s-h ws-s-e" />
                  <span class="ww-hint" id="ws-s-h">{{ zoneHint(v) }}</span>
                  @if (de['start']) { <span class="ww-error" id="ws-s-e">{{ de['start'] }}</span> }</div>
              }
              @if (lateNeeded()) {
                <div class="ww-field" [class.is-invalid]="pastErrors()['late']"><label for="wd-late">{{ d.lateReason }} <span class="ww-req">{{ c.req }}</span></label>
                  <textarea class="ww-textarea" id="wd-late" name="wd-late" rows="2" maxlength="1000" [value]="lateReason()" (input)="lateReason.set($any($event.target).value)"
                    [attr.aria-invalid]="!!pastErrors()['late']" aria-describedby="wd-late-e"></textarea>
                  @if (pastErrors()['late']) { <span class="ww-error" id="wd-late-e">{{ pastErrors()['late'] }}</span> }</div>
              }
              @if (dlgFailure(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><p>{{ f }}</p></div></div> }
              <div class="ww-dialog-actions">
                <button type="button" class="ww-btn" (click)="closeDialog()">{{ c.back }}</button>
                <button type="submit" class="ww-btn" [class.ww-btn--danger]="dlg.button.danger" [class.ww-btn--primary]="!dlg.button.danger" [disabled]="busy()">{{ dlg.button.label }}</button>
              </div>
            </form>
          </ww-wo-dialog>
        } @else if (dlg.kind === 'pick') {
          <ww-wo-dialog [heading]="pickTitle(v)" [intro]="p3.pickIntro" (dismissed)="closeDialog()">
            @let pe = dlgErrors();
            <form class="ww-form" [attr.data-ww-form]="pickKey" (submit)="$event.preventDefault(); pick(v, true)" novalidate>
              <ul>@for (x of dlg.warnings; track $index) { <li>{{ warnLine(x) }}</li> }</ul>
              <div class="ww-field" [class.is-invalid]="pe['ack']"><div class="ww-check"><input type="checkbox" id="pk-a" name="pk-a" [checked]="pickAck()" (change)="pickAck.set($any($event.target).checked)"
                [attr.aria-invalid]="!!pe['ack']" aria-describedby="pk-a-e" /><label for="pk-a">{{ a3.ack }}</label></div>
                @if (pe['ack']) { <span class="ww-error" id="pk-a-e">{{ pe['ack'] }}</span> }</div>
              <div class="ww-field" [class.is-invalid]="pe['reason']"><label for="pk-r">{{ a3.reason }} <span class="ww-req">{{ c.req }}</span></label>
                <textarea class="ww-textarea" id="pk-r" name="pk-r" rows="3" maxlength="1000" [value]="pickReason()" (input)="pickReason.set($any($event.target).value)"
                  [attr.aria-invalid]="!!pe['reason']" aria-describedby="pk-r-e"></textarea>
                @if (pe['reason']) { <span class="ww-error" id="pk-r-e">{{ pe['reason'] }}</span> }</div>
              @if (dlgFailure(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><p>{{ f }}</p></div></div> }
              <div class="ww-dialog-actions">
                <button type="button" class="ww-btn" (click)="closeDialog()">{{ c.cancel }}</button>
                <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ p3.pickAnyway }}</button>
              </div>
            </form>
          </ww-wo-dialog>
        } @else {
          <ww-wo-dialog [heading]="d.safetyDialog" [intro]="d.safetyIntro" (dismissed)="closeDialog()">
            @let se = dlgErrors();
            <form class="ww-form" [attr.data-ww-form]="safetyKey" (submit)="$event.preventDefault(); saveSafety(v)" novalidate>
              <div class="ww-check"><input type="checkbox" id="sf-f" name="sf-f" [checked]="safetyFlag()" (change)="safetyFlag.set($any($event.target).checked)" />
                <label for="sf-f">{{ d.safetyFlagLabel }}</label></div>
              <div class="ww-field" [class.is-invalid]="se['reason']"><label for="sf-r">{{ d.safetyReason }} <span class="ww-req">{{ c.req }}</span></label>
                <textarea class="ww-textarea" id="sf-r" name="sf-r" rows="3" maxlength="1000" [value]="safetyReason()" (input)="safetyReason.set($any($event.target).value)"
                  [attr.aria-invalid]="!!se['reason']" aria-describedby="sf-r-e"></textarea>
                @if (se['reason']) { <span class="ww-error" id="sf-r-e">{{ se['reason'] }}</span> }</div>
              @if (dlgFailure(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><p>{{ f }}</p></div></div> }
              <div class="ww-dialog-actions">
                <button type="button" class="ww-btn" (click)="closeDialog()">{{ c.cancel }}</button>
                <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ d.saveFlag }}</button>
              </div>
            </form>
          </ww-wo-dialog>
        }
      }
    } @else {
      <div class="ww-progress" aria-hidden="true"><i></i></div><div class="ww-loading" role="status">{{ d.loading }}</div>
    }
  `,
})
export class WorkOrderDetailPage implements OnInit {
  readonly wo = wo;
  readonly d = wo.detail;
  readonly packet = packetLink;
  readonly c = wo.common;
  readonly textMax = REASON_TEXT_MAX;
  readonly transitionKey = WOM_TRANSITION_FORM;
  readonly occurredKey = WOM_OCCURRED_FORM;
  readonly editKey = WOM_EDIT_FORM;
  readonly safetyKey = WOM_SAFETY_FORM;
  readonly pickKey = WOM_PICK_FORM;
  /** R3b WOM-09 / WOM-34 (F51): the assignee panel, pick and the approval line. */
  readonly p3 = wo3.panel;
  readonly a3 = wo3.assign;
  readonly pickAck = signal(false);
  readonly pickReason = signal('');
  private readonly api = inject(Api);
  private readonly route = inject(ActivatedRoute);
  private readonly session = inject(Session);
  private readonly dirty = inject(DirtyTracker);
  private readonly saved = inject(Saved);
  private readonly toast = inject(Toast);
  private readonly cdr = inject(ChangeDetectorRef);

  private id = '';
  readonly w = signal<WorkOrderView | null>(null);
  readonly r3w = rq3.workOrder;
  readonly fromRequest = signal<{ id: string; ref: string; link: boolean } | null>(null);
  fromRequestName = (ref: string) => fmt(this.r3w.fromRequestLabel, { ref });
  readonly loadError = signal<ApiError | null>(null);
  readonly actionError = signal<ApiError | null>(null);
  readonly refusal = signal<{ title: string; body: string } | null>(null);
  readonly history = signal<WorkOrderHistoryEntry[] | null>(null);
  readonly historyError = signal(false);
  readonly tab = signal<DetailTab>('details');
  /** R5a: the read views of time and downtime, parts and other costs, photos and files (between Details and History). */
  readonly r5Tabs: { id: DetailTab; label: string }[] = [
    { id: 'time', label: w5.tabs.time }, { id: 'parts', label: w5.tabs.parts }, { id: 'files', label: w5.tabs.files },
    // R6a WOM-18 (F96): the cost panel, only with view_costs (the API answers 403 otherwise)
    ...(this.session.can('work_orders.view_costs') ? [{ id: 'cost' as DetailTab, label: w6.cost.title }] : []),
  ];
  /** R6a: statuses whose closeout rounds are shown (a returned round shows on an order back In progress). */
  readonly ROUND_STATUSES = ['in_progress', 'on_hold', 'completed', 'closed'];
  private readonly router = inject(Router);
  readonly busy = signal(false);

  // transition inputs
  readonly dialog = signal<Dialog | null>(null);
  readonly reasons = signal<LookupValue[]>([]);
  readonly reasonsLoaded = signal(false);
  readonly reasonId = signal('');
  readonly reasonText = signal('');
  readonly scheduledStart = signal('');
  readonly dlgErrors = signal<Record<string, string>>({});
  readonly dlgFailure = signal<string | null>(null);
  readonly occurredAt = signal('');
  readonly lateReason = signal('');
  readonly lateNeeded = signal(false);
  readonly pastOpen = signal(false);
  readonly pastErrors = signal<Record<string, string>>({});

  // edit and safety
  readonly editing = signal(false);
  readonly edit = signal<EditDraft>({ title: '', description: '', priorityId: '', dueDate: '' });
  readonly editErrors = signal<Record<string, string>>({});
  /** R2b WOM-40: the custom fields of the edit form (requiredAt for the order's type), the values and their errors. */
  readonly cf = wo2.fields;
  readonly editFields = signal<LookupCustomField[]>([]);
  readonly editCustom = signal<CustomDraft>({});
  readonly editCustomErrors = signal<Record<string, string>>({});
  customLabel = (x: { label: string; fieldActive: boolean }) => (x.fieldActive ? x.label : fmt(wo2.fields.fieldRetired, { label: x.label }));
  customValue = valueText;
  readonly editPriorities = signal<{ id: string; label: string }[]>([]);
  /** GET /work-orders/lookups, read once per page (reasons and priorities of the dialogs). */
  private lookups: Promise<WorkOrderLookups> | null = null;
  /** When the view was read and the current time (every 30 s), so a running wall-clock countdown does not go stale. */
  private readonly loadedAt = signal(Date.now());
  private readonly now = signal(Date.now());
  readonly clockLabel = computed(() => clockText(this.w()?.clock, (this.now() - this.loadedAt()) / 60000));
  readonly safetyFlag = signal(false);
  readonly safetyReason = signal('');

  /** R6b F108: reopen is never a plain transition here; the sealed panel offers it (window, regulated, reason) through the reopen mode. */
  readonly buttons = computed(() => transitionButtons(this.w()?.allowedTransitions).filter((b) => b.code !== 'reopen'));
  /** R6b: bumped when a correction request was sent from the time rows, so the sealed panel reads its list again. */
  readonly sealedTick = signal(0);
  readonly tracker = computed(() => {
    const v = this.w();
    if (!v) return [];
    const cancelled = v.status === 'cancelled' ? (this.history()?.find((h) => h.transition === 'cancel')?.fromStatus ?? null) : null;
    return workOrderTracker(v.status, v.priorStatus, cancelled);
  });
  /** The latest hold of the order, for "Status: On hold - <reason>". */
  readonly lastHold = computed(() => this.history()?.find((h) => h.transition === 'hold') ?? null);
  readonly otherChosen = computed(() => this.reasons().find((r) => r.valueId === this.reasonId())?.code === 'other');

  subtitle = (v: WorkOrderView) => fmt(this.d.subtitle, { type: v.typeLabel, priority: v.priorityLabel, location: v.locationPath || v.locationName });
  statusName = (v: WorkOrderView) => statusText(v.status, v.statusLabel);
  level = (code: string) => levelText(code);
  done = (code: string) => transitionDoneText(code);
  time = (iso: string | null, v: WorkOrderView) => siteTime(iso, v.siteTimeZone);
  zoneHint = (v: WorkOrderView) => fmt(this.d.occurredHint, { zone: v.siteTimeZone });
  zoneNote = (v: WorkOrderView) => fmt(this.c.zone, { zone: v.siteTimeZone });
  by = (name: string) => fmt(this.d.by, { who: name });
  createdText = (v: WorkOrderView) => fmt(this.d.created, { when: siteTime(v.createdAt, v.siteTimeZone), who: v.createdByName });
  overriddenText = (v: WorkOrderView) => fmt(this.d.safetyOverridden, { reason: v.safetyFlagOverrideReason ?? '' });
  reasonLine = (x: WorkOrderHistoryEntry) => fmt(this.d.reasonLine, { reason: [x.reasonLabel, x.reasonText].filter(Boolean).join(': ') });
  lateLine = (x: WorkOrderHistoryEntry, v: WorkOrderView) =>
    `${fmt(this.d.lateLine, { reason: x.lateReason ?? '' })} ${fmt(this.d.recordedLine, { occurred: siteTime(x.occurredAt, v.siteTimeZone), recorded: siteTime(x.recordedAt, v.siteTimeZone) })}`;
  priorityText = (v: WorkOrderView) => fmt(this.d.priorityChip, { priority: v.priorityLabel });
  clockToneOf = (v: WorkOrderView) => clockTone(v.clock?.state);
  clockNote = (v: WorkOrderView) => (v.clock?.calendarFallback ? this.d.clockFallback : v.clock?.basis === 'business' ? this.d.clockBusiness : '');
  /** R5b: the thread's composer (the API decides per record: site scope, after close). */
  readonly canComment = this.session.can('comments.create');
  readonly generatedBadge = GENERATED_BADGE;
  readonly pmOrigin = pm.origin;
  /** Run 4 R8 (WOM-61-AC1, spec 7.1, R-J5): the project chip; a link only with projects.view (a technician sees the name). */
  readonly projectLabel = 'Project';
  readonly canOpenProject = this.session.can('projects.view');
  readonly pl6wo = pl6.wo;
  /** Run 4 R6a: "Schedule to..." (scheduling.move) on an order that can still be scheduled (SC1 refuses the terminal states). */
  canScheduleTo = (v: WorkOrderView) => this.session.can('scheduling.move') && !NOT_SCHEDULABLE.includes(v.status);
  /** Run 4 R6b (PLN-06): readiness is shown for scheduling.view holders on an order that is not yet started or finished. */
  showReadiness = (v: WorkOrderView) => this.session.can('scheduling.view') && !NOT_SCHEDULABLE.includes(v.status);
  /** Run 4 R5b (K88): the server's count of skipped stops, else the stop lines skipped with a reason (outcome not_applicable). */
  skippedStops = (v: WorkOrderView): number => v.skippedStopCount
    ?? (v.pmScheduleKind === 'route' ? (v.assets as AssetLineR5a[]).filter((a) => !a.removed && !a.removedAt && a.outcome === 'not_applicable' && !!a.skipReason).length : 0);
  skippedText = (n: number) => (n === 1 ? w4.stops.countOne : fmt(w4.stops.count, { count: n }));
  pmCycleText = (v: WorkOrderView) => fmt(pm.origin.cycle, { date: v.pmCycleDueDate ?? '', zone: v.siteTimeZone });
  readonly importedLabel = IMPORTED_LABEL;
  canEdit = (v: WorkOrderView) => this.session.can('work_orders.edit') && !SEALED.includes(v.status);
  // Run 16 R5 (FX16-45): one Record calibration link per instrument of the calibration job, on an open order, for an inventory.create holder
  readonly calText = { record: 'Record calibration', group: 'Calibration of this order' };
  calibrationLinks(v: WorkOrderView): { assetId: string; tag: string | null; query: Record<string, string> }[] {
    const job = v.calibrationJob;
    if (!job || SEALED.includes(v.status) || !this.session.can('inventory.create')) return [];
    return (job.instruments ?? []).filter((i) => !!i?.assetId).map((i) => ({
      assetId: i.assetId, tag: i.tag ?? null,
      query: { assetId: i.assetId, sourceWorkOrderId: v.id, ...(job.procedureText ? { procedureText: job.procedureText } : {}) },
    }));
  }
  readonly assignees = computed<WorkOrderAssignee[]>(() => this.w()?.assignees ?? []);
  assigneeName = (a: WorkOrderAssignee) => (a.inactive ? fmt(this.p3.inactive, { name: a.name }) : a.kind === 'team' ? fmt(this.p3.team, { name: a.name }) : a.name);
  canAssign = (v: WorkOrderView) => this.session.can('work_orders.assign') && !UNASSIGNABLE_STATUSES.includes(v.status);
  /** Pick (AS2): a holder of work_orders.pick, an order in the unassigned pool's statuses with no active person on it. */
  canPick = (v: WorkOrderView) =>
    this.session.can('work_orders.pick') && PICKABLE_STATUSES.includes(v.status) && !this.assignees().some((a) => a.kind !== 'team' && !a.inactive);
  pickTitle = (v: WorkOrderView) => fmt(this.p3.pickTitle, { number: v.number });
  warnLine = (x: QualificationWarning) => warningText(x, this.session.me()?.user.name ?? '');
  approvalText(ap: { state: string; round?: number | null; dueBy?: string | null }, v: WorkOrderView): string {
    const state = this.p3.approvalState[ap.state] ?? ap.state;
    if (ap.dueBy && (ap.state === 'exempt_pending' || ap.state === 'exempt_lapsed')) return fmt(this.p3.approvalDue, { state, when: siteTime(ap.dueBy, v.siteTimeZone) });
    return (ap.round ?? 1) > 1 ? fmt(this.p3.approvalLine, { state, round: ap.round ?? 1 }) : state;
  }
  canOverride = (v: WorkOrderView) => this.session.can('work_orders.override') && !SEALED.includes(v.status);

  statusHeading(v: WorkOrderView): string {
    const status = this.statusName(v);
    const hold = this.lastHold();
    if (v.status === 'on_hold' && hold) {
      const reason = [hold.reasonLabel, hold.reasonText].filter(Boolean).join(': ');
      if (reason) return fmt(this.d.statusHeldTitle, { status, reason });
    }
    return fmt(this.d.statusTitle, { status });
  }

  statusLine(v: WorkOrderView): string {
    const hold = this.lastHold();
    if (v.status === 'on_hold' && hold) return fmt(this.d.heldBy, { who: hold.actorName ?? '', when: siteTime(hold.occurredAt, v.siteTimeZone) });
    return this.createdText(v);
  }

  statusBannerClass(v: WorkOrderView): string {
    if (v.status === 'on_hold') return 'ww-banner--hold';
    if (SEALED.includes(v.status)) return 'ww-banner--locked';
    return 'ww-banner--info';
  }

  dialogTitle(b: TransitionButton, v: WorkOrderView): string {
    const titles: Record<string, string> = { hold: this.d.holdTitle, cancel: this.d.cancelTitle, decline: this.d.declineTitle, schedule: this.d.scheduleTitle };
    const t = titles[b.code] ?? b.label;
    return fmt(t, { number: v.number });
  }

  dialogIntro(b: TransitionButton): string {
    const intros: Record<string, string> = { hold: this.d.holdIntro, cancel: this.d.cancelIntro, decline: this.d.declineIntro, schedule: this.d.scheduleIntro };
    return intros[b.code] ?? '';
  }

  constructor() {
    const timer = setInterval(() => this.now.set(Date.now()), 30_000);
    inject(DestroyRef).onDestroy(() => clearInterval(timer));
  }

  /** Every new copy of the order restarts the local countdown from the server's figure. */
  /** R7a F128: the broke-in override answered the order view. */
  seamChanged(v: WorkOrderView): void {
    this.show(v);
  }

  private show(v: WorkOrderView): void {
    const t = Date.now();
    this.loadedAt.set(t);
    this.now.set(t);
    this.w.set(v);
    this.loadRequestRef(v);
  }

  /**
   * R3a WOM-01 AC1: an order made from a request names it ("From request XXXX-XXXX"). The reference comes with the order
   * (requestReference) or, for a viewer who may see requests, from GET /requests/{id}; the link is offered only to a
   * viewer with requests.view (a request outside their scope answers 404 and no line is shown).
   */
  private loadRequestRef(v: WorkOrderView): void {
    const id = v.requestId;
    if (!id) {
      this.fromRequest.set(null);
      return;
    }
    const x = v as WorkOrderView & { requestReference?: string | null; requestReferenceCode?: string | null; request?: { referenceCode?: string | null } | null };
    const given = x.requestReference || x.requestReferenceCode || x.request?.referenceCode || '';
    const link = this.session.can('requests.view');
    if (given) {
      this.fromRequest.set({ id, ref: displayReference(given), link });
      return;
    }
    if (this.fromRequest()?.id === id || !link) return;
    this.api.get<{ referenceCode: string }>(`/requests/${encodeURIComponent(id)}`).then(
      (r) => this.fromRequest.set({ id, ref: displayReference(r.referenceCode), link: true }),
      () => this.fromRequest.set(null),
    );
  }

  private readLookups(): Promise<WorkOrderLookups> {
    this.lookups ??= this.api.get<WorkOrderLookups>('/work-orders/lookups').catch((x) => {
      this.lookups = null; // a failed read is tried again next time
      throw x;
    });
    return this.lookups;
  }

  ngOnInit(): void {
    this.route.paramMap.subscribe((p) => {
      this.id = p.get('id') ?? '';
      this.w.set(null);
      this.history.set(null);
      this.tab.set('details');
      void this.load(true);
    });
  }

  async load(focus = false): Promise<void> {
    this.loadError.set(null);
    this.actionError.set(null);
    this.refusal.set(null);
    try {
      this.show(await this.api.get<WorkOrderView>(`/work-orders/${this.id}`));
      void this.loadHistory();
      if (focus) setTimeout(() => document.getElementById('page-h')?.focus());
    } catch (x) {
      this.loadError.set(x as ApiError);
    }
  }

  async loadHistory(): Promise<void> {
    this.historyError.set(false);
    try {
      this.history.set(await this.api.get<WorkOrderHistoryEntry[]>(`/work-orders/${this.id}/history`));
    } catch {
      this.historyError.set(true);
    }
  }

  openHistory(): void {
    this.tab.set('history');
    if (!this.history()) void this.loadHistory();
  }

  /** Arrow keys move between the tabs (tabs pattern, wrapping); the selected tab is the only one in the Tab order. */
  tabKey(e: KeyboardEvent): void {
    if (e.key !== 'ArrowRight' && e.key !== 'ArrowLeft' && e.key !== 'Home' && e.key !== 'End') return;
    e.preventDefault();
    const order: DetailTab[] = ['details', ...this.r5Tabs.map((t) => t.id), 'history'];
    const i = order.indexOf(this.tab());
    const target = e.key === 'Home' ? order[0] : e.key === 'End' ? order[order.length - 1]
      : order[(i + (e.key === 'ArrowRight' ? 1 : order.length - 1)) % order.length];
    if (target === 'history') this.openHistory();
    else this.tab.set(target);
    setTimeout(() => document.getElementById(`tab-${target}`)?.focus());
  }

  // ---------------------------------------------------------------------------------------------- transitions

  take(b: TransitionButton): void {
    if (this.busy()) return;
    this.refusal.set(null);
    this.actionError.set(null);
    // R6a F103: completion goes only through the closeout screen
    if (b.dialog === 'closeout') {
      void this.router.navigate(['/work-orders', this.w()?.id, 'closeout']);
      return;
    }
    // Run 4 Gate 4 G4-C1 / CR-6: an order with a PM CYCLE (pmCycleId, the field the server refuses on) is scheduled through planning ("Schedule to..."); a PM follow-up without a cycle keeps the Run 3 dialog
    const planning = planningScheduleRoute(this.w(), b.code);
    if (planning) {
      void this.router.navigate(planning);
      return;
    }
    if (b.code === 'close') {
      void this.closeV5();
      return;
    }
    if (b.dialog === 'none') {
      void this.run(b, {});
      return;
    }
    this.dlgErrors.set({});
    this.dlgFailure.set(null);
    this.reasonId.set('');
    this.reasonText.set('');
    this.scheduledStart.set('');
    this.dialog.set({ kind: 'transition', button: b });
    // drawn in this same turn, so the dialog is on screen as soon as the click returns
    this.cdr.detectChanges();
    const kind = REASON_TRANSITIONS[b.code];
    if (kind) void this.loadReasons(kind);
  }

  private async loadReasons(kind: ReasonKind): Promise<void> {
    this.reasons.set([]);
    this.reasonsLoaded.set(false);
    try {
      const l = await this.readLookups();
      this.reasons.set(kind === 'hold' ? l.holdReasons : kind === 'cancel' ? l.cancelReasons : l.declineReasons);
    } catch {
      this.reasons.set([]);
    } finally {
      this.reasonsLoaded.set(true);
    }
  }

  confirm(b: TransitionButton, v: WorkOrderView): void {
    if (b.dialog === 'reason') {
      const code = this.reasons().find((r) => r.valueId === this.reasonId())?.code ?? (this.reasonId() ? 'chosen' : '');
      const errs = reasonErrors(code, this.reasonText());
      this.dlgErrors.set(errs);
      if (Object.keys(errs).length) return;
      if (this.lateNeeded() && !this.lateReason().trim()) {
        this.pastErrors.set({ late: this.d.lateNeeded });
        return;
      }
      void this.run(b, { reasonId: this.reasonId(), reasonText: orNull(this.reasonText()) });
      return;
    }
    const start = siteInstant(this.scheduledStart(), v.siteTimeZone);
    if (!start) {
      this.dlgErrors.set({ start: this.d.scheduledRequired });
      return;
    }
    this.dlgErrors.set({});
    if (this.lateNeeded() && !this.lateReason().trim()) {
      this.pastErrors.set({ late: this.d.lateNeeded });
      return;
    }
    void this.run(b, { scheduledStart: start });
  }

  /** R6a V5: POST /work-orders/{id}/close (a round that needs no verification); refusals show as the transition refusals do. */
  private async closeV5(): Promise<void> {
    const v = this.w();
    if (!v) return;
    this.busy.set(true);
    try {
      await this.api.post(`/work-orders/${v.id}/close`, { rowVersion: v.rowVersion });
      this.toast.show(fmt(w6.rounds.closedDone, { number: v.number }));
      await this.load();
      await this.loadHistory();
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.refusal.set({ title: this.c.deniedAction, body: problemDetail(x) || this.c.notSavedBody });
      setTimeout(() => document.getElementById('refusal-h')?.focus());
    } finally {
      this.busy.set(false);
    }
  }

  private async run(b: TransitionButton, extra: Record<string, unknown>): Promise<void> {
    const v = this.w();
    if (!v) return;
    this.busy.set(true);
    this.dlgFailure.set(null);
    this.pastErrors.set({});
    try {
      const next = await this.api.post<WorkOrderView>(`/work-orders/${v.id}/transitions`, {
        transition: b.code, rowVersion: v.rowVersion, occurredAt: siteInstant(this.occurredAt(), v.siteTimeZone), lateReason: orNull(this.lateReason()), ...extra,
      });
      this.closeDialog();
      this.occurredAt.set('');
      this.lateReason.set('');
      this.lateNeeded.set(false);
      this.pastOpen.set(false);
      this.dirty.clear(this.occurredKey);
      this.show(next);
      // a toast, not Saved.saved(): an unsaved edit form elsewhere on the page stays tracked
      this.toast.show(fmt(this.d.stepDone, { number: next.number, step: transitionDoneText(b.code) }));
      await this.loadHistory();
      setTimeout(() => document.getElementById('status-h')?.focus());
    } catch (x) {
      this.transitionFailed(x, b);
    } finally {
      this.busy.set(false);
    }
  }

  private transitionFailed(x: unknown, b: TransitionButton): void {
    if (!(x instanceof ApiError)) throw x;
    const code = problemCode(x);
    const detail = problemDetail(x);
    const inDialog = !!this.dialog();
    switch (code) {
      case 'late_reason_required':
        // the server decides the margin; its message is shown as given
        this.lateNeeded.set(true);
        this.pastOpen.set(true);
        this.pastErrors.set({ late: detail || this.d.lateNeeded });
        setTimeout(() => document.getElementById(inDialog ? 'wd-late' : 'wo-late')?.focus());
        return;
      case 'occurred_in_future':
        this.pastOpen.set(true);
        this.pastErrors.set({ occurred: detail });
        if (inDialog) this.dlgFailure.set(detail);
        setTimeout(() => document.getElementById('wo-occ')?.focus());
        return;
      case 'reason_required':
        this.dlgErrors.set({ reason: detail || this.d.reasonRequired });
        return;
      case 'reason_text_required':
        this.dlgErrors.set({ text: detail || this.d.otherRequired });
        return;
      case 'scheduled_start_required':
        this.dlgErrors.set({ start: detail || this.d.scheduledRequired });
        return;
      case 'custom_field_required_at_start': {
        // WOM-40: the type needs these fields before work starts; Edit details adds them
        const missing = problemField<unknown[]>(x, 'missing') ?? [];
        const v = this.w();
        const names = missing.map((m) => {
          const key = typeof m === 'string' ? m : ((m as { label?: string; definitionId?: string } | null)?.label ?? (m as { definitionId?: string } | null)?.definitionId ?? '');
          return v?.customFields?.find((c) => c.definitionId === key)?.label ?? this.editFields().find((f) => f.id === key)?.label ?? key;
        }).filter((n) => n);
        this.closeDialog();
        this.refusal.set({ title: wo2.start.title, body: fmt(wo2.start.body, { fields: names.join(', ') || detail }) });
        setTimeout(() => document.getElementById('refusal-h')?.focus());
        return;
      }
      case USE_PLANNING_CODE:
        // Run 4 Gate 4 G4-C1: the server's decision (a PM order, or a site with a frozen week) in its own words
        this.closeDialog();
        this.refusal.set({ title: this.d.refusedTitle, body: usePlanningText(detail) });
        setTimeout(() => document.getElementById('refusal-h')?.focus());
        return;
      case 'wo_invalid_transition': {
        const allowed = problemField<string[]>(x, 'allowed') ?? [];
        const names = transitionButtons(allowed).map((t) => t.label);
        this.closeDialog();
        this.refusal.set({ title: this.d.invalidTitle, body: names.length ? fmt(this.d.invalidBody, { allowed: names.join(', ') }) : this.d.invalidNone });
        void this.refresh();
        setTimeout(() => document.getElementById('refusal-h')?.focus());
        return;
      }
    }
    if (x.status === 422 && inDialog) {
      // platform validation (no code): field errors in the dialog
      const f = x.fieldErrors();
      const errs: Record<string, string> = {};
      if (f['reasonId']) errs['reason'] = f['reasonId'];
      if (f['reasonText']) errs['text'] = f['reasonText'];
      if (f['scheduledStart']) errs['start'] = f['scheduledStart'];
      if (Object.keys(errs).length) {
        this.dlgErrors.set(errs);
        return;
      }
      this.dlgFailure.set(detail || Object.values(f)[0] || this.c.notSavedBody);
      return;
    }
    this.closeDialog();
    if (x.status === 412 || x.kind === 'denied' || x.kind === 'unavailable' || x.kind === 'rate-limited') {
      this.actionError.set(x);
      return;
    }
    this.refusal.set({ title: this.d.refusedTitle, body: detail || b.label });
    setTimeout(() => document.getElementById('refusal-h')?.focus());
  }

  /** R4b: the safety panel or a permit changed (the view carries the panel, permits and gate). */
  reloadSafety(): void {
    void this.refresh();
  }

  /** Reloads the record after a refusal, keeping the refusal banner. */
  private async refresh(): Promise<void> {
    try {
      this.show(await this.api.get<WorkOrderView>(`/work-orders/${this.id}`));
      await this.loadHistory();
    } catch {
      // the banner already says what happened
    }
  }

  closeDialog(): void {
    const dlg = this.dialog();
    if (!dlg) return;
    this.dirty.clear(dlg.kind === 'transition' ? this.transitionKey : dlg.kind === 'pick' ? this.pickKey : this.safetyKey);
    this.dialog.set(null);
    this.dlgErrors.set({});
    this.dlgFailure.set(null);
  }

  // ---------------------------------------------------------------------------------------------- office fields (PATCH)

  startEdit(v: WorkOrderView): void {
    this.edit.set({ title: v.title, description: v.description ?? '', priorityId: v.priorityId, dueDate: v.dueDate ?? '' });
    this.editErrors.set({});
    this.editCustom.set(draftOf(v.customFields));
    this.editCustomErrors.set({});
    this.editing.set(true);
    void this.loadPriorities();
    void this.loadEditFields(v);
    setTimeout(() => document.getElementById('we-t')?.focus());
  }

  private async loadPriorities(): Promise<void> {
    try {
      // active priorities by rank; the order's own priority stays offered even when it has since been set inactive
      const l = await this.readLookups();
      const list = [...l.priorities].sort((a, b) => a.rank - b.rank).map((x) => ({ id: x.valueId, label: x.label }));
      const v = this.w();
      if (v && !list.some((x) => x.id === v.priorityId)) list.unshift({ id: v.priorityId, label: v.priorityLabel });
      this.editPriorities.set(list);
    } catch {
      this.editPriorities.set([]);
    }
  }

  /** The active custom fields with the order type's requirements; a stored value of a field no longer offered is kept as it is. */
  private async loadEditFields(v: WorkOrderView): Promise<void> {
    try {
      const l = await this.api.get<WorkOrderLookups>('/work-orders/lookups', { typeId: v.typeId });
      this.editFields.set([...(l.customFields ?? [])].sort((a, b) => (a.sortOrder ?? 0) - (b.sortOrder ?? 0) || a.label.localeCompare(b.label)));
    } catch {
      this.editFields.set([]);
    }
  }

  setEditCustom(id: string, value: string): void {
    this.editCustom.update((c) => ({ ...c, [id]: value }));
  }

  setEdit(key: keyof EditDraft, value: string): void {
    this.edit.update((e) => ({ ...e, [key]: value }));
  }

  cancelEdit(): void {
    this.dirty.clear(this.editKey);
    this.editing.set(false);
    this.editErrors.set({});
  }

  async saveEdit(v: WorkOrderView): Promise<void> {
    if (this.busy()) return;
    const e = this.edit();
    const errs: Record<string, string> = {};
    const title = e.title.trim();
    if (!title) errs['title'] = wo.add.titleRequired;
    else if (title.length < 3 || title.length > 200) errs['title'] = wo.add.titleLength;
    if (e.description.trim().length > 4000) errs['description'] = wo.add.descriptionLong;
    this.editErrors.set(errs);
    const fields = this.editFields();
    const customErrs = validateCustom(fields, this.editCustom(), 'create');
    this.editCustomErrors.set(customErrs);
    if (Object.keys(errs).length || Object.keys(customErrs).length) return;
    const body: Record<string, unknown> = { rowVersion: v.rowVersion };
    if (title !== v.title) body['title'] = title;
    if ((orNull(e.description) ?? null) !== (v.description ?? null)) body['description'] = orNull(e.description);
    if (e.priorityId && e.priorityId !== v.priorityId) body['priorityId'] = e.priorityId;
    if ((e.dueDate || null) !== (v.dueDate ?? null)) body['dueDate'] = e.dueDate || null;
    const before = draftOf(v.customFields);
    const changed = fields.filter((f) => (this.editCustom()[f.id] ?? '').trim() !== (before[f.id] ?? '').trim());
    if (changed.length) {
      const draft: CustomDraft = {};
      for (const f of changed) draft[f.id] = this.editCustom()[f.id] ?? '';
      body['customValues'] = customValuesOf(changed, draft, true);
    }
    if (Object.keys(body).length === 1) {
      this.cancelEdit();
      this.saved.saved(this.d.noChanges);
      return;
    }
    this.busy.set(true);
    this.actionError.set(null);
    this.refusal.set(null);
    try {
      const next = await this.api.patch<WorkOrderView>(`/work-orders/${v.id}`, body);
      this.show(next);
      this.saved.saved(fmt(this.d.editSaved, { number: next.number }));
      this.cancelEdit();
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      const f = x.fieldErrors();
      const map: Record<string, string> = { title: 'title', description: 'description', priorityId: 'priority', dueDate: 'due' };
      const fe: Record<string, string> = {};
      for (const [k, msg] of Object.entries(f)) if (map[k]) fe[map[k]] = msg;
      const ce = customErrorsOf(this.editFields(), f, problemField<unknown>(x, 'missing'));
      this.editCustomErrors.set(ce);
      if (Object.keys(fe).length) this.editErrors.set(fe);
      else if (Object.keys(ce).length) this.editErrors.set({});
      else if (x.status === 412 || x.kind === 'denied' || x.kind === 'unavailable') this.actionError.set(x);
      else this.refusal.set({ title: this.c.notSavedTitle, body: problemDetail(x) || this.c.notSavedBody });
    } finally {
      this.busy.set(false);
    }
  }

  // ---------------------------------------------------------------------------------------------- pick (R3b WOM-09 AS2)

  /**
   * POST pick {rowVersion, acknowledgeWarnings, reason}. Qualification warnings never block: the answer 409
   * qualification_warning opens the pick dialog (tick and reason); 409 wo_already_taken shows the server's sentence naming
   * who took it, and the order is read again.
   */
  async pick(v: WorkOrderView, acknowledged = false): Promise<void> {
    if (this.busy()) return;
    if (acknowledged) {
      const e: Record<string, string> = {};
      if (!this.pickAck()) e['ack'] = this.a3.ackRequired;
      if (!this.pickReason().trim()) e['reason'] = this.a3.reasonRequired;
      this.dlgErrors.set(e);
      if (Object.keys(e).length) return;
    }
    this.busy.set(true);
    this.refusal.set(null);
    this.actionError.set(null);
    this.dlgFailure.set(null);
    try {
      const next = await this.api.post<WorkOrderView>(`/work-orders/${v.id}/pick`, {
        rowVersion: v.rowVersion, acknowledgeWarnings: acknowledged, reason: acknowledged ? this.pickReason().trim() : null,
      });
      this.closeDialog();
      this.show(next);
      this.toast.show(fmt(this.p3.picked, { number: next.number }));
      void this.loadHistory();
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      const code = problemCode(x);
      if (code === 'qualification_warning' && !acknowledged) {
        this.pickAck.set(false);
        this.pickReason.set('');
        this.dlgErrors.set({});
        this.dialog.set({ kind: 'pick', warnings: warningsOf(x.body) });
        this.cdr.detectChanges();
        return;
      }
      if (x.status === 422 && acknowledged && x.fieldErrors()['reason']) {
        this.dlgErrors.set({ reason: x.fieldErrors()['reason'] });
        return;
      }
      this.closeDialog();
      if (x.status === 412 || x.kind === 'denied' || x.kind === 'unavailable' || x.kind === 'rate-limited') {
        this.actionError.set(x);
        return;
      }
      this.refusal.set({ title: code === 'wo_already_taken' ? this.p3.takenTitle : this.p3.pickRefused, body: problemDetail(x) || this.c.notSavedBody });
      void this.refresh();
      setTimeout(() => document.getElementById('refusal-h')?.focus());
    } finally {
      this.busy.set(false);
    }
  }

  // ---------------------------------------------------------------------------------------------- safety flag override

  openSafety(v: WorkOrderView): void {
    this.safetyFlag.set(!v.safetyFlag);
    this.safetyReason.set('');
    this.dlgErrors.set({});
    this.dlgFailure.set(null);
    this.dialog.set({ kind: 'safety' });
    this.cdr.detectChanges();
  }

  async saveSafety(v: WorkOrderView): Promise<void> {
    if (this.busy()) return;
    if (!this.safetyReason().trim()) {
      this.dlgErrors.set({ reason: this.d.safetyReasonRequired });
      return;
    }
    this.busy.set(true);
    this.dlgFailure.set(null);
    try {
      const next = await this.api.post<WorkOrderView>(`/work-orders/${v.id}/safety-flag`, { flag: this.safetyFlag(), reason: this.safetyReason().trim(), rowVersion: v.rowVersion });
      this.closeDialog();
      this.show(next);
      this.toast.show(fmt(this.d.safetySaved, { number: next.number }));
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      if (x.status === 412) {
        this.closeDialog();
        this.actionError.set(x);
      } else {
        // 403 safety_override_self and the other refusals: the server's sentence
        this.dlgFailure.set(problemDetail(x) || this.c.notSavedBody);
      }
    } finally {
      this.busy.set(false);
    }
  }
}
