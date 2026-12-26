/**
 * The web admin's calls to the backend (ST-099, ADR-0009).
 *
 * The session is an HttpOnly cookie this script never sees. What it does hold is the session's CSRF
 * value, in memory only, which every change sends back in a header. A reload asks the backend for it
 * again with GET /v1/admin/session.
 */

export interface OwnerInfo {
  email: string;
  displayName: string;
}

export interface TenantInfo {
  id: string;
  name: string;
  seats: number;
}

export type SessionAnswer =
  | { status: 'signed_in'; csrf: string; expiresAt: string; owner: OwnerInfo; tenant: TenantInfo }
  | { status: 'needs_tenant'; email: string };

/** A one-time value for Google to sign into the ID token, so a captured token cannot be used twice (ADR-0009). */
export interface SignInNonce {
  nonce: string;
  expiresAt: string;
  /** The same deadline as seconds from when the backend answered, so the page need not trust its clock. */
  expiresInSeconds: number;
}

export interface SignedIn {
  csrf: string;
  expiresAt: string;
  owner: OwnerInfo;
  tenant: TenantInfo;
}

export interface Device {
  id: string;
  name: string;
  activatedAt: string;
  lastSeenAt: string | null;
  revokedAt: string | null;
  // ST-191. Optional: a backend from before it leaves these out, and the page then says nothing about them.
  /** Why it was revoked, as the backend's code. The page puts it in words and never shows it. */
  revokedReason?: string | null;
  /** When a sign-in the PC had already replaced was last used. */
  tokenReuseSeenAt?: string | null;
  /** The ScreenTrail version it last signed in with; null when it stated none. */
  clientVersion?: string | null;
  /** The backend's minimum version is above the version last seen. */
  needsUpdate?: boolean;
}

export interface Technician {
  id: string;
  email: string;
  displayName: string;
  disabledAt: string | null;
  devices: Device[];
}

export interface Invite {
  id: string;
  email: string;
  displayName: string;
  createdAt: string;
  expiresAt: string;
  acceptedAt: string | null;
  status: 'pending' | 'accepted' | 'expired';
}

export interface Technicians {
  seats: { used: number; total: number };
  technicians: Technician[];
  invites: Invite[];
}

export interface CreatedInvite {
  id: string;
  email: string;
  code: string;
  expiresAt: string;
}

/** The tenant's policy as devices receive it (shared/contracts/tenant-policy.v1.json). */
export interface Policy {
  version: string;
  retentionDays: number;
  localOnly: boolean;
  localOnlyLocked: boolean;
  captureAllWindows: boolean;
  updateChannel: 'stable' | 'pilot';
  updateChannelLocked: boolean;
  updateCheckHours: number;
  updateChecksUnderLocalOnly: boolean;
  /** Time entries are rounded up to a multiple of this, 1 to 60. */
  timeIncrementMinutes: number;
  /** The shortest time entry: 0 for none, or a multiple of the increment up to 240. */
  timeMinimumMinutes: number;
  /** The shortest wait before a session is sent for drafting, in seconds: 0 for none, up to 120. */
  sendHoldSeconds: number;
  /** The masking rules every PC keeps on. False turns nothing off: installed copies keep the first four on by themselves. */
  redactSsnRequired: boolean;
  redactCardsRequired: boolean;
  redactApiKeysRequired: boolean;
  redactPasswordsRequired: boolean;
  redactEmailsRequired: boolean;
  /** Whether a finished session waits until its technician has opened it and sent it for drafting. */
  reviewBeforeDrafting: boolean;
}

export type PolicyChange = Omit<Policy, 'version'> & { confirmAllWindows: boolean };

/** The providers the owner can connect. Integration credentials can only be changed by the tenant owner. */
export type IntegrationProvider = 'connectwise' | 'hudu';

/** Who made a change: the owner in this admin, a technician on a device, or ScreenTrail itself (removing old records). */
export interface IntegrationActor {
  kind: 'owner' | 'technician' | 'screentail';
  /** Null when the backend no longer knows the person's name. */
  name: string | null;
  /** The technician's device name; null for the owner. */
  device: string | null;
}

export interface Integration {
  provider: string;
  name: string;
  connected: boolean;
  siteUrl: string | null;
  connectedAt: string | null;
  /** Null when the connection was made before who made it was recorded. */
  connectedBy: IntegrationActor | null;
  lastCheckedAt: string | null;
  lastResult: 'ok' | 'failed' | null;
  lastError: string | null;
}

export type IntegrationAction =
  | 'connected'
  | 'replaced'
  | 'disconnected'
  | 'mapped'
  | 'unmapped'
  | 'mappings_cleared'
  | 'mappings_pruned'
  | 'device_slowed';

/** One row of the integrations' history, newest first. It never carries a credential. */
export interface IntegrationChange {
  at: string;
  provider: string;
  action: IntegrationAction;
  by: IntegrationActor;
  /** The PSA company, for mapped and unmapped; null otherwise. */
  psaCompany: string | null;
  /** The documentation company, for mapped; null otherwise. */
  docCompanyId: string | null;
  docCompanyName: string | null;
  /** For mappings_pruned: how many older mapping changes have been removed in all. */
  removed?: number | null;
}

export interface Integrations {
  integrations: Integration[];
  /** At most 100, newest first. */
  changes: IntegrationChange[];
  /** Every PSA company's current mapping, by name, with who chose it. Required, so dropping it does not compile (G-01). */
  mappings: CompanyMappingNow[];
}

/** A PSA company's mapping as it stands. */
export interface CompanyMappingNow {
  psaCompany: string;
  docCompanyId: string;
  docCompanyName: string;
  setAt: string;
  /** Null when ScreenTrail matched the name itself while publishing. */
  setBy: IntegrationActor | null;
}

/** One recorded publish. Ids, times and counts: there is no note, ticket summary or company name in it. */
export interface PublishRecord {
  at: string;
  technician: string;
  device: string;
  ticketId: string;
  noteType: 'internal' | 'discussion';
  destinations: ('ticket_note' | 'time_entry' | 'kb_article')[];
  /** The time entry's minutes, 0 when there was none. */
  minutes: number;
  landed: number;
  failed: number;
  /** Destinations that had not answered when the publish ended, so they may be on the ticket. */
  unconfirmed: number;
}

export interface PublishRecordPage {
  /** Newest first. */
  publishes: PublishRecord[];
  /** Ask with this for the publishes before these; null when there are none. */
  next: string | null;
}

/** The result of testing the stored credential. A refused credential is ok false, not an error. */
export interface IntegrationCheck {
  ok: boolean;
  message: string;
  checkedAt: string;
}

export interface Download {
  url: string | null;
  message: string;
}

/** A refusal from the backend, carrying the sentence it gave when it gave one. */
export class ApiError extends Error {
  readonly status: number;
  readonly code: string | undefined;
  /** From a refusal's Retry-After, in seconds, when it gave one (a 429 does). */
  readonly retryAfterSeconds: number | undefined;

  constructor(status: number, message: string, code?: string, retryAfterSeconds?: number) {
    super(message);
    this.name = 'ApiError';
    this.status = status;
    this.code = code;
    this.retryAfterSeconds = retryAfterSeconds;
  }
}

export interface AdminApi {
  /** The current session, or null when there is none. */
  session(): Promise<SignedIn | null>;
  /** A fresh nonce, asked for each time Google's button is drawn. */
  signInNonce(): Promise<SignInNonce>;
  signIn(credential: string): Promise<SessionAnswer>;
  signUp(credential: string, tenantName: string): Promise<SignedIn>;
  signOut(): Promise<void>;
  technicians(): Promise<Technicians>;
  invite(email: string, displayName: string): Promise<CreatedInvite>;
  revokeDevice(id: string): Promise<void>;
  /** Withdraws an invite nobody has used: its code stops working. */
  withdrawInvite(id: string): Promise<void>;
  /** Switches a technician off: their devices are revoked and their unused invites withdrawn. */
  disableTechnician(id: string): Promise<void>;
  /** Switches a technician back on. Their devices stay revoked. */
  enableTechnician(id: string): Promise<void>;
  policy(): Promise<Policy>;
  setPolicy(change: PolicyChange): Promise<Policy>;
  integrations(): Promise<Integrations>;
  /** Stores the credential, replacing any stored one. ConnectWise's secret is composed by the caller. */
  connectIntegration(provider: IntegrationProvider, siteUrl: string, secret: string): Promise<void>;
  disconnectIntegration(provider: IntegrationProvider): Promise<void>;
  checkIntegration(provider: IntegrationProvider): Promise<IntegrationCheck>;
  /** The tenant's publishes, newest first: the first page, or the one before a page's `next`. */
  publishes(before?: string): Promise<PublishRecordPage>;
  download(): Promise<Download>;
}

const csrfHeader = 'X-ScreenTrail-CSRF';

const fallback: Record<number, string> = {
  401: 'Your session has ended. Sign in again.',
  403: 'That was refused. Sign in again and retry.',
  404: 'That item no longer exists. Refresh the page.',
  413: 'What you entered is too long to save. Check it and try again.',
  429: 'Too many sign-in attempts from this network. Wait a minute and try again.',
  501: 'Sign-in is not set up on this deployment.',
  503: 'ScreenTrail could not reach Google. Try again in a minute.',
};

/** The real client, over fetch, against the same origin the page came from. */
export function httpApi(): AdminApi {
  let csrf: string | undefined;

  async function call<T>(method: string, path: string, body?: unknown): Promise<T> {
    const headers: Record<string, string> = { Accept: 'application/json' };
    if (body !== undefined) {
      headers['Content-Type'] = 'application/json';
    }
    if (method !== 'GET' && csrf) {
      headers[csrfHeader] = csrf;
    }

    let response: Response;
    try {
      response = await fetch(path, {
        method,
        headers,
        credentials: 'same-origin',
        body: body === undefined ? undefined : JSON.stringify(body),
      });
    } catch {
      throw new ApiError(0, 'ScreenTrail could not reach the server. Check your connection and try again.');
    }

    if (!response.ok) {
      let message = fallback[response.status] ?? `The server answered ${response.status}. Try again.`;
      let code: string | undefined;
      try {
        const refusal = (await response.json()) as { message?: string; error?: string };
        message = refusal.message ?? message;
        code = refusal.error;
      } catch {
        // An empty body: the sentence above stands.
      }
      const retryAfter = Number(response.headers.get('Retry-After'));
      throw new ApiError(response.status, message, code, Number.isFinite(retryAfter) && retryAfter > 0 ? retryAfter : undefined);
    }

    if (response.status === 204) {
      return undefined as T;
    }
    return (await response.json()) as T;
  }

  function keep(answer: SessionAnswer): SessionAnswer {
    if (answer.status === 'signed_in') {
      csrf = answer.csrf;
    }
    return answer;
  }

  return {
    async session() {
      try {
        const answer = await call<SessionAnswer>('GET', '/v1/admin/session');
        return answer.status === 'signed_in' ? (keep(answer) as SignedIn & { status: 'signed_in' }) : null;
      } catch (error) {
        if (error instanceof ApiError && error.status === 401) {
          return null;
        }
        throw error;
      }
    },
    signInNonce: () => call<SignInNonce>('POST', '/v1/admin/session/nonce'),
    async signIn(credential) {
      return keep(await call<SessionAnswer>('POST', '/v1/admin/session', { credential }));
    },
    async signUp(credential, tenantName) {
      return keep(await call<SessionAnswer>('POST', '/v1/admin/signup', { credential, tenantName })) as SignedIn;
    },
    async signOut() {
      await call<void>('POST', '/v1/admin/session/end');
      csrf = undefined;
    },
    technicians: () => call<Technicians>('GET', '/v1/admin/technicians'),
    invite: (email, displayName) => call<CreatedInvite>('POST', '/v1/admin/invites', { email, displayName }),
    revokeDevice: (id) => call<void>('POST', `/v1/admin/devices/${encodeURIComponent(id)}/revoke`),
    withdrawInvite: (id) => call<void>('DELETE', `/v1/admin/invites/${encodeURIComponent(id)}`),
    disableTechnician: (id) => call<void>('POST', `/v1/admin/technicians/${encodeURIComponent(id)}/disable`),
    enableTechnician: (id) => call<void>('POST', `/v1/admin/technicians/${encodeURIComponent(id)}/enable`),
    policy: () => call<Policy>('GET', '/v1/admin/policy'),
    setPolicy: (change) => call<Policy>('PUT', '/v1/admin/policy', change),
    integrations: async () => {
      const answer = await call<Partial<Integrations>>('GET', '/v1/admin/integrations');
      return { integrations: answer.integrations ?? [], changes: answer.changes ?? [], mappings: answer.mappings ?? [] };
    },
    connectIntegration: (provider, siteUrl, secret) =>
      call<void>('PUT', `/v1/admin/integrations/${encodeURIComponent(provider)}`, { siteUrl, secret }),
    disconnectIntegration: (provider) => call<void>('DELETE', `/v1/admin/integrations/${encodeURIComponent(provider)}`),
    checkIntegration: (provider) => call<IntegrationCheck>('POST', `/v1/admin/integrations/${encodeURIComponent(provider)}/check`),
    publishes: (before) =>
      call<PublishRecordPage>('GET', before === undefined ? '/v1/admin/publishes' : `/v1/admin/publishes?before=${encodeURIComponent(before)}`),
    download: () => call<Download>('GET', '/v1/admin/download'),
  };
}
