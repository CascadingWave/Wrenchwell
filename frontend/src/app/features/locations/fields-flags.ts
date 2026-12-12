import { ChangeDetectionStrategy, Component, OnInit, computed, inject, input, signal } from '@angular/core';
import { Api, ApiError } from '../../core/api';
import { DirtyTracker } from '../../shell/dirty';

/** Run 9 R4 (PEN-40, D18, K530): one custom field value of a location or storeroom, as text (boolean true/false, date yyyy-MM-dd). */
export interface PlaceFieldValue {
  definitionId: string;
  label: string;
  dataKind: string;
  required: boolean;
  value: string | null;
}

/** A live pack flag; packOn false when its pack has since been switched off at the site. */
export interface PlaceFlag {
  code: string;
  name: string;
  note: string | null;
  setAt: string;
  setByName: string | null;
  packOn: boolean;
}

/** A flag that can be set now (its pack is on at the site). */
export interface PlaceFlagOption {
  code: string;
  name: string;
  appliesTo: string;
}

export interface PlaceFieldsView {
  fields?: PlaceFieldValue[] | null;
  packFlags?: PlaceFlag[] | null;
  availableFlags?: PlaceFlagOption[] | null;
}

const T = {
  fields: 'Fields', flags: 'Flags', editFields: 'Edit fields', saveFields: 'Save fields', cancel: 'Cancel', saving: 'Saving...', yes: 'Yes', no: 'No', notSet: 'Not set',
  noFields: 'No custom fields are defined for this place.', noFlags: 'No flags are set.', setFlag: 'Set flag', flag: 'Flag', note: 'Note', chooseFlag: 'Choose a flag',
  noOptions: 'No flag can be set here now: no pack with flags is switched on for this site.', clear: 'Clear', clearLabel: 'Clear: {name}', packOff: 'pack off',
  packOffHint: 'Its pack is switched off at this site; the flag is kept but no longer applies.', setBy: 'Set by {name} on {date}', req: '(required)', opt: '(optional)',
  flagRequired: 'Choose a flag.', failed: 'The change was not saved', saved: 'Fields saved.', flagSet: 'Flag set.', flagCleared: 'Flag cleared.', loading: 'Loading fields and flags...',
};

const fill = (t: string, v: Record<string, string>) => t.replace(/\{(\w+)\}/g, (_, k: string) => v[k] ?? '');

/** The server's sentence of a refusal (the problem's detail), else the fallback. */
function sentence(e: unknown, fallback: string): string {
  const x = e as { body?: { detail?: unknown } | null; problem?: { detail?: string | null } | null };
  const d = x?.body && typeof x.body.detail === 'string' ? x.body.detail : (x?.problem?.detail ?? null);
  return d || fallback;
}

/**
 * The Fields and Flags cards of a location (scr-ast-location-detail overview; locations.edit) or a storeroom (scr-stk-rooms; inventory.edit),
 * PEN-40-AC1 to AC4. base is the API path of the place ('/locations/{id}' or '/stock-locations/{id}'); initial is the detail's own fields and
 * flags when it carries them, else the cards read {base}/fields. Edit fields PUTs {base}/fields { fields: [{ definitionId, value }] } (values as
 * text); Set flag POSTs {base}/flags { code, note }; Clear POSTs {base}/flags/{code}/clear. Refusals show the server's sentence. No delete.
 */
@Component({
  selector: 'ww-fields-flags',
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`
    .ff-head{display:flex;flex-wrap:wrap;justify-content:space-between;gap:var(--ww-s2);align-items:center}
    .ff-head h2,.ff-head h3{margin:0}.ff-flags{list-style:none;margin:0;padding:0}
    .ff-flags li{display:flex;flex-wrap:wrap;justify-content:space-between;gap:var(--ww-s2);padding:var(--ww-s2) 0;border-bottom:1px solid var(--ww-border)}
    .ff-flags li:last-child{border-bottom:0}.ff-kv{margin:var(--ww-s2) 0}.ff-kv > div{display:flex;flex-wrap:wrap;gap:var(--ww-s2)}.ff-kv dt{font-weight:600}.ff-kv dd{margin:0}
  `],
  template: `
    @if (loadError(); as m) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><p>{{ m }}</p></div> }
    @if (notice(); as n) { <div class="ww-banner ww-banner--success" role="status"><span class="ww-banner-ico" aria-hidden="true">&#10003;</span><p>{{ n }}</p></div> }
    @if (view(); as v) {
      <section class="ww-card" [attr.aria-labelledby]="ids + '-fh'">
        <div class="ff-head">
          @if (level() === 2) { <h2 [id]="ids + '-fh'">{{ t.fields }}</h2> } @else { <h3 [id]="ids + '-fh'">{{ t.fields }}</h3> }
          @if (canEdit() && fields().length && !editing()) { <button type="button" class="ww-btn" (click)="startEdit()">{{ t.editFields }}</button> }
        </div>
        @if (!fields().length) { <p>{{ t.noFields }}</p> }
        @else if (!editing()) {
          <dl class="ff-kv">@for (f of fields(); track f.definitionId) { <div><dt>{{ f.label }}</dt><dd>{{ shown(f) }}</dd></div> }</dl>
        } @else {
          <form data-ww-form="location-fields" class="ww-form" (submit)="$event.preventDefault(); saveFields()" novalidate>
            @if (fieldsError(); as m) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><p>{{ m }}</p></div> }
            @for (f of fields(); track f.definitionId) {
              <div class="ww-field"><label [for]="ids + '-f-' + f.definitionId">{{ f.label }} <span class="ww-req">{{ f.required ? t.req : t.opt }}</span></label>
                @if (f.dataKind === 'boolean') {
                  <select class="ww-select" [id]="ids + '-f-' + f.definitionId" [name]="f.definitionId" (change)="setValue(f.definitionId, $any($event.target).value)">
                    <option value="" [selected]="!valueOf(f)">{{ t.notSet }}</option>
                    <option value="true" [selected]="valueOf(f) === 'true'">{{ t.yes }}</option>
                    <option value="false" [selected]="valueOf(f) === 'false'">{{ t.no }}</option>
                  </select>
                } @else {
                  <input class="ww-input" [id]="ids + '-f-' + f.definitionId" [name]="f.definitionId" [type]="inputType(f)" maxlength="500" [value]="valueOf(f)"
                    (input)="setValue(f.definitionId, $any($event.target).value)" />
                }
              </div>
            }
            <div class="ww-formfoot">
              <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ busy() ? t.saving : t.saveFields }}</button>
              <button type="button" class="ww-btn" (click)="cancelEdit()">{{ t.cancel }}</button>
            </div>
          </form>
        }
      </section>
      <section class="ww-card" [attr.aria-labelledby]="ids + '-gh'">
        <div class="ff-head">
          @if (level() === 2) { <h2 [id]="ids + '-gh'">{{ t.flags }}</h2> } @else { <h3 [id]="ids + '-gh'">{{ t.flags }}</h3> }
          @if (canEdit() && !setting()) { <button type="button" class="ww-btn" (click)="startSet()">{{ t.setFlag }}</button> }
        </div>
        @if (flagError(); as m) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><p>{{ m }}</p></div> }
        @if (flags().length) {
          <ul class="ff-flags">@for (g of flags(); track g.code) {
            <li><div><strong>{{ g.name }}</strong>@if (!g.packOn) { <span class="ww-chip ww-chip--neutral" [title]="t.packOffHint">{{ t.packOff }}</span> }
                @if (g.note) { <br />{{ g.note }} }<br /><span class="ww-hint">{{ setBy(g) }}</span></div>
              @if (canEdit()) { <div><button type="button" class="ww-btn ww-btn-sm" [disabled]="busy()" [attr.aria-label]="clearLabel(g)" (click)="clear(g)">{{ t.clear }}</button></div> }</li>
          }</ul>
        } @else { <p>{{ t.noFlags }}</p> }
        @if (setting()) {
          <form data-ww-form="location-flag" class="ww-form" (submit)="$event.preventDefault(); setFlag()" novalidate>
            <div class="ww-field" [class.is-invalid]="!!flagErr()"><label [for]="ids + '-flag'">{{ t.flag }} <span class="ww-req">{{ t.req }}</span></label>
              <select class="ww-select" [id]="ids + '-flag'" name="code" (change)="code.set($any($event.target).value)">
                <option value="" [selected]="!code()">{{ t.chooseFlag }}</option>
                @for (o of options(); track o.code) { <option [value]="o.code" [selected]="code() === o.code">{{ o.name }}</option> }
              </select>
              @if (!options().length) { <span class="ww-hint">{{ t.noOptions }}</span> }
              @if (flagErr(); as m) { <span class="ww-error">{{ m }}</span> }</div>
            <div class="ww-field"><label [for]="ids + '-note'">{{ t.note }} <span class="ww-req">{{ t.opt }}</span></label>
              <textarea class="ww-textarea" [id]="ids + '-note'" name="note" rows="2" maxlength="500" [value]="note()" (input)="note.set($any($event.target).value)"></textarea></div>
            <div class="ww-formfoot">
              <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ t.setFlag }}</button>
              <button type="button" class="ww-btn" (click)="cancelSet()">{{ t.cancel }}</button>
            </div>
          </form>
        }
      </section>
    } @else if (!loadError()) { <div class="ww-loading" role="status">{{ t.loading }}</div> }
  `,
})
export class FieldsFlags implements OnInit {
  readonly t = T;
  readonly base = input.required<string>();
  readonly initial = input<PlaceFieldsView | null>(null);
  readonly canEdit = input(false);
  /** The heading level of the two cards (2 on the location detail, 3 inside a storeroom card). */
  readonly level = input<2 | 3>(2);
  private readonly api = inject(Api);
  private readonly dirty = inject(DirtyTracker);
  readonly ids = `ff-${Math.random().toString(36).slice(2, 8)}`;
  readonly view = signal<PlaceFieldsView | null>(null);
  readonly loadError = signal<string | null>(null);
  readonly notice = signal<string | null>(null);
  readonly busy = signal(false);
  readonly editing = signal(false);
  readonly values = signal<Record<string, string>>({});
  readonly fieldsError = signal<string | null>(null);
  readonly setting = signal(false);
  readonly code = signal('');
  readonly note = signal('');
  readonly flagErr = signal<string | null>(null);
  readonly flagError = signal<string | null>(null);
  readonly fields = computed(() => this.view()?.fields ?? []);
  readonly flags = computed(() => this.view()?.packFlags ?? []);
  /** The flags that can be set now, less the ones already live here. */
  readonly options = computed(() => (this.view()?.availableFlags ?? []).filter((o) => !this.flags().some((g) => g.code === o.code)));

  ngOnInit(): void {
    const first = this.initial();
    if (first && (first.fields || first.packFlags)) this.view.set(first);
    else void this.load();
  }

  async load(): Promise<void> {
    this.loadError.set(null);
    try {
      const v = await this.api.get<PlaceFieldsView>(`${this.base()}/fields`);
      // the location fields read carries no available list when the detail had one: keep the detail's
      this.view.set({ ...v, availableFlags: v?.availableFlags ?? this.view()?.availableFlags ?? this.initial()?.availableFlags ?? [] });
    } catch (e) {
      this.loadError.set(sentence(e, T.failed));
    }
  }

  shown(f: PlaceFieldValue): string {
    if (f.value === null || f.value === undefined || f.value === '') return T.notSet;
    if (f.dataKind === 'boolean') return f.value === 'true' ? T.yes : f.value === 'false' ? T.no : f.value;
    return f.value;
  }

  inputType(f: PlaceFieldValue): string {
    return f.dataKind === 'date' ? 'date' : f.dataKind === 'number' || f.dataKind === 'integer' || f.dataKind === 'decimal' ? 'number' : 'text';
  }

  valueOf(f: PlaceFieldValue): string {
    return this.values()[f.definitionId] ?? '';
  }

  setValue(id: string, v: string): void {
    this.values.update((m) => ({ ...m, [id]: v }));
  }

  setBy(g: PlaceFlag): string {
    return fill(T.setBy, { name: g.setByName ?? T.notSet, date: (g.setAt ?? '').slice(0, 10) });
  }

  clearLabel(g: PlaceFlag): string {
    return fill(T.clearLabel, { name: g.name });
  }

  startEdit(): void {
    const m: Record<string, string> = {};
    for (const f of this.fields()) m[f.definitionId] = f.value ?? '';
    this.values.set(m);
    this.fieldsError.set(null);
    this.notice.set(null);
    this.editing.set(true);
  }

  cancelEdit(): void {
    this.dirty.clear('location-fields');
    this.editing.set(false);
  }

  async saveFields(): Promise<void> {
    if (this.busy()) return;
    const body = { fields: this.fields().map((f) => ({ definitionId: f.definitionId, value: this.valueOf(f).trim() === '' ? null : this.valueOf(f).trim() })) };
    this.busy.set(true);
    this.fieldsError.set(null);
    try {
      await this.api.put(`${this.base()}/fields`, body);
      this.dirty.clear('location-fields');
      this.editing.set(false);
      this.notice.set(T.saved);
      await this.load();
    } catch (e) {
      if (!(e instanceof ApiError)) throw e;
      this.fieldsError.set(sentence(e, T.failed));
    } finally {
      this.busy.set(false);
    }
  }

  startSet(): void {
    this.code.set('');
    this.note.set('');
    this.flagErr.set(null);
    this.flagError.set(null);
    this.notice.set(null);
    this.setting.set(true);
  }

  cancelSet(): void {
    this.dirty.clear('location-flag');
    this.setting.set(false);
  }

  async setFlag(): Promise<void> {
    if (this.busy()) return;
    if (!this.code()) {
      this.flagErr.set(T.flagRequired);
      return;
    }
    this.flagErr.set(null);
    this.busy.set(true);
    this.flagError.set(null);
    try {
      await this.api.post(`${this.base()}/flags`, { code: this.code(), note: this.note().trim() || null });
      this.dirty.clear('location-flag');
      this.setting.set(false);
      this.notice.set(T.flagSet);
      await this.load();
    } catch (e) {
      if (!(e instanceof ApiError)) throw e;
      this.flagError.set(sentence(e, T.failed));
    } finally {
      this.busy.set(false);
    }
  }

  async clear(g: PlaceFlag): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.flagError.set(null);
    this.notice.set(null);
    try {
      await this.api.post(`${this.base()}/flags/${encodeURIComponent(g.code)}/clear`, {});
      this.notice.set(T.flagCleared);
      await this.load();
    } catch (e) {
      if (!(e instanceof ApiError)) throw e;
      this.flagError.set(sentence(e, T.failed));
    } finally {
      this.busy.set(false);
    }
  }
}
