import { ApiError } from '../../core/api';

/**
 * Run 9 R1 calculation shapes (backend CalculationContracts.cs, JSON camelCase) and pure helpers. Decimals travel as strings (D3): the
 * browser never turns a value into a JS number, never rounds and never calculates; the server runs every calculation.
 */

/** A declared input, result or parameter of a calculation (CalcField). An older reading of the list sends the bare name. */
export interface CalcField {
  name: string;
  type?: string | null;
  unit?: string | null;
  scale?: number | null;
  required?: boolean;
}

export interface CalcDescriptor {
  name: string;
  version: number;
  title?: string;
  citation: string;
  inputs: (CalcField | string)[];
  results: (CalcField | string)[];
  parameters?: (CalcField | string)[];
  events: ({ eventName: string } | string)[];
  seriesScope?: string;
}

export interface CalcParameterSet {
  id: string;
  code: string;
  calculation: string;
  calculationVersion: number;
  setVersion: number;
  parameters: Record<string, string>;
  citation: string;
  effectiveFrom: string;
  effectiveTo: string | null;
  status: string;
  packCode: string | null;
  createdBy: string;
  createdByName?: string | null;
  approvedBy: string | null;
  approvedByName?: string | null;
  approvedAt?: string | null;
  rowVersion?: number;
}

export interface CalcRun {
  id: string;
  calculation: string;
  version: number;
  parameterSetId: string;
  parameterSetCode: string;
  parameterSetVersion?: number;
  inputs: Record<string, string>;
  results: Record<string, string>;
  asOfDate: string;
  occurredAt: string;
  recordedAt?: string;
  createdAt?: string;
  actorKind: string;
  siteId: string | null;
  subjectKind?: string | null;
  subjectId?: string | null;
  supersedesRunId: string | null;
  supersededByRunId: string | null;
  correctionReason: string | null;
  resultHash?: string;
  emittedEvents: string[];
}

export interface CalcReplay {
  match: boolean;
  storedResults: Record<string, string>;
  replayedResults: Record<string, string>;
  storedResultHash: string;
  replayedResultHash: string;
}

/** A list answer: the server wraps lists in { items }; a bare array is read too. */
export function itemsOf<T>(b: T[] | { items?: T[] } | null | undefined): T[] {
  return Array.isArray(b) ? b : (b?.items ?? []);
}

export function fieldOf(f: CalcField | string): CalcField {
  return typeof f === 'string' ? { name: f } : f;
}

export function eventName(e: { eventName: string } | string): string {
  return typeof e === 'string' ? e : e.eventName;
}

/** "quantity_added" -> "Quantity added" (the label of a declared field; the code is the server's name). */
export function labelOf(name: string): string {
  const t = name.replace(/_/g, ' ').trim();
  return t.charAt(0).toUpperCase() + t.slice(1);
}

/** The option label of a calculation ("ratio_annualized v1") and its select value ("ratio_annualized@1"). */
export const calcLabel = (c: { name: string; version: number }) => `${c.name} v${c.version}`;
export const calcKey = (c: { name: string; version: number }) => `${c.name}@${c.version}`;

/**
 * The parameters a set of this calculation carries: the server's declaration, else (an older answer without it) the names used by the
 * sets already stored for the calculation.
 */
export function parametersOf(c: CalcDescriptor | undefined, sets: CalcParameterSet[]): CalcField[] {
  if (!c) return [];
  if (c.parameters?.length) return c.parameters.map(fieldOf);
  const names = new Set<string>();
  for (const s of sets) if (s.calculation === c.name) for (const k of Object.keys(s.parameters ?? {})) names.add(k);
  return [...names].map((name) => ({ name, required: false }));
}

/** A decimal written with digits only ("6.000", "-0.5"); never an exponent, a sign alone or a thousands separator (D3). */
export const DECIMAL = /^-?\d+(\.\d+)?$/;
export const INTEGER = /^-?\d+$/;

/** The digits after the point of a decimal text. */
export function decimals(v: string): number {
  const dot = v.indexOf('.');
  return dot < 0 ? 0 : v.length - dot - 1;
}

/** A value that reads as a number to JavaScript but is not a plain decimal ("1e3", "0x10", "1,000.5", " 5"): refused for every field. */
export function numberLike(v: string): boolean {
  const t = v.trim();
  if (!t || DECIMAL.test(v)) return false;
  return /^[+-]?(\d[\d,_]*\.?\d*|\.\d+)(e[+-]?\d+)?$/i.test(t) || /^0x[0-9a-f]+$/i.test(t) || /^[+-]?(infinity|nan)$/i.test(t);
}

/** The field keys of a 422 problem: "inputs.quantity_added" -> "quantity_added", "Code" -> "code". */
export function fieldErrorsOf(x: ApiError): Record<string, string> {
  const out: Record<string, string> = {};
  for (const [k, v] of Object.entries(x.fieldErrors())) {
    const last = k.split('.').pop() ?? k;
    out[/^[A-Z][a-z]/.test(last) ? last.charAt(0).toLowerCase() + last.slice(1) : last] = v;
  }
  return out;
}
