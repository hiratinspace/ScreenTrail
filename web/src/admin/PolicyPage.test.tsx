import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import { defaults, fakeApi } from '../test/fakeApi';
import { PolicyPage } from './PolicyPage';

describe('PolicyPage', () => {
  it('saves every field of the policy, the locked ones included', async () => {
    const api = fakeApi();
    render(<PolicyPage api={api} />);

    fireEvent.change(await screen.findByLabelText('Keep raw session data for (days)'), { target: { value: '3' } });
    fireEvent.click(screen.getByLabelText(/^Local-only:/));
    fireEvent.click(screen.getByLabelText('Lock this setting so technicians cannot change it'));
    fireEvent.change(screen.getByLabelText('Update channel'), { target: { value: 'pilot' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save policy' }));

    await waitFor(() => expect(api.setPolicy).toHaveBeenCalledOnce());
    expect(api.setPolicy).toHaveBeenCalledWith({
      retentionDays: 3,
      localOnly: true,
      localOnlyLocked: true,
      captureAllWindows: false,
      confirmAllWindows: false,
      updateChannel: 'pilot',
      updateChannelLocked: false,
      updateCheckHours: 24,
      updateChecksUnderLocalOnly: false,
      timeIncrementMinutes: 15,
      timeMinimumMinutes: 15,
      sendHoldSeconds: 30,
      redactSsnRequired: true,
      redactCardsRequired: true,
      redactApiKeysRequired: true,
      redactPasswordsRequired: true,
      redactEmailsRequired: false,
      reviewBeforeDrafting: false,
    });
    expect(await screen.findByText(/Policy saved as version p20261031120000000/)).toBeDefined();
  });

  it('does not save every-window capture until it is confirmed (INV-5)', async () => {
    const api = fakeApi();
    render(<PolicyPage api={api} />);

    fireEvent.click(await screen.findByLabelText('Every window during a session'));
    fireEvent.click(screen.getByRole('button', { name: 'Save policy' }));

    expect(api.setPolicy).not.toHaveBeenCalled();
    expect(screen.getByRole('alert').textContent).toContain('Fix the fields marked below');

    fireEvent.click(screen.getByLabelText(/I understand that every window/));
    fireEvent.click(screen.getByRole('button', { name: 'Save policy' }));

    await waitFor(() => expect(api.setPolicy).toHaveBeenCalledOnce());
    expect(api.setPolicy.mock.calls[0]![0]).toMatchObject({ captureAllWindows: true, confirmAllWindows: true });
  });

  it('does not ask again for a confirmation already given', async () => {
    const api = fakeApi({ policy: async () => ({ ...defaults, version: 'p1', captureAllWindows: true }) });
    render(<PolicyPage api={api} />);

    expect((await screen.findByLabelText('Every window during a session')) as HTMLInputElement).toHaveProperty('checked', true);
    expect(screen.queryByLabelText(/I understand that every window/)).toBeNull();
  });

  it('refuses a retention outside 1 to 365 days beside the field', async () => {
    const api = fakeApi();
    render(<PolicyPage api={api} />);

    const retention = await screen.findByLabelText('Keep raw session data for (days)');
    fireEvent.change(retention, { target: { value: '400' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save policy' }));

    expect(retention.getAttribute('aria-invalid')).toBe('true');
    expect(screen.getByText('Enter a whole number of days from 1 to 365.')).toBeDefined();
    expect(api.setPolicy).not.toHaveBeenCalled();
  });

  it('saves how time entries are rounded, with an example that follows the numbers', async () => {
    const api = fakeApi();
    render(<PolicyPage api={api} />);

    const step = await screen.findByLabelText('Round time entries up to a multiple of (minutes)');
    const shortest = screen.getByLabelText('Shortest time entry (minutes)');
    const example = screen.getByText('A 7-minute session is entered as 15 minutes, and a 40-minute session as 45 minutes.');
    expect(example.getAttribute('aria-live')).toBe('polite');

    fireEvent.change(step, { target: { value: '6' } });
    fireEvent.change(shortest, { target: { value: '0' } });
    expect(example.textContent).toBe('A 7-minute session is entered as 12 minutes, and a 40-minute session as 42 minutes.');

    fireEvent.click(screen.getByRole('button', { name: 'Save policy' }));
    await waitFor(() => expect(api.setPolicy).toHaveBeenCalledOnce());
    expect(api.setPolicy.mock.calls[0]![0]).toMatchObject({ timeIncrementMinutes: 6, timeMinimumMinutes: 0 });
  });

  it('shows and keeps the rounding already set when another setting is saved', async () => {
    const api = fakeApi({ policy: async () => ({ ...defaults, version: 'p1', timeIncrementMinutes: 6, timeMinimumMinutes: 12 }) });
    render(<PolicyPage api={api} />);

    expect(await screen.findByLabelText('Round time entries up to a multiple of (minutes)')).toHaveProperty('value', '6');
    expect(screen.getByLabelText('Shortest time entry (minutes)')).toHaveProperty('value', '12');
    fireEvent.change(screen.getByLabelText('Keep raw session data for (days)'), { target: { value: '3' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save policy' }));

    await waitFor(() => expect(api.setPolicy).toHaveBeenCalledOnce());
    expect(api.setPolicy.mock.calls[0]![0]).toMatchObject({ retentionDays: 3, timeIncrementMinutes: 6, timeMinimumMinutes: 12 });
  });

  it('refuses a rounding step outside 1 to 60 beside the field, and gives no example of it', async () => {
    const api = fakeApi();
    render(<PolicyPage api={api} />);

    const step = await screen.findByLabelText('Round time entries up to a multiple of (minutes)');
    fireEvent.change(step, { target: { value: '0' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save policy' }));

    expect(step.getAttribute('aria-invalid')).toBe('true');
    expect(screen.getByText('Enter a whole number of minutes from 1 to 60.').id).toBe(step.getAttribute('aria-describedby'));
    expect(screen.getByLabelText('Shortest time entry (minutes)').getAttribute('aria-invalid')).toBe('false');
    expect(screen.queryByText(/A 7-minute session/)).toBeNull();
    expect(api.setPolicy).not.toHaveBeenCalled();
  });

  it('says which shortest entries fit when the step no longer does', async () => {
    const api = fakeApi();
    render(<PolicyPage api={api} />);

    fireEvent.change(await screen.findByLabelText('Round time entries up to a multiple of (minutes)'), { target: { value: '6' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save policy' }));

    const shortest = screen.getByLabelText('Shortest time entry (minutes)');
    expect(shortest.getAttribute('aria-invalid')).toBe('true');
    expect(screen.getByText('Enter 0, 12 or 18: entries are rounded up to a multiple of 6 minutes.').id).toBe(shortest.getAttribute('aria-describedby'));
    expect(api.setPolicy).not.toHaveBeenCalled();
  });

  it('shows and saves the shortest wait before sending, and keeps it when another setting is saved', async () => {
    const api = fakeApi({ policy: async () => ({ ...defaults, version: 'p1', sendHoldSeconds: 90 }) });
    render(<PolicyPage api={api} />);

    const wait = await screen.findByLabelText('Shortest wait before a session is sent for drafting (seconds)');
    expect(wait).toHaveProperty('value', '90');
    fireEvent.change(screen.getByLabelText('Keep raw session data for (days)'), { target: { value: '3' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save policy' }));
    await waitFor(() => expect(api.setPolicy).toHaveBeenCalledOnce());
    expect(api.setPolicy.mock.calls[0]![0]).toMatchObject({ retentionDays: 3, sendHoldSeconds: 90 });

    await screen.findByText(/Policy saved as version/);
    fireEvent.change(wait, { target: { value: '0' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save policy' }));
    await waitFor(() => expect(api.setPolicy).toHaveBeenCalledTimes(2));
    expect(api.setPolicy.mock.calls[1]![0]).toMatchObject({ sendHoldSeconds: 0 });
  });

  it('says the shortest wait is not in force until a policy is saved', async () => {
    render(<PolicyPage api={fakeApi()} />);
    const note = "This applies once the policy is saved. Until then each technician's own wait applies.";
    expect(await screen.findByText(note)).toBeDefined();

    fireEvent.click(screen.getByRole('button', { name: 'Save policy' }));
    await waitFor(() => expect(screen.queryByText(note)).toBeNull());
  });

  it.each(['-1', '121', '7.5', ''])('refuses a shortest wait of "%s" beside the field', async (value) => {
    const api = fakeApi();
    render(<PolicyPage api={api} />);

    const wait = await screen.findByLabelText('Shortest wait before a session is sent for drafting (seconds)');
    fireEvent.change(wait, { target: { value } });
    fireEvent.click(screen.getByRole('button', { name: 'Save policy' }));

    expect(wait.getAttribute('aria-invalid')).toBe('true');
    expect(screen.getByText('Enter a whole number of seconds from 0 to 120.').id).toBe(wait.getAttribute('aria-describedby'));
    expect(api.setPolicy).not.toHaveBeenCalled();
  });

  it('has the one masking rule an owner decides, and saves the other four as they were', async () => {
    // Different from the defaults, so a value the page put in by itself would show.
    const four = { redactSsnRequired: false, redactCardsRequired: true, redactApiKeysRequired: false, redactPasswordsRequired: true };
    const api = fakeApi({ policy: async () => ({ ...defaults, ...four, version: 'p1' }) });
    render(<PolicyPage api={api} />);

    const emails = await screen.findByLabelText('Always mask email addresses');
    expect(emails).toHaveProperty('checked', false);
    expect(screen.getAllByLabelText(/mask/i)).toEqual([emails]);
    fireEvent.click(emails);
    fireEvent.click(screen.getByRole('button', { name: 'Save policy' }));
    await waitFor(() => expect(api.setPolicy).toHaveBeenCalledOnce());
    expect(api.setPolicy.mock.calls[0]![0]).toMatchObject({ ...four, redactEmailsRequired: true });

    await screen.findByText(/Policy saved as version/);
    fireEvent.click(emails);
    fireEvent.click(screen.getByRole('button', { name: 'Save policy' }));
    await waitFor(() => expect(api.setPolicy).toHaveBeenCalledTimes(2));
    expect(api.setPolicy.mock.calls[1]![0]).toMatchObject({ ...four, redactEmailsRequired: false });
  });

  it('says what every installed copy masks anyway', async () => {
    render(<PolicyPage api={fakeApi()} />);

    expect(await screen.findByText(/always masks social security numbers, card numbers, API keys and passwords on every PC/)).toBeDefined();
  });

  it('turns review before drafting on and off, off to begin with', async () => {
    const api = fakeApi();
    render(<PolicyPage api={api} />);

    const review = await screen.findByLabelText('Technicians review each session before it is sent for drafting');
    expect(review).toHaveProperty('checked', false);
    fireEvent.click(review);
    fireEvent.click(screen.getByRole('button', { name: 'Save policy' }));
    await waitFor(() => expect(api.setPolicy).toHaveBeenCalledOnce());
    expect(api.setPolicy.mock.calls[0]![0]).toMatchObject({ reviewBeforeDrafting: true });

    await screen.findByText(/Policy saved as version/);
    fireEvent.click(review);
    fireEvent.click(screen.getByRole('button', { name: 'Save policy' }));
    await waitFor(() => expect(api.setPolicy).toHaveBeenCalledTimes(2));
    expect(api.setPolicy.mock.calls[1]![0]).toMatchObject({ reviewBeforeDrafting: false });
  });

  it('shows review before drafting as it is, and keeps it when another setting is saved', async () => {
    const api = fakeApi({ policy: async () => ({ ...defaults, reviewBeforeDrafting: true, version: 'p1' }) });
    render(<PolicyPage api={api} />);

    expect(await screen.findByLabelText('Technicians review each session before it is sent for drafting')).toHaveProperty('checked', true);
    fireEvent.click(screen.getByLabelText('Always mask email addresses'));
    fireEvent.click(screen.getByRole('button', { name: 'Save policy' }));
    await waitFor(() => expect(api.setPolicy).toHaveBeenCalledOnce());
    expect(api.setPolicy.mock.calls[0]![0]).toMatchObject({ reviewBeforeDrafting: true, redactEmailsRequired: true });
  });

  it("shows the backend's refusal in its words", async () => {
    const api = fakeApi({
      setPolicy: async () => {
        throw new Error('The update channel is stable or pilot.');
      },
    });
    render(<PolicyPage api={api} />);
    fireEvent.click(await screen.findByRole('button', { name: 'Save policy' }));

    expect((await screen.findByRole('alert')).textContent).toBe('The update channel is stable or pilot.');
  });
});
