// Run 8 R3b scr-mob-signature (MOB-18): offline signing. The signer re-authenticates LOCALLY with their own app
// PIN (the unlock module), and the queued op carries a device ATTESTATION - never a credential value (G9). Part 11
// style signing stays online ("Needs a connection to sign", no op). On a shared device EVERY signature needs that
// user's own PIN entry - a phone unlock is the device's identity, not the signer's - so the field clears after each.
import { useLocalSearchParams } from 'expo-router';
import { useEffect, useRef, useState } from 'react';
import { StyleSheet, Text, TextInput, View } from 'react-native';
import { buildDeviceAttestation, buildSignatureOp, signingGate } from '../../../auth/signing';
import { unlockWithPinAsync } from '../../../auth/appLock';
import * as ws from '../../../workstation';
import { workstation } from '../../../workstation';
import { deviceRowIdAsync } from '../../../auth/session';
import { notSavedText } from '../../../queue';
import { syncWorldAsync } from '../../../sync/runtime';
import { opAuthorId } from '../../../ops/builders';
import { Button, SaveFailed } from '../../../ui/controls';
import { Color, Font, Size } from '../../../ui/tokens';

type Settings = { part11: boolean; workstation: boolean };
type Step = { id: string; stepType?: string };

export default function Sign() {
  const { id, stepId } = useLocalSearchParams<{ id: string; stepId?: string }>();
  const [settings, setSettings] = useState<Settings | null>(null);
  const [signatureStep, setSignatureStep] = useState<string | null>(null);
  const [pin, setPin] = useState('');
  const [message, setMessage] = useState<string | null>(null);
  const [failed, setFailed] = useState<string | null>(null); // W4a: a save that did not reach the device
  const alive = useRef(true);
  const sending = useRef(false); // A7: a regulated signature must never double-queue on a fast double-tap
  useEffect(() => () => { alive.current = false; }, []);

  useEffect(() => {
    void (async () => {
      const { store } = await syncWorldAsync();
      const s = (await store.get('lookup', 'signature_settings'))?.value as Settings | undefined;
      // the signed subject is a work_order_STEP (A1): the stepId param, else the WO's signature step from the store
      const steps = (await store.get('work_order', String(id)))?.value as { steps?: Step[] } | undefined;
      const step = stepId ?? steps?.steps?.find(st => st.stepType === 'signature')?.id ?? steps?.steps?.[0]?.id ?? null;
      if (alive.current) { setSettings(s ?? null); setSignatureStep(step); }
    })();
  }, [id, stepId]);

  if (settings === null) {
    // review fix (verify_779a03b A4): the signature level is REGULATED - without the downloaded setting we FAIL
    // CLOSED (a Part 11 tenant must never be told it signed offline). No setting = needs a connection.
    return <View style={styles.page}><Text style={styles.block}>Needs a connection to sign</Text></View>;
  }

  // offline is the device's normal case; Part 11 style is the only gate that forbids signing here (R8-33)
  const gate = signingGate({ part11: settings.part11, online: false, workstation: settings.workstation, sameUserVerified: true });
  if (gate === 'needs_connection') {
    return <View style={styles.page}><Text style={styles.block}>Needs a connection to sign</Text></View>;
  }

  async function confirmAsync() {
    if (pin.trim().length === 0) return; // a shared device needs that user's OWN entry; an empty Confirm does nothing
    if (signatureStep === null) { setMessage('This work order has no signature step to sign.'); return; }
    if (sending.current) return; // in-flight: ignore a second tap until this signature is queued
    sending.current = true;
    const deviceRowId = await deviceRowIdAsync();
    if (deviceRowId === null) { setMessage('This device is not registered. Sign in again.'); sending.current = false; return; }
    // R4b MOB-22 / MOB-18: on a workstation the signer is the SIGNED-IN profile and only THEIR own PIN verifies.
    // K8-66 (5): a workstation signature with NO signed-in workstation user is refused - the device app-lock PIN is
    // never used for it (a phone unlock is the device's identity, not the signer's)
    const signer = workstation().current();
    const workstationDevice = settings?.workstation === true || signer !== null
      || (typeof ws.deviceModeCached === 'function' && ws.deviceModeCached() === 'workstation');
    if (workstationDevice && signer === null) {
      setMessage('Sign in on this device with your badge or email first. A phone unlock cannot sign here.');
      setPin(''); sending.current = false; return;
    }

    // K8-119 #4 (scr-mob-signature s3): a refused signing PIN says why - "That PIN is not right. N tries left.", the delay,
    // or (locked) "Sign in online to continue."
    let refusal: string | null = null;
    if (signer !== null) {
      const station = workstation();
      if (typeof station.verifyPinDetailAsync === 'function') {
        const check = await station.verifyPinDetailAsync(signer.userId, pin);
        if (!check.ok) refusal = typeof ws.pinRefusalWords === 'function' ? ws.pinRefusalWords(check) : 'That PIN was not accepted.';
      } else if (!(await station.verifyPinAsync(signer.userId, pin))) {
        refusal = 'That PIN was not accepted.';
      }
    } else if (!(await unlockWithPinAsync(pin)).ok) {
      refusal = 'That PIN was not accepted.';
    }

    if (refusal !== null) { setMessage(refusal); setPin(''); sending.current = false; return; }
    const { queue } = await syncWorldAsync();
    const attestation = buildDeviceAttestation({ deviceId: deviceRowId, verifiedAtMs: Date.now() }); // the DEVICE ROW id
    const op = buildSignatureOp({
      workOrderId: String(id), subjectType: 'work_order_step', subjectId: signatureStep,
      meaning: 'Completed', signer: signer?.userId ?? opAuthorId(), occurredAt: new Date().toISOString(), attestation,
      lateReason: 'Signed offline; synced when back in coverage', // an offline signature is late at sync (finding 4)
    });
    setFailed(null);
    try {
      await queue.enqueue({ collection: 'signature', id: op.opId, value: { workOrderId: String(id) }, updatedAt: op.occurredAt }, op);
    } catch (e) {
      setMessage(null);
      setFailed(notSavedText(e)); // the signature was NOT stored: nothing is signed
      setPin(''); sending.current = false; return;
    }

    setPin(''); // workstation mode: the next signature demands a fresh own entry
    setMessage('Signed - saved on this device, not yet sent.');
    sending.current = false; // released: a shared device's next signer may now enter their own PIN
  }

  return (
    <View style={styles.page}>
      <Text style={styles.heading}>Sign</Text>
      {settings.workstation && <Text style={styles.caption}>Shared device: enter your own PIN. A phone unlock cannot be used here.</Text>}
      <TextInput testID="ww-sign-pin" accessibilityLabel="Your PIN" style={styles.input} value={pin}
        onChangeText={setPin} keyboardType="number-pad" secureTextEntry maxLength={12} />
      <Button title="Confirm signature" onPress={() => void confirmAsync()} />
      {message !== null && <Text style={styles.message}>{message}</Text>}
      <SaveFailed text={failed} />
    </View>
  );
}

const styles = StyleSheet.create({
  page: { flex: 1, backgroundColor: Color.page, padding: Size.s4, gap: Size.s3 },
  heading: { fontSize: Font.heading, color: Color.ink, fontWeight: '600' },
  caption: { fontSize: Font.caption, color: Color.mid },
  block: { fontSize: Font.body, color: Color.warning, fontWeight: '600' },
  input: {
    minHeight: Size.target, borderWidth: 1, borderColor: Color.border, borderRadius: Size.radius,
    paddingHorizontal: Size.s3, fontSize: Font.heading, color: Color.ink, backgroundColor: Color.surface, textAlign: 'center',
  },
  message: { fontSize: Font.body, color: Color.ink },
  lead: { fontSize: Font.body, color: Color.ink },
});
