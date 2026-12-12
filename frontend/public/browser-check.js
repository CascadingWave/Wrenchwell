/*
 * Unsupported-browser check (MOB-02-AC3; docs/work-orders/browser-support.md). Runs before the app, as a file of the app
 * itself (the deployed Content-Security-Policy allows no new inline script). Feature detection only, no user agent, no
 * network call: when a feature the supported browsers all have is missing, the page shows a plain notice with the
 * minimum versions and the app is not started (main.ts reads window.wwUnsupported), so no data request is made.
 * Written in old JavaScript on purpose, so an old browser can run it.
 */
(function () {
  var ok = false;
  try {
    ok = typeof window.structuredClone === 'function'
      && typeof Array.prototype.at === 'function'
      && typeof Object.hasOwn === 'function'
      && !!window.CSS && typeof window.CSS.supports === 'function' && window.CSS.supports('selector(:has(*))');
  } catch (e) {
    ok = false;
  }
  if (ok) return;
  window.wwUnsupported = true;
  function show() {
    var body = document.body;
    if (!body) return;
    while (body.firstChild) body.removeChild(body.firstChild);
    var main = document.createElement('main');
    main.setAttribute('style', 'max-width:40rem;margin:2rem auto;padding:0 1rem;font-family:sans-serif;line-height:1.5;color:#1a1a1a');
    var h = document.createElement('h1');
    h.appendChild(document.createTextNode('This browser is not supported'));
    main.appendChild(h);
    var p = document.createElement('p');
    p.appendChild(document.createTextNode('Wrenchwell needs a newer browser. Update your browser, or open Wrenchwell in one of these (minimum versions):'));
    main.appendChild(p);
    var ul = document.createElement('ul');
    var items = [
      'Chrome, Edge or Firefox on a computer: the current version or one of the 2 major versions before it',
      'Safari 17 or later on macOS',
      'Safari 17 or later on iPhone and iPad (iOS and iPadOS 17 or later)',
      'Chrome on Android: the current version or one of the 2 major versions before it'
    ];
    for (var i = 0; i < items.length; i++) {
      var li = document.createElement('li');
      li.appendChild(document.createTextNode(items[i]));
      ul.appendChild(li);
    }
    main.appendChild(ul);
    body.appendChild(main);
  }
  if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', show);
  else show();
})();
