import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { describe, expect, it, vi } from 'vitest';
import { check, clean, compose, sameOrigin, visitorKey } from '../worker/pilot';
import worker, { handlePilot, type Env } from '../worker/index';

const good = {
  name: 'Ada Lovelace',
  email: 'ada@example.com',
  company: 'Analytical MSP',
  technicians: '3 to 10',
  psa: 'ConnectWise PSA',
  tool: 'ScreenConnect',
  message: 'We run about 200 sessions a week.',
};
const form = (over: Record<string, string> = {}) => new URLSearchParams({ ...good, ...over });

function env(send = vi.fn(async () => ({ messageId: 'x' })), allowed = true, everyone = true, sentAllowed = true): Env {
  return {
    ASSETS: {} as Fetcher,
    PILOT_MAIL: { send } as unknown as SendEmail,
    PILOT_LIMIT: { limit: vi.fn(async () => ({ success: allowed })) } as unknown as RateLimit,
    PILOT_SENT: { limit: vi.fn(async () => ({ success: sentAllowed })) } as unknown as RateLimit,
    PILOT_ALL: { limit: vi.fn(async () => ({ success: everyone })) } as unknown as RateLimit,
    PILOT_FROM: 'pilot-form@screentrail.example',
    PILOT_TO: 'pilot-inbox@screentrail.example',
  };
}
/** A limiter that counts per key, as the binding does within one period. */
function counter(max: number) {
  const counts = new Map<string, number>();
  const limit = vi.fn(async ({ key }: RateLimitOptions) => {
    const n = (counts.get(key) ?? 0) + 1;
    counts.set(key, n);
    return { success: n <= max };
  });
  return { counts, binding: { limit } as unknown as RateLimit };
}

/** The ratelimits bindings in wrangler.jsonc (whole-line comments only, as scripts/deploy-config.mjs reads it). */
const limiters = (): Record<string, { limit: number; period: number }> => {
  const text = readFileSync(fileURLToPath(new URL('../wrangler.jsonc', import.meta.url).href), 'utf8')
    .split('\n').filter((line) => !/^\s*\/\//.test(line)).join('\n');
  const config = JSON.parse(text) as { ratelimits: { name: string; simple: { limit: number; period: number } }[] };
  return Object.fromEntries(config.ratelimits.map((r) => [r.name, r.simple]));
};

function post(body: string, headers: Record<string, string> = {}) {
  return new Request('https://screentrail.example/api/pilot', {
    method: 'POST',
    body,
    headers: {
      'Content-Type': 'application/x-www-form-urlencoded',
      Origin: 'https://screentrail.example',
      'Sec-Fetch-Site': 'same-origin',
      'CF-Connecting-IP': '203.0.113.9',
      ...headers,
    },
  });
}

describe('check', () => {
  it('accepts a complete form', () => {
    const r = check(form());
    expect(r).toEqual({ kind: 'ok', pilot: good });
  });

  it('treats a filled honeypot as a bot', () => {
    expect(check(form({ hp_trap: 'http://spam' }))).toEqual({ kind: 'bot' });
  });

  it.each([
    ['name', ''],
    ['email', 'not-an-email'],
    ['email', 'a@b'],
    ['email', 'ada@example.com\r\nBcc: victim@example.com'],
    ['company', '   '],
    ['technicians', '1000'],
    ['psa', 'Something else'],
    ['tool', ''],
  ])('refuses a bad %s', (field, value) => {
    expect(check(form({ [field]: value }))).toEqual({ kind: 'invalid', field });
  });

  it('refuses a field longer than its limit', () => {
    expect(check(form({ company: 'x'.repeat(121) }))).toEqual({ kind: 'invalid', field: 'company' });
    expect(check(form({ message: 'x'.repeat(2001) }))).toEqual({ kind: 'invalid', field: 'message' });
  });

  it('lets the message be left out', () => {
    const f = form();
    f.delete('message');
    expect(check(f)).toMatchObject({ kind: 'ok', pilot: { message: '' } });
  });

  it('flattens line breaks out of one-line fields, so none reaches a mail header', () => {
    const r = check(form({ company: 'Acme\r\nBcc: someone@example.com' }));
    expect(r).toMatchObject({ kind: 'ok', pilot: { company: 'Acme Bcc: someone@example.com' } });
  });
});

describe('clean', () => {
  it('strips control characters and collapses spaces', () => {
    expect(clean('  a\u0000b\t\tc d  ')).toBe('a b c d');
  });
  it('keeps paragraph breaks in the message, at most one blank line', () => {
    expect(clean('one\r\n\r\n\r\n\r\ntwo\u0007', true)).toBe('one\n\ntwo');
    expect(clean('Server\tDown', true)).toBe('Server Down');
  });
});

describe('compose', () => {
  it('writes a plain-text email with every field and no HTML', () => {
    const { subject, text } = compose(good);
    expect(subject).toBe('Pilot enquiry: Analytical MSP');
    for (const v of Object.values(good)) expect(text).toContain(v);
    expect(text).not.toMatch(/<[a-z]/i);
  });
});

describe('sameOrigin', () => {
  it('refuses a post from another site', () => {
    expect(sameOrigin(post('', { Origin: 'https://evil.example', 'Sec-Fetch-Site': 'cross-site' }))).toBe(false);
    expect(sameOrigin(post('', { Origin: 'https://evil.example' }))).toBe(false);
  });
  it('accepts its own page', () => {
    expect(sameOrigin(post(''))).toBe(true);
  });
});

describe('handlePilot', () => {
  it('sends one email to the fixed inbox and redirects to the thanks page', async () => {
    const send = vi.fn(async () => ({ messageId: 'x' }));
    const res = await handlePilot(post(form().toString()), env(send));
    expect(res.status).toBe(303);
    expect(res.headers.get('Location')).toBe('https://screentrail.example/pilot/thanks/');
    expect(send).toHaveBeenCalledTimes(1);
    expect(send).toHaveBeenCalledWith(expect.objectContaining({
      to: 'pilot-inbox@screentrail.example',
      replyTo: { name: good.name, email: good.email },
      subject: 'Pilot enquiry: Analytical MSP',
    }));
  });

  it('tells a bot thanks and sends nothing', async () => {
    const send = vi.fn();
    const res = await handlePilot(post(form({ hp_trap: 'x' }).toString()), env(send));
    expect(res.headers.get('Location')).toContain('/pilot/thanks/');
    expect(send).not.toHaveBeenCalled();
  });

  it('sends nothing for an invalid form', async () => {
    const send = vi.fn();
    const res = await handlePilot(post(form({ email: 'nope' }).toString()), env(send));
    expect(res.headers.get('Location')).toContain('/pilot/problem/');
    expect(send).not.toHaveBeenCalled();
  });

  it('sends nothing past the rate limit', async () => {
    const send = vi.fn();
    const res = await handlePilot(post(form().toString()), env(send, false));
    expect(res.headers.get('Location')).toContain('/pilot/busy/');
    expect(send).not.toHaveBeenCalled();
  });

  it('counts an IPv6 visitor by their /64, so a new address in the same network is the same visitor', async () => {
    const e = env();
    await handlePilot(post(form().toString(), { 'CF-Connecting-IP': '2001:db8::1' }), e);
    await handlePilot(post(form().toString(), { 'CF-Connecting-IP': '2001:db8::2' }), e);
    await handlePilot(post(form().toString(), { 'CF-Connecting-IP': '2001:db8:0:1::1' }), e);
    const keys = vi.mocked(e.PILOT_LIMIT.limit).mock.calls.map(([options]) => options.key);
    expect(keys[0]).toBe(keys[1]);
    expect(keys[2]).not.toBe(keys[0]);
  });

  it('sends nothing when the limit for every visitor together says no', async () => {
    const send = vi.fn();
    const e = env(send, true, false);
    const res = await handlePilot(post(form().toString()), e);
    expect(res.headers.get('Location')).toContain('/pilot/busy/');
    expect(send).not.toHaveBeenCalled();
    expect(e.PILOT_ALL.limit).toHaveBeenCalledWith({ key: 'pilot:all' });
  });

  it('stops one visitor posting again and again on their own limits, leaving the shared ceiling to others', async () => {
    const send = vi.fn(async () => ({ messageId: 'x' }));
    const visitor = counter(5);
    const sent = counter(1);
    const all = counter(5);
    const e = { ...env(send), PILOT_LIMIT: visitor.binding, PILOT_SENT: sent.binding, PILOT_ALL: all.binding };
    // Ten valid enquiries in one minute from one /64, each from a new address inside it.
    for (let n = 1; n <= 10; n++) {
      await handlePilot(post(form().toString(), { 'CF-Connecting-IP': `2001:db8::${n.toString(16)}` }), e);
    }
    expect(send).toHaveBeenCalledTimes(1);
    expect(all.counts.get('pilot:all')).toBe(1);
    // Another visitor in the same minute still gets through.
    const res = await handlePilot(post(form().toString(), { 'CF-Connecting-IP': '203.0.113.20' }), e);
    expect(res.headers.get('Location')).toContain('/pilot/thanks/');
    expect(send).toHaveBeenCalledTimes(2);
  });

  it('asks the shared ceiling only once the visitor\'s own limits have said yes', async () => {
    const e = env(vi.fn(), true, true, false);
    const res = await handlePilot(post(form().toString()), e);
    expect(res.headers.get('Location')).toContain('/pilot/busy/');
    expect(e.PILOT_ALL.limit).not.toHaveBeenCalled();
  });

  it('keeps one visitor\'s sent enquiries far below the ceiling for everyone (wrangler.jsonc)', () => {
    const { PILOT_LIMIT, PILOT_SENT, PILOT_ALL } = limiters();
    expect(PILOT_LIMIT).toEqual({ limit: 5, period: 60 });
    expect(PILOT_SENT).toEqual({ limit: 1, period: 60 });
    expect(PILOT_ALL).toEqual({ limit: 5, period: 60 });
  });

  it('spends the limit for every visitor only on an enquiry that would be sent', async () => {
    const e = env();
    await handlePilot(post(form({ hp_trap: 'x' }).toString()), e);
    await handlePilot(post(form({ email: 'nope' }).toString()), e);
    expect(e.PILOT_ALL.limit).not.toHaveBeenCalled();
    const busy = env(vi.fn(), false);
    await handlePilot(post(form().toString()), busy);
    expect(busy.PILOT_ALL.limit).not.toHaveBeenCalled();
  });

  it('refuses another site, another method, another body type and an oversized body', async () => {
    const e = env();
    expect((await handlePilot(post(form().toString(), { Origin: 'https://evil.example' }), e)).status).toBe(403);
    expect((await handlePilot(new Request('https://screentrail.example/api/pilot'), e)).status).toBe(405);
    expect((await handlePilot(post('{}', { 'Content-Type': 'application/json' }), e)).status).toBe(415);
    expect((await handlePilot(post(`message=${'x'.repeat(9000)}`), e)).status).toBe(413);
  });

  it('logs only the error code when the mail fails, never what was typed', async () => {
    const error = Object.assign(new Error('nope'), { code: 'E_SENDER_NOT_VERIFIED' });
    const log = vi.spyOn(console, 'error').mockImplementation(() => {});
    const res = await handlePilot(post(form().toString()), env(vi.fn(async () => { throw error; })));
    expect(res.headers.get('Location')).toContain('/pilot/problem/');
    const logged = log.mock.calls.flat().join(' ');
    expect(logged).toContain('E_SENDER_NOT_VERIFIED');
    for (const v of Object.values(good)) expect(logged).not.toContain(v);
    log.mockRestore();
  });

  it('answers every response with the security headers', async () => {
    const res = await handlePilot(post(form().toString()), env());
    expect(res.headers.get('Content-Security-Policy')).toContain("default-src 'none'");
    expect(res.headers.get('X-Content-Type-Options')).toBe('nosniff');
    expect(res.headers.get('Cache-Control')).toBe('no-store');
  });
});

describe('visitorKey', () => {
  it('keys an IPv6 address by its /64, however it is written', () => {
    const key = visitorKey('2001:db8::1');
    expect(key).toBe('pilot:2001:db8:0:0::/64');
    for (const same of ['2001:db8::2', '2001:DB8:0:0:ffff:ffff:ffff:ffff', '2001:0db8:0000:0000:0000:0000:0000:0001', '2001:db8::192.0.2.1']) {
      expect(visitorKey(same), same).toBe(key);
    }
    expect(visitorKey('2001:db8:0:1::1')).toBe('pilot:2001:db8:0:1::/64');
    expect(visitorKey('::1')).toBe('pilot:0:0:0:0::/64');
  });

  it('keys an IPv4 address by the whole address, written or mapped into IPv6', () => {
    expect(visitorKey('203.0.113.9')).toBe('pilot:203.0.113.9');
    expect(visitorKey('203.0.113.10')).toBe('pilot:203.0.113.10');
    expect(visitorKey('::ffff:203.0.113.9')).toBe('pilot:203.0.113.9');
    expect(visitorKey('::FFFF:cb00:7109')).toBe('pilot:203.0.113.9');
    expect(visitorKey('0:0:0:0:0:ffff:203.0.113.9')).toBe('pilot:203.0.113.9');
  });

  it.each([
    null, '', 'unknown', 'not-an-ip', ' 203.0.113.9', '203.0.113', '203.0.113.9.1', '203.0.113.256', '203.0.113.09',
    '2001:db8::1::2', '2001:db8:::1', '2001:db8::12345', '1:2:3:4:5:6:7:8:9', '1:2:3:4:5:6:7', '2001:db8::g',
    'fe80::1%eth0', '::ffff:203.0.113.256', '2001:db8::1/64', '[2001:db8::1]',
  ])('puts a missing or malformed address (%j) in one shared key', (address) => {
    expect(visitorKey(address)).toBe('pilot:unknown');
  });
});

describe('the Worker', () => {
  it('exports from its main module only what the runtime accepts there (handlers and objects)', async () => {
    const main: Record<string, unknown> = await import('../worker/index');
    for (const [name, value] of Object.entries(main)) {
      expect(['function', 'object'], name).toContain(typeof value);
    }
  });

  it('handles only /api/pilot', async () => {
    const res = await worker.fetch(new Request('https://screentrail.example/api/other'), env());
    expect(res.status).toBe(404);
  });
});
