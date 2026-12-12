// Run 8 R3b MOB-11 (QA Engineer, tests first, RED): the camera's jest-testable layer (P15 addPhotoAsync) over the
// REAL P4/P5 media modules, and the NEW markup state model (P14 ../media/markup). Native capture itself is the
// owed device check (Gate 5) - nothing here pretends to exercise a real camera.
import { load } from '../testing/r3Contract';
import { canAddPhoto, compressionPlan } from '../media/photos';
import { createUploadQueue } from '../media/uploadQueue';

type UploadQueue = ReturnType<typeof createUploadQueue>; // the R3a module keeps its queue type inferred

jest.mock('expo-secure-store', () => ({
  __esModule: true,
  WHEN_UNLOCKED_THIS_DEVICE_ONLY: 'WHEN_UNLOCKED_THIS_DEVICE_ONLY',
  getItemAsync: jest.fn(async () => null),
  setItemAsync: jest.fn(async () => undefined),
  deleteItemAsync: jest.fn(async () => undefined),
}));
jest.mock('expo-camera', () => ({
  __esModule: true,
  CameraView: () => null,
  useCameraPermissions: () => [{ granted: true }, jest.fn()],
}));
jest.mock('expo-image-manipulator', () => ({
  __esModule: true,
  manipulateAsync: jest.fn(async () => ({ uri: 'file:///compressed.jpg', width: 1600, height: 1200 })),
  SaveFormat: { JPEG: 'jpeg' },
}));
jest.mock('expo-router', () => ({
  __esModule: true,
  router: { push: jest.fn(), back: jest.fn(), replace: jest.fn() },
  useLocalSearchParams: () => ({ id: 'wo-1' }),
  useFocusEffect: jest.fn(),
  Link: () => null,
}));

// ---------------------------------------------------------------- P14: the markup state model (pure)
type MarkupEl =
  | { type: 'pen'; points: { x: number; y: number }[]; colour: string }
  | { type: 'arrow'; from: { x: number; y: number }; to: { x: number; y: number }; colour: string }
  | { type: 'label'; text: string; colour: string };
type Markup = {
  add(el: MarkupEl): { ok: true } | { ok: false; reason: string };
  undo(): void;
  elements(): MarkupEl[];
  flatten(base: { width: number; height: number; uri: string }): Record<string, unknown>;
};
type MarkupModule = { createMarkup(): Markup; MarkupColours: readonly string[] };

const markupModule = () => load<MarkupModule>('../media/markup', 'MOB-11');

/** P14: a refusal may be {ok:false} or a throw - either counts, a silent cut never does. */
function refused(m: Markup, el: MarkupEl): boolean {
  try {
    const r = m.add(el);
    return typeof r === 'object' && r !== null && (r as { ok?: boolean }).ok === false;
  } catch {
    return true;
  }
}

describe('MOB-11 P14 markup model: pen, arrow, label<=80, 3 colours, undo, one flattened image', () => {
  test('pen + arrow + label collect; undo removes ONLY the last', () => {
    const { createMarkup, MarkupColours } = markupModule();
    const c = MarkupColours[0];
    const m = createMarkup();
    expect(m.add({ type: 'pen', points: [{ x: 1, y: 1 }, { x: 2, y: 2 }], colour: c })).toEqual({ ok: true });
    expect(m.add({ type: 'arrow', from: { x: 0, y: 0 }, to: { x: 5, y: 5 }, colour: c })).toEqual({ ok: true });
    expect(m.add({ type: 'label', text: 'Crack here', colour: c })).toEqual({ ok: true });
    expect(m.elements()).toHaveLength(3);
    m.undo();
    expect(m.elements()).toHaveLength(2);
    expect(m.elements()[1].type).toBe('arrow');
  });

  test('a label over 80 characters is refused; exactly 3 high-contrast colours exist and others are refused', () => {
    const { createMarkup, MarkupColours } = markupModule();
    expect(MarkupColours).toHaveLength(3);
    const m = createMarkup();
    expect(refused(m, { type: 'label', text: 'x'.repeat(81), colour: MarkupColours[0] })).toBe(true);
    expect(refused(m, { type: 'pen', points: [{ x: 0, y: 0 }], colour: '#bada55' })).toBe(true);
    expect(m.elements()).toHaveLength(0);
  });

  test('flatten answers ONE image descriptor with the markup baked in - never a layer list', () => {
    const { createMarkup, MarkupColours } = markupModule();
    const m = createMarkup();
    m.add({ type: 'arrow', from: { x: 0, y: 0 }, to: { x: 5, y: 5 }, colour: MarkupColours[0] });
    m.add({ type: 'label', text: 'Crack here', colour: MarkupColours[0] });
    const flat = m.flatten({ width: 1600, height: 1200, uri: 'file:///compressed.jpg' });
    expect(Array.isArray(flat)).toBe(false); // one descriptor
    expect(flat['width']).toBe(1600);
    expect(flat['height']).toBe(1200);
  });
});

// ---------------------------------------------------------------- P15: the camera screen's jest layer
type AddPhoto = (o: {
  uploads: UploadQueue;
  countOnRecord: number;
  recordOpId: string;
  raw: { width: number; height: number; bytes: number; uri: string };
  manipulate: (uri: string, plan: { longEdge: number; quality: number }) => Promise<{ uri: string; width: number; height: number }>;
}) => Promise<{ refused: string } | { clientFileId: string }>;

const addPhotoAsync = () => load<{ addPhotoAsync: AddPhoto }>('../app/camera', 'MOB-11').addPhotoAsync;

function world() {
  const sends: Promise<{ kind: 'ok' }>[] = [];
  const uploads = createUploadQueue({
    send: () => { const p = new Promise<{ kind: 'ok' }>(() => undefined); sends.push(p); return p; }, // never settles
    isApplied: () => true,
  });
  return { uploads, sends };
}

describe('MOB-11 P15 camera layer: compression numbers, the 10-photo cap, upload keyed by clientFileId, never blocking', () => {
  test('a 4032x3024 6.2 MB photo is compressed with the P4 plan and enqueued WAITING under a fresh clientFileId (AC1 device half)', async () => {
    const add = addPhotoAsync();
    const { uploads } = world();
    const manipulate = jest.fn(async () => ({ uri: 'file:///compressed.jpg', width: 1600, height: 1200 }));
    const plan = compressionPlan(4032, 3024, 6_200_000);
    expect(plan.longEdge).toBe(1600); // the source is bigger: the plan caps, never upscales
    const result = await add({
      uploads, countOnRecord: 4, recordOpId: 'op-x',
      raw: { width: 4032, height: 3024, bytes: 6_200_000, uri: 'file:///raw.jpg' },
      manipulate,
    });
    expect('clientFileId' in result && result.clientFileId.length > 0).toBe(true);
    expect(manipulate).toHaveBeenCalledWith('file:///raw.jpg',
      expect.objectContaining({ longEdge: 1600, quality: 0.7 }));
    // WIRING: the row is REAL in the R3a upload queue, keyed by that clientFileId, original kept
    const rows = await uploads.all();
    expect(rows).toHaveLength(1);
    expect(rows[0].clientFileId).toBe((result as { clientFileId: string }).clientFileId);
    expect(rows[0].state).toBe('waiting');
    expect(rows[0].originalKept).toBe(true);
  });

  test('the 11th photo on a record is refused with the P4 message and nothing is enqueued', async () => {
    const add = addPhotoAsync();
    const { uploads } = world();
    expect(canAddPhoto(10)).toEqual({ allowed: false, message: 'Up to 10 photos per record' });
    const result = await add({
      uploads, countOnRecord: 10, recordOpId: 'op-x',
      raw: { width: 1000, height: 800, bytes: 300_000, uri: 'file:///raw.jpg' },
      manipulate: jest.fn(async () => ({ uri: 'x', width: 1000, height: 800 })),
    });
    expect(result).toEqual({ refused: 'Up to 10 photos per record' });
    expect(await uploads.all()).toHaveLength(0);
  });

  test('addPhotoAsync resolves while the upload NEVER settles - nothing in the capture path waits on a send (AC2 half)', async () => {
    const add = addPhotoAsync();
    const { uploads } = world();
    const result = await add({ // this await would hang forever if the layer awaited the send
      uploads, countOnRecord: 0, recordOpId: 'op-x',
      raw: { width: 2000, height: 1500, bytes: 2_000_000, uri: 'file:///raw.jpg' },
      manipulate: jest.fn(async () => ({ uri: 'file:///c.jpg', width: 1600, height: 1200 })),
    });
    expect('clientFileId' in result).toBe(true);
    await uploads.tick(); // starts the upload and resolves WITHOUT awaiting it (P5, proven green in R3a)
    const rows = await uploads.all();
    expect(rows[0].state === 'waiting' || rows[0].state === 'uploading').toBe(true);
  });
});
