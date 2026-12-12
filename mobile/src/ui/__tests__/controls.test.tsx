// Run 8 R3a MOB-15 usability baseline enforced by the shared components (QA Engineer, tests first, RED until
// src/ui/controls exists). Contract P9 in src/testing/r3Contract.ts. R8-38: ONE shared component set enforces the
// targets so screens cannot drift; WCAG is NOT a target (P3) - these are build-quality checks.
// Red reason today: "not implemented: ../controls arrives in R3 (MOB-15)".
import { render, screen } from '@testing-library/react-native';
import { StyleSheet } from 'react-native';
import type { ComponentType } from 'react';
import { load } from '../../testing/r3Contract';

type Controls = {
  Button: ComponentType<{ title: string; onPress?: () => void; variant?: 'primary' | 'secondary' }>;
  ListRow: ComponentType<{ title: string; status?: { label: string; icon?: string }; onPress?: () => void }>;
};

const C = () => load<Controls>('../ui/controls', 'MOB-15');

const flat = (style: unknown) => (StyleSheet.flatten(style as never) ?? {}) as Record<string, number | string | undefined>;

describe('MOB-15-AC1 targets enforced by the shared components', () => {
  test('a primary Button reports at least 48x48 through minHeight/minWidth and 16+ text', async () => {
    const { Button } = C();
    await render(<Button title="Start work" variant="primary" onPress={() => undefined} />);
    const btn = screen.getByTestId('ww-button');
    const s = flat(btn.props.style);
    expect(Number(s.minHeight ?? s.height ?? 0)).toBeGreaterThanOrEqual(48);
    expect(Number(s.minWidth ?? s.width ?? 0)).toBeGreaterThanOrEqual(48);
    const text = screen.getByText('Start work');
    expect(Number(flat(text.props.style).fontSize ?? 0)).toBeGreaterThanOrEqual(16);
  });

  test('button text survives 200 percent font scaling: scaling is never disabled and the label is never clamped to one line without room', async () => {
    const { Button } = C();
    await render(<Button title="Start work" variant="primary" onPress={() => undefined} />);
    const text = screen.getByText('Start work');
    expect(text.props.allowFontScaling).not.toBe(false); // the system setting must reach the label
    const s = flat(screen.getByTestId('ww-button').props.style);
    expect(s.height).toBeUndefined(); // minHeight grows with the text; a FIXED height clips at 200 percent
  });

  test('a ListRow is at least 48 high', async () => {
    const { ListRow } = C();
    await render(<ListRow title="Replace seal on transfer pump 2" onPress={() => undefined} />);
    const row = screen.getByTestId('ww-list-row');
    const s = flat(row.props.style);
    expect(Number(s.minHeight ?? s.height ?? 0)).toBeGreaterThanOrEqual(48);
  });
});

describe('MOB-15-AC3 status never by colour alone', () => {
  test('a Rejected and a Waiting row each render the status WORD as text', async () => {
    const { ListRow } = C();
    await render(
      <>
        <ListRow title="Pump job" status={{ label: 'Rejected', icon: '!' }} />
        <ListRow title="Valve job" status={{ label: 'Waiting' }} />
      </>,
    );
    expect(screen.getByText('Rejected')).toBeTruthy(); // greyscale still reads
    expect(screen.getByText('Waiting')).toBeTruthy();
  });
});
