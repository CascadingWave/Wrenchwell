import { planningScheduleRoute } from './schedule-route';

/**
 * Run 4 Gate 4 self-review CR-6: the client sends the schedule step to planning on the SAME field the server refuses on (G4-C1:
 * WorkOrderService refuses the Run 3 schedule when the order has a PM cycle, pmCycleId). An order that names a PM but no cycle
 * (a PM follow-up order) keeps the Run 3 dialog, which the server accepts.
 */
describe('CR-6 Schedule button keys on the PM cycle, as the server does', () => {
  it('sends an order with a PM cycle to the Schedule to... screen', () => {
    expect(planningScheduleRoute({ id: 'wo-1', pmScheduleId: 'pm-9', pmCycleId: 'cy-1' }, 'schedule')).toEqual(['/scheduling/schedule', 'wo-1']);
  });

  it('keeps the Run 3 dialog for a PM follow-up order without a cycle', () => {
    expect(planningScheduleRoute({ id: 'wo-2', pmScheduleId: 'pm-9', pmCycleId: null }, 'schedule')).toBeNull();
  });
});
