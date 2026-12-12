/**
 * User-facing strings for round R4 structure: locations, location types, asset classes, criticality (Standards Guide
 * C4). English only and USD only by decision P3; whole sentences with named placeholders ({name}), filled with fmt().
 * Wording follows the mockups scr-ast-location-list/add/detail and scr-ast-class-list/form.
 */
export const loc = {
  nav: { assets: 'Assets', locations: 'Locations', classes: 'Asset classes', locationTypes: 'Location types', criticality: 'Criticality scale' },
  common: {
    open: 'Open', closed: 'Closed', active: 'Active', retired: 'Retired', inactive: 'Inactive', dash: '-', none: 'None', yes: 'Yes', no: 'No',
    fixFields: 'Fix {count} fields before saving', fixBelow: 'Fix the fields marked below.', saved: 'Saved.', cancel: 'Cancel', save: 'Save',
    reason: 'Reason', reasonForChange: 'Reason for change', note: 'Note for the audit trail', loadingWhat: 'Loading {what}...', tooLong: 'Use {max} characters or fewer.',
    backToLocations: 'Back to locations', backToClasses: 'Back to asset classes',
    notFoundBody: 'It may belong to another organization or no longer be available to you. Nothing further is disclosed.',
    customerFigure: "The customer's figure", usd: 'USD {amount}',
  },

  // ---------- scr-ast-location-list ----------
  list: {
    title: 'Locations', intro: 'The place hierarchy at your sites.', add: 'Add location', types: 'Location types', what: 'locations list', whatData: 'Locations',
    filterLabel: 'Filter locations', search: 'Search', nodeType: 'Filter: node type', any: 'Any', showClosed: 'Show closed',
    treeTitle: 'Location tree', treeLabel: 'Location tree', treeHint: "Sites are the first level, then the organization's own node types to any depth. Use the arrow buttons to expand or collapse a node.",
    expand: 'Expand {name}', collapse: 'Collapse {name}', loadingChildren: 'Loading {name}...',
    depthTitle: 'Depth notice', depthOk: 'A soft warning appears above about {levels} levels. This tree is {depth} levels deep.',
    depthOver: 'This tree is {depth} levels deep, more than the {levels} levels the guidance suggests. Deep trees cost taps; consider fewer levels.',
    resultsTitle: 'Search results (full path shown)', resultsCaption: 'Search results', location: 'Location', path: 'Full path', type: 'Type', status: 'Status', actions: 'Actions',
    openLocation: 'Open location', searchChip: 'Search: {q}', typeChip: 'Type: {type}', closedChip: 'Closed shown', clearFilter: 'Clear filter {what}',
    empty: 'No locations yet', emptyBody: 'Add the first location under a site, or import locations.', importLocations: 'Import locations',
    noResults: 'No locations match these filters', noResultsBody: 'Try fewer filters or a different search.', clear: 'Clear all filters',
    scopeTitle: 'Limited to site scope', scopeBody: 'Your role assignment covers {sites} only. Only those sites and the nodes below them are visible.',
    noScope: 'No sites are assigned to you', noScopeBody: 'Ask an administrator to add a site to your role assignment.',
    noun: 'search results', readOnlyWhy: 'Read only for your role. Ask an administrator or planner to add locations.',
    unavailableTitle: 'Locations data is unavailable',
    unavailableBody: 'The service did not respond. Counts and statuses are not shown because they cannot be confirmed. Try again shortly or contact your administrator.',
  },

  // ---------- scr-ast-location-add ----------
  add: {
    title: 'Add location', intro: 'Place a new node under a parent location.', what: 'location', save: 'Save location', saving: 'Saving the location...',
    name: 'Name', nodeType: 'Node type', nodeTypeHint: 'Choosing Site sends you to Add site.', siteOption: 'Site (use Add site instead)', chooseType: 'Choose a node type',
    parent: 'Parent location', parentHint: 'A parent cannot be the node itself or one of its own descendants.', findParent: 'Find a parent location',
    findParentHint: 'Type part of a name or short code to narrow the list.', chooseParent: 'Choose a parent location',
    shortCode: 'Short code', description: 'Description', externalKey: 'External key', externalKeyHint: 'Used to match records on re-import.',
    nameRequired: 'Name is required.', typeRequired: 'Choose a node type.', parentRequired: 'Choose the parent location.', codeRequired: 'Short code is required.',
    notAllowed: 'A {type} cannot be placed under a {parent}. Allowed parent types are set on Location types.',
    noTypes: 'No location types yet', noTypesBody: 'Add the organization\'s node types (for example Building, Floor, Room) before adding locations.',
    deniedTitle: 'You do not have permission to add locations', deniedBody: 'Add location needs Administrator or Planner rights.',
    conflictTitle: 'Duplicate or changed elsewhere', created: 'Location {name} was added.', savedToast: 'Location {name} saved.', depthWarning: 'This location is {level} levels deep, more than the {levels} levels the guidance suggests.',
  },

  // ---------- scr-ast-location-detail ----------
  detail: {
    what: 'location', whatData: 'Location', exportTrail: 'Export with audit trail', sub: '{type} under {parent}.', subRoot: 'Site (top level).',
    roleNote: 'Role note', roleNoteBody: 'Supervisors, technicians and auditors see this read only; auditors can export.',
    tabs: 'Sections', tabOverview: 'Overview', tabChildren: 'Children', tabAssets: 'Assets here', tabMoves: 'Move history', tabHistory: 'History',
    move: 'Move location', close: 'Close location', reopen: 'Reopen location', addChild: 'Add child location', showAssets: 'Show assets here',
    openHistory: 'Open history for this level', printLabels: 'Print labels for assets here',
    overview: 'Overview', save: 'Save', parentLocked: 'Change the parent with Move location.', statusLabel: 'Status:', versionLabel: 'Version:', siteLabel: 'Site:',
    siteProfile: 'Site profile', siteProfileRoot: 'This is a site. Its address, time zone and calendar are on', siteDetail: 'Site detail',
    siteProfileNode: 'Site profile: not a root node, so no site profile link here.', rootEdit: 'A site is edited on Site detail; its name, address and time zone are there.',
    childrenTitle: 'Children', childrenCaption: 'Children', noChildren: 'No locations below this one yet.', name: 'Name', type: 'Type', shortCode: 'Short code', status: 'Status',
    assetsTitle: 'Assets here', assetsCaption: 'Assets here', assetTag: 'Asset tag', assetName: 'Name', noAssets: 'No assets are placed here.', moreAssets: 'Showing {shown} of {total} assets.',
    assetStatus: { in_service: 'In service', out_of_service: 'Out of service', standby: 'Standby', retired: 'Retired', disposed: 'Disposed' } as Record<string, string>,
    movesTitle: 'Move history', movesCaption: 'Moves', movedAt: 'Moved at', by: 'By', oldParent: 'Old parent', newParent: 'New parent', noMoves: 'This location has not been moved.',
    movesHint: 'Read only. Each subtree move is one audit event and one move record.',
    historyTitle: 'History (roll-up link)', historyBody: 'Events from this level and below.',
    lockedTitle: 'This location is closed and read only', lockedBody: 'Closed on {time} by {name}. Locations are closed, never deleted; its assets remain. Reopen it to edit.',
    closedAboveTitle: 'Inside a closed location', closedAboveBody: '{name} above this location is closed. Nothing new can be placed here until it is reopened.',
    siteClosedTitle: 'This site is closed', siteClosedBody: 'Close and reopen a site on Site detail. Its records stay readable.',
    lockedWhy: 'Locked: closed location is read only.', readOnlyWhy: 'Read only for your role.',
    readOnlySaveWhy: 'Read only for your role. Ask an administrator or planner to change locations.', savedToast: 'Location {name} saved.',
    childrenNoun: 'locations', assetsNoun: 'assets', movesNoun: 'moves',
    moveTitle: 'Move location', moveBody: 'Moves {name} and everything below it as one action. Target must not be a descendant of this node. A move across sites needs permission on both sites.',
    moveTarget: 'New parent location', moveReason: 'Reason', moveDone: '{name} was moved: {nodes} location(s) moved with it.',
    closeTitle: 'Close {name}?', closeBody: 'Nothing new can be placed in this location or below it while it is closed. Its children and assets remain and stay readable.',
    reopenTitle: 'Reopen {name}?', reopenBody: 'New locations and assets can be placed here again.', closedNotice: 'Location closed.', reopenedNotice: 'Location reopened.',
    conflictTitle: 'This record was changed by someone else', conflictBody: '{name} was changed after you opened it. Your changes are not saved.', reloadLatest: 'Reload latest',
    depthTitle: 'Depth notice', depthBody: 'This location is {level} levels deep, more than the {levels} levels the guidance suggests ({citation}).',
    updated: 'Last changed {time} by {name}.', unavailableTitle: 'Location data is unavailable',
    unavailableBody: 'The service did not respond. Values are not shown because they cannot be confirmed. Try again shortly.',
  },

  // ---------- ref-ast-location-types ----------
  types: {
    title: 'Location types', intro: "The organization's own node types. Site is the only top-level type.", what: 'location types', whatData: 'Location types',
    caption: 'Location types', name: 'Name', guidance: 'Level guidance', parents: 'Allowed parent types', anyParent: 'Any location', inUse: 'Locations', status: 'Status', actions: 'Actions',
    root: 'Top level', add: 'Add type', addTitle: 'Add a location type', editTitle: 'Change {name}', rename: 'Change', deactivate: 'Make inactive', activate: 'Make active',
    parentsHint: 'Leave all unticked to allow any parent. Changes apply to new placements and moves only.',
    rootHint: 'The site type is the root; it has no parent types and cannot be made inactive.',
    nameRequired: 'Name is required.', deactivateTitle: 'Make {name} inactive?', deactivateBody: 'Locations of this type keep it. It cannot be chosen for new locations.',
    activateTitle: 'Make {name} active?', activateBody: 'It can be chosen for new locations again.', unavailableTitle: 'Location types data is unavailable',
    noun: 'location types', readOnlyWhy: 'Read only for your role. Ask an administrator to change location types.', savedToast: 'Location type {name} saved.',
  },

  // ---------- scr-ast-class-list ----------
  classes: {
    title: 'Asset classes', intro: 'Categories that carry default fields, criticality and downtime cost.', add: 'Add class', criticality: 'Criticality scale',
    what: 'asset classes list', whatData: 'Asset classes', roleNote: 'Role note', roleNoteBody: 'Planners, supervisors, technicians and auditors see this list read only (no Retire class).',
    filterLabel: 'Filter asset classes', search: 'Search', status: 'Filter: status', any: 'Any', hint: 'A class in use is retired, never deleted; assets keep a retired class.',
    caption: 'Asset classes', name: 'Name', parent: 'Parent class', naming: 'Naming convention', criticalityCol: 'Default criticality', rate: 'Downtime cost / hour',
    statusCol: 'Status', assets: 'Assets', actions: 'Actions', open: 'Open class', retire: 'Retire class',
    empty: 'No asset classes yet', emptyBody: 'The product ships an empty class library. Add the first class or import classes.', importClasses: 'Import classes',
    noResults: 'No asset classes match these filters', noResultsBody: 'Try fewer filters or a different search.', clear: 'Clear all filters',
    unavailableTitle: 'Asset classes data is unavailable',
    unavailableBody: 'The service did not respond. Counts and statuses are not shown because they cannot be confirmed. Try again shortly or contact your administrator.',
    retireTitle: 'Retire {name}?', retireBody: 'The class stays on the assets that use it and cannot be chosen for new ones. There is no delete.', retired: 'Class retired.',
    noun: 'asset classes', readOnlyWhy: 'Read only for your role. Ask an administrator or planner to add classes.', chipSearch: 'Search: {value}', chipStatus: 'Status: {value}',
  },

  // ---------- scr-ast-class-form ----------
  form: {
    addTitle: 'Add asset class', editTitle: 'Asset class: {name}', intro: 'One form for adding and editing a class.', what: 'asset class', whatData: 'Asset class',
    roleNote: 'Role note', roleNoteBody: 'Planners can add and edit; only administrators can retire (manage).',
    name: 'Name', parent: 'Parent class', none: 'None', description: 'Description', naming: 'Naming convention',
    namingHint: 'Used for duplicate-name warnings and shown to the person creating an asset.', placeholders: 'Placeholders: {list}.',
    criticality: 'Default criticality level', rate: 'Downtime cost rate per hour', rateHint: "Labelled as the customer's figure; an asset-level rate overrides it. USD.",
    rateInForce: 'In force from {from}: USD {rate} per hour.', rateNext: 'Takes effect {from}: USD {rate} per hour.', rateHistory: 'Rate history', rateHistoryCaption: 'Downtime cost rate history',
    from: 'From', to: 'To', ratePerHour: 'Rate per hour', open: 'open',
    defaultsTitle: 'Default fields', defaultsCaption: 'Default fields', field: 'Field', defaultValue: 'Default value', required: 'Required', markRequired: 'Mark {name} required',
    addDefault: 'Add default field', removeDefault: 'Remove default field', removeDefaultLabel: 'Remove default field {name}', chooseField: 'Field to add', noFields: 'No asset custom fields are available. Add them on Custom fields.',
    defaultsHint: 'Defaults apply once at creation and never overwrite existing values. Required fields are enforced in admin and import and flagged "needs completion" in quick creation.',
    defaultValueFor: 'Default value for {name}', noDefaults: 'No default fields yet.',
    documentsTitle: 'Documents', documentsBody: 'Class documents are added with the asset documents feature; they are not part of this form in this release.',
    deferredTitle: 'Checklists, PM sets and failure modes', deferredChip: 'Provided with preventive maintenance', deferredBody: 'Placeholders only; not built in this release.',
    save: 'Save class', retire: 'Retire class', saving: 'Saving the class...', created: 'Class {name} was added.', saved: 'Saved.',
    nameRequired: 'Name is required.', rateNumber: 'Enter a number, for example 120.00.', rateNegative: 'The downtime cost rate cannot be negative.', rateDecimals: 'Use at most two decimal places, for example 120.00.',
    namingBraces: 'Placeholders are written in braces, for example {site}.',
    lockedTitle: 'This class is retired and read only', lockedBody: 'Retired on {time} by {name}. The class stays on the {count} assets that use it and cannot be chosen for new ones.',
    unavailableTitle: 'Asset class data is unavailable', inactiveLevel: '{label} (inactive)', yesNo: 'Yes or no',
    readOnlyWhy: 'Read only for your role. Ask an administrator or planner to change asset classes.', lockedWhy: 'Locked: a retired class is read only. Add a new class instead.',
    savedToast: 'Asset class {name} saved.',
  },

  // ---------- ref-ast-criticality ----------
  crit: {
    title: 'Criticality scale', intro: 'Ordered levels with the consequence of failure written beside each. Assets keep their level when it is relabelled.',
    what: 'criticality scale', whatData: 'Criticality scale', caption: 'Criticality levels', rank: 'Order', label: 'Level', consequence: 'Consequence of failure',
    assets: 'Assets', classes: 'Classes', status: 'Status', actions: 'Actions', edit: 'Edit', up: 'Move {label} up', down: 'Move {label} down',
    deactivate: 'Make inactive', activate: 'Make active', add: 'Add level', addTitle: 'Add a level', editTitle: 'Change level {label}',
    labelRequired: 'Label is required.', consequenceRequired: 'Write the consequence of failure for this level.',
    inUseHint: 'A level used by assets or classes cannot be removed; make it inactive instead. Assets keep it and show it as inactive.',
    deactivateTitle: 'Make level {label} inactive?', deactivateBody: '{count} asset(s) keep this level and show it as inactive. It cannot be chosen anew.',
    activateTitle: 'Make level {label} active?', activateBody: 'It can be chosen for assets and classes again.', unavailableTitle: 'Criticality data is unavailable',
    noun: 'levels', readOnlyWhy: 'Read only for your role. Ask an administrator to change the criticality scale.', savedToast: 'Criticality level {label} saved.',
    changedToast: 'Criticality scale saved.',
    pending: 'Not yet written', empty: 'No levels yet', emptyBody: 'Add the first level of the scale.', deferred: 'Rules that use criticality (priority, PM, stocking) arrive with later releases.',
  },
} as const;
