import { ChangeDetectionStrategy, Component, DestroyRef, inject, input, output, signal } from '@angular/core';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { PickedPart, attachmentUrl } from './parts-r2-models';
import { hazard, pick } from './parts-r2-strings';

const DELAY_MS = 250;
const MIN = 2;
const MAX_SHOWN = 8;
const LABEL_CODE = /^P-\d+$/i;

/**
 * The catalogue part typeahead (Run 5 R2b; the WO Add part dialog, Parts to review, transfers, alternates, the PM form and the asset parts list).
 * Typing searches GET /parts?q=&status=active; a typed or scanned label code (P-000123) resolves through GET /inventory/scan/resolve?code=.
 * Results are a list of buttons (keyboard operable, each named "Choose <part>"); the pick is announced and can be changed. The server still
 * decides whether the part may be used (status, suitability): the picker only proposes.
 */
@Component({
  selector: 'ww-part-pick',
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`
    :host{display:block;min-width:0}
    .pp-input{width:100%;max-width:100%;box-sizing:border-box}
    .pp-list{list-style:none;margin:var(--ww-s1) 0 0;padding:0;border:1px solid var(--ww-border);border-radius:8px;max-height:16rem;overflow-y:auto}
    .pp-list li + li{border-top:1px solid var(--ww-border)}
    .pp-list button{all:unset;box-sizing:border-box;display:block;width:100%;min-height:44px;padding:var(--ww-s2) var(--ww-s3);cursor:pointer;overflow-wrap:anywhere}
    .pp-list button:hover{background:var(--ww-tint)}
    .pp-list button:focus-visible{outline:2px solid var(--ww-focus);outline-offset:-2px}
    .pp-picked{display:flex;flex-wrap:wrap;align-items:center;gap:var(--ww-s2);margin:0;overflow-wrap:anywhere}
  `],
  template: `
    <div class="ww-field">
      <label [for]="inputId()">{{ label() || s.label }} <span class="ww-req">{{ required() ? reqText() : optText() }}</span></label>
      @if (picked(); as p) {
        <p class="pp-picked" role="status"><span>{{ pickedText(p) }}</span>
          @if (p.hazardous) { <span class="ww-chip ww-chip--warning">{{ s.hazard }}</span> }
          <button type="button" class="ww-btn ww-btn-sm" (click)="clear()">{{ s.change }}</button></p>
      } @else {
        <input class="ww-input pp-input" type="text" autocomplete="off" maxlength="200" [id]="inputId()" [value]="q()" (input)="type($any($event.target).value)"
          (keydown.enter)="$event.preventDefault(); void enter()" [attr.aria-describedby]="inputId() + '-h' + (error() ? ' ' + inputId() + '-e' : '')" [attr.aria-invalid]="error() ? 'true' : null" />
        <span class="ww-hint" [id]="inputId() + '-h'">{{ s.hint }}</span>
        @if (error(); as e) { <span class="ww-error" [id]="inputId() + '-e'">{{ e }}</span> }
        @if (busy()) { <span class="ww-hint" role="status">{{ s.searching }}</span> }
        @else if (failed()) { <span class="ww-error" role="alert">{{ s.failed }}</span> }
        @else if (results(); as rs) {
          @if (rs.length) {
            <ul class="pp-list" role="listbox" [attr.aria-label]="s.results">
              @for (r of rs; track r.id) {
                <li role="presentation"><button type="button" role="option" aria-selected="false" [attr.aria-label]="chooseName(r)" (click)="choose(r)"><strong class="ww-mono">{{ r.partNumber }}</strong> {{ r.description }}
                  @if (r.hazardous) { <span class="ww-chip ww-chip--warning">{{ s.hazard }}</span> }</button></li>
              }
            </ul>
          } @else { <span class="ww-hint" role="status">{{ s.none }}</span> }
        }
      }
    </div>
  `,
})
export class PartPick {
  readonly inputId = input('pp-q');
  readonly label = input('');
  readonly required = input(false);
  readonly reqText = input('(required)');
  readonly optText = input('(optional)');
  /** A server or form message for the field. */
  readonly error = input<string | null>(null);
  /** Parts not to offer (the part itself on an alternate). */
  readonly exclude = input<string[]>([]);
  readonly chosen = output<PickedPart | null>();

  readonly s = pick;
  private readonly api = inject(Api);
  readonly q = signal('');
  readonly results = signal<PickedPart[] | null>(null);
  readonly picked = signal<PickedPart | null>(null);
  readonly busy = signal(false);
  readonly failed = signal(false);
  private timer: ReturnType<typeof setTimeout> | null = null;
  private seq = 0;

  constructor() {
    inject(DestroyRef).onDestroy(() => {
      if (this.timer) clearTimeout(this.timer);
    });
  }

  type(v: string): void {
    this.q.set(v);
    if (this.timer) clearTimeout(this.timer);
    const t = v.trim();
    if (t.length < MIN) {
      this.results.set(null);
      return;
    }
    this.timer = setTimeout(() => void this.search(t), DELAY_MS);
  }

  /** Enter searches at once (a scanner ends a code with Enter). */
  /** Enter picks the one match (a typed or scanned label code resolves to exactly one part); otherwise it searches now. */
  async enter(): Promise<void> {
    if (this.timer) clearTimeout(this.timer);
    const t = this.q().trim();
    if (!t) return;
    await this.search(t);
    const rs = this.results();
    if (rs && rs.length === 1) this.choose(rs[0]);
  }

  async search(t: string): Promise<void> {
    const mine = ++this.seq;
    this.busy.set(true);
    this.failed.set(false);
    let out: PickedPart[] = [];
    try {
      if (LABEL_CODE.test(t)) {
        try {
          const r = await this.api.get<{ kind: string; id: string; partNumber: string | null; description: string | null; status: string | null }>('/inventory/scan/resolve', { code: t.toUpperCase() });
          if (r.kind === 'part') out = [{ id: r.id, partNumber: r.partNumber ?? t, description: r.description ?? '', hazardous: false, status: r.status }];
        } catch (x) {
          if (!(x instanceof ApiError) || x.status !== 404) throw x;
        }
      }
      if (!out.length) {
        const body = await this.api.get<unknown>('/parts', { q: t, status: 'active' });
        const rows = Array.isArray(body) ? body : ((body as { items?: unknown[] } | null)?.items ?? []);
        out = (rows as PickedPart[]).map((r) => ({ id: r.id, partNumber: r.partNumber, description: r.description, hazardous: !!r.hazardous, status: r.status }));
      }
      if (mine !== this.seq) return;
      const skip = new Set(this.exclude());
      this.results.set(out.filter((r) => !skip.has(r.id)).slice(0, MAX_SHOWN));
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      if (mine === this.seq) this.failed.set(true);
    } finally {
      if (mine === this.seq) this.busy.set(false);
    }
  }

  choose(p: PickedPart): void {
    this.picked.set(p);
    this.results.set(null);
    this.chosen.emit(p);
  }

  clear(): void {
    this.picked.set(null);
    this.q.set('');
    this.results.set(null);
    this.chosen.emit(null);
    setTimeout(() => document.getElementById(this.inputId())?.focus());
  }

  pickedText = (p: PickedPart) => fmt(this.s.picked, { part: `${p.partNumber} - ${p.description}` });
  chooseName = (p: PickedPart) => fmt(this.s.choose, { part: `${p.partNumber} ${p.description}` });
}

/**
 * The hazard banner of a hazardous part (INV-04; shown before Issue, on the part page and on the scan page): the heading, the instruction and
 * the current safety data sheet ("Open safety data sheet", downloaded through the file service) or "No safety data sheet on file".
 */
@Component({
  selector: 'ww-prt-hazard',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div class="ww-banner ww-banner--hold" role="note"><span class="ww-banner-ico" aria-hidden="true">&#9650;</span><div><h2>{{ heading() || h.title }}</h2><p>{{ body() || h.body }}</p>
      @if (sdsId(); as sds) { <p><a [href]="url(sds)" target="_blank" rel="noopener">{{ h.open }}</a></p> } @else { <p>{{ h.none }}</p> }</div></div>
  `,
})
export class PrtHazard {
  readonly partId = input.required<string>();
  readonly sdsId = input<string | null | undefined>(null);
  readonly heading = input('');
  readonly body = input('');
  readonly h = hazard;
  url = (sds: string) => attachmentUrl(this.partId(), sds);
}
