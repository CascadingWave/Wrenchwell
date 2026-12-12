import { ChangeDetectionStrategy, ChangeDetectorRef, Component, OnDestroy, OnInit, computed, inject, signal } from '@angular/core';
import { Title } from '@angular/platform-browser';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { DirtyTracker } from '../../shell/dirty';
import { Toast } from '../../shell/toast';
import { StateBanner } from '../../shell/ui';
import { uuidv7 } from '../work-orders/client-id';
import { PM_FORM, PM_TRIGGER_FORM } from './form-keys';
import { SiteOption, sitesOf } from './models';
import {
  CalendarTrigger, METER_COUNT_FROM, PM_EVENT_CODES, PM_EXCLUSION_ROLLS, PM_KINDS, PM_UNITS, PmPreviewResult, PmScheduleInput, PmScheduleSummary, PmScheduleView,
  PmTargetInput, attributeName, numOrNull, problemErrors, refusalOf, targetText, triggerAnchorText, triggerRuleText,
} from './pm-models';
import { pm } from './strings';
import { pmR9 } from '../../core/strings/pm-r9';
import { completesBody, completesRefusal } from '../parts/cal-r6';
import { cal6 } from '../parts/cal-r6-strings';
import { PartPick } from '../parts/part-pick';
import { PickedPart } from '../parts/parts-r2-models';

interface Option { id: string; label: string }
interface LookupsAnswer {
  types?: { valueId: string; label: string }[];
  priorities?: { valueId: string; label: string }[];
  sites?: { id: string; name: string }[];
  locations?: { id: string; siteId: string; name: string; path: string }[];
  workOrderTemplates?: { id: string; name: string }[] | null;
}

interface TargetRow extends PmTargetInput { key: string; label: string }
interface TriggerRow { key: string; id: string | null; kind: string; calendar: CalendarTrigger | null; params: Record<string, unknown> | null; active: boolean }
/** R4b: a part line on the form (K60); id null = new. */
interface PartRow { key: string; id: string | null; itemCode: string; description: string; quantity: string; unit: string; partId: string | null; picking?: boolean }
/** R4b: a meter of a target asset (GET /assets/{assetId}/meters, K63). */
interface MeterChoice { id: string; name: string; unitCode: string; unitLabel: string; assetId: string; assetLabel: string }
interface AssetMetersAnswer {
  assetId: string; assetLabel?: string | null;
  meters?: { id: string; name: string; unitCode?: string | null; unitLabel?: string | null; status?: string | null }[];
}

interface Draft {
  name: string; description: string; kind: string; workOrderTypeId: string; priorityId: string; checklistTemplateId: string; workOrderTemplateId: string;
  procedureRevision: string; estimatedHours: string; assigneeTeamId: string; leadTimeDays: string; autoApprove: string; consolidate: boolean; seasonMonths: number[];
  activeFrom: string; activeTo: string; regulated: boolean; hardMaxValue: string; hardMaxUnit: string; earliestAllowedValue: string; earliestAllowedUnit: string;
  sourceCitation: string; intervalEffectiveDate: string; hardMaxAction: string; earlyCompletionRule: string;
  parentPmScheduleId: string; exclusionRoll: string; keepRunning: boolean;
  regulatory: boolean; authority: string; requirementText: string; certificateRequired: boolean;
  basisKind: string; basisNote: string; // Run 12 R4 (SAF-05)
  completesCalibrationKind: string; // Run 15 R6 (FDA-25)
}

/**
 * The trigger editor (form pm-trigger): one trigger being added or edited. Calendar fields (R2b), meter fields (R4b: meter, interval,
 * count from, lead value, suppress while open) and the event code (R4b: the allow-list only).
 */
interface Editor {
  index: number | null; kind: string; every: string; unit: string; mode: string; anchor: string; weekdays: number[]; nth: string; nthDay: string; windowMin: string;
  windowMax: string; meterId: string; intervalValue: string; countFrom: string; leadValue: string; suppress: boolean; eventCode: string;
}

const EMPTY: Draft = {
  name: '', description: '', kind: 'maintenance', workOrderTypeId: '', priorityId: '', checklistTemplateId: '', workOrderTemplateId: '', procedureRevision: '',
  estimatedHours: '', assigneeTeamId: '', leadTimeDays: '', autoApprove: 'follow_type', consolidate: false, seasonMonths: [], activeFrom: '', activeTo: '',
  regulated: false, hardMaxValue: '', hardMaxUnit: 'months', earliestAllowedValue: '', earliestAllowedUnit: 'days', sourceCitation: '', intervalEffectiveDate: '',
  hardMaxAction: 'block', earlyCompletionRule: '', parentPmScheduleId: '', exclusionRoll: 'forward', keepRunning: false,
  regulatory: false, authority: '', requirementText: '', certificateRequired: false, basisKind: '', basisNote: '', completesCalibrationKind: '',
};

/** The form field id of each server field (422 errors are shown at their field). */
const FIELD_IDS: Record<string, string> = {
  name: 'pf-name', description: 'pf-desc', kind: 'pf-kind', workOrderTypeId: 'pf-type', priorityId: 'pf-pri', checklistTemplateId: 'pf-jp', workOrderTemplateId: 'pf-wot',
  procedureRevision: 'pf-rev', estimatedHours: 'pf-hours', assigneeTeamId: 'pf-team', leadTimeDays: 'pf-lead', autoApprove: 'pf-auto', openOrderPolicy: 'pf-cons',
  seasonMonths: 'pf-season-0', activeFrom: 'pf-from', activeTo: 'pf-to', regulated: 'pf-reg', hardMaxValue: 'pf-hm', hardMaxUnit: 'pf-hmu',
  earliestAllowedValue: 'pf-ea', earliestAllowedUnit: 'pf-eau', sourceCitation: 'pf-cit', intervalEffectiveDate: 'pf-eff', hardMaxAction: 'pf-hma',
  earlyCompletionRule: 'pf-early', regulatory: 'pf-regy', authority: 'pf-auth', requirementText: 'pf-reqt', certificateRequired: 'pf-cert', targets: 'pf-asset-q', triggers: 'pf-add-trigger', parentPmScheduleId: 'pf-parent', exclusionRoll: 'pf-roll', keepRunningWhenOutOfService: 'pf-keep',
  partLines: 'pf-parts-add', basisKind: 'pf-basis', basisNote: 'pf-basis-note', // Run 12 R4 (SAF-05)
  completesCalibrationKind: 'pf-cal', // Run 15 R6 (FDA-25)
};
const EDITOR_IDS: Record<string, string> = {
  intervalN: 'pt-every', intervalUnit: 'pt-unit', mode: 'pt-mode-0', anchorDate: 'pt-first', weekdays: 'pt-wd-0', nthWeekday: 'pt-nth', nthWeekdayDay: 'pt-nthday',
  windowMinDays: 'pt-wmin', windowMaxDays: 'pt-wmax', meterId: 'pt-meter', intervalValue: 'pt-mint', leadValue: 'pt-lead', eventCode: 'pt-event',
};
const NEW_EDITOR: Omit<Editor, 'index'> = {
  kind: 'calendar', every: '', unit: 'months', mode: 'fixed', anchor: '', weekdays: [], nth: '', nthDay: '1', windowMin: '', windowMax: '', meterId: '',
  intervalValue: '', countFrom: 'actual_reading', leadValue: '', suppress: true, eventCode: '',
};
const str = (v: unknown) => (v === null || v === undefined ? '' : String(v));

let keySeq = 0;
const nextKey = () => `k${++keySeq}`;

function draftOf(v: PmScheduleView): Draft {
  const s = (n: number | null | undefined) => (n === null || n === undefined ? '' : String(n));
  return {
    name: v.name, description: v.description ?? '', kind: v.kind, workOrderTypeId: v.workOrderTypeId ?? '', priorityId: v.priorityId ?? '',
    checklistTemplateId: v.checklistTemplateId ?? '', workOrderTemplateId: v.workOrderTemplateId ?? '', procedureRevision: v.procedureRevision ?? '',
    estimatedHours: s(v.estimatedHours), assigneeTeamId: v.assigneeTeamId ?? '', leadTimeDays: s(v.leadTimeDays), autoApprove: v.autoApprove || 'follow_type',
    consolidate: v.openOrderPolicy === 'consolidate', seasonMonths: [...(v.seasonMonths ?? [])], activeFrom: v.activeFrom ?? '', activeTo: v.activeTo ?? '',
    regulated: v.regulated, hardMaxValue: s(v.hardMaxValue), hardMaxUnit: v.hardMaxUnit ?? 'months', earliestAllowedValue: s(v.earliestAllowedValue),
    earliestAllowedUnit: v.earliestAllowedUnit ?? 'days', sourceCitation: v.sourceCitation ?? '', intervalEffectiveDate: v.intervalEffectiveDate ?? '',
    hardMaxAction: v.hardMaxAction || 'block', earlyCompletionRule: v.earlyCompletionRule ?? '', parentPmScheduleId: v.parentPmScheduleId ?? '',
    exclusionRoll: v.exclusionRoll || 'forward', keepRunning: v.keepRunningWhenOutOfService ?? false,
    regulatory: v.regulatory ?? false, authority: v.authority ?? '', requirementText: v.requirementText ?? '', certificateRequired: v.certificateRequired ?? false,
    basisKind: v.basisKind ?? '', basisNote: v.basisNote ?? '', completesCalibrationKind: v.completesCalibrationKind ?? '',
  };
}

/**
 * scr-pm-form (/scheduling/pm/new and /scheduling/pm/:id/edit; PMS-01, 02, 03, 07, 13, 15; Developer finding F33). One form keyed
 * pm-form: Definition, Targets (specific assets through the asset search, an asset class at a site, or a location), Triggers (a table of
 * the active triggers with Edit and Remove; Remove is disabled with the reason while one active trigger remains; the trigger editor is
 * the form pm-trigger with the server's live "Next 6 due dates" preview in the site zone, spec 5.1), Generation, Season, Job plan and
 * Regulated attributes (the binding spec 4.1 fields inside the mockup's regulated block: maximum interval value and unit, earliest
 * allowed, regulation reference, interval effective date, hard-maximum action, early completion rule). A new PM is saved with "Save as
 * Draft" (POST, a UUIDv7 id); an existing one with "Save changes" (PUT with the row version). For an active or suspended regulated PM the
 * server's allowedTransitions offers "Propose change"; a normal save the server refuses with 409 pm_proposal_required switches the form
 * to propose mode, names the attributes, and needs a reason before it posts the proposal. Every 422 message is shown at its field. The
 * browser computes no date: the preview and the instances come from the server.
 * Run 4 R4b (PMS-04, PMS-05, PMS-08, PMS-17, PLN-08; K52, K57-K60, K63): the trigger editor asks the trigger kind (Calendar / Meter /
 * Event); a meter trigger asks the meter (the meters of the asset targets), interval, count from, lead value and "do not generate while an
 * order is open" (on by default), an event trigger the event from the fixed allow-list (no free text). Generation adds the parent PM
 * (other non-regulated PMs, never itself) and the exclusion roll (forward by default); the "Parts" section lists the part lines (add,
 * remove, item code, description, quantity, unit). The mockup draws none of these fields; per F30-F35 they sit in the nearest section.
 */
@Component({
  selector: 'ww-pm-form',
  imports: [RouterLink, StateBanner, PartPick],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`
    .pf-all{border:0;padding:0;margin:0;min-width:0;display:grid;gap:var(--ww-s4)}
    .pf-grid{display:grid;gap:var(--ww-s3)}
    .pf-months{display:grid;grid-template-columns:repeat(auto-fill,minmax(84px,1fr));gap:0 var(--ww-s3)}
    .pf-editor{border:1px dashed var(--ww-control-border);border-radius:var(--ww-r1);padding:var(--ww-s3);display:grid;gap:var(--ww-s3)}
    .pf-preview ol{margin:var(--ww-s2) 0;padding-left:1.25rem}
    .pf-chip button{border:0;background:none;cursor:pointer;min-width:24px;min-height:24px;font-size:1rem}
    .pf-part{display:grid;gap:var(--ww-s2) var(--ww-s3);grid-template-columns:repeat(auto-fill,minmax(min(100%,10rem),1fr));align-items:end;
      border:1px solid var(--ww-border);border-radius:var(--ww-r1);padding:var(--ww-s3)}
    @media (max-width:480px){.ww-formfoot{flex-direction:column;align-items:stretch}}
  `],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li>{{ c.crumb }}</li><li><a routerLink="/scheduling/pm">{{ c.list }}</a></li>
      @if (view(); as v) { <li><a [routerLink]="['/scheduling/pm', v.id]">{{ v.number }}</a></li> }
      <li aria-current="page">{{ isNew() ? s.newCrumb : s.title }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ view() ? s.title + ' ' + view()!.number : s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div></div>
    @if (loadError(); as e) {
      @if (e.kind === 'denied') {
        <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
          <div><h2>{{ s.deniedTitle }}</h2><p>{{ s.deniedBody }}</p></div></div>
      } @else if (e.kind === 'not-found') { <div class="ww-empty"><h2>{{ c.notFound }}</h2></div> }
      @else { <ww-state [error]="e" [what]="s.what" (retry)="load()" /> }
    } @else if (ready()) {
      @let d = draft();
      @let e = errors();
      @if (failure(); as f) {
        <div class="ww-banner ww-banner--error" role="alert" id="pf-fail" tabindex="-1"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
          <div><h2>{{ f }}</h2>@for (m of otherErrors(); track $index) { <p>{{ m }}</p> }</div></div>
      }
      @if (proposeMode()) {
        <div class="ww-banner ww-banner--hold" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9650;</span>
          <div><h2>{{ s.proposeTitle }}</h2><p>{{ s.proposeBody }}</p>@if (named(); as n) { <p>{{ n }}</p> }</div></div>
      }
      <form class="ww-form" [attr.data-ww-form]="k.PM_FORM" [attr.aria-label]="s.formLabel" (submit)="$event.preventDefault(); submit()" novalidate>
        <fieldset class="pf-all" [disabled]="!!lockReason()">
          <fieldset class="ww-fieldset"><legend>{{ s.definition }}</legend><div class="pf-grid">
            <div class="ww-field" [class.is-invalid]="e['name']"><label for="pf-name">{{ s.name }} <span class="ww-req">{{ c.req }}</span></label>
              <input class="ww-input" id="pf-name" type="text" maxlength="200" [value]="d.name" (input)="set('name', $any($event.target).value)"
                [attr.aria-invalid]="e['name'] ? 'true' : null" aria-describedby="pf-name-e" />
              @if (e['name']) { <span class="ww-error" id="pf-name-e">{{ e['name'] }}</span> }</div>
            <div class="ww-field" [class.is-invalid]="e['description']"><label for="pf-desc">{{ s.description }} <span class="ww-req">{{ c.opt }}</span></label>
              <textarea class="ww-textarea" id="pf-desc" rows="3" maxlength="2000" [value]="d.description" (input)="set('description', $any($event.target).value)"
                [attr.aria-invalid]="e['description'] ? 'true' : null" aria-describedby="pf-desc-e"></textarea>
              @if (e['description']) { <span class="ww-error" id="pf-desc-e">{{ e['description'] }}</span> }</div>
            <div class="ww-field" [class.is-invalid]="e['kind']"><label for="pf-kind">{{ s.kind }} <span class="ww-req">{{ c.req }}</span></label>
              <select class="ww-select" id="pf-kind" (change)="set('kind', $any($event.target).value)" [attr.aria-invalid]="e['kind'] ? 'true' : null" aria-describedby="pf-kind-e">
                @for (x of kinds; track x) { <option [value]="x" [selected]="x === d.kind">{{ kindText(x) }}</option> }
              </select>
              @if (e['kind']) { <span class="ww-error" id="pf-kind-e">{{ e['kind'] }}</span> }</div>
            <div class="ww-field" [class.is-invalid]="e['priorityId']"><label for="pf-pri">{{ s.priority }} <span class="ww-req">{{ c.req }}</span></label>
              <select class="ww-select" id="pf-pri" (change)="set('priorityId', $any($event.target).value)" [attr.aria-invalid]="e['priorityId'] ? 'true' : null" aria-describedby="pf-pri-e">
                <option value="" [selected]="!d.priorityId">{{ s.choose }}</option>
                @for (x of priorities(); track x.id) { <option [value]="x.id" [selected]="x.id === d.priorityId">{{ x.label }}</option> }
              </select>
              @if (e['priorityId']) { <span class="ww-error" id="pf-pri-e">{{ e['priorityId'] }}</span> }</div>
            <div class="ww-field" [class.is-invalid]="e['workOrderTypeId']"><label for="pf-type">{{ s.type }} <span class="ww-req">{{ c.req }}</span></label>
              <select class="ww-select" id="pf-type" (change)="set('workOrderTypeId', $any($event.target).value)" [attr.aria-invalid]="e['workOrderTypeId'] ? 'true' : null"
                aria-describedby="pf-type-h pf-type-e">
                <option value="" [selected]="!d.workOrderTypeId">{{ s.choose }}</option>
                @for (x of types(); track x.id) { <option [value]="x.id" [selected]="x.id === d.workOrderTypeId">{{ x.label }}</option> }
              </select>
              <span class="ww-hint" id="pf-type-h">{{ s.typeHint }}</span>
              @if (e['workOrderTypeId']) { <span class="ww-error" id="pf-type-e">{{ e['workOrderTypeId'] }}</span> }</div>
          </div></fieldset>

          <fieldset class="ww-fieldset"><legend>{{ s.targets }}</legend><div class="pf-grid">
            @if (targets().length) {
              <ul class="ww-chip-set" style="list-style:none;margin:0;padding:0">@for (t of targets(); track t.key) {
                <li class="ww-chip ww-chip--neutral pf-chip">{{ t.label }}<button type="button" [attr.aria-label]="removeTargetName(t.label)" (click)="removeTarget(t.key)">&times;</button></li>
              }</ul>
            } @else { <p class="ww-muted">{{ s.noTargets }}</p> }
            @if (e['targets']) { <span class="ww-error" id="pf-targets-e" role="alert">{{ e['targets'] }}</span> }
            @if (targetMode() === 'asset') {
              <div class="ww-field"><label for="pf-asset-q">{{ s.addAsset }} <span class="ww-req">{{ c.opt }}</span></label>
                <input class="ww-input" type="search" id="pf-asset-q" [value]="assetQuery()" (input)="assetTyped($any($event.target).value)"
                  (keydown.enter)="$event.preventDefault(); searchAssets()" aria-describedby="pf-asset-h" [attr.aria-invalid]="e['targets'] ? 'true' : null" />
                <span class="ww-hint" id="pf-asset-h">{{ s.assetHint }}</span>
                <label class="ww-sr" for="pf-asset-sel">{{ s.results }}</label>
                <select class="ww-select" id="pf-asset-sel" (change)="pickAsset($any($event.target).value); $any($event.target).value = ''">
                  <option value="">{{ s.chooseAsset }}</option>
                  @for (r of assetResults(); track r.id) { <option [value]="r.id">{{ r.label }}</option> }
                </select>
                <span class="ww-hint" role="status" aria-live="polite">{{ assetMessage() }}</span></div>
            } @else if (targetMode() === 'asset_class') {
              <div class="ww-field"><label for="pf-class">{{ s.assetClass }}</label>
                <select class="ww-select" id="pf-class" (change)="classPick.set($any($event.target).value)">
                  <option value="">{{ s.choose }}</option>
                  @for (x of classes(); track x.id) { <option [value]="x.id" [selected]="x.id === classPick()">{{ x.label }}</option> }
                </select></div>
              <div class="ww-field"><label for="pf-class-site">{{ s.classSite }}</label>
                <select class="ww-select" id="pf-class-site" (change)="classSite.set($any($event.target).value)">
                  <option value="">{{ s.choose }}</option>
                  @for (x of sites(); track x.id) { <option [value]="x.id" [selected]="x.id === classSite()">{{ x.name }}</option> }
                </select></div>
              <div class="ww-actions"><button type="button" class="ww-btn" [disabled]="!classPick() || !classSite()" (click)="addClassTarget()">{{ s.addTarget }}</button></div>
            } @else {
              <div class="ww-field"><label for="pf-loc">{{ s.location }}</label>
                <select class="ww-select" id="pf-loc" (change)="locationPick.set($any($event.target).value)">
                  <option value="">{{ s.choose }}</option>
                  @for (x of locations(); track x.id) { <option [value]="x.id" [selected]="x.id === locationPick()">{{ x.path }}</option> }
                </select></div>
              <div class="ww-actions"><button type="button" class="ww-btn" [disabled]="!locationPick()" (click)="addLocationTarget()">{{ s.addTarget }}</button></div>
            }
            <fieldset class="ww-field" style="border:0;padding:0;margin:0"><legend>{{ s.targetBy }} <span class="ww-req">{{ c.req }}</span></legend>
              @for (m of targetModes; track m.id; let i = $index) {
                <div class="ww-radio"><input type="radio" name="pf-tgt" [id]="'pf-tgt-' + i" [checked]="targetMode() === m.id" (change)="targetMode.set(m.id)" />
                  <label [for]="'pf-tgt-' + i">{{ m.label }}</label></div>
              }
              <span class="ww-hint">{{ s.targetHint }}</span>
            </fieldset>
          </div></fieldset>

          <fieldset class="ww-fieldset"><legend>{{ s.triggers }}</legend><div class="pf-grid">
            @if (activeTriggers().length) {
              <div class="ww-tablewrap"><table class="ww-table"><caption class="ww-sr">{{ s.triggersCaption }}</caption>
                <thead><tr><th scope="col">{{ s.kindCol }}</th><th scope="col">{{ s.rule }}</th><th scope="col">{{ s.anchor }}</th><th scope="col">{{ s.actions }}</th></tr></thead>
                <tbody>@for (t of activeTriggers(); track t.key) {
                  <tr><td>{{ kindWord(t.kind) }}</td><td>{{ rule(t) }}</td><td>{{ anchor(t) }}</td>
                    <td><button class="ww-btn ww-btn-sm" type="button" (click)="editTrigger(t.key)">{{ s.edit }}</button>
                      <button class="ww-btn ww-btn-sm" type="button" [disabled]="activeTriggers().length < 2" [attr.aria-describedby]="activeTriggers().length < 2 ? 'pf-trig-why' : null"
                        (click)="removeTrigger(t.key)">{{ s.remove }}</button></td></tr>
                }</tbody></table></div>
              @if (activeTriggers().length < 2) { <span class="ww-btn-why" id="pf-trig-why">{{ s.removeWhy }}</span> }
            } @else { <p class="ww-muted">{{ s.noTriggers }}</p> }
            @if (e['triggers']) { <span class="ww-error" id="pf-triggers-e" role="alert">{{ e['triggers'] }}</span> }
            @if (editor(); as ed) {
              @let te = editorErrors();
              <form class="pf-editor" [attr.data-ww-form]="k.PM_TRIGGER_FORM" [attr.aria-label]="editorTitle(ed)"
                (submit)="$event.preventDefault(); $event.stopPropagation(); applyTrigger()" novalidate>
                <h3>{{ editorTitle(ed) }}</h3>
                <div class="ww-field"><label for="pt-kind">{{ mt.kind }} <span class="ww-req">{{ c.req }}</span></label>
                  <select class="ww-select" id="pt-kind" [disabled]="ed.index !== null" (change)="setKind($any($event.target).value)">
                    @for (x of triggerKinds; track x) { <option [value]="x" [selected]="x === ed.kind">{{ kindWord(x) }}</option> }
                  </select></div>
                @if (ed.kind === 'meter') {
                  <div class="ww-field" [class.is-invalid]="te['meterId']"><label for="pt-meter">{{ mt.meter }} <span class="ww-req">{{ c.req }}</span></label>
                    <select class="ww-select" id="pt-meter" (change)="edit('meterId', $any($event.target).value)" [attr.aria-invalid]="te['meterId'] ? 'true' : null"
                      aria-describedby="pt-meter-h pt-meter-e">
                      <option value="" [selected]="!ed.meterId">{{ mt.chooseMeter }}</option>
                      @for (m of meterChoices(); track m.id) { <option [value]="m.id" [selected]="m.id === ed.meterId">{{ meterOption(m) }}</option> }
                    </select>
                    <span class="ww-hint" id="pt-meter-h">{{ metersLoading() ? mt.loadingMeters : (meterChoices().length ? mt.meterHint : mt.noMeters) }}</span>
                    @if (te['meterId']) { <span class="ww-error" id="pt-meter-e">{{ te['meterId'] }}</span> }</div>
                  <div class="ww-field" [class.is-invalid]="te['intervalValue']"><label for="pt-mint">{{ mt.interval }} <span class="ww-req">{{ c.req }}</span></label>
                    <input class="ww-input" id="pt-mint" type="number" min="0" step="any" [value]="ed.intervalValue" (input)="edit('intervalValue', $any($event.target).value)"
                      [attr.aria-invalid]="te['intervalValue'] ? 'true' : null" aria-describedby="pt-mint-h pt-mint-e" />
                    <span class="ww-hint" id="pt-mint-h">{{ mt.intervalHint }}</span>
                    @if (te['intervalValue']) { <span class="ww-error" id="pt-mint-e">{{ te['intervalValue'] }}</span> }</div>
                  <div class="ww-field" [class.is-invalid]="te['countFrom']"><label for="pt-count">{{ mt.countFrom }} <span class="ww-req">{{ c.req }}</span></label>
                    <select class="ww-select" id="pt-count" (change)="edit('countFrom', $any($event.target).value)" [attr.aria-invalid]="te['countFrom'] ? 'true' : null">
                      @for (x of countFroms; track x) { <option [value]="x" [selected]="x === ed.countFrom">{{ countText(x) }}</option> }
                    </select>
                    @if (te['countFrom']) { <span class="ww-error">{{ te['countFrom'] }}</span> }</div>
                  <div class="ww-field" [class.is-invalid]="te['leadValue']"><label for="pt-lead">{{ mt.lead }} <span class="ww-req">{{ c.opt }}</span></label>
                    <input class="ww-input" id="pt-lead" type="number" min="0" step="any" [value]="ed.leadValue" (input)="edit('leadValue', $any($event.target).value)"
                      [attr.aria-invalid]="te['leadValue'] ? 'true' : null" aria-describedby="pt-lead-h pt-lead-e" />
                    <span class="ww-hint" id="pt-lead-h">{{ mt.leadHint }}</span>
                    @if (te['leadValue']) { <span class="ww-error" id="pt-lead-e">{{ te['leadValue'] }}</span> }</div>
                  <div class="ww-field"><div class="ww-check">
                    <input type="checkbox" id="pt-sup" [checked]="ed.suppress" (change)="edit('suppress', $any($event.target).checked)" aria-describedby="pt-sup-h" />
                    <label for="pt-sup">{{ mt.suppress }}</label></div>
                    <span class="ww-hint" id="pt-sup-h">{{ mt.suppressHint }}</span></div>
                } @else if (ed.kind === 'event') {
                  <div class="ww-field" [class.is-invalid]="te['eventCode']"><label for="pt-event">{{ mt.event }} <span class="ww-req">{{ c.req }}</span></label>
                    <select class="ww-select" id="pt-event" (change)="edit('eventCode', $any($event.target).value)" [attr.aria-invalid]="te['eventCode'] ? 'true' : null"
                      aria-describedby="pt-event-h pt-event-e">
                      <option value="" [selected]="!ed.eventCode">{{ mt.chooseEvent }}</option>
                      @for (x of eventCodes; track x) { <option [value]="x" [selected]="x === ed.eventCode">{{ eventText(x) }}</option> }
                    </select>
                    <span class="ww-hint" id="pt-event-h">{{ mt.eventHint }}</span>
                    @if (te['eventCode']) { <span class="ww-error" id="pt-event-e">{{ te['eventCode'] }}</span> }</div>
                } @else {
                <div class="ww-field"><label for="pt-site">{{ t.site }}</label>
                  <select class="ww-select" id="pt-site" (change)="previewSite.set($any($event.target).value); schedulePreview()">
                    <option value="" [selected]="!previewSite()">{{ t.chooseSite }}</option>
                    @for (x of sites(); track x.id) { <option [value]="x.id" [selected]="x.id === previewSite()">{{ x.name }}</option> }
                  </select></div>
                <div class="ww-field" [class.is-invalid]="te['intervalN']"><label for="pt-every">{{ t.everyLabel }} <span class="ww-req">{{ c.req }}</span></label>
                  <input class="ww-input" id="pt-every" type="number" min="1" step="1" [value]="ed.every" (input)="edit('every', $any($event.target).value)"
                    [attr.aria-invalid]="te['intervalN'] ? 'true' : null" aria-describedby="pt-every-h pt-every-e" />
                  <span class="ww-hint" id="pt-every-h">{{ t.everyHint }}</span>
                  @if (te['intervalN']) { <span class="ww-error" id="pt-every-e">{{ te['intervalN'] }}</span> }</div>
                <div class="ww-field" [class.is-invalid]="te['intervalUnit']"><label for="pt-unit">{{ t.unit }} <span class="ww-req">{{ c.req }}</span></label>
                  <select class="ww-select" id="pt-unit" (change)="edit('unit', $any($event.target).value)" [attr.aria-invalid]="te['intervalUnit'] ? 'true' : null" aria-describedby="pt-unit-e">
                    @for (u of units; track u) { <option [value]="u" [selected]="u === ed.unit">{{ unitName(u) }}</option> }
                  </select>
                  @if (te['intervalUnit']) { <span class="ww-error" id="pt-unit-e">{{ te['intervalUnit'] }}</span> }</div>
                <fieldset class="ww-field" style="border:0;padding:0;margin:0"><legend>{{ t.calc }} <span class="ww-req">{{ c.req }}</span></legend>
                  <div class="ww-radio"><input type="radio" name="pt-mode" id="pt-mode-0" [checked]="ed.mode === 'floating'" (change)="edit('mode', 'floating')" />
                    <label for="pt-mode-0">{{ t.floating }}</label></div>
                  <div class="ww-radio"><input type="radio" name="pt-mode" id="pt-mode-1" [checked]="ed.mode === 'fixed'" (change)="edit('mode', 'fixed')" />
                    <label for="pt-mode-1">{{ t.fixed }}</label></div>
                  @if (te['mode']) { <span class="ww-error">{{ te['mode'] }}</span> }
                </fieldset>
                <div class="ww-field" [class.is-invalid]="te['anchorDate']"><label for="pt-first">{{ firstLabel() }} <span class="ww-req">{{ ed.mode === 'fixed' ? c.req : c.opt }}</span></label>
                  <input class="ww-input" id="pt-first" type="date" [value]="ed.anchor" (input)="edit('anchor', $any($event.target).value)"
                    [attr.aria-invalid]="te['anchorDate'] ? 'true' : null" aria-describedby="pt-first-h pt-first-e" />
                  <span class="ww-hint" id="pt-first-h">{{ t.firstHint }}</span>
                  @if (te['anchorDate']) { <span class="ww-error" id="pt-first-e">{{ te['anchorDate'] }}</span> }</div>
                @if (ed.mode === 'fixed' && ed.unit === 'weeks') {
                  <fieldset class="ww-field" style="border:0;padding:0;margin:0"><legend>{{ t.weekdays }} <span class="ww-req">{{ c.opt }}</span></legend>
                    <div class="pf-months">@for (w of weekdays; track $index; let i = $index) {
                      <div class="ww-check"><input type="checkbox" [id]="'pt-wd-' + i" [checked]="ed.weekdays.includes(i)" (change)="toggleWeekday(i, $any($event.target).checked)" />
                        <label [for]="'pt-wd-' + i">{{ w }}</label></div>
                    }</div>
                    @if (te['weekdays']) { <span class="ww-error">{{ te['weekdays'] }}</span> }
                  </fieldset>
                }
                @if (ed.mode === 'fixed' && ed.unit === 'months') {
                  <div class="ww-field" [class.is-invalid]="te['nthWeekday']"><label for="pt-nth">{{ t.nth }} <span class="ww-req">{{ c.opt }}</span></label>
                    <select class="ww-select" id="pt-nth" (change)="edit('nth', $any($event.target).value)" [attr.aria-invalid]="te['nthWeekday'] ? 'true' : null">
                      <option value="" [selected]="!ed.nth">{{ t.nthNone }}</option>
                      @for (n of nthKeys; track n) { <option [value]="n" [selected]="n === ed.nth">{{ nthName(n) }}</option> }
                    </select>
                    @if (te['nthWeekday']) { <span class="ww-error">{{ te['nthWeekday'] }}</span> }</div>
                  @if (ed.nth) {
                    <div class="ww-field" [class.is-invalid]="te['nthWeekdayDay']"><label for="pt-nthday">{{ t.nthDay }} <span class="ww-req">{{ c.req }}</span></label>
                      <select class="ww-select" id="pt-nthday" (change)="edit('nthDay', $any($event.target).value)" [attr.aria-invalid]="te['nthWeekdayDay'] ? 'true' : null">
                        @for (w of weekdays; track $index; let i = $index) { <option [value]="'' + i" [selected]="'' + i === ed.nthDay">{{ w }}</option> }
                      </select>
                      @if (te['nthWeekdayDay']) { <span class="ww-error">{{ te['nthWeekdayDay'] }}</span> }</div>
                  }
                }
                @if (ed.mode === 'floating') {
                  <div class="ww-field" [class.is-invalid]="te['windowMinDays']"><label for="pt-wmin">{{ t.windowMin }} <span class="ww-req">{{ c.opt }}</span></label>
                    <input class="ww-input" id="pt-wmin" type="number" min="0" step="1" [value]="ed.windowMin" (input)="edit('windowMin', $any($event.target).value)"
                      [attr.aria-invalid]="te['windowMinDays'] ? 'true' : null" />
                    @if (te['windowMinDays']) { <span class="ww-error">{{ te['windowMinDays'] }}</span> }</div>
                  <div class="ww-field" [class.is-invalid]="te['windowMaxDays']"><label for="pt-wmax">{{ t.windowMax }} <span class="ww-req">{{ c.opt }}</span></label>
                    <input class="ww-input" id="pt-wmax" type="number" min="0" step="1" [value]="ed.windowMax" (input)="edit('windowMax', $any($event.target).value)"
                      [attr.aria-invalid]="te['windowMaxDays'] ? 'true' : null" />
                    @if (te['windowMaxDays']) { <span class="ww-error">{{ te['windowMaxDays'] }}</span> }</div>
                }
                <div class="pf-preview" aria-live="polite"><h4>{{ t.preview }}</h4>
                  @if (!previewSite()) { <p class="ww-hint">{{ t.previewSite }}</p> }
                  @else if (previewing()) { <p class="ww-loading">{{ t.previewing }}</p> }
                  @else if (previewError(); as pe) { <p class="ww-error">{{ pe }}</p> }
                  @else if (preview(); as p) {
                    <ol>@for (x of p.dues; track $index) {
                      <li>{{ x.effectiveDue }} {{ p.siteTimeZone }}@if (x.latestAllowed) { {{ ', ' + latestText(x.latestAllowed) }} }@if (x.seasonDeferred) { {{ ', ' + t.seasonMoved }} }</li>
                    }</ol>
                    <p class="ww-hint">{{ t.previewHint }}</p>
                  }
                </div>
                }
                <div class="ww-actions">
                  <button type="button" class="ww-btn" (click)="applyTrigger()">{{ t.apply }}</button>
                  <button type="button" class="ww-btn" (click)="closeEditor()">{{ c.cancel }}</button>
                </div>
              </form>
            } @else {
              <div class="ww-actions"><button type="button" class="ww-btn" id="pf-add-trigger" (click)="addTrigger()">{{ s.addTrigger }}</button></div>
            }
            <p class="ww-hint">{{ s.triggersHint }}</p>
          </div></fieldset>

          <fieldset class="ww-fieldset"><legend>{{ s.generation }}</legend><div class="pf-grid">
            <div class="ww-field" [class.is-invalid]="e['leadTimeDays']"><label for="pf-lead">{{ s.lead }} <span class="ww-req">{{ c.opt }}</span></label>
              <input class="ww-input" id="pf-lead" type="number" min="0" step="1" [value]="d.leadTimeDays" (input)="set('leadTimeDays', $any($event.target).value)"
                [attr.aria-invalid]="e['leadTimeDays'] ? 'true' : null" aria-describedby="pf-lead-h pf-lead-e" />
              <span class="ww-hint" id="pf-lead-h">{{ s.leadHint }}</span>
              @if (e['leadTimeDays']) { <span class="ww-error" id="pf-lead-e">{{ e['leadTimeDays'] }}</span> }</div>
            <div class="ww-field" [class.is-invalid]="e['openOrderPolicy']"><div class="ww-check">
              <input type="checkbox" id="pf-cons" [checked]="d.consolidate" (change)="set('consolidate', $any($event.target).checked)"
                [attr.aria-invalid]="e['openOrderPolicy'] ? 'true' : null" aria-describedby="pf-cons-e" />
              <label for="pf-cons">{{ s.consolidate }}</label></div>
              @if (e['openOrderPolicy']) { <span class="ww-error" id="pf-cons-e">{{ e['openOrderPolicy'] }}</span> }</div>
            <div class="ww-field" [class.is-invalid]="e['keepRunningWhenOutOfService']"><div class="ww-check">
              <input type="checkbox" id="pf-keep" [checked]="d.keepRunning" [disabled]="d.regulated || d.regulatory" (change)="set('keepRunning', $any($event.target).checked)"
                [attr.aria-invalid]="e['keepRunningWhenOutOfService'] ? 'true' : null" aria-describedby="pf-keep-h pf-keep-e" />
              <label for="pf-keep">{{ r9.keepRunning }}</label></div>
              <span class="ww-hint" id="pf-keep-h">{{ d.regulated || d.regulatory ? r9.keepRunningRegulated : r9.keepRunningHelp }}</span>
              @if (e['keepRunningWhenOutOfService']) { <span class="ww-error" id="pf-keep-e">{{ e['keepRunningWhenOutOfService'] }}</span> }</div>
            <div class="ww-field" [class.is-invalid]="e['completesCalibrationKind']"><label for="pf-cal">{{ cal.completes }} <span class="ww-req">{{ c.opt }}</span></label>
              <select class="ww-select" id="pf-cal" (change)="set('completesCalibrationKind', $any($event.target).value)" [attr.aria-invalid]="e['completesCalibrationKind'] ? 'true' : null"
                aria-describedby="pf-cal-h pf-cal-e">
                <option value="" [selected]="!d.completesCalibrationKind">{{ cal.none }}</option>
                @for (k of calKinds; track k) { <option [value]="k" [selected]="d.completesCalibrationKind === k">{{ cal.kinds[k] }}</option> }
              </select>
              <span class="ww-hint" id="pf-cal-h">{{ cal.hint }}</span>
              @if (e['completesCalibrationKind']) { <span class="ww-error" id="pf-cal-e">{{ e['completesCalibrationKind'] }}</span> }</div>
            <div class="ww-field" [class.is-invalid]="e['parentPmScheduleId']"><label for="pf-parent">{{ r4.parent }} <span class="ww-req">{{ c.opt }}</span></label>
              <select class="ww-select" id="pf-parent" (change)="set('parentPmScheduleId', $any($event.target).value)" [attr.aria-invalid]="e['parentPmScheduleId'] ? 'true' : null"
                aria-describedby="pf-parent-h pf-parent-e">
                <option value="" [selected]="!d.parentPmScheduleId">{{ r4.noParent }}</option>
                @for (x of parentChoices(); track x.id) { <option [value]="x.id" [selected]="x.id === d.parentPmScheduleId">{{ x.label }}</option> }
              </select>
              <span class="ww-hint" id="pf-parent-h">{{ r4.parentHint }}</span>
              @if (e['parentPmScheduleId']) { <span class="ww-error" id="pf-parent-e">{{ e['parentPmScheduleId'] }}</span> }</div>
            <div class="ww-field" [class.is-invalid]="e['exclusionRoll']"><label for="pf-roll">{{ r4.roll }} <span class="ww-req">{{ c.req }}</span></label>
              <select class="ww-select" id="pf-roll" (change)="set('exclusionRoll', $any($event.target).value)" [attr.aria-invalid]="e['exclusionRoll'] ? 'true' : null"
                aria-describedby="pf-roll-e">
                @for (x of rolls; track x) { <option [value]="x" [selected]="x === d.exclusionRoll">{{ rollText(x) }}</option> }
              </select>
              @if (e['exclusionRoll']) { <span class="ww-error" id="pf-roll-e">{{ e['exclusionRoll'] }}</span> }</div>
            <div class="ww-field" [class.is-invalid]="e['autoApprove']"><label for="pf-auto">{{ s.autoApprove }} <span class="ww-req">{{ c.req }}</span></label>
              <select class="ww-select" id="pf-auto" (change)="set('autoApprove', $any($event.target).value)" [attr.aria-invalid]="e['autoApprove'] ? 'true' : null" aria-describedby="pf-auto-e">
                <option value="follow_type" [selected]="d.autoApprove === 'follow_type'">{{ s.followType }}</option>
                <option value="approve" [selected]="d.autoApprove === 'approve'">{{ s.approve }}</option>
              </select>
              @if (e['autoApprove']) { <span class="ww-error" id="pf-auto-e">{{ e['autoApprove'] }}</span> }</div>
            <div class="ww-field" [class.is-invalid]="e['estimatedHours']"><label for="pf-hours">{{ s.hours }} <span class="ww-req">{{ c.opt }}</span></label>
              <input class="ww-input" id="pf-hours" type="number" min="0" step="0.25" [value]="d.estimatedHours" (input)="set('estimatedHours', $any($event.target).value)"
                [attr.aria-invalid]="e['estimatedHours'] ? 'true' : null" aria-describedby="pf-hours-e" />
              @if (e['estimatedHours']) { <span class="ww-error" id="pf-hours-e">{{ e['estimatedHours'] }}</span> }</div>
            <div class="ww-field" [class.is-invalid]="e['assigneeTeamId']"><label for="pf-team">{{ s.team }} <span class="ww-req">{{ c.opt }}</span></label>
              <select class="ww-select" id="pf-team" (change)="set('assigneeTeamId', $any($event.target).value)" [attr.aria-invalid]="e['assigneeTeamId'] ? 'true' : null" aria-describedby="pf-team-e">
                <option value="" [selected]="!d.assigneeTeamId">{{ s.noTeam }}</option>
                @for (x of teams(); track x.id) { <option [value]="x.id" [selected]="x.id === d.assigneeTeamId">{{ x.label }}</option> }
              </select>
              @if (e['assigneeTeamId']) { <span class="ww-error" id="pf-team-e">{{ e['assigneeTeamId'] }}</span> }</div>
            <div class="ww-field" [class.is-invalid]="e['activeFrom']"><label for="pf-from">{{ s.activeFrom }} <span class="ww-req">{{ c.opt }}</span></label>
              <input class="ww-input" id="pf-from" type="date" [value]="d.activeFrom" (input)="set('activeFrom', $any($event.target).value)"
                [attr.aria-invalid]="e['activeFrom'] ? 'true' : null" aria-describedby="pf-from-e" />
              @if (e['activeFrom']) { <span class="ww-error" id="pf-from-e">{{ e['activeFrom'] }}</span> }</div>
            <div class="ww-field" [class.is-invalid]="e['activeTo']"><label for="pf-to">{{ s.activeTo }} <span class="ww-req">{{ c.opt }}</span></label>
              <input class="ww-input" id="pf-to" type="date" [value]="d.activeTo" (input)="set('activeTo', $any($event.target).value)"
                [attr.aria-invalid]="e['activeTo'] ? 'true' : null" aria-describedby="pf-to-e" />
              @if (e['activeTo']) { <span class="ww-error" id="pf-to-e">{{ e['activeTo'] }}</span> }</div>
            <fieldset class="ww-field" style="border:0;padding:0;margin:0" [attr.aria-invalid]="e['seasonMonths'] ? 'true' : null"><legend>{{ s.season }} <span class="ww-req">{{ c.opt }}</span></legend>
              <div class="pf-months">@for (m of months; track $index; let i = $index) {
                <div class="ww-check"><input type="checkbox" [id]="'pf-season-' + i" [checked]="d.seasonMonths.includes(i + 1)" (change)="toggleMonth(i + 1, $any($event.target).checked)" />
                  <label [for]="'pf-season-' + i">{{ m }}</label></div>
              }</div>
              <span class="ww-hint">{{ s.seasonHint }}</span>
              @if (e['seasonMonths']) { <span class="ww-error" role="alert">{{ e['seasonMonths'] }}</span> }
            </fieldset>
          </div></fieldset>

          <fieldset class="ww-fieldset"><legend>{{ s.jobPlan }}</legend><div class="pf-grid">
            <div class="ww-field" [class.is-invalid]="e['checklistTemplateId']"><label for="pf-jp">{{ s.jobPlanLabel }} <span class="ww-req">{{ c.req }}</span></label>
              <select class="ww-select" id="pf-jp" (change)="set('checklistTemplateId', $any($event.target).value)" [attr.aria-invalid]="e['checklistTemplateId'] ? 'true' : null"
                aria-describedby="pf-jp-h pf-jp-e">
                <option value="" [selected]="!d.checklistTemplateId">{{ s.noPlan }}</option>
                @for (x of plans(); track x.id) { <option [value]="x.id" [selected]="x.id === d.checklistTemplateId">{{ x.label }}</option> }
              </select>
              <span class="ww-hint" id="pf-jp-h">{{ s.jobPlanHint }}</span>
              @if (e['checklistTemplateId']) { <span class="ww-error" id="pf-jp-e">{{ e['checklistTemplateId'] }}</span> }</div>
            <div class="ww-field" [class.is-invalid]="e['workOrderTemplateId']"><label for="pf-wot">{{ s.woTemplate }} <span class="ww-req">{{ c.opt }}</span></label>
              <select class="ww-select" id="pf-wot" (change)="set('workOrderTemplateId', $any($event.target).value)" [attr.aria-invalid]="e['workOrderTemplateId'] ? 'true' : null" aria-describedby="pf-wot-e">
                <option value="" [selected]="!d.workOrderTemplateId">{{ s.noTemplate }}</option>
                @for (x of woTemplates(); track x.id) { <option [value]="x.id" [selected]="x.id === d.workOrderTemplateId">{{ x.label }}</option> }
              </select>
              @if (e['workOrderTemplateId']) { <span class="ww-error" id="pf-wot-e">{{ e['workOrderTemplateId'] }}</span> }</div>
            <div class="ww-field" [class.is-invalid]="e['procedureRevision']"><label for="pf-rev">{{ s.revision }} <span class="ww-req">{{ c.opt }}</span></label>
              <input class="ww-input" id="pf-rev" type="text" maxlength="60" [value]="d.procedureRevision" (input)="set('procedureRevision', $any($event.target).value)"
                [attr.aria-invalid]="e['procedureRevision'] ? 'true' : null" aria-describedby="pf-rev-e" />
              @if (e['procedureRevision']) { <span class="ww-error" id="pf-rev-e">{{ e['procedureRevision'] }}</span> }</div>
          </div></fieldset>

          <fieldset class="ww-fieldset"><legend>{{ r4.parts }}</legend><div class="pf-grid">
            <p class="ww-hint">{{ r4.partsIntro }}</p>
            @let le = lineErrors();
            @for (l of partLines(); track l.key; let i = $index) {
              <div class="pf-part" role="group" [attr.aria-label]="partLineName(i)">
                <div class="ww-field" [class.is-invalid]="le[l.key + '.itemCode']"><label [for]="'pf-pl-code-' + l.key">{{ r4.itemCode }} <span class="ww-req">{{ c.opt }}</span></label>
                  <input class="ww-input" type="text" maxlength="64" [id]="'pf-pl-code-' + l.key" [value]="l.itemCode" (input)="setPart(l.key, 'itemCode', $any($event.target).value)"
                    [attr.aria-invalid]="le[l.key + '.itemCode'] ? 'true' : null" [attr.aria-describedby]="'pf-pl-code-e-' + l.key" />
                  @if (le[l.key + '.itemCode']) { <span class="ww-error" [id]="'pf-pl-code-e-' + l.key">{{ le[l.key + '.itemCode'] }}</span> }</div>
                <div class="ww-field" [class.is-invalid]="le[l.key + '.description']"><label [for]="'pf-pl-desc-' + l.key">{{ r4.partDesc }} <span class="ww-req">{{ c.req }}</span></label>
                  <input class="ww-input" type="text" maxlength="200" [id]="'pf-pl-desc-' + l.key" [value]="l.description" (input)="setPart(l.key, 'description', $any($event.target).value)"
                    [attr.aria-invalid]="le[l.key + '.description'] ? 'true' : null" [attr.aria-describedby]="'pf-pl-desc-e-' + l.key" />
                  @if (le[l.key + '.description']) { <span class="ww-error" [id]="'pf-pl-desc-e-' + l.key">{{ le[l.key + '.description'] }}</span> }</div>
                <div class="ww-field" [class.is-invalid]="le[l.key + '.quantity']"><label [for]="'pf-pl-qty-' + l.key">{{ r4.quantity }} <span class="ww-req">{{ c.req }}</span></label>
                  <input class="ww-input" type="number" min="0" step="any" [id]="'pf-pl-qty-' + l.key" [value]="l.quantity" (input)="setPart(l.key, 'quantity', $any($event.target).value)"
                    [attr.aria-invalid]="le[l.key + '.quantity'] ? 'true' : null" [attr.aria-describedby]="'pf-pl-qty-e-' + l.key" />
                  @if (le[l.key + '.quantity']) { <span class="ww-error" [id]="'pf-pl-qty-e-' + l.key">{{ le[l.key + '.quantity'] }}</span> }</div>
                <div class="ww-field" [class.is-invalid]="le[l.key + '.unit']"><label [for]="'pf-pl-unit-' + l.key">{{ r4.unit }} <span class="ww-req">{{ l.partId ? c.opt : c.req }}</span></label>
                  <input class="ww-input" type="text" maxlength="20" [id]="'pf-pl-unit-' + l.key" [value]="l.unit" (input)="setPart(l.key, 'unit', $any($event.target).value)"
                    [attr.aria-invalid]="le[l.key + '.unit'] ? 'true' : null" [attr.aria-describedby]="'pf-pl-unit-e-' + l.key" />
                  @if (le[l.key + '.unit']) { <span class="ww-error" [id]="'pf-pl-unit-e-' + l.key">{{ le[l.key + '.unit'] }}</span> }</div>
                <div class="ww-actions"><button type="button" class="ww-btn ww-btn-sm" [attr.aria-label]="removePartName(i)" (click)="removePart(l.key)">{{ r4.removePart }}</button>
                  @if (l.partId) { <button type="button" class="ww-btn ww-btn-sm" (click)="freeText(l.key)">{{ r4.useFreeText }}</button> }
                  @else if (!l.picking) { <button type="button" class="ww-btn ww-btn-sm" [attr.aria-label]="pickName(i)" (click)="startPick(l.key)">{{ r4.pickCatalogue }}</button> }</div>
                @if (l.partId) { <p class="ww-hint">{{ fromCatalogueText(l) }}</p> }
                @else if (l.picking) { <ww-part-pick [inputId]="'pf-pl-pick-' + l.key" [label]="r4.pickCatalogue" [reqText]="c.req" [optText]="c.opt" (chosen)="pickPart(l.key, $event)" /> }
              </div>
            } @empty { <p class="ww-muted">{{ r4.noParts }}</p> }
            @if (e['partLines']) { <span class="ww-error" id="pf-parts-e" role="alert">{{ e['partLines'] }}</span> }
            <div class="ww-actions"><button type="button" class="ww-btn" id="pf-parts-add" (click)="addPart()">{{ r4.addPart }}</button></div>
          </div></fieldset>

          <fieldset class="ww-fieldset"><legend>{{ s.regulatedTitle }} @if (d.regulated) { <span class="ww-chip ww-chip--warning">{{ s.regulatedChip }}</span> }</legend><div class="pf-grid">
            <div class="ww-field" [class.is-invalid]="e['regulated']"><div class="ww-check">
              <input type="checkbox" id="pf-reg" [checked]="d.regulated" (change)="set('regulated', $any($event.target).checked)" aria-describedby="pf-reg-h pf-reg-e"
                [attr.aria-invalid]="e['regulated'] ? 'true' : null" />
              <label for="pf-reg">{{ s.regulated }}</label></div>
              <span class="ww-hint" id="pf-reg-h">{{ s.regulatedHint }}</span>
              @if (e['regulated']) { <span class="ww-error" id="pf-reg-e">{{ e['regulated'] }}</span> }</div>
            <div class="ww-field" [class.is-invalid]="e['hardMaxValue']"><label for="pf-hm">{{ s.hardMax }} <span class="ww-req">{{ d.regulated ? c.req : c.opt }}</span></label>
              <input class="ww-input" id="pf-hm" type="number" min="1" step="1" [value]="d.hardMaxValue" (input)="set('hardMaxValue', $any($event.target).value)"
                [attr.aria-invalid]="e['hardMaxValue'] ? 'true' : null" aria-describedby="pf-hm-h pf-hm-e" />
              <span class="ww-hint" id="pf-hm-h">{{ s.hardMaxHint }}</span>
              @if (e['hardMaxValue']) { <span class="ww-error" id="pf-hm-e">{{ e['hardMaxValue'] }}</span> }</div>
            <div class="ww-field" [class.is-invalid]="e['hardMaxUnit']"><label for="pf-hmu">{{ s.hardMaxUnit }} <span class="ww-req">{{ d.regulated ? c.req : c.opt }}</span></label>
              <select class="ww-select" id="pf-hmu" (change)="set('hardMaxUnit', $any($event.target).value)" [attr.aria-invalid]="e['hardMaxUnit'] ? 'true' : null" aria-describedby="pf-hmu-e">
                @for (u of units; track u) { <option [value]="u" [selected]="u === d.hardMaxUnit">{{ unitName(u) }}</option> }
              </select>
              @if (e['hardMaxUnit']) { <span class="ww-error" id="pf-hmu-e">{{ e['hardMaxUnit'] }}</span> }</div>
            <div class="ww-field" [class.is-invalid]="e['earliestAllowedValue']"><label for="pf-ea">{{ s.earliest }} <span class="ww-req">{{ c.opt }}</span></label>
              <input class="ww-input" id="pf-ea" type="number" min="1" step="1" [value]="d.earliestAllowedValue" (input)="set('earliestAllowedValue', $any($event.target).value)"
                [attr.aria-invalid]="e['earliestAllowedValue'] ? 'true' : null" aria-describedby="pf-ea-e" />
              @if (e['earliestAllowedValue']) { <span class="ww-error" id="pf-ea-e">{{ e['earliestAllowedValue'] }}</span> }</div>
            <div class="ww-field" [class.is-invalid]="e['earliestAllowedUnit']"><label for="pf-eau">{{ s.earliestUnit }} <span class="ww-req">{{ c.opt }}</span></label>
              <select class="ww-select" id="pf-eau" (change)="set('earliestAllowedUnit', $any($event.target).value)" [attr.aria-invalid]="e['earliestAllowedUnit'] ? 'true' : null">
                @for (u of units; track u) { <option [value]="u" [selected]="u === d.earliestAllowedUnit">{{ unitName(u) }}</option> }
              </select>
              @if (e['earliestAllowedUnit']) { <span class="ww-error">{{ e['earliestAllowedUnit'] }}</span> }</div>
            <div class="ww-field" [class.is-invalid]="e['sourceCitation']"><label for="pf-cit">{{ s.citation }} <span class="ww-req">{{ d.regulated ? c.req : c.opt }}</span></label>
              <input class="ww-input" id="pf-cit" type="text" maxlength="500" [value]="d.sourceCitation" (input)="set('sourceCitation', $any($event.target).value)"
                [attr.aria-invalid]="e['sourceCitation'] ? 'true' : null" aria-describedby="pf-cit-h pf-cit-e" />
              <span class="ww-hint" id="pf-cit-h">{{ s.citationHint }}</span>
              @if (e['sourceCitation']) { <span class="ww-error" id="pf-cit-e">{{ e['sourceCitation'] }}</span> }</div>
            <div class="ww-field" [class.is-invalid]="e['intervalEffectiveDate']"><label for="pf-eff">{{ s.effective }} <span class="ww-req">{{ d.regulated ? c.req : c.opt }}</span></label>
              <input class="ww-input" id="pf-eff" type="date" [value]="d.intervalEffectiveDate" (input)="set('intervalEffectiveDate', $any($event.target).value)"
                [attr.aria-invalid]="e['intervalEffectiveDate'] ? 'true' : null" aria-describedby="pf-eff-e" />
              @if (e['intervalEffectiveDate']) { <span class="ww-error" id="pf-eff-e">{{ e['intervalEffectiveDate'] }}</span> }</div>
            <div class="ww-field" [class.is-invalid]="e['hardMaxAction']"><label for="pf-hma">{{ s.hardMaxAction }} <span class="ww-req">{{ c.req }}</span></label>
              <select class="ww-select" id="pf-hma" (change)="set('hardMaxAction', $any($event.target).value)" [attr.aria-invalid]="e['hardMaxAction'] ? 'true' : null">
                <option value="block" [selected]="d.hardMaxAction === 'block'">{{ s.block }}</option>
                <option value="warn" [selected]="d.hardMaxAction === 'warn'">{{ s.warn }}</option>
              </select>
              @if (e['hardMaxAction']) { <span class="ww-error">{{ e['hardMaxAction'] }}</span> }</div>
            <div class="ww-field" [class.is-invalid]="e['earlyCompletionRule']"><label for="pf-early">{{ s.earlyRule }} <span class="ww-req">{{ c.opt }}</span></label>
              <select class="ww-select" id="pf-early" (change)="set('earlyCompletionRule', $any($event.target).value)" [attr.aria-invalid]="e['earlyCompletionRule'] ? 'true' : null">
                <option value="" [selected]="!d.earlyCompletionRule">{{ s.earlyDefault }}</option>
                @for (x of earlyRules; track x) { <option [value]="x" [selected]="x === d.earlyCompletionRule">{{ earlyText(x) }}</option> }
              </select>
              @if (e['earlyCompletionRule']) { <span class="ww-error">{{ e['earlyCompletionRule'] }}</span> }</div>
            <div class="ww-field" [class.is-invalid]="e['regulatory']"><div class="ww-check">
              <input type="checkbox" id="pf-regy" [checked]="d.regulatory" (change)="setRegulatory($any($event.target).checked)" aria-describedby="pf-regy-h pf-regy-e"
                [attr.aria-invalid]="e['regulatory'] ? 'true' : null" />
              <label for="pf-regy">{{ s.regulatory }}</label></div>
              <span class="ww-hint" id="pf-regy-h">{{ s.regulatoryHint }}</span>
              @if (e['regulatory']) { <span class="ww-error" id="pf-regy-e">{{ e['regulatory'] }}</span> }</div>
            <div class="ww-field" [class.is-invalid]="e['authority']"><label for="pf-auth">{{ s.authority }} <span class="ww-req">{{ c.opt }}</span></label>
              <input class="ww-input" id="pf-auth" type="text" maxlength="500" [value]="d.authority" (input)="set('authority', $any($event.target).value)"
                [attr.aria-invalid]="e['authority'] ? 'true' : null" aria-describedby="pf-auth-h pf-auth-e" />
              <span class="ww-hint" id="pf-auth-h">{{ s.authorityHint }}</span>
              @if (e['authority']) { <span class="ww-error" id="pf-auth-e">{{ e['authority'] }}</span> }</div>
            <div class="ww-field" [class.is-invalid]="e['requirementText']"><label for="pf-reqt">{{ s.requirementText }} <span class="ww-req">{{ c.opt }}</span></label>
              <textarea class="ww-textarea" id="pf-reqt" rows="3" maxlength="4000" [value]="d.requirementText" (input)="set('requirementText', $any($event.target).value)"
                [attr.aria-invalid]="e['requirementText'] ? 'true' : null" aria-describedby="pf-reqt-h pf-reqt-e"></textarea>
              <span class="ww-hint" id="pf-reqt-h">{{ s.requirementTextHint }}</span>
              @if (e['requirementText']) { <span class="ww-error" id="pf-reqt-e">{{ e['requirementText'] }}</span> }</div>
            <div class="ww-field" [class.is-invalid]="e['certificateRequired']"><div class="ww-check">
              <input type="checkbox" id="pf-cert" [checked]="d.certificateRequired" (change)="set('certificateRequired', $any($event.target).checked)"
                aria-describedby="pf-cert-h pf-cert-e" [attr.aria-invalid]="e['certificateRequired'] ? 'true' : null" />
              <label for="pf-cert">{{ s.certificateRequired }}</label></div>
              <span class="ww-hint" id="pf-cert-h">{{ s.certificateRequiredHint }}</span>
              @if (e['certificateRequired']) { <span class="ww-error" id="pf-cert-e">{{ e['certificateRequired'] }}</span> }</div>
            <!-- Run 12 R4 (SAF-05): the inspection basis; 422 basis_required / basis_invalid at the kind, basis_note_required at the note -->
            <div class="ww-field" [class.is-invalid]="e['basisKind']"><label for="pf-basis">{{ s.basisKind }} <span class="ww-req">{{ c.opt }}</span></label>
              <select class="ww-select" id="pf-basis" (change)="set('basisKind', $any($event.target).value)" [attr.aria-invalid]="e['basisKind'] ? 'true' : null" aria-describedby="pf-basis-h pf-basis-e">
                <option value="" [selected]="!d.basisKind">{{ s.basisNone }}</option>
                @for (k of basisKinds; track k) { <option [value]="k" [selected]="k === d.basisKind">{{ s.basisKinds[k] }}</option> }
              </select>
              <span class="ww-hint" id="pf-basis-h">{{ s.basisHint }}</span>
              @if (e['basisKind']) { <span class="ww-error" id="pf-basis-e">{{ e['basisKind'] }}</span> }</div>
            @if (d.basisKind === 'operating_experience' || e['basisNote']) {
              <div class="ww-field" [class.is-invalid]="e['basisNote']"><label for="pf-basis-note">{{ s.basisNote }} <span class="ww-req">{{ c.req }}</span></label>
                <textarea class="ww-textarea" id="pf-basis-note" rows="3" maxlength="1000" [value]="d.basisNote" (input)="set('basisNote', $any($event.target).value)"
                  [attr.aria-invalid]="e['basisNote'] ? 'true' : null" aria-describedby="pf-basis-note-h pf-basis-note-e"></textarea>
                <span class="ww-hint" id="pf-basis-note-h">{{ s.basisNoteHint }}</span>
                @if (e['basisNote']) { <span class="ww-error" id="pf-basis-note-e">{{ e['basisNote'] }}</span> }</div>
            }
          </div></fieldset>
        </fieldset>

        @if (proposeMode() || canPropose()) {
          <div class="ww-field" [class.is-invalid]="reasonError()"><label for="pf-reason">{{ s.reason }} <span class="ww-req">{{ proposeMode() ? c.req : s.reasonForProposal }}</span></label>
            <textarea class="ww-textarea" id="pf-reason" rows="3" maxlength="500" [value]="reason()" (input)="reason.set($any($event.target).value)"
              [attr.aria-invalid]="reasonError() ? 'true' : null" aria-describedby="pf-reason-h pf-reason-e"></textarea>
            <span class="ww-hint" id="pf-reason-h">{{ s.reasonHint }}</span>
            @if (reasonError(); as re) { <span class="ww-error" id="pf-reason-e">{{ re }}</span> }</div>
        }
        @if (busy()) { <div role="status" class="ww-loading">{{ c.saving }}</div> }
        <div class="ww-formfoot">
          @if (proposeMode()) {
            <button class="ww-btn ww-btn--primary" type="submit" [disabled]="busy()">{{ s.propose }}</button>
          } @else {
            <button class="ww-btn ww-btn--primary" type="submit" [disabled]="busy() || !!lockReason()" [attr.aria-describedby]="lockReason() ? 'pf-why' : null">
              {{ isNew() ? s.saveDraft : s.save }}</button>
            @if (canPropose()) { <button class="ww-btn" type="button" [disabled]="busy()" (click)="proposeNow()">{{ s.propose }}</button> }
          }
          <button class="ww-btn" type="button" (click)="cancel()">{{ c.cancel }}</button>
          @if (lockReason(); as why) { <span class="ww-btn-why" id="pf-why">{{ why }}</span> }
        </div>
      </form>
    } @else {
      <div class="ww-card" role="status" aria-live="polite"><div class="ww-loading">{{ c.loading }}</div></div>
    }
  `,
})
export class PmForm implements OnInit, OnDestroy {
  readonly s = pm.form;
  readonly t = pm.trig;
  readonly mt = pm.mt;
  readonly r4 = pm.r4form;
  readonly r9 = pmR9;
  readonly cal = cal6.pm; // Run 15 R6 (FDA-25)
  readonly calKinds = ['calibration', 'accuracy_check'];
  readonly c = pm.common;
  /** Run 12 R4 (SAF-05): the basis kinds the server accepts (PmBasisKinds). */
  readonly basisKinds = ['manufacturer_recommendation', 'recognized_good_practice', 'operating_experience'];
  readonly triggerKinds = ['calendar', 'meter', 'event'];
  readonly eventCodes = PM_EVENT_CODES;
  readonly countFroms = METER_COUNT_FROM;
  readonly rolls = PM_EXCLUSION_ROLLS;
  readonly k = { PM_FORM, PM_TRIGGER_FORM };
  readonly kinds = PM_KINDS;
  readonly units = PM_UNITS;
  readonly months = pm.months;
  readonly weekdays = pm.weekdays;
  readonly nthKeys = ['1', '2', '3', '4', '-1'];
  readonly earlyRules = ['from_previous_due', 'reset_from_completion'];
  readonly targetModes = [
    { id: 'asset', label: pm.form.byAsset }, { id: 'asset_class', label: pm.form.byClass }, { id: 'location', label: pm.form.byLocation },
  ];
  private readonly api = inject(Api);
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly dirty = inject(DirtyTracker);
  private readonly toast = inject(Toast);
  private readonly title = inject(Title);
  private readonly session = inject(Session);
  private readonly cdr = inject(ChangeDetectorRef);
  /** One id per create attempt on this page (a UUIDv7, as the server requires). */
  private readonly newId = uuidv7();

  readonly id = signal<string | null>(null);
  readonly isNew = computed(() => !this.id());
  readonly ready = signal(false);
  readonly view = signal<PmScheduleView | null>(null);
  readonly loadError = signal<ApiError | null>(null);
  readonly draft = signal<Draft>({ ...EMPTY });
  readonly targets = signal<TargetRow[]>([]);
  readonly triggers = signal<TriggerRow[]>([]);
  readonly activeTriggers = computed(() => this.triggers().filter((x) => x.active));
  readonly partLines = signal<PartRow[]>([]);
  /** Server messages per part line field, keyed "<line key>.<field>". */
  readonly lineErrors = signal<Record<string, string>>({});
  readonly meters = signal<MeterChoice[]>([]);
  readonly metersLoading = signal(false);
  private readonly meterAssets = new Set<string>();
  /** The meters of the PM's current asset targets (K63: GET /assets/{assetId}/meters). */
  readonly meterChoices = computed(() => {
    const ids = new Set(this.targets().filter((t) => t.targetType === 'asset' && t.assetId).map((t) => t.assetId!));
    return this.meters().filter((m) => ids.has(m.assetId));
  });
  readonly pmList = signal<PmScheduleSummary[]>([]);
  /** Parent PM choices: other non-regulated PM schedules that are not retired (never itself); the current parent is always kept. */
  readonly parentChoices = computed(() => {
    const me = this.id();
    const list = this.pmList().filter((p) => p.id !== me && !p.regulated && p.state !== 'retired').map((p) => ({ id: p.id, label: `${p.number} ${p.name}` }));
    const cur = this.view()?.parentPmScheduleId;
    if (cur && !list.some((x) => x.id === cur)) list.unshift({ id: cur, label: this.view()?.parentPmNumber ?? cur });
    return list;
  });
  readonly errors = signal<Record<string, string>>({});
  readonly otherErrors = signal<string[]>([]);
  readonly failure = signal<string | null>(null);
  readonly busy = signal(false);
  readonly proposeMode = signal(false);
  readonly proposeAttributes = signal<string[]>([]);
  readonly reason = signal('');
  readonly reasonError = signal<string | null>(null);

  readonly types = signal<Option[]>([]);
  readonly priorities = signal<Option[]>([]);
  readonly plans = signal<Option[]>([]);
  readonly woTemplates = signal<Option[]>([]);
  readonly teams = signal<Option[]>([]);
  readonly classes = signal<Option[]>([]);
  readonly sites = signal<SiteOption[]>([]);
  readonly locations = signal<{ id: string; siteId: string; path: string }[]>([]);

  readonly targetMode = signal('asset');
  readonly assetQuery = signal('');
  readonly assetResults = signal<Option[]>([]);
  readonly assetMessage = signal('');
  readonly classPick = signal('');
  readonly classSite = signal('');
  readonly locationPick = signal('');

  readonly editor = signal<Editor | null>(null);
  readonly editorErrors = signal<Record<string, string>>({});
  readonly previewSite = signal('');
  readonly preview = signal<PmPreviewResult | null>(null);
  readonly previewError = signal<string | null>(null);
  readonly previewing = signal(false);
  private previewTimer: ReturnType<typeof setTimeout> | null = null;
  private assetTimer: ReturnType<typeof setTimeout> | null = null;
  private previewSeq = 0;

  readonly lockReason = computed(() => {
    const v = this.view();
    if (this.isNew()) return this.session.can('scheduling.create') ? '' : pm.list.addWhy;
    if (v?.state === 'retired') return this.s.retiredWhy;
    if (v && !v.allowedTransitions.includes('edit') && !v.allowedTransitions.includes('propose')) return this.s.readOnlyWhy;
    return '';
  });
  /** "Propose change" is offered only where the server allows it, for a regulated PM (the version in force stays until approval). */
  readonly canPropose = computed(() => {
    const v = this.view();
    return !!v && v.regulated && v.allowedTransitions.includes('propose');
  });
  readonly named = computed(() => {
    const a = this.proposeAttributes();
    return a.length ? fmt(this.s.proposeNamed, { names: [...new Set(a.map((x) => attributeName(x).toLowerCase()))].join(', ') }) : '';
  });
  readonly firstLabel = computed(() => {
    const zone = this.sites().find((x) => x.id === this.previewSite())?.timeZone || this.preview()?.siteTimeZone;
    return zone ? fmt(this.t.first, { zone }) : this.t.firstNoZone;
  });

  kindText = (k: string) => pm.kinds[k] ?? k;
  unitName = (u: string) => pm.unitNames[u] ?? u;
  nthName = (n: string) => pm.nths[n] ?? n;
  earlyText = (x: string) => pm.early[x] ?? x;
  rule = (t: TriggerRow) => triggerRuleText(t, (id) => {
    const m = this.meters().find((x) => x.id === id);
    return m ? { name: m.name, unit: m.unitCode || m.unitLabel } : undefined;
  });
  anchor = (t: TriggerRow) => triggerAnchorText(t);
  kindWord = (k: string) => pm.triggerKinds[k] ?? k;
  eventText = (code: string) => pm.events[code] ?? code;
  countText = (x: string) => (x === 'due_value' ? this.mt.countDue : this.mt.countActual);
  rollText = (x: string) => (x === 'back' ? this.r4.rollBack : x === 'none' ? this.r4.rollNone : this.r4.rollForward);
  meterOption = (m: MeterChoice) => fmt(this.mt.meterOption, { name: m.name, unit: m.unitLabel || m.unitCode, asset: m.assetLabel });
  partLineName = (i: number) => fmt(this.r4.partLine, { n: i + 1 });
  removePartName = (i: number) => fmt(this.r4.removePartName, { n: i + 1 });
  editorTitle = (ed: Editor) => (ed.index !== null ? this.t.editTitle : ed.kind === 'meter' ? this.mt.addMeterTitle : ed.kind === 'event' ? this.mt.addEventTitle : this.t.addTitle);
  latestText = (date: string) => fmt(this.t.latest, { date });
  removeTargetName = (name: string) => fmt(this.s.removeTarget, { name });

  ngOnInit(): void {
    this.title.setTitle(this.s.pageTitle);
    this.id.set(this.route.snapshot.paramMap.get('id'));
    void this.load();
  }

  ngOnDestroy(): void {
    if (this.previewTimer) clearTimeout(this.previewTimer);
    if (this.assetTimer) clearTimeout(this.assetTimer);
  }

  async load(): Promise<void> {
    this.loadError.set(null);
    const id = this.id();
    const mySites = (this.session.me()?.sites ?? []) as SiteOption[];
    this.sites.set(mySites.filter((x) => !x.status || x.status === 'active'));
    try {
      const [v, lookups] = await Promise.all([
        id ? this.api.get<PmScheduleView>(`/scheduling/pm/${id}`) : Promise.resolve(null),
        this.api.get<LookupsAnswer>('/work-orders/lookups').catch(() => ({}) as LookupsAnswer),
      ]);
      this.types.set((lookups.types ?? []).map((x) => ({ id: x.valueId, label: x.label })));
      this.priorities.set((lookups.priorities ?? []).map((x) => ({ id: x.valueId, label: x.label })));
      this.locations.set((lookups.locations ?? []).map((x) => ({ id: x.id, siteId: x.siteId, path: x.path || x.name })));
      this.woTemplates.set((lookups.workOrderTemplates ?? []).map((x) => ({ id: x.id, label: x.name })));
      if (!this.sites().length && lookups.sites?.length) this.sites.set(lookups.sites.map((x) => ({ id: x.id, name: x.name, timeZone: '' })));
      if (v) {
        this.view.set(v);
        this.draft.set(draftOf(v));
        this.targets.set(v.targets.map((t) => ({
          key: nextKey(), targetType: t.targetType, assetId: t.assetId, assetClassId: t.assetClassId, locationId: t.locationId,
          siteId: t.targetType === 'asset_class' ? t.siteId : null, label: targetText(t),
        })));
        this.triggers.set(v.triggers.map((t) => ({ key: nextKey(), id: t.id, kind: t.kind, calendar: t.calendar, params: t.params, active: t.active })));
        this.partLines.set((v.partLines ?? []).map((l) => ({
          key: nextKey(), id: l.id, itemCode: l.itemCode ?? '', description: l.description ?? '', quantity: str(l.quantity), unit: l.unit ?? '', partId: l.partId ?? null,
        })));
        if (v.checklistTemplateId) this.plans.set([{ id: v.checklistTemplateId, label: fmt(pm.detail.pinned, { version: v.checklistTemplateVersion ?? '' }) }]);
      }
      this.previewSite.set(this.defaultSite());
      this.ready.set(true);
      if (v?.triggers.some((t) => t.kind === 'meter')) void this.loadMeters();
      // scr-pm-detail "Propose change" opens this form in propose mode (only where the server offers it)
      if (this.route.snapshot.queryParamMap.get('propose') === '1' && this.canPropose()) this.startPropose();
      void this.loadMore();
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.loadError.set(x);
    }
  }

  /** The lists that only fill pickers; each is asked only when the person may read it, and none holds up the form. */
  private async loadMore(): Promise<void> {
    const can = (k: string) => this.session.can(k);
    const jobs: Promise<void>[] = [
      this.api.get<unknown>('/sites').then((b) => {
        const list = sitesOf(b, this.sites());
        if (list.length) this.sites.set(list);
        if (!this.previewSite()) this.previewSite.set(this.defaultSite());
      }).catch(() => undefined),
    ];
    if (can('checklists.view')) {
      jobs.push(this.api.get<{ items: { id: string; name: string; status: string; currentVersionNo?: number | null }[] }>('/checklists/templates', { pageSize: 100 })
        .then((r) => {
          const list = (r.items ?? []).filter((x) => x.status !== 'retired').map((x) => ({ id: x.id, label: x.name }));
          const pinned = this.draft().checklistTemplateId;
          const keep = this.plans().filter((p) => p.id === pinned && !list.some((x) => x.id === pinned));
          this.plans.set([...keep, ...list]);
        }).catch(() => undefined));
    }
    if (can('teams.view')) {
      jobs.push(this.api.get<{ items: { id: string; name: string; status?: string }[] }>('/teams', { pageSize: 100 })
        .then((r) => this.teams.set((r.items ?? []).map((x) => ({ id: x.id, label: x.name })))).catch(() => undefined));
    }
    // R4b: the parent PM choices (the PM list the person can read)
    jobs.push(this.api.get<{ items: PmScheduleSummary[] }>('/scheduling/pm').then((r) => this.pmList.set(r.items ?? [])).catch(() => undefined));
    if (can('asset_classes.view')) {
      jobs.push(this.api.get<{ id: string; name: string }[]>('/asset-classes/selectable')
        .then((r) => this.classes.set((r ?? []).map((x) => ({ id: x.id, label: x.name })))).catch(() => undefined));
    }
    await Promise.all(jobs);
  }

  private defaultSite(): string {
    const sites = this.sites();
    const fromTarget = this.view()?.targets.find((t) => sites.some((x) => x.id === t.siteId))?.siteId ?? this.view()?.targets[0]?.siteId;
    if (fromTarget) return fromTarget;
    const pick = this.session.siteId();
    if (pick && sites.some((x) => x.id === pick)) return pick;
    return sites.length === 1 ? sites[0].id : '';
  }

  set<K extends keyof Draft>(key: K, value: Draft[K]): void {
    this.draft.set({ ...this.draft(), [key]: value });
    if (this.editor() && (key === 'regulated' || key === 'hardMaxValue' || key === 'hardMaxUnit')) this.schedulePreview();
  }

  /** K89: a regulatory requirement is a regulated PM (ticking Regulatory ticks Regulated; unticking leaves Regulated as it is). */
  setRegulatory(on: boolean): void {
    this.draft.set({ ...this.draft(), regulatory: on, regulated: on ? true : this.draft().regulated });
    if (on && this.editor()) this.schedulePreview();
  }

  toggleMonth(m: number, on: boolean): void {
    const now = this.draft().seasonMonths.filter((x) => x !== m);
    this.set('seasonMonths', on ? [...now, m].sort((a, b) => a - b) : now);
    if (this.editor()) this.schedulePreview();
  }

  // ------------------------------------------------------------------------------------------------ targets

  assetTyped(value: string): void {
    this.assetQuery.set(value);
    if (this.assetTimer) clearTimeout(this.assetTimer);
    if (value.trim().length >= 3) this.assetTimer = setTimeout(() => void this.searchAssets(), 300);
  }

  async searchAssets(): Promise<void> {
    if (this.assetTimer) clearTimeout(this.assetTimer);
    const q = this.assetQuery().trim();
    if (!q) return;
    this.assetMessage.set(this.s.searching);
    try {
      const list = await this.api.get<{ id: string; name: string; tag: string; shortCode: string }[]>('/work-orders/asset-search', { q });
      // the label the server gives a PM instance ("tag name"), with the short code when it differs
      this.assetResults.set(list.map((a) => ({ id: a.id, label: `${a.tag} ${a.name}${a.shortCode && a.shortCode !== a.tag ? ` (${a.shortCode})` : ''}` })));
      this.assetMessage.set(list.length ? '' : this.s.noMatch);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.assetResults.set([]);
      this.assetMessage.set(x.problem?.detail ?? this.s.noMatch);
    }
  }

  pickAsset(id: string): void {
    const a = this.assetResults().find((x) => x.id === id);
    if (!a || this.targets().some((t) => t.assetId === id)) return;
    this.targets.set([...this.targets(), { key: nextKey(), targetType: 'asset', assetId: id, assetClassId: null, locationId: null, siteId: null, label: a.label }]);
    this.clearError('targets');
    if (!this.previewSite()) void this.siteOfAsset(id);
    if (this.editor()?.kind === 'meter') void this.loadMeters();
  }

  /** The preview follows the site of the first picked asset when no site is chosen yet (the asset's own record names it). */
  private async siteOfAsset(id: string): Promise<void> {
    if (!this.session.can('assets.view')) return;
    try {
      const a = await this.api.get<{ siteId: string; siteName?: string; siteTimeZone?: string }>(`/assets/${id}`);
      if (this.previewSite() || !a.siteId) return;
      if (!this.sites().some((x) => x.id === a.siteId)) this.sites.set([...this.sites(), { id: a.siteId, name: a.siteName ?? a.siteId, timeZone: a.siteTimeZone ?? '' }]);
      this.previewSite.set(a.siteId);
      if (this.editor()) this.schedulePreview();
    } catch {
      // the site stays to be chosen in the trigger editor
    }
  }

  addClassTarget(): void {
    const cls = this.classes().find((x) => x.id === this.classPick());
    const site = this.sites().find((x) => x.id === this.classSite());
    if (!cls || !site) return;
    this.targets.set([...this.targets(), {
      key: nextKey(), targetType: 'asset_class', assetId: null, assetClassId: cls.id, locationId: null, siteId: site.id,
      label: fmt(this.s.classAt, { name: cls.label, site: site.name }),
    }]);
    this.classPick.set('');
    this.clearError('targets');
  }

  addLocationTarget(): void {
    const loc = this.locations().find((x) => x.id === this.locationPick());
    if (!loc) return;
    this.targets.set([...this.targets(), { key: nextKey(), targetType: 'location', assetId: null, assetClassId: null, locationId: loc.id, siteId: null, label: loc.path }]);
    this.locationPick.set('');
    this.clearError('targets');
  }

  removeTarget(key: string): void {
    this.targets.set(this.targets().filter((t) => t.key !== key));
  }

  /** K63: the meters of each asset target not asked yet (meters.view; the server's 403 is the backstop). */
  async loadMeters(): Promise<void> {
    if (!this.session.can('meters.view')) return;
    const ids = this.targets().filter((t) => t.targetType === 'asset' && t.assetId && !this.meterAssets.has(t.assetId)).map((t) => t.assetId!);
    if (!ids.length) return;
    for (const id of ids) this.meterAssets.add(id);
    this.metersLoading.set(true);
    try {
      const answers = await Promise.all(ids.map((id) => this.api.get<AssetMetersAnswer>(`/assets/${id}/meters`).catch(() => {
        this.meterAssets.delete(id);
        return null;
      })));
      const found: MeterChoice[] = [];
      for (const a of answers) {
        if (!a) continue;
        const label = a.assetLabel ?? this.targets().find((t) => t.assetId === a.assetId)?.label ?? '';
        for (const m of a.meters ?? []) {
          if (m.status === 'retired') continue;
          found.push({ id: m.id, name: m.name, unitCode: m.unitCode ?? '', unitLabel: m.unitLabel ?? m.unitCode ?? '', assetId: a.assetId, assetLabel: label });
        }
      }
      this.meters.set([...this.meters().filter((m) => !found.some((f) => f.id === m.id)), ...found]);
    } finally {
      this.metersLoading.set(false);
    }
  }

  // ------------------------------------------------------------------------------------------------ part lines (K60)

  addPart(): void {
    this.partLines.set([...this.partLines(), { key: nextKey(), id: null, itemCode: '', description: '', quantity: '', unit: '', partId: null }]);
    const key = this.partLines()[this.partLines().length - 1].key;
    this.cdr.detectChanges();
    setTimeout(() => document.getElementById(`pf-pl-code-${key}`)?.focus());
  }

  removePart(key: string): void {
    this.partLines.set(this.partLines().filter((l) => l.key !== key));
    setTimeout(() => document.getElementById('pf-parts-add')?.focus());
  }

  setPart(key: string, field: 'itemCode' | 'description' | 'quantity' | 'unit', value: string): void {
    this.partLines.set(this.partLines().map((l) => (l.key === key ? { ...l, [field]: value } : l)));
  }

  /** Run 5 R2b (PMS-17): "Pick from catalogue" opens the part typeahead under the line; free text stays valid without a pick. */
  startPick(key: string): void {
    this.partLines.set(this.partLines().map((l) => (l.key === key ? { ...l, picking: true } : l)));
    setTimeout(() => document.getElementById(`pf-pl-pick-${key}`)?.focus());
  }

  /** A pick fills the item code and description from the part (the server defaults the unit from the part when it is left empty). */
  pickPart(key: string, p: PickedPart | null): void {
    this.partLines.set(this.partLines().map((l) => (l.key !== key ? l : p
      ? { ...l, partId: p.id, itemCode: p.partNumber.slice(0, 64), description: p.description.slice(0, 200), unit: l.unit || (p.baseUnitCode ?? ''), picking: false }
      : { ...l, partId: null })));
  }

  freeText(key: string): void {
    this.partLines.set(this.partLines().map((l) => (l.key === key ? { ...l, partId: null, picking: false } : l)));
  }

  pickName = (i: number) => fmt(this.r4.pickCatalogueName, { n: i + 1 });
  fromCatalogueText = (l: PartRow) => fmt(this.r4.fromCatalogue, { part: l.itemCode || l.description });

  private clearError(key: string): void {
    if (!this.errors()[key]) return;
    const next = { ...this.errors() };
    delete next[key];
    this.errors.set(next);
  }

  // ------------------------------------------------------------------------------------------------ triggers

  addTrigger(): void {
    this.editor.set({ index: null, ...NEW_EDITOR, weekdays: [] });
    this.openEditor();
  }

  /** The kind of a new trigger (a saved trigger keeps its kind). A meter trigger asks the meters of the asset targets. */
  setKind(kind: string): void {
    const ed = this.editor();
    if (!ed || ed.index !== null) return;
    this.editor.set({ ...ed, kind });
    this.editorErrors.set({});
    this.preview.set(null);
    this.previewError.set(null);
    if (kind === 'meter') void this.loadMeters();
    else if (kind === 'calendar') this.schedulePreview();
  }

  editTrigger(key: string): void {
    const index = this.triggers().findIndex((t) => t.key === key);
    const row = this.triggers()[index];
    const c = row?.calendar;
    if (index < 0) return;
    const s = (n: number | null | undefined) => (n === null || n === undefined ? '' : String(n));
    const p = row.params ?? {};
    this.editor.set({
      ...NEW_EDITOR, index, kind: row.kind, every: s(c?.intervalN), unit: c?.intervalUnit ?? 'months', mode: c?.mode ?? 'fixed', anchor: c?.anchorDate ?? '',
      weekdays: [...(c?.weekdays ?? [])], nth: c?.nthWeekday ? String(c.nthWeekday) : '', nthDay: s(c?.nthWeekdayDay ?? 1), windowMin: s(c?.windowMinDays),
      windowMax: s(c?.windowMaxDays), meterId: str(p['meterId']), intervalValue: str(p['intervalValue']), countFrom: str(p['countFrom']) || 'actual_reading',
      leadValue: str(p['leadValue']), suppress: p['suppressWhileOpen'] !== false, eventCode: str(p['eventCode']),
    });
    if (row.kind === 'meter') void this.loadMeters();
    this.openEditor();
  }

  private openEditor(): void {
    // drawn in this same turn, so the editor is on screen as soon as the click returns (the wo-detail precedent)
    this.cdr.detectChanges();
    this.editorErrors.set({});
    this.preview.set(null);
    this.previewError.set(null);
    this.schedulePreview();
    setTimeout(() => (document.getElementById(this.editor()?.index === null ? 'pt-kind' : 'pt-every') ?? document.getElementById('pt-kind'))?.focus());
  }

  edit<K extends keyof Editor>(key: K, value: Editor[K]): void {
    const ed = this.editor();
    if (!ed) return;
    this.editor.set({ ...ed, [key]: value });
    this.schedulePreview();
  }

  toggleWeekday(day: number, on: boolean): void {
    const ed = this.editor();
    if (!ed) return;
    const now = ed.weekdays.filter((x) => x !== day);
    this.edit('weekdays', on ? [...now, day].sort((a, b) => a - b) : now);
  }

  /** The calendar trigger of the editor as the API takes it (no date is computed here). */
  private editorCalendar(ed: Editor): CalendarTrigger {
    const fixed = ed.mode === 'fixed';
    return {
      intervalN: numOrNull(ed.every) ?? 0, intervalUnit: ed.unit, mode: ed.mode, anchorDate: ed.anchor || null, anchorDayOfMonth: null,
      weekdays: fixed && ed.unit === 'weeks' && ed.weekdays.length ? ed.weekdays : null,
      nthWeekday: fixed && ed.unit === 'months' && ed.nth ? Number(ed.nth) : null,
      nthWeekdayDay: fixed && ed.unit === 'months' && ed.nth ? Number(ed.nthDay) : null,
      windowMinDays: !fixed ? numOrNull(ed.windowMin) : null, windowMaxDays: !fixed ? numOrNull(ed.windowMax) : null,
    };
  }

  /** The editor's own checks before it is kept (the server checks everything again). */
  private editorProblems(ed: Editor): Record<string, string> {
    const e: Record<string, string> = {};
    if (ed.kind === 'meter') {
      const iv = numOrNull(ed.intervalValue);
      const lead = numOrNull(ed.leadValue);
      if (!ed.meterId) e['meterId'] = this.mt.meterRequired;
      if (iv === null || iv <= 0) e['intervalValue'] = this.mt.intervalRequired;
      if (ed.leadValue.trim() && (lead === null || lead < 0 || (iv !== null && lead >= iv))) e['leadValue'] = this.mt.leadInvalid;
      return e;
    }
    if (ed.kind === 'event') {
      if (!ed.eventCode) e['eventCode'] = this.mt.eventRequired;
      return e;
    }
    const n = numOrNull(ed.every);
    if (n === null || n < 1 || !Number.isInteger(n)) e['intervalN'] = this.t.everyRequired;
    if (ed.mode === 'fixed' && !ed.anchor) e['anchorDate'] = this.t.firstRequired;
    return e;
  }

  applyTrigger(): boolean {
    const ed = this.editor();
    if (!ed) return true;
    const e = this.editorProblems(ed);
    this.editorErrors.set(e);
    if (Object.keys(e).length) {
      setTimeout(() => document.getElementById(EDITOR_IDS[Object.keys(e)[0]] ?? 'pt-every')?.focus());
      return false;
    }
    const calendar = ed.kind === 'calendar' ? this.editorCalendar(ed) : null;
    const params = this.editorParams(ed);
    const list = [...this.triggers()];
    if (ed.index !== null && list[ed.index]) list[ed.index] = { ...list[ed.index], kind: ed.kind, calendar, params };
    else list.push({ key: nextKey(), id: null, kind: ed.kind, calendar, params, active: true });
    this.triggers.set(list);
    this.editor.set(null);
    this.clearError('triggers');
    setTimeout(() => document.getElementById('pf-add-trigger')?.focus());
    return true;
  }

  /** K63: the params of a meter or event trigger, camelCase as the server takes them (lead only when given). */
  private editorParams(ed: Editor): Record<string, unknown> | null {
    if (ed.kind === 'meter') {
      const lead = numOrNull(ed.leadValue);
      return {
        meterId: ed.meterId, intervalValue: numOrNull(ed.intervalValue), countFrom: ed.countFrom || 'actual_reading', ...(lead === null ? {} : { leadValue: lead }),
        suppressWhileOpen: ed.suppress,
      };
    }
    if (ed.kind === 'event') return { eventCode: ed.eventCode };
    return null;
  }

  /** Something was entered in the open editor (it is then kept with the save). */
  private editorEntered(): boolean {
    const ed = this.editor();
    if (!ed) return false;
    if (ed.kind === 'meter') return !!ed.meterId || !!ed.intervalValue.trim();
    if (ed.kind === 'event') return !!ed.eventCode;
    return !!ed.every.trim();
  }

  closeEditor(): void {
    this.editor.set(null);
    this.editorErrors.set({});
    this.dirty.clear(PM_TRIGGER_FORM);
    setTimeout(() => document.getElementById('pf-add-trigger')?.focus());
  }

  /** PMS-07: a saved trigger is made inactive (the server keeps it); one added in this form is dropped. One active trigger stays. */
  removeTrigger(key: string): void {
    if (this.activeTriggers().length < 2) return;
    this.triggers.set(this.triggers().flatMap((t) => (t.key !== key ? [t] : t.id ? [{ ...t, active: false }] : [])));
  }

  schedulePreview(): void {
    if (this.previewTimer) clearTimeout(this.previewTimer);
    this.previewTimer = setTimeout(() => void this.runPreview(), 350);
  }

  /** "Next 6 due dates" (spec 5.1): POST /scheduling/pm/preview with the editor's trigger first, then the other active triggers. */
  private async runPreview(): Promise<void> {
    const ed = this.editor();
    const site = this.previewSite();
    if (!ed || ed.kind !== 'calendar' || !site || !ed.every.trim() || (ed.mode === 'fixed' && !ed.anchor)) {
      this.preview.set(null);
      this.previewError.set(null);
      return;
    }
    const d = this.draft();
    const others = this.triggers().filter((t, i) => t.active && t.kind === 'calendar' && i !== ed.index).map((t) => ({ id: t.id, kind: t.kind, calendar: t.calendar, params: t.params, active: true }));
    const hm = d.regulated ? numOrNull(d.hardMaxValue) : null;
    const mine = ++this.previewSeq;
    this.previewing.set(true);
    try {
      const r = await this.api.post<PmPreviewResult>('/scheduling/pm/preview', {
        siteId: site, triggers: [{ id: null, kind: 'calendar', calendar: this.editorCalendar(ed), params: null, active: true }, ...others],
        hardMaxValue: hm, hardMaxUnit: hm === null ? null : d.hardMaxUnit, seasonMonths: d.seasonMonths.length ? d.seasonMonths : null, from: null, count: 6,
      });
      if (mine !== this.previewSeq) return;
      this.preview.set(r);
      this.previewError.set(null);
      this.editorErrors.set({});
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      if (mine !== this.previewSeq) return;
      this.preview.set(null);
      const fe = problemErrors(x);
      const mineErrors: Record<string, string> = {};
      for (const [k, v] of Object.entries(fe)) {
        const m = /^triggers\[0\]\.(\w+)$/.exec(k);
        if (m) mineErrors[m[1]] = v;
      }
      this.editorErrors.set(mineErrors);
      this.previewError.set(fe['triggers'] ?? Object.values(fe)[0] ?? `${this.t.previewFailed}. ${x.problem?.detail ?? ''}`.trim());
    } finally {
      if (mine === this.previewSeq) this.previewing.set(false);
    }
  }

  // ------------------------------------------------------------------------------------------------ save, propose

  /**
   * Run 12 R4b (F808, SAF-05): the basis keys of a save. A new PM always carries them; an edit or a proposal carries them only when the person
   * changed the basis (kind, or the note of operating experience; a note-only change sends the kind with it), so an untouched basis is ABSENT
   * from the body and the server keeps the stored one. "Not stated" chosen over a stored basis sends an explicit null.
   */
  private basisInput(d: Draft, trim: (v: string) => string | null): Pick<PmScheduleInput, 'basisKind' | 'basisNote'> {
    const kind = d.basisKind || null;
    const note = kind === 'operating_experience' ? trim(d.basisNote) : null;
    const v = this.view();
    if (!v) return { basisKind: kind, basisNote: note };
    const storedKind = v.basisKind ?? null;
    const storedNote = storedKind === 'operating_experience' ? (v.basisNote ?? null) : null;
    return kind === storedKind && note === storedNote ? {} : { basisKind: kind, basisNote: note };
  }

  private input(): PmScheduleInput {
    const d = this.draft();
    const trim = (v: string) => v.trim() || null;
    const hm = numOrNull(d.hardMaxValue);
    const ea = numOrNull(d.earliestAllowedValue);
    return {
      name: trim(d.name), description: trim(d.description), kind: d.kind || null, workOrderTypeId: d.workOrderTypeId || null, priorityId: d.priorityId || null,
      checklistTemplateId: d.checklistTemplateId || null, workOrderTemplateId: d.workOrderTemplateId || null, procedureRevision: trim(d.procedureRevision),
      estimatedHours: numOrNull(d.estimatedHours), assigneeTeamId: d.assigneeTeamId || null, leadTimeDays: numOrNull(d.leadTimeDays), autoApprove: d.autoApprove || null,
      openOrderPolicy: d.consolidate ? 'consolidate' : 'create_new', seasonMonths: d.seasonMonths.length ? d.seasonMonths : null, activeFrom: d.activeFrom || null,
      activeTo: d.activeTo || null, regulated: d.regulated || d.regulatory, hardMaxValue: hm, hardMaxUnit: hm === null ? null : d.hardMaxUnit, earliestAllowedValue: ea,
      earliestAllowedUnit: ea === null ? null : d.earliestAllowedUnit, sourceCitation: trim(d.sourceCitation), intervalEffectiveDate: d.intervalEffectiveDate || null,
      hardMaxAction: d.hardMaxAction || null, earlyCompletionRule: d.earlyCompletionRule || null,
      targets: this.targets().map((t) => ({ targetType: t.targetType, assetId: t.assetId, assetClassId: t.assetClassId, locationId: t.locationId, siteId: t.siteId })),
      triggers: this.triggers().map((t) => ({ id: t.id, kind: t.kind, calendar: t.calendar, params: t.params, active: t.active })),
      parentPmScheduleId: d.parentPmScheduleId || null, exclusionRoll: d.exclusionRoll || 'forward',
      // Run 9 R1 (PEN-12): a regulated PM already keeps running; null keeps the stored value
      keepRunningWhenOutOfService: d.regulated || d.regulatory ? null : d.keepRunning,
      regulatory: d.regulatory, authority: trim(d.authority), requirementText: trim(d.requirementText), certificateRequired: d.certificateRequired,
      // Run 12 R4 (SAF-05): the note travels with operating experience only (the server keeps it for that kind only); R4b: only when changed
      ...this.basisInput(d, trim),
      // Run 15 R6 (FDA-25): always on a new PM; on an edit only when changed (an absent key keeps the stored value)
      ...completesBody(d.completesCalibrationKind, this.view()?.completesCalibrationKind, !this.view()),
      partLines: this.partLines().map((l) => ({ id: l.id, itemCode: trim(l.itemCode), description: trim(l.description), quantity: numOrNull(l.quantity), unit: trim(l.unit), partId: l.partId ?? null })),
    };
  }

  submit(): void {
    if (this.busy()) return;
    // a trigger still open in the editor is kept with the save (what is on screen is what is saved)
    if (this.editorEntered() && !this.applyTrigger()) return;
    if (this.proposeMode()) void this.propose();
    else if (!this.lockReason()) void this.save();
  }

  startPropose(): void {
    this.proposeMode.set(true);
    this.proposeAttributes.set([]);
    this.cdr.detectChanges();
    setTimeout(() => document.getElementById('pf-reason')?.focus());
  }

  /** "Propose change" beside Save: the change goes to a second person (the reason is required); nothing applies until approval. */
  proposeNow(): void {
    if (this.busy()) return;
    if (this.editorEntered() && !this.applyTrigger()) return;
    this.proposeMode.set(true);
    void this.propose();
  }

  private async save(): Promise<void> {
    const v = this.view();
    this.busy.set(true);
    try {
      const res = v
        ? await this.api.put<PmScheduleView>(`/scheduling/pm/${v.id}`, { schedule: this.input(), rowVersion: v.rowVersion, reason: this.reason().trim() || null })
        : await this.api.post<PmScheduleView>('/scheduling/pm', { id: this.newId, schedule: this.input() });
      this.done(fmt(v ? this.s.saved : this.s.created, { number: res.number }), res.id);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      const r = refusalOf(x);
      if (x.status === 409 && r.code === 'pm_proposal_required') {
        this.errors.set({});
        this.otherErrors.set([]);
        this.failure.set(null);
        this.proposeAttributes.set(Array.isArray(r.body['attributes']) ? (r.body['attributes'] as string[]) : []);
        this.proposeMode.set(true);
        setTimeout(() => document.getElementById('pf-reason')?.focus());
        return;
      }
      this.refused(x);
    } finally {
      this.busy.set(false);
    }
  }

  private async propose(): Promise<void> {
    const v = this.view();
    if (!v) return;
    const reason = this.reason().trim();
    if (!reason) {
      this.reasonError.set(this.s.reasonRequired);
      setTimeout(() => document.getElementById('pf-reason')?.focus());
      return;
    }
    this.reasonError.set(null);
    this.busy.set(true);
    try {
      await this.api.post(`/scheduling/pm/${v.id}/proposals`, { schedule: this.input(), reason, effectiveDate: null, rowVersion: v.rowVersion });
      this.done(fmt(this.s.proposed, { number: v.number }), v.id);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      const fe = problemErrors(x);
      if (fe['reason']) {
        this.reasonError.set(fe['reason']);
        return;
      }
      this.refused(x);
    } finally {
      this.busy.set(false);
    }
  }

  private done(message: string, id: string): void {
    this.dirty.clear(PM_FORM);
    this.dirty.clear(PM_TRIGGER_FORM);
    this.toast.show(message);
    void this.router.navigate(['/scheduling/pm', id]);
  }

  /** A refusal: 422 messages at their fields (the rest in the banner); a 409 or 403 with its message. */
  private refused(x: ApiError): void {
    const fe = problemErrors(x);
    // Run 15 R6 (FDA-25): 422 completes_record_requires_instrument is shown at the field, in words with the count
    const calText = completesRefusal(x);
    if (calText) fe['completesCalibrationKind'] = calText;
    const mapped: Record<string, string> = {};
    const other: string[] = [];
    const lines: Record<string, string> = {};
    const sent = this.partLines();
    for (const [k, v] of Object.entries(fe)) {
      const pl = /^partLines\[(\d+)\](?:\.(\w+))?$/.exec(k);
      if (pl) {
        const row = sent[Number(pl[1])];
        if (row && pl[2]) lines[`${row.key}.${pl[2]}`] = v;
        mapped['partLines'] ??= v;
        continue;
      }
      if (FIELD_IDS[k]) mapped[k] = v;
      else if (/^targets\[\d+\]$/.test(k)) mapped['targets'] ??= v;
      else if (/^triggers\[\d+\]/.test(k)) mapped['triggers'] ??= v;
      else other.push(v);
    }
    this.errors.set(mapped);
    this.lineErrors.set(lines);
    this.otherErrors.set(other);
    const n = Object.keys(mapped).length + other.length;
    if (n) {
      this.failure.set(n === 1 ? this.s.fixOne : fmt(this.s.fix, { count: n }));
      const first = Object.keys(FIELD_IDS).find((k) => mapped[k]);
      setTimeout(() => document.getElementById(first ? FIELD_IDS[first] : 'pf-fail')?.focus());
      return;
    }
    const r = refusalOf(x);
    this.failure.set(`${this.s.notSaved}. ${r.detail}`.trim());
    setTimeout(() => document.getElementById('pf-fail')?.focus());
  }

  cancel(): void {
    this.dirty.clear(PM_FORM);
    this.dirty.clear(PM_TRIGGER_FORM);
    const v = this.view();
    void this.router.navigate(v ? ['/scheduling/pm', v.id] : ['/scheduling/pm']);
  }
}
