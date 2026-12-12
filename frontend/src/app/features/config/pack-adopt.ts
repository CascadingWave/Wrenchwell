import { ChangeDetectionStrategy, Component, computed, inject, input, output, signal } from '@angular/core';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { packAdopt } from '../../core/strings/refrigerant';
import { food } from '../../core/strings/food'; // Run 15 R5 (FDA-03): lazy strings (the config chunk)
import { Saved } from '../../shell/feedback';
import { DirtyTracker } from '../../shell/dirty';
import { WoDialog } from '../work-orders/dialog';
import { uuidv7 } from '../assets/models';
import { PackContentVersion, PackView } from './common';

/** GET /packs/{id}/content/adopt-preview (spec R1 4.2; REF-02). */
export interface AdoptPreview {
  packId?: string;
  from: string | number | null;
  to: string | number | null;
  effectiveFrom: string | null;
  itemsByKey: { key: string; added: number; changed: number; removed: number; changedDetail?: AdoptChange[] | null }[];
  /** Run 15 R5 (FDA-03, D3): the keys whose changed items are kept as they are (additions only); absent from an older server. */
  kept?: string[] | null;
  noticesToConfirm: { code: string; version: number }[];
  appliedByThisBuild?: string[];
  notYetApplied: string[];
  openRegulatedClocks: { clockId: string; templateCode: string; startedOn: string | null; dueNow: string | null; dueUnderNew: string | null }[];
  /** The open regulated clocks at sites the caller cannot see (a count only). */
  openRegulatedClocksElsewhere?: number | null;
  previewHash: string;
}

/** Run 15 R5 (FDA-03; spec 3.4, D1): one changed item of a key, old and new value (JSON text), source and effective date. */
export interface AdoptChange {
  code: string; oldValue: string | null; newValue: string | null; oldCitation: string | null; newCitation: string | null;
  oldEffectiveFrom: string | null; newEffectiveFrom: string | null;
}

/** Run 15 R5 (FDA-03): the changed items of every key as table rows (the side-by-side of old and new values). */
export function changedRows(p: Pick<AdoptPreview, 'itemsByKey'>): (AdoptChange & { key: string })[] {
  return (p.itemsByKey ?? []).flatMap((i) => (i.changedDetail ?? []).map((c) => ({
    key: i.key, code: c.code, oldValue: c.oldValue, newValue: c.newValue, oldCitation: c.oldCitation, newCitation: c.newCitation,
    oldEffectiveFrom: c.oldEffectiveFrom, newEffectiveFrom: c.newEffectiveFrom,
  })));
}

/** Run 15 R5 (FDA-03, D3): the kept keys of a preview (empty when absent). */
export function keptKeys(p: Pick<AdoptPreview, 'kept'>): string[] {
  return p.kept ?? [];
}

/** POST /packs/{id}/content/adopt answer. */
export interface AdoptResult { packId: string; scope: string; siteId: string | null; from: string | number | null; to: string | number | null; applied?: string[]; notYetApplied?: string[] }

/** The coded refusals of the adopt (409 already_on_version, pack_not_active; 422 version_not_newer, version_not_effective). */
const REFUSALS: Record<string, string> = {
  already_on_version: packAdopt.alreadyOn, pack_not_active: packAdopt.packOff, version_not_newer: packAdopt.notNewer, version_not_effective: packAdopt.notEffective,
};

/** The saved line of an adopt: what was applied and what this build does not apply yet. */
export function adoptedLine(r: AdoptResult | null | undefined): string {
  const parts = [packAdopt.adopted];
  if (r?.applied?.length) parts.push(fmt(packAdopt.applied, { items: r.applied.join(', ') }));
  if (r?.notYetApplied?.length) parts.push(fmt(packAdopt.notApplied, { items: r.notYetApplied.join(', ') }));
  return parts.join(' ');
}

/** The content versions a pack may adopt: those not in force, effective on or after the version in force (the server decides: version_not_newer). */
export function newerVersions(versions: PackContentVersion[]): PackContentVersion[] {
  const active = versions.find((v) => v.status === 'active');
  return versions.filter((v) => v !== active && v.status !== 'active' && (!active?.effectiveFrom || (v.effectiveFrom ?? '') >= active.effectiveFrom));
}

/**
 * Run 14 R1 (REF-02; spec R1 sections 3.2, 4.2 and 6): the Packs screen's "Adopt newer content" action on a pack that is on (configuration.edit).
 * It reads the preview first (items by key, the notices to read and confirm, what this build does not apply yet, the open regulated clocks with
 * their due dates now and under the new content when known), then adopts with a reason and the preview's hash. Nothing changes before the
 * confirm; a stale preview (409 preview_stale) is read again.
 */
@Component({
  selector: 'ww-pack-adopt',
  imports: [WoDialog],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`.pa .ww-textarea,.pa .ww-select{width:100%;max-width:100%;box-sizing:border-box}.pa .pa-v{white-space:pre-wrap;overflow-wrap:anywhere}`],
  template: `
    <button type="button" class="ww-btn" [attr.data-adopt]="pack().code" (click)="open()">{{ s.action }}</button>
    @if (opened()) {
      <ww-wo-dialog [heading]="title()" [intro]="s.intro" (dismissed)="close()">
        <form class="pa" data-ww-form="pack-adopt" (submit)="$event.preventDefault(); adopt()" novalidate>
          @if (!candidates().length) { <p class="ww-hint">{{ s.noNewer }}</p> }
          @else {
            <div class="ww-field"><label for="pa-v">{{ s.toVersion }} {{ c.req }}</label>
              <select class="ww-select" id="pa-v" name="toVersionId" (change)="setVersion($any($event.target).value)">
                <option value="" [selected]="!toVersionId()">{{ s.chooseVersion }}</option>
                @for (v of candidates(); track v.id) { <option [value]="v.id" [selected]="toVersionId() === v.id">{{ v.version }} ({{ v.effectiveFrom ?? c.dash }})</option> }
              </select></div>
            <fieldset class="ww-field"><legend>{{ s.scope }}</legend>
              <div class="ww-radio"><input type="radio" id="pa-s-o" name="scope" value="organization" [checked]="scope() === 'organization'" (change)="setScope('organization')" /><label for="pa-s-o">{{ s.organization }}</label></div>
              <div class="ww-radio"><input type="radio" id="pa-s-s" name="scope" value="site" [checked]="scope() === 'site'" (change)="setScope('site')" /><label for="pa-s-s">{{ s.site }}</label></div>
            </fieldset>
            @if (scope() === 'site') {
              <div class="ww-field"><label for="pa-site">{{ s.site }} {{ c.req }}</label>
                <select class="ww-select" id="pa-site" name="siteId" (change)="setSite($any($event.target).value)">
                  <option value="" [selected]="!siteId()">{{ s.chooseSite }}</option>
                  @for (st of pack().sites; track st.siteId) { <option [value]="st.siteId" [selected]="siteId() === st.siteId">{{ st.siteName }}</option> }
                </select></div>
            }
            <div class="ww-actions"><button type="button" class="ww-btn" [disabled]="!canPreview() || busy()" (click)="load()">{{ busy() && !preview() ? s.previewing : s.preview }}</button></div>
            @if (preview(); as p) {
              <p data-testid="adopt-from-to">{{ fromTo(p) }}</p>
              @if (p.itemsByKey.length) {
                <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table" data-testid="adopt-items"><caption>{{ s.itemsCaption }}</caption>
                  <thead><tr><th scope="col">{{ s.key }}</th><th scope="col">{{ s.added }}</th><th scope="col">{{ s.changed }}</th><th scope="col">{{ s.removed }}</th></tr></thead>
                  <tbody>@for (i of p.itemsByKey; track i.key) { <tr><td>{{ i.key }}</td><td class="ww-num">{{ i.added }}</td><td class="ww-num">{{ i.changed }}</td><td class="ww-num">{{ i.removed }}</td></tr> }</tbody>
                </table></div>
              }
              @if (changed(p); as rows) {
                @if (rows.length) {
                  <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table" data-testid="adopt-changed"><caption>{{ f.changedCaption }}</caption>
                    <thead><tr><th scope="col">{{ f.key }}</th><th scope="col">{{ f.code }}</th><th scope="col">{{ f.oldValue }}</th><th scope="col">{{ f.newValue }}</th>
                      <th scope="col">{{ f.oldCitation }}</th><th scope="col">{{ f.newCitation }}</th><th scope="col">{{ f.oldEffective }}</th><th scope="col">{{ f.newEffective }}</th></tr></thead>
                    <tbody>@for (r of rows; track r.key + r.code) {
                      <tr><td>{{ r.key }}</td><td>{{ r.code }}</td><td><code class="pa-v">{{ r.oldValue ?? c.dash }}</code></td><td><code class="pa-v">{{ r.newValue ?? c.dash }}</code></td>
                        <td>{{ r.oldCitation ?? c.dash }}</td><td>{{ r.newCitation ?? c.dash }}</td><td>{{ r.oldEffectiveFrom ?? c.dash }}</td><td>{{ r.newEffectiveFrom ?? c.dash }}</td></tr>
                    }</tbody></table></div>
                }
              }
              @if (kept(p).length) {
                <h3>{{ f.kept }}</h3><p class="ww-hint">{{ f.keptHint }}</p><ul data-testid="adopt-kept">@for (k of kept(p); track k) { <li>{{ k }}</li> }</ul>
              }
              @if (p.noticesToConfirm.length) {
                <fieldset class="ww-field" data-testid="adopt-notices"><legend>{{ s.notices }}</legend>
                  @for (n of p.noticesToConfirm; track n.code) {
                    <div class="ww-check"><input type="checkbox" [id]="'pa-n-' + n.code" [name]="'notice-' + n.code" [checked]="confirmed().has(n.code)" (change)="toggleNotice(n.code, $any($event.target).checked)" />
                      <label [for]="'pa-n-' + n.code">{{ noticeLine(n) }}</label></div>
                  }
                </fieldset>
              }
              @if (p.notYetApplied.length) {
                <h3>{{ s.notYetApplied }}</h3><ul data-testid="adopt-not-applied">@for (x of p.notYetApplied; track x) { <li>{{ x }}</li> }</ul>
              }
              <h3>{{ s.clocks }}</h3>
              @if (p.openRegulatedClocks.length) {
                <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table" data-testid="adopt-clocks"><caption class="ww-sr">{{ s.clocksCaption }}</caption>
                  <thead><tr><th scope="col">{{ s.clock }}</th><th scope="col">{{ s.startedOn }}</th><th scope="col">{{ s.dueNow }}</th><th scope="col">{{ s.dueNew }}</th></tr></thead>
                  <tbody>@for (k of p.openRegulatedClocks; track k.clockId) {
                    <tr><td>{{ k.templateCode }}</td><td>{{ k.startedOn ?? c.dash }}</td><td>{{ k.dueNow ?? c.dash }}</td><td>{{ k.dueUnderNew ?? s.notKnown }}</td></tr>
                  }</tbody></table></div>
              } @else { <p class="ww-muted">{{ s.noClocks }}</p> }
              @if (p.openRegulatedClocksElsewhere) { <p class="ww-hint" data-testid="adopt-elsewhere">{{ elsewhere(p.openRegulatedClocksElsewhere) }}</p> }
              <div class="ww-field"><label for="pa-r">{{ s.reason }} {{ c.req }}</label>
                <textarea class="ww-textarea" id="pa-r" name="reason" rows="3" maxlength="500" [value]="reason()" (input)="reason.set($any($event.target).value)"
                  [attr.aria-invalid]="err()['reason'] ? true : null" [attr.aria-describedby]="err()['reason'] ? 'pa-r-e' : null"></textarea>
                @if (err()['reason']) { <span class="ww-error" id="pa-r-e">{{ err()['reason'] }}</span> }</div>
            }
          }
          @if (failure()) { <p class="ww-error" role="alert">{{ failure() }}</p> }
          <div class="ww-actions">
            @if (preview()) { <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ busy() ? c.saving : s.confirm }}</button> }
            <button type="button" class="ww-btn" (click)="close()">{{ c.cancel }}</button></div>
        </form>
      </ww-wo-dialog>
    }
  `,
})
export class PackAdopt {
  readonly pack = input.required<PackView>();
  readonly versions = input<PackContentVersion[]>([]);
  readonly adopted = output<void>();
  readonly s = packAdopt;
  readonly f = food.adopt;
  changed = changedRows;
  kept = keptKeys;
  readonly c = { req: '(required)', dash: '-', cancel: 'Cancel', saving: 'Saving...' };
  private readonly api = inject(Api);
  private readonly saved = inject(Saved);
  private readonly dirty = inject(DirtyTracker);
  readonly opened = signal(false);
  readonly toVersionId = signal('');
  readonly scope = signal<'organization' | 'site'>('organization');
  readonly siteId = signal('');
  readonly preview = signal<AdoptPreview | null>(null);
  readonly confirmed = signal<ReadonlySet<string>>(new Set());
  readonly reason = signal('');
  readonly err = signal<Record<string, string>>({});
  readonly failure = signal<string | null>(null);
  readonly busy = signal(false);
  private op: string | null = null;
  readonly candidates = computed(() => newerVersions(this.versions()));
  readonly canPreview = computed(() => !!this.toVersionId() && (this.scope() === 'organization' || !!this.siteId()));
  readonly title = computed(() => fmt(packAdopt.title, { pack: this.pack().name }));
  fromTo = (p: AdoptPreview) => fmt(packAdopt.fromTo, { from: p.from ?? '-', to: p.to ?? '-', date: p.effectiveFrom ?? '-' });
  elsewhere = (n: number) => fmt(packAdopt.elsewhere, { n });
  noticeLine = (n: { code: string; version: number }) => fmt(packAdopt.confirmNotice, { code: n.code, version: n.version });

  open(): void {
    this.toVersionId.set(this.candidates().length === 1 ? this.candidates()[0].id : '');
    this.scope.set('organization');
    this.siteId.set('');
    this.reset();
    this.opened.set(true);
  }

  close(): void {
    this.dirty.clear('pack-adopt');
    this.opened.set(false);
  }

  private reset(): void {
    this.preview.set(null);
    this.confirmed.set(new Set());
    this.reason.set('');
    this.err.set({});
    this.failure.set(null);
    this.op = null;
  }

  setVersion(v: string): void { this.toVersionId.set(v); this.reset(); }
  setScope(v: 'organization' | 'site'): void { this.scope.set(v); this.reset(); }
  setSite(v: string): void { this.siteId.set(v); this.reset(); }

  toggleNotice(code: string, on: boolean): void {
    const next = new Set(this.confirmed());
    if (on) next.add(code);
    else next.delete(code);
    this.confirmed.set(next);
  }

  async load(): Promise<void> {
    if (!this.canPreview()) return;
    this.busy.set(true);
    this.failure.set(null);
    try {
      const p = await this.api.get<AdoptPreview>(`/packs/${this.pack().packId}/content/adopt-preview`, {
        siteId: this.scope() === 'site' ? this.siteId() : null, toVersionId: this.toVersionId(),
      });
      this.preview.set({ ...p, itemsByKey: p?.itemsByKey ?? [], noticesToConfirm: p?.noticesToConfirm ?? [], notYetApplied: p?.notYetApplied ?? [], openRegulatedClocks: p?.openRegulatedClocks ?? [] });
    } catch (x) {
      const code = ((x as ApiError)?.body as { code?: string } | null)?.code;
      this.failure.set((code && REFUSALS[code]) || ((x as ApiError)?.problem?.detail ?? this.s.failed));
    } finally {
      this.busy.set(false);
    }
  }

  async adopt(): Promise<void> {
    const p = this.preview();
    if (!p || this.busy()) return;
    const e: Record<string, string> = {};
    const reason = this.reason().trim();
    if (!reason || reason.length > 500) e['reason'] = this.s.reasonRequired;
    this.err.set(e);
    if (p.noticesToConfirm.some((n) => !this.confirmed().has(n.code))) {
      this.failure.set(this.s.noticesRequired);
      return;
    }
    if (Object.keys(e).length) return;
    this.busy.set(true);
    this.failure.set(null);
    this.op ??= uuidv7();
    try {
      const done = await this.api.post<AdoptResult>(`/packs/${this.pack().packId}/content/adopt`, {
        scope: this.scope(), siteId: this.scope() === 'site' ? this.siteId() : null, toVersionId: this.toVersionId(), previewHash: p.previewHash, reason,
        noticeConfirmations: p.noticesToConfirm.map((n) => ({ code: n.code, version: n.version })),
      }, { 'X-Client-Operation-Id': this.op });
      this.op = null;
      this.close();
      this.saved.saved(adoptedLine(done));
      this.adopted.emit();
    } catch (x) {
      const ex = x as ApiError;
      const st = ex?.status;
      if (typeof st === 'number' && st > 0 && st < 500) this.op = null;
      const code = (ex?.body as { code?: string } | null)?.code;
      if (code === 'preview_stale') {
        this.preview.set(null);
        this.failure.set(this.s.stale);
      } else if (code && REFUSALS[code]) {
        this.failure.set(REFUSALS[code]);
      } else {
        if (ex instanceof ApiError && ex.kind === 'validation') this.err.set(ex.fieldErrors());
        this.failure.set(ex?.problem?.detail ?? this.s.failed);
      }
    } finally {
      this.busy.set(false);
    }
  }
}
