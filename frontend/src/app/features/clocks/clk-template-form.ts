import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { Title } from '@angular/platform-browser';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { DirtyTracker } from '../../shell/dirty';
import { Toast } from '../../shell/toast';
import { StateBanner } from '../../shell/ui';
import { uuidv7 } from '../work-orders/client-id';
import { WoDialog } from '../work-orders/dialog';
import { CLK_TEMPLATE_FORM, CLK_TEMPLATE_RETIRE_FORM, CLK_TEMPLATE_TRY_FORM, CLK_TEMPLATE_VERSION_FORM } from './form-keys';
import {
  CLOCK_KINDS, CLOCK_ROLLS, CLOCK_UNITS, EARLY_CLOSE_MODES, REPEAT_POLICIES, WAIT_UNITS, ClockTemplateSummary, ClockTemplateView, ClockVersionInput, ClockVersionView, TryClockResult, capText, fieldErrorsOf, numOrNull,
  parseWarnDays, ruleText,
} from './models';
import { clk } from './strings';
import { clkR9 } from '../../core/strings/clocks-r9';
import { siteInstant } from '../work-orders/models';

interface Draft {
  code: string;
  name: string;
  regulated: boolean;
  startEventCode: string;
  nextTemplateId: string;
  kind: string;
  length: string;
  unit: string;
  capDays: string;
  capAnchor: string;
  fixedMonth: string;
  fixedDay: string;
  fixedYearOffset: string;
  startDayCounts: boolean;
  endInclusive: boolean;
  roll: string;
  citation: string;
  effectiveFrom: string;
  warn: string;
  extensionMaxCount: string;
  extensionCapDays: string;
  /** Run 9 R1 (PEN-02 to PEN-04, PEN-07). */
  warnHours: string;
  escalationHours: string;
  pauseAllowed: boolean;
  pauseReasonRequired: boolean;
  pauseEventCode: string;
  resumeEventCode: string;
  pauseExtendsCap: boolean;
  minWaitLength: string;
  minWaitUnit: string;
  earlyClose: string;
  startEventFilter: string;
  repeatEventPolicy: string;
}

interface SiteOption { id: string; name: string; timeZone: string; status?: string }

const EMPTY: Draft = {
  code: '', name: '', regulated: false, startEventCode: '', nextTemplateId: '', kind: 'duration', length: '', unit: 'days', capDays: '', capAnchor: 'start',
  fixedMonth: '', fixedDay: '', fixedYearOffset: '0', startDayCounts: false, endInclusive: true, roll: 'forward', citation: '', effectiveFrom: '', warn: '',
  extensionMaxCount: '0', extensionCapDays: '',
  warnHours: '', escalationHours: '', pauseAllowed: false, pauseReasonRequired: true, pauseEventCode: '', resumeEventCode: '', pauseExtendsCap: false,
  minWaitLength: '', minWaitUnit: 'hours', earlyClose: 'block', startEventFilter: '', repeatEventPolicy: 'earliest_wins',
};

/** The form field id of each server field (422 errors are shown at their field). */
const FIELD_IDS: Record<string, string> = {
  code: 'ct-code', name: 'ct-name', regulated: 'ct-reg', startEventCode: 'ct-evt', nextTemplateId: 'ct-next', kind: 'ct-kind', length: 'ct-length', unit: 'ct-unit',
  capDays: 'ct-cap', capAnchor: 'ct-anchor', fixedMonth: 'ct-fm', fixedDay: 'ct-fd', fixedYearOffset: 'ct-fy', roll: 'ct-roll', citation: 'ct-cit',
  effectiveFrom: 'ct-eff', warnLeadDays: 'ct-warn', extensionMaxCount: 'ct-ext', extensionCapDays: 'ct-extcap',
  warnLeadHours: 'ct-warnh', escalationHours: 'ct-esch', pauseAllowed: 'ct-pause', pauseReasonRequired: 'ct-pausereason', pauseEventCode: 'ct-pevt',
  resumeEventCode: 'ct-revt', pauseExtendsCap: 'ct-pcap', minWaitLength: 'ct-wait', minWaitUnit: 'ct-waitu', earlyClose: 'ct-early',
  startEventFilter: 'ct-filter', repeatEventPolicy: 'ct-repeat',
};
const TRY_FIELDS: Record<string, string> = { siteId: 'try-site', startLocalDate: 'try-start', secondInputLocalDate: 'try-second', startAt: 'try-start-at' };

function draftOf(t: ClockTemplateView): Draft {
  const v = t.current;
  const s = (n: number | null | undefined) => (n === null || n === undefined ? '' : String(n));
  return {
    code: t.code, name: t.name, regulated: t.regulated, startEventCode: t.startEventCode ?? '', nextTemplateId: t.nextTemplateId ?? '', kind: v.kind, length: s(v.length),
    unit: v.unit, capDays: s(v.capDays), capAnchor: v.capAnchor || 'start', fixedMonth: s(v.fixedMonth), fixedDay: s(v.fixedDay), fixedYearOffset: s(v.fixedYearOffset ?? 0),
    startDayCounts: v.startDayCounts, endInclusive: v.endInclusive, roll: v.roll || 'forward', citation: v.citation ?? '', effectiveFrom: '', warn: (v.warnLeadDays ?? []).join(', '),
    extensionMaxCount: s(v.extensionMaxCount ?? 0), extensionCapDays: s(v.extensionCapDays),
    warnHours: (v.warnLeadHours ?? []).join(', '), escalationHours: (v.escalationHours ?? []).join(', '), pauseAllowed: v.pauseAllowed ?? false,
    pauseReasonRequired: v.pauseReasonRequired ?? true, pauseEventCode: v.pauseEventCode ?? '', resumeEventCode: v.resumeEventCode ?? '', pauseExtendsCap: v.pauseExtendsCap ?? false,
    minWaitLength: s(v.minWaitLength), minWaitUnit: v.minWaitUnit ?? 'hours', earlyClose: v.earlyClose ?? 'block',
    startEventFilter: t.startEventFilter === null || t.startEventFilter === undefined ? '' : JSON.stringify(t.startEventFilter),
    repeatEventPolicy: t.repeatEventPolicy ?? 'earliest_wins',
  };
}

/**
 * scr-clk-template-form (/clocks/templates/new and /clocks/templates/:id; PEN-01, PMS-20, PMS-21; Developer ruling R1c-1, finding F30:
 * the fields are the Clocks spec 4.1 version fields). A new template is saved with "Save" (POST /clocks/templates, a UUIDv7 id); an
 * existing one is never saved over: "Save as new version" asks for a reason and posts the version with the row version, "Retire
 * template" asks for a reason. The Try it panel (clk-template-try) runs the rule on the server with the chosen site's calendar and zone
 * and shows the due date with the zone label, the explanation and the notice "Not saved. This does not create a clock." (PEN-01-AC12);
 * it never saves. Without clocks.administer every change and Try it are disabled with the reason (PEN-01-AC13).
 */
@Component({
  selector: 'ww-clk-template-form',
  imports: [RouterLink, StateBanner, WoDialog],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`.clk-fs{border:0;padding:0;margin:0;min-width:0;display:grid;gap:var(--ww-s3)} .clk-result{margin-top:var(--ww-s3)} .clk-result ul{margin:var(--ww-s2) 0;padding-left:1.25rem}`],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li>{{ c.crumb }}</li><li><a routerLink="/clocks/templates">{{ list }}</a></li>
      <li aria-current="page">{{ template()?.name ?? (isNew() ? s.newCrumb : s.title) }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div></div>
    @if (loadError(); as e) {
      @if (e.kind === 'denied') {
        <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
          <div><h2>{{ s.deniedTitle }}</h2><p>{{ s.deniedBody }}</p></div></div>
      } @else if (e.kind === 'not-found') { <div class="ww-empty"><h2>{{ s.notFound }}</h2></div> }
      @else { <ww-state [error]="e" [what]="s.what" (retry)="load()" /> }
    } @else if (ready()) {
      @let d = draft();
      @let e = errors();
      @if (failure(); as f) {
        <div class="ww-banner ww-banner--error" role="alert" id="ct-fail" tabindex="-1"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
          <div><h2>{{ f }}</h2><p>{{ s.notSavedBody }}</p></div></div>
      }
      <form class="ww-form" [attr.data-ww-form]="k.CLK_TEMPLATE_FORM" [attr.aria-label]="s.formLabel" (submit)="$event.preventDefault(); submit()" novalidate>
        <fieldset class="clk-fs" [disabled]="!canAdminister">
          <div class="ww-field" [class.is-invalid]="e['code']"><label for="ct-code">{{ s.code }} <span class="ww-req">{{ c.req }}</span></label>
            <input class="ww-input" id="ct-code" type="text" maxlength="60" [readOnly]="!isNew()" [value]="d.code" (input)="set('code', $any($event.target).value)"
              [attr.aria-invalid]="e['code'] ? 'true' : null" aria-describedby="ct-code-h ct-code-e" />
            <span class="ww-hint" id="ct-code-h">{{ s.codeHint }}</span>
            @if (e['code']) { <span class="ww-error" id="ct-code-e">{{ e['code'] }}</span> }</div>
          <div class="ww-field" [class.is-invalid]="e['name']"><label for="ct-name">{{ s.name }} <span class="ww-req">{{ c.req }}</span></label>
            <input class="ww-input" id="ct-name" type="text" maxlength="200" [readOnly]="!isNew()" [value]="d.name" (input)="set('name', $any($event.target).value)"
              [attr.aria-invalid]="e['name'] ? 'true' : null" aria-describedby="ct-name-e" />
            @if (e['name']) { <span class="ww-error" id="ct-name-e">{{ e['name'] }}</span> }</div>
          <div class="ww-field"><div class="ww-check"><input type="checkbox" id="ct-reg" [disabled]="!isNew()" [checked]="d.regulated" (change)="set('regulated', $any($event.target).checked)" />
            <label for="ct-reg">{{ s.regulated }}</label></div></div>
          <div class="ww-field" [class.is-invalid]="e['startEventCode']"><label for="ct-evt">{{ s.startEvent }} <span class="ww-req">{{ c.opt }}</span></label>
            <input class="ww-input" id="ct-evt" type="text" maxlength="60" [readOnly]="!isNew()" [value]="d.startEventCode" (input)="set('startEventCode', $any($event.target).value)"
              [attr.aria-invalid]="e['startEventCode'] ? 'true' : null" aria-describedby="ct-evt-h ct-evt-e" />
            <span class="ww-hint" id="ct-evt-h">{{ s.startEventHint }}</span>
            @if (e['startEventCode']) { <span class="ww-error" id="ct-evt-e">{{ e['startEventCode'] }}</span> }</div>
          <div class="ww-field" [class.is-invalid]="e['startEventFilter']"><label for="ct-filter">{{ r9.startEventFilter }} <span class="ww-req">{{ c.opt }}</span></label>
            <input class="ww-input" id="ct-filter" type="text" maxlength="500" [readOnly]="!isNew()" [value]="d.startEventFilter" (input)="set('startEventFilter', $any($event.target).value)"
              [attr.aria-invalid]="e['startEventFilter'] ? 'true' : null" aria-describedby="ct-filter-h ct-filter-e" />
            <span class="ww-hint" id="ct-filter-h">{{ r9.startEventFilterHint }}</span>
            @if (e['startEventFilter']) { <span class="ww-error" id="ct-filter-e">{{ e['startEventFilter'] }}</span> }</div>
          <div class="ww-field" [class.is-invalid]="e['repeatEventPolicy']"><label for="ct-repeat">{{ r9.repeat }} <span class="ww-req">{{ c.req }}</span></label>
            <select class="ww-select" id="ct-repeat" [disabled]="!isNew()" (change)="set('repeatEventPolicy', $any($event.target).value)"
              [attr.aria-invalid]="e['repeatEventPolicy'] ? 'true' : null" aria-describedby="ct-repeat-e">
              @for (x of repeats; track x) { <option [value]="x" [selected]="x === d.repeatEventPolicy">{{ r9.repeats[x] }}</option> }
            </select>
            @if (e['repeatEventPolicy']) { <span class="ww-error" id="ct-repeat-e">{{ e['repeatEventPolicy'] }}</span> }</div>
          <div class="ww-field" [class.is-invalid]="e['nextTemplateId']"><label for="ct-next">{{ s.next }} <span class="ww-req">{{ c.opt }}</span></label>
            <select class="ww-select" id="ct-next" [disabled]="!isNew()" (change)="set('nextTemplateId', $any($event.target).value)" [attr.aria-invalid]="e['nextTemplateId'] ? 'true' : null" aria-describedby="ct-next-e">
              <option value="" [selected]="!d.nextTemplateId">{{ s.noNext }}</option>
              @for (t of others(); track t.id) { <option [value]="t.id" [selected]="t.id === d.nextTemplateId">{{ t.name }} ({{ t.code }})</option> }
            </select>
            @if (e['nextTemplateId']) { <span class="ww-error" id="ct-next-e">{{ e['nextTemplateId'] }}</span> }</div>
          <div class="ww-field" [class.is-invalid]="e['kind']"><label for="ct-kind">{{ s.kind }} <span class="ww-req">{{ c.req }}</span></label>
            <select class="ww-select" id="ct-kind" (change)="set('kind', $any($event.target).value)" [attr.aria-invalid]="e['kind'] ? 'true' : null" aria-describedby="ct-kind-e">
              @for (k of kinds; track k) { <option [value]="k" [selected]="k === d.kind">{{ s.kinds[k] }}</option> }
            </select>
            @if (e['kind']) { <span class="ww-error" id="ct-kind-e">{{ e['kind'] }}</span> }</div>
          <div class="ww-field" [class.is-invalid]="e['length']"><label for="ct-length">{{ s.length }} <span class="ww-req">{{ c.req }}</span></label>
            <input class="ww-input" id="ct-length" type="number" min="1" step="1" [value]="d.length" (input)="set('length', $any($event.target).value)"
              [attr.aria-invalid]="e['length'] ? 'true' : null" aria-describedby="ct-length-e" />
            @if (e['length']) { <span class="ww-error" id="ct-length-e">{{ e['length'] }}</span> }</div>
          <div class="ww-field" [class.is-invalid]="e['unit']"><label for="ct-unit">{{ s.unit }} <span class="ww-req">{{ c.req }}</span></label>
            <select class="ww-select" id="ct-unit" (change)="set('unit', $any($event.target).value)" [attr.aria-invalid]="e['unit'] ? 'true' : null" aria-describedby="ct-unit-e">
              @for (u of units; track u) { <option [value]="u" [selected]="u === d.unit">{{ unitLabel(u) }}</option> }
            </select>
            @if (e['unit']) { <span class="ww-error" id="ct-unit-e">{{ e['unit'] }}</span> }</div>
          @if (d.kind === 'capped') {
            <div class="ww-field" [class.is-invalid]="e['capDays']"><label for="ct-cap">{{ s.capDays }} <span class="ww-req">{{ c.req }}</span></label>
              <input class="ww-input" id="ct-cap" type="number" min="1" step="1" [value]="d.capDays" (input)="set('capDays', $any($event.target).value)"
                [attr.aria-invalid]="e['capDays'] ? 'true' : null" aria-describedby="ct-cap-h ct-cap-e" />
              <span class="ww-hint" id="ct-cap-h">{{ s.capHint }}</span>
              @if (e['capDays']) { <span class="ww-error" id="ct-cap-e">{{ e['capDays'] }}</span> }</div>
          }
          <div class="ww-field" [class.is-invalid]="e['capAnchor']"><label for="ct-anchor">{{ s.countsFrom }} <span class="ww-req">{{ c.req }}</span></label>
            <select class="ww-select" id="ct-anchor" (change)="set('capAnchor', $any($event.target).value)" [attr.aria-invalid]="e['capAnchor'] ? 'true' : null" aria-describedby="ct-anchor-e">
              <option value="start" [selected]="d.capAnchor === 'start'">{{ s.fromStart }}</option>
              <option value="second_input" [selected]="d.capAnchor === 'second_input'">{{ s.fromSecond }}</option>
            </select>
            @if (e['capAnchor']) { <span class="ww-error" id="ct-anchor-e">{{ e['capAnchor'] }}</span> }</div>
          @if (d.kind === 'fixed_date') {
            <div class="ww-field" [class.is-invalid]="e['fixedMonth']"><label for="ct-fm">{{ s.fixedMonth }} <span class="ww-req">{{ c.req }}</span></label>
              <input class="ww-input" id="ct-fm" type="number" min="1" max="12" step="1" [value]="d.fixedMonth" (input)="set('fixedMonth', $any($event.target).value)"
                [attr.aria-invalid]="e['fixedMonth'] ? 'true' : null" aria-describedby="ct-fm-e" />
              @if (e['fixedMonth']) { <span class="ww-error" id="ct-fm-e">{{ e['fixedMonth'] }}</span> }</div>
            <div class="ww-field" [class.is-invalid]="e['fixedDay']"><label for="ct-fd">{{ s.fixedDay }} <span class="ww-req">{{ c.req }}</span></label>
              <input class="ww-input" id="ct-fd" type="number" min="1" max="31" step="1" [value]="d.fixedDay" (input)="set('fixedDay', $any($event.target).value)"
                [attr.aria-invalid]="e['fixedDay'] ? 'true' : null" aria-describedby="ct-fd-e" />
              @if (e['fixedDay']) { <span class="ww-error" id="ct-fd-e">{{ e['fixedDay'] }}</span> }</div>
            <div class="ww-field" [class.is-invalid]="e['fixedYearOffset']"><label for="ct-fy">{{ s.fixedYearOffset }} <span class="ww-req">{{ c.opt }}</span></label>
              <input class="ww-input" id="ct-fy" type="number" min="0" step="1" [value]="d.fixedYearOffset" (input)="set('fixedYearOffset', $any($event.target).value)"
                [attr.aria-invalid]="e['fixedYearOffset'] ? 'true' : null" aria-describedby="ct-fy-e" />
              @if (e['fixedYearOffset']) { <span class="ww-error" id="ct-fy-e">{{ e['fixedYearOffset'] }}</span> }</div>
          }
          <div class="ww-field"><div class="ww-check"><input type="checkbox" id="ct-sdc" [checked]="d.startDayCounts" (change)="set('startDayCounts', $any($event.target).checked)" />
            <label for="ct-sdc">{{ s.startDayCounts }}</label></div></div>
          <div class="ww-field"><div class="ww-check"><input type="checkbox" id="ct-ei" [checked]="d.endInclusive" (change)="set('endInclusive', $any($event.target).checked)" />
            <label for="ct-ei">{{ s.endInclusive }}</label></div></div>
          <div class="ww-field" [class.is-invalid]="e['roll']"><label for="ct-roll">{{ s.roll }} <span class="ww-req">{{ c.req }}</span></label>
            <select class="ww-select" id="ct-roll" (change)="set('roll', $any($event.target).value)" [attr.aria-invalid]="e['roll'] ? 'true' : null" aria-describedby="ct-roll-e">
              @for (r of rolls; track r) { <option [value]="r" [selected]="r === d.roll">{{ s.rolls[r] }}</option> }
            </select>
            @if (e['roll']) { <span class="ww-error" id="ct-roll-e">{{ e['roll'] }}</span> }</div>
          <div class="ww-field" [class.is-invalid]="e['citation']"><label for="ct-cit">{{ s.citation }} <span class="ww-req">{{ d.regulated ? c.req : c.opt }}</span></label>
            <input class="ww-input" id="ct-cit" type="text" maxlength="500" [value]="d.citation" (input)="set('citation', $any($event.target).value)"
              [attr.aria-invalid]="e['citation'] ? 'true' : null" aria-describedby="ct-cit-e" />
            @if (e['citation']) { <span class="ww-error" id="ct-cit-e">{{ e['citation'] }}</span> }</div>
          <div class="ww-field" [class.is-invalid]="e['effectiveFrom']"><label for="ct-eff">{{ s.effectiveFrom }} <span class="ww-req">{{ c.opt }}</span></label>
            <input class="ww-input" id="ct-eff" type="date" [value]="d.effectiveFrom" (input)="set('effectiveFrom', $any($event.target).value)"
              [attr.aria-invalid]="e['effectiveFrom'] ? 'true' : null" aria-describedby="ct-eff-h ct-eff-e" />
            <span class="ww-hint" id="ct-eff-h">{{ s.effectiveHint }}</span>
            @if (e['effectiveFrom']) { <span class="ww-error" id="ct-eff-e">{{ e['effectiveFrom'] }}</span> }</div>
          <div class="ww-field" [class.is-invalid]="e['warnLeadDays']"><label for="ct-warn">{{ s.warn }} <span class="ww-req">{{ c.opt }}</span></label>
            <input class="ww-input" id="ct-warn" type="text" maxlength="40" [value]="d.warn" (input)="set('warn', $any($event.target).value)"
              [attr.aria-invalid]="e['warnLeadDays'] ? 'true' : null" aria-describedby="ct-warn-h ct-warn-e" />
            <span class="ww-hint" id="ct-warn-h">{{ s.warnHint }}</span>
            @if (e['warnLeadDays']) { <span class="ww-error" id="ct-warn-e">{{ e['warnLeadDays'] }}</span> }</div>
          <div class="ww-field" [class.is-invalid]="e['warnLeadHours']"><label for="ct-warnh">{{ r9.warnHours }} <span class="ww-req">{{ c.opt }}</span></label>
            <input class="ww-input" id="ct-warnh" type="text" maxlength="40" [value]="d.warnHours" (input)="set('warnHours', $any($event.target).value)"
              [attr.aria-invalid]="e['warnLeadHours'] ? 'true' : null" aria-describedby="ct-warnh-h ct-warnh-e" />
            <span class="ww-hint" id="ct-warnh-h">{{ r9.warnHoursHint }}</span>
            @if (e['warnLeadHours']) { <span class="ww-error" id="ct-warnh-e">{{ e['warnLeadHours'] }}</span> }</div>
          <div class="ww-field" [class.is-invalid]="e['escalationHours']"><label for="ct-esch">{{ r9.escalationHours }} <span class="ww-req">{{ c.opt }}</span></label>
            <input class="ww-input" id="ct-esch" type="text" maxlength="40" [value]="d.escalationHours" (input)="set('escalationHours', $any($event.target).value)"
              [attr.aria-invalid]="e['escalationHours'] ? 'true' : null" aria-describedby="ct-esch-h ct-esch-e" />
            <span class="ww-hint" id="ct-esch-h">{{ r9.escalationHoursHint }}</span>
            @if (e['escalationHours']) { <span class="ww-error" id="ct-esch-e">{{ e['escalationHours'] }}</span> }</div>
          <div class="ww-field" [class.is-invalid]="e['extensionMaxCount']"><label for="ct-ext">{{ s.extensions }} <span class="ww-req">{{ c.opt }}</span></label>
            <input class="ww-input" id="ct-ext" type="number" min="0" step="1" [value]="d.extensionMaxCount" (input)="set('extensionMaxCount', $any($event.target).value)"
              [attr.aria-invalid]="e['extensionMaxCount'] ? 'true' : null" aria-describedby="ct-ext-e" />
            @if (e['extensionMaxCount']) { <span class="ww-error" id="ct-ext-e">{{ e['extensionMaxCount'] }}</span> }</div>
          <div class="ww-field" [class.is-invalid]="e['extensionCapDays']"><label for="ct-extcap">{{ s.extensionCap }} <span class="ww-req">{{ c.opt }}</span></label>
            <input class="ww-input" id="ct-extcap" type="number" min="1" step="1" [value]="d.extensionCapDays" (input)="set('extensionCapDays', $any($event.target).value)"
              [attr.aria-invalid]="e['extensionCapDays'] ? 'true' : null" aria-describedby="ct-extcap-h ct-extcap-e" />
            <span class="ww-hint" id="ct-extcap-h">{{ s.extensionCapHint }}</span>
            @if (e['extensionCapDays']) { <span class="ww-error" id="ct-extcap-e">{{ e['extensionCapDays'] }}</span> }</div>
          <h2>{{ r9.pauseTitle }}</h2>
          <div class="ww-field" [class.is-invalid]="e['pauseAllowed']"><div class="ww-check"><input type="checkbox" id="ct-pause" [checked]="d.pauseAllowed"
              (change)="set('pauseAllowed', $any($event.target).checked)" [attr.aria-invalid]="e['pauseAllowed'] ? 'true' : null" aria-describedby="ct-pause-e" />
            <label for="ct-pause">{{ r9.pauseAllowed }}</label></div>
            @if (e['pauseAllowed']) { <span class="ww-error" id="ct-pause-e">{{ e['pauseAllowed'] }}</span> }</div>
          <div class="ww-field"><div class="ww-check"><input type="checkbox" id="ct-pausereason" [checked]="d.pauseReasonRequired" (change)="set('pauseReasonRequired', $any($event.target).checked)" />
            <label for="ct-pausereason">{{ r9.pauseReasonRequired }}</label></div></div>
          <div class="ww-field" [class.is-invalid]="e['pauseEventCode']"><label for="ct-pevt">{{ r9.pauseEvent }} <span class="ww-req">{{ c.opt }}</span></label>
            <input class="ww-input" id="ct-pevt" type="text" maxlength="60" [value]="d.pauseEventCode" (input)="set('pauseEventCode', $any($event.target).value)"
              [attr.aria-invalid]="e['pauseEventCode'] ? 'true' : null" aria-describedby="ct-pevt-h ct-pevt-e" />
            <span class="ww-hint" id="ct-pevt-h">{{ r9.pauseEventHint }}</span>
            @if (e['pauseEventCode']) { <span class="ww-error" id="ct-pevt-e">{{ e['pauseEventCode'] }}</span> }</div>
          <div class="ww-field" [class.is-invalid]="e['resumeEventCode']"><label for="ct-revt">{{ r9.resumeEvent }} <span class="ww-req">{{ c.opt }}</span></label>
            <input class="ww-input" id="ct-revt" type="text" maxlength="60" [value]="d.resumeEventCode" (input)="set('resumeEventCode', $any($event.target).value)"
              [attr.aria-invalid]="e['resumeEventCode'] ? 'true' : null" aria-describedby="ct-revt-e" />
            @if (e['resumeEventCode']) { <span class="ww-error" id="ct-revt-e">{{ e['resumeEventCode'] }}</span> }</div>
          <div class="ww-field"><div class="ww-check"><input type="checkbox" id="ct-pcap" [checked]="d.pauseExtendsCap" (change)="set('pauseExtendsCap', $any($event.target).checked)" />
            <label for="ct-pcap">{{ r9.pauseExtendsCap }}</label></div></div>
          <h2>{{ r9.waitTitle }}</h2>
          <div class="ww-field" [class.is-invalid]="e['minWaitLength']"><label for="ct-wait">{{ r9.minWait }} <span class="ww-req">{{ c.opt }}</span></label>
            <input class="ww-input" id="ct-wait" type="number" min="1" step="1" [value]="d.minWaitLength" (input)="set('minWaitLength', $any($event.target).value)"
              [attr.aria-invalid]="e['minWaitLength'] ? 'true' : null" aria-describedby="ct-wait-h ct-wait-e" />
            <span class="ww-hint" id="ct-wait-h">{{ r9.minWaitHint }}</span>
            @if (e['minWaitLength']) { <span class="ww-error" id="ct-wait-e">{{ e['minWaitLength'] }}</span> }</div>
          <div class="ww-field" [class.is-invalid]="e['minWaitUnit']"><label for="ct-waitu">{{ r9.minWaitUnit }} <span class="ww-req">{{ c.opt }}</span></label>
            <select class="ww-select" id="ct-waitu" (change)="set('minWaitUnit', $any($event.target).value)" [attr.aria-invalid]="e['minWaitUnit'] ? 'true' : null" aria-describedby="ct-waitu-e">
              @for (u of waitUnits; track u) { <option [value]="u" [selected]="u === d.minWaitUnit">{{ r9.waitUnits[u] }}</option> }
            </select>
            @if (e['minWaitUnit']) { <span class="ww-error" id="ct-waitu-e">{{ e['minWaitUnit'] }}</span> }</div>
          <div class="ww-field" [class.is-invalid]="e['earlyClose']"><label for="ct-early">{{ r9.earlyClose }} <span class="ww-req">{{ c.opt }}</span></label>
            <select class="ww-select" id="ct-early" (change)="set('earlyClose', $any($event.target).value)" [attr.aria-invalid]="e['earlyClose'] ? 'true' : null" aria-describedby="ct-early-e">
              @for (m of earlyCloses; track m) { <option [value]="m" [selected]="m === d.earlyClose">{{ r9.earlyCloses[m] }}</option> }
            </select>
            @if (e['earlyClose']) { <span class="ww-error" id="ct-early-e">{{ e['earlyClose'] }}</span> }</div>
        </fieldset>
        @if (busy()) { <div role="status" class="ww-loading">{{ c.saving }}</div> }
        <div class="ww-formfoot">
          @if (isNew()) {
            <button class="ww-btn ww-btn--primary" type="submit" [disabled]="busy() || !canAdminister" [attr.aria-describedby]="canAdminister ? null : 'ct-why'">{{ s.save }}</button>
          } @else {
            <button class="ww-btn ww-btn--primary" type="submit" [disabled]="busy() || !!lockReason()" [attr.aria-describedby]="lockReason() ? 'ct-why' : null">{{ s.saveVersion }}</button>
            <button class="ww-btn ww-btn--danger" type="button" [disabled]="busy() || !!lockReason()" [attr.aria-describedby]="lockReason() ? 'ct-why' : null" (click)="openRetire()">{{ s.retire }}</button>
          }
          <button class="ww-btn" type="button" (click)="cancel()">{{ c.cancel }}</button>
          @if (lockReason(); as why) { <span class="ww-btn-why" id="ct-why">{{ why }}</span> }
        </div>
      </form>

      @if (!isNew()) {
        @if (template(); as t) {
          <h2>{{ s.versions }}</h2>
          <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ s.versions }}</caption>
            <thead><tr><th scope="col">{{ s.versionCol }}</th><th scope="col">{{ s.from }}</th><th scope="col">{{ s.to }}</th><th scope="col">{{ s.ruleCol }}</th>
              <th scope="col">{{ s.reasonCol }}</th><th scope="col">{{ s.by }}</th></tr></thead>
            <tbody>@for (v of t.versions; track v.id) {
              <tr><td> v{{ v.version }}@if (v.version === t.current.version) { <span class="ww-chip ww-chip--info">{{ s.current }}</span> }</td>
                <td> {{ v.effectiveFrom }}</td><td> {{ v.effectiveTo ?? c.dash }}</td><td> {{ versionRule(v) }}</td><td> {{ v.reason ?? c.dash }}</td><td> {{ v.publishedByName ?? c.dash }}</td></tr>
            }</tbody></table></div>
        }
      }

      <div class="ww-card">
        <h2>{{ t.title }}</h2>
        <form class="ww-form" [attr.data-ww-form]="k.CLK_TEMPLATE_TRY_FORM" data-ww-nodirty [attr.aria-label]="t.formLabel" (submit)="$event.preventDefault(); tryIt()" novalidate>
          @let te = tryErrors();
          <div class="ww-field" [class.is-invalid]="te['siteId']"><label for="try-site">{{ t.site }} <span class="ww-req">{{ c.req }}</span></label>
            <select class="ww-select" id="try-site" (change)="trySite.set($any($event.target).value)" [attr.aria-invalid]="te['siteId'] ? 'true' : null" aria-describedby="try-site-e">
              <option value="" [selected]="!trySite()">{{ t.chooseSite }}</option>
              @for (x of sites(); track x.id) { <option [value]="x.id" [selected]="x.id === trySite()">{{ x.name }} ({{ x.timeZone }})</option> }
            </select>
            @if (te['siteId']) { <span class="ww-error" id="try-site-e">{{ te['siteId'] }}</span> }</div>
          @if (d.unit === 'hours') {
            <div class="ww-field" [class.is-invalid]="te['startAt']"><label for="try-start-at">{{ r9t.startAt }} <span class="ww-req">{{ c.req }}</span></label>
              <input class="ww-input" id="try-start-at" type="datetime-local" [value]="tryStartAt()" (input)="tryStartAt.set($any($event.target).value)"
                [attr.aria-invalid]="te['startAt'] ? 'true' : null" aria-describedby="try-start-at-h try-start-at-e" />
              <span class="ww-hint" id="try-start-at-h">{{ r9t.startAtHint }}</span>
              @if (te['startAt']) { <span class="ww-error" id="try-start-at-e">{{ te['startAt'] }}</span> }</div>
          } @else {
            <div class="ww-field" [class.is-invalid]="te['startLocalDate']"><label for="try-start">{{ t.start }} <span class="ww-req">{{ c.req }}</span></label>
              <input class="ww-input" id="try-start" type="date" [value]="tryStart()" (input)="tryStart.set($any($event.target).value)"
                [attr.aria-invalid]="te['startLocalDate'] ? 'true' : null" aria-describedby="try-start-h try-start-e" />
              <span class="ww-hint" id="try-start-h">{{ t.startHint }}</span>
              @if (te['startLocalDate']) { <span class="ww-error" id="try-start-e">{{ te['startLocalDate'] }}</span> }</div>
          }
          @if (d.capAnchor === 'second_input') {
            <div class="ww-field" [class.is-invalid]="te['secondInputLocalDate']"><label for="try-second">{{ t.second }} <span class="ww-req">{{ c.req }}</span></label>
              <input class="ww-input" id="try-second" type="date" [value]="trySecond()" (input)="trySecond.set($any($event.target).value)"
                [attr.aria-invalid]="te['secondInputLocalDate'] ? 'true' : null" aria-describedby="try-second-e" />
              @if (te['secondInputLocalDate']) { <span class="ww-error" id="try-second-e">{{ te['secondInputLocalDate'] }}</span> }</div>
          }
          @if (tryFailure(); as f) { <p class="ww-error" role="alert">{{ f }}</p> }
          <div class="ww-formfoot">
            <button class="ww-btn" type="submit" [disabled]="trying() || !canAdminister" [attr.aria-describedby]="canAdminister ? null : 'try-why'">{{ t.calculate }}</button>
            @if (!canAdminister) { <span class="ww-btn-why" id="try-why">{{ t.why }}</span> }
            @if (trying()) { <span role="status" class="ww-loading">{{ t.calculating }}</span> }
          </div>
        </form>
        @if (result(); as r) {
          <div class="clk-result" role="status" aria-live="polite">
            <dl class="ww-kv">
              @if (r.dueLocal) { <dt>{{ t.due }}</dt><dd><b>{{ r.dueLocal }}</b> ({{ r.siteTimeZone }})</dd> }
              @else { <dt>{{ t.due }}</dt><dd><b>{{ r.due }}</b> {{ r.siteTimeZone }}</dd> }
              @if (r.cap) { <dt>{{ t.cap }}</dt><dd>{{ r.capWon ? capWonText(r.cap) : r.cap }} {{ r.siteTimeZone }}</dd> }
              @if (r.completeBefore) { <dt>{{ t.completeBefore }}</dt><dd>{{ r.completeBefore }} {{ r.siteTimeZone }}</dd> }
              @if (r.calendarAssumed) { <dt>{{ t.calendar }}</dt><dd>{{ t.assumed }}</dd> }
            </dl>
            <h3>{{ t.explanation }}</h3>
            <ul>@for (line of r.explanation; track $index) { <li>{{ line }}</li> }</ul>
            <p><b>{{ r.notice }}</b></p>
          </div>
        }
      </div>

      @if (dialog() === 'version') {
        <ww-wo-dialog [heading]="s.versionTitle" [intro]="s.versionIntro" (dismissed)="closeDialog()">
          <form class="ww-form" [attr.data-ww-form]="k.CLK_TEMPLATE_VERSION_FORM" (submit)="$event.preventDefault(); publish()" novalidate>
            <div class="ww-field" [class.is-invalid]="reasonError()"><label for="ctv-reason">{{ c.reason }} <span class="ww-req">{{ c.req }}</span></label>
              <textarea class="ww-textarea" id="ctv-reason" rows="3" maxlength="500" [value]="reason()" (input)="reason.set($any($event.target).value)"
                [attr.aria-invalid]="reasonError() ? 'true' : null" aria-describedby="ctv-reason-e"></textarea>
              @if (reasonError(); as re) { <span class="ww-error" id="ctv-reason-e">{{ re }}</span> }</div>
            <div class="ww-formfoot">
              <button class="ww-btn ww-btn--primary" type="submit" [disabled]="busy()">{{ s.saveVersion }}</button>
              <button class="ww-btn" type="button" (click)="closeDialog()">{{ c.cancel }}</button>
            </div>
          </form>
        </ww-wo-dialog>
      }
      @if (dialog() === 'retire') {
        <ww-wo-dialog [heading]="retireTitle()" [intro]="s.retireIntro" (dismissed)="closeDialog()">
          <form class="ww-form" [attr.data-ww-form]="k.CLK_TEMPLATE_RETIRE_FORM" (submit)="$event.preventDefault(); retire()" novalidate>
            <div class="ww-field" [class.is-invalid]="reasonError()"><label for="ctr-reason">{{ c.reason }} <span class="ww-req">{{ c.req }}</span></label>
              <textarea class="ww-textarea" id="ctr-reason" rows="3" maxlength="500" [value]="reason()" (input)="reason.set($any($event.target).value)"
                [attr.aria-invalid]="reasonError() ? 'true' : null" aria-describedby="ctr-reason-e"></textarea>
              @if (reasonError(); as re) { <span class="ww-error" id="ctr-reason-e">{{ re }}</span> }</div>
            <div class="ww-formfoot">
              <button class="ww-btn ww-btn--danger" type="submit" [disabled]="busy()">{{ s.retire }}</button>
              <button class="ww-btn" type="button" (click)="closeDialog()">{{ c.cancel }}</button>
            </div>
          </form>
        </ww-wo-dialog>
      }
    } @else {
      <div class="ww-card" role="status" aria-live="polite"><div class="ww-loading">{{ c.loading }}</div></div>
    }
  `,
})
export class ClkTemplateForm implements OnInit {
  readonly s = clk.form;
  readonly t = clk.tryIt;
  readonly c = clk.common;
  /** The form keys (form-keys.ts), one constant per form. */
  readonly k = { CLK_TEMPLATE_FORM, CLK_TEMPLATE_TRY_FORM, CLK_TEMPLATE_VERSION_FORM, CLK_TEMPLATE_RETIRE_FORM };
  readonly list = clk.list.title;
  readonly kinds = CLOCK_KINDS;
  readonly units = CLOCK_UNITS;
  readonly rolls = CLOCK_ROLLS;
  readonly r9 = clkR9.form;
  readonly r9t = clkR9.tryIt;
  readonly waitUnits = WAIT_UNITS;
  readonly earlyCloses = EARLY_CLOSE_MODES;
  readonly repeats = REPEAT_POLICIES;
  unitLabel = (u: string) => this.s.units[u] ?? clkR9.units[u] ?? u;
  private readonly api = inject(Api);
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly dirty = inject(DirtyTracker);
  private readonly toast = inject(Toast);
  private readonly title = inject(Title);
  private readonly session = inject(Session);
  readonly canAdminister = this.session.can('clocks.administer');
  /** One id per create attempt on this page (a UUIDv7, as the server requires). */
  private readonly newId = uuidv7();

  readonly id = signal<string | null>(null);
  readonly isNew = computed(() => !this.id());
  readonly ready = signal(false);
  readonly template = signal<ClockTemplateView | null>(null);
  readonly templates = signal<ClockTemplateSummary[]>([]);
  readonly sites = signal<SiteOption[]>([]);
  readonly draft = signal<Draft>({ ...EMPTY });
  readonly errors = signal<Record<string, string>>({});
  readonly failure = signal<string | null>(null);
  readonly loadError = signal<ApiError | null>(null);
  readonly busy = signal(false);
  readonly dialog = signal<'version' | 'retire' | null>(null);
  readonly reason = signal('');
  readonly reasonError = signal<string | null>(null);

  readonly trySite = signal('');
  readonly tryStart = signal('');
  /** Run 9 R1 (PEN-02): an hour rule is tried from a site date and time (datetime-local, read in the chosen site's zone). */
  readonly tryStartAt = signal('');
  readonly trySecond = signal('');
  readonly tryErrors = signal<Record<string, string>>({});
  readonly tryFailure = signal<string | null>(null);
  readonly trying = signal(false);
  readonly result = signal<TryClockResult | null>(null);

  readonly others = computed(() => this.templates().filter((t) => t.id !== this.id() && t.state !== 'retired'));
  readonly lockReason = computed(() => {
    if (!this.canAdminister) return this.s.readOnlyWhy;
    if (!this.isNew() && this.template()?.state === 'retired') return this.s.retiredWhy;
    return '';
  });
  readonly retireTitle = computed(() => fmt(this.s.retireTitle, { name: this.template()?.name ?? '' }));
  capWonText = (date: string) => fmt(this.t.capWon, { date });
  versionRule = (v: ClockVersionView) => {
    const cap = v.capDays ? ` (${clk.list.cap.toLowerCase()} ${capText(v.capDays)})` : '';
    return ruleText(v) + cap;
  };

  ngOnInit(): void {
    this.title.setTitle(this.s.pageTitle);
    this.id.set(this.route.snapshot.paramMap.get('id'));
    void this.load();
  }

  async load(): Promise<void> {
    this.loadError.set(null);
    const id = this.id();
    try {
      const [sites, list, t] = await Promise.all([
        this.api.get<SiteOption[] | { items: SiteOption[] }>('/sites').catch(() => [] as SiteOption[]),
        this.api.get<{ items: ClockTemplateSummary[] }>('/clocks/templates').catch(() => ({ items: [] as ClockTemplateSummary[] })),
        id ? this.api.get<ClockTemplateView>(`/clocks/templates/${id}`) : Promise.resolve(null),
      ]);
      const all = (Array.isArray(sites) ? sites : (sites.items ?? [])).filter((x) => !x.status || x.status === 'active');
      this.sites.set(all);
      const pick = this.session.siteId();
      this.trySite.set(all.some((x) => x.id === pick) ? pick : all.length === 1 ? all[0].id : '');
      this.templates.set(list.items ?? []);
      if (t) {
        this.template.set(t);
        this.draft.set(draftOf(t));
      }
      this.ready.set(true);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.loadError.set(x);
    }
  }

  set<K extends keyof Draft>(key: K, value: Draft[K]): void {
    this.draft.set({ ...this.draft(), [key]: value });
    if (key === 'capAnchor') this.result.set(null);
  }

  private versionInput(): ClockVersionInput {
    const d = this.draft();
    const fixed = d.kind === 'fixed_date';
    return {
      kind: d.kind, unit: d.unit, length: numOrNull(d.length) ?? 0, capDays: d.kind === 'capped' ? numOrNull(d.capDays) : null, capAnchor: d.capAnchor,
      fixedMonth: fixed ? numOrNull(d.fixedMonth) : null, fixedDay: fixed ? numOrNull(d.fixedDay) : null, fixedYearOffset: fixed ? (numOrNull(d.fixedYearOffset) ?? 0) : 0,
      startDayCounts: d.startDayCounts, endInclusive: d.endInclusive, roll: d.roll, citation: d.citation.trim() || null, effectiveFrom: d.effectiveFrom || null,
      warnLeadDays: parseWarnDays(d.warn), escalationRoleId: this.template()?.current.escalationRoleId ?? null, extensionMaxCount: numOrNull(d.extensionMaxCount) ?? 0,
      extensionCapDays: numOrNull(d.extensionCapDays),
      warnLeadHours: parseWarnDays(d.warnHours), escalationHours: parseWarnDays(d.escalationHours), pauseAllowed: d.pauseAllowed,
      pauseReasonRequired: d.pauseReasonRequired, pauseEventCode: d.pauseEventCode.trim() || null, resumeEventCode: d.resumeEventCode.trim() || null,
      pauseExtendsCap: d.pauseExtendsCap, minWaitLength: numOrNull(d.minWaitLength), minWaitUnit: numOrNull(d.minWaitLength) === null ? null : d.minWaitUnit,
      earlyClose: numOrNull(d.minWaitLength) === null ? null : d.earlyClose || null,
    };
  }

  /** The start event filter as JSON (an object), null when empty, undefined when unreadable. */
  private filterOf(): unknown {
    const t = this.draft().startEventFilter.trim();
    if (!t) return null;
    try {
      const v = JSON.parse(t);
      return v && typeof v === 'object' && !Array.isArray(v) ? v : undefined;
    } catch {
      return undefined;
    }
  }

  /** The form's own checks (the server checks everything again). */
  private validate(): Record<string, string> {
    const d = this.draft();
    const e: Record<string, string> = {};
    if (this.isNew() && !d.code.trim()) e['code'] = this.s.codeRequired;
    if (this.isNew() && !d.name.trim()) e['name'] = this.s.nameRequired;
    const len = numOrNull(d.length);
    if (len === null || len < 1) e['length'] = this.s.lengthRequired;
    if (this.isNew() && this.filterOf() === undefined) e['startEventFilter'] = this.r9.filterInvalid;
    for (const [k, v] of [['warnLeadHours', d.warnHours], ['escalationHours', d.escalationHours]] as const) {
      if (v.trim() && !/^\s*\d+(\s*[,\s]\s*\d+)*\s*$/.test(v)) e[k] = this.r9.numbersInvalid;
    }
    return e;
  }

  private showErrors(e: Record<string, string>): void {
    this.errors.set(e);
    const n = Object.keys(e).length;
    this.failure.set(n ? (n === 1 ? this.s.fixOne : fmt(this.s.fix, { count: n })) : null);
    const first = Object.keys(FIELD_IDS).find((k) => e[k]);
    if (first) setTimeout(() => document.getElementById(FIELD_IDS[first])?.focus());
  }

  submit(): void {
    if (this.busy() || this.lockReason()) return;
    const e = this.validate();
    this.showErrors(e);
    if (Object.keys(e).length) return;
    if (this.isNew()) {
      void this.create();
      return;
    }
    this.reason.set('');
    this.reasonError.set(null);
    this.dialog.set('version');
  }

  private async create(): Promise<void> {
    const d = this.draft();
    this.busy.set(true);
    try {
      const t = await this.api.post<ClockTemplateView>('/clocks/templates', {
        id: this.newId, code: d.code.trim(), name: d.name.trim(), regulated: d.regulated, startEventCode: d.startEventCode.trim() || null,
        nextTemplateId: d.nextTemplateId || null, version: this.versionInput(), reason: null,
        startEventFilter: this.filterOf() ?? null, repeatEventPolicy: d.repeatEventPolicy || null,
      });
      this.dirty.clear(CLK_TEMPLATE_FORM);
      this.toast.show(fmt(this.s.saved, { name: t.name }));
      void this.router.navigate(['/clocks/templates', t.id]);
    } catch (x) {
      this.refused(x);
    } finally {
      this.busy.set(false);
    }
  }

  private refused(x: unknown): void {
    if (!(x instanceof ApiError)) throw x;
    const fe = fieldErrorsOf(x);
    const mapped: Record<string, string> = {};
    for (const [k, v] of Object.entries(fe)) if (FIELD_IDS[k]) mapped[k] = v;
    if (Object.keys(mapped).length) {
      this.showErrors(mapped);
      return;
    }
    this.errors.set({});
    this.failure.set(`${this.s.notSaved}. ${x.problem?.detail ?? Object.values(fe)[0] ?? ''}`.trim());
    setTimeout(() => document.getElementById('ct-fail')?.focus());
  }

  async publish(): Promise<void> {
    const t = this.template();
    if (!t || this.busy()) return;
    const reason = this.reason().trim();
    if (!reason) {
      this.reasonError.set(this.c.reasonRequired);
      return;
    }
    this.busy.set(true);
    try {
      const res = await this.api.post<ClockTemplateView>(`/clocks/templates/${t.id}/versions`, { version: this.versionInput(), reason, rowVersion: t.rowVersion });
      this.closeDialog();
      this.template.set(res);
      this.draft.set(draftOf(res));
      this.errors.set({});
      this.failure.set(null);
      this.dirty.clear(CLK_TEMPLATE_FORM);
      this.toast.show(fmt(this.s.versioned, { name: res.name, version: res.current.version }));
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      const fe = fieldErrorsOf(x);
      if (fe['reason']) {
        this.reasonError.set(fe['reason']);
        return;
      }
      this.closeDialog();
      this.refused(x);
    } finally {
      this.busy.set(false);
    }
  }

  openRetire(): void {
    if (this.lockReason()) return;
    this.reason.set('');
    this.reasonError.set(null);
    this.dialog.set('retire');
  }

  async retire(): Promise<void> {
    const t = this.template();
    if (!t || this.busy()) return;
    const reason = this.reason().trim();
    if (!reason) {
      this.reasonError.set(this.c.reasonRequired);
      return;
    }
    this.busy.set(true);
    try {
      const res = await this.api.post<ClockTemplateView>(`/clocks/templates/${t.id}/retire`, { reason, rowVersion: t.rowVersion });
      this.closeDialog();
      this.template.set(res);
      this.toast.show(fmt(this.s.retiredDone, { name: res.name }));
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      const fe = fieldErrorsOf(x);
      if (fe['reason']) {
        this.reasonError.set(fe['reason']);
        return;
      }
      this.closeDialog();
      this.refused(x);
    } finally {
      this.busy.set(false);
    }
  }

  closeDialog(): void {
    const which = this.dialog();
    if (which) this.dirty.clear(which === 'version' ? CLK_TEMPLATE_VERSION_FORM : CLK_TEMPLATE_RETIRE_FORM);
    this.dialog.set(null);
    this.reasonError.set(null);
  }

  /** PEN-01-AC12: runs the unsaved rule on the server (POST /clocks/templates/try); nothing is saved. */
  async tryIt(): Promise<void> {
    if (this.trying() || !this.canAdminister) return;
    const e: Record<string, string> = {};
    if (!this.trySite()) e['siteId'] = this.t.siteRequired;
    const hours = this.draft().unit === 'hours';
    const zone = this.sites().find((x) => x.id === this.trySite())?.timeZone ?? 'UTC';
    const startAt = hours ? siteInstant(this.tryStartAt(), zone) : null;
    if (hours && !startAt) e['startAt'] = this.r9t.startAtRequired;
    if (!hours && !this.tryStart()) e['startLocalDate'] = this.t.startRequired;
    const second = this.draft().capAnchor === 'second_input';
    if (second && !this.trySecond()) e['secondInputLocalDate'] = this.t.secondRequired;
    this.tryErrors.set(e);
    this.tryFailure.set(null);
    if (Object.keys(e).length) return;
    this.trying.set(true);
    this.result.set(null);
    try {
      const r = await this.api.post<TryClockResult>('/clocks/templates/try', {
        version: this.versionInput(), siteId: this.trySite(), startLocalDate: hours ? this.tryStartAt().slice(0, 10) : this.tryStart(),
        secondInputLocalDate: second ? this.trySecond() : null, startAt,
      });
      this.result.set(r);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      const fe = fieldErrorsOf(x);
      const te: Record<string, string> = {};
      const fields: Record<string, string> = {};
      for (const [k, v] of Object.entries(fe)) {
        if (TRY_FIELDS[k]) te[k] = v;
        else if (FIELD_IDS[k]) fields[k] = v;
      }
      this.tryErrors.set(te);
      if (Object.keys(fields).length) this.showErrors(fields);
      if (!Object.keys(te).length && !Object.keys(fields).length) this.tryFailure.set(`${this.t.failed}. ${x.problem?.detail ?? ''}`.trim());
    } finally {
      this.trying.set(false);
    }
  }

  cancel(): void {
    this.dirty.clear(CLK_TEMPLATE_FORM);
    void this.router.navigate(['/clocks/templates']);
  }
}
