import { lbl } from '../../core/strings/labels';

/** Sidebar links of the Assets group added by R5b, each shown only with its permission. */
export const LABEL_NAV = [
  { label: lbl.nav.labels, link: '/assets/labels', permission: 'labels.view', exact: false },
  { label: lbl.nav.scan, link: '/assets/scan', permission: 'assets.view', exact: false },
];
