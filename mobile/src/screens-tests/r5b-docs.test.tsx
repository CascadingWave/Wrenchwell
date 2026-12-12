// Run 8 R5b MOB-06-AC2 (QA Engineer, tests first, RED): missing is missing. A work order's attached manual that was
// NOT downloaded opens to "Not downloaded: connect to load this document" WITH the file name - never an empty page;
// a downloaded one opens. The work order lists its documents with the mockup's row state (scr-mob-wo-detail
// "Document missing offline"). REAL MemoryStore world (r3bWorld). Pins: r5bContract B1.
import { render, screen, userEvent } from '@testing-library/react-native';
import type { ComponentType } from 'react';
import { DocMissingText, DocRowMissingText, DocViewerId, load, type DocMeta } from '../testing/r5bContract';
import { createWorldAsync, wo, type World } from './r3bWorld';
import type { StoredRecord } from '../store/types';

jest.mock('expo-secure-store', () => ({
  __esModule: true,
  WHEN_UNLOCKED_THIS_DEVICE_ONLY: 'WHEN_UNLOCKED_THIS_DEVICE_ONLY',
  getItemAsync: jest.fn(async () => null),
  setItemAsync: jest.fn(async () => undefined),
  deleteItemAsync: jest.fn(async () => undefined),
}));

const mockPush = jest.fn();
let mockParams: Record<string, string> = { id: 'wo-1' };
jest.mock('expo-router', () => ({
  __esModule: true,
  router: { push: (...a: unknown[]) => mockPush(...a), back: jest.fn(), replace: jest.fn() },
  useLocalSearchParams: () => mockParams,
  useFocusEffect: jest.fn(),
  Link: () => null,
}));

let mockWorld: World;
jest.mock('../sync/runtime', () => ({
  __esModule: true,
  syncWorldAsync: async () => mockWorld,
}));

const viewer = () => load<{ default: ComponentType }>('../app/wo/[id]/doc/[docId]', 'MOB-06-AC2').default;
const detail = () => load<{ default: ComponentType }>('../app/wo/[id]', 'MOB-06-AC2').default;

const Manual: DocMeta = { id: 'doc-1', name: 'Pump manual P2-SM.pdf', offline: true };
const Sds: DocMeta = { id: 'doc-2', name: 'SDS bearing grease.pdf', offline: true };

function file(d: DocMeta): StoredRecord {
  return { collection: 'document', id: d.id, value: { name: d.name, mime: 'application/pdf', localUri: `file:///docs/${d.id}.pdf` }, updatedAt: '2026-11-12T06:58:00.000Z' };
}

beforeEach(() => {
  mockPush.mockClear();
  mockParams = { id: 'wo-1' };
});

describe('MOB-06-AC2: the document viewer says when a document is not on the device', () => {
  test('a manual that was NOT downloaded reads the AC text with its file name - not an empty page', async () => {
    mockWorld = await createWorldAsync([wo('wo-1', { documents: [Manual, Sds] }), file(Sds)]);
    mockParams = { id: 'wo-1', docId: Manual.id };
    const V = viewer(); // RED today: no document viewer route exists
    await render(<V />);
    expect(await screen.findByText(new RegExp(DocMissingText))).toBeTruthy();
    expect(screen.getByText(new RegExp(Manual.name.replace(/[.]/g, '\\.')))).toBeTruthy();
    expect(screen.queryByTestId(DocViewerId)).toBeNull();
  });

  test('a document with NO local record at all is still shown as missing (never blank)', async () => {
    mockWorld = await createWorldAsync([wo('wo-1', { documents: [Manual] })]);
    mockParams = { id: 'wo-1', docId: Manual.id };
    const V = viewer();
    await render(<V />);
    expect(await screen.findByText(new RegExp(DocMissingText))).toBeTruthy();
  });

  test('control: a downloaded document opens in the viewer with its name and no missing text', async () => {
    mockWorld = await createWorldAsync([wo('wo-1', { documents: [Manual, Sds] }), file(Sds)]);
    mockParams = { id: 'wo-1', docId: Sds.id };
    const V = viewer();
    await render(<V />);
    expect(await screen.findByTestId(DocViewerId)).toBeTruthy();
    expect(screen.getAllByText(new RegExp(Sds.name.replace(/[.]/g, '\\.'))).length).toBeGreaterThan(0);
    expect(screen.queryByText(new RegExp(DocMissingText))).toBeNull();
  });
});

describe('MOB-06-AC2 (work order): the Documents section shows which files are missing and opens the viewer', () => {
  test('the missing document row reads the mockup text; pressing it opens /wo/<id>/doc/<docId>', async () => {
    mockWorld = await createWorldAsync([wo('wo-1', { documents: [Manual, Sds] }), file(Sds)]);
    const D = detail();
    await render(<D />);
    expect(await screen.findByText('Documents')).toBeTruthy(); // RED today: wo/[id] has no Documents section
    expect(screen.getByText(Manual.name)).toBeTruthy();
    expect(screen.getAllByText(DocRowMissingText)).toHaveLength(1); // only the manual is missing
    const user = userEvent.setup();
    await user.press(screen.getByText(Manual.name));
    expect(mockPush).toHaveBeenCalledWith(`/wo/wo-1/doc/${Manual.id}`);
  });
});
