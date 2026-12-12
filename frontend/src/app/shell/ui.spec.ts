import { TestBed } from '@angular/core/testing';
import { StatusChip, StateBanner } from './ui';
import { ApiError } from '../core/api';

describe('StatusChip (status is icon plus label plus colour)', () => {
  it('renders a label, not colour alone', () => {
    const f = TestBed.createComponent(StatusChip);
    f.componentRef.setInput('status', 'deactivated');
    f.detectChanges();
    const chip: HTMLElement = f.nativeElement.querySelector('.ww-chip');
    expect(chip.textContent?.trim()).toBe('Deactivated');
    expect(chip.className).toContain('ww-chip--neutral');
  });
});

describe('StateBanner (C6: specific, inline)', () => {
  it('shows unavailable as unavailable, never as empty', () => {
    const f = TestBed.createComponent(StateBanner);
    f.componentRef.setInput('error', new ApiError(503, null, null));
    f.componentRef.setInput('whatData', 'Users');
    f.detectChanges();
    const el: HTMLElement = f.nativeElement;
    expect(el.querySelector('.ww-banner--unavailable')).not.toBeNull();
    expect(el.textContent).toContain('Users data is unavailable');
  });

  it('shows not-found with the standard wording and no entity name', () => {
    const f = TestBed.createComponent(StateBanner);
    f.componentRef.setInput('error', new ApiError(404, null, null));
    f.detectChanges();
    expect(f.nativeElement.textContent).toContain('This record does not exist or was removed');
  });
});
