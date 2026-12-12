import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { MatDialog } from '@angular/material/dialog';
import { firstValueFrom } from 'rxjs';
import { Api, ApiError } from '../../core/api';
import { Session } from '../../core/session';
import { en, fmt } from '../../core/i18n';
import { cfg } from '../../core/strings/config';
import { ConfirmData, ConfirmDialog, StateBanner } from '../../shell/ui';
import { ListFoot } from '../../shell/table/list-foot';
import { EmptyState } from '../../shell/table/empty-state';
import { FilterChip, FilterChips } from '../../shell/table/filter-chips';
import { SavedFilters } from '../../shell/table/saved-filters';
import { StatusBadge } from '../../shell/table/status-badge';
import { Saved } from '../../shell/feedback';
import { when } from '../records/common';
import { PackContentView, PackSite, PackView } from './common';
import { saf } from '../../core/strings/safety';
import type { PackNotice } from '../safety/pack-notice';
import { packContentStatus } from '../../core/strings/pack-notice'; // Run 13 R1 (FLT-09 AC4): the Unverified chip
import { PackAdopt } from './pack-adopt'; // Run 14 R1 (REF-02): Adopt newer content
import { rr } from '../../core/strings/regulated-records'; // Run 15 R1 (REC-04, REC-01)
import { blockerKindText } from '../food/food-r8-models'; // Run 15 R8 (FDA-57)

/** PLT-12 AC4: the Regulated records pack is on when the organization switch is on or any site has it in effect. */
export function regulatedOn(p: PackView): boolean {
  return p.code === 'regulated_records' && (p.organizationState === 'on' || p.sites.some((s) => s.effective));
}

export interface SwitchBody {
  scope: 'organization' | 'site';
  siteId: string | null;
  state: 'on' | 'off' | 'inherit';
  reason: string;
  /** Run 12 R1b (SAF-12): the applicability notices read and confirmed at switch-on. */
  noticeConfirmations?: { code: string; version: number }[];
}

/** Run 12 R1b (SAF-12 AC2): the notice of a 422 notice_confirmation_required or notice_version_stale refusal, or null for any other error. */
export function noticeRefusal(x: unknown): PackNotice | null {
  if (!(x instanceof ApiError) || x.status !== 422) return null;
  const b = x.body as { code?: string; notice?: PackNotice } | null;
  return (b?.code === 'notice_confirmation_required' || b?.code === 'notice_version_stale') && b.notice ? b.notice : null;
}

/**
 * Run 13 R1 (FLT-09 AC4): pack code -> the unverified line of the content version in force (the active one, else the latest by effective
 * date), for each pack whose content in force is unverified.
 */
export function unverifiedByPack(list: PackContentView[]): Record<string, string> {
  const out: Record<string, string> = {};
  for (const p of list) {
    const vs = p.versions ?? [];
    const v = vs.find((x) => x.status === 'active') ?? [...vs].sort((a, b) => (b.effectiveFrom ?? '').localeCompare(a.effectiveFrom ?? ''))[0];
    if (v?.contentStatus === 'unverified') out[p.code] = v.unverifiedReason ? fmt(packContentStatus.reason, { reason: v.unverifiedReason }) : packContentStatus.inForce;
  }
  return out;
}

/** Run 9 R7 PEN-52: one open item that blocks a pack switch-off (items at sites the caller cannot see are counted in the message only). */
export interface SwitchBlocker { kind: string; recordType: string; recordId: string; label: string; siteId: string; since: string }
interface BlockersBody {
  message: string | null; items: SwitchBlocker[]; truncated?: boolean; hiddenCount?: number;
  /** Run 15 R1 (REC-04, spec 4.2): the notice statements of group switch_off in force; absent from an older server. */
  offStatements?: (string | { code?: string; text?: string | null; counselToConfirm?: boolean })[] | null;
}

/** Run 15 R1 (REC-04): the switch-off statements of a blockers answer as lines (the pack's data; marked counsel to confirm when it says so). */
export function offStatementLines(v: Pick<BlockersBody, 'offStatements'> | null | undefined): string[] {
  const list = Array.isArray(v?.offStatements) ? v!.offStatements : [];
  return list
    .map((st) => (typeof st === 'string' ? st : st?.text ? (st.counselToConfirm ? `${st.text} (${saf.notice.counsel})` : st.text) : ''))
    .filter((t) => t.trim() !== '');
}

/** Where a blocking item opens: permits and regulated clocks have no screen of their own, so they open the work order list. */
export function blockerLink(b: SwitchBlocker): string[] {
  if (b.kind === 'open_hold') return ['/holds'];
  if (b.kind === 'pending_signature') return ['/records/pack', b.recordType, b.recordId];
  // Run 15 R8 (FDA-57): an open review task opens the task; an open regulated record (corrective action, correction) opens the record
  if (b.kind === 'open_review_task') return ['/reviews', b.recordId];
  if (b.kind === 'open_regulated_record') return ['/records/pack', b.recordType, b.recordId];
  return ['/work-orders'];
}

/** Run 15 R8 (FDA-57): a blocker's link text: the readable kind before the label for the kinds that need one, else the label alone. */
export function blockerLabel(b: SwitchBlocker): string {
  const kind = blockerKindText(b.kind);
  return kind ? `${kind}: ${b.label}` : b.label;
}

/** ref-plt-pack-switches (REF-PLT-001): organization switch and per-site overrides, each change with a reason. */
@Component({
  selector: 'ww-pack-switches',
  imports: [RouterLink, StateBanner, StatusBadge, EmptyState, PackAdopt],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/admin/settings">{{ c.nav.admin }}</a></li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead">
      <div><h1>{{ s.title }}</h1><p class="ww-sub">{{ s.intro }} @if (!canEdit) { <span class="ww-chip ww-chip--neutral">{{ readOnly }}</span> }</p></div>
      <div class="ww-actions"><a class="ww-btn" routerLink="/admin/packs/content">{{ s.content }}</a></div>
    </div>
    <ww-state [error]="actionError()" [what]="s.what" (retry)="load()" />
    @if (loadError()) {
      <ww-state [error]="loadError()" [what]="s.what" [whatData]="s.whatData" [unavailableTitle]="s.unavailableTitle" (retry)="load()" />
    } @else if (packs(); as list) {
      @if (list.length === 0) {
        <ww-empty-state [title]="s.empty" [body]="s.emptyBody" />
      }
      @for (p of list; track p.packId) {
        <section class="ww-card" [attr.aria-labelledby]="'pk-' + p.packId" [attr.data-pack]="p.code">
          <h2 [id]="'pk-' + p.packId">{{ p.name }} @if (unverified()[p.code]; as why) { <span class="ww-chip ww-chip--neutral" data-testid="pack-unverified" [title]="why">{{ cs.unverified }}</span> }</h2>
          @if (unverified()[p.code]; as why) { <p class="ww-hint">{{ why }}</p> }
          @if (regulated(p)) {
            <div class="ww-banner ww-banner--info" role="status" data-testid="regulated-notice"><span class="ww-banner-ico" aria-hidden="true">&#9432;</span>
              <div><h3>{{ s.regulatedTitle }}</h3><p>{{ s.regulatedBody }}</p><a routerLink="/admin/settings" [queryParams]="{ tab: 'policy' }">{{ s.openPolicy }}</a>
                <!-- Run 15 R1 (REC-01): the pack settings read (configuration.view, as this page) --> <a routerLink="/regulated-records/settings">{{ rrLink }}</a></div></div>
          }
          @if (blocked()?.packId === p.packId) {
            <div class="ww-banner ww-banner--error" role="alert" data-testid="switch-blockers"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
              <div><p>{{ blocked()!.message }}</p>
                @if (blocked()!.items.length) {
                  <ul>@for (b of blocked()!.items; track $index) { <li><a [routerLink]="blockerLink(b)">{{ blockerLabel(b) }}</a></li> }</ul>
                }
                @if (blocked()!.truncated) { <p class="ww-hint">More items are not listed here.</p> }</div></div>
          }
          @if (packError()?.packId === p.packId) {
            <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><p class="ww-error">{{ packError()!.message }}</p></div>
          }
          <dl class="ww-kv">
            <dt>{{ s.orgState }}</dt><dd><ww-status-badge [label]="p.organizationState === 'on' ? c.common.on : c.common.off" [tone]="p.organizationState === 'on' ? 'success' : 'neutral'" /></dd>
            <dt>{{ s.reason }}</dt><dd>{{ p.organizationReason ?? c.common.dash }}</dd>
            <dt>{{ changedLabel }}</dt><dd>{{ changed(p) }}</dd>
          </dl>
          @if (canEdit) {
            <div class="ww-actions">
              @if (p.organizationState === 'on') { <button type="button" class="ww-btn" [disabled]="busy()" (click)="switchOrg(p, 'off')">{{ s.turnOff }}</button> }
              @else { <button type="button" class="ww-btn ww-btn--primary" [disabled]="busy()" (click)="switchOrg(p, 'on')">{{ s.turnOn }}</button> }
              <!-- Run 14 R1 (REF-02): adopt newer content of a pack that is on (the preview first, then a reason) -->
              @if (isOn(p)) { <ww-pack-adopt [pack]="p" [versions]="versionsOf(p)" (adopted)="load()" /> }
            </div>
          }
          @if (p.sites.length) {
            <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table">
              <caption class="ww-sr">{{ caption(p) }}</caption>
              <thead><tr><th scope="col">{{ s.site }}</th><th scope="col">{{ s.override }}</th><th scope="col">{{ s.effective }}</th>@if (canEdit) { <th scope="col">{{ s.actions }}</th> }</tr></thead>
              <tbody>@for (st of p.sites; track st.siteId) {
                <tr><td>{{ st.siteName }}</td><td>{{ overrideText(st) }}</td>
                  <td><ww-status-badge [label]="st.effective ? s.effectiveOn : s.effectiveOff" [tone]="st.effective ? 'success' : 'neutral'" /></td>
                  @if (canEdit) {
                    <td class="ww-rowact">
                      @if (st.override !== 'on') { <button type="button" class="ww-btn ww-btn-sm" [disabled]="busy()" (click)="switchSite(p, st, 'on')">{{ s.setOn }}</button> }
                      @if (st.override !== 'off') { <button type="button" class="ww-btn ww-btn-sm" [disabled]="busy()" (click)="switchSite(p, st, 'off')">{{ s.setOff }}</button> }
                      @if (st.override) { <button type="button" class="ww-btn ww-btn-sm" [disabled]="busy()" (click)="switchSite(p, st, 'inherit')">{{ s.remove }}</button> }
                    </td>
                  }</tr>
              }</tbody>
            </table></div>
          } @else { <p class="ww-muted">{{ s.noSites }}</p> }
        </section>
      }
    } @else {
      <div class="ww-progress" aria-hidden="true"><i></i></div><div class="ww-loading" role="status">{{ loading }}</div>
    }
  `,
})
export class PackSwitchesPage implements OnInit {
  readonly c = cfg;
  readonly s = cfg.packs;
  readonly readOnly = en.common.readOnly;
  readonly changedLabel = cfg.packs.changedLabel;
  readonly rrLink = rr.settings.link;
  readonly loading = fmt(cfg.common.loadingWhat, { what: cfg.packs.what });
  readonly session = inject(Session);
  private readonly api = inject(Api);
  private readonly dialog = inject(MatDialog);
  readonly canEdit = this.session.can('configuration.edit');
  readonly packs = signal<PackView[] | null>(null);
  readonly loadError = signal<ApiError | null>(null);
  readonly actionError = signal<ApiError | null>(null);
  readonly packError = signal<{ packId: string; message: string } | null>(null);
  /** Run 9 R7 PEN-52: the switch-off refusal (preview or 409 pack_switch_blocked) shown inside the pack's section. */
  readonly blocked = signal<{ packId: string; message: string; items: SwitchBlocker[]; truncated: boolean } | null>(null);
  blockerLink = blockerLink;
  blockerLabel = blockerLabel;
  private readonly saved = inject(Saved);
  readonly busy = signal(false);
  /** Run 13 R1 (FLT-09 AC4): pack code -> the unverified line of its content in force (read from GET /packs/content; empty when unreadable). */
  readonly unverified = signal<Record<string, string>>({});
  readonly cs = packContentStatus;
  /** Run 14 R1 (REF-02): the content versions of each pack (GET /packs/content), for Adopt newer content. */
  readonly content = signal<PackContentView[]>([]);
  isOn = (p: PackView) => p.organizationState === 'on' || p.sites.some((x) => x.effective);
  versionsOf = (p: PackView) => this.content().find((x) => x.packId === p.packId)?.versions ?? [];
  regulated = regulatedOn;
  caption = (p: PackView) => fmt(cfg.packs.sitesCaption, { pack: p.name });
  changed = (p: PackView) => (p.changedAt ? fmt(cfg.packs.changed, { time: when(p.changedAt), name: p.changedByName ?? '' }) : cfg.packs.notChanged);
  overrideText = (st: PackSite) => (st.override === 'on' ? cfg.packs.overrideOn : st.override === 'off' ? cfg.packs.overrideOff : cfg.packs.overrideNone);

  ngOnInit(): void {
    void this.load();
  }

  async load(): Promise<void> {
    this.loadError.set(null);
    this.actionError.set(null);
    try {
      this.packs.set(await this.api.get<PackView[]>('/packs/switches'));
      void this.loadContentStatus();
    } catch (x) {
      this.loadError.set(x as ApiError);
    }
  }

  /** Run 13 R1 (FLT-09 AC4): the content status of each pack's content in force; a failed read shows no chip (the content screen says it). */
  private async loadContentStatus(): Promise<void> {
    try {
      const list = await this.api.get<PackContentView[]>('/packs/content');
      this.content.set(Array.isArray(list) ? list : []);
      this.unverified.set(unverifiedByPack(Array.isArray(list) ? list : []));
    } catch {
      this.content.set([]);
      this.unverified.set({});
    }
  }

  async switchOrg(p: PackView, state: 'on' | 'off'): Promise<void> {
    this.offLines = [];
    if (state === 'off' && (await this.previewBlocks(p, null))) return;
    const reason = await this.askReason(this.withOffStatements({
      title: fmt(state === 'on' ? cfg.packs.turnOnTitle : cfg.packs.turnOffTitle, { pack: p.name }),
      body: state === 'on' ? cfg.packs.turnOnBody : cfg.packs.turnOffBody,
      confirmLabel: state === 'on' ? cfg.packs.turnOn : cfg.packs.turnOff, danger: state === 'off', reasonLabel: cfg.common.reasonForChange,
    }, state));
    if (!reason) return;
    await this.send(p, { scope: 'organization', siteId: null, state, reason });
  }

  async switchSite(p: PackView, site: PackSite, state: 'on' | 'off' | 'inherit'): Promise<void> {
    this.offLines = [];
    if (state === 'off' && (await this.previewBlocks(p, site.siteId))) return;
    const label = state === 'on' ? cfg.packs.setOn : state === 'off' ? cfg.packs.setOff : cfg.packs.remove;
    const reason = await this.askReason(this.withOffStatements({
      title: fmt(cfg.packs.siteTitle, { pack: p.name, site: site.siteName }), body: state === 'inherit' ? cfg.packs.removeBody : cfg.packs.siteBody,
      confirmLabel: label, reasonLabel: cfg.common.reasonForChange,
    }, state));
    if (!reason) return;
    await this.send(p, { scope: 'site', siteId: site.siteId, state, reason });
  }

  /**
   * PEN-52: asks GET /packs/{id}/switch-blockers before the reason dialog; true (and the refusal shown) when open items block the switch-off.
   * A failed preview does not stop the change: the switch itself refuses with 409 pack_switch_blocked, which is shown the same way.
   */
  private async previewBlocks(p: PackView, siteId: string | null): Promise<boolean> {
    this.blocked.set(null);
    this.packError.set(null);
    this.busy.set(true);
    try {
      const v = await this.api.get<BlockersBody>(`/packs/${p.packId}/switch-blockers`, siteId ? { siteId } : undefined);
      this.offLines = offStatementLines(v);
      return this.showBlocked(p, v);
    } catch {
      return false;
    } finally {
      this.busy.set(false);
    }
  }

  private showBlocked(p: PackView, v: BlockersBody | null | undefined): boolean {
    const items = Array.isArray(v?.items) ? v!.items : [];
    if (!v || (!v.message && !items.length && !(v.hiddenCount ?? 0))) return false;
    this.blocked.set({ packId: p.packId, message: v.message || `Cannot switch off ${p.name}. Close or reassign the open items first.`, items, truncated: !!v.truncated });
    return true;
  }

  /** Run 15 R1 (REC-04): the switch-off statements of the last preview, shown in the reason dialog before its confirm button. */
  private offLines: string[] = [];

  private withOffStatements(data: ConfirmData, state: string): ConfirmData {
    if (state !== 'off' || !this.offLines.length) return data;
    return { ...data, body: `${data.body} ${rr.switchOff.statements}`, records: [...(data.records ?? []), ...this.offLines] };
  }

  /** A reason is required for each change; a cancelled or empty reason sends nothing. */
  /** SAF-12: the notice dialog (body, statements marked counsel to confirm, version and date); true when the administrator confirms reading it. */
  private async readNotice(n: PackNotice): Promise<boolean> {
    const data: ConfirmData = {
      title: fmt(saf.switchDialog.title, { pack: n.packName }),
      body: [saf.switchDialog.intro, n.body ?? '', fmt(saf.switchDialog.version, { version: String(n.version), date: n.effectiveFrom }),
        fmt(saf.notice.reference, { citation: n.citation })].filter((t) => t).join(' '),
      records: n.statements.map((st) => (st.counselToConfirm ? `${st.text} (${saf.notice.counsel})` : st.text)),
      confirmLabel: saf.switchDialog.confirm,
    };
    const r = await firstValueFrom(this.dialog.open(ConfirmDialog, { data, width: '560px' }).afterClosed());
    return r === true || (typeof r === 'string' && r.length > 0);
  }

  private async askReason(data: ConfirmData): Promise<string | null> {
    const r = await firstValueFrom(this.dialog.open(ConfirmDialog, { data, width: '520px' }).afterClosed());
    return typeof r === 'string' && r.trim() ? r.trim() : null;
  }

  private async send(p: PackView, body: SwitchBody): Promise<void> {
    this.busy.set(true);
    this.packError.set(null);
    this.blocked.set(null);
    this.actionError.set(null);
    try {
      await this.api.post(`/packs/${p.packId}/switch`, body);
      this.saved.saved(cfg.packs.switched);
      this.packs.set(await this.api.get<PackView[]>('/packs/switches'));
    } catch (x) {
      // Run 12 R1b (SAF-12 AC1, AC2): a pack with an applicability notice in force is turned on only with the notice read and confirmed
      const notice = noticeRefusal(x);
      // Run 12 R1 review item 3: confirmations accumulate across refusals (one per notice code); a code refused again after its confirmation
      // stops the retry and shows the refusal (no loop)
      const sent = body.noticeConfirmations ?? [];
      if (notice && !sent.some((c) => c.code === notice.code)) {
        this.busy.set(false);
        if (await this.readNotice(notice)) await this.send(p, { ...body, noticeConfirmations: [...sent, { code: notice.code, version: notice.version }] });
        return;
      }
      const b = x instanceof ApiError && x.status === 409 ? (x.body as BlockersBody & { code?: string } | null) : null;
      if (b?.code === 'pack_switch_blocked' && this.showBlocked(p, b)) return;
      if (x instanceof ApiError && x.kind === 'validation') {
        const errs = x.fieldErrors();
        this.packError.set({ packId: p.packId, message: errs['reason'] ?? Object.values(errs)[0] ?? x.problem?.detail ?? x.message });
      } else this.actionError.set(x as ApiError);
    } finally {
      this.busy.set(false);
    }
  }
}

/** ref-plt-pack-content (REF-PLT-002): content versions and flag definitions per pack, read only. */
@Component({
  selector: 'ww-pack-content',
  imports: [FormsModule, RouterLink, StateBanner, StatusBadge, ListFoot, EmptyState, FilterChips, SavedFilters],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/admin/settings">{{ c.nav.admin }}</a></li><li><a routerLink="/admin/packs">{{ c.packs.title }}</a></li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1>{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div></div>
    @if (error()) {
      <ww-state [error]="error()" [what]="s.what" [whatData]="s.whatData" [unavailableTitle]="s.unavailableTitle" (retry)="load()" />
    } @else if (all(); as list) {
      <form class="ww-filters" role="search" [attr.aria-label]="s.filter">
        <div class="ww-field"><label for="pk">{{ s.filter }}</label>
          <select class="ww-select" id="pk" name="pk" [ngModel]="pack()" (ngModelChange)="pack.set($event)"><option value="">{{ s.allPacks }}</option>
            @for (p of list; track p.packId) { <option [value]="p.packId">{{ p.name }}</option> }</select></div>
        <ww-saved-filters listId="pack-content" [current]="{ pack: pack() }" (apply)="pack.set($event['pack'] ?? '')" />
      </form>
      <ww-filter-chips [chips]="chips()" (remove)="pack.set('')" (clearAll)="pack.set('')" />
      @if (list.length === 0) { <ww-empty-state [title]="s.empty" /> }
      @for (p of shown(); track p.packId) {
        <section class="ww-card" [attr.aria-labelledby]="'pc-' + p.packId" [attr.data-pack]="p.code">
          <h2 [id]="'pc-' + p.packId">{{ p.name }}</h2>
          <p>{{ p.installedVersion !== null && p.installedVersion !== undefined ? installed(p) : s.notInstalled }}
            <ww-status-badge [label]="p.activeForOrganization ? s.activeOrg : s.notActiveOrg" [tone]="p.activeForOrganization ? 'success' : 'neutral'" /></p>
          @if (p.versions.length === 0 && !(p.ruleSets ?? []).length) {
            <div class="ww-empty"><h3>{{ s.noContent }}</h3><p>{{ s.noContentBody }}</p></div>
          } @else if (p.versions.length) {
            <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table">
              <caption class="ww-sr">{{ vcap(p.name) }}</caption>
              <thead><tr><th scope="col">{{ s.version }}</th><th scope="col">{{ s.citation }}</th><th scope="col">{{ s.effective }}</th><th scope="col">{{ s.released }}</th><th scope="col">{{ s.status }}</th><th scope="col">{{ s.contents }}</th><th scope="col">{{ sf.hash }}</th><th scope="col">{{ sf.keyId }}</th></tr></thead>
              <tbody>@for (v of p.versions; track v.id) {
                <tr><td>{{ v.version }}</td><td>{{ v.sourceCitation ?? c.common.dash }}</td><td>{{ effective(v.effectiveFrom, v.effectiveTo) }}</td><td>{{ v.releasedOn ?? c.common.dash }}</td>
                  <td><ww-status-badge [label]="v.status" [tone]="v.status === 'active' ? 'success' : 'info'" />
                    @if (v.contentStatus === 'unverified') { <span class="ww-chip ww-chip--neutral" data-testid="version-unverified">{{ cs.unverified }}</span>
                      @if (v.unverifiedReason) { <span class="ww-hint">{{ v.unverifiedReason }}</span> } }</td><td>{{ v.contentsSummary ?? c.common.dash }}</td><td>{{ v.hashPrefix ?? c.common.dash }}</td><td>{{ v.signedKeyId ?? c.common.dash }}</td></tr>
              }</tbody>
            </table></div>
          }
          <!-- R6d PLT-37 AC7 loaded rule data start -->
          @if ((p.ruleSets ?? []).length) {
            <h3>{{ s.ruleSets }}</h3>
            @for (rs of p.ruleSets ?? []; track rs.name + rs.version) {
              <div class="ww-tablewrap ww-tablewrap--scroll" [attr.data-ruleset]="rs.name"><table class="ww-table">
                <caption>{{ rsHead(rs.name, rs.version) }} &middot; {{ rs.sourceCitation ?? c.common.dash }} &middot; {{ effective(rs.effectiveFrom, rs.effectiveTo) }}</caption>
                <thead><tr><th scope="col">{{ s.key }}</th><th scope="col">{{ s.value }}</th><th scope="col">{{ s.unit }}</th><th scope="col">{{ s.citation }}</th><th scope="col">{{ s.effective }}</th></tr></thead>
                <tbody>@for (v of rs.values; track v.key + v.effectiveFrom) {
                  <tr><td>{{ v.key }}</td><td>{{ v.value }}</td><td>{{ v.unit ?? c.common.dash }}</td><td>{{ v.citation ?? c.common.dash }}</td><td>{{ effective(v.effectiveFrom, v.effectiveTo) }}</td></tr>
                }</tbody>
              </table></div>
            }
          }
          <!-- R6d PLT-37 AC7 loaded rule data end -->
          @if (p.flags.length) {
            <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table">
              <caption>{{ fcap(p.name) }}</caption>
              <thead><tr><th scope="col">{{ s.flag }}</th><th scope="col">{{ s.meaning }}</th><th scope="col">{{ s.citation }}</th></tr></thead>
              <tbody>@for (f of p.flags; track f.code) { <tr><td>{{ f.name }}</td><td>{{ f.meaning }}</td><td>{{ f.sourceCitation ?? c.common.dash }}</td></tr> }</tbody>
            </table></div>
          }
        </section>
      }
      @if (list.length) { <ww-list-foot [shown]="shown().length" [total]="list.length" [noun]="u.nouns['packs']" [filtered]="!!pack()" [showZone]="false" /> }
    } @else {
      <div class="ww-progress" aria-hidden="true"><i></i></div><div class="ww-loading" role="status">{{ loading }}</div>
    }
  `,
})
export class PackContentPage implements OnInit {
  readonly c = cfg;
  readonly s = cfg.content;
  readonly sf = saf.content;
  readonly cs = packContentStatus; // Run 13 R1 (FLT-09 AC4)
  readonly loading = fmt(cfg.common.loadingWhat, { what: cfg.content.what });
  private readonly api = inject(Api);
  readonly all = signal<PackContentView[] | null>(null);
  readonly error = signal<ApiError | null>(null);
  readonly pack = signal('');
  readonly shown = computed(() => (this.all() ?? []).filter((p) => !this.pack() || p.packId === this.pack()));
  readonly u = cfg.ux;
  readonly chips = computed<FilterChip[]>(() => {
    const p = (this.all() ?? []).find((x) => x.packId === this.pack());
    return p ? [{ key: 'pack', label: fmt(cfg.ux.chip, { label: cfg.content.filter, value: p.name }) }] : [];
  });
  installed = (p: PackContentView) => fmt(cfg.content.installed, { v: p.installedVersion });
  vcap = (name: string) => fmt(cfg.content.versionsCaption, { pack: name });
  fcap = (name: string) => fmt(cfg.content.flagsCaption, { pack: name });
  rsHead = (set: string, v: number) => fmt(cfg.content.ruleSetHead, { set, v }); // R6d PLT-37 AC7
  effective = (from: string | null, to: string | null) =>
    !from ? cfg.common.dash : to ? fmt(cfg.content.effectiveRange, { from, to }) : fmt(cfg.content.effectiveFrom, { from });

  ngOnInit(): void {
    void this.load();
  }

  async load(): Promise<void> {
    this.error.set(null);
    try {
      this.all.set(await this.api.get<PackContentView[]>('/packs/content'));
    } catch (x) {
      this.error.set(x as ApiError);
    }
  }
}
