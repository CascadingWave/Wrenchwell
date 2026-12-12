import { fmt } from '../../core/i18n';
import { mtr } from '../../core/strings/meters';
import { ActionDialogData, DialogValues } from '../assets/dialogs';
import { CLOCK_SKEW_MS, localInZone, uuidv7, zonedToMs } from '../assets/models';

/** API shapes of the meters module (Wrenchwell.Modules.Meters.Contracts). */
export interface MeterUnit { id: string; code: string; label: string; active: boolean }

export interface MeterLookups { units: MeterUnit[]; kinds: string[]; sources: string[]; futureToleranceSeconds: number }

export interface CurrentReading { id: string; value: number; lifetimeValue: number; observedAt: string; source: string }

export interface MeterSummary {
  id: string;
  assetId: string;
  name: string;
  kind: 'cumulative' | 'gauge';
  unitValueId: string;
  unitCode: string;
  unitLabel: string;
  source: string;
  rolloverValue: number | null;
  plausibleMin: number | null;
  plausibleMax: number | null;
  status: 'active' | 'replaced' | 'retired';
  currentEpochNo: number;
  current: CurrentReading | null;
  needsReasonCount: number;
  latestNeedsReasonId: string | null;
  latestNeedsReasonValue: number | null;
  hasReadings: boolean;
  rowVersion: number;
}

export interface MeterPermissions { canRecord: boolean; canEdit: boolean }

export interface AssetMeters { assetId: string; assetLabel: string; timeZone: string; permissions: MeterPermissions; meters: MeterSummary[] }

export interface MeterEpochRow { epochNo: number; reason: string; startedAt: string; endedAt: string | null; startingOffset: number }

export interface MeterDetail { meter: MeterSummary; assetLabel: string; assetStatus: string; timeZone: string; permissions: MeterPermissions; epochs: MeterEpochRow[] }

export interface ReadingResult {
  outcome: 'accepted' | 'duplicate' | 'rejected';
  readingId: string | null;
  meterId: string | null;
  sourceRef: string | null;
  flags: string[];
  current: boolean;
  rollover: boolean;
  code: string | null;
  message: string | null;
}

export interface ReadingRow {
  id: string;
  value: number;
  lifetimeValue: number;
  delta: number | null;
  observedAt: string;
  receivedAt: string;
  source: string;
  sourceRef: string;
  epochNo: number;
  flags: string[];
  flagReason: string | null;
  supersedesReadingId: string | null;
  superseded: boolean;
  needsReason: boolean;
  recordedByName: string | null;
}

export interface ReadingPage { items: ReadingRow[]; total: number; pageNumber: number; pageSize: number; timeZone: string }

export interface DailyAggregate { day: string; readings: number; min: number; max: number; average: number; last: number; lastLifetime: number; usage: number }

export interface DailyPage { items: DailyAggregate[]; total: number; pageNumber: number; pageSize: number; timeZone: string; kind: string; unitLabel: string }

// ---------- pure helpers ----------

const numberFormat = new Intl.NumberFormat('en-US', { maximumFractionDigits: 6 });

/** A reading as the screens show it: grouped thousands, up to six decimals (numeric(20,6)), never rounded to an integer. */
export function num(value: number | null | undefined): string {
  return value === null || value === undefined ? '-' : numberFormat.format(value);
}

/** A signed change ("+8.5"); null when there is no counted predecessor. */
export function change(value: number | null | undefined): string {
  if (value === null || value === undefined) return '-';
  return (value > 0 ? '+' : '') + numberFormat.format(value);
}

/** Parses a typed number ("1,200.5" allowed); NaN when it is not a number. */
export function parseNumber(text: string | boolean | undefined | null): number {
  const t = String(text ?? '').replace(/,/g, '').trim();
  if (t === '' || !/^-?\d+(\.\d+)?$/.test(t)) return NaN;
  return Number(t);
}

/** Client checks for a reading; the server repeats them. */
export function readingErrors(v: DialogValues, meter: Pick<MeterSummary, 'kind' | 'rolloverValue'>, zone: string, now = Date.now(), valueKey = 'value', timeKey = 'observedAt'): Record<string, string> {
  const e: Record<string, string> = {};
  const raw = String(v[valueKey] ?? '').trim();
  const n = parseNumber(raw);
  if (raw === '') e[valueKey] = mtr.dlg.required;
  else if (Number.isNaN(n)) e[valueKey] = mtr.dlg.number;
  else if (meter.kind === 'cumulative' && n < 0) e[valueKey] = mtr.dlg.notNegative;
  else if (meter.rolloverValue !== null && n >= meter.rolloverValue) e[valueKey] = fmt(mtr.dlg.belowRollover, { value: num(meter.rolloverValue) });
  if (timeKey in v) {
    const ms = zonedToMs(String(v[timeKey] ?? ''), zone);
    if (Number.isNaN(ms)) e[timeKey] = mtr.dlg.time;
    else if (ms > now + CLOCK_SKEW_MS) e[timeKey] = mtr.dlg.future;
  }
  const note = String(v['note'] ?? '');
  if (note.length > 450) e['note'] = fmt(mtr.dlg.tooLong, { max: 450 });
  return e;
}

/** The instant of a site-local datetime-local value, as ISO. */
export function isoOf(local: string | boolean | undefined, zone: string): string | null {
  const ms = zonedToMs(String(local ?? ''), zone);
  return Number.isNaN(ms) ? null : new Date(ms).toISOString();
}

/** The default meter for the section's action bar: one that needs a reason, else the first active one. */
export function defaultMeter(meters: MeterSummary[]): string {
  const active = meters.filter((m) => m.status !== 'retired');
  return (active.find((m) => m.needsReasonCount > 0) ?? active[0])?.id ?? '';
}

// ---------- dialogs (rendered by the shared asset action dialog) ----------

export function addMeterDialog(assetId: string, lookups: MeterLookups): ActionDialogData {
  const d = mtr.dlg;
  return {
    title: d.addTitle, intro: d.addIntro, confirm: d.addConfirm,
    fields: [
      { key: 'name', label: d.name, kind: 'text', required: true, hint: d.nameHint, maxlength: 100 },
      { key: 'kind', label: d.kind, kind: 'radio', required: true, options: lookups.kinds.map((k) => ({ value: k, label: mtr.kinds[k] ?? k })) },
      { key: 'unitValueId', label: d.unit, kind: 'select', required: true, choose: d.chooseUnit, options: lookups.units.filter((u) => u.active).map((u) => ({ value: u.id, label: u.label })) },
      { key: 'source', label: d.source, kind: 'select', required: true, hint: d.sourceHint, options: lookups.sources.map((s) => ({ value: s, label: mtr.sources[s] ?? s })) },
      { key: 'rolloverValue', label: d.rollover, kind: 'text', hint: d.rolloverHint, show: (v) => v['kind'] === 'cumulative', maxlength: 30 },
    ],
    initial: { name: '', kind: 'cumulative', unitValueId: '', source: 'manual', rolloverValue: '' },
    validate: (v) => {
      const e: Record<string, string> = {};
      if (!String(v['name'] ?? '').trim()) e['name'] = d.required;
      else if (String(v['name']).trim().length > 100) e['name'] = fmt(d.tooLong, { max: 100 });
      if (!v['unitValueId']) e['unitValueId'] = d.required;
      const r = String(v['rolloverValue'] ?? '').trim();
      if (v['kind'] === 'cumulative' && r !== '') {
        const n = parseNumber(r);
        if (Number.isNaN(n)) e['rolloverValue'] = d.number;
        else if (n <= 0) e['rolloverValue'] = d.positive;
      }
      return e;
    },
    request: (v) => {
      const r = String(v['rolloverValue'] ?? '').trim();
      return {
        path: `/assets/${assetId}/meters`,
        body: {
          name: String(v['name']).trim(), kind: v['kind'], unitValueId: v['unitValueId'], source: v['source'],
          rolloverValue: v['kind'] === 'cumulative' && r !== '' ? parseNumber(r) : null, plausibleMin: null, plausibleMax: null,
        },
      };
    },
  };
}

export function enterReadingDialog(meter: MeterSummary, zone: string, now = Date.now()): ActionDialogData {
  const d = mtr.dlg;
  const key = `ui:${uuidv7(now)}`; // one idempotency key per dialog: a double submit or a retry stores the reading once
  return {
    title: fmt(d.enterTitle, { name: meter.name }), intro: fmt(d.enterIntro, { zone }), confirm: d.enterConfirm,
    fields: [
      { key: 'value', label: fmt(d.value, { unit: meter.unitLabel }), kind: 'text', required: true, maxlength: 30 },
      { key: 'observedAt', label: fmt(d.observedAt, { zone }), kind: 'datetime', required: true, hint: d.observedHint },
      { key: 'note', label: d.note, kind: 'textarea', maxlength: 450 },
    ],
    initial: { value: '', observedAt: localInZone(now, zone), note: '' },
    validate: (v) => readingErrors(v, meter, zone),
    request: (v) => ({
      path: `/meters/${meter.id}/readings`,
      body: { value: parseNumber(v['value'] as string), observedAt: isoOf(v['observedAt'], zone), sourceRef: key, note: String(v['note'] ?? '').trim() || null, clientTime: new Date().toISOString(), deviceId: null },
    }),
  };
}

export function replaceMeterDialog(meter: MeterSummary, zone: string, now = Date.now()): ActionDialogData {
  const d = mtr.dlg;
  return {
    title: fmt(d.replaceTitle, { name: meter.name }), intro: d.replaceIntro, confirm: d.replaceConfirm,
    fields: [
      { key: 'replacedAt', label: fmt(d.replacedAt, { zone }), kind: 'datetime', required: true },
      { key: 'initialValue', label: fmt(d.initial, { unit: meter.unitLabel }), kind: 'text', required: true, maxlength: 30 },
      { key: 'reason', label: d.reasonText, kind: 'textarea', required: true, maxlength: 450 },
    ],
    initial: { replacedAt: localInZone(now, zone), initialValue: '0', reason: '' },
    validate: (v) => {
      const e = readingErrors(v, meter, zone, Date.now(), 'initialValue', 'replacedAt');
      if (!String(v['reason'] ?? '').trim()) e['reason'] = d.required;
      return e;
    },
    request: (v) => ({
      path: `/meters/${meter.id}/replace`,
      body: { replacedAt: isoOf(v['replacedAt'], zone), initialValue: parseNumber(v['initialValue'] as string), reason: String(v['reason']).trim(), rowVersion: meter.rowVersion },
    }),
  };
}

export function reasonDialog(meter: MeterSummary, readingId: string, value: number): ActionDialogData {
  const d = mtr.dlg;
  return {
    title: fmt(d.reasonTitle, { name: meter.name }), intro: fmt(d.reasonIntro, { value: num(value) }), confirm: d.reasonConfirm,
    fields: [
      { key: 'reason', label: d.reason, kind: 'radio', required: true, options: ['rollover', 'replaced', 'correction'].map((r) => ({ value: r, label: mtr.reasons[r] })) },
      { key: 'correctedValue', label: fmt(d.corrected, { unit: meter.unitLabel }), kind: 'text', hint: d.correctedHint, required: (v) => v['reason'] === 'correction', show: (v) => v['reason'] === 'correction', maxlength: 30 },
      { key: 'note', label: d.note, kind: 'textarea', maxlength: 450 },
    ],
    initial: { reason: '', correctedValue: '', note: '' },
    validate: (v) => {
      const e: Record<string, string> = {};
      if (!v['reason']) e['reason'] = d.required;
      if (v['reason'] === 'correction') Object.assign(e, readingErrors(v, meter, '', Date.now(), 'correctedValue', '__none'));
      if (String(v['note'] ?? '').length > 450) e['note'] = fmt(d.tooLong, { max: 450 });
      return e;
    },
    request: (v) => ({
      path: `/meter-readings/${readingId}/resolve`,
      body: { reason: v['reason'], correctedValue: v['reason'] === 'correction' ? parseNumber(v['correctedValue'] as string) : null, note: String(v['note'] ?? '').trim() || null },
    }),
  };
}

export function correctDialog(meter: MeterSummary, reading: Pick<ReadingRow, 'id' | 'value'>): ActionDialogData {
  const d = mtr.dlg;
  return {
    title: fmt(d.correctTitle, { value: num(reading.value) }), intro: d.correctIntro, confirm: d.correctConfirm,
    fields: [
      { key: 'value', label: fmt(d.value, { unit: meter.unitLabel }), kind: 'text', required: true, maxlength: 30 },
      { key: 'note', label: d.correctNote, kind: 'textarea', required: true, maxlength: 450 },
    ],
    initial: { value: String(reading.value), note: '' },
    validate: (v) => {
      const e = readingErrors(v, meter, '', Date.now(), 'value', '__none');
      if (!String(v['note'] ?? '').trim()) e['note'] = d.required;
      return e;
    },
    request: (v) => ({ path: `/meter-readings/${reading.id}/correct`, body: { value: parseNumber(v['value'] as string), note: String(v['note']).trim() } }),
  };
}

export function retireMeterDialog(meter: MeterSummary): ActionDialogData {
  const d = mtr.dlg;
  return {
    title: fmt(d.retireTitle, { name: meter.name }), intro: d.retireIntro, confirm: d.retireConfirm, danger: true,
    fields: [{ key: 'reason', label: d.retireReason, kind: 'textarea', required: true, maxlength: 450 }],
    initial: { reason: '' },
    validate: (v): Record<string, string> => (String(v['reason'] ?? '').trim() ? {} : { reason: d.required }),
    request: (v) => ({ path: `/meters/${meter.id}/retire`, body: { reason: String(v['reason']).trim(), rowVersion: meter.rowVersion } }),
  };
}
