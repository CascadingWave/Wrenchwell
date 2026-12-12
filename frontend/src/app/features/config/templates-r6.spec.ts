import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { TemplatesPage } from './settings';
import { templateChannels } from './common';

// R6i W2: /admin/settings/templates threw "TypeError: Cannot read properties of undefined (reading 'join')". The screen
// read `channels`/`isOverride`; GET /notifications/templates (backend TemplateView) sends `defaultChannels`/`overridden`.
// The payload below is the API's real shape (camelCase of TemplateView).
const API_ROWS = [
  {
    typeCode: 'account_locked', typeName: 'Account locked', emergency: false, defaultChannels: ['email', 'in_app'], channel: 'in_app',
    subject: 'Your account is locked', body: 'Body {{user}}', overridden: false, version: 1, placeholders: ['user'],
  },
  {
    typeCode: 'warranty_expiring', typeName: 'Warranty expiring', emergency: true, defaultChannels: ['in_app'], channel: 'in_app',
    subject: '', body: '', overridden: true, version: 2, placeholders: [],
  },
];

async function settle(f: { detectChanges(): void }): Promise<void> {
  for (let i = 0; i < 5; i++) {
    await new Promise((r) => setTimeout(r, 0));
    f.detectChanges();
  }
}

describe('notification templates page (R6i W2)', () => {
  it('renders the API rows: channels in words, the override chip, a dash for an empty subject; no exception', async () => {
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([])] });
    const http = TestBed.inject(HttpTestingController);
    const f = TestBed.createComponent(TemplatesPage);
    f.detectChanges();
    http.expectOne('/api/v1/notifications/templates').flush(API_ROWS);
    await settle(f);
    const rows = [...(f.nativeElement as HTMLElement).querySelectorAll('tbody tr')].map((r) => [...r.querySelectorAll('td')].map((c) => c.textContent!.trim()));
    expect(rows).toEqual([
      ['Account locked', 'Email, In-app', 'No', 'Your account is locked', 'Standard template'],
      ['Warranty expiring', 'In-app', 'Yes', '—', 'Organization override'],
    ]);
  });

  it('a row without a channel list reads as a dash instead of throwing', () => {
    expect(templateChannels({} as never, { email: 'Email' }, '-')).toBe('-');
    expect(templateChannels({ defaultChannels: ['email', 'sms'] }, { email: 'Email' }, '-')).toBe('Email, sms');
  });
});
