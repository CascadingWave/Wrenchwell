import { ChangeDetectionStrategy, Component, DestroyRef, Signal, computed, inject, input, signal } from '@angular/core';
import { fmt } from '../core/i18n';
import { Session } from '../core/session';
import { shl } from '../core/strings/shell';
import { Icon } from './icons';

/** What the band needs from a session (the staff Session by default; the operator console passes its own). */
export interface SessionSource {
  expiresAt: Signal<Date | null>;
  warningSeconds: () => number;
  keepAlive(): Promise<void>;
  timedOut(): void;
}

const ANNOUNCE_AT = [60, 30, 10];

/**
 * The session warning band (UX1; UI Standard v2 rule 9.5): before the idle timeout a live countdown with Stay signed in.
 * The countdown is announced politely only at the start and at 60, 30 and 10 seconds. Stay signed in calls the keep-alive
 * (race-safe slide); a failure says so and never signs out by itself. At zero the person goes to sign-in with the reason
 * and the page to return to.
 */
@Component({
  selector: 'ww-session-warning',
  imports: [Icon],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <p class="ww-sr ww-session-live" aria-live="polite">{{ announced() }}</p>
    @if (visible()) {
      <div class="ww-sessionband" [class.is-failed]="failed()" role="region" [attr.aria-label]="s.stay">
        <ww-icon [name]="failed() ? 'alert' : 'clock'" />
        <p>{{ message() }}</p>
        <button type="button" class="ww-btn ww-btn--primary" [disabled]="busy()" (click)="stay()">{{ failed() ? s.retry : s.stay }}</button>
      </div>
    }
  `,
})
export class SessionWarning {
  readonly s = shl.session;
  private readonly staff = inject(Session);
  readonly source = input<SessionSource | null>(null);

  private readonly src = computed<SessionSource>(
    () =>
      this.source() ?? {
        expiresAt: this.staff.expiresAt,
        warningSeconds: () => this.staff.me()?.session.warningSeconds ?? 120,
        keepAlive: () => this.staff.keepAlive(),
        timedOut: () => this.staff.timedOut(),
      },
  );

  readonly now = signal(Date.now());
  readonly failed = signal(false);
  readonly busy = signal(false);
  readonly announced = signal('');
  private announcedAt: number | null = null;
  private expired = false;

  readonly left = computed(() => {
    const e = this.src().expiresAt();
    return e ? Math.max(0, Math.ceil((e.getTime() - this.now()) / 1000)) : null;
  });
  readonly visible = computed(() => {
    const l = this.left();
    return l !== null && l <= this.src().warningSeconds();
  });
  readonly message = computed(() => fmt(this.failed() ? shl.session.failed : shl.session.warn, { seconds: this.left() ?? 0 }));

  constructor() {
    const timer = setInterval(() => this.tick(), 1000);
    inject(DestroyRef).onDestroy(() => clearInterval(timer));
  }

  private tick(): void {
    this.now.set(Date.now());
    const left = this.left();
    if (left === null || !this.visible()) {
      this.announcedAt = null;
      this.failed.set(false);
      return;
    }
    if (left <= 0) {
      if (!this.expired) {
        this.expired = true;
        this.src().timedOut();
      }
      return;
    }
    this.expired = false;
    if (this.announcedAt === null || (ANNOUNCE_AT.includes(left) && left !== this.announcedAt)) {
      this.announcedAt = left;
      this.announced.set(fmt(shl.session.announce, { seconds: left }));
    }
  }

  async stay(): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    try {
      await this.src().keepAlive();
      this.failed.set(false);
      this.announcedAt = null;
      this.announced.set('');
    } catch {
      this.failed.set(true);
    } finally {
      this.busy.set(false);
      this.now.set(Date.now());
    }
  }
}
