import { bootstrapApplication } from '@angular/platform-browser';
import { appConfig } from './app/app.config';
import { App } from './app/app';

// MOB-02-AC3: public/browser-check.js sets this for a browser below the stated minimum; it shows the notice and the app
// does not start, so no data request is made.
if (!(window as unknown as { wwUnsupported?: boolean }).wwUnsupported) {
  bootstrapApplication(App, appConfig)
    .catch((err) => console.error(err));
}
