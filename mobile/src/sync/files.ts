// Run 8 K8-83 (MOB-06 reopened; ACs 1, 3, 4; R8-22; D27): the files ON the device. A downloaded file is the local-store
// record collection 'document' (id = the file's id: a marked document's documentId, a job SDS's partAttachmentId, an
// order attachment's id), value DocumentFile {name, mime, localUri, mb, lastUsedMs}. The files live under the app's
// document directory in a PER-USER folder (a workstation partition never shares files with another user - the store is
// partitioned the same way, K8-65/K8-66); a wipe deletes the whole files root (wipeFilesAsync, device/wipe.ts).
// Each sync pass (runtime) downloads what the manifest and the stored work orders name and the device lacks, up to the
// administrator's storage limit (R8-22): at the limit nothing more downloads, a file that would cross it is deleted
// again, and nothing is evicted silently. evictAsync frees space from cached documents ONLY, least recently used first:
// the queue, the ledger, photos and every other collection are never candidates (AC4).
// W5c (K8-105): the use against the limit also counts the photo files held on the device (an unsent photo too - space
// is space); over the limit, or when a downloaded document needs space, the sealed files of UPLOADED photos are evicted
// least recently used first (PhotoService.evictAsync); an unsent photo is never evicted.
// The bearer rides the request headers exactly as the shared client sends it; a URL is never logged.
import * as session from '../auth/session';
import { log } from '../diag/log';
import { evictionPlan } from '../domain';
import { decryptFile, encryptFile, nativeStoreKeyHexAsync, partitionKeyName, partitionSafeId } from '../store/keys';
import type { LocalStore } from '../store/types';

export const DocumentCollection = 'document';
export const DownloadStateKey = { collection: 'download_state', id: 'horizon' } as const;

/** W1 D7: how a downloaded file is sealed - AES-GCM under a per-file key wrapped by the store key named keyName. */
export type FileSeal = { keyName: string; wrappedKey: string; iv: string };
export type DocumentFile = { name: string; mime: string; localUri: string; mb: number; lastUsedMs: number; revision?: number; sealed?: FileSeal };
export type DownloadState = {
  through: string; lastUpdatedAt: string; horizonDays: number; mbPerDay?: number; limitReached?: boolean; requestedDays?: number;
  /** When limitReached: the usage and the limit it was reached at. Until usage drops or the limit rises, a pass does not
   *  download (and delete) the same too-large file again. */
  limitAt?: { usedMb: number; limitMb: number };
};

/** The manifest members the download reads (SyncManifestView, camelCase). */
export type FilesManifest = {
  asOf?: string;
  horizonDays?: number;
  documents?: { documentId: string; title?: string | null; currentRevision?: number }[];
  sds?: { partAttachmentId: string; partId: string }[];
};

const Mb = 1_048_576;
/** The storage limit when the server's config did not answer (MOB-06 R2 screen fallback, unchanged). */
export const FallbackStorageLimitMb = 500;
const FilesRoot = 'ww-docs/';

type LegacyFs = {
  documentDirectory: string | null;
  cacheDirectory?: string | null;
  EncodingType?: { Base64?: string };
  readAsStringAsync(uri: string, o?: { encoding?: string }): Promise<string>;
  writeAsStringAsync(uri: string, data: string, o?: { encoding?: string }): Promise<void>;
  makeDirectoryAsync(uri: string, o?: { intermediates?: boolean }): Promise<void>;
  downloadAsync(url: string, localUri: string, o?: { headers?: Record<string, string> }): Promise<{
    uri: string; status: number; headers: Record<string, string>; mimeType?: string | null;
  }>;
  getInfoAsync(uri: string): Promise<{ exists: boolean; size?: number; modificationTime?: number }>;
  deleteAsync(uri: string, o?: { idempotent?: boolean }): Promise<void>;
  readDirectoryAsync?(uri: string): Promise<string[]>;
};

/** SDK 58: the file API lives at 'expo-file-system/legacy' (the root exports are deprecated stubs). Lazy: tests and the
 *  web target load this module without the native module. */
function fileSystem(): LegacyFs | null {
  try {
    // eslint-disable-next-line @typescript-eslint/no-require-imports
    const fs = require('expo-file-system/legacy') as Partial<LegacyFs>;
    return typeof fs.downloadAsync === 'function' && typeof fs.documentDirectory === 'string' ? fs as LegacyFs : null;
  } catch {
    return null;
  }
}

function base64Of(fs: LegacyFs): { encoding: string } {
  return { encoding: fs.EncodingType?.Base64 ?? 'base64' };
}

function bytesFromBase64(b64: string): Uint8Array {
  const bin = atob(b64);
  const out = new Uint8Array(bin.length);
  for (let i = 0; i < bin.length; i++) out[i] = bin.charCodeAt(i);
  return out;
}

function base64FromBytes(bytes: Uint8Array): string {
  let bin = '';
  const Chunk = 0x8000;
  for (let i = 0; i < bytes.length; i += Chunk) bin += String.fromCharCode(...bytes.subarray(i, i + Chunk));
  return btoa(bin);
}

/** The store key entry of a partition (the personal store's own entry when userId is null). */
function storeKeyName(userId: string | null): string {
  return userId !== null ? partitionKeyName(userId) : 'ww.store.key';
}

/**
 * W1 D7 (MR8-11-AC2, MR8-14-AC4): the plaintext at `plainUri` is sealed into `sealedUri` - AES-GCM under a random file key
 * wrapped by the partition's store key (store/keys.ts encryptFile) - and the plaintext is deleted. Nothing plaintext stays
 * on disk: a failure deletes both files and throws.
 */
async function sealFileAsync(fs: LegacyFs, plainUri: string, sealedUri: string, userId: string | null): Promise<FileSeal> {
  try {
    const keyName = storeKeyName(userId);
    const keyHex = await nativeStoreKeyHexAsync(keyName);
    const plain = bytesFromBase64(await fs.readAsStringAsync(plainUri, base64Of(fs)));
    const sealed = encryptFile(plain, keyHex);
    await fs.writeAsStringAsync(sealedUri, base64FromBytes(sealed.cipher), base64Of(fs));
    return { keyName, wrappedKey: sealed.wrappedKey, iv: sealed.iv };
  } catch (e) {
    await fs.deleteAsync(sealedUri, { idempotent: true }).catch(() => undefined);
    throw e;
  } finally {
    await fs.deleteAsync(plainUri, { idempotent: true }).catch(() => undefined); // the plaintext never stays
  }
}

/**
 * W1 D7: "Open document" - the sealed file is decrypted to a TEMPORARY file (cache directory), `use` hands it on (the
 * share sheet), and the temporary plaintext is deleted afterwards, whatever `use` did. A file without a seal (none is
 * written since W1) is handed on as it is.
 */
export async function withOpenedDocumentAsync<T>(file: { localUri: string; name?: string; sealed?: FileSeal }, use: (uri: string) => Promise<T>): Promise<T> {
  const fs = fileSystem();
  if (fs === null || file.sealed === undefined) return use(file.localUri);
  const keyHex = await nativeStoreKeyHexAsync(file.sealed.keyName);
  const cipher = bytesFromBase64(await fs.readAsStringAsync(file.localUri, base64Of(fs)));
  const plain = decryptFile({ wrappedKey: file.sealed.wrappedKey, iv: file.sealed.iv, cipher }, keyHex);
  const dir = fs.cacheDirectory ?? fs.documentDirectory ?? '';
  const temp = `${dir}ww-open-${Date.now().toString(36)}${Math.floor(Math.random() * 1e9).toString(36)}${extensionOf(file.name ?? '')}`;
  try {
    await fs.writeAsStringAsync(temp, base64FromBytes(plain), base64Of(fs));
    return await use(temp);
  } finally {
    await fs.deleteAsync(temp, { idempotent: true }).catch(() => log('files.temp_delete_failed'));
  }
}

/** The files folder of one store partition: the personal store, or a workstation user's own. */
export function filesFolder(documentDirectory: string, userId: string | null): string {
  // partitionSafeId strips '_', so the personal folder can never collide with a user id
  return `${documentDirectory}${FilesRoot}${userId !== null ? partitionSafeId(userId) : '_personal'}/`;
}

/** The sum of the downloaded files' sizes, in MB (unrounded). */
export async function usedMbAsync(store: LocalStore): Promise<number> {
  let used = 0;
  for (const r of await store.list(DocumentCollection)) {
    const mb = (r.value as { mb?: unknown } | undefined)?.mb;
    if (typeof mb === 'number' && Number.isFinite(mb) && mb > 0) used += mb;
  }

  return used;
}

/** W5c (K8-105): the photo collection of the partition (media/photoService PhotoCollection; named here, not imported,
 *  so the files module stays light). */
const PhotoUploadCollection = 'photo_upload';

/**
 * W5c (K8-105, MOB-06-AC4, D27): the photos' share of the storage use. Space is space: EVERY photo file still held on the
 * device counts (an unsent photo too); only the UPLOADED ones are evictable (cached data - the server holds them).
 */
export async function photoUsageMbAsync(store: LocalStore): Promise<{ usedMb: number; evictableMb: number }> {
  let usedMb = 0;
  let evictableMb = 0;
  for (const r of await store.list(PhotoUploadCollection)) {
    const v = r.value as { bytes?: unknown; state?: unknown; evicted?: unknown } | undefined;
    if (v === undefined || v.evicted === true || typeof v.bytes !== 'number' || !Number.isFinite(v.bytes) || v.bytes <= 0) continue;
    usedMb += v.bytes / Mb;
    if (v.state === 'uploaded') evictableMb += v.bytes / Mb;
  }

  return { usedMb, evictableMb };
}

/** W5c: the device's storage use against the administrator's limit - the downloaded files plus the photo files held. */
export async function storageUsedMbAsync(store: LocalStore): Promise<number> {
  return (await usedMbAsync(store)) + (await photoUsageMbAsync(store)).usedMb;
}

/**
 * W5c (K8-105): frees needMb by evicting the sealed files of UPLOADED photos, least recently used first, through the
 * partition's ONE photo service (PhotoService.evictAsync - an unsent photo is never a candidate). Never throws; answers
 * how many were evicted.
 */
async function evictUploadedPhotosAsync(store: LocalStore, needMb: number): Promise<number> {
  if (!(needMb > 0)) return 0;
  try {
    // eslint-disable-next-line @typescript-eslint/no-require-imports
    const photos = require('../media/photoService') as typeof import('../media/photoService');
    const evicted = await photos.photoServiceFor(store).evictAsync(Math.ceil(needMb * Mb));
    return evicted.length;
  } catch {
    log('files.photo_evict_failed');
    return 0;
  }
}

/**
 * MOB-06-AC4 (D27): frees needMb from cached documents ONLY - least recently used first (evictionPlan). Each evicted file is
 * deleted and its record removed; the evicted ids are returned. Every other collection is untouched.
 */
export async function evictAsync(store: LocalStore, needMb: number): Promise<string[]> {
  const docs = await store.list(DocumentCollection);
  const items = docs.map(r => {
    const v = r.value as Partial<DocumentFile> | undefined;
    return { key: r.id, kind: 'cached' as const, lastUsedMs: typeof v?.lastUsedMs === 'number' ? v.lastUsedMs : 0, mb: typeof v?.mb === 'number' ? v.mb : 0 };
  });
  const plan = evictionPlan(items, needMb);
  const fs = fileSystem();
  const evicted: string[] = [];
  for (const id of plan) {
    const v = docs.find(r => r.id === id)?.value as Partial<DocumentFile> | undefined;
    if (typeof v?.localUri === 'string' && v.localUri.length > 0) {
      try {
        await fs?.deleteAsync(v.localUri, { idempotent: true });
      } catch {
        log('files.delete_failed');
        continue; // the file is still there: its record stays so the space stays counted
      }
    }

    await store.remove(DocumentCollection, id);
    evicted.push(id);
  }

  return evicted;
}

/** M7: the LRU clock - a document opened now is the last to be evicted. */
export async function touchDocumentAsync(store: LocalStore, id: string, nowMs: number = Date.now()): Promise<void> {
  const record = await store.get(DocumentCollection, id);
  if (record === undefined) return;
  await store.put({ ...record, value: { ...(record.value as object), lastUsedMs: nowMs } });
}

/** W6-F M6: the app's own decrypted temporaries - a photo being sent, an opened document. */
const TempPrefixes = ['ww-send-', 'ww-open-'] as const;
/** W6-F M6: expo-image-manipulator's plaintext output folder in the cache directory. */
const ManipulatorFolder = 'ImageManipulator';

/**
 * W6-F M6 (K8-109): removes the decrypted TEMPORARY plaintext a crash or a kill left behind - every ww-send-* / ww-open-*
 * entry in the cache folder (and in the documents folder, where they go when there is no cache folder) and the image
 * manipulator's cache folder. The sealed files root (ww-docs/) and every other entry are never touched. Never throws.
 */
/** K8-119 #9: this JS process's start (seconds, the unit getInfoAsync answers modificationTime in). */
const ProcessStartSec = Math.floor(Date.now() / 1000);

/**
 * K8-119 #9: with no argument (the root layout's mount sweep) only the temporaries a PREVIOUS run left are removed - an
 * entry whose modificationTime is older than this process's start; one this process wrote (a resumed photo upload, a
 * document being opened) is kept. An entry whose age cannot be read is removed (plaintext never outlives an unreadable
 * check; the worst overlap is one upload retried later, the sealed original intact). `all` (the device wipe) removes
 * every temporary whatever its age.
 */
export async function sweepTempFilesAsync(o: { all?: boolean } = {}): Promise<void> {
  const fs = fileSystem();
  if (fs === null || typeof fs.readDirectoryAsync !== 'function') return;
  const dirs = [...new Set([fs.cacheDirectory, fs.documentDirectory].filter((d): d is string => typeof d === 'string' && d.length > 0))];
  let removed = 0;
  for (const dir of dirs) {
    let names: string[];
    try {
      names = await fs.readDirectoryAsync(dir);
    } catch {
      continue;
    }

    for (const name of names) {
      const isTemp = TempPrefixes.some(p => name.startsWith(p)) || (dir === fs.cacheDirectory && name === ManipulatorFolder);
      if (!isTemp) continue;
      if (o.all !== true && await writtenThisProcessAsync(fs, `${dir}${name}`)) continue;
      try {
        await fs.deleteAsync(`${dir}${name}`, { idempotent: true });
        removed++;
      } catch {
        log('files.temp_sweep_failed');
      }
    }
  }

  if (removed > 0) log('files.temp_swept', { count: removed });
}

async function writtenThisProcessAsync(fs: LegacyFs, uri: string): Promise<boolean> {
  try {
    const t = (await fs.getInfoAsync(uri)).modificationTime;
    // K8-121: a stamp in the future (clock ran ahead when a previous run wrote it) is not this process's.
    return typeof t === 'number' && Number.isFinite(t) && t >= ProcessStartSec && t <= Date.now() / 1000 + 5;
  } catch {
    return false;
  }
}

/** MOB-20-AC4 / R8-41: a wipe removes every partition's files (the whole files root) and every temporary. Never throws. */
export async function wipeFilesAsync(): Promise<void> {
  const fs = fileSystem();
  if (fs === null || fs.documentDirectory === null) return;
  try {
    await fs.deleteAsync(`${fs.documentDirectory}${FilesRoot}`, { idempotent: true });
  } catch {
    log('device.files_erase_failed');
  }

  await sweepTempFilesAsync({ all: true }); // W6-F M6: the decrypted temporaries go with the sealed files (K8-119 #9: whatever their age)
}

/** One partition's files (a removed workstation profile, "Remove data from this phone"). Never throws. */
export async function wipeUserFilesAsync(userId: string | null): Promise<void> {
  const fs = fileSystem();
  if (fs === null || fs.documentDirectory === null) return;
  try {
    await fs.deleteAsync(filesFolder(fs.documentDirectory, userId), { idempotent: true });
  } catch {
    log('device.files_erase_failed');
  }
}

type Target = { id: string; name: string; path: string; revision?: number };

/** What this pass should hold: the marked documents, the jobs' SDS and the stored orders' attachments. */
async function targetsAsync(store: LocalStore, manifest: FilesManifest): Promise<Target[]> {
  const targets: Target[] = [];
  const seen = new Set<string>();
  const add = (t: Target) => { if (!seen.has(t.id)) { seen.add(t.id); targets.push(t); } };
  for (const d of manifest.documents ?? []) {
    if (typeof d?.documentId !== 'string') continue;
    // K8-82: currentRevision 0 = the document has no revision yet (nothing to download). An older server that does not
    // send it is asked for revision 1 (flagged at Gate 4).
    const revision = typeof d.currentRevision === 'number' ? d.currentRevision : 1;
    if (revision <= 0) continue;
    add({
      id: d.documentId, name: d.title ?? 'Document', revision,
      path: `/api/v1/documents/${encodeURIComponent(d.documentId)}/revisions/${revision}/file`,
    });
  }

  for (const s of manifest.sds ?? []) {
    if (typeof s?.partAttachmentId !== 'string' || typeof s.partId !== 'string') continue;
    add({
      id: s.partAttachmentId, name: 'Safety data sheet',
      path: `/api/v1/parts/${encodeURIComponent(s.partId)}/attachments/${encodeURIComponent(s.partAttachmentId)}/content`,
    });
  }

  for (const wo of await store.list('work_order')) {
    const docs = (wo.value as { documents?: unknown } | undefined)?.documents;
    if (!Array.isArray(docs)) continue;
    for (const d of docs as { id?: unknown; name?: unknown }[]) {
      if (typeof d?.id !== 'string') continue;
      add({
        id: d.id, name: typeof d.name === 'string' ? d.name : 'Attachment',
        path: `/api/v1/work-orders/${encodeURIComponent(wo.id)}/attachments/${encodeURIComponent(d.id)}/content`,
      });
    }
  }

  return targets;
}

/** The headers the shared client sends (bearer, device id, app version, platform). typeof-guarded: a partial session mock. */
function requestHeaders(): Record<string, string> {
  const s = session as Partial<typeof session>;
  const headers: Record<string, string> = {};
  try {
    const ctx = typeof s.requestContext === 'function' ? s.requestContext() : undefined;
    if (ctx !== undefined) {
      headers['X-App-Version'] = ctx.appVersion;
      headers['X-Client-Platform'] = ctx.platform;
      if (ctx.deviceId) headers['X-Device-Id'] = ctx.deviceId;
    }

    const access = typeof s.tokenSource === 'function' ? s.tokenSource().access() : null;
    if (access) headers.Authorization = `Bearer ${access}`;
  } catch {
    // no session context: the server answers 401 and nothing is kept
  }

  return headers;
}

function apiBase(): string | null {
  const s = session as Partial<typeof session>;
  // MOB-29-AC2: a release build with a non-https server address sends nothing
  if (typeof s.apiBaseProblem === 'function' && s.apiBaseProblem() !== null) return null;
  return typeof s.ApiBase === 'string' ? s.ApiBase : '';
}

function extensionOf(name: string): string {
  const m = /\.([A-Za-z0-9]{1,8})$/.exec(name);
  return m !== null ? `.${m[1].toLowerCase()}` : '';
}

function mimeOf(res: { mimeType?: string | null; headers?: Record<string, string> }): string {
  if (typeof res.mimeType === 'string' && res.mimeType.length > 0) return res.mimeType;
  const header = Object.entries(res.headers ?? {}).find(([k]) => k.toLowerCase() === 'content-type')?.[1];
  return typeof header === 'string' && header.length > 0 ? header.split(';')[0].trim() : 'application/octet-stream';
}

/** 'YYYY-MM-DD' of the manifest asOf plus the horizon (UTC calendar arithmetic). */
export function horizonThrough(asOf: string, horizonDays: number): string {
  const day = new Date(`${asOf.slice(0, 10)}T00:00:00.000Z`);
  day.setUTCDate(day.getUTCDate() + horizonDays);
  return day.toISOString().slice(0, 10);
}

/**
 * M2/M3: one pass of the file download, then the download state. Files already held (a 'document' record with a localUri,
 * of the same revision) are never asked again. R8-22: at the limit nothing more downloads; a file that would cross the
 * limit is deleted again and no record is kept; limitReached is recorded.
 */
export async function downloadFilesAsync(store: LocalStore, o: {
  manifest: FilesManifest; userId: string | null; limitMb: number; mbPerDay?: number;
}): Promise<{ downloaded: number; limitReached: boolean }> {
  // W5c (K8-105): the use counts the photo files held; over the limit, uploaded photos (cached data) make room first
  let used = await storageUsedMbAsync(store);
  if (used > o.limitMb && await evictUploadedPhotosAsync(store, used - o.limitMb) > 0) used = await storageUsedMbAsync(store);
  const previous = (await store.get(DownloadStateKey.collection, DownloadStateKey.id))?.value as Partial<DownloadState> | undefined;
  const stillFull = previous?.limitReached === true && previous.limitAt !== undefined
    && used >= previous.limitAt.usedMb && o.limitMb <= previous.limitAt.limitMb;
  let limitReached = used >= o.limitMb || stillFull;
  let downloaded = 0;
  const fs = fileSystem();
  const base = apiBase();
  if (fs !== null && fs.documentDirectory !== null && base !== null && !limitReached) {
    const folder = filesFolder(fs.documentDirectory, o.userId);
    try {
      await fs.makeDirectoryAsync(folder, { intermediates: true });
    } catch {
      // an existing folder answers an error on some platforms; the download itself reports a real failure
    }

    const headers = requestHeaders();
    for (const t of await targetsAsync(store, o.manifest)) {
      const held = (await store.get(DocumentCollection, t.id))?.value as Partial<DocumentFile> | undefined;
      const hasFile = typeof held?.localUri === 'string' && held.localUri.length > 0;
      if (hasFile && (t.revision === undefined || held?.revision === undefined || held.revision === t.revision)) continue;
      // W6-F (K8-108 #9): a NEW revision replaces the held file - its space counts as freed BEFORE both limit checks
      const oldMb = hasFile && typeof held?.mb === 'number' ? held.mb : 0;
      if (used - oldMb >= o.limitMb) { limitReached = true; break; }

      // W1 D7: the stored file is the SEALED copy (.enc); the download lands in a temporary file that sealing deletes
      const localUri = `${folder}${partitionSafeId(t.id)}${t.revision !== undefined ? `-r${t.revision}` : ''}${extensionOf(t.name)}.enc`;
      const partUri = `${localUri}.part`;
      let mb: number;
      let mime: string;
      let sealed: FileSeal;
      try {
        const res = await fs.downloadAsync(base + t.path, partUri, { headers });
        if (res.status < 200 || res.status >= 300) {
          await fs.deleteAsync(partUri, { idempotent: true }).catch(() => undefined); // the error body is not the file
          log('files.download_refused', { status: res.status });
          continue;
        }

        const info = await fs.getInfoAsync(partUri);
        mb = info.exists && typeof info.size === 'number' ? info.size / Mb : 0;
        mime = mimeOf(res);
        sealed = await sealFileAsync(fs, partUri, localUri, o.userId);
      } catch {
        await fs.deleteAsync(partUri, { idempotent: true }).catch(() => undefined);
        log('files.download_failed'); // never the URL
        continue;
      }

      if (used - oldMb + mb > o.limitMb && await evictUploadedPhotosAsync(store, used - oldMb + mb - o.limitMb) > 0) {
        // W5c (K8-105): the document needs space - uploaded photo files make room (LRU); unsent photos never
        used = await storageUsedMbAsync(store);
      }

      if (used - oldMb + mb > o.limitMb) {
        await fs.deleteAsync(localUri, { idempotent: true }).catch(() => undefined); // R8-22: never kept past the limit
        limitReached = true;
        break;
      }

      const value: DocumentFile = {
        name: t.name, mime, localUri, mb, lastUsedMs: Date.now(), ...(t.revision !== undefined ? { revision: t.revision } : {}), sealed,
      };
      await store.put({ collection: DocumentCollection, id: t.id, value, updatedAt: new Date().toISOString() });
      if (hasFile && held?.localUri !== localUri) {
        // a NEW revision replaced the old file: the old one goes, and its space with it
        await fs.deleteAsync(held!.localUri!, { idempotent: true }).catch(() => undefined);
        used -= oldMb;
      }

      used += mb;
      downloaded++;
    }

    if (downloaded > 0) await markOfflineDocumentsAsync(store);
  }

  await writeStateAsync(store, o.manifest, { limitReached, usedMb: used, limitMb: o.limitMb, mbPerDay: o.mbPerDay });
  return { downloaded, limitReached };
}

/** The work orders' document lists say which files are now on this device (the B7 offline flag). */
async function markOfflineDocumentsAsync(store: LocalStore): Promise<void> {
  for (const wo of await store.list('work_order')) {
    const v = wo.value as { documents?: unknown } | undefined;
    if (!Array.isArray(v?.documents)) continue;
    let changed = false;
    const documents = [];
    for (const d of v.documents as { id: string; name: string; offline?: boolean }[]) {
      const file = (await store.get(DocumentCollection, d.id))?.value as { localUri?: unknown } | undefined;
      const offline = typeof file?.localUri === 'string' && file.localUri.length > 0;
      if (offline !== (d.offline === true)) changed = true;
      documents.push({ ...d, offline });
    }

    if (changed) await store.put({ ...wo, value: { ...(v as object), documents } });
  }
}

async function writeStateAsync(store: LocalStore, manifest: FilesManifest, o: { limitReached: boolean; usedMb: number; limitMb: number; mbPerDay?: number }): Promise<void> {
  if (typeof manifest.asOf !== 'string' || typeof manifest.horizonDays !== 'number') return;
  const previous = (await store.get(DownloadStateKey.collection, DownloadStateKey.id))?.value as Partial<DownloadState> | undefined;
  // mbPerDay: the configured figure, else the measured one (the files held over the days they cover), else the last known
  const measured = manifest.horizonDays > 0 && o.usedMb > 0 ? o.usedMb / manifest.horizonDays : undefined;
  const mbPerDay = o.mbPerDay ?? measured ?? previous?.mbPerDay;
  const state: DownloadState = {
    through: horizonThrough(manifest.asOf, manifest.horizonDays),
    lastUpdatedAt: manifest.asOf,
    horizonDays: manifest.horizonDays,
    limitReached: o.limitReached,
    ...(o.limitReached ? { limitAt: { usedMb: o.usedMb, limitMb: o.limitMb } } : {}),
    ...(mbPerDay !== undefined ? { mbPerDay } : {}),
    ...(typeof previous?.requestedDays === 'number' ? { requestedDays: previous.requestedDays } : {}),
  };
  await store.put({ collection: DownloadStateKey.collection, id: DownloadStateKey.id, value: state, updatedAt: new Date().toISOString() });
}
