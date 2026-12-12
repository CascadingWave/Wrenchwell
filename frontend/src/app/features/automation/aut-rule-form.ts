import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { Title } from '@angular/platform-browser';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { DirtyTracker } from '../../shell/dirty';
import { Toast } from '../../shell/toast';
import { StateBanner } from '../../shell/ui';
import { AutPaused, AutState, AutTransition, AutVerb } from './aut-common';
import {
  AUT_RULE_FORM, AutAction, AutCatalog, AutCondition, AutFlash, AutRule, AutVersion, CatalogField, at, catalogOf, detailOf, errorsOf, itemsOf,
} from './aut-models';
import { aut } from './aut-strings';

interface CondDraft { field: string; op: string; value: string; values: string[] }
interface ActDraft { kind: string; p: Record<string, string> }
interface Ref { id: string; name: string }

const MAX_ACTIONS = 3;
const NO_VALUE_OPS = ['is_null', 'is_not_null'];
const LIST_OPS = ['in', 'not_in'];
const NUMBER_OPS = ['gt', 'gte', 'lt', 'lte'];

/** Param keys each action kind sends (K135; the backend bodies of R7Support: notify recipients/roleId/teamId/message, assign teamId, set_field field/value, create_work_order templateId). */
const PARAM_KEYS: Record<string, string[]> = {
  notify: ['recipients', 'roleId', 'teamId', 'message'],
  assign: ['target', 'teamId', 'queue'],
  set_field: ['field', 'value'],
  create_work_order: ['templateId'],
};

/**
 * scr-aut-rule-form (/admin/automation/rules/new and /rules/:id; PLT-55, PLT-56, PLT-59, PLT-60; K134-K136, K142, K144): one guided page, the
 * catalog (GET /automation/catalog) drives every choice: 1 the event (only the catalog events), name and sites; 2 conditions, all must match
 * (field, then the operators and values the catalog allows for it; no OR); 3 up to three actions of the four catalog kinds (notify; assign to a
 * team or the queue, never a person; set a settable field; create a work order from a template); 4 cooldown and imports; 5 Save rule
 * (disabled). A new rule is saved disabled; an edit is a new version (the enabled version keeps running until enabled again, K136). Enable,
 * Disable (automation.enable) and Retire (automation.administer) in the page head; the versions list below. Server 422s show at the field.
 */
@Component({
  selector: 'ww-aut-rule-form',
  imports: [RouterLink, StateBanner, AutPaused, AutState, AutTransition],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`
    .aut-why{display:flex;gap:4px;align-items:center;font-size:13px;color:var(--ww-mid);margin:4px 0 0}
    .aut-head-actions{display:flex;flex-wrap:wrap;gap:var(--ww-s2);align-items:flex-start}
    .aut-meta{display:flex;flex-wrap:wrap;gap:var(--ww-s2);align-items:center;margin:4px 0 0}
    .aut-cond{display:flex;flex-wrap:wrap;gap:var(--ww-s3);align-items:flex-end;border-left:3px solid var(--ww-border);padding-left:var(--ww-s3);margin-bottom:var(--ww-s3)}
    .aut-act{border:1px solid var(--ww-border);border-radius:6px;padding:var(--ww-s3);margin:0 0 var(--ww-s3)}
    .aut-act legend{font-weight:600;padding:0 4px}
    .aut-sites{border:0;padding:0;margin:0 0 var(--ww-s3)}
    .aut-sites legend{font-weight:600;margin-bottom:4px}
    .aut-sites label{display:flex;gap:6px;align-items:center;margin:2px 0}
    .aut-versions{list-style:none;padding:0;margin:0}
    .aut-versions li{padding:var(--ww-s2) 0;border-bottom:1px solid var(--ww-border)}
  `],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li>{{ c.admin }}</li><li><a routerLink="/admin/automation">{{ c.automation }}</a></li><li aria-current="page">{{ s.crumb }}</li></ol></nav>
    <div class="ww-pagehead">
      <div><h1 id="page-h" tabindex="-1">{{ isNew ? s.titleNew : s.title }}</h1><p class="ww-sub">{{ s.intro }}</p>
        @if (rule(); as r) {
          <p class="aut-meta"><strong>{{ r.code }}</strong> <ww-aut-state [state]="r.state" /> <span>{{ versionText(r) }}</span></p>
        }</div>
      @if (rule(); as r) {
        <div class="ww-mainaction aut-head-actions">
          <a class="ww-btn" [routerLink]="['/admin/automation/rules', r.id, 'test']">{{ s.test }}</a>
          @if (r.state !== 'retired') {
            @if (canEnable) {
              @if (r.state === 'enabled') {
                @if (r.enabledVersion && r.currentVersion !== r.enabledVersion) { <button type="button" class="ww-btn ww-btn--primary" (click)="ask('enable')">{{ enableVersionText(r) }}</button> }
                <button type="button" class="ww-btn" (click)="ask('disable')">{{ t.disable }}</button>
              } @else { <button type="button" class="ww-btn ww-btn--primary" (click)="ask('enable')">{{ t.enable }}</button> }
            } @else {
              <div><button type="button" class="ww-btn" disabled aria-describedby="aut-enable-why">{{ r.state === 'enabled' ? t.disable : t.enable }}</button>
                <p class="aut-why" id="aut-enable-why"><svg class="ww-ico" aria-hidden="true" focusable="false"><use href="#i-lock"></use></svg>{{ s.enableWhy }}</p></div>
            }
            @if (canAdminister) { <button type="button" class="ww-btn ww-btn--danger" (click)="ask('retire')">{{ t.retire }}</button> }
          }
        </div>
      }
    </div>
    <ww-aut-paused />
    @if (note(); as n) {
      <div class="ww-banner ww-banner--info" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9432;</span>
        <div><h2>{{ n.title }}</h2><p>{{ n.body }}</p>
          @if (rule(); as r) { <div class="ww-actions"><a class="ww-btn" [routerLink]="['/admin/automation/rules', r.id, 'test']">{{ s.testNow }}</a></div> }</div></div>
    }
    @if (loadError(); as e) {
      @if (e.kind === 'denied') {
        <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ s.deniedTitle }}</h2><p>{{ s.deniedBody }}</p></div></div>
      } @else { <ww-state [error]="e" [what]="s.what" (retry)="init()" /> }
    } @else if (catalog() && (isNew || rule())) {
      @if (ro()) { <p><span class="ww-chip ww-chip--info">{{ s.readOnly }}</span></p> }
      <form class="ww-form" [attr.data-ww-form]="formKey" [attr.aria-label]="s.formLabel" (submit)="$event.preventDefault(); save()" novalidate>
        @if (failure(); as f) {
          <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ s.saveFailed }}</h2><p>{{ f }}</p></div></div>
        }
        <section>
          <h2>{{ s.s1 }}</h2>
          <div class="ww-field" [class.is-invalid]="!!err('name')"><label for="aut-name">{{ s.name }} <span class="ww-req">{{ c.req }}</span></label>
            <input class="ww-input" id="aut-name" type="text" maxlength="120" [value]="name()" [disabled]="ro()" (input)="name.set($any($event.target).value)"
              [attr.aria-invalid]="err('name') ? 'true' : null" [attr.aria-describedby]="err('name') ? 'aut-name-e' : null">
            @if (err('name'); as e) { <span class="ww-error" id="aut-name-e">{{ e }}</span> }</div>
          <div class="ww-field"><label for="aut-desc">{{ s.description }} <span class="ww-req">{{ c.opt }}</span></label>
            <textarea class="ww-textarea" id="aut-desc" rows="2" maxlength="500" [value]="description()" [disabled]="ro()" (input)="description.set($any($event.target).value)"></textarea></div>
          <div class="ww-field" [class.is-invalid]="!!err('triggerEvent')"><label for="aut-event">{{ s.event }} <span class="ww-req">{{ c.req }}</span></label>
            <select class="ww-select" id="aut-event" [disabled]="ro()" (change)="triggerEvent.set($any($event.target).value)"
              [attr.aria-invalid]="err('triggerEvent') ? 'true' : null" [attr.aria-describedby]="err('triggerEvent') ? 'aut-event-e' : null">
              <option value="" [selected]="!triggerEvent()">{{ s.chooseEvent }}</option>
              @if (recordEvents().length) { <optgroup [label]="s.recordEvents">@for (ev of recordEvents(); track ev.code) { <option [value]="ev.code" [selected]="ev.code === triggerEvent()">{{ ev.label }}</option> }</optgroup> }
              @if (syntheticEvents().length) { <optgroup [label]="s.scheduledChecks">@for (ev of syntheticEvents(); track ev.code) { <option [value]="ev.code" [selected]="ev.code === triggerEvent()">{{ ev.label }}</option> }</optgroup> }
            </select>
            @if (err('triggerEvent'); as e) { <span class="ww-error" id="aut-event-e">{{ e }}</span> }</div>
          <fieldset class="aut-sites" [class.is-invalid]="!!err('siteIds')" [attr.aria-describedby]="err('siteIds') ? 'aut-sites-e' : 'aut-sites-h'">
            <legend>{{ s.sites }} <span class="ww-req">{{ c.req }}</span></legend>
            <span class="ww-hint" id="aut-sites-h">{{ s.sitesHint }}</span>
            <label><input type="checkbox" [checked]="allSites()" [disabled]="ro()" (change)="allSites.set($any($event.target).checked)"> {{ s.allSites }}</label>
            @for (x of sites; track x.id) {
              <label><input type="checkbox" [value]="x.id" [checked]="!allSites() && siteIds().includes(x.id)" [disabled]="ro() || allSites()" (change)="toggleSite(x.id, $any($event.target).checked)"> {{ x.name }}</label>
            }
            @if (err('siteIds'); as e) { <span class="ww-error" id="aut-sites-e">{{ e }}</span> }
          </fieldset>
        </section>

        <section>
          <h2>{{ s.s2 }}</h2>
          <p class="ww-hint">{{ s.andHint }}</p>
          @for (cd of conds(); track $index; let i = $index) {
            <div class="aut-cond" role="group" [attr.aria-label]="condName(i)">
              <div class="ww-field" [class.is-invalid]="!!err(ck(i, 'field'))"><label [for]="'aut-c' + i + '-f'">{{ condLabel(s.cField, i) }} <span class="ww-req">{{ c.req }}</span></label>
                <select class="ww-select" [id]="'aut-c' + i + '-f'" [disabled]="ro()" (change)="setCondField(i, $any($event.target).value)"
                  [attr.aria-invalid]="err(ck(i, 'field')) ? 'true' : null" [attr.aria-describedby]="err(ck(i, 'field')) ? 'aut-c' + i + '-f-e' : null">
                  <option value="" [selected]="!cd.field">{{ s.chooseField }}</option>
                  @for (f of catalog()!.conditionFields; track f.field) { <option [value]="f.field" [selected]="f.field === cd.field">{{ f.label }}</option> }
                </select>
                @if (err(ck(i, 'field')); as e) { <span class="ww-error" [id]="'aut-c' + i + '-f-e'">{{ e }}</span> }</div>
              @if (fieldOf(cd.field); as fd) {
                <div class="ww-field" [class.is-invalid]="!!err(ck(i, 'op'))"><label [for]="'aut-c' + i + '-o'">{{ condLabel(s.cOp, i) }} <span class="ww-req">{{ c.req }}</span></label>
                  <select class="ww-select" [id]="'aut-c' + i + '-o'" [disabled]="ro()" (change)="setCond(i, { op: $any($event.target).value, value: '', values: [] })"
                    [attr.aria-invalid]="err(ck(i, 'op')) ? 'true' : null" [attr.aria-describedby]="err(ck(i, 'op')) ? 'aut-c' + i + '-o-e' : null">
                    @for (o of opsOf(fd); track o.op) { <option [value]="o.op" [selected]="o.op === cd.op">{{ o.label }}</option> }
                  </select>
                  @if (err(ck(i, 'op')); as e) { <span class="ww-error" [id]="'aut-c' + i + '-o-e'">{{ e }}</span> }</div>
                @switch (valueKind(fd, cd.op)) {
                  @case ('none') {}
                  @case ('multi') {
                    <div class="ww-field" [class.is-invalid]="!!err(ck(i, 'value'))"><label [for]="'aut-c' + i + '-v'">{{ condLabel(s.cValue, i) }} <span class="ww-req">{{ c.req }}</span></label>
                      <select class="ww-select" multiple [id]="'aut-c' + i + '-v'" [disabled]="ro()" (change)="setCondMulti(i, $any($event.target))"
                        [attr.aria-describedby]="'aut-c' + i + '-v-h' + (err(ck(i, 'value')) ? ' aut-c' + i + '-v-e' : '')" [attr.aria-invalid]="err(ck(i, 'value')) ? 'true' : null">
                        @for (v of fd.values ?? []; track v.code) { <option [value]="v.code" [selected]="cd.values.includes(v.code)">{{ v.label }}</option> }
                      </select><span class="ww-hint" [id]="'aut-c' + i + '-v-h'">{{ s.multiHint }}</span>
                      @if (err(ck(i, 'value')); as e) { <span class="ww-error" [id]="'aut-c' + i + '-v-e'">{{ e }}</span> }</div>
                  }
                  @case ('options') {
                    <div class="ww-field" [class.is-invalid]="!!err(ck(i, 'value'))"><label [for]="'aut-c' + i + '-v'">{{ condLabel(s.cValue, i) }} <span class="ww-req">{{ c.req }}</span></label>
                      <select class="ww-select" [id]="'aut-c' + i + '-v'" [disabled]="ro()" (change)="setCond(i, { value: $any($event.target).value })"
                        [attr.aria-invalid]="err(ck(i, 'value')) ? 'true' : null" [attr.aria-describedby]="err(ck(i, 'value')) ? 'aut-c' + i + '-v-e' : null">
                        <option value="" [selected]="!cd.value">{{ s.chooseValue }}</option>
                        @for (v of fd.values ?? []; track v.code) { <option [value]="v.code" [selected]="v.code === cd.value">{{ v.label }}</option> }
                      </select>
                      @if (err(ck(i, 'value')); as e) { <span class="ww-error" [id]="'aut-c' + i + '-v-e'">{{ e }}</span> }</div>
                  }
                  @default {
                    <div class="ww-field" [class.is-invalid]="!!err(ck(i, 'value'))"><label [for]="'aut-c' + i + '-v'">{{ condLabel(s.cValue, i) }} <span class="ww-req">{{ c.req }}</span></label>
                      <input class="ww-input" [id]="'aut-c' + i + '-v'" [type]="valueKind(fd, cd.op) === 'number' ? 'number' : 'text'" [value]="cd.value" [disabled]="ro()"
                        (input)="setCond(i, { value: $any($event.target).value })"
                        [attr.aria-invalid]="err(ck(i, 'value')) ? 'true' : null" [attr.aria-describedby]="err(ck(i, 'value')) ? 'aut-c' + i + '-v-e' : null">
                      @if (err(ck(i, 'value')); as e) { <span class="ww-error" [id]="'aut-c' + i + '-v-e'">{{ e }}</span> }</div>
                  }
                }
              }
              <button type="button" class="ww-btn ww-btn-sm" [disabled]="ro()" (click)="removeCond(i)">{{ condLabel(s.removeCondition, i) }}</button>
              @for (e of restErrors('conditions[' + i + ']', ['field', 'op', 'value']); track $index) { <span class="ww-error">{{ e }}</span> }
            </div>
          }
          <button type="button" class="ww-btn" [disabled]="ro()" (click)="addCond()">{{ s.addCondition }}</button>
          @if (err('conditions'); as e) { <span class="ww-error">{{ e }}</span> }
        </section>

        <section>
          <h2>{{ s.s3 }}</h2>
          @for (a of acts(); track $index; let i = $index) {
            <fieldset class="aut-act">
              <legend>{{ condLabel(s.action, i) }} <span class="ww-req">{{ c.req }}</span></legend>
              <div class="ww-field" [class.is-invalid]="!!err(ak(i, 'kind'))"><label [for]="'aut-a' + i + '-k'">{{ s.actionType }} <span class="ww-req">{{ c.req }}</span></label>
                <select class="ww-select" [id]="'aut-a' + i + '-k'" [disabled]="ro()" (change)="setKind(i, $any($event.target).value)"
                  [attr.aria-invalid]="err(ak(i, 'kind')) ? 'true' : null" [attr.aria-describedby]="err(ak(i, 'kind')) ? 'aut-a' + i + '-k-e' : null">
                  <option value="" [selected]="!a.kind">{{ s.chooseAction }}</option>
                  @for (k of catalog()!.actions; track k.kind) { <option [value]="k.kind" [selected]="k.kind === a.kind">{{ k.label }}</option> }
                </select>
                @if (err(ak(i, 'kind')); as e) { <span class="ww-error" [id]="'aut-a' + i + '-k-e'">{{ e }}</span> }</div>
              @switch (a.kind) {
                @case ('notify') {
                  <div class="ww-field" [class.is-invalid]="!!err(pk(i, 'recipients'))"><label [for]="'aut-a' + i + '-rcp'">{{ s.sendTo }} <span class="ww-req">{{ c.req }}</span></label>
                    <select class="ww-select" [id]="'aut-a' + i + '-rcp'" [disabled]="ro()" (change)="setParam(i, 'recipients', $any($event.target).value)"
                      [attr.aria-invalid]="err(pk(i, 'recipients')) ? 'true' : null" [attr.aria-describedby]="err(pk(i, 'recipients')) ? 'aut-a' + i + '-rcp-e' : null">
                      <option value="" [selected]="!a.p['recipients']">{{ s.chooseRecipients }}</option>
                      @for (r of catalog()!.notifyRecipients; track r.kind) { <option [value]="r.kind" [selected]="r.kind === a.p['recipients']">{{ r.label }}</option> }
                    </select>
                    @if (err(pk(i, 'recipients')); as e) { <span class="ww-error" [id]="'aut-a' + i + '-rcp-e'">{{ e }}</span> }</div>
                  @if (a.p['recipients'] === 'role') {
                    <div class="ww-field" [class.is-invalid]="!!err(pk(i, 'roleId'))"><label [for]="'aut-a' + i + '-role'">{{ s.role }} <span class="ww-req">{{ c.req }}</span></label>
                      <select class="ww-select" [id]="'aut-a' + i + '-role'" [disabled]="ro()" (change)="setParam(i, 'roleId', $any($event.target).value)"
                        [attr.aria-invalid]="err(pk(i, 'roleId')) ? 'true' : null" [attr.aria-describedby]="err(pk(i, 'roleId')) ? 'aut-a' + i + '-role-e' : null">
                        <option value="" [selected]="!a.p['roleId']">{{ s.chooseRole }}</option>
                        @for (r of roles(); track r.id) { <option [value]="r.id" [selected]="r.id === a.p['roleId']">{{ r.name }}</option> }
                      </select>
                      @if (err(pk(i, 'roleId')); as e) { <span class="ww-error" [id]="'aut-a' + i + '-role-e'">{{ e }}</span> }</div>
                  }
                  @if (a.p['recipients'] === 'team') {
                    <div class="ww-field" [class.is-invalid]="!!err(pk(i, 'teamId'))"><label [for]="'aut-a' + i + '-team'">{{ s.team }} <span class="ww-req">{{ c.req }}</span></label>
                      <select class="ww-select" [id]="'aut-a' + i + '-team'" [disabled]="ro()" (change)="setParam(i, 'teamId', $any($event.target).value)"
                        [attr.aria-invalid]="err(pk(i, 'teamId')) ? 'true' : null" [attr.aria-describedby]="err(pk(i, 'teamId')) ? 'aut-a' + i + '-team-e' : null">
                        <option value="" [selected]="!a.p['teamId']">{{ s.chooseTeam }}</option>
                        @for (t of teams(); track t.id) { <option [value]="t.id" [selected]="t.id === a.p['teamId']">{{ t.name }}</option> }
                      </select>
                      @if (err(pk(i, 'teamId')); as e) { <span class="ww-error" [id]="'aut-a' + i + '-team-e'">{{ e }}</span> }</div>
                  }
                  <div class="ww-field" [class.is-invalid]="!!err(pk(i, 'message'))"><label [for]="'aut-a' + i + '-msg'">{{ s.message }} <span class="ww-req">{{ c.req }}</span></label>
                    <input class="ww-input" type="text" maxlength="500" [id]="'aut-a' + i + '-msg'" [value]="a.p['message'] ?? ''" [disabled]="ro()" (input)="setParam(i, 'message', $any($event.target).value)"
                      [attr.aria-describedby]="'aut-a' + i + '-msg-h' + (err(pk(i, 'message')) ? ' aut-a' + i + '-msg-e' : '')" [attr.aria-invalid]="err(pk(i, 'message')) ? 'true' : null">
                    <span class="ww-hint" [id]="'aut-a' + i + '-msg-h'">{{ placeholderHint() }}</span>
                    @if (err(pk(i, 'message')); as e) { <span class="ww-error" [id]="'aut-a' + i + '-msg-e'">{{ e }}</span> }</div>
                }
                @case ('assign') {
                  <div class="ww-field"><label [for]="'aut-a' + i + '-tgt'">{{ s.assignTo }} <span class="ww-req">{{ c.req }}</span></label>
                    <select class="ww-select" [id]="'aut-a' + i + '-tgt'" [disabled]="ro()" (change)="setParam(i, 'target', $any($event.target).value)" [attr.aria-describedby]="'aut-a' + i + '-tgt-h'">
                      @for (t of assignTargets(); track t.kind) { <option [value]="t.kind" [selected]="t.kind === a.p['target']">{{ t.label }}</option> }
                    </select><span class="ww-hint" [id]="'aut-a' + i + '-tgt-h'">{{ s.assignHint }}</span></div>
                  @if (a.p['target'] !== 'queue') {
                    <div class="ww-field" [class.is-invalid]="!!err(pk(i, 'teamId'))"><label [for]="'aut-a' + i + '-ateam'">{{ s.team }} <span class="ww-req">{{ c.req }}</span></label>
                      <select class="ww-select" [id]="'aut-a' + i + '-ateam'" [disabled]="ro()" (change)="setParam(i, 'teamId', $any($event.target).value)"
                        [attr.aria-invalid]="err(pk(i, 'teamId')) ? 'true' : null" [attr.aria-describedby]="err(pk(i, 'teamId')) ? 'aut-a' + i + '-ateam-e' : null">
                        <option value="" [selected]="!a.p['teamId']">{{ s.chooseTeam }}</option>
                        @for (t of teams(); track t.id) { <option [value]="t.id" [selected]="t.id === a.p['teamId']">{{ t.name }}</option> }
                      </select>
                      @if (err(pk(i, 'teamId')); as e) { <span class="ww-error" [id]="'aut-a' + i + '-ateam-e'">{{ e }}</span> }</div>
                  }
                }
                @case ('set_field') {
                  <div class="ww-field" [class.is-invalid]="!!err(pk(i, 'field'))"><label [for]="'aut-a' + i + '-sf'">{{ s.setField }} <span class="ww-req">{{ c.req }}</span></label>
                    <select class="ww-select" [id]="'aut-a' + i + '-sf'" [disabled]="ro()" (change)="setParam(i, 'field', $any($event.target).value); setParam(i, 'value', '')"
                      [attr.aria-describedby]="'aut-a' + i + '-sf-h' + (err(pk(i, 'field')) ? ' aut-a' + i + '-sf-e' : '')" [attr.aria-invalid]="err(pk(i, 'field')) ? 'true' : null">
                      <option value="" [selected]="!a.p['field']">{{ s.chooseSetField }}</option>
                      @for (f of catalog()!.settableFields; track f.field) { <option [value]="f.field" [selected]="f.field === a.p['field']">{{ f.label }}</option> }
                    </select><span class="ww-hint" [id]="'aut-a' + i + '-sf-h'">{{ s.setHint }}</span>
                    @if (err(pk(i, 'field')); as e) { <span class="ww-error" [id]="'aut-a' + i + '-sf-e'">{{ e }}</span> }</div>
                  @if (a.p['field']) {
                    <div class="ww-field" [class.is-invalid]="!!err(pk(i, 'value'))"><label [for]="'aut-a' + i + '-nv'">{{ s.newValue }} <span class="ww-req">{{ c.req }}</span></label>
                      @if (a.p['field'] === 'priority') {
                        <select class="ww-select" [id]="'aut-a' + i + '-nv'" [disabled]="ro()" (change)="setParam(i, 'value', $any($event.target).value)"
                          [attr.aria-invalid]="err(pk(i, 'value')) ? 'true' : null" [attr.aria-describedby]="err(pk(i, 'value')) ? 'aut-a' + i + '-nv-e' : null">
                          <option value="" [selected]="!a.p['value']">{{ s.chooseValue }}</option>
                          @for (p of priorities(); track p.code) { <option [value]="p.code" [selected]="p.code === a.p['value']">{{ p.label }}</option> }
                        </select>
                      } @else {
                        <input class="ww-input" type="text" [id]="'aut-a' + i + '-nv'" [value]="a.p['value'] ?? ''" [disabled]="ro()" (input)="setParam(i, 'value', $any($event.target).value)"
                          [attr.aria-invalid]="err(pk(i, 'value')) ? 'true' : null" [attr.aria-describedby]="err(pk(i, 'value')) ? 'aut-a' + i + '-nv-e' : null">
                      }
                      @if (err(pk(i, 'value')); as e) { <span class="ww-error" [id]="'aut-a' + i + '-nv-e'">{{ e }}</span> }</div>
                  }
                }
                @case ('create_work_order') {
                  <div class="ww-field" [class.is-invalid]="!!err(pk(i, 'templateId'))"><label [for]="'aut-a' + i + '-wot'">{{ s.woTemplate }} <span class="ww-req">{{ c.req }}</span></label>
                    <select class="ww-select" [id]="'aut-a' + i + '-wot'" [disabled]="ro()" (change)="setParam(i, 'templateId', $any($event.target).value)"
                      [attr.aria-describedby]="'aut-a' + i + '-wot-h' + (err(pk(i, 'templateId')) ? ' aut-a' + i + '-wot-e' : '')" [attr.aria-invalid]="err(pk(i, 'templateId')) ? 'true' : null">
                      <option value="" [selected]="!a.p['templateId']">{{ s.chooseWoTemplate }}</option>
                      @for (t of woTemplates(); track t.id) { <option [value]="t.id" [selected]="t.id === a.p['templateId']">{{ t.name }}</option> }
                    </select><span class="ww-hint" [id]="'aut-a' + i + '-wot-h'">{{ s.woHint }}</span>
                    @if (err(pk(i, 'templateId')); as e) { <span class="ww-error" [id]="'aut-a' + i + '-wot-e'">{{ e }}</span> }</div>
                }
              }
              @for (e of restErrors('actions[' + i + ']', shownParams(a.kind)); track $index) { <span class="ww-error">{{ e }}</span> }
              <button type="button" class="ww-btn ww-btn-sm" [disabled]="ro()" (click)="removeAct(i)">{{ condLabel(s.removeAction, i) }}</button>
            </fieldset>
          }
          <div class="ww-actions">
            <button type="button" class="ww-btn" [disabled]="ro() || acts().length >= max" aria-describedby="aut-acts-h" (click)="addAct()">{{ s.addAction }}</button>
            <span class="ww-hint" id="aut-acts-h">{{ acts().length >= max ? s.actionsFull : actionsUsed() }}</span>
          </div>
          @if (err('actions'); as e) { <span class="ww-error" role="alert" id="aut-acts-e">{{ e }}</span> }
        </section>

        <section>
          <h2>{{ s.s4 }}</h2>
          <div class="ww-field" [class.is-invalid]="!!err('cooldownMinutes')"><label for="aut-cool">{{ s.cooldown }} <span class="ww-req">{{ c.opt }}</span></label>
            <input class="ww-input" id="aut-cool" type="number" min="0" step="1" [value]="cooldown()" [disabled]="ro()" (input)="cooldown.set($any($event.target).value)"
              [attr.aria-describedby]="'aut-cool-h' + (err('cooldownMinutes') ? ' aut-cool-e' : '')" [attr.aria-invalid]="err('cooldownMinutes') ? 'true' : null">
            <span class="ww-hint" id="aut-cool-h">{{ s.cooldownHint }}</span>
            @if (err('cooldownMinutes'); as e) { <span class="ww-error" id="aut-cool-e">{{ e }}</span> }</div>
          <div class="ww-field"><label><input type="checkbox" [checked]="includeImports()" [disabled]="ro()" (change)="includeImports.set($any($event.target).checked)"> {{ s.includeImports }}</label></div>
        </section>

        <section>
          <h2>{{ s.s5 }}</h2>
          <p class="ww-hint">{{ saveHint() }}</p>
          <div class="ww-formfoot">
            <a class="ww-btn" routerLink="/admin/automation">{{ c.cancel }}</a>
            <button class="ww-btn ww-btn--primary" type="submit" [disabled]="ro() || busy()">{{ saveLabel() }}</button>
          </div>
        </section>
      </form>
      @if (!isNew) {
        <section aria-labelledby="aut-ver-h">
          <h2 id="aut-ver-h">{{ s.versions }}</h2>
          @if (versions().length) {
            <ul class="aut-versions">@for (v of versions(); track v.version) { <li><strong>{{ versionName(v) }}</strong> {{ versionBy(v) }} - {{ versionState(v) }}</li> }</ul>
          } @else { <p class="ww-muted">{{ s.noVersions }}</p> }
        </section>
      }
    } @else {
      <div class="ww-card" role="status" aria-live="polite"><div class="ww-loading">{{ s.loadingRule }}</div></div>
    }
    @if (asking(); as v) {
      @if (rule(); as r) { <ww-aut-transition [rule]="r" [verb]="v" (closed)="asking.set(null)" (done)="asking.set(null); reload()" /> }
    }
  `,
})
export class AutRuleForm implements OnInit {
  readonly s = aut.form;
  readonly t = aut.transition;
  readonly c = aut.common;
  readonly formKey = AUT_RULE_FORM;
  readonly max = MAX_ACTIONS;
  private readonly api = inject(Api);
  private readonly session = inject(Session);
  private readonly router = inject(Router);
  private readonly route = inject(ActivatedRoute);
  private readonly toast = inject(Toast);
  private readonly dirty = inject(DirtyTracker);
  private readonly flash = inject(AutFlash);
  private readonly title = inject(Title);
  readonly canEnable = this.session.can('automation.enable');
  readonly canAdminister = this.session.can('automation.administer');
  private readonly canEdit = this.session.can('automation.edit');
  private readonly canCreate = this.session.can('automation.create');
  readonly id = this.route.snapshot.paramMap.get('id');
  readonly isNew = !this.id;
  readonly sites = (this.session.me()?.sites ?? []).filter((x) => !x.status || x.status === 'active');
  private readonly zone = this.session.me()?.organization.defaultTimeZone ?? 'UTC';

  readonly catalog = signal<AutCatalog | null>(null);
  readonly rule = signal<AutRule | null>(null);
  readonly versions = signal<AutVersion[]>([]);
  readonly teams = signal<Ref[]>([]);
  readonly roles = signal<Ref[]>([]);
  readonly priorities = signal<{ code: string; label: string }[]>([]);
  readonly woTemplates = signal<Ref[]>([]);
  readonly loadError = signal<ApiError | null>(null);
  readonly failure = signal<string | null>(null);
  readonly errors = signal<Record<string, string>>({});
  readonly busy = signal(false);
  readonly note = signal<{ title: string; body: string } | null>(null);
  readonly asking = signal<AutVerb | null>(null);

  readonly name = signal('');
  readonly description = signal('');
  readonly triggerEvent = signal('');
  readonly allSites = signal(false);
  readonly siteIds = signal<string[]>([]);
  readonly conds = signal<CondDraft[]>([]);
  readonly acts = signal<ActDraft[]>([]);
  readonly cooldown = signal('');
  readonly includeImports = signal(false);
  private loaded = { priorities: false, woTemplates: false };

  readonly ro = computed(() => {
    const r = this.rule();
    if (this.isNew) return !this.canCreate;
    return !this.canEdit || r?.state === 'retired';
  });
  readonly recordEvents = computed(() => (this.catalog()?.events ?? []).filter((e) => !e.synthetic));
  readonly syntheticEvents = computed(() => (this.catalog()?.events ?? []).filter((e) => !!e.synthetic));
  readonly assignTargets = computed(() => {
    const t = this.catalog()?.assignTargets ?? [];
    return t.length ? t : [{ kind: 'team', label: this.s.team }];
  });
  readonly placeholderHint = computed(() => fmt(this.s.messageHint, { list: (this.catalog()?.messagePlaceholders ?? []).map((p) => '{{' + p + '}}').join(', ') }));
  readonly saveLabel = computed(() => (this.isNew || this.rule()?.state !== 'enabled' ? this.s.saveNew : this.s.save));
  readonly saveHint = computed(() => {
    const r = this.rule();
    return r && r.state === 'enabled' && r.enabledVersion ? fmt(this.s.saveHintEnabled, { next: r.currentVersion + 1, running: r.enabledVersion }) : this.s.saveHint;
  });

  ngOnInit(): void {
    this.title.setTitle(this.s.pageTitle);
    if (this.isNew) {
      const pick = this.session.siteId() || (this.sites.length === 1 ? this.sites[0].id : '');
      if (pick) this.siteIds.set([pick]);
      this.acts.set([{ kind: '', p: {} }]);
    }
    void this.init();
    void this.loadRefs();
  }

  async init(): Promise<void> {
    this.loadError.set(null);
    try {
      const [cat, rule] = await Promise.all([
        this.api.get<unknown>('/automation/catalog'),
        this.id ? this.api.get<AutRule>(`/automation/rules/${this.id}`) : Promise.resolve(null),
      ]);
      this.catalog.set(catalogOf(cat));
      if (rule) {
        this.rule.set(rule);
        this.fromRule(rule);
        const kind = this.flash.take(rule.id);
        if (kind === 'created' || kind === 'saved') this.note.set({ title: this.s.savedNewTitle, body: `${fmt(this.s.savedNew, { name: rule.name })} ${this.s.savedBody}` });
        void this.loadVersions();
      }
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.loadError.set(x);
    }
  }

  async reload(): Promise<void> {
    if (!this.id) return;
    try {
      const r = await this.api.get<AutRule>(`/automation/rules/${this.id}`);
      this.rule.set(r);
      this.fromRule(r);
      void this.loadVersions();
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.loadError.set(x);
    }
  }

  private async loadVersions(): Promise<void> {
    if (!this.id) return;
    try {
      const list = itemsOf<AutVersion>(await this.api.get<unknown>(`/automation/rules/${this.id}/versions`));
      this.versions.set([...list].sort((a, b) => b.version - a.version));
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.versions.set([]);
    }
  }

  /** Teams and roles for notify and assign (each on its own; one slow list never holds the form). */
  private loadRefs(): void {
    void this.api.get<unknown>('/teams', { pageSize: 200, status: 'active' })
      .then((b) => this.teams.set(itemsOf<{ id: string; name: string }>(b).map((t) => ({ id: t.id, name: t.name }))))
      .catch(() => this.teams.set([]));
    void this.api.get<unknown>('/roles', { status: 'active' })
      .then((b) => this.roles.set(itemsOf<{ id: string; name: string }>(b).map((r) => ({ id: r.id, name: r.name }))))
      .catch(() => this.roles.set([]));
  }

  /** The lists only one action kind needs, read when that kind is first shown. */
  private ensureRefs(kind: string): void {
    if (kind === 'set_field' && !this.loaded.priorities) {
      this.loaded.priorities = true;
      void this.api.get<{ priorities?: { code: string; label: string }[] }>('/work-orders/lookups')
        .then((b) => this.priorities.set((b?.priorities ?? []).map((p) => ({ code: p.code, label: p.label }))))
        .catch(() => this.priorities.set([]));
    }
    if (kind === 'create_work_order' && !this.loaded.woTemplates) {
      this.loaded.woTemplates = true;
      void this.api.get<unknown>('/checklists/work-order-templates')
        .then((b) => this.woTemplates.set(itemsOf<{ id: string; name: string }>(b).map((t) => ({ id: t.id, name: t.name }))))
        .catch(() => this.woTemplates.set([]));
    }
  }

  private fromRule(r: AutRule): void {
    this.name.set(r.name ?? '');
    this.description.set(r.description ?? '');
    this.triggerEvent.set(r.triggerEvent ?? '');
    this.allSites.set(r.siteIds === null || r.siteIds === undefined);
    this.siteIds.set(r.siteIds ?? []);
    this.conds.set((r.conditions ?? []).map((c) => ({
      field: c.field, op: c.op, value: Array.isArray(c.value) || c.value === null || c.value === undefined ? '' : String(c.value),
      values: Array.isArray(c.value) ? c.value.map((v) => String(v)) : [],
    })));
    this.acts.set((r.actions ?? []).map((a) => this.actFrom(a)));
    for (const a of this.acts()) this.ensureRefs(a.kind);
    this.cooldown.set(r.cooldownMinutes === null || r.cooldownMinutes === undefined ? '' : String(r.cooldownMinutes));
    this.includeImports.set(r.includeImports === true);
    this.errors.set({});
  }

  /** A stored action as draft strings (the QA fixture's recipientKind / template are read as recipients / message). */
  private actFrom(a: AutAction): ActDraft {
    const raw = (a.params ?? {}) as Record<string, unknown>;
    const p: Record<string, string> = {};
    for (const [k, v] of Object.entries(raw)) if (v !== null && v !== undefined && typeof v !== 'object') p[k] = String(v);
    if (a.kind === 'notify') {
      p['recipients'] ??= p['recipientKind'] ?? '';
      p['message'] ??= p['template'] ?? '';
    }
    if (a.kind === 'assign' && !p['target']) p['target'] = raw['queue'] === true || !raw['teamId'] ? 'queue' : 'team';
    return { kind: a.kind, p };
  }

  // ------------------------------------------------------------------------------------------- draft edits

  toggleSite(id: string, on: boolean): void {
    this.siteIds.update((l) => (on ? [...l.filter((x) => x !== id), id] : l.filter((x) => x !== id)));
  }

  addCond(): void {
    this.conds.update((l) => [...l, { field: '', op: '', value: '', values: [] }]);
  }

  removeCond(i: number): void {
    this.conds.update((l) => l.filter((_, j) => j !== i));
    this.errors.set({});
  }

  setCondField(i: number, field: string): void {
    const fd = this.fieldOf(field);
    this.setCond(i, { field, op: fd ? (this.opsOf(fd)[0]?.op ?? '') : '', value: '', values: [] });
  }

  setCond(i: number, patch: Partial<CondDraft>): void {
    this.conds.update((l) => l.map((c, j) => (j === i ? { ...c, ...patch } : c)));
  }

  setCondMulti(i: number, el: HTMLSelectElement): void {
    this.setCond(i, { values: [...el.selectedOptions].map((o) => o.value) });
  }

  addAct(): void {
    if (this.acts().length >= MAX_ACTIONS) return;
    this.acts.update((l) => [...l, { kind: '', p: {} }]);
  }

  removeAct(i: number): void {
    this.acts.update((l) => l.filter((_, j) => j !== i));
    this.errors.set({});
  }

  setKind(i: number, kind: string): void {
    const p: Record<string, string> = kind === 'assign' ? { target: this.assignTargets()[0]?.kind ?? 'team' } : {};
    this.acts.update((l) => l.map((a, j) => (j === i ? { kind, p } : a)));
    this.ensureRefs(kind);
  }

  setParam(i: number, key: string, value: string): void {
    this.acts.update((l) => l.map((a, j) => (j === i ? { ...a, p: { ...a.p, [key]: value } } : a)));
  }

  // ------------------------------------------------------------------------------------------- catalog helpers

  fieldOf(code: string): CatalogField | undefined {
    return code ? this.catalog()?.conditionFields.find((f) => f.field === code) : undefined;
  }

  opsOf(fd: CatalogField): { op: string; label: string }[] {
    const all = this.catalog()?.operators ?? [];
    if (!all.length) return fd.operators.map((op) => ({ op, label: op }));
    return all.filter((o) => fd.operators.includes(o.op));
  }

  valueKind(fd: CatalogField, op: string): 'none' | 'multi' | 'options' | 'number' | 'text' {
    if (NO_VALUE_OPS.includes(op)) return 'none';
    const options = !!fd.values?.length;
    if (options) return LIST_OPS.includes(op) ? 'multi' : 'options';
    return fd.type === 'number' || NUMBER_OPS.includes(op) ? 'number' : 'text';
  }

  // ------------------------------------------------------------------------------------------- validation and save

  private validate(): Record<string, string> {
    const e: Record<string, string> = {};
    if (!this.name().trim()) e['name'] = this.s.errName;
    if (!this.triggerEvent()) e['triggerEvent'] = this.s.errEvent;
    if (!this.allSites() && !this.siteIds().length) e['siteIds'] = this.s.errSites;
    this.conds().forEach((c, i) => {
      const fd = this.fieldOf(c.field);
      if (!fd) {
        e[this.ck(i, 'field')] = this.s.errField;
        return;
      }
      if (!c.op) e[this.ck(i, 'op')] = this.s.errOp;
      const kind = this.valueKind(fd, c.op);
      if (kind === 'multi' && !c.values.length) e[this.ck(i, 'value')] = this.s.errValue;
      else if ((kind === 'options' || kind === 'text') && !c.value.trim()) e[this.ck(i, 'value')] = this.s.errValue;
      else if (kind === 'number' && (c.value.trim() === '' || Number.isNaN(Number(c.value)))) e[this.ck(i, 'value')] = this.s.errNumber;
    });
    if (!this.acts().length) e['actions'] = this.s.errActions;
    this.acts().forEach((a, i) => {
      const need = (key: string, msg: string) => {
        if (!(a.p[key] ?? '').trim()) e[this.pk(i, key)] = msg;
      };
      if (!a.kind) e[this.ak(i, 'kind')] = this.s.errKind;
      if (a.kind === 'notify') {
        need('recipients', this.s.errRecipients);
        if (a.p['recipients'] === 'role') need('roleId', this.s.errRole);
        if (a.p['recipients'] === 'team') need('teamId', this.s.errTeam);
        need('message', this.s.errMessage);
      }
      if (a.kind === 'assign' && a.p['target'] !== 'queue') need('teamId', this.s.errTeam);
      if (a.kind === 'set_field') {
        need('field', this.s.errSetField);
        if (a.p['field']) need('value', this.s.errNewValue);
      }
      if (a.kind === 'create_work_order') need('templateId', this.s.errWoTemplate);
    });
    const cd = this.cooldown().trim();
    if (cd && !/^\d+$/.test(cd)) e['cooldownMinutes'] = this.s.errCooldown;
    return e;
  }

  private conditionValue(c: CondDraft): unknown {
    const fd = this.fieldOf(c.field)!;
    const kind = this.valueKind(fd, c.op);
    const isBool = fd.type === 'bool' || fd.type === 'boolean';
    const typed = (v: string): unknown => (isBool && (v === 'true' || v === 'false') ? v === 'true' : v);
    switch (kind) {
      case 'none': return null;
      case 'multi': return c.values.map(typed);
      case 'options': return typed(c.value);
      case 'number': return Number(c.value);
      default: return LIST_OPS.includes(c.op) ? c.value.split(',').map((x) => x.trim()).filter(Boolean) : c.value.trim();
    }
  }

  private actionParams(a: ActDraft): Record<string, unknown> {
    const p = a.p;
    switch (a.kind) {
      case 'notify': {
        const out: Record<string, unknown> = { recipients: p['recipients'], message: (p['message'] ?? '').trim() };
        if (p['recipients'] === 'role') out['roleId'] = p['roleId'];
        if (p['recipients'] === 'team') out['teamId'] = p['teamId'];
        return out;
      }
      case 'assign': return p['target'] === 'queue' ? { queue: true } : { teamId: p['teamId'] };
      case 'set_field': return { field: p['field'], value: p['value'] };
      case 'create_work_order': return { templateId: p['templateId'] };
      default: return {};
    }
  }

  private body(): Record<string, unknown> {
    const cd = this.cooldown().trim();
    const conditions: AutCondition[] = this.conds().map((c) => ({ field: c.field, op: c.op, value: this.conditionValue(c) }));
    const actions: AutAction[] = this.acts().map((a) => ({ kind: a.kind, params: this.actionParams(a) }));
    return {
      name: this.name().trim(), description: this.description().trim() || null, triggerEvent: this.triggerEvent(),
      siteIds: this.allSites() ? null : [...this.siteIds()],
      conditions, actions, cooldownMinutes: cd ? Number(cd) : null, includeImports: this.includeImports(),
    };
  }

  async save(): Promise<void> {
    if (this.ro() || this.busy()) return;
    this.failure.set(null);
    const errs = this.validate();
    this.errors.set(errs);
    if (Object.keys(errs).length) {
      setTimeout(() => (document.querySelector(`form[data-ww-form="${this.formKey}"] [aria-invalid="true"], #aut-acts-e`) as HTMLElement | null)?.focus?.());
      return;
    }
    this.busy.set(true);
    try {
      if (this.isNew) {
        const made = await this.api.post<AutRule>('/automation/rules', this.body());
        this.dirty.clear(this.formKey);
        this.toast.show(fmt(this.s.savedNew, { name: made.name ?? this.name() }));
        this.flash.set(made.id, 'saved');
        await this.router.navigate(['/admin/automation/rules', made.id], { replaceUrl: true });
        return;
      }
      const before = this.rule()!;
      const res = await this.api.put<AutRule | null>(`/automation/rules/${this.id}`, { ...this.body(), priority: before.priority ?? null, rowVersion: before.rowVersion });
      const r = res && typeof res === 'object' && 'id' in res ? res : await this.api.get<AutRule>(`/automation/rules/${this.id}`);
      this.dirty.clear(this.formKey);
      this.rule.set(r);
      this.fromRule(r);
      void this.loadVersions();
      const tail = r.state === 'enabled' && r.enabledVersion && r.enabledVersion !== r.currentVersion
        ? fmt(this.s.savedRunning, { v: r.enabledVersion, n: r.currentVersion }) : this.s.savedDraft;
      const text = fmt(this.s.savedEdit, { name: r.name, n: r.currentVersion, running: tail });
      this.note.set({ title: fmt(this.s.savedTitle, { n: r.currentVersion }), body: `${text} ${this.s.savedBody}` });
      this.toast.show(text);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      const fe = errorsOf(x);
      if (Object.keys(fe).length) {
        this.errors.set(fe);
        this.failure.set(this.s.fixProblems);
      } else this.failure.set(detailOf(x, this.s.saveFailed));
    } finally {
      this.busy.set(false);
    }
  }

  ask(verb: AutVerb): void {
    if (verb === 'retire' ? this.canAdminister : this.canEnable) this.asking.set(verb);
  }

  // ------------------------------------------------------------------------------------------- template helpers

  err = (key: string) => this.errors()[key] ?? null;
  ck = (i: number, k: string) => `conditions[${i}].${k}`;
  ak = (i: number, k: string) => `actions[${i}].${k}`;
  pk = (i: number, k: string) => `actions[${i}].params.${k}`;
  shownParams = (kind: string) => ['kind', ...(PARAM_KEYS[kind] ?? []).map((k) => `params.${k}`)];
  /** Errors under a prefix that no control shows (a server key such as "actions[1].params" or "actions[0]"). */
  restErrors = (prefix: string, shown: string[]) =>
    Object.entries(this.errors()).filter(([k]) => k.startsWith(prefix) && !shown.some((s) => k === `${prefix}.${s}`)).map(([, v]) => v);
  condLabel = (tpl: string, i: number) => fmt(tpl, { n: i + 1 });
  condName = (i: number) => fmt(this.s.condition, { n: i + 1 });
  actionsUsed = () => fmt(this.s.actionsUsed, { n: this.acts().length });
  versionText = (r: AutRule) => `${fmt(this.s.current, { n: r.currentVersion })}, ${r.enabledVersion ? fmt(this.s.running, { n: r.enabledVersion }) : this.s.notRunning}`;
  enableVersionText = (r: AutRule) => fmt(this.s.enableVersion, { n: r.currentVersion });
  versionName = (v: AutVersion) => fmt(this.s.versionLine, { n: v.version });
  versionBy = (v: AutVersion) => (v.createdAt ? fmt(this.s.versionBy, { at: at(v.createdAt, this.zone), name: v.createdByName ?? this.c.dash }) : '');
  versionState = (v: AutVersion) => ((v.enabled ?? v.version === this.rule()?.enabledVersion) ? this.s.versionEnabled : this.s.versionNotEnabled);
}
