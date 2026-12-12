import { ChangeDetectionStrategy, Component, DestroyRef, OnInit, computed, inject, input, output, signal } from '@angular/core';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { pk } from '../../core/strings/pack-records';
import { DirtyTracker } from '../../shell/dirty';
import { Saved } from '../../shell/feedback';
import { StateBanner } from '../../shell/ui';
import { MainAction } from '../../shell/table/main-action';
import { StatusBadge, Tone } from '../../shell/table/status-badge';
import { ListFoot } from '../../shell/table/list-foot';
import { EmptyState } from '../../shell/table/empty-state';
import { FriendlyPipe } from '../../shell/when';
import { CLIENT_OPERATION_HEADER } from '../work-orders/client-id';
import { saf } from '../../core/strings/safety';
import { s6 } from '../../core/strings/safety-r6';
import { occurrenceRefusal } from '../food/food-r8-models'; // Run 15 R8 (FDA-47)
import { PackField, PackRecord, PackType, siteZone, codedFieldErrors, decimalError, detailOnlyCodes, isoInstant, itemsOf, layoutFields, levelOf, levelText, listChoices, localInput, messageOf, operationId, peopleOf, sendsAllFields, shownFields } from './pack-models';

/** Run 13 R3 close (F1281): the words of the new-record form opened for an asset (inline: the lazy pack chunk, never the initial bundle). */
export const NEW_FORM_TEXT = { assetLoading: 'Loading the asset...' };

/** The tone of a pack record status: closing statuses read as done, the first status as new, the rest as in progress. */
export function statusTone(type: PackType | null, code: string): Tone {
  const s = type?.statuses ?? [];
  if (s.find((x) => x.code === code)?.closing) return 'success';
  return s[0]?.code === code ? 'info' : 'warning';
}

export const statusLabel = (type: PackType | null, code: string): string => type?.statuses.find((s) => s.code === code)?.label ?? code;

/** The value of a field as the form holds it: booleans as true/false, everything else as text. */
export function formValue(f: PackField, v: unknown, zone = 'UTC'): string | boolean {
  if (f.kind === 'bool') return v === true || v === 'true';
  if (f.kind === 'datetime') return typeof v === 'string' ? localInput(v, zone) : ''; // Run 12 R3: an instant is shown on the site's wall clock
  return v === null || v === undefined ? '' : String(v);
}

/** The field values to send (D3: every value a string; decimals with their scale, dates yyyy-MM-dd, bool "true" or "false"; empty = null). */
export function wireFields(fields: PackField[], values: Record<string, string | boolean>, zone = 'UTC'): Record<string, string | null> {
  const out: Record<string, string | null> = {};
  for (const f of fields) {
    const v = values[f.code];
    if (f.kind === 'bool') out[f.code] = v === true ? 'true' : 'false';
    else if (f.kind === 'datetime') out[f.code] = typeof v === 'string' ? isoInstant(v, zone) : null; // Run 12 R3 (S5a): read in the site's zone, sent as an instant (Z)
    else {
      const s = typeof v === 'string' ? v.trim() : '';
      out[f.code] = s === '' ? null : s;
    }
  }
  return out;
}

/**
 * Run 12 R1e (F630): only the fields whose value differs from the stored one (a layout drawn from the mirror or from the record's own values
 * never sends a code the record's layout may not name).
 */
export function changedFields(fields: PackField[], before: Record<string, unknown> | null | undefined, values: Record<string, string | boolean>, zone = 'UTC'): Record<string, string | null> {
  const all = wireFields(fields, values, zone);
  const out: Record<string, string | null> = {};
  for (const f of fields) {
    const was = before?.[f.code];
    if (f.kind === 'datetime') {
      // Run 12 R3: an instant is compared as the form shows it (to the minute), never by its text (Z or an offset)
      if (formValue(f, was, zone) !== (typeof values[f.code] === 'string' ? values[f.code] : '')) out[f.code] = all[f.code];
      continue;
    }
    const old = was === null || was === undefined || was === '' ? null : String(was);
    const now = all[f.code];
    if (f.kind === 'bool' ? (old ?? 'false') !== now : old !== now) out[f.code] = now;
  }
  return out;
}

/** The field errors of a generated form (required, length, decimal scale); keyed by field code. */
export function fieldErrors(fields: PackField[], values: Record<string, string | boolean>): Record<string, string> {
  const e: Record<string, string> = {};
  for (const f of fields) {
    if (f.kind === 'bool') continue;
    const v = typeof values[f.code] === 'string' ? (values[f.code] as string).trim() : '';
    if (!v) {
      if (f.required) e[f.code] = fmt(pk.common.required, { label: f.label });
      continue;
    }
    // Run 12 R6 (SAF-11 AC2): a detail-only text field states its cap as the server does ("{field} allows up to {max} characters")
    if (f.maxLength && v.length > f.maxLength) e[f.code] = fmt(f.detailOnly ? s6.fields.tooLong : pk.common.tooLong, { label: f.label, max: f.maxLength });
    else if (f.kind === 'decimal') {
      const x = decimalError(v, f.label, f.scale ?? null, true);
      if (x) e[f.code] = x;
    } else if (f.kind === 'integer' && !/^-?\d+$/.test(v)) e[f.code] = fmt(pk.common.decimalPlaces, { label: f.label, scale: 0 });
  }
  return e;
}

/**
 * One control per field of a pack record type (fields_schema kinds text, decimal, integer, date, bool, choice), each labelled by its label.
 * Decimals are typed as text with the declared scale (D3). The parent keeps the values; this component only draws them.
 */
@Component({
  selector: 'ww-pack-fields',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    @for (f of fields(); track f.code) {
      <div class="ww-field" [class.is-invalid]="errors()[f.code]">
        @if (f.kind === 'bool') {
          <div class="ww-check"><input type="checkbox" [id]="prefix() + f.code" [name]="f.code" [checked]="values()[f.code] === true" [disabled]="readonly()"
            (change)="set(f.code, $any($event.target).checked)" /><label [for]="prefix() + f.code">{{ f.label }}</label></div>
        } @else {
          <label [for]="prefix() + f.code">{{ f.label }} <span class="ww-req">{{ f.required ? c.req : f.certify && !readonly() ? certify : c.opt }}</span></label>
          @if (f.kind === 'list' && f.listValues?.length) {
            <!-- Run 12 R6 (S33, F1006): a list field chooses from the organization's list values (a held value no longer offered stays shown) -->
            <select class="ww-select" [id]="prefix() + f.code" [name]="f.code" [disabled]="readonly()" [attr.aria-invalid]="errors()[f.code] ? 'true' : null"
              [attr.aria-describedby]="errors()[f.code] ? prefix() + f.code + '-e' : null" (change)="set(f.code, $any($event.target).value)">
              <option value="" [selected]="!values()[f.code]">{{ fm.choose }}</option>
              @for (o of choices(f); track o.code) { <option [value]="o.code" [selected]="values()[f.code] === o.code">{{ o.active ? o.label : inactive(o.label) }}</option> }
            </select>
          } @else if (f.kind === 'list' && !readonly()) {
            <input class="ww-input" [id]="prefix() + f.code" [name]="f.code" type="text" maxlength="60" [value]="values()[f.code] ?? ''" [attr.aria-invalid]="errors()[f.code] ? 'true' : null"
              [attr.aria-describedby]="prefix() + f.code + '-h' + (errors()[f.code] ? ' ' + prefix() + f.code + '-e' : '')" (input)="set(f.code, $any($event.target).value)" />
            <span class="ww-hint" [id]="prefix() + f.code + '-h'">{{ r6.noValues }}</span>
          } @else if (f.kind === 'choice' || (f.kind === 'user_ref' && people().length)) {
            <select class="ww-select" [id]="prefix() + f.code" [name]="f.code" [disabled]="readonly()" [attr.aria-invalid]="errors()[f.code] ? 'true' : null"
              [attr.aria-describedby]="errors()[f.code] ? prefix() + f.code + '-e' : null" (change)="set(f.code, $any($event.target).value)">
              <option value="" [selected]="!values()[f.code]">{{ fm.choose }}</option>
              @if (f.kind === 'user_ref') {
                @for (p of people(); track p.id) { <option [value]="p.id" [selected]="values()[f.code] === p.id">{{ p.name }}</option> }
              } @else {
                @for (o of f.choices ?? []; track o) { <option [value]="o" [selected]="values()[f.code] === o">{{ o }}</option> }
              }
            </select>
          } @else if (f.kind === 'longtext') {
            <!-- Run 12 R1e (F630): a section of a procedure layout is long text -->
            <textarea class="ww-textarea" [id]="prefix() + f.code" [name]="f.code" rows="4" [attr.maxlength]="f.maxLength ?? null" [value]="values()[f.code] ?? ''" [readOnly]="readonly()"
              [attr.aria-invalid]="errors()[f.code] ? 'true' : null" [attr.aria-describedby]="describedBy(f)" (input)="set(f.code, $any($event.target).value)"></textarea>
            @if (capHint(f); as h) { <span class="ww-hint" [id]="prefix() + f.code + '-c'">{{ h }}</span> }
          } @else {
            <input class="ww-input" [id]="prefix() + f.code" [name]="f.code" [type]="f.kind === 'date' ? 'date' : f.kind === 'datetime' ? 'datetime-local' : 'text'" [attr.inputmode]="f.kind === 'decimal' || f.kind === 'integer' ? 'decimal' : null"
              [attr.maxlength]="f.maxLength ?? null" [value]="values()[f.code] ?? ''" [readOnly]="readonly()" [attr.aria-invalid]="errors()[f.code] ? 'true' : null"
              [attr.aria-describedby]="errors()[f.code] ? prefix() + f.code + '-e' : f.kind === 'datetime' ? prefix() + f.code + '-z' : capHint(f) ? prefix() + f.code + '-c' : null" (input)="set(f.code, $any($event.target).value)" />
            @if (f.kind === 'datetime') { <span class="ww-hint" [id]="prefix() + f.code + '-z'">{{ zoneLine() }}</span> }
            @if (capHint(f); as h) { <span class="ww-hint" [id]="prefix() + f.code + '-c'">{{ h }}</span> }
          }
        }
        @if (errors()[f.code]) { <span class="ww-error" [id]="prefix() + f.code + '-e'">{{ errors()[f.code] }}</span> }
      </div>
    }
  `,
})
export class PackFields {
  readonly c = pk.common;
  /** Run 12 R3 (S5e): the label of a field needed at the final signature (required_at certify or required_when). */
  readonly certify = saf.inspection.neededToCertify;
  /** Run 12 R3 (stack rules, F718): the IANA zone of the record's site; a datetime is shown and typed on its wall clock, the zone named. */
  readonly zone = input('UTC');
  zoneLine = () => fmt(saf.inspection.zoneNote, { zone: this.zone() });
  readonly fm = pk.form;
  readonly fields = input.required<PackField[]>();
  readonly values = input.required<Record<string, string | boolean>>();
  readonly errors = input<Record<string, string>>({});
  readonly prefix = input('pf-');
  readonly readonly = input(false);
  /** Run 12 R1e (F630): the people a user_ref field chooses from (without them the field takes an id as text). */
  readonly people = input<{ id: string; name: string }[]>([]);
  readonly changed = output<{ code: string; value: string | boolean }>();
  readonly r6 = s6.fields;
  /** Run 12 R6 (S33): the values a list field offers (active, plus the held one when it is no longer offered). */
  choices = (f: PackField) => listChoices(f, this.values()[f.code]);
  inactive = (label: string) => fmt(s6.fields.inactive, { label });
  /** Run 12 R6 (SAF-11 AC2): a detail-only text field states its cap while it can be typed in. */
  capHint = (f: PackField) => (f.detailOnly && f.maxLength && !this.readonly() ? fmt(s6.fields.capHint, { max: f.maxLength }) : null);
  describedBy = (f: PackField) => [this.errors()[f.code] ? this.prefix() + f.code + '-e' : '', this.capHint(f) ? this.prefix() + f.code + '-c' : ''].filter(Boolean).join(' ') || null;

  set(code: string, value: string | boolean): void {
    this.changed.emit({ code, value });
  }
}

/** The pack record types switched on for the organization (GET /pack-records/types), shared by the pack screens of one visit. */
async function loadTypes(api: Api): Promise<PackType[]> {
  return itemsOf<PackType>(await api.get<unknown>('/pack-records/types'));
}

/** scr-pack-record-types (/records/pack): the record types of the packs switched on, each opening its list. */
@Component({
  selector: 'ww-pack-types',
  imports: [RouterLink, StateBanner, EmptyState],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1>{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div></div>
    <ww-state [error]="error()" [what]="s.what" (retry)="load()" />
    @if (types(); as list) {
      @if (list.length === 0) { <ww-empty-state [title]="s.none" [body]="s.noneBody" /> }
      @else {
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ s.caption }}</caption>
          <thead><tr><th scope="col">{{ s.name }}</th><th scope="col">{{ s.pack }}</th><th scope="col">{{ s.regulated }}</th><th scope="col">{{ lv.title }}</th></tr></thead>
          <tbody>@for (t of list; track t.code) {
            <tr><td><a class="ww-rec" [routerLink]="['/records/pack', t.code]">{{ t.name }}</a></td><td><code>{{ t.packCode ?? c.dash }}</code></td>
              <td>{{ t.regulated ? c.yes : c.no }}</td><td>{{ level(t) }}</td></tr>
          }</tbody></table></div>
      }
    } @else if (!error()) { <div class="ww-loading" role="status">{{ c.loading }}</div> }
  `,
})
export class PackTypesPage implements OnInit {
  readonly s = pk.types;
  readonly c = pk.common;
  readonly lv = pk.levels;
  private readonly api = inject(Api);
  readonly types = signal<PackType[] | null>(null);
  readonly error = signal<ApiError | null>(null);
  level = (t: PackType) => levelText(levelOf(t));

  ngOnInit(): void {
    void this.load();
  }

  async load(): Promise<void> {
    this.error.set(null);
    try {
      this.types.set(await loadTypes(this.api));
    } catch (e) {
      this.error.set(e as ApiError);
    }
  }
}

/** scr-pack-record-list (/records/pack/:typeCode; PEN-13): the records of one pack record type in the person's sites. */
@Component({
  selector: 'ww-pack-list',
  imports: [RouterLink, StateBanner, MainAction, StatusBadge, ListFoot, EmptyState, FriendlyPipe],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/records/pack">{{ s.crumb }}</a></li><li aria-current="page">{{ type()?.name ?? code() }}</li></ol></nav>
    @if (notFound()) {
      <div class="ww-empty"><h1>{{ s.typeNotFound }}</h1><p>{{ s.typeNotFoundBody }}</p><a class="ww-btn" routerLink="/records/pack">{{ s.crumb }}</a></div>
    } @else {
      <div class="ww-pagehead">
        <div><h1>{{ type()?.name ?? '' }}</h1><p class="ww-sub">{{ s.intro }}</p></div>
        @if (canCreate) { <ww-main-action [label]="s.newRecord" [link]="newLink()" /> }
        @else { <ww-main-action [label]="s.newRecord" [disabledReason]="s.newWhy" /> }
      </div>
      <!-- Run 9 R4 (PEN-32-AC2/AC3): search the title, or one field of the type for a value (a hidden field answers as unknown) -->
      @if (type(); as ty) {
        <form role="search" class="ww-form pk-search" [attr.aria-label]="ls.label" (submit)="$event.preventDefault(); load()" novalidate>
          <div class="ww-field"><label for="pk-q">{{ ls.title }}</label>
            <input class="ww-input" id="pk-q" name="q" type="search" maxlength="200" [value]="q()" (input)="q.set($any($event.target).value)" /></div>
          @if (searchFields().length) {
            <div class="ww-field"><label for="pk-field">{{ ls.field }}</label>
              <select class="ww-select" id="pk-field" name="field" (change)="field.set($any($event.target).value)">
                <option value="" [selected]="!field()">{{ ls.anyField }}</option>
                @for (f of searchFields(); track f.code) { <option [value]="f.code" [selected]="field() === f.code">{{ f.label }}</option> }
              </select></div>
            <div class="ww-field"><label for="pk-value">{{ ls.value }}</label>
              <input class="ww-input" id="pk-value" name="value" maxlength="200" [disabled]="!field()" [value]="value()" (input)="value.set($any($event.target).value)" /></div>
          }
          <div><button type="submit" class="ww-btn">{{ ls.search }}</button></div>
        </form>
      }
      <ww-state [error]="error()" [what]="s.what" (retry)="load()" />
      @if (rows(); as list) {
        @if (list.length === 0) { <ww-empty-state [title]="searched() ? ls.none : s.empty" [body]="searched() ? ls.noneBody : s.emptyBody" /> }
        @else {
          <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ s.caption }}</caption>
            <thead><tr><th scope="col">{{ s.title }}</th><th scope="col">{{ s.status }}</th><th scope="col">{{ s.site }}</th><th scope="col">{{ s.asset }}</th><th scope="col">{{ s.updated }}</th></tr></thead>
            <tbody>@for (r of list; track r.id) {
              <tr><td><a class="ww-rec" [routerLink]="['/records/pack', code(), r.id]">{{ r.title }}</a></td>
                <td><ww-status-badge [label]="label(r.status)" [tone]="tone(r.status)" /></td><td>{{ siteName(r) }}</td>
                <td>@if (r.assetId) { <a class="ww-rec" [routerLink]="['/assets', r.assetId]">{{ s.asset }}</a> } @else { {{ c.dash }} }</td>
                <td>@if (r.updatedAt) { <time [attr.datetime]="r.updatedAt">{{ r.updatedAt | friendly }}</time> } @else { {{ c.dash }} }</td></tr>
            }</tbody></table></div>
          <ww-list-foot [shown]="list.length" [total]="list.length" [noun]="s.noun" [showZone]="false" />
        }
      } @else if (!error()) { <div class="ww-loading" role="status">{{ c.loading }}</div> }
    }
  `,
})
export class PackListPage implements OnInit {
  readonly s = pk.list;
  readonly c = pk.common;
  /** Run 9 R4 (PEN-32-AC2/AC3): the search strings (inline: the shared pack strings file is imported by asset screens too). */
  readonly ls = { label: 'Search records', title: 'Title contains', field: 'Field', anyField: 'Any field', value: 'Field value', search: 'Search',
    none: 'No records match this search', noneBody: 'Try a different title or field value.' };
  readonly q = signal('');
  readonly field = signal('');
  readonly value = signal('');
  readonly searched = signal(false);
  readonly session = inject(Session);
  private readonly api = inject(Api);
  private readonly route = inject(ActivatedRoute);
  private readonly destroyRef = inject(DestroyRef);
  readonly canCreate = this.session.can('pack_records.create');
  readonly code = signal('');
  /** scr-pack-record-new of this type (/records/pack/:typeCode/new). */
  readonly newLink = computed(() => `/records/pack/${this.code()}/new`);
  readonly type = signal<PackType | null>(null);
  readonly rows = signal<PackRecord[] | null>(null);
  readonly error = signal<ApiError | null>(null);
  readonly notFound = signal(false);
  /** Run 12 R6 (SAF-65 K-PRV2): the fields a list may be searched by: never a detail-only field (its text stays on the record's detail). */
  readonly searchFields = computed(() => {
    const t = this.type();
    const hidden = detailOnlyCodes(t?.layout);
    return (t?.fields ?? []).filter((f) => !hidden.has(f.code));
  });
  label = (code: string) => statusLabel(this.type(), code);
  tone = (code: string) => statusTone(this.type(), code);
  siteName = (r: PackRecord) => r.siteName ?? this.session.me()?.sites.find((x) => x.id === r.siteId)?.name ?? this.c.dash;

  ngOnInit(): void {
    const sub = this.route.paramMap.subscribe((p) => {
      this.code.set(p.get('typeCode') ?? '');
      void this.load();
    });
    this.destroyRef.onDestroy(() => sub.unsubscribe());
  }

  async load(): Promise<void> {
    this.error.set(null);
    this.notFound.set(false);
    this.rows.set(null);
    try {
      const t = (await loadTypes(this.api)).find((x) => x.code === this.code()) ?? null;
      this.type.set(t);
      if (!t) {
        this.notFound.set(true); // a type that is not on for the organization: no list request at all
        return;
      }
      const q = this.q().trim();
      const field = this.field();
      const value = field ? this.value().trim() : '';
      this.searched.set(!!(q || (field && value)));
      this.rows.set(itemsOf<PackRecord>(await this.api.get<unknown>('/pack-records', { type: this.code(), q, field: field && value ? field : '', value })));
    } catch (e) {
      const x = e as ApiError;
      if (x.kind === 'not-found') this.notFound.set(true);
      else this.error.set(x);
    }
  }
}

/** scr-pack-record-new (/records/pack/:typeCode/new; PEN-13): title, site and the type's fields; X-Client-Operation-Id on the create. */
@Component({
  selector: 'ww-pack-new',
  imports: [RouterLink, StateBanner, PackFields],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/records/pack">{{ l.crumb }}</a></li><li><a [routerLink]="['/records/pack', code]">{{ type()?.name ?? code }}</a></li><li aria-current="page">{{ s.create }}</li></ol></nav>
    @if (notFound()) {
      <div class="ww-empty"><h1>{{ l.typeNotFound }}</h1><p>{{ l.typeNotFoundBody }}</p><a class="ww-btn" routerLink="/records/pack">{{ l.crumb }}</a></div>
    } @else if (type(); as t) {
      <div class="ww-pagehead"><div><h1>{{ heading() }}</h1></div></div>
      @if (failure(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ s.createFailed }}</h2><p>{{ f }}</p></div></div> }
      <form data-ww-form="pack-record-new" class="ww-form" (submit)="$event.preventDefault(); create(t)" novalidate>
        <div class="ww-field" [class.is-invalid]="err()['title']"><label for="nf-title">{{ s.titleField }} <span class="ww-req">{{ c.req }}</span></label>
          <input class="ww-input" id="nf-title" name="title" type="text" maxlength="200" [value]="title()" [attr.aria-invalid]="err()['title'] ? 'true' : null"
            [attr.aria-describedby]="err()['title'] ? 'nf-title-e' : null" (input)="title.set($any($event.target).value)" />
          @if (err()['title']) { <span class="ww-error" id="nf-title-e">{{ err()['title'] }}</span> }</div>
        <div class="ww-field" [class.is-invalid]="err()['siteId']"><label for="nf-site">{{ s.site }} <span class="ww-req">{{ c.req }}</span></label>
          <select class="ww-select" id="nf-site" name="siteId" [attr.aria-invalid]="err()['siteId'] ? 'true' : null" [attr.aria-describedby]="err()['siteId'] ? 'nf-site-e' : null"
            (change)="chooseSite($any($event.target).value)">
            <option value="" [selected]="!siteId()">{{ s.chooseSite }}</option>
            @for (x of sites(); track x.id) { <option [value]="x.id" [selected]="siteId() === x.id">{{ x.name }}</option> }
          </select>
          @if (err()['siteId']) { <span class="ww-error" id="nf-site-e">{{ err()['siteId'] }}</span> }</div>
        <!-- Run 13 R3 close (F1281, R3-Q2): opened for an asset (?assetId=), the record's asset field shows the asset (tag and name), read only; its id is sent -->
        @if (assetField(); as af) {
          <dl class="ww-kv" data-testid="pack-new-asset"><dt>{{ af.label }}</dt><dd id="nf-asset">{{ assetText() }}</dd></dl>
        }
        <ww-pack-fields [fields]="formFields()" [values]="values()" [errors]="err()" prefix="nf-" [people]="people()" [zone]="zone()" (changed)="setValue($event)" />
        <div class="ww-formfoot"><button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ busy() ? c.saving : s.create }}</button>
          <a class="ww-btn" [routerLink]="['/records/pack', code]">{{ c.cancel }}</a></div>
      </form>
    } @else {
      <ww-state [error]="error()" [what]="l.what" (retry)="load()" />
      @if (!error()) { <div class="ww-loading" role="status">{{ c.loading }}</div> }
    }
  `,
})
export class PackNewPage implements OnInit {
  readonly s = pk.form;
  readonly l = pk.list;
  readonly c = pk.common;
  readonly session = inject(Session);
  private readonly api = inject(Api);
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly dirty = inject(DirtyTracker);
  private readonly saved = inject(Saved);
  code = '';
  readonly type = signal<PackType | null>(null);
  readonly error = signal<ApiError | null>(null);
  readonly notFound = signal(false);
  readonly title = signal('');
  readonly siteId = signal('');
  readonly values = signal<Record<string, string | boolean>>({});
  readonly err = signal<Record<string, string>>({});
  readonly failure = signal<string | null>(null);
  readonly busy = signal(false);
  readonly sites = computed(() => this.session.me()?.sites ?? []);
  readonly heading = computed(() => fmt(pk.form.newTitle, { type: this.type()?.name ?? '' }));
  /** Run 12 R3 (F744): the type's layout in force (a layout type), else its fields_schema fields; a condition's field only while it holds. */
  readonly fields = computed<PackField[]>(() => layoutFields(this.type()?.layout, this.type()));
  readonly shown = computed(() => shownFields(this.fields(), this.values(), this.err()));
  /** Run 12 R3: the zone of the chosen site (a datetime is read on its wall clock). */
  readonly zone = computed(() => siteZone(this.session.me(), this.siteId()));
  /** The people a user_ref field chooses from (read for the chosen site, only when the form has one; Run 12 R6b F1017). */
  readonly people = signal<{ id: string; name: string }[]>([]);
  /** One create attempt keeps its operation id, so a retry after a lost answer never creates a second record. */
  private op: string | null = null;

  /** Run 12 R4c (D-2): the asset named by the link (?assetId=), sent in the create; null when the form was opened without one. */
  private readonly assetId = signal<string | null>(null);
  /** Run 13 R3 close (F1281): the asset of the link as the form shows it (GET /assets/{id}: tag and name; null until read or when it cannot be). */
  readonly asset = signal<{ tag: string; name: string } | null>(null);
  /** Run 13 R3 close (F1281): the record's first asset_ref field, when the form was opened for an asset; it takes the asset id and is read only. */
  readonly assetField = computed<PackField | null>(() => (this.assetId() ? this.fields().find((f) => f.kind === 'asset_ref') ?? null : null));
  /** The fields drawn as inputs: the shown ones without the asset field the link fills. */
  readonly formFields = computed(() => this.shown().filter((f) => f.code !== this.assetField()?.code));
  readonly assetText = computed(() => { const a = this.asset(); return a ? `${a.tag} ${a.name}`.trim() : NEW_FORM_TEXT.assetLoading; });

  ngOnInit(): void {
    this.code = this.route.snapshot.paramMap.get('typeCode') ?? '';
    const own = this.sites();
    if (own.length === 1) this.siteId.set(own[0].id);
    // Run 12 R3 (F744): a link may name the site (one of the person's) and the title (the register's New inspection)
    const q = this.route.snapshot.queryParamMap;
    const site = q.get('siteId');
    if (site && own.some((x) => x.id === site)) this.siteId.set(site);
    if (q.get('title')) this.title.set((q.get('title') ?? '').slice(0, 200));
    // Run 12 R4c (D-2, SAF-59-AC1): a link may name the asset the record is about (?assetId=); the server checks it (unknown or another
    // organization's id is refused there) and fills the fields its layout prefills from the asset
    this.assetId.set(q.get('assetId') || null);
    void this.load();
    void this.readAsset();
  }

  async load(): Promise<void> {
    this.error.set(null);
    try {
      const t = (await loadTypes(this.api)).find((x) => x.code === this.code) ?? null;
      if (!t) this.notFound.set(true);
      this.type.set(t);
      this.prefill();
    } catch (e) {
      this.error.set(e as ApiError);
    }
  }

  /**
   * Run 12 R3 (F744): a query parameter named like a field of the form gives its starting value (the register's New inspection names the
   * procedure); the people of a user_ref field are read for the chosen site (Run 12 R6b).
   */
  private prefill(): void {
    const q = this.route.snapshot.queryParamMap;
    const v: Record<string, string | boolean> = { ...this.values() };
    for (const f of this.fields()) {
      const given = q.get(f.code);
      if (given !== null && v[f.code] === undefined) v[f.code] = formValue(f, given, this.zone());
    }
    // Run 13 R3 close (F1281): the asset field of a form opened for an asset holds the asset id (sent with the fields, never typed)
    const af = this.assetField();
    const id = this.assetId();
    if (af && id) v[af.code] = id;
    this.values.set(v);
    this.readPeople();
  }

  /** Run 12 R6b (R6-D3): another site reads that site's people for the person fields. */
  chooseSite(id: string): void {
    this.siteId.set(id);
    this.readPeople();
  }

  /**
   * Run 12 R6b (R6-D3, F1017, RS identity): the people of a user_ref field come from GET /pack-records/people for the chosen site and the type
   * (create or edit at the site; id and name only), never GET /users (users.view). No site chosen: no read and no choice (the field takes an
   * id). An answer for a site the form has left is ignored.
   */
  private readPeople(): void {
    const t = this.type();
    const site = this.siteId();
    if (!t || !this.fields().some((f) => f.kind === 'user_ref')) return;
    if (!site) {
      this.people.set([]);
      return;
    }
    this.peopleSite = site;
    void this.api.get<unknown>('/pack-records/people', { siteId: site, recordType: t.code }).then(
      (b) => this.peopleSite === site && this.people.set(peopleOf(b)), () => this.peopleSite === site && this.people.set([]));
  }

  private peopleSite = '';

  /** Run 13 R3 close (F1281): the tag and name of the link's asset (assets.view; a failed read keeps the id shown, the server checks it). */
  private async readAsset(): Promise<void> {
    const id = this.assetId();
    if (!id) return;
    try {
      const a = await this.api.get<{ tag: string; name: string }>(`/assets/${id}`);
      if (this.assetId() === id) this.asset.set({ tag: a.tag, name: a.name });
    } catch {
      if (this.assetId() === id) this.asset.set({ tag: id, name: '' });
    }
  }

  setValue(e: { code: string; value: string | boolean }): void {
    this.values.set({ ...this.values(), [e.code]: e.value });
    this.op = null;
  }

  async create(t: PackType): Promise<void> {
    const e = fieldErrors(this.shown(), this.values());
    if (!this.title().trim()) e['title'] = pk.form.titleRequired;
    if (!this.siteId()) e['siteId'] = pk.form.siteRequired;
    this.err.set(e);
    if (Object.keys(e).length) {
      setTimeout(() => (document.querySelector('form[data-ww-form="pack-record-new"] [aria-invalid="true"]') as HTMLElement | null)?.focus());
      return;
    }
    if (this.busy()) return;
    this.busy.set(true);
    this.failure.set(null);
    this.op ??= operationId();
    try {
      const r = await this.api.post<PackRecord>('/pack-records', {
        recordTypeCode: t.code, siteId: this.siteId(), assetId: this.assetId(), locationNodeId: null, title: this.title().trim(), fields: this.wire(t),
      }, { [CLIENT_OPERATION_HEADER]: this.op });
      this.op = null;
      this.dirty.clear('pack-record-new');
      this.saved.saved(fmt(pk.form.created, { title: r.title }));
      await this.router.navigate(['/records/pack', t.code, r.id]);
    } catch (x) {
      const ex = x as ApiError;
      if (ex.status && ex.status < 500) this.op = null; // a refused create is final; only a lost answer keeps the id for the retry
      if (ex.kind === 'validation' && Object.keys(ex.fieldErrors()).length) this.err.set(ex.fieldErrors());
      // Run 12 R3 (SAF-26, SAF-27): a coded refusal that names a field (the inspector, the marker's approver) shows under that field
      const coded = codedFieldErrors(x, this.fields(), t.layout);
      if (Object.keys(coded).length) this.err.set({ ...this.err(), ...coded });
      // Run 15 R8 (FDA-47): a late entry without its reason (the margin in words) or a future time: the readable text under its field, focus there
      const occ = occurrenceRefusal(x);
      if (occ?.field) {
        this.err.set({ ...this.err(), [occ.field]: occ.text });
        const id = 'nf-' + occ.field;
        setTimeout(() => document.getElementById(id)?.focus());
      }
      this.failure.set(occ?.text ?? messageOf(x, pk.form.createFailed));
    } finally {
      this.busy.set(false);
    }
  }

  /** A fields_schema type sends every field (as before); a layout type sends the fields that hold a value (Run 12 R3, F744). */
  private wire(t: PackType): Record<string, string | null> {
    const all = wireFields(this.fields(), this.values(), this.zone());
    if (sendsAllFields(t.layout, t) || !t.layout) return all;
    return Object.fromEntries(Object.entries(all).filter(([, v]) => v !== null && v !== 'false'));
  }
}
