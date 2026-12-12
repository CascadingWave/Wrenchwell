import { ChangeDetectionStrategy, Component, DestroyRef, OnInit, computed, inject, signal } from '@angular/core';
import { NavigationEnd, Router, RouterLink } from '@angular/router';
import { filter } from 'rxjs';
import { Api } from '../../core/api';
import { fmt } from '../../core/i18n';
import { ntf } from '../../core/strings/notifications';

/** The bell in the top bar (ui-spec section 3): unread count of the signed-in user, refreshed on every navigation. */
@Component({
  selector: 'ww-notification-bell',
  imports: [RouterLink],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `<a class="ww-iconbtn" routerLink="/notifications" [attr.aria-label]="label()"><span aria-hidden="true">&#128276;</span>@if (count() > 0) { <span class="ww-badge">{{ count() }}</span> }</a>`,
})
export class NotificationBell implements OnInit {
  private readonly api = inject(Api);
  private readonly router = inject(Router);
  private readonly destroyRef = inject(DestroyRef);
  readonly count = signal(0);
  readonly label = computed(() => (this.count() > 0 ? fmt(ntf.nav.bell, { count: this.count() }) : ntf.nav.bellNone));

  ngOnInit(): void {
    void this.refresh();
    const sub = this.router.events.pipe(filter((e) => e instanceof NavigationEnd)).subscribe(() => void this.refresh());
    this.destroyRef.onDestroy(() => sub.unsubscribe());
  }

  async refresh(): Promise<void> {
    try {
      this.count.set((await this.api.get<{ unread: number }>('/notifications/unread-count')).unread);
    } catch {
      // an unreachable source shows no count rather than a misleading zero badge; the inbox states it properly
      this.count.set(0);
    }
  }
}
