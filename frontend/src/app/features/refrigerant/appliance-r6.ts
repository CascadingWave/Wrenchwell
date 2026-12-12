import { ChangeDetectionStrategy, Component, computed, effect, inject, input, signal, untracked } from '@angular/core';
import { RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { refR6 } from '../../core/strings/refrigerant';
import { DirtyTracker } from '../../shell/dirty';
import { uuidv7 } from '../assets/models';
import { WoDialog } from '../work-orders/dialog';
import { itemsOf } from './refrigerant-models';

/**
 * Run 14 R6 (REF-62, REF-64, REF-66; spec R6 sections 3, 4.5, 9): the appliance's retention panel (its own stamp from the retention read, or
 * "no end date"), the pressure class panel ("not loaded" while the content lists no class) and the appliance packet button with its request
 * dialog (POST /exports kind record_packet, packet kind appliance; the server decides the rights: records.export, reports.export and
 * refrigerant.export, F1340/F1453). Shown on the asset screen for an asset of a class whose pack_config declares appliance_file. Nothing here
 * computes a date: the server's stamp is shown as stored.
 */

interface StampRow { recordTypeCode: string; recordId: string; retainUntil: string; status: string }

@Component({
  selector: 'ww-ref-retention-panel',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <section class="ww-card" data-testid="ref-retention-panel" aria-labelledby="ref-ret-h"><h2 id="ref-ret-h">{{ s.title }}</h2>
      <p class="ww-hint">{{ s.intro }}</p>
      @if (hidden()) { <p>{{ s.hidden }}</p> }
      @else if (loaded()) {
        @if (own(); as st) { <p>{{ until(st) }}</p><p class="ww-hint">{{ statusText(st) }}</p> } @else { <p>{{ s.noEnd }}</p> }
      } @else { <div class="ww-loading" role="status">{{ s.loading }}</div> }
    </section>
  `,
})
export class ApplianceRetentionPanel {
  readonly s = refR6.retention;
  readonly assetId = input.required<string>();
  private readonly api = inject(Api);
  readonly rows = signal<StampRow[]>([]);
  readonly loaded = signal(false);
  readonly hidden = signal(false);
  readonly own = computed(() => this.rows().find((r) => r.recordId === this.assetId()) ?? null);
  until = (st: StampRow) => fmt(this.s.until, { date: st.retainUntil });
  statusText = (st: StampRow) => fmt(this.s.status, { status: st.status.replace(/_/g, ' ') });

  constructor() {
    effect(() => {
      const id = this.assetId();
      untracked(() => void this.load(id));
    });
  }

  private async load(id: string): Promise<void> {
    this.loaded.set(false);
    this.hidden.set(false);
    try {
      this.rows.set(itemsOf<StampRow>(await this.api.get('/records/stamps', { assetId: id, recordType: 'asset', pageSize: 50 })));
    } catch (x) {
      // a person without records.view reads nothing here (403); any other failure shows "no end date" from nothing read, so say it is hidden
      if ((x as ApiError)?.status) this.hidden.set(true);
      this.rows.set([]);
    } finally { this.loaded.set(true); }
  }
}

@Component({
  selector: 'ww-ref-pressure-panel',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <section class="ww-card" data-testid="ref-pressure-panel" aria-labelledby="ref-pc-h"><h2 id="ref-pc-h">{{ s.title }}</h2>
      @if (classes().length) { <ul>@for (c of classes(); track c.code) { <li>{{ c.label ?? c.name ?? c.code }}</li> }</ul> }
      @else { <p>{{ s.notLoaded }}</p><p class="ww-hint">{{ s.hint }}</p> }
    </section>
  `,
})
export class AppliancePressurePanel {
  readonly s = refR6.pressure;
  /** The asset's live pack flags; a flag of an exclusive group (content key exclusive_group) is a class of the group. */
  readonly flags = input<{ code: string; label?: string | null; name?: string | null; exclusiveGroup?: string | null }[]>([]);
  readonly classes = computed(() => this.flags().filter((f) => !!f.exclusiveGroup));
}

@Component({
  selector: 'ww-ref-appliance-packet',
  imports: [WoDialog, RouterLink],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <button type="button" class="ww-btn" (click)="openDialog()">{{ s.button }}</button>
    @if (done()) { <p class="ww-hint" role="status">{{ s.requested }} <a routerLink="/reports/packets">{{ s.open }}</a></p> }
    @if (open()) {
      <ww-wo-dialog [heading]="s.title" [intro]="s.cover" (dismissed)="close()">
        <form data-ww-form="ref-r6-packet" class="ww-form" (submit)="$event.preventDefault(); request()" novalidate>
          @if (err()) { <div class="ww-banner ww-banner--error" role="alert"><p>{{ err() }}</p></div> }
          <dl class="ww-kv"><dt>{{ s.kind }}</dt><dd>{{ s.kindName }}</dd></dl>
          <fieldset class="ww-fieldset"><legend>{{ s.formats }}</legend>
            <div class="ww-check"><input type="checkbox" id="ref-pk-read" [checked]="readable()" (change)="readable.set($any($event.target).checked)" /><label for="ref-pk-read">{{ s.readable }}</label></div>
            <div class="ww-check"><input type="checkbox" id="ref-pk-elec" [checked]="electronic()" (change)="electronic.set($any($event.target).checked)" /><label for="ref-pk-elec">{{ s.electronic }}</label></div>
          </fieldset>
          <div class="ww-dialog-actions"><button type="button" class="ww-btn" (click)="close()">{{ s.cancel }}</button>
            <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ s.request }}</button></div>
        </form>
      </ww-wo-dialog>
    }
  `,
})
export class AppliancePacketButton {
  readonly s = refR6.packet;
  readonly assetId = input.required<string>();
  private readonly api = inject(Api);
  private readonly dirty = inject(DirtyTracker);
  readonly session = inject(Session);
  readonly open = signal(false);
  readonly done = signal(false);
  readonly readable = signal(true);
  readonly electronic = signal(true);
  readonly busy = signal(false);
  readonly err = signal('');
  private op: string | null = null;

  openDialog(): void { this.err.set(''); this.done.set(false); this.open.set(true); }

  close(): void { this.dirty.clear('ref-r6-packet'); this.open.set(false); }

  async request(): Promise<void> {
    const formats = [...(this.readable() ? ['readable'] : []), ...(this.electronic() ? ['electronic'] : [])];
    if (!formats.length) { this.err.set(this.s.formatRequired); return; }
    this.busy.set(true);
    this.op ??= uuidv7();
    try {
      await this.api.post('/exports', { kind: 'record_packet', entityType: 'appliance', packetKind: 'appliance', entityId: this.assetId(), formats, deliveredTo: null, cover: true },
        { 'X-Client-Operation-Id': this.op });
      this.op = null;
      this.dirty.clear('ref-r6-packet'); // F1448: a stored request leaves no leave guard
      this.open.set(false);
      this.done.set(true);
    } catch (x) {
      this.err.set((x as ApiError)?.problem?.detail ?? (x as Error)?.message ?? '');
    } finally { this.busy.set(false); }
  }
}
