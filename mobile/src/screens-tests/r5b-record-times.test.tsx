// Run 8 R5b MOB-10-AC4 (QA Engineer, tests first, RED): a regulated record entered offline at 10:15 and received at
// 16:40 reads "Time of record 16:40 (server)" and "Occurred 10:15 as entered by <user>" - in the SITE time zone,
// recorded-at being the server's time of record. A record not yet received never shows the device clock as the server
// time. Pins: r5bContract B3. Sample site: Northgate Plant, America/Chicago (the mockups' zone).
import { render, screen } from '@testing-library/react-native';
import type { ComponentType } from 'react';
import { load, type RecordTimesProps } from '../testing/r5bContract';

const recordTimes = () => load<{ RecordTimes: ComponentType<RecordTimesProps> }>('../ui/RecordTimes', 'MOB-10-AC4').RecordTimes;

// 2026-11-12 is CST (UTC-6): 16:15Z = 10:15 Chicago; 22:40Z = 16:40 Chicago
const Occurred = '2026-11-12T16:15:00.000Z';
const Received = '2026-11-12T22:40:00.000Z';

describe('MOB-10-AC4: the regulated record shows the server time of record and the as-entered time', () => {
  test('received 16:40, entered 10:15 by Tess Technician (America/Chicago)', async () => {
    const R = recordTimes(); // RED today: nothing renders "Time of record" or "as entered by"
    await render(<R recordedAt={Received} occurredAt={Occurred} enteredBy="Tess Technician" timeZone="America/Chicago" />);
    expect(screen.getByText('Time of record 16:40 (server)')).toBeTruthy();
    expect(screen.getByText('Occurred 10:15 as entered by Tess Technician')).toBeTruthy();
  });

  test('the SITE time zone governs, not the device zone', async () => {
    const R = recordTimes();
    await render(<R recordedAt={Received} occurredAt={Occurred} enteredBy="Tess Technician" timeZone="Europe/London" />);
    expect(screen.getByText('Time of record 22:40 (server)')).toBeTruthy();
    expect(screen.getByText('Occurred 16:15 as entered by Tess Technician')).toBeTruthy();
  });

  test('negative: not yet received - no "Time of record" line and nothing labelled "(server)"', async () => {
    const R = recordTimes();
    await render(<R recordedAt={null} occurredAt={Occurred} enteredBy="Tess Technician" timeZone="America/Chicago" />);
    expect(screen.queryByText(/Time of record/)).toBeNull();
    expect(screen.queryByText(/\(server\)/)).toBeNull();
    expect(screen.getByText('Occurred 10:15 as entered by Tess Technician')).toBeTruthy();
  });
});
