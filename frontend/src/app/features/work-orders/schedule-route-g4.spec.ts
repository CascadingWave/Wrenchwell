import { USE_PLANNING_CODE, USE_PLANNING_FALLBACK, planningScheduleRoute, usePlanningText } from './schedule-route';

/**
 * Run 4 Gate 4 G4-C1 (frontend half; fix builder, new spec file). The Run 3 Schedule button of the work order detail:
 *   planningScheduleRoute(view, code) -> ['/scheduling/schedule', id] for the schedule step of an order with a PM cycle (pmCycleId; CR-6 disclosed edit, was pmScheduleId),
 *     null otherwise (the Run 3 dialog and POST /work-orders/{id}/transitions stay for a plain order).
 *   usePlanningText(detail) -> the server's 409 schedule_use_planning message as given (a freeze-rule site), else a fallback; never empty.
 */
describe('G4-C1 Run 3 Schedule button routes PM orders to planning', () => {
  it('sends the schedule step of a PM order to the Schedule to... screen', () => {
    expect(planningScheduleRoute({ id: 'wo-1', pmScheduleId: 'pm-9', pmCycleId: 'cy-9' }, 'schedule')).toEqual(['/scheduling/schedule', 'wo-1']);
  });

  it('keeps the Run 3 transition for a plain order and for every other step', () => {
    expect(planningScheduleRoute({ id: 'wo-2', pmScheduleId: null }, 'schedule')).toBeNull();
    expect(planningScheduleRoute({ id: 'wo-3' }, 'schedule')).toBeNull();
    expect(planningScheduleRoute({ id: 'wo-1', pmScheduleId: 'pm-9', pmCycleId: 'cy-9' }, 'unschedule')).toBeNull();
    expect(planningScheduleRoute({ id: 'wo-1', pmScheduleId: 'pm-9', pmCycleId: 'cy-9' }, 'hold')).toBeNull();
    expect(planningScheduleRoute(null, 'schedule')).toBeNull();
  });

  it('shows the server decision for a freeze-rule site in the server words', () => {
    expect(USE_PLANNING_CODE).toBe('schedule_use_planning');
    const server = 'This site has a frozen week: schedule it through planning (POST /scheduling/work-orders/abc/schedule).';
    expect(usePlanningText(server)).toBe(server);
    expect(usePlanningText('  ')).toBe(USE_PLANNING_FALLBACK);
    expect(usePlanningText(null)).toBe(USE_PLANNING_FALLBACK);
    expect(usePlanningText(undefined).length).toBeGreaterThan(0);
  });
});
