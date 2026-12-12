/**
 * UX1 Round B strings of the audit and records screens (UI Standard v2 rules 9.3, 9.4, 9.6, 9.10). The Run 1 wording of
 * these screens stays in core/i18n.ts; only what the usability standard adds lives here.
 */
export const rx = {
  /** Row-count nouns ("Showing 20 of 134 audit events"). */
  noun: {
    events: 'audit events', securityEvents: 'security events', days: 'days', seals: 'seals', policies: 'policy rows', types: 'record types',
    versions: 'versions', proposals: 'proposals', stamps: 'records', holds: 'legal holds', purge: 'purge policies', exports: 'exports',
  },
  /** Main action disabled for the role (rule 9.4): the reason beside the button. */
  why: {
    exportTrail: 'Read only for your role. Ask an administrator to export the audit trail.',
    exportRecord: 'Read only for your role. Ask an administrator to export this record.',
    exportCsv: 'View only for your role. Ask an auditor to export security events.',
    newVersion: 'Read only for your role. Ask an administrator to create an override version.',
    createVersion: 'Read only for your role. Ask an administrator to create a new version.',
    placeHold: 'Read only for your role. Ask an administrator to place a hold.',
    releaseHold: 'Read only for your role. Ask an administrator to place or release holds.',
    purgeAdd: 'Read only for your role. Ask an administrator to create a purge policy.',
  },
  /** Applied-filter chip values that have no option label of their own. */
  chip: { period: 'Period', periodLast30: 'Last 30 days', periodRange: '{from} to {to}', from: 'From', to: 'To' },
  /** Save confirmations (rule 9.10) where Run 1 had none. */
  purgeDraftSaved: 'Purge policy draft for {type} saved.',
};
