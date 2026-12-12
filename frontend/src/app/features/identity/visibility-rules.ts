import { ChangeDetectionStrategy, Component, DestroyRef, OnInit, computed, inject, signal } from '@angular/core';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { Session } from '../../core/session';
import { DirtyTracker } from '../../shell/dirty';
import { StateBanner } from '../../shell/ui';
import { WoDialog } from '../work-orders/dialog';
import { OperationIds, Ref, TypeRef, VisibilityRule, listOf, recordTypes, refs, sentence } from './r4-models';
import { r4 } from './r4-strings';

/**
 * scr-idn-visibility-rules (/admin/identity/visibility-rules; PEN-32, D14, roles.view): a record type visible only to a role, a field hidden
 * from a role. "New rule" needs roles.administer.
 */
@Component({
  selector: 'ww-visibility-rules',
  imports: [RouterLink, StateBanner],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/admin/roles">{{ s.crumb }}</a></li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead">
      <div><h1>{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div>
      <div class="ww-mainaction">
        @if (canAdminister) { <a class="ww-btn ww-btn--primary" routerLink="/admin/identity/visibility-rules/new">{{ s.newRule }}</a> }
        @else { <button type="button" class="ww-btn" disabled aria-describedby="vis-new-why">{{ s.newRule }}</button><span class="ww-mainaction-why" id="vis-new-why">{{ s.newWhy }}</span> }
      </div>
    </div>
    <ww-state [error]="error()" [what]="s.what" (retry)="load()" />
    @if (rows(); as list) {
      @if (list.length === 0) { <div class="ww-empty"><h2>{{ s.none }}</h2><p>{{ s.noneBody }}</p></div> }
      @else {
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ s.caption }}</caption>
          <thead><tr><th scope="col">{{ s.recordType }}</th><th scope="col">{{ s.field }}</th><th scope="col">{{ s.effect }}</th><th scope="col">{{ s.role }}</th>
            <th scope="col">{{ s.source }}</th><th scope="col">{{ c.status }}</th></tr></thead>
          <tbody>@for (r of list; track r.id) {
            <tr><td><a [routerLink]="['/admin/identity/visibility-rules', r.id]">{{ typeName(r.subjectCode) }}</a></td><td>{{ r.fieldCode ?? c.dash }}</td>
              <td>{{ effectText(r.effect) }}</td><td>{{ r.roleName ?? c.dash }}</td><td>{{ sourceText(r.source) }}</td><td>{{ r.retiredAt ? c.retired : c.active }}</td></tr>
          }</tbody></table></div>
      }
    } @else if (!error()) { <div class="ww-loading" role="status">{{ c.loading }}</div> }
  `,
})
export class VisibilityRuleListPage implements OnInit {
  readonly s = r4.vis;
  readonly c = r4.common;
  private readonly api = inject(Api);
  private readonly ops = new OperationIds(); // Run 9 R4: X-Client-Operation-Id per submit
  readonly canAdminister = inject(Session).can('roles.administer');
  readonly types = signal<TypeRef[]>([]);
  readonly rows = signal<VisibilityRule[] | null>(null);
  readonly error = signal<ApiError | null>(null);
  typeName = (code: string) => this.types().find((t) => t.code === code)?.name ?? code;
  effectText = (e: string) => r4.vis.effects[e] ?? e;
  sourceText = (s: string | null | undefined) => (s ? (r4.vis.sources[s] ?? s) : r4.common.dash);

  ngOnInit(): void {
    void recordTypes(this.api).then((l) => this.types.set(l));
    void this.load();
  }

  async load(): Promise<void> {
    this.error.set(null);
    try {
      this.rows.set(listOf<VisibilityRule>(await this.api.get<unknown>('/visibility-rules')));
    } catch (e) {
      this.error.set(e as ApiError);
    }
  }
}

/**
 * scr-idn-visibility-rule (/admin/identity/visibility-rules/new and /:id; PEN-32-AC1/AC7): kind (record type or field), record type, field
 * code, role and effect ("Visible only to" or "Hidden from"), note. The kind, record type and field are fixed after creation; Retire (a
 * reason) ends a rule, there is no delete. Writes need roles.administer.
 */
@Component({
  selector: 'ww-visibility-rule',
  imports: [RouterLink, StateBanner, WoDialog],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`.vis-acts{display:flex;flex-wrap:wrap;gap:var(--ww-s2)}.vis-dialog .ww-textarea{width:100%;max-width:100%;box-sizing:border-box}`],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/admin/identity/visibility-rules">{{ s.title }}</a></li>
      <li aria-current="page">{{ isNew ? s.newTitle : heading() }}</li></ol></nav>
    @if (loadError(); as e) { <ww-state [error]="e" [what]="s.what" (retry)="load()" /> }
    @else if (isNew || current()) {
      <div class="ww-pagehead">
        <div><h1>{{ isNew ? s.newTitle : heading() }}</h1></div>
        @if (!isNew && canAdminister && !current()?.retiredAt) { <div class="vis-acts"><button type="button" class="ww-btn ww-btn--danger" (click)="askRetire()">{{ c.retire }}</button></div> }
      </div>
      @if (notice(); as n) { <div class="ww-banner ww-banner--success" role="status"><span class="ww-banner-ico" aria-hidden="true">&#10003;</span><p>{{ n }}</p></div> }
      @if (current()?.retiredAt) { <div class="ww-banner ww-banner--locked" role="status"><span class="ww-banner-ico" aria-hidden="true">&#128274;</span><p>{{ s.retiredNote }}</p></div> }
      <div class="ww-card">
        @if (formError(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><p>{{ f }}</p></div> }
        <form data-ww-form="visibility-rule" class="ww-form" (submit)="$event.preventDefault(); save()" novalidate>
          <div class="ww-field" [class.is-invalid]="err()['kind']"><label for="vis-kind">{{ s.kind }} <span class="ww-req">{{ c.req }}</span></label>
            <select class="ww-select" id="vis-kind" name="subjectKind" [disabled]="!isNew || readOnly()" (change)="setKind($any($event.target).value)">
              <option value="" [selected]="!kind()">{{ c.choose }}</option>
              <option value="record_type" [selected]="kind() === 'record_type'">{{ kindText('record_type') }}</option>
              <option value="field" [selected]="kind() === 'field'">{{ kindText('field') }}</option>
            </select>@if (err()['kind']) { <span class="ww-error">{{ err()['kind'] }}</span> }</div>
          <div class="ww-field" [class.is-invalid]="err()['type']"><label for="vis-type">{{ s.recordType }} <span class="ww-req">{{ c.req }}</span></label>
            <select class="ww-select" id="vis-type" name="subjectCode" [disabled]="!isNew || readOnly()" (change)="code.set($any($event.target).value)">
              <option value="" [selected]="!code()">{{ s.chooseType }}</option>
              @for (t of typeChoices(); track t.code) { <option [value]="t.code" [selected]="code() === t.code">{{ t.name }}</option> }
            </select>@if (err()['type']) { <span class="ww-error">{{ err()['type'] }}</span> }</div>
          @if (kind() === 'field') {
            <div class="ww-field" [class.is-invalid]="err()['field']"><label for="vis-field">{{ s.field }} <span class="ww-req">{{ c.req }}</span></label>
              <input class="ww-input ww-mono" id="vis-field" name="fieldCode" maxlength="100" autocomplete="off" [disabled]="!isNew || readOnly()" aria-describedby="vis-field-h"
                [value]="fieldCode()" (input)="fieldCode.set($any($event.target).value)" />
              <span class="ww-hint" id="vis-field-h">{{ s.fieldHint }}</span>@if (err()['field']) { <span class="ww-error">{{ err()['field'] }}</span> }</div>
          }
          <div class="ww-field" [class.is-invalid]="err()['role']"><label for="vis-role">{{ s.role }} <span class="ww-req">{{ c.req }}</span></label>
            <select class="ww-select" id="vis-role" name="roleId" [disabled]="readOnly()" (change)="role.set($any($event.target).value)">
              <option value="" [selected]="!role()">{{ s.chooseRole }}</option>
              @for (x of roleChoices(); track x.id) { <option [value]="x.id" [selected]="role() === x.id">{{ x.name }}</option> }
            </select>@if (err()['role']) { <span class="ww-error" role="alert">{{ err()['role'] }}</span> }</div>
          <div class="ww-field" [class.is-invalid]="err()['effect']"><label for="vis-effect">{{ s.effect }} <span class="ww-req">{{ c.req }}</span></label>
            <select class="ww-select" id="vis-effect" name="effect" [disabled]="readOnly()" (change)="effect.set($any($event.target).value)">
              <option value="" [selected]="!effect()">{{ s.chooseEffect }}</option>
              <option value="visible_only" [selected]="effect() === 'visible_only'">{{ effectText('visible_only') }}</option>
              <option value="hide" [selected]="effect() === 'hide'">{{ effectText('hide') }}</option>
            </select>@if (err()['effect']) { <span class="ww-error">{{ err()['effect'] }}</span> }</div>
          <div class="ww-field"><label for="vis-note">{{ s.note }} <span class="ww-req">{{ c.opt }}</span></label>
            <textarea class="ww-textarea" id="vis-note" name="note" rows="2" maxlength="1000" [disabled]="readOnly()" [value]="note()" (input)="note.set($any($event.target).value)"></textarea></div>
          @if (!readOnly()) {
            <div class="ww-formfoot"><button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ busy() ? c.saving : (isNew ? s.create : s.save) }}</button></div>
          }
        </form>
      </div>
      @if (asking()) {
        <ww-wo-dialog [heading]="s.retireTitle" [intro]="c.retireIntro" (dismissed)="dismiss()">
          <form data-ww-form="visibility-rule-retire" class="ww-form vis-dialog" (submit)="$event.preventDefault(); retire()" novalidate>
            @if (dialogError(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><p>{{ f }}</p></div> }
            <div class="ww-field"><label for="vis-r-reason">{{ c.reason }} <span class="ww-req">{{ c.req }}</span></label>
              <textarea class="ww-textarea" id="vis-r-reason" name="reason" rows="3" maxlength="1000" [value]="retireReason()" (input)="retireReason.set($any($event.target).value)"></textarea></div>
            <div class="ww-formfoot"><button type="button" class="ww-btn" (click)="dismiss()">{{ c.cancel }}</button>
              <button type="submit" class="ww-btn ww-btn--danger" [disabled]="busy()">{{ c.retire }}</button></div>
          </form>
        </ww-wo-dialog>
      }
    } @else { <div class="ww-loading" role="status">{{ c.loading }}</div> }
  `,
})
export class VisibilityRulePage implements OnInit {
  readonly s = r4.vis;
  readonly c = r4.common;
  private readonly api = inject(Api);
  private readonly ops = new OperationIds(); // Run 9 R4: X-Client-Operation-Id per submit
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly destroyRef = inject(DestroyRef);
  private readonly dirty = inject(DirtyTracker);
  readonly canAdminister = inject(Session).can('roles.administer');
  isNew = false;
  private id = '';
  readonly current = signal<VisibilityRule | null>(null);
  readonly loadError = signal<ApiError | null>(null);
  readonly formError = signal<string | null>(null);
  readonly dialogError = signal<string | null>(null);
  readonly notice = signal<string | null>(null);
  readonly busy = signal(false);
  readonly asking = signal(false);
  readonly err = signal<Record<string, string>>({});
  readonly kind = signal('');
  readonly code = signal('');
  readonly fieldCode = signal('');
  readonly role = signal('');
  readonly effect = signal('');
  readonly note = signal('');
  readonly retireReason = signal('');
  readonly types = signal<TypeRef[]>([]);
  readonly roles = signal<Ref[]>([]);
  readonly readOnly = computed(() => !this.canAdminister || !!this.current()?.retiredAt);
  readonly typeChoices = computed(() => {
    const list = this.types();
    return !this.code() || list.some((t) => t.code === this.code()) ? list : [...list, { code: this.code(), name: this.code() }];
  });
  readonly roleChoices = computed(() => {
    const list = this.roles();
    const id = this.current()?.roleId ?? null;
    if (!id || list.some((x) => x.id === id)) return list;
    return [...list, { id, name: this.current()?.roleName ?? id }];
  });
  heading = () => {
    const r = this.current();
    if (!r) return '';
    const type = this.types().find((t) => t.code === r.subjectCode)?.name ?? r.subjectCode;
    return r.fieldCode ? `${type}: ${r.fieldCode}` : type;
  };
  kindText = (k: string) => r4.vis.kinds[k] ?? k;
  effectText = (e: string) => r4.vis.effects[e] ?? e;

  ngOnInit(): void {
    void recordTypes(this.api).then((l) => this.types.set(l));
    void refs(this.api, '/roles', { status: 'active' }).then((l) => this.roles.set(l));
    const sub = this.route.paramMap.subscribe((p) => {
      const id = p.get('id');
      this.isNew = !id || id === 'new';
      this.id = id ?? '';
      if (!this.isNew) void this.load();
    });
    this.destroyRef.onDestroy(() => sub.unsubscribe());
  }

  async load(): Promise<void> {
    this.loadError.set(null);
    try {
      const r = await this.api.get<VisibilityRule>(`/visibility-rules/${this.id}`);
      this.current.set(r);
      this.kind.set(r.subjectKind);
      this.code.set(r.subjectCode);
      this.fieldCode.set(r.fieldCode ?? '');
      this.role.set(r.roleId ?? '');
      this.effect.set(r.effect);
      this.note.set(r.note ?? '');
    } catch (e) {
      this.loadError.set(e as ApiError);
    }
  }

  setKind(k: string): void {
    this.kind.set(k);
    if (k !== 'field') this.fieldCode.set('');
  }

  async save(): Promise<void> {
    if (this.busy() || this.readOnly()) return;
    const e: Record<string, string> = {};
    if (!this.kind()) e['kind'] = this.s.kindRequired;
    if (!this.code()) e['type'] = this.s.typeRequired;
    if (this.kind() === 'field' && !this.fieldCode().trim()) e['field'] = this.s.fieldRequired;
    if (!this.role()) e['role'] = this.s.roleRequired;
    if (!this.effect()) e['effect'] = this.s.effectRequired;
    this.err.set(e);
    if (Object.keys(e).length) return;
    const r = this.current();
    const body = {
      subjectKind: this.kind(), subjectCode: this.code(), fieldCode: this.kind() === 'field' ? this.fieldCode().trim() : null, roleId: this.role() || null,
      effect: this.effect(), note: this.note().trim() || null, rowVersion: r?.rowVersion ?? null,
    };
    this.busy.set(true);
    this.formError.set(null);
    this.notice.set(null);
    try {
      if (r) {
        await this.ops.run('visibility-edit', (h) => this.api.put(`/visibility-rules/${r.id}`, body, h));
        this.dirty.clear('visibility-rule');
        this.notice.set(this.s.saved);
        await this.load();
      } else {
        const made = await this.ops.run('visibility-new', (h) => this.api.post<VisibilityRule>('/visibility-rules', body, h));
        this.dirty.clear('visibility-rule');
        if (made?.id) await this.router.navigate(['/admin/identity/visibility-rules', made.id], { replaceUrl: true });
        this.notice.set(this.s.created);
      }
    } catch (x) {
      this.formError.set(sentence(x, this.c.failed));
    } finally {
      this.busy.set(false);
    }
  }

  askRetire(): void {
    this.dialogError.set(null);
    this.retireReason.set('');
    this.asking.set(true);
  }

  dismiss(): void {
    this.dirty.clear('visibility-rule-retire');
    this.asking.set(false);
  }

  async retire(): Promise<void> {
    const r = this.current();
    if (!r || this.busy()) return;
    this.busy.set(true);
    this.dialogError.set(null);
    try {
      await this.ops.run('visibility-retire', (h) => this.api.post(`/visibility-rules/${r.id}/retire`, { reason: this.retireReason().trim() || null }, h));
      this.dismiss();
      this.notice.set(this.s.retired);
      await this.load();
    } catch (x) {
      this.dialogError.set(sentence(x, this.c.failed));
    } finally {
      this.busy.set(false);
    }
  }
}
