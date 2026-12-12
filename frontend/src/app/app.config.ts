import { ApplicationConfig, provideBrowserGlobalErrorListeners } from '@angular/core';
import { provideHttpClient, withFetch, withInterceptors, withXsrfConfiguration } from '@angular/common/http';
import { provideRouter, withComponentInputBinding } from '@angular/router';
import { routes } from './app.routes';
import { clientClockInterceptor } from './core/client-clock';

export const appConfig: ApplicationConfig = {
  providers: [
    provideBrowserGlobalErrorListeners(),
    provideRouter(routes, withComponentInputBinding()),
    // double-submit CSRF (decision D20): the API sets XSRF-TOKEN; HttpClient echoes it on unsafe relative requests
    // Run 15 R3 (REC-41): X-Client-Time and X-Client-Clock-Offset-Ms on the signing POSTs (device time, evidence only)
    provideHttpClient(withFetch(), withXsrfConfiguration({ cookieName: 'XSRF-TOKEN', headerName: 'X-XSRF-TOKEN' }), withInterceptors([clientClockInterceptor])),
  ],
};
