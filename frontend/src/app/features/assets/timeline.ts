import { ChangeDetectionStrategy, Component, OnInit, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { en, fmt } from '../../core/i18n';
import { ast } from '../../core/strings/assets';
import { StateBanner } from '../../shell/ui';
import { whenIn } from '../records/common';
import { TimelineItem, TimelinePage, sourceLink, typesInWords } from './models';
import { EmptyState } from '../../shell/table/empty-state';
import { FilterChips } from '../../shell/table/filter-chips';
import { SavedFilters } from '../../shell/table/saved-filters';
import { FriendlyPipe } from '../../shell/when';

export interface TimelineFilters {
  level: 'self' | 'below';
  basis: 'current' | 'as_at_event';
  eventType: string;
  from: string;
  to: string;
  /** Run 9 R6 (PEN-41-AC1, K5 A8): add the coupled partners' items of each coupling period (asset timeline only). */
  coupled?: boolean;
}

/** Run 9 R6 words (inline: the shared string table is in the initial bundle). */
const TL6 = { coupled: 'Show coupled history', coupledHint: 'Adds the history of assets coupled to this one, for the coupled period.', via: 'via {tag}' };

/**
 * scr-ast-timeline (SCR-AST-009, AST-25, AST-03): one read-only timeline for an asset or a location. There is no edit
 * or delete control here. Sources of later releases are named as not yet available, never implied to be empty.
 */
@Component({
  selector: 'ww-asset-timeline',
  imports: [FormsModule, RouterLink, StateBanner, EmptyState, FilterChips, SavedFilters, FriendlyPipe],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/assets">{{ ast.list.title }}</a></li>
      @if (kind === 'asset') { <li><a [routerLink]="['/assets', id]">{{ page()?.subjectLabel ?? id }}</a></li> }
      @else if (page()) { <li>{{ page()!.subjectLabel }}</li> }
      <li aria-current="page">{{ s.crumb }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p><p class="ww-hint">{{ s.roleNote }}</p></div></div>
    @if (error()?.kind === 'not-found') {
      <div class="ww-empty"><h2>{{ notFound }}</h2><p>{{ c.notFoundBody }}</p><a class="ww-btn" routerLink="/assets">{{ c.backToAssets }}</a></div>
    } @else {
      <form class="ww-filters" role="search" [attr.aria-label]="s.filterLabel" (ngSubmit)="apply()">
        <div class="ww-field"><label for="tlvl">{{ s.level }} <span class="ww-req">{{ c.opt }}</span></label>
          <select class="ww-select" id="tlvl" name="tlvl" [(ngModel)]="f.level"><option value="self">{{ s.self }}</option><option value="below">{{ s.below }}</option></select></div>
        <div class="ww-field"><label for="tbasis">{{ s.basis }} <span class="ww-req">{{ c.opt }}</span></label>
          <select class="ww-select" id="tbasis" name="tbasis" [(ngModel)]="f.basis"><option value="current">{{ s.current }}</option><option value="as_at_event">{{ s.asAt }}</option></select></div>
        <div class="ww-field"><label for="tet">{{ s.eventType }} <span class="ww-req">{{ c.opt }}</span></label>
          <select class="ww-select" id="tet" name="tet" [(ngModel)]="f.eventType"><option value="">{{ c.any }}</option>
            @for (t of types(); track t) { <option [value]="t">{{ typeLabel(t) }}</option> }</select></div>
        <div class="ww-field" [class.is-invalid]="!!dateError()"><label for="tfrom">{{ s.from }} <span class="ww-req">{{ c.opt }}</span></label>
          <input class="ww-input" id="tfrom" name="tfrom" type="date" [(ngModel)]="f.from" /></div>
        <div class="ww-field" [class.is-invalid]="!!dateError()"><label for="tto">{{ s.to }} <span class="ww-req">{{ c.opt }}</span></label>
          <input class="ww-input" id="tto" name="tto" type="date" [(ngModel)]="f.to" aria-describedby="tto-e" [attr.aria-invalid]="!!dateError()" />
          @if (dateError()) { <span class="ww-error" id="tto-e" role="alert">{{ dateError() }}</span> }</div>
        @if (kind === 'asset') {
          <div class="ww-field"><div class="ww-check"><input type="checkbox" id="tcpl" name="tcpl" [ngModel]="f.coupled" (ngModelChange)="f.coupled = $event; apply()" aria-describedby="tcpl-h" />
            <label for="tcpl">{{ t6.coupled }}</label></div><span class="ww-hint" id="tcpl-h">{{ t6.coupledHint }}</span></div>
        }
        <button class="ww-btn" type="submit">{{ c.apply }}</button>
        <ww-saved-filters [listId]="kind + '-timeline'" [current]="filtersAsRecord()" (apply)="applySaved($event)" />
      </form>
      <ww-filter-chips [chips]="chips()" (remove)="clearOne($any($event))" (clearAll)="clearAll()" />
      <ww-state [error]="error()" [what]="s.what" [whatData]="s.whatData" [unavailableTitle]="s.unavailableTitle" [unavailableBody]="s.unavailableBody" (retry)="load()" />
      @if (loading()) {
        <div class="ww-card" role="status" aria-live="polite"><div class="ww-progress"><i></i></div><div class="ww-loading">{{ s.loading }}</div></div>
      } @else if (page(); as p) {
        @if (p.notYetAvailableTypes.length) {
          <div class="ww-banner ww-banner--info" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9432;</span>
            <div><h2>{{ s.notYetTitle }}</h2><p>{{ notYetText(p) }}</p></div></div>
        }
        <p class="ww-hint">{{ p.basisNote }} {{ zoneText(p) }}</p>
        @if (p.items.length === 0 && p.pageNumber === 1) {
          @if (filtered()) {
            <ww-empty-state [title]="s.noResults" [body]="s.noResultsBody"><button type="button" class="ww-btn" (click)="clearAll()">{{ c.clearAll }}</button></ww-empty-state>
          } @else {
            <ww-empty-state [title]="s.empty" [body]="s.emptyBody" />
          }
        } @else {
          <div class="ww-card"><h2>{{ heading(p) }}</h2>
            <ol class="ww-timeline">
              @for (it of p.items; track $index) {
                <li><time [attr.datetime]="it.occurredAt" [title]="time(it, p)">{{ it.occurredAt | friendly }}</time><span class="ww-ev">{{ typeLabel(it.eventType) }}</span>
                  <div>{{ it.summary }}
                    @if (it.subjectLabel && it.subjectId !== p.subjectId) { <span class="ww-hint">({{ it.subjectLabel }})</span> }
                    @if (it.viaCoupling) { <span class="ww-chip ww-chip--neutral">{{ viaText(it.viaCoupling) }}</span> }
                    @if (it.locationPathAtTime && p.basis === 'as_at_event') { <span class="ww-muted">&nbsp;{{ atText(it) }}</span> }
                    <span class="ww-muted">&nbsp;{{ byText(it) }}&nbsp;</span>
                    <a [routerLink]="link(it).link" [fragment]="link(it).fragment" [attr.aria-label]="openLabel(it)">{{ s.openSource }}</a></div></li>
              }
            </ol>
            <div class="ww-paginator"><span>{{ pageText(p) }}</span>
              <button type="button" class="ww-btn ww-btn-sm" [disabled]="p.pageNumber <= 1" (click)="go(p.pageNumber - 1)">{{ c.previous }}</button>
              <button type="button" class="ww-btn ww-btn-sm" [disabled]="!p.hasMore" (click)="go(p.pageNumber + 1)">{{ c.next }}</button></div>
          </div>
        }
      }
    }
  `,
})
export class TimelinePageView implements OnInit {
  readonly ast = ast;
  readonly s = ast.timeline;
  readonly c = ast.common;
  readonly t6 = TL6;
  viaText = (tag: string) => fmt(TL6.via, { tag });
  readonly notFound = en.common.notFound;
  private readonly api = inject(Api);
  private readonly route = inject(ActivatedRoute);
  readonly page = signal<TimelinePage | null>(null);
  readonly error = signal<ApiError | null>(null);
  readonly loading = signal(true);
  readonly dateError = signal<string | null>(null);
  readonly applied = signal<TimelineFilters>({ level: 'self', basis: 'current', eventType: '', from: '', to: '' });
  readonly pageNo = signal(1);
  kind: 'asset' | 'location' = 'asset';
  id = '';
  f: TimelineFilters = { level: 'self', basis: 'current', eventType: '', from: '', to: '' };

  typeLabel = (t: string) => ast.timeline.types[t] ?? t.replace(/_/g, ' ');
  types = () => this.page()?.availableTypes ?? [];
  notYetText = (p: TimelinePage) => fmt(ast.timeline.notYetBody, { types: typesInWords(p.notYetAvailableTypes) });
  zoneText = (p: TimelinePage) => fmt(ast.timeline.zone, { zone: p.timeZone });
  time = (it: TimelineItem, p: TimelinePage) => whenIn(it.occurredAt, p.timeZone);
  byText = (it: TimelineItem) => (it.actorName ? fmt(ast.timeline.by, { name: it.actorName }) : ast.timeline.byUnknown);
  atText = (it: TimelineItem) => fmt(ast.timeline.atLocation, { path: it.locationPathAtTime ?? '' });
  link = sourceLink;
  openLabel = (it: TimelineItem) => fmt(ast.timeline.openSourceNamed, { summary: it.summary });
  filtersAsRecord = (): Record<string, string> => {
    const a = this.applied();
    const out: Record<string, string> = { level: a.level, basis: a.basis };
    if (a.eventType) out['eventType'] = a.eventType;
    if (a.from) out['from'] = a.from;
    if (a.to) out['to'] = a.to;
    if (a.coupled) out['includeCoupled'] = 'true';
    return out;
  };
  pageText = (p: TimelinePage) => fmt(ast.common.page, { page: p.pageNumber });
  filtered = () => { const a = this.applied(); return !!(a.eventType || a.from || a.to); };
  heading = (p: TimelinePage) => fmt(ast.timeline.heading, {
    subject: p.subjectLabel, level: p.level === 'below' ? ast.timeline.levelBelow : ast.timeline.levelSelf,
    basis: p.basis === 'as_at_event' ? ast.timeline.basisAsAt : ast.timeline.basisCurrent,
  });
  chips = () => {
    const a = this.applied();
    const out: { key: 'eventType' | 'from' | 'to'; label: string }[] = [];
    if (a.eventType) out.push({ key: 'eventType', label: fmt(ast.timeline.chipType, { value: this.typeLabel(a.eventType) }) });
    if (a.from) out.push({ key: 'from', label: fmt(ast.timeline.chipFrom, { value: a.from }) });
    if (a.to) out.push({ key: 'to', label: fmt(ast.timeline.chipTo, { value: a.to }) });
    return out;
  };

  ngOnInit(): void {
    this.kind = this.route.snapshot.data['subject'] === 'location' ? 'location' : 'asset';
    if (this.kind === 'location') this.f.level = 'below';
    this.route.paramMap.subscribe((pm) => {
      this.id = pm.get('id') ?? '';
      this.pageNo.set(1);
      void this.load();
    });
  }

  apply(): void {
    this.dateError.set(this.f.from && this.f.to && this.f.to < this.f.from ? ast.timeline.dateOrder : null);
    if (this.dateError()) {
      setTimeout(() => document.getElementById('tto')?.focus());
      return;
    }
    this.pageNo.set(1);
    void this.load();
  }

  applySaved(r: Record<string, string>): void {
    this.f = {
      level: r['level'] === 'below' ? 'below' : r['level'] === 'self' ? 'self' : this.f.level,
      basis: r['basis'] === 'as_at_event' ? 'as_at_event' : 'current',
      eventType: r['eventType'] ?? '', from: r['from'] ?? '', to: r['to'] ?? '', coupled: this.kind === 'asset' && r['includeCoupled'] === 'true',
    };
    this.apply();
  }

  clearOne(key: 'eventType' | 'from' | 'to'): void {
    this.f[key] = '';
    this.apply();
  }

  clearAll(): void {
    this.f.eventType = '';
    this.f.from = '';
    this.f.to = '';
    this.apply();
  }

  go(n: number): void {
    this.pageNo.set(n);
    void this.load();
  }

  async load(): Promise<void> {
    const snapshot = { ...this.f };
    this.loading.set(true);
    this.error.set(null);
    try {
      const path = this.kind === 'location' ? `/timeline/locations/${this.id}` : `/timeline/assets/${this.id}`;
      const p = await this.api.get<TimelinePage>(path, {
        level: snapshot.level, basis: snapshot.basis, eventType: snapshot.eventType || null, from: snapshot.from || null, to: snapshot.to || null, page: this.pageNo(), pageSize: 50,
        includeCoupled: this.kind === 'asset' && snapshot.coupled ? true : null,
      });
      this.applied.set(snapshot);
      this.page.set(p);
    } catch (x) {
      this.page.set(null);
      this.error.set(x as ApiError);
    } finally {
      this.loading.set(false);
    }
  }
}
