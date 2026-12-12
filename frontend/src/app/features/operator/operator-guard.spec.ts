import { leaveGuard } from '../../shell/dirty';
import { operatorRoutes } from './operator.routes';

/**
 * UX1 review fix round 1, M1 (Orchestrator 2026-11-01): the operator console's forms are tracked by the unsaved-changes
 * guard (they live in .ww-app main), so every console page carries the same leave guard as the staff app.
 */
describe('operator console leave guard (review M1)', () => {
  it('every operator console child route carries leaveGuard', () => {
    const shell = operatorRoutes.find((r) => r.path === 'operator')!;
    const pages = (shell.children ?? []).filter((r) => !r.redirectTo);
    expect(pages.length).toBeGreaterThan(5);
    for (const r of pages) expect(r.canDeactivate ?? [], `route ${r.path}`).toContain(leaveGuard);
  });
});
