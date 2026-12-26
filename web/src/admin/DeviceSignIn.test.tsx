import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import type { Device, Technicians } from '../api';
import { fakeApi, technicians } from '../test/fakeApi';
import { TechniciansPage } from './TechniciansPage';

const threeDaysAgo = new Date(Date.now() - 3 * 86_400_000).toISOString();
const base = technicians.technicians[0]!.devices[0]!;
const codes = /technician_off|token_reused|\bidle\b|token/i;

/** The list with these PCs, all Tomas Ortiz's. */
function withDevices(...devices: Partial<Device>[]): Technicians {
  return {
    ...technicians,
    technicians: [{ ...technicians.technicians[0]!, devices: devices.map((d, i) => ({ ...base, id: `d-${i}`, name: `PC-${i}`, ...d })) }],
  };
}

async function rowOf(name: string): Promise<HTMLElement> {
  return (await screen.findByText(name)).closest('tr')!;
}

async function showOne(device: Partial<Device>): Promise<HTMLElement> {
  render(<TechniciansPage api={fakeApi({ technicians: async () => withDevices(device) })} />);
  return rowOf('PC-0');
}

afterEach(() => vi.useRealTimers());

describe('what the Technicians page says about a PC and its sign-in (ST-191)', () => {
  it('shows the version last seen', async () => {
    const row = await showOne({ clientVersion: '0.1.1700', needsUpdate: false });
    expect(within(row).getByText('ScreenTrail 0.1.1700')).toBeDefined();
    expect(row.textContent).not.toContain('Needs an update');
  });

  it('says a version is not reported yet, and says nothing of it for a PC that is signed out', async () => {
    render(
      <TechniciansPage
        api={fakeApi({ technicians: async () => withDevices({ clientVersion: null }, { clientVersion: null, revokedAt: threeDaysAgo, revokedReason: null }) })}
      />,
    );
    expect((await rowOf('PC-0')).textContent).toContain('Version not reported yet');
    expect((await rowOf('PC-1')).textContent).not.toContain('not reported');
  });

  it('says a PC needs an update only when the server says so', async () => {
    const row = await showOne({ clientVersion: '0.1.1600', needsUpdate: true });
    expect(row.textContent).toContain('Needs an update: this server does not accept the version last seen.');
  });

  it.each([
    ['owner', 'Revoked by the owner.'],
    ['technician_off', 'Revoked when its technician was switched off.'],
    ['idle', 'Signed out because it had not connected for a long time.'],
    ['token_reused', 'Signed out because an older sign-in was used.'],
  ])('says in plain words why a PC was signed out (%s)', async (revokedReason, words) => {
    const row = await showOne({ revokedAt: threeDaysAgo, revokedReason });
    expect(within(row).getByText('Revoked')).toBeDefined();
    expect(row.textContent).toContain(words);
    expect(row.textContent).not.toMatch(codes);
  });

  it.each([null, undefined, 'a_later_code', 'constructor'])('gives no reason when it has none it knows (%s)', async (revokedReason) => {
    const row = await showOne({ revokedAt: threeDaysAgo, revokedReason, clientVersion: '0.1.1700' });
    expect(within(row).getByText('Revoked').closest('td')!.textContent).toBe('Revoked');
  });

  it('says when an older sign-in was used on a PC that still works, what it can be and what to do', async () => {
    const row = await showOne({ tokenReuseSeenAt: threeDaysAgo });

    expect(within(row).getByText('Active')).toBeDefined();
    const note = within(row).getByRole('group');
    expect(note.hasAttribute('open')).toBe(false);
    expect(note.querySelector('summary')!.textContent).toBe('An older sign-in was used 3 days ago (PC-0)');
    expect(note.textContent).toContain('restored from a backup');
    expect(note.textContent).toContain('virtual machine snapshot');
    expect(note.textContent).toContain('a copy of it');
    expect(note.textContent).toContain('there is nothing to do');
    expect(note.textContent).toContain('choose Revoke');
    expect(row.textContent).not.toMatch(codes);
    expect(screen.queryByRole('alert')).toBeNull();
  });

  it('on a PC signed out for it, says so once and does not offer Revoke', async () => {
    const row = await showOne({ revokedAt: threeDaysAgo, revokedReason: 'token_reused', tokenReuseSeenAt: threeDaysAgo });
    const note = within(row).getByRole('group');
    expect(note.querySelector('summary')!.textContent).toBe('Signed out because an older sign-in was used 3 days ago (PC-0)');
    expect(row.textContent!.match(/older sign-in was used/g)).toHaveLength(1);
    expect(note.textContent).toContain('This PC is signed out, and so is any copy of it.');
    expect(note.textContent).not.toContain('choose Revoke');
  });

  it('keeps the earlier record on a PC the owner revoked, beside the reason', async () => {
    const row = await showOne({ revokedAt: threeDaysAgo, revokedReason: 'owner', tokenReuseSeenAt: threeDaysAgo });
    expect(row.textContent).toContain('Revoked by the owner.');
    expect(within(row).getByRole('group').querySelector('summary')!.textContent).toBe('An older sign-in was used 3 days ago (PC-0)');
  });

  it('shows no version, reason or note against an API that does not send them', async () => {
    const row = await showOne({});
    expect(row.textContent).not.toMatch(/version|sign-in|update/i);
    expect(within(row).getByText('Active')).toBeDefined();
  });

  it('keeps an opened explanation open when the list is read again, on that PC alone, among many', async () => {
    vi.useFakeTimers();
    const many = withDevices(...Array.from({ length: 200 }, (_, i) => ({ clientVersion: '0.1.1700', tokenReuseSeenAt: i % 50 === 0 ? threeDaysAgo : null })));
    const api = fakeApi({ technicians: async () => structuredClone(many) });
    render(<TechniciansPage api={api} />);
    await act(() => vi.advanceTimersByTimeAsync(0));

    const notes = () => [...document.querySelectorAll('details')];
    expect(notes()).toHaveLength(4);
    notes()[1]!.open = true;
    await act(() => vi.advanceTimersByTimeAsync(15_000));

    expect(api.technicians).toHaveBeenCalledTimes(2);
    expect(notes().map((n) => n.open)).toEqual([false, true, false, false]);
  });
});

describe('the Technicians page before and without a list', () => {
  it('says it is loading, then that the list could not be read, then shows it', async () => {
    const api = fakeApi();
    api.technicians.mockRejectedValueOnce(new Error('The server answered 500. Try again.'));
    render(<TechniciansPage api={api} />);
    expect(screen.getByText('Loading devices')).toBeDefined();

    expect((await screen.findByRole('alert')).textContent).toBe('The server answered 500. Try again.');
    expect(screen.queryByText(/^Loading/)).toBeNull();
    expect(screen.getByText('The list could not be read. Choose Refresh to try again.')).toBeDefined();

    fireEvent.click(screen.getByRole('button', { name: 'Refresh' }));
    expect(await screen.findByText('TECH-LAPTOP')).toBeDefined();
    await waitFor(() => expect(screen.queryByRole('alert')).toBeNull());
  });
});
