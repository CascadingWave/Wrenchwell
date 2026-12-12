/* Wrenchwell shell.js - the standard shell for plain-HTML mockups (Wrenchwell_UI_Standard.md v2, section 9).
   Draws the menu (9.1, 9.7), the top bar with quick find (9.2), view options (9.11) and the bell (9.8),
   and adds the session warning band (9.5), the toast with Undo and the unsaved-changes dialog (9.10).
   No external resources: the line-icon set (24px grid, stroke icons) is an inline SVG sprite below (9.13).

   HOW A SCREEN MOCKUP USES IT (one line, in place of the old inline SHELL START ... SHELL END block,
   as the first child of <div class="ww-app">; the stylesheet stays assets/mockups.css):

     <div data-ww-shell data-active="Imports" data-group="assets"></div><script src="assets/shell.js"></script>

   Attributes on the placeholder:
     data-active   label of the active menu item, exactly as in the menu (for example "Imports", "Users and roles", "Audit").
     data-group    menu group that holds it: "requests", "workorders", "assets", "scheduling", "parts", "reports" or "admin" (staff); "console" (operator console).
     data-area     optional: "operator" draws the operator console shell (no site picker, bell or quick find). Default "staff".
                   Use it with <div class="ww-app ww-operator">.
     data-user     optional: name shown top right, default "Pat Planner (Planner)".
     data-note     optional: "off" hides the design-aid note under the menu.
   Screens with no menu item (account, inbox, about) use data-active="" and keep data-group of their nearest module or "".
   The placeholder is replaced by <header class="ww-top"> and <aside class="ww-side">, so the .ww-app grid works unchanged.
   Bare screens (sign-in and other public flows, class ww-bare) do not use the shell.

   Static drawings for spec pages (used by scr-shell-usability.html), each rendered in place:
     <div data-ww-shell-part="menu" data-active="Imports" data-group="assets" [data-rail="true"] [data-tip="Locations"] [data-open="assets,admin"]></div>
     <div data-ww-shell-part="top"></div>
     <div data-ww-shell-part="quickfind" data-query="pump"></div>        (data-query="zzz" shows the nothing-found state)
     <div data-ww-shell-part="bell" [data-empty="true"]></div>
     <div data-ww-shell-part="viewoptions"></div>

   Script API for mockup demo buttons: WWShell.toast(message, undoFunction), WWShell.startSession(seconds),
   WWShell.failKeepAlive(), WWShell.setDirty(true|false), WWShell.saved(message), WWShell.openQuickFind().
   Unsaved changes: typing in any field inside <main> marks the page dirty; an element with data-ww-dirty-tag is shown while dirty.

   Preferences (rail, open groups, favorites, density, text size, colours) are kept in this browser only, so the mockup
   remembers them. In the built app they live in the per-person preferences store on the server (rule 9.12). */
(function () {
  'use strict';
  var doc = document, root = doc.documentElement;

  /* ---------- icon sprite (24px grid, stroke 1.8; reuses the approved sample's symbols) ---------- */
  var P = {
    inbox: '<path d="M3 13l3-8h12l3 8v6H3z"/><path d="M3 13h5l1 3h6l1-3h5"/>',
    wrench: '<path d="M14.7 6.3a4 4 0 0 0 5 5L21 12.6 12.6 21a2.1 2.1 0 0 1-3-3L18 9.6"/><path d="M14.7 6.3L17 4l3 3-2.3 2.3"/>',
    box: '<path d="M21 8l-9-5-9 5v8l9 5 9-5z"/><path d="M3 8l9 5 9-5M12 13v8"/>',
    pin: '<path d="M12 21s7-6.2 7-11.5A7 7 0 0 0 5 9.5C5 14.8 12 21 12 21z"/><circle cx="12" cy="9.5" r="2.5"/>',
    tag: '<path d="M3 12V4h8l10 10-8 8z"/><circle cx="7.5" cy="8.5" r="1.4"/>',
    swap: '<path d="M4 8h14l-3-3M20 16H6l3 3"/>',
    check: '<circle cx="12" cy="12" r="9"/><path d="M8 12.5l3 3 5-6"/>',
    x: '<circle cx="12" cy="12" r="9"/><path d="M9 9l6 6M15 9l-6 6"/>',
    label: '<rect x="3" y="5" width="18" height="14" rx="2"/><path d="M7 9v6M10 9v6M13 9v6M17 9v6"/>',
    scan: '<path d="M4 8V5a1 1 0 0 1 1-1h3M16 4h3a1 1 0 0 1 1 1v3M20 16v3a1 1 0 0 1-1 1h-3M8 20H5a1 1 0 0 1-1-1v-3"/><path d="M4 12h16"/>',
    upload: '<path d="M12 16V4M7 9l5-5 5 5"/><path d="M4 16v3a1 1 0 0 0 1 1h14a1 1 0 0 0 1-1v-3"/>',
    cal: '<rect x="3" y="5" width="18" height="16" rx="2"/><path d="M3 10h18M8 3v4M16 3v4"/>',
    gear: '<circle cx="12" cy="12" r="3"/><path d="M19 12a7 7 0 0 0-.1-1.2l2-1.5-2-3.4-2.3.9a7 7 0 0 0-2-1.2L14 3h-4l-.6 2.6a7 7 0 0 0-2 1.2l-2.3-.9-2 3.4 2 1.5A7 7 0 0 0 5 12c0 .4 0 .8.1 1.2l-2 1.5 2 3.4 2.3-.9a7 7 0 0 0 2 1.2L10 21h4l.6-2.6a7 7 0 0 0 2-1.2l2.3.9 2-3.4-2-1.5c.1-.4.1-.8.1-1.2z"/>',
    chart: '<path d="M4 20V4M4 20h16"/><path d="M8 16v-5M12 16V8M16 16v-3"/>',
    shield: '<path d="M12 3l8 3v6c0 4.5-3.4 8-8 9-4.6-1-8-4.5-8-9V6z"/><path d="M9 12l2 2 4-4"/>',
    users: '<circle cx="9" cy="8" r="3.2"/><path d="M3 20c0-3.3 2.7-6 6-6s6 2.7 6 6"/><path d="M16 5a3 3 0 0 1 0 6M18 14c2 .7 3 2.5 3 6"/>',
    sites: '<path d="M3 21V9l6-4v16M9 21V12h6v9M15 21V8l6 3v10M2 21h20"/>',
    bell: '<path d="M6 17V11a6 6 0 0 1 12 0v6l2 2H4z"/><path d="M10 21a2 2 0 0 0 4 0"/>',
    clock: '<circle cx="12" cy="12" r="9"/><path d="M12 7v5l3.5 2"/>',
    search: '<circle cx="11" cy="11" r="7"/><path d="M20 20l-4-4"/>',
    star: '<path d="M12 3l2.7 5.6 6.1.8-4.5 4.2 1.1 6-5.4-3-5.4 3 1.1-6L3.2 9.4l6.1-.8z"/>',
    chev: '<path d="M9 6l6 6-6 6"/>',
    menu: '<path d="M4 6h16M4 12h16M4 18h16"/>',
    moon: '<path d="M20 14.5A8 8 0 0 1 9.5 4 8 8 0 1 0 20 14.5z"/>',
    sun: '<circle cx="12" cy="12" r="4"/><path d="M12 2v2M12 20v2M4.9 4.9l1.4 1.4M17.7 17.7l1.4 1.4M2 12h2M20 12h2M4.9 19.1l1.4-1.4M17.7 6.3l1.4-1.4"/>',
    monitor: '<rect x="3" y="4" width="18" height="12" rx="2"/><path d="M8 20h8M12 16v4"/>',
    sliders: '<path d="M4 6h9M17 6h3M4 12h3M11 12h9M4 18h11M19 18h1"/><circle cx="15" cy="6" r="2"/><circle cx="9" cy="12" r="2"/><circle cx="17" cy="18" r="2"/>',
    dens: '<path d="M4 6h16M4 10h16M4 14h16M4 18h16"/>',
    info: '<circle cx="12" cy="12" r="9"/><path d="M12 11v5M12 8h.01"/>',
    lock: '<rect x="5" y="11" width="14" height="9" rx="2"/><path d="M8 11V8a4 4 0 0 1 8 0v3"/>',
    undo: '<path d="M9 14L4 9l5-5"/><path d="M4 9h10a6 6 0 0 1 0 12h-3"/>',
    sort: '<path d="M8 9l4-4 4 4M8 15l4 4 4-4"/>',
    sortup: '<path d="M8 10l4-4 4 4M12 6v12"/>',
    sortdown: '<path d="M8 14l4 4 4-4M12 18V6"/>',
    close: '<path d="M6 6l12 12M18 6L6 18"/>',
    dots: '<circle cx="5" cy="12" r="1.3"/><circle cx="12" cy="12" r="1.3"/><circle cx="19" cy="12" r="1.3"/>',
    user: '<circle cx="12" cy="8" r="4"/><path d="M4 21c0-4.4 3.6-8 8-8s8 3.6 8 8"/>',
    audit: '<rect x="5" y="4" width="14" height="17" rx="2"/><path d="M9 4h6v3H9z"/><path d="M9 12h6M9 16h4"/>',
    archive: '<path d="M3 4h18v4H3z"/><path d="M5 8v12h14V8"/><path d="M10 12h4"/>',
    building: '<path d="M4 21V4h10v17M14 9h6v12M2 21h20M8 8h2M8 12h2M8 16h2"/>',
    key: '<circle cx="8" cy="15" r="4"/><path d="M11 12l9-9M17 6l3 3M15 8l2 2"/>',
    doc: '<path d="M6 3h8l5 5v13H6z"/><path d="M14 3v5h5"/><path d="M9 13h7M9 17h5"/>',
    pulse: '<path d="M3 12h4l3-8 4 16 3-8h4"/>',
    alert: '<path d="M12 3l10 18H2z"/><path d="M12 10v5M12 18h.01"/>',
    filter: '<path d="M3 5h18l-7 8v6l-4 2v-8z"/>',
    plus: '<path d="M12 5v14M5 12h14"/>',
    trash: '<path d="M4 7h16M9 7V4h6v3M6 7l1 13h10l1-13"/>',
    bookmark: '<path d="M6 3h12v18l-6-4-6 4z"/>',
    logout: '<path d="M15 4h4v16h-4M10 8l-4 4 4 4M6 12h10"/>'
  };
  function ico(n, cls) { return '<svg class="ww-ico' + (cls ? ' ' + cls : '') + '" aria-hidden="true" focusable="false"><use href="#i-' + n + '"/></svg>'; }
  function sprite() {
    if (doc.getElementById('ww-sprite')) return;
    var s = '<svg id="ww-sprite" class="ww-sprite" aria-hidden="true" focusable="false"><defs>';
    for (var k in P) s += '<symbol id="i-' + k + '" viewBox="0 0 24 24">' + P[k] + '</symbol>';
    doc.body.insertAdjacentHTML('afterbegin', s + '</defs></svg>');
  }
  function esc(s) { return String(s).replace(/[&<>"]/g, function (c) { return { '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;' }[c]; }); }

  /* ---------- the one menu definition (label, icon, route); mirrors the Run 1 mockups ---------- */
  var STAFF = [
    { id: 'requests', label: 'Requests', icon: 'inbox', tile: 't1', items: [
      ['Requests', 'inbox', 'scr-wrq-queue.html'], ['Add a request', 'doc', 'scr-wrq-staff-add.html']] },
    { id: 'workorders', label: 'Work orders', icon: 'wrench', tile: 't2', items: [
      ['Work orders', 'wrench', 'scr-wom-list.html'], ['My work', 'check', 'scr-wom-my-work.html'],
      ['Approvals', 'shield', 'scr-wom-approval.html'], ['Checklists', 'doc', 'scr-chk-template-list.html'],
      ['Types', 'tag', 'scr-wom-type-list.html'], ['Priorities', 'clock', 'scr-wom-priority-list.html'],
      ['Reasons', 'doc', 'scr-wom-status-reasons.html'], ['Projects', 'cal', 'scr-prj-list.html']] },
    { id: 'assets', label: 'Assets', icon: 'box', tile: 't3', items: [
      ['Assets', 'box', 'scr-ast-asset-list.html'], ['Locations', 'pin', 'scr-ast-location-list.html'],
      ['Asset classes', 'tag', 'scr-ast-class-list.html'], ['Transfers', 'swap', 'scr-ast-transfer-list.html'],
      ['Data quality', 'check', 'scr-ast-dq-list.html'], ['Labels', 'label', 'scr-ast-label-print.html'],
      ['Scan', 'scan', 'scr-ast-scan.html'], ['Imports', 'upload', 'scr-ast-import-list.html']] },
    { id: 'scheduling', label: 'Scheduling', icon: 'cal', tile: 't4', items: [
      ['Board', 'cal', 'scr-pln-board.html'], ['Backlog', 'doc', 'scr-pln-backlog.html'],
      ['PM schedules', 'wrench', 'scr-pm-list.html'], ['Look-ahead', 'chart', 'scr-pm-lookahead.html'],
      ['Compliance', 'shield', 'scr-pm-compliance.html'], ['Inspections', 'check', 'scr-ins-tracker-list.html'],
      ['Availability', 'users', 'scr-pln-availability.html'], ['Freeze', 'lock', 'scr-pln-freeze.html'],
      ['Calendar', 'cal', 'scr-pln-calendar-exclusions.html'], ['Print', 'doc', 'scr-pln-print.html'],
      ['My day', 'user', 'scr-pln-myday.html']] },
    { id: 'parts', label: 'Parts', icon: 'gear', tile: 't5', items: [
      ['Parts', 'gear', 'scr-prt-list.html'], ['Storerooms', 'building', 'scr-stk-rooms.html'],
      ['Stock', 'box', 'scr-stk-ledger.html'], ['Counts', 'check', 'scr-cnt-list.html'],
      ['Calibration', 'pulse', 'scr-cal-list.html'], ['Vendors', 'building', 'scr-ven-list.html'],
      ['Requisitions', 'doc', 'scr-req-list.html'], ['Purchase orders', 'doc', 'scr-po-list.html'],
      ['Receiving', 'inbox', 'scr-rcv-list.html'], ['Parts to review', 'alert', 'scr-prt-review.html']] },
    { id: 'reports', label: 'Reports', icon: 'chart', tile: 't6', items: [
      ['Dashboards', 'chart', 'scr-rpt-home.html'], ['Report catalog', 'doc', 'scr-rpt-catalog.html'],
      ['Report builder', 'gear', 'scr-rpt-builder.html'], ['Saved reports', 'bookmark', 'scr-rpt-saved.html'],
      ['KPI library', 'pulse', 'scr-kpi-library.html'], ['Targets', 'check', 'scr-kpi-targets.html'],
      ['Schedules', 'clock', 'scr-rpt-schedules.html'], ['Data quality', 'alert', 'scr-rpt-dq.html'],
      ['Compliance', 'shield', 'scr-rpt-compliance.html'], ['Audit packets', 'archive', 'scr-rpt-packet.html'],
      ['API and webhooks', 'key', 'scr-api-docs.html'], ['Imports and exports', 'upload', 'scr-imp-catalog.html']] },
    { id: 'admin', label: 'Admin', icon: 'shield', tile: 't1', items: [
      ['Users and roles', 'users', 'scr-idn-user-list.html'], ['Sites and settings', 'sites', 'scr-plt-site-list.html'],
      ['Notification delivery', 'bell', 'scr-ntf-delivery-list.html'], ['Background jobs', 'clock', 'scr-plt-jobs-list.html'],
      ['Audit', 'audit', 'scr-aud-event-list.html'], ['Records', 'archive', 'scr-aud-policy-list.html'],
      ['Automation', 'gear', 'scr-aut-rule-list.html'], ['Clocks', 'clock', 'scr-clk-template-list.html'],
      ['Devices', 'gear', 'scr-dev-list.html'], ['Mobile settings', 'gear', 'scr-dev-settings.html'], ['Held entries', 'archive', 'scr-dev-quarantine.html']] }
  ];
  var OPERATOR = [
    { id: 'console', label: 'Operator console', icon: 'shield', tile: 't6', items: [
      ['Tenants', 'building', 'scr-plt-tenant-list.html'], ['Operator accounts', 'key', 'scr-plt-operator-list.html'],
      ['Templates', 'doc', 'scr-plt-template-list.html'], ['Operations', 'pulse', 'scr-plt-opsregister-list.html'],
      ['Sandboxes', 'box', 'scr-sbx-operator.html']] }
  ];
  [STAFF, OPERATOR].forEach(function (menu) {
    menu.forEach(function (m) {
      if (m.items) m.items = m.items.map(function (a) { return { label: a[0], icon: a[1], href: a[2], key: m.id + '/' + a[0], module: m.label }; });
    });
  });
  function findItem(key) {
    var hit = null;
    [STAFF, OPERATOR].forEach(function (menu) { menu.forEach(function (m) { (m.items || []).forEach(function (it) { if (it.key === key) hit = it; }); }); });
    return hit;
  }

  /* ---------- sample data (synthetic, from the Run 1 mockups) ---------- */
  var RECENT = [
    { label: 'AST-000142 Transfer pump 2', icon: 'box', href: 'scr-ast-asset-detail.html' },
    { label: 'IMP-0008 assets_ng1.csv', icon: 'upload', href: 'scr-ast-import-detail.html' },
    { label: 'TR-0007 Line 1 to Line 2', icon: 'swap', href: 'scr-ast-transfer-detail.html' }
  ];
  var EXTRA_PAGES = [
    { label: 'Notifications', icon: 'bell', href: 'scr-ntf-inbox-list.html', meta: 'Your inbox' },
    { label: 'My account', icon: 'user', href: 'scr-idn-account.html', meta: 'Account' },
    { label: 'Notification preferences', icon: 'sliders', href: 'scr-ntf-preferences.html', meta: 'Account' },
    { label: 'About Wrenchwell', icon: 'info', href: 'scr-plt-about.html', meta: 'Help' }
  ];
  var ASSETS = [
    { label: 'AST-000142 Transfer pump 2', meta: 'Asset, Northgate / Line 1', icon: 'box', href: 'scr-ast-asset-detail.html' },
    { label: 'AST-000143 Transfer pump 3', meta: 'Asset, Northgate / Line 1', icon: 'box', href: 'scr-ast-asset-detail.html' },
    { label: 'AST-000150 Coolant pump A', meta: 'Asset, Northgate / Line 2', icon: 'box', href: 'scr-ast-asset-detail.html' },
    { label: 'AST-000100 Pump skid 1', meta: 'Asset, Northgate / Line 1', icon: 'box', href: 'scr-ast-asset-detail.html' },
    { label: 'AST-000145 Motor 2', meta: 'Asset, Northgate / Line 1', icon: 'box', href: 'scr-ast-asset-detail.html' },
    { label: 'AST-000170 Pump 5', meta: 'Asset, Northgate / Line 1', icon: 'box', href: 'scr-ast-asset-detail.html' }
  ];
  var LABELS = [
    { label: 'K7Q2M9', meta: 'Asset AST-000142', icon: 'label', href: 'scr-ast-asset-detail.html' },
    { label: 'M3X8P1', meta: 'Asset AST-000143', icon: 'label', href: 'scr-ast-asset-detail.html' },
    { label: 'R5T2W7', meta: 'Asset AST-000150', icon: 'label', href: 'scr-ast-asset-detail.html' }
  ];
  var NOTIFS = [
    { text: 'Emergency: AST-000143 out of service', icon: 'alert', href: 'scr-ast-asset-detail.html', when: '5 min ago', exact: '2026-11-01 08:55 CST (America/Chicago)', iso: '2026-11-01T08:55-06:00', unread: true },
    { text: 'Transfer TR-0007 is waiting for your approval', icon: 'swap', href: 'scr-ast-transfer-detail.html', when: '1 hour ago', exact: '2026-11-01 07:58 CST (America/Chicago)', iso: '2026-11-01T07:58-06:00', unread: true },
    { text: 'Import IMP-0008 dry run finished: 3 rows need attention', icon: 'upload', href: 'scr-ast-import-detail.html', when: '2 days ago', exact: '2026-10-30 07:55 CDT (America/Chicago)', iso: '2026-10-30T07:55-05:00', unread: true },
    { text: 'Audit chain verified', icon: 'audit', href: 'scr-aud-seal-list.html', when: '3 days ago', exact: '2026-10-29 02:05 CDT (America/Chicago)', iso: '2026-10-29T02:05-05:00', unread: false }
  ];
  function unread() { return NOTIFS.filter(function (n) { return n.unread; }).length; }

  /* ---------- per-person preferences (mockup: browser copy only; built app: server store, rule 9.12) ---------- */
  var KEY = 'ww.mockprefs.v2';
  var prefs = (function () {
    var d = { rail: false, groups: {}, favs: ['assets/Imports', 'assets/Locations'], density: 'comfortable', text: 16, theme: 'light' };
    try { var s = JSON.parse(localStorage.getItem(KEY) || '{}'); for (var k in s) d[k] = s[k]; } catch (e) { /* storage blocked */ }
    return d;
  })();
  function save() { try { localStorage.setItem(KEY, JSON.stringify(prefs)); } catch (e) { /* storage blocked */ } }
  var mqDark = window.matchMedia ? window.matchMedia('(prefers-color-scheme: dark)') : null;
  var mqSmall = window.matchMedia ? window.matchMedia('(max-width: 760px)') : { matches: false };
  function applyView() {
    var dark = prefs.theme === 'dark' || (prefs.theme === 'device' && mqDark && mqDark.matches);
    root.classList.toggle('ww-dark', !!dark);
    root.classList.toggle('ww-compact', prefs.density === 'compact');
    root.style.setProperty('--ww-fs', prefs.text + 'px');
    doc.querySelectorAll('input[data-ww-pref]').forEach(function (r) { r.checked = String(prefs[r.getAttribute('data-ww-pref')]) === r.value; });
  }
  applyView();
  if (mqDark && mqDark.addEventListener) mqDark.addEventListener('change', applyView);

  var IS_MAC = /Mac|iPhone|iPad/.test(navigator.platform || navigator.userAgent || '');
  var seq = 0, INST = [], dirty = false;

  /* ---------- menu ---------- */
  function tile(m) { return '<span class="ww-tile ww-tile--' + m.tile + '">' + ico(m.icon) + '</span>'; }
  function rowHTML(it, current) {
    var fav = prefs.favs.indexOf(it.key) >= 0;
    return '<li class="ww-menu-row"><a class="ww-mi ww-mi--sub" href="' + it.href + '"' + (current ? ' aria-current="page"' : '') + '>' + ico(it.icon) +
      '<span class="ww-mi-lbl">' + esc(it.label) + '</span></a><button type="button" class="ww-star" aria-pressed="' + fav + '" aria-label="Favorite: ' + esc(it.label) +
      '" title="Pin to favorites" data-ww-star="' + it.key + '">' + ico('star', 'ww-ico--md') + '</button></li>';
  }
  function menuHTML(o) {
    var menu = o.area === 'operator' ? OPERATOR : STAFF;
    var activeKey = o.group + '/' + o.active, h = '<nav class="ww-menunav" aria-label="Main menu">';
    var keys = []; menu.forEach(function (m) { (m.items || []).forEach(function (it) { keys.push(it.key); }); });
    var favs = prefs.favs.filter(function (k) { return keys.indexOf(k) >= 0; }).map(findItem);
    h += '<span class="ww-menu-sec" id="' + o.id + '-fav">Favorites</span><ul class="ww-menu" aria-labelledby="' + o.id + '-fav">';
    if (!favs.length) h += '<li class="ww-menu-empty">Star a page to pin it here.</li>';
    favs.forEach(function (it) { h += rowHTML(it, false); });
    h += '</ul><div class="ww-menu-secgap"></div>';
    if (o.area !== 'operator') {
      h += '<span class="ww-menu-sec" id="' + o.id + '-rec">Recent</span><ul class="ww-menu" aria-labelledby="' + o.id + '-rec">';
      RECENT.forEach(function (r) { h += '<li class="ww-menu-row"><a class="ww-mi ww-mi--sub" href="' + r.href + '">' + ico(r.icon) + '<span class="ww-mi-lbl">' + esc(r.label) + '</span></a></li>'; });
      h += '</ul><div class="ww-menu-secgap"></div>';
    }
    h += '<ul class="ww-menu">';
    menu.forEach(function (m) {
      if (m.later) {
        h += '<li><span class="ww-mi ww-mi--later">' + tile(m) + '<span class="ww-mi-lbl">' + esc(m.label) + '<span class="ww-sr"> (later run)</span></span><span class="ww-later" aria-hidden="true">Later run</span></span></li>';
        return;
      }
      var open = !!o.open[m.id], gid = o.id + '-g-' + m.id;
      h += '<li><button type="button" class="ww-mi ww-mi--group" aria-expanded="' + open + '" aria-controls="' + gid + '" data-ww-group="' + m.id + '">' + tile(m) +
        '<span class="ww-mi-lbl">' + esc(m.label) + '</span>' + ico('chev', 'ww-chev') + '</button><ul class="ww-menu-sub" id="' + gid + '"' + (open ? '' : ' hidden') + '>';
      m.items.forEach(function (it) { h += rowHTML(it, it.key === activeKey); });
      h += '</ul></li>';
    });
    h += '</ul>';
    if (o.note !== 'off') {
      h += '<p class="mock-aid ww-menu-note">' + (o.area === 'operator'
        ? 'Operator console: registry, health and counts only. No tenant business data is reachable from here.'
        : 'Modules the signed-in role cannot use are not shown in the product.') + '</p>';
    }
    return h + '</nav>';
  }
  function sideHTML(o, extra) {
    return '<aside class="ww-side' + (extra || '') + (o.rail ? ' is-rail' : '') + '" id="' + o.id + '-side" data-ww-inst="' + o.idx + '">' + menuHTML(o) + '</aside>';
  }
  function renderMenus() {
    INST.forEach(function (o) {
      if (!o.side) return;
      o.side.innerHTML = menuHTML(o);
      if (o.tip) {
        var tipped = o.side.querySelectorAll('.ww-menu-sub .ww-mi, .ww-mi');
        for (var i = 0; i < tipped.length; i++) {
          var l = tipped[i].querySelector('.ww-mi-lbl');
          if (l && l.firstChild && l.firstChild.nodeValue === o.tip) { tipped[i].classList.add('is-tip'); break; }
        }
      }
    });
  }

  /* ---------- top bar, popovers ---------- */
  function bellName(n) { return n ? 'Notifications, ' + n + ' unread' : 'Notifications'; }
  function bellInner(o, list) {
    var n = list.filter(function (x) { return x.unread; }).length;
    var h = '<div class="ww-pop-head"><h2 id="' + o.id + '-bell-h" tabindex="-1">Notifications</h2>' +
      (n ? '<button type="button" class="ww-btn ww-btn--text ww-btn-sm" data-ww-act="markread">Mark all read</button>' : '') + '</div>';
    if (!list.length || (o.emptyWhenRead && !n)) {
      h += '<div class="ww-pop-empty">' + ico('bell', 'ww-ico--lg') + '<b>No notifications</b>New notifications for you appear here.</div>';
    } else {
      h += '<ul class="ww-notif">';
      list.forEach(function (x) {
        h += '<li' + (x.unread ? ' class="is-unread"' : '') + '>' + ico(x.icon) + '<div><a class="ww-notif-t" href="' + x.href + '">' + (x.unread ? '<span class="ww-sr">Unread: </span>' : '') +
          esc(x.text) + '</a><time class="ww-notif-when" datetime="' + x.iso + '" title="' + x.exact + '">' + x.when + '</time></div></li>';
      });
      h += '</ul>';
    }
    return h + '<div class="ww-pop-foot"><a href="scr-ntf-inbox-list.html">Open the full inbox</a></div>';
  }
  function bellPop(o, isStatic, empty) {
    return '<div class="ww-pop' + (isStatic ? ' is-static' : '') + '" id="' + o.id + '-bell" role="dialog" aria-labelledby="' + o.id + '-bell-h" data-ww-bellpop="' + o.id + '"' +
      (empty ? ' data-empty="true"' : '') + (isStatic ? '' : ' hidden') + '>' + bellInner(o, empty ? [] : NOTIFS) + '</div>';
  }
  function seg(o, legend, pref, opts) {
    var h = '<fieldset><legend>' + legend + '</legend><div class="ww-seg">';
    opts.forEach(function (a) {
      h += '<label><input type="radio" name="' + o.id + '-' + pref + '" value="' + a[0] + '" data-ww-pref="' + pref + '"' + (String(prefs[pref]) === a[0] ? ' checked' : '') + '>' + a[1] + '</label>';
    });
    return h + '</div></fieldset>';
  }
  function viewPop(o, isStatic) {
    return '<div class="ww-pop ww-viewopts' + (isStatic ? ' is-static' : '') + '" id="' + o.id + '-view" role="dialog" aria-labelledby="' + o.id + '-view-h"' + (isStatic ? '' : ' hidden') + '>' +
      '<div class="ww-pop-head"><h2 id="' + o.id + '-view-h" tabindex="-1">View options</h2></div>' +
      seg(o, 'Row density', 'density', [['comfortable', ico('dens', 'ww-ico--sm') + 'Comfortable'], ['compact', ico('menu', 'ww-ico--sm') + 'Compact']]) +
      seg(o, 'Text size (px)', 'text', [14, 15, 16, 18, 20].map(function (n) { return [String(n), '<span style="font-size:' + n + 'px">' + n + '</span>']; })) +
      seg(o, 'Colours', 'theme', [['light', ico('sun', 'ww-ico--sm') + 'Light'], ['dark', ico('moon', 'ww-ico--sm') + 'Dark'], ['device', ico('monitor', 'ww-ico--sm') + 'Follow device']]) +
      '<p class="ww-hint" style="margin:0">Applies at once and is remembered for you.</p></div>';
  }
  function topHTML(o) {
    var staff = o.area !== 'operator', n = unread(), k = IS_MAC ? 'Cmd K' : 'Ctrl K';
    var h = '<header class="ww-top' + (o.demo ? ' ww-top--demo' : '') + '">' +
      '<button type="button" class="ww-iconbtn ww-menubtn" aria-label="Menu" aria-expanded="' + (mqSmall.matches ? 'false' : String(!prefs.rail)) + '"' +
      (o.demo ? '' : ' aria-controls="' + o.id + '-side"') + ' title="Full menu or icon menu" data-ww-act="menu">' + ico('menu') + '</button>' +
      '<a class="ww-brandname" href="#main">Wrenchwell</a>';
    if (!staff) h += '<span class="ww-area-tag">Operator console</span>';
    else h += '<button type="button" class="ww-find" data-ww-act="find" aria-haspopup="dialog" aria-label="Find pages, assets, label codes" aria-keyshortcuts="Control+K Meta+K">' +
      ico('search') + '<span class="ww-find-txt">Find pages, assets, label codes</span><kbd class="ww-kbd">' + k + '</kbd></button>';
    h += '<span class="ww-spacer"></span>';
    if (staff) h += '<span class="ww-site-pick"><label for="' + o.id + '-site">Site</label><select id="' + o.id + '-site" class="ww-select" style="width:auto;min-height:36px"><option>Northgate Plant (NG1)</option><option>Riverside Depot (RD2)</option></select></span>';
    h += '<span class="ww-popwrap"><button type="button" class="ww-iconbtn" data-ww-act="pop" aria-label="View options" aria-expanded="false" aria-controls="' + o.id + '-view">' + ico('sliders') + '</button>' + viewPop(o, false) + '</span>';
    if (staff) h += '<span class="ww-popwrap"><button type="button" class="ww-iconbtn" data-ww-act="pop" data-ww-bell aria-label="' + bellName(n) + '" aria-expanded="false" aria-controls="' + o.id + '-bell">' +
      ico('bell') + '<span class="ww-count" aria-hidden="true"' + (n ? '' : ' hidden') + '>' + n + '</span></button>' + bellPop(o, false, false) + '</span>';
    h += staff
      ? '<span class="ww-user"><span class="ww-uname">' + esc(o.user || 'Pat Planner (Planner)') + '</span><a class="ww-iconbtn" href="scr-idn-account.html" aria-label="My account">' + ico('user') + '</a></span>'
      : '<span class="ww-user"><span class="ww-uname">' + esc(o.user || 'Olga Operator (Console administrator)') + '</span><a class="ww-iconbtn" href="scr-idn-signin.html" aria-label="Operator sign-out">' + ico('logout') + '</a></span>';
    return h + '</header>';
  }
  function updateBells() {
    var n = unread();
    doc.querySelectorAll('[data-ww-bell]').forEach(function (b) {
      b.setAttribute('aria-label', bellName(n));
      var c = b.querySelector('.ww-count'); c.textContent = n; c.hidden = !n;
    });
    doc.querySelectorAll('[data-ww-bellpop]').forEach(function (p) {
      if (p.getAttribute('data-empty') === 'true') return;
      p.innerHTML = bellInner({ id: p.getAttribute('data-ww-bellpop') }, NOTIFS);
    });
  }

  /* ---------- quick find (rule 9.2; mockup registry: pages, assets, label codes) ---------- */
  function qfHTML(o, isStatic, q) {
    var id = o.id + '-qf';
    return '<div class="ww-overlay' + (isStatic ? ' is-static' : '') + '" data-ww-qf' + (isStatic ? ' data-static="true"' : ' hidden') + '>' +
      '<div class="ww-qf" role="dialog" aria-modal="' + !isStatic + '" aria-label="Quick find">' +
      '<div class="ww-qf-in">' + ico('search') + '<input type="text" role="combobox" aria-expanded="true" aria-controls="' + id + '-lb" aria-autocomplete="list" aria-label="Find pages, assets, label codes"' +
      ' placeholder="Type a page, asset or label code" autocomplete="off" spellcheck="false" value="' + esc(q || '') + '"><kbd class="ww-kbd">Esc</kbd></div>' +
      '<div class="ww-qf-res" data-lb="' + id + '-lb"></div>' +
      '<p class="ww-qf-foot"><span><kbd class="ww-kbd">&uarr;</kbd> <kbd class="ww-kbd">&darr;</kbd> move</span><span><kbd class="ww-kbd">Enter</kbd> open</span>' +
      '<span><kbd class="ww-kbd">Esc</kbd> close</span><span>Only records you may open are listed.</span></p></div></div>';
  }
  function pages() {
    var out = [];
    STAFF.forEach(function (m) { (m.items || []).forEach(function (it) { out.push({ label: it.label, meta: m.label, icon: it.icon, href: it.href }); }); });
    return out.concat(EXTRA_PAGES);
  }
  function qfRender(ov) {
    var input = ov.querySelector('input'), res = ov.querySelector('.ww-qf-res'), lb = res.getAttribute('data-lb');
    var q = input.value.trim().toLowerCase(), cap = q ? 8 : 4, n = 0, h = '';
    [['Pages', pages(), null], ['Assets', ASSETS, 'scr-ast-asset-list.html'], ['Label codes', LABELS, null]].forEach(function (g, gi) {
      var hits = g[1].filter(function (x) { return !q || (x.label + ' ' + (x.meta || '')).toLowerCase().indexOf(q) >= 0; });
      if (!hits.length) return;
      h += '<div role="group" aria-labelledby="' + lb + '-g' + gi + '"><div class="ww-qf-grp" id="' + lb + '-g' + gi + '">' + g[0] + '</div>';
      hits.slice(0, cap).forEach(function (x) {
        h += '<div class="ww-qf-opt" role="option" id="' + lb + '-o' + (n++) + '" aria-selected="false" data-href="' + x.href + '">' + ico(x.icon) + '<span>' + esc(x.label) + '</span>' +
          (x.meta ? '<span class="ww-qf-meta">' + esc(x.meta) + '</span>' : '') + '</div>';
      });
      if (g[2]) h += '<div class="ww-qf-opt ww-qf-all" role="option" id="' + lb + '-o' + (n++) + '" aria-selected="false" data-href="' + g[2] + '">' + ico('search', 'ww-ico--sm') + '<span>Show all matching ' + g[0].toLowerCase() + '</span></div>';
      h += '</div>';
    });
    if (!n) {
      res.innerHTML = '<p class="ww-qf-none" role="status">Nothing found. Try a different word.</p>';
      input.setAttribute('aria-expanded', 'false'); input.removeAttribute('aria-activedescendant');
      return;
    }
    input.setAttribute('aria-expanded', 'true');
    res.innerHTML = '<div role="listbox" id="' + lb + '" aria-label="Quick find results">' + h + '</div>';
    qfSelect(ov, 0);
  }
  function qfSelect(ov, i) {
    var opts = ov.querySelectorAll('.ww-qf-opt'), input = ov.querySelector('input');
    if (!opts.length) return;
    i = (i + opts.length) % opts.length;
    opts.forEach(function (op, j) { op.setAttribute('aria-selected', String(j === i)); });
    input.setAttribute('aria-activedescendant', opts[i].id);
    ov.setAttribute('data-sel', i);
    if (opts[i].scrollIntoView && !ov.hasAttribute('data-static')) opts[i].scrollIntoView({ block: 'nearest' });
  }
  var qfTimer, opener = null;
  function mainQf() { return doc.querySelector('[data-ww-qf]:not([data-static])'); }
  function openQf() {
    var ov = mainQf(); if (!ov) return;
    closePops();
    opener = doc.activeElement;
    ov.hidden = false; ov.querySelector('input').value = ''; qfRender(ov);
    ov.querySelector('input').focus();
  }
  function closeQf() { var ov = mainQf(); if (ov && !ov.hidden) { ov.hidden = true; if (opener && opener.focus) opener.focus(); } }

  /* ---------- toast, session band, unsaved dialog, live region ---------- */
  function ensureGlobals() {
    if (doc.getElementById('ww-toast')) return;
    doc.body.insertAdjacentHTML('beforeend',
      '<div class="ww-sessionband" id="ww-session" role="region" aria-label="Session warning" hidden>' + ico('clock') + '<span id="ww-session-msg"></span>' +
      '<button type="button" class="ww-btn" data-ww-act="stay" id="ww-session-btn">Stay signed in</button></div>' +
      '<div class="ww-overlay" data-ww-leave hidden><div class="ww-dialog" role="alertdialog" aria-modal="true" aria-labelledby="ww-leave-h" aria-describedby="ww-leave-p">' +
      '<h2 id="ww-leave-h">Leave this page?</h2><p id="ww-leave-p">Your changes will be lost.</p><div class="ww-dialog-actions">' +
      '<button type="button" class="ww-btn ww-btn--primary" data-ww-act="keep">Keep editing</button><button type="button" class="ww-btn ww-btn--danger" data-ww-act="leave">Leave and discard</button></div></div></div>' +
      '<div class="ww-toastregion" role="status" aria-live="polite"><div class="ww-toast" id="ww-toast" hidden><span class="ww-toast-msg"></span>' +
      '<button type="button" class="ww-toast-undo" data-ww-act="undo" hidden>' + ico('undo', 'ww-ico--sm') + 'Undo</button></div></div>' +
      '<div class="ww-sr" id="ww-live" aria-live="polite"></div>');
  }
  var toastTimer, undoFn = null;
  function toast(msg, undo) {
    ensureGlobals();
    var t = doc.getElementById('ww-toast');
    t.querySelector('.ww-toast-msg').textContent = msg;
    undoFn = typeof undo === 'function' ? undo : null;
    t.querySelector('.ww-toast-undo').hidden = !undoFn;
    t.hidden = false;
    clearTimeout(toastTimer); toastTimer = setTimeout(hideToast, undoFn ? 9000 : 4000);
  }
  function hideToast() {
    var t = doc.getElementById('ww-toast');
    if (t.contains(doc.activeElement)) { toastTimer = setTimeout(hideToast, 2000); return; }
    t.hidden = true; undoFn = null;
  }
  function announce(m) { var l = doc.getElementById('ww-live'); if (l) { l.textContent = ''; setTimeout(function () { l.textContent = m; }, 50); } }
  var sessTimer, sessLeft = 0, sessFailed = false;
  function sessMsg() {
    return sessFailed
      ? 'We could not keep you signed in. You will be signed out in ' + sessLeft + ' seconds. Try again, or copy any unsaved text.'
      : 'You will be signed out in ' + sessLeft + ' seconds because of inactivity.';
  }
  function sessPaint() {
    var m = doc.getElementById('ww-session-msg');
    m.innerHTML = esc(sessMsg()).replace(String(sessLeft) + ' seconds', '<span class="ww-cd">' + sessLeft + '</span> seconds');
    doc.getElementById('ww-session').classList.toggle('is-failed', sessFailed);
    doc.getElementById('ww-session-btn').textContent = sessFailed ? 'Try again' : 'Stay signed in';
  }
  function startSession(sec) {
    ensureGlobals();
    sessLeft = sec || 120; sessFailed = false;
    doc.getElementById('ww-session').hidden = false; sessPaint(); announce(sessMsg());
    clearInterval(sessTimer);
    sessTimer = setInterval(function () {
      sessLeft--; sessPaint();
      if ([60, 30, 10].indexOf(sessLeft) >= 0) announce(sessMsg());
      if (sessLeft <= 0) {
        clearInterval(sessTimer); dirty = false;
        location.href = 'scr-idn-signin.html?reason=idle&return=' + encodeURIComponent(location.pathname.split('/').pop());
      }
    }, 1000);
  }
  var failNext = false;
  function stay() {
    if (failNext) { failNext = false; sessFailed = true; sessPaint(); announce(sessMsg()); return; }
    clearInterval(sessTimer); doc.getElementById('ww-session').hidden = true; sessFailed = false;
    toast('You stay signed in.');
  }
  function setDirty(v) {
    dirty = !!v;
    doc.querySelectorAll('[data-ww-dirty-tag]').forEach(function (el) { el.hidden = !dirty; });
  }
  var pendingHref = null, leaveOpener = null;
  function askLeave(href) {
    var ov = doc.querySelector('[data-ww-leave]'); pendingHref = href; leaveOpener = doc.activeElement;
    ov.hidden = false; ov.querySelector('[data-ww-act="keep"]').focus();
  }
  function closeLeave() {
    var ov = doc.querySelector('[data-ww-leave]'); if (!ov || ov.hidden) return false;
    ov.hidden = true; pendingHref = null; if (leaveOpener && leaveOpener.focus) leaveOpener.focus(); return true;
  }
  function go(href) {
    if (!href) return;
    if (dirty) { closeQf(); askLeave(href); return; }
    location.href = href;
  }

  /* ---------- behaviour ---------- */
  function appOf() { return doc.querySelector('.ww-app.ww-std'); }
  function applyRail() {
    var app = appOf(), main = INST.filter(function (o) { return o.main; })[0];
    if (app) app.classList.toggle('is-rail', !!prefs.rail);
    if (main && main.side) main.side.classList.toggle('is-rail', !!prefs.rail);
  }
  function toggleMenu(btn) {
    var app = appOf(); if (!app) return;
    if (mqSmall.matches) {
      var open = !app.classList.contains('is-menu-open');
      app.classList.toggle('is-menu-open', open);
      doc.querySelectorAll('.ww-menubtn').forEach(function (b) { b.setAttribute('aria-expanded', String(open)); });
    } else {
      prefs.rail = !prefs.rail; save(); applyRail();
      doc.querySelectorAll('.ww-menubtn').forEach(function (b) { b.setAttribute('aria-expanded', String(!prefs.rail)); });
    }
    if (btn) btn.focus();
  }
  function instOf(el) { var s = el.closest('[data-ww-inst]'); return s ? INST[+s.getAttribute('data-ww-inst')] : null; }
  function toggleGroup(btn) {
    var open = btn.getAttribute('aria-expanded') !== 'true', id = btn.getAttribute('data-ww-group'), o = instOf(btn);
    btn.setAttribute('aria-expanded', String(open));
    doc.getElementById(btn.getAttribute('aria-controls')).hidden = !open;
    if (o) { o.open[id] = open; if (o.main) { prefs.groups[id] = open; save(); } }
  }
  function toggleFav(key, btn) {
    var it = findItem(key), i = prefs.favs.indexOf(key), side = btn.closest('[data-ww-inst]');
    if (i >= 0) {
      prefs.favs.splice(i, 1);
      toast('Removed ' + it.label + ' from favorites.', function () { prefs.favs.splice(Math.min(i, prefs.favs.length), 0, key); save(); renderMenus(); });
    } else { prefs.favs.push(key); toast('Added ' + it.label + ' to favorites.'); }
    save(); renderMenus();
    var again = side && (side.querySelector('.ww-menu-sub [data-ww-star="' + key + '"]') || side.querySelector('[data-ww-star="' + key + '"]'));
    if (again) again.focus();
  }
  function markRead() {
    var was = NOTIFS.map(function (n) { return n.unread; }), count = unread();
    NOTIFS.forEach(function (n) { n.unread = false; }); updateBells();
    var h = doc.querySelector('.ww-pop:not([hidden]) h2[id$="-bell-h"]'); if (h) h.focus();
    toast(count + ' notifications marked read.', function () { NOTIFS.forEach(function (n, j) { n.unread = was[j]; }); updateBells(); });
  }
  var openPop = null;
  function closePops(target) {
    doc.querySelectorAll('.ww-pop:not(.is-static)').forEach(function (p) {
      if (p.hidden || (target && p.parentNode.contains(target))) return;
      p.hidden = true;
      var b = p.parentNode.querySelector('[aria-controls="' + p.id + '"]'); if (b) b.setAttribute('aria-expanded', 'false');
    });
  }
  function togglePop(btn) {
    var pop = doc.getElementById(btn.getAttribute('aria-controls')), show = pop.hidden;
    closePops();
    if (!show) { openPop = null; return; }
    pop.hidden = false; btn.setAttribute('aria-expanded', 'true'); openPop = { pop: pop, btn: btn };
    var f = pop.querySelector('h2[tabindex]'); if (f) f.focus();
  }
  function trap(e, box) {
    var f = Array.prototype.filter.call(box.querySelectorAll('a[href],button:not([disabled]),input,select,textarea,[tabindex="0"]'), function (x) { return x.offsetParent !== null; });
    if (!f.length) return;
    var first = f[0], last = f[f.length - 1];
    if (e.shiftKey && doc.activeElement === first) { e.preventDefault(); last.focus(); }
    else if (!e.shiftKey && doc.activeElement === last) { e.preventDefault(); first.focus(); }
  }
  function leavesPage(a) {
    var href = a.getAttribute('href') || '';
    return href && href.charAt(0) !== '#' && a.target !== '_blank' && !a.hasAttribute('download');
  }
  var wired = false;
  function wire() {
    if (wired) return; wired = true;
    doc.addEventListener('click', function (e) {
      var t = e.target, a;
      if (!t.closest) return;
      closePops(t);
      if ((a = t.closest('[data-ww-star]'))) { toggleFav(a.getAttribute('data-ww-star'), a); return; }
      if ((a = t.closest('[data-ww-group]'))) { toggleGroup(a); return; }
      if ((a = t.closest('[data-ww-act]'))) {
        var act = a.getAttribute('data-ww-act');
        if (act === 'menu') toggleMenu(a);
        else if (act === 'find') openQf();
        else if (act === 'pop') togglePop(a);
        else if (act === 'markread') markRead();
        else if (act === 'stay') stay();
        else if (act === 'keep') closeLeave();
        else if (act === 'leave') { var h = pendingHref; dirty = false; closeLeave(); location.href = h; }
        else if (act === 'undo') { var fn = undoFn; doc.getElementById('ww-toast').hidden = true; undoFn = null; if (fn) { fn(); toast('Undone.'); } }
        return;
      }
      if ((a = t.closest('.ww-qf-opt'))) { go(a.getAttribute('data-href')); return; }
      if (t.hasAttribute && t.hasAttribute('data-ww-qf') && !t.hasAttribute('data-static')) { closeQf(); return; }
      if (dirty && (a = t.closest('a[href]')) && leavesPage(a)) { e.preventDefault(); askLeave(a.href); }
    });
    doc.addEventListener('keydown', function (e) {
      if ((e.ctrlKey || e.metaKey) && (e.key === 'k' || e.key === 'K') && mainQf()) { e.preventDefault(); openQf(); return; }
      var leave = doc.querySelector('[data-ww-leave]:not([hidden])'), qf = mainQf();
      var qfOpen = qf && !qf.hidden;
      if (e.key === 'Escape') {
        if (leave) { closeLeave(); return; }
        if (qfOpen) { closeQf(); return; }
        if (openPop && !openPop.pop.hidden) { closePops(); openPop.btn.focus(); openPop = null; }
        return;
      }
      if (e.key === 'Tab') { if (leave) trap(e, leave); else if (qfOpen) trap(e, qf); }
      var inp = e.target.closest && e.target.closest('[data-ww-qf] input');
      if (inp) {
        var ov = inp.closest('[data-ww-qf]'), sel = +(ov.getAttribute('data-sel') || 0);
        if (e.key === 'ArrowDown') { e.preventDefault(); qfSelect(ov, sel + 1); }
        else if (e.key === 'ArrowUp') { e.preventDefault(); qfSelect(ov, sel - 1); }
        else if (e.key === 'Enter') { e.preventDefault(); var op = ov.querySelectorAll('.ww-qf-opt')[sel]; if (op) go(op.getAttribute('data-href')); }
      }
    });
    doc.addEventListener('input', function (e) {
      var t = e.target;
      if (t.closest('[data-ww-qf]')) { var ov = t.closest('[data-ww-qf]'); clearTimeout(qfTimer); qfTimer = setTimeout(function () { qfRender(ov); }, 250); return; }
      if (t.closest('main') && !t.closest('[data-ww-noguard]')) setDirty(true);
    });
    doc.addEventListener('change', function (e) {
      var t = e.target;
      if (t.hasAttribute && t.hasAttribute('data-ww-pref')) {
        var k = t.getAttribute('data-ww-pref'); prefs[k] = k === 'text' ? +t.value : t.value; save(); applyView();
      }
    });
    window.addEventListener('beforeunload', function (e) { if (dirty) { e.preventDefault(); e.returnValue = ''; } });
    if (mqSmall.addEventListener) mqSmall.addEventListener('change', function () {
      var app = appOf(); if (app) app.classList.remove('is-menu-open');
      doc.querySelectorAll('.ww-menubtn').forEach(function (b) { b.setAttribute('aria-expanded', String(mqSmall.matches ? false : !prefs.rail)); });
    });
  }

  /* ---------- init ---------- */
  function opts(el) {
    var d = el.dataset, o = { id: 'ww' + (++seq), idx: INST.length, active: d.active || '', group: d.group || '', area: d.area || 'staff', user: d.user, note: d.note, tip: d.tip, open: {} };
    return o;
  }
  function initShell(ph) {
    var o = opts(ph); o.main = true; o.rail = !!prefs.rail;
    for (var g in prefs.groups) o.open[g] = prefs.groups[g];
    if (o.group) o.open[o.group] = true;
    var app = ph.closest('.ww-app');
    if (app) { app.classList.add('ww-std'); app.classList.toggle('is-rail', o.rail); }
    ph.insertAdjacentHTML('beforebegin', topHTML(o) + sideHTML(o, ''));
    ph.parentNode.removeChild(ph);
    o.side = doc.getElementById(o.id + '-side'); INST.push(o);
    ensureGlobals();
    if (o.area !== 'operator') doc.body.insertAdjacentHTML('beforeend', qfHTML(o, false, ''));
  }
  function initPart(el) {
    var kind = el.getAttribute('data-ww-shell-part'), o = opts(el);
    o.demo = true; el.setAttribute('data-ww-noguard', ''); el.removeAttribute('data-ww-shell-part');
    if (kind === 'menu') {
      o.rail = el.dataset.rail === 'true';
      if (o.group) o.open[o.group] = true;
      (el.dataset.open || '').split(',').forEach(function (g) { if (g) o.open[g.trim()] = true; });
      el.innerHTML = sideHTML(o, ' ww-side--demo'); o.side = el.firstChild; INST.push(o); renderMenus();
    } else if (kind === 'top') el.innerHTML = topHTML(o);
    else if (kind === 'bell') el.innerHTML = bellPop(o, true, el.dataset.empty === 'true');
    else if (kind === 'viewoptions') el.innerHTML = viewPop(o, true);
    else if (kind === 'quickfind') { el.innerHTML = qfHTML(o, true, el.dataset.query); qfRender(el.querySelector('[data-ww-qf]')); }
  }
  function moveBand() {
    var band = doc.getElementById('ww-session'), main = doc.getElementById('main');
    if (band && main && band.parentNode !== main) { band.classList.add('is-inmain'); main.insertBefore(band, main.firstChild); }
  }
  function run() {
    if (!doc.body) return;
    sprite(); wire();
    doc.querySelectorAll('[data-ww-shell]').forEach(initShell);
    doc.querySelectorAll('[data-ww-shell-part]').forEach(initPart);
    applyView();
  }
  run();
  if (doc.readyState === 'loading') doc.addEventListener('DOMContentLoaded', function () { run(); moveBand(); });
  else moveBand();

  window.WWShell = {
    toast: toast, startSession: startSession, failKeepAlive: function () { failNext = true; },
    setDirty: setDirty, saved: function (m) { setDirty(false); toast(m || 'Saved.'); },
    openQuickFind: openQf, prefs: prefs, applyView: function () { save(); applyView(); }
  };
})();
