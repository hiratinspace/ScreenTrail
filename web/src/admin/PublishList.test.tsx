import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import { ApiError, type PublishRecordPage } from '../api';
import { fakeApi, published } from '../test/fakeApi';
import { PublishList } from './PublishList';

const cells = (row: HTMLElement) => within(row).getAllByRole('cell').map((cell) => cell.textContent);

describe('PublishList', () => {
  it('shows who published to which ticket, what was sent and what became of it', async () => {
    render(<PublishList api={fakeApi()} />);

    const table = await screen.findByRole('table', { name: 'Publishes' });
    expect(within(table).getAllByRole('columnheader').map((th) => th.textContent)).toEqual([
      'When',
      'Technician',
      'Ticket',
      'Note type',
      'Sent',
      'Minutes',
      'Result',
    ]);
    expect(cells(within(table).getAllByRole('row')[1]!)).toEqual([
      '5 min ago',
      'Tomas Ortiz (TECH-LAPTOP)',
      '48213',
      'Internal',
      'Note, time entry',
      '30',
      'Landed',
    ]);
    expect(screen.queryByRole('button')).toBeNull();
  });

  it('says in words what failed, what is not confirmed, and nothing for minutes that were not sent', async () => {
    const all = ['ticket_note', 'time_entry', 'kb_article'] as const;
    render(
      <PublishList
        api={fakeApi({
          publishes: async () => ({
            publishes: [
              { ...published, destinations: [...all], landed: 1, failed: 2 },
              { ...published, destinations: [...all], landed: 1, failed: 1, unconfirmed: 1 },
              { ...published, noteType: 'discussion', destinations: ['kb_article'], minutes: 0, landed: 0, failed: 1 },
              { ...published, landed: 0, failed: 0, unconfirmed: 2 },
            ],
            next: null,
          }),
        })}
      />,
    );

    const table = await screen.findByRole('table', { name: 'Publishes' });
    const rows = within(table).getAllByRole('row').slice(1).map(cells);
    expect(rows.map((r) => r[6])).toEqual(['1 landed, 2 failed', '1 landed, 1 failed, 1 not confirmed', 'Failed', 'Not confirmed']);
    expect(rows[2]!.slice(3, 6)).toEqual(['Discussion', 'Article', 'None']);
  });

  it('says it is loading, and what will be here when there is nothing yet', async () => {
    let answer: (page: PublishRecordPage) => void = () => undefined;
    render(<PublishList api={fakeApi({ publishes: () => new Promise((resolve) => (answer = resolve)) })} />);

    const section = screen.getByRole('region', { name: 'Publishes' });
    expect(within(section).getByRole('status').textContent).toBe('Loading publishes');
    answer({ publishes: [], next: null });

    expect(await within(section).findByText(/No publishes yet/)).toBeDefined();
    expect(within(section).queryByRole('table')).toBeNull();
    expect(within(section).getByRole('status').textContent).toBe('');
  });

  it('says why the list could not be read, and reads it again when asked', async () => {
    let tries = 0;
    const api = fakeApi({
      publishes: async () => {
        if (++tries === 1) {
          throw new ApiError(0, 'ScreenTrail could not reach the server. Check your connection and try again.');
        }
        return { publishes: [published], next: null };
      },
    });
    render(<PublishList api={api} />);

    expect((await screen.findByRole('alert')).textContent).toContain('could not reach the server');
    expect(screen.queryByText(/No publishes yet/)).toBeNull();
    fireEvent.click(screen.getByRole('button', { name: 'Try again' }));

    expect(await screen.findByRole('table', { name: 'Publishes' })).toBeDefined();
    expect(screen.queryByRole('alert')).toBeNull();
  });

  it('adds the page before, says how many show, and stops at the last', async () => {
    const api = fakeApi({
      publishes: async (before) =>
        before === undefined
          ? { publishes: [published], next: '638-abc' }
          : { publishes: [{ ...published, ticketId: '40001' }], next: null },
    });
    render(<PublishList api={api} />);

    fireEvent.click(await screen.findByRole('button', { name: 'Show older' }));

    await waitFor(() => expect(screen.getAllByRole('row')).toHaveLength(3));
    expect(api.publishes).toHaveBeenLastCalledWith('638-abc');
    expect(screen.getByRole('status').textContent).toBe('2 publishes shown');
    expect(screen.queryByRole('button', { name: 'Show older' })).toBeNull();
    // The button the keyboard was on has gone, so the keyboard goes to the list.
    expect(document.activeElement).toBe(screen.getByRole('heading', { name: 'Publishes' }));
  });

  it('keeps what it shows when an older page fails, and asks for that page again', async () => {
    let older = 0;
    const api = fakeApi({
      publishes: async (before) => {
        if (before === undefined) {
          return { publishes: [published], next: '638-abc' };
        }
        if (++older === 1) {
          throw new ApiError(500, 'The server answered 500. Try again.');
        }
        return { publishes: [{ ...published, ticketId: '40001' }], next: null };
      },
    });
    render(<PublishList api={api} />);

    fireEvent.click(await screen.findByRole('button', { name: 'Show older' }));
    expect(await screen.findByRole('alert')).toBeDefined();
    expect(screen.getAllByRole('row')).toHaveLength(2);
    fireEvent.click(screen.getByRole('button', { name: 'Show older' }));

    await waitFor(() => expect(screen.getAllByRole('row')).toHaveLength(3));
    expect(screen.queryByRole('alert')).toBeNull();
  });
});
