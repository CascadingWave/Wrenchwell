import { ChangeDetectionStrategy, Component, OnInit, inject, signal } from '@angular/core';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { StateBanner } from '../../shell/ui';
import { QualifiedPerson, Ref, listOf, scopeTargets } from './r4-models';
import { r4 } from './r4-strings';

/**
 * scr-idn-qualified-on (/admin/identity/qualified-on; PEN-29-AC1/AC2, qualifications.view): who holds a qualification on a scope (document,
 * pack record procedure, asset class) at a revision, as of a date, optionally only the people flagged for retraining. The URL query
 * (?scopeKind&scopeRefId&revision&asOf&state) opens the list directly; Show writes the filters back to the URL. A retraining flag informs
 * and removes nothing (the qualification stays valid).
 */
@Component({
  selector: 'ww-qualified-on',
  imports: [RouterLink, StateBanner],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`.qon-filters{display:flex;flex-wrap:wrap;gap:var(--ww-s3);align-items:flex-end}.qon-filters .ww-field{margin:0;min-width:10rem}`],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/admin/users">{{ s.crumb }}</a></li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1>{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div></div>
    <div class="ww-card">
      <form role="search" class="ww-form qon-filters" [attr.aria-label]="s.filters" (submit)="$event.preventDefault(); show()" novalidate>
        <div class="ww-field" [class.is-invalid]="err()['kind']"><label for="qon-kind">{{ q.scopeKind }}</label>
          <select class="ww-select" id="qon-kind" name="scopeKind" (change)="setKind($any($event.target).value)">
            <option value="" [selected]="!kind()">{{ c.choose }}</option>
            @for (k of kinds; track k) { <option [value]="k" [selected]="kind() === k">{{ kindText(k) }}</option> }
          </select>@if (err()['kind']) { <span class="ww-error">{{ err()['kind'] }}</span> }</div>
        <div class="ww-field" [class.is-invalid]="err()['target']"><label for="qon-target">{{ q.target }}</label>
          <select class="ww-select" id="qon-target" name="scopeRefId" (change)="target.set($any($event.target).value)">
            <option value="" [selected]="!target()">{{ q.chooseTarget }}</option>
            @for (t of targets(); track t.id) { <option [value]="t.id" [selected]="target() === t.id">{{ t.name }}</option> }
          </select>@if (err()['target']) { <span class="ww-error">{{ err()['target'] }}</span> }</div>
        <div class="ww-field"><label for="qon-rev">{{ q.revision }}</label>
          <input class="ww-input" id="qon-rev" name="revision" type="number" min="1" step="1" inputmode="numeric" [value]="revision()" (input)="revision.set($any($event.target).value)" /></div>
        <div class="ww-field"><label for="qon-state">{{ s.state }}</label>
          <select class="ww-select" id="qon-state" name="state" (change)="state.set($any($event.target).value)">
            <option value="" [selected]="!state()">{{ s.any }}</option>
            <option value="qualified" [selected]="state() === 'qualified'">{{ s.qualified }}</option>
            <option value="retraining" [selected]="state() === 'retraining'">{{ s.retrainingState }}</option>
          </select></div>
        <div class="ww-field"><label for="qon-asof">{{ s.asOf }}</label>
          <input class="ww-input" id="qon-asof" name="asOf" type="date" [value]="asOf()" (input)="asOf.set($any($event.target).value)" /></div>
        <div><button type="submit" class="ww-btn ww-btn--primary">{{ s.show }}</button></div>
      </form>
    </div>
    <ww-state [error]="error()" [what]="s.what" (retry)="load()" />
    @if (rows(); as list) {
      @if (list.length === 0) { <div class="ww-empty"><h2>{{ s.none }}</h2></div> }
      @else {
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ s.caption }}</caption>
          <thead><tr><th scope="col">{{ s.name }}</th><th scope="col">{{ s.role }}</th><th scope="col">{{ s.status }}</th><th scope="col">{{ s.revision }}</th>
            <th scope="col">{{ s.expires }}</th><th scope="col">{{ s.flag }}</th></tr></thead>
          <tbody>@for (p of list; track p.qualificationId) {
            <tr><td><a [routerLink]="['/admin/users', p.userId]">{{ p.name }}</a></td><td>{{ roleText(p.roleCode) }}</td><td>{{ statusText(p.status) }}</td>
              <td>{{ p.scopeRevision ?? c.dash }}</td><td>{{ p.expiresOn ?? c.dash }}</td>
              <td>@if (p.retrainingForRevision) { <span class="ww-chip ww-chip--warning">{{ flagText(p.retrainingForRevision) }}</span> } @else { {{ c.dash }} }</td></tr>
          }</tbody></table></div>
      }
    } @else if (loading()) { <div class="ww-loading" role="status">{{ c.loading }}</div> }
    @else if (!error()) { <p class="ww-hint">{{ s.pick }}</p> }
  `,
})
export class QualifiedOnPage implements OnInit {
  readonly s = r4.qon;
  readonly q = r4.quals;
  readonly c = r4.common;
  readonly kinds = ['document', 'pack_record', 'asset_class'];
  private readonly api = inject(Api);
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  readonly kind = signal('');
  readonly target = signal('');
  readonly revision = signal('');
  readonly state = signal('');
  readonly asOf = signal('');
  readonly targets = signal<Ref[]>([]);
  readonly rows = signal<QualifiedPerson[] | null>(null);
  readonly loading = signal(false);
  readonly error = signal<ApiError | null>(null);
  readonly err = signal<Record<string, string>>({});
  kindText = (k: string) => r4.scopeKinds[k] ?? k;
  roleText = (r: string | null) => (r ? (r4.roles[r] ?? r) : this.c.dash);
  statusText = (st: string) => r4.statuses[st] ?? st;
  flagText = (rev: number) => fmt(r4.quals.retraining, { rev });

  ngOnInit(): void {
    const p = this.route.snapshot.queryParamMap;
    this.kind.set(p.get('scopeKind') ?? '');
    this.target.set(p.get('scopeRefId') ?? '');
    this.revision.set(p.get('revision') ?? '');
    this.asOf.set(p.get('asOf') ?? '');
    this.state.set(p.get('state') ?? '');
    if (this.kind()) void this.loadTargets(this.kind());
    if (this.kind()) void this.load();
  }

  setKind(k: string): void {
    this.kind.set(k);
    this.target.set('');
    this.targets.set([]);
    if (k) void this.loadTargets(k);
  }

  private async loadTargets(k: string): Promise<void> {
    const list = await scopeTargets(this.api, k);
    if (this.kind() === k) this.targets.set(list);
  }

  private query(): Record<string, string> {
    const out: Record<string, string> = { scopeKind: this.kind() };
    if (this.target()) out['scopeRefId'] = this.target();
    if (this.revision().trim()) out['revision'] = this.revision().trim();
    if (this.asOf()) out['asOf'] = this.asOf();
    if (this.state()) out['state'] = this.state();
    return out;
  }

  show(): void {
    const e: Record<string, string> = {};
    if (!this.kind()) e['kind'] = this.s.kindRequired;
    else if (!this.target()) e['target'] = this.s.targetRequired;
    this.err.set(e);
    if (Object.keys(e).length) return;
    void this.router.navigate([], { relativeTo: this.route, queryParams: this.query(), replaceUrl: true });
    void this.load();
  }

  async load(): Promise<void> {
    this.error.set(null);
    this.loading.set(true);
    this.rows.set(null);
    try {
      this.rows.set(listOf<QualifiedPerson>(await this.api.get<unknown>('/qualifications/by-scope', this.query())));
    } catch (e) {
      this.error.set(e as ApiError);
    } finally {
      this.loading.set(false);
    }
  }
}
