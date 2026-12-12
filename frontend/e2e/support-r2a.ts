import { createServer, Server, Socket } from 'node:net';
import { Page, expect } from '@playwright/test';
import { ensureSiteQueue } from './support-r2b';

// Run 3 R2a E2E support (QA): a tiny SMTP sink in the Playwright process and the API steps an administrator takes to point the
// organization's mail at it and to enable an intake link. Used by run3-r2a.spec.ts and run3-failed-requests.spec.ts.
// The sink listens on 127.0.0.1 with an OS-chosen port; the API host (same machine) delivers to it through the Worker's outbox.

export class Sink {
  readonly messages: string[] = [];
  private server: Server | null = null;
  port = 0;

  async start(): Promise<void> {
    this.server = createServer((socket: Socket) => {
      let data = false;
      let buf = '';
      let body = '';
      socket.write('220 sink.e2e ESMTP\r\n');
      socket.on('data', (chunk: { toString(encoding: 'latin1'): string }) => {
        buf += chunk.toString('latin1');
        let i: number;
        while ((i = buf.indexOf('\r\n')) >= 0) {
          const line = buf.slice(0, i);
          buf = buf.slice(i + 2);
          if (data) {
            if (line === '.') {
              data = false;
              this.messages.push(body.replace(/=\r?\n/g, '').replace(/=3D/g, '='));
              body = '';
              socket.write('250 2.0.0 Queued\r\n');
            } else body += (line.startsWith('..') ? line.slice(1) : line) + '\n';
            continue;
          }
          const u = line.toUpperCase();
          if (u.startsWith('EHLO')) socket.write('250-sink.e2e\r\n250-AUTH PLAIN LOGIN\r\n250 SIZE 10485760\r\n');
          else if (u.startsWith('HELO')) socket.write('250 sink.e2e\r\n');
          else if (u.startsWith('AUTH')) socket.write('235 2.7.0 OK\r\n');
          else if (u.startsWith('MAIL FROM') || u.startsWith('RCPT TO') || u === 'RSET' || u === 'NOOP') socket.write('250 OK\r\n');
          else if (u === 'DATA') {
            data = true;
            socket.write('354 End data with <CR><LF>.<CR><LF>\r\n');
          } else if (u === 'QUIT') {
            socket.write('221 Bye\r\n');
            socket.end();
          } else socket.write('500 Unknown\r\n');
        }
      });
      socket.on('error', () => undefined);
    });
    await new Promise<void>((resolve) => this.server!.listen(0, '127.0.0.1', () => resolve()));
    this.port = (this.server.address() as { port: number }).port;
  }

  async waitFor(re: RegExp, page: Page, timeoutMs = 150_000): Promise<RegExpMatchArray> {
    const until = Date.now() + timeoutMs;
    while (Date.now() < until) {
      for (const m of this.messages) {
        const hit = m.match(re);
        if (hit) return hit;
      }
      await page.waitForTimeout(2000);
    }
    throw new Error(`no delivered message matched ${re} within ${timeoutMs / 1000} s (is the Worker running?)`);
  }

  stop(): Promise<void> {
    return new Promise((resolve) => (this.server ? this.server.close(() => resolve()) : resolve()));
  }
}

export async function xsrf(page: Page): Promise<Record<string, string>> {
  const value = (await page.context().cookies()).find((c) => c.name === 'XSRF-TOKEN')?.value ?? '';
  return { 'X-XSRF-TOKEN': value };
}

export async function apiJson<T>(page: Page, method: 'GET' | 'POST' | 'PUT', url: string, data?: unknown): Promise<{ status: number; body: T }> {
  const res = await page.request.fetch(url, { method, data, headers: method === 'GET' ? {} : await xsrf(page) });
  const text = await res.text();
  return { status: res.status(), body: (text ? JSON.parse(text) : null) as T };
}

/** Points the organization's mail at the sink the way an administrator does (save settings, send a test); returns the previous settings when some existed. */
export async function mailToSink(page: Page, sink: Sink): Promise<Record<string, unknown> | null> {
  const current = await apiJson<Record<string, unknown>>(page, 'GET', '/api/v1/settings/mail');
  expect(current.status).toBe(200);
  const previous = current.body['host'] && current.body['host'] !== '127.0.0.1' ? current.body : null;
  const put = await apiJson(page, 'PUT', '/api/v1/settings/mail', {
    host: '127.0.0.1', port: sink.port, security: 'none', senderName: 'Wrenchwell E2E', senderAddress: 'noreply@acme.test',
    accountName: null, secret: null, clearSecret: false, rowVersion: current.body['rowVersion'],
  });
  expect(put.status, JSON.stringify(put.body)).toBe(200);
  const sent = await apiJson<{ outcome?: string }>(page, 'POST', '/api/v1/settings/mail/test', { to: 'mail.test@acme.test' });
  expect(sent.status).toBe(200);
  return previous;
}

/** Puts back the mail settings saved by mailToSink (nothing to do when the organization had none). */
export async function restoreMail(page: Page, previous: Record<string, unknown> | null): Promise<void> {
  if (!previous) return;
  const current = await apiJson<Record<string, unknown>>(page, 'GET', '/api/v1/settings/mail');
  await apiJson(page, 'PUT', '/api/v1/settings/mail', {
    host: previous['host'], port: previous['port'], security: previous['security'], senderName: previous['senderName'],
    senderAddress: previous['senderAddress'], accountName: previous['accountName'] ?? null, secret: null, clearSecret: false, rowVersion: current.body['rowVersion'],
  });
}

/**
 * An enabled intake link through the API (create, reviewers Avery Admin + Pat Planner, enable) for specs that need one
 * without walking the admin screen; mail must already point at a sink with a passed test send. Returns the plain token.
 */
/** R3 close (disclosed test edit): the link's own rate limits set to the API maximum for E2E links (link settings, spec 5.1). */
export const E2E_LINK_LIMITS = { ratePerIpHour: 100, ratePerLinkHour: 1000 };

/** R3 close (disclosed test edit): PUTs the E2E limits on a link created through the UI (the other settings copied from GET). */
export async function raiseLinkLimits(page: Page, linkId: string): Promise<void> {
  const base = `/api/v1/admin/requests/intake-links/${linkId}`;
  const v = await apiJson<Record<string, unknown>>(page, 'GET', base);
  expect(v.status).toBe(200);
  const put = await apiJson(page, 'PUT', base, {
    siteId: v.body['siteId'], label: v.body['label'], scopeLocationId: v.body['scopeLocationId'], emergencyNotice: v.body['emergencyNotice'],
    showSiteName: v.body['showSiteName'], holdUnknownContacts: v.body['holdUnknownContacts'], expiresAt: v.body['expiresAt'] ?? null,
    ratePerContactDay: v.body['ratePerContactDay'] ?? null, safetyBypassPerLinkHour: v.body['safetyBypassPerLinkHour'] ?? null,
    safetyBypassPerContactDay: v.body['safetyBypassPerContactDay'] ?? null, ...E2E_LINK_LIMITS, rowVersion: v.body['rowVersion'],
  });
  expect(put.status, JSON.stringify(put.body)).toBe(200);
}

export async function enabledLinkViaApi(page: Page, label: string, notice: string): Promise<string> {
  const users = await apiJson<{ items: { id: string; fullName: string }[] }>(page, 'GET', '/api/v1/users?pageSize=100');
  const avery = users.body.items.find((u) => u.fullName === 'Avery Admin')!;
  const pat = users.body.items.find((u) => u.fullName === 'Pat Planner')!;
  const sites = await apiJson<{ id: string; name: string }[] | { items: { id: string; name: string }[] }>(page, 'GET', '/api/v1/sites');
  // the seeded site North Plant by name (earlier specs add sites without places; disclosed test edit R2b close)
  const all = Array.isArray(sites.body) ? sites.body : sites.body.items;
  const site = all.find((s) => s.name === 'North Plant') ?? all[0];
  await ensureSiteQueue(page, site.id); // R2b (disclosed test edit): the enable precondition routing_queue needs a default queue for the site
  const created =await apiJson<{ id?: string; link?: { id: string }; token?: string; url?: string }>(page, 'POST', '/api/v1/admin/requests/intake-links', {
    siteId: site.id, label, scopeLocationId: site.id, emergencyNotice: notice, showSiteName: false, holdUnknownContacts: true, expiresAt: null,
    // R3 close (disclosed test edit): the link's own limits at the API maximum, so one E2E run's public calls from 127.0.0.1 never
    // use up the per-address window (link settings, Requests spec 5.1; server rules unchanged)
    ...E2E_LINK_LIMITS,
  });
  expect(created.status, JSON.stringify(created.body)).toBe(201);
  const token = created.body.token ?? created.body.url!.match(/\/r\/([A-Za-z0-9_-]+)/)![1];
  // the create answer is {link, token, url} (disclosed test edit R2a: the id is read from link.id)
  const base = `/api/v1/admin/requests/intake-links/${created.body.id ?? created.body.link!.id}`;
  const v1 = await apiJson<{ rowVersion: number }>(page, 'GET', base);
  expect((await apiJson(page, 'PUT', `${base}/reviewers`, { designated: [avery.id], fallback: [pat.id], rowVersion: v1.body.rowVersion })).status).toBe(200);
  const v2 = await apiJson<{ rowVersion: number }>(page, 'GET', base);
  const enabled = await apiJson(page, 'POST', `${base}/enable`, { rowVersion: v2.body.rowVersion });
  expect(enabled.status, JSON.stringify(enabled.body)).toBe(200);
  return token;
}
