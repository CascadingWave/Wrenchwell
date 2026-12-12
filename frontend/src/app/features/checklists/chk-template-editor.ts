import { ChangeDetectionStrategy, Component, DestroyRef, OnInit, computed, inject, signal } from '@angular/core';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { chk } from '../../core/strings/checklists';
import { DirtyTracker } from '../../shell/dirty';
import { Saved } from '../../shell/feedback';
import { StateBanner } from '../../shell/ui';
import { StatusBadge } from '../../shell/table/status-badge';
import { WoDialog } from '../work-orders/dialog';
import { CHK_REASON_FORM, CHK_RULE_FORM, CHK_SAFETY_FORM, CHK_STEP_FORM, CHK_TEMPLATE_FORM } from './form-keys';
import {
  AttachmentRule, BLOCK_MODES, MEANINGS, ON_FAIL, PermitTemplateView, RULE_KINDS, SAFETY_KINDS, STEP_TYPES, SafetyItemDef, StepDef, TemplateView, VersionSummary,
  VersionView, blankStep, browserZone, itemsOf, lines, numberOrNull, publishProblems, refusalMessages, stepTypeCell, versionStateLabel, zonedTime,
} from './models';

/** The step side form's entries (strings as typed). */
export interface StepDraft {
  label: string; help: string; type: string; unit: string; min: string; max: string; maxLength: string; minCount: string; meaning: string;
  options: string; failing: string; required: boolean; repeat: boolean; beforeStart: boolean; blockMode: string; onFail: string;
}

export function stepDraftOf(s: StepDef): StepDraft {
  const str = (n: number | null | undefined) => (n === null || n === undefined ? '' : String(n));
  return {
    label: s.label ?? '', help: s.helpText ?? '', type: s.stepType, unit: s.unitValueId ?? '', min: str(s.minValue), max: str(s.maxValue), maxLength: str(s.maxLength),
    minCount: str(s.minCount), meaning: s.meaning ?? '', options: (s.choices ?? []).map((c) => c.label || c.value).join('\n'),
    failing: (s.choices ?? []).filter((c) => c.fails).map((c) => c.label || c.value).join('\n'), required: s.required, repeat: s.repeatPerAsset,
    beforeStart: s.beforeStart, blockMode: s.blockMode ?? '', onFail: s.onFail || 'none',
  };
}

/** Field checks of the step side form; the publish checks (unit, two options, meaning) come at Publish (TV3). */
export function validateStep(d: StepDraft): Record<string, string> {
  const s = chk.step;
  const e: Record<string, string> = {};
  const label = d.label.trim();
  if (!label) e['label'] = s.textRequired;
  else if (label.length > 200) e['label'] = fmt(chk.common.tooLong, { max: 200 });
  if (d.help.trim().length > 500) e['help'] = fmt(chk.common.tooLong, { max: 500 });
  if (d.type === 'number') {
    const min = numberOrNull(d.min);
    const max = numberOrNull(d.max);
    if (Number.isNaN(min)) e['min'] = s.number;
    if (Number.isNaN(max)) e['max'] = s.number;
    if (min !== null && max !== null && !Number.isNaN(min) && !Number.isNaN(max) && min > max) e['max'] = s.minMax;
  }
  const whole = (v: string) => !v.trim() || (/^\d+$/.test(v.trim()) && Number(v.trim()) >= 1);
  if (d.type === 'text' && !whole(d.maxLength)) e['maxLength'] = s.whole;
  if (d.type === 'photo' && !whole(d.minCount)) e['minCount'] = s.whole;
  if (d.type === 'pick_list') {
    const opts = lines(d.options);
    if (lines(d.failing).some((f) => !opts.includes(f))) e['failing'] = s.failNotOption;
  }
  return e;
}

/** The definition saved from the side form; fields the form does not show are kept from the original. */
export function stepFromDraft(d: StepDraft, original: StepDef): StepDef {
  const n = (v: string) => { const x = numberOrNull(v); return x === null || Number.isNaN(x) ? null : x; };
  const failing = new Set(lines(d.failing));
  const t = d.type;
  return {
    ...original,
    stepType: t, label: d.label.trim(), helpText: d.help.trim() || null, required: d.required, repeatPerAsset: d.repeat, beforeStart: d.beforeStart,
    blockMode: d.beforeStart ? d.blockMode || null : null,
    unitValueId: t === 'number' ? d.unit || null : null, minValue: t === 'number' ? n(d.min) : null, maxValue: t === 'number' ? n(d.max) : null,
    meterId: t === 'number' ? (original.meterId ?? null) : null,
    maxLength: t === 'text' ? n(d.maxLength) : null, minCount: t === 'photo' ? n(d.minCount) : null, meaning: t === 'signature' ? d.meaning || null : null,
    choices: t === 'pick_list' ? lines(d.options).map((o) => ({ value: o, label: o, fails: failing.has(o) })) : null,
    onFail: t === 'check' || t === 'pick_list' || t === 'number' ? d.onFail || 'none' : 'none',
  };
}

interface SafetyDraft { kind: string; text: string; required: boolean; permitTemplateId: string; documentRevisionId: string }

type Dialog =
  | { kind: 'step'; index: number | null }
  | { kind: 'safety'; index: number | null }
  | { kind: 'rule' }
  | { kind: 'publish' }
  | { kind: 'discard' }
  | { kind: 'withdraw' };

const UUID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

/**
 * scr-chk-template-editor (/checklists/templates/new and /:id; WOM-13, spec 4 and 13): header (name, kind, description,
 * produces an inspection record), attachment rules (work order type or asset class, auto-attach each), the steps grid
 * (add, reorder, edit in a side form with the fields of 4.1 by type, remove), safety item definitions, version history
 * (older versions read-only with their state). Save draft (TV2; a new template is created as version 1 draft, TV1),
 * Publish version (TV3, checklists.approve; the screen's own checks first, then the server's list), Discard draft (TV4,
 * reason), Create new version (TV1 from the published one), Withdraw template (TV5, checklists.administer, reason).
 * Published versions are locked. Form key chk-template; the side forms have their own keys and Cancel clears them.
 */
@Component({
  selector: 'ww-chk-template-editor',
  imports: [RouterLink, StateBanner, StatusBadge, WoDialog],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`
    :host{display:block;min-width:0}
    h1{overflow-wrap:anywhere}
    td{overflow-wrap:anywhere}
    .ww-chk-sec{margin-top:var(--ww-s5)}
    .ww-chk-problems{margin:var(--ww-s2) 0 0;padding-left:var(--ww-s5)}
  `],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/checklists/templates">{{ chk.list.title }}</a></li><li aria-current="page">{{ crumb() }}</li></ol></nav>
    @if (loadError(); as e) {
      <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ e.kind === 'not-found' ? s.notFound : s.formLabel }}</h1></div></div>
      @if (e.kind !== 'not-found') { <ww-state [error]="e" [what]="chk.list.what" (retry)="load()" /> }
    } @else if (loading()) {
      <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.formLabel }}</h1></div></div>
      <div class="ww-card" role="status" aria-live="polite"><div class="ww-progress"><i></i></div><div class="ww-loading">{{ c.loading }}</div></div>
    } @else {
      <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ heading() }}</h1><p class="ww-sub">{{ s.intro }}</p></div></div>
      @if (!canChange()) {
        <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
          <div><h2>{{ s.deniedTitle }}</h2><p>{{ s.needsEdit }}</p></div></div>
      }
      @if (conflict()) {
        <div class="ww-banner ww-banner--error" role="alert" id="conflict-h" tabindex="-1"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
          <div><h2>{{ s.conflictTitle }}</h2><p>{{ s.conflictBody }}</p>
            <div class="ww-actions"><button type="button" class="ww-btn" (click)="reload()">{{ c.reload }}</button></div></div></div>
      }
      @if (problems(); as p) {
        <div class="ww-banner ww-banner--error" role="alert" id="problems-h" tabindex="-1"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
          <div><h2>{{ problemsTitle(p) }}</h2><ul class="ww-chk-problems">@for (m of p; track $index) { <li>{{ m }}</li> }</ul></div></div>
      }
      @if (failure(); as f) {
        <div class="ww-banner ww-banner--error" role="alert" id="fail-h" tabindex="-1"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
          <div><h2>{{ f.title }}</h2><p>{{ f.body }}</p></div></div>
      }
      @if (template()?.status === 'withdrawn') {
        <div class="ww-banner ww-banner--locked" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9888;</span>
          <div><h2>{{ s.withdrawnTitle }}</h2><p>{{ s.withdrawnBody }}</p></div></div>
      } @else if (version(); as v) {
        @if (v.state === 'published') {
          <div class="ww-banner ww-banner--locked" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9888;</span>
            <div><h2>{{ lockedTitle(v) }}</h2><p>{{ s.lockedBody }}</p></div></div>
        } @else if (v.state === 'superseded' || v.state === 'abandoned') {
          <div class="ww-banner ww-banner--locked" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9888;</span>
            <div><h2>{{ oldTitle(v) }}</h2><p>{{ v.state === 'superseded' ? s.supersededBody : s.abandonedBody }}</p></div></div>
        }
      }

      @let e = errors();
      <form class="ww-form" [attr.data-ww-form]="formKey" [attr.aria-label]="s.formLabel" (submit)="$event.preventDefault(); saveDraft()" (input)="changed.set(true)" (change)="changed.set(true)" novalidate>
        <div class="ww-field" [class.is-invalid]="e['name']"><label for="ct-n">{{ s.name }} <span class="ww-req">{{ c.req }}</span></label>
          <input class="ww-input" id="ct-n" name="ct-n" type="text" maxlength="200" [value]="name()" (input)="name.set($any($event.target).value)" [disabled]="!headerEditable()"
            [attr.aria-invalid]="!!e['name']" aria-describedby="ct-n-e" />
          @if (e['name']) { <span class="ww-error" id="ct-n-e">{{ e['name'] }}</span> }</div>
        <div class="ww-field"><label for="ct-k">{{ s.kind }} <span class="ww-req">{{ c.req }}</span></label>
          <select class="ww-select" id="ct-k" name="ct-k" [disabled]="!isNew() || !headerEditable()" (change)="setKind($any($event.target).value)">
            @for (k of kinds; track k) { <option [value]="k" [selected]="k === kind()">{{ kindText(k) }}</option> }
          </select></div>
        <div class="ww-field" [class.is-invalid]="e['description']"><label for="ct-d">{{ s.description }} <span class="ww-req">{{ c.opt }}</span></label>
          <textarea class="ww-textarea" id="ct-d" name="ct-d" rows="2" maxlength="2000" [value]="description()" (input)="description.set($any($event.target).value)" [disabled]="!headerEditable()"
            [attr.aria-invalid]="!!e['description']" aria-describedby="ct-d-e"></textarea>
          @if (e['description']) { <span class="ww-error" id="ct-d-e">{{ e['description'] }}</span> }</div>
        <div class="ww-field"><div class="ww-check"><input type="checkbox" id="ct-p" name="ct-p" [checked]="produces()" [disabled]="!headerEditable()" (change)="produces.set($any($event.target).checked)" aria-describedby="ct-p-h" />
          <label for="ct-p">{{ s.produces }}</label></div><span class="ww-hint" id="ct-p-h">{{ s.producesHint }}</span></div>
      </form>

      <section class="ww-chk-sec" aria-labelledby="ct-rules-h">
        <h2 id="ct-rules-h">{{ s.appliesTo }}</h2>
        <p class="ww-hint">{{ s.appliesHint }}</p>
        @if (rules().length) {
          <ul class="ww-list">
            @for (r of rules(); track $index) {
              <li>{{ ruleText(r) }} @if (headerEditable()) { <button type="button" class="ww-btn ww-btn-sm" [attr.aria-label]="removeRuleName(r)" (click)="removeRule($index)">{{ s.remove }}</button> }</li>
            }
          </ul>
        } @else { <p class="ww-muted">{{ s.noRules }}</p> }
        @if (headerEditable()) { <div class="ww-actions"><button type="button" class="ww-btn" (click)="openRule()">{{ s.addRule }}</button></div> }
      </section>

      <section class="ww-chk-sec" aria-labelledby="ct-steps-h">
        <h2 id="ct-steps-h">{{ s.stepsH }}</h2>
        <p>{{ versionLine() }}</p>
        @if (steps().length) {
          <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ s.stepsCaption }}</caption>
            <thead><tr><th scope="col">{{ s.colNo }}</th><th scope="col">{{ s.colText }}</th><th scope="col">{{ s.colType }}</th><th scope="col">{{ s.colRequired }}</th>
              <th scope="col">{{ s.colOnFail }}</th><th scope="col"><span class="ww-sr">{{ c.actions }}</span></th></tr></thead>
            <tbody>@for (st of steps(); track $index; let i = $index, last = $last) {
              <tr><td>{{ i + 1 }}</td><td>{{ st.label }}</td><td>{{ typeCell(st) }}</td><td>{{ st.required ? c.yes : c.no }}</td><td>{{ onFailText(st) }}</td>
                <td><div class="ww-rowact">
                  <button type="button" class="ww-btn ww-btn-sm" [disabled]="!editable() || i === 0" [attr.aria-label]="nameOf(s.upName, i)" (click)="move(i, -1)">{{ s.up }}</button>
                  <button type="button" class="ww-btn ww-btn-sm" [disabled]="!editable() || last" [attr.aria-label]="nameOf(s.downName, i)" (click)="move(i, 1)">{{ s.down }}</button>
                  <button type="button" class="ww-btn ww-btn-sm" [disabled]="!editable()" [attr.aria-label]="nameOf(s.editName, i)" (click)="openStep(i)">{{ c.edit }}</button>
                  <button type="button" class="ww-btn ww-btn-sm" [disabled]="!editable()" [attr.aria-label]="nameOf(s.removeName, i)" (click)="removeStep(i)">{{ s.remove }}</button>
                </div></td></tr>
            }</tbody></table></div>
          <p class="ww-hint">{{ stepCount() }}</p>
        } @else { <p class="ww-muted">{{ s.noSteps }}</p> }
        <div class="ww-actions"><button type="button" class="ww-btn" [disabled]="!editable()" (click)="openStep(null)">{{ s.addStep }}</button></div>
      </section>

      <section class="ww-chk-sec" aria-labelledby="ct-safety-h">
        <h2 id="ct-safety-h">{{ s.safetyH }}</h2>
        @if (safety().length) {
          <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ s.safetyCaption }}</caption>
            <thead><tr><th scope="col">{{ s.colNo }}</th><th scope="col">{{ s.colKind }}</th><th scope="col">{{ s.colItem }}</th><th scope="col">{{ s.colRequired }}</th><th scope="col"><span class="ww-sr">{{ c.actions }}</span></th></tr></thead>
            <tbody>@for (x of safety(); track $index; let i = $index) {
              <tr><td>{{ i + 1 }}</td><td>{{ safetyKind(x.kind) }}</td><td>{{ x.text }}</td><td>{{ x.required ? c.yes : c.no }}</td>
                <td><div class="ww-rowact">
                  <button type="button" class="ww-btn ww-btn-sm" [disabled]="!editable()" [attr.aria-label]="nameOf(s.editItem, i)" (click)="openSafety(i)">{{ c.edit }}</button>
                  <button type="button" class="ww-btn ww-btn-sm" [disabled]="!editable()" [attr.aria-label]="nameOf(s.removeItem, i)" (click)="removeSafety(i)">{{ s.remove }}</button>
                </div></td></tr>
            }</tbody></table></div>
        } @else { <p class="ww-muted">{{ s.noSafety }}</p> }
        <div class="ww-actions"><button type="button" class="ww-btn" [disabled]="!editable()" (click)="openSafety(null)">{{ s.addSafety }}</button></div>
      </section>

      @if (busy()) { <div role="status" class="ww-loading">{{ c.saving }}</div> }
      <div class="ww-formfoot">
        @if (editable()) {
          <button class="ww-btn" type="button" [disabled]="busy()" (click)="saveDraft()">{{ s.saveDraft }}</button>
          @if (!isNew()) {
            @if (canApprove) { <button class="ww-btn ww-btn--primary" type="button" [disabled]="busy()" (click)="openDialog({ kind: 'publish' })">{{ s.publish }}</button> }
            @else { <button class="ww-btn ww-btn--primary" type="button" disabled aria-describedby="ct-pub-why">{{ s.publish }}</button><span class="ww-hint" id="ct-pub-why">{{ s.needsApprove }}</span> }
            <button class="ww-btn ww-btn--danger" type="button" [disabled]="busy()" (click)="openDialog({ kind: 'discard' })">{{ s.discard }}</button>
          }
        } @else if (canNewVersion()) {
          <button class="ww-btn ww-btn--primary" type="button" [disabled]="busy()" (click)="newVersion()">{{ s.newVersion }}</button>
        }
        @if (openDraft(); as od) { <button class="ww-btn" type="button" (click)="show(od.id)">{{ openDraftText(od) }}</button> }
        @if (canWithdraw()) { <button class="ww-btn ww-btn--danger" type="button" [disabled]="busy()" (click)="openDialog({ kind: 'withdraw' })">{{ s.withdraw }}</button> }
        <a class="ww-btn" routerLink="/checklists/templates">{{ c.back }}</a>
      </div>

      @if (template(); as t) {
        <section class="ww-chk-sec" aria-labelledby="ct-hist-h">
          <h2 id="ct-hist-h">{{ s.history }}</h2>
          <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ s.historyCaption }}</caption>
            <thead><tr><th scope="col">{{ s.colVersion }}</th><th scope="col">{{ s.colState }}</th><th scope="col">{{ s.colPublishedAt }}</th><th scope="col">{{ s.colNote }}</th><th scope="col"><span class="ww-sr">{{ c.actions }}</span></th></tr></thead>
            <tbody>@for (h of history(); track h.id) {
              <tr><td>v{{ h.versionNo }}</td><td><ww-status-badge [label]="stateText(h.state)" [tone]="stateTone(h.state)" /></td><td>{{ time(h.publishedAt) }}</td><td>{{ h.changeNote ?? c.dash }}</td>
                <td>@if (h.id === version()?.id) { <span>{{ s.viewing }}</span> } @else { <button type="button" class="ww-btn ww-btn-sm" (click)="show(h.id)">{{ viewText(h) }}</button> }</td></tr>
            }</tbody></table></div>
          <p class="ww-hint">{{ zoneText }}</p>
        </section>
      }
    }

    @if (dialog(); as dlg) {
      @if (dlg.kind === 'step') {
        @let se = stepErrors();
        @let sd = stepDraft();
        <ww-wo-dialog [heading]="stepTitle(dlg.index)" (dismissed)="closeDialog(stepKey)">
          <form class="ww-form" [attr.data-ww-form]="stepKey" [attr.aria-label]="st.formLabel" (submit)="$event.preventDefault(); saveStep(dlg.index)" novalidate>
            <div class="ww-field" [class.is-invalid]="se['label']"><label for="cs-t">{{ st.text }} <span class="ww-req">{{ c.req }}</span></label>
              <input class="ww-input" id="cs-t" name="cs-t" type="text" maxlength="200" [value]="sd.label" (input)="setStep('label', $any($event.target).value)" [attr.aria-invalid]="!!se['label']" aria-describedby="cs-t-e" />
              @if (se['label']) { <span class="ww-error" id="cs-t-e">{{ se['label'] }}</span> }</div>
            <div class="ww-field"><label for="cs-ty">{{ st.type }} <span class="ww-req">{{ c.req }}</span></label>
              <select class="ww-select" id="cs-ty" name="cs-ty" (change)="setStep('type', $any($event.target).value)">
                @for (t of stepTypes; track t) { <option [value]="t" [selected]="t === sd.type">{{ typeWord(t) }}</option> }
              </select></div>
            @if (sd.type === 'number') {
              <div class="ww-field"><label for="cs-u">{{ st.unit }} <span class="ww-req">{{ c.req }}</span></label>
                <select class="ww-select" id="cs-u" name="cs-u" (change)="setStep('unit', $any($event.target).value)" aria-describedby="cs-u-h">
                  <option value="" [selected]="!sd.unit">{{ st.chooseUnit }}</option>
                  @for (u of units(); track u.id) { <option [value]="u.id" [selected]="u.id === sd.unit">{{ u.label }}</option> }
                </select>
                @if (!units().length) { <span class="ww-hint" id="cs-u-h">{{ st.noUnits }}</span> }</div>
              <div class="ww-field" [class.is-invalid]="se['min']"><label for="cs-min">{{ st.min }} <span class="ww-req">{{ c.opt }}</span></label>
                <input class="ww-input" id="cs-min" name="cs-min" type="text" inputmode="decimal" maxlength="30" [value]="sd.min" (input)="setStep('min', $any($event.target).value)" [attr.aria-invalid]="!!se['min']" aria-describedby="cs-range-h cs-min-e" />
                @if (se['min']) { <span class="ww-error" id="cs-min-e">{{ se['min'] }}</span> }</div>
              <div class="ww-field" [class.is-invalid]="se['max']"><label for="cs-max">{{ st.max }} <span class="ww-req">{{ c.opt }}</span></label>
                <input class="ww-input" id="cs-max" name="cs-max" type="text" inputmode="decimal" maxlength="30" [value]="sd.max" (input)="setStep('max', $any($event.target).value)" [attr.aria-invalid]="!!se['max']" aria-describedby="cs-range-h cs-max-e" />
                @if (se['max']) { <span class="ww-error" id="cs-max-e">{{ se['max'] }}</span> }
                <span class="ww-hint" id="cs-range-h">{{ st.rangeHint }}</span></div>
            }
            @if (sd.type === 'text') {
              <div class="ww-field" [class.is-invalid]="se['maxLength']"><label for="cs-ml">{{ st.maxLength }} <span class="ww-req">{{ c.opt }}</span></label>
                <input class="ww-input" id="cs-ml" name="cs-ml" type="text" inputmode="numeric" maxlength="6" [value]="sd.maxLength" (input)="setStep('maxLength', $any($event.target).value)" [attr.aria-invalid]="!!se['maxLength']" aria-describedby="cs-ml-e" />
                @if (se['maxLength']) { <span class="ww-error" id="cs-ml-e">{{ se['maxLength'] }}</span> }</div>
            }
            @if (sd.type === 'photo') {
              <div class="ww-field" [class.is-invalid]="se['minCount']"><label for="cs-mc">{{ st.minCount }} <span class="ww-req">{{ c.opt }}</span></label>
                <input class="ww-input" id="cs-mc" name="cs-mc" type="text" inputmode="numeric" maxlength="3" [value]="sd.minCount" (input)="setStep('minCount', $any($event.target).value)" [attr.aria-invalid]="!!se['minCount']" aria-describedby="cs-mc-e" />
                @if (se['minCount']) { <span class="ww-error" id="cs-mc-e">{{ se['minCount'] }}</span> }</div>
            }
            @if (sd.type === 'signature') {
              <div class="ww-field"><label for="cs-me">{{ st.meaning }} <span class="ww-req">{{ c.req }}</span></label>
                <select class="ww-select" id="cs-me" name="cs-me" (change)="setStep('meaning', $any($event.target).value)">
                  <option value="" [selected]="!sd.meaning">{{ st.chooseMeaning }}</option>
                  @for (m of meanings; track m) { <option [value]="m" [selected]="m === sd.meaning">{{ meaningWord(m) }}</option> }
                </select></div>
            }
            @if (sd.type === 'pick_list') {
              <div class="ww-field"><label for="cs-o">{{ st.options }} <span class="ww-req">{{ c.req }}</span></label>
                <textarea class="ww-textarea" id="cs-o" name="cs-o" rows="3" maxlength="2000" [value]="sd.options" (input)="setStep('options', $any($event.target).value)" aria-describedby="cs-o-h"></textarea>
                <span class="ww-hint" id="cs-o-h">{{ st.optionsHint }}</span></div>
              <div class="ww-field" [class.is-invalid]="se['failing']"><label for="cs-f">{{ st.failing }} <span class="ww-req">{{ c.opt }}</span></label>
                <textarea class="ww-textarea" id="cs-f" name="cs-f" rows="2" maxlength="2000" [value]="sd.failing" (input)="setStep('failing', $any($event.target).value)" [attr.aria-invalid]="!!se['failing']" aria-describedby="cs-f-h cs-f-e"></textarea>
                <span class="ww-hint" id="cs-f-h">{{ st.failingHint }}</span>
                @if (se['failing']) { <span class="ww-error" id="cs-f-e">{{ se['failing'] }}</span> }</div>
            }
            <div class="ww-field" [class.is-invalid]="se['help']"><label for="cs-h">{{ st.help }} <span class="ww-req">{{ c.opt }}</span></label>
              <textarea class="ww-textarea" id="cs-h" name="cs-h" rows="2" maxlength="500" [value]="sd.help" (input)="setStep('help', $any($event.target).value)" [attr.aria-invalid]="!!se['help']" aria-describedby="cs-h-e"></textarea>
              @if (se['help']) { <span class="ww-error" id="cs-h-e">{{ se['help'] }}</span> }</div>
            <div class="ww-field"><div class="ww-check"><input type="checkbox" id="cs-rq" name="cs-rq" [checked]="sd.required" (change)="flagStep('required', $any($event.target).checked)" /><label for="cs-rq">{{ st.required }}</label></div></div>
            <div class="ww-field"><div class="ww-check"><input type="checkbox" id="cs-rp" name="cs-rp" [checked]="sd.repeat" (change)="flagStep('repeat', $any($event.target).checked)" /><label for="cs-rp">{{ st.repeat }}</label></div></div>
            <div class="ww-field"><div class="ww-check"><input type="checkbox" id="cs-bs" name="cs-bs" [checked]="sd.beforeStart" (change)="flagStep('beforeStart', $any($event.target).checked)" /><label for="cs-bs">{{ st.beforeStart }}</label></div></div>
            @if (sd.beforeStart) {
              <div class="ww-field"><label for="cs-bm">{{ st.blockMode }} <span class="ww-req">{{ c.req }}</span></label>
                <select class="ww-select" id="cs-bm" name="cs-bm" (change)="setStep('blockMode', $any($event.target).value)">
                  <option value="" [selected]="!sd.blockMode">{{ st.chooseBlock }}</option>
                  @for (b of blockModes; track b) { <option [value]="b" [selected]="b === sd.blockMode">{{ blockWord(b) }}</option> }
                </select></div>
            }
            @if (sd.type === 'check' || sd.type === 'pick_list' || sd.type === 'number') {
              <div class="ww-field"><label for="cs-of">{{ st.onFail }} <span class="ww-req">{{ c.opt }}</span></label>
                <select class="ww-select" id="cs-of" name="cs-of" (change)="setStep('onFail', $any($event.target).value)" aria-describedby="cs-of-h">
                  @for (o of onFails; track o) { <option [value]="o" [selected]="o === sd.onFail">{{ onFailWord(o) }}</option> }
                </select><span class="ww-hint" id="cs-of-h">{{ st.onFailHint }}</span></div>
            }
            <div class="ww-formfoot">
              <button class="ww-btn ww-btn--primary" type="submit">{{ st.save }}</button>
              <button class="ww-btn" type="button" (click)="closeDialog(stepKey)">{{ c.cancel }}</button>
            </div>
          </form>
        </ww-wo-dialog>
      } @else if (dlg.kind === 'safety') {
        @let fe = safetyErrors();
        @let fd = safetyDraft();
        <ww-wo-dialog [heading]="safetyTitle(dlg.index)" (dismissed)="closeDialog(safetyKey)">
          <form class="ww-form" [attr.data-ww-form]="safetyKey" [attr.aria-label]="sf.formLabel" (submit)="$event.preventDefault(); saveSafety(dlg.index)" novalidate>
            <div class="ww-field"><label for="cy-k">{{ sf.kind }} <span class="ww-req">{{ c.req }}</span></label>
              <select class="ww-select" id="cy-k" name="cy-k" (change)="setSafety('kind', $any($event.target).value)">
                @for (k of safetyKinds; track k) { <option [value]="k" [selected]="k === fd.kind">{{ safetyKind(k) }}</option> }
              </select></div>
            <div class="ww-field" [class.is-invalid]="fe['text']"><label for="cy-t">{{ sf.text }} <span class="ww-req">{{ c.req }}</span></label>
              <input class="ww-input" id="cy-t" name="cy-t" type="text" maxlength="500" [value]="fd.text" (input)="setSafety('text', $any($event.target).value)" [attr.aria-invalid]="!!fe['text']" aria-describedby="cy-t-e" />
              @if (fe['text']) { <span class="ww-error" id="cy-t-e">{{ fe['text'] }}</span> }</div>
            @if (fd.kind === 'permit') {
              <div class="ww-field" [class.is-invalid]="fe['permit']"><label for="cy-p">{{ sf.permit }} <span class="ww-req">{{ c.req }}</span></label>
                <select class="ww-select" id="cy-p" name="cy-p" (change)="setSafety('permitTemplateId', $any($event.target).value)" [attr.aria-invalid]="!!fe['permit']" aria-describedby="cy-p-e">
                  <option value="" [selected]="!fd.permitTemplateId">{{ sf.choosePermit }}</option>
                  @for (p of permits(); track p.id) { <option [value]="p.id" [selected]="p.id === fd.permitTemplateId">{{ p.name }}</option> }
                </select>
                @if (fe['permit']) { <span class="ww-error" id="cy-p-e">{{ fe['permit'] }}</span> }</div>
            }
            @if (fd.kind === 'loto') {
              <div class="ww-field" [class.is-invalid]="fe['revision']"><label for="cy-r">{{ sf.revision }} <span class="ww-req">{{ c.req }}</span></label>
                <input class="ww-input ww-mono" id="cy-r" name="cy-r" type="text" maxlength="36" [value]="fd.documentRevisionId" (input)="setSafety('documentRevisionId', $any($event.target).value)"
                  [attr.aria-invalid]="!!fe['revision']" aria-describedby="cy-r-h cy-r-e" />
                <span class="ww-hint" id="cy-r-h">{{ sf.revisionHint }}</span>
                @if (fe['revision']) { <span class="ww-error" id="cy-r-e">{{ fe['revision'] }}</span> }</div>
            }
            <div class="ww-field"><div class="ww-check"><input type="checkbox" id="cy-rq" name="cy-rq" [checked]="fd.required" (change)="safetyDraft.set({ kind: fd.kind, text: fd.text, required: $any($event.target).checked, permitTemplateId: fd.permitTemplateId, documentRevisionId: fd.documentRevisionId })" />
              <label for="cy-rq">{{ sf.required }}</label></div></div>
            <div class="ww-formfoot">
              <button class="ww-btn ww-btn--primary" type="submit">{{ sf.save }}</button>
              <button class="ww-btn" type="button" (click)="closeDialog(safetyKey)">{{ c.cancel }}</button>
            </div>
          </form>
        </ww-wo-dialog>
      } @else if (dlg.kind === 'rule') {
        <ww-wo-dialog [heading]="s.addRule" (dismissed)="closeDialog(ruleKey)">
          <form class="ww-form" [attr.data-ww-form]="ruleKey" (submit)="$event.preventDefault(); saveRule()" novalidate>
            <div class="ww-field"><label for="cr-k">{{ s.ruleKind }} <span class="ww-req">{{ c.req }}</span></label>
              <select class="ww-select" id="cr-k" name="cr-k" (change)="ruleKind.set($any($event.target).value); ruleTarget.set('')">
                @for (k of ruleKinds; track k) { <option [value]="k" [selected]="k === ruleKind()">{{ ruleKindWord(k) }}</option> }
              </select></div>
            <div class="ww-field" [class.is-invalid]="ruleError()"><label for="cr-t">{{ s.ruleTarget }} <span class="ww-req">{{ c.req }}</span></label>
              <select class="ww-select" id="cr-t" name="cr-t" (change)="ruleTarget.set($any($event.target).value)" [attr.aria-invalid]="!!ruleError()" aria-describedby="cr-t-e">
                <option value="" [selected]="!ruleTarget()">{{ s.chooseTarget }}</option>
                @for (o of ruleOptions(); track o.id) { <option [value]="o.id" [selected]="o.id === ruleTarget()">{{ o.name }}</option> }
              </select>
              @if (ruleKind() === 'pack_flag' && !ruleOptions().length) { <span class="ww-hint">{{ noFlagsHint }}</span> }
              @if (ruleError()) { <span class="ww-error" id="cr-t-e">{{ ruleError() }}</span> }</div>
            <div class="ww-field"><div class="ww-check"><input type="checkbox" id="cr-a" name="cr-a" [checked]="ruleAuto()" (change)="ruleAuto.set($any($event.target).checked)" /><label for="cr-a">{{ s.ruleAuto }}</label></div></div>
            <div class="ww-formfoot">
              <button class="ww-btn ww-btn--primary" type="submit">{{ s.addRule }}</button>
              <button class="ww-btn" type="button" (click)="closeDialog(ruleKey)">{{ c.cancel }}</button>
            </div>
          </form>
        </ww-wo-dialog>
      } @else if (dlg.kind === 'publish') {
        <ww-wo-dialog [heading]="publishTitle()" [intro]="s.publishBody" (dismissed)="closeDialog()">
          <div class="ww-formfoot">
            <button class="ww-btn ww-btn--primary" type="button" [disabled]="busy()" (click)="publish()">{{ s.publishConfirm }}</button>
            <button class="ww-btn" type="button" (click)="closeDialog()">{{ c.cancel }}</button>
          </div>
        </ww-wo-dialog>
      } @else {
        <ww-wo-dialog [heading]="dlg.kind === 'discard' ? discardTitle() : withdrawTitle()" [intro]="dlg.kind === 'discard' ? s.discardBody : s.withdrawBody" (dismissed)="closeDialog(reasonKey)">
          <form class="ww-form" [attr.data-ww-form]="reasonKey" (submit)="$event.preventDefault(); dlg.kind === 'discard' ? discard() : withdraw()" novalidate>
            <div class="ww-field" [class.is-invalid]="reasonError()"><label for="cx-r">{{ c.reasonLabel }} <span class="ww-req">{{ c.req }}</span></label>
              <textarea class="ww-textarea" id="cx-r" name="cx-r" rows="2" maxlength="500" [value]="reason()" (input)="reason.set($any($event.target).value)" [attr.aria-invalid]="!!reasonError()" aria-describedby="cx-r-e"></textarea>
              @if (reasonError()) { <span class="ww-error" id="cx-r-e">{{ reasonError() }}</span> }</div>
            <div class="ww-formfoot">
              <button class="ww-btn ww-btn--danger" type="submit" [disabled]="busy()">{{ dlg.kind === 'discard' ? s.discard : s.withdraw }}</button>
              <button class="ww-btn" type="button" (click)="closeDialog(reasonKey)">{{ c.cancel }}</button>
            </div>
          </form>
        </ww-wo-dialog>
      }
    }
  `,
})
export class ChecklistTemplateEditorPage implements OnInit {
  readonly chk = chk;
  readonly s = chk.editor;
  readonly st = chk.step;
  readonly sf = chk.safety;
  readonly c = chk.common;
  readonly formKey = CHK_TEMPLATE_FORM;
  readonly stepKey = CHK_STEP_FORM;
  readonly safetyKey = CHK_SAFETY_FORM;
  readonly ruleKey = CHK_RULE_FORM;
  readonly reasonKey = CHK_REASON_FORM;
  readonly kinds = ['checklist', 'inspection'];
  readonly stepTypes = STEP_TYPES;
  readonly meanings = MEANINGS;
  readonly blockModes = BLOCK_MODES;
  readonly onFails = ON_FAIL;
  readonly safetyKinds = SAFETY_KINDS;
  readonly ruleKinds = RULE_KINDS;
  private readonly api = inject(Api);
  private readonly session = inject(Session);
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly dirty = inject(DirtyTracker);
  private readonly saved = inject(Saved);
  private readonly destroyRef = inject(DestroyRef);
  readonly canCreate = this.session.can('checklists.create');
  readonly canEdit = this.session.can('checklists.edit');
  readonly canApprove = this.session.can('checklists.approve');
  readonly canAdmin = this.session.can('checklists.administer');
  private readonly zone = browserZone();
  readonly zoneText = fmt(chk.editor.zone, { zone: this.zone });

  readonly id = signal<string | null>(null);
  readonly loading = signal(true);
  readonly loadError = signal<ApiError | null>(null);
  readonly template = signal<TemplateView | null>(null);
  readonly version = signal<VersionView | null>(null);
  readonly name = signal('');
  readonly kind = signal('checklist');
  readonly description = signal('');
  readonly produces = signal(false);
  readonly rules = signal<AttachmentRule[]>([]);
  readonly steps = signal<StepDef[]>([]);
  readonly safety = signal<SafetyItemDef[]>([]);
  /** Local edits not yet saved (header, rules, steps or safety items). */
  readonly changed = signal(false);
  readonly errors = signal<Record<string, string>>({});
  readonly problems = signal<string[] | null>(null);
  readonly failure = signal<{ title: string; body: string } | null>(null);
  readonly conflict = signal(false);
  readonly busy = signal(false);
  readonly units = signal<{ id: string; label: string }[]>([]);
  readonly permits = signal<PermitTemplateView[]>([]);
  readonly types = signal<{ id: string; name: string }[] | null>(null);
  readonly classes = signal<{ id: string; name: string }[] | null>(null);
  readonly dialog = signal<Dialog | null>(null);
  readonly stepDraft = signal<StepDraft>(stepDraftOf(blankStep()));
  readonly stepErrors = signal<Record<string, string>>({});
  readonly safetyDraft = signal<SafetyDraft>({ kind: 'hazard', text: '', required: true, permitTemplateId: '', documentRevisionId: '' });
  readonly safetyErrors = signal<Record<string, string>>({});
  readonly ruleKind = signal<string>('work_order_type');
  readonly ruleTarget = signal('');
  readonly ruleAuto = signal(false);
  readonly ruleError = signal<string | null>(null);
  readonly reason = signal('');
  readonly reasonError = signal<string | null>(null);

  readonly isNew = computed(() => this.id() === null);
  readonly canChange = computed(() => (this.isNew() ? this.canCreate : this.canEdit || this.canApprove || this.canAdmin || this.canCreate));
  /** The shown version can be changed: a new template, or a draft of an active template, with create/edit. */
  readonly editable = computed(() => {
    if (this.isNew()) return this.canCreate;
    const v = this.version();
    return !!v && v.state === 'draft' && this.template()?.status !== 'withdrawn' && (this.canEdit || this.canCreate);
  });
  /** The header (name, description, rules) is changed with the draft: only while a draft is shown. */
  readonly headerEditable = computed(() => this.editable());
  readonly history = computed(() => [...(this.template()?.versions ?? [])].sort((a, b) => b.versionNo - a.versionNo));
  readonly openDraft = computed(() => {
    const d = this.template()?.versions.find((v) => v.state === 'draft');
    return d && d.id !== this.version()?.id ? d : null;
  });
  readonly canNewVersion = computed(() => {
    const v = this.version();
    return (this.canEdit || this.canCreate) && !!v && v.state === 'published' && this.template()?.status !== 'withdrawn' && !this.template()?.versions.some((x) => x.state === 'draft');
  });
  readonly canWithdraw = computed(() => this.canAdmin && !this.isNew() && !!this.template() && this.template()!.status !== 'withdrawn');
  /** Run 9 R6 (PEN-43): the asset flags (pack flag definitions with their ids). No route lists them with ids yet, so the list stays empty (API gap). */
  readonly flags = signal<{ id: string; name: string }[]>([]);
  readonly ruleOptions = computed(() => (this.ruleKind() === 'asset_class' ? (this.classes() ?? []) : this.ruleKind() === 'pack_flag' ? this.flags() : (this.types() ?? [])));
  readonly noFlagsHint = 'No asset flags can be listed here yet. Rules by asset flag already on the template are kept.';

  heading = () => (this.isNew() ? this.s.newTitle : this.template()?.name ?? this.s.formLabel);
  crumb = () => (this.isNew() ? this.s.crumbNew : this.template()?.name ?? '');
  kindText = (k: string) => chk.kind[k] ?? k;
  typeWord = (t: string) => chk.stepType[t] ?? t;
  meaningWord = (m: string) => this.st.meanings[m] ?? m;
  blockWord = (b: string) => this.st.blockModes[b] ?? b;
  onFailWord = (o: string) => this.st.onFails[o] ?? o;
  safetyKind = (k: string) => this.s.safetyKinds[k] ?? k;
  ruleKindWord = (k: string) => (k === 'pack_flag' ? 'Asset flag' : this.s.ruleKinds[k] ?? k);
  stateText = (st: string) => versionStateLabel(st);
  stateTone = (st: string) => (st === 'published' ? 'success' : st === 'draft' ? 'warning' : 'neutral') as 'success' | 'warning' | 'neutral';
  time = (iso: string | null | undefined) => zonedTime(iso, this.zone);
  nameOf = (template: string, i: number) => fmt(template, { n: i + 1 });
  stepCount = () => fmt(this.s.stepCount, { count: this.steps().length });
  lockedTitle = (v: VersionView) => fmt(this.s.lockedTitle, { v: v.versionNo });
  oldTitle = (v: VersionView) => fmt(v.state === 'superseded' ? this.s.supersededTitle : this.s.abandonedTitle, { v: v.versionNo });
  viewText = (h: VersionSummary) => fmt(this.s.viewVersion, { v: h.versionNo });
  openDraftText = (d: VersionSummary) => fmt(this.s.openDraftLink, { v: d.versionNo });
  stepTitle = (i: number | null) => (i === null ? this.st.addTitle : fmt(this.st.editTitle, { n: i + 1 }));
  safetyTitle = (i: number | null) => (i === null ? this.sf.addTitle : fmt(this.sf.editTitle, { n: i + 1 }));
  publishTitle = () => fmt(this.s.publishTitle, { name: this.template()?.name ?? this.name(), v: this.version()?.versionNo ?? 1 });
  discardTitle = () => fmt(this.s.discardTitle, { v: this.version()?.versionNo ?? 1 });
  withdrawTitle = () => fmt(this.s.withdrawTitle, { name: this.template()?.name ?? '' });
  problemsTitle = (p: string[]) => (p.length === 1 ? this.s.fixPublishOne : fmt(this.s.fixPublish, { count: p.length }));
  onFailText = (st: StepDef) => this.s.onFail[st.onFail] ?? this.c.dash;
  unitName = (id: string | null | undefined) => this.units().find((u) => u.id === id)?.label ?? '';
  typeCell = (st: StepDef) => stepTypeCell(st, this.unitName);

  versionLine(): string {
    const v = this.version();
    return v ? fmt(this.s.versionLine, { state: versionStateLabel(v.state), v: v.versionNo }) : this.s.versionNew;
  }

  ruleText(r: AttachmentRule): string {
    const list = r.targetKind === 'asset_class' ? this.classes() : r.targetKind === 'work_order_type' ? this.types() : r.targetKind === 'pack_flag' ? this.flags() : null;
    const target = r.targetLabel ?? r.targetName ?? list?.find((x) => x.id === r.targetId)?.name ?? r.targetId;
    return fmt(this.s.ruleText, { kind: this.ruleKindWord(r.targetKind), target, how: r.autoAttach ? this.s.ruleAutoYes : this.s.ruleAutoNo });
  }

  removeRuleName = (r: AttachmentRule) => fmt(this.s.removeRule, { name: this.ruleText(r) });

  ngOnInit(): void {
    if (this.session.can('meters.view')) {
      void this.api.get<{ units: { id: string; label: string; active: boolean }[] }>('/meters/lookups').then(
        (l) => this.units.set((l.units ?? []).filter((u) => u.active !== false).map((u) => ({ id: u.id, label: u.label }))),
        () => undefined,
      );
    }
    const sub = this.route.paramMap.subscribe((p) => {
      const id = p.get('id');
      this.id.set(id && UUID.test(id) ? id : null);
      void this.load();
    });
    this.destroyRef.onDestroy(() => sub.unsubscribe());
  }

  reload(): void {
    this.dirty.clear(this.formKey);
    this.conflict.set(false);
    void this.load(this.version()?.id ?? null);
  }

  /** Loads the template and the version to show: the asked one, else the open draft, else the current published one. */
  async load(versionId: string | null = null): Promise<void> {
    this.loadError.set(null);
    this.problems.set(null);
    this.failure.set(null);
    this.errors.set({});
    const id = this.id();
    if (!id) {
      this.template.set(null);
      this.version.set(null);
      this.loading.set(false);
      return;
    }
    if (!this.template()) this.loading.set(true);
    try {
      const t = await this.api.get<TemplateView>(`/checklists/templates/${id}`);
      const versions = t.versions ?? [];
      const pick = versions.find((v) => v.id === versionId) ?? versions.find((v) => v.state === 'draft') ?? versions.find((v) => v.id === t.currentVersionId)
        ?? [...versions].sort((a, b) => b.versionNo - a.versionNo)[0];
      const v = pick ? await this.api.get<VersionView>(`/checklists/templates/${id}/versions/${pick.id}`) : null;
      this.template.set({ ...t, versions });
      this.version.set(v);
      this.name.set(t.name);
      this.kind.set(t.kind);
      this.description.set(t.description ?? '');
      this.produces.set(!!t.producesInspectionRecord);
      this.rules.set([...(t.attachments ?? [])]);
      this.steps.set([...(v?.steps ?? [])].sort((a, b) => (a.sequence ?? 0) - (b.sequence ?? 0)));
      this.safety.set([...(v?.safetyItems ?? [])]);
      this.changed.set(false);
      if (t.attachments?.length) void this.loadTargets();
    } catch (x) {
      this.loadError.set(x as ApiError);
    } finally {
      this.loading.set(false);
    }
  }

  show(versionId: string): void {
    void this.load(versionId);
  }

  setKind(k: string): void {
    this.kind.set(k);
    if (k === 'inspection') this.produces.set(true);
  }

  /** The editor form counts as changed after a step, safety item or rule change made in a side form. */
  private markChanged(): void {
    this.changed.set(true);
    document.querySelector(`form[data-ww-form="${this.formKey}"]`)?.dispatchEvent(new Event('change', { bubbles: true }));
  }

  // ---------- steps ----------

  openStep(index: number | null): void {
    this.stepDraft.set(stepDraftOf(index === null ? blankStep() : this.steps()[index]));
    this.stepErrors.set({});
    this.dialog.set({ kind: 'step', index });
  }

  setStep(key: keyof StepDraft, value: string): void {
    this.stepDraft.update((d) => ({ ...d, [key]: value }));
  }

  flagStep(key: 'required' | 'repeat' | 'beforeStart', value: boolean): void {
    this.stepDraft.update((d) => ({ ...d, [key]: value }));
  }

  saveStep(index: number | null): void {
    const d = this.stepDraft();
    const errs = validateStep(d);
    this.stepErrors.set(errs);
    if (Object.keys(errs).length) {
      setTimeout(() => (document.querySelector('[role="dialog"] [aria-invalid="true"]') as HTMLElement | null)?.focus());
      return;
    }
    const def = stepFromDraft(d, index === null ? blankStep() : this.steps()[index]);
    this.steps.update((list) => (index === null ? [...list, def] : list.map((x, i) => (i === index ? def : x))));
    this.closeDialog(this.stepKey);
    this.markChanged();
  }

  move(i: number, by: number): void {
    const j = i + by;
    const list = [...this.steps()];
    if (j < 0 || j >= list.length) return;
    [list[i], list[j]] = [list[j], list[i]];
    this.steps.set(list);
    this.markChanged();
  }

  removeStep(i: number): void {
    this.steps.update((list) => list.filter((_, k) => k !== i));
    this.markChanged();
  }

  // ---------- safety items ----------

  openSafety(index: number | null): void {
    const x = index === null ? null : this.safety()[index];
    this.safetyDraft.set({ kind: x?.kind ?? 'hazard', text: x?.text ?? '', required: x?.required ?? true, permitTemplateId: x?.permitTemplateId ?? '', documentRevisionId: x?.documentRevisionId ?? '' });
    this.safetyErrors.set({});
    this.dialog.set({ kind: 'safety', index });
    if (!this.permits().length) {
      void this.api.get<unknown>('/checklists/permit-templates').then((b) => this.permits.set(itemsOf<PermitTemplateView>(b).filter((p) => p.active)), () => undefined);
    }
  }

  setSafety(key: keyof SafetyDraft, value: string): void {
    this.safetyDraft.update((d) => ({ ...d, [key]: value }));
  }

  saveSafety(index: number | null): void {
    const d = this.safetyDraft();
    const e: Record<string, string> = {};
    if (!d.text.trim()) e['text'] = this.sf.textRequired;
    if (d.kind === 'permit' && !d.permitTemplateId) e['permit'] = this.sf.permitRequired;
    if (d.kind === 'loto' && !UUID.test(d.documentRevisionId.trim())) e['revision'] = this.sf.revisionRequired;
    this.safetyErrors.set(e);
    if (Object.keys(e).length) return;
    const prev = index === null ? null : this.safety()[index];
    const item: SafetyItemDef = {
      id: prev?.id ?? null, kind: d.kind, text: d.text.trim(), required: d.required, ppeValueId: d.kind === 'ppe' ? (prev?.ppeValueId ?? null) : null,
      permitTemplateId: d.kind === 'permit' ? d.permitTemplateId : null, documentRevisionId: d.kind === 'loto' ? d.documentRevisionId.trim() : null,
    };
    this.safety.update((list) => (index === null ? [...list, item] : list.map((x, i) => (i === index ? item : x))));
    this.closeDialog(this.safetyKey);
    this.markChanged();
  }

  removeSafety(i: number): void {
    this.safety.update((list) => list.filter((_, k) => k !== i));
    this.markChanged();
  }

  // ---------- attachment rules ----------

  private async loadTargets(): Promise<void> {
    if (this.types() === null && this.session.can('work_orders.view')) {
      this.types.set([]);
      try {
        const l = await this.api.get<{ types: { valueId: string; label: string }[] }>('/work-orders/lookups');
        this.types.set(l.types.map((t) => ({ id: t.valueId, name: t.label })));
      } catch {
        this.types.set(null);
      }
    }
    if (this.classes() === null && this.session.can('asset_classes.view')) {
      this.classes.set([]);
      try {
        this.classes.set(await this.api.get<{ id: string; name: string }[]>('/asset-classes/selectable'));
      } catch {
        this.classes.set(null);
      }
    }
  }

  openRule(): void {
    this.ruleKind.set('work_order_type');
    this.ruleTarget.set('');
    this.ruleAuto.set(false);
    this.ruleError.set(null);
    this.dialog.set({ kind: 'rule' });
    void this.loadTargets();
  }

  saveRule(): void {
    const target = this.ruleTarget();
    if (!target) {
      this.ruleError.set(this.s.ruleTargetRequired);
      return;
    }
    const kind = this.ruleKind();
    const name = this.ruleOptions().find((o) => o.id === target)?.name ?? null;
    this.rules.update((list) => [...list.filter((r) => !(r.targetKind === kind && r.targetId === target)), { targetKind: kind, targetId: target, autoAttach: this.ruleAuto(), targetName: name }]);
    this.closeDialog(this.ruleKey);
    this.markChanged();
  }

  removeRule(i: number): void {
    this.rules.update((list) => list.filter((_, k) => k !== i));
    this.markChanged();
  }

  // ---------- dialogs ----------

  openDialog(d: Dialog): void {
    this.reason.set('');
    this.reasonError.set(null);
    this.dialog.set(d);
  }

  /** Cancel and Esc: the side form's entries are discarded (its unsaved key is cleared). */
  closeDialog(key?: string): void {
    if (key) this.dirty.clear(key);
    this.dialog.set(null);
  }

  // ---------- save, publish, lifecycle ----------

  private header(): Record<string, unknown> {
    return {
      name: this.name().trim(), kind: this.kind(), description: this.description().trim() || null, producesInspectionRecord: this.produces() || this.kind() === 'inspection',
      attachments: this.rules().map((r) => ({ targetKind: r.targetKind, targetId: r.targetId, autoAttach: r.autoAttach })),
    };
  }

  private validateHeader(): boolean {
    const e: Record<string, string> = {};
    if (!this.name().trim()) e['name'] = this.s.nameRequired;
    else if (this.name().trim().length > 200) e['name'] = fmt(this.c.tooLong, { max: 200 });
    this.errors.set(e);
    if (Object.keys(e).length) setTimeout(() => document.getElementById('ct-n')?.focus());
    return !Object.keys(e).length;
  }

  private stepsBody(): StepDef[] {
    return this.steps().map((x, i) => ({ ...x, sequence: i + 1 }));
  }

  /** TV1 (new template: created with version 1 draft) or TV2 (the draft's header, steps and safety items). True when saved. */
  async saveDraft(): Promise<boolean> {
    if (this.busy() || !this.editable()) return false;
    this.problems.set(null);
    this.failure.set(null);
    if (!this.validateHeader()) return false;
    this.busy.set(true);
    try {
      let t = this.template();
      const wasNew = this.id() === null;
      if (!t) {
        const made = await this.api.post<{ id: string }>('/checklists/templates', { id: null, ...this.header() });
        t = await this.api.get<TemplateView>(`/checklists/templates/${made.id}`);
        this.template.set(t);
      } else {
        const h = this.header();
        const before = { name: t.name, description: t.description ?? null, producesInspectionRecord: !!t.producesInspectionRecord, attachments: JSON.stringify((t.attachments ?? []).map((r) => [r.targetKind, r.targetId, r.autoAttach])) };
        const after = { name: h['name'], description: h['description'], producesInspectionRecord: h['producesInspectionRecord'], attachments: JSON.stringify(this.rules().map((r) => [r.targetKind, r.targetId, r.autoAttach])) };
        if (JSON.stringify(before) !== JSON.stringify(after)) {
          await this.api.put(`/checklists/templates/${t.id}`, { ...h, rowVersion: t.rowVersion });
        }
      }
      const draft = this.version()?.state === 'draft' ? this.version()! : null;
      const draftId = draft?.id ?? t.versions?.find((v) => v.state === 'draft')?.id;
      if (!draftId) throw new Error('no draft version');
      const rv = draft?.rowVersion ?? (await this.api.get<VersionView>(`/checklists/templates/${t.id}/versions/${draftId}`)).rowVersion;
      const v = await this.api.put<VersionView>(`/checklists/templates/${t.id}/versions/${draftId}`, { changeNote: null, steps: this.stepsBody(), safetyItems: this.safety(), rowVersion: rv });
      const versionNo = v?.versionNo ?? draft?.versionNo ?? t.versions?.find((x) => x.id === draftId)?.versionNo ?? 1;
      this.clearKeys();
      this.saved.saved(fmt(this.s.saved, { v: versionNo }));
      if (wasNew) {
        await this.router.navigate(['/checklists/templates', t.id], { replaceUrl: true });
      } else {
        await this.load(draftId);
      }
      return true;
    } catch (x) {
      this.fail(x, this.s.notSaved);
      return false;
    } finally {
      this.busy.set(false);
    }
  }

  private clearKeys(): void {
    this.dirty.clear(this.formKey);
    this.changed.set(false);
  }

  private fail(x: unknown, title: string): void {
    if (!(x instanceof ApiError)) {
      this.failure.set({ title, body: this.c.notSavedBody });
      setTimeout(() => document.getElementById('fail-h')?.focus());
      return;
    }
    if (x.status === 412) {
      this.conflict.set(true);
      setTimeout(() => document.getElementById('conflict-h')?.focus());
      return;
    }
    const f = x.fieldErrors();
    if (f['name']) {
      this.errors.set({ name: f['name'] });
      setTimeout(() => document.getElementById('ct-n')?.focus());
      return;
    }
    if (x.status === 422) {
      const list = refusalMessages(x);
      if (list.length) {
        this.problems.set(list);
        setTimeout(() => document.getElementById('problems-h')?.focus());
        return;
      }
    }
    this.failure.set({ title, body: x.problem?.detail || this.c.notSavedBody });
    setTimeout(() => document.getElementById('fail-h')?.focus());
  }

  /** TV3: the screen's checks first (named by step), then the server's; unsaved edits are saved first. */
  async publish(): Promise<void> {
    if (this.busy()) return;
    this.dialog.set(null);
    this.problems.set(null);
    this.failure.set(null);
    const local = publishProblems(this.steps(), this.safety());
    if (local.length) {
      this.problems.set(local);
      setTimeout(() => document.getElementById('problems-h')?.focus());
      return;
    }
    if (this.changed() && !(await this.saveDraft())) return;
    const t = this.template();
    const v = this.version();
    if (!t || !v || v.state !== 'draft') return;
    this.busy.set(true);
    try {
      await this.api.post(`/checklists/templates/${t.id}/versions/${v.id}/publish`, { rowVersion: v.rowVersion });
      this.clearKeys();
      this.saved.saved(fmt(this.s.published, { v: v.versionNo }));
      await this.load(v.id);
    } catch (x) {
      if (x instanceof ApiError && x.status === 422) {
        this.problems.set(refusalMessages(x).length ? refusalMessages(x) : [this.s.publishRefused]);
        setTimeout(() => document.getElementById('problems-h')?.focus());
      } else this.fail(x, this.s.publishRefused);
    } finally {
      this.busy.set(false);
    }
  }

  /** TV1 from the published version: a new draft copying all steps and safety items. */
  async newVersion(): Promise<void> {
    const t = this.template();
    const v = this.version();
    if (!t || !v || this.busy()) return;
    this.busy.set(true);
    this.failure.set(null);
    try {
      const d = await this.api.post<{ id: string; versionNo?: number }>(`/checklists/templates/${t.id}/versions/${v.id}/draft`, {});
      this.saved.saved(fmt(this.s.drafted, { v: d.versionNo ?? v.versionNo + 1, from: v.versionNo }));
      await this.load(d.id);
    } catch (x) {
      this.fail(x, this.s.notSaved);
    } finally {
      this.busy.set(false);
    }
  }

  private reasonOk(): string | null {
    const r = this.reason().trim();
    if (!r) this.reasonError.set(this.c.reasonRequired);
    return r || null;
  }

  /** TV4: the draft becomes abandoned (never deleted); the published version stays in use. */
  async discard(): Promise<void> {
    const t = this.template();
    const v = this.version();
    const reason = this.reasonOk();
    if (!t || !v || !reason || this.busy()) return;
    this.busy.set(true);
    try {
      await this.api.post(`/checklists/templates/${t.id}/versions/${v.id}/abandon`, { reason, rowVersion: v.rowVersion });
      this.closeDialog(this.reasonKey);
      this.clearKeys();
      this.saved.saved(fmt(this.s.discarded, { v: v.versionNo }));
      await this.load();
    } catch (x) {
      this.closeDialog(this.reasonKey);
      this.fail(x, this.s.notSaved);
    } finally {
      this.busy.set(false);
    }
  }

  /** TV5: the template is no longer offered for new orders; open orders keep their version. */
  async withdraw(): Promise<void> {
    const t = this.template();
    const reason = this.reasonOk();
    if (!t || !reason || this.busy()) return;
    this.busy.set(true);
    try {
      await this.api.post(`/checklists/templates/${t.id}/withdraw`, { reason, rowVersion: t.rowVersion });
      this.closeDialog(this.reasonKey);
      this.clearKeys();
      this.saved.saved(fmt(this.s.withdrawn, { name: t.name }));
      await this.load(this.version()?.id ?? null);
    } catch (x) {
      this.closeDialog(this.reasonKey);
      this.fail(x, this.s.notSaved);
    } finally {
      this.busy.set(false);
    }
  }
}
