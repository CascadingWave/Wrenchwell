// Run 8 R4b review fix K8-66 S4, client half (QA Engineer, tests first, RED against 80bec08): a quarantine envelope
// carries the op's AUTHOR - the partition's user id - so the server can record (and replay) the held work as the person
// who did it instead of the device's registering user (verify_80bec08 S4). The server records it only when that user
// has held a session on the device (backend R4bReviewFixTests).
// CONFLICT DISCLOSED (not edited - role rule): intake.test.ts "EXACTLY the seven QuarantineEnvelope members" pins the
// pre-K8-66 shape; with S4 an eighth member `userId` is ruled in. The Developer amends that one assertion (disclosed).
import { load, opIn, type IntakeModule } from '../../testing/r4Contract';

const mockSecretSend = jest.fn();
jest.mock('../secretClient', () => ({ __esModule: true, deviceSecretSendAsync: (...a: unknown[]) => mockSecretSend(...a) }));

const intake = () => load<IntakeModule>('../intake', 'K8-66 S4');
const UB = '0193a1b2-0000-7000-8000-00000000000b';

beforeEach(() => {
  mockSecretSend.mockReset().mockResolvedValue({ kind: 'ok', status: 200, body: { status: 'received', held: 1 } });
});

describe('K8-66 S4: the envelope names its author', () => {
  test('quarantineEnvelope(op, author) carries userId = the partition user; nothing device- or state-shaped', () => {
    const e = intake().quarantineEnvelope(opIn('op-1', 'blocked_auth', { userId: 'me' }), UB);
    expect(e.userId).toBe(UB); // RED at 80bec08: no author member
    expect(e).not.toHaveProperty('deviceId');
    expect(e).not.toHaveProperty('state');
    expect(e.opId).toBe('op-1');
  });

  test('sendToIntakeAsync(ops, {userId}) sends every item with that author', async () => {
    await intake().sendToIntakeAsync([opIn('op-1', 'queued'), opIn('op-2', 'queued')], { userId: UB });
    const items = (mockSecretSend.mock.calls[0][2] as { items: { userId?: string }[] }).items;
    expect(items.map(i => i.userId)).toEqual([UB, UB]);
  });
});
