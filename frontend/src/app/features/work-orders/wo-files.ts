import { ChangeDetectionStrategy, Component, computed, effect, inject, input, signal, untracked } from '@angular/core';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { tec } from '../../core/strings/technician';
import { w5 } from '../../core/strings/work-orders-r5a';
import { uuidv7 } from './client-id';
import { WorkOrderView, problemCode, problemDetail } from './models';
import { FILE_ACCEPT, OrderAttachment, PhotoLabel, itemsOf, photoRefused, uploadState } from './models-r5a';
import { PHOTO_ACCEPT } from './models-r4b';
import { OpApi } from './op-api';

const SEALED = ['closed', 'cancelled', 'declined'];

/** One file chosen on this screen: its own upload, its own client id and its own result (no silent loss). */
interface LocalFile {
  key: string;
  file: File;
  label: PhotoLabel;
  state: 'uploading' | 'not_attached' | 'refused';
  message: string | null;
}

/**
 * The Photos section (WOM-23; WorkOrders spec 7.5, 9.1, D6; contract F71, F75): Take photo (camera) and Choose from gallery
 * (several at a time), Attach a file (the file service's types), an optional Before/After label. Each file is its own upload
 * with its own client operation id: Attached, "Not attached" with Retry (no answer or a server failure; the retry reuses the
 * id, so it stores one attachment), or Refused with the server's reason. HEIC and WebP are refused before upload with the
 * D6 message (the server refuses them too). On scr-wom-detail the same list read only, with downloads.
 */
@Component({
  selector: 'ww-wo-files',
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`
    :host{display:block;min-width:0}
    p,li{overflow-wrap:anywhere}
    .ww-chip{white-space:normal;max-width:100%;overflow-wrap:anywhere}
    .ww-r5-file{display:none}
    .ww-r5-labels{display:flex;flex-wrap:wrap;gap:var(--ww-s2);border:0;padding:0;margin:0 0 var(--ww-s2);min-width:0}
    .ww-r5-labels legend{padding:0;margin-bottom:var(--ww-s1)}
    .ww-r5-labels .ww-radio{min-height:44px;display:flex;align-items:center}
    .ww-r5-list{list-style:none;margin:var(--ww-s3) 0 0;padding:0}
    .ww-r5-item{border-top:1px solid var(--ww-border);padding:var(--ww-s2) 0;min-width:0}
    .ww-r5-item p{margin:0 0 var(--ww-s1);display:flex;flex-wrap:wrap;gap:var(--ww-s1) var(--ww-s2);align-items:center}
    .ww-actions{flex-wrap:wrap}
  `],
  template: `
    <section class="ww-card" aria-labelledby="ph-h">
      <h2 id="ph-h">{{ s.title }}</h2>
      @if (canAdd()) {
        <p class="ww-hint">{{ s.intro }}</p>
        <fieldset class="ww-r5-labels">
          <legend>{{ s.label }}</legend>
          @for (o of labelOptions; track o.value) {
            <div class="ww-radio"><input type="radio" name="ph-label" [id]="'ph-l-' + o.value" [value]="o.value" [checked]="label() === o.value" (change)="label.set(o.value)" />
              <label [for]="'ph-l-' + o.value">{{ o.text }}</label></div>
          }
        </fieldset>
        <input class="ww-r5-file" type="file" id="ph-cam" [accept]="photoAccept" capture="environment" [attr.aria-label]="s.takePhoto" tabindex="-1" (change)="chosen($event)" />
        <input class="ww-r5-file" type="file" id="ph-gal" [accept]="photoAccept" multiple [attr.aria-label]="s.gallery" tabindex="-1" (change)="chosen($event)" />
        <input class="ww-r5-file" type="file" id="ph-file" [accept]="fileAccept" multiple [attr.aria-label]="s.file" tabindex="-1" (change)="chosen($event)" />
        <div class="ww-actions">
          <button type="button" class="ww-btn" (click)="pick('ph-cam')">{{ s.takePhoto }}</button>
          <button type="button" class="ww-btn" (click)="pick('ph-gal')">{{ s.gallery }}</button>
          <button type="button" class="ww-btn" (click)="pick('ph-file')">{{ s.file }}</button>
        </div>
      } @else if (mode() === 'execute' && sealed()) { <p class="ww-hint">{{ s.closed }}</p> }
      @if (refusedNotice()) { <p class="ww-error" role="alert">{{ s.photoMessage }}</p> }
      @if (failed()) {
        <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
          <div><p>{{ s.loadFailed }}</p><div class="ww-actions"><button type="button" class="ww-btn" (click)="load()">{{ c.tryAgain }}</button></div></div></div>
      }
      @if (local().length || (items() ?? []).length) {
        <ul class="ww-r5-list" [attr.aria-label]="s.listLabel">
          @for (f of local(); track f.key) {
            <li class="ww-r5-item">
              <p><span>{{ f.file.name }}</span>@if (labelText(f.label); as lt) { <span class="ww-chip ww-chip--neutral">{{ lt }}</span> }
                <span [class]="'ww-chip ' + (f.state === 'uploading' ? 'ww-chip--info' : 'ww-chip--danger')" [attr.role]="f.state === 'uploading' ? null : 'status'">{{ stateText(f) }}</span></p>
              @if (f.message) { <p class="ww-hint">{{ f.message }}</p> }
              @if (f.state === 'not_attached') {
                <div class="ww-actions"><button type="button" class="ww-btn ww-btn--primary" [attr.aria-label]="retryName(f)" (click)="upload(f)">{{ s.retry }}</button></div>
              }
            </li>
          }
          @for (a of items() ?? []; track a.id) {
            <li class="ww-r5-item">
              <p>@if (a.held) { <span>{{ a.fileName }}</span> } @else { <a [href]="contentUrl(a)" [attr.aria-label]="downloadName(a)" download>{{ a.fileName }}</a> }
                @if (labelText(a.label); as lt) { <span class="ww-chip ww-chip--neutral">{{ lt }}</span> }
                @if (a.held) { <span class="ww-chip ww-chip--neutral">{{ s.held }}</span> } @else { <span class="ww-chip ww-chip--success">{{ s.attached }}</span> }</p>
            </li>
          }
        </ul>
      } @else if (items()) { <p class="ww-muted">{{ s.none }}</p> }
    </section>
  `,
})
export class WoFiles {
  readonly view = input.required<WorkOrderView>();
  readonly mode = input<'execute' | 'detail'>('execute');

  readonly s = w5.files;
  readonly c = tec.common;
  readonly photoAccept = PHOTO_ACCEPT;
  readonly fileAccept = FILE_ACCEPT;
  readonly labelOptions: { value: PhotoLabel; text: string }[] = [
    { value: 'none', text: w5.files.noLabel }, { value: 'before', text: w5.files.before }, { value: 'after', text: w5.files.after },
  ];
  private readonly api = inject(Api);
  private readonly op = inject(OpApi);

  readonly items = signal<OrderAttachment[] | null>(null);
  readonly failed = signal(false);
  readonly local = signal<LocalFile[]>([]);
  readonly label = signal<PhotoLabel>('none');
  readonly refusedNotice = signal(false);

  readonly sealed = computed(() => SEALED.includes(this.view().status));
  readonly canAdd = computed(() => this.mode() === 'execute' && !this.sealed());

  /** The order and its version as one value: a reload of the same version does not read the section again. */
  private readonly loadKey = computed(() => this.view().id);

  constructor() {
    effect(() => {
      this.loadKey();
      untracked(() => void this.load());
    });
  }

  async load(): Promise<void> {
    try {
      // R6b F106: files added through an addendum (addendumId) are shown with their addendum, not in the order's own list
      this.items.set(itemsOf<OrderAttachment & { addendumId?: string | null }>(await this.api.get<unknown>(`/work-orders/${this.view().id}/attachments`)).filter((a) => !a.addendumId));
      this.failed.set(false);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      if (!this.items()) this.failed.set(true);
    }
  }

  contentUrl = (a: OrderAttachment) => `/api/v1/work-orders/${this.view().id}/attachments/${a.id}/content`;
  downloadName = (a: OrderAttachment) => fmt(this.s.download, { name: a.fileName });
  retryName = (f: LocalFile) => fmt(this.s.retryName, { name: f.file.name });

  labelText(l: string | null | undefined): string {
    return l === 'before' ? this.s.before : l === 'after' ? this.s.after : '';
  }

  stateText(f: LocalFile): string {
    return f.state === 'uploading' ? this.s.uploading : f.state === 'refused' ? this.s.refused : this.s.notAttached;
  }

  pick(id: string): void {
    (document.getElementById(id) as HTMLInputElement | null)?.click();
  }

  private patch(key: string, change: Partial<LocalFile>): void {
    this.local.set(this.local().map((f) => (f.key === key ? { ...f, ...change } : f)));
  }

  async chosen(e: Event): Promise<void> {
    const input = e.target as HTMLInputElement;
    const list = [...(input.files ?? [])];
    input.value = '';
    if (!list.length) return;
    const label = this.label();
    const added: LocalFile[] = list.map((file) => {
      const refused = photoRefused(file);
      return { key: uuidv7(), file, label, state: refused ? 'refused' : 'uploading', message: refused ? this.s.photoMessage : null };
    });
    this.refusedNotice.set(added.some((f) => f.state === 'refused'));
    this.local.set([...added, ...this.local()]);
    for (const f of added) if (f.state === 'uploading') await this.upload(f);
  }

  /** One file's upload; its key is its client operation id, so a retry after a lost answer stores one attachment. */
  async upload(f: LocalFile): Promise<void> {
    this.patch(f.key, { state: 'uploading', message: null });
    try {
      await this.op.uploadWith(`/work-orders/${this.view().id}/attachments`, f.file, { label: f.label }, f.key);
      await this.load();
      this.local.set(this.local().filter((x) => x.key !== f.key));
    } catch (x) {
      const status = x instanceof ApiError ? x.status : 'offline';
      const state = uploadState(status);
      if (state === 'attached') return;
      let message: string | null = null;
      if (state === 'refused' && x instanceof ApiError) {
        message = problemCode(x) === 'use_addendum' ? this.s.closed : problemDetail(x) || (x.status === 403 ? this.c.denied : this.c.refused);
      }
      this.patch(f.key, { state, message });
    }
  }
}
