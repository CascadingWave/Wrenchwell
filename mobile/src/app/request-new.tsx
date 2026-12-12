// Run 8 R3b scr-mob-request-new (MR8-19): create a request offline. The asset resolves from the LOCAL code index
// only; the draft wears "Draft <code> (number assigned when sent)" until it syncs; a safety concern is queued FIRST
// (nothing blocks it) and the screen says plainly it has not been sent - phone the supervisor. "Work order" is
// offered only when the cached permission set carries work_orders.create (the server re-checks at apply, D28).
// R5a MR8-19 (K8-67 2, K8-39 b discharged): "Work order" creates a REAL work order offline - type, priority and location
// are picked from the downloaded lookup wo_lookups (their valueIds / the location id are sent), Save queues
// buildWorkOrderOp (POST /work-orders, no siteId - the location carries the site) under its client id.
// W3b (K8-92 (1), K8-94 (1), MR8-19-AC1): Request mode has "Add photo" (the "From library" source of scr-mob-camera);
// the form holds its request client id from the start, so its photos ride the upload queue behind the request op and
// post to /requests/{id}/attachments only once that op is applied; photos of a form left without Save leave the
// device. The asset index is re-read after EVERY sync pass (engine.onPass, the K8-90 pattern): a form opened while the
// first download runs still resolves the asset once it lands.
import { useEffect, useRef, useState } from 'react';
import { Pressable, ScrollView, StyleSheet, Text, TextInput, View } from 'react-native';
import { createCodeIndex, resolveOffline, type ScanRecord } from '../scan/parse';
import { buildRequestOp, buildWorkOrderOp } from '../ops/builders';
import { client, uuidV7 } from '../auth/session';
import { log } from '../diag/log';
import { photoServiceFor, type PhotoService } from '../media/photoService';
import { pickFromLibraryAsync } from '../media/picker';
import { canAddPhoto } from '../media/photos';
import type { LocalStore } from '../store/types';
import { notSavedText } from '../queue';
import { syncWorldAsync } from '../sync/runtime';
import { Button, SaveFailed } from '../ui/controls';
import { Color, Font, Size } from '../ui/tokens';

type LookupType = { valueId: string; code: string; label: string };
type LookupPriority = { valueId: string; code: string; label: string; rank?: number };
type LookupLocation = { id: string; siteId?: string; name: string; path?: string };
type WoLookups = { types?: LookupType[]; priorities?: LookupPriority[]; locations?: LookupLocation[] };
type Resolved = { code: string; name: string; id: string; siteId?: string; locationId?: string };

/** The downloaded assets as a code index (the local index only - never the network). */
async function readIndexAsync(store: LocalStore): Promise<Map<string, ScanRecord>> {
  const assets = (await store.list('asset')).map(r => {
    const v = r.value as { code: string; name: string; siteId?: string; locationId?: string };
    return { kind: 'asset', code: v.code, id: r.id, name: v.name, siteId: v.siteId, locationId: v.locationId };
  });
  return createCodeIndex(assets as unknown as ScanRecord[]);
}

export default function RequestNew() {
  const [index, setIndex] = useState<Map<string, ScanRecord> | null>(null);
  const [permissions, setPermissions] = useState<string[]>([]);
  const [assetCode, setAssetCode] = useState('');
  const [resolved, setResolved] = useState<Resolved | null>(null);
  const [unknown, setUnknown] = useState(false);
  const [description, setDescription] = useState('');
  const [safety, setSafety] = useState(false);
  const [draft, setDraft] = useState<string | null>(null);
  // W4b (MOB-08-R8-AC1): the saved record's op, and the server's number / reference once that op is applied
  const [sentAs, setSentAs] = useState<string | null>(null);
  const [draftKind, setDraftKind] = useState<'request' | 'work_order'>('request');
  const savedOp = useRef<{ opId: string; kind: 'request' | 'work_order' } | null>(null);
  const [picking, setPicking] = useState(false); // W4b (MR8-19-AC4): the downloaded-asset pick list is open
  const [blocked, setBlocked] = useState<string | null>(null);
  const [failed, setFailed] = useState<string | null>(null); // W4a: a save that did not reach the device
  const [kind, setKind] = useState<'request' | 'work_order'>('request');
  const [lookups, setLookups] = useState<WoLookups>({});
  const [typeId, setTypeId] = useState<string | null>(null);
  const [priorityId, setPriorityId] = useState<string | null>(null);
  const [locationId, setLocationId] = useState<string | null>(null);
  const [photos, setPhotos] = useState<PhotoService | null>(null);
  const [photoCount, setPhotoCount] = useState(0);
  const [photoSources, setPhotoSources] = useState(false);
  const [photoBusy, setPhotoBusy] = useState(0);
  const [photoMessage, setPhotoMessage] = useState<string | null>(null);
  const alive = useRef(true);
  // W3b: the request's client id from the start - its photos wait behind the op that creates it (SQ-6)
  const requestId = useRef<string>(uuidV7());
  const savedRequest = useRef(false);
  const photosRef = useRef<PhotoService | null>(null);
  useEffect(() => () => {
    alive.current = false;
    // photos of a request never saved have no record to go to: they leave the device
    if (!savedRequest.current) void photosRef.current?.discardAsync(requestId.current).catch(() => log('photos.discard_failed'));
  }, []);

  useEffect(() => {
    let unsubscribe: (() => void) | undefined;
    let unsubscribePhotos: (() => void) | undefined;
    let mounted = true;
    void (async () => {
      try {
        const { store, engine } = await syncWorldAsync();
        if (!mounted) return;
        const read = async () => {
          const next = await readIndexAsync(store);
          const perms = (await store.get('lookup', 'auth_me'))?.value as { permissions?: string[] } | undefined;
          const wo = (await store.get('lookup', 'wo_lookups'))?.value as WoLookups | undefined;
          if (!alive.current) return;
          setLookups(wo ?? {});
          setIndex(next);
          setPermissions(perms?.permissions ?? []);
        };
        const service = photoServiceFor(store);
        const recount = async () => {
          const n = (await service.rows(requestId.current)).length;
          if (alive.current) setPhotoCount(n);
        };
        // K8-94 (1)(b): every pass (whoever started it) may have landed assets - read the index again; the photos of a
        // saved request may now go (their parent op applied)
        unsubscribe = (engine as Partial<typeof engine> | undefined)?.onPass?.(() => {
          void read().catch(() => log('request_new.read_failed'));
          void sentAsAsync(store).catch(() => log('request_new.sent_read_failed'));
          service.tick();
        });
        unsubscribePhotos = service.subscribe(() => { void recount().catch(() => undefined); });
        photosRef.current = service;
        setPhotos(service);
        await read();
        // the photo service starts with the first photo added (the form itself never calls the network)
        await recount();
      } catch {
        log('request_new.world_failed');
      }
    })();
    return () => { mounted = false; unsubscribe?.(); unsubscribePhotos?.(); };
  }, []);

  /**
   * W4b (MOB-08-R8-AC1, K8-98 4): once the saved record's op is APPLIED its provisional "Draft XXXX" gives way to the
   * server's number (work order WO-nnnnnn) or reference (request) - from the applied ledger row, else asked of the server.
   */
  async function sentAsAsync(store: LocalStore): Promise<void> {
    const saved = savedOp.current;
    if (saved === null) return;
    const op = await store.getOp(saved.opId);
    if (op?.state !== 'applied') return;
    let value: string | null = null;
    for (const row of await store.listLedger(saved.opId)) {
      const m = /^(?:number|reference) (\S+)$/.exec(row.detail ?? '');
      if (row.toState === 'applied' && m !== null) value = m[1];
    }
    if (value === null) {
      const res = await client().get<{ number?: string; referenceCode?: string }>(
        saved.kind === 'work_order' ? `/api/v1/work-orders/${saved.opId}` : `/api/v1/requests/${saved.opId}`);
      if (res.kind === 'ok') value = (saved.kind === 'work_order' ? res.body?.number : res.body?.referenceCode) ?? null;
    }
    if (value !== null && alive.current && savedOp.current?.opId === saved.opId) setSentAs(value);
  }

  function resolveCode(code: string, from: Map<string, ScanRecord> | null) {
    setResolved(null);
    setUnknown(false);
    if (code.trim().length === 0 || from === null) return;
    const hit = resolveOffline(code, from);
    if (hit.kind === 'hit') setResolved(hit.record as unknown as Resolved);
    else setUnknown(true);
  }

  function onAsset(code: string) {
    setAssetCode(code);
    setPicking(false);
    resolveCode(code, index);
  }

  /** W4b (MR8-19-AC4): the downloaded assets, by code, for the pick list. */
  function downloadedAssets(): Resolved[] {
    if (index === null) return [];
    const seen = new Map<string, Resolved>();
    for (const r of index.values()) {
      const a = r as unknown as Resolved & { kind?: string };
      if (a.kind === 'asset' && typeof a.code === 'string' && !seen.has(a.id)) seen.set(a.id, a);
    }
    return [...seen.values()].sort((a, b) => a.code.localeCompare(b.code));
  }

  // a re-read index (a pass landed) resolves the code already typed
  useEffect(() => {
    if (index !== null && assetCode.trim().length > 0) resolveCode(assetCode, index);
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [index]);

  async function addPhotoAsync() {
    const service = photos;
    if (service === null) return;
    if (!canAddPhoto(photoCount + photoBusy).allowed) { setPhotoMessage('Up to 10 photos per record'); return; }
    setPhotoMessage(null);
    setPhotoSources(false); // the sources close; the next "Add photo" offers them again
    let counted = false;
    try {
      const picked = await pickFromLibraryAsync();
      if (picked === null) return;
      setPhotoBusy(b => b + 1);
      counted = true;
      const out = await service.addAsync(requestId.current, picked, { kind: 'request', opId: requestId.current });
      if ('refused' in out && alive.current) setPhotoMessage(out.refused);
    } catch (e) {
      log('photos.add_failed');
      if (alive.current) setPhotoMessage(e instanceof Error && e.message.startsWith('Allow') ? e.message : 'The photo could not be added. Try again.');
    } finally {
      if (counted && alive.current) setPhotoBusy(b => Math.max(0, b - 1));
      const n = (await service.rows(requestId.current).catch(() => null))?.length;
      if (n !== undefined && alive.current) setPhotoCount(n);
    }
  }

  // review fix (verify_779a03b #1, C1): CreateRequest REQUIRES siteId AND locationId (RequestService "Choose where the
  // problem is") and takes the asset's Guid, not its code. Both come from the downloaded asset record; without a resolved
  // asset carrying a site and location we cannot build a valid request offline, so we fail closed with a plain message
  // rather than queue an op the server will 422.
  async function saveAsync() {
    setBlocked(null);
    setFailed(null);
    if (kind === 'work_order') { await saveWorkOrderAsync(); return; }
    if (resolved === null || resolved.siteId === undefined || resolved.locationId === undefined) {
      setBlocked('Pick a downloaded asset first - a request needs its site and location, which come with the asset.');
      return;
    }
    const { queue } = await syncWorldAsync();
    const op = buildRequestOp({
      id: requestId.current,
      description, siteId: resolved.siteId, locationId: resolved.locationId, assetId: resolved.id, safetyConcern: safety,
    });
    try {
      await queue.enqueue({ collection: 'request', id: op.opId, value: op.body, updatedAt: new Date().toISOString() }, op);
    } catch (e) {
      setFailed(notSavedText(e)); // the form keeps what was typed (and its photos) to try again
      return;
    }

    savedRequest.current = true; // its photos now have a parent op to wait for
    setPhotoSources(false);
    savedOp.current = { opId: op.opId, kind: 'request' };
    setSentAs(null);
    setDraftKind('request');
    setDraft(op.provisionalCode);
  }

  /** MR8-19: a work order needs a title, a type, a priority and a location; without any of them nothing is queued. */
  async function saveWorkOrderAsync() {
    const title = description.trim();
    if (title.length === 0 || typeId === null || priorityId === null || locationId === null) {
      setBlocked('A work order needs what is wrong, a type, a priority and a location.');
      return;
    }

    // K8-82 a6 (R8-30): a safety concern in Work order mode is never dropped - it is queued FIRST as the safety request
    // the Request mode already sends (site = the picked location's, else the resolved asset's), then the work order
    const siteId = (lookups.locations ?? []).find(l => l.id === locationId)?.siteId ?? resolved?.siteId;
    if (safety && siteId === undefined) {
      setBlocked('A safety concern needs a site: pick a location or a downloaded asset.');
      return;
    }

    const { queue } = await syncWorldAsync();
    if (safety && siteId !== undefined) {
      const safetyOp = buildRequestOp({
        description: title, siteId, locationId, assetId: resolved?.id, safetyConcern: true,
      });
      try {
        await queue.enqueue({ collection: 'request', id: safetyOp.opId, value: safetyOp.body, updatedAt: new Date().toISOString() }, safetyOp);
      } catch (e) {
        setFailed(notSavedText(e));
        return;
      }
    }

    const op = buildWorkOrderOp({ title, typeId, priorityId, locationId, assetIds: resolved !== null ? [resolved.id] : undefined });
    try {
      await queue.enqueue({ collection: 'work_order_draft', id: op.opId, value: op.body, updatedAt: new Date().toISOString() }, op);
    } catch (e) {
      // the safety request (when there was one) is already kept; the work order itself is not
      setFailed(`${safety ? 'The safety request was saved; the work order was not. ' : ''}${notSavedText(e)}`);
      return;
    }

    savedOp.current = { opId: op.opId, kind: 'work_order' };
    setSentAs(null);
    setDraftKind('work_order');
    setDraft(op.provisionalCode);
  }

  const canCreateWorkOrder = permissions.includes('work_orders.create');

  return (
    <ScrollView style={styles.page} contentContainerStyle={styles.body}>
      {canCreateWorkOrder && (
        <View style={styles.choices}>
          <Button title="Request" variant={kind === 'request' ? 'primary' : 'secondary'} onPress={() => setKind('request')} />
          <Button title="Work order" variant={kind === 'work_order' ? 'primary' : 'secondary'} onPress={() => setKind('work_order')} />
        </View>
      )}
      <Text style={styles.label}>Asset</Text>
      <TextInput testID="ww-request-asset" accessibilityLabel="Asset code" style={styles.input} value={assetCode}
        onChangeText={onAsset} autoCapitalize="characters" />
      {resolved !== null && <Text style={styles.resolved}>{resolved.code} {resolved.name}</Text>}
      {unknown && <Text style={styles.caption}>Not in your downloaded list. Pick it from the downloaded assets or type the details.</Text>}
      {unknown && <Button title="Pick from list" variant="secondary" onPress={() => setPicking(v => !v)} />}
      {unknown && picking && (
        <View style={styles.pickers}>
          {downloadedAssets().length === 0 && <Text style={styles.caption}>No assets are downloaded on this device.</Text>}
          {downloadedAssets().map(a => (
            <Button key={a.id} title={`${a.code} ${a.name}`} variant="secondary" onPress={() => onAsset(a.code)} />
          ))}
        </View>
      )}

      <Text style={styles.label}>What is wrong</Text>
      <TextInput testID="ww-request-description" accessibilityLabel="Description" style={styles.input} value={description}
        onChangeText={setDescription} multiline />

      {kind === 'work_order' && (
        <View style={styles.pickers}>
          <Text style={styles.label}>Type</Text>
          <View style={styles.choices}>
            {(lookups.types ?? []).map(t => (
              <Button key={t.valueId} title={t.label} variant={typeId === t.valueId ? 'primary' : 'secondary'} onPress={() => setTypeId(t.valueId)} />
            ))}
          </View>
          <Text style={styles.label}>Priority</Text>
          <View style={styles.choices}>
            {[...(lookups.priorities ?? [])].sort((a, b) => (a.rank ?? 0) - (b.rank ?? 0)).map(p => (
              <Button key={p.valueId} title={p.label} variant={priorityId === p.valueId ? 'primary' : 'secondary'} onPress={() => setPriorityId(p.valueId)} />
            ))}
          </View>
          <Text style={styles.label}>Location</Text>
          <View style={styles.choices}>
            {(lookups.locations ?? []).map(l => (
              <Button key={l.id} title={l.name} variant={locationId === l.id ? 'primary' : 'secondary'} onPress={() => setLocationId(l.id)} />
            ))}
          </View>
        </View>
      )}

      {kind === 'request' && draft === null && (
        <View style={styles.pickers}>
          <Button title="Add photo" variant="secondary" onPress={() => setPhotoSources(v => !v)} />
          {photoSources && <Button title="From library" variant="secondary" onPress={() => void addPhotoAsync()} />}
        </View>
      )}
      {kind === 'request' && photoCount > 0 && (
        <Text style={styles.caption}>{photoCount === 1 ? '1 photo' : `${photoCount} photos`}</Text>
      )}
      {photoBusy > 0 && <Text style={styles.caption} accessibilityLiveRegion="polite">Compressing the photo</Text>}
      {photoMessage !== null && <Text style={styles.safety} accessibilityLiveRegion="polite">{photoMessage}</Text>}

      <Pressable testID="ww-request-safety" accessibilityRole="switch" accessibilityState={{ checked: safety }}
        style={[styles.switchRow, styles.safetyToggle, safety && styles.safetyOn]} onPress={() => setSafety(v => !v)}>
        <Text style={styles.label}>Safety concern</Text>
        <Text style={styles.toggleValue}>{safety ? 'Yes' : 'No'}</Text>
      </Pressable>

      <Button title="Save" onPress={() => void saveAsync()} />
      {blocked !== null && <Text style={styles.safety}>{blocked}</Text>}
      <SaveFailed text={failed} />

      {draft !== null && sentAs === null && (
        <View style={styles.draftBox}>
          {/* scr-mob-request-new s3 "Created offline" (K8-99 (2)): the banner reads the mockup's words exactly */}
          <View style={styles.savedBanner} accessibilityRole="summary" accessibilityLiveRegion="polite">
            <Text style={styles.savedTitle} accessibilityRole="header">{`Saved as Draft ${draft}`}</Text>
            <Text style={styles.caption}>{draftKind === 'work_order'
              ? 'Created on this device. The work order number is assigned when it is sent.'
              : 'Created on this device. The request number is assigned when it is sent.'}</Text>
          </View>
          {/* MOB-08-R8-AC3: nothing that needs the server id (label, QR code, print) is offered for a draft */}
          {draftKind === 'work_order' && <Text style={styles.caption}>Label, QR code and print: Available when sent</Text>}
          {safety && <Text style={styles.safety}>Not sent yet. Phone your supervisor if this is urgent</Text>}
        </View>
      )}
      {draft !== null && sentAs !== null && (
        <View style={styles.draftBox}>
          {/* MOB-08-R8-AC1: the number from the server, shown once it is sent */}
          <Text style={styles.draft} accessibilityLiveRegion="polite">Sent as {sentAs}</Text>
        </View>
      )}
    </ScrollView>
  );
}

const styles = StyleSheet.create({
  page: { flex: 1, backgroundColor: Color.page },
  body: { padding: Size.s4, gap: Size.s2 },
  label: { fontSize: Font.body, color: Color.ink, fontWeight: '600' },
  input: {
    minHeight: Size.target, borderWidth: 1, borderColor: Color.border, borderRadius: Size.radius,
    paddingHorizontal: Size.s3, fontSize: Font.body, color: Color.ink, backgroundColor: Color.surface,
  },
  resolved: { fontSize: Font.body, color: Color.ink },
  caption: { fontSize: Font.caption, color: Color.mid },
  switchRow: { flexDirection: 'row', alignItems: 'center', justifyContent: 'space-between', paddingVertical: Size.s2 },
  safetyToggle: {
    minHeight: Size.target, paddingHorizontal: Size.s3, borderWidth: 1, borderColor: Color.border,
    borderRadius: Size.radius, backgroundColor: Color.surface,
  },
  safetyOn: { borderColor: Color.warning },
  toggleValue: { fontSize: Font.body, color: Color.ink },
  draftBox: { gap: Size.s2, marginTop: Size.s2 },
  savedBanner: { gap: Size.s1, padding: Size.s3, borderRadius: Size.radius, borderWidth: 1, borderColor: Color.success, backgroundColor: Color.surface },
  savedTitle: { fontSize: Font.body, color: Color.ink, fontWeight: '600' },
  choices: { flexDirection: 'row', flexWrap: 'wrap', gap: Size.s2 },
  pickers: { gap: Size.s2 },
  draft: { fontSize: Font.body, color: Color.ink },
  safety: { fontSize: Font.body, color: Color.warning, fontWeight: '600' },
});
