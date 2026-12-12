import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { MatDialog } from '@angular/material/dialog';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { rq2 } from '../../core/strings/requests-r2b';
import { DirtyTracker } from '../../shell/dirty';
import { Saved } from '../../shell/feedback';
import { ConfirmDialog, StateBanner } from '../../shell/ui';
import { StatusBadge } from '../../shell/table/status-badge';
import { ListFoot } from '../../shell/table/list-foot';
import { WRQ_CATEGORY_FORM } from './form-keys';
import { codeOf, messageOf } from './models';
import { CategoryField, CategoryVersionView, CategoryView, FIELD_TYPES, TeamOption, allPages, keyFor, listOf, versionOf } from './models-r2b';

/** The system code of the locked seed category "Other" (F33: it cannot be retired). */
export const OTHER_CODE = 'other';

/** Active teams for the "Route to" choice (GET /teams, every page; teams.view). An empty list when they cannot be read. */
export async function activeTeams(api: Api): Promise<TeamOption[]> {
  try {
    const teams = await allPages<TeamOption>((page) => api.get<{ items: TeamOption[]; total: number }>('/teams', { page, pageSize: 100, status: 'active' }));
    return teams.filter((t) => !t.status || t.status === 'active').sort((a, b) => a.name.localeCompare(b.name));
  } catch {
    return [];
  }
}

/**
 * scr-wrq-category-list (/admin/requests/categories; WRQ-11). Readable by reviewers (requests.triage), changed with
 * requests.administer (Add category is shown only then). Name (link to the form), the team it routes to (else the site
 * default queue), the number of questions and required questions, whether any question shows on the public form, the
 * current form version and the status; "Other" is marked as always offered.
 */
@Component({
  selector: 'ww-request-categories',
  imports: [RouterLink, StateBanner, StatusBadge, ListFoot],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li>{{ c.crumbSettings }}</li><li>{{ c.crumbRequests }}</li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div>
      @if (canEdit) { <div class="ww-actions"><a class="ww-btn ww-btn--primary" routerLink="/admin/requests/categories/new">{{ s.add }}</a></div> }</div>
    @if (!canEdit) { <p><span class="ww-chip ww-chip--info">{{ s.readOnly }}</span></p> }
    @if (loadError(); as e) {
      <ww-state [error]="e" [what]="s.what" (retry)="load()" />
    } @else if (loading()) {
      <div class="ww-card" role="status" aria-live="polite"><div class="ww-progress"><i></i></div><div class="ww-loading">{{ s.loading }}</div></div>
    } @else if (!rows().length) {
      <div class="ww-empty"><h2>{{ s.empty }}</h2><p>{{ s.emptyBody }}</p></div>
    } @else {
      <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table">
        <caption class="ww-sr">{{ s.caption }}</caption>
        <thead><tr><th scope="col">{{ s.colName }}</th><th scope="col">{{ s.colRoutes }}</th><th scope="col">{{ s.colQuestions }}</th><th scope="col">{{ s.colRequired }}</th>
          <th scope="col">{{ s.colPublic }}</th><th scope="col">{{ s.colVersion }}</th><th scope="col">{{ s.colStatus }}</th></tr></thead>
        <tbody>@for (k of rows(); track k.id) {
          <tr><td><a class="ww-rec" [routerLink]="['/admin/requests/categories', k.id]">{{ k.name }}</a></td>
            <td>{{ teamOf(k) }}</td><td>{{ k.fields.length }}</td><td>{{ requiredCount(k) }}</td><td>{{ publicText(k) }}</td><td>{{ version(k) }}</td>
            <td><span class="ww-rq-st"><ww-status-badge [label]="k.active ? s.active : s.retired" [tone]="k.active ? 'success' : 'neutral'" />
              @if (k.systemCode === other) { <ww-status-badge [label]="s.locked" tone="info" /> }</span></td></tr>
        }</tbody>
      </table></div>
      <ww-list-foot [shown]="rows().length" [total]="rows().length" [noun]="s.noun" [showZone]="false" />
    }
  `,
})
export class CategoryListPage implements OnInit {
  readonly s = rq2.catList;
  readonly c = rq2.common;
  readonly other = OTHER_CODE;
  private readonly api = inject(Api);
  readonly canEdit = inject(Session).can('requests.administer');
  readonly loading = signal(true);
  readonly loadError = signal<ApiError | null>(null);
  readonly rows = signal<CategoryView[]>([]);
  private readonly teams = signal<Map<string, string>>(new Map());

  version = (k: CategoryView) => versionOf(k);
  requiredCount = (k: CategoryView) => k.fields.filter((f) => f.required).length;
  publicText = (k: CategoryView) => (k.fields.some((f) => f.visibleToAnonymous) ? this.s.publicYes : this.s.publicNo);
  teamOf = (k: CategoryView) => k.defaultTeamName || (k.defaultTeamId ? this.teams().get(k.defaultTeamId) : '') || this.s.noTeam;

  ngOnInit(): void {
    void this.load();
  }

  async load(): Promise<void> {
    this.loading.set(true);
    this.loadError.set(null);
    try {
      const list = listOf(await this.api.get<CategoryView[] | { items: CategoryView[] }>('/admin/requests/categories'));
      this.rows.set([...list].sort((a, b) => (a.sortOrder ?? 1e9) - (b.sortOrder ?? 1e9) || a.name.localeCompare(b.name)));
      if (list.some((k) => k.defaultTeamId && !k.defaultTeamName)) this.teams.set(new Map((await activeTeams(this.api)).map((t) => [t.id, t.name])));
    } catch (x) {
      this.loadError.set(x as ApiError);
    } finally {
      this.loading.set(false);
    }
  }
}

/** One question row of the form while it is edited (choices as typed, one per line). */
interface QuestionDraft {
  uid: number;
  key: string;
  label: string;
  type: string;
  required: boolean;
  visibleToAnonymous: boolean;
  choices: string;
}

interface CategoryDraft {
  name: string;
  defaultTeamId: string;
  sortOrder: string;
  note: string;
  questions: QuestionDraft[];
}

/** Client checks (the server repeats every one). Keys: name, sortOrder, and q<uid>-label / q<uid>-choices per question. */
export function validateCategory(d: CategoryDraft): Record<string, string> {
  const t = rq2.catForm;
  const e: Record<string, string> = {};
  const name = d.name.trim();
  if (!name) e['name'] = t.nameRequired;
  else if (name.length > 100) e['name'] = t.nameLong;
  if (d.sortOrder.trim() && !/^-?\d+$/.test(d.sortOrder.trim())) e['sortOrder'] = t.sortInvalid;
  const seen = new Set<string>();
  for (const q of d.questions) {
    const label = q.label.trim();
    if (!label) e[`q${q.uid}-label`] = t.questionRequired;
    else if (seen.has(label.toLowerCase())) e[`q${q.uid}-label`] = t.questionDup;
    seen.add(label.toLowerCase());
    if (q.type === 'pick' && !choicesOf(q).length) e[`q${q.uid}-choices`] = t.choicesRequired;
  }
  return e;
}

function choicesOf(q: QuestionDraft): string[] {
  return [...new Set(q.choices.split('\n').map((c) => c.trim()).filter((c) => c))];
}

/** The fields JSON of a save: existing keys are kept, new questions get a key from their text. */
export function fieldsOf(questions: readonly QuestionDraft[]): CategoryField[] {
  const taken = new Set(questions.filter((q) => q.key).map((q) => q.key));
  return questions.map((q) => {
    let key = q.key;
    if (!key) {
      key = keyFor(q.label, taken);
      taken.add(key);
    }
    return { key, label: q.label.trim(), type: q.type, required: q.required, options: q.type === 'pick' ? choicesOf(q) : [], visibleToAnonymous: q.visibleToAnonymous };
  });
}

/**
 * scr-wrq-category-form (/admin/requests/categories/new and /:id; WRQ-11 AC1-AC5, F33). Name, the team it routes to
 * (optional: the site default queue otherwise), the list order, and the extra questions as a sub-grid (question text,
 * type, required, shown on the public form: off by default, and choices for a pick list). Saving changed questions
 * creates a new form version (the version note says why); the current version and the version history are shown.
 * "Other" cannot be retired. Without requests.administer the form is read only with the reason.
 */
@Component({
  selector: 'ww-request-category-form',
  imports: [RouterLink, StateBanner],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`
    :host { display: block; min-width: 0; }
    .ww-rq-plain { border: 0; padding: 0; margin: 0; min-width: 0; }
    .ww-rq-q { border: 1px solid var(--ww-border); border-radius: 4px; padding: var(--ww-s3); margin: 0 0 var(--ww-s3); }
    .ww-rq-q legend { font-weight: 600; }
    .ww-rq-qgrid { display: grid; grid-template-columns: repeat(auto-fit, minmax(min(100%, 200px), 1fr)); gap: var(--ww-s3); align-items: end; }
    .ww-rq-q .ww-check label { min-height: 44px; display: inline-flex; align-items: center; }
  `],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li>{{ c.crumbSettings }}</li><li><a routerLink="/admin/requests/categories">{{ rq2.catList.title }}</a></li>
      <li aria-current="page">{{ isNew ? s.crumbNew : (loaded()?.name ?? '') }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ title() }}</h1>
      @if (loaded(); as k) { <p class="ww-sub">{{ currentVersion() }}</p> }</div></div>
    @if (isNew && !canEdit) {
      <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
        <div><h2>{{ s.deniedTitle }}</h2><p>{{ s.deniedBody }}</p></div></div>
    } @else if (loadError(); as e) {
      <ww-state [error]="e" [what]="s.what" (retry)="load()" />
    } @else if (loading()) {
      <div class="ww-card" role="status" aria-live="polite"><div class="ww-progress"><i></i></div><div class="ww-loading">{{ s.loading }}</div></div>
    } @else {
      @if (!canEdit) { <p><span class="ww-chip ww-chip--info">{{ rq2.catList.readOnly }}</span></p> }
      @if (loaded(); as k) {
        @if (!k.active) {
          <div class="ww-banner ww-banner--info" role="status"><span class="ww-banner-ico" aria-hidden="true">i</span><div><p>{{ s.statusRetired }}</p></div></div>
        }
      }
      @if (summary()) {
        <div class="ww-banner ww-banner--error" role="alert" id="sum-h" tabindex="-1"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
          <div><h2>{{ summary() }}</h2><p>{{ c.fixBelow }}</p></div></div>
      }
      @if (failure(); as f) {
        <div class="ww-banner ww-banner--error" role="alert" id="fail-h" tabindex="-1"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
          <div><h2>{{ s.errorTitle }}</h2><p>{{ f }}</p>
            @if (conflict()) { <div class="ww-actions"><button type="button" class="ww-btn" (click)="load()">{{ s.reload }}</button></div> }</div></div>
      }
      @let e = errors();
      <form class="ww-form" [attr.data-ww-form]="formKey" [attr.aria-label]="s.formLabel" (submit)="$event.preventDefault(); save()" novalidate>
        <fieldset class="ww-rq-plain" [disabled]="!canEdit || busy()">
          <div class="ww-field" [class.is-invalid]="e['name']"><label for="rqc-name">{{ s.name }} <span class="ww-req">{{ c.req }}</span></label>
            <input class="ww-input" id="rqc-name" name="name" type="text" maxlength="100" autocomplete="off" [value]="d().name" (input)="set('name', $any($event.target).value)"
              [attr.aria-invalid]="e['name'] ? 'true' : null" [attr.aria-describedby]="e['name'] ? 'rqc-name-h rqc-name-e' : 'rqc-name-h'" />
            <span class="ww-hint" id="rqc-name-h">{{ s.nameHint }}</span>
            @if (e['name']) { <span class="ww-error" id="rqc-name-e">{{ e['name'] }}</span> }</div>
          <div class="ww-field"><label for="rqc-team">{{ s.team }} <span class="ww-req">{{ c.opt }}</span></label>
            <select class="ww-select" id="rqc-team" name="defaultTeamId" aria-describedby="rqc-team-h" (change)="set('defaultTeamId', $any($event.target).value)">
              <option value="" [selected]="!d().defaultTeamId">{{ s.noTeam }}</option>
              @for (t of teamChoices(); track t.id) { <option [value]="t.id" [selected]="t.id === d().defaultTeamId">{{ t.name }}</option> }
            </select>
            <span class="ww-hint" id="rqc-team-h">{{ s.teamHint }}</span></div>
          <div class="ww-field" [class.is-invalid]="e['sortOrder']"><label for="rqc-sort">{{ s.sortOrder }} <span class="ww-req">{{ c.opt }}</span></label>
            <input class="ww-input" id="rqc-sort" name="sortOrder" type="number" inputmode="numeric" step="1" [value]="d().sortOrder" (input)="set('sortOrder', $any($event.target).value)"
              [attr.aria-invalid]="e['sortOrder'] ? 'true' : null" [attr.aria-describedby]="e['sortOrder'] ? 'rqc-sort-h rqc-sort-e' : 'rqc-sort-h'" />
            <span class="ww-hint" id="rqc-sort-h">{{ s.sortHint }}</span>
            @if (e['sortOrder']) { <span class="ww-error" id="rqc-sort-e">{{ e['sortOrder'] }}</span> }</div>
          <fieldset class="ww-fieldset" aria-describedby="rqc-q-h"><legend>{{ s.questions }}</legend>
            <p class="ww-hint" id="rqc-q-h">{{ s.questionsHint }}</p>
            @if (!d().questions.length) { <p>{{ s.noQuestions }}</p> }
            @for (q of d().questions; track q.uid; let i = $index) {
              @let k = 'q' + q.uid;
              @let id = 'rqc-' + k;
              <fieldset class="ww-rq-q"><legend>{{ questionN(i) }}</legend>
                <div class="ww-rq-qgrid">
                  <div class="ww-field" [class.is-invalid]="e[k + '-label']"><label [for]="id + '-label'">{{ s.question }} <span class="ww-req">{{ c.req }}</span></label>
                    <input class="ww-input" [id]="id + '-label'" [name]="id + '-label'" type="text" maxlength="200" autocomplete="off" [value]="q.label" (input)="setQ(q.uid, 'label', $any($event.target).value)"
                      [attr.aria-invalid]="e[k + '-label'] ? 'true' : null" [attr.aria-describedby]="e[k + '-label'] ? id + '-label-e' : null" />
                    @if (e[k + '-label']) { <span class="ww-error" [id]="id + '-label-e'">{{ e[k + '-label'] }}</span> }</div>
                  <div class="ww-field"><label [for]="id + '-type'">{{ s.type }} <span class="ww-req">{{ c.req }}</span></label>
                    <select class="ww-select" [id]="id + '-type'" [name]="id + '-type'" (change)="setQ(q.uid, 'type', $any($event.target).value)">
                      @for (t of types; track t) { <option [value]="t" [selected]="t === q.type">{{ typeText(t) }}</option> }
                    </select></div>
                  <div class="ww-field"><div class="ww-check"><input type="checkbox" [id]="id + '-req'" [name]="id + '-req'" [checked]="q.required" (change)="setQ(q.uid, 'required', $any($event.target).checked)" />
                    <label [for]="id + '-req'">{{ s.required }}</label></div></div>
                  <div class="ww-field"><div class="ww-check"><input type="checkbox" [id]="id + '-pub'" [name]="id + '-pub'" [attr.aria-describedby]="id + '-pub-h'" [checked]="q.visibleToAnonymous"
                    (change)="setQ(q.uid, 'visibleToAnonymous', $any($event.target).checked)" />
                    <label [for]="id + '-pub'">{{ s.visible }}</label></div><span class="ww-hint" [id]="id + '-pub-h'">{{ s.visibleHint }}</span></div>
                </div>
                @if (q.type === 'pick') {
                  <div class="ww-field" [class.is-invalid]="e[k + '-choices']"><label [for]="id + '-choices'">{{ s.choices }} <span class="ww-req">{{ c.req }}</span></label>
                    <textarea class="ww-textarea" [id]="id + '-choices'" [name]="id + '-choices'" rows="3" maxlength="2000" [value]="q.choices" (input)="setQ(q.uid, 'choices', $any($event.target).value)"
                      [attr.aria-invalid]="e[k + '-choices'] ? 'true' : null" [attr.aria-describedby]="e[k + '-choices'] ? id + '-choices-h ' + id + '-choices-e' : id + '-choices-h'"></textarea>
                    <span class="ww-hint" [id]="id + '-choices-h'">{{ s.choicesHint }}</span>
                    @if (e[k + '-choices']) { <span class="ww-error" [id]="id + '-choices-e'">{{ e[k + '-choices'] }}</span> }</div>
                }
                <div class="ww-actions"><button type="button" class="ww-btn" [attr.aria-label]="removeName(i)" (click)="removeQ(q.uid)">{{ s.removeQuestion.replace(' {n}', '') }}</button></div>
              </fieldset>
            }
            <button type="button" class="ww-btn" (click)="addQ()">{{ s.addQuestion }}</button>
          </fieldset>
          <div class="ww-field"><label for="rqc-note">{{ s.note }} <span class="ww-req">{{ c.opt }}</span></label>
            <textarea class="ww-textarea" id="rqc-note" name="note" rows="2" maxlength="500" aria-describedby="rqc-note-h" [value]="d().note" (input)="set('note', $any($event.target).value)"></textarea>
            <span class="ww-hint" id="rqc-note-h">{{ s.noteHint }}</span></div>
        </fieldset>
        @if (busy()) { <div role="status" class="ww-loading">{{ s.saving }}</div> }
        @if (canEdit) {
          <div class="ww-formfoot">
            <button class="ww-btn ww-btn--primary" type="submit" [disabled]="busy()">{{ s.submit }}</button>
            <button class="ww-btn" type="button" (click)="cancel()">{{ c.cancel }}</button>
            @if (loaded(); as k) {
              @if (k.systemCode !== other) {
                @if (k.active) { <button class="ww-btn ww-btn--danger" type="button" [disabled]="busy()" (click)="setActive(false)">{{ s.retire }}</button> }
                @else { <button class="ww-btn" type="button" [disabled]="busy()" (click)="setActive(true)">{{ s.activate }}</button> }
              }
            }
          </div>
          @if (loaded()?.systemCode === other) { <p class="ww-hint">{{ s.lockedNote }}</p> }
        }
      </form>
      @if (versions().length) {
        <h2>{{ s.history }}</h2>
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table">
          <caption class="ww-sr">{{ s.historyCaption }}</caption>
          <thead><tr><th scope="col">{{ s.colVersion }}</th><th scope="col">{{ s.colWhen }}</th><th scope="col">{{ s.colBy }}</th><th scope="col">{{ s.colQuestions }}</th><th scope="col">{{ s.colNote }}</th></tr></thead>
          <tbody>@for (v of versions(); track v.version) {
            <tr><td>{{ versionText(v.version) }}</td><td>{{ v.createdAt ? when(v.createdAt) : c.dash }}</td><td>{{ v.createdByName || c.dash }}</td>
              <td>{{ v.fields ? v.fields.length : c.dash }}</td><td>{{ v.note || c.dash }}</td></tr>
          }</tbody>
        </table></div>
      }
    }
  `,
})
export class CategoryFormPage implements OnInit {
  readonly rq2 = rq2;
  readonly s = rq2.catForm;
  readonly c = rq2.common;
  readonly types = FIELD_TYPES;
  readonly other = OTHER_CODE;
  readonly formKey = WRQ_CATEGORY_FORM;
  private readonly api = inject(Api);
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly dirty = inject(DirtyTracker);
  private readonly saved = inject(Saved);
  private readonly dialog = inject(MatDialog);
  readonly canEdit = inject(Session).can('requests.administer');
  private id = '';
  isNew = true;
  private uid = 0;

  readonly loading = signal(true);
  readonly loadError = signal<ApiError | null>(null);
  readonly loaded = signal<CategoryView | null>(null);
  readonly teams = signal<TeamOption[]>([]);
  readonly d = signal<CategoryDraft>(emptyDraft());
  readonly errors = signal<Record<string, string>>({});
  readonly summary = signal<string | null>(null);
  readonly failure = signal<string | null>(null);
  readonly conflict = signal(false);
  readonly busy = signal(false);

  readonly title = computed(() => (this.isNew ? this.s.titleNew : fmt(this.s.titleEdit, { name: this.loaded()?.name ?? '' })));
  readonly currentVersion = computed(() => fmt(this.s.currentVersion, { version: versionOf(this.loaded()) }));
  /** Teams offered: the active ones, plus the current one when it is no longer active (so the value is never lost). */
  readonly teamChoices = computed(() => {
    const k = this.loaded();
    const list = this.teams();
    if (k?.defaultTeamId && !list.some((t) => t.id === k.defaultTeamId)) return [...list, { id: k.defaultTeamId, name: k.defaultTeamName ?? k.defaultTeamId, siteId: null }];
    return list;
  });
  readonly versions = computed<CategoryVersionView[]>(() => {
    const k = this.loaded();
    return [...(k?.versions ?? k?.history ?? [])].sort((a, b) => b.version - a.version);
  });

  typeText = (t: string) => this.s.types[t] ?? t;
  questionN = (i: number) => fmt(this.s.questionN, { n: i + 1 });
  removeName = (i: number) => fmt(this.s.removeQuestion, { n: i + 1 });
  versionText = (v: number) => fmt(this.s.version, { version: v });
  when = (iso: string) => {
    const t = new Date(iso);
    return Number.isNaN(t.getTime()) ? iso : t.toISOString().slice(0, 16).replace('T', ' ');
  };

  ngOnInit(): void {
    this.id = this.route.snapshot.paramMap.get('id') ?? '';
    this.isNew = !this.id;
    if (this.isNew && !this.canEdit) {
      this.loading.set(false);
      return;
    }
    void this.load();
  }

  async load(): Promise<void> {
    this.loading.set(true);
    this.loadError.set(null);
    this.failure.set(null);
    this.conflict.set(false);
    try {
      const [k, teams] = await Promise.all([
        this.isNew ? Promise.resolve(null) : this.api.get<CategoryView>(`/admin/requests/categories/${encodeURIComponent(this.id)}`),
        this.canEdit ? activeTeams(this.api) : Promise.resolve([] as TeamOption[]),
      ]);
      this.teams.set(teams);
      this.loaded.set(k);
      this.d.set(k ? this.draftOf(k) : emptyDraft());
      this.errors.set({});
      this.summary.set(null);
    } catch (x) {
      this.loadError.set(x as ApiError);
    } finally {
      this.loading.set(false);
    }
  }

  private draftOf(k: CategoryView): CategoryDraft {
    return {
      name: k.name, defaultTeamId: k.defaultTeamId ?? '', sortOrder: k.sortOrder === null || k.sortOrder === undefined ? '' : String(k.sortOrder), note: '',
      questions: k.fields.map((f) => ({
        uid: ++this.uid, key: f.key, label: f.label, type: f.type, required: f.required, visibleToAnonymous: f.visibleToAnonymous, choices: (f.options ?? []).join('\n'),
      })),
    };
  }

  set<K extends keyof CategoryDraft>(key: K, value: CategoryDraft[K]): void {
    this.d.update((d) => ({ ...d, [key]: value }));
  }

  setQ<K extends keyof QuestionDraft>(uid: number, key: K, value: QuestionDraft[K]): void {
    this.d.update((d) => ({ ...d, questions: d.questions.map((q) => (q.uid === uid ? { ...q, [key]: value } : q)) }));
  }

  /** A new question row (text, not required, not on the public form); focus goes to its question text. */
  addQ(): void {
    const uid = ++this.uid;
    this.d.update((d) => ({ ...d, questions: [...d.questions, { uid, key: '', label: '', type: 'text', required: false, visibleToAnonymous: false, choices: '' }] }));
    setTimeout(() => document.getElementById(`rqc-q${uid}-label`)?.focus());
  }

  removeQ(uid: number): void {
    this.d.update((d) => ({ ...d, questions: d.questions.filter((q) => q.uid !== uid) }));
    setTimeout(() => document.getElementById('rqc-name')?.focus());
  }

  async save(): Promise<void> {
    if (this.busy() || !this.canEdit) return;
    this.failure.set(null);
    this.conflict.set(false);
    const d = this.d();
    if (this.showErrors(validateCategory(d))) return;
    const sort = d.sortOrder.trim();
    const body: Record<string, unknown> = {
      name: d.name.trim(), defaultTeamId: d.defaultTeamId || null, sortOrder: sort ? Number(sort) : null, fields: fieldsOf(d.questions), note: d.note.trim() || null,
    };
    this.busy.set(true);
    try {
      if (this.isNew) {
        const k = await this.api.post<CategoryView>('/admin/requests/categories', body);
        this.saved.saved(fmt(this.s.created, { name: k.name, version: versionOf(k) }));
        this.dirty.clear(this.formKey);
        await this.router.navigate(['/admin/requests/categories', k.id], { replaceUrl: true });
        return;
      }
      const prev = this.loaded()!;
      const k = await this.api.put<CategoryView>(`/admin/requests/categories/${encodeURIComponent(this.id)}`, { ...body, active: prev.active, rowVersion: prev.rowVersion });
      this.dirty.clear(this.formKey);
      await this.load();
      const now = this.loaded() ?? k;
      this.saved.saved(fmt(this.s.updated, { name: now.name, version: versionOf(now) }));
      setTimeout(() => document.getElementById('page-h')?.focus());
    } catch (x) {
      this.fail(x);
    } finally {
      this.busy.set(false);
    }
  }

  async setActive(active: boolean): Promise<void> {
    const k = this.loaded();
    if (!k || this.busy()) return;
    if (!active) {
      const ok = await firstValueFrom(this.dialog.open(ConfirmDialog, {
        data: { title: this.s.retireTitle, body: this.s.retireBody, records: [k.name], confirmLabel: this.s.retire, danger: true }, width: '520px',
      }).afterClosed());
      if (!ok) return;
    }
    this.busy.set(true);
    this.failure.set(null);
    try {
      await this.api.post(`/admin/requests/categories/${encodeURIComponent(k.id)}/${active ? 'activate' : 'retire'}`, { rowVersion: k.rowVersion, note: null });
      this.saved.saved(fmt(active ? this.s.activated : this.s.retired, { name: k.name }));
      await this.load();
    } catch (x) {
      this.fail(x);
    } finally {
      this.busy.set(false);
    }
  }

  private fail(x: unknown): void {
    if (!(x instanceof ApiError)) throw x;
    const code = codeOf(x);
    if (x.kind === 'conflict' && code !== 'category_name_taken' && code !== 'duplicate_name' && code !== 'category_system') {
      this.conflict.set(true);
      this.failure.set(this.s.conflict);
    } else if (code === 'category_name_taken' || code === 'duplicate_name' || code === 'name_taken') {
      this.showErrors({ name: this.s.dupName });
      return;
    } else {
      const fe = x.fieldErrors();
      const name = fe['name'] ?? fe['Name'];
      if (name && this.showErrors({ name })) return;
      this.failure.set(messageOf(x) || x.problem?.detail || this.s.errorTitle);
    }
    setTimeout(() => document.getElementById('fail-h')?.focus());
  }

  private showErrors(errs: Record<string, string>): boolean {
    this.errors.set(errs);
    const n = Object.keys(errs).length;
    this.summary.set(n === 0 ? null : n === 1 ? this.c.fixField : fmt(this.c.fixFields, { count: n }));
    if (n) {
      setTimeout(() => {
        const first = Object.keys(errs)[0];
        const el = document.getElementById(first === 'name' ? 'rqc-name' : first === 'sortOrder' ? 'rqc-sort' : `rqc-${first}`);
        (el ?? document.getElementById('sum-h'))?.focus();
      });
    }
    return n > 0;
  }

  /** Cancel discards the entries, so nothing is left unsaved and the leave prompt never fires. */
  cancel(): void {
    this.dirty.clear(this.formKey);
    void this.router.navigate(['/admin/requests/categories']);
  }
}

function emptyDraft(): CategoryDraft {
  return { name: '', defaultTeamId: '', sortOrder: '', note: '', questions: [] };
}
