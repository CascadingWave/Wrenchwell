// Run 8 W4a: a time entry typed by hand (scr-mob-time "Add time", and the same entry edited on scr-mob-rejected) - ONE
// set of rules for both screens: the "YYYY-MM-DD HH:MM" local format, end after start, never in the future beyond the
// server's clock tolerance, and a reason when the entry is late (R8-23). Moved out of time.tsx unchanged.
import { needsLateReason } from './index';

/** R8-23: before the organization's margin is downloaded, fail toward more prompting. */
export const LateFallbackMinutes = 5;
/** The server's clock tolerance for a hand entry (2 minutes, EntryTimingAsync). */
export const ClockToleranceMs = 2 * 60_000;

/** "YYYY-MM-DD HH:MM" in device local time -> a Date, or null when it is not a real time in that format. */
export function parseLocal(text: string): Date | null {
  const m = /^\s*(\d{4})-(\d{2})-(\d{2})\s+(\d{2}):(\d{2})\s*$/.exec(text);
  if (m === null) return null;
  const [y, mo, d, h, mi] = m.slice(1).map(Number);
  const date = new Date(y, mo - 1, d, h, mi);
  const real = date.getFullYear() === y && date.getMonth() === mo - 1 && date.getDate() === d
    && date.getHours() === h && date.getMinutes() === mi;
  return real ? date : null;
}

/** A Date -> "YYYY-MM-DD HH:MM" in device local time (the format parseLocal reads back). */
export function formatLocal(d: Date): string {
  const p = (n: number) => String(n).padStart(2, '0');
  return `${d.getFullYear()}-${p(d.getMonth() + 1)}-${p(d.getDate())} ${p(d.getHours())}:${p(d.getMinutes())}`;
}

export function hoursBetween(startMs: number, endMs: number): number {
  return Math.max(0.01, Math.round(((endMs - startMs) / 3_600_000) * 100) / 100);
}

export type HandTime =
  | { ok: true; hours: number; occurredAt: string; late: boolean; lateReason?: string }
  | { ok: false; problem: string | null };

/** The checks a hand entry passes before it is queued (problem null = the "Required." hint under the reason says it). */
export function checkHandTime(startText: string, endText: string, reason: string, marginMinutes: number, nowMs: number): HandTime {
  const s = parseLocal(startText);
  const e = parseLocal(endText);
  if (s === null || e === null) return { ok: false, problem: 'Enter the start and end as YYYY-MM-DD HH:MM.' };
  if (e.getTime() <= s.getTime()) return { ok: false, problem: 'The end must be after the start.' };
  // K8-82 b8 (a regulated time record): neither end may lie beyond now + the server's clock tolerance - the server's
  // own refusal wording (WorkOrderExecutionSupport EntryTimingAsync)
  const latest = nowMs + ClockToleranceMs;
  if (s.getTime() > latest || e.getTime() > latest) return { ok: false, problem: 'The time cannot be in the future.' };
  const late = needsLateReason(s.getTime(), nowMs, marginMinutes);
  const given = reason.trim();
  if (late && given.length === 0) return { ok: false, problem: null };
  return {
    ok: true, hours: hoursBetween(s.getTime(), e.getTime()), occurredAt: s.toISOString(), late,
    ...(late ? { lateReason: given } : {}),
  };
}

/** K8-114 (3) (scr-mob-wo-status "When did this happen"): "Today HH:MM" of the device's clock. */
export function todayClock(d: Date): string {
  const p = (n: number) => String(n).padStart(2, '0');
  return `Today ${p(d.getHours())}:${p(d.getMinutes())}`;
}

export type WhenCheck = { ok: true; at: Date } | { ok: false; problem: string };

/**
 * K8-114 (3): the status reason step's time - "Today HH:MM" (or "HH:MM") on the device's date, or "YYYY-MM-DD HH:MM" -
 * never in the future beyond the server's clock tolerance (the time screen's own rule and wording, above).
 */
export function checkWhen(text: string, nowMs: number): WhenCheck {
  const today = /^\s*(?:today\s+)?(\d{1,2}):(\d{2})\s*$/i.exec(text);
  let at: Date | null;
  if (today !== null) {
    const now = new Date(nowMs);
    at = parseLocal(`${formatLocal(now).slice(0, 10)} ${today[1].padStart(2, '0')}:${today[2]}`);
  } else {
    at = parseLocal(text);
  }

  if (at === null) return { ok: false, problem: 'Enter the time as Today HH:MM or YYYY-MM-DD HH:MM.' };
  if (at.getTime() > nowMs + ClockToleranceMs) return { ok: false, problem: 'The time cannot be in the future.' };
  return { ok: true, at };
}
