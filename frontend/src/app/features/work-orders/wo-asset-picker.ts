import { ChangeDetectionStrategy, Component, ElementRef, OnDestroy, inject, input, output, signal, viewChild } from '@angular/core';
import { Api } from '../../core/api';
import { fmt } from '../../core/i18n';
import { wo } from '../../core/strings/work-orders';
import { labelCode } from '../labels/models';
import { CameraState, CodeScanner, cameraBlocker, cameraErrorState } from '../labels/scanner';
import { AssetSearchItem } from './models';

export interface WoPickedAsset {
  id: string;
  label: string;
  name: string;
  safetyCritical: boolean;
}

/** The chip text of a picked asset: "<short code> <name>". */
export function assetLabel(a: AssetSearchItem): string {
  return `${a.shortCode} ${a.name}`;
}

/**
 * The asset a typed or scanned code names among the search results: an exact short code or tag (case-insensitive) first,
 * else the only result; null when none or several match (the person then picks from the list).
 */
export function assetForCode(code: string, results: readonly AssetSearchItem[]): AssetSearchItem | null {
  const c = code.trim().toLowerCase();
  if (!c) return null;
  const exact = results.filter((a) => a.shortCode.toLowerCase() === c || a.tag.toLowerCase() === c);
  if (exact.length === 1) return exact[0];
  return exact.length === 0 && results.length === 1 ? results[0] : null;
}

/**
 * The asset picker of scr-wom-add (MOB-02-AC4; R1b contract 9): search by name, tag or code through
 * GET /work-orders/asset-search (the caller's work_orders.create sites; no assets.view needed), and "Scan a label", which
 * opens a typed code entry that always works (no camera needed) plus the camera where the browser has one (BarcodeDetector
 * or the bundled jsQR; frames never leave the device). No nested form: Enter in these fields never submits the work order.
 */
@Component({
  selector: 'ww-wo-asset-picker',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div class="ww-field">
      <label for="wa-q">{{ s.addAsset }} <span class="ww-req">{{ c.opt }}</span></label>
      <input class="ww-input" type="search" id="wa-q" [value]="query()" (input)="typed($any($event.target).value)"
        (keydown.enter)="$event.preventDefault(); search()" aria-describedby="wa-q-h" />
      <span class="ww-hint" id="wa-q-h">{{ s.assetSearchHint }}</span>
      <label class="ww-sr" for="wa-sel">{{ s.assetResults }}</label>
      <select class="ww-select" id="wa-sel" (change)="choose($any($event.target).value); $any($event.target).value = ''">
        <option value="">{{ s.chooseAsset }}</option>
        @for (r of results(); track r.id) { <option [value]="r.id">{{ label(r) }}</option> }
      </select>
      <span class="ww-hint" role="status" aria-live="polite">{{ message() }}</span>
    </div>
    <div class="ww-actions">
      <button type="button" class="ww-btn" [attr.aria-expanded]="scanOpen()" aria-controls="wa-scan" (click)="toggleScan()">{{ scanOpen() ? s.hideScan : s.scan }}</button>
    </div>
    <div id="wa-scan" [hidden]="!scanOpen()">
      @if (scanOpen()) {
        <div class="ww-field" [class.is-invalid]="!!codeError()">
          <label for="wa-code">{{ s.typedCode }}</label>
          <input class="ww-input" id="wa-code" type="text" autocomplete="off" autocapitalize="characters" maxlength="200" [value]="code()"
            (input)="code.set($any($event.target).value)" (keydown.enter)="$event.preventDefault(); findCode()"
            [attr.aria-invalid]="!!codeError()" [attr.aria-describedby]="codeError() ? 'wa-code-h wa-code-e' : 'wa-code-h'" />
          <span class="ww-hint" id="wa-code-h">{{ s.typedHint }}</span>
          @if (codeError()) { <span class="ww-error" id="wa-code-e">{{ codeError() }}</span> }
        </div>
        <div class="ww-actions">
          <button type="button" class="ww-btn" (click)="findCode()">{{ s.find }}</button>
          @if (cameraOffered) {
            @if (camera() === 'running') { <button type="button" class="ww-btn" (click)="stopCamera()">{{ s.stopCamera }}</button> }
            @else { <button type="button" class="ww-btn" [disabled]="camera() === 'starting'" (click)="startCamera()">{{ s.startCamera }}</button> }
          }
        </div>
        @if (camera() === 'denied' || camera() === 'unavailable') { <p class="ww-hint">{{ s.cameraBlocked }}</p> }
        <video #video class="ww-viewfinder" [hidden]="camera() !== 'running'" [attr.aria-label]="s.cameraLabel" playsinline muted></video>
      }
    </div>
  `,
})
export class WoAssetPicker implements OnDestroy {
  readonly s = wo.add;
  readonly c = wo.common;
  private readonly api = inject(Api);
  /** Run 3 R2a: the search endpoint (same answer shape); the request screens use /requests/asset-search (requests.create). */
  readonly searchPath = input('/work-orders/asset-search');
  readonly picked = output<WoPickedAsset>();
  readonly video = viewChild<ElementRef<HTMLVideoElement>>('video');
  readonly query = signal('');
  readonly results = signal<AssetSearchItem[]>([]);
  readonly message = signal('');
  readonly scanOpen = signal(false);
  readonly code = signal('');
  readonly codeError = signal<string | null>(null);
  readonly camera = signal<CameraState>('idle');
  /** The camera button is offered only where the browser has a camera API in a secure context; typed entry always. */
  readonly cameraOffered = typeof window !== 'undefined' && cameraBlocker() === null;
  private readonly scanner = new CodeScanner();
  private timer: ReturnType<typeof setTimeout> | null = null;

  label = (a: AssetSearchItem) => assetLabel(a);

  typed(value: string): void {
    this.query.set(value);
    if (this.timer) clearTimeout(this.timer);
    if (value.trim().length >= 3) this.timer = setTimeout(() => void this.search(), 300);
  }

  private async fetch(q: string): Promise<AssetSearchItem[]> {
    // the whole of the caller's sites (the server only requires an asset at the order's site, not under its location)
    return this.api.get<AssetSearchItem[]>(this.searchPath(), { q });
  }

  async search(): Promise<void> {
    if (this.timer) clearTimeout(this.timer);
    const q = this.query().trim();
    if (!q) return;
    this.message.set(this.s.searching);
    try {
      const list = await this.fetch(q);
      this.results.set(list);
      this.message.set(list.length ? '' : this.s.noMatch);
    } catch {
      this.results.set([]);
      this.message.set(this.s.noMatch);
    }
  }

  choose(id: string): void {
    const r = this.results().find((x) => x.id === id);
    if (r) this.emit(r);
  }

  private emit(a: AssetSearchItem): void {
    this.picked.emit({ id: a.id, label: assetLabel(a), name: a.name, safetyCritical: a.safetyCritical });
    this.message.set(fmt(this.s.added, { asset: assetLabel(a) }));
  }

  toggleScan(): void {
    this.scanOpen.update((o) => !o);
    if (!this.scanOpen()) this.stopCamera();
    else setTimeout(() => document.getElementById('wa-code')?.focus());
  }

  /** A typed (or scanned) code: searched in the caller's sites; one exact match is added at once. */
  async findCode(raw: string = this.code()): Promise<void> {
    const code = labelCode(raw) ?? raw.trim();
    if (!code) {
      this.codeError.set(this.s.codeRequired);
      return;
    }
    this.codeError.set(null);
    try {
      const list = await this.fetch(code);
      const hit = assetForCode(code, list);
      if (hit) {
        this.emit(hit);
        this.code.set('');
        return;
      }
      if (list.length) {
        this.results.set(list);
        this.codeError.set(fmt(this.s.codeMany, { count: list.length, code }));
      } else this.codeError.set(fmt(this.s.codeNotFound, { code }));
    } catch {
      this.codeError.set(fmt(this.s.codeNotFound, { code }));
    }
  }

  async startCamera(): Promise<void> {
    const video = this.video()?.nativeElement;
    if (!video || cameraBlocker()) {
      this.camera.set('unavailable');
      return;
    }
    this.camera.set('starting');
    try {
      await this.scanner.start(video, (text) => {
        this.scanner.stop();
        this.camera.set('idle');
        this.code.set(labelCode(text) ?? text);
        void this.findCode(text);
      });
      this.camera.set('running');
    } catch (e) {
      this.camera.set(cameraErrorState(e));
    }
  }

  stopCamera(): void {
    this.scanner.stop();
    if (this.camera() === 'running' || this.camera() === 'starting') this.camera.set('idle');
  }

  ngOnDestroy(): void {
    if (this.timer) clearTimeout(this.timer);
    this.scanner.stop();
  }
}
