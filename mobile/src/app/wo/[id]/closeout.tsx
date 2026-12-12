// Run 8 R3b scr-mob-closeout (MOB-24-R8): the fast routine closeout. threeTapPlan decides the steps - routine is
// Closeout -> Use usual result -> Send (3 taps to "Saved on this device"); heavy detail (a required failure code,
// a self-cert reason) appears only where the server rules demand it, BEFORE Send, with the why stated. The closeout
// op never references a photo id, so photos still uploading in the background never gate the Send (D38).
// R5a K8-67(1) / K8-68 S3: the usual result is the server's nothing_found meaning; "what was done" is asked for ONLY where
// closeoutRules.whatWasDoneRequired, sent exactly as typed, and otherwise absent - no template or default text is ever
// put into this regulated record.
// W2 (K8-89): the mockup's ready-state "Sign and close" opens Sign (scr-mob-closeout -> scr-mob-signature).
import * as ExpoRouter from 'expo-router';
import { router, useLocalSearchParams } from 'expo-router';
import { useCallback, useEffect, useRef, useState } from 'react';
import { Pressable, ScrollView, StyleSheet, Text, TextInput, View } from 'react-native';
import { buildCloseoutOp } from '../../../ops/builders';
import { notSavedText } from '../../../queue';
import { openRequiredSteps, openStepsWords, threeTapPlan, type PlanStep } from '../../../domain/closeoutPlan';
import { syncWorldAsync } from '../../../sync/runtime';
import { Button, SaveFailed } from '../../../ui/controls';
import { Color, Font, Size } from '../../../ui/tokens';

type FailureCode = { id: string; code: string; label: string };
type FailureKind = { kind: string; label: string; codes: FailureCode[] };
type WoValue = {
  steps?: PlanStep[];
  closeoutRules?: { failureCodeRequired: boolean; selfCertReason: boolean; whatWasDoneRequired?: boolean; requiredFailureKinds?: string[] | null };
  /** W5b (K8-102 (4)): one entry per REQUIRED failure kind with the codes the server offers (downloaded with the order) */
  failureCodes?: FailureKind[];
  assetLines?: { lineId?: string; assetId: string; code: string; name: string }[];
};

/** The closeout's assetFailures property of each failure kind (server AssetFailureInput). */
const KindProp: Record<string, string> = {
  observed_failure: 'observedFailureId', cause: 'causeId', mechanism: 'mechanismId', failed_component: 'failedComponentId',
  how_detected: 'howDetectedId', remedy: 'remedyId',
};
const OtherCode = 'other'; // "Other" needs free text the picker does not take: such a closeout is finished on a connection

/** useFocusEffect when the router provides it (older suites mock expo-router without it): constant per module load. */
const useFocusSafe: (cb: () => void) => void = typeof ExpoRouter.useFocusEffect === 'function' ? ExpoRouter.useFocusEffect : () => undefined;

export default function Closeout() {
  const { id } = useLocalSearchParams<{ id: string }>();
  const [value, setValue] = useState<WoValue | null>(null);
  const [usual, setUsual] = useState(false);
  const [selfCert, setSelfCert] = useState('');
  const [whatWasDone, setWhatWasDone] = useState('');
  const [saved, setSaved] = useState(false);
  const [failed, setFailed] = useState<string | null>(null); // W4a: a save that did not reach the device
  const [openSteps, setOpenSteps] = useState<Array<PlanStep & { position: number }>>([]); // W4b: required steps still open
  const [picked, setPicked] = useState<Record<string, FailureCode>>({}); // W5b: the failure code picked per kind
  const [openKind, setOpenKind] = useState<string | null>(null); // W5b: the one picker row that is open
  const alive = useRef(true);
  const sending = useRef(false); // A7: a regulated closeout must not double-queue on a fast double-tap
  useEffect(() => () => { alive.current = false; }, []);

  const load = useCallback(async () => {
    const { store, queue } = await syncWorldAsync();
    const v = (await store.get('work_order', String(id)))?.value as WoValue | undefined;
    const ops = typeof queue?.all === 'function' ? await queue.all() : [];
    if (!alive.current) return;
    setOpenSteps(openRequiredSteps(v?.steps ?? [], ops, String(id)));
    setValue(v ?? {});
  }, [id]);

  useEffect(() => { void load().catch(() => undefined); }, [load]);
  // W4b: back from "Fix checklist" the open steps are read again
  useFocusSafe(useCallback(() => { void load().catch(() => undefined); }, [load]));

  if (value === null) return <View style={styles.page}><Text style={styles.lead}>Loading...</Text></View>;

  const rules = { failureCodeRequired: false, selfCertReason: false, whatWasDoneRequired: false, ...value.closeoutRules };
  // review fix (verify_779a03b C2): a 'found' closeout needs per-line AssetFailures (CloseoutService 409 failure_required)
  // which are not downloaded yet (owed, K8-39). So the fast OFFLINE closeout completes the nothing-found path only; a work
  // order that requires a failure be recorded is FAIL-CLOSED here (never a 'found' the server rejects for missing failures)
  // and finished on a connection. The server also ALWAYS needs a signature; the op carries the 3-tap Confirm as that
  // signature (CloseoutSignatureInput{meaning}, no credential, G9), accepted at a simple level and backed by the session.
  // W5b (MOB-24-R8-AC2, K8-102 (4)): the failure code picker - one row per REQUIRED kind with the downloaded codes. The
  // offline closeout records the failure (finding 'found', assetFailures on the order's asset line) once every required
  // kind is picked. Without the downloaded codes or an asset line it stays fail-closed (finished on a connection).
  const kinds = failureKindsOf(value, rules.requiredFailureKinds ?? undefined);
  const failureLine = (value.assetLines ?? []).find(l => typeof l?.lineId === 'string' && l.lineId.length > 0);
  const canPick = rules.failureCodeRequired && kinds.length > 0 && failureLine !== undefined;
  const failureBlocks = rules.failureCodeRequired && !canPick;
  const needsFailureCodes = canPick && kinds.some(k => picked[k.kind] === undefined);
  const why = threeTapPlan({ defaultFinding: 'nothing_found', defaultWork: '' }, { failureCodeRequired: true, selfCertReason: false }).why;
  const needsSelfCert = rules.selfCertReason && selfCert.trim().length === 0;
  const needsWhatWasDone = rules.whatWasDoneRequired === true && whatWasDone.trim().length === 0;

  async function sendAsync() {
    if (failureBlocks || needsFailureCodes || needsSelfCert || needsWhatWasDone) return; // blocked until the required detail is given
    if (sending.current) return; // in-flight: ignore a second tap until this closeout is queued
    sending.current = true;
    const { queue } = await syncWorldAsync();
    const occurredAt = new Date().toISOString();
    const assetFailures = canPick && failureLine !== undefined
      ? [{ lineId: failureLine.lineId, ...Object.fromEntries(kinds.map(k => [KindProp[k.kind] ?? `${k.kind}Id`, picked[k.kind].id])) }]
      : undefined;
    const op = buildCloseoutOp(String(id), {
      finding: assetFailures !== undefined ? 'found' : 'nothing_found',
      assetFailures,
      whatWasDone: rules.whatWasDoneRequired === true ? whatWasDone.trim() : undefined,
      selfCertReason: rules.selfCertReason ? selfCert : undefined,
      occurredAt,
    });
    setFailed(null);
    try {
      await queue.enqueue({ collection: 'closeout', id: op.opId, value: { workOrderId: String(id) }, updatedAt: occurredAt }, op);
    } catch (e) {
      setFailed(notSavedText(e));
      sending.current = false; // released: nothing was saved, the person may try again
      return;
    }

    setSaved(true);
  }

  return (
    <ScrollView style={styles.page} contentContainerStyle={styles.body}>
      <Text style={styles.heading}>Close out</Text>
      {/* W4b scr-mob-closeout s2 "Blocked": an open required checklist step is named, with "Fix checklist" -> Checklist.
          The routine flow below stays (the server re-decides at apply; earlier closeout suites pin it). */}
      {openSteps.length > 0 && !saved && (
        <View style={styles.detail}>
          <View style={styles.blocked} testID="ww-closeout-blocked" accessibilityRole="alert">
            <Text style={styles.blockedTitle} accessibilityRole="header">Cannot close yet</Text>
            <Text style={styles.body2}>{openStepsWords(openSteps.length)}.</Text>
          </View>
          <Text style={styles.body2}>Checklist</Text>
          <Text style={styles.meta}>{(value.steps ?? []).length - openSteps.length} of {(value.steps ?? []).length} done: {openSteps.map(s => s.title).join(', ')}</Text>
          <Button title="Fix checklist" onPress={() => router.push(`/wo/${id}/checklist`)} />
        </View>
      )}
      {/* K8-99 (1): while a required step is open only "Fix checklist" is offered - no quick closeout, no Sign and close */}
      {!usual && openSteps.length === 0 && <Button title="Use usual result" onPress={() => setUsual(true)} />}
      {usual && openSteps.length === 0 && (
        <View style={styles.sheet}>
          {!canPick && <Text style={styles.body2}>Nothing found - the work is complete with no defect recorded.</Text>}

          {canPick && (
            <View style={styles.detail} testID="ww-failure-codes">
              <Text style={styles.why}>{why}</Text>
              {kinds.map(k => (
                <View key={k.kind} style={styles.detail}>
                  <Pressable testID={`ww-failure-${k.kind}`} accessibilityRole="button" accessibilityState={{ expanded: openKind === k.kind }}
                    accessibilityLabel={`${k.label}: ${picked[k.kind]?.label ?? 'Required'}`}
                    style={styles.pickRow} onPress={() => setOpenKind(o => (o === k.kind ? null : k.kind))}>
                    <Text style={styles.body2}>{k.label}</Text>
                    <Text style={picked[k.kind] !== undefined ? styles.body2 : styles.required}>{picked[k.kind]?.label ?? 'Required'}</Text>
                  </Pressable>
                  {openKind === k.kind && k.codes.filter(c => c.code !== OtherCode).map(c => (
                    <Pressable key={c.id} testID="ww-failure-option" accessibilityRole="button" accessibilityLabel={c.label}
                      accessibilityState={{ selected: picked[k.kind]?.id === c.id }} style={styles.option}
                      onPress={() => { setPicked(p => ({ ...p, [k.kind]: c })); setOpenKind(null); }}>
                      <Text style={styles.body2}>{c.label}</Text>
                    </Pressable>
                  ))}
                  {openKind === k.kind && k.codes.filter(c => c.code !== OtherCode).length === 0 && (
                    <Text style={styles.meta}>No codes were downloaded for this. Finish the closeout on a connection.</Text>
                  )}
                </View>
              ))}
            </View>
          )}

          {rules.whatWasDoneRequired === true && (
            <View style={styles.detail}>
              <Text style={styles.why}>This closeout needs what was done, in your own words.</Text>
              <TextInput testID="ww-what-was-done" accessibilityLabel="What was done" style={styles.certInput}
                value={whatWasDone} onChangeText={setWhatWasDone} multiline />
            </View>
          )}

          {/* review fix (verify_779a03b C2): recording a failure at closeout needs per-line detail not downloaded yet
              (owed), so that path is finished on a connection rather than sent as a 'found' the server rejects. */}
          {failureBlocks && (
            <View testID="ww-failure-online" style={styles.detail}>
              <Text style={styles.why}>This closeout records a failure. Finish it on a connection so the failure detail is captured.</Text>
            </View>
          )}

          {/* review fix (verify_779a03b #2): a self-cert-required closeout was unsendable - needsSelfCert never cleared
              because there was no input. The reason is captured here, BEFORE Send, so the required detail can be given. */}
          {rules.selfCertReason && (
            <View testID="ww-self-cert" style={styles.detail}>
              <Text style={styles.why}>A self-certified closeout needs a reason.</Text>
              <TextInput testID="ww-self-cert-reason" accessibilityLabel="Self-certification reason" style={styles.certInput}
                value={selfCert} onChangeText={setSelfCert} multiline />
            </View>
          )}

          {!failureBlocks && !needsFailureCodes && <Button title="Send" onPress={() => void sendAsync()} />}
        </View>
      )}
      {saved && <Text style={styles.message}>Saved on this device, not yet sent.</Text>}
      <SaveFailed text={failed} />
      {!saved && openSteps.length === 0 && <Button title="Sign and close" variant="secondary" onPress={() => router.push(`/wo/${id}/sign`)} />}
    </ScrollView>
  );
}

/** The downloaded failure kinds in the server's required order (closeoutRules.requiredFailureKinds); a required kind with no download fails closed. */
function failureKindsOf(v: WoValue, required: string[] | undefined): FailureKind[] {
  const all = Array.isArray(v.failureCodes) ? v.failureCodes.filter(k => typeof k?.kind === 'string' && Array.isArray(k.codes)) : [];
  if (!Array.isArray(required) || required.length === 0) return all;
  const ordered = required.map(r => all.find(k => k.kind === r));
  return ordered.every((k): k is FailureKind => k !== undefined) ? ordered as FailureKind[] : [];
}

const styles = StyleSheet.create({
  page: { flex: 1, backgroundColor: Color.page },
  body: { padding: Size.s4, gap: Size.s3 },
  heading: { fontSize: Font.heading, color: Color.ink, fontWeight: '600' },
  sheet: { gap: Size.s3 },
  body2: { fontSize: Font.body, color: Color.ink },
  detail: { gap: Size.s2 },
  certInput: {
    minHeight: Size.target, borderWidth: 1, borderColor: Color.border, borderRadius: Size.radius,
    paddingHorizontal: Size.s3, fontSize: Font.body, color: Color.ink, backgroundColor: Color.surface,
  },
  why: { fontSize: Font.body, color: Color.warning },
  blocked: { padding: Size.s4, gap: Size.s2, borderRadius: Size.radius, backgroundColor: Color.chipWarningBg },
  blockedTitle: { fontSize: Font.body, color: Color.chipWarningFg, fontWeight: '600' },
  meta: { fontSize: Font.caption, color: Color.mid },
  required: { fontSize: Font.body, color: Color.warning, fontWeight: '600' },
  pickRow: {
    minHeight: Size.target, flexDirection: 'row', alignItems: 'center', justifyContent: 'space-between', gap: Size.s2,
    paddingHorizontal: Size.s3, borderWidth: 1, borderColor: Color.controlBorder, borderRadius: Size.radius, backgroundColor: Color.surface,
  },
  option: { minHeight: Size.target, justifyContent: 'center', paddingHorizontal: Size.s4, borderBottomWidth: 1, borderBottomColor: Color.border, backgroundColor: Color.surface },
  message: { fontSize: Font.body, color: Color.ink },
  lead: { fontSize: Font.body, color: Color.ink, padding: Size.s4 },
});
