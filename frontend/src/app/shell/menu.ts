import { ChangeDetectionStrategy, Component, DestroyRef, Injectable, OnInit, computed, effect, inject, input, output, signal, untracked } from '@angular/core';
import { NgTemplateOutlet } from '@angular/common';
import { NavigationEnd, Router, RouterLink } from '@angular/router';
import { filter } from 'rxjs';
import { Api } from '../core/api';
import { en, fmt } from '../core/i18n';
import { Session } from '../core/session';
import { ast } from '../core/strings/assets';
import { cfg } from '../core/strings/config';
import { idnNav } from '../core/strings/identity-nav';
import { impNav } from '../core/strings/imports-nav';
import { lbl } from '../core/strings/labels';
import { loc } from '../core/strings/locations';
import { ntf } from '../core/strings/notifications';
import { shl } from '../core/strings/shell';
import { wo } from '../core/strings/work-orders';
import { rqNav } from '../core/strings/requests-nav';
import { ReportsAccess, reportsGroupShown, reportsItemShown } from '../core/reports-access';
import { Icon, IconName } from './icons';
import { Preferences } from './preferences';
import { Toast } from './toast';

export interface MenuItem {
  label: string;
  route: string;
  icon: IconName;
  /** Permission key the route guard asks for; '' = every signed-in person. */
  permission: string;
  /** Active only on this exact route (a list whose children have their own menu items). */
  exact?: boolean;
  /** Run 6 R2b (K309): other routes (and their children) this item is highlighted for; additive, items without it behave as before. */
  also?: string[];
  /** Run 7 CO-R7-16 (D2): additionally one of these keys (the API's own rule); additive, items without it behave as before. */
  anyOf?: string[];
  /** Run 14 R1 (F1313): shown only where this pack is on for the person (ActivePacks); additive, items without it behave as before. */
  packCode?: string;
}

/** The board verbs (PlanningBoard.BoardVerbs): the board and the backlog API refuse scheduling.view alone. */
export const BOARD_VERBS = ['create', 'edit', 'approve', 'suspend', 'administer', 'move', 'freeze', 'availability', 'generate', 'export'].map((v) => 'scheduling.' + v);

/** Whether the person may see the item (its permission and, when set, one of anyOf). */
export const itemAllowed = (i: MenuItem, can: Set<string>, packs?: Set<string>) =>
  (i.permission === '' || can.has(i.permission)) && (!i.anyOf || i.anyOf.some((p) => can.has(p))) && (!i.packCode || !!packs?.has(i.packCode));

/**
 * Run 14 R1 (F1313): the codes of the packs on for the person (GET /packs/active of the chosen site, else of each of their sites). Asked only
 * when a menu item the person may see names a pack; a failed answer counts as no pack on (the item stays hidden, nothing throws).
 */
@Injectable({ providedIn: 'root' })
export class ActivePacks {
  private readonly api = inject(Api);
  readonly codes = signal(new Set<string>());
  private key = '';

  load(user: string, siteIds: string[]): void {
    const key = user + siteIds.join();
    if (key === this.key) return;
    this.key = key;
    void Promise.all(siteIds.map((siteId) => this.api.get<{ items?: string[] }>('/packs/active', { siteId }).then((v) => v?.items ?? [], () => []))).then(
      (l) => key === this.key && this.codes.set(new Set(l.flat())),
    );
  }
}

export interface MenuGroup {
  id: 'requests' | 'work_orders' | 'assets' | 'scheduling' | 'parts' | 'reports' | 'admin';
  label: string;
  icon: IconName;
  tile: 't1' | 't2' | 't3' | 't4' | 't5' | 't6';
  items: MenuItem[];
}

/**
 * The one menu definition of the staff app (UX1; UI Standard v2 rule 9.1): module, tile, label, line icon, route and
 * permission. Every Run 1 link keeps its label and route; the Records links sit under Admin (scr-shell-usability).
 * Modules of later runs are not drawn until they are built; a later run adds its group and items here.
 */
export const MENU: MenuGroup[] = [
  // Run 3 R2a: Requests (tile t1, UI Standard 9.1 order: Requests t1, Work orders t2, Assets t3). The public link settings
  // need requests.administer (the API's permission for reading them too). Labels avoid Cancel, Hold, Delete and Save.
  {
    id: 'requests', label: en.nav.requests, icon: 'inbox', tile: 't1',
    items: [
      // R2b: the queue (scr-wrq-queue; a person without requests.triage sees only their own requests there)
      { label: rqNav.requests, route: '/requests', icon: 'inbox', permission: 'requests.view', exact: true },
      { label: rqNav.add, route: '/requests/new', icon: 'plus', permission: 'requests.create' },
      { label: rqNav.mine, route: '/requests/mine', icon: 'inbox', permission: 'requests.view' },
      { label: rqNav.intake, route: '/settings/requests/intake', icon: 'gear', permission: 'requests.administer' },
      // R2b: categories are read by reviewers (requests.triage) and changed by administrators; routing is administrators only
      { label: rqNav.categories, route: '/admin/requests/categories', icon: 'tag', permission: 'requests.triage' },
      { label: rqNav.routing, route: '/admin/requests/routing', icon: 'swap', permission: 'requests.administer' },
    ],
  },
  // Run 3 R1a: Work orders (tile t2, UI Standard 9.1 order: Requests t1, Work orders t2, Assets t3)
  {
    id: 'work_orders', label: en.nav.workOrders, icon: 'wrench', tile: 't2',
    items: [
      { label: wo.nav.workOrders, route: '/work-orders', icon: 'wrench', permission: 'work_orders.view' },
      // Run 3 R4b MOB-26 (scr-wom-my-work): the one eager string of the round, inline so no string module grows
      { label: 'My work', route: '/work/my', icon: 'check', permission: 'work_orders.view' },
      // Run 4 R8 (K151, R-J7): the one inline item of the round, in the Work orders group (no string module grows)
      { label: 'Projects', route: '/projects', icon: 'chart', permission: 'projects.view' },
      // Run 9 R1 (PEN-10): the review queue (lazy parent 'reviews'; an inline literal for the bundle budget)
      { label: 'Review tasks', route: '/reviews', icon: 'check', permission: 'reviews.view' },
      // Run 12 R1b (F536): the one Safety menu literal (lazy parent 'safety'; no string module grows the initial bundle)
      { label: 'Safety', route: '/safety/procedures', icon: 'check', permission: 'documents.view', also: ['/safety'] },
      // Run 12 R2d (F536): the one Permits menu literal (lazy parent 'permits'; no string module grows the initial bundle)
      { label: 'Permits', route: '/permits', icon: 'doc', permission: 'work_orders.view' },
    ],
  },
  {
    id: 'assets', label: en.nav.assets, icon: 'box', tile: 't3',
    items: [
      { label: ast.nav.assets, route: '/assets', icon: 'box', permission: 'assets.view', exact: true },
      { label: loc.nav.locations, route: '/locations', icon: 'pin', permission: 'locations.view' },
      { label: loc.nav.classes, route: '/assets/classes', icon: 'tag', permission: 'asset_classes.view' },
      { label: ast.nav.transfers, route: '/assets/transfers', icon: 'swap', permission: 'transfers.view' },
      // Run 4 R1c: inline, so the custody string table (core/strings/custody, about 7 kB) stays in its lazy chunks (the initial bundle budget)
      { label: 'Custody', route: '/assets/custody', icon: 'swap', permission: 'custody.view' },
      { label: ast.nav.dataQuality, route: '/assets/data-quality', icon: 'check', permission: 'data_quality.view' },
      { label: lbl.nav.labels, route: '/assets/labels', icon: 'label', permission: 'labels.view' },
      { label: lbl.nav.scan, route: '/assets/scan', icon: 'scan', permission: 'assets.view' },
      { label: impNav.imports, route: '/imports', icon: 'upload', permission: 'imports.view' },
      // Run 13 R1 (FLT-08, FLT-12): the one Fleet menu literal (lazy parent 'fleet'; Vehicles and Applicability notice in the Fleet sub-nav; budget)
      { label: 'Fleet', route: '/fleet', icon: 'box', permission: 'fleet.view' },
      // Run 14 R1 (REF-01, F1313): the one Refrigerant menu literal (lazy parent 'refrigerant'), shown only where the pack is on (budget)
      { label: 'Refrigerant', route: '/refrigerant', icon: 'box', permission: 'refrigerant.view', packCode: 'hvac_refrigerant' },
      // Run 13b R1 (HCF-06-AC3, F1520): the one Healthcare menu literal (lazy parent 'healthcare'), shown only where the pack is on (budget)
      { label: 'Healthcare', route: '/healthcare', icon: 'box', permission: 'pack_records.view', packCode: 'healthcare' },
      // Run 15 R5 (FDA-01, F1615): the one Food menu literal (lazy parent 'food'), shown only where the pack is on (budget)
      { label: 'Food', route: '/food', icon: 'box', permission: 'pack_records.view', packCode: 'food' },
    ],
  },
  // Run 4 R1c: Scheduling (tile t4, after Assets; ui-spec 13). Inline literals: the initial bundle is at its budget.
  {
    id: 'scheduling', label: 'Scheduling', icon: 'cal', tile: 't4',
    items: [
      { label: 'PM schedules', route: '/scheduling/pm', icon: 'wrench', permission: 'scheduling.view' },
      { label: 'PM changes', route: '/scheduling/pm/changes', icon: 'check', permission: 'scheduling.view' },
      { label: 'Look-ahead', route: '/scheduling/pm/lookahead', icon: 'cal', permission: 'scheduling.view' },
      { label: 'Compliance', route: '/scheduling/pm/compliance', icon: 'chart', permission: 'scheduling.view' },
      { label: 'Inspections', route: '/scheduling/inspections', icon: 'shield', permission: 'scheduling.view' },
      { label: 'Calendar exceptions', route: '/planning/calendar-exclusions', icon: 'cal', permission: 'scheduling.view' },
      { label: 'Site time zone', route: '/scheduling/time-zone', icon: 'clock', permission: 'scheduling.view' },
      // Run 4 R6a (K107; Planning spec 9): the board, availability and the frozen week (lazy routes; inline literals for the bundle budget)
      { label: 'Schedule board', route: '/scheduling/board', icon: 'cal', permission: 'scheduling.view', anyOf: BOARD_VERBS },
      { label: 'Availability', route: '/scheduling/availability', icon: 'users', permission: 'scheduling.availability' },
      { label: 'Frozen week', route: '/scheduling/freeze', icon: 'lock', permission: 'scheduling.view' },
      // Run 4 R6b (K118): backlog, print and My day (the Run 3 /work/my page extended); inline literals for the bundle budget
      { label: 'Backlog', route: '/scheduling/backlog', icon: 'inbox', permission: 'scheduling.view', anyOf: BOARD_VERBS },
      { label: 'Print', route: '/scheduling/print', icon: 'doc', permission: 'scheduling.view' },
      { label: 'My day', route: '/scheduling/my-day', icon: 'check', permission: 'scheduling.view' }, // K130: own route (lazy redirect to /work/my) so menu routes stay unique
    ],
  },
  // Run 5 R1b (Addendum D28; r1_design.md section 10): Parts (tile t5, UI Standard 9.1 order). The closed MenuGroup.id union is widened on
  // purpose. Inline literals (the initial bundle is at its budget); later rounds add Counts, Calibration, Vendors, Requisitions, Purchase
  // orders, Receiving and Parts to review when their screens exist (no links to unbuilt screens).
  {
    id: 'parts', label: 'Parts', icon: 'box', tile: 't5',
    items: [
      { label: 'Parts', route: '/parts', icon: 'box', permission: 'inventory.view', exact: true },
      { label: 'Storerooms', route: '/parts/storerooms', icon: 'building', permission: 'inventory.view' },
      { label: 'Stock', route: '/parts/stock/ledger', icon: 'chart', permission: 'inventory.view' },
      { label: 'Reorder', route: '/parts/stock/reorder', icon: 'chart', permission: 'inventory.view' }, // Run 5 R3b (INV-20)
      { label: 'Parts to review', route: '/parts/review', icon: 'check', permission: 'inventory.edit' }, // Run 5 R2b (INV-17)
      { label: 'Counts', route: '/parts/counts', icon: 'check', permission: 'inventory.view' }, // Run 5 R4b (INV-28)
      { label: 'Calibration', route: '/parts/calibration', icon: 'gear', permission: 'inventory.view' }, // Run 5 R4b (INV-30)
      // Run 5 R3b purchasing (INV-22, INV-23, INV-24): the lazy parent 'purchasing'
      { label: 'Vendors', route: '/purchasing/vendors', icon: 'users', permission: 'purchasing.view' },
      { label: 'Requisitions', route: '/purchasing/requisitions', icon: 'doc', permission: 'purchasing.view' },
      { label: 'Purchase orders', route: '/purchasing/orders', icon: 'tag', permission: 'purchasing.view' },
      { label: 'Receiving', route: '/purchasing/receiving', icon: 'inbox', permission: 'purchasing.view' },
      { label: 'Vendor invoices', route: '/purchasing/invoices', icon: 'doc', permission: 'purchasing.view' }, // Run 16 R2 (INV-25d, F1810)
    ],
  },
  // Run 6 R1b (K293; R 20, D23, C-06): Reports (tile t6, after Parts and before Admin; the closed MenuGroup.id union is widened on purpose).
  // R1 lists only the built screens; the group shows only when the SERVER's decision GET /reports/access says catalog (A11). Inline literals.
  {
    id: 'reports', label: en.nav.reports, icon: 'chart', tile: 't6',
    items: [
      // Run 6 R3b (K321): the shell order of the screen design; the operations page highlights Dashboards, KPI alerts highlight Targets (C-06)
      { label: 'Dashboards', route: '/reports/dashboards', icon: 'chart', permission: 'reports.view', also: ['/reports/operations', '/reports/exec-summary'] },
      { label: 'Report catalog', route: '/reports/catalog', icon: 'doc', permission: 'reports.view' },
      { label: 'Report builder', route: '/reports/builder', icon: 'sliders', permission: 'reports.create' },
      { label: 'Saved reports', route: '/reports/saved', icon: 'bookmark', permission: 'reports.view' },
      { label: 'KPI library', route: '/reports/kpi', icon: 'chart', permission: 'reports.view' },
      // Run 6 R2b (K309): budgets have no item of their own; the screen design highlights Targets for /reports/budgets
      { label: 'Targets', route: '/reports/kpi/targets', icon: 'check', permission: 'reports.view', also: ['/reports/budgets', '/reports/alerts'] },
      // Run 6 R2b (D23, catalog decision): the reports group keeps the labels although Assets and Scheduling have items of the same name
      // Run 6 R4b (K331): Schedules, Audit packets and API and webhooks in the shell order; the webhooks page highlights API and webhooks
      { label: 'Schedules', route: '/reports/schedules', icon: 'clock', permission: 'reports.view' },
      { label: 'Data quality', route: '/reports/data-quality', icon: 'check', permission: 'reports.view' },
      { label: 'Compliance', route: '/reports/compliance', icon: 'shield', permission: 'reports.view' },
      { label: 'Audit packets', route: '/reports/packets', icon: 'archive', permission: 'records.export' },
      { label: 'API and webhooks', route: '/reports/api', icon: 'key', permission: 'reports.view', also: ['/reports/webhooks'] },
      { label: 'Imports and exports', route: '/reports/imports-exports', icon: 'upload', permission: 'reports.view' },
    ],
  },
  {
    id: 'admin', label: en.nav.admin, icon: 'shield', tile: 't1',
    items: [
      { label: en.nav.users, route: '/admin/users', icon: 'users', permission: 'users.view' },
      { label: en.nav.roles, route: '/admin/roles', icon: 'key', permission: 'roles.view' },
      { label: idnNav.teams, route: '/admin/teams', icon: 'users', permission: 'teams.view' },
      { label: idnNav.qualificationTypes, route: '/admin/qualification-types', icon: 'bookmark', permission: 'qualifications.view' },
      { label: idnNav.serviceAccounts, route: '/admin/service-accounts', icon: 'key', permission: 'service_accounts.view' },
      { label: idnNav.delegations, route: '/admin/delegations', icon: 'swap', permission: '' },
      { label: cfg.nav.sites, route: '/admin/sites', icon: 'sites', permission: 'sites.view' },
      { label: cfg.nav.settings, route: '/admin/settings', icon: 'gear', permission: 'organization.view' },
      { label: cfg.nav.configChanges, route: '/admin/config-changes', icon: 'doc', permission: 'configuration.view' },
      { label: ntf.nav.delivery, route: '/admin/notifications/delivery', icon: 'bell', permission: 'notifications.view' },
      { label: ntf.nav.jobs, route: '/admin/jobs', icon: 'clock', permission: 'organization.view' },
      { label: en.recNav.auditTrail, route: '/audit/events', icon: 'audit', permission: 'audit.view' },
      { label: en.recNav.security, route: '/audit/security', icon: 'shield', permission: 'audit.view' },
      { label: en.recNav.chain, route: '/audit/chain', icon: 'lock', permission: 'audit.view' },
      { label: en.recNav.retention, route: '/records/retention', icon: 'archive', permission: 'records.view' },
      { label: en.recNav.status, route: '/records/status', icon: 'clock', permission: 'records.view' },
      { label: en.recNav.holds, route: '/records/holds', icon: 'lock', permission: 'records.view' },
      { label: en.recNav.purge, route: '/records/purge', icon: 'trash', permission: 'records.view' },
      { label: en.recNav.exports, route: '/records/exports', icon: 'archive', permission: 'records.export' },
      // Run 9 R2 (PEN-13, PEN-15-AC4): inline items for the new lazy screens (inline literals for the bundle budget)
      { label: 'Pack records', route: '/records/pack', icon: 'doc', permission: 'pack_records.view' },
      { label: 'Retention acknowledgments', route: '/admin/records/acknowledgments', icon: 'check', permission: 'records.view' },
      // Run 9 R3 (spec 6): inline items for the new lazy screens, each with its route guard's permission (inline literals for the bundle budget)
      { label: 'Signature slots', route: '/admin/signing/slots', icon: 'doc', permission: 'pack_records.view' },
      { label: 'Step-up settings', route: '/admin/signing/step-up', icon: 'lock', permission: 'pack_records.administer' },
      { label: 'Sign-only accounts', route: '/admin/people/sign-only', icon: 'users', permission: 'users.view' },
      { label: 'Certifications', route: '/records/certifications', icon: 'check', permission: 'pack_records.view' },
      // Run 9 R4 (spec 6): inline items for the new lazy screens, each with its route guard's permission (inline literals for the bundle budget)
      { label: 'Qualified on', route: '/admin/identity/qualified-on', icon: 'bookmark', permission: 'qualifications.view' },
      { label: 'Qualification requirements', route: '/admin/identity/qualification-requirements', icon: 'bookmark', permission: 'qualifications.view' },
      { label: 'Visibility rules', route: '/admin/identity/visibility-rules', icon: 'lock', permission: 'roles.view' },
      { label: 'External accounts', route: '/admin/identity/external-accounts', icon: 'users', permission: 'users.view' },
      // Run 3 R1a work order settings (readable with work_orders.view; changes need work_orders.administer)
      { label: wo.nav.types, route: '/admin/work-order-types', icon: 'tag', permission: 'work_orders.view' },
      { label: wo.nav.reasons, route: '/admin/work-order-reasons', icon: 'pause', permission: 'work_orders.view' },
      // Run 3 R1b WOM-06 (scr-wom-priority-list)
      { label: wo.nav.priorities, route: '/admin/work-order-priorities', icon: 'clock', permission: 'work_orders.view' },
      // Run 4 R1c PEN-01 (scr-clk-template-list; PEN-01-AC13: no clocks.view, no item)
      { label: 'Clock templates', route: '/clocks/templates', icon: 'clock', permission: 'clocks.view' },
      // Run 4 R7b (K142): one inline item for the automation screens (lazy routes; an inline literal for the bundle budget)
      { label: 'Automation', route: '/admin/automation', icon: 'pulse', permission: 'automation.view' },
      // Run 8 R4b (K8-50, K8-62(1)): the devices items in the shell's order (assets/shell.js), inline literals for the bundle budget; the push
      // settings page highlights Mobile settings; Sync conflicts is its own item (work_orders.edit) so a planner has a menu path to it
      { label: 'Devices', route: '/admin/devices', icon: 'gear', permission: 'devices.view' },
      { label: 'Mobile settings', route: '/admin/devices/settings', icon: 'gear', permission: 'devices.administer', also: ['/admin/devices/push-settings'] },
      { label: 'Held entries', route: '/admin/devices/quarantine', icon: 'archive', permission: 'devices.view' },
      { label: 'Sync conflicts', route: '/admin/devices/conflicts', icon: 'swap', permission: 'work_orders.edit' },
      // Run 9 R1 (PEN-05, PEN-06, PEN-10): inline items for the new lazy screens (inline literals for the bundle budget)
      { label: 'Clock version changes', route: '/clocks/version-changes', icon: 'clock', permission: 'clocks.view' },
      { label: 'Calculations', route: '/admin/calculations', icon: 'chart', permission: 'calculations.view' },
      { label: 'Review templates', route: '/reviews/templates', icon: 'doc', permission: 'reviews.administer' },
    ],
  },
];

/** The menu item the url belongs to: the longest matching route (exact items only on their own url). */
export function activeItem(url: string): MenuItem | null {
  const path = url.split(/[?#]/)[0];
  let best: MenuItem | null = null;
  let bestLength = -1;
  for (const g of MENU) {
    for (const i of g.items) {
      const hit = i.exact ? path === i.route : path === i.route || path.startsWith(i.route + '/');
      if (hit && i.route.length > bestLength) {
        best = i;
        bestLength = i.route.length;
      }
      // Run 6 R2b (K309): an item's additional routes (never exact), matched like its own route
      for (const r of i.also ?? []) {
        if ((path === r || path.startsWith(r + '/')) && r.length > bestLength) {
          best = i;
          bestLength = r.length;
        }
      }
    }
  }
  return best;
}

export function groupOf(item: MenuItem | null): MenuGroup | null {
  return item ? (MENU.find((g) => g.items.includes(item)) ?? null) : null;
}

export interface RecentItem {
  kind: string;
  id: string;
  title: string;
  meta: string | null;
}

/** Route of a recent record by kind (the search registry's routes; Run 1 has assets). */
export function recentRoute(r: { kind: string; id: string }): string {
  return r.kind === 'asset' ? `/assets/${r.id}` : '/';
}

/** Recent items of the signed-in person (rule 9.7): the server keeps up to 8 and returns only the ones still openable. */
@Injectable({ providedIn: 'root' })
export class RecentItems {
  private readonly api = inject(Api);
  readonly items = signal<RecentItem[]>([]);

  async load(): Promise<void> {
    try {
      this.items.set((await this.api.get<{ items: RecentItem[] }>('/me/recents')).items);
    } catch {
      // the list stays as it was; it is a convenience, never a source of truth
    }
  }

  /** A record page calls this when the record opened; the server stores it only when the person may open it. */
  async record(kind: string, id: string): Promise<void> {
    try {
      await this.api.post('/me/recents', { kind, id });
      await this.load();
    } catch {
      // not recording a recent item never blocks the page
    }
  }
}

/**
 * The staff side menu (UX1; UI Standard v2 rules 9.1 and 9.7): Favorites and Recent at the top, then the module groups
 * with tinted tiles and line icons. Group headers are buttons with aria-expanded; on first load only the group holding
 * the active page is open, then each person's open groups are remembered (menu.groups). The active link has
 * aria-current="page". In the narrow rail (menu.narrow) every link keeps its label as accessible name and tooltip. A
 * star pins an item to Favorites (menu.favorites); removing one offers Undo.
 */
@Component({
  selector: 'ww-side-menu',
  imports: [RouterLink, NgTemplateOutlet, Icon],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-menunav" [attr.aria-label]="s.main">
      @if (favorites().length) {
        <span class="ww-menu-sec" id="ww-menu-fav">{{ s.favorites }}</span>
        <ul class="ww-menu" aria-labelledby="ww-menu-fav">
          @for (it of favorites(); track it.route) { <ng-container *ngTemplateOutlet="row; context: { $implicit: it }" /> }
        </ul>
        <div class="ww-menu-secgap"></div>
      }
      @if (recent().length) {
        <span class="ww-menu-sec" id="ww-menu-rec">{{ s.recent }}</span>
        <ul class="ww-menu" aria-labelledby="ww-menu-rec">
          @for (r of recent(); track r.kind + r.id) {
            <li class="ww-menu-row">
              <a class="ww-mi ww-mi--sub" [routerLink]="route(r)" [attr.aria-label]="narrow() ? r.title : null" (click)="navigated.emit()">
                <ww-icon name="box" /><span class="ww-mi-lbl" [attr.role]="narrow() ? 'tooltip' : null">{{ r.title }}</span>
              </a>
            </li>
          }
        </ul>
        <div class="ww-menu-secgap"></div>
      }
      <ul class="ww-menu">
        @for (g of groups(); track g.id) {
          <li>
            <button type="button" class="ww-mi ww-mi--group" [attr.aria-expanded]="isOpen(g.id)" [attr.aria-controls]="'ww-g-' + g.id"
              [attr.aria-label]="narrow() ? g.label : null" (click)="toggle(g.id)">
              <span [class]="'ww-tile ww-tile--' + g.tile"><ww-icon [name]="g.icon" /></span>
              <span class="ww-mi-lbl" [attr.role]="narrow() ? 'tooltip' : null">{{ g.label }}</span><ww-icon name="chev" cls="ww-chev" />
            </button>
            @if (isOpen(g.id)) {
              <ul class="ww-menu-sub" [id]="'ww-g-' + g.id">
                @for (it of g.items; track it.route) { <ng-container *ngTemplateOutlet="row; context: { $implicit: it }" /> }
              </ul>
            }
          </li>
        }
      </ul>
    </nav>
    <ng-template #row let-it>
      <li class="ww-menu-row">
        <a class="ww-mi ww-mi--sub" [routerLink]="it.route" [class.is-active]="it === active()" [attr.aria-current]="it === active() ? 'page' : null"
          [attr.aria-label]="narrow() ? it.label : null" (click)="navigated.emit()">
          <ww-icon [name]="it.icon" /><span class="ww-mi-lbl" [attr.role]="narrow() ? 'tooltip' : null">{{ it.label }}</span>
        </a>
        <button type="button" class="ww-star" [attr.aria-pressed]="isFav(it)" [title]="starTitle(it)" (click)="toggleFav(it)">
          <ww-icon name="star" cls="ww-ico--md" /><span class="ww-sr">{{ starLabel(it) }}</span>
        </button>
      </li>
    </ng-template>
  `,
})
export class SideMenu implements OnInit {
  readonly s = shl.menu;
  private readonly session = inject(Session);
  private readonly prefs = inject(Preferences);
  private readonly toast = inject(Toast);
  private readonly router = inject(Router);
  private readonly recents = inject(RecentItems);
  private readonly reportsAccess = inject(ReportsAccess);
  private readonly destroyRef = inject(DestroyRef);
  private readonly packs = inject(ActivePacks);

  constructor() {
    // Run 14 R1 (F1313): the active packs are read only when an item the person may see names a pack
    effect(() => {
      const can = this.session.permissions();
      const site = this.session.siteId();
      const me = this.session.me();
      if (me && MENU.some((g) => g.items.some((i) => i.packCode && can.has(i.permission))))
        untracked(() => this.packs.load(me.user.id, site ? [site] : (me.sites ?? []).map((x) => x.id)));
    });
  }

  /** The narrow rail is chosen by the shell (menu.narrow); an input so the operator console can use the same menu later. */
  readonly narrowInput = input<boolean | null>(null, { alias: 'narrow' });
  readonly navigated = output<void>();

  private readonly url = signal(this.router.url);
  readonly narrow = computed(() => this.narrowInput() ?? this.prefs.get<boolean>('menu.narrow', false));
  readonly active = computed(() => activeItem(this.url()));
  readonly recent = computed(() => this.recents.items());

  private canSee(i: MenuItem): boolean {
    return itemAllowed(i, this.session.permissions(), this.packs.codes());
  }

  readonly groups = computed(() =>
    MENU.filter((g) => reportsGroupShown(g.id, this.reportsAccess))
      .map((g) => ({ ...g, items: g.items.filter((i) => this.canSee(i) && reportsItemShown(i.route, this.reportsAccess)) })).filter((g) => g.items.length > 0),
  );

  readonly favorites = computed(() => {
    const visible = new Map(this.groups().flatMap((g) => g.items).map((i) => [i.route, i] as const));
    return this.prefs.get<string[]>('menu.favorites', []).map((r) => visible.get(r)).filter((i): i is MenuItem => !!i);
  });

  /**
   * Rule 9.1 "on load": with nothing stored, the groups open at load are only the active page's group (F23: all of them
   * on a page outside every group, such as Home); navigating later only adds the group of the new page (F23b) - a group
   * never closes by itself. The person's own toggles are stored and win.
   */
  private readonly loadOpen = signal<Set<string> | null>(null);

  private readonly openGroups = computed(() => {
    const stored = this.prefs.get<string[] | null>('menu.groups', null);
    if (stored) return new Set(stored);
    return this.loadOpen() ?? this.initialOpen();
  });

  private initialOpen(): Set<string> {
    const g = groupOf(this.active());
    return new Set(g ? [g.id] : MENU.map((m) => m.id));
  }

  ngOnInit(): void {
    void this.recents.load();
    void this.reportsAccess.load(); // Run 6 R1b: the server's reports decision (no request without reports.view)
    this.loadOpen.set(this.initialOpen());
    const sub = this.router.events.pipe(filter((e) => e instanceof NavigationEnd)).subscribe((e) => {
      this.url.set((e as NavigationEnd).urlAfterRedirects);
      // the active group opens when the person navigates into it (their other choices stay)
      const g = groupOf(this.active());
      const stored = this.prefs.get<string[] | null>('menu.groups', null);
      if (g && stored && !stored.includes(g.id)) this.prefs.set('menu.groups', [...stored, g.id]);
      else if (g && !stored && !this.loadOpen()?.has(g.id)) this.loadOpen.set(new Set([...(this.loadOpen() ?? []), g.id]));
    });
    this.destroyRef.onDestroy(() => sub.unsubscribe());
  }

  isOpen(id: string): boolean {
    return this.openGroups().has(id);
  }

  toggle(id: string): void {
    const now = new Set(this.openGroups());
    if (now.has(id)) now.delete(id);
    else now.add(id);
    this.prefs.set('menu.groups', MENU.map((g) => g.id).filter((g) => now.has(g)));
  }

  isFav(it: MenuItem): boolean {
    return this.prefs.get<string[]>('menu.favorites', []).includes(it.route);
  }

  /** The star's accessible name (as drawn in the screen design, "Favorite: Imports"; aria-pressed says whether it is pinned). It is button text,
   *  not aria-label, so label-based lookups of page fields never meet a menu star (UX1 F22). */
  starLabel(it: MenuItem): string {
    return fmt(shl.menu.favLabel, { label: it.label });
  }

  starTitle(it: MenuItem): string {
    return fmt(this.isFav(it) ? shl.menu.removeFav : shl.menu.addFav, { label: it.label });
  }

  toggleFav(it: MenuItem): void {
    const favs = this.prefs.get<string[]>('menu.favorites', []);
    if (!favs.includes(it.route)) {
      this.prefs.set('menu.favorites', [...favs, it.route]);
      return;
    }
    const at = favs.indexOf(it.route);
    this.prefs.set('menu.favorites', favs.filter((r) => r !== it.route));
    this.toast.show(fmt(shl.menu.removedFav, { label: it.label }), () => {
      const nowFavs = this.prefs.get<string[]>('menu.favorites', []).filter((r) => r !== it.route);
      nowFavs.splice(Math.min(at, nowFavs.length), 0, it.route);
      this.prefs.set('menu.favorites', nowFavs);
    });
  }

  route(r: RecentItem): string {
    return recentRoute(r);
  }
}
