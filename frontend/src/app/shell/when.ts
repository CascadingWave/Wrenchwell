import { Pipe, PipeTransform } from '@angular/core';
import { when } from '../features/records/common';

/**
 * Friendly dates (UX1; UI Standard v2 rule 9.3): "just now", "5 min ago", "3 h ago", "2 days ago" for the last week,
 * then the date; the exact time in the display zone (the organization's, America/Chicago in the seed) is for the
 * element's title. Pure functions so lists, the bell and recent items share one wording.
 */
export function friendly(value: string | null | undefined, now: number = Date.now()): string {
  if (!value) return '-';
  const t = new Date(value).getTime();
  if (Number.isNaN(t)) return '-';
  const s = Math.round((now - t) / 1000);
  if (s < 0) return when(value);
  if (s < 60) return 'just now';
  const m = Math.floor(s / 60);
  if (m < 60) return `${m} min ago`;
  const h = Math.floor(m / 60);
  if (h < 24) return `${h} h ago`;
  const d = Math.floor(h / 24);
  if (d < 7) return d === 1 ? '1 day ago' : `${d} days ago`;
  return when(value).split(' ')[0];
}

/** The exact time for a title attribute ("2026-11-01 07:30 (America/Chicago)" style, from the shared formatter). */
export function exact(value: string | null | undefined): string {
  return value ? when(value) : '';
}

@Pipe({ name: 'friendly' })
export class FriendlyPipe implements PipeTransform {
  transform(value: string | null | undefined): string {
    return friendly(value);
  }
}

@Pipe({ name: 'exact' })
export class ExactPipe implements PipeTransform {
  transform(value: string | null | undefined): string {
    return exact(value);
  }
}
