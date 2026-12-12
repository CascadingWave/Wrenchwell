import { ChangeDetectionStrategy, Component, DestroyRef, ElementRef, OnInit, computed, inject, signal } from '@angular/core';
import { NavigationEnd, Router, RouterLink } from '@angular/router';
import { filter } from 'rxjs';
import { Api } from '../core/api';
import { fmt } from '../core/i18n';
import { shl } from '../core/strings/shell';
import { Icon } from './icons';
import { Toast } from './toast';
import { ExactPipe, FriendlyPipe } from './when';

interface BellItem {
  id: string;
  subject: string;
  typeName: string;
  createdAt: string;
  readAt: string | null;
}

/**
 * The notification bell (UX1; UI Standard v2 rule 9.8): a button named "Notifications, 3 unread" with the count badge
 * (hidden at zero), opening a panel with the latest notifications from the existing inbox data, Mark all read (with Undo,
 * rule 9.10), the full inbox link and an empty state. Esc or a click outside closes it; focus returns to the bell.
 * The count is refreshed on every navigation, as in Run 1.
 */
@Component({
  selector: 'ww-bell',
  imports: [RouterLink, Icon, FriendlyPipe, ExactPipe],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'ww-popwrap', '(document:click)': 'outside($event)', '(keydown.escape)': 'close(true)' },
  template: `
    <button type="button" class="ww-iconbtn ww-bellbtn" [attr.aria-label]="label()" [attr.aria-expanded]="open()" aria-controls="ww-bell-pop" aria-haspopup="dialog" (click)="toggle()">
      <ww-icon name="bell" />
      @if (count() > 0) { <span class="ww-count" aria-hidden="true">{{ count() }}</span> }
    </button>
    @if (open()) {
      <div class="ww-pop" id="ww-bell-pop" role="dialog" aria-labelledby="ww-bell-h">
        <div class="ww-pop-head">
          <h2 id="ww-bell-h" tabindex="-1">{{ s.title }}</h2>
          @if (hasUnread()) { <button type="button" class="ww-btn ww-btn--text ww-btn-sm" (click)="markAll()">{{ s.markAll }}</button> }
        </div>
        @if (failed()) {
          <p class="ww-pop-empty">{{ s.unavailable }}</p>
        } @else if (!items().length) {
          <div class="ww-pop-empty"><ww-icon name="bell" cls="ww-ico--lg" /><b>{{ s.empty }}</b>{{ s.emptyBody }}</div>
        } @else {
          <ul class="ww-notif">
            @for (n of items(); track n.id) {
              <li [class.is-unread]="!n.readAt">
                <ww-icon name="bell" />
                <div>
                  <a class="ww-notif-t" routerLink="/notifications" (click)="close(false)">@if (!n.readAt) { <span class="ww-sr">{{ s.unread }}: </span> }{{ n.subject }}</a>
                  <time class="ww-notif-when" [attr.datetime]="n.createdAt" [title]="n.createdAt | exact">{{ n.createdAt | friendly }}</time>
                </div>
              </li>
            }
          </ul>
        }
        <div class="ww-pop-foot"><a routerLink="/notifications" (click)="close(false)">{{ s.openInbox }}</a></div>
      </div>
    }
  `,
})
export class BellPanel implements OnInit {
  readonly s = shl.bell;
  private readonly api = inject(Api);
  private readonly toast = inject(Toast);
  private readonly router = inject(Router);
  private readonly destroyRef = inject(DestroyRef);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);

  readonly count = signal(0);
  readonly open = signal(false);
  readonly items = signal<BellItem[]>([]);
  readonly failed = signal(false);
  readonly label = computed(() => (this.count() > 0 ? fmt(shl.bell.nameUnread, { count: this.count() }) : shl.bell.name));
  readonly hasUnread = computed(() => this.count() > 0 || this.items().some((i) => !i.readAt));

  ngOnInit(): void {
    void this.refresh();
    const sub = this.router.events.pipe(filter((e) => e instanceof NavigationEnd)).subscribe(() => void this.refresh());
    this.destroyRef.onDestroy(() => sub.unsubscribe());
  }

  async refresh(): Promise<void> {
    try {
      this.count.set((await this.api.get<{ unread: number }>('/notifications/unread-count')).unread);
    } catch {
      // an unreachable source shows no count rather than a misleading badge; the inbox states it properly
      this.count.set(0);
    }
  }

  async toggle(): Promise<void> {
    if (this.open()) {
      this.close(true);
      return;
    }
    this.open.set(true);
    await this.loadList();
    setTimeout(() => this.host.nativeElement.querySelector<HTMLElement>('#ww-bell-h')?.focus());
  }

  close(returnFocus: boolean): void {
    if (!this.open()) return;
    this.open.set(false);
    if (returnFocus) this.host.nativeElement.querySelector<HTMLElement>('button.ww-bellbtn')?.focus();
  }

  outside(e: Event): void {
    if (this.open() && !this.host.nativeElement.contains(e.target as Node)) this.close(false);
  }

  async markAll(): Promise<void> {
    let r: { marked: number; ids: string[] };
    try {
      r = await this.api.post<{ marked: number; ids: string[] }>('/notifications/read-all');
    } catch {
      this.toast.show(shl.bell.markFailed);
      return;
    }
    await Promise.all([this.refresh(), this.loadList()]);
    const text = r.marked === 1 ? shl.bell.markedOne : fmt(shl.bell.markedAll, { count: r.marked });
    this.toast.show(text, async () => {
      try {
        await this.api.post('/notifications/unread', { ids: r.ids });
      } catch {
        this.toast.show(shl.bell.undoFailed);
        return;
      }
      void this.refresh();
      if (this.open()) void this.loadList();
    });
  }

  private async loadList(): Promise<void> {
    try {
      const r = await this.api.get<{ items: BellItem[] }>('/notifications', { pageSize: 8 });
      this.items.set(r.items);
      this.failed.set(false);
    } catch {
      this.failed.set(true);
    }
  }
}
