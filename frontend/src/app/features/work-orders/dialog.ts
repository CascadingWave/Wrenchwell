import { AfterViewInit, ChangeDetectionStrategy, Component, ElementRef, OnDestroy, inject, input, output } from '@angular/core';

let seq = 0;

const FOCUSABLE = 'a[href], button:not([disabled]), input:not([disabled]), select:not([disabled]), textarea:not([disabled]), [tabindex]:not([tabindex="-1"])';

/**
 * The in-page dialog of the work order screens (UI Standard 9.14): a modal role="dialog" named by its heading, drawn in
 * the same render as the click that opens it (so it is there at once), focus on the first field, Tab kept inside, Esc
 * closes (the parent clears the form's unsaved key), focus returns to the control that opened it. The content (one form
 * with its own data-ww-form key and buttons) is projected by the screen.
 */
@Component({
  selector: 'ww-wo-dialog',
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`
    .ww-wo-overlay{overflow:auto;padding-top:8vh}
    .ww-wo-dialog{max-height:none}
    @media (max-width:480px){.ww-wo-overlay{padding:var(--ww-s2)}.ww-wo-dialog{padding:var(--ww-s4)}}
  `],
  template: `
    <div class="ww-overlay ww-wo-overlay">
      <div class="ww-dialog ww-wo-dialog" role="dialog" aria-modal="true" [attr.aria-labelledby]="headId" [attr.aria-describedby]="intro() ? introId : null" (keydown)="key($event)">
        <h2 [id]="headId">{{ heading() }}</h2>
        @if (intro()) { <p [id]="introId">{{ intro() }}</p> }
        <ng-content />
      </div>
    </div>
  `,
})
export class WoDialog implements AfterViewInit, OnDestroy {
  readonly heading = input.required<string>();
  readonly intro = input('');
  /** Esc: the parent closes the dialog (and clears its form key). */
  readonly dismissed = output<void>();
  readonly headId = `ww-wo-dlg-${++seq}`;
  readonly introId = `${this.headId}-intro`;
  private readonly host = inject(ElementRef<HTMLElement>);
  private readonly opener = typeof document !== 'undefined' ? (document.activeElement as HTMLElement | null) : null;
  private timer: ReturnType<typeof setTimeout> | null = null;

  ngAfterViewInit(): void {
    this.timer = setTimeout(() => this.focusables()[0]?.focus());
  }

  ngOnDestroy(): void {
    if (this.timer) clearTimeout(this.timer);
    if (this.opener?.isConnected) this.opener.focus();
  }

  private focusables(): HTMLElement[] {
    const box = (this.host.nativeElement as HTMLElement).querySelector('[role="dialog"]');
    return box ? ([...box.querySelectorAll(FOCUSABLE)] as HTMLElement[]) : [];
  }

  key(e: KeyboardEvent): void {
    if (e.key === 'Escape') {
      e.preventDefault();
      e.stopPropagation();
      this.dismissed.emit();
      return;
    }
    if (e.key !== 'Tab') return;
    const items = this.focusables();
    if (!items.length) return;
    const first = items[0];
    const last = items[items.length - 1];
    if (e.shiftKey && document.activeElement === first) {
      e.preventDefault();
      last.focus();
    } else if (!e.shiftKey && document.activeElement === last) {
      e.preventDefault();
      first.focus();
    }
  }
}
