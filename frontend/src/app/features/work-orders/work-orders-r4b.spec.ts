import { ApiError } from '../../core/api';
import { tec } from '../../core/strings/technician';
import { SIG_FORM_KEYS, WOM_FORM_KEYS } from './form-keys';
import { gateLines, permitCurrent, photoAllowed, refusedMissing, secretBody, sigFields, softOnly, stepSigner } from './models-r4b';

/**
 * Run 3 R4b frontend helpers (contract F62-F66): the photo type check (JPEG/PNG only), the signature dialog's fields per
 * policy and how its one secret field is sent, the start gate's refusal lines and when a reason may pass it, permit
 * currency, the step's signer, and the new form keys.
 */
describe('R4b photos (F66, note 5)', () => {
  it('takes JPEG and PNG and refuses HEIC and WebP with the spec message', () => {
    expect(photoAllowed({ name: 'seal.jpg', type: 'image/jpeg' })).toBe(true);
    expect(photoAllowed({ name: 'seal.png', type: 'image/png' })).toBe(true);
    expect(photoAllowed({ name: 'IMG_0412.heic', type: 'image/heic' })).toBe(false);
    expect(photoAllowed({ name: 'x.webp', type: 'image/webp' })).toBe(false);
    expect(photoAllowed({ name: 'IMG.HEIC', type: '' })).toBe(false);
    expect(photoAllowed({ name: 'IMG.JPEG', type: '' })).toBe(true);
    expect(tec.steps.photoMessage).toBe('Photos must be JPEG or PNG. Set the phone camera to Most Compatible.');
  });
});

describe('R4b signature dialog (D9, F63)', () => {
  it('asks only what the policy requires', () => {
    expect(sigFields({ requires: [] })).toBe('confirm');
    expect(sigFields(null)).toBe('confirm');
    expect(sigFields({ requires: ['credential'] })).toBe('secret');
    expect(sigFields({ requires: ['credential', 'pin'] })).toBe('secret');
    expect(sigFields({ requires: ['credential', 'second_factor'] })).toBe('full');
  });

  it('sends digits as the PIN and anything else as the password; part11 never sends a PIN', () => {
    expect(secretBody('2580', 'simple')).toEqual({ credential: null, pin: '2580' });
    expect(secretBody('Correct-Horse-1!', 'simple')).toEqual({ credential: 'Correct-Horse-1!', pin: null });
    expect(secretBody('2580', 'part11')).toEqual({ credential: '2580', pin: null });
  });

  it('shows the signer from the step or from the signature just made', () => {
    const st = { id: 's', sequence: 1, stepType: 'signature', label: 'L', required: true, result: 'done', rowVersion: 1 };
    expect(stepSigner(st)).toBeNull();
    expect(stepSigner({ ...st, signature: { signerName: 'Toni Tech', signedAt: null } })?.name).toBe('Toni Tech');
    expect(stepSigner(st, { id: 'g', signerName: 'Toni Tech', signedAt: '2026-11-03T10:00:00Z' })?.at).toBe('2026-11-03T10:00:00Z');
  });

  it('keeps its own key apart from the work order keys', () => {
    expect(SIG_FORM_KEYS).toEqual(['sig-dialog']);
    expect(WOM_FORM_KEYS).not.toContain('sig-dialog');
    for (const k of ['wom-my-work-filter', 'wom-start-gate', 'wom-execute-step', 'wom-execute-hold', 'wom-safety-items', 'wom-permit', 'wom-permit-cancel']) expect(WOM_FORM_KEYS).toContain(k);
    expect(new Set(WOM_FORM_KEYS).size).toBe(WOM_FORM_KEYS.length);
  });
});

describe('R4b start gate (WOM-27, F65)', () => {
  it('names the permit and the acknowledgement in the refusal lines', () => {
    const lines = gateLines([
      { kind: 'permit', name: 'Hot work permit', hard: true, message: 'No current permit.' },
      { kind: 'safety_ack', hard: true, message: null },
    ]);
    expect(lines[0]).toContain('Hot work permit');
    expect(lines[1]).toMatch(/read/i);
  });

  it('offers a reason only when every missing item is soft and none is the acknowledgement', () => {
    expect(softOnly([{ kind: 'permit', hard: false }])).toBe(true);
    expect(softOnly([{ kind: 'permit', hard: false }, { kind: 'permit', hard: true }])).toBe(false);
    expect(softOnly([{ kind: 'acknowledgement', hard: false }])).toBe(false);
    expect(softOnly([])).toBe(false);
  });

  it('reads the missing list of a 409 wo_gate_blocked, else its detail', () => {
    const body = { status: 409, title: 'Blocked', detail: 'Start refused', code: 'wo_gate_blocked', missing: [{ kind: 'permit', name: 'P', hard: true, message: 'm' }] };
    expect(refusedMissing(new ApiError(409, body as never, body))).toHaveLength(1);
    const bare = { status: 409, title: 'Blocked', detail: 'Start refused' };
    expect(refusedMissing(new ApiError(409, bare as never, bare))).toEqual([{ message: 'Start refused' }]);
  });

  it('treats a permit as current only while its status is current and it has not expired', () => {
    const now = Date.parse('2026-11-03T10:00:00Z');
    expect(permitCurrent({ id: 'p', permitTemplateId: 't', status: 'current', expiresAt: '2026-11-03T18:00:00Z' }, now)).toBe(true);
    expect(permitCurrent({ id: 'p', permitTemplateId: 't', status: 'current', expiresAt: '2026-11-03T09:00:00Z' }, now)).toBe(false);
    expect(permitCurrent({ id: 'p', permitTemplateId: 't', status: 'cancelled', expiresAt: '2026-11-03T18:00:00Z' }, now)).toBe(false);
  });
});
