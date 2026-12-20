import { fireEvent, render, screen, within } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import { fakeApi, session } from '../test/fakeApi';
import { DownloadPage } from './DownloadPage';
import { FirstRun } from './FirstRun';
import { IntegrationsPage } from './IntegrationsPage';
import { PolicyPage } from './PolicyPage';
import { Shell } from './Shell';
import { SignIn } from './SignIn';
import { TechniciansPage } from './TechniciansPage';

/**
 * Every error the admin pages show is the same banner: an alert, so a screen reader reads it out, with the
 * message in one paragraph. Pinned as markup, so a change to its element, role or class shows here.
 */
function expectBanner(alert: HTMLElement, message: string) {
  expect(alert.outerHTML).toBe(`<div class="banner danger" role="alert"><p>${message}</p></div>`);
}

const refused = (message: string) => async () => {
  throw new Error(message);
};

describe('the error banner', () => {
  it('on the shell, for a sign-out that did not complete', async () => {
    render(<Shell api={fakeApi()} session={session} notice="Sign-out did not complete." onSignOut={() => undefined} />);
    await screen.findByText(/seats in use/);

    expectBanner(screen.getByRole('alert'), 'Sign-out did not complete.');
  });

  it('on the sign-in page', () => {
    render(
      <SignIn
        button={undefined}
        nextNonce={async () => ({ nonce: 'n', expiresAt: '2026-11-01T08:00:00Z', expiresInSeconds: 600 })}
        onCredential={() => undefined}
        busy={false}
        error="Try signing in again."
      />,
    );

    expectBanner(screen.getByRole('alert'), 'Try signing in again.');
  });

  it('on the first-run page', () => {
    render(<FirstRun email="pat@acme.example" busy={false} error="The name is taken." onCreate={() => undefined} onCancel={() => undefined} />);

    expectBanner(screen.getByRole('alert'), 'The name is taken.');
  });

  it('on Technicians, when the list cannot be read', async () => {
    render(<TechniciansPage api={fakeApi({ technicians: refused('The list could not be read.') })} />);

    expectBanner(await screen.findByRole('alert'), 'The list could not be read.');
  });

  it('on Technicians, when an invite is refused', async () => {
    render(<TechniciansPage api={fakeApi({ invite: refused('Every seat is in use.') })} />);

    fireEvent.change(await screen.findByLabelText('Work email'), { target: { value: 'tech@acme.example' } });
    fireEvent.click(screen.getByRole('button', { name: 'Create invite' }));

    const card = screen.getByRole('region', { name: 'Invite a technician' });
    expectBanner(await within(card).findByRole('alert'), 'Every seat is in use.');
  });

  it('on Policy, when the policy cannot be read', async () => {
    render(<PolicyPage api={fakeApi({ policy: refused('The policy could not be read.') })} />);

    expectBanner(await screen.findByRole('alert'), 'The policy could not be read.');
  });

  it('on Policy, when a save is refused', async () => {
    render(<PolicyPage api={fakeApi({ setPolicy: refused('The update channel is stable or pilot.') })} />);
    fireEvent.click(await screen.findByRole('button', { name: 'Save policy' }));

    expectBanner(await screen.findByRole('alert'), 'The update channel is stable or pilot.');
  });

  it('on Integrations, when the list cannot be read', async () => {
    render(<IntegrationsPage api={fakeApi({ integrations: refused('The list could not be read.') })} />);

    expectBanner(await screen.findByRole('alert'), 'The list could not be read.');
  });

  it('on an integration card, when a test cannot be run', async () => {
    render(<IntegrationsPage api={fakeApi({ checkIntegration: refused('The server answered 500. Try again.') })} />);

    const cw = await screen.findByRole('region', { name: 'ConnectWise Manage' });
    fireEvent.click(within(cw).getByRole('button', { name: 'Test connection' }));

    expectBanner(await within(cw).findByRole('alert'), 'The server answered 500. Try again.');
  });

  it('in an integration form, when fields are missing', async () => {
    render(<IntegrationsPage api={fakeApi()} />);

    const hudu = await screen.findByRole('region', { name: 'Hudu' });
    fireEvent.click(within(hudu).getByRole('button', { name: 'Connect' }));
    fireEvent.click(within(hudu).getByRole('button', { name: 'Save and test' }));

    expectBanner(within(hudu).getByRole('alert'), 'Fix the fields marked below, then save again.');
  });

  it('on Download, when the link cannot be read', async () => {
    render(<DownloadPage api={fakeApi({ download: refused('The link could not be read.') })} />);

    expectBanner(await screen.findByRole('alert'), 'The link could not be read.');
  });
});
