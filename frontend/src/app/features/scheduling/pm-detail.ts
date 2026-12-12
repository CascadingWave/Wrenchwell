import { NgTemplateOutlet } from '@angular/common';
import { ChangeDetectionStrategy, ChangeDetectorRef, Component, OnInit, computed, inject, signal } from '@angular/core';
import { Title } from '@angular/platform-browser';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { Toast } from '../../shell/toast';
import { StatusBadge } from '../../shell/table/status-badge';
import { StateBanner } from '../../shell/ui';
import {
  GenerateNowResult, PmAction, PmCycleFact, PmInstanceView, PmMeterForecast, PmScheduleView, PmTriggerView, amountText, attributeName, findingText,
  lateText, numText, oneZone, outcomeText, refusalOf, skipText, stateText, stateTone, targetText, triggerAnchorText, triggerRuleText, instantInZone,
} from './pm-models';
import { PmSkipDialog, PmSkipGroupDialog, PmSkipMode, PmSkipResult } from './pm-skip';
import { PmDialogMode, PmDialogResult, PmSuspendDialog } from './pm-suspend';
import { pm } from './strings';
import { cal6 } from '../parts/cal-r6-strings';
import { packetLink } from '../reports/packet-link';

type Tab = 'overview' | 'instances' | 'cycles' | 'versions' | 'changes' | 'triggers' | 'meter';

/**
 * scr-pm-detail (/scheduling/pm/:id; PMS-03, 07, 09, 13, 14): the header (number, name, state chip, Regulated chip, hard maximum with
 * its citation, version), the status banner, a pending-change banner, and the sections Overview / Instances / Versions / Changes /
 * Triggers (tabs). The actions Edit, Activate (a Draft), Propose change (a regulated PM), Suspend or Resume, and Retire are each enabled
 * only when the server's allowedTransitions holds them; otherwise each is disabled with its reason (a regulated PM's author sees
 * Activate disabled: "A different person with approval rights activates a regulated PM."). A Retired PM is read only. Suspend, Resume and
 * Retire open the scr-pm-suspend dialog. Every date carries its site zone label.
 * Run 4 R3b (PMS-10 AC3, PMS-11, PMS-12 AC4/AC5): each instance row offers "Generate now" (scheduling.generate) and "Skip this cycle"
 * (scheduling.edit; a regulated PM's skip is a request, scheduling.suspend), each disabled with its reason otherwise (instance-level
 * actions read the session's permissions; the server's 403 is the backstop). The "Cycles" tab lists the cycle facts of this PM (due,
 * outcome, order link, finding, on time or days late, skip state); a skip waiting for approval offers "Approve skip" / "Reject skip",
 * disabled with the reason for the requester and for a person without scheduling.approve.
 * Run 4 R4b (PMS-04 AC2, PMS-20, PMS-08 AC3; K53, K58): a PM with an active meter trigger has the "Meter forecast" tab (the mockup's tab;
 * GET meter-forecast when it opens): one panel per meter trigger with the last reading, next due value (every n), last completion reading,
 * remaining, usage rate, the date labelled "Forecast due" with the site zone (or "Not enough data"), the count of flagged readings awaiting
 * review and a link to the meter history. A child PM names and links its parent PM. In the Cycles tab a child cycle consolidated into a
 * parent order that is still open offers "Skip task group" (scheduling.edit; dialog pm-skip-group, the next due does not move).
 */
@Component({
  selector: 'ww-pm-detail',
  imports: [NgTemplateOutlet, RouterLink, StatusBadge, StateBanner, PmSuspendDialog, PmSkipDialog, PmSkipGroupDialog],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`
    .pmd-actions{display:flex;flex-wrap:wrap;gap:var(--ww-s2);justify-content:flex-end}
    .pmd-why{margin:var(--ww-s1) 0 0;padding:0;list-style:none}
    .ww-tabs a{cursor:pointer}
    .pmd-row-actions{display:flex;flex-wrap:wrap;gap:var(--ww-s1)}
    .pmd-row-why{display:block;font-size:.8125rem;color:var(--ww-mid)}
    .pmd-meters{display:grid;gap:var(--ww-s3);grid-template-columns:repeat(auto-fill,minmax(min(100%,22rem),1fr))}
    .pmd-meter{margin:0;min-width:0;overflow-wrap:anywhere}
    .pmd-meter h3{margin:0 0 var(--ww-s2)}
  `],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li>{{ c.crumb }}</li><li><a routerLink="/scheduling/pm">{{ c.list }}</a></li>
      <li aria-current="page">{{ view()?.number ?? s.what }}</li></ol></nav>
    @if (loadError(); as e) {
      <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.what }}</h1></div></div>
      @if (e.kind === 'denied') {
        <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
          <div><h2>{{ s.deniedTitle }}</h2><p>{{ s.deniedBody }}</p></div></div>
      } @else if (e.kind === 'not-found') { <div class="ww-empty"><h2>{{ c.notFound }}</h2></div> }
      @else { <ww-state [error]="e" [what]="s.what" (retry)="load()" /> }
    } @else if (view(); as v) {
      <div class="ww-pagehead">
        <div><h1 id="page-h" tabindex="-1">{{ v.number }} {{ v.name }}</h1><p class="ww-sub">{{ s.intro }}</p></div>
        <div class="ww-mainaction">
          <div class="pmd-actions">
            @if (v.canRequestPacket === true) { <a class="ww-btn" [routerLink]="packet.route" [queryParams]="packet.query('pm_schedule', v.id)">{{ packet.label }}</a> }
            @for (a of actions(); track a.id) {
              @if (a.on && (a.id === 'edit' || a.id === 'propose')) {
                <a class="ww-btn" [routerLink]="v.kind === 'route' && a.id === 'edit' ? ['/scheduling/routes', v.id] : ['/scheduling/pm', v.id, 'edit']" [queryParams]="a.id === 'propose' ? { propose: 1 } : null">{{ a.label }}</a>
              } @else if (a.on) {
                <button class="ww-btn" [class.ww-btn--primary]="a.id === 'activate'" type="button" [disabled]="busy()" (click)="act(a.id)">{{ a.label }}</button>
              } @else {
                <button class="ww-btn" type="button" disabled [attr.aria-describedby]="'pmd-why-' + a.id">{{ a.label }}</button>
              }
            }
          </div>
          <ul class="pmd-why">@for (a of actions(); track a.id) { @if (!a.on) { <li class="ww-btn-why" [id]="'pmd-why-' + a.id">{{ a.why }}</li> } }</ul>
        </div>
      </div>
      @if (actionError(); as f) {
        <div class="ww-banner ww-banner--error" role="alert" id="pmd-fail" tabindex="-1"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
          <div><h2>{{ s.failed }}</h2><p>{{ f }}</p></div></div>
      }
      @if (genResult(); as r) {
        <div class="ww-banner ww-banner--info" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9432;</span>
          <div><p>{{ genText(r) }} <a class="ww-rec" [routerLink]="['/work-orders', r.workOrderId]">{{ r.workOrderNumber }}</a></p></div></div>
      }
      @switch (v.state) {
        @case ('draft') { <div class="ww-banner ww-banner--info" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9432;</span><div><h2>{{ s.draftTitle }}</h2><p>{{ s.draftBody }}</p></div></div> }
        @case ('suspended') {
          <div class="ww-banner ww-banner--hold" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9650;</span>
            <div><h2>{{ s.suspendedTitle }}</h2><p>{{ suspendedText(v) }}@if (v.suspendUntil) { {{ ' ' + untilText(v) }} }</p></div></div>
        }
        @case ('retired') { <div class="ww-banner ww-banner--locked" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9888;</span><div><h2>{{ s.retiredTitle }}</h2><p>{{ s.retiredBody }}</p></div></div> }
        @default { <div class="ww-banner ww-banner--info" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9432;</span><div><h2>{{ s.activeTitle }}</h2></div></div> }
      }
      @for (p of pending(); track p.id) {
        <div class="ww-banner ww-banner--hold" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9650;</span>
          <div><h2>{{ s.pendingTitle }}</h2><p>{{ pendingText(p.proposedByName, p.reason) }}</p>
            <div class="ww-actions"><a class="ww-btn" [routerLink]="['/scheduling/pm/changes', p.id]">{{ s.reviewChange }}</a></div></div></div>
      }
      <div class="ww-card">
        <div class="ww-chipbar"><span class="ww-chipbar-lbl">{{ v.number }}</span> <ww-status-badge [label]="stateText(v.state)" [tone]="tone(v.state)" />
          @if (v.regulated) { <span class="ww-chip ww-chip--warning">{{ regulatedChip }}</span> }</div>
        <dl class="ww-kv">
          <dt>{{ s.kind }}</dt><dd>{{ kindText(v.kind) }}</dd>
          @if (v.completesCalibrationKind) { <dt>{{ cal.view }}</dt><dd data-testid="pm-completes-cal">{{ cal.kinds[v.completesCalibrationKind] ?? v.completesCalibrationKind }}</dd> }
          <dt>{{ s.version }}</dt><dd> {{ versionText(v.version) }} </dd>
          @if (v.parentPmScheduleId) {
            <dt>{{ parentLabel }}</dt><dd><a class="ww-rec" [routerLink]="['/scheduling/pm', v.parentPmScheduleId]">{{ v.parentPmNumber ?? c.dash }}</a></dd>
          }
          @if (v.regulated || v.hardMaxValue !== null) {
            <dt>{{ s.hardMax }}</dt><dd>{{ amount(v.hardMaxValue, v.hardMaxUnit) }}</dd>
            <dt>{{ s.citation }}</dt><dd>{{ v.sourceCitation ?? c.dash }}</dd>
            <dt>{{ s.effective }}</dt><dd>{{ v.intervalEffectiveDate ? v.intervalEffectiveDate + siteZoneSuffix() : c.dash }}</dd>
          }
        </dl>
      </div>
    } @else if (!loadError()) {
      <div class="ww-card" role="status" aria-live="polite"><div class="ww-loading">{{ c.loading }}</div></div>
    }
    @if (!loadError()) {
        <div class="ww-tabs" role="tablist" [attr.aria-label]="s.sections">
          @for (t of tabs(); track t.id) {
            <a role="tab" [id]="'pmd-tab-' + t.id" [attr.href]="'#pmd-panel-' + t.id" [attr.aria-selected]="tab() === t.id" [attr.aria-current]="tab() === t.id ? 'page' : null"
              [attr.aria-controls]="'pmd-panel-' + t.id" (click)="$event.preventDefault(); openTab(t.id)">{{ t.label }}</a>
          }
        </div>
    }
    @if (view(); as v) {
      <div class="ww-card" role="tabpanel" [id]="'pmd-panel-' + tab()" [attr.aria-labelledby]="'pmd-tab-' + tab()">
        @switch (tab()) {
          @case ('overview') {
            <dl class="ww-kv">
              <dt>{{ s.trigger }}</dt><dd>@for (t of activeTriggers(); track t.id) { <span style="display:block">{{ trigRule(t) }}</span> } @empty { {{ c.dash }} }</dd>
              <dt>{{ s.targets }}</dt><dd>@for (t of v.targets; track t.id) { <span style="display:block">{{ target(t) }}</span> } @empty { {{ c.dash }} }</dd>
              <dt>{{ s.jobPlan }}</dt><dd>{{ v.checklistTemplateId ? pinnedText(v.checklistTemplateVersion) : c.dash }}</dd>
              <dt>{{ s.lead }}</dt><dd>{{ leadText(v.leadTimeDays) }}</dd>
              <dt>{{ s.season }}</dt><dd>{{ seasonText(v.seasonMonths) }}</dd>
              <dt>{{ s.early }}</dt><dd>{{ earlyText(v.earlyCompletionRule) }}</dd>
            </dl>
            <h2>{{ s.instancesTitle }}</h2>
            <ng-container [ngTemplateOutlet]="instanceTable" />
            <ng-container [ngTemplateOutlet]="versionTable" />
          }
          @case ('instances') { <h2>{{ s.instancesTitle }}</h2><ng-container [ngTemplateOutlet]="instanceTable" /> }
          @case ('cycles') {
            <h2>{{ cy.title }}</h2>
            @if (cyclesError(); as e) { <ww-state [error]="e" [what]="cy.what" (retry)="loadCycles()" /> }
            @else if (cycles(); as list) {
              @if (list.length) {
                @let czone = cycleZone();
                <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ cy.caption }}</caption>
                  <thead><tr><th scope="col">{{ czone ? fmtZone(cy.dueZone, czone) : cy.due }}</th><th scope="col">{{ cy.asset }}</th><th scope="col">{{ cy.outcome }}</th>
                    <th scope="col">{{ cy.order }}</th><th scope="col">{{ cy.finding }}</th><th scope="col">{{ cy.lateness }}</th><th scope="col">{{ cy.skip }}</th>
                    <th scope="col">{{ cy.actions }}</th></tr></thead>
                  <tbody>@for (f of list; track f.id) {
                    <tr><td>{{ czone ? f.dueLocalDate : f.dueLocalDate + ' ' + f.siteTzId }}</td><td>{{ f.assetLabel ?? c.dash }}</td><td>{{ outcome(f.outcome) }}@if (f.hardMaxBreachedAt) { <span class="pmd-row-why"> {{ hardMaxPassed(f) }}</span> }</td>
                      <td>@if (f.workOrderId) { <a class="ww-rec" [routerLink]="['/work-orders', f.workOrderId]">{{ f.workOrderNumber }}</a> } @else { {{ c.dash }} }</td>
                      <td>{{ finding(f.findingLevel) }}@if (f.findingNote) { <span class="pmd-row-why">{{ f.findingNote }}</span> }</td><td>{{ late(f) }}</td>
                      <td>{{ skipState(f.skipState) }}@if (f.skipState === 'requested' && f.skipRequestedByName) { <span class="pmd-row-why">{{ requestedBy(f) }}</span> }</td>
                      <td>@if (isGroupSkippable(v, f)) {
                        @let gwhy = groupWhy(v);
                        <div class="pmd-row-actions">
                          @if (!gwhy) { <button type="button" class="ww-btn ww-btn-sm" [disabled]="busy()" (click)="openGroupSkip(f)">{{ gp.action }}</button> }
                          @else {
                            <button type="button" class="ww-btn ww-btn-sm" disabled [attr.aria-describedby]="'pmd-grp-why-' + f.id">{{ gp.action }}</button>
                            <span class="pmd-row-why" [id]="'pmd-grp-why-' + f.id">{{ gwhy }}</span>
                          }
                        </div>
                      } @else if (f.skipState === 'requested' && f.outcome === 'open') {
                        @let why = decideWhy(f);
                        <div class="pmd-row-actions">
                          @if (!why) {
                            <button type="button" class="ww-btn ww-btn-sm" [disabled]="busy()" (click)="approveSkip(f)">{{ cy.approve }}</button>
                            <button type="button" class="ww-btn ww-btn-sm" [disabled]="busy()" (click)="rejectSkip(f)">{{ cy.reject }}</button>
                          } @else {
                            <button type="button" class="ww-btn ww-btn-sm" disabled [attr.aria-describedby]="'pmd-dec-why-' + f.id">{{ cy.approve }}</button>
                            <button type="button" class="ww-btn ww-btn-sm" disabled [attr.aria-describedby]="'pmd-dec-why-' + f.id">{{ cy.reject }}</button>
                            <span class="pmd-row-why" [id]="'pmd-dec-why-' + f.id">{{ why }}</span>
                          }
                        </div>
                      } @else { {{ c.dash }} }</td></tr>
                  }</tbody></table>
                  <div class="ww-listfoot"><span>{{ cycleCount(list.length) }}</span>@if (czone) { <span>{{ fmtZone(cy.zoneFoot, czone) }}</span> }</div></div>
              } @else { <p class="ww-muted">{{ cy.empty }}</p> }
            } @else { <p class="ww-loading" role="status">{{ cy.loading }}</p> }
          }
          @case ('versions') { <ng-container [ngTemplateOutlet]="versionTable" /> }
          @case ('changes') {
            <h2>{{ s.changes }}</h2>
            @if (v.proposals.length) {
              <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ s.changes }}</caption>
                <thead><tr><th scope="col">{{ s.proposalCol }}</th><th scope="col">{{ s.state }}</th><th scope="col">{{ s.proposedBy }}</th><th scope="col">{{ s.reasonCol }}</th>
                  <th scope="col">{{ s.changedCol }}</th></tr></thead>
                <tbody>@for (p of v.proposals; track p.id) {
                  <tr><td><a class="ww-rec" [routerLink]="['/scheduling/pm/changes', p.id]">{{ s.reviewChange }}</a></td>
                    <td><ww-status-badge [label]="stateText(p.state)" [tone]="tone(p.state)" /></td><td>{{ p.proposedByName ?? c.dash }}</td><td>{{ p.reason }}</td>
                    <td>{{ changedText(p.changedAttributes) }}</td></tr>
                }</tbody></table></div>
            } @else { <p class="ww-muted">{{ s.noProposals }}</p> }
          }
          @case ('triggers') {
            <h2>{{ s.triggers }}</h2>
            <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ s.triggers }}</caption>
              <thead><tr><th scope="col">{{ s.kindCol }}</th><th scope="col">{{ s.ruleCol }}</th><th scope="col">{{ s.anchorCol }}</th></tr></thead>
              <tbody>@for (t of activeTriggers(); track t.id) {
                <tr><td>{{ kindWord(t.kind) }}</td><td>{{ trigRule(t) }}</td><td>{{ trigAnchor(t) }}</td></tr>
              }</tbody></table></div>
          }
          @case ('meter') {
            <h2>{{ fc.title }}</h2>
            <p class="ww-hint">{{ fc.intro }}</p>
            @if (forecastError(); as e) { <ww-state [error]="e" [what]="fc.what" (retry)="loadForecast()" /> }
            @else if (forecast(); as list) {
              @if (list.length) {
                <div class="pmd-meters">@for (m of list; track m.triggerId + m.instanceId) {
                  <article class="ww-card pmd-meter">
                    <h3>{{ m.meterName }}</h3>
                    <dl class="ww-kv">
                      @if (m.assetLabel) { <dt> {{ fc.asset }}</dt><dd> {{ m.assetLabel }}</dd> }
                      <dt> {{ fc.current }}</dt><dd> {{ amountOf(m.currentValue, m.unit) }}</dd>
                      <dt> {{ fc.nextDue }}</dt><dd> {{ amountOf(m.nextDueValue, m.unit) }} {{ everyText(m) }}</dd>
                      <dt> {{ fc.lastCompletion }}</dt><dd> {{ amountOf(m.lastCompletionValue, m.unit) }}</dd>
                      <dt> {{ fc.remaining }}</dt><dd> {{ remainingText(m) }}</dd>
                      <dt> {{ fc.rate }}</dt><dd> {{ rateText(m) }}</dd>
                      @if (m.enoughData && m.forecastDate) {
                        <dt> {{ fc.forecastDue }}</dt><dd> {{ m.forecastDate }} ({{ m.siteTzId }}) <span class="ww-chip ww-chip--info"> {{ fc.forecastChip }}</span></dd>
                      } @else {
                        <dt> {{ fc.forecastDue }}</dt><dd> <strong>{{ fc.notEnough }}</strong> <span class="pmd-row-why"> {{ notEnoughText(m) }}</span></dd>
                      }
                      <dt> {{ fc.flagged }}</dt><dd> {{ m.flaggedReadings }}@if (m.flaggedReadings) { <span class="pmd-row-why"> {{ fc.flaggedHint }}</span> }</dd>
                    </dl>
                    @if (meterAsset(m); as assetId) {
                      <p><a class="ww-rec" [routerLink]="['/assets', assetId, 'meters', m.meterId]" [attr.aria-label]="historyName(m)">{{ fc.history }}</a></p>
                    }
                  </article>
                }</div>
              } @else { <p class="ww-muted">{{ fc.empty }}</p> }
            } @else { <p class="ww-loading" role="status">{{ fc.loading }}</p> }
          }
        }
      </div>
      <ng-template #versionTable>
            <h2>{{ s.versions }}</h2>
            <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ s.versions }}</caption>
              <thead><tr><th scope="col">{{ s.versionCol }}</th><th scope="col">{{ effectiveHead() }}</th><th scope="col">{{ s.reasonCol }}</th>
                <th scope="col">{{ s.proposedBy }}</th><th scope="col">{{ s.approvedBy }}</th></tr></thead>
              <tbody>@for (x of versionsDesc(); track x.id) {
                <tr><td> {{ versionText(x.version) }}</td><td> {{ x.effectiveDate }}</td><td> {{ x.reason ?? c.dash }}</td><td> {{ x.proposedByName ?? c.dash }}</td>
                  <td> {{ x.approvedByName ?? c.dash }}</td></tr>
              }</tbody></table></div>
                </ng-template>
      <ng-template #instanceTable>
        @if (v.instances.length) {
          @let zone = instanceZone();
          <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ s.instancesTitle }}</caption>
            <thead><tr><th scope="col">{{ s.asset }}</th><th scope="col">{{ s.lastDone }}</th><th scope="col">{{ zone ? fmtZone(s.nextDueZone, zone) : s.nextDue }}</th>
              <th scope="col">{{ zone ? fmtZone(s.latestZone, zone) : s.latest }}</th><th scope="col">{{ s.state }}</th><th scope="col">{{ s.openOrders }}</th>
              <th scope="col">{{ g.actions }}</th></tr></thead>
            <tbody>@for (i of v.instances; track i.id) {
              @let gw = genWhy(v);
              @let sw = skipWhy(v, i);
              <tr><td>{{ i.assetLabel ?? c.dash }}</td><td> {{ dated(i.lastCompletionLocalDate, i, zone) }}</td><td> {{ dated(i.nextDueLocalDate, i, zone) }}</td>
                <td> {{ dated(i.hardMaxDueLocalDate, i, zone) }}</td><td><ww-status-badge [label]="stateText(i.state)" [tone]="tone(i.state)" />
                  @if (i.openSkipState === 'requested') { <span class="pmd-row-why">{{ g.skipPending }}</span> }</td><td>{{ i.openOrderCount }}</td>
                <td><div class="pmd-row-actions">
                  @if (!gw) { <button type="button" class="ww-btn ww-btn-sm" [disabled]="busy()" (click)="generate(i)">{{ g.generate }}</button> }
                  @else { <button type="button" class="ww-btn ww-btn-sm" disabled [attr.aria-describedby]="'pmd-gen-why-' + i.id">{{ g.generate }}</button> }
                  @if (!sw) { <button type="button" class="ww-btn ww-btn-sm" [disabled]="busy()" (click)="openSkip(i)">{{ g.skip }}</button> }
                  @else { <button type="button" class="ww-btn ww-btn-sm" disabled [attr.aria-describedby]="'pmd-skip-why-' + i.id">{{ g.skip }}</button> }
                </div>
                @if (gw) { <span class="pmd-row-why" [id]="'pmd-gen-why-' + i.id">{{ gw }}</span> }
                @if (sw) { <span class="pmd-row-why" [id]="'pmd-skip-why-' + i.id">{{ sw }}</span> }</td></tr>
            }</tbody></table>
            <div class="ww-listfoot"><span>{{ instanceCount(v.instances.length) }}</span>@if (zone) { <span>{{ fmtZone(s.zoneFoot, zone) }}</span> }</div></div>
        } @else { <p class="ww-muted">{{ s.noInstances }}</p> }
      </ng-template>
      @if (dialog(); as mode) {
        <ww-pm-suspend-dialog [pmView]="v" [mode]="mode" (done)="dialogDone($event)" (closed)="dialog.set(null)" />
      }
      @if (groupDialog(); as gf) {
        <ww-pm-skip-group-dialog [pmView]="v" [cycle]="gf" (done)="skipDone($event)" (closed)="groupDialog.set(null)" />
      }
      @if (skipDialog(); as sd) {
        <ww-pm-skip-dialog [pmView]="v" [instance]="sd.instance" [mode]="sd.mode" (done)="skipDone($event)" (closed)="skipDialog.set(null)" />
      }
    }
  `,
})
export class PmDetail implements OnInit {
  readonly s = pm.detail;
  readonly cal = cal6.pm; // Run 15 R6 (FDA-25)
  readonly packet = packetLink;
  readonly c = pm.common;
  readonly regulatedChip = pm.form.regulatedChip;
  readonly fc = pm.fc;
  readonly gp = pm.group;
  readonly parentLabel = pm.parentLabel;
  /** The sections; "Meter forecast" only for a PM with an active meter trigger (scr-pm-detail mockup tab). */
  readonly tabs = computed<{ id: Tab; label: string }[]>(() => [
    { id: 'overview', label: pm.detail.overview }, { id: 'instances', label: pm.detail.instances }, { id: 'cycles', label: pm.cycles.tab },
    { id: 'versions', label: pm.detail.versions },
    { id: 'changes', label: pm.detail.changes }, { id: 'triggers', label: pm.detail.triggers },
    ...(this.activeTriggers().some((t) => t.kind === 'meter') ? [{ id: 'meter' as Tab, label: pm.fc.tab }] : []),
  ]);
  private readonly api = inject(Api);
  private readonly route = inject(ActivatedRoute);
  private readonly toast = inject(Toast);
  private readonly title = inject(Title);
  private readonly cdr = inject(ChangeDetectorRef);
  private readonly session = inject(Session);
  readonly g = pm.gen;
  readonly cy = pm.cycles;

  readonly view = signal<PmScheduleView | null>(null);
  readonly loadError = signal<ApiError | null>(null);
  readonly actionError = signal<string | null>(null);
  readonly busy = signal(false);
  readonly tab = signal<Tab>('overview');
  readonly dialog = signal<PmDialogMode | null>(null);
  readonly skipDialog = signal<{ instance: PmInstanceView; mode: PmSkipMode } | null>(null);
  readonly genResult = signal<GenerateNowResult | null>(null);
  /** The cycles of this PM (loaded when the Cycles tab first opens, reloaded after an instance action). */
  readonly cycles = signal<PmCycleFact[] | null>(null);
  readonly cyclesError = signal<ApiError | null>(null);
  readonly cycleZone = computed(() => oneZone((this.cycles() ?? []).map((f) => f.siteTzId)));
  /** The meter forecast of this PM (loaded when the Meter forecast tab opens). */
  readonly forecast = signal<PmMeterForecast[] | null>(null);
  readonly forecastError = signal<ApiError | null>(null);
  readonly groupDialog = signal<PmCycleFact | null>(null);

  readonly activeTriggers = computed(() => (this.view()?.triggers ?? []).filter((t) => t.active));
  readonly pending = computed(() => (this.view()?.proposals ?? []).filter((p) => p.state === 'proposed'));
  readonly versionsDesc = computed(() => [...(this.view()?.versions ?? [])].sort((a, b) => b.version - a.version));
  readonly instanceZone = computed(() => oneZone((this.view()?.instances ?? []).map((i) => i.siteTzId)));
  readonly siteZoneSuffix = computed(() => (this.instanceZone() ? ` ${this.instanceZone()}` : ''));
  readonly effectiveHead = computed(() => (this.instanceZone() ? `${this.s.effectiveCol} (${this.instanceZone()})` : this.s.effectiveCol));

  /** The actions the page shows; each is enabled only when the server's allowedTransitions holds it (never re-derived here). */
  readonly actions = computed(() => {
    const v = this.view();
    if (!v) return [];
    const ids: PmAction[] = ['edit'];
    if (v.state === 'draft') ids.push('activate');
    if (v.regulated && v.state !== 'draft') ids.push('propose');
    ids.push(v.state === 'suspended' ? 'resume' : 'suspend', 'retire');
    return ids.map((id) => ({ id, label: this.s[id], on: v.allowedTransitions.includes(id), why: this.whyNot(v, id) }));
  });

  stateText = stateText;
  outcome = outcomeText;
  finding = findingText;
  late = lateText;
  skipState = skipText;
  cycleCount = (n: number) => (n === 1 ? this.cy.countOne : fmt(this.cy.count, { count: n }));
  requestedBy = (f: PmCycleFact) => fmt(this.cy.requestedBy, { name: f.skipRequestedByName ?? '' });
  genText = (r: GenerateNowResult) => fmt(r.existing ? this.g.existing : this.g.made, { number: r.workOrderNumber ?? '', date: r.dueLocalDate });
  tone = stateTone;
  amount = amountText;
  target = targetText;
  fmtZone = (t: string, zone: string) => fmt(t, { zone });
  kindText = (k: string) => pm.kinds[k] ?? k;
  versionText = (n: number) => fmt(this.s.versionText, { version: n });
  pinnedText = (n: number | null) => fmt(this.s.pinned, { version: n ?? '' });
  leadText = (days: number) => fmt(this.s.leadText, { days });
  earlyText = (x: string) => pm.early[x] ?? x;
  seasonText = (m: number[] | null) => (m?.length ? m.map((x) => pm.months[x - 1]).join(', ') : pm.form.allYear);
  changedText = (a: string[]) => (a.length ? [...new Set(a.map(attributeName))].join(', ') : this.c.dash);
  instanceCount = (n: number) => (n === 1 ? this.s.instancesOne : fmt(this.s.instancesCount, { count: n }));
  pendingText = (name: string | null, reason: string) => fmt(this.s.pendingBody, { name: name ?? this.c.dash, reason });
  suspendedText = (v: PmScheduleView) => fmt(this.s.suspendedBody, { reason: v.suspendReasonText ?? v.suspendCause ?? this.c.dash });
  untilText = (v: PmScheduleView) => fmt(this.s.suspendedUntil, { date: `${v.suspendUntil}${this.siteZoneSuffix()}` });
  /** A site-local date with its zone label (in the cell when the rows carry several zones). */
  dated = (d: string | null, i: PmInstanceView, zone: string | null) => (d ? (zone ? d : `${d} ${i.siteTzId}`) : this.c.dash);
  kindWord = (k: string) => pm.triggerKinds[k] ?? k;
  hardMaxPassed = (f: PmCycleFact) => fmt(this.gp.hardMaxPassed, { at: instantInZone(f.hardMaxBreachedAt!, f.siteTzId) });
  /** A meter trigger names its meter once the forecast is known. */
  trigRule = (t: PmTriggerView) => triggerRuleText(t, (id) => {
    const m = (this.forecast() ?? []).find((x) => x.meterId === id);
    return m ? { name: m.meterName, unit: m.unit } : undefined;
  });
  trigAnchor = (t: PmTriggerView) => triggerAnchorText(t);
  amountOf = (n: number | null, unit: string) => (n === null || n === undefined ? this.c.dash : `${numText(n)} ${unit}`);
  everyText = (m: PmMeterForecast) => fmt(this.fc.every, { n: numText(m.interval), unit: m.unit });
  /** The rest of the interval from the server's two values (no date is computed here). */
  remainingText = (m: PmMeterForecast) => (m.currentValue === null || m.currentValue === undefined ? this.c.dash
    : `${numText(Math.max(0, Math.round((m.nextDueValue - m.currentValue) * 1000) / 1000))} ${m.unit}`);
  rateText = (m: PmMeterForecast) => (m.ratePerDay === null || m.ratePerDay === undefined ? this.c.dash : fmt(this.fc.rateText, { n: numText(m.ratePerDay), unit: m.unit }));
  notEnoughText = (m: PmMeterForecast) => fmt(this.fc.notEnoughBody, { value: numText(m.nextDueValue), unit: m.unit });
  historyName = (m: PmMeterForecast) => fmt(this.fc.historyName, { meter: m.meterName });
  /** The asset of a meter panel: the server's assetId, else the asset of the PM instance it belongs to. */
  meterAsset = (m: PmMeterForecast) => m.assetId ?? this.view()?.instances.find((i) => i.id === m.instanceId)?.assetId ?? null;

  ngOnInit(): void {
    this.title.setTitle(this.s.pageTitle);
    void this.load();
  }

  async load(): Promise<void> {
    this.loadError.set(null);
    try {
      const v = await this.api.get<PmScheduleView>(`/scheduling/pm/${this.route.snapshot.paramMap.get('id')}`);
      this.view.set(v);
      this.title.setTitle(`${v.number} ${v.name} - Wrenchwell`);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.loadError.set(x);
    }
  }

  private whyNot(v: PmScheduleView, id: PmAction): string {
    if (v.state === 'retired') return this.s.readOnly;
    if (id === 'activate' && v.regulated) return this.s.activateRegulated;
    return fmt(this.s.notAvailable, { action: this.s[id], state: stateText(v.state).toLowerCase(), permission: pm.perms[id] });
  }

  act(id: PmAction): void {
    const v = this.view();
    if (!v || !v.allowedTransitions.includes(id) || this.busy()) return;
    this.actionError.set(null);
    if (id === 'activate') void this.activate(v);
    else if (id === 'suspend' || id === 'resume' || id === 'retire') {
      this.dialog.set(id);
      // drawn in this same turn, so the dialog is on screen as soon as the click returns (the wo-detail precedent)
      this.cdr.detectChanges();
    }
  }

  openTab(id: Tab): void {
    this.tab.set(id);
    if (id === 'cycles' && this.cycles() === null) void this.loadCycles();
    if (id === 'meter' && this.forecast() === null) void this.loadForecast();
    this.cdr.detectChanges();
  }

  async loadCycles(): Promise<void> {
    const id = this.view()?.id ?? this.route.snapshot.paramMap.get('id');
    this.cyclesError.set(null);
    try {
      const r = await this.api.get<{ items: PmCycleFact[] }>('/scheduling/pm/cycles', { pmScheduleId: id });
      this.cycles.set([...(r.items ?? [])].sort((a, b) => (a.dueLocalDate < b.dueLocalDate ? 1 : a.dueLocalDate > b.dueLocalDate ? -1 : 0)));
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.cyclesError.set(x);
    }
  }

  /** PMS-04 AC2 / PMS-20: the forecast per meter trigger (labelled, never the due test). */
  async loadForecast(): Promise<void> {
    const id = this.view()?.id ?? this.route.snapshot.paramMap.get('id');
    this.forecastError.set(null);
    try {
      const r = await this.api.get<{ items: PmMeterForecast[] }>(`/scheduling/pm/${id}/meter-forecast`);
      this.forecast.set(r.items ?? []);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.forecastError.set(x);
    }
  }

  /**
   * PMS-08 AC3: a child cycle consolidated into a parent work order that is still open (the server's parentWorkOrderOpen; for an answer
   * without it, a consolidated cycle with an order and no completion).
   */
  isGroupSkippable(v: PmScheduleView, f: PmCycleFact): boolean {
    if (!v.parentPmScheduleId || f.outcome !== 'consolidated' || !f.workOrderId || f.completedLocalDate) return false;
    return f.parentWorkOrderOpen ?? true;
  }

  /** The reason Skip task group is not offered, or '' (scheduling.edit; the server's 403 is the backstop). */
  groupWhy(v: PmScheduleView): string {
    if (v.state === 'retired') return this.g.retiredWhy;
    return this.session.can('scheduling.edit') ? '' : this.gp.why;
  }

  openGroupSkip(f: PmCycleFact): void {
    const v = this.view();
    if (!v || this.groupWhy(v) || this.busy()) return;
    this.actionError.set(null);
    this.groupDialog.set(f);
    this.cdr.detectChanges();
  }

  /** The reason Generate now is not offered, or '' (session permission; the server's 403 is the backstop). */
  genWhy(v: PmScheduleView): string {
    if (v.state === 'retired') return this.g.retiredWhy;
    return this.session.can('scheduling.generate') ? '' : this.g.generateWhy;
  }

  /** The reason Skip this cycle is not offered, or '': scheduling.edit, or scheduling.suspend for a regulated PM (a request). */
  skipWhy(v: PmScheduleView, i: PmInstanceView): string {
    if (v.state === 'retired') return this.g.retiredWhy;
    if (i.openSkipState === 'requested') return this.g.skipPending;
    if (v.regulated) return this.session.can('scheduling.suspend') ? '' : this.g.skipRegulatedWhy;
    return this.session.can('scheduling.edit') ? '' : this.g.skipWhy;
  }

  /** The reason Approve / Reject skip is not offered, or '': scheduling.approve held by a person other than the requester. */
  decideWhy(f: PmCycleFact): string {
    if (!this.session.can('scheduling.approve')) return this.cy.approveWhy;
    const me = this.session.me()?.user.id;
    return f.skipRequestedBy && f.skipRequestedBy === me ? this.cy.ownWhy : '';
  }

  async generate(i: PmInstanceView): Promise<void> {
    const v = this.view();
    if (!v || this.genWhy(v) || this.busy()) return;
    this.busy.set(true);
    this.actionError.set(null);
    this.genResult.set(null);
    try {
      const r = await this.api.post<GenerateNowResult>(`/scheduling/pm/instances/${i.id}/generate`, {});
      this.genResult.set(r.workOrderId ? r : null);
      void this.load();
      if (this.cycles() !== null) void this.loadCycles();
    } catch (x) {
      this.refused(x);
    } finally {
      this.busy.set(false);
    }
  }

  openSkip(i: PmInstanceView): void {
    const v = this.view();
    if (!v || this.skipWhy(v, i) || this.busy()) return;
    this.actionError.set(null);
    this.skipDialog.set({ instance: i, mode: 'skip' });
    this.cdr.detectChanges();
  }

  private instanceOf(f: PmCycleFact): PmInstanceView {
    const known = this.view()?.instances.find((i) => i.id === f.instanceId);
    return known ?? {
      id: f.instanceId, assetId: f.assetId, assetLabel: f.assetLabel, siteId: f.siteId, siteTzId: f.siteTzId, state: '', nextDueLocalDate: f.dueLocalDate,
      hardMaxDueLocalDate: f.hardMaxLocalDate, effectiveDueLocalDate: f.dueLocalDate, lastCompletionLocalDate: null, cycleCounter: 0, openOrderCount: 0,
    };
  }

  async approveSkip(f: PmCycleFact): Promise<void> {
    if (this.decideWhy(f) || this.busy()) return;
    this.busy.set(true);
    this.actionError.set(null);
    try {
      const res = await this.api.post<PmScheduleView>(`/scheduling/pm/instances/${f.instanceId}/skip/decide`, { approve: true, reason: null });
      this.view.set(res);
      this.toast.show(fmt(this.cy.approved, { asset: f.assetLabel ?? res.number }));
      void this.loadCycles();
    } catch (x) {
      this.refused(x);
    } finally {
      this.busy.set(false);
    }
  }

  rejectSkip(f: PmCycleFact): void {
    if (this.decideWhy(f) || this.busy()) return;
    this.actionError.set(null);
    this.skipDialog.set({ instance: this.instanceOf(f), mode: 'reject' });
    this.cdr.detectChanges();
  }

  skipDone(r: PmSkipResult): void {
    this.skipDialog.set(null);
    this.groupDialog.set(null);
    this.toast.show(r.message);
    this.view.set(r.view);
    if (this.cycles() !== null) void this.loadCycles();
  }

  private refused(x: unknown): void {
    if (!(x instanceof ApiError)) throw x;
    this.actionError.set(refusalOf(x).detail || x.message);
    setTimeout(() => document.getElementById('pmd-fail')?.focus());
  }

  private async activate(v: PmScheduleView): Promise<void> {
    this.busy.set(true);
    try {
      const res = await this.api.post<PmScheduleView>(`/scheduling/pm/${v.id}/activate`, { rowVersion: v.rowVersion });
      this.view.set(res);
      this.toast.show(fmt(this.s.activated, { number: res.number }));
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.actionError.set(refusalOf(x).detail || x.message);
      setTimeout(() => document.getElementById('pmd-fail')?.focus());
    } finally {
      this.busy.set(false);
    }
  }

  dialogDone(r: PmDialogResult): void {
    this.dialog.set(null);
    this.toast.show(r.message);
    if (r.view) this.view.set(r.view);
    else void this.load();
  }
}
