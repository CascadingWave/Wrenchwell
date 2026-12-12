import { ChangeDetectionStrategy, Component, OnInit, inject, signal } from '@angular/core';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { Title } from '@angular/platform-browser';
import { Api, ApiError } from '../../core/api';
import { Session } from '../../core/session';
import { w7 } from '../../core/strings/work-orders-r7a';
import { StateBanner } from '../../shell/ui';
import { landingRoute } from './models-r7a';

/**
 * The QR deep link landing /w/:code (F127, WOM-39; the asset label pattern /a/:code). The route sits behind the signed-in shell, so
 * an unauthenticated scan goes to sign-in and returns here (AC4). The opaque code is resolved by GET /work-orders/by-code/{code}
 * within the caller's organization and sites; a technician (work_orders.execute without work_orders.edit) on an open order goes to
 * the execute screen, everyone else and every final order to the detail, where the status comes first (AC5). Every miss (unknown,
 * malformed, another organization, no site access, no view permission) shows the same "not found or no access" page: no existence
 * oracle.
 */
@Component({
  selector: 'ww-wo-landing',
  imports: [RouterLink, StateBanner],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    @if (missing()) {
      <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.notFound }}</h1></div></div>
      <div class="ww-empty"><p>{{ s.notFoundBody }}</p>
        <div class="ww-actions ww-empty-actions"><a class="ww-btn" routerLink="/work-orders">{{ s.back }}</a></div></div>
    } @else if (error(); as e) {
      <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.errorTitle }}</h1></div></div>
      <ww-state [error]="e" [what]="s.what" (retry)="resolve()" />
    } @else {
      <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1></div></div>
      <div class="ww-card" role="status" aria-live="polite"><div class="ww-progress"><i></i></div><div class="ww-loading">{{ s.loading }}</div></div>
    }
  `,
})
export class WorkOrderLandingPage implements OnInit {
  readonly s = w7.landing;
  private readonly api = inject(Api);
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly session = inject(Session);
  private readonly title = inject(Title);
  readonly missing = signal(false);
  readonly error = signal<ApiError | null>(null);

  ngOnInit(): void {
    void this.resolve();
  }

  async resolve(): Promise<void> {
    this.error.set(null);
    this.missing.set(false);
    const code = this.route.snapshot.paramMap.get('code') ?? '';
    if (!/^[A-Za-z0-9_-]{1,64}$/.test(code)) {
      this.showMissing();
      return;
    }
    try {
      const v = await this.api.get<{ id: string; status: string }>(`/work-orders/by-code/${encodeURIComponent(code)}`);
      const technician = this.session.can('work_orders.execute') && !this.session.can('work_orders.edit');
      await this.router.navigateByUrl(landingRoute(v, technician), { replaceUrl: true });
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      if (x.status === 404 || x.status === 403 || x.status === 400 || x.status === 422) this.showMissing();
      else this.error.set(x);
    }
  }

  private showMissing(): void {
    this.title.setTitle(this.s.pageTitle);
    this.missing.set(true);
    setTimeout(() => document.getElementById('page-h')?.focus());
  }
}
