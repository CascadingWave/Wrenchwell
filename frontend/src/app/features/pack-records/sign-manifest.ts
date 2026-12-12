import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';
import { fmt } from '../../core/i18n';
import { rr } from '../../core/strings/regulated-records';

/** Run 15 R1 (REC-09, spec 4.6): what the record is (type label, status and counts; never field values). */
export interface SignContentSummary {
  recordTypeLabel?: string | null;
  typeLabel?: string | null;
  recordType?: string | null;
  status?: string | null;
  statusLabel?: string | null;
  fieldCount?: number | null;
  fields?: number | null;
  entryCount?: number | null;
  entriesSigned?: number | null;
  entries?: number | null;
}

/** Run 15 R1 (REC-09): the signing statement in force (only one with supplied text; a placeholder answers null). */
export interface SignStatement { code: string; version: number | string; text: string }

/** Run 15 R1 (REC-08, REC-09): the additive signing-screen fields of GET /pack-records/{id}/signature-policy. */
export interface SignPolicyFields {
  signerName?: string | null;
  recordVersion?: number | null;
  recordTitle?: string | null;
  contentSummary?: SignContentSummary | string | null;
  statement?: SignStatement | null;
  meanings?: (string | { code: string; label?: string | null })[] | null;
}

/** The active meanings of a policy answer as {code, label}, or null when the answer carries no meanings list (an older server). */
export function meaningChoices(p: SignPolicyFields | null | undefined): { code: string; label: string }[] | null {
  if (!p || !Array.isArray(p.meanings)) return null;
  return p.meanings
    .map((m) => (typeof m === 'string' ? { code: m, label: m } : { code: m?.code ?? '', label: m?.label || m?.code || '' }))
    .filter((m) => m.code !== '');
}

const num = (...xs: (number | null | undefined)[]) => xs.find((x) => typeof x === 'number');

/** The content summary as one line (type label, status, counts). */
export function summaryLine(s: SignContentSummary | string | null | undefined): string | null {
  if (s === null || s === undefined) return null;
  if (typeof s === 'string') return s || null;
  const parts: string[] = [];
  const type = s.recordTypeLabel ?? s.typeLabel ?? s.recordType;
  if (type) parts.push(type);
  const status = s.statusLabel ?? s.status;
  if (status) parts.push(fmt(rr.manifest.statusLine, { status }));
  const f = num(s.fieldCount, s.fields);
  if (f !== undefined) parts.push(fmt(rr.manifest.fields, { n: f }));
  const e = num(s.entryCount, s.entriesSigned, s.entries);
  if (e !== undefined) parts.push(fmt(rr.manifest.entries, { n: e }));
  return parts.length ? parts.join(', ') : null;
}

/**
 * Run 15 R1 (REC-09, spec 4.6): the lines a signing dialog shows before the password field: the signer's name (will be recorded), the record
 * title and version, the content summary and the statement. The statement line is drawn only when the policy answers one with text (a
 * placeholder statement answers null: no placeholder text is ever shown as if it were a statement). Nothing is drawn without a policy answer.
 */
@Component({
  selector: 'ww-sign-manifest',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    @if (shown()) {
      <section class="ww-card" data-testid="sign-manifest" [attr.aria-label]="s.title">
        <dl class="ww-kv">
          @if (policy()?.signerName; as n) { <dt>{{ s.signer }}</dt><dd>{{ signerLine(n) }}</dd> }
          @if (recordLine(); as r) { <dt>{{ s.record }}</dt><dd>{{ r }}</dd> }
          @if (summary(); as x) { <dt>{{ s.content }}</dt><dd>{{ x }}</dd> }
        </dl>
        @if (statement(); as st) {
          <div data-testid="sign-statement"><p><strong>{{ s.statement }}:</strong> {{ st.text }}</p>
            <p class="ww-hint">{{ statementRef(st) }}</p></div>
        }
      </section>
    }
  `,
})
export class SignManifest {
  readonly policy = input<SignPolicyFields | null>(null);
  readonly s = rr.manifest;
  readonly summary = computed(() => summaryLine(this.policy()?.contentSummary));
  readonly statement = computed(() => {
    const st = this.policy()?.statement;
    return st && typeof st.text === 'string' && st.text.trim() ? st : null;
  });
  readonly recordLine = computed(() => {
    const p = this.policy();
    if (!p || (!p.recordTitle && p.recordVersion == null)) return null;
    return p.recordVersion == null ? (p.recordTitle ?? null) : fmt(rr.manifest.recordLine, { title: p.recordTitle ?? '', version: p.recordVersion });
  });
  readonly shown = computed(() => !!this.policy()?.signerName || !!this.recordLine() || !!this.summary() || !!this.statement());
  signerLine = (name: string) => fmt(rr.manifest.willBeRecorded, { name });
  statementRef = (st: SignStatement) => fmt(rr.manifest.statementRef, { code: st.code, version: String(st.version) });
}
