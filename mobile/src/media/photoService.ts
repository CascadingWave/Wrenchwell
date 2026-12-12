// Run 8 WIRING ROUND W3 (K8-85 item 3, K8-91; MOB-11, MOB-24-R8-AC3, MR8-10): the photos of a work order on the device,
// end to end. A photo is COMPRESSED on the device (expo-image-manipulator: 1600 px long edge, JPEG 0.7, stepping the
// quality down only if the result would pass 1.5 MB - R8-35), SEALED at rest (D7: AES-GCM under a per-file key wrapped
// by the partition store key, store/keys.ts encryptFile; every plaintext temp is deleted at once), recorded in the local
// store (collection 'photo_upload', so an app restart resumes it) and queued in the R3a upload queue under a UUID v7
// clientFileId. The sender decrypts the photo for the moment of sending only and POSTs multipart {file, clientFileId}
// to /api/v1/work-orders/{id}/attachments through the shared ApiClient (K8-91 (4)). Uploads never gate a closeout
// (SQ-6): nothing here is awaited by any op. A 409 use_addendum (the order was closed meanwhile) and a 403/404 refusal
// go to the server QUARANTINE intake as an envelope of facts (never the bytes, R8-17) and the photo is held on the
// device - never converted to an addendum (K8-91 (5), D12).
// The web test target has no file system: there the sealed bytes live in a store record, which the web store itself
// seals with its AES-GCM key (store/web.ts). Logs carry codes only - never a photo byte, a file name or a path.
// W3b (K8-91 (6)(7), K8-92): a photo may belong to a REQUEST made on the device - it waits behind its parent op (the
// request's create) and only once that op is APPLIED posts to /api/v1/requests/{id}/attachments (SQ-6); and every
// upload is counted against the device's daily quota (media/dailyQuota, MOB-11-AC5) - paused, never discarded.
import { Platform } from 'react-native';
import * as session from '../auth/session';
import { log } from '../diag/log';
import { sendToIntakeAsync } from '../device/intake';
import { decryptFile, encryptFile, nativeStoreKeyHexAsync, partitionKeyName, partitionSafeId } from '../store/keys';
import type { LocalStore, QueueOp } from '../store/types';
import { createDailyQuota, DefaultQuotaMb } from './dailyQuota';
import { canAddPhoto, compressionPlan } from './photos';
import { createUploadQueue } from './uploadQueue';

export const PhotoCollection = 'photo_upload';
const WebBytesCollection = 'photo_bytes';
const PhotosRoot = 'ww-docs/'; // under the files root, so a wipe (wipeFilesAsync / wipeUserFilesAsync) removes photos too
const MinQuality = 0.3;

export type PhotoState = 'waiting' | 'uploading' | 'uploaded' | 'failed' | 'held' | 'refused';

export type PhotoSeal = { keyName: string; wrappedKey: string; iv: string };

export type PhotoParentKind = 'work_order' | 'request';

/** W3b: a photo of a record the device itself created waits for the op that creates it (SQ-6). */
export type PhotoParent = { kind: PhotoParentKind; opId?: string };

export type PhotoRow = {
  clientFileId: string;
  recordId: string;
  /** W3b: absent = a work order (W3 rows) */
  parentKind?: PhotoParentKind;
  /** W3b: the op that creates the record; the upload waits until it is applied */
  parentOpId?: string;
  fileName: string;
  mime: string;
  width: number;
  height: number;
  bytes: number;
  /** native: the sealed file; web: 'store:photo_bytes/<clientFileId>' */
  localUri: string;
  sealed?: PhotoSeal;
  state: PhotoState;
  attempts: number;
  createdAt: string;
  attachmentId?: string;
  /** a code or the server's plain-language reason - never bytes */
  lastError?: string;
  /** W5b (K8-93/K8-100): when the server confirmed it; the LRU clock starts here */
  uploadedAt?: string;
  /** W5b: last shown on the device (thumbnail, markup); an evicted photo is LRU by this, else uploadedAt */
  lastUsedAt?: string;
  /** W5b: the sealed file of an UPLOADED photo was evicted as cached data (the server copy is the record) */
  evicted?: boolean;
  /** W5b (K8-100): held because the parent record's op was refused by the server - kept on the device, never sent */
  heldByParent?: boolean;
};

export type PhotoSource = { uri: string; width?: number; height?: number; fileName?: string | null; base64?: string | null };

// ------------------------------------------------------------------------------------------------ device file access

type LegacyFs = {
  documentDirectory: string | null;
  cacheDirectory?: string | null;
  EncodingType?: { Base64?: string };
  readAsStringAsync(uri: string, o?: { encoding?: string }): Promise<string>;
  writeAsStringAsync(uri: string, data: string, o?: { encoding?: string }): Promise<void>;
  makeDirectoryAsync(uri: string, o?: { intermediates?: boolean }): Promise<void>;
  deleteAsync(uri: string, o?: { idempotent?: boolean }): Promise<void>;
};

/** expo-file-system/legacy on a device (and in Jest's fake); null on the web target. Lazy: the web bundle never needs it. */
function fileSystem(): LegacyFs | null {
  if (Platform.OS === 'web') return null;
  try {
    // eslint-disable-next-line @typescript-eslint/no-require-imports
    const fs = require('expo-file-system/legacy') as Partial<LegacyFs>;
    return typeof fs.writeAsStringAsync === 'function' && typeof fs.documentDirectory === 'string' ? fs as LegacyFs : null;
  } catch {
    return null;
  }
}

function b64(fs: LegacyFs): { encoding: string } {
  return { encoding: fs.EncodingType?.Base64 ?? 'base64' };
}

export function bytesFromBase64(text: string): Uint8Array {
  const bin = atob(text);
  const out = new Uint8Array(bin.length);
  for (let i = 0; i < bin.length; i++) out[i] = bin.charCodeAt(i);
  return out;
}

export function base64FromBytes(bytes: Uint8Array): string {
  let bin = '';
  const Chunk = 0x8000;
  for (let i = 0; i < bytes.length; i += Chunk) bin += String.fromCharCode(...bytes.subarray(i, i + Chunk));
  return btoa(bin);
}

/** True when `uri` is a file the APP wrote (its cache or document folder) - a library original is the user's, never ours. */
function appOwned(fs: LegacyFs, uri: string): boolean {
  return (typeof fs.cacheDirectory === 'string' && fs.cacheDirectory.length > 0 && uri.startsWith(fs.cacheDirectory))
    || (typeof fs.documentDirectory === 'string' && fs.documentDirectory.length > 0 && uri.startsWith(fs.documentDirectory));
}

async function deleteQuietly(fs: LegacyFs, uri: string): Promise<void> {
  await fs.deleteAsync(uri, { idempotent: true }).catch(() => log('photos.temp_delete_failed'));
}

function signedInUserId(): string | null {
  const s = session as Partial<typeof session>;
  try {
    return typeof s.currentUserId === 'function' ? s.currentUserId() : null;
  } catch {
    return null;
  }
}

function photosFolder(fs: LegacyFs, userId: string | null): string {
  // the same per-partition folder as the downloaded documents (sync/files.ts filesFolder), in its own sub-folder
  return `${fs.documentDirectory}${PhotosRoot}${userId !== null ? partitionSafeId(userId) : '_personal'}/photos/`;
}

/** D7: seals the compressed JPEG (base64) for `clientFileId`; answers where it lives and its seal. */
async function sealAsync(store: LocalStore, clientFileId: string, plainB64: string): Promise<{ localUri: string; sealed?: PhotoSeal }> {
  const fs = fileSystem();
  if (fs === null) {
    // web test target: the store record is itself AES-GCM sealed by the web store's key (store/web.ts)
    await store.put({ collection: WebBytesCollection, id: clientFileId, value: { b64: plainB64 }, updatedAt: new Date().toISOString() });
    return { localUri: `store:${WebBytesCollection}/${clientFileId}` };
  }

  const userId = signedInUserId();
  const keyName = userId !== null ? partitionKeyName(userId) : 'ww.store.key';
  const keyHex = await nativeStoreKeyHexAsync(keyName);
  const sealed = encryptFile(bytesFromBase64(plainB64), keyHex);
  const folder = photosFolder(fs, userId);
  try {
    await fs.makeDirectoryAsync(folder, { intermediates: true });
  } catch {
    // an existing folder answers an error on some platforms; the write below reports a real failure
  }
  const localUri = `${folder}${partitionSafeId(clientFileId)}.jpg.enc`;
  await fs.writeAsStringAsync(localUri, base64FromBytes(sealed.cipher), b64(fs));
  return { localUri, sealed: { keyName, wrappedKey: sealed.wrappedKey, iv: sealed.iv } };
}

/** The photo's plaintext JPEG as base64, in memory only (thumbnails, markup, the moment of sending). */
export async function readPhotoBase64Async(store: LocalStore, row: PhotoRow): Promise<string> {
  const fs = fileSystem();
  if (fs === null || row.sealed === undefined) {
    const rec = await store.get(WebBytesCollection, row.clientFileId);
    const v = rec?.value as { b64?: unknown } | undefined;
    if (typeof v?.b64 !== 'string') throw new Error('photo_missing');
    return v.b64;
  }

  const keyHex = await nativeStoreKeyHexAsync(row.sealed.keyName);
  const cipher = bytesFromBase64(await fs.readAsStringAsync(row.localUri, b64(fs)));
  return base64FromBytes(decryptFile({ wrappedKey: row.sealed.wrappedKey, iv: row.sealed.iv, cipher }, keyHex));
}

async function removeBytesAsync(store: LocalStore, row: PhotoRow): Promise<void> {
  const fs = fileSystem();
  if (fs === null || row.sealed === undefined) {
    await store.remove(WebBytesCollection, row.clientFileId).catch(() => undefined);
    return;
  }

  await deleteQuietly(fs, row.localUri);
}

// ------------------------------------------------------------------------------------------------ compression (R8-35)

type Manipulator = {
  manipulateAsync(uri: string, actions: { resize: { width?: number; height?: number } }[], save: { compress: number; format: string; base64?: boolean }):
    Promise<{ uri: string; width: number; height: number; base64?: string }>;
  SaveFormat: { JPEG: string };
};

function manipulator(): Manipulator {
  // eslint-disable-next-line @typescript-eslint/no-require-imports
  return require('expo-image-manipulator') as Manipulator;
}

async function bytesOfResultAsync(result: { uri: string; base64?: string }): Promise<string> {
  if (typeof result.base64 === 'string' && result.base64.length > 0) return result.base64;
  const fs = fileSystem();
  if (fs !== null) return fs.readAsStringAsync(result.uri, b64(fs));
  const res = await fetch(result.uri); // web: a blob: or data: URL from the canvas
  return base64FromBytes(new Uint8Array(await res.arrayBuffer()));
}

/** The source's pixel size when the picker or camera did not say (web blob URL or data URI). */
async function measureAsync(uri: string): Promise<{ width: number; height: number }> {
  if (Platform.OS === 'web' && typeof Image === 'function') {
    return new Promise(resolve => {
      const img = new (globalThis as unknown as { Image: new () => HTMLImageElement }).Image();
      img.onload = () => resolve({ width: img.naturalWidth, height: img.naturalHeight });
      img.onerror = () => resolve({ width: 0, height: 0 });
      img.src = uri;
    });
  }
  return { width: 0, height: 0 };
}

/**
 * R8-35: the long edge to at most 1600 px (never upscaled) at JPEG 0.7; only when the result would still pass 1.5 MB is
 * the SOURCE re-encoded at a lower quality (0.1 steps, floor 0.3). Every plaintext the manipulator wrote is deleted.
 */
export async function compressAsync(source: PhotoSource): Promise<{ base64: string; width: number; height: number }> {
  let { width = 0, height = 0 } = source;
  if (!(width > 0 && height > 0)) ({ width, height } = await measureAsync(source.uri));
  const plan = compressionPlan(width, height, 0);
  const longEdge = width > 0 && height > 0 ? plan.longEdge : 1600;
  const resize = height > width ? { height: longEdge } : { width: longEdge };
  const m = manipulator();
  const fs = fileSystem();
  let quality = plan.quality;
  for (;;) {
    const out = await m.manipulateAsync(source.uri, [{ resize }], { compress: quality, format: m.SaveFormat.JPEG, base64: true });
    let data: string;
    try {
      data = await bytesOfResultAsync(out);
    } finally {
      if (fs !== null && appOwned(fs, out.uri)) await deleteQuietly(fs, out.uri); // the manipulator's plaintext cache file
      else if (Platform.OS === 'web' && out.uri.startsWith('blob:')) URL.revokeObjectURL(out.uri);
    }

    const size = Math.floor((data.length * 3) / 4);
    if (size <= plan.targetMaxBytes || quality <= MinQuality + 1e-9) return { base64: data, width: out.width, height: out.height };
    quality = Math.round((quality - 0.1) * 10) / 10;
  }
}

// ------------------------------------------------------------------------------------------------ the service

type Listener = () => void;

export interface PhotoService {
  /** Loads the stored rows once (an app restart resumes them) and starts what is eligible. */
  startAsync(): Promise<void>;
  rows(recordId: string): Promise<PhotoRow[]>;
  /** MOB-11-AC1: refused at 10 per record; otherwise compressed, sealed, recorded and queued - and RETURNS (SQ-6). */
  addAsync(recordId: string, source: PhotoSource, parent?: PhotoParent): Promise<{ refused: string } | { clientFileId: string; bytes: number }>;
  /** W3b: the photos of a record that was never saved (a form left without Save) leave the device. */
  discardAsync(recordId: string): Promise<void>;
  /**
   * W5b (K8-93/K8-100, MOB-06-AC4, D27): frees at least `needBytes` by removing the sealed files of UPLOADED photos
   * only, least recently used first; an unsent photo (waiting/uploading/failed/held/refused) is never touched.
   * Answers the evicted clientFileIds; the rows stay (marked evicted).
   */
  evictAsync(needBytes: number): Promise<string[]>;
  /** MOB-11-AC5: 'Photo upload paused: daily limit' while the day's quota is used up, else null. */
  quotaMessage(): string | null;
  /** MOB-11-AC4: the marked-up photo replaces the unsent original (a new clientFileId: other bytes, another file). */
  replaceAsync(clientFileId: string, jpegBase64: string, size: { width: number; height: number }): Promise<{ refused: string } | { clientFileId: string }>;
  retry(clientFileId: string): void;
  tick(): void;
  thumbnailAsync(row: PhotoRow): Promise<string>;
  subscribe(listener: Listener): () => void;
}

const services = new WeakMap<LocalStore, PhotoService>();

/** The ONE photo service of a store partition (module state: an app restart builds it afresh from the stored rows). */
export function photoServiceFor(store: LocalStore): PhotoService {
  let s = services.get(store);
  if (s === undefined) {
    s = createPhotoService(store);
    services.set(store, s);
  }
  return s;
}

/** A sync pass ended: resume the photo uploads of this partition (an app restart included). Never throws. */
export function resumePhotoUploads(store: LocalStore): void {
  void photoServiceFor(store).startAsync().then(() => photoServiceFor(store).tick()).catch(() => log('photos.resume_failed'));
}

function createPhotoService(store: LocalStore): PhotoService {
  const listeners = new Set<Listener>();
  const thumbs = new Map<string, string>();
  let started: Promise<void> | null = null;
  let adding: Promise<unknown> = Promise.resolve(); // adds run one at a time: the 10-per-record cap holds under quick taps
  const serial = <T,>(work: () => Promise<T>): Promise<T> => {
    const next = adding.then(work, work);
    adding = next.catch(() => undefined);
    return next;
  };
  const notify = () => { for (const l of [...listeners]) { try { l(); } catch { /* a listener never breaks the queue */ } } };

  // MOB-11-AC5 (K8-35): the served upload_quota_mb_per_day, the last one served kept in the store, 500 before any
  let servedQuotaMb: number | null = null;
  const quota = createDailyQuota({ store, quotaMb: () => servedQuotaMb ?? DefaultQuotaMb });
  // SQ-6 (W3b): parent ops not yet applied - fail closed: a parent is waited for until the store shows it applied
  const waitingParents = new Set<string>();

  const queue = createUploadQueue({
    send: photo => sendAsync(photo.clientFileId),
    // a work-order photo has no parent op (the order exists on the server); a request photo waits for its create op
    isApplied: recordOpId => !waitingParents.has(recordOpId),
    quota: () => quota.check(),
    onChange: notify,
  });

  async function parentAppliedAsync(opId: string): Promise<boolean> {
    const op = await store.getOp(opId);
    if (op !== undefined) return op.state === 'applied';
    // an applied op leaves the queue after 30 days (purgeTombstones) - its ledger keeps the history
    return (await store.listLedger(opId)).some(l => l.toState === 'applied');
  }

  async function refreshParentsAsync(): Promise<void> {
    for (const opId of [...waitingParents]) {
      try {
        if (await parentAppliedAsync(opId)) { waitingParents.delete(opId); continue; }
        const refusal = await parentRefusalAsync(opId);
        if (refusal !== null) await holdChildrenAsync(opId, refusal);
      } catch {
        log('photos.parent_check_failed');
      }
    }
  }

  /** K8-100: the parent op ended refused (rejected / quarantined / withdrawn): the server's reason, else a plain one. */
  async function parentRefusalAsync(opId: string): Promise<string | null> {
    const op = await store.getOp(opId);
    if (op === undefined || (op.state !== 'rejected' && op.state !== 'quarantined' && op.state !== 'withdrawn')) return null;
    return refusalReason(op.state, await store.listLedger(opId));
  }

  /** K8-100: every photo waiting on a refused parent is HELD with the reason - kept sealed on the device, never sent, never deleted. */
  async function holdChildrenAsync(opId: string, reason: string): Promise<void> {
    let changed = false;
    for (const row of await allRows()) {
      if (row.parentOpId !== opId || row.state === 'uploaded' || row.state === 'uploading') continue;
      if (row.state === 'held' && row.heldByParent === true && row.lastError === reason) continue;
      queue.remove(row.clientFileId);
      await putRow({ ...row, state: 'held', heldByParent: true, lastError: reason });
      changed = true;
    }
    if (changed) { log('photos.held_parent_refused'); notify(); }
  }

  async function loadQuotaAsync(): Promise<void> {
    try {
      const kept = (await store.get(QuotaCollection, ServedDoc))?.value as { mb?: unknown } | undefined;
      if (typeof kept?.mb === 'number' && kept.mb > 0) servedQuotaMb = kept.mb;
      await quota.loadAsync();
    } catch {
      log('photos.quota_load_failed');
    }
    const served = await servedQuotaMbAsync();
    if (served !== null) {
      servedQuotaMb = served;
      await store.put({ collection: QuotaCollection, id: ServedDoc, value: { mb: served }, updatedAt: new Date().toISOString() }).catch(() => undefined);
    }
  }

  async function getRow(clientFileId: string): Promise<PhotoRow | undefined> {
    return (await store.get(PhotoCollection, clientFileId))?.value as PhotoRow | undefined;
  }

  async function putRow(row: PhotoRow): Promise<void> {
    await store.put({ collection: PhotoCollection, id: row.clientFileId, value: row, updatedAt: new Date().toISOString() });
  }

  async function sendAsync(clientFileId: string): Promise<{ kind: 'ok' } | { kind: 'network'; error: string }> {
    const row = await getRow(clientFileId);
    if (row === undefined || row.state === 'uploaded' || row.state === 'held' || row.state === 'refused') return { kind: 'ok' };
    await putRow({ ...row, state: 'uploading', attempts: row.attempts + 1 });
    notify();
    const outcome = await postAsync(row);
    const now = (await getRow(clientFileId)) ?? row;
    if (outcome.kind === 'ok') {
      await putRow({ ...now, state: 'uploaded', attachmentId: outcome.attachmentId, lastError: undefined, uploadedAt: new Date().toISOString() });
      await quota.recordAsync(row.bytes).catch(() => log('photos.quota_record_failed')); // MOB-11-AC5: a confirmed upload counts
      return { kind: 'ok' };
    }

    if (outcome.kind === 'network') {
      await putRow({ ...now, state: 'failed', lastError: 'network' });
      return { kind: 'network', error: 'network' };
    }

    if (outcome.status === 409 && outcome.code === 'use_addendum' || outcome.status === 403 || outcome.status === 404) {
      // K8-91 (5) / W1 refusal routing: to the server quarantine for review; NEVER auto-converted to an addendum (D12)
      const taken = await toQuarantineAsync(now, outcome.code ?? String(outcome.status));
      await putRow({ ...now, state: taken ? 'held' : 'failed', lastError: taken ? 'held_for_review' : 'intake_unreachable' });
      log('photos.refused_to_intake', { status: outcome.status, state: taken ? 'held' : 'failed' });
      return taken ? { kind: 'ok' } : { kind: 'network', error: 'intake' };
    }

    // any other refusal (400 type, 413 size): kept on the device with the server's reason; never retried blindly
    await putRow({ ...now, state: 'refused', lastError: outcome.detail ?? `HTTP ${outcome.status}` });
    log('photos.refused', { status: outcome.status, code: outcome.code });
    return { kind: 'ok' };
  }

  type PostOutcome = { kind: 'ok'; attachmentId?: string } | { kind: 'network' } | { kind: 'problem'; status: number; code?: string; detail?: string };

  async function postAsync(row: PhotoRow): Promise<PostOutcome> {
    const path = attachmentsPath(row);
    const fs = fileSystem();
    let temp: string | null = null;
    try {
      const plain = await readPhotoBase64Async(store, row);
      const form = fs !== null ? nativeForm() : new FormData();
      if (fs !== null) {
        // the decrypted copy exists only for the send and is deleted in `finally`
        temp = `${fs.cacheDirectory ?? fs.documentDirectory}ww-send-${partitionSafeId(row.clientFileId)}.jpg`;
        await fs.writeAsStringAsync(temp, plain, b64(fs));
        form.append('file', { uri: temp, name: row.fileName, type: row.mime } as unknown as Blob);
      } else {
        form.append('file', new Blob([bytesFromBase64(plain) as BlobPart], { type: row.mime }), row.fileName);
      }
      form.append('clientFileId', row.clientFileId);
      // web target: the multipart is serialized to bytes first (one Response, so body and boundary agree) - a FormData
      // holding a Blob leaves the request body opaque to the browser's request inspection; the server reads the same form
      const raw = fs === null ? await serializeFormAsync(form) : undefined;
      const res = await session.client().send<{ id?: string }>('POST', path, raw !== undefined ? { raw } : { form });
      if (res.kind === 'ok') return { kind: 'ok', attachmentId: res.body?.id };
      if (res.kind === 'network') return { kind: 'network' };
      if (res.status === 401 || res.status === 408 || res.status === 429 || res.status >= 500) return { kind: 'network' }; // retried later
      return { kind: 'problem', status: res.status, code: res.problem.code, detail: res.problem.detail ?? res.problem.title };
    } catch {
      log('photos.send_failed');
      return { kind: 'network' };
    } finally {
      if (fs !== null && temp !== null) await deleteQuietly(fs, temp);
    }
  }

  async function toQuarantineAsync(row: PhotoRow, reason: string): Promise<boolean> {
    const userId = signedInUserId();
    const op: QueueOp = {
      opId: row.clientFileId, userId: userId ?? '', deviceId: '', recordKey: row.recordId, seq: 0, kind: 'photo',
      method: 'POST', path: attachmentsPath(row),
      // facts only - the bytes stay sealed on the device and go through the upload route after acceptance (R8-17)
      body: { clientFileId: row.clientFileId, fileName: row.fileName, contentType: row.mime, sizeBytes: row.bytes, refusal: reason },
      occurredAt: row.createdAt, clientTime: row.createdAt, state: 'quarantined', attempts: row.attempts,
    };
    try {
      const out = await sendToIntakeAsync([op], userId !== null ? { userId } : undefined);
      return out.sent.includes(row.clientFileId);
    } catch {
      return false;
    }
  }

  async function allRows(): Promise<PhotoRow[]> {
    return (await store.list(PhotoCollection)).map(r => r.value as PhotoRow)
      .sort((a, b) => a.createdAt.localeCompare(b.createdAt) || a.clientFileId.localeCompare(b.clientFileId));
  }

  async function enqueue(row: PhotoRow): Promise<void> {
    if (row.parentOpId !== undefined) waitingParents.add(row.parentOpId); // released by refreshParentsAsync once applied
    await queue.enqueue({ clientFileId: row.clientFileId, recordOpId: row.parentOpId ?? `record:${row.recordId}`, bytes: row.bytes });
  }

  function tickSoon(): void {
    void refreshParentsAsync().then(() => queue.tick()).catch(() => undefined);
  }

  async function addOneAsync(recordId: string, source: PhotoSource, parent?: PhotoParent): Promise<{ refused: string } | { clientFileId: string; bytes: number }> {
      await service.startAsync();
      const gate = canAddPhoto((await service.rows(recordId)).length);
      if (!gate.allowed) return { refused: gate.message };
      const fs = fileSystem();
      let compressed: { base64: string; width: number; height: number };
      try {
        compressed = await compressAsync(source);
      } finally {
        // a camera capture (or a picker's cache copy) is the app's own plaintext: gone at once; a library original stays
        if (fs !== null && appOwned(fs, source.uri)) await deleteQuietly(fs, source.uri);
      }

      const clientFileId = session.uuidV7();
      const at = await sealAsync(store, clientFileId, compressed.base64);
      const bytes = Math.floor((compressed.base64.length * 3) / 4);
      const row: PhotoRow = {
        clientFileId, recordId, fileName: photoName(source.fileName, clientFileId), mime: 'image/jpeg',
        width: compressed.width, height: compressed.height, bytes, localUri: at.localUri, sealed: at.sealed,
        state: 'waiting', attempts: 0, createdAt: new Date().toISOString(),
        ...(parent !== undefined && parent.kind !== 'work_order' ? { parentKind: parent.kind } : {}),
        ...(parent?.opId !== undefined ? { parentOpId: parent.opId } : {}),
      };
      await putRow(row);
      thumbs.set(clientFileId, `data:image/jpeg;base64,${compressed.base64}`);
      await enqueue(row);
      notify();
      tickSoon(); // starts the upload and RETURNS: nothing waits on it (SQ-6)
      return { clientFileId, bytes };
  }

  async function replaceOneAsync(clientFileId: string, jpegBase64: string, size: { width: number; height: number }): Promise<{ refused: string } | { clientFileId: string }> {
      await service.startAsync();
      // an attempt in flight settles first (at most 30 s): the marked photo never races its own original
      let old = await getRow(clientFileId);
      for (let i = 0; i < 60 && old !== undefined && old.state === 'uploading'; i++) {
        await new Promise(r => setTimeout(r, 500));
        old = await getRow(clientFileId);
      }
      if (old === undefined) return { refused: 'This photo is no longer on the phone.' };
      const replacing = old.state !== 'uploaded' && old.state !== 'held';
      if (!replacing && !canAddPhoto((await service.rows(old.recordId)).length).allowed) return { refused: 'Up to 10 photos per record' };
      let removed = !replacing;
      for (let i = 0; i < 60 && !removed; i++) {
        removed = queue.remove(clientFileId);
        if (!removed) await new Promise(r => setTimeout(r, 500));
      }
      if (!removed || old.state === 'uploading') return { refused: 'This photo is uploading. Mark it up when the upload finishes.' };

      const fresh = session.uuidV7();
      const at = await sealAsync(store, fresh, jpegBase64);
      const row: PhotoRow = {
        ...old, clientFileId: fresh, width: size.width, height: size.height, bytes: Math.floor((jpegBase64.length * 3) / 4),
        localUri: at.localUri, sealed: at.sealed, state: 'waiting', attempts: 0, attachmentId: undefined, lastError: undefined,
        // W6-F (K8-108 #1): a NEW photo - never born evicted, uploaded, used or held (the parent hold sets heldByParent again)
        evicted: undefined, uploadedAt: undefined, lastUsedAt: undefined, heldByParent: undefined,
        createdAt: replacing ? old.createdAt : new Date().toISOString(), fileName: photoName(null, fresh),
      };
      await putRow(row);
      if (replacing) {
        await store.remove(PhotoCollection, clientFileId);
        await removeBytesAsync(store, old);
        thumbs.delete(clientFileId);
      }
      thumbs.set(fresh, `data:image/jpeg;base64,${jpegBase64}`);
      await enqueue(row);
      notify();
      tickSoon();
      return { clientFileId: fresh };
  }

  const service: PhotoService = {
    startAsync() {
      started ??= (async () => {
        await loadQuotaAsync();
        for (const row of await allRows()) {
          if (row.state === 'uploaded' || row.state === 'held' || row.state === 'refused') continue;
          // an upload cut off by a restart is sent again under the SAME clientFileId (the server recognises it, MR8-10)
          if (row.state === 'uploading') await putRow({ ...row, state: 'failed', lastError: 'interrupted' });
          await enqueue(row);
        }
        await refreshParentsAsync();
      })().catch(e => { started = null; throw e; });
      return started;
    },

    async rows(recordId) {
      return (await allRows()).filter(r => r.recordId === recordId);
    },

    addAsync(recordId, source, parent) {
      return serial(() => addOneAsync(recordId, source, parent));
    },

    evictAsync(needBytes) {
      return serial(async () => {
        const candidates = (await allRows())
          .filter(r => r.state === 'uploaded' && r.evicted !== true)
          .map(r => ({ r, used: r.lastUsedAt ?? r.uploadedAt ?? r.createdAt }))
          .sort((a, b) => a.used.localeCompare(b.used) || a.r.createdAt.localeCompare(b.r.createdAt) || a.r.clientFileId.localeCompare(b.r.clientFileId));
        const evicted: string[] = [];
        let freed = 0;
        for (const { r } of candidates) {
          if (freed >= needBytes) break;
          await removeBytesAsync(store, r);
          await putRow({ ...r, evicted: true });
          thumbs.delete(r.clientFileId);
          freed += r.bytes;
          evicted.push(r.clientFileId);
        }
        if (evicted.length > 0) { log('photos.evicted', { count: evicted.length }); notify(); }
        return evicted;
      });
    },

    discardAsync(recordId) {
      return serial(async () => {
        for (const row of await service.rows(recordId)) {
          if (row.state === 'uploaded' || row.state === 'uploading') continue;
          if (!queue.remove(row.clientFileId)) continue;
          await store.remove(PhotoCollection, row.clientFileId).catch(() => undefined);
          await removeBytesAsync(store, row);
          thumbs.delete(row.clientFileId);
        }
        notify();
      });
    },

    quotaMessage() {
      return quota.message();
    },

    replaceAsync(clientFileId, jpegBase64, size) {
      return serial(() => replaceOneAsync(clientFileId, jpegBase64, size));
    },

    retry(clientFileId) {
      queue.retry(clientFileId);
      notify();
    },

    tick() {
      tickSoon();
    },

    async thumbnailAsync(row) {
      const held = thumbs.get(row.clientFileId);
      if (held !== undefined) return held;
      if (row.evicted === true) throw new Error('photo_evicted'); // the server holds it; the device copy was cached data
      const uri = `data:${row.mime};base64,${await readPhotoBase64Async(store, row)}`;
      thumbs.set(row.clientFileId, uri);
      return uri;
    },

    subscribe(listener) {
      listeners.add(listener);
      return () => { listeners.delete(listener); };
    },
  };

  return service;
}

/**
 * A device FormData: React Native's own (the global on a device - it takes a {uri, name, type} file part and streams the
 * file natively). A host whose global FormData is the WHATWG one (Node under Jest) gets React Native's class itself.
 */
function nativeForm(): FormData {
  const G = (globalThis as { FormData?: { prototype?: { getParts?: unknown } } }).FormData;
  if (G !== undefined && typeof G.prototype?.getParts === 'function') return new FormData();
  // eslint-disable-next-line @typescript-eslint/no-require-imports
  const RN = require('react-native/Libraries/Network/FormData') as { default: new () => FormData };
  return new RN.default();
}

async function serializeFormAsync(form: FormData): Promise<{ body: Uint8Array; contentType: string }> {
  const encoded = new Response(form);
  const contentType = encoded.headers.get('Content-Type') ?? '';
  return { body: new Uint8Array(await encoded.arrayBuffer()), contentType };
}

const QuotaCollection = 'photo_quota';
const ServedDoc = 'served';
const ConfigWaitMs = 5_000;

/** The served upload_quota_mb_per_day (GET /api/v1/mobile/config uploadQuotaMbPerDay); null when not reachable. */
async function servedQuotaMbAsync(): Promise<number | null> {
  let timer: ReturnType<typeof setTimeout> | undefined;
  try {
    const res = await Promise.race([
      session.client().get<{ uploadQuotaMbPerDay?: unknown }>('/api/v1/mobile/config'),
      new Promise<null>(resolve => { timer = setTimeout(() => resolve(null), ConfigWaitMs); }),
    ]);
    if (res === null || res.kind !== 'ok') return null;
    const raw = res.body?.uploadQuotaMbPerDay;
    const mb = typeof raw === 'number' ? raw : typeof raw === 'string' ? Number(raw) : NaN;
    return Number.isFinite(mb) && mb > 0 ? mb : null;
  } catch {
    return null;
  } finally {
    if (timer !== undefined) clearTimeout(timer);
  }
}

/** K8-100: the server's reason from the ledger row that parked the op (the same reading as sync/ui parkedReason). */
function refusalReason(state: string, ledger: { toState: string; detail?: string }[]): string {
  for (let i = ledger.length - 1; i >= 0; i--) {
    const row = ledger[i];
    if (row.toState !== state) continue;
    const d = row.detail ?? '';
    if (d.startsWith('{')) {
      try {
        const parsed = JSON.parse(d) as { detail?: unknown; title?: unknown };
        if (typeof parsed.detail === 'string' && parsed.detail.length > 0) return parsed.detail;
        if (typeof parsed.title === 'string' && parsed.title.length > 0) return parsed.title;
      } catch {
        return d;
      }
    } else if (d.length > 0) return d;
    break;
  }
  return state === 'withdrawn' ? 'The request was withdrawn on this device.' : 'The server did not accept the request.';
}

/** The record's attachment route: a request (W3b, K8-92) or a work order (W3). */
function attachmentsPath(row: PhotoRow): string {
  const id = encodeURIComponent(row.recordId);
  return row.parentKind === 'request' ? `/api/v1/requests/${id}/attachments` : `/api/v1/work-orders/${id}/attachments`;
}

function photoName(given: string | null | undefined, clientFileId: string): string {
  const base = typeof given === 'string' ? given.replace(/\.[A-Za-z0-9]{1,8}$/, '').replace(/[^A-Za-z0-9 _-]/g, '').trim() : '';
  return `${base.length > 0 ? base.slice(0, 60) : `photo-${clientFileId.slice(-8)}`}.jpg`;
}
